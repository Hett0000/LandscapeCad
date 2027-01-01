using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using CadPlugins.LandscapeCad;
using Application = Autodesk.AutoCAD.ApplicationServices.Core.Application;

namespace CadPlugins.LandscapeCadProbe
{
    public sealed class BoxLabelProbe
    {
        [CommandMethod("LANDCAD_BOX_SAMPLE_TEST")]
        public void Sample()
        {
            var doc = Application.DocumentManager.MdiActiveDocument;
            var db = doc.Database;
            var ed = doc.Editor;
            var folder = Path.GetDirectoryName(doc.Name);
            var result = Path.Combine(folder, "box-result.txt");
            try
            {
                ed.Command("_.ZOOM", "_E");
                var a = new Point3d(56800, -11000, 0);
                var b = new Point3d(93000, 14600, 0);
                var selected = ed.SelectCrossingWindow(a, b, new SelectionFilter(new[] { new TypedValue((int)DxfCode.Start, "INSERT") }));
                Assert(selected.Status == PromptStatus.OK, "Could not select plant blocks in the supplied drawing.");
                var chosen = selected.Value.GetObjectIds();
                var axis = ViewLabelGeometry.ViewHorizontal(ed);
                var chosenHandles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var before = new HashSet<ObjectId>();
                using (var tx = db.TransactionManager.StartOpenCloseTransaction())
                {
                    var settings = Drawing.ReadSettings(db, tx);
                    var catalog = new PlantLabelCatalog(tx, settings, includeYida: true);
                    foreach (var id in chosen)
                        if (catalog.Read((BlockReference)tx.GetObject(id, OpenMode.ForRead)) != null) chosenHandles.Add(id.Handle.ToString());
                    before.UnionWith(Drawing.Model(db, tx).Cast<ObjectId>().Where(id => id.ObjectClass.DxfName == "MULTILEADER"));
                }
                Assert(chosenHandles.Count >= 25, "A meaningful share of the supplied plant objects should be recognized, found " + chosenHandles.Count);
                ed.Command("LANDCAD_BOXLABEL", "_C", a, b, "");
                var first = ReadLabels(db, axis, before, chosenHandles, folder);
                ed.Command("LANDCAD_BOXLABEL", "_C", a, b, "");
                ed.Command("LC_TEST_REFRESH");
                Assert(ReadLabels(db, axis, before, chosenHandles, folder) == first, "Repeating the window must not duplicate the labels.");
                ed.Command("_.ZOOM", "_E");
                db.SaveAs(Path.Combine(folder, "box-test-result.dwg"), DwgVersion.Current);
                File.WriteAllText(result, "PASS: supplied complex group, " + first);
            }
            catch (System.Exception error) { File.WriteAllText(result, "FAIL: " + error); }
        }

        private static string ReadLabels(Database db, Vector3d axis, ISet<ObjectId> before, ISet<string> expected, string folder)
        {
            var sourceHandles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var stacked = new List<(double Left, double Right, double Bottom, double Top, double EndX)>();
            var stems = new List<(Point2d Head, Point2d Bend)>();
            var extentsExport = new List<string>();
            var plotted = new List<string>();
            var groups = 0;
            var up = Vector3d.ZAxis.CrossProduct(axis);
            double X(Point3d p) => (p - Point3d.Origin).DotProduct(axis);
            double Y(Point3d p) => (p - Point3d.Origin).DotProduct(up);
            string Coord(Point3d p) => X(p).ToString("R", CultureInfo.InvariantCulture) + "," + Y(p).ToString("R", CultureInfo.InvariantCulture);
            using (var tx = db.TransactionManager.StartOpenCloseTransaction())
            {
                var settings = Drawing.ReadSettings(db, tx);
                var model = Drawing.Model(db, tx);
                var catalog = new PlantLabelCatalog(tx, settings, includeYida: true);
                foreach (var id in model.Cast<ObjectId>().Where(id => !before.Contains(id) && id.ObjectClass.DxfName == "MULTILEADER"))
                {
                    var leader = (MLeader)tx.GetObject(id, OpenMode.ForRead);
                    var item = Drawing.ReadItem(leader, tx, settings);
                    Assert(item?.Sources?.Length > 0, "Generated label must persist its sources.");
                    var blocks = item.Sources.Select(handle => (BlockReference)Drawing.Find(db, tx, handle, model.ObjectId)).ToArray();
                    Assert(blocks.All(block => block != null), "Every linked source must be a plant block in model space.");
                    Assert(blocks.Select(catalog.Read).Select(plant => plant.Code).Distinct(StringComparer.OrdinalIgnoreCase).Count() == 1,
                        "A group must contain matching planting entries.");
                    foreach (var handle in item.Sources) Assert(sourceHandles.Add(handle), "A plant was labeled twice: " + handle);
                    var head = leader.GetFirstVertex(0);
                    var bend = leader.GetVertex(0, 1);
                    var end = leader.GetLastVertex(0);
                    stems.Add((new Point2d(X(head), Y(head)), new Point2d(X(bend), Y(bend))));
                    Assert(Math.Abs(Y(bend) - Y(end)) < 1e-5, "Underline must be horizontal in the view.");
                    using (var text = leader.MText)
                    {
                        var corners = text.GetBoundingPoints().Cast<Point3d>().ToArray();
                        Assert(corners.Length == 4, "Native text bounding points missing.");
                        var bounds = (corners.Min(X), corners.Max(X), corners.Min(Y), corners.Max(Y), X(end));
                        stacked.Add(bounds);
                        extentsExport.Add(text.Contents + "\t" + string.Join(",", new[] { bounds.Item1, bounds.Item2, bounds.Item3, bounds.Item4 }
                            .Select(v => v.ToString("R", CultureInfo.InvariantCulture))));
                    }
                    plotted.Add("leader\t" + string.Join("\t", new[] {head, bend, end}.Select(Coord)));
                    if (item.CenterChain)
                    {
                        groups++;
                        var path = PolylineLabelLink.Partner(leader, tx) as Polyline;
                        Assert(path != null && path.NumberOfVertices == blocks.Length && path.EndPoint.DistanceTo(head) < 1e-5,
                            "A group must include a linked straight path to the leader's anchor.");
                        plotted.Add("path\t" + string.Join("\t", Enumerable.Range(0, path.NumberOfVertices).Select(i => Coord(path.GetPoint3dAt(i)))));
                    }
                    else Assert(blocks.Length == 1, "A lone tree must produce one ordinary label.");
                    foreach (var block in blocks)
                    {
                        var extents = block.GeometricExtents;
                        plotted.Add("plant\t" + Coord(extents.MinPoint) + "\t" + Coord(extents.MaxPoint));
                    }
                }
                Assert(sourceHandles.SetEquals(expected), "Coverage differs from selected recognized plants: " + sourceHandles.Count + "/" + expected.Count);
                Assert(groups > 0 && groups < stacked.Count, "Sample must exercise both group and single-tree labels.");
                Assert(stacked.Select(box => Math.Round(box.EndX, 4)).Distinct().Count() <= 2, "Neighboring end points must align in left and right columns.");
                for (var i = 0; i < stacked.Count; i++)
                for (var j = 0; j < i; j++)
                {
                    Assert(!BoxLabelLayout.Intersects(stems[i].Head, stems[i].Bend, stems[j].Head, stems[j].Bend),
                        "The supplied sample has intersecting leader stems.");
                    var a = stacked[i];
                    var b = stacked[j];
                    if (a.Left >= b.Right || b.Left >= a.Right) continue;
                    var spacing = Math.Max(a.Bottom, b.Bottom) - Math.Min(a.Top, b.Top);
                    Assert(spacing >= settings.ModelTextHeight * 0.25 - 1e-6, "Native text boxes overlap or have insufficient spacing.");
                }
            }
            File.WriteAllLines(Path.Combine(folder, "box-text-extents.tsv"), extentsExport);
            File.WriteAllLines(Path.Combine(folder, "box-layout.tsv"), plotted);
            return sourceHandles.Count + " plants, " + stacked.Count + " labels, " + groups + " chains, aligned ends, no text overlap or crossed stems";
        }

        private static void Assert(bool condition, string message)
        {
            if (!condition) throw new InvalidDataException(message);
        }
    }
}
