using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using Microsoft.Win32;

static class Setup {
 const string Title="SC Settings Keeper";
 const string App="SCSettingsKeeper.exe";
 const string Uninstaller="Uninstall.exe";
 const string Key=@"Software\Microsoft\Windows\CurrentVersion\Uninstall\SCSettingsKeeper";
 static readonly string Version=typeof(Setup).Assembly.GetName().Version.ToString(3);
 static readonly string[] Files=[App,"Interface/Keeper.ico","Interface/orbit.jpg","Interface/logo.png"];
 static string DefaultRoot=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),Title,"Versions",Version);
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
 static void Shortcut(string root,Environment.SpecialFolder folder,bool remove){
  var path=Path.Combine(Environment.GetFolderPath(folder),Title+".lnk");
  var target=Path.Combine(root,App);
  if(remove&&!File.Exists(path))return;
  dynamic shell=Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell",true));
  dynamic link=shell.CreateShortcut(path);
  if(remove){
   if(Same(link.TargetPath,target))File.Delete(path);
   return;
  }
  link.TargetPath=target;link.Arguments="";link.WorkingDirectory=root;
  link.IconLocation=target+",0";link.Description=Title;link.Save();
 }
 static void Register(string root,bool remove){
  var path=Path.Combine(root,Uninstaller);
  if(remove){
   string installed;
   using(var existing=Registry.CurrentUser.OpenSubKey(Key))installed=existing?.GetValue("InstallLocation") as string;
   if(Same(installed,root))Registry.CurrentUser.DeleteSubKey(Key,false);
   if(File.Exists(path)&&Hash(path).SequenceEqual(Hash(Environment.ProcessPath))){
    // A running image cannot be deleted in place. Retire it outside the version directory.
    if(Same(path,Environment.ProcessPath)){
     var retired=Path.Combine(Path.GetTempPath(),"Keeper-"+Guid.NewGuid().ToString("N")+".tmp");
     File.Move(path,retired);
     try{File.Delete(retired);}catch(IOException){}catch(UnauthorizedAccessException){}
    }else File.Delete(path);
   }
   return;
  }
  using var k=Registry.CurrentUser.CreateSubKey(Key);
  k.SetValue("DisplayName",Title);k.SetValue("DisplayVersion",Version);
  k.SetValue("InstallLocation",root);k.SetValue("DisplayIcon",Path.Combine(root,App));
  k.SetValue("UninstallString",$"\"{path}\" --uninstall --install-dir \"{root}\"");
  k.SetValue("QuietUninstallString",k.GetValue("UninstallString")+" --quiet");
  k.SetValue("NoModify",1);k.SetValue("NoRepair",1);
 }
 static void Apply(string root,bool remove,bool registry,bool desktop,bool menu){
  Require(!Same(root,Path.GetPathRoot(root)),"Select an application directory.");
  foreach(var segment in root.Split('\\','/'))
   Require(!Same(segment,"Startup")&&!Same(segment,"StarCitizen"),"Select a separate application folder.");
  Plain(root);
  using var archive=new ZipArchive(Resource("Keeper.zip"),ZipArchiveMode.Read);
  Require(archive.Entries.Select(e=>e.FullName).Order().SequenceEqual(Files.Order()),"Unexpected application payload.");
  string Target(string name)=>Path.Combine(root,name.Replace('/','\\'));
  foreach(var name in Files.Append(Uninstaller))Plain(Target(name));
  if(remove){
   if(!Directory.Exists(root))return;
   foreach(var entry in archive.Entries)
    if(Matches(Target(entry.FullName),entry))File.Delete(Target(entry.FullName));
  }else{
   var created=new List<string>();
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
   }catch{
    foreach(var file in created){
     try{if(File.Exists(file))File.Delete(file);}
     catch{ /* Preserve the original install error and continue cleanup. */ }
    }
    throw;
   }
  }
  if(registry)Register(root,remove);
  if(desktop)Shortcut(root,Environment.SpecialFolder.DesktopDirectory,remove);
  if(menu)Shortcut(root,Environment.SpecialFolder.Programs,remove);
  if(remove)foreach(var folder in new[]{Target("Interface"),root})
   if(Directory.Exists(folder)&&!Directory.EnumerateFileSystemEntries(folder).Any())Directory.Delete(folder);
 }
 [STAThread] static int Main(string[] args){
  bool quiet=args.Contains("--quiet");
  try{
   int waitPid=0;
   string root=DefaultRoot;
   bool desktop=true,menu=true,launch=false,remove=false,registry=true;
   for(int i=0;i<args.Length;i++)switch(args[i]){
    case "--quiet":break;
    case "--launch":launch=true;break;
    case "--wait-pid":
     if(i+1>=args.Length||!int.TryParse(args[++i],System.Globalization.NumberStyles.None,
       System.Globalization.CultureInfo.InvariantCulture,out waitPid)||waitPid<=0)
      throw new ArgumentException("Expected a positive PID for --wait-pid");
     break;
    case "--no-shortcuts":desktop=menu=false;break;
    case "--no-registry":registry=false;break;
    case "--install-dir":
     if(i+1>=args.Length||string.IsNullOrWhiteSpace(args[i+1])||args[i+1].StartsWith("--",StringComparison.Ordinal))
      throw new ArgumentException("Missing directory for --install-dir");
     root=Path.TrimEndingDirectorySeparator(Path.GetFullPath(args[++i]));break;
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
    var run=Option("Launch Keeper after installation",237,launch,true);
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
   Apply(root,remove,registry,desktop,menu);
   if(launch&&!remove){
    if(waitPid>0&&waitPid!=Environment.ProcessId){
     try{using var old=Process.GetProcessById(waitPid);old.WaitForExit(10000);}
     catch(ArgumentException){}catch(InvalidOperationException){}
    }
    Process.Start(new ProcessStartInfo(Path.Combine(root,App)){WorkingDirectory=root,UseShellExecute=false})?.Dispose();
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
