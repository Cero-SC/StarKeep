using System.Runtime.InteropServices;

// Capture authored 96-DPI values once. Never scale the previous monitor's rounded pixels.
internal sealed class DpiLayout : IDisposable {
 [StructLayout(LayoutKind.Sequential)]
 struct NativeRect { public int Left, Top, Right, Bottom; }

 // Consume WM_DPICHANGED before WinForms can scale child fonts a second time.
 internal bool HandleDpiMessage(ref Message m,Action<int,Rectangle> apply){
  if(m.Msg!=0x02E0)return false;
  if(!Applying){
   int dpi=(int)((long)m.WParam&0xFFFF);
   if(dpi>0){
    var r=Marshal.PtrToStructure<NativeRect>(m.LParam);
    apply(dpi,Rectangle.FromLTRB(r.Left,r.Top,r.Right,r.Bottom));
   }
  }
  m.Result=IntPtr.Zero;
  return true;
 }

 readonly List<Control> containers=new();
 readonly List<Action> metrics=new();
 readonly Dictionary<(int size,bool bold),Font> fonts=new();
 internal int CurrentDpi {get;private set;}=96;
 internal bool Applying {get;private set;}
 internal void BeginDesign()=>CurrentDpi=96;
 internal int S(int dip)=>(int)Math.Round(dip*(CurrentDpi/96.0));
 Padding Scale(Padding p)=>new(S(p.Left),S(p.Top),S(p.Right),S(p.Bottom));
 internal Font Face(int size,bool bold){
  if(!fonts.TryGetValue((size,bold),out var f))
   fonts[(size,bold)]=f=new Font(bold?"Segoe UI Semibold":"Segoe UI",S(size),GraphicsUnit.Pixel);
  return f;
 }
 internal void Capture(Control root,bool fixedPositions=false){
  if(root.HasChildren)containers.Add(root);
  var padding=root.Padding;
  metrics.Add(()=>root.Padding=Scale(padding));
  if(root is TableLayoutPanel table){
   foreach(ColumnStyle col in table.ColumnStyles){
    if(col.SizeType!=SizeType.Absolute)continue;
    int width=(int)col.Width;
    metrics.Add(()=>col.Width=S(width));
   }
   foreach(RowStyle row in table.RowStyles){
    if(row.SizeType!=SizeType.Absolute)continue;
    int height=(int)row.Height;
    metrics.Add(()=>row.Height=S(height));
   }
  }
  foreach(Control child in root.Controls){
   var margin=child.Margin;
   metrics.Add(()=>child.Margin=Scale(margin));
   if(child.Font.Unit==GraphicsUnit.Pixel){
    int size=(int)child.Font.Size;
    bool bold=child.Font.Name=="Segoe UI Semibold";
    metrics.Add(()=>child.Font=Face(size,bold));
   }
   if(fixedPositions){
    var b=child.Bounds;
    metrics.Add(()=>child.SetBounds(S(b.X),S(b.Y),S(b.Width),S(b.Height)));
   }else if(child.Dock==DockStyle.None){
    var size=child.MinimumSize;
    metrics.Add(()=>child.MinimumSize=child.MaximumSize=new(S(size.Width),S(size.Height)));
   }
   if(child is ListBox list){
    int height=list.ItemHeight;
    metrics.Add(()=>list.ItemHeight=S(height));
   }
   Capture(child,fixedPositions);
  }
 }
 static void EnsureChildHandles(Control parent){
  foreach(Control child in parent.Controls){
   _=child.Handle;
   EnsureChildHandles(child);
  }
 }
 internal void Apply(Form form,int dpi,Action resize){
  ArgumentOutOfRangeException.ThrowIfNegativeOrZero(dpi);
  Applying=true;
  try{
   ApplyCore(form,dpi,resize);
  }finally{
   Applying=false;
  }
 }
 void ApplyCore(Form form,int dpi,Action resize){
  form.SuspendLayout();
  foreach(var c in containers)if(c!=form)c.SuspendLayout();
  try{
   // PerMonitorV2 can rescale fonts on first handle creation. Apply pixel metrics afterward.
   if(form.IsHandleCreated)EnsureChildHandles(form);
   CurrentDpi=dpi;
   resize();
   var old=fonts.Where(pair=>pair.Value.Size!=S(pair.Key.size)).ToArray();
   foreach(var pair in old)fonts.Remove(pair.Key);
   foreach(var set in metrics)set();
   foreach(var pair in old)pair.Value.Dispose();
  }finally{
   form.ResumeLayout(true);
   foreach(var c in containers)if(c!=form)c.ResumeLayout(true);
  }
  form.PerformLayout();
  form.Invalidate(true);
  if(form.IsHandleCreated&&form.Visible)form.Update();
 }
 public void Dispose(){
  containers.Clear();
  metrics.Clear();
  foreach(var font in fonts.Values)font.Dispose();
  fonts.Clear();
 }
}
