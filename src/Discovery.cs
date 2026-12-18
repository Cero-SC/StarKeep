using Microsoft.Win32;
using System.Text;
using System.Text.RegularExpressions;

internal static class Discovery {
 const string Vendor="Roberts Space Industries", Launcher="RSI Launcher", Exe="RSI Launcher.exe";
 internal static string ProgramFiles=>Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
 internal static string Roaming=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),"rsilauncher");
 static IEnumerable<string> FixedRoots()=>DriveInfo.GetDrives().Where(d=>d.DriveType==DriveType.Fixed&&d.IsReady).Select(d=>d.RootDirectory.FullName);
 static IEnumerable<string> Vendors(IEnumerable<string> drives){
  foreach(var drive in drives){
   yield return Path.Combine(drive,Vendor);
   yield return Path.Combine(drive,"Program Files",Vendor);
  }
 }
 static bool Local(string path)=>!string.IsNullOrWhiteSpace(path)&&Path.IsPathFullyQualified(path)&&
  path.Length>=3&&char.IsAsciiLetter(path[0])&&path[1]==':'&&path.IndexOfAny(Path.GetInvalidPathChars())<0;
 static string Normalize(string value)=>Path.TrimEndingDirectorySeparator(Path.GetFullPath(value.Trim().Trim('"')));
 internal static string Library(string path){
  if(!Local(path))return null;
  var root=Normalize(path);
  if(Path.GetFileName(root).ToUpperInvariant() is "LIVE" or "PTU")root=Path.GetDirectoryName(root);
  foreach(var candidate in new[]{root,Path.Combine(root,"StarCitizen"),Path.Combine(root,Vendor,"StarCitizen")}){
   if(!Directory.Exists(Path.Combine(candidate,"LIVE"))&&!Directory.Exists(Path.Combine(candidate,"PTU")))continue;
   try{Safe.Plain(candidate);return candidate;}catch(IOException){}catch(InvalidDataException){}catch(UnauthorizedAccessException){}
  }
  return null;
 }
 internal static IEnumerable<string> Registered(){
  const string key=@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
  foreach(var hive in new[]{RegistryHive.CurrentUser,RegistryHive.LocalMachine})
  foreach(var view in new[]{RegistryView.Registry64,RegistryView.Registry32}){
   var paths=new List<string>();
   try{
    using var parent=RegistryKey.OpenBaseKey(hive,view);
    using var uninstall=parent.OpenSubKey(key);
    foreach(string name in uninstall?.GetSubKeyNames()??[]){
     using var app=uninstall.OpenSubKey(name);
     if(!(app?.GetValue("DisplayName") is string title&&title.StartsWith(Launcher,StringComparison.OrdinalIgnoreCase)))continue;
     foreach(var field in new[]{"InstallLocation","DisplayIcon","UninstallString"}){
      if(app.GetValue(field) is not string value)continue;
      string p=value.Trim().Trim('"');
      if(field!="InstallLocation"){
       int end=p.IndexOf(".exe",StringComparison.OrdinalIgnoreCase);
       if(end<0)continue;
       p=Path.GetDirectoryName(p[..(end+4)]);
      }
      if(Local(p))paths.Add(Normalize(p));
     }
    }
   }catch(Exception e) when(e is UnauthorizedAccessException or IOException or System.Security.SecurityException or ArgumentException){}
   foreach(var path in paths)yield return path;
  }
 }
 static IEnumerable<string> Hints(string folder){
  foreach(var name in new[]{"settings.json","config.json",@"logs\log.log","log.log"}){
   string text;
   try{
    using var stream=new FileStream(Path.Combine(folder,name),FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
    stream.Position=Math.Max(0,stream.Length-2097152);
    byte[] bytes=new byte[stream.Length-stream.Position];stream.ReadExactly(bytes);
    text=Encoding.UTF8.GetString(bytes).Replace(@"\/","/").Replace(@"\\",@"\").Replace('/', '\\');
   }catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){continue;}
   var paths=Regex.Matches(text,"(?i)(?:(?:library(?:[ _-]?(?:folder|path|directory))?|install(?:ation)?(?:directory|location|folder|path)|game(?:folder|path))['\"\\s:=]+(?<path>[a-z]:\\\\[^\\r\\n\"'<>|]{0,500})|(?<path>[a-z]:\\\\[^\\r\\n\"'<>|]{0,500}?\\\\StarCitizen)\\b)");
   foreach(Match match in paths.Reverse()){
    string candidate=match.Groups["path"].Value;
    int index=candidate.IndexOf(@"\StarCitizen\",StringComparison.OrdinalIgnoreCase);
    yield return index<0?candidate:candidate[..(index+12)];
   }
  }
 }
 internal static string FindLibrary(string home,string roaming,string programFiles,IEnumerable<string> registered,IEnumerable<string> drives){
  string path=Path.Combine(home,"library-folder.txt");
  if(File.Exists(path)){
   var saved=File.ReadAllText(path).Trim().Trim('"');
   // Never redirect a disconnected custom install into a different library.
   if(Local(saved))return Library(saved)??Normalize(saved);
  }
  foreach(var hint in Hints(roaming)){
   try{if(Library(hint) is string root)return root;}catch(ArgumentException){}catch(IOException){}
  }
  foreach(var dir in registered){
   if(Library(dir) is string own)return own;
   if(Library(Path.GetDirectoryName(dir)) is string parent)return parent;
  }
  foreach(var vendor in Vendors(drives))if(Library(vendor) is string found)return found;
  return Path.Combine(programFiles,Vendor,"StarCitizen");
 }
 internal static string AutoLibrary(string home)=>FindLibrary(home,Roaming,ProgramFiles,Registered(),FixedRoots());
 internal static string FindLauncher(string library,string programFiles,IEnumerable<string> registered,IEnumerable<string> drives){
  var parent=Path.GetDirectoryName(library)??library;
  var dirs=new[]{Path.Combine(parent,Launcher)}.Concat(registered.SelectMany(d=>new[]{d,Path.Combine(d,Launcher)}))
   .Append(Path.Combine(programFiles,Vendor,Launcher)).Concat(Vendors(drives).Select(v=>Path.Combine(v,Launcher)));
  foreach(var dir in dirs){
   var path=Path.Combine(dir,Exe);
   if(File.Exists(path)){Safe.Plain(path);return path;}
  }
  return null;
 }
 internal static string LauncherPath(Layout layout)=>FindLauncher(layout.Base,ProgramFiles,Registered(),FixedRoots());
 internal static string CloudFolder(Layout layout,string path){
  Safe.Check(!string.IsNullOrWhiteSpace(path),"Select a cloud folder.");
  var resolved=Normalize(path);
  Safe.Plain(resolved);
  foreach(var dir in new[]{layout.Home,layout.Backups}){
   var relative=Path.GetRelativePath(Normalize(dir),resolved);
   Safe.Check(Path.IsPathRooted(relative)||relative==".."||relative.StartsWith(@"..\",StringComparison.Ordinal),
    "Choose a sync folder outside SC Settings Keeper.");
  }
  return resolved;
 }
}

