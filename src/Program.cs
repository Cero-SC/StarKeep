using System.Diagnostics;
using System.Text.Json;
using Microsoft.Win32;
using Timer=System.Windows.Forms.Timer;
using static Safe;

internal static class Program {
 public const string Signal=@"Local\StarKeep-Open-v1";
 internal const string Instance=@"Local\StarKeep-v1";
 internal const string LegacyInstance=@"Local\SCSettingsKeeper-v1";
 internal static bool LegacyRunning(string name){
  try{
   if(!Mutex.TryOpenExisting(name,out var mutex))return false;
   using(mutex){
    try{if(!mutex.WaitOne(0))return true;}
    catch(AbandonedMutexException){} // WaitOne granted ownership.
    mutex.ReleaseMutex();
    return false;
   }
  }catch(UnauthorizedAccessException){return true;}
 }
 internal static void ValidateChannels(Snapshot state,Devices pads){
  var channels=new[]{"LIVE","PTU"}.Where(state.Ready).ToArray();
  Check(channels.Length>0,"Launch Star Citizen once to initialize LIVE or PTU settings.");
  foreach(var channel in channels)
   Check(Bindings.Order(state.Files[channel+"/USER/Client/0/Profiles/default/actionmaps.xml"]).Order().SequenceEqual(pads.Products.Order()),"Wrong controller set for "+channel);
 }
 [STAThread] static int Main(string[] args){
  Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
  ApplicationConfiguration.Initialize();
  if(args.Contains("--check")){
   var layout=Layout.Installed(migrate:false);
   try{
    var d=Devices.Get(layout);var s=new Store(layout);
    var state=s.Read();
    ValidateChannels(state,d);
    var summary=$"Controllers {d.Rows.Length}, profiles {state.Files.Count}, current backup matches {s.Latest!=null && s.Open(s.Latest).Signature==state.Signature}";
    layout.Log("Settings check: "+summary);return 0;
   }catch(Exception e){layout.Log("Check failed: "+e.ToString());return 1;}
  }
  using var mutex=new Mutex(false,Instance);
  bool owned;try{owned=mutex.WaitOne(0);}catch(AbandonedMutexException){owned=true;}
  if(!owned){
   if(EventWaitHandle.TryOpenExisting(Signal,out var ev)){using(ev)ev.Set();}return 0;
  }
  Layout paths=null;
  try{
   if(LegacyRunning(LegacyInstance)){
    MessageBox.Show("SC Settings Keeper is still running. Exit it from the system tray before starting StarKeep.",
     "StarKeep",MessageBoxButtons.OK,MessageBoxIcon.Information);
    return 0;
   }
   paths=Layout.Installed();
   using var app=new KeeperApp(paths);
   Application.ThreadException+=(_,e)=>paths.Log("UI error "+e.Exception.Message);
   Application.Run(app);return 0;
  }catch(Exception e){
   if(paths!=null)paths.Log("App failed: "+e);
   else MessageBox.Show(e.Message,"StarKeep",MessageBoxButtons.OK,MessageBoxIcon.Error);
   return 1;
  }
  finally{mutex.ReleaseMutex();}
 }
}
internal sealed class KeeperApp:ApplicationContext {
 Layout l;
 Store store;
 internal readonly KeeperDashboard dash=new();
 readonly Toast toast;
 readonly bool testing;
 readonly Timer updateTimer=new(){Interval=12000};
 readonly Updater updater;
 Updater.Release available;
 readonly HashSet<Version> announced=new();
 CancellationTokenSource updateRequest;
 bool UpdateBusy=>dash.Updating||dash.CheckingUpdates;
 bool SessionBusy=>monitoring||repairing||dash.InGame;
 bool clearingShaders,shaderCheckDue=true;
 volatile bool stopShaders;
 int shaderScan;
 Action shaderNotice;
 async Task RefreshShaderSize(){
  if(closing||clearingShaders)return;
  int scan=++shaderScan;
  var paths=l;
  try{
   var stats=await Task.Run(()=>Shaders.Measure(paths));
   if(closing||scan!=shaderScan)return;
   dash.ShaderCacheText=stats.FormattedSize;
   dash.ShaderCacheClean=stats.TotalBytes==0;
   dash.Render();
  }catch(Exception ex){
   paths.Log("Shader measurement failed: "+ex.Message);
   if(!closing&&scan==shaderScan){
    dash.ShaderCacheText="Unavailable";dash.ShaderCacheClean=false;dash.Render();
   }
  }
 }
 void ShowShaderNotice(){
  if(closing||SessionBusy||toast.Card.Prompt||toast.Busy)return;
  shaderNotice?.Invoke();
  shaderNotice=null;
 }
 void CheckIdleShaders(){
  if(!shaderCheckDue||closing||clearingShaders||SessionBusy||dash.Pending)return;
  shaderCheckDue=false;
  if(l.AutoClearShaders)_=RunShaders(true);
  else _=RefreshShaderSize();
 }
 async Task RunShaders(bool automatic){
  if(closing||SessionBusy||clearingShaders||dash.Pending||File.Exists(l.Journal))return;
  if(Session.Any()){
   shaderCheckDue=true;
   return;
  }
  var paths=l;
  stopShaders=false;
  // The game can launch while a large cache is being cleared. Check again at each deletion.
  bool Stop()=>closing||stopShaders||automatic&&!paths.AutoClearShaders||Session.Any();
  ++shaderScan;
  clearingShaders=dash.ClearingShaders=true;
  dash.Render();
  void Report(string title,long bytes,int locked){
   string detail=(bytes==0?"0 B":Shaders.FormatBytes(bytes))+" freed";
   if(locked>0)detail+=$" · {locked} locked "+(locked==1?"file":"files");
   shaderNotice=()=>toast.Show(title,detail,false,locked>0);
  }
  try{
   if(automatic){
    var res=await Task.Run(()=>Shaders.CheckAutoClear(paths,Stop(),Stop));
    if(res.BaselineRecorded)paths.Log("Shader build baseline recorded");
    if(res.Error!=null)paths.Log("Shader build check: "+(paths.AutoClearShaders?res.Error:"disabled during cleanup"));
    if(res.Cleared){
     string title="Shaders cleared for new "+string.Join(" / ",res.ChangedChannels)+" build";
     paths.Log($"{title} · {res.FreedBytes} bytes · {res.LockedFiles} locked");
     Report(title,res.FreedBytes,res.LockedFiles);
    }
    else if(res.LockedFiles>0)paths.Log($"Shader clear deferred · {res.LockedFiles} locked file(s)");
   }else{
    var res=await Task.Run(()=>Shaders.Clear(paths,Stop(),Stop));
    paths.Log($"Shader clear · {res.DeletedFiles} deleted · {res.FreedBytes} bytes · {res.LockedFiles} locked"+(res.Error==null?"":" · "+res.Error));
    if(res.Error!=null)shaderNotice=()=>toast.Show("Shader clear stopped",res.Error,false,true);
    else if(res.LockedFiles>0)Report("Shader cache partially cleared",res.FreedBytes,res.LockedFiles);
    else if(res.FreedBytes==0&&res.DeletedFiles==0)
     shaderNotice=()=>toast.Show("Shader cache already clean","No shader cache files found.");
    else Report("Shader cache cleared",res.FreedBytes,0);
   }
  }catch(Exception ex){
   paths.Log("Shader clear failed: "+ex.Message);
   if(!automatic)shaderNotice=()=>toast.Show("Shader clear failed",ex.Message,false,true);
  }finally{
   clearingShaders=false;
   if(!closing){
    dash.ClearingShaders=false;dash.Render();
    ShowShaderNotice();
    await RefreshShaderSize();
   }
  }
 }
 void StopUpdateForGame(){
  updateRequest?.Cancel();
  if(toast.Card.ActionLabel=="Update Now"||dash.Updating&&toast.Busy)toast.Dismiss();
 }
 void UpdateIdle(){
  Check(!closing&&!SessionBusy&&!dash.Pending&&!File.Exists(l.Journal),"Close the game and finish recovery first.");
  Check(!Application.OpenForms.Cast<Form>().Any(f=>f.Modal),"Close open dialogs before updating.");
  Session.Idle();
 }
 async Task RunUpdate(bool apply,bool automatic=false){
  if(testing||closing||UpdateBusy||SessionBusy||automatic&&!l.AutoUpdateCheck)return;
  if(automatic&&Application.OpenForms.Cast<Form>().Any(f=>f.Modal))return;
  using var request=CancellationTokenSource.CreateLinkedTokenSource(shutdown.Token);
  updateRequest=request;
  try{
   UpdateIdle();
   dash.Updating=apply;dash.CheckingUpdates=!apply;
   if(apply){
    var release=available;
    Check(release!=null,"Check for updates first.");
    dash.UpdateStatus=$"Downloading v{release.Version}…";dash.Render();
    toast.Show("Downloading update","Verifying the installer before restart",true);
    var file=await updater.DownloadAsync(release,request.Token);
    if(disposed!=0||closing)return;
    request.Token.ThrowIfCancellationRequested();
    UpdateIdle();
    updater.Launch(release,file);
    CancelShutdown();ExitThread();
   }else{
    if(!automatic)dash.UpdateStatus="Checking…";
    dash.Render();
    var release=await updater.CheckAsync(request.Token);
    if(disposed!=0||closing)return;
    request.Token.ThrowIfCancellationRequested();
    UpdateIdle();
    available=release;
    dash.AvailableUpdateVersion=release?.Version.ToString()??"";
    dash.UpdateStatus=release==null?$"Up to date (v{KeeperDashboard.Release})":$"Update available · v{release.Version}";
    if(release!=null&&(!automatic||l.AutoUpdateCheck)&&!toast.Card.Prompt){
     bool firstAnnouncement=announced.Add(release.Version);
     if(!automatic||firstAnnouncement)
      toast.UpdateAvailable(dash.AvailableUpdateVersion,()=>Command("update-apply"));
    }
   }
  }catch(Exception ex){
   if(disposed!=0||closing)return;
   l.Log("Updater: "+ex.Message);
   if(!automatic)dash.UpdateStatus=request.IsCancellationRequested?"Update paused":apply?"Update failed · retry":"Update check unavailable";
   if(apply&&toast.Busy&&!SessionBusy)toast.Dismiss();
   if(apply&&!SessionBusy&&!request.IsCancellationRequested&&!Session.Any())
    toast.Show("Update failed",ex is InvalidDataException?ex.Message:"Check your connection and try again.",false,true);
  }finally{
   updateRequest=null;
   if(disposed==0&&!closing){
    dash.Updating=dash.CheckingUpdates=false;
    dash.Render();
   }
  }
 }
 readonly Timer presence=new(){Interval=1000};
 bool monitoring;
 // Only a blocked hide survives the start of Monitor. The predicate checks its original process handle.
 Func<bool> pendingAutoHide;
 internal void SessionStarted(Func<bool> current){
  pendingAutoHide=current;
  TrySessionAutoHide();
 }
 void TrySessionAutoHide(){
  if(pendingAutoHide==null)return;
  if(closing||!dash.Visible||dash.WindowState==FormWindowState.Minimized||!pendingAutoHide()||dash.TryHideToTray())
   pendingAutoHide=null;
 }
 int disposed,cancelled;
 internal void SetPresence(RunningApps apps){
  TrySessionAutoHide();
  if(dash.LauncherOpen==apps.Launcher&&dash.InGame==apps.Game)return;
  if(apps.Game&&!dash.InGame){
   StopUpdateForGame();
   stopShaders=shaderCheckDue=true;
  }
  dash.LauncherOpen=apps.Launcher;dash.InGame=apps.Game;
  dash.Repairing=repairing||monitoring&&!dash.InGame;
  if(!apps.Game)dash.GameChannel="";
  if(dash.Running)dash.Waiting=false;
  dash.Render();
 }
 void Poll(){
  if(!testing&&!closing)SetPresence(RunningApps.Read());
 }
 internal void CancelShutdown(){
  closing=true;
  if(Interlocked.Exchange(ref cancelled,1)==0)
   try{shutdown.Cancel();}catch(ObjectDisposedException){}
 }
 readonly ContextMenuStrip menu=new(){Renderer=new KeeperMenuRenderer()};
 readonly NotifyIcon tray=new();
 readonly Icon appIcon,trayIcon;
 readonly Timer devices=new(){Interval=700},retry=new(){Interval=400},fallback=new(){Interval=2000};
 readonly CancellationTokenSource shutdown=new();
 KeeperEvents events;
 LaunchSignals signals;
 long lastWake;
 void Wake(string reason){
  if(reason=="RSI log"){
   long now=Environment.TickCount64;
   if(now-Interlocked.Read(ref lastWake)<150)return;
   Interlocked.Exchange(ref lastWake,now);
  }
  Post(()=>{
   if(reason!="RSI log"&&(monitoring||!dash.Armed))Poll();
   if(!dash.Armed)return;
   if(reason!="RSI log")l.Log("Signal "+reason);
   if(signals?.Failed==true&&!dash.InGame)fallback.Start();
   if(!monitoring)Probe(false);
  });
 }
 volatile bool closing;
 bool ready,probing,repairing,first=true;
 string cloud="";
 long lastProbe;
 internal KeeperApp(Layout paths,bool testing=false){
  this.testing=testing;toast=new(testing);
  updater=new(paths,UpdateIdle);
  dash.AutoUpdateCheck=paths.AutoUpdateCheck;
  dash.AutoClearShaders=paths.AutoClearShaders;
  l=paths;store=new(l);string ui=Path.Combine(AppContext.BaseDirectory,"Interface");
  string iconPath=Path.Combine(ui,"Keeper.ico");
  appIcon=new Icon(iconPath,SystemInformation.IconSize);
  trayIcon=new Icon(iconPath,SystemInformation.SmallIconSize);
  dash.Icon=toast.Card.Icon=appIcon;
  dash.Space=Image.FromFile(Path.Combine(ui,"orbit.jpg"));
  dash.FormClosing+=(_,e)=>{if(e.CloseReason==CloseReason.UserClosing && !closing){e.Cancel=true;dash.TryHideToTray();}};
  dash.Command+=Command;
  dash.InventoryChanged+=(_,_)=>{if(!dash.InGame&&(dash.Armed||File.Exists(l.Locks))){devices.Stop();devices.Start();}};
  devices.Tick+=(_,_)=>{
   devices.Stop();
   try{if(File.Exists(l.Locks))BindingGuard.Reconnected(l,Session.Any(),KeeperPads.Devices());}
   catch(Exception e){l.Log("Reconnect check: "+e.Message);}
   Inventory();Refresh();
  };
  retry.Tick+=(_,_)=>{retry.Stop();if(events?.Fault==true)Watch();Probe(false);};
  fallback.Tick+=(_,_)=>Probe(false);
  if(!File.Exists(l.Profile("LIVE"))&&File.Exists(l.Profile("PTU")))dash.Channel="PTU";
  ReadGuard();dash.WindowsWatch=File.Exists(l.Signal);
  cloud=File.Exists(l.Cloud)?File.ReadAllText(l.Cloud).Trim():"";dash.CloudText=cloud==""?"Off":"Copy pending";
  Add("Open StarKeep","open");Add("Play via RSI Launcher","play");Add("Watch launches and controllers","watch");
  Add("Start session now","refresh");Add("Extra process check (2 seconds)","windows");Add("Binding Guard","guard");Add("Auto-Rebinding","auto");
  Add("Lock Bindings on Mismatch","lock");Add("Controller Hub","hub");
  Add("Unlock Bindings","unlock");Add("Restore Previous Binds","previous");
  Add("Save profile…","save");Add("Load profile…","load");Add("Open local backups","folder");Add("Restore a snapshot…","restore");
  Add("Clear shader cache","clear-shaders");Add("Choose library folder…","library");
  Add("Recover interrupted repair","recovery");Add("Past exports","exports");Add("Choose cloud folder…","cloud");Add("Turn off cloud copy","off");
  Add("Check for Updates","update-check");Add("Exit StarKeep","quit");
  menu.Opening+=(_,_)=>{Poll();foreach(ToolStripMenuItem item in menu.Items){
   if(item.Name is "update-check" or "update-apply"){
    item.Name=available==null?"update-check":"update-apply";
    item.Text=available==null?"Check for Updates":$"Install Update (v{available.Version})";
   }
   if(item.Name=="play")item.Text=dash.Running?"Running":"Play via RSI Launcher";
   item.Checked=item.Name switch{"watch"=>dash.Armed,"guard"=>dash.GuardEnabled,"lock"=>dash.LockOnMismatch,"auto"=>dash.AutoFix,"windows"=>dash.WindowsWatch,_=>false};
   item.Enabled=item.Name switch{
    "update-check" or "update-apply"=>!SessionBusy&&!UpdateBusy&&!dash.Pending,
    "clear-shaders"=>!SessionBusy&&!clearingShaders&&!dash.Pending,
    "play"=>!dash.Running&&!dash.Pending,
    "previous"=>dash.HasPrevious&&!dash.InGame&&!monitoring&&!dash.Pending,
    "unlock"=>dash.Locked&&!repairing,
    "auto" or "lock"=>dash.GuardEnabled&&!dash.InGame&&!monitoring,
    "library"=>!dash.Locked&&!dash.InGame&&!monitoring&&!dash.Pending,
    "watch" or "guard" or "load" or "restore" or "recovery"=>!dash.InGame&&!monitoring,
    "off"=>cloud.Length!=0,_=>true};
  }};
  tray.Icon=trayIcon;tray.Text="StarKeep "+KeeperDashboard.Release;tray.ContextMenuStrip=menu;tray.DoubleClick+=(_,_)=>Command("open");
  if(!testing){
   Updater.Cleanup(l);
   updateTimer.Tick+=(_,_)=>{
    updateTimer.Interval=6*60*60*1000;
    _=RunUpdate(false,true);
   };
   updateTimer.Start();
   ReleaseIdle("startup");
   presence.Tick+=(_,_)=>{
    var apps=RunningApps.Read();
    if(apps.Game&&!monitoring&&dash.Armed)Probe(false);
    else SetPresence(apps);
    CheckIdleShaders();
    ShowShaderNotice();
   };
   presence.Start();
   tray.Visible=true;
   SystemEvents.PowerModeChanged+=Power;
   Open();l.Log("v"+KeeperDashboard.Release+" started PID="+Environment.ProcessId);
  }
 }
 void Add(string text,string command){var item=new ToolStripMenuItem(text){Name=command};item.Click+=(_,_)=>Command(item.Name);menu.Items.Add(item);}
 void Post(Action a){try{if(!closing && dash.IsHandleCreated)dash.BeginInvoke((Action)(()=>{if(!closing)a();}));}catch(InvalidOperationException){}}
 void Power(object sender,PowerModeChangedEventArgs e){if(e.Mode==PowerModes.Resume)Post(()=>{signals?.Dispose();signals=null;Watch();Inventory();Probe(false);});}
 void Open(){
  pendingAutoHide=null;
  if(!testing){
   if(first){first=false;Arm(true);}else if(!monitoring&&!dash.InGame){store.Index();Inventory();}
  }
  if(dash.WindowState==FormWindowState.Minimized)dash.WindowState=FormWindowState.Normal;
  if(!dash.Visible)dash.PositionOnActiveMonitor();
  Refresh();dash.Show();dash.Activate();
  if(!testing){
   if(shaderCheckDue&&!SessionBusy&&!dash.Pending)CheckIdleShaders();
   else _=RefreshShaderSize();
  }
 }
 void ReadGuard(){
  dash.GuardEnabled=l.GuardEnabled;dash.AutoFix=!File.Exists(l.Pause);dash.LockOnMismatch=!File.Exists(l.NoLock);
 }
 void ReleaseIdle(string why){
  if(!File.Exists(l.Locks))return;
  try{BindingGuard.RecoverIdle(l,Session.Any(),why);}
  catch(Exception e){l.Log("Guard recovery: "+e.Message);toast.Show("Unlock needed",e.Message,false,true);}
 }
 internal void Refresh(){
  Poll();
  dash.NotifyChanges=l.NotifyChanges;dash.CanTransfer=!monitoring&&l.BothInstalled;
  dash.Pending=File.Exists(l.Journal);
  dash.Locked=File.Exists(l.Locks);dash.Repairing=repairing||monitoring&&!dash.InGame;
  try{dash.HasPrevious=BindHistory.Previous(l)!=null;}catch(Exception){dash.HasPrevious=false;}
  dash.ChannelFolder=l.Root(dash.Channel);
  try{dash.ActiveProfile=store.Active(dash.Channel);}catch(Exception){dash.ActiveProfile="State unavailable";}
  dash.Cloud=cloud.Length!=0;dash.Folder=cloud;dash.CopyProblem=dash.CloudText.StartsWith("Copy pending");
  dash.Saved=store.Latest!=null&&File.Exists(store.Latest)?File.GetLastWriteTime(store.Latest).ToString("MMM d, yyyy  h:mm:ss tt"):"No snapshot yet";
  if(dash.Page==2)dash.SetFiles(store.HistoryRows());
  dash.Render();
 }
 void Inventory(){
  if(!dash.Armed||dash.InGame||monitoring)return;
  ready=false;
  try{
   var pads=Devices.Get(l,true);
   dash.PadText=pads.Label;ready=true;dash.Summary=pads.Rows.Length+" trusted devices connected";
   dash.Issue=KeeperTransaction.Competing()?"Close SCLC before launch":"";
   dash.Info=dash.Issue!=""?"SCLC is running. Close it before launch.":dash.GuardEnabled&&dash.AutoFix?"StarKeep confirms the game order at launch.":"Automatic repair paused. Backups remain enabled.";
  }catch(Exception e){
   dash.Issue="Check controllers";dash.Summary="Automatic correction paused";dash.Info=e.Message;dash.PadText="";
   try{
    var actual=KeeperPads.Devices();var known=JsonSerializer.Deserialize<Inventory>(File.ReadAllText(Path.Combine(l.Home,"controllers.json")));
    dash.PadText=string.Join(Environment.NewLine,known.Devices.Select(p=>$"JS{p.LastGameSlot}   {p.Display}   /   "+(actual.Count(d=>d.instance.ToString()==p.Instance && d.product.ToString()==p.Product)==1?"Connected":"Missing")));
   }catch{}
  }
  Refresh();
 }
 void Arm(bool on){
  if(monitoring||(!on&&dash.InGame))return;
  dash.Armed=on;dash.Waiting=false;dash.Status=on?"Watching for LIVE or PTU":"Checks paused";
  if(!on){dash.Issue="";dash.PadText="";dash.Summary="Controller checks paused";dash.Info="Refresh to resume watching.";}
  Watch();if(on){Inventory();Probe(false);}Refresh();
 }
 void Watch(){
  events?.Dispose();fallback.Stop();
  bool idle=dash.Armed&&!monitoring;
  if(!dash.Armed){signals?.Dispose();signals=null;}
  else signals??=new LaunchSignals(Wake,l);
  var roots=idle && signals?.Failed==true?new[]{"LIVE","PTU"}.Select(l.Root).Where(Directory.Exists).ToArray():[];
  events=new KeeperEvents(dash,Open,()=>Probe(true),roots,Program.Signal);
  if(idle && (dash.WindowsWatch||signals?.Failed==true))fallback.Start();
  if(idle && (events.Fault)){dash.Issue=dash.Status="Launch watch unavailable";retry.Start();}
 }
 void Probe(bool fromLog){
  if(!dash.Armed||monitoring||closing||probing)return;
  if(fromLog && Environment.TickCount64-lastProbe<200){retry.Start();return;}
  lastProbe=Environment.TickCount64;probing=true;
  try{
   var game=Session.Find(l);
   if(game!=null){l.Log("Confirmed "+game.Channel+" PID="+game.Pid);retry.Stop();_=Monitor(game);}
   else {if(fromLog)retry.Start();if(!fromLog)Poll();}
  }catch(Exception e){dash.Issue="Launch check failed";dash.Info=dash.Status=e.Message;if(fromLog)retry.Start();Refresh();}
  finally{probing=false;}
 }
 void Copy(string channel=null,bool silent=false){
  if(cloud.Length==0){dash.CloudText="Off";return;}
  bool copying=false;
  try{
   store.Copy(cloud,()=>{
    if(silent)return;
    copying=true;
    toast.Show(channel==null?"Syncing":$"Syncing {channel} settings…","Copying the verified ZIP to your folder",true);
   });
   dash.CloudText=store.Latest==null?"Waiting for first save":"Copied to folder";
  }catch{dash.CloudText="Copy pending · local ZIP safe";}
  finally{if(copying)toast.Dismiss();}
 }
 internal static string PreserveLaunch(Layout layout,Store store,Snapshot launch,string channel,byte[] original,bool repaired)
  =>LaunchBaseline(layout,store,launch,channel,original,repaired)?.Signature;
 static Snapshot LaunchBaseline(Layout layout,Store store,Snapshot launch,string channel,byte[] original,bool repaired){
  if(original!=null)launch.Files[channel+"/USER/Client/0/Profiles/default/actionmaps.xml"]=original;
  if(!launch.Ready(channel))return null;
  if(!File.Exists(layout.Journal)&&store.SaveLaunch(launch,channel))layout.Log("Launch backup verified · "+channel);
  // Only the backup should contain the original slot order.
  var baseline=repaired?store.Read(channel):launch;
  return baseline.Ready(channel)?baseline.Scope(channel):null;
 }
 internal static Snapshot SaveSample(Store store,Snapshot state,bool exiting,out bool saved,string channel=null,string baseline=null){
  saved=store.Save(state);
  if(!exiting)return null;
  bool changed=baseline==null?saved:baseline!=state.Scope(channel).Signature;
  return changed?state:null;
 }
 internal static void NotifyExit(Layout layout,Toast banner,string channel,string active,int changes,Action<SaveProfileDialog> show,string[] diff=null){
  if(changes<=0||!layout.NotifyChanges)return;
  banner.Changed(channel,active,()=>{
   using var dialog=new SaveProfileDialog(channel,_=>active,changes,diff:diff);
   show(dialog);
  });
 }
 void OfferProfile(){
  using var dialog=new SaveProfileDialog(dash.Channel,store.Active);
  ShowSave(dialog,null);
 }
 void ShowSave(SaveProfileDialog dialog,Snapshot snapshot){
  toast.Dismiss();
  try{
   dialog.Icon=appIcon;
   if(dialog.ShowDialog(snapshot==null&&dash.Visible?dash:null)!=DialogResult.OK||closing)return;
   Check(!repairing&&!File.Exists(l.Journal),"Wait for startup or recovery to finish.");
   store.SaveNamed(snapshot??store.Read(),dialog.ProfileName,dialog.Channel);
   if(!monitoring)dash.Channel=dialog.Channel;
   Copy();Refresh();
   toast.Show("Profile saved",dialog.ProfileName);
  }catch(Exception e){
   l.Log("Named profile: "+e.Message);
   toast.Show(snapshot==null?"Could not save profile":"Automatic backup safe",e.Message,false,true);
  }
 }
 void LoadProfile(){
  void Idle(){
   Session.Idle();
   Check(!closing&&!monitoring&&!repairing&&!dash.InGame&&!File.Exists(l.Journal),"Resolve recovery and close the game first.");
  }
  Idle();
  var actions=new ProfileLibraryActions(store.Profiles,
   (item,name)=>{Idle();var result=store.RenameProfile(item,name);Refresh();return result;},
   item=>{Idle();store.DeleteProfile(item);Refresh();},
   (item,path)=>{Idle();store.ExportProfile(item,path);},
   path=>{Idle();var result=store.ImportProfile(path);Refresh();return result;});
  using var dialog=new LoadProfileDialog(store.Profiles(),dash.Channel,actions:actions){Icon=appIcon};
  if(dialog.ShowDialog(dash.Visible?dash:null)!=DialogResult.OK||closing)return;
  store.LoadNamed(dialog.Selected,Idle);
  dash.Channel=dialog.Selected.Stamp.Channel;
  Copy();Inventory();toast.Show("Profile loaded",dialog.Selected.Stamp.Name);
 }
 internal static bool ReportRepair(Layout l,KeeperDashboard dash,Toast toast,string channel,int pid,
  string result,string lockReason,int installed,int controllers,int milliseconds){
  if(lockReason!=null){
   dash.Issue="Bindings locked";dash.Info=lockReason;
   toast.Show($"{channel} bindings locked",lockReason,false,true);
   return false;
  }
  dash.Issue="";
  if(result.StartsWith("Updated file",StringComparison.Ordinal)){
   toast.Show($"{channel} keybinds applied",installed>1?$"All channels aligned · {milliseconds} ms":$"{controllers} controllers aligned · {milliseconds} ms");
   return true;
  }
  if(result=="Already matched"){
   toast.Show($"{channel} keybinds verified",$"{controllers} controllers ready · order matched");
   return true;
  }
  if(toast.Busy)toast.Dismiss();
  l.Log($"{channel} pid={pid} repair skipped · {result}");
  return false;
 }
 async Task Monitor(Session game){
  StopUpdateForGame();
  stopShaders=shaderCheckDue=true;
  monitoring=true;
  Snapshot offer=null,launchScoped=null;string exitZip=null;
  int changed=0;
  dash.InGame=true;dash.GameChannel=game.Channel;
  if(dash.Channel!=game.Channel){
   dash.Channel=game.Channel;dash.ChannelFolder=l.Root(game.Channel);dash.ActiveProfile="Checking…";
  }
  dash.Waiting=false;dash.Issue="";repairing=true;Watch();
  var ct=shutdown.Token;
  try{
   if(!testing)SessionStarted(game.Current);
   string channel=game.Channel;
   dash.Status="Checking profile";
   if(!Repair.PastStartup(game.Started,DateTime.UtcNow))
    toast.Show($"Importing {channel} keybinds…","Verifying controller order and settings",true);
   dash.Render();
   string result;
   var repairTask=Task.Run(()=>Repair.Run(l,game,ct),ct);
   var capture=Task.Run(()=>store.Read(channel),ct);
   try{
    result=await repairTask;
   }catch(Exception e){result=e.GetBaseException().Message;}
   if(closing)return;
   repairing=false;
   if(game.LastRepairSummary!=null)dash.RecordRepair(game.Channel,game.LastRepairSummary);
   bool verified=ReportRepair(l,dash,toast,channel,game.Pid,result,game.LockReason,
    game.InstalledChannels,game.ControllerCount,game.RepairMilliseconds);
   Refresh();
   string baseline=null;
   try{
    var launch=await capture;
    if(closing)return;
    launchScoped=LaunchBaseline(l,store,launch,channel,game.OriginalBindings,game.LastRepairSummary!=null);
    baseline=launchScoped?.Signature;
   }catch(Exception e){l.Log("Launch backup unavailable: "+e.Message);}
   var stable=new Stability();bool started=false,exiting=false;long endBy=0;
   while(!ct.IsCancellationRequested){
    bool live=Session.Any();
    if(live&&(!game.Current()||exiting))throw new IOException("Session changed. Previous exit save unconfirmed.");
    if(!live&&!exiting){
     ReleaseIdle("game exit");
     exiting=true;stable.Reset();endBy=Environment.TickCount64+45000;
     toast.Dismiss();
    }
    try{
     if(File.Exists(l.Journal))throw new IOException("Repair recovery required");
     var state=store.Read();
     if(stable.Accept(state,game.Channel,exiting?3:2)){
      if(exiting && Session.Any())throw new IOException("New game session");
      var scoped=state.Scope(channel);
      launchScoped??=scoped;
      baseline??=scoped.Signature;
      offer=SaveSample(store,state,exiting,out bool saved,channel,baseline);
      Copy(channel,true);dash.Status=saved?"Profile saved":"Profile up to date";
      if(exiting){
       l.Log("Exit "+game.Pid+" "+dash.Status+" "+Path.GetFileName(store.Latest));
       changed=Store.Changes(baseline,scoped.Signature);exitZip=store.Latest;
       break;
      }
      if(!started){
       started=true;
       if(verified){
        var current=Devices.Get(l);
        Check(Bindings.Order(Read(l.Profile(game.Channel))).SequenceEqual(current.Last),"Unconfirmed controller order");
        dash.PadText=current.Label;dash.Summary=current.Rows.Length+" trusted devices connected";
       }
      }
     }else dash.Status="Checking settings";
    }catch(Exception e){
     stable.Reset();dash.Status="Waiting for readable settings";dash.Info=e.Message;
     if(!exiting){dash.Issue="Check profile";toast.Show($"{channel} settings check",e.Message,false,true);}
    }
    if(exiting && Environment.TickCount64>endBy)throw new IOException("Exit backup unconfirmed. Check Backups.");
    Refresh();await Task.Delay(3000,ct);
   }
  }catch(OperationCanceledException){}catch(Exception e){
   if(!closing){l.Log(e.Message);toast.Show($"{game.Channel} session check",e.Message,false,true);}
  }finally{
   pendingAutoHide=null;
   game.Dispose();repairing=false;monitoring=false;
   if(!closing){
    ReleaseIdle("session ended");
    Poll();dash.Issue="";dash.Status="Watching for LIVE or PTU";Watch();Inventory();Refresh();
    if(Session.Any())retry.Start();
    else CheckIdleShaders();
   }
  }
  if(offer!=null&&!closing){
   try{
    if(!closing&&!monitoring&&!Session.Any()&&exitZip!=null&&store.Latest==exitZip)
     NotifyExit(l,toast,game.Channel,store.Active(game.Channel),changed,dialog=>{
      if(!closing&&!monitoring&&!Session.Any()&&store.Latest==exitZip)ShowSave(dialog,offer);
     },Store.DiffSummary(launchScoped,offer,game.Channel));
   }catch(OperationCanceledException){}catch(Exception ex){l.Log("Exit prompt skipped: "+ex.Message);}
  }
 }
 bool Ask(string text)=>MessageBox.Show(dash,text,"StarKeep",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)==DialogResult.Yes;
 void Restore(string file){
  Session.Idle();Check(!monitoring&&!dash.InGame&&!File.Exists(l.Journal),"Resolve recovery and close the game first.");
  if(!Ask($"Restore {Path.GetFileName(file)}? A backup of your current settings will be saved first."))return;
  store.Restore(file,Session.Idle);Copy();Inventory();toast.Show("Snapshot restored","Previous settings backed up");
 }
 internal static string Selected(string path){
  Check(!string.IsNullOrEmpty(path),"Select a backup snapshot first.");
  return path;
 }
 internal static string WatchMessage(string info)=>string.IsNullOrWhiteSpace(info)?"Launch watch is unavailable. Refresh or check controllers.":info;
 void ChangeLibrary(string path){
  Session.Idle();
  Check(!monitoring&&!repairing&&!File.Exists(l.Journal),"Close the game and resolve recovery first.");
  Check(!File.Exists(l.Locks),"Unlock bindings before switching libraries.");
  var library=Discovery.Library(path);
  Check(library!=null,"Select a StarCitizen library with a LIVE or PTU folder.");
  var next=l with{Base=library};
  var newStore=new Store(next);
  Text(l.LibraryFile,library);
  stopShaders=shaderCheckDue=true;
  l=next;store=newStore;
  dash.Channel=File.Exists(l.Profile("PTU"))&&!File.Exists(l.Profile("LIVE"))||!Directory.Exists(l.Root("LIVE"))?"PTU":"LIVE";
  signals?.Dispose();signals=null;Watch();Inventory();
  toast.Show("Library updated",library);
 }
 internal Action<string> TestRoute;
 internal ToolStripMenuItem[] MenuCommands=>menu.Items.Cast<ToolStripMenuItem>().ToArray();
 void Command(string id){
  if(testing&&TestRoute!=null){TestRoute(id);return;}
  try{
   switch(id){
    case "clear-shaders":
     _=RunShaders(false);break;
    case "autoshaders":
     Plain(l.NoAutoClearShaders);
     if(l.AutoClearShaders)Text(l.NoAutoClearShaders,"off");else File.Delete(l.NoAutoClearShaders);
     dash.AutoClearShaders=l.AutoClearShaders;
     l.Log("Auto-clear shaders on new build "+(dash.AutoClearShaders?"enabled":"disabled"));
     break;
    case "autoupdate":
     if(l.AutoUpdateCheck)Text(l.NoAutoUpdate,"off");else File.Delete(l.NoAutoUpdate);
     dash.AutoUpdateCheck=l.AutoUpdateCheck;break;
    case "update-check":case "update-apply":
     _=RunUpdate(id=="update-apply");break;
    case "history":case "channel":break;
    case "open":Open();break;
    case "watch":Arm(!dash.Armed);break;
    case "guard":
     Check(!monitoring&&!dash.InGame,"Wait for the current session to finish.");
     Text(l.Master,l.GuardEnabled?"off":"on");ReadGuard();Inventory();break;
    case "lock":
     Check(l.GuardEnabled&&!monitoring&&!dash.InGame,"Enable Binding Guard and close the game first.");
     if(File.Exists(l.NoLock))File.Delete(l.NoLock);else Text(l.NoLock,"off");
     ReadGuard();break;
    case "unlock":
     Check(!repairing,"Wait for the controller check to finish.");
     Check(File.Exists(l.Locks),"There are no StarKeep locks to release.");
     int released=BindingGuard.Unlock(l,"manual unlock");
     dash.Issue="";toast.Show("Bindings unlocked",$"{released} channel(s) released");break;
    case "previous":
     Session.Idle();Check(!monitoring&&!File.Exists(l.Journal),"Close the game and resolve recovery first.");
     var previous=BindHistory.Previous(l);
     Check(previous!=null,"No previous bindings for this library.");
     if(Ask($"Restore previous bindings from {Path.GetFileNameWithoutExtension(previous)} UTC? Current bindings will be backed up first.")){
      BindHistory.Restore(l,previous,Session.Idle);Inventory();
      toast.Show("Previous bindings restored","Controller files verified");
     }
     break;
    case "hub":
     using(var hub=new ControllerHubDialog(l,KeeperPads.Devices,()=>{
      Session.Idle();Check(!monitoring&&!closing,"Wait for the current session to finish.");
     }){Icon=appIcon})hub.ShowDialog(dash.Visible?dash:null);
     Inventory();break;
    case "refresh":if(!dash.InGame)Arm(true);break;
    case "play":
     Poll();if(dash.Running)break;
     Check(!monitoring,"Waiting for settings to settle.");
     Check(!KeeperTransaction.Competing()&&!File.Exists(l.Journal),"Close SCLC and resolve pending repairs first.");
     Arm(true);Poll();if(dash.Running||monitoring)break;
     Check(events!=null&&!events.Fault && (ready||!l.Rebind||l.Protect&&File.Exists(l.Controllers)),WatchMessage(dash.Info));
     var exe=Discovery.LauncherPath(l);
     Check(File.Exists(exe),"Open the official RSI Launcher manually.");
     Process.Start(new ProcessStartInfo(exe){UseShellExecute=true,WorkingDirectory=Path.GetDirectoryName(exe)})?.Dispose();
     dash.LauncherOpen=true;dash.Waiting=true;dash.Status="Waiting for Star Citizen";break;
    case "save":case "newsave":
     Check(!repairing&&!File.Exists(l.Journal),"Wait for startup or recovery to finish.");
     OfferProfile();break;
    case "load":LoadProfile();break;
    case "browse":case "restore":
     using(var dlg=new OpenFileDialog{InitialDirectory=l.Backups,Filter="Settings backup|*.zip"})if(dlg.ShowDialog(dash)==DialogResult.OK)Restore(dlg.FileName);break;
    case "folder":case "directory":case "exports":
     var folder=id=="exports"?Path.Combine(l.Home,"Adjusted controls"):l.Backups;
     Directory.CreateDirectory(folder);Process.Start(new ProcessStartInfo(folder){UseShellExecute=true})?.Dispose();break;
    case "auto":
     Check(!monitoring&&!dash.InGame,"Wait for this session to finish.");
     Check(l.GuardEnabled,"Enable Binding Guard first.");
     Text(l.Master,"on");
     if(dash.AutoFix)Text(l.Pause,"paused");else File.Delete(l.Pause);
     dash.AutoFix=!File.Exists(l.Pause);Inventory();break;
    case "notify":
     if(l.NotifyChanges){Text(l.NoNotify,"off");if(toast.Card.Prompt)toast.Dismiss();}
     else File.Delete(l.NoNotify);
     break;
    case "transfer":{
     void Idle(){Session.Idle();Check(!closing&&!monitoring&&!repairing&&!dash.InGame,"Close the game before transferring settings.");}
     Store.TransferPlan Plan(string from)=>store.PlanTransfer(from,Idle);
     using var dialog=new TransferDialog(Plan(dash.Channel),Plan){Icon=appIcon};
     if(dialog.ShowDialog(dash)!=DialogResult.OK)break;
     store.Transfer(dialog.Plan,Idle);Copy();Inventory();
     toast.Show("Settings transferred",dialog.Plan.Source+" → "+dialog.Plan.Target+" · Autosave verified");
     break;
    }
    case "windows":
     if(dash.WindowsWatch)File.Delete(l.Signal);else Text(l.Signal,"enabled");
     dash.WindowsWatch=File.Exists(l.Signal);Watch();break;
    case "library":
     using(var dlg=new FolderBrowserDialog{Description="Select the game library or StarCitizen folder",ShowNewFolderButton=false}){
      if(dlg.ShowDialog(dash)==DialogResult.OK)ChangeLibrary(dlg.SelectedPath);
     }break;
    case "cloud":
     using(var dlg=new FolderBrowserDialog{Description="Choose a private sync folder for copies of your local backups"}){
      if(dlg.ShowDialog(dash)!=DialogResult.OK)break;
      var destination=Discovery.CloudFolder(l,dlg.SelectedPath);
      if(Ask("Copy backup ZIP files to this folder? Your provider handles upload.")){
       Text(l.Cloud,destination);cloud=destination;Copy();
      }
     }break;
    case "off":File.Delete(l.Cloud);cloud="";Copy();break;
    case "repair":MessageBox.Show(dash,"StarKeep checks the actual controller order during startup. Reconnect missing hardware before launching. Use Recovery for interrupted repairs or Restore for snapshots.","Controller repair");break;
    case "recovery":
     Session.Idle();Check(!monitoring&&!dash.InGame && File.Exists(l.Journal),"No interrupted repair is available while idle.");
     if(Ask("Restore verified originals from the interrupted repair? Newer edits are preserved.")){
      Recovery.Undo(l,Session.Idle);Inventory();toast.Show("Recovery complete","Original bindings verified");
     }break;
    case "quit":
     Check(!repairing,"Please wait for the startup check to finish.");
     if(!monitoring||Ask("Exit StarKeep now? The exit backup will be skipped.")){CancelShutdown();ExitThread();}break;
    default:if(id.StartsWith("file"))Restore(Selected(dash.SelectedBackup));break;
   }
  }catch(Exception e){toast.Show("StarKeep needs attention",e.Message,false,true);l.Log("Command "+id+": "+e.Message);}
  if(!closing)Refresh();
 }
 protected override void Dispose(bool disposing){
  if(Interlocked.Exchange(ref disposed,1)!=0){base.Dispose(disposing);return;}
  if(disposing){CancelShutdown();updateTimer.Dispose();updater.Dispose();presence.Dispose();SystemEvents.PowerModeChanged-=Power;signals?.Dispose();events?.Dispose();
   tray.Visible=false;tray.Dispose();menu.Dispose();retry.Dispose();devices.Dispose();fallback.Dispose();toast.Dispose();dash.Dispose();trayIcon.Dispose();appIcon.Dispose();shutdown.Dispose();}
  base.Dispose(disposing);
 }
}
