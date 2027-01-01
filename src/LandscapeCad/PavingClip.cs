using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Runtime;
using NetTopologySuite.Operation.Polygonize;
using N=NetTopologySuite.Geometries;

namespace CadPlugins.LandscapeCad
{
    // Masks are stored in block coordinates independently of the editable rails.
    internal static class PavingClip
    {
        internal static N.Polygon Polygon(double[][] loops) =>
            new N.Polygon(new N.LinearRing(PavingGeometry.Ring(loops[0])),
                loops.Skip(1).Select(r=>new N.LinearRing(PavingGeometry.Ring(r))).ToArray());

        internal static IEnumerable<T> Parts<T>(N.Geometry g) where T:N.Geometry
        {
            if(g==null || g.IsEmpty) yield break;
            if(g is T value) yield return value;
            else if(g is N.GeometryCollection group)
                foreach(N.Geometry child in group)
                    foreach(var part in Parts<T>(child)) yield return part;
        }

        internal static double[][] Encode(N.Polygon polygon)
        {
            double[] Loop(N.LineString line) => line.Coordinates.Take(line.NumPoints-1)
                .SelectMany(c=>new[]{c.X,c.Y,0d}).ToArray();
            return new[]{Loop(polygon.ExteriorRing)}.Concat(polygon.InteriorRings.Select(Loop)).ToArray();
        }

        internal static N.Geometry Mask(DrawingItem item)
        {
            N.Geometry union=null;
            void Cut(double[][] loops)
            {
                var p=Polygon(loops);
                union=union==null ? p : union.Union(p);
            }
            if(item.EdgeCuts!=null) foreach(var loop in item.EdgeCuts) Cut(new[]{loop});
            if(item.TrimRegions!=null) foreach(var region in item.TrimRegions) Cut(region);
            return union;
        }

        internal static N.Geometry Visible(double[][] loops,N.Geometry mask)
        {
            var result=Polygon(loops).Difference(mask);
            if(result.Area<1e-8) throw new InvalidOperationException("切割后没有剩余区域，已保留原图案。");
            return result;
        }

        internal static Region Net(DrawingItem item)
        {
            var total=PavingGeometry.Net(item.PavingLoops);
            try
            {
                void Subtract(double[][] loops)
                {
                    using(var cut=PavingGeometry.Net(loops))
                        total.BooleanOperation(BooleanOperationType.BoolSubtract,cut);
                    if(total.IsNull) throw new InvalidOperationException("修剪区域无效。");
                }
                if(item.EdgeCuts!=null) foreach(var loop in item.EdgeCuts) Subtract(new[]{loop});
                if(item.TrimRegions!=null) foreach(var region in item.TrimRegions) Subtract(region);
                return total;
            }
            catch {total.Dispose();throw;}
        }

        internal static N.Coordinate[] Samples(Curve curve,Matrix3d transform)
        {
            var points=new List<N.Coordinate>();
            void Add(Point3d p)
            {
                p=p.TransformBy(transform);
                var c=new N.Coordinate(p.X,p.Y);
                if(points.Count==0 || !points.Last().Equals2D(c)) points.Add(c);
            }
            if(curve is Polyline pl)
            {
                int n=pl.NumberOfVertices-(pl.Closed?0:1);
                for(int i=0;i<n;i++)
                {
                    int count=Math.Max(1,(int)Math.Ceiling(Math.Abs(Math.Atan(pl.GetBulgeAt(i)))*720/Math.PI));
                    for(int j=0;j<count;j++) Add(pl.GetPointAtParameter(i+j/(double)count));
                }
            }
            else
            {
                int count=curve is Line ? 1 : curve is Arc arc ? Math.Max(2,(int)Math.Ceiling(arc.TotalAngle*180/Math.PI)) : 360;
                for(int j=0;j<count;j++) Add(curve.GetPointAtParameter(curve.StartParam+(curve.EndParam-curve.StartParam)*j/count));
            }
            Add(curve.Closed ? curve.StartPoint : curve.EndPoint);
            return points.ToArray();
        }

        internal static void Trim(BlockReference block,Transaction tx,Curve cutter,Point3d pick)
        {
            var item=Drawing.PavingRecord(block,tx);
            if(item==null || Drawing.IsLocked(block,tx))
                throw new InvalidOperationException("请选择未锁定的超级填充、超级放样或波打线。");
            var inverse=block.BlockTransform.Inverse();
            var p=pick.TransformBy(inverse);
            var hit=new N.Point(p.X,p.Y);
            var old=Mask(item);
            N.Geometry shape=old==null ? Polygon(item.PavingLoops) : Visible(item.PavingLoops,old);
            var pts=Samples(cutter,inverse);
            if(pts.Length<2) throw new InvalidOperationException("修剪线长度不足。");
            var env=new N.Envelope(shape.EnvelopeInternal);
            env.ExpandBy(Math.Max(env.Width,env.Height)*.2+1);
            var bounds=BedFaces.Factory.ToGeometry(env);
            if(!cutter.Closed)
            {
                // Extend only the end tangents. Intermediate bends stay fixed.
                void Extend(int i,int j)
                {
                    var a=pts[i];var b=pts[j];
                    if(!env.Covers(a)) return;
                    double t=2*(env.Width+env.Height)/a.Distance(b);
                    pts[i]=new N.Coordinate(a.X+(a.X-b.X)*t,a.Y+(a.Y-b.Y)*t);
                }
                Extend(0,1);Extend(pts.Length-1,pts.Length-2);
            }
            var line=new N.LineString(pts);
            if(!line.IsSimple || line.Distance(hit)<1e-8)
                throw new InvalidOperationException("请选择无自交的切割线，并在切割线一侧点取。");
            var faces=new Polygonizer();
            faces.Add(bounds.Boundary.Union(line));
            var selected=faces.GetPolygons().OfType<N.Polygon>().FirstOrDefault(f=>f.Contains(hit));
            if(selected==null) throw new InvalidOperationException("没有找到点选的一侧。");
            var area=shape.Intersection(selected).Area;
            if(area<1e-8 || shape.Area-area<1e-8)
                throw new InvalidOperationException("修剪线未将该模块分成可保留和可切除的区域。");
            item.TrimRegions=(item.TrimRegions??Array.Empty<double[][]>()).Concat(new[]{Encode(selected)}).ToArray();
            PavingModule.Rebuild(block,tx,Drawing.ReadSettings(block.Database,tx),item);
        }

        // Only cut printable seams. Retain complete nonplot control paths.
        internal static void ClipSeams(BlockTableRecord def,Transaction tx,N.Geometry mask)
        {
            if(mask==null) return;
            var prepared=NetTopologySuite.Geometries.Prepared.PreparedGeometryFactory.Prepare(mask);
            foreach(var id in def.Cast<ObjectId>().ToArray())
            {
                if(!(tx.GetObject(id,OpenMode.ForRead) is Curve curve) || LayerMapping.IsControl(curve,tx)) continue;
                var pts=Samples(curve,Matrix3d.Identity);
                if(pts.Length<2) continue;
                var line=new N.LineString(pts);
                if(!prepared.Intersects(line)) continue;
                foreach(var piece in Parts<N.LineString>(line.Difference(mask)))
                {
                    if(piece.Length<1e-7) continue;
                    var a=piece.GetCoordinateN(0);var b=piece.GetCoordinateN(piece.NumPoints-1);
                    Curve replacement;
                    if(piece.NumPoints==2) replacement=new Line(new Point3d(a.X,a.Y,0),new Point3d(b.X,b.Y,0));
                    else
                    {
                        var poly=new Polyline(piece.NumPoints);
                        foreach(var c in piece.Coordinates) poly.AddVertexAt(poly.NumberOfVertices,new Point2d(c.X,c.Y),0,0,0);
                        replacement=poly;
                    }
                    Drawing.Append(def,tx,replacement,curve.LayerId);
                    replacement.Color=curve.Color;
                }
                if(!curve.IsWriteEnabled) curve.UpgradeOpen();
                curve.Erase();
            }
        }
    }

    public sealed partial class Commands
    {
        [CommandMethod("LANDCAD_SUPERTRIM",CommandFlags.Modal)]
        public void SuperTrim()=>Run((doc,db,ed)=>
        {
            var id=Pick(ed,"请选择修剪线：",false,typeof(Line),typeof(Polyline),typeof(Arc),typeof(Circle),typeof(Ellipse),typeof(Spline));
            var options=new PromptEntityOptions("\n点选模块中要切除的部分：");
            options.SetRejectMessage("\n请选择超级填充、超级放样或波打线。");
            options.AddAllowedClass(typeof(BlockReference),true);
            var result=ed.GetEntity(options);
            if(result.Status!=PromptStatus.OK) return;
            using(var tx=db.TransactionManager.StartTransaction())
            {
                var block=(BlockReference)tx.GetObject(result.ObjectId,OpenMode.ForRead);
                var cutter=(Curve)tx.GetObject(id,OpenMode.ForRead);
                if(block.OwnerId!=db.CurrentSpaceId||cutter.OwnerId!=db.CurrentSpaceId)
                    throw new InvalidOperationException("请在当前空间选择修剪线和铺装模块。");
                PavingClip.Trim(block,tx,cutter,
                    result.PickedPoint.TransformBy(ed.CurrentUserCoordinateSystem));
                tx.Commit();
            }
            ed.WriteMessage("\n已修剪。双击模块确认可恢复修剪前的图案。");
        },modelOnly:false);
    }
}
