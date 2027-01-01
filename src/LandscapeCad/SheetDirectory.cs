using System;
using System.IO;
using System.Linq;
using System.Drawing;
using System.Xml.Linq;
using System.Collections.Generic;
using System.Windows.Forms;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using Autodesk.AutoCAD.EditorInput;
using Cad=Autodesk.AutoCAD.ApplicationServices.Application;
using Document=Autodesk.AutoCAD.ApplicationServices.Document;
using static CadPlugins.LandscapeCad.SheetUi;

namespace CadPlugins.LandscapeCad
{
    public sealed class DirectoryRow
    {
        public bool Include=true;
        public string Section="",Key="",Note="";
        public string[] Values=new string[4],Original=new string[4];
        internal static DirectoryRow From(SheetPage p,string root){
            var values=new[]{p.Number,p.Title,p.Paper,p.Scale};
            return new DirectoryRow{Section=SheetLibrary.Chapter(p.File,root),Key=p.Key,Values=values,Original=values.ToArray()};
        }
    }
    public sealed class DirectoryData
    {
        public string Title="图纸目录",Root="",Id=Guid.NewGuid().ToString("N");
        public string[] Headers={"序号","图号","图名","图幅","比例","备注"};
        public List<DirectoryRow> Rows=new List<DirectoryRow>();
        public List<string> Handles=new List<string>(),Removed=new List<string>();
        public bool Recursive=true,Vertical;
        public double Text=3.5,TitleHeight=10,Height=7,Unit=1;
        public int Limit;
        internal void FilterMasked()
        {
            var project=SheetLibrary.Config(Root);
            Rows.RemoveAll(r=>!string.IsNullOrEmpty(r.Key)&&project.Masked(r.Key.Split('|')[0]));
        }
        internal List<List<string[]>> Pages()
        {
            var pages=new List<List<string[]>>();List<string[]> page=null;
            int i=0;string section=null;
            foreach(var r in Rows.Where(x=>x.Include)){
                bool split=i>0&&Limit>0&&i%Limit==0;
                if(i==0||split){page=new List<string[]>{Headers};pages.Add(page);}
                if(r.Section!=""&&(section!=r.Section||split))page.Add(new[]{r.Section+(split&&section==r.Section?"（续）":"")});
                section=r.Section;
                page.Add(new[]{(++i).ToString()}.Concat(r.Values).Concat(new[]{r.Note}).ToArray());
            }
            return pages;
        }
    }
    internal static class SheetGrid
    {
        internal static DataGridView Create(params string[] titles)=>Configure(new SingleCellCopyGrid(),titles);
        internal static DataGridView Configure(DataGridView g,params string[] titles)
        {
            g.Dock=DockStyle.Fill;g.RowHeadersVisible=false;g.SelectionMode=DataGridViewSelectionMode.FullRowSelect;
            g.AllowUserToAddRows=false;g.AllowUserToDeleteRows=false;g.AllowUserToResizeRows=false;g.EditMode=DataGridViewEditMode.EditOnKeystrokeOrF2;
            g.BackgroundColor=Color.White;g.BorderStyle=BorderStyle.FixedSingle;g.GridColor=Color.FromArgb(210,220,224);g.AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.Fill;
            g.AlternatingRowsDefaultCellStyle.BackColor=Color.FromArgb(255,255,227);
            g.DefaultCellStyle.SelectionBackColor=Color.FromArgb(209,231,244);g.DefaultCellStyle.SelectionForeColor=Color.Black;
            g.RowTemplate.Height=24;g.Columns.Add(new DataGridViewCheckBoxColumn{HeaderText="选",FillWeight=30,MinimumWidth=32});
            foreach(string t in titles)g.Columns.Add(new DataGridViewTextBoxColumn{HeaderText=t,SortMode=DataGridViewColumnSortMode.NotSortable,MinimumWidth=42});
            g.CurrentCellDirtyStateChanged+=(s,e)=>{if(g.IsCurrentCellDirty&&g.CurrentCell is DataGridViewCheckBoxCell)g.CommitEdit(DataGridViewDataErrorContexts.Commit);};
            g.CellDoubleClick+=(s,e)=>{if(e.RowIndex>=0&&e.ColumnIndex>0&&!g.CurrentCell.ReadOnly)g.BeginEdit(true);};
            g.ColumnHeaderMouseClick+=(s,e)=>{if(e.ColumnIndex==0)Check(g,!g.Rows.Cast<DataGridViewRow>().All(r=>Equals(r.Cells[0].Value,true)));};
            g.AllowDrop=true;
            Rectangle dragArea=Rectangle.Empty;
            g.CellMouseDown+=(s,e)=>{
                dragArea=Rectangle.Empty;
                if(e.Button!=MouseButtons.Left||e.RowIndex<0||e.ColumnIndex!=1||Control.ModifierKeys!=Keys.None)return;
                var p=g.PointToClient(Cursor.Position);var size=SystemInformation.DragSize;
                dragArea=new Rectangle(p.X-size.Width/2,p.Y-size.Height/2,size.Width,size.Height);
            };
            g.MouseUp+=(s,e)=>dragArea=Rectangle.Empty;
            g.MouseMove+=(s,e)=>{
                if(dragArea.IsEmpty||e.Button!=MouseButtons.Left||dragArea.Contains(e.Location))return;
                dragArea=Rectangle.Empty;g.DoDragDrop(g,DragDropEffects.Move);
            };
            g.DragOver+=(s,e)=>{if(e.Data.GetData(typeof(DataGridView))==g)e.Effect=DragDropEffects.Move;};
            g.DragDrop+=(s,e)=>{var pt=g.PointToClient(new Point(e.X,e.Y));int i=g.HitTest(pt.X,pt.Y).RowIndex;Move(g,i<0?g.Rows.Count:i);};
            return g;
        }

        internal static void Check(DataGridView g,bool value){g.EndEdit();foreach(DataGridViewRow r in g.Rows)r.Cells[0].Value=value;}
        internal static void Move(DataGridView g,int pos)
        {
            g.EndEdit();var rows=g.SelectedRows.Cast<DataGridViewRow>().OrderBy(r=>r.Index).ToArray();
            if(rows.Length==0||rows.Any(r=>r.Index==pos))return;
            pos-=rows.Count(r=>r.Index<pos);foreach(var r in rows)g.Rows.Remove(r);
            g.ClearSelection();foreach(var r in rows){g.Rows.Insert(pos++,r);r.Selected=true;}
        }
    }
    internal sealed class DirectoryEditor:Form
    {
        readonly DirectoryData d;
        readonly DataGridView grid;
        readonly NumericUpDown height,title,text,limit;
        readonly ComboBox direction=Combo(new[]{"向右排","向下排"},80);
        readonly TextBox name;
        readonly Stack<string> history=new Stack<string>();
        readonly Label count=Caption("");
        bool filling;
        internal DirectoryEditor(DirectoryData data)
        {
            d=data;Init(this,"图纸目录 · 表格数据调整",1020,548);
            d.FilterMasked();
            grid=SheetGrid.Create(d.Headers);grid.Columns[1].ReadOnly=true;grid.Columns[1].FillWeight=48;
            grid.Columns[3].FillWeight=245;grid.Columns[6].FillWeight=170;
            Controls.Add(grid);
            NumericUpDown Num(double v,bool integral=false)=>new NumericUpDown{DecimalPlaces=integral?0:2,Width=65,Minimum=integral?0:.1m,Maximum=10000,Value=(decimal)v,Margin=new Padding(2,5,2,2)};
            height=Num(d.Height);text=Num(d.Text);title=Num(d.TitleHeight);limit=Num(d.Limit,true);direction.SelectedIndex=d.Vertical?1:0;
            name=new TextBox{Text=d.Title,Width=178,Margin=new Padding(2,5,2,0)};
            Controls.Add(Bar(Caption("表名"),name,Caption("双击编辑，Ctrl / Shift 多选，拖动序号排序，单击章节折叠，双击章名修改"),count));
            var a=Bar(Button("快速报表",Excel),Button("列头设置",Headers),Button("加图纸",()=>ReadList(true),66),Button("加空行",()=>Add(false),65),Button("加章节",()=>Add(true),65),
                Button("删除",Remove,52),Button("图号排序",Sort),Button("重新读取",()=>ReadList(false)),Button("撤销",Undo,52),Button("送打印",()=>Finish(true),68));
            var b=Bar(Caption("标题字高"),title,Caption("表格行高"),height,Caption("每页行数 · 0 不分页"),limit,Caption("文字高度"),text,direction,
                Button("确定",()=>Finish(false),78,true),Button("取消",()=>Close()));
            a.Dock=b.Dock=DockStyle.Bottom;Controls.Add(a);Controls.Add(b);
            grid.CellBeginEdit+=(s,e)=>Push();
            grid.CellValueChanged+=(s,e)=>{if(filling||e.RowIndex<0||e.ColumnIndex!=0)return;
                var row=grid.Rows[e.RowIndex];if(row.Tag is string){filling=true;for(int i=e.RowIndex+1;i<grid.Rows.Count&&grid.Rows[i].Tag is DirectoryRow;i++)grid.Rows[i].Cells[0].Value=row.Cells[0].Value;filling=false;}UpdateCount();};
            grid.CellClick+=(s,e)=>{if(e.RowIndex<0||e.ColumnIndex!=1||!(grid.Rows[e.RowIndex].Tag is string))return;
                for(int i=e.RowIndex+1;i<grid.Rows.Count&&grid.Rows[i].Tag is DirectoryRow;i++)grid.Rows[i].Visible=!grid.Rows[i].Visible;};
            grid.KeyDown+=(s,e)=>{if(e.Control&&e.KeyCode==Keys.Z){e.Handled=true;Undo();}};
            grid.DragEnter+=(s,e)=>Push();
            grid.DragDrop+=(s,e)=>{CollectRows();Fill();};
            limit.ValueChanged+=(s,e)=>UpdateCount();
            Fill();
        }
        void UpdateCount(){int n=grid.Rows.Cast<DataGridViewRow>().Count(r=>r.Tag is DirectoryRow&&Equals(true,r.Cells[0].Value));count.Text=$"选中 {n} 张   ·   {(limit.Value==0?1:Math.Ceiling(n/limit.Value))} 表";}
        void Fill()
        {
            filling=true;grid.Rows.Clear();int i=0;string last=null;
            foreach(var r in d.Rows){
                if(last!=r.Section)Group(r.Section,grid.Rows.Count);
                last=r.Section;
                var v=new object[]{r.Include,++i}.Concat(r.Values).Concat(new[]{r.Note}).ToArray();
                var row=grid.Rows[grid.Rows.Add(v)];row.Tag=r;row.Cells[2].ToolTipText=r.Key;
            }
            filling=false;UpdateCount();
        }
        void Group(string title,int index)
        {
            grid.Rows.Insert(index,true,"±",title);var row=grid.Rows[index];row.Tag=title;
            row.DefaultCellStyle.BackColor=Color.FromArgb(221,239,236);row.DefaultCellStyle.ForeColor=Teal;
            for(int i=3;i<=6;i++)row.Cells[i].ReadOnly=true;
        }
        void CollectRows()
        {
            string group="";d.Rows.Clear();
            foreach(DataGridViewRow row in grid.Rows){
                string V(int i)=>Convert.ToString(row.Cells[i].Value);
                if(row.Tag is string){group=V(2);continue;}
                var r=(DirectoryRow)row.Tag;r.Section=group;r.Values=Enumerable.Range(2,4).Select(V).ToArray();r.Note=V(6);r.Include=Equals(row.Cells[0].Value,true);d.Rows.Add(r);
            }
        }
        void Push(){if(!filling){CollectRows();history.Push(SheetLibrary.Json.Serialize(d.Rows));}}
        void Undo(){if(history.Count>0){d.Rows=SheetLibrary.Json.Deserialize<List<DirectoryRow>>(history.Pop());Fill();}}
        void Headers(){
            string s=Ask("按列填写，以 | 分隔",string.Join("|",d.Headers));if(s=="")return;
            var titles=s.Split('|');if(titles.Length!=6)throw new InvalidOperationException("请提供六列标题。");
            d.Headers=titles;for(int i=0;i<6;i++)grid.Columns[i+1].HeaderText=titles[i];
        }
        void Add(bool group){
            Push();int i=grid.CurrentRow?.Index+1??grid.Rows.Count;
            if(group){var s=Ask("章节名称","新章节");if(s!="")Group(s,i);}
            else{grid.Rows.Insert(i,true,"+");grid.Rows[i].Tag=new DirectoryRow();}
            UpdateCount();
        }
        void Remove(){
            Push();foreach(var r in grid.SelectedRows.Cast<DataGridViewRow>().ToArray()){
                if(r.Tag is DirectoryRow row&&row.Key!="")d.Removed.Add(row.Key);
                grid.Rows.Remove(r);
            }CollectRows();Fill();
        }
        void Sort(){Push();d.Rows=d.Rows.GroupBy(r=>r.Section).SelectMany(g=>g.OrderBy(r=>SheetPage.Natural(r.Values[0]))).ToList();Fill();}
        void ReadList(bool add)
        {
            Push();var pages=add?SheetLibrary.Choose():SheetLibrary.OutputFolder(d.Root,d.Recursive).Where(p=>p.Valid&&SheetLibrary.Included(p)).ToList();
            d.FilterMasked();
            var map=pages.ToDictionary(p=>p.Key);int changed=0,lost=0;
            foreach(var r in d.Rows.Where(r=>r.Key!="")){
                if(!map.TryGetValue(r.Key,out var p)){lost++;continue;}map.Remove(r.Key);
                if(add)continue;
                var newVals=DirectoryRow.From(p,d.Root).Values;
                for(int k=0;k<4;k++){if(r.Values[k]==r.Original[k]&&newVals[k]!=r.Values[k]){r.Values[k]=newVals[k];changed++;}}
                r.Original=newVals;
            }
            var extra=map.Values.Where(p=>add||!d.Removed.Contains(p.Key)).ToList();
            if(MessageBox.Show($"新增 {extra.Count} 行，更新 {changed} 项，保留失联行 {(add?0:lost)} 行。应用更改？","读取图纸",MessageBoxButtons.OKCancel)!=DialogResult.OK){Undo();return;}
            d.Rows.AddRange(extra.Select(p=>DirectoryRow.From(p,d.Root)));Fill();
        }
        void Excel()
        {
            grid.EndEdit();CollectRows();XNamespace ns="http://schemas.openxmlformats.org/spreadsheetml/2006/main";
            var rows=new XElement(ns+"sheetData");int i=0;
            foreach(var page in d.Pages())foreach(var row in page){i++;rows.Add(new XElement(ns+"row",new XAttribute("r",i),row.Select((t,j)=>PointScheduleExcel.Cell(t,j,i,row.Length==1||row==d.Headers?1:0,false))));}
            var path=Path.Combine(Path.GetTempPath(),"图纸目录-"+Guid.NewGuid().ToString("N")+".xlsx");
            PointScheduleExcel.WriteWorkbook(path,"图纸目录",new XElement(ns+"worksheet",new XElement(ns+"cols",new XElement(ns+"col",new XAttribute("min",1),new XAttribute("max",6),new XAttribute("width",25),new XAttribute("customWidth",1))),rows));
            PointScheduleExcel.OpenFile(path);
        }
        void Finish(bool plot)
        {
            grid.EndEdit();CollectRows();if(!d.Rows.Any(r=>r.Include))throw new InvalidOperationException("请至少勾选一张图纸。");
            d.Title=name.Text;d.Height=(double)height.Value;d.Text=(double)text.Value;d.TitleHeight=(double)title.Value;d.Limit=(int)limit.Value;d.Vertical=direction.SelectedIndex>0;
            if(plot){
                var source=SheetLibrary.Project.Root==d.Root?SheetLibrary.Pages:SheetLibrary.OutputFolder(d.Root,d.Recursive);
                var list=d.Rows.Where(r=>r.Include).Select(r=>source.Find(p=>p.Key==r.Key&&p.Valid&&SheetLibrary.Included(p))).Where(p=>p!=null).ToList();
                if(list.Count==0)throw new InvalidOperationException("请先重新读取图纸。");
                if(MessageBox.Show($"将转到打印 {list.Count} 张，目录修改不会保存。继续？","送打印",MessageBoxButtons.OKCancel)!=DialogResult.OK)return;
                SheetLibrary.Transfer=list;Cad.DocumentManager.MdiActiveDocument.SendStringToExecute("LANDCAD_BATCHPLOT\n",true,false,false);Close();return;
            }
            DialogResult=DialogResult.OK;
        }
    }

    internal static class SheetDirectory
    {
        internal static void Edit(Document doc,Transaction tx,Table table)
        {
            var d=SheetRecords.Read<DirectoryData>(table,tx,SheetRecords.Directory);
            using(var form=new DirectoryEditor(d))if(Cad.ShowModalDialog(form)!=DialogResult.OK)return;
            Put(doc.Database,tx,d,table.Position,table);
        }
        internal static List<Table> Put(Database db,Transaction tx,DirectoryData d,Point3d pos,Table original=null)
        {
            var space=(BlockTableRecord)tx.GetObject(original?.OwnerId??db.CurrentSpaceId,OpenMode.ForRead);
            var old=new List<Table>();
            DirectoryData previous=null;
            if(original!=null)
            {
                previous=SheetRecords.Read<DirectoryData>(original,tx,SheetRecords.Directory);
                if(previous==null)throw new InvalidOperationException("无法读取原图纸目录。");
                if(!previous.Handles.Contains(original.Handle.ToString())){old.Add(original);d.Id=Guid.NewGuid().ToString("N");}
                else foreach(string id in previous.Handles){
                    var t=Drawing.Find(db,tx,id,space.ObjectId) as Table;
                    // Keep page indexes stable when a page has been erased in CAD.
                    old.Add(t!=null&&SheetRecords.Read<DirectoryData>(t,tx,SheetRecords.Directory)?.Id==previous.Id?t:null);
                }
            }
            var made=new List<Table>();double u=d.Unit;
            var priorPages=previous?.Pages();
            var pages=d.Pages();var widths=new double[]{12,36,64,24,22,46};
            if(pages.Count==0)throw new InvalidOperationException("请至少勾选一张图纸。");
            if(pages.Count>old.Count||old.Take(pages.Count).Any(t=>t==null))
            using(var measure=new MText{TextStyleId=db.Textstyle,TextHeight=u*d.Text}){
                foreach(var row in pages.SelectMany(p=>p).Where(r=>r.Length==6))for(int i=0;i<6;i++){
                    measure.Contents=Escape(row[i]);widths[i]=Math.Max(widths[i],measure.ActualWidth/u+d.Text*1.1);
                }
            }
            foreach(var page in pages)
            {
                var before=old.ElementAtOrDefault(made.Count);
                if(before!=null){
                    UpdatePage(before,previous,priorPages.ElementAtOrDefault(made.Count),d,page);
                    made.Add(before);
                    pos=NextPosition(before,d);
                    continue;
                }
                var table=new Table{TableStyle=db.Tablestyle,Position=pos};
                Drawing.Append(space,tx,table,Drawing.Layer(db,tx,"出图-目录",0xffffff));
                table.SetSize(page.Count+1,6);table.IsTitleSuppressed=false;table.IsHeaderSuppressed=false;
                table.HorizontalCellMargin=u*.6;table.VerticalCellMargin=u*.25;
                void Cell(int row,int col,string value,double h){
                    var c=table.Cells[row,col];c.TextStyleId=db.Textstyle;c.TextHeight=h*u;c.TextString=Escape(value);
                    c.Alignment=row>0&&page[row-1].Length==1?CellAlignment.MiddleLeft:CellAlignment.MiddleCenter;
                }
                for(int i=0;i<6;i++)table.Columns[i].Width=widths[i]*u;
                if(table.Cells[0,0].IsMerged!=true)table.MergeCells(CellRange.Create(table,0,0,0,5));
                Cell(0,0,d.Title,d.TitleHeight);table.Rows[0].Height=(d.TitleHeight*1.65+2)*u;
                for(int i=0;i<page.Count;i++){
                    var row=page[i];
                    if(row.Length==1)table.MergeCells(CellRange.Create(table,i+1,0,i+1,5));
                    for(int c=0;c<row.Length;c++)Cell(i+1,c,row[c],d.Text);
                    table.Rows[i+1].Height=Math.Max(d.Text*1.35,d.Height)*u;
                }
                table.GenerateLayout();table.RecomputeTableBlock(true);made.Add(table);
                pos=NextPosition(table,d);
            }
            d.Handles=made.Select(t=>t.Handle.ToString()).ToList();
            foreach(var t in made)SheetRecords.Save(t,tx,SheetRecords.Directory,d);
            foreach(var t in old.Skip(made.Count).Where(t=>t!=null)){if(!t.IsWriteEnabled)t.UpgradeOpen();t.Erase();}
            return made;
        }
        static Point3d NextPosition(Table table,DirectoryData d)=>table.Position+
            (d.Vertical?-Vector3d.YAxis*(table.Height+12*d.Unit):Vector3d.XAxis*(table.Width+12*d.Unit));

        static void UpdatePage(Table table,DirectoryData previous,List<string[]> prior,DirectoryData d,List<string[]> page)
        {
            if(table.Columns.Count!=6||prior==null||table.Rows.Count!=prior.Count+1)
                throw new InvalidOperationException("CAD 表格的行列结构与目录记录不一致，为避免覆盖手工内容，本次未修改。");
            if(!table.IsWriteEnabled)table.UpgradeOpen();
            // Compare against the last saved directory, not the current cell text:
            // unchanged cells may carry CAD formatting, fields or manual edits.
            bool resize=d.Height!=previous.Height;
            bool text=d.Text!=previous.Text;
            bool title=d.TitleHeight!=previous.TitleHeight;
            bool changed=resize||text||title||page.Count!=prior.Count||d.Title!=previous.Title;
            if(d.Title!=previous.Title)SetContent(table.Cells[0,0],d.Title);
            if(title){
                table.Cells[0,0].TextHeight=d.TitleHeight*d.Unit;
                table.Rows[0].Height=(d.TitleHeight*1.65+2)*d.Unit;
            }
            if(page.Count>prior.Count)
                table.InsertRowsAndInherit(prior.Count+1,prior.Count,page.Count-prior.Count);
            else if(page.Count<prior.Count)
                table.DeleteRows(page.Count+1,prior.Count-page.Count);
            for(int i=0;i<page.Count;i++){
                var row=page[i];
                var old=prior.ElementAtOrDefault(i);
                int r=i+1;
                bool section=row.Length==1;
                bool switchKind=section!=(old?.Length==1);
                if(switchKind){
                    if(section)table.MergeCells(CellRange.Create(table,r,0,r,5));
                    else table.UnmergeCells(table.Cells[r,0].GetMergeRange());
                    table.Cells[r,0].Alignment=section?CellAlignment.MiddleLeft:CellAlignment.MiddleCenter;
                    changed=true;
                }
                for(int c=0;c<row.Length;c++){
                    if(old==null||switchKind||(row[c]??"")!=(old[c]??"")){
                        SetContent(table.Cells[r,c],row[c]);
                        changed=true;
                    }
                    if(text)table.Cells[r,c].TextHeight=d.Text*d.Unit;
                }
                if(resize)table.Rows[r].Height=Math.Max(d.Text*1.35,d.Height)*d.Unit;
            }
            if(changed)table.RecomputeTableBlock(true);
        }
        static void SetContent(Cell cell,string value)
        {
            cell.SetValue(Escape(value),ParseOption.PreserveMtextFormat);
        }
        static string Escape(string v)=>(v??"").Replace(@"\",@"\\").Replace("{",@"\{").Replace("}",@"\}");
    }
    public sealed partial class Commands
    {
        [CommandMethod("LANDCAD_DIRECTORY")]public void SheetList()=>Run((doc,db,ed)=>{
            bool fromProject=SheetLibrary.Transfer!=null;var list=SheetLibrary.Choose(out var root);if(list.Count==0)throw new InvalidOperationException("没有可列入目录的图纸，请检查图框和工程屏蔽状态。");
            var d=new DirectoryData{Root=root,Recursive=SheetLibrary.Project.Recursive};
            d.Rows=list.Select(p=>DirectoryRow.From(p,d.Root)).ToList();
            if(!fromProject)d.Rows=d.Rows.OrderBy(r=>SheetPage.Natural(r.Section)).ThenBy(r=>SheetPage.Natural(r.Values[0])).ToList();
            using(var form=new DirectoryEditor(d))if(Cad.ShowModalDialog(form)!=DialogResult.OK)return;
            var result=ed.GetPoint("\n指定图纸目录左上角: ");if(result.Status!=PromptStatus.OK)return;
            using(var tx=db.TransactionManager.StartTransaction()){
                var settings=Drawing.ReadSettings(db,tx);d.Unit=db.TileMode?settings.ActiveScale/(settings.MillimetersPerUnit>0?settings.MillimetersPerUnit:1):1;
                SheetDirectory.Put(db,tx,d,result.Value.TransformBy(ed.CurrentUserCoordinateSystem));tx.Commit();
            }
        },false);
    }
}
