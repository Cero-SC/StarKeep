using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using Microsoft.Win32;

static class Setup {
 const string Title="StarKeep";
 const string LegacyLink="SC Settings Keeper.lnk";
 const string App="StarKeep.exe";
 const string Uninstaller="Uninstall.exe";
 const string Key=@"Software\Microsoft\Windows\CurrentVersion\Uninstall\StarKeep";
 static readonly string Version=typeof(Setup).Assembly.GetName().Version.ToString(3);
 static readonly string[] Files=[App,"Interface/Keeper.ico","Interface/orbit.jpg","Interface/logo.png"];
 static string Versions=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),Title,"Versions");
 static string DefaultRoot=>Path.Combine(Versions,Version);
 static Stream Resource(string id)=>typeof(Setup).Assembly.GetManifestResourceStream(id)??throw new InvalidDataException("Missing "+id);
 static void Require(bool condition,string message){if(!condition)throw new IOException(message);}
 static void Plain(string path){
  for(string p=path;p!=null;p=Path.GetDirectoryName(p)){
   try{Require((File.GetAttributes(p)&FileAttributes.ReparsePoint)==0,"Cannot install through a link.");}
   catch(FileNotFoundException){}catch(DirectoryNotFoundException){}
  }
 }
 static bool Same(string a,string b)=>string.Equals(a,b,StringComparison.OrdinalIgnoreCase);
 static byte[] Hash(string path){using var file=File.OpenRead(path);return SHA256.HashData(file);}
 static bool Matches(string file,ZipArchiveEntry entry){
  if(!File.Exists(file)||new FileInfo(file).Length!=entry.Length)return false;
  using var stream=entry.Open();
  return SHA256.HashData(stream).SequenceEqual(Hash(file));
 }
 static bool StartupTarget(string path,string root){
  if(string.IsNullOrWhiteSpace(path)||!Path.IsPathFullyQualified(path))return false;
  var full=Path.GetFullPath(path);
  return Same(full,root)||Same(full,Path.Combine(root,App))||Same(full,Path.Combine(root,"SCSettingsKeeper.exe"))||
   full.StartsWith(Versions+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase);
 }
 static void Shortcut(string root,string path,bool remove,Stack<Action> undo=null,bool startup=false){
  var target=Path.Combine(root,App);
  if(remove&&!File.Exists(path))return;
  if(!remove||startup)Plain(path);
  dynamic shell=Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell",true));
  dynamic link=shell.CreateShortcut(path);
  if(remove){
   string current=link.TargetPath;
   if(startup?StartupTarget(current,root):Same(current,target))File.Delete(path);
   return;
  }
  var previous=File.Exists(path)?File.ReadAllBytes(path):null;
  undo.Push(()=>{
   Plain(path);
   if(!File.Exists(path))return;
   dynamic current=shell.CreateShortcut(path);
   if(!Same(current.TargetPath,target))return;
   if(previous==null)File.Delete(path);else File.WriteAllBytes(path,previous);
  });
  link.TargetPath=target;link.Arguments="";link.WorkingDirectory=root;
  link.IconLocation=target+",0";link.Description=Title;link.Save();
  if(startup)Require(File.Exists(path)&&Same(shell.CreateShortcut(path).TargetPath,target),"Startup shortcut verification failed.");
 }
 static Action RefreshStartup(string root,string folder,Stack<Action> undo){
  var path=Path.Combine(folder,Title+".lnk");
  var legacy=Path.Combine(folder,LegacyLink);
  if(!File.Exists(path)&&!File.Exists(legacy))return null;
  Plain(legacy);
  Shortcut(root,path,false,undo,startup:true);
  if(!File.Exists(legacy))return null;
  var previous=File.ReadAllBytes(legacy);
  return ()=>{
   Plain(legacy);
   if(!File.Exists(legacy)||!File.ReadAllBytes(legacy).SequenceEqual(previous))return;
   undo.Push(()=>{
    Plain(legacy);
    if(!File.Exists(legacy))File.WriteAllBytes(legacy,previous);
   });
   File.Delete(legacy);
  };
 }
 static void Register(string root,bool remove,Stack<Action> undo=null){
  var path=Path.Combine(root,Uninstaller);
  if(remove){
   string installed;
   using(var existing=Registry.CurrentUser.OpenSubKey(Key))installed=existing?.GetValue("InstallLocation") as string;
   if(Same(installed,root))Registry.CurrentUser.DeleteSubKey(Key,false);
   if(File.Exists(path)&&Hash(path).SequenceEqual(Hash(Environment.ProcessPath))){
    // A running image cannot be deleted in place. Retire it outside the version directory.
    if(Same(path,Environment.ProcessPath)){
     var retired=Path.Combine(Path.GetTempPath(),"StarKeep-"+Guid.NewGuid().ToString("N")+".tmp");
     File.Move(path,retired);
     try{File.Delete(retired);}catch(IOException){}catch(UnauthorizedAccessException){}
    }else File.Delete(path);
   }
   return;
  }
  using var prior=Registry.CurrentUser.OpenSubKey(Key);
  using var k=Registry.CurrentUser.CreateSubKey(Key);
  if(prior==null)undo.Push(()=>{
   using var current=Registry.CurrentUser.OpenSubKey(Key);
   if(current is {ValueCount:0,SubKeyCount:0})Registry.CurrentUser.DeleteSubKey(Key,false);
  });
  void Set(string name,object value){
   var old=k.GetValue(name,null,RegistryValueOptions.DoNotExpandEnvironmentNames);
   var kind=old==null?RegistryValueKind.Unknown:k.GetValueKind(name);
   k.SetValue(name,value);
   undo.Push(()=>{
    using var current=Registry.CurrentUser.OpenSubKey(Key,true);
    if(current==null||!Equals(current.GetValue(name,null,RegistryValueOptions.DoNotExpandEnvironmentNames),value))return;
    if(old==null)current.DeleteValue(name,false);else current.SetValue(name,old,kind);
   });
  }
  Set("DisplayName",Title);Set("DisplayVersion",Version);
  Set("InstallLocation",root);Set("DisplayIcon",Path.Combine(root,App));
  Set("UninstallString",$"\"{path}\" --uninstall --install-dir \"{root}\"");
  Set("QuietUninstallString",k.GetValue("UninstallString")+" --quiet");
  Set("NoModify",1);Set("NoRepair",1);
 }
 static void Apply(string root,bool remove,bool registry,bool desktop,bool menu,bool startup,string testFolders){
  Require(!Same(root,Path.GetPathRoot(root)),"Select an application directory.");
  foreach(var segment in root.Split('\\','/'))
   Require(!Same(segment,"Startup")&&!Same(segment,"StarCitizen"),"Select a separate application folder.");
  Plain(root);
  using var archive=new ZipArchive(Resource("Keeper.zip"),ZipArchiveMode.Read);
  Require(archive.Entries.Select(e=>e.FullName).Order().SequenceEqual(Files.Order()),"Unexpected application payload.");
  string Target(string name)=>Path.Combine(root,name.Replace('/','\\'));
  string Folder(Environment.SpecialFolder folder){
   if(testFolders==null){
    var path=Environment.GetFolderPath(folder,Environment.SpecialFolderOption.DoNotVerify);
    Require(Path.IsPathFullyQualified(path),"Shortcut folder unavailable.");
    return path;
   }
   var dir=Path.Combine(testFolders,folder==Environment.SpecialFolder.DesktopDirectory?"Desktop":folder.ToString());
   Plain(dir);
   if(!remove&&folder!=Environment.SpecialFolder.Startup)Directory.CreateDirectory(dir);
   return dir;
  }
  void StandardShortcuts(Stack<Action> undo=null){
   if(desktop)Shortcut(root,Path.Combine(Folder(Environment.SpecialFolder.DesktopDirectory),Title+".lnk"),remove,undo);
   if(menu)Shortcut(root,Path.Combine(Folder(Environment.SpecialFolder.Programs),Title+".lnk"),remove,undo);
  }
  foreach(var name in Files.Append(Uninstaller))Plain(Target(name));
  if(remove){
   if(startup){
    var folder=Folder(Environment.SpecialFolder.Startup);
    Shortcut(root,Path.Combine(folder,Title+".lnk"),true,startup:true);
    Shortcut(root,Path.Combine(folder,LegacyLink),true,startup:true);
   }
   if(!Directory.Exists(root))return;
   foreach(var entry in archive.Entries)
    if(Matches(Target(entry.FullName),entry))File.Delete(Target(entry.FullName));
  }else{
   var created=new List<string>();
   var undo=new Stack<Action>();
   var folders=new List<string>();
   for(string dir=Target("Interface");dir!=null&&!Directory.Exists(dir);dir=Path.GetDirectoryName(dir))folders.Add(dir);
   void Rollback(){
    foreach(var revert in undo)try{revert();}catch{ /* Continue independent cleanup. */ }
    foreach(var file in created){
     try{if(File.Exists(file))File.Delete(file);}
     catch{ /* Preserve the original install error and continue cleanup. */ }
    }
    foreach(var dir in folders)try{Plain(dir);Directory.Delete(dir,false);}catch{ /* Missing or nonempty. */ }
   }
   Action retireLegacy=null;
   try{
    Directory.CreateDirectory(Target("Interface"));
    foreach(var entry in archive.Entries){
     var file=Target(entry.FullName);
     if(!File.Exists(file)){
      using var source=entry.Open();
      using var dest=new FileStream(file,FileMode.CreateNew,FileAccess.Write,FileShare.None);
      created.Add(file);source.CopyTo(dest);dest.Flush(true);
     }
     Require(Matches(file,entry),"Existing or damaged file at "+file+". Choose an empty directory.");
    }
    if(registry){
     var path=Target(Uninstaller);
     if(!File.Exists(path)){File.Copy(Environment.ProcessPath,path);created.Add(path);}
     Require(Hash(path).SequenceEqual(Hash(Environment.ProcessPath)),"Uninstaller verification failed.");
    }
    if(registry)Register(root,false,undo);
    StandardShortcuts(undo);
    if(startup)retireLegacy=RefreshStartup(root,Folder(Environment.SpecialFolder.Startup),undo);
   }catch{Rollback();throw;}
   // Retire the old entry only once every install step has succeeded.
   try{retireLegacy?.Invoke();}catch{Rollback();throw;}
   return;
  }
  if(registry)Register(root,remove);
  StandardShortcuts();
  if(remove)foreach(var folder in new[]{Target("Interface"),root})
   if(Directory.Exists(folder)&&!Directory.EnumerateFileSystemEntries(folder).Any())Directory.Delete(folder);
 }
 static void WaitForOld(int pid){
  if(pid==0||pid==Environment.ProcessId)return;
  Process old;
  try{old=Process.GetProcessById(pid);}catch(ArgumentException){return;}
  using(old){
   var timer=Stopwatch.StartNew();
   while(!old.HasExited){
    int remaining=20000-(int)timer.ElapsedMilliseconds;
    Require(remaining>0,$"StarKeep process {pid} did not exit within 20 seconds. Close it and retry Setup.");
    if(old.WaitForExit(Math.Min(250,remaining)))return;
   }
  }
 }
 [STAThread] static int Main(string[] args){
  bool quiet=args.Contains("--quiet");
  try{
   int waitPid=0;
   string root=DefaultRoot;
   bool desktop=true,menu=true,launch=false,remove=false,registry=true;
   bool startup=true,customRoot=false;
   for(int i=0;i<args.Length;i++)switch(args[i]){
    case "--quiet":break;
    case "--launch":launch=true;break;
    case "--wait-pid":
     if(i+1>=args.Length||!int.TryParse(args[++i],System.Globalization.NumberStyles.None,
       System.Globalization.CultureInfo.InvariantCulture,out waitPid)||waitPid<=0)
      throw new ArgumentException("Expected a positive PID for --wait-pid");
     break;
    case "--no-shortcuts":desktop=menu=startup=false;break;
    case "--no-registry":registry=false;break;
    case "--install-dir":
     if(i+1>=args.Length||string.IsNullOrWhiteSpace(args[i+1])||args[i+1].StartsWith("--",StringComparison.Ordinal))
      throw new ArgumentException("Missing directory for --install-dir");
     root=Path.TrimEndingDirectorySeparator(Path.GetFullPath(args[++i]));customRoot=true;break;
    case "--uninstall":remove=true;break;
    default:throw new ArgumentException("Unknown option "+args[i]);
   }
   if(!quiet){
    ApplicationConfiguration.Initialize();
    using var iconStream=Resource("Keeper.ico");
    using var icon=new Icon(iconStream,48,48);
    using var form=new Form{Text=Title+" Setup v"+Version,Icon=icon,ClientSize=new Size(550,370),StartPosition=FormStartPosition.CenterScreen,
     BackColor=Color.FromArgb(8,21,36),ForeColor=Color.AliceBlue,FormBorderStyle=FormBorderStyle.FixedDialog,
     MaximizeBox=false,MinimizeBox=false,AutoScaleDimensions=new SizeF(96,96),AutoScaleMode=AutoScaleMode.Dpi};
    var cyan=Color.FromArgb(107,209,255);
    using var brand=icon.ToBitmap();
    form.Controls.Add(new PictureBox{Image=brand,SizeMode=PictureBoxSizeMode.Zoom,Bounds=new(26,25,48,48)});
    form.Controls.Add(new Label{Text=Title+"  v"+Version,Font=new Font("Segoe UI Semibold",18),ForeColor=cyan,Bounds=new(86,30,450,42)});
    form.Controls.Add(new Label{Text=(remove?"Remove this version and keep profiles and backups?":"Install for your Windows account")+"\n"+root,
     Bounds=new(30,95,490,70),AutoEllipsis=true,UseMnemonic=false});
    CheckBox Option(string text,int y,bool value,bool visible){
     var box=new CheckBox{Text=text,Checked=value,Visible=visible&&!remove,Bounds=new(30,y,475,30)};
     form.Controls.Add(box);return box;
    }
    var desk=Option("Create a Desktop shortcut",165,desktop,desktop);
    var start=Option("Create a Start Menu shortcut",201,menu,menu);
    var run=Option("Launch StarKeep after installation",237,launch,true);
    Button Action(string text,int x,DialogResult result){
     bool primary=result==DialogResult.OK;
     var b=new Button{Text=text,Bounds=new(x,298,134,42),DialogResult=result,FlatStyle=FlatStyle.Flat,
      ForeColor=primary?form.BackColor:form.ForeColor,BackColor=primary?cyan:Color.FromArgb(22,46,70)};
     form.Controls.Add(b);return b;
    }
    form.CancelButton=Action("Cancel",242,DialogResult.Cancel);
    form.AcceptButton=Action(remove?"Uninstall":"Install",388,DialogResult.OK);
    if(form.ShowDialog()!=DialogResult.OK)return 0;
    desktop=desk.Checked;menu=start.Checked;launch=run.Checked&&!remove;
   }
   if(!remove)WaitForOld(waitPid);
   // Test redirection requires both an explicit install directory and disabled registration.
   string testFolders=null;
   if(customRoot&&!registry&&startup){
    var dir=Environment.GetEnvironmentVariable("STARKEEP_SETUP_TEST_SHORTCUTS");
    if(!string.IsNullOrWhiteSpace(dir)&&Path.IsPathFullyQualified(dir))testFolders=Path.GetFullPath(dir);
   }
   Apply(root,remove,registry,desktop,menu,startup,testFolders);
   if(launch&&!remove){
    Process Start()=>Process.Start(new ProcessStartInfo(Path.Combine(root,App)){WorkingDirectory=root,UseShellExecute=false})
     ??throw new IOException("Could not start StarKeep.");
    using var started=Start();
    if(started.WaitForExit(3000)){
     WaitForOld(waitPid);
     Start().Dispose();
    }
   }
   else if(!quiet)MessageBox.Show(remove?"Uninstall finished. Profiles and backups were kept.":"Installation complete.",Title);
   return 0;
  }catch(Exception e){
   if(!quiet)MessageBox.Show(e.Message,Title,MessageBoxButtons.OK,MessageBoxIcon.Error);
   else Console.Error.WriteLine(e.Message);
   return 1;
  }
 }
}
