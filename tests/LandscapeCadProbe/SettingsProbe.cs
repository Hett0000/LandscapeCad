using System;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using CadPlugins.LandscapeCad;
using CadApp = Autodesk.AutoCAD.ApplicationServices.Application;

namespace CadPlugins.LandscapeCadProbe
{
    public sealed class SettingsProbe
    {
        private static bool begun, continued;

        [CommandMethod("LANDCAD_TEST_TANGENT_SETTINGS")]
        public void Begin()
        {
            if (begun) return;
            begun = true;
            var doc = CadApp.DocumentManager.MdiActiveDocument;
            try
            {
                Require(Near(TangentPlotScale.Read(1), 150), "Read original Tangent scale 150.");
                doc.Editor.Command("LANDCAD_SCALE", 160.0);
                doc.SendStringToExecute("(setq lc-out (open (strcat (getvar \"DWGPREFIX\") \"native-readback.txt\") \"w\"))\n" +
                    "(write-line (rtos (TGetPScale) 2 4) lc-out)\n(close lc-out)\n(TSetPScale 175.0)\n" +
                    "LANDCAD_TEST_TANGENT_CONTINUE\n", false, false, false);
            }
            catch (System.Exception error)
            {
                File.WriteAllText(Path.Combine(Path.GetDirectoryName(doc.Name), "settings-result.txt"), "FAIL: " + error);
            }
        }

        [CommandMethod("LANDCAD_TEST_TANGENT_CONTINUE")]
        public void Test()
        {
            if (continued) return;
            continued = true;
            var doc = CadApp.DocumentManager.MdiActiveDocument;
            var log = Path.Combine(Path.GetDirectoryName(doc.Name), "settings-result.txt");
            var old = UserPreferences.Read();
            var db = doc.Database;
            var ed = doc.Editor;
            try
            {
                Require(TangentPlotScale.IsLoaded && Near(TangentPlotScale.Read(1), 175), "Read Tangent's independently changed scale 175");
                var native = File.ReadAllText(Path.Combine(Path.GetDirectoryName(doc.Name), "native-readback.txt")).Trim();
                Require(double.TryParse(native, out var readback) && Near(readback, 160), "Tangent must read 160 after LANDCAD_SCALE");
                using (var tx = db.TransactionManager.StartOpenCloseTransaction())
                    Require(Near(Drawing.ReadSettings(db, tx).Scale, 160), "Readback must also save the local scale setting");
                Inspect(ed, "LANDCAD_DRAWSET", "绘图设置", form =>
                {
                    var scale=(NumericUpDown)form.Controls.Find("PlotScale",true).Single();
                    Require(scale.Value == 175, "Drawing settings must pick up the changed Tangent scale, actual " + scale.Value);
                    ((NumericUpDown)form.Controls.Find("TableHeight",true).Single()).Value=3.5m;
                    ((NumericUpDown)form.Controls.Find("Precision",true).Single()).Value = 1;
                    var style = (ComboBox)form.Controls.Find("LabelTextStyle",true).Single();
                    Require(style.Items.Contains("_TCH_DIM"),"Available text style");
                    Require(style.Text == "自动", "Automatic Tangent style must be the default");
                    ((ComboBox)form.Controls.Find("DrawingUnits",true).Single()).Text = "MM";
                });
                Inspect(ed, "LANDCAD_SYSTEM", "系统设置", form =>
                {
                    ((Button)form.Controls.Find("NavShortcuts",true).Single()).PerformClick();
                    var grid = (DataGridView)form.Controls.Find("Commands",true).Single();
                    grid.Rows.Cast<DataGridViewRow>().Single(r => r.Cells[0].Value.ToString() == "打开景观施工图")
                        .Cells[1].Value = "LCSETTINGS9";
                });
                Require(UserPreferences.Read().Precision == 1, "System precision saved");
                Require(UserPreferences.Read().Shortcuts["LANDSCAPECAD"] == "LCSETTINGS9", "Shortcut saved");

                ObjectId outline;
                using (var tx = db.TransactionManager.StartTransaction())
                {
                    var poly = new Polyline { Closed = true };
                    foreach (var corner in new[] { new Point2d(0,0), new Point2d(3400,0), new Point2d(3400,1000), new Point2d(0,1000) })
                        poly.AddVertexAt(poly.NumberOfVertices, corner, 0, 0, 0);
                    var settings = Drawing.ReadSettings(db, tx);
                    Require(Math.Abs(settings.PaperTableHeight - 3.5) < 1e-8, "Separate table height saved");
                    Drawing.Append(Drawing.Model(db, tx), tx, poly, db.LayerZero);
                    outline = poly.ObjectId;
                    tx.Commit();
                }
                ed.Command("LANDCAD_BEDOUTLINE", outline, "No", "G1", "吉祥草", "", "Bed", "Area", "", "Yes");
                ObjectId bed;
                using (var tx = db.TransactionManager.StartOpenCloseTransaction())
                {
                    var settings = Drawing.ReadSettings(db, tx);
                    bed = Drawing.Model(db, tx).Cast<ObjectId>().Single(id =>
                        Drawing.ReadItem(tx.GetObject(id,OpenMode.ForRead) as Entity, tx, settings)?.Role == Drawing.PlantArea);
                }
                ed.Command("LANDCAD_LABEL", SelectionSet.FromObjectIds(new[] { bed }), "",
                    new Point3d(0,500,0), new Point3d(-1500,1500,0));
                using (var tx = db.TransactionManager.StartOpenCloseTransaction())
                {
                    var leader = Drawing.Model(db, tx).Cast<ObjectId>()
                        .Select(id => tx.GetObject(id, OpenMode.ForRead)).OfType<MLeader>().Single();
                    using (var text = leader.MText)
                    {
                        var style = (TextStyleTableRecord)tx.GetObject(text.TextStyleId, OpenMode.ForRead);
                        Require(Near(text.TextHeight, 437.5) && text.Contents == "吉祥草 3.4 m²" &&
                            leader.LeaderLineColor.ColorIndex == 1 && style.Name == "_TCH_DIM",
                            "Plant label must use live Tangent scale, Tangent style, red line and configured precision");
                    }
                }
                using (var tx = db.TransactionManager.StartTransaction())
                {
                    var settings = Drawing.ReadSettings(db, tx);
                    settings.MillimetersPerUnit = 1000;
                    Drawing.SaveSettings(db, tx, settings);
                    tx.Commit();
                }
                ed.Command("LANDCAD_SCALE", 250.0);
                File.WriteAllText(log, "PASS: Tangent T20 read and write in mm; saved drawing and system settings; automatic _TCH_DIM; single-line red plant label.");

                CommandEventHandler onEnd = null;
                var timeout = new Timer { Interval = 10000 };
                void End(bool success)
                {
                    timeout.Stop();
                    timeout.Dispose();
                    doc.CommandEnded -= onEnd;
                    old.Save();
                    var metre = Near(TangentPlotScale.Read(1000), 250) && Near(TangentPlotScale.Read(1), 0.25);
                    File.AppendAllText(log, metre ? "\nPASS: metre drawing 1:250 wrote Tangent factor 0.25." : "\nFAIL: metre scale was not applied.");
                    File.AppendAllText(log, success ? "\nPASS: saved shortcut executed the real palette command." :
                        "\nFAIL: shortcut command did not complete.");
                }
                onEnd = (s,e) => { if (e.GlobalCommandName == "LANDSCAPECAD") End(true); };
                doc.CommandEnded += onEnd;
                timeout.Tick += (s,e) => End(false);
                timeout.Start();
                doc.SendStringToExecute("LCSETTINGS9\n", true, false, false);
            }
            catch (System.Exception error)
            {
                old.Save();
                File.WriteAllText(log, "FAIL: " + error);
            }
        }

        private static void Inspect(Editor ed, string command, string title, Action<Form> verify)
        {
            System.Exception failure = null;
            var opened = false;
            using (var timer = new Timer { Interval = 150 })
            {
                timer.Tick += (s,e) =>
                {
                    var form = System.Windows.Forms.Application.OpenForms.OfType<SettingsForm>().FirstOrDefault(f => f.Text == title && f.Visible);
                    if (form == null) return;
                    timer.Stop();
                    opened = true;
                    try { verify(form); form.AcceptButton.PerformClick(); }
                    catch (System.Exception ex) { failure = ex; form.DialogResult = DialogResult.Cancel; }
                };
                timer.Start();
                ed.Command(command);
            }
            Require(opened, "Expected settings dialog: " + title);
            if (failure != null) throw failure;
        }

        private static bool Near(double? value, double expected) => value.HasValue && Math.Abs(value.Value - expected) < 1e-7;
        private static void Require(bool result, string message)
        {
            if (!result) throw new InvalidDataException(message);
        }
    }
}
