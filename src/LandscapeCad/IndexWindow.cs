using System;
using System.Drawing;
using System.Collections.Generic;
using System.Linq;
using Font=System.Drawing.Font;
using System.Windows.Forms;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using static CadPlugins.LandscapeCad.SheetUi;

namespace CadPlugins.LandscapeCad
{
    internal sealed partial class IndexDialog
    {
        readonly ToolTip hints=new ToolTip();
        void Insert(string value)
        {
            if(last is ComboBox c){
                int pos=c.SelectionStart,len=c.SelectionLength;
                c.Focus();c.Select(pos,len);
                c.SelectedText=value;
                c.Select(pos+value.Length,0);
            }else if(last is TextBox t){
                int pos=t.SelectionStart,len=t.SelectionLength;
                t.Focus();t.Select(pos,len);t.SelectedText=value;
            }
        }
        internal static void PickText()
        {
            var f=active;
            if(f==null||f.IsDisposed)return;
            f.ReadDrawingText();
            if(!f.IsDisposed)f.doc.SendStringToExecute("LANDCAD_INDEX\n",true,false,false);
        }
        void ReadDrawingText()
        {
            var reply=doc.Editor.GetEntity("\n选取图面文字: ");
            if(reply.Status!=PromptStatus.OK)return;
            using(var tr=doc.Database.TransactionManager.StartOpenCloseTransaction()){
                var e=tr.GetObject(reply.ObjectId,OpenMode.ForRead);
                if(e is DBText t)Insert(t.TextString);
                else if(e is MText m)Insert(m.Text);
                else doc.Editor.WriteMessage("\n请选择单行文字或多行文字。");
            }
        }
        void BuildIndex(bool edit,SheetPage page,List<SheetDetail> details)
        {
            SuspendLayout();
            FormBorderStyle=FormBorderStyle.FixedDialog;MinimizeBox=false;MaximizeBox=false;
            BackColor=SystemColors.Control;Font=new Font("Microsoft YaHei UI",8.5f);
            bool pointer=data.Kind==0,cutting=data.Kind==3;
            int width=pointer?502:cutting?494:400;
            ClientSize=new Size(width,pointer?(edit?190:212):cutting?190:edit?190:154);
            void At(Control parent,Control item,int x,int y,int w,int h=22){
                item.SetBounds(x,y,w,h);parent.Controls.Add(item);
            }
            void LabelAt(Control parent,string s,int x,int y,int w=59)=>
                At(parent,new Label{Text=s,TextAlign=ContentAlignment.MiddleLeft},x,y,w);
            GroupBox Group(string title,int x,int y,int w,int h){
                var box=new GroupBox{Text=title};At(this,box,x,y,w,h);return box;
            }
            void TextPicker(Action click){
                var b=new Button{FlatStyle=FlatStyle.Flat,AccessibleName="从图面提取文字",TabStop=false};
                b.FlatAppearance.BorderSize=0;
                b.Paint+=(s,e)=>LeaderSymbols.DrawTextPicker(e.Graphics,b.ClientSize);
                b.Click+=(s,e)=>{try{click();}catch(Exception ex){MessageBox.Show(ex.Message,Text);}};
                hints.SetToolTip(b,b.AccessibleName);At(this,b,width-44,4,34,32);
            }
            At(this,LeaderSymbols.Toolbar(hints,Insert,(width-56)/11,.8f),10,4,width-56,34);
            TextPicker(()=>{
                if(edit){using(doc.Editor.StartUserInteraction(this))ReadDrawingText();}
                else{
                    var cmd=doc.CommandInProgress;
                    if(!string.IsNullOrEmpty(cmd)&&cmd!="LANDCAD_INDEX")return;
                    doc.Window.Focus();
                    doc.SendStringToExecute((string.IsNullOrEmpty(cmd)?"":"\x03")+"LANDCAD_INDEXTEXT\n",true,false,false);
                }
            });
            indexStyle.DropDownWidth=noteStyle.DropDownWidth=190;
            number.DropDownWidth=130;
            void FieldRow(Control parent,string label,Control field,int row,int size){
                int top=20+row*28;
                LabelAt(parent,label,10,top,58);
                At(parent,field,70,top,size);
            }
            void Actions(int x,int y){
                var ok=Button("确定",()=>{Read();DialogResult=DialogResult.OK;},72,true);
                var cancel=Button("取消",()=>Close());
                At(this,ok,x,y,72,26);At(this,cancel,x+80,y,72,26);
                AcceptButton=ok;CancelButton=cancel;
            }
            if(!edit){
                StartPosition=FormStartPosition.Manual;
                var work=Screen.FromPoint(Cursor.Position).WorkingArea;
                Location=new Point(work.Left+130,work.Top+120);
            }
            if(!pointer){
                var left=Group(cutting?"编号文字":"索引",10,40,184,105);
                var right=Group("",204,40,width-214,105);
                At(right,include,10,0,90,18);
                FieldRow(left,cutting?"剖面编号":"索引编号",number,0,104);
                FieldRow(left,cutting?"文字样式":"索引图号",cutting?(Control)indexStyle:sheet,1,104);
                FieldRow(left,cutting?"字高":"文字样式",cutting?(Control)indexHeight:indexStyle,2,104);
                if(cutting){
                    At(right,sheet,10,20,92);
                    LabelAt(right,"标注位置",112,20);At(right,position,172,20,98);
                    FieldRow(right,"标注方向",orientation,1,200);
                    FieldRow(right,"文字样式",noteStyle,2,104);
                    LabelAt(right,"字高",183,76,30);At(right,height,215,76,55);
                    void ShowSheet()=>sheet.Enabled=noteStyle.Enabled=height.Enabled=include.Checked;
                    include.CheckedChanged+=(s,e)=>ShowSheet();ShowSheet();
                    for(int i=0;i<4;i++){
                        int option=i;
                        var button=new Button{FlatStyle=FlatStyle.Flat,TabStop=false,AccessibleName=shape.Items[i].ToString()};
                        button.FlatAppearance.BorderSize=0;
                        hints.SetToolTip(button,button.AccessibleName);
                        button.Click+=(s,e)=>{shape.SelectedIndex=option;if(!edit)doc.Window.Focus();};
                        shape.SelectedIndexChanged+=(s,e)=>button.Invalidate();
                        button.Paint+=(s,e)=>{
                            bool selected=shape.SelectedIndex==option;
                            if(selected)e.Graphics.Clear(Color.FromArgb(205,231,247));
                            using(var pen=new Pen(selected?Color.FromArgb(0,95,158):Color.FromArgb(51,64,75),2)){
                                int sign=option%2==0?-1:1;
                                int tail=option<2?sign:-sign;
                                e.Graphics.DrawLines(pen,new[]{new Point(6,13+sign*7),new Point(6,13),new Point(14,13)});
                                e.Graphics.DrawLines(pen,new[]{new Point(22,13),new Point(30,13),new Point(30,13+tail*7)});
                            }
                        };
                        At(this,button,10+i*39,154,36,26);
                    }
                }else{
                    At(right,scale,10,20,166);
                    FieldRow(right,"比例字高",height,1,106);
                    FieldRow(right,"文字样式",noteStyle,2,106);
                    include.CheckedChanged+=(s,e)=>scale.Enabled=height.Enabled=noteStyle.Enabled=include.Checked;
                    scale.Enabled=height.Enabled=noteStyle.Enabled=include.Checked;
                }
                if(edit){
                    int x=cutting?168:10;
                    At(this,Button("重新定位",()=>{Read();Redraw=true;DialogResult=DialogResult.OK;}),x,154,76,26);
                    if(page!=null)At(this,Button("同步目标",()=>{
                        sheet.Text=page.Number;
                        var item=details.FirstOrDefault(v=>v.Source==data.DetailId&&v.Source!="");
                        if(item!=null){number.Text=item.Number;upper.Text=item.Name;scale.Text=item.Scale;}
                    }),x+80,154,76,26);
                    Actions(width-162,154);
                }
                ResumeLayout(true);
                Shown+=(s,e)=>number.SelectAll();
                return;
            }
            var a=Group("索引文字",10,40,184,105);
            var b1=Group("标注文字",204,40,288,105);
            FieldRow(a,"索引编号",number,0,104);
            FieldRow(a,"索引图号",sheet,1,104);
            FieldRow(a,"文字样式",indexStyle,2,104);
            FieldRow(b1,"上标文字",upper,0,208);
            FieldRow(b1,"下标文字",lower,1,208);
            FieldRow(b1,"文字样式",noteStyle,2,104);
            LabelAt(b1,"字高",184,76,32);At(b1,height,216,76,62);
            dash.DropDownStyle=ComboBoxStyle.DropDownList;
            dash.DrawMode=DrawMode.OwnerDrawFixed;dash.ItemHeight=17;
            dash.DrawItem+=(s,e)=>{
                if(e.Index<0)return;
                e.DrawBackground();
                string name=dash.Items[e.Index].ToString();
                int sample=e.Bounds.Width<100?22:34;
                using(var pen=new Pen(e.ForeColor)){
                    if(name!="Continuous"&&name!="ByLayer"&&name!="ByBlock")pen.DashPattern=new float[]{7,3};
                    e.Graphics.DrawLine(pen,e.Bounds.Left+3,e.Bounds.Top+9,e.Bounds.Left+sample,e.Bounds.Top+9);
                }
                TextRenderer.DrawText(e.Graphics,name,e.Font,new Rectangle(e.Bounds.X+sample+3,e.Bounds.Y,e.Bounds.Width-sample-3,e.Bounds.Height),
                    e.ForeColor,TextFormatFlags.VerticalCenter|TextFormatFlags.EndEllipsis|TextFormatFlags.NoPadding);
            };
            if(edit){
                LabelAt(this,"线型",12,156,36);At(this,dash,48,156,134);
                LabelAt(this,"线宽",200,156,36);At(this,weight,236,156,90);
                Actions(340,154);
            }else{
                var type=Group("类型",10,150,184,52);
                var normal=new RadioButton{Text="指向索引",Checked=!data.Section};
                var cut=new RadioButton{Text="剖切索引",Checked=data.Section};
                At(type,normal,10,20,82);At(type,cut,96,20,82);
                cut.CheckedChanged+=(s,e)=>mode.SelectedIndex=cut.Checked?1:0;
                for(int k=0;k<4;k++){
                    int variant=k;
                    var icon=new Button{BackColor=Color.FromArgb(18,29,37),FlatStyle=FlatStyle.Flat,AccessibleName=shape.Items[k].ToString()};
                    icon.FlatAppearance.BorderSize=0;icon.FlatAppearance.MouseOverBackColor=Color.FromArgb(30,38,42);
                    hints.SetToolTip(icon,icon.AccessibleName);
                    icon.Paint+=(s,e)=>LeaderSymbols.DrawIndex(e.Graphics,icon.ClientSize,variant,shape.SelectedIndex==variant);
                    icon.Click+=(s,e)=>{shape.SelectedIndex=variant;if(string.IsNullOrEmpty(doc.CommandInProgress))Queue("LANDCAD_INDEX");else doc.Window.Focus();};
                    shape.SelectedIndexChanged+=(s,e)=>icon.Invalidate();
                    At(this,icon,204+42*k,154,40,48);
                }
                LabelAt(this,"线型",378,153,32);At(this,dash,410,153,82);
                LabelAt(this,"线宽",378,180,32);At(this,weight,410,180,82);
                dash.DropDownWidth=170;
            }
            ResumeLayout(true);
            Shown+=(s,e)=>number.SelectAll();
        }
    }
}
