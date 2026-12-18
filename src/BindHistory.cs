using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using static Safe;

// One manifest per change preserves channel grouping. Only completed changes are eligible for undo.
internal sealed class BindHistory : IDisposable {
 sealed record Manifest(string Library,Dictionary<string,string> Hashes,bool Undo);
 readonly Layout l;
 readonly string prefix;

 BindHistory(Layout layout,string stem){l=layout;prefix=stem;}
 static string[] Entries(Layout l){
  Plain(l.Snapshots);
  if(!Directory.Exists(l.Snapshots))return [];
  return Directory.GetFiles(l.Snapshots,"*.json").Where(x=>Regex.IsMatch(Path.GetFileName(x),@"^\d{8}-\d{9}\.json$"))
   .OrderDescending(StringComparer.Ordinal).ToArray();
 }
 internal static BindHistory Capture(Layout l,Dictionary<string,byte[]> files,bool restoring=false){
  if(files.Count==0)return null;
  Plain(l.Snapshots);
  Directory.CreateDirectory(l.Snapshots);
  var time=DateTime.UtcNow;
  string stem;
  do{
   stem=Path.Combine(l.Snapshots,time.ToString("yyyyMMdd-HHmmssfff",CultureInfo.InvariantCulture));
   time=time.AddMilliseconds(1);
  }while(File.Exists(stem+".json")||File.Exists(stem+".pending")||File.Exists(stem+"-LIVE.xml")||File.Exists(stem+"-PTU.xml"));
  var hashes=new Dictionary<string,string>();
  foreach(var (channel,bytes) in files){
   var profile=l.Profile(channel);
   Check(Hash(bytes)==Digest(profile),"Concurrent binding change before snapshot");
   Write(stem+"-"+channel+".xml",bytes);
   hashes.Add(channel,Hash(bytes));
  }
  Write(stem+".pending",JsonSerializer.SerializeToUtf8Bytes(new Manifest(l.Base,hashes,restoring)));
  return new(l,stem);
 }
 public void Dispose(){
  // Failed changes retain their safety copies, but cannot be selected for undo.
  if(!File.Exists(prefix+".pending"))return;
  try{
   var group=Parse(prefix+".pending");
   Text(prefix+".pending",JsonSerializer.Serialize(group with{Undo=true}));
   Complete();
  }catch(Exception e){l.Log("Snapshot remains pending: "+e.Message);}
 }
 internal void Complete(){
  File.Move(prefix+".pending",prefix+".json");
  try{
   var groups=Entries(l);
   if(groups.Length<=25)return;
   var history=groups.Select(f=>(file:f,group:Parse(f))).ToArray();
   var keep=new HashSet<string>();
   foreach(var channel in new[]{"LIVE","PTU"}){
    var matching=history.Where(e=>e.group.Hashes.ContainsKey(channel)).ToArray();
    if(matching.Length==0)continue;
    keep.Add(matching[^1].file);
    foreach(var entry in matching.Take(24))keep.Add(entry.file);
   }
   foreach(var entry in history.Where(e=>!keep.Contains(e.file))){
    foreach(string key in entry.group.Hashes.Keys)File.Delete(entry.file[..^5]+"-"+key+".xml");
    File.Delete(entry.file);
   }
  }catch(Exception e){l.Log("Snapshot retention skipped: "+e.Message);}
 }
 static Manifest Parse(string file){
  var group=JsonSerializer.Deserialize<Manifest>(Read(file));
  Check(group?.Hashes?.Count is 1 or 2&&group.Hashes.Keys.All(k=>k is "LIVE" or "PTU"),"Invalid snapshot group");
  return group;
 }
 internal static string Previous(Layout l){
  foreach(string file in Entries(l)){
   var group=Parse(file);
   if(!group.Undo&&string.Equals(group.Library,l.Base,StringComparison.OrdinalIgnoreCase))return file;
  }
  return null;
 }
 internal static void Restore(Layout l,string selected,Action idle){
  idle();
  Check(!File.Exists(l.Journal),"Resolve pending recovery first");
  Check(!string.IsNullOrEmpty(selected)&&Previous(l)==selected,"No matching previous bindings");
  var group=Parse(selected);
  var current=new Dictionary<string,byte[]>();
  using var tx=new KeeperTransaction(l.Backups,l.Journal);
  foreach(var (key,digest) in group.Hashes){
   var path=l.Profile(key);
   var bytes=Read(selected[..^5]+"-"+key+".xml");
   Check(Hash(bytes)==digest,"Damaged binding snapshot");
   var before=Read(path);
   Check(Bindings.Order(bytes).Order().SequenceEqual(Bindings.Order(before).Order()),"Controller set differs from snapshot");
   if(before.SequenceEqual(bytes))continue;
   current.Add(key,before);
   tx.Backup(key,path,Hash(before),before);
   tx.SelectTarget(key,digest,bytes);
  }
  idle();BindingGuard.PrepareForWrite(l);
  if(current.Count>0){
   using var backup=Capture(l,current,true);
   try{
    tx.Begin();tx.WaitReady();idle();tx.Record();
    foreach(string key in current.Keys){
     idle();tx.Commit(key,DateTime.MaxValue,()=>true);
    }
    tx.Finish();
   }catch{
    if(tx.Recorded&&File.Exists(l.Journal)){tx.VerifyJournal();Recovery.Undo(l,idle);}
    throw;
   }
   Text(selected,JsonSerializer.Serialize(group with{Undo=true}));
   backup.Complete();
  }else Text(selected,JsonSerializer.Serialize(group with{Undo=true}));
  l.Log("Previous bindings restored · "+Path.GetFileName(selected));
 }
}
