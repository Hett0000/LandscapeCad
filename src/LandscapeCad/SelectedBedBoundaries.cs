using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using NetTopologySuite.Geometries;
using Coordinate = NetTopologySuite.Geometries.Coordinate;

namespace CadPlugins.LandscapeCad
{
    public sealed partial class Commands
    {
        private const string ExtractLayer = "绿化-提取封闭线";
        [CommandMethod("LANDCAD_EXTRACTBEDS", CommandFlags.Modal)]
        public void ExtractSelectedBeds()
        {
#if NETCOREAPP
            ExtractBedSelection();
#else
            AppDomain.CurrentDomain.AssemblyResolve += ResolveTopologyBuffers;
            try { ExtractBedSelection(); }
            finally { AppDomain.CurrentDomain.AssemblyResolve -= ResolveTopologyBuffers; }
#endif
        }

        // NTS references the .NET Standard facade 4.0.2 while System.Memory on net48 uses 4.0.3.
        private static System.Reflection.Assembly ResolveTopologyBuffers(object sender, ResolveEventArgs args)
        {
            if (args.Name != "System.Buffers, Version=4.0.2.0, Culture=neutral, PublicKeyToken=cc7b13ffcd2ddd51") return null;
            var path = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(typeof(Commands).Assembly.Location), "System.Buffers.dll");
            return System.Reflection.Assembly.LoadFrom(path);
        }

        private static void ExtractBedSelection() => Run((doc, db, ed) =>
        {
            using (var tx = db.TransactionManager.StartTransaction())
            {
                var settings = Drawing.ReadSettings(db, tx);
                var precision = settings.BedGapTolerance;
                var references = false;
                var options = new PromptSelectionOptions { RejectObjectsFromNonCurrentSpace = true };
                void Prompt()
                {
                    var keys = "[包含参照与墙体(E)<" + (references ? "是" : "否") + ">/设置精度(D)<" + precision.ToString("0.######") + ">]";
                    options.MessageForAdding = "\n请选择需要提取的灌木地被线或 " + keys + "：";
                }
                options.SetKeywords("[包含参照与墙体(E)/设置精度(D)]", "E D");
                Prompt();
                options.KeywordInput += (s,e) =>
                {
                    if (e.Input.Equals("E", StringComparison.OrdinalIgnoreCase)) references = !references;
                    else precision = AskNumber(ed,"最大补口距离（绘图单位，0 仅提取已闭合区域）",precision,true);
                    Prompt();
                    ed.WriteMessage(options.MessageForAdding);
                };
                var selection = ed.GetSelection(options);
                if (selection.Status != PromptStatus.OK) return;
                var model = Drawing.Model(db, tx);
                var reader = new BedLineReader(tx, settings, references, Math.Min(1 / Math.Max(settings.MillimetersPerUnit, 1e-6),
                    precision > 0 ? precision / 32 : 0.1 / Math.Max(settings.MillimetersPerUnit, 1e-6)));
                foreach (var id in selection.Value.GetObjectIds())
                {
                    var entity = tx.GetObject(id, OpenMode.ForRead) as Entity;
                    if (entity?.OwnerId == model.ObjectId) reader.Read(entity, Matrix3d.Identity);
                }
                var existing = new Dictionary<double,List<Polygon>>();
                foreach (ObjectId id in model)
                {
                    if (id.ObjectClass.DxfName != "LWPOLYLINE") continue;
                    var poly = (Polyline)tx.GetObject(id,OpenMode.ForRead);
                    if (!poly.Closed || poly.NumberOfVertices < 3 || !IsTemporaryBed(poly,tx,settings)) continue;
                    var sample = reader.Sample(poly, Matrix3d.Identity);
                    if (sample == null) continue;
                    var polygon = BedFaces.Factory.CreatePolygon(sample.Coordinates);
                    if (!polygon.IsValid) continue;
                    var z = Math.Round(poly.Elevation,6);
                    if (!existing.TryGetValue(z,out var list)) existing[z] = list = new List<Polygon>();
                    list.Add(polygon);
                }
                var added = new ObjectIdCollection();
                ObjectId layer = ObjectId.Null;
                foreach (var plane in reader.Planes)
                {
                    if (!existing.TryGetValue(plane.Key,out var used)) used = new List<Polygon>();
                    foreach (var face in BedFaces.Extract(plane.Value, precision, used))
                    {
                        if (layer.IsNull) layer = Drawing.Layer(db, tx, ExtractLayer, 0xff0000);
                        var vertices = face.ExteriorRing.Coordinates;
                        var poly = new Polyline(vertices.Length-1) { Elevation = plane.Key, Closed = true, ColorIndex = 10 };
                        for (int i = 0; i < vertices.Length-1; i++)
                            poly.AddVertexAt(i,new Point2d(vertices[i].X,vertices[i].Y),0,0,0);
                        Drawing.Append(model,tx,poly,layer);
                        if (string.IsNullOrEmpty(settings.ProjectId)) Drawing.SaveSettings(db, tx, settings);
                        Drawing.SaveItem(poly, new DrawingItem { Role = Drawing.Temporary }, tx, settings);
                        added.Add(poly.ObjectId);
                    }
                }
                if (added.Count > 0)
                    ((DrawOrderTable)tx.GetObject(model.DrawOrderTableId, OpenMode.ForWrite)).MoveToTop(added);
                settings.BedGapTolerance = precision;
                Drawing.SaveSettings(db,tx,settings);
                tx.Commit();
                ed.WriteMessage("\n已提取 {0} 条封闭 PL 线；补口精度 {1}。", added.Count, precision);
                if (reader.Skipped > 0) ed.WriteMessage(" 跳过 {0} 个无法读取或非水平的元素。", reader.Skipped);
            }
        });

        private sealed class BedLineReader
        {
            private readonly Transaction tx;
            private readonly bool references;
            private readonly double deviation;
            private readonly HashSet<ObjectId> path = new HashSet<ObjectId>();
            internal readonly Dictionary<double,List<LineString>> Planes = new Dictionary<double,List<LineString>>();
            internal int Skipped;
            private readonly ProjectSettings settings;
            internal BedLineReader(Transaction tx, ProjectSettings settings, bool references, double deviation)
            { this.settings = settings; this.tx = tx; this.references = references; this.deviation = deviation; }

            internal void Read(Entity e, Matrix3d transform)
            {
                if (!e.Visible || e.Layer == "-0LS " + ExtractLayer ||
                    e is Polyline ring && !ring.ExtensionDictionary.IsNull && ring.Database!=null &&
                    Drawing.ReadItem(ring,tx,settings)?.Role==Drawing.Temporary) return;
                if (!e.LayerId.IsNull)
                {
                    var layer = (LayerTableRecord)tx.GetObject(e.LayerId,OpenMode.ForRead);
                    if (layer.IsOff || layer.IsFrozen) return;
                }
                var type = e.GetRXClass().DxfName ?? "";
                bool wall = type.IndexOf("WALL",StringComparison.OrdinalIgnoreCase) >= 0 ||
                    e.Layer.IndexOf("WALL",StringComparison.OrdinalIgnoreCase) >= 0 || e.Layer.Contains("墙");
                if (wall && !references) return;
                if (e is Curve curve && !(curve is Ray) && !(curve is Xline))
                {
                    try
                    {
                        var line = Sample(curve,transform);
                        if (line == null) { Skipped++; return; }
                        var z = Math.Round(curve.StartPoint.TransformBy(transform).Z,6);
                        if (!Planes.TryGetValue(z,out var list)) Planes[z] = list = new List<LineString>();
                        list.Add(line);
                    }
                    catch (Autodesk.AutoCAD.Runtime.Exception) { Skipped++; }
                    return;
                }
                if (!references) return;
                if (e is BlockReference block && !(block is Table))
                {
                    var id = block.BlockTableRecord;
                    if (!path.Add(id)) return;
                    try
                    {
                        var def = (BlockTableRecord)tx.GetObject(id,OpenMode.ForRead);
                        foreach (ObjectId child in def)
                            if (tx.GetObject(child,OpenMode.ForRead) is Entity entity) Read(entity,transform * block.BlockTransform);
                    }
                    finally { path.Remove(id); }
                }
                else if (wall && !(e is DBText) && !(e is MText))
                {
                    var pieces = new DBObjectCollection();
                    try
                    {
                        e.Explode(pieces);
                        foreach (DBObject piece in pieces)
                            if (piece is Curve || piece is BlockReference) Read((Entity)piece,transform);
                    }
                    catch (Autodesk.AutoCAD.Runtime.Exception) { Skipped++; }
                    finally { foreach (DBObject piece in pieces) piece.Dispose(); }
                }
            }

            internal LineString Sample(Curve curve, Matrix3d transform)
            {
                Point3d At(double t) => curve.GetPointAtParameter(t).TransformBy(transform);
                var first = At(curve.StartParam);
                var points = new List<Coordinate> { new Coordinate(first.X,first.Y) };
                bool planar = true;
                void Span(double a, Point3d start, double b, Point3d end, int depth)
                {
                    var m = (a+b)*0.5;
                    var mid = At(m);
                    var chord = new LineSegment(start.X,start.Y,end.X,end.Y);
                    bool Near(Point3d p)
                    {
                        if (Math.Abs(p.Z-first.Z) > 1e-6) planar = false;
                        return chord.Distance(new Coordinate(p.X,p.Y)) <= deviation;
                    }
                    bool flat = Near(mid) & Near(At((a+m)/2)) & Near(At((m+b)/2));
                    if (!planar) return;
                    if (!flat && depth < 24)
                    { Span(a,start,m,mid,depth+1); Span(m,mid,b,end,depth+1); }
                    else
                    {
                        if (Math.Abs(end.Z-first.Z) > 1e-6) planar = false;
                        var p = new Coordinate(end.X,end.Y);
                        if (!points[points.Count-1].Equals2D(p)) points.Add(p);
                    }
                }
                int sections = curve is Polyline || curve is Polyline2d || curve is Polyline3d
                    ? Math.Max(1,(int)Math.Round(curve.EndParam-curve.StartParam))
                    : curve is Line ? 1 : 16;
                double a0 = curve.StartParam;
                for (int i=1; i<=sections && planar; i++)
                {
                    double b = i==sections ? curve.EndParam : curve.StartParam + (curve.EndParam-curve.StartParam)*i/sections;
                    Span(a0,At(a0),b,At(b),0);
                    a0=b;
                }
                if (!planar || points.Count < 2) return null;
                if (curve.Closed) points[points.Count-1] = points[0];
                return BedFaces.Factory.CreateLineString(points.ToArray());
            }
        }
    }
}
