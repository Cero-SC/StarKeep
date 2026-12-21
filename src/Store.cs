using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;

internal sealed record Layout(string Home,string Base,string Graphics) {
 public static Layout Installed(bool migrate=true) {
  var app=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
  string home=Path.Combine(app,"StarKeep");
  if(migrate)MigrateLegacyData(Path.Combine(app,"SC Settings Keeper"),home);
  return new(home,Discovery.AutoLibrary(home),Path.Combine(app,"Star Citizen"));
 }
 internal static void MigrateLegacyData(string legacyRoot,string targetRoot){
  string marker=Path.Combine(targetRoot,"migration-v1.done");
  if(File.Exists(marker)||!Directory.Exists(legacyRoot))return;
  bool failed=false;
  // Exists hides access errors. Only missing optional sources can be ignored.
  static bool Present(string path){
   try{_=File.GetAttributes(path);return true;}
   catch(FileNotFoundException){return false;}catch(DirectoryNotFoundException){return false;}
  }
  static bool Recoverable(Exception e)=>e is IOException or UnauthorizedAccessException or InvalidDataException;
  static bool Excluded(string name)=>name.StartsWith(".stage-",StringComparison.OrdinalIgnoreCase)||
   Regex.IsMatch(name,@"^(?:migration-v1\.done|Versions|Updates|Interface|Keeper\.ps1|README.*\.txt|startup-checks\.txt|pending-repair\.json|guard-locks\.json)$|\.(?:log|tmp|bak)$",
    RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
  void CopyOne(string source,string destination){
   try{
    if(File.Exists(destination)||!Present(source))return;
    Safe.Plain(source);Safe.Plain(destination);
    Directory.CreateDirectory(Path.GetDirectoryName(destination));
    using var input=new FileStream(source,FileMode.Open,FileAccess.Read,FileShare.ReadWrite);
    string staging=destination+"."+Guid.NewGuid().ToString("N")+".tmp";
    var output=new FileStream(staging,FileMode.CreateNew,FileAccess.Write,FileShare.None);
    try{
     using(output){input.CopyTo(output);output.Flush(true);}
     File.Move(staging,destination,false);
     if(!File.Exists(destination))failed=true;
    }finally{if(File.Exists(staging))File.Delete(staging);}
   }catch(Exception e) when(Recoverable(e)){failed=true;}
  }
  void CopyTree(string source,string destination){
   try{
    if(!Present(source))return;
    Safe.Plain(source);Safe.Plain(destination);
    Directory.CreateDirectory(destination);
    foreach(var entry in Directory.EnumerateFileSystemEntries(source)){
     string name=Path.GetFileName(entry);
     if(Excluded(name))continue;
     string target=Path.Combine(destination,name);
     if(Directory.Exists(entry))CopyTree(entry,target);
     else CopyOne(entry,target);
    }
   }catch(Exception e) when(Recoverable(e)){failed=true;}
  }
  var oldPath=Path.TrimEndingDirectorySeparator(Path.GetFullPath(legacyRoot))+Path.DirectorySeparatorChar;
  var newPath=Path.TrimEndingDirectorySeparator(Path.GetFullPath(targetRoot))+Path.DirectorySeparatorChar;
  if(oldPath.StartsWith(newPath,StringComparison.OrdinalIgnoreCase)||newPath.StartsWith(oldPath,StringComparison.OrdinalIgnoreCase))return;
  foreach(string name in new[]{"controllers.json","active-profiles.json","sync-folder.txt","library-folder.txt",
   "verified-input-order.txt","binding-guard.txt","disable-profile-change-notify","disable-auto-update-check","disable-auto-clear-shaders",
   "pause-auto-rebind","guard-disabled","disable-mismatch-lock","use-windows-notification"})
   CopyOne(Path.Combine(legacyRoot,name),Path.Combine(targetRoot,name));
  foreach(string name in new[]{"Backups","Adjusted controls"})
   CopyTree(Path.Combine(legacyRoot,name),Path.Combine(targetRoot,name));
  if(failed)return;
  try{
   Safe.Write(marker,"1"u8.ToArray(),createOnly:true);
  }catch(Exception e) when(Recoverable(e)){ /* Retry on the next normal start. */ }
 }
 public string LibraryFile=>Path.Combine(Home,"library-folder.txt");
 public string Backups=>Path.Combine(Home,"Backups");
 public string Journal=>Path.Combine(Home,"pending-repair.json");
 public string Trust=>Path.Combine(Home,"verified-input-order.txt");
 public string Locks=>Path.Combine(Home,"guard-locks.json");
 public string Master=>Path.Combine(Home,"binding-guard.txt");
 public string NoLock=>Path.Combine(Home,"disable-mismatch-lock");
 public string Controllers=>Path.Combine(Home,"controllers.json");
 public string Snapshots=>Path.Combine(Backups,"Snapshots");
 public bool GuardEnabled=>File.Exists(Master)?File.ReadAllText(Master).Trim()=="on":!File.Exists(Pause);
 public bool Rebind=>GuardEnabled&&!File.Exists(Pause);
 public bool Protect=>GuardEnabled&&!File.Exists(NoLock);
 public string Pause=>Path.Combine(Home,"pause-auto-rebind");
 public string Updates=>Path.Combine(Home,"Updates");
 public string NoAutoUpdate=>Path.Combine(Home,"disable-auto-update-check");
 public bool AutoUpdateCheck=>!File.Exists(NoAutoUpdate);
 public string NoAutoClearShaders=>Path.Combine(Home,"disable-auto-clear-shaders");
 public bool AutoClearShaders=>!File.Exists(NoAutoClearShaders);
 public string ShaderBuilds=>Path.Combine(Home,"shader-builds.json");
 public string NoNotify=>Path.Combine(Home,"disable-profile-change-notify");
 public bool NotifyChanges=>!File.Exists(NoNotify);
 public bool BothInstalled=>File.Exists(Profile("LIVE"))&&File.Exists(Profile("PTU"));
 public string Cloud=>Path.Combine(Home,"sync-folder.txt");
 public string Signal=>Path.Combine(Home,"use-windows-notification");
 public string Root(string key)=>Path.Combine(Base,key is "LIVE" or "PTU"?key:throw new InvalidDataException("Unknown channel"));
 public string Profile(string key)=>Path.Combine(Root(key),@"USER\Client\0\Profiles\default\actionmaps.xml");
 public void Log(string text){
  try{File.AppendAllText(Path.Combine(Home,"v3-session.log"),DateTime.UtcNow.ToString("O")+" "+text+Environment.NewLine);}catch(IOException){}
 }
}
internal static class Safe {
 public static void Check(bool ok,string why){if(!ok)throw new InvalidDataException(why);}
 public static string Hash(byte[] b)=>Convert.ToHexString(SHA256.HashData(b));
 public static string Digest(string path){Plain(path);using var f=File.OpenRead(path);return Convert.ToHexString(SHA256.HashData(f));}
 public static void Plain(string file){
  for(string p=Path.GetFullPath(file);p!=null;p=Path.GetDirectoryName(p)){
   try{Check(!File.GetAttributes(p).HasFlag(FileAttributes.ReparsePoint),"Linked file or folder");}
   catch(FileNotFoundException){}catch(DirectoryNotFoundException){}
  }
 }
 public static byte[] Read(string file,FileShare share=FileShare.Read){
  Plain(file);using var f=new FileStream(file,FileMode.Open,FileAccess.Read,share);
  Check(f.Length>0 && f.Length<=8388608,"Invalid profile size");
  var b=new byte[(int)f.Length]; f.ReadExactly(b);Check(f.ReadByte()==-1,"File changed");return b;
 }
 public static void Validate(string key,byte[] bytes){
  bool cfg=key.EndsWith(".cfg",StringComparison.OrdinalIgnoreCase);
  if(cfg||key.EndsWith(".chf",StringComparison.OrdinalIgnoreCase)){
   Check(bytes.Length is >0 and <=8388608,"Invalid settings size");
   if(!cfg)return;
   Check(!bytes.Contains((byte)0),"NUL in configuration");
   try{_=new UTF8Encoding(false,true).GetString(bytes);}
   catch(DecoderFallbackException e){throw new InvalidDataException("Invalid UTF-8 configuration",e);}
  }else if(key.EndsWith(".xml",StringComparison.OrdinalIgnoreCase)){
   using var x=XmlReader.Create(new MemoryStream(bytes),new XmlReaderSettings{DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null});
   while(x.Read()){}
  }else if(key.EndsWith(".json")){
   using var json=JsonDocument.Parse(bytes.AsMemory(bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble)?3:0));
  }
 }
 // Restricted Windows test tokens may lack WRITE_DAC for the metadata merge.
 [ThreadStatic] internal static string FixtureRoot;
 public static void Replace(string source,string destination,string backup){
  bool InFixture(string path)=>FixtureRoot!=null&&Path.GetFullPath(path).StartsWith(FixtureRoot+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase);
  if(InFixture(source)&&InFixture(destination)&&(backup==null||InFixture(backup)))
   File.Replace(source,destination,backup,ignoreMetadataErrors:true);
  else File.Replace(source,destination,backup);
 }
 public static void Write(string path,byte[] data,Action guard=null,Action committed=null,bool createOnly=false){
  Plain(path);Directory.CreateDirectory(Path.GetDirectoryName(path));
  var tmp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
  try{
   using(var f=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){f.Write(data);f.Flush(true);}
   Check(Digest(tmp)==Hash(data),"Staged file mismatch");Plain(path);guard?.Invoke();
   if(!createOnly&&File.Exists(path))Replace(tmp,path,null);else File.Move(tmp,path);
   // The replacement has landed even if verification or cleanup subsequently fails.
   committed?.Invoke();
   Check(Digest(path)==Hash(data),"Write verification failed");
  }finally{File.Delete(tmp);}
 }
 public static void Text(string path,string text)=>Write(path,Encoding.UTF8.GetBytes(text));
}
internal sealed class Snapshot {
 public SortedDictionary<string,byte[]> Files=new(StringComparer.OrdinalIgnoreCase);
 public string Signature=>string.Join("\n",Files.Select(e=>e.Key+"="+Safe.Hash(e.Value)));
 public Snapshot Scope(string channel,bool graphics=true){
  var result=new Snapshot();
  foreach(var (key,value) in Files)
   if(key.StartsWith(channel+"/",StringComparison.OrdinalIgnoreCase)||graphics&&key.StartsWith("Graphics/"))result.Files.Add(key,value);
  return result;
 }
 public bool Ready(string channel)=>Files.ContainsKey(channel+"/USER/Client/0/Profiles/default/actionmaps.xml") &&
  (Files.ContainsKey(channel+"/USER/Client/0/Profiles/default/attributes.xml")||Files.ContainsKey(channel+"/USER/Client/0/game.cfg"));
}
internal sealed class Stability {
 string previous; int matches;
 public bool Accept(Snapshot x,string ch,int count){
  if(!x.Ready(ch)){Reset();return false;}
  var signature=x.Signature;
  matches=signature==previous?matches+1:1; previous=signature;return matches>=count;
 }
 public void Reset(){previous=null;matches=0;}
}
internal sealed partial class Store {
 readonly Layout l;
 public string Latest {get;private set;}
 string known,latestHash;
 internal int LastChangeCount {get;private set;}
 // Signature lines contain validated paths and a fixed-width SHA-256 suffix.
 internal static int Changes(string before,string after){
  var old=(before??"").Split('\n',StringSplitOptions.RemoveEmptyEntries).ToHashSet();
  var current=after.Split('\n');
  old.SymmetricExceptWith(current);
  return old.Select(line=>line[..^65]).Distinct(StringComparer.OrdinalIgnoreCase).Count();
 }
 public Store(Layout paths){l=paths;Directory.CreateDirectory(l.Backups);Index();}
 static readonly string[] defaults={"game.cfg","Profiles/default/actionmaps.xml","Profiles/default/attributes.xml","Profiles/default/profile.xml","Profiles/savedfavorites.xml"};
 public FileInfo[] History()=>new DirectoryInfo(l.Backups).GetFiles("SC-*.zip").Where(f=>Regex.IsMatch(f.Name,@"^SC-(?:(Profiles|LIVE|Named)-\d|Safety-(LIVE|PTU)(?:-\d{8}-\d{6}-\d{3}-[a-f0-9]{8})?--)")).OrderByDescending(x=>x.LastWriteTimeUtc).ToArray();
 readonly Dictionary<(string Path,long Size,long Ticks),string> rows=new();
 internal int RowValidations {get;private set;}
 public string[] HistoryRows(){
  var retained=new HashSet<(string,long,long)>();
  var result=new List<string>();
  foreach(var f in History()){
   var key=(f.FullName,f.Length,f.LastWriteTimeUtc.Ticks);
   retained.Add(key);
   if(!rows.TryGetValue(key,out var row)){
    try{
     RowValidations++;
     Open(f.FullName);
     row=$"{f.FullName}|{f.LastWriteTime:MMM d, yyyy    h:mm:ss tt}|{DescribeBackup(f)}|{f.Length/1024.0:N1} KB";
     rows[key]=row;
    }catch(Exception e) when(e is InvalidDataException or JsonException or XmlException){rows[key]=null;continue;}
     catch(Exception){continue;}
   }
   if(row!=null)result.Add(row);
   if(result.Count==20)break;
  }
  foreach(var key in rows.Keys.Where(k=>!retained.Contains(k)).ToArray())rows.Remove(key);
  return result.ToArray();
 }
 public static string ProfileName(string input){
  var invalid=Path.GetInvalidFileNameChars();
  var clean=new string((input??"").Where(c=>!invalid.Contains(c)&&!char.IsControl(c)&&
   char.GetUnicodeCategory(c)!=System.Globalization.UnicodeCategory.Format).ToArray());
  clean=Regex.Replace(clean,@"\s+"," ").Trim(' ','.');
  if(clean.Length>48)clean=clean[..(char.IsHighSurrogate(clean[47])?47:48)].TrimEnd(' ','.');
  if(Regex.IsMatch(clean,@"^(CON|PRN|AUX|NUL|CLOCK\$|CONIN\$|CONOUT\$|COM[0-9¹²³]|LPT[0-9¹²³]) *(?:\.|$)",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant))return "";
  return clean;
 }
 public static string DescribeBackup(FileInfo file){
  if(file.Name.StartsWith("SC-Safety-"))return Path.GetFileNameWithoutExtension(file.Name).Split("--")[1];
  var match=Regex.Match(file.Name,@"^SC-(?:Profiles|Named)-\d{8}-\d{6}-\d{3}-[a-f0-9]{8}--(.+)\.zip$");
  if(file.Name.StartsWith("SC-Named-") && match.Success && Regex.IsMatch(match.Groups[1].Value,@"^(LIVE|PTU)--"))return match.Groups[1].Value[(match.Groups[1].Value.IndexOf("--")+2)..];
  return match.Success?match.Groups[1].Value:file.Name.StartsWith("SC-LIVE-")?"LIVE":"Settings snapshot";
 }
 public void Index(){
  Latest=History().FirstOrDefault(f=>!f.Name.StartsWith("SC-Safety-"))?.FullName;known=latestHash=null;
  if(Latest!=null)try{latestHash=Safe.Digest(Latest);known=Open(Latest).Signature;}catch{known=null;}
 }
 string Target(string key){
  Safe.Check(!key.Contains('\\')&&!key.Contains(':')&&!key.Any(char.IsControl) && key.Split('/').All(x=>x.Length>0 && x.TrimEnd(' ','.')==x && !Regex.IsMatch(x,@"^(?:con|prn|aux|nul|conin\$|conout\$|clock\$|com[\d¹²³]|lpt[\d¹²³]) *(\.|$)",RegexOptions.IgnoreCase)),"Unsafe snapshot path");
  string path;
  if(Regex.IsMatch(key,@"^(LIVE|PTU)/(?:USER\.cfg|USER/Client/0/(CustomCharacters/[^/]+\.chf|game\.cfg|Profiles/(default/(actionmaps|attributes|profile)\.xml|savedfavorites\.xml)|Controls/Mappings/[^/]+\.xml))\z",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant))
   path=Path.Combine(l.Base,key.Replace('/','\\'));
  else if(Regex.IsMatch(key,@"^Graphics/starcitizen_[^/]+/GraphicsSettings/GraphicsSettings\.json\z"))
   path=Path.Combine(l.Graphics,key[9..].Replace('/','\\'));
  else throw new InvalidDataException("Unexpected snapshot entry");
  Safe.Plain(path);return path;
 }
 public Snapshot Read(string only=null){
  var state=new Snapshot();
  void Add(string key){
   var file=Target(key);if(!File.Exists(file))return;
   // A launch reader must not prevent a concurrent atomic replacement.
   var b=Safe.Read(file,only==null?FileShare.Read:FileShare.ReadWrite|FileShare.Delete);
   Safe.Validate(key,b);state.Files.Add(key,b);
  }
  foreach(string ch in new[]{"LIVE","PTU"}){
   if(only!=null&&only!=ch)continue;
   var prefix=ch+"/USER/Client/0/";
   foreach(var key in defaults)Add(prefix+key);
   Add(ch+"/USER.cfg");
   foreach(var (sub,pattern) in new[]{("Controls/Mappings","*.xml"),("CustomCharacters","*.chf")}){
    var dir=Path.Combine(l.Root(ch),"USER","Client","0",sub);
    Safe.Plain(dir);
    if(Directory.Exists(dir))foreach(var f in Directory.EnumerateFiles(dir,pattern))Add(prefix+sub+"/"+Path.GetFileName(f));
   }
  }
  if(Directory.Exists(l.Graphics))foreach(var d in Directory.EnumerateDirectories(l.Graphics,"starcitizen_*"))
   Add("Graphics/"+Path.GetFileName(d)+"/GraphicsSettings/GraphicsSettings.json");
  return state;
 }
 internal bool SaveLaunch(Snapshot captured,string channel){
  var state=captured.Scope(channel);
  Safe.Check(state.Ready(channel),"Incomplete launch settings");
  foreach(var file in History().Where(IsAuto)){
   Snapshot previous;
   try{previous=Open(file.FullName);}
   catch(Exception e) when(e is IOException or InvalidDataException or XmlException or JsonException){
    l.Log("Unreadable launch baseline: "+file.Name);break;
   }
   if(!previous.Ready(channel))continue;
   if(previous.Scope(channel).Signature==state.Signature)return false;
   break;
  }
  return Save(state,true);
 }
 static bool IsAuto(FileInfo f)=>Regex.IsMatch(f.Name,@"^SC-Profiles-\d{8}-\d{6}-\d{3}-[a-f0-9]{8}\.zip$");
 internal void PruneAutoBackups(){
  foreach(var old in History().Where(IsAuto).Skip(20)){
   Safe.Plain(old.FullName);
   if(old.FullName!=Latest)File.Delete(old.FullName);
  }
 }
 public Snapshot Open(string file)=>Open(file,out _);
 Snapshot Open(string file,out ProfileStamp stamp,bool external=false){
  Safe.Plain(file);using var z=ZipFile.OpenRead(file);var state=new Snapshot();long total=0;
  Safe.Check(z.Entries.Count>0 && z.Entries.Count<=4096,"Invalid ZIP");
  foreach(var e in z.Entries){
   var key=e.FullName;Target(key);
   Safe.Check(e.Length>0 && e.Length<=8388608 && (total+=e.Length)<=268435456 && !state.Files.ContainsKey(key),"Duplicate or invalid entry");
   using var stream=e.Open();var b=new byte[(int)e.Length];stream.ReadExactly(b);Safe.Check(stream.ReadByte()==-1,"Entry too large");
   Safe.Validate(key,b);state.Files.Add(key,b);
  }
  stamp=ValidateStamp(file,z.Comment,state,external);
  return state;
 }
 public bool Save(Snapshot state,bool force=false)=>SaveZip(state,force,"");
 public void SaveNamed(Snapshot state,string input,string channel){
  var name=ProfileName(input);
  l.Root(channel);
  Safe.Check(!File.Exists(l.Journal),"Resolve pending recovery first");
  Safe.Check(name.Length>0,"Enter a valid profile name.");
  Safe.Check(state.Ready(channel),"Incomplete "+channel+" settings");
  var stamp=new ProfileStamp(name,channel,DateTime.UtcNow,PayloadHash(state));
  SaveZip(state,true,"--"+channel+"--"+name,stamp);
  Activate(channel,name);
 }
 bool SaveZip(Snapshot state,bool force,string suffix,ProfileStamp stamp=null){
  Safe.Check(state.Files.Count>0,"No settings available");
  var signature=state.Signature;
  if(!force && signature==known && File.Exists(Latest) && Safe.Digest(Latest)==latestHash)return false;
  Safe.Plain(l.Backups);var path=Path.Combine(l.Backups,(stamp==null?"SC-Profiles-":"SC-Named-")+(stamp?.Utc??DateTime.UtcNow).ToString("yyyyMMdd-HHmmss-fff",System.Globalization.CultureInfo.InvariantCulture)+"-"+Guid.NewGuid().ToString("N")[..8]+suffix+".zip");
  bool safety=stamp?.Safety==true,rolling=safety&&stamp.Name=="Autosave";
  if(safety){
   var id=rolling?"":"-"+StampDate(stamp)+"-"+Guid.NewGuid().ToString("N")[..8];
   path=Path.Combine(l.Backups,$"SC-Safety-{stamp.Channel}{id}--{stamp.Name}.zip");
  }
  Safe.Plain(path);
  var tmp=path+".tmp";
  try{
   Safe.Plain(tmp);
   if(rolling&&File.Exists(tmp))File.Delete(tmp); // Abandoned staging file. The committed slot is still intact.
   using(var z=ZipFile.Open(tmp,ZipArchiveMode.Create)){
    if(stamp!=null)z.Comment=JsonSerializer.Serialize(stamp);
    foreach(var (key,data) in state.Files){using var s=z.CreateEntry(key).Open();s.Write(data);}
   }
   using(var f=new FileStream(tmp,FileMode.Open,FileAccess.Write,FileShare.None))f.Flush(true);
   Safe.Check(Open(tmp,out var recorded).Signature==signature && recorded==stamp,"Local ZIP verification failed");
   var hash=Safe.Digest(tmp);
   if(rolling&&File.Exists(path))Safe.Replace(tmp,path,null);else File.Move(tmp,path);
   Safe.Check(hash==Safe.Digest(path),"Local ZIP changed");
   if(safety){
    if(!rolling)PruneInstalls(stamp.Channel,path);
    return true;
   }
   LastChangeCount=Changes(known,signature);
   Latest=path;latestHash=hash;known=signature;
   if(stamp==null)try{PruneAutoBackups();}catch(Exception e){l.Log("Backup retention deferred: "+e.Message);}
   return true;
  }finally{File.Delete(tmp);}
 }
 public bool Copy(string folder,Action syncing){
  if(string.IsNullOrWhiteSpace(folder)||Latest==null)return false;
  folder=Discovery.CloudFolder(l,folder);
  Safe.Check(Directory.Exists(folder),"Cloud folder unavailable");
  Safe.Check(known!=null && Safe.Digest(Latest)==latestHash,"Unverified local ZIP");
  var dest=Path.Combine(folder,Path.GetFileName(Latest));
  if(File.Exists(dest)){Safe.Check(Safe.Digest(dest)==latestHash,"Different destination file");return false;}
  var tmp=dest+"."+Guid.NewGuid().ToString("N")+".tmp";
  try{syncing?.Invoke();File.Copy(Latest,tmp);Safe.Check(Safe.Digest(tmp)==latestHash,"Copy mismatch");File.Move(tmp,dest);return true;}
  finally{File.Delete(tmp);}
 }
 public void Restore(string file,Action idle){
  void Guard(){idle();Safe.Check(!File.Exists(l.Journal),"Resolve pending recovery first");}
  Guard();RestoreSnapshot(Open(file),Guard);
 }
 void RestoreSnapshot(Snapshot state,Action Guard,bool strict=false,string channel=null,string slot=null,string expected=null){
  Guard();
  var plan=state.Files.Select(e=>(path:Target(e.Key),e.Key,e.Value)).Where(x=>!x.Key.StartsWith("Graphics/")||Directory.Exists(Path.GetDirectoryName(x.path))).ToArray();
  Safe.Check(plan.Length>0,"No matching settings");
  Safe.Check(!strict||plan.Length==state.Files.Count,"Missing graphics destination");
  var before=Read();
  var originals=plan.Select(x=>before.Files.TryGetValue(x.Key,out var bytes)?bytes:
   File.Exists(x.path)?Safe.Read(x.path):null).ToArray();
  Guard();
  Safe.Check(expected==null||expected==before.Signature,"Settings changed. Reopen Transfer Settings.");
  Save(before);
  if(slot!=null){Guard();SaveSafety(before,channel,slot);}
  var changes=plan.Where(x=>x.Key.EndsWith("/actionmaps.xml",StringComparison.OrdinalIgnoreCase)
   &&before.Files.TryGetValue(x.Key,out var old)&&!old.SequenceEqual(x.Value)).ToArray();
  if(plan.Any(x=>x.Key.EndsWith("/actionmaps.xml",StringComparison.OrdinalIgnoreCase))){
   Guard();BindingGuard.PrepareForWrite(l);
  }
  using var capture=BindHistory.Capture(l,changes.ToDictionary(x=>x.Key.Split('/')[0].ToUpperInvariant(),x=>before.Files[x.Key]));
  int written=0;
  try{
   foreach(var entry in plan){
    var old=originals[written];
    Safe.Write(entry.path,entry.Value,()=>{
     Guard();
     Safe.Check(File.Exists(entry.path)==(old!=null)&&(old==null||Safe.Digest(entry.path)==Safe.Hash(old)),
      "Concurrent edit. Restore stopped. Previous ZIP retained.");
    },()=>written++,createOnly:old==null);
   }
   Guard();
   var after=Read();
   Safe.Check(plan.All(x=>after.Files.TryGetValue(x.Key,out var data)&&Safe.Hash(data)==Safe.Hash(x.Value)),"Restore verification failed");
   Guard();
   Save(after);
   capture?.Complete();
  }catch(Exception error){
   var issues=new List<string>();
   while(written>0){
    var entry=plan[--written];
    var old=originals[written];
    try{
     void Unchanged()=>Safe.Check(Safe.Digest(entry.path)==Safe.Hash(entry.Value),"concurrent edit preserved");
     Unchanged();
     if(old==null)File.Delete(entry.path);
     else if(!old.AsSpan().SequenceEqual(entry.Value))Safe.Write(entry.path,old,Unchanged);
    }catch(Exception e){issues.Add(entry.Key+" ("+e.Message+")");}
   }
   if(issues.Count>0)throw new IOException(error.Message+" Rollback incomplete: "+string.Join(", ",issues),error);
   throw;
  }
 }
}
