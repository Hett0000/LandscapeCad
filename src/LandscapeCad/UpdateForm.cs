using System;
using System.Diagnostics;
using System.Drawing;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;
using CadApp=Autodesk.AutoCAD.ApplicationServices.Core.Application;

namespace CadPlugins.LandscapeCad
{
    internal static class UpdateNotice
    {
        private const string Key=@"Software\LandscapeCad\Updates";
        private static System.Windows.Forms.Timer timer;
        private static CancellationTokenSource pending;
        internal static bool Available {get;private set;}

        internal static void Start()
        {
            try
            {
                var today=DateTime.UtcNow.ToString("yyyyMMdd",System.Globalization.CultureInfo.InvariantCulture);
                using(var key=Registry.CurrentUser.CreateSubKey(Key))
                {
                    if((string)key.GetValue("Day")==today &&
                       Version.TryParse(key.GetValue("Latest") as string,out var version))
                    {
                        Available=version>PluginUpdates.Current;
                        if(!Available)return;
                    }
                    else Available=false;
                }
                pending=new CancellationTokenSource();
                var token=pending.Token;
                var check=Available?null:Task.Run(()=>PluginUpdates.Check(token),token);
                timer=new System.Windows.Forms.Timer { Interval=1500 };
                timer.Tick+=(s,e)=>{
                    try
                    {
                        if(check!=null)
                        {
                            if(!check.IsCompleted)return;
                            var latest=check.GetAwaiter().GetResult().Version;
                            using(var key=Registry.CurrentUser.CreateSubKey(Key))
                            {
                                key.SetValue("Latest",latest.ToString());
                                key.SetValue("Day",today);
                            }
                            Available=latest>PluginUpdates.Current;
                            check=null;
                        }
                        if(Available)
                        {
                            var doc=CadApp.DocumentManager.MdiActiveDocument;
                            if(doc==null || !doc.Editor.IsQuiescent)return;
                            if(UserPreferences.Read().CheckUpdates)
                                doc.Editor.WriteMessage("\n景观插件有新版本，可在「系统设置」中检查更新，或输入 LANDCAD_UPDATE。\n");
                        }
                    }
                    catch(Exception error){Trace.WriteLine(error.Message);}
                    Stop();
                };
                timer.Start();
            }
            catch(Exception error){Trace.WriteLine(error.Message);Stop();}
        }

        internal static void Stop()
        {
            timer?.Dispose();timer=null;
            pending?.Cancel();pending?.Dispose();pending=null;
        }
    }

    internal sealed class UpdateForm : Form
    {
        private readonly Label status=new Label{Dock=DockStyle.Fill,AutoEllipsis=true,TextAlign=ContentAlignment.MiddleLeft};
        private readonly ProgressBar bar=new ProgressBar{Dock=DockStyle.Fill,Margin=new Padding(3,4,3,4)};
        private readonly Button action=new Button{Width=118,Height=30,Text="检查更新"};
        private readonly Button close=new Button{Width=80,Height=30,Text="关闭",DialogResult=DialogResult.Cancel};
        private readonly System.Windows.Forms.Timer timer=new System.Windows.Forms.Timer{Interval=150};
        private CancellationTokenSource pending;
        private Task<PluginUpdates.Release> check;
        private Task<string> download;
        private PluginUpdates.Release release;
        private volatile int percent;

        internal UpdateForm()
        {
            Text="LandscapeCad · 版本更新";
            StartPosition=FormStartPosition.CenterParent;FormBorderStyle=FormBorderStyle.FixedDialog;
            ShowInTaskbar=MinimizeBox=MaximizeBox=false;AutoScaleMode=AutoScaleMode.Dpi;
            Font=new Font("Microsoft YaHei UI",9);ClientSize=new Size(460,198);
            var panel=new TableLayoutPanel{Padding=new Padding(14,10,14,8),Dock=DockStyle.Fill,RowCount=5,ColumnCount=1};
            foreach(var height in new[]{28,45,23,40,44})panel.RowStyles.Add(new RowStyle(SizeType.Absolute,height));
            Controls.Add(panel);
            panel.Controls.Add(new Label{Text="当前版本    "+PluginUpdates.Current+"      更新来源    GitHub · Hett0000/LandscapeCad",
                TextAlign=ContentAlignment.MiddleLeft,ForeColor=Color.FromArgb(0,105,102),Dock=DockStyle.Fill});
            panel.Controls.Add(status);panel.Controls.Add(bar);
            panel.Controls.Add(new Label{Text="下载校验通过后将打开安装向导。请保存图纸，再退出 CAD 和天正。",TextAlign=ContentAlignment.MiddleLeft,Dock=DockStyle.Fill});
            var row=new TableLayoutPanel{Dock=DockStyle.Fill,RowCount=1,ColumnCount=3,Margin=Padding.Empty};
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            var page=new LinkLabel{Text="查看 GitHub 发布页",AutoSize=true,Anchor=AnchorStyles.Left};
            page.LinkClicked+=(s,e)=>{
                try{Process.Start(new ProcessStartInfo(PluginUpdates.Releases+"/latest"){UseShellExecute=true})?.Dispose();}
                catch(Exception){MessageBox.Show(this,PluginUpdates.Releases+"/latest","请在浏览器中打开");}
            };
            row.Controls.Add(page);row.Controls.Add(action);row.Controls.Add(close);panel.Controls.Add(row);
            CancelButton=close;
            Shown+=(s,e)=>Begin();
            action.Click+=(s,e)=>Begin();
            timer.Tick+=(s,e)=>Poll();
        }

        private void Begin()
        {
            pending?.Dispose();
            pending=new CancellationTokenSource();
            var token=pending.Token;
            action.Enabled=false;close.Text="取消";percent=bar.Value=0;
            if(release?.Installer==null || release.Version<=PluginUpdates.Current)
            {
                status.Text="正在检查 GitHub 正式版…";
                bar.Style=ProgressBarStyle.Marquee;
                check=Task.Run(()=>PluginUpdates.Check(token),token);
            }
            else
            {
                bar.Style=ProgressBarStyle.Continuous;
                download=Task.Run(()=>PluginUpdates.Download(release,n=>percent=n,token),token);
            }
            timer.Start();
        }

        // Poll on CAD's dialog thread. No worker calls CAD or touches a control.
        private void Poll()
        {
            if(download!=null)
            {
                bar.Value=percent;
                status.Text="正在下载 "+release.Version+"    "+percent+"%";
                if(!download.IsCompleted)return;
            }
            if(check!=null && !check.IsCompleted)return;
            timer.Stop();bar.Style=ProgressBarStyle.Continuous;close.Text="关闭";
            action.Enabled=true;action.Text="重新检查";
            try
            {
                if(download!=null)
                {
                    var path=download.GetAwaiter().GetResult();
                    PluginUpdates.Launch(path,release.Installer);
                    status.Text="已启动安装向导。请关闭本窗口，保存图纸并退出 CAD 和天正。";
                    action.Enabled=false;bar.Value=100;
                    return;
                }
                release=check.GetAwaiter().GetResult();
                if(release.Version<=PluginUpdates.Current)status.Text="当前已是最新版本。";
                else if(release.Installer==null)status.Text="发现新版 "+release.Version+"，尚无可校验的安装包，请查看发布页。";
                else
                {
                    status.Text="发现新版 "+release.Version+"    ·    安装包 "+(release.Installer.size/1048576.0).ToString("0.0")+" MB";
                    action.Text="下载并安装";
                }
            }
            catch(Exception error)
            {
                release=null;
                status.Text=error is OperationCanceledException?"连接超时，请稍后重试。":"更新未完成。"+error.Message;
            }
            finally{download=null;check=null;}
        }

        protected override void Dispose(bool disposing)
        {
            if(disposing)
            {
                timer.Dispose();
                pending?.Cancel();pending?.Dispose();pending=null;
            }
            base.Dispose(disposing);
        }
    }
}
