using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using Document = Autodesk.AutoCAD.ApplicationServices.Document;
using DocumentCollectionEventArgs = Autodesk.AutoCAD.ApplicationServices.DocumentCollectionEventArgs;
using CadApp = Autodesk.AutoCAD.ApplicationServices.Application;

namespace CadPlugins.LandscapeCad
{
    internal sealed class GroundNamePicker : Form
    {
        private readonly ListBox list = new ListBox { Dock = DockStyle.Fill, IntegralHeight = false, DisplayMember = "Name" };
        private static GroundNamePicker current;
        private readonly Document document;
        private GroundPlant Plant => list.SelectedItem as GroundPlant;
        internal bool WithArea { get; }
        internal bool Brush { get; private set; }
        internal string ChosenName { get; private set; }
        private bool queued;
        private bool running;

        internal static void Open(Document doc, GroundPlant[] plants, bool withArea, bool brush = false)
        {
            current?.Close();
            current = new GroundNamePicker(doc, plants, withArea) { Brush = brush };
            if (brush) current.Text = "地被刷";
            CadApp.ShowModelessDialog(current);
        }

        internal static GroundPlant Choose(Document doc, GroundPlant[] plants, string title)
        {
            current?.Close();
            using (var form = new GroundNamePicker(doc, plants, false, title))
            {
                if (CadApp.ShowModalDialog(form) != DialogResult.OK) throw new OperationCanceledException();
                return plants.First(p => p.Name == form.ChosenName);
            }
        }

        private GroundNamePicker(Document doc, GroundPlant[] plants, bool withArea, string title = null)
        {
            WithArea = withArea;
            Text = title ?? (withArea ? "地被面积标注" : "地被名称标注");
            document = doc;
            FormBorderStyle = FormBorderStyle.SizableToolWindow;
            MinimizeBox = MaximizeBox = false;
            AutoScaleMode = AutoScaleMode.None;
            MinimumSize = new Size(145, 250);
            MaximumSize = new Size(145, 32767);
            Size = new Size(145, 520);
            Shown += (s,e) => Width = 145;
            Padding = new Padding(7);
            StartPosition = FormStartPosition.CenterParent;
            var preview = new Label { Height = 88, Dock = DockStyle.Top, BackColor = Color.Black, ForeColor = Color.White,
                TextAlign = ContentAlignment.MiddleCenter, Font = new System.Drawing.Font("Microsoft YaHei UI", 14f), AutoEllipsis = true };
            var search = new TextBox { Dock = DockStyle.Top, AccessibleName = "搜索地被名称" };
            Controls.Add(list);
            Controls.Add(search);
            Controls.Add(new Label { Text = "搜索", Dock = DockStyle.Top, Height = 18 });
            Controls.Add(preview);
            void Filter()
            {
                list.DataSource = plants.Where(p => p.Name.IndexOf(search.Text.Trim(), StringComparison.CurrentCultureIgnoreCase) >= 0).ToArray();
                preview.Text = Plant?.Name ?? "";
            }
            list.SelectedIndexChanged += (s,e) => preview.Text = Plant?.Name ?? "";
            search.TextChanged += (s,e) => Filter();
            list.MouseClick += (s,e) =>
            {
                if (e.Button == MouseButtons.Left && list.IndexFromPoint(e.Location) >= 0) Place();
            };
            KeyPreview = true;
            KeyDown += (s,e) =>
            {
                if (e.KeyCode == Keys.Escape) { e.SuppressKeyPress = true; Close(); }
                if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; Place(); }
            };
            if (title != null) { Filter(); return; }
            FormClosed += (s,e) =>
            {
                CadApp.DocumentManager.DocumentActivated -= Changed;
                CadApp.DocumentManager.DocumentToBeDestroyed -= ClosingDocument;
                CadApp.PreTranslateMessage -= BeforeKey;
                if (current == this) current = null;
                if (running && document == CadApp.DocumentManager.MdiActiveDocument)
                    document.SendStringToExecute("\u0003", false, false, false);
            };
            CadApp.PreTranslateMessage += BeforeKey;
            CadApp.DocumentManager.DocumentActivated += Changed;
            CadApp.DocumentManager.DocumentToBeDestroyed += ClosingDocument;
            Filter();
        }

        private void Changed(object sender, DocumentCollectionEventArgs e) { if (e.Document != document) Close(); }
        private void ClosingDocument(object sender, DocumentCollectionEventArgs e) { if (e.Document == document) Close(); }

        private void BeforeKey(object sender, Autodesk.AutoCAD.ApplicationServices.PreTranslateMessageEventArgs e)
        {
            if (!running && e.Message.message == 0x100 && e.Message.wParam.ToInt32() == (int)Keys.Escape &&
                document == CadApp.DocumentManager.MdiActiveDocument && document.Editor.IsQuiescent)
                Close();
        }

        private void Place()
        {
            if (Plant == null || document != CadApp.DocumentManager.MdiActiveDocument) return;
            if (Modal) { ChosenName = Plant.Name; DialogResult = DialogResult.OK; return; }
            if (!running && !queued && !document.Editor.IsQuiescent) return;
            ChosenName = Plant.Name;
            document.Window.Focus();
            if (running || queued) return;
            queued = true;
            try { document.SendStringToExecute("LANDCAD_PLACEGROUNDNAME\n", true, false, false); }
            catch (Autodesk.AutoCAD.Runtime.Exception error)
            {
                queued = false;
                document.Editor.WriteMessage("\n启动地被标注失败：" + error.Message);
            }
        }

        internal static void Repeat(Document doc, Func<GroundNamePicker,bool> placeOne)
        {
            var picker = current;
            if (picker == null || picker.document != doc || !picker.queued) return;
            picker.queued = false;
            picker.running = true;
            try
            {
                while (current == picker && doc == CadApp.DocumentManager.MdiActiveDocument)
                    if (!placeOne(picker)) break;
            }
            catch (OperationCanceledException)
            {
                picker.running = false;
                if (current == picker) picker.Close();
            }
            finally { picker.running = false; }
        }
    }

    public sealed partial class Commands
    {
        [CommandMethod("LANDCAD_GROUNDNAME", CommandFlags.Modal)]
        public void GroundNameLabel() => OpenGroundPicker(false);

        [CommandMethod("LANDCAD_GROUNDAREA", CommandFlags.Modal)]
        public void GroundAreaLabel() => OpenGroundPicker(true);

        private static void OpenGroundPicker(bool withArea) => Run((doc, db, ed) =>
        {
            using (var tx = db.TransactionManager.StartOpenCloseTransaction())
                GroundNamePicker.Open(doc, GroundChoices(db, tx, Settings(db, tx)), withArea);
        });

        private static GroundPlant[] GroundChoices(Database db, Transaction tx, ProjectSettings settings)
        {
            if (settings.GroundPlants.Count == 0)
                ExtractGround(db, tx, settings, Drawing.Model(db, tx).Cast<ObjectId>());
            var plants = settings.GroundPlants.Where(p => !string.IsNullOrWhiteSpace(p.Name)).ToArray();
            if (plants.Length == 0) throw new InvalidOperationException("请先在地被设置中添加地被名称或提取图面标注。");
            return plants;
        }

        [CommandMethod("LANDCAD_PLACEGROUNDNAME", CommandFlags.Modal | CommandFlags.NoHistory)]
        public void PlaceGroundName() => Run((doc, db, ed) =>
            GroundNamePicker.Repeat(doc, picker => picker.Brush
                ? BrushGroundPick(db, ed, picker) : PlaceGroundMark(db, ed, picker)));

        private static bool PlaceGroundMark(Database db, Editor ed, GroundNamePicker picker)
        {
            using (var tx = db.TransactionManager.StartTransaction())
            {
                var settings = Settings(db, tx);
                var model = Drawing.Model(db, tx);
                Curve boundary = null;
                Point3d anchor;
                if (picker.WithArea)
                {
                    boundary = PickAreaBoundary(ed, tx, model, settings, true, out anchor);
                    if (boundary == null) return false;
                }
                else
                {
                    var point = ed.GetPoint(new PromptPointOptions("\n点取地被名称标注的第一点，回车暂停") { AllowNone = true });
                    if (point.Status == PromptStatus.None) return false;
                    if (point.Status != PromptStatus.OK) throw new OperationCanceledException();
                    anchor = point.Value.TransformBy(ed.CurrentUserCoordinateSystem);
                }
                if (picker.IsDisposed) return false;
                // Resolve after the first click so a list change during GetPoint applies immediately.
                if (settings.GroundPlants.Count == 0) ExtractGround(db, tx, settings, model.Cast<ObjectId>());
                var plant = settings.GroundPlants.FirstOrDefault(p => p.Name == picker.ChosenName);
                if (plant == null) throw new InvalidOperationException("地被名称已变更，请重新选择。");
                if (string.IsNullOrEmpty(settings.ProjectId)) Drawing.SaveSettings(db, tx, settings);
                var item = new DrawingItem
                {
                    Role = Drawing.Label, Ground = plant.Copy(), LabelPlacement = LabelPlacement.ViewAligned,
                    GroundLabelMode = boundary == null ? "name" : "ground-area",
                    Sources = boundary == null ? Array.Empty<string>() : new[] { boundary.Handle.ToString() },
                    GroundArea = boundary == null ? 0 : RegionGeometry.SquareMeters(boundary.Area, settings)
                };
                var label = CreateInteractiveLabel(ed, db, tx, model, settings, item,
                    new DrawingItem { Role = Drawing.PlantArea, Name = plant.Name }, anchor, GroundPlantText(item, settings));
                if (picker.IsDisposed) return false;
                plant.Sources.Add(label.Handle.ToString());
                Drawing.SaveSettings(db, tx, settings);
                tx.Commit();
                return true;
            }
        }

        private static Curve PickAreaBoundary(Editor ed, Transaction tx, BlockTableRecord model,
            ProjectSettings settings, bool temporaryOnly, out Point3d anchor)
        {
            anchor = Point3d.Origin;
            using (var picker = new ClosedAreaPicker(ed, tx, model, settings, temporaryOnly))
            {
                if (temporaryOnly && !picker.HasCandidates)
                    throw new InvalidOperationException("请先用「提取选择区域」生成可见的临时灌木边界。");
                var options = new PromptPointOptions(temporaryOnly
                    ? "\n在临时灌木边界内点取第一点，回车暂停" : "\n在要标注的封闭区域内点取第一点")
                    { AllowNone = temporaryOnly };
                ed.PointMonitor += picker.Monitor;
                try
                {
                    while (true)
                    {
                        var input = WithoutPointSnapping(() => ed.GetPoint(options));
                        if (input.Status == PromptStatus.None && temporaryOnly) return null;
                        if (input.Status != PromptStatus.OK) throw new OperationCanceledException();
                        var point = input.Value.TransformBy(ed.CurrentUserCoordinateSystem);
                        var boundary = picker.At(point);
                        if (boundary != null)
                        {
                            anchor = new Point3d(point.X, point.Y, boundary.GeometricExtents.MinPoint.Z);
                            return boundary;
                        }
                        ed.WriteMessage(temporaryOnly ? "\n请点取临时灌木边界内部。" : "\n请点取封闭区域内部。");
                    }
                }
                finally { ed.PointMonitor -= picker.Monitor; }
            }
        }

        [CommandMethod("LANDCAD_CLOSEDAREA", CommandFlags.Modal)]
        public void ClosedAreaLabel() => Run((doc, db, ed) =>
        {
            using (var tx = db.TransactionManager.StartTransaction())
            {
                var settings = Settings(db, tx);
                if (string.IsNullOrEmpty(settings.ProjectId)) Drawing.SaveSettings(db, tx, settings);
                var model = Drawing.Model(db, tx);
                var boundary = PickAreaBoundary(ed, tx, model, settings, false, out var anchor);
                var item = new DrawingItem { Role = Drawing.Label, GroundLabelMode = "area", LabelPlacement = LabelPlacement.ViewAligned,
                    Sources = new[] { boundary.Handle.ToString() }, GroundArea = RegionGeometry.SquareMeters(boundary.Area, settings) };
                var text = ClosedAreaText(item.GroundArea, settings, UserPreferences.Read().Precision);
                CreateInteractiveLabel(ed, db, tx, model, settings, item, new DrawingItem { Role = Drawing.PlantArea }, anchor, text);
                tx.Commit();
            }
        });

        private static string ClosedAreaText(double area, ProjectSettings settings, int precision) =>
            area.ToString("F" + precision) + (settings.ShowGroundCoverLabelUnits ? " m²" : "");

        private static string GroundPlantText(DrawingItem item, ProjectSettings settings)
        {
            if (item.Ground?.Name == null) return null;
            var name = LeaderSymbols.Contents(item.Ground.Name);
            if (item.GroundLabelMode == "length")
                return name + " " + item.GroundLength.ToString("F1") + (settings.ShowGroundCoverLabelUnits ? " m" : "");
            return item.GroundLabelMode == "name" ? name :
                name + " " + ClosedAreaText(item.GroundArea, settings, settings.GroundAreaPrecision);
        }

        internal static double GroundMarkArea(MLeader leader, Transaction tx, ProjectSettings settings, DrawingItem item)
        {
            var curve = Drawing.Find(leader.Database, tx, item.Sources?.FirstOrDefault(), leader.OwnerId) as Curve;
            if (!ClosedAreaPicker.Supported(curve)) return item.GroundArea;
            if (curve is Polyline poly)
            {
                var bed = Drawing.ReadItem(poly, tx, settings);
                if (bed?.Role == Drawing.PlantArea)
                    using (var net = ReadNet(leader.Database, tx, leader.OwnerId, poly, bed))
                        return RegionGeometry.SquareMeters(net.Area, settings);
            }
            return RegionGeometry.SquareMeters(curve.Area, settings);
        }

        private static string GroundMarkText(MLeader leader, Transaction tx, ProjectSettings settings, DrawingItem item, int precision)
        {
            if (item.GroundLabelMode == "length")
            {
                item.GroundLength = GroundLineLength(leader, tx, settings, item);
                return GroundPlantText(item, settings);
            }
            if (item.GroundLabelMode == "name" || item.GroundLabelMode == "ground-area")
            {
                if (item.GroundLabelMode == "ground-area") item.GroundArea = GroundMarkArea(leader, tx, settings, item);
                return GroundPlantText(item, settings);
            }
            var source = Drawing.Find(leader.Database, tx, item.Sources?.FirstOrDefault(), leader.OwnerId) as Curve;
            if (!ClosedAreaPicker.Supported(source)) return null;
            item.GroundArea = RegionGeometry.SquareMeters(source.Area, settings);
            return ClosedAreaText(item.GroundArea, settings, precision);
        }
    }
}
