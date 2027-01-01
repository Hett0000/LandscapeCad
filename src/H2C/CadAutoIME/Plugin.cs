using System;
using System.Reflection;
using System.Runtime.InteropServices;
using Autodesk.AutoCAD.Runtime;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Core.Application;

[assembly: AssemblyTitle("CAD AutoIME")]
[assembly: AssemblyDescription("AutoCAD " + CadAutoIME.HostCompatibility.Band + " language-only Chinese IME / US keyboard switching")]
[assembly: AssemblyVersion("1.3.0.0")]
[assembly: AssemblyFileVersion("1.3.0.0")]
[assembly: ComVisible(false)]
[assembly: System.Runtime.Versioning.TargetFramework(CadAutoIME.HostCompatibility.Framework)]
[assembly: ExtensionApplication(typeof(CadAutoIME.Plugin))]
[assembly: CommandClass(typeof(CadAutoIME.Plugin))]

namespace CadAutoIME
{
    public sealed class Plugin : IExtensionApplication
    {
        static Controller controller;
        static string initializationError;
        public void Initialize()
        {
            if(controller != null) return;
            if(!HostCompatibility.Supports(AcApp.Version.Major,AcApp.Version.Minor)) {
                initializationError = "此 DLL 适用于 AutoCAD " + HostCompatibility.Band + "；请 NETLOAD 与当前 CAD 匹配的文件。";
                ReportInitializationError(); return;
            }
            var settings = Settings.Load();
            controller = new Controller(settings);
            // Initial NETLOAD may still own focus; initialize on the next UI turn.
            AcApp.Idle += FirstIdle;
        }
        static void ReportInitializationError()
        {
            var d=AcApp.DocumentManager.MdiActiveDocument;
            if(d != null) d.Editor.WriteMessage("\n[CAD AutoIME] " + (initializationError ?? "插件尚未初始化。"));
        }
        static void FirstIdle(object sender,EventArgs e)
        {
            AcApp.Idle -= FirstIdle;
            if(controller == null) return;
            var settings = Settings.Load();
            if(settings.Enabled) controller.Enable();
        }
        public void Terminate()
        {
            AcApp.Idle -= FirstIdle;
            if(controller != null) {controller.Dispose();controller=null;}
        }
        [CommandMethod("IMEON",CommandFlags.Session)]
        public void On() { if(controller != null) controller.SetEnabled(true); else ReportInitializationError(); }
        [CommandMethod("IMEOFF",CommandFlags.Session)]
        public void Off() { if(controller != null) controller.SetEnabled(false); else ReportInitializationError(); }
        [CommandMethod("IMESTATUS",CommandFlags.Session)]
        public void Status() { if(controller != null) controller.Tell("版本=1.3.0; 适用 CAD=" + HostCompatibility.Band + "\n" + controller.Status()); else ReportInitializationError(); }
        [CommandMethod("IMEDEBUG",CommandFlags.Session)]
        public void Debug() { if(controller != null) controller.ToggleDebug(); else ReportInitializationError(); }
    }
}
