using System.Text.Json;
using static Safe;

// A durable intent precedes every attribute change. Never claim an existing read-only flag.
internal static class BindingGuard {
 internal sealed record Entry(string Channel,string Path,string OriginalSha256,DateTime LockedAtUtc,string Reason,string SnapshotPath,string Identity);
 internal sealed record Manifest(int Version,Entry[] Locks);
 static readonly object mutex=new();
 static readonly JsonSerializerOptions json=new(JsonSerializerDefaults.Web){WriteIndented=true};
 internal static string Mismatch(Layout l,KeeperPads.Device[] pads){
  var trusted=Devices.Registered(l);
  var connected=pads.Select(p=>p.product+"/"+p.instance).ToArray();
  var expected=trusted.Select(p=>p.Product+"/"+p.Instance).ToArray();
  if(expected.Length==0&&File.Exists(l.Trust))expected=File.ReadAllText(l.Trust).Trim().Split('|')[0].Split(',');
  if(expected.Length==0)return null;
  int missing=expected.Except(connected).Count();
  if(missing>0)return $"{missing} controller{(missing==1?"":"s")} missing · protected from reset";
  return expected.Order().SequenceEqual(connected.Order())?null:"Controller set changed · protected from reset";
 }
 static void Save(Layout l,List<Entry> items){
  if(items.Count==0)File.Delete(l.Locks);
  else Write(l.Locks,JsonSerializer.SerializeToUtf8Bytes(new Manifest(1,items.ToArray()),json));
 }
 internal static Entry[] Owned(Layout l){
  Plain(l.Locks);
  if(!File.Exists(l.Locks))return [];
  var state=JsonSerializer.Deserialize<Manifest>(Read(l.Locks),json);
  Check(state?.Version==1&&state.Locks?.Length is 1 or 2&&state.Locks.Select(x=>x.Channel).Distinct().Count()==state.Locks.Length,"Invalid Binding Guard record");
  foreach(var entry in state.Locks){
   Check(string.Equals(l.Profile(entry.Channel),entry.Path,StringComparison.OrdinalIgnoreCase),"Binding Guard library changed");
   var root=Path.Combine(l.Backups,"BindingGuard");
   var relative=Path.GetRelativePath(root,entry.SnapshotPath).Split(Path.DirectorySeparatorChar);
   Check(relative.Length==2&&relative[0]!=".."&&relative[1]==entry.Channel+".xml"&&
    Path.GetFullPath(entry.SnapshotPath)==Path.Combine(root,relative[0],relative[1]),"Invalid lock snapshot");
   Plain(entry.Path);Plain(entry.SnapshotPath);
  }
  return state.Locks;
 }
 internal static int Lock(Layout l,string reason,Action guard){
  lock(mutex){
   guard();
   if(!l.Protect||string.IsNullOrEmpty(reason))return 0;
   Check(!File.Exists(l.Journal),"Resolve pending repair first");
   var items=Owned(l).ToList();
   string folder=Path.Combine(l.Backups,"BindingGuard",DateTime.UtcNow.ToString("yyyyMMdd-HHmmssfff")+"-"+Guid.NewGuid().ToString("N"));
   var pending=new List<Entry>();
   foreach(string channel in new[]{"LIVE","PTU"}){
    var path=l.Profile(channel);
    if(!File.Exists(path)||items.Any(e=>e.Channel==channel))continue;
    Plain(path);
    if(File.GetAttributes(path).HasFlag(FileAttributes.ReadOnly))continue;
    using var source=File.OpenRead(path);
    var bytes=Read(path);
    string copy=Path.Combine(folder,channel+".xml");
    Write(copy,bytes);
    pending.Add(new(channel,path,Hash(bytes),DateTime.UtcNow,reason,copy,DiskIdentity.Id(source)));
   }
   foreach(var entry in pending){
    using var source=File.OpenRead(entry.Path);
    guard();Check(l.Protect&&DiskIdentity.Id(source)==entry.Identity&&Digest(entry.Path)==entry.OriginalSha256&&Digest(entry.SnapshotPath)==entry.OriginalSha256,"Bindings changed before lock");
    var flags=File.GetAttributes(entry.Path);
    if(flags.HasFlag(FileAttributes.ReadOnly))continue;
    items.Add(entry);
    Save(l,items);
    try{
     File.SetAttributes(entry.Path,flags|FileAttributes.ReadOnly);
     Check(File.GetAttributes(entry.Path).HasFlag(FileAttributes.ReadOnly),"Read-only protection failed");
    }catch{
     if(File.Exists(entry.Path)&&!File.GetAttributes(entry.Path).HasFlag(FileAttributes.ReadOnly)){
      items.Remove(entry);Save(l,items);
     }
     throw;
    }
    l.Log("Binding Guard locked "+entry.Channel+" · "+reason);
   }
   try{Prune(l);}catch(Exception e){l.Log("Guard retention deferred: "+e.Message);}
   return items.Count;
  }
 }
 internal static void Prune(Layout l){
  var root=Path.Combine(l.Backups,"BindingGuard");
  Plain(root);if(!Directory.Exists(root))return;
  var active=Owned(l).Select(x=>Path.GetDirectoryName(x.SnapshotPath)).ToHashSet(StringComparer.OrdinalIgnoreCase);
  var folders=Directory.GetDirectories(root).Where(f=>System.Text.RegularExpressions.Regex.IsMatch(
   Path.GetFileName(f),@"^\d{8}-\d{9}-[a-f0-9]{32}$")).OrderDescending(StringComparer.Ordinal);
  foreach(var folder in folders.Skip(10)){
   if(active.Contains(folder))continue;
   Plain(folder);
   var files=Directory.GetFileSystemEntries(folder);
   if(files.Any(f=>Path.GetFileName(f) is not ("LIVE.xml" or "PTU.xml")))continue;
   foreach(var file in files){Plain(file);File.Delete(file);}
   Directory.Delete(folder);
  }
 }
 internal static int Unlock(Layout l,string why){
  lock(mutex){
   var entries=Owned(l).ToList();
   int count=entries.Count;
   foreach(var entry in entries.ToArray()){
    bool missing=!Directory.Exists(l.Root(entry.Channel))||!File.Exists(entry.Path);
    if(!missing){
     using var source=File.OpenRead(entry.Path);
     var flags=File.GetAttributes(entry.Path);
     if(DiskIdentity.Id(source)!=entry.Identity)l.Log("Binding Guard left replacement file untouched · "+entry.Channel);
     else if(flags.HasFlag(FileAttributes.ReadOnly)){
      // Only the read-only bit is ours. Never overwrite content during unlock.
      File.SetAttributes(entry.Path,flags&~FileAttributes.ReadOnly);
      Check(!File.GetAttributes(entry.Path).HasFlag(FileAttributes.ReadOnly),"Could not unlock "+entry.Channel);
     }
    }
    entries.Remove(entry);Save(l,entries);
    l.Log(missing
     ? $"Binding Guard removed stale {entry.Channel} lock · channel or file no longer present · {why}"
     : $"Binding Guard released {entry.Channel} · {why}");
   }
   if(count>0)try{Prune(l);}catch(Exception e){l.Log("Guard retention deferred: "+e.Message);}
   return count;
  }
 }
 internal static void PrepareForWrite(Layout l){if(File.Exists(l.Locks))Unlock(l,"StarKeep write");}
 internal static int RecoverIdle(Layout l,bool inGame,string why)=>inGame?0:Unlock(l,why);
 internal static int Reconnected(Layout l,bool inGame,KeeperPads.Device[] pads)=>
  !inGame&&File.Exists(l.Locks)&&Mismatch(l,pads)==null?Unlock(l,"controllers reconnected"):0;
}
