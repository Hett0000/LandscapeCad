using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using CadApp = Autodesk.AutoCAD.ApplicationServices.Application;

namespace CadPlugins.LandscapeCad
{
    public sealed class GroundPlant
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string Name { get; set; }
        public bool Fill { get; set; }
        public string Pattern { get; set; } = "ANSI31";
        public double Scale { get; set; } = 100;
        public double Angle { get; set; }
        public short Color { get; set; } = 256;
        public string Latin { get; set; }
        public string Height { get; set; }
        public string Crown { get; set; }
        public double Density { get; set; }
        public string Notes { get; set; }
        public List<string> Sources { get; set; } = new List<string>();
        internal GroundPlant Copy(bool sources = false)
        {
            var plant = (GroundPlant)MemberwiseClone();
            plant.Sources = sources ? new List<string>(Sources) : new List<string>();
            return plant;
        }
        internal static GroundPlant FromArea(DrawingItem item) => new GroundPlant
        {
            Name = item.Name, Latin = item.Latin, Notes = item.Notes, Density = item.Density, Fill = true,
            Height = Commands.ScheduleSize(item.Specification, "高"), Crown = Commands.ScheduleSize(item.Specification, "冠幅"),
            Pattern = item.Pattern ?? "SOLID", Scale = item.PatternScale > 0 ? item.PatternScale : 1,
            Angle = item.PatternAngle * 180 / Math.PI
        };
    }

    public sealed partial class Commands
    {
        private const string GroundReportRole = "ground-cover-schedule";

        private static void StoreGroundLabel(ProjectSettings settings, DrawingItem label, DrawingItem source, double area)
        {
            if (source.Role != Drawing.PlantArea) return;
            var plant = settings.GroundPlants.FirstOrDefault(p => string.Equals(p.Name, source.Name, StringComparison.OrdinalIgnoreCase));
            label.Ground = plant?.Copy() ?? GroundPlant.FromArea(source);
            label.GroundArea = area;
        }

        private static GroundPlant ReadGroundMark(Entity entity, Transaction tx, ProjectSettings settings,
            out string origin, out double area) => ReadGroundMark(entity,tx,settings,out origin,out area,out _);

        private static GroundPlant ReadGroundMark(Entity entity, Transaction tx, ProjectSettings settings,
            out string origin, out double area, out double? length)
        {
            length = null;
            origin = entity.Handle.ToString();
            area = 0;
            if (entity is MLeader)
            {
                var item = Drawing.ReadItem(entity, tx, settings);
                if (item?.Role != Drawing.Label || item.Category != null && item.Category != Drawing.PlantArea) return null;
                if (item.GroundLabelMode == "length")
                {
                    origin = "length-" + (item.Sources?.FirstOrDefault() ?? origin);
                    length = GroundLineLength((MLeader)entity, tx, settings, item);
                    return item.Ground;
                }
                if (item.GroundLabelMode == "ground-area")
                {
                    origin = "area-" + (item.Sources?.FirstOrDefault() ?? origin);
                    area = GroundMarkArea((MLeader)entity, tx, settings, item);
                    return item.Ground;
                }
                if (item.GroundLabelMode != null) return item.Ground;
                var key = item.Sources?.FirstOrDefault();
                var boundary = Drawing.Find(entity.Database, tx, key, entity.OwnerId) as Polyline;
                var source = Drawing.ReadItem(boundary, tx, settings);
                if (source?.Role == Drawing.PlantArea)
                {
                    origin = "area-" + key;
                    using (var net = ReadNet(entity.Database, tx, boundary.OwnerId, boundary, source))
                        area = RegionGeometry.SquareMeters(net.Area, settings);
                    return item.Ground ?? GroundPlant.FromArea(source);
                }
                area = item.GroundArea;
                return item.Ground;
            }
            if (!(entity is MText)) return null;
            using (var data = entity.XData)
            {
                if (data == null) return null;
                var fields = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
                string field = null;
                foreach (TypedValue value in data)
                {
                    if (value.TypeCode == 1001) field = System.Text.RegularExpressions.Regex.Replace((string)value.Value, @"^(?:\$\d+\$)+", "");
                    else if (field != null && (value.TypeCode == 1000 || value.TypeCode == 1040 || value.TypeCode == 1070))
                    {
                        fields[field] = Convert.ToString(value.Value, CultureInfo.InvariantCulture);
                        field = null;
                    }
                }
                string Get(string key) => fields.TryGetValue(key, out var val) ? val.Trim() : "";
                double Num(string key, double fallback = 0) => double.TryParse(Get(key), NumberStyles.Float,
                    CultureInfo.InvariantCulture, out var n) && !double.IsInfinity(n) && !double.IsNaN(n) ? n : fallback;
                var name = Get("名称");
                if (Get("SFEntityType") != "7" || name.Length == 0 || !fields.ContainsKey("填充名字")) return null;
                area = Num("SFEntityValue");
                var color = Num("填充颜色",256);
                return new GroundPlant { Name = name, Height = Get("高度"), Crown = Get("冠幅"), Latin = Get("拉丁名"),
                    Notes = Get("备注"), Density = Num("密度"), Pattern = Get("填充名字").Length == 0 ? "ANSI31" : Get("填充名字"),
                    Angle = Num("填充角度"), Scale = Num("填充比例",100) > 0 ? Num("填充比例",100) : 100,
                    Color = color >= 0 && color <= 256 ? (short)color : (short)256,
                    Fill = Get("是否填充") == "1" || Get("是否填充") == "是" };
            }
        }

        internal static int ExtractGround(Database db, Transaction tx, ProjectSettings settings, IEnumerable<ObjectId> ids)
        {
            var byName = settings.GroundPlants.ToDictionary(p => p.Name, StringComparer.OrdinalIgnoreCase);
            var seen = new HashSet<string>(settings.GroundPlants.SelectMany(p => p.Sources), StringComparer.OrdinalIgnoreCase);
            int count = 0;
            var model = Drawing.Model(db, tx);
            foreach (var id in ids)
            {
                var entity = tx.GetObject(id, OpenMode.ForRead) as Entity;
                if (entity?.OwnerId != model.ObjectId) continue;
                if (entity is Leader leader)
                {
                    var text = leader.Annotation;
                    if (text.IsNull || text.IsErased) continue;
                    entity = tx.GetObject(text, OpenMode.ForRead) as Entity;
                    if (entity == null || entity.OwnerId != model.ObjectId) continue;
                }
                if (!(entity is MText) && !(entity is MLeader)) continue;
                var handle = entity.Handle.ToString();
                if (seen.Contains(handle)) continue;
                var mark = ReadGroundMark(entity, tx, settings, out _, out _);
                if (mark == null) continue;
                if (!byName.TryGetValue(mark.Name, out var row))
                {
                    row = mark.Copy();
                    settings.GroundPlants.Add(row);
                    byName.Add(row.Name, row);
                }
                row.Sources.Add(handle);
                seen.Add(handle);
                count++;
            }
            return count;
        }

        internal static Dictionary<string,double> GroundAmounts(Database db, Transaction tx, ProjectSettings settings)
            => GroundAmounts(db,tx,settings,out _);

        internal static Dictionary<string,double> GroundAmounts(Database db, Transaction tx, ProjectSettings settings,
            out Dictionary<string,double> lengths)
        {
            lengths = new Dictionary<string,double>();
            var model = Drawing.Model(db, tx);
            var sums = new Dictionary<string,double>();
            foreach (var plant in settings.GroundPlants)
            {
                var seen = new HashSet<string>();
                double sum = 0, meters = 0;
                foreach (var handle in plant.Sources)
                {
                    var mark = Drawing.Find(db, tx, handle, model.ObjectId);
                    if (mark == null || ReadGroundMark(mark, tx, settings, out var origin, out var area, out var length) == null ||
                        !seen.Add(origin)) continue;
                    if (length.HasValue) meters += length.Value;
                    else sum += area;
                }
                sums.Add(plant.Id, sum);
                if (meters > 0) lengths.Add(plant.Id, meters);
            }
            return sums;
        }

        private static PointScheduleData GroundReport(ProjectSettings settings, Dictionary<string,double> sums, Dictionary<string,double> lengths)
        {
            var data = new PointScheduleData { GroundSchedule = true, Title = "灌木地被苗木表" };
            GroundColumns.Apply(data, settings);
            foreach (var plant in settings.GroundPlants)
            {
                if (!sums.TryGetValue(plant.Id, out var area)) continue;
                if (area > 0 || lengths == null || !lengths.ContainsKey(plant.Id))
                    data.Rows.Add(new PointScheduleRow { Key = plant.Name, Ground = plant.Copy(),
                        Values = GroundColumns.Values(plant, area, settings.GroundAreaPrecision) });
                if (lengths != null && lengths.TryGetValue(plant.Id, out var meters))
                    data.Rows.Add(new PointScheduleRow { Key = "length:" + plant.Name, Ground = plant.Copy(),
                        Values = GroundColumns.LengthValues(plant, meters) });
            }
            return data;
        }

        internal static void WriteGroundReport(Database db, Transaction tx, Table table, ProjectSettings settings, Dictionary<string,double> sums, Dictionary<string,double> lengths = null)
        {
            WritePointSchedule(table, GroundReport(settings, sums, lengths), settings, TableTextStyle(db, tx, settings));
            Drawing.SaveItem(table, new DrawingItem { Role = GroundReportRole, GroundTotals = sums, GroundLengths = lengths }, tx, settings);
        }

        [CommandMethod("LANDCAD_GROUNDMANAGER", CommandFlags.Modal)]
        public void GroundManager() => Run((doc, db, ed) =>
        {
            ProjectSettings draft;
            using (var tx = db.TransactionManager.StartOpenCloseTransaction()) draft = Settings(db, tx, false);
            var patterns = GroundPatterns.Read(db);
            using (var form = new GroundManagerForm(draft, patterns))
            {
                form.ActionRequested = action =>
                {
                    if (action == "图面提取")
                    {
                        ObjectId[] ids;
                        using (ed.StartUserInteraction(form.Handle))
                            ids = Select(ed, "点选或框选地被引线标注，空格确认：", "LEADER,MTEXT,MULTILEADER");
                        using (var tx = db.TransactionManager.StartOpenCloseTransaction())
                            ed.WriteMessage("\n新增提取 {0} 处地被标注。", ExtractGround(db, tx, draft, ids));
                        return;
                    }
                    if (draft.GroundPlants.Count == 0 && action != "确定") throw new InvalidOperationException("请先图面提取或添加苗木。");
                    Point3d? position = null;
                    if (action == "苗木表")
                    {
                        using (ed.StartUserInteraction(form.Handle)) position = Point(ed, "指定灌木地被苗木表左上角：");
                    }
                    using (var tx = db.TransactionManager.StartTransaction())
                    {
                        var model = Drawing.Model(db, tx);
                        var current = Settings(db, tx, position.HasValue || action == "更新苗木表" || action == "更新苗木表属性");
                        current.GroundPlants = draft.GroundPlants;
                        current.GroundOrder = draft.GroundOrder;
                        var headersChanged = GroundColumns.Set(current, GroundColumns.Titles(draft), GroundColumns.Visible(draft));
                        if (action == "导出EXCEL")
                        {
                            var path = Path.Combine(Path.GetTempPath(), "地被苗木表-" + Guid.NewGuid().ToString("N").Substring(0,8) + ".xlsx");
                            PointScheduleExcel.Write(path, GroundReport(current, GroundAmounts(db, tx, current, out var lengths), lengths));
                            PointScheduleExcel.OpenFile(path);
                            return;
                        }
                        Drawing.SaveSettings(db, tx, current);
                        draft.ProjectId = current.ProjectId;
                        if (headersChanged) SyncGroundHeaders(db, tx, current, ObjectId.Null,
                            action != "更新苗木表" && action != "更新苗木表属性");
                        if (position.HasValue)
                        {
                            var table = new Table { Position = position.Value, TableStyle = db.Tablestyle };
                            Drawing.Append(model, tx, table, Drawing.Layer(db, tx, "绿化-苗木表", 0xFFFFFF));
                            WriteGroundReport(db, tx, table, current, GroundAmounts(db, tx, current, out var lengths), lengths);
                        }
                        else if (action == "更新苗木表" || action == "更新苗木表属性")
                        {
                            Dictionary<string,double> lengths = null;
                            var sums = action == "更新苗木表" ? GroundAmounts(db, tx, current, out lengths) : null;
                            var count = 0;
                            foreach (var id in model.Cast<ObjectId>().Where(id => id.ObjectClass.DxfName == "ACAD_TABLE").ToArray())
                            {
                                var table = (Table)tx.GetObject(id, OpenMode.ForRead);
                                var item = Drawing.ReadItem(table, tx, current);
                                if (item?.Role != GroundReportRole || Drawing.IsLocked(table, tx)) continue;
                                table.UpgradeOpen();
                                WriteGroundReport(db, tx, table, current, sums ?? item.GroundTotals, lengths ?? item.GroundLengths);
                                count++;
                            }
                            ed.WriteMessage("\n已更新 {0} 张地被苗木表。", count);
                        }
                        else if (action == "更新填充")
                        {
                            int count = 0;
                            foreach (var plant in current.GroundPlants)
                            foreach (var handle in plant.Sources)
                            {
                                var leader = Drawing.Find(db, tx, handle, model.ObjectId) as MLeader;
                                var label = Drawing.ReadItem(leader, tx, current);
                                var boundary = Drawing.Find(db, tx, label?.Sources?.FirstOrDefault(), model.ObjectId);
                                var area = Drawing.ReadItem(boundary, tx, current);
                                var fill = Drawing.Find(db, tx, area?.Hatch, model.ObjectId) as Hatch;
                                if (fill == null || Drawing.IsLocked(fill,tx) || Drawing.IsLocked(boundary,tx)) continue;
                                fill.UpgradeOpen();
                                fill.Visible = plant.Fill;
                                if (plant.Fill)
                                {
                                    area.Pattern = plant.Pattern;
                                    area.PatternAngle = plant.Angle * Math.PI / 180;
                                    area.PatternScale = plant.Scale;
                                    ApplyPattern(fill,area);
                                    fill.ColorIndex = plant.Color;
                                }
                                Drawing.SaveItem(boundary,area,tx,current);
                                count++;
                            }
                            ed.WriteMessage("\n已处理 {0} 处有种植区关联的填充。", count);
                        }
                        tx.Commit();
                    }
                };
                CadApp.ShowModalDialog(form);
            }
        });
    }
}
