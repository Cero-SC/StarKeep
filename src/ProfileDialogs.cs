internal abstract class ProfileDialog:Form {
 readonly DpiLayout metrics=new();
 readonly int? previewDpi;
 readonly Size logical;
 protected static readonly Color Accent=Color.FromArgb(130,212,255),Surface=Color.FromArgb(23,44,68);
 protected ProfileDialog(string title,int width,int height,int? preview){
  SetStyle(ControlStyles.OptimizedDoubleBuffer|ControlStyles.AllPaintingInWmPaint|ControlStyles.UserPaint|ControlStyles.ResizeRedraw,true);
  DoubleBuffered=true;
  FormBorderStyle=FormBorderStyle.None;
  StartPosition=FormStartPosition.Manual;
  AutoScaleMode=AutoScaleMode.None;
  previewDpi=preview;
  ClientSize=logical=new(width,height);
  BackColor=Color.FromArgb(14,26,42);
  ForeColor=Color.FromArgb(245,249,255);
  Text=title;
  Line(title,28,20,width-56,23,ForeColor);
 }
 protected void FinishLayout(){
  metrics.Capture(this,true);
  ApplyDpiMetrics(previewDpi??DeviceDpi);
 }
 internal void ApplyDpiMetrics(int dpi)=>ApplyDpiMetrics(dpi,Location);
 void ApplyDpiMetrics(int dpi,Point origin)=>metrics.Apply(this,dpi,()=>HiddenRender.SetBounds(this,new Rectangle(origin,new Size(metrics.S(logical.Width),metrics.S(logical.Height)))));
 protected override void OnLoad(EventArgs e){
  // ShowDialog has assigned its owner and created the handle by this point.
  if(!previewDpi.HasValue)
   PositionForOwner(Owner is {Visible:true,WindowState:not FormWindowState.Minimized}?Owner:null);
  base.OnLoad(e);
 }
 internal void PositionForOwner(Form owner){
  var screen=owner!=null?Screen.FromControl(owner):Screen.FromPoint(Cursor.Position);
  var area=screen.WorkingArea;
  PositionWithin(owner?.Bounds??area,area,KeeperDashboard.MonitorDpi(area,owner?.DeviceDpi??DeviceDpi));
 }
 internal void PositionWithin(Rectangle anchor,Rectangle area,int dpi){
  // Move and scale in one layout pass, including monitors with negative origins.
  metrics.Apply(this,dpi,()=>{
   var size=new Size(metrics.S(logical.Width),metrics.S(logical.Height));
   int x=Math.Clamp(anchor.Left+(anchor.Width-size.Width)/2,area.Left,Math.Max(area.Left,area.Right-size.Width));
   int y=Math.Clamp(anchor.Top+(anchor.Height-size.Height)/2,area.Top,Math.Max(area.Top,area.Bottom-size.Height));
   HiddenRender.SetBounds(this,new Rectangle(new Point(x,y),size));
  });
 }
 protected override void OnHandleCreated(EventArgs e){
  base.OnHandleCreated(e);
  ApplyDpiMetrics(previewDpi??DeviceDpi);
 }
 protected override void WndProc(ref Message m){
  if(metrics.HandleDpiMessage(ref m,(dpi,rect)=>ApplyDpiMetrics(dpi,rect.Location)))return;
  base.WndProc(ref m);
 }
 protected Font Face(int px,bool strong=false)=>metrics.Face(px,strong);
 protected Label Line(string text,int x,int y,int width,int size=14,Color? color=null){
  var label=new Label{Text=text,Bounds=new(x,y,width,32),TextAlign=ContentAlignment.MiddleLeft,
   Font=Face(size,size>14),ForeColor=color??Color.LightSteelBlue,UseMnemonic=false};
  Controls.Add(label);return label;
 }
 sealed class DialogButton:Button {
  protected override void OnPaint(PaintEventArgs e){
   if(Enabled){base.OnPaint(e);return;}
   e.Graphics.Clear(Surface);
   using var pen=new Pen(Color.FromArgb(48,72,95));
   e.Graphics.DrawRectangle(pen,0,0,Width-1,Height-1);
   TextRenderer.DrawText(e.Graphics,Text,Font,ClientRectangle,Color.FromArgb(143,164,184),
    TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter|TextFormatFlags.NoPrefix);
  }
 }
 protected Button ActionButton(string text,int x,int y,int width,DialogResult result=DialogResult.None){
  bool primary=result==DialogResult.OK;
  var button=new DialogButton{Text=text,DialogResult=result,Bounds=new(x,y,width,40),FlatStyle=FlatStyle.Flat,
   Font=Face(15,true),BackColor=primary?Accent:Surface,UseMnemonic=false,
   ForeColor=primary?Color.FromArgb(6,28,46):ForeColor,Cursor=Cursors.Hand};
  button.FlatAppearance.BorderColor=primary?Color.LightBlue:Color.FromArgb(57,83,110);
  Controls.Add(button);return button;
 }
 protected override void OnPaintBackground(PaintEventArgs e){}
 protected override void OnPaint(PaintEventArgs e){
  e.Graphics.Clear(BackColor);
  base.OnPaint(e);
  using var edge=new Pen(Color.FromArgb(56,78,100));
  e.Graphics.DrawRectangle(edge,0,0,Width-1,Height-1);
 }
 internal void RenderToPng(string path)=>HiddenRender.Save(this,path);
 protected override void Dispose(bool disposing){
  base.Dispose(disposing);
  if(disposing)metrics.Dispose();
 }
}

internal sealed class SaveProfileDialog:ProfileDialog {
 readonly TextBox name;
 internal string ProfileName=>Store.ProfileName(name.Text);
 internal string Channel {get;private set;}
 internal SaveProfileDialog(string channel,Func<string,string> active,int? changed=null,int? dpi=null,string[] diff=null)
  :base(changed.HasValue?"Settings Changed — Save Profile":"Save Profile",500,changed.HasValue&&diff is {Length:>0}?436:296,dpi){
  Channel=channel;
  if(changed.HasValue)
   Line($"{channel} · {changed} file{(changed==1?"":"s")} changed · Automatic backup verified",28,56,444);
  else Line("Save current settings as a new revision.",28,56,320);
  Line("Profile Name",28,98,444,15,ForeColor);
  name=new TextBox{Bounds=new(28,134,444,32),Font=Face(17),BorderStyle=BorderStyle.FixedSingle,
   BackColor=Color.FromArgb(24,46,69),ForeColor=ForeColor,AccessibleName="Profile Name",
   Text=active(channel),MaxLength=48};
  Controls.Add(name);
  var hint=Line("",28,170,444);
  int bottom=228;
  if(changed.HasValue&&diff is {Length:>0}){
   Line("Changes detected",28,204,444,15,Accent);
   var preview=new TextBox{Bounds=new(28,240,444,110),Multiline=true,ReadOnly=true,WordWrap=true,
    ScrollBars=ScrollBars.Vertical,BorderStyle=BorderStyle.FixedSingle,BackColor=Surface,ForeColor=ForeColor,
    AccessibleName="Changes detected",Font=Face(14),Lines=diff};
   // Native edit controls round line spacing independently of the form's DPI scale.
   void FitLines(){
    if(!preview.IsHandleCreated)return;
    int next=preview.GetFirstCharIndexFromLine(1);
    if(next<0)return;
    int step=preview.GetPositionFromCharIndex(next).Y-preview.GetPositionFromCharIndex(0).Y;
    if(step>0)preview.Height=5*step+6;
   }
   preview.HandleCreated+=(_,_)=>FitLines();
   preview.SizeChanged+=(_,_)=>FitLines();
   Controls.Add(preview);
   bottom=368;
  }
  var save=ActionButton("Save Profile",328,bottom,144,DialogResult.OK);
  AcceptButton=save;CancelButton=ActionButton("Cancel",204,bottom,112,DialogResult.Cancel);
  void ValidateName(){
   save.Enabled=ProfileName.Length>0;
   hint.Text=!save.Enabled?"Enter a valid profile name.":ProfileName==name.Text?
    "Earlier revisions stay in Backups.":"Saved as "+ProfileName;
   hint.AutoEllipsis=true;
  }
  name.TextChanged+=(_,_)=>ValidateName();
  ValidateName();
  if(!changed.HasValue){
   var toggle=ActionButton(channel+"  ⇄",360,54,112);
   toggle.AccessibleName="Switch LIVE or PTU";
   toggle.Click+=(_,_)=>{
    var next=Channel=="LIVE"?"PTU":"LIVE";
    var current=active(next);
    Channel=next;toggle.Text=next+"  ⇄";name.Text=current;name.Focus();name.SelectAll();
   };
  }
  FinishLayout();
  ActiveControl=name;
  Shown+=(_,_)=>{
   if(changed.HasValue&&Owner==null){
    BringToFront();
    Activate();
    name.Focus();
   }
   name.SelectAll();
  };
 }
}

internal sealed record ProfileLibraryActions(Func<NamedProfile[]> Reload,Func<NamedProfile,string,NamedProfile> Rename,
 Action<NamedProfile> Delete,Action<NamedProfile,string> Export,Func<string,NamedProfile> Import);
internal sealed class RenameProfileDialog:ProfileDialog {
 readonly TextBox name;
 internal string NewName=>Store.ProfileName(name.Text);
 internal RenameProfileDialog(string current,int? dpi=null):base("Rename Profile",500,228,dpi){
  Line("New profile name",28,58,444);
  name=new TextBox{Bounds=new(28,96,444,32),Font=Face(17),BorderStyle=BorderStyle.FixedSingle,
   BackColor=Surface,ForeColor=ForeColor,AccessibleName="New profile name",Text=current,MaxLength=48};
  Controls.Add(name);
  var rename=ActionButton("Rename",328,160,144,DialogResult.OK);
  AcceptButton=rename;CancelButton=ActionButton("Cancel",204,160,112,DialogResult.Cancel);
  rename.Enabled=false;
  name.TextChanged+=(_,_)=>rename.Enabled=NewName.Length>0&&NewName!=current;
  FinishLayout();ActiveControl=name;Shown+=(_,_)=>name.SelectAll();
 }
}
internal sealed class LoadProfileDialog:ProfileDialog {
 const int PageSize=5;
 readonly ToolTip tips=new();
 internal NamedProfile Selected {get;private set;}
 internal LoadProfileDialog(NamedProfile[] items,string channel,int? dpi=null,ProfileLibraryActions actions=null):base("Load Profile",740,532,dpi){
  var intro=Line("",28,56,684);
  Line("Profile Name",28,100,280);Line("Channel",322,100,84);Line("Saved locally",420,100,190);
  var rows=new List<(Button name,Label channel,Label time,Label badge)>();
  int page=0;
  var rename=ActionButton("Rename",28,396,146);
  var delete=ActionButton("Delete",186,396,138);
  var export=ActionButton("Export",416,396,142);
  var import=ActionButton("Import",570,396,142);
  var load=ActionButton("Load Profile",568,464,144,DialogResult.OK);
  AcceptButton=load;CancelButton=ActionButton("Cancel",444,464,112,DialogResult.Cancel);
  var prev=ActionButton("Previous",28,464,100);
  var count=Line("",142,468,96);
  var next=ActionButton("Next",248,464,76);
  prev.Click+=(_,_)=>Display(page-1);
  next.Click+=(_,_)=>Display(page+1);
  void Choose(int index){
   Selected=items[index];
   rename.Enabled=delete.Enabled=!Selected.Stamp.Safety;
   export.Enabled=true;
   for(int i=0;i<rows.Count;i++){
    var row=rows[i];
    bool selected=page*PageSize+i==index;
    row.name.BackColor=selected?Color.FromArgb(35,78,110):Surface;
    row.name.FlatAppearance.BorderColor=selected?Accent:Surface;
   }
  }
  for(int i=0;i<PageSize;i++){
   int slot=i,y=140+i*50;
   var name=ActionButton("",28,y,280);
   name.TextAlign=ContentAlignment.MiddleLeft;name.AutoEllipsis=true;name.Padding=new Padding(6,0,0,0);
   var ch=Line("",322,y+4,84,15,ForeColor);
   var time=Line("",420,y+4,190);
   var badge=Line("",622,y+4,90,14,Color.Aquamarine);
   badge.TextAlign=ContentAlignment.MiddleCenter;
   foreach(Control c in new Control[]{name,ch,time,badge}){
    c.Cursor=Cursors.Hand;
    c.Click+=(_,_)=>Choose(page*PageSize+slot);
   }
   rows.Add((name,ch,time,badge));
  }
  void Display(int target){
   page=target;
   prev.Visible=count.Visible=next.Visible=items.Length>PageSize;
   intro.Text=items.Length==0?"No profiles yet. Import a ZIP or choose Save to create one.":"StarKeep backs up current settings before loading this channel and shared graphics.";
   prev.Enabled=page>0;next.Enabled=(page+1)*PageSize<items.Length;
   count.Text=items.Length==0?"":$"{page+1} of {(items.Length+PageSize-1)/PageSize}";
   load.Enabled=items.Length>0;
   for(int i=0;i<rows.Count;i++){
    var row=rows[i];int index=page*PageSize+i;
    row.name.Visible=row.channel.Visible=row.time.Visible=row.badge.Visible=index<items.Length;
    if(index>=items.Length)continue;
    var p=items[index];
    row.name.Text=p.Stamp.Name;tips.SetToolTip(row.name,p.Stamp.Name);
    row.channel.Text=p.Stamp.Channel;
    row.time.Text=p.Stamp.Utc.ToLocalTime().ToString("yyyy-MM-dd   HH:mm:ss");
    row.badge.Text=p.Active?"Active":p.Stamp.Safety?"Safety":"";
    row.badge.BackColor=p.Active?Color.FromArgb(19,62,65):BackColor;
   }
   if(load.Enabled)Choose(page*PageSize);
   else{Selected=null;rename.Enabled=delete.Enabled=export.Enabled=false;}
  }

  void SelectItem(int index){
   int start=Math.Clamp(index,0,Math.Max(0,items.Length-1));
   Display(start/PageSize);
   if(items.Length>0){Choose(start);ActiveControl=rows[start%PageSize].name;}
  }
  void Manage(Func<NamedProfile> change){
   if(actions==null)return;
   try{
    int index=Array.IndexOf(items,Selected);
    var result=change();
    items=actions.Reload();
    SelectItem(result==null?index:Array.FindIndex(items,x=>x.FilePath==result.FilePath));
   }catch(Exception e){MessageBox.Show(this,e.Message,"Profile library",MessageBoxButtons.OK,MessageBoxIcon.Warning);}
  }
  rename.Click+=(_,_)=>{
   using var prompt=new RenameProfileDialog(Selected.Stamp.Name){Icon=Icon};
   if(prompt.ShowDialog(this)==DialogResult.OK)Manage(()=>actions.Rename(Selected,prompt.NewName));
  };
  delete.Click+=(_,_)=>{
   if(MessageBox.Show(this,$"Delete all revisions of {Selected.Stamp.Name} on {Selected.Stamp.Channel}?","Delete Profile",
    MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)==DialogResult.Yes)
    Manage(()=>{actions.Delete(Selected);return null;});
  };
  export.Click+=(_,_)=>{
   using var picker=new SaveFileDialog{Filter="Profile ZIP (*.zip)|*.zip",DefaultExt="zip",FileName=Selected.Stamp.Name+".zip",RestoreDirectory=true};
   if(picker.ShowDialog(this)==DialogResult.OK)Manage(()=>{actions.Export(Selected,picker.FileName);return Selected;});
  };
  import.Click+=(_,_)=>{
   using var picker=new OpenFileDialog{Filter="Profile ZIP (*.zip)|*.zip",CheckFileExists=true,RestoreDirectory=true};
   if(picker.ShowDialog(this)==DialogResult.OK)Manage(()=>actions.Import(picker.FileName));
  };
  SelectItem(Array.FindIndex(items,x=>x.Stamp.Channel==channel&&x.Active));
  FinishLayout();
 }
 protected override void Dispose(bool disposing){if(disposing)tips.Dispose();base.Dispose(disposing);}
}
internal sealed class TransferDialog:ProfileDialog {
 internal Store.TransferPlan Plan {get;private set;}
 internal TransferDialog(Store.TransferPlan initial,Func<string,Store.TransferPlan> plan,int? dpi=null)
  :base("Transfer Settings",560,330,dpi){
  var direction=Line("",28,68,300,19,Accent);
  var swap=ActionButton("Reverse",396,64,136);
  var detail=Line("",28,124,504);
  Line("The target’s previous settings will be saved as Autosave.",28,158,504);
  var warning=Line("",28,198,504);
  CancelButton=ActionButton("Cancel",218,262,128,DialogResult.Cancel);
  var apply=ActionButton("Transfer Settings",358,262,174,DialogResult.OK);
  void Display(Store.TransferPlan p){
   Plan=p;direction.Text=p.Source+"   →   "+p.Target;
   detail.Text=$"Copy {p.Source} settings and bindings to {p.Target}. Shared graphics stay unchanged.";
   warning.ForeColor=p.Mismatch?Color.Gold:Color.Aquamarine;
   warning.Text=p.Mismatch?"Controller slots or IDs differ. Check bindings before flying.":"Controller slots and IDs match.";
   apply.Enabled=true;
  }
  swap.Click+=(_,_)=>{
   try{Display(plan(Plan.Target));}
   catch(Exception){apply.Enabled=false;warning.ForeColor=Color.Gold;warning.Text="Settings unavailable. Close the game and reopen this dialog.";}
  };
  Display(initial);FinishLayout();
 }
}
