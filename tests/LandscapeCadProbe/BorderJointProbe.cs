using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using CadPlugins.LandscapeCad;
using Joint=System.Tuple<Autodesk.AutoCAD.Geometry.Point3d,Autodesk.AutoCAD.Geometry.Point3d>;

namespace CadPlugins.LandscapeCadProbe
{
    internal static class BorderJointProbe
    {
        private static void Check(bool ok,string message)
        {
            if(!ok) throw new InvalidOperationException("Border alignment: "+message);
        }

        private static List<Joint> Layout(Polyline path,BorderDesign d)
        {
            var courses=d.Rows.SelectMany(r=>Enumerable.Repeat(r,r.Count)).ToList();
            var cuts=new List<Joint>();
            var rails=new List<Polyline>();
            int sign=path.Closed && PavingLoft.CounterClockwise(path) ? -1 : 1;
            double offset=d.Position==0 ? d.Total/2 : d.Position==1 ? 0 : d.Total;
            try
            {
                rails.Add(PavingLoft.Offset(path,sign*offset));
                foreach(var r in courses)
                {
                    offset-=r.Width;
                    rails.Add(PavingLoft.Offset(path,sign*offset));
                }
                BorderJoints.Divide(path,rails,courses,d,cuts);
                Check(cuts.All(c=>c.Item1.DistanceTo(c.Item2)>1e-6),"zero length joint");
                return cuts;
            }
            finally {foreach(var p in rails)p.Dispose();}
        }

        private static void Chains(IEnumerable<Joint> sample,string message)
        {
            var cuts=sample.ToList();
            Check(cuts.Count>=9 && cuts.Count%3==0,message+" joint count "+cuts.Count);
            foreach(var c in cuts)
            {
                Vector3d unit=(c.Item2-c.Item1).GetNormal();
                var collinear=cuts.Where(other=>
                    (other.Item1-c.Item1).CrossProduct(unit).Length<1e-5 &&
                    (other.Item2-c.Item1).CrossProduct(unit).Length<1e-5 &&
                    other.Item1.DistanceTo(c.Item1)<1000).OrderBy(other=>(other.Item1-c.Item1).DotProduct(unit)).ToArray();
                Check(collinear.Length==3 && collinear[0].Item2.DistanceTo(collinear[1].Item1)<1e-5 &&
                    collinear[1].Item2.DistanceTo(collinear[2].Item1)<1e-5,message+" broken chain at "+c.Item1);
            }
        }

        internal static void Test()
        {
            var d=BorderDesign.Default(1);
            d.EndCuts=false;
            d.Rows=new List<BorderCourse>{new BorderCourse {Count=3,Width=180,Pitch=400}};
            using(var path=new Polyline())
            {
                path.AddVertexAt(0,new Point2d(0,0),0,0,0);
                path.AddVertexAt(1,new Point2d(5300,0),0,0,0);
                path.AddVertexAt(2,new Point2d(5300,5100),0,0,0);
                foreach(int position in new[]{0,1,2})
                {
                    d.Position=position;
                    var cuts=Layout(path,d);
                    var inner=cuts.Where(c=>c.Item1.X>100 && c.Item1.X<4400).ToList();
                    Chains(inner,"right angle position "+position);
                    double expected=position==2?360:position==1?250:205;
                    Check(Math.Abs(inner.Min(c=>c.Item1.X)-expected)<1e-5,
                        "reference course "+position+" got "+inner.Min(c=>c.Item1.X));
                    Chains(cuts.Where(c=>c.Item1.Y>800 && c.Item1.Y<4800),"outgoing leg");
                }
                path.SetPointAt(2,new Point2d(8100,3800));
                Chains(Layout(path,d).Where(c=>c.Item1.X>200 && c.Item1.X<4300),"oblique corner");
                path.SetPointAt(2,new Point2d(3000,3900));
                Chains(Layout(path,d).Where(c=>c.Item1.X>200 && c.Item1.X<3900 && Math.Abs(c.Item1.Y)<600),"acute corner");
                path.SetPointAt(1,new Point2d(800,0));
                path.SetPointAt(2,new Point2d(800,3800));
                Chains(Layout(path,d).Where(c=>c.Item1.Y>700),"short first leg");
                path.SetPointAt(1,new Point2d(3400,0));
                path.SetPointAt(2,new Point2d(6100,2700));
                path.SetBulgeAt(1,Math.Tan(Math.PI/8));
                foreach(bool max in new[]{true,false})
                {
                    d.MaxArc=max;
                    var cuts=Layout(path,d);
                    Chains(cuts,"line and arc");
                    foreach(var c in cuts.Where(c=>c.Item1.X>3400))
                        Check((c.Item1-new Point3d(3400,2700,0)).CrossProduct((c.Item2-c.Item1).GetNormal()).Length<1e-5,"radial joint");
                }
            }
            using(var path=new Polyline())
            {
                path.AddVertexAt(0,new Point2d(0,0),0,0,0);
                path.AddVertexAt(1,new Point2d(3170,0),0,0,0);
                d=BorderDesign.Default(1); d.EndCuts=false;
                foreach(int pos in new[]{1,2,0})
                {
                    d.Position=pos;
                    var cuts=Layout(path,d);
                    var major=cuts.Where(c=>c.Item1.DistanceTo(c.Item2)>150).GroupBy(c=>Math.Round(c.Item1.X,5));
                    Check(major.Count()>=6 && major.All(group=>group.Count()==2 && cuts.Count(c=>Math.Abs(c.Item1.X-group.Key)<1e-5)==3),
                        "mixed pitch 400/100/400");
                }
                d.Alignment=2;d.Anchor=137;
                Check(Layout(path,d).Count(c=>Math.Abs(c.Item1.X-137)<1e-5)==3,"specified alignment");
                d.Rows[0].Layout="工字铺";
                Check(Layout(path,d).Count(c=>Math.Abs(c.Item1.X-337)<1e-5)==2,"stagger");
                d=BorderDesign.Default(1); d.Position=0;
                path.SetBulgeAt(0,1);path.SetBulgeAt(1,1);path.Closed=true;
                var ring=Layout(path,d);
                var wide=ring.Where(c=>c.Item1.DistanceTo(c.Item2)>150).ToList();
                Check(wide.Count*3==ring.Count && wide.All(c=>ring.Count(other=>
                    (other.Item1-c.Item1).CrossProduct((c.Item2-c.Item1).GetNormal()).Length<1e-5 &&
                    other.Item1.DistanceTo(c.Item1)<1000)==3),"circle with narrow reference");
            }
        }
    }
}
