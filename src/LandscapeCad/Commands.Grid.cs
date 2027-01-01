using System;
using System.Windows.Forms;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using CadApp=Autodesk.AutoCAD.ApplicationServices.Application;

namespace CadPlugins.LandscapeCad
{
    public sealed partial class Commands
    {
        // Keep the desktop dialog dependency out of scripted grid generation.
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private static bool ConfigureGrid(Database db,Transaction tx,GridData data)
        {
            using(var form=new GridSettingsForm(db,tx,data))
                return CadApp.ShowModalDialog(form)==DialogResult.OK;
        }

        [CommandMethod("LANDCAD_GRID",CommandFlags.Modal)]
        public void CreateGrid()=>CreateGridCore(false);

        [CommandMethod("LANDCAD_FITGRID",CommandFlags.Modal)]
        public void CreateFitGrid()=>CreateGridCore(true);

        private static void CreateGridCore(bool fit)=>Run((doc,db,ed)=>{
            var ucs=ed.CurrentUserCoordinateSystem;
            var x=ucs.CoordinateSystem3d.Xaxis;
            if(!ucs.CoordinateSystem3d.Zaxis.IsEqualTo(Vector3d.ZAxis))
                throw new InvalidOperationException("请切换至与世界 XY 平面平行、Z 轴朝上的用户坐标系。");
            var origin=Point(ed,"请指定网格原点");
            double angle=Math.Atan2(x.Y,x.X);
            var toLocal=Matrix3d.Rotation(-angle,Vector3d.ZAxis,Point3d.Origin)*Matrix3d.Displacement(-origin.GetAsVector());
            GridData data;
            using(var tx=db.TransactionManager.StartOpenCloseTransaction())data=GridData.Defaults(db,tx);
            data.MinorMm=AskNumber(ed,"请输入方格间距(mm)",2000);
            do{
                data.MajorMm=AskNumber(ed,"请输入网格间距(mm)",Math.Max(10000,data.MinorMm));
                if(data.MajorMm<data.MinorMm)ed.WriteMessage("\n网格间距不能小于方格间距。");
            }while(data.MajorMm<data.MinorMm);

            if(fit){
                data.Boundary=FitGridBoundary(db,ed,data,toLocal);
                data.DrawEnvelope=true;
            }
            else while(true){
                var prompt=new PromptPointOptions("\n请输入第一个角点或");
                prompt.Keywords.Add("Q","Q","选择闭合线(Q)");
                prompt.Keywords.Add("S","S","设置(S)");
                var answer=ed.GetPoint(prompt);
                if(answer.Status==PromptStatus.Keyword && answer.StringResult=="S"){
                    using(var tx=db.TransactionManager.StartOpenCloseTransaction())
                        ConfigureGrid(db,tx,data);
                    continue;
                }
                if(answer.Status==PromptStatus.Keyword && answer.StringResult=="Q"){
                    var selection=new PromptEntityOptions("\n请选择闭合线");
                    selection.SetRejectMessage("\n请选择闭合多段线、圆、椭圆或闭合样条曲线。");
                    selection.AddAllowedClass(typeof(Curve),false);
                    while(true){
                        var result=ed.GetEntity(selection);
                        if(result.Status!=PromptStatus.OK)throw new OperationCanceledException();
                        using(var tx=db.TransactionManager.StartOpenCloseTransaction()){
                            var curve=(Curve)tx.GetObject(result.ObjectId,OpenMode.ForRead);
                            if(!curve.Closed){ed.WriteMessage("\n线条未闭合，请重新选择。");continue;}
                            data.Boundary=GridDrawing.Region(curve,toLocal);
                            break;
                        }
                    }
                }else{
                    if(answer.Status!=PromptStatus.OK)throw new OperationCanceledException();
                    var second=ed.GetCorner("\n请指定另一角点",answer.Value);
                    if(second.Status!=PromptStatus.OK)throw new OperationCanceledException();
                    data.Boundary=GridDrawing.Rectangle(answer.Value.TransformBy(ucs).TransformBy(toLocal),
                        second.Value.TransformBy(ucs).TransformBy(toLocal));
                }
                break;
            }
            using(var tx=db.TransactionManager.StartTransaction()){
                var settings=Settings(db,tx);
                GridDrawing.Put(db,tx,data,settings,OutputTextStyle(db,tx,settings),origin,angle);
                tx.Commit();
            }
            ed.WriteMessage(fit?"\n已生成适图网格，双击网格线或坐标文字可修改。":"\n已生成方格网，双击网格线或坐标文字可修改。");
        });

        [CommandMethod("LANDCAD_GRIDLABEL",CommandFlags.Modal)]
        public void LabelGridViewport()=>GridViewportCommand(false);

        [CommandMethod("LANDCAD_UPDATEGRIDLABEL",CommandFlags.Modal)]
        public void UpdateGridViewport()=>GridViewportCommand(true);

        private static void GridViewportCommand(bool update)=>Run((doc,db,ed)=>{
            if(db.TileMode)throw new InvalidOperationException("请先切换到布局，在图纸空间选择视口。");
            if(Convert.ToInt32(Autodesk.AutoCAD.ApplicationServices.Core.Application.GetSystemVariable("CVPORT"))!=1)
                ed.SwitchToPaperSpace();
            var prompt=update?"请选择要更新网格标注的视口，空格确认：":"请选择要生成网格标注的视口，空格确认：";
            var ids=Select(ed,prompt,"VIEWPORT");
            if(ids.Length!=1)throw new InvalidOperationException("请一次选择一个布局视口。");
            using(var tx=db.TransactionManager.StartTransaction()){
                var viewport=(Viewport)tx.GetObject(ids[0],OpenMode.ForRead);
                var settings=Settings(db,tx,false);
                int count=GridViewport.Annotate(db,tx,viewport,settings,OutputTextStyle(db,tx,settings),update);
                tx.Commit();
                ed.WriteMessage(update?"\n已更新所选视口的 {0} 个网格标注。":"\n已在所选视口生成 {0} 个网格标注。",count);
            }
        },false);

        [CommandMethod("LANDCAD_GRIDEDIT",CommandFlags.Modal)]
        public void EditGrid()=>Run((doc,db,ed)=>{
            var id=PointScheduleDoubleClick.TakeGrid(doc);
            if(id.IsNull)id=Pick(ed,"请选择方格网",false,typeof(BlockReference));
            using(var tx=db.TransactionManager.StartTransaction()){
                var block=tx.GetObject(id,OpenMode.ForRead) as BlockReference;
                var data=block==null?null:SheetRecords.Read<GridData>(block,tx,GridDrawing.Key);
                if(data==null || Drawing.IsLocked(block,tx))throw new InvalidOperationException("请选择未锁定的方格网。");
                if(!ConfigureGrid(db,tx,data))return;
                var settings=Settings(db,tx);
                GridDrawing.Put(db,tx,data,settings,OutputTextStyle(db,tx,settings),block.Position,block.Rotation,block);
                tx.Commit();
            }
            ed.Regen();
        });
    }
}
