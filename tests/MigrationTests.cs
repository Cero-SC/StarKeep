using static Safe;

partial class Tests {
 static void MigrationTests(string tmp){
  string root=Path.Combine(tmp,"migration");
  string old=Path.Combine(root,"SC Settings Keeper"),home=Path.Combine(root,"StarKeep");
  string Legacy(string file)=>Path.Combine(old,file);
  string Target(string file)=>Path.Combine(home,file);
  Layout.MigrateLegacyData(old,home);
  Check(!Directory.Exists(home),"created a home for an absent legacy install");
  string[] keep=[
   "controllers.json","active-profiles.json","sync-folder.txt","library-folder.txt","verified-input-order.txt","binding-guard.txt",
   "disable-profile-change-notify","disable-auto-update-check","pause-auto-rebind","guard-disabled","disable-mismatch-lock","use-windows-notification",
   "Adjusted controls/device/left.xml","Backups/SC-Named-example.zip","Backups/SC-Safety-LIVE--Autosave.zip",
   "Backups/SC-Profiles-example.zip","Backups/BindHistory/old.xml","Backups/Snapshots/previous.xml",
   "Backups/BindingGuard/session/PTU.xml","Backups/BindingGuard/session/LIVE.xml"
  ];
  string[] skip=[
   "Versions/old/app.exe","Updates/old.exe","Interface/old.png","session.log","pending-repair.json","guard-locks.json",
   "README-old.txt","startup-checks.txt","Keeper.ps1","unlisted.json","Backups/.stage-failed/temp.xml",
   "Backups/deep/.STAGE-skip/data.xml","Backups/nested/Versions/app.exe","Backups/Updates/ignored.zip",
   "Backups/Interface/logo.png","Backups/log.LOG","Backups/partial.tmp","Backups/previous.BAK",
   "Backups/guard-locks.json","Backups/pending-repair.json","Backups/Keeper.ps1","Backups/README.txt",
   "Adjusted controls/startup-checks.txt","Adjusted controls/.stage-reset/entry.xml"
  ];
  const string locked="Backups/locked.zip";
  foreach(string path in keep.Concat(skip).Append(locked))Text(Legacy(path),"fixture "+path);
  File.WriteAllBytes(Legacy("disable-auto-update-check"),[]);
  Text(Target("library-folder.txt"),"target override");
  Text(Target("Adjusted controls/device/left.xml"),"target edit");
  string[] InventoryOf(string path)=>Directory.GetFileSystemEntries(path,"*",SearchOption.AllDirectories)
   .Order().Select(f=>f+"|"+File.GetAttributes(f)+"|"+File.GetLastWriteTimeUtc(f).Ticks+"|"+(File.Exists(f)?Digest(f):"")).ToArray();
  var before=InventoryOf(old);
  using(var shared=File.Open(Legacy("controllers.json"),FileMode.Open,FileAccess.ReadWrite,FileShare.ReadWrite))
  using(var lease=File.Open(Legacy(locked),FileMode.Open,FileAccess.Read,FileShare.None))
   Layout.MigrateLegacyData(old,home);
  Check(File.Exists(Target("controllers.json"))&&Digest(Target("controllers.json"))==Digest(Legacy("controllers.json")),"shared controller file skipped or changed");
  Console.WriteLine("PASS migration copies controllers.json while a shared read/write handle is open");
  Check(!File.Exists(Target(locked))&&skip.All(x=>!File.Exists(Target(x))),"excluded file migrated");
  Check(Directory.GetFiles(home,"*",SearchOption.AllDirectories).Length==keep.Length,"unexpected staging files");
  foreach(var path in keep){
   string expected=path switch{"library-folder.txt"=>"target override","Adjusted controls/device/left.xml"=>"target edit",_=>null};
   Check(expected==null?Digest(Target(path))==Digest(Legacy(path)):File.ReadAllText(Target(path))==expected,"migration "+path);
  }
  Check(!Directory.Exists(Target("Backups/.stage-failed"))&&!Directory.Exists(Target("Versions")),"excluded directory copied");
  Check(InventoryOf(old).SequenceEqual(before),"legacy contents or metadata changed");
  Console.WriteLine("PASS StarKeep migration preserves source, copies preferences, profiles, history and locks' backup copies, skips blocked files and staging");
  Text(Target("controllers.json"),"custom");
  var migrated=InventoryOf(home);
  Layout.MigrateLegacyData(old,home);
  Check(InventoryOf(home).SequenceEqual(migrated)&&InventoryOf(old).SequenceEqual(before),"repeat migration changed files");
  foreach(string sentinel in new[]{"Backups","controllers.json"}){
   var existing=Path.Combine(root,"already-"+sentinel);
   if(sentinel=="Backups")Directory.CreateDirectory(Path.Combine(existing,sentinel));
   else Text(Path.Combine(existing,sentinel),"existing");
   var initial=InventoryOf(existing);
   Layout.MigrateLegacyData(old,existing);
   Check(initial.SequenceEqual(InventoryOf(existing)),"ignored first-run guard "+sentinel);
  }
  Console.WriteLine("PASS one-time migration, independent controllers and Backups guards, no overwrite of existing target files");

  Check(Program.Signal==@"Local\StarKeep-Open-v1"&&Program.Instance==@"Local\StarKeep-v1"&&
   Program.LegacyInstance==@"Local\SCSettingsKeeper-v1","instance identity");
  var name=@"Local\StarKeep-test-"+Guid.NewGuid().ToString("N");
  Check(!Program.LegacyRunning(name),"absent legacy mutex");
  using var mutex=new Mutex(false,name);
  Check(!Program.LegacyRunning(name),"unheld legacy mutex");
  using var ready=new ManualResetEventSlim();
  using var finish=new ManualResetEventSlim();
  var owner=new Thread(()=>{
   if(!mutex.WaitOne(2000))return;
   try{ready.Set();finish.Wait();}finally{mutex.ReleaseMutex();}
  });
  owner.Start();
  try{Check(ready.Wait(4000)&&Program.LegacyRunning(name),"did not detect held legacy mutex");}
  finally{finish.Set();owner.Join();}
  Check(!Program.LegacyRunning(name),"legacy exit not detected");
  Console.WriteLine("PASS StarKeep instance names and missing, free, held and released synthetic legacy mutex");
 }
}
