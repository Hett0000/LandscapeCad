using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;

namespace CadPlugins.LandscapeCad
{
    public sealed partial class Commands
    {
        [CommandMethod("LANDCAD_EXPORTCOORD", CommandFlags.Modal)]
        public void ExportCoordinates() => Run((doc, db, ed) =>
        {
            var ids = Select(ed, "框选要导出坐标的植物图块，空格确认：", "INSERT");
            List<PlantCoordinate> points;
            using (var tx = db.TransactionManager.StartOpenCloseTransaction())
            {
                var settings = Settings(db, tx);
                var plants = SelectedPlants(ids, tx, Drawing.Model(db, tx), settings);
                var ambiguous = new HashSet<string>(plants.GroupBy(p => p.Plant.Name, StringComparer.OrdinalIgnoreCase)
                    .Where(g => g.Select(p => p.Plant.Code).Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1)
                    .Select(g => g.Key), StringComparer.OrdinalIgnoreCase);
                var metres = settings.MillimetersPerUnit / 1000;
                points = plants.OrderBy(p => p.Block.Handle.Value)
                    .GroupBy(p => p.Plant.Code, StringComparer.OrdinalIgnoreCase)
                    .SelectMany(group => group).Select(p => new PlantCoordinate
                {
                    Name = ambiguous.Contains(p.Plant.Name) ? CoordinateAlias(p.Plant) : p.Plant.Name,
                    X = p.Block.Position.Y * metres, Y = p.Block.Position.X * metres, Z = p.Block.Position.Z * metres
                }).ToList();
            }
            var folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "LandscapeCad", Guid.NewGuid().ToString("N")));
            var file = Path.Combine(folder.FullName, "植物坐标-" + folder.Name.Substring(0, 8) + ".xlsx");
            PointScheduleExcel.WriteCoordinates(file, points);
            PointScheduleExcel.OpenFile(file);
            ed.WriteMessage("\n已导出 {0} 株的测量坐标（米，X 北、Y 东）：{1}", points.Count, file);
        });

        private static string CoordinateAlias(DrawingItem item) => item.Name + " [" + item.Code + "]";

        [CommandMethod("LANDCAD_IMPORTCOORD", CommandFlags.Modal)]
        public void ImportCoordinates() => Run((doc, db, ed) =>
        {
            var file = Convert.ToInt32(Autodesk.AutoCAD.ApplicationServices.Core.Application.GetSystemVariable("FILEDIA")) == 0
                ? ed.GetString(new PromptStringOptions("\n输入植物坐标文件名：") { AllowSpaces = true })
                : ed.GetFileNameForOpen(new PromptOpenFileOptions("\n选择植物坐标文件：")
                  { Filter = "植物坐标 (*.txt;*.dat;*.xls;*.xlsx)|*.txt;*.dat;*.xls;*.xlsx" });
            if (file.Status != PromptStatus.OK) throw new OperationCanceledException();
            var points = CoordinateFile.Read(file.StringResult.Trim('"'));
            using (var tx = db.TransactionManager.StartTransaction())
            {
                var settings = Settings(db, tx);
                PlaceCoordinates(db, tx, settings, points);
                Drawing.SaveSettings(db, tx, settings);
                tx.Commit();
            }
            PlantPicker.RefreshOpen(doc);
            ed.WriteMessage("\n已导入 {0} 个点，{1} 种图例。", points.Count,
                points.Select(p => p.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        });

        internal static void PlaceCoordinates(Database db, Transaction tx, ProjectSettings settings, List<PlantCoordinate> points)
        {
            var model = Drawing.Model(db, tx);
            if (string.IsNullOrEmpty(settings.ProjectId)) Drawing.SaveSettings(db, tx, settings);
            var definitions = (BlockTable)tx.GetObject(db.BlockTableId, OpenMode.ForRead);
            var catalog = new PlantLabelCatalog(tx, settings, true);
            var templates = new Dictionary<string, (ObjectId Id, Scale3d Scale, double Angle, DrawingItem Item, BlockReference Sample)>(
                StringComparer.OrdinalIgnoreCase);
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            void Register(ObjectId id, Scale3d scale, double angle, DrawingItem item, BlockReference sample)
            {
                used.Add(item.Code);
                foreach (var key in new[] { CoordinateAlias(item), item.Code, item.Name })
                    if (!string.IsNullOrWhiteSpace(key) && !templates.ContainsKey(key))
                        templates.Add(key, (id, scale, angle, item, sample));
            }

            foreach (var legend in settings.OrderedLegends())
            {
                var id = legend.Resolve(db);
                if (!id.IsNull) Register(id, new Scale3d(legend.X, legend.Y, legend.Z), legend.Rotation, legend.Item(), null);
            }
            foreach (ObjectId id in model)
            {
                if (!(tx.GetObject(id, OpenMode.ForRead) is BlockReference sample) || sample is Table) continue;
                var item = catalog.Read(sample);
                if (item != null) Register(sample.BlockTableRecord, sample.ScaleFactors, sample.Rotation, item, sample);
            }
            var perMetre = 1000 / settings.MillimetersPerUnit;
            foreach (var p in points)
            {
                if (!templates.TryGetValue(p.Name, out var template))
                {
                    ObjectId id = ObjectId.Null;
                    if (definitions.Has(p.Name))
                    {
                        var candidate = (BlockTableRecord)tx.GetObject(definitions[p.Name], OpenMode.ForRead);
                        if (!candidate.IsLayout && !candidate.IsAnonymous && !candidate.IsDependent &&
                            !candidate.IsFromExternalReference && !candidate.IsFromOverlayReference) id = candidate.ObjectId;
                    }
                    if (id.IsNull)
                    {
                        var rec = new BlockTableRecord();
                        string name = p.Name;
                        try { SymbolUtilityServices.ValidateSymbolName(name, false); }
                        catch (Autodesk.AutoCAD.Runtime.Exception) { name = null; }
                        if (string.IsNullOrWhiteSpace(name) || definitions.Has(name) || name.StartsWith("*")) {
                            int i = settings.Legends.Count + 1;
                            do { name = "LS_COORD_" + i++; } while (definitions.Has(name));
                        }
                        rec.Name = name;
                        if (!definitions.IsWriteEnabled) definitions.UpgradeOpen();
                        id = definitions.Add(rec);
                        tx.AddNewlyCreatedDBObject(rec, true);
                        Drawing.Append(rec, tx, new Circle(Point3d.Origin, Vector3d.ZAxis, perMetre * 0.5), db.LayerZero);
                        Drawing.Append(rec, tx, new DBText { Position = new Point3d(perMetre * 0.55, 0, 0),
                            Height = perMetre * 0.16, TextString = p.Name }, db.LayerZero);
                    }
                    var record = (BlockTableRecord)tx.GetObject(id, OpenMode.ForRead);
                    var legend = YidaPlant.Read(record) ?? new PlantLegend { Name = p.Name, Form = "未分类", Foliage = "未分类" };
                    legend.Definition = id.Handle.ToString();
                    legend.Code = PlantLegend.AvailableCode("P" + legend.Definition, settings.Legends, used);
                    legend.SourceSpan = legend.MeasureSpan(id);
                    settings.Legends.Add(legend);
                    Register(id, new Scale3d(1), 0, legend.Item(), null);
                    template = templates[legend.Code];
                    templates[p.Name] = template;
                }
                var pos = new Point3d(p.Y * perMetre, p.X * perMetre, p.Z * perMetre);
                var block = new BlockReference(pos, template.Id);
                if (template.Sample != null)
                {
                    block.Normal = template.Sample.Normal;
                    block.Color = template.Sample.Color;
                }
                block.ScaleFactors = template.Scale;
                block.Rotation = template.Angle;
                Drawing.AppendBlock(model, tx, block, template.Sample?.LayerId ?? Drawing.PointLayer(db, tx, template.Item.Category));
                Drawing.SaveItem(block, template.Item, tx, settings);
            }
        }
    }
}
