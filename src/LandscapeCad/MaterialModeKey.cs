using System;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Autodesk.AutoCAD.ApplicationServices;
using CadApp=Autodesk.AutoCAD.ApplicationServices.Core.Application;

namespace CadPlugins.LandscapeCad
{
    // Only while a material prompt accepts an empty answer. Let the active
    // prompt unwind normally before entering the other input mode.
    internal sealed class MaterialModeKey : IDisposable
    {
        readonly Document document;
        readonly Keys key;
        internal bool Pressed {get;private set;}

        internal MaterialModeKey(Document doc,Keys shortcut)
        {
            document=doc;
            key=shortcut;
            if(!CadHost.Console)CadApp.PreTranslateMessage+=OnKey;
        }

        [DllImport("user32.dll")]
        static extern bool PostMessage(IntPtr hwnd,int message,IntPtr key,IntPtr flags);

        void OnKey(object sender,PreTranslateMessageEventArgs e)
        {
            var msg=e.Message;
            if(e.Handled||msg.message!=0x100||msg.wParam.ToInt32()!=(int)key||
                (Control.ModifierKeys&(Keys.Control|Keys.Alt))!=0||document!=CadApp.DocumentManager.MdiActiveDocument||
                !string.Equals(document.CommandInProgress,"LANDCAD_PLACEMATERIAL",StringComparison.OrdinalIgnoreCase)||
                MaterialPicker.Active(document)?.ContainsFocus!=false)return;
            if((msg.lParam.ToInt64()&0x40000000)!=0||Pressed){e.Handled=true;return;}
            if(PostMessage(msg.hwnd,0x100,(IntPtr)Keys.Return,(IntPtr)0x001C0001))
            {
                Pressed=true;
                e.Handled=true;
            }
        }
        public void Dispose(){if(!CadHost.Console)CadApp.PreTranslateMessage-=OnKey;}
    }
}
