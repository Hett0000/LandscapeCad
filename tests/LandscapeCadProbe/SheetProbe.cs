using System;
using System.IO;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using CadPlugins.LandscapeCad;
using Autodesk.AutoCAD.Runtime;
using Application=Autodesk.AutoCAD.ApplicationServices.Core.Application;
using Forms=System.Windows.Forms;
namespace CadPlugins.LandscapeCadProbe
{
    public class SheetProbe
    {
        static void Log(string s)=>File.AppendAllText("report.txt",s+Environment.NewLine);
        static void Check(bool b,string s){if(!b)throw new InvalidOperationException(s);Log("PASS "+s);}
        [CommandMethod("LS_TANGENT_PLOT_TEST",CommandFlags.Session)]
        public void TangentPlotTest()
        {
            var dir=Path.GetDirectoryName(typeof(SheetProbe).Assembly.Location);
            var file=Path.Combine(dir,"ld.dwg");
            var report=Path.Combine(dir,"tangent.txt");
            void Note(string text)=>File.AppendAllText(report,text+Environment.NewLine);
            try{
                var dm=Application.DocumentManager;var before=dm.MdiActiveDocument;
                Note(typeof(SheetPrinter).Assembly.Location);
                var pages=SheetLibrary.Scan(file);
                foreach(var p in pages)Note(p.Space+" "+p.Label+" "+p.Paper+" TCH="+p.HasTangent+" proxy="+p.UnresolvedTangent);
                var target=pages.First(p=>p.Number=="LD-2.4");
                var plan=new PrintPlan{Device=LandscapePlotter.Device,Quality=PlotQuality.Medium,Folder=dir,Styles=false};
                var style=Path.Combine(dir,"test-style.txt");
                if(File.Exists(style)){plan.Styles=true;plan.Style=File.ReadAllText(style).Trim();Note(plan.Style);}
                var media=SheetPrinter.Media(plan.Device,true);
                var jobs=Enumerable.Range(1,4).Select(i=>pages.Single(p=>p.Number=="LD-2."+i))
                    .Select(p=>new PrintPage{Page=p,Name=p.Number}).ToList();
                if(string.Equals(before.Name,file,StringComparison.OrdinalIgnoreCase)&&CadHost.Console){
                    // Control sample for the original bare-console path, on the test copy only.
                    using(before.LockDocument()){
                        var control=SheetLibrary.Json.Deserialize<SheetPage>(SheetLibrary.Json.Serialize(target));
                        control.HasTangent=control.UnresolvedTangent=false;
                        var row=new PrintPage{Page=control};
                        SheetPrinter.Plot(before,row,plan,SheetPrinter.Match(row,media),Path.Combine(dir,"control.pdf"));
                    }
                }
                Note("Start");
                SheetPrinter.Run(jobs,plan,media,i=>true,(i,s)=>Note(i+" "+s));
                foreach(var job in jobs)Note(job.State);
                if(!target.HasTangent)throw new InvalidOperationException("Tangent drawing missed");
                if(dm.MdiActiveDocument!=before)throw new InvalidOperationException("Active drawing changed");
                if(CadHost.Console){
                    if(jobs.Any(j=>j.Outcome!=PrintOutcome.Failed||!j.State.Contains("天正")))throw new InvalidOperationException("Silent proxy plot");
                    Note("PASS proxy protection");
                }else{
                    if(jobs.Any(j=>j.Outcome!=PrintOutcome.Success||!File.Exists(j.File))||SheetLibrary.Find(file)!=null)
                        throw new InvalidOperationException("Tangent plot failed or DWG left open");
                    Note("PASS native plot");
                }
                Note("Done");
            }catch(System.Exception ex){Note(ex.ToString());}
        }
        [CommandMethod("LS_PRINT_REFRESH_TEST")]
        public void PrintRefreshTest()
        {
            try{
                var file=Path.GetFullPath("打印重读 测试.dwg");
                var output=Path.GetFullPath("测试 PDF");
                void AddFrames(Database db,int count,int shift){
                        db.Insunits=UnitsValue.Millimeters;
                        using(var tx=db.TransactionManager.StartTransaction()){
                            var space=Drawing.Model(db,tx);space.UpgradeOpen();
                            void Add(Entity e){space.AppendEntity(e);tx.AddNewlyCreatedDBObject(e,true);}
                            for(int i=0;i<count;i++){
                                int x=shift+i*700;
                                var frame=new Polyline();
                                foreach(var pt in new[]{new Point2d(x,0),new Point2d(x+420,0),new Point2d(x+420,297),new Point2d(x,297)})
                                    frame.AddVertexAt(frame.NumberOfVertices,pt,0,0,0);
                                frame.Closed=true;Add(frame);
                                Add(new DBText{Height=4,Position=new Point3d(x+350,28,0),TextString=shift==0?"庭院门详图":"庭院门平面图"});
                                Add(new DBText{Height=4,Position=new Point3d(x+350,18,0),TextString="1:1"});
                            }
                            tx.Commit();
                        }
                }
                void Write(int count,int shift){
                    using(var db=new Database(true,true)){
                        AddFrames(db,count,shift);
                        db.SaveAs(file,DwgVersion.Current);
                    }
                }
                Write(3,0);
                File.SetLastWriteTimeUtc(file,DateTime.UtcNow.AddMinutes(-1));
                var pages=SheetLibrary.Scan(file).Where(p=>p.HasFrame).OrderBy(p=>p.X).ToList();
                Check(pages.Count==3&&pages.All(p=>p.Number==""),"three frames without numbers");
                System.Collections.Generic.IEnumerable<Forms.Control> Children(Forms.Control c){
                    foreach(Forms.Control child in c.Controls){yield return child;foreach(var x in Children(child))yield return x;}
                }
                const string prefs="refresh-prefs";
                SheetLibrary.Transfer=pages;
                using(var f=new PrintDialogForm(prefs){Opacity=0,ShowInTaskbar=false}){
                    f.Show();
                    var ui=Children(f).ToArray();
                    Forms.ComboBox Combo(string item)=>ui.OfType<Forms.ComboBox>().Single(c=>c.Items.Contains(item));
                    Combo("DWG To PDF.pc3").SelectedItem="DWG To PDF.pc3";
                    Combo("-10").SelectedItem="3";
                    Combo("设备默认").SelectedIndex=0;
                    Combo("整项合并").SelectedIndex=1;
                    f.SetFormat(new PrintName{Pattern="合并_$(图名)"});
                    Combo("整项合并").SelectedIndex=0;
                    f.SetFormat(new PrintName{Pattern="$(序号)_$(图名)_$(图幅)",Start=7,PaperMode=1});
                    foreach(var box in ui.OfType<Forms.CheckBox>())box.Checked=box.Text=="透明度";
                    ui.OfType<Forms.RadioButton>().Single(c=>c.Text=="指定文件夹").Checked=true;
                    ui.OfType<Forms.TextBox>().Single(t=>t.Parent is Forms.GroupBox).Text=output;
                    ui.OfType<Forms.Button>().Single(b=>b.Text=="开始打印").PerformClick();
                    Check(f.DialogResult==Forms.DialogResult.OK,"submit to isolated preferences");
                }
                SheetLibrary.Transfer=pages;
                using(var f=new PrintDialogForm(prefs){Opacity=0,ShowInTaskbar=false}){
                    f.Show();f.PrepareJob();
                    var plan=f.Plan;
                    Check(plan.Device=="DWG To PDF.pc3"&&plan.MarginMm==3&&plan.Quality==PlotQuality.Device&&
                        !plan.Styles&&!plan.Weights&&plan.Transparency&&!plan.Center&&plan.Folder==output&&plan.Location==PdfLocation.Custom&&
                        plan.Formats[1].Pattern=="合并_$(图名)"&&plan.Formats[0].Start==7&&plan.Formats[0].PaperMode==1,"printer preferences");
                    var rows=f.Items;
                    var reader=new PrintRefresh(plan);
                    reader.Read(rows.ToArray(),SheetLibrary.Stamp(file),false);
                    Check(reader.Scans==0&&rows.Count==3,"cached drawing");
                    var probe=rows.Select(r=>new PrintPage{Page=r.Page,Ordinal=r.Ordinal}).ToArray();
                    Write(2,100);
                    reader.Read(probe,SheetLibrary.Stamp(file),false);
                    Check(reader.Scans==1&&probe[0].Page.X==100&&probe[1].Page.X==800,"one rescan");
                    rows[1].ManualName=rows[1].Name="手动命名";
                    rows[1].Style=PrintPage.DrawingStyle;
                    rows[1].Fit=true;rows[1].PaperOverride="A4";
                    rows[1].Media=f.Media.First(m=>m.Label=="A4").Name;
                    Write(2,200);
                    SheetPrinter.Run(rows,plan,f.Media,i=>true);
                    foreach(var row in rows)Log(row.State);
                    Check(rows[0].Page.X==200&&rows[0].Name=="7_庭院门平面图_A3"&&File.Exists(rows[0].File)&&
                        rows[1].Page.X==900&&rows[1].Style==PrintPage.DrawingStyle&&rows[1].Fit&&rows[1].PaperOverride=="A4"&&
                        File.Exists(Path.Combine(output,"手动命名.pdf")),"updated PDF");
                    Check(rows[2].Outcome==PrintOutcome.Failed&&rows[2].State.Contains("唯一对应图框"),"missing frame isolated");
                    Write(3,300);
                    SheetPrinter.Run(rows.Skip(2).ToList(),plan,f.Media,i=>true);
                    Check(rows[2].Page.X==1700&&rows[2].Name=="9_庭院门平面图_A3"&&File.Exists(rows[2].File),"retry refresh");
                    var doc=Application.DocumentManager.MdiActiveDocument;
                    if(!string.Equals(doc.Name,Path.GetFullPath("seed.dwg"),StringComparison.OrdinalIgnoreCase))throw new InvalidOperationException("Temporary seed required");
                    AddFrames(doc.Database,1,4500);
                    var live=SheetLibrary.Scan(doc.Name).Single(p=>p.HasFrame&&p.X==4500);
                    live.X=15;
                    var openJob=new PrintPage{Page=live,Ordinal=1};
                    SheetPrinter.Run(new[]{openJob}.ToList(),plan,f.Media,i=>true);
                    Log(openJob.State);
                    Check(openJob.Page.X==4500&&File.Exists(openJob.File),"live open DWG refresh");
                }
                Log("Done");
            }catch(System.Exception ex){Log(ex.ToString());}
        }
        [CommandMethod("LS_DIRECTORY_EDIT_TEST")]
        public void DirectoryEdit()
        {
            var db=Application.DocumentManager.MdiActiveDocument.Database;
            try{
                var data=new DirectoryData{Limit=4};
                for(int i=0;i<7;i++)data.Rows.Add(new DirectoryRow{Section=i<5?"总图部分":"详图部分",
                    Values=new[]{"LP-1."+i,"景观总平面图","A1+1/4","1:150"}});
                using(var editor=new DirectoryEditor(data){Opacity=0,ShowInTaskbar=false}){
                    editor.Show();
                    var grid=editor.Controls.OfType<Forms.DataGridView>().Single();
                    grid.CurrentCell=grid.Rows[1].Cells[3];
                    grid.Rows[2].Selected=true;
                    Check(grid.SelectedRows.Count==2&&grid.GetClipboardContent().GetText()=="景观总平面图","directory cell copy");
                    grid.BeginEdit(true);
                    var textbox=(Forms.TextBoxBase)grid.EditingControl;
                    textbox.Select(2,3);
                    Check(grid.GetClipboardContent().GetText()=="总平面","directory partial copy");
                    grid.EndEdit();
                    grid.CurrentCell=grid.Rows[0].Cells[2];
                    Check(grid.GetClipboardContent().GetText()=="总图部分","directory chapter copy");
                }
                ObjectId first,second,style;
                Point3d pos=new Point3d(50,100,0);
                using(var tx=db.TransactionManager.StartTransaction()){
                    var pages=SheetDirectory.Put(db,tx,data,pos);
                    Check(pages.All(p=>p.LayerId==db.LayerZero) &&
                        !((LayerTable)tx.GetObject(db.LayerTableId,OpenMode.ForRead)).Has("-0LS 出图-目录"),"directory on layer zero");
                    first=pages[0].ObjectId;second=pages[1].ObjectId;
                    var styles=(TextStyleTable)tx.GetObject(db.TextStyleTableId,OpenMode.ForWrite);
                    var font=new TextStyleTableRecord{Name="LS_TEST_DIRECTORY",FileName="simplex.shx"};
                    style=styles.Add(font);tx.AddNewlyCreatedDBObject(font,true);
                    var t=pages[0];
                    t.Direction=Vector3d.YAxis;
                    t.Columns[2].Width=105;
                    t.Cells[3,2].Alignment=CellAlignment.MiddleLeft;
                    t.Cells[3,2].TextStyleId=style;
                    t.Cells[3,2].TextHeight=4.2;
                    t.Cells[3,2].ContentColor=Autodesk.AutoCAD.Colors.Color.FromColorIndex(Autodesk.AutoCAD.Colors.ColorMethod.ByAci,3);
                    t.Rows[3].Height=15;
                    t.Cells[0,0].TextHeight=8;
                    t.Cells[4,5].TextString="CAD manual";
                    t.Cells[5,2].TextString=@"{\C1;景观总平面图}";
                    pages[1].Columns[2].Width=116;
                    t.RecomputeTableBlock(true);
                    tx.Commit();
                }
                bool Near(double? a,double b)=>a.HasValue&&Math.Abs(a.Value-b)<1e-6;
                string Plain(Cell cell)=>cell.GetTextString(FormatOption.IgnoreMtextFormat);
                bool Preserved(Table t)=>Near(t.Columns[2].Width,105)&&Near(t.Rows[3].Height,15)&&
                    Near(t.Cells[3,2].TextHeight,4.2)&&t.Cells[3,2].TextStyleId==style&&
                    t.Cells[3,2].Alignment==CellAlignment.MiddleLeft&&t.Cells[3,2].ContentColor.ColorIndex==3&&
                    Near(t.Cells[0,0].TextHeight,8)&&t.Cells[4,5].TextString=="CAD manual"&&
                    t.Direction.IsEqualTo(Vector3d.YAxis)&&t.Position.IsEqualTo(pos);
                using(var tx=db.TransactionManager.StartTransaction()){
                    var original=(Table)tx.GetObject(second,OpenMode.ForRead);
                    data=SheetRecords.Read<DirectoryData>(original,tx,SheetRecords.Directory);
                    data.Rows[0].Values[1]="Edited";
                    data.Rows[2].Values[1]="New title";
                    data.Rows[3].Values[0]="001";
                    data.Rows[3].Values[3]="1:200";
                    data.Rows[5].Note="New note";
                    data.Headers[5]="说明";
                    var pages=SheetDirectory.Put(db,tx,data,original.Position,original);
                    Log("visible: "+Plain(pages[0].Cells[3,2])+" | "+Plain(pages[1].Cells[5,5])+" | "+Plain(pages[0].Cells[1,5]));
                    Check(pages[0].ObjectId==first&&pages[1].ObjectId==second&&Plain(pages[0].Cells[3,2])=="Edited"&&
                        Plain(pages[1].Cells[5,5])=="New note"&&Plain(pages[0].Cells[1,5])=="说明","directory in-place edits");
                    Check(Preserved(pages[0])&&Near(pages[1].Columns[2].Width,116),"directory preserves format");
                    Check(pages[0].Cells[5,2].TextString.Contains(@"\C1;")&&pages[0].Cells[5,2].TextString.Contains("New title")&&
                        pages[0].Cells[6,1].TextString=="001"&&pages[0].Cells[6,4].TextString=="1:200","directory inline format and literal values");
                    tx.Commit();
                }
                using(var tx=db.TransactionManager.StartTransaction()){
                    var t=(Table)tx.GetObject(first,OpenMode.ForRead);
                    data=SheetRecords.Read<DirectoryData>(t,tx,SheetRecords.Directory);
                    Check(data.Rows[0].Values[1]=="Edited"&&data.Rows[5].Note=="New note"&&Preserved(t),"directory readback");
                    data.Limit=0;
                    var pages=SheetDirectory.Put(db,tx,data,t.Position,t);
                    Check(pages.Count==1&&pages[0].ObjectId==first&&second.IsErased&&t.Rows.Count==11&&
                        t.Cells[8,0].IsMerged==true&&t.Cells[9,5].TextString=="New note"&&Preserved(t),"directory pagination");
                    tx.Commit();
                }
                using(var tx=db.TransactionManager.StartTransaction()){
                    var t=(Table)tx.GetObject(first,OpenMode.ForRead);
                    data=SheetRecords.Read<DirectoryData>(t,tx,SheetRecords.Directory);
                    data.Rows.RemoveRange(5,2);data.TitleHeight=11;
                    SheetDirectory.Put(db,tx,data,t.Position,t);
                    Check(t.Rows.Count==8&&Near(t.Cells[0,0].TextHeight,11)&&Near(t.Rows[3].Height,15)&&
                        Near(t.Columns[2].Width,105),"directory remove and explicit settings");
                    tx.Commit();
                }
                var file=Path.GetFullPath("directory-edit.dwg");
                db.SaveAs(file,DwgVersion.Current);
                using(var after=new Database(false,true)){
                    after.ReadDwgFile(file,FileOpenMode.OpenForReadAndAllShare,false,null);
                    using(var tx=after.TransactionManager.StartOpenCloseTransaction()){
                        var t=(Table)Drawing.Find(after,tx,data.Handles[0],Drawing.Model(after,tx).ObjectId);
                        Check(Plain(t.Cells[3,2])=="Edited"&&Near(t.Columns[2].Width,105)&&Near(t.Rows[3].Height,15)&&
                            t.Cells[3,2].ContentColor.ColorIndex==3&&t.Cells[4,5].TextString=="CAD manual"&&
                            SheetRecords.Read<DirectoryData>(t,tx,SheetRecords.Directory).Rows.Count==5,"directory DWG reopen");
                    }
                }
                Log("Done");
            }catch(System.Exception ex){Log(ex.ToString());}
        }
        static void CheckIndex()
        {
            using(var db=new Database(true,true)){
                db.Insunits=UnitsValue.Millimeters;
                var settings=new ProjectSettings{MillimetersPerUnit=1,Scale=100};
                Check(IndexSymbol.Unit(db,settings)==100,"index model 1:100");
                using(var tx=db.TransactionManager.StartTransaction()){
                    var data=new IndexData{Kind=0,Number="1",Upper="示范区景观总平面图",Sheet="LP-1.1",Shape=2,
                        IndexStyle=IndexSymbol.LabelStyle,NoteStyle=IndexSymbol.DimensionStyle,Unit=100,
                        Path=new double[]{0,0,6000,4000,9400,1400,13500,1400}};
                    var block=IndexSymbol.Put(db,tx,data,Point3d.Origin);
                    var def=(BlockTableRecord)tx.GetObject(block.BlockTableRecord,OpenMode.ForRead);
                    var entities=def.Cast<ObjectId>().Select(id=>(Entity)tx.GetObject(id,OpenMode.ForRead)).ToList();
                    var border=entities.OfType<Polyline>().Single(p=>p.NumberOfVertices==4);
                    Check(border.Closed&&border.Linetype=="DASH"&&border.ConstantWidth==100&&border.ColorIndex==3&&
                        Math.Abs(border.LinetypeScale*db.Ltscale-2000)<1e-6,"sample DASH width and pitch");
                    var line=entities.OfType<Polyline>().Single(p=>p.NumberOfVertices==3);
                    Check(line.StartPoint.X==6000&&line.StartPoint.Y>1400&&line.EndPoint.X==13000&&line.EndPoint.Y==1400&&line.ColorIndex==3,"leader clips at boundary and meets circle");
                    var note=entities.OfType<MText>().Single(m=>m.Text==data.Upper);
                    Check(note.ColorIndex==7&&note.Attachment==AttachmentPoint.BottomRight&&note.Location.DistanceTo(new Point3d(12912.5,1487.5,0))<1e-6,"right-anchored sample text and inset");
                    Check(IndexSymbol.Hit(block,tx,new Point3d(13500,1400,0),1)&&IndexSymbol.Hit(block,tx,new Point3d(0,500,0),1),"index double-click hits");
                    var grips=IndexGrips.Points(block);
                    Check(grips.Length==8&&grips[4]==new Point3d(3000,2000,0)&&grips[6]==line.EndPoint&&grips[7]==data.Point(3),"four corners, centre, elbow, leader endpoint and ring centre");
                    var src=Enumerable.Range(0,4).Select(data.Point).ToArray();
                    Check(IndexSymbol.Adjust(data,src,1,new Point3d(7200,-100,0))&&data.Point(0).Y==-100&&data.Point(1).X==7200,"resize from opposite rectangle corner");
                    Check(IndexSymbol.Adjust(data,src,4,new Point3d(3300,2050,0))&&data.Point(0)==new Point3d(300,50,0)&&data.Point(2)==src[2],"move frame without moving leader");
                    Check(IndexSymbol.Adjust(data,src,5,new Point3d(8500,1250,0))&&data.Point(3).Y==1250,"elbow keeps tail horizontal");
                    Check(IndexSymbol.Adjust(data,src,6,new Point3d(14100,3000,0))&&data.Point(3)==new Point3d(14600,1400,0),"ring endpoint constrained");
                    Check(IndexSymbol.Adjust(data,src,6,new Point3d(7000,3000,0))&&data.Point(3)==new Point3d(6500,1400,0)&&
                        IndexSymbol.Handles(data)[6]==new Point3d(7000,1400,0),"endpoint remains on text side when crossing elbow");
                    Check(!IndexSymbol.Adjust(data,src,8,new Point3d(15100,3000,0)),"reject removed outer grip");
                    Check(IndexSymbol.Adjust(data,src,7,new Point3d(14600,2000,0))&&data.Point(2).Y==2000,"move ring and elbow");
                    data.SetPath(src);
                    data.Shape=4;
                    data.Lower=string.Join(" ",LeaderSymbols.Codes);
                    var corner=new Point3d(9000,6000,0);
                    data.SetPath(new[]{src[0],src[1],corner,new Point3d(14800,6000,0)});
                    IndexSymbol.Put(db,tx,data,block.Position,block);
                    var parts=((BlockTableRecord)tx.GetObject(block.BlockTableRecord,OpenMode.ForRead)).Cast<ObjectId>()
                        .Select(i=>(Entity)tx.GetObject(i,OpenMode.ForRead)).ToArray();
                    var round=parts.OfType<Polyline>().Single(p=>p.NumberOfVertices==8);
                    var leader=parts.OfType<Polyline>().Single(p=>p.NumberOfVertices==3);
                    Check(round.Closed&&Enumerable.Range(0,8).Count(i=>round.GetBulgeAt(i)>0)==4&&round.ConstantWidth==100&&
                        round.GetClosestPointTo(leader.StartPoint,false).DistanceTo(leader.StartPoint)<1e-6&&
                        leader.StartPoint.X<6000&&leader.StartPoint.Y<4000,"rounded index arcs and exact leader attachment");
                    var lower=parts.OfType<MText>().Single(m=>m.Attachment==AttachmentPoint.TopRight);
                    Log("presets "+lower.Contents);
                    Check(lower.Text.StartsWith("m² ° ± ∅ % ≥ ≤")&&Enumerable.Range(130,4).All(i=>lower.Text.Contains((char)i)),"native MText symbols and four steel glyphs");
                    var exploded=new DBObjectCollection();lower.Explode(exploded);
                    try{
                        var steel=string.Join(" ",exploded.OfType<DBText>().Where(t=>t.TextStyleName.ToLowerInvariant().Contains("tssdeng")).Select(t=>t.TextString));
                        Check(Enumerable.Range(130,4).All(i=>steel.Contains("%%"+i)),"steel glyphs use native font positions");
                    }finally{foreach(DBObject part in exploded)part.Dispose();}
                    data.SetPath(src);
                    IndexSymbol.Put(db,tx,data,block.Position,block);
                    var table=(ViewportTable)tx.GetObject(db.ViewportTableId,OpenMode.ForRead);
                    var view=(ViewportTableRecord)tx.GetObject(table["*Active"],OpenMode.ForWrite);
                    view.CenterPoint=new Point2d(7000,2000);
                    view.Height=11000;view.Width=17500;
                    tx.Commit();
                }
                db.TileMode=false;
                Check(IndexSymbol.Unit(db,settings)==1,"index paper 1:1");
                db.TileMode=true;
                db.SaveAs(Path.GetFullPath("index-example.dwg"),DwgVersion.Current);
            }
            using(var reopened=new Database(false,true)){
                reopened.ReadDwgFile(Path.GetFullPath("index-example.dwg"),FileOpenMode.OpenForReadAndAllShare,false,null);
                using(var tx=reopened.TransactionManager.StartTransaction()){
                    var block=(BlockReference)tx.GetObject(Drawing.Model(reopened,tx).Cast<ObjectId>().Single(),OpenMode.ForRead);
                    var saved=SheetRecords.Read<IndexData>(block,tx,SheetRecords.Index);
                    Check(saved.Shape==4&&saved.Lower==string.Join(" ",LeaderSymbols.Codes),"rounded index stores editable preset codes");
                    using(var points=new Point3dCollection()){
                        block.GetGripPoints(points,new IntegerCollection(),new IntegerCollection());
                        Check(points.Count==8&&points[4].X==3000&&points[6].X==13000&&points[7].X==13500,"reopened native grip count "+points.Count);
                    }
                }
            }
        }
        static void CheckJundLayers(Database db)
        {
            var defaults=LayerMapping.Defaults(151);
            var reference=Environment.GetEnvironmentVariable("LANDCAD_TEST_PROFILE");
            if(!string.IsNullOrEmpty(reference))
            using(var source=new Database(false,true)){
                source.ReadDwgFile(reference,FileOpenMode.OpenForReadAndAllShare,false,null);
                source.CloseInput(true);
                using(var tx=source.TransactionManager.StartTransaction()){
                    var table=(LayerTable)tx.GetObject(source.LayerTableId,OpenMode.ForRead);
                    var shared=defaults.Rows.Where(r=>table.Has(r.Target)).ToArray();
                    Check(shared.Length==21,"JUND template shared layers");
                    foreach(var row in shared){
                        var l=(LayerTableRecord)tx.GetObject(table[row.Target],OpenMode.ForRead);
                        Check(l.IsPlottable && row.SameStyle(LayerMapping.Describe(l,tx)),"JUND template "+row.Target);
                    }
                    Check(Drawing.PointLayer(source,tx,"ET")==table["-0LS 绿化-常绿乔木"] &&
                        BorderGeometry.Layer(source,tx,"0L-Pave 铺装图案")==table["0L-Pave 铺装图案"],
                        "JUND template reuses layers");
                }
            }
            using(var tx=db.TransactionManager.StartTransaction()){
                var table=(LayerTable)tx.GetObject(db.LayerTableId,OpenMode.ForRead);
                var grid=GridData.Defaults(db,tx);
                var id=GridDrawing.ResolveLayer(db,tx,grid.Minor.Layer,GridDrawing.Minor);
                var minor=(LayerTableRecord)tx.GetObject(id,OpenMode.ForRead);
                var dash=(LinetypeTableRecord)tx.GetObject(minor.LinetypeObjectId,OpenMode.ForRead);
                Check(minor.Name=="Grid"&&minor.Color.ColorIndex==9&&grid.Minor.Pattern=="ByLayer"&&
                    grid.Major.Layer=="DIM_COOR_GRID"&&grid.Labels.Layer=="DIM_COOR"&&dash.Name=="DASH"&&
                    Math.Abs(dash.DashLengthAt(0)-.25)<1e-9&&Math.Abs(dash.DashLengthAt(1)+.10)<1e-9,"JUND grid and DASH");
                var line=BorderGeometry.Layer(db,tx,BorderGeometry.DefaultLine);
                var fill=BorderGeometry.Layer(db,tx,PavingForm.DefaultLayer);
                var label=Drawing.LabelLayer(db,tx,new DrawingItem{Role=Drawing.PavingArea});
                Check(line==table["0L-Pave 铺装图案"]&&fill==table["0L-Hatch 填充"]&&label==table["DIM_LEAD"]&&
                    !table.Has("-0LS 绿化-落叶乔木"),"JUND lazy paving creation");
                LayerMapping.Apply(db,tx,LayerMapping.Load(db,tx));
                foreach(var row in defaults.Rows){
                    var l=(LayerTableRecord)tx.GetObject(table[row.Target],OpenMode.ForRead);
                    Check(row.Role==LayerMapping.Edge?!l.IsPlottable:l.IsPlottable&&row.SameStyle(LayerMapping.Describe(l,tx)),
                        "JUND applied "+row.Target);
                }
                var existing=(LayerTableRecord)tx.GetObject(fill,OpenMode.ForWrite);
                existing.LineWeight=LineWeight.LineWeight050;
                LayerMapping.Apply(db,tx,LayerMapping.Load(db,tx));
                Check(existing.LineWeight==LineWeight.LineWeight050,"JUND existing style preserved");
                tx.Abort();
            }
        }
        static void CheckLayerUpgrade(Database db)
        {
            using(var tx=db.TransactionManager.StartTransaction()){
                var defaults=LayerMapping.Defaults(151);
                var old=defaults.Copy("旧模板");
                old.PresetVersion=0;
                foreach(var row in old.Rows)row.Target="-0LS "+row.Role;
                void Insert(int i,string role)=>old.Rows.Insert(i,new LayerBinding{Role=role,Target="OLD_"+i,Color=-107});
                Insert(14,"绿化-苗木表");Insert(15,"图库-图块");Insert(20,"铺装-材料表");Insert(23,"出图-目录");
                old.Rows[0].Target="MY_TREE";
                old.Rows[1].EditStyle=true;
                old.Rows[1].Color=-104;
                old.Rows[22].Target="MY_SYMBOL";
                Drawing.Write((DBDictionary)tx.GetObject(db.NamedObjectsDictionaryId,OpenMode.ForRead),
                    "LANDSCAPECAD_LAYERS_V1",new LayerProfiles{Templates={old}},tx);
                Check(LayerMapping.Name(db,tx,LayerMapping.Index)=="DIM_IDEN" &&
                    LayerMapping.Name(db,tx,LayerMapping.Symbol)=="MY_SYMBOL","legacy defaults before opening manager");
                var data=LayerMapping.Load(db,tx);
                var profile=data.Templates.Single();
                Check(profile.Rows[1].Color==-104&&profile.Rows.Single(r=>r.Role=="铺装-标注").Target=="DIM_LEAD"&&
                    profile.Rows.Single(r=>r.Role==GridDrawing.Minor).Target=="Grid","JUND migration and user style");
                profile.Rows.Single(r=>r.Role=="铺装-标注").Target="-0LS 铺装-标注";
                Check(profile.Rows.Count==24 && profile.Rows[0].Target=="MY_TREE" &&
                    profile.Rows.All(r=>!r.Target.StartsWith("OLD_")),"retired roles removed");
                profile.Rows.Single(r=>r.Role==LayerMapping.Index).Target="-0LS 出图-索引";
                LayerMapping.Apply(db,tx,data);
                var layers=(LayerTable)tx.GetObject(db.LayerTableId,OpenMode.ForRead);
                Check(LayerMapping.Name(db,tx,LayerMapping.Index)=="-0LS 出图-索引" && layers.Has("MY_SYMBOL") &&
                    LayerMapping.Name(db,tx,"铺装-标注")=="-0LS 铺装-标注" &&
                    !new[]{14,15,20,23}.Any(i=>layers.Has("OLD_"+i)) && Drawing.ZeroLayer(db,tx)==db.LayerZero,
                    "explicit layer targets retained after apply");
                var early=old.Copy("早期模板");
                early.Rows.RemoveAll(r=>r.Role.StartsWith("出图-") || r.Role==GridDrawing.Minor ||
                    r.Role==GridDrawing.Major || r.Role==GridDrawing.Labels);
                LayerMapping.Upgrade(early,defaults);
                Check(early.Rows.Count==24 && early.Rows.Single(r=>r.Role==LayerMapping.Symbol).Target=="DIM_SYMB" &&
                    early.Rows[0].Target=="MY_TREE","pre-grid template upgrade");
                tx.Abort();
            }
        }

        [CommandMethod("LS_INDEX_STYLE_TEST")]
        public void IndexStyle()
        {
            var doc=Application.DocumentManager.MdiActiveDocument;
            var db=doc.Database;
            var ed=doc.Editor;
            try{
                for(int k=0;k<4;k++)foreach(var edit in new[]{false,true}){
                    var d=new IndexData{Number="5",Sheet="LD-1.3",Scale="1:50",Upper="铺装模块一",Kind=k,Height=edit?4:3.5};
                    using(var f=new IndexDialog(doc,d,null,edit){Opacity=0}){
                        f.Show();f.PerformLayout();f.Read();
                        using(var bmp=new System.Drawing.Bitmap(f.Width,f.Height)){
                            f.DrawToBitmap(bmp,new System.Drawing.Rectangle(0,0,f.Width,f.Height));
                            bmp.Save($"index{k}-{edit}.png");
                        }
                        Check(d.IndexStyle==TangentTextStyles.Label&&d.NoteStyle==TangentTextStyles.Dimension&&d.Height==(edit?4:3.5)&&
                            f.Controls.OfType<Forms.GroupBox>().Count()>=2&&f.Controls.Cast<Forms.Control>().All(c=>f.ClientRectangle.Contains(c.Bounds)),
                            $"dialog {k} "+(edit?"edit":"place"));
                    }
                }
                CheckTextStyles(db);
                CheckJundLayers(db);
                CheckLayerUpgrade(db);
                using(var view=new ViewTableRecord{Target=new Point3d(10,24,0),CenterPoint=new Point2d(70,20),
                    Width=100,Height=60,ViewDirection=Vector3d.ZAxis,ViewTwist=Math.PI*.5}){
                    var bounds=new LabelGripAlignment.ViewBounds(view);
                    Check(bounds.Contains(new Point3d(30,-46,0))&&!bounds.Contains(new Point3d(61,-46,0))&&
                        !bounds.Contains(new Point3d(30,5,0)),"rotated view clipping");
                }
                using(var tx=db.TransactionManager.StartTransaction()){
                    Entity[] Parts(BlockReference b)=>((BlockTableRecord)tx.GetObject(b.BlockTableRecord,OpenMode.ForRead))
                        .Cast<ObjectId>().Select(id=>(Entity)tx.GetObject(id,OpenMode.ForRead)).ToArray();
                    IndexData TestData(int k)=>new IndexData{Kind=k,Number="5",Sheet="LD-1.3",Scale="1:50",Upper="铺装模块一",
                        Path=new double[]{0,0,0,10,40,10}};
                    var at=new Point3d(60,70,0);
                    var point=IndexSymbol.Put(db,tx,TestData(0),at);
                    var dot=Parts(point).OfType<Polyline>().Single(l=>l.Closed&&l.ConstantWidth>0);
                    Check(dot.NumberOfVertices==2&&dot.GetBulgeAt(1)==1&&dot.StartPoint.DistanceTo(dot.EndPoint)<1e-6&&
                        Math.Abs(dot.GetPoint2dAt(0).GetDistanceTo(dot.GetPoint2dAt(1))-dot.ConstantWidth)<1e-6,"index dot");
                    var detail=IndexSymbol.Put(db,tx,TestData(1),at);
                    var parts=Parts(detail);
                    var ring=parts.OfType<Polyline>().Single();
                    var edge=at+new Vector3d(-1,1,0).GetNormal()*7;
                    var offset=edge+new Vector3d(-.22,.22,0);
                    Check(IndexSymbol.Hit(detail,tx,offset,.1)&&!IndexSymbol.Hit(detail,tx,offset,.01),"pickbox touches wide ring");
                    Check(PointScheduleDoubleClick.EditableIndex(db,tx,detail.ObjectId)&&
                        !PointScheduleDoubleClick.EditableIndex(db,tx,ring.ObjectId),"dispatch outer insert only");
                    foreach(int k in new[]{0,1,2}){
                        var d=TestData(k);
                        d.Unit=2;
                        var symbol=IndexSymbol.Put(db,tx,d,at);
                        var text=Parts(symbol).OfType<MText>().ToArray();
                        var upper=text.Single(t=>t.Text==d.Number);
                        var lower=text.Single(t=>t.Text==d.Sheet);
                        Check(Math.Abs(lower.TextHeight/upper.TextHeight-.5)<1e-6&&
                            (k==0||text.Single(t=>t.Text==d.Scale).TextHeight==7),"ring text and scale "+k);
                    }
                    var longCode=TestData(1);
                    longCode.Sheet="LANDSCAPE-LP-03.21-5";
                    var clipped=Parts(IndexSymbol.Put(db,tx,longCode,at)).OfType<MText>().ElementAt(1);
                    longCode.SheetOverflow=true;
                    var extended=Parts(IndexSymbol.Put(db,tx,longCode,at)).OfType<MText>().ElementAt(1);
                    Check(clipped.ActualWidth<=7*1.58+.01&&extended.ActualWidth>7*2&&extended.TextHeight>clipped.TextHeight,
                        "long sheet number fit and overflow");
                    Check(detail.LayerId==point.LayerId&&detail.Layer=="DIM_IDEN"&&ring.ConstantWidth==.5&&
                        ((LayerTableRecord)tx.GetObject(detail.LayerId,OpenMode.ForRead)).Color.ColorIndex==3&&
                        ring.GetPoint2dAt(0).X==-7&&parts.All(e=>e.ColorIndex==(e is MText?7:3))&&
                        !((LayerTable)tx.GetObject(db.LayerTableId,OpenMode.ForRead)).Has("-0LS 出图-符号"),"detail shared layer and colour");
                    var fonts=parts.OfType<MText>().Select(m=>(TextStyleTableRecord)tx.GetObject(m.TextStyleId,OpenMode.ForRead)).ToArray();
                    Check(fonts.Length==3&&fonts.Count(f=>f.FileName=="complex.shx")==2&&fonts.Last().FileName=="simplex.shx"&&
                        fonts.All(f=>f.BigFontFileName=="gbcbig.shx"),"reference fonts");
                    var elevation=TestData(2);
                    var direction=new IndexSymbol.Preview(db,tx,elevation,at);
                    var opts=direction.Options();
                    Check(opts.BasePoint==at&&opts.UseBasePoint&&(opts.UserInputControls&Autodesk.AutoCAD.EditorInput.UserInputControls.GovernedByOrthoMode)!=0,"elevation F8");
                    foreach(var axis in new[]{Vector3d.YAxis,-Vector3d.XAxis,new Vector3d(4,3,0).GetNormal()}){
                        direction.Update(at+axis*50);
                        var b=IndexSymbol.Put(db,tx,elevation,at);
                        parts=Parts(b);
                        var cap=parts.OfType<Polyline>().Single(v=>v.NumberOfVertices==5);
                        var fill=parts.OfType<Hatch>().Single();
                        Check(cap.GetBulgeAt(4)==1&&cap.GetPoint3dAt(2).DistanceTo(Point3d.Origin+axis*Math.Sqrt(50))<1e-6&&
                            b.LayerId==point.LayerId&&fill.PatternName=="SOLID"&&fill.ColorIndex==3&&fill.NumberOfLoops==1&&
                            Math.Abs(cap.Area-(50-Math.PI*12.5))<.001&&fill.GetLoopAt(0).Polyline[4].Bulge==1,"elevation cap "+axis);
                    }
                    var section=TestData(3);
                    var first=new IndexSymbol.Preview(db,tx,section,at);
                    Check(first.Update(at+Vector3d.XAxis*60)&&section.Point(2).Y>0,"section preview");
                    var sec=IndexSymbol.Put(db,tx,section,at);
                    Check(sec.Layer=="DIM_SYMB"&&((LayerTableRecord)tx.GetObject(sec.LayerId,OpenMode.ForRead)).Color.ColorIndex==3,
                        "Tianzheng section layer");
                    parts=Parts(sec);
                    var legs=parts.OfType<Polyline>().ToArray();
                    Check(legs.Length==2&&legs.All(p=>p.ConstantWidth==.5&&p.ColorIndex==3&&p.Length==16)&&
                        legs[0].StartPoint.Y==6&&legs[1].EndPoint.X==50&&parts.OfType<MText>().Count(m=>m.TextHeight==3.5&&m.ColorIndex==7)==4,"section legs and notes");
                    var side=new IndexSymbol.Preview(db,tx,section,at,section.Point(1));
                    Check(side.Update(at-Vector3d.YAxis*5)&&section.Point(2).Y<0&&section.Point(1).X==60,"section reverse");
                    IndexSymbol.Put(db,tx,section,at,sec);
                    Check(Parts(sec).OfType<Polyline>().First().StartPoint.Y==-6,"section update");
                    using(var v=ed.GetCurrentView()){
                        var centre=v.Target+new Vector3d(v.CenterPoint.X,v.CenterPoint.Y,0);
                        var guides=new IndexSymbol.Guides(ed,db,tx,ObjectId.Null);
                        double p=guides.Pixel;
                        var target=centre+Vector3d.YAxis*(v.Height*.15);
                        var far=centre+Vector3d.YAxis*v.Height+Vector3d.XAxis*p;
                        guides.Ends.Clear();guides.Ends.Add(far);guides.Ends.Add(target);
                        var d=TestData(0);d.Unit=p;
                        d.Path=new[]{-45*p,-20*p,-40*p,0,5*p,0};
                        var matrix=Matrix3d.Displacement(centre-Point3d.Origin);
                        foreach(var span in new[]{10*p,0}){
                            var jig=new IndexSymbol.LeaderJig(db,tx,d,matrix,2,guides,span);
                            var snap=jig.Update(centre+Vector3d.XAxis*p,false);
                            Check(jig.Valid&&snap.Target==target&&snap.Start.DistanceTo(centre)<1e-6,"visible third point "+span);
                        }
                        guides.Ends.Remove(target);
                        var end=new IndexSymbol.LeaderJig(db,tx,d,matrix,2,guides);
                        Check(!end.Update(centre+Vector3d.XAxis*p,false).Target.HasValue,"offscreen guide suppressed");
                        var bends=new[]{centre+Vector3d.XAxis*v.Width};
                        var align=new LabelGripAlignment(1,new[]{centre,centre,centre},Vector3d.XAxis,Vector3d.XAxis,10*p,bends,ed);
                        Check(!align.Resolve(centre,false).Guide.HasValue,"offscreen label bend ignored");
                    }
                }
                ObjectId detailId=ObjectId.Null;
                using(var tx=db.TransactionManager.StartTransaction()){
                    for(int k=0;k<4;k++){
                        var d=new IndexData{Kind=k,Sheet="LD-1.3",Upper="铺装模块一",Number="5",Scale="1:20",Unit=4,
                            Path=k==3?new double[]{0,0,224,0,0,24}:new double[]{0,0,0,44,176,44}};
                        var placed=IndexSymbol.Put(db,tx,d,new Point3d(k==2?295:86,k==0?198:k==3?45:133,0));
                        if(k==1)detailId=placed.ObjectId;
                    }
                    tx.Commit();
                }
                using(var original=ed.GetCurrentView()){
                using(var close=ed.GetCurrentView()){
                    close.CenterPoint=new Point2d(86,133);
                    close.Width=140;close.Height=100;ed.SetCurrentView(close);
                }
                ed.Regen();
                using(var view=ed.GetCurrentView()){
                    double pick=PointScheduleDoubleClick.PickRadius(view);
                    var click=new Point3d(86,133,0)+new Vector3d(-1,1,0).GetNormal()*(29+.65*pick);
                    Check(PointScheduleDoubleClick.AnnotationAt(doc,click,detailId,out var isIndex)==detailId&&isIndex,
                        "native outer pick routes to index editor");
                    var cross=PointScheduleDoubleClick.AnnotationAt(doc,click,ObjectId.Null,out isIndex);
                    var geo=PointScheduleDoubleClick.GeometryAt(doc,click,view,out var indexHit);
                    Log($"radius={pick}, detail={detailId}, crossing={cross}, geometry={geo}");
                    Check(geo==detailId&&indexHit,"geometric fallback for thick stroke");
                    Check(cross==detailId&&isIndex,"pickbox fallback at outer ring stroke");
                    using(var tx=db.TransactionManager.StartTransaction()){
                        var second=IndexSymbol.Put(db,tx,new IndexData{Kind=1,Unit=4,Number="8",Sheet="LP-1.2"},
                            new Point3d(86,133,0)+new Vector3d(1,-1,0).GetNormal()*(pick*.35));
                        var ids=new[]{second.ObjectId,detailId};
                        Check(PointScheduleDoubleClick.GeometryAt(doc,click,view,out isIndex,ids)==detailId&&isIndex,
                            "nearest of two index circles");
                    }
                }
                ed.SetCurrentView(original);
                }
                var plan=new PrintPlan{Device="DWG To PDF.pc3",Styles=false};
                var page=new SheetPage{File=doc.Name,Space=LayoutManager.Current.CurrentLayout,Model=true,Title="索引符号",Number="1",W=420,H=297};
                page.Size(1);
                var row=new PrintPage{Page=page,File=Path.GetFullPath("symbols.pdf")};
                SheetPrinter.Plot(doc,row,plan,SheetPrinter.Match(row,SheetPrinter.Media(plan.Device,true)),row.File);
                Check(File.Exists(row.File),"four symbol PDF");
                using(var tx=db.TransactionManager.StartTransaction()){
                    var space=Drawing.Model(db,tx);
                    space.UpgradeOpen();
                    foreach(ObjectId id in space.Cast<ObjectId>().ToList())tx.GetObject(id,OpenMode.ForWrite).Erase();
                    var table=(TextStyleTable)tx.GetObject(db.TextStyleTableId,OpenMode.ForWrite);
                    var style=(TextStyleTableRecord)tx.GetObject(table["_TCH_DIM"],OpenMode.ForWrite);
                    using(var empty=new ResultBuffer(new TypedValue(1001,"_TCH")))style.XData=empty;
                    Check(TangentLeaderText.Formatter(tx,style.ObjectId)("15").Contains(@"\W0.70588235;"),"missing metadata fallback");
                    var apps=(RegAppTable)tx.GetObject(db.RegAppTableId,OpenMode.ForWrite);
                    if(!apps.Has("_TCH")){
                        var app=new RegAppTableRecord{Name="_TCH"};
                        apps.Add(app);tx.AddNewlyCreatedDBObject(app,true);
                    }
                    using(var x=new ResultBuffer(new TypedValue(1001,"_TCH"),new TypedValue(1040,.85),
                        new TypedValue(1040,.6),new TypedValue(1070,(short)7)))style.XData=x;
                    const string digits="100X100X15",name="厚贵妃红烧面仿石砖";
                    void Add(Entity e){space.AppendEntity(e);tx.AddNewlyCreatedDBObject(e,true);}
                    var native=new DBText{TextStyleId=style.ObjectId,Height=14*.85,WidthFactor=.6/.85,TextString=digits,Position=new Point3d(30,250,0)};
                    Add(native);
                    Add(new DBText{TextStyleId=style.ObjectId,Height=14*.96/.94,TextString=name,Position=new Point3d(native.GeometricExtents.MaxPoint.X+2,250,0)});
                    void Caption(string label,int y)=>Add(new DBText{TextStyleId=style.ObjectId,TextString=label,
                        Height=6,Position=new Point3d(30,y,0)});
                    Caption("天正样图参数参考",274);
                    Caption("修改前",217);
                    Add(new MText{TextStyleId=style.ObjectId,TextHeight=14,Attachment=AttachmentPoint.BottomLeft,
                        Location=new Point3d(30,190,0),Contents=digits+name});
                    void CheckRun(MText t,string label){
                        var pieces=new DBObjectCollection();
                        t.Explode(pieces);
                        bool num=false,cn=false;
                        foreach(DBObject o in pieces)using(o)if(o is DBText p){
                            Log($"Run {p.TextString} H={p.Height} W={p.WidthFactor}");
                            if(p.TextString.Trim()==digits)num=Math.Abs(p.Height-native.Height)<.001&&Math.Abs(p.WidthFactor-native.WidthFactor)<.0001;
                            if(p.TextString.Trim()==name)cn=Math.Abs(p.Height-14*.96/.94)<.001&&Math.Abs(p.WidthFactor-1)<.0001;
                        }
                        Check(num&&cn,label);
                    }
                    var cfg=new ProjectSettings{TextStyleName="_TCH_DIM",MillimetersPerUnit=1,Scale=4,PaperTextHeight=3.5};
                    Drawing.SaveSettings(db,tx,cfg);
                    Caption("修改后　索引符号",157);
                    var data=new IndexData{Number="5",Sheet="LD-1.3",Upper=digits+name,Height=3.5,Unit=4,
                        Path=new double[]{0,0,0,18,203,18}};
                    var index=IndexSymbol.Put(db,tx,data,new Point3d(30,103,0));
                    var parts=((BlockTableRecord)tx.GetObject(index.BlockTableRecord,OpenMode.ForRead)).Cast<ObjectId>()
                        .Select(id=>tx.GetObject(id,OpenMode.ForRead)).OfType<MText>().ToArray();
                    Check(parts.Length==3&&parts[0].TextStyleId==style.ObjectId&&
                        parts.Skip(1).All(t=>t.TextStyleId==table[TangentTextStyles.Label]),"index uses separate Tianzheng note and number styles");
                    CheckRun(parts.First(),"index digit dimensions");
                    Caption("修改后　物料标注",86);
                    var m=new MaterialVariant{Name=name,Spec=digits};
                    var materialItem=new DrawingItem{Role=Drawing.Label,LabelPlacement=LabelPlacement.ViewAligned,
                        Material=m,MaterialLayout=0,Sources=Array.Empty<string>()};
                    var leader=Commands.CreateViewLabel(db,tx,space,cfg,materialItem,new DrawingItem{Role=Drawing.PavingArea},
                        new Point3d(30,20,0),new Point3d(30,43,0),new Point3d(220,43,0),Vector3d.XAxis,
                        Commands.MaterialContents(m,0,TangentLeaderText.Formatter(tx,style.ObjectId)));
                    using(var text=leader.MText)CheckRun(text,"material digit dimensions");
                    Commands.ReplaceMaterial(leader,tx,cfg,m);
                    using(var text=leader.MText)CheckRun(text,"material replacement preserves dimensions");
                    var alt=(TextStyleTableRecord)tx.GetObject(table["_TCH_LABEL"],OpenMode.ForWrite);
                    using(var x=new ResultBuffer(new TypedValue(1001,"_TCH"),new TypedValue(1040,.8),
                        new TypedValue(1040,.64),new TypedValue(1070,(short)7)))alt.XData=x;
                    var custom=TangentLeaderText.Formatter(tx,alt.ObjectId);
                    Check(custom("(70/120)厚600X150").Contains(@"\H0.8x;\W0.8;600X150")&&
                        custom("%%c12^2").Contains(@"\Ftssdeng.shx;")&&Commands.MaterialContents(m,2,custom).Contains(@"}\P{"),
                        "custom Tianzheng ratios and material paragraphs");
                    foreach(int kind in new[]{0,1,2,3}){
                        var defaults=new IndexData{Kind=kind};
                        IndexSymbol.ResolveStyles(db,tx,defaults,true);
                        Check(defaults.IndexStyle==alt.Name&&defaults.NoteStyle==style.Name,"Tianzheng index choice "+kind);
                    }
                    using(var f=SettingsForm.Drawing(cfg,2,(scale,precision)=>{})){
                        f.Opacity=0;
                        f.LoadTextStyles(cfg,style.Name,new System.Collections.Generic.Dictionary<string,string>{
                            {style.Name,style.FileName},{alt.Name,alt.FileName}});
                        f.Show();f.PerformLayout();
                        using(var bmp=new System.Drawing.Bitmap(f.Width,f.Height)){
                            f.DrawToBitmap(bmp,new System.Drawing.Rectangle(0,0,f.Width,f.Height));
                            bmp.Save("index-settings.png");
                        }
                        ((Forms.ComboBox)f.Controls.Find("IndexTextStyle",true).Single()).SelectedItem=style.Name;
                        ((Forms.Button)f.Controls.Find("NavLabels",true).Single()).PerformClick();
                        ((Forms.NumericUpDown)f.Controls.Find("IndexSheetRatio",true).Single()).Value=65;
                        ((Forms.NumericUpDown)f.Controls.Find("IndexScaleHeight",true).Single()).Value=4.25m;
                        ((Forms.CheckBox)f.Controls.Find("IndexSheetOverflow",true).Single()).Checked=true;
                        f.AcceptButton.PerformClick();
                    }
                    Drawing.SaveSettings(db,tx,cfg);
                    var customIndex=new IndexData{Kind=1};
                    IndexSymbol.ResolveStyles(db,tx,customIndex,true);
                    var edited=new IndexData{Kind=1,Height=4.7,IndexStyle=alt.Name};
                    IndexSymbol.ResolveStyles(db,tx,edited);
                    Check(customIndex.IndexStyle==style.Name&&customIndex.Height==4.25&&customIndex.SheetOverflow&&
                        customIndex.SheetRatio==.65&&edited.IndexStyle==alt.Name&&edited.Height==4.7,"index defaults and overrides");
                    alt.XScale=.7;
                    Check(TangentLeaderText.Formatter(tx,alt.ObjectId)==null,"manual width not compressed twice");
                    var t3=new TextStyleTableRecord{Name="_TCH_DIM_T3",FileName="simplex.shx",BigFontFileName="gbcbig.shx",XScale=.6/.85};
                    table.Add(t3);tx.AddNewlyCreatedDBObject(t3,true);
                    var chosen=new IndexData{NoteStyle=IndexSymbol.DimensionStyle,IndexStyle=t3.Name,
                        Number="2",Sheet="LD-1",Upper="指定旧样式",Path=new double[]{0,0,0,10,40,10}};
                    IndexSymbol.ResolveStyles(db,tx,chosen);
                    Check(!table.Has(chosen.NoteStyle),"no unused legacy styles");
                    IndexSymbol.Put(db,tx,chosen,new Point3d(30,10,0));
                    Check(chosen.NoteStyle==IndexSymbol.DimensionStyle&&chosen.IndexStyle==t3.Name&&
                        TangentLeaderText.Formatter(tx,t3.ObjectId)==null&&TangentLeaderText.Formatter(tx,table[chosen.NoteStyle])==null,
                        "explicit styles and converted T3 unchanged");
                    tx.Commit();
                }
                row.File=Path.GetFullPath("font.pdf");
                SheetPrinter.Plot(doc,row,plan,SheetPrinter.Match(row,SheetPrinter.Media(plan.Device,true)),row.File);
                Check(File.Exists(row.File),"font PDF");
                Log("Done");
            }catch(System.Exception ex){Log(ex.ToString());}
        }

        static void CheckTextStyles(Database db)
        {
            const string dim="_TCH_DIM",label="_TCH_LABEL";
            using(var tx=db.TransactionManager.StartTransaction()){
                Check(TangentTextStyles.Names.All(n=>TangentTextStyles.Inspect(db,tx,n).Missing),"style inspection and dialogs are read-only");
                var id=TangentTextStyles.Ensure(db,tx,dim);
                var style=(TextStyleTableRecord)tx.GetObject(id,OpenMode.ForWrite);
                Check(TangentTextStyles.Inspect(db,tx,label).Missing && !TangentTextStyles.Inspect(db,tx,dim).NeedsChange,
                    "create only required dimension style");
                style.FileName="txt.shx";style.XScale=.78;
                using(var x=new ResultBuffer(new TypedValue(1001,"_TCH"),new TypedValue(1040,.4)))style.XData=x;
                Check(TangentTextStyles.Ensure(db,tx,dim)==id && style.XScale==.78,"preserve same-name user overrides");
                var rows=TangentTextStyles.Names.Select(n=>TangentTextStyles.Inspect(db,tx,n)).ToArray();
                using(var f=new TextStyleRepairForm(rows){Opacity=0}){
                    f.Show();f.PerformLayout();
                    using(var bmp=new System.Drawing.Bitmap(f.Width,f.Height)){
                        f.DrawToBitmap(bmp,new System.Drawing.Rectangle(0,0,f.Width,f.Height));
                        bmp.Save("style-repair.png");
                    }
                    Check(f.Selected.Count()==2 && rows[0].Problem.Contains("天正参数"),"style repair differences");
                }
                Check(TangentTextStyles.Ensure(db,tx,dim,true)==id && !TangentTextStyles.Inspect(db,tx,dim).NeedsChange &&
                    TangentTextStyles.Inspect(db,tx,label).Missing,"repair in place and preserve unselected style");
                tx.Abort();
            }
            using(var tx=db.TransactionManager.StartTransaction())
                Check(TangentTextStyles.Names.All(n=>TangentTextStyles.Inspect(db,tx,n).Missing),"style rollback");
            var path=Path.GetFullPath("styles-test.dwg");
            using(var tmp=new Database(true,true)){
                using(var tx=tmp.TransactionManager.StartOpenCloseTransaction()){
                    foreach(var name in TangentTextStyles.Names)TangentTextStyles.Ensure(tmp,tx,name);
                    tx.Commit();
                }
                tmp.SaveAs(path,DwgVersion.Current);
            }
            using(var tmp=new Database(false,true)){
                tmp.ReadDwgFile(path,FileOpenMode.OpenForReadAndAllShare,true,"");
                using(var tx=tmp.TransactionManager.StartTransaction())
                    Check(TangentTextStyles.Names.All(n=>!TangentTextStyles.Inspect(tmp,tx,n).NeedsChange),"TCH styles survive DWG reopen");
            }
        }

        static void CheckDates()
        {
            var file=Path.GetFullPath("日期测试.dwg");
            using(var db=new Database(true,true)){
                using(var tx=db.TransactionManager.StartTransaction()){
                    var space=Drawing.Model(db,tx);space.UpgradeOpen();
                    void Append(Entity e){space.AppendEntity(e);tx.AddNewlyCreatedDBObject(e,true);}
                    var table=(BlockTable)tx.GetObject(db.BlockTableId,OpenMode.ForWrite);
                    var b=new BlockTableRecord{Name="FRAME_DATE"};
                    table.Add(b);tx.AddNewlyCreatedDBObject(b,true);
                    for(int i=0;i<3;i++){
                        double x=i*700;
                        var pl=new Polyline();
                        foreach(var pt in new[]{new Point2d(x,0),new Point2d(x+594,0),new Point2d(x+594,420),new Point2d(x,420)})
                            pl.AddVertexAt(pl.NumberOfVertices,pt,0,0,0);
                        pl.Closed=true;Append(pl);
                        Append(new DBText{Height=4,Position=new Point3d(x+500,18,0),TextString="LT-"+(i+1)+".1"});
                        Append(new DBText{Height=4,Position=new Point3d(x+500,28,0),TextString="种植平面图"});
                        Append(new DBText{Height=4,Position=new Point3d(x+500,34,0),TextString="1:1"});
                        var pos=new Point3d(x+500,40,0);
                        if(i==0)Append(new DBText{Height=4,Position=pos,TextString="出图日期：2026.06.25"});
                        if(i==1)Append(new MText{TextHeight=4,Location=pos,Contents="2026年6月25日"});
                        if(i==2){
                            var block=new BlockReference(pos,b.ObjectId);Append(block);
                            var attr=new AttributeReference{Tag="DATE",Height=4,Position=pos,TextString="2026/06/25"};
                            block.AttributeCollection.AppendAttribute(attr);tx.AddNewlyCreatedDBObject(attr,true);
                        }
                    }
                    tx.Commit();
                }
                db.SaveAs(file,DwgVersion.Current);
            }
            var scan=SheetLibrary.Scan(file);
            foreach(var page in scan)Log("date "+page.Label+" "+page.Evidence+" "+page.IssueDate?.Original+" "+page.IssueDate?.Shared+" "+page.IssueDate?.Problem);
            var pages=scan.Where(p=>p.HasFrame).OrderBy(p=>p.Number).ToArray();
            Check(pages.Length==3&&pages.All(p=>p.IssueDate!=null&&!p.IssueDate.Shared),"independent text, MText and attribute dates");
            var target=new DateTime(2027,2,9);
            var result=SheetDate.Save(pages.Skip(1),target,false);
            Check(result.Count==2&&result.Values.All(s=>s=="已保存"),"write two selected frames");
            var changed=SheetLibrary.Scan(file).Where(p=>p.HasFrame).OrderBy(p=>p.Number).ToArray();
            Log("updated "+string.Join(" | ",changed.Select(p=>p.IssueDate?.Original)));
            Check(changed.Select(p=>p.IssueDate.Original).SequenceEqual(new[]{"2026.06.25","2027年2月9日","2027/02/09"}),"date format and unselected frame preserved");
            Check(SheetDate.Save(pages.Take(1),target,false).Values.Single().StartsWith("失败"),"reject stale date");
        }
        [CommandMethod("LS_SHEET_TEST")]
        public void Test()
        {
            try{
                Log("Start");
                CheckDates();
                CheckIndex();
                foreach(var f in new[]{"site.dwg","symbol.dwg"})
                using(var sample=new Database(false,true))
                {
                    sample.ReadDwgFile(Path.GetFullPath(f),FileOpenMode.OpenForReadAndAllShare,false,null);
                    sample.CloseInput(true);
                    var pages=SheetScan.Read(sample,f);
                    if(f=="site.dwg"){
                        Check(pages.Count(x=>x.Space=="布局1"&&x.Number.StartsWith("LS-"))==11,"11 title strips");
                        Check(pages.First(x=>x.Number=="LS-2.1").Details.Count==2,"two matched details");
                    }else Check(pages.All(x=>!x.Valid),"index outlines excluded");
                    foreach(var p in pages.Take(15))Log(p.Space+" "+p.Frame+" "+p.Label+" "+p.Scale+" "+p.Dimensions+" "+p.Warning+" "+p.Evidence+" "+string.Join(",",p.Details.Take(3).Select(d=>d.Label(p.Number))));
                    Log("total "+pages.Count);
                }
                var doc=Application.DocumentManager.MdiActiveDocument;var db=doc.Database;
                using(var tx=db.TransactionManager.StartTransaction()){
                    foreach(int k in Enumerable.Range(0,4)){
                        var v=new IndexData{Kind=k,Number="2",Sheet="LT-3.1",Upper="庭院门平面图",Scale="1:20",Shape=2,
                            IndexStyle=k==0?IndexSymbol.LabelStyle:"",NoteStyle=k==0?IndexSymbol.DimensionStyle:"",
                            Path=new double[]{0,0,20,21,30,40,75,40}};
                        var b=IndexSymbol.Put(db,tx,v,new Point3d(18,35+k*50,0));
                        var saved=SheetRecords.Read<IndexData>(b,tx,SheetRecords.Index);
                        saved.Number="3";IndexSymbol.Put(db,tx,saved,b.Position,b);
                        Check(SheetRecords.Read<IndexData>(b,tx,SheetRecords.Index).Number=="3"&&b.GeometricExtents.MaxPoint.X>18,"symbol "+k);
                    }
                    var guides=new IndexSymbol.Guides(doc.Editor,db,tx,ObjectId.Null);
                    var target=new Point3d(88,75,0);
                    Check(guides.Bends.Contains(new Point3d(48,75,0))&&guides.Ends.Contains(target)&&!guides.Ends.Contains(new Point3d(93,75,0)),"index alignment targets near edge");
                    var lead=new IndexData{Kind=0,Shape=0,Unit=2,Path=new double[]{0,0,50,5,70,5}};
                    var endJig=new IndexSymbol.LeaderJig(db,tx,lead,Matrix3d.Identity,2,guides,20);
                    var snap=endJig.Update(new Point3d(88+guides.Pixel,12,0),false);
                    Check(endJig.Valid&&snap.Target==target&&snap.Start==new Point3d(88,5,0)&&lead.Point(2)==new Point3d(98,5,0),"placement guides join edges of unequal rings");
                    var centerJig=new IndexSymbol.LeaderJig(db,tx,lead,Matrix3d.Identity,3,guides);
                    snap=centerJig.Update(new Point3d(98,22,0),false);
                    Check(centerJig.Valid&&snap.Target==target&&snap.Start==new Point3d(88,22,0)&&lead.Point(1).Y==22,"moving centre guides from leader endpoint");
                    lead.SetPath(new[]{Point3d.Origin,new Point3d(120,5,0),new Point3d(82,5,0)});
                    var leftJig=new IndexSymbol.LeaderJig(db,tx,lead,Matrix3d.Identity,2,guides);
                    snap=leftJig.Update(new Point3d(88,17,0),false);
                    Check(leftJig.Valid&&snap.Target==target&&snap.Start==new Point3d(88,5,0)&&lead.Point(2)==new Point3d(78,5,0),"left leader guides from right edge");
                    var data=new DirectoryData{Limit=4};
                    for(int i=0;i<7;i++)data.Rows.Add(new DirectoryRow{Section=i<5?"总图部分":"详图部分",Values=new[]{"LP-1."+i,"景观总平面图","A1+1/4","1:150"}});
                    var tables=SheetDirectory.Put(db,tx,data,new Point3d(115,245,0));
                    Check(tables.Count==2&&tables[0].Rows.Count==7&&tables[1].Rows.Count==7,"chapter pagination");
                    data.Limit=0;
                    tables=SheetDirectory.Put(db,tx,data,tables[0].Position,tables[1]);
                    Check(tables.Count==1&&tables[0].Rows.Count==11&&SheetRecords.Read<DirectoryData>(tables[0],tx,SheetRecords.Directory).Rows.Count==7,"table update");
                    tx.Commit();
                }
                var plan=new PrintPlan();var media=SheetPrinter.Media(plan.Device,true);
                var builtIn=LandscapePlotter.Load();
                Log("LandscapeCad PDF "+builtIn.Count+" "+string.Join(",",builtIn.Where(m=>m.Name.StartsWith("LS_")).Take(3).Select(m=>m.Name+" "+m.W+"x"+m.H)));
                Check(builtIn.Count(m=>m.Name.StartsWith("LS_")&&m.Loss<.01)==85,"85 full bleed LandscapeCad PDF sizes");
                var plotter=new PrintPlan{Device=LandscapePlotter.Device};
                foreach(bool portrait in new[]{true,false}){
                    var large=new SheetPage{File=doc.Name,Space=LayoutManager.Current.CurrentLayout,Model=true,Frame="test",Number="LS-3",W=portrait?594:1051.25,H=portrait?1051.25:594};
                    large.Size(1);
                    var largeRow=new PrintPage{Page=large};
                    var match=SheetPrinter.Match(largeRow,builtIn);
                    SheetPrinter.Plot(doc,largeRow,plotter,match,Path.GetFullPath("extended-"+portrait+".pdf"));
                    Check(match.Name=="LS_A1+0.25","extended A1+1/4 "+portrait);
                }
                Log($"media {media.Count}");
                var batch=new System.Collections.Generic.List<PrintPage>();
                foreach(int w in new[]{420,594}){
                    var page=new SheetPage{File=doc.Name,Space=LayoutManager.Current.CurrentLayout,Model=true,Title=w==420?"庭院门平面图":"庭院门立面图",Number=w==420?"LT-3.1":"LT-3.2",W=w,H=w==420?297:420};
                    page.Size(1);var row=new PrintPage{Page=page,File=Path.GetFullPath("sheet"+w+".pdf")};
                    var m=SheetPrinter.Match(row,media);Log(m.Name+" "+m.PrintableW+" "+m.PrintableH);
                    SheetPrinter.Plot(doc,row,plan,m,row.File);
                    Check(File.Exists(row.File),"PDF "+w);batch.Add(row);
                }
                SheetPrinter.Merge(batch,Path.GetFullPath("demo.pdf"));
                Check(File.Exists("demo.pdf"),"merge");
                using(var tx=db.TransactionManager.StartTransaction()){
                    var block=IndexSymbol.Put(db,tx,new IndexData{Kind=1,Sheet="LS-7",Number="9",Path=new double[]{0,0}},new Point3d(470,150,0));
                    tx.Commit();
                }
                db.SaveAs(Path.GetFullPath("symbols-and-directory.dwg"),DwgVersion.Current);
                using(var after=new Database(false,true)){
                    after.ReadDwgFile(Path.GetFullPath("symbols-and-directory.dwg"),FileOpenMode.OpenForReadAndAllShare,false,null);
                    using(var tr=after.TransactionManager.StartOpenCloseTransaction()){
                        var ents=Drawing.Model(after,tr).Cast<ObjectId>().Select(id=>tr.GetObject(id,OpenMode.ForRead) as Entity).ToList();
                        Check(ents.OfType<BlockReference>().Count(b=>SheetRecords.Read<IndexData>(b,tr,SheetRecords.Index)!=null)==5,"symbol persistence");
                        Check(ents.OfType<Table>().Any(t=>SheetRecords.Read<DirectoryData>(t,tr,SheetRecords.Directory)?.Rows.Count==7),"directory persistence");
                    }
                }
                void Capture(System.Windows.Forms.Form f,string name){
                    using(f)using(var bitmap=new System.Drawing.Bitmap(f.Width,f.Height)){
                        f.Opacity=0;f.ShowInTaskbar=false;f.Show();f.PerformLayout();f.Refresh();
                        f.DrawToBitmap(bitmap,new System.Drawing.Rectangle(0,0,f.Width,f.Height));bitmap.Save(name+".png");
                    }
                    Log("PASS "+name);
                }
                var config=new DirectoryData();
                config.Rows.Add(new DirectoryRow{Section="总图部分",Values=new[]{"LP-1.1","景观总平面图","A1+1/4","1:150"}});
                Capture(new DirectoryEditor(config),"directory");
                Capture(new IndexDialog(doc,new IndexData{Kind=0,Shape=4,Sheet="LP-1.1",Number="1",Upper="示范区景观总平面图"},null,false),"index-place");
                var raw=new IndexData{Kind=0,Shape=3,Sheet="LP-1.1",Number="1",Upper="前后"};
                using(var editor=new IndexDialog(doc,raw,null,true){Opacity=0}){
                    editor.Show();
                    var controls=editor.Controls.Cast<Forms.Control>().SelectMany(row=>row.Controls.Cast<Forms.Control>()).ToList();
                    var field=controls.OfType<Forms.ComboBox>().Single(c=>c.Text=="前后");
                    field.Focus();field.Select(1,0);
                    foreach(var key in controls.OfType<Forms.Button>().Where(b=>b.AccessibleName!=null))key.PerformClick();
                    editor.Read();
                    Log("editor input "+raw.Upper+" shape "+raw.Shape);
                    Check(raw.Upper=="前"+string.Concat(LeaderSymbols.Codes)+"后"&&raw.Shape==3,"insert preset codes at caret and preserve legacy polygons");
                }
                using(var styles=new Forms.ComboBox())
                using(var apply=new Forms.CheckBox()){
                    styles.Items.AddRange(new[]{"沿用图纸样式","测试.ctb"});
                    SheetPrinter.SaveStyle("prefs",new PrintPlan{Style="测试.ctb",Styles=true});
                    SheetPrinter.RestoreStyle("prefs",styles,apply);
                    Check(styles.SelectedIndex==1&&apply.Checked,"remember print style");
                    SheetPrinter.SaveStyle("prefs",new PrintPlan{Style="removed.stb",Styles=false});
                    SheetPrinter.RestoreStyle("prefs",styles,apply);
                    Check(styles.SelectedIndex==0&&!apply.Checked,"missing print style falls back to drawing");
                }
                for(int i=0;i<4;i++)Capture(new IndexDialog(doc,new IndexData{Kind=i,Sheet="LT-3.1",Number="2",Upper="庭院门平面图",Scale="1:20"},null,true),"index"+i);
                SheetLibrary.Transfer=batch.Select(r=>r.Page).ToList();
                using(var print=new PrintDialogForm{Opacity=0,ShowInTaskbar=false}){
                    print.Show();print.PerformLayout();Forms.Application.DoEvents();
                    System.Collections.Generic.IEnumerable<Forms.Control> Controls(Forms.Control root){
                        foreach(Forms.Control c in root.Controls){
                            yield return c;
                            foreach(var child in Controls(c))yield return child;
                        }
                    }
                    var ui=Controls(print).ToArray();
                    var grid=ui.OfType<Forms.DataGridView>().Single();
                    void ClickGrid(int x,int y){
                        foreach(var name in new[]{"OnMouseDown","OnMouseUp"})
                            grid.GetType().GetMethod(name,System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance)
                                .Invoke(grid,new object[]{new Forms.MouseEventArgs(Forms.MouseButtons.Left,1,x,y,0)});
                    }
                    void Choose(int col,int row,string value){
                        var area=grid.GetCellDisplayRectangle(col,row,true);
                        ClickGrid(area.Left+area.Width/2,area.Top+area.Height/2);
                        var combo=(Forms.ComboBox)grid.EditingControl;
                        Check(combo!=null&&combo.DroppedDown&&combo.Items.Contains(value),"click opens "+grid.Columns[col].HeaderText);
                        combo.SelectedItem=value;
                        typeof(Forms.ComboBox).GetMethod("OnSelectionChangeCommitted",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance)
                            .Invoke(combo,new object[]{EventArgs.Empty});
                        combo.DroppedDown=false;
                        Forms.Application.DoEvents();
                        Check(!grid.IsCurrentCellInEditMode,"dropdown closes and commits without another click");
                    }
                    var origin=ui.OfType<Forms.GroupBox>().Single(g=>g.Text=="图纸来源");
                    Check(origin.Controls.OfType<Forms.Button>().Count()==3&&origin.Controls.OfType<Forms.Button>().Select(b=>b.Width).Distinct().Count()==1,"three equal source buttons");
                    var quality=ui.OfType<Forms.ComboBox>().Single(c=>c.Items.Contains("中"));
                    var devices=ui.OfType<Forms.ComboBox>().Single(c=>c.Items.Contains("DWG To PDF.pc3"));
                    var combine=ui.OfType<Forms.ComboBox>().Single(c=>c.Items.Contains("整项合并"));
                    Check(quality.Text=="中"&&print.Plan.Quality==PlotQuality.Medium,"default medium output quality");
                    Check(quality.Top==combine.Top&&quality.Right<combine.Left&&combine.Text=="图纸单独PDF"&&!ui.Any(c=>c.Text=="书签")
                        &&!ui.Any(c=>c.Text.StartsWith("批量样式")||c.Text.Contains("子文件夹分类")||c.Text.Contains("Ctrl / Shift")),"compact result settings and no per-selection toolbar");
                    Check(new[]{5,9}.All(c=>((Forms.DataGridViewComboBoxColumn)grid.Columns[c]).DisplayStyle==Forms.DataGridViewComboBoxDisplayStyle.Nothing),"no idle dropdown glyphs");
                    Check(grid.Columns[9].HeaderText=="打印样式"&&grid.Columns[9] is Forms.DataGridViewComboBoxColumn,"editable print style column");
                    Check(grid.Columns.Count==10&&!grid.Columns.Cast<Forms.DataGridViewColumn>().Any(c=>c.HeaderText=="方向"),"no orientation column");
                    var initialDevice=devices.Text;
                    Check(initialDevice==LandscapePlotter.Device,"batch defaults to LandscapeCad PDF");
                    devices.SelectedItem="DWG To PDF.pc3";
                    var originalMedia=print.Media;
                    string originalPath=Autodesk.AutoCAD.PlottingServices.PlotConfigManager.Devices.Cast<Autodesk.AutoCAD.PlottingServices.PlotConfigInfo>()
                        .First(pc=>pc.DeviceName==devices.Text).FullPath;
                    var unchanged=File.ReadAllBytes(originalPath);
                    foreach(var level in new[]{PlotQuality.Low,PlotQuality.Medium,PlotQuality.High,PlotQuality.Device}){
                        quality.SelectedIndex=(int)level;
                        print.PrepareJob();
                        Check(print.Plan.Device=="DWG To PDF.pc3"&&print.Plan.Quality==level&&print.Media==originalMedia,"unchanged selected device and media "+level);
                        string profilePath;
                        using(var profile=new PlotQualityProfile(print.Plan)){
                            profilePath=profile.Configuration;
                            var first=print.Items.First();
                            Check(level==PlotQuality.Device?profilePath==devices.Text:File.Exists(profilePath)&&profilePath!=originalPath,"uses own device settings "+level);
                            SheetPrinter.Plot(doc,first,print.Plan,SheetPrinter.Match(first,print.Media),Path.GetFullPath("quality-"+level+".pdf"),profile);
                        }
                        Check((profilePath==devices.Text||!File.Exists(profilePath))&&File.ReadAllBytes(originalPath).SequenceEqual(unchanged),"PC3 unchanged and temporary settings removed "+level);
                    }
                    quality.SelectedItem="高";devices.SelectedItem=initialDevice;
                    Check(quality.Text=="高","device selection preserves quality");
                    quality.SelectedItem="中";
                    print.PrepareJob();
                    Check(print.Plan.Location==PdfLocation.Source&&print.Plan.Destination(print.Items[0])==Path.GetDirectoryName(doc.Name),"default source PDF folder");
                    ui.OfType<Forms.RadioButton>().Single(b=>b.Text.EndsWith(@"\PDF")).Checked=true;
                    print.PrepareJob();
                    Check(print.Plan.Destination(print.Items[1])==Path.Combine(Path.GetDirectoryName(doc.Name),"PDF"),"source PDF subfolder");
                    ui.OfType<Forms.RadioButton>().Single(b=>b.Text=="指定文件夹").Checked=true;
                    var customFolder=Path.GetFullPath("custom output");
                    ui.OfType<Forms.TextBox>().Single(c=>c.Visible&&c.Enabled).Text=customFolder;
                    print.PrepareJob();
                    Check(print.Plan.Destination(print.Items[0])==customFolder,"custom PDF destination");
                    ui.OfType<Forms.RadioButton>().Single(b=>b.Text=="源打印文件路径").Checked=true;
                    var column=(Forms.DataGridViewComboBoxColumn)grid.Columns[9];
                    var style=column.Items.Cast<string>().First(x=>x.EndsWith(".ctb",StringComparison.OrdinalIgnoreCase)&&x.ToLowerInvariant().Contains("monochrome"));
                    grid.SelectAll();Choose(9,1,style);
                    print.PrepareJob();
                    Check(print.Items.All(p=>p.EffectiveStyle(print.Plan)==style),"apply style to highlighted rows");
                    Check(grid.SelectedRows.Count==2,"keep highlighted rows after editing style");
                    grid.Rows[0].Cells[9].Value="选定样式";
                    Choose(9,1,style);
                    Check(print.Items.All(p=>p.Style==style),"reselect same value to align other rows");
                    Choose(5,0,"A4");print.PrepareJob();
                    Check(print.Items.All(p=>p.Fit&&p.PaperOverride=="A4"),"apply paper to highlighted rows");
                    Choose(5,1,"A2 自动");print.PrepareJob();
                    Check(print.Items.All(p=>!p.Fit)&&print.Items[0].OutputPage.Paper=="A3"&&print.Items[1].OutputPage.Paper=="A2","group restores each detected paper");
                    ClickGrid(20,grid.ClientSize.Height-12);
                    print.PrepareJob();
                    Check(grid.SelectedRows.Count==0&&print.Items.Count==2,"blank click clears highlighting without clearing checks");
                    Choose(9,1,"选定样式");
                    var standard=ui.OfType<Forms.ComboBox>().Single(c=>c.Items[0].ToString()=="沿用图纸样式");
                    standard.SelectedItem=style;
                    print.PrepareJob();
                    Check(print.Items[1].Style==""&&print.Items[1].EffectiveStyle(print.Plan)==style,"selected style follows left pane");
                    standard.SelectedIndex=0;
                    print.PrepareJob();
                    Check(print.Items[0].EffectiveStyle(print.Plan)==style&&print.Items[1].EffectiveStyle(print.Plan)=="","per-sheet style independent of default");
                    Check(!ui.OfType<Forms.PictureBox>().Any()&&!ui.Any(c=>c.Text=="工程已选"),"removed preview and redundant project button");
                    Check(print.Items[0].Name=="LT-3.1_庭院门平面图_A3","default file name");
                    print.SetFormat(new PrintName{Pattern="$(序号)_$(图号)_$(图名)_$(图幅)",Start=7});
                    print.PrepareJob();
                    Check(print.Items[1].Name=="8_LT-3.2_庭院门立面图_A2","custom start and name applied to plot jobs");
                    grid.Rows[0].Cells[0].Value=false;print.PrepareJob();
                    Check(print.Items.Single().Name.StartsWith("7_LT-3.2_"),"checked page sequence");
                    grid.Rows[0].Cells[0].Value=true;
                    print.SetFormat(new PrintName());print.Refresh();
                    using(var bitmap=new System.Drawing.Bitmap(print.Width,print.Height)){
                        print.DrawToBitmap(bitmap,new System.Drawing.Rectangle(0,0,print.Width,print.Height));bitmap.Save("plot.png");
                    }
                    var formatDialog=new PrintNameDialog(new PrintName(),batch.First().Page);
                    Check(formatDialog.BackColor==System.Drawing.Color.FromArgb(240,240,240),"gray file name settings");
                    Capture(formatDialog,"name-format");
                    print.Size=print.MinimumSize;print.PerformLayout();print.Refresh();
                    using(var bitmap=new System.Drawing.Bitmap(print.Width,print.Height)){
                        print.DrawToBitmap(bitmap,new System.Drawing.Rectangle(0,0,print.Width,print.Height));bitmap.Save("plot-min.png");
                    }
                    var side=ui.OfType<Forms.Panel>().Single(c=>c.Dock==Forms.DockStyle.Left&&c.Width>300);
                    foreach(Forms.Control c in side.Controls)
                        if(!side.ClientRectangle.Contains(c.Bounds))Log("overflow "+c.Text+" "+c.Bounds+" in "+side.ClientRectangle);
                    Check(!side.AutoScroll&&side.Controls.Cast<Forms.Control>().All(c=>side.ClientRectangle.Contains(c.Bounds))
                        &&grid.ScrollBars==Forms.ScrollBars.Vertical,"settings fit minimum size with vertical grid scroll only");
                    Check(!ui.Any(c=>c.Text=="所选行纸张"||c.Text=="示例"||c.Text=="统一样式")
                        &&ui.Any(c=>c is Forms.Button&&c.AccessibleName=="名称格式设置"),"compact settings and direct name button");
                    var editStyle=ui.OfType<Forms.Button>().Single(c=>c.AccessibleName=="编辑打印样式");
                    Check(editStyle.Text.Length==0&&editStyle.Image!=null&&editStyle.Image.Width>=18&&
                        editStyle.Image.Width<editStyle.Height&&editStyle.Image.Width==editStyle.Image.Height,"print style edit icon without caption");
                    Log("style editor "+PlotStyleEditor.Executable);
                    var styleFolder=PlotStyleEditor.StyleFolder();
                    Log("style folder "+styleFolder);
                    Check(File.Exists(PlotStyleEditor.Executable)&&File.Exists(PlotStyleEditor.Resolve(style,styleFolder)),"AutoCAD style editor and CTB resolved");
                    var margins=ui.OfType<Forms.ComboBox>().Single(c=>c.Items.Contains("-10"));
                    Check(margins.Text=="0"&&margins.Items.Cast<string>().SequenceEqual(Enumerable.Range(-10,21).Reverse().Select(i=>i.ToString())),"signed border presets");
                    var paperCell=(Forms.DataGridViewComboBoxCell)grid.Rows[0].Cells[5];
                    grid.CurrentCell=paperCell;
                    Check(grid.BeginEdit(true)&&grid.EditingControl is Forms.ComboBox,"in-place paper selector");
                    ((Forms.ComboBox)grid.EditingControl).SelectedItem="A2";print.PrepareJob();
                    var chosen=print.Items[0];
                    Check(chosen.Fit&&chosen.Name.EndsWith("_A2")&&chosen.Page.Paper=="A3"&&!print.Items[1].Fit,"independent paper override with output name");
                    var unknown=new PrintPage{Page=new SheetPage{W=420,H=297},Fit=true,Media=chosen.Media};
                    Check(SheetPrinter.Match(unknown,print.Media).Scale(unknown,0)>1.4,"manual paper for undetermined source size");
                    foreach(int margin in new[]{10,-10}){
                        margins.SelectedItem=margin.ToString();print.PrepareJob();
                        var target=SheetPrinter.Match(chosen,print.Media,print.Plan.MarginMm);
                        string path=Path.GetFullPath("margin"+margin+".pdf");
                        SheetPrinter.Plot(doc,chosen,print.Plan,target,path);
                        Check(print.Plan.MarginMm==margin&&target.Label=="A2"&&File.Exists(path)
                            &&(target.Scale(chosen,0)-target.Scale(chosen,margin))*margin>0,"paper override PDF margin "+margin);
                    }
                    paperCell.Value=paperCell.Items[0];margins.SelectedItem="0";print.PrepareJob();
                    Check(!chosen.Fit&&chosen.Media==""&&chosen.Name.EndsWith("_A3"),"restore detected paper");
                    grid.Rows[0].Cells[7].Value="手工名称.pdf";print.PrepareJob();
                    Check(print.Items[0].Name=="手工名称","manual name keeps one extension");
                    grid.Rows[0].Cells[7].Value="";print.PrepareJob();
                    Check(print.Items[0].Name=="LT-3.1_庭院门平面图_A3","clear manual name restores pattern");
                    var merge=ui.OfType<Forms.ComboBox>().Single(c=>c.Items.Contains("整项合并"));
                    merge.SelectedIndex=3;
                    print.SetFormat(new PrintName{Pattern="合并_$(序号)_$(图号)",Start=3});
                    print.PrepareJob();
                    Check(print.Items.All(p=>p.BundleName=="合并_3_LT-3.1"),"merged name from first checked page");
                    print.Plan.Folder=Path.GetFullPath("合并命名测试");
                    SheetPrinter.Run(print.Items,print.Plan,print.Media,s=>true);
                    Check(print.Items.All(p=>p.Outcome==PrintOutcome.Success)&&File.Exists(Path.Combine(print.Plan.Folder,"合并_3_LT-3.1.pdf")),"formatted bundle PDF on disk");
                    using(var pdf=PdfSharp.Pdf.IO.PdfReader.Open(print.Items[0].File,PdfSharp.Pdf.IO.PdfDocumentOpenMode.Modify))
                        Check(pdf.Outlines.Count==2&&pdf.Outlines[0].Title.Contains("LT-3.1")&&pdf.Outlines[1].Title.Contains("LT-3.2"),"automatic PDF bookmarks in page order");
                    var example=new SheetPage{Number="XZ",Paper="A1+1/4"};
                    PrintName.ReadField(example,"项目编号","P001");
                    PrintName.ReadField(example,"","项目名称：总图");
                    var naming=new PrintName{Pattern="$(项目编号)_$(项目名称)_$(图幅)"};
                    Check(naming.Format(example,1,1)=="P001_总图_A1+1⁄4","read title block fields and safe fraction");
                    naming.PaperMode=1;Check(naming.Paper(example.Paper)=="A1+0.25","decimal paper");
                    naming.PaperMode=2;Check(naming.Paper(example.Paper)=="1.25A1","decimal before paper");
                }

                var noDetail=new SheetPage{File=doc.Name,Frame="frame1",Number="LS-1",W=1051.25,H=594,Warning="缺图名、子图待配对"};
                noDetail.Size(1);
                var unnumberedFile=Path.GetFullPath("未编号图纸.dwg");
                using(var source=new Database(true,true)){
                    source.Insunits=UnitsValue.Millimeters;
                    using(var tx=source.TransactionManager.StartTransaction()){
                        var space=Drawing.Model(source,tx);space.UpgradeOpen();
                        void Append(Entity e){space.AppendEntity(e);tx.AddNewlyCreatedDBObject(e,true);}
                        foreach(int x in new[]{0,500}){
                            var frame=new Polyline();
                            foreach(var pt in new[]{new Point2d(x,0),new Point2d(x+420,0),new Point2d(x+420,297),new Point2d(x,297)})
                                frame.AddVertexAt(frame.NumberOfVertices,pt,0,0,0);
                            frame.Closed=true;Append(frame);
                            Append(new DBText{Height=4,Position=new Point3d(x+360,28,0),TextString="庭院门详图"});
                            Append(new DBText{Height=4,Position=new Point3d(x+360,18,0),TextString="1:1"});
                        }
                        tx.Commit();
                    }
                    source.SaveAs(unnumberedFile,DwgVersion.Current);
                }
                var unnumbered=SheetLibrary.Scan(unnumberedFile).Where(p=>p.HasFrame).ToList();
                Check(unnumbered.Count==2&&unnumbered.All(p=>p.Number==""&&p.Warning.Contains("缺图号")&&p.Paper=="A3"),
                    "unnumbered model frames recognized with advisory only");
                var blank=new SheetPage{File=doc.Name,Space=LayoutManager.Current.CurrentLayout,Frame="frame2",W=420,H=297};
                blank.Size(1);
                Check(new PrintName().Format(blank,1,1)==Path.GetFileNameWithoutExtension(doc.Name)+"_A3","DWG name fallback without number or title");
                var inferred=new SheetPage{File=doc.Name,Frame="@layout",Number="LS-0",W=420,H=297};
                inferred.Size(1);
                var unsupported=new SheetPage{File=doc.Name,Frame="frame3",Number="LS-2",W=435,H=319};
                unsupported.Size(1);
                var printable=new[]{noDetail,blank}.Concat(unnumbered).ToList();
                var inspectList=printable.Concat(new[]{inferred,unsupported}).ToList();
                LandscapePlotter.Inspect(inspectList);
                Check(printable.All(p=>p.PrintIssue=="")&&unsupported.PrintIssue.Contains("纸张"),"project device preflight");
                SheetLibrary.Transfer=inspectList;
                using(var checkDialog=new PrintDialogForm("submit-prefs"){Opacity=0,ShowInTaskbar=false}){
                    checkDialog.Show();checkDialog.PrepareJob();
                    Check(checkDialog.Items.Select(r=>r.Page).SequenceEqual(printable),"number optional for initial checks");
                    ActionButton(checkDialog,"清空勾选").PerformClick();
                    ActionButton(checkDialog,"全选可印").PerformClick();
                    checkDialog.PrepareJob();
                    Check(checkDialog.Items.Select(r=>r.Page).SequenceEqual(printable),"select all printable includes unnumbered frames only when paper matches");
                    ActionButton(checkDialog,"开始打印").PerformClick();
                    Check(checkDialog.DialogResult==Forms.DialogResult.OK&&File.Exists("submit-prefs/print-style.txt"),
                        "one click submits checked pages without a confirmation dialog");
                    var pdfJobs=checkDialog.Items.Where(r=>unnumbered.Contains(r.Page)).ToList();
                    var folder=Path.GetFullPath("unnumbered");
                    checkDialog.Plan.Location=PdfLocation.Custom;checkDialog.Plan.Folder=folder;
                    SheetPrinter.Run(pdfJobs,checkDialog.Plan,checkDialog.Media,i=>true);
                    foreach(var job in pdfJobs)Log(job.State);
                    Check(pdfJobs.All(r=>r.Outcome==PrintOutcome.Success&&File.Exists(r.File))&&
                        pdfJobs.Select(r=>Path.GetFileName(r.File)).SequenceEqual(new[]{"庭院门详图_A3.pdf","庭院门详图_A3 (2).pdf"}),
                        "two unnumbered PDFs with the same title saved separately");
                }
                SheetLibrary.Transfer=Enumerable.Repeat(batch[0].Page,40).ToList();
                using(var many=new PrintDialogForm{Opacity=0,ShowInTaskbar=false}){
                    many.Size=many.MinimumSize;many.Show();many.PerformLayout();Forms.Application.DoEvents();many.Refresh();
                    var table=many.Controls.OfType<Forms.GroupBox>().SelectMany(p=>p.Controls.OfType<Forms.DataGridView>()).Single();
                    using(var bitmap=new System.Drawing.Bitmap(many.Width,many.Height)){
                        many.DrawToBitmap(bitmap,new System.Drawing.Rectangle(0,0,many.Width,many.Height));bitmap.Save("plot-many.png");
                    }
                    var scroll=table.Controls.OfType<Forms.VScrollBar>().Single();
                    var lastColumn=table.GetColumnDisplayRectangle(8,false);
                    Log("scroll visible "+scroll.Visible+" "+scroll.Bounds+" last "+lastColumn+" grid "+table.ClientSize);
                    Check(scroll.Visible&&lastColumn.Right<=scroll.Left+1,
                        "40 sheets fit with visible preflight column and vertical scroll");
                }
                using(var source=new Database(true,true)){
                    using(var tx=source.TransactionManager.StartTransaction()){
                        var space=Drawing.Model(source,tx);space.UpgradeOpen();
                        void Append(Entity e){space.AppendEntity(e);tx.AddNewlyCreatedDBObject(e,true);}
                        var pl=new Polyline();
                        foreach(var pt in new[]{new Point2d(0,0),new Point2d(1051.25,0),new Point2d(1051.25,594),new Point2d(0,594)})
                            pl.AddVertexAt(pl.NumberOfVertices,pt,0,0,0);
                        pl.Closed=true;Append(pl);
                        for(int i=0;i<3;i++)Append(new DBText{Height=4,Position=new Point3d(970,18+10*i,0),TextString=new[]{"LT-3.1","庭院门详图","1:1"}[i]});
                        tx.Commit();
                    }
                    source.SaveAs(Path.GetFullPath("frame.dwg"),DwgVersion.Current);
                }
                using(var drawing=new Database(true,true)){
                    var xref=drawing.AttachXref(Path.GetFullPath("frame.dwg"),"A1_FRAME");
                    using(var tx=drawing.TransactionManager.StartTransaction()){
                        var space=Drawing.Model(drawing,tx);space.UpgradeOpen();
                        for(int i=0;i<2;i++){
                            var ins=new BlockReference(new Point3d(1400*i,0,0),xref);
                            space.AppendEntity(ins);tx.AddNewlyCreatedDBObject(ins,true);
                        }
                        tx.Commit();
                    }
                    drawing.SaveAs(Path.GetFullPath("host.dwg"),DwgVersion.Current);
                }
                foreach(var solo in SheetLibrary.Scan(Path.GetFullPath("frame.dwg")))Log("solo "+solo.Label+" "+solo.Paper+" "+solo.Evidence);
                var pages2=SheetLibrary.Scan(Path.GetFullPath("host.dwg"));
                foreach(var p in pages2)Log("xref "+p.Label+" "+p.Paper+" "+p.Warning+" "+p.Evidence);
                Check(pages2.Count(p=>p.Paper=="A1+1/4"&&p.Number=="LT-3.1")==2,"repeated xref and extended paper");
                // Exercise the full batch path, not just the active drawing plot engine.
                var closed=Path.GetFullPath("测试 植物图.dwg");
                File.Copy(Path.GetFullPath("site.dwg"),closed);
                var stamp=SheetLibrary.Stamp(closed);
                var jobs=SheetLibrary.Scan(closed).Where(p=>p.Number=="LS-4.1"||p.Number=="LS-2.1")
                    .Select(p=>new PrintPage{Page=p,Fit=true,Name=p.Number}).ToList();
                Check(jobs.Count==2&&SheetLibrary.Find(closed)==null,"closed DWG with two layout frames");
                var sourcePlan=new PrintPlan{Location=PdfLocation.SourcePdf,Folder=Path.GetFullPath("PDF")};
                var other=new PrintPage{Page=new SheetPage{File=Path.GetFullPath("other/source.dwg")}};
                Check(sourcePlan.Destination(other)==Path.GetFullPath("other/PDF"),"each DWG uses its own PDF folder");
                sourcePlan.Combine=3;
                Check(sourcePlan.Destination(other)==sourcePlan.Folder,"whole project uses first selected destination");
                sourcePlan.Combine=0;
                var outputRow=new PrintPage{Page=batch[0].Page,Name=new PrintName().Format(batch[0].Page,1,1),Style="monochrome.ctb"};
                SheetPrinter.Run(new System.Collections.Generic.List<PrintPage>{outputRow},sourcePlan,media,s=>true);
                Check(outputRow.Outcome==PrintOutcome.Success&&File.Exists(Path.Combine(sourcePlan.Folder,"LT-3.1_庭院门平面图_A3.pdf")),"print using pattern and local style into source PDF folder");
                var testPlan=new PrintPlan{Combine=3,Folder=Path.GetFullPath("批量 PDF"),Root=Path.GetDirectoryName(closed)};
                Directory.CreateDirectory(testPlan.Folder);
                var existing=Path.Combine(testPlan.Folder,"工程图纸.pdf");
                File.WriteAllText(existing,"old");
                var background=Application.GetSystemVariable("BACKGROUNDPLOT");
                int lastProgress=-1;
                testPlan.Device=LandscapePlotter.Device;
                int finished=0;
                SheetPrinter.Run(jobs,testPlan,builtIn,index=>{lastProgress=index;return true;},(i,step)=>{if(step==PlotStep.Done)finished++;});
                Check(finished==2,"two background page completions reported");
                Check(lastProgress==jobs.Count,"all pages processed before merge");
                foreach(var r in jobs)Log(r.State);
                Check(jobs.All(r=>r.State.StartsWith("成功"))&&Directory.GetFiles(testPlan.Folder,"*.pdf").Length==1,"closed drawing batch and merge");
                Check(SheetLibrary.Stamp(closed)==stamp&&File.ReadAllBytes(closed).SequenceEqual(File.ReadAllBytes("site.dwg"))&&
                    !File.Exists(Path.ChangeExtension(closed,"bak")),"unchanged source DWG");
                Check(SheetLibrary.Find(closed)==null&&Application.DocumentManager.MdiActiveDocument==doc,"desktop document preserved");
                Check(Equals(background,Application.GetSystemVariable("BACKGROUNDPLOT")),"plot setting restored");
                Check(jobs.All(r=>r.Outcome==PrintOutcome.Success&&File.Exists(r.File))&&jobs[0].File==jobs[1].File,
                    "two successful sheets in one PDF");
                var progressWindow=new PrintProgressDialog(batch);
                progressWindow.UpdatePage(1,PlotStep.Drawing);
                var section=progressWindow.Controls.OfType<Forms.Panel>().Single(c=>c.Dock==Forms.DockStyle.Fill);
                Check(!progressWindow.Controls.OfType<Forms.GroupBox>().Any(),"frameless progress content");
                Check(section.Controls.OfType<Forms.ProgressBar>().Select(b=>b.Value).OrderBy(x=>x).SequenceEqual(new[]{1,3})&&
                    section.Controls.OfType<Forms.Label>().Any(l=>l.Text.Contains("LT-3.2")),"progress shows page phase, current drawing and processed count");
                Capture(progressWindow,"print-progress");
                using(var stopped=new PrintProgressDialog(batch){Opacity=0,ShowInTaskbar=false}){
                    stopped.Show();
                    var stopButton=ActionButton(stopped,"取消打印");
                    stopButton.PerformClick();
                    Check(stopped.Stopping&&!stopButton.Enabled,"stop prevents subsequent pages");
                }
                using(var finishing=new PrintProgressDialog(batch)){
                    finishing.UpdatePage(batch.Count);
                    Check(!ActionButton(finishing,"取消打印").Enabled,"no late stop during PDF merge");
                }
                var complete=new PrintSummaryDialog(jobs,testPlan);
                Check(complete.BackColor==System.Drawing.SystemColors.Control&&complete.Controls.OfType<Forms.GroupBox>().Any()&&
                    ActionButton(complete,"查看报告").GetType()==typeof(Forms.Button),"native print result group and actions");
                Capture(complete,"print-success");
                Check(jobs[0].File==existing&&new FileInfo(existing).Length>100,"replace existing merged PDF");
                var singles=new PrintPlan{Folder=Path.GetFullPath("单页测试"),Root=Path.GetDirectoryName(doc.Name)};
                Directory.CreateDirectory(singles.Folder);
                var same=batch.Select(row=>new PrintPage{Page=row.Page,Name="同名"}).ToList();
                var locked=Path.Combine(singles.Folder,"同名.pdf");
                File.WriteAllText(locked,"old");
                using(File.Open(locked,FileMode.Open,FileAccess.Read,FileShare.None))
                    SheetPrinter.Run(same,singles,media,s=>true);
                Check(same[0].ReplaceFailed&&same[0].Outcome==PrintOutcome.Failed&&same[0].State.Contains("无法替换")&&
                    File.ReadAllText(locked)=="old"&&same[1].Outcome==PrintOutcome.Success,"occupied PDF warning and same-batch name protection");
                Capture(new PrintSummaryDialog(same,singles),"print-busy");
                SheetPrinter.Run(same.Take(1).ToList(),singles,media,s=>true);
                Check(same[0].File==locked&&same[0].Outcome==PrintOutcome.Success&&new FileInfo(locked).Length>100&&
                    Directory.GetFiles(singles.Folder,"*.pdf").Length==2,"retry replaces same PDF after release");
                var mixed=batch.Select((row,i)=>new PrintPage{Page=row.Page,Name="测试 "+i,Media=i==1?"__invalid_media__":""}).ToList();
                var mixedPlan=new PrintPlan{Folder=Path.GetFullPath("结果测试"),Root=Path.GetDirectoryName(doc.Name),Combine=3};
                SheetPrinter.Run(mixed,mixedPlan,media,msg=>true);
                Check(mixed[0].Outcome==PrintOutcome.Success&&mixed[1].Outcome==PrintOutcome.Failed&&
                    File.Exists(mixed[0].File)&&mixed[0].File.Contains("未齐"),"partial merge counts and failure");
                var firstOutput=mixed[0].File;
                var firstStamp=SheetLibrary.Stamp(firstOutput);
                Capture(new PrintSummaryDialog(mixed,mixedPlan),"print-summary");
                Capture(new PrintReportDialog(mixed,mixedPlan),"print-report");
                Forms.Button ActionButton(Forms.Form form,string name)=>form.Controls.OfType<Forms.FlowLayoutPanel>()
                    .Concat(form.Controls.OfType<Forms.Panel>().SelectMany(p=>p.Controls.OfType<Forms.FlowLayoutPanel>()))
                    .Concat(form.Controls.OfType<Forms.GroupBox>().SelectMany(p=>p.Controls.OfType<Forms.FlowLayoutPanel>()))
                    .SelectMany(p=>p.Controls.OfType<Forms.Button>()).Single(b=>b.Text==name);
                using(var summary=new PrintSummaryDialog(mixed,mixedPlan,path=>Check(path==mixedPlan.Folder,"PDF folder target"))){
                    summary.Opacity=0;
                    summary.Shown+=(s,e)=>ActionButton(summary,"打开文件夹").PerformClick();
                    Check(summary.ShowDialog()==Forms.DialogResult.OK,"open output folder closes summary");
                }
                using(var summary=new PrintSummaryDialog(mixed,mixedPlan)){
                    summary.Opacity=0;
                    summary.Shown+=(s,e)=>{
                        using(var timer=new Forms.Timer{Interval=100}){
                            timer.Tick+=(sender,args)=>{
                                var child=Forms.Application.OpenForms.OfType<PrintReportDialog>().FirstOrDefault();
                                if(child==null)return;
                                timer.Stop();
                                ActionButton(child,"重打全部失败页").PerformClick();
                            };
                            timer.Start();
                            ActionButton(summary,"查看报告").PerformClick();
                        }
                    };
                    Check(summary.ShowDialog()==Forms.DialogResult.Retry&&summary.RetryPages.SequenceEqual(mixed.Skip(1)),
                        "report returns only failed sheets to the batch");
                }
                using(var report=new PrintReportDialog(mixed,mixedPlan)){
                    report.Opacity=0;
                    report.Shown+=(s,e)=>{
                        var filter=report.Controls.OfType<Forms.FlowLayoutPanel>().SelectMany(p=>p.Controls.OfType<Forms.CheckBox>()).Single();
                        filter.Checked=true;
                        Check(report.Controls.OfType<Forms.DataGridView>().Single().Rows.Count==1,"failure filter");
                        ActionButton(report,"重打所选失败页").PerformClick();
                    };
                    Check(report.ShowDialog()==Forms.DialogResult.Retry&&report.RetryPages.SequenceEqual(mixed.Skip(1)),"retry only the failed sheet");
                    mixed[1].Media="";mixedPlan.Combine=0;
                    SheetPrinter.Run(report.RetryPages,mixedPlan,media,msg=>true);
                    Check(mixed.All(r=>r.Outcome==PrintOutcome.Success)&&File.Exists(mixed[1].File)&&firstStamp==SheetLibrary.Stamp(firstOutput)&&
                        Directory.GetFiles(mixedPlan.Folder,"*.pdf").Length==2,"successful reprint preserves previous PDF");
                }
                using(var completed=new PrintReportDialog(mixed,mixedPlan)){
                    Check(!ActionButton(completed,"重打全部失败页").Enabled,"no reprint of completed pages");
                }
                using(var physical=new PrintSummaryDialog(mixed,new PrintPlan{Device="Test printer"})){
                    Check(!ActionButton(physical,"打开文件夹").Enabled,"no output folder for physical printers");
                }
                Log("Done");
            }catch(System.Exception ex){Log(ex.ToString());}
        }
    }
}
