using System.Diagnostics;
using static Safe;

partial class Tests {
 static string[] RealShortcutHashes(){
  string Folder(Environment.SpecialFolder folder)=>Environment.GetFolderPath(folder,Environment.SpecialFolderOption.DoNotVerify);
  var startup=Folder(Environment.SpecialFolder.Startup);
  var files=new List<string>();
  if(Directory.Exists(startup)){
   var options=new EnumerationOptions{RecurseSubdirectories=true,AttributesToSkip=FileAttributes.ReparsePoint,IgnoreInaccessible=false};
   foreach(var file in Directory.EnumerateFiles(startup,"*",options).Order(StringComparer.Ordinal))
    files.Add("Startup/"+Path.GetRelativePath(startup,file)+" "+Digest(file));
  }else files.Add("Startup missing");
  foreach(var folder in new[]{Environment.SpecialFolder.DesktopDirectory,Environment.SpecialFolder.Programs}){
   var file=Path.Combine(Folder(folder),"StarKeep.lnk");
   files.Add(folder+"/StarKeep.lnk "+(File.Exists(file)?Digest(file):"missing"));
  }
  return files.ToArray();
 }

 static void StartupShortcutTests(string tmp,string exe){
  var folders=Directory.CreateDirectory(Path.Combine(tmp,"shortcuts")).FullName;
  var startup=Directory.CreateDirectory(Path.Combine(folders,"Startup")).FullName;
  var current=Path.Combine(startup,"StarKeep.lnk");
  var legacy=Path.Combine(startup,"SC Settings Keeper.lnk");
  var desktop=Path.Combine(folders,"Desktop","StarKeep.lnk");
  var programs=Path.Combine(folders,"Programs","StarKeep.lnk");
  var root=Path.Combine(tmp,"shortcut install");
  var target=Path.Combine(root,"StarKeep.exe");
  var old=Path.Combine(tmp,"Versions","old","StarKeep.exe");
  var unrelated=Path.Combine(tmp,"other","StarKeep.exe");
  Check(Path.IsPathFullyQualified(folders)&&Path.IsPathFullyQualified(root),"shortcut sandbox paths");
  void Execute(bool remove=false,bool noShortcuts=false,bool fail=false){
   var psi=new ProcessStartInfo(exe){UseShellExecute=false,WorkingDirectory=tmp,RedirectStandardError=true};
   psi.Environment["DOTNET_BUNDLE_EXTRACT_BASE_DIR"]=Path.Combine(tmp,"bundles");
   psi.Environment["STARKEEP_SETUP_TEST_SHORTCUTS"]=folders;
   foreach(var arg in new[]{"--quiet","--no-registry","--install-dir",root})psi.ArgumentList.Add(arg);
   if(remove)psi.ArgumentList.Add("--uninstall");
   if(noShortcuts)psi.ArgumentList.Add("--no-shortcuts");
   using var process=Process.Start(psi);
   Check(process.WaitForExit(90000),"shortcut installer timeout");
   var diagnostic=process.StandardError.ReadToEnd();
   Check(process.ExitCode==(fail?1:0),"shortcut installer exit "+process.ExitCode+" "+diagnostic);
  }
  dynamic shell=Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell",true));
  byte[] Seed(string path,string destination){
   dynamic link=shell.CreateShortcut(path);
   link.TargetPath=destination;link.Arguments="--old";link.Description="old shortcut";link.Save();
   return File.ReadAllBytes(path);
  }
  void Verify(string path){
   Check(File.Exists(path),"missing shortcut "+path);
   dynamic link=shell.CreateShortcut(path);
   string icon=link.IconLocation;
   Check(link.TargetPath==target&&link.Arguments==""&&link.WorkingDirectory==root&&
    icon.Replace(", ",",")==target+",0"&&link.Description=="StarKeep","incorrect shortcut "+path);
  }
  var before=RealShortcutHashes();
  Console.WriteLine("Real shortcut SHA-256 before: "+string.Join(" | ",before));
  try{
   Execute();
   Verify(desktop);Verify(programs);
   Check(!Directory.EnumerateFileSystemEntries(startup).Any(),"unexpected Startup opt-in");
   Console.WriteLine("PASS redirected Desktop and Programs with no new Startup shortcut");
   Seed(current,old);
   Execute();Verify(current);
   Console.WriteLine("PASS existing Startup shortcut refreshed with new target, arguments, directory, icon and description");
   File.Delete(current);
   Seed(legacy,old);
   Execute();Verify(current);
   Check(!File.Exists(legacy),"legacy shortcut retained");
   Console.WriteLine("PASS legacy-only Startup migration");
   Seed(legacy,target);
   Execute(remove:true);
   Check(!File.Exists(current)&&!File.Exists(legacy)&&!File.Exists(desktop)&&!File.Exists(programs),"owned shortcuts survived uninstall");
   var initial=Seed(current,old);
   var previous=Seed(legacy,old);
   void Unchanged(){
    Check(File.ReadAllBytes(current).SequenceEqual(initial)&&File.ReadAllBytes(legacy).SequenceEqual(previous),"Startup shortcut bytes changed");
   }
   Text(target,"existing content");
   Execute(fail:true);Unchanged();
   Check(File.ReadAllText(target)=="existing content","conflicting file lost");
   File.Delete(target);
   using(var held=File.OpenRead(current)){
    Execute(fail:true);Unchanged();
    Check(!File.Exists(target)&&!File.Exists(desktop)&&!File.Exists(programs),"locked shortcut rollback incomplete");
   }
   Console.WriteLine("PASS locked Startup shortcut aborts refresh and rolls back the installation");
   // Allow the legacy link to be read, but deny deletion after the new shortcut is saved.
   using(var held=File.OpenRead(legacy)){
    Execute(fail:true);Unchanged();
    File.Delete(current);
    Execute(fail:true);
    Check(!File.Exists(current)&&File.ReadAllBytes(legacy).SequenceEqual(previous),"failed migration retained new shortcut");
   }
   Check(!File.Exists(target)&&!File.Exists(desktop)&&!File.Exists(programs),"late rollback incomplete");
   Console.WriteLine("PASS install conflict and failed legacy removal restore original bytes or remove newly created shortcuts");
   File.WriteAllBytes(current,initial);
   Execute(noShortcuts:true);Unchanged();
   Execute(remove:true,noShortcuts:true);Unchanged();
   Check(!File.Exists(desktop)&&!File.Exists(programs),"--no-shortcuts created standard shortcuts");
   Console.WriteLine("PASS --no-shortcuts preserves both Startup shortcuts on install and uninstall");
   Execute();Verify(current);
   Check(!File.Exists(legacy),"duplicate legacy shortcut retained");
   initial=Seed(current,unrelated);
   previous=Seed(legacy,unrelated);
   Execute(remove:true);Unchanged();
   Console.WriteLine("PASS uninstall removes owned Startup shortcuts and preserves unrelated targets under both names");
  }finally{
   var after=RealShortcutHashes();
   Console.WriteLine("Real shortcut SHA-256 after: "+string.Join(" | ",after));
   Check(before.SequenceEqual(after),"real shortcut hashes changed");
  }
  Console.WriteLine("PASS real Startup contents and Desktop and Programs shortcut SHA-256 unchanged");
 }
}
