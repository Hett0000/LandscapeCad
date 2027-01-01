using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using N = NetTopologySuite.Geometries;

namespace CadPlugins.LandscapeCad
{
    public sealed class GridPen
    {
        public string Layer {get;set;}
        public int Color {get;set;} = -1;
        public string Pattern {get;set;} = "ByLayer";
        public double Pitch {get;set;} = 7;
        public int Weight {get;set;} = (int)LineWeight.ByLayer;
    }

    public sealed class GridData
    {
        public GridPen Minor {get;set;} = new GridPen { Pattern="DASHED" };
        public GridPen Major {get;set;} = new GridPen();
        public GridPen Labels {get;set;} = new GridPen();
        public double MinorMm {get;set;} = 2000;
        public double MajorMm {get;set;} = 10000;
        public double UnitMm {get;set;}
        public bool DrawEnvelope {get;set;}
        public string XPrefix {get;set;}
        public string YPrefix {get;set;}
        public string XSuffix {get;set;}
        public string YSuffix {get;set;}
        public bool VerticalPerpendicular {get;set;} = true;
        public bool HorizontalPerpendicular {get;set;}
        public bool Top {get;set;}
        public bool Bottom {get;set;} = true;
        public bool Left {get;set;} = true;
        public bool Right {get;set;}
        // Closed ring in block coordinates, independent of the source curve.
        public double[] Boundary {get;set;}

        internal static GridData Defaults(Database db, Transaction tx) => new GridData {
            Minor = new GridPen {Layer=LayerMapping.Name(db,tx,GridDrawing.Minor),Pattern="DASHED"},
            Major = new GridPen {Layer=LayerMapping.Name(db,tx,GridDrawing.Major)},
            Labels = new GridPen {Layer=LayerMapping.Name(db,tx,GridDrawing.Labels)}
        };
    }

    internal static class GridDrawing
    {
        internal const string Minor="方格", Major="网格", Labels="方格网文字标注", Key="LS_GRID_V1";

        internal static double[] Rectangle(Point3d a,Point3d b)
        {
            if(Math.Abs(a.X-b.X)<1e-9 || Math.Abs(a.Y-b.Y)<1e-9)
                throw new InvalidOperationException("请指定有宽度和高度的矩形。");
            return new[]{a.X,a.Y,b.X,a.Y,b.X,b.Y,a.X,b.Y,a.X,a.Y};
        }

        internal static double[] Region(Curve curve, Matrix3d toLocal)
        {
            if(!curve.Closed || !curve.IsPlanar)throw new InvalidOperationException("请选择平面闭合线。");
            using(var plane=curve.GetPlane())
                if(!plane.Normal.IsParallelTo(Vector3d.ZAxis))throw new InvalidOperationException("闭合线需平行于世界 XY 平面。");
            return PavingClip.Samples(curve,toLocal).SelectMany(c=>new[]{c.X,c.Y}).ToArray();
        }

        internal static ObjectId ResolveLayer(Database db, Transaction tx, string name, string role)
        {
            if(name!=LayerMapping.Name(db,tx,role))
                role=new[]{Minor,Major,Labels}.FirstOrDefault(key=>LayerMapping.Name(db,tx,key)==name);
            if(role!=null){
                bool exists=((LayerTable)tx.GetObject(db.LayerTableId,OpenMode.ForRead)).Has(name);
                var id=Drawing.Layer(db,tx,role,0x808080);
                if(!exists && LayerMapping.Get(db,tx,role)==null)
                    ((LayerTableRecord)tx.GetObject(id,OpenMode.ForWrite)).Color=
                        Autodesk.AutoCAD.Colors.Color.FromColorIndex(Autodesk.AutoCAD.Colors.ColorMethod.ByAci,(short)(role==Minor?8:7));
                return id;
            }
            var table=(LayerTable)tx.GetObject(db.LayerTableId,OpenMode.ForRead);
            if(!table.Has(name))throw new InvalidOperationException("找不到图层 "+name);
            var layer=(LayerTableRecord)tx.GetObject(table[name],OpenMode.ForRead);
            if(layer.IsOff || layer.IsFrozen || layer.IsDependent || layer.IsLocked)
                throw new InvalidOperationException("图层不可用 "+name);
            return layer.ObjectId;
        }

        private static Action<Curve> LineStyle(Database db,Transaction tx,GridPen pen,ObjectId layer,double paper)
        {
            var types=(LinetypeTable)tx.GetObject(db.LinetypeTableId,OpenMode.ForRead);
            if(pen.Pattern=="DASHED"&&!types.Has("DASHED")){
                if(!types.IsWriteEnabled)types.UpgradeOpen();
                var dash=new LinetypeTableRecord{Name="DASHED",AsciiDescription="Dashed __ __ __",PatternLength=19.05,NumDashes=2};
                dash.SetDashLengthAt(0,12.7);dash.SetDashLengthAt(1,-6.35);
                types.Add(dash);tx.AddNewlyCreatedDBObject(dash,true);
            }
            if(!types.Has(pen.Pattern))throw new InvalidOperationException("找不到线型 "+pen.Pattern);
            var type=types[pen.Pattern];
            var effective=type==db.ByLayerLinetype?((LayerTableRecord)tx.GetObject(layer,OpenMode.ForRead)).LinetypeObjectId:type;
            // R25 may defer the default linetype on a newly created layer until commit.
            // A continuous line has no pitch. Keep the entity itself ByLayer.
            double period=effective.IsNull?0:((LinetypeTableRecord)tx.GetObject(effective,OpenMode.ForRead)).PatternLength;
            double scale=period>0 ? pen.Pitch*paper/(period*db.Ltscale) : 1;
            return line=>{
                line.LayerId=layer;
                line.LinetypeId=type;
                line.LinetypeScale=scale;
                line.LineWeight=(LineWeight)pen.Weight;
                using(var ink=new PointScheduleData{TextColor=pen.Color}.CreateColor())line.Color=ink;
            };
        }

        internal static string Coordinate(GridData data,bool vertical,long index)
        {
            string value=(index*data.MajorMm/1000).ToString("0.######",CultureInfo.InvariantCulture);
            return vertical?data.XPrefix+value+data.XSuffix:data.YPrefix+value+data.YSuffix;
        }

        internal static DBText WriteLabel(Database db,Transaction tx,BlockTableRecord space,ObjectId layer,
            ObjectId style,int color,double height,string text,Point3d p,int dx,int dy,bool rotate)
        {
            var at=p+new Vector3d(dx,dy,0)*height*.65;
            int along=rotate?dy:dx, across=rotate?-dx:dy;
            var note=new DBText{TextStyleId=style,TextString=text,Height=height,Rotation=rotate?Math.PI/2:0,
                HorizontalMode=along==0?TextHorizontalMode.TextCenter:along>0?TextHorizontalMode.TextLeft:TextHorizontalMode.TextRight,
                VerticalMode=across==0?TextVerticalMode.TextVerticalMid:across>0?TextVerticalMode.TextBottom:TextVerticalMode.TextTop,
                AlignmentPoint=at};
            using(var ink=new PointScheduleData{TextColor=color}.CreateColor())note.Color=ink;
            Drawing.Append(space,tx,note,layer);
            note.AdjustAlignment(db);
            return note;
        }

        internal static BlockReference Put(Database db,Transaction tx,GridData data,ProjectSettings settings,
            ObjectId style,Point3d origin,double angle,BlockReference original=null)
        {
            var xy=data.Boundary;
            var points=Enumerable.Range(0,xy.Length/2).Select(i=>new N.Coordinate(xy[2*i],xy[2*i+1])).ToArray();
            var polygon=BedFaces.Factory.CreatePolygon(points);
            if(!polygon.IsValid || polygon.Area<=0)throw new InvalidOperationException("范围无效，请检查闭合线是否自交或重叠。");
            var box=polygon.EnvelopeInternal;
            double mm=settings.MillimetersPerUnit, paper=settings.ActiveScale/mm;
            data.UnitMm=mm;
            double minor=data.MinorMm/mm, major=data.MajorMm/mm;
            if(!(minor>0 && major>0 && minor<=major && major<double.MaxValue))
                throw new InvalidOperationException("方格和网格间距必须为正数，方格间距不能大于网格间距。");
            if((box.Width+box.Height)/minor>10000 ||
                new[]{box.MinX,box.MaxX,box.MinY,box.MaxY}.Any(v=>Math.Abs(v/minor)>1e13))
                throw new InvalidOperationException("网格过密或原点过远，请调整范围、原点或间距。");

            var minorLayer=ResolveLayer(db,tx,data.Minor.Layer,Minor);
            var majorLayer=ResolveLayer(db,tx,data.Major.Layer,Major);
            var labelLayer=ResolveLayer(db,tx,data.Labels.Layer,Labels);
            var minorStyle=LineStyle(db,tx,data.Minor,minorLayer,paper);
            var majorStyle=LineStyle(db,tx,data.Major,majorLayer,paper);
            var bt=(BlockTable)tx.GetObject(db.BlockTableId,OpenMode.ForWrite);
            var def=new BlockTableRecord{Name="*U"};
            bt.Add(def);tx.AddNewlyCreatedDBObject(def,true);
            double height=settings.ModelTextHeight;
            void Label(string text,Point3d p,int dx,int dy,bool rotate)=>
                WriteLabel(db,tx,def,labelLayer,style,data.Labels.Color,height,text,p,dx,dy,rotate);

            int count=0;
            double eps=minor*1e-8;
            bool rectangle=polygon.IsRectangle;
            void Lines(bool vertical,bool primary){
                double low=vertical?box.MinX:box.MinY,high=vertical?box.MaxX:box.MaxY;
                double start=vertical?box.MinY:box.MinX,end=vertical?box.MaxY:box.MaxX;
                double step=primary?major:minor;
                for(long k=(long)Math.Ceiling((low-eps)/step);k<=Math.Floor((high+eps)/step);k++){
                    double pos=k*step;
                    if(!primary && Math.Abs(pos-Math.Round(pos/major)*major)<=eps)continue;
                    if(Math.Abs(pos-low)<eps)pos=low;
                    if(Math.Abs(pos-high)<eps)pos=high;
                    Point3d At(double t)=>vertical?new Point3d(pos,t,0):new Point3d(t,pos,0);
                    double first=double.PositiveInfinity,last=double.NegativeInfinity;
                    void Segment(double a,double b){
                        if(b-a<eps)return;
                        if(++count>30000)throw new InvalidOperationException("裁切后线段过多，请增大间距。");
                        var line=new Line(At(a),At(b));
                        def.AppendEntity(line);tx.AddNewlyCreatedDBObject(line,true);
                        (primary?majorStyle:minorStyle)(line);
                        first=Math.Min(first,a);last=Math.Max(last,b);
                    }
                    if(rectangle)Segment(start,end);
                    else{
                        var a=At(start);var b=At(end);
                        var cut=BedFaces.Factory.CreateLineString(new[]{new N.Coordinate(a.X,a.Y),new N.Coordinate(b.X,b.Y)});
                        foreach(var part in PavingClip.Parts<N.LineString>(polygon.Intersection(cut))){
                            var bounds=part.EnvelopeInternal;
                            if(vertical)Segment(bounds.MinY,bounds.MaxY);else Segment(bounds.MinX,bounds.MaxX);
                        }
                    }
                    if(!primary || first>last)continue;
                    string s=Coordinate(data,vertical,k);
                    if(vertical){
                        if(data.Bottom)Label(s,At(first),0,-1,!data.VerticalPerpendicular);
                        if(data.Top)Label(s,At(last),0,1,!data.VerticalPerpendicular);
                    }else{
                        if(data.Left)Label(s,At(first),-1,0,data.HorizontalPerpendicular);
                        if(data.Right)Label(s,At(last),1,0,data.HorizontalPerpendicular);
                    }
                }
            }
            Lines(true,false);Lines(false,false);Lines(true,true);Lines(false,true);
            if(count==0)throw new InvalidOperationException("此范围没有网格线经过，请扩大范围或减小间距。");
            if(data.DrawEnvelope){
                var outline=new Polyline(points.Length-1);
                for(int i=0;i<points.Length-1;i++)
                    outline.AddVertexAt(i,new Point2d(points[i].X,points[i].Y),0,0,0);
                outline.Closed=true;
                Drawing.Append(def,tx,outline,majorLayer);
                majorStyle(outline);
            }
            var block=original;
            if(block==null){
                block=new BlockReference(origin,def.ObjectId){Rotation=angle};
                Drawing.Append((BlockTableRecord)tx.GetObject(db.CurrentSpaceId,OpenMode.ForWrite),tx,block,db.LayerZero);
            }else{
                if(!block.IsWriteEnabled)block.UpgradeOpen();
                block.BlockTableRecord=def.ObjectId;
                block.RecordGraphicsModified(true);
            }
            SheetRecords.Save(block,tx,Key,data);
            return block;
        }

        internal static bool Hit(BlockReference block,Transaction tx,Point3d point,double tolerance)
        {
            var ext=block.GeometricExtents;
            if(point.X<ext.MinPoint.X-tolerance||point.X>ext.MaxPoint.X+tolerance||
               point.Y<ext.MinPoint.Y-tolerance||point.Y>ext.MaxPoint.Y+tolerance)return false;
            var p=point.TransformBy(block.BlockTransform.Inverse());
            double gap=tolerance/Math.Min(Math.Abs(block.ScaleFactors.X),Math.Abs(block.ScaleFactors.Y));
            foreach(ObjectId id in (BlockTableRecord)tx.GetObject(block.BlockTableRecord,OpenMode.ForRead)){
                var e=(Entity)tx.GetObject(id,OpenMode.ForRead);
                if(!(e.Bounds is Extents3d box)||p.X<box.MinPoint.X-gap||p.X>box.MaxPoint.X+gap||
                    p.Y<box.MinPoint.Y-gap||p.Y>box.MaxPoint.Y+gap)continue;
                if(e is Polyline outline){
                    var pick=new Point3d(p.X,p.Y,0);
                    if(outline.GetClosestPointTo(pick,false).DistanceTo(pick)>gap)continue;
                }
                var layer=(LayerTableRecord)tx.GetObject(e.LayerId,OpenMode.ForRead);
                if(!layer.IsOff&&!layer.IsFrozen)return true;
            }
            return false;
        }
    }
}
