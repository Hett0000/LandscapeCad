using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using static CadPlugins.LandscapeCad.SheetUi;

namespace CadPlugins.LandscapeCad
{
    internal static class PrintUi
    {
        internal static Button Action(string name,Action run,int width=86)
        {
            var b=new Button{Text=name,Width=width,Height=27,UseVisualStyleBackColor=true,Margin=new Padding(0,1,6,1)};
            b.Click+=(sender,e)=>{
                try{run();}
                catch(OperationCanceledException){}
                catch(Exception ex){MessageBox.Show(b.FindForm(),ex.Message,"批量打印",MessageBoxButtons.OK,MessageBoxIcon.Warning);}
            };
            return b;
        }
    }

    internal abstract class PrintStatusDialog:Form
    {
        protected readonly Control Section;
        protected readonly FlowLayoutPanel Footer=Bar();

        protected PrintStatusDialog(string title,string section,int extra=0)
        {
            Init(this,title,388,132+extra);
            MinimumSize=Size.Empty;
            AutoScaleMode=AutoScaleMode.Dpi;
            FormBorderStyle=FormBorderStyle.FixedDialog;MinimizeBox=MaximizeBox=false;
            BackColor=SystemColors.Control;ForeColor=SystemColors.ControlText;
            Padding=new Padding(10);
            Section=section==null?(Control)new Panel():new GroupBox{Text=section,Padding=new Padding(12,5,12,10)};
            Section.Dock=DockStyle.Fill;
            Footer.Dock=DockStyle.Bottom;Footer.Height=40;Footer.Padding=new Padding(0,10,0,0);
            Controls.Add(Section);Controls.Add(Footer);
        }

        protected Button AddAction(string text,Action run,bool last=false){
            var button=PrintUi.Action(text,run,118);
            button.Height=30;
            button.Margin=new Padding(0,0,last?0:7,0);
            Footer.Controls.Add(button);
            return button;
        }
    }

    internal sealed class PrintProgressDialog:PrintStatusDialog
    {
        readonly string[] names;
        readonly Label phase=new Label{AutoEllipsis=true};
        readonly Label sheet=new Label{AutoEllipsis=true,UseMnemonic=false};
        readonly Label count=new Label();
        readonly Label elapsed=new Label{Width=196,Height=30,TextAlign=ContentAlignment.MiddleLeft,Margin=Padding.Empty};
        sealed class GreenBar:ProgressBar
        {
            internal GreenBar(){
                SetStyle(ControlStyles.UserPaint|ControlStyles.AllPaintingInWmPaint|ControlStyles.OptimizedDoubleBuffer,true);
            }
            protected override void OnPaint(PaintEventArgs e){
                var box=ClientRectangle;
                e.Graphics.Clear(Color.FromArgb(231,233,235));
                ControlPaint.DrawBorder(e.Graphics,box,SystemColors.ControlDark,ButtonBorderStyle.Solid);
                box.Inflate(-1,-1);
                box.Width=(int)((long)box.Width*Value/Maximum);
                using(var green=new SolidBrush(Color.FromArgb(16,126,30)))e.Graphics.FillRectangle(green,box);
            }
        }
        readonly ProgressBar current=new GreenBar(),total=new GreenBar();
        readonly Button stop;
        readonly Stopwatch clock=Stopwatch.StartNew();
        readonly Timer timer=new Timer{Interval=90};
        readonly ToolTip help=new ToolTip();
        internal volatile bool Stopping;
        static readonly string[] stages={"正在读取图纸","正在检查图框与打印设置","正在将图纸发送到绘图仪","正在生成图形","正在输出图纸","正在校验 PDF","本页处理完毕"};

        internal PrintProgressDialog(IList<PrintPage> pages):this(Names(pages)){}
        static string[] Names(IList<PrintPage> pages)=>pages.Select(r=>string.IsNullOrWhiteSpace(r.Name)?r.Page.Label:r.Name).ToArray();
        PrintProgressDialog(string[] names):base("批量打印",null,53)
        {
            this.names=names;
            ClientSize=new Size(440,185);
            void Place(Control c,int y,int w,int h){
                c.SetBounds(14,y,w,h);Section.Controls.Add(c);
            }
            var icon=ProjectIcons.Draw(ProjectIcon.Print,26);
            Place(phase,3,354,21);
            Place(sheet,26,354,22);
            var printer=new PictureBox{Image=icon,SizeMode=PictureBoxSizeMode.Zoom};
            printer.SetBounds(376,18,30,30);Section.Controls.Add(printer);
            Place(current,51,392,18);
            Place(count,81,392,21);
            Place(total,103,392,18);
            total.Maximum=names.Length;
            Footer.Controls.Add(elapsed);
            Button hint=null;
            hint=AddAction("帮助(&H)",()=>help.Show("上方显示当前页处理阶段，下方显示整批已处理页数。\n取消后将完成当前页并保留已输出的文件。",hint,0,-52,6000));
            hint.Width=100;
            stop=AddAction("取消打印",Stop,true);
            stop.Width=110;
            FormClosing+=(s,e)=>{
                if(e.CloseReason==CloseReason.UserClosing){e.Cancel=true;Stop();}
            };
            elapsed.Text="已用时  00:00:00";
            timer.Tick+=(s,e)=>elapsed.Text="已用时  "+clock.Elapsed.ToString(@"hh\:mm\:ss");
            Disposed+=(s,e)=>{timer.Dispose();help.Dispose();icon.Dispose();};
            timer.Start();
            UpdatePage(0);
        }
        void Stop(){
            if(!stop.Enabled)return;
            Stopping=true;stop.Enabled=false;
            phase.Text="正在停止，等待当前页完成…";
        }
        internal void UpdatePage(int index,PlotStep step=PlotStep.Loading,int processed=-1){
            if(Stopping)return;
            bool final=index==names.Length;
            stop.Enabled=!final;
            phase.Text=final?"整理输出文件":stages[(int)step];
            sheet.Text=final?"正在整理 PDF 文件…":"正在打印　"+names[index];
            help.SetToolTip(sheet,sheet.Text);
            current.Maximum=(int)PlotStep.Done;
            current.Value=final?current.Maximum:(int)step;
            total.Value=processed>=0?processed:(final||step!=PlotStep.Done?index:index+1);
            current.Invalidate();total.Invalidate();
            count.Text=$"总体进度  [{total.Value}/{names.Length}]";
        }

        // Only this UI lives on the secondary STA. CAD calls stay on the command
        // thread even when the native plot engine blocks its message pump.
        internal static void Run(List<PrintPage> pages,PrintPlan plan,List<SheetPrinter.Paper> media)
        {
            var names=Names(pages);
            var state=Tuple.Create(0,PlotStep.Loading,0,names[0]);
            int processed=0;
            bool done=false;
            PrintProgressDialog window=null;
            Exception failure=null;
            using(var ready=new System.Threading.ManualResetEventSlim()){
                var thread=new System.Threading.Thread(()=>{
                    try{
                        using(var dialog=new PrintProgressDialog(names){TopMost=true}){
                            var shown=state;
                            dialog.Shown+=(s,e)=>{window=dialog;ready.Set();};
                            dialog.timer.Tick+=(s,e)=>{
                                if(System.Threading.Volatile.Read(ref done)){dialog.Dispose();return;}
                                var next=System.Threading.Volatile.Read(ref state);
                                if(next!=shown){
                                    if(next.Item1<names.Length)names[next.Item1]=next.Item4;
                                    dialog.UpdatePage(next.Item1,next.Item2,next.Item3);shown=next;
                                }
                            };
                            System.Windows.Forms.Application.Run(dialog);
                        }
                    }catch(Exception ex){failure=ex;}
                    finally{if(window==null)ready.Set();}
                }){IsBackground=true,Name="LandscapeCad print progress"};
                thread.SetApartmentState(System.Threading.ApartmentState.STA);
                thread.Start();
                try{
                    ready.Wait();
                    if(window==null)throw new InvalidOperationException("无法启动打印进度窗口",failure);
                    void Stage(int index,PlotStep step){
                        if(step==PlotStep.Done)processed++;
                        if(index==names.Length)processed=names.Length;
                        var name=index==pages.Count?"":pages[index].Name;
                        if(index<pages.Count&&string.IsNullOrWhiteSpace(name))name=pages[index].Page.Label;
                        if(index==state.Item1&&step==state.Item2&&processed==state.Item3&&name==state.Item4)return;
                        System.Threading.Volatile.Write(ref state,Tuple.Create(index,step,processed,name));
                    }
                    SheetPrinter.Run(pages,plan,media,i=>{
                        if(i!=state.Item1)Stage(i,PlotStep.Loading);
                        return !window.Stopping;
                    },Stage);
                }finally{
                    System.Threading.Volatile.Write(ref done,true);
                    if(window!=null)try{window.BeginInvoke(new Action(window.Dispose));}catch(InvalidOperationException){}
                    thread.Join(250);
                }
            }
        }
    }

    internal sealed class PrintSummaryDialog:PrintStatusDialog
    {
        internal List<PrintPage> RetryPages { get; private set; }

        internal static string OutputFolder(IEnumerable<PrintPage> pages,PrintPlan plan)
        {
            if(!plan.Pdf)return null;
            var dirs=pages.Where(p=>p.Outcome==PrintOutcome.Success&&!string.IsNullOrEmpty(p.File))
                .Select(p=>Path.GetDirectoryName(p.File)).Distinct(StringComparer.OrdinalIgnoreCase).Take(2).ToList();
            return dirs.Count==1?dirs[0]:plan.Folder;
        }

        static void OpenFolder(string path)
        {
            if(!Directory.Exists(path))throw new DirectoryNotFoundException("无法访问 PDF 文件夹 "+path);
            using(Process.Start(new ProcessStartInfo(path){UseShellExecute=true,Verb="open"})){}
        }

        internal PrintSummaryDialog(List<PrintPage> pages,PrintPlan plan,Action<string> openFolder=null)
            :base("打印结果",$"图纸统计（共 {pages.Count} 张）")
        {
            int Count(PrintOutcome state)=>pages.Count(p=>p.Outcome==state);
            int cancelled=Count(PrintOutcome.Cancelled),unknown=Count(PrintOutcome.Unconfirmed);
            var notes=new List<string>();
            if(cancelled>0)notes.Add($"取消 {cancelled} 张");
            if(unknown>0)notes.Add($"待核 {unknown} 张");
            if(pages.Any(p=>p.ReplaceFailed))notes.Add("同名 PDF 替换失败，请查看报告并关闭占用文件");
            if(!plan.Pdf)notes.Add("成功表示已提交到打印机");
            var metrics=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=2,RowCount=1,Margin=Padding.Empty};
            metrics.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,50));
            metrics.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,50));
            void Metric(string text,int pos,Color ink){
                metrics.Controls.Add(new Label{Dock=DockStyle.Fill,TextAlign=ContentAlignment.MiddleCenter,
                    Margin=Padding.Empty,ForeColor=ink,Text=text,Font=new Font(Font.FontFamily,11,FontStyle.Bold)},pos,0);
            }
            int failures=Count(PrintOutcome.Failed);
            Metric($"成功  {Count(PrintOutcome.Success)} 张",0,SystemColors.ControlText);
            Metric($"失败  {failures} 张",1,failures>0?Color.Firebrick:SystemColors.ControlText);
            Section.Controls.Add(metrics);
            if(notes.Count>0){
                var note=new Label{Dock=DockStyle.Bottom,Height=22*notes.Count,Text=string.Join(Environment.NewLine,notes),
                    TextAlign=ContentAlignment.MiddleCenter,ForeColor=SystemColors.ControlText};
                ClientSize=new Size(ClientSize.Width,ClientSize.Height+note.Height);
                Section.Controls.Add(note);
            }
            AddAction("查看报告",()=>{
                using(var details=new PrintReportDialog(pages,plan)){
                    if(details.ShowDialog(this)!=DialogResult.Retry)return;
                    RetryPages=details.RetryPages;
                    DialogResult=DialogResult.Retry;
                }
            });
            var folder=OutputFolder(pages,plan);
            var open=AddAction("打开文件夹",()=>{
                (openFolder??OpenFolder)(folder);
                DialogResult=DialogResult.OK;
            });
            open.Enabled=plan.Pdf;
            CancelButton=AddAction("关闭",()=>DialogResult=DialogResult.Cancel,true);
        }
    }

    internal sealed class PrintReportDialog:Form
    {
        internal List<PrintPage> RetryPages { get; private set; }
        internal PrintReportDialog(List<PrintPage> pages,PrintPlan plan)
        {
            Init(this,"打印报告",986,184+26*Math.Min(14,Math.Max(3,pages.Count)));
            StartPosition=FormStartPosition.CenterParent;
            MinimumSize=new Size(780,286);
            var grid=new DataGridView{
                Dock=DockStyle.Fill,ReadOnly=true,AllowUserToAddRows=false,AllowUserToDeleteRows=false,
                AllowUserToResizeRows=false,RowHeadersVisible=false,SelectionMode=DataGridViewSelectionMode.FullRowSelect,
                MultiSelect=true,AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.Fill,EnableHeadersVisualStyles=false,
                BorderStyle=BorderStyle.None,BackgroundColor=Color.White,GridColor=Color.FromArgb(218,227,232),
                ColumnHeadersHeightSizeMode=DataGridViewColumnHeadersHeightSizeMode.DisableResizing,ColumnHeadersHeight=29
            };
            grid.DefaultCellStyle.SelectionBackColor=Color.FromArgb(206,231,247);
            grid.DefaultCellStyle.SelectionForeColor=Color.FromArgb(17,49,69);
            grid.ColumnHeadersDefaultCellStyle.BackColor=Color.FromArgb(231,239,242);
            grid.ColumnHeadersDefaultCellStyle.SelectionBackColor=grid.ColumnHeadersDefaultCellStyle.BackColor;
            grid.AlternatingRowsDefaultCellStyle.BackColor=Color.FromArgb(246,249,250);
            grid.RowTemplate.Height=26;
            void Column(string name){
                grid.Columns.Add(new DataGridViewTextBoxColumn{HeaderText=name,MinimumWidth=42,
                    SortMode=DataGridViewColumnSortMode.NotSortable});
            }
            Column("序号");Column("图号");Column("图名");Column("源文件");
            Column("布局");Column("结果");Column(plan.Pdf?"PDF 文件 / 说明":"打印说明");
            int[] widths={50,91,201,177,93,75,266};
            for(int i=0;i<widths.Length;i++)grid.Columns[i].FillWeight=widths[i];
            grid.Columns[0].DefaultCellStyle.Alignment=grid.Columns[5].DefaultCellStyle.Alignment=DataGridViewContentAlignment.MiddleCenter;
            var details=new TextBox{Dock=DockStyle.Bottom,ReadOnly=true,Multiline=true,ScrollBars=ScrollBars.Vertical,
                Height=64,BackColor=Color.White,BorderStyle=BorderStyle.FixedSingle};
            var failed=pages.Where(p=>p.Outcome==PrintOutcome.Failed).ToList();
            var filter=new CheckBox{Text="只看失败",Enabled=failed.Count>0,AutoSize=true,Margin=new Padding(5,7,10,0)};
            var header=Bar(filter,Caption($"共 {pages.Count} 张    成功 {pages.Count(p=>p.Outcome==PrintOutcome.Success)} 张    失败 {failed.Count} 张"));
            var close=Button("返回",()=>DialogResult=DialogResult.Cancel,78);
            void Retry(IEnumerable<PrintPage> items){
                RetryPages=items.Where(p=>p.Outcome==PrintOutcome.Failed).ToList();
                if(RetryPages.Count>0)DialogResult=DialogResult.Retry;
            }
            var selected=Button("重打所选失败页",()=>Retry(grid.Rows.Cast<DataGridViewRow>()
                .Where(r=>r.Selected).Select(r=>(PrintPage)r.Tag)),126);
            var all=Button("重打全部失败页",()=>Retry(failed),126,true);
            all.Enabled=failed.Count>0;
            var actions=Bar(selected,all,close);actions.Dock=DockStyle.Right;actions.Width=348;
            var footer=new Panel{Dock=DockStyle.Bottom,Height=36,Padding=new Padding(0,4,0,0)};
            footer.Controls.Add(new Label{Dock=DockStyle.Fill,TextAlign=ContentAlignment.MiddleLeft,ForeColor=Teal,
                Text=failed.Count==0?"":plan.Pdf?"重打仅补出失败页，单独保存 PDF。":"仅重新提交失败页。"});
            footer.Controls.Add(actions);
            Controls.Add(grid);Controls.Add(details);Controls.Add(header);Controls.Add(footer);
            CancelButton=close;
            void ShowSelection(){
                selected.Enabled=grid.SelectedRows.Cast<DataGridViewRow>().Any(r=>r.Tag is PrintPage p&&p.Outcome==PrintOutcome.Failed);
                var item=grid.CurrentRow?.Tag as PrintPage;
                details.Text=item==null?"":item.State+Environment.NewLine+"源图  "+item.Page.File;
            }
            void Populate(){
                grid.Rows.Clear();
                for(int i=0;i<pages.Count;i++){
                    var item=pages[i];var p=item.Page;
                    bool success=item.Outcome==PrintOutcome.Success,bad=item.Outcome==PrintOutcome.Failed;
                    if(filter.Checked&&!bad)continue;
                    string result=success?(plan.Pdf?"成功":"已发送"):bad?"失败":item.Outcome==PrintOutcome.Cancelled?"取消":"待核";
                    string note=success&&plan.Pdf?Path.GetFileName(item.File)+(item.UsedCopy?"（临时副本）":""):item.State;
                    var row=grid.Rows[grid.Rows.Add(i+1,p.Number,p.Title,Path.GetFileName(p.File),p.Space,result,note)];
                    row.Tag=item;row.Cells[3].ToolTipText=p.File;row.Cells[6].ToolTipText=item.State;
                    if(bad)row.DefaultCellStyle.BackColor=Color.FromArgb(255,239,236);
                    row.Cells[5].Style.ForeColor=success?Teal:bad?Color.Firebrick:Color.DarkGoldenrod;
                    row.Cells[5].Style.SelectionForeColor=row.Cells[5].Style.ForeColor;
                }
                ShowSelection();
            }
            Populate();
            grid.SelectionChanged+=(s,e)=>ShowSelection();
            grid.CurrentCellChanged+=(s,e)=>ShowSelection();
            filter.CheckedChanged+=(s,e)=>Populate();
        }
    }
}
