using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace CadPlugins.LandscapeCad
{
    internal sealed partial class SystemSettingsForm : SettingsWindow
    {
        private readonly DataGridView grid=new DataGridView{Name="Commands"};
        private readonly TextBox search=new TextBox{Name="Search",Anchor=AnchorStyles.Left|AnchorStyles.Right};
        private readonly ComboBox category=new ComboBox{Name="Category",Width=115,Anchor=AnchorStyles.Left,
            DropDownStyle=ComboBoxStyle.DropDownList,AccessibleName="命令分类"};
        private readonly CheckBox assigned=new CheckBox{Name="Assigned",Text="仅已设置",AutoSize=true,Anchor=AnchorStyles.Left};
        private readonly Label summary=Caption("",Muted);
        private readonly CheckBox checkUpdates=new CheckBox{Name="CheckUpdates",Text="启动时自动检查更新",AutoSize=true,Anchor=AnchorStyles.Left};
        private readonly CheckBox attributeEdit=new CheckBox{Name="AttributeInPlace",Text="双击编辑块内文字",AutoSize=true,Anchor=AnchorStyles.Left};
        private readonly UserPreferences original;
        private readonly Action<UserPreferences> save;
        private readonly Dictionary<string,string> modules=H2cTools.ModuleAliases();
        private readonly Dictionary<string,string> edits=new Dictionary<string,string>();
        private readonly (string Category,string Text,string Command)[] commands=Sidebar.ShortcutCommands.ToArray();
        private bool filling,commandsLoaded;
        private readonly CheckBox autoIme=new CheckBox{Name="AutoIme",Text="自动切换输入法",AutoSize=true,Anchor=AnchorStyles.Left};
        private readonly CheckBox diagnostic=new CheckBox{Name="ImeLogging",Text="记录诊断日志",AutoSize=true,Anchor=AnchorStyles.Left};
        private readonly ImeReport ime;
        internal string ImeChanges
        {
            get
            {
                if(ime==null)return "";
                var changes=autoIme.Checked==ime.Saved ? "" : (autoIme.Checked?"IMEON\n":"IMEOFF\n");
                if(diagnostic.Checked!=ime.Logging)changes+="IMEDEBUG\n";
                return changes;
            }
        }

        internal SystemSettingsForm(UserPreferences settings,Action<UserPreferences> save):base("系统设置",5,ProjectIcon.SystemSettings)
        {
            original=settings;this.save=save;
            ime=ImeRuntime.TryReport();
            attributeEdit.Checked=settings.AttributeInPlace;
            checkUpdates.Checked=settings.CheckUpdates;
            foreach(var item in commands)
                if(settings.Shortcuts!=null && settings.Shortcuts.TryGetValue(item.Command,out var key)) edits[item.Command]=key;

            ((Button)AcceptButton).Click+=(s,e)=>Finish();
            AddPage(0,ProjectIcon.Editing,"文字编辑",EditingPage());
            AddPage(1,ProjectIcon.Shortcuts,"快捷键设置",ShortcutsPage(),summary);
            AddPage(2,ProjectIcon.Ime,"输入法",ImePage());
            AddPage(3,ProjectIcon.Updates,"版本与更新",UpdatesPage(),ProjectLink("GitHub 发布页",PluginUpdates.Releases+"/latest"));
            AddPage(4,ProjectIcon.About,"关于",AboutPage(),ProjectLink("GitHub 项目主页",PluginUpdates.Repository));
            Ready();
        }

        private Control AboutPage()
        {
            var page=LayoutFor(new[]{0},78,48,38,25,25,36,0);
            page.Padding=new Padding(0,14,0,0);
            var product=LayoutFor(new[]{80,0,-1},0);
            product.BackColor=Paper;
            product.Padding=new Padding(0,0,15,0);
            var logo=new Panel{Dock=DockStyle.Fill,Margin=new Padding(12,10,6,10)};
            logo.Paint+=(s,e)=>{
                int size=Math.Min(logo.Width,logo.Height);
                if(size<1)return;
                using(var image=ProjectIcons.Draw(ProjectIcon.Landscape,size))
                    e.Graphics.DrawImageUnscaled(image,(logo.Width-size)/2,(logo.Height-size)/2);
            };
            product.Controls.Add(logo);
            var brand=LayoutFor(new[]{0},0,0);
            brand.Padding=new Padding(0,12,0,12);
            var name=Heading("LandscapeCad");
            name.Font=title;
            brand.Controls.Add(name);
            brand.Controls.Add(Caption("景观施工图 CAD 插件",Muted));
            product.Controls.Add(brand);
            var version=Heading("v"+PluginUpdates.Current);
            version.Name="AboutVersion";version.ForeColor=Teal;version.BackColor=Accent;
            version.Padding=new Padding(11,5,11,5);
            product.Controls.Add(version);
            page.Controls.Add(product);

            var details=LayoutFor(new[]{52,0,78,-1},0);
            details.Padding=new Padding(0,0,15,0);
            details.Controls.Add(Caption("作者",Muted));
            details.Controls.Add(Heading("H2C"));
            details.Controls.Add(Caption("适用环境",Muted));
            details.Controls.Add(Caption("AutoCAD 2020–2026  ·  Windows x64",Ink));
            details.Paint+=(s,e)=>{using(var pen=new Pen(Edge))e.Graphics.DrawLine(pen,0,details.Height-1,details.Width,details.Height-1);};
            page.Controls.Add(details);
            var license=Heading("开源协议  ·  MIT License");license.ForeColor=Teal;
            page.Controls.Add(license);
            page.Controls.Add(Caption("可以免费使用、修改和分发，也可用于商业项目。分发时请保留版权声明和许可声明。",Ink));
            page.Controls.Add(Caption("软件按原样提供，不附带担保。第三方组件遵循各自的许可条款。",Muted));
            var links=LayoutFor(new[]{-1,-1,0},0);
            void AddLink(string title,string path){
                var link=ProjectLink(title,PluginUpdates.Repository+path);
                link.Anchor=AnchorStyles.Left;link.Margin=new Padding(3,0,25,0);
                links.Controls.Add(link);
            }
            AddLink("查看 MIT 协议","/blob/main/LICENSE");
            AddLink("第三方许可","/blob/main/THIRD_PARTY_NOTICES.md");
            AddLink("反馈问题","/issues");
            page.Controls.Add(links);
            var credit=Caption("© 2026–2027 Hett0000 and LandscapeCad contributors",Muted);
            credit.Anchor=AnchorStyles.Left|AnchorStyles.Bottom;
            credit.Margin=new Padding(3,0,0,10);
            page.Controls.Add(credit);
            return page;
        }

        protected override bool CanLeavePage()=>active!=1 || grid.EndEdit();
        protected override void PageChanged()
        {
            if(active!=1)return;
            if(!commandsLoaded)Populate();
            else UpdateStatus();
        }

        private Control ImePage()
        {
            var page=LayoutFor(new[]{0},75,42,0,38);
            page.Padding=new Padding(0,14,0,0);
            autoIme.Enabled=diagnostic.Enabled=ime!=null;
            autoIme.Checked=ime?.Saved==true;
            diagnostic.Checked=ime?.Logging==true;
            page.Controls.Add(Option(autoIme,"输入 CAD 命令时切换到英文，编辑文字时切换到中文输入法。"));
            var status=LayoutFor(new[]{0,-1},0);
            var heading=Heading("输入状态与诊断");heading.ForeColor=Teal;
            status.Controls.Add(heading);
            if(ime!=null)status.Controls.Add(Caption("AutoIME  "+ime.Version+"    ·    打开设置时的状态",Muted));
            page.Controls.Add(status);
            var panel=LayoutFor(new[]{0},0);
            panel.BackColor=Paper;panel.Padding=new Padding(12,9,8,6);
            var details=new TextBox{Name="ImeDetails",Multiline=true,ReadOnly=true,TabStop=false,
                Dock=DockStyle.Fill,BorderStyle=BorderStyle.None,BackColor=Paper,ForeColor=Ink,ScrollBars=ScrollBars.Vertical,
                Text=ime?.Details??"输入法组件尚未就绪。请在 CAD 命令行执行 IMESTATUS 后重新打开系统设置。"};
            panel.Controls.Add(details);
            page.Controls.Add(panel);
            page.Controls.Add(diagnostic);
            return page;
        }

        private TableLayoutPanel Option(CheckBox toggle,string description)
        {
            var row=LayoutFor(new[]{0},32,32);
            toggle.Font=bold;toggle.Cursor=Cursors.Hand;
            var explanation=Caption(description,Muted);explanation.Margin=new Padding(22,0,0,0);
            explanation.Anchor=AnchorStyles.Top|AnchorStyles.Left;
            row.Controls.Add(toggle);row.Controls.Add(explanation);
            return row;
        }

        private Control EditingPage()
        {
            var page=LayoutFor(new[]{0},74,42,82,82,0);
            page.Padding=new Padding(0,14,0,0);
            page.Controls.Add(Option(attributeEdit,"开启后，双击块内文字或属性值即可在图面上直接编辑。"));
            var scope=Heading("修改范围");scope.ForeColor=Teal;
            page.Controls.Add(scope);
            page.Controls.Add(Example(true,"普通文字与多行文字","同一块定义的所有实例同步更新，嵌套块也一样。"));
            page.Controls.Add(Example(false,"块属性值","只修改当前块的直属属性，其他实例保持原值。"));
            return page;
        }

        private Control Example(bool shared,string text,string description)
        {
            var row=LayoutFor(new[]{132,0},0);
            row.Margin=new Padding(3,3,3,5);
            var diagram=new Panel{Dock=DockStyle.Fill,BackColor=Paper,Margin=new Padding(0,2,14,2)};
            diagram.Paint+=(s,e)=>{
                var g=e.Graphics;
                float u=diagram.Width/118f;
                for(int i=0;i<2;i++){
                    bool changed=shared||i==0;
                    var color=changed?Teal:Muted;
                    var rect=Rectangle.Round(new RectangleF((12+50*i)*u,17*u,43*u,36*u));
                    using(var pen=new Pen(color,u)){
                        g.DrawRectangle(pen,rect);
                        g.DrawLine(pen,rect.Left,rect.Bottom-7*u,rect.Right,rect.Bottom-7*u);
                    }
                    rect.Height-=(int)(7*u);
                    TextRenderer.DrawText(g,changed?"A2":"A1",bold,rect,color,TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter);
                }
            };
            var copy=LayoutFor(new[]{0},28,28);
            copy.Padding=new Padding(0,9,0,0);
            copy.Controls.Add(Heading(text));copy.Controls.Add(Caption(description,Muted));
            row.Controls.Add(diagram);row.Controls.Add(copy);
            return row;
        }

        private Control ShortcutsPage()
        {
            var page=LayoutFor(new[]{0},52,0);
            var bar=LayoutFor(new[]{-1,-1,-1,0,-1},0);
            category.Items.Add("全部分类");
            category.Items.AddRange(commands.Select(c=>c.Category).Distinct().ToArray());
            category.SelectedIndex=0;
            var clear=ActionButton("清空",52);clear.Height=26;
            clear.Click+=(s,e)=>{search.Clear();search.Focus();};
            search.AccessibleName="搜索功能、命令或快捷键";
            bar.Controls.Add(category);bar.Controls.Add(assigned);bar.Controls.Add(Caption("搜索",Muted));
            bar.Controls.Add(search);bar.Controls.Add(clear);
            page.Controls.Add(bar);
            ConfigureGrid();
            page.Controls.Add(grid);
            category.SelectedIndexChanged+=(s,e)=>Populate();
            assigned.CheckedChanged+=(s,e)=>Populate();
            search.TextChanged+=(s,e)=>Populate();
            search.KeyDown+=(s,e)=>{if(e.KeyCode==Keys.Enter){grid.Focus();e.SuppressKeyPress=true;}};
            return page;
        }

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
                UpdateStatus();
            };
            grid.SelectionChanged+=(s,e)=>{if(!filling)UpdateStatus();};
        }

        private string Shortcut(string cmd) => cmd=="QLAY"?"QQ":edits.TryGetValue(cmd,out var alias)?alias:
            modules.TryGetValue(cmd,out var value)?value:"";

        private void Populate()
        {
            grid.EndEdit();
            filling=true;
            grid.SuspendLayout();
            grid.Rows.Clear();
            var query=search.Text.Trim();
            foreach(var item in commands)
            {
                var key=Shortcut(item.Command);
                if((category.SelectedIndex>0 && item.Category!=category.Text) || (assigned.Checked && key.Length==0))continue;
                if(query.Length>0 && (item.Text+" "+item.Command+" "+key+" "+item.Category).IndexOf(query,StringComparison.OrdinalIgnoreCase)<0) continue;
                var row=grid.Rows[grid.Rows.Add(item.Text,key,item.Command,item.Category)];
                row.Tag=item.Command;
                var cell=row.Cells[1];
                cell.ReadOnly=item.Command=="QLAY";
                cell.ToolTipText=cell.ReadOnly?"QQ 为优先命令":"单击输入，清空可停用";
                row.Cells[0].ToolTipText=H2cTools.Hint(item.Command,item.Text);
            }
            grid.ResumeLayout();filling=false;commandsLoaded=true;
            UpdateStatus();
        }

        private void UpdateStatus()
        {
            if(active!=1)return;
            summary.Text="显示 "+grid.RowCount+" / "+commands.Length+" 条命令";
            hint.ForeColor=Muted;
            var cmd=grid.CurrentRow?.Tag as string;
            if(grid.RowCount==0) hint.Text="没有匹配的命令，请调整筛选条件或清空搜索。";
            else if(cmd=="QLAY") hint.Text="QQ 为图层控制的优先命令。选中对象后可按 C、D、F、V 或 L。";
            else hint.Text="单击快捷键列输入短码，留空停用。以英文字母开头，最多 20 位。";
        }

        private void Finish()
        {
            bool shortcutsChanged=false;
            try
            {
                if(!grid.EndEdit())return;
                var next=new UserPreferences{DecimalPlaces=original.Precision,Shortcuts=new Dictionary<string,string>(edits),AttributeInPlace=attributeEdit.Checked,CheckUpdates=checkUpdates.Checked};
                var before=original.Shortcuts??new Dictionary<string,string>();
                shortcutsChanged=before.Count!=edits.Count || edits.Any(p=>!before.TryGetValue(p.Key,out var value) || value!=p.Value);
                if(shortcutsChanged || original.CheckUpdates!=next.CheckUpdates || original.AttributeInPlace!=next.AttributeInPlace)save(next);
                DialogResult=DialogResult.OK;
            }
            catch(Exception error)
            {
                if(shortcutsChanged)SwitchPage(1);
                hint.ForeColor=Color.Firebrick;hint.Text=error.Message;
            }
        }

    }
}
