using System;
using System.Runtime.InteropServices;
using System.Collections.Generic;
public class KeeperPads {
 static readonly System.Text.RegularExpressions.Regex slot=new System.Text.RegularExpressions.Regex(@"\bjs(\d+)_",System.Text.RegularExpressions.RegexOptions.IgnoreCase);
 public static int Remap(System.Xml.XmlDocument doc,System.Collections.IDictionary change){
  int edits=0;
  foreach(System.Xml.XmlNode attr in doc.SelectNodes("//rebind/@input")){
   string value=slot.Replace(attr.Value,delegate(System.Text.RegularExpressions.Match m){
    int n=Int32.Parse(m.Groups[1].Value);
    return change.Contains(n) ? "js"+change[n]+"_" : m.Value;
   });
   if(value!=attr.Value){attr.Value=value; edits++;}
  }
  return edits;
 }
 [StructLayout(LayoutKind.Sequential)] struct RawDevice {public IntPtr handle; public uint type;}
 [DllImport("user32.dll")] static extern uint GetRawInputDeviceList([Out] RawDevice[] devices,ref uint count,uint size);
 public static string Hardware(){
  uint n=0,size=(uint)Marshal.SizeOf(typeof(RawDevice));
  if(GetRawInputDeviceList(null,ref n,size)!=0 || n==0 || n>4096) throw new InvalidOperationException("Device inventory unavailable");
  RawDevice[] devices=new RawDevice[n];
  if(GetRawInputDeviceList(devices,ref n,size)!=devices.Length) throw new InvalidOperationException("Device inventory changed");
  var ids=new List<string>();
  foreach(RawDevice d in devices) ids.Add(d.type+"/"+d.handle.ToInt64());
  ids.Sort(StringComparer.Ordinal);return String.Join(",",ids.ToArray());
 }
 [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
 public struct Device {
  public uint size; public Guid instance,product; public uint type;
  [MarshalAs(UnmanagedType.ByValTStr,SizeConst=260)] public string name;
  [MarshalAs(UnmanagedType.ByValTStr,SizeConst=260)] public string model;
  public Guid ff; public ushort page,usage;
 }
 public delegate int Callback(ref Device device,IntPtr context);
 [ComImport,Guid("BF798031-483A-4DA2-AA99-5D64ED369700"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
 interface DI { void CreateDevice(); void EnumDevices(uint kind,[MarshalAs(UnmanagedType.FunctionPtr)] Callback cb,IntPtr context,uint flags); }
 [DllImport("kernel32.dll")] static extern IntPtr GetModuleHandle(string name);
 [DllImport("dinput8.dll",PreserveSig=false)] static extern void DirectInput8Create(IntPtr module,uint version,ref Guid iid,[MarshalAs(UnmanagedType.Interface)] out DI di,IntPtr outer);
 public static Device[] Devices(){
  var list=new List<Device>(); DI di; Guid id=typeof(DI).GUID;
  DirectInput8Create(GetModuleHandle(null),0x800,ref id,out di,IntPtr.Zero);
  try{di.EnumDevices(4,delegate(ref Device d,IntPtr ctx){list.Add(d);return 1;},IntPtr.Zero,1);}
  finally{Marshal.ReleaseComObject(di);}
  return list.ToArray();
 }
}
internal static class DeviceGeneration {
 static long value;
 public static long Current=>Interlocked.Read(ref value);
 public static void Changed()=>Interlocked.Increment(ref value);
}
