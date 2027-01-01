using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using CadPlugins.LandscapeCad;
using Application = Autodesk.AutoCAD.ApplicationServices.Core.Application;

namespace CadPlugins.LandscapeCadProbe
{
    public sealed class LabelGripDesktopProbe
    {
        private static bool started;
        [DllImport("user32.dll")] private static extern bool GetKeyboardState(byte[] state);
        [DllImport("user32.dll")] private static extern bool SetKeyboardState(byte[] state);

        [CommandMethod("LANDCAD_DESKTOP_GRIP_TEST")]
        public void Test()
        {
            if (started) return;
            started = true;
            var doc = Application.DocumentManager.MdiActiveDocument;
            var db = doc.Database;
            var ed = doc.Editor;
            var report = Path.Combine(Path.GetDirectoryName(doc.Name), "grip-desktop-result.txt");
            try
            {
                Point3d Pt(double x, double y) => LabelEditProbe.Pt(x, y);
                var a = LabelEditProbe.AddLabel(ed, db, Pt(5000,5000), Pt(6300,5650), Pt(9600,5650));
                var b = LabelEditProbe.AddLabel(ed, db, Pt(5100,9000), Pt(6700,9650), Pt(10100,9650));
                var target = LabelEditProbe.AddLabel(ed, db, Pt(5200,13500), Pt(7900,14100), Pt(12300,14100));
                ed.Command("_.ZOOM", "_W", Pt(2000,3000), Pt(17000,17500));
                var beforeA = LabelEditProbe.Read(db, a);
                var beforeB = LabelEditProbe.Read(db, b);
                var reference = LabelEditProbe.Read(db, target);
                var finished = 0;
                var undone = false;
                var stage = 0;
                byte[] keyboard = null;
                void SetShift()
                {
                    keyboard = new byte[256];
                    LabelEditProbe.Assert(GetKeyboardState(keyboard), "The desktop test must be able to read its thread keyboard state.");
                    var active = (byte[])keyboard.Clone();
                    active[0x10] |= 0x80;
                    LabelEditProbe.Assert(SetKeyboardState(active) && (Control.ModifierKeys & Keys.Shift) != 0,
                        "The desktop test thread must see Shift held.");
                }
                void ResetShift()
                {
                    if (keyboard == null) return;
                    SetKeyboardState(keyboard);
                    keyboard = null;
                }
                doc.CommandWillStart += (s, e) =>
                {
                    if (stage == 4 && e.GlobalCommandName == "LANDCAD_LABELGRIP") SetShift();
                };
                doc.CommandEnded += (s, e) =>
                {
                    if (e.GlobalCommandName == "LANDCAD_LABELGRIP") finished++;
                    if (e.GlobalCommandName == "U" || e.GlobalCommandName == "UNDO") undone = true;
                    if (stage == 4 && e.GlobalCommandName == "LANDCAD_LABELGRIP") ResetShift();
                };
                void Activate(int index, string coordinate)
                {
                    ed.SetImpliedSelection(new[] { a, b });
                    using (var tx = db.TransactionManager.StartOpenCloseTransaction())
                    {
                        var leader = (MLeader)tx.GetObject(a, OpenMode.ForRead);
                        using (var grip = new LabelGrip(index, PointLabelGrips.Positions(leader, 0)[index]))
                            LabelEditProbe.Assert(grip.OnHotGrip(a, 0) == GripData.ReturnValue.GripHotToWarm, "The hot grip must queue the editor command.");
                    }
                    doc.SendStringToExecute(coordinate + "\n", true, false, false);
                }
                EventHandler idle = null;
                void Finish(string message)
                {
                    ResetShift();
                    Application.Idle -= idle;
                    File.AppendAllText(report, message + Environment.NewLine);
                    doc.SendStringToExecute("_.QUIT\n_N\n", true, false, false);
                }
                idle = (s, e) =>
                {
                    if (!ed.IsQuiescent || !string.IsNullOrEmpty(doc.CommandInProgress)) return;
                    try
                    {
                        if (stage == 0)
                        {
                            stage = 1;
                            Activate(2, "12305,6130");
                        }
                        else if (stage == 1 && finished == 1)
                        {
                            var editA = LabelEditProbe.Read(db, a);
                            var editB = LabelEditProbe.Read(db, b);
                            LabelEditProbe.AssertNear(editA[2], Pt(reference[2].X, beforeA[2].Y), "Primary third-point click must snap vertically.");
                            LabelEditProbe.AssertNear(editB[2], Pt(reference[2].X, beforeB[2].Y), "Selected peer third point must align at the same X.");
                            File.AppendAllText(report, "PASS: third-point native grip dispatch, committed vertical snap and peer alignment." + Environment.NewLine);
                            stage = 2;
                            Activate(1, "7600,14105");
                        }
                        else if (stage == 2 && finished == 2)
                        {
                            var editA = LabelEditProbe.Read(db, a);
                            var editB = LabelEditProbe.Read(db, b);
                            LabelEditProbe.AssertNear(editA[1], Pt(7600, reference[1].Y), "Primary second-point click must snap horizontally.");
                            LabelEditProbe.AssertNear(editB[1], Pt(beforeB[1].X, beforeB[1].Y + reference[1].Y - beforeA[1].Y), "Selected peer bend must move by the same screen Y delta.");
                            LabelEditProbe.AssertNear(LabelEditProbe.Read(db, target)[1], reference[1], "The unselected guide target must stay in place.");
                            File.AppendAllText(report, "PASS: second-point native grip dispatch, committed horizontal snap and equal vertical peer shift." + Environment.NewLine);
                            stage = 3;
                            doc.SendStringToExecute("_.U\n", true, false, false);
                        }
                        else if (stage == 3 && undone)
                        {
                            LabelEditProbe.AssertNear(LabelEditProbe.Read(db, a)[1], beforeA[1], "Undo must restore the primary bend.");
                            LabelEditProbe.AssertNear(LabelEditProbe.Read(db, b)[1], beforeB[1], "Undo must restore the peer bend in the same transaction.");
                            File.AppendAllText(report, "PASS: one native Undo restores both bend edits." + Environment.NewLine);
                            stage = 4;
                            Activate(1, "5300,7000");
                        }
                        else if (stage == 4 && finished == 3)
                        {
                            LabelEditProbe.AssertNear(LabelEditProbe.Read(db, a)[1], Pt(beforeA[0].X, 7000), "Shift-held desktop bend must align to its head's X.");
                            Finish("PASS: desktop Shift key state aligns the bend to the first point, using the native Jig prompt.");
                        }
                    }
                    catch (System.Exception error) { Finish("FAIL: " + error); }
                };
                Application.Idle += idle;
            }
            catch (System.Exception error)
            {
                File.WriteAllText(report, "FAIL: " + error);
                doc.SendStringToExecute("_.QUIT\n_N\n", true, false, false);
            }
        }
    }

    internal static class LabelEditProbe
    {
        internal static Point3d Pt(double x, double y) => new Point3d(x, y, 0);

        internal static ObjectId AddLabel(Editor ed, Database db, Point3d head, Point3d bend, Point3d end)
        {
            using (var tx = db.TransactionManager.StartTransaction())
            {
                var blocks = (BlockTable)tx.GetObject(db.BlockTableId, OpenMode.ForRead);
                const string name = "LANDCAD_TEST_GRIP_TREE";
                ObjectId definition;
                if (blocks.Has(name)) definition = blocks[name];
                else
                {
                    blocks.UpgradeOpen();
                    var block = new BlockTableRecord { Name = name };
                    definition = blocks.Add(block);
                    tx.AddNewlyCreatedDBObject(block, true);
                    Drawing.Append(block, tx, new Circle(Point3d.Origin, Vector3d.ZAxis, 150), db.LayerZero);
                }
                var item = new DrawingItem { Role = Drawing.Point, Code = "EDIT_GRIP", Name = "Test tree", Category = "ET" };
                var reference = Drawing.Append(Drawing.Model(db, tx), tx, new BlockReference(head, definition), db.LayerZero);
                Drawing.SaveItem(reference, item, tx, Drawing.ReadSettings(db, tx));
                tx.Commit();
            }
            ed.Command("LANDCAD_POINTLABEL", head, bend, end);
            using (var tx = db.TransactionManager.StartOpenCloseTransaction())
                return Drawing.Model(db, tx).Cast<ObjectId>().Where(id => id.ObjectClass.DxfName == "MULTILEADER")
                    .Single(id => ((MLeader)tx.GetObject(id, OpenMode.ForRead)).GetFirstVertex(0).DistanceTo(head) < 1e-7);
        }

        internal static Point3d[] Read(Database db, ObjectId id)
        {
            using (var tx = db.TransactionManager.StartOpenCloseTransaction())
                return PointLabelGrips.Positions((MLeader)tx.GetObject(id, OpenMode.ForRead), 0);
        }

        internal static void CheckNativeStretch(Editor ed, Database db)
        {
            var head = Pt(400000, 200000);
            var bend = Pt(401000, 200600);
            var tail = Pt(403600, 200600);
            var label = AddLabel(ed, db, head, bend, tail);
            ed.Command("_.ZOOM", "_W", Pt(399000, 199000), Pt(406000, 203000));
            using (var tx = db.TransactionManager.StartOpenCloseTransaction())
            {
                var leader = (MLeader)tx.GetObject(label, OpenMode.ForRead);
                using (var stretch = new Point3dCollection())
                {
                    leader.GetStretchPoints(stretch);
                    Assert(stretch.Cast<Point3d>().SequenceEqual(new[] { head, bend, tail }), "STRETCH must enumerate the three actual vertices.");
                }
                using (var clone = (MLeader)leader.Clone())
                {
                    clone.MoveStretchPointsAt(new IntegerCollection(new[] { 2 }), new Vector3d(350, 620, 0));
                    AssertNear(PointLabelGrips.Positions(clone, 0)[2], Pt(tail.X + 350, tail.Y), "The native drag clone must stay horizontal.");
                }
            }
            ed.Command("_.STRETCH", "_C", tail + new Vector3d(40, 40, 0), tail - new Vector3d(100, 40, 0), "",
                tail, tail + new Vector3d(350, 620, 0));
            var result = Read(db, label);
            AssertNear(result[0], head, "STRETCH must retain the head.");
            AssertNear(result[1], bend, "STRETCH must retain the bend.");
            AssertNear(result[2], Pt(tail.X + 350, tail.Y), "Native crossing STRETCH must commit the projected third point.");
        }

        internal static void CheckSmartAlignment()
        {
            var points = new[] { Pt(30, 50), Pt(100, 150), Pt(300, 150) };
            var endGuide = new LabelGripAlignment(2, points, Vector3d.XAxis, Vector3d.XAxis, 10, new[] { Pt(480, 220) });
            var end = endGuide.Resolve(Pt(485, 900), false);
            Assert(end.Guide == Pt(480, 220), "Third point must display the matching endpoint guide.");
            AssertNear(end.Position, Pt(480, 150), "Third point must align in X and remain on its tail axis.");
            Assert(!endGuide.Resolve(Pt(497, 900), false).Guide.HasValue, "A guide must turn off outside the snap aperture.");
            var peer = new[] { Pt(60, 250), Pt(200, 320), Pt(350, 320) };
            Assert(endGuide.PeerOffset(2, peer, Vector3d.XAxis, end.Position, out var peerEnd), "Parallel peer must accept vertical alignment.");
            AssertNear(peer[2] + peerEnd, Pt(480, 320), "Selected peers must align X while retaining their own Y.");
            var bendGuide = new LabelGripAlignment(1, points, Vector3d.XAxis, Vector3d.XAxis, 10, new[] { Pt(270, 420) });
            var bend = bendGuide.Resolve(Pt(185, 416), false);
            Assert(bend.Guide == Pt(270, 420), "Second point must display the matching bend guide.");
            AssertNear(bend.Position, Pt(185, 420), "Second point must align Y.");
            bendGuide.PeerOffset(1, peer, Vector3d.XAxis, bend.Position, out var peerBend);
            AssertNear(peer[1] + peerBend, Pt(200, 590), "Selected bends must move vertically by the same amount.");
            AssertNear(bendGuide.Resolve(Pt(160, 80), true).Position, Pt(160, 50), "Shift must align the bend horizontally to its head.");
            AssertNear(bendGuide.Resolve(Pt(38, 180), true).Position, Pt(30, 180), "Shift must align the bend vertically to its head.");
            var view = Vector3d.XAxis.RotateBy(Math.PI / 5, Vector3d.ZAxis);
            var viewUp = Vector3d.ZAxis.CrossProduct(view);
            var rotatedTarget = points[1] + view * 270 + viewUp * 320;
            var rotated = new LabelGripAlignment(2, points, Vector3d.XAxis, view, 10, new[] { rotatedTarget });
            var rotatedEnd = rotated.Resolve(rotatedTarget + view * 3, false);
            Assert(Math.Abs((rotatedEnd.Position - rotatedTarget).DotProduct(view)) < 1e-7 && rotatedEnd.Position.Y == points[1].Y,
                "A twisted view aligns on screen while preserving the label's text angle.");
        }

        internal static void AssertNear(Point3d actual, Point3d expected, string message) =>
            Assert(actual.DistanceTo(expected) < 1e-7, message + " Actual " + actual + ", expected " + expected);

        internal static void Assert(bool condition, string message)
        {
            if (!condition) throw new InvalidDataException(message);
        }
    }
}
