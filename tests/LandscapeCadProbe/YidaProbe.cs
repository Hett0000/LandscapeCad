using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using CadPlugins.LandscapeCad;
using CadApp = Autodesk.AutoCAD.ApplicationServices.Application;

namespace CadPlugins.LandscapeCadProbe
{
    public sealed class YidaProbe
    {
        // Run in a disposable drawing alongside a copy of the project's Plants DWG named sample.dwg.
        [CommandMethod("LANDCAD_TEST_YIDA")]
        public void Test()
        {
            var doc = CadApp.DocumentManager.MdiActiveDocument;
            var dir = Path.GetDirectoryName(doc.Name);
            var source = Path.Combine(dir, "sample.dwg");
            var db = doc.Database;
            var ed = doc.Editor;
            var log = Path.Combine(dir, "yida-result.txt");
            try
            {
                int recognized;
                using (var sampleDb = new Database(false,true))
                {
                    sampleDb.ReadDwgFile(source, FileOpenMode.OpenForReadAndAllShare, false, null);
                    using (var tx = sampleDb.TransactionManager.StartOpenCloseTransaction())
                    {
                        var plants = ((BlockTable)tx.GetObject(sampleDb.BlockTableId, OpenMode.ForRead)).Cast<ObjectId>()
                            .Select(id => YidaPlant.Read((BlockTableRecord)tx.GetObject(id,OpenMode.ForRead)))
                            .Where(plant => plant != null).ToList();
                        recognized = plants.Count;
                        if (plants.Single(p => p.Name == "油橄榄").Unit != "丛" ||
                            plants.Single(p => p.Name == "造型油橄榄").Diameter != "D15")
                            throw new InvalidDataException("Sample unit or diameter prefix");
                    }
                }
                ed.Command("LANDCAD_SETUP", 1.0, 100.0, 2.5);
                using (var timer = new Timer { Interval = 150 })
                {
                    timer.Tick += (s,e) => {
                        var form = System.Windows.Forms.Application.OpenForms.OfType<LegendManager>().FirstOrDefault();
                        if (form != null && form.Visible) form.AcceptButton.PerformClick();
                    };
                    timer.Start();
                    ed.Command("LANDCAD_IMPORTPLANT", source, "乌桕B", Point3d.Origin, 0.0, 1.0);
                    ed.Command("LANDCAD_LIBRARY", source, "丛生乌桕", new Point3d(12000,0,0), 0.0, 2.0);
                    ObjectId sample;
                    using (var tx = db.TransactionManager.StartOpenCloseTransaction())
                        sample = Drawing.Model(db,tx).Cast<ObjectId>()
                            .Select(id => tx.GetObject(id,OpenMode.ForRead)).OfType<BlockReference>()
                            .Single(b => b.Position.X == 12000).ObjectId;
                    ed.Command("LANDCAD_BLOCKSET", SelectionSet.FromObjectIds(new[] { sample }), "");
                }
                using (var tx = db.TransactionManager.StartOpenCloseTransaction())
                {
                    var rows = Drawing.ReadSettings(db,tx).Legends;
                    var tree = rows.Single(r => r.Name == "乌桕B");
                    if (tree.Form != "乔木" || tree.Foliage != "落叶" || tree.Diameter != "16" ||
                        tree.Height != "650-700" || tree.Crown != "350-400" || tree.Unit != "株" ||
                        tree.Notes != "容器苗，树形开展，长势好") throw new InvalidDataException("External plant fields");
                    var second = rows.Single(r => r.Name == "丛生乌桕");
                    if (second.Height != "750-800" || second.Crown != "600-650" ||
                        !string.IsNullOrEmpty(second.Diameter)) throw new InvalidDataException("Local plant fields");
                }
                TestManager(ed, dir);
                ed.Command("LANDCAD_LEGEND");
                var picker = PlantPicker.For(doc);
                var list = picker.Controls.OfType<ListBox>().Single();
                var top = picker.Controls.OfType<TableLayoutPanel>().Single(p => p.Dock == DockStyle.Top);
                var numbers = top.Controls.OfType<NumericUpDown>().ToArray();
                var crown = numbers.Single(n => n.DecimalPlaces == 0);
                if (picker.Width != (int)Math.Round(145 * picker.DeviceDpi / 96.0) ||
                    !crown.Enabled || !top.Controls.OfType<RadioButton>().Single(r => r.Text.StartsWith("冠幅")).Checked ||
                    numbers.Single(n => n.DecimalPlaces == 3).Enabled ||
                    list.Items.Count != 2 || list.DrawMode != DrawMode.OwnerDrawFixed) throw new InvalidDataException("Picker layout");
                TestCrownAndOrder(ed,db,list,crown);
                var picture = top.Controls.OfType<PictureBox>().Single();
                var adjacentFilters = top.Controls.OfType<TableLayoutPanel>().Single().Controls.OfType<ComboBox>().ToArray();
                using (var image = new Bitmap(picker.Width, picker.Height))
                {
                    picker.DrawToBitmap(image, new Rectangle(Point.Empty,image.Size));
                    image.Save(Path.Combine(dir,"picker-layout.png"));
                }
                if (picture.Image == null || picture.Height != (int)Math.Round(100 * picker.DeviceDpi / 96.0) ||
                    adjacentFilters.Length != 2 || adjacentFilters[0].Top != adjacentFilters[1].Top ||
                    adjacentFilters.Any(filter => filter.Width < 55 || filter.Right > filter.Parent.ClientSize.Width))
                    throw new InvalidDataException($"Preview {picture.Height}, DPI {picker.DeviceDpi}, filters " +
                        string.Join("; ", adjacentFilters.Select(f => $"{f.Bounds} text {TextRenderer.MeasureText(f.Text, f.Font, Size.Empty, TextFormatFlags.NoPadding).Width}")));
                using (var image = new Bitmap(picker.Width, picker.Height))
                {
                    picker.DrawToBitmap(image, new Rectangle(Point.Empty,image.Size));
                    image.Save(Path.Combine(dir,"picker.png"));
                }
                var width = picker.Width;
                var previewWidth = picture.Image.Width;
                TestPickerDeletion(picker, list, db, ed);
                TestSampleReplacement(db, ed);
                File.WriteAllText(log,"PASS: " + recognized + " recognized plant definitions, external and local registration, plant fields, width " + width +
                    ", per-legend crown from imported dimensions, synchronized order, preview " + previewWidth +
                    " px, adjacent filters, manager layout, undo, width persistence, catalog-only batch deletion, reimport, selection scope and plant replacement.");
                picker.Close();
            }
            catch (System.Exception ex) { File.WriteAllText(log,"FAIL: " + ex); }
        }

        private static void TestSampleReplacement(Database db, Editor ed)
        {
            ObjectId targetId, originalId, targetDefinition;
            double targetScale;
            using (var tx = db.TransactionManager.StartOpenCloseTransaction())
            {
                var references = Drawing.Model(db, tx).Cast<ObjectId>().Where(id => !id.IsErased)
                    .Select(id => tx.GetObject(id,OpenMode.ForRead)).OfType<BlockReference>().ToArray();
                var target = references.Single(r => r.Position.X == 24000);
                targetId = target.ObjectId;
                targetDefinition = target.BlockTableRecord;
                targetScale = target.ScaleFactors.X;
                originalId = references.Single(r => r.Position.X == 12000).ObjectId;
            }
            ed.Command("LANDCAD_REPLACE", targetId, SelectionSet.FromObjectIds(new[] { originalId }), "", "S");
            using (var tx = db.TransactionManager.StartOpenCloseTransaction())
            {
                var block = (BlockReference)tx.GetObject(originalId, OpenMode.ForRead);
                if (block.BlockTableRecord != targetDefinition || block.Position.X != 12000 ||
                    Math.Abs(block.ScaleFactors.X - targetScale) > 1e-7)
                    throw new InvalidDataException("Imported Yida plants must be replaceable by another sample.");
            }
        }

        private static void TestCrownAndOrder(Editor ed, Database db, ListBox list, NumericUpDown crown)
        {
            var expected = new decimal[2];
            using (var tx = db.TransactionManager.StartOpenCloseTransaction())
            {
                var references = Drawing.Model(db,tx).Cast<ObjectId>()
                    .Select(id => tx.GetObject(id,OpenMode.ForRead)).OfType<BlockReference>()
                    .ToDictionary(block => block.BlockTableRecord.Handle.ToString());
                var rows = list.Items.Cast<PlantLegend>().ToArray();
                if (rows[0].Name != "丛生乌桕" || rows[1].Name != "乌桕B")
                    throw new InvalidDataException("Height must be the default order");
                for (var i = 0; i < rows.Length; i++)
                {
                    var box = references[rows[i].Definition].GeometricExtents;
                    var span = Math.Max(box.MaxPoint.X - box.MinPoint.X, box.MaxPoint.Y - box.MinPoint.Y);
                    if (Math.Abs(rows[i].SourceSpan - span) > 1e-6) throw new InvalidDataException("Import must retain the sample's scaled size");
                    expected[i] = (decimal)Math.Round(span, MidpointRounding.AwayFromZero);
                }
            }
            if (expected[0] == expected[1]) throw new InvalidDataException("Sample crowns must differ");
            for (var i = 0; i < expected.Length; i++)
            {
                list.ClearSelected();
                list.SelectedIndex = i;
                if (crown.Value != expected[i]) throw new InvalidDataException($"Crown for row {i}: expected {expected[i]}, actual {crown.Value}");
            }
            var diameterOrder = new[] { "乌桕B", "丛生乌桕" };
            InspectManager(ed, (manager,grid) =>
            {
                if (manager.Order != "高度" || ((PlantLegend)grid.Rows[0].DataBoundItem).Name != "丛生乌桕")
                    throw new InvalidDataException("Manager and picker must start with the same height order");
                var sort = manager.Controls.OfType<FlowLayoutPanel>().Single().Controls.OfType<ComboBox>()
                    .Single(c => c.Items.Contains("胸径"));
                sort.SelectedItem = "胸径";
                typeof(ComboBox).GetMethod("OnSelectionChangeCommitted", BindingFlags.Instance | BindingFlags.NonPublic)
                    .Invoke(sort, new object[] { EventArgs.Empty });
                if (!grid.Rows.Cast<DataGridViewRow>().Select(r => ((PlantLegend)r.DataBoundItem).Name).SequenceEqual(diameterOrder))
                    throw new InvalidDataException("Manager must apply diameter order");
            }, save: true);
            if (!list.Items.Cast<PlantLegend>().Select(r => r.Name).SequenceEqual(diameterOrder))
                throw new InvalidDataException("Open picker must follow the saved manager order");
        }

        private static void InspectManager(Editor ed, Action<LegendManager, DataGridView> inspect,
            Action open = null, bool save = false)
        {
            System.Exception failure = null;
            bool opened = false;
            using (var timer = new Timer { Interval = 150 })
            {
                timer.Tick += (s,e) =>
                {
                    var manager = System.Windows.Forms.Application.OpenForms.OfType<LegendManager>().FirstOrDefault(f => f.Visible);
                    if (manager == null) return;
                    timer.Stop();
                    opened = true;
                    try { inspect(manager, manager.Controls.OfType<DataGridView>().Single()); }
                    catch (System.Exception ex) { failure = ex; }
                    finally
                    {
                        if (save && failure == null) manager.AcceptButton.PerformClick();
                        else manager.DialogResult = DialogResult.Cancel;
                    }
                };
                timer.Start();
                if (open == null) ed.Command("LANDCAD_BLOCKSET", "");
                else open();
            }
            if (failure != null) throw new InvalidDataException("Manager test", failure);
            if (!opened) throw new InvalidDataException("Manager did not open");
        }

        private static void TestManager(Editor ed, string dir)
        {
            int originalWidth = 0;
            InspectManager(ed, (manager,grid) =>
            {
                if (grid.RowHeadersVisible || grid.SelectionMode != DataGridViewSelectionMode.FullRowSelect ||
                    grid.DefaultCellStyle.BackColor == grid.AlternatingRowsDefaultCellStyle.BackColor ||
                    grid.Columns.Cast<DataGridViewColumn>().OfType<DataGridViewComboBoxColumn>()
                        .Any(c => c.DisplayStyle != DataGridViewComboBoxDisplayStyle.Nothing))
                    throw new InvalidDataException("Manager row styles");
                var preview = manager.Controls.OfType<TableLayoutPanel>().Single().Controls.OfType<PictureBox>().First();
                if (preview.Image == null || preview.Image.Width < 130) throw new InvalidDataException("Manager preview resolution");

                void Undo()
                {
                    typeof(LegendManager).GetMethod("ProcessCmdKey",BindingFlags.Instance | BindingFlags.NonPublic)
                        .Invoke(manager,new object[] { new Message(), Keys.Control | Keys.Z });
                }
                var plant = (PlantLegend)grid.Rows[0].DataBoundItem;
                var name = plant.Name;
                var form = plant.Form;
                grid.CurrentCell = grid.Rows[0].Cells["Name"];
                grid.BeginEdit(true);
                ((TextBox)grid.EditingControl).Text = "Undo test";
                grid.EndEdit();
                if (plant.Name != "Undo test") throw new InvalidDataException("Text cell edit");
                grid.CurrentCell = grid.Rows[0].Cells["Form"];
                typeof(DataGridView).GetMethod("OnCellClick",BindingFlags.Instance | BindingFlags.NonPublic)
                    .Invoke(grid,new object[] { new DataGridViewCellEventArgs(grid.Columns["Form"].Index,0) });
                var choices = (ComboBox)grid.EditingControl;
                if (!choices.DroppedDown) throw new InvalidDataException("Combo must open when clicked");
                choices.SelectedItem = form == "乔木" ? "灌木" : "乔木";
                choices.DroppedDown = false;
                grid.EndEdit();
                if (plant.Form == form) throw new InvalidDataException("Combo cell edit");
                Undo();
                if (plant.Form != form || plant.Name != "Undo test") throw new InvalidDataException("Undo combo edit");
                Undo();
                if (plant.Name != name) throw new InvalidDataException("Undo text edit");
                using (var image = new Bitmap(manager.Width, manager.Height))
                {
                    manager.DrawToBitmap(image,new Rectangle(Point.Empty,image.Size));
                    image.Save(Path.Combine(dir,"legend-manager.png"));
                }
                originalWidth = grid.Columns["Name"].Width;
                grid.Columns["Name"].Width += 11;
            });
            InspectManager(ed, (manager,grid) =>
            {
                var remembered = grid.Columns["Name"].Width == originalWidth + 11;
                grid.Columns["Name"].Width = originalWidth;
                if (!remembered) throw new InvalidDataException("Remembered column width");
            });
        }

        private static void TestPickerDeletion(PlantPicker picker, ListBox list, Database db, Editor ed)
        {
            ObjectId[] entities;
            ObjectId[] definitions;
            string priorCode;
            const string lockedCode = "PROBE_LOCKED";
            using (var tx = db.TransactionManager.StartTransaction())
            {
                var project = Drawing.ReadSettings(db, tx);
                var item = project.Legends.Single(r => r.Name == "乌桕B");
                priorCode = item.Code;
                var locked = project.Legends.Single(r => r.Name == "丛生乌桕").Copy();
                locked.Name = "锁定样本";
                locked.Code = lockedCode;
                locked.Locked = true;
                project.Legends.Add(locked);
                Drawing.SaveSettings(db, tx, project);
                var references = Drawing.Model(db,tx).Cast<ObjectId>()
                    .Select(id => tx.GetObject(id,OpenMode.ForRead)).OfType<BlockReference>().OrderBy(r => r.Position.X).ToArray();
                entities = references.Select(r => r.ObjectId).ToArray();
                definitions = references.Select(r => r.BlockTableRecord).ToArray();
                var existingPlant = item.Item();
                existingPlant.Name = "已布置的旧名称";
                Drawing.SaveItem(references[0],existingPlant,tx,project);
                tx.Commit();
            }
            var doc = CadApp.DocumentManager.MdiActiveDocument;
            PlantPicker.RefreshOpen(doc);
            if (list.SelectionMode != System.Windows.Forms.SelectionMode.MultiExtended || list.Items.Count != 3)
                throw new InvalidDataException("Picker must support extended selection");
            for (var i = 0; i < list.Items.Count; i++) list.SetSelected(i,true);
            picker.Place();
            if (picker.Request != null || picker.RemoveSelectedLegends() != 2 ||
                list.Items.Count != 1 || ((PlantLegend)list.Items[0]).Code != lockedCode)
                throw new InvalidDataException("Multi-delete should leave locked legend and avoid placement");
            using (var tx = db.TransactionManager.StartOpenCloseTransaction())
            {
                var project = Drawing.ReadSettings(db,tx);
                if (entities.Concat(definitions).Any(id => id.IsErased) ||
                    Drawing.ReadItem((BlockReference)tx.GetObject(entities[0],OpenMode.ForRead),tx,project)?.Role != Drawing.Point)
                    throw new InvalidDataException("Catalog deletion must preserve instances, definitions and quantity records");
            }
            InspectManager(ed, (manager,grid) =>
            {
                if (grid.Rows.Count != 1 || ((PlantLegend)grid.Rows[0].DataBoundItem).Code != lockedCode)
                    throw new InvalidDataException("Manager must show the updated catalog");
            });
            InspectManager(ed, (manager,grid) =>
            {
                var plant = grid.Rows.Cast<DataGridViewRow>().Select(r => (PlantLegend)r.DataBoundItem).Single();
                if (plant.Code == priorCode || plant.Name != "乌桕B") throw new InvalidDataException("Reimport must avoid the existing code");
                var copy = manager.Controls.OfType<Panel>().Single(p => p.Dock == DockStyle.Bottom).Controls.OfType<FlowLayoutPanel>()
                    .SelectMany(p => p.Controls.OfType<Button>()).Single(b => b.Text == "复制");
                copy.PerformClick();
                if (grid.Rows.Count != 2) throw new InvalidDataException("Copy should stay visible in the selected scope");
            }, () => ed.Command("LANDCAD_BLOCKSET", SelectionSet.FromObjectIds(new[] { entities[0] }), ""), save: true);
            if (list.Items.Cast<PlantLegend>().Count() != 3 || !list.Items.Cast<PlantLegend>().Any(r => r.Name == "乌桕B 副本"))
                throw new InvalidDataException("Picker must include the copy and keep the unrelated plant");
            InspectManager(ed, (manager,grid) =>
            {
                if (grid.Rows.Count != 3) throw new InvalidDataException("Unfiltered manager should keep all registered legends");
            });
            var source = Path.Combine(Path.GetDirectoryName(doc.Name), "sample.dwg");
            InspectManager(ed, (manager,grid) =>
            {
                if (grid.Rows.Count != 1 || ((PlantLegend)grid.Rows[0].DataBoundItem).Name != "乌桕B")
                    throw new InvalidDataException("External reimport should display only its new definition");
            }, () => ed.Command("LANDCAD_IMPORTPLANT", source, "乌桕B", new Point3d(24000,0,0), 0.0, 1.0), save: true);
            if (list.Items.Count != 4) throw new InvalidDataException("Picker must refresh after external reimport");
        }
    }
}
