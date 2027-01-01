using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.Colors;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;

namespace CadPlugins.LandscapeCad
{
    public sealed partial class Commands
    {
        [CommandMethod("LANDCAD_LABEL", CommandFlags.Modal)]
        public void Label() => Run((doc, db, ed) =>
        {
            var ids = Select(ed, "选择一株、同编号的一组苗木或正式种植区域外边界：", "INSERT,LWPOLYLINE");
            using (var tx = db.TransactionManager.StartTransaction())
            {
                var settings = Settings(db, tx);
                var precision = UserPreferences.Read().Precision;
                var model = Drawing.Model(db, tx);
                using (var survey = Survey.Read(db, tx, model, settings))
                {
                    if (ids.Any(id => survey.LabelSource(id.Handle.ToString())?.Item.Role == Drawing.PavingArea))
                        throw new InvalidOperationException("铺装请使用物料标注。");
                    var item = ReadLabelSources(ed, survey, ids);
                    if (!ReadLabel(survey, item, settings, precision, out var anchor, out var text, out var issue))
                        throw new InvalidOperationException(issue);
                    var sourceItem = survey.LabelSource(item.Sources[0]).Item;
                    StoreGroundLabel(settings, item, sourceItem, survey.LabelSource(item.Sources[0]).Area);
                    var position = Point(ed, "指定标注的文字位置：");
                    position = new Point3d(position.X, position.Y, anchor.Z);
                    if (position.DistanceTo(anchor) <= 1e-9)
                        throw new InvalidOperationException("文字位置须与引线锚点分开。");
                    CreateLabel(db, tx, model, settings, sourceItem, item, anchor, position, text);
                    tx.Commit();
                }
            }
        });

        private static MLeader CreateLabel(Database db, Transaction tx, BlockTableRecord model, ProjectSettings settings,
            DrawingItem source, DrawingItem item, Point3d anchor, Point3d position, string text, Point3d? elbow = null)
        {
            var leader = new MLeader();
            leader.SetDatabaseDefaults(db);
            Drawing.Append(model, tx, leader, Drawing.LabelLayer(db, tx, source));
            leader.ContentType = ContentType.MTextContent;
            var line = leader.AddLeaderLine(anchor);
            if (elbow.HasValue) leader.AddLastVertex(line, elbow.Value);
            leader.AddLastVertex(line, position);
            using (var mtext = new MText())
            {
                mtext.SetDatabaseDefaults(db);
                mtext.Location = position;
                mtext.TextHeight = settings.ModelTextHeight;
                mtext.Contents = text;
                if (elbow.HasValue)
                    mtext.Attachment = position.X < elbow.Value.X ? AttachmentPoint.MiddleRight : AttachmentPoint.MiddleLeft;
                StyleLabel(db, tx, settings, leader, mtext, item.LabelPlacement, source.Role);
                leader.MText = mtext;
            }
            leader.TextHeight = settings.ModelTextHeight;
            leader.ArrowSize = LabelArrows.Size(settings);
            leader.ArrowSymbolId = LabelArrows.Resolve(db, tx, settings.ArrowStyle);
            leader.DoglegLength = settings.ModelTextHeight * 1.5;
            if (elbow.HasValue)
            {
                if (item.LabelPlacement == LabelPlacement.ViewAligned) ViewLabelGeometry.Configure(leader, SplitMaterial(item));
                PlaceLabelText(leader, line, position, item.LabelPlacement);
            }
            item.Category = source.Role;
            Drawing.SaveItem(leader, item, tx, settings);
            return leader;
        }

        private static void PlaceLabelText(MLeader leader, int line, Point3d position, LabelPlacement placement)
        {
            if (placement == LabelPlacement.ViewAligned)
            {
                ViewLabelGeometry.SetEnd(leader, line, position);
                return;
            }
            if (leader.TextLocation.DistanceTo(position) > 1e-9) leader.TextLocation = position;
            // AutoCAD connects to the edge of the text. Align the connection with the picked bend.
            if (placement == LabelPlacement.HorizontalTail)
                leader.TextLocation += position - leader.GetLastVertex(line);
        }

        private static Point3d LabelTextPosition(MLeader leader, int line, LabelPlacement placement)
        {
            if (placement == LabelPlacement.ViewAligned) return ViewLabelGeometry.End(leader, line);
            return placement == LabelPlacement.HorizontalTail ? leader.GetLastVertex(line) : leader.TextLocation;
        }

        internal static void RebindLabel() => Run((doc, db, ed) =>
        {
            var id = Pick(ed, "选择要重绑的景观标注：", false, typeof(MLeader));
            using (var tx = db.TransactionManager.StartTransaction())
            {
                var settings = Settings(db, tx);
                var precision = UserPreferences.Read().Precision;
                var model = Drawing.Model(db, tx);
                var leader = (MLeader)tx.GetObject(id, OpenMode.ForRead);
                var previous = Drawing.ReadItem(leader, tx, settings);
                if (leader.OwnerId != model.ObjectId || previous?.Role != Drawing.Label)
                    throw new InvalidOperationException("请选择本图模型空间中的已登记景观标注。");
                if (Drawing.IsLocked(leader, tx))
                    throw new InvalidOperationException("请先解锁标注所在图层。");
                var lines = LabelLines(leader);
                if (lines.Length != 1 || leader.ContentType != ContentType.MTextContent)
                    throw new InvalidOperationException("重绑需要只有一条引线且带文字的景观标注。");

                var path = previous.CenterChain ? PolylineLabelLink.Partner(leader, tx) as Polyline : null;
                if (previous.CenterChain && (path == null || Drawing.IsLocked(path, tx)))
                    throw new InvalidOperationException("关联多段线缺失或所在图层已锁定。");
                ObjectId[] ids;
                if (previous.CenterChain)
                {
                    using (var preview = new LabelPathPreview(settings.LabelPathColor))
                        ids = PickLabelPlants(ed, tx, model, settings, preview, includeYida: true).Select(plant => plant.Block.ObjectId).ToArray();
                }
                else ids = SelectLabelSources(ed);
                using (var survey = Survey.Read(db, tx, model, settings))
                using (var mtext = leader.MText)
                {
                    if (mtext == null) throw new InvalidOperationException("标注文字缺失。");
                    var item = previous.CenterChain
                        ? new DrawingItem { Role = Drawing.Label, CenterChain = true, ArcSide = previous.ArcSide,
                            Sources = ids.Select(sourceId => sourceId.Handle.ToString()).ToArray() }
                        : ReadLabelSources(ed, survey, ids);
                    item.LabelPlacement = previous.LabelPlacement;
                    if (!ReadLabel(survey, item, settings, precision, out var anchor, out var text, out var issue))
                        throw new InvalidOperationException(issue);
                    using (var plane = leader.GetPlane())
                    {
                        if (Math.Abs(plane.Normal.DotProduct(anchor - leader.GetFirstVertex(lines[0]))) > 1e-7)
                            throw new InvalidOperationException("新锚点须与现有标注共面。");
                    }
                    var source = survey.LabelSource(item.Sources[0]).Item;
                    ed.WriteMessage("\n重绑至 {0} {1}，选中 {2} 个对象。", source.Code, source.Name, item.Sources.Length);
                    if (Keyword(ed, "确认重绑 [Yes/No]", "Yes", "Yes", "No") != "Yes") return;

                    var textLocation = LabelTextPosition(leader, lines[0], item.LabelPlacement);
                    leader.UpgradeOpen();
                    leader.LayerId = Drawing.LabelLayer(db, tx, source);
                    leader.SetFirstVertex(lines[0], anchor);
                    mtext.Contents = text;
                    StyleLabel(db, tx, settings, leader, mtext, item.LabelPlacement, source.Role);
                    leader.MText = mtext;
                    leader.ArrowSymbolId = LabelArrows.Resolve(db, tx, settings.ArrowStyle);
                    leader.ArrowSize = LabelArrows.Size(settings);
                    if (item.LabelPlacement == LabelPlacement.ViewAligned) ViewLabelGeometry.Configure(leader, false);
                    PlaceLabelText(leader, lines[0], textLocation, item.LabelPlacement);
                    if (path != null)
                    {
                        WriteLabelPath(path, LabelChainCenters(survey, item), item.ArcSide);
                        path.LayerId = leader.LayerId;
                    }
                    item.Category = source.Role;
                    StoreGroundLabel(settings, item, source, survey.LabelSource(item.Sources[0]).Area);
                    Drawing.SaveItem(leader, item, tx, settings);
                    tx.Commit();
                    ed.WriteMessage("\n已重绑标注，句柄 {0}。", leader.Handle);
                }
            }
        });

        private static int[] LabelLines(MLeader leader) => leader.GetLeaderIndexes().Cast<int>()
            .SelectMany(index => leader.GetLeaderLineIndexes(index).Cast<int>()).ToArray();

        private static ObjectId[] SelectLabelSources(Editor ed) =>
            Select(ed, "选择一株、同编号的一组苗木，或铺装模块、正式区域外边界：", "INSERT,LWPOLYLINE");

        private static DrawingItem ReadLabelSources(Editor ed, Survey survey, ObjectId[] ids)
        {
            var selected = ids.Select(id => id.Handle.ToString()).Distinct().ToList();
            var records = selected.Select(survey.LabelSource).ToList();
            if (records.Count == 0 || records.Any(row => row == null || row.Issue != null))
                throw new InvalidOperationException("请先登记有效对象，检查所选区域边界及重叠情况。");
            var first = records[0];
            var item = new DrawingItem { Role = Drawing.Label };
            if (selected.Count > 1)
            {
                if (records.Any(row => row.Item.Role != Drawing.Point || row.Item.Code != first.Item.Code))
                    throw new InvalidOperationException("群植标注须选择同一编号的点状苗木。");
                var anchorId = Pick(ed, "在已选组内点选代表株：", false, typeof(BlockReference));
                var handle = anchorId.Handle.ToString();
                if (!selected.Remove(handle)) throw new InvalidOperationException("代表株须在原选择组内。");
                selected.Insert(0, handle);
                var anchorBlock = (BlockReference)survey.LabelSource(handle).Entity;
                var local = Point(ed, "捕捉代表株的冠线锚点：").TransformBy(anchorBlock.BlockTransform.Inverse());
                item.OriginX = local.X;
                item.OriginY = local.Y;
                item.AnchorZ = local.Z;
            }
            else if (first.Item.Role != Drawing.Point)
            {
                var point = Point(ed, "指定靠近正式外边界的引线锚点：");
                item.OriginX = point.X;
                item.OriginY = point.Y;
            }
            item.Sources = selected.ToArray();
            return item;
        }

        private static bool ReadLabel(Survey survey, DrawingItem label, ProjectSettings settings, int precision,
            out Point3d anchor, out string text, out string issue)
        {
            anchor = Point3d.Origin;
            text = null;
            issue = null;
            var source = label.Sources ?? Array.Empty<string>();
            var first = source.Length == 0 ? null : survey.LabelSource(label.CenterChain ? source[source.Length - 1] : source[0]);
            if (first == null || first.Issue != null)
            {
                issue = "引线锚点缺失或区域无效";
                return false;
            }
            var item = first.Item;
            if (item.Role == Drawing.Point)
            {
                var block = (BlockReference)first.Entity;
                var members = source.Select(survey.LabelSource).Where(member => member != null).ToList();
                if (label.CenterChain && (members.Count < 2 || members.Count != source.Length))
                {
                    issue = "连线标注的苗木来源缺失";
                    return false;
                }
                if (members.Any(member => member.Item.Role != Drawing.Point ||
                    !string.Equals(member.Item.Code, item.Code, StringComparison.OrdinalIgnoreCase) || member.Issue != null))
                {
                    issue = "群植成员编号不一致";
                    return false;
                }
                anchor = label.CenterChain || label.LabelPlacement == LabelPlacement.ViewAligned && source.Length == 1 ? PlantCenter(block) :
                    label.OriginX.HasValue && label.OriginY.HasValue
                    ? new Point3d(label.OriginX.Value, label.OriginY.Value, label.AnchorZ).TransformBy(block.BlockTransform)
                    : block.Position;
                if (label.CenterChain && members.Any(member => Math.Abs(((BlockReference)member.Entity).Position.Z - block.Position.Z) > LabelPlaneTolerance(settings)))
                {
                    issue = "折线标注的苗木中心不共面";
                    return false;
                }
                text = PointLabelText(item, members.Count, settings.ShowTreeLabelUnits);
            }
            else
            {
                var name = LabelName(item);
                if (first.Entity is BlockReference module && item.PavingLoops != null)
                    anchor = PavingModule.Anchor(module,item,label);
                else
                {
                    var boundary = (Polyline)first.Entity;
                    var vertex = boundary.StartPoint;
                    anchor = boundary.GetClosestPointTo(new Point3d(label.OriginX ?? vertex.X, label.OriginY ?? vertex.Y, vertex.Z), false);
                }
                if (item.Role == Drawing.PavingArea)
                {
                    text = EscapeText(item.Code) + "  " + name + "  " + first.Area.ToString("F2") + " m²";
                    if (!string.IsNullOrWhiteSpace(item.Specification)) text += "\\P" + EscapeText(item.Specification);
                }
                else text = name + " " + first.Area.ToString("F" + precision) + (settings.ShowGroundCoverLabelUnits ? " m²" : "");
            }
            return true;
        }

        private static Point3d[] LabelChainCenters(Survey survey, DrawingItem item) =>
            item.Sources.Select(handle => PlantCenter((BlockReference)survey.LabelSource(handle).Entity)).ToArray();

        private static string LabelName(DrawingItem item) => LeaderSymbols.Contents((item.Name ?? "").Replace('\r', ' ').Replace('\n', ' '));

        private static string PointLabelText(DrawingItem item, int count, bool showUnits) =>
            LabelName(item) + " " + count + (showUnits ? " " + EscapeText(item.Unit ?? "株") : "");

        private static ObjectId ResolveTextStyle(Database db, Transaction tx, ProjectSettings settings, string name)
        {
            var table = (TextStyleTable)tx.GetObject(db.TextStyleTableId, OpenMode.ForRead);
            if (!string.IsNullOrEmpty(name) && table.Has(name))
            {
                var style = (TextStyleTableRecord)tx.GetObject(table[name], OpenMode.ForRead);
                if (!style.IsDependent && !style.IsShapeFile) return style.ObjectId;
            }
            if (settings.TangentScale.HasValue && table.Has(TangentLeaderText.Dimension)) return table[TangentLeaderText.Dimension];
            return db.Textstyle;
        }

        private static ObjectId OutputTextStyle(Database db, Transaction tx, ProjectSettings settings) =>
            ResolveTextStyle(db, tx, settings, settings.TextStyleName);

        private static ObjectId TableTextStyle(Database db, Transaction tx, ProjectSettings settings) =>
            ResolveTextStyle(db, tx, settings, settings.TableTextStyleName ?? settings.TextStyleName);

        private static void StyleLabel(Database db, Transaction tx, ProjectSettings settings, MLeader leader, MText text,
            LabelPlacement placement, string role)
        {
            if (role != Drawing.PavingArea || placement == LabelPlacement.ViewAligned)
                StylePlantLabel(db, tx, settings, leader, text, placement, role == Drawing.PavingArea);
            else
                leader.TextStyleId = text.TextStyleId = OutputTextStyle(db, tx, settings);
        }

        private static void SetLeaderColor(MLeader leader, bool material) =>
            leader.LeaderLineColor = Color.FromColorIndex(ColorMethod.ByAci, material ? (short)3 : (short)1);

        private static void StylePlantLabel(Database db, Transaction tx, ProjectSettings settings, MLeader leader, MText text,
            LabelPlacement placement, bool material)
        {
            var style = OutputTextStyle(db, tx, settings);
            var ink = Color.FromColorIndex(settings.TextColorByLayer ? ColorMethod.ByLayer : ColorMethod.ByAci,
                settings.TextColorByLayer ? (short)256 : (short)7);
            SetLeaderColor(leader,material);
            leader.TextColor = ink;
            leader.TextStyleId = style;
            leader.EnableLanding = placement == LabelPlacement.ViewAligned || settings.AlignLabels && placement == LabelPlacement.Standard;
            leader.EnableDogleg = settings.AlignLabels && placement == LabelPlacement.Standard;
            leader.TextAngleType = settings.LockLabelAngle || placement != LabelPlacement.Standard
                ? TextAngleType.HorizontalAngle : TextAngleType.AlwaysRightReadingAngle;
            text.TextStyleId = style;
            text.Color = ink;
            text.Width = 0;
            text.BackgroundFill = settings.TextMask;
            text.UseBackgroundColor = settings.TextMask;
        }

        [CommandMethod("LANDCAD_TABLE", CommandFlags.Modal)]
        public void MakeTable() => MakeTable(null);

        private static void MakeTable(string initialCategory) => Run((doc, db, ed) =>
        {
            var category = initialCategory ?? Keyword(ed, "清单类型 [Point/Area/Combined/Paving]", "Combined", "Point", "Area", "Combined", "Paving");
            var scope = Keyword(ed, "统计范围 [All/Selection]", "All", "All", "Selection");
            var selection = scope == "Selection" ? Select(ed, "选择已登记的苗木块或区域外边界：", "INSERT,LWPOLYLINE") : null;
            var position = Point(ed, "指定表格插入点：");
            using (var tx = db.TransactionManager.StartTransaction())
            {
                var settings = Settings(db, tx);
                var precision = UserPreferences.Read().Precision;
                var model = Drawing.Model(db, tx);
                var item = new DrawingItem
                {
                    Role = Drawing.Table, Category = category,
                    Sources = selection?.Select(id => tx.GetObject(id, OpenMode.ForRead).Handle.ToString()).Distinct().ToArray()
                };
                using (var survey = Survey.Read(db, tx, model, settings))
                {
                    var records = TableRecords(survey, item);
                    if (records.Count == 0) throw new InvalidOperationException("清单范围内没有已登记对象。");
                    var layer = Drawing.Layer(db, tx, category == "Paving" ? "铺装-材料表" : "绿化-苗木表", 0xFFFFFF);
                    var table = new Table { TableStyle = db.Tablestyle, Position = position };
                    Drawing.Append(model, tx, table, layer);
                    WriteTable(table, item, records, settings, TableTextStyle(db, tx, settings), precision);
                    Drawing.SaveItem(table, item, tx, settings);
                    tx.Commit();
                }
            }
        });

        private static List<MeasuredItem> TableRecords(Survey survey, DrawingItem table)
        {
            var sources = table.Sources == null ? null : new HashSet<string>(table.Sources, StringComparer.OrdinalIgnoreCase);
            return survey.Items.Where(pair => (sources == null || sources.Contains(pair.Key)) &&
                (table.Category == "Point" ? pair.Value.Item.Role == Drawing.Point :
                 table.Category == "Area" ? pair.Value.Item.Role == Drawing.PlantArea :
                 table.Category == "Paving" ? pair.Value.Item.Role == Drawing.PavingArea :
                 pair.Value.Item.Role != Drawing.PavingArea)).Select(pair => pair.Value).ToList();
        }

        private static void WriteTable(Table table, DrawingItem spec, List<MeasuredItem> records, ProjectSettings settings,
            ObjectId textStyle, int precision)
        {
            var rank = settings.OrderedLegends().Select((r,i) => new { r.Code,i }).ToDictionary(x => x.Code,x => x.i,StringComparer.OrdinalIgnoreCase);
            var lines = records.Where(record => record.Issue == null)
                .GroupBy(record => new { record.Item.Code, record.Item.Name, record.Item.Specification, record.Unit, record.Item.Role })
                .OrderBy(group => group.Key.Role).ThenBy(group => group.Key.Role == Drawing.Point && rank.TryGetValue(group.Key.Code,out var i) ? i : int.MaxValue).ThenBy(group => group.Key.Code).Select(group => new[]
                {
                    group.Key.Code, group.Key.Name, group.Key.Specification ?? "",
                    group.Key.Role == Drawing.Point ? "点状" : group.Key.Role == Drawing.PlantArea ? "面状" : "铺装",
                    group.Key.Unit,
                    group.Sum(row => row.Quantity).ToString(group.First().Item.Role == Drawing.Point || group.First().Item.Density > 0 ? "F0" : "F" + precision)
                }).ToList();
            var skipped = records.Count - records.Count(row => row.Issue == null);
            var title = spec.Category == "Point" ? "点状苗木表" :
                spec.Category == "Area" ? "面状种植表" : spec.Category == "Paving" ? "铺装材料表" : "苗木表";
            if (skipped > 0) title += "（" + skipped + " 项待处理）";
            if (lines.Count == 0) lines.Add(new[] { "—", "无有效记录", "", "", "", "" });
            var thickness = settings.ModelTableHeight;
            table.SetSize(lines.Count + 2, 6);
            table.SetRowHeight(thickness * 2.7);
            for (var col = 0; col < 6; col++) table.Columns[col].Width = thickness * (col == 1 || col == 2 ? 14 : 8);
            table.Cells[0, 0].TextString = title;
            table.Cells[0, 0].TextHeight = thickness * 1.2;
            table.Cells[0, 0].TextStyleId = textStyle;
            var headers = new[] { "编号", "名称", "规格", "布置", "单位", "数量" };
            for (var col = 0; col < 6; col++)
            {
                table.Cells[1, col].TextString = headers[col];
                table.Cells[1, col].TextHeight = thickness;
                table.Cells[1, col].TextStyleId = textStyle;
            }
            for (var row = 0; row < lines.Count; row++)
            for (var col = 0; col < 6; col++)
            {
                table.Cells[row + 2, col].TextString = EscapeText(lines[row][col]);
                table.Cells[row + 2, col].TextHeight = thickness;
                table.Cells[row + 2, col].TextStyleId = textStyle;
            }
            if (spec.Category == "Point")
            {
                table.Cells[0, 0].Alignment = CellAlignment.MiddleCenter;
                for (var row = 1; row < table.Rows.Count; row++)
                    for (var col = 0; col < table.Columns.Count; col++)
                        table.Cells[row, col].Alignment = CellAlignment.MiddleCenter;
            }
            table.GenerateLayout();
        }

        internal static void Refresh() => Inspect(true);

        [CommandMethod("LANDCAD_CHECKAREALABEL", CommandFlags.Modal)]
        public void CheckAreaLabels() => Inspect(false, Drawing.PlantArea);

        [CommandMethod("LANDCAD_REFRESHPOINTTABLE", CommandFlags.Modal)]
        public void RefreshPointTables() => Run((doc, db, ed) =>
        {
            var sources = SelectScheduleSources(ed, out var scope, updating: true);
            var pick = new PromptEntityOptions("\n请选择需要更新的乔灌数量统计表 <空格默认全部选择>：") { AllowNone = true };
            pick.SetRejectMessage("\n请选择统计表。");
            pick.AddAllowedClass(typeof(Table), true);
            var target = ed.GetEntity(pick);
            if (target.Status != PromptStatus.OK && target.Status != PromptStatus.None) throw new OperationCanceledException();
            var refreshed = 0;
            var locked = 0;
            using (var tx = db.TransactionManager.StartTransaction())
            {
                var model = Drawing.Model(db, tx);
                var settings = Settings(db, tx);
                var style = TableTextStyle(db, tx, settings);
                var ids = target.Status == PromptStatus.OK ? new[] { target.ObjectId } :
                    model.Cast<ObjectId>().Where(id => id.ObjectClass.DxfName == "ACAD_TABLE").ToArray();
                if (sources.Length > 0)
                {
                    var catalog = new PlantLabelCatalog(tx, settings, includeYida: true);
                    bool ValidSource(Entity entity)
                    {
                        if (entity.OwnerId != model.ObjectId) return false;
                        if (scope == "D") return entity is MLeader && Drawing.ReadItem(entity, tx, settings)?.Role == Drawing.Label;
                        if (scope == "T" || scope == "V") return entity is Circle || entity is Polyline poly && poly.Closed;
                        return entity is BlockReference plant && catalog.Read(plant) != null;
                    }
                    sources = sources.Where(id => ValidSource((Entity)tx.GetObject(id, OpenMode.ForRead))).ToArray();
                    if (sources.Length == 0) throw new InvalidOperationException("选区没有当前模式可用的乔灌图块、标注或闭合线。");
                }
                foreach (var id in ids)
                {
                    var table = (Table)tx.GetObject(id, OpenMode.ForRead);
                    var spec = Drawing.ReadItem(table, tx, settings);
                    if (!IsPointSchedule(spec)) continue;
                    if (Drawing.IsLocked(table, tx)) { locked++; continue; }
                    table.UpgradeOpen();
                    if (sources.Length > 0)
                    {
                        if (spec.PointSchedule == null) spec.PointSchedule = new PointScheduleData();
                        spec.Sources = sources.Select(source => source.Handle.ToString()).ToArray();
                        spec.PointSchedule.Scope = scope;
                    }
                    if (spec.PointSchedule == null)
                    {
                        using (var survey = Survey.Read(db, tx, model, settings))
                            WriteTable(table, spec, TableRecords(survey, spec), settings, style, UserPreferences.Read().Precision);
                    }
                    else RefreshSchedule(db, tx, model, settings, style, table, spec);
                    refreshed++;
                }
                tx.Commit();
            }
            ed.WriteMessage("\n已更新 {0} 张乔灌统计表，跳过 {1} 张锁层表格。", refreshed, locked);
        });

        private static void RefreshSchedule(Database db, Transaction tx, BlockTableRecord model, ProjectSettings settings,
            ObjectId style, Table table, DrawingItem spec)
        {
            var data = spec.PointSchedule;
            GroundColumns.Apply(data, settings);
            data.Refresh(data.GroundSchedule ? ReadGroundSchedule(db, tx, model, settings, spec) :
                ReadPointSchedule(db, tx, model, settings, spec, false));
            data.Sort(settings);
            WritePointSchedule(table, data, settings, style);
            Drawing.SaveItem(table, spec, tx, settings);
        }

        private static string LabelSourceRole(Survey survey, Entity leader, DrawingItem spec)
        {
            if (spec.Category != null) return spec.Category;
            var role = spec.Sources?.Select(handle => survey.LabelSource(handle)?.Item.Role).FirstOrDefault(found => found != null);
            if (role != null) return role;
            if (spec.CenterChain || spec.LabelPlacement != LabelPlacement.Standard) return Drawing.Point;
            switch (leader.Layer)
            {
                case "-0LS 绿化-地被线标注": return Drawing.PlantArea;
                case "-0LS 绿化-乔木标注":
                case "-0LS 绿化-灌木标注":
                case "-0LS 绿化-球标注": return Drawing.Point;
                default: return null;
            }
        }

        private static void Inspect(bool write, string sourceRole = null, string tableCategory = null) => Run((doc, db, ed) =>
        {
            using (var tx = db.TransactionManager.StartTransaction())
            {
                var settings = Settings(db, tx);
                var precision = UserPreferences.Read().Precision;
                var textStyle = write ? TableTextStyle(db, tx, settings) : ObjectId.Null;
                ObjectId? arrow = null;
                var model = Drawing.Model(db, tx);
                var issues = new List<string>();
                var refreshed = 0;
                var inScope = 0;
                using (var survey = Survey.Read(db, tx, model, settings))
                {
                    foreach (var pair in survey.Items)
                        if (pair.Value.Issue != null && (sourceRole == null || pair.Value.Item.Role == sourceRole))
                            issues.Add(pair.Value.Item.Code + " [" + pair.Key + "] " + pair.Value.Issue);
                    MaterialBook materials = null;
                    foreach (var output in survey.Outputs)
                    {
                        var spec = Drawing.ReadItem(output, tx, settings);
                        if (tableCategory != null && (spec.Role != Drawing.Table || spec.Category != tableCategory)) continue;
                        if (tableCategory == null && sourceRole != null && (spec.Role != Drawing.Label || LabelSourceRole(survey, output, spec) != sourceRole)) continue;
                        inScope++;
                        if (Drawing.IsLocked(output, tx))
                        {
                            issues.Add("[" + output.Handle + "] 成果图层已锁定");
                            continue;
                        }
                        if (output is MLeader leader && spec.Role == Drawing.Label)
                        {
                            if (spec.GroundLabelMode != null || spec.Material != null)
                            {
                                if (spec.Material != null)
                                {
                                    if (materials == null) materials = MaterialBook.Read(db, tx);
                                    spec.Material = materials.Rows.FirstOrDefault(r => r.Id == spec.Material.Id) ?? spec.Material;
                                    if(spec.MaterialNote!=null){
                                        if(write){
                                            ApplyMaterialNote(leader,tx,settings,spec,spec.MaterialNote);
                                            refreshed++;
                                        }
                                        continue;
                                    }
                                }
                                var contents = spec.Material == null ? GroundMarkText(leader, tx, settings, spec, precision)
                                    : MaterialContents(spec.Material, spec.MaterialLayout,
                                        TangentLeaderText.Formatter(tx, OutputTextStyle(db, tx, settings)));
                                var groundLines = LabelLines(leader);
                                if (contents == null || groundLines.Length != 1 ||
                                    spec.LabelPlacement == LabelPlacement.ViewAligned && !PointLabelGrips.TryLine(leader, out _))
                                {
                                    issues.Add((spec.Material == null ? "地被" : "物料") + "标注 [" + leader.Handle + "] 边界或文字缺失");
                                    continue;
                                }
                                if (!write) continue;
                                var groundLine = groundLines[0];
                                var end = LabelTextPosition(leader, groundLine, spec.LabelPlacement);
                                leader.UpgradeOpen();
                                using (var groundText = leader.MText)
                                {
                                    groundText.Contents = contents;
                                    groundText.TextHeight = settings.ModelTextHeight;
                                    StylePlantLabel(db, tx, settings, leader, groundText, spec.LabelPlacement, spec.Material != null);
                                    leader.MText = groundText;
                                }
                                leader.TextHeight = settings.ModelTextHeight;
                                leader.ArrowSize = LabelArrows.Size(settings);
                                leader.ArrowSymbolId = LabelArrows.Resolve(db, tx, settings.ArrowStyle);
                                if (spec.LabelPlacement == LabelPlacement.ViewAligned) ViewLabelGeometry.Configure(leader, SplitMaterial(spec));
                                PlaceLabelText(leader, groundLine, end, spec.LabelPlacement);
                                Drawing.SaveItem(leader, spec, tx, settings);
                                refreshed++;
                                continue;
                            }
                            if (!ReadLabel(survey, spec, settings, precision, out var anchor, out var text, out var issue))
                            {
                                issues.Add("标注 [" + output.Handle + "] " + issue);
                                continue;
                            }
                            var lines = LabelLines(leader);
                            var line = lines.Length == 1 ? lines[0] : 0;
                            if (!lines.Contains(line) || leader.ContentType != ContentType.MTextContent)
                            {
                                issues.Add("标注 [" + output.Handle + "] 引线或文字结构无效");
                                continue;
                            }
                            var path = spec.CenterChain ? PolylineLabelLink.Partner(leader, tx) as Polyline : null;
                            if (spec.CenterChain && (path == null || Drawing.IsLocked(path, tx)))
                            {
                                issues.Add("标注 [" + output.Handle + "] 关联多段线缺失或所在图层已锁定");
                                continue;
                            }
                            if (!write) continue;
                            var textLocation = LabelTextPosition(leader, line, spec.LabelPlacement);
                            leader.UpgradeOpen();
                            leader.SetFirstVertex(line, anchor);
                            leader.TextHeight = settings.ModelTextHeight;
                            leader.ArrowSize = LabelArrows.Size(settings);
                            if (!arrow.HasValue) arrow = LabelArrows.Resolve(db, tx, settings.ArrowStyle);
                            leader.ArrowSymbolId = arrow.Value;
                            leader.DoglegLength = settings.ModelTextHeight * 1.5;
                            using (var mtext = leader.MText)
                            {
                                mtext.TextHeight = settings.ModelTextHeight;
                                mtext.Contents = text;
                                StyleLabel(db, tx, settings, leader, mtext, spec.LabelPlacement, survey.LabelSource(spec.Sources[0]).Item.Role);
                                leader.MText = mtext;
                            }
                            PlaceLabelText(leader, line, textLocation, spec.LabelPlacement);
                            if (path != null) WriteLabelPath(path, LabelChainCenters(survey, spec), spec.ArcSide);
                            var labelSource = survey.LabelSource(spec.Sources[0]);
                            if (labelSource.Item.Role == Drawing.PlantArea)
                            {
                                StoreGroundLabel(settings, spec, labelSource.Item, labelSource.Area);
                                Drawing.SaveItem(leader, spec, tx, settings);
                            }
                            refreshed++;
                        }
                        else if (write && output is Table table && spec.Role == Drawing.Table)
                        {
                            // Material schedules are edited independently and rebuilt explicitly with M.
                            if (IsMaterialSchedule(spec)) continue;
                            table.UpgradeOpen();
                            if (spec.PointSchedule == null)
                                WriteTable(table, spec, TableRecords(survey, spec), settings, textStyle, precision);
                            else
                                RefreshSchedule(db, tx, model, settings, textStyle, table, spec);
                            refreshed++;
                        }
                    }
                    if (write) tx.Commit();
                    var result = write ? "，已刷新 " + refreshed + " 个成果" : "";
                    if (sourceRole == null)
                        ed.WriteMessage("\n登记 {0} 项，临时边界 {1} 条，待处理 {2} 项{3}。", survey.Items.Count,
                            survey.TemporaryCount, issues.Count, result);
                    else
                        ed.WriteMessage("\n{0}{1}共 {2} 项，待处理 {3} 项{4}。", sourceRole == Drawing.Point ? "乔灌" : "地被",
                            tableCategory == null ? "标注" : "表格", inScope, issues.Count, result);
                    foreach (var issue in issues.Take(40)) ed.WriteMessage("\n" + issue);
                }
            }
        });
    }
}
