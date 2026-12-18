using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using static Safe;

internal sealed record ProfileStamp(string Name,string Channel,DateTime Utc,string Sha256);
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
 static ProfileStamp ValidateStamp(string file,string comment,Snapshot state){
  var filename=Path.GetFileName(file);
  if(!filename.StartsWith("SC-Named-",StringComparison.OrdinalIgnoreCase)&&string.IsNullOrEmpty(comment))return null;
  var stamp=JsonSerializer.Deserialize<ProfileStamp>(comment);
  Check(stamp!=null&&stamp.Channel is "LIVE" or "PTU"&&state.Ready(stamp.Channel)
   &&!string.IsNullOrEmpty(stamp.Name)&&stamp.Name==ProfileName(stamp.Name)
   &&stamp.Utc.Kind==DateTimeKind.Utc&&stamp.Sha256==PayloadHash(state),"Invalid named profile or SHA-256 mismatch");
  var date=stamp.Utc.ToString("yyyyMMdd-HHmmss-fff",System.Globalization.CultureInfo.InvariantCulture);
  Check(Regex.IsMatch(filename,@"^SC-Named-"+date+@"-[a-f0-9]{8}--"+stamp.Channel+"--"+Regex.Escape(stamp.Name)+@"\.zip(?:\.tmp)?\z"),"Profile metadata mismatch");
  return stamp;
 }
 public NamedProfile[] Profiles(){
  var names=SelectionNow();
  var items=new List<NamedProfile>();
  foreach(var f in History()){
   bool legacy=Regex.IsMatch(f.Name,@"^SC-Profiles-\d{8}-\d{6}-\d{3}-[a-f0-9]{8}--.+\.zip$");
   if(!legacy&&!f.Name.StartsWith("SC-Named-"))continue;
   try{
    Plain(f.FullName);
    using var locked=f.OpenRead();
    var snapshot=Open(f.FullName,out var stamp);
    var hash=Digest(f.FullName);
    void Add(ProfileStamp s){
     var active=s.Channel=="LIVE"?names.LIVE:names.PTU;
     items.Add(new(s,f.FullName,hash,string.Equals(active,s.Name,StringComparison.OrdinalIgnoreCase)));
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
  return items.OrderByDescending(p=>p.Stamp.Utc).DistinctBy(p=>p.Stamp.Channel+"/"+p.Stamp.Name,StringComparer.OrdinalIgnoreCase).ToArray();
 }
 public void LoadNamed(NamedProfile item,Action idle){
  void Guard(){idle();Check(!File.Exists(l.Journal),"Resolve pending recovery first");}
  Guard();
  var selected=item.Stamp;
  l.Root(selected.Channel);
  Plain(item.FilePath);
  using var locked=File.OpenRead(item.FilePath);
  Check(Digest(item.FilePath)==item.ZipHash,"Profile changed since selection");
  var all=Open(item.FilePath,out var stamp);
  Check((stamp==selected||stamp==null&&DescribeBackup(new(item.FilePath))==selected.Name)
   &&PayloadHash(all)==selected.Sha256&&all.Ready(selected.Channel),"Invalid selected profile");
  var scoped=new Snapshot();
  foreach(var entry in all.Files)
   if(entry.Key.StartsWith(selected.Channel+"/")||entry.Key.StartsWith("Graphics/"))
    scoped.Files.Add(entry.Key,entry.Value);
  RestoreSnapshot(scoped,Guard,true);
  Guard();
  Activate(selected.Channel,selected.Name);
 }
}
