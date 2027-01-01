using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using N=NetTopologySuite.Geometries;

namespace CadPlugins.LandscapeCad
{
    public sealed partial class Commands
    {
        private static double[] FitGridBoundary(Database db,Editor ed,GridData data,Matrix3d toLocal)
        {
            const string keys="[包含实体的范围线(E)/设置(S)]";
            bool within=false;
            var options=new PromptSelectionOptions{RejectObjectsFromNonCurrentSpace=true,
                MessageForAdding="\n请选择需要生成网格的实体或 "+keys+"："};
            options.SetKeywords(keys,"E S");
            options.KeywordInput+=(s,e)=>{
                if(e.Input.Equals("E",StringComparison.OrdinalIgnoreCase)){
                    within=true;
                    options.MessageForAdding="\n请选择包含实体的闭合范围线，空格确认：";
                }else{
                    using(var tx=db.TransactionManager.StartOpenCloseTransaction())ConfigureGrid(db,tx,data);
                }
                ed.WriteMessage(options.MessageForAdding);
            };
            var selection=ed.GetSelection(options);
            if(selection.Status!=PromptStatus.OK)throw new OperationCanceledException();
            using(var tx=db.TransactionManager.StartOpenCloseTransaction())
                return GridEnvelope.Build(db,tx,selection.Value.GetObjectIds(),toLocal,within);
        }
    }

    internal static class GridEnvelope
    {
        private static N.Coordinate[] Outline(Entity entity,Matrix3d local)
        {
            if(entity is Curve curve){
                if(curve is Ray||curve is Xline)return null;
                return PavingClip.Samples(curve,local);
            }
            if(!(entity.Bounds is Extents3d ext))return null;
            var a=ext.MinPoint;var b=ext.MaxPoint;
            var corners=new[]{a,new Point3d(b.X,a.Y,a.Z),b,new Point3d(a.X,b.Y,b.Z),a};
            return corners.Select(p=>p.TransformBy(local)).Select(p=>new N.Coordinate(p.X,p.Y)).ToArray();
        }

        internal static double[] Build(Database db,Transaction tx,ObjectId[] selection,Matrix3d local,bool within)
        {
            var factory=BedFaces.Factory;
            var model=Drawing.Model(db,tx);
            var selected=new HashSet<ObjectId>(selection);
            var areas=new List<N.Polygon>();
            if(within){
                foreach(var id in selected){
                    if(!(tx.GetObject(id,OpenMode.ForRead) is Curve c)||!c.Closed)continue;
                    var ring=PavingClip.Samples(c,local);
                    if(ring.Length<4)continue;
                    var polygon=factory.CreatePolygon(ring);
                    if(polygon.IsValid && polygon.Area>0)areas.Add(polygon);
                }
                if(areas.Count==0)throw new InvalidOperationException("请为包含实体的范围选择有效的闭合线。");
            }
            var points=new List<N.Coordinate>();
            var search=new N.Envelope();
            foreach(var area in areas)search.ExpandToInclude(area.EnvelopeInternal);
            var candidates=within?model.Cast<ObjectId>():selected;
            foreach(var id in candidates){
                if(within&&selected.Contains(id))continue;
                var entity=tx.GetObject(id,OpenMode.ForRead) as Entity;
                if(entity==null||entity.OwnerId!=model.ObjectId||!entity.Visible||
                    entity is BlockReference && SheetRecords.Has(entity,tx,GridDrawing.Key))continue;
                var layer=(LayerTableRecord)tx.GetObject(entity.LayerId,OpenMode.ForRead);
                if(layer.IsFrozen||layer.IsOff)continue;
                N.Coordinate[] path;
                try{
                    if(within && entity.Bounds is Extents3d bounds){
                        bounds.TransformBy(local);
                        if(!search.Intersects(new N.Envelope(bounds.MinPoint.X,bounds.MaxPoint.X,bounds.MinPoint.Y,bounds.MaxPoint.Y)))continue;
                    }
                    path=Outline(entity,local);
                }
                catch(Autodesk.AutoCAD.Runtime.Exception){continue;}
                if(path==null||path.Length==0)continue;
                if(within){
                    var shape=path.Length==1||path.All(c=>c.Equals2D(path[0]))
                        ?(N.Geometry)factory.CreatePoint(path[0]):factory.CreateLineString(path);
                    if(!areas.Any(area=>area.EnvelopeInternal.Covers(shape.EnvelopeInternal)&&area.Covers(shape)))continue;
                }
                points.AddRange(path);
            }
            if(points.Count<3||!(new NetTopologySuite.Algorithm.ConvexHull(points.ToArray(),factory).GetConvexHull() is N.Polygon hull))
                throw new InvalidOperationException(within?"范围内未找到能围成面积的实体。":"所选实体无法形成外包轮廓，请重新选择。");
            return hull.ExteriorRing.Coordinates.SelectMany(c=>new[]{c.X,c.Y}).ToArray();
        }
    }
}
