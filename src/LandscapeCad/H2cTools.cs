using System;
using System.Collections.Generic;
using System.IO;

namespace CadPlugins.LandscapeCad
{
    internal static class H2cTools
    {
        private static readonly Dictionary<string,string> Descriptions = new Dictionary<string,string>
        {
            ["QLAY"]="QQ · 穿透图块控制点中元素的图层，或按 R 恢复上一图层状态",
            ["BB"]="按当前 UCS 的包围盒中心快速建块",
            ["MBU"]="把所选同名块改成独立的块定义",
            ["SVGIMPORT"]="选择 SVG 文件导入当前图纸",
            ["H2SLOPE"]="选择两个天正标高，生成关联坡度标注",
            ["H2SPEDIT"]="编辑坡度标注的样式、显示值或端点",
            ["H2SPMOVE"]="移动关联坡度标注",
            ["H2SPSET"]="设置模型单位、标高基准和坡度样式",
            ["H2SPSCALE"]="对所选坡度标注应用天正当前出图比例",
            ["H2SPCHECK"]="检查模型中的坡度标注，定位失联项、重选标高或批量更新",
            ["H2SPDETACH"]="解除标高关联，将坡度转为普通属性块",
            ["IMESTATUS"]="查看输入法自动切换状态、最近错误和诊断日志",
            ["IMEON"]="开启输入法自动切换并保存开关",
            ["IMEOFF"]="关闭输入法自动切换并保存开关",
            ["IMEDEBUG"]="开启或关闭输入法诊断日志",
            ["H2CKEY"]="管理 H2C 六个模块的命令缩写、查看诊断"
        };

        internal static string Hint(string command,string fallback) =>
            Descriptions.TryGetValue(command,out var hint)?hint:fallback;

        // Same profile keys as h2c:alias-env-key. Reading settings must not load the tools.
        internal static Dictionary<string,string> ModuleAliases()
        {
            var aliases=new Dictionary<string,string>();
            foreach(var item in new[]{("BB","QUICK_BLOCK"),("MBU","MAKE_BLOCK_UNIQUE"),("QLAY","QUICK_LAYER"),
                ("SVGIMPORT","SVG_IMPORT"),("H2SLOPE","H2_SLOPE"),("IMESTATUS","AUTO_IME")})
            {
                try
                {
                    var value=Autodesk.AutoCAD.DatabaseServices.HostApplicationServices.Current
                        .GetEnvironmentVariable("H2C_CAD_H_ALIAS_"+item.Item2);
                    if(!string.IsNullOrWhiteSpace(value) && !string.Equals(value,"QQ",StringComparison.OrdinalIgnoreCase))
                        aliases[item.Item1]=value;
                }
                catch(Autodesk.AutoCAD.Runtime.Exception) { }
            }
            return aliases;
        }

        // AutoLISP state belongs to a drawing. Resolve beside the loaded DLL, not
        // from a drawing's search path or a previous H2C installation.
        internal static string Input(string command)
        {
            if(command=="QLAY")return "LANDCAD_LAYERCONTROL\n";
            if(command=="BB")return "LANDCAD_QUICKBLOCK\n";
            if(command=="SVGIMPORT")return "LANDCAD_SVGIMPORT\n";
            if(!Descriptions.ContainsKey(command))return command+"\n";
            var root=CadHost.ToolFolder;
            if(!File.Exists(Path.Combine(root,"tools.lsp")))
                throw new FileNotFoundException("找不到 H2C 工具，请保留完整的插件目录。"+root);
            return "(progn (setq lsht:dir \""+root.Replace('\\','/')+
                "/\") (if (not lsht:ready) (load (strcat lsht:dir \"tools.lsp\"))) (lsht:run \""+
                command+"\"))\n"+(command=="IMESTATUS"?"LSIMEPANEL\n":"");
        }
    }
}
