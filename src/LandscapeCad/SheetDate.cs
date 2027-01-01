using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Globalization;
using System.Text.RegularExpressions;
using Autodesk.AutoCAD.DatabaseServices;

namespace CadPlugins.LandscapeCad
{
    public sealed class SheetDate
    {
        public string File="",Stamp="",Handle="",Original="",Problem="";
        public bool Shared,Explicit;
        static readonly Regex Pattern=new Regex(@"^(?:(?:出图日期|制图日期|日期|ISSUE\s*DATE|DATE)\s*[:：]?\s*)?(?<date>(?<y>(?:19|20)\d\d)(?<s>\s*[./年-]\s*)(?<m>\d{1,2})(?:(?<t>\s*[./月-]\s*)(?<d>\d{1,2})日?|月)?)$",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
        static readonly Regex DateTag=new Regex(@"^(?:出图日期|制图日期|日期|(?:ISSUE|DRAWING|PLOT)?[ _-]?DATE)$",RegexOptions.IgnoreCase);
        internal static SheetDate Detect(Entity entity,string value,string tag,string file,string host,string owner)
        {
            if(value.Length<6||value.Length>48||entity.ObjectId.IsNull||!value.Any(char.IsDigit))return null;
            var m=Pattern.Match(value);
            if(!m.Success)return null;
            int month=int.Parse(m.Groups["m"].Value),year=int.Parse(m.Groups["y"].Value);
            int day=m.Groups["d"].Success?int.Parse(m.Groups["d"].Value):1;
            if(month<1||month>12||day<1||day>DateTime.DaysInMonth(year,month))return null;
            var date=m.Groups["date"];
            var result=new SheetDate{File=file,Handle=entity.Handle.ToString(),Original=date.Value,Stamp=SheetLibrary.Stamp(file),
                Explicit=date.Index>0||DateTag.IsMatch(tag),
                Shared=!string.Equals(host,file,StringComparison.OrdinalIgnoreCase)||
                    (entity is AttributeReference?owner.Count(c=>c=='/')>1:owner!="")};
            if(result.Stamp=="")result.Problem="找不到日期源文件";
            else if(entity.HasFields||!Content(entity).Contains(date.Value))result.Problem="字段或复杂格式，请人工修改";
            return result;
        }

        internal string Format(DateTime target)
        {
            var m=Pattern.Match(Original);
            if(!m.Success)throw new InvalidOperationException("日期格式无效");
            bool chinese=Original.Contains("年");
            string Part(string key,int n)=>n.ToString(m.Groups[key].Length==2&&(!chinese||m.Groups[key].Value.StartsWith("0"))?"00":"0",CultureInfo.InvariantCulture);
            return target.Year.ToString("0000",CultureInfo.InvariantCulture)+m.Groups["s"].Value+Part("m",target.Month)+
                (m.Groups["d"].Success?m.Groups["t"].Value+Part("d",target.Day)+
                (Original.EndsWith("日")?"日":""):Original.EndsWith("月")?"月":"");
        }
        static string Content(Entity e)=>e is MText m?m.Contents:((DBText)e).TextString;
        internal string Check()
        {
            if(Problem!="")return Problem;
            if(SheetLibrary.Find(File)!=null)return "请先关闭此源图并刷新";
            if(Stamp==""||SheetLibrary.Stamp(File)!=Stamp)return "文件有变更，请刷新";
            if(System.IO.File.Exists(Path.ChangeExtension(File,".dwl"))||System.IO.File.Exists(Path.ChangeExtension(File,".dwl2")))return "源图正在使用";
            if(new FileInfo(File).IsReadOnly)return "源图只读";
            return "";
        }
        internal static Dictionary<SheetPage,string> Save(IEnumerable<SheetPage> pages,DateTime target,bool includeShared)
        {
            var results=new Dictionary<SheetPage,string>();
            foreach(var group in pages.Where(p=>p.IssueDate!=null&&p.IssueDate.Problem==""&&
                (includeShared||!p.IssueDate.Shared)&&p.IssueDate.Format(target)!=p.IssueDate.Original)
                .GroupBy(p=>p.IssueDate.File,StringComparer.OrdinalIgnoreCase))
            {
                string status;
                try{
                    var fields=group.Select(p=>p.IssueDate).ToList();
                    foreach(var page in group){
                        if(page.Stamp==""||SheetLibrary.Stamp(page.File)!=page.Stamp)throw new IOException("图纸有变更，请刷新");
                        string reason=page.IssueDate.Check();
                        if(reason!="")throw new IOException(reason);
                    }
                    Write(group.Key,fields.GroupBy(f=>f.Handle).Select(g=>g.First()).ToList(),target);
                    status="已保存";
                }
                catch(Exception ex){status="失败 · "+ex.Message;}
                foreach(var p in group)results[p]=status;
            }
            return results;
        }
        static void Write(string file,List<SheetDate> fields,DateTime target)
        {
            string stem=Path.Combine(Path.GetDirectoryName(file),".ls-"+Guid.NewGuid().ToString("N"));
            string temp=stem+".dwg",backup=file+"."+DateTime.Now.ToString("yyyyMMdd-HHmmss-fff")+".bak";
            var expected=new Dictionary<string,string>();
            try{
                for(int pass=0;pass<2;pass++)
                using(var db=new Database(false,true)){
                    db.ReadDwgFile(pass==0?file:temp,FileOpenMode.OpenForReadAndAllShare,false,null);
                    db.CloseInput(true);
                    using(var tr=db.TransactionManager.StartTransaction()){
                        foreach(var field in fields){
                            var id=db.GetObjectId(false,new Handle(Convert.ToInt64(field.Handle,16)),0);
                            var e=tr.GetObject(id,OpenMode.ForRead) as Entity;
                            if(!(e is DBText||e is MText)||e.HasFields)throw new IOException("日期对象已变化");
                            var content=Content(e);
                            if(pass==1){
                                if(content!=expected[field.Handle])throw new IOException("写入后校验失败");
                                continue;
                            }
                            if(!content.Contains(field.Original)||content.IndexOf(field.Original,StringComparison.Ordinal)!=content.LastIndexOf(field.Original,StringComparison.Ordinal))
                                throw new IOException("日期已变化，请刷新");
                            var replacement=content.Replace(field.Original,field.Format(target));
                            expected.Add(field.Handle,replacement);
                            tr.GetObject(id,OpenMode.ForWrite);
                            if(e is MText mt)mt.Contents=replacement;
                            else ((DBText)e).TextString=replacement;
                        }
                        tr.Commit();
                    }
                    if(pass==0)db.SaveAs(temp,db.OriginalFileVersion);
                }
                // DWG saves can have second-resolution timestamps even on NTFS.
                System.IO.File.SetLastWriteTimeUtc(temp,DateTime.UtcNow);
                string reason=fields[0].Check();
                if(reason!="")throw new IOException(reason);
                System.IO.File.Replace(temp,file,backup);
                SheetLibrary.Invalidate(file);
            }
            finally{if(System.IO.File.Exists(temp))System.IO.File.Delete(temp);}
        }
    }
}
