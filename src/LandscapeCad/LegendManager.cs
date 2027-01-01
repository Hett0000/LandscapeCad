using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using Square = Autodesk.AutoCAD.DatabaseServices.BlockTableRecord;

namespace CadPlugins.LandscapeCad
{
    internal sealed class LegendManager : Form
    {
        private readonly List<PlantLegend> rows;
        private readonly Square[] blocks;
        private readonly DataGridView grid = new DataGridView();
        private readonly TextBox search = new TextBox();
        private readonly ComboBox shape = Choice("全部形态", "乔木", "灌木", "球形", "藤本", "草本", "未分类");
        private readonly ComboBox foliage = Choice("全部类别", "常绿", "落叶");
        private readonly ComboBox order = Choice(PlantLegend.DefaultSort, PlantLegend.ManualSort, "胸径", "冠幅", "图面提取", "文件导入");
        private readonly ComboBox elevation = Choice("无立面图例");
        private readonly PictureBox plan = Picture(), side = Picture();
        private readonly List<PlantLegend> defaults;
        private readonly ISet<string> selectedDefinitions;
        private readonly Stack<(PlantLegend Row, Action Restore)> history = new Stack<(PlantLegend, Action)>();
        private const string ColumnSettings = @"Software\LandscapeCad\LegendManager\ColumnWidths";
        private Action finishCellEdit;
        private bool columnsChanged;
        private bool refreshing;
        private readonly Bitmap lockedIcon = LockIcon(true), openIcon = LockIcon(false);
        private static Bitmap LockIcon(bool locked)
        {
            var icon = new Bitmap(18,18);
            using (var g = Graphics.FromImage(icon))
            using (var pen = new Pen(locked ? Color.DarkSlateGray : Color.SeaGreen, 2))
            {
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                int x = locked ? 5 : 9;
                g.DrawArc(pen,x,2,7,8,180,180);
                g.DrawLine(pen,x,6,x,9);
                if (locked) g.DrawLine(pen,x+7,6,x+7,9);
                using (var brush = new SolidBrush(pen.Color)) g.FillRectangle(brush,3,8,12,8);
                g.FillEllipse(Brushes.White,8,10,2,3);
            }
            return icon;
        }
        internal Action ValidateRows;
        internal string Order => order.Text;
        private PlantLegend Current => grid.CurrentRow?.DataBoundItem as PlantLegend;

        internal static ComboBox Choice(params string[] values)
        {
            var box = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 90 };
            box.Items.AddRange(values);
            if (values.Length > 0) box.SelectedIndex = 0;
            return box;
        }
        internal static PictureBox Picture() => new PictureBox { Dock = DockStyle.Fill, BackColor = Color.FromArgb(38,48,43), SizeMode = PictureBoxSizeMode.Zoom };
        internal LegendManager(List<PlantLegend> entries, Square[] definitions, PlantLegend first, string mode,
            ISet<string> selectedDefinitions, ISet<string> usedCodes)
        {
            rows = entries;
            defaults = rows.OrderBy(r => r.DefaultOrder).ToList();
            blocks = definitions;
            this.selectedDefinitions = selectedDefinitions;
            Text = "植物图块管理器";
            ClientSize = new Size(1160, 510);
            MinimumSize = new Size(760, 380);
            StartPosition = FormStartPosition.CenterParent;
            ManagerGrid.Configure(grid, false);
            grid.Columns.Add(new DataGridViewImageColumn { Name = "Lock", HeaderText = "", Width = 28,
                ReadOnly = true, Resizable = DataGridViewTriState.False, ImageLayout = DataGridViewImageCellLayout.Normal,
                SortMode = DataGridViewColumnSortMode.NotSortable });
            InstallRowDrag();
            void Column(string label, string prop, int width, params string[] options)
            {
                DataGridViewColumn column = new DataGridViewTextBoxColumn();
                if (options.Length != 0)
                {
                    var choice = new DataGridViewComboBoxColumn { DisplayStyle = DataGridViewComboBoxDisplayStyle.Nothing };
                    choice.Items.AddRange(options);
                    column = choice;
                }
                column.Name = column.DataPropertyName = prop;
                column.HeaderText = label;
                column.Width = width;
                column.SortMode = DataGridViewColumnSortMode.NotSortable;
                grid.Columns.Add(column);
            }
            Column("原块名", "BlockName", 110);
            grid.Columns["BlockName"].ReadOnly = true;
            Column("新块名 / 苗木名", "Name", 128);
            Column("形态", "Form", 65, "乔木", "灌木", "球形", "藤本", "草本", "未分类");
            Column("类别", "Foliage", 65, "常绿", "落叶", "未分类");
            Column("拉丁名", "Latin", 110);
            Column("胸/地径(cm)", "Diameter", 90);
            Column("高度(cm)", "Height", 76);
            Column("冠幅(cm)", "Crown", 76);
            Column("单位", "Unit", 48);
            Column("备注", "Notes", 175);
            foreach (var flag in new[] { ("针叶", "Conifer"), ("骨干", "FrameworkTree"), ("色叶", "ColoredFoliage") })
                grid.Columns.Add(new DataGridViewCheckBoxColumn { HeaderText = flag.Item1, Name = flag.Item2,
                    DataPropertyName = flag.Item2, Width = 44, SortMode = DataGridViewColumnSortMode.NotSortable });
            ManagerGrid.ColumnWidths(grid, ColumnSettings, false);
            grid.ColumnWidthChanged += (s,e) => columnsChanged = true;
            grid.CellBeginEdit += (s,e) =>
            {
                finishCellEdit = null;
                var row = (PlantLegend)grid.Rows[e.RowIndex].DataBoundItem;
                if (row.Locked) { e.Cancel = true; return; }
                var property = TypeDescriptor.GetProperties(row)[grid.Columns[e.ColumnIndex].DataPropertyName];
                var previous = property.GetValue(row);
                finishCellEdit = () =>
                {
                    if (!Equals(previous, property.GetValue(row))) history.Push((row, () => property.SetValue(row, previous)));
                };
            };
            grid.CellEndEdit += (s,e) => { finishCellEdit?.Invoke(); finishCellEdit = null; };
            grid.CurrentCellDirtyStateChanged += (s,e) => { if (grid.IsCurrentCellDirty && (grid.CurrentCell is DataGridViewComboBoxCell || grid.CurrentCell is DataGridViewCheckBoxCell)) grid.CommitEdit(DataGridViewDataErrorContexts.Commit); };
            grid.CellClick += (s,e) => {
                if (e.RowIndex < 0 || e.ColumnIndex < 0) return;
                var row = (PlantLegend)grid.Rows[e.RowIndex].DataBoundItem;
                if (grid.Columns[e.ColumnIndex].Name == "Lock")
                {
                    var previous = row.Locked;
                    history.Push((row, () => row.Locked = previous));
                    row.Locked = !row.Locked;
                    grid.InvalidateRow(e.RowIndex);
                    elevation.Enabled = !row.Locked;
                    return;
                }
                if (grid.Columns[e.ColumnIndex].ReadOnly || row.Locked) return;
                grid.BeginEdit(true);
                if (grid.EditingControl is ComboBox c) c.DroppedDown = true;
            };
            grid.CellFormatting += (s,e) => {
                if (e.RowIndex < 0 || !(grid.Rows[e.RowIndex].DataBoundItem is PlantLegend r)) return;
                if (grid.Columns[e.ColumnIndex].Name == "Lock")
                { e.Value = r.Locked ? lockedIcon : openIcon; e.FormattingApplied = true; }
                if (r.Locked) e.CellStyle.ForeColor = e.CellStyle.SelectionForeColor = Color.DimGray;
            };
            grid.CurrentCellChanged += (s,e) => { if (!refreshing) Preview(); };
            elevation.Items.AddRange(blocks.Select(b => b.Name).ToArray());
            elevation.SelectionChangeCommitted += (s,e) => {
                var row = Current;
                if (row == null || row.Locked) return;
                var previous = row.ElevationDefinition;
                var selected = elevation.SelectedIndex > 0 ? blocks[elevation.SelectedIndex-1].Handle.ToString() : null;
                if (selected == previous) return;
                history.Push((row, () => row.ElevationDefinition = previous));
                row.ElevationDefinition = selected;
                Preview();
            };
            var views = new TableLayoutPanel { Dock = DockStyle.Left, Width = 175, ColumnCount = 1, RowCount = 4, Padding = new Padding(5) };
            views.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            foreach (var size in new[] { -22, 50, -28, 50 }) views.RowStyles.Add(size < 0 ? new RowStyle(SizeType.Absolute,-size) : new RowStyle(SizeType.Percent,size));
            views.Controls.Add(new Label { Text = "平面图例", Dock = DockStyle.Fill },0,0);
            views.Controls.Add(plan,0,1);
            elevation.Dock = DockStyle.Fill;
            views.Controls.Add(elevation,0,2);
            views.Controls.Add(side,0,3);

            var filters = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 35, Padding = new Padding(3) };
            filters.Controls.Add(new Label { Text = "查找", AutoSize = true });
            filters.Controls.Add(search);
            filters.Controls.Add(shape);
            filters.Controls.Add(foliage);
            filters.Controls.Add(new Label { Text = "苗木表顺序", AutoSize = true });
            filters.Controls.Add(order);
            var footer = new Panel { Dock = DockStyle.Bottom, Height = 40, Padding = new Padding(4) };
            var tools = new FlowLayoutPanel { Dock = DockStyle.Fill };
            var actions = new FlowLayoutPanel { Dock = DockStyle.Right, Width = 175, WrapContents = false };
            footer.Controls.Add(tools);
            footer.Controls.Add(actions);
            Button AddButton(Control parent, string text, Action click)
            {
                var button = new Button { Text = text, AutoSize = true };
                button.Click += (s,e) => { if (grid.EndEdit()) click(); };
                parent.Controls.Add(button);
                return button;
            }
            AddButton(tools, "复制", () => {
                var r = Current;
                if (r == null) return;
                var copy = r.Copy();
                copy.Locked = false;
                copy.Name += " 副本";
                copy.Code = PlantLegend.AvailableCode(r.Code, rows, usedCodes, true);
                rows.Add(copy); defaults.Add(copy);
                history.Push((r, () => { rows.Remove(copy); defaults.Remove(copy); }));
                Bind(copy);
            });
            AddButton(tools, "删除", () =>
            {
                var row = Current;
                if (row == null || row.Locked) return;
                var rowIndex = rows.IndexOf(row);
                var orderIndex = defaults.IndexOf(row);
                history.Push((row, () => { rows.Insert(rowIndex, row); defaults.Insert(orderIndex, row); }));
                rows.RemoveAt(rowIndex);
                defaults.RemoveAt(orderIndex);
                Bind();
            });
            AddButton(tools, "导入顺序…", LoadOrder);
            AcceptButton = AddButton(actions, "确定", () => {
                try
                {
                    ValidateRows();
                    for (int i = 0; i < defaults.Count; i++) defaults[i].DefaultOrder = i;
                    var ordered = Sorted().ToList();
                    rows.Clear(); rows.AddRange(ordered);
                    DialogResult = DialogResult.OK;
                }
                catch (InvalidOperationException error) { MessageBox.Show(this,error.Message,"检查图例"); }
            });
            CancelButton = AddButton(actions, "取消", () => DialogResult = DialogResult.Cancel);
            Controls.Add(grid); Controls.Add(views); Controls.Add(filters); Controls.Add(footer);
            var savedOrder = PlantLegend.SortMode(mode);
            order.SelectedItem = order.Items.Contains(savedOrder) ? savedOrder : PlantLegend.DefaultSort;
            search.TextChanged += (s,e) => Bind();
            shape.SelectionChangeCommitted += (s,e) => Bind();
            foliage.SelectionChangeCommitted += (s,e) => Bind();
            order.SelectionChangeCommitted += (s,e) => { if (Order == "文件导入" && rows.All(r => r.FileOrder == int.MaxValue)) LoadOrder(); Bind(); };
            Shown += (s,e) => Bind(first);
            ResizeEnd += (s,e) => Preview();
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData != (Keys.Control | Keys.Z) || search.ContainsFocus) return base.ProcessCmdKey(ref msg, keyData);
            if (grid.EndEdit() && history.Count > 0)
            {
                var step = history.Pop();
                step.Restore();
                Bind(step.Row);
            }
            return true;
        }

        private void InstallRowDrag()
        {
            PlantLegend source = null;
            Rectangle threshold = Rectangle.Empty;
            bool dragging = false;
            grid.MouseDown += (s,e) =>
            {
                var hit = grid.HitTest(e.X,e.Y);
                source = null;
                if (e.Button != MouseButtons.Left || hit.RowIndex < 0 || hit.ColumnIndex != grid.Columns["BlockName"].Index) return;
                source = grid.Rows[hit.RowIndex].DataBoundItem as PlantLegend;
                var size = SystemInformation.DragSize;
                threshold = new Rectangle(e.X-size.Width/2,e.Y-size.Height/2,size.Width,size.Height);
            };
            grid.MouseMove += (s,e) =>
            {
                if (source == null || e.Button != MouseButtons.Left || (!dragging && threshold.Contains(e.Location))) return;
                dragging = true;
                grid.Capture = true;
                grid.Cursor = Cursors.SizeNS;
                int first = grid.FirstDisplayedScrollingRowIndex;
                if (first > 0 && e.Y < grid.ColumnHeadersHeight + 8) grid.FirstDisplayedScrollingRowIndex = first-1;
                else if (first >= 0 && e.Y > grid.ClientSize.Height-22 && first+grid.DisplayedRowCount(false) < grid.RowCount)
                    grid.FirstDisplayedScrollingRowIndex = first+1;
            };
            grid.MouseUp += (s,e) =>
            {
                var moved = source;
                source = null;
                if (!dragging) return;
                dragging = false;
                grid.Cursor = Cursors.Default;
                grid.Capture = false;
                var hit = grid.HitTest(e.X,e.Y);
                if (hit.RowIndex < 0 || moved == null) return;
                var visible = grid.Rows.Cast<DataGridViewRow>().Select(r => (PlantLegend)r.DataBoundItem).ToList();
                int from = visible.IndexOf(moved);
                if (from < 0 || from == hit.RowIndex) return;
                var displayed = new HashSet<PlantLegend>(visible);
                visible.RemoveAt(from);
                visible.Insert(hit.RowIndex,moved);
                var sequence = new Queue<PlantLegend>(visible);
                var next = Sorted().Select(r => displayed.Contains(r) ? sequence.Dequeue() : r).ToList();
                var previous = defaults.ToArray();
                var previousMode = Order;
                history.Push((moved, () => { defaults.Clear(); defaults.AddRange(previous); order.SelectedItem = previousMode; }));
                defaults.Clear(); defaults.AddRange(next);
                order.SelectedItem = PlantLegend.ManualSort;
                Bind(moved);
            };
        }

        private IEnumerable<PlantLegend> Sorted() => PlantLegend.Sort(defaults, Order);
        private void LoadOrder()
        {
            using (var file = new System.Windows.Forms.OpenFileDialog { Title = "选择顺序文件（UTF-8，每行一个苗木编号）", Filter = "顺序文件|*.txt|所有文件|*.*" })
            {
                if (file.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    var codes = File.ReadAllLines(file.FileName).Select(x => x.Trim()).Where(x => x.Length > 0)
                        .Distinct(StringComparer.OrdinalIgnoreCase).Select((code,i) => new { code,i })
                        .ToDictionary(x => x.code,x => x.i,StringComparer.OrdinalIgnoreCase);
                    if (!rows.Any(r => codes.ContainsKey(r.Code ?? ""))) { MessageBox.Show(this,"未匹配到本图苗木编号。"); return; }
                    var previous = rows.ToDictionary(r => r, r => r.FileOrder);
                    var previousMode = Order;
                    history.Push((Current, () =>
                    {
                        foreach (var entry in previous) entry.Key.FileOrder = entry.Value;
                        order.SelectedItem = previousMode;
                    }));
                    foreach (var r in rows) r.FileOrder = codes.TryGetValue(r.Code ?? "",out var i) ? i : int.MaxValue;
                    order.SelectedItem = "文件导入"; Bind();
                }
                catch (IOException error) { MessageBox.Show(this,error.Message); }
            }
        }
        private void Bind(PlantLegend select = null)
        {
            grid.EndEdit();
            refreshing = true;
            grid.DataSource = Sorted().Where(r => (selectedDefinitions == null || selectedDefinitions.Contains(r.Definition)) &&
                (shape.SelectedIndex == 0 || r.Form == shape.Text) &&
                (foliage.SelectedIndex == 0 || r.Foliage == foliage.Text) &&
                string.Join(" ",r.Name,r.Code,r.BlockName,r.Latin,r.Notes).IndexOf(search.Text.Trim(),StringComparison.CurrentCultureIgnoreCase) >= 0).ToList();
            foreach (DataGridViewRow row in grid.Rows)
                if (row.DataBoundItem == select) grid.CurrentCell = row.Cells["BlockName"];
            refreshing = false;
            Preview();
        }
        private void Preview()
        {
            var r = Current;
            PlantForms.SetPreview(plan,blocks.FirstOrDefault(b => b.Handle.ToString() == r?.Definition));
            elevation.SelectedIndex = Array.FindIndex(blocks,b => b.Handle.ToString() == r?.ElevationDefinition) + 1;
            elevation.Enabled = r != null && !r.Locked;
            PlantForms.SetPreview(side,elevation.SelectedIndex > 0 ? blocks[elevation.SelectedIndex-1] : null);
        }
        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            if (columnsChanged) ManagerGrid.ColumnWidths(grid, ColumnSettings, true);
            plan.Image?.Dispose(); side.Image?.Dispose(); lockedIcon.Dispose(); openIcon.Dispose();
            base.OnFormClosed(e);
        }
    }
}
