using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Cad=Autodesk.AutoCAD.ApplicationServices.Core.Application;
using static CadPlugins.LandscapeCad.SheetUi;
using static CadPlugins.LandscapeCad.PrintUi;

namespace CadPlugins.LandscapeCad
{
    // Native grid selection normally collapses before CellClick. Preserve the highlighted
    // rows while the user edits a paper or style, independently of the print checkboxes.
    internal sealed class PrintListGrid:DataGridView
    {
        DataGridViewCell pressed,editing;
        DataGridViewRow[] targets;
        object original;
        string picked;
        internal Action<DataGridViewCell,DataGridViewRow[],string> ChoiceAccepted;

        protected override void OnMouseDown(MouseEventArgs e)
        {
            pressed=null;
            var hit=HitTest(e.X,e.Y);
            if(e.Button==MouseButtons.Left){
                if(hit.Type==DataGridViewHitTestType.None){
                    EndEdit();ClearSelection();return;
                }
                if(ModifierKeys==Keys.None&&hit.Type==DataGridViewHitTestType.Cell
                    &&this[hit.ColumnIndex,hit.RowIndex] is DataGridViewComboBoxCell cell){
                    if(!EndEdit())return;
                    var rows=cell.OwningRow.Selected?SelectedRows.Cast<DataGridViewRow>().ToArray():new[]{cell.OwningRow};
                    Focus();CurrentCell=cell;ClearSelection();
                    foreach(var row in rows)row.Selected=true;
                    pressed=cell;Capture=true;
                    return;
                }
            }
            base.OnMouseDown(e);
        }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            var cell=pressed;pressed=null;
            if(cell==null){base.OnMouseUp(e);return;}
            Capture=false;
            var hit=HitTest(e.X,e.Y);
            if(hit.RowIndex==cell.RowIndex&&hit.ColumnIndex==cell.ColumnIndex
                &&CurrentCell==cell&&BeginEdit(true)&&EditingControl is ComboBox combo)
                combo.DroppedDown=true;
        }
        protected override void OnCellBeginEdit(DataGridViewCellCancelEventArgs e)
        {
            base.OnCellBeginEdit(e);
            if(e.Cancel||!(CurrentCell is DataGridViewComboBoxCell))return;
            editing=CurrentCell;original=editing.Value;picked=null;
            targets=CurrentRow.Selected?SelectedRows.Cast<DataGridViewRow>().ToArray():new[]{CurrentRow};
        }
        protected override void OnEditingControlShowing(DataGridViewEditingControlShowingEventArgs e)
        {
            base.OnEditingControlShowing(e);
            if(e.Control is ComboBox combo){
                combo.SelectionChangeCommitted-=Picked;
                combo.SelectionChangeCommitted+=Picked;
                combo.DropDownClosed-=CloseChoice;
                combo.DropDownClosed+=CloseChoice;
            }
        }
        // The native dropdown may restore the old text while closing. Keep the
        // committed value, even when reselecting it to apply to other rows.
        void Picked(object sender,EventArgs e){picked=((ComboBox)sender).SelectedItem as string;}
        void CloseChoice(object sender,EventArgs e)
        {
            var cell=editing;
            if(IsHandleCreated&&!Disposing)BeginInvoke((Action)(()=>{
                if(cell!=null&&editing==cell&&CurrentCell==cell&&sender is ComboBox box&&!box.DroppedDown)EndEdit();
            }));
        }
        protected override void OnCellEndEdit(DataGridViewCellEventArgs e)
        {
            var cell=editing;editing=null;
            var rows=targets;targets=null;
            string value=picked??(cell!=null&&!Equals(original,cell.Value)?cell.Value as string:null);
            base.OnCellEndEdit(e);
            if(cell!=null&&value!=null)ChoiceAccepted?.Invoke(cell,rows,value);
        }
    }

    internal sealed class PrintDialogForm:Form
    {
        const string Inherit="选定样式";
        const int ScaleColumn=6,NameColumn=7,CheckColumn=8,StyleColumn=9;
        readonly PrintListGrid grid=new PrintListGrid();
        readonly ComboBox device,styles,margin=Combo(Enumerable.Range(-10,21).Reverse().Select(i=>i.ToString()),77),
            combine=Combo(new[]{"图纸单独PDF","按 DWG 合并","按文件夹合并","整项合并"},142);
        readonly CheckBox recursive=Flag("含子目录",true),weights=Flag("线宽",true),
            alpha=Flag("透明度"),apply=Flag("启用样式",true),center=Flag("居中",true);
        readonly RadioButton source=new RadioButton{Text="源打印文件路径",Checked=true},
            pdfSub=new RadioButton{Text=@"源打印文件路径\PDF"},custom=new RadioButton{Text="指定文件夹"};
        readonly TextBox folder=new TextBox();
        string customPath="";
        readonly Label total=Caption(""),saveHint=Caption("");
        readonly NumericUpDown copies=new NumericUpDown{Width=54,Value=1,Minimum=1,Maximum=99,Margin=new Padding(2,5,2,0)};
        readonly Control physical,location,browse;
        readonly Color ink=SystemColors.WindowText,muted=Color.FromArgb(70,75,80);
        internal readonly PrintPlan Plan=new PrintPlan();
        internal List<PrintPage> Items;
        internal List<SheetPrinter.Paper> Media=new List<SheetPrinter.Paper>();
        bool updating;
        static CheckBox Flag(string label,bool check=false)=>new CheckBox{AutoSize=true,Text=label,Checked=check,Margin=new Padding(7,7,3,0)};
        readonly string preferences;
        sealed class Preferences
        {
            public PrintPlan Plan;
            public PrintName[] Formats;
            public bool Recursive=true;
        }
        void RestorePreferences()
        {
            try{
                var path=Path.Combine(preferences,"print-settings.json");
                if(!File.Exists(path))return;
                var saved=SheetLibrary.Json.Deserialize<Preferences>(File.ReadAllText(path));
                var p=saved?.Plan;
                if(p==null)return;
                int index=device.FindStringExact(p.Device??"");
                if(index>=0)device.SelectedIndex=index;
                else if(!string.IsNullOrWhiteSpace(p.Device))
                    Shown+=(s,e)=>MessageBox.Show(this,"上次的打印设备不可用："+p.Device+"。请核对当前设备。","批量打印");
                styles.SelectedIndex=Math.Max(0,styles.FindStringExact(p.Style??""));
                apply.Checked=p.Styles;weights.Checked=p.Weights;alpha.Checked=p.Transparency;center.Checked=p.Center;
                recursive.Checked=saved.Recursive;
                if(p.MarginMm>=-10&&p.MarginMm<=10)margin.SelectedItem=p.MarginMm.ToString();
                if(p.Copies>=1&&p.Copies<=99)copies.Value=p.Copies;
                if(Enum.IsDefined(typeof(PlotQuality),p.Quality))quality.SelectedIndex=(int)(Plan.Quality=p.Quality);
                if(p.Combine>=0&&p.Combine<formats.Length)combine.SelectedIndex=p.Combine;
                if(!string.IsNullOrEmpty(p.Folder)&&Path.IsPathRooted(p.Folder))customPath=p.Folder;
                if(p.Location==PdfLocation.Custom&&customPath!="")custom.Checked=true;
                else if(p.Location==PdfLocation.SourcePdf)pdfSub.Checked=true;
                if(saved.Formats?.Length==formats.Length)
                    for(int i=0;i<formats.Length;i++){
                        var f=saved.Formats[i];
                        if(f==null||f.Start<0||f.Start>999999||f.PaperMode<0||f.PaperMode>2)continue;
                        try{f.Validate();formats[i]=f;}catch(InvalidOperationException){}
                    }
            }catch(Exception ex){System.Diagnostics.Trace.WriteLine(ex.Message);}
        }
        void SavePreferences()
        {
            SheetPrinter.SaveStyle(preferences,Plan);
            // Never carry a source project, its metadata or a derived PDF path into another job.
            var saved=new Preferences{Plan=new PrintPlan{
                Device=Plan.Device,Style=Plan.Style,Styles=Plan.Styles,Weights=Plan.Weights,Center=Plan.Center,
                MarginMm=Plan.MarginMm,Transparency=Plan.Transparency,Copies=Plan.Copies,Quality=Plan.Quality,
                Location=Plan.Location,Folder=custom.Checked?Plan.Folder:null,Combine=Plan.Combine},
                Formats=formats,Recursive=recursive.Checked};
            var path=Path.Combine(preferences,"print-settings.json");
            var temp=path+"."+Guid.NewGuid().ToString("N");
            try{
                File.WriteAllText(temp,SheetLibrary.Json.Serialize(saved));
                if(File.Exists(path))File.Replace(temp,path,null);else File.Move(temp,path);
            }finally{if(File.Exists(temp))File.Delete(temp);}
        }
        internal PrintDialogForm(string preferences=null)
        {
            this.preferences=preferences??SheetLibrary.Home;
            SuspendLayout();
            var area=Screen.FromPoint(Cursor.Position).WorkingArea;
            Init(this,"批量打印",Math.Min(1290,area.Width-36),Math.Min(603,area.Height-50));
            AutoScaleMode=AutoScaleMode.Dpi;
            MinimumSize=SizeFromClientSize(new Size(1196,566));
            BackColor=SystemColors.Control;Padding=new Padding(10);ForeColor=SystemColors.ControlText;MinimizeBox=false;
            var v=PlotSettingsValidator.Current;
            string initial=LandscapePlotter.Device;
            List<SheetPrinter.Paper> initialMedia=null;
            try{initialMedia=LandscapePlotter.Load();}
            catch(Exception ex){
                initial=Plan.Device;
                Shown+=(s,e)=>MessageBox.Show(this,"自带打印机不可用，请核对备用打印设备。\n"+ex.Message,"批量打印",MessageBoxButtons.OK,MessageBoxIcon.Warning);
            }
            using(var ps=new PlotSettings(true))v.RefreshLists(ps);
            device=Combo(v.GetPlotDeviceList().Cast<string>().Where(s=>s!="None").OrderByDescending(s=>s==initial),230);
            if(device.Items.Contains(initial))device.SelectedItem=initial;
            else if(device.Items.Contains(Plan.Device))device.SelectedItem=Plan.Device;
            var choices=new[]{PrintPage.DrawingStyle}.Concat(v.GetPlotStyleSheetList().Cast<string>()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            styles=Combo(choices,180);
            SheetPrinter.RestoreStyle(this.preferences,styles,apply);
            var perPage=new[]{Inherit}.Concat(choices).ToArray();
            Disposed+=(s,e)=>tips.Dispose();
            styles.DropDownWidth=device.DropDownWidth=360;
            SheetGrid.Configure(grid,"页序","图号","图名","文件 / 空间","图幅","比例","输出名","预检");
            ConfigureGrid(perPage);
            var list=new GroupBox{Text="打印列表",Dock=DockStyle.Fill,Padding=new Padding(9,5,9,10)};
            var actions=Bar(Action("全选可印",CheckReady),Action("清空勾选",ClearChecks),
                Action("图号排序",Sort),Action("重新预检",Inspect));
            actions.Height=36;
            list.Controls.Add(grid);list.Controls.Add(actions);
            void ClearBlank(object sender,MouseEventArgs e){
                if(e.Button==MouseButtons.Left){grid.EndEdit();grid.ClearSelection();}
            }
            actions.MouseDown+=ClearBlank;
            list.MouseDown+=ClearBlank;
            var side=new Panel{Dock=DockStyle.Left,Width=352};
            void Put(Control parent,Control control,int x,int y,int width,int height=24){
                control.SetBounds(x,y,width,height);parent.Controls.Add(control);
            }
            GroupBox Section(Control parent,string title,int top,int height){
                var group=new GroupBox{Text=title};
                Put(parent,group,0,top,side.Width,height);
                return group;
            }
            Label Field(string title)=>new Label{Text=title,TextAlign=ContentAlignment.MiddleLeft};
            var origin=Section(side,"图纸来源",0,62);
            Put(origin,Action("当前文件",()=>Documents(false)),10,22,82,28);
            Put(origin,Action("所有已打开",()=>Documents(true)),96,22,82,28);
            Put(origin,Action("文件夹…",LoadFolder),182,22,82,28);
            Put(origin,recursive,271,28,73);

            var settings=Section(side,"打印设置",70,158);
            Put(settings,Field("打印设备"),13,23,70);Put(settings,device,86,23,253);
            Put(settings,Field("打印样式"),13,56,70);Put(settings,styles,86,56,215);
            var editor=Action("",()=>PlotStyleEditor.Open(this,styles.Text));
            editor.AccessibleName="编辑打印样式";
            editor.ImageAlign=ContentAlignment.MiddleCenter;
            editor.ClientSizeChanged+=(s,e)=>{
                int size=(int)Math.Round(Math.Min(editor.ClientSize.Width,editor.ClientSize.Height)*.74);
                if(size<=0||editor.Image?.Width==size)return;
                var previous=editor.Image;
                editor.Image=ProjectIcons.Draw(ProjectIcon.PrintStyle,size);
                previous?.Dispose();
            };
            editor.Disposed+=(s,e)=>editor.Image?.Dispose();
            tips.SetToolTip(editor,"打开 AutoCAD 打印样式表编辑器");
            Put(settings,editor,306,54,34,28);
            Put(settings,Field("边框留白"),13,89,70);Put(settings,margin,86,89,90);Put(settings,Field("mm"),183,89,30);
            margin.SelectedItem="0";margin.MaxDropDownItems=21;margin.IntegralHeight=false;margin.DropDownHeight=456;
            tips.SetToolTip(margin,"按可打印范围等比缩放。正值增加留白，负值扩大图面，可能裁切边缘。");
            physical=new Panel();Put(settings,physical,218,89,122,26);
            Put(physical,Field("份数"),0,0,43);Put(physical,copies,46,0,73);
            Put(settings,apply,14,125,88);Put(settings,weights,114,125,58);
            Put(settings,alpha,188,125,73);Put(settings,center,276,125,58);

            Put(side,Action("图框识别设置",EditRecognition),0,236,352,28);
            var fileBar=new Panel();
            Put(side,fileBar,0,272,352,229);
            var output=Section(fileBar,"结果文件",0,95);
            Put(output,Field("名称格式"),13,23,70);
            Put(output,pattern,85,21,219,28);Put(output,Field(".pdf"),307,23,36);
            Put(output,Field("输出质量"),13,56,70);Put(output,quality,86,56,73);
            Put(output,Field("合并方式"),174,56,58);Put(output,combine,235,56,104);
            quality.SelectedIndex=(int)Plan.Quality;
            tips.SetToolTip(quality,"只调整本次任务的输出精度，保留打印设备、纸张和样式。");
            location=Section(fileBar,"保存位置",103,126);
            Put(location,source,13,21,141);Put(location,pdfSub,161,21,174);
            Put(location,custom,13,54,94);Put(location,folder,111,55,188);
            browse=Action("…",()=>folder.Text=ProjectFolderDialog.Choose(Handle,folder.Text,"选择 PDF 保存位置"));
            Put(location,browse,304,53,36,27);
            saveHint.AutoSize=false;saveHint.ForeColor=SystemColors.GrayText;
            Put(location,saveHint,13,85,326,36);

            var footer=new Panel{Dock=DockStyle.Bottom,Height=42,Padding=new Padding(0,9,0,0)};
            var submit=Action("开始打印",Submit,102);var cancel=Action("取消",Close,88);
            submit.Height=cancel.Height=30;
            var buttons=Bar(submit,cancel);buttons.Dock=DockStyle.Right;buttons.Width=202;
            total.AutoSize=false;total.Dock=DockStyle.Fill;total.TextAlign=ContentAlignment.MiddleLeft;
            footer.Controls.Add(total);footer.Controls.Add(buttons);CancelButton=cancel;
            Controls.Add(list);
            Controls.Add(new Panel{Dock=DockStyle.Left,Width=10});
            Controls.Add(side);Controls.Add(footer);
            RestorePreferences();
            foreach(var c in new[]{source,pdfSub,custom})c.CheckedChanged+=(s,e)=>UpdateLocation();
            combine.SelectedIndexChanged+=(s,e)=>{grid.EndEdit();UpdateLocation();ShowPattern();Summary();};
            pattern.Click+=(s,e)=>EditFormat();
            margin.SelectedIndexChanged+=(s,e)=>Inspect();
            quality.SelectedIndexChanged+=(s,e)=>Plan.Quality=(PlotQuality)quality.SelectedIndex;
            device.SelectedIndexChanged+=(s,e)=>ChangeDevice();
            styles.SelectedIndexChanged+=(s,e)=>Inspect();
            apply.CheckedChanged+=(s,e)=>styles.Enabled=apply.Checked;
            styles.Enabled=apply.Checked;
            ShowPattern();UpdateLocation();ChangeDevice(device.Text==LandscapePlotter.Device?initialMedia:null);
            var transfer=SheetLibrary.Transfer;SheetLibrary.Transfer=null;
            if(transfer!=null){
                var keys=transfer.Select(p=>p.Key).ToArray();
                reloadSource=()=>{
                    var pages=SheetLibrary.Pages.Where(p=>p.Valid).ToLookup(p=>p.Key,StringComparer.OrdinalIgnoreCase);
                    Populate(keys.SelectMany(k=>pages[k]).ToList(),SheetLibrary.Project.Root);
                };
                Populate(transfer,SheetLibrary.Project.Root);
            }else Documents(false);
            ResumeLayout(true);
            Shown+=(s,e)=>grid.ClearSelection();
        }
        readonly PrintName[] formats={new PrintName(),new PrintName{Pattern="$(文件名)"},new PrintName{Pattern="$(文件夹)"},new PrintName{Pattern="工程图纸"}};
        readonly ComboBox quality=Combo(new[]{"设备默认","低","中","高"});
        readonly Button pattern=new Button{TextAlign=ContentAlignment.MiddleLeft,UseVisualStyleBackColor=true,AutoEllipsis=true,Cursor=Cursors.Hand,UseMnemonic=false,AccessibleName="名称格式设置"};
        readonly ToolTip tips=new ToolTip();
        static SheetPage Example()=>new SheetPage{Number="ZZ-01",Title="总平面图",Paper="A2",File="示例工程\\总图.dwg",Space="布局1"};
        void ShowPattern(){
            var current=formats[combine.SelectedIndex];
            pattern.Text=current.Pattern;
            tips.SetToolTip(pattern,current.Pattern);
            grid.Columns[NameColumn].ReadOnly=combine.SelectedIndex!=0;
        }
        void EditFormat(){
            var page=Selected().FirstOrDefault()?.OutputPage??Rows().FirstOrDefault()?.OutputPage??Example();
            using(var dialog=new PrintNameDialog(formats[combine.SelectedIndex],page))
                if(dialog.ShowDialog(this)==DialogResult.OK)SetFormat(dialog.Result);
        }
        internal void SetFormat(PrintName value){
            value.Validate();grid.EndEdit();
            formats[combine.SelectedIndex]=value;ShowPattern();Summary();
        }
        void Names(){
            int mode=combine.SelectedIndex;
            var format=formats[mode];
            int index=0,sequence=0;
            var groups=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            bool wasUpdating=updating;
            updating=true;
            try{
                foreach(var item in Rows()){
                    var p=item.OutputPage;var row=item.Row;bool marked=Equals(row.Cells[0].Value,true);
                    if(marked)index++;
                    int num=marked?index:row.Index+1;
                    item.Ordinal=num;
                    item.Name=item.ManualName??formats[0].Format(p,num,num);
                    string name=item.Name;
                    item.BundleName=null;
                    if(mode!=0){
                        string key=mode==1?p.File:mode==2?Path.GetDirectoryName(p.File)??"":"all";
                        if(!groups.TryGetValue(key,out var group)){
                            item.BundleOrdinal=sequence+1;
                            group=format.Format(p,sequence+1,num);
                            if(marked){groups.Add(key,group);sequence++;}
                        }
                        name=item.BundleName=group;
                    }
                    if(!Equals(row.Cells[NameColumn].Value,name))row.Cells[NameColumn].Value=name;
                    row.Cells[NameColumn].ToolTipText=name+".pdf"+(mode==0&&item.ManualName!=null?"   手动命名，清空可恢复自动":"");
                }
            }finally{updating=wasUpdating;}
        }
        void ApplyChoice(DataGridViewCell cell,DataGridViewRow[] targets,string choice)
        {
            bool paper=cell.ColumnIndex==5;
            bool auto=paper&&choice==Detected(((PrintPage)cell.OwningRow.Tag).Page);
            updating=true;
            try{
                foreach(var row in targets){
                    var item=(PrintPage)row.Tag;
                    var value=auto?Detected(item.Page):choice;
                    var target=(DataGridViewComboBoxCell)row.Cells[cell.ColumnIndex];
                    if(!target.Items.Contains(value))target.Items.Add(value);
                    if(!Equals(target.Value,value))target.Value=value;
                    if(paper)SetPaper(item,value);
                }
                if(!paper&&choice!=Inherit)apply.Checked=true;
            }finally{updating=false;}
            Inspect();
        }
        readonly Dictionary<string,SheetPrinter.Paper> papers=new Dictionary<string,SheetPrinter.Paper>();
        string[] paperLabels;
        static string Detected(SheetPage page)=>string.IsNullOrEmpty(page.Paper)?"自动":page.Paper+" 自动";
        void PaperList(PrintPage item)
        {
            var cell=(DataGridViewComboBoxCell)item.Row.Cells[5];
            var detected=Detected(item.Page);
            cell.Value=null;
            cell.Items.Clear();cell.Items.Add(detected);
            cell.Items.AddRange(paperLabels);
            if(item.PaperOverride!=null&&!papers.ContainsKey(item.PaperOverride))cell.Items.Add(item.PaperOverride);
            cell.Value=item.PaperOverride??detected;
            SetPaper(item,Convert.ToString(cell.Value));
        }
        void SetPaper(PrintPage item,string choice)
        {
            var auto=choice==Detected(item.Page);
            item.PaperOverride=auto?null:choice;
            item.Fit=!auto;
            item.Media=auto?"":papers.TryGetValue(choice,out var selected)?selected.Name:"@missing";
            item.Row.Cells[5].Style.ForeColor=auto?ink:Teal;
        }

        void ConfigureGrid(string[] choices)
        {
            grid.Columns.RemoveAt(5);
            grid.Columns.Insert(5,new DataGridViewComboBoxColumn{HeaderText="图幅",DisplayStyle=DataGridViewComboBoxDisplayStyle.Nothing,
                FlatStyle=FlatStyle.Flat,DropDownWidth=180,SortMode=DataGridViewColumnSortMode.NotSortable});
            grid.ScrollBars=ScrollBars.Vertical;
            var col=new DataGridViewComboBoxColumn{HeaderText="打印样式",DisplayStyle=DataGridViewComboBoxDisplayStyle.Nothing,
                FlatStyle=FlatStyle.Flat,DropDownWidth=260,SortMode=DataGridViewColumnSortMode.NotSortable};
            col.Items.AddRange(choices);grid.Columns.Add(col);col.DisplayIndex=NameColumn;
            grid.ChoiceAccepted=ApplyChoice;
            grid.BorderStyle=BorderStyle.Fixed3D;
            grid.ColumnHeadersDefaultCellStyle.Alignment=DataGridViewContentAlignment.MiddleLeft;
            grid.ColumnHeadersHeightSizeMode=DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
            grid.ColumnHeadersHeight=27;grid.RowTemplate.Height=25;
            grid.GridColor=Color.FromArgb(216,219,222);
            grid.AlternatingRowsDefaultCellStyle.BackColor=Color.FromArgb(247,248,249);
            grid.DefaultCellStyle.SelectionBackColor=Color.FromArgb(205,229,253);
            grid.DefaultCellStyle.SelectionForeColor=ink;
            int[] sizes={32,42,80,120,136,90,61,189,96,142};
            foreach(DataGridViewColumn c in grid.Columns){
                c.ReadOnly=c.Index!=0&&c.Index!=5&&c.Index!=NameColumn&&c.Index!=StyleColumn;
                if(c.Index<=1||(c.Index>=5&&c.Index<=ScaleColumn)){
                    c.AutoSizeMode=DataGridViewAutoSizeColumnMode.None;c.Width=sizes[c.Index];
                }else{
                    c.MinimumWidth=c.Index==StyleColumn?100:c.Index==NameColumn?105:c.Index==CheckColumn?50:c.Index==3?75:60;
                    c.FillWeight=sizes[c.Index];
                }
                if(c.Index<=1||(c.Index>=5&&c.Index<=ScaleColumn))c.DefaultCellStyle.Alignment=c.HeaderCell.Style.Alignment=DataGridViewContentAlignment.MiddleCenter;
            }
            grid.DragDrop+=(s,e)=>Inspect();
            grid.SortCompare+=(s,e)=>{e.SortResult=string.Compare(SheetPage.Natural(Convert.ToString(e.CellValue1)),SheetPage.Natural(Convert.ToString(e.CellValue2)),StringComparison.OrdinalIgnoreCase);e.Handled=true;};
            grid.CellValueChanged+=(s,e)=>{
                if(updating||e.RowIndex<0)return;
                if(e.ColumnIndex==0)Summary();
                if(e.ColumnIndex==NameColumn&&combine.SelectedIndex==0&&grid.Rows[e.RowIndex].Tag is PrintPage edited){
                    var text=Convert.ToString(edited.Row.Cells[NameColumn].Value);
                    edited.ManualName=string.IsNullOrWhiteSpace(text)?null:PrintName.Clean(text);
                    Names();
                }
                if((e.ColumnIndex==5||e.ColumnIndex==StyleColumn)&&!grid.IsCurrentCellInEditMode){
                    var row=grid.Rows[e.RowIndex];
                    ApplyChoice(row.Cells[e.ColumnIndex],new[]{row},Convert.ToString(row.Cells[e.ColumnIndex].Value));
                }
            };
        }
        void UpdateLocation()
        {
            folder.Enabled=browse.Enabled=custom.Checked;
            if(!custom.Checked&&folder.Text.Length>0){customPath=folder.Text;folder.Clear();}
            if(custom.Checked&&folder.Text.Length==0)folder.Text=customPath;
            saveHint.Text="同名 PDF 自动替换。"+(!custom.Checked&&combine.SelectedIndex==3?"整项合并保存到首张勾选图纸对应的目录。":
                custom.Checked?"保存到指定文件夹。":"按各自的源图位置保存。");
        }
        void SetStyle(PrintPage page,string value){
            page.Style=value==Inherit?"":value;
            page.Row.Cells[StyleColumn].Style.ForeColor=page.Style==""?muted:Teal;
            page.Row.Cells[StyleColumn].ToolTipText=page.Style==""?"打印样式 · "+styles.Text:value;
        }
        void ChangeDevice(List<SheetPrinter.Paper> knownMedia=null)
        {
            Plan.Device=device.Text;
            location.Visible=pattern.Enabled=combine.Enabled=Plan.Pdf;
            physical.Visible=copies.Enabled=!Plan.Pdf;
            tips.SetToolTip(device,Plan.Device);
            try{Media=knownMedia??SheetPrinter.Media(device.Text,true);}catch(Exception ex){Media.Clear();tips.SetToolTip(device,ex.Message);}
            papers.Clear();
            foreach(var paper in Media.OrderBy(m=>m.Loss))
                if(!papers.ContainsKey(paper.Label))papers.Add(paper.Label,paper);
            paperLabels=papers.Keys.OrderBy(label=>label.StartsWith("A")?0:1)
                .ThenBy(SheetPage.Natural,StringComparer.OrdinalIgnoreCase).ToArray();
            updating=true;
            foreach(var item in Rows())PaperList(item);
            Inspect();
        }
        Action reloadSource;
        bool folderSource;
        void EditRecognition(){
            using(var form=new FrameRecognitionForm())
                if(form.ShowDialog(this)!=DialogResult.OK)return;
            try{UseWaitCursor=true;RefreshRecognition();}
            finally{UseWaitCursor=false;}
        }
        internal void RefreshRecognition(){
            grid.EndEdit();
            var previous=Rows().Select(p=>new {p.Page.Key,p.ManualName,p.PaperOverride,p.Style,
                Checked=Equals(p.Row.Cells[0].Value,true)}).ToLookup(p=>p.Key,StringComparer.OrdinalIgnoreCase);
            var project=SheetLibrary.Project;
            if(!folderSource&&Directory.Exists(project.Root))
                SheetLibrary.Open(project.Root,project.Recursive,null,project,save:false);
            reloadSource();
            updating=true;
            try{
                foreach(var item in Rows()){
                    var old=previous[item.Page.Key].FirstOrDefault();
                    if(old==null)continue;
                    item.ManualName=old.ManualName;
                    item.PaperOverride=old.PaperOverride;
                    PaperList(item);
                    string style=old.Style==""?Inherit:old.Style;
                    item.Row.Cells[StyleColumn].Value=style;
                    SetStyle(item,style);
                    item.Row.Cells[0].Value=!item.Row.Cells[0].ReadOnly&&old.Checked;
                }
            }finally{updating=false;}
            Inspect();
        }
        void LoadFolder(){
            var root=ProjectFolderDialog.Choose(Handle,SheetLibrary.Last,"选择源图文件夹");
            bool nested=recursive.Checked;
            Populate(SheetLibrary.OutputFolder(root,nested),root);
            folderSource=true;
            reloadSource=()=>Populate(SheetLibrary.OutputFolder(root,nested),root);
        }
        void Documents(bool all)
        {
            var dm=Cad.DocumentManager;var list=new List<SheetPage>();
            foreach(Document doc in dm)if(all||doc==dm.MdiActiveDocument){
                if(SheetLibrary.Project.Masked(doc.Name))continue;
                var pages=SheetLibrary.Scan(doc.Name);
                foreach(var p in pages){
                    var known=SheetLibrary.Project.Changes.FirstOrDefault(x=>x.Key==p.Key);
                    if(known!=null&&known.Stamp==p.Stamp)list.Add(known);else list.Add(p);
                }
                list.AddRange(SheetLibrary.Project.Changes.Where(p=>p.File==doc.Name&&p.Frame.StartsWith("@manual")));
            }
            Populate(list,Path.GetDirectoryName(dm.MdiActiveDocument.Name)??"");
            folderSource=false;
            reloadSource=()=>Documents(all);
        }
        void Populate(List<SheetPage> pages,string root)
        {
            Plan.Root=root;
            if(customPath=="")customPath=Path.Combine(string.IsNullOrEmpty(root)?Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments):root,"PDF");
            UpdateLocation();
            updating=true;grid.Rows.Clear();int i=0;
            foreach(var p in pages.Where(p=>p.Valid&&SheetLibrary.Included(p))){
                var row=grid.Rows[grid.Rows.Add(false,++i,p.Number,p.Title,Path.GetFileName(p.File)+" / "+p.Space,null,
                    p.WidthMm>0?"1:"+(p.W/p.WidthMm).ToString("0.###"):"待核",SheetPrinter.SafeName(p.Number+" "+p.Title),"",Inherit)];
                row.Tag=new PrintPage{Page=p,Row=row};PaperList((PrintPage)row.Tag);
                row.Cells[0].ReadOnly=p.FrameIssue!="";
            }
            updating=false;Inspect();CheckReady();

        }
        void Sort(){grid.Sort(grid.Columns[2],System.ComponentModel.ListSortDirection.Ascending);Inspect();}
        IEnumerable<PrintPage> Rows()=>grid.Rows.Cast<DataGridViewRow>().Select(r=>(PrintPage)r.Tag);
        void Inspect(){
            Plan.MarginMm=int.Parse(margin.Text);
            updating=true;int i=0;Plan.Style=styles.SelectedIndex<=0?"":styles.Text;
            foreach(var item in Rows()){
                var row=item.Row;var p=item.Page;row.Cells[1].Value=++i;
                SetStyle(item,Convert.ToString(row.Cells[StyleColumn].Value));
                row.Cells[ScaleColumn].Value="—";
                try{
                    if(p.FrameIssue!="")throw new InvalidOperationException(p.FrameIssue);
                    var paper=SheetPrinter.Match(item,Media,Plan.MarginMm);
                    row.Cells[ScaleColumn].Value="1:"+(1/paper.Scale(item,Plan.MarginMm)).ToString("0.###");
                    row.Cells[5].ToolTipText="原图幅 "+p.Paper+" · "+p.Dimensions+"\n"+paper.Name;
                    string status=paper.RoundedFit(item,Plan.MarginMm)?$"适配加长图幅 · {paper.Scale(item,0)*p.W/p.WidthMm*100:0.###}%":"通过";
                    item.State="";row.Cells[CheckColumn].Value=p.Warning==""?status:"可印 · "+p.Warning;
                    row.Cells[CheckColumn].ToolTipText=paper.Name+"  "+(item.Style==""?styles.Text:item.Style)+"\n"+p.Warning;
                    row.Cells[CheckColumn].Style.ForeColor=p.Warning==""?Teal:Color.DarkGoldenrod;
                }catch(Exception ex){item.State=ex.Message;row.Cells[CheckColumn].Value=ex.Message;row.Cells[CheckColumn].ToolTipText=ex.Message;row.Cells[CheckColumn].Style.ForeColor=Color.Firebrick;}
            }
            updating=false;Summary();
        }
        void ClearChecks(){grid.EndEdit();updating=true;SheetGrid.Check(grid,false);updating=false;Summary();}
        void CheckReady(){grid.EndEdit();updating=true;foreach(var r in Rows())r.Row.Cells[0].Value=r.State=="";updating=false;Summary();}
        List<PrintPage> Selected()=>Rows().Where(x=>Equals(x.Row.Cells[0].Value,true)).ToList();
        void Summary(){
            Names();
            var list=Selected();int files=combine.SelectedIndex==0?list.Count:list.Select(r=>combine.SelectedIndex==1?r.Page.File:combine.SelectedIndex==2?Path.GetDirectoryName(r.Page.File):"全部").Distinct().Count();
            total.Text=$"选中 {list.Count} / {grid.Rows.Count}   ·   不可印 {Rows().Count(r=>r.State!="")}   ·   提示 {list.Count(r=>r.Page.Warning!="")}"+(Plan.Pdf?$"   ·   预计 {files} 份 PDF":"");
        }
        internal void PrepareJob(){
            grid.EndEdit();Inspect();Items=Selected();
            if(!Items.Any())throw new InvalidOperationException("请勾选需要打印的图纸。");
            var blocked=Items.FirstOrDefault(x=>x.State!="");
            if(blocked!=null)throw new InvalidOperationException(blocked.Page.Label+" · "+blocked.State+"。请核对预检列。");
            Plan.Combine=combine.SelectedIndex;
            Plan.Formats=formats;
            Plan.Location=custom.Checked?PdfLocation.Custom:pdfSub.Checked?PdfLocation.SourcePdf:PdfLocation.Source;
            Plan.Folder=folder.Text.Trim().Trim('"');
            if(Plan.Pdf&&Plan.Location!=PdfLocation.Custom){
                Plan.Folder=Plan.SourceFolder(Items[0]);
                foreach(var page in Items)Plan.Destination(page);
            }
            Plan.Copies=(int)copies.Value;Plan.Weights=weights.Checked;Plan.Transparency=alpha.Checked;Plan.Styles=apply.Checked;Plan.Center=center.Checked;
            if(Plan.Pdf&&!Path.IsPathRooted(Plan.Folder))throw new InvalidOperationException("请选择 PDF 输出文件夹。");
        }
        void Submit(){
            PrepareJob();
            try{SavePreferences();}
            catch(Exception ex){
                Cad.DocumentManager.MdiActiveDocument?.Editor.WriteMessage("\n未能保存打印设置。"+ex.Message);
            }
            DialogResult=DialogResult.OK;
        }
    }

}
