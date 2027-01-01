using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.AutoCAD.Colors;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using CadApp = Autodesk.AutoCAD.ApplicationServices.Application;

namespace CadPlugins.LandscapeCad
{
    public sealed class PointScheduleData
    {
        public string Scope { get; set; } = "Blocks";
        public int Category { get; set; }
        public bool GroundSchedule { get; set; }
        public bool IncludeNameOnly { get; set; }
        internal int NameIndex => GroundSchedule ? 1 : 0;
        internal int ColumnCount => GroundSchedule ? GroundColumns.Headers.Length : DefaultHeaders.Length;
        internal int AmountIndex => GroundSchedule ? GroundColumns.Area - 1 : PointScheduleRow.Quantity;
        internal int UnitIndex => GroundSchedule ? GroundColumns.Unit - 1 : PointScheduleRow.Unit;
        public string Title { get; set; } = "乔灌数量统计表";
        public bool Total { get; set; }
        public double TextHeight { get; set; }
        public double RowHeight { get; set; }
        public double TitleHeight { get; set; }
        public double WrittenScale { get; set; }
        public int WrittenHeaderRows { get; set; }
        public int? TextColor { get; set; }
        public string[] Headers { get; set; }
        public bool[] VisibleColumns { get; set; }
        public string SortOrder { get; set; } = "手动";
        public bool SortDescending { get; set; } = true;
        public bool SyncPlantData { get; set; }
        public List<PointScheduleRow> Rows { get; set; } = new List<PointScheduleRow>();
        public List<string> Hidden { get; set; } = new List<string>();

        internal static readonly string[] DefaultHeaders =
            { "序号", "名称", "胸（地）径(cm)", "高度(cm)", "冠幅(cm)", "数量", "单位", "备注" };
        internal static readonly int[] ColumnWidths = { 5, 15, 13, 10, 10, 7, 6, 34 };
        internal string Header(int column) => Headers?[column] ?? (GroundSchedule ? GroundColumns.Headers : DefaultHeaders)[column];
        internal string OutputHeader(int column)
        {
            var title = Header(column);
            if (!GroundSchedule || column != GroundColumns.Area || title != GroundColumns.Headers[column] ||
                !Rows.Any(r => r.IsLength)) return title;
            return Rows.All(r => r.IsLength) ? "长度(m)" : "面积/长度";
        }
        internal int[] OutputColumns() => Enumerable.Range(0, ColumnCount)
            .Where(col => VisibleColumns?[col] != false).ToArray();

        internal List<string[]> OutputRows()
        {
            var result = Rows.Select((row, index) => new[] { (index + 1).ToString(CultureInfo.CurrentCulture) }
                .Concat(Enumerable.Range(0, ColumnCount - 1).Select(row.At)).ToArray()).ToList();
            if (Total)
                foreach (var unit in Rows.GroupBy(row => row.At(UnitIndex) ?? ""))
                {
                    var sum = unit.Sum(row => decimal.TryParse(row.At(AmountIndex), out var value) ? value : 0);
                    var total = Enumerable.Repeat("", ColumnCount).ToArray();
                    total[AmountIndex + 1] = sum.ToString(CultureInfo.CurrentCulture);
                    total[UnitIndex + 1] = unit.Key;
                    if (GroundSchedule && unit.Any(row => !row.IsLength))
                        total[GroundColumns.Count] = unit.Sum(row => decimal.TryParse(row.At(GroundColumns.Count - 1), out var n) ? n : 0).ToString("0");
                    total[NameIndex + 1] = "合计";
                    result.Add(total);
                }
            if (result.Count == 0)
            {
                var empty = Enumerable.Repeat("", ColumnCount).ToArray();
                empty[NameIndex + 1] = "无符合条件的苗木";
                result.Add(empty);
            }
            return result;
        }

        internal void Sort(ProjectSettings settings)
        {
            if (GroundSchedule && SortOrder == "地被设置顺序")
            {
                var rank = settings.GroundPlants.Select((plant, i) => new { plant.Name, Index = i })
                    .ToLookup(p => p.Name, p => p.Index, StringComparer.OrdinalIgnoreCase);
                Rows = Rows.OrderBy(r => rank[r.At(NameIndex)].DefaultIfEmpty(int.MaxValue).First()).ToList();
                return;
            }
            Sort(settings.OrderedLegends());
        }

        internal void Sort(IEnumerable<PlantLegend> legendOrder)
        {
            switch (SortOrder)
            {
                case "图块设置顺序":
                    var rank = legendOrder.Select((legend, index) => new { legend.Code, index })
                        .ToLookup(entry => entry.Code, entry => entry.index, StringComparer.OrdinalIgnoreCase);
                    Rows = Rows.OrderBy(row => rank[row.Key].DefaultIfEmpty(int.MaxValue).First()).ToList();
                    return;
                case "名称":
                    Rows = Ordered(row => row.At(NameIndex), StringComparer.CurrentCultureIgnoreCase);
                    return;
                case "胸径": SortSize(1); return;
                case "高度": SortSize(GroundSchedule ? GroundColumns.Height - 1 : 2); return;
                case "冠幅": SortSize(GroundSchedule ? GroundColumns.Crown - 1 : 3); return;
                case "面积":
                case "数量":
                    Rows = Ordered(row => decimal.TryParse(row.At(AmountIndex), out var value) ? value : 0,
                        Comparer<decimal>.Default);
                    return;
            }

            void SortSize(int col)
            {
                Rows = Rows.OrderBy(row => double.IsNegativeInfinity(PlantLegend.SizeOf(row.At(col))))
                    .ThenBy(row => PlantLegend.SizeOf(row.At(col)) * (SortDescending ? -1 : 1)).ToList();
            }
        }

        private List<PointScheduleRow> Ordered<TKey>(Func<PointScheduleRow, TKey> key, IComparer<TKey> comparer) =>
            (SortDescending ? Rows.OrderByDescending(key, comparer) : Rows.OrderBy(key, comparer)).ToList();

        internal Color CreateColor()
        {
            var value = TextColor ?? -2;
            if (value >= 0 && value <= 0xFFFFFF)
                return Color.FromRgb((byte)(value >> 16), (byte)(value >> 8), (byte)value);
            if (value <= -101 && value >= -355)
                return Color.FromColorIndex(ColorMethod.ByAci, (short)(-100 - value));
            return value == -1 ? Color.FromColorIndex(ColorMethod.ByLayer, 256) : Color.FromColorIndex(ColorMethod.ByBlock, 0);
        }

        internal static int ColorValue(Color color)
        {
            if (color.IsByLayer) return -1;
            if (color.IsByBlock) return -2;
            if (color.ColorMethod == ColorMethod.ByAci) return -100 - color.ColorIndex;
            return color.Red << 16 | color.Green << 8 | color.Blue;
        }

        internal void Refresh(IReadOnlyList<PointScheduleRow> found)
        {
            var hidden = new HashSet<string>(Hidden, StringComparer.OrdinalIgnoreCase);
            var remaining = found.ToDictionary(row => row.Key, StringComparer.OrdinalIgnoreCase);
            var ordered = new List<PointScheduleRow>();
            foreach (var row in Rows)
            {
                if (row.Key == null)
                {
                    ordered.Add(row);
                    continue;
                }
                if (!remaining.TryGetValue(row.Key, out var current)) continue;
                row.Values = current.Values;
                row.Definition = current.Definition;
                row.Sample = current.Sample;
                row.Ground = current.Ground;
                row.Latin = current.Latin;
                ordered.Add(row);
                remaining.Remove(row.Key);
            }
            Rows = ordered.Concat(found.Where(row => remaining.ContainsKey(row.Key) && !hidden.Contains(row.Key))).ToList();
        }
    }

    public sealed class PointScheduleRow
    {
        // Source order matches the native table's editable columns after the serial number.
        internal const int Quantity = 4;
        internal const int Unit = 5;
        public string Key { get; set; }
        public string Definition { get; set; }
        public string Sample { get; set; }
        public GroundPlant Ground { get; set; }
        public string Latin { get; set; }
        public string[] Values { get; set; }
        public string[] Overrides { get; set; }
        internal bool IsLength => Key?.StartsWith("length:", StringComparison.Ordinal) == true;
        internal string At(int index) => Overrides?[index] ?? Values[index];
    }

    public sealed partial class Commands
    {
        private static readonly string[] ScheduleCategories =
            { "全部", "乔木", "灌木", "常绿乔木", "落叶乔木", "常绿灌木", "落叶灌木", "藤本", "草本" };

        [CommandMethod("LANDCAD_POINTTABLE", CommandFlags.Modal)]
        public void PointTable() => Run((doc, db, ed) =>
        {
            var selected = SelectScheduleSources(ed, out var scope);
            var position = SchedulePosition(ed, out var category);
            using (var tx = db.TransactionManager.StartTransaction())
            {
                var model = Drawing.Model(db, tx);
                var settings = Settings(db, tx);
                var spec = CollectSchedule(db, tx, model, settings, selected, scope, category);
                if (string.IsNullOrEmpty(settings.ProjectId)) Drawing.SaveSettings(db, tx, settings);
                var table = new Table { TableStyle = db.Tablestyle, Position = position };
                Drawing.Append(model, tx, table, Drawing.Layer(db, tx, "绿化-苗木表", 0xFFFFFF));
                WritePointSchedule(table, spec.PointSchedule, settings, TableTextStyle(db, tx, settings));
                Drawing.SaveItem(table, spec, tx, settings);
                tx.Commit();
            }
        });

        [CommandMethod("LANDCAD_POINTEXCEL", CommandFlags.Modal)]
        public void PointExcel() => Run((doc, db, ed) =>
        {
            var selected = Select(ed, "点选或框选要导入 Excel 的植物图块，按空格确认：", "INSERT");
            PointScheduleData data;
            using (var tx = db.TransactionManager.StartOpenCloseTransaction())
                data = CollectSchedule(db, tx, Drawing.Model(db, tx), Settings(db, tx), selected, "Blocks", 0).PointSchedule;
            var file = PointScheduleExcel.Open(data);
            ed.WriteMessage("\n已导出 {0} 种苗木：{1}", data.Rows.Count, file);
        });

        private static DrawingItem CollectSchedule(Database db, Transaction tx, BlockTableRecord model,
            ProjectSettings settings, ObjectId[] selected, string scope, int category)
        {
            var data = new PointScheduleData { Scope = scope, Category = category, SortOrder = "图块设置顺序" };
            var spec = new DrawingItem { Role = Drawing.Table, Category = "Point", PointSchedule = data,
                Sources = selected.Select(id => id.Handle.ToString()).Distinct().ToArray() };
            data.Rows = ReadPointSchedule(db, tx, model, settings, spec, true);
            if (data.Rows.Count == 0) throw new InvalidOperationException("所选范围没有符合分类的乔灌苗木。");
            return spec;
        }

        private static ObjectId[] SelectScheduleSources(Editor ed, out string scope, bool updating = false)
        {
            var mode = "Blocks";
            var keywords = updating ? "[标注区域(D)/包含图块的闭合线区域(T)/包含标注的闭合线(V)]" :
                "[标注(D)/包含图块的闭合线(T)/包含标注的闭合线(V)]";
            var options = new PromptSelectionOptions
            {
                RejectObjectsFromNonCurrentSpace = true,
                MessageForAdding = updating
                    ? "\n请选择需要更新乔灌数量表的图块区域或 " + keywords + " <沿用各表范围>："
                    : "\n请选需要统计的乔灌图块或 " + keywords + "："
            };
            options.SetKeywords(keywords, "D T V");
            options.KeywordInput += (sender, args) =>
            {
                mode = args.Input.ToUpperInvariant();
                switch (mode)
                {
                    case "D": ed.WriteMessage("\n选择苗木标注，空格或回车确认。"); break;
                    case "T": ed.WriteMessage("\n选择包含图块的闭合多段线或圆，空格或回车确认。"); break;
                    case "V": ed.WriteMessage("\n选择包含标注的闭合多段线或圆，空格或回车确认。"); break;
                }
            };
            var result = ed.GetSelection(options, new SelectionFilter(new[]
            {
                new TypedValue((int)DxfCode.Start, "INSERT,MULTILEADER,LWPOLYLINE,CIRCLE")
            }));
            scope = mode;
            if (updating && mode == "Blocks" && (result.Status == PromptStatus.None || result.Status == PromptStatus.Error))
                return Array.Empty<ObjectId>();
            if (result.Status != PromptStatus.OK) throw new OperationCanceledException();
            return result.Value.GetObjectIds();
        }

        private static Point3d SchedulePosition(Editor ed, out int category)
        {
            category = 0;
            var options = new PromptPointOptions("\n请输入乔灌数量统计表的插入点或") { AllowNone = true };
            for (var i = 0; i < ScheduleCategories.Length; i++)
            {
                var key = i.ToString(CultureInfo.InvariantCulture);
                options.Keywords.Add(key, key, ScheduleCategories[i] + "(" + key + ")");
            }
            options.Keywords.Default = "0";
            var result = ed.GetPoint(options);
            if (result.Status == PromptStatus.Keyword)
            {
                category = int.Parse(result.StringResult, CultureInfo.InvariantCulture);
                return Point(ed, "指定" + ScheduleCategories[category] + "统计表的插入点：");
            }
            if (result.Status == PromptStatus.None) return Point(ed, "指定统计表的插入点：");
            if (result.Status != PromptStatus.OK) throw new OperationCanceledException();
            return result.Value.TransformBy(ed.CurrentUserCoordinateSystem);
        }

        private static List<PointScheduleRow> ReadPointSchedule(Database db, Transaction tx, BlockTableRecord model,
            ProjectSettings settings, DrawingItem spec, bool initial)
        {
            var data = spec.PointSchedule;
            var catalog = new PlantLabelCatalog(tx, settings, includeYida: true);
            var legends = settings.OrderedLegends().Where(legend => !string.IsNullOrWhiteSpace(legend.Code))
                .ToLookup(legend => legend.Code, StringComparer.OrdinalIgnoreCase);

            IEnumerable<BlockReference> ForLabels(IEnumerable<MLeader> leaders)
            {
                var handles = leaders.Select(leader => Drawing.ReadItem(leader, tx, settings))
                    .Where(label => label?.Role == Drawing.Label)
                    .SelectMany(label => label.Sources ?? Array.Empty<string>()).Distinct(StringComparer.OrdinalIgnoreCase);
                return handles.Select(handle => Drawing.Find(db, tx, handle, model.ObjectId)).OfType<BlockReference>();
            }

            var chosen = spec.Sources == null ? model.Cast<ObjectId>().Select(id => tx.GetObject(id, OpenMode.ForRead)).OfType<Entity>()
                : spec.Sources.Select(handle => Drawing.Find(db, tx, handle, model.ObjectId)).Where(entity => entity != null);
            IEnumerable<BlockReference> blocks;
            if (data.Scope == "D")
                blocks = ForLabels(chosen.OfType<MLeader>());
            else if (data.Scope == "T" || data.Scope == "V")
            {
                var ranges = chosen.Where(entity => entity is Circle || entity is Polyline).Select(entity => entity.ObjectId).ToArray();
                if (!initial && ranges.Length == 0) return new List<PointScheduleRow>();
                blocks = WithRangeFootprints(ranges, false, model.ObjectId, tx, contains =>
                {
                    var objects = model.Cast<ObjectId>().Select(id => tx.GetObject(id, OpenMode.ForRead)).OfType<Entity>();
                    if (data.Scope == "T")
                        return objects.OfType<BlockReference>().Where(block => catalog.Read(block) != null && contains(PlantCenter(block))).ToArray();
                    return ForLabels(objects.OfType<MLeader>().Where(leader => LabelLines(leader)
                        .Any(line => contains(leader.GetFirstVertex(line))))).ToArray();
                });
            }
            else blocks = chosen.OfType<BlockReference>();

            var plants = blocks.GroupBy(block => block.ObjectId).Select(group => group.First())
                .Select(block => new { Block = block, Item = catalog.Read(block) })
                .Where(entry => !string.IsNullOrWhiteSpace(entry.Item?.Code))
                .Select(entry => new { entry.Block, Item = legends[entry.Item.Code].FirstOrDefault()?.Item() ?? entry.Item })
                .Where(entry => ScheduleCategoryMatches(entry.Item, data.Category));
            var rank = legends.Select((entry, index) => new { entry.Key, Index = index })
                .ToDictionary(entry => entry.Key, entry => entry.Index, StringComparer.OrdinalIgnoreCase);
            var groups = plants.GroupBy(entry => entry.Item.Code, StringComparer.OrdinalIgnoreCase)
                .OrderBy(group => rank.TryGetValue(group.Key, out var index) ? index : int.MaxValue);
            return groups.Select(group =>
            {
                var first = group.First();
                var plant = first.Item;
                var definition = first.Block.BlockTableRecord;
                return new PointScheduleRow { Key = group.Key, Definition = definition.Handle.ToString(), Sample = first.Block.Handle.ToString(),
                    Latin = legends[group.Key].FirstOrDefault()?.Latin ?? plant.Latin, Values = new[]
                {
                    plant.Name, ScheduleSize(plant.Specification, "胸/地径"), ScheduleSize(plant.Specification, "高"),
                    ScheduleSize(plant.Specification, "冠幅"), group.Count().ToString(CultureInfo.CurrentCulture), plant.Unit, plant.Notes
                } };
            }).ToList();
        }

        internal static string ScheduleSize(string specification, string label)
        {
            var field = specification?.Split('，').FirstOrDefault(text => text.StartsWith(label, StringComparison.Ordinal) &&
                text.EndsWith("cm", StringComparison.OrdinalIgnoreCase));
            return field?.Substring(label.Length, field.Length - label.Length - 2);
        }

        private static bool ScheduleCategoryMatches(DrawingItem item, int category)
        {
            var form = item.Form ?? (item.Category == "BALL" ? "球形" : item.Category?.EndsWith("T", StringComparison.Ordinal) == true ? "乔木" : "灌木");
            var shrub = form == "灌木" || form == "球形";
            var foliage = item.Foliage ?? (item.Category?.StartsWith("E", StringComparison.Ordinal) == true ? "常绿" :
                item.Category?.StartsWith("D", StringComparison.Ordinal) == true ? "落叶" : null);
            switch (category)
            {
                case 1: return form == "乔木";
                case 2: return shrub;
                case 3: return form == "乔木" && foliage == "常绿";
                case 4: return form == "乔木" && foliage == "落叶";
                case 5: return shrub && foliage == "常绿";
                case 6: return shrub && foliage == "落叶";
                case 7: return form == "藤本";
                case 8: return form == "草本";
                default: return true;
            }
        }

        internal static void WritePointSchedule(Table table, PointScheduleData data, ProjectSettings settings, ObjectId textStyle)
        {
            var scale = settings.ActiveScale / settings.MillimetersPerUnit;
            var height = data.TextHeight > 0 ? data.TextHeight * scale : settings.ModelTableHeight;
            var titleHeight = data.TitleHeight > 0 ? data.TitleHeight * scale : height * 1.2;
            var rowHeight = data.RowHeight > 0 ? data.RowHeight * scale : height * 1.75;
            const int legendColumn = -1, latinColumn = -2;
            GroundColumns.Apply(data, settings);
            var rows = data.OutputRows();
            var columns = data.OutputColumns().ToList();
            if (!data.GroundSchedule) columns.Insert(columns.Contains(0) ? 1 : 0, legendColumn);
            if (!data.GroundSchedule && data.Rows.Any(row => !string.IsNullOrWhiteSpace(row.Latin)))
                columns.Insert(columns.IndexOf(legendColumn) + (columns.Contains(1) ? 2 : 1), latinColumn);
            bool IsSize(int col) => data.GroundSchedule ? col == GroundColumns.Height || col == GroundColumns.Crown :
                col >= 2 && col <= 4;
            var sizeStart = columns.FindIndex(IsSize);
            var sizeCount = columns.Count(IsSize);
            var grouped = sizeCount > 1;
            var firstData = grouped ? 3 : 2;
            string Heading(int col) => col == legendColumn ? "图例" : col == latinColumn ? "拉丁名" : data.OutputHeader(col);
            string Value(int row, int col) => col == legendColumn ? "" : col == latinColumn ?
                (row < data.Rows.Count ? data.Rows[row].Latin : "") : rows[row][col];

            using (var ink = data.CreateColor())
            using (var measure = new MText { TextStyleId = textStyle, TextHeight = height, Width = 0 })
            {
                // Remove the old title and grouped headers before resizing or changing the visible columns.
                for (var r = 0; r < Math.Min(3, table.Rows.Count); r++)
                    for (var c = 0; c < table.Columns.Count; c++)
                        if (table.Cells[r, c].IsMerged == true)
                            table.UnmergeCells(table.Cells[r, c].GetMergeRange());
                if (table.Rows.Count > 0 && table.Columns.Count > 0)
                    table.DeleteContent(CellRange.Create(table, 0, 0, table.Rows.Count - 1, table.Columns.Count - 1));
                table.SetSize(rows.Count + firstData, columns.Count);
                table.IsTitleSuppressed = false;
                table.IsHeaderSuppressed = false;
                table.HorizontalCellMargin = height * 0.22;
                table.VerticalCellMargin = height * 0.08;
                table.SetRowHeight(rowHeight);
                table.Rows[0].Height = Math.Max(rowHeight, titleHeight * 1.45);
                for (int c = 0; c < columns.Count; c++)
                {
                    var col = columns[c];
                    var label = Heading(col);
                    double width = Measure(label);
                    if (col != legendColumn && !(data.GroundSchedule && col == 1))
                        foreach (var value in rows.Select((row, i) => Value(i, col)).Where(v => !string.IsNullOrEmpty(v)).Distinct())
                            width = Math.Max(width, Math.Min(Measure(value), height * (col == (data.GroundSchedule ? GroundColumns.Notes : 7) ? 38 : 25)));
                    table.Columns[c].Width = Math.Max(width + height * 0.8, height * 2.4);
                    bool size = IsSize(col);
                    if (grouped && !size) table.MergeCells(CellRange.Create(table, 1, c, 2, c));
                    SetCell(grouped && size ? 2 : 1, c, label, height);
                    for (int r = 0; r < rows.Count; r++)
                    {
                        SetCell(r + firstData, c, Value(r, col), height);
                        if (data.GroundSchedule && col == 1 && r < data.Rows.Count)
                            SetGroundLegend(table, r + firstData, c, data.Rows[r], settings);
                        if (col != legendColumn || r >= data.Rows.Count) continue;
                        var handle = data.Rows[r].Definition;
                        if (!long.TryParse(handle, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var raw) ||
                            !table.Database.TryGetObjectId(new Handle(raw), out var definition) || definition.IsErased ||
                            definition.ObjectClass.DxfName != "BLOCK_RECORD") continue;
                        var cell = table.Cells[r + firstData, c];
                        cell.BlockTableRecordId = ScheduleIcon(table, data.Rows[r], definition);
                        cell.Contents[0].IsAutoScale = true;
                    }
                }
                if (grouped)
                {
                    table.MergeCells(CellRange.Create(table, 1, sizeStart, 1, sizeStart + sizeCount - 1));
                    SetCell(1, sizeStart, "规格", height);
                }
                if (columns.Count > 1)
                {
                    var titleCells = CellRange.Create(table, 0, 0, 0, columns.Count - 1);
                    table.UnmergeCells(titleCells);
                    table.MergeCells(titleCells);
                }
                SetCell(0, 0, data.Title, titleHeight);
                table.GenerateLayout();
                table.RecomputeTableBlock(true);
                table.RecordGraphicsModified(true);
                data.WrittenScale = scale;
                data.WrittenHeaderRows = firstData;

                double Measure(string value)
                {
                    measure.Contents = EscapeText(value);
                    return measure.ActualWidth;
                }
                void SetCell(int row, int col, string value, double textHeight)
                {
                    var cell = table.Cells[row, col];
                    cell.TextString = EscapeText(value);
                    cell.TextHeight = textHeight;
                    cell.TextStyleId = textStyle;
                    cell.Alignment = CellAlignment.MiddleCenter;
                    cell.ContentColor = ink;
                }
            }
        }

        [CommandMethod("LANDCAD_EDITPOINTTABLE", CommandFlags.Modal)]
        public void EditPointTable() => Run((doc, db, ed) =>
        {
            var id = PointScheduleDoubleClick.Take(doc);
            if (id.IsNull) id = Pick(ed, "选择要编辑的乔灌统计表、地被面积表或物料表：", false, typeof(Table));
            if(EditMaterialSchedule(db,id)) return;
            if(!db.TileMode)throw new InvalidOperationException("请在布局中选择物料表，乔灌和地被统计表请在模型选项卡编辑。");
            DrawingItem spec;
            ProjectSettings settings;
            double[] heights;
            int? ink;
            using (var tx = db.TransactionManager.StartOpenCloseTransaction())
            {
                settings = Settings(db, tx);
                var table = (Table)tx.GetObject(id, OpenMode.ForRead);
                spec = Drawing.ReadItem(table, tx, settings);
                if (!IsEditableSchedule(spec)) throw new InvalidOperationException("请选择本插件生成的乔灌或地被面积统计表。");
                if (Drawing.IsLocked(table, tx)) throw new InvalidOperationException("统计表所在图层已锁定。");
                if (spec.PointSchedule == null)
                {
                    spec.PointSchedule = new PointScheduleData();
                    spec.PointSchedule.Rows = ReadPointSchedule(db, tx, Drawing.Model(db, tx), settings, spec, false);
                }
                GroundColumns.Apply(spec.PointSchedule, settings);
                if (!spec.PointSchedule.GroundSchedule && spec.PointSchedule.Rows.Any(row => row.Key != null && row.Sample == null))
                {
                    var current = ReadPointSchedule(db, tx, Drawing.Model(db, tx), settings, spec, false)
                        .ToDictionary(row => row.Key, StringComparer.OrdinalIgnoreCase);
                    foreach (var row in spec.PointSchedule.Rows)
                        if (row.Key != null && current.TryGetValue(row.Key, out var found))
                        {
                            row.Definition = found.Definition;
                            row.Sample = found.Sample;
                            row.Latin = found.Latin;
                        }
                }
                var scale = spec.PointSchedule.WrittenScale > 0 ? spec.PointSchedule.WrittenScale : settings.ActiveScale / settings.MillimetersPerUnit;
                var firstData = Math.Max(2, spec.PointSchedule.WrittenHeaderRows);
                var bodyHeight = table.Rows.Count > firstData ? table.Cells[firstData, 0].TextHeight ?? settings.ModelTableHeight : settings.ModelTableHeight;
                heights = new[] { bodyHeight, table.Cells[0, 0].TextHeight ?? bodyHeight * 1.2,
                    table.Rows.Count > firstData ? table.Rows[firstData].Height : bodyHeight * 1.75 }.Select(height => height / scale).ToArray();
                ink = spec.PointSchedule.TextColor;
                if (!ink.HasValue && table.Rows.Count > firstData)
                    using (var color = table.Cells[firstData, 0].ContentColor) if (color != null) ink = PointScheduleData.ColorValue(color);
            }
            using (var form = new PointScheduleForm(spec.PointSchedule, settings, heights, ink))
            {
                if (CadApp.ShowModalDialog(form) != System.Windows.Forms.DialogResult.OK) return;
                spec.PointSchedule = form.Result;
            }
            var updated = 0;
            var skipped = new List<string>();
            using (var tx = db.TransactionManager.StartTransaction())
            {
                var table = (Table)tx.GetObject(id, OpenMode.ForWrite);
                if (spec.PointSchedule.GroundSchedule &&
                    GroundColumns.Set(settings, spec.PointSchedule.Headers, spec.PointSchedule.VisibleColumns))
                {
                    Drawing.SaveSettings(db, tx, settings);
                    SyncGroundHeaders(db, tx, settings, id);
                }
                if (spec.PointSchedule.SyncPlantData)
                    updated = spec.PointSchedule.GroundSchedule
                        ? SyncGroundSchedule(db, tx, settings, spec.PointSchedule)
                        : SyncPointSchedulePlants(db, tx, settings, spec.PointSchedule, skipped);
                WritePointSchedule(table, spec.PointSchedule, settings, TableTextStyle(db, tx, settings));
                Drawing.SaveItem(table, spec, tx, settings);
                tx.Commit();
            }
            if (updated > 0)
            {
                if (!spec.PointSchedule.GroundSchedule) PlantPicker.RefreshOpen(doc);
                ed.WriteMessage("\n已同步 {0} 种苗木资料。", updated);
            }
            if (skipped.Count > 0) ed.WriteMessage("\n未同步到图块设置：" + string.Join("；", skipped) + "。");
        },modelOnly:false);

        internal static int SyncPointSchedulePlants(Database db, Transaction tx, ProjectSettings settings, PointScheduleData data,
            List<string> skipped)
        {
            var fields = new[] { 0, 1, 2, 3, 5, 6 };
            var changes = data.Rows.Where(row => row.Key != null && fields.Any(col => row.Overrides?[col] != null)).ToList();
            if (changes.Count == 0) return 0;
            var model = Drawing.Model(db, tx);
            var blockClass = RXObject.GetClass(typeof(BlockReference));
            var blocks = model.Cast<ObjectId>().Where(id => !id.IsErased && id.ObjectClass == blockClass)
                .Select(id => (BlockReference)tx.GetObject(id, OpenMode.ForRead)).ToArray();
            var records = blocks.Select(block => new { Block = block, Item = Drawing.ReadItem(block, tx, settings) })
                .Where(record => record.Item?.Role == Drawing.Point && record.Item.Code != null)
                .ToLookup(record => record.Item.Code, StringComparer.OrdinalIgnoreCase);
            var definitions = blocks.ToLookup(block => EffectiveDefinition(block).Handle.ToString(), StringComparer.OrdinalIgnoreCase);
            var updated = 0;
            var catalogChanged = false;
            foreach (var row in changes)
            {
                var legend = settings.Legends.FirstOrDefault(plant => string.Equals(plant.Code, row.Key, StringComparison.OrdinalIgnoreCase));
                var references = records[row.Key].ToArray();
                if (legend == null && references.Length == 0 && row.Key.StartsWith("YIDA-", StringComparison.OrdinalIgnoreCase))
                {
                    var definition = row.Key.Substring(5);
                    var sample = definitions[definition].FirstOrDefault();
                    if (sample != null && !settings.Legends.Any(plant =>
                        string.Equals(plant.Definition, definition, StringComparison.OrdinalIgnoreCase)))
                    {
                        legend = YidaPlant.Read((BlockTableRecord)tx.GetObject(EffectiveDefinition(sample), OpenMode.ForRead));
                        if (legend != null)
                        {
                            if (Drawing.IsLocked(sample, tx))
                            {
                                skipped.Add(row.At(0) + "（图层已锁）");
                                continue;
                            }
                            legend.Code = row.Key;
                            legend.Definition = definition;
                            var transform = sample.ScaleFactors;
                            legend.X = transform.X;
                            legend.Y = transform.Y;
                            legend.Z = transform.Z;
                            legend.Rotation = sample.Rotation;
                            legend.ExtractOrder = sample.Handle.Value;
                            legend.SourceSpan = legend.MeasureSpan(EffectiveDefinition(sample));
                        }
                    }
                }
                if (legend == null && references.Length == 0)
                {
                    skipped.Add(row.At(0) + "（找不到原苗木）");
                    continue;
                }
                if (legend?.Locked == true || references.Any(record => Drawing.IsLocked(record.Block, tx)))
                {
                    skipped.Add(row.At(0) + "（图例或图层已锁）");
                    continue;
                }
                if (row.Overrides[PointScheduleRow.Unit] != null && string.IsNullOrWhiteSpace(row.At(PointScheduleRow.Unit)))
                {
                    skipped.Add(row.At(0) + "（单位为空）");
                    continue;
                }
                var overrides = row.Overrides;
                if (legend != null)
                {
                    legend.Name = overrides[0] ?? legend.Name;
                    legend.Diameter = overrides[1] ?? legend.Diameter;
                    legend.Height = overrides[2] ?? legend.Height;
                    legend.Crown = overrides[3] ?? legend.Crown;
                    legend.Unit = overrides[5] ?? legend.Unit;
                    legend.Notes = overrides[6] ?? legend.Notes;
                    if (!settings.Legends.Contains(legend)) settings.Legends.Add(legend);
                    catalogChanged = true;
                }
                foreach (var record in references)
                {
                    var item = record.Item;
                    item.Name = overrides[0] ?? item.Name;
                    item.Unit = overrides[5] ?? item.Unit;
                    item.Notes = overrides[6] ?? item.Notes;
                    if (overrides.Skip(1).Take(3).Any(value => value != null))
                        item.Specification = legend?.Item().Specification ?? UpdatedScheduleSpec(item.Specification, overrides);
                    Drawing.SaveItem(record.Block, item, tx, settings);
                }
                foreach (var col in fields)
                {
                    if (overrides[col] == null) continue;
                    row.Values[col] = overrides[col];
                    overrides[col] = null;
                }
                updated++;
            }
            if (catalogChanged) Drawing.SaveSettings(db, tx, settings);
            return updated;

            ObjectId EffectiveDefinition(BlockReference block) =>
                block.IsDynamicBlock ? block.DynamicBlockTableRecord : block.BlockTableRecord;
        }

        private static string UpdatedScheduleSpec(string old, string[] changes)
        {
            var fields = (old ?? "").Split(new[] { '，' }, StringSplitOptions.RemoveEmptyEntries).ToList();
            var names = new[] { "胸/地径", "高", "冠幅" };
            for (var i = 0; i < names.Length; i++)
            {
                var edited = changes[i + 1];
                if (edited == null) continue;
                var name = names[i];
                fields.RemoveAll(field => field.StartsWith(name, StringComparison.Ordinal) && field.EndsWith("cm", StringComparison.OrdinalIgnoreCase));
                if (edited.Length > 0) fields.Add(name + edited + "cm");
            }
            return string.Join("，", fields);
        }

        internal static bool IsEditableSchedule(DrawingItem item) => IsMaterialSchedule(item) || IsPointSchedule(item) ||
            (item?.Role == Drawing.Table && item.Category == "Area" && item.PointSchedule?.GroundSchedule == true);

        internal static bool IsPointSchedule(DrawingItem item) => item?.Role == Drawing.Table && item.Category == "Point";
    }
}
