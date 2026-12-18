using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using System.Text.Json;
using System.Text.RegularExpressions;
using static Safe;

internal sealed record RepairEntry(string Channel,string Before,string After);
internal sealed record Journal(int Version,string Id,RepairEntry[] Items);
internal static class Recovery {
 public static void Undo(Layout l,Action guard){
  guard();var b=Read(l.Journal);
  var j=JsonSerializer.Deserialize<Journal>(b);
  Check(j!=null && j.Version==2 && Regex.IsMatch(j.Id,@"^[a-f0-9]{32}\z") && j.Items.Length is 1 or 2 &&
    j.Items.Select(x=>x.Channel).Distinct().Count()==j.Items.Length,"Invalid recovery record");
  var work=j.Items.Select(x=>{
   var path=l.Profile(x.Channel);
   var copy=Path.Combine(l.Backups,"Repairs",j.Id,x.Channel+".xml");
   var bytes=Read(copy);Check(Hash(bytes)==x.Before,"Damaged recovery copy");
   var h=Digest(path);Check(h==x.Before || h==x.After,"Newer edits preserved. Manual recovery needed.");
   return (path,bytes,x,restore:h!=x.Before);
  }).ToArray();
  guard();BindingGuard.PrepareForWrite(l);
  using var recovery=BindHistory.Capture(l,work.Where(t=>t.restore).ToDictionary(e=>e.x.Channel,e=>Read(e.path)),true);
  foreach(var e in work.Where(t=>t.restore)){
   Write(e.path,e.bytes,()=>{guard();Check(Digest(e.path)==e.x.After && Digest(l.Journal)==Hash(b),"Recovery inputs changed");});
  }
  Check(work.All(e=>Digest(e.path)==e.x.Before) && Digest(l.Journal)==Hash(b),"Recovery verification failed");
  File.Delete(l.Journal);recovery?.Complete();
 }
}
internal sealed class Marks {
 readonly long start=Stopwatch.GetTimestamp();
 readonly (string Name,long At)[] data=new (string,long)[64];
 int count;
 public void Mark(string name){if(count<data.Length)data[count++]=(name,Stopwatch.GetTimestamp());}
 public double Milliseconds(string name)=>Stopwatch.GetElapsedTime(start,data.Take(count).Single(m=>m.Name==name).At).TotalMilliseconds;
 public override string ToString()=>string.Join(" ",data.Take(count).Select(m=>$"{m.Name}={Stopwatch.GetElapsedTime(start,m.At).TotalMilliseconds:F3}"));
}
internal sealed class Session : IDisposable {
 public readonly int Pid;
 public readonly DateTime Started;
 public readonly string Channel,Exe;
 readonly Layout l;
 [DllImport("kernel32.dll")] static extern SafeProcessHandle OpenProcess(uint access,bool inherit,int pid);
 [DllImport("kernel32.dll")] static extern uint WaitForSingleObject(SafeProcessHandle handle,uint timeout);
 [DllImport("kernel32.dll")] static extern bool GetProcessTimes(SafeProcessHandle handle,out long created,out long exited,out long kernel,out long user);
 readonly SafeProcessHandle handle;
 public int ControllerCount,RepairMilliseconds,InstalledChannels;
 public string LockReason;
 public byte[] OriginalBindings;
 public string LastRepairSummary {get;set;}
 Session(Layout paths,Process p,string ch,string exe){
  l=paths;Pid=p.Id;Started=p.StartTime.ToUniversalTime();Channel=ch;Exe=exe;
  handle=OpenProcess(0x1000|0x100000,false,Pid);
  try{
   Check(!handle.IsInvalid&&GetProcessTimes(handle,out long created,out _,out _,out _)&&
    DateTime.FromFileTimeUtc(created)==Started&&Current(),"Unconfirmed game process");
  }catch{handle.Dispose();throw;}
 }
 public static bool Any(){
  var all=Process.GetProcessesByName("StarCitizen");foreach(var p in all)p.Dispose();return all.Length!=0;
 }
 public static void Idle(){Check(!Any()&&!KeeperTransaction.Competing(),"Close Star Citizen and SCLC first.");}
 public static Session Find(Layout l){
  var all=Process.GetProcessesByName("StarCitizen");
  try{
   if(all.Length==0)return null;
   Check(all.Length==1,"Multiple game sessions");
   var p=all[0];
   _=p.StartTime;
   Check(p.ProcessName.Equals("StarCitizen",StringComparison.OrdinalIgnoreCase),"Unexpected process");
   string exe=KeeperEvents.ImagePath(p.Id);
   using var self=Process.GetCurrentProcess();Check(p.SessionId==self.SessionId,"Different Windows session");
   foreach(string ch in new[]{"LIVE","PTU"})
    if(string.Equals(exe,Path.Combine(l.Root(ch),@"Bin64\StarCitizen.exe"),StringComparison.OrdinalIgnoreCase))return new(l,p,ch,exe);
   throw new InvalidDataException("Unconfirmed game path");
  }finally{foreach(var p in all)p.Dispose();}
 }
 public bool Current()=>WaitForSingleObject(handle,0)==258; // WAIT_TIMEOUT on the original process object
 public void Guard(){
  Check(l.Rebind&&Current()&&!KeeperTransaction.Competing(),"Game session or controller manager changed");
 }
 public void Dispose()=>handle.Dispose();
}
internal sealed class Repair : IDisposable {
 readonly Layout l;
 readonly KeeperTransaction tx;
 readonly List<(string Key,string Path,string Before,byte[] Original,byte[] Prediction)> states=new();
 readonly Devices devices;
 readonly string active;
 internal string FirstChannel=>tx.FirstChannel;
 internal DateTime FirstVerify=>tx.FirstVerify;
 internal DateTime FirstReplace=>tx.FirstReplace;
 public string Id=>tx.Id;
 public Repair(Layout paths,string channel,Devices pads){
  l=paths;devices=pads;active=channel;
  Check(!File.Exists(l.Journal),"Recovery required");
  tx=new(l.Backups,l.Journal);
  try{
   foreach(var key in new[]{channel,channel=="LIVE"?"PTU":"LIVE"}){
    var path=l.Profile(key);
    if(!File.Exists(path) && key!=channel)continue;
    Check(File.Exists(path),"Launch Star Citizen once to initialize "+key+" bindings.");
    var bytes=Read(path);string before=Hash(bytes);
    Check(Bindings.Order(bytes).Order().SequenceEqual(pads.Products.Order()),"Controller set differs from profile");
    var prediction=Bindings.Map(bytes,pads.Last.ToArray());
    tx.Backup(key,path,before,bytes);
    if(prediction!=null)tx.Prime(key,Hash(prediction),prediction);
    states.Add((key,path,before,bytes,prediction));
   }
  }catch{tx.Dispose();throw;}
 }
 public bool Commit(Marker m,Action permit,Marks marks,Action<string> simulate=null){
  long tick=Stopwatch.GetTimestamp();
  var remaining=m.Engine.AddMilliseconds(1450)-DateTime.UtcNow;
  bool WithinWindow()=>Stopwatch.GetElapsedTime(tick)<=remaining;
  Check(m.Order.Order().SequenceEqual(devices.Products.Order()),"Missing or unknown controllers");
  permit();marks.Mark("gate");
  var keys=new List<string>();
  foreach(var e in states){
   Check(Digest(e.Path)==e.Before,"Concurrent profile change");
   var target=devices.Last.SequenceEqual(m.Order)?e.Prediction:Bindings.Map(e.Original,m.Order);
   if(target==null)continue;
   tx.SelectTarget(e.Key,Hash(target),target);keys.Add(e.Key);
  }
  marks.Mark("selected");
  if(keys.Count==0)return false;
  BindingGuard.PrepareForWrite(l);
  try{
   tx.Begin();marks.Mark("queued");permit();marks.Mark("recheck");
   using var capture=BindHistory.Capture(l,states.Where(s=>keys.Contains(s.Key)).ToDictionary(s=>s.Key,s=>s.Original));
   tx.WaitReady();marks.Mark("staged");
   tx.Record();marks.Mark("journal");
   foreach(var key in keys.OrderBy(k=>k!=active)){
    if(key!=active){
     var first=states.Single(x=>x.Key==active);
     if(!keys.Contains(active))Check(Digest(first.Path)==first.Before,"Active profile changed");
     else Check(tx.FirstChannel==active&&tx.FirstVerify!=default,"Active verification required");
    }
    simulate?.Invoke(key);
    permit();marks.Mark(key+"Gate");
    tx.Commit(key,m.Engine.AddMilliseconds(1450),WithinWindow);
    marks.Mark(key+"Verified");
   }
   tx.Finish();marks.Mark("complete");capture.Complete();
   return true;
  }catch{
   if(tx.Recorded && File.Exists(l.Journal)){
    try{tx.VerifyJournal();Recovery.Undo(l,permit);}catch(Exception failure){throw new IOException("Recovery pending. "+failure.Message);}
   }
   throw;
  }
 }
 public void Dispose()=>tx.Dispose();
 internal static bool PastStartup(DateTime started,DateTime now)=>(now-started).TotalSeconds>90;
 internal const string MidSession="Mid-session attach · past 90-second startup window";
 public static string Run(Layout l,Session game,CancellationToken token){
  if(!l.GuardEnabled)return "Binding Guard paused";
  void VerifySession(){
   token.ThrowIfCancellationRequested();
   Check(game.Current()&&!KeeperTransaction.Competing()&&!File.Exists(l.Journal),"Session changed or pending recovery");
  }
  VerifySession();
  string Protect(string reason){
   if(l.Protect&&BindingGuard.Lock(l,reason,VerifySession)>0)game.LockReason=reason;
   return game.LockReason??"Controller mismatch · check connected devices";
  }
  if(l.Protect){
   var issue=BindingGuard.Mismatch(l,KeeperPads.Devices());
   if(issue!=null)return Protect(issue);
   if(File.Exists(l.Locks))return Protect("Previous lock retained · protected from reset");
  }
  // Always check real Binding Guard mismatches above, even when attaching late.
  if(PastStartup(game.Started,DateTime.UtcNow))return MidSession;
  if(!l.Rebind)return "Auto-Rebinding paused";
  try{return RunVerified(l,game,token);}
  catch(InvalidDataException e) when(l.Protect&&(File.Exists(l.Trust)||File.Exists(l.Controllers))&&(e.Message.Contains("controller",StringComparison.OrdinalIgnoreCase)||
   e.Message.Contains("joystick",StringComparison.OrdinalIgnoreCase)||e.Message.Contains("USB",StringComparison.OrdinalIgnoreCase))){
   return Protect("Controller mismatch · protected from reset");
  }
 }
 static string RunVerified(Layout l,Session game,CancellationToken token){
  token.ThrowIfCancellationRequested();game.Guard();
  using var snapshot=new ControllerSnapshot(l);
  var pads=snapshot.Pads;game.ControllerCount=pads.Rows.Length;var path=Path.Combine(l.Root(game.Channel),"Game.log");
  using var repair=new Repair(l,game.Channel,pads);
  game.OriginalBindings=repair.states[0].Original;
  game.InstalledChannels=repair.states.Count;
  snapshot.Verify(preparing:true);
  var reader=new IncrementalLogReader(path,game.Started);
  string result="Timed out waiting for fresh controller order";
  long prev=-1,write=-1;
  using var signal=new AutoResetEvent(false);
  using var fs=new FileSystemWatcher(l.Root(game.Channel),"Game.log"){NotifyFilter=NotifyFilters.LastWrite|NotifyFilters.Size|NotifyFilters.FileName};
  fs.Changed+=(_,_)=>{try{signal.Set();}catch(ObjectDisposedException){}};
  fs.EnableRaisingEvents=true;
  var alive=Stopwatch.StartNew();
  while(!PastStartup(game.Started,DateTime.UtcNow)){
   token.ThrowIfCancellationRequested();
   if(alive.ElapsedMilliseconds>=500){Check(game.Current(),"Game closed");alive.Restart();}
   var info=new FileInfo(path);
   if(!info.Exists || info.LastWriteTimeUtc<game.Started.AddSeconds(-1) || (info.Length==prev && info.LastWriteTimeUtc.Ticks==write)){signal.WaitOne(15);continue;}
   var marks=new Marks();Marker marker;
   try{marker=reader.Poll();}
   catch(InvalidDataException e) when(e.Message==LogState.PastStartup){return LogState.PastStartup;}
   catch(IOException){signal.WaitOne(15);continue;}
   prev=info.Length;write=info.LastWriteTimeUtc.Ticks;
   if(marker==null)continue;
   var observed=DateTime.UtcNow;
   var logGate=reader.Gate(marker);
   marks.Mark("log");
   void Permit(){
    token.ThrowIfCancellationRequested();game.Guard();
    snapshot.Verify();logGate();
   }
   var resolved=pads.Resolve(marker.Order);
   bool changed=repair.Commit(marker with{Order=resolved},Permit,marks);
   var tx=repair.tx;
   if(changed){
    result="Updated file during startup; in-game result unconfirmed";
    game.RepairMilliseconds=(int)Math.Max(0,Math.Round((tx.LastVerify-marker.Engine).TotalMilliseconds));
    game.LastRepairSummary=$"{tx.FirstChannel} verified · {(tx.FirstVerify-marker.Engine).TotalMilliseconds:F0} ms";
    string detail=FormattableString.Invariant($"{observed:O}  {result} (temp {(tx.Ready-marker.Pad).TotalMilliseconds:F1} ms, replace {(tx.LastVerify-marker.Pad).TotalMilliseconds:F1} ms from last joystick) first {tx.FirstChannel} {tx.FirstReplace:O}, first verified {tx.FirstVerify:O}, verified {tx.LastVerify:O}, pid {game.Pid}, transaction {tx.Id}");
    File.AppendAllText(Path.Combine(l.Home,"startup-checks.txt"),detail+Environment.NewLine);
   }else result="Already matched";
   l.Log($"pid={game.Pid} {result} lastPad={marker.Pad:O} observed={observed:O} ms: {marks}");
   snapshot.Verify();
   snapshot.Dispose();
   if(Digest(l.Trust)==snapshot.TrustHash){
    var next=pads.Stamp+"|"+Devices.OrderText(resolved);
    if(File.ReadAllText(l.Trust).Trim()!=next)Write(l.Trust,System.Text.Encoding.UTF8.GetBytes(next),()=>Check(Digest(l.Trust)==snapshot.TrustHash,"Trust file changed"));
   }
   return result;
  }
  return result;
 }
}
