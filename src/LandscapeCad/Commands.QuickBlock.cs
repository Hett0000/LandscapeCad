using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;

namespace CadPlugins.LandscapeCad
{
    public sealed partial class Commands
    {
        [CommandMethod("BB",CommandFlags.UsePickSet)]
        [CommandMethod("LANDCAD_QUICKBLOCK",CommandFlags.UsePickSet)]
        public void QuickBlock() => Run((doc,db,ed)=>
        {
            var selection=ed.SelectImplied();
            if(selection.Status!=PromptStatus.OK)
                selection=ed.GetSelection(new PromptSelectionOptions{
                    MessageForAdding="\n请选择需要创建图块的对象：",AllowDuplicates=false});
            if(selection.Status!=PromptStatus.OK) return;
            var ids=selection.Value.GetObjectIds();
            ed.SetImpliedSelection(Array.Empty<ObjectId>());
            var ucs=ed.CurrentUserCoordinateSystem;
            using(var tr=db.TransactionManager.StartTransaction())
            {
                var insert=MakeQuickBlock(db,tr,ids,ucs,()=>
                {
                    var p=ed.GetPoint("\n无法自动计算范围，请指定图块基点：");
                    if(p.Status!=PromptStatus.OK) throw new OperationCanceledException();
                    return p.Value;
                },out int skipped);
                var name=insert.Name;
                tr.Commit();
                ed.WriteMessage("\n已创建图块 {0}，共 {1} 个对象。",name,ids.Length-skipped);
                if(skipped>0) ed.WriteMessage("已跳过 {0} 个锁层对象。",skipped);
            }
        },false);

        // BEDIT can present an editing record distinct from the normal model/layout
        // record. Only replace entities in the exact record that owns the selection.
        internal static BlockReference MakeQuickBlock(Database db,Transaction tx,IEnumerable<ObjectId> selection,
            Matrix3d ucs,Func<Point3d> manualBase,out int skipped)
        {
            skipped=0;
            var sources=new List<Entity>();
            var owner=ObjectId.Null;
            foreach(var id in selection.Distinct())
            {
                if(id.IsNull || id.IsErased || id.Database!=db || !(tx.GetObject(id,OpenMode.ForRead) is Entity entity))
                    throw new InvalidOperationException("选择集已失效，请重新选择。");
                if(Drawing.IsLocked(entity,tx)){skipped++;continue;}
                if(owner.IsNull) owner=entity.OwnerId;
                if(owner!=entity.OwnerId || entity is Viewport || entity is AttributeReference ||
                    id.ObjectClass.DxfName.StartsWith("BLOCK",StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("请在同一个编辑空间内选择普通图形，排除视口、属性引用和动态块控制对象。");
                sources.Add(entity);
            }
            if(sources.Count==0) throw new InvalidOperationException("没有可建块的对象，请检查图层是否锁定。");
            if(!(tx.GetObject(owner,OpenMode.ForRead) is BlockTableRecord space) ||
                space.IsFromExternalReference || space.IsFromOverlayReference || space.IsDependent)
                throw new InvalidOperationException("无法在该空间建块。");
            var table=(BlockTable)tx.GetObject(db.BlockTableId,OpenMode.ForWrite);
            string name;
            do
            {
                name="H_"+DateTime.Now.ToString("MMdd",System.Globalization.CultureInfo.InvariantCulture)+
                    Guid.NewGuid().ToString("N").Substring(0,4).ToUpperInvariant()+"001";
            }while(table.Has(name));
            var definition=new BlockTableRecord{Name=name,Units=db.Insunits};
            table.Add(definition);
            tx.AddNewlyCreatedDBObject(definition,true);
            var copies=new List<Entity>(sources.Count);
            var inverse=ucs.Inverse();
            bool localize=!ucs.IsEqualTo(Matrix3d.Identity);
            var extents=new Extents3d();
            bool manual=false;
            using(var ids=new ObjectIdCollection(sources.Select(e=>e.ObjectId).ToArray()))
            using(var map=new IdMapping())
            {
                db.DeepCloneObjects(ids,definition.ObjectId,map,false);
                foreach(var source in sources)
                {
                    var pair=map[source.ObjectId];
                    if(!pair.IsCloned || pair.Value.IsNull || !(tx.GetObject(pair.Value,OpenMode.ForWrite) is Entity copy)
                        || copy.OwnerId!=definition.ObjectId)
                        throw new InvalidOperationException("有对象无法复制到新块，已取消建块。");
                    copies.Add(copy);
                    if(localize) copy.TransformBy(inverse);
                    if(manual) continue;
                    if(copy is Xline || copy is Ray || copy is ProxyEntity){manual=true;continue;}
                    try{extents.AddExtents(copy.GeometricExtents);}
                    catch(Autodesk.AutoCAD.Runtime.Exception){manual=true;}
                }
            }
            var center=manual ? manualBase() : extents.MinPoint+(extents.MaxPoint-extents.MinPoint)*.5;
            var move=Matrix3d.Displacement(Point3d.Origin-center);
            foreach(var copy in copies) copy.TransformBy(move);
            var layer=((LayerTableRecord)tx.GetObject(db.Clayer,OpenMode.ForRead)).IsLocked ? sources[0].LayerId : db.Clayer;
            var reference=new BlockReference(center,definition.ObjectId);
            if(localize) reference.TransformBy(ucs);
            Drawing.AppendBlock(space,tx,reference,layer);
            if(reference.OwnerId!=owner || reference.BlockTableRecord!=definition.ObjectId)
                throw new InvalidOperationException("未能把新块插入原编辑空间。");
            // Erase last. Any failed clone, transform, insertion or erase rolls back
            // with the enclosing transaction, including the new definition.
            foreach(var source in sources) ((Entity)tx.GetObject(source.ObjectId,OpenMode.ForWrite)).Erase();
            return reference;
        }
    }
}
