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
    internal sealed class BlockFinderForm : Form
    {
        private static BlockFinderForm current;
        private readonly Document doc;
        private readonly ObjectId space;
        private readonly BlockFindGroup[] groups;
        private readonly string kind;
        private readonly System.Drawing.Font uiFont = new System.Drawing.Font("Microsoft YaHei UI", 8.25F);
        private readonly BlockFindMarkers markers = new BlockFindMarkers();
        private readonly Timer markerRefresh = new Timer { Interval = 33 };
        private readonly HashSet<TreeNode> selected = new HashSet<TreeNode>();
        private TreeNode rangeAnchor;
        private readonly TextBox search = new TextBox { Dock = DockStyle.Fill, AccessibleName = "查找图块名称或编号" };
        private readonly TreeView tree = new TreeView { Dock = DockStyle.Fill, HideSelection = false, ShowLines = true,
            DrawMode = TreeViewDrawMode.OwnerDrawText };
        private readonly Label status = new Label { Dock = DockStyle.Fill, AutoEllipsis = true, ForeColor = Color.DimGray };
        private readonly Button select = new Button { Text = "选择", Enabled = false, Dock = DockStyle.Fill };

        internal static void Open(Document doc, BlockFindGroup[] groups, bool ground = false)
        {
            current?.Close();
            current = new BlockFinderForm(doc, groups, ground);
            try { CadApp.ShowModelessDialog(current); }
            catch { current.Dispose(); throw; }
        }

        private BlockFinderForm(Document doc, BlockFindGroup[] groups, bool ground)
        {
            this.doc = doc;
            this.groups = groups;
            space = doc.Database.CurrentSpaceId;
            kind = ground ? "标注" : "图块";
            Text = "查找" + kind;
            if (ground) search.AccessibleName = "查找地被名称";
            Font = uiFont;
            FormBorderStyle = FormBorderStyle.SizableToolWindow;
            ShowInTaskbar = false;
            AutoScaleMode = AutoScaleMode.Dpi;
            MinimumSize = new Size(195, 260);
            ClientSize = new Size(220, 475);
            StartPosition = FormStartPosition.Manual;
            var work = Screen.FromHandle(doc.Window.Handle).WorkingArea;
            Location = new Point(work.Left + 12, work.Top + 64);

            var layout = new TableLayoutPanel { Padding = new Padding(8), Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4 };
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 16));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            var searchRow = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2, Margin = Padding.Empty };
            searchRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            searchRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            searchRow.Controls.Add(new Label { Text = "快速查找", Anchor = AnchorStyles.Left, AutoSize = true });
            searchRow.Controls.Add(search);
            layout.Controls.Add(searchRow, 0, 0);
            layout.Controls.Add(tree, 0, 1);
            layout.Controls.Add(status, 0, 2);
            var footer = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2, Margin = Padding.Empty };
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            var close = new Button { Text = "关闭", Dock = DockStyle.Fill, DialogResult = DialogResult.Cancel };
            footer.Controls.Add(select);
            footer.Controls.Add(close);
            layout.Controls.Add(footer, 0, 3);
            Controls.Add(layout);
            CancelButton = close;

            close.Click += (s, e) => Close();
            select.Click += (s, e) => SelectInDrawing();
            search.TextChanged += (s, e) => Populate();
            tree.DrawNode += DrawNode;
            tree.NodeMouseClick += (s, e) =>
            {
                if (e.Button == MouseButtons.Left && tree.HitTest(e.Location).Location != TreeViewHitTestLocations.PlusMinus)
                    SelectNode(e.Node, ModifierKeys);
            };
            tree.AfterSelect += (s, e) =>
            {
                if (e.Action == TreeViewAction.ByKeyboard && ((ModifierKeys & Keys.Control) == 0 || (ModifierKeys & Keys.Shift) != 0))
                    SelectNode(e.Node, ModifierKeys);
            };
            tree.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Enter)
                {
                    e.SuppressKeyPress = true;
                    Locate();
                }
                else if (e.Control && e.KeyCode == Keys.Space)
                {
                    e.SuppressKeyPress = true;
                    SelectNode(tree.SelectedNode, Keys.Control);
                }
            };
            markerRefresh.Tick += RefreshMarkers;
            CadApp.DocumentManager.DocumentActivated += OnDocumentActivated;
            CadApp.DocumentManager.DocumentToBeDestroyed += OnDocumentClosing;
            Populate();
        }

        private void Populate()
        {
            markerRefresh.Stop();
            markers.Clear();
            selected.Clear();
            rangeAnchor = null;
            select.Enabled = false;
            var query = search.Text.Trim();
            bool Matches(string value) => value?.IndexOf(query, StringComparison.CurrentCultureIgnoreCase) >= 0;
            tree.BeginUpdate();
            try
            {
                tree.Nodes.Clear();
                foreach (var group in groups.Where(group => query.Length == 0 || Matches(group.Name) || Matches(group.Code)))
                {
                    var node = new TreeNode(group.Name + " [" + group.Blocks.Length + "]") { Tag = group.Blocks };
                    if (group.Blocks.Length > 1)
                        for (var i = 0; i < group.Blocks.Length; i++)
                            node.Nodes.Add(new TreeNode(group.Name + " " + (i + 1)) { Tag = new[] { group.Blocks[i] } });
                    tree.Nodes.Add(node);
                }
            }
            finally { tree.EndUpdate(); }
            status.Text = tree.Nodes.Count == 0 ? "无匹配" + kind : "";
        }

        private void DrawNode(object sender, DrawTreeNodeEventArgs e)
        {
            var marked = selected.Contains(e.Node);
            using (var background = new SolidBrush(marked ? SystemColors.Highlight : tree.BackColor))
                e.Graphics.FillRectangle(background, e.Bounds);
            TextRenderer.DrawText(e.Graphics, e.Node.Text, tree.Font, e.Bounds,
                marked ? SystemColors.HighlightText : tree.ForeColor,
                TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter);
            if ((e.State & TreeNodeStates.Focused) != 0) ControlPaint.DrawFocusRectangle(e.Graphics, e.Bounds);
        }

        internal void SelectNode(TreeNode node, Keys modifiers)
        {
            if (node == null) return;
            var ctrl = (modifiers & Keys.Control) != 0;
            var shift = (modifiers & Keys.Shift) != 0;
            if (shift)
            {
                var visible = VisibleNodes(tree.Nodes).ToList();
                var start = visible.IndexOf(rangeAnchor);
                var finish = visible.IndexOf(node);
                if (finish < 0) return;
                if (start < 0) { start = finish; rangeAnchor = node; }
                if (!ctrl) selected.Clear();
                for (var i = Math.Min(start, finish); i <= Math.Max(start, finish); i++) selected.Add(visible[i]);
            }
            else
            {
                if (!ctrl) selected.Clear();
                if (!selected.Add(node)) selected.Remove(node);
                rangeAnchor = node;
            }
            tree.Invalidate();
            select.Enabled = selected.Count > 0;
            Locate();
        }

        private static IEnumerable<TreeNode> VisibleNodes(TreeNodeCollection nodes)
        {
            foreach (TreeNode node in nodes)
            {
                yield return node;
                if (node.IsExpanded)
                    foreach (var child in VisibleNodes(node.Nodes)) yield return child;
            }
        }

        private IEnumerable<Entity[]> SelectedItems(Transaction tx)
        {
            var related = groups.FirstOrDefault()?.Related;
            foreach (var id in selected.SelectMany(node => (ObjectId[])node.Tag).Distinct())
            {
                var ids = related != null && related.TryGetValue(id, out var links)
                    ? new[] { id }.Concat(links) : new[] { id };
                var items = new List<Entity>();
                foreach (var part in ids)
                {
                    if (!part.IsValid || part.IsErased || !(tx.GetObject(part, OpenMode.ForRead) is Entity entity)) continue;
                    var layer = (LayerTableRecord)tx.GetObject(entity.LayerId, OpenMode.ForRead);
                    if (entity.OwnerId == space && entity.Visible && !layer.IsOff && !layer.IsFrozen) items.Add(entity);
                }
                if (items.Count > 0) yield return items.ToArray();
            }
        }

        private static Extents3d? ItemBounds(Entity[] entities)
        {
            Extents3d? bounds = null;
            foreach (var entity in entities)
            {
                var box = entity.Bounds;
                if (!box.HasValue && entity is BlockReference block)
                    box = new Extents3d(block.Position,block.Position);
                if (!box.HasValue) continue;
                var merged = bounds ?? box.Value;
                merged.AddExtents(box.Value);
                bounds = merged;
            }
            return bounds;
        }

        private bool CanLocate()
        {
            if (CadApp.DocumentManager.MdiActiveDocument != doc) return false;
            if (!string.IsNullOrEmpty(doc.CommandInProgress)) { status.Text = "请先结束当前 CAD 命令"; return false; }
            if (space != doc.Database.CurrentSpaceId) { status.Text = "请切回框选时所在的空间"; return false; }
            return true;
        }

        private void Locate()
        {
            markerRefresh.Stop();
            if (selected.Count == 0) { markers.Clear(); status.Text = ""; return; }
            if (!CanLocate()) { markers.Clear(); return; }
            try
            {
                using (doc.LockDocument())
                using (var tx = doc.Database.TransactionManager.StartOpenCloseTransaction())
                {
                    var bounds = SelectedItems(tx).Select(ItemBounds).Where(b=>b.HasValue).Select(b=>b.Value).ToArray();
                    var drawn = markers.Locate(doc.Editor, bounds);
                    if (markers.Visible) markerRefresh.Start();
                    status.Text = bounds.Length == 0 ? "当前无可见" + kind : drawn == bounds.Length
                        ? "已选 " + drawn + " 个" + kind : "已定位，提醒圈显示不完整";
                }
            }
            catch (System.Exception error) { status.Text = error.Message; }
        }

        private void SelectInDrawing()
        {
            if (selected.Count == 0 || !CanLocate()) return;
            try
            {
                using (doc.LockDocument())
                {
                    ObjectId[] ids;
                    using (var tx = doc.Database.TransactionManager.StartOpenCloseTransaction())
                        ids = SelectedItems(tx).SelectMany(items=>items).Select(entity=>entity.ObjectId).Distinct().ToArray();
                    if (ids.Length == 0) { status.Text = "当前无可见" + kind; return; }
                    doc.Editor.SetImpliedSelection(ids);
                }
                Close();
                doc.Window.Focus();
            }
            catch (System.Exception error) { status.Text = error.Message; }
        }

        private void RefreshMarkers(object sender, EventArgs e)
        {
            if (CadApp.DocumentManager.MdiActiveDocument != doc) return;
            if (doc.Database.CurrentSpaceId != space) markers.Clear();
            try { markers.Refresh(doc.Editor); }
            catch (Autodesk.AutoCAD.Runtime.Exception error) { System.Diagnostics.Trace.WriteLine(error.Message); }
            if (!markers.Visible) markerRefresh.Stop();
        }

        private void OnDocumentActivated(object sender, DocumentCollectionEventArgs e) { if (e.Document != doc) Close(); }

        private void OnDocumentClosing(object sender, DocumentCollectionEventArgs e) { if (e.Document == doc) Close(); }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                CadApp.DocumentManager.DocumentActivated -= OnDocumentActivated;
                CadApp.DocumentManager.DocumentToBeDestroyed -= OnDocumentClosing;
                markerRefresh.Dispose();
                markers.Dispose();
                if (current == this) current = null;
            }
            base.Dispose(disposing);
            if (disposing) uiFont.Dispose();
        }
    }
}
