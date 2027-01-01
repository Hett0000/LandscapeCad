using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using Autodesk.AutoCAD.Runtime;
using CadAutoIME;
using AcApp=Autodesk.AutoCAD.ApplicationServices.Core.Application;

// Dedicated scratch-instance instrumentation; never installed in the bundle.
public class TangentRuntime
{
    static System.Windows.Forms.Timer timer;
    static string last="";
    static string LogPath {get{return Path.Combine(Path.GetDirectoryName(typeof(TangentRuntime).Assembly.Location),"tangent-runtime.log");}}
    static void Write(string s) {File.AppendAllText(LogPath,DateTime.UtcNow.ToString("O")+" "+s+"\r\n");}
    static bool Scratch() {var d=AcApp.DocumentManager.MdiActiveDocument;return d!=null&&d.Name=="Drawing1.dwg"&&AcApp.DocumentManager.Count==1;}
    [CommandMethod("CAITANGENTTRACE")]
    public void Trace()
    {
        if(!Scratch())return;
        if(timer!=null) {timer.Stop();timer.Dispose();timer=null;Write("TRACE stopped");return;}
        File.WriteAllText(LogPath,"T20 scratch scene observation; no entered text is recorded.\r\n");
        Write("TRACE start");
        int ticks=0;
        timer=new System.Windows.Forms.Timer {Interval=250};
        timer.Tick+=delegate {
            try {
                Assembly assembly=null;
                foreach(var a in AppDomain.CurrentDomain.GetAssemblies()) if(a.GetName().Name=="CadAutoIME"&&a.GetName().Version>=new Version(1,2)) assembly=a;
                if(assembly==null)return;
                var plugin=assembly.GetType("CadAutoIME.Plugin");
                object controller=plugin.GetField("controller",BindingFlags.NonPublic|BindingFlags.Static).GetValue(null);
                string status=(string)controller.GetType().GetMethod("Status").Invoke(controller,null);
                string sample="DLL="+assembly.GetName().Version+" FocusClass="+Native.Class(Native.GetFocus())+" Control="+Native.GetDlgCtrlID(Native.GetFocus())+" TEXTEDITOR="+AcApp.GetSystemVariable("TEXTEDITOR")+"\r\n"+status;
                if(sample!=last) {Write(sample);last=sample;}
            } catch(System.Exception ex) {Write("ERROR "+ex.GetType().Name);}
            if(++ticks>=2400) {timer.Stop();timer.Dispose();timer=null;}
        };
        timer.Start();
    }
    [CommandMethod("CAITANGENTSOUGOU")]
    public void Sogou()
    {
        if(!Scratch())return;
        object instance=Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("33c53a50-f456-4884-b049-85fd643ecfed")));
        var manager=(ITfInputProcessorProfileMgr)instance;
        var languages=(ITfInputProcessorProfiles)instance;
        IEnumTfInputProcessorProfiles list=null;
        try {
            bool found=false;
            if(manager.EnumProfiles(0,out list)==0&&list!=null) {
                TfProfile p;uint fetched;
                while(list.Next(1,out p,out fetched)==0&&fetched==1) {
                    if(p.Type!=1||(p.Flags&2)==0||(p.Language&0x3ff)!=4)continue;
                    IntPtr bstr;
                    if(languages.GetLanguageProfileDescription(ref p.Clsid,p.Language,ref p.Profile,out bstr)!=0||bstr==IntPtr.Zero)continue;
                    string name;
                    try {name=Marshal.PtrToStringBSTR(bstr);} finally {Marshal.FreeBSTR(bstr);}
                    Write("AvailableChineseProfile="+name);
                    if(!found&&name.IndexOf("搜狗",StringComparison.Ordinal)>=0) {
                        int hr=languages.ChangeCurrentLanguage(p.Language);
                        if(hr==0)hr=manager.ActivateProfile(p.Type,p.Language,ref p.Clsid,ref p.Profile,IntPtr.Zero,0);
                        Write("SogouSelected="+(hr==0)+" HR="+hr.ToString("X8"));found=hr==0;
                    }
                }
            }
            Write("SogouAvailable="+found);
        } finally {if(list!=null)Marshal.ReleaseComObject(list);Marshal.ReleaseComObject(instance);}
    }
}
