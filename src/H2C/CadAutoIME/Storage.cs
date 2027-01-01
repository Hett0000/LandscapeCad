using System;
using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;

namespace CadAutoIME
{
    internal sealed class Settings
    {
        public bool Enabled = true;
        public string Error;
        public static readonly string DirectoryPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"CAD AutoIME");
        internal static string FilePath { get { return Path.Combine(DirectoryPath,"settings.ini"); } }
        public static Settings Load()
        {
            var s = new Settings();
            try {
                if (File.Exists(FilePath)) {
                    string text = File.ReadAllText(FilePath,Encoding.UTF8).Trim();
                    if (text == "Enabled=0") s.Enabled = false;
                    else if (text != "Enabled=1") { s.Enabled = false; s.Error = "配置格式无效，已暂停；执行 IMEON 重建配置。"; }
                }
            } catch (Exception ex) { s.Enabled = false; s.Error = "无法读取配置: " + ex.GetType().Name; }
            return s;
        }
        public void Save()
        {
            Directory.CreateDirectory(DirectoryPath);
            string temp = FilePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try {
                File.WriteAllText(temp,Enabled ? "Enabled=1" : "Enabled=0",Encoding.UTF8);
                if (File.Exists(FilePath)) File.Replace(temp,FilePath,null); else File.Move(temp,FilePath);
            } finally { if (File.Exists(temp)) File.Delete(temp); }
        }
    }

    internal sealed class Diagnostics : IDisposable
    {
        readonly ConcurrentQueue<string> queue = new ConcurrentQueue<string>();
        readonly Timer timer;
        readonly object sync = new object();
        public volatile bool Enabled;
        public string LastError;
        public readonly string LogPath = Path.Combine(Settings.DirectoryPath,"diagnostic-" + System.Diagnostics.Process.GetCurrentProcess().Id + ".log");
        public Diagnostics() { timer = new Timer(delegate { Flush(); },null,Timeout.Infinite,Timeout.Infinite); }
        public void Write(string code, string details)
        {
            if (!Enabled || queue.Count >= 2048) return;
            queue.Enqueue(DateTime.UtcNow.ToString("O",CultureInfo.InvariantCulture) + " " + code + " " + details);
            try {timer.Change(250,Timeout.Infinite);} catch(ObjectDisposedException) {}
        }
        public void Error(string error) { LastError = error; Write("ERROR",error); }
        void Flush()
        {
            if (queue.IsEmpty) return;
            lock(sync) {
                var b = new StringBuilder(); string line;
                while(queue.TryDequeue(out line)) b.AppendLine(line);
                try {
                    Directory.CreateDirectory(Settings.DirectoryPath);
                    if (File.Exists(LogPath) && new FileInfo(LogPath).Length > 2 * 1024 * 1024) {
                        if(File.Exists(LogPath + ".old")) File.Delete(LogPath + ".old");
                        File.Move(LogPath,LogPath + ".old");
                    }
                    File.AppendAllText(LogPath,b.ToString(),Encoding.UTF8);
                } catch (Exception ex) { LastError = "诊断文件写入失败: " + ex.GetType().Name; }
            }
        }
        public void Dispose() { timer.Dispose(); Flush(); }
    }
}
