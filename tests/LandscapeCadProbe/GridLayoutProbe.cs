using System;
using System.IO;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.EditorInput;
using CadPlugins.LandscapeCad;
using Application=Autodesk.AutoCAD.ApplicationServices.Core.Application;

namespace CadPlugins.LandscapeCadProbe
{
    internal static class GridLayoutProbe
    {
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern uint GetMenuState(IntPtr menu,uint id,uint flags);
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool DestroyMenu(IntPtr menu);
        [System.Runtime.InteropServices.DllImport("user32.dll",CharSet=System.Runtime.InteropServices.CharSet.Unicode)]
        private static extern int GetMenuString(IntPtr menu,uint pos,System.Text.StringBuilder text,int length,uint flags);

        private static ObjectId Box(Transaction tx,Database db,double x,double y,double w,double h)
        {
            var pl=new Polyline{Closed=true};
            foreach(var p in new[]{new Point2d(x,y),new Point2d(x+w,y),new Point2d(x+w,y+h),new Point2d(x,y+h)})
                pl.AddVertexAt(pl.NumberOfVertices,p,0,0,0);
            Drawing.Append(Drawing.Model(db,tx),tx,pl,db.LayerZero);
            return pl.ObjectId;
        }

        internal static void Test(Action<bool,string> check,Action<string> log)
        {
            var doc=Application.DocumentManager.MdiActiveDocument;
            var db=doc.Database;
            using(var tr=db.TransactionManager.StartTransaction()){
                var table=(LayerTable)tr.GetObject(db.LayerTableId,OpenMode.ForWrite);
                var layer=new LayerTableRecord{Name="试验图层-02"};
                table.Add(layer);tr.AddNewlyCreatedDBObject(layer,true);
                var obj=new Line(Point3d.Origin,new Point3d(10,10,0));
                Drawing.Append(Drawing.Model(db,tr),tr,obj,layer.ObjectId);
                var target=LayerTarget.From(tr,obj.ObjectId,null);
                check(target.Source==layer.Name&&LayerTarget.ActiveViewport(db,tr,doc.Editor).IsNull,"layer from entity and no model viewport");
                var disabled=LayerTarget.Options(false,false).Keywords.Cast<Keyword>().Single(k=>k.GlobalName=="V");
                check(!disabled.Enabled&&disabled.Visible,"V visible but disabled in model");
                foreach(bool active in new[]{true,false})
                {
                    var menu=LayerMenu.Create(LayerTarget.Options(active,false).Keywords.Cast<Keyword>().ToArray(),target.Name);
                    try{
                        string Caption(uint pos){
                            var buf=new System.Text.StringBuilder(128);
                            GetMenuString(menu,pos,buf,buf.Capacity,0x400);
                            return buf.ToString();
                        }
                        check(Caption(0)==target.Name && Caption(2)=="&C  关闭图层" && Caption(6)=="&L  锁定图层","layer name and prefix mnemonics");
                        var state=GetMenuState(menu,4,0);
                        check(state!=uint.MaxValue && ((state&1)==0)==active && GetMenuState(menu,5,0)==0,
                            "native V menu state active="+active);
                    }finally{DestroyMenu(menu);}
                }
                target.Apply(db,tr,"L",ObjectId.Null);
                check(layer.IsLocked&&LayerTarget.Options(false,true).Keywords.Cast<Keyword>().Last().DisplayName.Contains("解锁"),"L locks and changes caption");
                target.Apply(db,tr,"L",ObjectId.Null);
                check(!layer.IsLocked,"L unlocks");
                target.Apply(db,tr,"C",ObjectId.Null);
                check(layer.IsOff,"C turns selected layer off");
                layer.IsOff=false;target.Apply(db,tr,"D",ObjectId.Null);
                check(layer.IsFrozen,"D freezes selected layer");
                layer.IsFrozen=false;target.Apply(db,tr,"F",ObjectId.Null);
                check(((LayerTableRecord)tr.GetObject(db.LayerZero,OpenMode.ForRead)).IsOff&&!layer.IsOff&&db.Clayer==layer.ObjectId,"F isolates selected layer");
            }
            var ed=doc.Editor;
            ObjectId first,second,extent;
            using(var tx=db.TransactionManager.StartTransaction()){
                first=Box(tx,db,300000,200000,80000,80000);
                second=Box(tx,db,430000,220000,70000,90000);
                extent=Box(tx,db,295000,195000,210000,120000);
                var boundary=GridEnvelope.Build(db,tx,new[]{extent},Matrix3d.Identity,true);
                check(boundary.Length==14&&boundary.Min()==200000&&boundary.Max()==500000,"E selects enclosed entities without outer frame");
                tx.Commit();
            }
            ed.Command("LANDCAD_FITGRID",Point3d.Origin,"","",SelectionSet.FromObjectIds(new[]{first,second}),"");
            using(var tx=db.TransactionManager.StartTransaction()){
                var grid=Drawing.Model(db,tx).Cast<ObjectId>().Select(id=>tx.GetObject(id,OpenMode.ForRead)).OfType<BlockReference>()
                    .Single(b=>SheetRecords.Read<GridData>(b,tx,GridDrawing.Key)?.Boundary.Max()==500000);
                check(GridDrawing.Hit(grid,tx,new Point3d(400000,249000,0),.01)&&
                    !GridDrawing.Hit(grid,tx,new Point3d(310000,300000,0),.01),"multiple closed paths bridge the gap without covering box corners");
                var def=(BlockTableRecord)tx.GetObject(grid.BlockTableRecord,OpenMode.ForRead);
                var outline=def.Cast<ObjectId>().Select(id=>tx.GetObject(id,OpenMode.ForRead)).OfType<Polyline>().Single();
                check(outline.Closed&&outline.NumberOfVertices==6,"one editable closed convex hull");
                check(!first.IsErased&&!second.IsErased,"original contours remain");
                tx.Commit();
            }
            using(var tx=db.TransactionManager.StartTransaction()){
                extent=Box(tx,db,600000,200000,40000,40000);
                Box(tx,db,605000,205000,30000,30000);
                tx.Commit();
            }
            ed.Command("LANDCAD_FITGRID",new Point3d(600000,200000,0),2000.0,10000.0,"E",extent,"");
            using(var tx=db.TransactionManager.StartOpenCloseTransaction()){
                var selected=Drawing.Model(db,tx).Cast<ObjectId>().Select(id=>tx.GetObject(id,OpenMode.ForRead)).OfType<BlockReference>()
                    .Single(b=>b.Position.X==600000);
                var limits=SheetRecords.Read<GridData>(selected,tx,GridDrawing.Key).Boundary;
                check(limits.Min()==5000&&limits.Max()==35000,"E command selection and nonzero origin");
            }
            ed.Command("LANDCAD_GRIDLABEL");
            ed.Command("LANDCAD_UPDATEGRIDLABEL");
            check(db.TileMode,"layout tools leave model space untouched");
            log("Switch to layout");
            db.TileMode=false;
            if(Convert.ToInt32(Application.GetSystemVariable("CVPORT"))!=1)ed.SwitchToPaperSpace();
            ObjectId left,right,free;
            using(var tx=db.TransactionManager.StartTransaction()){
                var space=(BlockTableRecord)tx.GetObject(db.CurrentSpaceId,OpenMode.ForWrite);
                ObjectId View(double x,double y,double w,double h,double cx,double cy){
                    var v=new Viewport();
                    Drawing.Append(space,tx,v,db.LayerZero);
                    v.CenterPoint=new Point3d(x,y,0);v.Width=w;v.Height=h;
                    v.ViewDirection=Vector3d.ZAxis;v.ViewTarget=Point3d.Origin;
                    v.ViewCenter=new Point2d(cx,cy);v.CustomScale=.001;v.On=true;
                    return v.ObjectId;
                }
                left=View(100,100,100,40,375000,245000);
                right=View(225,100,60,40,455000,255000);
                var text=new DBText{Position=new Point3d(50,65,0),TextString="Manual",Height=2.5};
                Drawing.Append(space,tx,text,db.LayerZero);free=text.ObjectId;
                tx.Commit();
            }
            using(var tx=db.TransactionManager.StartTransaction()){
                check(LayerTarget.ActiveViewport(db,tx,ed).IsNull,"no freeze in paper space");
                var layer=new LayerTableRecord{Name="试验视口-02"};
                ((LayerTable)tx.GetObject(db.LayerTableId,OpenMode.ForWrite)).Add(layer);
                tx.AddNewlyCreatedDBObject(layer,true);
                var target=new LayerTarget{Id=layer.ObjectId};
                target.Apply(db,tx,"V",left);
                check(((Viewport)tx.GetObject(left,OpenMode.ForRead)).IsLayerFrozenInViewport(layer.ObjectId) &&
                    !((Viewport)tx.GetObject(right,OpenMode.ForRead)).IsLayerFrozenInViewport(layer.ObjectId) &&
                    !layer.IsFrozen,"V freezes only one viewport");
            }
            ed.SwitchToModelSpace();
            using(var tx=db.TransactionManager.StartTransaction()){
                check(!LayerTarget.ActiveViewport(db,tx,ed).IsNull,"V enabled inside an active layout viewport");
            }
            ed.SwitchToPaperSpace();
            void Label(ObjectId id,bool update=false)=>ed.Command(update?"LANDCAD_UPDATEGRIDLABEL":"LANDCAD_GRIDLABEL",SelectionSet.FromObjectIds(new[]{id}),"");
            log("Layout labels");
            Label(left,true);
            using(var tx=db.TransactionManager.StartTransaction()){
                var space=(BlockTableRecord)tx.GetObject(db.CurrentSpaceId,OpenMode.ForRead);
                check(GridViewport.Existing(tx,space,left).Count==0,"update cannot create first labels");
            }
            Label(left); Label(right); Label(left);
            ObjectId[] other;
            using(var tx=db.TransactionManager.StartTransaction()){
                var space=(BlockTableRecord)tx.GetObject(db.CurrentSpaceId,OpenMode.ForRead);
                var labels=GridViewport.Existing(tx,space,left);
                other=GridViewport.Existing(tx,space,right).Select(t=>t.ObjectId).ToArray();
                log("Labels: "+string.Join(" ",labels.Select(t=>t.TextString))+" other: "+other.Length);
                check(labels.Count==14&&other.Length==10,"two independent viewports and no duplicates");
                check(labels.Any(t=>t.TextString=="330"&&Math.Abs(t.AlignmentPoint.X-55)<1e-6&&t.AlignmentPoint.Y<80&&
                    Math.Abs(t.Rotation-Math.PI/2)<1e-6)&&labels.Any(t=>t.TextString=="230"&&t.AlignmentPoint.X<50&&
                    Math.Abs(t.AlignmentPoint.Y-85)<1e-6&&t.Rotation==0),"bottom vertical and left horizontal paper labels");
                var view=(Viewport)tx.GetObject(left,OpenMode.ForWrite);
                view.ViewCenter=new Point2d(395000,255000);
                tx.Commit();
            }
            Label(left,true);
            using(var tx=db.TransactionManager.StartTransaction()){
                var space=(BlockTableRecord)tx.GetObject(db.CurrentSpaceId,OpenMode.ForRead);
                var labels=GridViewport.Existing(tx,space,left);
                check(!labels.Any(t=>t.TextString=="330")&&labels.Any(t=>t.TextString=="350")&&
                    other.SequenceEqual(GridViewport.Existing(tx,space,right).Select(t=>t.ObjectId))&&!free.IsErased,"pan and update only selected viewport");
                var view=(Viewport)tx.GetObject(left,OpenMode.ForWrite);
                view.ViewCenter=new Point2d(800000,800000);
                tx.Commit();
            }
            Label(left,true);
            using(var tx=db.TransactionManager.StartTransaction()){
                var space=(BlockTableRecord)tx.GetObject(db.CurrentSpaceId,OpenMode.ForRead);
                check(GridViewport.Existing(tx,space,left).Any(t=>t.TextString=="350"),"no contact leaves old labels untouched");
                var view=(Viewport)tx.GetObject(left,OpenMode.ForWrite);
                view.ViewCenter=new Point2d(395000,255000);
                tx.Commit();
            }
            // Temporarily exercise other views without changing the saved example.
            using(var tx=db.TransactionManager.StartTransaction()){
                var view=(Viewport)tx.GetObject(left,OpenMode.ForWrite);
                var space=(BlockTableRecord)tx.GetObject(db.CurrentSpaceId,OpenMode.ForRead);
                DBText[] Rebuild(){
                    GridViewport.Annotate(db,tx,view,Drawing.ReadSettings(db,tx),db.Textstyle,true);
                    return GridViewport.Existing(tx,space,left).ToArray();
                }
                view.ViewCenter=new Point2d(320000,245000);
                var bottom=Rebuild();
                check(bottom.Length==8&&bottom.All(t=>t.Rotation>1),"bottom contact only");
                view.ViewCenter=new Point2d(375000,215000);
                var side=Rebuild();
                check(side.Length==4&&side.All(t=>t.Rotation==0),"left contact only");
                view.ViewTarget=new Point3d(395000,255000,0);view.TwistAngle=Math.PI/2;
                view.CustomScale=.002;view.ViewCenter=Point2d.Origin;
                var rotated=Rebuild();
                check(rotated.Any(t=>t.TextString=="270"&&Math.Abs(t.AlignmentPoint.X-70)<1e-5&&t.Rotation>1)&&
                    rotated.Any(t=>t.TextString=="390"&&Math.Abs(t.AlignmentPoint.Y-90)<1e-5&&t.Rotation==0),"zoom, view target and 90 degree twist");
                tx.Abort();
            }
            var path=Path.GetFullPath("grid-layout.dwg");
            db.SaveAs(path,DwgVersion.Current);
            using(var reopened=new Database(false,true)){
                reopened.ReadDwgFile(path,FileOpenMode.OpenForReadAndAllShare,false,null);
                using(var tx=reopened.TransactionManager.StartOpenCloseTransaction()){
                    var space=(BlockTableRecord)tx.GetObject(reopened.CurrentSpaceId,OpenMode.ForRead);
                    var vp=reopened.GetObjectId(false,left.Handle,0);
                    check(GridViewport.Existing(tx,space,vp).Count==14,"paper labels stay linked after DWG save and reopen");
                }
            }
        }
    }
}
