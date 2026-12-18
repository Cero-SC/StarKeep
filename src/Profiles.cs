using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using static Safe;

internal sealed record ProfileStamp(string Name,string Channel,DateTime Utc,string Sha256,bool Safety=false);
internal sealed record NamedProfile(ProfileStamp Stamp,string FilePath,string ZipHash,bool Active);

internal sealed partial class Store {
 const string DefaultName="Base Profile";
 sealed record Selection(string LIVE=DefaultName,string PTU=DefaultName);
 string StateFile=>Path.Combine(l.Home,"active-profiles.json");
 Selection SelectionNow(){
  Plain(StateFile);
  if(!File.Exists(StateFile))return new();
  var state=JsonSerializer.Deserialize<Selection>(Safe.Read(StateFile));
  Check(state!=null&&new[]{state.LIVE,state.PTU}.All(n=>!string.IsNullOrEmpty(n)&&ProfileName(n)==n),"Invalid profile state");
  return state;
 }
 public string Active(string channel)=>channel switch{
  "LIVE"=>SelectionNow().LIVE,"PTU"=>SelectionNow().PTU,_=>throw new InvalidDataException("Unknown channel")
 };
 void Activate(string channel,string name){
  var state=SelectionNow();
  var next=channel=="LIVE"?state with{LIVE=name}:state with{PTU=name};
  Safe.Write(StateFile,JsonSerializer.SerializeToUtf8Bytes(next));
 }
 // ZIP comments travel with cloud copies without adding a writable target to the allowlist.
 static string PayloadHash(Snapshot state)=>Hash(Encoding.UTF8.GetBytes(state.Signature));
 static string StampDate(ProfileStamp stamp)=>stamp.Utc.ToString("yyyyMMdd-HHmmss-fff",System.Globalization.CultureInfo.InvariantCulture);
 static ProfileStamp ValidateStamp(string file,string comment,Snapshot state,bool external){
  var filename=Path.GetFileName(file);
  if(external&&string.IsNullOrEmpty(comment))return null;
  if(!filename.StartsWith("SC-Safety-")&&!filename.StartsWith("SC-Named-",StringComparison.OrdinalIgnoreCase)&&string.IsNullOrEmpty(comment))return null;
  var stamp=JsonSerializer.Deserialize<ProfileStamp>(comment);
  Check(stamp!=null&&stamp.Channel is "LIVE" or "PTU"&&state.Ready(stamp.Channel)
   &&!string.IsNullOrEmpty(stamp.Name)&&stamp.Name==ProfileName(stamp.Name)
   &&stamp.Utc.Kind==DateTimeKind.Utc&&stamp.Sha256==PayloadHash(state),"Invalid named profile or SHA-256 mismatch");
  var date=StampDate(stamp);
  if(stamp.Safety){
   Check(stamp.Name is "Backup before install" or "Autosave","Invalid safety profile");
   var id=stamp.Name=="Autosave"?"":"(?:-"+date+"-[a-f0-9]{8})?";
   Check(external||Regex.IsMatch(filename,"^SC-Safety-"+stamp.Channel+id+"--"+stamp.Name+@"\.zip(?:\.tmp)?\z"),"Invalid safety filename");
   return stamp;
  }
  if(external)return stamp;
  Check(Regex.IsMatch(filename,@"^SC-Named-"+date+@"-[a-f0-9]{8}--"+stamp.Channel+"--"+Regex.Escape(stamp.Name)+@"\.zip(?:\.tmp)?\z"),"Profile metadata mismatch");
  return stamp;
 }
 void PruneInstalls(string channel,string newest){
  try{
   var prefix="SC-Safety-"+channel;
   var slots=History().Where(f=>Regex.IsMatch(f.Name,"^"+prefix+@"(?:-\d{8}-\d{6}-\d{3}-[a-f0-9]{8})?--Backup before install\.zip\z"))
    .OrderByDescending(f=>f.FullName==newest)
    .ThenByDescending(f=>f.Name.StartsWith(prefix+"--")?"":f.Name.Substring(prefix.Length+1,19),StringComparer.Ordinal)
    .ThenByDescending(f=>f.LastWriteTimeUtc);
   foreach(var f in slots.Skip(5)){
    Plain(f.FullName);
    Open(f.FullName,out var stamp);
    Check(stamp is {Safety:true,Name:"Backup before install"}&&stamp.Channel==channel,"Unexpected safety file");
    File.Delete(f.FullName);
   }
  }catch(Exception e){l.Log("Install backup retention deferred: "+e.Message);}
 }
 List<NamedProfile> Revisions(){
  var names=SelectionNow();
  var items=new List<NamedProfile>();
  foreach(var f in History()){
   bool legacy=Regex.IsMatch(f.Name,@"^SC-Profiles-\d{8}-\d{6}-\d{3}-[a-f0-9]{8}--.+\.zip$");
   if(!legacy&&!f.Name.StartsWith("SC-Named-")&&!f.Name.StartsWith("SC-Safety-"))continue;
   try{
    Plain(f.FullName);
    using var locked=f.OpenRead();
    var snapshot=Open(f.FullName,out var stamp);
    var hash=Digest(f.FullName);
    void Add(ProfileStamp s){
     var active=s.Channel=="LIVE"?names.LIVE:names.PTU;
     items.Add(new(s,f.FullName,hash,!s.Safety&&string.Equals(active,s.Name,StringComparison.OrdinalIgnoreCase)));
    }
    if(stamp!=null)Add(stamp);
    // 3.1.1 recorded no channel. Offer each complete channel independently.
    else if(legacy){
     var name=DescribeBackup(f);
     if(ProfileName(name)!=name)continue;
     foreach(var channel in new[]{"LIVE","PTU"})
      if(snapshot.Ready(channel))Add(new(name,channel,f.LastWriteTimeUtc,PayloadHash(snapshot)));
    }
   }catch(Exception e){l.Log("Skipped profile "+f.Name+": "+e.Message);}
  }
  return items;
 }
 public NamedProfile[] Profiles()=>Revisions().OrderByDescending(p=>p.Stamp.Utc)
  .GroupBy(p=>(p.Stamp.Safety?"s/":"n/")+p.Stamp.Channel+"/"+p.Stamp.Name,StringComparer.OrdinalIgnoreCase)
  .SelectMany(g=>g.Take(g.First().Stamp is {Safety:true,Name:"Backup before install"}?5:1))
  .OrderByDescending(p=>p.Stamp.Utc).ToArray();
 static bool Same(string a,string b)=>string.Equals(a,b,StringComparison.OrdinalIgnoreCase);
 Snapshot Verified(NamedProfile item){
  Plain(item.FilePath);
  Check(Same(Path.GetDirectoryName(Path.GetFullPath(item.FilePath)),Path.GetFullPath(l.Backups)),"Not a library profile");
  using var locked=File.OpenRead(item.FilePath);
  Check(Digest(item.FilePath)==item.ZipHash,"Profile changed since selection");
  var all=Open(item.FilePath,out var stamp);
  var selected=item.Stamp;
  Check((stamp==selected||stamp==null&&!selected.Safety&&DescribeBackup(new(item.FilePath))==selected.Name)
   &&PayloadHash(all)==selected.Sha256&&all.Ready(selected.Channel),"Invalid selected profile");
  return all;
 }
 void LibraryReady()=>Check(!File.Exists(l.Journal),"Resolve pending recovery first");
 NamedProfile StoreRevision(Snapshot state,string channel,string name){
  LibraryReady();
  Check(state.Ready(channel),"Incomplete "+channel+" settings");
  var stamp=new ProfileStamp(name,channel,DateTime.UtcNow,PayloadHash(state));
  SaveZip(state,true,"--"+channel+"--"+name,stamp);
  return new(stamp,Latest,latestHash,Same(Active(channel),name));
 }
 NamedProfile[] Editable(NamedProfile item){
  LibraryReady();
  Check(!item.Stamp.Safety,"Safety profiles cannot be edited");
  Verified(item);
  var revisions=Revisions().Where(p=>!p.Stamp.Safety&&p.Stamp.Channel==item.Stamp.Channel&&Same(p.Stamp.Name,item.Stamp.Name)).ToArray();
  Check(revisions.Any(p=>Same(p.FilePath,item.FilePath)&&p.ZipHash==item.ZipHash),"Profile no longer in library");
  return revisions;
 }
 void RemoveRevisions(NamedProfile[] revisions){
  foreach(var p in revisions){
   LibraryReady();
   var snapshot=Verified(p);
   // A legacy, unstamped ZIP may be the only copy of the other channel.
   if(Path.GetFileName(p.FilePath).StartsWith("SC-Profiles-")){
    var other=p.Stamp.Channel=="LIVE"?"PTU":"LIVE";
    if(snapshot.Ready(other)){
     var scoped=snapshot.Scope(other);
     var stamp=new ProfileStamp(p.Stamp.Name,other,p.Stamp.Utc,PayloadHash(scoped));
     SaveZip(scoped,true,"--"+other+"--"+stamp.Name,stamp);
    }
   }
   Check(Digest(p.FilePath)==p.ZipHash,"Revision changed during operation");
   File.Delete(p.FilePath);
  }
 }
 public NamedProfile RenameProfile(NamedProfile item,string newInput){
  var revisions=Editable(item);
  var name=ProfileName(newInput);var old=item.Stamp;
  Check(name.Length>0&&name!=old.Name,"Choose a different valid name");
  Check(Same(name,old.Name)||!Profiles().Any(p=>!p.Stamp.Safety&&p.Stamp.Channel==old.Channel&&Same(p.Stamp.Name,name)),"Profile name already in use");
  var renamed=StoreRevision(Verified(item),old.Channel,name);
  RemoveRevisions(revisions);
  if(Same(Active(old.Channel),old.Name))Activate(old.Channel,name);
  Index();
  return renamed with{Active=Same(Active(old.Channel),name)};
 }
 public void DeleteProfile(NamedProfile item){
  RemoveRevisions(Editable(item));
  if(Same(Active(item.Stamp.Channel),item.Stamp.Name))Activate(item.Stamp.Channel,DefaultName);
  Index();
 }
 public void ExportProfile(NamedProfile item,string destinationPath){
  var path=Path.GetFullPath(destinationPath);
  Plain(item.FilePath);Plain(path);
  Check(Same(Path.GetExtension(path),".zip")&&!Same(path,item.FilePath),"Choose another ZIP file");
  Check(!Same(Path.GetDirectoryName(path),Path.GetFullPath(l.Backups))||!File.Exists(path),"Cannot overwrite a library backup");
  using var input=File.OpenRead(item.FilePath);
  Verified(item);
  Directory.CreateDirectory(Path.GetDirectoryName(path));
  var tmp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
  Plain(tmp);
  try{
   using(var output=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){input.CopyTo(output);output.Flush(true);}
   Check(Digest(tmp)==item.ZipHash,"Export verification failed");
   Plain(path);
   if(File.Exists(path))Safe.Replace(tmp,path,null);else File.Move(tmp,path);
  }finally{if(File.Exists(tmp))File.Delete(tmp);}
 }
 public NamedProfile ImportProfile(string sourcePath,string channelOverride=null,string nameOverride=null){
  LibraryReady();
  var all=Open(sourcePath,out var stamp,true);
  var channel=channelOverride??stamp?.Channel??(all.Ready("LIVE")?"LIVE":"PTU");
  l.Root(channel);
  Check(all.Ready(channel),"No complete "+channel+" profile in this ZIP");
  var stem=ProfileName(nameOverride??stamp?.Name??Path.GetFileNameWithoutExtension(sourcePath));
  if(stem.Length==0)stem="Imported Profile";
  var used=Profiles().Where(p=>p.Stamp.Channel==channel&&!p.Stamp.Safety).Select(p=>p.Stamp.Name)
   .Append(Active(channel)).ToHashSet(StringComparer.OrdinalIgnoreCase);
  var name=stem;
  for(int i=2;used.Contains(name);i++){
   string suffix=" ("+i+")";
   int length=Math.Min(stem.Length,48-suffix.Length);
   if(char.IsHighSurrogate(stem[length-1]))length--;
   name=stem[..length]+suffix;
  }
  var imported=StoreRevision(all.Scope(channel),channel,name);
  Index();
  return imported;
 }
 public void LoadNamed(NamedProfile item,Action idle){
  void Guard(){idle();Check(!File.Exists(l.Journal),"Resolve pending recovery first");}
  Guard();
  var selected=item.Stamp;
  l.Root(selected.Channel);
  var all=Verified(item);
  RestoreSnapshot(all.Scope(selected.Channel),Guard,true,selected.Channel,"Backup before install");
  Guard();
  if(!selected.Safety)Activate(selected.Channel,selected.Name);
 }
 void SaveSafety(Snapshot before,string channel,string name){
  var scoped=before.Scope(channel);
  Check(scoped.Ready(channel),"Cannot protect incomplete "+channel+" settings");
  SaveZip(scoped,true,"",new(name,channel,DateTime.UtcNow,PayloadHash(scoped),true));
 }
 public static string[] DiffSummary(Snapshot before,Snapshot after,string channel){
  var old=before.Scope(channel).Files;var current=after.Scope(channel).Files;
  var lines=new List<string>();
  static string Clean(string s)=>s.Replace('\r',' ').Replace('\n',' ').Replace('\t',' ');
  static Dictionary<string,string> Fields(string file,byte[] bytes){
   var values=new Dictionary<string,string>(StringComparer.Ordinal);
   if(bytes==null)return values;
   if(Same(file,"attributes.xml")){
    using var xml=System.Xml.XmlReader.Create(new MemoryStream(bytes),new System.Xml.XmlReaderSettings{
     DtdProcessing=System.Xml.DtdProcessing.Prohibit,XmlResolver=null});
    while(xml.Read())if(xml.NodeType==System.Xml.XmlNodeType.Element&&xml.LocalName=="Attr"&&
     xml.GetAttribute("name") is string name&&xml.GetAttribute("value") is string value)values[name]=value;
   }else if(Same(file,"GraphicsSettings.json")){
    using var json=JsonDocument.Parse(Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF'));
    if(json.RootElement.ValueKind==JsonValueKind.Object)
     foreach(var p in json.RootElement.EnumerateObject())
      values[p.Name]=p.Value.ValueKind==JsonValueKind.String?p.Value.GetString():p.Value.GetRawText();
   }else if(file.EndsWith(".cfg",StringComparison.OrdinalIgnoreCase)){
    using var reader=new StringReader(Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF'));
    while(reader.ReadLine() is string raw){
     var line=raw.Trim();int split=line.IndexOf('=');
     if(split<=0||line[0] is '#' or ';'||line.StartsWith("//")||line.StartsWith("--"))continue;
     values[line[..split].Trim()]=line[(split+1)..].Trim();
    }
   }
   return values;
  }
  foreach(var key in old.Keys.Union(current.Keys,StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase)){
   old.TryGetValue(key,out var a);current.TryGetValue(key,out var b);
   if(a!=null&&b!=null&&a.AsSpan().SequenceEqual(b))continue;
   string file=Path.GetFileName(key);
   int start=lines.Count;
   if(!key.Contains("/Controls/Mappings/",StringComparison.OrdinalIgnoreCase)){
    var left=Fields(file,a);var right=Fields(file,b);
    foreach(var name in left.Keys.Union(right.Keys).Order(StringComparer.Ordinal)){
     bool had=left.TryGetValue(name,out var prior),has=right.TryGetValue(name,out var next);
     if(prior==next)continue;
     var detail=!had?"added: "+next:!has?"removed: "+prior:prior+" → "+next;
     lines.Add(Clean($"{file} · {name}: {detail}"));
    }
   }
   if(start==lines.Count)lines.Add((a==null?"Added ":b==null?"Removed ":"Updated ")+file);
  }
  return lines.ToArray();
 }
 internal sealed record TransferPlan(string Source,string Target,bool Mismatch,string Signature);
 internal TransferPlan PlanTransfer(string source,Action idle){
  idle();l.Root(source);
  Check(l.BothInstalled&&!File.Exists(l.Journal),"Install both channels and resolve recovery first.");
  string target=source=="LIVE"?"PTU":"LIVE";
  var all=Read();
  Check(all.Ready(source)&&all.Ready(target),"Both channels need initialized settings.");
  string[] Order(string ch)=>Bindings.Order(all.Files[ch+"/USER/Client/0/Profiles/default/actionmaps.xml"]);
  return new(source,target,!Order(source).SequenceEqual(Order(target)),all.Signature);
 }
 internal void Transfer(TransferPlan plan,Action idle){
  void Guard(){
   idle();Check(l.BothInstalled&&!File.Exists(l.Journal),"Both channels must be installed and recovery complete.");
  }
  Guard();
  Check(PlanTransfer(plan.Source,idle)==plan,"Settings changed. Reopen Transfer Settings.");
  var current=Read();
  Check(current.Signature==plan.Signature,"Settings changed. Reopen Transfer Settings.");
  var source=current.Scope(plan.Source,false);
  var mapped=new Snapshot();
  foreach(var (key,bytes) in source.Files)mapped.Files.Add(plan.Target+key[plan.Source.Length..],bytes);
  RestoreSnapshot(mapped,Guard,true,plan.Target,"Autosave",plan.Signature);
 }
}
