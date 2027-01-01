using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Autodesk.AutoCAD.Colors;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;

namespace CadPlugins.LandscapeCad
{
    public sealed partial class Commands
    {
        private const string ScheduleIconPrefix = "LS$SCHEDULE_ICON_";

        private static ObjectId ScheduleIcon(Table table, PointScheduleRow row, ObjectId definition)
        {
            var db = table.Database;
            var tx = db.TransactionManager.TopTransaction;
            var block = Drawing.Find(db, tx, row.Sample, table.OwnerId) as BlockReference;
            if (block == null || block.BlockTableRecord != definition) return definition;
            var layer = (LayerTableRecord)tx.GetObject(block.LayerId, OpenMode.ForRead);
            var iconLayer = layer.ObjectId;
            // Layer 0 inherits the table's layer when nested. Give it its model-space appearance instead.
            if (iconLayer == db.LayerZero)
            {
                using (var source = layer.Color)
                {
                    var layers = (LayerTable)tx.GetObject(db.LayerTableId, OpenMode.ForRead);
                    var proxyName = "-0LS 图例-0层-" + PointScheduleData.ColorValue(source);
                    if (!layers.Has(proxyName))
                    {
                        if (!layers.IsWriteEnabled) layers.UpgradeOpen();
                        var proxy = new LayerTableRecord { Name = proxyName, Color = source };
                        iconLayer = layers.Add(proxy);
                        tx.AddNewlyCreatedDBObject(proxy, true);
                    }
                    else iconLayer = layers[proxyName];
                }
            }
            using (var source = block.Color)
            using (var color = source.IsByBlock ? Color.FromColorIndex(ColorMethod.ByAci, 7) : block.Color)
            {
                var name = ScheduleIconPrefix + definition.Handle + "_" + iconLayer.Handle + "_" + PointScheduleData.ColorValue(color);
                var blocks = (BlockTable)tx.GetObject(db.BlockTableId, OpenMode.ForRead);
                if (blocks.Has(name)) return blocks[name];
                if (!blocks.IsWriteEnabled) blocks.UpgradeOpen();
                var icon = new BlockTableRecord { Name = name };
                var id = blocks.Add(icon);
                tx.AddNewlyCreatedDBObject(icon, true);
                var reference = new BlockReference(Point3d.Origin, definition) { Color = color };
                Drawing.Append(icon, tx, reference, iconLayer);
                return id;
            }
        }

        private static List<(BlockReference Block, DrawingItem Plant)> SelectedPlants(ObjectId[] ids,
            Transaction tx, BlockTableRecord model, ProjectSettings settings)
        {
            var catalog = new PlantLabelCatalog(tx, settings, true);
            var legends = settings.Legends.ToLookup(legend => legend.Code, StringComparer.OrdinalIgnoreCase);
            var plants = new List<(BlockReference, DrawingItem)>();
            foreach (var id in ids.Distinct())
            {
                if (!(tx.GetObject(id, OpenMode.ForRead) is BlockReference block) || block.OwnerId != model.ObjectId) continue;
                var plant = catalog.Read(block);
                if (plant == null || string.IsNullOrWhiteSpace(plant.Name)) continue;
                plants.Add((block, legends[plant.Code].FirstOrDefault()?.Item() ?? plant));
            }
            if (plants.Count == 0) throw new InvalidOperationException("所选范围没有可识别的植物图块。");
            return plants;
        }

        [CommandMethod("LANDCAD_PLANTRATIO", CommandFlags.Modal)]
        public void PlantRatio() => Run((doc, db, ed) =>
        {
            var ids = Select(ed, "框选要计算占比的乔灌图块，空格确认：", "INSERT");
            using (var tx = db.TransactionManager.StartTransaction())
            {
                var settings = Settings(db, tx);
                var model = Drawing.Model(db, tx);
                var plants = SelectedPlants(ids, tx, model, settings)
                    .Where(p => p.Plant.Form != "藤本" && p.Plant.Form != "草本").ToList();
                if (plants.Count == 0) throw new InvalidOperationException("选区没有乔灌木。");
                var cache = new Dictionary<ObjectId, double>();
                var counts = new int[4];
                var areas = new double[4];
                double totalArea = 0;
                foreach (var p in plants)
                {
                    var block = p.Block;
                    double area;
                    var crown = ScheduleSize(p.Plant.Specification, "冠幅");
                    var diameter = Regex.Matches(crown ?? "", @"\d+(?:\.\d+)?").Cast<Match>()
                        .Select(m => double.Parse(m.Value, CultureInfo.InvariantCulture)).DefaultIfEmpty(0).Max();
                    if (diameter > 0)
                    {
                        var span = diameter * 10 / settings.MillimetersPerUnit;
                        area = Math.PI * span * span / 4;
                    }
                    else
                    {
                        if (!cache.TryGetValue(block.BlockTableRecord, out area))
                        {
                            using (var unit = new BlockReference(Point3d.Origin, block.BlockTableRecord))
                            {
                                var bounds = unit.Bounds;
                                var span = bounds.HasValue ? bounds.Value.MaxPoint - bounds.Value.MinPoint : new Vector3d();
                                area = Math.PI / 4 * span.X * span.Y;
                            }
                            cache[block.BlockTableRecord] = area;
                        }
                        var axes = block.BlockTransform.CoordinateSystem3d;
                        area *= Math.Abs(axes.Xaxis.CrossProduct(axes.Yaxis).Z);
                    }
                    totalArea += area;
                    var evergreen = p.Plant.Foliage == "常绿" || p.Plant.Category == "ET" || p.Plant.Category == "ES";
                    var matches = new[] { evergreen && p.Plant.Conifer, evergreen, p.Plant.FrameworkTree, p.Plant.ColoredFoliage };
                    for (var i = 0; i < matches.Length; i++)
                        if (matches[i]) { counts[i]++; areas[i] += area; }
                }
                var position = Point(ed, "点取乔灌木占比计算表左上角：");
                var table = new Table { Position = position, TableStyle = db.Tablestyle };
                Drawing.Append(model, tx, table, Drawing.Layer(db, tx, "绿化-苗木表", 0xFFFFFF));
                var h = settings.ModelTableHeight;
                table.SetSize(6, 3);
                table.SetRowHeight(h * 2.2);
                var style = TableTextStyle(db, tx, settings);
                var labels = new[] { "常绿＆针叶", "常绿", "骨干", "色叶" };
                var headers = new[] { "过滤选项", "占比(按株数)", "占比(按投影面积)" };
                table.MergeCells(CellRange.Create(table, 0, 0, 0, 2));
                Put(0, 0, "乔灌木占比计算表");
                for (int c = 0; c < 3; c++) { table.Columns[c].Width = h * (c == 2 ? 13 : 10); Put(1, c, headers[c]); }
                for (int r = 0; r < 4; r++)
                {
                    Put(r + 2, 0, labels[r]);
                    Put(r + 2, 1, Percent(counts[r], plants.Count));
                    Put(r + 2, 2, totalArea > 0 ? Percent(areas[r], totalArea) : "—");
                }
                table.GenerateLayout();
                table.RecomputeTableBlock(true);
                tx.Commit();
                string Percent(double value, double total) => (100 * value / total).ToString("0.##", CultureInfo.InvariantCulture) + "%";
                void Put(int r, int c, string value)
                {
                    var cell = table.Cells[r, c];
                    cell.TextString = value;
                    cell.TextStyleId = style;
                    cell.TextHeight = h;
                    cell.Alignment = CellAlignment.MiddleCenter;
                }
            }
        });
    }
}
