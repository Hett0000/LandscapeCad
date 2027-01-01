using System;
using System.Collections.Generic;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;

namespace CadPlugins.LandscapeCad
{
    public sealed partial class Commands
    {
        private static void PlaceLoft(Database db,Editor ed,ProjectSettings settings,PavingForm form,List<DrawingItem> materials)
        {
            var item=form.Result;
            using(var tx=db.TransactionManager.StartTransaction())
            {
                var model=Drawing.CurrentSpace(db,tx);
                var layer=PavingLayer(db,tx,settings,form,materials);
                double area=ReadLoft(db,ed,tx,model,settings,item,layer,form.DefaultWidth);
                tx.Commit();
                ed.WriteMessage("\n已放样 {0} {1}，带宽 {2:G}，净面积 {3:F2} m²。",item.Code,item.Name,item.LoftWidth,area);
            }
        }

        internal static double ReadLoft(Database db,Editor ed,Transaction tx,BlockTableRecord model,ProjectSettings settings,
            DrawingItem item,ObjectId layer,double defaultWidth)
        {
            PromptEntityResult selection;
            while(true)
            {
                var options=new PromptEntityOptions("\n请选择阵列路径或");
                options.SetRejectMessage("\n请选择直线、圆弧、圆或二维多段线。");
                foreach(var type in new[]{typeof(Line),typeof(Arc),typeof(Circle),typeof(Polyline)})
                    options.AddAllowedClass(type,true);
                options.Keywords.Add("S","S","阵列间距(S)<"+item.LoftGap.ToString("G")+">");
                selection=ed.GetEntity(options);
                if(selection.Status==PromptStatus.OK) break;
                if(selection.Status!=PromptStatus.Keyword) throw new OperationCanceledException();
                item.LoftGap=AskNumber(ed,"阵列间距",item.LoftGap,true);
            }
            var curve=(Curve)tx.GetObject(selection.ObjectId,OpenMode.ForRead);
            if(curve.OwnerId!=model.ObjectId) throw new InvalidOperationException("请选择当前空间中的路径。");
            using(var path=PavingLoft.Path(curve))
            {
                var picked=path.GetClosestPointTo(selection.PickedPoint.TransformBy(ed.CurrentUserCoordinateSystem),false);
                var widthOptions=new PromptDistanceOptions("\n请输入放样宽度或")
                {
                    AllowNone=true,AllowNegative=false,AllowZero=false,UseDefaultValue=true, DefaultValue=defaultWidth,
                    Only2d=true
                };
                widthOptions.Keywords.Add("S","S","选择闭合线(S)");
                var input=ed.GetDistance(widthOptions);
                double width;
                if(input.Status==PromptStatus.Keyword)
                {
                    var id=Pick(ed,"选择闭合线量取带宽：",false,typeof(Polyline),typeof(Circle));
                    var outline=(Curve)tx.GetObject(id,OpenMode.ForRead);
                    if (!outline.Closed || id==selection.ObjectId) throw new InvalidOperationException("请选择另一条闭合轮廓。");
                    width=MeasureBand(path,outline);
                }
                else if(input.Status==PromptStatus.OK) width=input.Value;
                else if(input.Status==PromptStatus.None) width=defaultWidth;
                else throw new OperationCanceledException();
                var side=WithoutPointSnapping(()=>LoftSide(ed,path,picked));
                return WriteLoft(db,tx,model,settings,item,path,width,side,layer);
            }
        }

        private static double MeasureBand(Polyline path,Curve outline)
        {
            // The largest normal distance to the path gives the single strip width.
            double width=0;
            int steps=outline is Polyline poly ? Math.Max(1,poly.NumberOfVertices)*16 : 360;
            for(int i=0;i<steps;i++)
            {
                var p=outline.GetPointAtParameter(outline.StartParam+(outline.EndParam-outline.StartParam)*i/steps);
                p=new Point3d(p.X,p.Y,path.Elevation);
                width=Math.Max(width,p.DistanceTo(path.GetClosestPointTo(p,false)));
            }
            return width;
        }

        private static int LoftSide(Editor ed,Polyline path,Point3d picked)
        {
            var options=new PromptPointOptions("\n请输入生成放样线一侧的点或")
            {
                AllowNone=true,UseBasePoint=true,UseDashedLine=true,
                BasePoint=picked.TransformBy(ed.CurrentUserCoordinateSystem.Inverse())
            };
            options.Keywords.Add("C","C","中心对齐(C)");
            options.Keywords.Add("L","L","左（外）对齐(L)");
            options.Keywords.Add("R","R","右（内）对齐(R)");
            options.Keywords.Default="C";
            while(true)
            {
                var answer=ed.GetPoint(options);
                if(answer.Status==PromptStatus.None) return 0;
                if(answer.Status==PromptStatus.Keyword)
                {
                    if(answer.StringResult=="C") return 0;
                    int left=answer.StringResult=="L" ? 1 : -1;
                    if(path.Closed && PavingLoft.CounterClockwise(path)) left=-left;
                    return left;
                }
                if(answer.Status!=PromptStatus.OK) throw new OperationCanceledException();
                var cursor=answer.Value.TransformBy(ed.CurrentUserCoordinateSystem);
                var tangentAtPick=path.GetFirstDerivative(picked).GetNormal();
                var cross=tangentAtPick.CrossProduct(cursor-picked).Z;
                if(Math.Abs(cross)>1e-8) return Math.Sign(cross);
                ed.WriteMessage("\n请在所选路径的一侧点取。");
            }
        }

        internal static double WriteLoft(Database db,Transaction tx,BlockTableRecord model,ProjectSettings settings,
            DrawingItem item,Polyline path,double width,int side,ObjectId layer)
        {
            var loops=PavingLoft.Band(path,width,side);
            try
            {
                item.LoftWidth=width;
                item.OriginX=loops[0].StartPoint.X;
                item.OriginY=loops[0].StartPoint.Y;
                using(var net=RegionGeometry.Net(loops[0],loops.GetRange(1,loops.Count-1)))
                {
                    double area=PavingAreaMeters(db,net.Area,settings);
                    Drawing.SaveSettings(db,tx,settings);
                    PavingModule.Create(db,tx,model,settings,item,loops,layer);
                    return area;
                }
            }
            finally { foreach(var loop in loops) loop.Dispose(); }
        }
    }
}
