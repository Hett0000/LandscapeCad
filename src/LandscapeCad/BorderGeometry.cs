using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;

namespace CadPlugins.LandscapeCad
{
    public sealed class BorderCourse
    {
        public double Width {get;set;}=200;
        public double Pitch {get;set;}=400;
        public double Stretch {get;set;}
        public string Corner {get;set;}="整砖";
        public string Layout {get;set;}="对缝";
        public string Start {get;set;}="自动计算";
        public int Count {get;set;}=1;
        public string Pattern {get;set;}="DOTS";
        public double Scale {get;set;}=5;
        public double Angle {get;set;}
        public short Color {get;set;}=8;
        public bool Custom {get;set;}
        internal BorderCourse Copy() => (BorderCourse)MemberwiseClone();
    }

    public sealed class BorderDesign
    {
        public List<BorderCourse> Rows {get;set;}=new List<BorderCourse>();
        public double[] Path {get;set;}
        public bool Closed {get;set;}
        public bool EndCuts {get;set;}=true;
        public bool Edges {get;set;}
        public bool MaxArc {get;set;}=true;
        public string FillLayer {get;set;}=PavingForm.DefaultLayer;
        public string LineLayer {get;set;}=BorderGeometry.DefaultLine;
        public int Alignment {get;set;}
        public int Position {get;set;}=2;
        public double Anchor {get;set;}
        internal double Total => Rows.Sum(r=>r.Width*r.Count);
        internal static BorderDesign Default(double mm)
        {
            var side=new BorderCourse{Width=200/mm,Pitch=400/mm,Scale=5/mm};
            return new BorderDesign { Rows=new List<BorderCourse>{side,
                new BorderCourse {Width=100/mm, Pitch=100/mm,Corner="切角",Pattern="AR-SAND",Scale=1/mm},side.Copy()} };
        }
        internal void Validate()
        {
            bool Valid(double v) => v>1e-8 && v<=1e9;
            if(Rows.Count==0 || Rows.Any(r=>!Valid(r.Width)||!Valid(r.Pitch)||!Valid(r.Scale)||
                !(r.Stretch>=0 && r.Stretch<=1)||r.Count<1 || r.Count>100 || string.IsNullOrWhiteSpace(r.Pattern)) ||
                Rows.Sum(r=>r.Count)>100)
                throw new InvalidOperationException("宽度、间距与比例须为正数，间距加长系数为 0 至 1，总个数为 1 至 100。");
        }

        internal Polyline Baseline()
        {
            var p=PavingGeometry.Outline(Path);
            p.Closed=Closed;
            return p;
        }
    }

    internal static class BorderGeometry
    {
        internal const string DefaultLine="-0LS 铺装-分割线";
        internal static ObjectId Layer(Database db,Transaction tx,string name)
        {
            var table=(LayerTable)tx.GetObject(db.LayerTableId,OpenMode.ForRead);
            if(name==DefaultLine && LayerMapping.Get(db,tx,"铺装-分割线")!=null)
                return Drawing.Layer(db,tx,"铺装-分割线",0xFFFFFF);
            if(name==PavingForm.DefaultLayer && LayerMapping.Get(db,tx,"铺装-填充")!=null)
                return Drawing.Layer(db,tx,"铺装-填充",0x848484);
            if(!table.Has(name) && (name==DefaultLine || name==PavingForm.DefaultLayer))
            {
                var created=Drawing.Layer(db,tx,name.Substring(5),0x808080);
                if(name==DefaultLine)
                    ((LayerTableRecord)tx.GetObject(created,OpenMode.ForWrite)).Color=
                        Autodesk.AutoCAD.Colors.Color.FromColorIndex(Autodesk.AutoCAD.Colors.ColorMethod.ByAci,7);
                return created;
            }
            if(!table.Has(name) || name==PavingModule.EdgeLayer || name==LayerMapping.Name(db,tx,LayerMapping.Edge)) throw new InvalidOperationException("请选择有效的铺装图层。");
            var layer=(LayerTableRecord)tx.GetObject(table[name],OpenMode.ForRead);
            if(layer.IsOff || layer.IsFrozen || layer.IsLocked || layer.IsDependent)
                throw new InvalidOperationException("图层不可用："+name);
            return layer.ObjectId;
        }

        private static void Fill(Transaction tx, BlockTableRecord def,ObjectId layer,BorderCourse row,List<Polyline> loops)
        {
            var hatch=(Hatch)Drawing.Append(def,tx,new Hatch(),layer);
            hatch.SetHatchPattern(row.Custom ? HatchPatternType.CustomDefined : HatchPatternType.PreDefined,row.Pattern);
            hatch.ColorIndex=row.Color;
            hatch.HatchStyle=HatchStyle.Normal;
            if(row.Pattern!="SOLID")
            {
                hatch.PatternScale=row.Scale;
                hatch.PatternAngle=row.Angle*Math.PI/180;
                hatch.SetHatchPattern(hatch.PatternType,hatch.PatternName);
            }
            foreach(var p in loops)
            {
                var points=new Point2dCollection();
                var bulges=new DoubleCollection();
                for(int i=0;i<=p.NumberOfVertices;i++)
                {
                    points.Add(p.GetPoint2dAt(i%p.NumberOfVertices));
                    bulges.Add(i==p.NumberOfVertices ? 0 : p.GetBulgeAt(i));
                }
                hatch.AppendLoop(HatchLoopTypes.Polyline | (p==loops[0] ? HatchLoopTypes.External|HatchLoopTypes.Outermost : HatchLoopTypes.Default),points,bulges);
            }
            hatch.EvaluateHatch(true);
        }

        internal static void Draw(Database db,Transaction tx,BlockTableRecord def,DrawingItem item,ObjectId control,ObjectId type,NetTopologySuite.Geometries.Geometry mask=null)
        {
            var design=item.Border;
            design.Validate();
            var fill=Layer(db,tx,design.FillLayer);
            var line=Layer(db,tx,design.LineLayer);
            var path=design.Baseline();
            PavingModule.ControlLine(db,tx,def,path,control,type);
            int sign=path.Closed && PavingLoft.CounterClockwise(path) ? -1 : 1;
            double offset=design.Position==0 ? design.Total/2 : design.Position==1 ? 0 : design.Total;
            var rails=new List<Polyline>();
            var cuts=new List<Tuple<Point3d,Point3d>>();
            try
            {
                rails.Add(PavingLoft.Offset(path,sign*offset));
                var courses=new List<BorderCourse>();
                foreach(var row in design.Rows)
                    for(int repeat=0;repeat<row.Count;repeat++)
                    {
                        offset-=row.Width;
                        var a=rails.Last();
                        var b=PavingLoft.Offset(path,Math.Abs(offset)<1e-9 ? 0 : sign*offset);
                        rails.Add(b);
                        var loops=PavingLoft.Between(a,b);
                        try
                        {
                            if(mask==null) Fill(tx,def,fill,row,loops);
                            else
                            {
                                var region=PavingClip.Polygon(loops.Select(p=>PavingGeometry.Encode(p,Point3d.Origin)).ToArray());
                                foreach(var polygon in PavingClip.Parts<NetTopologySuite.Geometries.Polygon>(region.Difference(mask)))
                                {
                                    var clipped=PavingClip.Encode(polygon).Select(PavingGeometry.Outline).ToList();
                                    try { Fill(tx,def,fill,row,clipped); }
                                    finally { foreach(var edge in clipped) edge.Dispose(); }
                                }
                            }
                        }
                        finally { foreach(var loop in loops) loop.Dispose(); }
                        courses.Add(row);
                    }
                BorderJoints.Divide(path,rails,courses,design,cuts);
                var shell=PavingLoft.Between(rails[0],rails.Last());
                try
                {
                    item.PavingLoops=shell.Select(p=>PavingGeometry.Encode(p,Point3d.Origin)).ToArray();
                    using(PavingGeometry.Net(item.PavingLoops)) { }
                }
                finally { foreach(var p in shell) p.Dispose(); }
                if(design.Edges)
                    foreach(var p in rails) Drawing.Append(def,tx,(Polyline)p.Clone(),line);
                foreach(var cut in cuts) Drawing.Append(def,tx,new Line(cut.Item1,cut.Item2),line);
                // Place the nonplot control above the artwork.
                var order=(DrawOrderTable)tx.GetObject(def.DrawOrderTableId,OpenMode.ForWrite);
                order.MoveToTop(new ObjectIdCollection(new[]{path.ObjectId}));
            }
            finally { foreach(var rail in rails) rail.Dispose(); }
        }

    }
}
