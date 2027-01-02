using System;
using System.IO;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using CadPlugins.LandscapeCad;
using Application = Autodesk.AutoCAD.ApplicationServices.Core.Application;
using Forms = System.Windows.Forms;
using AttributeEditor = CadPlugins.AttributeInPlaceEditor.AttributeInPlaceEditorExtension;
using BlockText = CadPlugins.AttributeInPlaceEditor.BlockText;

namespace CadPlugins.LandscapeCadProbe
{
    public sealed class Probe
    {
        // Exercise legacy drawing behavior only from this separate test assembly.
        [CommandMethod("LC_TEST_REFRESH")]
        public void RefreshFixture() => Commands.Refresh();

        [CommandMethod("LC_TEST_REBIND")]
        public void RebindFixture() => Commands.RebindLabel();

        [CommandMethod("LC_TEST_LABELANGLE")]
        public void AngleFixture() => Commands.LabelAngle();

        [CommandMethod("LANDCAD_SCHEDULE_SAMPLE", CommandFlags.Modal)]
        public void CheckSampleSchedule()
        {
            var doc = Application.DocumentManager.MdiActiveDocument;
            var db = doc.Database;
            var ed = doc.Editor;
            var plants = ed.SelectAll(new SelectionFilter(new[] { new TypedValue((int)DxfCode.Start, "INSERT"),
                new TypedValue((int)DxfCode.LayoutName, "Model") })).Value;
            var before = Items(db, Drawing.Table);
            ed.Command("LANDCAD_POINTTABLE", plants, "", Pt(0, 0));
            var id = Items(db, Drawing.Table).Except(before).Single();
            using (var tx = db.TransactionManager.StartOpenCloseTransaction())
            {
                var table = (Table)tx.GetObject(id, OpenMode.ForRead);
                var data = Drawing.ReadItem(table, tx, Drawing.ReadSettings(db, tx)).PointSchedule;
                var count = data.Rows.Sum(row => int.Parse(row.At(PointScheduleRow.Quantity)));
                Assert(count == 62 && data.Rows.Count == 22 && data.Rows.Select((row, i) =>
                    MatchesIcon(tx, db, table.Cells[data.WrittenHeaderRows + i, 1], row)).All(valid => valid),
                    "Expected 62 plants, 22 species and a matching block symbol in every data row.");
                ed.WriteMessage("\nSAMPLE PASS: {0} plants, {1} symbols, {2} native columns, height {3} / width {4}.",
                    count, data.Rows.Count, table.Columns.Count, table.Height, table.Width);
            }
            ed.Command("LANDCAD_POINTEXCEL", plants, "");
        }

        [CommandMethod("LANDCAD_PLANT_OUTPUT_PROBE", CommandFlags.Modal)]
        public void CheckPlantOutputs()
        {
            var doc = Application.DocumentManager.MdiActiveDocument;
            var db = doc.Database;
            var ed = doc.Editor;
            ObjectId[] ids;
            using (var tx = db.TransactionManager.StartOpenCloseTransaction())
            {
                var catalog = new PlantLabelCatalog(tx, Drawing.ReadSettings(db, tx), true);
                ids = Drawing.Model(db, tx).Cast<ObjectId>().Where(id => tx.GetObject(id, OpenMode.ForRead) is BlockReference b &&
                    catalog.Read(b) != null).ToArray();
            }
            var all = SelectionSet.FromObjectIds(ids);
            var before = Items(db, Drawing.Table);
            ed.Command("LANDCAD_POINTTABLE", SelectionSet.FromObjectIds(ids.Take(15).ToArray()), "", Pt(100000, 120000));
            var tableId = Items(db, Drawing.Table).Except(before).Single();
            ed.Command("LANDCAD_REFRESHPOINTTABLE", all, "", tableId);
            using (var tx = db.TransactionManager.StartOpenCloseTransaction())
            {
                var table = (Table)tx.GetObject(tableId, OpenMode.ForRead);
                var data = Drawing.ReadItem(table, tx, Drawing.ReadSettings(db, tx)).PointSchedule;
                Assert(data.Rows.Count == 22 && data.Rows.Select((row, i) => MatchesIcon(tx, db,
                    table.Cells[data.WrittenHeaderRows + i, 1], row)).All(v => v), "Original model color and source layer for each of 22 icons.");
                var bottom = table.Position.Y - table.Height;
                var pieces = new DBObjectCollection();
                table.Explode(pieces);
                try
                {
                    var edges = pieces.Cast<DBObject>().OfType<Line>().Where(l =>
                        Math.Abs(l.StartPoint.Y - bottom) < 0.01 && Math.Abs(l.EndPoint.Y - bottom) < 0.01).ToArray();
                    Assert(edges.Sum(l => l.Length) >= table.Width - 0.1, "Updated table must have a visible full-width border at the last row.");
                }
                finally { foreach (DBObject piece in pieces) piece.Dispose(); }
            }
            ed.Command("LANDCAD_PLANTRATIO", all, "", Pt(130000, 120000));
            using (var tx = db.TransactionManager.StartOpenCloseTransaction())
            {
                var ratio = Drawing.Model(db, tx).Cast<ObjectId>().Select(id => tx.GetObject(id, OpenMode.ForRead))
                    .OfType<Table>().Single(t => t.Cells[0, 0].TextString == "乔灌木占比计算表");
                Assert(ratio.Rows.Count == 6 && ratio.Columns.Count == 3 && ratio.Cells[3, 1].TextString == "64.52%" &&
                    ratio.Cells[3, 2].TextString == "42.37%", "Expected native percentage table.");
                ed.WriteMessage("\nRATIO SAMPLE count {0}, area {1}.", ratio.Cells[3, 1].TextString, ratio.Cells[3, 2].TextString);
            }
            ed.Command("LANDCAD_EXPORTCOORD", all, "");
            ed.WriteMessage("\nPLANT_OUTPUT_PASS");
        }

        [CommandMethod("LANDCAD_PLANT_IMPORT_PROBE", CommandFlags.Modal)]
        public void CheckCoordinateImport()
        {
            var doc = Application.DocumentManager.MdiActiveDocument;
            var db = doc.Database;
            var ed = doc.Editor;
            var folder = Path.GetDirectoryName(doc.Name);
            try { foreach (var file in new[] { "exchange.xlsx", "exchange.xls", "new.txt", "new.dat" })
            {
                var path = Path.Combine(folder, file);
                var points = CoordinateFile.Read(path);
                ObjectId[] before;
                using (var tx = db.TransactionManager.StartOpenCloseTransaction()) before = Drawing.Model(db, tx).Cast<ObjectId>().ToArray();
                ed.Command("LANDCAD_IMPORTCOORD", path);
                using (var tx = db.TransactionManager.StartOpenCloseTransaction())
                {
                    var settings = Drawing.ReadSettings(db, tx);
                    var model = Drawing.Model(db, tx);
                    var placed = model.Cast<ObjectId>().Except(before).Select(id => (BlockReference)tx.GetObject(id, OpenMode.ForRead)).ToArray();
                    Assert(placed.Length == points.Count, "Expected imported count from " + file);
                    var catalog = new PlantLabelCatalog(tx, settings, true);
                    var originals = before.Select(id => tx.GetObject(id, OpenMode.ForRead)).OfType<BlockReference>()
                        .Where(b => !(b is Table) && catalog.Read(b) != null).ToLookup(b => catalog.Read(b).Name);
                    for (int i = 0; i < points.Count; i++)
                    {
                        var p = points[i];
                        var block = placed[i];
                        Assert(block.Position.DistanceTo(new Point3d(p.Y * 1000, p.X * 1000, p.Z * 1000)) < 0.00001 &&
                            Drawing.ReadItem(block, tx, settings).Name == p.Name, "Coordinate/plant mismatch at " + i + " in " + file);
                        if (file.StartsWith("exchange"))
                            Assert(originals[p.Name].Any(source => source.BlockTableRecord == block.BlockTableRecord &&
                                source.Position.DistanceTo(block.Position) < 0.00001), "Original block or WCS position mismatch.");
                    }
                    Assert(placed.Select(b => b.BlockTableRecord).Distinct().Count() == (file.StartsWith("exchange") ? 22 : 2),
                        "Each plant type must have its own definition.");
                }
                ed.WriteMessage("\nIMPORT PASS {0}: {1} points.", file, points.Count);
            } } catch (System.Exception ex) { File.WriteAllText(Path.Combine(folder, "coord-error.txt"), ex.ToString()); ed.WriteMessage("\nIMPORT FAIL: " + ex); }
        }
        private static void TestExtractBeds(Editor ed, Database db)
        {
            var ids = new System.Collections.Generic.List<ObjectId>();
            const double origin = 1000000;
            using (var tx = db.TransactionManager.StartTransaction())
            {
                var model = Drawing.Model(db,tx);
                void Edge(double x, double y, double u, double v)
                {
                    var line = new Line(Pt(origin+x,y),Pt(origin+u,v));
                    Drawing.Append(model,tx,line,db.LayerZero);
                    ids.Add(line.ObjectId);
                }
                // A divided rectangle, including a duplicate, a T gap of 6 and an overshoot.
                Edge(0,0,1000,0); Edge(1000,0,1000,1000); Edge(1000,1000,0,1000); Edge(0,1000,0,0);
                Edge(500,6,500,1100); Edge(0,500,1000,500); Edge(0,500,1000,500);
                // One nested island, two disconnected loops and a larger open gap.
                Edge(2000,0,3000,0); Edge(3000,0,3000,1000); Edge(3000,1000,2000,1000); Edge(2000,1000,2000,0);
                Edge(2300,300,2700,300); Edge(2700,300,2700,700); Edge(2700,700,2300,700); Edge(2300,700,2300,300);
                Edge(4000,0,5000,0); Edge(5000,0,5000,1000); Edge(5000,1000,4000,1000); Edge(4000,1000,4000,20);
                tx.Commit();
            }
            var selection = SelectionSet.FromObjectIds(ids.ToArray());
            ed.Command("LANDCAD_EXTRACTBEDS","D",10.0,selection,"");
            for (int pass=0; pass<2; pass++)
            {
                using (var tx = db.TransactionManager.StartOpenCloseTransaction())
                {
                    var model = Drawing.Model(db,tx);
                    var polys = model.Cast<ObjectId>().Select(id => tx.GetObject(id,OpenMode.ForRead)).OfType<Polyline>()
                        .Where(p => p.Layer == "-0LS 绿化-提取封闭线" && p.GeometricExtents.MinPoint.X >= origin-1).ToArray();
                    Assert(polys.Length == 7 && polys.All(p => p.Closed && p.ColorIndex == 10) &&
                        Math.Abs(polys.Sum(p => p.Area)-2000000)<0.01,"Expected seven non-overlapping red faces at precision 10, got " + polys.Length);
                    for (int i=0;i<polys.Length;i++)
                    using (var a=RegionGeometry.Shape(polys[i]))
                        foreach (var other in polys.Skip(i+1))
                            using (var b=RegionGeometry.Shape(other)) Assert(RegionGeometry.Overlap(a,b)<0.01,"Extracted faces overlap.");
                    Assert(Drawing.ReadSettings(db,tx).BedGapTolerance == 10,"Selection keyword must update precision.");
                }
                if (pass==0) ed.Command("LANDCAD_EXTRACTBEDS",selection,"");
            }
        }

        private static void TestBedReferences(Editor ed, Database db)
        {
            ObjectId block, wall;
            using (var tx = db.TransactionManager.StartTransaction())
            {
                var model = Drawing.Model(db,tx);
                var blocks = (BlockTable)tx.GetObject(db.BlockTableId,OpenMode.ForWrite);
                var def = new BlockTableRecord { Name="GROUND_CIRCLE_PROBE" };
                blocks.Add(def);
                tx.AddNewlyCreatedDBObject(def,true);
                Drawing.Append(def,tx,new Circle(Point3d.Origin,Vector3d.ZAxis,200),db.LayerZero);
                var reference = new BlockReference(Pt(1050000,2000),def.ObjectId) { ScaleFactors = new Scale3d(2) };
                block = Drawing.Append(model,tx,reference,db.LayerZero).ObjectId;
                wall = Drawing.Append(model,tx,new Circle(Pt(1060000,2000),Vector3d.ZAxis,250),
                    Drawing.Layer(db,tx,"测试-WALL",0xffffff)).ObjectId;
                tx.Commit();
            }
            var selection = SelectionSet.FromObjectIds(new[] {block,wall});
            for (int i=0;i<2;i++)
            {
                if (i==0) ed.Command("LANDCAD_EXTRACTBEDS",selection,"");
                else ed.Command("LANDCAD_EXTRACTBEDS","E",selection,"");
                using (var tx=db.TransactionManager.StartOpenCloseTransaction())
                {
                    var found = Drawing.Model(db,tx).Cast<ObjectId>().Select(id=>tx.GetObject(id,OpenMode.ForRead)).OfType<Polyline>()
                        .Where(p=>p.Layer=="-0LS 绿化-提取封闭线" && p.GeometricExtents.MinPoint.X>1040000).ToArray();
                    Assert(found.Length==2*i,"E must toggle extraction of selected references and walls.");
                    if (i==1) Assert(Math.Abs(found.Sum(p=>p.Area)/(Math.PI*(400*400+250*250))-1)<0.005,
                        "Transformed curved reference and wall areas.");
                }
            }
        }

        private static void TestClosedArea(Editor ed, Database db)
        {
            var center = Pt(980000, 980000);
            ObjectId circleId;
            using (var tx = db.TransactionManager.StartTransaction())
            {
                var model = Drawing.Model(db, tx);
                var settings = Drawing.ReadSettings(db, tx);
                var rect = new Polyline(4);
                foreach (var p in new[] { new Point2d(-4000,-4000), new Point2d(4000,-4000),
                    new Point2d(4000,4000), new Point2d(-4000,4000) })
                    rect.AddVertexAt(rect.NumberOfVertices,new Point2d(center.X+p.X, center.Y+p.Y),0,0,0);
                rect.Closed = true;
                Drawing.Append(model, tx, rect, db.LayerZero);
                var ellipse = new Ellipse(center, Vector3d.ZAxis, Vector3d.XAxis * 3000, 0.5, 0, Math.PI*2);
                Drawing.Append(model, tx, ellipse, db.LayerZero);
                var circle = new Circle(center, Vector3d.ZAxis, 1000);
                Drawing.Append(model, tx, circle, db.LayerZero);
                circleId = circle.ObjectId;
                using (var pick = new ClosedAreaPicker(ed, tx, model, settings))
                {
                    Assert(pick.At(center) == circle && pick.At(center + Vector3d.XAxis * 2000) == ellipse &&
                        pick.At(center + Vector3d.YAxis * 3100) == rect && pick.At(center + Vector3d.XAxis * 4500) == null,
                        "Pick the smallest enclosing curve, including the real ellipse and polyline boundaries.");
                }
                tx.Commit();
            }
            var before = Items(db, Drawing.Label);
            ed.Command("LANDCAD_CLOSEDAREA",center,center + Vector3d.YAxis * 5000,center + new Vector3d(4000,5000,0));
            var labelId = Items(db, Drawing.Label).Except(before).Single();
            Assert(SelectedLabelScale.Apply(db, new[] { labelId }, 239) == 1, "Closed area should follow selected scale.");
            using (var tx = db.TransactionManager.StartOpenCloseTransaction())
            {
                var leader = (MLeader)tx.GetObject(labelId, OpenMode.ForRead);
                var item = Drawing.ReadItem(leader, tx, Drawing.ReadSettings(db, tx));
                Assert(item.Sources.Single() == circleId.Handle.ToString() && Math.Abs(item.GroundArea - Math.PI) < 1e-8 &&
                    PointLabelGrips.TryLine(leader, out _), "Expected native three-point area label bound to the circle.");
            }
        }

        private static void TestGroundTable(Editor ed, Database db)
        {
            var center = Pt(980000,980000);
            var before = Items(db, Drawing.Label);
            ed.Command("LANDCAD_CLOSEDAREA",center,center + new Vector3d(-2500,3500,0),"");
            var id = Items(db, Drawing.Label).Except(before).Single();
            var original = Items(db, Drawing.Table);
            ed.Command("LANDCAD_AREATABLE", SelectionSet.FromObjectIds(new[]{id}), "", Pt(1100000,1000000));
            var unnamed = Items(db, Drawing.Table).Except(original).Single();
            using (var tx = db.TransactionManager.StartOpenCloseTransaction())
            {
                var table = (Table)tx.GetObject(unnamed,OpenMode.ForRead);
                Assert(table.Cells[3,2].TextString == "未名植物" && table.Cells[3,GroundColumns.Area].TextString == "3.1",
                    "A plain area label has a numeric area and no species.");
            }
            ObjectId range;
            using (var tx = db.TransactionManager.StartTransaction())
            {
                var settings = Drawing.ReadSettings(db,tx);
                var model = Drawing.Model(db,tx);
                var leader = (MLeader)tx.GetObject(id,OpenMode.ForWrite);
                AssertAlignedLeader(leader,center,center - Vector3d.XAxis * 2500,-Vector3d.XAxis);
                range = Drawing.Append(model,tx,Rect(977000,977000,6000,6000),db.LayerZero).ObjectId;
                var item = Drawing.ReadItem(leader,tx,settings);
                item.GroundLabelMode = "ground-area";
                item.Ground = new GroundPlant { Name = "茶花", Fill = true, Pattern = "ANSI31", Density = 25 };
                Drawing.SaveItem(leader,item,tx,settings);
                // Same source on two arrows counts once, plus a separate name-only label.
                for (int i=0; i<2; i++)
                {
                    var copy = (MLeader)leader.Clone();
                    Drawing.Append(model,tx,copy,db.LayerZero);
                    if (i == 1)
                    {
                        item.GroundLabelMode = "name";
                        item.Ground = new GroundPlant { Name = "草坪" };
                        item.Sources = Array.Empty<string>();
                        item.GroundArea = 0;
                    }
                    Drawing.SaveItem(copy,item,tx,settings);
                }
                tx.Commit();
            }
            foreach (var mode in new[] { "V", "E", "T" })
            {
                var tables = Items(db, Drawing.Table);
                var sel = SelectionSet.FromObjectIds(new[]{range});
                if (mode == "T") ed.Command("LANDCAD_AREATABLE","T","V",sel,"",Pt(1100000,940000));
                else ed.Command("LANDCAD_AREATABLE", mode, sel, "", Pt(1100000,mode=="E"?960000:980000));
                var tableId = Items(db, Drawing.Table).Except(tables).Single();
                using (var tx = db.TransactionManager.StartOpenCloseTransaction())
                {
                    var table = (Table)tx.GetObject(tableId,OpenMode.ForRead);
                    var data = Drawing.ReadItem(table,tx,Drawing.ReadSettings(db,tx)).PointSchedule;
                    Assert(data.Rows.Count == (mode == "T" ? 2 : 1) &&
                        Math.Abs(double.Parse(data.Rows.Single(row=>row.Key=="茶花").At(GroundColumns.Area - 1)) - (mode=="E" ? 36 : 3.1)) < 1e-6 &&
                        !table.Cells[3,1].BlockTableRecordId.IsNull &&
                        (mode!="T" || data.Rows.Single(row=>row.Key=="草坪").At(GroundColumns.Area - 1) == ""), "Area table " + mode);
                }
            }
            var placed = Items(db, Drawing.Table).Except(original).ToArray();
            SelectionSet PickSet(params ObjectId[] ids) => SelectionSet.FromObjectIds(ids);
            ed.Command("LANDCAD_REFRESHAREATABLE","E",PickSet(range),"",PickSet(unnamed),"");
            using (var tx = db.TransactionManager.StartOpenCloseTransaction())
            {
                var settings = Drawing.ReadSettings(db,tx);
                var table = (Table)tx.GetObject(unnamed,OpenMode.ForRead);
                var item = Drawing.ReadItem(table,tx,settings);
                Assert(item.PointSchedule.Scope == "E" && item.Sources.Single() == range.Handle.ToString() &&
                    table.Cells[3,GroundColumns.Area].TextString == "36.0" && table.Cells[3,GroundColumns.Count].TextString == "900" &&
                    placed.Count(t=>Drawing.ReadItem((Table)tx.GetObject(t,OpenMode.ForRead), tx, settings).PointSchedule.Scope == "E") == 2,
                    "Update the selected area table and leave the others alone.");
            }
            ed.Command("LANDCAD_REFRESHAREATABLE", PickSet(id), "", PickSet(range), "");
            using (var tx = db.TransactionManager.StartTransaction())
            {
                var settings = Drawing.ReadSettings(db,tx);
                var table = (Table)tx.GetObject(unnamed,OpenMode.ForRead);
                Assert(table.Cells[3,GroundColumns.Area].TextString=="36.0", "Non-table selection cannot refresh all.");
                var names = GroundColumns.Titles(settings);
                var visible = GroundColumns.Visible(settings);
                names[GroundColumns.Area]="统计面积";
                visible[GroundColumns.Latin]=false;
                GroundColumns.Set(settings,names,visible);
                Drawing.SaveSettings(db,tx,settings);
                Commands.SyncGroundHeaders(db,tx,settings,ObjectId.Null);
                tx.Commit();
            }
            ed.Command("LANDCAD_REFRESHAREATABLE","T","V", PickSet(range), "", "");
            using (var tx = db.TransactionManager.StartOpenCloseTransaction())
            {
                var settings = Drawing.ReadSettings(db,tx);
                foreach (var tableId in placed)
                {
                    var table = (Table)tx.GetObject(tableId,OpenMode.ForRead);
                    var data = Drawing.ReadItem(table,tx,settings).PointSchedule;
                    Assert(data.Scope == "V" && data.IncludeNameOnly && data.Rows.Count == 2 && table.Columns.Count == 10 &&
                        table.Cells[1,6].TextString=="统计面积" && table.Cells[3,6].TextString=="3.1" &&
                        table.Cells[3,8].TextString=="79", "Update all, shared output columns and raw area count.");
                    if (tableId==unnamed) PointScheduleExcel.Write(Path.Combine(Environment.CurrentDirectory,"ground-schedule.xlsx"),data);
                }
            }

            TestGroundTools(ed,db,id,range);
            var legacy = new PointScheduleData { GroundSchedule=true };
            legacy.Rows.Add(new PointScheduleRow {
                Values = new[] { "ANSI31","竹","40","30","5.0","m²","旧备注" },
                Overrides = new string[] {null,null,null,null,null,null,"修改备注"}
            });
            var old = new ProjectSettings {
                GroundHeaders = new[] { "号","品种","拉丁名","高","冠","密度","面积值","株数","备注" },
                GroundColumns = new[] { true,true,false,true,true,true,true,true,true }
            };
            GroundColumns.Apply(legacy,old);
            Assert(legacy.Header(2)=="品种" && legacy.Header(7)=="面积值" && !legacy.VisibleColumns[3] &&
                legacy.Rows[0].At(6)=="5.0" && legacy.Rows[0].At(9)=="修改备注", "Legacy 8- and 9-column migration.");
        }

        private static void TestGroundTools(Editor ed, Database db, ObjectId label, ObjectId range)
        {
            ObjectId length, axisId;
            var lineStart = Pt(1080000,1000000);
            var first = Items(db,Drawing.Table);
            using (var tx=db.TransactionManager.StartTransaction())
            {
                var settings=Drawing.ReadSettings(db,tx);
                var model=Drawing.Model(db,tx);
                var plant=new GroundPlant { Name="黄杨篱",Density=36 };
                settings.GroundPlants.Add(plant);
                var axis=new Line(lineStart,lineStart+Vector3d.XAxis*13460);
                axisId = Drawing.Append(model,tx,axis,db.LayerZero).ObjectId;
                using (var picker=new GroundLinePicker(ed,tx,model,settings))
                {
                    Assert(picker.Nearest(lineStart+Vector3d.XAxis*100,out var hit)?.ObjectId==axis.ObjectId &&
                        hit.DistanceTo(lineStart+Vector3d.XAxis*100)<1e-6,"Nearest line");
                }
                using (var arc=new Arc(Point3d.Origin,2000,0,Math.PI))
                using (var trace=GroundLinePicker.Trace(arc,1))
                    Assert(Math.Abs(GroundLinePicker.Meters(arc,settings)-2*Math.PI)<1e-7 &&
                        Math.Abs(trace.Length-2000*Math.PI)<1,"Arc hover and length");
                var source=(MLeader)tx.GetObject(label,OpenMode.ForRead);
                var clone=(MLeader)source.Clone();
                length=Drawing.Append(model,tx,clone,db.LayerZero).ObjectId;
                var data=Drawing.ReadItem(source,tx,settings);
                data.GroundLabelMode="length";
                data.GroundLength=13.46;
                data.Sources=new[]{axis.Handle.ToString()};
                Drawing.SaveItem(clone,data,tx,settings);
                var end=ViewLabelGeometry.End(source,0);
                var old=Drawing.ReadItem(source,tx,settings).GroundArea;
                Assert(Commands.BrushGround(db,tx,settings,plant,new[]{label,length,label,axis.ObjectId},out var locked)==2 &&
                    locked==0 && plant.Sources.Count==2,"Brush deduplication and source tracking.");
                Assert(ViewLabelGeometry.End(source,0).DistanceTo(end)<1e-6 &&
                    Drawing.ReadItem(source,tx,settings).GroundArea==old,"Preserve area and leader endpoint.");
                using(var txt=clone.MText)Assert(txt.Contents.Contains("黄杨篱 13.5"),"Length text");
                var selection=new DrawingItem {Sources=new[]{range.Handle.ToString()},
                    PointSchedule=new PointScheduleData{GroundSchedule=true,Scope="V"}};
                var groups=Commands.GroundGroups(db,tx,settings,selection);
                Assert(groups.Single(g=>g.Name=="黄杨篱").Blocks.Length==2 && !groups.Any(g=>g.Name=="草坪"),"V ground finder");
                selection.PointSchedule.IncludeNameOnly=true;
                Assert(Commands.GroundGroups(db,tx,settings,selection).Any(g=>g.Name=="草坪"),"T includes name-only marks.");
                Drawing.SaveSettings(db,tx,settings);
                tx.Commit();
            }
            ed.Command("LANDCAD_AREATABLE", SelectionSet.FromObjectIds(new[]{label,length}), "", Pt(1200000,1010000));
            var schedule=Items(db,Drawing.Table).Except(first).Single();
            using (var tx=db.TransactionManager.StartOpenCloseTransaction())
            {
                var data=Drawing.ReadItem((Table)tx.GetObject(schedule,OpenMode.ForRead),tx,Drawing.ReadSettings(db,tx)).PointSchedule;
                var meters=data.Rows.Single(r=>r.IsLength);
                Assert(data.Rows.Count==2 && meters.At(6)=="13.5" && meters.At(7)=="m" &&
                    meters.At(8)=="" && data.Rows.Single(r=>!r.IsLength).At(7)=="m²","Separate length and area of one species");
                data.Total=true;
                Assert(data.OutputRows().Count==4,"Independent totals.");
                var project=Drawing.ReadSettings(db,tx);
                var kind=project.GroundPlants.Single(p=>p.Name=="黄杨篱");
                var areas=Commands.GroundAmounts(db,tx,project,out var lengths);
                Assert(Math.Abs(areas[kind.Id]-Math.PI)<1e-7 && Math.Abs(lengths[kind.Id]-13.46)<1e-7,
                    "Manager keeps linear and area quantities separate.");
                PointScheduleExcel.Write(Path.Combine(Environment.CurrentDirectory,"ground-mixed.xlsx"),data);
            }
            using (var tx=db.TransactionManager.StartTransaction())
            {
                ((Line)tx.GetObject(axisId,OpenMode.ForWrite)).EndPoint=lineStart+Vector3d.XAxis*18400;
                tx.Commit();
            }
            ed.Command("LC_TEST_REFRESH");
            using (var tx=db.TransactionManager.StartOpenCloseTransaction())
            {
                var mark=(MLeader)tx.GetObject(length,OpenMode.ForRead);
                using(var text=mark.MText)
                    Assert(text.Contents.Contains("18.4"), "Update length from edited geometry.");
            }
        }

        private static bool MatchesIcon(Transaction tx, Database db, Cell cell, PointScheduleRow row)
        {
            var icon = (BlockTableRecord)tx.GetObject(cell.BlockTableRecordId, OpenMode.ForRead);
            var nested = icon.Cast<ObjectId>().Select(id => tx.GetObject(id, OpenMode.ForRead)).OfType<BlockReference>().Single();
            var sample = (BlockReference)Drawing.Find(db, tx, row.Sample, Drawing.Model(db, tx).ObjectId);
            return nested.BlockTableRecord.Handle.ToString() == row.Definition &&
                (nested.LayerId == sample.LayerId || sample.LayerId == db.LayerZero && nested.Layer.StartsWith("-0LS 图例-0层-")) &&
                (nested.Color.Equals(sample.Color) || sample.Color.IsByBlock && nested.ColorIndex == 7);
        }

        [CommandMethod("LANDCAD_SMOKE", CommandFlags.Modal)]
        public void Test()
        {
            var doc = Application.DocumentManager.MdiActiveDocument;
            var db = doc.Database;
            var ed = doc.Editor;
            var log = Path.Combine(Environment.CurrentDirectory, "landscape-smoke-result.txt");
            try
            {
                var removed = new[] { "LANDCAD_CHECK", "LANDCAD_REBIND", "LANDCAD_LABELANGLE", "LANDCAD_REFRESH" };
                var commands = typeof(Commands).GetMethods().SelectMany(method => method.CustomAttributes)
                    .Where(attr => attr.AttributeType == typeof(CommandMethodAttribute))
                    .SelectMany(attr => attr.ConstructorArguments).Select(arg => arg.Value as string).ToArray();
                Assert(!commands.Intersect(removed).Any() && commands.Contains("LANDCAD_CHECKAREALABEL") &&
                    commands.Contains("LANDCAD_REFRESHPOINTTABLE") && commands.Contains("LANDCAD_REFRESHAREATABLE"),
                    "Remove old plot commands and keep scoped actions.");
                ed.Command("LANDCAD_SETUP", 1.0, 100.0, 2.5);
                using (var tx = db.TransactionManager.StartOpenCloseTransaction())
                {
                    var settings = Drawing.ReadSettings(db, tx);
                    Assert(settings.AlongSpacing == 4500 && settings.AlongOffset == 2000, "Fresh drawings need array and offset defaults.");
                    Assert(settings.LabelPathColor == 7, "Fresh and legacy settings without a line color must use white.");
                }
                ed.Command("LANDCAD_POINT", "T01", "Tree", "3m", "ET", "", 3.0,
                    Pt(20000, 0), Pt(24000, 0), "", "Yes");
                Assert(Count(db, Drawing.Point) == 2, "Point placement must produce two registered blocks.");
                var path = Append(db, new Line(Pt(30000, 0), Pt(42000, 0)));
                var sample = Items(db, Drawing.Point).First();
                ed.Command("LANDCAD_ALONG", sample, "", "", path);
                using (var tx = db.TransactionManager.StartTransaction())
                {
                    var firstArray = Items(db, Drawing.Point)
                        .Select(id => (BlockReference)tx.GetObject(id, OpenMode.ForRead)).Where(block => block.Position.X >= 30000).ToArray();
                    Assert(firstArray.Select(block => block.Position.X).OrderBy(x => x).SequenceEqual(new double[] { 30000, 34500, 39000 }),
                        "Accepting the new default must place at 4500 intervals.");
                    foreach (var block in firstArray) { block.UpgradeOpen(); block.Erase(); }
                    tx.Commit();
                }
                ed.Command("LANDCAD_ALONG", sample, 3000.0, "", path);
                using (var tx = db.TransactionManager.StartTransaction())
                {
                    var positions = Items(db, Drawing.Point).Select(id => ((BlockReference)tx.GetObject(id, OpenMode.ForRead)).Position).ToList();
                    Assert(Enumerable.Range(0,5).All(i => positions.Contains(Pt(30000 + i * 3000,0))), "Numeric spacing positions.");
                }
                ed.Command("LANDCAD_ALONG", sample, Pt(0,0), Pt(1800,2400), "", path);
                Assert(Count(db, Drawing.Point) == 7, "A 12m path spaced every 3m must add five plants.");
                var tree = Items(db, Drawing.Point).First();
                ObjectId legacy;
                using (var tx = db.TransactionManager.StartTransaction())
                {
                    var original = (BlockReference)tx.GetObject(tree, OpenMode.ForRead);
                    legacy = Drawing.Append(Drawing.Model(db, tx), tx,
                        new BlockReference(Pt(27000, 0), original.BlockTableRecord), db.LayerZero).ObjectId;
                    tx.Commit();
                }
                var bend = new Polyline();
                bend.AddVertexAt(0, new Point2d(0,20000),0,0,0);
                bend.AddVertexAt(1, new Point2d(2000,20000),0,0,0);
                bend.AddVertexAt(2, new Point2d(2000,24000),0,0,0);
                var bendId = Append(db,bend);
                ed.Command("LANDCAD_ALONG", sample, Pt(0,0), Pt(1800,2400), "", bendId);
                using (var tx = db.TransactionManager.StartTransaction())
                {
                    var found = Items(db, Drawing.Point).Select(id => (BlockReference)tx.GetObject(id,OpenMode.ForRead))
                        .Where(r => r.Position.Y >= 20000).ToArray();
                    Assert(found.Length == 3 && new[] { Pt(0,20000), Pt(2000,21000), Pt(2000,24000) }.All(pt => found.Any(r => r.Position == pt)),
                        "Two picked points must measure 3000 along a bent path.");
                    foreach (var copy in found) { copy.UpgradeOpen(); copy.Erase(); }
                    tx.Commit();
                }
                ed.Command("LANDCAD_ADOPT", SelectionSet.FromObjectIds(new[] { legacy }), "", "T01", "Tree", "3m", "ET", "Yes");
                Assert(Count(db, Drawing.Point) == 8, "An old block must be counted once.");
                ed.Command("LANDCAD_LABEL", SelectionSet.FromObjectIds(new[] { tree }), "", Pt(20000, 2500));
                Assert(Count(db, Drawing.Label) == 1, "A single leader must be created.");

                var outer = Append(db, Rect(0, 0, 3000, 4000));
                var inner = Append(db, Rect(1000, 1000, 1000, 1000));
                AddArea(ed, "LANDCAD_BEDOUTLINE", outer, inner, "M01", "Ground cover", "Bed", "Plants", 2.5, "", "Yes");
                var paving = Append(db, Rect(10000, 0, 5000, 2000));
                var pavingHole = Append(db, Rect(12000, 500, 2000, 1000));
                AddArea(ed, "LANDCAD_PAVECLI", paving, pavingHole, "P01", "Stone", "", "Yes");
                using (var tx = db.TransactionManager.StartTransaction())
                using (var survey = Survey.Read(db, tx, Drawing.Model(db, tx), Drawing.ReadSettings(db, tx)))
                {
                    var bed = survey.Items.Values.Single(item => item.Item.Role == Drawing.PlantArea);
                    var pavement = survey.Items.Values.Single(item => item.Item.Role == Drawing.PavingArea);
                    Assert(bed.Issue == null && Math.Abs(bed.Area - 11) < 1e-8 && bed.Quantity == 28, "Plant area must be 11m² and 28 plants.");
                    Assert(pavement.Issue == null && Math.Abs(pavement.Area - 8) < 1e-8, "Paving must be 8m².");
                }

                var lawn = Append(db, Rect(0,8000,2000,2000));
                ed.Command("LANDCAD_BEDOUTLINE", lawn, "No", "M02", "Lawn", "", "Lawn", "Area", "", "Yes");
                var second = Append(db, Rect(4000,8000,2000,2000));
                ed.Command("LANDCAD_EXTRACTBEDS", SelectionSet.FromObjectIds(new[] { lawn, second }), "");
                Assert(Count(db, Drawing.Temporary) == 2, "Extracted rings need cleanup tags.");
                using (var tx = db.TransactionManager.StartTransaction())
                {
                    var model = Drawing.Model(db, tx);
                    var settings = Drawing.ReadSettings(db, tx);
                    Assert(settings.GroundAreaPrecision == 1, "Default ground area precision must be one digit.");
                    Drawing.Append(model, tx, new Circle(Pt(1000,9000), Vector3d.ZAxis, 50), db.LayerZero);
                    using (var picker = new ClosedAreaPicker(ed, tx, model, settings, true))
                    {
                        var hit = picker.At(Pt(1000,9000));
                        Assert(hit != null && Drawing.ReadItem(hit,tx,settings)?.Role == Drawing.Temporary &&
                            picker.At(Pt(200,200)) == null, "Ignore ordinary curves and formal beds in temporary mode.");
                    }
                }
                using (var tx = db.TransactionManager.StartTransaction())
                {
                    var model = Drawing.Model(db,tx);
                    var legacyRing = (Polyline)Drawing.Append(model,tx,Rect(8000,8000,2000,2000),
                        Drawing.Layer(db,tx,"绿化-临时闭合边界",0xff0000));
                    Drawing.SaveItem(legacyRing,new DrawingItem { Role = Drawing.Temporary },tx,Drawing.ReadSettings(db,tx));
                    tx.Commit();
                }
                using (var original = ed.GetCurrentView())
                using (var view = ed.GetCurrentView())
                {
                    view.CenterPoint = new Point2d(3000,9000);
                    view.Height = 12000;
                    view.Width = 22000;
                    ed.SetCurrentView(view);
                    ed.Command("LANDCAD_CLEAN", "_W", Pt(-500,7500), Pt(2500,10500), "");
                    Assert(Count(db, Drawing.Temporary) == 2 && !lawn.IsErased && !second.IsErased,
                        "Window cleanup must only remove the enclosed extracted ring.");
                    ed.SetCurrentView(original);
                }
                ObjectId rawRing, ordinary;
                using (var tx = db.TransactionManager.StartTransaction())
                {
                    var model = Drawing.Model(db,tx);
                    var layer = Drawing.Layer(db,tx,"绿化-提取封闭线",0xff0000);
                    var ring = Rect(12000,8000,2000,2000);
                    ring.ColorIndex = 10;
                    rawRing = Drawing.Append(model,tx,ring,layer).ObjectId;
                    ordinary = Drawing.Append(model,tx,Rect(16000,8000,2000,2000),layer).ObjectId;
                    tx.Commit();
                }
                var singleBed = Items(db, Drawing.Temporary).First();
                ed.Command("LANDCAD_CLEAN", SelectionSet.FromObjectIds(new[] { ordinary }),
                    SelectionSet.FromObjectIds(new[] { singleBed }), "");
                Assert(singleBed.IsErased && !ordinary.IsErased && Count(db, Drawing.Temporary) == 1, "Single cleanup");
                ed.Command("LANDCAD_CLEAN", "A");
                Assert(rawRing.IsErased && !ordinary.IsErased,"Recognize 0.5.22 red rings and keep other lines on their layer.");
                Assert(Count(db, Drawing.Temporary) == 0 && Count(db, Drawing.PlantArea) == 2 && !lawn.IsErased && !second.IsErased,
                    "All cleanup must preserve both formal plant areas and source polylines.");
                ed.Command("LANDCAD_CLEAN"); // empty drawing must not wait for selection
                ed.Command("LANDCAD_TABLE", "Combined", "All", Pt(50000, 12000));
                ed.Command("LANDCAD_TABLE", "Paving", "All", Pt(50000, 0));
                Assert(Count(db, Drawing.Table) == 2, "Two native tables must be created.");
                var formalPaving = Items(db, Drawing.PavingArea).Single();
                using (var tx = db.TransactionManager.StartTransaction())
                {
                    var settings = Drawing.ReadSettings(db, tx);
                    var boundary = (Polyline)tx.GetObject(formalPaving, OpenMode.ForRead);
                    var item = Drawing.ReadItem(boundary, tx, settings);
                    var fill = (Hatch)Drawing.Find(db, tx, item.Hatch, boundary.OwnerId);
                    Assert(item.Code == "P01" && fill.Associative,
                        "Paving must keep an associative native pattern.");
                }

                TestLibrary(ed, db);

                ed.Command("LANDCAD_POINT", "C01", "Cancelled", "", "ET", "", 1.0, Pt(20000, 6000), "", "No");
                Assert(Count(db, Drawing.Point) == 8, "Declining a placement batch must leave the drawing unchanged.");
                using (var tx = db.TransactionManager.StartTransaction())
                {
                    var block = (BlockReference)tx.GetObject(tree, OpenMode.ForWrite);
                    block.Position = Pt(20000, 200);
                    tx.Commit();
                }
                ed.Command("LANDCAD_SCALE", 200.0);
                ed.Command("LC_TEST_REFRESH");
                var labelId = Items(db, Drawing.Label).Single();
                using (var tx = db.TransactionManager.StartTransaction())
                {
                    var label = (MLeader)tx.GetObject(labelId, OpenMode.ForRead);
                    Assert(label.GetFirstVertex(0).DistanceTo(Pt(20000, 200)) < 1e-7, "Leader must follow moved plant.");
                    Assert(Math.Abs(label.TextHeight - 500) < 1e-7, "Leader height must reflect independent scale 1:200.");
                    var tables = Items(db, Drawing.Table);
                    Assert(tables.SelectMany(id => ReadCells((Table)tx.GetObject(id, OpenMode.ForRead))).Contains("28"),
                        "The refreshed planting table must contain the computed quantity.");
                    var layers = (LayerTable)tx.GetObject(db.LayerTableId, OpenMode.ForRead);
                    Assert(layers.Has("-0LS 绿化-常绿乔木"), "A point must use the exact -0LS prefix.");
                    var layer = (LayerTableRecord)tx.GetObject(layers["-0LS 绿化-临时闭合边界"], OpenMode.ForRead);
                    Assert(!layer.IsPlottable, "Temporary boundaries must be on a nonplotting layer.");
                }
                var saved = Path.Combine(Environment.CurrentDirectory, "landscape-smoke-saved.dwg");
                db.SaveAs(saved, DwgVersion.Current);
                using (var opened = new Database(false, true))
                {
                    opened.ReadDwgFile(saved, FileOpenMode.OpenForReadAndAllShare, false, null);
                    opened.CloseInput(true);
                    Assert(Count(opened, Drawing.Point) == 8 && Count(opened, Drawing.Table) == 2 &&
                           Count(opened, Drawing.Label) == 1, "Reopened DWG must retain drawing records and native outputs.");
                    using (var tx = opened.TransactionManager.StartOpenCloseTransaction())
                    {
                        var settings = Drawing.ReadSettings(opened,tx);
                        Assert(settings.AlongSpacing == 3000 && settings.AlongOffset == 2000,
                            "Remembered array spacing must survive saving and reopening.");
                    }
                }
                var small = Append(db, Rect(80000, 0, 2000, 2000));
                var larger = Append(db, Rect(90000, 0, 5000, 4000));
                var island = Append(db, Rect(90500, 500, 1000, 1000));
                ed.Command("LANDCAD_BEDOUTLINE", small, "No", "M03", "Shrub", "", "Bed", "Area", "", "Yes");
                AddArea(ed, "LANDCAD_BEDOUTLINE", larger, island, "M03", "Shrub", "Bed", "Area", "", "Yes");
                using (var tx = db.TransactionManager.StartTransaction())
                using (var survey = Survey.Read(db, tx, Drawing.Model(db, tx), Drawing.ReadSettings(db, tx)))
                {
                    var newBeds = survey.Items.Values.Where(x => x.Item.Code == "M03").OrderBy(x => x.Area).ToArray();
                    Assert(newBeds.Length == 2 && Math.Abs(newBeds[0].Area - 4) < 1e-7 && Math.Abs(newBeds[1].Area - 19) < 1e-7,
                        "Manual outlines must deduct the island.");
                }
                TestRebind(ed, db, labelId, tree, legacy, outer, formalPaving);
                TestAlongOptions(ed, db);
                TestReplace(ed, db);
                TestPlantLabel(ed, db);
                TestPointLabel(ed, db);
                TestChainLabel(ed, db);
                TestBlockBasePoint(ed, db);
                TestScopedOutputs(ed, db);
                TestPointSchedule(ed, db);
                LabelEditProbe.CheckNativeStretch(ed, db);
                LabelEditProbe.CheckSmartAlignment();
                TestBlockFinder(db);
                TestClosedArea(ed, db);
                TestExtractBeds(ed, db);
                TestBedReferences(ed,db);
                TestGroundTable(ed, db);
                TestPaving(db,ed);
                TestLoft(db,ed);
                TestBorder(db,ed);
                BorderJointProbe.Test();
                TestBatchAreas(ed,db);
                TestLinePatterns(db);
                TestPatternGrips(db,ed);
                TestPavingHoles(db,ed);
                TestTrim(db,ed);
                TestMaterials(db,ed);
                TestLayerMapping(db);
                TestPointAudit(db);
                File.WriteAllText(log, "PASS: plot command removal, layer mapping, point name/count, missing and partial chain, green material leaders, view diagonal and alignment, eight column material schedule, material xlsx, change, table all/single/update, material category and specification filters, split material alignment, material library, variant identity and layouts, trim, restore, line grip cycle, crossing cuts, paving add/patch holes, native hatch, line pattern grips, copy, stretch, round trip, 26 DWG line patterns, width, sides, repeats, circular and mixed paths, dense area leader clearance, rotated cursor alignment, batch area labels, baseline-aligned multi-course joints, border path, corner joints, nested hatches, paving native stretch, loft, arcs, edge style, PAT decoding, paving module grips, rebase, copied instance, nonplot borders, 10 paving patterns, extraction, spacing, islands, separate text styles, ground brush, length, mixed quantities, finder, area schedule direct/V/E/T, update selected/all, shared headers, Excel and old columns, horizontal completion, selected leader scaling, temporary repeated picks/window/single A cleanup, planar extraction, gap limits, nesting, repeat selection, nested closed-area picking and three-point area label, placement, grips, native STRETCH, finder groups, and the four point schedule scopes with formatting, linked data, export and refresh.");
                ed.WriteMessage("\nLANDSCAPE_SMOKE_PASS");
            }
            catch (System.Exception error)
            {
                File.WriteAllText(log, "FAIL: " + error);
                ed.WriteMessage("\nLANDSCAPE_SMOKE_FAIL " + error);
            }
        }

        private static ObjectId[] pickedScope;

        [CommandMethod("LC_TEST_AUDIT_SCOPE")]
        public void PickAuditScope()
        {
            pickedScope=Commands.SelectAuditScope(Application.DocumentManager.MdiActiveDocument.Editor);
        }

        private static void TestLayerMapping(Database db)
        {
            using(var tx=db.TransactionManager.StartTransaction())
            {
                var data=LayerMapping.Load(db,tx);
                var profile=data.Templates[0];
                var tree=profile.Rows.Single(r=>r.Role=="绿化-常绿乔木");
                tree.Target="LS-TEST-TREE";
                tree.Weight=25;
                tree.Color=-103;
                var note=profile.Rows.Single(r=>r.Role=="绿化-乔木标注");
                note.Target="0";
                var edge=profile.Rows.Single(r=>r.Role==LayerMapping.Edge);
                edge.Target="LS-TEST-EDGE";
                var original=((LayerTableRecord)tx.GetObject(db.LayerZero,OpenMode.ForRead)).Color.ColorIndex;
                LayerMapping.Apply(db,tx,data);
                var id=Drawing.PointLayer(db,tx,"ET");
                var layer=(LayerTableRecord)tx.GetObject(id,OpenMode.ForRead);
                Assert(layer.Name==tree.Target && (int)layer.LineWeight==25 && layer.Color.ColorIndex==3,"create mapped layer");
                Assert(Drawing.LabelLayer(db,tx,new DrawingItem{Role=Drawing.Point,Category="ET"})==db.LayerZero &&
                    ((LayerTableRecord)tx.GetObject(db.LayerZero,OpenMode.ForRead)).Color.ColorIndex==original,"preserve existing layer style");
                var boundary=PavingModule.EdgeStyle(db,tx,Drawing.ReadSettings(db,tx),out _);
                var control=(LayerTableRecord)tx.GetObject(boundary,OpenMode.ForRead);
                Assert(control.Name==edge.Target && !control.IsPlottable,"mapped nonplot boundary");
                tx.Commit();
            }
            using(var tx=db.TransactionManager.StartOpenCloseTransaction())
                Assert(LayerMapping.Name(db,tx,"绿化-常绿乔木")=="LS-TEST-TREE","reload template");
            var saved=Path.Combine(Environment.CurrentDirectory,"landscape-layer-map.dwg");
            db.SaveAs(saved,DwgVersion.Current);
            using(var reopened=new Database(false,true))
            {
                reopened.ReadDwgFile(saved,FileOpenMode.OpenForReadAndAllShare,false,null);
                reopened.CloseInput(true);
                using(var tx=reopened.TransactionManager.StartOpenCloseTransaction())
                    Assert(LayerMapping.Name(reopened,tx,"绿化-常绿乔木")=="LS-TEST-TREE","DWG layer mapping persistence");
            }
        }

        private static void TestPointAudit(Database db)
        {
            var source=Items(db,Drawing.Point).First();
            using(var tx=db.TransactionManager.StartTransaction())
            {
                var model=Drawing.Model(db,tx);
                var settings=Drawing.ReadSettings(db,tx);
                var original=(BlockReference)tx.GetObject(source,OpenMode.ForRead);
                var plant=Drawing.ReadItem(original,tx,settings);
                BlockReference Add(int i)
                {
                    var copy=new BlockReference(Pt(990000+i*5000,60000),original.BlockTableRecord);
                    Drawing.Append(model,tx,copy,db.LayerZero);
                    Drawing.SaveItem(copy,plant,tx,settings);
                    return copy;
                }
                var a=Add(1);var b=Add(2);var c=Add(3);
                var spec=new DrawingItem{Role=Drawing.Label,LabelPlacement=LabelPlacement.ViewAligned,CenterChain=true,
                    Sources=new[]{a.Handle.ToString(),b.Handle.ToString()}};
                var leader=Commands.CreateViewLabel(db,tx,model,settings,spec,plant,b.Position,Pt(1001000,61000),
                    Pt(1008000,61000),Vector3d.XAxis,"Wrong 5");
                var path=new Polyline();
                path.AddVertexAt(0,new Point2d(a.Position.X,a.Position.Y),0,0,0);
                path.AddVertexAt(1,new Point2d(b.Position.X,b.Position.Y),0,0,0);
                Drawing.Append(model,tx,path,leader.LayerId);
                PolylineLabelLink.Bind(leader,path,tx);
                var found=Commands.AuditPoints(db,tx,new[]{a.ObjectId,c.ObjectId});
                Assert(found.Length==2 && found.Single(r=>r.Missing).Key==c.ObjectId,"unmarked plant");
                var group=found.Single(r=>!r.Missing);
                Assert(group.Plants.Length==2 && group.Marked==5,"partial chain selection");
                Commands.CorrectPointLabel(db,tx,group);
                Assert(Commands.AuditPoints(db,tx,null).Single(r=>r.Leader==leader.ObjectId).Issue==null,"group repaired");
                b.Erase();
                var reduced=Commands.AuditPoints(db,tx,new[]{leader.ObjectId}).Single();
                Assert(reduced.Plants.Length==1 && reduced.CanUpdate,"missing chain source");
                Commands.CorrectPointLabel(db,tx,reduced);
                Assert(!leader.IsErased && path.IsErased && Commands.AuditPoints(db,tx,new[]{a.ObjectId}).Single().Issue==null,
                    "convert reduced chain to single label");
            }
        }

        [CommandMethod("LC_TEST_MATERIAL_DIAGONAL")]
        public void CheckDiagonalMaterial()
        {
            var doc=Application.DocumentManager.MdiActiveDocument;
            var db=doc.Database;
            using(var tx=db.TransactionManager.StartTransaction())
            {
                var settings=Drawing.ReadSettings(db,tx);
                var m=MaterialBook.Read(db,tx).Rows.First();
                var label=new DrawingItem{Role=Drawing.Label,LabelPlacement=LabelPlacement.ViewAligned,
                    Material=m,MaterialLayout=0,Sources=Array.Empty<string>()};
                Commands.CreateInteractiveLabel(doc.Editor,db,tx,Drawing.Model(db,tx),settings,label,
                    new DrawingItem{Role=Drawing.PavingArea},Pt(880000,240000),Commands.MaterialContents(m,0),true);
                tx.Commit();
            }
        }

        private static void TestMaterials(Database db,Editor ed)
        {
            var marks=new System.Collections.Generic.List<ObjectId>();
            using(var tx=db.TransactionManager.StartTransaction())
            {
                var book=MaterialBook.Examples();
                var a=book.Rows[0];
                var b=book.Rows[1];
                var keys=new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);
                Assert(MaterialBook.Check(a,keys)==null && MaterialBook.Check(b,keys)==null &&
                    a.Family==b.Family && a.Id!=b.Id && a.Spec!=b.Spec,"material specification key");
                var dupe=a.Copy();
                dupe.Spec=dupe.Spec.Replace("×"," x ");
                Assert(MaterialBook.Check(dupe,keys)!=null,"material duplicate");
                dupe.Color="Dark";
                Assert(MaterialBook.Check(dupe,keys)==null && dupe.Family!=a.Family,"material color");
                Assert(a.Matches(a.Type,"芝麻灰 600x300") && !a.Matches("木材",""),"material search");
                Assert(book.Families(null,"").Count()==7 && book.Families("天然石材","").Count()==3,
                    "Material picker lists one row per family within each category");
                var sizes=book.Families("天然石材","灰 600x300").Single();
                Assert(sizes.Length==2 && sizes[0].Id==a.Id && sizes[1].Id==b.Id &&
                    !book.Families("铺装砖","芝麻灰").Any() &&
                    book.Families(null,"600x300x50").Single().Single().Id==b.Id,
                    "Material picker combines category, search and specification selection");
                book.Layout=2;book.LastId=b.Id;
                book.Save(db,tx);
                var saved=MaterialBook.Read(db,tx);
                Assert(saved.Rows.Count==book.Rows.Count && saved.Rows[1].Id==saved.LastId &&
                    saved.Rows[1].Spec==b.Spec && saved.Layout==2,"DWG material round trip");
                string description="芝麻灰火烧面花岗岩";
                var partial=a.Copy();
                partial.Spec="";
                partial.Finish=" ";
                Assert(Commands.MaterialContents(partial,1)=="芝麻灰花岗岩","omit blank finish and spec");
                partial.Finish=" 火烧面 ";
                partial.Color=null;
                Assert(Commands.MaterialContents(partial,0)=="火烧面花岗岩","omit missing color");
                Assert(Commands.MaterialContents(a,0)==a.Spec+" "+description &&
                    Commands.MaterialContents(a,1)==a.Spec+"\\P"+description &&
                    Commands.MaterialContents(a,2)==description+"\\P"+a.Spec,"material layout");
                var file=Path.Combine(Environment.CurrentDirectory,"materials.xlsx");
                MaterialExcel.Write(file,book.Rows);
                var imported=MaterialExcel.Read(file);
                Assert(imported.Select(r=>r.Key).SequenceEqual(book.Rows.Select(r=>r.Key)) &&
                    imported.Last().Unit=="m" && imported[0].Notes==a.Notes && imported[0].Id!=a.Id,"material xlsx");
                var settings=Drawing.ReadSettings(db,tx);
                if(string.IsNullOrEmpty(settings.ProjectId)) Drawing.SaveSettings(db,tx,settings);
                var model=Drawing.Model(db,tx);
                var right=Vector3d.XAxis.RotateBy(0.57,Vector3d.ZAxis);
                var up=Vector3d.ZAxis.CrossProduct(right);
                var origin=Pt(220,350);
                foreach(int sx in new[]{-1,1})
                foreach(int sy in new[]{-1,1})
                {
                    var peer=origin+up*(101*sy)+right*500;
                    var align=new LabelGripAlignment(1,new[]{origin,origin,origin},right,right,3,new[]{peer});
                    var free=align.ResolveDiagonal(origin+right*(120*sx)+up*(40*sy));
                    var snap=align.ResolveDiagonal(origin+right*(120*sx)+up*(80*sy));
                    var ray=right*sx+up*sy;
                    Assert(!free.Guide.HasValue && free.Position.DistanceTo(origin+ray*80)<1e-6 &&
                        snap.Guide.HasValue && snap.Position.DistanceTo(origin+ray*101)<1e-6,"view 45 and align");
                }
                var bend=Pt(1100,900);
                foreach(int layout in new[]{1,2})
                {
                    var label=new DrawingItem{Role=Drawing.Label,LabelPlacement=LabelPlacement.ViewAligned,
                        Material=a,MaterialLayout=layout,Sources=Array.Empty<string>()};
                    var leader=Commands.CreateViewLabel(db,tx,model,settings,label,new DrawingItem{Role=Drawing.PavingArea},
                        Pt(0,0),bend,Pt(5500,900),Vector3d.XAxis,Commands.MaterialContents(a,layout));
                    Assert(leader.LeaderLineColor.ColorIndex==3,"green material leader");
                    marks.Add(leader.ObjectId);
                    foreach(double sign in new[]{1d,-1d,1d})
                    {
                        var axis=ViewLabelGeometry.Axis(leader);
                        var end=bend+axis*sign*6200;
                        ViewLabelGeometry.SetEnd(leader,0,end);
                        CheckSplit(leader,end,sign);
                        var rotated=axis.RotateBy(.3,Vector3d.ZAxis);
                        ViewLabelGeometry.RotateAtBend(leader,0,rotated,sign*6200);
                        CheckSplit(leader,bend+rotated*sign*6200,sign);
                    }
                }
                dupe.Color=dupe.Finish=dupe.Spec="";dupe.Name="A{B}";
                Assert(Commands.MaterialContents(dupe,2)=="A\\{B\\}","material escaping");
                tx.Commit();
            }
            var existing=Items(db,Drawing.Table);
            var position=Pt(880000,0);
            ed.Command("LANDCAD_PAVETABLE","A",position);
            var id=Items(db,Drawing.Table).Except(existing).Single();
            void Verify(int rows,int count)
            {
                using(var tx=db.TransactionManager.StartOpenCloseTransaction())
                {
                    var t=(Table)tx.GetObject(id,OpenMode.ForRead);
                    var spec=Drawing.ReadItem(t,tx,Drawing.ReadSettings(db,tx));
                    Assert(Commands.IsEditableSchedule(spec) && Commands.IsMaterialSchedule(spec) &&
                        t.Rows.Count==rows+2 && t.Columns.Count==8 && spec.MaterialRows.Count==rows &&
                        t.Cells[1,7].TextString=="备注" && spec.Sources.Length==count && t.Position.DistanceTo(position)<1e-6 &&
                        t.Cells[2,3].Alignment==CellAlignment.MiddleCenter,"material schedule "+rows+"/"+count);
                }
            }
            Verify(1,2);
            using(var tx=db.TransactionManager.StartTransaction())
            {
                var legacy=(Table)tx.GetObject(id,OpenMode.ForWrite);
                legacy.InsertColumns(7,legacy.Columns[6].Width,1);
                legacy.Cells[1,7].TextString="标注数";
                var leader=(MLeader)tx.GetObject(marks.First(),OpenMode.ForRead);
                var end=ViewLabelGeometry.End(leader,0);
                var settings=Drawing.ReadSettings(db,tx);
                var replacement=MaterialBook.Read(db,tx).Rows[6];
                leader.UpgradeOpen();
                leader.LeaderLineColor=Autodesk.AutoCAD.Colors.Color.FromColorIndex(Autodesk.AutoCAD.Colors.ColorMethod.ByAci,1);
                Commands.ReplaceMaterial(leader,tx,settings,replacement);
                Assert(leader.LeaderLineColor.ColorIndex==3,"replacement restores green");
                CheckSplit(leader,end,1);
                Assert(Drawing.ReadItem(leader,tx,settings).Material.Id==replacement.Id &&
                    leader.MText.Contents.Contains(replacement.Description),"replace material and preserve end");
                tx.Commit();
            }
            ed.Command("LANDCAD_PAVETABLE","A","M",id);
            Verify(2,2);
            ed.Command("LANDCAD_PAVETABLE",SelectionSet.FromObjectIds(new[]{marks.Last()}),"","M",id);
            Verify(1,1);
            DrawingItem edited;
            using(var tx=db.TransactionManager.StartOpenCloseTransaction())
            {
                edited=Drawing.ReadItem((Table)tx.GetObject(id,OpenMode.ForRead),tx,Drawing.ReadSettings(db,tx));
                edited.MaterialRows[0].Notes="测试备注";
            }
            Commands.SaveMaterialSchedule(db,edited,id,Point3d.Origin);
            using(var tx=db.TransactionManager.StartOpenCloseTransaction())
            {
                var t=(Table)tx.GetObject(id,OpenMode.ForRead);
                Assert(t.Cells[2,7].TextString=="测试备注","table edit");
            }
            ed.Command("LANDCAD_PAVETABLE",SelectionSet.FromObjectIds(marks.ToArray()),"","M",id);
            Verify(2,2);
            ed.Command("_.COPY",SelectionSet.FromObjectIds(new[]{marks.Last()}),"","_non",Pt(0,0),"_non",Pt(30000,0),"");
            ed.Command("LANDCAD_PAVETABLE","A","M",id);
            using(var tx=db.TransactionManager.StartOpenCloseTransaction())
            {
                var t=(Table)tx.GetObject(id,OpenMode.ForRead);
                var saved=Drawing.ReadItem(t,tx,Drawing.ReadSettings(db,tx));
                Assert(saved.Sources.Length==3 && saved.MaterialRows.Count==2,"copied material included");
            }
            var before=Items(db,Drawing.Label);
            ed.Command("LC_TEST_MATERIAL_DIAGONAL",Pt(882000,241000),"");
            var diagonal=Items(db,Drawing.Label).Except(before).Single();
            using(var tx=db.TransactionManager.StartOpenCloseTransaction())
            {
                var leader=(MLeader)tx.GetObject(diagonal,OpenMode.ForRead);
                var segment=leader.GetVertex(0,1)-leader.GetFirstVertex(0);
                var tail=ViewLabelGeometry.End(leader,0)-leader.GetVertex(0,1);
                Assert(Math.Abs(Math.Abs(segment.X)-Math.Abs(segment.Y))<1e-6 && segment.Length>1 &&
                    Math.Abs(tail.Y)<1e-6 && tail.Length>1 && leader.LeaderLineColor.ColorIndex==3,
                    "45 degree leader with default horizontal tail");
            }
        }

        private static void CheckSplit(MLeader leader,Point3d end,double side)
        {
            var axis=ViewLabelGeometry.Axis(leader);
            var up=Vector3d.ZAxis.CrossProduct(axis);
            Assert(ViewLabelGeometry.SplitText(leader) && ViewLabelGeometry.End(leader,0).DistanceTo(end)<1e-6 &&
                leader.TextAlignmentType==(side<0?TextAlignmentType.LeftAlignment:TextAlignmentType.RightAlignment),
                "Material label should follow the outer end");
            using(var text=leader.MText)
            {
                var corners=text.GetBoundingPoints().Cast<Point3d>().Select(c=>c-end).ToArray();
                Assert(Math.Abs(corners.Max(c=>c.DotProduct(axis)*side))<1e-6 &&
                    Math.Abs(corners.Average(c=>c.DotProduct(up)))<1e-6,
                    "Spec and name must straddle the tail and align at the same end.");
            }
        }

        private static void TestTrim(Database db,Editor ed)
        {
            for(int i=0;i<3;i++)
            using(var tx=db.TransactionManager.StartTransaction())
            using(var path=new Polyline())
            using(var cutter=new Line(Pt(2500,-2400),Pt(2500,2400)))
            {
                path.AddVertexAt(0,new Point2d(0,0),0,0,0);
                path.AddVertexAt(1,new Point2d(6000,0),0,0,0);
                var model=Drawing.Model(db,tx);
                var settings=Drawing.ReadSettings(db,tx);
                var item=new DrawingItem{Role=Drawing.PavingArea,Name="Trim",Code="Trim",Pattern="Grid",
                    PavingLines=PavingPattern.Preset(0,400,200).ToArray(),PatternScale=1};
                BlockReference b;
                if(i==2)
                {
                    item.Border=BorderDesign.Default(1);
                    item.Border.Edges=true;
                    BorderGeometry.Layer(db,tx,item.Border.LineLayer);
                    b=PavingModule.Create(db,tx,model,settings,item,new System.Collections.Generic.List<Polyline>{path},db.LayerZero);
                }
                else
                {
                    if(i==1) Commands.WriteLoft(db,tx,model,settings,item,path,1200,0,db.LayerZero);
                    else using(var outline=Rect(0,-600,6000,1200))
                        Commands.WritePaving(db,tx,model,settings,item,outline,Array.Empty<Curve>(),db.LayerZero);
                    b=(BlockReference)Drawing.Find(db,tx,item.Owner,model.ObjectId);
                }
                var before=PavingGrips.Positions(b,item);
                PavingClip.Trim(b,tx,cutter,Pt(5100,100));
                var saved=Drawing.PavingRecord(b,tx);
                Assert(saved.TrimRegions.Length==1 && before.SequenceEqual(PavingGrips.Positions(b,saved)),"Trim preserves rail grips "+i);
                using(var net=PavingModule.WorldRegion(b,saved))
                    Assert(Math.Abs(net.Area-2500*(i==2?500:1200))<.1,"Trim net "+i+" "+net.Area);
                var def=(BlockTableRecord)tx.GetObject(b.BlockTableRecord,OpenMode.ForRead);
                int controls=0,art=0;
                foreach(ObjectId id in def)
                {
                    var piece=tx.GetObject(id,OpenMode.ForRead) as Entity;
                    if(piece==null || piece.IsErased) continue;
                    if(piece.Layer==PavingModule.EdgeLayer){controls++;continue;}
                    art++;
                    Assert(piece.GeometricExtents.MaxPoint.X<=2500.001,"Trimmed artwork "+i+" "+piece.GetType()+" "+piece.GeometricExtents);
                }
                Assert(art>0 && controls>0,"Trim missing artwork/control");
                saved.TrimRegions=null;
                PavingModule.Rebuild(b,tx,settings,saved);
                using(var net=PavingModule.WorldRegion(b,saved))
                    Assert(Math.Abs(net.Area-6000*(i==2?500:1200))<.1,"Restore trimmed module");
            }
        }

        [CommandMethod("LS_BLOCK_TEXT_TEST")]
        public void SharedText()
        {
            var db=Application.DocumentManager.MdiActiveDocument.Database;
            void Log(string msg)=>File.AppendAllText("report.txt",msg+Environment.NewLine);
            try
            {
                TestAttributeSettings(db);
                ObjectId text,multi,inner,outer,other,standalone,attr,direct;
                using(var tx=db.TransactionManager.StartTransaction())
                {
                    var bt=(BlockTable)tx.GetObject(db.BlockTableId,OpenMode.ForWrite);
                    var model=(BlockTableRecord)tx.GetObject(db.CurrentSpaceId,OpenMode.ForWrite);
                    BlockTableRecord Definition(string name)
                    {
                        var def=new BlockTableRecord{Name=name};
                        bt.Add(def);tx.AddNewlyCreatedDBObject(def,true);
                        return def;
                    }
                    ObjectId Add(BlockTableRecord owner,Entity e)
                    {
                        var id=owner.AppendEntity(e);tx.AddNewlyCreatedDBObject(e,true);
                        return id;
                    }
                    var leaf=Definition("TextLeaf");
                    var parent=Definition("TextParent");
                    text=Add(leaf,new DBText{Position=Pt(0,0),Height=3,TextString="old"});
                    multi=Add(leaf,new MText{Location=Pt(0,10),TextHeight=3,Contents="one"});
                    var nested=new BlockReference(Pt(5,7),leaf.ObjectId);
                    inner=Add(parent,nested);
                    var value=new AttributeReference{Tag="SPEC",TextString="attr",Position=Pt(5,9),Height=3};
                    attr=nested.AttributeCollection.AppendAttribute(value);
                    tx.AddNewlyCreatedDBObject(value,true);
                    outer=Add(model,new BlockReference(Pt(100,50),parent.ObjectId){Rotation=Math.PI/2});
                    other=Add(model,new BlockReference(Pt(200,50),parent.ObjectId));
                    standalone=Add(model,new BlockReference(Pt(300,50),leaf.ObjectId));
                    var title=new AttributeReference{Tag="TITLE",TextString="detail",Position=Pt(200,55),Height=3};
                    direct=((BlockReference)tx.GetObject(other,OpenMode.ForWrite)).AttributeCollection.AppendAttribute(title);
                    tx.AddNewlyCreatedDBObject(title,true);
                    tx.Commit();
                }
                BlockText single,paragraph,nestedValue;
                using(var tx=db.TransactionManager.StartTransaction())
                {
                    single=BlockText.Resolve(db,tx,text,new[]{inner,outer});
                    paragraph=BlockText.Resolve(db,tx,multi,new[]{standalone});
                    nestedValue=BlockText.Resolve(db,tx,attr,new[]{outer});
                    Assert(single!=null&&paragraph!=null&&nestedValue!=null,"resolve TEXT MTEXT nested attribute");
                    Assert(Pt(0,0).TransformBy(single.ToWorld).DistanceTo(Pt(93,55))<1e-6,"nested insert transform");
                    Assert(BlockText.Resolve(db,tx,text,new[]{outer})==null,"reject disconnected path");
                    Assert(BlockText.Resolve(db,tx,text,Array.Empty<ObjectId>())==null,"ignore standalone text");
                    Assert(AttributeEditor.DirectAttribute(direct,db,tx),"direct attribute for ATTIPEDIT");
                    Assert(AttributeEditor.AttributeBlock(other,db,tx)==other &&
                        AttributeEditor.AttributeBlock(direct,db,tx)==other,"EATTEDIT receives the actual attribute insert");
                    Assert(AttributeEditor.AttributeBlock(outer,db,tx).IsNull &&
                        AttributeEditor.AttributeBlock(inner,db,tx).IsNull &&
                        AttributeEditor.AttributeBlock(standalone,db,tx).IsNull,"ignore nested and non-attribute inserts");
                    var block=(BlockReference)tx.GetObject(other,OpenMode.ForWrite);
                    block.Visible=false;
                    Assert(AttributeEditor.AttributeBlock(other,db,tx).IsNull,"ignore hidden attribute insert");
                    Assert(BlockText.Resolve(db,tx,text,new[]{inner,other})==null,"ignore hidden instance");
                }
                single.Apply(db,"乔木");
                paragraph.Apply(db,@"规格\P说明");
                nestedValue.Apply(db,"new");
                using(var tx=db.TransactionManager.StartOpenCloseTransaction())
                {
                    var second=BlockText.Resolve(db,tx,text,new[]{inner,other});
                    Assert(second.Id==single.Id&&second.Definition==paragraph.Definition,"same definition");
                    Assert(((DBText)tx.GetObject(second.Id,OpenMode.ForRead)).TextString=="乔木","shared update");
                    Assert(((MText)tx.GetObject(multi,OpenMode.ForRead)).Contents==@"规格\P说明","multiline content");
                    Assert(((AttributeReference)tx.GetObject(attr,OpenMode.ForRead)).TextString=="new","nested instance data");
                }
                Log("PASS shared block text, multiline, nested attribute, transforms, visibility and settings");
                Log("PASS ATTIPEDIT direct attribute and EATTEDIT block targets");
                Log("Done");
            }catch(System.Exception ex){Log(ex.ToString());}
        }

        [CommandMethod("LC_TEST_LAYOUT_MARK")]
        public void MakeLayoutMark()
        {
            var doc=Application.DocumentManager.MdiActiveDocument;
            var db=doc.Database;
            using(var tx=db.TransactionManager.StartTransaction()){
                var settings=Commands.MaterialSettings(db,tx,true);
                var row=MaterialBook.Read(db,tx).Rows[db.TileMode?0:6];
                Commands.CreateMaterialLabel(doc.Editor,db,tx,settings,row,1,Pt(12,15),false);
                tx.Commit();
            }
        }

        [CommandMethod("LC_TEST_GUIDE_START")]
        public void AlignmentStart()
        {
            var doc=Application.DocumentManager.MdiActiveDocument;
            IndexSymbol.Guides guides;
            using(var tx=doc.Database.TransactionManager.StartOpenCloseTransaction())
                guides=new IndexSymbol.Guides(doc.Editor,doc.Database,tx,ObjectId.Null);
            var jig=new GuidePointJig("物料起点或",guides.Free());
            var point=jig.Pick(doc.Editor,allowNone:true,materialStart:true);
            File.AppendAllText("input.txt",(jig.Modify?"M":point.HasValue?"point":"end")+Environment.NewLine);
        }

        [CommandMethod("LS_GUIDE_ALIGNMENT_TEST")]
        public void GuideAlignment()
        {
            var doc=Application.DocumentManager.MdiActiveDocument;
            var db=doc.Database;
            var ed=doc.Editor;
            var snap=Application.GetSystemVariable("OSMODE");
            void Log(string message)=>File.AppendAllText("report.txt",message+Environment.NewLine);
            void Check(bool pass,string name){Assert(pass,name);Log("PASS "+name);}
            bool Same(Point3d? a,Point3d b)=>a.HasValue&&a.Value.DistanceTo(b)<1e-6;
            void Frame(){
                using(var v=ed.GetCurrentView()){
                    v.ViewDirection=Vector3d.ZAxis;v.ViewTwist=0;v.Target=Point3d.Origin;
                    v.Width=340;v.Height=240;v.CenterPoint=new Point2d(140,100);ed.SetCurrentView(v);
                }
            }
            try{
                LabelEditProbe.CheckSmartAlignment();
                Application.SetSystemVariable("OSMODE",0);
                Log("PASS original grip alignment and rotated views");
                using(var tx=db.TransactionManager.StartTransaction()){
                    Drawing.SaveSettings(db,tx,new ProjectSettings{MillimetersPerUnit=1,Scale=1,PaperTextHeight=3});
                    tx.Commit();
                }
                Frame();
                ed.Command("LC_TEST_GUIDE_START","M");
                ed.Command("LC_TEST_GUIDE_START","");
                ed.Command("LC_TEST_GUIDE_START",Pt(12,15));
                Check(File.ReadAllLines("input.txt").SequenceEqual(new[]{"M","end","point"}),"material M, space and point");
                ed.Command("LC_TEST_LAYOUT_MARK",Pt(40,65),Pt(125,65));
                ed.Command("LC_TEST_LAYOUT_MARK",Pt(65,65.2),Pt(125.2,65));
                ObjectId detailId,elevationId,cutId;
                using(var tx=db.TransactionManager.StartTransaction()){
                    var guides=new IndexSymbol.Guides(ed,db,tx,ObjectId.Null);
                    Check(guides.Bends.Count==2&&guides.Bends.Any(p=>Same(p,Pt(65,65)))&&guides.Ends.All(p=>Same(p,Pt(125,65))),"material to material");
                    var axis=Vector3d.XAxis;
                    var line=new[]{Pt(15,15),Pt(65,65),Pt(125,65)};
                    var diagonal=new GuidePointJig("",guides.Leader(1,line,axis),free:false,diagonal:true);
                    diagonal.Update(Pt(65.2,65.2));
                    Check(Same(diagonal.Position,Pt(65,65))&&diagonal.First.HasValue,"material diagonal");
                    var data=new IndexData{Kind=0,Number="1",Sheet="LD-1",Path=new double[]{20,20,50,45,100,45}};
                    var tail=new IndexSymbol.LeaderJig(db,tx,data,Matrix3d.Identity,2,guides);
                    var match=tail.Update(Pt(125.2,45),false);
                    Check(Same(match.Target,Pt(125,65))&&Same(match.Start,Pt(125,45)),"index to material");
                    IndexSymbol.Put(db,tx,data,Point3d.Origin);
                    detailId=IndexSymbol.Put(db,tx,new IndexData{Kind=1,Number="2",Path=new double[]{0,0}},Pt(145,115)).ObjectId;
                    elevationId=IndexSymbol.Put(db,tx,new IndexData{Kind=2,Number="3",Path=new double[]{0,0,0,25}},Pt(185,130)).ObjectId;
                    var section=new IndexData{Kind=3,Number="4",Path=new double[]{0,0,60,0,0,5}};
                    cutId=IndexSymbol.Put(db,tx,section,Pt(50,140)).ObjectId;
                    var path=Enumerable.Range(0,3).Select(section.Point).ToArray();
                    Check(IndexSymbol.AdjustMark(section,path,0,Pt(5,2),out var shift)&&Same(section.Point(1)+shift,path[1])&&
                        (section.Point(1)-Point3d.Origin).CrossProduct(section.Point(2)-Point3d.Origin).Z>0,"section grips");
                    tx.Commit();
                }
                using(var tx=db.TransactionManager.StartTransaction()){
                    var guides=new IndexSymbol.Guides(ed,db,tx,ObjectId.Null);
                    var detail=(BlockReference)tx.GetObject(detailId,OpenMode.ForRead);
                    var elevation=(BlockReference)tx.GetObject(elevationId,OpenMode.ForWrite);
                    var cut=(BlockReference)tx.GetObject(cutId,OpenMode.ForRead);
                    Check(IndexGrips.Points(detail).Length==1&&IndexGrips.Points(elevation).Length==2&&IndexGrips.Points(cut).Length==2,"index grip counts");
                    var mark=new GuidePointJig("",guides.Free());
                    mark.Update(Pt(145.2,130.2));
                    Check(Same(mark.Position,Pt(145,130))&&Same(mark.First,Pt(145,115))&&Same(mark.Second,Pt(185,130)),"detail and elevation cross guides");
                    mark.Update(Pt(110.2,139.8));
                    Check(Same(mark.Position,Pt(110,140))&&mark.Second.HasValue,"section endpoint alignment");
                    Check(guides.Anchors.Contains(Pt(50,140))&&guides.Anchors.Contains(Pt(110,140))&&
                        guides.Bends.Contains(Pt(50,45))&&guides.Ends.Contains(Pt(125,45)),"material sees all four symbols");
                    elevation.Visible=false;
                    guides=new IndexSymbol.Guides(ed,db,tx,detail.ObjectId);
                    Check(!guides.Anchors.Contains(Pt(185,130))&&!guides.Anchors.Contains(Pt(145,115)),"visible neighbours and self exclusion");
                    tx.Commit();
                }
                ed.Command("LC_TEST_LAYOUT_MARK",Pt(20,35),"");
                using(var tx=db.TransactionManager.StartOpenCloseTransaction()){
                    var guides=new IndexSymbol.Guides(ed,db,tx,ObjectId.Null);
                    Check(guides.Bends.Any(p=>Same(p,Pt(20,15))),"material horizontal space default");
                }
                db.TileMode=false;
                if(Convert.ToInt32(Application.GetSystemVariable("CVPORT"))!=1)ed.SwitchToPaperSpace();
                Frame();
                ed.Command("LC_TEST_LAYOUT_MARK",Pt(40,55),Pt(100,55));
                ed.Command("LC_TEST_LAYOUT_MARK",Pt(70,85),Pt(100.2,85));
                using(var tx=db.TransactionManager.StartTransaction()){
                    var guides=new IndexSymbol.Guides(ed,db,tx,ObjectId.Null);
                    Check(guides.Ends.Count==2&&guides.Ends.Any(p=>Same(p,Pt(100,85)))&&guides.Anchors.Count==2,"paper alignment");
                }
                Log("Done");
            }catch(System.Exception ex){Log(ex.ToString());}
            finally{Application.SetSystemVariable("OSMODE",snap);}
        }

        [CommandMethod("LC_TEST_MATERIAL_SESSION")]
        public void TestMaterialSession()
        {
            var doc=Application.DocumentManager.MdiActiveDocument;
            var row=MaterialBook.Examples().Rows[4];
            Commands.RunMaterialSession(doc,()=>true,()=>(row,1,false),book=>{});
        }

        [CommandMethod("LS_LAYOUT_MATERIAL_TEST")]
        public void LayoutMaterials()
        {
            var doc=Application.DocumentManager.MdiActiveDocument;
            var db=doc.Database;
            var ed=doc.Editor;
            void Log(string message)=>File.AppendAllText("report.txt",message+Environment.NewLine);
            ObjectId[] InSpace(string kind){
                using(var tx=db.TransactionManager.StartOpenCloseTransaction())
                    return ((BlockTableRecord)tx.GetObject(db.CurrentSpaceId,OpenMode.ForRead))
                        .Cast<ObjectId>().Where(id=>id.ObjectClass.DxfName==kind).ToArray();
            }
            try{
                using(var tx=db.TransactionManager.StartTransaction()){
                    Drawing.SaveSettings(db,tx,new ProjectSettings{MillimetersPerUnit=1000,Scale=150,PaperTextHeight=3,PaperTableHeight=2.5});
                    tx.Commit();
                }
                MaterialLibraryProbe.Check(doc);
                Log("PASS material library hints, ACI, Excel and picker");
                ed.Command("LC_TEST_LAYOUT_MARK",Pt(22,25),Pt(76,25));
                var original=InSpace("MULTILEADER").Single();
                db.TileMode=false;
                if(Convert.ToInt32(Application.GetSystemVariable("CVPORT"))!=1)ed.SwitchToPaperSpace();
                ed.Command("LC_TEST_LAYOUT_MARK",Pt(22,25),Pt(76,25));
                var mark=InSpace("MULTILEADER").Single();
                using(var tx=db.TransactionManager.StartTransaction()){
                    var label=(MLeader)tx.GetObject(mark,OpenMode.ForRead);
                    var settings=Commands.MaterialSettings(db,tx);
                    Assert(mark!=original&&label.OwnerId==db.CurrentSpaceId&&Math.Abs(label.TextHeight-3)<1e-6,"layout height");
                    Assert(MaterialBook.FromDrawing(db,tx,settings).Single().Id==MaterialBook.Read(db,tx).Rows[6].Id,"current layout extraction");
                    tx.Commit();
                }
                Log("PASS paper space material mark, 1:1 height and isolated extraction");
                ed.Regen();
                AttributeEditor.Capture(doc,Pt(17,20),out var hit);
                Log("Material noninteractive pick: "+(hit==mark?"hit":"unavailable"));
                using(var view=ed.GetCurrentView()){
                    var offset=PointScheduleDoubleClick.PickRadius(view)*.6;
                    var idAt=PointScheduleDoubleClick.GeometryAt(doc,Pt(17,20+offset),view,out var isIndex);
                    Assert(idAt==mark&&!isIndex,"layout material pickbox");
                    Log("PASS layout material pickbox");
                }
                var point=Pt(30,140);
                ed.Command("LANDCAD_PAVETABLE","A",point);
                var id=InSpace("ACAD_TABLE").Single();
                void CheckTable(int index){
                    using(var tx=db.TransactionManager.StartOpenCloseTransaction()){
                        var table=(Table)tx.GetObject(id,OpenMode.ForRead);
                        var settings=Drawing.ReadSettings(db,tx);
                        var data=Drawing.ReadItem(table,tx,settings);
                        Assert(data.Sources.Single()==mark.Handle.ToString()&&data.MaterialRows.Single().Id==MaterialBook.Read(db,tx).Rows[index].Id,
                            "current layout table rows");
                        Assert(Math.Abs(table.Cells[2,0].TextHeight.Value-2.5)<1e-6&&table.Position.DistanceTo(point)<1e-6,
                            "paper table height and position");
                        Assert(PointScheduleDoubleClick.CanEditSchedule(db,tx,table),"double click routing");
                        Assert(settings.Scale==150&&settings.MillimetersPerUnit==1000,"model settings unchanged");
                    }
                }
                CheckTable(6);
                using(var tx=db.TransactionManager.StartTransaction()){
                    var leader=(MLeader)tx.GetObject(mark,OpenMode.ForRead);
                    var cfg=Commands.MaterialSettings(db,tx);
                    var item=Drawing.ReadItem(leader,tx,cfg);
                    Assert(Commands.EditableMaterial(db,tx,mark)&&!Commands.EditableMaterial(db,tx,id)&&
                        !Commands.EditableMaterial(db,tx,original),"material routing");
                    using(var f=new MaterialNoteDialog(ed,tx,leader,item,cfg){Opacity=0}){
                        f.Show();f.PerformLayout();
                        using(var bmp=new System.Drawing.Bitmap(f.Width,f.Height)){
                            f.DrawToBitmap(bmp,new System.Drawing.Rectangle(0,0,f.Width,f.Height));
                            bmp.Save("edit-material.png");
                        }
                        Assert(f.Controls["Upper"].Text==item.Material.Spec&&f.Controls["Lower"].Text==item.Material.Description,"initial note");
                        f.Controls["Upper"].Text="600X150";
                        f.Controls["Lower"].Text="手工修改";
                        ((Forms.Button)f.AcceptButton).PerformClick();
                        var note=f.Note;
                        note.Mask=true;note.Height=3.5;note.Size=3;note.Alignment=1;
                        Commands.ApplyMaterialNote(leader,tx,cfg,item,note,new[]{Pt(12,15),Pt(35,17)});
                    }
                    Assert(PointLabelGrips.TryLine(leader,out int line)&&leader.GetLeaderLineIndexes((int)leader.GetLeaderIndexes()[0]).Count==2,
                        "multiple material heads");
                    using(var m=leader.MText)Assert(m.Text.Contains("手工修改")&&m.BackgroundFill&&Math.Abs(leader.TextHeight-3.5)<.001&&
                        Math.Abs(leader.ArrowSize-3)<.001&&leader.GetLastVertex(line).DistanceTo(Pt(76,25))<.001,"edit preserves geometry");
                    tx.Commit();
                }
                CheckTable(6);
                Log("PASS material dialog, paper double click routing, text, mask and second head");
                using(var tx=db.TransactionManager.StartTransaction()){
                    var leader=(MLeader)tx.GetObject(mark,OpenMode.ForRead);
                    var cfg=Commands.MaterialSettings(db,tx);
                    var row=MaterialBook.Read(db,tx).Rows[1];
                    Commands.ReplaceMaterial(leader,tx,cfg,row);
                    using(var m=leader.MText)Assert(m.Text.Contains(row.Spec)&&m.Text.Contains(row.Description)&&
                        !m.Text.Contains("手工修改")&&m.BackgroundFill,"replacement applies to edited material");
                    var item=Drawing.ReadItem(leader,tx,cfg);
                    var n=MaterialNote.Read(leader,tx,item,cfg);
                    n.Parallel=n.Equal=true;
                    Commands.ApplyMaterialNote(leader,tx,cfg,item,n,new[]{Pt(12,15),Pt(32,15)});
                    var legs=leader.GetLeaderLineIndexes((int)leader.GetLeaderIndexes()[0]).Cast<int>()
                        .Select(i=>leader.GetVertex(i,1)-leader.GetFirstVertex(i)).ToArray();
                    Assert(legs.Length==2&&(legs[0]-legs[1]).Length<.001,"parallel equal heads");
                    Assert(PointLabelGrips.TryLine(leader,out int mainLine),"editable material with branches");
                    var oldEnd=leader.GetLastVertex(mainLine);
                    PointLabelGrips.Move(leader,mainLine,PointLabelGrips.Positions(leader,mainLine),new[]{2},Vector3d.XAxis*10);
                    Assert(leader.GetLeaderLineIndexes((int)leader.GetLeaderIndexes()[0]).Cast<int>()
                        .All(i=>leader.GetLastVertex(i).DistanceTo(oldEnd+Vector3d.XAxis*10)<.001),"common end after stretch");
                    Commands.ApplyMaterialNote(leader,tx,cfg,item,n,new[]{Pt(12,15)});
                    Assert(leader.GetLeaderLineIndexes((int)leader.GetLeaderIndexes()[0]).Count==1,"remove head");
                    tx.Commit();
                }
                ed.Command("LANDCAD_PAVETABLE",SelectionSet.FromObjectIds(new[]{mark}),"","M",id);
                CheckTable(1);
                Assert(InSpace("ACAD_TABLE").Single()==id,"update without duplicate");
                Log("PASS layout material table A, selected marks, M update, double click eligibility and scale");
                var layouts=LayoutManager.Current;
                var first=layouts.CurrentLayout;
                layouts.CreateLayout("LC_Material_Other");
                layouts.CurrentLayout="LC_Material_Other";
                if(Convert.ToInt32(Application.GetSystemVariable("CVPORT"))!=1)ed.SwitchToPaperSpace();
                Assert(!InSpace("MULTILEADER").Any()&&!InSpace("ACAD_TABLE").Any(),"empty second layout");
                ed.Command("LC_TEST_LAYOUT_MARK",Pt(22,25),Pt(76,25));
                ed.Command("LANDCAD_PAVETABLE","A",point);
                var second=InSpace("ACAD_TABLE").Single();
                using(var tx=db.TransactionManager.StartTransaction()){
                    var settings=Drawing.ReadSettings(db,tx);
                    var data=Drawing.ReadItem((Table)tx.GetObject(second,OpenMode.ForRead),tx,settings);
                    Assert(data.Sources.Single()==InSpace("MULTILEADER").Single().Handle.ToString()&&second!=id,"isolated second table");
                    var space=(BlockTableRecord)tx.GetObject(db.CurrentSpaceId,OpenMode.ForWrite);
                    var vp=new Viewport();
                    Drawing.Append(space,tx,vp,db.LayerZero);
                    vp.CenterPoint=Pt(100,100);vp.Width=60;vp.Height=40;vp.On=true;
                    tx.Commit();
                }
                ed.SwitchToModelSpace();
                using(var tx=db.TransactionManager.StartOpenCloseTransaction()){
                    Assert(InSpace("MULTILEADER").Single()==original&&Commands.MaterialSettings(db,tx).MillimetersPerUnit==1000,
                        "active viewport uses model");
                }
                ed.SwitchToPaperSpace();
                layouts.CurrentLayout=first;
                CheckTable(1);
                Log("PASS second layout and active viewport");
                ed.Command("LC_TEST_LAYOUT_MARK",Pt(42,55),Pt(88,55));
                var next=InSpace("MULTILEADER").Single(v=>v!=mark);
                ed.Command("LC_TEST_MATERIAL_SESSION","M",mark,next,"S",Pt(15,90),Pt(38,105),Pt(90,105),"");
                var ids=InSpace("MULTILEADER");
                using(var tx=db.TransactionManager.StartOpenCloseTransaction()){
                    var cfg=Commands.MaterialSettings(db,tx);
                    Assert(ids.Length==3&&ids.All(i=>Drawing.ReadItem((MLeader)tx.GetObject(i,OpenMode.ForRead),tx,cfg).Material.Id=="sample-4"),
                        "M twice then S and add");
                }
                Log("PASS M continuous replacement then S regular creation");
                db.TileMode=true;
                using(var tx=db.TransactionManager.StartTransaction()){
                    Assert(Commands.EditableMaterial(db,tx,original),"model material edit");
                    var cfg=Commands.MaterialSettings(db,tx);
                    var leader=(MLeader)tx.GetObject(original,OpenMode.ForRead);
                    var item=Drawing.ReadItem(leader,tx,cfg);
                    var note=MaterialNote.Read(leader,tx,item,cfg);
                    note.Upper="%%c20";note.Lower="";note.Height=4;note.Size=2;note.Arrow=LabelArrow.Cross;
                    Commands.ApplyMaterialNote(leader,tx,cfg,item,note);
                    var reread=MaterialNote.Read(leader,tx,Drawing.ReadItem(leader,tx,cfg),cfg);
                    Assert(!ViewLabelGeometry.SplitText(leader)&&reread.Arrow==LabelArrow.Cross&&reread.Upper=="%%c20"&&
                        Math.Abs(leader.TextHeight-.6)<.00001&&Math.Abs(leader.ArrowSize-.3)<.00001,"model units and style");
                    // Intentionally roll back, as for a cancelled edit.
                }
                Log("PASS model style, paper sizes and rollback");
                Assert(InSpace("MULTILEADER").Single()==original&&!InSpace("ACAD_TABLE").Any(),"layout entities leaked into model");
                using(var tx=db.TransactionManager.StartOpenCloseTransaction()){
                    var leader=(MLeader)tx.GetObject(original,OpenMode.ForRead);
                    Assert(Math.Abs(leader.TextHeight-Commands.MaterialSettings(db,tx).ModelTextHeight)<1e-6,"model scale");
                    Assert(!PointScheduleDoubleClick.CanEditSchedule(db,tx,(Table)tx.GetObject(id,OpenMode.ForRead)),"cross-space table");
                }
                Log("PASS model and paper spaces independent");
                Log("Done");
            }catch(System.Exception ex){Log(ex.ToString());}
        }

        [CommandMethod("LS_MENU_ORDER_TEST")]
        public void MenuOrder()
        {
            void Log(string msg)=>File.AppendAllText("report.txt",msg+Environment.NewLine);
            var names="设置 乔木灌木 灌木地被 景观图库 铺装填充 工具 管理出图".Split(' ');
            var rows=new[]{
                "系统设置 绘图设置 出图比例 图层管理",
                "图块设置 | 布置图例 沿线阵列 | 苗木标注 折线标注 弧线标注 框选标注 | 批量替换 更改基点 查找图块 | 乔灌标注检查 | 乔灌统计表 统计表EXCEL 更新表格 | 乔灌占比表 | 导出坐标 导入坐标",
                "地被设置 地被名称标注 封闭面积标注 提取选择区域 地被面积标注 批量面积标注 地被刷 | 地被标注检查 清除临时边界 | 标注长度 | 面积统计表 面积表Excel 更新面积表 查找标注",
                "插入图库块",
                "物料标注 物料表 | 超级填充 超级放样 波打线 线图案 | 填充加洞 填充补洞 超级修剪",
                "方格网 适图网格 网格标注 更新标注 | 实时坡度 标注设置 同步比例 检查关联 解除关联 | 图层控制 | 快速建块 块唯一化 | 导入SVG",
                "工程管理 图纸目录 批量打印"
            };
            try{
                using(var form=new Forms.Form{Opacity=0,ShowInTaskbar=false,ClientSize=new System.Drawing.Size(210,650)})
                using(var bar=(Forms.Control)Activator.CreateInstance(typeof(Sidebar),true)){
                    form.Controls.Add(bar);
                    bar.Size=new System.Drawing.Size(115,585);
                    form.Show();
                    var menu=bar.Controls.OfType<Forms.Panel>().Single();
                    int changes=0;
                    menu.ControlAdded+=(s,e)=>changes++;
                    menu.ControlRemoved+=(s,e)=>changes++;
                    void Verify(int group){
                        var ordered=menu.Controls.Cast<Forms.Control>().Where(c=>c.Visible).OrderBy(c=>c.Top).ToArray();
                        var actual=string.Join(" ",ordered.Select(c=>c is Forms.Label?"|":c.Text));
                        var expected=string.Join(" ",names.Select((name,i)=>i==group?"− "+name+" "+rows[i]:"+ "+name));
                        Assert(expected==actual,"order "+group+" "+actual);
                        Assert(ordered.OfType<Forms.Button>().All(b=>b.ForeColor.ToArgb()==System.Drawing.Color.Black.ToArgb()
                            && b.BackColor.GetBrightness()>.6f),"black menu text on light background "+group);
                        Assert(!menu.HorizontalScroll.Visible&&ordered.All(c=>c.Width>0&&c.Right<=menu.ClientSize.Width),"width "+group);
                        for(int i=1;i<ordered.Length;i++)Assert(ordered[i].Top==ordered[i-1].Bottom,"spacing "+ordered[i].Text);
                    }
                    Verify(1);
                    foreach(int width in new[]{115,87,115}){
                        bar.Size=new System.Drawing.Size(width,width==115?585:360);
                        foreach(int n in new[]{5,0,6,2,3,4,1}){
                            var button=menu.Controls.OfType<Forms.Button>().Single(b=>b.Text=="+ "+names[n]);
                            button.PerformClick();
                            if(width==87)button.BringToFront();
                            Verify(n);
                            if(width==115){
                                using(var bitmap=new System.Drawing.Bitmap(bar.Width,bar.Height)){
                                    bar.DrawToBitmap(bitmap,bar.ClientRectangle);
                                    bitmap.Save("sidebar-"+names[n]+".png");
                                }
                            }
                            button.PerformClick();
                            Verify(-1);
                        }
                    }
                    Assert(changes==0,"controls rebuilt");
                    Log("PASS sidebar order, all 7 sections, separators, narrow layout and control reuse");
                    Log("Done");
                }
            }catch(System.Exception ex){Log(ex.ToString());}
        }

        [CommandMethod("LS_ATTRIBUTE_SIDEBAR_TEST")]
        public void AttributeSidebar()
        {
            var doc=Application.DocumentManager.MdiActiveDocument;
            var db=doc.Database;
            void Log(string msg)=>File.AppendAllText("report.txt",msg+Environment.NewLine);
            try{
                if(!ImeRuntime.Running.HasValue)doc.Editor.Command("_.NETLOAD",Path.Combine(CadHost.ToolFolder,CadHost.ImeFile));
                var ime=ImeRuntime.Report();
                Assert(ime!=null,"loaded IME controller");
                using(var form=new SystemSettingsForm(new UserPreferences(),p=>{}){Opacity=0}){
                    form.Show();
                    ((Forms.Button)form.Controls.Find("NavIme",true).Single()).PerformClick();
                    var toggle=(Forms.CheckBox)form.Controls.Find("AutoIme",true).Single();
                    var log=(Forms.CheckBox)form.Controls.Find("ImeLogging",true).Single();
                    Assert(toggle.Visible && toggle.Enabled && toggle.Checked==ime.Saved && log.Checked==ime.Logging && form.ImeChanges=="","saved IME preference");
                    using(var bmp=new System.Drawing.Bitmap(form.Width,form.Height)){
                        form.DrawToBitmap(bmp,new System.Drawing.Rectangle(0,0,form.Width,form.Height));
                        bmp.Save("settings-ime.png");
                    }
                    toggle.Checked=!ime.Saved;log.Checked=!ime.Logging;
                    ((Forms.Button)form.Controls.Find("NavEditing",true).Single()).PerformClick();
                    form.AcceptButton.PerformClick();
                    Assert(form.DialogResult==Forms.DialogResult.OK && form.ImeChanges==(ime.Saved?"IMEOFF\n":"IMEON\n")+"IMEDEBUG\n","IME toggles staged");
                }
                Assert(ImeRuntime.Report().Saved==ime.Saved,"no side effect without dispatch");
                Log("PASS IME settings");
                var project=new ProjectSettings{Scale=100,PaperTextHeight=2.5,PaperTableHeight=2.5,MillimetersPerUnit=1,GroundAreaPrecision=1};
                var styleList=new System.Collections.Generic.Dictionary<string,string>{
                    {"_TCH_DIM","simplex.shx"},{"_TCH_LABEL","complex.shx · 按需加载"},{"Standard","txt.shx"}};
                double scale=0;
                using(var drawing=SettingsForm.Drawing(project,2,(v,d)=>scale=v)){
                    drawing.LoadTextStyles(project,"_TCH_DIM",styleList);
                    drawing.Opacity=0;drawing.Show();
                    Forms.Control Field(string key)=>drawing.Controls.Find(key,true).Single();
                    void ShowPage(string id,string file){
                        ((Forms.Button)Field("Nav"+id)).PerformClick();
                        drawing.Refresh();
                        using(var bmp=new System.Drawing.Bitmap(drawing.Width,drawing.Height)){
                            drawing.DrawToBitmap(bmp,new System.Drawing.Rectangle(0,0,drawing.Width,drawing.Height));
                            bmp.Save(file+".png");
                        }
                        Assert(Field("PlotScale").Visible==(id=="Paper")&&Field("IndexSheetRatio").Visible==(id=="Labels")&&
                            Field("PavingEdgeColor").Visible==(id=="Labels")&&Field("DrawingPreview").Visible==(id=="Labels"),"drawing tab "+id);
                        if(id=="Labels"){
                            // Compare outer edges. A numeric editor has a non-client border.
                            int LeftOf(string key)=>Field(key).Parent.PointToScreen(Field(key).Location).X;
                            foreach(var name in new[]{"LabelPathColor","ReminderColor","PavingEdgeColor","ReminderOpacity","PavingEdgeStyle","PavingEdgeScale"})
                                Assert(LeftOf(name)==LeftOf("ReminderWidth"),"aligned drawing field "+name+" "+LeftOf(name)+" / "+LeftOf("ReminderWidth"));
                            var preview=Field("DrawingPreview");
                            Assert(preview.Height>=86 && preview.Parent.ClientRectangle.Contains(preview.Bounds)
                                && preview.Top>=Field("PavingEdgeScale").Bottom,"visible unclipped preview");
                        }
                    }
                    ShowPage("Paper","drawing-paper");
                    ShowPage("Labels","drawing-labels");
                    Assert(drawing.Controls.Find("NavLines",true).Length==0,"combined drawing page");
                    byte[] Snapshot(){
                        var view=Field("DrawingPreview");
                        using(var image=new System.Drawing.Bitmap(view.Width,view.Height))
                        using(var buffer=new MemoryStream()){
                            view.DrawToBitmap(image,view.ClientRectangle);
                            image.Save(buffer,System.Drawing.Imaging.ImageFormat.Png);
                            return buffer.ToArray();
                        }
                    }
                    var before=Snapshot();
                    ((Forms.NumericUpDown)Field("IndexSheetRatio")).Value=65;
                    Assert(!before.SequenceEqual(Snapshot()),"index ratio preview");
                    before=Snapshot();
                    ((Forms.NumericUpDown)Field("GroundPrecision")).Value=3;
                    Assert(!before.SequenceEqual(Snapshot()),"ground precision preview");
                    before=Snapshot();
                    ((Forms.NumericUpDown)Field("PavingEdgeScale")).Value=2.4m;
                    Assert(!before.SequenceEqual(Snapshot()),"paving preview");
                    drawing.Size=drawing.MinimumSize;
                    ShowPage("Labels","drawing-labels-min");
                    ShowPage("Paper","drawing-min");
                    ((Forms.NumericUpDown)Field("PlotScale")).Value=125;
                    ((Forms.ComboBox)Field("LabelTextStyle")).SelectedItem="Standard";
                    ((Forms.Button)Field("RepairTextStyles")).PerformClick();
                    Assert(drawing.DialogResult==Forms.DialogResult.Yes && scale==0,"repair opens independently");
                    styleList["_TCH_LABEL"]="complex.shx";
                    drawing.LoadTextStyles(project,"_TCH_DIM",styleList);
                    drawing.DialogResult=Forms.DialogResult.None;
                    drawing.AcceptButton.PerformClick();
                    Assert(scale==125 && project.TextStyleName=="Standard" && project.IndexSheetRatio==.65 &&
                        project.GroundAreaPrecision==3 && project.PavingEdgeScale==2.4,"settings survive style refresh");
                }
                Log("PASS drawing settings tabs and style repair return");
                TestSettingsIcons();
                Log("PASS settings icons");
                TestAttributeSettings(db);
                TestUpdates();
                TestInlineUpdate();
                Log("PASS inline updates, cancel, download and closed dialog handoff");
                Log("PASS update checks, package integrity and settings");
                doc.Editor.Command("AIPSTATUS");
                using(var tx=db.TransactionManager.StartTransaction()){
                    var bt=(BlockTable)tx.GetObject(db.BlockTableId,OpenMode.ForWrite);
                    var def=new BlockTableRecord{Name="LS_DOUBLE_CLICK_TEST"};
                    bt.Add(def);tx.AddNewlyCreatedDBObject(def,true);
                    var model=(BlockTableRecord)tx.GetObject(db.CurrentSpaceId,OpenMode.ForWrite);
                    var a=new AttributeDefinition{Tag="TITLE",Position=Pt(1,2),Height=3,TextString="Title"};
                    def.AppendEntity(a);tx.AddNewlyCreatedDBObject(a,true);
                    var block=new BlockReference(Pt(20,10),def.ObjectId);
                    model.AppendEntity(block);tx.AddNewlyCreatedDBObject(block,true);
                    var value=new AttributeReference();
                    value.SetAttributeFromBlock(a,block.BlockTransform);value.TextString="Test";
                    var id=block.AttributeCollection.AppendAttribute(value);tx.AddNewlyCreatedDBObject(value,true);
                    Assert(AttributeEditor.DirectAttribute(id,db,tx),"direct attribute");
                    block.Visible=false;
                    Assert(!AttributeEditor.DirectAttribute(id,db,tx),"invisible owner");
                    block.Visible=true;value.Invisible=true;
                    Assert(!AttributeEditor.DirectAttribute(id,db,tx),"invisible attribute");
                }
                var click=Pt(12,34);
                CadPlugins.AttributeInPlaceEditor.DoubleClickCapture.Capture(doc,click);
                Point3d actual;
                Assert(CadPlugins.AttributeInPlaceEditor.DoubleClickCapture.TryConsume(doc,TimeSpan.FromSeconds(2),out actual)
                    &&actual==click&&!CadPlugins.AttributeInPlaceEditor.DoubleClickCapture.TryConsume(doc,TimeSpan.FromSeconds(2),out actual),"one click only");
                Log("PASS attribute owner, visibility, single use and preferences");
                using(var f=new Forms.Form{Opacity=0,ShowInTaskbar=false,ClientSize=new System.Drawing.Size(200,650)})
                using(var sidebar=(Forms.Control)Activator.CreateInstance(typeof(Sidebar),true)){
                    f.Controls.Add(sidebar);
                    sidebar.Size=new System.Drawing.Size(115,585);
                    f.Show();
                    var panel=sidebar.Controls.OfType<Forms.Panel>().Single();
                    var titles=panel.Controls.OfType<Forms.Button>().Where(b=>b.Text.StartsWith("+ ")||b.Text.StartsWith("− ")).OrderBy(b=>b.Top).ToArray();
                    Assert(titles.Length==7,"headers");
                    int changes=0;
                    panel.ControlAdded+=(s,e)=>changes++;
                    panel.ControlRemoved+=(s,e)=>changes++;
                    var handles=new System.Collections.Generic.Dictionary<Forms.Control,IntPtr>();
                    foreach(var size in new[]{new System.Drawing.Size(115,585),new System.Drawing.Size(87,360),new System.Drawing.Size(115,585)}){
                        sidebar.Size=size;
                        foreach(var title in titles){
                            title.PerformClick();
                            var rows=panel.Controls.Cast<Forms.Control>().Where(c=>c.Visible).OrderBy(c=>c.Top).ToArray();
                            Assert(title.Text.StartsWith("− ")&&rows.Length>7&&titles.All(b=>b.Visible)&&!panel.HorizontalScroll.Visible,"expand "+title.Text);
                            int bottom=rows[0].Top;
                            foreach(var row in rows){
                                Assert(row.Top==bottom&&row.Width<=panel.ClientSize.Width,"layout "+row.Text);
                                bottom=row.Bottom;
                                if(handles.TryGetValue(row,out var handle)) Assert(row.Handle==handle,"recreated "+row.Text);
                                handles[row]=row.Handle;
                            }
                            title.PerformClick();
                            Assert(panel.Controls.Cast<Forms.Control>().Count(c=>c.Visible)==7,"collapse "+title.Text);
                        }
                    }
                    Assert(changes==0&&handles.Count==panel.Controls.Count,"no control rebuild");
                    Log("PASS 21 expand/collapse cycles, "+handles.Count+" controls reused");
                }
                Log("PASS attribute and sidebar");
                Log("Done");
            }catch(System.Exception ex){Log(ex.ToString());}
        }

        [CommandMethod("LS_WATER_HOLES_TEST")]
        public void WaterHoles()
        {
            using(var db=new Database(false,true)){
                db.ReadDwgFile("water.dwg",FileOpenMode.OpenForReadAndAllShare,true,null);
                db.CloseInput(true);
                var prev=HostApplicationServices.WorkingDatabase;
                try{HostApplicationServices.WorkingDatabase=db;CheckWater(db);}
                finally{HostApplicationServices.WorkingDatabase=prev;}
            }
        }
        static void CheckWater(Database db)
        {
            void Log(string msg)=>File.AppendAllText("report.txt",msg+Environment.NewLine);
            db.TileMode=true;
            ObjectId[] hatches;
            using(var tx=db.TransactionManager.StartTransaction())
                hatches=Drawing.Model(db,tx).Cast<ObjectId>().Where(i=>i.ObjectClass.DxfName=="HATCH").ToArray();
            var targets=new[]{"868","874","8BC","8C0"};
            foreach(var handle in targets)
            {
            var id=hatches.Single(i=>i.Handle.ToString()==handle);
            int before;
            using(var tx=db.TransactionManager.StartTransaction()){
                    var h=(Hatch)tx.GetObject(id,OpenMode.ForRead);
                    before=h.NumberOfLoops;
                    var fill=new PavingHoles(db,tx,id,true);
                    var loop=h.GetLoopAt(1);
                    Assert(loop.IsPolyline,"water polyline");
                    var coords=loop.Polyline.Cast<BulgeVertex>().Select(v=>new NetTopologySuite.Geometries.Coordinate(v.Vertex.X,v.Vertex.Y)).ToList();
                    if(!coords.First().Equals2D(coords.Last()))coords.Add(coords.First());
                    var p=new NetTopologySuite.Geometries.Polygon(new NetTopologySuite.Geometries.LinearRing(coords.ToArray())).InteriorPoint;
                    Assert(fill.Patch(Pt(p.X,p.Y)),"water pick "+handle);
                    fill.Apply();
                    tx.Commit();
            }
            using(var tx=db.TransactionManager.StartTransaction()){
                var h=(Hatch)tx.GetObject(id,OpenMode.ForRead);
                Assert(h.NumberOfLoops==before-1,"water count "+handle);
                Log($"PASS {handle} {h.PatternName} {before} -> {h.NumberOfLoops}");
            }
            }
            Log("PASS water drawing patch");
            Log("Done");
        }

        [CommandMethod("LS_PAVING_LAYOUT_TEST")]
        public void LayoutPaving()
        {
            var doc=Application.DocumentManager.MdiActiveDocument;
            var db=doc.Database;
            var ed=doc.Editor;
            void Log(string msg)=>File.AppendAllText("report.txt",msg+Environment.NewLine);
            try{
                db.TileMode=false;
                if(Convert.ToInt32(Application.GetSystemVariable("CVPORT"))!=1)ed.SwitchToPaperSpace();
                TestPavingHoles(db,ed);
                Log("PASS layout CAD and module holes");
                var pattern=LinePattern.Library(msg=>{throw new InvalidOperationException(msg);})[0];
                using(var tx=db.TransactionManager.StartTransaction())
                using(var path=new Polyline()){
                    var space=Drawing.CurrentSpace(db,tx);
                    var settings=Drawing.ReadSettings(db,tx);
                    path.AddVertexAt(0,new Point2d(12000,0),0,0,0);
                    path.AddVertexAt(1,new Point2d(17000,0),0,0,0);
                    var item=new DrawingItem{Role=Drawing.PavingArea,Code="PL1",Name="Loft",Pattern="对缝",
                        PatternScale=1,LoftLength=400,PavingLines=PavingPattern.Preset(0,400,200).ToArray()};
                    Commands.WriteLoft(db,tx,space,settings,item,path,600,0,db.LayerZero);
                    var block=(BlockReference)Drawing.Find(db,tx,item.Owner,space.ObjectId);
                    using(var cutter=new Line(Pt(13000,-2000),Pt(13000,2000)))
                        PavingClip.Trim(block,tx,cutter,Pt(12500,20));
                    Assert(Drawing.PavingRecord(block,tx).TrimRegions?.Length>0,"paper trim");
                    var border=new DrawingItem{Role=Drawing.PavingArea,Code="PL2",Name="波打线",Border=BorderDesign.Default(1)};
                    var b=PavingModule.Create(db,tx,space,settings,border,new System.Collections.Generic.List<Polyline>{path},db.LayerZero);
                    var line=Commands.InsertLinePattern(db,tx,path,pattern,120,0);
                    Assert(b.OwnerId==db.CurrentSpaceId&&line.OwnerId==db.CurrentSpaceId&&!Drawing.Model(db,tx).Cast<ObjectId>().Any(),"paper placement");
                    tx.Commit();
                }
                Log("PASS layout paving tools");
                Log("Done");
            }catch(System.Exception ex){Log(ex.ToString());}
        }

        [CommandMethod("LS_ATTRIBUTE_HOLES_TEST")]
        public void AttributeHoles()
        {
            var doc=Application.DocumentManager.MdiActiveDocument;
            void Log(string msg)=>File.AppendAllText("report.txt",msg+Environment.NewLine);
            try{
                doc.Editor.Command("AIPSTATUS");
                TestAttributeSettings(doc.Database);
                Log("PASS attribute editing, visible attribute and switch");
                TestPatternHoles(doc.Database,doc.Editor,Log);
                Log("PASS patterned hatch islands");
                TestPavingHoles(doc.Database,doc.Editor);
                Log("PASS module and CAD holes");
                Log("PASS attribute settings and hatch cuts");
                Log("Done");
            }catch(System.Exception ex){Log(ex.ToString());}
        }

        static void TestUpdates()
        {
            const string file="LandscapeCad-0.7.0-AutoCAD2020-2026-Setup.exe";
            var asset=new PluginUpdates.Asset{name=file, browser_download_url=PluginUpdates.Releases+"/download/v0.7.0/"+file,
                size=3,digest="sha256:ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad"};
            var json=new ProjectJson();
            var text=json.Serialize(new {tag_name="v0.7.0",body="更新内容",prerelease=false,assets=new[]{asset}});
            var parsed=PluginUpdates.Parse(text);
            Assert(parsed.Installer!=null && parsed.Version>new Version(0,6,99) && parsed.body=="更新内容","numeric version and notes");
            Assert(PluginUpdates.Parse(text.Replace("Hett0000","Other")).Installer==null,"reject external URL");
            Assert(PluginUpdates.Parse(text.Replace("sha256:","unknown:")).Installer==null,"require digest");
            bool blocked=false;
            try{PluginUpdates.Parse(text.Replace("false","true"));}catch(InvalidDataException){blocked=true;}
            Assert(blocked,"reject prerelease");
            var marker=Path.GetFullPath("update-marker-test.tmp");
            File.WriteAllText(marker,"abc");
            try{
                PluginUpdates.MarkDownloaded(marker);
                Assert(File.ReadAllText(marker)=="abc","source marker preserves download");
            }finally{File.Delete(marker);}
            foreach(string data in new[]{"abc","abd","ab","abcd"})
            {
                bool success=false;
                using(var src=new MemoryStream(System.Text.Encoding.ASCII.GetBytes(data)))
                using(var dest=new FileStream("update-test.tmp",FileMode.Create,FileAccess.ReadWrite,FileShare.None,4096,FileOptions.DeleteOnClose))
                {
                    try{PluginUpdates.CopyVerified(src,dest,asset,n=>{},System.Threading.CancellationToken.None).GetAwaiter().GetResult();success=true;}
                    catch(InvalidDataException){}
                }
                Assert(success==(data=="abc"),"verify "+data);
            }
            Assert(LinePattern.BuiltIns().All(p=>p.Strokes.Length>0&&p.Aspect>0),"built-in pattern fallback");
        }

        static void TestInlineUpdate()
        {
            var asset=new PluginUpdates.Asset{size=3*1024*1024};
            var newer=new PluginUpdates.Release{Version=new Version(PluginUpdates.Current.Major+1,0,0),Installer=asset,
                body="### 更新内容\n\n- 设置页显示更新进度。\n- 下载完成后可自行启动安装程序。"};
            bool saved=false,launched=false;
            using(var f=new SystemSettingsForm(new UserPreferences{CheckUpdates=true},p=>saved=!p.CheckUpdates){Opacity=0}){
                Forms.Control Find(string name)=>f.Controls.Find(name,true).Single();
                var check=(Forms.Button)Find("CheckNow");
                var install=(Forms.Button)Find("InstallUpdate");
                var state=Find("UpdateStatus");
                void Wait(){
                    for(int i=0;i<500 && check.Text.StartsWith("取消");i++){
                        System.Threading.Thread.Sleep(5);
                        f.PollUpdate();
                    }
                    Assert(check.Text=="重新检查","inline task finished");
                }
                f.CheckRelease=t=>System.Threading.Tasks.Task.FromResult(new PluginUpdates.Release{Version=PluginUpdates.Current});
                f.OpenUpdates();f.Show();Wait();
                Assert(check.Visible && !install.Visible && state.Text.Contains("最新版本"),"current release in settings");
                f.CheckRelease=t=>System.Threading.Tasks.Task.FromResult(new PluginUpdates.Release{Version=newer.Version});
                check.PerformClick();Wait();
                Assert(!install.Visible && state.Text.Contains("尚无可校验"),"missing verified asset");
                f.CheckRelease=t=>System.Threading.Tasks.Task.FromResult(newer);
                check.PerformClick();Wait();
                Assert(install.Visible && install.Text=="下载更新" && Find("ReleaseNotes").Text.StartsWith("更新内容"),"inline release notes");
                f.DownloadRelease=(r,p,t)=>{t.WaitHandle.WaitOne(2500);t.ThrowIfCancellationRequested();return System.Threading.Tasks.Task.FromResult("unused");};
                install.PerformClick();check.PerformClick();Wait();
                Assert(install.Visible && state.Text.Contains("取消下载"),"download cancellation");
                f.DownloadRelease=(r,p,t)=>{p(100);return System.Threading.Tasks.Task.FromResult("verified.exe");};
                install.PerformClick();
                ((Forms.Button)Find("NavEditing")).PerformClick();Wait();
                ((Forms.Button)Find("NavUpdates")).PerformClick();
                check.PerformClick();Wait();
                f.Size=f.MinimumSize;f.Refresh();
                Assert(install.Visible && install.Text=="启动安装程序" && f.DialogResult==Forms.DialogResult.None &&
                    install.Parent.ClientRectangle.Contains(install.Bounds),"wait for explicit launch");
                using(var bmp=new System.Drawing.Bitmap(f.Width,f.Height)){
                    f.DrawToBitmap(bmp,new System.Drawing.Rectangle(0,0,f.Width,f.Height));
                    bmp.Save("settings-ready.png");
                }
                ((Forms.CheckBox)Find("CheckUpdates")).Checked=false;
                f.Hide();
                Forms.DialogResult ClickInstall(){
                    EventHandler click=null;
                    click=(s,e)=>{
                        if(!f.Visible)return;
                        f.VisibleChanged-=click;
                        f.BeginInvoke(new Action(()=>{install.PerformClick();if(f.DialogResult==Forms.DialogResult.None)f.Close();}));
                    };
                    f.VisibleChanged+=click;
                    return f.ShowDialog();
                }
                Assert(ClickInstall()==Forms.DialogResult.OK && saved && !f.Visible,"closed settings before setup");
                Assert(!f.TryLaunchInstaller((path,a)=>{throw new InvalidOperationException("取消启动");}) &&
                    f.DialogResult==Forms.DialogResult.None && state.Text.Contains("取消启动"),"launch failure stays inline");
                Assert(ClickInstall()==Forms.DialogResult.OK,"retry installation");
                f.TryLaunchInstaller((path,a)=>launched=!f.Visible && path=="verified.exe" && a==asset);
                Assert(launched,"handoff verified file");
            }
        }

        static void TestSettingsIcons()
        {
            var icons=new[]{ProjectIcon.SystemSettings,ProjectIcon.DrawingSettings,ProjectIcon.Editing,
                ProjectIcon.Shortcuts,ProjectIcon.Ime,ProjectIcon.Updates,ProjectIcon.Paper,ProjectIcon.Labels,
                ProjectIcon.About,ProjectIcon.Landscape};
            int[] sizes={14,16,24,32,48};
            using(var sheet=new System.Drawing.Bitmap(64*icons.Length,64*sizes.Length))
            using(var g=System.Drawing.Graphics.FromImage(sheet)){
                g.Clear(System.Drawing.Color.WhiteSmoke);
                for(int i=0;i<icons.Length;i++)
                    for(int j=0;j<sizes.Length;j++){
                        int size=sizes[j],last=size-1;
                        using(var image=ProjectIcons.Draw(icons[i],size)){
                            int colored=0;
                            for(int y=0;y<size;y++)
                                for(int x=0;x<size;x++){
                                    var pixel=image.GetPixel(x,y);
                                    if((x==0 || x==last) && (y==0 || y==last))
                                        Assert(pixel.A<16,icons[i]+" transparent corners at "+size);
                                    if(pixel.A>180 && pixel.GetSaturation()>.3f)colored++;
                                }
                            Assert(colored>size*size/5,icons[i]+" color at "+size);
                            g.DrawImageUnscaled(image,i*64+(64-size)/2,j*64+(64-size)/2);
                        }
                    }
                sheet.Save("settings-icons.png",System.Drawing.Imaging.ImageFormat.Png);
            }
        }

        static void TestAttributeSettings(Database db)
        {
            var prefs=new UserPreferences{AttributeInPlace=true,DecimalPlaces=3};
            prefs.Shortcuts["LANDCAD_GRID"]="QAB";
            UserPreferences saved=null;
            using(var f=new SystemSettingsForm(prefs,x=>saved=x){Opacity=0}){
                f.Show();f.Refresh();
                var toggle=(System.Windows.Forms.CheckBox)f.Controls.Find("AttributeInPlace",true).Single();
                Assert(toggle.Checked&&toggle.Visible,"attribute preference");
                var updates=(Forms.CheckBox)f.Controls.Find("CheckUpdates",true).Single();
                var grid=(Forms.DataGridView)f.Controls.Find("Commands",true).Single();
                void View(string name,string file){
                    if(name!="Editing")((Forms.Button)f.Controls.Find("Nav"+name,true).Single()).PerformClick();
                    f.Refresh();
                    Assert(toggle.Visible==(name=="Editing") && updates.Visible==(name=="Updates") &&
                        grid.Visible==(name=="Shortcuts"),"only selected settings page visible "+name);
                    foreach(var control in new Forms.Control[]{toggle,updates,grid,f.Controls.Find("Search",true).Single(),f.Controls.Find("CheckNow",true).Single()})
                        if(control.Visible)Assert(control.Parent.ClientRectangle.Contains(control.Bounds),"setting fits "+control.Name);
                    using(var bmp=new System.Drawing.Bitmap(f.Width,f.Height)){
                        f.DrawToBitmap(bmp,new System.Drawing.Rectangle(0,0,f.Width,f.Height));
                        bmp.Save(file+".png");
                    }
                }
                View("Editing","attribute-settings");
                toggle.Checked=false;
                View("Shortcuts","settings-shortcuts");
                var category=(Forms.ComboBox)f.Controls.Find("Category",true).Single();
                var assigned=(Forms.CheckBox)f.Controls.Find("Assigned",true).Single();
                var search=(Forms.TextBox)f.Controls.Find("Search",true).Single();
                category.SelectedItem="工具";assigned.Checked=true;search.Text="qlay";
                Assert(grid.RowCount==1 && grid[1,0].ReadOnly && Equals(grid[1,0].Value,"QQ"),"fixed QQ");
                search.Text="qab";
                Assert(grid.RowCount==1 && Equals(grid.Rows[0].Tag,"LANDCAD_GRID"),"combined shortcut filters");
                grid.CurrentCell=grid[1,0];grid.BeginEdit(true);
                ((Forms.TextBox)grid.EditingControl).Text="QABX";
                View("Updates","settings-updates");
                Assert(updates.Checked && f.Controls.Find("CheckNow",true).Single().Visible,"update controls");
                updates.Checked=false;
                void CheckAbout(string file){
                    View("About",file);
                    var about=f.Controls.Find("AboutPage",true).Single();
                    var version=f.Controls.Find("AboutVersion",true).Single();
                    var labels=new System.Collections.Generic.List<Forms.Label>();
                    void Fits(Forms.Control parent){
                        foreach(Forms.Control child in parent.Controls){
                            Assert(child.Visible && parent.ClientRectangle.Contains(child.Bounds),
                                $"about layout {child.Text} {child.Bounds} inside {parent.ClientRectangle}");
                            if(child is Forms.Label label)labels.Add(label);
                            Fits(child);
                        }
                    }
                    Fits(about);
                    Assert(version.Text=="v"+PluginUpdates.Current && labels.Any(c=>c.Text=="H2C") &&
                        labels.Any(c=>c.Text.Contains("MIT License")) &&
                        labels.OfType<Forms.LinkLabel>().Count()==4 && saved==null,"about version, author, MIT and project links");
                }
                CheckAbout("settings-about");
                f.Size=f.MinimumSize;
                CheckAbout("settings-about-min");
                View("Shortcuts","settings-min");
                Assert(search.Text=="qab" && assigned.Checked && category.Text=="工具" && Equals(grid[1,0].Value,"QABX"),"retained edit and filters");
                ((Forms.Button)f.Controls.Find("NavEditing",true).Single()).PerformClick();
                Assert(!toggle.Checked && toggle.Visible && !updates.Visible && !grid.Visible && saved==null,"switches pending before OK");
                f.AcceptButton.PerformClick();
                Assert(saved!=null&&!saved.AttributeInPlace&&saved.DecimalPlaces==3&&saved.Shortcuts["LANDCAD_GRID"]=="QABX","save settings across pages");
            }
            using(var f=new SystemSettingsForm(prefs,x=>{throw new InvalidOperationException("快捷键重复");}){Opacity=0}){
                f.Show();
                ((Forms.Button)f.Controls.Find("NavShortcuts",true).Single()).PerformClick();
                var grid=(Forms.DataGridView)f.Controls.Find("Commands",true).Single();
                grid[1,0].Value="QQ";
                ((Forms.Button)f.Controls.Find("NavEditing",true).Single()).PerformClick();
                f.AcceptButton.PerformClick();
                Assert(f.Visible && grid.Visible && Equals(grid[1,0].Value,"QQ"),"return to shortcuts after failed save");
            }
            var json=new ProjectJson();
            var copy=json.Deserialize<UserPreferences>(json.Serialize(saved));
            Assert(!copy.AttributeInPlace && !copy.CheckUpdates,"switches retained");
            using(var f=new SystemSettingsForm(copy,x=>saved=x){Opacity=0}){
                f.Show();
                var toggle=(System.Windows.Forms.CheckBox)f.Controls.Find("AttributeInPlace",true).Single();
                toggle.Checked=true;
                ((Forms.Button)f.Controls.Find("NavUpdates",true).Single()).PerformClick();
                ((Forms.CheckBox)f.Controls.Find("CheckUpdates",true).Single()).Checked=true;
                f.CancelButton.PerformClick();
                Assert(!saved.AttributeInPlace&&!saved.CheckUpdates,"cancel does not save");
            }
            using(var tx=db.TransactionManager.StartTransaction())
            using(var attribute=new AttributeReference{TextString="测试图名",LayerId=db.LayerZero}){
                Assert(CadPlugins.AttributeInPlaceEditor.AttributeInPlaceEditorExtension.Editable(attribute,tx),"visible attribute");
                attribute.Invisible=true;
                Assert(!CadPlugins.AttributeInPlaceEditor.AttributeInPlaceEditorExtension.Editable(attribute,tx),"ignore invisible attribute");
            }
        }

        private static void TestPatternHoles(Database db,Editor ed,Action<string> log)
        {
            const double x=300000,y=220000;
            ed.Command("_.ZOOM","_W",Pt(x-500,y-500),Pt(x+6700,y+5200));
            foreach(bool linked in new[]{false,true})
            foreach(var style in new[]{HatchStyle.Normal,HatchStyle.Outer,HatchStyle.Ignore})
            foreach(string pattern in new[]{"DOTS","ANSI31"})
            {
                ObjectId id,cut;
                double gross;
                using(var tx=db.TransactionManager.StartTransaction()){
                    var model=Drawing.Model(db,tx);
                    var outer=Rect(x,y,6000,4000);
                    outer.SetPointAt(2,new Point2d(x+5800,y+4700));
                    outer.SetPointAt(3,new Point2d(x-200,y+4100));
                    var shell=Drawing.Append(model,tx,outer,db.LayerZero);
                    gross=outer.Area;
                    cut=Drawing.Append(model,tx,Rect(x+1800,y+1200,2400,1600),db.LayerZero).ObjectId;
                    var h=(Hatch)Drawing.Append(model,tx,new Hatch(),db.LayerZero);
                    h.SetHatchPattern(HatchPatternType.PreDefined,pattern);
                    h.PatternScale=15;h.PatternAngle=.25;h.Associative=linked;h.HatchStyle=style;
                    h.AppendLoop(HatchLoopTypes.External|HatchLoopTypes.Outermost,new ObjectIdCollection(new[]{shell.ObjectId}));
                    h.EvaluateHatch(true);id=h.ObjectId;
                    tx.Commit();
                }
                int CountInside(bool hole){
                    using(var tx=db.TransactionManager.StartOpenCloseTransaction()){
                        var h=(Hatch)tx.GetObject(id,OpenMode.ForRead);
                        Assert(h.NumberOfLoops==(hole?2:1)&&Math.Abs(h.Area-(gross-(hole?2400*1600:0)))<.01,"cut area");
                        Assert(h.Associative==linked&&h.PatternName==pattern&&Math.Abs(h.PatternScale-15)<1e-6&&Math.Abs(h.PatternAngle-.25)<1e-6,"preserve hatch settings");
                        int count=0;
                        bool In(Point3d p)=>p.X>x+1801&&p.X<x+4199&&p.Y>y+1201&&p.Y<y+2799;
                        using(var parts=new DBObjectCollection()){
                            h.Explode(parts);
                            foreach(DBObject obj in parts)using(obj){
                                if(obj is Line line&&In(line.GetClosestPointTo(Pt(x+3000,y+2000),false)))count++;
                                if(obj is DBPoint dot&&In(dot.Position))count++;
                            }
                            log($"{pattern} {style} link={linked} hole={hole} area={h.Area} loops={h.NumberOfLoops} entities={parts.Count} inside={count}");
                        }
                        return count;
                    }
                }
                ed.Command("_.REGEN");
                Assert(CountInside(false)>0,"pattern missing before cut");
                ed.Command("LANDCAD_ADDHOLE",id,SelectionSet.FromObjectIds(new[]{cut}),"");
                ed.Command("_.REGEN");
                Assert(CountInside(true)==0,"visible strokes inside "+style+" "+pattern);
                ed.Command("LANDCAD_PATCHHOLE",id,Pt(x+3300,y+2100),"");
                ed.Command("_.REGEN");
                Assert(CountInside(false)>0,"patched pattern missing");
            }
        }

        private static void TestPavingHoles(Database db,Editor ed)
        {
            const double x=1170000,y=84000;
            ObjectId module,rect,circle,crossing,duplicate,overlap,ellipse,copy;
            using(var tx=db.TransactionManager.StartTransaction())
            using(var shell=Rect(x,y,6000,4000))
            {
                var model=Drawing.CurrentSpace(db,tx);
                var settings=Drawing.ReadSettings(db,tx);
                settings.MillimetersPerUnit=1;
                var item=new DrawingItem{Role=Drawing.PavingArea,Name="Holes",Code="TestHoles",Pattern="Grid",
                    PavingLines=PavingPattern.Preset(0,400,200).ToArray(),PatternScale=1,OriginX=x+30,OriginY=y+50};
                Drawing.SaveSettings(db,tx,settings);
                var b=PavingModule.Create(db,tx,model,settings,item,new System.Collections.Generic.List<Polyline>{shell},db.LayerZero);
                module=b.ObjectId;
                ObjectId Add(Entity e)=>Drawing.Append(model,tx,e,db.LayerZero).ObjectId;
                var br=(BlockReference)b.Clone();
                br.Position=Pt(x+15000,y);
                br.Rotation=Math.PI/2;
                copy=Add(br);
                rect=Add(Rect(x+500,y+500,1100,900));
                circle=Add(new Circle(Pt(x+3400,y+1250),Vector3d.ZAxis,600));
                duplicate=Add(new Circle(Pt(x+3400,y+1250),Vector3d.ZAxis,600));
                crossing=Add(Rect(x+5200,y+2000,1300,1200));
                overlap=Add(Rect(x+3600,y+900,1200,900));
                ellipse=Add(new Ellipse(Pt(x+2250,y+3000),Vector3d.ZAxis,new Vector3d(900,0,0),.5,0,Math.PI*2));
                tx.Commit();
            }
            void Check(int count,double area)
            {
                using(var tx=db.TransactionManager.StartOpenCloseTransaction())
                {
                    var b=(BlockReference)tx.GetObject(module,OpenMode.ForRead);
                    var record=Drawing.PavingRecord(b,tx);
                    using(var net=PavingClip.Net(record))
                        Assert(record.PavingLoops.Length==count+1 && Math.Abs(net.Area-area)<.1 &&
                            record.OriginX==30 && record.OriginY==50,"Hole state: "+record.PavingLoops.Length+" "+net.Area+" expected "+count+" "+area);
                    var def=(BlockTableRecord)tx.GetObject(b.BlockTableRecord,OpenMode.ForRead);
                    Assert(def.Cast<ObjectId>().Count(i=>i.ObjectClass.DxfName=="LWPOLYLINE")==count+1,"Module control loops");
                    if(count>=2)
                        foreach(var line in def.Cast<ObjectId>().Select(i=>tx.GetObject(i,OpenMode.ForRead)).OfType<Line>())
                        {
                            var q=line.GetClosestPointTo(Pt(3400,1250),false);
                            Assert(q.DistanceTo(Pt(3400,1250))>=599.95,"Pattern strokes clipped inside hole");
                        }
                    Assert(!rect.IsErased && !circle.IsErased && !ellipse.IsErased,"Do not erase input boundaries");
                    var copyItem=Drawing.PavingRecord((BlockReference)tx.GetObject(copy,OpenMode.ForRead),tx);
                    Assert(copyItem.PavingLoops.Length==1,"Shared reference changed");
                }
            }
            double both=24000000-990000-Math.PI*360000;
            ed.Command("_.ZOOM","_W",Pt(x-500,y-500),Pt(x+6800,y+4600));
            ed.Command("LANDCAD_ADDHOLE",module,"_W",Pt(x+300,y+300),Pt(x+4100,y+2000),"");
            Check(2,both);
            SelectionSet PickOne(ObjectId id)=>SelectionSet.FromObjectIds(new[]{id});
            ed.Command("LANDCAD_ADDHOLE",module,PickOne(crossing),PickOne(overlap),PickOne(rect),"");
            Check(1,both+990000-800*1200);
            ed.Command("LANDCAD_ADDHOLE",module,PickOne(crossing),"");
            Check(1,both+990000);
            ed.Command("LANDCAD_ADDHOLE",module,PickOne(crossing),"");
            ed.Command("LANDCAD_PATCHHOLE",module,Pt(x+5500,y+2600),"");
            Check(1,both+990000);
            ed.Command("LANDCAD_ADDHOLE",module,PickOne(rect),PickOne(ellipse),PickOne(ellipse),"");
            Check(2,both);
            ed.Command("LANDCAD_PATCHHOLE",module,Pt(x+2600,y+2600),Pt(x+890,y+890),Pt(x+3400,y+1250),"");
            Check(0,24000000);
            using(var tx=db.TransactionManager.StartTransaction())
            {
                var p=(BlockReference)tx.GetObject(copy,OpenMode.ForRead);
                var id=Drawing.Append(Drawing.CurrentSpace(db,tx),tx,new Circle(Pt(800,850).TransformBy(p.BlockTransform),Vector3d.ZAxis,250),db.LayerZero).ObjectId;
                var h=new PavingHoles(db,tx,copy);
                Assert(h.Toggle(id)==1,"Rotated fill");
                h.Apply();
                var after=new PavingHoles(db,tx,copy);
                Assert(after.Patch(Pt(800,850).TransformBy(p.BlockTransform)),"Rotated patch");
                after.Apply();
                tx.Commit();
            }
            using(var tx=db.TransactionManager.StartTransaction())
            using(var shell=Rect(x,y,6000,4000))
            {
                var model=Drawing.CurrentSpace(db,tx);
                var settings=Drawing.ReadSettings(db,tx);
                var item=new DrawingItem{Role=Drawing.PavingArea,Name="Solid",Code="SolidHoles",Pattern="SOLID"};
                Commands.WritePaving(db,tx,model,settings,item,shell,new[]{(Curve)tx.GetObject(circle,OpenMode.ForRead)},db.LayerZero);
                var solid=(BlockReference)Drawing.Find(db,tx,item.Owner,model.ObjectId);
                var holes=new PavingHoles(db,tx,solid.ObjectId);
                Assert(holes.Toggle(circle)==-1 && holes.Toggle(rect)==1,"Toggle pre-existing circle with opposite seam");
                holes.Apply();
                var data=Drawing.PavingRecord(solid,tx);
                Assert(data.PavingLoops.Length==2 && !PavingGeometry.Contains(data.PavingLoops,Pt(850,800)) &&
                    PavingGeometry.Contains(data.PavingLoops,Pt(3400,1250)),"Solid paving cut and patch");
            }
            foreach(bool associative in new[]{true,false})
            {
                ObjectId id;
                using(var tx=db.TransactionManager.StartTransaction())
                {
                    var model=Drawing.CurrentSpace(db,tx);
                    var boundary=Drawing.Append(model,tx,Rect(x,y,6000,4000),db.LayerZero);
                    var hatch=(Hatch)Drawing.Append(model,tx,new Hatch(),db.LayerZero);
                    hatch.SetHatchPattern(HatchPatternType.PreDefined,"SOLID");
                    hatch.Associative=associative;
                    hatch.HatchStyle=HatchStyle.Normal;
                    hatch.AppendLoop(HatchLoopTypes.External|HatchLoopTypes.Outermost,new ObjectIdCollection(new[]{boundary.ObjectId}));
                    hatch.EvaluateHatch(true);
                    id=hatch.ObjectId;
                    tx.Commit();
                }
                void Native(int count,double area)
                {
                    // Finish a CAD command before reading the cached area of a newly created hatch.
                    ed.Command("_.REGEN");
                    using(var tx=db.TransactionManager.StartOpenCloseTransaction())
                    {
                        var h=(Hatch)tx.GetObject(id,OpenMode.ForRead);
                        Assert(h.NumberOfLoops==count+1 && Math.Abs(h.Area-area)<.1 && h.Associative==associative,
                            "Native hatch loops/area "+h.NumberOfLoops+" "+h.Area+" expected "+count+" "+area+" assoc="+associative);
                    }
                }
                Native(0,24000000);
                ed.Command("LANDCAD_ADDHOLE",id,PickOne(rect),PickOne(circle),"");
                Native(2,both);
                ed.Command("LANDCAD_ADDHOLE",id,PickOne(duplicate),"");
                Native(1,23010000);
                ed.Command("LANDCAD_PATCHHOLE",id,Pt(x+1000,y+1000),"");
                Native(0,24000000);
                ed.Command("LANDCAD_ADDHOLE",id,PickOne(ellipse),"");
                Native(1,24000000-Math.PI*900*450);
                ed.Command("LANDCAD_ADDHOLE",id,PickOne(ellipse),"");
                Native(0,24000000);
                ed.Command("LANDCAD_ADDHOLE",id,PickOne(crossing),"");
                ed.Command("_.REGEN");
                using(var tx=db.TransactionManager.StartOpenCloseTransaction())
                {
                    var nativeCut=(Hatch)tx.GetObject(id,OpenMode.ForRead);
                    Assert(Math.Abs(nativeCut.Area-23040000)<.1,"Native crossing cut "+nativeCut.Area);
                }
                ed.Command("LANDCAD_PATCHHOLE",id,Pt(x+5500,y+2600),"");
                Native(0,24000000);
            }
        }

        private static void TestPatternGrips(Database db,Editor ed)
        {
            var pattern=LinePattern.Library(msg=>{throw new InvalidOperationException(msg);})[0];
            ObjectId id,copyId;
            using(var tx=db.TransactionManager.StartTransaction())
            using(var path=new Polyline())
            {
                path.AddVertexAt(0,new Point2d(965000,0),0,0,0);
                path.AddVertexAt(1,new Point2d(967000,0),.2,0,0);
                path.AddVertexAt(2,new Point2d(969000,0),0,0,0);
                var block=Commands.InsertLinePattern(db,tx,path,pattern,120,0);
                id=block.ObjectId;
                var item=Drawing.GripRecord(block,tx);
                Assert(Drawing.PavingRecord(block,tx)==null && Drawing.ReadItem(block,tx,Drawing.ReadSettings(db,tx))==null,
                    "Line pattern must not be treated as paving area");
                var grips=PavingGrips.Positions(block,item);
                Assert(grips.Length==5 && grips[1].DistanceTo(Pt(966000,0))<1e-6,"Vertex and segment grips");
                Assert(PointScheduleDoubleClick.HitPaving(block,tx,Pt(966000,0),5),"Double click inside pattern band");
                var d=item.LineDesign;
                Assert(d.NextMode(1,0)==1 && d.NextMode(1,1)==2 && d.NextMode(1,2)==0 &&
                    d.NextMode(2,0)==4 && d.NextMode(3,0)==3 && d.NextMode(0,0)==0,"Ctrl cycle");
                Assert(d.EditGrip(1,1,Pt(1000,0),new Vector3d(0,100,0)).Length==12 &&
                    Math.Abs(d.EditGrip(1,2,Pt(1000,0),new Vector3d(0,100,0))[2]+.1)<1e-6 &&
                    d.EditGrip(3,3,Pt(3000,0),Vector3d.XAxis)[5]==0 &&
                    d.EditGrip(2,4,Pt(2000,0),Vector3d.XAxis).Length==6,"Ctrl preview geometry");
                var added=d.ChangeVertex(1,Pt(800,0));
                using(var render=d.RenderPath(added)) Assert(render.NumberOfVertices==3 && added.Length==12,"Collinear vertex retained");
                d.Path=added;
                d.Path=d.ChangeVertex(2,null);
                Assert(d.Path.Length==9 && d.Path[5]==.2,"Remove vertex, retain next arc");
                tx.Commit();
            }
            using(var tx=db.TransactionManager.StartTransaction())
            {
                var original=(BlockReference)tx.GetObject(id,OpenMode.ForRead);
                var copy=(BlockReference)original.Clone();
                copy.Position=Pt(965000,5000);
                copy.Rotation=Math.PI/2;
                Drawing.Append(Drawing.Model(db,tx),tx,copy,original.LayerId);
                copyId=copy.ObjectId;
                tx.Commit();
            }
            using(var tx=db.TransactionManager.StartTransaction())
            {
                var original=(BlockReference)tx.GetObject(id,OpenMode.ForRead);
                var copy=(BlockReference)tx.GetObject(copyId,OpenMode.ForRead);
                var data=Drawing.GripRecord(copy,tx);
                var settings=Drawing.ReadSettings(db,tx);
                PavingGrips.Commit(copy,tx,settings,data,new[]{1},new Vector3d(-200,0,0));
                var moved=PavingGrips.Positions(copy,Drawing.GripRecord(copy,tx));
                Assert(Math.Abs(moved[0].X-964800)<.001 && Math.Abs(moved[2].X-964800)<.001 &&
                    Math.Abs(moved[4].X-965000)<.001 && original.BlockTableRecord!=copy.BlockTableRecord &&
                    Drawing.GripRecord(original,tx).LineDesign.Path[1]==0,"Rotated copy segment editing and isolation "+string.Join(" ",moved)+" shared="+(original.BlockTableRecord==copy.BlockTableRecord)+" source="+Drawing.GripRecord(original,tx).LineDesign.Path[1]);
                var arc=data.LineDesign.Path[5];
                PavingGrips.Commit(copy,tx,settings,data,new[]{3},new Vector3d(80,0,0));
                var adjusted=PavingGrips.Positions(copy,Drawing.GripRecord(copy,tx));
                Assert(Math.Abs(data.LineDesign.Path[5]-arc)>.001 && adjusted[2].DistanceTo(moved[2])<.001
                    && adjusted[4].DistanceTo(moved[4])<.001,"Arc midpoint changes bulge, retains both endpoints");
                tx.Commit();
            }
            using(var tx=db.TransactionManager.StartTransaction())
            {
                var original=(BlockReference)tx.GetObject(id,OpenMode.ForRead);
                var copy=(BlockReference)original.Clone();
                copy.Position=Pt(965000,10000);
                Drawing.Append(Drawing.Model(db,tx),tx,copy,original.LayerId);
                PavingGrips.Commit(copy,tx,Drawing.ReadSettings(db,tx),Drawing.GripRecord(copy,tx),new[]{1},new Vector3d(0,150,0));
                Assert(copy.BlockTableRecord!=original.BlockTableRecord && Drawing.GripRecord(original,tx).LineDesign.Path[1]==0
                    && Drawing.GripRecord(copy,tx).LineDesign.Path[1]==150,"Edit a clone immediately after appending it");
                tx.Commit();
            }
            ed.Command("_.ZOOM","_W",Pt(964000,-1200),Pt(971000,1200));
            ed.Command("_.STRETCH","_C",Pt(969500,700),Pt(968500,-700),"","_non",Pt(969000,0),"_non",Pt(969400,0));
            string file=Path.Combine(Environment.CurrentDirectory,"linegrips.dwg");
            db.SaveAs(file,DwgVersion.Current);
            using(var reopened=new Database(false,true))
            {
                reopened.ReadDwgFile(file,FileOpenMode.OpenForReadAndAllShare,false,null);
                using(var tx=reopened.TransactionManager.StartTransaction())
                {
                    var br=(BlockReference)tx.GetObject(reopened.GetObjectId(false,id.Handle,0),OpenMode.ForRead);
                    var data=Drawing.GripRecord(br,tx);
                    var pts=PavingGrips.Positions(br,data);
                    Assert(Math.Abs(pts[4].X-969400)<.001 && pts[0]==Pt(965000,0) && data.LineDesign.Width==120,
                        "Line pattern STRETCH + DWG round trip "+pts[4]);
                    PavingGrips.Commit(br,tx,Drawing.ReadSettings(reopened,tx),data,new[]{0},new Vector3d(-100,0,0));
                    Assert(Drawing.GripRecord(br,tx).LineDesign.Path[0]==-100,"Re-edit stored pattern");
                }
            }
        }

        private static void TestLinePatterns(Database db)
        {
            var patterns=LinePattern.Library(msg=>{throw new InvalidOperationException(msg);});
            Assert(patterns.Length>=26 && patterns[0].Name=="45度线","Missing standard DWG patterns");
            var origin=new Point3d(840000,370000,25);
            using(var line=new Line(origin,origin+Vector3d.XAxis*1200))
            using(var path=PavingLoft.Path(line))
            using(var tx=db.TransactionManager.StartTransaction())
            {
                foreach(var pattern in patterns)
                {
                    var strokes=pattern.Along(path,120,0).ToArray();
                    Assert(strokes.Length>0 && strokes.SelectMany(s=>s).All(p=>
                        p.X>=origin.X-.001 && p.X<=origin.X+1200.001 &&
                        Math.Abs(p.Y-origin.Y)<=60.001 && Math.Abs(p.Z-origin.Z)<.001),
                        "Pattern outside band "+pattern.Name);
                }
                for(int side=0;side<=2;side++)
                {
                    var block=Commands.InsertLinePattern(db,tx,path,patterns[0],120,side);
                    var box=block.GeometricExtents;
                    double low=origin.Y+(side==0 ? -60 : side==1 ? -120 : 0);
                    Assert(Math.Abs(box.MinPoint.Y-low)<.001 && Math.Abs(box.MaxPoint.Y-low-120)<.001 &&
                        Math.Abs(box.MinPoint.Z-25)<.001 && Math.Abs(box.MaxPoint.X-origin.X-1200)<.001 &&
                        ((BlockTableRecord)tx.GetObject(block.BlockTableRecord,OpenMode.ForRead)).Cast<ObjectId>().Count()==90,
                        "45 degree width/side/repeats "+side+" "+box);
                }
                using(var circle=new Circle(origin,Vector3d.ZAxis,500))
                using(var ring=PavingLoft.Path(circle))
                {
                    var pts=patterns.First(p=>p.Name=="波浪线").Along(ring,120,0).SelectMany(s=>s).ToArray();
                    Assert(pts.Length>100 && pts.All(p=>Math.Abs(p.DistanceTo(origin)-500)<60.001),"Circle pattern");
                }
                path.AddVertexAt(2,new Point2d(origin.X+1200,origin.Y+1200),0,0,0);
                path.SetBulgeAt(1,.25);
                Assert(patterns[0].Along(path,120,0).Count()>90,"Pattern with mixed line and arc");
                using(var rect=new Polyline(4){Closed=true})
                {
                    rect.AddVertexAt(0,new Point2d(0,0),0,0,0);
                    rect.AddVertexAt(1,new Point2d(1200,0),0,0,0);
                    rect.AddVertexAt(2,new Point2d(1200,1200),0,0,0);
                    rect.AddVertexAt(3,new Point2d(0,1200),0,0,0);
                    var circles=Commands.InsertLinePattern(db,tx,rect,patterns.First(p=>p.Name=="圆环"),120,0);
                    var circleItem=Drawing.GripRecord(circles,tx);
                    var lastEdge=circleItem.LineDesign.Stretch(new[]{7},new Vector3d(-120,0,0));
                    Assert(PavingGrips.Positions(circles,circleItem).Length==8 && lastEdge[0]==-120 &&
                        lastEdge[9]==-120 && lastEdge[3]==1200 && lastEdge[6]==1200,"Closed path wraparound midpoint");
                    var def=(BlockTableRecord)tx.GetObject(circles.BlockTableRecord,OpenMode.ForRead);
                    var rings=def.Cast<ObjectId>().Select(id=>(Circle)tx.GetObject(id,OpenMode.ForRead)).ToArray();
                    Assert(rings.Length==40 && rings.All(c=>Math.Abs(c.Radius-60)<.001)
                        && rings.Select(c=>c.Center).Distinct().Count()==40,"Round corners on closed path");
                    var straight=patterns[0].Along(rect,120,0).Where(s=>s.All(p=>p.Y<100 && p.X>160 && p.X<480)).ToArray();
                    Assert(straight.Length>0 && straight.All(s=>Math.Abs(Math.Abs(s.Last().X-s[0].X)-
                        Math.Abs(s.Last().Y-s[0].Y))<.001),"Miter skew outside corner");
                }
                // Roll back the temporary anonymous blocks together.
            }
        }

        private static void TestBatchAreas(Editor ed, Database db)
        {
            const double x=7800000, y=6030000;
            var ids=new System.Collections.Generic.List<ObjectId>();
            using(var tx=db.TransactionManager.StartTransaction())
            {
                var model=Drawing.Model(db,tx);
                var s=Drawing.ReadSettings(db,tx);
                s.MillimetersPerUnit=1; s.GroundAreaPrecision=1; s.ShowGroundCoverLabelUnits=true;
                Drawing.SaveSettings(db,tx,s);
                void Bed(Polyline p)
                {
                    Drawing.Append(model,tx,p,db.LayerZero);
                    Drawing.SaveItem(p,new DrawingItem{ Role=Drawing.Temporary },tx,s);
                    ids.Add(p.ObjectId);
                }
                Bed(Rect(x,y,1000,1200));
                Bed(Rect(x+1200,y+1700,1000,1200));
                Bed(Rect(x+2400,y+3300,1000,1200));
                Bed(Rect(x+7000,y,10,20));
                ids.Add(Drawing.Append(model,tx,Rect(x+9000,y,2000,1500),db.LayerZero).ObjectId);
                tx.Commit();
            }
            var before=Items(db,Drawing.Label);
            SelectionSet All()=>SelectionSet.FromObjectIds(ids.ToArray());
            ed.Command("LANDCAD_BATCHAREA",All(),"",Pt(x+9500,y+2000));
            var first=Items(db,Drawing.Label).Except(before).ToArray();
            Assert(first.Length==3,"Batch horizontal count "+first.Length);
            var tables=Items(db,Drawing.Table);
            ed.Command("LANDCAD_AREATABLE",SelectionSet.FromObjectIds(first),"",Pt(x+55000,y));
            var schedule=Items(db,Drawing.Table).Except(tables).Single();
            using(var tx=db.TransactionManager.StartOpenCloseTransaction())
            {
                var table=(Table)tx.GetObject(schedule,OpenMode.ForRead);
                var visible=GroundColumns.Visible(Drawing.ReadSettings(db,tx));
                int column=visible.Take(GroundColumns.Area).Count(v=>v);
                Assert(table.Cells[3,2].TextString=="未名植物" && table.Cells[3,column].TextString=="3.6",
                    "Batch areas must total 3.6 square metres");
            }
            using(var tx=db.TransactionManager.StartTransaction())
            {
                var s=Drawing.ReadSettings(db,tx);
                foreach(var id in first)
                {
                    var l=(MLeader)tx.GetObject(id,OpenMode.ForRead);
                    var item=Drawing.ReadItem(l,tx,s);
                    Assert(l.Visible && item.Ground.Name=="未名植物" && item.GroundLabelMode=="ground-area" &&
                        Math.Abs(Commands.GroundMarkArea(l,tx,s,item)-1.2)<1e-7,"Batch metadata");
                    using(var text=l.MText)Assert(text.Contents.Contains("未名植物 1.2 m²"),"Batch text: "+text.Contents);
                    Assert(PointLabelGrips.TryLine(l,out int line),"Missing batch grips");
                    var pts=PointLabelGrips.Positions(l,line);
                    Assert(Math.Abs(pts[0].Y-pts[1].Y)<1e-5 && Math.Abs(pts[1].Y-pts[2].Y)<1e-5 &&
                        Math.Abs(pts[2].X-x-9500)<1e-5,"Horizontal layout "+pts[0]+" "+pts[2]);
                }
                var plant=new GroundPlant {Name="茶梅"};
                s.GroundPlants.Add(plant);
                Assert(Commands.BrushGround(db,tx,s,plant,first,out _)==3,"Batch brush");
                tx.Commit();
            }
            ed.Command("LANDCAD_BATCHAREA",All(),"");
            Assert(Items(db,Drawing.Label).Except(before).Count()==3,"Batch suppress duplicates");
            ed.Command("LANDCAD_BATCHAREA","D","S",0.0,All(),"",Pt(x-500,y-3000));
            var more=Items(db,Drawing.Label).Except(before).Except(first).ToArray();
            Assert(more.Length==4,"Batch keywords D and S: "+more.Length);
            using(var tx=db.TransactionManager.StartOpenCloseTransaction())
            {
                foreach(var id in more)
                {
                    var l=(MLeader)tx.GetObject(id,OpenMode.ForRead);
                    Assert(PointLabelGrips.TryLine(l,out int line),"Vertical grips");
                    var pts=PointLabelGrips.Positions(l,line);
                    Assert(Math.Abs(pts[0].X-pts[1].X)<1e-6 && pts[1].Y<pts[0].Y && pts[2].X<pts[1].X,"Batch below left");
                }
            }

            var concave=new Polyline(6){Closed=true};
            int idx=0;
            foreach(var point in new[]{(0,0),(4000,0),(4000,600),(600,600),(600,4000),(0,4000)})
                concave.AddVertexAt(idx++,new Point2d(x+20000+point.Item1,y+point.Item2),0,0,0);
            ObjectId lShape;
            using(var tx=db.TransactionManager.StartTransaction())
            {
                lShape=Drawing.Append(Drawing.Model(db,tx),tx,concave,db.LayerZero).ObjectId;
                Drawing.SaveItem(concave,new DrawingItem{Role=Drawing.Temporary},tx,Drawing.ReadSettings(db,tx));
                tx.Commit();
            }
            var current=Items(db,Drawing.Label);
            ed.Command("LANDCAD_BATCHAREA",lShape,"",Pt(x+30000,y+15000));
            var lone=Items(db,Drawing.Label).Except(current).Single();
            using(var tx=db.TransactionManager.StartOpenCloseTransaction())
            {
                var leader=(MLeader)tx.GetObject(lone,OpenMode.ForRead);
                var settings=Drawing.ReadSettings(db,tx);
                var center=leader.GetFirstVertex(0);
                using(var picker=new ClosedAreaPicker(ed,tx,Drawing.Model(db,tx),settings,true))
                    Assert(picker.At(center)?.ObjectId==lShape,"Concave anchor must be inside");
                Assert(Math.Abs(Drawing.ReadItem(leader,tx,settings).GroundArea-4.44)<1e-7,"Concave net area");
            }

            foreach(int side in new[]{-1,1})
            foreach(int up in new[]{-1,1})
            {
                var axis=Vector3d.XAxis.RotateBy(.36,Vector3d.ZAxis);
                var normal=Vector3d.ZAxis.CrossProduct(axis);
                var rows=Enumerable.Range(0,8).Select(i=>new BatchAreaLayout.Row {
                    Anchor=Point3d.Origin+axis*(i*900)+normal*(i%3*700), Width=2100 }).ToArray();
                var layout=new BatchAreaLayout(rows,axis,200);
                layout.Place(layout.At(side*10000,up*9000));
                foreach(var r in rows)
                    Assert(Math.Abs((r.End-Point3d.Origin).DotProduct(axis)-side*10000)<1e-6,
                        "Raised and lowered landings must follow cursor X");
                foreach(var r in rows)
                foreach(var other in rows.Where(o=>o!=r && side*(o.X-r.X)>0))
                    Assert(up*(r.Bend-other.Bend).DotProduct(normal)>400,"Vertical tail must clear each stem");

                var dense=Enumerable.Range(0,5).Select(i=>new BatchAreaLayout.Row {
                    Anchor=Point3d.Origin+axis*(i%2*10)+normal*(i*20), SafeShift=500,Width=1700+i*50 }).ToArray();
                var grouped=new BatchAreaLayout(dense,axis,200);
                var centers=dense.Select(r=>r.Anchor).ToArray();
                grouped.Place(grouped.At(side*5000,up*3000));
                var xs=dense.Select(r=>(r.Bend-Point3d.Origin).DotProduct(axis)).OrderBy(v=>v).ToArray();
                Assert(xs.Skip(1).Select((v,i)=>v-xs[i]).Min()>125 &&
                    dense.All(r=>Math.Abs((r.Bend-r.Anchor).DotProduct(axis))<1e-6),"Parallel separated stems");
                grouped.Place(grouped.At(side*5000,40));
                for(int i=0;i<dense.Length;i++)
                {
                    var row=dense[i];
                    Assert(row.Anchor.DistanceTo(centers[i])<1e-6 &&
                        Math.Abs((row.End-row.Bend).DotProduct(normal))<1e-6 &&
                        Math.Abs((row.End-Point3d.Origin).DotProduct(axis)-side*5000)<1e-6 &&
                        (i==0 || (row.Bend-dense[i-1].Bend).DotProduct(normal)>430),
                        "Horizontal rows: spread bends, restore area centers, keep common end X");
                }
                grouped.Place(grouped.At(side*100,up*5000));
                Assert(dense.All(r=>side*(r.End-r.Bend).DotProduct(axis)>=r.Width-1e-6),
                    "Crowded landings need minimum text width");
                dense[0].SafeShift=3;
                grouped.Place(grouped.At(side*8000,up*4000));
                Assert(dense[0].Anchor.DistanceTo(centers[0])<=3.000001,
                    "A narrow region must contain its displaced arrow");
            }
        }

        private static void TestBlockFinder(Database db)
        {
            using (var tx = db.TransactionManager.StartTransaction())
            {
                var table = (BlockTable)tx.GetObject(db.BlockTableId, OpenMode.ForWrite);
                var definition = new BlockTableRecord { Name = "Test finder block" };
                var definitionId = table.Add(definition);
                tx.AddNewlyCreatedDBObject(definition, true);
                Drawing.Append(definition, tx, new Circle(Point3d.Origin, Vector3d.ZAxis, 150), db.LayerZero);
                var space = Drawing.Model(db, tx);
                var first = Drawing.Append(space, tx, new BlockReference(Pt(8000, 12000), definitionId), db.LayerZero).ObjectId;
                var second = Drawing.Append(space, tx, new BlockReference(Pt(22000, 14000), definitionId), db.LayerZero).ObjectId;
                var unselected = Drawing.Append(space, tx, new BlockReference(Pt(42000, 14000), definitionId), db.LayerZero).ObjectId;
                var groups = BlockFindGroup.Read(db, tx, new[] { second, first, second });
                Assert(groups.Length == 1 && groups[0].Name == definition.Name &&
                    groups[0].Blocks.SequenceEqual(new[] { first, second }) && !groups[0].Blocks.Contains(unselected),
                    "The finder must group ordinary references by definition and stay within the selected ids.");
            }
            using (var ring = BlockFindMarkers.CreateRing(new Point3d(30, 60, 10), 150, 6, Matrix3d.Identity))
            {
                Assert(ring.ObjectId.IsNull && ring.Database == null && ring.Closed && ring.NumberOfVertices == 2 &&
                    ring.Color.Red == 255 && ring.Color.Green == 0 && ring.Color.Blue == 0 && ring.Transparency.Alpha == 128 &&
                    ring.GetStartWidthAt(0) == 6 && ring.GetStartWidthAt(1) == 6 && ring.GetBulgeAt(0) == 1 && ring.GetBulgeAt(1) == 1,
                    "The red locator must be a non-persistent, thick circle at half opacity.");
            }
        }

        private static void TestScopedOutputs(Editor ed, Database db)
        {
            var source = Items(db, Drawing.Point).First();
            var area = Items(db, Drawing.PlantArea).First();
            var before = Items(db, Drawing.Label);
            ed.Command("LANDCAD_LABEL", SelectionSet.FromObjectIds(new[] { source }), "", Pt(60000, 21000));
            var pointLabel = Items(db, Drawing.Label).Except(before).Single();
            before = Items(db, Drawing.Label);
            ed.Command("LANDCAD_LABEL", SelectionSet.FromObjectIds(new[] { area }), "", Pt(100, 0), Pt(3000, 5200));
            var areaLabel = Items(db, Drawing.Label).Except(before).Single();
            using (var tx = db.TransactionManager.StartOpenCloseTransaction())
            {
                var project = Drawing.ReadSettings(db,tx);
                var label = Drawing.ReadItem((MLeader)tx.GetObject(areaLabel,OpenMode.ForRead),tx,project);
                var plant = Drawing.ReadItem((Polyline)tx.GetObject(area,OpenMode.ForRead),tx,project);
                Assert(label.Ground?.Name == plant.Name && label.Ground.Density == plant.Density && label.GroundArea > 0 &&
                    Commands.ExtractGround(db,tx,project,new[]{areaLabel}) == 1 &&
                    Math.Abs(Commands.GroundAmounts(db,tx,project).Values.Sum()-label.GroundArea)<1e-7,
                    "Ground attributes and measured area must be stored on the native leader and extractable from it.");
            }
            var tables = Items(db, Drawing.Table);
            ed.Command("LANDCAD_TABLE", "Point", "All", Pt(360000, 300000));
            var pointTable = Items(db, Drawing.Table).Except(tables).Single();
            tables = Items(db, Drawing.Table);
            ed.Command("LANDCAD_REFRESHAREATABLE"); // No placed area schedule yet.
            ed.Command("LANDCAD_AREATABLE", SelectionSet.FromObjectIds(new[] {areaLabel}), "", Pt(360000, 288000));
            var areaTable = Items(db, Drawing.Table).Except(tables).Single();
            using (var tx = db.TransactionManager.StartTransaction())
            {
                var settings = Drawing.ReadSettings(db, tx);
                var groundTable = (Table)tx.GetObject(areaTable,OpenMode.ForRead);
                var groundData = Drawing.ReadItem(groundTable,tx,settings).PointSchedule;
                Assert(groundTable.Columns.Count == 11 && groundTable.Cells[1,GroundColumns.Height].TextString == "规格" &&
                    groundData.GroundSchedule && groundData.Rows.Single().At(GroundColumns.Unit - 1) == "m²", "Ground table grouped header");
                var legacy = (MLeader)tx.GetObject(pointLabel, OpenMode.ForWrite);
                var spec = Drawing.ReadItem(legacy, tx, settings);
                spec.Category = null;
                Drawing.SaveItem(legacy, spec, tx, settings);
                legacy.TextHeight = 137;
                ((MLeader)tx.GetObject(areaLabel, OpenMode.ForWrite)).TextHeight = 151;
                ((Table)tx.GetObject(pointTable, OpenMode.ForWrite)).Cells[0, 0].TextString = "Point marker";
                ((Table)tx.GetObject(areaTable, OpenMode.ForWrite)).Cells[0, 0].TextString = "Area marker";
                tx.Commit();
            }

            using(var tx=db.TransactionManager.StartTransaction())
            {
                var leader=(MLeader)tx.GetObject(pointLabel,OpenMode.ForWrite);
                using(var text=leader.MText){text.Contents="Wrong 99";leader.MText=text;}
                tx.Commit();
            }
            pickedScope=Array.Empty<ObjectId>();
            ed.Command("LC_TEST_AUDIT_SCOPE","");
            Assert(pickedScope==null,"blank audit selection");
            ed.Command("LC_TEST_AUDIT_SCOPE",SelectionSet.FromObjectIds(new[]{source,pointLabel}),"");
            Assert(pickedScope?.Length==2 && pickedScope.Contains(source) && pickedScope.Contains(pointLabel),"explicit audit selection");
            using(var tx=db.TransactionManager.StartOpenCloseTransaction())
            {
                var rows=Commands.AuditPoints(db,tx,new[]{pointLabel,areaLabel});
                Assert(rows.Length==1 && rows[0].CanUpdate && rows[0].Marked==99 && rows[0].Plants.Length==1 &&
                    rows[0].Issue.Contains("名称") && rows[0].Issue.Contains("数量"),"audit legacy edited label");
            }
            ed.Command("LANDCAD_CHECKAREALABEL");
            using (var tx = db.TransactionManager.StartOpenCloseTransaction())
                Assert(((MLeader)tx.GetObject(pointLabel, OpenMode.ForRead)).TextHeight == 137 &&
                    ((MLeader)tx.GetObject(areaLabel, OpenMode.ForRead)).TextHeight == 151, "Both scoped checks must be read-only.");
            using(var tx=db.TransactionManager.StartTransaction())
            {
                var row=Commands.AuditPoints(db,tx,new[]{source}).Single(r=>r.Leader==pointLabel);
                Commands.CorrectPointLabel(db,tx,row);
                tx.Commit();
            }
            using (var tx = db.TransactionManager.StartOpenCloseTransaction())
            {
                var settings = Drawing.ReadSettings(db, tx);
                Assert(Commands.AuditPoints(db,tx,new[]{pointLabel}).Single().Marked==1 &&
                    ((MLeader)tx.GetObject(pointLabel, OpenMode.ForRead)).TextHeight==137 &&
                    ((MLeader)tx.GetObject(areaLabel, OpenMode.ForRead)).TextHeight == 151 &&
                    ((Table)tx.GetObject(pointTable, OpenMode.ForRead)).Cells[0, 0].TextString == "Point marker",
                    "Correct one legacy label and leave area labels, text height and tables unchanged.");
            }
            ed.Command("LANDCAD_REFRESHPOINTTABLE", "", "");
            using (var tx = db.TransactionManager.StartOpenCloseTransaction())
                Assert(((Table)tx.GetObject(pointTable, OpenMode.ForRead)).Cells[0, 0].TextString == "点状苗木表" &&
                    ((Table)tx.GetObject(areaTable, OpenMode.ForRead)).Cells[0, 0].TextString == "Area marker", "Only the point table must refresh.");
            ed.Command("LANDCAD_REFRESHAREATABLE", SelectionSet.FromObjectIds(new[] {areaLabel}), "", "");
            using (var tx = db.TransactionManager.StartOpenCloseTransaction())
                Assert(((Table)tx.GetObject(areaTable, OpenMode.ForRead)).Cells[0, 0].TextString == "灌木地被面积表" &&
                    ((MLeader)tx.GetObject(areaLabel, OpenMode.ForRead)).TextHeight == 151, "Area refresh must cover area tables only.");
        }

        private static void TestPointSchedule(Editor ed, Database db)
        {
            ObjectId first, second;
            using (var tx = db.TransactionManager.StartTransaction())
            {
                var model = Drawing.Model(db, tx);
                var settings = Drawing.ReadSettings(db, tx);
                var definitions = (BlockTable)tx.GetObject(db.BlockTableId, OpenMode.ForWrite);
                var definition = new BlockTableRecord { Name = "SCHEDULE_PROBE_TREE" };
                var definitionId = definitions.Add(definition);
                tx.AddNewlyCreatedDBObject(definition, true);
                Drawing.Append(definition, tx, new Circle(Point3d.Origin, Vector3d.ZAxis, 750), db.LayerZero);
                var plant = new PlantLegend { Code = "SCHEDULE-PROBE", Name = "统计乔木", Latin = "Testus arbor", Form = "乔木", Foliage = "落叶",
                    Diameter = "18-20", Height = "600-650", Crown = "400-450", Unit = "株", Notes = "冠形完整",
                    Definition = definitionId.Handle.ToString() };
                settings.Legends.Add(plant);
                Drawing.SaveSettings(db, tx, settings);
                var a = new BlockReference(Pt(480000, 500000), definitionId);
                var b = new BlockReference(Pt(495000, 500000), definitionId);
                first = Drawing.Append(model, tx, a, db.LayerZero).ObjectId;
                second = Drawing.Append(model, tx, b, db.LayerZero).ObjectId;
                Drawing.SaveItem(a, plant.Item(), tx, settings);
                Drawing.SaveItem(b, plant.Item(), tx, settings);
                tx.Commit();
            }
            var sourceBlocks = SelectionSet.FromObjectIds(new[] { first, second });
            var previous = Items(db, Drawing.Label);
            ed.Command("LANDCAD_LABEL", sourceBlocks, "", first, Pt(480000, 500000), Pt(493000, 505000));
            ed.Command("LANDCAD_LABEL", SelectionSet.FromObjectIds(new[] { first }), "", Pt(480000, 507000));
            var leaders = Items(db, Drawing.Label).Except(previous).ToArray();
            Assert(leaders.Length == 2, "Expected both a group and a duplicate plant label.");
            var range = Append(db, Rect(470000, 490000, 35000, 20000));
            var circle = Append(db, new Circle(Pt(489000, 500000), Vector3d.ZAxis, 22000));

            ObjectId Check(string mode, SelectionSet selection, string category, double x, int count)
            {
                var before = Items(db, Drawing.Table);
                var arguments = new System.Collections.Generic.List<object> { "LANDCAD_POINTTABLE" };
                if (mode != null) arguments.Add(mode);
                arguments.Add(selection);
                arguments.Add("");
                if (category != null) arguments.Add(category);
                arguments.Add(Pt(x, 520000));
                ed.Command(arguments.ToArray());
                var tables = Items(db, Drawing.Table).Except(before).ToArray();
                Assert(tables.Length == 1, "Schedule must create a table for scope " + mode + " and category " + category + ".");
                var id = tables[0];
                using (var tx = db.TransactionManager.StartOpenCloseTransaction())
                {
                    var table = (Table)tx.GetObject(id, OpenMode.ForRead);
                    var data = Drawing.ReadItem(table, tx, Drawing.ReadSettings(db, tx)).PointSchedule;
                    Assert(table.Columns.Count == 10 && table.Cells[0, 0].TextString == "乔灌数量统计表" &&
                        table.Cells[1, 1].TextString == "图例" && MatchesIcon(tx, db, table.Cells[3, 1], data.Rows[0]) &&
                        table.Cells[3, 1].Contents[0].IsAutoScale && table.Cells[1, 4].TextString == "规格" &&
                        table.Cells[3, 3].TextString == "Testus arbor" && table.Rows[3].Height < table.Cells[3, 2].TextHeight * 2.7 &&
                        table.Cells[0, 0].Alignment == CellAlignment.MiddleCenter && table.Cells[1, 1].Alignment == CellAlignment.MiddleCenter &&
                        table.Cells[3, 1].Alignment == CellAlignment.MiddleCenter &&
                        data.Category == (category == null ? 0 : int.Parse(category)) && data.Rows.Count == 1 &&
                        new[] { 2, 4, 5, 6, 7, 8, 9 }.Select(col => table.Cells[3, col].TextString)
                            .SequenceEqual(new[] { "统计乔木", "18-20", "600-650", "400-450", count.ToString(), "株", "冠形完整" }),
                        "Native schedule " + mode + " height " + table.Rows[3].Height + "/" + table.Cells[3, 2].TextHeight +
                        ", icon " + table.Cells[3, 1].BlockTableRecordId + "/" + table.Cells[3, 1].Contents[0].IsAutoScale +
                        ", body " + string.Join("|", Enumerable.Range(0, table.Columns.Count).Select(c => table.Cells[3, c].TextString)) +
                        ", header " + string.Join("|", Enumerable.Range(0, table.Columns.Count).Select(c => table.Cells[1, c].TextString)));
                }
                return id;
            }

            var selectedTable = Check(null, sourceBlocks, null, 450000, 2);
            Check("D", SelectionSet.FromObjectIds(leaders), "4", 490000, 2);
            var ranged = Check("T", SelectionSet.FromObjectIds(new[] { range }), "1", 530000, 2);
            Check("V", SelectionSet.FromObjectIds(new[] { circle }), "0", 570000, 2);
            ed.Command("LANDCAD_REFRESHPOINTTABLE", SelectionSet.FromObjectIds(new[] { first }), "", selectedTable);
            using (var tx = db.TransactionManager.StartOpenCloseTransaction())
            {
                var changed = (Table)tx.GetObject(selectedTable, OpenMode.ForRead);
                var other = (Table)tx.GetObject(ranged, OpenMode.ForRead);
                Assert(changed.Cells[3, 7].TextString == "1" && other.Cells[3, 7].TextString == "2",
                    "Rebinding one table must update its count and leave the other table untouched.");
            }
            foreach (var mode in new[] { "D", "T", "V" })
            {
                var ids = mode == "D" ? leaders : new[] { mode == "T" ? range : circle };
                ed.Command("LANDCAD_REFRESHPOINTTABLE", mode, SelectionSet.FromObjectIds(ids), "", selectedTable);
                using (var tx = db.TransactionManager.StartOpenCloseTransaction())
                {
                    var table = (Table)tx.GetObject(selectedTable, OpenMode.ForRead);
                    var spec = Drawing.ReadItem(table, tx, Drawing.ReadSettings(db, tx));
                    Assert(spec.PointSchedule.Scope == mode && table.Cells[3, 7].TextString == "2",
                        "Refresh must accept the selected source mode " + mode + " and recount its plants.");
                }
            }
            using (var tx = db.TransactionManager.StartTransaction())
            {
                var settings = Drawing.ReadSettings(db, tx);
                var table = (Table)tx.GetObject(ranged, OpenMode.ForWrite);
                var item = Drawing.ReadItem(table, tx, settings);
                item.PointSchedule.Rows[0].Overrides = new[] { null, null, null, null, null, null, "手工备注" };
                Drawing.SaveItem(table, item, tx, settings);
                ((BlockReference)tx.GetObject(second, OpenMode.ForWrite)).Position = Pt(520000, 500000);
                tx.Commit();
            }
            ed.Command("LANDCAD_REFRESHPOINTTABLE", "", "");
            using (var tx = db.TransactionManager.StartOpenCloseTransaction())
            {
                var table = (Table)tx.GetObject(ranged, OpenMode.ForRead);
                Assert(table.Cells[3, 7].TextString == "1" && table.Cells[3, 9].TextString == "手工备注",
                    "Range refresh must recompute counts and retain individual cell edits.");
            }
            using (var tx = db.TransactionManager.StartTransaction())
            {
                var settings = Drawing.ReadSettings(db, tx);
                var table = (Table)tx.GetObject(ranged, OpenMode.ForWrite);
                var item = Drawing.ReadItem(table, tx, settings);
                var data = item.PointSchedule;
                data.Headers = new[] { "序号", "植物名称", "胸径", "高度", "冠幅", "数量", "单位", "备注" };
                data.VisibleColumns = new[] { true, true, false, true, true, true, true, true };
                data.TextColor = 0x30A260;
                data.TextHeight = 3.6;
                data.TitleHeight = 5.1;
                data.RowHeight = 12.7;
                data.Total = true;
                data.SyncPlantData = true;
                data.SortOrder = "高度";
                data.SortDescending = true;
                data.Rows[0].Overrides = new[] { "同步乔木", null, "720-780", null, "9", null, "=文字备注" };
                var manual = new PointScheduleRow { Values = new[] { "手工新增", "5-8", "150", "80", "1", "株", "用作报表验证" } };
                data.Rows.Insert(0, manual);
                data.Sort(settings.OrderedLegends());
                var skipped = new System.Collections.Generic.List<string>();
                Assert(data.Rows[1] == manual && Commands.SyncPointSchedulePlants(db, tx, settings, data, skipped) == 1 &&
                    skipped.Count == 0 && data.Rows[0].Overrides[PointScheduleRow.Quantity] == "9", "Sync must update edited fields and keep quantity local.");
                var legend = settings.Legends.Single(plant => plant.Code == "SCHEDULE-PROBE");
                var block = (BlockReference)tx.GetObject(second, OpenMode.ForRead);
                var metadata = Drawing.ReadItem(block, tx, settings);
                Assert(legend.Name == "同步乔木" && legend.Height == "720-780" && legend.Notes == "=文字备注" &&
                    metadata.Name == legend.Name && metadata.Specification.Contains("高720-780cm") &&
                    block.Position == Pt(520000, 500000), "Link must update matching catalog and even off-table block records without moving blocks.");
                Commands.WritePointSchedule(table, data, settings, db.Textstyle);
                Drawing.SaveItem(table, item, tx, settings);
                tx.Commit();
                PointScheduleExcel.Write(Path.Combine(Environment.CurrentDirectory, "point-schedule.xlsx"), data);
            }
            ed.Command("LANDCAD_REFRESHPOINTTABLE", "", "");
            using (var tx = db.TransactionManager.StartOpenCloseTransaction())
            {
                var table = (Table)tx.GetObject(ranged, OpenMode.ForRead);
                var data = Drawing.ReadItem(table, tx, Drawing.ReadSettings(db, tx)).PointSchedule;
                using (var color = table.Cells[3, 2].ContentColor)
                    Assert(table.Columns.Count == 9 && table.Cells[1, 2].TextString == "植物名称" &&
                        table.Cells[3, 2].TextString == "同步乔木" && table.Cells[4, 2].TextString == "手工新增" &&
                        table.Cells[5, 6].TextString == "10" && table.Cells[3, 2].Alignment == CellAlignment.MiddleCenter &&
                        color.Red == 0x30 && color.Green == 0xA2 && color.Blue == 0x60 &&
                        Math.Abs(table.Cells[3, 2].TextHeight.Value / data.WrittenScale - 3.6) < 1e-7 &&
                        Math.Abs(table.Cells[0, 0].TextHeight.Value / data.WrittenScale - 5.1) < 1e-7 &&
                        Math.Abs(table.Rows[3].Height / data.WrittenScale - 12.7) < 1e-7,
                        "Refresh must preserve configured column visibility, headers, ordering, heights and color.");
            }
        }

        private static void TestBlockBasePoint(Editor ed, Database db)
        {
            ObjectId definitionId, normal, rotated, nested, attribute, layer;
            var vertex = new Point3d(220, 160, 0);
            var other = new Point3d(620, 430, 0);
            var localBase = new Point3d(530, 290, 30);
            using (var tx = db.TransactionManager.StartTransaction())
            {
                var blocks = (BlockTable)tx.GetObject(db.BlockTableId, OpenMode.ForWrite);
                var definition = new BlockTableRecord { Name = "LANDCAD_BASE_TEST", Origin = new Point3d(100, 50, 0) };
                definitionId = blocks.Add(definition);
                tx.AddNewlyCreatedDBObject(definition, true);
                Drawing.Append(definition, tx, new Line(vertex, other), db.LayerZero);
                Drawing.Append(definition, tx, new AttributeDefinition(new Point3d(40, 20, 0), "Tag value", "TAG", "Tag", db.Textstyle)
                    { Height = 70 }, db.LayerZero);
                var model = Drawing.Model(db, tx);
                var first = new BlockReference(Pt(120000, 260000), definitionId);
                Drawing.AppendBlock(model, tx, first, db.LayerZero);
                normal = first.ObjectId;
                attribute = first.AttributeCollection.Cast<ObjectId>().Single();
                layer = Drawing.Layer(db, tx, "测试基点锁层", 0xFFFFFF);
                rotated = Drawing.Append(model, tx, new BlockReference(new Point3d(175000, 230000, 60), definitionId)
                    { Rotation = Math.PI / 3, ScaleFactors = new Scale3d(2, -3, 1.5) }, layer).ObjectId;
                var owner = new BlockTableRecord { Name = "LANDCAD_NESTED_BASE_TEST" };
                var ownerId = blocks.Add(owner);
                tx.AddNewlyCreatedDBObject(owner, true);
                nested = Drawing.Append(owner, tx, new BlockReference(Pt(325, -115), definitionId), db.LayerZero).ObjectId;
                Drawing.Append(model, tx, new BlockReference(Pt(132000, 261000), ownerId), db.LayerZero);
                tx.Commit();
            }

            var references = new[] { normal, rotated, nested };
            var positions = new Point3d[references.Length];
            var refPositions = new Point3d[references.Length];
            var matrices = new Matrix3d[references.Length];
            var extents = new Extents3d[references.Length];
            Point3d oldAttribute;
            using (var tx = db.TransactionManager.StartTransaction())
            {
                for (var i = 0; i < references.Length; i++)
                {
                    var block = (BlockReference)tx.GetObject(references[i], OpenMode.ForRead);
                    matrices[i] = block.BlockTransform;
                    positions[i] = localBase.TransformBy(block.BlockTransform);
                    refPositions[i] = block.Position;
                    extents[i] = block.GeometricExtents;
                }
                oldAttribute = ((AttributeReference)tx.GetObject(attribute, OpenMode.ForRead)).Position;
                ((LayerTableRecord)tx.GetObject(layer, OpenMode.ForWrite)).IsLocked = true;
                tx.Commit();
            }
            ed.Command("LANDCAD_BLOCKBASE", normal, positions[0]);
            using (var tx = db.TransactionManager.StartTransaction())
            {
                Assert(references.Select((id, i) => ((BlockReference)tx.GetObject(id, OpenMode.ForRead)).Position == refPositions[i]).All(match => match),
                    "A locked sibling must prevent all base-point changes.");
                ((LayerTableRecord)tx.GetObject(layer, OpenMode.ForWrite)).IsLocked = false;
                tx.Commit();
            }
            ed.Command("LANDCAD_BLOCKBASE", normal, positions[0]);
            using (var tx = db.TransactionManager.StartOpenCloseTransaction())
            {
                for (var i = 0; i < references.Length; i++)
                {
                    var block = (BlockReference)tx.GetObject(references[i], OpenMode.ForRead);
                    Assert(block.BlockTableRecord == definitionId && block.Position.DistanceTo(positions[i]) < 1e-7,
                        "Each copy's insertion point must move to the corresponding chosen definition point.");
                    Assert(vertex.TransformBy(block.BlockTransform).DistanceTo(vertex.TransformBy(matrices[i])) < 1e-7 &&
                        other.TransformBy(block.BlockTransform).DistanceTo(other.TransformBy(matrices[i])) < 1e-7 &&
                        block.GeometricExtents.MinPoint.DistanceTo(extents[i].MinPoint) < 1e-7 &&
                        block.GeometricExtents.MaxPoint.DistanceTo(extents[i].MaxPoint) < 1e-7,
                        "The world-space geometry of each instance must stay still.");
                }
                Assert(((AttributeReference)tx.GetObject(attribute, OpenMode.ForRead)).Position == oldAttribute,
                    "Attributes must keep their existing position.");
            }
            var saved = Path.Combine(Environment.CurrentDirectory, "landscape-new-base.dwg");
            db.SaveAs(saved, DwgVersion.Current);
            using (var reopened = new Database(false, true))
            {
                reopened.ReadDwgFile(saved, FileOpenMode.OpenForReadAndAllShare, false, null);
                reopened.CloseInput(true);
                using (var tx = reopened.TransactionManager.StartOpenCloseTransaction())
                {
                    var definition = (BlockTableRecord)tx.GetObject(reopened.GetObjectId(false, definitionId.Handle, 0), OpenMode.ForRead);
                    var copy = (BlockReference)tx.GetObject(reopened.GetObjectId(false, rotated.Handle, 0), OpenMode.ForRead);
                    Assert(definition.Origin.DistanceTo(localBase) < 1e-7 && copy.Position.DistanceTo(positions[1]) < 1e-7 &&
                        vertex.TransformBy(copy.BlockTransform).DistanceTo(vertex.TransformBy(matrices[1])) < 1e-7,
                        "The rebased insertion point and world geometry must persist on DWG reopen.");
                }
            }
        }

        private static void TestChainLabel(Editor ed, Database db)
        {
            var basePoints = new[] { Pt(270000,40000), Pt(274000,43000), Pt(278000,40500), Pt(274000,38000) };
            var centerOffset = new Vector3d(200, 300, 0);
            var centers = basePoints.Select(point => point + centerOffset).ToArray();
            var references = new ObjectId[centers.Length];
            var registeredCount = Count(db, Drawing.Point);
            using (var tx = db.TransactionManager.StartTransaction())
            {
                var settings = Drawing.ReadSettings(db, tx);
                var blocks = (BlockTable)tx.GetObject(db.BlockTableId, OpenMode.ForWrite);
                var definition = new BlockTableRecord { Name = "LANDCAD_COPIED_TREE_TEST" };
                var definitionId = blocks.Add(definition);
                tx.AddNewlyCreatedDBObject(definition, true);
                Drawing.Append(definition, tx, new Circle(Point3d.Origin + centerOffset, Vector3d.ZAxis, 500), db.LayerZero);
                var model = Drawing.Model(db, tx);
                for (var i = 0; i < references.Length; i++)
                    references[i] = Drawing.Append(model, tx, new BlockReference(basePoints[i], definitionId), db.LayerZero).ObjectId;
                var code = "P" + definition.Handle;
                settings.Legends.Insert(0, new PlantLegend { Definition = definition.Handle.ToString(), Name = "Alternate legend", Code = code + "-1" });
                settings.Legends.Add(new PlantLegend { Definition = definition.Handle.ToString(), Name = "Copied tree", Code = code });
                settings.ShowTreeLabelUnits = true;
                Drawing.SaveSettings(db, tx, settings);
                var different = (BlockReference)tx.GetObject(references[3], OpenMode.ForWrite);
                Drawing.SaveItem(different, new DrawingItem { Role = Drawing.Point, Code = "CHAIN_OTHER", Name = "Different tree" }, tx, settings);
                tx.Commit();
            }

            var prior = Items(db, Drawing.Label);
            ed.Command("LANDCAD_POINTLABEL", centers[1], Pt(280000,47000), "");
            var single = Items(db, Drawing.Label).Except(prior).Single();
            prior = Items(db, Drawing.Label);
            ed.Command("LANDCAD_CHAINLABEL", centers[1], centers[3], centers[0], centers[1], centers[2], "",
                Pt(282000,45100), Pt(288000,45100));
            var chain = Items(db, Drawing.Label).Except(prior).Single();
            ObjectId path;
            using (var tx = db.TransactionManager.StartTransaction())
            {
                var settings = Drawing.ReadSettings(db, tx);
                var plain = (MLeader)tx.GetObject(single, OpenMode.ForRead);
                var leader = (MLeader)tx.GetObject(chain, OpenMode.ForRead);
                var line = (Polyline)PolylineLabelLink.Partner(leader, tx);
                Assert(line != null && PolylineLabelLink.Partner(line, tx).ObjectId == chain, "Both endpoints of the erase link must be recorded.");
                Assert(Drawing.ReadItem(leader, tx, settings).Sources.SequenceEqual(new[] { 1, 0, 2 }.Select(i => references[i].Handle.ToString())),
                    "Group selection must retain order and skip different plants or duplicates.");
                Assert(plain.GetFirstVertex(0) == centers[1] && leader.GetFirstVertex(0) == centers[2],
                    "Both commands anchor to the crown center; the group uses the last accepted pick.");
                Assert(!line.Closed && Enumerable.Range(0, line.NumberOfVertices).Select(line.GetPoint3dAt)
                    .SequenceEqual(new[] { centers[1], centers[0], centers[2] }), "A native open PLine must join the picked centers in order.");
                Assert(line.ColorIndex == 7 && leader.LeaderLineColor.ColorIndex == 1, "Default linked lines are white and the leader remains red.");
                using (var text = plain.MText) Assert(text.Contents == "Copied tree 1 株", "Catalog plants are directly labelable.");
                using (var text = leader.MText) Assert(text.Contents == "Copied tree 3 株", "Text counts only the accepted plants.");
                path = line.ObjectId;
                ((BlockReference)tx.GetObject(references[2], OpenMode.ForWrite)).Position += new Vector3d(500,300,0);
                settings.Legends.Single(row => row.Name == "Copied tree").Name = "Renamed tree";
                settings.LabelPathColor = 4;
                Drawing.SaveSettings(db, tx, settings);
                tx.Commit();
            }
            ObjectId arcPath;
            ObjectId arc;
            {
                var last = centers[2] + new Vector3d(500,300,0);
                var chord = centers[1] - centers[0];
                var midpoint = centers[0] + chord * 0.5;
                var left = new Vector3d(-chord.Y, chord.X, 0) * 0.1;
                var elbow = Pt(282000, 45100);
                var osmode = Application.GetSystemVariable("OSMODE");
                var osmode3d = Application.GetSystemVariable("3DOSMODE");
                var snap = Application.GetSystemVariable("SNAPMODE");
                var freePrompts = 0;
                var regularPrompts = 0;
                var invalidSnapState = false;
                void OnPoint(object sender, PromptPointOptionsEventArgs args)
                {
                    var free = args.Options.Message.Contains("冠幅") || args.Options.Message.Contains("圆弧方向");
                    if (free) freePrompts++; else regularPrompts++;
                    var actual = Convert.ToInt32(Application.GetSystemVariable("OSMODE"));
                    var actual3d = Convert.ToInt32(Application.GetSystemVariable("3DOSMODE"));
                    var actualGrid = Convert.ToInt32(Application.GetSystemVariable("SNAPMODE"));
                    invalidSnapState |= free ? actual != 16385 || actual3d != 3 || actualGrid != 0
                        : actual != 1 || actual3d != 2 || actualGrid != 1;
                }
                try
                {
                    Application.SetSystemVariable("OSMODE", 1);
                    Application.SetSystemVariable("3DOSMODE", 2);
                    Application.SetSystemVariable("SNAPMODE", 1);
                    ed.PromptingForPoint += OnPoint;
                    prior = Items(db, Drawing.Label);
                    ed.Command("LANDCAD_POINTLABEL", centers[1], elbow, "");
                    Assert(Items(db, Drawing.Label).Except(prior).Count() == 1, "Ordinary labels must accept a free crown pick.");
                    prior = Items(db, Drawing.Label);
                    ed.Command("LANDCAD_ARCLABEL", centers[0], centers[3], centers[1], last, "", midpoint, midpoint + left, elbow, "");
                    arc = Items(db, Drawing.Label).Except(prior).Single();
                    prior = Items(db, Drawing.Label);
                    ed.Command("LANDCAD_ARCLABEL", centers[0], centers[1], "", midpoint - left, elbow, "");
                    var reverse = Items(db, Drawing.Label).Except(prior).Single();
                    using (var tx = db.TransactionManager.StartOpenCloseTransaction())
                    {
                        var settings = Drawing.ReadSettings(db, tx);
                        var leader = (MLeader)tx.GetObject(arc, OpenMode.ForRead);
                        var reverseLeader = (MLeader)tx.GetObject(reverse, OpenMode.ForRead);
                        var clockwise = (Polyline)PolylineLabelLink.Partner(leader, tx);
                        var counter = (Polyline)PolylineLabelLink.Partner(reverseLeader, tx);
                        Assert(!clockwise.Closed && clockwise.NumberOfVertices == 3 && clockwise.StartPoint == centers[0] &&
                            clockwise.GetPoint3dAt(1) == centers[1] && clockwise.EndPoint == last && leader.GetFirstVertex(0) == last,
                            "Bulged native polyline must follow the accepted centers and label the last one.");
                        Assert(clockwise.GetBulgeAt(0) < 0 && clockwise.GetBulgeAt(1) < 0 && counter.GetBulgeAt(0) > 0 &&
                            (clockwise.GetPointAtParameter(0.5) - midpoint).DotProduct(left) > 0 &&
                            (counter.GetPointAtParameter(0.5) - midpoint).DotProduct(left) < 0,
                            "Both picked sides must bulge toward the actual side, with true circular segments.");
                        Assert(Drawing.ReadItem(leader, tx, settings).ArcSide == 1 && Drawing.ReadItem(reverseLeader, tx, settings).ArcSide == -1,
                            "The chosen arc side must persist on the label.");
                        Assert(settings.LabelPathColor == 4 && clockwise.ColorIndex == 4 && counter.ColorIndex == 4,
                            "Both arc directions must use the current drawing's chosen path color.");
                        arcPath = clockwise.ObjectId;
                    }
                    Assert(freePrompts >= 8 && regularPrompts >= 4 && !invalidSnapState, "Only crown and arc-side prompts suppress CAD snaps.");
                }
                finally
                {
                    ed.PromptingForPoint -= OnPoint;
                    Application.SetSystemVariable("SNAPMODE", snap);
                    Application.SetSystemVariable("3DOSMODE", osmode3d);
                    Application.SetSystemVariable("OSMODE", osmode);
                }
            }
            ed.Command("LC_TEST_REFRESH");
            using (var tx = db.TransactionManager.StartOpenCloseTransaction())
            {
                var line = (Polyline)tx.GetObject(path, OpenMode.ForRead);
                var leader = (MLeader)tx.GetObject(chain, OpenMode.ForRead);
                using (var text = leader.MText) Assert(text.Contents == "Renamed tree 3 株", "Refresh must resolve the catalog again.");
                Assert(line.EndPoint == leader.GetFirstVertex(0) && line.EndPoint == centers[2] + new Vector3d(500,300,0),
                    "Refresh must update the path and anchor when a source moves.");
                var curved = (Polyline)tx.GetObject(arcPath, OpenMode.ForRead);
                Assert(curved.GetBulgeAt(0) < 0 && curved.GetBulgeAt(1) < 0 && curved.EndPoint == line.EndPoint,
                    "Refreshing labels must preserve the bulged curve and side.");
                Assert(line.ColorIndex == 7 && curved.ColorIndex == 4, "Refreshing labels preserves each existing path's color.");
                Assert(Count(db, Drawing.Point) == registeredCount + 1, "Using an existing block in a label must not alter its quantity registration.");
            }
            var saved = Path.Combine(Environment.CurrentDirectory, "landscape-smoke-chain.dwg");
            db.SaveAs(saved, DwgVersion.Current);
            using (var reopened = new Database(false, true))
            {
                reopened.ReadDwgFile(saved, FileOpenMode.OpenForReadAndAllShare, false, null);
                reopened.CloseInput(true);
                var savedLine = reopened.GetObjectId(false, path.Handle, 0);
                var savedLeader = reopened.GetObjectId(false, chain.Handle, 0);
                var savedArc = reopened.GetObjectId(false, arc.Handle, 0);
                var savedArcPath = reopened.GetObjectId(false, arcPath.Handle, 0);
                using (var tx = reopened.TransactionManager.StartTransaction())
                {
                    ((Polyline)tx.GetObject(savedLine, OpenMode.ForWrite)).Erase();
                    Assert(savedLeader.IsErased, "Erasing the PLine after DWG reopen must erase its label.");
                    var curve = (Polyline)tx.GetObject(savedArcPath, OpenMode.ForRead);
                    Assert(curve.GetBulgeAt(0) < 0 && curve.ColorIndex == 4 && Drawing.ReadSettings(reopened, tx).LabelPathColor == 4,
                        "The arc and path color setting must survive DWG save and reopen.");
                    ((MLeader)tx.GetObject(savedArc, OpenMode.ForWrite)).Erase();
                    Assert(savedArcPath.IsErased, "Erasing the arc label must erase the bulged PLine.");
                    tx.Commit();
                }
            }
            using (var tx = db.TransactionManager.StartTransaction())
                ((MLeader)tx.GetObject(chain, OpenMode.ForWrite)).Erase();
            Assert(!chain.IsErased && !path.IsErased, "Aborting a transaction must restore both objects.");
            ed.Command("_.ERASE", SelectionSet.FromObjectIds(new[] { chain }), "");
            Assert(chain.IsErased && path.IsErased && references.All(id => !id.IsErased),
                "Native ERASE on the label must remove its PLine and retain the source blocks.");
        }

        private static void TestPointLabel(Editor ed, Database db)
        {
            ObjectId tree;
            using (var tx = db.TransactionManager.StartTransaction())
            {
                var blocks = (BlockTable)tx.GetObject(db.BlockTableId, OpenMode.ForWrite);
                var definition = new BlockTableRecord { Name = "LANDCAD_OFFCENTER_TEST" };
                var definitionId = blocks.Add(definition);
                tx.AddNewlyCreatedDBObject(definition, true);
                Drawing.Append(definition, tx, new Circle(Pt(700, 350), Vector3d.ZAxis, 500), db.LayerZero);
                var block = Drawing.Append(Drawing.Model(db, tx), tx, new BlockReference(Pt(70500, 40000), definitionId), db.LayerZero);
                var settings = Drawing.ReadSettings(db, tx);
                Drawing.SaveItem(block, new DrawingItem { Role = Drawing.Point, Name = "Tree", Code = "OFFSET", Unit = "株" }, tx, settings);
                tree = block.ObjectId;
                tx.Commit();
            }
            var prior = Items(db, Drawing.Label);
            var center = Pt(71200, 40350);
            var crown = Pt(71230, 40380);
            var leftElbow = Pt(69200, 43000);
            var rightElbow = Pt(73200, 43000);
            var manualElbow = Pt(75000, 42000);
            var angle = Math.PI / 6;
            var axis = new Vector3d(Math.Cos(angle), Math.Sin(angle), 0);
            var rotatedEnd = manualElbow + axis * 8000;
            ed.Command("LANDCAD_POINTLABEL", crown, leftElbow, "");
            ed.Command("LANDCAD_POINTLABEL", crown, rightElbow, "");
            leftElbow = Pt(69200, center.Y);
            rightElbow = Pt(73200, center.Y);
            using (var view = ed.GetCurrentView())
            using (var twisted = ed.GetCurrentView())
            {
                twisted.ViewTwist = -angle;
                var ortho = Application.GetSystemVariable("ORTHOMODE");
                try
                {
                    ed.SetCurrentView(twisted);
                    Application.SetSystemVariable("ORTHOMODE", 1);
                    ed.Command("LANDCAD_POINTLABEL", crown, manualElbow,
                        rotatedEnd + axis.RotateBy(Math.PI / 2, Vector3d.ZAxis) * 4000);
                }
                finally
                {
                    Application.SetSystemVariable("ORTHOMODE", ortho);
                    ed.SetCurrentView(view);
                }
            }
            ed.Command("LC_TEST_REFRESH");
            ObjectId manual;
            ObjectId rightLabel;
            using (var tx = db.TransactionManager.StartOpenCloseTransaction())
            {
                var labels = Items(db, Drawing.Label).Except(prior)
                    .Select(id => (MLeader)tx.GetObject(id, OpenMode.ForRead)).ToArray();
                Assert(labels.Length == 3, "Each point-label command must create one native leader.");
                var left = labels.Single(l => l.GetVertex(0, 1).DistanceTo(leftElbow) < 1e-7);
                var right = labels.Single(l => l.GetVertex(0, 1).DistanceTo(rightElbow) < 1e-7);
                rightLabel = right.ObjectId;
                AssertAlignedLeader(left, center, leftElbow, -Vector3d.XAxis);
                AssertAlignedLeader(right, center, rightElbow, Vector3d.XAxis);
                var picked = labels.Single(l => l.GetVertex(0, 1).DistanceTo(manualElbow) < 1e-7);
                AssertAlignedLeader(picked, center, manualElbow, axis, rotatedEnd);
                manual = picked.ObjectId;
                var settings = Drawing.ReadSettings(db, tx);
                foreach (var label in labels)
                {
                    using (var content = label.MText)
                        Assert(content.Contents == "Tree 1", "Point-planted trees must hide units by default.");
                    var arrowName = ((BlockTableRecord)tx.GetObject(label.ArrowSymbolId, OpenMode.ForRead)).Name;
                    Assert(string.Equals(arrowName, "_DOT", StringComparison.OrdinalIgnoreCase),
                        "The native dot must be the default arrowhead. Actual " + arrowName);
                    Assert(Math.Abs(label.ArrowSize - label.TextHeight * 0.35) < 1e-7,
                        "The default circle marker must use half the previous diameter.");
                    Assert(Drawing.ReadItem(label, tx, settings).Sources.Single() == tree.Handle.ToString(),
                        "The label must bind the block that was picked.");
                }
            }
            Assert(SelectedLabelScale.Apply(db, new[] { manual, tree }, 350) == 1, "Only the selected leader should rescale.");
            using (var tx = db.TransactionManager.StartOpenCloseTransaction())
            {
                var leader = (MLeader)tx.GetObject(manual, OpenMode.ForRead);
                var other = (MLeader)tx.GetObject(rightLabel, OpenMode.ForRead);
                var settings = Drawing.ReadSettings(db, tx);
                using (var text = leader.MText)
                    Assert(Math.Abs(leader.TextHeight - settings.PaperTextHeight * 350) < 1e-7 &&
                        Math.Abs(text.TextHeight - leader.TextHeight) < 1e-7 &&
                        Math.Abs(leader.ArrowSize - leader.TextHeight * 0.35) < 1e-7 &&
                        Math.Abs(other.TextHeight - settings.ModelTextHeight) < 1e-7, "Selected text and dot scaling mismatch.");
                AssertAlignedLeader(leader, center, manualElbow, axis, rotatedEnd);
            }
            ed.Command("LC_TEST_LABELANGLE", manual, 90.0);
            var verticalEnd = manualElbow + Vector3d.YAxis * 8000;
            using (var tx = db.TransactionManager.StartTransaction())
            {
                var leader = (MLeader)tx.GetObject(manual, OpenMode.ForWrite);
                AssertAlignedLeader(leader, center, manualElbow, Vector3d.YAxis, verticalEnd);
                var grips = new Point3dCollection();
                leader.GetGripPoints(grips, new IntegerCollection(), new IntegerCollection());
                Assert(grips.Count == 3 && grips[2].DistanceTo(verticalEnd) < 1e-7, "The native grip dispatcher must expose the end.");
                leader.MoveGripPointsAt(new IntegerCollection(new[] { 2 }), new Vector3d(6000, 1300, 0));
                AssertAlignedLeader(leader, center, manualElbow, Vector3d.YAxis, verticalEnd + Vector3d.YAxis * 1300);
                var settings = Drawing.ReadSettings(db, tx);
                settings.ShowTreeLabelUnits = true;
                settings.ShowGroundCoverLabelUnits = false;
                Drawing.SaveSettings(db, tx, settings);
                tx.Commit();
            }
            var propertyAngle = 50.0 * Math.PI / 180;
            var propertyAxis = Vector3d.XAxis.RotateBy(propertyAngle, Vector3d.ZAxis);
            using (var tx = db.TransactionManager.StartTransaction())
            {
                var leader = (MLeader)tx.GetObject(manual, OpenMode.ForWrite);
                using (var text = leader.MText)
                {
                    text.Rotation = propertyAngle;
                    leader.MText = text;
                }
                tx.Commit();
            }
            using (var tx = db.TransactionManager.StartOpenCloseTransaction())
            {
                var leader = (MLeader)tx.GetObject(manual, OpenMode.ForRead);
                AssertAlignedLeader(leader, center, manualElbow, propertyAxis, manualElbow + propertyAxis * 9300);
            }
            ed.Command("LC_TEST_REFRESH");
            using (var tx = db.TransactionManager.StartOpenCloseTransaction())
            {
                var leader = (MLeader)tx.GetObject(manual, OpenMode.ForRead);
                AssertAlignedLeader(leader, center, manualElbow, propertyAxis, manualElbow + propertyAxis * 9300);
                using (var text = leader.MText) Assert(text.Contents == "Tree 1 株", "The tree unit switch must work independently.");
                var ground = Items(db, Drawing.Label).Select(id => (MLeader)tx.GetObject(id, OpenMode.ForRead)).Any(label =>
                {
                    using (var text = label.MText)
                        return text.Contents == "Ground cover " + 11.0.ToString("F" + UserPreferences.Read().Precision);
                });
                Assert(ground, "The ground cover unit switch must hide its area unit independently.");
            }
            var currentArrow = Application.GetSystemVariable("DIMLDRBLK");
            foreach (var pair in new[] { (LabelArrow.Arrow, (string)null), (LabelArrow.Cross, "-0LS_标注_十字"),
                (LabelArrow.Tick, "_OBLIQUE"), (LabelArrow.None, "_NONE"), (LabelArrow.Dot, "_DOT") })
            {
                using (var tx = db.TransactionManager.StartTransaction())
                {
                    var settings = Drawing.ReadSettings(db, tx);
                    settings.ArrowStyle = pair.Item1;
                    Drawing.SaveSettings(db, tx, settings);
                    tx.Commit();
                }
                ed.Command("LC_TEST_REFRESH");
                using (var tx = db.TransactionManager.StartOpenCloseTransaction())
                {
                    var leader = (MLeader)tx.GetObject(manual, OpenMode.ForRead);
                    var symbol = leader.ArrowSymbolId;
                    var name = symbol.IsNull ? null : ((BlockTableRecord)tx.GetObject(symbol, OpenMode.ForRead)).Name;
                    Assert(string.Equals(name, pair.Item2, StringComparison.OrdinalIgnoreCase),
                        "Arrow setting " + pair.Item1 + " expected " + pair.Item2 + ". Actual " + name);
                    var size = leader.TextHeight * (pair.Item1 == LabelArrow.Dot ? 0.35 : 0.7);
                    Assert(Math.Abs(leader.ArrowSize - size) < 1e-7, "Only the configured dot should be reduced in size.");
                }
            }
            Assert(Equals(currentArrow, Application.GetSystemVariable("DIMLDRBLK")), "The drawing's dimension arrow setting must stay intact.");
            TestLabelGrips(db, rightLabel, manual, center, manualElbow, propertyAxis);
        }

        private static void TestLabelGrips(Database db, ObjectId labelId, ObjectId neighborId, Point3d anchor,
            Point3d neighborBend, Vector3d neighborAxis)
        {
            Point3d bend, expected;
            using (var tx = db.TransactionManager.StartTransaction())
            {
                var leader = (MLeader)tx.GetObject(labelId, OpenMode.ForWrite);
                var neighbor = (MLeader)tx.GetObject(neighborId, OpenMode.ForWrite);
                var otherBend = leader.GetVertex(0, 1);
                var otherEnd = ViewLabelGeometry.End(leader, 0);

                Point3dCollection Snaps(ObjectSnapModes mode, Point3d pick)
                {
                    var points = new Point3dCollection();
                    leader.GetObjectSnapPoints(mode, 0, pick, Point3d.Origin, Matrix3d.Identity, points, new IntegerCollection());
                    return points;
                }
                Assert(Snaps(ObjectSnapModes.ModeIns, leader.TextLocation).Count == 0, "Text insertion point must not snap.");
                var snaps = Snaps(ObjectSnapModes.ModeEnd, otherEnd);
                Assert(snaps.Count == 3 && snaps.Cast<Point3d>().Any(point => point.DistanceTo(otherEnd) < 1e-7),
                    "Another label must expose the real third point.");

                Point3dCollection Grips(MLeader target)
                {
                    var all = new Point3dCollection();
                    target.GetGripPoints(all, new IntegerCollection(), new IntegerCollection());
                    Assert(all.Count == 3, "AutoCAD must expose the three grip positions.");
                    return all;
                }
                var originalEnd = ViewLabelGeometry.End(neighbor, 0);
                var terminalGrip = new IntegerCollection(new[] { 2 });
                var snapPoint = snaps.Cast<Point3d>().Single(point => point.DistanceTo(otherEnd) < 1e-7);
                Assert(Grips(neighbor)[2].DistanceTo(originalEnd) < 1e-7, "A long leader grip should be at the real end.");
                neighbor.MoveGripPointsAt(terminalGrip, snapPoint - originalEnd);
                var projected = neighborBend + neighborAxis * (snapPoint - neighborBend).DotProduct(neighborAxis);
                Assert(ViewLabelGeometry.End(neighbor, 0).DistanceTo(projected) < 1e-7,
                    "Stretching to another label must use the actual snapped target along the current axis.");

                foreach (var distance in new[] { 5.0, 0.0, -7.0, 650.0, 0.0, -1200.0 })
                {
                    var terminal = neighborBend + neighborAxis * distance;
                    var current = ViewLabelGeometry.End(neighbor, 0);
                    var grips = Grips(neighbor);
                    Assert(grips[2].DistanceTo(grips[1]) > 1e-7 && grips[2].DistanceTo(grips[0]) > 1e-7 &&
                        Math.Abs((grips[2] - current).DotProduct(neighborAxis)) < 1e-7,
                        "The displayed endpoint must remain separately pickable even after collapsing the segment.");
                    neighbor.MoveGripPointsAt(terminalGrip, terminal - grips[2] + Vector3d.ZAxis.CrossProduct(neighborAxis) * 600);
                    Assert(ViewLabelGeometry.End(neighbor, 0).DistanceTo(terminal) < 1e-7,
                        "Short, zero, and crossed leader lengths must follow the terminal grip.");
                    AssertLabelGap(neighbor);
                }

                bend = Pt(anchor.X - 1300, otherBend.Y + 300);
                expected = bend - Vector3d.XAxis * otherBend.DistanceTo(otherEnd);
                Assert(Grips(leader)[1].DistanceTo(otherBend) < 1e-7, "The elbow grip must keep its position.");
                leader.MoveGripPointsAt(new IntegerCollection(new[] { 1 }), bend - otherBend);
                AssertAlignedLeader(leader, anchor, bend, -Vector3d.XAxis, expected);
                AssertLabelGap(leader);
                tx.Commit();
            }
            var saved = Path.Combine(Environment.CurrentDirectory, "landscape-smoke-label-grips.dwg");
            db.SaveAs(saved, DwgVersion.Current);
            using (var opened = new Database(false, true))
            {
                opened.ReadDwgFile(saved, FileOpenMode.OpenForReadAndAllShare, false, null);
                opened.CloseInput(true);
                using (var tx = opened.TransactionManager.StartOpenCloseTransaction())
                {
                    var leader = (MLeader)tx.GetObject(opened.GetObjectId(false, labelId.Handle, 0), OpenMode.ForRead);
                    AssertAlignedLeader(leader, anchor, bend, -Vector3d.XAxis, expected);
                    AssertLabelGap(leader);
                }
            }
        }

        private static void AssertLabelGap(MLeader leader)
        {
            var axis = ViewLabelGeometry.Axis(leader);
            var direction = ViewLabelGeometry.TextSide(leader, 0);
            var up = Vector3d.ZAxis.CrossProduct(axis);
            var end = ViewLabelGeometry.End(leader, 0);
            var edge = leader.ConnectionPoint(direction);
            Assert(Math.Abs((edge - end).DotProduct(axis)) < 1e-7, "The outer edge of the text must align with the third point.");
            using (var reference = (MLeader)leader.Clone())
            {
                var position = reference.TextLocation;
                reference.SetTextAttachmentType(TextAttachmentType.AttachmentBottomLine, LeaderDirectionType.LeftLeader);
                reference.SetTextAttachmentType(TextAttachmentType.AttachmentBottomLine, LeaderDirectionType.RightLeader);
                reference.TextLocation = position;
                var oldGap = (edge - reference.ConnectionPoint(direction)).DotProduct(up);
                var gap = (edge - end).DotProduct(up);
                Assert(oldGap > 0 && Math.Abs(gap - 1.5 * oldGap) < 1e-7, "Expected 150% of the native underline clearance.");
            }
        }

        private static void AssertAlignedLeader(MLeader leader, Point3d anchor, Point3d elbow, Vector3d direction,
            Point3d? expectedEnd = null)
        {
            var end = ViewLabelGeometry.End(leader, 0);
            Assert(leader.VerticesCount(0) == 3 && leader.GetFirstVertex(0).DistanceTo(anchor) < 1e-7 &&
                leader.GetVertex(0, 1).DistanceTo(elbow) < 1e-7, "The arrow and bend must be preserved.");
            Assert((end - elbow).GetNormal().DotProduct(direction) > 0.99999999 &&
                (!expectedEnd.HasValue || end.DistanceTo(expectedEnd.Value) < 1e-7),
                "Expected the projected underline terminal. Actual " + end + ", expected " + expectedEnd);
            using (var text = leader.MText)
                Assert(leader.LeaderLineColor.ColorIndex == 1 && text.ColorIndex == 7 &&
                    Math.Abs(text.Direction.DotProduct(direction)) > 0.99999999, "Red line and white parallel text required.");
            var exploded = new DBObjectCollection();
            try
            {
                leader.Explode(exploded);
                Assert(exploded.OfType<Polyline>().Any(line => line.ColorIndex == 1 && line.NumberOfVertices == 3 &&
                    line.GetPoint3dAt(1).DistanceTo(elbow) < 1e-7 && line.EndPoint.DistanceTo(end) < 1e-7),
                    "AutoCAD must draw the actual three-point line to the terminal edge of the text.");
            }
            finally { foreach (DBObject piece in exploded) piece.Dispose(); }
        }

        private static ObjectId borderTestId;
        private static Point3d borderPick;
        [CommandMethod("LC_TEST_BORDER_EDIT")]
        public void BorderEditProbe()
        {
            var doc=Application.DocumentManager.MdiActiveDocument;
            using(var tx=doc.Database.TransactionManager.StartTransaction())
            {
                var b=(BlockReference)tx.GetObject(borderTestId,OpenMode.ForRead);
                Commands.EditBorder(doc.Database,tx,doc.Editor,b,Drawing.PavingRecord(b,tx),borderPick,2);
                tx.Commit();
            }
        }

        private static void TestBorder(Database db,Editor ed)
        {
            ObjectId straight=ObjectId.Null;
            using(var tx=db.TransactionManager.StartTransaction())
            {
                var settings=Drawing.ReadSettings(db,tx);
                var model=Drawing.Model(db,tx);
                for(int i=0;i<6;i++)
                using(var p=new Polyline())
                {
                    ed.WriteMessage("\nBorder case "+i);
                    double x=860000+i*20000;
                    p.AddVertexAt(0,new Point2d(x,0),0,0,0);
                    p.AddVertexAt(1,new Point2d(x+4000,0),i==1 ? Math.Tan(Math.PI/8) : 0,0,0);
                    if(i!=0 && i!=5) p.AddVertexAt(2,new Point2d(x+(i==1?8000:4000),4000),0,0,0);
                    if(i==5){p.SetBulgeAt(0,1);p.SetBulgeAt(1,1);p.Closed=true;}
                    if(i==4){ p.AddVertexAt(3,new Point2d(x,4000),0,0,0); p.Closed=true; }
                    var d=BorderDesign.Default(1);
                    d.Closed=p.Closed; d.Position=i%3; d.Edges=i==2;
                    if(i==3){d.Rows[0].Corner="压边";d.Rows[2].Corner="转角";d.EndCuts=false;}
                    var item=new DrawingItem{Role=Drawing.PavingArea,Code="BD"+i,Name="波打线",Border=d};
                    var block=PavingModule.Create(db,tx,model,settings,item,new System.Collections.Generic.List<Polyline>{p},db.LayerZero);
                    var stored=Drawing.PavingRecord(block,tx);
                    var grips=PavingGrips.Positions(block,stored);
                    Assert(grips.Length==p.NumberOfVertices*2-(p.Closed?0:1) && grips[0]==p.StartPoint,"Baseline grips");
                    var def=(BlockTableRecord)tx.GetObject(block.BlockTableRecord,OpenMode.ForRead);
                    var all=def.Cast<ObjectId>().Select(id=>(Entity)tx.GetObject(id,OpenMode.ForRead)).ToArray();
                    Assert(all.OfType<Hatch>().Count()==3 && all.OfType<Line>().Count()>12 &&
                        all.OfType<Polyline>().Count()==(d.Edges?5:1),"Border composition");
                    if(i==2)
                    {
                        var diagonal=all.OfType<Line>().Count(l=>Math.Abs(l.Delta.X)>1e-5 && Math.Abs(l.Delta.Y)>1e-5);
                        Assert(diagonal==1,"Only the center miter may be diagonal on a square turn.");
                    }
                    if(i==0)
                    {
                        straight=block.ObjectId;
                        int Part(int x1,int y1) => Commands.BorderPart(tx,block,d,Pt(x+x1,y1).TransformBy(block.BlockTransform.Inverse()),2);
                        Assert(Part(125,0)==-2 && Part(400,150)==-1 && Part(125,150)==0 &&
                            Part(125,-25)==1 && Part(125,-150)==2,"Baseline, joint and fill hit testing");
                        var sample=new BorderCourse();
                        Commands.ReadBorderHatch(tx,all.OfType<Hatch>().ElementAt(1),sample);
                        Assert(sample.Pattern=="AR-SAND" && sample.Color==8 && sample.Scale==1,"Hatch sample");

                        using(var region=PavingModule.WorldRegion(block,stored)) Assert(Math.Abs(region.Area-2000000)<.1,"Border area");
                        PavingGrips.Commit(block,tx,settings,stored,new[]{2},new Vector3d(100,0,0));
                        Assert(PavingGrips.Positions(block,Drawing.PavingRecord(block,tx))[2].X==x+4100,"Border grip rebuild");
                    }
                }
                tx.Commit();
            }
            using(var tx=db.TransactionManager.StartOpenCloseTransaction())
            {
                var block=(BlockReference)tx.GetObject(straight,OpenMode.ForRead);
                var def=(BlockTableRecord)tx.GetObject(block.BlockTableRecord,OpenMode.ForRead);
                var fills=def.Cast<ObjectId>().Select(id=>tx.GetObject(id,OpenMode.ForRead)).OfType<Hatch>();
                Assert(Math.Abs(fills.Sum(h=>h.Area)-2050000)<.1,"Rebuilt border hatch areas");
            }
            borderTestId=straight;
            borderPick=Pt(860125,150);
            ed.Command("LC_TEST_BORDER_EDIT",7.5);
            borderPick=Pt(862050,0);
            ed.Command("LC_TEST_BORDER_EDIT","W",600.0);
            ed.Command("LC_TEST_BORDER_EDIT","S","_non",Pt(862050,500));
            BorderDesign State()
            {
                using(var tx=db.TransactionManager.StartOpenCloseTransaction())
                    return Drawing.PavingRecord((BlockReference)tx.GetObject(straight,OpenMode.ForRead),tx).Border;
            }
            var next=State();
            Assert(next.Rows[0].Scale==7.5 && next.Rows[2].Scale==5 && next.Total==600 && next.Path[2]<0,"Hatch scale, width and arc");
            borderPick=Pt(862050,500);
            ed.Command("LC_TEST_BORDER_EDIT","S");
            borderPick=Pt(862050,0);
            ed.Command("LC_TEST_BORDER_EDIT","A","_non",Pt(862050,300));
            Assert(State().Path.Length==9,"Add vertex");
            borderPick=Pt(862050,300);
            ed.Command("LC_TEST_BORDER_EDIT","D");
            Assert(State().Path.Length==6,"Delete vertex");
            ed.Command("_.ZOOM","_W",Pt(859000,-1200),Pt(865000,1200));
            ed.Command("_.STRETCH","_C",Pt(864800,700),Pt(863800,-700),"","_non",Pt(864100,0),"_non",Pt(864500,0));
            Assert(Math.Abs(State().Path[3]-4500)<1e-6,"STRETCH the end of an open baseline.");
            string file=Path.Combine(Environment.CurrentDirectory,"border.dwg");
            db.SaveAs(file,DwgVersion.Current);
            using(var reloaded=new Database(false,true))
            {
                reloaded.ReadDwgFile(file,FileOpenMode.OpenForReadAndAllShare,false,null);
                using(var tx=reloaded.TransactionManager.StartOpenCloseTransaction())
                {
                    var id=reloaded.GetObjectId(false,straight.Handle,0);
                    var b=(BlockReference)tx.GetObject(id,OpenMode.ForRead);
                    var design=Drawing.PavingRecord(b,tx).Border;
                    Assert(design.Total==600 && design.Rows[0].Scale==7.5 && design.Path.Length==6,"Border DWG roundtrip");
                }
            }
            borderTestId=ObjectId.Null;
        }

        private static void TestLoftSample(Database db,Editor ed)
        {
            using(var tx=db.TransactionManager.StartTransaction())
            using(var path=new Polyline())
            {
                var model=Drawing.Model(db,tx);
                var settings=Drawing.ReadSettings(db,tx);
                var boundary=Drawing.Append(model,tx,Rect(254321,12345,600,600),db.LayerZero);
                var hatch=(Hatch)Drawing.Append(model,tx,new Hatch(),db.LayerZero);
                hatch.SetHatchPattern(HatchPatternType.PreDefined,"SOLID");
                hatch.AppendLoop(HatchLoopTypes.External|HatchLoopTypes.Outermost,new ObjectIdCollection(new[]{boundary.ObjectId}));
                hatch.EvaluateHatch(true);
                Assert(LoftTile.Capture(hatch,tx).Solid,"Native solid recognized.");
                var rows=Enumerable.Range(0,300).Select(i=>new[]{0d,0,2*i+1,0,600,140,-60}).ToArray();
                rows[0]=new[]{90d,521,45,0,600,50,-50};
                PavingPattern.Apply(hatch,new DrawingItem{PavingLines=rows,PatternScale=1});
                Assert(hatch.NumberOfPatternDefinitions==300,"Complex PAT fixture");
                var sample=LoftTile.Capture(hatch,tx);
                Assert(sample.Segments.Count>=900 && Math.Abs(sample.Width-600)<1e-6 &&
                    sample.Segments.SelectMany(s=>s).All(v=>v>=-1e-6 && v<=1.000001),"Capture clipped complex hatch "+sample.Segments.Count);
                DrawingItem item;
                using(var form=new PavingForm(GroundPatterns.Read(db),new[]{"0"},new System.Collections.Generic.List<DrawingItem>(),1,true))
                {
                    form.SetSample(sample);
                    form.PrepareLoft();
                    item=form.Result;
                    Assert(item.LoftTile!=null && item.PavingLines==null && form.DefaultWidth==600,"Picked tile default width.");
                }
                item.Code="Sample31";
                path.AddVertexAt(0,new Point2d(950100,5000),0,0,0);
                path.AddVertexAt(1,new Point2d(951000,5000),Math.Tan(Math.PI/8),0,0);
                path.AddVertexAt(2,new Point2d(952200,6200),0,0,0);
                Commands.WriteLoft(db,tx,model,settings,item,path,450,1,db.LayerZero);
                var reference=(BlockReference)Drawing.Find(db,tx,item.Owner,model.ObjectId);
                var recovered=Drawing.PavingRecord(reference,tx);
                Assert(recovered.LoftTile.Strokes==item.LoftTile.Strokes,"Stored standard segment.");
                Assert(!hatch.IsErased && hatch.NumberOfPatternDefinitions==300,"Original hatch untouched.");
                hatch.Erase();
                PavingModule.Rebuild(reference,tx,settings,recovered);
                var def=(BlockTableRecord)tx.GetObject(reference.BlockTableRecord,OpenMode.ForRead);
                var all=def.Cast<ObjectId>().Select(id=>(Entity)tx.GetObject(id,OpenMode.ForRead)).ToArray();
                var joints=all.OfType<Line>().Where(l=>l.StartPoint.X<899 && Math.Abs(l.StartPoint.X-l.EndPoint.X)<1e-6).ToArray();
                Assert(joints.Length==6 && joints.All(l=>Math.Abs(l.StartPoint.X-450)<1e-6),"One dashed joint between samples.");
                Assert(all.OfType<Line>().Count()>1700 && all.OfType<Arc>().Count()>1000,
                    "Repeated straight and curved strokes "+all.OfType<Line>().Count()+"/"+all.OfType<Arc>().Count());
                Assert(all.OfType<Arc>().All(a=>a.Radius>=749.999 && a.Radius<=1200.001),"Arc strokes inside band");
                foreach(var l in recovered.LoftTile.Repeat(813,450,51,27,.85,.6))
                using(l)
                {
                    var line=(Line)l;
                    Assert(new[]{line.StartPoint,line.EndPoint}.All(p=>p.X>=-1e-7 && p.X<=813.000001 && p.Y>=-1e-7 && p.Y<=450.000001),
                        "Rotated standard segment ends trimmed to strip.");
                }
                ed.WriteMessage("\nPASS loft tile: 300 PAT rows, "+sample.Segments.Count+" captured segments, "+all.Length+" entities.");
            }
        }

        internal static void TestLoft(Database db,Editor ed)
        {
            TestLoftSample(db,ed);
            const string pat="*花岗岩,铺装图案";
            foreach(var enc in new[]{System.Text.Encoding.UTF8,System.Text.Encoding.GetEncoding(936)})
                Assert(GroundPatterns.Decode(enc.GetBytes(pat))==pat,"PAT name decoding.");
            var defs=GroundPatterns.Read(db);
            Assert(!defs.Keys.Any(k=>defs.Caption(k).Contains("�")),"Corrupted PAT caption.");
            ObjectId stretchBand=ObjectId.Null;
            for(int i=0;i<6;i++)
            using(var tx=db.TransactionManager.StartTransaction())
            using(var path=new Polyline())
            {
                double x=650000+i*30000;
                double bulge=Math.Tan(Math.PI/8);
                if(i==0 || i==1)
                {
                    path.AddVertexAt(0,new Point2d(x,0),i==0?0:bulge,0,0);
                    path.AddVertexAt(1,new Point2d(x+4000,i==0?0:4000),0,0,0);
                }
                else if (i==2 || i==3)
                {
                    path.AddVertexAt(0,new Point2d(x,0),0,0,0);
                    path.AddVertexAt(1,new Point2d(x+4000,0),i==2?bulge:0,0,0);
                    path.AddVertexAt(2,new Point2d(x+(i==2?8000:4000),4000),0,0,0);
                    if(i==3){path.AddVertexAt(3,new Point2d(x,4000),0,0,0);path.Closed=true;}
                }
                else
                {
                    path.AddVertexAt(0,new Point2d(x-4000,0),1,0,0);
                    path.AddVertexAt(1,new Point2d(x+4000,0),1,0,0);
                    path.Closed=true;
                }
                var settings=Drawing.ReadSettings(db,tx);
                settings.MillimetersPerUnit=1;
                var model=Drawing.Model(db,tx);
                var item=new DrawingItem{Role=Drawing.PavingArea,Code="Loft"+i,Name="Test loft",Pattern="对缝",
                    PatternScale=1,LoftLength=400,LoftMaxArc=i!=5,PavingLines=PavingPattern.Preset(0,400,200).ToArray()};
                int side=i==0?1:i==1?-1:0;
                if(path.Closed)
                {
                    Assert(PavingLoft.CounterClockwise(path),"Counterclockwise outer side.");
                    path.ReverseCurve();
                    Assert(!PavingLoft.CounterClockwise(path),"Clockwise outer side.");
                    path.ReverseCurve();
                }
                ed.WriteMessage("\nLoft case "+i);
                var area=Commands.WriteLoft(db,tx,model,settings,item,path,600,side,db.LayerZero);
                var reference=(BlockReference)Drawing.Find(db,tx,item.Owner,model.ObjectId);
                var def=(BlockTableRecord)tx.GetObject(reference.BlockTableRecord,OpenMode.ForRead);
                var all=def.Cast<ObjectId>().Select(id=>(Entity)tx.GetObject(id,OpenMode.ForRead)).ToArray();
                Assert(!all.OfType<Hatch>().Any() && all.OfType<Line>().Count()>3,"Loft pattern "+i);
                if(i==0) Assert(Math.Abs(area-2.4)<1e-8 && reference.Position.Y==0,"Left hand width.");
                if(i==1) Assert(Math.Abs(area-Math.PI*.25*(4.6*4.6-16))<1e-6,"Arc offset area.");
                if(i>=4) Assert(Math.Abs(area-4.8*Math.PI)<1e-6,"Ring area.");
                if(i==1 || i==2 || i>=4) Assert(all.OfType<Arc>().Count()>=2,"Curved seams "+i);
                if(i==2) stretchBand=reference.ObjectId;
                if(i==2) Assert(PavingGrips.Positions(reference,item).Length==12,"Arc/line band vertices and midpoint grips.");
                if(i==5)
                {
                    Assert(settings.PavingEdgeScale==1,"Default paving edge scale");
                    settings.PavingEdgeColor=3;settings.PavingEdgeStyle=3;settings.PavingEdgeScale=2.5;
                    PavingModule.SyncEdgeStyle(db,tx,settings);
                    Drawing.SaveSettings(db,tx,settings);
                    var edge=all.OfType<Polyline>().First();
                    var edgeType=(LinetypeTableRecord)tx.GetObject(edge.LinetypeId,OpenMode.ForRead);
                    Assert(Math.Abs(edgeType.PatternLength-3.75)<1e-7 && Math.Abs(edgeType.DashLengthAt(0)-2)<1e-7,
                        "Scale the shared line type for existing paving and loft modules.");
                    var layer=(LayerTableRecord)tx.GetObject(edge.LayerId,OpenMode.ForRead);
                    Assert(!layer.IsPlottable && layer.Color.ColorIndex==3 && ((LinetypeTableRecord)tx.GetObject(edge.LinetypeId,OpenMode.ForRead)).NumDashes==4,"Shared edge style");
                }
                tx.Commit();
            }
            ed.Command("_.ZOOM","_W",Pt(709000,-1500),Pt(720000,6000));
            ed.Command("_.STRETCH","_C",Pt(719000,4500),Pt(717000,3500),"","_non",Pt(718000,4000),"_non",Pt(718000,4600));
            using(var tx=db.TransactionManager.StartOpenCloseTransaction())
            {
                Assert(Drawing.ReadSettings(db,tx).PavingEdgeScale==2.5,"Paving edge scale persistence.");
                var block=(BlockReference)tx.GetObject(stretchBand,OpenMode.ForRead);
                var points=PavingGrips.Positions(block,Drawing.PavingRecord(block,tx));
                Assert(points.Length==12 && Math.Abs(points[4].Y-4600)<1e-6 && Math.Abs(points[6].Y-4600)<1e-6 &&
                    Math.Abs(points[0].Y+300)<1e-6,"Stretch both arc ends: "+string.Join(" ",points));
                var def=(BlockTableRecord)tx.GetObject(block.BlockTableRecord,OpenMode.ForRead);
                Assert(def.Cast<ObjectId>().Select(id=>tx.GetObject(id,OpenMode.ForRead)).OfType<Arc>()
                    .Any(arc=>Math.Max(arc.StartPoint.Y,arc.EndPoint.Y)>4700),"Rebuild longitudinal seams after STRETCH.");
            }
        }

        private static void TestPaving(Database db, Editor ed)
        {
            var handles = new System.Collections.Generic.List<string>();
            using (var source = Rect(0, 0, 400, 200))
            using (var diagonal = new Line(Pt(0,0),Pt(400,200)))
            {
                var sample = PavingSample.Read(new Entity[] { source, diagonal });
                var repeat = sample.Build(400, 200, 600, 300);
                Assert(repeat.Count == 5 && repeat[0][4] == 300 && Math.Abs(repeat[1][4] - 600)<1e-7, "Paving repeat spacing.");
                // Each placement is an independent CAD command, including cancelled placements.
                for (int i = -1; i <= 12; i++)
                using (var tx = db.TransactionManager.StartTransaction())
                {
                    var settings = Drawing.ReadSettings(db,tx);
                    settings.MillimetersPerUnit = 1;
                    var model = Drawing.Model(db,tx);
                    double x = 300000 + i * 10000;
                    var lines = i == 10 ? repeat : PavingPattern.Preset(Math.Max(0,i), 400, 400.0 / Math.Max(2,PavingPattern.Ratio(i)));
                    var item = new DrawingItem { Role=Drawing.PavingArea, Name="test", Code="test"+i, Pattern="test",
                        PavingLines=lines.ToArray(), PatternScale=1.5, PatternAngle=Math.PI/6, OriginX=x, OriginY=0 };
                    if (i>=11) { item.PavingLines=null; item.Pattern=i==11?"SOLID":"ANSI31"; item.PatternScale=75; }
                    using (var outer=Rect(x,0,4000,3000))
                    using (var hole=new Circle(Pt(x+2000,1500),Vector3d.ZAxis,500))
                    {
                        double area=Commands.WritePaving(db,tx,model,settings,item,outer,new Curve[] { hole },db.LayerZero);
                        var module=(BlockReference)Drawing.Find(db,tx,item.Owner,model.ObjectId);
                        Assert(Math.Abs(area-12+Math.PI/4)<1e-6 && item.Hatch==null && PavingModule.Tagged(module),"Module "+i);
                        CheckModule(module,tx);
                        if(i==0)
                        {
                            var sample2=PavingSample.FromModule(module,item);
                            var extracted=sample2.Build(sample2.Length,sample2.Width,sample2.Length,sample2.Width);
                            Assert(Math.Abs(extracted[0][0]-30)<1e-6 && Math.Abs(extracted[0][4]-300)<1e-6 &&
                                Math.Abs(extracted[1][4]-600)<1e-6,"Extract module angle and scaled pitch.");
                        }
                    }
                    if (i < 0) continue;
                    handles.Add(item.Owner);
                    tx.Commit();
                }
            }
            ObjectId original,duplicate;
            using (var tx=db.TransactionManager.StartTransaction())
            {
                var model=Drawing.Model(db,tx);
                var block=(BlockReference)Drawing.Find(db,tx,handles[0],model.ObjectId);
                original=block.ObjectId;
                var grips=new Point3dCollection();
                block.GetGripPoints(grips,new IntegerCollection(),new IntegerCollection());
                Assert(grips.Count==12 && grips[0]==Pt(300000,0) && grips[1]==Pt(302000,0) &&
                    grips[2]==Pt(304000,0),"Start, middle, end grips and two arc grips per edge: "+grips.Count);
                foreach(var state in new[]{GripData.DrawType.WarmGrip,GripData.DrawType.HoverGrip,GripData.DrawType.HotGrip})
                    for(int j=1;j<grips.Count;j+=2)
                        Assert(PavingGrips.MidpointCenter(grips[j],state,Point3d.Origin)==grips[j],
                            "CAD's idle image point must not move a midpoint to the drawing origin.");
                Assert(PavingGrips.MidpointCenter(grips[1],GripData.DrawType.DragImageGrip,Pt(302000,100))==Pt(302000,100)
                    && PavingGrips.MidpointCenter(grips[1],GripData.DrawType.DragImageGrip,null)==grips[1],
                    "Drag image position and fallback");
                Assert(PointScheduleDoubleClick.HitPaving(block,tx,Pt(301000,1000),1) &&
                    !PointScheduleDoubleClick.HitPaving(block,tx,Pt(302000,1500),1),"Double-click module vs island.");
                var copy=(BlockReference)block.Clone();
                copy.Position=Pt(500000,0);
                duplicate=Drawing.Append(model,tx,copy,db.LayerZero).ObjectId;
                tx.Commit();
            }
            ed.Command("LANDCAD_PAVEBASE",duplicate,Pt(500310,210));
            using (var tx=db.TransactionManager.StartTransaction())
            {
                var block=(BlockReference)tx.GetObject(duplicate,OpenMode.ForWrite);
                var data=Drawing.PavingRecord(block,tx);
                var source=(BlockReference)tx.GetObject(original,OpenMode.ForRead);
                Assert(data.OriginX==310 && data.OriginY==210 && Drawing.PavingRecord(source,tx).OriginX==0 &&
                    block.BlockTableRecord!=source.BlockTableRecord,"Independent module base after copy.");
                var pick=new IntegerCollection(); pick.Add(1);
                block.MoveGripPointsAt(pick,new Vector3d(0,-500,0));
                var positions=PavingGrips.Positions(block,Drawing.PavingRecord(block,tx));
                Assert(positions[0]==Pt(500000,-500) && positions[2]==Pt(504000,-500) && positions[4]==Pt(504000,3000),"Side grip stretch.");
                tx.Commit();
            }
            using(var tx=db.TransactionManager.StartTransaction())
            using(var survey=Survey.Read(db,tx,Drawing.Model(db,tx),Drawing.ReadSettings(db,tx)))
            {
                Assert(Math.Abs(survey.Items[duplicate.Handle.ToString()].Area-14+Math.PI/4)<1e-6,"Module area after stretch.");
            }
            var labels=Items(db,Drawing.Label);
            ed.Command("LANDCAD_LABEL",SelectionSet.FromObjectIds(new[]{duplicate}),"");
            Assert(!Items(db,Drawing.Label).Except(labels).Any(),"Legacy paving labels disabled.");
            var tables=Items(db,Drawing.Table);
            ed.Command("LANDCAD_TABLE","Paving","Selection",SelectionSet.FromObjectIds(new[]{duplicate}),"",Pt(510000,0));
            var tableId=Items(db,Drawing.Table).Except(tables).Single();
            using (var tx=db.TransactionManager.StartOpenCloseTransaction())
            {
                var table=(Table)tx.GetObject(tableId,OpenMode.ForRead);
                Assert(table.Cells[2,5].TextString==(14-Math.PI/4).ToString("F"+UserPreferences.Read().Precision),
                    "Paving schedule must use the edited boundary minus the island.");
            }
            using (var tx=db.TransactionManager.StartTransaction())
            {
                var block=(BlockReference)tx.GetObject(duplicate,OpenMode.ForWrite);
                var data=Drawing.PavingRecord(block,tx);
                Assert(data.OriginX==310 && data.OriginY==210,"Stretch must preserve module origin.");
                var pick=new IntegerCollection(); pick.Add(0);
                block.MoveGripPointsAt(pick,new Vector3d(-100,200,0));
                var points=PavingGrips.Positions(block,Drawing.PavingRecord(block,tx));
                Assert(points[0]==Pt(499900,-300) && points[2]==Pt(504000,-500) &&
                    points[6]==Pt(500000,3000),"Corner grip must move a single vertex.");
                CheckModule(block,tx);
                tx.Commit();
            }
            ed.Command("_.ZOOM","_W",Pt(498000,-1500),Pt(506000,4000));
            ed.Command("_.STRETCH","_C",Pt(505000,3500),Pt(503700,-900),"","_non",Pt(504000,0),"_non",Pt(504600,0));
            using (var tx=db.TransactionManager.StartOpenCloseTransaction())
            {
                var block=(BlockReference)tx.GetObject(duplicate,OpenMode.ForRead);
                var points=PavingGrips.Positions(block,Drawing.PavingRecord(block,tx));
                Assert(points[0]==Pt(499900,-300) && points[2]==Pt(504600,-500) && points[4]==Pt(504600,3000),
                    "CAD STRETCH must only move the crossing side: "+string.Join(" ",points));
            }
            var saved = Path.Combine(Environment.CurrentDirectory,"paving.dwg");
            db.SaveAs(saved,DwgVersion.Current);
            using(var reopened = new Database(false,true))
            {
                reopened.ReadDwgFile(saved, FileOpenMode.OpenForReadAndAllShare, false, null);
                reopened.CloseInput(true);
                using(var tx=reopened.TransactionManager.StartOpenCloseTransaction())
                {
                    var model=Drawing.Model(reopened,tx);
                    foreach(var handle in handles)
                    {
                        var block=Drawing.Find(reopened,tx,handle,model.ObjectId) as BlockReference;
                        Assert(block!=null && Drawing.PavingRecord(block,tx).PavingLoops.Length==2,"Reopened paving module");
                        CheckModule(block,tx);
                    }
                }
            }
        }

        private static void CheckModule(BlockReference block,Transaction tx)
        {
            var def=(BlockTableRecord)tx.GetObject(block.BlockTableRecord,OpenMode.ForRead);
            var pieces=def.Cast<ObjectId>().Select(id=>(Entity)tx.GetObject(id,OpenMode.ForRead)).ToArray();
            Assert(def.IsAnonymous && !pieces.OfType<Hatch>().Any() && pieces.Any(p=>p is Line || p is Solid),"Pattern must be block geometry.");
            Assert(pieces.OfType<Polyline>().Count()==2 && pieces.OfType<Polyline>().All(p=>p.Closed &&
                !((LayerTableRecord)tx.GetObject(p.LayerId,OpenMode.ForRead)).IsPlottable &&
                ((LinetypeTableRecord)tx.GetObject(p.LinetypeId,OpenMode.ForRead)).NumDashes==2),"Nonplot dashed borders.");
        }

        private static void TestPlantLabel(Editor ed, Database db)
        {
            var prior = Items(db, Drawing.Label);
            ObjectId bedId;
            ObjectId styleId;
            using (var tx = db.TransactionManager.StartTransaction())
            {
                var settings = Drawing.ReadSettings(db, tx);
                bedId = Items(db, Drawing.PlantArea).First(id =>
                    Drawing.ReadItem((Entity)tx.GetObject(id, OpenMode.ForRead), tx, settings)?.Code == "M01");
                var table = (TextStyleTable)tx.GetObject(db.TextStyleTableId, OpenMode.ForWrite);
                var style = new TextStyleTableRecord { Name = "LANDCAD_LabelTest", FileName = "txt.shx" };
                styleId = table.Add(style);
                tx.AddNewlyCreatedDBObject(style, true);
                settings.TextStyleName = style.Name;
                settings.TextMask = true;
                settings.LockLabelAngle = true;
                settings.PaperTableHeight = 3.5;
                Drawing.SaveSettings(db, tx, settings);
                tx.Commit();
            }
            ed.Command("LANDCAD_LABEL", SelectionSet.FromObjectIds(new[] { bedId }), "", Pt(3000,1000), Pt(6000,2000));
            var created = Items(db, Drawing.Label).Except(prior).Single();
            ed.Command("LC_TEST_REFRESH");
            using (var tx = db.TransactionManager.StartOpenCloseTransaction())
            {
                var label = (MLeader)tx.GetObject(created, OpenMode.ForRead);
                using (var text = label.MText)
                    Assert(text.Contents == "Ground cover " + 11.0.ToString("F" + UserPreferences.Read().Precision) + " m²" &&
                            text.TextStyleId == styleId && text.BackgroundFill && label.LeaderLineColor.ColorIndex == 1 &&
                            label.TextAngleType == TextAngleType.HorizontalAngle, "Plant label text and settings must survive refresh.");
                var table = (Table)tx.GetObject(Items(db, Drawing.Table).First(), OpenMode.ForRead);
                Assert(Math.Abs(table.Cells[1,0].TextHeight.GetValueOrDefault() - 700.0) < 1e-7 &&
                    table.Cells[1,0].TextStyleId == styleId, "Separate table height and style must be applied.");
            }
            using (var tx = db.TransactionManager.StartTransaction())
            {
                var settings = Drawing.ReadSettings(db, tx);
                settings.TableTextStyleName = ((TextStyleTableRecord)tx.GetObject(db.Textstyle, OpenMode.ForRead)).Name;
                Drawing.SaveSettings(db, tx, settings);
                tx.Commit();
            }
            ed.Command("LC_TEST_REFRESH");
            using (var tx = db.TransactionManager.StartOpenCloseTransaction())
            {
                var label = (MLeader)tx.GetObject(created, OpenMode.ForRead);
                using (var text = label.MText)
                    Assert(text.TextStyleId == styleId && label.TextStyleId == styleId,
                        "A separate table style must not override the leader.");
                foreach (var id in Items(db, Drawing.Table))
                {
                    var table = (Table)tx.GetObject(id, OpenMode.ForRead);
                    Assert(db.Textstyle != styleId && table.Cells[1,0].TextStyleId == db.Textstyle,
                        "Existing schedules must refresh from the separate table style.");
                }
            }
            using (var tx = db.TransactionManager.StartTransaction())
            {
                var settings = Drawing.ReadSettings(db, tx);
                settings.TableTextStyleName = null;
                Drawing.SaveSettings(db, tx, settings);
                tx.Commit();
            }
        }

        private static void TestAlongOptions(Editor ed, Database db)
        {
            ObjectId sample;
            ObjectId definition;
            const double sampleAngle = 0.25;
            using (var tx = db.TransactionManager.StartTransaction())
            {
                var blocks = (BlockTable)tx.GetObject(db.BlockTableId, OpenMode.ForWrite);
                var shape = new BlockTableRecord { Name = "LANDCAD_ALONG_TEST" };
                definition = blocks.Add(shape);
                tx.AddNewlyCreatedDBObject(shape, true);
                Drawing.Append(shape, tx, new Line(Pt(0,0), Pt(500,0)), db.LayerZero);
                sample = Drawing.Append(Drawing.Model(db,tx), tx,
                    new BlockReference(Pt(130000,50000), definition) { Rotation = sampleAngle, ScaleFactors = new Scale3d(2) }, db.LayerZero).ObjectId;
                tx.Commit();
            }
            var vertical = Append(db, new Line(Pt(130000, 0), Pt(130000, 6000)));
            ed.Command("LANDCAD_ALONG", sample, "", "T", "W", vertical, "", Pt(128000,3000));
            ed.Command("LANDCAD_ALONG", sample, 3000.0, "W", vertical, Pt(0,0), Pt(1000,0), Pt(132000,3000));
            var circle = Append(db, new Circle(Pt(145000,0), Vector3d.ZAxis, 3000.0));
            ed.Command("LANDCAD_ALONG", sample, 1000.0 * Math.PI, "W", circle, "", Pt(145000,0));
            var bend = new Polyline();
            foreach (var corner in new[] { new Point2d(150000,0), new Point2d(154000,0), new Point2d(154000,4000) })
                bend.AddVertexAt(bend.NumberOfVertices, corner, 0, 0, 0);
            var bendId = Append(db, bend);
            ed.Command("LANDCAD_ALONG", sample, 3000.0, "W", bendId, 1000.0, Pt(151000,25));
            var joined = new Polyline { Closed = true };
            foreach (var corner in new[] {
                new Point2d(170000,0), new Point2d(174000,0), new Point2d(174000,1900), new Point2d(178000,1900),
                new Point2d(178000,0), new Point2d(182000,0), new Point2d(182000,4000), new Point2d(178000,4000),
                new Point2d(178000,2100), new Point2d(174000,2100), new Point2d(174000,4000), new Point2d(170000,4000) })
                joined.AddVertexAt(joined.NumberOfVertices, corner, 0, 0, 0);
            var joinedId = Append(db, joined);
            ed.Command("LANDCAD_ALONG", sample, 100000.0, "W", joinedId, 400.0, Pt(181000,2000));
            using (var tx = db.TransactionManager.StartOpenCloseTransaction())
            {
                var copies = Drawing.Model(db,tx).Cast<ObjectId>().Where(id => !id.IsErased && id != sample)
                    .Select(id => tx.GetObject(id,OpenMode.ForRead)).OfType<BlockReference>()
                    .Where(block => block.BlockTableRecord == definition).ToArray();
                bool Has(Point3d point, double angle) =>
                    copies.Any(b => b.Position.DistanceTo(point) < 1e-6 && Math.Abs(b.Rotation - angle) < 1e-7);
                Assert(copies.Length == 14 && copies.All(b => Math.Abs(b.ScaleFactors.X - 2) < 1e-7),
                    "Offset lines, circle and polylines must create 14 scaled copies.");
                Assert(Enumerable.Range(0,3).All(i => Has(Pt(128000,i*3000), sampleAngle + Math.PI/2)), "Left selection must use the default offset and remembered array spacing.");
                Assert(Enumerable.Range(0,3).All(i => Has(Pt(131000,i*3000), sampleAngle)), "Right selection and measured distance must offset without changing the angle.");
                Assert(new[] { Pt(147000,0), Pt(145000,2000), Pt(143000,0), Pt(145000,-2000) }.All(p => Has(p,sampleAngle)),
                    "Spacing must follow the length of the offset circle with no duplicate endpoint.");
                Assert(new[] { Pt(150000,1000), Pt(153000,1000), Pt(153000,4000) }.All(p => Has(p,sampleAngle)),
                    "Near-path side point must select and lay out the offset polyline.");
                var onFragment = copies.Single(b => b.Position.X > 170000).Position;
                Assert(onFragment.X >= 178000 && onFragment.X <= 181601 && onFragment.Y >= 399 && onFragment.Y <= 3601,
                    "An inward offset split must lay out the fragment near the side pick.");
                var settings = Drawing.ReadSettings(db, tx);
                Assert(settings.AlongSpacing == 100000 && settings.AlongOffset == 400, "Both distances must be written to the DWG settings.");
            }
        }

        private static void TestReplace(Editor ed, Database db)
        {
            var target = ObjectId.Null;
            var rangeBlock = ObjectId.Null;
            var plants = new ObjectId[9];
            var targets = new[] { Pt(210000,30000), Pt(211000,30000), Pt(212000,30000),
                Pt(212350,30350), Pt(213000,30000), Pt(214000,30000), Pt(215000,30000), Pt(216000,30000), Pt(217000,30000) };
            var codes = new[] { "R-OLD", "R-OLD", "R-OLD", "R-OLD", "R-SECOND", "R-VARIANT", "R-OLD", "R-OLD", "R-SECOND" };
            var handles = new Handle[plants.Length];
            ObjectId targetDefinition;
            ObjectId existingLayer;
            using (var tx = db.TransactionManager.StartTransaction())
            {
                var model = Drawing.Model(db, tx);
                var blocks = (BlockTable)tx.GetObject(db.BlockTableId, OpenMode.ForWrite);
                var settings = Drawing.ReadSettings(db, tx);
                ObjectId Definition(string name, double radius, bool attribute = false)
                {
                    var definition = new BlockTableRecord { Name = name };
                    var id = blocks.Add(definition);
                    tx.AddNewlyCreatedDBObject(definition, true);
                    Drawing.Append(definition, tx, new Circle(Point3d.Origin, Vector3d.ZAxis, radius), db.LayerZero);
                    if (attribute)
                        Drawing.Append(definition, tx, new AttributeDefinition { TextString = "Default", Tag = "SPEC",
                            Position = Pt(1,2), Height = 5 }, db.LayerZero);
                    return id;
                }
                var oldDefinition = Definition("REPLACE_OLD", 30);
                var secondDefinition = Definition("REPLACE_SECOND", 30);
                targetDefinition = Definition("REPLACE_TARGET", 200, true);
                existingLayer = Drawing.Layer(db, tx, "替换测试", 0xFFFFFF);
                var lockLayer = Drawing.Layer(db, tx, "替换锁层测试", 0xFFFFFF);
                var marker = new BlockReference(Pt(211000,30000), Definition("REPLACE_RANGE", 100));
                Drawing.AppendBlock(model, tx, marker, db.LayerZero);
                rangeBlock = marker.ObjectId;
                var sample = new BlockReference(Pt(210000,35000), targetDefinition)
                    { Rotation = 0.2, ScaleFactors = new Scale3d(2) };
                Drawing.AppendBlock(model, tx, sample, db.LayerZero);
                var value = (AttributeReference)tx.GetObject(sample.AttributeCollection.Cast<ObjectId>().Single(), OpenMode.ForWrite);
                value.TextString = "TARGET";
                target = sample.ObjectId;
                Drawing.SaveItem(sample, new DrawingItem { Role = Drawing.Point, Code = "R-TARGET", Name = "New",
                    Unit = "株", Category = "ET" }, tx, settings);
                for (var i = 0; i < plants.Length; i++)
                {
                    var plant = new BlockReference(targets[i], codes[i] == "R-SECOND" ? secondDefinition : oldDefinition) { Rotation = 0.7 };
                    Drawing.AppendBlock(model, tx, plant, i == 6 ? lockLayer : existingLayer);
                    Drawing.SaveItem(plant, new DrawingItem { Role = Drawing.Point, Code = codes[i], Name = "Old",
                        Unit = "株", Category = "ET" }, tx, settings);
                    plants[i] = plant.ObjectId;
                    handles[i] = plant.Handle;
                }
                ((LayerTableRecord)tx.GetObject(lockLayer, OpenMode.ForWrite)).IsLocked = true;
                tx.Commit();
            }
            void Check(params int[] replaced)
            {
                using (var tx = db.TransactionManager.StartOpenCloseTransaction())
                {
                    var project = Drawing.ReadSettings(db, tx);
                    Assert(Drawing.ReadItem((Entity)tx.GetObject(target, OpenMode.ForRead), tx, project)?.Code == "R-TARGET" &&
                        !rangeBlock.IsErased, "The target plant and the scope block must survive.");
                    for (var i = 0; i < plants.Length; i++)
                    {
                        var plant = (BlockReference)tx.GetObject(plants[i], OpenMode.ForRead);
                        var item = Drawing.ReadItem(plant, tx, project);
                        if (!replaced.Contains(i))
                        {
                            Assert(item?.Code == codes[i], "Unmatched occurrence must stay unchanged: " + i);
                            continue;
                        }
                        var attribute = (AttributeReference)tx.GetObject(plant.AttributeCollection.Cast<ObjectId>().Single(), OpenMode.ForRead);
                        Assert(plant.Handle == handles[i] && plant.Position.DistanceTo(targets[i]) < 1e-8 &&
                            Math.Abs(plant.Rotation - 0.7) < 1e-8 && plant.LayerId == existingLayer &&
                            plant.BlockTableRecord == targetDefinition && Math.Abs(plant.ScaleFactors.X - 2) < 1e-8 &&
                            item?.Code == "R-TARGET" && attribute.TextString == "TARGET" && attribute.OwnerId == plants[i],
                            "Replacement must preserve identity and transfer target definition, scale, attributes and planting data.");
                    }
                }
            }

            SelectionSet Set(params ObjectId[] ids) => SelectionSet.FromObjectIds(ids);
            var previousLabels = Items(db, Drawing.Label);
            ed.Command("LANDCAD_LABEL", Set(plants[0]), "", Pt(210000,32000));
            var labelId = Items(db, Drawing.Label).Except(previousLabels).Single();
            ed.Command("LANDCAD_REPLACE", target, Set(plants[0]), "", "S");
            Check(0);
            ed.Command("LC_TEST_REFRESH");
            using (var tx = db.TransactionManager.StartOpenCloseTransaction())
            using (var text = ((MLeader)tx.GetObject(labelId, OpenMode.ForRead)).MText)
                Assert(text.Contents == "New 1", "A leader must still refresh against the replaced handle.");
            ed.Command("LANDCAD_REPLACE", target, Set(plants[2]), "", "E", Set(rangeBlock), "");
            Check(0,1);
            var circle = Append(db, new Circle(targets[2], Vector3d.ZAxis, 400));
            ed.Command("LANDCAD_REPLACE", target, Set(plants[3]), "", "D", Set(circle), "");
            Check(0,1,2);
            var outline = Append(db, Rect(212250,30250,200,200));
            ed.Command("LANDCAD_REPLACE", target, Set(plants[3]), "", "D", Set(outline), "");
            Check(0,1,2,3);
            ed.Command("LANDCAD_REPLACE", target, Set(plants[4], plants[7]), "", "");
            Check(0,1,2,3,4,7,8);
            ed.Command("LANDCAD_REPLACE", rangeBlock, Set(plants[5]), "", "S");
            using (var tx = db.TransactionManager.StartOpenCloseTransaction())
            {
                var settings = Drawing.ReadSettings(db, tx);
                var block = (BlockReference)tx.GetObject(plants[5], OpenMode.ForRead);
                var item = Drawing.ReadItem(block, tx, settings);
                Assert(item?.Role == Drawing.Point && item.Name == "REPLACE_RANGE" && block.Handle == handles[5],
                    "An unregistered target must still preserve measurement for a replaced registered plant.");
            }
        }

        private static void TestRebind(Editor ed, Database db, ObjectId labelId, ObjectId oldTree, ObjectId replacement,
            ObjectId unregisteredOutline, ObjectId paving)
        {
            var bend = Pt(24000, 3700);
            Point3d textLocation;
            using (var tx = db.TransactionManager.StartTransaction())
            {
                tx.GetObject(oldTree, OpenMode.ForWrite).Erase();
                var leader = (MLeader)tx.GetObject(labelId, OpenMode.ForWrite);
                var tail = leader.GetLastVertex(0);
                leader.RemoveLastVertex(0);
                leader.AddLastVertex(0, bend);
                leader.AddLastVertex(0, tail);
                using (var mtext = leader.MText) textLocation = mtext.Location;
                tx.Commit();
            }

            var onePlant = SelectionSet.FromObjectIds(new[] { replacement });
            ed.Command("LC_TEST_REBIND", labelId, SelectionSet.FromObjectIds(new[] { unregisteredOutline }), "");
            ed.Command("LC_TEST_REBIND", labelId, onePlant, "", "No");
            AssertBinding(db, labelId, Pt(20000, 200), oldTree.Handle.ToString(), "Tree 1", textLocation, bend);
            ed.Command("LC_TEST_REBIND", labelId, onePlant, "", "Yes");
            AssertBinding(db, labelId, Pt(27000, 0), replacement.Handle.ToString(), "Tree 1", textLocation, bend);

            var other = Items(db, Drawing.Point).First(id => id != replacement);
            var group = SelectionSet.FromObjectIds(new[] { other, replacement });
            var crown = Pt(27000, 500);
            ed.Command("LC_TEST_REBIND", labelId, group, "", replacement, crown, "Yes");
            var groupHandles = new[] { replacement, other }.Select(id => id.Handle.ToString()).ToArray();
            AssertBinding(db, labelId, crown, string.Join(",", groupHandles), "Tree 2", textLocation, bend);
            using (var tx = db.TransactionManager.StartTransaction())
            {
                var block = (BlockReference)tx.GetObject(replacement, OpenMode.ForWrite);
                block.Position = Pt(27100, 0);
                tx.Commit();
            }
            ed.Command("LC_TEST_REFRESH");
            AssertBinding(db, labelId, Pt(27100, 500), string.Join(",", groupHandles), "Tree 2", textLocation, bend);

            ed.Command("LC_TEST_REBIND", labelId, SelectionSet.FromObjectIds(new[] { paving }), "", Pt(10100, 0), "Yes");
            AssertBinding(db, labelId, Pt(10100, 0), paving.Handle.ToString(), 8.0.ToString("F2") + " m²", textLocation, bend);
            var saved = Path.Combine(Environment.CurrentDirectory, "landscape-smoke-rebind.dwg");
            db.SaveAs(saved, DwgVersion.Current);
            using (var reopened = new Database(false, true))
            {
                reopened.ReadDwgFile(saved, FileOpenMode.OpenForReadAndAllShare, false, null);
                reopened.CloseInput(true);
                var sameLabel = Items(reopened, Drawing.Label).Single();
                Assert(sameLabel.Handle == labelId.Handle, "Rebind must preserve the original entity handle.");
                AssertBinding(reopened, sameLabel, Pt(10100, 0), paving.Handle.ToString(), "P01", textLocation, bend);
            }
        }

        private static void AssertBinding(Database db, ObjectId id, Point3d anchor, string handles, string content,
            Point3d textLocation, Point3d bend)
        {
            using (var tx = db.TransactionManager.StartTransaction())
            {
                var leader = (MLeader)tx.GetObject(id, OpenMode.ForRead);
                var data = Drawing.ReadItem(leader, tx, Drawing.ReadSettings(db, tx));
                Assert(string.Join(",", data.Sources) == handles, "Rebind must persist the requested sources in anchor-first order.");
                Assert(leader.GetFirstVertex(0).DistanceTo(anchor) < 1e-7, "Rebind must move the leader head to the new anchor.");
                Assert(leader.GetVertex(0, 1).DistanceTo(bend) < 1e-7, "Rebind must preserve the existing intermediate bend.");
                using (var mtext = leader.MText)
                {
                    Assert(mtext.Location.DistanceTo(textLocation) < 1e-7,
                        $"Rebind must preserve text location {textLocation}. Actual: {mtext.Location}.");
                    Assert(mtext.Contents.Contains(content), "Rebind must show the newly bound source's text and quantity.");
                }
            }
        }

        private static void TestLibrary(Editor ed, Database db)
        {
            var path = Path.Combine(Environment.CurrentDirectory, "landscape-smoke-library.dwg");
            const string name = "LANDSCAPECAD_PLANT_CIRCLE_V1";
            using (var source = new Database(true, true))
            {
                source.Insunits = UnitsValue.Meters;
                using (var tx = source.TransactionManager.StartTransaction())
                {
                    var blocks = (BlockTable)tx.GetObject(source.BlockTableId, OpenMode.ForWrite);
                    var block = new BlockTableRecord { Name = name };
                    blocks.Add(block);
                    tx.AddNewlyCreatedDBObject(block, true);
                    Drawing.Append(block, tx, new Line(Pt(0, 0), Pt(1, 0)), source.LayerZero);
                    tx.Commit();
                }
                source.SaveAs(path, DwgVersion.Current);
            }
            var position = Pt(61000, 0);
            ed.Command("LANDCAD_LIBRARY", path, name, position, 0.0, "");
            using (var tx = db.TransactionManager.StartTransaction())
            {
                var model = Drawing.Model(db, tx);
                var imported = model.Cast<ObjectId>().Where(id => !id.IsErased)
                    .Select(id => tx.GetObject(id, OpenMode.ForRead, false) as BlockReference)
                    .SingleOrDefault(block => block != null && block.Position.DistanceTo(position) < 1e-7);
                Assert(imported != null && Math.Abs(imported.ScaleFactors.X - 1000) < 1e-7,
                    "The imported metre block must be placed at 1000 drawing units per metre.");
                var definition = (BlockTableRecord)tx.GetObject(imported.BlockTableRecord, OpenMode.ForRead);
                Assert(definition.Name != name, "A same-name imported block must not use the existing definition.");
                var blocks = (BlockTable)tx.GetObject(db.BlockTableId, OpenMode.ForRead);
                var original = (BlockTableRecord)tx.GetObject(blocks[name], OpenMode.ForRead);
                Assert(original.Cast<ObjectId>().Any(id => tx.GetObject(id, OpenMode.ForRead) is Circle),
                    "The original same-name block must retain its circle geometry.");
            }
        }

        private static void AddArea(Editor ed, string command, ObjectId outer, ObjectId inner,
            string code, string name, params object[] remaining)
        {
            var args = new object[] { command, outer, "Yes", SelectionSet.FromObjectIds(new[] { inner }), "", code, name, "" };
            ed.Command(args.Concat(remaining).ToArray());
        }

        private static ObjectId[] Items(Database db, string role)
        {
            using (var tx = db.TransactionManager.StartOpenCloseTransaction())
            {
                var model = Drawing.Model(db, tx);
                var settings = Drawing.ReadSettings(db, tx);
                return model.Cast<ObjectId>().Where(id => !id.IsErased).Where(id =>
                    Drawing.ReadItem(tx.GetObject(id, OpenMode.ForRead, false) as Entity, tx, settings)?.Role == role).ToArray();
            }
        }

        private static int Count(Database db, string role) => Items(db, role).Length;

        private static string[] ReadCells(Table table) => Enumerable.Range(2, table.Rows.Count - 2)
            .Select(i => table.Cells[i, 5].TextString).ToArray();

        private static ObjectId Append(Database db, Entity entity)
        {
            using (var tx = db.TransactionManager.StartTransaction())
            {
                var result = Drawing.Append(Drawing.Model(db, tx), tx, entity, db.LayerZero).ObjectId;
                tx.Commit();
                return result;
            }
        }

        private static Point3d Pt(double x, double y) => new Point3d(x, y, 0);

        private static Polyline Rect(double x, double y, double w, double h)
        {
            var result = new Polyline(4) { Closed = true };
            var corners = new[] { new Point2d(x, y), new Point2d(x + w, y), new Point2d(x + w, y + h), new Point2d(x, y + h) };
            for (var i = 0; i < corners.Length; i++) result.AddVertexAt(i, corners[i], 0, 0, 0);
            return result;
        }

        private static void Assert(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }
}
