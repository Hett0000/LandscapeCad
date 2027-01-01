using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Runtime;
using Cad=Autodesk.AutoCAD.ApplicationServices.Core.Application;
using Exception=System.Exception;

namespace CadPlugins.LandscapeCad
{
    // Each worker owns a single closed DWG. Each process calls CAD on its command thread.
    // The script is constant. All drawing data and user options travel as JSON.
    internal static class ClosedDrawingPlot
    {
        const string JobVariable="LANDSCAPECAD_PLOT_JOB";
        const string Script="(command \"_.NETLOAD\" (getenv \"LANDSCAPECAD_PLOT_DLL\"))\r\nLANDCAD_PLOTWORKER\r\n";
        internal sealed class PageRequest
        {
            public SheetPage Page;
            public SheetPrinter.Paper Paper;
            public string Style,Output;
            public bool Fit;
        }
        internal sealed class Request
        {
            public string Drawing,Configuration;
            public PrintPlan Plan;
            public List<PageRequest> Pages=new List<PageRequest>();
        }

        // Advance the processes cooperatively so document access, AEC normalization
        // and progress callbacks never leave the command thread. Preserve page order
        // in the caller's list, even when a later PDF finishes first.
        internal static bool Run(List<PrintPage> rows,int first,int end,PrintPlan plan,string temp,
            List<SheetPrinter.Paper> media,PlotQualityProfile profile,Func<int,bool> progress,Action<int,PlotStep> step,PrintRefresh refresh)
        {
            var groups=Enumerable.Range(first,end-first).GroupBy(i=>rows[i].Page.File,StringComparer.OrdinalIgnoreCase);
            var queue=new Queue<int[]>(groups.Select(g=>g.ToArray()));
            var running=new List<Worker>();
            bool cancelled=false;
            try{
                while(running.Count>0||queue.Count>0){
                    int index=running.Count>0?running[0].Index:queue.Peek()[0];
                    if(!cancelled&&!progress(index)){
                        cancelled=true;
                        queue.Clear();
                        foreach(var worker in running)worker.Stop();
                    }
                    while(queue.Count>0&&running.Count<(plan.Pdf?2:1)){
                        var worker=new Worker(rows,queue.Dequeue(),plan,step);
                        running.Add(worker);
                        worker.Start(temp,media,profile,refresh,progress);
                        if(worker.Stopping){cancelled=true;queue.Clear();foreach(var other in running)if(other!=worker)other.Stop();}
                    }
                    foreach(var worker in running.ToArray()){
                        if(!worker.Poll())continue;
                        running.Remove(worker);
                        worker.Close();
                    }
                    if(running.Count>0){
                        running[0].ShowStage();
                        System.Threading.Thread.Sleep(45);
                    }
                }
            }finally{foreach(var worker in running)worker.Close();}
            return !cancelled;
        }

        sealed class Worker
        {
            readonly List<PrintPage> rows;
            readonly int[] indices;
            readonly Action<int,PlotStep> report;
            readonly Request request;
            readonly string source,job=Path.Combine(Path.GetTempPath(),"LandscapeCadPlot-"+Guid.NewGuid().ToString("N"));
            readonly Stopwatch elapsed=new Stopwatch();
            FileStream guard;
            Process process;
            int current;
            bool stopping;
            internal bool Stopping=>stopping;
            internal int Index=>indices[current];
            internal Worker(List<PrintPage> rows,int[] indices,PrintPlan plan,Action<int,PlotStep> report){
                this.rows=rows;this.indices=indices;this.report=report;
                source=rows[Index].Page.File;
                request=new Request{Plan=plan};
            }
            internal void Start(string temp,List<SheetPrinter.Paper> media,PlotQualityProfile profile,PrintRefresh refresh,Func<int,bool> progress){
                try{
                    guard=new FileStream(source,FileMode.Open,FileAccess.Read,FileShare.Read);
                    var stamp=SheetLibrary.Stamp(source);
                    report?.Invoke(Index,PlotStep.Loading);
                    refresh.Read(indices.Select(i=>rows[i]).ToArray(),stamp,false);
                    request.Configuration=profile.Configuration;
                    foreach(int i in indices){
                        var r=rows[i];
                        if(r.Outcome==PrintOutcome.Failed){request.Pages.Add(null);continue;}
                        SheetPrinter.Paper paper;
                        try{
                            if(stamp==""||stamp!=r.Page.Stamp)throw new InvalidOperationException("重新读取后源文件仍在变化");
                            paper=SheetPrinter.Match(r,media,request.Plan.MarginMm);
                        }
                        catch(InvalidOperationException ex){
                            r.Finish(PrintOutcome.Failed,"失败 · "+ex.Message);
                            // Keep the page positions stable; the worker skips rejected pages.
                            request.Pages.Add(null);
                            continue;
                        }
                        request.Pages.Add(new PageRequest{Page=r.Page,Paper=paper,Style=r.Style,Fit=r.Fit,
                            Output=request.Plan.Pdf?Path.Combine(temp,(i+1).ToString("D5")+".pdf"):null});
                    }
                    if(request.Pages.All(p=>p==null)){
                        while(current<indices.Length)Advance();
                        return;
                    }
                    if(request.Pages.Any(p=>p!=null&&p.Page.HasTangent)){
                        if(CadHost.Console||!global::LandscapeCad.Compatibility.TangentKernel.Current.Loaded)
                            throw new InvalidOperationException("图纸含天正对象，请从天正启动 CAD 后重打，避免漏印标注。");
                        PlotInTangent(profile,progress);
                        return;
                    }
                    Directory.CreateDirectory(job);
                    Launch(source);
                }catch(Exception ex){FailRemaining(ex.Message);}
            }
            // A plain Core Console can return a valid PDF with no Tianzheng graphics.
            // Use the already loaded renderer in our session, once per closed DWG.
            void PlotInTangent(PlotQualityProfile profile,Func<int,bool> progress){
                var dm=Cad.DocumentManager;
                var previous=dm.MdiActiveDocument;
                Document owned=null;
                try{
                    var doc=SheetLibrary.Find(source);
                    if(doc==null){
                        doc=dm.Open(source,true);
                        if(doc!=null&&doc!=previous&&string.Equals(doc.Name,source,StringComparison.OrdinalIgnoreCase))owned=doc;
                    }
                    if(doc==null||!string.Equals(doc.Name,source,StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("无法在天正中打开对应源图");
                    if(dm.MdiActiveDocument!=doc)dm.MdiActiveDocument=doc;
                    using(doc.LockDocument()){
                        if(owned!=null&&!doc.Database.TileMode&&Convert.ToInt32(Cad.GetSystemVariable("CVPORT"))>1)
                            doc.Editor.SwitchToPaperSpace();
                        if(request.Pages.Any(p=>p!=null&&p.Page.UnresolvedTangent)){
                            var actual=SheetScan.Read(doc.Database,source);
                            if(!actual.Any(p=>p.HasTangent)||actual.Any(p=>p.UnresolvedTangent))
                                throw new InvalidOperationException("天正对象未能解析，请用兼容版本的天正打开源图后重打。");
                        }
                        while(current<indices.Length){
                            if(!progress(Index)){stopping=true;FailRemaining(null);break;}
                            var part=request.Pages[current];
                            if(part!=null){
                                var row=rows[Index];
                                try{
                                    SheetPrinter.Plot(doc,row,request.Plan,part.Paper,part.Output,profile,s=>report?.Invoke(Index,s),resolvedInDocument:true);
                                    row.Plotted(request.Plan.Pdf,part.Output);
                                }catch(Exception ex){row.Finish(PrintOutcome.Failed,"失败 · "+ex.Message);}
                            }
                            Advance();
                        }
                    }
                }finally{
                    try{if(owned!=null)owned.CloseAndDiscard();}
                    finally{if(previous!=null&&dm.MdiActiveDocument!=previous)dm.MdiActiveDocument=previous;}
                }
            }
            void Launch(string drawing){
                var engine=CadHost.ConsolePath;
                if(!File.Exists(engine))throw new FileNotFoundException("未找到 AutoCAD 核心控制台，请先打开源图再打印。");
                request.Drawing=drawing;
                var json=new ProjectJson(large:true);
                File.WriteAllText(Path.Combine(job,"request.json"),json.Serialize(request));
                string script=Path.Combine(job,"print.scr");
                File.WriteAllText(script,(drawing==source?"":"_.AUDIT\r\n_Y\r\n_.REGENALL\r\n")+Script,Encoding.ASCII);
                var start=new ProcessStartInfo(engine){
                    WorkingDirectory=job,UseShellExecute=false,CreateNoWindow=true,WindowStyle=ProcessWindowStyle.Hidden,
                    Arguments="/i \""+drawing+"\" /s \""+script+"\""
                };
                start.EnvironmentVariables[JobVariable]=job;
                start.EnvironmentVariables["LANDSCAPECAD_PLOT_DLL"]=typeof(ClosedDrawingPlot).Assembly.Location;
                process=Process.Start(start);
                elapsed.Restart();
            }
            internal void Stop(){
                stopping=true;
                try{File.WriteAllText(Path.Combine(job,"stop"),"");}
                catch(IOException){}catch(UnauthorizedAccessException){}
            }
            internal void ShowStage()=>report?.Invoke(Index,ReadStep(job,current));
            void Advance(){
                report?.Invoke(Index,PlotStep.Done);
                current++;elapsed.Restart();
            }
            void FailRemaining(string error){
                while(current<indices.Length){
                    var row=rows[Index];
                    if(row.Outcome==PrintOutcome.Pending){
                        if(stopping)row.Finish(PrintOutcome.Cancelled,"已取消");
                        else row.Finish(PrintOutcome.Failed,"失败 · "+error);
                    }
                    Advance();
                }
            }
            internal bool Poll(){
                if(current==indices.Length)return true;
                try{
                    bool exited=process.HasExited;
                    bool stopped=stopping&&File.Exists(Path.Combine(job,"stopped"));
                    // The result is renamed into place only after EndPlot, PDF validation
                    // and closing the file. Never wait for Core Console shutdown to publish it.
                    while(current<indices.Length){
                        var page=request.Pages[current];
                        if(page==null){Advance();continue;}
                        string path=Result(job,current);
                        if(!File.Exists(path))break;
                        var row=rows[Index];
                        try{
                            string status=File.ReadAllText(path);
                            if(status=="OK"){
                                row.UsedCopy=request.Drawing!=source;
                                row.Plotted(request.Plan.Pdf,page.Output);
                            }else row.Finish(PrintOutcome.Failed,"失败 · "+status);
                        }catch(Exception ex) when(ex is IOException||ex is UnauthorizedAccessException){
                            row.Finish(PrintOutcome.Unconfirmed,"打印状态待核 · "+ex.Message);
                        }
                        Advance();
                    }
                    if(current==indices.Length)return true;
                    if(stopped){
                        FailRemaining(null);
                        return true;
                    }
                    if(!exited){
                        if(elapsed.Elapsed.TotalMinutes<5)return false;
                        process.Kill();
                        throw new TimeoutException("核心控制台单页出图超时");
                    }
                    // Retry a load error only once, before any plot has started.
                    if(!stopping&&request.Drawing==source&&process.ExitCode==(int)ErrorStatus.FilerError&&
                        !File.Exists(Path.Combine(job,"started"))){
                        process.Dispose();process=null;
                        string copy=Path.Combine(job,Path.GetFileName(source));
                        MakePlotCopy(source,copy);
                        Launch(copy);
                        return false;
                    }
                    string error=Path.Combine(job,"error.txt");
                    FailRemaining(File.Exists(error)?File.ReadAllText(error):"核心控制台退出代码 "+process.ExitCode+"，请打开源图检查后重试");
                }catch(Exception ex){FailRemaining(ex.Message);}
                return true;
            }
            internal void Close(){
                // Hold the read-only guard until the process exits, including when
                // it lingers after the last PDF. No AutoCAD calls on this cleanup thread.
                if(process!=null&&!process.HasExited&&request.Plan.Pdf){
                    System.Threading.ThreadPool.QueueUserWorkItem(_=>Cleanup());
                }else Cleanup();
            }
            void Cleanup(){
                try{
                    if(process!=null&&!process.WaitForExit(30000)){
                        process.Kill();process.WaitForExit();
                    }
                }catch(Exception ex){System.Diagnostics.Trace.WriteLine(ex.Message);}
                finally{process?.Dispose();guard?.Dispose();}
                try{if(Directory.Exists(job))Directory.Delete(job,true);}
                catch(IOException){}catch(UnauthorizedAccessException){}
            }
        }

        static string Result(string folder,int index)=>Path.Combine(folder,index+".result");

        // Per-page telemetry is optional. It must never turn a completed plot into a failure.
        static PlotStep ReadStep(string job,int index){
            var file=Path.Combine(job,index+".stage");
            try{
                if(File.Exists(file))using(var stream=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.ReadWrite)){
                    int value=stream.ReadByte();
                    if(value>=0&&value<=(int)PlotStep.Done)return (PlotStep)value;
                }
            }catch(IOException){}catch(UnauthorizedAccessException){}
            return PlotStep.Loading;
        }
        static void WriteStep(string job,int index,PlotStep step){
            try{File.WriteAllBytes(Path.Combine(job,index+".stage"),new[]{(byte)step});}
            catch(IOException){}catch(UnauthorizedAccessException){}
        }

        static void MakePlotCopy(string source,string copy)
        {
            using(var db=new Database(false,true)){
                db.ReadDwgFile(source,FileOpenMode.OpenForReadAndAllShare,false,null);
                db.CloseInput(true);
                db.ResolveXrefs(false,false);
                // Preserve relative DWG references when the scratch copy moves.
                using(var tx=db.TransactionManager.StartTransaction()){
                    foreach(ObjectId id in (BlockTable)tx.GetObject(db.BlockTableId,OpenMode.ForRead)){
                        var block=(BlockTableRecord)tx.GetObject(id,OpenMode.ForRead);
                        if(!block.IsFromExternalReference||block.IsDependent||string.IsNullOrEmpty(block.PathName)||
                           Path.IsPathRooted(block.PathName))continue;
                        var path=Path.GetFullPath(Path.Combine(Path.GetDirectoryName(source),block.PathName));
                        if(!File.Exists(path))continue;
                        ((BlockTableRecord)tx.GetObject(id,OpenMode.ForWrite)).PathName=path;
                    }
                    tx.Commit();
                }
                db.SaveAs(copy,DwgVersion.Current);
            }
        }

        internal static void Execute()
        {
            string job=Environment.GetEnvironmentVariable(JobVariable);
            if(string.IsNullOrEmpty(job))return;
            if(!CadHost.Console)return;
            try{
                File.WriteAllText(Path.Combine(job,"started"),"");
                var doc=Cad.DocumentManager.MdiActiveDocument;
                var request=SheetLibrary.Json.Deserialize<Request>(File.ReadAllText(Path.Combine(job,"request.json")));
                if(!string.Equals(Path.GetFullPath(doc.Name),Path.GetFullPath(request.Drawing),StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("打印进程打开的文件与任务不符");
                // The parent retains its read guard through the last page.
                var sourceStamp=SheetLibrary.Stamp(request.Pages.First(p=>p!=null).Page.File);
                var plan=request.Plan;
                var background=Cad.GetSystemVariable("BACKGROUNDPLOT");
                try{
                    Cad.SetSystemVariable("BACKGROUNDPLOT",0);
                    using(var profile=new PlotQualityProfile(plan,request.Configuration))
                    for(int i=0;i<request.Pages.Count;i++){
                        if(File.Exists(Path.Combine(job,"stop"))){
                            File.WriteAllText(Path.Combine(job,"stopped"),"");
                            break;
                        }
                        var page=request.Pages[i];
                        if(page==null)continue;
                        string status;
                        try{
                            if(sourceStamp==""||sourceStamp!=page.Page.Stamp)
                                throw new InvalidOperationException("源文件在出图期间再次变化，已停止该页");
                            var row=new PrintPage{Page=page.Page,Media=page.Paper.Name,Style=page.Style,Fit=page.Fit};
                            SheetPrinter.Plot(doc,row,plan,page.Paper,page.Output,profile,
                                s=>WriteStep(job,i,s));
                            status="OK";
                        }catch(Exception ex){status=ex.Message;}
                        string result=Result(job,i);
                        File.WriteAllText(result+".tmp",status);
                        File.Move(result+".tmp",result);
                    }
                }finally{Cad.SetSystemVariable("BACKGROUNDPLOT",background);}
            }catch(Exception ex){File.WriteAllText(Path.Combine(job,"error.txt"),ex.Message);}
        }
    }

    public sealed partial class Commands
    {
        [CommandMethod("LANDCAD_PLOTWORKER",CommandFlags.NoHistory)]
        public void PlotClosedDrawing()=>ClosedDrawingPlot.Execute();
    }
}
