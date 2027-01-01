using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace CadPlugins.LandscapeCad
{
    internal sealed class PointScheduleForm : Form
    {
        private readonly DataGridView grid = new DataGridView();
        private readonly TextBox title = new TextBox { Width = 180, MaxLength = 100 };
        private readonly NumericUpDown textHeight = HeightBox();
        private readonly NumericUpDown rowHeight = HeightBox();
        private readonly NumericUpDown titleHeight = HeightBox();
        private readonly CheckBox total = new CheckBox { Text = "按单位合计", AutoSize = true };
        private readonly CheckBox syncPlants = new CheckBox { Text = "保存时同步到图块设置", AutoSize = true };
        private readonly ComboBox order = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 100 };
        private readonly ComboBox direction = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 64 };
        private readonly PointScheduleData schedule;
        private readonly ProjectSettings settings;
        private readonly List<string> hidden;
        private readonly string[] headers;
        private readonly bool[] visible;
        private readonly decimal[] displayedHeights;
        private int? ink;
        private bool updatingOrder;
        internal PointScheduleData Result { get; private set; }

        internal PointScheduleForm(PointScheduleData schedule, ProjectSettings settings, double[] heights, int? ink)
        {
            this.schedule = schedule;
            this.settings = settings;
            this.ink = ink;
            GroundColumns.Apply(schedule, settings);
            headers = Enumerable.Range(0, schedule.ColumnCount).Select(schedule.Header).ToArray();
            visible = headers.Select((header, index) => schedule.VisibleColumns?[index] != false).ToArray();
            hidden = new List<string>(schedule.Hidden);
            Text = schedule.GroundSchedule ? "灌木地被面积表 · 编辑数据" : "乔灌统计表 · 编辑数据";
            if (schedule.GroundSchedule) syncPlants.Text = "保存时同步到地被设置";
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(schedule.GroundSchedule ? 1120 : 990, 480);
            MinimumSize = new Size(760, 340);
            ShowInTaskbar = false;
            AutoScaleMode = AutoScaleMode.Dpi;

            grid.Dock = DockStyle.Fill;
            grid.AllowUserToAddRows = false;
            grid.AllowUserToDeleteRows = false;
            grid.AllowUserToResizeRows = false;
            grid.MultiSelect = true;
            grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            grid.EditMode = DataGridViewEditMode.EditOnKeystrokeOrF2;
            grid.RowHeadersVisible = false;
            grid.BackgroundColor = SystemColors.Window;
            grid.AlternatingRowsDefaultCellStyle.BackColor = schedule.GroundSchedule
                ? Color.FromArgb(255, 255, 209) : Color.FromArgb(243, 246, 248);
            grid.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter;
            grid.ColumnHeadersDefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter;
            grid.DefaultCellStyle.SelectionBackColor = Color.FromArgb(213, 229, 243);
            grid.DefaultCellStyle.SelectionForeColor = SystemColors.WindowText;
            grid.CellDoubleClick += (sender, args) =>
            {
                if (args.RowIndex >= 0 && args.ColumnIndex > 0) grid.BeginEdit(true);
            };
            var widths = schedule.GroundSchedule ? new[] { 45, 72, 130, 150, 88, 88, 92, 82, 55, 75, 165 } : new[] { 46, 147, 118, 95, 95, 65, 58, 185 };
            for (var i = 0; i < headers.Length; i++)
            {
                grid.Columns.Add(new DataGridViewTextBoxColumn
                {
                    HeaderText = headers[i], Width = widths[i], ReadOnly = i == 0,
                    SortMode = DataGridViewColumnSortMode.NotSortable, MinimumWidth = 40,
                    AutoSizeMode = i == widths.Length - 1 ? DataGridViewAutoSizeColumnMode.Fill : DataGridViewAutoSizeColumnMode.None
                });
            }
            foreach (var row in schedule.Rows) AddRow(row);
            grid.ClearSelection();

            var heading = Toolbar();
            heading.Controls.Add(Caption("表名"));
            title.Text = schedule.Title;
            heading.Controls.Add(title);
            heading.Controls.Add(Caption("双击编辑，Ctrl 或 Shift 多选，拖动序号排序"));

            var actions = Toolbar();
            actions.Controls.Add(Button("快速报表", (s, e) => Export()));
            actions.Controls.Add(Button("列头设置", (s, e) => EditHeaders()));
            actions.Controls.Add(Button("增加", (s, e) =>
            {
                if (!grid.EndEdit()) return;
                var index = AddRow(new PointScheduleRow { Values = schedule.GroundSchedule
                    ? GroundColumns.Values(new GroundPlant(), null, settings.GroundAreaPrecision) : new[] { "", "", "", "", "1", "株", "" } });
                grid.CurrentCell = grid.Rows[index].Cells[schedule.NameIndex + 1];
                grid.BeginEdit(true);
            }));
            actions.Controls.Add(Button("删除", (s, e) => DeleteSelected()));
            actions.Controls.Add(Button("上移", (s, e) => MoveRows(-1)));
            actions.Controls.Add(Button("下移", (s, e) => MoveRows(1)));
            if (schedule.GroundSchedule)
                actions.Controls.Add(Button("导入属性", (s,e) => ImportGroundAttributes()));
            actions.Controls.Add(Caption("排序"));
            order.Items.AddRange(schedule.GroundSchedule
                ? new object[] { "手动", "地被设置顺序", "名称", "高度", "冠幅", "面积" }
                : new object[] { "手动", "图块设置顺序", "名称", "胸径", "高度", "冠幅", "数量" });
            order.SelectedItem = schedule.SortOrder;
            if (order.SelectedIndex < 0) order.SelectedIndex = 0;
            direction.Items.AddRange(new object[] { "降序", "升序" });
            direction.SelectedIndex = schedule.SortDescending ? 0 : 1;
            direction.Enabled = order.SelectedIndex >= 2;
            order.SelectedIndexChanged += (s, e) => SortGrid();
            direction.SelectedIndexChanged += (s, e) => SortGrid();
            actions.Controls.Add(order);
            actions.Controls.Add(direction);
            total.Checked = schedule.Total;
            actions.Controls.Add(total);
            syncPlants.Checked = schedule.SyncPlantData;
            actions.Controls.Add(syncPlants);

            var dimensions = Toolbar();
            dimensions.Controls.Add(Caption("字高"));
            dimensions.Controls.Add(textHeight);
            dimensions.Controls.Add(Caption("标题字高"));
            dimensions.Controls.Add(titleHeight);
            dimensions.Controls.Add(Caption("行高"));
            dimensions.Controls.Add(rowHeight);
            dimensions.Controls.Add(Caption("mm"));
            dimensions.Controls.Add(Caption("文字颜色"));
            var color = Button(ColorLabel(), (s, e) => ChooseColor((Button)s));
            dimensions.Controls.Add(color);
            displayedHeights = heights.Select(ClampHeight).ToArray();
            textHeight.Value = displayedHeights[0];
            titleHeight.Value = displayedHeights[1];
            rowHeight.Value = displayedHeights[2];

            var buttons = Toolbar();
            buttons.FlowDirection = FlowDirection.RightToLeft;
            var cancel = Button("取消", (s, e) => { DialogResult = DialogResult.Cancel; });
            var save = Button("确定", (s, e) => SaveGrid());
            buttons.Controls.Add(cancel);
            buttons.Controls.Add(save);
            CancelButton = cancel;
            AcceptButton = save;
            EnableRowDrag();

            var footer = new TableLayoutPanel
            {
                Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = Padding.Empty
            };
            footer.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            footer.Controls.Add(dimensions, 0, 0);
            footer.Controls.Add(buttons, 1, 0);
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Padding = new Padding(6) };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.Controls.Add(heading, 0, 0);
            layout.Controls.Add(grid, 0, 1);
            layout.Controls.Add(actions, 0, 2);
            layout.Controls.Add(footer, 0, 3);
            Controls.Add(layout);
            Load += (sender, args) =>
            {
                var needed = Math.Max(actions.PreferredSize.Width, dimensions.PreferredSize.Width + buttons.PreferredSize.Width);
                MinimumSize = new Size(Math.Max(MinimumSize.Width, SizeFromClientSize(new Size(needed + layout.Padding.Horizontal, 0)).Width), MinimumSize.Height);
            };
        }

        private static FlowLayoutPanel Toolbar() => new FlowLayoutPanel
        {
            Dock = DockStyle.Fill, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = false, Margin = Padding.Empty
        };

        private static NumericUpDown HeightBox() =>
            new NumericUpDown { Width = 65, Minimum = 0.001m, Maximum = 10000, DecimalPlaces = 3, Increment = 0.1m };

        private static decimal ClampHeight(double height) =>
            Math.Round((decimal)Math.Max(0.001, Math.Min(10000, height)), 3);

        private string ColorLabel()
        {
            using (var color = new PointScheduleData { TextColor = ink }.CreateColor())
            {
                if (color.IsByBlock) return "ByBlock";
                if (color.IsByLayer) return "ByLayer";
                return color.ColorMethod == Autodesk.AutoCAD.Colors.ColorMethod.ByAci
                    ? "索引色 " + color.ColorIndex
                    : string.Format("#{0:X2}{1:X2}{2:X2}", color.Red, color.Green, color.Blue);
            }
        }

        private void ChooseColor(Button button)
        {
            using (var current = new PointScheduleData { TextColor = ink }.CreateColor())
            {
                var dialog = new Autodesk.AutoCAD.Windows.ColorDialog { IncludeByBlockByLayer = true, Color = current };
                if (dialog.ShowDialog() != DialogResult.OK) return;
                using (var color = dialog.Color) ink = PointScheduleData.ColorValue(color);
            }
            button.Text = ColorLabel();
        }

        private void EditHeaders()
        {
            using (var dialog = new PointScheduleHeadersForm(headers, visible, schedule.GroundSchedule ? GroundColumns.Headers : null))
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                for (var col = 0; col < headers.Length; col++) grid.Columns[col].HeaderText = headers[col];
            }
        }

        private void ImportGroundAttributes()
        {
            if (!grid.EndEdit()) return;
            var selected = grid.SelectedRows.Count == 0 ? grid.Rows.Cast<DataGridViewRow>() : grid.SelectedRows.Cast<DataGridViewRow>();
            int found = 0;
            foreach (var row in selected)
            {
                var values = ReadValues(row);
                var plant = settings.GroundPlants.FirstOrDefault(p => string.Equals(p.Name, values[1], StringComparison.OrdinalIgnoreCase));
                if (plant == null) continue;
                row.Cells[1].Value = plant.Fill ? plant.Pattern : "";
                row.Cells[GroundColumns.Latin].Value = plant.Latin;
                row.Cells[GroundColumns.Height].Value = plant.Height;
                row.Cells[GroundColumns.Crown].Value = plant.Crown;
                row.Cells[GroundColumns.Notes].Value = plant.Notes;
                found++;
                if (schedule.GroundSchedule && ((PointScheduleRow)row.Tag).IsLength) continue;
                row.Cells[GroundColumns.Density].Value = plant.Density > 0 ? plant.Density.ToString("0.###") : "";
                if (double.TryParse(values[schedule.AmountIndex], out var area) && area >= 0)
                    row.Cells[GroundColumns.Count].Value = plant.Density > 0 ? RegionGeometry.Plants(area, plant.Density).ToString("0") : "";
            }
            if (found == 0) MessageBox.Show(this, "地被设置中未找到同名植物。", Text);
        }

        private void SortGrid()
        {
            direction.Enabled = order.SelectedIndex >= 2;
            if (updatingOrder || order.SelectedIndex == 0 || !grid.EndEdit()) return;
            var records = grid.Rows.Cast<DataGridViewRow>().ToList();
            var rows = records.Select(row => new PointScheduleRow
            {
                Key = ((PointScheduleRow)row.Tag).Key,
                Values = ReadValues(row)
            }).ToList();
            var byRow = rows.Select((row, index) => new { row, record = records[index] })
                .ToDictionary(pair => pair.row, pair => pair.record);
            var sorting = new PointScheduleData { GroundSchedule = schedule.GroundSchedule, Rows = rows, SortOrder = (string)order.SelectedItem, SortDescending = direction.SelectedIndex == 0 };
            sorting.Sort(settings);
            grid.Rows.Clear();
            foreach (var row in sorting.Rows) grid.Rows.Add(byRow[row]);
            Renumber();
        }

        private void MarkManual()
        {
            updatingOrder = true;
            order.SelectedIndex = 0;
            updatingOrder = false;
        }

        private static Label Caption(string text) =>
            new Label { Text = text, AutoSize = true, Margin = new Padding(4, 7, 4, 3) };

        private static Button Button(string text, EventHandler click)
        {
            var button = new Button
            {
                Text = text, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Padding = new Padding(4, 0, 4, 0), MinimumSize = new Size(44, 23)
            };
            button.Click += click;
            return button;
        }

        private int AddRow(PointScheduleRow row)
        {
            var cells = new object[grid.Columns.Count];
            cells[0] = grid.Rows.Count + 1;
            for (var col = 1; col < cells.Length; col++) cells[col] = row.At(col - 1);
            var index = grid.Rows.Add(cells);
            grid.Rows[index].Tag = row;
            if (schedule.GroundSchedule && row.IsLength)
                foreach (var col in new[] { GroundColumns.Density, GroundColumns.Count, GroundColumns.Unit })
                    grid.Rows[index].Cells[col].ReadOnly = true;
            return index;
        }

        private void Renumber()
        {
            foreach (DataGridViewRow row in grid.Rows) row.Cells[0].Value = row.Index + 1;
        }

        private void DeleteSelected()
        {
            if (!grid.EndEdit()) return;
            foreach (var row in grid.SelectedRows.Cast<DataGridViewRow>().ToArray())
            {
                var source = (PointScheduleRow)row.Tag;
                if (source.Key != null) hidden.Add(source.Key);
                grid.Rows.Remove(row);
            }
            Renumber();
        }

        private void MoveRows(int direction)
        {
            if (!grid.EndEdit()) return;
            var selected = grid.SelectedRows.Cast<DataGridViewRow>().OrderBy(row => direction == -1 ? row.Index : -row.Index).ToArray();
            foreach (var row in selected)
            {
                var next = row.Index + direction;
                if (next < 0 || next >= grid.RowCount || grid.Rows[next].Selected) continue;
                grid.Rows.Remove(row);
                grid.Rows.Insert(next, row);
                row.Selected = true;
                MarkManual();
            }
            Renumber();
        }

        private void EnableRowDrag()
        {
            Point start = Point.Empty;
            DataGridViewRow[] moving = null;
            grid.AllowDrop = true;
            grid.MouseDown += (sender, args) =>
            {
                moving = null;
                var hit = grid.HitTest(args.X, args.Y);
                if (args.Button != MouseButtons.Left || hit.RowIndex < 0 || hit.ColumnIndex != 0) return;
                start = args.Location;
                var row = grid.Rows[hit.RowIndex];
                moving = row.Selected ? grid.SelectedRows.Cast<DataGridViewRow>().OrderBy(item => item.Index).ToArray() : new[] { row };
            };
            grid.MouseMove += (sender, args) =>
            {
                if (moving == null || args.Button != MouseButtons.Left) return;
                var size = SystemInformation.DragSize;
                if (Math.Abs(args.X - start.X) < size.Width / 2 && Math.Abs(args.Y - start.Y) < size.Height / 2) return;
                var rows = moving;
                moving = null;
                if (grid.EndEdit()) grid.DoDragDrop(rows, DragDropEffects.Move);
            };
            grid.DragOver += (sender, args) =>
            {
                var point = grid.PointToClient(new Point(args.X, args.Y));
                if (args.Data.GetDataPresent(typeof(DataGridViewRow[])) && grid.HitTest(point.X, point.Y).RowIndex >= 0)
                    args.Effect = DragDropEffects.Move;
                else args.Effect = DragDropEffects.None;
            };
            grid.DragDrop += (sender, args) =>
            {
                var point = grid.PointToClient(new Point(args.X, args.Y));
                var hit = grid.HitTest(point.X, point.Y);
                var rows = args.Data.GetData(typeof(DataGridViewRow[])) as DataGridViewRow[];
                if (hit.RowIndex < 0 || rows == null || rows.Any(row => row.DataGridView != grid || row.Index == hit.RowIndex)) return;
                var target = grid.Rows[hit.RowIndex];
                var insertAfter = point.Y >= grid.GetRowDisplayRectangle(hit.RowIndex, false).Top + target.Height / 2;
                foreach (var row in rows) grid.Rows.Remove(row);
                var index = target.Index + (insertAfter ? 1 : 0);
                grid.ClearSelection();
                foreach (var row in rows)
                {
                    grid.Rows.Insert(index++, row);
                    row.Selected = true;
                }
                MarkManual();
                Renumber();
            };
        }

        private void SaveGrid()
        {
            Result = Draft();
            if (Result == null) return;
            DialogResult = DialogResult.OK;
        }

        private void Export()
        {
            var draft = Draft();
            if (draft == null) return;
            try { PointScheduleExcel.Open(draft); }
            catch (Exception error)
            {
                MessageBox.Show(this, error.Message, "快速报表", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private static string[] ReadValues(DataGridViewRow row) =>
            row.Cells.Cast<DataGridViewCell>().Skip(1).Select(cell => Convert.ToString(cell.Value).Trim()).ToArray();

        private PointScheduleData Draft()
        {
            if (!grid.EndEdit()) return null;
            if (string.IsNullOrWhiteSpace(title.Text))
            {
                MessageBox.Show(this, "请输入表名。", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return null;
            }
            var rows = new List<PointScheduleRow>();
            foreach (DataGridViewRow row in grid.Rows)
            {
                var source = (PointScheduleRow)row.Tag;
                var values = ReadValues(row);
                var amount = values[schedule.AmountIndex];
                var valid = decimal.TryParse(amount, out var quantity) && quantity >= 0;
                valid = schedule.GroundSchedule ? valid || amount.Length == 0 :
                    valid && quantity <= int.MaxValue && decimal.Truncate(quantity) == quantity;
                if (values[schedule.NameIndex].Length == 0 || !valid)
                {
                    grid.CurrentCell = row.Cells[values[schedule.NameIndex].Length == 0 ? schedule.NameIndex + 1 : schedule.AmountIndex + 1];
                    var hint = schedule.GroundSchedule ? "请填写名称，面积可留空或填非负数。" : "需要填写名称和非负整数数量。";
                    MessageBox.Show(this, "第 " + (row.Index + 1) + " 行" + hint, Text,
                        MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return null;
                }
                if (schedule.GroundSchedule)
                {
                    foreach (var col in new[] { GroundColumns.Density, GroundColumns.Count })
                    {
                        var value = values[col - 1];
                        if (value.Length == 0 || decimal.TryParse(value, out var n) && n >= 0 &&
                            (col != GroundColumns.Count || decimal.Truncate(n) == n)) continue;
                        grid.CurrentCell = row.Cells[col];
                        MessageBox.Show(this, "密度须为非负数，数量须为非负整数，也可留空。", Text);
                        return null;
                    }
                }
                if (source.Key == null) rows.Add(new PointScheduleRow { Values = values });
                else
                {
                    var overrides = values.Select((value, index) => value == (source.Values[index] ?? "") ? null : value).ToArray();
                    rows.Add(new PointScheduleRow { Key = source.Key, Definition = source.Definition, Sample = source.Sample, Latin = source.Latin, Ground = source.Ground,
                        Values = source.Values, Overrides = overrides });
                }
            }
            var draft = new PointScheduleData
            {
                GroundSchedule = schedule.GroundSchedule, IncludeNameOnly = schedule.IncludeNameOnly,
                Scope = schedule.Scope, Category = schedule.Category, Title = title.Text.Trim(), Rows = rows,
                Hidden = hidden, Total = total.Checked, TextColor = ink, SyncPlantData = syncPlants.Checked,
                TextHeight = Height(textHeight, 0, schedule.TextHeight),
                TitleHeight = Height(titleHeight, 1, schedule.TitleHeight),
                RowHeight = Height(rowHeight, 2, schedule.RowHeight),
                Headers = headers, VisibleColumns = visible, SortOrder = (string)order.SelectedItem,
                SortDescending = direction.SelectedIndex == 0
            };
            draft.Sort(settings);
            return draft;

            double Height(NumericUpDown control, int position, double original) =>
                control.Value == displayedHeights[position] ? original : (double)control.Value;
        }
    }
}
