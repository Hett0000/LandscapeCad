using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;

namespace CadPlugins.LandscapeCad
{
    internal static class GridViewport
    {
        private const string Link="LS_GRID_VIEWPORT_V1";
        private const double Tolerance=1e-6;

        // Store a native soft pointer so a copied layout can translate its viewport ids.
        private static void Bind(DBText text,Transaction tx,ObjectId viewport)
        {
            text.CreateExtensionDictionary();
            var dict=(DBDictionary)tx.GetObject(text.ExtensionDictionary,OpenMode.ForWrite);
            var record=new Xrecord{XlateReferences=true};
            dict.SetAt(Link,record);
            tx.AddNewlyCreatedDBObject(record,true);
            using(var buffer=new ResultBuffer(new TypedValue((int)DxfCode.SoftPointerId,viewport)))
                record.Data=buffer;
        }

        internal static List<DBText> Existing(Transaction tx,BlockTableRecord space,ObjectId viewport)
        {
            var found=new List<DBText>();
            var type=RXObject.GetClass(typeof(DBText));
            foreach(ObjectId id in space){
                if(id.ObjectClass!=type)continue;
                var text=(DBText)tx.GetObject(id,OpenMode.ForRead);
                if(text.ExtensionDictionary.IsNull)continue;
                var dict=(DBDictionary)tx.GetObject(text.ExtensionDictionary,OpenMode.ForRead);
                if(!dict.Contains(Link))continue;
                var record=(Xrecord)tx.GetObject(dict.GetAt(Link),OpenMode.ForRead);
                using(var data=record.Data)
                    if(data?.AsArray().FirstOrDefault().Value is ObjectId target && target==viewport)found.Add(text);
            }
            return found;
        }

        private struct Edge
        {
            internal Point2d A,B;
            internal bool Bottom;

            internal bool Intersection(Point3d from,Point3d to,out Point3d hit)
            {
                hit=Point3d.Origin;
                double dx=to.X-from.X,dy=to.Y-from.Y,ex=B.X-A.X,ey=B.Y-A.Y;
                double cross=dx*ey-dy*ex;
                if(Math.Abs(cross)<1e-12*(1+Math.Sqrt((dx*dx+dy*dy)*(ex*ex+ey*ey))))return false;
                double x=A.X-from.X,y=A.Y-from.Y;
                double t=(x*ey-y*ex)/cross,u=(x*dy-y*dx)/cross;
                if(t< -1e-8||t>1+1e-8||u< -1e-8||u>1+1e-8)return false;
                hit=new Point3d(A.X+u*ex,A.Y+u*ey,0);
                return true;
            }
        }

        private static IEnumerable<Edge> Edges(Viewport view,Transaction tx)
        {
            if(!view.NonRectClipOn){
                var c=view.CenterPoint;
                double x=c.X-view.Width/2,y=c.Y-view.Height/2;
                yield return new Edge{A=new Point2d(x,y),B=new Point2d(x+view.Width,y),Bottom=true};
                yield return new Edge{A=new Point2d(x,y),B=new Point2d(x,y+view.Height)};
                yield break;
            }
            var curve=tx.GetObject(view.NonRectClipEntityId,OpenMode.ForRead) as Curve;
            if(curve==null||!curve.Closed)throw new InvalidOperationException("无法读取该视口的裁剪边界。");
            var ring=PavingClip.Samples(curve,Matrix3d.Identity);
            bool ccw=NetTopologySuite.Algorithm.Orientation.IsCCW(ring);
            for(int i=1;i<ring.Length;i++){
                var a=ring[i-1];var b=ring[i];
                double dx=(b.X-a.X)*(ccw?1:-1),dy=(b.Y-a.Y)*(ccw?1:-1);
                bool bottom=Math.Abs(dx)>=Math.Abs(dy);
                if(bottom?dx<=0:dy>=0)continue;
                yield return new Edge{A=new Point2d(a.X,a.Y),B=new Point2d(b.X,b.Y),Bottom=bottom};
            }
        }

        private static Matrix3d PaperTransform(Viewport v)
        {
            if(v.PerspectiveOn || v.CustomScale<=0 || !v.ViewDirection.IsParallelTo(Vector3d.ZAxis))
                throw new InvalidOperationException("请选择非透视的平面视口。");
            var target=v.ViewTarget;
            var center=v.ViewCenter;
            var paper=v.CenterPoint;
            // The view center is in DCS, after the world-to-view rotation.
            return Matrix3d.Displacement(new Vector3d(paper.X,paper.Y,0))*
                Matrix3d.Scaling(v.CustomScale,Point3d.Origin)*
                Matrix3d.Displacement(new Vector3d(-center.X,-center.Y,0))*
                Matrix3d.Rotation(v.TwistAngle,Vector3d.ZAxis,Point3d.Origin)*
                Matrix3d.WorldToPlane(v.ViewDirection)*Matrix3d.Displacement(-target.GetAsVector());
        }

        internal static int Annotate(Database db,Transaction tx,Viewport view,ProjectSettings settings,ObjectId style,bool update)
        {
            if(db.TileMode || view.OwnerId!=db.CurrentSpaceId || view.Number==1)
                throw new InvalidOperationException("请在当前布局选择一个浮动视口。");
            if(!view.On)throw new InvalidOperationException("视口已关闭，请打开后再标注。");
            var space=(BlockTableRecord)tx.GetObject(view.OwnerId,OpenMode.ForRead);
            var old=Existing(tx,space,view.ObjectId);
            if(update&&old.Count==0)throw new InvalidOperationException("该视口尚未标注，请先使用「网格标注」。");
            if(old.Any(t=>Drawing.IsLocked(t,tx)))throw new InvalidOperationException("已有网格标注位于锁定图层，请先解锁。");
            var layout=(Layout)tx.GetObject(space.LayoutId,OpenMode.ForRead);
            double height=settings.PaperTextHeight/(layout.PlotPaperUnits==PlotPaperUnit.Inches?25.4:1);
            var transform=PaperTransform(view);
            var edges=Edges(view,tx).ToArray();
            var hidden=new HashSet<ObjectId>(view.GetFrozenLayers().Cast<ObjectId>());
            var checkedLayers=new HashSet<ObjectId>();
            bool Visible(Entity entity){
                if(!entity.Visible)return false;
                if(checkedLayers.Add(entity.LayerId)){
                    var layer=(LayerTableRecord)tx.GetObject(entity.LayerId,OpenMode.ForRead);
                    if(layer.IsOff||layer.IsFrozen)hidden.Add(layer.ObjectId);
                }
                return !hidden.Contains(entity.LayerId);
            }
            var blockClass=RXObject.GetClass(typeof(BlockReference));
            var lineClass=RXObject.GetClass(typeof(Line));
            var occupied=new HashSet<(bool,long,long)>();
            foreach(ObjectId id in Drawing.Model(db,tx)){
                if(id.ObjectClass!=blockClass)continue;
                var block=(BlockReference)tx.GetObject(id,OpenMode.ForRead);
                if(!SheetRecords.Has(block,tx,GridDrawing.Key)||!Visible(block))continue;
                var data=SheetRecords.Read<GridData>(block,tx,GridDrawing.Key);
                double unit=data.UnitMm>0?data.UnitMm:settings.MillimetersPerUnit;
                if(unit<=0)throw new InvalidOperationException("请在绘图设置中确认旧方格网的绘图单位。");
                double step=data.MajorMm/unit;
                var toPaper=transform*block.BlockTransform;
                ObjectId layer=ObjectId.Null;
                foreach(ObjectId part in (BlockTableRecord)tx.GetObject(block.BlockTableRecord,OpenMode.ForRead)){
                    if(part.ObjectClass!=lineClass)continue;
                    var line=(Line)tx.GetObject(part,OpenMode.ForRead);
                    if(!Visible(line))continue;
                    var a=line.StartPoint;var b=line.EndPoint;
                    bool vertical=Math.Abs(b.X-a.X)<Math.Abs(b.Y-a.Y);
                    double tick=(vertical?a.X:a.Y)/step;
                    long index=(long)Math.Round(tick);
                    if(Math.Abs(tick-index)>1e-7)continue;
                    var from=a.TransformBy(toPaper);var to=b.TransformBy(toPaper);
                    foreach(var edge in edges){
                        if(!edge.Intersection(from,to,out var hit))continue;
                        if(!occupied.Add((edge.Bottom,(long)Math.Round(hit.X/Tolerance),(long)Math.Round(hit.Y/Tolerance))))continue;
                        if(layer.IsNull)layer=GridDrawing.ResolveLayer(db,tx,data.Labels.Layer,GridDrawing.Labels);
                        var text=GridDrawing.WriteLabel(db,tx,space,layer,style,data.Labels.Color,height,
                            GridDrawing.Coordinate(data,vertical,index),hit,edge.Bottom?0:-1,edge.Bottom?-1:0,edge.Bottom);
                        Bind(text,tx,view.ObjectId);
                    }
                }
            }
            if(occupied.Count==0)
                throw new InvalidOperationException("视口下边和左边均未与可见的主网格线相交，请调整视口后重试。"+
                    (old.Count==0?"":"原标注已保留，尚未更新。"));
            foreach(var text in old){
                text.UpgradeOpen();text.Erase();
            }
            return occupied.Count;
        }
    }
}
