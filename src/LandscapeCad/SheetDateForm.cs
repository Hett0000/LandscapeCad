using System;
using System.Linq;
using System.Collections.Generic;
using System.Windows.Forms;
using System.Drawing;
using System.IO;

namespace CadPlugins.LandscapeCad
{
    internal sealed class SheetDateForm:Form
    {
        readonly List<SheetPage> pages;
        readonly DateTimePicker date=new DateTimePicker{Format=DateTimePickerFormat.Custom,CustomFormat="yyyy-MM-dd",
            Width=138,MinDate=new DateTime(1900,1,1),MaxDate=new DateTime(2099,12,31),Margin=new Padding(4,5,4,0)};
        readonly CheckBox shared=new CheckBox{AutoSize=true,Text="同时修改共享块及外参，会影响所有引用（含未选图纸）",
            ForeColor=Color.FromArgb(168,79,17),Margin=new Padding(12,7,0,0)};
        readonly DataGridView grid=new DataGridView{Dock=DockStyle.Fill,AutoGenerateColumns=false,AllowUserToAddRows=false,
            ReadOnly=true,AllowUserToDeleteRows=false,RowHeadersVisible=false,AllowUserToResizeRows=false,
            SelectionMode=DataGridViewSelectionMode.FullRowSelect,BackgroundColor=Color.White,BorderStyle=BorderStyle.None,
            GridColor=Color.FromArgb(219,228,231),EnableHeadersVisualStyles=false,ColumnHeadersHeight=31};
        readonly Label note=new Label{Dock=DockStyle.Fill,TextAlign=ContentAlignment.MiddleLeft,ForeColor=SheetUi.Teal};
        readonly Button save;
        readonly Dictionary<SheetPage,string> blocked=new Dictionary<SheetPage,string>();
        internal bool Saved{get;private set;}
        internal SheetDateForm(List<SheetPage> selected)
        {
            pages=selected;
            SheetUi.Init(this,"批量修改出图日期",882,432);
            var top=SheetUi.Bar(SheetUi.Caption("统一出图日期"),date,shared);
            top.Height=40;
            grid.RowTemplate.Height=28;
            grid.ColumnHeadersDefaultCellStyle.BackColor=Color.FromArgb(235,243,245);
            grid.DefaultCellStyle.SelectionBackColor=Color.FromArgb(216,234,245);
            grid.DefaultCellStyle.SelectionForeColor=Color.Black;
            grid.AlternatingRowsDefaultCellStyle.BackColor=Color.FromArgb(247,250,251);
            void Column(string title,int width,bool fill=false)
            {
                grid.Columns.Add(new DataGridViewTextBoxColumn{HeaderText=title,Width=width,SortMode=DataGridViewColumnSortMode.NotSortable,
                    AutoSizeMode=fill?DataGridViewAutoSizeColumnMode.Fill:DataGridViewAutoSizeColumnMode.None});
            }
            Column("图号",86);Column("图名",150,true);Column("原日期",106);Column("修改后",106);Column("日期来源",170);Column("状态",190);
            foreach(var page in pages){
                var d=page.IssueDate;
                string kind=d==null||d.Problem!=""?"":!d.Shared?"本图":string.Equals(d.File,page.File,StringComparison.OrdinalIgnoreCase)?"共享块":"外参";
                var number=string.IsNullOrWhiteSpace(page.Number)?"无图号":page.Number;
                var title=page.Frame=="@layout"||string.IsNullOrWhiteSpace(page.Title)?Path.GetFileName(page.File)+" · "+page.Space:page.Title;
                var row=grid.Rows[grid.Rows.Add(number,title,d?.Original,"",kind==""?"":kind+" · "+Path.GetFileName(d.File),"")];
                row.Cells[0].ToolTipText=page.File+" · "+page.Space;
                row.Cells[4].ToolTipText=d?.File??"";
                try{blocked[page]=d?.Check()??"未识别到出图日期";}
                catch(Exception ex){blocked[page]=ex.Message;}
            }
            shared.Visible=pages.Any(p=>p.IssueDate?.Shared==true);
            // A directly selected template is itself the intended source. Keep
            // the final shared-source confirmation and backup on commit.
            shared.Checked=pages.Count>0&&pages.All(p=>p.Frame=="@layout"&&p.IssueDate?.Shared==true&&
                string.Equals(p.File,p.IssueDate.File,StringComparison.OrdinalIgnoreCase));
            save=SheetUi.Button("修改并保存",Commit,106,true);
            var close=SheetUi.Button("关闭",Close);
            CancelButton=close;
            var buttons=SheetUi.Bar(save,close);
            buttons.Dock=DockStyle.Right;buttons.Width=192;
            var bottom=new Panel{Dock=DockStyle.Bottom,Height=41,Padding=new Padding(3,7,0,0)};
            bottom.Controls.Add(note);bottom.Controls.Add(buttons);
            Controls.Add(grid);Controls.Add(bottom);Controls.Add(top);
            date.ValueChanged+=(s,e)=>Preview();shared.CheckedChanged+=(s,e)=>Preview();
            Preview();
        }
        List<SheetPage> Preview()
        {
            var ready=new List<SheetPage>();
            for(int i=0;i<pages.Count;i++){
                var p=pages[i];var d=p.IssueDate;
                var row=grid.Rows[i];
                string status=blocked[p];
                if(status==""){
                    string value=d.Format(date.Value);
                    row.Cells[3].Value=value;
                    if(value==d.Original)status="日期相同";
                    else if(d.Shared&&!shared.Checked)status="共享来源 · 已跳过";
                    else{status="待修改";ready.Add(p);}
                }
                SetStatus(row,status,status=="待修改");
            }
            save.Enabled=ready.Count>0;
            note.Text=$"选中 {pages.Count} 张    待修改 {ready.Count} 张    保存时在源图旁保留 .bak 备份";
            return ready;
        }
        static void SetStatus(DataGridViewRow row,string text,bool ok)
        {
            row.Cells[5].Value=text;row.Cells[5].ToolTipText=text;
            row.Cells[5].Style.ForeColor=ok?SheetUi.Teal:Color.FromArgb(165,83,26);
        }
        void Commit()
        {
            var ready=Preview();
            if(ready.Count==0)return;
            if(ready.Any(p=>p.IssueDate.Shared)&&MessageBox.Show(this,
                "以下文件包含共享日期，未选图纸也可能受影响。确定修改并保存吗？\n\n"+
                string.Join("\n",ready.Where(p=>p.IssueDate.Shared).Select(p=>p.IssueDate.File).Distinct(StringComparer.OrdinalIgnoreCase)),
                Text,MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
            UseWaitCursor=true;
            try{
                var result=SheetDate.Save(ready,date.Value,shared.Checked);
                int count=result.Values.Count(v=>v=="已保存");
                Saved=count>0;
                for(int i=0;i<pages.Count;i++)
                    if(result.TryGetValue(pages[i],out var state))SetStatus(grid.Rows[i],state,state=="已保存");
                note.Text=$"已保存 {count} 张    失败 {result.Count-count} 张    跳过 {pages.Count-result.Count} 张"+(Saved?"    源图已备份":"");
                save.Enabled=date.Enabled=shared.Enabled=false;
            }finally{UseWaitCursor=false;}
        }
    }
}
