using System.Diagnostics;
using System.Text.Json;
using static Safe;

partial class Tests {
 static void ShaderCleanerTests(string tmp){
  string root=Path.Combine(tmp,"shaders-test");
  var l=new Layout(Path.Combine(root,"keeper"),Path.Combine(root,"install"),Path.Combine(root,"graphics"));
  string G(string name)=>Path.Combine(l.Graphics,name);
  string first=G("starcitizen_(sc-alpha-4.10.0)_cc9wt_0"),second=G("STARCITIZEN_5");
  string cache=Path.Combine(first,"shaders"),file=Path.Combine(cache,"Temp","one.bin");
  string vulkan=Path.Combine(second,"VulkanShaderCache"),pipeline=Path.Combine(vulkan,"PipelineCache.sca");
  string manifest(string channel)=>Path.Combine(l.Root(channel),"build_manifest.id");
  void Build(string channel,int id)=>Text(manifest(channel),JsonSerializer.Serialize(new{Data=new{Branch=channel,BuildId=id.ToString(),Version="5.0.0"}}));
  Dictionary<string,string> Recorded()=>JsonSerializer.Deserialize<Dictionary<string,string>>(Read(l.ShaderBuilds));
  string[] preserved=[
   G(@"crashes\shaders\dump"),G(@"other\shaders\unrelated"),G(@"starcitizen\shaders\wrong-prefix"),
   Path.Combine(first,"sibling"),Path.Combine(first,"shaders-old","untouched"),Path.Combine(second,"vulkanshadercache2","keep"),
   Path.Combine(first,"GraphicsSettings","GraphicsSettings.json"),Path.Combine(second,"GraphicsSettings","GraphicsSettings.json")
  ];
  foreach(string path in preserved)Text(path,"preserve "+path);
  void Intact()=>Check(preserved.All(p=>File.ReadAllText(p)=="preserve "+p),"shader operation changed an unrelated file");
  Check(Shaders.Measure(l)==new ShaderCacheStats(0,0,0)&&Shaders.Measure(l).FormattedSize=="Clean (0 B)","no cache");
  Check(Shaders.FormatBytes(1)=="1 B"&&Shaders.FormatBytes(1536)=="1.5 KB"&&
   Shaders.FormatBytes(1310720)=="1.25 MB"&&Shaders.FormatBytes(3L<<30)=="3.00 GB","shader units");
  Text(file,"abcd");Text(pipeline,"xy");Text(Path.Combine(cache,"Vulkan","nested","a"),"a");
  Text(Path.Combine(first,"vulkanshadercache","b"),"b");Text(Path.Combine(second,"SHADERS","PSOCacheBuild.info"),"c");
  var before=Shaders.Measure(l);
  Check(before==new ShaderCacheStats(9,5,4)&&before.FormattedSize=="9 B","shader size and cache root count");
  Check(Shaders.Clear(l,true)==new ShaderClearResult(true,0,0,0,"Close Star Citizen before clearing shaders.")&&
   Shaders.Measure(l)==before,"in-game shader clear");
  Check(Shaders.Clear(l,false)==new ShaderClearResult(false,9,5,0,null)&&Shaders.Measure(l).FolderCount==0&&
   Directory.Exists(first)&&Directory.Exists(second),"clear both caches across builds");
  Intact();
  Console.WriteLine("PASS shader sizes, idle guard, exact cache names, multi-build cleanup and preserved siblings");

  // Junctions need no symbolic-link privilege. Both ends live in the disposable fixture.
  string outside=Path.Combine(root,"outside");
  string sentinel=Path.Combine(outside,"starcitizen_external","shaders","sentinel");
  Text(sentinel,"untouched");Text(Path.Combine(outside,"shaders","keep"),"keep");
  Directory.CreateDirectory(cache);
  void Junction(string link){
   var command=new ProcessStartInfo("cmd.exe"){WorkingDirectory=root,UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true};
   foreach(string arg in new[]{"/d","/c","mklink","/J",Path.GetRelativePath(root,link),outside})command.ArgumentList.Add(arg);
   using var process=Process.Start(command);
   Check(process.WaitForExit(10000)&&process.ExitCode==0&&File.GetAttributes(link).HasFlag(FileAttributes.ReparsePoint),"create fixture junction "+link);
  }
  string linkedRoot=Path.Combine(root,"linked-root");
  string[] links=[linkedRoot,G("starcitizen_link"),Path.Combine(second,"shaders"),Path.Combine(cache,"nested"),l.Root("PTU")];
  Directory.CreateDirectory(l.Base);Text(Path.Combine(outside,"build_manifest.id"),"linked");
  foreach(string link in links)Junction(link);
  try{
   var linked=l with{Graphics=linkedRoot};
   Check(Shaders.ReadBuildFingerprint(l,"PTU")==null,"linked channel manifest");
   Check(Shaders.Measure(linked).FileCount==0&&Shaders.Clear(linked,false).DeletedFiles==0,"linked graphics root");
   Text(file,"allowed");
   Check(Shaders.Measure(l)==new ShaderCacheStats(7,1,1)&&Shaders.Clear(l,false)==new ShaderClearResult(false,7,1,0,null),
    "linked build, cache or child followed");
   Check(links.All(Directory.Exists)&&File.ReadAllText(sentinel)=="untouched"&&File.ReadAllText(Path.Combine(outside,"shaders","keep"))=="keep","junction target changed");
  }finally{foreach(string link in links)Directory.Delete(link,false);}
  Console.WriteLine("PASS shader junctions skipped at graphics, build, cache, child and channel levels");

  Text(file,"locked");Text(pipeline,"unlocked");
  using(var lease=File.Open(file,FileMode.Open,FileAccess.Read,FileShare.None)){
   Check(Shaders.Clear(l,false)==new ShaderClearResult(false,8,1,1,null)&&File.Exists(file)&&!File.Exists(pipeline),"single locked shader counted once");
  }
  Text(pipeline,"second");
  int calls=0;
  Check(Shaders.Clear(l,false,()=>++calls>1) is {Blocked:true,DeletedFiles:1}&&Shaders.Measure(l).FileCount==1,"launch during clear");
  Shaders.Clear(l,false);
  Console.WriteLine("PASS partial shader cleanup with one locked file and stop on mid-clear launch");

  Text(file,"initial");Build("LIVE",1);
  Check(l.AutoClearShaders&&Shaders.ReadBuildFingerprint(l,"PTU")==null,"default shader preference and missing channel");
  Text(l.NoAutoClearShaders,"off");
  Check(!Shaders.CheckAutoClear(l,false).BaselineRecorded&&!File.Exists(l.ShaderBuilds),"disabled baseline");
  File.Delete(l.NoAutoClearShaders);
  Check(!Shaders.CheckAutoClear(l,true).BaselineRecorded&&!File.Exists(l.ShaderBuilds),"in-game baseline");
  AutoShaderResult Auto()=>Shaders.CheckAutoClear(l,false);
  Check(Auto() is {BaselineRecorded:true,Cleared:false,Error:null}&&Recorded()["LIVE"]==Digest(manifest("LIVE"))&&File.Exists(file),"first baseline");
  Build("PTU",2);
  Check(Auto() is {BaselineRecorded:true,Cleared:false}&&Recorded().Count==2&&File.Exists(file),"newly installed PTU");
  string baseline=Digest(l.ShaderBuilds);
  File.WriteAllBytes(manifest("PTU"),[]);
  Check(!Auto().Cleared&&Digest(l.ShaderBuilds)==baseline&&File.Exists(file),"empty manifest mistaken for an update");
  Build("PTU",2);
  using(var writing=File.Open(manifest("LIVE"),FileMode.Open,FileAccess.Write,FileShare.None))
   Check(!Auto().Cleared&&Digest(l.ShaderBuilds)==baseline&&File.Exists(file),"locked manifest lost its baseline");
  foreach(string bad in new[]{"bad json","{\"LIVE\":\"bad hash\"}"}){
   Text(l.ShaderBuilds,bad);
   Check(Auto() is {BaselineRecorded:true,Cleared:false}&&File.Exists(file),"corrupt baseline caused a wipe");
  }
  Console.WriteLine("PASS first build, newly installed channel and corrupt shader state baseline without wiping");
  foreach(string channel in new[]{"LIVE","PTU"}){
   Text(file,"cache");Build(channel,3);
   string old=Digest(l.ShaderBuilds);
   Text(l.NoAutoClearShaders,"off");
   Check(!Auto().Cleared&&Digest(l.ShaderBuilds)==old&&File.Exists(file),"disabled build change");
   File.Delete(l.NoAutoClearShaders);
   Check(!Shaders.CheckAutoClear(l,true).Cleared&&Digest(l.ShaderBuilds)==old&&File.Exists(file),"in-game build change");
   var result=Auto();
   Check(result is {Cleared:true,FreedBytes:5,LockedFiles:0,Error:null}&&result.ChangedChannels.SequenceEqual([channel])&&
    Recorded()[channel]==Digest(manifest(channel))&&!File.Exists(file),"changed build "+channel);
   Text(file,"rebuilt");
   Check(Auto() is {Cleared:false,BaselineRecorded:false,ChangedChannels.Length:0}&&File.Exists(file),"unchanged build cleared twice");
   Intact();
  }
  Build("LIVE",4);Build("PTU",4);
  using(var lease=File.Open(file,FileMode.Open,FileAccess.Read,FileShare.None)){
   Check(Auto() is {Cleared:false,LockedFiles:1}&&Recorded()["LIVE"]!=Digest(manifest("LIVE")),"completely locked build must retry");
   Text(pipeline,"other");
   var partial=Auto();
   Check(partial is {Cleared:true,LockedFiles:1,FreedBytes:5}&&partial.ChangedChannels.SequenceEqual(["LIVE","PTU"]),"partial multi-channel build clear");
  }
  Check(!Auto().Cleared&&File.Exists(file),"partial success should advance both builds");
  Intact();
  Console.WriteLine("PASS LIVE and PTU shader changes, opt-out, in-game skip, idempotence, retry and partial success");
 }
}
