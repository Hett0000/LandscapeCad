using System;
using System.Linq;
using System.Collections.Generic;
using System.Windows.Forms;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using Document=Autodesk.AutoCAD.ApplicationServices.Document;
using Cad=Autodesk.AutoCAD.ApplicationServices.Core.Application;
using WorldDraw=Autodesk.AutoCAD.GraphicsInterface.WorldDraw;

namespace CadPlugins.LandscapeCad
{
    internal static partial class IndexSymbol
    {
        internal static bool Rectangle(IndexData data)=>!data.Section&&(data.Shape==2||data.Shape==4);
        // Stored paths end at the centre. The user controls the near edge of the ring.
        internal static Point3d LeaderEnd(Point3d elbow,Point3d center,double unit)=>
            center-Vector3d.XAxis*((center.X>=elbow.X?5:-5)*unit);
        internal static Point3d[] Handles(IndexData data)
        {
            if(data?.Path==null||data.Path.Length<2)return Array.Empty<Point3d>();
            var origin=Point3d.Origin;
            if(data.Kind==1)return new[]{origin};
            if(data.Kind==2&&data.Path.Length>=4){
                var direction=data.Point(1)-origin;
                if(direction.Length>1e-8)return new[]{origin,origin+direction.GetNormal()*(Math.Sqrt(50)*data.Unit)};
            }
            if(data.Kind==3&&data.Path.Length>=6)return new[]{origin,data.Point(1)};
            if(data.Kind!=0||data.Path.Length<6)return Array.Empty<Point3d>();
            int n=data.Path.Length/2;
            var pts=new List<Point3d>();
            var a=data.Point(0);
            if(Rectangle(data)){
                var b=data.Point(1);
                pts.AddRange(new[]{a,new Point3d(b.X,a.Y,0),b,new Point3d(a.X,b.Y,0),a+(b-a)*.5});
            }else for(int i=0;i<n-2;i++)pts.Add(data.Point(i));
            var c=data.Point(n-1);
            var elbow=data.Point(n-2);
            pts.AddRange(new[]{elbow,LeaderEnd(elbow,c,data.Unit),c});
            return pts.ToArray();
        }

        // Return the change in insertion point in local coordinates. A section
        // is stored relative to its first endpoint. Keep the other endpoint
        // fixed and preserve the observation side while dragging either end.
        internal static bool AdjustMark(IndexData data,Point3d[] path,int grip,Point3d pick,out Vector3d shift)
        {
            var origin=Point3d.Origin;
            var p=new Point3d(pick.X,pick.Y,0);
            shift=grip==0?p-origin:default;
            if(data.Kind==1||data.Kind==2&&grip==0)return true;
            if(data.Kind==2){
                if(p.DistanceTo(origin)<1e-8)return false;
                data.SetPath(new[]{origin,p});
                return true;
            }
            var end=grip==0?path[1]-shift:p;
            if(end.DistanceTo(origin)<1e-8)return false;
            var side=Vector3d.ZAxis.CrossProduct(end-origin).GetNormal();
            if((path[1]-origin).CrossProduct(path[2]-origin).Z<0)side=-side;
            data.SetPath(new[]{origin,end,origin+side*data.Unit});
            return true;
        }

        // Last three grips are the elbow, leader endpoint and centre.
        internal static bool Adjust(IndexData d,Point3d[] original,int index,Point3d pick)
        {
            var a=original[0];var b=original[1];
            var elbow=original[original.Length-2];
            var c=original.Last();
            var p=new Point3d(pick.X,pick.Y,0);
            int bend=Rectangle(d)?5:original.Length-2;
            var changed=(Point3d[])original.Clone();
            if(index==bend){
                elbow=p;
                c=new Point3d(c.X,p.Y,0);
            }else if(index==bend+1){
                c=new Point3d(p.X+(p.X>=elbow.X?5:-5)*d.Unit,elbow.Y,0);
            }else if(index==bend+2){
                elbow=new Point3d(elbow.X,p.Y,0);
                c=p;
            }else if(index<0||index>bend+2){
                return false;
            }else if(Rectangle(d)){
                if(index==0)a=p;
                if(index==1){a=new Point3d(a.X,p.Y,0);b=new Point3d(p.X,b.Y,0);}
                if(index==2)b=p;
                if(index==3){a=new Point3d(p.X,a.Y,0);b=new Point3d(b.X,p.Y,0);}
                if(index==4){var delta=p-(a+(b-a)*.5);a+=delta;b+=delta;}
                if(Math.Abs(a.X-b.X)<1e-7||Math.Abs(a.Y-b.Y)<1e-7)return false;
                changed[0]=a;changed[1]=b;
            }else{
                changed[index]=p;
                if(!d.Section&&d.Shape==1&&index==0)changed[1]+=p-a;
                if((d.Section||d.Shape==1)&&changed[0].DistanceTo(changed[1])<1e-7)return false;
            }
            if(Math.Abs(c.X-elbow.X)<=5*d.Unit)return false;
            changed[changed.Length-2]=elbow;changed[changed.Length-1]=c;
            d.SetPath(changed);return true;
        }

        internal sealed class Guides
        {
            internal readonly List<Point3d> Bends=new List<Point3d>(),Ends=new List<Point3d>();
            internal readonly List<Point3d> Anchors=new List<Point3d>();
            internal LabelGripAlignment Free()=>new LabelGripAlignment(0,Array.Empty<Point3d>(),Right,Right,Pixel*10,Anchors,Editor);
            internal LabelGripAlignment Leader(int grip,Point3d[] points,Vector3d axis)=>
                new LabelGripAlignment(grip,points,axis,Right,Pixel*10,grip==1?Bends:Ends,Editor);
            internal readonly Vector3d Right,OrthoRight;
            internal readonly Editor Editor;
            internal readonly double Pixel;
            internal Guides(Editor ed,Database db,Transaction tx,ObjectId exclude,HashSet<ObjectId> selected=null)
            {
                Editor=ed;
                Right=ViewLabelGeometry.ViewHorizontal(ed);
                var ucs=ed.CurrentUserCoordinateSystem.CoordinateSystem3d;
                var x=ucs.Xaxis.RotateBy(Convert.ToDouble(Cad.GetSystemVariable("SNAPANG")),ucs.Zaxis);
                var flat=new Vector3d(x.X,x.Y,0);
                OrthoRight=flat.Length>1e-8?flat.GetNormal():Right;
                using(var view=ed.GetCurrentView())Pixel=BlockFindMarkers.UnitsPerPixel(view);
                var space=(BlockTableRecord)tx.GetObject(db.CurrentSpaceId,OpenMode.ForRead);
                foreach(ObjectId id in space){
                    if(id==exclude||id.IsErased||selected?.Contains(id)==true)continue;
                    string type=id.ObjectClass.DxfName;
                    if(type!="INSERT"&&type!="MULTILEADER")continue;
                    var e=tx.GetObject(id,OpenMode.ForRead) as Entity;
                    if(e==null||!e.Visible)continue;
                    if(e is BlockReference&&e.ExtensionDictionary.IsNull)continue;
                    var layer=(LayerTableRecord)tx.GetObject(e.LayerId,OpenMode.ForRead);
                    if(layer.IsOff||layer.IsFrozen)continue;
                    if(e is BlockReference block){
                        if(!SheetRecords.Has(block,tx,SheetRecords.Index))continue;
                        var d=SheetRecords.Read<IndexData>(block,tx,SheetRecords.Index);
                        if(d?.Path==null)continue;
                        var transform=block.BlockTransform;
                        void Mark(Point3d local){
                            var point=local.TransformBy(transform);
                            Anchors.Add(point);Bends.Add(point);Ends.Add(point);
                        }
                        if(d.Kind==1||d.Kind==2){
                            Mark(Point3d.Origin);
                            continue;
                        }
                        if(d.Kind==3&&d.Path.Length>=4){
                            if(d.Position!=2)Mark(Point3d.Origin);
                            if(d.Position!=1)Mark(d.Point(1));
                            continue;
                        }
                        if(d.Kind!=0||d.Path.Length<6)continue;
                        int n=d.Path.Length/2;
                        Anchors.Add(d.Point(n-1).TransformBy(transform));
                        for(int j=0;j<n-2;j++)Anchors.Add(d.Point(j).TransformBy(transform));
                        if(Rectangle(d)&&n>=4){
                            var a=d.Point(0);var b=d.Point(1);
                            Anchors.Add((a+(b-a)*.5).TransformBy(transform));
                            Anchors.Add(new Point3d(a.X,b.Y,0).TransformBy(transform));
                            Anchors.Add(new Point3d(b.X,a.Y,0).TransformBy(transform));
                        }
                        Bends.Add(d.Point(n-2).TransformBy(transform));
                        Ends.Add(LeaderEnd(d.Point(n-2),d.Point(n-1),d.Unit).TransformBy(transform));
                    }else if(e is MLeader line&&LabelGripEdit.IsLandscapeLabel(line)&&PointLabelGrips.TryLine(line,out var i)){
                        Anchors.Add(line.GetFirstVertex(i));
                        Bends.Add(line.GetVertex(i,1));Ends.Add(ViewLabelGeometry.End(line,i));
                    }
                }
            }
        }

        internal sealed class LeaderJig:DrawJig
        {
            readonly Database db;
            readonly Transaction tx;
            readonly IndexData data;
            readonly Matrix3d matrix,inverse;
            readonly Point3d[] original;
            readonly int hot,bend;
            readonly Guides guides;
            readonly LabelGripAlignment align;
            readonly bool placing;
            readonly double span;
            readonly Point3d gripBase,headBase;
            Point3d? guide,axisGuide,tracking;
            Point3d destination;
            internal bool Valid{get;private set;}
            internal LeaderJig(Database db,Transaction tx,IndexData d,Matrix3d transform,int index,Guides guides,double span=0)
            {
                this.db=db;this.tx=tx;data=d;matrix=transform;inverse=matrix.Inverse();
                this.guides=guides;this.span=span;placing=span>0;
                original=Enumerable.Range(0,d.Path.Length/2).Select(d.Point).ToArray();
                var grips=Handles(d);
                bend=grips.Length-3;hot=index;
                var head=Rectangle(d)?grips[4]:d.Section?grips[1]:grips[0];
                gripBase=grips[hot].TransformBy(matrix);
                headBase=head.TransformBy(matrix);
                if(hot>=bend){
                    var axis=Vector3d.XAxis.TransformBy(matrix).GetNormal();
                    align=guides.Leader(hot==bend?1:2,new[]{head,grips[bend],grips[bend+1]}.Select(p=>p.TransformBy(matrix)).ToArray(),axis);
                }else align=guides.Free();
            }
            internal JigPromptPointOptions PointOptions()
            {
                string msg=hot<bend?"指定索引范围控制点，F8 切换正交":hot==bend?"指定索引折点，F8 正交，按 Shift 与起点对齐":
                    hot==bend+1?"指定文字引线末端（圆周交点），靠近其他端点竖向对齐":"指定圆心，以文字引线末端竖向对齐";
                var options=new JigPromptPointOptions("\n"+msg+"："){UserInputControls=UserInputControls.Accept3dCoordinates};
                if(hot<=bend){
                    options.BasePoint=placing&&hot==bend?headBase:gripBase;
                    options.UseBasePoint=true;
                    // The elbow needs the raw point: Shift can change the base
                    // mid-drag and a peer guide must not pull it off its axis.
                    if(hot<bend)options.UserInputControls|=UserInputControls.GovernedByOrthoMode;
                }
                return options;
            }
            protected override SamplerStatus Sampler(JigPrompts prompts)
            {
                var res=prompts.AcquirePoint(PointOptions());
                if(res.Status!=PromptStatus.OK)return SamplerStatus.Cancel;
                Update(res.Value,(Control.ModifierKeys&Keys.Shift)!=0);
                return SamplerStatus.OK;
            }
            internal (Point3d Start,Point3d? Target) Update(Point3d world,bool shift)
            {
                guide=axisGuide=tracking=null;
                var cursor=world;
                if(hot==bend+2){
                    var end=LeaderEnd(original[original.Length-2],world.TransformBy(inverse),data.Unit).TransformBy(matrix);
                    var result=align.Resolve(end,false,true);
                    world+=result.Position-end;
                    guide=result.Guide;
                }else if(hot==bend&&(shift||Convert.ToInt32(Cad.GetSystemVariable("ORTHOMODE"))!=0)){
                    var origin=shift||placing?headBase:gripBase;
                    var x=shift?guides.Right:guides.OrthoRight;
                    var y=Vector3d.ZAxis.CrossProduct(x);
                    var delta=world-origin;
                    var axis=Math.Abs(delta.DotProduct(x))>=Math.Abs(delta.DotProduct(y))?x:y;
                    var result=align.ResolveIndexBend(world,origin,axis);
                    world=result.Position;guide=result.Guide;
                    if(align.Visible(origin)&&align.Visible(world))axisGuide=origin;
                }else if(hot<bend){
                    if(Convert.ToInt32(Cad.GetSystemVariable("ORTHOMODE"))!=0){
                        var run=world-gripBase;
                        if(run.Length>1e-9)(world,guide)=align.ResolveIndexBend(world,gripBase,run.GetNormal());
                    }else (world,guide,axisGuide)=align.ResolvePoint(world);
                }else{
                    var result=align.Resolve(world,false);
                    world=result.Position;guide=result.Guide;
                }
                destination=world;
                var local=world.TransformBy(inverse);
                if(placing&&hot==bend){
                    double mid=Rectangle(data)?(original[0].X+original[1].X)/2:original[0].X;
                    original[original.Length-1]=new Point3d(local.X+(local.X<mid?-span:span),local.Y,0);
                }
                Valid=Adjust(data,original,hot,local);
                if(Valid&&hot>bend){
                    int n=data.Path.Length/2;
                    destination=LeaderEnd(data.Point(n-2),data.Point(n-1),data.Unit).TransformBy(matrix);
                    if(guide.HasValue&&(!align.Visible(destination)||Math.Abs((guide.Value-destination).DotProduct(guides.Right))>1e-6))guide=null;
                    // Extend the guide to the pointer when the horizontal landing
                    // lies between it and the matching edge of another ring.
                    if(hot==bend+1&&guide.HasValue){
                        var up=Vector3d.ZAxis.CrossProduct(guides.Right);
                        var offset=(cursor-destination).DotProduct(up);
                        var toPeer=(guide.Value-destination).DotProduct(up);
                        var projected=destination+up*offset;
                        if(align.Visible(projected)){
                            if(offset*toPeer<=0)tracking=projected;
                            else if(Math.Abs(offset)>Math.Abs(toPeer))tracking=projected;
                        }
                    }
                }
                return (destination,guide);
            }
            protected override bool WorldDraw(WorldDraw draw)
            {
                if(!Valid)return true;
                foreach(var e in Geometry(db,tx,data))using(e){
                    e.TransformBy(matrix);draw.Geometry.Draw(e);
                }
                if(axisGuide.HasValue)DrawGuide(draw,axisGuide.Value);
                if(guide.HasValue){
                    if(tracking.HasValue&&(tracking.Value-destination).DotProduct(guide.Value-destination)>0)
                        DrawGuide(draw,tracking.Value);
                    else{
                        DrawGuide(draw,guide.Value);
                        if(tracking.HasValue)DrawGuide(draw,tracking.Value);
                    }
                }
                return true;
            }
            void DrawGuide(WorldDraw draw,Point3d target)=>GuidePointJig.Dash(draw,destination,target,align.Pixel);
        }
        internal static void Drag(Editor ed,LeaderJig jig)
        {
            if(ed.Drag(jig).Status!=PromptStatus.OK)throw new OperationCanceledException();
            if(!jig.Valid)throw new InvalidOperationException("范围不能退化，折点须在圆标以外。");
        }
    }

    internal sealed class IndexGrips:GripOverrule
    {
        static IndexGrips active;
        static RXClass Blocks=>RXObject.GetClass(typeof(BlockReference));
        static ObjectId pending;
        static int hot;
        internal static void Register()
        {
            if(active!=null)return;
            active=new IndexGrips();
            active.SetExtensionDictionaryEntryFilter(SheetRecords.Index);
            AddOverrule(Blocks,active,false);Overruling=true;
        }
        internal static void Unregister()
        {
            if(active==null)return;
            RemoveOverrule(Blocks,active);active.Dispose();active=null;pending=ObjectId.Null;
        }
        sealed class Grip:GripData
        {
            readonly int index;
            internal Grip(int i,Point3d p){index=i;GripPoint=p;TriggerGrip=true;}
            public override ReturnValue OnHotGrip(ObjectId id,Context flags)
            {
                var doc=Cad.DocumentManager.MdiActiveDocument;
                if(id.IsNull||doc==null||doc.Database!=id.Database)return ReturnValue.Failure;
                pending=id;hot=index;
                doc.SendStringToExecute("LANDCAD_INDEXGRIP\n",false,false,false);
                return ReturnValue.GripHotToWarm;
            }
        }
        internal static Point3d[] Points(Entity entity)
        {
            if(!(entity is BlockReference b)||b.Database==null)return Array.Empty<Point3d>();
            try{
                using(var tx=b.Database.TransactionManager.StartOpenCloseTransaction()){
                    var d=SheetRecords.Read<IndexData>(b,tx,SheetRecords.Index);
                    return IndexSymbol.Handles(d).Select(p=>p.TransformBy(b.BlockTransform)).ToArray();
                }
            }catch(System.Exception e){System.Diagnostics.Trace.WriteLine(e.Message);return Array.Empty<Point3d>();}
        }
        public override void GetGripPoints(Entity entity,GripDataCollection grips,double viewSize,int gripSize,Vector3d viewDirection,GetGripPointsFlags flags)
        {
            var points=Points(entity);
            if(points.Length==0){base.GetGripPoints(entity,grips,viewSize,gripSize,viewDirection,flags);return;}
            for(int i=0;i<points.Length;i++)grips.Add(new Grip(i,points[i]));
        }
        public override void GetGripPoints(Entity entity,Point3dCollection grips,IntegerCollection modes,IntegerCollection ids)
        {
            var points=Points(entity);
            if(points.Length==0){base.GetGripPoints(entity,grips,modes,ids);return;}
            foreach(var p in points)grips.Add(p);
        }
        public override void MoveGripPointsAt(Entity entity,IntegerCollection indices,Vector3d delta)
        {
            var tx=entity.Database?.TransactionManager.TopTransaction;
            if(tx==null||entity.ObjectId.IsNull||!entity.IsWriteEnabled)return;
            var block=(BlockReference)entity;
            var data=SheetRecords.Read<IndexData>(entity,tx,SheetRecords.Index);
            var grips=IndexSymbol.Handles(data);
            if(grips.Length==0){base.MoveGripPointsAt(entity,indices,delta);return;}
            if(indices.Count==grips.Length){block.Position+=delta;return;}
            var local=delta.TransformBy(block.BlockTransform.Inverse());
            foreach(int i in indices){
                if(i<0||i>=grips.Length)return;
                var points=Enumerable.Range(0,data.Path.Length/2).Select(data.Point).ToArray();
                if(data.Kind==0){
                    if(!IndexSymbol.Adjust(data,points,i,grips[i]+local))return;
                }else{
                    if(!IndexSymbol.AdjustMark(data,points,i,grips[i]+local,out var shift))return;
                    block.Position+=shift.TransformBy(block.BlockTransform);
                }
            }
            IndexSymbol.Put(block.Database,tx,data,block.Position,block);
        }
        internal static void Edit(Document doc,Database db,Editor ed)
        {
            var id=pending;pending=ObjectId.Null;
            if(id.IsNull||!id.IsValid||id.IsErased||id.Database!=db)return;
            using(var tx=db.TransactionManager.StartTransaction()){
                var block=(BlockReference)tx.GetObject(id,OpenMode.ForRead);
                if(Drawing.IsLocked(block,tx))return;
                var d=SheetRecords.Read<IndexData>(block,tx,SheetRecords.Index);
                if(hot<0||hot>=IndexSymbol.Handles(d).Length)return;
                var guides=new IndexSymbol.Guides(ed,db,tx,id);
                var at=block.Position;
                if(d.Kind==0)IndexSymbol.Drag(ed,new IndexSymbol.LeaderJig(db,tx,d,block.BlockTransform,hot,guides));
                else{
                    var matrix=block.BlockTransform;
                    var inverse=matrix.Inverse();
                    var path=Enumerable.Range(0,d.Path.Length/2).Select(d.Point).ToArray();
                    bool Move(Point3d world,out Vector3d translation){
                        var valid=IndexSymbol.AdjustMark(d,path,hot,world.TransformBy(inverse),out var shift);
                        translation=shift.TransformBy(matrix);
                        return valid;
                    }
                    void Show(WorldDraw draw,Point3d world){
                        if(!Move(world,out var shift))return;
                        var current=Matrix3d.Displacement(shift)*matrix;
                        foreach(var e in IndexSymbol.Geometry(db,tx,d))using(e){
                            e.TransformBy(current);
                            draw.Geometry.Draw(e);
                        }
                    }
                    bool direction=d.Kind==2&&hot==1;
                    string prompt=direction?"指定立面方向":d.Kind==3?"指定剖切端点":"指定圆心";
                    var from=direction?block.Position:IndexSymbol.Handles(d)[hot].TransformBy(matrix);
                    var point=new GuidePointJig(prompt+"，F8 切换正交：",guides.Free(),Show,orthoBase:from).Pick(ed);
                    if(!Move(point.Value,out var offset))return;
                    at+=offset;
                }
                IndexSymbol.Put(db,tx,d,at,block);
                block.RecordGraphicsModified(true);
                tx.Commit();
            }
        }
    }

    public sealed partial class Commands
    {
        [CommandMethod("LANDCAD_INDEXGRIP")]public void EditIndexGrip()=>Run(IndexGrips.Edit,false);
    }
}
