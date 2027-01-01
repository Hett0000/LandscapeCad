using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using CadPlugins.LandscapeCad;
using CadApp = Autodesk.AutoCAD.ApplicationServices.Core.Application;

namespace CadPlugins.LandscapeCadProbe
{
    public sealed class GroundCoverProbe
    {
        [CommandMethod("LANDCAD_GROUND_CORE_TEST")]
        public void Core()
        {
            var doc=CadApp.DocumentManager.MdiActiveDocument;
            var db=doc.Database;
            var log=Path.Combine(Path.GetDirectoryName(doc.Name),"ground-core.txt");
            try
            {
                using(var tx=db.TransactionManager.StartTransaction())
                {
                    var settings=Drawing.ReadSettings(db,tx);
                    var model=Drawing.Model(db,tx);
                    var ids=model.Cast<ObjectId>().ToArray();
                    var n=Commands.ExtractGround(db,tx,settings,ids);
                    if(n!=577 || settings.GroundPlants.Count!=47 || Commands.ExtractGround(db,tx,settings,ids)!=0)
                        throw new InvalidOperationException("Wrong source or species counts: "+n+"/"+settings.GroundPlants.Count);
                    var sums=Commands.GroundAmounts(db,tx,settings);
                    if(Math.Abs(sums.Values.Sum()-4354.859970680876)>.00001) throw new InvalidOperationException("Bad area total: "+sums.Values.Sum());
                    var plant=settings.GroundPlants.Single(p=>p.Name=="狭叶十大功劳");
                    if(plant.Height!="50-60" || plant.Crown!="40-50" || plant.Density!=25 || plant.Pattern!="ANSI31")
                        throw new InvalidOperationException("Incorrect Yida attributes.");
                    Drawing.SaveSettings(db,tx,settings);
                    var table=new Table{Position=Point3d.Origin,TableStyle=db.Tablestyle};
                    Drawing.Append(model,tx,table,db.LayerZero);
                    Commands.WriteGroundReport(db,tx,table,settings,sums);
                    Commands.WriteGroundReport(db,tx,table,settings,sums);
                    if(table.Rows.Count!=50 || table.Columns.Count!=11)throw new InvalidOperationException("Bad CAD table size.");
                    var patterns=GroundPatterns.Read(db);
                    if(!patterns.ContainsKey("ANSI37") || patterns["ANSI37"].Count<2)throw new InvalidOperationException("PAT lines missing.");
                    tx.Commit();
                    File.WriteAllText(log,"PASS: 577 unique annotations, 47 species, 4354.859970680876 square metres; attribute fields, PAT and native table verified.");
                }
            }
            catch(System.Exception e){File.WriteAllText(log,"FAIL: "+e);}
        }

        [CommandMethod("LANDCAD_GROUND_UI_TEST")]
        public void Desktop()
        {
            var doc=CadApp.DocumentManager.MdiActiveDocument;
            var log=Path.Combine(Path.GetDirectoryName(doc.Name),"ground-ui.txt");
            var trace=Path.Combine(Path.GetDirectoryName(doc.Name),"ui-trace.txt");
            void Trace(string msg)=>File.AppendAllText(trace,msg+Environment.NewLine);
            Trace("Starting desktop probe");
            var t=new Timer{Interval=250};
            int stage=0;
            t.Tick+=(s,e)=>{
                try
                {
                    var form=Application.OpenForms.OfType<GroundManagerForm>().FirstOrDefault();
                    if(form==null)return;
                    var layout=form.Controls.OfType<TableLayoutPanel>().Single();
                    var buttons = layout.Controls.OfType<Panel>().Where(p => p.GetType() == typeof(Panel)).Single()
                        .Controls.OfType<FlowLayoutPanel>().SelectMany(p => p.Controls.OfType<Button>()).ToArray();
                    var grid=layout.Controls.OfType<DataGridView>().Single();
                    var menu=buttons.Single(b => b.Text == "▾").ContextMenuStrip;
                    if(stage==0)
                    {
                        Trace("UI stage "+stage);stage++;
                        buttons.Single(b=>b.Text=="图面提取").PerformClick();
                    }
                    else if(stage==1 && grid.Rows.Count==47)
                    {
                        Trace("UI stage "+stage);stage++;
                        var preview=layout.Controls.OfType<GroundPreview>().Single();
                        typeof(Control).GetMethod("OnClick",BindingFlags.NonPublic|BindingFlags.Instance).Invoke(preview,new object[]{EventArgs.Empty});
                    }
                    else if(stage==2 && Application.OpenForms.OfType<GroundPatternPicker>().FirstOrDefault() is GroundPatternPicker pick)
                    {
                        var controls=pick.Controls.OfType<TableLayoutPanel>().Single().Controls;
                        controls.OfType<TextBox>().Single().Text="ANSI37";
                        if(controls.OfType<ListBox>().Single().Items.Count!=1)throw new InvalidOperationException("Pattern filter failed.");
                        Trace("UI stage "+stage);stage++;
                        ((Button)pick.AcceptButton).PerformClick();
                    }
                    else if(stage==3 && !Application.OpenForms.OfType<GroundPatternPicker>().Any())
                    {
                        if(!grid.Rows.Cast<DataGridViewRow>().Any(r=>((GroundPlant)r.DataBoundItem).Pattern=="ANSI37"))
                            throw new InvalidOperationException("Pattern selection was lost.");
                        Trace("UI stage "+stage);stage++;
                        menu.Items.Cast<ToolStripItem>().Single(b=>b.Text=="苗木表").PerformClick();
                    }
                    else if(stage==4)
                    {
                        Trace("UI stage "+stage);stage++;
                        menu.Items.Cast<ToolStripItem>().Single(b=>b.Text=="更新苗木表属性").PerformClick();
                        menu.Items.Cast<ToolStripItem>().Single(b=>b.Text=="更新苗木表").PerformClick();
                        menu.Items.Cast<ToolStripItem>().Single(b=>b.Text=="导出EXCEL").PerformClick();
                        buttons.Single(b=>b.Text=="确定").PerformClick();
                    }
                }
                catch(System.Exception ex){File.WriteAllText(log,"FAIL: "+ex);t.Stop();Application.OpenForms.OfType<GroundManagerForm>().FirstOrDefault()?.Close();}
            };
            try
            {
                t.Start();
                doc.Editor.Command("LANDCAD_GROUNDMANAGER","_ALL","",new Point3d(140000,180000,0));
                using(var tx=doc.Database.TransactionManager.StartOpenCloseTransaction())
                {
                    var settings=Drawing.ReadSettings(doc.Database,tx);
                    var table=Drawing.Model(doc.Database,tx).Cast<ObjectId>().Select(id=>tx.GetObject(id,OpenMode.ForRead)).OfType<Table>()
                        .Single(a=>Drawing.ReadItem(a,tx,settings)?.Role=="ground-cover-schedule");
                    if(stage!=5||table.Rows.Count!=49||settings.GroundPlants.Count!=47)throw new InvalidOperationException("Manager did not finish.");
                }
                File.WriteAllText(log,"PASS: actual manager, extraction, pattern search, CAD placement, both updates, Excel export and save.");
            }
            catch(System.Exception ex){File.AppendAllText(log,"\nFAIL: "+ex);}
            finally{t.Dispose();}
        }
    }
}
