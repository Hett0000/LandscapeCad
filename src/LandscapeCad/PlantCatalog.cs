using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using Application = Autodesk.AutoCAD.ApplicationServices.Application;

namespace CadPlugins.LandscapeCad
{
    public sealed class PlantLegend
    {
        internal const string DefaultSort = "高度";
        internal const string ManualSort = "手动";
        public string Definition { get; set; }
        public string Code { get; set; }
        public string Name { get; set; }
        public string Form { get; set; } = "乔木";
        public string Foliage { get; set; } = "常绿";
        public string ElevationDefinition { get; set; }
        public string Latin { get; set; }
        public string Diameter { get; set; }
        public string Height { get; set; }
        public string Crown { get; set; }
        public bool Conifer { get; set; }
        public bool FrameworkTree { get; set; }
        public bool ColoredFoliage { get; set; }
        public string Unit { get; set; } = "株";
        public bool Locked { get; set; }
        public int DefaultOrder { get; set; } = int.MaxValue;
        public long ExtractOrder { get; set; }
        public int FileOrder { get; set; } = int.MaxValue;
        internal PlantLegend Copy() => (PlantLegend)MemberwiseClone();
        internal static string AvailableCode(string prefix, IEnumerable<PlantLegend> rows, ISet<string> used, bool copy = false)
        {
            var codes = new HashSet<string>(rows.Select(r => r.Code), StringComparer.OrdinalIgnoreCase);
            int suffix = 1;
            var code = copy ? prefix + "-" + suffix++ : prefix;
            while (codes.Contains(code) || used.Contains(code)) code = prefix + "-" + suffix++;
            return code;
        }
        public string Notes { get; set; }
        public double X { get; set; } = 1;
        public double Y { get; set; } = 1;
        public double Z { get; set; } = 1;
        public double Rotation { get; set; }
        public double SourceSpan { get; set; }
#if NETCOREAPP
        [System.Text.Json.Serialization.JsonIgnore]
#else
        [System.Web.Script.Serialization.ScriptIgnore]
#endif
        public string BlockName { get; set; }
        public override string ToString() => Name + "  ·  " + Code;

        internal DrawingItem Item() => new DrawingItem
        {
            Role = Drawing.Point, Code = Code, Name = Name, Unit = Unit, Form = Form, Foliage = Foliage, Notes = Notes, Latin = Latin,
            Conifer = Conifer, FrameworkTree = FrameworkTree, ColoredFoliage = ColoredFoliage,
            Category = Form == "未分类" ? "UNKNOWN" : Form == "球形" ? "BALL" : (Foliage == "常绿" ? "E" : "D") + (Form == "乔木" ? "T" : "S"),
            Specification = string.Join("，", new[] { Spec("胸/地径", Diameter), Spec("高", Height), Spec("冠幅", Crown) }
                .Where(s => s != null))
        };

        private static string Spec(string label, string value) => string.IsNullOrWhiteSpace(value) ? null : label + value.Trim() + "cm";

        internal static string SortMode(string mode) => string.IsNullOrEmpty(mode) || mode == "默认" ? DefaultSort : mode;

        internal static IEnumerable<PlantLegend> Sort(IEnumerable<PlantLegend> manualOrder, string mode)
        {
            switch (SortMode(mode))
            {
                case ManualSort: return manualOrder;
                case "胸径": return manualOrder.OrderByDescending(r => SizeOf(r.Diameter));
                case "冠幅": return manualOrder.OrderByDescending(r => SizeOf(r.Crown));
                case "图面提取": return manualOrder.OrderBy(r => r.ExtractOrder == 0 ? long.MaxValue : r.ExtractOrder);
                case "文件导入": return manualOrder.OrderBy(r => r.FileOrder);
                default: return manualOrder.OrderByDescending(r => SizeOf(r.Height));
            }
        }

        internal static double SizeOf(string value)
        {
            var match = Regex.Match(value ?? "", @"\d+(?:\.\d+)?");
            return match.Success && double.TryParse(match.Value, NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture, out var size) ? size : double.NegativeInfinity;
        }

        internal double MeasureSpan(ObjectId definition)
        {
            try
            {
                using (var sample = new BlockReference(Point3d.Origin, definition) { ScaleFactors = new Scale3d(X,Y,Z) })
                {
                    var bounds = sample.GeometricExtents;
                    var span = Math.Max(bounds.MaxPoint.X - bounds.MinPoint.X, bounds.MaxPoint.Y - bounds.MinPoint.Y);
                    return span > 0 && !double.IsInfinity(span) ? span : 0;
                }
            }
            catch (Autodesk.AutoCAD.Runtime.Exception) { return 0; }
        }

        internal ObjectId Resolve(Database db)
        {
            if (!long.TryParse(Definition, System.Globalization.NumberStyles.HexNumber, null, out var handle) ||
                !db.TryGetObjectId(new Handle(handle), out var id) || !id.IsValid || id.IsErased) return ObjectId.Null;
            return id;
        }
    }

    internal sealed class PlantLabelCatalog
    {
        private readonly Transaction transaction;
        private readonly ProjectSettings settings;
        private readonly ILookup<string, PlantLegend> legends;
        private readonly bool includeYida;
        private readonly Dictionary<ObjectId, DrawingItem> yida = new Dictionary<ObjectId, DrawingItem>();

        internal PlantLabelCatalog(Transaction transaction, ProjectSettings settings, bool includeYida = false)
        {
            this.transaction = transaction;
            this.settings = settings;
            this.includeYida = includeYida;
            legends = settings.Legends.ToLookup(legend => legend.Definition, StringComparer.OrdinalIgnoreCase);
        }

        internal DrawingItem Read(BlockReference block)
        {
            var item = Drawing.ReadItem(block, transaction, settings);
            if (item?.Role == Drawing.Point) return item;
            if (item?.Role == Drawing.PavingArea) return null;
            var definitionId = DefinitionId(block);
            var definition = definitionId.Handle.ToString();
            var rows = legends[definition];
            var original = rows.FirstOrDefault(row => string.Equals(row.Code, "P" + definition, StringComparison.OrdinalIgnoreCase));
            var legend = original ?? rows.FirstOrDefault();
            if (legend != null) return legend.Item();
            if (!includeYida) return null;
            if (!yida.TryGetValue(definitionId, out var fallback))
            {
                var record = (BlockTableRecord)transaction.GetObject(definitionId, OpenMode.ForRead);
                var plant = record.IsDependent || record.IsFromExternalReference || record.IsFromOverlayReference
                    ? null : YidaPlant.Read(record);
                if (plant != null)
                {
                    plant.Code = "YIDA-" + definition;
                    fallback = plant.Item();
                }
                yida.Add(definitionId, fallback);
            }
            return fallback;
        }

        internal bool MayContain(BlockReference block) => includeYida || !block.ExtensionDictionary.IsNull ||
            legends.Contains(DefinitionId(block).Handle.ToString());

        private static ObjectId DefinitionId(BlockReference block) =>
            block.IsDynamicBlock ? block.DynamicBlockTableRecord : block.BlockTableRecord;
    }

    public sealed partial class Commands
    {
        [CommandMethod("LANDCAD_BLOCKSET", CommandFlags.Modal)]
        public void SetPlantBlocks() => Run((doc, db, ed) =>
        {
            var ids = Select(ed, "选择植物块后回车；直接空格或回车管理本图全部图例：", "INSERT", true);
            EditCatalog(doc, db, ed, ids);
        });

        private static void EditCatalog(Autodesk.AutoCAD.ApplicationServices.Document doc, Database db, Editor ed, ObjectId[] ids,
            PlantLegend importedPlant = null)
        {
            using (var tx = db.TransactionManager.StartTransaction())
            {
                var project = Settings(db, tx, false);
                var model = Drawing.Model(db, tx);
                // A removed legend can still have registered objects using its former code.
                var usedCodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (ObjectId id in model)
                {
                    if (id.IsErased) continue;
                    var item = Drawing.ReadItem(tx.GetObject(id, OpenMode.ForRead) as Entity, tx, project);
                    if (item != null && !string.IsNullOrEmpty(item.Code) &&
                        (item.Role == Drawing.Point || item.Role == Drawing.PlantArea)) usedCodes.Add(item.Code);
                }
                var rows = project.Legends.Select(x => x.Copy()).ToList();
                var originals = rows.ToDictionary(x => x, x => x.Copy());
                var blocks = (BlockTable)tx.GetObject(db.BlockTableId, OpenMode.ForRead);
                var definitions = blocks.Cast<ObjectId>().Select(id => (BlockTableRecord)tx.GetObject(id, OpenMode.ForRead))
                    .Where(b => !b.IsAnonymous && !b.Name.StartsWith(ScheduleIconPrefix, StringComparison.OrdinalIgnoreCase) && !b.IsLayout && !b.IsFromExternalReference && !b.IsDependent)
                    .OrderBy(b => b.Name).ToArray();
                var lookup = definitions.ToDictionary(b => b.Handle.ToString());
                foreach (var legend in rows)
                    legend.BlockName = lookup.TryGetValue(legend.Definition, out var definition) ? definition.Name : "（定义已清理）";
                PlantLegend first = null;
                var selectedDefinitions = ids.Length == 0 ? null : new HashSet<string>();
                foreach (var id in ids)
                {
                    var sample = tx.GetObject(id, OpenMode.ForRead) as BlockReference;
                    if (sample == null || sample.GetType() != typeof(BlockReference) || sample.OwnerId != model.ObjectId ||
                        !sample.Normal.IsEqualTo(Vector3d.ZAxis)) continue;
                    var definitionId = sample.IsDynamicBlock ? sample.DynamicBlockTableRecord : sample.BlockTableRecord;
                    var handle = definitionId.Handle.ToString();
                    if (!lookup.TryGetValue(handle, out var block)) continue;
                    var legend = rows.FirstOrDefault(x => x.Definition == handle);
                    if (legend == null)
                    {
                        legend = importedPlant?.Copy() ?? YidaPlant.Read(block);
                        if (legend == null && sample.IsDynamicBlock) continue;
                        if (legend == null) legend = new PlantLegend { Name = block.Name };
                        legend.Definition = handle;
                        legend.BlockName = block.Name;
                        legend.Code = PlantLegend.AvailableCode("P" + handle, rows, usedCodes);
                        legend.X = sample.ScaleFactors.X;
                        legend.Y = sample.ScaleFactors.Y;
                        legend.Z = sample.ScaleFactors.Z;
                        legend.Rotation = sample.Rotation;
                        legend.SourceSpan = legend.MeasureSpan(definitionId);
                        legend.ExtractOrder = sample.Handle.Value;
                        rows.Add(legend);
                    }
                    selectedDefinitions.Add(handle);
                    if (first == null) first = legend;
                }
                using (var manager = new LegendManager(rows, definitions, first, project.LegendOrder, selectedDefinitions, usedCodes))
                {
                    manager.ValidateRows = () =>
                    {
                        var codes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        foreach (var row in rows)
                        {
                            row.Code = (row.Code ?? "").Trim().ToUpperInvariant();
                            row.Name = (row.Name ?? "").Trim();
                            row.Unit = (row.Unit ?? "").Trim();
                            if (row.Name.Length == 0 || row.Code.Length == 0 || row.Unit.Length == 0)
                                throw new InvalidOperationException("请填写名称、编号和单位。");
                            if (!codes.Add(row.Code)) throw new InvalidOperationException("编号重复：" + row.Code);
                        }
                    };
                    if (Application.ShowModalDialog(manager) != DialogResult.OK) return;
                    project.LegendOrder = manager.Order;
                }
                var changed = rows.Where(r => originals.ContainsKey(r) && !SamePlant(r.Item(), originals[r].Item()))
                    .ToDictionary(r => originals[r].Code, StringComparer.OrdinalIgnoreCase);
                var updates = new Dictionary<ObjectId, PlantLegend>();
                foreach (ObjectId id in model)
                {
                    if (id.IsErased || !(tx.GetObject(id, OpenMode.ForRead) is BlockReference block)) continue;
                    var item = Drawing.ReadItem(block, tx, project);
                    if (item?.Role == Drawing.Point && changed.TryGetValue(item.Code, out var row) &&
                        block.BlockTableRecord.Handle.ToString() == row.Definition) updates.Add(id, row);
                }
                var excluded = new HashSet<ObjectId>(updates.Keys);
                foreach (var row in rows.Where(r => !originals.ContainsKey(r) || changed.ContainsValue(r)))
                    ValidateItem(db, tx, project, row.Item(), excluded);
                project.Legends = rows;
                Drawing.SaveSettings(db, tx, project);
                foreach (var update in updates)
                {
                    var block = (BlockReference)tx.GetObject(update.Key, OpenMode.ForWrite);
                    Drawing.SaveItem(block, update.Value.Item(), tx, project);
                    if (originals[update.Value].Item().Category != update.Value.Item().Category &&
                        (block.Layer.StartsWith("-0LS 绿化-", StringComparison.Ordinal) || LayerMapping.IsPlantLayer(db,tx,block.Layer)))
                        block.LayerId = Drawing.PointLayer(db, tx, update.Value.Item().Category);
                }
                tx.Commit();
                ed.WriteMessage("\n已保存 {0} 项图例，更新 {1} 株；已有标注和表格可用刷新命令更新。", rows.Count, updates.Count);
            }
            PlantPicker.RefreshOpen(doc);
        }

        private static bool SamePlant(DrawingItem a, DrawingItem b) =>
            a.Code == b.Code && a.Name == b.Name && a.Specification == b.Specification && a.Category == b.Category && a.Unit == b.Unit &&
            a.Conifer == b.Conifer && a.FrameworkTree == b.FrameworkTree && a.ColoredFoliage == b.ColoredFoliage;

        [CommandMethod("LANDCAD_LEGEND", CommandFlags.Modal)]
        public void PlaceLegend() => Run((doc, db, ed) => PlantPicker.Open(doc));

        [CommandMethod("LANDCAD_LEGENDPOINT", CommandFlags.Modal)]
        public void PlaceFromPicker() => Run((doc, db, ed) =>
        {
            var picker = PlantPicker.For(doc);
            if (picker == null || picker.Request == null) return;
            try { PlaceSelectedLegend(db, ed, picker); }
            finally { picker.Finish(); }
        });

        internal static void PlaceSelectedLegend(Database db, Editor ed, PlantPicker picker)
        {
            var legend = picker.Request;
            var occupied = new HashSet<Point3d>();
            using (var tx = db.TransactionManager.StartTransaction())
            {
                var project = Settings(db, tx);

                foreach (ObjectId id in Drawing.Model(db, tx))
                    if (!id.IsErased && tx.GetObject(id, OpenMode.ForRead) is BlockReference block &&
                        Drawing.ReadItem(block, tx, project)?.Role == Drawing.Point) occupied.Add(block.Position);
            }
            PlantLegend validated = null;
            int count = 0;
            while (true)
            {
                if (picker.IsDisposed || picker.Request == null) break;
                using (var tx = db.TransactionManager.StartTransaction())
                {
                    var project = Settings(db, tx);
                    BlockReference CreatePreview()
                    {
                        var selected = picker.Request;
                        if (picker.IsDisposed || selected == null) return null;
                        var definition = selected.Resolve(db);
                        if (definition.IsNull) throw new InvalidOperationException("图例已失效，请重新打开布置窗口。");
                        var layer = picker.LayerId(db, tx, selected.Item().Category);
                        var factor = picker.Factor(db, selected, project);
                        return new BlockReference(Point3d.Origin, definition)
                        {
                            ScaleFactors = new Scale3d(selected.X * factor, selected.Y * factor, selected.Z * factor),
                            Rotation = selected.Rotation, LayerId = layer
                        };
                    }
                    using (var cursor = new CursorBlock(ed, CreatePreview, () => picker.PreviewRevision))
                    {
                        var point = ed.GetPoint(new PromptPointOptions("\n" + picker.Request.Name + "：指定种植点，回车或 Esc 结束：") { AllowNone = true });
                        if (point.Status != PromptStatus.OK || picker.IsDisposed || picker.Request == null) break;
                        var position = point.Value.TransformBy(ed.CurrentUserCoordinateSystem);
                        if (occupied.Contains(position)) { ed.WriteMessage("\n该点已有苗木。"); continue; }
                        legend = picker.Request;
                        var item = legend.Item();
                        if (validated != legend) ValidateItem(db, tx, project, item);
                        using (var reference = cursor.At(position))
                        {
                            Drawing.AppendBlock(Drawing.Model(db, tx), tx, reference, reference.LayerId);
                            Drawing.SaveItem(reference, item, tx, project);
                        }
                        occupied.Add(position);
                        validated = legend;
                    }
                    tx.Commit();
                }
                count++;
                ed.UpdateScreen();
            }
            ed.WriteMessage("\n本次已布置 {0} 个植物图块。", count);
        }
    }
}
