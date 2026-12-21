using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Text.Json;
using static Safe;

partial class Tests {
 static void UpdaterTests(string tmp){
  var home=Directory.CreateDirectory(Path.Combine(tmp,"updates sandbox")).FullName;
  var l=new Layout(home,Path.Combine(home,"channels"),Path.Combine(home,"gfx"));
  Check(l.AutoUpdateCheck,"default auto check");
  Text(l.NoAutoUpdate,"off");Check(!l.AutoUpdateCheck,"update opt-out");
  File.Delete(l.NoAutoUpdate);Check(l.AutoUpdateCheck,"reenabled checks");
  Console.WriteLine("PASS persistent update check opt-out");
  using(var production=new Updater(l,()=>{})){
   Check(((Uri)typeof(Updater).GetField("endpoint",BindingFlags.NonPublic|BindingFlags.Instance).GetValue(production)).AbsoluteUri==
    "https://api.github.com/repos/Cero-SC/StarKeep/releases/latest","production StarKeep endpoint");
   foreach(string bad in new[]{"http://github.com/a","https://github.com.example.org/","https://example.org/",
    "https://github.com:8080/a","http://127.0.0.1/","https://user@api.github.com/"})
    Refuse(()=>production.Validate(new Uri(bad)),"Untrusted");
   foreach(string host in new[]{"api.github.com","github.com","objects.githubusercontent.com","release-assets.githubusercontent.com"})
    production.Validate(new Uri("https://"+host+"/"));
  }
  Console.WriteLine("PASS production HTTPS, host, credentials, port and loopback rules");
  // Serve one GET per connection without requiring access to Windows HTTP.sys.
  using var server=new TcpListener(IPAddress.Loopback,0);
  server.Start();
  var url=$"http://{server.LocalEndpoint}/";
  using var stop=new CancellationTokenSource();
  const string file="StarKeep-3.10.0-Setup.exe";
  byte[] bytes=Encoding.UTF8.GetBytes("Inert fixture only");
  string hash=Hash(bytes).ToLowerInvariant();
  string tag="v3.9.1",destination="/file",setupUrl=url+"asset",sums=hash+"  "+file+"\n";
  bool prerelease=false,draft=false,missing=false,badHeaders=false,game=false;
  string pageUrl=url+"release";
  bool omitPage=false;
  int count=0;
  var worker=Task.Run(async ()=>{
   while(!stop.IsCancellationRequested){
    using var connection=await server.AcceptTcpClientAsync(stop.Token);
    using var stream=connection.GetStream();
    using var reader=new StreamReader(stream,Encoding.ASCII);
    string request=await reader.ReadLineAsync(stop.Token);
    var headers=new WebHeaderCollection();
    while(await reader.ReadLineAsync(stop.Token) is {Length:>0} line)headers.Add(line);
    count++;
    if(headers["User-Agent"]!="StarKeep/3.9.1"||headers["Accept"]!="application/vnd.github+json")badHeaders=true;
    byte[] body=[];
    string status="200 OK";
    switch(request.Split(' ')[1]){
     case "/latest":
      var assets=new List<object>{new{name=file,browser_download_url=setupUrl}};
      if(!missing)assets.Add(new{name="SHA256SUMS.txt",browser_download_url=url+"sums"});
      body=omitPage?JsonSerializer.SerializeToUtf8Bytes(new{tag_name=tag,draft,prerelease,assets})
       :JsonSerializer.SerializeToUtf8Bytes(new{tag_name=tag,draft,prerelease,html_url=pageUrl,assets});break;
     case "/sums":body=Encoding.UTF8.GetBytes(sums);break;
     case "/asset":status="302 Found\r\nLocation: "+destination;break;
     case "/file":body=bytes;break;
     default:status="404 Not Found";break;
    }
    await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n"));
    await stream.WriteAsync(body);
   }
  });
  try{
   using var updater=new Updater(l,()=>Check(!game,"game running"),new Uri(url+"latest"),true);
   Updater.Release Query()=>updater.CheckAsync().GetAwaiter().GetResult();
   Check(Query()==null,"same version");
   tag="v3.11.0";draft=true;Check(Query()==null,"draft");
   draft=false;prerelease=true;Check(Query()==null,"prerelease");prerelease=false;
   foreach(string ignored in new[]{"3.5.0","v3.7","v3.10.0-beta","v3.10.0.1","3.07.0"}){
    tag=ignored;Check(Query()==null,"invalid version "+tag);
   }
   tag="3.10.0";missing=true;Check(Query()==null,"missing sums");missing=false;
   setupUrl="https://example.org/file";Refuse(()=>Query(),"Untrusted");
   setupUrl=url+"asset";Check(Query()?.Name==file,"no prefix");
   tag="v3.10.0";var release=Query();
   Check(release?.Name==file,"stable release");
   pageUrl=null;Check(Query()?.Name==file,"null html_url");
   omitPage=true;Check(Query()?.Name==file,"missing html_url");
   Console.WriteLine("PASS valid release with null or missing html_url");
   Console.WriteLine("PASS same, older, malformed, draft, prerelease, missing asset and stable version metadata");
   Updater.Download Download()=>updater.DownloadAsync(release).GetAwaiter().GetResult();
   int before=count;game=true;
   Refuse(()=>Query(),"game running");Refuse(()=>Download(),"game running");
   Check(before==count,"HTTP during game");game=false;
   Console.WriteLine("PASS in-game guard blocks metadata and download before network access");
   string path=Path.Combine(l.Updates,file);
   foreach(string separator in new[]{"  "," *"}){
    sums=hash+separator+file+"\r\n";
    var download=Download();
    Check(download.Path==path&&Digest(path)==Hash(bytes)&&!File.Exists(path+".tmp"),"verified promotion");
    Refuse(()=>updater.Launch(release,download),"Invalid installer source");
   }
   Check(!badHeaders,"wrong HTTP headers");
   Console.WriteLine("PASS HTTP headers, redirect, both checksum formats, verified promotion and loopback execution refusal");
   using(var locked=File.OpenRead(path)){
    Text(path+".tmp","abandoned");Updater.Cleanup(l);
    Check(File.Exists(path)&&!File.Exists(path+".tmp"),"locked update cleanup");
   }
   Updater.Cleanup(l);Check(!File.Exists(path),"stale installer");
   Console.WriteLine("PASS stale file cleanup preserves locked installers");
   void Rejected(string why){
    Refuse(()=>Download(),why);
    Check(!File.Exists(path)&&!File.Exists(path+".tmp"),"failed download retained files");
   }
   destination="https://example.org/file";Rejected("Untrusted");
   destination="/asset";before=count;Rejected("redirects");Check(count-before==7,"redirect limit");
   destination="/missing";
   try{Download();throw new Exception("404 accepted");}catch(System.Net.Http.HttpRequestException ex) when(ex.StatusCode==HttpStatusCode.NotFound){}
   Check(!File.Exists(path+".tmp")&&!File.Exists(path),"404 staging file retained");
   using(var cancelled=new CancellationTokenSource()){
    cancelled.Cancel();
    try{updater.DownloadAsync(release,cancelled.Token).GetAwaiter().GetResult();throw new Exception("cancellation ignored");}
    catch(OperationCanceledException){}
   }
   Check(!File.Exists(path+".tmp")&&!File.Exists(path),"cancelled staging file retained");
   Console.WriteLine("PASS failed HTTP download and cancellation cleanup");
   destination="/file";bytes=Encoding.UTF8.GetBytes("tampered");Rejected("mismatch");
   sums=hash+"  other.exe";Text(path+".tmp","abandoned");Rejected("Missing");
   sums=hash+"  "+file+"\n"+hash+" *"+file;Rejected("ambiguous");
   Console.WriteLine("PASS hostile redirects, five-hop cap, tamper, missing/ambiguous hash and staging cleanup");
  }finally{
   stop.Cancel();
   try{worker.GetAwaiter().GetResult();}catch(OperationCanceledException ex) when(ex.CancellationToken==stop.Token){}
  }
  string output=Directory.CreateDirectory(Path.Combine("renders","v370")).FullName;
  using var toast=new Toast(true,96);
  int actions=0;
  void Click(int x,int y)=>typeof(KeeperNotice).GetMethod("OnMouseClick",BindingFlags.NonPublic|BindingFlags.Instance)
   .Invoke(toast.Card,[new MouseEventArgs(MouseButtons.Left,1,x*toast.Card.Width/560,y*toast.Card.Height/164,0)]);
  foreach(var dpi in new[]{96,120,144,168,96}){
   toast.UpdateAvailable("3.10.0",()=>actions++);toast.ApplyDpiMetrics(dpi);
   toast.RenderToPng(Path.Combine(output,dpi==96?"popup-update.png":$"popup-update-{dpi}.png"));
   Check(toast.Card.ActionLabel=="Update Now","update label");
   VerifyPaint(toast.Card,dpi);Styles(toast.Card,0x08000088);
   int start=actions;Click(530,24);Check(!toast.Visible&&actions==start,"dismiss installed");
   toast.UpdateAvailable("3.10.0",()=>actions++);toast.ApplyDpiMetrics(dpi);Click(455,125);
   Check(!toast.Visible&&actions==start+1,"update action");
  }
  Console.WriteLine("PASS update HUD dismissal, action, no activation and direct paint at 96/120/144/168/96 DPI");
 }
}
