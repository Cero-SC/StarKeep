using static Safe;
using System.Text;
using System.Xml;

partial class Tests {
 static void GuardTests(string tmp,Func<string,byte[]> original){
  var channels=new[]{"LIVE","PTU"};
  var root=Path.Combine(tmp,"guard");
  var l=new Layout(Path.Combine(root,"keeper"),Path.Combine(root,"sc"),Path.Combine(root,"graphics"));
  var store=new Store(l);
  var devices=Bindings.Order(original("LIVE")).Select((id,i)=>new KeeperPads.Device{
   product=Guid.Parse(id),instance=Guid.Parse($"a000000{i}-1234-4000-8000-00000000000{i}"),name=new[]{"Right flight stick","Left flight stick","Rudder pedals"}[i]
  }).ToArray();
  foreach(string channel in channels){
   Write(l.Profile(channel),original(channel));
   Text(Path.Combine(l.Root(channel),@"USER\Client\0\game.cfg"),"test");
  }
  Check(l.Protect&&l.Rebind,"guard defaults");
  Text(l.Pause,"paused");Check(!l.GuardEnabled&&!l.Rebind&&!l.Protect,"legacy pause");
  Text(l.Master,"on");Check(!l.Rebind&&l.Protect,"protect without rebinding");File.Delete(l.Pause);
  using(var hub=new ControllerHubDialog(l,()=>devices,()=>{},96)){
   Check(hub.AcceptButton is Button {Enabled:false},"unregistered Save Labels enabled");
   Refuse(hub.SaveLabels,"Register connected controllers before saving labels.");
   Check(!File.Exists(l.Controllers),"unregistered labels created inventory");
  }
  var pads=Devices.Get(l,true,devices,()=>[]);
  var missing=devices.Where((_,i)=>i!=1).ToArray();
  string reason=BindingGuard.Mismatch(l,missing);
  Check(reason.StartsWith("1 controller missing")&&BindingGuard.Mismatch(l,devices.Reverse().ToArray())==null,"missing count");
  var extra=devices.Append(new KeeperPads.Device{instance=Guid.NewGuid(),product=Guid.NewGuid(),name="Additional controller"}).ToArray();
  Check(BindingGuard.Mismatch(l,extra)!=null,"extra controller");
  void Lock(){
   Check(BindingGuard.Lock(l,reason,()=>{})==2,"two locks");
   var locks=BindingGuard.Owned(l);
   Check(locks.Length==2&&locks.All(x=>x.Path==l.Profile(x.Channel)&&x.Reason==reason&&x.LockedAtUtc.Kind==DateTimeKind.Utc&&
    x.OriginalSha256==Digest(x.SnapshotPath)&&Digest(x.Path)==x.OriginalSha256&&File.GetAttributes(x.Path).HasFlag(FileAttributes.ReadOnly)),"lock metadata");
  }
  void Clear(){
   Check(!File.Exists(l.Locks)&&channels.All(c=>!File.GetAttributes(l.Profile(c)).HasFlag(FileAttributes.ReadOnly)),"locks retained");
  }
  try{
   Text(l.NoLock,"off");Check(BindingGuard.Lock(l,reason,()=>{})==0,"disabled lock");File.Delete(l.NoLock);
   Text(l.Master,"off");Check(BindingGuard.Lock(l,reason,()=>{})==0&&!l.Rebind,"disabled guard");Text(l.Master,"on");
   Lock();
   foreach(string channel in channels){
    bool denied=false;
    try{File.WriteAllText(l.Profile(channel),"blocked");}catch(UnauthorizedAccessException){denied=true;}
    Check(denied&&Digest(l.Profile(channel))==Hash(original(channel)),"read-only write "+channel);
   }
   Check(BindingGuard.RecoverIdle(l,true,"startup")==0,"unlock during session");
   BindingGuard.RecoverIdle(l,false,"game exit");Clear();
   Lock();BindingGuard.Unlock(l,"manual");Clear();
   // Remove the first locked channel to prove the next one still gets released.
   foreach(var (channel,directory) in new[]{("LIVE",true),("PTU",true),("LIVE",false)}){
    Lock();
    string removed=directory?l.Root(channel):l.Profile(channel);
    string parked=removed+".absent";
    if(directory)Directory.Move(removed,parked);else File.Move(removed,parked);
    try{
     BindingGuard.Unlock(l,"missing channel test");
     string remaining=channels.Single(c=>c!=channel);
     Check(!File.Exists(l.Locks)&&!File.GetAttributes(l.Profile(remaining)).HasFlag(FileAttributes.ReadOnly),"orphan stranded "+remaining);
    }finally{
     if(directory)Directory.Move(parked,removed);else File.Move(parked,removed);
     File.SetAttributes(l.Profile(channel),FileAttributes.Normal);
    }
    Clear();
   }
   Console.WriteLine("PASS missing LIVE or PTU directory, missing bindings file, unregistered Save Labels");
   Lock();Check(BindingGuard.Reconnected(l,false,missing)==0&&BindingGuard.Reconnected(l,true,devices)==0,"premature reconnect");
   BindingGuard.Reconnected(l,false,devices);Clear();
   Lock();BindingGuard.RecoverIdle(new Layout(l.Home,l.Base,l.Graphics),false,"startup");Clear();
   var path=l.Profile("PTU");
   Lock();
   File.SetAttributes(path,FileAttributes.Normal);
   File.Move(path,path+".old");
   Write(path,original("PTU"));
   File.SetAttributes(path,FileAttributes.ReadOnly);
   BindingGuard.Unlock(l,"replacement");
   Check(File.GetAttributes(path).HasFlag(FileAttributes.ReadOnly),"unlocked unrelated replacement");
   File.SetAttributes(path,FileAttributes.Normal);
   File.SetAttributes(path,File.GetAttributes(path)|FileAttributes.ReadOnly);
   Check(BindingGuard.Lock(l,reason,()=>{})==1,"preexisting lock claimed");
   BindingGuard.Unlock(l,"test");
   Check(File.GetAttributes(path).HasFlag(FileAttributes.ReadOnly),"removed foreign read-only");
   File.SetAttributes(path,File.GetAttributes(path)&~FileAttributes.ReadOnly);
   store.SaveNamed(store.Read(),"Twin flight","LIVE");
   Lock();store.LoadNamed(store.Profiles().Single(),()=>{});Clear();
   Lock();store.Restore(store.Latest,()=>{});Clear();
   Console.WriteLine("PASS guard mismatch, backups, blocked overwrite, startup, exit, reconnect, manual, named load, full restore and foreign attributes");

   string[] first=pads.Last.ToArray(),second=[first[1],first[0],first[2]],third=[first[2],first[1],first[0]];
   void Commit(string[] order){
    using var repair=new Repair(l,"LIVE",pads);
    Check(repair.Commit(new Marker(DateTime.UtcNow,DateTime.UtcNow,order),()=>{},new Marks()),"rewrite expected");
    Check(!File.Exists(l.Journal)&&channels.All(k=>Bindings.Order(Read(l.Profile(k))).SequenceEqual(order)),"multi-channel repair");
   }
   Lock();Commit(second);Clear();
   string firstGroup=BindHistory.Previous(l);
   foreach(var ch in channels)Check(Digest(firstGroup[..^5]+"-"+ch+".xml")==Hash(original(ch)),"pre-change snapshot");
   Commit(third);
   var previous=BindHistory.Previous(l);
   Check(firstGroup!=previous,"snapshot collision");
   string backup=previous[..^5]+"-PTU.xml";
   var content=Read(backup);Text(backup,"invalid");
   Refuse(()=>BindHistory.Restore(l,previous,()=>{}),"Damaged");
   Check(channels.All(k=>Bindings.Order(Read(l.Profile(k))).SequenceEqual(third)),"partial snapshot restore");
   Write(backup,content);
   Lock();BindHistory.Restore(l,previous,()=>{});Clear();
   Check(channels.All(k=>Bindings.Order(Read(l.Profile(k))).SequenceEqual(second)),"previous group");
   BindHistory.Restore(l,BindHistory.Previous(l),()=>{});
   Check(channels.All(k=>Digest(l.Profile(k))==Hash(original(k)))&&BindHistory.Previous(l)==null,"sequential undo");
   using(BindHistory.Capture(l,new(){{"LIVE",original("LIVE")}})){}
   Check(BindHistory.Previous(l)==null&&Directory.GetFiles(l.Snapshots,"*.pending").Length==0,"failed change offered for undo");
   for(int i=0;i<27;i++)BindHistory.Capture(l,new(){{"LIVE",original("LIVE")},{"PTU",original("PTU")}}).Complete();
   foreach(var ch in channels)Check(Directory.GetFiles(l.Snapshots,"*-"+ch+".xml").Length==25&&File.Exists(firstGroup[..^5]+"-"+ch+".xml"),"keep first and 24 latest");
   Check(store.Active("LIVE")=="Twin flight","guard switched profile");
   Console.WriteLine("PASS grouped LIVE/PTU snapshots, damaged rollback rejection, two-step undo, 25 per channel, sticky selection");
  }finally{
   foreach(var ch in channels)File.SetAttributes(l.Profile(ch),FileAttributes.Normal);
  }
  var twins=devices.ToArray();twins[1].product=twins[0].product;
  string XmlFor(string ch,bool qualified){
   var doc=new XmlDocument();doc.LoadXml(Encoding.UTF8.GetString(original(ch)));
   foreach(XmlElement node in doc.SelectNodes("//options[@type='joystick']")){
    int i=int.Parse(node.GetAttribute("instance"))-1;
    node.SetAttribute("Product",twins[i].name+" {"+twins[i].product+"}");
    if(qualified)node.SetAttribute("InstanceGUID",twins[i].instance.ToString());
   }
   return doc.OuterXml;
  }
  Refuse(()=>Bindings.Order(Encoding.UTF8.GetBytes(XmlFor("LIVE",false))),"distinct instance");
  foreach(string ch in channels)Text(l.Profile(ch),XmlFor(ch,true));
  var registered=Devices.Register(l,twins,()=>[],()=>{});
  var twinOrder=registered.Products;
  Check(twinOrder[0]!=twinOrder[1]&&twinOrder[0].Contains('@')&&!twinOrder[2].Contains('@'),"qualified twin identity");
  var swapped=new[]{twins[1],twins[0],twins[2]};
  var connected=Devices.Get(l,true,swapped,()=>[]);
  Check(connected.Last.SequenceEqual(twinOrder)&&BindingGuard.Mismatch(l,swapped)==null,"twins changed trust");
  string time=$"<{DateTime.UtcNow:O}> ";
  var signal=time+"Input initialization\n"+string.Concat(swapped.Select((p,i)=>time+"- Connected joystick"+i+": Stick {"+p.instance+"}\n"))+time+"Initializing 3D Engine";
  var marker=Marker.Parse(signal,DateTime.UtcNow.AddSeconds(-1),DateTime.UtcNow);
  var newOrder=connected.Resolve(marker.Order);
  Refuse(()=>connected.Resolve(swapped.Select(p=>p.product.ToString()).ToArray()),"unique controller");
  using(var repair=new Repair(l,"PTU",connected))
   Check(repair.Commit(new Marker(DateTime.UtcNow,DateTime.UtcNow,newOrder),()=>{},new Marks()),"twin repair");
  foreach(var ch in channels){
   var bytes=Read(l.Profile(ch));
   var xml=new XmlDocument();xml.LoadXml(Encoding.UTF8.GetString(bytes));
   Check(Bindings.Order(bytes).SequenceEqual(newOrder)&&xml.SelectSingleNode("//action[@name='pitch']/rebind/@input")?.Value=="js2_y","twin input mismatch");
  }
  Devices.Labels(l,new Dictionary<string,string>{{twins[0].instance.ToString(),"Right · Pitch"},{twins[1].instance.ToString(),"Left · Throttle"}},()=>{});
  var labeled=Devices.Get(l,true,twins,()=>[]);
  Check(labeled.Label.Contains("Right · Pitch")&&labeled.Label.Contains("Left · Throttle"),"label persistence");
  Console.WriteLine("PASS identical product, distinct instances, reversed enumeration, ambiguous-order refusal, labels and twin remapping");
  HubPreviews(l,twins,tmp);
 }

 static void HubPreviews(Layout l,KeeperPads.Device[] twins,string tmp){
  string folder=Directory.CreateDirectory(Path.Combine("renders","v370")).FullName;
  KeeperPads.Device[] current=[twins[0],twins[2],new(){name="Auxiliary throttle",instance=Guid.NewGuid(),product=Guid.NewGuid()}];
  var slots=ControllerHubDialog.ListSlots(Devices.Registered(l),current);
  Check(slots.Select(x=>x.Status).SequenceEqual(new[]{"Connected","Missing","Order Shifted","Unregistered"}),"live hub statuses");
  using(var large=new ControllerHubDialog(l,()=>current,()=>{},144)){
   _=large.Handle;
   var limit=SystemInformation.MaxWindowTrackSize;
   var requested=new Size(Math.Max(1212,limit.Width+32),750);
   large.ClientSize=requested;
   var before=large.Size;
   var file=Path.Combine(tmp,"oversized-hub.png");
   large.RenderToPng(file);
   using var png=new Bitmap(file);
   Check(!large.Visible&&large.Size==requested&&large.ClientSize==requested&&png.Size==requested,"oversized full hub render");
   ValidateTree(large);
   int dpi=(limit.Height/500+1)*96;
   large.ApplyDpiMetrics(dpi);
   Check(large.Size==new Size(808*dpi/96,500*dpi/96),"hub DPI bounds capped");
   Console.WriteLine($"PASS hidden full Controller Hub at 144 DPI, max {limit}, before {before}, PNG {png.Size}, DPI resize {large.Size}");
  }
  using var hub=new ControllerHubDialog(l,()=>current,()=>{},96);
  using var preview=new KeeperApp(l,true);
  var dashboard=preview.dash;dashboard.PreviewDpi=96;
  dashboard.Navigate(0);dashboard.Armed=true;dashboard.AutoFix=true;
  dashboard.ChannelFolder=@"D:\Games\Roberts Space Industries\StarCitizen\LIVE";
  dashboard.PadText=string.Join(Environment.NewLine,slots.Take(3).Select(s=>$"{s.SlotName}   {s.Label??s.Name}   /   {s.Status}"));
  dashboard.CanTransfer=true;dashboard.Summary="2 of 3 connected";dashboard.Locked=true;dashboard.HasPrevious=true;
  using var popup=new Toast(true,96);
  popup.Show("LIVE bindings locked","1 controller missing · protected from reset",false,true);
  Styles(hub,0);_=hub.Handle;_=dashboard.Handle;_=popup.Card.Handle;
  string initial=null;
  foreach(var dpi in new[]{96,120,144,168,96}){
   string Output(string name)=>Path.Combine(folder,name+(dpi==96?"":"-"+dpi)+".png");
   hub.ApplyDpiMetrics(dpi);
   hub.RenderToPng(Output("controller-hub"));
   ValidateTree(hub);VerifyPaint(hub,dpi);
   Check(!hub.Visible&&hub.Width==(int)Math.Round(808*dpi/96d),"hub DPI");
   if(initial==null)initial=Digest(Output("controller-hub"));
   else if(dpi==96)Check(initial==Digest(Output("controller-hub")),"hub round trip");
   popup.ApplyDpiMetrics(dpi);popup.RenderToPng(Output("popup-locked"));VerifyPaint(popup.Card,dpi);ValidateTree(popup.Card);
   dashboard.PreviewDpi=dpi;dashboard.ApplyDpiMetrics(dpi);
   foreach(int page in new[]{0,1}){
    dashboard.Navigate(page);
    dashboard.RenderToPng(Output(page==0?"dashboard-live":"settings"));ValidateTree(dashboard);
    if(page==1){
     dashboard.AvailableUpdateVersion="3.10.0";dashboard.UpdateStatus="Update available · v3.10.0";
     dashboard.Render();dashboard.RenderToPng(Output("settings-update-ready"));ValidateTree(dashboard);
     dashboard.AvailableUpdateVersion=dashboard.UpdateStatus="";dashboard.Render();
    }
    PaintRegression(dashboard,dpi);
   }
  }
  var first=hub.Controls.OfType<TextBox>().First();
  first.Text="Pitch stick";current=twins;hub.RefreshDevices();
  Check(first.Text=="Pitch stick","live refresh lost draft");
  hub.SaveLabels();
  Check(Devices.Registered(l)[0].Display=="Pitch stick","hub save");
  Console.WriteLine("PASS Hub, locked dashboard, settings, popup, live status, label editing and direct paint at 96/120/144/168/96 DPI");
 }
}
