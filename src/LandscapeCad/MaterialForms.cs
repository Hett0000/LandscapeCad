using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace CadPlugins.LandscapeCad
{
    internal sealed class MaterialManager : Form
    {
        private const string ColumnSettings = @"Software\LandscapeCad\MaterialManager\ColumnWidths";
        private readonly TextBox search = new TextBox { Name="Search", Width=155 };
        private readonly ComboBox category = new ComboBox { Name="Category", Width=110, DropDownStyle=ComboBoxStyle.DropDownList };
        private readonly Label count = new Label { AutoSize=true, Anchor=AnchorStyles.Left };
        private sealed class MaterialGrid : SingleCellCopyGrid
        {
            internal Action<DataGridViewCell> PickSwatch;
            internal int Gutter=>Math.Max(20,RowTemplate.Height);
            private DataGridViewCell pressed;

            private DataGridViewCell SwatchAt(MouseEventArgs e)
            {
                if(PickSwatch==null||e.Button!=MouseButtons.Left||ModifierKeys!=Keys.None)return null;
                var hit=HitTest(e.X,e.Y);
                if(hit.Type!=DataGridViewHitTestType.Cell||Columns[hit.ColumnIndex].Name!="Color")return null;
                var bounds=GetCellDisplayRectangle(hit.ColumnIndex,hit.RowIndex,false);
                return e.X<bounds.Left+Gutter?this[hit.ColumnIndex,hit.RowIndex]:null;
            }

            // A swatch is a button. Never start the full-row drag selection for this press.
            protected override void OnMouseDown(MouseEventArgs e)
            {
                var cell=SwatchAt(e);
                if(cell==null){base.OnMouseDown(e);return;}
                if(!EndEdit())return;
                Focus();
                ClearSelection();
                CurrentCell=cell;
                cell.OwningRow.Selected=true;
                pressed=cell;
                Capture=true;
            }

            protected override void OnMouseCaptureChanged(EventArgs e)
            {
                if(!Capture)pressed=null;
                base.OnMouseCaptureChanged(e);
            }

            protected override void OnMouseUp(MouseEventArgs e)
            {
                var cell=pressed;
                if(cell==null){base.OnMouseUp(e);return;}
                pressed=null;
                Capture=false;
                if(cell!=SwatchAt(e))return;
                // Let Windows finish releasing the mouse before entering CAD's modal loop.
                BeginInvoke(new Action(()=>{
                    if(!IsDisposed&&cell.DataGridView==this)PickSwatch(cell);
                }));
            }

        }

        private readonly MaterialGrid grid = new MaterialGrid { Name="Materials" };
        private readonly List<MaterialVariant> rows;
        // Edits replace a record, so undo can share unchanged records between snapshots.
        private readonly Stack<(MaterialVariant[] Rows,string Id,string Field)> history =
            new Stack<(MaterialVariant[],string,string)>();
        private readonly Button undo;
        private bool binding, columnsChanged;
        private readonly bool schedule;
        private string WidthKey=>schedule?ColumnSettings+"\\Schedule":ColumnSettings;
        private MaterialVariant Current => grid.CurrentRow?.Tag as MaterialVariant;
        internal List<MaterialVariant> Result {get;private set;}
        internal string SelectedId {get;private set;}

        internal MaterialManager(IEnumerable<MaterialVariant> data,string id,Func<MaterialVariant[]> import,
            Func<short,short?> pickColor=null)
        {
            rows=data.Select(r=>r.Copy()).ToList();
            schedule=import==null;
            Text=schedule?"物料表 · 编辑数据":"物料管理库";
            StartPosition=FormStartPosition.CenterParent;
            ClientSize=new Size(schedule?1010:1120,476);
            MinimumSize=new Size(836,340);
            ManagerGrid.Configure(grid,true);
            Column("Index","序号",48);
            grid.Columns[0].ReadOnly=true;
            grid.Columns[0].DefaultCellStyle.Alignment=DataGridViewContentAlignment.MiddleCenter;
            grid.Columns[0].ToolTipText="拖动序号调整顺序";
            Column("Type","类型",105,"天然石材","人造石材","铺装砖","混凝土","陶瓷","木材","金属","玻璃","塑胶","涂料","砂石","其他");
            Column("Name","名称",155);
            Column("Color","颜色",schedule?82:108);
            Column("Finish","饰面",105,"火烧面","荔枝面","自然面","光面","哑光面","磨光面","机切面","喷砂面","剁斧面","拉丝面","透水面","防滑面","喷涂","原色");
            Column("Spec","规格",166);
            Column("MethodHint","做法提示",104);
            grid.Columns["MethodHint"].Visible=!schedule;
            Column("Unit","单位",68,"m²","m","m³","mm","块","片","根","个","套","组","kg","t");
            Column("Notes","备注",schedule?241:215);
            ManagerGrid.ColumnWidths(grid,WidthKey,false);
            if(!schedule)SetupColors(pickColor??PickIndexColor);
            grid.ColumnWidthChanged+=(s,e)=>columnsChanged=true;
            grid.CellClick+=(s,e)=>{
                if(e.RowIndex<0 || e.ColumnIndex<=0 || ModifierKeys!=Keys.None ||
                    grid.CurrentCell!=grid[e.ColumnIndex,e.RowIndex] || grid.SelectedRows.Count>1) return;
                if(schedule||grid.Columns[e.ColumnIndex].Name!="Color")EditCurrent();
            };
            grid.EditingControlShowing+=(s,e)=>{
                if(e.Control is ComboBox c)
                {
                    c.DropDownStyle=ComboBoxStyle.DropDown;
                    c.MaxDropDownItems=12;
                    c.TextChanged-=ChoiceTyped;
                    c.TextChanged+=ChoiceTyped;
                }
            };
            grid.CellParsing+=(s,e)=>{
                if(grid.Columns[e.ColumnIndex] is DataGridViewComboBoxColumn column)
                {
                    var value=MaterialVariant.Clean(Convert.ToString(e.Value));
                    IncludeChoice(column,value);
                    e.Value=value;
                    e.ParsingApplied=true;
                }
            };
            grid.CellEndEdit+=(s,e)=>CommitCell(e.RowIndex,e.ColumnIndex);
            InstallDrag();

            var top=new FlowLayoutPanel{Dock=DockStyle.Top,Height=35,Padding=new Padding(3),WrapContents=false};
            top.Controls.Add(new Label{Text="查找",AutoSize=true,Anchor=AnchorStyles.Left});
            top.Controls.Add(search);
            top.Controls.Add(category);
            top.Controls.Add(count);
            top.Controls.Add(new Label{Text="单击编辑，Ctrl 或 Shift 多选，拖动序号排序，Ctrl+Z 撤销",
                AutoSize=true,Anchor=AnchorStyles.Left,Margin=new Padding(16,3,3,3)});
            var footer=new Panel{Dock=DockStyle.Bottom,Height=40,Padding=new Padding(4)};
            var tools=new FlowLayoutPanel{Dock=DockStyle.Fill,WrapContents=false};
            var actions=new FlowLayoutPanel{Dock=DockStyle.Right,Width=175,WrapContents=false};
            footer.Controls.Add(tools);
            footer.Controls.Add(actions);
            Button ButtonFor(Control parent,string key,string title,Action run)
            {
                var button=new Button{Name=key,Text=title,AutoSize=true};
                button.Click+=(s,e)=>{if(grid.EndEdit()) run();};
                parent.Controls.Add(button);
                return button;
            }
            if(!schedule)
            {
                ButtonFor(tools,"Import","图面提取",()=>Import(import));
                ButtonFor(tools,"ImportExcel","导入 Excel",ImportExcel);
                ButtonFor(tools,"ExportExcel","导出 Excel",ExportExcel);
            }
            ButtonFor(tools,"New","新增品种",()=>Add(false));
            ButtonFor(tools,"Copy","复制为新规格",()=>Add(true));
            ButtonFor(tools,"Remove","删除",Remove);
            undo=ButtonFor(tools,"Undo","撤销",Undo);
            undo.Enabled=false;
            AcceptButton=ButtonFor(actions,"Save","确定",Accept);
            var cancel=new Button{Name="Cancel",Text="取消",AutoSize=true,CausesValidation=false,DialogResult=DialogResult.Cancel};
            actions.Controls.Add(cancel);
            CancelButton=cancel;
            var body=new Panel{Dock=DockStyle.Fill,Padding=new Padding(7,0,7,0)};
            body.Controls.Add(grid);
            Controls.Add(body); Controls.Add(top); Controls.Add(footer);
            search.TextChanged+=(s,e)=>Filter();
            category.SelectedIndexChanged+=(s,e)=>Filter();
            category.DropDown+=(s,e)=>UpdateCategories();
            Bind(id);
        }

        private void Column(string key,string title,int width,params string[] choices)
        {
            DataGridViewColumn column;
            if(choices.Length==0) column=new DataGridViewTextBoxColumn();
            else
            {
                var combo=new DataGridViewComboBoxColumn{
                    DisplayStyle=DataGridViewComboBoxDisplayStyle.Nothing,DropDownWidth=Math.Max(125,width)};
                combo.Items.AddRange(choices);
                column=combo;
            }
            column.Name=key; column.HeaderText=title; column.Width=width;
            column.SortMode=DataGridViewColumnSortMode.NotSortable;
            grid.Columns.Add(column);
        }

        private void ChoiceTyped(object sender,EventArgs e)
        {
            if(!binding && grid.IsCurrentCellInEditMode && grid.EditingControl==sender)
                grid.NotifyCurrentCellDirty(true);
        }

        private void IncludeChoice(DataGridViewColumn column,string value)
        {
            if(!(column is DataGridViewComboBoxColumn combo) || combo.Items.Contains(value)) return;
            combo.Items.Add(value);
        }

        private void EditCurrent()
        {
            if(grid.BeginEdit(true) && grid.EditingControl is ComboBox choice)
            {
                choice.Focus();
                choice.DroppedDown=true;
                choice.SelectAll();
            }
        }

        private void UpdateCategories()
        {
            var types=rows.Select(r=>r.Type).Where(t=>!string.IsNullOrWhiteSpace(t)).Distinct().ToArray();
            if(category.Items.Count>0 && category.Items.Cast<string>().Skip(1).SequenceEqual(types)) return;
            var selected=category.SelectedIndex>0?category.Text:null;
            bool wasBinding=binding;
            binding=true;
            category.Items.Clear();
            category.Items.Add("全部分类");
            category.Items.AddRange(types);
            category.SelectedIndex=selected!=null && category.Items.Contains(selected)?category.Items.IndexOf(selected):0;
            binding=wasBinding;
        }

        private void Filter()
        {
            if(!binding && grid.EndEdit()) Bind(Current?.Id);
        }

        private void Bind(string id,string field="Index",bool resetFilter=false)
        {
            binding=true;
            grid.SuspendLayout();
            try
            {
                if(resetFilter) {search.Clear();category.SelectedIndex=0;}
                UpdateCategories();
                var type=category.SelectedIndex>0?category.Text:null;
                grid.Rows.Clear();
                foreach(var row in rows)
                {
                    IncludeChoice(grid.Columns["Type"],row.Type);
                    IncludeChoice(grid.Columns["Finish"],row.Finish);
                    IncludeChoice(grid.Columns["Unit"],row.Unit);
                }
                int selected=-1;
                foreach(var row in rows.Where(r=>r.Matches(type,search.Text.Trim())))
                {
                    int i=grid.Rows.Add(grid.Rows.Count+1,row.Type,row.Name,row.Color,row.Finish,row.Spec,row.MethodHint,row.Unit,row.Notes);
                    grid.Rows[i].Tag=row;
                    if(row.Id==id) selected=i;
                }
                if(grid.Rows.Count>0) grid.CurrentCell=grid.Rows[Math.Max(0,selected)].Cells[field];
                count.Text=grid.Rows.Count+" / "+rows.Count+" 条规格";
            }
            finally { grid.ResumeLayout();binding=false; }
        }

        private void Remember(string id,string field="Index")
        {
            history.Push((rows.ToArray(),id,field));
            undo.Enabled=true;
        }

        private void CommitCell(int index,int column)
        {
            if(binding || index<0 || column<=0 || !(grid.Rows[index].Tag is MaterialVariant old)) return;
            var cells=grid.Rows[index].Cells;
            string Get(string key)=>MaterialVariant.Clean(Convert.ToString(cells[key].Value));
            var updated=new MaterialVariant{Id=old.Id,Type=Get("Type"),Name=Get("Name"),Color=Get("Color"),
                Finish=Get("Finish"),Spec=Get("Spec"),MethodHint=Get("MethodHint"),ColorIndex=old.ColorIndex,
                Unit=Get("Unit"),Notes=Get("Notes")};
            if(old.Family==updated.Family && old.Spec==updated.Spec && old.MethodHint==updated.MethodHint &&
                old.Unit==updated.Unit && old.Notes==updated.Notes) return;
            if(!schedule&&!string.Equals(old.Family,updated.Family,StringComparison.OrdinalIgnoreCase)){
                var family=rows.FirstOrDefault(r=>string.Equals(r.Family,updated.Family,StringComparison.OrdinalIgnoreCase));
                if(family!=null)updated.ColorIndex=family.ColorIndex;
            }
            Remember(old.Id,grid.Columns[column].Name);
            rows[rows.IndexOf(old)]=updated;
            grid.Rows[index].Tag=updated;
            if(old.ColorIndex!=updated.ColorIndex)grid.InvalidateCell(grid.Columns["Color"].Index,index);
        }

        private static short? PickIndexColor(short current)
        {
            var dialog=new Autodesk.AutoCAD.Windows.ColorDialog{IncludeByBlockByLayer=true};
            if(current>0)dialog.Color=Autodesk.AutoCAD.Colors.Color.FromColorIndex(
                Autodesk.AutoCAD.Colors.ColorMethod.ByAci,current);
            dialog.SetDialogTabs(Autodesk.AutoCAD.Windows.ColorDialog.ColorTabs.ACITab);
            if(dialog.ShowDialog()!=DialogResult.OK)return null;
            short index=dialog.Color.ColorIndex;
            return index>0&&index<=255?index:(short)0;
        }

        private void SetupColors(Func<short,short?> pickColor)
        {
            var column=grid.Columns["Color"];
            column.MinimumWidth=72;
            column.ToolTipText="单击色块设置同品种的索引色，单击文字编辑颜色名称";
            column.DefaultCellStyle.Padding=new Padding(grid.Gutter,0,0,0);
            grid.CellPainting+=(s,e)=>{
                if(e.RowIndex<0||e.ColumnIndex!=column.Index||!(grid.Rows[e.RowIndex].Tag is MaterialVariant row))return;
                var g=e.Graphics;
                var area=e.CellBounds;
                var state=g.Save();
                g.SetClip(Rectangle.Intersect(area,e.ClipBounds),System.Drawing.Drawing2D.CombineMode.Intersect);
                var color=MaterialInk.Background(row.ColorIndex);
                if(!color.IsEmpty)e.CellStyle.BackColor=e.CellStyle.SelectionBackColor=color;
                e.Paint(e.ClipBounds,e.PaintParts&~DataGridViewPaintParts.ContentForeground);
                int size=Math.Min(grid.Gutter,area.Height)-8;
                if(size>4){
                    var box=new Rectangle(area.Left+4,area.Top+(area.Height-size)/2,size,size);
                    g.FillRectangle(Brushes.White,box);
                    g.DrawRectangle(Pens.DimGray,box);
                    if(color.IsEmpty)g.DrawLine(Pens.Gray,box.Left+2,box.Bottom-2,box.Right-2,box.Top+2);
                    else using(var fill=new SolidBrush(color))g.FillRectangle(fill,Rectangle.Inflate(box,-2,-2));
                }
                area.X+=grid.Gutter;area.Width=Math.Max(1,area.Width-grid.Gutter-2);
                MaterialInk.Draw(g,Convert.ToString(e.FormattedValue),e.CellStyle.Font,area,color);
                g.Restore(state);
                e.Handled=true;
            };
            grid.CellMouseClick+=(s,e)=>{
                if(e.Button!=MouseButtons.Left||e.RowIndex<0||e.ColumnIndex!=column.Index||ModifierKeys!=Keys.None||
                    grid.CurrentCell!=grid[e.ColumnIndex,e.RowIndex]||grid.SelectedRows.Count>1)return;
                if(e.X>=grid.Gutter)EditCurrent();
            };
            grid.PickSwatch=cell=>{
                if(!(cell.OwningRow.Tag is MaterialVariant row))return;
                var color=pickColor(row.ColorIndex);
                if(color.HasValue)SetFamilyColor(row,color.Value);
            };
            grid.CellToolTipTextNeeded+=(s,e)=>{
                if(e.RowIndex<0||e.ColumnIndex!=column.Index||!(grid.Rows[e.RowIndex].Tag is MaterialVariant row))return;
                e.ToolTipText=(row.ColorIndex==0?"未设索引色":"ACI "+row.ColorIndex)+"  ·  点击方块修改同品种各规格，随层或随块清除底色";
            };
        }

        private void SetFamilyColor(MaterialVariant source,short index)
        {
            // One row in the floating picker represents all specifications in a family.
            var changed=new Dictionary<MaterialVariant,MaterialVariant>();
            string family=source.Family;
            for(int i=0;i<rows.Count;i++){
                var old=rows[i];
                if(old.ColorIndex==index||!string.Equals(old.Family,family,StringComparison.OrdinalIgnoreCase))continue;
                if(changed.Count==0)Remember(source.Id,"Color");
                var copy=old.Copy();
                copy.ColorIndex=index;
                rows[i]=copy;
                changed.Add(old,copy);
            }
            if(changed.Count==0)return;
            foreach(DataGridViewRow visible in grid.Rows){
                if(!(visible.Tag is MaterialVariant row)||!changed.TryGetValue(row,out var updated))continue;
                visible.Tag=updated;
                grid.InvalidateCell(visible.Cells["Color"]);
            }
        }

        private void Undo()
        {
            if(history.Count==0) return;
            var step=history.Pop();
            rows.Clear(); rows.AddRange(step.Rows);
            undo.Enabled=history.Count>0;
            var restored=rows.FirstOrDefault(r=>r.Id==step.Id);
            var type=category.SelectedIndex>0?category.Text:null;
            Bind(step.Id,step.Field,restored!=null && !restored.Matches(type,search.Text.Trim()));
        }

        protected override bool ProcessCmdKey(ref Message msg,Keys keyData)
        {
            if(keyData==(Keys.Control|Keys.Z) && !search.ContainsFocus)
            {
                if(grid.EndEdit()) Undo();
                return true;
            }
            if(keyData==Keys.Delete && grid.ContainsFocus && !grid.IsCurrentCellInEditMode)
            {
                Remove();
                return true;
            }
            return base.ProcessCmdKey(ref msg,keyData);
        }

        private void Add(bool copy)
        {
            var source=Current;
            if(copy && source==null) {Error("请先选择要复制的物料。");return;}
            var m=copy?source.Copy():new MaterialVariant{Type=category.SelectedIndex>0?category.Text:""};
            m.Id=Guid.NewGuid().ToString("N");
            m.Spec="";
            Remember(source?.Id);
            rows.Insert(copy?rows.IndexOf(source)+1:rows.Count,m);
            Bind(m.Id,copy?"Spec":"Type",true);
            grid.Focus();
            EditCurrent();
        }

        private void Remove()
        {
            var selected=grid.SelectedRows.Cast<DataGridViewRow>().Select(r=>(MaterialVariant)r.Tag).ToList();
            if(selected.Count==0) return;
            Remember(selected[0].Id);
            rows.RemoveAll(selected.Contains);
            Bind(null);
        }

        private void ImportExcel()
        {
            using(var dialog=new OpenFileDialog{Title="导入物料库",Filter="Excel 工作簿 (*.xlsx)|*.xlsx",RestoreDirectory=true})
                if(dialog.ShowDialog(this)==DialogResult.OK) Import(()=>MaterialExcel.Read(dialog.FileName));
        }

        private void ExportExcel()
        {
            if(!ValidateRows()) return;
            using(var dialog=new SaveFileDialog{Title="导出全部物料",Filter="Excel 工作簿 (*.xlsx)|*.xlsx",
                DefaultExt="xlsx",FileName="物料管理库.xlsx",RestoreDirectory=true,OverwritePrompt=true})
            {
                if(dialog.ShowDialog(this)!=DialogResult.OK) return;
                try { MaterialExcel.Write(dialog.FileName,rows); }
                catch(Exception ex){ Error("导出失败，"+ex.Message); }
            }
        }

        private void Import(Func<MaterialVariant[]> import)
        {
            try
            {
                var keys=new HashSet<string>(rows.Select(r=>r.Key),StringComparer.OrdinalIgnoreCase);
                var ids=new HashSet<string>(rows.Select(r=>r.Id));
                var incoming=import();
                var colors=incoming.Where(r=>r.ColorIndex>0).GroupBy(r=>r.Family,StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(g=>g.Key,g=>g.First().ColorIndex,StringComparer.OrdinalIgnoreCase);
                foreach(var r in rows.Where(r=>r.ColorIndex>0))colors[r.Family]=r.ColorIndex;
                var added=incoming.Where(m=>ids.Add(m.Id) && keys.Add(m.Key)).ToList();
                var fill=rows.Where(r=>r.ColorIndex==0&&colors.ContainsKey(r.Family)).ToList();
                if(added.Count>0||fill.Count>0)
                {
                    Remember(Current?.Id);
                    foreach(var r in fill){
                        var updated=r.Copy();
                        updated.ColorIndex=colors[r.Family];
                        rows[rows.IndexOf(r)]=updated;
                    }
                    foreach(var r in added)if(colors.TryGetValue(r.Family,out var aci))r.ColorIndex=aci;
                    rows.AddRange(added);
                    Bind((added.Count>0?added[0]:fill[0]).Id,"Name",true);
                }
                Error("已添加 "+added.Count+" 条新规格，补齐 "+fill.Count+" 条索引色，跳过 "+(incoming.Length-added.Count)+" 条重复记录。");
            }
            catch(Exception ex) { Error(ex.Message); }
        }

        private void InstallDrag()
        {
            Point down=Point.Empty;
            grid.AllowDrop=true;
            grid.MouseDown+=(s,e)=>{
                var hit=grid.HitTest(e.X,e.Y);
                down=e.Button==MouseButtons.Left && hit.ColumnIndex==0 && hit.RowIndex>=0?e.Location:Point.Empty;
            };
            grid.MouseMove+=(s,e)=>{
                if(down.IsEmpty || e.Button!=MouseButtons.Left ||
                   Math.Abs(e.Y-down.Y)<SystemInformation.DragSize.Height || !grid.EndEdit()) return;
                down=Point.Empty;
                var moving=grid.SelectedRows.Cast<DataGridViewRow>().OrderBy(r=>r.Index)
                    .Select(r=>(MaterialVariant)r.Tag).ToList();
                if(moving.Count>0) grid.DoDragDrop(moving,DragDropEffects.Move);
            };
            grid.DragOver+=(s,e)=>{if(e.Data.GetDataPresent(typeof(List<MaterialVariant>))) e.Effect=DragDropEffects.Move;};
            grid.DragDrop+=(s,e)=>{
                if(!(e.Data.GetData(typeof(List<MaterialVariant>)) is List<MaterialVariant> moving)) return;
                var p=grid.PointToClient(new Point(e.X,e.Y));
                MoveRows(moving,grid.HitTest(p.X,p.Y).RowIndex);
            };
        }

        private void MoveRows(List<MaterialVariant> moving,int index)
        {
            var visible=grid.Rows.Cast<DataGridViewRow>().Select(r=>(MaterialVariant)r.Tag).ToList();
            if(moving.Count==0 || moving.Any(m=>!visible.Contains(m)) || (index>=0 && moving.Contains(visible[index]))) return;
            Remember(moving[0].Id);
            var slots=new HashSet<MaterialVariant>(visible);
            visible.RemoveAll(moving.Contains);
            visible.InsertRange(index<0?visible.Count:Math.Min(index,visible.Count),moving);
            int next=0;
            for(int i=0;i<rows.Count;i++) if(slots.Contains(rows[i])) rows[i]=visible[next++];
            Bind(moving[0].Id);
            foreach(DataGridViewRow row in grid.Rows) row.Selected=moving.Contains((MaterialVariant)row.Tag);
        }

        private void Error(string text)=>MessageBox.Show(this,text,Text,MessageBoxButtons.OK,MessageBoxIcon.Information);

        private bool ValidateRows()
        {
            if(rows.Count==0 && schedule) {Error("物料表至少保留一行。");return false;}
            var keys=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for(int i=0;i<rows.Count;i++)
            {
                var row=rows[i];
                var error=MaterialBook.Check(row,keys);
                if(error==null) continue;
                Bind(row.Id,row.Type==""?"Type":row.Name==""?"Name":"Spec",true);
                Error("第 "+(i+1)+" 行，"+error);return false;
            }
            return true;
        }

        private void Accept()
        {
            if(!ValidateRows()) return;
            Result=rows; SelectedId=Current?.Id;
            DialogResult=DialogResult.OK;
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            if(columnsChanged) ManagerGrid.ColumnWidths(grid,WidthKey,true);
            base.OnFormClosed(e);
        }
    }
}
