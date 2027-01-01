using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;

namespace CadPlugins.LandscapeCad
{
    // Store both the control path and the normalized tile on the anonymous
    // definition. Grips remain usable without the original DWG library.
    public sealed class LinePatternDesign
    {
        internal const string Role="line-pattern";
        public double[] Path { get; set; }
        public bool Closed { get; set; }
        public int Side { get; set; }
        public double Width { get; set; }
        public double Aspect { get; set; }
        public bool IsRing { get; set; }
        public double[][] Strokes { get; set; }

        internal static LinePatternDesign Capture(Polyline path,LinePattern pattern,double width,int side)
        {
            return new LinePatternDesign {
                Path=PavingGeometry.Encode(path,path.StartPoint),Closed=path.Closed,
                Width=width,Side=side,Aspect=pattern.Aspect,IsRing=pattern.IsRing,
                Strokes=pattern.Strokes.Select(line=>line.SelectMany(p=>new[]{p.X,p.Y}).ToArray()).ToArray()
            };
        }

        internal LinePattern Tile() => new LinePattern {
            Aspect=Aspect,IsRing=IsRing,
            Strokes=Strokes.Select(s=>Enumerable.Range(0,s.Length/2)
                .Select(i=>new Point2d(s[2*i],s[2*i+1])).ToArray()).ToArray()
        };

        internal Polyline Baseline(double[] data)
        {
            var path=PavingGeometry.Outline(data);
            path.Closed=Closed;
            return path;
        }

        // CAD offsets can merge collinear segments. Simplify only the drawing
        // copy, leaving every user-added grip in the stored control path.
        internal Polyline RenderPath(double[] data)
        {
            var path=Baseline(data);
            try
            {
                for(int i=path.NumberOfVertices-(Closed?1:2);i>=(Closed?0:1);i--)
                {
                    int n=path.NumberOfVertices;
                    if(n<=2) break;
                    int prev=(i+n-1)%n;
                    if(path.GetBulgeAt(prev)!=0 || path.GetBulgeAt(i)!=0) continue;
                    var a=path.GetPoint2dAt(i)-path.GetPoint2dAt(prev);
                    var b=path.GetPoint2dAt((i+1)%n)-path.GetPoint2dAt(i);
                    if(a.Length<1e-7 || b.Length<1e-7) throw new InvalidOperationException("基线相邻顶点不能重合。");
                    if(a.DotProduct(b)>0 && Math.Abs(a.X*b.Y-a.Y*b.X)<1e-10*a.Length*b.Length)
                        path.RemoveVertexAt(i);
                }
                int segments=path.NumberOfVertices-(Closed?0:1);
                for(int i=0;i<segments;i++)
                    if(path.GetPoint2dAt(i).GetDistanceTo(path.GetPoint2dAt((i+1)%path.NumberOfVertices))<1e-7)
                        throw new InvalidOperationException("基线相邻顶点不能重合。");
                if(Closed && path.NumberOfVertices==2 && Math.Abs(path.GetBulgeAt(0)+path.GetBulgeAt(1))<1e-10)
                    throw new InvalidOperationException("闭合基线不能折返重合。");
                return path;
            }
            catch {path.Dispose();throw;}
        }

        internal void Draw(Database db,Transaction tx,BlockTableRecord def)
        {
            var pattern=Tile();
            bool any=false;
            using(var path=RenderPath(Path))
            {
                if(IsRing)
                {
                    foreach(var center in pattern.RingCenters(path,Width,Side))
                    {
                        Drawing.Append(def,tx,new Circle(center,Vector3d.ZAxis,Width/2),db.LayerZero);
                        any=true;
                    }
                }
                else foreach(var stroke in pattern.Along(path,Width,Side))
                {
                    bool closed=stroke.Length>3 && stroke[0].DistanceTo(stroke.Last())<1e-8;
                    int n=stroke.Length-(closed?1:0);
                    var pl=new Polyline(n){Closed=closed};
                    for(int i=0;i<n;i++) pl.AddVertexAt(i,new Point2d(stroke[i].X,stroke[i].Y),0,0,0);
                    Drawing.Append(def,tx,pl,db.LayerZero);
                    any=true;
                }
            }
            if(!any) throw new InvalidOperationException("图案中没有可绘制的线段。");
        }

        internal int NextMode(int grip,int mode)
        {
            if(grip%2==0)
            {
                bool corner=Path.Length>6 && (Closed || (grip>0 && grip/2<Path.Length/3-1));
                return corner && mode==0 ? 4 : 0;
            }
            if(Path[grip/2*3+2]!=0) return mode==0 ? 3 : 0;
            return (mode+1)%3;
        }

        internal double[] EditGrip(int grip,int mode,Point3d start,Vector3d delta)
        {
            switch(mode)
            {
                case 1:return ChangeVertex(grip,start+delta);
                case 2:return Through(grip/2,start+delta);
                case 3:
                    var path=(double[])Path.Clone();
                    path[grip/2*3+2]=0;
                    return path;
                case 4:return ChangeVertex(grip,null);
                default:return Stretch(new[]{grip},delta);
            }
        }

        internal double[] Stretch(IEnumerable<int> indices,Vector3d delta)
        {
            var selected=indices.ToArray();
            if(selected.Length==1 && selected[0]%2==1 && Path[3*(selected[0]/2)+2]!=0)
            {
                int i=selected[0]/2;
                using(var path=Baseline(Path))
                    return Through(i,path.GetPointAtParameter(i+.5)+delta);
            }
            return PavingGrips.Stretch(new[]{Path},selected,delta)[0];
        }

        // The signed angle at the through point distinguishes major and minor arcs.
        internal double[] Through(int i,Point3d point)
        {
            int j=(i+1)%(Path.Length/3);
            var a=new Vector2d(Path[i*3]-point.X,Path[i*3+1]-point.Y);
            var b=new Vector2d(Path[j*3]-point.X,Path[j*3+1]-point.Y);
            var cross=a.X*b.Y-a.Y*b.X;
            var result=(double[])Path.Clone();
            result[i*3+2]=Math.Abs(cross)<1e-10*a.Length*b.Length || cross==0 ? 0 :
                -Math.Sign(cross)*Math.Tan((Math.PI-Math.Atan2(Math.Abs(cross),a.DotProduct(b)))/2);
            return result;
        }

        internal double[] ChangeVertex(int grip,Point3d? add)
        {
            using(var path=Baseline(Path))
            {
                int i=grip/2;
                if(add.HasValue)
                {
                    var p=add.Value;
                    path.SetBulgeAt(i,0);
                    path.AddVertexAt(i+1,new Point2d(p.X,p.Y),0,0,0);
                }
                else
                {
                    int n=path.NumberOfVertices;
                    if(n<=2) throw new InvalidOperationException("基线至少保留两个顶点。");
                    if(i>0 || Closed) path.SetBulgeAt((i+n-1)%n,0);
                    path.RemoveVertexAt(i);
                }
                return PavingGeometry.Encode(path,Point3d.Origin);
            }
        }
    }
}
