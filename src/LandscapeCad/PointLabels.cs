using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using WorldDraw = Autodesk.AutoCAD.GraphicsInterface.WorldDraw;

namespace CadPlugins.LandscapeCad
{
    public sealed partial class Commands
    {
        [CommandMethod("LANDCAD_POINTLABEL", CommandFlags.Modal)]
        public void PointLabel() => Run((doc, db, ed) =>
        {
            var options = new PromptPointOptions("\n在苗木冠幅内点取位置");
            options.Keywords.Add("G", "G", "群植(G)");
            var picked = WithoutPointSnapping(() => ed.GetPoint(options));
            if (picked.Status == PromptStatus.Keyword && picked.StringResult == "G")
            {
                Label();
                return;
            }
            if (picked.Status != PromptStatus.OK) throw new OperationCanceledException();

            using (var tx = db.TransactionManager.StartTransaction())
            {
                var settings = Settings(db, tx);
                var model = Drawing.Model(db, tx);
                var crowns = new LabelCrowns(tx, model, settings);
                var source = crowns.At(ed, picked.Value.TransformBy(ed.CurrentUserCoordinateSystem));
                if (source.Block == null) throw new InvalidOperationException("请在已登记或已导入图例的苗木冠幅内点取。");
                var item = new DrawingItem
                {
                    Role = Drawing.Label, Sources = new[] { source.Block.Handle.ToString() },
                    LabelPlacement = LabelPlacement.ViewAligned
                };
                CreatePointLabel(ed, db, tx, model, settings, item, source.Item, source.Center);
                tx.Commit();
            }
        });

        [CommandMethod("LANDCAD_CHAINLABEL", CommandFlags.Modal)]
        public void ChainLabel() => ConnectedLabel(false);

        [CommandMethod("LANDCAD_ARCLABEL", CommandFlags.Modal)]
        public void ArcLabel() => ConnectedLabel(true);

        private static void ConnectedLabel(bool arc) => Run((doc, db, ed) =>
        {
            using (var tx = db.TransactionManager.StartTransaction())
            {
                var settings = Settings(db, tx);
                var model = Drawing.Model(db, tx);
                using (var preview = new LabelPathPreview(settings.LabelPathColor))
                {
                    var plants = PickLabelPlants(ed, tx, model, settings, preview);
                    var centers = plants.Select(plant => plant.Center).ToArray();
                    var arcSide = arc ? PickLabelArcSide(ed, centers, preview) : 0;
                    var item = new DrawingItem
                    {
                        Role = Drawing.Label, LabelPlacement = LabelPlacement.ViewAligned, CenterChain = true,
                        Sources = plants.Select(plant => plant.Block.Handle.ToString()).ToArray(), ArcSide = arcSide
                    };
                    var leader = CreatePointLabel(ed, db, tx, model, settings, item, plants[0].Item, centers[centers.Length - 1]);
                    var path = new Polyline(plants.Count) { ColorIndex = settings.LabelPathColor };
                    Drawing.Append(model, tx, path, leader.LayerId);
                    WriteLabelPath(path, centers, item.ArcSide);
                    PolylineLabelLink.Bind(leader, path, tx);
                }
                tx.Commit();
            }
        });

        private static MLeader CreatePointLabel(Editor ed, Database db, Transaction tx, BlockTableRecord model,
            ProjectSettings settings, DrawingItem item, DrawingItem plant, Point3d anchor)
        {
            return CreateInteractiveLabel(ed, db, tx, model, settings, item, plant, anchor,
                PointLabelText(plant, item.Sources.Length, settings.ShowTreeLabelUnits));
        }

        internal static MLeader CreateInteractiveLabel(Editor ed, Database db, Transaction tx, BlockTableRecord model,
            ProjectSettings settings, DrawingItem item, DrawingItem plant, Point3d anchor, string text, bool diagonal = false,
            IndexSymbol.Guides guides = null)
        {
            if(guides==null)guides = new IndexSymbol.Guides(ed,db,tx,ObjectId.Null);
            var axis = guides.Right;
            var elbow = PickCreationPoint(guides,anchor,anchor,null,item.Material!=null,diagonal).Value;
            double defaultLength;
            using (var sample = new MText())
            {
                sample.SetDatabaseDefaults(db);
                sample.TextStyleId = OutputTextStyle(db, tx, settings);
                sample.TextHeight = settings.ModelTextHeight;
                sample.Contents = text;
                defaultLength = ViewLabelGeometry.DefaultLength(sample.ActualWidth, sample.TextHeight);
            }
            var fallback = elbow + axis * ((elbow - anchor).DotProduct(axis) < 0 ? -defaultLength : defaultLength);
            var leader = CreateViewLabel(db, tx, model, settings, item, plant, anchor, elbow, fallback, axis, text);
            if (!PointLabelGrips.TryLine(leader, out var line)) throw new InvalidOperationException("无法生成三点引线。");
            using (var preview = (MLeader)leader.Clone())
            {
                leader.Visible = false;
                var end = PickCreationPoint(guides,anchor,elbow,preview,item.Material!=null,diagonal);
                if (!end.HasValue && diagonal) end = fallback;
                if (!end.HasValue)
                {
                    var distance = (elbow - anchor).DotProduct(axis);
                    if (Math.Abs(distance) < 1e-8) distance = settings.ModelTextHeight;
                    var alignedBend = anchor + axis * distance;
                    leader.SetVertex(line, 1, alignedBend);
                    end = alignedBend + axis * (Math.Sign(distance) * defaultLength);
                }
                ViewLabelGeometry.SetEnd(leader, line, end.Value);
                leader.Visible = true;
            }
            return leader;
        }

        internal static MLeader CreateViewLabel(Database db, Transaction tx, BlockTableRecord model, ProjectSettings settings,
            DrawingItem item, DrawingItem plant, Point3d anchor, Point3d elbow, Point3d position, Vector3d axis, string text)
        {
            var angle = Math.Atan2(axis.Y, axis.X);
            var rotate = Matrix3d.Rotation(angle, Vector3d.ZAxis, elbow);
            var local = rotate.Inverse();
            var leader = CreateLabel(db, tx, model, settings, plant, item, anchor.TransformBy(local),
                position.TransformBy(local), text, elbow);
            leader.TransformBy(rotate);
            if (PointLabelGrips.TryLine(leader, out var line)) ViewLabelGeometry.SetEnd(leader, line, position);
            PointLabelGrips.Tag(leader, tx);
            return leader;
        }

        private static List<(BlockReference Block, DrawingItem Item, Point3d Center)> PickLabelPlants(
            Editor ed, Transaction tx, BlockTableRecord model, ProjectSettings settings, LabelPathPreview preview,
            bool includeYida = false) => WithoutPointSnapping(() =>
        {
            LabelCrowns crowns = null;
            var plants = new List<(BlockReference Block, DrawingItem Item, Point3d Center)>();
            var selected = new HashSet<ObjectId>();
            var prompt = new PromptPointOptions("\n在苗木冠幅内依次点取，按空格／回车完成选择") { AllowNone = true };
            while (true)
            {
                var picked = ed.GetPoint(prompt);
                if (picked.Status == PromptStatus.None) break;
                if (picked.Status != PromptStatus.OK) throw new OperationCanceledException();
                if (crowns == null) crowns = new LabelCrowns(tx, model, settings, includeYida);
                var plant = crowns.At(ed, picked.Value.TransformBy(ed.CurrentUserCoordinateSystem));
                if (plant.Block == null) { ed.WriteMessage("\n未识别到苗木，已跳过。"); continue; }
                if (plants.Count > 0)
                {
                    var first = plants[0];
                    if (!string.Equals(first.Item.Code, plant.Item.Code, StringComparison.OrdinalIgnoreCase))
                    { ed.WriteMessage("\n与第一株苗木编号不同，已跳过。"); continue; }
                    if (Math.Abs(first.Center.Z - plant.Center.Z) > LabelPlaneTolerance(settings))
                    { ed.WriteMessage("\n苗木高度与第一株不同，已跳过。"); continue; }
                }
                if (!selected.Add(plant.Block.ObjectId)) continue;
                plants.Add(plant);
                preview.Append(plant.Center);
                ed.WriteMessage("\n已选 {0} 株 {1}。", plants.Count, plant.Item.Name);
            }
            if (plants.Count < 2) throw new InvalidOperationException("请至少选取两株同编号苗木。");
            return plants;
        });

        private static void WriteLabelPath(Polyline path, Point3d[] centers, int arcSide)
        {
            if (!path.IsWriteEnabled) path.UpgradeOpen();
            path.Elevation = centers[centers.Length - 1].Z;
            while (path.NumberOfVertices > centers.Length) path.RemoveVertexAt(path.NumberOfVertices - 1);
            for (var i = 0; i < centers.Length; i++)
            {
                var point = new Point2d(centers[i].X, centers[i].Y);
                if (i < path.NumberOfVertices) path.SetPointAt(i, point);
                else path.AddVertexAt(i, point, 0, 0, 0);
            }
            if (arcSide != 0) WriteLabelArcBulges(path, arcSide);
        }

        internal static void WriteLabelArcBulges(Polyline path, int side)
        {
            // A sagitta of 11% of the chord gives a shallow arc toward the picked side.
            for (var i = 0; i + 1 < path.NumberOfVertices; i++)
                path.SetBulgeAt(i, path.GetPoint2dAt(i).GetDistanceTo(path.GetPoint2dAt(i + 1)) > 1e-8 ? -0.22 * side : 0);
            path.SetBulgeAt(path.NumberOfVertices - 1, 0);
        }

        private sealed class LabelCrowns
        {
            private readonly PlantLabelCatalog catalog;
            private readonly List<(BlockReference Block, Extents3d Bounds)> entries = new List<(BlockReference, Extents3d)>();

            internal LabelCrowns(Transaction tx, BlockTableRecord model, ProjectSettings settings, bool includeYida = false)
            {
                catalog = new PlantLabelCatalog(tx, settings, includeYida);
                foreach (ObjectId id in model)
                {
                    if (id.IsErased || id.ObjectClass.DxfName != "INSERT") continue;
                    if (!(tx.GetObject(id, OpenMode.ForRead) is BlockReference block) || !block.Visible || !catalog.MayContain(block)) continue;
                    var layer = (LayerTableRecord)tx.GetObject(block.LayerId, OpenMode.ForRead);
                    if (layer.IsOff || layer.IsFrozen) continue;
                    entries.Add((block, PlantExtents(block)));
                }
            }

            internal (BlockReference Block, DrawingItem Item, Point3d Center) At(Editor ed, Point3d point)
            {
                double tolerance;
                using (var view = ed.GetCurrentView()) tolerance = view.Height * 0.003;
                var best = double.PositiveInfinity;
                var containsBest = false;
                (BlockReference Block, DrawingItem Item, Point3d Center) found = default;
                foreach (var entry in entries)
                {
                    var min = entry.Bounds.MinPoint;
                    var max = entry.Bounds.MaxPoint;
                    if (point.X < min.X - tolerance || point.X > max.X + tolerance ||
                        point.Y < min.Y - tolerance || point.Y > max.Y + tolerance) continue;
                    var contains = point.X >= min.X && point.X <= max.X && point.Y >= min.Y && point.Y <= max.Y;
                    var candidate = BoundsCenter(entry.Bounds, entry.Block.Position.Z);
                    var dx = point.X - candidate.X;
                    var dy = point.Y - candidate.Y;
                    var score = dx * dx + dy * dy;
                    // Prefer a crown that contains the pick over nearby marks within the screen tolerance.
                    if (contains == containsBest ? score >= best : containsBest) continue;
                    var item = catalog.Read(entry.Block);
                    if (item == null) continue;
                    best = score;
                    containsBest = contains;
                    found = (entry.Block, item, candidate);
                }
                return found;
            }
        }

        private static Extents3d PlantExtents(BlockReference block)
        {
            try { return block.GeometricExtents; }
            catch (Autodesk.AutoCAD.Runtime.Exception error) when (error.ErrorStatus == ErrorStatus.InvalidExtents)
            { return new Extents3d(block.Position, block.Position); }
        }

        private static Point3d BoundsCenter(Extents3d bounds, double z) =>
            new Point3d((bounds.MinPoint.X + bounds.MaxPoint.X) / 2, (bounds.MinPoint.Y + bounds.MaxPoint.Y) / 2, z);

        private static Point3d PlantCenter(BlockReference block) => BoundsCenter(PlantExtents(block), block.Position.Z);

        private static double LabelPlaneTolerance(ProjectSettings settings) => Math.Max(1e-7, 0.01 / settings.MillimetersPerUnit);

        private static Point3d? PickCreationPoint(IndexSymbol.Guides guides, Point3d anchor, Point3d bend,
            MLeader preview, bool material, bool diagonal)
        {
            bool third = preview != null;
            var alignment = guides.Leader(third ? 2 : 1, new[] { anchor, bend, bend }, guides.Right);
            var prompt = third
                ? (diagonal ? "点取文字引线末端，空格使用默认长度" : "点取文字引线末端，空格与第一点水平对齐")
                : (diagonal ? "指定 45° 引线折点" : "指定引线折点");
            int line = 0;
            if (third) PointLabelGrips.TryLine(preview, out line);
            using (var first = new Line(anchor, anchor))
            {
                first.ColorIndex = material ? 3 : 1;
                void Draw(WorldDraw draw, Point3d position)
                {
                    if (third)
                    {
                        ViewLabelGeometry.SetEnd(preview, line, position);
                        draw.Geometry.Draw(preview);
                    }
                    else
                    {
                        first.EndPoint = position;
                        draw.Geometry.Draw(first);
                    }
                }
                var jig = new GuidePointJig(prompt,alignment,Draw,free:false,diagonal:diagonal && !third);
                while (true)
                {
                    var point = jig.Pick(guides.Editor,allowNone:third);
                    if (third || point.Value.DistanceTo(anchor) > 1e-9) return point;
                    guides.Editor.WriteMessage("\n折点须与第一点分开。");
                }
            }
        }

        internal static void LabelAngle() => Run((doc, db, ed) =>
        {
            var id = Pick(ed, "选择要调整角度的三点苗木标注", false, typeof(MLeader));
            using (var tx = db.TransactionManager.StartTransaction())
            {
                var settings = Settings(db, tx);
                var leader = (MLeader)tx.GetObject(id, OpenMode.ForRead);
                var item = Drawing.ReadItem(leader, tx, settings);
                var lines = LabelLines(leader);
                if (item?.Role != Drawing.Label || item.LabelPlacement == LabelPlacement.Standard ||
                    lines.Length != 1 || leader.VerticesCount(lines[0]) != 3)
                    throw new InvalidOperationException("请选择由苗木标注生成的三点引线。");
                if (Drawing.IsLocked(leader, tx)) throw new InvalidOperationException("请先解锁标注所在图层。");
                var axis = ViewLabelGeometry.Axis(leader);
                var viewAxis = ViewLabelGeometry.ViewHorizontal(ed);
                double Degrees(Vector3d vector) => Math.Atan2(vector.Y, vector.X) * 180 / Math.PI;
                ed.WriteMessage("\n当前标注角度 {0:0.##}°。", Degrees(axis));
                var requested = AskNumber(ed, "输入相对世界坐标的角度（度），回车对齐当前视图", Degrees(viewAxis), true, true);
                var line = lines[0];
                var elbow = leader.GetVertex(line, 1);
                var end = LabelTextPosition(leader, line, item.LabelPlacement);
                var distance = (end - elbow).DotProduct(axis);
                if (Math.Abs(distance) < 1e-9 && !ViewLabelGeometry.UsesExactEnd(leader)) distance = leader.TextHeight;
                var radians = requested % 360 * Math.PI / 180;
                var direction = Vector3d.XAxis.RotateBy(radians, Vector3d.ZAxis);
                leader.UpgradeOpen();
                ViewLabelGeometry.RotateAtBend(leader, line, direction, distance);
                item.LabelPlacement = LabelPlacement.ViewAligned;
                PointLabelGrips.Tag(leader, tx);
                Drawing.SaveItem(leader, item, tx, settings);
                tx.Commit();
            }
        });
    }
}
