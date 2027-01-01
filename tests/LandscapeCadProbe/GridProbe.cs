using System;
using System.IO;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using CadPlugins.LandscapeCad;
using Application=Autodesk.AutoCAD.ApplicationServices.Core.Application;
using Forms=System.Windows.Forms;

namespace CadPlugins.LandscapeCadProbe
{
    public class GridProbe
    {
        static void Log(string s)=>File.AppendAllText("report.txt",s+Environment.NewLine);
        static void Check(bool ok,string message){if(!ok)throw new InvalidOperationException(message);Log("PASS "+message);}
        static void Capture(Forms.Control control,string file){
            control.PerformLayout();control.Refresh();
            using(var bitmap=new System.Drawing.Bitmap(control.Width,control.Height)){
                control.DrawToBitmap(bitmap,new System.Drawing.Rectangle(0,0,bitmap.Width,bitmap.Height));bitmap.Save(file+".png");
            }
        }
        static Entity[] Items(Transaction tx, ObjectId id)=>((BlockTableRecord)tx.GetObject(id,OpenMode.ForRead))
            .Cast<ObjectId>().Select(x=>(Entity)tx.GetObject(x,OpenMode.ForRead)).ToArray();

        [CommandMethod("LS_LAYER_TIMING")]
        public void LayerTiming()
        {
            var doc=Application.DocumentManager.MdiActiveDocument;
            var db=doc.Database;
            var ed=doc.Editor;
            try{
                var hit=ed.GetNestedEntity(new Autodesk.AutoCAD.EditorInput.PromptNestedEntityOptions("\nQQ test"){
                    UseNonInteractivePickPoint=true,NonInteractivePickPoint=new Point3d(1070,1010,0)});
                var parents=hit.GetContainers();
                if(parents.Length!=2)throw new InvalidOperationException("nested path");
                using(var tr=db.TransactionManager.StartTransaction()){
                    var insert=(BlockReference)tr.GetObject(parents[0],OpenMode.ForWrite);
                    var attr=new AttributeReference{TextString="test",Height=1,LayerId=db.LayerZero};
                    insert.AttributeCollection.AppendAttribute(attr);tr.AddNewlyCreatedDBObject(attr,true);
                    var owner=LayerTarget.From(tr,attr.ObjectId,new[]{parents[1]});
                    if(owner.Source!="QQ_INNER"||owner.Id!=insert.LayerId)throw new InvalidOperationException("attribute layer");
                }
                const int count=1000;
                var timer=System.Diagnostics.Stopwatch.StartNew();
                for(int i=0;i<count;i++)
                    using(var tr=db.TransactionManager.StartOpenCloseTransaction()){
                        var target=LayerTarget.From(tr,hit.ObjectId,parents);
                        if(target.Source!="QQ_INNER"||target.Name!=target.Source||
                            ((LayerTableRecord)tr.GetObject(target.Id,OpenMode.ForRead)).IsLocked)
                            throw new InvalidOperationException("layer lookup");
                    }
                timer.Stop();
                ed.WriteMessage("\nQQ_LOOKUP {0} picks {1:0.###} ms\nH2C_PASS layer_timing\n",count,timer.Elapsed.TotalMilliseconds);
            }catch(System.Exception e){ed.WriteMessage("\nQQ test failed: "+e+"\n");}
        }

        [CommandMethod("LS_SLOPE_FORM_TEST")]
        public void TestAudit(){
            var doc=Application.DocumentManager.MdiActiveDocument;
            try{
                var dll=AppDomain.CurrentDomain.GetAssemblies().Single(a=>a.GetName().Name=="H2Slope");
                var open=(Delegate)dll.GetType("H2Slope.Commands").GetMethod("ResolveAuditHost",
                    System.Reflection.BindingFlags.Static|System.Reflection.BindingFlags.NonPublic).Invoke(null,null);
                Check(open.Method.DeclaringType==typeof(SlopeAuditHost),"H2Slope resolves shared audit window");
                var db=doc.Database;
                using(var form=PointAuditForm.ForSlopes(doc,tr=>new[]{
                    (db.LayerTableId,"1.50%","1.50%",(string)null,"两端标高有效",false,false),
                    (db.BlockTableId,"2.50%","2.00%","待更新","坡度不一致",true,false),
                    (db.TextStyleTableId,"—","0.50%","关联失效","源标高已删除",false,true),
                    (db.LinetypeTableId,"1.25%","1.20%","待更新","坡度不一致",true,false)
                },(ids,bind)=>{throw new InvalidOperationException("unexpected write");})){
                    form.ShowInTaskbar=false;form.Opacity=0;form.Show();
                    var grid=form.Controls.OfType<Forms.DataGridView>().Single();
                    Check(grid.Rows.Count==4&&Equals(grid[5,0].Value,"重绑")&&Equals(grid[5,1].Value,"更新")&&
                        Equals(grid[4,3].Value,"正常"),"audit groups and actions");
                    var pick=(Action<int,int,Forms.Keys>)grid.GetType().GetField("Picked",
                        System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic).GetValue(grid);
                    pick(1,1,Forms.Keys.Control);
                    pick(3,1,Forms.Keys.Shift);
                    int Checked()=>grid.Rows.Cast<Forms.DataGridViewRow>().Count(r=>Equals(r.Cells[0].Value,true));
                    Check(Checked()==2,"Ctrl Shift only check eligible slopes");
                    pick(-1,0,Forms.Keys.None);
                    Check(Checked()==0,"uncheck all");
                    var filter=form.Controls.OfType<Forms.FlowLayoutPanel>().Single().Controls.OfType<Forms.CheckBox>().Single();
                    filter.Checked=true;
                    Check(grid.RowCount==3,"only issues");
                    filter.Checked=false;
                    pick(-1,0,Forms.Keys.None);
                    Check(Checked()==2,"check all");
                    Capture(form,"slope-audit");
                    form.Close();
                }
                doc.Editor.WriteMessage("\nH2C_PASS audit\n");
            }catch(System.Exception ex){doc.Editor.WriteMessage("\n"+ex.ToString());}
        }

        [CommandMethod("LS_IME_TEST")]
        public void TestIme(){
            var doc=Application.DocumentManager.MdiActiveDocument;
            try{
                var type=AppDomain.CurrentDomain.GetAssemblies().Single(a=>a.GetName().Name=="CadAutoIME").GetType("CadAutoIME.Plugin");
                var instance=type.GetField("controller",System.Reflection.BindingFlags.Static|System.Reflection.BindingFlags.NonPublic).GetValue(null);
                var wasEnabled=ImeRuntime.Running==true;
                using(var f=new Forms.Form{Opacity=0,ShowInTaskbar=false,ClientSize=new System.Drawing.Size(120,566)})
                using(var sidebar=(Forms.Control)Activator.CreateInstance(typeof(Sidebar),true)){
                    f.Controls.Add(sidebar);sidebar.Dock=Forms.DockStyle.Fill;f.Show();
                    var panel=sidebar.Controls.OfType<Forms.Panel>().Single();
                    panel.Controls.OfType<Forms.Button>().Single(b=>b.Text=="+ 工具").PerformClick();
                    var toggle=panel.Controls.OfType<Forms.Button>().Single(b=>b.Name=="ImeAction");
                    try{
                        // Use non-persistent operations only in this disposable host.
                        foreach(var on in new[]{false,true,false}){
                            instance.GetType().GetMethod(on?"Enable":"Disable").Invoke(instance,null);
                            var caption=on?"关闭切换":"自动切换";
                            var limit=DateTime.UtcNow.AddSeconds(2);
                            while(toggle.Text!=caption&&DateTime.UtcNow<limit){
                                Forms.Application.DoEvents();
                                System.Threading.Thread.Sleep(15);
                            }
                            var report=ImeRuntime.Report();
                            f.ClientSize=new System.Drawing.Size(87,480);
                            panel.PerformLayout();
                            if(toggle.Text!=caption||!Equals(toggle.Tag,on?"IMEOFF":"IMEON")||report.Running!=on||
                               panel.HorizontalScroll.Visible||Forms.TextRenderer.MeasureText(toggle.Text,toggle.Font).Width>toggle.Width)
                                throw new InvalidOperationException("IME text or action differs from controller");
                            f.ClientSize=new System.Drawing.Size(120,566);
                            using(var testButton=new Forms.Button())
                            using(var tips=new Forms.ToolTip()){
                                string command=null;
                                ImeAction.Bind(testButton,tips,c=>command=c);
                                testButton.PerformClick();
                                if(command!=(on?"IMEOFF":"IMEON"))throw new InvalidOperationException("IME click dispatched "+command);
                            }
                            Capture(sidebar,on?"ime-on":"ime-off");
                            if(on){
                                using(var dialog=new ImeReportForm(report){Opacity=0}){
                                    dialog.Show();
                                    Capture(dialog,"ime-report");
                                    if(dialog.Controls["Diagnostic"].Text!=(report.Logging?"关闭诊断日志":"开启诊断日志"))
                                        throw new InvalidOperationException("IME diagnostics mismatch");
                                }
                            }
                        }
                    }finally{instance.GetType().GetMethod(wasEnabled?"Enable":"Disable").Invoke(instance,null);}
                }
                doc.Editor.WriteMessage("\nH2C_PASS ime\n");
            }catch(System.Exception ex){doc.Editor.WriteMessage("\n"+ex.ToString());}
        }

        private static void QuickBlockChecks(Database db)
        {
            using(var tx=db.TransactionManager.StartTransaction())
            {
                var model=Drawing.Model(db,tx);
                var layers=(LayerTable)tx.GetObject(db.LayerTableId,OpenMode.ForWrite);
                var layer=new LayerTableRecord{Name="BB_locked"};
                layers.Add(layer);tx.AddNewlyCreatedDBObject(layer,true);
                var keep=Drawing.Append(model,tx,new Line(Point3d.Origin,new Point3d(1,1,0)),layer.ObjectId);
                layer.IsLocked=true;
                var ucs=Matrix3d.Displacement(new Vector3d(30,50,12))*Matrix3d.Rotation(.63,Vector3d.ZAxis,Point3d.Origin);
                var start=new Point3d(-4,0,0).TransformBy(ucs);
                var end=new Point3d(12,20,0).TransformBy(ucs);
                var line=Drawing.Append(model,tx,new Line(start,end),db.LayerZero);
                var first=Commands.MakeQuickBlock(db,tx,new[]{line.ObjectId,keep.ObjectId},ucs,null,out var skipped);
                var inner=Items(tx,first.BlockTableRecord).OfType<Line>().Single();
                Check(skipped==1 && !keep.IsErased && line.IsErased && first.Position.DistanceTo(start+(end-start)*.5)<1e-7 &&
                    inner.StartPoint.TransformBy(first.BlockTransform).DistanceTo(start)<1e-7,"BB mixed locked selection and rotated UCS");
                var nested=Commands.MakeQuickBlock(db,tx,new[]{inner.ObjectId},Matrix3d.Identity,null,out skipped);
                var local=Items(tx,nested.BlockTableRecord).OfType<Line>().Single();
                Check(nested.OwnerId==first.BlockTableRecord && local.EndPoint.TransformBy(nested.BlockTransform)
                    .TransformBy(first.BlockTransform).DistanceTo(end)<1e-7,"BB nested owner and geometry preserved");
                var ray=Drawing.Append(model,tx,new Ray{BasePoint=Point3d.Origin,UnitDir=Vector3d.XAxis},db.LayerZero);
                var table=(BlockTable)tx.GetObject(db.BlockTableId,OpenMode.ForRead);
                var before=table.Cast<ObjectId>().Count();
                bool cancelled=false;
                try{
                    using(var sub=db.TransactionManager.StartTransaction())
                    {
                        Commands.MakeQuickBlock(db,sub,new[]{ray.ObjectId},Matrix3d.Identity,()=>throw new OperationCanceledException(),out skipped);
                        sub.Commit();
                    }
                }
                catch(OperationCanceledException){cancelled=true;}
                Check(cancelled && !ray.IsErased && before==table.Cast<ObjectId>().Count(),"BB base-point cancel restores original and definition count");
            }
        }

        [CommandMethod("LS_GRID_TEST")]
        public void Test(){
            try{
                var doc=Application.DocumentManager.MdiActiveDocument;
                var db=doc.Database;
                var ed=doc.Editor;
                db.Insunits=UnitsValue.Millimeters;
                QuickBlockChecks(db);
                Application.SetSystemVariable("OSMODE",0);
                var origin=new Point3d(70000,50000,0);
                ed.Command("LANDCAD_GRID",origin,"","",origin+new Vector3d(20000,10000,0),origin);
                ObjectId first,poly,clone;
                using(var tx=db.TransactionManager.StartTransaction()){
                    var b=Items(tx,db.CurrentSpaceId).OfType<BlockReference>().Single(r=>SheetRecords.Has(r,tx,GridDrawing.Key));
                    first=b.ObjectId;
                    var parts=Items(tx,b.BlockTableRecord);
                    var lines=parts.OfType<Line>().ToArray();
                    var text=parts.OfType<DBText>().ToArray();
                    Check(lines.Length==17&&lines.Count(l=>l.Layer=="-0LS 方格"&&l.Linetype=="DASHED")==12&&
                        lines.Count(l=>l.Layer=="-0LS 网格"&&l.Linetype=="ByLayer")==5,"reversed corners, no duplicate lines");
                    var minor=lines.First(l=>l.Linetype=="DASHED");
                    var pattern=(LinetypeTableRecord)tx.GetObject(minor.LinetypeId,OpenMode.ForRead);
                    Check(Math.Abs(pattern.PatternLength*minor.LinetypeScale*db.Ltscale-700)<1e-6&&
                        ((LayerTableRecord)tx.GetObject(minor.LayerId,OpenMode.ForRead)).Color.ColorIndex==8,"grey minor grid and 7 mm paper pitch");
                    Check(text.Length==5&&text.Count(t=>t.TextString=="0")==2&&text.Any(t=>t.TextString=="20")&&
                        text.All(t=>t.Position.X<0||t.Position.Y<0),"origin-relative metres, bottom and left labels");
                    Check(GridDrawing.Hit(b,tx,origin+new Vector3d(10000,500,0),5)&&!GridDrawing.Hit(b,tx,origin+new Vector3d(500,500,0),5),"double click only on grid geometry");
                    var data=SheetRecords.Read<GridData>(b,tx,GridDrawing.Key);
                    var settingsBefore=LayerMapping.Defaults(151);
                    settingsBefore.Rows.RemoveAll(r=>new[]{GridDrawing.Minor,GridDrawing.Major,GridDrawing.Labels}.Contains(r.Role));
                    settingsBefore.Rows[0].Target="CUSTOM_TREE";
                    LayerMapping.Upgrade(settingsBefore,LayerMapping.Defaults(151));
                    Check(settingsBefore.Rows.Any(r=>r.Role==GridDrawing.Labels)&&settingsBefore.Rows[0].Target=="CUSTOM_TREE","older layer templates retain existing assignments");
                    using(var f=new GridSettingsForm(db,tx,data){Opacity=0}){
                        f.Show();Capture(f,"grid-settings");
                        var g=f.Controls.OfType<Forms.DataGridView>().Single();
                        g.Rows.Cast<Forms.DataGridViewRow>().Single(row=>(string)row.Cells[0].Value=="方格间距 (mm)").Cells[1].Value="500";
                        ((Forms.Button)f.CancelButton).PerformClick();
                        Check(data.MinorMm==2000,"cancel settings preserves grid");
                    }
                    var copy=(BlockReference)b.Clone();
                    copy.Position=Point3d.Origin;
                    Drawing.Append(Drawing.Model(db,tx),tx,copy,db.LayerZero);clone=copy.ObjectId;
                    using(var f=new GridSettingsForm(db,tx,data){Opacity=0}){
                        f.Show();
                        var g=f.Controls.OfType<Forms.DataGridView>().Single();
                        void Set(string key,string v)=>g.Rows.Cast<Forms.DataGridViewRow>().First(r=>(string)r.Cells[0].Value==key).Cells[1].Value=v;
                        Set("方格间距 (mm)","2500");Set("横向坐标前缀","E");Set("上文字","是");Set("右文字","是");
                        Set("横向网格垂直文字","是");Set("竖向坐标后缀","m");
                        Set("分段长度","4");Set("线宽","0.25 mm");
                        ((Forms.Button)f.AcceptButton).PerformClick();
                    }
                    GridDrawing.Put(db,tx,data,Drawing.ReadSettings(db,tx),db.Textstyle,copy.Position,0,copy);
                    var revised=Items(tx,copy.BlockTableRecord);
                    Check(b.BlockTableRecord!=copy.BlockTableRecord&&Items(tx,b.BlockTableRecord).Length==22&&
                        revised.OfType<Line>().Count()==14&&revised.OfType<DBText>().Count()==10&&
                        revised.OfType<DBText>().Count(t=>t.TextString=="E20")==2&&
                        revised.OfType<DBText>().Any(t=>t.TextString=="10m"&&Math.Abs(t.Rotation-Math.PI/2)<1e-6),"edit copy, interval, all four sides, rotation and affixes");
                    var styled=revised.OfType<Line>().First(l=>l.Linetype=="DASHED");
                    Check((int)styled.LineWeight==25&&Math.Abs(styled.LinetypeScale*pattern.PatternLength*db.Ltscale-400)<1e-6,"edited weight and pitch");
                    var pl=new Polyline{Closed=true};
                    foreach(var p in new[]{new Point2d(0,0),new Point2d(12000,0),new Point2d(12000,12000),new Point2d(8000,12000),
                        new Point2d(8000,4000),new Point2d(4000,4000),new Point2d(4000,12000),new Point2d(0,12000)})
                        pl.AddVertexAt(pl.NumberOfVertices,p,0,0,0);
                    Drawing.Append(Drawing.Model(db,tx),tx,pl,db.LayerZero);poly=pl.ObjectId;
                    tx.Commit();
                }
                ed.Command("LANDCAD_GRID",Point3d.Origin,2000.0,10000.0,"Q",poly);
                using(var tx=db.TransactionManager.StartTransaction()){
                    var b=Items(tx,db.CurrentSpaceId).OfType<BlockReference>().Single(r=>r.ObjectId!=first&&r.ObjectId!=clone);
                    var cut=Items(tx,b.BlockTableRecord).OfType<Line>().Where(l=>l.StartPoint.Y==10000&&l.EndPoint.Y==10000).ToList();
                    Check(!poly.IsErased&&cut.Count==2&&cut.All(l=>Math.Abs(l.Length-4000)<.001),"Q concave clipping preserves source");
                    var settings=Drawing.ReadSettings(db,tx);settings.MillimetersPerUnit=1000;
                    var data=GridData.Defaults(db,tx);
                    using(var circle=new Circle(Point3d.Origin,Vector3d.ZAxis,15))
                        data.Boundary=GridDrawing.Region(circle,Matrix3d.Identity);
                    var circular=GridDrawing.Put(db,tx,data,settings,db.Textstyle,new Point3d(-30,-30,0),.4);
                    var clipped=Items(tx,circular.BlockTableRecord);
                    Check(clipped.OfType<Line>().Count()==30&&clipped.OfType<DBText>().Any(t=>t.TextString=="-10")&&
                        clipped.OfType<Line>().All(l=>Math.Abs(l.StartPoint.DistanceTo(Point3d.Origin)-15)<.001),"circle, metre units, negative coordinates");
                    tx.Commit();
                }
                db.SaveAs(Path.GetFullPath("grid-check.dwg"),DwgVersion.Current);
                using(var copy=new Database(false,true)){
                    copy.ReadDwgFile(Path.GetFullPath("grid-check.dwg"),FileOpenMode.OpenForReadAndAllShare,false,null);
                    using(var tx=copy.TransactionManager.StartOpenCloseTransaction()){
                        var saved=Items(tx,copy.CurrentSpaceId).OfType<BlockReference>().Select(b=>SheetRecords.Read<GridData>(b,tx,GridDrawing.Key)).ToArray();
                        Check(saved.Length==4&&saved.All(g=>g.Boundary.Length>=8)&&saved.Count(g=>g.MinorMm==2500)==1,"DWG reload preserves per-grid settings");
                    }
                }
                using(var f=new Forms.Form{Opacity=0,ShowInTaskbar=false,ClientSize=new System.Drawing.Size(120,596)})
                using(var sidebar=(Forms.Control)Activator.CreateInstance(typeof(Sidebar),true)){
                    f.Controls.Add(sidebar);sidebar.Dock=Forms.DockStyle.Fill;f.Show();
                    var panel=sidebar.Controls.OfType<Forms.Panel>().Single();
                    panel.Controls.OfType<Forms.Button>().Single(b=>b.Text=="+ 工具").PerformClick();
                    var buttons=panel.Controls.OfType<Forms.Button>().Where(c=>c.Visible).OrderBy(c=>c.Top).SkipWhile(c=>c.Text!="− 工具").Skip(1).Take(4).ToArray();
                    Check(string.Join(" ",buttons.Select(c=>c.Text))=="方格网 适图网格 网格标注 更新标注"&&
                        buttons.All(c=>c.Enabled)&&!panel.Controls.Cast<Forms.Control>().Any(c=>c.Text=="更改图块基点"),"tools menu");
                    Check(Sidebar.ShortcutCommands.Count(c=>c.Command=="LANDCAD_BLOCKBASE")==1&&
                        Sidebar.ShortcutCommands.Count(c=>c.Command=="LANDCAD_GRID")==1,"grid and original block command");
                    Capture(sidebar,"grid-tools");
                    var entries=panel.Controls.Cast<Forms.Control>().Where(c=>c.Visible).OrderBy(c=>c.Top).SkipWhile(c=>c.Text!="− 工具")
                        .Skip(1).TakeWhile(c=>c.Text!="+ 管理出图").ToArray();
                    var actions=entries.OfType<Forms.ButtonBase>().Skip(4).ToArray();
                    Check(entries.Count(c=>c.Name=="GroupSeparator")==5&&actions.Length==11&&
                        actions.All(c=>c.Enabled&&c.Text!="H2C快捷键")&&entries.Last()==actions.Last(),
                        "six tool groups without H2C shortcut row or trailing rule");
                    Check(string.Join(" ",actions.Take(9).Select(a=>a.Text))=="实时坡度 标注设置 同步比例 检查关联 解除关联 图层控制 快速建块 块唯一化 导入SVG","slope tools below grids");
                    Check(actions[9].Text=="输入状态"&&actions[10].Name=="ImeAction"&&
                        actions[10].Text==(ImeRuntime.Running==true?"关闭切换":"自动切换")&&
                        actions.All(a=>a is Forms.Button),"IME status and automatic switching retain buttons");
                    var commands=new[]{"QLAY","BB","MBU","SVGIMPORT","H2SLOPE","H2SPEDIT","H2SPMOVE","H2SPSET","H2SPSCALE",
                        "H2SPCHECK","H2SPDETACH","IMESTATUS","IMEON","IMEOFF","IMEDEBUG","H2CKEY"};
                    Check(H2cTools.Input("QLAY")=="LANDCAD_LAYERCONTROL\n"&&H2cTools.Input("BB")=="LANDCAD_QUICKBLOCK\n"&&
                        H2cTools.Input("SVGIMPORT")=="LANDCAD_SVGIMPORT\n"&&commands.Skip(2).Where(c=>c!="SVGIMPORT").All(c=>H2cTools.Input(c).Contains("lsht:run \""+c+"\""))&&
                        H2cTools.Input("LANDCAD_GRID")=="LANDCAD_GRID\n","H2C dispatch paths and unchanged grid command");
                    File.WriteAllLines("h2c-input.txt",commands.Select(c=>H2cTools.Input(c).Trim()),new System.Text.UTF8Encoding(false));
                    f.ClientSize=new System.Drawing.Size(87,480);
                    panel.PerformLayout();
                    Check(!panel.HorizontalScroll.Visible&&actions.All(c=>Forms.TextRenderer.MeasureText(c.Text,c.Font).Width+c.Padding.Horizontal<=c.Width),
                        "H2C buttons fit narrow scrolling menu");
                    Capture(sidebar,"tools-narrow");
                    // A top-level Windows form can be clamped to the system minimum width.
                    sidebar.Dock=Forms.DockStyle.None;
                    int iconCount=0;
                    foreach(var group in new[]{"设置","乔木灌木","灌木地被","景观图库","铺装填充","工具","管理出图"}){
                        panel.Controls.OfType<Forms.Button>().Single(b=>b.Text=="+ "+group).PerformClick();
                        foreach(var size in new[]{new System.Drawing.Size(Sidebar.DefaultWidth,585),new System.Drawing.Size(87,480),new System.Drawing.Size(82,360)}){
                            f.ClientSize=new System.Drawing.Size(180,size.Height);
                            sidebar.Size=size;
                            panel.PerformLayout();
                            var rows=panel.Controls.OfType<Forms.Button>().Where(c=>c.Visible).ToArray();
                            var commandsOnly=rows.Where(b=>!b.Text.StartsWith("+ ")&&!b.Text.StartsWith("− ")).ToArray();
                            var tall=rows.Except(commandsOnly).FirstOrDefault(b=>b.Height>26);
                            if(tall!=null){
                                Capture(sidebar,"sidebar-failed");
                                throw new InvalidOperationException($"Header {tall.Text} in {group}, {size}, {tall.Bounds}, {tall.Font}, dpi {tall.DeviceDpi}");
                            }
                            Check(sidebar.Size==size && !panel.HorizontalScroll.Visible && rows.All(b=>b.Image!=null && b.Width>0 &&
                                b.Height>=b.Image.Height && b.Left>=0 && b.Right<=panel.ClientSize.Width),
                                "icons fit "+group+" "+size.Width);
                            if(size.Width==Sidebar.DefaultWidth){
                                iconCount+=commandsOnly.Length;
                                var title=rows.Single(b=>b.Text=="− "+group);
                                using(var bitmap=new System.Drawing.Bitmap(title.Width,title.Height)){
                                    title.DrawToBitmap(bitmap,title.ClientRectangle);
                                    int whiteIcon=0,whiteText=0;
                                    for(int y=0;y<bitmap.Height;y++)for(int x=0;x<bitmap.Width;x++){
                                        var c=bitmap.GetPixel(x,y);
                                        if(c.R<210 || c.G<210 || c.B<210)continue;
                                        if(x>=5&&x<21)whiteIcon++;
                                        if(x>=25&&x<bitmap.Width-14)whiteText++;
                                    }
                                    Check(whiteIcon>=4 && whiteText>=8 && bitmap.GetPixel(1,2).GetBrightness()<0.4 &&
                                          rows.Where(b=>b.Text.StartsWith("+ ")).All(b=>b.BackColor.GetBrightness()>0.8),
                                          $"active white text and icon on dark header {group} ({whiteText}/{whiteIcon})");
                                }
                                Check(((Sidebar)sidebar).TargetClientWidth==size.Width,"one and a half character margin "+group+" actual "+((Sidebar)sidebar).TargetClientWidth);
                                Check(commandsOnly.All(b=>b.Height<=25),"single line "+group);
                                Capture(sidebar,"sidebar-"+group);
                            }
                            else if(group=="灌木地被" && size.Width==82){
                                Check(panel.VerticalScroll.Visible,"scrollable on short screens");
                                Capture(sidebar,"sidebar-scroll");
                            }
                        }
                    }
                    Check(iconCount==63,"63 commands across seven groups");
                }
                bool preferencesWritten=false;
                using(var form=SettingsForm.System(new UserPreferences(),prefs=>preferencesWritten=true)){
                    form.Opacity=0;form.ShowInTaskbar=false;form.Show();
                    Check(form.Controls.Find("H2cShortcuts",true).Length==0 && form.Controls.Find("Precision",true).Length==0,"single shortcuts panel");
                    Capture(form,"system-shortcuts");
                    ((Forms.Button)form.AcceptButton).PerformClick();
                    Check(form.DialogResult==Forms.DialogResult.OK&&!preferencesWritten,"unchanged preferences preserved");
                }
                int precision=-1;
                var drawingSettings=new ProjectSettings{MillimetersPerUnit=1,Scale=100,PaperTextHeight=2.5};
                using(var form=SettingsForm.Drawing(drawingSettings,2,(scale,digits)=>precision=digits)){
                    form.LoadTextStyles(drawingSettings,"Standard",new System.Collections.Generic.Dictionary<string,string>{{"Standard","txt.shx"}});
                    form.Opacity=0;form.Show();
                    Capture(form,"drawing-settings");
                    var general=(Forms.NumericUpDown)form.Controls.Find("Precision",true).Single();
                    Check(general.Value==2,"existing general precision loaded");
                    general.Value=4;
                    ((Forms.Button)form.AcceptButton).PerformClick();
                    Check(precision==4 && drawingSettings.GroundAreaPrecision==1,"general and ground precision are independent");
                }
                UserPreferences savedKeys=null;
                using(var form=SettingsForm.System(new UserPreferences{DecimalPlaces=4},prefs=>savedKeys=prefs)){
                    form.Opacity=0;form.ShowInTaskbar=false;form.Show();
                    var grid=(Forms.DataGridView)form.Controls.Find("Commands",true).Single();
                    var search=(Forms.TextBox)form.Controls.Find("Search",true).Single();
                    search.Text="qlay";
                    Check(grid.RowCount==1 && grid[1,0].ReadOnly && Equals(grid[1,0].Value,"QQ"),"QQ is the primary layer command");
                    search.Text="landcad_grid";
                    grid[1,0].Value="lcgrid45";
                    search.Text="lcgrid45";
                    Check(grid.RowCount==1 && Equals(grid[0,0].Value,"方格网"),"shortcut search retains changes");
                    search.Text="";
                    var nav=form.Controls.OfType<Forms.TableLayoutPanel>().Single().Controls.OfType<Forms.FlowLayoutPanel>().Single();
                    nav.Controls.OfType<Forms.Button>().Single(b=>b.Text=="工具").PerformClick();
                    Check(grid.Rows.Cast<Forms.DataGridViewRow>().All(r=>Equals(r.Cells[3].Value,"工具")) &&
                          grid.Rows.Cast<Forms.DataGridViewRow>().Any(r=>Equals(r.Tag,"H2SPCHECK")),"category filter includes slope commands");
                    Capture(form,"system-tools");
                    var module=grid.Rows.Cast<Forms.DataGridViewRow>().Single(r=>Equals(r.Tag,"MBU"));
                    Check(!module.Cells[1].ReadOnly,"integrated H2C shortcut editor");
                    module.Cells[1].Value="qqt32";
                    ((Forms.Button)form.AcceptButton).PerformClick();
                    Check(savedKeys?.Shortcuts.Count==2 && savedKeys.Shortcuts["LANDCAD_GRID"]=="LCGRID45" &&
                        savedKeys.Shortcuts["MBU"]=="QQT32" && savedKeys.Precision==4,"save filtered edits and H2C without changing drawing precision");
                }
                bool refused=false;
                try{ UserPreferences.ValidateShortcuts(new System.Collections.Generic.Dictionary<string,string>{{"LANDCAD_GRID","QQ"}},db); }
                catch(InvalidOperationException){refused=true;}
                Check(refused,"QQ protected against shortcut conflicts");
                GridLayoutProbe.Test(Check,Log);
                Log("Done");
            }catch(System.Exception ex){Log(ex.ToString());}
        }
    }
}
