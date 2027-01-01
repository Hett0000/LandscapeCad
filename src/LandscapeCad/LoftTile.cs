using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;

namespace CadPlugins.LandscapeCad
{
    // The standard segment is a snapshot of visible strokes in the source rectangle.
    // Keep it independent of the original entity, PAT installation and drawing coordinates.
    public sealed class LoftTile
    {
        private const int Limit=75000;
        public double Length { get; set; }
        public double Width { get; set; }
        public string Strokes { get; set; }

        internal static PavingSample Capture(Entity source,Transaction tx)
        {
            var h=source as Hatch;
            var block=source as BlockReference;
            var module=block==null ? null : Drawing.PavingRecord(block,tx);
            if(h!=null && (!h.IsHatch || !h.Normal.IsParallelTo(Vector3d.ZAxis)))
                throw new InvalidOperationException("请选择水平面上的图案填充或实心填充，渐变色无法作为放样标准段。");
            var bounds=source.GeometricExtents;
            var min=bounds.MinPoint;
            var size=bounds.MaxPoint-min;
            if(!(size.X>1e-8 && size.Y>1e-8) || size.Z>1e-6)
                throw new InvalidOperationException("请选择有长度和宽度的水平填充标准段。");
            var sample=new PavingSample {
                Name=module?.Name ?? h?.PatternName ?? "图面标准段",Length=size.X,Width=size.Y,
                StandardSegment=true,Solid=h?.IsSolidFill==true || (module?.Pattern=="SOLID" && module.PavingLines==null && module.LoftTile==null)
            };
            if(sample.Solid) return sample;

            void Add(Point3d a,Point3d b)
            {
                // Exploded custom PATs can leave sub-pixel fragments at a clipping corner.
                if(a.DistanceTo(b)<Math.Max(1e-9,Math.Max(size.X,size.Y)*1e-9)) return;
                if(sample.Segments.Count>=Limit) throw new InvalidOperationException("图面标准段超过 75000 条线，请选取较小的重复单元。");
                sample.Segments.Add(new[]{(a.X-min.X)/size.X,(a.Y-min.Y)/size.Y,(b.X-min.X)/size.X,(b.Y-min.Y)/size.Y});
            }
            void Read(Entity entity,int depth)
            {
                if(!entity.Visible || depth>8) return;
                if(depth>0 && !entity.LayerId.IsNull)
                {
                    var layer=(LayerTableRecord)tx.GetObject(entity.LayerId,OpenMode.ForRead);
                    if(!layer.IsPlottable || layer.IsFrozen || layer.IsOff) return;
                }
                if(entity is Line line) { Add(line.StartPoint,line.EndPoint); return; }
                if(entity is Hatch fill && (fill.IsSolidFill || !fill.IsHatch)) return;
                if(entity is BlockReference || entity is Hatch || entity is Polyline)
                {
                    using(var parts=new DBObjectCollection())
                    {
                        try
                        {
                            entity.Explode(parts);
                            foreach(Entity part in parts.OfType<Entity>()) Read(part,depth+1);
                        }
                        finally { foreach(DBObject part in parts) part.Dispose(); }
                    }
                }
                else if(entity is Arc || entity is Circle || entity is Ellipse || entity is Spline)
                {
                    var curve=(Curve)entity;
                    int steps=entity is Arc arc ? Math.Max(2,(int)Math.Ceiling(arc.TotalAngle*24/Math.PI)) : 64;
                    var a=curve.StartPoint;
                    for(int i=1;i<=steps;i++)
                    {
                        var b=curve.GetPointAtParameter(curve.StartParam+(curve.EndParam-curve.StartParam)*i/steps);
                        Add(a,b);
                        a=b;
                    }
                }
            }
            Read(source,0);
            // CAD omits strokes coincident with the hatch boundary. Where rectangular
            // samples meet, recover only the PAT dashes on the entering edge, once.
            if(h!=null && h.NumberOfPatternDefinitions>0 && h.Normal.Z>0)
            {
                try
                {
                    if(Rectangular(h,min,size))
                        RestoreSeams(sample,PavingSample.FromFill(h,true),h.Origin.X-min.X,h.Origin.Y-min.Y);
                }
                catch(Autodesk.AutoCAD.Runtime.Exception) { /* Some legacy fills expose only the drawn strokes. */ }
            }
            else if(module?.PavingLines!=null && module.LoftWidth==0 && module.TrimRegions==null &&
                    module.PavingLoops?.Length==1 && block.ScaleFactors.X>0 &&
                    Math.Abs(block.ScaleFactors.X-block.ScaleFactors.Y)<1e-8)
            {
                using(var loop=PavingGeometry.Outline(module.PavingLoops[0]))
                if(Math.Abs(loop.Area*block.ScaleFactors.X*block.ScaleFactors.Y-size.X*size.Y)<size.X*size.Y*1e-7)
                {
                    var origin=new Point3d(module.OriginX??0,module.OriginY??0,0).TransformBy(block.BlockTransform);
                    RestoreSeams(sample,PavingSample.FromModule(block,module),origin.X-min.X,origin.Y-min.Y);
                }
            }
            if(sample.Segments.Count==0)
                throw new InvalidOperationException("标准段中没有可绘制的图案线，请检查填充比例、图层或所选图块。");
            return sample;
        }

        // Hatch.Area may be unavailable until CAD has completed a regeneration.
        private static bool Rectangular(Hatch hatch,Point3d min,Vector3d size)
        {
            if(hatch.NumberOfLoops!=1) return false;
            var loop=hatch.GetLoopAt(0);
            var corners=new HashSet<int>();
            bool Corner(Point2d p)
            {
                double x=(p.X-min.X)/size.X,y=(p.Y-min.Y)/size.Y;
                if(Math.Min(Math.Abs(x),Math.Abs(x-1))>1e-7 || Math.Min(Math.Abs(y),Math.Abs(y-1))>1e-7) return false;
                corners.Add((x>.5 ? 1 : 0)+(y>.5 ? 2 : 0));
                return true;
            }
            if(loop.IsPolyline)
            {
                var vertices=loop.Polyline;
                for(int i=0;i<vertices.Count;i++)
                    if(vertices[i].Bulge!=0 || !Corner(vertices[i].Vertex)) return false;
            }
            else foreach(Curve2d edge in loop.Curves)
                if(!(edge is LineSegment2d line) || !Corner(line.StartPoint)) return false;
            return corners.Count==4;
        }

        private static void RestoreSeams(PavingSample sample,PavingSample pattern,double ox,double oy)
        {
            for(int axis=0;axis<2;axis++)
            {
                if(sample.Segments.Any(s=>Math.Abs(s[1-axis]-s[3-axis])>1e-8 && Math.Abs(s[axis]-s[axis+2])<1e-8 &&
                    (Math.Abs(s[axis])<1e-8 || Math.Abs(s[axis]-1)<1e-8))) continue;
                bool vertical=axis==0;
                var rows=new List<double[]>();
                foreach(var row in pattern.Families)
                {
                    double angle=row[0]*Math.PI/180,c=Math.Cos(angle),s=Math.Sin(angle);
                    if(Math.Abs(vertical ? c : s)>1e-9 || Math.Abs(row[4])<1e-10) continue;
                    double n=((ox+row[1])*s-(oy+row[2])*c)/row[4];
                    if(Math.Abs(n-Math.Round(n))>1e-7) continue;
                    var edge=(double[])row.Clone();
                    // Translate the dash origin along this line before discarding other copies.
                    double shift=(ox+row[1])*c+(oy+row[2])*s+Math.Round(n)*row[3];
                    edge[1]=shift*c; edge[2]=shift*s;
                    edge[3]=0; edge[4]=Math.Max(1,Math.Max(sample.Length,sample.Width))*4;
                    rows.Add(edge);
                }
                if(rows.Count==0) continue;
                double x=vertical ? 1 : sample.Length,y=vertical ? sample.Width : 1;
                double left=vertical ? -1 : 0,bottom=vertical ? 0 : -1;
                var strip=new DrawingItem{PatternScale=1,PavingLines=rows.ToArray(),
                    PavingLoops=new[]{new[]{left,bottom,0,x,bottom,0,x,y,0,left,y,0}}};
                foreach(var stroke in PavingGeometry.Artwork(strip))
                using(stroke)
                {
                    var line=(Line)stroke;
                    if(sample.Segments.Count>=Limit) throw PavingGeometry.Dense();
                    sample.Segments.Add(vertical ? new[]{0d,line.StartPoint.Y/sample.Width,0,line.EndPoint.Y/sample.Width}
                        : new[]{line.StartPoint.X/sample.Length,0,line.EndPoint.X/sample.Length,0});
                }
            }
        }

        internal static LoftTile Pack(PavingSample sample,double length,double width)
        {
            using(var data=new MemoryStream())
            {
                using(var writer=new BinaryWriter(new DeflateStream(data,CompressionLevel.Fastest,true)))
                {
                    writer.Write(sample.Segments.Count);
                    foreach(var s in sample.Segments)
                        for(int j=0;j<4;j++) writer.Write((float)s[j]);
                }
                return new LoftTile { Length=length,Width=width,Strokes=Convert.ToBase64String(data.ToArray()) };
            }
        }

        private double[][] Unpack()
        {
            using(var data=new MemoryStream(Convert.FromBase64String(Strokes)))
            using(var reader=new BinaryReader(new DeflateStream(data,CompressionMode.Decompress)))
            {
                int count=reader.ReadInt32();
                if(count<1 || count>Limit) throw new InvalidDataException("放样标准段数据无效。");
                var strokes=new double[count][];
                for(int i=0;i<count;i++)
                {
                    var s=strokes[i]=new double[4];
                    for(int j=0;j<4;j++) s[j]=reader.ReadSingle();
                }
                return strokes;
            }
        }

        internal double Pitch(double width,double scale) => width*scale*Length/Width;

        // Walk only tile rows and columns that intersect the unrolled strip, even at an angle.
        internal IEnumerable<Entity> Repeat(double length,double width,double ox,double oy,double scale,double angle,bool closed=false)
        {
            var strokes=Unpack();
            double dx=Pitch(width,scale),dy=width*scale;
            double c=Math.Cos(angle),s=Math.Sin(angle);
            if(!(dx>1e-9 && dy>1e-9)) throw PavingGeometry.Dense();
            var corners=new[]{new Point2d(0,0),new Point2d(length,0),new Point2d(length,width),new Point2d(0,width)}
                .Select(p=>new Vector2d(p.X-ox,p.Y-oy).RotateBy(-angle)).ToArray();
            double lower=Math.Floor(corners.Min(p=>p.Y)/dy),upper=Math.Ceiling(corners.Max(p=>p.Y)/dy);
            if(upper-lower>150000 || Math.Abs(lower)>1e13) throw PavingGeometry.Dense();
            double work=0;
            for(double row=lower;row<upper;row++)
            {
                double y=row*dy,lo=double.PositiveInfinity,hi=double.NegativeInfinity;
                for(int k=0;k<4;k++)
                {
                    var a=corners[k]; var b=corners[(k+1)%4];
                    double from=0,to=1;
                    if(!Slab(a.Y-y,b.Y-a.Y,dy,ref from,ref to)) continue;
                    double u=a.X+(b.X-a.X)*from,v=a.X+(b.X-a.X)*to;
                    lo=Math.Min(lo,Math.Min(u,v)); hi=Math.Max(hi,Math.Max(u,v));
                }
                if(hi<=lo) continue;
                double start=Math.Floor(lo/dx),end=Math.Ceiling(hi/dx);
                if(Math.Abs(start)>1e13 || (work+=(end-start)*strokes.Length)>4000000) throw PavingGeometry.Dense();
                for(double col=start;col<end;col++)
                {
                    double x=col*dx;
                    foreach(var stroke in strokes)
                    {
                        double u=x+stroke[0]*dx,v=y+stroke[1]*dy;
                        double ax=ox+c*u-s*v,ay=oy+s*u+c*v;
                        double du=(stroke[2]-stroke[0])*dx,dv=(stroke[3]-stroke[1])*dy;
                        double vx=c*du-s*dv,vy=s*du+c*dv;
                        double from=0,to=1;
                        if(!Slab(ax,vx,length,ref from,ref to) || !Slab(ay,vy,width,ref from,ref to) || to<=from) continue;
                        var a=new Point3d(ax+from*vx,ay+from*vy,0);
                        var b=new Point3d(ax+to*vx,ay+to*vy,0);
                        // Only internal seams are printable. The module supplies its own control boundary.
                        if(Math.Abs(vy)<1e-9 && (Math.Abs(ay)<1e-9 || Math.Abs(ay-width)<1e-9)) continue;
                        if(Math.Abs(vx)<1e-9 && ((!closed && Math.Abs(ax)<1e-9) || Math.Abs(ax-length)<1e-9)) continue;
                        if(a.DistanceTo(b)>1e-8) yield return new Line(a,b);
                    }
                }
            }
        }

        private static bool Slab(double start,double delta,double extent,ref double from,ref double to)
        {
            if(Math.Abs(delta)<1e-12) return start>=-1e-9 && start<=extent+1e-9;
            double a=-start/delta,b=(extent-start)/delta;
            from=Math.Max(from,Math.Min(a,b));
            to=Math.Min(to,Math.Max(a,b));
            return from<=to;
        }
    }
}
