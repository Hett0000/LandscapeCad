using System;
using System.IO;
using System.Reflection;
using Autodesk.AutoCAD.Runtime;
using AcApp=Autodesk.AutoCAD.ApplicationServices.Core.Application;

// API/load/lifecycle integration only. Core Console cannot validate GUI focus.
public class HostRuntimeChecks
{
    [CommandMethod("CAIHOSTVERIFY")]
    public void Verify()
    {
        var doc=AcApp.DocumentManager.MdiActiveDocument;
        if(doc==null || !doc.Name.EndsWith("AutoIME-multihost-test.dwg",StringComparison.OrdinalIgnoreCase) || AcApp.DocumentManager.Count!=1) return;
        string path=Path.Combine(Path.GetDirectoryName(typeof(HostRuntimeChecks).Assembly.Location),"host-runtime.txt");
        var lines=new System.Collections.Generic.List<string>();
        object controller=null; bool wasEnabled=false;
        try {
            Assembly product=null;
            foreach(var assembly in AppDomain.CurrentDomain.GetAssemblies()) if(assembly.GetName().Name=="CadAutoIME" && assembly.GetName().Version==new Version(1,3,0,0)) product=assembly;
            if(product==null) throw new InvalidOperationException("New product assembly not loaded");
            lines.Add("AutoCAD="+AcApp.Version+" CLR="+Environment.Version+" Product="+product.GetName().Version);
            lines.Add("Assembly="+product.Location);
            controller=product.GetType("CadAutoIME.Plugin").GetField("controller",BindingFlags.Static|BindingFlags.NonPublic).GetValue(null);
            if(controller==null) throw new InvalidOperationException("Version gate did not initialize controller");
            var type=controller.GetType();
            wasEnabled=(bool)type.GetProperty("Enabled").GetValue(controller,null);
            type.GetMethod("Enable").Invoke(controller,null);
            if(!(bool)type.GetProperty("Enabled").GetValue(controller,null)) throw new InvalidOperationException("Enable failed: "+type.GetMethod("Status").Invoke(controller,null));
            type.GetMethod("Enable").Invoke(controller,null);
            lines.Add("PASS initialized and repeated Enable (all host event subscriptions)");
            type.GetMethod("Disable").Invoke(controller,null);
            if((bool)type.GetProperty("Enabled").GetValue(controller,null)) throw new InvalidOperationException("Disable failed");
            lines.Add("PASS Disable");
            type.GetMethod("Enable").Invoke(controller,null);
            if(!(bool)type.GetProperty("Enabled").GetValue(controller,null)) throw new InvalidOperationException("Re-enable failed");
            lines.Add("PASS re-enable after releasing listeners");
            lines.Add((string)type.GetMethod("Status").Invoke(controller,null));
            lines.Add("RESULT=PASS; not a GUI/IME candidate/first-keystroke acceptance test");
        } catch(System.Exception ex) {lines.Add("RESULT=FAIL "+ex);}
        finally {
            if(controller!=null) controller.GetType().GetMethod(wasEnabled ? "Enable" : "Disable").Invoke(controller,null);
            File.WriteAllLines(path,lines.ToArray());
            foreach(string line in lines) doc.Editor.WriteMessage("\n"+line);
        }
    }
}
