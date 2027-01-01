using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using Application = Autodesk.AutoCAD.ApplicationServices.Core.Application;

namespace CadPlugins.LandscapeCad
{
    public sealed partial class Commands
    {
        private static void Run(Action<Document, Database, Editor> action, bool modelOnly = true)
        {
            var doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            try
            {
                if (modelOnly && !doc.Database.TileMode)
                    throw new InvalidOperationException("请切换到模型选项卡后执行。");
                action(doc, doc.Database, doc.Editor);
            }
            catch (OperationCanceledException) { doc.Editor.WriteMessage("\n已取消。"); }
            catch (System.Exception error)
            {
                doc.Editor.WriteMessage("\n景观施工图：" + (CadHost.Console ? error.ToString() : error.Message));
            }
        }

        private static string AskText(Editor ed, string prompt, bool optional = false)
        {
            var answer = ed.GetString(new PromptStringOptions("\n" + prompt + "：") { AllowSpaces = true });
            if (answer.Status == PromptStatus.None && optional) return "";
            if (answer.Status != PromptStatus.OK) throw new OperationCanceledException();
            var value = (answer.StringResult ?? "").Trim();
            if (!optional && value.Length == 0) throw new InvalidOperationException("请输入" + prompt + "。");
            if (value.Length > 100) throw new InvalidOperationException("输入内容请控制在 100 个字符以内。");
            return value;
        }

        private static double AskNumber(Editor ed, string prompt, double fallback, bool allowZero = false, bool allowNegative = false)
        {
            var answer = ed.GetDouble(new PromptDoubleOptions("\n" + prompt + "：")
            {
                AllowNone = true, AllowZero = allowZero, AllowNegative = allowNegative,
                UseDefaultValue = true, DefaultValue = fallback
            });
            if (answer.Status == PromptStatus.None) return fallback;
            if (answer.Status != PromptStatus.OK) throw new OperationCanceledException();
            if (double.IsNaN(answer.Value) || double.IsInfinity(answer.Value))
                throw new InvalidOperationException("请输入有限数值。");
            return answer.Value;
        }

        private static string Keyword(Editor ed, string prompt, string fallback, params string[] choices)
        {
            var options = new PromptKeywordOptions("\n" + prompt) { AllowNone = true };
            foreach (var choice in choices) options.Keywords.Add(choice);
            options.Keywords.Default = fallback;
            var result = ed.GetKeywords(options);
            if (result.Status == PromptStatus.None) return fallback;
            if (result.Status != PromptStatus.OK) throw new OperationCanceledException();
            return result.StringResult;
        }

        private static ObjectId Pick(Editor ed, string prompt, bool optional, params Type[] types)
        {
            var options = new PromptEntityOptions("\n" + prompt) { AllowNone = optional };
            options.SetRejectMessage("\n请选择提示中的 CAD 对象类型。");
            foreach (var type in types) options.AddAllowedClass(type, true);
            var result = ed.GetEntity(options);
            if (result.Status == PromptStatus.None && optional) return ObjectId.Null;
            if (result.Status != PromptStatus.OK) throw new OperationCanceledException();
            return result.ObjectId;
        }

        private static ObjectId[] Select(Editor ed, string prompt, string dxfTypes, bool optional = false)
        {
            var filter = new SelectionFilter(new[] { new TypedValue((int)DxfCode.Start, dxfTypes) });
            var result = ed.GetSelection(new PromptSelectionOptions { MessageForAdding = "\n" + prompt }, filter);
            if (optional && (result.Status == PromptStatus.None || result.Status == PromptStatus.Error)) return Array.Empty<ObjectId>();
            if (result.Status != PromptStatus.OK) throw new OperationCanceledException();
            return result.Value.GetObjectIds();
        }

        private static Point3d Point(Editor ed, string prompt)
        {
            var result = ed.GetPoint("\n" + prompt);
            if (result.Status != PromptStatus.OK) throw new OperationCanceledException();
            return result.Value.TransformBy(ed.CurrentUserCoordinateSystem);
        }

        private static ProjectSettings Settings(Database db, Transaction tx, bool required = true)
        {
            var settings = Drawing.ReadSettings(db, tx);
            settings.TangentScale = TangentPlotScale.Read(settings.MillimetersPerUnit);
            if (required && (settings.MillimetersPerUnit <= 0 || settings.ActiveScale <= 0 || settings.PaperTextHeight <= 0 ||
                             double.IsInfinity(settings.ModelTextHeight) || double.IsNaN(settings.ModelTextHeight)))
                throw new InvalidOperationException("请先用 LANDCAD_SETUP 确认图纸单位和出图比例。");
            return settings;
        }

        private static string EscapeText(string text) => (text ?? "").Replace("\\", "\\\\").Replace("{", "\\{").Replace("}", "\\}");

        [CommandMethod("LANDSCAPECAD", CommandFlags.Modal)]
        public void OpenPalette() => Run((doc, db, ed) => Sidebar.Open(), false);

        [CommandMethod("LANDCAD_SETUP", CommandFlags.Modal)]
        public void Setup() => Run((doc, db, ed) =>
        {
            ProjectSettings settings;
            using (var tx = db.TransactionManager.StartTransaction()) settings = Settings(db, tx, false);
            settings.MillimetersPerUnit = AskNumber(ed, "一绘图单位对应毫米数（毫米图 1、米制图 1000）",
                settings.MillimetersPerUnit > 0 ? settings.MillimetersPerUnit : 1);
            settings.TangentScale = TangentPlotScale.Read(settings.MillimetersPerUnit);
            var scale = AskNumber(ed, "出图比例分母 1:N", settings.ActiveScale);
            settings.PaperTextHeight = AskNumber(ed, "纸面文字高度（mm）", settings.PaperTextHeight);
            var height = settings.PaperTextHeight * scale / settings.MillimetersPerUnit;
            if (!(height > 0) || double.IsInfinity(height))
                throw new InvalidOperationException("设置产生了无效的模型文字高度。");
            SavePlotSettings(doc, db, ed, settings, scale);
        }, false);

        [CommandMethod("LANDCAD_INFO", CommandFlags.Modal)]
        public void Info() => Run((doc, db, ed) =>
        {
            using (var tx = db.TransactionManager.StartTransaction())
            {
                var settings = Settings(db, tx, false);
                ed.WriteMessage("\n景观施工图 {0}｜{1}比例 1:{2:G}｜每绘图单位 {3} mm",
                    typeof(Commands).Assembly.GetName().Version.ToString(3), ScaleSource(settings), settings.ActiveScale,
                    settings.MillimetersPerUnit > 0 ? settings.MillimetersPerUnit.ToString("G", CultureInfo.InvariantCulture) : "未设置");
            }
        }, false);

        [CommandMethod("LANDCAD_LIBRARY", CommandFlags.Modal)]
        public void Library() => ImportBlock(false);

        [CommandMethod("LANDCAD_IMPORTPLANT", CommandFlags.Modal)]
        public void ImportPlant() => ImportBlock(true);

        private static void ImportBlock(bool register) => Run((doc, db, ed) =>
        {
            var file = ed.GetFileNameForOpen(new PromptOpenFileOptions("\n选择图库 DWG：") { Filter = "DWG 图纸 (*.dwg)|*.dwg" });
            if (file.Status != PromptStatus.OK) return;
            if (string.Equals(file.StringResult, db.Filename, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("请选另一份 DWG。当前图块可直接在苗木布置时选择。");
            using (var source = new Database(false, true))
            {
                source.ReadDwgFile(file.StringResult, FileOpenMode.OpenForReadAndAllShare, false, null);
                source.CloseInput(true);
                var blocks = new Dictionary<string, ObjectId>(StringComparer.OrdinalIgnoreCase);
                using (var tx = source.TransactionManager.StartTransaction())
                {
                    foreach (ObjectId id in (BlockTable)tx.GetObject(source.BlockTableId, OpenMode.ForRead))
                    {
                        var block = (BlockTableRecord)tx.GetObject(id, OpenMode.ForRead);
                        if (!block.IsAnonymous && !block.IsLayout && !block.IsFromExternalReference)
                            blocks[block.Name] = id;
                    }
                }
                if (blocks.Count == 0) throw new InvalidOperationException("源 DWG 无可导入的命名块。请先在源图建立块定义。");
                ed.WriteMessage("\n源 DWG 图块：" + string.Join("、", blocks.Keys.OrderBy(key => key)));
                var name = AskText(ed, "输入要插入的块名");
                if (!blocks.TryGetValue(name, out var sourceId)) throw new InvalidOperationException("未找到源块：" + name);
                var position = Point(ed, "指定插入点：");
                ObjectId imported;
                PlantLegend sourcePlant = null;
                if (register)
                    using (var read = source.TransactionManager.StartOpenCloseTransaction())
                        sourcePlant = YidaPlant.Read((BlockTableRecord)read.GetObject(sourceId, OpenMode.ForRead));
                var angle = AskNumber(ed, "旋转角度（度）", 0, true, true) * Math.PI / 180;
                using (var tx = db.TransactionManager.StartTransaction())
                {
                    var settings = Settings(db, tx);
                    var units = Drawing.Millimeters(source.Insunits);
                    var scale = AskNumber(ed, "目标图的插入倍数（源单位不明时请确认）",
                        units > 0 ? units / settings.MillimetersPerUnit : 1);
                    var model = Drawing.Model(db, tx);
                    var layer = Drawing.Layer(db, tx, "图库-图块", 0xFFFFFF);
                    var map = new IdMapping();
                    source.WblockCloneObjects(new ObjectIdCollection(new[] { sourceId }), db.BlockTableId,
                        map, DuplicateRecordCloning.MangleName, false);
                    var target = map[sourceId].Value;
                    if (target.IsNull) throw new InvalidOperationException("图库块未导入。");
                    var reference = new BlockReference(position, target) { ScaleFactors = new Scale3d(scale), Rotation = angle };
                    Drawing.AppendBlock(model, tx, reference, layer);
                    imported = reference.ObjectId;
                    tx.Commit();
                }
                if (register) { EditCatalog(doc, db, ed, new[] { imported }, sourcePlant); return; }
                ed.WriteMessage("\n已插入图库图块。可用 LANDCAD_ADOPT 将植物块纳入计量。");
            }
        });
    }
}
