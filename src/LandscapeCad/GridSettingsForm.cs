using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using Autodesk.AutoCAD.DatabaseServices;

namespace CadPlugins.LandscapeCad
{
    internal sealed class GridSettingsForm:Form
    {
        private readonly DataGridView grid=new DataGridView{
            Dock=DockStyle.Fill,RowHeadersVisible=false,ColumnHeadersVisible=false,AllowUserToAddRows=false,
            AllowUserToDeleteRows=false,AllowUserToResizeRows=false,AllowUserToResizeColumns=false,
            MultiSelect=false,SelectionMode=DataGridViewSelectionMode.CellSelect,EditMode=DataGridViewEditMode.EditOnEnter,
            BackgroundColor=SystemColors.Window,GridColor=Color.FromArgb(210,210,210),BorderStyle=BorderStyle.FixedSingle,
            AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.Fill,ScrollBars=ScrollBars.Vertical
        };
        private readonly Label help=new Label{Dock=DockStyle.Bottom,Height=50,Padding=new Padding(6),BorderStyle=BorderStyle.FixedSingle};
        private readonly List<Action> save=new List<Action>();
        private readonly Dictionary<int,int> colors=new Dictionary<int,int>();
        private readonly HashSet<int> headers=new HashSet<int>();

        internal GridSettingsForm(Database db,Transaction tx,GridData data)
        {
            Text="方格网修改";Font=new System.Drawing.Font("Microsoft YaHei UI",9);
            AutoScaleMode=AutoScaleMode.Dpi;StartPosition=FormStartPosition.CenterParent;
            MinimizeBox=MaximizeBox=ShowInTaskbar=false;
            ClientSize=new Size(312,Math.Min(650,Screen.FromPoint(Cursor.Position).WorkingArea.Height-70));MinimumSize=new Size(310,386);
            Padding=new Padding(10);BackColor=SystemColors.Control;
            var footer=new FlowLayoutPanel{Dock=DockStyle.Bottom,Height=36,FlowDirection=System.Windows.Forms.FlowDirection.RightToLeft};
            var cancel=new Button{Text="取消",DialogResult=DialogResult.Cancel,Size=new Size(76,27),Margin=new Padding(6,9,0,0)};
            var ok=new Button{Text="确定",Size=cancel.Size,Margin=cancel.Margin};
            footer.Controls.AddRange(new Control[]{cancel,ok});
            CancelButton=cancel;AcceptButton=ok;
            Controls.Add(grid);Controls.Add(help);Controls.Add(footer);
            grid.RowTemplate.Height=20;
            grid.Columns.Add(new DataGridViewTextBoxColumn{ReadOnly=true,FillWeight=45});
            grid.Columns.Add(new DataGridViewTextBoxColumn{FillWeight=55});
            grid.DefaultCellStyle.SelectionBackColor=Color.FromArgb(207,227,245);
            grid.DefaultCellStyle.SelectionForeColor=Color.Black;

            var swatches=((LayerTable)tx.GetObject(db.LayerTableId,OpenMode.ForRead)).Cast<ObjectId>()
                .Select(id=>(LayerTableRecord)tx.GetObject(id,OpenMode.ForRead))
                .Where(l=>!l.IsDependent&&!l.IsLocked&&!l.IsFrozen&&!l.IsOff)
                .ToDictionary(l=>l.Name,l=>{using(var c=l.Color)return c.ColorValue;},StringComparer.OrdinalIgnoreCase);
            var layers=swatches.Keys
                .Concat(new[]{data.Minor.Layer,data.Major.Layer,data.Labels.Layer,LayerMapping.Name(db,tx,GridDrawing.Minor),
                    LayerMapping.Name(db,tx,GridDrawing.Major),LayerMapping.Name(db,tx,GridDrawing.Labels)})
                .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(s=>s).ToArray();
            var types=((LinetypeTable)tx.GetObject(db.LinetypeTableId,OpenMode.ForRead)).Cast<ObjectId>()
                .Select(id=>(LinetypeTableRecord)tx.GetObject(id,OpenMode.ForRead))
                .Where(t=>!t.IsDependent).Select(t=>t.Name).Concat(new[]{"ByLayer","DASHED"})
                .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(s=>s).ToArray();
            var weights=Enum.GetValues(typeof(LineWeight)).Cast<LineWeight>().OrderBy(w=>(int)w).ToArray();
            string Weight(LineWeight w)=>(int)w>=0?((int)w/100.0).ToString("0.00")+" mm":w==LineWeight.ByLayer?"ByLayer":w==LineWeight.ByBlock?"ByBlock":"默认";

            var colorLayers=new Dictionary<int,DataGridViewCell>();
            void Pen(GridPen pen){
                Choice("图层",pen.Layer,layers,v=>pen.Layer=v,"选择图层管理中指定的图层或当前图纸中的可用图层。");
                var cell=Field("颜色",Ink(pen.Color),"单击色块打开 CAD 颜色选择器。");
                cell.ReadOnly=true;cell.Style.Padding=new Padding(24,0,0,0);
                colors.Add(cell.RowIndex,pen.Color);
                colorLayers.Add(cell.RowIndex,grid.Rows[cell.RowIndex-1].Cells[1]);
                save.Add(()=>pen.Color=colors[cell.RowIndex]);
                if(pen==data.Labels)return;
                Choice("线型",pen.Pattern,types,v=>pen.Pattern=v,"可选用当前图纸线型。DASHED 为虚线，ByLayer 随图层。");
                Number("分段长度",pen.Pitch,v=>pen.Pitch=v,"出图时一组线型的长度，单位为毫米。连续线不分段。");
                Choice("线宽",Weight((LineWeight)pen.Weight),weights.Select(Weight).ToArray(),
                    v=>pen.Weight=(int)weights.First(w=>Weight(w)==v),"设置线宽，ByLayer 随图层。");
            }
            Header("方格");Pen(data.Minor);
            var minor=Number("方格间距 (mm)",data.MinorMm,v=>data.MinorMm=v,"相邻方格线的实际间距，单位为毫米。");
            Header("网格");Pen(data.Major);
            var major=Number("网格间距 (mm)",data.MajorMm,v=>data.MajorMm=v,"主网格线的实际间距，单位为毫米。坐标从指定原点起算，单位为米。");
            Header("标注");Pen(data.Labels);
            Prefix("横向坐标前缀",data.XPrefix,v=>data.XPrefix=v);
            Prefix("竖向坐标前缀",data.YPrefix,v=>data.YPrefix=v);
            Prefix("横向坐标后缀",data.XSuffix,v=>data.XSuffix=v);
            Prefix("竖向坐标后缀",data.YSuffix,v=>data.YSuffix=v);
            Toggle("竖向网格垂直文字",data.VerticalPerpendicular,v=>data.VerticalPerpendicular=v,"竖向网格线的坐标文字与线垂直。");
            Toggle("横向网格垂直文字",data.HorizontalPerpendicular,v=>data.HorizontalPerpendicular=v,"横向网格线的坐标文字与线垂直。");
            Toggle("上文字",data.Top,v=>data.Top=v,"在上侧显示横向坐标。");
            Toggle("下文字",data.Bottom,v=>data.Bottom=v,"在下侧显示横向坐标。");
            Toggle("左文字",data.Left,v=>data.Left=v,"在左侧显示竖向坐标。");
            Toggle("右文字",data.Right,v=>data.Right=v,"在右侧显示竖向坐标。");

            grid.CurrentCellChanged+=(s,e)=>help.Text=grid.CurrentRow?.Tag as string;
            grid.CellValueChanged+=(s,e)=>{
                if(colorLayers.ContainsKey(e.RowIndex+1))grid.InvalidateCell(1,e.RowIndex+1);
            };
            grid.CellClick+=(s,e)=>{
                int i=e.RowIndex;
                if(i<0)return;
                if(headers.Contains(i)){
                    var row=grid.Rows[i];
                    bool expand=row.Cells[0].Value.ToString().StartsWith("＋");
                    row.Cells[0].Value=(expand?"− ":"＋ ")+row.Cells[0].Value.ToString().Substring(2);
                    for(int j=i+1;j<grid.Rows.Count&&!headers.Contains(j);j++)grid.Rows[j].Visible=expand;
                }else if(e.ColumnIndex==1 && colors.TryGetValue(i,out int value)){
                    using(var current=new PointScheduleData{TextColor=value}.CreateColor()){
                        var dialog=new Autodesk.AutoCAD.Windows.ColorDialog{IncludeByBlockByLayer=true,Color=current};
                        if(dialog.ShowDialog()==DialogResult.OK){
                            colors[i]=PointScheduleData.ColorValue(dialog.Color);
                            grid.Rows[i].Cells[1].Value=Ink(colors[i]);
                        }
                    }
                }else if(e.ColumnIndex==1 && grid.Rows[i].Cells[1] is DataGridViewComboBoxCell){
                    grid.BeginEdit(true);
                    if(grid.EditingControl is ComboBox combo)combo.DroppedDown=true;
                }
            };
            grid.CellPainting+=(s,e)=>{
                if(e.ColumnIndex!=1||!colors.TryGetValue(e.RowIndex,out int value))return;
                e.Paint(e.CellBounds,DataGridViewPaintParts.All);
                int side=e.CellBounds.Height-8;
                var box=new Rectangle(e.CellBounds.X+4,e.CellBounds.Y+3,side,side);
                string name=Convert.ToString(colorLayers[e.RowIndex].Value);
                if(!swatches.TryGetValue(name,out var swatch))
                    swatch=name==data.Minor.Layer?Color.Gray:Color.White;
                using(var ink=new PointScheduleData{TextColor=value}.CreateColor())
                using(var brush=new SolidBrush(value==-1?swatch:value==-2?Color.White:ink.ColorValue))
                    e.Graphics.FillRectangle(brush,box);
                e.Graphics.DrawRectangle(Pens.DimGray,box);e.Handled=true;
            };
            ok.Click+=(s,e)=>{
                if(!grid.EndEdit())return;
                try{
                    foreach(var cell in numbers)Value(cell);
                    if(Value(minor)>Value(major))throw new InvalidOperationException("方格间距不能大于网格间距。");
                    foreach(var action in save)action();
                    DialogResult=DialogResult.OK;
                }catch(InvalidOperationException ex){MessageBox.Show(this,ex.Message,Text,MessageBoxButtons.OK,MessageBoxIcon.Warning);}
            };
            Shown+=(s,e)=>{
                grid.CurrentCell=grid.Rows[1].Cells[1];
                help.Text=grid.CurrentRow?.Tag as string;
            };
        }

        private static string Ink(int color)=>color==-1?"ByLayer":color==-2?"ByBlock":
            color<0?(-100-color).ToString():"#"+color.ToString("X6");
        private void Header(string name){
            int i=grid.Rows.Add("− "+name,"");
            headers.Add(i);
            var row=grid.Rows[i];
            row.ReadOnly=true;
            row.DefaultCellStyle.BackColor=row.DefaultCellStyle.SelectionBackColor=Color.FromArgb(205,205,205);
            row.DefaultCellStyle.ForeColor=Color.FromArgb(42,64,83);
            row.Tag="单击展开或收起"+name+"设置。";
        }
        private DataGridViewCell Field(string key,string text,string hint){
            var row=grid.Rows[grid.Rows.Add(key,text)];
            row.Tag=hint;row.Cells[0].Style.Padding=new Padding(8,0,0,0);
            return row.Cells[1];
        }
        private void Choice(string key,string current,string[] options,Action<string> set,string hint){
            var row=Field(key,null,hint).OwningRow;
            var combo=new DataGridViewComboBoxCell{DisplayStyle=DataGridViewComboBoxDisplayStyle.Nothing,FlatStyle=FlatStyle.Flat};
            combo.Items.AddRange(options);
            row.Cells[1]=combo;
            combo.Value=options.FirstOrDefault(s=>s.Equals(current,StringComparison.OrdinalIgnoreCase))??options[0];
            save.Add(()=>set((string)combo.Value));
        }
        private static double Value(DataGridViewCell cell){
            if(!double.TryParse(Convert.ToString(cell.Value),out double value)||!(value>0)||double.IsInfinity(value))
                throw new InvalidOperationException(cell.OwningRow.Cells[0].Value+" 需要填写正数。");
            return value;
        }
        private readonly List<DataGridViewCell> numbers=new List<DataGridViewCell>();
        private DataGridViewCell Number(string name,double number,Action<double> set,string hint){
            var cell=Field(name,number.ToString("G15"),hint);
            numbers.Add(cell);
            save.Add(()=>set(Value(cell)));return cell;
        }
        private void Prefix(string name,string value,Action<string> set){
            var cell=Field(name,value??"","可输入坐标前缀或后缀，例如 X=、Y= 或 m。");
            save.Add(()=>set(Convert.ToString(cell.Value)));
        }
        private void Toggle(string name,bool value,Action<bool> set,string hint)=>
            Choice(name,value?"是":"否",new[]{"是","否"},s=>set(s=="是"),hint);
    }
}
