using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using CadApp = Autodesk.AutoCAD.ApplicationServices.Application;

namespace CadPlugins.LandscapeCad
{
    internal sealed class PlantPicker : Form
    {
        private static PlantPicker window;
        private readonly Document doc;
        private List<PlantLegend> rows = new List<PlantLegend>();
        private readonly Dictionary<string,decimal> crownTargets = new Dictionary<string,decimal>();
        private double millimetersPerUnit;
        private string crownCode;
        private readonly ListBox list = new ListBox { DisplayMember = nameof(PlantLegend.Name), Dock = DockStyle.Fill,
            IntegralHeight = false, DrawMode = DrawMode.OwnerDrawFixed, SelectionMode = SelectionMode.MultiExtended };
        private readonly TextBox search = new TextBox();
        private readonly PictureBox preview = LegendManager.Picture();
        private readonly ComboBox form = LegendManager.Choice("全部形态","乔木","灌木","球形","藤本","草本");
        private readonly ComboBox foliage = LegendManager.Choice("全部类别","常绿","落叶");
        private readonly ComboBox layers = LegendManager.Choice();
        private readonly CheckBox custom = new CheckBox { Text = "自定义图层", AutoSize = true };
        private readonly RadioButton crown = new RadioButton { Text = "冠幅(mm)", Checked = true, AutoSize = true };
        private readonly RadioButton scale = new RadioButton { Text = "比例", AutoSize = true };
        private readonly NumericUpDown diameter = Number(1);
        private readonly NumericUpDown factor = Number(1);
        internal int PreviewRevision { get; private set; }
        private bool pending;
        internal PlantLegend Request { get; private set; }
        private static NumericUpDown Number(decimal value) => new NumericUpDown { DecimalPlaces = 3, Minimum = 0.001m, Maximum = 100000000m, Value = value, Dock = DockStyle.Fill };
        internal static PlantPicker For(Document document) => window != null && !window.IsDisposed && window.doc == document ? window : null;
        internal static void RefreshOpen(Document document) => For(document)?.Reload();
        internal static void Open(Document document)
        {
            if (For(document) != null) { window.Reload(); window.Activate(); return; }
            window?.Close();
            window = new PlantPicker(document);
            CadApp.ShowModelessDialog(window);
        }

        private PlantPicker(Document document)
        {
            doc = document;
            Text = "布置图例";
            FormBorderStyle = FormBorderStyle.SizableToolWindow;
            AutoScaleMode = AutoScaleMode.None;
            var width = (int)Math.Round(145 * DeviceDpi / 96.0);
            MinimumSize = new Size(width, 460);
            MaximumSize = new Size(width, 32767);
            Size = new Size(width, 575);
            diameter.DecimalPlaces = 0;
            diameter.Minimum = 1;
            list.ItemHeight = Font.Height + 6;
            list.DrawItem += DrawPlant;
            StartPosition = FormStartPosition.CenterParent;
            var top = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2, RowCount = 7, Padding = new Padding(2) };
            top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            top.RowStyles.Add(new RowStyle(SizeType.Absolute, (int)Math.Round(100 * DeviceDpi / 96.0)));
            for (var i = 1; i < 7; i++) top.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            crown.Margin = scale.Margin = diameter.Margin = factor.Margin = new Padding(1);
            void Wide(Control control,int row) { top.Controls.Add(control,0,row); top.SetColumnSpan(control,2); control.Dock = DockStyle.Fill; }
            preview.Margin = new Padding(3,0,3,0);
            Wide(preview,0); Wide(custom,1); Wide(layers,2);
            top.Controls.Add(crown,0,3); top.Controls.Add(diameter,1,3);
            top.Controls.Add(scale,0,4); top.Controls.Add(factor,1,4);
            var filters = new TableLayoutPanel { ColumnCount = 2, RowCount = 1, Margin = new Padding(2,1,2,1) };
            filters.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,50));
            filters.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,50));
            var filterFont = new System.Drawing.Font("Microsoft YaHei UI", 7.5f);
            filters.Font = filterFont;
            filters.Disposed += (s,e) => filterFont.Dispose();
            foreach (var filter in new[] { form, foliage })
            {
                filter.Dock = DockStyle.Fill;
                filter.Margin = new Padding(1,0,1,0);
                filter.DropDownWidth = (int)Math.Round(100 * DeviceDpi / 96.0);
                filters.Controls.Add(filter);
            }
            filters.Height = Math.Max(form.PreferredHeight, foliage.PreferredHeight);
            Wide(filters,5);
            Wide(search,6);
            layers.Enabled = diameter.Enabled = factor.Enabled = false;
            custom.CheckedChanged += (s,e) => layers.Enabled = custom.Checked;
            crown.CheckedChanged += (s,e) => { diameter.Enabled = crown.Checked && crownCode != null; factor.Enabled = !crown.Checked; };
            custom.CheckedChanged += (s,e) => PreviewRevision++;
            crown.CheckedChanged += (s,e) => PreviewRevision++;
            factor.ValueChanged += (s,e) => PreviewRevision++;
            diameter.ValueChanged += (s,e) =>
            {
                if (crownCode != null) crownTargets[crownCode] = diameter.Value;
                PreviewRevision++;
            };
            layers.SelectedIndexChanged += (s,e) => PreviewRevision++;
            var footer = new TableLayoutPanel { Dock = DockStyle.Bottom, Height = Font.Height + 15, ColumnCount = 2, RowCount = 1 };
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,50));
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,50));
            var import = new Button { Text = "导入图块", Dock = DockStyle.Fill, Margin = new Padding(1) };
            var sources = new ContextMenuStrip();
            void AddSource(string label, string command) => sources.Items.Add(label, null, (s,e) =>
            {
                if (!Idle()) return;
                doc.Window.Focus();
                doc.SendStringToExecute(command + "\n", true, false, true);
            });
            AddSource("选择本图样块", "LANDCAD_BLOCKSET");
            AddSource("从 DWG 导入", "LANDCAD_IMPORTPLANT");
            import.Click += (s,e) => sources.Show(import,0,import.Height);
            var delete = new Button { Text = "删除图例", Dock = DockStyle.Fill, Margin = new Padding(1) };
            delete.Click += (s,e) => Remove();
            footer.Controls.Add(import); footer.Controls.Add(delete);
            Controls.Add(list); Controls.Add(top); Controls.Add(footer);
            list.SelectedIndexChanged += (s,e) => UpdatePreview();
            list.MouseClick += (s,e) =>
            {
                if (e.Button == MouseButtons.Left && (ModifierKeys & (Keys.Control | Keys.Shift)) == Keys.None &&
                    list.IndexFromPoint(e.Location) >= 0) Place();
            };
            list.KeyDown += (s,e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; Place(); } };
            search.TextChanged += (s,e) => Filter();
            form.SelectionChangeCommitted += (s,e) => Filter();
            foliage.SelectionChangeCommitted += (s,e) => Filter();
            var tip = new ToolTip();
            tip.SetToolTip(search,"搜索苗木名称、编号或拉丁名");
            FormClosed += (s,e) => {
                sources.Dispose(); tip.Dispose(); preview.Image?.Dispose();
                CadApp.DocumentManager.DocumentActivated -= Changed;
                CadApp.DocumentManager.DocumentToBeDestroyed -= ClosingDocument;
                Request = null;
                PreviewRevision++;
                if (window == this) window = null;
            };
            CadApp.DocumentManager.DocumentActivated += Changed;
            CadApp.DocumentManager.DocumentToBeDestroyed += ClosingDocument;
            Shown += (s,e) => UpdatePreview();
            Reload();
        }
        private void DrawPlant(object sender, DrawItemEventArgs e)
        {
            if (e.Index < 0) return;
            bool selected = (e.State & DrawItemState.Selected) != 0;
            var back = selected ? SystemColors.Highlight : e.Index % 2 == 0 ? SystemColors.Window : Color.FromArgb(232,232,232);
            using (var brush = new SolidBrush(back)) e.Graphics.FillRectangle(brush, e.Bounds);
            TextRenderer.DrawText(e.Graphics, list.GetItemText(list.Items[e.Index]), list.Font, e.Bounds,
                selected ? SystemColors.HighlightText : SystemColors.WindowText,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            e.DrawFocusRectangle();
        }
        private void Changed(object sender, DocumentCollectionEventArgs e) { if (e.Document != doc) Close(); }
        private void ClosingDocument(object sender, DocumentCollectionEventArgs e) { if (e.Document == doc) Close(); }
        internal void Finish() { Request = null; pending = false; }
        private bool Idle()
        {
            if (string.IsNullOrEmpty(doc.CommandInProgress) && !pending) return true;
            doc.Editor.WriteMessage("\n请先回车结束当前命令。");
            return false;
        }
        internal void Place()
        {
            if (list.SelectedItems.Count != 1 || !(list.SelectedItem is PlantLegend r) ||
                CadApp.DocumentManager.MdiActiveDocument != doc) return;
            PreviewRevision++;
            if (pending || doc.CommandInProgress == "LANDCAD_LEGENDPOINT")
            {
                Request = r; doc.Window.Focus(); doc.Editor.WriteMessage("\n当前布置：" + r.Name); return;
            }
            if (!Idle()) return;
            Request = r; pending = true;
            doc.Window.Focus(); doc.SendStringToExecute("LANDCAD_LEGENDPOINT\n",true,false,true);
        }
        private void Reload()
        {
            using (var tx = doc.Database.TransactionManager.StartOpenCloseTransaction())
            {
                var project = Drawing.ReadSettings(doc.Database,tx);
                if (millimetersPerUnit != project.MillimetersPerUnit)
                {
                    crownCode = null;
                    crownTargets.Clear();
                    millimetersPerUnit = project.MillimetersPerUnit;
                }
                rows = project.OrderedLegends().Where(r => !r.Resolve(doc.Database).IsNull).ToList();
                var liveCodes = new HashSet<string>(rows.Select(r => r.Code));
                foreach (var code in crownTargets.Keys.Where(code => !liveCodes.Contains(code)).ToArray())
                    crownTargets.Remove(code);
                var old = layers.Text;
                layers.Items.Clear();
                foreach (ObjectId id in (LayerTable)tx.GetObject(doc.Database.LayerTableId,OpenMode.ForRead))
                {
                    var layer = (LayerTableRecord)tx.GetObject(id,OpenMode.ForRead);
                    if (!layer.IsFrozen && !layer.IsOff && !layer.IsLocked && !layer.IsDependent) layers.Items.Add(layer.Name);
                }
                layers.SelectedItem = layers.Items.Contains(old) ? old : "0";
            }
            Filter();
        }
        private void Filter()
        {
            var prior = (list.SelectedItem as PlantLegend)?.Code;
            var filtered = rows.Where(r => (form.SelectedIndex == 0 || r.Form == form.Text) &&
                (foliage.SelectedIndex == 0 || r.Foliage == foliage.Text) &&
                (r.ToString() + " " + r.Latin).IndexOf(search.Text.Trim(), StringComparison.CurrentCultureIgnoreCase) >= 0).ToArray();
            list.BeginUpdate(); list.Items.Clear(); list.Items.AddRange(filtered);
            if (filtered.Length > 0) list.SelectedIndex = Math.Max(0, Array.FindIndex(filtered,r => r.Code == prior));
            list.EndUpdate(); UpdatePreview();
        }
        private void UpdatePreview()
        {
            using (var tx = doc.Database.TransactionManager.StartOpenCloseTransaction())
            {
                var row = list.SelectedItem as PlantLegend;
                var id = row?.Resolve(doc.Database) ?? ObjectId.Null;
                if (crownCode != row?.Code)
                {
                    crownCode = row?.Code;
                    if (crownCode != null && !id.IsNull)
                    {
                        if (!crownTargets.TryGetValue(crownCode, out var target))
                        {
                            var span = row.SourceSpan > 0 ? row.SourceSpan : row.MeasureSpan(id);
                            var mm = span * millimetersPerUnit;
                            target = (decimal)Math.Min((double)diameter.Maximum,
                                Math.Max((double)diameter.Minimum, Math.Round(mm, MidpointRounding.AwayFromZero)));
                            crownTargets[crownCode] = target;
                        }
                        diameter.Value = target;
                    }
                    diameter.Enabled = crown.Checked && crownCode != null;
                }
                PlantForms.SetPreview(preview, id.IsNull ? null : (BlockTableRecord)tx.GetObject(id,OpenMode.ForRead));
            }
        }
        private void Remove()
        {
            if (list.SelectedItems.Count == 0 || !Idle()) return;
            var locked = list.SelectedItems.Cast<PlantLegend>().Count(r => r.Locked);
            var count = list.SelectedItems.Count - locked;
            if (count == 0) { MessageBox.Show(this,"请先在管理器解锁所选图例。"); return; }
            var message = $"从本图图例目录移除 {count} 项？图中的块定义和已放置图块会保留。";
            if (locked > 0) message += $"\n所选的 {locked} 项锁定图例会保留。";
            if (MessageBox.Show(this,message,"删除图例",MessageBoxButtons.YesNo,MessageBoxIcon.Question,
                MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            RemoveSelectedLegends();
        }

        internal int RemoveSelectedLegends()
        {
            var codes = new HashSet<string>(list.SelectedItems.Cast<PlantLegend>().Select(r => r.Code),
                StringComparer.OrdinalIgnoreCase);
            int removed;
            using (doc.LockDocument())
            using (var tx = doc.Database.TransactionManager.StartTransaction())
            {
                var project = Drawing.ReadSettings(doc.Database,tx);
                removed = project.Legends.RemoveAll(r => !r.Locked && codes.Contains(r.Code));
                if (removed > 0)
                {
                    Drawing.SaveSettings(doc.Database,tx,project);
                    tx.Commit();
                }
            }
            Reload();
            return removed;
        }
        internal ObjectId LayerId(Database db, Transaction tx, string category)
        {
            if (!custom.Checked) return Drawing.PointLayer(db,tx,category);
            var table = (LayerTable)tx.GetObject(db.LayerTableId,OpenMode.ForRead);
            if (!table.Has(layers.Text)) throw new InvalidOperationException("请选择有效图层。");
            var record = (LayerTableRecord)tx.GetObject(table[layers.Text],OpenMode.ForRead);
            if (record.IsOff || record.IsFrozen || record.IsLocked || record.IsDependent) throw new InvalidOperationException("图层不可用。");
            return record.ObjectId;
        }
        internal double Factor(Database db, PlantLegend r, ProjectSettings settings)
        {
            if (!crown.Checked) return (double)factor.Value;
            var span = r.MeasureSpan(r.Resolve(db));
            if (!(span > 0)) throw new InvalidOperationException("样块没有有效平面尺寸，请改用比例。");
            var target = crownTargets.TryGetValue(r.Code, out var value) ? value : diameter.Value;
            return (double)target / settings.MillimetersPerUnit / span;
        }
    }
}
