using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Autodesk.AutoCAD.Runtime;
using CadPlugins.LandscapeCad;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Application = Autodesk.AutoCAD.ApplicationServices.Core.Application;

namespace CadPlugins.LandscapeCadProbe
{
    public sealed class DesktopProbe
    {
        private static bool started;
        [DllImport("user32.dll")] private static extern bool GetKeyboardState(byte[] state);
        [DllImport("user32.dll")] private static extern bool SetKeyboardState(byte[] state);

        [CommandMethod("LANDCAD_DESKTOP_TEST")]
        public void Start()
        {
            if (started) return;
            started = true;
            var doc = Application.DocumentManager.MdiActiveDocument;
            var path = Path.Combine(Path.GetDirectoryName(doc.Name), "desktop-result.txt");
            var stage = 0;
            var pointEnded = false;
            var bedsEnded = false;
            var alongEnded = false;
            var pointLabelsEnded = 0;
            var settingsEnded = false;
            var refreshed = false;
            var chainEnded = false;
            var arcEnded = false;
            var baseEnded = false;
            var boxEnded = false;
            ObjectId firstBoxTree = ObjectId.Null, secondBoxTree = ObjectId.Null, thirdBoxTree = ObjectId.Null, existingBoxText = ObjectId.Null;
            double finderGroupHeight = 0;
            double[] finderDiameters = null;
            DateTime finderZoomDeadline = default;
            int finderEntityCount = 0;
            var eraseCount = 0;
            var undoEnded = false;
            ObjectId chainId = ObjectId.Null, chainPath = ObjectId.Null, sampleId = ObjectId.Null;
            var rotationLog = Path.Combine(Path.GetDirectoryName(doc.Name), "native-rotation.txt");
            ObjectId rotatedLabel = ObjectId.Null;
            double rotationLength = 0;
            object originalOrtho = null;
            double originalTwist = 0;
            void SetTwist(double twist)
            {
                using (doc.LockDocument())
                using (var view = doc.Editor.GetCurrentView())
                {
                    view.ViewTwist = twist;
                    doc.Editor.SetCurrentView(view);
                }
            }
            void RestoreLabelView()
            {
                if (originalOrtho == null) return;
                Application.SetSystemVariable("ORTHOMODE", originalOrtho);
                SetTwist(originalTwist);
                originalOrtho = null;
            }
            object originalSnap = null, originalSnapCoordinates = null;
            void RestoreSnaps()
            {
                if (originalSnap == null) return;
                Application.SetSystemVariable("OSMODE", originalSnap);
                Application.SetSystemVariable("OSNAPCOORD", originalSnapCoordinates);
                originalSnap = null;
            }
            bool saved = false;
            var testing = false;
            doc.CommandEnded += (sender, e) => { if (e.GlobalCommandName == "LANDCAD_LEGENDPOINT") pointEnded = true;
                if (e.GlobalCommandName == "LANDCAD_ALONG") alongEnded = true;
                if (e.GlobalCommandName == "LANDCAD_BLOCKSET") saved = true;
                if (e.GlobalCommandName == "LANDCAD_EXTRACTBEDS") bedsEnded = true;
                if (e.GlobalCommandName == "LANDCAD_POINTLABEL") pointLabelsEnded++;
                if (e.GlobalCommandName == "LANDCAD_DRAWSET") settingsEnded = true;
                if (e.GlobalCommandName == "LC_TEST_REFRESH") refreshed = true;
                if (e.GlobalCommandName == "LANDCAD_CHAINLABEL") chainEnded = true;
                if (e.GlobalCommandName == "LANDCAD_ARCLABEL") arcEnded = true;
                if (e.GlobalCommandName == "LANDCAD_BLOCKBASE") baseEnded = true;
                if (e.GlobalCommandName == "LANDCAD_BOXLABEL") boxEnded = true;
                if (e.GlobalCommandName == "ERASE") eraseCount++;
                if (e.GlobalCommandName == "U" || e.GlobalCommandName == "UNDO") undoEnded = true; };
            bool placed = false;
            var timer = new Timer { Interval = 200 };
            timer.Tick += (s,e) =>
            {
                foreach (Form f in System.Windows.Forms.Application.OpenForms.Cast<Form>().ToArray())
                {
                    if (!f.Visible) continue;
                    if (f.Text == "植物图块管理器")
                    {
                        var grid = f.Controls.OfType<DataGridView>().Single();
                        if (grid.Rows.Count != 1 || Convert.ToString(grid.Rows[0].Cells["BlockName"].Value) != "TreeSample")
                        { File.AppendAllText(path, "FAIL: block grouping/binding"); f.Close(); return; }
                        var commands = f.Controls.OfType<Panel>().SelectMany(panel => panel.Controls.OfType<FlowLayoutPanel>())
                            .SelectMany(panel => panel.Controls.OfType<Button>()).ToDictionary(button => button.Text);
                        if (grid.AllowUserToResizeRows || grid.Rows[0].Height != 24 || grid.Columns.Contains("Code"))
                            throw new InvalidOperationException("Unexpected editor column or row size.");
                        if (stage == 4)
                        {
                            commands["复制"].PerformClick();
                            var copy = (PlantLegend)grid.CurrentRow.DataBoundItem;
                            void Toggle()
                            {
                                typeof(DataGridView).GetMethod("OnCellClick", BindingFlags.NonPublic | BindingFlags.Instance)
                                    .Invoke(grid,new object[] { new DataGridViewCellEventArgs(0,grid.CurrentRow.Index) });
                            }
                            Toggle();
                            commands["删除"].PerformClick();
                            if (!copy.Locked || grid.Rows.Count != 2) throw new InvalidOperationException("Lock failed.");
                            Toggle();
                            var start = grid.GetCellDisplayRectangle(grid.Columns["BlockName"].Index,1,true);
                            var end = grid.GetCellDisplayRectangle(grid.Columns["BlockName"].Index,0,true);
                            void Mouse(string name, int y)
                            {
                                typeof(DataGridView).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Instance)
                                    .Invoke(grid,new object[] { new MouseEventArgs(MouseButtons.Left,1,start.X+8,y,0) });
                            }
                            Mouse("OnMouseDown",start.Y+10);
                            Mouse("OnMouseMove",end.Y+10);
                            Mouse("OnMouseUp",end.Y+10);
                            if (grid.Rows[0].DataBoundItem != copy) throw new InvalidOperationException("Row drag failed.");
                            commands["删除"].PerformClick();
                            if (grid.Rows.Count != 1) throw new InvalidOperationException("Delete failed.");
                        }
                        grid.CurrentCell = grid.Rows[0].Cells["Name"];
                        grid.BeginEdit(true);
                        ((TextBox)grid.EditingControl).Text = stage == 4 ? "香樟" : "样本苗木";
                        grid.EndEdit();
                        grid.Rows[0].Cells["Crown"].Value = "350";
                        commands["确定"].PerformClick();
                    }
                    else if (f is SettingsForm && f.Text == "绘图设置" && stage == 9)
                    {
                        var content = f.Controls.OfType<TableLayoutPanel>().Single();
                        var checks = content.Controls.OfType<FlowLayoutPanel>().Single().Controls.OfType<CheckBox>();
                        var tree = checks.Single(box => box.Text == "乔木显示单位");
                        var ground = checks.Single(box => box.Text == "地被显示单位");
                        var arrow = content.Controls.OfType<ComboBox>().Single(box => box.Items.Contains("十字"));
                        var color = (Button)content.Controls.Find("LabelPathColor",true).Single();
                        if (tree.Checked || !ground.Checked || arrow.Text != "点" ||
                            !arrow.Items.Cast<string>().SequenceEqual(new[] { "箭头", "点", "十字", "短斜线", "无" }) ||
                            color.Text.Length!=0 || color.Width!=color.Height || color.FlatAppearance.BorderSize!=0 ||
                            color.BackColor.ToArgb()!=System.Drawing.Color.White.ToArgb() || !color.Visible)
                            throw new InvalidOperationException("Unexpected plant label setting defaults and arrow choices.");
                        foreach (var name in new[] { "LabelPathColor", "ReminderColor", "PavingEdgeColor" })
                        {
                            var chip = (Button)content.Controls.Find(name, true).Single();
                            var caption = chip.Parent.Controls.OfType<Label>().Single();
                            var gap = chip.Left - caption.Right;
                            if (gap < 0 || gap > chip.Width / 2 || chip.Width != chip.Height ||
                                chip.Parent.BackColor != content.BackColor || chip.FlatAppearance.BorderSize != 0)
                                throw new InvalidOperationException("Color label spacing or background: " + name);
                            var bounds = chip.RectangleToScreen(chip.ClientRectangle);
                            for (Control parent = chip.Parent; parent != content; parent = parent.Parent)
                                if (!parent.RectangleToScreen(parent.ClientRectangle).Contains(bounds))
                                    throw new InvalidOperationException("Clipped color swatch: " + name);
                        }
                        if (content.GetControlFromPosition(2, content.GetRow(arrow)).Left - arrow.Right < 30)
                            throw new InvalidOperationException("Drawing settings columns overlap.");
                        tree.Checked = true;
                        ground.Checked = false;
                        arrow.SelectedItem = "十字";
                        f.AcceptButton.PerformClick();
                    }
                    else if (f is PlantPicker picker && !placed && string.IsNullOrEmpty(doc.CommandInProgress))
                    {
                        var list = f.Controls.OfType<ListBox>().Single();
                        if (list.Items.Count != 1 || list.GetItemText(list.Items[0]) != "香樟")
                        { File.AppendAllText(path, "FAIL: picker contents"); f.Close(); return; }
                        placed = true;
                        picker.Place();
                        doc.SendStringToExecute("2000,2000\n3000,3000\n\n", true, false, false);
                    }
                }
            };
            timer.Start();
            EventHandler idle = null;
            idle = (sender, args) =>
            {
                if (testing || stage < 0 || !doc.Editor.IsQuiescent) return;
                testing = true;
                try
                {
                    var sidebar = (Control)typeof(Sidebar).GetField("control", BindingFlags.NonPublic | BindingFlags.Static).GetValue(null);
                    var menu = sidebar.Controls.OfType<Panel>().Single();
                    if (stage == 0)
                    {
                        stage++;
                        var palette = (Autodesk.AutoCAD.Windows.PaletteSet)typeof(Sidebar).GetField("palette", BindingFlags.NonPublic | BindingFlags.Static).GetValue(null);
                        File.AppendAllText(path, "Palette width " + palette.Size.Width + "; client " + sidebar.Width + Environment.NewLine);

                        if (Math.Abs(sidebar.Width-((Sidebar)sidebar).TargetClientWidth)>1)
                            throw new InvalidOperationException("Unexpected menu width.");
                        var sections = menu.Controls.OfType<Button>().OrderBy(b => b.Top)
                            .Where(b => b.Text.StartsWith("+ ") || b.Text.StartsWith("− ")).Select(b => b.Text.Substring(2));
                        if (string.Join(" ", sections) != "设置 乔木灌木 灌木地被 景观图库 铺装填充 工具 管理出图")
                            throw new InvalidOperationException("Unexpected sidebar section order.");
                        foreach (var title in new[] { "设置", "灌木地被", "景观图库", "铺装填充", "工具", "管理出图", "乔木灌木" })
                        {
                            menu.Controls.OfType<Button>().Single(b => b.Text == "+ " + title || b.Text == "− " + title).PerformClick();
                            if (menu.HorizontalScroll.Visible) throw new InvalidOperationException("Horizontal scroll: " + title);
                            foreach (Button button in menu.Controls.OfType<Button>().Where(c=>c.Visible))
                            {
                                var width = TextRenderer.MeasureText(button.Text, button.Font).Width + button.Padding.Horizontal;
                                if (button.Width < width) throw new InvalidOperationException("Clipped " + button.Text + " " + button.Width + "/" + width);
                            }
                            if (title == "乔木灌木" || title == "灌木地被" || title == "铺装填充" || title == "工具" || title == "管理出图")
                            {
                                var rows = menu.Controls.Cast<Control>().Where(c=>c.Visible).OrderBy(child => child.Top)
                                    .SkipWhile(child => child.Text != "− " + title).Skip(1)
                                    .TakeWhile(child => !(child is Button button && button.Text.StartsWith("+ "))).ToArray();
                                var entries = rows.Select(child => child is ButtonBase
                                    ? (child.Enabled ? "" : "_") + child.Text : "|").ToArray();
                                var expected = title == "乔木灌木"
                                    ? "图块设置 | 布置图例 沿线阵列 | 苗木标注 折线标注 弧线标注 框选标注 | 批量替换 更改基点 查找图块 | 乔灌标注检查 | 乔灌统计表 统计表EXCEL 更新表格 | 乔灌占比表 | 导出坐标 导入坐标"
                                    : title == "灌木地被"
                                    ? "地被设置 地被名称标注 封闭面积标注 提取选择区域 地被面积标注 批量面积标注 地被刷 | 地被标注检查 清除临时边界 | 标注长度 | 面积统计表 面积表Excel 更新面积表 查找标注"
                                    : title == "工具" ? "方格网 适图网格 网格标注 更新标注 | 实时坡度 标注设置 同步比例 检查关联 解除关联 | 图层控制 | 快速建块 块唯一化 | 导入SVG | 输入状态 " + (ImeRuntime.Running==true?"关闭切换":"自动切换")
                                    : title == "管理出图" ? "工程管理 图纸目录 批量打印"
                                    : "物料标注 物料表 | 超级填充 超级放样 波打线 线图案 | 填充加洞 填充补洞 超级修剪";
                                if (string.Join(" ", entries) != expected || title == "灌木地被" && rows.OfType<Button>().Any(entry => entry.Text.Length > 6 && entry.Text != "面积表Excel"))
                                    throw new InvalidOperationException("Sidebar group order differs for " + title + ": " + string.Join(" ", entries));
                            }
                        }
                        using (var narrow = (Control)Activator.CreateInstance(typeof(Sidebar), true))
                        {
                            narrow.Size = new System.Drawing.Size(87, 480);
                            narrow.CreateControl();
                            var narrowMenu = narrow.Controls.OfType<Panel>().Single();
                            foreach (var title in new[] { "− 乔木灌木", "+ 灌木地被", "+ 铺装填充", "+ 工具" })
                            {
                                if (title.StartsWith("+")) narrowMenu.Controls.OfType<Button>().Single(button => button.Text == title).PerformClick();
                                narrowMenu.PerformLayout();
                                if (narrowMenu.HorizontalScroll.Visible || narrowMenu.Controls.OfType<Button>().Any(button =>
                                    button.Width < TextRenderer.MeasureText(button.Text, button.Font).Width + button.Padding.Horizontal))
                                    throw new InvalidOperationException("Sidebar captions must also fit the 87-pixel client width.");
                            }
                        }
                        var action = menu.Controls.OfType<Button>().Single(b => b.Text == "图块设置");
                        File.AppendAllText(path, "Layout passed. All planting menu entries are named, ordered and disabled where unavailable." + Environment.NewLine);
                        action.Focus();
                        action.PerformClick();
                        doc.SendStringToExecute("_All\n\n", true, false, false);
                    }
                    else if (stage == 1 && saved)
                    {
                        stage = 4; saved = false;
                        menu.Controls.OfType<Button>().Single(b => b.Text == "图块设置").PerformClick();
                        doc.SendStringToExecute("\n", true, false, false);
                    }
                    else if (stage == 4 && saved)
                    {
                        stage = 3;
                        menu.Controls.OfType<Button>().Single(b => b.Text == "布置图例").PerformClick();
                    }
                    else if (stage == 3 && pointEnded)
                    {
                        using (var tx = doc.Database.TransactionManager.StartTransaction())
                        {
                            var settings = Drawing.ReadSettings(doc.Database, tx);
                            var count = Drawing.Model(doc.Database, tx).Cast<Autodesk.AutoCAD.DatabaseServices.ObjectId>()
                                .Count(id => Drawing.ReadItem(tx.GetObject(id, Autodesk.AutoCAD.DatabaseServices.OpenMode.ForRead) as Autodesk.AutoCAD.DatabaseServices.Entity, tx, settings)?.Role == Drawing.Point);
                            if (count != 2 || settings.Legends.Single().Crown != "350") throw new InvalidOperationException("Expected two plants; found " + count);
                        }
                        stage = 5;
                        menu.Controls.OfType<Button>().Single(b => b.Text == "沿线阵列").PerformClick();
                        doc.SendStringToExecute("6150,0\n_non\n0,0\n_non\n1800,2400\n\n9000,0\n", true, false, false);
                    }
                    else if (stage == 5 && alongEnded)
                    {
                        using (var tx = doc.Database.TransactionManager.StartTransaction())
                        {
                            var model = Drawing.Model(doc.Database,tx);
                            var settings = Drawing.ReadSettings(doc.Database,tx);
                            var placedAlong = model.Cast<ObjectId>().Select(id => tx.GetObject(id,OpenMode.ForRead) as BlockReference)
                                .Where(b => b != null && b.Position.X >= 8000 && Drawing.ReadItem(b,tx,settings)?.Role == Drawing.Point).ToList();
                            if (placedAlong.Count != 3 || !new[] {8000,11000,14000}.All(x => placedAlong.Any(b => b.Position.DistanceTo(new Point3d(x,0,0)) < 1e-7)))
                                throw new InvalidOperationException("Sidebar along-path measured placement failed.");
                        }
                        File.AppendAllText(path,"Along-path sidebar: block, two measured points, then path passed." + Environment.NewLine);
                        stage = 6;
                        alongEnded = false;
                        originalSnap = Application.GetSystemVariable("OSMODE");
                        originalSnapCoordinates = Application.GetSystemVariable("OSNAPCOORD");
                        Application.SetSystemVariable("OSMODE", 512);
                        Application.SetSystemVariable("OSNAPCOORD", 0);
                        menu.Controls.OfType<Button>().Single(b => b.Text == "沿线阵列").PerformClick();
                        doc.SendStringToExecute("6150,0\n\nW\n9000,0\n500\n9000,20\n", true, false, false);
                    }
                    else if (stage == 6 && alongEnded)
                    {
                        var nearestRestored = Convert.ToInt32(Application.GetSystemVariable("OSMODE")) == 512;
                        RestoreSnaps();
                        using (var tx = doc.Database.TransactionManager.StartOpenCloseTransaction())
                        {
                            var model = Drawing.Model(doc.Database, tx);
                            var positions = model.Cast<ObjectId>().Select(id => tx.GetObject(id,OpenMode.ForRead)).OfType<BlockReference>()
                                .Select(block => block.Position).ToArray();
                            if (!nearestRestored || !new[] { 8000, 11000, 14000 }.All(x =>
                                    positions.Any(p => p.DistanceTo(new Point3d(x,500,0)) < 1e-7)))
                                throw new InvalidOperationException("Direct W mode must use the clicked side near the path and restore running snaps.");
                        }
                        File.AppendAllText(path,"Offset sidebar: W enters immediately, near-path side pick placed 3 blocks with running snaps restored." + Environment.NewLine);
                        stage = 2;
                        File.AppendAllText(path, "Tree placement passed." + Environment.NewLine);
                        menu.Controls.OfType<Button>().Single(b => b.Text.EndsWith("灌木地被")).PerformClick();
                        menu.Controls.OfType<Button>().Single(b => b.Text == "提取选择区域").PerformClick();
                        doc.SendStringToExecute("_All\n\n", true, false, false);
                    }
                    else if (stage == 2 && bedsEnded)
                    {
                        using (var tx = doc.Database.TransactionManager.StartTransaction())
                        using (var survey = Survey.Read(doc.Database, tx, Drawing.Model(doc.Database, tx), Drawing.ReadSettings(doc.Database, tx)))
                        {
                            if (survey.TemporaryCount == 0) throw new InvalidOperationException("Expected extracted boundaries.");
                        }
                        File.AppendAllText(path, "PASS: sidebar placement and extraction." + Environment.NewLine);
                        stage = 7;
                        menu.Controls.OfType<Button>().Single(b => b.Text.EndsWith("乔木灌木")).PerformClick();
                        menu.Controls.OfType<Button>().Single(b => b.Text == "苗木标注").PerformClick();
                        doc.SendStringToExecute("_non\n2001,2001\n_non\n2400,3800\n (princ)\n", true, false, false);
                    }
                    else if (stage == 7 && pointLabelsEnded == 1)
                    {
                        stage = 8;
                        originalOrtho = Application.GetSystemVariable("ORTHOMODE");
                        using (var view = doc.Editor.GetCurrentView()) originalTwist = view.ViewTwist;
                        SetTwist(-Math.PI / 6);
                        Application.SetSystemVariable("ORTHOMODE", 1);
                        menu.Controls.OfType<Button>().Single(b => b.Text == "苗木标注").PerformClick();
                        doc.SendStringToExecute("_non\n3001,3001\n_non\n3500,4600\n_non\n6500,6200\n", true, false, false);
                    }
                    else if (stage == 8 && pointLabelsEnded == 2)
                    {
                        using (var tx = doc.Database.TransactionManager.StartOpenCloseTransaction())
                        {
                            var leaders = Drawing.Model(doc.Database, tx).Cast<ObjectId>()
                                .Select(id => tx.GetObject(id, OpenMode.ForRead)).OfType<MLeader>()
                                .OrderBy(leader => leader.GetFirstVertex(0).X).ToArray();
                            var elbow = new Point3d(3500, 4600, 0);
                            var axis = new Vector3d(Math.Sqrt(3) / 2, 0.5, 0);
                            var expectedEnd = elbow + axis * new Vector3d(3000, 1600, 0).DotProduct(axis);
                            if (leaders.Length != 2 || leaders.Any(leader => Math.Abs(leader.ArrowSize - leader.TextHeight * 0.35) > 1e-7) ||
                                leaders[0].GetFirstVertex(0).DistanceTo(new Point3d(2000, 2000, 0)) > 1e-7 ||
                                leaders[0].GetVertex(0, 1).DistanceTo(new Point3d(2400, 2000, 0)) > 1e-7 ||
                                Math.Abs(ViewLabelGeometry.End(leaders[0], 0).Y - 2000) > 1e-7 ||
                                leaders[1].GetFirstVertex(0).DistanceTo(new Point3d(3000, 3000, 0)) > 1e-7 ||
                                leaders[1].GetVertex(0, 1).DistanceTo(elbow) > 1e-7 ||
                                ViewLabelGeometry.End(leaders[1], 0).DistanceTo(expectedEnd) > 1e-7)
                                throw new InvalidOperationException("Unexpected sidebar point-label geometry: " + string.Join("; ",
                                    leaders.Select(leader => leader.GetFirstVertex(0) + " / " + leader.GetVertex(0, 1) +
                                        " / " + ViewLabelGeometry.End(leader, 0))));
                            rotatedLabel = leaders[1].ObjectId;
                            rotationLength = elbow.DistanceTo(expectedEnd);
                        }
                        RestoreLabelView();
                        File.AppendAllText(path, "PASS: crown point picks, space completion and three-point placement in a 30-degree twisted view with Ortho on." + Environment.NewLine);
                        stage = 11;
                        doc.SendStringToExecute("(progn (vl-load-com) " +
                            "(setq lc-r (vl-catch-all-apply 'vla-put-TextRotation " +
                            "(list (vlax-ename->vla-object (handent \"" + rotatedLabel.Handle + "\")) 0.8726646259971648))) " +
                            "(setq lc-f (open (strcat (getvar \"DWGPREFIX\") \"native-rotation.txt\") \"w\")) " +
                            "(write-line (if (vl-catch-all-error-p lc-r) (vl-catch-all-error-message lc-r) \"OK\") lc-f) " +
                            "(close lc-f) (princ))\n", true, false, false);
                    }
                    else if (stage == 11 && File.Exists(rotationLog))
                    {
                        var result = File.ReadAllText(rotationLog).Trim();
                        if (result != "OK") throw new InvalidOperationException("ActiveX rotation failed: " + result);
                        using (var tx = doc.Database.TransactionManager.StartOpenCloseTransaction())
                        {
                            var leader = (MLeader)tx.GetObject(rotatedLabel, OpenMode.ForRead);
                            var bend = new Point3d(3500, 4600, 0);
                            var axis = Vector3d.XAxis.RotateBy(50 * Math.PI / 180, Vector3d.ZAxis);
                            var end = bend + axis * rotationLength;
                            if (leader.GetFirstVertex(0).DistanceTo(new Point3d(3000, 3000, 0)) > 1e-7 ||
                                leader.GetVertex(0, 1).DistanceTo(bend) > 1e-7 ||
                                ViewLabelGeometry.End(leader, 0).DistanceTo(end) > 1e-7)
                                throw new InvalidOperationException("Native 50-degree rotation must pivot about the bend. Actual end " +
                                    ViewLabelGeometry.End(leader, 0) + ", expected " + end);
                        }
                        File.AppendAllText(path, "PASS: native TextRotation at 50 degrees pivots the underline about the second point." + Environment.NewLine);
                        using (doc.LockDocument())
                        using (var tx = doc.Database.TransactionManager.StartTransaction())
                        {
                            var leader = (MLeader)tx.GetObject(rotatedLabel, OpenMode.ForWrite);
                            var bend = leader.GetVertex(0, 1);
                            var axis = ViewLabelGeometry.Axis(leader);
                            var index = new IntegerCollection(new[] { 2 });
                            leader.MoveGripPointsAt(index, bend - ViewLabelGeometry.End(leader, 0));
                            var grips = new Point3dCollection();
                            leader.GetGripPoints(grips, new IntegerCollection(), new IntegerCollection());
                            if (grips.Count != 3 || grips[2].DistanceTo(grips[1]) < 1e-7)
                                throw new InvalidOperationException("The collapsed endpoint grip must remain selectable.");
                            var opposite = bend - axis * 200;
                            leader.MoveGripPointsAt(index, opposite - grips[2]);
                            if (ViewLabelGeometry.End(leader, 0).DistanceTo(opposite) > 1e-7)
                                throw new InvalidOperationException("The desktop grip dispatcher failed to stretch past the bend.");
                            tx.Commit();
                        }
                        File.AppendAllText(path, "PASS: desktop grip dispatcher, distinct collapsed grip, and second drag past the bend." + Environment.NewLine);
                        stage = 9;
                        menu.Controls.OfType<Button>().Single(b => b.Text == "+ 设置").PerformClick();
                        menu.Controls.OfType<Button>().Single(b => b.Text == "绘图设置").PerformClick();
                    }
                    else if (stage == 9 && settingsEnded)
                    {
                        stage = 10;
                        doc.SendStringToExecute("LC_TEST_REFRESH\n", true, false, false);
                    }
                    else if (stage == 10 && refreshed)
                    {
                        using (var tx = doc.Database.TransactionManager.StartOpenCloseTransaction())
                        {
                            var settings = Drawing.ReadSettings(doc.Database, tx);
                            var leaders = Drawing.Model(doc.Database, tx).Cast<ObjectId>()
                                .Select(id => tx.GetObject(id, OpenMode.ForRead)).OfType<MLeader>().ToArray();
                            if (!settings.ShowTreeLabelUnits || settings.ShowGroundCoverLabelUnits ||
                                settings.ArrowStyle != LabelArrow.Cross || leaders.Length != 2)
                                throw new InvalidOperationException("The unit and arrow settings were not saved.");
                            foreach (var leader in leaders)
                            using (var text = leader.MText)
                                if (text.Contents != "香樟 1 株" || text.ColorIndex != 7 ||
                                    Math.Abs(leader.ArrowSize - leader.TextHeight * 0.7) > 1e-7 ||
                                    ((BlockTableRecord)tx.GetObject(leader.ArrowSymbolId, OpenMode.ForRead)).Name != "-0LS_标注_十字")
                                    throw new InvalidOperationException("Refreshed trees must use the chosen unit and arrow symbol.");
                        }
                        File.AppendAllText(path, "PASS: independent tree and ground cover units, the five arrow choices and native cross after refresh." + Environment.NewLine);
                        stage = 12;
                        menu.Controls.OfType<Button>().Single(b => b.Text == "+ 乔木灌木").PerformClick();
                        menu.Controls.OfType<Button>().Single(b => b.Text == "苗木标注").PerformClick();
                        doc.SendStringToExecute("_non\n6001,1\n_non\n6400,1500\n_non\n8000,1500\n", true, false, false);
                    }
                    else if (stage == 12 && pointLabelsEnded == 3)
                    {
                        using (var tx = doc.Database.TransactionManager.StartOpenCloseTransaction())
                        {
                            var settings = Drawing.ReadSettings(doc.Database, tx);
                            var entities = Drawing.Model(doc.Database, tx).Cast<ObjectId>().Select(id => tx.GetObject(id, OpenMode.ForRead)).ToArray();
                            var sample = entities.OfType<BlockReference>().Single(block => block.Position.X == 6000);
                            sampleId = sample.ObjectId;
                            if (Drawing.ReadItem(sample, tx, settings) != null ||
                                !entities.OfType<MLeader>().Any(leader => leader.GetFirstVertex(0) == new Point3d(6000, 0, 0)))
                                throw new InvalidOperationException("The original legend sample must be directly labelable.");
                        }
                        stage = 13;
                        menu.Controls.OfType<Button>().Single(b => b.Text == "折线标注").PerformClick();
                        doc.SendStringToExecute("_non\n7001,1\n_non\n6001,1\n\n_non\n6700,-1800\n_non\n9200,-1800\n", true, false, false);
                    }
                    else if (stage == 13 && chainEnded)
                    {
                        using (var tx = doc.Database.TransactionManager.StartOpenCloseTransaction())
                        {
                            var settings = Drawing.ReadSettings(doc.Database, tx);
                            var leader = Drawing.Model(doc.Database, tx).Cast<ObjectId>().Select(id => tx.GetObject(id, OpenMode.ForRead))
                                .OfType<MLeader>().Single(l => Drawing.ReadItem(l, tx, settings).CenterChain);
                            var line = (Polyline)PolylineLabelLink.Partner(leader, tx);
                            if (line.NumberOfVertices != 2 || line.StartPoint != new Point3d(7000, 0, 0) ||
                                line.EndPoint != new Point3d(6000, 0, 0) || leader.GetFirstVertex(0) != line.EndPoint || line.ColorIndex != 7)
                                throw new InvalidOperationException("Unexpected sidebar chain order or anchor.");
                            chainId = leader.ObjectId;
                            chainPath = line.ObjectId;
                        }
                        stage = 14;
                        doc.SendStringToExecute("(command \"_.ERASE\" (handent \"" + chainId.Handle + "\") \"\")\n", true, false, false);
                    }
                    else if (stage == 14 && eraseCount == 1)
                    {
                        if (!chainId.IsErased || !chainPath.IsErased || sampleId.IsErased)
                            throw new InvalidOperationException("Erasing the group label must erase its path while keeping the plant.");
                        stage = 15;
                        doc.SendStringToExecute("_.U\n", true, false, false);
                    }
                    else if (stage == 15 && undoEnded)
                    {
                        if (chainId.IsErased || chainPath.IsErased)
                            throw new InvalidOperationException("A single native undo must restore both the path and leader. Leader " +
                                chainId.IsErased + ", path " + chainPath.IsErased);
                        stage = 16;
                        doc.SendStringToExecute("(command \"_.ERASE\" (handent \"" + chainPath.Handle + "\") \"\")\n", true, false, false);
                    }
                    else if (stage == 16 && eraseCount == 2)
                    {
                        if (!chainId.IsErased || !chainPath.IsErased || sampleId.IsErased)
                            throw new InvalidOperationException("Erasing the path must erase the group label while keeping the plant.");
                        File.AppendAllText(path, "PASS: original catalog sample, sidebar ordered two-tree chain, native erase both ways and single undo." + Environment.NewLine);
                        originalSnap = Application.GetSystemVariable("OSMODE");
                        originalSnapCoordinates = Application.GetSystemVariable("OSNAPCOORD");
                        Application.SetSystemVariable("OSMODE", 512);
                        Application.SetSystemVariable("OSNAPCOORD", 0);
                        stage = 17;
                        menu.Controls.OfType<Button>().Single(b => b.Text == "弧线标注").PerformClick();
                        doc.SendStringToExecute("7001,1\n6001,1\n\n6500,-35\n_non\n6300,-1500\n_non\n8500,-1500\n", true, false, false);
                    }
                    else if (stage == 17 && arcEnded)
                    {
                        if (Convert.ToInt32(Application.GetSystemVariable("OSMODE")) != 512)
                            throw new InvalidOperationException("Arc labeling must restore running snaps.");
                        RestoreSnaps();
                        using (var tx = doc.Database.TransactionManager.StartOpenCloseTransaction())
                        {
                            var settings = Drawing.ReadSettings(doc.Database, tx);
                            var leader = Drawing.Model(doc.Database, tx).Cast<ObjectId>()
                                .Select(id => tx.GetObject(id, OpenMode.ForRead)).OfType<MLeader>()
                                .Single(l => Drawing.ReadItem(l, tx, settings)?.ArcSide == 1);
                            var line = (Polyline)PolylineLabelLink.Partner(leader, tx);
                            if (line.GetBulgeAt(0) >= 0 || line.GetPointAtParameter(0.5).Y >= 0 ||
                                line.StartPoint != new Point3d(7000, 0, 0) || line.EndPoint != new Point3d(6000, 0, 0) ||
                                leader.GetFirstVertex(0) != line.EndPoint || line.ColorIndex != 7)
                                throw new InvalidOperationException("Expected a bulged path toward the freely picked side and a last-tree leader.");
                        }
                        File.AppendAllText(path, "PASS: sidebar arc preview prompt, free crown and side picks with running Nearest configured, native bulged polyline and last-tree leader." + Environment.NewLine);
                        stage = 18;
                        menu.Controls.OfType<Button>().Single(b => b.Text == "更改基点").PerformClick();
                        doc.SendStringToExecute("(handent \"" + sampleId.Handle + "\")\n_non\n6090,45,0\n", true, false, false);
                    }
                    else if (stage == 18 && baseEnded)
                    {
                        using (var tx = doc.Database.TransactionManager.StartOpenCloseTransaction())
                        {
                            var sample = (BlockReference)tx.GetObject(sampleId, OpenMode.ForRead);
                            var center = Point3d.Origin.TransformBy(sample.BlockTransform);
                            if (sample.Position != new Point3d(6090, 45, 0) || center != new Point3d(6000, 0, 0))
                                throw new InvalidOperationException("The new base grip must move to the picked point while the geometry retains its center.");
                        }
                        File.AppendAllText(path, "PASS: sidebar block base command changed the insertion point without moving the sample geometry." + Environment.NewLine);
                        stage = 19;
                        undoEnded = false;
                        doc.SendStringToExecute("_.U\n", true, false, false);
                    }
                    else if (stage == 19 && undoEnded)
                    {
                        using (var tx = doc.Database.TransactionManager.StartOpenCloseTransaction())
                        {
                            var sample = (BlockReference)tx.GetObject(sampleId, OpenMode.ForRead);
                            if (sample.Position != new Point3d(6000, 0, 0) || Point3d.Origin.TransformBy(sample.BlockTransform) != sample.Position)
                                throw new InvalidOperationException("Native undo must restore the base point and retain the original geometry.");
                        }
                        File.AppendAllText(path, "PASS: a single native undo reverted the block base change." + Environment.NewLine);
                        using (doc.LockDocument())
                        using (var tx = doc.Database.TransactionManager.StartTransaction())
                        {
                            var sample = (BlockReference)tx.GetObject(sampleId, OpenMode.ForRead);
                            var model = Drawing.Model(doc.Database, tx);
                            firstBoxTree = Drawing.Append(model, tx, new BlockReference(new Point3d(6280, 900, 0), sample.BlockTableRecord), sample.LayerId).ObjectId;
                            secondBoxTree = Drawing.Append(model, tx, new BlockReference(new Point3d(6530, 900, 0), sample.BlockTableRecord), sample.LayerId).ObjectId;
                            var text = new MText { Contents = "Existing reserved annotation", TextHeight = 250, Location = new Point3d(4350, 1160, 0) };
                            existingBoxText = Drawing.Append(model, tx, text, doc.Database.LayerZero).ObjectId;
                            tx.Commit();
                        }
                        stage = 20;
                        doc.SendStringToExecute("_.ZOOM\n_W\n4000,150\n8100,1700\n", true, false, false);
                        menu.Controls.OfType<Button>().Single(b => b.Text == "框选标注").PerformClick();
                        doc.SendStringToExecute("_W\n6000,650\n6800,1150\n\n", true, false, false);
                    }
                    else if (stage == 20 && boxEnded)
                    {
                        using (var tx = doc.Database.TransactionManager.StartOpenCloseTransaction())
                        {
                            var settings = Drawing.ReadSettings(doc.Database, tx);
                            var leader = Drawing.Model(doc.Database, tx).Cast<ObjectId>()
                                .Select(id => tx.GetObject(id, OpenMode.ForRead)).OfType<MLeader>().Single(l =>
                                    Drawing.ReadItem(l, tx, settings).Sources.Contains(firstBoxTree.Handle.ToString()));
                            var item = Drawing.ReadItem(leader, tx, settings);
                            var obstacle = ((MText)tx.GetObject(existingBoxText, OpenMode.ForRead)).GeometricExtents;
                            using (var text = leader.MText)
                            {
                                var bounds = text.GeometricExtents;
                                if (!item.Sources.Contains(secondBoxTree.Handle.ToString()) || !item.CenterChain ||
                                    PolylineLabelLink.Partner(leader, tx) == null ||
                                    bounds.MinPoint.X < obstacle.MaxPoint.X && bounds.MaxPoint.X > obstacle.MinPoint.X &&
                                    bounds.MinPoint.Y < obstacle.MaxPoint.Y && bounds.MaxPoint.Y > obstacle.MinPoint.Y)
                                    throw new InvalidOperationException("Sidebar box label must group nearby matching plants and avoid existing text.");
                            }
                        }
                        File.AppendAllText(path, "PASS: sidebar box-selection grouped two original plants and laid out clear of existing text." + Environment.NewLine);
                        using (doc.LockDocument())
                        using (var tx = doc.Database.TransactionManager.StartTransaction())
                        {
                            var first = (BlockReference)tx.GetObject(firstBoxTree, OpenMode.ForRead);
                            thirdBoxTree = Drawing.Append(Drawing.Model(doc.Database, tx), tx,
                                new BlockReference(new Point3d(6500, 1450, 0), first.BlockTableRecord), first.LayerId).ObjectId;
                            tx.Commit();
                        }
                        stage = 21;
                        menu.Controls.OfType<Button>().Single(b => b.Text == "查找图块").PerformClick();
                        doc.SendStringToExecute("_W\n6000,650\n6800,1640\n\n", true, false, false);
                    }
                    else if (stage >= 21 && System.Windows.Forms.Application.OpenForms.OfType<BlockFinderForm>().SingleOrDefault() is BlockFinderForm finder)
                    {
                        var layout = finder.Controls.OfType<TableLayoutPanel>().Single();
                        var tree = layout.Controls.OfType<TreeView>().Single();
                        var search = layout.Controls.OfType<TableLayoutPanel>().SelectMany(p => p.Controls.OfType<TextBox>()).Single();
                        var root = tree.Nodes.Cast<TreeNode>().Single();
                        if (root.Text != "香樟 [3]" || root.Nodes.Count != 3)
                            throw new InvalidOperationException("Tree should show the selected legend group with three individual entries.");
                        var markerStore = typeof(BlockFinderForm).GetField("markers", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(finder);
                        var rings = (System.Collections.Generic.List<Polyline>)typeof(BlockFindMarkers)
                            .GetField("rings", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(markerStore);
                        var click = typeof(TreeView).GetMethod("OnNodeMouseClick", BindingFlags.NonPublic | BindingFlags.Instance);
                        void Locate(TreeNode node, Keys modifiers = Keys.None)
                        {
                            var original = new byte[256];
                            if (!GetKeyboardState(original)) throw new InvalidOperationException("Cannot read test keyboard state.");
                            var active = (byte[])original.Clone();
                            active[0x10] = (byte)((modifiers & Keys.Shift) != 0 ? 0x80 : 0);
                            active[0x11] = (byte)((modifiers & Keys.Control) != 0 ? 0x80 : 0);
                            try
                            {
                                if (!SetKeyboardState(active) || (Control.ModifierKeys & (Keys.Control | Keys.Shift)) != modifiers)
                                    throw new InvalidOperationException("Cannot drive test keyboard modifiers.");
                                click.Invoke(tree, new object[] { new TreeNodeMouseClickEventArgs(node,
                                    MouseButtons.Left, 1, node.Bounds.X + 2, node.Bounds.Y + 2) });
                            }
                            finally { SetKeyboardState(original); }
                        }
                        double Height()
                        {
                            using (var view = doc.Editor.GetCurrentView()) return view.Height;
                        }
                        double[] Diameters() => rings.Select(ring => ring.GetPoint3dAt(0).DistanceTo(ring.GetPoint3dAt(1))).ToArray();
                        bool CorrectStroke(double height)
                        {
                            var pixels = ((Point2d)Application.GetSystemVariable("SCREENSIZE")).Y;
                            return rings.Count == 3 && rings.All(ring =>
                                Math.Abs(ring.GetStartWidthAt(0) * pixels / height - BlockFindMarkers.WidthPixels) < 0.01);
                        }
                        if (stage == 21)
                        {
                            using (var tx = doc.Database.TransactionManager.StartOpenCloseTransaction())
                                finderEntityCount = Drawing.Model(doc.Database, tx).Cast<ObjectId>().Count();
                            Locate(root);
                            finderGroupHeight = Height();
                            if (!CorrectStroke(finderGroupHeight) || rings.Any(ring => !ring.ObjectId.IsNull || ring.Transparency.Alpha != 128))
                                throw new InvalidOperationException("Group zoom must show three translucent rings with a fixed screen stroke.");
                            root.Expand();
                            Locate(root.Nodes[0]);
                            using (var view = doc.Editor.GetCurrentView())
                                if (view.Height >= finderGroupHeight || Math.Abs(view.CenterPoint.X - 6280) > 1e-5 || Math.Abs(view.CenterPoint.Y - 900) > 1e-5)
                                    throw new InvalidOperationException("Child zoom must center and magnify the individual plant.");
                            if (rings.Count != 1) throw new InvalidOperationException("Individual zoom must replace group markers with one ring.");
                            search.Text = "不存在的图块";
                            if (rings.Count != 0 || tree.Nodes.Count != 0) throw new InvalidOperationException("Changing the search must clear the previous location.");
                            search.Text = "香樟";
                            Locate(tree.Nodes.Cast<TreeNode>().Single());
                            finderGroupHeight = Height();
                            finderDiameters = Diameters();
                            stage = 22;
                            finderZoomDeadline = DateTime.UtcNow.AddSeconds(8);
                            doc.SendStringToExecute("_.ZOOM\n2X\n", true, false, false);
                            return;
                        }

                        var currentHeight = Height();
                        var expectedHeight = stage == 22 ? finderGroupHeight / 2 : finderGroupHeight * 2;
                        if (Math.Abs(currentHeight - expectedHeight) > 1e-5 || !CorrectStroke(currentHeight) ||
                            Diameters().Zip(finderDiameters, (size, original) => Math.Abs(size - original)).Any(delta => delta > 1e-6))
                        {
                            if (DateTime.UtcNow < finderZoomDeadline) return;
                            throw new InvalidOperationException("Zoom must scale the screen diameter and preserve the stroke width in pixels.");
                        }
                        if (stage == 22)
                        {
                            stage = 23;
                            finderZoomDeadline = DateTime.UtcNow.AddSeconds(8);
                            doc.SendStringToExecute("_.ZOOM\n0.25X\n", true, false, false);
                            return;
                        }
                        File.AppendAllText(path, "PASS: finder ring diameter follows native zoom, with constant screen stroke width." + Environment.NewLine);
                        root.Expand();
                        Locate(root.Nodes[0]);
                        Locate(root.Nodes[2], Keys.Control);
                        if (rings.Count != 2) throw new InvalidOperationException("Ctrl must select separate children.");
                        Locate(root.Nodes[0], Keys.Control);
                        if (rings.Count != 1) throw new InvalidOperationException("Ctrl must toggle a selected child off.");
                        Locate(root.Nodes[0]);
                        Locate(root.Nodes[2], Keys.Shift);
                        if (rings.Count != 3) throw new InvalidOperationException("Shift must select the whole visible range.");
                        Locate(root);
                        Locate(root.Nodes[0], Keys.Control);
                        if (rings.Count != 3) throw new InvalidOperationException("A group and its child must not duplicate markers.");
                        Locate(root.Nodes[0]);
                        Locate(root.Nodes[2], Keys.Control);
                        layout.Controls.OfType<TableLayoutPanel>().SelectMany(panel => panel.Controls.OfType<Button>())
                            .Single(button => button.Text == "选择").PerformClick();
                        var implied = doc.Editor.SelectImplied();
                        if (!finder.IsDisposed || implied.Status != Autodesk.AutoCAD.EditorInput.PromptStatus.OK ||
                            !implied.Value.GetObjectIds().OrderBy(id => id.Handle.Value).SequenceEqual(new[] { firstBoxTree, thirdBoxTree }))
                            throw new InvalidOperationException("Select must close the finder and transfer the chosen plants to the CAD selection.");
                        using (var tx = doc.Database.TransactionManager.StartOpenCloseTransaction())
                            if (rings.Count != 0 || Drawing.Model(doc.Database, tx).Cast<ObjectId>().Count() != finderEntityCount)
                                throw new InvalidOperationException("Closing must remove transient markers without adding drawing entities.");
                        File.AppendAllText(path, "PASS: finder Ctrl and Shift multi-selection, duplicate prevention, CAD selection handoff and marker cleanup." + Environment.NewLine);
                        stage = -1;
                        Application.Idle -= idle;
                        doc.SendStringToExecute("_.QUIT\n_N\n", true, false, false);
                    }
                }
                catch (System.Exception error)
                {
                    RestoreSnaps();
                    RestoreLabelView();
                    File.AppendAllText(path, "FAIL: " + error);
                    stage = -1;
                        Application.Idle -= idle;
                    doc.SendStringToExecute("_.QUIT\n_N\n", true, false, false);
                }
                finally { testing = false; }
            };
            using (var tx = doc.Database.TransactionManager.StartTransaction())
            {
                var blocks = (BlockTable)tx.GetObject(doc.Database.BlockTableId, OpenMode.ForWrite);
                var def = new BlockTableRecord { Name = "TreeSample" };
                blocks.Add(def);
                tx.AddNewlyCreatedDBObject(def, true);
                Drawing.Append(def, tx, new Circle(Point3d.Origin, Vector3d.ZAxis, 150), doc.Database.LayerZero);
                var version = 1;
                using (var linePreview = new LabelPathPreview(7))
                {
                    linePreview.Append(new Point3d(1000, 2000, 0));
                    if (linePreview.Visible) throw new InvalidOperationException("A preview cannot draw a segment from a single plant.");
                    linePreview.Append(new Point3d(2100, 2700, 0));
                    if (!linePreview.Visible) throw new InvalidOperationException("The second plant must display the first preview segment.");
                    linePreview.Append(new Point3d(4300, 1900, 0));
                    linePreview.Bulge(1);
                    linePreview.Bulge(-1);
                    if (!linePreview.Visible) throw new InvalidOperationException("The preview must stay visible while extending and changing arc direction.");
                }
                File.AppendAllText(path, "PASS: native transient path displayed on the second plant, extended on the third and switched arc directions." + Environment.NewLine);
                using (var cursor = new CursorBlock(doc.Editor, () => new BlockReference(Point3d.Origin, def.ObjectId)
                    { ScaleFactors = new Scale3d(version), Rotation = 0.5 }, () => version))
                {
                    var first = new Point3d(1000,2000,0);
                    var second = new Point3d(3000,2500,0);
                    if (!cursor.MoveTo(first) || !cursor.MoveTo(second)) throw new InvalidOperationException("CAD transient draw failed.");
                    version = 2;
                    if (!cursor.MoveTo(second)) throw new InvalidOperationException("CAD transient replacement failed.");
                    using (var result = cursor.At(second))
                        if (result.Position != second || result.BlockTableRecord != def.ObjectId ||
                            result.ScaleFactors.X != 2 || Math.Abs(result.Rotation-0.5) > 1e-8)
                            throw new InvalidOperationException("Placement transform differs from preview.");
                }
                Drawing.Append(Drawing.Model(doc.Database,tx),tx,new Line(new Point3d(8000,0,0),new Point3d(14000,0,0)),doc.Database.LayerZero);
                foreach (var x in new[] { 6000, 7000 })
                    Drawing.AppendBlock(Drawing.Model(doc.Database, tx), tx, new BlockReference(new Point3d(x,0,0), def.ObjectId), doc.Database.LayerZero);
                foreach (var box in new[] { new[] { 0, 0, 4000, 3000 }, new[] { 1000, 1000, 2000, 2000 } })
                {
                    var poly = new Polyline(4);
                    foreach (var pt in new[] { new Point2d(box[0],box[1]), new Point2d(box[2],box[1]), new Point2d(box[2],box[3]), new Point2d(box[0],box[3]) })
                        poly.AddVertexAt(poly.NumberOfVertices, pt, 0, 0, 0);
                    poly.Closed = true;
                    Drawing.Append(Drawing.Model(doc.Database, tx), tx, poly, doc.Database.LayerZero);
                }
                tx.Commit();
            }
            doc.Editor.Command("_.ZOOM", "_E");
            Sidebar.Open();
            File.WriteAllText(path, "Palette opened." + Environment.NewLine);
            Application.Idle += idle;
        }
    }
}
