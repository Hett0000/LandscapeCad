using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;

namespace CadPlugins.LandscapeCad
{
    // Open bands store two rails in one closed polyline. Closed bands store the
    // two matching rings (outer first). Keep arc bulges on all editable edges.
    internal static class PavingLoft
    {
        internal static Polyline Path(Curve curve)
        {
            if (curve is Polyline pl)
            {
                if (pl.NumberOfVertices<2 || !pl.Normal.IsEqualTo(Vector3d.ZAxis))
                    throw new InvalidOperationException("请选择水平二维多段线。");
                var copy=PavingGeometry.Outline(PavingGeometry.Encode(pl,Point3d.Origin));
                copy.Closed=pl.Closed;
                copy.Elevation=pl.Elevation;
                return copy;
            }
            double bulge=0;
            Point3d start=curve.StartPoint, end=curve.EndPoint;
            if (curve is Arc arc && arc.Normal.IsParallelTo(Vector3d.ZAxis))
                bulge=Math.Tan(arc.TotalAngle/4)*Math.Sign(arc.Normal.Z);
            else if (curve is Circle circle && circle.Normal.IsParallelTo(Vector3d.ZAxis))
            {
                start=circle.Center+Vector3d.XAxis*circle.Radius;
                end=circle.Center-Vector3d.XAxis*circle.Radius;
                bulge=1;
            }
            else if (!(curve is Line) || Math.Abs(end.Z-start.Z)>1e-7)
                throw new InvalidOperationException("路径支持水平直线、圆弧、圆和二维多段线。");
            var result=new Polyline(2){Elevation=start.Z};
            result.AddVertexAt(0,new Point2d(start.X,start.Y),bulge,0,0);
            result.AddVertexAt(1,new Point2d(end.X,end.Y),curve is Circle ? 1 : 0,0,0);
            result.Closed=curve is Circle;
            return result;
        }

        // Signed double area, including the circular segment on each bulged edge.
        // A small normal probe can fall outside the tessellated approximation of a circle.
        internal static bool CounterClockwise(Polyline path)
        {
            var origin=path.GetPoint2dAt(0);
            double area=0;
            for(int i=0;i<path.NumberOfVertices;i++)
            {
                var a=path.GetPoint2dAt(i)-origin;
                var b=path.GetPoint2dAt((i+1)%path.NumberOfVertices)-origin;
                area+=a.X*b.Y-b.X*a.Y;
                double bulge=path.GetBulgeAt(i);
                if(Math.Abs(bulge)<1e-10) continue;
                double theta=4*Math.Atan(bulge);
                double radius=(b-a).Length*(1+bulge*bulge)/(4*bulge);
                area+=radius*radius*(theta-Math.Sin(theta));
            }
            return area>0;
        }

        internal static Polyline Offset(Polyline path,double left)
        {
            if (left==0) return Path(path);
            // A short first leg can be trimmed past its midpoint at an inside
            // corner. Probe the longest segment, then restore the source indexing.
            int probe=0, segments=path.NumberOfVertices-(path.Closed?0:1);
            double longest=0;
            for(int i=0;i<segments;i++)
            {
                double length=path.GetPointAtParameter(i).DistanceTo(path.GetPointAtParameter(i+1));
                if(length>longest){longest=length;probe=i;}
            }
            double sample=probe+.5;
            var tangent=path.GetFirstDerivative(sample).GetNormal();
            var normal=Vector3d.ZAxis.CrossProduct(tangent);
            var target=path.GetPointAtParameter(sample)+normal*left;
            foreach(double distance in new[]{left,-left})
            {
                DBObjectCollection parts;
                try { parts=path.GetOffsetCurves(distance); }
                catch (Autodesk.AutoCAD.Runtime.Exception) { continue; }
                try
                {
                    if (parts.Count!=1 || !(parts[0] is Curve curve)) continue;
                    var rail=Path(curve);
                    try
                    {
                        if (rail.NumberOfVertices!=path.NumberOfVertices || rail.Closed!=path.Closed) continue;
                        var close=rail.GetClosestPointTo(target,false);
                        if (close.DistanceTo(target)>Math.Max(1e-5,Math.Abs(left)*1e-6)) continue;
                        double param=rail.GetParameterAtPoint(close);
                        if(param>=segments || rail.GetFirstDerivative(param).DotProduct(tangent)<0)
                        {
                            rail.ReverseCurve();
                            param=rail.GetParameterAtPoint(close);
                        }
                        if(param>=segments || rail.GetFirstDerivative(param).GetNormal().DotProduct(tangent)<.999999) continue;
                        int segment=((int)param-probe+segments)%segments;
                        if (!rail.Closed && segment!=0) continue;
                        var aligned=new Polyline(rail.NumberOfVertices){Elevation=path.Elevation,Closed=path.Closed};
                        for (int i=0;i<rail.NumberOfVertices;i++)
                        {
                            int j=(segment+i)%rail.NumberOfVertices;
                            aligned.AddVertexAt(i,rail.GetPoint2dAt(j),rail.GetBulgeAt(j),0,0);
                        }
                        return aligned;
                    }
                    finally { rail.Dispose(); }
                }
                finally { foreach (DBObject part in parts) part.Dispose(); }
            }
            throw new InvalidOperationException("路径偏移后发生折返、分段或内弧消失，请减小放样宽度或调整路径。");
        }

        internal static List<Polyline> Band(Polyline path,double width,int side)
        {
            if (!(width>1e-8) || double.IsInfinity(width)) throw new InvalidOperationException("放样宽度须大于零。");
            using (var a=Offset(path,side==0 ? -width/2 : Math.Min(0,side)*width))
            using (var b=Offset(path,side==0 ? width/2 : Math.Max(0,side)*width))
                return Between(a,b);
        }

        internal static List<Polyline> Between(Polyline a,Polyline b)
        {
            if (a.Closed)
            {
                var outer=a.Area>b.Area ? a : b;
                return new List<Polyline>{Path(outer),Path(outer==a ? b : a)};
            }
            var shell=Path(a);
            int n=a.NumberOfVertices;
            shell.SetBulgeAt(n-1,0);
            for (int j=n-1;j>=0;j--)
                shell.AddVertexAt(shell.NumberOfVertices,b.GetPoint2dAt(j),j>0 ? -b.GetBulgeAt(j-1) : 0,0,0);
            shell.Closed=true;
            return new List<Polyline>{shell};
        }

        private static Polyline Rail(double[][] loops,int side)
        {
            if (loops.Length==2) return PavingGeometry.Outline(loops[side]);
            var loop=loops[0];
            int n=loop.Length/6;
            var rail=new Polyline(n);
            for (int i=0;i<n;i++)
            {
                int j=side==0 ? i : 2*n-1-i;
                rail.AddVertexAt(i,new Point2d(loop[3*j],loop[3*j+1]),
                    i==n-1 ? 0 : side==0 ? loop[3*j+2] : -loop[3*j-1],0,0);
            }
            return rail;
        }

        // Unroll the band, cut the PAT in station/width coordinates, then map
        // each fragment back between matching line or arc segments.
        internal static IEnumerable<Entity> Draw(DrawingItem item)
        {
            using (var a=Rail(item.PavingLoops,0))
            using (var b=Rail(item.PavingLoops,1))
            {
                int count=a.NumberOfVertices-(a.Closed?0:1);
                var distances=new double[count+1];
                for (int i=0;i<count;i++)
                {
                    double la=a.GetDistanceAtParameter(i+1)-a.GetDistanceAtParameter(i);
                    double lb=b.GetDistanceAtParameter(i+1)-b.GetDistanceAtParameter(i);
                    double span=item.LoftMaxArc && (a.GetBulgeAt(i)!=0 || b.GetBulgeAt(i)!=0) ? Math.Max(la,lb) : (la+lb)/2;
                    if (!(span>1e-8)) throw new InvalidOperationException("路径有零长段。");
                    distances[i+1]=distances[i]+span;
                }
                double length=distances[count], width=item.LoftWidth;
                var origin=new Point3d(item.OriginX??0,item.OriginY??0,0);
                var near=a.GetClosestPointTo(origin,false);
                var param=a.GetParameterAtPoint(near);
                int index=Math.Min((int)param,count-1);
                var across=b.GetPointAtParameter(param)-near;
                var ox=distances[index]+(distances[index+1]-distances[index])*(param-index);
                var oy=across.Length>1e-9 ? (origin-near).DotProduct(across)/across.DotProduct(across)*width : 0;
                double pitch=item.LoftTile==null ? item.LoftLength : item.LoftTile.Pitch(width,item.PatternScale);
                double spacing=pitch>0 ? 1+item.LoftGap/pitch : 1;
                var flat=new DrawingItem {
                    PavingLoops=new[]{new[]{0d,0,0,length/spacing,0,0,length/spacing,width,0,0,width,0}},
                    PavingLines=item.PavingLines, Pattern=item.Pattern, PatternScale=item.PatternScale,
                    PatternAngle=item.PatternAngle, OriginX=ox/spacing, OriginY=oy };
                var pieces=item.LoftTile==null ? PavingGeometry.Artwork(flat) :
                    item.LoftTile.Repeat(length/spacing,width,ox/spacing,oy,item.PatternScale,item.PatternAngle,a.Closed);
                foreach (var piece in pieces)
                using (piece)
                {
                    if (!(piece is Line line)) continue;
                    var p=line.StartPoint; var q=line.EndPoint;
                    if (q.X<p.X) { var tmp=p;p=q;q=tmp; }
                    double x0=p.X*spacing,x1=q.X*spacing;
                    int first=Array.BinarySearch(distances,x0);
                    if(first<0) first=~first-1;
                    first=Math.Max(0,Math.Min(count-1,first));
                    for(int i=first;i<count && distances[i]<=x1+1e-8;i++)
                    {
                        double from=Math.Max(x0,distances[i]),to=Math.Min(x1,distances[i+1]);
                        double span=distances[i+1]-distances[i];
                        bool transverse=x1-x0<1e-8;
                        if (!transverse && to-from<1e-8) continue;
                        Point3d Map(double f)
                        {
                            double x=from+(to-from)*f;
                            double t=i+Math.Max(0,Math.Min(1,(x-distances[i])/span));
                            double y=p.Y+(q.Y-p.Y)*(transverse ? f : (x-x0)/(x1-x0));
                            var u=a.GetPointAtParameter(t);
                            return u+(b.GetPointAtParameter(t)-u)*(y/width);
                        }
                        var head=Map(0); var tail=Map(1);
                        if(head.DistanceTo(tail)<1e-8) continue;
                        if (transverse || (a.GetBulgeAt(i)==0 && b.GetBulgeAt(i)==0 &&
                            (Math.Abs(q.Y-p.Y)<1e-8 || (a.GetPointAtParameter(i+1)-a.GetPointAtParameter(i))
                                .IsEqualTo(b.GetPointAtParameter(i+1)-b.GetPointAtParameter(i)))))
                            yield return new Line(head,tail);
                        else
                        {
                            var mid=Map(.5);
                            if (Math.Abs(q.Y-p.Y)<1e-8 && Math.Abs(a.GetBulgeAt(i)-b.GetBulgeAt(i))<1e-7 &&
                                (mid-head).CrossProduct(tail-mid).Length>1e-8)
                            {
                                using(var arc=new CircularArc3d(head,mid,tail))
                                {
                                    bool ccw=arc.Normal.Z>0;
                                    var u=(ccw ? head : tail)-arc.Center;
                                    var v=(ccw ? tail : head)-arc.Center;
                                    yield return new Arc(arc.Center,arc.Radius,Math.Atan2(u.Y,u.X),Math.Atan2(v.Y,v.X));
                                }
                            }
                            else
                            {
                                var last=head;
                                int steps=Math.Max(1,(int)Math.Ceiling((to-from)/span*64));
                                for(int k=1;k<=steps;k++)
                                {
                                    var next=Map(k/(double)steps);
                                    yield return new Line(last,next);
                                    last=next;
                                }
                            }
                        }
                        if(transverse) break;
                    }
                }
            }
        }
    }
}
