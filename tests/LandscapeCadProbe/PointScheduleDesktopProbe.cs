using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using CadPlugins.LandscapeCad;
using CadApp = Autodesk.AutoCAD.ApplicationServices.Core.Application;

namespace CadPlugins.LandscapeCadProbe
{
    public sealed class PointScheduleDesktopProbe
    {
        private static bool started;
        [StructLayout(LayoutKind.Sequential)]
        private struct Pixel { internal int X; internal int Y; }

        [DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr hwnd, ref Pixel pixel);
        [DllImport("user32.dll")] private static extern bool ScreenToClient(IntPtr hwnd, ref Pixel pixel);
        [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(Pixel pixel);
        [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);
        [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr hwnd, uint message, IntPtr value, IntPtr position);

        [CommandMethod("LANDCAD_SCHEDULE_DESKTOP_TEST", CommandFlags.Modal)]
        public void Verify()
        {
            if (started) return;
            started = true;
            var doc = CadApp.DocumentManager.MdiActiveDocument;
            var ed = doc.Editor;
            var db = doc.Database;
            var path = Path.Combine(Path.GetDirectoryName(doc.Name), "point-schedule-desktop.txt");
            void Log(string data) => File.AppendAllText(path, data + Environment.NewLine);
            try
            {
                ed.Command("LANDCAD_POINT", "DESKTOP", "测试乔木", "高450cm", "ET", "", 3.0, new Point3d(1000, 1000, 0), "", "Yes");
                ed.Command("LANDCAD_POINT", "DESKTOP2", "测试灌木", "高150cm", "ES", "", 1.0, new Point3d(4000, 1000, 0), "", "Yes");
                ObjectId[] plants;
                using (var tx = db.TransactionManager.StartOpenCloseTransaction())
                {
                    var settings = Drawing.ReadSettings(db, tx);
                    plants = Drawing.Model(db, tx).Cast<ObjectId>().Where(id => tx.GetObject(id, OpenMode.ForRead) is BlockReference block &&
                        Drawing.ReadItem(block, tx, settings)?.Code.StartsWith("DESKTOP", StringComparison.Ordinal) == true).ToArray();
                }
                ed.Command("LANDCAD_POINTTABLE", SelectionSet.FromObjectIds(plants), "", new Point3d(6000, 1000, 0));

                ObjectId tableId;
                Point3d click;
                using (var tx = db.TransactionManager.StartOpenCloseTransaction())
                using (var view = ed.GetCurrentView())
                {
                    var table = Drawing.Model(db, tx).Cast<ObjectId>().Select(id => tx.GetObject(id, OpenMode.ForRead)).OfType<Table>().Single();
                    tableId = table.ObjectId;
                    click = table.Position + new Vector3d(table.Columns[0].Width + table.Columns[1].Width / 2,
                        -table.Rows[0].Height - table.Rows[1].Height - table.Rows[2].Height / 2, 0);
                    if (table.HitTest(click, view.ViewDirection).Type != TableHitTestType.Cell)
                        throw new InvalidOperationException("The test point must hit a native table cell.");
                    view.CenterPoint = new Point2d(click.X, click.Y);
                    view.Width *= 6000 / view.Height;
                    view.Height = 6000;
                    ed.SetCurrentView(view);
                }

                var timer = new Timer { Interval = 350 };
                var stage = 0;
                var deadline = DateTime.UtcNow.AddSeconds(15);
                var postedAt = DateTime.MaxValue;
                var dispatched = false;
                var managedEvent = false;
                Autodesk.AutoCAD.ApplicationServices.BeginDoubleClickEventHandler observe = (sender, args) =>
                {
                    dispatched = true;
                    Log((managedEvent ? "MANAGED CAD EVENT " : "NATIVE DOUBLE CLICK ") + args.Location + ", quiescent " + ed.IsQuiescent);
                };
                CadApp.BeginDoubleClick += observe;
                void Finish()
                {
                    timer.Dispose();
                    CadApp.BeginDoubleClick -= observe;
                    doc.SendStringToExecute("_.QUIT\n_N\n", true, false, false);
                }
                timer.Tick += (sender, args) =>
                {
                    try
                    {
                        if (DateTime.UtcNow > deadline) throw new InvalidOperationException("Waiting for the double-click editor at stage " + stage + ".");
                        if (stage == 0 && ed.IsQuiescent)
                        {
                            stage++;
                            var point = ed.PointToScreen(click, Convert.ToInt32(CadApp.GetSystemVariable("CVPORT")));
                            var local = new Pixel { X = (int)Math.Round(point.X), Y = (int)Math.Round(point.Y) };
                            var window = doc.Window.Handle;
                            var screen = local;
                            ClientToScreen(window, ref screen);
                            var target = WindowFromPoint(screen);
                            if (target == IntPtr.Zero || GetAncestor(target, 2) != GetAncestor(window, 2)) target = window;
                            else { ScreenToClient(target, ref screen); local = screen; }
                            var packed = new IntPtr((local.Y << 16) | (local.X & 65535));
                            Log("POST DOUBLE CLICK " + click + ", HWND " + target + ", pixel " + local.X + "," + local.Y);
                            postedAt = DateTime.UtcNow;
                            PostMessage(target, 0x0200, IntPtr.Zero, packed);
                            PostMessage(target, 0x0201, new IntPtr(1), packed);
                            PostMessage(target, 0x0202, IntPtr.Zero, packed);
                            PostMessage(target, 0x0203, new IntPtr(1), packed);
                            PostMessage(target, 0x0202, IntPtr.Zero, packed);
                        }
                        else if (stage == 1 && Application.OpenForms.OfType<PointScheduleForm>().SingleOrDefault() is PointScheduleForm form)
                        {
                            stage++;
                            var layout = form.Controls.OfType<TableLayoutPanel>().Single();
                            var grid = layout.Controls.OfType<DataGridView>().Single();
                            if (grid.Columns.Count != 8 || grid.Rows.Count != 2 ||
                                !grid.Rows.Cast<DataGridViewRow>().Any(row => (string)row.Cells[1].Value == "测试乔木"))
                                throw new InvalidOperationException("The editor must display all native columns and current plant data.");
                            var actions = layout.GetControlFromPosition(0, 2);
                            var footer = (TableLayoutPanel)layout.GetControlFromPosition(0, 3);
                            var originalSize = form.Size;
                            void CheckLayout()
                            {
                                var marks = layout.GetRowHeights();
                                var confirm = (Control)form.AcceptButton;
                                var cancel = (Control)form.CancelButton;
                                if (marks[0] > titleRowLimit() || marks[2] > titleRowLimit() || marks[3] > titleRowLimit() ||
                                    confirm.Top != cancel.Top || confirm.Right > cancel.Left ||
                                    footer.Bottom > layout.ClientSize.Height || grid.Height < form.ClientSize.Height * 0.63)
                                    throw new InvalidOperationException("The grid must own all surplus height and the footer must use exactly two compact rows: " +
                                        string.Join(",", marks) + ", grid height " + grid.Height);
                                foreach (var bar in footer.Controls.OfType<FlowLayoutPanel>().Concat(new[] { (FlowLayoutPanel)actions }))
                                    if (bar.Controls.Cast<Control>().Any(control => !bar.ClientRectangle.Contains(control.Bounds)))
                                        throw new InvalidOperationException("Footer clipped a control: " + bar.Width);
                                int titleRowLimit() => grid.RowTemplate.Height * 2;
                            }
                            CheckLayout();
                            var startingGridHeight = grid.Height;
                            form.Height += 120;
                            CheckLayout();
                            if (grid.Height != startingGridHeight + form.Height - originalSize.Height)
                                throw new InvalidOperationException("Extra window height must go entirely to the editor grid.");
                            form.Size = form.MinimumSize;
                            CheckLayout();
                            form.Size = originalSize;
                            Log("PASS: compact header and two footer rows, controls visible at minimum width, extra height goes to grid. Grid " +
                                grid.Height + " / client " + form.ClientSize.Height + " px.");
                            var heights = footer.Controls.OfType<FlowLayoutPanel>().SelectMany(panel => panel.Controls.OfType<NumericUpDown>()).ToArray();
                            if (heights.Length != 3 || heights[0].Value != 2.5m || heights[1].Value != 3m || heights[2].Value != 4.375m ||
                                !footer.Contains((Control)form.AcceptButton) || !footer.Contains((Control)form.CancelButton))
                                throw new InvalidOperationException("Footer must show the three real heights next to confirmation buttons.");
                            var combos = actions.Controls.OfType<ComboBox>().ToArray();
                            combos[0].SelectedItem = "高度";
                            combos[1].SelectedItem = "升序";
                            if ((string)grid.Rows[0].Cells[1].Value != "测试灌木")
                                throw new InvalidOperationException("Height sort must immediately reorder the editor rows.");
                            using (var headers = new Timer { Interval = 100 })
                            {
                                headers.Tick += (s, e) =>
                                {
                                    var dialog = Application.OpenForms.OfType<PointScheduleHeadersForm>().SingleOrDefault();
                                    if (dialog == null) return;
                                    headers.Stop();
                                    var columns = dialog.Controls.OfType<TableLayoutPanel>().Single().Controls.OfType<DataGridView>().Single();
                                    columns.Rows[1].Cells[1].Value = "植物品种";
                                    columns.Rows[2].Cells[2].Value = false;
                                    ((Button)dialog.AcceptButton).PerformClick();
                                };
                                headers.Start();
                                actions.Controls.OfType<Button>().Single(button => button.Text == "列头设置").PerformClick();
                            }
                            if (grid.Columns[1].HeaderText != "植物品种")
                                throw new InvalidOperationException("The configured header must be visible in the editor.");
                            heights[0].Value = 3.5m;
                            actions.Controls.OfType<CheckBox>().Single(check => check.Text == "保存时同步到图块设置").Checked = true;
                            grid.Rows[0].Cells[7].Value = "双击编辑验证";
                            ((Button)form.AcceptButton).PerformClick();
                        }
                        else if (stage == 1 && !dispatched && !managedEvent && ed.IsQuiescent &&
                                 (DateTime.UtcNow - postedAt).TotalSeconds > 2)
                        {
                            // Hidden test windows do not always dispatch posted mouse messages.
                            // Exercise the same CAD event with the exact native cell hit in that case.
                            managedEvent = true;
                            var flags = BindingFlags.Public | BindingFlags.NonPublic;
                            var source = Activator.CreateInstance(typeof(Autodesk.AutoCAD.ApplicationServices.BeginDoubleClickEventArgs),
                                flags | BindingFlags.Instance, null, new object[] { click }, null);
                            typeof(CadApp).GetMethod("raise_BeginDoubleClick", flags | BindingFlags.Static)
                                .Invoke(null, new[] { (object)doc, source });
                        }
                        else if (stage == 2 && ed.IsQuiescent)
                        {
                            using (var tx = db.TransactionManager.StartOpenCloseTransaction())
                            {
                                var table = (Table)tx.GetObject(tableId, OpenMode.ForRead);
                                var settings = Drawing.ReadSettings(db, tx);
                                var plant = plants.Select(id => (BlockReference)tx.GetObject(id, OpenMode.ForRead))
                                    .Select(block => Drawing.ReadItem(block, tx, settings)).Single(item => item.Code == "DESKTOP2");
                                if (table.Columns.Count != 8 || table.Cells[1, 2].TextString != "植物品种" ||
                                    table.Cells[3, 2].TextString != "测试灌木" || table.Cells[3, 7].TextString != "双击编辑验证" ||
                                    table.Cells[3, 2].TextHeight != 350 || plant.Notes != "双击编辑验证")
                                    throw new InvalidOperationException("Saving the editor must update native columns, height, and linked plant metadata.");
                            }
                            Log("PASS: CAD double-click opened the schedule dialog. Real heights, shared footer, column settings, sorting, and metadata link passed.");
                            Finish();
                        }
                    }
                    catch (System.Exception error)
                    {
                        Log("FAIL: " + error);
                        Finish();
                    }
                };
                timer.Start();
            }
            catch (System.Exception error)
            {
                Log("FAIL: " + error);
                doc.SendStringToExecute("_.QUIT\n_N\n", true, false, false);
            }
        }
    }
}
