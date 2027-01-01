using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using NetTopologySuite.Geometries;
using NetTopologySuite.Triangulate.Polygon;
using Line = Autodesk.AutoCAD.DatabaseServices.Line;

namespace CadPlugins.LandscapeCad
{
    // Each loop stores local x, y and outgoing bulge per vertex. The first is the shell.
    // Area and editing use the original arcs. Only the graphic is tessellated.
    internal static class PavingGeometry
    {
        internal static double[] Encode(Polyline poly, Point3d origin)
        {
            var values = new double[poly.NumberOfVertices * 3];
            for (int i = 0; i < poly.NumberOfVertices; i++)
            {
                var p = poly.GetPoint2dAt(i);
                values[3*i] = p.X - origin.X;
                values[3*i+1] = p.Y - origin.Y;
                values[3*i+2] = poly.GetBulgeAt(i);
            }
            return values;
        }

        internal static Polyline Outline(double[] loop)
        {
            var poly = new Polyline(loop.Length/3);
            for (int i = 0; i < loop.Length; i += 3)
                poly.AddVertexAt(i/3, new Point2d(loop[i], loop[i+1]), loop[i+2], 0, 0);
            poly.Closed = true;
            return poly;
        }

        internal static Region Net(double[][] loops)
        {
            var boundaries = loops.Select(Outline).ToArray();
            try { return RegionGeometry.Net(boundaries[0], boundaries.Skip(1)); }
            finally { foreach (var boundary in boundaries) boundary.Dispose(); }
        }

        internal static Coordinate[] Ring(double[] loop)
        {
            var ring = new List<Coordinate>();
            using (var p = Outline(loop))
            {
                for (int i=0; i<p.NumberOfVertices; i++)
                {
                    ring.Add(new Coordinate(loop[i*3],loop[i*3+1]));
                    double sweep = Math.Abs(4*Math.Atan(loop[3*i+2]));
                    if (sweep == 0) continue;
                    int count = Math.Max(2,(int)Math.Ceiling(sweep*180/Math.PI));
                    for (int k=1; k<count; k++)
                    {
                        var pt = p.GetPointAtParameter(i+k/(double)count);
                        ring.Add(new Coordinate(pt.X,pt.Y));
                    }
                }
            }
            ring.Add(ring[0].Copy());
            return ring.ToArray();
        }

        internal static bool Contains(double[][] loops, Point3d local)
        {
            var point = new Coordinate(local.X,local.Y);
            bool In(double[] l) => NetTopologySuite.Algorithm.PointLocation.IsInRing(point,Ring(l));
            return In(loops[0]) && !loops.Skip(1).Any(In);
        }

        internal static IEnumerable<Entity> Artwork(DrawingItem item, double[][] loops=null)
        {
            var rings = (loops??item.PavingLoops).Select(Ring).ToArray();
            Point3d Position(Coordinate c) => new Point3d(c.X,c.Y,0);
            if (item.PavingLines == null && item.Pattern == "SOLID")
            {
                var polygon = new Polygon(new LinearRing(rings[0]),rings.Skip(1).Select(r=>new LinearRing(r)).ToArray());
                var faces = PolygonTriangulator.Triangulate(polygon);
                for (int i=0; i<faces.NumGeometries; i++)
                {
                    var p = faces.GetGeometryN(i).Coordinates;
                    yield return new Solid(Position(p[0]),Position(p[1]),Position(p[2]),Position(p[2]));
                }
                yield break;
            }
            if (item.PavingLines == null || item.PavingLines.Length == 0 || !(item.PatternScale > 0))
                throw new InvalidOperationException("没有可用的图案线，请重新选择图案。");
            var origin = new Point2d(item.OriginX ?? 0, item.OriginY ?? 0);
            double scale = item.PatternScale, angle = item.PatternAngle;
            var cuts = new List<double>();
            var coincident = new List<(double lo,double hi)>();
            int work = 0;
            foreach (var row in item.PavingLines)
            {
                var start = origin + new Vector2d(row[1],row[2]).RotateBy(angle)*scale;
                var axis = Vector2d.XAxis.RotateBy(row[0]*Math.PI/180 + angle);
                var up = new Vector2d(-axis.Y,axis.X);
                double pitch = row[4]*scale, shift = row[3]*scale;
                var dashes = row.Skip(5).Select(d=>d*scale).ToArray();
                double cycle = dashes.Sum(Math.Abs);
                if (Math.Abs(pitch)<1e-12) throw new InvalidOperationException("重复间距过小。");
                var projected = rings.Select(r=>r.Select(pt=>
                {
                    var d = new Point2d(pt.X,pt.Y)-start;
                    return new Point2d(d.DotProduct(axis),d.DotProduct(up));
                }).ToArray()).ToArray();
                var shell = projected[0];
                double low = shell.Min(p=>p.Y), high = shell.Max(p=>p.Y);
                double first = Math.Ceiling(Math.Min(low/pitch,high/pitch)-1e-9);
                double last = Math.Floor(Math.Max(low/pitch,high/pitch)+1e-9);
                if (last-first>100000 || Math.Abs(first)>1e14 || Math.Abs(last)>1e14) throw Dense();
                for (double n=first; n<=last; n++)
                {
                    double y=n*pitch;
                    cuts.Clear();
                    coincident.Clear();
                    foreach (var polygon in projected)
                    {
                        if ((work+=polygon.Length)>30000000) throw Dense();
                        for (int k=1; k<polygon.Length; k++)
                        {
                            var a=polygon[k-1]; var b=polygon[k];
                            double ay=a.Y-y, by=b.Y-y;
                            if (Math.Abs(ay)<1e-8) ay=0;
                            if (Math.Abs(by)<1e-8) by=0;
                            if (ay==0 && by==0) coincident.Add((Math.Min(a.X,b.X),Math.Max(a.X,b.X)));
                            if ((ay>0)!=(by>0)) cuts.Add(a.X+(b.X-a.X)*ay/(ay-by));
                        }
                    }
                    // Even/odd scan conversion clips concavities and islands in the same pass.
                    cuts.Sort();
                    Point3d At(double t) => new Point3d(start.X+axis.X*t+up.X*y,start.Y+axis.Y*t+up.Y*y,0);
                    if (coincident.Count>0)
                    {
                        foreach (var pair in coincident) { cuts.Add(pair.lo); cuts.Add(pair.hi); }
                        cuts.Sort();
                    }
                    bool inside = false;
                    for (int i=0; i+1<cuts.Count; i++)
                    {
                        var left=cuts[i]; var right=cuts[i+1];
                        if (coincident.Count==0) inside=!inside;
                        else
                        {
                            if (right-left<1e-8) continue;
                            double middle=(left+right)/2;
                            if (coincident.Any(c=>middle>=c.lo && middle<=c.hi)) continue;
                            inside = projected.Count(poly=>InRing(poly,middle,y))%2!=0;
                        }
                        if (!inside || right-left<1e-8) continue;
                        if (cycle < 1e-10) { yield return new Line(At(left),At(right)); continue; }
                        double begin = left + (n*shift-left)%cycle;
                        if (begin>left) begin-=cycle;
                        if ((right-begin)/cycle>150000 || begin+cycle<=begin) throw Dense();
                        for (var pos=begin; pos<right; pos+=cycle)
                        {
                            double t=pos;
                            foreach (var dash in dashes)
                            {
                                var from=Math.Max(t,left); var to=Math.Min(t+dash,right);
                                if (dash==0 && t>=left && t<right)
                                    yield return new Line(At(t),At(Math.Min(right,t+cycle*.005)));
                                else if (to-from>1e-8) yield return new Line(At(from),At(to));
                                t+=Math.Abs(dash);
                            }
                        }
                    }
                }
            }
        }

        private static bool InRing(Point2d[] ring, double x, double y)
        {
            bool inside=false;
            for (int i=1;i<ring.Length;i++)
            {
                var a=ring[i-1]; var b=ring[i];
                if ((a.Y>y)!=(b.Y>y) && x<a.X+(y-a.Y)*(b.X-a.X)/(b.Y-a.Y)) inside=!inside;
            }
            return inside;
        }

        internal static InvalidOperationException Dense() =>
            new InvalidOperationException("图案过密，请增大尺寸、间距或比例后重试。");
    }
}
