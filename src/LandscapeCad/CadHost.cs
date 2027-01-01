using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Runtime;
using LandscapeCad.Compatibility;

namespace CadPlugins.LandscapeCad
{
    internal static class CadHost
    {
        internal static readonly Version Release=typeof(Database).Assembly.GetName().Version;
        internal static readonly string Year=HostCatalog.Year(Release);
        internal static readonly string DirectoryName=Path.GetDirectoryName(typeof(Database).Assembly.Location);
        internal static readonly string ProcessName=CurrentProcess();
        internal static bool Console => ProcessName.Equals("accoreconsole",StringComparison.OrdinalIgnoreCase);
        internal static string ConsolePath => Path.Combine(DirectoryName,"accoreconsole.exe");
        internal static string StyleEditor => Path.Combine(DirectoryName,"styexe.exe");
        internal static string StyleRoot => HostCatalog.StyleRoot(Release,
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData));
        internal static string ProfileKey => HostCatalog.ProfileKey(Release);
        internal static bool SvgCandidate => HostCatalog.SvgCandidate(Release);
        internal static string ToolFolder => Path.Combine(Path.GetDirectoryName(typeof(CadHost).Assembly.Location),"H2C");
        internal static string ImeFile => Release.Major==23?"CAD_AutoIME_2020.dll":
            Release.Major==24?"CAD_AutoIME_2021-2024.dll":"CAD_AutoIME_2025-2026.dll";

        private static string CurrentProcess()
        {
            using(var process=Process.GetCurrentProcess()) return process.ProcessName;
        }

        // Bind the exact decorated x64 signature only inside the already loaded host.
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode)]
        private static extern IntPtr GetModuleHandle(string module);
        [DllImport("kernel32.dll",CharSet=CharSet.Ansi,ExactSpelling=true)]
        private static extern IntPtr GetProcAddress(IntPtr module,string symbol);

        // CAdUiDockControlBar stores vertical docking dimensions independently of
        // the floating window. Preserve cy (shared stacks) and use only the host DLL.
        [StructLayout(LayoutKind.Sequential)]
        private struct DockSize { public int Width,Height; }
        [UnmanagedFunctionPointer(CallingConvention.ThisCall)]
        private delegate IntPtr GetDockSize(IntPtr bar);
        [UnmanagedFunctionPointer(CallingConvention.ThisCall)]
        private delegate void SetDockSize(IntPtr bar,ref DockSize size);

        internal static bool SetVerticalDockWidth(Autodesk.AutoCAD.Windows.PaletteSet host,int width)
        {
            if(Console || Year==null || !Environment.Is64BitProcess || width<=0) return false;
            var module=GetModuleHandle("adui"+Release.Major+".dll");
            if(module==IntPtr.Zero)return false;
            var get=GetProcAddress(module,"?GetVertDockSize@CAdUiDockControlBar@@QEAAAEBVCSize@@XZ");
            var set=GetProcAddress(module,"?SetVertDockSize@CAdUiDockControlBar@@QEAAXAEBVCSize@@@Z");
            if(get==IntPtr.Zero || set==IntPtr.Zero || host.UnmanagedObject==IntPtr.Zero)return false;
            var address=Marshal.GetDelegateForFunctionPointer<GetDockSize>(get)(host.UnmanagedObject);
            if(address==IntPtr.Zero)return false;
            var size=Marshal.PtrToStructure<DockSize>(address);
            if(size.Width==width)return true;
            size.Width=width;
            Marshal.GetDelegateForFunctionPointer<SetDockSize>(set)(host.UnmanagedObject,ref size);
            host.RecalculateDockSiteLayout();
            return true;
        }

        [UnmanagedFunctionPointer(CallingConvention.Cdecl,CharSet=CharSet.Unicode)]
        private delegate int ArrowLookup(string name,out IntPtr id,IntPtr database);
        private static readonly Lazy<ArrowLookup> Lookup=new Lazy<ArrowLookup>(()=>
        {
            if(Year==null || !Environment.Is64BitProcess) return null;
            var module=GetModuleHandle("acdb"+Release.Major+".dll");
            if(module==IntPtr.Zero) return null;
            var address=GetProcAddress(module,"?getArrowId@AcDmUtil@@YA?AW4ErrorStatus@Acad@@PEB_WAEAVAcDbObjectId@@PEAVAcDbDatabase@@@Z");
            return address==IntPtr.Zero?null:Marshal.GetDelegateForFunctionPointer<ArrowLookup>(address);
        });

        internal static ObjectId Arrow(Database db,string name)
        {
            if(Lookup.Value==null)
                throw new NotSupportedException("当前 CAD 版本尚未适配标准标注箭头。");
            if(Lookup.Value(name,out var id,db.UnmanagedObject)!=0 || id==IntPtr.Zero)
                throw new InvalidOperationException("无法创建标注箭头样式 "+name+"。");
            return new ObjectId(id);
        }
    }

    public sealed partial class Commands
    {
        [CommandMethod("LANDCAD_HOSTINFO",CommandFlags.Modal)]
        public void ShowHostInfo() => Run((doc,db,ed)=>
        {
            var assembly=typeof(Commands).Assembly;
            var kernel=TangentKernel.Current;
            ed.WriteMessage("\nLandscapeCad {0}  ·  AutoCAD {1}  R{2}  ·  {3}  ·  {4} 位",
                assembly.GetName().Version,CadHost.Year??"未知",CadHost.Release.ToString(2),CadHost.ProcessName,IntPtr.Size*8);
            ed.WriteMessage("\n宿主目录  "+CadHost.DirectoryName+"\n插件目录  "+Path.GetDirectoryName(assembly.Location));
            ed.WriteMessage("\n运行时  "+RuntimeInformation.FrameworkDescription);
            var target=Array.Find(assembly.GetReferencedAssemblies(),a=>string.Equals(a.Name,"AcDbMgd",StringComparison.OrdinalIgnoreCase));
            if(target!=null) ed.WriteMessage("\n编译引用  AcDbMgd "+target.Version+
                (target.Version.Major==CadHost.Release.Major && target.Version.Minor<=CadHost.Release.Minor
                    ?"，同系列兼容引用":"，与当前宿主版本不同，请换用对应构建"));
            ed.WriteMessage("\n天正  "+kernel.Status);
            if(kernel.Product!=null) ed.WriteMessage("\n天正核心 SHA-256  "+kernel.Hash);
            ed.WriteMessage("\n出图比例  "+(kernel.Read(1).HasValue?"可读取天正比例，写回需单独验证":"本图独立设置"));
            ed.WriteMessage("\n核心控制台  "+(File.Exists(CadHost.ConsolePath)?"已找到":"未找到"));
            foreach(var file in new[]{"tools.lsp","H2Slope.dll",CadHost.ImeFile,"SvgImport.dll"})
                ed.WriteMessage("\n"+file+"  "+(file=="SvgImport.dll" && !CadHost.SvgCandidate ? "当前宿主不适用" :
                    File.Exists(Path.Combine(CadHost.ToolFolder,file))?"文件存在":"缺少文件"));
        },false);
    }
}
