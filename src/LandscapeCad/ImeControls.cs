using System;
using System.Drawing;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;
using CadApp = Autodesk.AutoCAD.ApplicationServices.Application;
using AcRuntime = Autodesk.AutoCAD.Runtime;

namespace CadPlugins.LandscapeCad
{
    // CadAutoIME 1.3 is optional and can also have been NETLOADed separately.
    // Only observe an existing instance; commands own state changes and persistence.
    internal static class ImeRuntime
    {
        private static FieldInfo instance;
        private static PropertyInfo enabled;
        private static volatile bool search = true;
        static ImeRuntime()
        {
            AppDomain.CurrentDomain.AssemblyLoad += (s,e) => {
                if (IsAutoIme(e.LoadedAssembly)) search = true;
            };
        }

        private static bool IsAutoIme(Assembly assembly) =>
            assembly.FullName.StartsWith("CadAutoIME,", StringComparison.OrdinalIgnoreCase);

        // Manual NETLOAD does not process the bundle manifest. Load once without
        // issuing IMEON, so AutoIME can restore the user's saved disabled state.
        internal static string StartupInput()
        {
            if(AppDomain.CurrentDomain.GetAssemblies().Any(IsAutoIme))return null;
            var file=System.IO.Path.Combine(CadHost.ToolFolder,CadHost.ImeFile);
            if(!System.IO.File.Exists(file))return null;
            return "(progn (if (not (or (getcname \"IMEON\") (getcname \"IMEOFF\") (getcname \"IMESTATUS\") (getcname \"IMEDEBUG\"))) "+
                "(vl-cmdf \"_.NETLOAD\" \""+file.Replace('\\','/')+"\")) (princ))\n";
        }

        private static object Current()
        {
            if (search)
            {
                search = false;
                var assembly = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(IsAutoIme);
                var plugin = assembly?.GetType("CadAutoIME.Plugin");
                instance = plugin?.GetField("controller", BindingFlags.Static | BindingFlags.NonPublic);
                enabled = instance?.FieldType.GetProperty("Enabled");
            }
            return instance?.GetValue(null);
        }

        internal static bool? Running
        {
            get { var current = Current(); return current == null ? null : enabled?.GetValue(current) as bool?; }
        }

        internal static ImeReport Report()
        {
            var current = Current();
            if (current == null) return null;
            var type = current.GetType();
            var log = type.GetField("Log", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(current);
            var details = type.GetMethod("Status")?.Invoke(current, null) as string;
            if (log == null || details == null) return null;
            return new ImeReport {
                Version = type.Assembly.GetName().Version.ToString(3),
                Running = Running == true,
                Logging = log.GetType().GetField("Enabled")?.GetValue(log) as bool? == true,
                Details = string.Join(Environment.NewLine, details.Split(new[]{"\n","; "}, StringSplitOptions.None)
                    .Select(DisplayField))
            };
        }

        private static string DisplayField(string line)
        {
            if (line.StartsWith("目标: ")) return "目标语言　" + line.Substring(4);
            int split = line.IndexOf('=');
            if (split < 0) return line;
            var name = line.Substring(0, split);
            var value = line.Substring(split+1);
            if (name == "保存开关") return "保存设置　" + (value=="True" ? "开启" : "关闭");
            if (name == "手动覆盖") value = value=="True" ? "是" : "否";
            return name.PadRight(4,'　') + "　" + value;
        }
    }

    internal sealed class ImeReport
    {
        internal string Version, Details;
        internal bool Running, Logging;
    }

    internal static class ImeAction
    {
        internal static void Bind(Button button, ToolTip tips, Action<string> execute)
        {
            button.Name = "ImeAction";
            var refresh = new Timer { Interval = 250 };
            void Sync()
            {
                var active = ImeRuntime.Running == true;
                var command = active ? "IMEOFF" : "IMEON";
                if (Equals(button.Tag, command)) return;
                button.Tag = command;
                button.Text = active ? "关闭切换" : "自动切换";
                tips.SetToolTip(button, H2cTools.Hint(command, button.Text) + " · " + command);
            }

            button.Click += (s,e) => {
                Sync();
                execute((string)button.Tag);
            };
            refresh.Tick += (s,e) => Sync();
            button.HandleCreated += (s,e) => refresh.Enabled = button.Visible;
            button.VisibleChanged += (s,e) => {
                refresh.Enabled = button.Visible;
                if (button.Visible) Sync();
            };
            button.Disposed += (s,e) => refresh.Dispose();
            Sync();
        }
    }

    internal sealed class ImeReportForm : Form
    {
        internal ImeReportForm(ImeReport report)
        {
            Text = "输入法 · 状态与诊断";
            Font = new Font("Microsoft YaHei UI",9f);
            AutoScaleMode = AutoScaleMode.Dpi;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(438,266);
            BackColor = SystemColors.Control;
            var header = new Label {
                Text = report.Running ? "自动切换已开启" : "自动切换已关闭或暂停",
                ForeColor = report.Running ? Color.FromArgb(10,112,86) : SystemColors.ControlText,
                Bounds = new Rectangle(12,7,225,25), TextAlign = ContentAlignment.MiddleLeft
            };
            var version = new Label {
                Text="AutoIME  "+report.Version, ForeColor=SystemColors.GrayText,
                Bounds=new Rectangle(275,7,150,25), TextAlign=ContentAlignment.MiddleRight
            };
            var details = new TextBox {
                Text = report.Details, Multiline = true, ReadOnly = true, WordWrap = true,
                BackColor = Color.White, ScrollBars = ScrollBars.Vertical, TabStop = false,
                Bounds = new Rectangle(12,37,414,180)
            };
            var diagnostic = new Button {
                Name="Diagnostic", Text = report.Logging ? "关闭诊断日志" : "开启诊断日志",
                DialogResult = DialogResult.OK, Bounds = new Rectangle(11,227,111,28)
            };
            var close = new Button {
                Text = "关闭", DialogResult = DialogResult.Cancel, Bounds = new Rectangle(346,227,81,28)
            };
            Controls.AddRange(new Control[]{header,version,details,diagnostic,close});
            AcceptButton = CancelButton = close;
            ActiveControl = close;
        }
    }

    public sealed partial class Commands
    {
        [AcRuntime.CommandMethod("LSIMEPANEL",AcRuntime.CommandFlags.Modal)]
        public void ImePanel()
        {
            // AutoIME restores its saved switch on the first idle after NETLOAD.
            // Wait for that callback before taking the status snapshot.
            CadApp.Idle -= ShowImePanel;
            CadApp.Idle += ShowImePanel;
        }

        private static void ShowImePanel(object sender, EventArgs args)
        {
            CadApp.Idle -= ShowImePanel;
            var doc = Autodesk.AutoCAD.ApplicationServices.Core.Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            try
            {
                var report = ImeRuntime.Report();
                if (report == null)
                {
                    doc.Editor.WriteMessage("\n无法读取输入法组件状态，请检查加载信息。命令 IMEDEBUG 可切换诊断日志。");
                    return;
                }
                using (var dialog = new ImeReportForm(report))
                    if (CadApp.ShowModalDialog(dialog) == DialogResult.OK)
                        doc.SendStringToExecute(H2cTools.Input("IMEDEBUG"),true,false,false);
            }
            catch (Exception ex) { doc.Editor.WriteMessage("\n输入法诊断失败，" + ex.GetBaseException().Message); }
        }
    }
}
