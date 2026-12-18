using static Safe;
using System.Reflection;

partial class Tests {
 static void RepairNoticeTests(Layout l){
  using var dash=new KeeperDashboard{Armed=true,InGame=true};
  using var notice=new Toast(true,96);
  bool Report(string channel,string result,string reason=null,int channels=2){
   dash.Issue="Check controllers";
   notice.Show($"Importing {channel} keybinds…","Verifying controller order and settings",true);
   return KeeperApp.ReportRepair(l,dash,notice,channel,731,result,reason,channels,3,62);
  }
  bool Shows(string title,string detail,bool warning)=>notice.Visible&&!notice.Busy&&notice.Card.Warning==warning&&
   notice.Card.Controls.OfType<Label>().Select(x=>x.Text).SequenceEqual(new[]{title,detail});
  const string timeout="Timed out waiting for fresh controller order";
  const string updated="Updated file during startup; in-game result unconfirmed";
  foreach(string channel in new[]{"LIVE","PTU"}){
   foreach(string result in new[]{timeout,Repair.MidSession,LogState.PastStartup,"Auto-Rebinding paused"}){
    Check(!Report(channel,result)&&dash.Issue==""&&dash.PillText=="In Game"&&!notice.Visible&&!notice.Card.Warning,"inconclusive check warned");
    Check(File.ReadAllLines(Path.Combine(l.Home,"v3-session.log")).Last().Contains($"{channel} pid=731 repair skipped · {result}"),"quiet result log");
   }
   const string reason="1 controller missing · protected from reset";
   Check(!Report(channel,timeout,reason)&&dash.Issue=="Bindings locked"&&dash.Info==reason&&
    Shows(channel+" bindings locked",reason,true),"real lock hidden");
   Check(Report(channel,"Already matched")&&Shows(channel+" keybinds verified","3 controllers ready · order matched",false),"matched toast");
   Check(Report(channel,updated)&&Shows(channel+" keybinds applied","All channels aligned · 62 ms",false),"multi-channel toast");
   Check(Report(channel,updated,channels:1)&&Shows(channel+" keybinds applied","3 controllers aligned · 62 ms",false),"single-channel toast");
  }
  Console.WriteLine("PASS LIVE/PTU quiet timeout and mid-session log, clean pill, lock precedence, matched and applied notices");
  var now=DateTime.UtcNow;
  var start=now.AddSeconds(-30);
  Check(!Repair.PastStartup(now.AddSeconds(-90),now)&&Repair.PastStartup(now.AddSeconds(-90).AddTicks(-1),now),"process startup boundary");
  string Signal(DateTime when){
   string prefix=$"<{when:O}> ";
   return prefix+"Input initialization\n"+prefix+"- Connected joystick0: Stick {11110001-0000-4000-8000-000000000001}\n"+prefix+"Initializing 3D Engine";
  }
  Check(Marker.Parse(Signal(start.AddSeconds(-2)),start,now)==null,"previous process log used");
  Check(Marker.Parse(Signal(now.AddMilliseconds(-1450)),start,now)!=null,"fresh pre-existing marker skipped");
  Refuse(()=>Marker.Parse(Signal(now.AddMilliseconds(-1451)),start,now),LogState.PastStartup);
  Refuse(()=>Marker.Parse(Signal(now)+"\nSC_Frontend",start,now),LogState.PastStartup);
  Refuse(()=>Marker.Parse(Signal(now)+"\nDisconnected joystick",start,now),"Disconnected joystick");
  Console.WriteLine("PASS 90-second attach threshold, expired and fresh markers, previous-session log, frontend and disconnect guards");
 }
 static void SessionTests(string tmp,Func<string,byte[]> original){
  var root=Path.Combine(tmp,"sessions");
  var l=new Layout(Path.Combine(root,"keeper"),Path.Combine(root,"channels"),Path.Combine(root,"graphics"));
  var store=new Store(l);
  RepairNoticeTests(l);
  void Idle(){}
  string Cfg(string ch)=>Path.Combine(l.Root(ch),@"USER\Client\0\game.cfg");
  foreach(var ch in new[]{"LIVE","PTU"}){
   Write(l.Profile(ch),original(ch));Text(Cfg(ch),ch);
   Check(store.SaveLaunch(store.Read(ch),ch)&&!store.SaveLaunch(store.Read(ch),ch),"launch dedup "+ch);
   Check(!store.Open(store.Latest).Ready(ch=="LIVE"?"PTU":"LIVE"),"cross-channel launch");
   store.SaveNamed(store.Read(),"Pilot",ch);
  }
  Text(Cfg("LIVE"),"changed");
  Check(store.SaveLaunch(store.Read("LIVE"),"LIVE")&&!new Store(l).SaveLaunch(store.Read("LIVE"),"LIVE"),"changed launch");
  Console.WriteLine("PASS LIVE and PTU scoped launch backups, changed and restart dedup");
  foreach(string channel in new[]{"LIVE","PTU"}){
   var corrected=original(channel);
   var swapped=Bindings.Map(corrected,Bindings.Order(corrected).Reverse().ToArray());
   var afterRepair=store.Read(channel);
   var sessionStart=KeeperApp.PreserveLaunch(l,store,afterRepair,channel,swapped,true);
   string key=channel+"/USER/Client/0/Profiles/default/actionmaps.xml";
   Check(store.Open(store.Latest).Files[key].SequenceEqual(swapped),"lost pre-repair bindings");
   var unchanged=store.Read();
   Check(Store.Changes(sessionStart,unchanged.Scope(channel).Signature)==0&&
    KeeperApp.SaveSample(store,unchanged,true,out _,channel,sessionStart)==null,"repair alone prompted on exit");
   Write(l.Profile(channel),swapped);
   var edited=store.Read();
   Check(KeeperApp.SaveSample(store,edited,true,out _,channel,sessionStart)==edited,"in-session edit suppressed");
   Write(l.Profile(channel),corrected);
  }
  Console.WriteLine("PASS LIVE and PTU pre-repair ZIP, silent repair-only exit, and genuine in-session binding changes");
  NamedProfile Slot(string channel,string name)=>store.Profiles().First(x=>x.Stamp.Channel==channel&&x.Stamp.Name==name&&x.Stamp.Safety);
  void Load(string ch)=>store.LoadNamed(store.Profiles().Single(p=>p.Stamp.Channel==ch&&p.Stamp.Name=="Pilot"),Idle);
  store.SaveNamed(store.Read(),"Autosave","PTU");
  store.SaveNamed(store.Read(),"Backup before install","LIVE");
  var users=Directory.GetFiles(l.Backups,"SC-Named-*.zip").ToDictionary(f=>f,Digest);
  const string install="Backup before install";
  Load("PTU");var other=Slot("PTU",install);
  Load("LIVE");var first=Slot("LIVE",install);
  Text(Cfg("LIVE"),"second");var before=store.Read("LIVE");
  Load("LIVE");var second=Slot("LIVE",install);
  Check(first.FilePath!=second.FilePath&&Digest(first.FilePath)==first.ZipHash&&first.ZipHash!=second.ZipHash&&store.Open(second.FilePath).Signature==before.Signature&&Digest(other.FilePath)==other.ZipHash,"versioned install");
  store.LoadNamed(second,Idle);
  Check(File.ReadAllText(Cfg("LIVE"))=="second"&&Slot("LIVE",install).ZipHash!=second.ZipHash,"self rotation");
  Console.WriteLine("PASS versioned pre-install slots, self rotation, channel isolation and user name collisions");
  var order=Bindings.Order(original("PTU")).Reverse().ToArray();
  Write(l.Profile("PTU"),Bindings.Map(original("PTU"),order));
  var plan=store.PlanTransfer("LIVE",Idle);
  Check(plan.Mismatch,"slot warning");
  Refuse(()=>store.Transfer(plan,()=>Check(false,"game running")),"game running");
  File.Move(l.Profile("PTU"),l.Profile("PTU")+".away");
  Refuse(()=>store.Transfer(plan,Idle),"Both channels");
  File.Move(l.Profile("PTU")+".away",l.Profile("PTU"));
  Text(Cfg("LIVE"),"edited");Refuse(()=>store.Transfer(plan,Idle),"Settings changed");
  plan=store.PlanTransfer("LIVE",Idle);
  var prior=store.Read("PTU");
  Check(BindingGuard.Lock(l,"test",Idle)==2,"transfer lock setup");
  try{store.Transfer(plan,Idle);}finally{if(File.Exists(l.Locks))BindingGuard.Unlock(l,"cleanup");}
  Check(!File.Exists(l.Locks)&&Digest(l.Profile("LIVE"))==Digest(l.Profile("PTU"))&&BindHistory.Previous(l)!=null,"transfer binding history");
  Check(store.Open(Slot("PTU","Autosave").FilePath).Signature==prior.Signature,"target safety");
  Text(Cfg("PTU"),"reverse");
  store.Transfer(store.PlanTransfer("PTU",Idle),Idle);
  Check(File.ReadAllText(Cfg("LIVE"))=="reverse","reverse transfer");
  var rolling=Slot("LIVE","Autosave");
  Text(Cfg("LIVE"),"latest");prior=store.Read("LIVE");
  store.Transfer(store.PlanTransfer("PTU",Idle),Idle);
  Check(store.Open(rolling.FilePath).Signature==prior.Signature&&Slot("LIVE","Autosave").ZipHash!=rolling.ZipHash,"autosave rotation");
  Console.WriteLine("PASS both transfer directions, controller warning, stale plan, idle and installed guards, lock release, history, Autosave rotation");
  var baseline=store.Read("LIVE").Signature;
  Text(Cfg("LIVE"),"in session");
  var state=store.Read();
  Check(KeeperApp.SaveSample(store,state,false,out bool saved,"LIVE",baseline)==null&&saved,"in-session save");
  Check(KeeperApp.SaveSample(store,state,true,out saved,"LIVE",baseline)==state&&!saved,"exit lost change after background save");
  var recent=new List<string>();
  for(int i=0;i<24;i++){
   Text(Cfg("LIVE"),"save "+i);var sample=store.Read();
   Check(store.Save(sample)&&!store.Save(sample),"automatic dedup");recent.Add(store.Latest);
  }
  Check(Directory.GetFiles(l.Backups,"SC-Profiles-*.zip").ToHashSet().SetEquals(recent.TakeLast(20))&&users.All(e=>Digest(e.Key)==e.Value),"ZIP retention");
  Check(store.Profiles().Count(x=>x.Stamp.Safety)==6,"per-channel safety slots");
  string folder=Path.Combine(l.Backups,"BindingGuard");
  BindingGuard.Lock(l,"retain",Idle);
  var active=BindingGuard.Owned(l);
  try{
   for(int i=1;i<=12;i++)Text(Path.Combine(folder,$"209901{i:00}-000000000-{Guid.NewGuid():N}","LIVE.xml"),"synthetic");
   BindingGuard.Prune(l);
   Check(Directory.GetDirectories(folder).Length==11&&active.All(e=>Digest(e.SnapshotPath)==e.OriginalSha256),"protected snapshot");
  }finally{BindingGuard.Unlock(l,"exit");}
  Check(Directory.GetDirectories(folder).Length==10,"guard retention");
  Console.WriteLine("PASS newest 20 automatic ZIPs, all named revisions, newest 10 guard groups plus active locks");
  string output=Directory.CreateDirectory(Path.Combine("renders","v370")).FullName;
  using var dialog=new TransferDialog(plan,ch=>store.PlanTransfer(ch,Idle),96);
  using var toast=new Toast(true,96);
  int opened=0;
  void Notify(int changes)=>KeeperApp.NotifyExit(l,toast,"LIVE","Pilot",changes,d=>{
   Check(!toast.Visible&&d.ProfileName=="Pilot"&&d.Channel=="LIVE","wrong profile prompt");
   Check(d.Controls.OfType<TextBox>().Single(x=>x.Multiline).Text=="Updated actionmaps.xml","exit diff lost");
   opened++;
  },["Updated actionmaps.xml"]);
  void Click(int x,int y){
   typeof(KeeperNotice).GetMethod("OnMouseClick",BindingFlags.Instance|BindingFlags.NonPublic).Invoke(toast.Card,
    [new MouseEventArgs(MouseButtons.Left,1,x*toast.Card.Width/560,y*toast.Card.Height/164,0)]);
  }
  Notify(0);Check(!toast.Visible,"unchanged notice");
  Text(l.NoNotify,"off");Notify(2);Check(!toast.Visible&&opened==0,"muted prompt");File.Delete(l.NoNotify);
  Notify(1);Check(toast.Visible&&opened==0,"forced modal");
  Click(525,24);Check(!toast.Visible&&opened==0,"dismiss notice");
  Notify(1);
  toast.TickPrompt(toast.LastTick+16000,true);
  toast.TickPrompt(toast.LastTick+13999,false);
  Check(toast.Visible,"hover pause");
  toast.TickPrompt(toast.LastTick+1,false);
  Check(!toast.Visible&&opened==0,"notice timeout");
  int expected=0;
  foreach(int dpi in new[]{96,120,144,168,96}){
   string FileFor(string name)=>Path.Combine(output,name+(dpi==96?"":"-"+dpi)+".png");
   Notify(2);toast.ApplyDpiMetrics(dpi);dialog.ApplyDpiMetrics(dpi);
   toast.RenderToPng(FileFor("popup-changed"));dialog.RenderToPng(FileFor("transfer"));
   VerifyPaint(toast.Card,dpi);VerifyPaint(dialog,dpi);ValidateTree(dialog);
   Check(toast.Card.Width==560*dpi/96&&!toast.Card.Animating,"prompt size");
   Click(430,125);Check(opened==++expected&&!toast.Visible,"Save Profile click");
  }
  Console.WriteLine("PASS changed banner, click-to-dialog, dismissal, disabled and unchanged states, transfer and notice paint at 96/120/144/168/96 DPI");
 }
}
