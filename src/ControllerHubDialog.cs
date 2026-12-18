using static Safe;

internal sealed class ControllerHubDialog:ProfileDialog {
 internal sealed record Slot(string Instance,string SlotName,string Name,string Label,string Status);
 internal static Slot[] ListSlots(DeviceRow[] known,KeeperPads.Device[] pads){
  var slots=new List<Slot>();
  foreach(var item in known.OrderBy(x=>x.LastGameSlot)){
   int index=Array.FindIndex(pads,p=>p.instance.ToString()==item.Instance&&p.product.ToString()==item.Product);
   string status=index<0?"Missing":index+1==item.LastGameSlot?"Connected":"Order Shifted";
   slots.Add(new(item.Instance,"JS"+item.LastGameSlot,item.Name,item.Label,status));
  }
  foreach(var pad in pads.Where(p=>!known.Any(r=>r.Instance==p.instance.ToString()&&r.Product==p.product.ToString())))
   slots.Add(new(pad.instance.ToString(),"—",pad.name,null,"Unregistered"));
  return slots.ToArray();
 }
 const int PageSize=4;
 readonly Layout l;
 readonly Func<KeeperPads.Device[]> enumerate;
 readonly Action idle;
 readonly System.Windows.Forms.Timer debounce=new(){Interval=200};
 readonly List<(Label Slot,Label Name,Label Id,TextBox Input,Label Status)> rows=[];
 readonly Dictionary<string,string> edits=new();
 readonly Button previous,next,register,save;
 readonly Label message,count;
 Slot[] slots=[];
 KeeperPads.Device[] pads=[];
 int page;
 bool filling;
 internal ControllerHubDialog(Layout layout,Func<KeeperPads.Device[]> source,Action guard,int? dpi=null)
  :base("Controller Hub",808,500,dpi){
  l=layout;enumerate=source;idle=guard;
  message=Line("",28,58,752);
  Line("Slot",28,100,58);Line("DirectInput device",96,100,260);
  Line("Friendly label",370,100,238);Line("Status",628,100,152);
  for(int i=0;i<PageSize;i++){
   int y=136+i*66;
   var slot=Line("",28,y+8,54,15,Accent);
   slot.TextAlign=ContentAlignment.MiddleCenter;
   var name=Line("",96,y,260,15,ForeColor);
   name.AutoEllipsis=true;
   var id=Line("",96,y+32,260,12);
   var input=new TextBox{Bounds=new(370,y+10,238,34),Font=Face(15),BorderStyle=BorderStyle.FixedSingle,
    ForeColor=ForeColor,BackColor=Surface,MaxLength=32,AccessibleName="Friendly label "+(i+1)};
   input.TextChanged+=(_,_)=>{if(!filling&&input.Tag is string key)edits[key]=input.Text;};
   Controls.Add(input);
   var badge=Line("",628,y+8,152);
   badge.TextAlign=ContentAlignment.MiddleCenter;
   rows.Add((slot,name,id,input,badge));
  }
  previous=ActionButton("‹",28,432,44);
  next=ActionButton("›",160,432,44);
  count=Line("",78,436,76);count.TextAlign=ContentAlignment.MiddleCenter;
  previous.Click+=(_,_)=>{page--;Display();};
  next.Click+=(_,_)=>{page++;Display();};
  register=ActionButton("Register Connected Set",222,432,222);
  register.Click+=(_,_)=>Attempt(Register);
  CancelButton=ActionButton("Close",462,432,108,DialogResult.Cancel);
  save=ActionButton("Save Labels",582,432,198,DialogResult.OK);
  save.DialogResult=DialogResult.None;save.BackColor=Accent;save.ForeColor=BackColor;
  save.FlatAppearance.BorderColor=Accent;save.Click+=(_,_)=>Attempt(SaveLabels);
  AcceptButton=save;
  debounce.Tick+=(_,_)=>{debounce.Stop();RefreshDevices();};
  RefreshDevices();FinishLayout();
 }
 void Attempt(Action action){
  try{action();}catch(Exception ex){message.ForeColor=Color.Gold;message.Text=ex.Message;}
 }
 internal void RefreshDevices(){
  Attempt(()=>{
   var known=Devices.Registered(l);
   pads=enumerate();slots=ListSlots(known,pads);
   message.Text=slots.Length==0?"Connect a joystick or pedals to get started.":$"{known.Length} registered  ·  {pads.Length} connected  ·  Labels are stored only in StarKeep.";
   message.ForeColor=Color.LightSteelBlue;
   Display();
  });
 }
 void Display(){
  filling=true;
  try{
   int total=Math.Max(1,(slots.Length+PageSize-1)/PageSize);
   page=Math.Clamp(page,0,total-1);count.Text=$"{page+1} / {total}";
   previous.Visible=next.Visible=count.Visible=total>1;
   previous.Enabled=page>0;next.Enabled=page+1<total;
   register.Enabled=pads.Length>0;save.Enabled=slots.Any(x=>x.Status!="Unregistered");
   for(int i=0;i<PageSize;i++){
    var row=rows[i];int index=page*PageSize+i;
    var item=index<slots.Length?slots[index]:null;
    row.Slot.Text=item?.SlotName??"";row.Slot.BackColor=item==null?BackColor:Surface;
    row.Name.Text=item?.Name??"";
    row.Id.Text=item==null?"":"Instance  ·  "+item.Instance[..8]+"…"+item.Instance[^8..];
    row.Input.Tag=item?.Instance;
    row.Input.Enabled=item!=null&&item.Status!="Unregistered";
    row.Input.Visible=item!=null;
    row.Input.Text=item==null?"":edits.GetValueOrDefault(item.Instance,item.Label)??"";
    row.Status.Text=item?.Status??"";
    row.Status.ForeColor=item?.Status switch{"Connected"=>Color.Aquamarine,"Unregistered"=>Accent,_=>Color.FromArgb(255,202,118)};
    row.Status.BackColor=item==null?BackColor:Color.FromArgb(21,46,64);
   }
  }finally{filling=false;}
 }
 void Register(){
  idle();
  var selected=pads.ToArray();
  if(selected.Length==0){
   message.ForeColor=Color.Gold;
   message.Text="Connect at least one controller first.";
   return;
  }
  if((File.Exists(l.Trust)||File.Exists(l.Controllers))&&MessageBox.Show(this,
   "Replace the trusted set with all currently connected devices in Windows order? Missing devices will be removed. Game files stay unchanged.",
   "Register Connected Set",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
  void CheckSet(){
   idle();Check(enumerate().Select(p=>(p.product,p.instance)).SequenceEqual(selected.Select(p=>(p.product,p.instance))),"Connected devices changed. Refresh and try again.");
  }
  Devices.Register(l,selected,CheckSet);
  RefreshDevices();message.Text="Connected set registered. Save Labels to keep any edits.";
 }
 internal void SaveLabels(){
  Devices.Labels(l,edits,idle);
  edits.Clear();RefreshDevices();message.Text="Controller labels saved.";
 }
 protected override void WndProc(ref Message m){
  base.WndProc(ref m);
  if(m.Msg==0x219&&!IsDisposed&&debounce!=null){debounce.Stop();debounce.Start();}
 }
 protected override void Dispose(bool disposing){
  if(disposing)debounce?.Dispose();
  base.Dispose(disposing);
 }
}
