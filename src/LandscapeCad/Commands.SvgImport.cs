using System;
using System.IO;
using System.Linq;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Runtime;
using Forms = System.Windows.Forms;
using CadApp = Autodesk.AutoCAD.ApplicationServices.Application;

namespace CadPlugins.LandscapeCad
{
    public sealed partial class Commands
    {
        private sealed class SvgOwner : Forms.IWin32Window
        {
            public IntPtr Handle => CadApp.MainWindow.Handle;
        }

        [CommandMethod("LANDCAD_SVGIMPORT",CommandFlags.Modal)]
        public void ImportSvgFile() => Run((doc,db,ed)=>
        {
            if(!CadHost.SvgCandidate)
                throw new NotSupportedException("未识别当前 CAD 版本，请检查 SVG 导入组件。");
            string file;
            if(CadHost.Console)
            {
                var result=ed.GetString(new PromptStringOptions("\n请输入 SVG 文件路径："){AllowSpaces=true});
                if(result.Status!=PromptStatus.OK) return;
                file=Path.GetFullPath(result.StringResult.Trim().Trim('"'));
            }
            else
            {
                // The desktop picker must also work with FILEDIA=0 and from a palette.
                using(var picker=new Forms.OpenFileDialog {
                    Title="选择要导入的 SVG 文件",Filter="SVG 矢量图形 (*.svg)|*.svg",
                    DefaultExt="svg",CheckFileExists=true,RestoreDirectory=true,
                    AutoUpgradeEnabled=true,Multiselect=false })
                {
                    if(picker.ShowDialog(new SvgOwner())!=Forms.DialogResult.OK) return;
                    file=picker.FileName;
                }
            }
            if(!File.Exists(file) || !string.Equals(Path.GetExtension(file),".svg",StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("请选择存在的 SVG 文件。");
            var dll=Path.Combine(CadHost.ToolFolder,"SvgImport.dll");
            if(!File.Exists(dll)) throw new FileNotFoundException("未找到 H2C 目录中的 SvgImport.dll，请保留完整插件目录。");
            if(!AppDomain.CurrentDomain.GetAssemblies().Any(a=>a.GetName().Name.Equals("SvgImport",StringComparison.OrdinalIgnoreCase)))
                ed.Command("_.NETLOAD",dll);
            var point=ed.GetPoint("\n请指定 SVG 图块的插入点：");
            if(point.Status!=PromptStatus.OK) return;
            // Pass arguments as typed CAD values so spaces and punctuation stay in the filename.
            ed.Command("_SVGIMPORT",file,point.Value);
        },false);
    }
}
