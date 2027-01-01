using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Font=System.Drawing.Font;

namespace CadPlugins.LandscapeCad
{
    internal sealed class MaterialNoteDialog:Form
    {
        readonly ToolTip hints=new ToolTip();
        internal MaterialNote Note {get;private set;}
        internal readonly List<Point3d> Heads=new List<Point3d>();
        readonly Editor editor;
        ComboBox current;

        internal MaterialNoteDialog(Editor ed,Transaction tx,MLeader leader,DrawingItem item,ProjectSettings settings)
        {
            editor=ed;
            var db=leader.Database;
            var note=MaterialNote.Read(leader,tx,item,settings);
            PointLabelGrips.TryLine(leader,out int line);
            Heads.Add(leader.GetFirstVertex(line));
            foreach(int i in leader.GetLeaderLineIndexes((int)leader.GetLeaderIndexes()[0]))
                if(i!=line)Heads.Add(leader.GetFirstVertex(i));
            Text="编辑引出标注";
            FormBorderStyle=FormBorderStyle.FixedDialog;
            MinimizeBox=MaximizeBox=ShowInTaskbar=false;
            StartPosition=FormStartPosition.CenterParent;
            Font=new Font("SimSun",9f);
            ForeColor=Color.Black;
            AutoScaleMode=AutoScaleMode.Dpi;
            ClientSize=new Size(412,304);
            SuspendLayout();
            Disposed+=(s,e)=>hints.Dispose();
            void Add(Control host,Control c,int x,int y,int w,int h=24){
                c.SetBounds(x,y,w,h);host.Controls.Add(c);
            }
            void Title(Control host,string text,int x,int y,int w)=>
                Add(host,new Label{Text=text,TextAlign=ContentAlignment.MiddleLeft},x,y,w);
            ComboBox List(Control host,string id,IEnumerable<string> values,string value,int x,int y,int w,bool edit=false){
                var c=new ComboBox{Name=id,DropDownStyle=edit?ComboBoxStyle.DropDown:ComboBoxStyle.DropDownList,
                    IntegralHeight=true,MaxDropDownItems=12};
                c.Items.AddRange(values.Where(v=>!string.IsNullOrWhiteSpace(v)).Distinct().Cast<object>().ToArray());
                c.Text=value;
                Add(host,c,x,y,w);return c;
            }
            Button ActionButton(Control host,string title,int x,int y,int w,Action onClick){
                var b=new Button{Text=title,UseVisualStyleBackColor=true};
                if(onClick!=null)b.Click+=(s,e)=>onClick();Add(host,b,x,y,w,26);return b;
            }
            CheckBox Option(string name,bool value,int x,int y){
                var b=new CheckBox{Text=name,Checked=value};Add(this,b,x,y,91);return b;
            }
            var rows=MaterialBook.Read(db,tx).Rows;
            Title(this,"上标注文字",12,43,76);
            Title(this,"下标注文字",12,75,76);
            var choices=rows.SelectMany(r=>new[]{r.Spec,r.Description,r.Lines(0)[0]}).ToList();
            var upper=List(this,"Upper",choices,note.Upper,92,43,308,true);
            var lower=List(this,"Lower",choices,note.Lower,92,75,308,true);
            current=upper;
            upper.Enter+=(s,e)=>current=upper;
            lower.Enter+=(s,e)=>current=lower;
            void Insert(string value){
                int pos=current.SelectionStart,len=current.SelectionLength;
                current.Focus();current.Select(pos,len);current.SelectedText=value;current.Select(pos+value.Length,0);
            }
            Add(this,LeaderSymbols.Toolbar(hints,Insert,32,.8f),10,5,352,33);
            var pick=ActionButton(this,"",366,8,34,()=>Interact(()=>{
                var r=ed.GetEntity("\n选取图面文字：");
                if(r.Status!=PromptStatus.OK)return;
                var obj=tx.GetObject(r.ObjectId,OpenMode.ForRead);
                if(obj is DBText single)Insert(single.TextString);
                else if(obj is MText multi)Insert(multi.Text.Replace('\n',' ').Replace('\r',' '));
                else ed.WriteMessage("\n请选取单行或多行文字。");
            }));
            pick.FlatStyle=FlatStyle.Flat;pick.FlatAppearance.BorderSize=0;
            pick.Paint+=(s,e)=>LeaderSymbols.DrawTextPicker(e.Graphics,pick.ClientSize);
            hints.SetToolTip(pick,"提取图面文字");
            var group=new GroupBox{Text="文字参数"};
            Add(this,group,10,105,392,122);
            Title(group,"文字样式",10,22,66);
            var styles=((TextStyleTable)tx.GetObject(db.TextStyleTableId,OpenMode.ForRead)).Cast<ObjectId>()
                .Select(id=>(TextStyleTableRecord)tx.GetObject(id,OpenMode.ForRead)).Where(t=>!t.IsShapeFile&&!t.IsDependent)
                .Select(t=>t.Name).Concat(TangentTextStyles.Names).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(s=>s);
            var style=List(group,"Style",styles,note.Style,82,22,120);
            style.DropDownWidth=230;
            var sizes=new[]{"1","1.5","2","2.5","3","3.5","4","5","6","7","8","10"};
            var height=List(group,"Height",sizes,note.Height.ToString("0.######"),298,22,82,true);
            var measure=ActionButton(group,"字高 <",215,21,75,()=>Interact(()=>{
                var r=ed.GetDistance("\n量取文字高度：");
                if(r.Status==PromptStatus.OK&&r.Value>0)
                    height.Text=(r.Value*settings.MillimetersPerUnit/settings.ActiveScale).ToString("0.######");
            }));
            hints.SetToolTip(measure,"在图面量取，按当前比例换算为纸面毫米");
            Title(group,"箭头样式",10,54,66);
            var arrows=LabelArrows.Choices;
            var arrow=List(group,"Arrow",arrows.Select(a=>a.Text),arrows.First(a=>a.Style==note.Arrow).Text,82,54,120);
            Title(group,"箭头大小",220,54,75);
            var size=List(group,"Size",sizes,note.Size.ToString("0.######"),298,54,82,true);
            Title(group,"文字相对基线对齐方式",10,86,153);
            var align=List(group,"Alignment",new[]{"末端对齐","居中对齐","起点对齐"},"末端对齐",166,86,124);
            align.SelectedIndex=note.Alignment;
            var common=Option("多点共线",note.Common,14,237);
            var mask=Option("背景屏蔽",note.Mask,110,237);
            var parallel=Option("引线平行",note.Parallel,14,269);
            var equal=Option("引线等长",note.Equal,110,269);
            equal.Enabled=parallel.Checked;
            parallel.CheckedChanged+=(s,e)=>{equal.Enabled=parallel.Checked;if(parallel.Checked)common.Checked=false;};
            common.CheckedChanged+=(s,e)=>{if(common.Checked)parallel.Checked=false;};
            var remove=ActionButton(this,"删除标注点 <",205,268,103,null);
            remove.Enabled=Heads.Count>1;
            ActionButton(this,"增加标注点 <",205,236,103,()=>Interact(()=>{
                var r=ed.GetPoint("\n指定新增标注点：");
                if(r.Status!=PromptStatus.OK)return;
                var p=r.Value.TransformBy(ed.CurrentUserCoordinateSystem);
                p=new Point3d(p.X,p.Y,Heads[0].Z);
                if(Heads.All(h=>h.DistanceTo(p)>1e-7))Heads.Add(p);
                remove.Enabled=Heads.Count>1;
            }));
            remove.Click+=(s,e)=>Interact(()=>{
                var r=ed.GetPoint("\n点选要删除的标注点，保留至少一个：");
                if(r.Status!=PromptStatus.OK)return;
                var p=r.Value.TransformBy(ed.CurrentUserCoordinateSystem);
                var near=Heads.OrderBy(q=>q.DistanceTo(p)).First();
                using(var view=ed.GetCurrentView()){
                    if(near.DistanceTo(p)>Math.Max(leader.ArrowSize,BlockFindMarkers.UnitsPerPixel(view)*12)){
                        ed.WriteMessage("\n未点中标注点。");return;
                    }
                }
                Heads.Remove(near);remove.Enabled=Heads.Count>1;
            });
            AcceptButton=ActionButton(this,"确定",318,236,82,()=>{
                if(string.IsNullOrWhiteSpace(upper.Text)&&string.IsNullOrWhiteSpace(lower.Text)){
                    MessageBox.Show(this,"请至少输入一行标注文字。",Text);return;
                }
                if(!double.TryParse(height.Text,out double h)||!(h>0&&h<1e5)||
                   !double.TryParse(size.Text,out double a)||!(a>0&&a<1e5)||style.SelectedIndex<0){
                    MessageBox.Show(this,"请选择文字样式，并输入有效的正数字高和箭头大小。",Text);return;
                }
                Note=new MaterialNote{Upper=upper.Text.Trim(),Lower=lower.Text.Trim(),Style=style.Text,Height=h,Size=a,
                    Arrow=arrows[arrow.SelectedIndex].Style,Alignment=align.SelectedIndex,Mask=mask.Checked,
                    Common=common.Checked,Parallel=parallel.Checked,Equal=parallel.Checked&&equal.Checked};
                DialogResult=DialogResult.OK;
            });
            CancelButton=ActionButton(this,"取消",318,268,82,()=>DialogResult=DialogResult.Cancel);
            ResumeLayout();
        }

        void Interact(Action pick)
        {
            try{using(editor.StartUserInteraction(this))pick();}
            catch(System.Exception e){MessageBox.Show(this,e.Message,Text);}
        }
    }
}
