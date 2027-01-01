using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Runtime;
using Registry = Microsoft.Win32.Registry;
using RegistryValueKind = Microsoft.Win32.RegistryValueKind;
using CadApp = Autodesk.AutoCAD.ApplicationServices.Core.Application;

[assembly: ExtensionApplication(typeof(CadPlugins.LandscapeCad.ShortcutExtension))]

namespace CadPlugins.LandscapeCad
{
    public sealed class UserPreferences
    {
        public int DecimalPlaces { get; set; } = 2;
        public bool CheckUpdates { get; set; } = true;
        public bool AttributeInPlace { get; set; } = AttributeInPlaceEditor.UserSettings.LegacyDefault();
        public Dictionary<string,string> Shortcuts { get; set; } = new Dictionary<string,string>();
        internal int Precision => Math.Max(0, Math.Min(6, DecimalPlaces));

        private static string Key
        {
            get
            {
                var profile = Convert.ToString(CadApp.GetSystemVariable("CPROFILE")) ?? "";
                return CadHost.ProfileKey + Convert.ToBase64String(Encoding.UTF8.GetBytes(profile));
            }
        }

        internal static UserPreferences Read()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(Key))
                {
                    if (key?.GetValue("Settings") is string json)
                        return new ProjectJson().Deserialize<UserPreferences>(json) ?? new UserPreferences();
                }
            }
            catch (System.Exception error) when (error is IOException || error is UnauthorizedAccessException ||
                error is System.Security.SecurityException || error is ArgumentException || error is InvalidOperationException)
            {
                System.Diagnostics.Trace.WriteLine(error.Message);
            }
            return new UserPreferences();
        }

        internal void Save()
        {
            using (var key = Registry.CurrentUser.CreateSubKey(Key))
                key.SetValue("Settings", new ProjectJson().Serialize(this), RegistryValueKind.String);
        }

        internal static void ValidateShortcuts(Dictionary<string,string> shortcuts, Database db)
        {
            var occupied = new HashSet<string>(Sidebar.ShortcutCommands.Select(c=>c.Command),StringComparer.OrdinalIgnoreCase)
                { "QQ","LANDSCAPECAD","IMPORTSVG","MAKEBLOCKUNIQUE","LSIMEPANEL","AIPON","AIPOFF","AIPSTATUS","AIPEDIT" };
            var inherited=H2cTools.ModuleAliases();
            occupied.UnionWith(inherited.Where(p=>!shortcuts.ContainsKey(p.Key)).Select(p=>p.Value));
            string file = null;
            try { file = HostApplicationServices.Current.FindFile("acad.pgp", db, FindFileHint.Default); }
            catch (Autodesk.AutoCAD.Runtime.Exception) { }
            if (!string.IsNullOrEmpty(file) && File.Exists(file))
            {
                foreach (var row in File.ReadLines(file))
                {
                    var match = Regex.Match(row, @"^\s*([A-Za-z][A-Za-z0-9_]*)\s*,\s*\*");
                    if (match.Success) occupied.Add(match.Groups[1].Value);
                }
            }
            foreach (var pair in shortcuts)
            {
                var alias=pair.Value;
                if(alias=="") continue; // A cleared legacy H2C shortcut masks its inherited value.
                if (!Regex.IsMatch(alias, @"\A[A-Z][A-Z0-9_]{0,19}\z"))
                    throw new InvalidOperationException("快捷键须以英文字母开头，可包含字母、数字或下划线，最多 20 字符。");
                if (alias.StartsWith("LANDCAD_", StringComparison.Ordinal) || !occupied.Add(alias))
                    throw new InvalidOperationException("快捷键重复或已被占用：" + alias);
            }
        }
    }

    public sealed class ShortcutExtension : IExtensionApplication
    {
        private readonly SelectedLabelScale labelScale = new SelectedLabelScale();
        private Document pendingDocument;
        private string pendingCommand;

        public void Initialize()
        {
#if NETCOREAPP
            // Legacy PAT files, GBK coordinate lists and PDFsharp use Windows code pages.
            System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
#endif
            PavingGrips.Register();
            IndexGrips.Register();
            PointLabelGrips.Register();
            PointLabelRotation.Register();
            PointLabelSnaps.Register();
            PolylineLabelLink.Register();
            PointScheduleDoubleClick.Register();
            foreach (Document doc in CadApp.DocumentManager) doc.UnknownCommand += Unknown;
            CadApp.DocumentManager.DocumentCreated += Created;
            CadApp.DocumentManager.DocumentToBeDestroyed += Closing;
            CadApp.Idle += Idle;
            if (CadHost.ProcessName.Equals("acad",StringComparison.OrdinalIgnoreCase))
                CadApp.Idle += ShowSidebarOnce;
        }

        private void ShowSidebarOnce(object sender, EventArgs args)
        {
            var doc = CadApp.DocumentManager.MdiActiveDocument;
            if (doc == null || !doc.Editor.IsQuiescent || !string.IsNullOrEmpty(doc.CommandInProgress)) return;
            CadApp.Idle -= ShowSidebarOnce;
            try
            {
                var input=ImeRuntime.StartupInput();
                if(input!=null)doc.SendStringToExecute(input,false,false,false);
            }
            catch (System.Exception error)
            {
                doc.Editor.WriteMessage("\n自动加载输入法组件失败。"+error.Message);
            }
            try
            {
                Sidebar.OpenOnStartup();
                if (UserPreferences.Read().CheckUpdates) UpdateNotice.Start();
            }
            catch (System.Exception error)
            {
                doc.Editor.WriteMessage("\n无法自动显示景观菜单，请用 LANDSCAPECAD 重试。"+error.Message);
            }
        }

        public void Terminate()
        {
            UpdateNotice.Stop();
            CadApp.Idle -= ShowSidebarOnce;
            labelScale.Detach(CadApp.DocumentManager.MdiActiveDocument);
            PointScheduleDoubleClick.Unregister();
            PolylineLabelLink.Unregister();
            PointLabelSnaps.Unregister();
            PointLabelRotation.Unregister();
            PavingGrips.Unregister();
            IndexGrips.Unregister();
            PointLabelGrips.Unregister();
            CadApp.Idle -= Idle;
            CadApp.DocumentManager.DocumentCreated -= Created;
            CadApp.DocumentManager.DocumentToBeDestroyed -= Closing;
            foreach (Document doc in CadApp.DocumentManager) doc.UnknownCommand -= Unknown;
        }

        private void Created(object sender, DocumentCollectionEventArgs args) => args.Document.UnknownCommand += Unknown;

        private void Closing(object sender, DocumentCollectionEventArgs args)
        {
            inspectedStyles.Remove(args.Document);
            args.Document.UnknownCommand -= Unknown;
            LabelGripEdit.Forget(args.Document);
            PavingGrips.Forget(args.Document.Database);
            PointLabelGrips.Forget(args.Document.Database);
            labelScale.Detach(args.Document);
            TangentPlotScale.Forget(args.Document);
            if (pendingDocument == args.Document) Clear();
        }

        private void Clear()
        {
            pendingDocument = null;
            pendingCommand = null;
        }

        private void Unknown(object sender, UnknownCommandEventArgs args)
        {
            var keys=UserPreferences.Read().Shortcuts ?? new Dictionary<string,string>();
            var command = keys.FirstOrDefault(pair =>
                string.Equals(pair.Value, args.GlobalCommandName, StringComparison.OrdinalIgnoreCase)).Key;
            if(command==null) command=H2cTools.ModuleAliases().FirstOrDefault(pair=>
                !keys.ContainsKey(pair.Key) && string.Equals(pair.Value,args.GlobalCommandName,StringComparison.OrdinalIgnoreCase)).Key;
            if (command == null || !Sidebar.ShortcutCommands.Any(option => option.Command == command)) return;
            pendingDocument = sender as Document ?? CadApp.DocumentManager.MdiActiveDocument;
            pendingCommand = command;
        }

        private readonly HashSet<Document> inspectedStyles=new HashSet<Document>();
        private void CheckStylesOnOpen()
        {
            var active=CadApp.DocumentManager.MdiActiveDocument;
            if(active==null || inspectedStyles.Contains(active) || !active.Editor.IsQuiescent ||
                !string.IsNullOrEmpty(active.CommandInProgress))return;
            try
            {
                var db=active.Database;
                using(var tx=db.TransactionManager.StartOpenCloseTransaction())
                {
                    var changes=TangentTextStyles.Names.Select(n=>TangentTextStyles.Inspect(db,tx,n))
                        .Where(s=>!s.Missing && (s.NeedsChange || s.Blocked)).Select(s=>s.Name).ToArray();
                    if(changes.Length>0)active.Editor.WriteMessage("\n景观插件：{0} 与内置样式不同，已保留图中设置。可用「文字样式修复」检查。\n",string.Join("、",changes));
                }
                inspectedStyles.Add(active);
            }
            catch(System.Exception e){System.Diagnostics.Trace.WriteLine(e.Message);inspectedStyles.Add(active);}
        }

        private void Idle(object sender, EventArgs args)
        {
            labelScale.Poll();
            CheckStylesOnOpen();
            var doc = pendingDocument;
            if (doc == null) return;
            if (doc != CadApp.DocumentManager.MdiActiveDocument) { Clear(); return; }
            if (!doc.Editor.IsQuiescent || !string.IsNullOrEmpty(doc.CommandInProgress)) return;
            var command = pendingCommand;
            Clear();
            try { doc.SendStringToExecute(H2cTools.Input(command), false, false, false); }
            catch (System.Exception error) { doc.Editor.WriteMessage("\n快捷键执行失败：" + error.Message); }
        }
    }
}
