using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using Timer=System.Windows.Forms.Timer;

internal static class HiddenRender {
 [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hwnd,IntPtr after,int x,int y,int w,int h,uint flags);
 internal static Rectangle ClampCrop(Rectangle crop,Size full){
  if(full.Width<=0||full.Height<=0||crop.Width<=0||crop.Height<=0)return Rectangle.Empty;
  int left=Math.Max(0,crop.X),top=Math.Max(0,crop.Y);
  // Avoid overflow in Rectangle.Right and Bottom for extreme offsets.
  long right=Math.Min(full.Width,(long)crop.X+crop.Width);
  long bottom=Math.Min(full.Height,(long)crop.Y+crop.Height);
  return right<=left||bottom<=top?Rectangle.Empty:Rectangle.FromLTRB(left,top,(int)right,(int)bottom);
 }
 // Bounds can cap both Size and ClientSize, losing the requested preview size.
 internal static void SetBounds(Form form,Rectangle bounds){
  form.Bounds=bounds;
  if(!form.Visible&&form.IsHandleCreated)RestoreSize(form,bounds.Size);
 }
 static void RestoreSize(Form form,Size requested){
  if(form.FormBorderStyle==FormBorderStyle.None&&requested.Width>0&&requested.Height>0&&
     (requested.Width>form.Width||requested.Height>form.Height)){
   const uint noMove=2,noZOrder=4,noActivate=0x10,noOwnerZOrder=0x200,noSendChanging=0x400;
   SetWindowPos(form.Handle,IntPtr.Zero,0,0,requested.Width,requested.Height,
    noMove|noZOrder|noActivate|noOwnerZOrder|noSendChanging);
   // Use actual bounds even if Windows refused the resize.
  }
 }
 internal static void Save(Form form,string path,bool clientOnly=false){
  if(form.Visible)throw new InvalidOperationException("Rendering requires a hidden form.");
  void Prepare(Control c){
   _=c.Handle;
   c.PerformLayout();
   foreach(Control child in c.Controls)Prepare(child);
  }
  Prepare(form);
  RestoreSize(form,form.ClientSize);
  var full=form.Size;
  if(full.Width<=0||full.Height<=0)return;
  using var image=new Bitmap(full.Width,full.Height);
  form.DrawToBitmap(image,new Rectangle(Point.Empty,full));
  // A borderless dashboard already fills the bitmap, independent of desktop placement.
  if(clientOnly&&form.ClientSize!=full){
   var origin=form.PointToScreen(Point.Empty);
   var crop=new Rectangle(origin.X-form.Left,origin.Y-form.Top,form.ClientSize.Width,form.ClientSize.Height);
   var bounds=ClampCrop(crop,full);
   if(!bounds.IsEmpty){
    using var client=image.Clone(bounds,image.PixelFormat);
    client.Save(path,System.Drawing.Imaging.ImageFormat.Png);
    return;
   }
  }
  image.Save(path,System.Drawing.Imaging.ImageFormat.Png);
 }
}

public sealed class KeeperNotice : Form {
 internal bool Busy,Warning;
 internal string ChangedTitle,ChangedDetail,ActionLabel;
 internal Action<bool> Choice;
 internal bool Prompt=>Choice!=null;
 int LogicalWidth=>Prompt?560:452;
 int LogicalHeight=>Prompt?164:84;
 static readonly Rectangle SaveArea=new(390,110,148,36),CloseArea=new(510,8,40,40);
 Point Logical(Point p)=>Width<=0||Height<=0?Point.Empty:new(p.X*LogicalWidth/Width,p.Y*LogicalHeight/Height);
 protected override void OnMouseMove(MouseEventArgs e){
  base.OnMouseMove(e);
  Cursor=Prompt&&(SaveArea.Contains(Logical(e.Location))||CloseArea.Contains(Logical(e.Location)))?Cursors.Hand:Cursors.Default;
 }
 protected override void OnMouseClick(MouseEventArgs e){
  base.OnMouseClick(e);
  if(!Prompt||e.Button!=MouseButtons.Left)return;
  var point=Logical(e.Location);
  if(SaveArea.Contains(point))Choice(true);
  else if(CloseArea.Contains(point))Choice(false);
 }
 void PaintPrompt(Graphics g){
  g.ScaleTransform(Width/560f,Height/164f);
  using var edge=new Pen(Color.FromArgb(59,99,131));
  using var cyan=new SolidBrush(Color.FromArgb(130,212,255));
  using var muted=new SolidBrush(Color.LightSteelBlue);
  using var ink=new SolidBrush(BackColor);
  using var title=new Font("Segoe UI",19,FontStyle.Bold,GraphicsUnit.Pixel);
  using var text=new Font("Segoe UI",14,GraphicsUnit.Pixel);
  using var button=new Font("Segoe UI",15,FontStyle.Bold,GraphicsUnit.Pixel);
  using var center=new StringFormat{Alignment=StringAlignment.Center,LineAlignment=StringAlignment.Center};
  g.DrawRectangle(edge,0,0,559,163);
  g.FillRectangle(cyan,0,0,4,164);
  using var bounds=new StringFormat{Trimming=StringTrimming.EllipsisCharacter,FormatFlags=StringFormatFlags.NoWrap};
  g.DrawString(ChangedTitle,title,Brushes.White,new RectangleF(22,16,480,30),bounds);
  bounds.FormatFlags=StringFormatFlags.LineLimit;
  g.DrawString(ChangedDetail,text,muted,new RectangleF(22,48,516,56),bounds);
  g.FillRectangle(cyan,SaveArea);
  g.DrawString(string.IsNullOrEmpty(ActionLabel)?"Save Profile":ActionLabel,button,ink,SaveArea,center);
  g.DrawString("×",title,muted,CloseArea,center);
 }
 protected override bool ShowWithoutActivation=>true;
 protected override CreateParams CreateParams {
  get{var p=base.CreateParams;p.ExStyle|=0x08000000|0x80|8;return p;}
 }
 protected override void WndProc(ref Message m){
  if(metrics.HandleDpiMessage(ref m,(dpi,_)=>ApplyDpiMetrics(dpi)))return;
  if(m.Msg==0x21){m.Result=(IntPtr)3;return;}
  base.WndProc(ref m);
 }
 [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr hwnd,int command);
 [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hwnd,IntPtr after,int x,int y,int w,int h,uint flags);
 internal void Present(){
  if(Visible)return;
  _=Handle;
  PositionOnMonitor(Screen.FromPoint(Cursor.Position).WorkingArea);
  ShowWindow(Handle,4);
  SetWindowPos(Handle,new IntPtr(-1),0,0,0,0,0x10|1|2);
 }
 internal void PositionOnMonitor(Rectangle area){
  int dpi=KeeperDashboard.MonitorDpi(area,DeviceDpi);
  metrics.Apply(this,dpi,()=>{
   var size=new Size(metrics.S(LogicalWidth),metrics.S(LogicalHeight));
   Bounds=new Rectangle(area.Left+(area.Width-size.Width)/2,area.Bottom-size.Height-metrics.S(14),size.Width,size.Height);
  });
 }
 public KeeperNotice(){
  SetStyle(ControlStyles.OptimizedDoubleBuffer|ControlStyles.AllPaintingInWmPaint|ControlStyles.UserPaint|ControlStyles.ResizeRedraw,true);
  DoubleBuffered=true;
  AutoScaleMode=AutoScaleMode.None;
  FormBorderStyle=FormBorderStyle.None;
  ShowInTaskbar=false;
  StartPosition=FormStartPosition.Manual;
  BackColor=Color.FromArgb(8,21,36);
  animation.Tick+=Animate;
 }
 internal readonly DpiLayout metrics=new();
 internal int? PreviewDpi;
 internal void ApplyDpiMetrics(int dpi)=>ApplyDpiMetrics(dpi,Location);
 void ApplyDpiMetrics(int dpi,Point origin)=>metrics.Apply(this,dpi,()=>Bounds=new Rectangle(origin,new Size(metrics.S(LogicalWidth),metrics.S(LogicalHeight))));
 protected override void OnHandleCreated(EventArgs e){
  base.OnHandleCreated(e);
  ApplyDpiMetrics(PreviewDpi??DeviceDpi);
 }
 readonly Timer animation=new(){Interval=16};
 long epoch;
 internal bool Offscreen;
 internal float AnimationPhase {get;private set;}
 internal bool Animating=>animation.Enabled;
 internal bool CanAnimate=>Visible&&!Offscreen&&!Disposing&&!IsDisposed&&!Warning&&!Prompt;
 internal void SetAnimationPhase(float phase){
  float value=Math.Clamp(phase,0f,1f);
  if(value==AnimationPhase)return;
  AnimationPhase=value;
  Invalidate();
 }
 internal void Restart(){
  animation.Stop();epoch=Environment.TickCount64;AnimationPhase=0;
  Invalidate();
  if(CanAnimate)animation.Start();
 }
 void Animate(object sender,EventArgs args){
  if(!CanAnimate){animation.Stop();return;}
  float elapsed=Environment.TickCount64-epoch;
  SetAnimationPhase(Busy?(elapsed%1400)/1400:elapsed/850);
  if(!Busy&&AnimationPhase>=1)animation.Stop();
 }
 protected override void OnVisibleChanged(EventArgs e){
  base.OnVisibleChanged(e);
  if(Disposing||IsDisposed)return;
  if(Visible)Restart();else animation.Stop();
 }
 protected override void OnHandleDestroyed(EventArgs e){
  animation.Stop();base.OnHandleDestroyed(e);
 }
 protected override void Dispose(bool disposing){
  if(disposing){animation.Stop();animation.Dispose();}
  base.Dispose(disposing);
  if(disposing)metrics.Dispose();
 }
 protected override void OnPaintBackground(PaintEventArgs e){}
 protected override void OnPaint(PaintEventArgs e){
  var g=e.Graphics;
  g.Clear(BackColor);base.OnPaint(e);
  g.SmoothingMode=SmoothingMode.AntiAlias;
  if(Prompt){PaintPrompt(g);return;}
  g.ScaleTransform(Width/452f,Height/84f);
  var cyan=Color.FromArgb(78,209,255);
  var accent=Warning?Color.FromArgb(255,189,90):Busy?cyan:Color.FromArgb(85,233,177);
  float phase=AnimationPhase;
  using var edge=new Pen(Color.FromArgb(50,80,108));
  g.DrawRectangle(edge,1,1,450,82);
  foreach(int x in new[]{2,450})foreach(int y in new[]{2,82}){
   int dx=x==2?1:-1,dy=y==2?1:-1;
   foreach(int weight in new[]{5,1}){
    using var corner=new Pen(Color.FromArgb(weight==1?210:24,cyan),weight);
    g.DrawLines(corner,new Point[]{new(x,y+dy*10),new(x,y),new(x+dx*15,y)});
   }
  }
  using var pen=new Pen(accent,2.2f){StartCap=LineCap.Round,EndCap=LineCap.Round,LineJoin=LineJoin.Round};
  if(Busy){
   float angle=phase*360-90;
   float radius=3.8f+1.35f*MathF.Sin(phase*2*MathF.PI);
   using var glow=new Pen(Color.FromArgb(42,accent),6);
   using var orb=new SolidBrush(accent);
   g.DrawEllipse(edge,15,25,32,32);
   g.DrawArc(glow,15,25,32,32,angle,205);
   g.DrawArc(pen,15,25,32,32,angle,205);
   g.DrawArc(pen,20,30,22,22,40-angle,105);
   g.FillEllipse(orb,31-radius,41-radius,2*radius,2*radius);
  }else{
   g.DrawEllipse(pen,16,26,30,30);
   if(Warning){g.DrawLine(pen,31,34,31,43);g.DrawLine(pen,31,48,31,48.5f);}
   else g.DrawLines(pen,new Point[]{new(24,41),new(29,46),new(38,36)});
  }
  using var track=new SolidBrush(Color.FromArgb(Busy?46:178,accent));
  g.FillRectangle(track,18,78,416,2);
  if(!Warning){
   g.SetClip(new Rectangle(18,73,416,9),CombineMode.Intersect);
   float center=-56+phase*564;
   var band=new RectangleF(center-70,74,140,8);
   using var scan=new LinearGradientBrush(band,Color.Transparent,accent,0f);
   scan.InterpolationColors=new ColorBlend{
    Colors=[Color.FromArgb(0,accent),accent,Color.FromArgb(0,accent)],Positions=[0,.5f,1]};
   g.FillRectangle(scan,band.X,77,140,3);
   using var halo=new Pen(Color.FromArgb(42,accent),6);
   g.DrawLine(halo,center-25,79,center+25,79);
  }
 }
}

internal sealed class Toast : IDisposable {
 internal readonly KeeperNotice Card=new();
 readonly Label title,detail;
 readonly Timer timer=new();
 bool rendered;
 readonly bool offscreen;
 public bool Visible=>offscreen?rendered:Card.Visible;
 internal bool Busy=>Card.Busy;
 public Toast(bool offscreen=false,int? dpi=null){
  this.offscreen=Card.Offscreen=offscreen;
  Card.PreviewDpi=dpi;
  Label Line(int y,int size,Color color)=>new(){
   Bounds=new(58,y,350,25),ForeColor=color,UseMnemonic=false,
   Font=Card.metrics.Face(size,size>14),AutoEllipsis=true};
  title=Line(15,17,Color.White);
  detail=Line(43,14,Color.LightSteelBlue);
  var close=new Button{Bounds=new(412,7,32,32),Text="×",FlatStyle=FlatStyle.Flat,
   Font=Card.metrics.Face(18,false),ForeColor=Color.LightSteelBlue,AccessibleName="Dismiss"};
  close.FlatAppearance.BorderSize=0;
  close.FlatAppearance.MouseOverBackColor=Color.FromArgb(38,59,80);
  close.Click+=(_,_)=>Dismiss();
  Card.Controls.AddRange([title,detail,close]);
  Card.metrics.Capture(Card,true);
  ApplyDpiMetrics(dpi??Card.DeviceDpi);
  Card.VisibleChanged+=(_,_)=>{if(!Card.Visible)timer.Stop();};
  timer.Tick+=(_,_)=>{
   if(!Card.Prompt){Dismiss();return;}
   TickPrompt(Environment.TickCount64,Card.ClientRectangle.Contains(Card.PointToClient(Cursor.Position)));
  };
 }
 internal void ApplyDpiMetrics(int dpi)=>Card.ApplyDpiMetrics(dpi);
 internal long LastTick {get;private set;}
 long remaining;
 internal void TickPrompt(long now,bool hovering){
  if(!Card.Prompt)return;
  if(!hovering)remaining-=now-LastTick;
  LastTick=now;
  if(remaining<=0)Dismiss();
 }
 internal void Changed(string channel,string active,Action save)=>
  Prompt(channel+" settings changed",$"Click Save Profile to update \"{active}\" or save new",null,save);
 internal void UpdateAvailable(string version,Action apply)=>
  Prompt("Update available · v"+version,$"Click Update Now to install v{version} automatically.","Update Now",apply);
 void Prompt(string heading,string description,string action,Action save){
  Dismiss();
  Card.ChangedTitle=heading;Card.ChangedDetail=description;Card.ActionLabel=action;
  Card.Choice=accepted=>{Dismiss();if(accepted)save();};
  foreach(Control c in Card.Controls)c.Visible=false;
  Card.Busy=Card.Warning=false;
  Card.Restart();
  ApplyDpiMetrics(Card.PreviewDpi??Card.DeviceDpi);
  remaining=14000;LastTick=Environment.TickCount64;
  if(offscreen){rendered=true;return;}
  Card.Present();
  timer.Interval=100;timer.Start();
 }
 public void Show(string text,string line,bool busy=false,bool warning=false){
  if(Card.Prompt)Dismiss();
  bool changed=title.Text!=text||detail.Text!=line;
  if(title.Text!=text)title.Text=text;
  if(detail.Text!=line)detail.Text=line;
  if(changed||Card.Busy!=busy||Card.Warning!=warning){
   Card.Busy=busy;Card.Warning=warning;Card.Restart();
  }
  if(offscreen){rendered=true;return;}
  if(!Card.Visible)Card.Present();
  timer.Stop();timer.Interval=busy?90000:5500;timer.Start();
 }
 public void RenderToPng(string path)=>HiddenRender.Save(Card,path);
 public void Dismiss(){
  timer.Stop();rendered=false;
  if(Card.Visible)Card.Hide();
  if(Card.Prompt){
   Card.Choice=null;Card.ActionLabel=null;Card.Cursor=Cursors.Default;
   foreach(Control c in Card.Controls)c.Visible=true;
   ApplyDpiMetrics(Card.PreviewDpi??Card.DeviceDpi);
  }
 }
 public void Dispose(){
  timer.Stop();Card.Dispose();timer.Dispose();
 }
}
