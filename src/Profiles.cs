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
 static ProfileStamp ValidateStamp(string file,string comment,Snapshot state){
  var filename=Path.GetFileName(file);
  if(!filename.StartsWith("SC-Safety-")&&!filename.StartsWith("SC-Named-",StringComparison.OrdinalIgnoreCase)&&string.IsNullOrEmpty(comment))return null;
  var stamp=JsonSerializer.Deserialize<ProfileStamp>(comment);
  Check(stamp!=null&&stamp.Channel is "LIVE" or "PTU"&&state.Ready(stamp.Channel)
   &&!string.IsNullOrEmpty(stamp.Name)&&stamp.Name==ProfileName(stamp.Name)
   &&stamp.Utc.Kind==DateTimeKind.Utc&&stamp.Sha256==PayloadHash(state),"Invalid named profile or SHA-256 mismatch");
  if(stamp.Safety){
   var slot=$"SC-Safety-{stamp.Channel}--{stamp.Name}.zip";
   Check(stamp.Name is "Backup before install" or "Autosave"&&(filename==slot||filename==slot+".tmp"),"Invalid rolling profile");
   return stamp;
  }
  var date=stamp.Utc.ToString("yyyyMMdd-HHmmss-fff",System.Globalization.CultureInfo.InvariantCulture);
  Check(Regex.IsMatch(filename,@"^SC-Named-"+date+@"-[a-f0-9]{8}--"+stamp.Channel+"--"+Regex.Escape(stamp.Name)+@"\.zip(?:\.tmp)?\z"),"Profile metadata mismatch");
  return stamp;
 }
 public NamedProfile[] Profiles(){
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
  return items.OrderByDescending(p=>p.Stamp.Utc).DistinctBy(p=>p.Stamp.Safety+"/"+p.Stamp.Channel+"/"+p.Stamp.Name,StringComparer.OrdinalIgnoreCase).ToArray();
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
  locked.Dispose(); // The chosen slot can itself be rotated, after verification in memory.
  RestoreSnapshot(all.Scope(selected.Channel),Guard,true,selected.Channel,"Backup before install");
  Guard();
  if(!selected.Safety)Activate(selected.Channel,selected.Name);
 }
 void SaveSafety(Snapshot before,string channel,string name){
  var scoped=before.Scope(channel);
  Check(scoped.Ready(channel),"Cannot protect incomplete "+channel+" settings");
  SaveZip(scoped,true,"",new(name,channel,DateTime.UtcNow,PayloadHash(scoped),true));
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
