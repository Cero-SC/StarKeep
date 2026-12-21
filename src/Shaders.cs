using System.Globalization;
using System.Text.Json;

internal sealed record ShaderCacheStats(long TotalBytes,int FileCount,int FolderCount) {
 public string FormattedSize=>Shaders.FormatBytes(TotalBytes);
}
internal sealed record ShaderClearResult(bool Blocked,long FreedBytes,int DeletedFiles,int LockedFiles,string Error);
internal sealed record AutoShaderResult {
 public bool Cleared {get;init;}
 public string[] ChangedChannels {get;init;}=[];
 public long FreedBytes {get;init;}
 public int LockedFiles {get;init;}
 public bool BaselineRecorded {get;init;}
 public string Error {get;init;}
}

internal static class Shaders {
 const string CloseGame="Close Star Citizen before clearing shaders.";
 static readonly StringComparer Names=StringComparer.OrdinalIgnoreCase;
 public static string FormatBytes(long bytes)=>bytes switch{
  0=>"Clean (0 B)",
  <1024=>bytes.ToString(CultureInfo.InvariantCulture)+" B",
  <1024*1024=>(bytes/1024d).ToString("F1",CultureInfo.InvariantCulture)+" KB",
  <1024*1024*1024=>(bytes/1048576d).ToString("F2",CultureInfo.InvariantCulture)+" MB",
  _=>(bytes/1073741824d).ToString("F2",CultureInfo.InvariantCulture)+" GB"
 };

 // Walk one level at a time. Only cache roots count towards FolderCount.
 // A skipped or locked child keeps its parents in place without inflating the lock count.
 sealed class Scan(bool delete,Func<bool> stop) {
  public long Bytes;
  public int Files,Folders,Locked;
  public bool Blocked;
  bool Stopped(){
   if(stop?.Invoke()==true)Blocked=true;
   return Blocked;
  }

  public bool Visit(FileSystemInfo entry,int depth=0){
   try{
    Safe.Plain(entry.FullName);
    if(entry is DirectoryInfo directory){
     if(!System.Runtime.CompilerServices.RuntimeHelpers.TryEnsureSufficientExecutionStack()){
      Locked++;
      return false;
     }
     if(depth==2)Folders++;
     bool empty=true;
     foreach(var child in directory.EnumerateFileSystemInfos()){
      if(Blocked)return false;
      if(depth==0){
       if(child is not DirectoryInfo||!child.Name.StartsWith("starcitizen_",StringComparison.OrdinalIgnoreCase))continue;
      }else if(depth==1){
       if(child is not DirectoryInfo||!(Names.Equals(child.Name,"shaders")||Names.Equals(child.Name,"vulkanshadercache")))continue;
      }else if(Names.Equals(child.Name,"GraphicsSettings")||Names.Equals(child.Name,"crashes")){
       empty=false;
       continue;
      }
      if(!Visit(child,depth+1))empty=false;
     }
     if(delete&&depth>=2&&empty){
      if(Stopped())return false;
      Safe.Plain(directory.FullName);
      directory.Delete(false);
     }
     return empty;
    }
    long size=((FileInfo)entry).Length;
    if(delete){
     if(Stopped())return false;
     Safe.Plain(entry.FullName);
     entry.Delete();
    }
    Bytes+=size;
    Files++;
    return true;
   }catch(InvalidDataException){return false;} // Safe.Plain refused a link.
   catch(FileNotFoundException){return true;}
   catch(DirectoryNotFoundException){return true;}
   catch(Exception e) when(e is IOException or UnauthorizedAccessException){
    Locked++;
    return false;
   }
  }
 }

 public static ShaderCacheStats Measure(Layout layout){
  var scan=new Scan(false,null);
  scan.Visit(new DirectoryInfo(layout.Graphics));
  return new(scan.Bytes,scan.Files,scan.Folders);
 }
 public static ShaderClearResult Clear(Layout layout,bool gameRunning)=>Clear(layout,gameRunning,null);
 internal static ShaderClearResult Clear(Layout layout,bool gameRunning,Func<bool> stop){
  if(gameRunning)return new(true,0,0,0,CloseGame);
  var scan=new Scan(true,stop);
  scan.Visit(new DirectoryInfo(layout.Graphics));
  return new(scan.Blocked,scan.Bytes,scan.Files,scan.Locked,scan.Blocked?CloseGame:null);
 }

 public static string ReadBuildFingerprint(Layout layout,string channel){
  if(channel is not ("LIVE" or "PTU"))return null;
  try{
   string root=layout.Root(channel);
   Safe.Plain(root);
   // Skip a manifest that is empty or being written by the launcher.
   return Safe.Hash(Safe.Read(Path.Combine(root,"build_manifest.id")));
  }catch(Exception e) when(e is IOException or UnauthorizedAccessException or InvalidDataException){return null;}
 }
 static Dictionary<string,string> LoadBuilds(string path){
  Safe.Plain(path);
  try{
   var builds=JsonSerializer.Deserialize<Dictionary<string,string>>(Safe.Read(path));
   // A malformed value must never be mistaken for evidence of an upgrade.
   if(builds!=null&&builds.All(p=>(p.Key is "LIVE" or "PTU")&&p.Value is {Length:64}&&p.Value.All(Uri.IsHexDigit)))
    return builds;
  }catch(Exception e) when(e is FileNotFoundException or DirectoryNotFoundException or InvalidDataException or JsonException){}
  return new();
 }
 public static AutoShaderResult CheckAutoClear(Layout layout,bool gameRunning)=>CheckAutoClear(layout,gameRunning,null);
 internal static AutoShaderResult CheckAutoClear(Layout layout,bool gameRunning,Func<bool> stop){
  var result=new AutoShaderResult();
  if(gameRunning||!layout.AutoClearShaders)return result;
  try{
   var current=new Dictionary<string,string>();
   foreach(string channel in new[]{"LIVE","PTU"})
    if(ReadBuildFingerprint(layout,channel) is string fingerprint)current[channel]=fingerprint;
   if(current.Count==0)return result;
   var builds=LoadBuilds(layout.ShaderBuilds);
   var changed=new List<string>();
   bool baseline=false;
   foreach(var (channel,hash) in current){
    if(builds.TryAdd(channel,hash))baseline=true;
    else if(!string.Equals(builds[channel],hash,StringComparison.OrdinalIgnoreCase))changed.Add(channel);
   }
   if(changed.Count!=0){
    if(stop?.Invoke()==true||!layout.AutoClearShaders)return result;
    var clear=Clear(layout,false,stop);
    bool success=!clear.Blocked&&clear.Error==null&&(clear.LockedFiles==0||clear.DeletedFiles>0);
    result=result with{Cleared=success,ChangedChannels=changed.ToArray(),FreedBytes=clear.FreedBytes,
     LockedFiles=clear.LockedFiles,Error=clear.Error};
    // Retain the previous build on a blocked or completely locked pass so we retry.
    if(success)foreach(string channel in changed)builds[channel]=current[channel];
   }
   if(baseline||result.Cleared){
    Safe.Write(layout.ShaderBuilds,JsonSerializer.SerializeToUtf8Bytes(builds));
    result=result with{BaselineRecorded=baseline};
   }
   return result;
  }catch(Exception e) when(e is IOException or UnauthorizedAccessException or InvalidDataException){
   return result with{Error=e.Message};
  }
 }
}
