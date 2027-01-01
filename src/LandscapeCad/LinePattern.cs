using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;

namespace CadPlugins.LandscapeCad
{
    // Standard drawings contain repeated references of one cell. Read the
    // definition in its original proportions, not a stretched sample insert.
    internal sealed class LinePattern
    {
        internal string Name;
        internal double Aspect;
        internal int Samples;
        internal bool IsRing;
        internal Point2d[][] Strokes;
        private static readonly Dictionary<string,(DateTime Modified,LinePattern Pattern)> Cache =
            new Dictionary<string,(DateTime,LinePattern)>(StringComparer.OrdinalIgnoreCase);
        private static readonly string[] StandardOrder =
            "45度线 保温层 保温板1 保温板2 双层砌块 围墙 围墙1 围墙2 圆环 填挖边坡 夹层保温1 夹层保温2 夹层空心 岩棉板 挡土墙 波浪线 空心砌块 素土夯实 聚苯板 自然土壤 花纹1 防水层1 防水层2 防水材料1 防水材料2 饰面砖".Split(' ');

        internal static LinePattern[] Library(Action<string> report)
        {
            string dir=Path.Combine(Path.GetDirectoryName(typeof(LinePattern).Assembly.Location),"Data","Dwg","LinePattern","Standard");
            var result=new List<LinePattern>();
            foreach(var file in Directory.Exists(dir)?Directory.GetFiles(dir,"*.dwg"):Array.Empty<string>())
            {
                try
                {
                    var stamp=File.GetLastWriteTimeUtc(file);
                    if(!Cache.TryGetValue(file,out var entry) || entry.Modified!=stamp)
                        Cache[file]=entry=(stamp,Read(file));
                    result.Add(entry.Pattern);
                }
                catch(Exception ex) { report("跳过 "+Path.GetFileName(file)+"，"+ex.Message); }
            }
            if(result.Count==0) return BuiltIns();
            return result.OrderBy(p=>{
                int i=Array.IndexOf(StandardOrder,p.Name);
                return i<0 ? int.MaxValue : i;
            }).ThenBy(p=>p.Name).ToArray();
        }

        // Public builds do not redistribute third-party drawing libraries.
        internal static LinePattern[] BuiltIns()
        {
            Point2d[] Sample(Func<double,Point2d> point) =>
                Enumerable.Range(0,65).Select(i=>point(i*Math.PI/32)).ToArray();
            return new[]{
                new LinePattern{Name="45度线",Aspect=.4,Samples=20,
                    Strokes=new[]{new[]{new Point2d(0,0),new Point2d(2.5,1)}}},
                new LinePattern{Name="圆环",Aspect=1,Samples=7,IsRing=true,
                    Strokes=new[]{Sample(a=>new Point2d(.5+.5*Math.Cos(a),.5+.5*Math.Sin(a)))}},
                new LinePattern{Name="波浪线",Aspect=2,Samples=6,
                    Strokes=new[]{Sample(a=>new Point2d(a/(2*Math.PI),.5+.5*Math.Sin(a)))}},
                new LinePattern{Name="折线",Aspect=1,Samples=10,
                    Strokes=new[]{new[]{new Point2d(0,0),new Point2d(.5,1),new Point2d(1,0)}}}
            };
        }

        private static LinePattern Read(string file)
        {
            using(var db=new Database(false,true))
            {
                db.ReadDwgFile(file,FileOpenMode.OpenForReadAndAllShare,true,"");
                using(var tx=db.TransactionManager.StartOpenCloseTransaction())
                {
                    var model=Drawing.Model(db,tx);
                    var inserts=model.Cast<ObjectId>().Where(id=>id.ObjectClass.DxfName=="INSERT")
                        .Select(id=>(BlockReference)tx.GetObject(id,OpenMode.ForRead)).ToArray();
                    var cell=inserts.Length==0 ? model :
                        (BlockTableRecord)tx.GetObject(inserts[0].BlockTableRecord,OpenMode.ForRead);
                    var bounds=new Extents3d();
                    var lines=new List<Point3d[]>();
                    double diameter=0;
                    foreach(ObjectId id in cell)
                    {
                        var e=(Entity)tx.GetObject(id,OpenMode.ForRead);
                        if(!e.Visible) continue;
                        // Defpoints define the empty parts of spaced symbols.
                        if(e is DBPoint point){bounds.AddPoint(point.Position);continue;}
                        if(e is Solid solid)
                        {
                            lines.Add(new[]{0,1,3,2,0}.Select(i=>solid.GetPointAt((short)i)).ToArray());
                        }
                        else if(e is Polyline pl)
                        {
                            var pts=new List<Point3d>{pl.StartPoint};
                            int n=pl.NumberOfVertices-(pl.Closed?0:1);
                            for(int i=0;i<n;i++)
                            {
                                int steps=Math.Max(1,(int)Math.Ceiling(Math.Abs(Math.Atan(pl.GetBulgeAt(i)))*192/Math.PI));
                                for(int k=1;k<=steps;k++) pts.Add(pl.GetPointAtParameter(i+k/(double)steps));
                            }
                            lines.Add(pts.ToArray());
                        }
                        else if(e is Curve curve)
                        {
                            if(curve is Circle circle) diameter=2*circle.Radius;
                            int steps=curve is Line ? 1 : curve is Arc arc ?
                                Math.Max(2,(int)Math.Ceiling(arc.TotalAngle*48/Math.PI)) : 96;
                            lines.Add(Enumerable.Range(0,steps+1).Select(k=>curve.GetPointAtParameter(
                                curve.StartParam+(curve.EndParam-curve.StartParam)*k/steps)).ToArray());
                        }
                        else continue;
                        bounds.AddExtents(e.GeometricExtents);
                    }
                    if(lines.Count==0) throw new InvalidOperationException("没有图案线条。");
                    var min=bounds.MinPoint;
                    var size=bounds.MaxPoint-min;
                    if(size.X<1e-8 || size.Y<1e-8) throw new InvalidOperationException("图案单元尺寸无效。");
                    return new LinePattern {
                        Name=Path.GetFileNameWithoutExtension(file),Aspect=size.X/size.Y,
                        IsRing=lines.Count==1 && Math.Abs(size.X-diameter)<1e-6 && Math.Abs(size.Y-diameter)<1e-6,
                        Samples=inserts.Length==0 ? 5 : inserts.Length,
                        Strokes=lines.Select(line=>line.Select(p=>new Point2d(
                            (p.X-min.X)/size.X,(p.Y-min.Y)/size.Y)).ToArray()).ToArray()
                    };
                }
            }
        }

        // An isolated circle stays round. Share a single center at each corner
        // and distribute the residual distance between centers on each leg.
        internal IEnumerable<Point3d> RingCenters(Polyline path,double width,int baseline,int limit=60000)
        {
            if(!(width>1e-8) || double.IsInfinity(width)) throw new InvalidOperationException("请输入有效宽度。");
            double shift=baseline==0 ? 0 : baseline==1 ? -width/2 : width/2;
            using(var mid=PavingLoft.Offset(path,shift))
            {
                int n=mid.NumberOfVertices-(mid.Closed?0:1);
                for(int i=0;i<n;i++)
                {
                    double length=mid.GetDistanceAtParameter(i+1)-mid.GetDistanceAtParameter(i);
                    double start=!mid.Closed && i==0 ? width/2 : 0;
                    double end=!mid.Closed && i==n-1 ? width/2 : 0;
                    double span=length-start-end;
                    if(span<width-1e-7 && n==1 && !mid.Closed)
                    {
                        if(span < -1e-7) throw new InvalidOperationException("路径短于圆环直径，请减小宽度。");
                        yield return mid.GetPointAtParameter(.5);
                        yield break;
                    }
                    double angle=Math.Abs(4*Math.Atan(mid.GetBulgeAt(i)));
                    double step=width;
                    if(angle>1e-8)
                    {
                        double radius=length/angle;
                        if(width>2*radius) throw new InvalidOperationException("圆弧半径过小，请减小宽度。");
                        step=2*radius*Math.Asin(width/(2*radius));
                    }
                    double intervals=Math.Floor(span/step+1e-8);
                    if(intervals<1) throw new InvalidOperationException("转角间距过小，请减小圆环宽度。");
                    double count=intervals+(!mid.Closed && i==n-1 ? 1 : 0);
                    if(count>limit) throw new InvalidOperationException("圆环过密，请增大宽度或缩短路径。");
                    limit-=(int)count;
                    for(int k=0;k<count;k++)
                        yield return mid.GetPointAtParameter(i+(start+span*k/intervals)/length);
                }
            }
        }

        // The two rails share a vertex at each change of direction. Split strokes
        // there and follow arcs instead of connecting them by long chords.
        internal IEnumerable<Point3d[]> Along(Polyline path,double width,int baseline,int limit=60000)
        {
            if(!(width>1e-8) || double.IsInfinity(width)) throw new InvalidOperationException("请输入有效宽度。");
            if(IsRing)
            {
                foreach(var center in RingCenters(path,width,baseline,limit))
                    yield return Strokes[0].Select(p=>center+new Vector3d((p.X-.5)*width,(p.Y-.5)*width,0)).ToArray();
                yield break;
            }
            double offset=baseline==0 ? width/2 : baseline==1 ? 0 : width;
            using(var top=PavingLoft.Offset(path,offset))
            using(var bottom=PavingLoft.Offset(path,offset-width))
            {
                int n=path.NumberOfVertices-(path.Closed?0:1);
                var stations=new double[n+1];
                var turns=new double[n];
                var tangents=new Vector3d[n];
                var taper=new double[n];
                for(int i=0;i<n;i++)
                {
                    double length=(top.GetDistanceAtParameter(i+1)-top.GetDistanceAtParameter(i)+
                                   bottom.GetDistanceAtParameter(i+1)-bottom.GetDistanceAtParameter(i))/2;
                    if(!(length>1e-8)) throw new InvalidOperationException("路径存在零长段。");
                    stations[i+1]=stations[i]+length;
                    turns[i]=4*Math.Max(Math.Abs(Math.Atan(top.GetBulgeAt(i))),Math.Abs(Math.Atan(bottom.GetBulgeAt(i))));
                }
                // Confine oblique cross-sections to a short distance at the
                // miter instead of shearing the whole length of a straight run.
                var startSkew=new double[n];
                var endSkew=new double[n];
                for(int i=0;i<n;i++)
                {
                    if(turns[i]>1e-9) continue;
                    var axis=path.GetFirstDerivative(i+.5).GetNormal();
                    tangents[i]=axis;
                    startSkew[i]=(top.GetPointAtParameter(i)-bottom.GetPointAtParameter(i)).DotProduct(axis);
                    endSkew[i]=(top.GetPointAtParameter(i+1)-bottom.GetPointAtParameter(i+1)).DotProduct(axis);
                    double lean=Math.Max(Math.Abs(startSkew[i]),Math.Abs(endSkew[i]));
                    if(lean>1e-7) taper[i]=Math.Min((stations[i+1]-stations[i])/2,Math.Max(width,lean));
                }
                double count=Math.Max(1,Math.Round(stations[n]/(width*Aspect),MidpointRounding.AwayFromZero));
                if(count*Strokes.Length>limit) throw new InvalidOperationException("图案过密，请增大宽度或缩短路径。");
                double pitch=stations[n]/count;
                int vertices=0;
                for(int tile=0;tile<count;tile++)
                foreach(var stroke in Strokes)
                {
                    var points=new List<Point3d>();
                    void Add(int index,double distance,double t)
                    {
                        double f=(distance-stations[index])/(stations[index+1]-stations[index]);
                        double u=index+Math.Max(0,Math.Min(1,f));
                        var a=bottom.GetPointAtParameter(u);
                        var p=a+(top.GetPointAtParameter(u)-a)*t;
                        if(taper[index]>0)
                        {
                            double s=startSkew[index], e=endSkew[index];
                            double local=s*Math.Max(0,1-(distance-stations[index])/taper[index])
                                + e*Math.Max(0,1-(stations[index+1]-distance)/taper[index]);
                            p+=tangents[index]*((local-(s+(e-s)*f))*(t-.5));
                        }
                        if(points.Count>0 && points[points.Count-1].DistanceTo(p)<1e-8) return;
                        if(++vertices>1500000) throw new InvalidOperationException("线图案过于密集，请增大宽度。");
                        points.Add(p);
                    }
                    for(int j=1;j<stroke.Length;j++)
                    {
                        var a=stroke[j-1]; var b=stroke[j];
                        double x=(tile+a.X)*pitch,end=(tile+b.X)*pitch,dx=end-x;
                        int segment=Array.BinarySearch(stations,x);
                        if(segment<0) segment=~segment-1;
                        else if(dx<0) segment--;
                        segment=Math.Max(0,Math.Min(n-1,segment));
                        Add(segment,x,a.Y);
                        if(Math.Abs(dx)<1e-9){Add(segment,end,b.Y);continue;}
                        double from=x;
                        for(int i=segment;i>=0 && i<n;i+=Math.Sign(dx))
                        {
                            double to=dx>0 ? Math.Min(end,stations[i+1]) : Math.Max(end,stations[i]);
                            double fraction=Math.Abs(to-from)/(stations[i+1]-stations[i]);
                            int steps=Math.Max(1,(int)Math.Ceiling(turns[i]*fraction*60/Math.PI));
                            if(taper[i]>0 && (Math.Min(from,to)<stations[i]+taper[i] ||
                                Math.Max(from,to)>stations[i+1]-taper[i]))
                                steps=Math.Max(steps,Math.Min(48,(int)Math.Ceiling(Math.Abs(to-from)*8/width)));
                            for(int k=1;k<=steps;k++)
                            {
                                double s=from+(to-from)*k/steps;
                                Add(i,s,a.Y+(b.Y-a.Y)*((s-x)/dx));
                            }
                            if(Math.Abs(end-to)<1e-9) break;
                            from=to;
                        }
                    }
                    if(points.Count>1) yield return points.ToArray();
                }
            }
        }
    }
}
