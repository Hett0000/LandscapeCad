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

    internal sealed partial class SystemSettingsForm
    {
        private readonly Button checkNow=ActionButton("检查更新",108);
        private readonly Button install=ActionButton("下载更新",124,true);
        private readonly Label latest=Caption("尚未检查",Ink);
        private readonly Label updateState=new Label{Name="UpdateStatus",Dock=DockStyle.Fill,TextAlign=ContentAlignment.MiddleLeft,
            AutoEllipsis=true,UseMnemonic=false};
        private readonly ProgressBar progress=new ProgressBar{Dock=DockStyle.Fill,Margin=new Padding(3,0,16,4),Visible=false};
        private readonly TextBox notes=new TextBox{Name="ReleaseNotes",ReadOnly=true,Multiline=true,Dock=DockStyle.Fill,
            ScrollBars=ScrollBars.Vertical,BorderStyle=BorderStyle.None,BackColor=Paper,ForeColor=Ink};
        private readonly System.Windows.Forms.Timer updateTimer=new System.Windows.Forms.Timer{Interval=120};
        private CancellationTokenSource pending;
        private Task<PluginUpdates.Release> check;
        private Task<string> download;
        private PluginUpdates.Release release;
        private volatile int percent;
        private string installerPath;
        private bool launchRequested;

        internal Func<CancellationToken,Task<PluginUpdates.Release>> CheckRelease=PluginUpdates.Check;
        internal Func<PluginUpdates.Release,Action<int>,CancellationToken,Task<string>> DownloadRelease=PluginUpdates.Download;

        private Control ProjectLink(string title,string url)
        {
            var link=new LinkLabel{Text=title,AutoSize=true,Anchor=AnchorStyles.Right,
                LinkBehavior=LinkBehavior.HoverUnderline,LinkColor=Teal,ActiveLinkColor=Ink};
            link.LinkClicked+=(s,e)=>{
                try{Process.Start(new ProcessStartInfo(url){UseShellExecute=true})?.Dispose();}
                catch(Exception){MessageBox.Show(this,"请在浏览器中打开\n"+url,title,MessageBoxButtons.OK,MessageBoxIcon.Information);}
            };
            return link;
        }

        private Control UpdatesPage()
        {
            var page=LayoutFor(new[]{0},76,58,32,0,50);
            page.Padding=new Padding(0,14,0,0);
            var versions=LayoutFor(new[]{0,0,-1},0);
            versions.BackColor=Paper;versions.Padding=new Padding(12,6,12,6);
            versions.Margin=new Padding(3,0,3,0);
            Control VersionColumn(string title,Label value)
            {
                var col=LayoutFor(new[]{0},26,0);
                col.Controls.Add(Caption(title,Muted));
                value.Font=bold;
                col.Controls.Add(value);
                return col;
            }
            versions.Controls.Add(VersionColumn("当前版本",Caption("LandscapeCad  "+PluginUpdates.Current,Ink)));
            latest.Name="LatestVersion";
            versions.Controls.Add(VersionColumn("最新正式版",latest));
            checkNow.Name="CheckNow";
            checkNow.Click+=(s,e)=>{
                if(pending!=null){
                    pending.Cancel();checkNow.Enabled=false;
                    updateState.Text="正在取消…";
                }
                else StartUpdate(false);
            };
            versions.Controls.Add(checkNow);
            page.Controls.Add(versions);

            var actions=LayoutFor(new[]{0,-1},0);
            var state=LayoutFor(new[]{0},0,13);
            updateState.Text=UpdateNotice.Available?"发现新版本，点击「检查更新」查看详情。":"从 GitHub 检查正式版更新。";
            state.Controls.Add(updateState);state.Controls.Add(progress);
            actions.Controls.Add(state);
            install.Name="InstallUpdate";install.Visible=false;
            install.Click+=(s,e)=>{
                if(installerPath==null){StartUpdate(true);return;}
                Finish();
                launchRequested=DialogResult==DialogResult.OK;
            };
            actions.Controls.Add(install);
            page.Controls.Add(actions);

            var heading=Heading("更新说明");heading.ForeColor=Teal;
            page.Controls.Add(heading);
            var detail=LayoutFor(new[]{0},0);
            detail.Padding=new Padding(12,9,5,8);detail.Margin=new Padding(3,0,3,0);detail.BackColor=Paper;
            notes.Text="检查更新后，这里会显示最新正式版的更新内容。\r\n\r\n下载并校验通过后，点击「启动安装程序」将保存设置并关闭此窗口。请保存全部图纸，退出 CAD 和天正后再继续安装。";
            detail.Controls.Add(notes);page.Controls.Add(detail);
            var auto=LayoutFor(new[]{-1,0},0);
            auto.Controls.Add(checkUpdates);
            auto.Controls.Add(Caption("每天首次启动 CAD 时检查，发现新版后在命令行提示。",Muted));
            page.Controls.Add(auto);
            updateTimer.Tick+=(s,e)=>PollUpdate();
            return page;
        }

        internal void OpenUpdates()
        {
            SwitchPage(3);
            StartUpdate(false);
        }

        private void StartUpdate(bool downloading)
        {
            if(pending!=null)return;
            pending=new CancellationTokenSource();
            var token=pending.Token;
            checkNow.Text=downloading?"取消下载":"取消检查";
            install.Visible=false;
            updateState.ForeColor=Ink;
            progress.Style=downloading?ProgressBarStyle.Continuous:ProgressBarStyle.Marquee;
            progress.Visible=true;progress.Value=percent=0;
            if(downloading){
                updateState.Text="正在下载安装包…";
                var selected=release;
                download=Task.Run(()=>DownloadRelease(selected,n=>percent=n,token),token);
            }
            else{
                updateState.Text="正在检查 GitHub 正式版…";
                check=Task.Run(()=>CheckRelease(token),token);
            }
            updateTimer.Start();
        }

        private void ShowAction()
        {
            install.Text=installerPath==null?"下载更新":"启动安装程序";
            install.Visible=release?.Installer!=null && release.Version>PluginUpdates.Current;
        }

        // Only the CAD dialog thread updates controls. Switching categories keeps the transfer alive.
        internal void PollUpdate()
        {
            if(pending==null)return;
            if(download!=null && !pending.IsCancellationRequested){
                progress.Value=percent;
                updateState.Text=percent>=99?"正在校验安装包…":"正在下载 "+release.Version+"    "+percent+"%";
            }
            if(download!=null ? !download.IsCompleted : !check.IsCompleted)return;
            updateTimer.Stop();
            checkNow.Text="重新检查";checkNow.Enabled=true;
            progress.Visible=false;
            try{
                if(pending.IsCancellationRequested){
                    updateState.Text=download==null?"已取消检查。":"已取消下载。";
                    return;
                }
                if(download!=null){
                    installerPath=download.GetAwaiter().GetResult();
                    ShowVerified();
                    return;
                }
                var result=check.GetAwaiter().GetResult();
                if(result.Installer==null || release?.Version!=result.Version ||
                    release.Installer?.digest!=result.Installer.digest || release.Installer?.size!=result.Installer.size)
                    installerPath=null;
                release=result;
                latest.Text=release.Version.ToString();
                latest.ForeColor=release.Version>PluginUpdates.Current?Teal:Ink;
                var body=(release.body??"").Trim();
                notes.Text=body.Length==0?"此版本未提供更新说明。":System.Text.RegularExpressions.Regex
                    .Replace(body,@"(?m)^#{1,6} +","").Replace("**","").Replace("\x60","").Replace("\r\n","\n").Replace("\n","\r\n");
                if(release.Version<=PluginUpdates.Current)
                    updateState.Text=release.Version==PluginUpdates.Current?"当前已是最新版本。":"当前版本高于 GitHub 最新正式版。";
                else if(release.Installer==null)
                    updateState.Text="发现新版，尚无可校验的安装包，请查看 GitHub 发布页。";
                else if(installerPath!=null)ShowVerified();
                else{
                    updateState.ForeColor=Teal;
                    updateState.Text="发现新版本 "+release.Version+"    ·    安装包 "+(release.Installer.size/1048576.0).ToString("0.0")+" MB";
                }
            }
            catch(Exception error){
                updateState.ForeColor=Color.Firebrick;
                updateState.Text=error is OperationCanceledException?"连接超时，请重试。":"更新未完成。"+error.Message;
            }
            finally{
                pending.Dispose();pending=null;
                download=null;check=null;
                ShowAction();
            }
        }

        private void ShowVerified()
        {
            progress.Value=100;progress.Visible=true;
            updateState.ForeColor=Teal;
            updateState.Text="校验通过。启动后将关闭设置，请保存图纸并退出 CAD 和天正。";
        }

        internal bool TryLaunchInstaller(Action<string,PluginUpdates.Asset> launch)
        {
            if(!launchRequested)return true;
            launchRequested=false;
            try{launch(installerPath,release.Installer);return true;}
            catch(Exception error){
                DialogResult=DialogResult.None;
                if(error is System.IO.IOException || error is System.IO.InvalidDataException)installerPath=null;
                progress.Visible=false;
                updateState.ForeColor=Color.Firebrick;
                updateState.Text="未启动安装程序。"+error.Message;
                ShowAction();
                return false;
            }
        }

        protected override void Dispose(bool disposing)
        {
            if(disposing){
                updateTimer.Dispose();
                pending?.Cancel();pending?.Dispose();pending=null;
            }
            base.Dispose(disposing);
        }
    }
}
