using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;

namespace CadPlugins.LandscapeCad
{
    public sealed partial class Commands
    {
        [CommandMethod("LANDCAD_BEDOUTLINE", CommandFlags.Modal)]
        public void CreatePlantArea() => AddArea(Drawing.PlantArea);

        [CommandMethod("LANDCAD_PAVECLI", CommandFlags.Modal)]
        public void CreatePaving() => AddArea(Drawing.PavingArea);

        private static void AddArea(string role) => Run((doc, db, ed) =>
        {
            var outerId = Pick(ed, "选择外边界（闭合二维多段线）：", false, typeof(Polyline));
            var innerIds = Keyword(ed, "是否扣除内岛 [Yes/No]", "No", "Yes", "No") == "Yes"
                ? Select(ed, "选择内岛闭合多段线：", "LWPOLYLINE")
                : Array.Empty<ObjectId>();
            if (innerIds.Contains(outerId)) throw new InvalidOperationException("外边界不可同时作为内岛。");
            var item = AskItem(ed, role);
            ReadPattern(ed, item);
            using (var tx = db.TransactionManager.StartTransaction())
            {
                var settings = role==Drawing.PavingArea ? PavingSettings(db,tx) : Settings(db,tx);
                var model = Drawing.CurrentSpace(db, tx);
                var outer = (Polyline)tx.GetObject(outerId, OpenMode.ForRead);
                var holes = innerIds.Distinct().Select(id => (Polyline)tx.GetObject(id, OpenMode.ForRead)).ToArray();
                if (outer.OwnerId != model.ObjectId || holes.Any(p => p.OwnerId != model.ObjectId))
                    throw new InvalidOperationException("请选择当前空间内的边界。");
                if (Drawing.ReadItem(outer, tx, settings)?.Role == role)
                    throw new InvalidOperationException("此边界已登记。");
                ValidateItem(db, tx, settings, item);
                using (var net = RegionGeometry.Net(outer, holes))
                {
                    var area = role==Drawing.PavingArea ? PavingAreaMeters(db,net.Area,settings) : RegionGeometry.SquareMeters(net.Area, settings);
                    ed.WriteMessage("\n预计净面积 {0:F2} m²{1}。", area,
                        item.Density > 0 ? "，" + RegionGeometry.Plants(area, item.Density) + " 株" : "");
                    if (Keyword(ed, "生成正式边界和填充 [Yes/No]", "Yes", "Yes", "No") != "Yes") return;
                }
                Drawing.SaveSettings(db, tx, settings);
                var boundary = WriteArea(db, tx, model, item, settings, outer, holes);
                tx.Commit();
                ed.WriteMessage("\n已生成正式边界（句柄 {0}）及填充。", boundary.Handle);
            }
        },modelOnly:role!=Drawing.PavingArea);

        private static Polyline WriteArea(Database db, Transaction tx, BlockTableRecord model, DrawingItem item,
            ProjectSettings settings, Polyline outer, Polyline[] holes, ObjectId? targetLayer = null)
        {
            var boundaryLayer = BoundaryLayer(db, tx, item);
            var boundary = (Polyline)Drawing.Append(model, tx, (Polyline)outer.Clone(), boundaryLayer);
            var inner = holes.Select(hole => (Polyline)Drawing.Append(model, tx, (Polyline)hole.Clone(), boundaryLayer)).ToArray();
            boundary.Closed = true;
            var hatch = (Hatch)Drawing.Append(model, tx, new Hatch { Normal = boundary.Normal, Elevation = boundary.Elevation },
                targetLayer ?? HatchLayer(db, tx, item));
            hatch.Associative = true;
            hatch.HatchStyle = HatchStyle.Normal;
            hatch.AppendLoop(HatchLoopTypes.Outermost, new ObjectIdCollection(new[] { boundary.ObjectId }));
            foreach (var hole in inner)
                hatch.AppendLoop(HatchLoopTypes.Default, new ObjectIdCollection(new[] { hole.ObjectId }));
            ApplyPattern(hatch, item);
            var order = (DrawOrderTable)tx.GetObject(model.DrawOrderTableId, OpenMode.ForWrite);
            order.MoveToBottom(new ObjectIdCollection(new[] { hatch.ObjectId }));
            item.Sources = inner.Select(p => p.Handle.ToString()).ToArray();
            item.Hatch = hatch.Handle.ToString();
            Drawing.SaveItem(boundary, item, tx, settings);
            return boundary;
        }

        private static void ReadPattern(Editor ed, DrawingItem item, DrawingItem previous = null, BlockReference module = null)
        {
            var defaultPattern = previous?.Pattern ?? "SOLID";
            var pattern = AskText(ed, "AutoCAD 填充图案（回车使用 " + defaultPattern + "）", true);
            item.Pattern = pattern.Length == 0 ? defaultPattern : pattern.ToUpperInvariant();
            if (previous?.PavingLines != null && (pattern.Length == 0 || string.Equals(pattern, previous.Pattern, StringComparison.OrdinalIgnoreCase)))
            {
                item.Pattern = previous.Pattern;
                item.PavingLines = previous.PavingLines;
            }
            if (item.Pattern != "SOLID" || item.PavingLines != null)
            {
                item.PatternScale = AskNumber(ed, "图案比例", previous?.PatternScale > 0 ? previous.PatternScale : 1);
                var angle = AskNumber(ed, "图案角度（度）", (previous?.PatternAngle ?? 0) * 180 / Math.PI, true, true);
                item.PatternAngle = (angle % 360 + 360) % 360 * Math.PI / 180;
                if (Keyword(ed, "是否指定起铺基点 [Yes/No]", "No", "Yes", "No") == "Yes")
                {
                    var origin = Point(ed, "指定起铺基点：");
                    if (module != null) origin = origin.TransformBy(module.BlockTransform.Inverse());
                    item.OriginX = origin.X;
                    item.OriginY = origin.Y;
                }
                else
                {
                    item.OriginX = previous?.OriginX;
                    item.OriginY = previous?.OriginY;
                }
            }
        }

        private static void ApplyPattern(Hatch hatch, DrawingItem item)
        {
            if (item.PavingLines != null)
            {
                PavingPattern.Apply(hatch, item);
                return;
            }
            hatch.SetHatchPattern(HatchPatternType.PreDefined, item.Pattern);
            if (item.Pattern != "SOLID")
            {
                hatch.PatternScale = item.PatternScale;
                hatch.PatternAngle = item.PatternAngle;
                if (item.OriginX.HasValue && item.OriginY.HasValue)
                    hatch.Origin = new Point2d(item.OriginX.Value, item.OriginY.Value);
                hatch.SetHatchPattern(HatchPatternType.PreDefined, item.Pattern);
            }
            hatch.EvaluateHatch(true);
        }

        private static ObjectId BoundaryLayer(Database db, Transaction tx, DrawingItem item) =>
            item.Role == Drawing.PavingArea ? Drawing.Layer(db, tx, "铺装-边界", 0xFFFFFF) :
                Drawing.Layer(db, tx, item.Category == "Lawn" ? "绿化-草坪线" : "绿化-地被线", 0x7FCC66);

        private static ObjectId HatchLayer(Database db, Transaction tx, DrawingItem item) =>
            item.Role == Drawing.PavingArea ? Drawing.Layer(db, tx, "铺装-填充", 0x848484) :
                Drawing.Layer(db, tx, "绿化-地被线填充", 0x848484);

        private static Region ReadNet(Database db, Transaction tx, ObjectId model, Polyline poly, DrawingItem item) =>
            RegionGeometry.Net(poly, (item.Sources ?? Array.Empty<string>())
                .Select(handle => Drawing.Find(db, tx, handle, model) as Polyline));

        [CommandMethod("LANDCAD_EDITAREA", CommandFlags.Modal)]
        public void EditArea() => Run((doc, db, ed) =>
        {
            var id = Pick(ed, "选择正式种植区域边界：", false, typeof(Polyline));
            using (var tx = db.TransactionManager.StartTransaction())
            {
                var settings = Settings(db, tx);
                var model = Drawing.Model(db, tx);
                var boundary = (Polyline)tx.GetObject(id, OpenMode.ForRead);
                var previous = Drawing.ReadItem(boundary, tx, settings);
                if (boundary.OwnerId != model.ObjectId || previous?.Role != Drawing.PlantArea)
                    throw new InvalidOperationException("请选择本图已登记的正式种植区域。");
                var hatch = Drawing.Find(db, tx, previous.Hatch, model.ObjectId) as Hatch;
                if (hatch == null || Drawing.IsLocked(hatch, tx) || Drawing.IsLocked(boundary, tx))
                    throw new InvalidOperationException("请检查填充是否存在，以及区域图层是否锁定。");
                var item = AskItem(ed, previous.Role);
                ReadPattern(ed, item, previous);
                ValidateItem(db, tx, settings, item, new HashSet<ObjectId> { id });
                using (var shape = ReadNet(db, tx, model.ObjectId, boundary, previous))
                    ed.WriteMessage("\n当前净面积 {0:F2} m²。", RegionGeometry.SquareMeters(shape.Area, settings));
                if (Keyword(ed, "应用修改 [Yes/No]", "Yes", "Yes", "No") != "Yes") return;
                hatch.UpgradeOpen();
                ApplyPattern(hatch, item);
                boundary.UpgradeOpen();
                boundary.LayerId = BoundaryLayer(db, tx, item);
                item.Sources = previous.Sources;
                item.Hatch = previous.Hatch;
                Drawing.SaveItem(boundary, item, tx, settings);
                tx.Commit();
                ed.WriteMessage("\n区域已更新，请核对对应标注和清单。");
            }
        });

        internal static bool IsTemporaryBed(Polyline poly, Transaction tx, ProjectSettings settings)
        {
            // 0.5.22 produced untagged straight-segment rings on the extraction layer.
            if (poly.ExtensionDictionary.IsNull)
                return poly.Layer == "-0LS " + ExtractLayer && poly.ColorIndex == 10 &&
                    poly.Closed && poly.NumberOfVertices >= 3 && poly.IsOnlyLines;
            return Drawing.ReadItem(poly, tx, settings)?.Role == Drawing.Temporary;
        }

        [CommandMethod("LANDCAD_CLEAN", CommandFlags.Modal)]
        public void ClearTemporary() => Run((doc, db, ed) =>
        {
            ObjectId[] beds;
            using (var tx = db.TransactionManager.StartOpenCloseTransaction())
            {
                var settings = Drawing.ReadSettings(db, tx);
                beds = Drawing.Model(db, tx).Cast<ObjectId>()
                    .Where(id => !id.IsErased && id.ObjectClass.DxfName == "LWPOLYLINE" &&
                        IsTemporaryBed((Polyline)tx.GetObject(id, OpenMode.ForRead), tx, settings))
                    .ToArray();
            }
            // A single-pick prompt retries on an empty selection, even after a keyword.
            if (beds.Length == 0)
            {
                ed.WriteMessage("\n当前图面没有临时灌木边界。");
                return;
            }

            const string keys = "[全部删除(A)]";
            var filter = new SelectionFilter(new[] { new TypedValue((int)DxfCode.Start, "LWPOLYLINE") });
            var options = new PromptSelectionOptions
            {
                RejectObjectsFromNonCurrentSpace = true,
                SingleOnly = true,
                MessageForAdding = "\n点选或框选临时灌木边界，或 " + keys
            };
            // Reserve A only on the first pick. SingleOnly accepts the whole keyword selection immediately.
            options.RemoveKeywordsFromFullList(SubtractedKeywords.AddRemove);
            options.SetKeywords(keys, "A");
            bool all = false;
            options.KeywordInput += (sender, args) =>
            {
                if (!string.Equals(args.Input, "A", StringComparison.OrdinalIgnoreCase)) return;
                all = true;
                args.AddObjects(beds);
            };
            var selection = ed.GetSelection(options, filter);
            if (selection.Status != PromptStatus.OK) return;
            var ids = beds;
            if (!all)
            {
                var first = selection.Value.GetObjectIds();
                var more = new PromptSelectionOptions
                {
                    RejectObjectsFromNonCurrentSpace = true,
                    MessageForAdding = "\n继续点选或框选，空格确认，Esc 取消"
                };
                using (var tx = db.TransactionManager.StartOpenCloseTransaction())
                {
                    var picked = first.Select(id => (Entity)tx.GetObject(id, OpenMode.ForRead)).ToArray();
                    try
                    {
                        foreach (var entity in picked) entity.Highlight();
                        var extra = ed.GetSelection(more, filter);
                        if (extra.Status == PromptStatus.Cancel) return;
                        ids = extra.Status == PromptStatus.OK ? first.Union(extra.Value.GetObjectIds()).ToArray() : first;
                    }
                    finally
                    {
                        foreach (var entity in picked) entity.Unhighlight();
                    }
                }
            }
            using (var tx = db.TransactionManager.StartTransaction())
            {
                var settings = Drawing.ReadSettings(db, tx);
                var model = Drawing.Model(db, tx);
                var count = 0;
                var locked = 0;
                foreach (var id in ids)
                {
                    if (id.IsErased || id.ObjectClass.DxfName != "LWPOLYLINE") continue;
                    var poly = (Polyline)tx.GetObject(id, OpenMode.ForRead);
                    if (poly.OwnerId != model.ObjectId) continue;
                    if (!IsTemporaryBed(poly, tx, settings)) continue;
                    if (Drawing.IsLocked(poly, tx)) { locked++; continue; }
                    poly.UpgradeOpen();
                    poly.Erase();
                    count++;
                }
                tx.Commit();
                ed.WriteMessage("\n已清除 {0} 条临时灌木边界。", count);
                if (locked > 0) ed.WriteMessage(" 跳过锁定图层中的 {0} 条。", locked);
            }
        });
    }
}
