using System;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using Envelope = NetTopologySuite.Geometries.Envelope;
using NetTopologySuite.Index.Strtree;
using TransientManager = Autodesk.AutoCAD.GraphicsInterface.TransientManager;
using TransientDrawingMode = Autodesk.AutoCAD.GraphicsInterface.TransientDrawingMode;
using CadApp = Autodesk.AutoCAD.ApplicationServices.Core.Application;
using Curve = Autodesk.AutoCAD.DatabaseServices.Curve;

namespace CadPlugins.LandscapeCad
{
    public sealed partial class Commands
    {
        [CommandMethod("LANDCAD_GROUNDLENGTH", CommandFlags.Modal)]
        public void GroundLengthLabel() => Run((doc, db, ed) =>
        {
            using (var tx = db.TransactionManager.StartTransaction())
            {
                var settings = Settings(db,tx);
                var model = Drawing.Model(db,tx);
                var plants = GroundChoices(db,tx,settings);
                Curve line;
                Point3d anchor;
                using (var picker = new GroundLinePicker(ed, tx, model, settings))
                {
                    if (picker.Empty) throw new InvalidOperationException("当前图面没有可测量的线。");
                    ed.PointMonitor += picker.Monitor;
                    try
                    {
                        while (true)
                        {
                            var result = WithoutPointSnapping(() => ed.GetPoint("\n请在线上点取一点："));
                            if (result.Status != PromptStatus.OK) throw new OperationCanceledException();
                            line = picker.Nearest(result.Value.TransformBy(ed.CurrentUserCoordinateSystem), out anchor);
                            if (line != null) break;
                            ed.WriteMessage("\n请在出现提醒描边后点选线条。");
                        }
                    }
                    finally { ed.PointMonitor -= picker.Monitor; }
                }
                var plant = GroundNamePicker.Choose(doc, plants, "标注长度");
                if (string.IsNullOrEmpty(settings.ProjectId)) Drawing.SaveSettings(db, tx, settings);
                var item = new DrawingItem
                {
                    Role = Drawing.Label, Ground = plant.Copy(), GroundLabelMode = "length",
                    Sources = new[] { line.Handle.ToString() }, LabelPlacement = LabelPlacement.ViewAligned,
                    GroundLength = GroundLinePicker.Meters(line, settings)
                };
                var label = CreateInteractiveLabel(ed,db,tx,model,settings,item,
                    new DrawingItem { Role = Drawing.PlantArea, Name = plant.Name }, anchor, GroundPlantText(item,settings));
                plant.Sources.Add(label.Handle.ToString());
                Drawing.SaveSettings(db,tx,settings);
                tx.Commit();
            }
        });

        private static double GroundLineLength(MLeader mark, Transaction tx, ProjectSettings settings, DrawingItem item)
        {
            var source = Drawing.Find(mark.Database, tx, item.Sources?.FirstOrDefault(), mark.OwnerId) as Curve;
            return source != null && GroundLinePicker.Supported(source.ObjectId)
                ? GroundLinePicker.Meters(source,settings) : item.GroundLength;
        }
    }

    internal sealed class GroundLinePicker : IDisposable
    {
        private readonly STRtree<ObjectId> index = new STRtree<ObjectId>();
        private readonly Editor editor;
        private readonly Transaction tx;
        private readonly ProjectSettings settings;
        private readonly IntegerCollection ports = new IntegerCollection();
        private readonly TransientManager graphics = TransientManager.CurrentTransientManager;
        private readonly int tolerance;
        private Curve active;
        private Polyline outline;
        private MText hint;
        private bool drawn, hintDrawn;
        internal bool Empty => index.Count == 0;

        internal GroundLinePicker(Editor editor, Transaction tx, BlockTableRecord model, ProjectSettings settings)
        {
            this.editor = editor;
            this.tx = tx;
            this.settings = settings;
            tolerance = Math.Max(7, Convert.ToInt32(CadApp.GetSystemVariable("PICKBOX")) + 2);
            foreach (ObjectId id in model)
            {
                if (!Supported(id)) continue;
                var curve = (Curve)tx.GetObject(id,OpenMode.ForRead);
                if (!curve.Visible) continue;
                var layer = (LayerTableRecord)tx.GetObject(curve.LayerId,OpenMode.ForRead);
                if (layer.IsOff || layer.IsFrozen) continue;
                try
                {
                    var box = curve.GeometricExtents;
                    index.Insert(new Envelope(box.MinPoint.X,box.MaxPoint.X,box.MinPoint.Y,box.MaxPoint.Y), id);
                }
                catch (Autodesk.AutoCAD.Runtime.Exception) { /* Empty or invalid geometry. */ }
            }
            index.Build();
        }

        internal static bool Supported(ObjectId id)
        {
            switch (id.ObjectClass.DxfName)
            {
                case "LINE": case "ARC": case "CIRCLE": case "ELLIPSE": case "LWPOLYLINE": case "SPLINE": return true;
                case "POLYLINE": return id.ObjectClass.IsDerivedFrom(RXObject.GetClass(typeof(Curve)));
                default: return false;
            }
        }

        internal static double Length(Curve c) => Math.Abs(c.GetDistanceAtParameter(c.EndParam) - c.GetDistanceAtParameter(c.StartParam));
        internal static double Meters(Curve c, ProjectSettings s) => Length(c) * s.MillimetersPerUnit / 1000.0;

        private double Pixel()
        {
            using (var view = editor.GetCurrentView()) return BlockFindMarkers.UnitsPerPixel(view);
        }

        internal Curve Nearest(Point3d point, out Point3d hit)
        {
            hit = point;
            Curve best = null;
            var radius = Pixel() * tolerance;
            foreach (var id in index.Query(new Envelope(point.X-radius,point.X+radius,point.Y-radius,point.Y+radius)))
            {
                var curve = (Curve)tx.GetObject(id, OpenMode.ForRead);
                try
                {
                    var near = curve.GetClosestPointTo(point,Vector3d.ZAxis,false);
                    var distance = new Vector2d(near.X-point.X, near.Y-point.Y).Length;
                    if (distance > radius || Length(curve) <= 1e-9) continue;
                    radius = distance;
                    hit = near;
                    best = curve;
                }
                catch (Autodesk.AutoCAD.Runtime.Exception) { }
            }
            return best;
        }

        internal static Polyline Trace(Curve curve, double pixel)
        {
            if (curve is Polyline pl && pl.Normal.IsEqualTo(Vector3d.ZAxis))
            {
                var copy = new Polyline(pl.NumberOfVertices) { Closed=pl.Closed, Elevation=pl.Elevation };
                for (int i=0; i<pl.NumberOfVertices; i++)
                    copy.AddVertexAt(i,pl.GetPoint2dAt(i),pl.GetBulgeAt(i),0,0);
                return copy;
            }
            var length = Length(curve);
            var segments = curve is Line ? 1 : (int)Math.Min(2048,Math.Max(96,Math.Ceiling(length / (pixel * 3))));
            var outline = new Polyline(segments + 1) { Closed = curve.Closed, Elevation=curve.StartPoint.Z };
            for (int i=0; i<=segments; i++)
            {
                if (i == segments && curve.Closed) break;
                var pt = i == 0 ? curve.StartPoint : i == segments ? curve.EndPoint :
                    curve.GetPointAtDist(length * i / segments);
                outline.AddVertexAt(i,new Point2d(pt.X,pt.Y),0,0,0);
            }
            return outline;
        }

        internal void Monitor(object sender, PointMonitorEventArgs args)
        {
            if (graphics == null || !args.Context.PointComputed) return;
            try { Preview(args.Context.RawPoint); }
            catch (Autodesk.AutoCAD.Runtime.Exception) { Clear(); }
        }

        internal void Preview(Point3d point)
        {
            var curve = Nearest(point,out var hit);
            if (curve != active) Clear();
            if (curve == null) return;
            var pixel = Pixel();
            if (active == null)
            {
                active = curve;
                outline = Trace(curve,pixel);
                BlockFindMarkers.ApplyStyle(outline,settings);
                hint = new MText { Contents=Meters(curve,settings).ToString("F1")+" m", ColorIndex=7 };
            }
            var width = pixel * settings.ReminderWidth;
            if (!drawn || Math.Abs(outline.ConstantWidth-width)>1e-7)
            {
                outline.ConstantWidth = width;
                if (drawn) graphics.UpdateTransient(outline,ports);
                else drawn = graphics.AddTransient(outline,TransientDrawingMode.DirectTopmost,128,ports);
            }
            var axis = ViewLabelGeometry.ViewHorizontal(editor);
            hint.Direction = axis;
            hint.TextHeight = 13 * pixel;
            hint.Location = hit + (axis + Vector3d.ZAxis.CrossProduct(axis)) * (pixel*14);
            if (hintDrawn) graphics.UpdateTransient(hint,ports);
            else hintDrawn = graphics.AddTransient(hint,TransientDrawingMode.DirectTopmost,128,ports);
        }

        private void Clear()
        {
            if (drawn) graphics.EraseTransient(outline,ports);
            if (hintDrawn) graphics.EraseTransient(hint,ports);
            drawn = hintDrawn = false;
            outline?.Dispose(); outline=null;
            hint?.Dispose(); hint=null;
            active=null;
        }
        public void Dispose() => Clear();
    }
}
