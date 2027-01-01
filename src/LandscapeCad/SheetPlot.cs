using System;
using System.Text;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using System.Drawing;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.PlottingServices;
using Autodesk.AutoCAD.Runtime;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;
using Cad=Autodesk.AutoCAD.ApplicationServices.Core.Application;
using Acad=Autodesk.AutoCAD.ApplicationServices.Application;
using PlotType=Autodesk.AutoCAD.DatabaseServices.PlotType;
using Exception=System.Exception;
using Color=System.Drawing.Color;

namespace CadPlugins.LandscapeCad
{
    internal enum PrintOutcome { Pending, Success, Failed, Cancelled, Unconfirmed }
    internal enum PlotStep { Loading, Checking, Sending, Drawing, Writing, Verifying, Done }
    internal enum PdfLocation { Custom, Source, SourcePdf }
    internal sealed class PrintPage
    {
        internal SheetPage Page;
        internal string Media="",Style="",Name="",File="",State="";
        internal const string DrawingStyle="沿用图纸样式";
        internal string EffectiveStyle(PrintPlan plan)=>Style==DrawingStyle?"":Style==""?plan.Style:Style;
        internal bool Fit,UsedCopy,ReplaceFailed;
        internal string SingleDestination;
        internal string ManualName,BundleName;
        internal int Ordinal,BundleOrdinal;
        internal string PaperOverride;
        internal SheetPage OutputPage=>Page.ForOutput(PaperOverride);
        internal DataGridViewRow Row;
        internal PrintOutcome Outcome;
        internal void Finish(PrintOutcome outcome,string message){Outcome=outcome;State=message;}
        internal void Plotted(bool pdf,string output)
        {
            File=output;
            // A PDF is successful only once the final file has been written.
            if(pdf)State="已输出单页";
            else Finish(PrintOutcome.Success,UsedCopy?"已发送（临时副本）":"已发送");
        }
    }
    internal sealed class PrintPlan
    {
        // Serialized for a closed drawing's Core Console process.
        public string Device="DWG To PDF.pc3",Style="",Folder,Root;
        public int Combine,Copies=1;
        public int MarginMm;
        public PdfLocation Location;
        internal PrintName[] Formats;
        internal IEnumerable<string> ProtectedOutputs;
        internal string Destination(PrintPage item)
        {
            return Combine==3||Location==PdfLocation.Custom?Folder:SourceFolder(item);
        }
        internal string SourceFolder(PrintPage item)
        {
            var dir=Path.GetDirectoryName(item.Page.File);
            if(string.IsNullOrEmpty(dir)||!Path.IsPathRooted(dir))
                throw new InvalidOperationException("图纸尚无保存路径，请选择「指定文件夹」。");
            return Location==PdfLocation.SourcePdf?Path.Combine(dir,"PDF"):dir;
        }
        public PlotQuality Quality=PlotQuality.Medium;
        public bool Weights=true,Transparency,Styles=true,Center=true;
        internal bool Pdf=>Device.IndexOf("PDF",StringComparison.OrdinalIgnoreCase)>=0&&Device.EndsWith(".pc3",StringComparison.OrdinalIgnoreCase);
    }

    // One scan per source, on the CAD command thread, immediately before dispatch.
    // The PDF workers can plot earlier files while the next DWG is being read.
    internal sealed class PrintRefresh
    {
        readonly SheetScan.Batch batch=new SheetScan.Batch();
        readonly PrintPlan plan;
        internal PrintRefresh(PrintPlan plan){this.plan=plan;}
        internal int Scans {get;private set;}
        internal void Read(PrintPage[] rows,string stamp,bool open)
        {
            string file=rows[0].Page.File;
            try{
                if(!open&&SheetLibrary.CurrentForPrint(file,stamp,rows.Select(r=>r.Page)))return;
                Scans++;
                var pages=SheetLibrary.Scan(file,batch);
                var frames=pages.Where(p=>p.HasFrame).ToList();
                var keys=frames.ToLookup(p=>p.Key,StringComparer.OrdinalIgnoreCase);
                var numbers=frames.ToLookup(p=>p.Space+"|"+p.Number,StringComparer.OrdinalIgnoreCase);
                var assigned=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                // Resolve stable handles first so a replacement cannot steal another selected frame.
                foreach(var row in rows.OrderByDescending(r=>keys.Contains(r.Page.Key))){
                    var old=row.Page;
                    SheetPage fresh;
                    if(old.Manual){
                        if(!pages.Any(p=>string.Equals(old.Space,p.Space,StringComparison.OrdinalIgnoreCase))){
                            row.Finish(PrintOutcome.Failed,"失败 · 人工图框所在布局已移除");continue;
                        }
                        fresh=SheetLibrary.Json.Deserialize<SheetPage>(SheetLibrary.Json.Serialize(old));
                        fresh.Stamp=stamp;
                        fresh.HasTangent=pages.Any(p=>p.HasTangent);
                        fresh.UnresolvedTangent=pages.Any(p=>p.UnresolvedTangent);
                    }else{
                        var matches=keys[old.Key];
                        if(!matches.Any()&&!string.IsNullOrWhiteSpace(old.Number))
                            matches=numbers[old.Space+"|"+old.Number];
                        fresh=matches.Count()==1?matches.First():null;
                    }
                    if(fresh==null||!assigned.Add(fresh.Key)){
                        row.Finish(PrintOutcome.Failed,"失败 · 重新读取后未找到唯一对应图框，请核对布局和图号");continue;
                    }
                    row.Page=fresh;
                    if(plan.Formats==null)continue;
                    var output=row.OutputPage;
                    var name=row.ManualName??plan.Formats[0].Format(output,row.Ordinal,row.Ordinal);
                    if(name!=row.Name)row.SingleDestination=null;
                    row.Name=name;
                    if(plan.Combine!=0&&row.BundleOrdinal>0)
                        row.BundleName=plan.Formats[plan.Combine].Format(output,row.BundleOrdinal,row.Ordinal);
                }
            }catch(Exception ex){
                foreach(var row in rows)row.Finish(PrintOutcome.Failed,"失败 · 无法重新读取图纸："+ex.Message);
            }
        }
    }

    internal static class SheetPrinter
    {
        internal static void SaveStyle(string home,PrintPlan plan)
        {
            Directory.CreateDirectory(home);
            File.WriteAllLines(Path.Combine(home,"print-style.txt"),new[]{plan.Styles?"1":"0",plan.Style??""},Encoding.UTF8);
        }
        internal static void RestoreStyle(string home,ComboBox styles,CheckBox apply)
        {
            try{
                var path=Path.Combine(home,"print-style.txt");
                if(!File.Exists(path))return;
                var values=File.ReadAllLines(path,Encoding.UTF8);
                if(values.Length!=2)return;
                apply.Checked=values[0]!="0";
                int match=styles.FindStringExact(values[1]);
                styles.SelectedIndex=match>0?match:0;
            }catch(Exception ex) when(ex is IOException||ex is UnauthorizedAccessException){System.Diagnostics.Trace.WriteLine(ex.Message);}
        }

        internal static void Publish(string source,string destination)
        {
            if(!File.Exists(destination)){File.Move(source,destination);return;}
            try{File.Replace(source,destination,null);}
            catch(Exception ex) when(ex is IOException||ex is UnauthorizedAccessException){
                throw new IOException("无法替换同名 PDF，请关闭占用文件的程序或检查写入权限，再重打。"+destination+"  "+ex.Message,ex);
            }
        }

        internal sealed class Paper
        {
            // The worker receives only the preflighted media for its own pages.
            public string Name;
            public double W,H,PrintableW,PrintableH;
            internal bool Turn(SheetPage page)=>(W>H)!=(page.W>page.H);
            internal double Error(SheetPage page)=>Math.Max(Math.Abs((Turn(page)?H:W)-page.WidthMm),Math.Abs((Turn(page)?W:H)-page.HeightMm));
            internal double Loss=>(W-PrintableW)+(H-PrintableH);
            internal double Overrun(SheetPage p)=>Math.Max(p.WidthMm-(Turn(p)?PrintableH:PrintableW),
                p.HeightMm-(Turn(p)?PrintableW:PrintableH));
            // A template may round 594 x 1.25 to 743 mm. Only compensate for
            // rounding on the same full-bleed extended format, never for device margins.
            internal bool RoundedFit(PrintPage item,int margin)
            {
                var p=item.Page;
                if(item.Fit||margin!=0||Overrun(p)<=.05||Error(p)>1||
                    W-PrintableW>.05||H-PrintableH>.05)return false;
                var format=SheetPage.Standard(W,H);
                return format.Contains("+")&&format==SheetPage.Standard(p.WidthMm,p.HeightMm);
            }
            internal string Label {
                get{
                    var label=SheetPage.Standard(W,H);
                    return label.Length>0?label:$"{Math.Max(W,H):0.##}×{Math.Min(W,H):0.##}";
                }
            }
            internal double Scale(PrintPage item,int margin)
            {
                var p=item.Page;
                if(!item.Fit&&margin==0&&!RoundedFit(item,margin))return p.WidthMm/p.W;
                var width=(Turn(p)?PrintableH:PrintableW)-2*margin;
                var height=(Turn(p)?PrintableW:PrintableH)-2*margin;
                if(width<=0||height<=0)throw new InvalidOperationException("边框留白超过可打印范围");
                return Math.Min(width/p.W,height/p.H);
            }
        }
        internal static List<Paper> Media(string device,bool model)
        {
            var v=PlotSettingsValidator.Current;var result=new List<Paper>();
            using(var ps=new PlotSettings(model)){
                v.SetPlotConfigurationName(ps,device,null);v.RefreshLists(ps);
                foreach(string name in v.GetCanonicalMediaNameList(ps))
                {
                    try{
                        v.SetCanonicalMediaName(ps,name);var size=ps.PlotPaperSize;var m=ps.PlotPaperMargins;
                        if(size.X>0&&size.Y>0)result.Add(new Paper{Name=name,W=size.X,H=size.Y,
                            PrintableW=size.X-m.MinPoint.X-m.MaxPoint.X,PrintableH=size.Y-m.MinPoint.Y-m.MaxPoint.Y});
                    }catch(Autodesk.AutoCAD.Runtime.Exception){}
                }
            }
            return result;
        }
        internal static Paper Match(PrintPage item,List<Paper> media,int margin=0)
        {
            var p=item.Page;
            Paper paper=null;
            double best=double.PositiveInfinity;
            foreach(var candidate in media){
                if(item.Media!=""&&item.Media!=candidate.Name)continue;
                double error=candidate.Error(p);
                if(paper==null||error<best||(error==best&&candidate.Loss<paper.Loss)){
                    paper=candidate;best=error;
                }
            }
            if(paper==null||!p.Valid||(!item.Fit&&(p.WidthMm<=0||p.HeightMm<=0)))throw new InvalidOperationException("请指定有效纸张");
            if(!item.Fit){
                if(paper.Error(p)>1)throw new InvalidOperationException($"设备缺少 {p.Dimensions} 纸张，最接近图幅相差 {paper.Error(p):0.###} mm");
                if(Math.Abs(p.W/p.H-p.WidthMm/p.HeightMm)>.002*p.W/p.H)throw new InvalidOperationException("图框比例与纸张不符");
                if(margin==0&&paper.Overrun(p)>.05&&!paper.RoundedFit(item,margin))
                    throw new InvalidOperationException($"超出可印范围 {paper.Overrun(p):0.###} mm，请在图幅列指定纸张以适纸打印");
            }
            if(margin!=0)paper.Scale(item,margin);
            return paper;
        }
        internal static void Plot(Document doc,PrintPage item,PrintPlan plan,Paper paper,string path)
        {
            using(var profile=new PlotQualityProfile(plan))Plot(doc,item,plan,paper,path,profile);
        }
        internal static void Plot(Document doc,PrintPage item,PrintPlan plan,Paper paper,string path,PlotQualityProfile profile,Action<PlotStep> step=null,bool resolvedInDocument=false)
        {
            step?.Invoke(PlotStep.Checking);
            if(PlotFactory.ProcessPlotState!=ProcessPlotState.NotPlotting)throw new InvalidOperationException("CAD 正在打印。");
            var p=item.Page;var ed=doc.Editor;var db=doc.Database;var lm=LayoutManager.Current;var old=lm.CurrentLayout;
            if(p.UnresolvedTangent&&!resolvedInDocument)throw new InvalidOperationException("天正标注仍为代理对象，请在能显示这些标注的天正版本中打开源图后重打。");
            if(!db.TileMode&&Convert.ToInt32(Cad.GetSystemVariable("CVPORT"))>1)
                throw new InvalidOperationException("当前在布局视口内，请先切到图纸空间。");
            try
            {
                if(old!=p.Space)lm.CurrentLayout=p.Space;
                using(var tx=db.TransactionManager.StartOpenCloseTransaction())
                using(var original=ed.GetCurrentView())
                {
                    var layout=(Layout)tx.GetObject(lm.GetLayoutId(p.Space),OpenMode.ForRead);
                    using(var ps=new PlotSettings(layout.ModelType))
                    using(var info=new PlotInfo{Layout=layout.ObjectId})
                    using(var check=new PlotInfoValidator{MediaMatchingPolicy=MatchingPolicy.MatchEnabled})
                    {
                        var v=PlotSettingsValidator.Current;ps.CopyFrom(layout);
                        v.SetPlotConfigurationName(ps,profile.Configuration,paper.Name);
                        profile.Apply(ps);
                        v.SetPlotPaperUnits(ps,PlotPaperUnit.Millimeters);
                        v.SetPlotRotation(ps,paper.Turn(p)?PlotRotation.Degrees090:PlotRotation.Degrees000);
                        string style=item.EffectiveStyle(plan);
                        if(plan.Styles&&style!=""){
                            if(!v.GetPlotStyleSheetList().Cast<string>().Contains(style,StringComparer.OrdinalIgnoreCase))throw new InvalidOperationException("缺少打印样式 "+style);
                            if(db.PlotStyleMode!=style.EndsWith(".ctb",StringComparison.OrdinalIgnoreCase))throw new InvalidOperationException("图纸的 CTB / STB 模式不匹配");
                            v.SetCurrentStyleSheet(ps,style);
                        }
                        ps.PlotPlotStyles=plan.Styles;ps.PrintLineweights=plan.Weights;ps.PlotTransparency=plan.Transparency;
                        bool change=Math.Abs(original.ViewTwist+p.Angle)>1e-7||!original.ViewDirection.IsCodirectionalTo(Vector3d.ZAxis);
                        try{
                            if(change)using(var view=ed.GetCurrentView()){
                                view.ViewDirection=Vector3d.ZAxis;view.ViewTwist=-p.Angle;ed.SetCurrentView(view);
                            }
                            if(p.HasTangent)ed.Regen();
                            using(var view=ed.GetCurrentView()){
                                var m=Matrix3d.Rotation(view.ViewTwist,Vector3d.ZAxis,Point3d.Origin)*Matrix3d.Displacement(Point3d.Origin-view.Target);
                                var q=p.Corners.Select(pt=>pt.TransformBy(m)).ToArray();
                                var box=new Extents2d(q.Min(t=>t.X),q.Min(t=>t.Y),q.Max(t=>t.X),q.Max(t=>t.Y));
                                if(Math.Abs(box.MaxPoint.X-box.MinPoint.X-p.W)>p.W*.002)throw new InvalidOperationException("无法设置图框方向");
                                v.SetPlotWindowArea(ps,box);v.SetPlotType(ps,PlotType.Window);
                            }
                            bool fit=item.Fit&&plan.MarginMm==0;
                            v.SetUseStandardScale(ps,fit);
                            if(fit)v.SetStdScaleType(ps,StdScaleType.ScaleToFit);
                            else if(plan.MarginMm==0&&!paper.RoundedFit(item,0))v.SetCustomPrintScale(ps,new CustomScale(p.WidthMm,p.W));
                            else v.SetCustomPrintScale(ps,new CustomScale(paper.Scale(item,plan.MarginMm),1));
                            v.SetPlotCentered(ps,plan.Center);
                            if(!plan.Center)v.SetPlotOrigin(ps,new Point2d(plan.MarginMm,plan.MarginMm));
                            info.OverrideSettings=ps;check.Validate(info);
                            if(profile.Configuration!=plan.Device&&info.ValidatedConfig.MaximumDeviceDotsPerInch!=profile.VectorDpi)
                                throw new InvalidOperationException("设备未接受所选输出质量，请改用设备默认。");
                            var actual=info.ValidatedSettings.PlotPaperSize;
                            if(Math.Abs(actual.X-paper.W)>1||Math.Abs(actual.Y-paper.H)>1)
                                throw new InvalidOperationException("设备更改了目标纸型，请重新选择纸张。");
                            step?.Invoke(PlotStep.Sending);
                            using(var engine=PlotFactory.CreatePublishEngine())
                            using(var pi=new PlotPageInfo()){
                                engine.BeginPlot(null,null);
                                try{
                                    engine.BeginDocument(info,doc.Name,null,plan.Pdf?1:plan.Copies,plan.Pdf,path);
                                    try{
                                        engine.BeginPage(pi,info,true,null);
                                        try{
                                            step?.Invoke(PlotStep.Drawing);
                                            engine.BeginGenerateGraphics(null);engine.EndGenerateGraphics(null);
                                            step?.Invoke(PlotStep.Writing);
                                        }
                                        finally{engine.EndPage(null);}
                                    }finally{engine.EndDocument(null);}
                                }finally{engine.EndPlot(null);}
                            }
                        }finally{if(change)ed.SetCurrentView(original);}
                    }
                }
            }finally{if(old!=lm.CurrentLayout)lm.CurrentLayout=old;}
            if(plan.Pdf){
                step?.Invoke(PlotStep.Verifying);
                using(var pdf=PdfReader.Open(path,PdfDocumentOpenMode.Import)){
                    if(pdf.PageCount!=1)throw new InvalidDataException("未生成有效单页 PDF");
                    var size=pdf.Pages[0];double x=size.Width.Millimeter,y=size.Height.Millimeter;
                    if(Math.Abs(Math.Max(x,y)-Math.Max(paper.W,paper.H))>1.2||Math.Abs(Math.Min(x,y)-Math.Min(paper.W,paper.H))>1.2)
                        throw new InvalidDataException("输出纸张尺寸与所选尺寸不一致");
                }
            }
        }
        internal static string SafeName(string text){
            string value=string.Concat(text.Select(c=>Path.GetInvalidFileNameChars().Contains(c)?'_':c)).Trim().TrimEnd('.');
            return value==""?"无图号":value;
        }
        internal static string Unique(string file){
            string path=file;int n=1;
            while(File.Exists(path))path=Path.Combine(Path.GetDirectoryName(file),Path.GetFileNameWithoutExtension(file)+" ("+(++n)+")"+Path.GetExtension(file));
            return path;
        }
        internal static void Merge(IEnumerable<PrintPage> rows,string dest)
        {
            var sources=new List<PdfDocument>();
            try{
                using(var pdf=new PdfDocument()){
                    foreach(var row in rows){
                        var src=PdfReader.Open(row.File,PdfDocumentOpenMode.Import);sources.Add(src);
                        var page=pdf.AddPage(src.Pages[0]);pdf.Outlines.Add(row.Page.Label,page);
                    }
                    pdf.Save(dest);
                }
            }finally{foreach(var src in sources)src.Dispose();}
        }

        internal static void Run(List<PrintPage> items,PrintPlan plan,List<Paper> media,Func<int,bool> progress,Action<int,PlotStep> step=null)
        {
            foreach(var item in items){
                item.Finish(PrintOutcome.Pending,"");item.File="";item.UsedCopy=false;item.ReplaceFailed=false;
            }
            try{RunBatch(items,plan,media,progress,step);}
            catch(Exception ex){
                foreach(var item in items.Where(r=>r.Outcome==PrintOutcome.Pending))
                    item.Finish(PrintOutcome.Failed,"失败 · "+ex.Message);
                if(items.All(r=>r.Outcome==PrintOutcome.Success))
                    Cad.DocumentManager.MdiActiveDocument?.Editor.WriteMessage("\n打印收尾提示："+ex.Message);
            }
        }

        static void RunBatch(List<PrintPage> items,PrintPlan plan,List<Paper> media,Func<int,bool> progress,Action<int,PlotStep> step)
        {
            var dm=Cad.DocumentManager;var before=dm.MdiActiveDocument;
            var refresh=new PrintRefresh(plan);
            var byFile=items.ToLookup(r=>r.Page.File,StringComparer.OrdinalIgnoreCase);
            var documents=dm.Cast<Document>().ToLookup(d=>d.Name,StringComparer.OrdinalIgnoreCase);
            var opened=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var temp=plan.Pdf?Path.Combine(Path.GetTempPath(),"LandscapeCad-"+Guid.NewGuid().ToString("N")):null;
            if(plan.Pdf)Directory.CreateDirectory(temp);
            var old=Cad.GetSystemVariable("BACKGROUNDPLOT");
            try{
                Cad.SetSystemVariable("BACKGROUNDPLOT",0);
                using(var profile=new PlotQualityProfile(plan))
                for(int i=0;i<items.Count;i++)
                {
                    var item=items[i];var p=item.Page;
                    if(!progress(i))break;
                    try{
                        var doc=documents[p.File].FirstOrDefault();
                        if(doc==null){
                            // The dispatcher chooses the renderer after refreshing each DWG.
                            int end=i+1;
                            while(end<items.Count&&(string.Equals(items[end].Page.File,items[end-1].Page.File,StringComparison.OrdinalIgnoreCase)||
                                (plan.Pdf&&!documents.Contains(items[end].Page.File))))end++;
                            if(!ClosedDrawingPlot.Run(items,i,end,plan,temp,media,profile,progress,step,refresh))break;
                            i=end-1;
                            continue;
                        }
                        if(p.Frame!=""&&opened.Add(p.File))
                            refresh.Read(byFile[p.File].ToArray(),SheetLibrary.Stamp(p.File),true);
                        if(item.Outcome==PrintOutcome.Failed){step?.Invoke(i,PlotStep.Done);continue;}
                        var paper=Match(item,media,plan.MarginMm);
                        if(dm.MdiActiveDocument!=doc)dm.MdiActiveDocument=doc;
                        var outPath=plan.Pdf?Path.Combine(temp,(i+1).ToString("D5")+".pdf"):null;
                        using(doc.LockDocument())Plot(doc,item,plan,paper,outPath,profile,s=>step?.Invoke(i,s));
                        item.Plotted(plan.Pdf,outPath);
                        step?.Invoke(i,PlotStep.Done);
                    }
                    catch(Exception ex){item.Finish(PrintOutcome.Failed,"失败 · "+ex.Message);step?.Invoke(i,PlotStep.Done);}
                }
            }finally{
                try{if(before!=null&&dm.MdiActiveDocument!=before)dm.MdiActiveDocument=before;}
                finally{Cad.SetSystemVariable("BACKGROUNDPLOT",old);}
            }
            foreach(var r in items.Where(r=>r.Outcome==PrintOutcome.Pending&&string.IsNullOrEmpty(r.File)))r.Finish(PrintOutcome.Cancelled,"已取消");
            if(!plan.Pdf)return;
            if(!items.Any(r=>r.Outcome==PrintOutcome.Cancelled))progress(items.Count);
            var reserved=new HashSet<string>(plan.ProtectedOutputs??Enumerable.Empty<string>(),StringComparer.OrdinalIgnoreCase);
            // Within a single job, distinct sheets must never overwrite each other.
            // Reserve even a failed sheet's name so a retry still writes to the right target.
            string Reserve(string dir,string name){
                var stem=Path.Combine(dir,SafeName(name));
                string dest=stem+".pdf";
                for(int n=2;!reserved.Add(dest);n++)dest=stem+" ("+n+").pdf";
                return dest;
            }
            if(plan.Combine==0)foreach(var r in items){
                var dir=plan.Destination(r);
                if(r.SingleDestination==null||!string.Equals(Path.GetDirectoryName(r.SingleDestination),dir,StringComparison.OrdinalIgnoreCase)
                    ||!reserved.Add(r.SingleDestination))r.SingleDestination=Reserve(dir,r.Name);
            }
            string Key(PrintPage r)=>plan.Combine==3?"工程图纸":plan.Combine==2?Path.GetDirectoryName(r.Page.File):plan.Combine==1?r.Page.File:r.SingleDestination;
            foreach(var group in items.GroupBy(Key)){
                var ok=group.Where(r=>!string.IsNullOrEmpty(r.File)).ToList();
                if(ok.Count==0)continue;
                var a=ok[0];
                try{
                    string dir=plan.Destination(a);
                    Directory.CreateDirectory(dir);
                    string name=plan.Combine==0?a.Name:group.First().BundleName??
                        (plan.Combine==1?Path.GetFileNameWithoutExtension(group.Key):Path.GetFileName(group.Key));
                    var dest=plan.Combine==0?a.SingleDestination:Reserve(dir,name+(ok.Count!=group.Count()?"（未齐）":""));
                    var tmp=a.File;
                    if(plan.Combine!=0){
                        tmp=Path.Combine(temp,Guid.NewGuid().ToString("N")+".pdf");
                        Merge(ok,tmp);
                    }
                    // Stage on the destination volume so replacing a network PDF is atomic too.
                    var staged=Path.Combine(dir,".LandscapeCad-"+Guid.NewGuid().ToString("N")+".tmp");
                    try{File.Copy(tmp,staged);Publish(staged,dest);}
                    catch(Exception ex) when(ex is IOException||ex is UnauthorizedAccessException){
                        foreach(var part in ok)part.ReplaceFailed=File.Exists(dest);
                        throw;
                    }
                    finally{try{File.Delete(staged);}catch(Exception ex){System.Diagnostics.Trace.WriteLine(ex.Message);}}
                    if(plan.Combine!=0)try{File.Delete(tmp);}catch(IOException){}
                    foreach(var part in ok){
                        var single=part.File;
                        part.File=dest;
                        part.Finish(PrintOutcome.Success,(ok.Count==group.Count()?"成功 ":"未齐 ")+dest+(part.UsedCopy?" （临时副本，请核对）":""));
                        try{File.Delete(single);}catch(IOException){}catch(UnauthorizedAccessException){}
                    }
                }catch(Exception ex){foreach(var part in ok)part.Finish(PrintOutcome.Failed,"整理失败 "+ex.Message+" 单页 "+part.File);}
            }
            if(!Directory.EnumerateFileSystemEntries(temp).Any())Directory.Delete(temp);
            Directory.CreateDirectory(plan.Folder);
            File.WriteAllLines(Unique(Path.Combine(plan.Folder,"打印记录 "+DateTime.Now.ToString("yyyyMMdd-HHmmss")+".txt")),
                items.Select(r=>r.Page.File+"\t"+r.Page.Space+"\t"+r.Page.Label+"\t"+r.State),Encoding.UTF8);
        }
    }


    public sealed partial class Commands
    {
        [CommandMethod("LANDCAD_BATCHPLOT",CommandFlags.Session)]
        public void BatchSheets()=>Run((doc,db,ed)=>{
            using(var f=new PrintDialogForm()){
                if(Acad.ShowModalDialog(f)!=DialogResult.OK)return;
                var pending=f.Items;
                while(pending.Count!=0){
                    PrintProgressDialog.Run(pending,f.Plan,f.Media);
                    using(var result=new PrintSummaryDialog(f.Items,f.Plan)){
                        if(Acad.ShowModalDialog(result)!=DialogResult.Retry)break;
                        pending=result.RetryPages;
                        // Reprint failed sheets separately, keeping successful PDFs intact.
                        f.Plan.Combine=0;
                        f.Plan.ProtectedOutputs=f.Items.Where(r=>r.Outcome==PrintOutcome.Success).Select(r=>r.File).ToArray();
                    }
                }
            }
        },false);
    }
}
