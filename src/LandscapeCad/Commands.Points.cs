using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using CadApplication = Autodesk.AutoCAD.ApplicationServices.Core.Application;

namespace CadPlugins.LandscapeCad
{
    public sealed partial class Commands
    {
        private static DrawingItem AskItem(Editor ed, string role)
        {
            var item = new DrawingItem
            {
                Role = role,
                Code = AskText(ed, role == Drawing.PavingArea ? "材料编号" : "苗木编号").ToUpperInvariant(),
                Name = AskText(ed, role == Drawing.PavingArea ? "材料名称" : "苗木名称"),
                Specification = AskText(ed, "规格（可回车跳过）", true)
            };
            if (role == Drawing.Point)
                item.Category = Keyword(ed, "分类 常绿乔木 ET / 落叶乔木 DT / 常绿灌木 ES / 落叶灌木 DS / 球形 BALL", "ET",
                    "ET", "DT", "ES", "DS", "BALL");
            if (role == Drawing.PlantArea)
            {
                item.Category = Keyword(ed, "边界类别 [Bed=地被灌木/Lawn=草坪]", "Bed", "Bed", "Lawn");
                if (Keyword(ed, "计量方式 [Area=平方米/Plants=株]", "Area", "Area", "Plants") == "Plants")
                    item.Density = AskNumber(ed, "密度（株/m²）", 5);
            }
            return item;
        }

        private static void ValidateItem(Database db, Transaction tx, ProjectSettings settings, DrawingItem item, ISet<ObjectId> replacing = null)
        {
            var model = item.Role==Drawing.PavingArea ? Drawing.CurrentSpace(db,tx) : Drawing.Model(db,tx);
            foreach (ObjectId id in model)
            {
                if (replacing != null && replacing.Contains(id) || id.IsErased) continue;
                var entity = tx.GetObject(id, OpenMode.ForRead, false) as Entity;
                var previous = Drawing.ReadItem(entity, tx, settings);
                if (previous == null || previous.Code != item.Code) continue;
                if (item.Role == Drawing.PavingArea ? previous.Role != Drawing.PavingArea :
                    previous.Role != Drawing.Point && previous.Role != Drawing.PlantArea) continue;
                if (previous.Name != item.Name || (previous.Specification ?? "") != (item.Specification ?? ""))
                    throw new InvalidOperationException("编号 " + item.Code + " 已用于不同名称或规格，请使用另一编号。");
            }
        }

        [CommandMethod("LANDCAD_POINT", CommandFlags.Modal)]
        public void PlacePoints() => Run((doc, db, ed) =>
        {
            using (var tx = db.TransactionManager.StartTransaction())
            {
                var settings = Settings(db, tx);
                var model = Drawing.Model(db, tx);
                var item = AskItem(ed, Drawing.Point);
                ValidateItem(db, tx, settings, item);
                var sampleId = Pick(ed, "选已有苗木图块作为样块，或回车使用内置圆形符号：", true, typeof(BlockReference));
                ObjectId definition = ObjectId.Null;
                var scale = new Scale3d(1);
                var rotation = 0.0;
                if (!sampleId.IsNull)
                {
                    var sample = (BlockReference)tx.GetObject(sampleId, OpenMode.ForRead);
                    var block = (BlockTableRecord)tx.GetObject(sample.BlockTableRecord, OpenMode.ForRead);
                    if (sample.OwnerId != model.ObjectId || PavingModule.Tagged(sample) || block.IsFromExternalReference || sample.IsDynamicBlock ||
                        !sample.Normal.IsEqualTo(Vector3d.ZAxis))
                        throw new InvalidOperationException("初代只接受本图 XY 平面中的普通块作为样块。");
                    definition = sample.BlockTableRecord;
                    scale = sample.ScaleFactors;
                    rotation = sample.Rotation;
                }
                else
                {
                    var diameter = AskNumber(ed, "图示冠幅（m）", item.Category.EndsWith("T", StringComparison.Ordinal) ? 3 : 0.8);
                    scale = new Scale3d(diameter * 1000 / settings.MillimetersPerUnit);
                }

                var positions = new List<Point3d>();
                if (definition.IsNull) definition = Symbol(db, tx);
                var previewLayer = Drawing.PointLayer(db, tx, item.Category);
                using (var cursor = new CursorBlock(ed, () => new BlockReference(Point3d.Origin, definition)
                    { Rotation = rotation, ScaleFactors = scale, LayerId = previewLayer }))
                while (true)
                {
                    var result = ed.GetPoint(new PromptPointOptions("\n指定种植点（回车结束，Esc 取消本批）：") { AllowNone = true });
                    if (result.Status == PromptStatus.None) break;
                    if (result.Status != PromptStatus.OK) throw new OperationCanceledException();
                    if (positions.Count == 10000) throw new InvalidOperationException("单次布置上限为 10,000 株。");
                    positions.Add(result.Value.TransformBy(ed.CurrentUserCoordinateSystem));
                }

                var points = new HashSet<Point3d>();
                foreach (ObjectId id in model)
                {
                    if (id.IsErased) continue;
                    var block = tx.GetObject(id, OpenMode.ForRead, false) as BlockReference;
                    if (Drawing.ReadItem(block, tx, settings)?.Role == Drawing.Point) points.Add(block.Position);
                }
                positions = positions.Where(points.Add).ToList();
                if (positions.Count == 0) { ed.WriteMessage("\n没有新增可用点位。"); return; }
                ed.WriteMessage("\n将生成 {0} 株，编号 {1}。", positions.Count, item.Code);
                if (Keyword(ed, "提交本批 [Yes/No]", "Yes", "Yes", "No") != "Yes") return;

                Drawing.SaveSettings(db, tx, settings);
                if (definition.IsNull) definition = Symbol(db, tx);
                var layer = Drawing.PointLayer(db, tx, item.Category);
                foreach (var position in positions)
                {
                    var block = new BlockReference(position, definition) { Rotation = rotation, ScaleFactors = scale };
                    Drawing.AppendBlock(model, tx, block, layer);
                    Drawing.SaveItem(block, item, tx, settings);
                }
                tx.Commit();
                ed.WriteMessage("\n已布置 {0} 株。", positions.Count);
            }
        });

        [CommandMethod("LANDCAD_ALONG", CommandFlags.Modal)]
        public void PlaceAlong() => Run((doc, db, ed) =>
        {
            var sampleId = Pick(ed, "选择要沿线布置的植物图块：", false, typeof(BlockReference));
            using (var tx = db.TransactionManager.StartTransaction())
            {
                var model = Drawing.Model(db, tx);
                var sample = (BlockReference)tx.GetObject(sampleId, OpenMode.ForRead);
                var definition = (BlockTableRecord)tx.GetObject(sample.BlockTableRecord, OpenMode.ForRead);
                if (sample.OwnerId != model.ObjectId || PavingModule.Tagged(sample) || definition.IsFromExternalReference || definition.IsDependent)
                    throw new InvalidOperationException("请选择当前模型空间内的本地图块。");
                if (Drawing.IsLocked(sample, tx)) throw new InvalidOperationException("样块图层已锁定，请先解锁。");
                var settings = Settings(db, tx, false);
                var spacing = ReadPathDistance(ed, "输入阵列距离（图纸单位），或在图面点取两点", settings.AlongSpacing);
                double startOffset = 0;
                bool reverse = false, rotate = false, offsetSideways = false;
                while (!offsetSideways)
                {
                    var options = new PromptKeywordOptions(
                        $"\n随路径旋转：{(rotate ? "开" : "关")}。回车或空格选择原路径，或选侧向偏移")
                        { AllowNone = true };
                    options.Keywords.Add("T", "T", "随路径旋转(T)");
                    options.Keywords.Add("W", "W", "侧向偏移(W)");
                    options.Keywords.Add("Options", "Options", "方向及起点(Options)");
                    var choice = ed.GetKeywords(options);
                    if (choice.Status == PromptStatus.None) break;
                    if (choice.Status != PromptStatus.OK) throw new OperationCanceledException();
                    switch (choice.StringResult)
                    {
                        case "T": rotate = !rotate; break;
                        case "W": offsetSideways = true; break;
                        case "Options":
                            reverse = Keyword(ed, "布置方向", reverse ? "Reverse" : "Forward", "Forward", "Reverse") == "Reverse";
                            startOffset = AskNumber(ed, "起点沿路径偏移（图纸单位）", startOffset, true);
                            break;
                    }
                }

                var pathPrompt = offsetSideways ? "侧向偏移模式：选择要偏移的原路径：" :
                    "选择布置路径（直线、圆弧、多段线、圆或样条曲线）：";
                var pathId = Pick(ed, pathPrompt, false,
                    typeof(Line), typeof(Arc), typeof(Polyline), typeof(Polyline2d), typeof(Polyline3d), typeof(Circle), typeof(Spline));
                var sourcePath = (Curve)tx.GetObject(pathId, OpenMode.ForRead);
                if (sourcePath.OwnerId != model.ObjectId) throw new InvalidOperationException("请选择当前模型空间内的路径。");
                using (var shifted = offsetSideways ? ReadOffsetPath(ed, sourcePath, settings) : null)
                {
                    var count = WriteAlong(db, tx, model, sample, definition, shifted ?? sourcePath,
                        settings, spacing, startOffset, reverse, rotate, out var registered);
                    settings.AlongSpacing = spacing;
                    Drawing.SaveSettings(db, tx, settings);
                    tx.Commit();
                    ed.WriteMessage("\n沿线布置完成，新增 {0} 个图块，株距 {1:G} 图纸单位。", count, spacing);
                    if (!registered && count > 0) ed.WriteMessage("\n样块未关联唯一苗木，可用「接管或换苗」纳入苗木表。");
                }
            }
        });

        private static double ReadPathDistance(Editor ed, string prompt, double previous)
        {
            var options = new PromptDistanceOptions("\n" + prompt + "：")
            {
                AllowNegative = false, AllowZero = false, AllowNone = true, UseDefaultValue = true, DefaultValue = previous
            };
            var input = ed.GetDistance(options);
            if (input.Status == PromptStatus.None) return previous;
            if (input.Status != PromptStatus.OK) throw new OperationCanceledException();
            if (!(input.Value > 0) || double.IsInfinity(input.Value))
                throw new InvalidOperationException("距离须为有限正数。");
            return input.Value;
        }

        private static Curve ReadOffsetPath(Editor ed, Curve path, ProjectSettings settings)
        {
            if (path is Line line)
            {
                if (Math.Abs(line.StartPoint.Z - line.EndPoint.Z) > 1e-7)
                    throw new InvalidOperationException("侧向偏移需要与世界坐标 XY 平面平行的路径。");
            }
            else
            {
                if (!path.IsPlanar) throw new InvalidOperationException("侧向偏移需要平面路径。");
                using (var plane = path.GetPlane())
                    if (!plane.Normal.IsParallelTo(Vector3d.ZAxis))
                        throw new InvalidOperationException("侧向偏移需要与世界坐标 XY 平面平行的路径。");
            }
            var length = path.GetDistanceAtParameter(path.EndParam) - path.GetDistanceAtParameter(path.StartParam);
            if (!(length > 0)) throw new InvalidOperationException("路径长度须大于零。");
            var distance = ReadPathDistance(ed, "输入侧向偏移距离（图纸单位），或在图面点取两点", settings.AlongOffset);

            // The meaning of positive offset varies with curve type. Probe at a short distance
            // so a large inward offset cannot be mistaken for a valid outward offset.
            var trialDistance = Math.Min(distance, length * 1e-5);
            while (true)
            {
                var picked = PickOffsetSide(ed);
                picked = new Point3d(picked.X, picked.Y, path.StartPoint.Z);
                var centerPick = (path is Circle circle && circle.Center.DistanceTo(picked) <= 1e-8) ||
                    (path is Arc arc && arc.Center.DistanceTo(picked) <= 1e-8);
                var onPath = centerPick ? path.StartPoint : path.GetClosestPointTo(picked, false);
                if (onPath.DistanceTo(picked) <= 1e-8)
                {
                    ed.WriteMessage("\n请点击路径旁边的空白处。");
                    continue;
                }
                using (var trial = ClosestOffsetCurve(path, trialDistance, onPath, out _))
                {
                    var towardPositive = trial.GetClosestPointTo(onPath, false) - onPath;
                    var side = (picked - onPath).DotProduct(towardPositive);
                    if (towardPositive.Length <= 1e-10)
                        throw new InvalidOperationException("当前路径无法区分偏移侧，请检查曲线是否重叠或退化。");
                    if (Math.Abs(side) <= towardPositive.Length * 1e-8)
                    {
                        ed.WriteMessage("\n请点击路径的左侧或右侧，避开端点延长线。");
                        continue;
                    }
                    var shifted = ClosestOffsetCurve(path, side > 0 ? distance : -distance, picked, out var fragments);
                    if (fragments > 1) ed.WriteMessage("\n偏移得到 {0} 段，使用离点选位置最近的一段。", fragments);
                    settings.AlongOffset = distance;
                    return shifted;
                }
            }
        }

        private static Point3d PickOffsetSide(Editor ed) =>
            WithoutPointSnapping(() => Point(ed, "点取路径的一侧，确定偏移方向："));

        private static T WithoutPointSnapping<T>(Func<T> read)
        {
            var objects = Convert.ToInt32(CadApplication.GetSystemVariable("OSMODE"));
            var objects3d = Convert.ToInt32(CadApplication.GetSystemVariable("3DOSMODE"));
            var grid = Convert.ToInt32(CadApplication.GetSystemVariable("SNAPMODE"));
            try
            {
                CadApplication.SetSystemVariable("OSMODE", objects | 16384);
                CadApplication.SetSystemVariable("3DOSMODE", objects3d | 1);
                CadApplication.SetSystemVariable("SNAPMODE", 0);
                return read();
            }
            finally
            {
                CadApplication.SetSystemVariable("SNAPMODE", grid);
                CadApplication.SetSystemVariable("3DOSMODE", objects3d);
                CadApplication.SetSystemVariable("OSMODE", objects);
            }
        }

        private static Curve ClosestOffsetCurve(Curve path, double distance, Point3d near, out int fragments)
        {
            DBObjectCollection result;
            try
            {
                result = path is Line ? path.GetOffsetCurvesGivenPlaneNormal(Vector3d.ZAxis, distance) : path.GetOffsetCurves(distance);
            }
            catch (Autodesk.AutoCAD.Runtime.Exception error)
            {
                throw new InvalidOperationException("无法在指定侧生成偏移路径，请缩小距离或检查路径。", error);
            }
            Curve selected = null;
            try
            {
                var curves = result.OfType<Curve>().ToArray();
                fragments = curves.Length;
                if (fragments == 0) throw new InvalidOperationException("指定侧偏移后没有有效路径，请缩小偏移距离。");
                selected = fragments == 1 ? curves[0] :
                    curves.OrderBy(curve => curve.GetClosestPointTo(near, false).DistanceTo(near)).First();
                return selected;
            }
            finally
            {
                foreach (DBObject curve in result)
                    if (curve != selected) curve.Dispose();
            }
        }

        private static int WriteAlong(Database db, Transaction tx, BlockTableRecord model, BlockReference sample,
            BlockTableRecord definition, Curve path, ProjectSettings settings, double spacing, double offset,
            bool reverse, bool rotate, out bool registered)
        {
            var start = path.GetDistanceAtParameter(path.StartParam);
            var length = path.GetDistanceAtParameter(path.EndParam) - start;
            if (!(length > 0) || double.IsInfinity(length)) throw new InvalidOperationException("路径长度须为有限正数。");
            if (offset > length) throw new InvalidOperationException("起点偏移不能超过布置路径长度。");
            var last = Math.Floor((length - offset) / spacing + 1e-10);
            if (last >= 10000) throw new InvalidOperationException("单次布置最多 10,000 个点，请增大株距或缩短路径。");

            var item = Drawing.ReadItem(sample, tx, settings);
            if (item == null)
            {
                var matches = settings.Legends.Where(r => r.Definition == definition.Handle.ToString()).Take(2).ToArray();
                if (matches.Length == 1) item = matches[0].Item();
            }
            if (item != null) ValidateItem(db, tx, settings, item);
            var occupied = new HashSet<Point3d>();
            foreach (ObjectId id in model)
                if (!id.IsErased && tx.GetObject(id, OpenMode.ForRead) is BlockReference block &&
                    (block.BlockTableRecord == sample.BlockTableRecord || Drawing.ReadItem(block, tx, settings)?.Role == Drawing.Point))
                    occupied.Add(block.Position);

            int count = 0;
            var sources = new ObjectIdCollection(new[] { sample.ObjectId });
            for (int i = 0; i <= (int)last; i++)
            {
                var d = Math.Min(length, offset + spacing * i);
                if (path.Closed && offset == 0 && i > 0 && length - d <= spacing * 1e-10) break;
                var along = start + (reverse ? length - d : d);
                var position = along == start ? path.StartPoint :
                    along == start + length ? path.EndPoint : path.GetPointAtDist(along);
                if (!occupied.Add(position)) continue;
                using (var map = new IdMapping())
                {
                    db.DeepCloneObjects(sources, model.ObjectId, map, false);
                    var copy = (BlockReference)tx.GetObject(map[sample.ObjectId].Value, OpenMode.ForWrite);
                    if (rotate)
                    {
                        var tangent = path.GetFirstDerivative(path.GetParameterAtDistance(along));
                        if (reverse) tangent = -tangent;
                        if (Math.Abs(tangent.X) > 1e-12 || Math.Abs(tangent.Y) > 1e-12)
                            copy.TransformBy(Matrix3d.Rotation(Math.Atan2(tangent.Y, tangent.X), Vector3d.ZAxis, sample.Position));
                    }
                    copy.TransformBy(Matrix3d.Displacement(position - sample.Position));
                    if (item != null) Drawing.SaveItem(copy, item, tx, settings);
                }
                count++;
            }
            registered = item != null;
            return count;
        }

        private static ObjectId Symbol(Database db, Transaction tx)
        {
            const string name = "LANDSCAPECAD_PLANT_CIRCLE_V1";
            var table = (BlockTable)tx.GetObject(db.BlockTableId, OpenMode.ForRead);
            if (table.Has(name)) return table[name];
            table.UpgradeOpen();
            var definition = new BlockTableRecord { Name = name };
            var id = table.Add(definition);
            tx.AddNewlyCreatedDBObject(definition, true);
            Drawing.Append(definition, tx, new Circle(Point3d.Origin, Vector3d.ZAxis, 0.5), db.LayerZero);
            return id;
        }

        [CommandMethod("LANDCAD_ADOPT", CommandFlags.Modal)]
        public void Adopt() => Run((doc, db, ed) =>
        {
            var targets = Select(ed, "选择要登记或换苗的已有图块：", "INSERT");
            var item = AskItem(ed, Drawing.Point);
            using (var tx = db.TransactionManager.StartTransaction())
            {
                var settings = Settings(db, tx);
                var model = Drawing.Model(db, tx);
                var blocks = targets.Distinct().Select(id => tx.GetObject(id, OpenMode.ForRead) as BlockReference)
                    .Where(block => block != null && block.OwnerId == model.ObjectId && !PavingModule.Tagged(block) && !Drawing.IsLocked(block, tx) &&
                        !((BlockTableRecord)tx.GetObject(block.BlockTableRecord, OpenMode.ForRead)).IsFromExternalReference)
                    .ToList();
                if (blocks.Count == 0) throw new InvalidOperationException("选集中没有有效且未锁定的本地图块。");
                ValidateItem(db, tx, settings, item, new HashSet<ObjectId>(blocks.Select(block => block.ObjectId)));
                ed.WriteMessage("\n可登记 {0} 株，跳过 {1} 项。位置、比例和图层沿用原图。", blocks.Count, targets.Length - blocks.Count);
                if (Keyword(ed, "确认登记或换苗 [Yes/No]", "Yes", "Yes", "No") != "Yes") return;
                Drawing.SaveSettings(db, tx, settings);
                foreach (var block in blocks) Drawing.SaveItem(block, item, tx, settings);
                tx.Commit();
            }
        });
    }
}
