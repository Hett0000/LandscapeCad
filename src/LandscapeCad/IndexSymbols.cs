using System;
using System.Linq;
using System.Collections.Generic;
using System.Windows.Forms;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using Autodesk.AutoCAD.EditorInput;
using Cad=Autodesk.AutoCAD.ApplicationServices.Application;
using Document=Autodesk.AutoCAD.ApplicationServices.Document;
using Forms=System.Windows.Forms;
using static CadPlugins.LandscapeCad.SheetUi;

namespace CadPlugins.LandscapeCad
{
    public sealed class IndexData
    {
        public int Kind,Shape,Position;
        public string Source="",Number="",Sheet="",Upper="",Lower="",Scale="",IndexStyle="",NoteStyle="",Dash="DASH",DetailId="";
        public bool Show=true,Section,Horizontal;
        public double Height=3.5,IndexHeight=3.5,Unit=1,Weight=1;
        public double SheetRatio;
        public bool SheetOverflow;
        public double[] Path=new double[0];
        internal Point3d Point(int i)=>new Point3d(Path[i*2],Path[i*2+1],0);
        internal void SetPath(IEnumerable<Point3d> points)=>Path=points.SelectMany(p=>new[]{p.X,p.Y}).ToArray();
    }

    internal sealed partial class IndexDialog:Form
    {
        internal static readonly string[] Names={"索引符号","详图符号","立面符号","剖切符号"};
        static IndexDialog active;
        readonly IndexData data;
        readonly Document doc;
        readonly ComboBox number,indexStyle,noteStyle,upper,lower,dash,position,shape,orientation,mode;
        readonly TextBox sheet,height,indexHeight;
        readonly ComboBox scale;
        readonly ComboBox weight;
        readonly CheckBox include;
        internal bool Redraw;
        Control last;
        internal static bool CanIndex(SheetPage page,SheetDetail part)=>
            page!=null&&page.HasFrame&&!string.IsNullOrWhiteSpace(page.Number)&&part!=null&&
            !string.IsNullOrWhiteSpace(part.Number)&&!string.IsNullOrWhiteSpace(part.Name)&&page.Details.Contains(part);

        internal static void Start(SheetPage page,SheetDetail part,int kind)
        {
            if(!CanIndex(page,part))return;
            if(active!=null&&!active.IsDisposed)active.Close();
            var doc=Cad.DocumentManager.MdiActiveDocument;
            var d=new IndexData{Kind=kind,Source=page.Key,DetailId=part.Source,Sheet=page.Number,Number=part.Number,
                Upper=part.Name,Scale=part.Scale,Shape=kind==0?2:0};
            active=new IndexDialog(doc,d,page,false);
            active.FormClosed+=(s,e)=>{if(ReferenceEquals(active,s))active=null;};
            Cad.ShowModelessDialog(active);Queue("LANDCAD_INDEX");
        }
        internal IndexDialog(Document current,IndexData d,SheetPage page,bool edit)
        {
            data=d;doc=current;
            int k=d.Kind;
            Text=Names[k];ShowInTaskbar=false;StartPosition=FormStartPosition.CenterScreen;
            Disposed+=(s,e)=>hints.Dispose();
            KeyPreview=true;
            KeyDown+=(s,e)=>{if(e.KeyCode==Keys.Escape)Close();};
            var styles=new List<string>{"当前样式"};var lines=new List<string>{"DASH","DASHED","Continuous"};
            using(var tx=doc.Database.TransactionManager.StartOpenCloseTransaction()){
                IndexSymbol.ResolveStyles(doc.Database,tx,d,!edit);
                foreach(ObjectId id in (TextStyleTable)tx.GetObject(doc.Database.TextStyleTableId,OpenMode.ForRead))
                {var style=(TextStyleTableRecord)tx.GetObject(id,OpenMode.ForRead);if(!style.IsShapeFile&&!style.IsDependent)styles.Add(style.Name);}
                foreach(ObjectId id in (LinetypeTable)tx.GetObject(doc.Database.LinetypeTableId,OpenMode.ForRead))
                    lines.Add(((LinetypeTableRecord)tx.GetObject(id,OpenMode.ForRead)).Name);
            }
            TextBox Field(string text,int w)=>new TextBox{Text=text,Width=w,Margin=new Padding(2,5,3,0)};
            var details=page?.Details.Where(x=>CanIndex(page,x)).OrderBy(x=>SheetPage.ByNumber(x.Number),StringComparer.OrdinalIgnoreCase).ToList()??new List<SheetDetail>();
            number=Combo(details.Select(x=>x.Number),74,true);number.Text=d.Number;
            sheet=Field(d.Sheet,102);
            scale=Combo(new[]{d.Scale,"1:1","1:5","1:10","1:20","1:25","1:30","1:50","1:100","1:150","1:200","1:500"}.Where(v=>!string.IsNullOrWhiteSpace(v)).Distinct(),106,true);
            scale.Text=d.Scale;
            upper=Combo(details.Select(x=>x.Name),174,true);upper.Text=d.Upper;
            lower=Combo(new[]{""},174,true);lower.Text=d.Lower;
            foreach(var name in TangentTextStyles.Names)
                if(!styles.Contains(name,StringComparer.OrdinalIgnoreCase))styles.Add(name);
            if(!styles.Contains(IndexSymbol.LabelStyle))styles.Add(IndexSymbol.LabelStyle);
            if(!styles.Contains(IndexSymbol.DimensionStyle))styles.Add(IndexSymbol.DimensionStyle);
            indexStyle=Combo(styles,111);noteStyle=Combo(styles,111);
            if(styles.Contains(d.IndexStyle))indexStyle.SelectedItem=d.IndexStyle;
            if(styles.Contains(d.NoteStyle))noteStyle.SelectedItem=d.NoteStyle;
            height=Field(d.Height.ToString(),45);indexHeight=Field(d.IndexHeight.ToString(),45);
            weight=Combo(new[]{"0","0.18","0.25","0.35","0.5","0.7","1","1.4","2"},100,true);
            weight.Text=d.Weight.ToString();
            include=new CheckBox{Text=k==3?"剖面图号":"比例",Checked=d.Show,AutoSize=true,Margin=new Padding(8,7,0,0)};
            position=Combo(new[]{"两端","起点","终点"},78);position.SelectedIndex=d.Position;
            orientation=Combo(new[]{"沿剖切位置线","保持水平"},121);orientation.SelectedIndex=d.Horizontal?1:0;
            shape=Combo(k==3?new[]{"┏   ┓  同侧","┗   ┛  反向","┏   ┛  交错","┗   ┓  反交错"}:new[]{"指向","圆形","矩形","圆角矩形","旧版多边形"},109);
            shape.SelectedIndex=ShapeSlot(k,d.Shape);
            mode=Combo(new[]{"指向索引","剖切索引"},93);mode.SelectedIndex=d.Section?1:0;
            dash=Combo(lines.Distinct(),112,true);dash.Text=d.Dash;
            number.SelectedIndexChanged+=(s,e)=>{if(number.SelectedIndex>=0){var x=details[number.SelectedIndex];upper.Text=x.Name;scale.Text=x.Scale;}};
            foreach(Control c in new Control[]{upper,lower,sheet,number,scale})c.Enter+=(s,e)=>last=c;
            last=k==0?(Control)upper:number;
            BuildIndex(edit,page,details);
        }
        // Keep stored polygon code 3 intact. The new fourth button writes code 4.
        static int ShapeSlot(int kind,int value)=>kind==0&&(value==3||value==4)?7-value:value;
        internal void Read()
        {
            var d=data;
            d.Number=number.Text.Trim();d.Sheet=sheet.Text.Trim();d.Upper=upper.Text;d.Lower=lower.Text;d.Scale=scale.Text;
            d.IndexStyle=indexStyle.Text;d.NoteStyle=noteStyle.Text;d.Show=include.Checked;
            if(!double.TryParse(height.Text,out d.Height)||!double.TryParse(indexHeight.Text,out d.IndexHeight)||
                !double.TryParse(weight.Text,out d.Weight)||double.IsInfinity(d.Weight)||double.IsInfinity(d.Height)||double.IsInfinity(d.IndexHeight))
                throw new InvalidOperationException("请填写有效的字高和线宽。");
            if(d.Number==""||!(d.Height>0&&d.IndexHeight>0&&d.Weight>=0))throw new InvalidOperationException("请填写编号、正数字高和有效线宽。");
            d.Shape=ShapeSlot(d.Kind,shape.SelectedIndex);d.Position=position.SelectedIndex;d.Horizontal=orientation.SelectedIndex==1;
            d.Section=mode.SelectedIndex==1;d.Dash=dash.Text;
        }
        internal static void Place(Document doc)
        {
            var f=active;if(f==null||f.IsDisposed||f.doc!=doc)return;
            var db=doc.Database;
            using(var tx=db.TransactionManager.StartTransaction()){
                var settings=Drawing.ReadSettings(db,tx);
                settings.TangentScale=TangentPlotScale.Read(settings.MillimetersPerUnit);
                f.data.Unit=IndexSymbol.Unit(db,settings);
                IndexSymbol.Draw(doc,tx,f.data,null,()=>{if(f.IsDisposed)throw new OperationCanceledException();f.Read();},f.Close);
                tx.Commit();
            }
        }
    }

    internal static partial class IndexSymbol
    {
        internal const string LabelStyle="-0LS-LAB",DimensionStyle="-0LS-DIM";
        internal static double Unit(Database db,ProjectSettings settings)=>
            db.CurrentSpaceId==SymbolUtilityServices.GetBlockModelSpaceId(db)?
                settings.ActiveScale/(settings.MillimetersPerUnit>0?settings.MillimetersPerUnit:1):1;

        internal static void ResolveStyles(Database db,Transaction tx,IndexData d,bool creating=false)
        {
            var settings=Drawing.ReadSettings(db,tx);
            d.SheetRatio=settings.IndexSheetRatio>0?settings.IndexSheetRatio:.5;
            d.SheetOverflow=settings.IndexSheetOverflow;
            if(creating&&(d.Kind==1||d.Kind==2))d.Height=settings.IndexScaleHeight>0?settings.IndexScaleHeight:3.5;
            if(!string.IsNullOrEmpty(d.IndexStyle)&&!string.IsNullOrEmpty(d.NoteStyle))return;
            var styles=(TextStyleTable)tx.GetObject(db.TextStyleTableId,OpenMode.ForRead);
            string Available(string name){
                if(string.IsNullOrWhiteSpace(name))return null;
                if(!styles.Has(name))return TangentTextStyles.Canonical(name);
                var record=(TextStyleTableRecord)tx.GetObject(styles[name],OpenMode.ForRead);
                return record.IsDependent||record.IsShapeFile?null:record.Name;
            }
            if(string.IsNullOrEmpty(d.IndexStyle))d.IndexStyle=Available(settings.IndexTextStyleName)??
                Available(TangentTextStyles.Label)??LabelStyle;
            if(string.IsNullOrEmpty(d.NoteStyle))d.NoteStyle=Available(settings.TextStyleName)??Available(TangentTextStyles.Dimension)??DimensionStyle;
        }

        static void Prepare(Database db,Transaction tx,IndexData d)
        {
            if(d.SheetRatio<=0||string.IsNullOrEmpty(d.IndexStyle)||string.IsNullOrEmpty(d.NoteStyle))
                ResolveStyles(db,tx,d);
            var styles=(TextStyleTable)tx.GetObject(db.TextStyleTableId,OpenMode.ForRead);
            bool annotation=d.Kind==0?(!string.IsNullOrWhiteSpace(d.Upper)||!string.IsNullOrWhiteSpace(d.Lower)):
                d.Show&&!string.IsNullOrWhiteSpace(d.Kind==3?d.Sheet:d.Scale);
            bool number=!string.IsNullOrWhiteSpace(d.Number)||(d.Kind!=3&&!string.IsNullOrWhiteSpace(d.Sheet));
            foreach(string name in new[]{number?d.IndexStyle:null,annotation?d.NoteStyle:null}){
                if(string.IsNullOrEmpty(name))continue;
                if(TangentTextStyles.Canonical(name)!=null){TangentTextStyles.Ensure(db,tx,name);continue;}
                if(name!=LabelStyle && name!=DimensionStyle)continue;
                if(styles.Has(name))continue;
                tx.GetObject(styles.ObjectId,OpenMode.ForWrite);
                var style=new TextStyleTableRecord{Name=name,FileName=name==LabelStyle?"complex.shx":"gbenor.shx",BigFontFileName="gbcbig.shx"};
                styles.Add(style);tx.AddNewlyCreatedDBObject(style,true);
            }
            if(d.Kind!=0)return;
            var lines=(LinetypeTable)tx.GetObject(db.LinetypeTableId,OpenMode.ForRead);
            if(d.Dash=="DASH"&&!lines.Has(d.Dash)){
                tx.GetObject(lines.ObjectId,OpenMode.ForWrite);
                var line=new LinetypeTableRecord{Name="DASH",AsciiDescription="__ __ __",PatternLength=.35,NumDashes=2};
                line.SetDashLengthAt(0,.25);line.SetDashLengthAt(1,-.1);
                lines.Add(line);tx.AddNewlyCreatedDBObject(line,true);
            }
        }
        internal static IEnumerable<Entity> Geometry(Database db,Transaction tx,IndexData d)
        {
            var result=new List<Entity>();double u=d.Unit;
            var a=Point3d.Origin;var x=Vector3d.XAxis;var y=Vector3d.YAxis;
            int n=d.Path.Length/2;var c=d.Kind==0?d.Point(n-1):a;
            var styles=(TextStyleTable)tx.GetObject(db.TextStyleTableId,OpenMode.ForRead);
            var lts=(LinetypeTable)tx.GetObject(db.LinetypeTableId,OpenMode.ForRead);
            void Add(Entity e,bool dash=false){
                e.SetDatabaseDefaults(db);e.LayerId=db.LayerZero;
                e.ColorIndex=(short)(e is MText?7:3);
                e.LinetypeId=db.ContinuousLinetype;
                if(dash&&lts.Has(d.Dash)){
                    e.LinetypeId=lts[d.Dash];
                    double period=((LinetypeTableRecord)tx.GetObject(e.LinetypeId,OpenMode.ForRead)).PatternLength;
                    if(period>0)e.LinetypeScale=7*u/(period*Math.Max(db.Ltscale,1e-8));
                }
                result.Add(e);
            }
            void Text(string s,Point3d pos,double h,string style,double max=0,double angle=0,AttachmentPoint attach=AttachmentPoint.MiddleCenter,bool note=false,double insideRadius=0){
                if(string.IsNullOrWhiteSpace(s))return;
                var t=new MText();Add(t);t.TextStyleId=styles.Has(style)?styles[style]:db.Textstyle;
                var format=TangentLeaderText.Formatter(tx,t.TextStyleId);
                t.TextHeight=h*u*(note && format == null ? .96797154 : 1);
                t.Attachment=attach;t.Location=pos;t.Rotation=angle;
                t.Contents=format==null?LeaderSymbols.Contents(s):format(s);
                if(max>0&&t.ActualWidth>max*u)t.TextHeight*=max*u/t.ActualWidth;
                if(insideRadius>0){
                    // Fit both bottom corners of the text within the inner edge, including thick rings.
                    double halfWidth=t.ActualWidth*.5,halfHeight=t.ActualHeight*.5;
                    double offset=c.Y-pos.Y,limit=insideRadius*u;
                    if(halfWidth*halfWidth+Math.Pow(offset+halfHeight,2)>limit*limit){
                        double a2=halfWidth*halfWidth+halfHeight*halfHeight,b2=offset*halfHeight;
                        t.TextHeight*=(Math.Sqrt(b2*b2+a2*(limit*limit-offset*offset))-b2)/a2;
                    }
                }
            }
            void Path(bool closed,bool dash,double width,params Point3d[] pts){
                var pl=new Polyline();Add(pl,dash);
                foreach(var v in pts)pl.AddVertexAt(pl.NumberOfVertices,new Point2d(v.X,v.Y),0,0,0);
                pl.Closed=closed;pl.ConstantWidth=width*u;
            }
            if(d.Kind==3)
            {
                var b=d.Point(1);var axis=(b-a).GetNormal();var side=Vector3d.ZAxis.CrossProduct(axis);
                if((d.Point(2)-a).DotProduct(side)<0)side=-side;
                double rot=d.Horizontal?0:Math.Atan2(axis.Y,axis.X);if(Math.Cos(rot)<0)rot+=Math.PI;
                for(int i=0;i<2;i++){
                    if(d.Position>0&&d.Position!=i+1)continue;
                    var p=i==0?a:b;var dir=i==0?axis:-axis;var normal=(d.Shape%2==1)^(i==1&&d.Shape>1)?-side:side;
                    var foot=p+dir*(10*u);
                    var tip=p+normal*(6*u);
                    Path(false,false,.5,tip,p,foot);
                    Text(d.Number,tip+normal*(d.IndexHeight*u),d.IndexHeight,d.IndexStyle,0,rot);
                    var along=new Vector3d(Math.Cos(rot),Math.Sin(rot),0);
                    bool above=normal.DotProduct(Vector3d.ZAxis.CrossProduct(along))>=0;
                    bool forward=dir.DotProduct(along)>=0;
                    var attach=above?(forward?AttachmentPoint.TopRight:AttachmentPoint.TopLeft):
                        (forward?AttachmentPoint.BottomRight:AttachmentPoint.BottomLeft);
                    if(d.Show)Text(d.Sheet,foot-normal*((.5+.25*d.Height)*u),d.Height,d.NoteStyle,0,rot,attach);
                }
                return result;
            }
            double r=d.Kind==1?7:5;
            if(d.Kind==0)
            {
                a=d.Point(0);
                var elbow=d.Point(n-2);var start=a;
                if(d.Section){Path(false,false,.5,a,d.Point(1));start=d.Point(1);}
                else if(d.Shape==1){
                    double radius=d.Point(1).DistanceTo(a);Add(new Circle(a,Vector3d.ZAxis,radius),true);
                    if(elbow!=a)start=a+(elbow-a).GetNormal()*radius;
                }
                else if(Rectangle(d)){
                    var b=d.Point(1);
                    double radius=d.Shape==4?Math.Min(5*u,.22*Math.Min(Math.Abs(a.X-b.X),Math.Abs(a.Y-b.Y))):0;
                    if(radius>0){
                        double l=Math.Min(a.X,b.X),bottom=Math.Min(a.Y,b.Y),right=Math.Max(a.X,b.X),top=Math.Max(a.Y,b.Y);
                        var pl=new Polyline();Add(pl,true);
                        double bulge=Math.Tan(Math.PI/8);
                        void Vertex(double vx,double vy,bool arc=false)=>pl.AddVertexAt(pl.NumberOfVertices,new Point2d(vx,vy),arc?bulge:0,0,0);
                        Vertex(l+radius,bottom);Vertex(right-radius,bottom,true);
                        Vertex(right,bottom+radius);Vertex(right,top-radius,true);
                        Vertex(right-radius,top);Vertex(l+radius,top,true);
                        Vertex(l,top-radius);Vertex(l,bottom+radius,true);
                        pl.Closed=true;pl.ConstantWidth=d.Weight*u;pl.Plinegen=true;
                    }else Path(true,true,d.Weight,a,new Point3d(b.X,a.Y,0),b,new Point3d(a.X,b.Y,0));
                    var center=a+(b-a)*.5;
                    var ray=elbow-center;
                    double t=Math.Max(Math.Abs(ray.X)/Math.Max(Math.Abs(b.X-a.X)*.5,1e-9),
                        Math.Abs(ray.Y)/Math.Max(Math.Abs(b.Y-a.Y)*.5,1e-9));
                    start=t>1e-10?center+ray/t:new Point3d(b.X,center.Y,0);
                    if(radius>0&&t>1e-10){
                        double dx=Math.Abs(b.X-a.X)*.5-radius,dy=Math.Abs(b.Y-a.Y)*.5-radius;
                        if(Math.Abs(start.X-center.X)>dx&&Math.Abs(start.Y-center.Y)>dy){
                            var offset=new Vector3d(Math.Sign(ray.X)*dx,Math.Sign(ray.Y)*dy,0);
                            var dir=ray.GetNormal();
                            double along=dir.DotProduct(offset);
                            double reach=Math.Sqrt(Math.Max(0,along*along-offset.DotProduct(offset)+radius*radius));
                            start=center+dir*(along+reach);
                        }
                    }
                }
                else if(d.Shape==3){Path(true,true,d.Weight,Enumerable.Range(0,n-2).Select(d.Point).ToArray());start=d.Point(n-3);}
                else if(d.Shape==0){
                    // Two half-arcs with a width equal to their diameter form a filled dot.
                    var dot=new Polyline(2);Add(dot);
                    double radius=.375*u;
                    dot.AddVertexAt(0,new Point2d(a.X-radius,a.Y),1,0,0);
                    dot.AddVertexAt(1,new Point2d(a.X+radius,a.Y),1,0,0);
                    dot.Closed=true;dot.ConstantWidth=2*radius;
                }
                double sign=c.X>=elbow.X?1:-1;var end=LeaderEnd(elbow,c,u);
                Path(false,false,0,start,elbow,end);
                var inset=d.Height*.25*u;
                var textEnd=end-x*(sign*inset);
                Text(d.Upper,textEnd+y*inset,d.Height,d.NoteStyle,attach:sign>0?AttachmentPoint.BottomRight:AttachmentPoint.BottomLeft,note:true);
                Text(d.Lower,textEnd-y*inset,d.Height,d.NoteStyle,attach:sign>0?AttachmentPoint.TopRight:AttachmentPoint.TopLeft,note:true);
            }
            var ring=new Polyline();Add(ring);
            ring.AddVertexAt(0,new Point2d(c.X-r*u,c.Y),1,0,0);ring.AddVertexAt(1,new Point2d(c.X+r*u,c.Y),1,0,0);
            ring.Closed=true;ring.ConstantWidth=d.Kind==1?.5*u:0;
            Add(new Line(c-x*(r*u),c+x*(r*u)));
            // Paper-space proportions measured on the 1:100 reference inserts.
            double numberHeight=r*(d.Kind==0?.567891:.550979);
            Text(d.Number,c+y*(r*(d.Kind==0?.496033:.490918)*u),numberHeight,d.IndexStyle,r*1.45);
            double sheetHeight=numberHeight*(d.SheetRatio>0?d.SheetRatio:.5);
            Text(d.Sheet,c-y*(r*.415989*u),sheetHeight,d.IndexStyle,d.SheetOverflow?0:r*1.58,
                insideRadius:d.SheetOverflow?0:r-(d.Kind==1?.35:.1));
            if(d.Kind==2)
            {
                var dir=(d.Point(1)-a).GetNormal();var side=Vector3d.ZAxis.CrossProduct(dir);
                // The two slopes are tangent to the ring. Close the outline
                // along its semicircle, leaving the number and sheet clear.
                double reach=Math.Sqrt(2)*r*u;
                var face=new Polyline(5);Add(face);
                var points=new Point2dCollection();
                var bulges=new DoubleCollection();
                foreach(var v in new[]{a+side*(r*u),a+side*reach,a+dir*reach,a-side*reach,a-side*(r*u)}){
                    var point=new Point2d(v.X,v.Y);
                    double arc=points.Count==4?1:0;
                    face.AddVertexAt(points.Count,point,arc,0,0);
                    points.Add(point);bulges.Add(arc);
                }
                face.Closed=true;
                points.Add(points[0]);bulges.Add(0);
                var fill=new Hatch();Add(fill);
                fill.SetHatchPattern(HatchPatternType.PreDefined,"SOLID");
                fill.AppendLoop(HatchLoopTypes.Polyline|HatchLoopTypes.Outermost|HatchLoopTypes.External,points,bulges);
                fill.EvaluateHatch(true);
            }
            if(d.Kind>0&&d.Show)Text(d.Scale,c+x*(r+2)*u-y*r*u,d.Height,d.NoteStyle,attach:AttachmentPoint.BottomLeft);
            return result;
        }

        internal static BlockReference Put(Database db,Transaction tx,IndexData data,Point3d at,BlockReference original=null)
        {
            Prepare(db,tx,data);
            if(data.Kind==0&&data.Dash=="DASHED"&&!((LinetypeTable)tx.GetObject(db.LinetypeTableId,OpenMode.ForRead)).Has(data.Dash)){
                try{db.LoadLineTypeFile(data.Dash,"acadiso.lin");}catch(Autodesk.AutoCAD.Runtime.Exception){}
            }
            var bt=(BlockTable)tx.GetObject(db.BlockTableId,OpenMode.ForWrite);
            var def=new BlockTableRecord{Name="*U"};bt.Add(def);tx.AddNewlyCreatedDBObject(def,true);
            foreach(var entity in Geometry(db,tx,data)){def.AppendEntity(entity);tx.AddNewlyCreatedDBObject(entity,true);}
            var block=original;
            var layer=Drawing.Layer(db,tx,data.Kind==3?"出图-符号":"出图-索引",0x00ff00);
            if(block==null){
                block=new BlockReference(at,def.ObjectId);
                var space=(BlockTableRecord)tx.GetObject(db.CurrentSpaceId,OpenMode.ForWrite);
                Drawing.Append(space,tx,block,layer);
            }
            else{if(!block.IsWriteEnabled)block.UpgradeOpen();block.BlockTableRecord=def.ObjectId;block.Position=at;
                if(data.Kind==1||data.Kind==2)block.LayerId=layer;}
            block.ColorIndex=3;
            SheetRecords.Save(block,tx,SheetRecords.Index,data);
            return block;
        }
        internal static bool Hit(BlockReference b,Transaction tx,Point3d pos,double tol,double twist=0)=>
            HitDistance(b,tx,pos,tol,twist)<double.PositiveInfinity;

        internal static double HitDistance(BlockReference b,Transaction tx,Point3d pos,double tol,double twist)
        {
            double nearest=double.PositiveInfinity;
            if(b.Bounds is Extents3d bounds&&(pos.X<bounds.MinPoint.X-2*tol||pos.X>bounds.MaxPoint.X+2*tol||
               pos.Y<bounds.MinPoint.Y-2*tol||pos.Y>bounds.MaxPoint.Y+2*tol))return nearest;
            var pt=pos.TransformBy(b.BlockTransform.Inverse());
            foreach(ObjectId id in (BlockTableRecord)tx.GetObject(b.BlockTableRecord,OpenMode.ForRead)){
                var e=(Entity)tx.GetObject(id,OpenMode.ForRead);
                if(e is Curve c){
                    var delta=(c.GetClosestPointTo(pt,false).TransformBy(b.BlockTransform)-pos).RotateBy(twist,Vector3d.ZAxis);
                    // The pickbox can intersect the stroke without reaching the polyline centre.
                    double halfWidth=0;
                    if(c is Polyline line&&line.NumberOfVertices>1)
                        halfWidth=Math.Max(line.GetStartWidthAt(0),line.GetEndWidthAt(0))*
                            Math.Max(Math.Abs(b.ScaleFactors.X),Math.Abs(b.ScaleFactors.Y))*.5;
                    double dx=Math.Max(0,Math.Abs(delta.X)-tol),dy=Math.Max(0,Math.Abs(delta.Y)-tol);
                    if(dx*dx+dy*dy<=halfWidth*halfWidth+1e-16)
                        nearest=Math.Min(nearest,Math.Max(0,Math.Sqrt(delta.X*delta.X+delta.Y*delta.Y)-halfWidth));
                }
                else if(e.Bounds is Extents3d box){
                    double dx=Math.Max(0,Math.Max(box.MinPoint.X-pt.X,pt.X-box.MaxPoint.X))*Math.Abs(b.ScaleFactors.X);
                    double dy=Math.Max(0,Math.Max(box.MinPoint.Y-pt.Y,pt.Y-box.MaxPoint.Y))*Math.Abs(b.ScaleFactors.Y);
                    if(dx<=tol&&dy<=tol)nearest=Math.Min(nearest,Math.Sqrt(dx*dx+dy*dy));
                }
                if(nearest==0)break;
            }
            return nearest;
        }
        internal static void Draw(Document doc,Transaction tx,IndexData data,BlockReference edit,Action read,Action started=null)
        {
            var ed=doc.Editor;read();
            var guides=new Guides(ed,doc.Database,tx,edit?.ObjectId??ObjectId.Null);
            var message=data.Kind==0?"指定索引起点或范围第一点: ":data.Kind==3?"指定剖切起点: ":"指定圆心: ";
            var anchor=new GuidePointJig(message,guides.Free()).Pick(ed).Value;
            var path=new List<Point3d>{Point3d.Origin};
            void Next(string msg,bool corner=false,bool optional=false)
            {
                var origin=anchor+(path.Last()-Point3d.Origin);
                void Show(Autodesk.AutoCAD.GraphicsInterface.WorldDraw draw,Point3d cursor){
                    var run=cursor-origin;
                    if(run.Length<1e-8)return;
                    draw.SubEntityTraits.Color=3;
                    using(var points=new Point3dCollection{origin}){
                        if(corner)points.Add(origin+guides.Right*run.DotProduct(guides.Right));
                        points.Add(cursor);
                        if(corner){points.Add(cursor-guides.Right*run.DotProduct(guides.Right));points.Add(origin);}
                        draw.Geometry.Polyline(points,Vector3d.ZAxis,IntPtr.Zero);
                    }
                }
                var b=new GuidePointJig(msg+": ",guides.Free(),Show,orthoBase:corner?(Point3d?)null:origin).Pick(ed,optional);
                if(!b.HasValue)return;
                var p=Point3d.Origin+(b.Value-anchor);
                if(p.DistanceTo(path.Last())<1e-7)throw new InvalidOperationException("控制点重合。");
                path.Add(p);
            }
            read();
            started?.Invoke();
            Prepare(doc.Database,tx,data);
            if(data.Kind==0)
            {
                if(data.Section)Next("剖切终点");
                else if(data.Shape==1)Next("圆形范围半径点");
                else if(Rectangle(data))Next(data.Shape==4?"圆角矩形范围对角点":"矩形范围对角点",true);
                else if(data.Shape==3)while(true){int count=path.Count;Next("多边形下一点，空格结束",false,count>=3);if(count==path.Count)break;}
                double angle=Math.Atan2(guides.Right.Y,guides.Right.X);
                var rotation=Matrix3d.Rotation(angle,Vector3d.ZAxis,Point3d.Origin);
                var matrix=Matrix3d.Displacement(anchor-Point3d.Origin)*rotation;
                var local=path.Select(p=>p.TransformBy(rotation.Inverse())).ToList();
                if(Rectangle(data)&&(Math.Abs(local[1].X)<1e-7||Math.Abs(local[1].Y)<1e-7))
                    throw new InvalidOperationException("矩形范围需要两个不同的对角点。");
                double span=data.Unit*(9+Math.Max(3,Math.Max(data.Upper.Length,data.Lower.Length))*data.Height);
                data.SetPath(local.Concat(new[]{Point3d.Origin,new Point3d(span,0,0)}));
                int bend=Handles(data).Length-3;
                Drag(ed,new LeaderJig(doc.Database,tx,data,matrix,bend,guides,span));
                Drag(ed,new LeaderJig(doc.Database,tx,data,matrix,bend+1,guides,span));
                var block=Put(doc.Database,tx,data,anchor,edit);
                block.Rotation=angle;
                return;
            }
            if(data.Kind==1)data.SetPath(path);
            else{
                var first=new Preview(doc.Database,tx,data,anchor,guides:guides);
                if(ed.Drag(first).Status!=PromptStatus.OK||!first.Valid)throw new OperationCanceledException();
                if(data.Kind==3){
                    var side=new Preview(doc.Database,tx,data,anchor,data.Point(1));
                    if(ed.Drag(side).Status!=PromptStatus.OK||!side.Valid)throw new OperationCanceledException();
                }
            }
            if(edit!=null){if(!edit.IsWriteEnabled)edit.UpgradeOpen();edit.Rotation=0;edit.ScaleFactors=new Scale3d(1);}
            Put(doc.Database,tx,data,anchor,edit);
        }

        internal sealed class Preview:DrawJig
        {
            readonly Database db;
            readonly Transaction tx;
            readonly IndexData data;
            readonly Point3d start;
            readonly Point3d? end;
            readonly GuidePointJig tracking;
            internal bool Valid{get;private set;}
            internal Preview(Database db,Transaction tx,IndexData d,Point3d p,Point3d? end=null,Guides guides=null)
            {
                this.db=db;this.tx=tx;data=d;start=p;this.end=end;
                if(!end.HasValue&&guides!=null)tracking=new GuidePointJig("",guides.Free(),orthoBase:p);
            }

            internal JigPromptPointOptions Options()
            {
                var prompt=data.Kind==2?"指定立面方向，F8 切换正交":end.HasValue?"指定剖切观察侧":"指定剖切终点，F8 切换正交";
                var options=new JigPromptPointOptions("\n"+prompt+"："){UserInputControls=UserInputControls.Accept3dCoordinates};
                if(!end.HasValue){
                    options.BasePoint=start;
                    options.UseBasePoint=true;
                    options.UserInputControls|=UserInputControls.GovernedByOrthoMode;
                }
                return options;
            }
            protected override SamplerStatus Sampler(JigPrompts prompts)
            {
                var res=prompts.AcquirePoint(Options());
                if(res.Status!=PromptStatus.OK)return SamplerStatus.Cancel;
                return Update(res.Value)?SamplerStatus.OK:SamplerStatus.NoChange;
            }
            internal bool Update(Point3d world)
            {
                if(tracking!=null){tracking.Update(world);world=tracking.Position;}
                var delta=world-start;
                var p=new Point3d(delta.X,delta.Y,0);
                var a=Point3d.Origin;
                var b=end??p;
                if(b.DistanceTo(a)<1e-7){Valid=false;return false;}
                if(data.Kind==2)data.SetPath(new[]{a,b});
                else{
                    var side=Vector3d.ZAxis.CrossProduct(b-a).GetNormal();
                    if(end.HasValue&&side.DotProduct(p-a)<0)side=-side;
                    data.SetPath(new[]{a,b,a+side*data.Unit});
                }
                Valid=true;
                return true;
            }
            protected override bool WorldDraw(Autodesk.AutoCAD.GraphicsInterface.WorldDraw draw)
            {
                if(!Valid)return true;
                var transform=Matrix3d.Displacement(start-Point3d.Origin);
                foreach(var e in Geometry(db,tx,data))using(e){
                    e.TransformBy(transform);
                    draw.Geometry.Draw(e);
                }
                tracking?.DrawGuides(draw);
                return true;
            }
        }
    }
    public sealed partial class Commands
    {
        [CommandMethod("LANDCAD_INDEX")]public void PlaceIndex()=>Run((doc,db,ed)=>IndexDialog.Place(doc),false);
        [CommandMethod("LANDCAD_INDEXTEXT")]public void PickIndexText()=>Run((doc,db,ed)=>IndexDialog.PickText(),false);
        [CommandMethod("LANDCAD_SHEETEDIT")]public void EditSheetItem()=>Run((doc,db,ed)=>{
            var id=PointScheduleDoubleClick.TakeSheet(doc);
            if(id.IsNull){var r=ed.GetEntity("\n选择目录表或索引符号: ");if(r.Status!=PromptStatus.OK)return;id=r.ObjectId;}
            using(var tx=db.TransactionManager.StartTransaction()){
                var e=tx.GetObject(id,OpenMode.ForRead) as Entity;
                if(e is BlockReference b&&SheetRecords.Has(b,tx,SheetRecords.Index)){
                    var d=SheetRecords.Read<IndexData>(b,tx,SheetRecords.Index);
                    using(var f=new IndexDialog(doc,d,SheetLibrary.Pages.FirstOrDefault(p=>p.Key==d.Source),true)){
                        if(Cad.ShowModalDialog(f)!=DialogResult.OK)return;
                        if(f.Redraw)IndexSymbol.Draw(doc,tx,d,b,()=>{});else IndexSymbol.Put(db,tx,d,b.Position,b);
                    }
                }
                else if(e is Table table&&SheetRecords.Has(table,tx,SheetRecords.Directory))SheetDirectory.Edit(doc,tx,table);
                else throw new InvalidOperationException("请选择本插件生成的目录表或索引符号。");
                tx.Commit();
            }
        },false);
    }
}
