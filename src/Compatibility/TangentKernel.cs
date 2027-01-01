using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Autodesk.AutoCAD.DatabaseServices;

namespace LandscapeCad.Compatibility
{
    // Never load ARX files ourselves. Bind only the currently loaded, known x64 build.
    internal sealed class TangentKernel
    {
        [DllImport("kernel32.dll", CharSet=CharSet.Unicode)]
        private static extern IntPtr GetModuleHandle(string name);
        [DllImport("kernel32.dll", CharSet=CharSet.Unicode)]
        private static extern int GetModuleFileName(IntPtr module,StringBuilder path,int size);
        [DllImport("kernel32.dll", CharSet=CharSet.Ansi,ExactSpelling=true)]
        private static extern IntPtr GetProcAddress(IntPtr module,string name);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate double ReadPlotFactor();

        private static TangentKernel cached;
        private readonly IntPtr module;
        private readonly ReadPlotFactor getter;
        internal readonly string Product;
        internal readonly string Hash;
        internal readonly string Status;
        internal bool CanReadScale => getter!=null;
        internal bool Loaded => module!=IntPtr.Zero;

        internal static TangentKernel Current
        {
            get
            {
                // Called on CAD's main thread, including the idle loop. Hash once per loaded module.
                var handle=GetModuleHandle("tch_kernal.arx");
                if(cached==null || cached.module!=handle) cached=new TangentKernel(handle);
                return cached;
            }
        }

        private TangentKernel(IntPtr handle)
        {
            module=handle;
            if(!Loaded){Status="未加载天正核心";return;}
            try
            {
                var path=new StringBuilder(32768);
                int length=GetModuleFileName(handle,path,path.Capacity);
                if(length==0 || length>=path.Capacity) { Status="无法确定天正核心路径";return; }
                using(var file=File.OpenRead(path.ToString()))
                using(var sha=SHA256.Create())
                    Hash=BitConverter.ToString(sha.ComputeHash(file)).Replace("-","");
                if(Environment.Is64BitProcess)
                    Product=HostCatalog.Tangent(typeof(Database).Assembly.GetName().Version.Major,Hash);
                if(Product==null){ Status="天正核心构建尚未适配，SHA-256 "+Hash;return; }
                getter=Export<ReadPlotFactor>("?DocGetPScale@@YANXZ");
                Status=Product+(CanReadScale?"，已匹配比例接口":"，缺少比例接口");
            }
            catch(Exception ex) when(ex is IOException || ex is UnauthorizedAccessException ||
                ex is System.Security.SecurityException || ex is CryptographicException)
            {
                Status="无法核对天正核心，"+ex.Message;
            }
        }

        internal T Export<T>(string name) where T:class
        {
            if(Product==null) return null;
            var address=GetProcAddress(module,name);
            return address==IntPtr.Zero ? null : (T)(object)Marshal.GetDelegateForFunctionPointer(address,typeof(T));
        }

        internal double? Read(double mmPerUnit) => HostCatalog.Scale(getter?.Invoke() ?? 0,mmPerUnit);
    }
}
