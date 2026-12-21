using static Safe;
using System.Diagnostics;
using System.Reflection;
using System.IO.Compression;

partial class Tests {
 static void XInputTests(){
  foreach(string path in new[]{
   @"\\?\HID#VID_045E&PID_028E&IG_00#3&167be93c&0&0000#{...}",
   @"HID\VID_045E&PID_028E&IG_00\...",@"hid\vid_1234&pid_5678&ig_01\..."}){
   Check(KeeperPads.IsXInputPath(path),"missed XInput path "+path);
  }
  foreach(string path in new[]{
   null,"",@"HID\VID_045E&PID_028E&MI_00\...", // Same VID/PID, different interface
   @"HID\VID_3344&PID_40D5&MI_00\...",@"HID\VID_3344&PID_80D4&MI_00\...",@"HID\VID_0483&PID_572A\...",
   @"HID\VID_231D&PID_0200\...",@"HID\VID_044F&PID_B10A\...", // VKB, Thrustmaster
   @"HID\VID_4098&PID_BA04\...",@"HID\VID_046D&PID_C215\...", // WinWing, Logitech
   "Xbox Controller"}){
   Check(!KeeperPads.IsXInputPath(path),"dropped DirectInput device "+path);
  }
  Console.WriteLine("PASS XInput device paths, shared VID/PID, flight controllers and unknown paths");
  var now=DateTime.UtcNow;
  const string stick="11110001-0000-4000-8000-000000000001";
  string log=$"<{now:O}> Input initialization\n<{now:O}> - Connected joystick0: Stick {{{stick}}}\n"+
   $"<{now:O}> - Connected xinput0: Gamepad\n<{now:O}> Initializing 3D Engine";
  Check(Marker.Parse(log,now.AddSeconds(-1),now)?.Order.SequenceEqual(new[]{stick})==true,"XInput affected joystick slots");
  Console.WriteLine("PASS mixed joystick and XInput log keeps only the joystick slot");
  try{
   var pads=KeeperPads.Devices();
   Console.WriteLine($"Live DirectInput controllers ({pads.Length}): "+string.Join(", ",pads.Select(d=>d.name)));
  }catch(Exception ex) when(ex is System.Runtime.InteropServices.COMException or DllNotFoundException){
   Console.WriteLine("Live DirectInput unavailable: "+ex.Message);
  }
 }
 static void Refuse(Action action,string reason){
  try{action();}catch(InvalidDataException ex) when(ex.Message.Contains(reason,StringComparison.OrdinalIgnoreCase)){return;}
  throw new Exception("Expected refusal: "+reason);
 }
 static void AuditTests(string tmp,Layout main,Store store,string[] ids,Func<string,byte[]> original){
  var pads=ids.Select((id,i)=>new KeeperPads.Device{product=Guid.Parse(id),instance=Guid.NewGuid(),name="Controller "+(i+1)}).Reverse().ToArray();
  foreach(var key in new[]{"LIVE","PTU"}){
   string folder=Path.Combine(tmp,"bootstrap-"+key);
   var l=new Layout(Path.Combine(folder,"keeper"),Path.Combine(folder,"StarCitizen"),Path.Combine(folder,"graphics"));
   var local=new Store(l);
   Refuse(()=>Devices.Get(l,true,[],()=>[]),"Connect controllers");
   Refuse(()=>Devices.Get(l,true,pads,()=>[]),"initialize");
   Refuse(()=>Devices.Get(l,true,[pads[0],pads[0]],()=>[]),"duplicate");
   Refuse(()=>Program.ValidateChannels(new Snapshot(),new Devices("",ids,[])),"initialize");
   Check(!File.Exists(l.Trust),"premature trust");
   Write(l.Profile(key),original(key));
   Text(Path.Combine(l.Root(key),@"USER\Client\0\game.cfg"),"fixture");
   Directory.CreateDirectory(Path.GetDirectoryName(l.Profile(key=="LIVE"?"PTU":"LIVE")));
   Refuse(()=>Devices.Get(l,true,pads[..2],()=>[]),"matching");
   Refuse(()=>Devices.Get(l,true,pads,()=>{DeviceGeneration.Changed();return [];}),"changed during initialization");
   Check(!File.Exists(l.Trust),"device swap during bootstrap");
   var devices=Devices.Get(l,true,pads,()=>[]);
   var inventory=Path.Combine(l.Home,"controllers.json");
   Check(File.Exists(l.Trust)&&File.Exists(inventory)&&devices.Last.SequenceEqual(ids)&&devices.Products.SequenceEqual(ids),"bootstrap order");
   Program.ValidateChannels(local.Read(),devices);
   Check(devices.Rows[0].WindowsSlot==3&&devices.Rows[0].LastGameSlot==1,"Windows/game slots");
   File.Delete(inventory);
   Devices.Get(l,false,pads,()=>[]);
   Check(File.Exists(inventory),"missing inventory");
   File.Delete(l.Trust);
   var different=pads.ToArray();different[0].instance=Guid.NewGuid();
   Refuse(()=>Devices.Get(l,true,different,()=>[]),"inventory");
   Devices.Get(l,false,pads,()=>[]);
   Check(File.Exists(l.Trust),"missing trust");
   Write(l.Profile(key),Bindings.Map(original(key),ids.Reverse().ToArray()));
   using var repair=new Repair(l,key,devices);
   Check(repair.Commit(new Marker(DateTime.UtcNow,DateTime.UtcNow,ids),()=>{},new Marks()),"single channel repair");
   Check(Digest(l.Profile(key))==Hash(original(key)),"single channel exact restore");
   var group=BindHistory.Previous(l);
   Check(group!=null&&File.Exists(group[..^5]+"-"+key+".xml"),"single snapshot");
   BindHistory.Restore(l,group,()=>{});
   Check(Bindings.Order(Read(l.Profile(key))).SequenceEqual(ids.Reverse()),"single undo");
  }
  var roaming=Directory.CreateDirectory(Path.Combine(tmp,"rsilauncher")).FullName;
  var disk=Path.Combine(tmp,"disk");
  var vendor=Path.Combine(disk,"Roberts Space Industries");
  var automatic=Path.Combine(vendor,"StarCitizen");
  Directory.CreateDirectory(Path.Combine(automatic,"LIVE"));
  var custom=Path.Combine(tmp,"My Games","StarCitizen");
  Directory.CreateDirectory(Path.Combine(custom,"PTU"));
  string Detect()=>Discovery.FindLibrary(main.Home,roaming,tmp,[],[disk]);
  Check(Detect()==automatic,"fixed drive");
  Text(main.LibraryFile,Path.GetDirectoryName(custom));
  Check(Detect()==custom,"parent library override");File.Delete(main.LibraryFile);
  foreach(var file in new[]{"config.json","settings.json",@"logs\log.log"}){
   var path=Path.Combine(roaming,file);
   Text(path,file.EndsWith(".log")?"Library path = "+custom+@"\PTU\Bin64":System.Text.Json.JsonSerializer.Serialize(new{libraryFolder=Path.GetDirectoryName(custom)}));
   Check(Detect()==custom,"launcher library "+file);
   Text(main.LibraryFile,automatic);Check(Detect()==automatic,"override priority");File.Delete(main.LibraryFile);
   File.Delete(path);
  }
  var launcher=Path.Combine(vendor,"RSI Launcher","RSI Launcher.exe");
  Text(launcher,"placeholder - never execute");
  Check(Discovery.FindLibrary(main.Home,roaming,tmp,[Path.GetDirectoryName(launcher)],[])==automatic,"registry library");
  Check(Discovery.FindLauncher(automatic,tmp,[],[])==launcher&&Discovery.FindLauncher(custom,tmp,[Path.GetDirectoryName(launcher)],[])==launcher&&
   Discovery.FindLauncher(custom,tmp,[],[disk])==launcher,"launcher paths");
  Check(Discovery.FindLauncher(custom,tmp,[],[])==null,"manual launcher fallback");
  foreach(var path in new[]{main.Home,main.Backups,Path.Combine(main.Home,"elsewhere"),Path.Combine(main.Backups,@"nested\..\folder")})
   Refuse(()=>Discovery.CloudFolder(main,path),"outside");
  Check(Discovery.CloudFolder(main,main.Home+"-sync")==main.Home+"-sync","cloud sibling");
  Check(KeeperDashboard.FolderLabel(@"D:\")==@"D:\"&&KeeperDashboard.FolderLabel(@"D:\folder\\")=="folder","folder labels");
  Check(KeeperDashboard.FolderLabel(null)==""&&KeeperDashboard.FolderLabel("  ")=="","missing folder labels");
  Refuse(()=>KeeperApp.Selected(""),"Select a backup snapshot first.");
  Check(KeeperApp.WatchMessage(" ").StartsWith("Launch watch is unavailable."),"play fallback");
  var sample=new Store(new Layout(Path.Combine(tmp,"history"),main.Base,main.Graphics));
  sample.Save(store.Read());
  Check(sample.HistoryRows().Length==1&&sample.HistoryRows().Length==1&&sample.RowValidations==1,"cached ZIP");
  File.SetLastWriteTimeUtc(sample.Latest,File.GetLastWriteTimeUtc(sample.Latest).AddSeconds(-4));
  Check(sample.HistoryRows().Length==1&&sample.RowValidations==2,"timestamp invalidation");
  Text(sample.Latest,"corrupt");
  Check(sample.HistoryRows().Length==0&&sample.RowValidations==3,"discard corrupt ZIP");
  Console.WriteLine("PASS discovery, first-run trust, mismatch refusal, LIVE-only and PTU-only repairs, backup cache, command guards");
 }

 [System.Runtime.InteropServices.DllImport("user32.dll",EntryPoint="SendMessageW")]
 static extern IntPtr SendWindowMessage(IntPtr hwnd,int message,IntPtr wParam,IntPtr lParam);
 static void TrayTests(KeeperApp app,Action minimize,Action close){
  var dash=app.dash;
  var handle=dash.Handle;
  var open=app.MenuCommands.Single(i=>i.Name=="open");
  void Hidden(string reason){
   const int WS_VISIBLE=0x10000000;
   Check(!dash.Visible&&!dash.IsDisposed&&dash.IsHandleCreated&&dash.Handle==handle&&dash.ShowInTaskbar&&
    (GetWindowLong(handle,-16)&WS_VISIBLE)==0,reason);
  }
  void Open(){
   open.PerformClick();
   const int WS_MINIMIZE=0x20000000;
   Check(dash.Visible&&dash.ShowInTaskbar&&dash.WindowState==FormWindowState.Normal&&dash.Handle==handle&&
    (GetWindowLong(handle,-16)&WS_MINIMIZE)==0&&Screen.FromControl(dash).WorkingArea.Contains(dash.Bounds),
    "tray reopen "+dash.Bounds+" "+dash.WindowState);
  }
  void SystemMinimize()=>SendWindowMessage(handle,0x112,0xF023,0); // SC_MINIMIZE with low bits set
  Open();minimize();Hidden("minimize button");
  Open();SystemMinimize();Hidden("system minimize");
  Open();dash.WindowState=FormWindowState.Minimized;
  Hidden("programmatic minimize");
  Application.DoEvents();
  Hidden("after resize messages");
  Check(dash.WindowState==FormWindowState.Normal,"hidden state reset");
  Open();
  dash.WindowState=FormWindowState.Minimized;
  Open();Application.DoEvents();
  Check(dash.Visible&&dash.WindowState==FormWindowState.Normal,"immediate reopen");
  void DoubleClickTitle()=>SendWindowMessage(handle,0xA3,2,0);
  DoubleClickTitle();Check(dash.Visible&&dash.WindowState==FormWindowState.Maximized,"maximize");
  DoubleClickTitle();Check(dash.Visible&&dash.WindowState==FormWindowState.Normal,"restore");
  DoubleClickTitle();minimize();Hidden("minimize from maximized");
  Open();close();Hidden("tray close");
  Console.WriteLine("PASS minimize button, system command, WindowState, maximize/restore and tray reopen with stable handle");

  bool running=true;
  void Start()=>app.SessionStarted(()=>running);
  void Tick(){
   app.SetPresence(new RunningApps(false,running));
   app.Refresh();
  }
  Open();Tick();Check(dash.Visible,"presence alone hid dashboard");
  Start();Hidden("first session");
  Open();
  for(int i=0;i<3;i++){Tick();Check(dash.Visible,"repeated hide during session");}
  running=false;Tick();running=true;
  Start();Hidden("next session");
  running=false;Tick();Hidden("exit reopened dashboard");
  running=true;Start();Hidden("already hidden at start");
  Open();Tick();Check(dash.Visible,"hidden start left a pending hide");
  void WithDialog(Action action){
   using var dialog=new Form{Opacity=0,ShowInTaskbar=false};
   dialog.Shown+=(_,_)=>{
    try{
     Start();Tick();SystemMinimize();
     Check(dialog.Modal&&dialog.Visible&&dash.Visible,"hid beneath modal");
     action();
    }finally{dialog.Close();}
   };
   dialog.ShowDialog(dash);
  }
  WithDialog(()=>{
   dash.WindowState=FormWindowState.Minimized;
   Application.DoEvents();
   Check(dash.Visible&&dash.WindowState==FormWindowState.Normal,"modal owner minimized");
  });
  Tick();Hidden("deferred hide");
  Open();Tick();Check(dash.Visible,"deferred hide repeated");
  WithDialog(Open);Tick();Check(dash.Visible,"reopen did not cancel deferred hide");
  WithDialog(()=>running=false);Tick();Check(dash.Visible,"deferred hide after game exit");
  Console.WriteLine("PASS once per session, hidden start, manual reopen, modal deferral and cancellation on reopen or exit");
 }
 static void HudTests(Layout layout,string tmp){
  using var app=new KeeperApp(layout,true);
  var dash=app.dash;dash.PreviewDpi=96;dash.Opacity=0;
  dash.Navigate(2);dash.Navigate(0);dash.Render();
  _=dash.Handle;
  string routed=null;
  app.TestRoute=id=>routed=id;
  var controls=Tree(dash).Where(c=>c is Button or CheckBox).ToArray();
  var tested=new HashSet<Control>();
  void Click(string id,string expected=null,int? page=null,int index=0){
   var c=controls.Where(x=>x.Name==id).ElementAt(index);
   routed=null;
   c.GetType().GetMethod("OnClick",BindingFlags.NonPublic|BindingFlags.Instance).Invoke(c,[EventArgs.Empty]);
   Check(routed==expected&&(!page.HasValue||page==dash.Page),"bad click "+id+" -> "+routed);
   tested.Add(c);
  }
  Click("PTU","channel");Check(dash.Channel=="PTU","PTU");
  Click("LIVE","channel");Check(dash.Channel=="LIVE","LIVE");
  Click("play","play");Click("load","load");Click("save","save",index:1);
  Click("clear-shaders","clear-shaders");
  Click("tabBackups","history",2);Click("backups","folder",2);
  Click("file","file0");Click("save","save");Click("browse","browse");Click("folder","folder");
  Click("tabOverview",page:0);Click("backups","history",2);Click("tabSettings",page:1);
  dash.Pending=dash.Cloud=true;dash.Folder=@"D:\";dash.Render();
  Check(Tree(dash).Any(c=>c.Text==@"Cloud sync · D:\"),"root folder display");
  var libraryPath=(Label)dash.Controls.Find("libraryPath",true).Single();
  var tips=(ToolTip)typeof(KeeperDashboard).GetField("tips",BindingFlags.NonPublic|BindingFlags.Instance).GetValue(dash);
  const string root=@"D:\Games\Roberts Space Industries\StarCitizen";
  foreach(var channel in new[]{"LIVE","PTU"}){
   dash.ChannelFolder=Path.Combine(root,channel)+Path.DirectorySeparatorChar;dash.Render();
   Check(libraryPath.AutoEllipsis&&libraryPath.Text==root&&tips.GetToolTip(libraryPath)==root,"library path and tooltip");
  }
  Click("chkAuto","auto");Click("chkGuard","guard");Click("chkWindows","windows");
  Click("chkNotify","notify");Click("chkAutoupdate","autoupdate");
  Click("chkAutoshaders","autoshaders");
  Click("update-check","update-check");
  dash.AvailableUpdateVersion="3.10.0";dash.Render();
  Click("update-apply","update-apply");
  dash.AvailableUpdateVersion="";dash.Render();
  var transfer=controls.Single(c=>c.Name=="transfer");
  dash.Pending=false;dash.CanTransfer=true;dash.Render();Check(transfer.Enabled,"transfer disabled");
  Click("transfer","transfer");dash.InGame=true;dash.Render();Check(!transfer.Enabled,"transfer during game");
  dash.InGame=false;dash.CanTransfer=false;dash.Pending=true;dash.Render();
  Click("chkLock","lock");Click("chkWatch","watch");
  foreach(var id in new[]{"hub","previous","unlock"}){Click(id,id);Click(id,id,index:1);}
  dash.GuardEnabled=false;dash.Render();
  foreach(var id in new[]{"chkLock","chkAuto"})Check(!dash.Controls.Find(id,true).Single().Enabled,"master gate "+id);
  dash.GuardEnabled=true;dash.Render();
  foreach(var id in new[]{"cloud","off","recovery","exports","library"})Click(id,id);
  foreach(var id in new[]{"gear","settings","cloudStatus"}){Click("tabOverview",page:0);Click(id,page:1);}
  app.TestRoute=null;
  TrayTests(app,()=>Click("minimize"),()=>Click("close"));
  app.TestRoute=id=>routed=id;
  Check(tested.SetEquals(controls),"untested control");
  Check(app.MenuCommands.Single(i=>i.Name=="open").Text=="Open StarKeep"&&
   app.MenuCommands.Single(i=>i.Name=="quit").Text=="Exit StarKeep","StarKeep tray commands");
  Check(((NotifyIcon)typeof(KeeperApp).GetField("tray",BindingFlags.NonPublic|BindingFlags.Instance).GetValue(app)).Text=="StarKeep 3.9.1","tray brand");
  Console.WriteLine("PASS StarKeep tray labels and tooltip");
  var commands="open play watch guard lock hub previous unlock refresh windows auto save load folder restore library clear-shaders recovery exports cloud off update-check quit".Split(' ');
  Check(commands.Order().SequenceEqual(app.MenuCommands.Select(i=>i.Name).Order()),"tray command coverage");
  foreach(var item in app.MenuCommands){routed=null;item.PerformClick();Check(item.Name==routed,"tray command "+item.Name);}
  using(var events=new KeeperEvents(dash,()=>{},()=>{},[],"Keeper-Test-"+Guid.NewGuid().ToString("N"))){}
  Console.WriteLine($"PASS {tested.Count} dashboard controls, {commands.Length} tray command routes, handoff disposal");
  var folder=Directory.CreateDirectory(Path.Combine("renders","v370")).FullName;
  using var toast=new Toast(true,96);
  Styles(toast.Card,0x08000088);
  foreach(var state in new[]{"busy","success","warning"}){
   toast.Show(state=="busy"?"Importing LIVE keybinds…":state=="success"?"PTU keybinds applied":"LIVE keybinds check",
    state=="busy"?"Verifying controller order and settings":state=="success"?"3 controllers aligned · 62 ms":"Connect controllers",state=="busy",state=="warning");
   var hashes=new HashSet<string>();
   foreach(float phase in new[]{0f,.25f,.5f,.75f}){
    toast.Card.SetAnimationPhase(phase);
    var png=Path.Combine(folder,$"hud-{state}-{(int)(phase*100)}.png");
    toast.RenderToPng(png);hashes.Add(Digest(png));VerifyPaint(toast.Card,96);
    Check(!toast.Card.Animating&&toast.Card.AnimationPhase==phase,"offscreen animation");
   }
   Check(state=="warning"?hashes.Count==1:hashes.Count==4,"animation frames "+state);
  }
  toast.Dismiss();Check(!toast.Card.Animating,"dismiss");
  using var probe=new Toast();
  probe.Card.Opacity=0;
  probe.Show("Importing PTU keybinds…","Verifying controller order and settings",true);
  Check(probe.Card.Visible&&probe.Card.Animating,"visible animation did not start");
  probe.Card.Hide();Check(!probe.Card.Animating,"hidden timer");
  probe.Show("LIVE settings backed up","1 file saved");probe.Dismiss();Check(!probe.Card.Animating,"dismissed timer");
  probe.Show("LIVE keybinds verified","3 controllers ready · order matched");probe.Dispose();
  Check(!probe.Card.Animating,"disposed timer");
  Console.WriteLine("PASS 12 HUD frames, direct paint, no activation flags, animation visibility, hide/dismiss/dispose");
 }

 static void SetupTest(string tmp){
  string sandbox=Path.Combine(tmp,"install sandbox");
  string exe=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"../../../../../artifacts/setup/StarKeep-Setup.exe"));
  int exitedPid=0;
  void Execute(bool remove,string error=null,bool missing=false,string pid=null){
   var psi=new ProcessStartInfo(exe){UseShellExecute=false,WorkingDirectory=tmp,RedirectStandardError=true};
   psi.Environment["DOTNET_BUNDLE_EXTRACT_BASE_DIR"]=Path.Combine(tmp,"bundles");
   foreach(string arg in new[]{"--no-shortcuts","--no-registry","--quiet","--install-dir"})psi.ArgumentList.Add(arg);
   if(!missing)psi.ArgumentList.Add(sandbox);
   if(remove)psi.ArgumentList.Add("--uninstall");
   if(pid!=null){
    psi.ArgumentList.Add("--wait-pid");
    if(pid.Length>0)psi.ArgumentList.Add(pid);
   }
   using var proc=Process.Start(psi);
   Check(proc.WaitForExit(90000),"sandbox installer timeout");
   exitedPid=proc.Id;
   var diagnostic=proc.StandardError.ReadToEnd();
   Check(error==null?proc.ExitCode==0:proc.ExitCode==1&&diagnostic.Contains(error),"sandbox installer "+remove+" "+diagnostic);
  }
  Execute(false,"Missing directory for --install-dir",true);
  using var portable=ZipFile.OpenRead(Path.Combine(Path.GetDirectoryName(exe),"..","StarKeep-3.9.1-portable.zip"));
  Check(FileVersionInfo.GetVersionInfo(exe).ProductVersion=="3.9.1"&&portable.Entries.Count==4&&
   portable.GetEntry("StarKeep.exe")!=null&&portable.GetEntry("SCSettingsKeeper.exe")==null,"StarKeep installer and portable payload");
  var conflict=Path.Combine(sandbox,portable.Entries.Last().FullName);
  Text(conflict,"existing content");
  Execute(false,"Existing or damaged file");
  Check(File.ReadAllText(conflict)=="existing content"&&portable.Entries.SkipLast(1).All(e=>!File.Exists(Path.Combine(sandbox,e.FullName))),"install rollback");
  File.Delete(conflict);
  Console.WriteLine("PASS missing --install-dir diagnostic, failed install rollback and pre-existing file preservation");
  foreach(string pid in new[]{"","0","-1","invalid","2147483648"})Execute(false,"positive PID",pid:pid);
  Execute(false,pid:exitedPid.ToString());
  Console.WriteLine("PASS quiet sandbox install with exited PID and refusal of 5 invalid or missing wait PIDs");
  Execute(true);
  sandbox=Path.Combine(tmp,"live PID sandbox");
  var sleeper=new ProcessStartInfo("powershell.exe","-NoProfile -NonInteractive -Command Start-Sleep -Milliseconds 1100"){
   UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=tmp};
  using(var child=Process.Start(sleeper)){
   Check(!child.HasExited,"PID fixture already exited");
   Execute(false,pid:child.Id.ToString());
   Check(child.HasExited&&Directory.GetCreationTimeUtc(sandbox)>=child.ExitTime.ToUniversalTime(),
    "Setup applied files before child exited");
  }
  Console.WriteLine("PASS quiet Setup waits for a live PID before applying files without launch");
  foreach(var entry in portable.Entries){
   using var stream=entry.Open();
   Check(Digest(Path.Combine(sandbox,entry.FullName))==Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stream)),"installed file "+entry.Name);
  }
  Check(File.Exists(Path.Combine(sandbox,"StarKeep.exe"))&&!File.Exists(Path.Combine(sandbox,"SCSettingsKeeper.exe")),"sandbox executable name");
  Check(!File.Exists(Path.Combine(sandbox,"Uninstall.exe")),"unexpected registration");
  var keep=Path.Combine(sandbox,"unrelated.txt");Text(keep,"keep");
  Execute(true);
  Check(File.Exists(keep)&&portable.Entries.All(e=>!File.Exists(Path.Combine(sandbox,e.FullName))),"uninstall isolation");
  Console.WriteLine("PASS silent sandbox install, ZIP hash comparison, uninstall and unrelated file preservation");
  StartupShortcutTests(tmp,exe);
 }
}
