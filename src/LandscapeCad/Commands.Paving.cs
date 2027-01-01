using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using CadApp = Autodesk.AutoCAD.ApplicationServices.Application;

namespace CadPlugins.LandscapeCad
{
    public sealed partial class Commands
    {
        // CurrentSpaceId follows an activated layout viewport, unlike TILEMODE.
        private static bool PavingOnPaper(Database db) =>
            db.CurrentSpaceId!=SymbolUtilityServices.GetBlockModelSpaceId(db);
        private static ProjectSettings PavingSettings(Database db,Transaction tx) =>
            PavingOnPaper(db)?Drawing.ReadSettings(db,tx):Settings(db,tx);
        private static double PavingUnits(Database db,ProjectSettings settings) =>
            PavingOnPaper(db)?1:settings.MillimetersPerUnit;
        private static double PavingAreaMeters(Database db,double area,ProjectSettings settings) =>
            PavingOnPaper(db)?area/1000000:RegionGeometry.SquareMeters(area,settings);

        [CommandMethod("LANDCAD_PAVE", CommandFlags.Modal)]
        public void SuperHatch() => OpenPaving(false);

        [CommandMethod("LANDCAD_PAVELOFT", CommandFlags.Modal)]
        public void SuperLoft() => OpenPaving(true);

        private static void OpenPaving(bool loft) => Run((doc, db, ed) =>
        {
            var materials = new List<DrawingItem>();
            ProjectSettings settings;
            string[] layers;
            string defaultLayer;
            using (var tx = db.TransactionManager.StartOpenCloseTransaction())
            {
                settings = PavingSettings(db, tx);
                defaultLayer=LayerMapping.Name(db,tx,"铺装-填充");
                layers = ((LayerTable)tx.GetObject(db.LayerTableId, OpenMode.ForRead)).Cast<ObjectId>()
                    .Select(id => (LayerTableRecord)tx.GetObject(id, OpenMode.ForRead))
                    .Where(l => !l.IsDependent && !l.IsOff && !l.IsFrozen && !l.IsLocked && l.Name != PavingModule.EdgeLayer && l.Name!=LayerMapping.Name(db,tx,LayerMapping.Edge))
                    .Select(l => l.Name).OrderBy(n => n).ToArray();
                foreach (ObjectId id in Drawing.CurrentSpace(db, tx))
                {
                    if (id.ObjectClass.DxfName != "LWPOLYLINE" && id.ObjectClass.DxfName != "INSERT") continue;
                    var item = Drawing.ReadItem((Entity)tx.GetObject(id, OpenMode.ForRead), tx, settings);
                    if (item?.Role == Drawing.PavingArea) materials.Add(item);
                }
            }

            using (var form = new PavingForm(GroundPatterns.Read(db), layers, materials, PavingUnits(db,settings),loft,defaultLayer))
            {
                while (true)
                {
                    form.DialogResult = System.Windows.Forms.DialogResult.None;
                    if (CadApp.ShowModalDialog(form) != System.Windows.Forms.DialogResult.Retry) return;
                    try
                    {
                        if (form.Request == "Place")
                        {
                            if (loft) PlaceLoft(db,ed,settings,form,materials);
                            else PlacePaving(db, ed, settings, form, materials);
                            return;
                        }
                        if (form.Request == "Extract")
                        {
                            if(loft)
                            {
                                var pick=new PromptEntityOptions("\n请选择放样标准段的填充或图块，或");
                                pick.SetRejectMessage("\n请点选填充或图块。提取线条单元请按 S。");
                                pick.AddAllowedClass(typeof(Hatch),true);
                                pick.AddAllowedClass(typeof(BlockReference),true);
                                pick.Keywords.Add("S","S","框选线条(S)");
                                var result=ed.GetEntity(pick);
                                if(result.Status==PromptStatus.OK)
                                {
                                    PavingSample sample;
                                    using(var tx=db.TransactionManager.StartOpenCloseTransaction())
                                        sample=LoftTile.Capture((Entity)tx.GetObject(result.ObjectId,OpenMode.ForRead),tx);
                                    form.SetSample(sample);
                                    form.PrepareLoft();
                                    ed.WriteMessage("\n已提取标准段 {0}，尺寸 {1:G6} × {2:G6}。",sample.Name,sample.Length,sample.Width);
                                    PlaceLoft(db,ed,settings,form,materials);
                                    return;
                                }
                                if(result.Status!=PromptStatus.Keyword) throw new OperationCanceledException();
                            }
                            var ids = loft ? Select(ed,"框选重复单元的直线、多段线：","LINE,LWPOLYLINE") :
                                Select(ed, "选择一个超级填充模块、图案填充，或框选重复单元的直线、多段线：", "LINE,LWPOLYLINE,HATCH,INSERT");
                            using (var tx = db.TransactionManager.StartOpenCloseTransaction())
                            {
                                var entities=ids.Select(id => (Entity)tx.GetObject(id, OpenMode.ForRead)).ToArray();
                                form.SetSample(entities.Length==1 && entities[0] is BlockReference module
                                    ? PavingSample.FromModule(module, Drawing.PavingRecord(module,tx))
                                    : PavingSample.Read(entities));
                            }
                        }
                        else form.Measured(form.Request, MeasurePaving(ed, form.Request == "Angle"));
                    }
                    catch (OperationCanceledException) { ed.WriteMessage("\n已返回"+form.Text+"。"); }
                    catch (System.Exception ex)
                    {
                        ed.WriteMessage("\n" + form.Text + "：" + ex.Message);
                        CadApp.ShowAlertDialog(form.Text+"\n" + ex.Message);
                    }
                }
            }
        },modelOnly:false);

        internal static double MeasurePaving(Editor ed, bool angle)
        {
            var start = Point(ed, angle ? "指定角度基点：" : "指定量取起点：");
            var end = ed.GetPoint(new PromptPointOptions(angle ? "\n指定方向点：" : "\n指定量取终点：")
            {
                UseBasePoint = true, BasePoint = start.TransformBy(ed.CurrentUserCoordinateSystem.Inverse())
            });
            if (end.Status != PromptStatus.OK) throw new OperationCanceledException();
            var vector = end.Value.TransformBy(ed.CurrentUserCoordinateSystem) - start;
            var delta = new Vector2d(vector.X, vector.Y);
            if (delta.Length < 1e-8) throw new InvalidOperationException("请选取两个不同的平面位置。");
            return angle ? delta.Angle * 180 / Math.PI : delta.Length;
        }

        private static ObjectId PavingLayer(Database db,Transaction tx,ProjectSettings settings,PavingForm form,List<DrawingItem> materials)
        {
            var item = form.Result;
            if (item.Code == null)
            {
                var used = new HashSet<string>(materials.Select(m => m.Code), StringComparer.OrdinalIgnoreCase);
                int number = 1;
                while (used.Contains("P" + number.ToString("D3"))) number++;
                item.Code = "P" + number.ToString("D3");
            }
            var layer = form.LayerName == LayerMapping.Name(db,tx,"铺装-填充") ? HatchLayer(db, tx, item)
                : ((LayerTable)tx.GetObject(db.LayerTableId, OpenMode.ForRead))[form.LayerName];
            var record = (LayerTableRecord)tx.GetObject(layer, OpenMode.ForRead);
            if (record.IsFrozen || record.IsOff || record.IsLocked || record.IsDependent)
                throw new InvalidOperationException("目标图层不可用，请重新选择。");
            ValidateItem(db, tx, settings, item);
            return layer;
        }

        private static void PlacePaving(Database db, Editor ed, ProjectSettings settings, PavingForm form, List<DrawingItem> materials)
        {
            var item = form.Result;
            using (var tx = db.TransactionManager.StartTransaction())
            {
                var model = Drawing.CurrentSpace(db, tx);
                Curve source;
                if (form.Inside)
                {
                    using (var picker = new ClosedAreaPicker(ed, tx, model, settings,
                        ranges: model.Cast<ObjectId>().Where(id => id.ObjectClass.DxfName != "ELLIPSE")))
                    {
                        if (!picker.HasCandidates) throw new InvalidOperationException("没有找到可用的闭合多段线或圆。");
                        ed.PointMonitor += picker.Monitor;
                        try { source = picker.At(Point(ed,"点取铺装区域内部：")); }
                        finally { ed.PointMonitor -= picker.Monitor; }
                    }
                    if (source == null) throw new InvalidOperationException("点不在可用的闭合区域内。");
                }
                else source = (Curve)tx.GetObject(Pick(ed,"选择铺装外边界（闭合多段线或圆）：",false,
                    typeof(Polyline),typeof(Circle)),OpenMode.ForRead);
                if (source.OwnerId != model.ObjectId || Drawing.ReadItem(source, tx, settings)?.Role == Drawing.PavingArea)
                    throw new InvalidOperationException("请选择当前空间中未登记的边界。");
                var holes = form.Holes ? Select(ed,"选择需要扣除的内岛，空格确认：","LWPOLYLINE,CIRCLE")
                    .Distinct().Select(id=>(Curve)tx.GetObject(id, OpenMode.ForRead)).ToArray() : Array.Empty<Curve>();
                if (holes.Any(h => h.OwnerId != model.ObjectId || h.ObjectId == source.ObjectId))
                    throw new InvalidOperationException("内岛须与外边界不同，且均在当前空间中。");
                if (form.PickOrigin)
                {
                    var pt = Point(ed, "指定起铺点：");
                    item.OriginX = pt.X; item.OriginY = pt.Y;
                }
                var layer = PavingLayer(db,tx,settings,form,materials);
                double area = WritePaving(db, tx, model, settings, item, source, holes, layer);
                tx.Commit();
                ed.WriteMessage("\n已布置 {0} {1}，净面积 {2:F2} m²。", item.Code, item.Name, area);
            }
        }

        internal static double WritePaving(Database db, Transaction tx, BlockTableRecord model, ProjectSettings settings,
            DrawingItem item, Curve source, Curve[] holes, ObjectId layer)
        {
            // Rebuild geometry only. Do not copy source XData, reactors or landscape records.
            var copies = new List<Polyline>();
            Polyline Copy(Curve curve)
            {
                var copy = new Polyline();
                copies.Add(copy);
                if (curve is Circle circle && ClosedAreaPicker.Supported(circle))
                {
                    var center = new Point2d(circle.Center.X,circle.Center.Y);
                    copy.Elevation = circle.Center.Z;
                    copy.AddVertexAt(0, center - Vector2d.XAxis * circle.Radius, 1, 0, 0);
                    copy.AddVertexAt(1, center + Vector2d.XAxis * circle.Radius, 1, 0, 0);
                }
                else if (curve is Polyline poly && RegionGeometry.Supported(poly))
                {
                    copy.Elevation = poly.Elevation;
                    for (int i=0;i<poly.NumberOfVertices;i++) copy.AddVertexAt(i,poly.GetPoint2dAt(i),poly.GetBulgeAt(i),0,0);
                }
                else throw new InvalidOperationException("请选择水平面上的闭合多段线或圆。");
                copy.Closed = true;
                return copy;
            }
            try
            {
                var outer = Copy(source);
                var inner = holes.Select(Copy).ToArray();
                using (var region = RegionGeometry.Net(outer,inner))
                {
                    var area = PavingAreaMeters(db,region.Area,settings);
                    Drawing.SaveSettings(db,tx,settings);
                    PavingModule.Create(db,tx,model,settings,item,copies,layer);
                    return area;
                }
            }
            finally { foreach (var p in copies) p.Dispose(); }
        }
    }
}
