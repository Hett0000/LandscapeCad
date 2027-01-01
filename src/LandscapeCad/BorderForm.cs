using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace CadPlugins.LandscapeCad
{
    internal sealed class BorderForm : Form
    {
        private readonly BorderDesign design;
        private readonly BindingList<BorderCourse> rows;
        private readonly GroundPatterns patterns;
        private readonly DataGridView grid=new DataGridView();
        private readonly Panel preview=new Panel {BackColor=Color.FromArgb(19,26,32)};
        private readonly GroupBox parameters=new GroupBox();
        private readonly ToolTip tips=new ToolTip();
        private readonly Button[] corners=new Button[4];
        private readonly RadioButton[] aligns,positions;
        private readonly ComboBox fillLayer,lineLayer;
        private static readonly string[] CornerNames={"切角","压边","整砖","转角"};
        private readonly Color accent=Color.FromArgb(13,103,96);
        private Point press;
        private int drag=-1;
        internal string Request;
        internal BorderCourse Target;
        internal BorderForm(BorderDesign data,GroundPatterns library,string[] layers,bool edit)
        {
            design=data; patterns=library;
            Text=edit ? "波打线 · 编辑" : "波打线";
            Font=new Font("Microsoft YaHei UI",9);
            BackColor=Color.FromArgb(246,248,249);
            ForeColor=Color.FromArgb(30,46,56);
            StartPosition=FormStartPosition.CenterParent;
            ShowInTaskbar=MinimizeBox=false;
            ClientSize=edit?new Size(956,498):new Size(820,426);
            MinimumSize=Size;
            int left=edit?208:158;
            preview.Bounds=new Rectangle(10,12,left-20,372);
            preview.Height=ClientSize.Height-54;
            preview.Anchor=AnchorStyles.Top|AnchorStyles.Left|AnchorStyles.Bottom;
            preview.Paint+=PaintPreview;
            Controls.Add(preview);
            var align=Group("对齐设置",left,6,260,52);
            aligns=Radios(align,new[]{"无","中间","自定义"},data.Alignment,64);
            var pick=ButtonAt(align,"⌖",223,18,28,25);
            pick.Font=new Font("Segoe UI Symbol",12);
            tips.SetToolTip(pick,"图面指定对齐点");
            pick.Click+=(s,e)=>{aligns[2].Checked=true;Ask("Anchor");};
            var pos=Group("基线位置",left+268,6,ClientSize.Width-left-278,52);
            positions=Radios(pos,new[]{"中间","左 (外) 边","右 (内) 边","图面指定"},data.Position,91);
            positions[3].Enabled=!edit;
            tips.SetToolTip(preview,"对缝以最靠近基线的一道为准。直线垂直对齐，圆弧沿半径对齐。");
            var turn=Group("拐角类型",left,61,260,78);
            for(int i=0;i<4;i++)
            {
                int k=i;
                var b=corners[k]=ButtonAt(turn,"",9+61*k,19,58,52);
                b.Paint+=(s,e)=>CornerIcon(e.Graphics,k);
                b.Click+=(s,e)=>{grid.EndEdit();if(Current!=null) {Current.Corner=CornerNames[k]; grid.Refresh();RefreshSample();}};
                tips.SetToolTip(b,CornerNames[k]+"，应用到当前行");
                b.AccessibleName=CornerNames[k];
            }
            var layer=Group("图层设置",left+268,61,ClientSize.Width-left-278,78);
            string[] choices=new[]{PavingForm.DefaultLayer,BorderGeometry.DefaultLine}.Concat(layers).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            ComboBox Layer(string title,string value,int y)
            {
                layer.Controls.Add(new Label{Text=title,Location=new Point(9,y+4),AutoSize=true});
                var box=LegendManager.Choice(choices);
                box.Bounds=new Rectangle(77,y,layer.Width-87,25);
                box.Anchor=AnchorStyles.Left|AnchorStyles.Top|AnchorStyles.Right;
                box.SelectedItem=value;
                if(box.SelectedIndex<0) box.SelectedIndex=title=="填充图层"?0:1;
                layer.Controls.Add(box);return box;
            }
            fillLayer=Layer("填充图层",design.FillLayer,18);
            lineLayer=Layer("边线图层",design.LineLayer,46);
            parameters.Bounds=new Rectangle(left,144,ClientSize.Width-left-10,ClientSize.Height-186);
            parameters.Anchor=AnchorStyles.Top|AnchorStyles.Bottom|AnchorStyles.Left|AnchorStyles.Right;
            Controls.Add(parameters);
            rows=new BindingList<BorderCourse>(design.Rows);
            grid.Bounds=new Rectangle(7,21,parameters.Width-14,parameters.Height-57);
            grid.Anchor=parameters.Anchor;
            grid.BackgroundColor=Color.White;
            grid.BorderStyle=BorderStyle.FixedSingle;
            grid.GridColor=Color.FromArgb(211,219,222);
            grid.AllowUserToAddRows=grid.AllowUserToDeleteRows=grid.AllowUserToResizeRows=grid.AutoGenerateColumns=false;
            grid.SelectionMode=DataGridViewSelectionMode.FullRowSelect;
            grid.MultiSelect=false;
            grid.RowHeadersWidth=32;
            grid.RowTemplate.Height=25;
            grid.ColumnHeadersHeight=27;
            grid.AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.Fill;
            grid.DefaultCellStyle.SelectionBackColor=Color.FromArgb(210,233,235);
            grid.DefaultCellStyle.SelectionForeColor=ForeColor;
            grid.AlternatingRowsDefaultCellStyle.BackColor=Color.FromArgb(246,248,249);
            grid.EditMode=DataGridViewEditMode.EditOnKeystrokeOrF2;
            void Column(string key,string caption,int weight,params string[] options)
            {
                DataGridViewColumn col;
                if(options.Length>0)
                {
                    var combo=new DataGridViewComboBoxColumn{DisplayStyle=DataGridViewComboBoxDisplayStyle.Nothing};
                    combo.Items.AddRange(options);col=combo;
                }
                else col=new DataGridViewTextBoxColumn();
                col.DataPropertyName=col.Name=key;col.HeaderText=caption;col.FillWeight=weight;
                col.SortMode=DataGridViewColumnSortMode.NotSortable;
                col.ReadOnly=key=="Pattern";
                grid.Columns.Add(col);
            }
            Column("Width","宽度",54);Column("Pitch","间距",54);Column("Stretch","加长系数",70);
            Column("Corner","拐角类型",70,CornerNames);
            Column("Layout","铺装类型",70,"对缝","工字铺");
            Column("Start","起点类型",78,"自动计算","整砖","半砖");
            Column("Count","个数",42);Column("Pattern","填充图案",86);
            grid.Columns["Layout"].ToolTipText="对缝跟随靠基线的一道。选择工字铺时保留半砖错位。";
            grid.Columns["Stretch"].ToolTipText="间距加长系数，0 至 1。例如 0.05 允许将间距加长 5% 消化余量。";
            foreach(var name in new[]{"设置","拾取"})
                grid.Columns.Add(new DataGridViewButtonColumn{Name=name,HeaderText="",AutoSizeMode=DataGridViewAutoSizeColumnMode.None,
                    Width=32,Text=name=="设置"?"…":"↗",UseColumnTextForButtonValue=true,ToolTipText=name=="设置"?"填充设置":"选取 CAD 填充"});
            parameters.Controls.Add(grid);
            grid.DataSource=rows;
            grid.DataError+=(s,e)=>{e.ThrowException=false;e.Cancel=true;if(e.RowIndex>=0 && e.RowIndex<grid.Rows.Count) grid.Rows[e.RowIndex].ErrorText="请输入有效数字";};
            grid.CellEndEdit+=(s,e)=>{grid.Rows[e.RowIndex].ErrorText="";RefreshSample();};
            grid.CellValueChanged+=(s,e)=>RefreshSample();
            grid.SelectionChanged+=(s,e)=>RefreshSample();
            grid.CurrentCellDirtyStateChanged+=(s,e)=>{if(grid.CurrentCell is DataGridViewComboBoxCell && grid.IsCurrentCellDirty)grid.CommitEdit(DataGridViewDataErrorContexts.Commit);};
            grid.CellClick+=(s,e)=>{
                if(e.RowIndex<0 || e.ColumnIndex<0) return;
                if(grid.CurrentCell is DataGridViewComboBoxCell)
                {
                    if(!grid.IsCurrentCellInEditMode) grid.BeginEdit(true);
                    if(grid.EditingControl is ComboBox box) box.DroppedDown=true;
                }
                else if(e.ColumnIndex<7 && !grid.CurrentCell.ReadOnly) grid.BeginEdit(true);
            };
            grid.CellContentClick+=(s,e)=>{
                if(e.RowIndex<0 || e.ColumnIndex<8) return;
                Target=rows[e.RowIndex];
                if(e.ColumnIndex==9) Ask("Hatch");
                else if(BorderOptions.Fill(this,Target,patterns)){grid.Refresh(); RefreshSample();}
            };
            grid.MouseDown+=(s,e)=>{var hit=grid.HitTest(e.X,e.Y);drag=hit.ColumnIndex==-1 ? hit.RowIndex : -1; press=e.Location;};
            grid.MouseMove+=(s,e)=>{
                if(drag<0 || e.Button!=MouseButtons.Left || Math.Abs(e.Y-press.Y)<6) return;
                int at=grid.HitTest(e.X,e.Y).RowIndex;
                if(at>=0 && at!=drag && grid.EndEdit())
                {
                    var moving=rows[drag]; rows.RemoveAt(drag);rows.Insert(at,moving);
                    drag=at; press=e.Location; grid.CurrentCell=grid[0,at];RefreshSample();
                }
            };
            grid.MouseUp+=(s,e)=>drag=-1;
            Button Action(string text,int right)
            {
                var b=ButtonAt(parameters,text,parameters.Width-right,parameters.Height-31,64,25);
                b.Anchor=AnchorStyles.Bottom|AnchorStyles.Right;return b;
            }
            Action("新增",278).Click+=(s,e)=>{if(grid.EndEdit()){rows.Add(new BorderCourse{Width=rows[0].Width,Pitch=rows[0].Pitch,Scale=rows[0].Scale});grid.CurrentCell=grid[0,rows.Count-1];RefreshSample();}};
            Action("复制",209).Click+=(s,e)=>{if(grid.EndEdit()&&Current!=null){int at=grid.CurrentRow.Index+1;rows.Insert(at,Current.Copy());grid.CurrentCell=grid[0,at];RefreshSample();}};
            Action("删除",140).Click+=(s,e)=>{if(rows.Count>1 && Current!=null){grid.CancelEdit();rows.Remove(Current);RefreshSample();}};
            Action("反向",71).Click+=(s,e)=>{if(grid.EndEdit()){design.Rows.Reverse();rows.ResetBindings();RefreshSample();}};
            Button Bottom(string text,int x,int width,bool right=false)
            {
                var b=ButtonAt(this,text,x,ClientSize.Height-35,width,27);
                b.Anchor=AnchorStyles.Bottom|(right ? AnchorStyles.Right : AnchorStyles.Left); return b;
            }
            Bottom("高级设置",10,86).Click+=(s,e)=>{BorderOptions.Advanced(this,data);RefreshSample();};
            var primary=edit ? Bottom("确定",ClientSize.Width-174,78,true) : Bottom("选择路径",102,86);
            primary.BackColor=accent;primary.ForeColor=Color.White;
            primary.Click+=(s,e)=>Ask(edit?"Save":"Pick");
            if(!edit) Bottom("动态绘制",194,86).Click+=(s,e)=>Ask("Draw");
            var cancel=Bottom(edit?"取消":"关闭",ClientSize.Width-88,78,true);
            cancel.DialogResult=DialogResult.Cancel;cancel.CausesValidation=false;
            CancelButton=cancel; AcceptButton=primary;
            Shown+=(s,e)=>RefreshSample();
        }
        private BorderCourse Current=>grid.CurrentRow?.DataBoundItem as BorderCourse;
        private GroupBox Group(string name,int x,int y,int w,int h)
        {
            var g=new GroupBox{Text=name,Bounds=new Rectangle(x,y,w,h)};
            if(x>300)g.Anchor=AnchorStyles.Top|AnchorStyles.Left|AnchorStyles.Right;
            Controls.Add(g);return g;
        }
        private RadioButton[] Radios(GroupBox group,string[] names,int selected,int gap)
        {
            return names.Select((name,i)=>{
                var b=new RadioButton{Text=name,AutoSize=true,Location=new Point(9+i*gap,21),Checked=i==selected};
                group.Controls.Add(b);b.CheckedChanged+=(s,e)=>preview.Invalidate();return b;
            }).ToArray();
        }
        private static Button ButtonAt(Control parent,string name,int x,int y,int w,int h)
        {
            var b=new Button {Text=name,Bounds=new Rectangle(x,y,w,h),FlatStyle=FlatStyle.Flat,BackColor=Color.White};
            b.FlatAppearance.BorderColor=Color.FromArgb(198,208,214);parent.Controls.Add(b);return b;
        }
        private void Ask(string request)
        {
            if(!grid.EndEdit()) return;
            design.Alignment=Array.FindIndex(aligns,b=>b.Checked);
            design.Position=Array.FindIndex(positions,b=>b.Checked);
            design.FillLayer=fillLayer.Text;design.LineLayer=lineLayer.Text;
            try { design.Validate(); }
            catch(InvalidOperationException e){MessageBox.Show(this,e.Message,Text);return;}
            Request=request; DialogResult=DialogResult.Retry;
        }
        internal void RefreshSample()
        {
            if(rows==null) return;
            parameters.Text="参数（总宽 "+design.Total.ToString("0.###")+"）  拖动行首调整顺序";
            for(int i=0;i<4;i++)
            {
                bool chosen=CornerNames[i]==Current?.Corner;
                corners[i].FlatAppearance.BorderSize=chosen?2:1;
                corners[i].FlatAppearance.BorderColor=chosen?accent:Color.FromArgb(198,208,214);
                corners[i].BackColor=chosen ? Color.FromArgb(221,241,239):Color.White;
            }
            grid.Invalidate();preview.Invalidate();
        }
        private void CornerIcon(Graphics g,int k)
        {
            using(var pen=new Pen(accent,1.5f))
            {
                g.DrawLines(pen,new[]{new Point(10,43),new Point(10,9),new Point(48,9)});
                g.DrawLines(pen,new[]{new Point(21,43),new Point(21,20),new Point(48,20)});
                g.DrawLine(pen,10,33,21,33);g.DrawLine(pen,36,9,36,20);
                if(k==0)g.DrawLine(pen,10,9,21,20);
                if(k==1 || k==2)g.DrawLine(pen,10,20,21,20);
                if(k==2 || k==3)g.DrawLine(pen,21,9,21,20);
            }
        }
        private void PaintPreview(object sender,PaintEventArgs e)
        {
            if(positions==null || rows==null || !(design.Total>0) || design.Total>1e11 || rows.Any(r=>r.Count>100 || r.Count<=0 || !(r.Pitch>0) || !(r.Width>0))) return;
            var g=e.Graphics;int w=preview.Width,h=preview.Height;
            float scale=(float)(Math.Min(w-40,126)/design.Total);
            float x=(w-(float)design.Total*scale)/2,origin=x;
            var courses=rows.SelectMany(r=>Enumerable.Repeat(r,r.Count)).ToArray();
            int reference=BorderJoints.Reference(courses,Array.FindIndex(positions,b=>b.Checked));
            int alignment=Array.FindIndex(aligns,b=>b.Checked);
            double span=(h-56)/scale;
            var layout=new BorderJoints.Grid(courses,reference,0,span,alignment,design.Anchor,false);
            int course=0;
            foreach(var r in rows)
                for(int i=0;i<r.Count;i++)
                {
                    float dx=(float)r.Width*scale;
                    double pitch=layout.Spacing(r);
                    float step=Math.Max(3,(float)(pitch*scale));
                    float shift=(float)(layout.First(r,course,0,pitch)*scale);
                    if(shift<.01f) shift=step;
                    using(var tint=new SolidBrush(r==Current?Color.FromArgb(41,73,80):Color.FromArgb(35,46,55)))
                        g.FillRectangle(tint,x,17,dx,h-56);
                    for(float y=h-39-shift;y>17.01f;y-=step) g.DrawLine(Pens.Silver,x,y,x+dx,y);
                    if(design.EndCuts){g.DrawLine(Pens.Silver,x,17,x+dx,17);g.DrawLine(Pens.Silver,x,h-39,x+dx,h-39);}
                    if(design.Edges)g.DrawLine(Pens.Silver,x,17,x,h-39);
                    x+=dx;course++;
                }
            if(design.Edges)g.DrawLine(Pens.Silver,x,17,x,h-39);
            float axis=positions[0].Checked?w/2f:positions[1].Checked?origin:x;
            using(var pen=new Pen(Color.SkyBlue,1.4f){DashStyle=System.Drawing.Drawing2D.DashStyle.Dash})g.DrawLine(pen,axis,10,axis,h-29);
            g.DrawString("左",Font,Brushes.White,origin-6,h-25);g.DrawString("右",Font,Brushes.White,x-10,h-25);
        }
        protected override void Dispose(bool disposing){if(disposing) tips.Dispose();base.Dispose(disposing);}
    }
}
