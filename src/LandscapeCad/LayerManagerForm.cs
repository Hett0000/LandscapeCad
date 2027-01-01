using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using Autodesk.AutoCAD.DatabaseServices;

namespace CadPlugins.LandscapeCad
{
    internal sealed class LayerManagerForm:Form
    {
        private readonly LayerProfiles data;
        private readonly LayerTemplate defaults;
        private readonly Dictionary<string,LayerBinding> layers;
        private readonly string[] patterns;
        private readonly ListBox list=new ListBox{Dock=DockStyle.Fill,IntegralHeight=false};
        private readonly DataGridView grid=new DataGridView();
        private LayerTemplate Current=>data.Templates[list.SelectedIndex];
        internal LayerManagerForm(LayerProfiles profiles,LayerTemplate defaults,LayerBinding[] available,string[] patterns)
        {
            data=profiles;this.defaults=defaults;this.patterns=patterns;
            layers=available.ToDictionary(r=>r.Target,StringComparer.OrdinalIgnoreCase);
            Text="图层管理  ·  当前图纸";
            ClientSize=new Size(948,564);
            MinimumSize=new Size(844,390);
            StartPosition=FormStartPosition.CenterParent;
            Padding=new Padding(8);
            var templates=new GroupBox{Text="图层模板",Dock=DockStyle.Left,Width=166,Padding=new Padding(6)};
            var mappings=new GroupBox{Text="图层对应关系",Dock=DockStyle.Fill,Padding=new Padding(7)};
            var left=new FlowLayoutPanel{Dock=DockStyle.Bottom,Height=60};
            var bottom=new FlowLayoutPanel{Dock=DockStyle.Bottom,Height=34,FlowDirection=System.Windows.Forms.FlowDirection.RightToLeft};
            var hint=new Label{Dock=DockStyle.Bottom,Height=26,TextAlign=ContentAlignment.MiddleLeft,
                Text="双击修改对应图层。应用后仅影响后续绘制，已有图元不会迁层。"};
            templates.Controls.Add(list);templates.Controls.Add(left);
            mappings.Controls.Add(grid);mappings.Controls.Add(hint);mappings.Controls.Add(bottom);
            Controls.Add(mappings);Controls.Add(templates);
            ManagerGrid.Configure(grid,false);
            grid.ReadOnly=true;
            grid.AlternatingRowsDefaultCellStyle.BackColor=Color.FromArgb(255,252,224);
            int i=0;
            var widths=new[]{44,145,185,98,106,65,90};
            foreach(var title in new[]{"序号","插件用途","对应 CAD 图层","颜色","线型","线宽","状态"})
            {
                var col=new DataGridViewTextBoxColumn{HeaderText=title,Name=title,Width=widths[i++],
                    SortMode=DataGridViewColumnSortMode.NotSortable};
                if(i==3){col.AutoSizeMode=DataGridViewAutoSizeColumnMode.Fill;col.MinimumWidth=138;}
                grid.Columns.Add(col);
            }
            grid.Columns[3].DefaultCellStyle.Padding=new Padding(21,0,0,0);
            grid.CellPainting+=(s,e)=>{
                if(e.RowIndex<0 || e.ColumnIndex!=3) return;
                e.Paint(e.ClipBounds,DataGridViewPaintParts.All);
                var value=(LayerBinding)grid.Rows[e.RowIndex].Tag;
                var rect=new Rectangle(e.CellBounds.X+5,e.CellBounds.Y+(e.CellBounds.Height-13)/2,13,13);
                using(var brush=new SolidBrush(Swatch(value.Color))) e.Graphics.FillRectangle(brush,rect);
                e.Graphics.DrawRectangle(Pens.Gray,rect);
                e.Handled=true;
            };
            grid.CellDoubleClick+=(s,e)=>{if(e.RowIndex>=0) Edit();};
            list.SelectedIndexChanged+=(s,e)=>{if(list.SelectedIndex>=0) ShowProfile();};
            Button Add(Control parent,string title,Action run,int width=72)
            {
                var b=new Button{Text=title,Width=width,Height=25,Margin=new Padding(2,3,2,1)};
                b.Click+=(s,e)=>{try{run();}catch(Exception ex){Error(ex.Message);}};
                parent.Controls.Add(b);return b;
            }
            Add(left,"新增",()=>Rename(true),46);
            Add(left,"改名",()=>Rename(false),46);
            Add(left,"删除",()=>{
                if(data.Templates.Count==1){Error("至少保留一个模板。");return;}
                if(MessageBox.Show(this,"删除模板「"+Current.Name+"」？",Text,MessageBoxButtons.YesNo)!=DialogResult.Yes) return;
                var index=list.SelectedIndex;data.Templates.RemoveAt(index);Bind(Math.Max(0,index-1));
            },46);
            Add(left,"导入",()=>Transfer(true));
            Add(left,"导出",()=>Transfer(false));
            CancelButton=Add(bottom,"关闭",()=>DialogResult=DialogResult.Cancel);
            AcceptButton=Add(bottom,"应用当前模板",Apply,104);
            Add(bottom,"图层修改",Edit,86);
            Add(bottom,"恢复默认图层",()=>{
                if(MessageBox.Show(this,"将所选模板的全部用途恢复为默认图层？",Text,MessageBoxButtons.YesNo)!=DialogResult.Yes) return;
                Current.Rows=defaults.Copy("").Rows;ShowProfile();
            },106);
            Bind(data.Active);
        }

        internal void Error(string text)=>MessageBox.Show(this,text,Text,MessageBoxButtons.OK,MessageBoxIcon.Information);

        private void Bind(int index)
        {
            list.Items.Clear();
            foreach(var p in data.Templates) list.Items.Add(p.Name);
            list.SelectedIndex=index;
        }
        private void Rename(bool create)
        {
            var name=Microsoft.VisualBasic.Interaction.InputBox("模板名称",create?"复制为新模板":"修改模板名称",
                create?Current.Name+" 副本":Current.Name).Trim();
            if(name=="") return;
            if(data.Templates.Any(p=>(create || p!=Current) && p.Name.Equals(name,StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("已有同名模板。");
            if(create) data.Templates.Add(Current.Copy(name));else Current.Name=name;
            Bind(create?data.Templates.Count-1:list.SelectedIndex);
        }

        private void Transfer(bool import)
        {
            using(FileDialog dialog=import?(FileDialog)new OpenFileDialog():new SaveFileDialog{FileName=Current.Name+".json"})
            {
                dialog.Filter="图层模板 (*.json)|*.json";dialog.RestoreDirectory=true;
                if(dialog.ShowDialog(this)!=DialogResult.OK) return;
                var json=new ProjectJson();
                if(!import){ File.WriteAllText(dialog.FileName,json.Serialize(Current));return; }
                var template=json.Deserialize<LayerTemplate>(File.ReadAllText(dialog.FileName));
                LayerMapping.Upgrade(template,defaults);
                if(template?.Rows==null || !template.Rows.Select(r=>r.Role).SequenceEqual(defaults.Rows.Select(r=>r.Role)) ||
                    template.Rows.Any(r=>string.IsNullOrWhiteSpace(r.Target) || string.IsNullOrWhiteSpace(r.Pattern)))
                    throw new InvalidDataException("模板缺少图层用途或图层名称。");
                template.Name=Path.GetFileNameWithoutExtension(dialog.FileName);
                while(data.Templates.Any(p=>p.Name==template.Name)) template.Name+=" 副本";
                data.Templates.Add(template);
                Bind(data.Templates.Count-1);
            }
        }
        private static Color Swatch(int value)
        {
            using(var color=new PointScheduleData{TextColor=value}.CreateColor()) return color.ColorValue;
        }
        private static string Ink(int value)=>value<0?"ACI "+(-100-value):"#"+value.ToString("X6");
        private static string Weight(int value)=>value<0?"默认":(value/100.0).ToString("0.00");
        private void ShowProfile()
        {
            grid.Rows.Clear();
            foreach(var r in Current.Rows)
            {
                var existing=layers.TryGetValue(r.Target,out var layer);
                if(existing && !r.EditStyle) CopyStyle(layer,r);
                var status=existing?r.EditStyle && !r.SameStyle(layer)?"修改属性":"已存在":"新建";
                if(r.Role==LayerMapping.Edge) status="不打印";
                int index=grid.Rows.Add(grid.Rows.Count+1,r.Role,r.Target,Ink(r.Color),r.Pattern,Weight(r.Weight),status);
                grid.Rows[index].Tag=r;
            }
        }
        private static void CopyStyle(LayerBinding source,LayerBinding dest)
        {
            dest.Color=source.Color;dest.Weight=source.Weight;dest.Pattern=source.Pattern;
        }
        private void Apply()
        {
            var changes=Current.Rows.Where(r=>r.EditStyle && layers.TryGetValue(r.Target,out var old) && !r.SameStyle(old))
                .Select(r=>r.Target).Distinct().ToArray();
            if(changes.Length>0 && MessageBox.Show(this,"将修改下列已有 CAD 图层的属性，随层显示的图元也会改变。\n"+
                string.Join("、",changes)+"\n继续应用？",Text,MessageBoxButtons.OKCancel)!=DialogResult.OK) return;
            data.Active=list.SelectedIndex;
            DialogResult=DialogResult.OK;
        }

        private void Edit()
        {
            if(grid.CurrentRow==null) return;
            int index=grid.CurrentRow.Index;
            var source=Current.Rows[index];
            var draft=source.Copy();
            bool edge=source.Role==LayerMapping.Edge;
            using(var form=new Form{Text="图层修改  ·  "+source.Role,ClientSize=new Size(354,238),
                StartPosition=FormStartPosition.CenterParent,FormBorderStyle=FormBorderStyle.FixedDialog,MaximizeBox=false,MinimizeBox=false})
            {
                var target=new ComboBox{DropDownStyle=ComboBoxStyle.DropDown,MaxDropDownItems=14,
                    AutoCompleteMode=AutoCompleteMode.SuggestAppend,AutoCompleteSource=AutoCompleteSource.ListItems};
                target.Items.AddRange(layers.Keys.Concat(Current.Rows.Select(r=>r.Target)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray());
                target.Text=source.Target;
                var pattern=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList,Enabled=!edge};
                pattern.Items.AddRange(patterns.Concat(edge?new[]{PavingModule.EdgeType}:Array.Empty<string>()).Distinct().ToArray());
                var weights=Enum.GetValues(typeof(LineWeight)).Cast<LineWeight>().Select(v=>(int)v)
                    .Where(v=>v>=0 || v==-3).OrderBy(v=>v).ToArray();
                var weight=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList,Enabled=!edge};
                weight.Items.AddRange(weights.Select(Weight).ToArray());
                var color=new Button{Enabled=!edge,TextAlign=ContentAlignment.MiddleCenter};
                var info=new Label{Bounds=new Rectangle(14,148,330,42)};
                void Field(string title,Control control,int y)
                {
                    form.Controls.Add(new Label{Text=title,Bounds=new Rectangle(14,y+4,74,22)});
                    control.Bounds=new Rectangle(92,y,246,25);
                    form.Controls.Add(control);
                }
                Field("CAD 图层",target,16);Field("颜色",color,48);Field("线型",pattern,80);Field("线宽 mm",weight,112);
                color.Paint+=(s,e)=>{using(var b=new SolidBrush(Swatch(draft.Color)))e.Graphics.FillRectangle(b,10,5,15,15);};
                void Render()
                {
                    color.Text=Ink(draft.Color);color.Invalidate();
                    pattern.SelectedItem=draft.Pattern;
                    weight.SelectedIndex=Array.IndexOf(weights,draft.Weight);
                    info.Text=edge?"仅可使用独立的不打印图层。边界样式在绘图设置中修改。":
                        layers.ContainsKey(target.Text.Trim())?"已匹配图层。修改其属性会影响同层图元。":"输入新名称，应用时创建图层。";
                }
                target.TextChanged+=(s,e)=>{
                    if(layers.TryGetValue(target.Text.Trim(),out var found)) CopyStyle(found,draft);
                    else CopyStyle(defaults.Rows[index],draft);
                    Render();
                };
                color.Click+=(s,e)=>{
                    var dialog=new Autodesk.AutoCAD.Windows.ColorDialog{IncludeByBlockByLayer=false,
                        Color=new PointScheduleData{TextColor=draft.Color}.CreateColor()};
                    if(dialog.ShowDialog()!=DialogResult.OK) return;
                    draft.Color=PointScheduleData.ColorValue(dialog.Color);
                    color.Text=Ink(draft.Color);color.Invalidate();
                };
                var ok=new Button{Text="确定",Bounds=new Rectangle(182,197,74,27),DialogResult=DialogResult.OK};
                var cancel=new Button{Text="取消",Bounds=new Rectangle(264,197,74,27),DialogResult=DialogResult.Cancel};
                form.Controls.AddRange(new Control[]{info,ok,cancel});
                form.AcceptButton=ok;form.CancelButton=cancel;
                Render();
                if(form.ShowDialog(this)!=DialogResult.OK) return;
                draft.Target=target.Text.Trim();
                if(draft.Target=="") throw new InvalidOperationException("请输入图层名称。");
                if(!edge)
                {
                    if(pattern.SelectedIndex<0 || weight.SelectedIndex<0) throw new InvalidOperationException("请选择线型和线宽。");
                    draft.Pattern=pattern.Text;draft.Weight=weights[weight.SelectedIndex];
                    draft.EditStyle=!layers.TryGetValue(draft.Target,out var old) || !draft.SameStyle(old);
                }
                Current.Rows[index]=draft;
                foreach(var other in Current.Rows.Where(r=>r.Target.Equals(draft.Target,StringComparison.OrdinalIgnoreCase)))
                {CopyStyle(draft,other);other.EditStyle=draft.EditStyle;}
                ShowProfile();grid.CurrentCell=grid[2,index];
            }
        }
    }
}
