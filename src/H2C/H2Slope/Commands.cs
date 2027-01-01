using System;
using System.Collections.Generic;
using System.Globalization;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using CadApp = Autodesk.AutoCAD.ApplicationServices.Core.Application;

[assembly: ExtensionApplication(typeof(H2Slope.Extension))]
[assembly: CommandClass(typeof(H2Slope.Commands))]
[assembly: System.Reflection.AssemblyVersion("0.7.9.0")]

namespace H2Slope
{
    public sealed partial class Commands
    {
        [CommandMethod("H2SLOPE")]
        public void Create()
        {
            Execute(doc =>
            {
                RequireModel(doc);
                var db = doc.Database;
                var editor = doc.Editor;
                var settings = GetSettings(db);
                bool newSettings = settings == null;
                if (newSettings)
                    settings = Defaults(db);
                double plotFactor = TangentElevation.CurrentScale();
                if (plotFactor <= 0)
                    editor.WriteMessage("\n未读取到天正当前比例，使用图纸备用比例。");

                var a = SelectEnd(doc, "A", settings);
                if (a == null) return;
                var b = SelectEnd(doc, "B", settings);
                if (b == null) return;
                var relation = new Relation { A = a, B = b, DrawingId = settings.DrawingId, PlotFactor = plotFactor };
                var slope = Compute(db, relation, settings);
                if (!Place(doc, relation, settings, slope))
                    return;
                ObjectId blockId;
                using (var tr = db.TransactionManager.StartTransaction())
                {
                    if (newSettings)
                        Drawing.SaveSettings(db, tr, settings);
                    Drawing.EnsureShapes(db, tr, settings);
                    var block = Drawing.Create(db, tr, relation, settings);
                    blockId = block.ObjectId;
                    Drawing.Render(db, tr, block, relation, settings, slope);
                    tr.Commit();
                }
                Extension.Session(doc).InspectLater(blockId);
                editor.WriteMessage("\n已创建关联坡度 " + slope.Label(settings.Decimals) + "。");
            });
        }

        [CommandMethod("H2SPEDIT", CommandFlags.UsePickSet)]
        public void Edit()
        {
            Execute(doc =>
            {
                RequireModel(doc);
                var editor = doc.Editor;
                var db = doc.Database;
                var settings = GetSettings(db);
                if (settings == null)
                    throw new SlopeFault("请先运行 H2SPSET 设置当前图纸。");
                var session = Extension.Session(doc);
                ObjectId id = SelectAnnotation(doc, session.TakeDoubleClick());
                if (id.IsNull)
                    return;
                editor.SetImpliedSelection(new ObjectId[0]);
                Relation relation;
                bool owns;
                using (var tr = db.TransactionManager.StartTransaction())
                {
                    var block = (BlockReference)tr.GetObject(id, OpenMode.ForRead);
                    relation = Drawing.ReadRelation(block, tr);
                    owns = Drawing.Owns(block, relation, settings);
                }

                Result measured = null;
                string error = null;
                if (owns)
                {
                    try { measured = Compute(db, relation, settings); }
                    catch (SlopeFault ex) { error = ex.Message; }
                }

                string action = owns ? null : "Bind";
                if (owns)
                {
                    string[] styles, layers;
                    using (var tr = db.TransactionManager.StartTransaction())
                    {
                        styles = Drawing.TextStyles(db, tr);
                        layers = Drawing.Layers(db, tr);
                    }
                    using (var window = new AnnotationWindow(relation, settings, measured, styles, layers))
                    {
                        if (Autodesk.AutoCAD.ApplicationServices.Application.ShowModalDialog(window) !=
                            System.Windows.Forms.DialogResult.OK)
                            return;
                        action = window.Action;
                    }
                }

                if (action == "Detach")
                {
                    ConvertToBlocks(doc, new[] { id });
                    return;
                }
                if (action == "Place")
                {
                    if (measured == null)
                        throw new SlopeFault(error ?? "请先重选端点。");
                    // Start point input after AutoCAD has finished closing the modal command.
                    session.QueueMove(id);
                    return;
                }
                if (action == "Bind")
                {
                    Bind(doc, id, relation, settings, owns);
                    return;
                }
                SaveEdit(doc, id, relation, settings, measured);
            });
        }

        [CommandMethod("H2SPMOVE", CommandFlags.UsePickSet | CommandFlags.NoMultiple)]
        public void MoveAnnotation()
        {
            Execute(doc =>
            {
                var pending = Extension.Session(doc).TakeMove();
                RequireModel(doc);
                var id = SelectAnnotation(doc, pending);
                if (id.IsNull)
                    return;
                var db = doc.Database;
                Relation relation;
                Settings settings;
                Point3d position;
                using (var tr = db.TransactionManager.StartTransaction())
                {
                    var block = (BlockReference)tr.GetObject(id, OpenMode.ForRead);
                    relation = Drawing.ReadRelation(block, tr);
                    settings = Drawing.ReadSettings(db, tr);
                    if (relation == null || !Drawing.Owns(block, relation, settings))
                        throw new SlopeFault("请先用 H2SPEDIT 重新绑定端点。");
                    if (((LayerTableRecord)tr.GetObject(block.LayerId, OpenMode.ForRead)).IsLocked)
                        throw new SlopeFault("坡度标注所在图层已锁定。");
                    position = block.Position;
                }
                var result = Compute(db, relation, settings);
                var editor = doc.Editor;
                editor.SetImpliedSelection(new ObjectId[0]);
                var options = new PromptPointOptions("\n指定坡度标注的新位置 <保留当前位置>：")
                {
                    BasePoint = position.TransformBy(editor.CurrentUserCoordinateSystem.Inverse()),
                    UseBasePoint = true,
                    AllowNone = true
                };
                var point = editor.GetPoint(options);
                if (point.Status != PromptStatus.OK)
                    return;
                result.SetOffset(relation, point.Value.TransformBy(editor.CurrentUserCoordinateSystem));
                SaveEdit(doc, id, relation, settings, result);
            });
        }

        private static ObjectId SelectAnnotation(Document doc, ObjectId id)
        {
            if (!id.IsNull)
            {
                var owner = AnnotationOwner(doc.Database, id);
                if (owner.IsNull)
                    throw new SlopeFault("所选对象不是坡度标注。");
                return owner;
            }
            var editor = doc.Editor;
            var picked = editor.SelectImplied();
            if (picked.Status == PromptStatus.OK)
            {
                using (var selection = picked.Value)
                {
                    var ids = selection.GetObjectIds();
                    if (ids.Length == 1)
                        id = AnnotationOwner(doc.Database, ids[0]);
                }
            }
            if (!id.IsNull)
                return id;
            var selected = editor.GetEntity("\n选择坡度标注：");
            if (selected.Status != PromptStatus.OK)
                return ObjectId.Null;
            id = AnnotationOwner(doc.Database, selected.ObjectId);
            if (id.IsNull)
                throw new SlopeFault("所选对象不是坡度标注。");
            return id;
        }

        private static void SaveEdit(Document doc, ObjectId id, Relation relation, Settings settings, Result result)
        {
            var db = doc.Database;
            using (var tr = db.TransactionManager.StartTransaction())
            {
                var block = (BlockReference)tr.GetObject(id, OpenMode.ForWrite);
                Drawing.SaveRelation(block, tr, relation);
                Drawing.Render(db, tr, block, relation, settings, result);
                tr.Commit();
            }
            Extension.Session(doc).InspectLater(id);
        }

        internal static ObjectId AnnotationOwner(Database db, ObjectId id)
        {
            using (var tr = db.TransactionManager.StartOpenCloseTransaction())
            {
                var block = AnnotationBlock(tr, id, Drawing.ModelSpace(db));
                return block == null ? ObjectId.Null : block.ObjectId;
            }
        }

        private static BlockReference AnnotationBlock(Transaction tr, ObjectId id, ObjectId model)
        {
            if (id.IsNull || !id.IsValid || id.IsErased)
                return null;
            var entity = tr.GetObject(id, OpenMode.ForRead);
            var attribute = entity as AttributeReference;
            var block = attribute == null ? entity as BlockReference :
                tr.GetObject(attribute.OwnerId, OpenMode.ForRead) as BlockReference;
            if (block == null || block.OwnerId != model || block.ExtensionDictionary.IsNull)
                return null;
            var dict = (DBDictionary)tr.GetObject(block.ExtensionDictionary, OpenMode.ForRead);
            return dict.Contains(Drawing.RelationKey) ? block : null;
        }
        [CommandMethod("H2SPDETACH", CommandFlags.UsePickSet)]
        public void DetachSelected()
        {
            Execute(doc =>
            {
                RequireModel(doc);
                var picked = doc.Editor.SelectImplied();
                if (picked.Status == PromptStatus.OK)
                {
                    using (var selected = picked.Value)
                        ConvertToBlocks(doc, selected.GetObjectIds());
                    return;
                }
                var available = AllAnnotations(doc.Database);
                if (available.Length == 0)
                {
                    doc.Editor.WriteMessage("\n当前模型空间没有关联坡度标注。");
                    return;
                }
                var ids = new HashSet<ObjectId>();
                bool wholeDrawing = false;
                // In the normal multi-pick prompt AutoCAD reserves A for Add. Single-pick mode
                // releases that keyword and still accepts window/crossing selections.
                var options = new PromptSelectionOptions { SingleOnly = true };
                options.Keywords.Add("Whole", "A", "全图(A)");
                options.KeywordInput += (sender, args) =>
                {
                    wholeDrawing = true;
                    args.AddObjects(available);
                };
                while (!wholeDrawing)
                {
                    options.MessageForAdding = ids.Count == 0 ? "\n选择坡度标注或 [全图(A)]" :
                        "\n已选 " + ids.Count + " 个，继续选择或 [全图(A)] <完成>";
                    var selection = doc.Editor.GetSelection(options);
                    if (selection.Status == PromptStatus.Cancel) return;
                    if (selection.Status != PromptStatus.OK) break;
                    using (var selected = selection.Value)
                        ids.UnionWith(selected.GetObjectIds());
                }
                if (wholeDrawing || ids.Count > 0)
                    ConvertToBlocks(doc, wholeDrawing ? available : new List<ObjectId>(ids).ToArray());
            });
        }

        private static ObjectId[] AllAnnotations(Database db)
        {
            var ids = new List<ObjectId>();
            using (var tr = db.TransactionManager.StartOpenCloseTransaction())
            {
                var model = Drawing.ModelSpace(db);
                var space = (BlockTableRecord)tr.GetObject(model, OpenMode.ForRead);
                foreach (ObjectId id in space)
                    if (id.ObjectClass.DxfName == "INSERT" && AnnotationBlock(tr, id, model) != null)
                        ids.Add(id);
            }
            return ids.ToArray();
        }

        private static void ConvertToBlocks(Document doc, ObjectId[] ids)
        {
            var db = doc.Database;
            var converted = new List<ObjectId>();
            var visited = new HashSet<ObjectId>();
            int locked = 0;
            int skipped = 0;
            var model = Drawing.ModelSpace(db);
            using (var tr = db.TransactionManager.StartTransaction())
            {
                foreach (ObjectId id in ids)
                {
                    var block = AnnotationBlock(tr, id, model);
                    if (block == null)
                    {
                        skipped++;
                        continue;
                    }
                    if (!visited.Add(block.ObjectId))
                        continue;
                    var layer = (LayerTableRecord)tr.GetObject(block.LayerId, OpenMode.ForRead);
                    if (layer.IsLocked)
                    {
                        locked++;
                        continue;
                    }
                    if (Drawing.Detach(block, tr))
                        converted.Add(block.ObjectId);
                    else
                        locked++;
                }
                tr.Commit();
            }
            var session = Extension.Session(doc);
            foreach (ObjectId id in converted)
                session.InspectLater(id);
            doc.Editor.WriteMessage("\n已转为普通块 " + converted.Count + " 个，锁层跳过 " + locked +
                " 个，其余跳过 " + skipped + " 个。");
        }

        [CommandMethod("H2SPSET")]
        public void Configure()
        {
            Execute(doc =>
            {
                var editor = doc.Editor;
                var db = doc.Database;
                if (doc.IsReadOnly)
                    throw new SlopeFault("当前图纸为只读。");
                var settings = GetSettings(db) ?? Defaults(db);
                string[] styles, layers;
                using (var tr = db.TransactionManager.StartTransaction())
                {
                    styles = Drawing.TextStyles(db, tr);
                    layers = Drawing.Layers(db, tr);
                }
                using (var window = new SettingsWindow(settings, TangentElevation.CurrentScale(), styles, layers))
                {
                    if (Autodesk.AutoCAD.ApplicationServices.Application.ShowModalDialog(window) !=
                        System.Windows.Forms.DialogResult.OK)
                        return;
                }
                using (var tr = db.TransactionManager.StartTransaction())
                {
                    Drawing.SaveSettings(db, tr, settings);
                    tr.Commit();
                }
                Extension.Session(doc).RefreshAll();
                try
                {
                    SettingsMemory.Save(SettingsMemory.PathForUser, settings);
                    editor.WriteMessage("\n坡度配置已保存。");
                }
                catch (System.Exception ex)
                {
                    editor.WriteMessage("\n当前图纸设置已保存，无法记住新图默认值：" + ex.Message);
                }
            });
        }

        [CommandMethod("H2SPSCALE", CommandFlags.UsePickSet)]
        public void ScaleSelected()
        {
            Execute(doc =>
            {
                RequireModel(doc);
                var selection = doc.Editor.SelectImplied();
                if (selection.Status != PromptStatus.OK)
                    selection = doc.Editor.GetSelection();
                if (selection.Status != PromptStatus.OK)
                    return;
                var scale = TangentElevation.CurrentScale();
                if (scale <= 0)
                    throw new SlopeFault("未读取到天正当前比例。");
                var session = Extension.Session(doc);
                if (session.SetScale(selection.Value.GetObjectIds(), scale) == 0)
                    doc.Editor.WriteMessage("\n选集中没有可调整的坡度标注。");
            });
        }

        [CommandMethod("H2SPUPDATE", CommandFlags.NoUndoMarker | CommandFlags.NoHistory |
            CommandFlags.NoMultiple | CommandFlags.NoActionRecording)]
        public void BackgroundUpdate()
        {
            var document = CadApp.DocumentManager.MdiActiveDocument;
            if (document == null)
                return;
            var session = Extension.Session(document);
            try
            {
                session.RunQueuedRefresh();
            }
            catch (System.Exception ex)
            {
                session.RetryLater(ex.Message);
            }
        }

        [CommandMethod("H2SPCHECK", CommandFlags.NoUndoMarker)]
        public void Check()
        {
            Execute(doc =>
            {
                if (!OpenAudit(doc)) Extension.Session(doc).Refresh(true);
            });
        }

        private static void Execute(Action<Document> action)
        {
            var doc = CadApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            try
            {
                action(doc);
            }
            catch (System.Exception ex)
            {
                doc.Editor.WriteMessage("\nH2Slope：" + ex.Message);
            }
        }

        private static void RequireModel(Document doc)
        {
            if (doc.IsReadOnly)
                throw new SlopeFault("当前图纸为只读。");
            if (doc.Database.CurrentSpaceId != Drawing.ModelSpace(doc.Database))
                throw new SlopeFault("请切换至模型空间。");
        }

        private static Settings GetSettings(Database db)
        {
            using (var tr = db.TransactionManager.StartTransaction())
                return Drawing.ReadSettings(db, tr);
        }

        private static Settings Defaults(Database db)
        {
            return SettingsMemory.Load(SettingsMemory.PathForUser) ??
                new Settings { ModelM = db.Insunits == UnitsValue.Meters ? 1 : 0.001 };
        }

        private static string Choose(Editor editor, string prompt, string fallback, params string[] choices)
        {
            var opts = new PromptKeywordOptions(prompt);
            foreach (string choice in choices)
                opts.Keywords.Add(choice);
            opts.AllowNone = fallback != null;
            if (fallback != null)
                opts.Keywords.Default = fallback;
            var answer = editor.GetKeywords(opts);
            return answer.Status == PromptStatus.OK ? answer.StringResult :
                answer.Status == PromptStatus.None ? fallback : null;
        }

        private static End SelectEnd(Document doc, string name, Settings settings)
        {
            var ed = doc.Editor;
            var pick = ed.GetEntity("\n选择天正标高 " + name + "：");
            if (pick.Status != PromptStatus.OK)
                return null;
            Sample sample;
            using (var tr = doc.Database.TransactionManager.StartTransaction())
                sample = TangentElevation.Read(Drawing.Source(tr, Drawing.ModelSpace(doc.Database), pick.ObjectId));

            var end = new End { Id = pick.ObjectId, Field = sample.First.HasValue ? 1 : 2 };
            if (sample.First.HasValue && sample.Second.HasValue)
            {
                var field = Choose(ed, "\n有两条可读标高，请按实际值选择 One=" + Format(sample.First.Value) +
                    " Two=" + Format(sample.Second.Value), null, "One", "Two");
                if (field == null) return null;
                end.Field = field == "One" ? 1 : 2;
            }
            ed.WriteMessage("\n测点 " + sample.Point.ToString() + "，标高 " + Format(sample.Value(end)) + "。");
            end.Relative = settings.DatumMode == 2;
            if (settings.DatumMode == 1 || (sample.First.HasValue && sample.Second.HasValue))
            {
                var datum = Choose(ed, "\n确认标高基准 Absolute 为绝对，Relative 为相对", null, "Absolute", "Relative");
                if (datum == null) return null;
                end.Relative = datum == "Relative";
            }
            return end;
        }

        private static string Format(double value)
        {
            return value.ToString("G12", CultureInfo.InvariantCulture);
        }

        private static Result Compute(Database db, Relation relation, Settings settings)
        {
            if (relation.A.Id == relation.B.Id)
                throw new SlopeFault("两个端点不能引用同一对象。");
            using (var tr = db.TransactionManager.StartTransaction())
            {
                var model = Drawing.ModelSpace(db);
                var a = TangentElevation.Read(Drawing.Source(tr, model, relation.A.Id));
                var b = TangentElevation.Read(Drawing.Source(tr, model, relation.B.Id));
                return Result.Calculate(a, b, relation, settings);
            }
        }

        private static bool Place(Document doc, Relation relation, Settings settings, Result result)
        {
            doc.Editor.WriteMessage("\n预览 " + result.Label(settings.Decimals) + "，平距 " + Format(result.Length) +
                " m，" + (result.Shape == 2 ? "等高" : result.Shape == 0 ? "坡向 A→B" : "坡向 B→A") + "。");
            var preview = new PlacementJig(doc.Database, relation, settings, result);
            var answer = doc.Editor.Drag(preview);
            if (answer.Status == PromptStatus.OK)
                result.SetOffset(relation, preview.Position);
            return answer.Status == PromptStatus.OK || answer.Status == PromptStatus.None;
        }
    }

    internal sealed class PlacementJig : DrawJig
    {
        private readonly Result result;
        private readonly string slope, length;
        private readonly Point3d defaultPosition;
        private readonly Database database;
        private readonly ObjectId textStyle;
        private readonly double height;
        private readonly double width;
        private readonly int arrow;
        private readonly double arrowSize;
        private readonly double gap;
        internal Point3d Position { get; private set; }

        internal PlacementJig(Database database, Relation relation, Settings settings, Result result)
        {
            settings = settings.WithStyle(relation.Style);
            this.result = result;
            this.database = database;
            height = settings.HeightFor(relation.PlotFactor);
            width = settings.WidthFactor;
            arrow = settings.ArrowStyle;
            arrowSize = settings.ArrowMm / settings.PaperMm;
            gap = settings.Gap;
            using (var tr = database.TransactionManager.StartTransaction())
                textStyle = Drawing.SlopeTextStyle(database, tr, settings.TextStyle);
            defaultPosition = result.Position(relation);
            Position = defaultPosition;
            slope = relation.SlopeText(result, settings);
            length = relation.LengthText(result, settings);
        }

        protected override SamplerStatus Sampler(JigPrompts prompts)
        {
            var answer = prompts.AcquirePoint(new JigPromptPointOptions("\n放置坡度标注 <默认位置>：")
            {
                UserInputControls = UserInputControls.NullResponseAccepted
            });
            if (answer.Status == PromptStatus.None)
            {
                Position = defaultPosition;
                return SamplerStatus.OK;
            }
            if (answer.Status != PromptStatus.OK) return SamplerStatus.Cancel;
            var position = new Point3d(answer.Value.X, answer.Value.Y, 0);
            if (Position.DistanceTo(position) < 1e-8) return SamplerStatus.NoChange;
            Position = position;
            return SamplerStatus.OK;
        }

        protected override bool WorldDraw(Autodesk.AutoCAD.GraphicsInterface.WorldDraw draw)
        {
            draw.SubEntityTraits.Color = 3;
            foreach (var entity in SlopeGraphic.Arrow(Position, result.Tangent, height, result.Shape, arrow, arrowSize))
            using (entity)
                draw.Geometry.Draw(entity);

            DrawLabel(draw, slope, false);
            DrawLabel(draw, length, true);
            return true;
        }

        private void DrawLabel(Autodesk.AutoCAD.GraphicsInterface.WorldDraw draw, string label, bool below)
        {
            if (label.Length == 0)
                return;
            using (var text = new DBText())
            {
                text.SetDatabaseDefaults(database);
                double angle = SlopeGraphic.TextAngle(result.Angle);
                var textPosition = SlopeGraphic.TextPosition(textStyle, label, height, width, Position, angle, gap, below);
                SlopeGraphic.PlaceText(text, textStyle, label, height, width, textPosition, angle);
                draw.SubEntityTraits.Color = 7;
                draw.Geometry.Draw(text);
            }
        }
    }
}
