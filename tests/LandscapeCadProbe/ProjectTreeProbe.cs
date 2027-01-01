using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Windows.Forms;
using CadPlugins.LandscapeCad;
using Autodesk.AutoCAD.Runtime;
using Autodesk.AutoCAD.Geometry;
using Cad=Autodesk.AutoCAD.ApplicationServices.Core.Application;
using Db=Autodesk.AutoCAD.DatabaseServices;

namespace CadPlugins.LandscapeCadProbe
{
    public class ProjectTreeProbe
    {
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern IntPtr SendMessage(IntPtr hwnd,int message,IntPtr wParam,IntPtr lParam);
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool PostMessage(IntPtr hwnd,int message,IntPtr wParam,IntPtr lParam);
        static void ClickCheck(ProjectTree tree,TreeNode node)
        {
            var b=node.Bounds;
            int y=b.Top+b.Height/2;
            int x=Enumerable.Range(0,b.Left).First(i=>tree.HitTest(i,y).Location==TreeViewHitTestLocations.StateImage);
            var point=new IntPtr((y<<16)|x);
            SendMessage(tree.Handle,0x201,new IntPtr(1),point);
            SendMessage(tree.Handle,0x202,IntPtr.Zero,point);
        }
        static void Log(string s)=>File.AppendAllText("tree.txt",s+Environment.NewLine);
        static void Require(bool ok,string name){if(!ok)throw new InvalidOperationException(name);Log("PASS "+name);}
        [CommandMethod("LS_PROJECT_SELECTION_TEST")]
        public void ProjectSelection()
        {
            var project=SheetLibrary.Project;
            var pages=SheetLibrary.Pages;
            var marked=SheetLibrary.Selected;
            try{
                var root=Directory.CreateDirectory(Path.GetFullPath("selection-"+Guid.NewGuid().ToString("N"))).FullName;
                SheetLibrary.Project=new SheetProject{Root=root};
                SheetLibrary.Selected=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                SheetPage Frame(string file,string frame,string number)=>new SheetPage{
                    File=Path.Combine(root,file+".dwg"),Space="Model",Frame=frame,Number=number,W=420,H=297,Paper="A3"};
                var a=Frame("A","1","");
                var b=Frame("A","2","A2");
                var c=Frame("B","3","B1");
                var d=Frame("C","4","C1");
                var empty=Frame("D","@empty","");
                SheetLibrary.Pages=new List<SheetPage>{a,b,c,d,empty};
                using(var db=new Db.Database(true,true)){
                    using(var tx=db.TransactionManager.StartTransaction()){
                        var space=(Db.BlockTableRecord)tx.GetObject(db.CurrentSpaceId,Db.OpenMode.ForWrite);
                        var date=new Db.DBText{TextString="2026-01-15",Height=3};
                        space.AppendEntity(date);tx.AddNewlyCreatedDBObject(date,true);
                        a.IssueDate=new SheetDate{File=a.File,Handle=date.Handle.ToString(),Original=date.TextString};
                        tx.Commit();
                    }
                    db.SaveAs(a.File,Db.DwgVersion.Current);
                }
                a.Stamp=a.IssueDate.Stamp=SheetLibrary.Stamp(a.File);
                using(var panel=new SheetPanel(()=>{}))
                using(var form=new Form{Opacity=0,ShowInTaskbar=false,Width=380,Height=600}){
                    panel.Dock=DockStyle.Fill;form.Controls.Add(panel);form.Show();
                    IEnumerable<Control> Desc(Control parent)=>parent.Controls.Cast<Control>().SelectMany(x=>new[]{x}.Concat(Desc(x)));
                    var tree=Desc(form).OfType<ProjectTree>().Single();
                    TreeNode FileRow(SheetPage p)=>tree.Nodes.Cast<TreeNode>().Single(n=>Equals(n.Tag,p.File));
                    void Click(TreeNode node,int flags=0){
                        node.EnsureVisible();
                        var bounds=node.Bounds;
                        var pos=new IntPtr(((bounds.Top+bounds.Height/2)<<16)|(bounds.Left+5));
                        // Native single selection may pump messages for drag tracking.
                        PostMessage(tree.Handle,0x201,new IntPtr(1|flags),pos);
                        PostMessage(tree.Handle,0x202,new IntPtr(flags),pos);
                        System.Windows.Forms.Application.DoEvents();
                    }
                    bool Targets(params SheetPage[] expected)=>panel.DateTargets().Count==expected.Length&&
                        new HashSet<SheetPage>(panel.DateTargets()).SetEquals(expected);
                    panel.ExpandTo(1);
                    Click(FileRow(a));Click(FileRow(d),8);
                    Require(tree.SelectedRows.Count()==2&&Targets(a,b,d),"Ctrl file selection");
                    ClickCheck(tree,FileRow(a));
                    Require(SheetLibrary.Selected.SetEquals(new[]{a.Key,b.Key,d.Key}),"check selected files");
                    ClickCheck(tree,FileRow(d));
                    Require(SheetLibrary.Selected.Count==0,"uncheck selected files");
                    Click(FileRow(d),8);
                    Require(Targets(a,b),"Ctrl deselect");
                    tree.ExpandAll();
                    Click(FileRow(a));Click(FileRow(d),4);
                    Require(tree.SelectedRows.Count()==3&&Targets(a,b,c,d),"DWG modifier clicks");
                    var search=Desc(panel).OfType<TextBox>().First();
                    search.Text=".dwg";search.Text="";
                    tree.ExpandAll();
                    Require(tree.SelectedRows.Count()==3&&Targets(a,b,c,d),"selection after tree rebuild");
                    Click(FileRow(d));ClickCheck(tree,FileRow(d));
                    Click(FileRow(a));
                    Require(Targets(a,b)&&SheetLibrary.Selected.SetEquals(new[]{d.Key}),"selection overrides checks");
                    var frame=FileRow(a).Nodes.Cast<TreeNode>().Single(n=>n.Tag==a);
                    Click(frame,8);
                    Require(Targets(a,b),"file and child deduplicated");
                    Click(FileRow(empty));
                    Require(Targets(),"empty file ignores checked pages");
                    Click(frame);
                    Require(Targets(a),"single unnumbered frame");
                    using(var editor=new SheetDateForm(panel.DateTargets())){
                        var grid=Desc(editor).OfType<DataGridView>().Single();
                        Require((string)grid.Rows[0].Cells[0].Value=="无图号","unnumbered date editor");
                    }
                    var results=SheetDate.Save(panel.DateTargets(),new DateTime(2027,3,15),false);
                    Require(results.Count==1&&results[a]=="已保存","date targets without numbers");
                }
                TestDrawingFiles(root);
                TestRoundedPaper();
                var input=ImeRuntime.StartupInput();
                var module=Path.Combine(CadHost.ToolFolder,CadHost.ImeFile);
                Require(input!=null&&input.Contains(module.Replace('\\','/')),"IME module path");
                var type=System.Reflection.Assembly.LoadFrom(module).GetType("CadAutoIME.Settings",true);
                Require((bool)type.GetField("Enabled").GetValue(Activator.CreateInstance(type,true))&&
                    ImeRuntime.StartupInput()==null,"IME startup");
                Log("Done");
            }catch(System.Exception e){Log(e.ToString());}
            finally{SheetLibrary.Project=project;SheetLibrary.Pages=pages;SheetLibrary.Selected=marked;}
        }
        static void TestDrawingFiles(string root)
        {
            using(var form=new Form{Opacity=0,ShowInTaskbar=false,Width=380,Height=440})
            using(var tree=new ProjectTree{Dock=DockStyle.Fill}){
                form.Controls.Add(tree);
                var folder=tree.Nodes.Add("参照部分");folder.ImageIndex=(int)ProjectIcon.Folder;
                var file=folder.Nodes.Add("LT-3.dwg");file.ImageIndex=(int)ProjectIcon.Drawing;
                file.Nodes.Add("LT-3.4");
                form.Show();tree.ExpandAll();
                int activations=0;TreeNode target=null;
                tree.NodeMouseDoubleClick+=(s,e)=>{target=e.Node;activations++;};
                foreach(var node in new[]{folder,file,file,folder}){
                    bool open=node.IsExpanded;
                    var b=node.Bounds;
                    var pt=new IntPtr(((b.Top+b.Height/2)<<16)|(b.Left+4));
                    SendMessage(tree.Handle,0x203,new IntPtr(1),pt);
                    SendMessage(tree.Handle,0x202,IntPtr.Zero,pt);
                    if(target!=node||open!=node.IsExpanded)throw new InvalidOperationException("branch toggled");
                    if(node==file)file.Collapse();
                    if(activations==3)folder.Collapse();
                }
                Require(activations==4&&SheetPanel.OpenFolder(root).Arguments=="\""+root+"\"","folder and file double click");
            }
            if(!Directory.Exists("templates"))return;
            string dir=Path.GetFullPath("templates");
            var files=Directory.GetFiles(dir,"G2-A*.dwg");
            SheetLibrary.Project=new SheetProject{Root=dir,Omit=new List<string>{dir}};
            SheetLibrary.Pages=files.SelectMany(f=>SheetLibrary.Scan(f)).ToList();
            using(var panel=new SheetPanel(()=>{}))
            using(var form=new Form{Opacity=0,ShowInTaskbar=false,Width=380,Height=450}){
                panel.Dock=DockStyle.Fill;form.Controls.Add(panel);form.Show();
                IEnumerable<Control> Desc(Control parent)=>parent.Controls.Cast<Control>().SelectMany(x=>new[]{x}.Concat(Desc(x)));
                var tree=Desc(form).OfType<ProjectTree>().Single();
                foreach(TreeNode n in tree.Nodes)tree.SelectRow(n,Keys.Control);
                var rows=panel.DateTargets();
                foreach(var p in rows)Log(Path.GetFileName(p.File)+" "+p.IssueDate.Original+" "+p.IssueDate.Problem);
                Require(files.Length==5&&rows.Count==files.Length&&rows.All(p=>!p.HasFrame&&p.IssueDate.Shared&&
                    p.IssueDate.Problem==""&&p.IssueDate.File==p.File)&&panel.CommandPages(true).Count==0,"template date selection");
                using(var editor=new SheetDateForm(rows))
                    Require(Desc(editor).OfType<CheckBox>().Any(c=>c.Checked),"direct template shared confirmation");
                var date=new DateTime(2028,5,16);
                var saved=SheetDate.Save(rows,date,true);
                foreach(var item in saved)Log(item.Value);
                Require(saved.Count==5&&saved.Values.All(v=>v=="已保存")&&Directory.GetFiles(dir,"*.bak").Length==5&&
                    rows.All(p=>SheetLibrary.Scan(p.File).Any(q=>q.IssueDate?.Original==p.IssueDate.Format(date))),"template date save and readback");
            }
        }
        static void TestRoundedPaper()
        {
            var media=LandscapePlotter.Load();
            PrintPage Job(double w,double h){
                var p=new SheetPage{W=w,H=h,Frame="test"};
                p.Size(1);return new PrintPage{Page=p};
            }
            foreach(bool turn in new[]{false,true}){
                var job=turn?Job(420,743):Job(743,420);
                var paper=SheetPrinter.Match(job,media);
                Require(paper.Name=="LS_A2+0.25"&&Math.Abs(paper.Scale(job,0)-742.5/743)<1e-8,"rounded extended sheet "+turn);
            }
            bool Rejected(PrintPage input,List<SheetPrinter.Paper> sizes){
                try{SheetPrinter.Match(input,sizes);return false;}
                catch(InvalidOperationException ex){return ex.Message.Contains("mm");}
            }
            var inset=new SheetPrinter.Paper{W=742.5,H=420,PrintableW=742,PrintableH=420};
            var exact=Job(742.5,420);
            Require(SheetPrinter.Match(exact,media).Scale(exact,0)==1&&
                SheetPrinter.Match(Job(743.5,420),media).Name=="LS_A2+0.25"&&
                Rejected(Job(743.6,420),media)&&Rejected(Job(594.5,420),media)&&
                Rejected(Job(743,420),new List<SheetPrinter.Paper>{inset}),"paper tolerance limits");
        }
        [CommandMethod("LS_INDEX_REVIEW_TEST")]
        public void IndexReview()
        {
            var doc=Cad.DocumentManager.MdiActiveDocument;
            var db=doc.Database;
            var previous=Cad.GetSystemVariable("ORTHOMODE");
            var project=SheetLibrary.Project;
            var pages=SheetLibrary.Pages;
            try{
                using(var tx=db.TransactionManager.StartTransaction()){
                    var guides=new IndexSymbol.Guides(doc.Editor,db,tx,Autodesk.AutoCAD.DatabaseServices.ObjectId.Null);
                    var pixel=guides.Pixel;
                    Require(pixel>0,"view scale");
                    var target=new Point3d(300*pixel,400*pixel,0);
                    guides.Bends.Add(target);
                    var head=new Point3d(10*pixel,20*pixel,0);
                    var elbow=new Point3d(80*pixel,120*pixel,0);
                    var data=new IndexData{Kind=0,Shape=2,Unit=pixel};
                    var path=new[]{Point3d.Origin,head+(head-Point3d.Origin),elbow,new Point3d(600*pixel,120*pixel,0)};
                    data.SetPath(path);
                    var edit=new IndexSymbol.LeaderJig(db,tx,data,Matrix3d.Identity,5,guides);
                    var up=new Point3d(85*pixel,403*pixel,0);
                    var right=new Point3d(297*pixel,116*pixel,0);
                    bool At(Point3d p,double x,double y)=>p.DistanceTo(new Point3d(x*pixel,y*pixel,0))<1e-6;
                    Cad.SetSystemVariable("ORTHOMODE",0);
                    var hit=edit.Update(up,false);
                    Require(edit.Valid&&hit.Target==target&&At(hit.Start,85,400),"regular horizontal guide");
                    hit=edit.Update(up,true);
                    Require(edit.Valid&&hit.Target==target&&At(hit.Start,10,400),"Shift vertical plus peer row");
                    hit=edit.Update(right,true);
                    Require(edit.Valid&&hit.Target==target&&At(hit.Start,300,20),"Shift horizontal plus peer column");
                    Cad.SetSystemVariable("ORTHOMODE",1);
                    hit=edit.Update(up,false);
                    Require(edit.Valid&&hit.Target==target&&At(hit.Start,80,400),"F8 vertical from original elbow");
                    hit=edit.Update(right,false);
                    Require(edit.Valid&&hit.Target==target&&At(hit.Start,300,120),"F8 horizontal from original elbow");
                    hit=edit.Update(right,true);
                    Require(edit.Valid&&hit.Target==target&&At(hit.Start,300,20),"Shift overrides F8 base");
                    hit=edit.Update(new Point3d(81*pixel,260*pixel,0),false);
                    Require(edit.Valid&&!hit.Target.HasValue&&At(hit.Start,80,260),"outside snap range");
                    data.SetPath(path);
                    var place=new IndexSymbol.LeaderJig(db,tx,data,Matrix3d.Identity,5,guides,200*pixel);
                    hit=place.Update(up,true);
                    Require(place.Valid&&hit.Target==target&&At(hit.Start,10,400),"placement Shift and peer");
                    hit=place.Update(right,false);
                    Require(place.Valid&&hit.Target==target&&At(hit.Start,300,20),"placement F8 and peer");
                    Cad.SetSystemVariable("ORTHOMODE",0);
                    hit=edit.Update(new Point3d(130*pixel,260*pixel,0),false);
                    Require(edit.Valid&&At(hit.Start,130,260),"F8 released mid drag");
                    var matrix=Matrix3d.Displacement(new Vector3d(500,300,0))*Matrix3d.Rotation(.34,Vector3d.ZAxis,Point3d.Origin);
                    foreach(int shape in new[]{2,4}){
                        data.Shape=shape;
                        var handles=IndexSymbol.Handles(data);
                        for(int i=0;i<4;i++){
                            var options=new IndexSymbol.LeaderJig(db,tx,data,matrix,i,guides).PointOptions();
                            Require(options.UseBasePoint&&options.BasePoint.DistanceTo(handles[i].TransformBy(matrix))<1e-7&&
                                (options.UserInputControls&Autodesk.AutoCAD.EditorInput.UserInputControls.GovernedByOrthoMode)!=0,
                                $"native ortho shape {shape} corner {i}");
                        }
                    }
                }
                var root=Path.GetFullPath("project");
                SheetLibrary.Project=new SheetProject{Root=root};
                var bad=new SheetPage{File=Path.Combine(root,"review.dwg"),Frame="A",Title="平面图",Number="LP-1",W=10,H=20,Warning="重复图号"};
                bad.Details.Add(new SheetDetail{Name="节点详图",Number="2",Review=true});
                var good=new SheetPage{File=bad.File,Frame="B",Title="铺装详图",Number="LP-2",W=10,H=20};
                var failed=new SheetPage{File=Path.Combine(root,"failed.dwg"),Warning="读取失败"};
                SheetLibrary.Pages=new List<SheetPage>{bad,good,failed};
                using(var panel=new SheetPanel(()=>{}))
                using(var form=new Form{Opacity=0,ShowInTaskbar=false,Width=350,Height=360}){
                    panel.Dock=DockStyle.Fill;form.Controls.Add(panel);form.Show();
                    IEnumerable<Control> Desc(Control parent)=>parent.Controls.Cast<Control>().SelectMany(c=>new[]{c}.Concat(Desc(c)));
                    var tree=Desc(form).OfType<ProjectTree>().Single();
                    tree.ExpandAll();
                    var dwg=tree.Nodes.Cast<TreeNode>().Single(n=>Equals(n.Tag,bad.File));
                    var issue=dwg.Nodes.Cast<TreeNode>().Single(n=>n.Tag==bad);
                    var red=System.Drawing.Color.FromArgb(214,24,34);
                    Require(issue.ForeColor==red&&issue.Nodes[0].ForeColor==red&&dwg.ForeColor==red&&
                        tree.Nodes.Cast<TreeNode>().Single(n=>Equals(n.Tag,failed.File)).ForeColor==red,"review red");
                    Require(dwg.Nodes.Cast<TreeNode>().Single(n=>n.Tag==good).ForeColor==SheetUi.Teal,"healthy unchanged");
                    using(var bmp=new System.Drawing.Bitmap(form.Width,form.Height)){
                        form.DrawToBitmap(bmp,new System.Drawing.Rectangle(0,0,bmp.Width,bmp.Height));
                        bmp.Save("review.png");
                    }
                    SheetLibrary.ChangeMask(bad.File,true,()=>{});
                    Require(issue.ForeColor==System.Drawing.Color.Gray&&dwg.ForeColor==System.Drawing.Color.Gray,"mask priority");
                }
                Log("Done");
            }catch(System.Exception ex){Log(ex.ToString());}
            finally{Cad.SetSystemVariable("ORTHOMODE",previous);SheetLibrary.Project=project;SheetLibrary.Pages=pages;}
        }
        [CommandMethod("LS_FRAME_RECOGNITION_TEST")]
        public void Recognition()
        {
            try{
                var root=Path.GetFullPath("project");
                var path=Path.GetFullPath("recognition.json");
                var rules=new FrameRecognition();
                rules.Apply(path);
                var pages=SheetLibrary.Open(root,true,config:new SheetProject(),save:false);
                var model=pages.Single(p=>p.HasFrame&&p.File.EndsWith("图纸目录-A2.dwg"));
                var longer=pages.First(p=>p.HasFrame&&p.Paper=="A1+1/4");
                Require(model.Model&&model.Paper=="A2"&&longer.WidthMm>0,"model and extended layout");
                Log("Summary "+pages.Select(p=>p.File).Distinct().Count()+" DWG / "+pages.Count(p=>p.HasFrame)+" frames");
                IEnumerable<Control> Desc(Control parent)=>parent.Controls.Cast<Control>().SelectMany(c=>new[]{c}.Concat(Desc(c)));
                IEnumerable<TreeNode> Nodes(TreeNode n)=>new[]{n}.Concat(n.Nodes.Cast<TreeNode>().SelectMany(Nodes));
                void Capture(Form window,string name){
                    window.Refresh();
                    using(var bmp=new System.Drawing.Bitmap(window.Width,window.Height)){
                        window.DrawToBitmap(bmp,new System.Drawing.Rectangle(0,0,bmp.Width,bmp.Height));
                        bmp.Save(name+".png");
                    }
                }
                string saved="";
                using(var panel=new SheetPanel(()=>saved=SheetLibrary.Json.Serialize(SheetLibrary.Project)))
                using(var form=new Form{Opacity=0,ShowInTaskbar=false}){
                    panel.Dock=DockStyle.Fill;form.Controls.Add(panel);form.Show();
                    var tree=Desc(form).OfType<ProjectTree>().Single();
                    var all=tree.Nodes.Cast<TreeNode>().SelectMany(Nodes).ToList();
                    Require(!tree.ShowNodeToolTips&&all.All(n=>n.ToolTipText.IndexOf(root,StringComparison.OrdinalIgnoreCase)<0),"no path popups");
                    var file=all.Single(n=>Equals(n.Tag,model.File));
                    file.Expand();file.Parent.Expand();
                    tree.TopNode=file.Parent;
                    var first=tree.TopNode.Text;
                    Require(tree.TopNode!=tree.Nodes[0],"scrolled before refresh");
                    SheetLibrary.Selected.Add(longer.Key);SheetLibrary.Selected.Add(model.Key);
                    model.Title="out of date";
                    using(var menu=panel.MenuFor(file)){
                        Require(menu.Items.Cast<ToolStripItem>().Select(i=>i.Text).SequenceEqual(new[]{"打开","刷新","打开所在位置","屏蔽校验与出图"}),"DWG actions");
                        menu.Items[1].PerformClick();
                    }
                    var updated=SheetLibrary.Pages.Single(p=>p.Key==model.Key);
                    Require(tree.TopNode.Text==first,"refresh keeps top row");
                    Require(updated.Title!=model.Title&&SheetLibrary.Pages.Contains(longer)&&SheetLibrary.Selected.Count==2,"only one DWG replaced, checks retained");
                    model=updated;
                    TreeNode FindFile()=>tree.Nodes.Cast<TreeNode>().SelectMany(Nodes).Single(n=>Equals(n.Tag,model.File));
                    void Click(TreeNode node,string caption){
                        using(var menu=panel.MenuFor(node))menu.Items.Cast<ToolStripItem>().Single(x=>x.Text==caption).PerformClick();
                    }
                    var retained=FindFile();
                    var top=tree.TopNode;
                    tree.SelectRow(retained,Keys.None);
                    Click(FindFile(),"屏蔽校验与出图");
                    Require(retained==FindFile()&&retained.IsExpanded&&tree.SelectedNode==retained&&tree.TopNode==top,"mask preserves nodes and scroll");
                    Require(FindFile().ForeColor==System.Drawing.Color.Gray&&FindFile().Nodes[0].StateImageIndex==-1&&
                        !panel.CommandPages(true).Contains(model)&&!SheetLibrary.Selected.Contains(model.Key),"file blocked");
                    Click(FindFile(),"取消屏蔽");
                    Require(SheetLibrary.Included(model),"unblock file");
                    var folder=Path.GetDirectoryName(model.File);
                    Click(FindFile().Parent,"屏蔽校验与出图");
                    var config=SheetLibrary.Json.Deserialize<SheetProject>(saved);
                    Require(config.Masked(Path.Combine(folder,"sub","a.dwg"))&&!config.Masked(folder+"a\\a.dwg"),"folder path boundary");
                    Require(SheetLibrary.OutputFolder(folder,true).Count==0&&SheetLibrary.Project.Root==root,"masked source subfolder");
                    Require(FindFile().Nodes.Count>0&&FindFile().Nodes[0].ForeColor==System.Drawing.Color.Gray&&
                        FindFile().ToolTipText==""&&model.PrintIssue=="","masked browse only");
                    SheetLibrary.Selected.Clear();
                    Require(panel.CommandPages(true).All(SheetLibrary.Included)&&panel.CommandPages(true).Contains(longer),"directory excludes folder");
                    SheetLibrary.Transfer=new System.Collections.Generic.List<SheetPage>{model,longer};
                    Require(SheetLibrary.Choose().SequenceEqual(new[]{longer}),"stale transfer");
                    form.Height=660;
                    FindFile().Expand();FindFile().Parent.EnsureVisible();
                    tree.TopNode=FindFile().Parent;
                    Capture(form,"mask");
                    Click(FindFile().Parent,"取消屏蔽");
                    Require(tree.TopNode==retained.Parent&&retained.IsExpanded&&retained.ForeColor!=System.Drawing.Color.Gray,"folder unmask keeps position");
                    Click(FindFile(),"屏蔽校验与出图");
                    panel.More.Items.Cast<ToolStripItem>().Single(x=>x.Text=="取消全部屏蔽").PerformClick();
                    Require(panel.CommandPages(true).Contains(model)&&SheetLibrary.Project.Omit.Count==0,"reset all");
                    Require(tree.TopNode==retained.Parent&&FindFile()==retained&&retained.Text==Path.GetFileName(model.File),"reset preserves rows");
                    Log("PASS project masks");
                }
                using(var form=new FrameRecognitionForm{Opacity=0}){
                    form.Show();Capture(form,"rules");
                    var grid=Desc(form).OfType<DataGridView>().Single();
                    grid[0,2].Value=false;grid[4,1].Value=false;
                    rules=form.Read();
                }
                rules.Apply(path);
                rules=FrameRecognition.Load(path);
                Require(!rules.Accept(420,594)&&!rules.Accept(1051.25,594)&&rules.Accept(594,841)&&rules.Accept(297,210),"round trip, rotation and extended switches");
                Require(!SheetLibrary.Scan(model.File).Any(p=>p.HasFrame)&&!SheetLibrary.Scan(longer.File).Any(p=>p.HasFrame&&p.Paper=="A1+1/4"),"disabled sizes excluded from cached results");
                SheetLibrary.Invalidate(longer.File);
                Require(!SheetLibrary.Scan(longer.File).Any(p=>p.HasFrame&&p.Paper=="A1+1/4"),"disabled extended frame after fresh scan");
                var custom=new FrameRecognition{Other=false};
                custom.Formats[4].Long=333;custom.Validate();
                Require(custom.Accept(210,333)&&!custom.Accept(210,297)&&!custom.Accept(260,400),"editable physical dimensions");
                var keyword=new FrameRecognition{Keywords="DOES_NOT_EXIST"};
                keyword.Apply(path);
                Require(!SheetLibrary.Scan(longer.File).Any(p=>p.Valid),"keyword mismatch excludes inferred fallback");
                keyword=new FrameRecognition{Keywords="unused，g2-a1"};
                keyword.Apply(path);
                Require(SheetLibrary.Scan(longer.File).Any(p=>p.HasFrame&&p.Paper=="A1+1/4"),"nested reference keyword");
                new FrameRecognition().Apply(path);
                SheetLibrary.Transfer=new List<SheetPage>{model,longer};
                using(var print=new PrintDialogForm(Path.GetFullPath("preferences")){Opacity=0,ShowInTaskbar=false}){
                    print.Size=print.MinimumSize;print.Show();Capture(print,"layout");
                    var controls=Desc(print).ToList();
                    var button=controls.Single(c=>c.Text=="图框识别设置");
                    int Y(Control c)=>c.PointToScreen(System.Drawing.Point.Empty).Y;
                    var settings=controls.Single(c=>c.Text=="打印设置");
                    Require(Y(settings)+settings.Height<=Y(button)&&Y(button)+button.Height<=Y(controls.Single(c=>c.Text=="结果文件")),"print settings position");
                    var grid=controls.OfType<DataGridView>().Single();
                    grid[0,0].Value=false;
                    rules.Formats[2].Enabled=true;rules.Apply(path);
                    print.RefreshRecognition();
                    Require(grid.Rows.Count==1&&Equals(grid[2,0].Value,model.Number)&&Equals(grid[0,0].Value,false),"transfer scope and unchecked row preserved");
                    new FrameRecognition().Apply(path);print.RefreshRecognition();
                    Require(grid.Rows.Count==2,"re-enable size restores transferred sheets");
                    SheetLibrary.ChangeMask(model.File,true,()=>{});
                    print.RefreshRecognition();
                    Require(grid.Rows.Count==1&&Equals(grid[2,0].Value,longer.Number),"print grid excludes masked DWG");
                    var directory=new DirectoryData{Root=root,Rows=new List<DirectoryRow>{DirectoryRow.From(model,root),DirectoryRow.From(longer,root)}};
                    directory.FilterMasked();
                    Require(directory.Rows.Single().Key==longer.Key,"existing directory excludes masked DWG");
                    SheetLibrary.ChangeMask(null,false,()=>{});
                }
                Require(SheetLibrary.Pages.Count(p=>p.HasFrame)==pages.Count(p=>p.HasFrame),"frame recognition refresh");
                var last=SheetLibrary.Last;
                var original=SheetLibrary.Project;
                var bad=new SheetPage{File=Path.Combine(root,"review.dwg"),Frame="B",W=10,H=20,
                    Warning="重复图号、缺图名、子图待配对",PrintIssue="无匹配纸张"};
                bad.Details.Add(new SheetDetail{Name="节点图",Review=true});
                bad.Details.Add(new SheetDetail{Name="立面图",Number="3",Review=true});
                bad.Details.Add(new SheetDetail{Name="平面图",Number="3",Review=true});
                var good=new SheetPage{File=bad.File,Frame="A",W=10,H=20,Number="001",Title="平面"};
                var failed=new SheetPage{File=Path.Combine(root,"failed.dwg"),Warning="读取失败 "+root};
                SheetLibrary.Pages=new List<SheetPage>{good,bad,failed};
                SheetLibrary.Selected.Add(bad.Key);
                SheetLibrary.Transfer=new List<SheetPage>{bad};
                using(var panel=new SheetPanel())
                using(var form=new Form{Opacity=0,ShowInTaskbar=false}){
                    panel.Dock=DockStyle.Fill;form.Controls.Add(panel);form.Show();
                    var tree=Desc(form).OfType<ProjectTree>().Single();
                    var all=tree.Nodes.Cast<TreeNode>().SelectMany(Nodes).ToList();
                    var node=all.Single(n=>n.Tag==bad);
                    Require(node.ToolTipText.Contains("重复图号")&&node.ToolTipText.Contains("缺图名")&&
                        node.ToolTipText.Contains("无匹配纸张")&&node.ToolTipText.Contains("3 个子图")&&
                        node.Parent.ToolTipText.Contains("缺图名"),"review reasons on drawing and page");
                    Require(node.Nodes.Cast<TreeNode>().Count(n=>n.ToolTipText.Contains("重复"))==2&&
                        node.Nodes.Cast<TreeNode>().Any(n=>n.ToolTipText.Contains("未能确定")),"detail pairing reasons");
                    Require(all.Single(n=>n.Tag==good).ToolTipText==""&&all.Single(n=>Equals(n.Tag,failed.File)).ToolTipText.Contains("读取失败")
                        &&all.All(n=>!n.ToolTipText.Contains(root)),"no healthy tip or absolute path");
                    var query=Desc(panel).OfType<TextBox>().Single();
                    var filter=Desc(panel).OfType<CheckBox>().Single(c=>c.Text=="待核");
                    query.Text="review";filter.Checked=true;
                    panel.More.Items.Cast<ToolStripItem>().Single(i=>i.Text=="关闭工程").PerformClick();
                    Require(tree.Nodes.Count==0&&SheetLibrary.Pages.Count==0&&SheetLibrary.Project.Root==""&&
                        SheetLibrary.Transfer==null&&SheetLibrary.Selected.Count==0&&query.Text==""&&!filter.Checked,
                        "close project clears tree, filters and selection");
                    Require(SheetLibrary.Last==last&&original.Root==root&&File.Exists(model.File),"history, config and DWG preserved");
                    SheetLibrary.Open(root,true,config:original,save:false);
                    Require(tree.Nodes.Count>0&&panel.CommandPages(true).Any(p=>p.Key==model.Key),"reopen in same panel");
                }
                Log("Done");
            }catch(System.Exception ex){Log(ex.ToString());}
        }

        [CommandMethod("LS_PROJECT_TREE_TEST")]
        public void Test()
        {
            try
            {
                var root=Path.GetFullPath("project");
                var pages=new List<SheetPage>();
                var inputs=Directory.GetFiles(root,"*.dwg",SearchOption.AllDirectories).OrderBy(SheetPage.Natural).ToArray();
                var batch=new SheetScan.Batch();
                var watch=System.Diagnostics.Stopwatch.StartNew();
                foreach(var f in inputs)
                {
                    long before=watch.ElapsedMilliseconds;
                    var list=SheetLibrary.Scan(f,batch);pages.AddRange(list);
                    Log("ms "+(watch.ElapsedMilliseconds-before)+" "+Path.GetFileName(f));
                    Log(Path.GetFileName(f)+" | "+string.Join(" ",list.Where(p=>p.Valid).Select(p=>p.Frame+"="+p.Number+"["+string.Join(",",p.Details.Select(d=>d.Number))+"]")));
                }
                Log("Cold ms "+watch.ElapsedMilliseconds+" xrefs "+batch.References.Count);
                watch.Restart();
                var again=inputs.SelectMany(f=>SheetLibrary.Scan(f)).ToList();
                Log("Warm ms "+watch.ElapsedMilliseconds);
                Require(SheetLibrary.Json.Serialize(again)==SheetLibrary.Json.Serialize(pages),"identical repeated scan");
                var progress=new List<int>();
                try{
                    SheetLibrary.Open(root,true,(done,total,name)=>{
                        if(total!=inputs.Length||done!=progress.Count)throw new InvalidOperationException("scan progress");
                        progress.Add(100*done/total);
                        if(done==total)throw new OperationCanceledException();
                    },new SheetProject());
                }catch(OperationCanceledException){}
                Require(progress.First()==0&&progress.Last()==100&&progress.Count==inputs.Length+1,"scan progress and cancellation before replacing project");
                foreach(var g in pages.Where(p=>p.HasFrame).GroupBy(p=>p.IssueDate?.File))
                    Log("Dates "+g.Key+" "+g.Count()+" "+g.First().IssueDate?.Original+" "+g.First().IssueDate?.Problem);
                File.WriteAllText("project-pages.json",SheetLibrary.Json.Serialize(pages));
                var rotated=pages.Single(x=>x.Number=="LD-1.1");
                var directoryFrame=pages.Single(x=>x.HasFrame&&x.File.EndsWith("图纸目录-A2.dwg"));
                Require(directoryFrame.Model&&directoryFrame.Paper=="A2"&&directoryFrame.WidthMm==594&&directoryFrame.HeightMm==420&&
                    directoryFrame.Number=="LN-1.1"&&directoryFrame.Scale=="1:1","model-space directory A2 and 1:1");
                Log("rotated "+rotated.Title+" "+rotated.Scale);
                Require(rotated.Title=="公区法式花园详图一"&&rotated.Scale=="图示","rotated title and scale");
                using(var outline=BlockFindMarkers.FrameOutline(rotated.Corners,1))
                    Require(outline.Closed&&outline.NumberOfVertices==4&&Enumerable.Range(0,4).All(i=>outline.GetPoint3dAt(i).DistanceTo(rotated.Corners[i])<1e-6),"exact frame corners");
                Directory.CreateDirectory("history");
                File.WriteAllText("history/first.json",SheetLibrary.Json.Serialize(new SheetProject{Root=root}));
                File.WriteAllText("history/duplicate.json",SheetLibrary.Json.Serialize(new SheetProject{Root=root}));
                File.WriteAllText("history/bad.json","{");
                File.WriteAllText("history/new.json",SheetLibrary.Json.Serialize(new SheetProject{Root=root+"2"}));
                File.SetLastWriteTimeUtc("history/new.json",DateTime.UtcNow.AddMinutes(1));
                Require(SheetLibrary.Recent("history").SequenceEqual(new[]{root+"2",root}),"recent paths");
                SheetLibrary.Project=new SheetProject{Root=root};SheetLibrary.Pages=pages;
                Require(string.Join(",",new[]{"LT-1.10","LT-1.2","LT-1.1"}.OrderBy(SheetPage.ByNumber))=="LT-1.1,LT-1.2,LT-1.10","multi-digit sheet numbers");

                using(var panel=new SheetPanel())
                using(var f=new Form{ShowInTaskbar=false,Opacity=0,ClientSize=new System.Drawing.Size(355,710)}){
                    f.Controls.Add(panel);panel.Dock=DockStyle.Fill;f.Show();f.Refresh();
                    var controls=panel.Controls.Cast<Control>().SelectMany(c=>c.Controls.Cast<Control>()).ToList();
                    var recursive=controls.OfType<CheckBox>().Single(c=>c.Text=="子目录");
                    Require(recursive.Checked,"include subfolders by default");
                    var buttons=controls.OfType<ProjectButton>().ToList();
                    Require(buttons.Count==12,"two text and ten icon buttons");
                    void CheckBackground(System.Drawing.Color background)
                    {
                        panel.BackColor=background;
                        foreach(var bar in panel.Controls.OfType<TableLayoutPanel>())bar.BackColor=System.Drawing.Color.Transparent;
                        f.Refresh();
                        foreach(var button in buttons){
                            using(var bitmap=new System.Drawing.Bitmap(button.Width,button.Height)){
                                button.DrawToBitmap(bitmap,button.ClientRectangle);
                                foreach(int x in new[]{0,button.Width-1})
                                    foreach(int y in new[]{0,button.Height-1})
                                        if(bitmap.GetPixel(x,y).ToArgb()!=background.ToArgb())
                                            throw new InvalidOperationException($"Corner {button.Text} {button.Icon} {x}/{y} {bitmap.GetPixel(x,y)} expected {background}");
                                // Sample the inset outside the 18px glyph, including its antialiased pixels.
                                if(button.Icon.HasValue&&bitmap.GetPixel(3,button.Height/2).ToArgb()!=System.Drawing.Color.White.ToArgb())
                                    throw new InvalidOperationException("Missing icon surface "+button.Icon);
                            }
                        }
                        Log("PASS transparent corners and solid icon surfaces on "+background);
                    }
                    CheckBackground(System.Drawing.Color.FromArgb(205,222,231));
                    CheckBackground(System.Drawing.SystemColors.Control);
                    var tree=panel.Controls.OfType<ProjectTree>().Single();
                    var folders=tree.Nodes.Cast<TreeNode>().ToList();
                    IEnumerable<TreeNode> Descendants(TreeNode n)=>new[]{n}.Concat(n.Nodes.Cast<TreeNode>().SelectMany(Descendants));
                    var all=folders.SelectMany(Descendants).ToList();
                    var files=all.Where(n=>n.Tag is string).ToList();
                    var frames=all.Where(n=>n.Tag is SheetPage).ToList();
                    Log("Summary "+files.Count+" DWG / "+frames.Count+" sheets / "+all.Count(n=>n.Tag is SheetDetail)+" details");
                    Require(files.Count==inputs.Length&&frames.All(n=>n.Parent.Tag is string),"direct DWG children, no space nodes");
                    Require(files.Single(n=>n.Text=="BASE.dwg").Nodes.Count==0,"no BASE sheets");
                    Require(frames.All(n=>!((SheetPage)n.Tag).Frame.StartsWith("@")),"no inferred windows");
                    var lt=files.Single(n=>n.Text.StartsWith("LT-1.1"));
                    Require(folders.All(n=>panel.MenuFor(n)!=null)&&frames.All(n=>panel.MenuFor(n)==null),"folder mask menu");
                    using(var fileMenu=panel.MenuFor(lt))
                        Require(fileMenu.Items.Cast<ToolStripItem>().Select(i=>i.Text).SequenceEqual(new[]{"打开","刷新","打开所在位置","屏蔽校验与出图"}),"DWG actions remain separate");
                    var location=SheetPanel.FileLocation((string)lt.Tag);
                    Require(Path.GetFileName(location.FileName)=="explorer.exe"&&location.Arguments=="/select,\""+lt.Tag+"\"","select exact DWG in Explorer");
                    var detailNode=lt.Nodes[1].Nodes[0];
                    using(var menu=panel.MenuFor(detailNode)){
                        Require(menu.Items.Cast<ToolStripMenuItem>().All(i=>!i.HasDropDownItems)&&menu.Items.Cast<ToolStripItem>().Select(i=>i.Text)
                            .SequenceEqual(new[]{"索引符号","详图符号","立面符号","剖切符号"}),"only four index types for a numbered detail");
                    }
                    var detail=(SheetDetail)detailNode.Tag;
                    Require(!IndexDialog.CanIndex((SheetPage)lt.Nodes[0].Tag,detail)&&
                        !IndexDialog.CanIndex((SheetPage)lt.Nodes[1].Tag,null),"no index for an unrelated or missing detail");
                    var oldNumber=detail.Number;
                    detail.Number="";
                    Require(panel.MenuFor(detailNode)==null,"no index for unnumbered detail");
                    detail.Number=oldNumber;
                    var stale=new SheetPage{File=rotated.File,Frame=rotated.Frame,Space=rotated.Space,Title="旧图名"};
                    var manual=new SheetPage{File=rotated.File,Frame="@manual1",Manual=true};
                    var untouched=new SheetPage{File="outside.dwg",Frame="5"};
                    var config=new SheetProject{Changes=new List<SheetPage>{stale,manual,untouched}};
                    var refreshed=config.ForRefresh(new HashSet<string>{rotated.File});
                    Require(config.Changes.Count==3&&refreshed.Changes.SequenceEqual(new[]{manual,untouched})&&
                        refreshed.PreviousCorrections.Single()==stale,"refresh archives overrides only for scanned frames");
                    Require(lt.Nodes.Count==2&&((SheetPage)lt.Nodes[0].Tag).Number=="LT-1.1"&&((SheetPage)lt.Nodes[1].Tag).Number=="LT-1.2","LT-1.1 then LT-1.2");
                    Require(string.Join(",",lt.Nodes[1].Nodes.Cast<TreeNode>().Select(n=>((SheetDetail)n.Tag).Number))=="1,2,3,4","1 2 3 4");
                    Require(frames.Any(n=>n.Nodes.Cast<TreeNode>().Select(c=>((SheetDetail)c.Tag).Number).Contains("10"))&&
                        frames.All(n=>n.Nodes.Cast<TreeNode>().Select(c=>((SheetDetail)c.Tag).Number).SequenceEqual(
                            n.Nodes.Cast<TreeNode>().Select(c=>((SheetDetail)c.Tag).Number).OrderBy(SheetPage.ByNumber))),"natural detail order through 10");
                    Require(all.All(n=>n.ImageIndex>=0&&n.ImageIndex==n.SelectedImageIndex),"tree icons");
                    Require(files.Single(n=>n.Text=="BASE.dwg").StateImageIndex==-1&&lt.Nodes[1].Nodes[0].StateImageIndex==-1&&lt.StateImageIndex==0,"only eligible nodes have checkboxes");
                    panel.ExpandTo(3);tree.TopNode=lt.Parent;
                    tree.SelectRow(lt.Nodes[0],Keys.None);tree.SelectRow(lt.Nodes[1],Keys.Control);
                    Require(panel.DateTargets().Count==2,"highlighted frames for date change");
                    Require(panel.CommandPages(true).Count==frames.Count&&panel.CommandPages(false).Count==0,"no checks means full directory only");
                    ClickCheck(tree,lt.Nodes[1]);
                    Require(panel.CommandPages(true).Count==2&&lt.StateImageIndex==1,"Ctrl group check");
                    ClickCheck(tree,lt.Nodes[0]);
                    Require(SheetLibrary.Selected.Count==0,"Ctrl group uncheck");
                    tree.SelectRow(lt.Nodes[0],Keys.None);tree.SelectRow(lt.Nodes[1],Keys.Shift);
                    ClickCheck(tree,lt.Nodes[0]);
                    Require(SheetLibrary.Selected.Count==2,"Shift group check");
                    tree.SelectRow(lt.Nodes[0],Keys.None);ClickCheck(tree,lt.Nodes[0]);
                    Require(SheetLibrary.Selected.Count==1&&lt.StateImageIndex==2,"partial DWG");
                    var bounds=lt.Nodes[0].Bounds;
                    Require(Enumerable.Range(1,bounds.Left).Any(dx=>tree.HitTest(bounds.Left-dx,bounds.Top+8).Location==TreeViewHitTestLocations.StateImage),"clickable state image");
                    lt.Checked=true;
                    panel.ExpandTo(-1);
                    Require(folders.All(n=>!n.IsExpanded),"collapse");
                    panel.ExpandTo(1);
                    Require(folders.All(n=>n.IsExpanded)&&files.All(n=>!n.IsExpanded),"DWG level");
                    panel.ExpandTo(2);
                    Require(lt.IsExpanded&&!lt.Nodes[1].IsExpanded,"sheet level");
                    panel.ExpandTo(3);
                    Require(lt.Nodes[1].IsExpanded&&lt.Checked&&SheetLibrary.Selected.Count==2,"expanded detail level and checks");
                    tree.SelectRow(lt.Nodes[0],Keys.None);tree.SelectRow(lt.Nodes[1],Keys.Control);
                    tree.TopNode=lt.Parent;
                    f.Refresh();
                    void Snap(string file){
                        using(var bmp=new System.Drawing.Bitmap(panel.Width,panel.Height)){
                            panel.DrawToBitmap(bmp,panel.ClientRectangle);bmp.Save(file+".png");}
                    }
                    Snap("panel");
                    f.ClientSize=new System.Drawing.Size(292,490);f.Refresh();
                    Snap("compact");
                    Require(recursive.Right<=recursive.Parent.Controls.OfType<Button>().Single(b=>b.Text.StartsWith("更多")).Left,"compact subfolder label fits");
                    var mode=panel.Controls.Cast<Control>().SelectMany(c=>c.Controls.Cast<Control>()).OfType<ComboBox>().Single();
                    mode.SelectedIndex=1;Require(tree.Nodes.Count==inputs.Length&&tree.Nodes.Cast<TreeNode>().All(n=>n.Tag is string),"file view");
                    mode.SelectedIndex=2;Require(tree.Nodes.Count==frames.Count&&tree.Nodes.Cast<TreeNode>().All(n=>n.Tag is SheetPage),"number view");
                    Require(SheetLibrary.Selected.Count==2&&tree.Nodes.Cast<TreeNode>().Count(n=>n.Checked)==2,"retain checked across modes");
                    var actions=buttons.Where(b=>b.Icon.HasValue).ToList();
                    Require(actions.Count==10&&actions.All(b=>b.Text==""),"ten compact toolbar icons");
                    actions.Single(b=>b.Icon==ProjectIcon.Clear).PerformClick();
                    Require(SheetLibrary.Selected.Count==0,"clear checks");
                    var selected=new[]{"LD-1.1","LD-1.2","LD-1.3","LT-1.1","LT-1.2"};
                    foreach(var p in pages.Where(p=>selected.Contains(p.Number)))SheetLibrary.Selected.Add(p.Key);
                    var print=panel.CommandPages(false).Select(p=>new PrintPage{Page=p,Name=p.Number}).ToList();
                    Require(print.Count==5&&print.Select(r=>r.Page.File).Distinct().Count()==2,"five checked A2 sheets in two files");
                    var plan=new PrintPlan{Device=LandscapePlotter.Device,Folder=Path.GetFullPath("工程打印"),Root=root};
                    LandscapePlotter.Inspect(pages);
                    var real=pages.Where(p=>p.HasFrame).ToList();
                    Require(real.All(p=>p.PrintIssue=="")&&real.Any(p=>p.Paper=="A1+1/4"),"built-in PDF plotter accepts project sheets");
                    SheetLibrary.Transfer=real;
                    using(var dialog=new PrintDialogForm{Opacity=0,ShowInTaskbar=false}){
                        dialog.Show();dialog.PrepareJob();
                        Require(dialog.Items.Count==real.Count&&dialog.Items.Any(r=>r.Page.Number=="LD-1.2")&&
                            dialog.Items.Any(r=>r.Page.Details.Count==0),"check all actual frames including unmatched and missing details");
                    }
                    var longer=real.First(p=>p.Number=="LP-1.1"&&p.Paper=="A1+1/4");
                    print.Add(new PrintPage{Page=longer,Name=longer.Number});
                    var media=LandscapePlotter.Load();
                    var jobTime=System.Diagnostics.Stopwatch.StartNew();
                    PrintProgressDialog.Run(print,plan,media);
                    var finished=DateTime.UtcNow;
                    Log($"Batch {jobTime.Elapsed.TotalSeconds:0.00}s for {print.Count} sheets");
                    if(print.All(p=>File.Exists(p.File)))
                        Log($"Last PDF write to results {(finished-print.Max(p=>File.GetLastWriteTimeUtc(p.File))).TotalSeconds:0.00}s");
                    foreach(var item in print)Log(item.Page.Number+" "+item.State);
                    Require(print.All(r=>r.State.StartsWith("成功")&&File.Exists(Path.Combine(plan.Folder,r.Name+".pdf"))&&
                        SheetLibrary.Find(r.Page.File)==null&&SheetLibrary.Stamp(r.Page.File)==r.Page.Stamp),"unattended project plot with unchanged sources");
                }
                var targets=pages.Where(p=>p.HasFrame&&p.IssueDate?.Problem==""&&p.IssueDate.Shared).ToList();
                using(var dates=new SheetDateForm(pages.Where(p=>p.HasFrame).Take(10).ToList()){Opacity=0}){
                    dates.Show();dates.Refresh();
                    using(var bmp=new System.Drawing.Bitmap(dates.Width,dates.Height)){
                        dates.DrawToBitmap(bmp,new System.Drawing.Rectangle(0,0,bmp.Width,bmp.Height));bmp.Save("dates.png");}
                }
                Require(targets.Count>0,"found dates");
                var sample=targets.First();
                var path=sample.IssueDate.File;
                Require(Path.GetFullPath(path).StartsWith(root+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase),"only edit isolated test copy");
                var change=targets.Where(p=>p.IssueDate.File==path).ToList();
                var newDate=new DateTime(2027,3,15);
                Require(SheetDate.Save(change,newDate,false).Count==0,"protected shared dates");
                var result=SheetDate.Save(change,newDate,true);
                Log("Write "+string.Join(" | ",result.Values.Distinct()));
                Require(result.Count==change.Count&&result.Values.All(v=>v=="已保存"),"save date group");
                var after=SheetLibrary.Scan(sample.File).Single(p=>p.Key==sample.Key);
                Require(after.IssueDate.Original==sample.IssueDate.Format(newDate),"dependency invalidation and date readback");
                Require(Directory.GetFiles(Path.GetDirectoryName(path),Path.GetFileName(path)+".*.bak").Length==1,"one backup per source");
                Log("DONE");
            }catch(System.Exception ex){Log(ex.ToString());}
        }
    }
}
