using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using Autodesk.AutoCAD.DatabaseServices;

namespace CadPlugins.LandscapeCad
{
    internal sealed class GroundManagerForm : Form
    {
        private readonly ProjectSettings draft;
        private readonly GroundPatterns patterns;
        private readonly BindingList<GroundPlant> rows;
        private readonly DataGridView grid = new DataGridView();
        private readonly GroundPreview preview;
        private readonly Button sort = new Button { AutoSize = true };
        internal Action<string> ActionRequested;
        private GroundPlant Current => grid.CurrentRow?.DataBoundItem as GroundPlant;

        internal GroundManagerForm(ProjectSettings settings, GroundPatterns patterns)
        {
            draft = settings;
            this.patterns = patterns;
            rows = new BindingList<GroundPlant>(settings.GroundPlants);
            Text = "灌木地被管理器";
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(1140,448); MinimumSize = new Size(970,340);
            var layout = new TableLayoutPanel { Dock=DockStyle.Fill,Padding=new Padding(8),ColumnCount=2,RowCount=2 };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,20));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,80));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent,100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute,42));
            preview=new GroundPreview(patterns){Cursor=Cursors.Hand,Margin=new Padding(0,0,8,4)};
            preview.Click+=(s,e)=>PickPattern();
            grid.Dock=DockStyle.Fill;grid.AutoGenerateColumns=false;grid.AllowUserToAddRows=false;grid.AllowUserToDeleteRows=false;
            grid.RowHeadersVisible=false;grid.AllowUserToResizeRows=false;grid.BackgroundColor=Color.White;
            grid.SelectionMode=DataGridViewSelectionMode.FullRowSelect;grid.MultiSelect=true;
            grid.EditMode=DataGridViewEditMode.EditOnKeystrokeOrF2;
            grid.AlternatingRowsDefaultCellStyle.BackColor=Color.FromArgb(246,246,231);
            grid.DefaultCellStyle.SelectionBackColor=Color.FromArgb(206,225,239);grid.DefaultCellStyle.SelectionForeColor=Color.Black;
            Add("名称","Name",110); Add("填充","Fill",44,true);Add("填充名称","Pattern",94);Add("比例","Scale",52);
            Add("角度","Angle",50);Add("填充颜色","Color",71);Add("拉丁名","Latin",100);Add("高度(cm)","Height",72);
            Add("冠幅(cm)","Crown",72);Add("密度(株/㎡)","Density",75);Add("备注","Notes",180);
            grid.Columns["Pattern"].ReadOnly=grid.Columns["Color"].ReadOnly=true;
            grid.Columns["Notes"].AutoSizeMode=DataGridViewAutoSizeColumnMode.Fill;grid.Columns["Notes"].MinimumWidth=120;
            void ApplyTitles()
            {
                var titles = GroundColumns.Titles(draft);
                grid.Columns["Name"].HeaderText = titles[GroundColumns.Name];
                grid.Columns["Latin"].HeaderText = titles[GroundColumns.Latin];
                grid.Columns["Height"].HeaderText = titles[GroundColumns.Height];
                grid.Columns["Crown"].HeaderText = titles[GroundColumns.Crown];
                grid.Columns["Density"].HeaderText = titles[GroundColumns.Density];
                grid.Columns["Notes"].HeaderText = titles[GroundColumns.Notes];
            }
            ApplyTitles();
            grid.DataSource=rows;
            grid.CellFormatting+=(s,e)=>{
                if(e.RowIndex<0 || grid.Columns[e.ColumnIndex].Name!="Color" || !(e.Value is short n)) return;
                e.Value=n==256?"ByLayer":n==0?"ByBlock":n.ToString();e.FormattingApplied=true;
            };
            grid.CurrentCellDirtyStateChanged+=(s,e)=>{if(grid.CurrentCell is DataGridViewCheckBoxCell && grid.IsCurrentCellDirty) grid.CommitEdit(DataGridViewDataErrorContexts.Commit);};
            grid.DataError+=(s,e)=>{ e.ThrowException=false;e.Cancel=true; };
            grid.CellDoubleClick+=(s,e)=>{
                if(e.RowIndex<0 || e.ColumnIndex<0) return;
                var column=grid.Columns[e.ColumnIndex].Name;
                if(column=="Pattern") PickPattern();
                if(column=="Color")
                {
                    var dialog=new Autodesk.AutoCAD.Windows.ColorDialog();
                    {
                        dialog.IncludeByBlockByLayer=true;
                        if(dialog.ShowDialog()!=DialogResult.OK) return;
                        using(var color=dialog.Color)
                        {
                            if(!color.IsByLayer && !color.IsByBlock && color.ColorMethod!=Autodesk.AutoCAD.Colors.ColorMethod.ByAci)
                            { MessageBox.Show(this,"请选择索引色、ByLayer 或 ByBlock。");return; }
                            Current.Color=color.ColorIndex;
                        }
                        grid.Refresh();Preview();
                    }
                }
            };
            grid.SelectionChanged+=(s,e)=>Preview();grid.CellValueChanged+=(s,e)=>Preview();
            InstallDrag();

            var footer = new Panel { Dock = DockStyle.Fill, Height = 40, Padding = new Padding(0,4,0,0) };
            var tools = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, AutoScroll = true };
            var actions = new FlowLayoutPanel { Dock = DockStyle.Right, AutoSize = true, WrapContents = false };
            footer.Controls.Add(tools);
            footer.Controls.Add(actions);
            Button AddButton(string label, Action action, bool right = false)
            {
                var button = new Button { Text = label, AutoSize = true };
                button.Click += (s,e) => Run(action);
                (right ? actions : tools).Controls.Add(button);
                return button;
            }
            AddButton("图面提取",()=>{int before=rows.Count;ActionRequested("图面提取");Reorder();Text="灌木地被管理器 · "+rows.Count+" 种（本次新增 "+(rows.Count-before)+" 种）";});
            AddButton("批量添加",BatchAdd);AddButton("导入属性",ImportAttributes);
            AddButton("列头设置",()=>{
                var headers=GroundColumns.Titles(draft);
                var visible=GroundColumns.Visible(draft);
                using(var form=new PointScheduleHeadersForm(headers,visible,GroundColumns.Headers))
                    if(form.ShowDialog(this)==DialogResult.OK){GroundColumns.Set(draft,headers,visible);ApplyTitles();}
            });
            AddButton("删除",()=>{foreach(var plant in Selected()) rows.Remove(plant);});
            var orders = new ContextMenuStrip();
            foreach (var order in new[] { "默认", "名称", "高度", "冠幅", "手动" })
                orders.Items.Add(order, null, (s,e) => Run(() => { draft.GroundOrder = order; Reorder(); }));
            sort.Click += (s,e) => orders.Show(sort, 0, sort.Height);
            tools.Controls.Add(sort);
            AddButton("更新填充", () => ActionRequested("更新填充"), true);
            var report = AddButton("苗木表", () => ActionRequested("苗木表"), true);
            report.Margin = new Padding(3,3,0,3);
            var menu = new ContextMenuStrip();
            foreach (var action in new[] { "更新苗木表属性", "更新苗木表", "苗木表", "导出EXCEL" })
                menu.Items.Add(action, null, (s,e) => Run(() => ActionRequested(action)));
            var arrow = new Button { Text = "▾", Width = 23, Height = report.PreferredSize.Height, Margin = new Padding(0,3,3,3) };
            arrow.ContextMenuStrip = menu;
            arrow.Click += (s,e) => menu.Show(report, 0, report.Height);
            actions.Controls.Add(arrow);
            AddButton("确定", () => { ActionRequested("确定"); DialogResult = DialogResult.OK; }, true);
            var cancel = new Button { Text = "取消", AutoSize = true, DialogResult = DialogResult.Cancel, CausesValidation = false };
            actions.Controls.Add(cancel);
            CancelButton = cancel;
            Disposed += (s,e) => { orders.Dispose(); menu.Dispose(); };
            layout.Controls.Add(preview,0,0);
            layout.Controls.Add(grid,1,0);
            layout.Controls.Add(footer,0,1);
            layout.SetColumnSpan(footer,2);
            Controls.Add(layout);
            Reorder();
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData != Keys.Escape) return base.ProcessCmdKey(ref msg, keyData);
            grid.CancelEdit();
            DialogResult = DialogResult.Cancel;
            return true;
        }

        private void Add(string label,string property,int width,bool check=false)
        {
            DataGridViewColumn c=check?(DataGridViewColumn)new DataGridViewCheckBoxColumn():new DataGridViewTextBoxColumn();
            c.HeaderText=label;c.Name=c.DataPropertyName=property;c.Width=width;c.SortMode=DataGridViewColumnSortMode.NotSortable;
            grid.Columns.Add(c);
        }

        private void Run(Action action)
        {
            try
            {
                if(!grid.EndEdit()) throw new InvalidOperationException("请检查当前单元格的输入值。");
                BindingContext[rows]?.EndCurrentEdit();
                if(rows.Any(p=>string.IsNullOrWhiteSpace(p.Name)||p.Scale<=0||p.Density<0||
                    !Finite(p.Scale)||!Finite(p.Angle)||!Finite(p.Density))) throw new InvalidOperationException("请填写名称、正数比例、有效角度和非负密度。");
                foreach(var row in rows) row.Name=row.Name.Trim();
                if(rows.GroupBy(p=>p.Name,StringComparer.OrdinalIgnoreCase).Any(g=>g.Count()>1)) throw new InvalidOperationException("存在同名地被，请检查名称。");
                action();
            }
            catch(OperationCanceledException) {}
            catch(System.Exception error){MessageBox.Show(this,error.Message,Text,MessageBoxButtons.OK,MessageBoxIcon.Information);}
        }

        private static bool Finite(double n)=>!double.IsNaN(n)&&!double.IsInfinity(n);
        private void Preview(){preview.Plant=Current;preview.Invalidate();}
        private List<GroundPlant> Selected()=>grid.SelectedRows.Cast<DataGridViewRow>().OrderBy(r=>r.Index).Select(r=>(GroundPlant)r.DataBoundItem).ToList();
        private void PickPattern()
        {
            var current=Current;
            if(current==null) return;
            using(var picker=new GroundPatternPicker(patterns,current))
            {
                if(picker.ShowDialog(this)!=DialogResult.OK || picker.Selected==null) return;
                var chosen=Selected();
                foreach(var plant in chosen.Count>0?chosen:new List<GroundPlant>{current}) plant.Pattern=picker.Selected;
                grid.Refresh();Preview();
            }
        }
        private void Reorder()
        {
            var list=draft.GroundPlants;
            var order=draft.GroundOrder??"默认";
            IEnumerable<GroundPlant> sorted=list;
            if(order=="名称") sorted=list.OrderBy(p=>p.Name,StringComparer.CurrentCultureIgnoreCase);
            else if(order=="高度"||order=="冠幅") sorted=list.OrderByDescending(p=>PlantLegend.SizeOf(order=="高度"?p.Height:p.Crown));
            var copy=sorted.ToList(); list.Clear();list.AddRange(copy);
            sort.Text="苗木表顺序【"+order+"】 ▾";rows.ResetBindings();Preview();
        }
        private void InstallDrag()
        {
            grid.AllowDrop=true;
            Point down=Point.Empty;
            grid.MouseDown+=(s,e)=>{down=e.Location;};
            grid.MouseMove+=(s,e)=>{
                if(e.Button!=MouseButtons.Left||Math.Abs(e.Y-down.Y)<SystemInformation.DragSize.Height||grid.IsCurrentCellInEditMode) return;
                if(grid.HitTest(down.X,down.Y).RowIndex>=0 && grid.SelectedRows.Count>0) grid.DoDragDrop(Selected(),DragDropEffects.Move);
            };
            grid.DragOver+=(s,e)=>{if(e.Data.GetDataPresent(typeof(List<GroundPlant>))) e.Effect=DragDropEffects.Move;};
            grid.DragDrop+=(s,e)=>{
                var moving=e.Data.GetData(typeof(List<GroundPlant>)) as List<GroundPlant>;if(moving==null)return;
                var pt=grid.PointToClient(new Point(e.X,e.Y));int index=grid.HitTest(pt.X,pt.Y).RowIndex;
                var anchor=index<0?null:rows[index];if(moving.Contains(anchor))return;
                foreach(var p in moving)draft.GroundPlants.Remove(p);
                index=anchor==null?rows.Count:draft.GroundPlants.IndexOf(anchor);
                draft.GroundPlants.InsertRange(index,moving);draft.GroundOrder="手动";Reorder();
                grid.ClearSelection();foreach(var p in moving)grid.Rows[draft.GroundPlants.IndexOf(p)].Selected=true;
            };
        }
        private void BatchAdd()
        {
            using(var form=new Form { Text="批量添加 · 每行一个地被名称",ClientSize=new Size(300,240),StartPosition=FormStartPosition.CenterParent })
            {
                var text=new TextBox{Multiline=true,Dock=DockStyle.Fill,ScrollBars=ScrollBars.Vertical};
                var ok=new Button{Text="确定",Dock=DockStyle.Bottom,DialogResult=DialogResult.OK};
                form.Controls.Add(text);form.Controls.Add(ok);
                if(form.ShowDialog(this)!=DialogResult.OK)return;
                var names=new HashSet<string>(rows.Select(p=>p.Name),StringComparer.OrdinalIgnoreCase);
                foreach(var name in text.Lines.Select(x=>x.Trim()).Where(x=>x.Length>0&&names.Add(x)))rows.Add(new GroundPlant{Name=name});
                Reorder();
            }
        }
        private void ImportAttributes()
        {
            using(var dialog=new OpenFileDialog{Title="从 DWG 导入地被属性",Filter="AutoCAD 图纸|*.dwg"})
            {
                if(dialog.ShowDialog(this)!=DialogResult.OK)return;
                using(var db=new Database(false,true))
                {
                    db.ReadDwgFile(dialog.FileName,FileOpenMode.OpenForReadAndAllShare,true,"");
                    using(var tx=db.TransactionManager.StartOpenCloseTransaction())
                    {
                        var imported=Drawing.ReadSettings(db,tx);
                        Commands.ExtractGround(db,tx,imported,Drawing.Model(db,tx).Cast<ObjectId>());
                        foreach(var plant in imported.GroundPlants)
                        {
                            var old=rows.FirstOrDefault(p=>string.Equals(p.Name,plant.Name,StringComparison.OrdinalIgnoreCase));
                            var copy=plant.Copy();copy.Id=old?.Id??Guid.NewGuid().ToString("N");
                            if(old==null)rows.Add(copy);
                            else {copy.Sources=old.Sources;rows[rows.IndexOf(old)]=copy;}
                        }
                    }
                }
                Reorder();
            }
        }
    }
}
