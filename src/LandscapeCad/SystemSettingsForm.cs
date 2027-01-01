using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace CadPlugins.LandscapeCad
{
    internal sealed class SystemSettingsForm : Form
    {
        private static readonly Color Teal=Color.FromArgb(0,105,102), Ink=Color.FromArgb(39,58,69),
            Muted=Color.FromArgb(90,109,121), Edge=Color.FromArgb(220,229,232),
            Accent=Color.FromArgb(223,242,239), Paper=Color.FromArgb(245,248,249);
        private readonly DataGridView grid=new DataGridView{Name="Commands"};
        private readonly TextBox search=new TextBox{Name="Search",Width=172,Anchor=AnchorStyles.Left};
        private readonly Label summary=Caption("",Muted);
        private readonly Label hint=Caption("",Muted);
        private readonly CheckBox checkUpdates=new CheckBox{Name="CheckUpdates",Text="启动时检查更新（每天一次）",AutoSize=true,Anchor=AnchorStyles.Left};
        private readonly CheckBox attributeEdit=new CheckBox{Name="AttributeInPlace",Text="双击编辑块内文字",AutoSize=true,Anchor=AnchorStyles.Left};
        private readonly List<Button> groups=new List<Button>();
        private readonly UserPreferences original;
        private readonly Action<UserPreferences> save;
        private readonly Dictionary<string,string> modules=H2cTools.ModuleAliases();
        private readonly Dictionary<string,string> edits=new Dictionary<string,string>();
        private readonly (string Category,string Text,string Command)[] commands=Sidebar.ShortcutCommands.ToArray();
        private string group="全部命令";
        private bool filling;
        private readonly Font bold;

        private static Label Caption(string text,Color color)=>new Label{Text=text,AutoSize=true,
            ForeColor=color,Anchor=AnchorStyles.Left,TextAlign=ContentAlignment.MiddleLeft};
        private static Button ActionButton(string text,int width=84,bool primary=false)
        {
            var button=new Button{Text=text,FlatStyle=FlatStyle.Flat,Size=new Size(width,30),Anchor=AnchorStyles.Left,
                BackColor=primary?Teal:Color.White,ForeColor=primary?Color.White:Ink,Cursor=Cursors.Hand};
            button.FlatAppearance.BorderColor=primary?Teal:Color.FromArgb(191,207,211);
            return button;
        }

        internal SystemSettingsForm(UserPreferences settings,Action<UserPreferences> save)
        {
            original=settings;this.save=save;
            Text="系统设置";Font=new Font("Microsoft YaHei UI",9);bold=new Font(Font,FontStyle.Bold);
            ClientSize=new Size(812,608);MinimumSize=new Size(786,560);
            ShowInTaskbar=false;StartPosition=FormStartPosition.CenterParent;
            BackColor=Color.White;ForeColor=Ink;AutoScaleMode=AutoScaleMode.Dpi;
            var root=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=2,RowCount=5,Padding=new Padding(16,8,16,6)};
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,152));
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            foreach(int h in new[]{40,44,0,44,49}) root.RowStyles.Add(h==0?new RowStyle(SizeType.Percent,100):new RowStyle(SizeType.Absolute,h));
            Controls.Add(root);
            root.Controls.Add(Heading("文字编辑"),0,0);
            attributeEdit.Checked=settings.AttributeInPlace;
            var editing=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=2,RowCount=1,Margin=Padding.Empty};
            editing.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            editing.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            editing.Controls.Add(attributeEdit);
            editing.Controls.Add(Caption("普通及嵌套块文字同步到同一块定义，直属属性只改当前实例。",Muted));
            root.Controls.Add(editing,1,0);
            root.Controls.Add(Heading("命令与快捷键"),0,1);
            var bar=new TableLayoutPanel{ColumnCount=4,RowCount=1,Dock=DockStyle.Fill,Margin=Padding.Empty};
            bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            for(int i=0;i<3;i++) bar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            var clear=ActionButton("清空",52);clear.Height=26;
            clear.Click+=(s,e)=>{search.Clear();search.Focus();};
            search.AccessibleName="搜索功能、命令或快捷键";
            bar.Controls.Add(summary);bar.Controls.Add(Caption("搜索",Muted));bar.Controls.Add(search);bar.Controls.Add(clear);
            root.Controls.Add(bar,1,1);
            var nav=new FlowLayoutPanel{Dock=DockStyle.Fill,FlowDirection=FlowDirection.TopDown,WrapContents=false,
                Margin=new Padding(0,0,14,0),AutoScroll=true,BackColor=Paper,Padding=new Padding(0,6,0,0)};
            foreach(var name in new[]{"全部命令","已设快捷键"}.Concat(commands.Select(c=>c.Category).Distinct()))
            {
                var button=ActionButton(name,136);button.Height=37;button.Tag=name;
                button.FlatAppearance.BorderSize=0;button.FlatAppearance.MouseOverBackColor=Accent;
                button.TextAlign=ContentAlignment.MiddleLeft;button.Padding=new Padding(13,0,0,0);
                button.Paint+=(s,e)=>{
                    int count=name=="全部命令"?commands.Length:name=="已设快捷键"?commands.Count(c=>Shortcut(c.Command).Length>0):
                        commands.Count(c=>c.Category==name);
                    var rect=button.ClientRectangle;rect.Width-=12;
                    TextRenderer.DrawText(e.Graphics,count.ToString(),Font,rect,button.Text==group?Teal:Muted,
                        TextFormatFlags.Right|TextFormatFlags.VerticalCenter);
                    if(button.Text==group)using(var brush=new SolidBrush(Teal))e.Graphics.FillRectangle(brush,0,0,3,button.Height);
                };
                button.Margin=new Padding(0,name=="设置"?8:0,0,0);
                button.Click+=(s,e)=>{group=name;Populate();};
                groups.Add(button);nav.Controls.Add(button);
            }
            root.Controls.Add(nav,0,2);
            ConfigureGrid();
            root.Controls.Add(grid,1,2);
            var footer=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=3,RowCount=1,Margin=new Padding(0,6,0,0)};
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            var accept=ActionButton("确定",86,true);var cancel=ActionButton("取消",86);
            accept.Click+=(s,e)=>Finish();cancel.DialogResult=DialogResult.Cancel;CancelButton=cancel;AcceptButton=accept;
            hint.AutoSize=false;hint.Dock=DockStyle.Fill;hint.AutoEllipsis=true;
            footer.Controls.Add(hint);footer.Controls.Add(accept);footer.Controls.Add(cancel);
            root.Controls.Add(Heading("版本与更新"),0,3);
            var updates=new TableLayoutPanel{ColumnCount=3,RowCount=1,Dock=DockStyle.Fill,Margin=Padding.Empty};
            updates.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            updates.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            updates.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            checkUpdates.Checked=settings.CheckUpdates;
            var check=ActionButton(UpdateNotice.Available?"发现新版":"检查更新",104);
            check.Name="CheckNow";
            check.Click+=(s,e)=>{using(var form=new UpdateForm())form.ShowDialog(this);};
            updates.Controls.Add(Caption("LandscapeCad  "+PluginUpdates.Current+"     ",Ink));
            updates.Controls.Add(checkUpdates);
            updates.Controls.Add(check);
            root.Controls.Add(updates,1,3);
            root.Controls.Add(footer,0,4);root.SetColumnSpan(footer,2);
            foreach(var item in commands)
                if(settings.Shortcuts!=null && settings.Shortcuts.TryGetValue(item.Command,out var key)) edits[item.Command]=key;
            search.TextChanged+=(s,e)=>Populate();
            search.KeyDown+=(s,e)=>{if(e.KeyCode==Keys.Enter){grid.Focus();e.SuppressKeyPress=true;}};
            Populate();
        }

        private Label Heading(string caption){var label=Caption(caption,Teal);label.Font=bold;return label;}

        private void ConfigureGrid()
        {
            ManagerGrid.Configure(grid,false);
            grid.Margin=Padding.Empty;grid.BorderStyle=BorderStyle.None;grid.EnableHeadersVisualStyles=false;
            grid.ColumnHeadersDefaultCellStyle.BackColor=Color.FromArgb(232,239,241);
            grid.ColumnHeadersDefaultCellStyle.ForeColor=Ink;grid.ColumnHeadersDefaultCellStyle.SelectionBackColor=Color.FromArgb(232,239,241);
            grid.ColumnHeadersDefaultCellStyle.SelectionForeColor=Ink;grid.ColumnHeadersHeight=32;
            grid.ColumnHeadersHeightSizeMode=DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
            grid.RowTemplate.Height=29;grid.GridColor=Edge;grid.CellBorderStyle=DataGridViewCellBorderStyle.SingleHorizontal;
            grid.DefaultCellStyle.Padding=new Padding(5,0,0,0);grid.AlternatingRowsDefaultCellStyle.BackColor=Paper;
            grid.DefaultCellStyle.SelectionBackColor=Accent;grid.DefaultCellStyle.SelectionForeColor=Ink;
            grid.EditMode=DataGridViewEditMode.EditOnEnter;grid.AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.Fill;
            foreach(var col in new[]{("功能",25),("快捷键",19),("CAD 命令",39),("分类",17)})
                grid.Columns.Add(new DataGridViewTextBoxColumn{HeaderText=col.Item1,FillWeight=col.Item2,ReadOnly=col.Item1!="快捷键",
                    SortMode=DataGridViewColumnSortMode.NotSortable,MaxInputLength=col.Item1=="快捷键"?20:100});
            grid.Columns[1].DefaultCellStyle.ForeColor=Teal;grid.Columns[1].DefaultCellStyle.Font=bold;
            grid.Columns[2].DefaultCellStyle.ForeColor=grid.Columns[3].DefaultCellStyle.ForeColor=Muted;
            grid.EditingControlShowing+=(s,e)=>{if(e.Control is TextBox box){box.CharacterCasing=CharacterCasing.Upper;box.SelectAll();}};
            grid.CellValueChanged+=(s,e)=>{
                if(filling || e.RowIndex<0 || e.ColumnIndex!=1) return;
                var row=grid.Rows[e.RowIndex];
                var key=Convert.ToString(row.Cells[1].Value).Trim().ToUpperInvariant();
                var command=(string)row.Tag;
                if(modules.TryGetValue(command,out var inherited) ? inherited==key : key.Length==0)
                    edits.Remove(command);
                else edits[command]=key;
                groups[1].Invalidate();
                UpdateStatus();
            };
            grid.SelectionChanged+=(s,e)=>{if(!filling)UpdateStatus();};
        }

        private string Shortcut(string cmd) => cmd=="QLAY"?"QQ":edits.TryGetValue(cmd,out var alias)?alias:
            modules.TryGetValue(cmd,out var value)?value:"";

        private void Populate()
        {
            grid.EndEdit();
            foreach(var button in groups)
            {
                bool active=button.Text==group;
                button.BackColor=active?Accent:Paper;button.ForeColor=active?Teal:Ink;button.Font=active?bold:Font;
            }
            filling=true;
            grid.SuspendLayout();
            grid.Rows.Clear();
            var query=search.Text.Trim();
            foreach(var item in commands)
            {
                var key=Shortcut(item.Command);
                if(group!="全部命令" && group!=item.Category && !(group=="已设快捷键" && key.Length>0))continue;
                if(query.Length>0 && (item.Text+" "+item.Command+" "+key+" "+item.Category).IndexOf(query,StringComparison.OrdinalIgnoreCase)<0) continue;
                var row=grid.Rows[grid.Rows.Add(item.Text,key,item.Command,item.Category)];
                row.Tag=item.Command;
                var cell=row.Cells[1];
                cell.ReadOnly=item.Command=="QLAY";
                cell.ToolTipText=cell.ReadOnly?"QQ 为优先命令":"单击输入，清空可停用";
                row.Cells[0].ToolTipText=H2cTools.Hint(item.Command,item.Text);
            }
            grid.ResumeLayout();filling=false;
            UpdateStatus();
        }

        private void UpdateStatus()
        {
            summary.Text=search.TextLength>0?group+"    匹配 "+grid.RowCount+" 项":"单击快捷键列编辑";
            hint.ForeColor=Muted;
            var cmd=grid.CurrentRow?.Tag as string;
            if(grid.RowCount==0) hint.Text="没有匹配的命令，请切换分类或清空搜索。";
            else if(cmd=="QLAY") hint.Text="QQ 为图层控制的优先命令。选中对象后可按 C、D、F、V 或 L。";
            else hint.Text="单击快捷键列输入短码，留空停用。以英文字母开头，最多 20 位。";
        }

        private void Finish()
        {
            try
            {
                if(!grid.EndEdit())return;
                var next=new UserPreferences{DecimalPlaces=original.Precision,Shortcuts=new Dictionary<string,string>(edits),AttributeInPlace=attributeEdit.Checked,CheckUpdates=checkUpdates.Checked};
                var before=original.Shortcuts??new Dictionary<string,string>();
                bool changed=original.CheckUpdates!=next.CheckUpdates||original.AttributeInPlace!=next.AttributeInPlace||before.Count!=edits.Count ||
                    edits.Any(p=>!before.TryGetValue(p.Key,out var value) || value!=p.Value);
                if(changed)save(next);
                DialogResult=DialogResult.OK;
            }
            catch(Exception error){hint.ForeColor=Color.Firebrick;hint.Text=error.Message;}
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if(disposing)bold?.Dispose();
        }
    }
}
