using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace CadPlugins.LandscapeCad
{
    internal static class PluginUpdates
    {
        internal const string Repository="https://github.com/Hett0000/LandscapeCad";
        internal const string Releases=Repository+"/releases";
        private const string Latest="https://api.github.com/repos/Hett0000/LandscapeCad/releases/latest";
        internal static readonly Version Current=Version.Parse(typeof(PluginUpdates).Assembly.GetName().Version.ToString(3));
        private static readonly HttpClient Client=CreateClient();

        private static HttpClient CreateClient()
        {
            var client=new HttpClient(new HttpClientHandler { AllowAutoRedirect=false, UseCookies=false })
                { Timeout=TimeSpan.FromSeconds(30), MaxResponseContentBufferSize=2*1024*1024 };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("LandscapeCad/"+Current);
            return client;
        }

        internal sealed class Asset
        {
            public string name {get;set;}
            public string digest {get;set;}
            public long size {get;set;}
            public string browser_download_url {get;set;}
        }
        internal sealed class Release
        {
            public string tag_name {get;set;}
            public string body {get;set;}
            public bool draft {get;set;}
            public bool prerelease {get;set;}
            public Asset[] assets {get;set;}
            internal Version Version;
            internal Asset Installer;
        }

        internal static Release Parse(string json)
        {
            var release=new ProjectJson().Deserialize<Release>(json);
            if(release==null || release.draft || release.prerelease ||
               !Regex.IsMatch(release.tag_name??"", @"\Av(0|[1-9]\d{0,7})\.(0|[1-9]\d{0,7})\.(0|[1-9]\d{0,7})\z") ||
               !Version.TryParse(release.tag_name.Substring(1),out release.Version))
                throw new InvalidDataException("GitHub 未返回有效的正式版本。");
            var file="LandscapeCad-"+release.Version+"-AutoCAD2020-2026-Setup.exe";
            var url=Releases+"/download/"+release.tag_name+"/"+file;
            release.Installer=release.assets?.SingleOrDefault(a=>a!=null && a.name==file &&
                a.browser_download_url==url && a.size>0 && a.size<=256*1024*1024 &&
                Regex.IsMatch(a.digest??"",@"\Asha256:[0-9a-fA-F]{64}\z"));
            return release;
        }

        internal static async Task<Release> Check(CancellationToken token)
        {
            using(var timeout=CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                timeout.CancelAfter(TimeSpan.FromSeconds(15));
                using(var reply=await Client.GetAsync(Latest,timeout.Token).ConfigureAwait(false))
                {
                    if(reply.StatusCode==HttpStatusCode.Forbidden || (int)reply.StatusCode==429)
                        throw new InvalidOperationException("GitHub 暂时限制了访问，请稍后重试。");
                    if(reply.StatusCode!=HttpStatusCode.OK)throw new HttpRequestException("GitHub 返回 "+(int)reply.StatusCode);
                    return Parse(await reply.Content.ReadAsStringAsync().ConfigureAwait(false));
                }
            }
        }

        // Keep redirect handling local to this client. Never change CAD's HTTP/TLS settings.
        private static async Task<HttpResponseMessage> OpenAsset(string url,CancellationToken token)
        {
            var uri=new Uri(url);
            for(int i=0;i<5;i++)
            {
                var response=await Client.GetAsync(uri,HttpCompletionOption.ResponseHeadersRead,token).ConfigureAwait(false);
                if(response.StatusCode==HttpStatusCode.OK)return response;
                using(response)
                {
                    var next=response.Headers.Location;
                    if((int)response.StatusCode<300 || (int)response.StatusCode>=400 || next==null)
                        throw new HttpRequestException("安装包下载失败，HTTP "+(int)response.StatusCode);
                    uri=new Uri(uri,next);
                    if(uri.Scheme!="https" || !uri.IsDefaultPort || uri.UserInfo.Length!=0 ||
                        (uri.Host!="release-assets.githubusercontent.com" && uri.Host!="objects.githubusercontent.com"))
                        throw new InvalidDataException("下载跳转地址不属于 GitHub 发布服务。");
                }
            }
            throw new InvalidDataException("GitHub 下载跳转次数过多。");
        }

        internal static async Task CopyVerified(Stream input,FileStream output,Asset asset,Action<int> progress,CancellationToken token)
        {
            byte[] buffer=new byte[81920];
            long total=0;
            int read;
            while((read=await input.ReadAsync(buffer,0,buffer.Length,token).ConfigureAwait(false))!=0)
            {
                total+=read;
                if(total>asset.size)throw new InvalidDataException("安装包大小异常。");
                await output.WriteAsync(buffer,0,read,token).ConfigureAwait(false);
                progress((int)(total*99/asset.size));
            }
            token.ThrowIfCancellationRequested();
            output.Position=0;
            using(var sha=SHA256.Create())
            {
                string digest="sha256:"+BitConverter.ToString(sha.ComputeHash(output)).Replace("-","");
                if(total!=asset.size || !digest.Equals(asset.digest,StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("安装包校验失败，已取消安装。");
            }
        }

        // .NET Framework rejects alternate data stream paths before calling Windows.
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true,ExactSpelling=true)]
        private static extern SafeFileHandle CreateFileW(string name,uint access,uint share,IntPtr security,
            uint creation,uint attributes,IntPtr template);

        internal static void MarkDownloaded(string file)
        {
            const uint GenericWrite=0x40000000, CreateAlways=2, Normal=0x80;
            using(var handle=CreateFileW(file+":Zone.Identifier",GenericWrite,0,IntPtr.Zero,CreateAlways,Normal,IntPtr.Zero))
            {
                if(handle.IsInvalid)throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
                byte[] mark=Encoding.ASCII.GetBytes("[ZoneTransfer]\r\nZoneId=3\r\n");
                using(var stream=new FileStream(handle,FileAccess.Write))stream.Write(mark,0,mark.Length);
            }
        }

        internal static async Task<string> Download(Release release,Action<int> progress,CancellationToken token)
        {
            var asset=release.Installer??throw new InvalidOperationException("该版本尚无可校验的安装包。");
            var folder=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "LandscapeCad","Updates",Guid.NewGuid().ToString("N"));
            string path=Path.Combine(folder,asset.name);
            Directory.CreateDirectory(folder);
            try
            {
                using(var timeout=CancellationTokenSource.CreateLinkedTokenSource(token))
                {
                    timeout.CancelAfter(TimeSpan.FromMinutes(10));
                    using(var response=await OpenAsset(asset.browser_download_url,timeout.Token).ConfigureAwait(false))
                    using(var input=await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                    using(var output=new FileStream(path+".part",FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None,81920,true))
                    using(timeout.Token.Register(input.Dispose))
                        await CopyVerified(input,output,asset,progress,timeout.Token).ConfigureAwait(false);
                }
                token.ThrowIfCancellationRequested();
                MarkDownloaded(path+".part");
                File.Move(path+".part",path);
                progress(100);
                return path;
            }
            catch
            {
                try { File.Delete(path+".part");Directory.Delete(folder); } catch (IOException) {}
                throw;
            }
        }

        internal static void Launch(string path,Asset asset)
        {
            // Recheck while holding a read lock through the ShellExecute handoff.
            using(var file=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.Read))
            using(var sha=SHA256.Create())
            {
                var digest="sha256:"+BitConverter.ToString(sha.ComputeHash(file)).Replace("-","");
                if(file.Length!=asset.size || !digest.Equals(asset.digest,StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("安装包已更改，请重新下载。");
                using(var process=Process.Start(new ProcessStartInfo(path,"/FROMCAD=1") { UseShellExecute=true,WorkingDirectory=Path.GetDirectoryName(path) }))
                    if(process==null)throw new InvalidOperationException("无法启动安装程序，请重试。");
            }
        }
    }
}
