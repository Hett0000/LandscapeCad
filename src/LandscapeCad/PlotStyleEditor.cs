using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using Autodesk.AutoCAD.DatabaseServices;
using Acad=Autodesk.AutoCAD.ApplicationServices.Application;
using Cad=Autodesk.AutoCAD.ApplicationServices.Core.Application;

namespace CadPlugins.LandscapeCad
{
    internal static class PlotStyleEditor
    {
        internal static string Executable=>CadHost.StyleEditor;

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        static string DesktopStyleFolder()
        {
            dynamic preferences=Acad.Preferences;
            string paths=preferences.Files.PrinterStyleSheetPath;
            foreach(var part in paths.Split(';')){
                var dir=Environment.ExpandEnvironmentVariables(part.Trim().Trim('"'));
                if(Directory.Exists(dir))return dir;
            }
            return null;
        }
        internal static string StyleFolder()
        {
            // Keep desktop-only AutoCAD COM references out of the Core Console method body.
            using(var host=Process.GetCurrentProcess()){
                if(host.ProcessName.Equals("acad",StringComparison.OrdinalIgnoreCase)){
                    try{return DesktopStyleFolder();}
                    catch(Exception ex){System.Diagnostics.Trace.WriteLine(ex.Message);}
                }
            }
            var root=CadHost.StyleRoot;
            return Directory.Exists(root)?Directory.GetDirectories(root).Select(d=>Path.Combine(d,"Plotters","Plot Styles")).FirstOrDefault(Directory.Exists):null;
        }

        internal static string Resolve(string name,string dir)
        {
            if(string.IsNullOrEmpty(name)||name==PrintPage.DrawingStyle)return null;
            if(File.Exists(name)&&Path.IsPathRooted(name))return name;
            if(dir!=null){
                var file=Path.Combine(dir,Path.GetFileName(name));
                if(File.Exists(file))return file;
            }
            try{
                var file=HostApplicationServices.Current.FindFile(name,Cad.DocumentManager.MdiActiveDocument.Database,FindFileHint.Default);
                if(File.Exists(file))return file;
            }catch(Autodesk.AutoCAD.Runtime.Exception){}
            return null;
        }
        internal static void Open(IWin32Window owner,string style)
        {
            if(!File.Exists(Executable))throw new FileNotFoundException("未找到当前 AutoCAD 的打印样式表编辑器。",Executable);
            var folder=StyleFolder();
            var path=Resolve(style,folder);
            if(path==null){
                using(var dialog=new OpenFileDialog{Title="选择要编辑的打印样式表",InitialDirectory=folder??"",
                    Filter="打印样式表 (*.ctb;*.stb)|*.ctb;*.stb",RestoreDirectory=true,CheckFileExists=true}){
                    if(dialog.ShowDialog(owner)!=DialogResult.OK)return;
                    path=dialog.FileName;
                }
            }
            if(!new[]{".ctb",".stb"}.Contains(Path.GetExtension(path),StringComparer.OrdinalIgnoreCase))
                throw new InvalidOperationException("请选择 CTB 或 STB 打印样式表。");
            using(Process.Start(new ProcessStartInfo(Executable,"\""+path+"\""){UseShellExecute=false})){}
        }
    }
}
