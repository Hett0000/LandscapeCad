using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;

namespace CadPlugins.LandscapeCad
{
    public sealed partial class Commands
    {
        [CommandMethod("LANDCAD_BOXLABEL", CommandFlags.Modal)]
        public void BoxLabels() => Run((doc, db, ed) =>
        {
            var selected = Select(ed, "框选要标注的植物图块，空格／回车完成", "INSERT");
            if (selected.Length == 0) return;
            using (var tx = db.TransactionManager.StartTransaction())
            {
                var settings = Settings(db, tx);
                var model = Drawing.Model(db, tx);
                var catalog = new PlantLabelCatalog(tx, settings, includeYida: true);
                var axis = ViewLabelGeometry.ViewHorizontal(ed);
                var up = Vector3d.ZAxis.CrossProduct(axis);
                var origin = ((BlockReference)tx.GetObject(selected[0], OpenMode.ForRead)).Position;
                Point2d Project(Point3d point) => new Point2d((point - origin).DotProduct(axis), (point - origin).DotProduct(up));
                Point3d World(double x, double y, double z) => new Point3d(origin.X, origin.Y, z) + axis * x + up * y;

                BoxLabelLayout.Box Bounds(Extents3d extents)
                {
                    var min = extents.MinPoint;
                    var max = extents.MaxPoint;
                    var a = Project(min);
                    var b = Project(max);
                    var c = Project(new Point3d(min.X, max.Y, min.Z));
                    var d = Project(new Point3d(max.X, min.Y, min.Z));
                    return new BoxLabelLayout.Box(Math.Min(Math.Min(a.X, b.X), Math.Min(c.X, d.X)),
                        Math.Min(Math.Min(a.Y, b.Y), Math.Min(c.Y, d.Y)), Math.Max(Math.Max(a.X, b.X), Math.Max(c.X, d.X)),
                        Math.Max(Math.Max(a.Y, b.Y), Math.Max(c.Y, d.Y)));
                }

                var crowns = new List<BoxLabelLayout.Plant>();
                foreach (var id in selected.Distinct())
                {
                    if (id.IsErased || !(tx.GetObject(id, OpenMode.ForRead) is BlockReference block) || block.OwnerId != model.ObjectId) continue;
                    var plant = catalog.Read(block);
                    if (plant == null || string.IsNullOrEmpty(plant.Code)) continue;
                    var bounds = PlantExtents(block);
                    var center = BoundsCenter(bounds, block.Position.Z);
                    crowns.Add(new BoxLabelLayout.Plant { Id = id, Item = plant, Center = center, Position = Project(center), Crown = Bounds(bounds) });
                }
                if (crowns.Count == 0) throw new InvalidOperationException("未识别到植物图块。普通图块可先通过图块设置导入图例。");

                var occupied = new List<BoxLabelLayout.Box>();
                var labeled = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var visibleLayers = new Dictionary<ObjectId, bool>();
                foreach (ObjectId id in model)
                {
                    if (id.IsErased) continue;
                    var type = id.ObjectClass.DxfName;
                    if (type != "MTEXT" && type != "TEXT" && type != "MULTILEADER" && type != "DIMENSION" && type != "ACAD_TABLE") continue;
                    if (!(tx.GetObject(id, OpenMode.ForRead) is Entity entity)) continue;
                    if (entity is MLeader label)
                    {
                        var item = Drawing.ReadItem(label, tx, settings);
                        if (item?.Role == Drawing.Label && item.Sources != null) labeled.UnionWith(item.Sources);
                    }
                    if (!entity.Visible) continue;
                    if (!visibleLayers.TryGetValue(entity.LayerId, out var visible))
                    {
                        var layer = (LayerTableRecord)tx.GetObject(entity.LayerId, OpenMode.ForRead);
                        visibleLayers.Add(entity.LayerId, visible = !layer.IsOff && !layer.IsFrozen);
                    }
                    if (!visible) continue;
                    if (entity is MLeader leader)
                    {
                        if (leader.ContentType != ContentType.MTextContent) continue;
                        using (var text = leader.MText)
                            if (text != null && text.Bounds.HasValue) occupied.Add(Bounds(text.Bounds.Value));
                    }
                    else if (entity.Bounds.HasValue) occupied.Add(Bounds(entity.Bounds.Value));
                }

                var plants = crowns.Where(plant => !labeled.Contains(plant.Id.Handle.ToString())).ToArray();
                if (plants.Length == 0)
                {
                    ed.WriteMessage("\n框选范围内的苗木已有标注。");
                    return;
                }
                if (string.IsNullOrEmpty(settings.ProjectId)) Drawing.SaveSettings(db, tx, settings);

                var h = settings.ModelTextHeight;
                var footprint = new BoxLabelLayout.Box(crowns.Min(plant => plant.Crown.Left), crowns.Min(plant => plant.Crown.Bottom),
                    crowns.Max(plant => plant.Crown.Right), crowns.Max(plant => plant.Crown.Top));
                var groups = BoxLabelLayout.Group(plants, h, LabelPlaneTolerance(settings));
                var textStyle = OutputTextStyle(db, tx, settings);
                BoxLabelLayout.Row Measure(BoxLabelLayout.Plant plant, int count)
                {
                    var contents = PointLabelText(plant.Item, count, settings.ShowTreeLabelUnits);
                    using (var sample = new MText())
                    {
                        sample.SetDatabaseDefaults(db);
                        sample.TextStyleId = textStyle;
                        sample.TextHeight = h;
                        sample.Contents = contents;
                        return new BoxLabelLayout.Row { Text = contents, Width = sample.ActualWidth,
                            Height = Math.Max(h, sample.ActualHeight) + h * (settings.TextMask ? 1.0 : 0.65) };
                    }
                }

                var rows = BoxLabelLayout.Arrange(groups, footprint, occupied, h, Measure).ToArray();
                foreach (var row in rows)
                {
                    var item = new DrawingItem { Role = Drawing.Label, LabelPlacement = LabelPlacement.ViewAligned,
                        CenterChain = row.Path.Length > 1, Sources = row.Path.Select(plant => plant.Id.Handle.ToString()).ToArray() };
                    var anchor = row.Anchor.Center;
                    var leader = CreateViewLabel(db, tx, model, settings, item, row.Anchor.Item, anchor,
                        World(row.BendX, row.Baseline, anchor.Z), World(row.EndX, row.Baseline, anchor.Z), axis, row.Text);
                    if (item.CenterChain)
                    {
                        var path = new Polyline(row.Path.Length) { ColorIndex = settings.LabelPathColor };
                        Drawing.Append(model, tx, path, leader.LayerId);
                        WriteLabelPath(path, row.Path.Select(plant => plant.Center).ToArray(), 0);
                        PolylineLabelLink.Bind(leader, path, tx);
                    }
                }
                tx.Commit();
                ed.WriteMessage("\n已标注 {0} 株苗木，生成 {1} 条标注（含 {2} 条折线）。跳过已有标注 {3} 株，未识别图块 {4} 个。",
                    plants.Length, rows.Length, rows.Count(row => row.Path.Length > 1), crowns.Count - plants.Length, selected.Length - crowns.Count);
            }
        });
    }
}
