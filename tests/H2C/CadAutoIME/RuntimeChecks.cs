using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using Autodesk.AutoCAD.Runtime;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Core.Application;

// Test-only assembly. Never distributed inside the autoload bundle.
public class RuntimeChecks
{
    static System.Windows.Forms.Timer sceneTimer;
    [DllImport("user32.dll")] static extern IntPtr GetFocus();
    const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    static string Output {get {return Path.Combine(Path.GetDirectoryName(typeof(RuntimeChecks).Assembly.Location),"runtime-checks.txt");}}
    static object Controller(out Assembly assembly)
    {
        assembly = null;
        foreach(var a in AppDomain.CurrentDomain.GetAssemblies()) if(a.GetName().Name == "CadAutoIME") {assembly=a;break;}
        if(assembly == null) throw new InvalidOperationException("Load CadAutoIME.dll first");
        return assembly.GetType("CadAutoIME.Plugin").GetField("controller",BindingFlags.Static|BindingFlags.NonPublic).GetValue(null);
    }
    static bool Scratch()
    {
        var d = AcApp.DocumentManager.MdiActiveDocument;
        return d != null && d.Name == "Drawing1.dwg" && AcApp.DocumentManager.Count == 1;
    }
    [CommandMethod("CAIVERIFY")]
    public void Verify()
    {
        if(!Scratch()) {AcApp.DocumentManager.MdiActiveDocument.Editor.WriteMessage("\nTest refused: use isolated Drawing1.dwg only.");return;}
        var b=new StringBuilder();
        b.AppendLine("UTC="+DateTime.UtcNow.ToString("O"));
        b.AppendLine("OS="+Environment.OSVersion+" AutoCAD="+AcApp.Version);
        object controller=null,backend=null; bool wasEnabled=false;
        try {
            Assembly a; controller=Controller(out a);
            b.AppendLine("Assembly="+a.Location);
            var ct=controller.GetType();
            b.AppendLine(ct.GetMethod("Status",flags).Invoke(controller,null).ToString());
            wasEnabled=(bool)ct.GetProperty("Enabled",flags).GetValue(controller,null);
            ct.GetMethod("Disable",flags).Invoke(controller,null);
            var bt=a.GetType("CadAutoIME.InputSwitcher");
            backend=Activator.CreateInstance(bt,true);
            b.AppendLine("BackendReady="+bt.GetProperty("Ready").GetValue(backend,null));
            b.AppendLine("BackendError="+bt.GetProperty("Error").GetValue(backend,null));
            var mode=a.GetType("CadAutoIME.InputMode");
            object chinese=Enum.Parse(mode,"Chinese"),english=Enum.Parse(mode,"English");
            var apply=bt.GetMethod("Apply"); var match=bt.GetMethod("Matches");
            var times=new double[200]; int pass=0;
            for(int i=0;i<200;i++) {
                object desired=i%2==0?chinese:english;
                var sw=Stopwatch.StartNew();
                bool ok=(bool)apply.Invoke(backend,new[]{desired,(object)GetFocus()});
                sw.Stop(); times[i]=sw.Elapsed.TotalMilliseconds;
                bool confirmed=(bool)match.Invoke(backend,new[]{desired,(object)GetFocus()});
                if(ok&&confirmed) pass++;
                else {b.AppendLine("FailedTransition="+i+" Error="+bt.GetProperty("Error").GetValue(backend,null));break;}
            }
            b.AppendLine("BackendTransitions="+pass+"/200");
            b.AppendLine("ColdFirstMs="+times[0].ToString("F3",System.Globalization.CultureInfo.InvariantCulture));
            if(pass==200) {Array.Sort(times,1,199);b.AppendLine("WarmP95Ms="+times[190].ToString("F3")+" WarmP99Ms="+times[198].ToString("F3"));}
            apply.Invoke(backend,new[]{english,(object)GetFocus()});
            b.AppendLine("NOTE: Backend stress only; not a 200-scene/first-keystroke acceptance test.");
        } catch(System.Exception ex) {b.AppendLine("ERROR="+ex);}
        finally {
            if(backend!=null)((IDisposable)backend).Dispose();
            if(controller!=null&&wasEnabled)controller.GetType().GetMethod("Enable",flags).Invoke(controller,null);
        }
        File.WriteAllText(Output,b.ToString(),Encoding.UTF8);
        AcApp.DocumentManager.MdiActiveDocument.Editor.WriteMessage("\nRuntime checks: "+Output);
    }
    [CommandMethod("CAISCENE")]
    public void StartText()
    {
        if(!Scratch()) return;
        Assembly a; object c=Controller(out a);
        object log=c.GetType().GetField("Log",flags).GetValue(c);
        log.GetType().GetField("Enabled",flags).SetValue(log,true);
        if(sceneTimer != null) {sceneTimer.Stop();sceneTimer.Dispose();}
        string output=Path.Combine(Path.GetDirectoryName(typeof(RuntimeChecks).Assembly.Location),"scene-checks.txt");
        File.WriteAllText(output,"MTEXT observation; timer sampling is test instrumentation only.\r\n");
        sceneTimer=new System.Windows.Forms.Timer {Interval=250}; int ticks=0;
        sceneTimer.Tick += delegate {
            try {
                string status=c.GetType().GetMethod("Status",flags).Invoke(c,null).ToString();
                File.AppendAllText(output,DateTime.UtcNow.ToString("O")+" TEXTEDITOR="+AcApp.GetSystemVariable("TEXTEDITOR")+"\r\n"+status+"\r\n");
            } catch(System.Exception ex) {File.AppendAllText(output,"ERROR="+ex.GetType().Name+"\r\n");}
            if(++ticks>=80) {sceneTimer.Stop();sceneTimer.Dispose();sceneTimer=null;}
        };
        sceneTimer.Start();
        AcApp.DocumentManager.MdiActiveDocument.SendStringToExecute("_.MTEXT\n0,0\n100,50\n",true,false,false);
    }
}
