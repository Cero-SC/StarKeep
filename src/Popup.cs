using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using Timer=System.Windows.Forms.Timer;

internal static class HiddenRender {
 internal static void Save(Form form,string path,bool clientOnly=false){
  if(form.Visible)throw new InvalidOperationException("Rendering requires a hidden form.");
  void Prepare(Control c){
   _=c.Handle;
   c.PerformLayout();
   foreach(Control child in c.Controls)Prepare(child);
  }
  Prepare(form);
  using var image=new Bitmap(form.Width,form.Height);
  form.DrawToBitmap(image,new Rectangle(Point.Empty,form.Size));
  if(clientOnly){
   var origin=form.PointToScreen(Point.Empty);
   var bounds=new Rectangle(origin.X-form.Left,origin.Y-form.Top,form.ClientSize.Width,form.ClientSize.Height);
   using var client=image.Clone(bounds,image.PixelFormat);
   client.Save(path,System.Drawing.Imaging.ImageFormat.Png);
  }else image.Save(path,System.Drawing.Imaging.ImageFormat.Png);
 }
}

public sealed class KeeperNotice : Form {
 internal bool Busy,Warning;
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
   var size=new Size(metrics.S(452),metrics.S(84));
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
  BackColor=Color.FromArgb(14,26,42);
 }
 internal readonly DpiLayout metrics=new();
 internal int? PreviewDpi;
 internal void ApplyDpiMetrics(int dpi)=>ApplyDpiMetrics(dpi,Location);
 void ApplyDpiMetrics(int dpi,Point origin)=>metrics.Apply(this,dpi,()=>Bounds=new Rectangle(origin,new Size(metrics.S(452),metrics.S(84))));
 protected override void OnHandleCreated(EventArgs e){
  base.OnHandleCreated(e);
  ApplyDpiMetrics(PreviewDpi??DeviceDpi);
 }
 protected override void Dispose(bool disposing){
  base.Dispose(disposing);
  if(disposing)metrics.Dispose();
 }
 internal Rectangle Indicator=>new(0,1,Height*2/3,Height-2);
 protected override void OnPaintBackground(PaintEventArgs e){}
 protected override void OnPaint(PaintEventArgs e){
  e.Graphics.Clear(BackColor);
  base.OnPaint(e);
  var g=e.Graphics;
  using var edge=new Pen(Color.FromArgb(56,78,100));
  g.DrawRectangle(edge,0,0,Width-1,Height-1);
  g.SmoothingMode=SmoothingMode.AntiAlias;
  g.ScaleTransform(Height/84f,Height/84f);
  using var pen=new Pen(Warning?Color.FromArgb(255,199,116):Busy?Color.FromArgb(102,186,255):Color.FromArgb(85,224,179),2.2f){
   StartCap=LineCap.Round,EndCap=LineCap.Round,LineJoin=LineJoin.Round};
  if(Busy){
   g.DrawArc(pen,19,30,24,24,-70,275);
   g.DrawArc(pen,25,36,12,12,50,180);
  }else{
   g.DrawEllipse(pen,19,30,24,24);
   if(Warning){g.DrawLine(pen,31,36,31,42);g.DrawLine(pen,31,47,31,48);}
   else g.DrawLines(pen,new Point[]{new(25,42),new(29,46),new(37,38)});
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
  this.offscreen=offscreen;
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
  timer.Tick+=(_,_)=>Dismiss();
 }
 internal void ApplyDpiMetrics(int dpi)=>Card.ApplyDpiMetrics(dpi);
 public void Show(string text,string line,bool busy=false,bool warning=false){
  if(title.Text!=text)title.Text=text;
  if(detail.Text!=line)detail.Text=line;
  if(Card.Busy!=busy||Card.Warning!=warning){
   Card.Busy=busy;Card.Warning=warning;Card.Invalidate(Card.Indicator);
  }
  if(offscreen){rendered=true;return;}
  if(!Card.Visible)Card.Present();
  timer.Stop();timer.Interval=busy?90000:5500;timer.Start();
 }
 public void RenderToPng(string path)=>HiddenRender.Save(Card,path);
 public void Dismiss(){
  timer.Stop();rendered=false;
  if(Card.Visible)Card.Hide();
 }
 public void Dispose(){
  timer.Dispose();
  Card.Dispose();
 }
}
