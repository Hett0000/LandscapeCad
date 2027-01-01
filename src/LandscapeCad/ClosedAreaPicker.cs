using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.BoundaryRepresentation;
using TransientManager = Autodesk.AutoCAD.GraphicsInterface.TransientManager;
using TransientDrawingMode = Autodesk.AutoCAD.GraphicsInterface.TransientDrawingMode;

namespace CadPlugins.LandscapeCad
{
    internal sealed class ClosedAreaPicker : IDisposable
    {
        private sealed class Candidate : IDisposable
        {
            internal Curve Curve;
            internal double Area;
            internal Extents3d Box;
            private Region region;
            private Brep brep;
            private bool invalid;

            internal bool Contains(Point3d p)
            {
                if (invalid || p.X < Box.MinPoint.X || p.Y < Box.MinPoint.Y ||
                    p.X > Box.MaxPoint.X || p.Y > Box.MaxPoint.Y) return false;
                p = new Point3d(p.X, p.Y, Box.MinPoint.Z);
                if (Curve is Circle circle) return p.DistanceTo(circle.Center) <= circle.Radius;
                if (Curve is Ellipse ellipse)
                {
                    var v = p - ellipse.Center;
                    var x = v.DotProduct(ellipse.MajorAxis.GetNormal()) / ellipse.MajorRadius;
                    var y = v.DotProduct(ellipse.MinorAxis.GetNormal()) / ellipse.MinorRadius;
                    return x*x + y*y <= 1 + 1e-12;
                }
                try
                {
                    if (brep == null) { region = RegionGeometry.Shape((Polyline)Curve); brep = new Brep(region); }
                    using (var hit = brep.GetPointContainment(p, out var where))
                        return hit is Autodesk.AutoCAD.BoundaryRepresentation.Face ||
                            where == PointContainment.Inside || where == PointContainment.OnBoundary;
                }
                catch (InvalidOperationException) { invalid = true; return false; }
                catch (Autodesk.AutoCAD.Runtime.Exception) { invalid = true; return false; }
            }

            internal Polyline Outline()
            {
                if (Curve is Polyline source)
                {
                    var copy = new Polyline(source.NumberOfVertices) { Elevation = source.Elevation };
                    for (int i = 0; i < source.NumberOfVertices; i++)
                        copy.AddVertexAt(i, source.GetPoint2dAt(i), source.GetBulgeAt(i), 0, 0);
                    copy.Closed = true;
                    return copy;
                }
                var ring = new Polyline(160) { Elevation = Box.MinPoint.Z };
                for (int i = 0; i < 160; i++)
                {
                    var p = Curve.GetPointAtParameter(Curve.StartParam + (Curve.EndParam - Curve.StartParam) * i / 160);
                    ring.AddVertexAt(i, new Point2d(p.X, p.Y), 0, 0, 0);
                }
                ring.Closed = true;
                return ring;
            }
            public void Dispose() { brep?.Dispose(); region?.Dispose(); }
        }

        private readonly List<Candidate> candidates = new List<Candidate>();
        private readonly Editor editor;
        private readonly ProjectSettings settings;
        private readonly IntegerCollection ports = new IntegerCollection();
        private readonly TransientManager graphics = TransientManager.CurrentTransientManager;
        private Candidate active;
        private Polyline outline;
        private bool drawn;

        internal ClosedAreaPicker(Editor editor, Transaction tx, BlockTableRecord model, ProjectSettings settings, bool temporaryOnly = false, IEnumerable<ObjectId> ranges = null)
        {
            this.editor = editor;
            this.settings = settings;
            foreach (var id in ranges ?? model.Cast<ObjectId>())
            {
                var type = id.ObjectClass.DxfName;
                if (type != "LWPOLYLINE" && type != "CIRCLE" && type != "ELLIPSE") continue;
                var curve = (Curve)tx.GetObject(id, OpenMode.ForRead);
                if (!curve.Visible || !Supported(curve)) continue;
                if (temporaryOnly && (!(curve is Polyline poly) || !Commands.IsTemporaryBed(poly, tx, settings))) continue;
                var layer = (LayerTableRecord)tx.GetObject(curve.LayerId, OpenMode.ForRead);
                if (layer.IsOff || layer.IsFrozen) continue;
                try
                {
                    if (curve.Area > 0) candidates.Add(new Candidate { Curve = curve, Box = curve.GeometricExtents, Area = curve.Area });
                }
                catch (Autodesk.AutoCAD.Runtime.Exception) { }
            }
            candidates.Sort((a,b) => a.Area.CompareTo(b.Area));
        }

        internal static bool Supported(Curve c) => c is Polyline poly && RegionGeometry.Supported(poly) ||
            c is Circle circle && circle.Normal.IsParallelTo(Vector3d.ZAxis) ||
            c is Ellipse ellipse && ellipse.Closed && ellipse.Normal.IsParallelTo(Vector3d.ZAxis);

        internal bool HasCandidates => candidates.Count != 0;

        internal Curve At(Point3d point) => candidates.FirstOrDefault(c => c.Contains(point))?.Curve;

        internal void Monitor(object sender, PointMonitorEventArgs args)
        {
            if (!args.Context.PointComputed || graphics == null) return;
            var next = candidates.FirstOrDefault(c => c.Contains(args.Context.ComputedPoint));
            if (next != active)
            {
                Clear();
                active = next;
                if (next == null) return;
                outline = next.Outline();
                BlockFindMarkers.ApplyStyle(outline, settings);
            }
            if (outline == null) return;
            double width;
            using (var view = editor.GetCurrentView()) width = BlockFindMarkers.UnitsPerPixel(view) * settings.ReminderWidth;
            if (drawn && Math.Abs(outline.ConstantWidth - width) <= width * 1e-6) return;
            outline.ConstantWidth = width;
            if (drawn) graphics.UpdateTransient(outline, ports);
            else drawn = graphics.AddTransient(outline, TransientDrawingMode.DirectTopmost, 128, ports);
        }

        private void Clear()
        {
            if (drawn) graphics.EraseTransient(outline, ports);
            drawn = false;
            outline?.Dispose();
            outline = null;
        }

        public void Dispose() { Clear(); foreach (var candidate in candidates) candidate.Dispose(); }
    }
}
