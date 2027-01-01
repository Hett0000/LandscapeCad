using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Autodesk.AutoCAD.PlottingServices;
using Cad=Autodesk.AutoCAD.ApplicationServices.Core.Application;

namespace CadPlugins.LandscapeCad
{
    // Use the installed Autodesk PDF driver. PC3/PMP are created once per CAD profile.
    internal static class LandscapePlotter
    {
        internal const string Device="LandscapeCad PDF.pc3";
        const string Pmp="LandscapeCad PDF.pmp";
        const string Stock="DWG To PDF.pc3";
        static string Find(string name){
            foreach(PlotConfigInfo entry in PlotConfigManager.Devices)
                if(string.Equals(entry.DeviceName,name,StringComparison.OrdinalIgnoreCase)&&File.Exists(entry.FullPath))return entry.FullPath;
            return null;
        }
        static void Create(string path,string content){
            // Never expose a partial file to another CAD process or replace a user's profile.
            string temporary=path+"."+Guid.NewGuid().ToString("N")+".tmp";
            try{
                PlotQualityProfile.WriteProfile(temporary,content);
                try{File.Move(temporary,path);}
                catch(IOException) when(File.Exists(path)){}
            }finally{File.Delete(temporary);}
        }
        internal static List<SheetPrinter.Paper> Load(){
            var existing=Find(Device);
            var dir=Path.GetDirectoryName(existing??Find(Stock)??throw new InvalidOperationException("未找到 CAD 的 PDF 绘图仪目录"));
            string pmp=Path.Combine(dir,"PMP Files",Pmp);
            string pc3=Path.Combine(dir,Device);
            if(!File.Exists(pc3)||!File.Exists(pmp)){
                var factory=Path.Combine(Path.GetDirectoryName(typeof(Cad).Assembly.Location),"UserDataCache","Plotters",Stock);
                var profile=PlotQualityProfile.ReadProfile(File.Exists(factory)?factory:Find(Stock));
                if(profile==null||!profile.Contains("canonical_model_name=\"pdf"))throw new InvalidDataException("无法读取 CAD 的 PDF 绘图仪模板");
                profile=Regex.Replace(profile.Replace("\r\n","\n"),@"(?m)^ user_defined_model_pathname=.*"," user_defined_model_pathname=\""+Pmp)
                    .Replace("show_custom_first=FALSE","show_custom_first=TRUE")
                    .Replace("name=\"View_New_File\n  value=TRUE","name=\"View_New_File\n  value=FALSE");
                Directory.CreateDirectory(Path.GetDirectoryName(pmp));
                Create(pmp,MediaModel(profile.Substring(0,profile.IndexOf("\n}",StringComparison.Ordinal)+2)));
                Create(pc3,profile);
                PlotQualityProfile.RefreshProfiles();
            }
            else if(existing==null)PlotQualityProfile.RefreshProfiles();
            var media=SheetPrinter.Media(Device,true);
            if(!media.Any(m=>m.Name=="LS_A1+0.25"))
                throw new InvalidOperationException("未加载 LandscapeCad PDF.pmp 加长图幅，请检查 CAD 打印机说明文件搜索路径");
            return media;
        }
        internal static void Inspect(IEnumerable<SheetPage> pages){
            var frames=pages.Where(p=>p.HasFrame).ToList();
            if(frames.Count==0)return;
            List<SheetPrinter.Paper> media;
            try{media=Load();}
            catch(Exception ex){
                foreach(var p in frames)p.PrintIssue="设备不可用 · "+ex.Message;
                return;
            }
            foreach(var p in frames){
                p.PrintIssue=p.FrameIssue;
                if(p.PrintIssue!="")continue;
                try{SheetPrinter.Match(new PrintPage{Page=p},media);}
                catch(InvalidOperationException ex){p.PrintIssue=ex.Message;}
            }
        }
        static string MediaModel(string meta){
            var sizes=new StringBuilder();
            var descriptions=new StringBuilder();
            int index=0;
            var mm=new[]{1189,841,594,420,297,210};
            for(int a=0;a<5;a++)
            for(int step=0;step<=16;step++){
                double width=mm[a]*(1+step/8.0),height=mm[a+1];
                string label="A"+a+(step==0?"":"+"+(step/8.0).ToString("0.###",CultureInfo.InvariantCulture));
                string id="LS_"+label;
                sizes.Append(FormattableString.Invariant($@"   {index}{{
    caps_type=2
    name=""{id}
    localized_name=""LS {label} ({width:0.###} x {height} mm)
    media_description_name=""{id}
    media_group=15
    landscape_mode=TRUE
   }}
"));
                descriptions.Append(FormattableString.Invariant($@"   {index}{{
    caps_type=2
    name=""{id}
    media_bounds_urx={width:0.0##}
    media_bounds_ury={height:0.0}
    printable_bounds_llx=0.0
    printable_bounds_lly=0.0
    printable_bounds_urx={width:0.0##}
    printable_bounds_ury={height:0.0}
    printable_area={width*height:0.0##}
    dimensional=TRUE
   }}
"));
                index++;
            }
            return meta+@"
udm{
 calibration{
  _x=1.0
  _y=1.0
 }
 media{
  size{
"+sizes+@"  }
  description{
"+descriptions+@"  }
 }
}
"+"\0";
        }
    }
}
