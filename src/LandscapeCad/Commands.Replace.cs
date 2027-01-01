using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.BoundaryRepresentation;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;

namespace CadPlugins.LandscapeCad
{
    public sealed partial class Commands
    {
        [CommandMethod("LANDCAD_REPLACE", CommandFlags.Modal)]
        public void ReplacePlants() => Run((doc, db, ed) =>
        {
            var targetId = Pick(ed, "选取目标植物图块：", false, typeof(BlockReference));
            using (var tx = db.TransactionManager.StartTransaction())
            {
                var model = Drawing.Model(db, tx);
                var settings = Settings(db, tx, false);
                var target = ReplacementBlock(tx.GetObject(targetId, OpenMode.ForRead), model.ObjectId, tx);
                if (target == null || Drawing.IsLocked(target, tx))
                    throw new InvalidOperationException("请选择本图模型空间内未锁定的二维植物图块作为目标。");
                var selected = Select(ed, "点选或框选要被替换的植物图块，空格或回车确认：", "INSERT");
                var seeds = selected.Where(id => id != targetId)
                    .Select(id => ReplacementBlock(tx.GetObject(id, OpenMode.ForRead), model.ObjectId, tx))
                    .Where(block => block != null).ToArray();
                if (seeds.Length == 0) throw new InvalidOperationException("请至少选中一个有效的被替换图块。");

                var scope = new PromptKeywordOptions("\n选择替换范围，回车或空格替换全图同类图块")
                    { AllowNone = true };
                scope.Keywords.Add("S", "S", "所选块(S)");
                scope.Keywords.Add("E", "E", "范围图块(E)");
                scope.Keywords.Add("D", "D", "范围线(D)");
                var scopeInput = ed.GetKeywords(scope);
                if (scopeInput.Status != PromptStatus.OK && scopeInput.Status != PromptStatus.None) throw new OperationCanceledException();
                var mode = scopeInput.Status == PromptStatus.None ? "" : scopeInput.StringResult;
                var ranges = mode == "E"
                    ? Select(ed, "选择作为范围的图块，按其平面外包范围筛选：", "INSERT")
                    : mode == "D" ? Select(ed, "选择闭合范围线（闭合二维多段线或圆）：", "LWPOLYLINE,CIRCLE")
                    : Array.Empty<ObjectId>();

                var legends = settings.Legends.ToLookup(row => row.Definition, StringComparer.OrdinalIgnoreCase);
                DrawingItem ItemFor(BlockReference block)
                {
                    var item = Drawing.ReadItem(block, tx, settings);
                    if (item?.Role == Drawing.Point) return item;
                    var matches = legends[EffectiveDefinition(block).Handle.ToString()].Take(2).ToArray();
                    return matches.Length == 1 ? matches[0].Item() : null;
                }
                var patterns = seeds.ToLookup(EffectiveDefinition, block => ItemFor(block)?.Code);
                var candidates = mode == "S" ? seeds : model.Cast<ObjectId>()
                    .Where(id => !id.IsErased && id != targetId && !ranges.Contains(id))
                    .Select(id => ReplacementBlock(tx.GetObject(id, OpenMode.ForRead), model.ObjectId, tx))
                    .Where(block => block != null && patterns.Contains(EffectiveDefinition(block)))
                    .Where(block => patterns[EffectiveDefinition(block)].Any(code => code == null ||
                        string.Equals(code, ItemFor(block)?.Code, StringComparison.OrdinalIgnoreCase))).ToArray();
                candidates = FilterReplacementRange(candidates, ranges, mode, model.ObjectId, tx);
                var writable = candidates.Where(block => !Drawing.IsLocked(block, tx)).ToArray();
                int locked = candidates.Length - writable.Length;
                if (writable.Length == 0)
                {
                    ed.WriteMessage("\n范围内没有可替换的图块，跳过锁层图块 {0} 个。", locked);
                    return;
                }

                var replacement = ItemFor(target);
                var inferred = replacement == null && writable.Any(block => Drawing.ReadItem(block, tx, settings)?.Role == Drawing.Point);
                if (inferred) replacement = InferReplacementItem(target, model, tx, settings);
                if (replacement != null)
                    ValidateItem(db, tx, settings, replacement, new HashSet<ObjectId>(writable.Select(block => block.ObjectId)));

                var template = new ObjectIdCollection(new[] { targetId });
                foreach (var block in writable)
                {
                    var keepCount = !inferred || Drawing.ReadItem(block, tx, settings)?.Role == Drawing.Point;
                    using (var map = new IdMapping())
                    {
                        db.DeepCloneObjects(template, model.ObjectId, map, false);
                        var copy = (BlockReference)tx.GetObject(map[targetId].Value, OpenMode.ForWrite);
                        copy.SetPropertiesFrom(block);
                        copy.TransformBy(Matrix3d.Rotation(block.Rotation - copy.Rotation, Vector3d.ZAxis, copy.Position));
                        copy.TransformBy(Matrix3d.Displacement(block.Position - copy.Position));
                        var originalId = block.ObjectId;
                        block.UpgradeOpen();
                        block.SwapIdWith(copy.ObjectId, false, false);
                        if (copy.ObjectId != originalId)
                            throw new InvalidOperationException("替换图块时无法保留原图块标识。");
                        block.Erase();
                        if (replacement != null && keepCount) Drawing.SaveItem(copy, replacement, tx, settings);
                    }
                }
                tx.Commit();
                ed.WriteMessage("\n已替换 {0} 个图块，跳过锁层图块 {1} 个。可用「乔灌标注检查」核对标注，使用「更新表格」重新统计。", writable.Length, locked);
                if (inferred) ed.WriteMessage("\n已按目标块资料保留计量，苗木名称「{0}」，编号 {1}。", replacement.Name, replacement.Code);
            }
        });

        private static DrawingItem InferReplacementItem(BlockReference target, BlockTableRecord model, Transaction tx,
            ProjectSettings settings)
        {
            var targetDefinition = EffectiveDefinition(target);
            var record = (BlockTableRecord)tx.GetObject(targetDefinition, OpenMode.ForRead);
            var item = YidaPlant.Read(record)?.Item() ?? new DrawingItem { Role = Drawing.Point, Name = record.Name, Unit = "株" };
            var unavailable = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (ObjectId id in model)
            {
                if (id.IsErased) continue;
                var entity = tx.GetObject(id, OpenMode.ForRead) as Entity;
                var old = Drawing.ReadItem(entity, tx, settings);
                if (old == null || (old.Role != Drawing.Point && old.Role != Drawing.PlantArea)) continue;
                if (entity is BlockReference block && old.Role == Drawing.Point && EffectiveDefinition(block) == targetDefinition &&
                    old.Name == item.Name && (old.Specification ?? "") == (item.Specification ?? "") &&
                    old.Unit == item.Unit && old.Category == item.Category) continue;
                unavailable.Add(old.Code);
            }
            item.Code = PlantLegend.AvailableCode("P" + record.Handle, settings.Legends, unavailable);
            return item;
        }

        private static ObjectId EffectiveDefinition(BlockReference block) =>
            block.IsDynamicBlock ? block.DynamicBlockTableRecord : block.BlockTableRecord;

        private static BlockReference ReplacementBlock(DBObject entity, ObjectId owner, Transaction tx)
        {
            if (!(entity is BlockReference block) || block.GetType() != typeof(BlockReference) || block.OwnerId != owner || PavingModule.Tagged(block) ||
                !block.Normal.IsEqualTo(Vector3d.ZAxis)) return null;
            var definition = (BlockTableRecord)tx.GetObject(EffectiveDefinition(block), OpenMode.ForRead);
            return definition.IsFromExternalReference || definition.IsDependent ? null : block;
        }

        private static BlockReference[] FilterReplacementRange(BlockReference[] candidates, ObjectId[] ranges,
            string mode, ObjectId owner, Transaction tx)
        {
            if (mode != "E" && mode != "D") return candidates;
            return WithRangeFootprints(ranges, mode == "E", owner, tx,
                contains => candidates.Where(block => contains(block.Position)).ToArray());
        }

        private static T WithRangeFootprints<T>(ObjectId[] ranges, bool blockBounds, ObjectId owner, Transaction tx,
            Func<Func<Point3d, bool>, T> evaluate)
        {
            if (ranges.Length == 0) throw new InvalidOperationException("请选择有效范围。");
            var footprints = new List<Func<Point3d, bool>>();
            var regions = new List<Region>();
            var boundaries = new List<Brep>();
            try
            {
                foreach (var id in ranges)
                {
                    var entity = (Entity)tx.GetObject(id, OpenMode.ForRead);
                    if (entity.OwnerId != owner) throw new InvalidOperationException("范围须在当前模型空间。");
                    if (blockBounds)
                    {
                        var bounds = entity.GeometricExtents;
                        footprints.Add(p => p.X >= bounds.MinPoint.X && p.X <= bounds.MaxPoint.X &&
                            p.Y >= bounds.MinPoint.Y && p.Y <= bounds.MaxPoint.Y);
                    }
                    else if (entity is Circle circle && circle.Normal.IsParallelTo(Vector3d.ZAxis))
                    {
                        var center = new Point2d(circle.Center.X, circle.Center.Y);
                        var radius = circle.Radius;
                        footprints.Add(p => center.GetDistanceTo(new Point2d(p.X, p.Y)) <= radius + 1e-8);
                    }
                    else if (entity is Polyline poly)
                    {
                        var region = RegionGeometry.Shape(poly);
                        regions.Add(region);
                        var boundary = new Brep(region);
                        boundaries.Add(boundary);
                        var elevation = poly.Elevation;
                        footprints.Add(p =>
                        {
                            using (var hit = boundary.GetPointContainment(new Point3d(p.X, p.Y, elevation), out var location))
                                return location == PointContainment.Inside || location == PointContainment.OnBoundary ||
                                    hit is Autodesk.AutoCAD.BoundaryRepresentation.Face;
                        });
                    }
                    else throw new InvalidOperationException("请选择与世界坐标 XY 平面平行的闭合范围线。");
                }
                return evaluate(point => footprints.Any(contains => contains(point)));
            }
            finally
            {
                foreach (var boundary in boundaries) boundary.Dispose();
                foreach (var region in regions) region.Dispose();
            }
        }
    }
}
