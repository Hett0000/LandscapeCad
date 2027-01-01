using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using CadApp = Autodesk.AutoCAD.ApplicationServices.Core.Application;
using WorldDraw = Autodesk.AutoCAD.GraphicsInterface.WorldDraw;

namespace CadPlugins.LandscapeCad
{
    internal sealed class PavingGrips : GripOverrule
    {
        private static PavingGrips active;
        private readonly HashSet<ObjectId> displayed = new HashSet<ObjectId>();
        private static ObjectId pending;
        private static int index;
        private static RXClass BlockClass => RXObject.GetClass(typeof(BlockReference));

        internal static void Register()
        {
            if (active!=null) return;
            active=new PavingGrips();
            active.SetXDataFilter(PavingModule.AppName);
            AddOverrule(BlockClass,active,false);
            Overruling=true;
        }

        internal static void Unregister()
        {
            if (active==null) return;
            RemoveOverrule(BlockClass,active);
            active.Dispose();
            active=null;
            pending=ObjectId.Null;
        }

        internal static void Forget(Database db)
        {
            active?.displayed.RemoveWhere(id=>!id.IsValid || id.Database==db);
            if (!pending.IsNull && (!pending.IsValid || pending.Database==db)) pending=ObjectId.Null;
        }

        private class HandleGrip : GripData
        {
            internal readonly int Number;
            internal HandleGrip(int number,Point3d point)
            {
                Number=number;
                GripPoint=point;
                TriggerGrip=true;
            }
            public override ReturnValue OnHotGrip(ObjectId entityId,Context contextFlags)
            {
                var doc=CadApp.DocumentManager.MdiActiveDocument;
                if (entityId.IsNull || doc==null || entityId.Database!=doc.Database) return ReturnValue.Failure;
                try
                {
                    pending=entityId;
                    index=Number;
                    doc.SendStringToExecute("LANDCAD_PAVEGRIP\n",false,false,false);
                    return ReturnValue.GripHotToWarm;
                }
                catch (Autodesk.AutoCAD.Runtime.Exception) { pending=ObjectId.Null; return ReturnValue.Failure; }
            }
        }

        // AutoCAD 2023 supplies (0,0,0) even for an idle grip. Only the drag
        // image has a separate position from the segment midpoint.
        internal static Point3d MidpointCenter(Point3d point,GripData.DrawType type,Point3d? image) =>
            type==GripData.DrawType.DragImageGrip && image.HasValue ? image.Value : point;

        // Keep the stock vertex grip intact. Only midpoints own a custom draw callback.
        private sealed class MidGrip : HandleGrip
        {
            private readonly Vector3d tangent;
            internal MidGrip(int number,Point3d point,Vector3d direction) : base(number,point)
            {
                tangent=direction;
            }

            public override bool WorldDraw(WorldDraw draw,ObjectId entityId,DrawType drawType,Point3d? imageGripPoint,double gripSize)
            {
                if(tangent.Length<1e-10 || !(gripSize>0)) return false;
                var center=MidpointCenter(GripPoint,drawType,imageGripPoint);
                var axis=tangent.GetNormal();
                var u=axis*(1.5*gripSize);
                var v=Vector3d.ZAxis.CrossProduct(axis)*(.375*gripSize);
                var traits=draw.SubEntityTraits;
                var old=traits.FillType;
                try
                {
                    traits.FillType=Autodesk.AutoCAD.GraphicsInterface.FillType.FillAlways;
                    draw.Geometry.Polygon(new Point3dCollection(new[]{center-u-v,center+u-v,center+u+v,center-u+v}));
                }
                finally {traits.FillType=old;}
                return true;
            }

        }

        private static double[][] Paths(DrawingItem item) =>
            item.LineDesign!=null ? new[]{item.LineDesign.Path} :
            item.Border!=null ? new[]{item.Border.Path} : item.PavingLoops;

        internal static Point3d[] Positions(BlockReference block,DrawingItem item,List<Vector3d> directions=null)
        {
            var points=new List<Point3d>();
            var transform=block.BlockTransform;
            foreach (var loop in Paths(item))
            using (var poly=PavingGeometry.Outline(loop))
            {
                poly.Closed=item.LineDesign?.Closed??item.Border?.Closed??true;
                for (int i=0;i<poly.NumberOfVertices;i++)
                {
                    points.Add(poly.GetPoint3dAt(i).TransformBy(transform));
                    directions?.Add(new Vector3d());
                    if(!poly.Closed && i==poly.NumberOfVertices-1) break;
                    points.Add(poly.GetPointAtParameter(i+.5).TransformBy(transform));
                    directions?.Add(poly.GetFirstDerivative(i+.5).TransformBy(transform));
                }
            }
            return points.ToArray();
        }

        private static Point3d[] Points(Entity entity,List<Vector3d> directions=null)
        {
            if (entity.Database==null) return Array.Empty<Point3d>();
            try
            {
                using (var tx=entity.Database.TransactionManager.StartOpenCloseTransaction())
                {
                    var item=Drawing.GripRecord(entity,tx);
                    if (item!=null) return Positions((BlockReference)entity,item,directions);
                }
            }
            catch (System.Exception ex) { System.Diagnostics.Trace.WriteLine(ex.Message); }
            return Array.Empty<Point3d>();
        }

        public override void GetGripPoints(Entity entity,GripDataCollection grips,double viewSize,int gripSize,
            Vector3d viewDirection,GetGripPointsFlags flags)
        {
            var directions=new List<Vector3d>();
            var points=Points(entity,directions);
            if (points.Length==0) { base.GetGripPoints(entity,grips,viewSize,gripSize,viewDirection,flags); return; }
            if (!entity.ObjectId.IsNull && !displayed.Add(entity.ObjectId)) return;
            for (int i=0;i<points.Length;i++)
                grips.Add(i%2==0 ? new HandleGrip(i,points[i]) : new MidGrip(i,points[i],directions[i]));
        }

        public override void OnGripStatusChanged(Entity entity,GripStatus status)
        {
            if (status==GripStatus.GripsToBeDeleted) displayed.Remove(entity.ObjectId);
            base.OnGripStatusChanged(entity,status);
        }

        public override void GetGripPoints(Entity entity,Point3dCollection points,IntegerCollection modes,IntegerCollection geometryIds)
        {
            foreach (var p in Points(entity)) points.Add(p);
        }

        internal static double[][] Stretch(double[][] source,IEnumerable<int> indices,Vector3d delta)
        {
            var selection=new HashSet<int>(indices);
            var result=new List<double[]>();
            int first=0;
            foreach (var loop in source)
            {
                var moved=(double[])loop.Clone();
                int n=loop.Length/3;
                for(int i=0;i<n;i++)
                {
                    // A corner is shared by the two segments. Move it only once.
                    int vertex=first+2*i;
                    if (!selection.Contains(vertex) && !selection.Contains(vertex+1) &&
                        !selection.Contains(first+2*((i+n-1)%n)+1)) continue;
                    moved[3*i]+=delta.X;
                    moved[3*i+1]+=delta.Y;
                }
                result.Add(moved);
                first+=n*2;
            }
            return result.ToArray();
        }

        internal static void Commit(BlockReference block,Transaction tx,ProjectSettings settings,DrawingItem item,
            IEnumerable<int> indices,Vector3d worldDelta)
        {
            var delta=worldDelta.TransformBy(block.BlockTransform.Inverse());
            if(item.LineDesign!=null)
                item.LineDesign.Path=item.LineDesign.Stretch(indices,delta);
            else if(item.Border!=null)
                item.Border.Path=Stretch(new[]{item.Border.Path},indices,delta)[0];
            else
            {
                item.PavingLoops=Stretch(item.PavingLoops,indices,delta);
                using (PavingGeometry.Net(item.PavingLoops)) { }
            }
            PavingModule.Rebuild(block,tx,settings,item);
        }

        private static void Move(Entity entity,IEnumerable<int> indices,Vector3d offset)
        {
            if (entity.ObjectId.IsNull || entity.Database==null || !entity.IsWriteEnabled) return;
            var tx=entity.Database.TransactionManager.TopTransaction;
            if (tx==null) return;
            var item=Drawing.GripRecord(entity,tx);
            if (item==null) return;
            Commit((BlockReference)entity,tx,Drawing.ReadSettings(entity.Database,tx),item,indices,offset);
        }

        public override void MoveGripPointsAt(Entity entity,IntegerCollection indices,Vector3d offset) =>
            Move(entity,indices.Cast<int>(),offset);

        public override void MoveGripPointsAt(Entity entity,GripDataCollection grips,Vector3d offset,MoveGripPointsFlags flags) =>
            Move(entity,grips.OfType<HandleGrip>().Select(g=>g.Number),offset);

        public override void GetStretchPoints(Entity entity,Point3dCollection points)
        {
            // STRETCH operates on vertices. The extra edge grips are for direct editing.
            var corners=Points(entity);
            for(int i=0;i<corners.Length;i+=2) points.Add(corners[i]);
        }

        public override void MoveStretchPointsAt(Entity entity,IntegerCollection indices,Vector3d offset)
        {
            if (indices.Count==0 || offset.Length<1e-10) return;
            var block=(BlockReference)entity;
            var db=block.BlockTableRecord.Database;
            if (db==null || block.ObjectId.IsNull) return;
            using (var tx=db.TransactionManager.StartTransaction())
            {
                var item=Drawing.GripRecord(block,tx);
                if (item==null) return;
                Commit(block,tx,Drawing.ReadSettings(db,tx),item,indices.Cast<int>().Select(i=>2*i),offset);
                tx.Commit();
            }
        }

        internal static void Edit(Document doc,Database db,Editor ed)
        {
            var id=pending;
            int hot=index;
            pending=ObjectId.Null;
            if (id.IsNull || !id.IsValid || id.IsErased || id.Database!=db) return;
            using (var tx=db.TransactionManager.StartTransaction())
            {
                var block=(BlockReference)tx.GetObject(id,OpenMode.ForRead);
                var item=Drawing.GripRecord(block,tx);
                if (item==null || Drawing.IsLocked(block,tx)) return;
                var positions=Positions(block,item);
                if(hot<0 || hot>=positions.Length) return;
                var start=positions[hot];
                var jig=new BoundaryJig(block.BlockTransform,item,hot,start);
                PromptStatus status;
                if(item.LineDesign!=null) CadApp.PreTranslateMessage+=jig.BeforeKey;
                try {status=ed.Drag(jig).Status;}
                finally {if(item.LineDesign!=null) CadApp.PreTranslateMessage-=jig.BeforeKey;}
                var settings=Drawing.ReadSettings(db,tx);
                if(item.LineDesign!=null && jig.Option!=null)
                {
                    var design=item.LineDesign;
                    Point3d PickLocal(string prompt)
                    {
                        var reply=ed.GetPoint(prompt);
                        if(reply.Status!=PromptStatus.OK) throw new OperationCanceledException();
                        return reply.Value.TransformBy(ed.CurrentUserCoordinateSystem).TransformBy(block.BlockTransform.Inverse());
                    }
                    switch(jig.Option)
                    {
                        case "D": design.Path=design.ChangeVertex(hot,null); break;
                        case "A": design.Path=design.ChangeVertex(hot,PickLocal("\n指定新增顶点："));break;
                        case "S":
                            if(design.Path[3*(hot/2)+2]!=0) design.Path[3*(hot/2)+2]=0;
                            else design.Path=design.Through(hot/2,PickLocal("\n指定圆弧经过的点："));
                            break;
                        default:return;
                    }
                    PavingModule.Rebuild(block,tx,settings,item);
                }
                else if(item.LineDesign!=null && jig.Mode!=0)
                {
                    if(status!=PromptStatus.OK || jig.Preview==null) return;
                    item.LineDesign.Path=jig.Preview;
                    PavingModule.Rebuild(block,tx,settings,item);
                }
                else
                {
                    if(status!=PromptStatus.OK || jig.Delta.Length<1e-9) return;
                    Commit(block,tx,settings,item,new[]{hot},jig.Delta);
                }
                tx.Commit();
            }
            ed.SetImpliedSelection(new[]{id});
        }

        private sealed class BoundaryJig : DrawJig
        {
            private readonly Matrix3d transform;
            private readonly double[][] loops;
            private readonly int grip;
            private readonly Point3d start;
            internal Vector3d Delta;
            private readonly bool closed;
            private readonly LinePatternDesign design;
            private readonly LinePattern tile;
            private Point3d[][] artwork;
            private double[] moved;
            internal string Option;
            internal int Mode {get;private set;}
            internal double[] Preview=>moved;
            private bool changed;
            internal void BeforeKey(object sender,PreTranslateMessageEventArgs e)
            {
                if(e.Message.message!=0x100) return;
                var key=e.Message.wParam.ToInt32();
                if((key!=17 && key!=162 && key!=163) ||
                    (e.Message.lParam.ToInt64() & 0x40000000)!=0) return;
                int next=design.NextMode(grip,Mode);
                if(next==Mode) return;
                Mode=next;
                changed=true;
                var text=Mode==0 ? "拉伸" : Mode==1 ? "添加顶点" : Mode==2 ? "转换为圆弧" :
                    Mode==3 ? "拉直" : "删除顶点";
                CadApp.DocumentManager.MdiActiveDocument.Editor.WriteMessage("\n"+text+" · Ctrl 切换，点选确认。");
            }
            internal BoundaryJig(Matrix3d transform,DrawingItem item,int grip,Point3d start)
            {
                design=item.LineDesign;
                tile=design?.Tile();
                closed=item.LineDesign?.Closed??item.Border?.Closed??true;
                this.transform=transform; loops=Paths(item); this.grip=grip; this.start=start;
            }

            protected override SamplerStatus Sampler(JigPrompts prompts)
            {
                var options=new JigPromptPointOptions(grip%2==0 ? "\n指定边界角点位置：" : "\n指定边中点位置：")
                    { UseBasePoint=true, BasePoint=start, UserInputControls=UserInputControls.Accept3dCoordinates };
                if(design!=null)
                {
                    options.UserInputControls|=UserInputControls.GovernedByOrthoMode;
                    if(grip%2==0)
                    {
                        options.Message="\n指定基线顶点位置，Ctrl 切换或";
                        if(design.Path.Length>6) options.Keywords.Add("D","D","删除顶点(D)");
                        else options.Message="\n指定基线顶点位置：";
                    }
                    else
                    {
                        bool arc=design.Path[3*(grip/2)+2]!=0;
                        options.Message=arc ? "\n指定弧中点位置，Ctrl 切换或" : "\n指定线段中点位置，Ctrl 切换或";
                        options.Keywords.Add("A","A","添加顶点(A)");
                        options.Keywords.Add("S","S",arc ? "转为直线(S)" : "转为圆弧(S)");
                    }
                }
                var p=prompts.AcquirePoint(options);
                if(p.Status==PromptStatus.Keyword) Option=p.StringResult;
                if (p.Status!=PromptStatus.OK) return SamplerStatus.Cancel;
                var delta=p.Value-start;
                if (!changed && delta==Delta) return SamplerStatus.NoChange;
                changed=false;
                Delta=delta;
                if(design!=null)
                {
                    moved=null;
                    artwork=null;
                    try
                    {
                        moved=design.EditGrip(grip,Mode,start.TransformBy(transform.Inverse()),Delta.TransformBy(transform.Inverse()));
                        using(var path=design.RenderPath(moved))
                            artwork=tile.Along(path,design.Width,design.Side,3000)
                                .Select(line=>line.Select(pt=>pt.TransformBy(transform)).ToArray()).ToArray();
                    }
                    catch(InvalidOperationException) {}
                    catch(Autodesk.AutoCAD.Runtime.Exception) {}
                }
                return SamplerStatus.OK;
            }

            protected override bool WorldDraw(WorldDraw draw)
            {
                if(artwork!=null)
                {
                    draw.SubEntityTraits.Color=7;
                    foreach(var line in artwork)
                        using(var pts=new Point3dCollection(line)) draw.Geometry.Polyline(pts,Vector3d.ZAxis,IntPtr.Zero);
                }
                var paths=design==null ? Stretch(loops,new[]{grip},Delta.TransformBy(transform.Inverse())) : new[]{moved??design.Path};
                foreach (var loop in paths)
                using (var contour=PavingGeometry.Outline(loop))
                {
                    contour.Closed=closed;
                    contour.TransformBy(transform);
                    contour.ColorIndex=4;
                    draw.Geometry.Draw(contour);
                }
                return true;
            }
        }
    }

    public sealed partial class Commands
    {
        [CommandMethod("LANDCAD_PAVEGRIP",CommandFlags.Modal|CommandFlags.Redraw|CommandFlags.NoHistory)]
        public void EditPavingGrip() => Run(PavingGrips.Edit,modelOnly:false);

        [CommandMethod("LANDCAD_PAVEBASE",CommandFlags.Modal)]
        public void EditPavingOrigin() => Run((doc,db,ed)=>
        {
            var id=PointScheduleDoubleClick.Take(doc,true);
            var picked=PointScheduleDoubleClick.PavingPicked;
            var tolerance=PointScheduleDoubleClick.PavingTolerance;
            if(id.IsNull)
            {
                var selection=ed.GetEntity("\n选择铺装模块或波打线的编辑位置：");
                if(selection.Status!=PromptStatus.OK) throw new OperationCanceledException();
                id=selection.ObjectId;
                picked=selection.PickedPoint.TransformBy(ed.CurrentUserCoordinateSystem);
                using(var view=ed.GetCurrentView()) tolerance=BlockFindMarkers.UnitsPerPixel(view)*5;
            }
            using (var tx=db.TransactionManager.StartTransaction())
            {
                var block=tx.GetObject(id,OpenMode.ForRead) as BlockReference;
                if (block==null || block.OwnerId!=db.CurrentSpaceId || Drawing.IsLocked(block,tx) ||
                    !PavingModule.Tagged(block)) throw new InvalidOperationException("请选择未锁定的超级填充模块。");
                var item=Drawing.GripRecord(block,tx);
                if (item==null) throw new InvalidOperationException("该模块没有可用的铺装数据。");
                if(item.LineDesign!=null || item.TrimRegions?.Length>0)
                {
                    EditModuleSettings(db,tx,ed,block,item);
                    tx.Commit();
                    return;
                }
                if(item.Border!=null)
                {
                    EditBorder(db,tx,ed,block,item,picked,tolerance);
                    tx.Commit();
                    return;
                }
                var origin=Point(ed,"指定新的填充基准点（边界保持不动）：");
                PavingModule.Rebase(block,tx,Drawing.ReadSettings(db,tx),item,origin);
                tx.Commit();
            }
        },modelOnly:false);
    }
}
