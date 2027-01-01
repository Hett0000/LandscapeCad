using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using CadApp = Autodesk.AutoCAD.ApplicationServices.Core.Application;

namespace CadPlugins.LandscapeCad
{
    public sealed partial class Commands
    {
        [CommandMethod("LANDCAD_AREATABLE", CommandFlags.Modal)]
        public void AreaTable() => Run((doc, db, ed) =>
        {
            var spec = SelectGroundSchedule(ed);
            using (var tx = db.TransactionManager.StartTransaction())
            {
                var settings = Settings(db, tx);
                var model = Drawing.Model(db, tx);
                CollectGroundSchedule(db, tx, model, settings, spec);
                var position = Point(ed, "指定灌木地被面积表左上角");
                if (string.IsNullOrEmpty(settings.ProjectId)) Drawing.SaveSettings(db, tx, settings);
                var table = new Table { TableStyle = db.Tablestyle, Position = position };
                Drawing.Append(model, tx, table, Drawing.Layer(db, tx, "绿化-苗木表", 0xFFFFFF));
                WritePointSchedule(table, spec.PointSchedule, settings, TableTextStyle(db, tx, settings));
                Drawing.SaveItem(table, spec, tx, settings);
                tx.Commit();
            }
        });

        [CommandMethod("LANDCAD_AREAEXCEL", CommandFlags.Modal)]
        public void AreaExcel() => Run((doc, db, ed) =>
        {
            var spec = SelectGroundSchedule(ed);
            using (var tx = db.TransactionManager.StartOpenCloseTransaction())
                CollectGroundSchedule(db, tx, Drawing.Model(db, tx), Settings(db, tx), spec);
            var path = PointScheduleExcel.Open(spec.PointSchedule);
            ed.WriteMessage("\n已导出 {0} 种地被：{1}", spec.PointSchedule.Rows.Count, path);
        });

        private static DrawingItem SelectGroundSchedule(Editor ed, bool finding = false)
        {
            var data = new PointScheduleData
            {
                GroundSchedule = true, Title = "灌木地被面积表", Scope = "Marks", SortOrder = "地被设置顺序"
            };
            var options = new PromptSelectionOptions { RejectObjectsFromNonCurrentSpace = true };
            void UpdatePrompt()
            {
                var include = data.IncludeNameOnly ? "是" : "否";
                var target = data.Scope == "V" ? "包含标注的闭合线" :
                    data.Scope == "E" ? (finding ? "要查找的闭合线" : "需要统计面积的闭合线") : finding ? "需要查找灌木地被的标注" : "需要统计灌木地被的标注";
                options.MessageForAdding = "\n请选择" + target +
                    "或 [包含标注的闭合线(V)/闭合线(E)/包含不含数字标注(T)<" + include + ">]";
            }
            options.SetKeywords("[包含标注的闭合线(V)/闭合线(E)/包含不含数字标注(T)]", "V E T");
            UpdatePrompt();
            options.KeywordInput += (sender, args) =>
            {
                var key = args.Input.ToUpperInvariant();
                if (key == "T") data.IncludeNameOnly = !data.IncludeNameOnly;
                else data.Scope = key;
                UpdatePrompt();
                ed.WriteMessage(options.MessageForAdding);
            };
            var selection = ed.GetSelection(options, new SelectionFilter(new[]
            {
                new TypedValue((int)DxfCode.Start,"MULTILEADER,LEADER,MTEXT,LWPOLYLINE,CIRCLE,ELLIPSE")
            }));
            if (selection.Status != PromptStatus.OK) throw new OperationCanceledException();
            return new DrawingItem
            {
                Role = Drawing.Table, Category = "Area", PointSchedule = data,
                Sources = selection.Value.GetObjectIds().Select(id => id.Handle.ToString()).Distinct().ToArray()
            };
        }

        private static void CollectGroundSchedule(Database db, Transaction tx, BlockTableRecord model,
            ProjectSettings settings, DrawingItem spec)
        {
            var data = spec.PointSchedule;
            data.Rows = ReadGroundSchedule(db, tx, model, settings, spec);
            if (data.Rows.Count == 0)
                throw new InvalidOperationException("所选范围没有可统计的地被面积。仅有名称的标注可用 T 加入。");
            GroundColumns.Apply(data, settings);
            data.Sort(settings);
        }

        private static IEnumerable<(Table Table, DrawingItem Item)> GroundTables(BlockTableRecord model, Transaction tx,
            ProjectSettings settings, bool includeReports = false)
        {
            foreach (var id in model.Cast<ObjectId>().Where(id => id.ObjectClass.DxfName == "ACAD_TABLE").ToArray())
            {
                var table = (Table)tx.GetObject(id, OpenMode.ForRead);
                var item = Drawing.ReadItem(table, tx, settings);
                if (item?.Role == Drawing.Table && item.Category == "Area" ||
                    includeReports && item?.Role == GroundReportRole)
                    yield return (table, item);
            }
        }

        internal static void SyncGroundHeaders(Database db, Transaction tx, ProjectSettings settings, ObjectId except,
            bool includeReports = true)
        {
            var model = Drawing.Model(db, tx);
            foreach (var entry in GroundTables(model, tx, settings, includeReports))
            {
                var table = entry.Table;
                var spec = entry.Item;
                if (table.ObjectId == except || Drawing.IsLocked(table, tx)) continue;
                if (spec.Role == GroundReportRole && spec.GroundTotals != null)
                {
                    table.UpgradeOpen();
                    WriteGroundReport(db, tx, table, settings, spec.GroundTotals, spec.GroundLengths);
                }
                else if (spec.PointSchedule?.GroundSchedule == true)
                {
                    table.UpgradeOpen();
                    WritePointSchedule(table, spec.PointSchedule, settings, TableTextStyle(db, tx, settings));
                    Drawing.SaveItem(table, spec, tx, settings);
                }
            }
        }

        [CommandMethod("LANDCAD_REFRESHAREATABLE", CommandFlags.Modal)]
        public void RefreshAreaTables() => Run((doc, db, ed) =>
        {
            ObjectId[] existing;
            using (var tx = db.TransactionManager.StartOpenCloseTransaction())
                existing = GroundTables(Drawing.Model(db, tx), tx, Drawing.ReadSettings(db, tx))
                    .Select(e => e.Table.ObjectId).ToArray();
            if (existing.Length == 0)
            {
                ed.WriteMessage("\n当前模型空间没有已放置的灌木地被面积统计表，请先使用「面积统计表」。");
                return;
            }

            var source = SelectGroundSchedule(ed);
            using (var tx = db.TransactionManager.StartTransaction())
            {
                var model = Drawing.Model(db, tx);
                var settings = Settings(db, tx);
                CollectGroundSchedule(db, tx, model, settings, source);
                var target = ed.GetSelection(new PromptSelectionOptions
                {
                    RejectObjectsFromNonCurrentSpace = true,
                    MessageForAdding = "\n请选择需要更新灌木地被面积统计表<空选默认全部选择>"
                });
                if (target.Status == PromptStatus.Cancel) return;
                // Accept an unfiltered set so a non-table selection can never turn into "all".
                ObjectId[] ids;
                if (target.Status == PromptStatus.OK)
                    ids = existing.Intersect(target.Value.GetObjectIds()).ToArray();
                else if (target.Status == PromptStatus.None || target.Status == PromptStatus.Error)
                    ids = existing;
                else return;
                if (ids.Length == 0) throw new InvalidOperationException("未选中可更新的灌木地被面积统计表。");
                int updated = 0, locked = 0;
                var style = TableTextStyle(db, tx, settings);
                foreach (var id in ids)
                {
                    var table = (Table)tx.GetObject(id, OpenMode.ForRead);
                    if (Drawing.IsLocked(table, tx)) { locked++; continue; }
                    var spec = Drawing.ReadItem(table, tx, settings);
                    if (spec?.Role != Drawing.Table || spec.Category != "Area") continue;
                    var data = spec.PointSchedule ?? new PointScheduleData
                        { GroundSchedule = true, Title = "灌木地被面积表", SortOrder = "地被设置顺序" };
                    spec.PointSchedule = data;
                    spec.Sources = source.Sources;
                    data.Scope = source.PointSchedule.Scope;
                    data.IncludeNameOnly = source.PointSchedule.IncludeNameOnly;
                    GroundColumns.Apply(data, settings);
                    data.Refresh(source.PointSchedule.Rows);
                    data.Sort(settings);
                    table.UpgradeOpen();
                    WritePointSchedule(table, data, settings, style);
                    Drawing.SaveItem(table, spec, tx, settings);
                    updated++;
                }
                tx.Commit();
                ed.WriteMessage("\n已更新 {0} 张灌木地被面积统计表，跳过 {1} 张锁层表格。", updated, locked);
            }
        });

        private static List<PointScheduleRow> ReadGroundSchedule(Database db, Transaction tx, BlockTableRecord model,
            ProjectSettings settings, DrawingItem spec, Dictionary<ObjectId,string> matches = null)
        {
            var data = spec.PointSchedule;
            var selected = spec.Sources.Select(handle => Drawing.Find(db, tx, handle, model.ObjectId))
                .Where(e => e != null).ToList();
            var byRange = data.Scope == "V" || data.Scope == "E";
            var bounds = selected.OfType<Curve>().Where(ClosedAreaPicker.Supported).ToList();
            var plants = settings.GroundPlants.ToLookup(p => p.Name, StringComparer.OrdinalIgnoreCase);
            var amounts = new List<(GroundPlant Plant, double? Value, string Source, bool Length)>();
            var names = new Dictionary<ObjectId,GroundPlant>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var unnamed = new Dictionary<string, (double Area, string Source)>(StringComparer.OrdinalIgnoreCase);
            var namedOrigins = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            using (var picker = byRange ? new ClosedAreaPicker(CadApp.DocumentManager.MdiActiveDocument.Editor,
                tx, model, settings, ranges: bounds.Select(b => b.ObjectId)) : null)
            {
                IEnumerable<Entity> marks = byRange ? model.Cast<ObjectId>()
                    .Where(id => id.ObjectClass.DxfName == "MULTILEADER" || id.ObjectClass.DxfName == "MTEXT" ||
                        id.ObjectClass.DxfName == "LEADER").Select(id => (Entity)tx.GetObject(id,OpenMode.ForRead)) : selected;
                foreach (var entity in marks)
                {
                    Entity mark = entity;
                    Point3d location;
                    if (entity is Leader leader)
                    {
                        if (leader.NumVertices == 0 || leader.Annotation.IsNull || leader.Annotation.IsErased) continue;
                        mark = tx.GetObject(leader.Annotation,OpenMode.ForRead) as MText;
                        if (mark == null) continue;
                        location = leader.VertexAt(0);
                    }
                    else if (entity is MLeader multi)
                    {
                        var lines = LabelLines(multi);
                        if (lines.Length == 0) continue;
                        location = multi.GetFirstVertex(lines[0]);
                    }
                    else if (entity is MText text) location = text.Location;
                    else continue;
                    var range = picker?.At(location);
                    if (byRange && range == null)
                    {
                        if (matches == null || data.Scope != "E" || !(mark is MLeader)) continue;
                        var sources = Drawing.ReadItem(mark, tx, settings)?.Sources;
                        if (sources == null || !sources.Intersect(spec.Sources).Any()) continue;
                    }
                    var plant = ReadGroundMark(mark, tx, settings, out var origin, out var area, out var length);
                    if (matches != null)
                    {
                        if (!string.IsNullOrWhiteSpace(plant?.Name) && (data.IncludeNameOnly || area > 0 || length.HasValue))
                            matches[mark.ObjectId] = plant.Name;
                        else if (plant == null && mark is MLeader &&
                            Drawing.ReadItem(mark, tx, settings)?.GroundLabelMode == "area")
                            matches[mark.ObjectId] = "未名植物";
                        continue;
                    }
                    if (plant == null && mark is MLeader && data.Scope != "E")
                    {
                        var label = Drawing.ReadItem(mark, tx, settings);
                        if (label?.Role != Drawing.Label || label.GroundLabelMode != "area") continue;
                        var source = label.Sources?.FirstOrDefault();
                        var curve = Drawing.Find(db, tx, source, model.ObjectId) as Curve;
                        var value = ClosedAreaPicker.Supported(curve)
                            ? RegionGeometry.SquareMeters(curve.Area, settings) : label.GroundArea;
                        if (value > 0) unnamed["area-" + (source ?? origin)] = (value, mark.Handle.ToString());
                        continue;
                    }
                    if (string.IsNullOrWhiteSpace(plant?.Name)) continue;
                    if (length.HasValue)
                    {
                        if (data.Scope != "E" && seen.Add(plant.Name + "\0" + origin))
                            amounts.Add((plant, length, mark.Handle.ToString(), true));
                        continue;
                    }
                    if (data.Scope == "E")
                    {
                        if (!names.ContainsKey(range.ObjectId) || origin == "area-" + range.Handle)
                            names[range.ObjectId] = plant;
                        continue;
                    }
                    var numeric = area > 0;
                    if (!numeric && !data.IncludeNameOnly) continue;
                    if (numeric) namedOrigins.Add(origin);
                    if (seen.Add(plant.Name + "\0" + origin)) amounts.Add((plant, numeric ? (double?)area : null, mark.Handle.ToString(), false));
                }
            }
            if (matches != null) return new List<PointScheduleRow>();
            if (data.Scope == "E")
            {
                foreach (var curve in bounds)
                {
                    var item = Drawing.ReadItem(curve, tx, settings);
                    var area = curve.Area;
                    GroundPlant plant;
                    if (item?.Role == Drawing.PlantArea && curve is Polyline poly)
                    {
                        plant = GroundPlant.FromArea(item);
                        using (var net = ReadNet(db, tx, model.ObjectId, poly, item)) area = net.Area;
                    }
                    else if (!names.TryGetValue(curve.ObjectId, out plant))
                        plant = new GroundPlant { Name = "未名植物" };
                    amounts.Add((plant, RegionGeometry.SquareMeters(area, settings), curve.Handle.ToString(), false));
                }
            }

            foreach (var entry in unnamed)
                if (!namedOrigins.Contains(entry.Key))
                    amounts.Add((new GroundPlant { Name = "未名植物" }, entry.Value.Area, entry.Value.Source, false));

            return amounts.GroupBy(a => a.Length ? "length:" + a.Plant.Name : a.Plant.Name, StringComparer.OrdinalIgnoreCase).Select(group =>
            {
                var first = group.First();
                var plant = (plants[first.Plant.Name].FirstOrDefault() ?? first.Plant).Copy();
                if (data.Scope != "E" && group.Key != "未名植物")
                    plant.Sources.AddRange(group.Select(a => a.Source));
                double? amount = group.Any(row => row.Value.HasValue) ? (double?)group.Sum(row => row.Value ?? 0) : null;
                var values = first.Length ? GroundColumns.LengthValues(plant, amount.Value)
                    : GroundColumns.Values(plant, amount, settings.GroundAreaPrecision);
                return new PointScheduleRow
                {
                    Key = group.Key, Sample = first.Source, Ground = plant,
                    Values = values
                };
            }).ToList();
        }

        private static int SyncGroundSchedule(Database db, Transaction tx, ProjectSettings settings, PointScheduleData data)
        {
            var assigned = new HashSet<string>(settings.GroundPlants.SelectMany(p => p.Sources), StringComparer.OrdinalIgnoreCase);
            foreach (var row in data.Rows)
            {
                var plant = settings.GroundPlants.FirstOrDefault(p => string.Equals(p.Name, row.Key, StringComparison.OrdinalIgnoreCase))
                    ?? settings.GroundPlants.FirstOrDefault(p => string.Equals(p.Name, row.At(1), StringComparison.OrdinalIgnoreCase));
                if (plant == null)
                {
                    plant = row.Ground?.Copy() ?? new GroundPlant();
                    settings.GroundPlants.Add(plant);
                }
                if (row.Ground != null) plant.Sources.AddRange(row.Ground.Sources.Where(assigned.Add));
                plant.Name = row.At(1);
                plant.Fill = !string.IsNullOrWhiteSpace(row.At(0));
                if (plant.Fill) plant.Pattern = row.At(0);
                plant.Latin = row.At(GroundColumns.Latin - 1);
                plant.Height = row.At(GroundColumns.Height - 1);
                plant.Crown = row.At(GroundColumns.Crown - 1);
                if (!row.IsLength)
                    plant.Density = double.TryParse(row.At(GroundColumns.Density - 1), out var density) ? density : 0;
                plant.Notes = row.At(GroundColumns.Notes - 1);
            }
            if (settings.GroundPlants.GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase).Any(g => g.Count() > 1))
                throw new InvalidOperationException("地被设置中已有相同名称，请调整表格名称。");
            Drawing.SaveSettings(db, tx, settings);
            return data.Rows.Count;
        }

        private static void SetGroundLegend(Table table, int r, int c, PointScheduleRow row, ProjectSettings settings)
        {
            var pattern = row.At(0);
            if (string.IsNullOrWhiteSpace(pattern)) return;
            var db = table.Database;
            var tx = db.TransactionManager.TopTransaction;
            var plant = settings.GroundPlants.FirstOrDefault(p => p.Name == row.At(1)) ?? row.Ground;
            var angle = plant?.Angle ?? 0;
            var color = plant?.Color ?? 256;
            var key = pattern.ToUpperInvariant() + "|" + angle.ToString("R", CultureInfo.InvariantCulture) + "|" + color;
            var name = ScheduleIconPrefix + "GROUND_" + BitConverter.ToString(
                System.Text.Encoding.UTF8.GetBytes(key)).Replace("-", "");
            var blocks = (BlockTable)tx.GetObject(db.BlockTableId, OpenMode.ForRead);
            ObjectId icon;
            if (blocks.Has(name)) icon = blocks[name];
            else
            {
                if (!blocks.IsWriteEnabled) blocks.UpgradeOpen();
                var symbol = new BlockTableRecord { Name = name };
                icon = blocks.Add(symbol);
                tx.AddNewlyCreatedDBObject(symbol, true);
                var border = new Polyline(4) { Closed = true };
                foreach (var point in new[] { new Point2d(0,0), new Point2d(32,0), new Point2d(32,20), new Point2d(0,20) })
                    border.AddVertexAt(border.NumberOfVertices, point, 0, 0, 0);
                Drawing.Append(symbol, tx, border, db.LayerZero);
                var hatch = new Hatch { ColorIndex = color };
                Drawing.Append(symbol, tx, hatch, db.LayerZero);
                try
                {
                    hatch.SetHatchPattern(HatchPatternType.PreDefined, pattern);
                    hatch.AppendLoop(HatchLoopTypes.Outermost, new ObjectIdCollection(new[] { border.ObjectId }));
                    ApplyPattern(hatch, new DrawingItem { Pattern = pattern, PatternAngle = angle * Math.PI / 180, PatternScale = 1 });
                }
                catch (Autodesk.AutoCAD.Runtime.Exception)
                {
                    hatch.Erase();
                    border.Erase();
                    symbol.Erase();
                    return;
                }
            }
            var cell = table.Cells[r,c];
            cell.TextString = "";
            cell.BlockTableRecordId = icon;
            cell.Contents[0].IsAutoScale = true;
        }
    }
}