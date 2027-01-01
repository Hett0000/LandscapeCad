using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace CadPlugins.LandscapeCad
{
    internal sealed class PrintName
    {
        internal const string Default="$(图号)_$(图名)_$(图幅)";
        internal static readonly string[] Fields={"序号","图号","图名","页码","项目编号","项目名称","子项编号","子项名称","专业","图别","图幅","设计号","版次","文件名","布局名","文件夹"};
        public string Pattern=Default;
        public int Start=1,PaperMode;
        internal Dictionary<string,string> Defaults=new Dictionary<string,string>();
        static readonly Regex Token=new Regex(@"\$\(([^()]*)\)");
        static readonly Dictionary<string,string> Alias=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase){
            {"工程编号","项目编号"},{"工程号","项目编号"},{"项目号","项目编号"},{"PROJECTNO","项目编号"},{"PROJECTNUMBER","项目编号"},
            {"工程名称","项目名称"},{"工程名","项目名称"},{"PROJECTNAME","项目名称"},{"PROJECT","项目名称"},
            {"子项号","子项编号"},{"子工程编号","子项编号"},{"SUBPROJECTNO","子项编号"},
            {"子项名","子项名称"},{"子工程名称","子项名称"},{"SUBPROJECTNAME","子项名称"},
            {"DISCIPLINE","专业"},{"专业名称","专业"},{"图纸类别","图别"},{"DRAWINGTYPE","图别"},
            {"设计编号","设计号"},{"DESIGNNO","设计号"},{"版本","版次"},{"REV","版次"},{"REVISION","版次"},
            {"PAGE","页码"},{"PAGENO","页码"}
        };
        internal static void ReadField(SheetPage page,string tag,string value){
            if(string.IsNullOrEmpty(tag)){
                int k=value.IndexOfAny(new[]{':','：'});
                if(k<1||k>22)return;
                tag=value.Substring(0,k);value=value.Substring(k+1);
            }
            tag=Regex.Replace(tag,@"[\s_.\-：:]","");
            if(Alias.TryGetValue(tag,out var name))tag=name;
            if(!Fields.Contains(tag)||string.IsNullOrWhiteSpace(value)||value==tag)return;
            if(!page.TitleFields.ContainsKey(tag))page.TitleFields[tag]=value.Trim();
        }
        internal PrintName Copy()=>new PrintName{Pattern=Pattern,Start=Start,PaperMode=PaperMode,Defaults=new Dictionary<string,string>(Defaults)};
        internal string[] Supplemental()=>Token.Matches(Pattern).Cast<Match>().Select(m=>m.Groups[1].Value)
            .Where(k=>Array.IndexOf(Fields,k)>=4&&Array.IndexOf(Fields,k)<=12&&k!="图幅").Distinct().ToArray();
        internal void Validate()
        {
            if(string.IsNullOrWhiteSpace(Pattern)||Token.Replace(Pattern,"").Contains("$("))
                throw new InvalidOperationException("请填写完整的名称格式。");
            foreach(Match m in Token.Matches(Pattern))
                if(!Fields.Contains(m.Groups[1].Value))throw new InvalidOperationException("无法识别字段 "+m.Value);
        }
        internal string Paper(string paper)
        {
            var match=Regex.Match(paper??"", @"^(A[0-4])\+(\d+)(?:/(\d+))?$");
            if(!match.Success||PaperMode==0)return paper;
            double den=match.Groups[3].Success?double.Parse(match.Groups[3].Value,CultureInfo.InvariantCulture):1;
            if(den==0)return paper;
            double part=double.Parse(match.Groups[2].Value,CultureInfo.InvariantCulture)/den;
            string size=match.Groups[1].Value;
            return PaperMode==1?size+"+"+part.ToString("0.####",CultureInfo.InvariantCulture):
                (1+part).ToString("0.####",CultureInfo.InvariantCulture)+size;
        }
        internal static string Clean(string name)
        {
            name=name.Trim();
            if(name.EndsWith(".pdf",StringComparison.OrdinalIgnoreCase))name=name.Substring(0,name.Length-4);
            return SheetPrinter.SafeName(name);
        }
        internal string Format(SheetPage page,int ordinal,int pageNumber)
        {
            string Value(string field){
                switch(field){
                    case "序号":return (Start+ordinal-1).ToString();
                    case "图号":return page.Number;
                    case "图名":return page.Title;
                    case "页码":return page.TitleFields.TryGetValue(field,out var num)?num:pageNumber.ToString();
                    case "图幅":return (Paper(page.Paper)??"").Replace('/','⁄');
                    case "文件名":return Path.GetFileNameWithoutExtension(page.File);
                    case "布局名":return page.Space;
                    case "文件夹":return Path.GetFileName(Path.GetDirectoryName(page.File)??"");
                    default:
                        if(page.TitleFields.TryGetValue(field,out var val))return val;
                        return Defaults.TryGetValue(field,out var other)?other:"";
                }
            }
            if(Pattern==Default&&string.IsNullOrWhiteSpace(page.Number)){
                string title=string.IsNullOrWhiteSpace(page.Title)?Value("文件名"):page.Title;
                if(string.IsNullOrWhiteSpace(title))title="图纸"+pageNumber;
                string paper=Value("图幅");
                return Clean(string.IsNullOrWhiteSpace(paper)?title:title+"_"+paper);
            }
            string raw=Token.Replace(Pattern,m=>Value(m.Groups[1].Value)??"");
            return Clean(string.IsNullOrWhiteSpace(raw.Trim('_','-',' '))?page.Label:raw);
        }
    }
}
