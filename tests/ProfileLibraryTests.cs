using System.IO.Compression;
using System.Text;
using static Safe;

partial class Tests {
 static void ProfileLibraryTests(string tmp,Func<string,byte[]> original){
  var root=Path.Combine(tmp,"library");
  var l=new Layout(Path.Combine(root,"keeper"),root,Path.Combine(root,"gfx"));
  var store=new Store(l);
  string User(string ch)=>Path.Combine(l.Root(ch),"USER.cfg");
  string Character(string ch)=>Path.Combine(l.Root(ch),@"USER\Client\0\CustomCharacters\Pilot.CHF");
  foreach(var ch in new[]{"LIVE","PTU"}){
   Write(l.Profile(ch),original(ch));
   Text(Path.Combine(l.Root(ch),@"USER\Client\0\game.cfg"),"fov = 80");
   Text(User(ch),"pilot = "+ch);
   Write(Character(ch),[0,255,(byte)ch.Length]);
  }
  var initial=store.Read();
  Check(initial.Files.Count==8&&store.Read("LIVE").Files.Count==4,"extended snapshot scope");
  store.SaveNamed(initial,"Wing","LIVE");
  var saved=store.Latest;
  Text(User("LIVE"),"a = 1");File.Delete(Character("LIVE"));
  var changed=store.Read();
  bool interrupted=false;
  try{
   store.Restore(saved,()=>{
    if(File.Exists(Character("LIVE"))&&File.ReadAllText(User("LIVE"))=="pilot = LIVE")throw new IOException("stop restore");
   });
  }catch(IOException e) when(e.Message=="stop restore"){interrupted=true;}
  Check(interrupted&&store.Read().Signature==changed.Signature&&!File.Exists(Character("LIVE")),"extended rollback");
  store.Restore(saved,()=>{});
  Check(store.Read().Signature==initial.Signature,"extended restore");
  foreach(var ch in new[]{"LIVE","PTU"}){
   string target=ch=="LIVE"?"PTU":"LIVE";
   Text(User(ch),"test = "+ch);Write(Character(ch),[0,253,(byte)ch.Length]);
   store.Transfer(store.PlanTransfer(ch,()=>{}),()=>{});
   Check(Digest(User(ch))==Digest(User(target))&&Digest(Character(ch))==Digest(Character(target)),"extended "+ch+" transfer");
  }
  Console.WriteLine("PASS binary characters and USER.cfg capture, rollback, exact restore and bidirectional transfer");
  NamedProfile[] Slots(string ch)=>store.Profiles().Where(x=>x.Stamp.Safety&&x.Stamp.Channel==ch&&x.Stamp.Name=="Backup before install").ToArray();
  var wing=store.Profiles().Single(x=>x.Stamp.Name=="Wing");
  store.LoadNamed(wing,()=>{});
  var legacy=Path.Combine(l.Backups,"SC-Safety-LIVE--Backup before install.zip");
  File.Move(Slots("LIVE").Single().FilePath,legacy);
  Check(Slots("LIVE").Single().FilePath==legacy&&Store.DescribeBackup(new(legacy))=="Backup before install","legacy slot");
  store.SaveNamed(store.Read(),"Other","PTU");
  store.LoadNamed(store.Profiles().Single(p=>p.Stamp.Name=="Other"),()=>{});
  var other=Slots("PTU").Single();
  var files=new List<string>{legacy};
  for(int i=1;i<=6;i++){
   Text(User("LIVE"),"revision = "+i);
   store.LoadNamed(wing,()=>{});
   var slots=Slots("LIVE");
   Check(slots.Length==Math.Min(5,i+1)&&File.ReadAllText(User("LIVE"))=="pilot = LIVE","install count or load");
   var latest=slots.First();
   Check(Encoding.UTF8.GetString(store.Open(latest.FilePath).Files["LIVE/USER.cfg"])=="revision = "+i,"newest install contents");
   files.Add(latest.FilePath);
   Check(files.Where(File.Exists).SequenceEqual(files.TakeLast(5))&&slots.Select(s=>s.FilePath).ToHashSet().SetEquals(files.TakeLast(5)),"slot pruning");
  }
  Check(Digest(other.FilePath)==other.ZipHash&&Digest(saved)==wing.ZipHash&&store.Profiles().Count(p=>p.Stamp.Name=="Autosave")==2,"independent retention");
  Console.WriteLine("PASS legacy install slot, sixth and seventh rotation, five verified LIVE slots, PTU isolation and named retention");
  store.SaveNamed(store.Read(),"Wing","LIVE");
  var item=store.Profiles().Single(p=>p.Stamp.Name=="Wing");
  Refuse(()=>store.DeleteProfile(other),"Safety");
  Refuse(()=>store.RenameProfile(other,"Bad"),"Safety");
  Refuse(()=>store.RenameProfile(item,"Wing"),"different");
  Refuse(()=>store.DeleteProfile(item with{ZipHash="bad"}),"changed");
  Text(l.Journal,"pending");
  Refuse(()=>store.DeleteProfile(item),"recovery");Refuse(()=>store.RenameProfile(item,"New"),"recovery");
  Refuse(()=>store.ImportProfile(saved),"recovery");File.Delete(l.Journal);
  var renamed=store.RenameProfile(item,"wing");
  Check(!File.Exists(saved)&&!File.Exists(item.FilePath)&&renamed.Active&&new Store(l).Active("LIVE")=="wing","case-only rename");
  renamed=store.RenameProfile(renamed,"Delta");
  var export=Path.Combine(root,"Shared.zip");Text(export,"existing");
  store.ExportProfile(renamed,export);
  Check(Digest(export)==renamed.ZipHash,"export hash");
  var overrideProfile=store.ImportProfile(export,"PTU","Guest");
  Check(overrideProfile.Stamp.Channel=="PTU"&&overrideProfile.Stamp.Name=="Guest"&&
   store.Open(overrideProfile.FilePath).Files.Keys.All(k=>k.StartsWith("PTU/"))&&store.Active("PTU")=="Other","override scope");
  var imported=store.ImportProfile(export);
  Check(imported.Stamp.Name=="Delta (2)"&&!imported.Active&&store.Active("LIVE")=="Delta"&&
   store.Open(imported.FilePath).Signature==store.Open(renamed.FilePath).Scope("LIVE").Signature,"import");
  store.SaveNamed(store.Read(),"Delta","LIVE");
  store.DeleteProfile(store.Profiles().Single(p=>p.Stamp.Name=="Delta"));
  Check(!File.Exists(renamed.FilePath)&&store.Profiles().All(p=>p.Stamp.Name!="Delta")&&
   new Store(l).Active("LIVE")=="Base Profile"&&store.Active("PTU")=="Other","delete revisions");
  Console.WriteLine("PASS library journal, safety and hash guards, rename, delete, active selection, atomic export and shared ZIP import");
  void BadZip(string key,byte[] data,string comment=""){
   string file=Path.Combine(root,Guid.NewGuid()+".zip");
   using(var zip=ZipFile.Open(file,ZipArchiveMode.Create)){
    zip.Comment=comment;
    foreach(var pair in initial.Scope("LIVE").Files.Where(x=>x.Key!=key)){
     using var entry=zip.CreateEntry(pair.Key).Open();entry.Write(pair.Value);
    }
    using var extra=zip.CreateEntry(key).Open();extra.Write(data);
   }
   try{store.ImportProfile(file);}
   catch(Exception e) when(e is InvalidDataException or System.Xml.XmlException or System.Text.Json.JsonException){return;}
   throw new Exception("unexpected import "+key);
  }
  const string prefix="LIVE/USER/Client/0/";
  foreach(string bad in new[]{"../USER.cfg","LIVE/other.ini",prefix+"CustomCharacters/CON.chf",prefix+"CustomCharacters/../X.chf"})BadZip(bad,[1]);
  BadZip(prefix+"Profiles/default/attributes.xml","<broken>"u8.ToArray());
  BadZip("Graphics/starcitizen_X/GraphicsSettings/GraphicsSettings.json","{"u8.ToArray());
  BadZip("LIVE/USER.cfg",[1,0]);BadZip(prefix+"game.cfg",[255]);
  BadZip(prefix+"CustomCharacters/a.chf",[]);BadZip(prefix+"CustomCharacters/a.chf",new byte[8388609]);
  BadZip("LIVE/USER.cfg","valid"u8.ToArray(),System.Text.Json.JsonSerializer.Serialize(renamed.Stamp));
  Console.WriteLine("PASS import rejects traversal, unexpected paths, device names, invalid XML, JSON, CFG, CHF limits and false hashes");
  var plain=Path.Combine(root,"untagged.zip");
  using(var zip=ZipFile.Open(plain,ZipArchiveMode.Create)){
   foreach(var pair in initial.Files){
    using var entry=zip.CreateEntry(pair.Key).Open();entry.Write(pair.Value);
   }
  }
  var untagged=store.ImportProfile(plain);
  Check(untagged.Stamp.Channel=="LIVE"&&untagged.Stamp.Name=="untagged"&&!untagged.Active,"unstamped ZIP defaults");
  Console.WriteLine("PASS channel and name overrides, unstamped ZIP default selection and channel isolation");
  ProfilePreviews(store);
 }
 static void ProfilePreviews(Store store){
  var a=new Snapshot();var b=new Snapshot();
  const string prefix="LIVE/USER/Client/0/";
  void Pair(string key,string old,string next){
   if(old!=null)a.Files[key]=Encoding.UTF8.GetBytes(old);
   if(next!=null)b.Files[key]=Encoding.UTF8.GetBytes(next);
  }
  Pair(prefix+"Profiles/default/attributes.xml","<r><Attr name='Gamma' value='1'/><Attr name='Old' value='on'/></r>",
   "<r><Attr name='Gamma' value='2'/><Attr name='Bloom' value='on'/></r>");
  Pair(prefix+"game.cfg","fov = 80\n; ignore = x","fov = 90");
  Pair("LIVE/USER.cfg","# test=4\nQuality = Low","Quality = High");
  Pair("PTU/USER.cfg","hidden = true","hidden = false");
  Pair("Graphics/starcitizen_X/GraphicsSettings/GraphicsSettings.json","{\"Scale\":1}","{\"Scale\":2}");
  Pair(prefix+"Profiles/default/actionmaps.xml","<a/>","<b/>");
  Pair(prefix+"Controls/Mappings/Stick.xml",null,"<m/>");
  Pair(prefix+"CustomCharacters/Pilot.chf","binary",null);
  var lines=Store.DiffSummary(a,b,"LIVE");
  string[] expected=["attributes.xml · Gamma: 1 → 2","attributes.xml · Bloom: added: on","attributes.xml · Old: removed: on",
   "game.cfg · fov: 80 → 90","USER.cfg · Quality: Low → High","GraphicsSettings.json · Scale: 1 → 2",
   "Updated actionmaps.xml","Added Stick.xml","Removed Pilot.chf"];
  Check(lines.Length==expected.Length&&lines.ToHashSet().SetEquals(expected)&&lines.SequenceEqual(Store.DiffSummary(a,b,"LIVE")),"exit diff "+string.Join("|",lines));
  Console.WriteLine("PASS scoped deterministic exit changes for attributes, both configs, graphics, bindings, mappings and characters");
  var dir=Directory.CreateDirectory(Path.Combine("renders","v380")).FullName;
  var items=store.Profiles();
  foreach(int dpi in new[]{96,120,144,168}){
   void Render(ProfileDialog dialog,string name,int w,int h){
    string path=Path.Combine(dir,name+"-"+dpi+".png");
    dialog.RenderToPng(path);
    ValidateTree(dialog);VerifyPaint(dialog,dpi);
    using var png=new Bitmap(path);
    Check(!dialog.Visible&&png.Size==dialog.ClientSize&&png.Size==new Size((int)Math.Round(w*dpi/96d),(int)Math.Round(h*dpi/96d)),"library render dimensions");
   }
   using var library=new LoadProfileDialog(items,"PTU",dpi);
   using var exit=new SaveProfileDialog("LIVE",store.Active,7,dpi,lines);
   using var rename=new RenameProfileDialog("Wing",dpi);
   Render(library,"library",740,532);Render(exit,"changes",500,436);Render(rename,"rename",500,228);
   var preview=exit.Controls.OfType<TextBox>().Single(x=>x.Multiline);
   Check(preview.ReadOnly&&preview.Lines.SequenceEqual(lines)&&preview.ScrollBars==ScrollBars.Vertical,"diff display");
   foreach(var source in new[]{Array.Empty<NamedProfile>(),items.Where(x=>x.Stamp.Safety).Take(1).ToArray(),items.Where(x=>!x.Stamp.Safety).Take(1).ToArray()}){
    using var picker=new LoadProfileDialog(source,"LIVE",dpi);
    bool Enabled(string label)=>picker.Controls.OfType<Button>().Single(x=>x.Text==label).Enabled;
    bool editable=source.Length>0&&!source[0].Stamp.Safety;
    Check(Enabled("Import")&&Enabled("Export")==(source.Length>0)&&Enabled("Rename")==editable&&Enabled("Delete")==editable,"management buttons");
   }
   Console.WriteLine($"PASS {dpi} DPI library, rename and exit preview, hidden PNG dimensions, button guards and layout");
  }
 }
}
