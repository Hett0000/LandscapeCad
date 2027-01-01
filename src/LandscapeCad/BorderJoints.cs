using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;

namespace CadPlugins.LandscapeCad
{
    // The nearest course establishes a single joint grid for each continuous run.
    // Rail positions are measured on the same normal (or radius) across all courses.
    internal static class BorderJoints
    {
        private const double Eps=1e-7;

        internal static int Reference(IList<BorderCourse> courses,int position)
        {
            if(position==1) return 0;
            if(position==2) return courses.Count-1;
            double middle=courses.Sum(r=>r.Width)/2,edge=0;
            for(int i=0;i<courses.Count;i++)
            {
                edge+=courses[i].Width;
                if(edge>=middle-Eps) return i;
            }
            return courses.Count-1;
        }

        internal sealed class Grid
        {
            private readonly double origin,span,nominal,step;
            private readonly bool ring;
            internal Grid(IList<BorderCourse> courses,int referenceIndex,double left,double right,int alignment,double anchor,bool closed)
            {
                var reference=courses[referenceIndex];
                ring=closed;
                span=right-left;
                nominal=step=reference.Pitch;
                double count=Math.Floor(span/nominal+1e-9);
                if(count>=1 && span/count<=nominal*(1+reference.Stretch)+Eps) step=span/count;
                else if(ring) step=span/Math.Max(1,count+1);
                if(ring)
                {
                    // A center baseline can run through the narrow (e.g. 100 mm)
                    // course. Close the ring on whole groups of the wider bricks.
                    double multiple=1;
                    foreach(var row in courses)
                    {
                        double ratio=row.Pitch/nominal;
                        if(ratio>multiple && Math.Abs(ratio-Math.Round(ratio))<1e-8)
                            multiple=Math.Round(ratio);
                    }
                    if(multiple>1 && span>=multiple*nominal)
                    {
                        double groups=Math.Max(1,Math.Floor(span/(nominal*multiple)+1e-9));
                        if(span/(multiple*groups)>nominal*(1+reference.Stretch)+Eps) groups++;
                        step=span/(multiple*groups);
                    }
                }
                origin=left;
                if(alignment==2) origin=anchor;
                else if(alignment==1) origin=(left+right)/2;
                else if(!ring && reference.Start=="自动计算" && count>=1)
                {
                    // Combine the remainder with one full brick before balancing the ends.
                    double rest=span-count*step;
                    if(rest>Eps) origin+=(step+rest)/2;
                }
            }

            internal double Spacing(BorderCourse r)
            {
                if(Math.Abs(r.Pitch-nominal)<=Eps) return step;
                double ratio=r.Pitch/nominal;
                if(ring)
                {
                    // Retain exact subdivisions even when the ring has no integral
                    // number of nominal bricks. Other sizes also close without a sliver.
                    return span/Math.Max(1,Math.Round(span/(step*ratio)));
                }
                double multiple=Math.Max(ratio,1/ratio);
                if(Math.Abs(multiple-Math.Round(multiple))<1e-8 || step<=nominal*(1+r.Stretch)+Eps)
                    return step*ratio;
                return r.Pitch;
            }

            internal double First(BorderCourse r,int index,double left,double pitch)
            {
                bool stagger=r.Layout=="工字铺" && (r.Count==1 || index%2==1);
                double phase=origin+((r.Start=="半砖")^stagger ? pitch/2 : 0);
                return phase+Math.Ceiling((left-phase-Eps)/pitch)*pitch;
            }
        }

        // Parameter limits of a single rail in common station coordinates. A sharp
        // bend extends one rail and shortens the other; their ends need not match.
        private struct Interval
        {
            internal double Start,End;
            internal double Parameter(double station) => Math.Max(0,Math.Min(1,(station-Start)/(End-Start)));
        }

        private sealed class Segment
        {
            internal readonly int Index;
            internal readonly double Origin,Length;
            internal readonly Interval[] Rails;
            internal double Left(int j) => Math.Max(Rails[j].Start,Rails[j+1].Start);
            internal double Right(int j) => Math.Min(Rails[j].End,Rails[j+1].End);

            internal Segment(Polyline path,List<Polyline> rails,int index,int reference,bool maxArc,double origin)
            {
                Index=index;
                Origin=origin;
                Rails=new Interval[rails.Count];
                var start=path.GetPointAtParameter(index);
                if(Math.Abs(path.GetBulgeAt(index))<1e-10)
                {
                    var axis=path.GetFirstDerivative(index+.5).GetNormal();
                    Length=path.GetPointAtParameter(index+1).DistanceTo(start);
                    for(int i=0;i<rails.Count;i++)
                        Rails[i]=new Interval{
                            Start=origin+(rails[i].GetPointAtParameter(index)-start).DotProduct(axis),
                            End=origin+(rails[i].GetPointAtParameter(index+1)-start).DotProduct(axis)};
                }
                else
                {
                    using(var arc=path.GetArcSegmentAt(index))
                    {
                        var center=arc.Center;
                        var ray=start-center;
                        double ra=rails[reference].GetPointAtParameter(index).DistanceTo(center);
                        double rb=rails[reference+1].GetPointAtParameter(index).DistanceTo(center);
                        double radius=maxArc ? Math.Max(ra,rb) : (ra+rb)/2;
                        double sweep=4*Math.Atan(path.GetBulgeAt(index));
                        Length=radius*Math.Abs(sweep);
                        for(int i=0;i<rails.Count;i++)
                        {
                            var other=rails[i].GetPointAtParameter(index)-center;
                            double angle=Math.Atan2(ray.CrossProduct(other).Z,ray.DotProduct(other));
                            double from=origin+Math.Sign(sweep)*angle*radius;
                            Rails[i]=new Interval{Start=from,End=from+radius*Math.Abs(4*Math.Atan(rails[i].GetBulgeAt(index)))};
                        }
                    }
                }
                if(!(Length>Eps) || Rails.Any(r=>r.End-r.Start<=Eps))
                    throw new InvalidOperationException("波打线路径含过短或反向的偏移段，请调整拐角或减小总宽。");
            }
        }

        internal static void Divide(Polyline path,List<Polyline> rails,List<BorderCourse> courses,BorderDesign design,
            List<Tuple<Point3d,Point3d>> cuts)
        {
            int n=path.NumberOfVertices-(path.Closed ? 0 : 1);
            int reference=Reference(courses,design.Position);
            var bend=new bool[n];
            for(int i=path.Closed?0:1;i<n;i++)
            {
                var before=path.GetFirstDerivative((i+n-1)%n+.9999999).GetNormal();
                var after=path.GetFirstDerivative(i+.0000001).GetNormal();
                bend[i]=before.DotProduct(after)<.999999;
            }
            int firstBend=Array.IndexOf(bend,true);
            bool ring=path.Closed && firstBend<0;
            // Don't break a smooth run at the arbitrary first vertex of a closed polyline.
            int first=path.Closed && !ring ? firstBend : 0;
            var segments=new Segment[n];
            double station=0,anchor=0;
            double distance=Math.Max(0,Math.Min(path.Length,design.Anchor));
            double param=path.GetParameterAtDistance(distance);
            int anchorSegment=Math.Min(n-1,(int)param);
            for(int i=0;i<n;i++)
            {
                int index=(i+first)%n;
                var segment=segments[i]=new Segment(path,rails,index,reference,design.MaxArc,station);
                if(index==anchorSegment) anchor=station+(param-index)*segment.Length;
                station+=segment.Length;
            }
            void Cut(Point3d p,Point3d q)
            {
                if(cuts.Count>=50000) throw new InvalidOperationException("分割过密，请增大间距。");
                if(p.DistanceTo(q)>Eps) cuts.Add(Tuple.Create(p,q));
            }
            void Across(Segment seg,int j,double s)
            {
                Cut(rails[j].GetPointAtParameter(seg.Index+seg.Rails[j].Parameter(s)),
                    rails[j+1].GetPointAtParameter(seg.Index+seg.Rails[j+1].Parameter(s)));
            }
            for(int j=0;j<courses.Count;j++)
            {
                var a=rails[j];var b=rails[j+1];
                if(!path.Closed && design.EndCuts){Cut(a.StartPoint,b.StartPoint);Cut(a.EndPoint,b.EndPoint);}
                for(int i=0;i<n;i++)
                {
                    var outgoing=segments[i];
                    if(!bend[outgoing.Index]) continue;
                    var incoming=segments[(i+n-1)%n];
                    string corner=courses[j].Corner;
                    // End a square return at the inner vertex and project it to the
                    // other rail. If the leg has no common span, use one miter instead.
                    if(corner=="切角" || incoming.Right(j)<=incoming.Left(j)+Eps ||
                        outgoing.Right(j)<=outgoing.Left(j)+Eps)
                    {
                        Cut(a.GetPointAtParameter(outgoing.Index),b.GetPointAtParameter(outgoing.Index));
                        continue;
                    }
                    if(corner!="转角") Across(incoming,j,incoming.Right(j));
                    if(corner!="压边") Across(outgoing,j,outgoing.Left(j));
                }
            }

            for(int start=0;start<n;)
            {
                int end=start+1;
                while(end<n && !bend[segments[end].Index]) end++;
                var head=segments[start];var tail=segments[end-1];
                double left=head.Left(reference),right=tail.Right(reference);
                if(right-left>Eps)
                {
                    var grid=new Grid(courses,reference,left,right,design.Alignment,anchor,ring);
                    for(int j=0;j<courses.Count;j++)
                    {
                        var row=courses[j];
                        double lo=head.Left(j),hi=tail.Right(j);
                        if(hi-lo<=Eps) continue;
                        double pitch=grid.Spacing(row);
                        double firstCut=grid.First(row,j,lo,pitch);
                        double count=Math.Ceiling((hi-firstCut)/pitch);
                        if(count>50001) throw new InvalidOperationException("分割过密，请增大间距。");
                        // Suppress a sliver at a return without shifting the next common joint.
                        double margin=Math.Min(row.Width,pitch)*.25;
                        int part=start;
                        for(int k=0;k<count;k++)
                        {
                            double s=firstCut+k*pitch;
                            if(s>=hi-Eps) break;
                            if(!ring && s<=lo+Eps) continue;
                            if((bend[head.Index] && s-lo<margin) || (bend[segments[end%n].Index] && hi-s<margin)) continue;
                            while(part+1<end && s>=segments[part+1].Origin) part++;
                            Across(segments[part],j,s);
                        }
                    }
                }
                start=end;
            }
        }
    }
}
