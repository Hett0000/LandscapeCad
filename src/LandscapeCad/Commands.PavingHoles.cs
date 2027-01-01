using System;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;

namespace CadPlugins.LandscapeCad
{
    public sealed partial class Commands
    {
        [CommandMethod("LANDCAD_ADDHOLE",CommandFlags.Modal)]
        public void AddPavingHole() => Run((doc,db,ed)=>EditHoles(db,ed,false),modelOnly:false);

        [CommandMethod("LANDCAD_PATCHHOLE",CommandFlags.Modal)]
        public void PatchPavingHole() => Run((doc,db,ed)=>EditHoles(db,ed,true),modelOnly:false);

        private static void EditHoles(Database db,Editor ed,bool patch)
        {
            ObjectId target;
            while(true)
            {
                target=Pick(ed,"请选择填充图案：",true,typeof(BlockReference),typeof(Hatch));
                if(target.IsNull) return;
                try
                {
                    using(var tx=db.TransactionManager.StartOpenCloseTransaction())
                    {
                        var fill=new PavingHoles(db,tx,target,patch);
                        if(patch && fill.Count==0)
                        {
                            ed.WriteMessage("\n此填充没有可修补的洞。");
                            return;
                        }
                    }
                    break;
                }
                catch(InvalidOperationException ex) {ed.WriteMessage("\n"+ex.Message);}
            }

            var selection=new PromptSelectionOptions {
                SingleOnly=true,RejectObjectsFromNonCurrentSpace=true,
                MessageForAdding="\n请选择加洞的边界实体："
            };
            var filter=new SelectionFilter(new[]{new TypedValue((int)DxfCode.Start,
                "LWPOLYLINE,POLYLINE,CIRCLE,ELLIPSE,SPLINE")});
            while(true)
            {
                ObjectId[] ids=null;
                Point3d hit=Point3d.Origin;
                if(patch)
                {
                    var result=WithoutPointSnapping(()=>ed.GetPoint(new PromptPointOptions(
                        "\n请点取需要修补的洞内部，空格结束："){AllowNone=true}));
                    if(result.Status!=PromptStatus.OK) return;
                    hit=result.Value.TransformBy(ed.CurrentUserCoordinateSystem);
                }
                else
                {
                    var result=ed.GetSelection(selection,filter);
                    if(result.Status!=PromptStatus.OK) return;
                    ids=result.Value.GetObjectIds().Distinct().ToArray();
                }

                // Each click/window is committed before the next prompt. Cancelling
                // the next prompt must not undo the last accepted selection.
                try
                {
                    int added=0,removed=0,skipped=0;
                    using(var tx=db.TransactionManager.StartTransaction())
                    {
                        var fill=new PavingHoles(db,tx,target,patch);
                        if(patch)
                        {
                            if(!fill.Patch(hit))
                            {
                                ed.WriteMessage("\n该点不在所选填充的洞内。");
                                continue;
                            }
                            removed++;
                        }
                        else
                        {
                            foreach(var id in ids)
                            {
                                int change=fill.Toggle(id);
                                if(change>0) added++;
                                else if(change<0) removed++;
                                else skipped++;
                            }
                        }
                        if(added+removed>0) fill.Apply();
                        tx.Commit();
                    }
                    if(added+removed>0) ed.UpdateScreen();
                    if(patch) ed.WriteMessage("\n已补洞。");
                    else
                    {
                        ed.WriteMessage("\n已加洞 {0} 处，取消开洞 {1} 处。",added,removed);
                        if(skipped>0) ed.WriteMessage(" 跳过 {0} 个重复、无效、越界或相交的边界。",skipped);
                    }
                }
                catch(System.Exception ex) when(ex is InvalidOperationException || ex is Autodesk.AutoCAD.Runtime.Exception)
                {
                    ed.WriteMessage("\n本次未修改填充："+ex.Message);
                }
            }
        }
    }
}
