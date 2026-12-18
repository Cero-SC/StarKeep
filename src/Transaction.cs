using System;
using System.IO;
using System.Text;
using System.Diagnostics;
using System.Windows.Forms;
using System.Threading;
using System.Runtime.InteropServices;

public sealed class KeeperEvents : IDisposable {
 readonly Control owner;
 readonly Action wake;
 readonly FileSystemWatcher[] sources;
 readonly EventWaitHandle open;
 readonly RegisteredWaitHandle handoff;
 volatile bool closed;
 int pending;
 public volatile bool Fault;
 public KeeperEvents(Control target, Action show, Action check, string[] roots, string eventName) {
  owner=target; wake=check; var handle=target.Handle;
  sources=new FileSystemWatcher[roots.Length];
  if(eventName.Length>0){
   open=new EventWaitHandle(false,EventResetMode.AutoReset,eventName);
   handoff=ThreadPool.RegisterWaitForSingleObject(open,delegate(object state,bool expired){Post(show);},null,-1,false);
  }
  for(int i=0;i<roots.Length;i++){
   try {
    var fs=new FileSystemWatcher(roots[i],"Game.log");
    sources[i]=fs;
    fs.NotifyFilter=NotifyFilters.FileName|NotifyFilters.CreationTime|NotifyFilters.LastWrite|NotifyFilters.Size;
    fs.InternalBufferSize=65536;
    fs.Created+=Changed;fs.Changed+=Changed;fs.Renamed+=Changed;fs.Deleted+=Changed;
    fs.Error+=delegate{Fault=true;Signal();};
    fs.EnableRaisingEvents=true;
   }catch{Fault=true;}
  }
 }
 void Changed(object sender,FileSystemEventArgs e){Signal();}
 void Signal(){
  if(!closed && Interlocked.Exchange(ref pending,1)==0)
   Post(delegate {Interlocked.Exchange(ref pending,0);wake();});
 }
 void Post(Action a){
  try {if(!closed)owner.BeginInvoke(new Action(delegate{if(!closed)a();}));}
  catch(InvalidOperationException){}
 }
 public void Dispose(){
  closed=true;
  foreach(var s in sources)if(s!=null)s.Dispose();
  if(handoff!=null){
   using var drained=new ManualResetEvent(false);
   if(!handoff.Unregister(drained))return;
   drained.WaitOne();
  }
  if(open!=null)open.Dispose();
 }
 [DllImport("kernel32.dll")] static extern IntPtr OpenProcess(uint access,bool inherit,int pid);
 [DllImport("kernel32.dll",CharSet=CharSet.Unicode)] static extern bool QueryFullProcessImageName(IntPtr process,uint flags,StringBuilder name,ref int length);
 [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);
 public static string ImagePath(int id){
  IntPtr h=OpenProcess(0x1000,false,id);
  if(h==IntPtr.Zero)return "";
  try{int n=32768;var b=new StringBuilder(n);return QueryFullProcessImageName(h,0,b,ref n)?b.ToString():"";}
  finally{CloseHandle(h);}
 }
}

// One transaction per launch. The I/O thread never calls PowerShell or touches UI.
// Only the session owner may authorize a replacement, after a fresh startup check.
public sealed class KeeperTransaction : IDisposable {
 sealed class Entry {
  public string Key, Path, Before, After, Copy, Temp;
  public byte[] Target;
  public string Candidate, CandidateHash;
 }
 readonly System.Collections.Generic.Dictionary<string,Entry> items =
  new System.Collections.Generic.Dictionary<string,Entry>();
 readonly System.Collections.Generic.List<Entry> changed = new System.Collections.Generic.List<Entry>();
 readonly string journal, staging;
 public readonly string Id=Guid.NewGuid().ToString("N");
 public readonly string Folder;
 public bool Recorded {get;private set;}
 public DateTime Ready, FirstReplace, FirstVerify, LastVerify;
 public string FirstChannel;
 System.Threading.Tasks.Task pending;
 public KeeperTransaction(string backups,string record){
  journal=record;
  staging=Path.Combine(backups,".stage-"+Id);
  Folder=Path.Combine(backups,"Repairs",Id);
  Directory.CreateDirectory(staging); Plain(staging);
 }
 public static bool Competing(){
  Process[] a=Process.GetProcessesByName("SC Launch Configurator");
  foreach(var p in a)p.Dispose();
  return a.Length!=0;
 }
 static void Plain(string path){
  for(string p=path;!String.IsNullOrEmpty(p);p=Path.GetDirectoryName(p))
   if((File.GetAttributes(p)&FileAttributes.ReparsePoint)!=0)throw new IOException("Linked profile path");
 }
 static string Hash(string path){
  using(var h=System.Security.Cryptography.SHA256.Create())
  using(var f=File.OpenRead(path))return BitConverter.ToString(h.ComputeHash(f)).Replace("-","");
 }
 static void Verify(string path,string hash,string reason){
  Plain(path);if(Hash(path)!=hash)throw new IOException(reason);
 }
 static void Save(string path,byte[] b){
  using(var f=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
   f.Write(b,0,b.Length);f.Flush(true);
  }
 }
 public void Backup(string key,string path,string before,byte[] bytes){
  if(key!="LIVE" && key!="PTU")throw new IOException("Invalid channel");
  Verify(path,before,"Profile changed during startup");
  var e=new Entry{Key=key,Path=path,Before=before,Copy=Path.Combine(staging,key+".xml")};
  items.Add(key,e);Save(e.Copy,bytes);Verify(e.Copy,before,"Rollback check failed");
 }
 public void Prime(string key,string hash,byte[] bytes){
  var e=items[key];
  // A prediction only. It can never select a slot or authorize a write.
  if(!String.Equals(Path.GetPathRoot(staging),Path.GetPathRoot(e.Path),StringComparison.OrdinalIgnoreCase))return;
  e.Candidate=Path.Combine(staging,key+".candidate");e.CandidateHash=hash;
  Save(e.Candidate,bytes);Verify(e.Candidate,hash,"Candidate verification failed");
 }
 public void SelectTarget(string key,string after,byte[] target){
  var e=items[key];
  if(e.Target!=null || e.Before==after || target==null || target.Length==0)throw new IOException("Invalid target");
  e.After=after;e.Target=target;changed.Add(e);
 }
 public void Begin(){
  if(pending!=null || changed.Count==0 || File.Exists(journal))throw new IOException("Cannot prepare repair");
  pending=System.Threading.Tasks.Task.Run((Action)Prepare);
 }
 void Prepare(){
  Directory.CreateDirectory(Folder);Plain(Folder);
  foreach(var e in changed){
   Verify(e.Path,e.Before,"Profile changed during startup");
   Verify(e.Copy,e.Before,"Rollback copy failed verification");
   var final=Path.Combine(Folder,e.Key+".xml");
   File.Move(e.Copy,final);e.Copy=final;
   Verify(final,e.Before,"Rollback check failed");
   string tmp=e.Path+"."+Id+".keeper-tmp";
   if(e.Candidate!=null && e.CandidateHash==e.After){
    Verify(e.Candidate,e.After,"Staging verification failed");File.Move(e.Candidate,tmp);
   }else Save(tmp,e.Target);
   e.Temp=tmp;
   Verify(tmp,e.After,"Staging verification failed");
  }
  Ready=DateTime.UtcNow;
 }
 public void WaitReady(){pending.GetAwaiter().GetResult();}
 public void Record(){
  WaitReady();
  var rows=new System.Collections.Generic.List<string>();
  foreach(var e in changed){
   Verify(e.Copy,e.Before,"Rollback copy failed verification");
   Verify(e.Temp,e.After,"Staging verification failed");
   Verify(e.Path,e.Before,"Profile changed during startup");
   // All fields here are fixed channel names, GUIDs or verified hexadecimal SHA-256 values.
   rows.Add("{\"Channel\":\""+e.Key+"\",\"Before\":\""+e.Before+"\",\"After\":\""+e.After+"\"}");
  }
  string json="{\"Version\":2,\"Id\":\""+Id+"\",\"Items\":["+String.Join(",",rows.ToArray())+"]}";
  string t=journal+"."+Id+".tmp";
  try{
   Save(t,Encoding.UTF8.GetBytes(json));
   if(File.ReadAllText(t)!=json)throw new IOException("Recovery journal check failed");
   File.Move(t,journal);Recorded=true;recordHash=Safe.Hash(Encoding.UTF8.GetBytes(json));
  }finally{if(File.Exists(t))File.Delete(t);}
 }
 string recordHash;
 internal void VerifyJournal()=>Safe.Check(Recorded&&Safe.Digest(journal)==recordHash,"Journal changed");
 public void Finish(){
  VerifyJournal();
  File.Delete(journal);Recorded=false;
 }
 public void Commit(string key,DateTime until,Func<bool> withinWindow){
  Entry e=items[key];
  VerifyJournal();
  Verify(e.Copy,e.Before,"Rollback copy failed verification");
  Verify(e.Temp,e.After,"Staging verification failed");
  Verify(e.Path,e.Before,"Profile changed during startup");
  var displaced=Path.Combine(Folder,key+"-displaced.xml");
  if(DateTime.UtcNow>until||!withinWindow())throw new IOException("Startup window closed");
  Safe.Replace(e.Temp,e.Path,displaced);
  var now=DateTime.UtcNow;
  if(FirstChannel==null){FirstChannel=key;FirstReplace=now;}
  Verify(displaced,e.Before,"Unexpected replacement. Check recovery copies.");
  Verify(e.Path,e.After,"Unexpected replacement. Check recovery copies.");
  LastVerify=DateTime.UtcNow;
  if(FirstVerify==default)FirstVerify=LastVerify;
 }
 public void Dispose(){
  if(pending!=null)try{WaitReady();}catch{}
  foreach(var e in items.Values){
   try{if(e.Temp!=null && File.Exists(e.Temp))File.Delete(e.Temp);}catch{}
   try{if(e.Candidate!=null && File.Exists(e.Candidate))File.Delete(e.Candidate);}catch{}
   // Only remove unclaimed per-session scratch copies. Never delete a repair folder.
   try{string p=Path.Combine(staging,e.Key+".xml");if(File.Exists(p))File.Delete(p);}catch{}
  }
  try{Directory.Delete(staging,false);}catch{}
 }
}
