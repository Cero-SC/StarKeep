using System.Diagnostics;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using static Safe;

internal sealed class Updater:IDisposable {
 const string Latest="https://api.github.com/repos/Cero-SC/SC-Settings-Keeper/releases/latest";
 internal sealed record Release(Version Version,Uri Setup,Uri Sums){
  internal string Name=>$"SCSettingsKeeper-{Version}-Setup.exe";
 }
 internal sealed record Download(string Path,string Digest);
 readonly Layout layout;
 readonly Uri endpoint;
 readonly Action idle;
 readonly bool loopback;
 readonly HttpClient client;
 int busy;
 internal Updater(Layout layout,Action idle,Uri endpoint=null,bool loopback=false){
  this.layout=layout;this.idle=idle;this.loopback=loopback;
  this.endpoint=endpoint??new Uri(Latest);
  Validate(this.endpoint);
  client=new HttpClient(new HttpClientHandler{AllowAutoRedirect=false,UseCookies=false,UseProxy=!loopback}){
   Timeout=Timeout.InfiniteTimeSpan
  };
  client.DefaultRequestHeaders.UserAgent.ParseAdd("SC-Settings-Keeper/"+KeeperDashboard.Release);
  client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
 }
 internal void Validate(Uri url){
  Check(url is {IsAbsoluteUri:true}&&url.UserInfo==""&&url.Fragment==""&&
   (loopback?url.Scheme=="http"&&url.Host is ("127.0.0.1" or "localhost")&&url.Port==endpoint.Port:
    url.Scheme=="https"&&url.IsDefaultPort&&url.IdnHost is ("api.github.com" or "github.com" or
     "objects.githubusercontent.com" or "release-assets.githubusercontent.com")),"Untrusted update URL");
 }
 static bool ValidVersion(string value)=>value!=null&&value.Length<=32&&
  Regex.IsMatch(value,@"^v?(?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*)\z");
 internal static void Cleanup(Layout layout){
  try{
   Plain(layout.Updates);
   if(!Directory.Exists(layout.Updates))return;
   foreach(string file in Directory.EnumerateFiles(layout.Updates)){
    try{Plain(file);File.Delete(file);}
    catch(Exception e) when(e is IOException or UnauthorizedAccessException or InvalidDataException){}
   }
  }catch(Exception e){layout.Log("Update cleanup skipped: "+e.Message);}
 }
 async Task Fetch(Uri url,Stream destination,long limit,CancellationToken ct){
  for(int redirects=0;;redirects++){
   Validate(url);
   using var response=await client.GetAsync(url,HttpCompletionOption.ResponseHeadersRead,ct).ConfigureAwait(false);
   int status=(int)response.StatusCode;
   if(status is >=300 and <400){
    var location=response.Headers.Location;
    Check(redirects<5&&location!=null,"Invalid or excessive update redirects");
    url=new Uri(url,location);
    continue;
   }
   response.EnsureSuccessStatusCode();
   Check(status==200&&response.Content.Headers.ContentLength is not 0&&
    !(response.Content.Headers.ContentLength>limit),"Invalid update response size");
   using var source=await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
   byte[] block=new byte[81920];long size=0;
   int n;
   while((n=await source.ReadAsync(block,ct).ConfigureAwait(false))>0){
    Check((size+=n)<=limit,"Update download too large");
    await destination.WriteAsync(block.AsMemory(0,n),ct).ConfigureAwait(false);
   }
   Check(size>0,"Empty update response");
   return;
  }
 }
 async Task<string> TextAsync(Uri uri,int limit,CancellationToken ct){
  using var buffer=new MemoryStream();
  await Fetch(uri,buffer,limit,ct).ConfigureAwait(false);
  return new UTF8Encoding(false,true).GetString(buffer.ToArray()).TrimStart('\uFEFF');
 }
 internal async Task<Release> CheckAsync(CancellationToken token=default){
  Check(Interlocked.CompareExchange(ref busy,1,0)==0,"Update already in progress");
  try{
   idle();
   using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);
   timeout.CancelAfter(TimeSpan.FromSeconds(15));
   using var doc=JsonDocument.Parse(await TextAsync(endpoint,2*1024*1024,timeout.Token).ConfigureAwait(false));
   var root=doc.RootElement;
   if(root.GetProperty("draft").GetBoolean()||root.GetProperty("prerelease").GetBoolean())return null;
   string tag=root.GetProperty("tag_name").GetString();
   if(!ValidVersion(tag)||!Version.TryParse(tag.TrimStart('v'),out var version)||version<=Version.Parse(KeeperDashboard.Release))return null;
   if(root.TryGetProperty("html_url",out var page)&&page.ValueKind==JsonValueKind.String&&
      Uri.TryCreate(page.GetString(),UriKind.Absolute,out var pageUri))Validate(pageUri);
   if(!root.TryGetProperty("assets",out var assets)||assets.ValueKind!=JsonValueKind.Array)return null;
   Uri Asset(string name){
    var matches=assets.EnumerateArray().Where(a=>a.GetProperty("name").GetString()==name).Take(2).ToArray();
    if(matches.Length!=1||!matches[0].TryGetProperty("browser_download_url",out var value)||
       !Uri.TryCreate(value.GetString(),UriKind.Absolute,out var uri))return null;
    Validate(uri);
    return uri;
   }
   var setup=Asset($"SCSettingsKeeper-{version}-Setup.exe");
   var sums=Asset("SHA256SUMS.txt");
   return setup==null||sums==null?null:new(version,setup,sums);
  }finally{Volatile.Write(ref busy,0);}
 }
 internal async Task<Download> DownloadAsync(Release release,CancellationToken token=default){
  Check(Interlocked.CompareExchange(ref busy,1,0)==0,"Update already in progress");
  string tmp=null;
  try{
   idle();
   Check(release!=null&&release.Version>Version.Parse(KeeperDashboard.Release)&&ValidVersion(release.Version.ToString()),"Invalid update version");
   Validate(release.Setup);Validate(release.Sums);
   using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);
   timeout.CancelAfter(TimeSpan.FromMinutes(5));
   var ct=timeout.Token;
   Plain(layout.Updates);Directory.CreateDirectory(layout.Updates);Plain(layout.Updates);
   string path=Path.Combine(layout.Updates,release.Name);
   Plain(path);Plain(path+".tmp");tmp=path+".tmp";
   var sums=await TextAsync(release.Sums,128*1024,ct).ConfigureAwait(false);
   var hashes=Regex.Matches(sums,@"(?m)^([a-fA-F0-9]{64}) [ *]"+Regex.Escape(release.Name)+@"\r?$");
   Check(hashes.Count==1,"Missing or ambiguous installer SHA-256");
   var expected=Convert.FromHexString(hashes[0].Groups[1].Value);
   if(File.Exists(tmp))File.Delete(tmp);
   using(var file=new FileStream(tmp,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None,81920,true)){
    await Fetch(release.Setup,file,512L*1024*1024,ct).ConfigureAwait(false);
    file.Flush(true);file.Position=0;
    var actual=await SHA256.HashDataAsync(file,ct).ConfigureAwait(false);
    Check(CryptographicOperations.FixedTimeEquals(actual,expected),"Installer SHA-256 mismatch");
   }
   ct.ThrowIfCancellationRequested();
   Plain(tmp);Plain(path);File.Move(tmp,path,true);tmp=null;
   return new(path,Convert.ToHexString(expected));
  }finally{
   try{if(tmp!=null)File.Delete(tmp);}finally{Volatile.Write(ref busy,0);}
  }
 }
 internal void Launch(Release release,Download verified){
  Check(!loopback&&verified.Path==Path.Combine(layout.Updates,release.Name),"Invalid installer source");
  Plain(verified.Path);
  // Keep the verified file open against writes and renames until Windows starts Setup.
  using var locked=File.OpenRead(verified.Path);
  Check(CryptographicOperations.FixedTimeEquals(SHA256.HashData(locked),Convert.FromHexString(verified.Digest)),"Installer changed after download");
  idle();
  var start=new ProcessStartInfo(verified.Path){UseShellExecute=false,WorkingDirectory=layout.Updates,
   Arguments=$"--quiet --launch --wait-pid {Environment.ProcessId}"};
  using var process=Process.Start(start)??throw new IOException("Installer did not start");
 }
 public void Dispose()=>client.Dispose();
}
