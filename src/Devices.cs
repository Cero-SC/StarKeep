using System.Collections.Immutable;
using Microsoft.Win32;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using static Safe;

internal record DeviceRow(string Name,string Product,string Instance,string UsbId,string Location,string Serial,int WindowsSlot,int LastGameSlot);
internal record Inventory(int Version,DeviceRow[] Devices);
internal sealed class Devices(string stamp,string[] last,DeviceRow[] rows){
 public string Stamp {get;}=stamp;
 public ImmutableArray<string> Last {get;}=[..last];
 public ImmutableArray<DeviceRow> Rows {get;}=[..rows];
 public string[] Products=>Rows.Select(x=>x.Product).ToArray();
 public string Label=>string.Join(Environment.NewLine,Rows.OrderBy(x=>x.LastGameSlot).Select(x=>$"JS{x.LastGameSlot}   {x.Name}"));
 [DllImport("cfgmgr32.dll",CharSet=CharSet.Unicode)]static extern int CM_Get_Device_ID_List_SizeW(out uint size,string filter,uint flags);
 [DllImport("cfgmgr32.dll",CharSet=CharSet.Unicode)]static extern int CM_Get_Device_ID_ListW(string filter,[Out] char[] buffer,uint len,uint flags);
 static string[] Usb(){
  const uint presentUsb=0x101;
  Check(CM_Get_Device_ID_List_SizeW(out uint size,"USB",presentUsb)==0 && size<2000000,"Cannot check USB inventory");
  char[] b=new char[size];Check(CM_Get_Device_ID_ListW("USB",b,size,presentUsb)==0,"USB inventory changed");
  return new string(b).Split('\0',StringSplitOptions.RemoveEmptyEntries);
 }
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
 internal static Devices Get(Layout l,bool update,KeeperPads.Device[] pads,Func<string[]> readUsb){
  var generation=DeviceGeneration.Current;
  Check(pads.Length>0,"Connect controllers or launch Star Citizen once to initialize.");
  Check(pads.All(x=>x.product!=Guid.Empty&&x.instance!=Guid.Empty)&&pads.Select(p=>p.product).Distinct().Count()==pads.Length
   &&pads.Select(p=>p.instance).Distinct().Count()==pads.Length,"Duplicate or unknown controller identity. Connect a unique controller set.");
  string stamp=string.Join(",",pads.Select(p=>$"{p.product}/{p.instance}"));
  string f=Path.Combine(l.Home,"controllers.json");
  Plain(f);Plain(l.Trust);
  bool missingTrust=!File.Exists(l.Trust),missingInventory=!File.Exists(f);
  var prior=missingInventory?null:JsonSerializer.Deserialize<Inventory>(File.ReadAllText(f));
  if(!missingInventory)Check(prior?.Version==2&&prior.Devices?.Length==pads.Length&&
   prior.Devices.Select(x=>x.Product+"/"+x.Instance).Order().SequenceEqual(stamp.Split(',').Order()),"Controller inventory does not match connected hardware.");
  string[] initial=null;
  if(missingTrust||missingInventory){
   Check(!File.Exists(l.Journal),"Resolve pending recovery before initializing controllers.");
   initial=InitialSlots(l,pads.Select(x=>x.product.ToString()).ToArray());
  }
  var trust=missingTrust?new[]{stamp,string.Join(",",initial.Select((id,i)=>$"{i+1}={id}"))}:File.ReadAllText(l.Trust).Trim().Split('|');
  Check(trust.Length==2 && pads.Length>0 && pads.Select(x=>x.product).Distinct().Count()==pads.Length &&
   stamp.Split(',').Order().SequenceEqual(trust[0].Split(',').Order()),"Missing, duplicate or changed controller. Reconnect the trusted set.");
  var last=trust[1].Split(',').Select((s,i)=>{Check(s.StartsWith((i+1)+"="),"Invalid game slots");return Guid.Parse(s.Split('=')[1]).ToString();}).ToArray();
  Check(last.Order().SequenceEqual(pads.Select(x=>x.product.ToString()).Order()),"Untrusted order");
  var usb=readUsb();var rows=new List<DeviceRow>();
  foreach(var p in pads){
   string product=p.product.ToString(), key="VID_"+product.Substring(4,4)+"&PID_"+product[..4];
   var old=prior?.Devices.Single(x=>x.Product==product);
   string prefix=@"USB\"+key+@"\";
   var matches=usb.Where(x=>x.StartsWith(prefix,StringComparison.OrdinalIgnoreCase)).ToArray();
   Check(matches.Length<=1,"USB identity ambiguous");
   var id=matches.FirstOrDefault();string suffix=id?.Split('\\').Last();
   string serial=suffix?.Contains('&')==false?suffix:null;
   Check(string.IsNullOrEmpty(old?.Serial)||string.Equals(old.Serial,serial,StringComparison.OrdinalIgnoreCase),"USB serial missing or changed");
   string loc=id==null?"":Registry.GetValue(@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Enum\"+id,"LocationInformation","") as string??"";
   var hit=Regex.Match(loc,@"Port_#(\d+)\.Hub_#(\d+)");
   if(hit.Success)loc=$"Hub {int.Parse(hit.Groups[2].Value)}, port {int.Parse(hit.Groups[1].Value)}";
   rows.Add(new(p.name.Trim(),product,p.instance.ToString(),key,loc,serial,rows.Count+1,Array.IndexOf(last,product)+1));
  }
  var now=new Inventory(2,rows.OrderBy(r=>r.LastGameSlot).ToArray());
  void Stable(){Check(generation==DeviceGeneration.Current,"Controllers changed during initialization. Reconnect and try again.");}
  Stable();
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
  Dictionary<int,string> slots=new();HashSet<int> seen=new();
  foreach(XmlElement opt in doc.SelectNodes("//options[@type='joystick']")){
   int key=int.Parse(opt.GetAttribute("instance"));
   Check(seen.Add(key),"Duplicate joystick slot");
   if(!opt.HasAttribute("Product"))continue;
   var m=Regex.Match(opt.GetAttribute("Product"),@"\{([0-9a-fA-F-]{36})\}");
   Check(m.Success,"Missing product GUID");slots.Add(key,Guid.Parse(m.Groups[1].Value).ToString());
  }
  Check(slots.Count>0 && slots.Values.Distinct().Count()==slots.Count && slots.Keys.Order().SequenceEqual(Enumerable.Range(1,slots.Count)),"Ambiguous or incomplete slots");
  return slots;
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
 static readonly Regex late=new(@"LoadingFrontendConfig|DataCore\] Binary Data Loaded|Game Post Load|SC_Frontend|Disconnected joystick",RegexOptions.IgnoreCase);
 static readonly Regex signal=new(@"^<([\dT:.Z-]+)> (Input initialization|Initializing 3D Engine|- Connected joystick(\d+): .*?\{([0-9A-Fa-f-]{36})\}\s*)\r?$");
 static readonly Regex connected=new(@" - Connected joystick\d+:");
 DateTime input,engine;
 int heads,engines,connections;
 bool abort;
 List<(DateTime Time,int Slot,string Id)> pads=[];
 public LogState Preview(string tail){
  var copy=(LogState)MemberwiseClone();
  copy.pads=[..pads];copy.Add(tail);return copy;
 }
 public void Add(string line){
  abort|=late.IsMatch(line);
  connections+=connected.Count(line);
  var m=signal.Match(line);
  if(!m.Success)return;
  var time=DateTimeOffset.Parse(m.Groups[1].Value,System.Globalization.CultureInfo.InvariantCulture).UtcDateTime;
  if(m.Groups[3].Success)pads.Add((time,int.Parse(m.Groups[3].Value),Guid.Parse(m.Groups[4].Value).ToString()));
  else if(m.Groups[2].Value=="Input initialization"){heads++;input=time;}
  else{engines++;engine=time;}
 }
 public Marker Result(DateTime started,DateTime now){
  if(heads==0||input<started)return null;
  Check(!abort,"Late marker or disconnected controller");
  if(engines==0)return null;
  Check(heads==1&&engines==1,"Duplicate initialization");
  Check(input<=engine&&engine<=now&&(now-engine).TotalMilliseconds<=1450,"Startup window closed");
  Check(pads.Count>0&&pads.Count==connections&&pads.All(p=>p.Time>=input&&p.Time<=engine)&&
   pads.Select(p=>p.Slot).Order().SequenceEqual(Enumerable.Range(0,pads.Count))&&pads.Select(p=>p.Id).Distinct().Count()==pads.Count,
   "Incomplete or duplicate joystick list");
  return new(engine,pads[^1].Time,pads.OrderBy(p=>p.Slot).Select(p=>p.Id).ToArray()){Input=input};
 }
}

internal sealed class IncrementalLogReader(string path,DateTime started){
 [StructLayout(LayoutKind.Sequential)]
 struct FileInfoNative {
  public uint Attributes,CreatedLow,CreatedHigh,AccessLow,AccessHigh,WriteLow,WriteHigh,Volume,SizeHigh,SizeLow,Links,IndexHigh,IndexLow;
 }
 [DllImport("kernel32.dll",SetLastError=true)]
 static extern bool GetFileInformationByHandle(Microsoft.Win32.SafeHandles.SafeFileHandle handle,out FileInfoNative info);
 FileInfoNative previous;
 LogState state=new();
 string tail="";
 Marker cached;
 public long Offset {get;private set;}
 public int Revision {get;private set;}
 public Marker Poll(){
  using var f=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
  if(!GetFileInformationByHandle(f.SafeFileHandle,out var info))throw new IOException("Log identity unavailable");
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
