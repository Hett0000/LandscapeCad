using System;
using System.Linq;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Runtime;
using CadApp = Autodesk.AutoCAD.ApplicationServices.Application;

namespace CadPlugins.LandscapeCad
{
    public sealed partial class Commands
    {
        internal static string ScaleSource(ProjectSettings settings) =>
            settings.TangentScale.HasValue ? "天正" : TangentPlotScale.IsLoaded ? "独立（天正比例不可读）" : "独立";

        private static void ShowPlotScale(Editor ed, ProjectSettings settings) =>
            ed.WriteMessage("\n本图{0}出图比例 1:{1:G}。", ScaleSource(settings), settings.ActiveScale);

        [LispFunction("LANDCAD_SCALE_RESULT")]
        public static void ConfirmTangentScale(ResultBuffer args) => TangentPlotScale.Complete(args);

        private static void SavePlotSettings(Document doc, Database db, Editor ed, ProjectSettings settings, double ratio, bool sync = true, bool updateEdges = false)
        {
            void Save()
            {
                using (var tx = db.TransactionManager.StartTransaction())
                {
                    if (updateEdges) PavingModule.SyncEdgeStyle(db,tx,settings);
                    Drawing.SaveSettings(db, tx, settings);
                    tx.Commit();
                }
                if (updateEdges) ed.Regen();
                ShowPlotScale(ed, settings);
            }
            if (sync) TangentPlotScale.Apply(doc, settings, ratio, Save);
            else Save();
        }

        [CommandMethod("LANDCAD_SCALE", CommandFlags.Modal)]
        public void Scale() => Run((doc, db, ed) =>
        {
            ProjectSettings settings;
            using (var tx = db.TransactionManager.StartOpenCloseTransaction()) settings = Settings(db, tx, false);
            var scale = AskNumber(ed, $"{ScaleSource(settings)}出图比例，输入 1:N 的分母 N", settings.ActiveScale);
            SavePlotSettings(doc, db, ed, settings, scale);
        }, false);

        [CommandMethod("LANDCAD_DRAWSET", CommandFlags.Modal)]
        public void DrawingSettings() => Run((doc, db, ed) =>
        {
            ProjectSettings settings;
            using (var tx = db.TransactionManager.StartOpenCloseTransaction())
                settings = Settings(db, tx, false);
            void LoadStyles(SettingsForm form)
            {
                using (var tx = db.TransactionManager.StartOpenCloseTransaction())
                {
                    var table = (TextStyleTable)tx.GetObject(db.TextStyleTableId, OpenMode.ForRead);
                    var fonts = table.Cast<ObjectId>().Select(id => (TextStyleTableRecord)tx.GetObject(id, OpenMode.ForRead))
                        .Where(style => !style.IsDependent && !style.IsShapeFile)
                        .ToDictionary(style => style.Name, style => System.IO.Path.GetFileName(style.FileName), StringComparer.OrdinalIgnoreCase);
                    foreach(var name in TangentTextStyles.Names)
                        if(!fonts.ContainsKey(name))fonts.Add(name,TangentTextStyles.Font(name)+" · 按需加载");
                    form.LoadTextStyles(settings, TangentTextStyles.Dimension, fonts);
                }
            }
            var ratio = settings.ActiveScale;
            var previousUnits = settings.MillimetersPerUnit;
            var preferences=UserPreferences.Read();
            int precision=preferences.Precision;
            using (var form = SettingsForm.Drawing(settings, precision, (value,digits) =>
            {
                var height = settings.PaperTextHeight * value / settings.MillimetersPerUnit;
                var tableHeight = settings.PaperTableHeight * value / settings.MillimetersPerUnit;
                if (!(height > 0) || double.IsInfinity(height) || !(tableHeight > 0) || double.IsInfinity(tableHeight))
                    throw new InvalidOperationException("绘图单位和出图比例产生了无效的字高。");
                ratio = value;
                precision=digits;
            }))
            {
                while (true)
                {
                    LoadStyles(form);
                    form.DialogResult = System.Windows.Forms.DialogResult.None;
                    var result = CadApp.ShowModalDialog(form);
                    if (result == System.Windows.Forms.DialogResult.OK) break;
                    if (result == System.Windows.Forms.DialogResult.Yes)
                    {
                        RepairStyles(db,ed);
                        continue;
                    }
                    if (result != System.Windows.Forms.DialogResult.Retry) return;
                    // STYLE otherwise runs its command-line variant when called from a command.
                    try
                    {
                        Autodesk.AutoCAD.Internal.Utils.InitDialog(true);
                        ed.Command("_.STYLE");
                    }
                    catch (Autodesk.AutoCAD.Runtime.Exception error) when (error.ErrorStatus == ErrorStatus.UserBreak) { }
                }
            }
            var changed = Math.Abs(ratio - settings.ActiveScale) > 1e-9 || Math.Abs(previousUnits - settings.MillimetersPerUnit) > 1e-9;
            SavePlotSettings(doc, db, ed, settings, ratio, changed, true);
            if(precision!=preferences.Precision)
            {
                preferences.DecimalPlaces=precision;
                preferences.Save();
            }
        }, false);

        [CommandMethod("LANDCAD_UPDATE", CommandFlags.Modal)]
        public void UpdatePlugin()=>ShowSystemSettings(true);

        [CommandMethod("LANDCAD_SYSTEM", CommandFlags.Modal)]
        public void SystemSettings()=>ShowSystemSettings(false);

        private void ShowSystemSettings(bool checkNow) => Run((doc, db, ed) =>
        {
            using (var form = SettingsForm.System(UserPreferences.Read(), next =>
            {
                UserPreferences.ValidateShortcuts(next.Shortcuts, db);
                next.Save();
            }))
            {
                if(checkNow)form.OpenUpdates();
                while(CadApp.ShowModalDialog(form)==System.Windows.Forms.DialogResult.OK)
                {
                    // Only hand off to Windows after the modal settings dialog has returned.
                    if(!form.TryLaunchInstaller(PluginUpdates.Launch))continue;
                    var input=form.ImeChanges;
                    if(input.Length>0)doc.SendStringToExecute(input,true,false,false);
                    break;
                }
            }
        }, false);
    }
}
