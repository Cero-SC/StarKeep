using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

public sealed class KeeperDashboard : Form {
 public event EventHandler InventoryChanged;
 public event Action<string> Command;
 public bool AutoUpdateCheck=true,CheckingUpdates,Updating;
 [System.ComponentModel.DefaultValue("Checking…")]
 public string ShaderCacheText {get;set;}="Checking…";
 [System.ComponentModel.DefaultValue(false)]
 public bool ShaderCacheClean {get;set;}
 [System.ComponentModel.DefaultValue(false)]
 public bool ClearingShaders {get;set;}
 [System.ComponentModel.DefaultValue(true)]
 public bool AutoClearShaders {get;set;}=true;
 public string AvailableUpdateVersion="",UpdateStatus="";
 public bool NotifyChanges=true,CanTransfer;
 public bool GuardEnabled=true,LockOnMismatch=true,Locked,HasPrevious,Repairing;
 public bool Armed,InGame,LauncherOpen,Waiting,AutoFix,Cloud,WindowsWatch,Pending,CopyProblem;
 public string Status="",Summary="",Info="",PadText="",CloudText="",Folder="",Saved="",Channel="LIVE",ActiveProfile="Base Profile",Issue="";
 public int Page {get;private set;}
 public string SelectedBackup {get;private set;}
 public Image Space;
 string[] history=[];
 readonly DpiLayout metrics=new();
 readonly ToolTip tips=new();
 const int Muted=0xb3c6db,Green=0x63e3bd,Gold=0xffcd85,White=0xf5f9ff;
 static Color Ink(int rgb)=>Color.FromArgb(unchecked((int)0xff000000)|rgb);
 internal int? PreviewDpi;
 internal int CurrentDpi=>metrics.CurrentDpi;
 int S(int dip)=>metrics.S(dip);
 Font Face(int size)=>metrics.Face(size,size>=15);
 internal bool Running=>LauncherOpen||InGame;
 internal string PillText=>Locked?"Bindings locked":Alert!=""?"Attention":InGame?"In Game":LauncherOpen?"Launcher Open":Armed?"Monitoring":"Ready";
 const ControlStyles Painting=ControlStyles.OptimizedDoubleBuffer|ControlStyles.AllPaintingInWmPaint|ControlStyles.UserPaint|ControlStyles.ResizeRedraw;
 readonly List<Action> bindings=new();

 static void SetText(Control c,string value){if(c.Text!=value)c.Text=value;}
 static void Tint(Control c,Color value){if(c.ForeColor!=value)c.ForeColor=value;}
 static void Enable(Control c,bool value){if(c.Enabled!=value)c.Enabled=value;}
 void Hint(Control c,string value){if(tips.GetToolTip(c)!=value)tips.SetToolTip(c,value);}
 internal string ChannelFolder="",GameChannel="";
 readonly Dictionary<string,string> repairs=new();
 [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
 internal string LastRepairSummary {
  get=>repairs.GetValueOrDefault(Channel,"No repair this session");
  set=>repairs[Channel]=value;
 }
 internal void RecordRepair(string channel,string summary)=>repairs[channel]=summary;
 internal void SelectChannel(string value){
  if(value is not ("LIVE" or "PTU")||Channel==value)return;
  Channel=value;
  if(Command!=null)Command("channel");else Render();
 }
 public KeeperDashboard(){
  SetStyle(Painting,true);
  Text="StarKeep";
  FormBorderStyle=FormBorderStyle.None;
  AutoScaleMode=AutoScaleMode.None;
  StartPosition=FormStartPosition.Manual;
  DoubleBuffered=true;ResizeRedraw=true;
  BackColor=Ink(0x081524);ForeColor=Ink(White);
  ClientSize=DefaultSizeAt(96);
 }
 protected override void OnHandleCreated(EventArgs e){
  base.OnHandleCreated(e);
  ApplyDpiMetrics(PreviewDpi??CurrentDpi);
 }
 static Size Smaller(Size a,Size b)=>new(Math.Min(a.Width,b.Width),Math.Min(a.Height,b.Height));
 // Resolve the physical monitor before showing the hidden HWND. The handle's initial
 // DeviceDpi can still refer to the primary monitor on first launch or tray reopen.
 [DllImport("user32.dll")] static extern IntPtr MonitorFromPoint(Point point,uint flags);
 [DllImport("shcore.dll")] static extern int GetDpiForMonitor(IntPtr monitor,int type,out uint x,out uint y);
 internal void PositionOnActiveMonitor(){
  var target=Screen.FromPoint(Cursor.Position)??Screen.PrimaryScreen;
  if(target==null)return;
  var area=target.WorkingArea;
  PositionOnMonitor(MonitorDpi(area,DeviceDpi),area);
 }
 internal static int MonitorDpi(Rectangle area,int fallback){
  var center=new Point(area.Left+area.Width/2,area.Top+area.Height/2);
  var monitor=MonitorFromPoint(center,2); // MONITOR_DEFAULTTONEAREST
  const int effectiveDpi=0;
  return monitor!=IntPtr.Zero&&GetDpiForMonitor(monitor,effectiveDpi,out uint x,out _)==0&&x>0?(int)x:fallback;
 }
 static Size Limit(Rectangle area)=>new((int)(area.Width*.92),(int)(area.Height*.92));
 static Size DefaultSizeAt(int dpi)=>new((int)Math.Round(1180*dpi/96d),(int)Math.Round(700*dpi/96d));
 internal void PositionOnMonitor(int dpi,Rectangle area){
  StartPosition=FormStartPosition.Manual;
  WindowState=FormWindowState.Normal;
  _=Handle; // Complete first-handle initialization before committing the requested DPI.
  var size=Smaller(DefaultSizeAt(dpi),Limit(area));
  var bounds=new Rectangle(area.Left+(area.Width-size.Width)/2,area.Top+(area.Height-size.Height)/2,size.Width,size.Height);
  ApplyDpiMetrics(dpi,bounds,area);
 }
 internal void ApplyDpiMetrics(int dpi,Rectangle? suggestedBounds=null,Rectangle? destinationArea=null){
  var target=suggestedBounds?.Size??DefaultSizeAt(dpi);
  var minimum=new Size((int)Math.Round(980*dpi/96d),(int)Math.Round(600*dpi/96d));
  if(destinationArea.HasValue||!PreviewDpi.HasValue||Visible){
   var area=destinationArea??(suggestedBounds is Rectangle suggested
    ?Screen.FromRectangle(suggested):Screen.FromControl(this)).WorkingArea;
   var limit=Limit(area);
   minimum=Smaller(minimum,limit);
   target=Smaller(target,limit);
   // Keep the tested 900 x 560 logical layout when a small monitor caps the window.
   dpi=Math.Min(dpi,Math.Max(96,Math.Min(limit.Width*96/900,limit.Height*96/560)));
  }
  if(CurrentDpi!=dpi){backdrop?.Dispose();backdrop=null;}
  metrics.Apply(this,dpi,()=>{
   MinimumSize=minimum;
   target=new(Math.Max(target.Width,minimum.Width),Math.Max(target.Height,minimum.Height));
   if(suggestedBounds is Rectangle bounds)HiddenRender.SetBounds(this,new Rectangle(bounds.Location,target));
   else ClientSize=target;
  });
 }
 [DllImport("user32.dll")] static extern bool ReleaseCapture();
 [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr hwnd,int msg,IntPtr w,IntPtr l);
 void Maximize(){
  if(WindowState==FormWindowState.Maximized){WindowState=FormWindowState.Normal;return;}
  var screen=Screen.FromControl(this);
  var work=screen.WorkingArea;
  work.Offset(-screen.Bounds.X,-screen.Bounds.Y);
  MaximizedBounds=work;
  WindowState=FormWindowState.Maximized;
 }
 long lastClick;
 Point clickPoint;
 void Drag(object sender,MouseEventArgs args){
  if(args.Button!=MouseButtons.Left)return;
  var p=Cursor.Position;
  var now=Environment.TickCount64;
  var area=SystemInformation.DoubleClickSize;
  if(now-lastClick<SystemInformation.DoubleClickTime&&Math.Abs(p.X-clickPoint.X)<=area.Width/2&&Math.Abs(p.Y-clickPoint.Y)<=area.Height/2){
   lastClick=0;Maximize();return;
  }
  lastClick=now;clickPoint=p;
  ReleaseCapture();SendMessage(Handle,0xA1,2,(p.X&0xffff)|(p.Y<<16));
 }
 [DllImport("user32.dll")] static extern bool IsWindowEnabled(IntPtr hwnd);
 internal bool TryHideToTray(){
  if(!Visible)return true;
  // Native dialogs can disable the owner without appearing in OpenForms.
  if(!IsWindowEnabled(Handle)||OwnedForms.Any(f=>f.Modal)||Application.OpenForms.Cast<Form>().Any(f=>f.Modal))return false;
  // While hidden, WindowState alone cannot restore the native window for DPI placement.
  if(WindowState!=FormWindowState.Normal)WindowState=FormWindowState.Normal;
  Hide();
  return true;
 }
 protected override void WndProc(ref Message m){
  const int WM_SYSCOMMAND=0x112,SC_MINIMIZE=0xF020,WM_SIZE=5,SIZE_MINIMIZED=1;
  if(m.Msg==WM_SYSCOMMAND&&(m.WParam.ToInt64()&0xFFF0)==SC_MINIMIZE){
   TryHideToTray();return;
  }
  if(metrics.HandleDpiMessage(ref m,(dpi,rect)=>ApplyDpiMetrics(dpi,rect)))return;
  if(m.Msg==0x219){DeviceGeneration.Changed();InventoryChanged?.Invoke(this,EventArgs.Empty);}
  if(m.Msg==0xA3&&m.WParam==2){Maximize();return;}
  base.WndProc(ref m);
  if(m.Msg==WM_SIZE&&m.WParam==SIZE_MINIMIZED&&Visible){
   TryHideToTray();
   // A direct WindowState assignment finishes after the native resize returns.
   BeginInvoke(()=>{
    if(!IsDisposed&&WindowState==FormWindowState.Minimized)WindowState=FormWindowState.Normal;
   });
  }
  if(m.Msg==0x84&&WindowState==FormWindowState.Normal){
   var p=PointToClient(new Point(unchecked((int)m.LParam.ToInt64())));
   int edge=S(6);
   bool left=p.X<edge,right=p.X>=Width-edge,top=p.Y<edge,bottom=p.Y>=Height-edge;
   m.Result=top?(left?13:right?14:12):bottom?(left?16:right?17:15):left?10:right?11:m.Result;
  }
 }
 Bitmap backdrop;
 protected override void OnClientSizeChanged(EventArgs e){
  backdrop?.Dispose();backdrop=null;
  base.OnClientSizeChanged(e);
  Invalidate(true);
 }
 protected override void OnPaintBackground(PaintEventArgs e)=>PaintSurface(this,e.Graphics);
 static void PaintSurface(Control child,Graphics graphics){
  int x=0,y=0;
  bool card=false;
  for(Control c=child;c!=null;c=c.Parent){
   if(c is Grid {Card:true})card=true;
   if(c is KeeperDashboard dashboard){
    dashboard.PaintOrbit(graphics,x,y,child.ClientSize);
    if(card){
     using var shade=new SolidBrush(Color.FromArgb(167,8,23,39));
     graphics.FillRectangle(shade,child.ClientRectangle);
    }
    return;
   }
   x+=c.Left;y+=c.Top;
  }
  graphics.Clear(Ink(0x081524));
 }
 void PaintOrbit(Graphics graphics,int x,int y,Size size){
  if(Space==null||ClientSize.Width<1||ClientSize.Height<1){graphics.Clear(BackColor);return;}
  if(backdrop?.Size!=ClientSize){
   backdrop?.Dispose();backdrop=new Bitmap(ClientSize.Width,ClientSize.Height);
   using var g=Graphics.FromImage(backdrop);
   g.Clear(BackColor);
   g.InterpolationMode=InterpolationMode.HighQualityBicubic;
   float scale=Math.Max((float)backdrop.Width/Space.Width,(float)backdrop.Height/Space.Height);
   float w=Space.Width*scale,h=Space.Height*scale;
   g.DrawImage(Space,(backdrop.Width-w)/2,(backdrop.Height-h)/2,w,h);
   using var shade=new SolidBrush(Color.FromArgb(209,7,20,34));
   g.FillRectangle(shade,ClientRectangle);
   using var chrome=new SolidBrush(Ink(0x081524));
   g.FillRectangle(chrome,0,0,Width,S(52));
  }
  if(size.Width<=0||size.Height<=0)return;
  var source=new Rectangle(x,y,size.Width,size.Height);
  // A child can briefly extend outside the client during a resize.
  var crop=HiddenRender.ClampCrop(source,backdrop.Size);
  if(crop!=source)graphics.Clear(BackColor);
  if(crop.IsEmpty)return;
  graphics.DrawImage(backdrop,new Rectangle(crop.X-x,crop.Y-y,crop.Width,crop.Height),crop,GraphicsUnit.Pixel);
 }
 sealed class Grid : TableLayoutPanel {
  public bool Card;
  public Grid(){SetStyle(Painting,true);DoubleBuffered=true;BackColor=Ink(0x081524);Dock=DockStyle.Fill;Margin=Padding.Empty;}
  protected override void OnPaintBackground(PaintEventArgs e){}
  protected override void OnPaint(PaintEventArgs e){
   PaintSurface(this,e.Graphics);
   base.OnPaint(e);
   if(!Card)return;
   var dashboard=(KeeperDashboard)FindForm();
   int length=dashboard.S(10);
   using var edge=new Pen(Ink(0x304962));
   e.Graphics.DrawRectangle(edge,0,0,Width-1,Height-1);
   using var tick=new Pen(Ink(0x4ea8de),dashboard.S(1));
   foreach(int x in new[]{0,Width-1})foreach(int y in new[]{0,Height-1}){
    e.Graphics.DrawLine(tick,x,y,x+(x==0?length:-length),y);
    e.Graphics.DrawLine(tick,x,y,x,y+(y==0?length:-length));
   }
  }
  public void Put(Control c,int col=0,int row=0)=>Controls.Add(c,col,row);
 }
 // Positive tracks share available space. Negative tracks use logical pixels.
 Grid Table(int[] columns,int[] rows,bool card=false){
  var grid=new Grid{ColumnCount=columns.Length,RowCount=rows.Length,Card=card,Padding=new Padding(card?S(18):0)};
  foreach(int n in columns)grid.ColumnStyles.Add(n<0?new(SizeType.Absolute,S(-n)):new(SizeType.Percent,n));
  foreach(int n in rows)grid.RowStyles.Add(n<0?new(SizeType.Absolute,S(-n)):new(SizeType.Percent,n));
  return grid;
 }
 class HudLabel:Label {
  internal HudLabel(){SetStyle(Painting,true);}
  protected override void OnPaint(PaintEventArgs e){
   PaintLabelSurface(e);
   if(Name is not ("Channel folder" or "libraryPath")){base.OnPaint(e);return;}
   TextRenderer.DrawText(e.Graphics,Text,Font,ClientRectangle,ForeColor,TextFormatFlags.SingleLine|TextFormatFlags.NoPrefix|TextFormatFlags.VerticalCenter|TextFormatFlags.Right|TextFormatFlags.PathEllipsis);
  }
  protected override void OnPaintBackground(PaintEventArgs e){}
  protected virtual void PaintLabelSurface(PaintEventArgs e){
   if(BackColor==Ink(0x193955))e.Graphics.Clear(BackColor);
   else PaintSurface(this,e.Graphics);
  }
 }
 sealed class ConnectionDot:Control {
  internal ConnectionDot(){SetStyle(Painting,true);Dock=DockStyle.Fill;Margin=Padding.Empty;}
  internal bool Connected;
  protected override void OnPaintBackground(PaintEventArgs e){}
  protected override void OnPaint(PaintEventArgs e){
   PaintSurface(this,e.Graphics);
   if(!Connected)return;
   int d=((KeeperDashboard)FindForm()).S(10);
   using var brush=new SolidBrush(ForeColor);
   e.Graphics.SmoothingMode=SmoothingMode.AntiAlias;
   e.Graphics.FillEllipse(brush,(Width-d)/2,(Height-d)/2,d,d);
  }
 }
 Label Caption(string text,int size=14,int color=White,ContentAlignment align=ContentAlignment.MiddleLeft){
  var label=new HudLabel{Dock=DockStyle.Fill,Text=text,ForeColor=Ink(color),Font=Face(size),UseMnemonic=false,
   BackColor=Ink(0x081524),TextAlign=align,Margin=Padding.Empty,AutoEllipsis=true};
  return label;
 }
 sealed class HudButton:Button {
  public string Kind;
  public int Mode;
  bool hover;
  public void UpdateMode(int mode){if(Mode!=mode){Mode=mode;Invalidate();}}
  protected override void OnPaintBackground(PaintEventArgs e){}
  public HudButton(){SetStyle(Painting,true);DoubleBuffered=true;ResizeRedraw=true;}
  protected override void OnMouseEnter(EventArgs e){hover=true;Invalidate();base.OnMouseEnter(e);}
  protected override void OnMouseLeave(EventArgs e){hover=false;Invalidate();base.OnMouseLeave(e);}
  protected override void OnPaint(PaintEventArgs e){
   // Flat ButtonBase can skip WM_ERASEBKGND. Never reuse the buffer's previous pixels.
   PaintSurface(this,e.Graphics);
   var g=e.Graphics;
   int w=Width,h=Height;
   if(w<2||h<2)return;
   float scale=((KeeperDashboard)FindForm()).CurrentDpi/96f;
   bool hot=Enabled&&hover;
   Color color=Ink(!Enabled?0x8294a9:Mode==1?0x8ad6ff:hot?White:0xc1d3e7);
   void Fill(int rgb){using var brush=new SolidBrush(Ink(rgb));g.FillRectangle(brush,ClientRectangle);}
   void Title(Rectangle box,ContentAlignment align=ContentAlignment.MiddleCenter){
    TextRenderer.DrawText(g,Text,Font,box,color,TextFormatFlags.VerticalCenter|TextFormatFlags.SingleLine|TextFormatFlags.NoPrefix|
     (align==ContentAlignment.MiddleLeft?TextFormatFlags.Left:TextFormatFlags.HorizontalCenter));
   }
   if(Kind=="play"){
    int cut=(int)(h*.24);
    Point[] shape=[new(0,0),new(w-cut,0),new(w-1,cut),new(w-1,h-1),new(cut,h-1),new(0,h-1-cut)];
    g.SmoothingMode=SmoothingMode.AntiAlias;
    using var fill=new SolidBrush(Ink(Mode==1?0x0b493f:hot?0x95dfff:Enabled?0x62bff0:0x37485a));
    using var edge=new Pen(Ink(Mode==1?0x37c798:0x96deff));
    g.FillPolygon(fill,shape);g.DrawPolygon(edge,shape);
    color=Ink(Mode==1?0x72f2c5:Enabled?0x051929:Muted);
    using var brush=new SolidBrush(color);
    int x=(w-TextRenderer.MeasureText(Text,Font).Width)/2-h/4,y=h/2,r=h/9;
    if(Mode==1)g.FillEllipse(brush,x,y-r,r*2,r*2);
    else g.FillPolygon(brush,new Point[]{new(x,y-r-1),new(x+2*r+1,y),new(x,y+r+1)});
    Title(new(h/2,0,w-h/2,h));
   }else if(Kind=="radio"){
    if(Mode==1||hot)Fill(Mode==1?0x143653:0x10283f);
    if(Mode==1){using var stripe=new SolidBrush(Ink(0x5dc3ff));g.FillRectangle(stripe,0,0,Math.Max(2,w/60),h);}
    g.SmoothingMode=SmoothingMode.AntiAlias;
    float x=w*.14f,r=h*.15f;
    using var ring=new Pen(color,1.5f*scale);g.DrawEllipse(ring,x-r,h/2f-r,r*2,r*2);
    if(Mode==1){using var center=new SolidBrush(color);g.FillEllipse(center,x-r/2,h/2f-r/2,r,r);}
    Title(new(w/4,0,3*w/4,h),ContentAlignment.MiddleLeft);
   }else if(Kind=="tab"){
    if(Mode==1){using var line=new SolidBrush(Ink(0x62cbff));g.FillRectangle(line,0,h-3*scale,w,3*scale);}
    Title(ClientRectangle);
   }else{
    bool rail=Kind=="rail";
    if(hot||Mode==1&&rail)Fill(Name=="close"?0x9e3546:0x15334e);
    if(Name=="cloudStatus")color=Ink(Mode==0?0x88a3bc:Mode==1?Green:Gold);
    if(rail)Title(new(0,h/2,w,h*2/5));
    var state=g.Save();
    g.SmoothingMode=SmoothingMode.AntiAlias;
    g.TranslateTransform(w/2f,rail?h*.33f:h*.5f);
    g.ScaleTransform(scale,scale);
    using var pen=new Pen(color,1.65f){LineJoin=LineJoin.Round,StartCap=LineCap.Round,EndCap=LineCap.Round};
    switch(Name){
     case "minimize":g.DrawLine(pen,-6,2,6,2);break;
     case "close":g.DrawLine(pen,-5,-5,5,5);g.DrawLine(pen,-5,5,5,-5);break;
     case "cloudStatus":
      using(var path=new GraphicsPath()){
       path.AddBezier(-6,5,-13,5,-13,-4,-6,-4);path.AddBezier(-6,-4,-4,-12,6,-10,7,-3);
       path.AddBezier(7,-3,13,-3,13,5,6,5);path.CloseFigure();g.DrawPath(pen,path);
      }
      if(Mode==0)g.DrawLine(pen,-9,-9,9,9);
      if(Mode==1)g.DrawLines(pen,new Point[]{new(-3,0),new(-1,2),new(3,-2)});
      break;
     case "gear":case "settings":
      g.DrawEllipse(pen,-3,-3,6,6);
      var teeth=Enumerable.Range(0,32).Select(i=>{
       float r=i%4 is 1 or 2?10:7.5f,a=(i-1.5f)*MathF.PI/16;
       return new PointF(r*MathF.Cos(a),r*MathF.Sin(a));
      }).ToArray();
      g.DrawPolygon(pen,teeth);break;
     case "backups":
      g.DrawRectangle(pen,-10,-8,20,5);g.DrawLines(pen,new Point[]{new(-8,-3),new(-8,9),new(8,9),new(8,-3)});g.DrawLine(pen,-3,1,3,1);break;
     case "load":case "save":
      int sign=Name=="load"?1:-1;
      g.DrawLine(pen,0,-9*sign,0,3*sign);g.DrawLines(pen,new Point[]{new(-5,-2*sign),new(0,3*sign),new(5,-2*sign)});
      g.DrawLines(pen,new Point[]{new(-9,3),new(-9,9),new(9,9),new(9,3)});break;
    }
    g.Restore(state);
   }
   int inset=(int)Math.Round(3*scale);
   if(Focused&&ShowFocusCues)ControlPaint.DrawFocusRectangle(g,Rectangle.Inflate(ClientRectangle,-inset,-inset),color,Ink(0x081524));
  }
 }
 HudButton Hud(string name,string title,string kind,Action click){
  var b=new HudButton{Name=name,Text=title,Kind=kind,FlatStyle=FlatStyle.Flat,Font=Face(kind=="play"?19:kind=="radio"?16:14),
   Dock=DockStyle.Fill,Margin=Padding.Empty,BackColor=Ink(0x081524),Cursor=Cursors.Hand,UseVisualStyleBackColor=false};
  b.FlatAppearance.BorderSize=0;
  b.Click+=(_,_)=>click();return b;
 }
 sealed class ActionControl:Button {
  internal ActionControl(){SetStyle(Painting,true);}
  protected override void OnPaint(PaintEventArgs e){
   if(Enabled){e.Graphics.Clear(BackColor);base.OnPaint(e);return;}
   e.Graphics.Clear(Ink(0x102238));
   using var edge=new Pen(Ink(0x283e53));
   e.Graphics.DrawRectangle(edge,0,0,Width-1,Height-1);
   TextRenderer.DrawText(e.Graphics,Text,Font,ClientRectangle,Ink(0x8396ac),TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter);
  }
 }
 Button ActionButton(string text,string id,bool enabled=true){
  var b=new ActionControl{Name=id,Text=text,Enabled=enabled,FlatStyle=FlatStyle.Flat,Font=Face(14),Dock=DockStyle.Fill,
   Margin=new Padding(S(4),0,S(4),0),Cursor=Cursors.Hand,BackColor=Ink(0x172c44),
   ForeColor=Ink(White),UseVisualStyleBackColor=false};
  b.FlatAppearance.BorderColor=Ink(0x39536e);
  b.FlatAppearance.MouseOverBackColor=Ink(0x264463);
  b.FlatAppearance.MouseDownBackColor=Ink(0x345a79);
  b.Click+=(_,_)=>Command?.Invoke(id=="file"?"file"+((ListBox)b.Tag).SelectedIndex:b.Name);
  return b;
 }
 internal void Navigate(int page){
  Page=page;
  if(page==2&&Command!=null)Command("history");
  else Render();
 }
 public void SetFiles(string[] files)=>history=files;
 string Alert=>Locked?"Bindings locked · Unlock in Settings":Pending?"Recovery pending · Open Settings":Issue!=""?Issue:CopyProblem?"Cloud copy pending":"";
 sealed class StatusPill : HudLabel {
  protected override void PaintLabelSurface(PaintEventArgs e){
   base.PaintLabelSurface(e);
   if(Height<1||Width<Height)return;
   using var path=new GraphicsPath();
   path.AddArc(0,0,Height,Height,90,180);path.AddArc(Width-Height,0,Height,Height,270,180);path.CloseFigure();
   using var fill=new SolidBrush(Ink(0x11263b));
   e.Graphics.SmoothingMode=SmoothingMode.AntiAlias;e.Graphics.FillPath(fill,path);
  }
 }
 internal static readonly string Release=typeof(KeeperDashboard).Assembly.GetName().Version.ToString(3);
 internal static Bitmap LoadBrand(string path,Icon fallback){
  try{
   using var source=new Bitmap(path);
   return (Bitmap)source.Clone();
  }catch(Exception e) when(e is IOException or UnauthorizedAccessException or ArgumentException or OutOfMemoryException or ExternalException){
   // GDI+ can report a malformed PNG as OutOfMemoryException.
   return fallback?.ToBitmap();
  }
 }
 sealed class BrandBox:PictureBox {
  internal BrandBox(){SetStyle(Painting,true);}
  protected override void OnPaintBackground(PaintEventArgs e){}
  protected override void OnPaint(PaintEventArgs e){
   PaintSurface(this,e.Graphics);
   if(Image==null)return;
   int side=Math.Min(ClientSize.Width,ClientSize.Height);
   if(side<1)return;
   var target=new Rectangle((ClientSize.Width-side)/2,(ClientSize.Height-side)/2,side,side);
   e.Graphics.InterpolationMode=InterpolationMode.HighQualityBicubic;
   e.Graphics.PixelOffsetMode=PixelOffsetMode.HighQuality;
   e.Graphics.DrawImage(Image,target,new Rectangle(Point.Empty,Image.Size),GraphicsUnit.Pixel);
  }
 }
 Grid Header(){
  var header=Table([-46,-104,1,-46,-46,-46,-46],[1]);
  header.BackColor=Ink(0x081524);header.Padding=new Padding(S(10),0,0,0);
  header.MouseDown+=Drag;
  void DragArea(Control c,int col){c.MouseDown+=Drag;header.Put(c,col);}
  DragArea(new BrandBox{Name="brand",Image=LoadBrand(Path.Combine(AppContext.BaseDirectory,"Interface","logo.png"),Icon),Margin=new Padding(S(6)),Dock=DockStyle.Fill},0);
  DragArea(Caption("StarKeep",18),1);
  DragArea(Caption("v"+Release,13,Muted),2);
  HudButton Tool(string id,string hint,int col,Action click){
   var button=Hud(id,"","chrome",click);
   button.AccessibleName=hint;Hint(button,hint);header.Put(button,col);return button;
  }
  var cloud=Tool("cloudStatus","Cloud sync",3,()=>Navigate(1));
  Tool("gear","Settings",4,()=>Navigate(1));
  Tool("minimize","Minimize to tray",5,()=>TryHideToTray());
  Tool("close","Close to tray",6,Close);
  bindings.Add(()=>{
   cloud.UpdateMode(!Cloud?0:CopyProblem?2:1);
   Hint(cloud,"Cloud sync · "+(Cloud?CloudText:"Off"));
  });
  return header;
 }
 Grid Rail(){
  var rail=Table([1],[-164,-76,1,-46,-54,-38,-28]);
  var channels=Table([1],[-38,1,1],true);
  channels.Padding=new Padding(S(13),S(8),S(13),S(12));
  channels.Put(Caption("Channels",17));
  rail.Put(channels);
  int index=1;
  foreach(var key in new[]{"LIVE","PTU"}){
   var button=Hud(key,key,"radio",()=>SelectChannel(key));
   button.Margin=new Padding(0,S(3),0,S(3));
   button.AccessibleRole=AccessibleRole.RadioButton;
   channels.Put(button,0,index++);
   bindings.Add(()=>button.UpdateMode(Channel==key?1:0));
  }
  var play=Hud("play","Play","play",()=>Command?.Invoke("play"));
  play.Margin=new Padding(0,S(16),0,0);rail.Put(play,0,1);
  var pill=new StatusPill{Name="pill",Font=Face(14),TextAlign=ContentAlignment.MiddleCenter,Dock=DockStyle.Fill,
   Margin=new Padding(S(6),0,S(6),0),BackColor=Ink(0x081524)};
  var previous=ActionButton("Restore Previous Binds","previous");
  var unlock=ActionButton("Unlock Bindings","unlock");
  previous.Margin=new Padding(S(4),0,S(4),S(8));
  unlock.Margin=new Padding(S(4),0,S(4),S(16));
  rail.Put(previous,0,3);rail.Put(unlock,0,4);
  bindings.Add(()=>{Enable(previous,HasPrevious&&!InGame&&!Pending&&!Repairing);Enable(unlock,Locked&&!Repairing);});
  rail.Put(pill,0,5);
  rail.Put(Caption("v"+Release,12,Muted,ContentAlignment.MiddleCenter),0,6);
  bindings.Add(()=>{
   SetText(play,Running?"Running":"Play");Enable(play,!Running&&!Pending);play.UpdateMode(Running?1:0);
   SetText(pill,"●   "+PillText);Hint(pill,Alert==""?Info:Alert+" "+Info);
   Tint(pill,Ink(Alert!=""?Gold:InGame?0x89d3ff:Green));
  });
  return rail;
 }
 Grid Actions(){
  var tools=Table([1],[-78,-78,-78,-78,1],true);
  tools.Padding=new Padding(S(5),S(8),S(5),S(8));
  var load=Hud("load","Load","rail",()=>Command?.Invoke("load"));
  var save=Hud("save","Save","rail",()=>Command?.Invoke("save"));
  var backups=Hud("backups","Backups","rail",()=>{if(Page==2)Command?.Invoke("folder");else Navigate(2);});
  var settings=Hud("settings","Settings","rail",()=>Navigate(1));
  tools.Put(load);tools.Put(save,0,1);tools.Put(backups,0,2);tools.Put(settings,0,3);
  bindings.Add(()=>{
   Enable(load,!InGame&&!Pending);Enable(save,!Pending);
   backups.UpdateMode(Page==2?1:0);settings.UpdateMode(Page==1?1:0);
   Hint(backups,Page==2?"Open Backups folder":"Backups");
  });
  return tools;
 }
 Grid Overview(){
  var overview=Table([1],[65,-10,35]);
  var info=Table([1],[-34,1,1,1,1,1,1,1,1],true);
  info.Padding=new Padding(S(18),S(8),S(18),S(10));
  overview.Put(info);
  var heading=Table([1,-138],[1]);
  var clear=ActionButton("Clear Shaders","clear-shaders");
  clear.Margin=new Padding(S(8),0,0,S(2));
  heading.Put(Caption("Channel & Profile Info",18));
  heading.Put(clear,1);info.Put(heading);
  bindings.Add(()=>{
   SetText(clear,ClearingShaders?"Clearing…":"Clear Shaders");
   Enable(clear,!InGame&&!Pending&&!Repairing&&!ClearingShaders);
  });
  Label Row(int i,string title,Func<string> value,Func<int> color=null,Func<string> help=null){
   var line=Table([-180,1],[1]);
   line.Put(Caption(title,14,Muted));
   var label=Caption("",14,White,ContentAlignment.MiddleRight);
   label.Name=title;
   line.Put(label,1);info.Put(line,0,i);
   bindings.Add(()=>{
    string text=value();
    SetText(label,text);Hint(label,help?.Invoke()??text);
    if(color!=null)Tint(label,Ink(color()));
   });
   return label;
  }
  Row(1,"Active profile",()=>ActiveProfile,()=>0x96dbff);
  Row(2,"Channel status",()=>Pending?"Recovery pending":InGame&&GameChannel==Channel?"In game":
   InGame&&GameChannel!=""?"Standby":Issue!=""?Issue:Armed?"Monitoring":"Paused",()=>Alert!=""?Gold:Armed?Green:Muted,()=>Info);
  Row(3,"Binding Guard",()=>Locked?"Bindings locked":!GuardEnabled||!Armed||Pending?"Paused":AutoFix?"Auto-Rebinding":"Monitoring",()=>Locked?Gold:GuardEnabled&&Armed&&!Pending?Green:Muted);
  Row(4,"Last repair",()=>LastRepairSummary);
  Row(5,"Last backup",()=>Saved==""?"No snapshot yet":Saved);
  Row(6,"Cloud sync",()=>Cloud?CloudText:"Off",()=>CopyProblem?Gold:Cloud?White:Muted);
  var folder=Row(7,"Channel folder",()=>ChannelFolder,null,()=>ChannelFolder);
  folder.Font=Face(13);
  Row(8,"Shader cache",()=>ShaderCacheText,()=>ShaderCacheClean?Green:White);
  var controllers=Table([1],[-34,1,1,1],true);
  controllers.Padding=new Padding(S(18),S(7),S(18),S(9));
  overview.Put(controllers,0,2);
  var title=Table([-124,1,-138],[1]);
  title.Put(Caption("Controllers",18));
  var summary=Caption("",13,Muted,ContentAlignment.MiddleRight);
  var hub=ActionButton("Controller Hub","hub");
  hub.Margin=new Padding(S(8),0,0,S(2));
  title.Put(summary,1);title.Put(hub,2);controllers.Put(title);
  var rows=new List<(Label slot,Label name,ConnectionDot dot)>();
  for(int i=0;i<3;i++){
   var row=Table([-66,1,-28],[1]);
   var slot=Caption("",13,0x9ddcff,ContentAlignment.MiddleCenter);
   slot.Dock=DockStyle.None;slot.Anchor=AnchorStyles.Left;slot.MinimumSize=slot.MaximumSize=new(52,26);
   var name=Caption("",14);
   var dot=new ConnectionDot();
   row.Put(slot);row.Put(name,1);row.Put(dot,2);
   controllers.Put(row,0,i+1);rows.Add((slot,name,dot));
  }
  string previous=null;
  bindings.Add(()=>{
   SetText(summary,Summary);
   if(previous==PadText)return;
   var pads=PadText.Split(Environment.NewLine,StringSplitOptions.RemoveEmptyEntries);
   for(int i=0;i<rows.Count;i++){
    var row=rows[i];var pad=i<pads.Length?pads[i]:"";
    var parts=pad.Split("   ",2);
    SetText(row.slot,parts[0]);SetText(row.name,parts.Last().Split("  /")[0].Trim());
    if(row.dot.Connected!=(pad!="")){row.dot.Connected=pad!="";row.dot.Invalidate();}Hint(row.name,pad);
    var bg=pad==""?Ink(0x081524):Ink(0x193955);
    if(row.slot.BackColor!=bg)row.slot.BackColor=bg;
    Tint(row.dot,Ink(pad.EndsWith("Missing")?Gold:Green));
   }
   previous=PadText;
  });
  return overview;
 }
 internal static string FolderLabel(string path){
  if(string.IsNullOrWhiteSpace(path))return "";
  var trim=path.TrimEnd(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar);
  if(Path.GetPathRoot(path)?.Length==path.Length)return path;
  var name=Path.GetFileName(trim);
  return name.Length==0?Path.GetPathRoot(path)??path:name;
 }
 Grid Settings(){
  var panel=Table([1],[-34,1,1,1,1,1,1,-40,-42,-36,-42,-36],true);
  panel.Put(Caption("Settings",20));
  var checks=Table([1,1],[1]);panel.Put(checks,0,5);
  var notices=Table([1,1],[1]);panel.Put(notices,0,6);
  void Toggle(int row,string text,string id,Func<bool> value){
   var c=new CheckBox{Name="chk"+char.ToUpperInvariant(id[0])+id[1..],Text=text,Checked=value(),AutoCheck=false,Font=Face(row>=5?14:15),Margin=new Padding(S(3),S(1),S(3),S(1)),
    Dock=DockStyle.Fill,BackColor=Ink(0x081524),UseMnemonic=false};
   bindings.Add(()=>{
    if(c.Checked!=value())c.Checked=value();
    Enable(c,(!InGame&&!Repairing||id is "windows" or "autoshaders" or "notify" or "autoupdate")&&(id is not ("auto" or "lock")||GuardEnabled));
   });
   c.Click+=(_,_)=>Command?.Invoke(id);
   if(row==5)checks.Put(c,id=="windows"?0:1);
   else if(row==6)notices.Put(c,id=="notify"?0:1);
   else panel.Put(c,0,row);
  }
  Toggle(1,"Binding Guard","guard",()=>GuardEnabled);
  Toggle(2,"    Auto-Rebinding","auto",()=>AutoFix);
  Toggle(3,"    Lock Bindings on Mismatch","lock",()=>LockOnMismatch);
  Toggle(4,"Watch launches & controllers","watch",()=>Armed);
  Toggle(5,"Extra process check (2s)","windows",()=>WindowsWatch);
  Toggle(5,"Auto-clear shaders on new build","autoshaders",()=>AutoClearShaders);
  Toggle(6,"Profile change notifications","notify",()=>NotifyChanges);
  Toggle(6,"Auto-check for updates","autoupdate",()=>AutoUpdateCheck);
  var updates=Table([1,-174],[1]);
  var status=Caption("",14,Muted);status.AutoEllipsis=false;
  var check=ActionButton("Check for Updates","update-check");
  updates.Put(status);updates.Put(check,1);
  updates.Margin=new Padding(0,S(2),0,S(4));
  panel.Put(updates,0,7);
  bindings.Add(()=>{
   bool available=!string.IsNullOrEmpty(AvailableUpdateVersion);
   SetText(status,string.IsNullOrEmpty(UpdateStatus)?"Version v"+Release:UpdateStatus);
   SetText(check,available?"Update Now":"Check for Updates");
   string id=available?"update-apply":"update-check";
   if(check.Name!=id)check.Name=id;
   Enable(check,!InGame&&!Repairing&&!Updating&&!CheckingUpdates&&(!available||!Pending));
  });
  var tools=Table([29,31,40],[1]);tools.Margin=new Padding(0,S(4),0,S(4));
  var unlock=ActionButton("Unlock Bindings","unlock");
  var previous=ActionButton("Restore Previous Binds","previous");
  tools.Put(ActionButton("Controller Hub","hub"));tools.Put(unlock,1);tools.Put(previous,2);
  bindings.Add(()=>{Enable(previous,HasPrevious&&!InGame&&!Pending&&!Repairing);Enable(unlock,Locked&&!Repairing);});
  panel.Put(tools,0,8);
  var delivery=Table([1,-174],[1]);
  var transfer=ActionButton("Transfer Settings","transfer");
  delivery.Put(transfer,1);
  bindings.Add(()=>Enable(transfer,CanTransfer&&!InGame&&!Pending&&!Repairing));
  var path=Caption(Cloud?"Cloud sync · "+FolderLabel(Folder):"Cloud sync · Off",14,Muted);
  bindings.Add(()=>{SetText(path,Cloud?"Cloud sync · "+FolderLabel(Folder):"Cloud sync · Off");Hint(path,Folder);});delivery.Put(path);panel.Put(delivery,0,9);
  var actions=Table([1,1,1,1],[1]);
  actions.Put(ActionButton("Cloud Folder","cloud"));
  var off=ActionButton("Disable Sync","off",Cloud);actions.Put(off,1);
  actions.Put(ActionButton("Past Exports","exports"),2);
  var recovery=ActionButton("Recovery","recovery",!InGame);
  actions.Put(recovery,3);
  bindings.Add(()=>{
   Enable(off,Cloud);Enable(recovery,Pending&&!InGame);
  });
  var library=ActionButton("Library Folder","library");
  var location=Table([-136,1],[1]);
  var libraryPath=Caption("",13,Muted,ContentAlignment.MiddleRight);
  libraryPath.Name="libraryPath";
  libraryPath.Margin=new Padding(S(4),0,S(4),S(8));
  library.Margin=new Padding(S(4),0,S(4),S(8));
  location.Put(library);location.Put(libraryPath,1);
  bindings.Add(()=>{
   Enable(library,!InGame&&!Pending&&!Locked);
   var root=string.IsNullOrWhiteSpace(ChannelFolder)?"":Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(ChannelFolder))??ChannelFolder;
   SetText(libraryPath,root);Hint(libraryPath,root);
  });
  panel.Put(location,0,10);
  panel.Put(actions,0,11);return panel;
 }
 Grid Backups(){
  var panel=Table([1],[-38,-30,1,-40],true);
  panel.Put(Caption("Verified backups",20));
  var list=new ListBox{Name="historyList",Dock=DockStyle.Fill,IntegralHeight=false,BackColor=Ink(0x102035),ForeColor=Ink(White),
   Font=Face(13),BorderStyle=BorderStyle.None,Margin=new Padding(4,6,4,14)};
  var labels=Table([-216,1,-96],[1]);
  labels.Margin=new Padding(S(14),0,S(14),0);
  labels.Put(Caption("Saved locally",13,Muted));
  labels.Put(Caption("Snapshot",13,Muted),1);
  labels.Put(Caption("Size",13,Muted,ContentAlignment.MiddleRight),2);
  panel.Put(labels,0,1);
  list.Margin=new Padding(S(4),0,S(4),S(14));
  list.DrawMode=DrawMode.OwnerDrawFixed;
  list.ItemHeight=S(32);
  panel.Put(list,0,2);
  var actions=Table([1,1,1,1],[1]);
  var restore=ActionButton("Restore","file");
  restore.Tag=list;actions.Put(restore);
  var save=ActionButton("Save","save");
  actions.Put(save,1);
  string[] displayed=null;
  list.DrawItem+=(_,e)=>{
   if(e.Index<0||displayed==null)return;
   bool selected=(e.State&DrawItemState.Selected)!=0;
   using var fill=new SolidBrush(Ink(selected?0x194569:e.Index%2==0?0x102035:0x0d1d31));
   e.Graphics.FillRectangle(fill,e.Bounds);
   var bounds=Rectangle.Inflate(e.Bounds,-S(10),0);
   void Cell(string value,int x,int width,int color,bool right=false){
    var area=new Rectangle(bounds.Left+x,bounds.Top,Math.Max(1,width),bounds.Height);
    TextRenderer.DrawText(e.Graphics,value,e.Font,area,Ink(color),TextFormatFlags.SingleLine|TextFormatFlags.NoPrefix|
     TextFormatFlags.VerticalCenter|TextFormatFlags.EndEllipsis|(right?TextFormatFlags.Right:TextFormatFlags.Left));
   }
   if(displayed.Length==0){Cell("No verified snapshots yet",0,bounds.Width,Muted);return;}
   if(e.Index>=displayed.Length)return;
   var parts=displayed[e.Index].Split('|');
   Cell(parts[1],0,S(212),selected?White:Muted);
   Cell(parts[2],S(216),bounds.Width-S(296),White);
   Cell(parts[3],bounds.Width-S(76),S(76),0x9bd6fa,true);
  };
  list.SelectedIndexChanged+=(_,_)=>{
   if(list.SelectedIndex>=0&&list.SelectedIndex<displayed.Length){
    var item=displayed[list.SelectedIndex].Split('|');
    SelectedBackup=item[0];Hint(list,item[2]);
   }
  };
  bindings.Add(()=>{
   Enable(restore,history.Length>0&&!InGame&&!Pending);Enable(save,!Pending);
   if(displayed!=null&&displayed.SequenceEqual(history))return;
   list.BeginUpdate();
   try{
    displayed=history;
    var selection=SelectedBackup;
    list.Items.Clear();
    if(history.Length==0){
     SelectedBackup=null;list.Items.Add("No verified snapshots yet");
    }else{
     foreach(var file in history)list.Items.Add(file[(file.IndexOf('|')+1)..].Replace("|","       "));
     list.SelectedIndex=Math.Max(0,Array.FindIndex(history,x=>x.Split('|')[0]==selection));
    }
   }finally{list.EndUpdate();}
  });
  var browse=ActionButton("Browse…","browse");
  bindings.Add(()=>Enable(browse,!InGame&&!Pending));
  actions.Put(browse,2);actions.Put(ActionButton("Open Folder","folder"),3);
  panel.Put(actions,0,3);return panel;
 }
 sealed class PageHost:Panel {
  protected override void OnPaintBackground(PaintEventArgs e){}
  protected override void OnPaint(PaintEventArgs e){PaintSurface(this,e.Graphics);base.OnPaint(e);}
  internal PageHost(){SetStyle(Painting,true);DoubleBuffered=true;Dock=DockStyle.Fill;Margin=Padding.Empty;BackColor=Ink(0x081524);}
 }
 Grid Workspace(){
  var center=Table([1],[-42,-12,1]);
  var tabs=Table([-96,-92,-90,1],[1]);
  center.Put(tabs);
  void Tab(int index,string text,int column){
   var button=Hud("tab"+text,text,"tab",()=>Navigate(index));
   bindings.Add(()=>button.UpdateMode(Page==index?1:0));
   tabs.Put(button,column);
  }
  Tab(0,"Overview",0);Tab(2,"Backups",1);Tab(1,"Settings",2);
  var heading=Caption("",14,Muted,ContentAlignment.MiddleRight);
  tabs.Put(heading,3);
  var host=new PageHost{Name="pages"};
  center.Put(host,0,2);
  var pages=new[]{Overview(),Settings(),Backups()};
  for(int i=0;i<pages.Length;i++){
   pages[i].Name="page"+i;pages[i].Visible=i==Page;host.Controls.Add(pages[i]);
  }
  int current=Page;
  bindings.Add(()=>{
   SetText(heading,"Star Citizen  ·  "+Channel);
   if(current==Page)return;
   host.SuspendLayout();
   try{pages[current].Visible=false;pages[Page].Visible=true;current=Page;}
   finally{host.ResumeLayout(true);}
  });
  return center;
 }
 void BuildView(){
  var root=Table([1],[-46,1]);
  Padding=new Padding(S(6));
  root.Put(Header());
  var layout=Table([-216,-16,1,-16,-96],[1]);
  layout.Padding=new Padding(S(14),S(14),S(14),S(14));
  layout.Put(Rail());layout.Put(Workspace(),2);layout.Put(Actions(),4);
  root.Put(layout,0,1);Controls.Add(root);
 }
 public void Render(){
  if(Controls.Count==0){
   var dpi=PreviewDpi??CurrentDpi;
   var initial=ClientSize;
   metrics.BeginDesign();
   BuildView();
   metrics.Capture(this);
   metrics.Apply(this,dpi,()=>ClientSize=initial);
  }
  foreach(var update in bindings)update();
 }
 public void RenderToPng(string path,Size? size=null){
  if(Visible)throw new InvalidOperationException("Offscreen rendering requires a hidden dashboard.");
  ShowInTaskbar=false;
  CreateControl();_=Handle;
  Render();
  if(size.HasValue){
   metrics.Apply(this,PreviewDpi??CurrentDpi,()=>{
    MinimumSize=Smaller(new Size(S(980),S(600)),size.Value);
    ClientSize=size.Value;
   });
  }
  HiddenRender.Save(this,path,clientOnly:true);
 }
 protected override void Dispose(bool disposing){
  if(disposing&&!IsDisposed){
   bindings.Clear();
   foreach(var box in Controls.Find("brand",true).OfType<PictureBox>())box.Image?.Dispose();
   tips.Dispose();backdrop?.Dispose();Space?.Dispose();

  }
  base.Dispose(disposing);
  if(disposing)metrics.Dispose();
 }
}

public sealed class KeeperMenuRenderer : ToolStripProfessionalRenderer {
 public KeeperMenuRenderer(){RoundedEdges=false;}
 protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e){e.Graphics.Clear(Color.FromArgb(16,26,41));}
 protected override void OnRenderImageMargin(ToolStripRenderEventArgs e){}
 protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e){
  var r=e.ToolStrip.ClientRectangle;
  using(var p=new Pen(Color.FromArgb(49,68,89)))e.Graphics.DrawRectangle(p,0,0,r.Width-1,r.Height-1);
 }
 protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e){
  e.TextColor=!e.Item.Enabled?Color.SlateGray:e.Item.Selected?Color.White:Color.AliceBlue;
  base.OnRenderItemText(e);
 }
 protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e){
  if(e.Item.Selected&&e.Item.Enabled){
   e.Graphics.SmoothingMode=SmoothingMode.AntiAlias;
   using var brush=new SolidBrush(Color.FromArgb(33,59,88));e.Graphics.FillRectangle(brush,4,1,e.Item.Width-6,e.Item.Height-2);
  }
 }
 protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e){
  e.Graphics.SmoothingMode=SmoothingMode.AntiAlias;
  using var pen=new Pen(Color.Aquamarine,2);
  int y=e.Item.Height/2;e.Graphics.DrawLines(pen,new Point[]{new(5,y),new(9,y+4),new(17,y-4)});
 }
}


