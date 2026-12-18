using System.Collections.Immutable;
using Microsoft.Win32;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using static Safe;

internal record DeviceRow(string Name,string Product,string Instance,string UsbId,string Location,string Serial,int WindowsSlot,int LastGameSlot,string Label=null){
 [System.Text.Json.Serialization.JsonIgnore] public string Display=>string.IsNullOrWhiteSpace(Label)?Name:Label;
}
internal record Inventory(int Version,DeviceRow[] Devices);
internal sealed class Devices(string stamp,string[] last,DeviceRow[] rows){
 public string Stamp {get;}=stamp;
 public ImmutableArray<string> Last {get;}=[..last];
 public ImmutableArray<DeviceRow> Rows {get;}=[..rows];
 public string[] Products=>Keys(Rows.Select(x=>(x.Product,x.Instance)).ToArray());
 public string Label=>string.Join(Environment.NewLine,Rows.OrderBy(x=>x.LastGameSlot).Select(x=>$"JS{x.LastGameSlot}   {x.Display}"));
 [DllImport("cfgmgr32.dll",CharSet=CharSet.Unicode)]static extern int CM_Get_Device_ID_List_SizeW(out uint size,string filter,uint flags);
 [DllImport("cfgmgr32.dll",CharSet=CharSet.Unicode)]static extern int CM_Get_Device_ID_ListW(string filter,[Out] char[] buffer,uint len,uint flags);
 static string[] Usb(){
  const uint presentUsb=0x101;
  Check(CM_Get_Device_ID_List_SizeW(out uint size,"USB",presentUsb)==0 && size<2000000,"Cannot check USB inventory");
  char[] b=new char[size];Check(CM_Get_Device_ID_ListW("USB",b,size,presentUsb)==0,"USB inventory changed");
  return new string(b).Split('\0',StringSplitOptions.RemoveEmptyEntries);
 }
 internal static DeviceRow[] Registered(Layout l){
  if(!File.Exists(l.Controllers))return [];
  var inventory=JsonSerializer.Deserialize<Inventory>(Read(l.Controllers));
  Check(inventory?.Version==2&&inventory.Devices?.Length>0&&
   inventory.Devices.All(x=>Guid.TryParse(x.Product,out _)&&Guid.TryParse(x.Instance,out _))&&
   inventory.Devices.Select(x=>x.Instance).Distinct(StringComparer.OrdinalIgnoreCase).Count()==inventory.Devices.Length,
   "Invalid controller registration");
  return inventory.Devices;
 }
 internal static string[] Keys((string Product,string Instance)[] pairs){
  var duplicate=pairs.GroupBy(p=>p.Product).Where(g=>g.Count()>1).Select(g=>g.Key).ToHashSet();
  return pairs.Select(p=>duplicate.Contains(p.Product)?p.Product+"@"+p.Instance:p.Product).ToArray();
 }
 internal string[] Resolve(string[] ids){
  var keys=Products;
  var resolved=ids.Select(id=>{
   if(keys.Contains(id))return id;
   var instance=Array.FindIndex(Rows.ToArray(),r=>r.Instance==id);
   return instance<0?id:keys[instance];
  }).ToArray();
  Check(resolved.Order().SequenceEqual(keys.Order()),"Game order lacks unique controller identities");
  return resolved;
 }
 internal static string CleanLabel(string label){
  var text=Regex.Replace((label??"").Trim(),@"\s+"," ");
  Check(text.Length<=32&&!text.Any(char.IsControl),"Use a controller label of up to 32 characters.");
  return text.Length==0?null:text;
 }
 static void SaveInventory(Layout l,Inventory now,Action guard)=>Write(l.Controllers,
  JsonSerializer.SerializeToUtf8Bytes(now,new JsonSerializerOptions{WriteIndented=true}),guard);
 internal static void Labels(Layout l,IReadOnlyDictionary<string,string> labels,Action idle){
  idle();
  Check(File.Exists(l.Controllers),"Register connected controllers before saving labels.");
  var hash=Digest(l.Controllers);
  var updated=Registered(l).Select(r=>labels.TryGetValue(r.Instance,out var label)?r with{Label=CleanLabel(label)}:r).ToArray();
  SaveInventory(l,new(2,updated),()=>{idle();Check(Digest(l.Controllers)==hash,"Controller set changed");});
 }
 internal static Devices Register(Layout l,KeeperPads.Device[] pads,Func<string[]> usb,Action idle){
  idle();
  Check(!File.Exists(l.Journal)&&!File.Exists(l.Locks),"Unlock bindings and resolve recovery first.");
  return Get(l,true,pads,usb,idle);
 }
 internal static Devices Register(Layout l,KeeperPads.Device[] pads,Action idle)=>Register(l,pads,Usb,idle);
 internal static string OrderText(IEnumerable<string> keys)=>string.Join(",",keys.Select((id,i)=>$"{i+1}={id}"));
 static string[] InitialSlots(Layout l,string[] products){
  foreach(var channel in new[]{"LIVE","PTU"}){
   var path=l.Profile(channel);
   if(!File.Exists(path))continue;
   try{
    var order=Bindings.Order(Read(path));
    if(order.Order().SequenceEqual(products.Order()))return order;
   }catch(Exception ex) when(ex is XmlException or InvalidDataException or FormatException or IOException){ }
  }
  throw new InvalidDataException("Connect controllers or launch Star Citizen once to initialize a matching LIVE or PTU profile.");
 }
 public static Devices Get(Layout l,bool update=false)=>Get(l,update,KeeperPads.Devices(),Usb);
 internal static Devices Get(Layout l,bool update,KeeperPads.Device[] pads,Func<string[]> readUsb,Action register=null){
  var generation=DeviceGeneration.Current;
  Check(pads.Length>0,"Connect controllers or launch Star Citizen once to initialize.");
  Check(pads.All(x=>x.product!=Guid.Empty&&x.instance!=Guid.Empty)
   &&pads.Select(p=>p.instance).Distinct().Count()==pads.Length,"Duplicate or unknown controller identity. Connect a unique controller set.");
  string stamp=string.Join(",",pads.Select(p=>$"{p.product}/{p.instance}"));
  string f=l.Controllers;
  var keys=Keys(pads.Select(p=>(p.product.ToString(),p.instance.ToString())).ToArray());
  Plain(f);Plain(l.Trust);
  bool missingTrust=!File.Exists(l.Trust),missingInventory=!File.Exists(f);
  var prior=missingInventory?null:JsonSerializer.Deserialize<Inventory>(File.ReadAllText(f));
  if(!missingInventory&&register==null)Check(prior?.Version==2&&prior.Devices?.Length==pads.Length&&
   prior.Devices.Select(x=>x.Product+"/"+x.Instance).Order().SequenceEqual(stamp.Split(',').Order()),"Controller inventory does not match connected hardware.");
  string[] initial=null;
  if(register!=null)initial=keys;
  else if(missingTrust||missingInventory){
   Check(!File.Exists(l.Journal),"Resolve pending recovery before initializing controllers.");
   initial=InitialSlots(l,keys);
  }
  var trust=missingTrust||register!=null?new[]{stamp,OrderText(initial)}:File.ReadAllText(l.Trust).Trim().Split('|');
  Check(trust.Length==2 && pads.Length>0 &&
   stamp.Split(',').Order().SequenceEqual(trust[0].Split(',').Order()),"Missing, duplicate or changed controller. Reconnect the trusted set.");
  var last=trust[1].Split(',').Select((s,i)=>{Check(s.StartsWith((i+1)+"="),"Invalid game slots");return s[(s.IndexOf('=')+1)..].ToLowerInvariant();}).ToArray();
  Check(last.Order().SequenceEqual(keys.Order()),"Untrusted order");
  var usb=readUsb();var rows=new List<DeviceRow>();
  foreach(var p in pads){
   string product=p.product.ToString(), key="VID_"+product.Substring(4,4)+"&PID_"+product[..4];
   var old=prior?.Devices.SingleOrDefault(x=>x.Product==product&&x.Instance==p.instance.ToString());
   string prefix=@"USB\"+key+@"\";
   var matches=usb.Where(x=>x.StartsWith(prefix,StringComparison.OrdinalIgnoreCase)).ToArray();
   if(matches.Length>1&&keys[rows.Count].Contains('@'))matches=[];
   Check(matches.Length<=1,"USB identity ambiguous");
   var id=matches.FirstOrDefault();string suffix=id?.Split('\\').Last();
   string serial=suffix?.Contains('&')==false?suffix:null;
   Check(string.IsNullOrEmpty(old?.Serial)||string.Equals(old.Serial,serial,StringComparison.OrdinalIgnoreCase),"USB serial missing or changed");
   string loc=id==null?"":Registry.GetValue(@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Enum\"+id,"LocationInformation","") as string??"";
   var hit=Regex.Match(loc,@"Port_#(\d+)\.Hub_#(\d+)");
   if(hit.Success)loc=$"Hub {int.Parse(hit.Groups[2].Value)}, port {int.Parse(hit.Groups[1].Value)}";
   rows.Add(new(p.name.Trim(),product,p.instance.ToString(),key,loc,serial,rows.Count+1,Array.IndexOf(last,keys[rows.Count])+1,old?.Label));
  }
  var now=new Inventory(2,rows.OrderBy(r=>r.LastGameSlot).ToArray());
  void Stable(){register?.Invoke();Check(generation==DeviceGeneration.Current,"Controllers changed during initialization. Reconnect and try again.");}
  Stable();
  if(register!=null){
   var oldBytes=missingInventory?null:Read(f);
   SaveInventory(l,now,Stable);
   try{Write(l.Trust,Encoding.UTF8.GetBytes(string.Join('|',trust)),Stable);}
   catch{
    if(oldBytes!=null)Write(f,oldBytes);else File.Delete(f);
    throw;
   }
   return new(stamp,last,now.Devices);
  }
  if(missingInventory||update&&!prior.Devices.SequenceEqual(now.Devices)){
   var bytes=JsonSerializer.SerializeToUtf8Bytes(now,new JsonSerializerOptions{WriteIndented=true});
   Write(f,bytes,()=>{Stable();Check(!missingInventory||!File.Exists(f),"Controller inventory changed");});
  }
  if(missingTrust)Write(l.Trust,Encoding.UTF8.GetBytes(string.Join('|',trust)),()=>{
   Stable();Check(!File.Exists(l.Trust),"Trust changed during initialization");
  });
  return new(stamp,last,now.Devices);
 }
}

internal static class Bindings {
 static readonly UTF8Encoding utf=new(false,true);
 static XmlDocument Parse(byte[] b){
  var doc=new XmlDocument{XmlResolver=null,PreserveWhitespace=true};
  string raw=utf.GetString(b).TrimStart('\uFEFF');
  Check(!raw.Contains("<!DOCTYPE"),"DTD unsupported");doc.LoadXml(raw);
  var root=doc.SelectSingleNode("/ActionMaps/ActionProfiles") as XmlElement;
  Check(root?.GetAttribute("version")=="1" && root.GetAttribute("optionsVersion")=="2" && root.GetAttribute("rebindVersion")=="2","Unsupported binding schema");
  Check(doc.SelectSingleNode("//modifiers/*")==null,"Custom modifiers need review");
  return doc;
 }
 static Dictionary<int,string> Slots(XmlDocument doc){
  Dictionary<int,(string Product,string Instance)> slots=new();HashSet<int> seen=new();
  foreach(XmlElement opt in doc.SelectNodes("//options[@type='joystick']")){
   int key=int.Parse(opt.GetAttribute("instance"));
   Check(seen.Add(key),"Duplicate joystick slot");
   if(!opt.HasAttribute("Product"))continue;
   var m=Regex.Match(opt.GetAttribute("Product"),@"\{([0-9a-fA-F-]{36})\}");
   Check(m.Success,"Missing product GUID");
   var instance=opt.Attributes.Cast<XmlAttribute>().FirstOrDefault(a=>a.Name.Equals("InstanceGUID",StringComparison.OrdinalIgnoreCase))?.Value;
   slots.Add(key,(Guid.Parse(m.Groups[1].Value).ToString(),Guid.TryParse(instance,out var guid)&&guid!=Guid.Empty?guid.ToString():null));
  }
  Check(slots.Count>0&&slots.Keys.Order().SequenceEqual(Enumerable.Range(1,slots.Count)),"Ambiguous or incomplete slots");
  var keys=Devices.Keys(slots.OrderBy(x=>x.Key).Select(x=>x.Value).ToArray());
  Check(keys.All(x=>!x.EndsWith('@'))&&keys.Distinct().Count()==keys.Length,"Identical controllers require distinct instance GUIDs");
  return keys.Select((key,index)=>(key,index)).ToDictionary(p=>p.index+1,p=>p.key);
 }
 public static string[] Order(byte[] b)=>Slots(Parse(b)).OrderBy(x=>x.Key).Select(x=>x.Value).ToArray();
 public static byte[] Map(byte[] source,string[] target){
  var doc=Parse(source);var slots=Slots(doc);
  Check(slots.Values.Order().SequenceEqual(target.Order()),"Different controller set");
  var changes=slots.ToDictionary(x=>x.Key,x=>Array.IndexOf(target,x.Value)+1);
  if(changes.All(e=>e.Key==e.Value))return null;
  foreach(XmlElement opt in doc.SelectNodes("//options[@type='joystick']")){
   if(changes.TryGetValue(int.Parse(opt.GetAttribute("instance")),out var next))opt.SetAttribute("instance",next.ToString());
  }
  Check(KeeperPads.Remap(doc,changes)>0,"No mapped inputs");
  var b=utf.GetBytes((source.AsSpan().StartsWith(Encoding.UTF8.Preamble)?"\uFEFF":"")+doc.OuterXml);
  Check(Order(b).SequenceEqual(target),"Failed to validate game order");return b;
 }
}

internal record Marker(DateTime Engine,DateTime Pad,string[] Order){
 public DateTime Input {get;init;}
 public static Marker Read(string file,DateTime started)=>new IncrementalLogReader(file,started).Poll();
 public static Marker Parse(string s,DateTime started,DateTime now){
  var state=new LogState();
  foreach(var line in s.Split('\n'))state.Add(line);
  return state.Result(started,now);
 }
}

internal sealed class LogState {
 internal const string PastStartup="Mid-session attach · startup markers already passed";
 static readonly Regex late=new(@"LoadingFrontendConfig|DataCore\] Binary Data Loaded|Game Post Load|SC_Frontend",RegexOptions.IgnoreCase);
 static readonly Regex signal=new(@"^<([\dT:.Z-]+)> (Input initialization|Initializing 3D Engine|- Connected joystick(\d+): .*?\{([0-9A-Fa-f-]{36})\}\s*)\r?$");
 static readonly Regex connected=new(@" - Connected joystick\d+:");
 DateTime input,engine;
 int heads,engines,connections;
 bool abort,disconnected;
 List<(DateTime Time,int Slot,string Id)> pads=[];
 public LogState Preview(string tail){
  var copy=(LogState)MemberwiseClone();
  copy.pads=[..pads];copy.Add(tail);return copy;
 }
 public void Add(string line){
  abort|=late.IsMatch(line);
  disconnected|=line.Contains("Disconnected joystick",StringComparison.OrdinalIgnoreCase);
  connections+=connected.Count(line);
  var m=signal.Match(line);
  if(!m.Success)return;
  var time=DateTimeOffset.Parse(m.Groups[1].Value,System.Globalization.CultureInfo.InvariantCulture).UtcDateTime;
  if(m.Groups[3].Success)pads.Add((time,int.Parse(m.Groups[3].Value),Guid.Parse(m.Groups[4].Value).ToString()));
  else if(m.Groups[2].Value=="Input initialization"){heads++;input=time;}
  else{engines++;engine=time;}
 }
 public Marker Result(DateTime started,DateTime now){
  // Old log content from another PID must never rule out a new startup.
  if(engine>=started&&(now-engine).TotalMilliseconds>1450)throw new InvalidDataException(PastStartup);
  if(heads==0||input<started)return null;
  Check(!abort,PastStartup);
  Check(!disconnected,"Disconnected joystick controller");
  if(engines==0)return null;
  Check(heads==1&&engines==1,"Duplicate initialization");
  Check(input<=engine&&engine<=now&&(now-engine).TotalMilliseconds<=1450,"Startup window closed");
  Check(pads.Count>0&&pads.Count==connections&&pads.All(p=>p.Time>=input&&p.Time<=engine)&&
   pads.Select(p=>p.Slot).Order().SequenceEqual(Enumerable.Range(0,pads.Count))&&pads.Select(p=>p.Id).Distinct().Count()==pads.Count,
   "Incomplete or duplicate joystick list");
  return new(engine,pads[^1].Time,pads.OrderBy(p=>p.Slot).Select(p=>p.Id).ToArray()){Input=input};
 }
}

internal static class DiskIdentity {
 [StructLayout(LayoutKind.Sequential)]
 internal struct FileInfoNative {
  public uint Attributes,CreatedLow,CreatedHigh,AccessLow,AccessHigh,WriteLow,WriteHigh,Volume,SizeHigh,SizeLow,Links,IndexHigh,IndexLow;
 }
 [DllImport("kernel32.dll",SetLastError=true)]
 internal static extern bool GetFileInformationByHandle(Microsoft.Win32.SafeHandles.SafeFileHandle handle,out FileInfoNative info);
 internal static string Id(FileStream file){
  if(!GetFileInformationByHandle(file.SafeFileHandle,out var info))throw new IOException("File identity unavailable");
  return $"{info.Volume:X8}-{info.IndexHigh:X8}{info.IndexLow:X8}-{info.CreatedHigh:X8}{info.CreatedLow:X8}";
 }
}

internal sealed class IncrementalLogReader(string path,DateTime started){
 DiskIdentity.FileInfoNative previous;
 LogState state=new();
 string tail="";
 Marker cached;
 public long Offset {get;private set;}
 public int Revision {get;private set;}
 public Marker Poll(){
  using var f=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
  if(!DiskIdentity.GetFileInformationByHandle(f.SafeFileHandle,out var info))throw new IOException("Log identity unavailable");
  Check(info.SizeHigh==0&&info.SizeLow<=1048576,"Startup log window closed");
  long size=info.SizeLow;
  if(size<Offset||info.Volume!=previous.Volume||info.IndexLow!=previous.IndexLow||info.IndexHigh!=previous.IndexHigh||
     (size==Offset&&(info.WriteLow!=previous.WriteLow||info.WriteHigh!=previous.WriteHigh))){
   state=new();tail="";Offset=0;cached=null;Revision++;
  }
  previous=info;
  if(size!=Offset){
   f.Position=Offset;
   var bytes=new byte[size-Offset];f.ReadExactly(bytes);
   // Keep the unterminated line provisional. All marker syntax is ASCII.
   string chunk=Encoding.UTF8.GetString(bytes);
   if(Offset==0)chunk=chunk.TrimStart('\uFEFF');
   var lines=(tail+chunk).Split('\n');
   for(int i=0;i<lines.Length-1;i++)state.Add(lines[i]);
   tail=lines[^1];Offset=size;cached=null;
   cached=(tail.Length==0?state:state.Preview(tail)).Result(started,DateTime.UtcNow);
  }
  if(cached!=null)Check((DateTime.UtcNow-cached.Engine).TotalMilliseconds is >=0 and <=1450,"Startup window closed");
  return cached;
 }
 public Action Gate(Marker marker){
  int revision=Revision;
  var observed=DateTime.UtcNow;
  long tick=Stopwatch.GetTimestamp();
  return ()=>{
   var fresh=Poll();
   Check(revision==Revision&&fresh!=null&&fresh.Input==marker.Input&&fresh.Engine==marker.Engine&&fresh.Pad==marker.Pad&&
    fresh.Order.SequenceEqual(marker.Order)&&(observed-marker.Engine)+Stopwatch.GetElapsedTime(tick)<=TimeSpan.FromMilliseconds(1450),
    "Startup signal changed");
  };
 }
}

// Deny writes and replacement while the cached digest authorizes a transaction.
internal sealed class ControllerSnapshot : IDisposable {
 readonly FileStream lease;
 readonly Layout layout;
 readonly Func<string> hardware;
 readonly Func<Devices> inventory;
 readonly string identity;
 readonly long length;
 DateTime written;
 long generation;
 public Devices Pads {get;}
 public string TrustHash {get;}
 public ControllerSnapshot(Layout l,Func<string> hardware=null,Func<Devices> inventory=null){
  layout=l;this.hardware=hardware??KeeperPads.Hardware;this.inventory=inventory??(()=>Devices.Get(l));
  if(inventory==null&&!File.Exists(l.Trust))Devices.Get(l);
  Plain(l.Trust);
  lease=File.OpenRead(l.Trust);
  try{
   generation=DeviceGeneration.Current;
   length=lease.Length;written=File.GetLastWriteTimeUtc(l.Trust);
   TrustHash=Digest(l.Trust);
   identity=this.hardware();Pads=this.inventory();
   Verify();
  }catch{lease.Dispose();throw;}
 }
 public void Verify(bool preparing=false){
  long now=DeviceGeneration.Current;
  if(preparing||now!=generation){
   Check(identity==hardware(),"Controller hardware changed");
   var current=inventory();
   Check(current.Stamp==Pads.Stamp&&current.Rows.SequenceEqual(Pads.Rows)&&current.Last.SequenceEqual(Pads.Last),"Controller inventory changed");
   generation=now;
  }
  var info=new FileInfo(layout.Trust);
  Check(info.Exists,"Trust file missing");
  if(info.Length!=length||info.LastWriteTimeUtc!=written){
   Check(Digest(layout.Trust)==TrustHash&&info.Length==length,"Trusted controller identity changed");
   written=info.LastWriteTimeUtc;
  }
  Check(DeviceGeneration.Current==generation,"Devices changed during validation");
 }
 public void Dispose()=>lease.Dispose();
}

internal readonly record struct RunningApps(bool Launcher,bool Game) {
 public static RunningApps Read(){
  // A name snapshot needs no access to the process image. Never authorize a repair here.
  static bool Present(string name){
   try{
    var matches=Process.GetProcessesByName(name);
    foreach(var process in matches)process.Dispose();
    return matches.Length!=0;
   }catch(Exception e) when(e is System.ComponentModel.Win32Exception or InvalidOperationException or UnauthorizedAccessException){
    return true; // Block duplicate launches until the next successful poll.
   }
  }
  return new(Present("RSI Launcher"),Present("StarCitizen"));
 }
}
