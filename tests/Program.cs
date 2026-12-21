using static Safe;
partial class Tests{
 [System.Runtime.InteropServices.DllImport("user32.dll",EntryPoint="GetWindowLongW")]
 static extern int GetWindowLong(IntPtr hwnd,int index);
 [System.Runtime.InteropServices.DllImport("user32.dll",EntryPoint="SendMessageW")]
 static extern IntPtr SendDpiMessage(IntPtr hwnd,int message,IntPtr dpi,ref Rectangle edges);
 [STAThread] static int Main(){
  try{Run();return 0;}catch(Exception e){Console.Error.WriteLine(e);return 1;}
 }
 static void Run(){
 Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
 Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
 Application.EnableVisualStyles();
 var tmp=Directory.CreateDirectory(Path.Combine("tests",Guid.NewGuid().ToString("N"))).FullName;
 try{
 string probe=Path.Combine(tmp,"replace-probe");
 File.WriteAllText(probe,"original");File.WriteAllText(probe+".tmp","replacement");
 try{File.Replace(probe+".tmp",probe,null);}
 catch(UnauthorizedAccessException){
  FixtureRoot=tmp;
  Console.WriteLine("Disposable fixtures only: File.Replace with ignoreMetadataErrors (restricted token)");
 }
 var l=new Layout(Path.Combine(tmp,"keeper"),tmp,Path.Combine(tmp,"gfx"));
 var store=new Store(l);
 var keys=new[]{"LIVE","PTU"};
 foreach(var k in keys)File.Copy(Path.Combine(AppContext.BaseDirectory,"fixtures",k+"-sample.xml"),Path.Combine(tmp,k+"-original.xml"));
 byte[] Orig(string key)=>File.ReadAllBytes(Path.Combine(tmp,key+"-original.xml"));
 var ids=Bindings.Order(Orig("LIVE"));
 string[] names=["Right flight stick","Left flight stick","Rudder pedals"];
 var d=new Devices("fixture",ids,ids.Select((id,i)=>new DeviceRow(names[i],id,"instance"+i,"usb","Hub 1, port 2","",i+1,i+1)).ToArray());
 Text(l.Trust,"synthetic trust");
 var wrong=new[]{d.Last[0],d.Last[2],d.Last[1]};
 void Stage(){foreach(var k in keys)Write(l.Profile(k),Bindings.Map(Orig(k),wrong));}
 void Exact(){foreach(var k in keys)Check(Digest(l.Profile(k))==Hash(Orig(k)),k);}
 int blockedCount=0;
 void Reject(Action act){try{act();}catch(Exception e){blockedCount++;Console.WriteLine("Blocked "+e.Message);return;}throw new Exception("Should have stopped");}
 Marker Now()=>new(DateTime.UtcNow,DateTime.UtcNow,d.Last.ToArray());
 foreach(var k in keys){Directory.CreateDirectory(Path.GetDirectoryName(l.Profile(k)));Write(l.Profile(k),Orig(k));Text(Path.Combine(l.Root(k),@"USER\Client\0\game.cfg"),"test");}
 RenderCropTests(tmp);
 ShaderCleanerTests(tmp);
 ShaderDashboardTests(l,tmp,d.Label);
 MigrationTests(tmp);
 RestoreRollbackTests(tmp,Orig);
 ProfileLibraryTests(tmp,Orig);
 UpdaterTests(tmp);
 XInputTests();
 AuditTests(tmp,l,store,ids,Orig);
 SessionTests(tmp,Orig);
 GuardTests(tmp,Orig);
 var original=store.Read();Check(store.Save(original)&&!store.Save(original),"dedup");string zip=store.Latest;
 Reject(()=>store.Copy(Path.Combine(tmp,"missing"),()=>{}));
 using(var r=new Repair(l,"LIVE",d))Check(!r.Commit(Now(),()=>{},new()),"unchanged");
 Stage();var before=store.Read();
 using(var r=new Repair(l,"LIVE",d))Reject(()=>r.Commit(Now(),()=>{},new(),k=>{if(k=="PTU")throw new IOException("PTU interruption");}));
 Check(!File.Exists(l.Journal)&&before.Signature==store.Read().Signature,"undo");
 using(var r=new Repair(l,"LIVE",d)){Text(Path.Combine(l.Backups,".stage-"+r.Id,"LIVE.xml"),"bad");Reject(()=>r.Commit(Now(),()=>{},new()));}
 using(var r=new Repair(l,"LIVE",d))Reject(()=>r.Commit(Now() with {Engine=DateTime.UtcNow.AddSeconds(-5)},()=>{},new()));
 using(var r=new Repair(l,"LIVE",d)){Write(l.Profile("LIVE"),Orig("LIVE"));Reject(()=>r.Commit(Now(),()=>{},new()));}
 Stage();using(var r=new Repair(l,"LIVE",d))Check(r.Commit(Now(),()=>{},new()),"commit");Exact();
 Stage();store.Restore(zip,()=>{});Exact();
 var stable=new Stability();Check(!stable.Accept(original,"LIVE",3)&&!stable.Accept(before,"LIVE",3)&&!stable.Accept(before,"LIVE",3)&&stable.Accept(before,"LIVE",3),"settle");
 Stage();
 using(var r=new Repair(l,"PTU",d)){
  Check(r.Commit(Now(),()=>{},new(),k=>{
   if(k=="LIVE")Check(r.FirstChannel=="PTU"&&r.FirstVerify>=r.FirstReplace&&Digest(l.Profile("PTU"))==Hash(Orig("PTU")),"PTU first");
  }),"reverse commit");
 }
 Exact();
 foreach(var order in new[]{ids[..2],new[]{ids[0],ids[0],ids[2]},new[]{ids[0],ids[1],Guid.NewGuid().ToString()}})
  using(var r=new Repair(l,"LIVE",d))Reject(()=>r.Commit(Now() with{Order=order},()=>{},new()));
 Stage();
 using(var r=new Repair(l,"LIVE",d)){
  Reject(()=>r.Commit(Now(),()=>{},new(),k=>File.WriteAllText(l.Profile(k)+"."+r.Id+".keeper-tmp","damaged")));
  Check(!File.Exists(l.Journal)&&store.Read().Signature==before.Signature,"staged tamper");
 }
 using(var r=new Repair(l,"LIVE",d)){
  byte[] journal=null;
  Reject(()=>r.Commit(Now(),()=>{},new(),k=>{
   journal=Read(l.Journal);File.WriteAllText(l.Journal,"damaged");
  }));
  Check(File.Exists(l.Journal)&&store.Read().Signature==before.Signature,"journal tamper");
  Write(l.Journal,journal);Recovery.Undo(l,()=>{});
 }
 using(var r=new Repair(l,"LIVE",d)){
  bool blocked=false;
  Reject(()=>r.Commit(Now(),()=>Check(!blocked,"guard revoked"),new(),k=>blocked=k=="PTU"));
  Check(File.Exists(l.Journal)&&Digest(l.Profile("LIVE"))==Hash(Orig("LIVE")),"pending recovery");
  var after=Read(l.Profile("LIVE"));
  Text(l.Profile("LIVE"),"newer edit");Reject(()=>Recovery.Undo(l,()=>{}));
  Check(File.ReadAllText(l.Profile("LIVE"))=="newer edit","newer edit lost");
  Write(l.Profile("LIVE"),after);Recovery.Undo(l,()=>{});
  Check(store.Read().Signature==before.Signature,"manual undo");
 }
 string log=Path.Combine(l.Root("LIVE"),"Game.log");
 string Signal(){
  string time=$"<{DateTime.UtcNow:O}> ";
  return time+"Input initialization\n"+string.Concat(ids.Select((id,i)=>time+"- Connected joystick"+i+": Pad {"+id+"}\n"))+time+"Initializing 3D Engine";
 }
 var start=DateTime.UtcNow.AddSeconds(-1);
 foreach(string stop in new[]{"LoadingFrontendConfig","DataCore] Binary Data Loaded","Game Post Load","SC_Frontend","Disconnected joystick","<"+DateTime.UtcNow.ToString("O")+"> Input initialization"," - Connected joystick2:"}){
  string signal=Signal();File.WriteAllText(log,signal[..^4]);
  var reader=new IncrementalLogReader(log,start);
  Check(reader.Poll()==null,"partial marker");
  File.AppendAllText(log,signal[^4..]);
  var gate=reader.Gate(reader.Poll());
  File.AppendAllText(log,"\n"+stop[..3]);gate();
  File.AppendAllText(log,stop[3..]);Reject(gate);
  File.WriteAllText(log,"reset");Check(reader.Poll()==null&&reader.Offset==5,"truncate");
 }
 int calls=0;string hardware="trusted";
 using(var snapshot=new ControllerSnapshot(l,()=>{calls++;return hardware;},()=>d)){
  snapshot.Verify();snapshot.Verify();Check(calls==1,"cached devices");
  DeviceGeneration.Changed();snapshot.Verify();Check(calls==2,"device event");
  hardware="different";DeviceGeneration.Changed();Reject(()=>snapshot.Verify());
  Reject(()=>Text(l.Trust,"changed"));
 }
 Check(File.ReadAllText(l.Trust)=="synthetic trust","trust lease");
 var unsafeZip=Path.Combine(tmp,"unsafe.zip");
 using(var archive=System.IO.Compression.ZipFile.Open(unsafeZip,System.IO.Compression.ZipArchiveMode.Create)){
  using var entry=archive.CreateEntry("../escape.xml").Open();
  entry.Write("<bad/>"u8);
 }
 Reject(()=>store.Open(unsafeZip));
 Check(blockedCount==22,"negative check count");
 var timings=new List<Marks>();
 for(int i=0;i<10;i++){
  Stage();
  using var snapshot=new ControllerSnapshot(l,()=>"fixture",()=>d);
  using var r=new Repair(l,"LIVE",snapshot.Pads);
  var reader=new IncrementalLogReader(log,DateTime.UtcNow.AddSeconds(-1));
  File.WriteAllText(log,new string('x',32768)+"\n");
  Check(reader.Poll()==null&&reader.Offset==32769,"poll baseline");
  File.AppendAllText(log,Signal()+"\n");
  var marks=new Marks();
  var marker=reader.Poll();var gate=reader.Gate(marker);marks.Mark("log");
  void Permit(){Check(!File.Exists(l.Pause),"pause");snapshot.Verify();gate();}
  Check(r.Commit(marker,Permit,marks,k=>{
   if(k=="PTU")Check(r.FirstChannel=="LIVE"&&r.FirstVerify>=r.FirstReplace&&Digest(l.Profile("LIVE"))==Hash(Orig("LIVE")),"LIVE first");
  }),"benchmark commit");
  Exact();Check(!File.Exists(l.Journal),"journal");timings.Add(marks);
 }
 foreach(var name in new[]{"log","gate","LIVEVerified","complete"}){
  var ms=timings.Select(m=>m.Milliseconds(name)).Order().ToArray();
  Console.WriteLine($"{name} median {(ms[4]+ms[5])/2:F3} ms P95 {ms[9]:F3} ms");
 }
 Check(KeeperApp.SaveSample(store,store.Read(),true,out bool saved)==null&&!saved,"unchanged prompt");
 Text(Path.Combine(l.Root("LIVE"),@"USER\Client\0\game.cfg"),"changed");
 var changed=store.Read();
 var offer=KeeperApp.SaveSample(store,changed,true,out saved);
 Check(saved&&store.LastChangeCount==1&&offer==changed,"changed prompt");
 string safety=store.Latest,safetyHash=Digest(safety);
 Check(store.Open(safety).Signature==changed.Signature,"safety ZIP");
 foreach(string bad in new[]{"","   ","CON","nul.txt","COM1","lpt²","../\\:*?<>\u0003|\""})
  Check(Store.ProfileName(bad)=="","unsafe name "+bad);
 Check(Store.ProfileName(new string('x',60)).Length==48,"long name");
 Check(keys.All(k=>store.Active(k)=="Base Profile"),"default profiles");
 store.SaveNamed(offer," ../A:ce   / Wing*? \u0002","LIVE");
 string named=store.Latest;
 Check(named!=safety&&Digest(safety)==safetyHash&&store.Open(named).Signature==changed.Signature,"named ZIP");
 string cloud=Directory.CreateDirectory(Path.Combine(tmp,"cloud")).FullName;
 Check(store.Copy(cloud,null)&&Digest(Path.Combine(cloud,Path.GetFileName(named)))==Digest(named),"named cloud");
 var legacy=Path.Combine(l.Backups,"SC-LIVE-20261218.zip");
 File.Copy(zip,legacy);
 Check(store.History().Any(f=>f.FullName==legacy)&&store.Open(legacy).Signature==original.Signature,"legacy");
 Check(store.History().Any(f=>f.FullName==named&&Store.DescribeBackup(f)=="Ace Wing"),"named history");
 Text(Path.Combine(l.Root("LIVE"),@"USER\Client\0\game.cfg"),"alternate");
 store.Restore(named,()=>{});
 Check(store.Read().Signature==changed.Signature&&Digest(safety)==safetyHash,"named restore");
 using var a=new KeeperApp(l,true);
 var dash=a.dash;
 dash.PadText=d.Label;dash.Summary="3 trusted devices ready";dash.Armed=dash.AutoFix=dash.Cloud=true;
 dash.Saved="Dec 17, 2026  10:25:59 PM";dash.CloudText="Copied to folder";dash.Folder=tmp;
 dash.LastRepairSummary="LIVE verified · 124 ms";
 dash.PreviewDpi=96;
 dash.Navigate(2);
 var history=Tree(dash).OfType<ListBox>().Single();
 Check(history.Items.Cast<string>().Any(x=>x.Contains("Ace Wing")),"named list");
 var select=history.Items.Cast<string>().ToList().FindIndex(x=>x.Contains("Ace Wing"));
 history.SelectedIndex=select;
 dash.Navigate(2);
 Check(dash.SelectedBackup==named&&Tree(dash).Contains(history),"history selection");
 string Cfg(string ch)=>Path.Combine(l.Root(ch),@"USER\Client\0\game.cfg");
 var restarted=new Store(l);
 Check(restarted.Active("LIVE")=="Ace Wing"&&restarted.Active("PTU")=="Base Profile","sticky per channel");
 store.SaveNamed(store.Read(),"Test Squadron","PTU");
 var graphics=Path.Combine(l.Graphics,@"starcitizen_fixture\GraphicsSettings\GraphicsSettings.json");
 Text(graphics,"{\"quality\":3}");
 Text(Cfg("LIVE"),"new revision");
 store.SaveNamed(store.Read(),"Ace Wing","LIVE");
 var revision=store.Latest;
 var profiles=store.Profiles();
 Check(profiles.Length==2&&profiles.Single(x=>x.Stamp.Channel=="LIVE").FilePath==revision&&File.Exists(named),"revision and history");
 store.SaveNamed(store.Read(),"Flight Training","LIVE");
 Text(graphics,"{\"quality\":1}");
 Text(Cfg("LIVE"),"unsaved");
 Text(Cfg("PTU"),"keep this PTU edit");
 Stage();
 using(var repair=new Repair(l,"LIVE",d))Check(repair.Commit(Now(),()=>{},new()),"sticky repair");
 Check(new Store(l).Active("LIVE")=="Flight Training"&&store.Active("PTU")=="Test Squadron","repair switched profiles");
 Write(l.Profile("LIVE"),Bindings.Map(Orig("LIVE"),wrong));
 var preLoad=store.Read();
 var oldPaths=store.History().Select(f=>f.FullName).ToHashSet();
 var chosen=store.Profiles().Single(x=>x.Stamp.Name=="Ace Wing");
 Reject(()=>store.LoadNamed(chosen,()=>throw new InvalidOperationException("Game running")));
 Text(l.Journal,"pending");
 Reject(()=>store.LoadNamed(chosen,()=>{}));
 File.Delete(l.Journal);
 Check(oldPaths.Count==store.History().Length&&store.Read().Signature==preLoad.Signature&&store.Active("LIVE")=="Flight Training","blocked load changed data");
 Reject(()=>store.LoadNamed(chosen with{ZipHash="invalid"},()=>{}));
 bool verifiedBeforeWrite=false;
 int guards=0;
 store.LoadNamed(chosen,()=>{
  if(!verifiedBeforeWrite){
   Check(store.Read().Signature==preLoad.Signature,"write before verified safety snapshot");
   verifiedBeforeWrite=store.History().Any(f=>!oldPaths.Contains(f.FullName)&&f.Name.StartsWith("SC-Profiles-")&&store.Open(f.FullName).Signature==preLoad.Signature);
  }
  guards++;
 });
 Check(guards>=5&&verifiedBeforeWrite,"missing repeated idle guards or pre-load safety");
 Check(File.ReadAllText(graphics)=="{\"quality\":3}","shared graphics restore");
 var created=store.History().Where(f=>!oldPaths.Contains(f.FullName)).ToArray();
 Check(created.Any(f=>f.Name.StartsWith("SC-Profiles-")&&store.Open(f.FullName).Signature==preLoad.Signature),"pre-load backup");
 Check(File.ReadAllText(Cfg("LIVE"))=="new revision"&&File.ReadAllText(Cfg("PTU"))=="keep this PTU edit","channel isolation");
 Exact();
 Check(new Store(l).Active("LIVE")=="Ace Wing"&&store.Active("PTU")=="Test Squadron","load activation");
 Check(store.Profiles().Count(p=>p.Active)==2,"active badges");
 Check(Digest(safety)==safetyHash,"exit safety retained");
 var damaged=Path.Combine(tmp,Path.GetFileName(revision));
 File.Copy(revision,damaged);
 using(var z=System.IO.Compression.ZipFile.Open(damaged,System.IO.Compression.ZipArchiveMode.Update)){
  var entry=z.GetEntry("LIVE/USER/Client/0/game.cfg");
  using var content=entry.Open();content.SetLength(0);content.Write("other valid config"u8);
 }
 Reject(()=>store.Open(damaged));
 Console.WriteLine("PASS sticky channels, repair, revisions, guarded load, pre-load backup, SHA-256 and channel isolation");
 dash.PreviewDpi=96;
 dash.Pending=false;dash.Navigate(0);
 Styles(dash,0);
 var controls=Tree(dash).ToArray();
 var play=dash.Controls.Find("play",true).Single();
 var pill=dash.Controls.Find("pill",true).Single();
 void State(bool launcher,bool game,string status){
  a.SetPresence(new(launcher,game));dash.Render();
  bool running=launcher||game;
  Check(play.Text==(running?"Running":"Play")&&play.Enabled!=running&&pill.Text=="●   "+status,status);
  Check(controls.SequenceEqual(Tree(dash)),"control tree replaced");
 }
 State(false,false,"Monitoring");State(true,false,"Launcher Open");State(true,true,"In Game");
 State(false,true,"In Game");State(true,true,"In Game");State(true,false,"Launcher Open");State(false,false,"Monitoring");
 dash.Pending=true;dash.Render();Check(!play.Enabled&&pill.Text.EndsWith("Attention"),"recovery priority");
 dash.Pending=false;State(true,false,"Launcher Open");
 PlacementRegression();
 CrossDpi(dash,store,tmp);
 HudTests(l,tmp);
 SetupTest(tmp);
 CheckBrand(dash);
 var target=Environment.GetEnvironmentVariable("KEEPER_RENDER_DIR");
 var exports=new List<string>();
 string Output(string name,int dpi){
  var path=Path.Combine(tmp,$"starkeep-v370-{name}.png");
  if(dpi==96){if(!exports.Contains(path))exports.Add(path);return path;}
  return path+"."+dpi+".png";
 }
 var sizes=new Size[]{new(900,560),new(1060,660),new(1280,780)};
 int layouts=0,overlays=0;
 foreach(int dpi in new[]{96,120,144}){
  using var preview=new KeeperApp(l,true);
  var view=preview.dash;
  view.PreviewDpi=dpi;
  view.PadText=d.Label;view.Summary="3 trusted devices connected";
  view.Armed=view.AutoFix=true;
  view.RecordRepair("LIVE","LIVE verified · 124 ms");
  view.Navigate(2);
  var tree=Tree(view).ToArray();
  Styles(view,0);
  foreach(var size in sizes){
   var pixels=new Size(size.Width*dpi/96,size.Height*dpi/96);
   foreach(var screen in new[]{"play","ptu","running","backups","settings"}){
    int page=screen=="settings"?1:screen=="backups"?2:0;
    var channel=screen=="ptu"?"PTU":"LIVE";
    view.SelectChannel(channel);
    view.Navigate(page);
    preview.SetPresence(new(screen=="running",false));
    Check(view.Channel==channel&&view.ActiveProfile==store.Active(channel)&&view.ChannelFolder==l.Root(channel),"channel switch");
    Check(view.LastRepairSummary.StartsWith(channel=="LIVE"?"LIVE":"No repair"),"repair channel");
    view.Pending=size.Width==900&&page==1;
    view.Saved="Dec 17, 2026  10:25:59 PM";
    view.ChannelFolder=@"C:\Program Files\Roberts Space Industries\StarCitizen\"+channel;
    var png=size.Width==1060&&dpi==96?Output(screen,96):Path.Combine(tmp,$"{dpi}-{screen}-{size.Width}.png");
    view.RenderToPng(png,pixels);
    using var image=Image.FromFile(png);
    Check(image.Size==pixels&&!view.Visible&&new FileInfo(png).Length>10000,"offscreen "+screen+" "+image.Size);
    Check(tree.SequenceEqual(Tree(view)),"page, resize or channel replaced controls");
    if(page==2)Check(File.Exists(view.SelectedBackup),"history empty");
    ValidateTree(view);layouts++;view.ChannelFolder=l.Root(channel);
   }
  }
  view.Render();
  int invalidations=0;
  foreach(var c in tree)c.Invalidated+=(_,_)=>invalidations++;
  view.Render();view.Render();
  Check(invalidations==0,"identical refresh repainted dashboard "+invalidations);
 }
 foreach(var dpi in new[]{96,120,144}){
  foreach(var size in sizes){
  using var dialog=new SaveProfileDialog("LIVE",store.Active,6,dpi);
  Styles(dialog,0);
  Check(dialog.ProfileName=="Ace Wing"&&dialog.AcceptButton!=null&&dialog.CancelButton!=null,"prompt default");
  dialog.RenderToPng(Output("exit-profile",dpi));ValidateTree(dialog);
  using var manual=new SaveProfileDialog("PTU",store.Active,null,dpi);
  Styles(manual,0);
  Check(manual.ProfileName=="Test Squadron","manual default");
  manual.RenderToPng(Output("save-profile",dpi));ValidateTree(manual);
  using var load=new LoadProfileDialog(store.Profiles(),"LIVE",dpi);
  Styles(load,0);
  Check(load.Selected.Stamp.Name=="Ace Wing"&&load.AcceptButton!=null&&load.CancelButton!=null,"load default");
  load.RenderToPng(Output("load-profile",dpi));ValidateTree(load);
  var many=Enumerable.Range(0,7).Select(i=>chosen with{Stamp=chosen.Stamp with{Name="Preset "+i},Active=i==6}).ToArray();
  using var paged=new LoadProfileDialog(many,"LIVE",dpi);
  paged.RenderToPng(Path.Combine(tmp,"paged.png"));ValidateTree(paged);
  Check(paged.Selected==many[6],"active profile on second page");
  using var empty=new LoadProfileDialog([],"LIVE",dpi);
  empty.RenderToPng(Path.Combine(tmp,"empty.png"));ValidateTree(empty);
  Check(!((Button)empty.AcceptButton).Enabled,"empty load enabled");
  var input=dialog.Controls.OfType<TextBox>().Single();
  input.Text="CON";Check(!((Button)dialog.AcceptButton).Enabled,"invalid name enabled");
  using var card=new Toast(true,dpi);
  Styles(card.Card,0x08000088);
  card.Show("Profile ready","Bindings, settings and devices checked");
  card.RenderToPng(Output("toast",dpi));ValidateTree(card.Card);
  int invalid=0;
  foreach(var c in Tree(card.Card))c.Invalidated+=(_,_)=>invalid++;
  card.Show("Profile ready","Bindings, settings and devices checked");
  Check(invalid==0&&!card.Card.Visible&&!dialog.Visible,"hidden toast diff");
  foreach(Form overlay in new Form[]{dialog,manual,load,paged,empty,card.Card}){
   Check(overlay.Width<=size.Width*dpi/96&&overlay.Height<=size.Height*dpi/96,"modal larger than window");
   overlays++;
  }
  }
 }
 if(!string.IsNullOrWhiteSpace(target)){
  Directory.CreateDirectory(target);
  foreach(var file in exports){
   var dest=Path.Combine(target,Path.GetFileName(file));
   File.Copy(file,dest,true);
   Check(Digest(file)==Digest(dest),"render export");Console.WriteLine(dest);
  }
 }
 _=dash.Handle;dash.Close();Check(!dash.Visible&&!dash.IsDisposed,"close");
 using var toast=new Toast(offscreen:true);toast.Show("Checking profile","Test",true);Check(toast.Visible&&toast.Busy,"spinner");toast.Show("Profile ready","Test");Check(toast.Visible&&!toast.Busy,"ready");toast.Dismiss();Check(!toast.Visible,"dismiss");
 a.Dispose();a.Dispose();
 var stopped=new KeeperApp(l,true);stopped.CancelShutdown();stopped.Dispose();stopped.Dispose();
 Check(blockedCount==26,"negative case total");
 Console.WriteLine("PASS · 22 original + 4 new negative checks, 10 benchmark iterations, 7 presence states, named profile, buffering, double disposal, 54 dialog/toast layouts, 0 overlaps, 0 clips");
 Check(layouts==45&&overlays==54,"matrix incomplete");
 Console.WriteLine("PASS · 45 offscreen dashboard layouts, repair, backup, restore, stability and toast checks");
 }finally{FixtureRoot=null;Directory.Delete(tmp,true);}
 }
 static void RenderCropTests(string tmp){
  var full=new Size(100,80);
  void Expect(Rectangle crop,Rectangle expected)=>Check(HiddenRender.ClampCrop(crop,full)==expected,"crop "+crop);
  Expect(new(8,5,72,60),new(8,5,72,60));
  Expect(new(80,70,40,25),new(80,70,20,10));
  Expect(new(-7,-5,20,19),new(0,0,13,14));
  Expect(new(101,81,10,10),Rectangle.Empty);
  Expect(new(-10,-5,10,5),Rectangle.Empty);
  Expect(new(100,0,3,12),Rectangle.Empty);
  Expect(new(4,4,0,9),Rectangle.Empty);
  Expect(new(4,4,9,0),Rectangle.Empty);
  Expect(Rectangle.Empty,Rectangle.Empty);
  Expect(new(5,7,int.MaxValue,int.MaxValue),new(5,7,95,73));
  foreach(var size in new[]{Size.Empty,new Size(0,30),new Size(30,0),new Size(-1,2)})
   Check(HiddenRender.ClampCrop(new Rectangle(Point.Empty,full),size)==Rectangle.Empty,"invalid bitmap size "+size);
  Console.WriteLine("PASS client crop bounds, partial intersections, negative offsets, overflow, empty crops and zero-sized bitmaps");

  string png=Path.Combine(tmp,"client.png");
  using(var framed=new Form{ShowInTaskbar=false,StartPosition=FormStartPosition.Manual,Location=new(40,40),
    FormBorderStyle=FormBorderStyle.FixedSingle,ClientSize=new(250,120),BackColor=Color.Navy}){
   framed.Paint+=(_,e)=>e.Graphics.FillRectangle(Brushes.Cyan,10,10,5,5);
   HiddenRender.Save(framed,png,clientOnly:true);
   using var client=new Bitmap(png);
   Check(client.Size==framed.ClientSize&&client.GetPixel(10,10).ToArgb()==Color.Cyan.ToArgb()&&
    client.GetPixel(9,10).ToArgb()==Color.Navy.ToArgb(),"normal framed client pixels");
  }
  Console.WriteLine("PASS normal hidden client crop preserves dimensions and pixel coordinates");
  using(var orbit=new KeeperDashboard{Space=new Bitmap(8,8),BackColor=Color.Magenta})
  using(var slice=new Bitmap(16,16)){
   var paint=typeof(KeeperDashboard).GetMethod("PaintOrbit",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic);
   void Draw(int x,int y){
    using var g=Graphics.FromImage(slice);
    g.Clear(Color.Lime);
    paint.Invoke(orbit,[g,x,y,slice.Size]);
   }
   int clear=orbit.BackColor.ToArgb();
   Draw(0,0);int first=slice.GetPixel(0,0).ToArgb();
   Draw(-4,-3);
   Check(first!=clear&&slice.GetPixel(4,3).ToArgb()==first&&slice.GetPixel(3,3).ToArgb()==clear,"orbit offset");
   Draw(orbit.ClientSize.Width-5,0);
   Check(slice.GetPixel(4,2).ToArgb()!=clear&&slice.GetPixel(5,2).ToArgb()==clear,"orbit right edge");
   Draw(int.MaxValue,0);
   Check(slice.GetPixel(0,0).ToArgb()==clear&&slice.GetPixel(15,15).ToArgb()==clear,"orbit outside");
  }
  Console.WriteLine("PASS orbit resize crops preserve pixel offsets and clear uncovered regions");
  var screen=Screen.PrimaryScreen?.Bounds.Size??new Size(1024,768);
  var limit=SystemInformation.MaxWindowTrackSize;
  var requested=new Size(Math.Max(2065,screen.Width+32),Math.Max(1225,limit.Height+32));
  using var dashboard=new KeeperDashboard{PreviewDpi=168,ShowInTaskbar=false};
  _=dashboard.Handle;
  dashboard.ClientSize=requested;
  Console.WriteLine($"Before hidden render: max track={limit}, window={dashboard.Size}, client={dashboard.ClientSize}");
  dashboard.RenderToPng(png);
  using var result=new Bitmap(png);
  var origin=dashboard.PointToScreen(Point.Empty);
  Console.WriteLine($"Crop diagnostic: screen={screen}, requested={requested}, bounds={dashboard.Bounds}, client={dashboard.ClientSize}, offset=({origin.X-dashboard.Left},{origin.Y-dashboard.Top}), PNG={result.Size}");
  Check(!dashboard.Visible&&result.Size==dashboard.ClientSize&&result.Size==requested,"oversized dashboard client dimensions");
  Console.WriteLine("PASS oversized hidden dashboard client-only PNG at 168 DPI");
 }
 static void CheckBrand(KeeperDashboard view){
  var dir=Path.Combine(AppContext.BaseDirectory,"Interface");
  var assembly=typeof(KeeperDashboard).Assembly;
  var version=System.Diagnostics.FileVersionInfo.GetVersionInfo(assembly.Location);
  Check(assembly.GetName().Name=="StarKeep"&&view.Text=="StarKeep"&&Tree(view).Any(c=>c is Label&&c.Text=="StarKeep"),"StarKeep title and assembly");
  Check(assembly.GetName().Version==new Version(3,9,0,0)&&version.FileVersion=="3.9.0.0"&&
   version.ProductVersion=="3.9.0"&&KeeperDashboard.Release=="3.9.0","release metadata");
  var brand=(PictureBox)view.Controls.Find("brand",true).Single();
  using var png=new Bitmap(Path.Combine(dir,"logo.png"));
  Check(png.Width>=256&&brand.Image is Bitmap loaded&&loaded.Size==png.Size&&view.Icon!=null,"brand PNG");
  using var fallback=KeeperDashboard.LoadBrand(Path.Combine(dir,"absent-logo.png"),view.Icon);
  Check(fallback.Size==view.Icon.Size,"brand fallback");
  static void ValidateLogo(Bitmap icon,int n){
   Check(icon.Width==n&&icon.Height==n,"logo dimensions");
   foreach(int x in new[]{0,n-1})foreach(int y in new[]{0,n-1})
    Check(icon.GetPixel(x,y).A==0,"opaque corner "+n);
   int cyan=0,white=0;
   for(int y=0;y<n;y++)for(int x=0;x<n;x++){
    var pixel=icon.GetPixel(x,y);
    double dx=(x+.5)/n-.5,dy=(y+.5)/n-.5,r=Math.Sqrt(dx*dx+dy*dy);
    if(r<.43)Check(pixel.A==255,"transparent interior "+n);
    if(pixel.A!=255)continue;
    if(r>.40&&pixel.G>120&&pixel.B>150&&pixel.B>pixel.R+75)cyan++;
    if(r<.32&&pixel.R>170&&pixel.G>170&&pixel.B>170)white++;
   }
   Check(cyan>=n&&white>=n*n/24,$"{n}px opaque ring {cyan}, delta {white}");
  }
  ValidateLogo(png,png.Width);
  ValidateLogo((Bitmap)brand.Image,png.Width);
  var output=Path.GetFullPath(Path.Combine("renders","v370"));
  using var title=new Bitmap(Path.Combine(output,"starkeep-v370-96dpi.png"));
  using var sheet=new Bitmap(1180,830);
  using var g=Graphics.FromImage(sheet);
  using var heading=new Font("Segoe UI Semibold",24,GraphicsUnit.Pixel);
  using var label=new Font("Segoe UI Semibold",15,GraphicsUnit.Pixel);
  using var center=new StringFormat{Alignment=StringAlignment.Center,LineAlignment=StringAlignment.Center};
  using var dark=new SolidBrush(Color.FromArgb(8,21,36));
  using var muted=new SolidBrush(Color.FromArgb(159,196,220));
  using var light=new SolidBrush(Color.FromArgb(242,246,250));
  g.TextRenderingHint=System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
  g.Clear(Color.FromArgb(17,38,59));
  g.DrawString("StarKeep   /   Starship Delta",heading,Brushes.White,28,20);
  g.DrawString("v3.9.0     ·     ICO at 100%",label,muted,952,29);
  g.FillRectangle(light,0,78,1180,316);
  g.FillRectangle(dark,0,394,1180,316);
  int[] sizes=[16,24,32,48,64,128,256];
  int[] centers=[75,205,335,465,605,778,1014];
  using var reader=new BinaryReader(File.OpenRead(Path.Combine(dir,"Keeper.ico")));
  Check(reader.ReadUInt16()==0&&reader.ReadUInt16()==1&&reader.ReadUInt16()==sizes.Length,"ICO directory");
  for(int i=0;i<sizes.Length;i++){
   reader.BaseStream.Position=6+16*i;
   int n=sizes[i];
   Check(reader.ReadByte()==n%256&&reader.ReadByte()==n%256&&reader.ReadUInt16()==0&&
    reader.ReadUInt16()==1&&reader.ReadUInt16()==32,"ICO entry "+n);
   int length=reader.ReadInt32(),offset=reader.ReadInt32();
   Check(offset>=118&&length>8&&offset+(long)length<=reader.BaseStream.Length,"ICO bounds");
   reader.BaseStream.Position=offset;
   var data=reader.ReadBytes(length);
   Check(data.AsSpan().StartsWith(new byte[]{137,80,78,71,13,10,26,10}),"ICO PNG "+n);
   using var stream=new MemoryStream(data);
   using var icon=new Bitmap(stream);
   ValidateLogo(icon,n);
   foreach(int top in new[]{78,394}){
    g.DrawImage(icon,new Rectangle(centers[i]-n/2,top+142-n/2,n,n),new Rectangle(0,0,n,n),GraphicsUnit.Pixel);
    g.DrawString(n+" px",label,top==78?dark:muted,new RectangleF(centers[i]-50,top+273,100,32),center);
   }
  }
  g.DrawString("StarKeep title bar   /   96 DPI",label,muted,28,734);
  g.DrawImage(title,new Rectangle(0,772,1180,58),new Rectangle(0,0,1180,58),GraphicsUnit.Pixel);
  sheet.Save(Path.Combine(output,"starship-delta-preview.png"),System.Drawing.Imaging.ImageFormat.Png);
  Console.WriteLine("PASS v3.9.0 metadata, seven PNG-compressed ICO frames, transparent corners, opaque ring and delta, brand PNG and fallback");
 }
 static void RestoreRollbackTests(string tmp,Func<string,byte[]> original){
  string root=Path.Combine(tmp,"rollback");
  var l=new Layout(Path.Combine(root,"home"),root,Path.Combine(root,"gfx"));
  var store=new Store(l);
  string profile=l.Profile("LIVE"),folder=Path.GetDirectoryName(profile);
  string config=Path.Combine(l.Root("LIVE"),@"USER\Client\0\game.cfg");
  string added=Path.Combine(folder,"attributes.xml"),last=Path.Combine(folder,"profile.xml");
  Write(profile,original("LIVE"));Text(config,"new");Text(added,"<created/>");Text(last,"<new/>");
  store.Save(store.Read());var zip=store.Latest;
  Text(config,"original");Text(profile,"<original/>");File.Delete(added);Text(last,"<old/>");
  var before=store.Read();
  Refuse(()=>store.Restore(zip,()=>{
   if(File.Exists(added))Text(last,"<external/>");
  }),"Concurrent edit");
  Check(File.ReadAllText(config)=="original"&&File.ReadAllText(profile)=="<original/>"&&!File.Exists(added)&&
   File.ReadAllText(last)=="<external/>"&&BindHistory.Previous(l)==null&&store.Open(store.Latest).Signature==before.Signature,
   "partial restore rollback, backup or undo state");
  Console.WriteLine("PASS interrupted restore rolls back changed and newly created files, retains prior ZIP and preserves external edits");
  Text(last,"<old/>");
  try{
   store.Restore(zip,()=>{
    if(File.ReadAllText(last)!="<new/>")return;
    Text(config,"external");
    throw new IOException("final guard refused");
   });
   throw new Exception("expected final guard refusal");
  }catch(IOException e) when(e.InnerException?.Message=="final guard refused"&&e.Message.Contains("concurrent edit preserved")){}
  Check(File.ReadAllText(config)=="external"&&!File.Exists(added)&&File.ReadAllText(profile)=="<original/>"&&
   File.ReadAllText(last)=="<old/>"&&BindHistory.Previous(l)==null,"final guard rollback overwrote external edit");
  Console.WriteLine("PASS final guard failure reports rollback conflict and preserves a newer edit to an already written file");
 }
 static void PlacementRegression(){
  var primary=new Rectangle(0,0,2560,1400);
  var secondary=new Rectangle(-3840,-320,3840,2090);
  foreach(int start in new[]{96,168}){
   using var window=new KeeperDashboard{ShowInTaskbar=false};
   foreach(var dpi in new[]{start,264-start,start}){
    var area=dpi==96?primary:secondary;
    var size=dpi==96?new Size(1180,700):new Size(2065,1225);
    var expected=new Rectangle(area.Left+(area.Width-size.Width)/2,area.Top+(area.Height-size.Height)/2,size.Width,size.Height);
    window.PositionOnMonitor(dpi,area);
    window.Render();
    Check(window.StartPosition==FormStartPosition.Manual&&!window.Visible&&window.CurrentDpi==dpi&&window.Bounds==expected,
     $"startup/reopen {dpi} DPI, got {window.Bounds}, expected {expected}");
    Check(window.Controls.Find("play",true).Single().Font.Size==Math.Round(19*dpi/96d),"startup DPI font");
    ValidateTree(window);
   }
   Console.WriteLine($"PASS hidden startup/reopen {start} -> {264-start} -> {start} DPI, centered 1180x700 / 2065x1225");
   var small=new Rectangle(100,-710,1024,700);
   window.PositionOnMonitor(168,small);
   Check(window.Bounds==new Rectangle(141,-682,942,644)&&window.MinimumSize==window.Size,"startup work area clamp "+window.Bounds);
  }
  using var save=new SaveProfileDialog("LIVE",_=>"Base Profile");
  using var exitSave=new SaveProfileDialog("PTU",_=>"Base Profile",2);
  using var load=new LoadProfileDialog([],"LIVE");
  using var toast=new Toast(offscreen:true);
  _=toast.Card.Handle;
  var dialogs=new (ProfileDialog dialog,int width,int height)[]{(save,500,296),(exitSave,500,296),(load,740,532)};
  foreach(var (dialog,width,height) in dialogs){
   _=dialog.Handle;
   var owner=new Rectangle(-3500,-120,2065,1225);
   var scaled=new Size((int)Math.Round(width*1.75),(int)Math.Round(height*1.75));
   dialog.PositionWithin(owner,secondary,168);
   Check(dialog.StartPosition==FormStartPosition.Manual&&!dialog.Visible&&
    dialog.Bounds==new Rectangle(owner.Left+(owner.Width-scaled.Width)/2,owner.Top+(owner.Height-scaled.Height)/2,scaled.Width,scaled.Height),"168 DPI owner placement "+dialog.Bounds);
   ValidateTree(dialog);
   dialog.PositionWithin(new Rectangle(secondary.Right-100,secondary.Bottom-100,200,200),secondary,168);
   Check(dialog.Right==secondary.Right&&dialog.Bottom==secondary.Bottom,"bottom-right dialog clamp");
   dialog.PositionWithin(new Rectangle(secondary.X-100,secondary.Y-100,200,200),secondary,168);
   Check(dialog.Location==secondary.Location,"top-left dialog clamp");
  }
  Console.WriteLine("PASS 168 DPI owner centering and edge clamps, manual/exit Save 875x518, Load 1295x931");
  using var actual=new KeeperDashboard{ShowInTaskbar=false};
  actual.PositionOnActiveMonitor();
  Console.WriteLine($"Hidden cursor-monitor placement: {actual.CurrentDpi} DPI, {actual.Bounds}");
  Check(!actual.Visible&&actual.Bounds.Width>0,"unexpected startup visibility");
  foreach(var screen in Screen.AllScreens){
   var area=screen.WorkingArea;
   var dpi=KeeperDashboard.MonitorDpi(area,96);
   actual.PositionOnMonitor(dpi,area);
   var width=Math.Min((int)Math.Round(1180*dpi/96d),(int)(area.Width*.92));
   var height=Math.Min((int)Math.Round(700*dpi/96d),(int)(area.Height*.92));
   var expected=new Rectangle(area.X+(area.Width-width)/2,area.Y+(area.Height-height)/2,width,height);
   Check(actual.Bounds==expected&&actual.CurrentDpi==dpi,"monitor "+screen.DeviceName+" "+actual.Bounds+" vs "+expected);
   actual.Location=new Point(area.Left+16,area.Top+18);
   int S(int n)=>(int)Math.Round(n*dpi/96d);
   foreach(var (dialog,w,h) in dialogs){
    dialog.PositionForOwner(actual);
    var centered=new Rectangle(actual.Left+(actual.Width-S(w))/2,actual.Top+(actual.Height-S(h))/2,S(w),S(h));
    Check(dialog.Bounds==centered&&!dialog.Visible,"owner monitor "+dialog.Text+" "+dialog.Bounds+" vs "+centered);
    ValidateTree(dialog);
   }
   toast.Card.PositionOnMonitor(area);
   Check(!toast.Card.Visible&&toast.Card.Bounds==new Rectangle(area.Left+(area.Width-S(452))/2,area.Bottom-S(84)-S(14),S(452),S(84)),"toast DPI placement");
   ValidateTree(toast.Card);
   Console.WriteLine($"PASS {screen.DeviceName} hidden {dpi} DPI {expected}, Save {save.Size}, Load {load.Size}, toast {toast.Card.Size}");
  }
  {
   var cursor=Screen.FromPoint(Cursor.Position).WorkingArea;
   exitSave.PositionForOwner(null);
   Check(exitSave.Left==cursor.Left+(cursor.Width-exitSave.Width)/2&&exitSave.Top==cursor.Top+(cursor.Height-exitSave.Height)/2,"ownerless cursor centering");
   Console.WriteLine("PASS ownerless exit dialog centered on cursor monitor");
  }
  foreach(var screen in Screen.AllScreens.Reverse()){
   var area=screen.WorkingArea;
   var dpi=KeeperDashboard.MonitorDpi(area,96);
   actual.ApplyDpiMetrics(dpi,area);
   Check(actual.Size==new Size((int)(area.Width*.92),(int)(area.Height*.92)),"destination clamp "+screen.DeviceName);
  }
 }
 static void VerifyPaint(Control control,int dpi){
  // Simulate WM_PAINT with a dirty, reused back buffer and no WM_ERASEBKGND.
  using var bitmap=new Bitmap(control.ClientSize.Width,control.ClientSize.Height,System.Drawing.Imaging.PixelFormat.Format32bppArgb);
  bitmap.SetResolution(dpi,dpi);
  using(var graphics=Graphics.FromImage(bitmap)){
   graphics.Clear(Color.Magenta);
   using var args=new PaintEventArgs(graphics,control.ClientRectangle);
   control.GetType().GetMethod("OnPaint",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)
    .Invoke(control,new object[]{args});
  }
  if(control.Name=="tabSettings"){
   var dashboard=(KeeperDashboard)control.FindForm();
   var cached=(Bitmap)typeof(KeeperDashboard).GetField("backdrop",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance).GetValue(dashboard);
   var origin=dashboard.PointToClient(control.PointToScreen(Point.Empty));
   for(int x=2;x<bitmap.Width-2;x+=5)
    Check(bitmap.GetPixel(x,2)==cached.GetPixel(origin.X+x,origin.Y+2),"backdrop slice offset @ "+dpi);
  }
  var data=bitmap.LockBits(control.ClientRectangle,System.Drawing.Imaging.ImageLockMode.ReadOnly,bitmap.PixelFormat);
  int remaining=0;
  try{
   var row=new int[bitmap.Width];
   for(int y=0;y<bitmap.Height;y++){
    System.Runtime.InteropServices.Marshal.Copy(data.Scan0+y*data.Stride,row,0,row.Length);
    foreach(int pixel in row)if((pixel&0xffffff)==0xff00ff)remaining++;
   }
  }finally{bitmap.UnlockBits(data);}
  Check(remaining==0,$"{control.GetType().Name} {control.Name} @ {dpi} DPI left {remaining} magenta pixels");
 }
 static void PaintRegression(KeeperDashboard view,int dpi){
  var buttons=Tree(view).Where(c=>c.GetType().Name=="HudButton").ToArray();
  string[] expected=["LIVE","PTU","play","tabOverview","tabBackups","tabSettings","cloudStatus","gear","minimize","close","load","save","backups","settings"];
  Check(buttons.Select(c=>c.Name).Order().SequenceEqual(expected.Order()),"HUD button coverage");
  foreach(var button in buttons)VerifyPaint(button,dpi);
  foreach(var name in new[]{"Grid","PageHost","HudLabel","BrandBox","ConnectionDot","StatusPill","ActionControl"}){
   var controls=Tree(view).Where(c=>c.GetType().Name==name).ToArray();
   Check(controls.Length>0,"missing "+name);
   foreach(var control in controls)VerifyPaint(control,dpi);
  }
  Console.WriteLine($"PASS {buttons.Length} HUD buttons at {dpi} DPI, direct OnPaint, 0 magenta pixels");
 }
 static void ShaderDashboardTests(Layout layout,string tmp,string pads){
  string output=Directory.CreateDirectory(Path.Combine("renders","v390")).FullName;
  using var app=new KeeperApp(layout,true);
  var view=app.dash;
  view.ShowInTaskbar=false;view.PreviewDpi=96;
  view.Armed=view.AutoFix=true;view.PadText=pads;view.Summary="3 trusted devices connected";
  view.ChannelFolder=@"C:\Program Files\Roberts Space Industries\StarCitizen\LIVE";
  view.ActiveProfile="Ace Wing";view.Saved="Dec 17, 2026  10:25:59 PM";
  view.ShaderCacheText="2.31 GB";
  view.Render();_=view.Handle;
  Control Find(string name)=>view.Controls.Find(name,true).Single();
  var clear=Find("clear-shaders");
  var toggle=(CheckBox)Find("chkAutoshaders");
  var cache=Find("Shader cache");
  Check(app.MenuCommands.Single(i=>i.Name=="clear-shaders").Text=="Clear shader cache","shader tray label");
  foreach(int dpi in new[]{96,120,144,168}){
   view.PreviewDpi=dpi;
   foreach(bool small in new[]{false,true}){
    if(small)view.PositionOnMonitor(dpi,new Rectangle(0,0,1024,768));
    else view.ApplyDpiMetrics(dpi);
    foreach(int page in new[]{0,1}){
     view.Navigate(page);
     string name=(page==0?"overview":"settings")+"-"+dpi+".png";
     var file=Path.Combine(small?tmp:output,name);
     view.RenderToPng(file);
     ValidateTree(view);
     using var image=Image.FromFile(file);
     var expected=small?new Size(942,Math.Min(706,700*dpi/96)):new Size(1180*dpi/96,700*dpi/96);
     Check(view.ClientSize==expected&&image.Size==expected,$"{name} preview {image.Size} expected {expected}");
     if(page==0)Check(cache.Text=="2.31 GB"&&clear.Text=="Clear Shaders"&&clear.Enabled,"shader action");
     else Check(toggle.Text=="Auto-clear shaders on new build"&&toggle.Checked&&toggle.Enabled,"shader preference");
    }
   }
  }
  view.Navigate(0);
  foreach(string state in new[]{"game","pending","repair","clearing"}){
   view.InGame=state=="game";view.Pending=state=="pending";view.Repairing=state=="repair";view.ClearingShaders=state=="clearing";
   view.Render();
   Check(!clear.Enabled&&clear.Text==(view.ClearingShaders?"Clearing…":"Clear Shaders")&&toggle.Enabled,"shader gate "+state);
  }
  view.ClearingShaders=false;view.ShaderCacheText=Shaders.FormatBytes(0);view.ShaderCacheClean=true;
  view.Render();
  Check(clear.Enabled&&cache.Text=="Clean (0 B)"&&(cache.ForeColor.ToArgb()&0xffffff)==0x63e3bd,"clean shader row");
  view.Navigate(1);
  var click=typeof(CheckBox).GetMethod("OnClick",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance);
  app.SetPresence(new(false,true));
  app.MenuCommands.Single(i=>i.Name=="clear-shaders").PerformClick();
  Check(!view.ClearingShaders,"tray shader clear while in game");
  click.Invoke(toggle,[EventArgs.Empty]);
  Check(!toggle.Checked&&!layout.AutoClearShaders&&File.Exists(layout.NoAutoClearShaders),"in-game shader opt-out");
  app.SetPresence(new(false,false));
  click.Invoke(toggle,[EventArgs.Empty]);
  Check(toggle.Checked&&layout.AutoClearShaders,"idle shader opt-in");
  Console.WriteLine("PASS shader controls, 16 Overview/Settings layouts at 96/120/144/168 DPI including 1024x768, 0 overlaps, 0 clips");
 }
 static void CrossDpi(KeeperDashboard view,Store store,string tmp){
  string output=Directory.CreateDirectory(Path.GetFullPath(Path.Combine("renders","v370"))).FullName;
  using var save=new SaveProfileDialog("LIVE",store.Active,null,96);
  using var load=new LoadProfileDialog(store.Profiles(),"LIVE",96);
  using var toast=new Toast(true,96);
  toast.Show("Profile ready","Bindings, settings and devices checked");
  view.Navigate(0);
  view.ShowInTaskbar=false;
  Form[] forms=[view,save,load,toast.Card];
  foreach(var form in forms)_=form.Handle;
  Check(forms.SelectMany(Tree).All(c=>c.IsHandleCreated),"child handles before hidden rendering");
  Check(Tree(save).Single(c=>c is Label&&c.Text=="Save Profile").Font.Size==23,"Save Profile base font");
  var fonts=forms.SelectMany(Tree).Where(c=>c is Label or Button or CheckBox or TextBox or ListBox)
   .ToDictionary(c=>c,c=>(int)c.Font.Size);
  Check(fonts.Single(x=>x.Key.Text=="Channel & Profile Info").Value==18&&fonts.Single(x=>x.Key.Name=="play").Value==19,"base fonts");
  string first=null;
  foreach(var (dpi,suffix) in new[]{(96,""),(144,"-after-switch"),(120,"-after-switch"),(168,"-after-switch"),(96,"-return")}){
   int S(int n)=>(int)Math.Round(n*dpi/96d);
   void Verify(Form f,int w,int h){
    Check(f.ClientSize==new Size(S(w),S(h))&&!f.Visible,"DPI dimensions "+f.ClientSize);
    foreach(var c in Tree(f).Where(c=>c is Label or Button or CheckBox or TextBox or ListBox))
     Check(c.Font.Unit==GraphicsUnit.Pixel&&c.Font.Size==S(fonts[c])&&c.Font.Height>0,"font "+c.Text+" "+c.Font.Size);
    ValidateTree(f);
   }
   view.ApplyDpiMetrics(dpi);
   // WinForms constrains MinimumSize to the host working area even for hidden previews.
   using var reference=new Form{FormBorderStyle=FormBorderStyle.None,Location=view.Location,MinimumSize=new Size(S(980),S(600))};
   Check(view.MinimumSize==reference.MinimumSize,"DPI minimum");
   foreach(int page in new[]{2,1,0}){
    view.Navigate(page);
    view.ChannelFolder=@"C:\Program Files\Roberts Space Industries\StarCitizen\LIVE";
    var file=page==0?Path.Combine(output,$"starkeep-v370-{dpi}dpi{suffix}.png"):Path.Combine(tmp,"tab.png");
    view.RenderToPng(file);
    Verify(view,1180,700);
    if(page!=0)continue;
    PaintRegression(view,dpi);
    using var image=Image.FromFile(file);
    Check(image.Size==view.ClientSize,"PNG dimensions");
    foreach(string id in new[]{"JS1","JS2","JS3"})
     Check(Tree(view).Single(c=>c.Text==id).Size==new Size(S(52),S(26)),"badge "+id);
    if(first==null)first=Digest(file);
    else if(dpi==96)Check(first==Digest(file),"96 DPI round trip changed pixels");
    Console.WriteLine($"PASS {dpi} DPI {image.Width}x{image.Height}, heading {S(18)}px, key {S(14)}px, badge {S(13)}px, 3 pages, 0 overlaps/clips/truncations: {file}");
   }
   if(suffix=="-return")continue;
   save.ApplyDpiMetrics(dpi);load.ApplyDpiMetrics(dpi);toast.ApplyDpiMetrics(dpi);
   save.RenderToPng(Path.Combine(tmp,"switch-save.png"));Verify(save,500,296);
   load.RenderToPng(Path.Combine(tmp,"switch-load.png"));Verify(load,740,532);
   toast.RenderToPng(Path.Combine(tmp,"switch-toast.png"));Verify(toast.Card,452,84);
   Check(save.ProfileName=="Ace Wing"&&load.Selected.Stamp.Name=="Ace Wing","DPI selection");
   VerifyPaint(save,dpi);VerifyPaint(load,dpi);VerifyPaint(toast.Card,dpi);
   Console.WriteLine($"PASS Save, Load, Toast at {dpi} DPI");
  }
  // Exercise the Windows message route as well as the deterministic layout API.
  foreach(int dpi in new[]{96,168,96,168,96,168,144,96}){
   int width=1100*dpi/96,height=640*dpi/96;
   var edges=new Rectangle(16,24,16+width,24+height); // native RECT uses right and bottom
   SendDpiMessage(view.Handle,0x02E0,(dpi<<16)|dpi,ref edges);
   Check(view.CurrentDpi==dpi&&view.Bounds==new Rectangle(16,24,width,height),$"WM_DPICHANGED {view.CurrentDpi} {view.Bounds}");
   Check(view.Controls.Find("play",true).Single().Font.Size==Math.Round(19*dpi/96d),"message font");
   ValidateTree(view);
  }
  view.PreviewDpi=null;
  var area=Screen.FromControl(view).WorkingArea;
  view.ApplyDpiMetrics(96,new Rectangle(area.Location,new Size(area.Width*2,area.Height*2)));
  Check(view.Width==(int)(area.Width*.92)&&view.Height==(int)(area.Height*.92),"working area clamp");
  Console.WriteLine("PASS WM_DPICHANGED suggested bounds, fonts and 92% working area clamp");
 }
 static IEnumerable<Control> Tree(Control parent){
  yield return parent;
  foreach(Control c in parent.Controls)foreach(var child in Tree(c))yield return child;
 }
 static void Styles(Form f,int flags){
  const System.Reflection.BindingFlags access=System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic;
  var cp=(CreateParams)f.GetType().GetProperty("CreateParams",access).GetValue(f);
  Check((cp.ExStyle&0x02000000)==0&&(cp.ExStyle&flags)==flags,"window flags");
  foreach(var c in Tree(f).Where(c=>c is Form or Panel))
   Check((bool)typeof(Control).GetProperty("DoubleBuffered",access).GetValue(c),"buffer "+c.GetType());
 }
 static void ValidateTree(Control parent){
  // The form stays hidden, so inherited Visible is false. Check every attached child.
  var siblings=parent.Controls.Cast<Control>().ToArray();
  if(parent.Name=="pages"){
   var view=(KeeperDashboard)parent.FindForm();
   siblings=siblings.Where(c=>(GetWindowLong(c.Handle,-16)&0x10000000)!=0).ToArray();
   Check(siblings.Length==1&&siblings[0].Name=="page"+view.Page,"wrong visible tab");

  }
  for(int i=0;i<siblings.Length;i++){
   var c=siblings[i];
   Check(c.Width>0&&c.Height>0&&parent.ClientRectangle.Contains(c.Bounds),$"Clipped {c.GetType()} {c.Text} {c.Bounds} in {parent.ClientRectangle}");
   foreach(var other in siblings.Skip(i+1))Check(!other.Bounds.IntersectsWith(c.Bounds),$"Overlap {c.Text} {other.Text}");
   if(c is ListBox list)foreach(string entry in list.Items){
    Check(TextRenderer.MeasureText(entry,list.Font).Width<=list.ClientSize.Width,"backup text");
    if(list.FindForm() is KeeperDashboard dashboard){
     int P(int n)=>(int)Math.Round(n*(dashboard.CurrentDpi)/96d);
     var parts=entry.Split("       ");
     int[] widths=[P(212),list.ClientSize.Width-P(20)-P(296),P(76)];
     Check(parts.Length==3,"backup fields");
     for(int col=0;col<3;col++){
      var textSize=TextRenderer.MeasureText(parts[col],list.Font);
      Check(textSize.Width<=widths[col]&&textSize.Height<=list.ItemHeight,"backup column "+parts[col]);
     }
    }
   }
   if(c is TextBox field)Check(TextRenderer.MeasureText(field.Text,field.Font).Width<=field.ClientSize.Width,"profile input clipped");
   if(c is Label or Button or CheckBox){
    var text=TextRenderer.MeasureText(c.Text,c.Font,Size.Empty,TextFormatFlags.NoPrefix);
    Check((text.Width+(c is CheckBox?20:0)<=c.ClientSize.Width||c is Label {Name:"Channel folder",AutoEllipsis:true}&&Path.IsPathRooted(c.Text))&&text.Height<=c.ClientSize.Height,$"Text {c.Text} {text} in {c.Bounds} parent {parent.Bounds} {parent.Parent?.Bounds} {parent.Parent?.Parent?.Bounds}");
   }
   ValidateTree(c);
  }
 }
}
