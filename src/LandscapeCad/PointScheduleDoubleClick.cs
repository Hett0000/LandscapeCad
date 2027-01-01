using System;
using System.Runtime.InteropServices;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using CadApp = Autodesk.AutoCAD.ApplicationServices.Core.Application;

namespace CadPlugins.LandscapeCad
{
    internal static class PointScheduleDoubleClick
    {
        private static Document pendingDocument;
        private static ObjectId pendingEntity;
        private static bool queued, paving, sheet, grid, attribute, material;
        private static DateTime attributeExpiry;
        internal static Autodesk.AutoCAD.Geometry.Point3d PavingPicked;
        internal static double PavingTolerance;

        internal static void Register()
        {
            if (!CadHost.Console) CadApp.PreTranslateMessage += BeforeDoubleClick;
            CadApp.BeginDoubleClick += PickTable;
            CadApp.DocumentManager.DocumentLockModeChanged += NativeEdit;
            CadApp.DocumentManager.DocumentToBeDestroyed += Closing;
            CadApp.Idle += OpenEditor;
        }

        internal static void Unregister()
        {
            if (!CadHost.Console) CadApp.PreTranslateMessage -= BeforeDoubleClick;
            CadApp.BeginDoubleClick -= PickTable;
            CadApp.DocumentManager.DocumentLockModeChanged -= NativeEdit;
            CadApp.DocumentManager.DocumentToBeDestroyed -= Closing;
            CadApp.Idle -= OpenEditor;
            Clear();
        }

        [DllImport("user32.dll")]
        private static extern bool IsChild(IntPtr parent,IntPtr window);
        [DllImport("user32.dll")]
        private static extern bool GetClientRect(IntPtr window,out System.Drawing.Rectangle rect);
        [DllImport("user32.dll")]
        private static extern int MapWindowPoints(IntPtr from,IntPtr to,ref System.Drawing.Point point,uint count);
        private static bool picking;

        // Consume the drawing view's double click before a competing CUI macro
        // can enqueue its own edit command. All unrelated clicks go through.
        private static void BeforeDoubleClick(object sender,PreTranslateMessageEventArgs e)
        {
            const int WM_LBUTTONDBLCLK=0x203;
            if(e.Message.message!=WM_LBUTTONDBLCLK||picking||e.Handled)return;
            try
            {
                var doc = CadApp.DocumentManager.MdiActiveDocument;
                if(doc==null||!string.IsNullOrEmpty(doc.CommandInProgress)||!doc.Editor.IsQuiescent)return;
                var frame=doc.Window.Handle;
                var window=e.Message.hwnd;
                if(window!=frame && (!IsChild(frame,window)||!GetClientRect(frame,out var client)||
                   !GetClientRect(window,out var view)||view.Width<client.Width/2||view.Height<client.Height/2))return;
                var xy=e.Message.lParam.ToInt64();
                var clientPoint=new System.Drawing.Point(unchecked((short)xy),unchecked((short)(xy>>16)));
                if(window!=frame)MapWindowPoints(window,frame,ref clientPoint,1);
                var pixel=new System.Windows.Point(clientPoint.X,clientPoint.Y);
                var location=doc.Editor.PointToWorld(pixel,Convert.ToInt32(CadApp.GetSystemVariable("CVPORT")));
                if(CaptureBlock(doc,location))e.Handled=true;
            }
            catch(System.Exception ex){System.Diagnostics.Trace.WriteLine(ex.Message);}
        }

        internal static double PickRadius(ViewTableRecord view)
        {
            int pixels=Convert.ToInt32(CadApp.GetSystemVariable("PICKBOX"));
            return (Math.Max(1,pixels)+1)*BlockFindMarkers.UnitsPerPixel(view);
        }

        internal static bool EditableIndex(Database db,Transaction tx,ObjectId id)
        {
            if(id.IsNull||id.Database!=db||id.IsErased||id.ObjectClass!=RXObject.GetClass(typeof(BlockReference)))return false;
            var block=(BlockReference)tx.GetObject(id,OpenMode.ForRead);
            if(block.OwnerId!=db.CurrentSpaceId||!block.Visible||!SheetRecords.Has(block,tx,SheetRecords.Index))return false;
            var layer=(LayerTableRecord)tx.GetObject(block.LayerId,OpenMode.ForRead);
            return !layer.IsOff&&!layer.IsFrozen&&!layer.IsLocked;
        }

        internal static ObjectId GeometryAt(Document doc,Point3d location,ViewTableRecord view,out bool isIndex,ObjectId[] candidates=null)
        {
            isIndex=false;
            double pick=PickRadius(view),reach=pick*Math.Sqrt(2);
            var db=doc.Database;
            // The graphics selection set can be empty on a thick stroke. Limit
            // the database fallback to anonymous inserts and multileaders.
            var filter=new SelectionFilter(new[]{
                new TypedValue(-4,"<OR"),new TypedValue(0,"MULTILEADER"),new TypedValue(-4,"<AND"),
                new TypedValue(0,"INSERT"),new TypedValue(2,"`*U*"),
                new TypedValue(-4,"AND>"),new TypedValue(-4,"OR>")});
            if(candidates==null){
                var found=doc.Editor.SelectAll(filter);
                if(found.Status!=PromptStatus.OK)return ObjectId.Null;
                candidates=found.Value.GetObjectIds();
            }
            double nearest=double.PositiveInfinity;
            ObjectId best=ObjectId.Null;
            using(var tx=db.TransactionManager.StartOpenCloseTransaction()){
                foreach(var id in candidates){
                    if(nearest==0)break;
                    if(!(tx.GetObject(id,OpenMode.ForRead) is Entity e)||e.OwnerId!=db.CurrentSpaceId||
                       !e.Visible||e.ExtensionDictionary.IsNull)continue;
                    double distance=double.PositiveInfinity;
                    if(e is BlockReference block){
                        if(!EditableIndex(db,tx,id))continue;
                        distance=IndexSymbol.HitDistance(block,tx,location,pick,view.ViewTwist);
                    }
                    else if(e is MLeader leader&&leader.Bounds is Extents3d box&&Near(box)&&
                            Commands.EditableMaterial(db,tx,id)){
                        using(var text=leader.MText)
                            if(text?.Bounds is Extents3d bounds&&Near(bounds)){
                                double dx=Math.Max(0,Math.Max(bounds.MinPoint.X-location.X,location.X-bounds.MaxPoint.X));
                                double dy=Math.Max(0,Math.Max(bounds.MinPoint.Y-location.Y,location.Y-bounds.MaxPoint.Y));
                                if(dx<=pick&&dy<=pick)distance=Math.Sqrt(dx*dx+dy*dy);
                            }
                        foreach(int group in leader.GetLeaderIndexes())
                        foreach(int line in leader.GetLeaderLineIndexes(group))
                        for(int i=1;i<leader.VerticesCount(line);i++){
                            var start=leader.GetVertex(line,i-1);
                            var segment=leader.GetVertex(line,i)-start;
                            double t=segment.Length<1e-9?0:Math.Max(0,Math.Min(1,
                                (location-start).DotProduct(segment)/segment.DotProduct(segment)));
                            var delta=(start+segment*t-location).RotateBy(view.ViewTwist,Vector3d.ZAxis);
                            if(Math.Abs(delta.X)<=pick&&Math.Abs(delta.Y)<=pick)
                                distance=Math.Min(distance,Math.Sqrt(delta.X*delta.X+delta.Y*delta.Y));
                        }
                    }
                    if(distance<nearest){nearest=distance;best=id;isIndex=e is BlockReference;}
                }
            }
            return best;
            bool Near(Extents3d b)=>location.X>=b.MinPoint.X-reach&&location.X<=b.MaxPoint.X+reach&&
                location.Y>=b.MinPoint.Y-reach&&location.Y<=b.MaxPoint.Y+reach;
        }

        // Use the real outer INSERT returned by CAD. Only a missed native pick needs
        // a crossing query, with a square parallel to the screen even in a twisted view.
        internal static ObjectId AnnotationAt(Document doc,Point3d location,ObjectId picked,out bool isIndex)
        {
            isIndex=false;
            ObjectId[] candidates;
            if(!picked.IsNull)candidates=new[]{picked};
            else
            {
                var ed=doc.Editor;
                using(var view=ed.GetCurrentView()){
                    var direction=Matrix3d.Rotation(-view.ViewTwist,view.ViewDirection,Point3d.Origin)
                        *Matrix3d.PlaneToWorld(view.ViewDirection);
                    double radius=PickRadius(view);
                    var diagonal=new Vector3d(radius,radius,0).TransformBy(direction);
                    var ucs=ed.CurrentUserCoordinateSystem.Inverse();
                    var filter=new SelectionFilter(new[]{new TypedValue((int)DxfCode.Start,"INSERT,MULTILEADER")});
                    var found=ed.SelectCrossingWindow((location-diagonal).TransformBy(ucs),(location+diagonal).TransformBy(ucs),filter);
                    if(found.Status!=PromptStatus.OK)return GeometryAt(doc,location,view,out isIndex);
                    candidates=found.Value.GetObjectIds();
                    if(candidates.Length>1)return GeometryAt(doc,location,view,out isIndex,candidates);
                }
            }
            var db=doc.Database;
            using(var tx=db.TransactionManager.StartOpenCloseTransaction()){
                foreach(var candidate in candidates){
                    if(EditableIndex(db,tx,candidate)){isIndex=true;return candidate;}
                    if(candidate.ObjectClass==RXObject.GetClass(typeof(MLeader))&&Commands.EditableMaterial(db,tx,candidate))return candidate;
                }
            }
            return ObjectId.Null;
        }

        private static bool CaptureBlock(Document doc,Point3d location)
        {
            picking=true;
            try
            {
                var id=AttributeInPlaceEditor.AttributeInPlaceEditorExtension.Capture(doc,location,out _,out var picked);
                if(id.IsNull){
                    var annotation=AnnotationAt(doc,location,picked,out bool isIndex);
                    if(annotation.IsNull)return false;
                    Clear();
                    pendingDocument=doc;
                    pendingEntity=annotation;
                    sheet=paving=isIndex;
                    material=!isIndex;
                    attributeExpiry=DateTime.UtcNow.AddSeconds(2);
                    return true;
                }
                Clear();
                pendingDocument=doc;
                pendingEntity=id;
                attribute=true;
                attributeExpiry=DateTime.UtcNow.AddSeconds(2);
                return true;
            }
            finally{picking=false;}
        }

        private static void PickTable(object sender, BeginDoubleClickEventArgs args)
        {
            if(picking)return;
            Clear();
            var doc = CadApp.DocumentManager.MdiActiveDocument;
            if (doc == null || !string.IsNullOrEmpty(doc.CommandInProgress)) return;
            try
            {
                if(CaptureBlock(doc,args.Location))return;
            }
            catch(System.Exception ex){System.Diagnostics.Trace.WriteLine(ex.Message);}
            if (!doc.Editor.IsQuiescent) return;
            try
            {
                var db = doc.Database;
                using (var tx = db.TransactionManager.StartOpenCloseTransaction())
                using (var view = doc.Editor.GetCurrentView())
                {
                    var tableClass = RXObject.GetClass(typeof(Table));
                    var blockClass = RXObject.GetClass(typeof(BlockReference));
                    var indexTolerance=PickRadius(view);
                    var space = (BlockTableRecord)tx.GetObject(db.CurrentSpaceId, OpenMode.ForRead);
                    foreach (var id in space)
                    {
                        if (id.ObjectClass == blockClass)
                        {
                            var block = (BlockReference)tx.GetObject(id,OpenMode.ForRead);
                            var symbol=SheetRecords.Has(block,tx,SheetRecords.Index);
                            var isGrid=db.TileMode&&SheetRecords.Has(block,tx,GridDrawing.Key);
                            if (!block.Visible || !symbol&&!isGrid&&!PavingModule.Tagged(block)) continue;
                            var targetLayer = (LayerTableRecord)tx.GetObject(block.LayerId,OpenMode.ForRead);
                            if (targetLayer.IsOff || targetLayer.IsFrozen || targetLayer.IsLocked) continue;
                            var tolerance = BlockFindMarkers.UnitsPerPixel(view)*5;
                            if(isGrid){
                                if(!GridDrawing.Hit(block,tx,args.Location,tolerance))continue;
                                pendingDocument=doc;pendingEntity=id;grid=paving=true;return;
                            }
                            if(symbol){
                                if(!IndexSymbol.Hit(block,tx,args.Location,indexTolerance,view.ViewTwist))continue;
                                pendingDocument=doc;pendingEntity=id;sheet=paving=true;
                                attributeExpiry=DateTime.UtcNow.AddSeconds(2);
                                return;
                            }
                            if (!HitPaving(block,tx,args.Location,tolerance)) continue;
                            pendingDocument = doc;
                            pendingEntity = id;
                            PavingPicked=args.Location;
                            PavingTolerance=tolerance;
                            paving = true;
                            if(Drawing.GripRecord(block,tx)?.LineDesign!=null) return;
                            continue;
                        }
                        if (id.ObjectClass != tableClass) continue;
                        var table = (Table)tx.GetObject(id, OpenMode.ForRead);
                        if (!table.Visible || table.ExtensionDictionary.IsNull) continue;
                        var layer = (LayerTableRecord)tx.GetObject(table.LayerId, OpenMode.ForRead);
                        if (layer.IsOff || layer.IsFrozen || layer.IsLocked) continue;
                        var hit = table.HitTest(args.Location, view.ViewDirection);
                        if (hit.Type != TableHitTestType.Cell || hit.Row < 0) continue;
                        if(SheetRecords.Has(table,tx,SheetRecords.Directory)){pendingDocument=doc;pendingEntity=id;sheet=true;paving=false;return;}
                        if (!CanEditSchedule(db,tx,table)) continue;
                        pendingDocument = doc;
                        pendingEntity = id;
                        paving = false;
                        return;
                    }
                }
            }
            catch (System.Exception error) { System.Diagnostics.Trace.WriteLine(error.Message); }
        }

        internal static bool CanEditSchedule(Database db,Transaction tx,Table table)
        {
            if(table.OwnerId!=db.CurrentSpaceId)return false;
            var schedule=Drawing.ReadItem(table,tx,Drawing.ReadSettings(db,tx));
            return db.TileMode ? Commands.IsEditableSchedule(schedule) : Commands.IsMaterialSchedule(schedule);
        }

        internal static bool HitPaving(BlockReference block, Transaction tx, Autodesk.AutoCAD.Geometry.Point3d point, double tolerance)
        {
            var box=block.GeometricExtents;
            if (point.X<box.MinPoint.X-tolerance || point.Y<box.MinPoint.Y-tolerance ||
                point.X>box.MaxPoint.X+tolerance || point.Y>box.MaxPoint.Y+tolerance) return false;
            var item=Drawing.GripRecord(block,tx);
            if (item==null) return false;
            var local=point.TransformBy(block.BlockTransform.Inverse());
            if(item.LineDesign!=null)
            {
                var design=item.LineDesign;
                using(var path=design.Baseline(design.Path))
                {
                    var p=new Autodesk.AutoCAD.Geometry.Point3d(local.X,local.Y,0);
                    var foot=path.GetClosestPointTo(p,false);
                    var normal=Autodesk.AutoCAD.Geometry.Vector3d.ZAxis.CrossProduct(path.GetFirstDerivative(foot)).GetNormal();
                    double offset=design.Side==0 ? 0 : design.Side==1 ? -design.Width/2 : design.Width/2;
                    double gap=tolerance/Math.Min(Math.Abs(block.ScaleFactors.X),Math.Abs(block.ScaleFactors.Y));
                    if(p.DistanceTo(foot+normal*offset)<=design.Width/2+gap) return true;
                }
                var def=(BlockTableRecord)tx.GetObject(block.BlockTableRecord,OpenMode.ForRead);
                foreach(ObjectId id in def)
                {
                    if(!(tx.GetObject(id,OpenMode.ForRead) is Curve curve)) continue;
                    var q=curve.GetClosestPointTo(local,false).TransformBy(block.BlockTransform);
                    double dx=q.X-point.X,dy=q.Y-point.Y;
                    if(dx*dx+dy*dy<=tolerance*tolerance) return true;
                }
                return false;
            }
            if (PavingGeometry.Contains(item.PavingLoops,local)) return true;
            foreach (var loop in item.PavingLoops)
            using (var contour=PavingGeometry.Outline(loop))
            {
                var near=contour.GetClosestPointTo(local,false).TransformBy(block.BlockTransform);
                if (Math.Pow(near.X-point.X,2)+Math.Pow(near.Y-point.Y,2)<=tolerance*tolerance) return true;
            }
            return false;
        }

        private static void NativeEdit(object sender, DocumentLockModeChangedEventArgs args)
        {
            bool annotation=material||sheet&&paving;
            if (pendingDocument != args.Document || (queued && !attribute && !annotation)) return;
            if ((attribute||annotation) && DateTime.UtcNow>attributeExpiry) { Clear(); return; }
            var command = args.GlobalCommandName?.TrimStart('_', '.');
            if(annotation){
                switch(command?.ToUpperInvariant()){
                    case "BEDIT":case "-BEDIT":case "REFEDIT":case "BLOCKEDIT":case "EATTEDIT":case "ATTEDIT":
                    case "SFMODYOBJ":case "MLEADEREDIT":case "MTEDIT":case "DDEDIT":case "TEXTEDIT":args.Veto();break;
                }
                return;
            }
            if(attribute && (string.Equals(command,"SFMODYOBJ",StringComparison.OrdinalIgnoreCase)||
                string.Equals(command,"TEXTEDIT",StringComparison.OrdinalIgnoreCase)||
                string.Equals(command,"-BEDIT",StringComparison.OrdinalIgnoreCase)))
            {
                args.Veto();
                return;
            }
            if (paving || attribute)
            {
                switch (command?.ToUpperInvariant())
                {
                    case "BEDIT": case "REFEDIT": case "EATTEDIT": case "ATTEDIT":
                    case "DDEDIT": case "BLOCKEDIT": args.Veto(); break;
                }
            }
            else if (string.Equals(command, "TABLEDIT", StringComparison.OrdinalIgnoreCase)) args.Veto();
        }

        private static void OpenEditor(object sender, EventArgs args)
        {
            if ((attribute||material||sheet&&paving) && DateTime.UtcNow>attributeExpiry) Clear();
            if (pendingDocument == null || queued) return;
            if (pendingDocument != CadApp.DocumentManager.MdiActiveDocument || pendingEntity.IsErased)
            {
                Clear();
                return;
            }
            if (!pendingDocument.Editor.IsQuiescent) return;
            queued = true;
            if(material){
                pendingDocument.SendStringToExecute("LANDCAD_EDITMATERIAL\n",false,false,false);
                return;
            }
            if(attribute)
            {
                pendingDocument.SendStringToExecute("AIPEDIT\n",false,false,false);
                return;
            }
            pendingDocument.SendStringToExecute(grid ? "LANDCAD_GRIDEDIT\n" : sheet ? "LANDCAD_SHEETEDIT\n" : paving ? "LANDCAD_PAVEBASE\n" : "LANDCAD_EDITPOINTTABLE\n", false, false, false);
        }

        internal static ObjectId TakeAttribute(Document doc)
        {
            if(!attribute || doc!=pendingDocument)return ObjectId.Null;
            var id=pendingEntity;
            Clear();
            return id;
        }

        internal static ObjectId TakeSheet(Document d)=>sheet?Take(d,paving):ObjectId.Null;
        internal static ObjectId TakeMaterial(Document d)=>material?Take(d):ObjectId.Null;
        internal static ObjectId TakeGrid(Document d)=>grid?Take(d,true):ObjectId.Null;

        internal static ObjectId Take(Document document, bool forPaving = false)
        {
            if (!queued || document != pendingDocument || forPaving != paving) return ObjectId.Null;
            var id = pendingEntity;
            Clear();
            return id;
        }

        private static void Closing(object sender, DocumentCollectionEventArgs args)
        {
            if (args.Document == pendingDocument) Clear();
        }

        private static void Clear()
        {
            pendingDocument = null;
            pendingEntity = ObjectId.Null;
            material = attribute = grid = sheet = queued = paving = false;
        }
    }
}
