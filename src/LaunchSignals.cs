using System.Management;

// Process lifecycle only. An RSI log notification can wake the path check,
// but it never authorizes a repair or reads launcher contents.
internal sealed class LaunchSignals : IDisposable {
 readonly List<ManagementEventWatcher> watchers=new();
 readonly FileSystemWatcher launcher;
 volatile bool stopped;
 public bool Failed { get; private set; }
 public LaunchSignals(Action<string> wake,Layout layout){
  try{
   foreach(string kind in new[]{"Creation","Deletion"}){
    var q="SELECT * FROM __Instance"+kind+"Event WITHIN 1 WHERE TargetInstance ISA 'Win32_Process' AND (TargetInstance.Name='StarCitizen.exe' OR TargetInstance.Name='RSI Launcher.exe')";
    var w=new ManagementEventWatcher(q);
    watchers.Add(w);
    w.EventArrived+=(_,e)=>{
     try{
      using var evt=e.NewEvent;
      var obj=(ManagementBaseObject)evt["TargetInstance"];
      if(!stopped)wake(kind+" "+obj["Name"]);
     }catch(Exception){if(!stopped)wake("Process signal");}
    };
    w.Stopped+=(_,_)=>{if(!stopped){Failed=true;wake("WMI stopped");}};
    w.Start();
   }
   layout.Log("WMI creation and deletion armed (1s)");
  }catch(Exception e){Failed=true;layout.Log("WMI unavailable, fallback active: "+e.Message);}
  try{
   var folder=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),@"rsilauncher\logs");
   launcher=new FileSystemWatcher(folder,"*.log"){NotifyFilter=NotifyFilters.Size|NotifyFilters.LastWrite|NotifyFilters.FileName};
   launcher.Created+=(_,_)=>{if(!stopped)wake("RSI log");};
   launcher.Changed+=(_,_)=>{if(!stopped)wake("RSI log");};
   launcher.Error+=(_,_)=>{if(!stopped)wake("RSI watcher error");};
   launcher.EnableRaisingEvents=true;
   layout.Log("RSI log notifications armed");
  }catch(Exception e){layout.Log("RSI log watch unavailable: "+e.Message);}
 }
 public void Dispose(){
  stopped=true;launcher?.Dispose();
  foreach(var w in watchers){try{w.Stop();}catch{}w.Dispose();}
 }
}