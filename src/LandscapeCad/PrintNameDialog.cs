using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using static CadPlugins.LandscapeCad.SheetUi;

namespace CadPlugins.LandscapeCad
{
    internal sealed class PrintNameDialog:Form
    {
        internal readonly PrintName Result;
        readonly TextBox input=new TextBox{MaxLength=220};
        readonly NumericUpDown start=new NumericUpDown{Minimum=0,Maximum=999999};
        readonly Label example=new Label{AutoEllipsis=true,ForeColor=Teal,UseMnemonic=false},paperExample=new Label{ForeColor=Teal};
        readonly Panel extra=new Panel(),footer=new Panel();
        readonly SheetPage page;
        readonly ContextMenuStrip menu=new ContextMenuStrip();
        string visibleFields;
        internal PrintNameDialog(PrintName format,SheetPage page)
        {
            Result=format.Copy();this.page=page;
            Init(this,"名称格式设置",446,232);
            BackColor=Color.FromArgb(240,240,240);
            MinimumSize=Size.Empty;Padding=Padding.Empty;
            FormBorderStyle=FormBorderStyle.FixedDialog;MaximizeBox=MinimizeBox=false;
            ForeColor=SystemColors.ControlText;StartPosition=FormStartPosition.CenterParent;
            void Put(Control parent,Control c,int x,int y,int width,int h=24){
                c.SetBounds(x,y,width,h);parent.Controls.Add(c);
            }
            Label LabelOf(string text)=>new Label{Text=text,TextAlign=ContentAlignment.MiddleLeft};
            Put(this,LabelOf("起始序号"),15,12,67);Put(this,start,87,13,89);
            var tip=LabelOf("插入「序号」后可设置起始值");tip.ForeColor=Color.SlateGray;
            Put(this,tip,190,12,236);
            Put(this,LabelOf("名称格式"),15,46,70);Put(this,input,87,47,309);
            var insert=new Button{Text="▾",AccessibleName="插入字段",UseVisualStyleBackColor=true};
            insert.Click+=(s,e)=>menu.Show(input,input.Width-8,input.Height);
            Put(this,insert,399,45,32,27);
            Put(this,LabelOf("示例"),15,78,65);Put(this,example,87,83,344);
            void Add(string text,string value){
                menu.Items.Add(text,null,(s,e)=>{
                    int at=input.SelectionStart;
                    string selected=input.SelectedText;
                    bool pair=value.Length==2&&value!="_"&&!value.StartsWith("$");
                    input.SelectedText=pair?value[0]+selected+value[1]:value;
                    input.Focus();input.Select(at+(pair?1:value.Length),pair?selected.Length:0);
                });
            }
            Add("_","_");Add("( )","()");Add("[ ]","[]");
            foreach(var field in PrintName.Fields){
                if(field=="序号"||field=="图号"||field=="文件名")menu.Items.Add(new ToolStripSeparator());
                Add(field,"$("+field+")");
            }
            Disposed+=(s,e)=>menu.Dispose();
            var box=new GroupBox{Text="加长图框图幅格式"};
            Put(this,box,14,110,417,80);
            string[] modes={"分数","小数","小数在前"};
            for(int i=0;i<3;i++){
                int n=i;
                var option=new RadioButton{Text=modes[n],Checked=n==Result.PaperMode};
                option.CheckedChanged+=(s,e)=>{if(option.Checked){Result.PaperMode=n;UpdateSample();}};
                Put(box,option,18+n*128,21,116);
            }
            Put(box,paperExample,18,51,386);
            Put(this,extra,15,193,416,0);Put(this,footer,0,193,446,38);
            var ok=new Button{Text="确定",UseVisualStyleBackColor=true};
            ok.Click+=(s,e)=>{
                try{Result.Validate();DialogResult=DialogResult.OK;}
                catch(InvalidOperationException ex){MessageBox.Show(this,ex.Message,Text,MessageBoxButtons.OK,MessageBoxIcon.Warning);}
            };
            var cancel=new Button{Text="取消",DialogResult=DialogResult.Cancel,UseVisualStyleBackColor=true};
            Put(footer,ok,259,3,81,29);Put(footer,cancel,349,3,81,29);
            AcceptButton=ok;CancelButton=cancel;
            input.Text=Result.Pattern;start.Value=Result.Start;
            input.TextChanged+=(s,e)=>{Result.Pattern=input.Text;UpdateSample();};
            start.ValueChanged+=(s,e)=>{Result.Start=(int)start.Value;UpdateSample();};
            Shown+=(s,e)=>{input.Focus();input.Select(input.TextLength,0);};
            UpdateSample();
        }
        void UpdateSample()
        {
            start.Enabled=Result.Pattern.Contains("$(序号)");
            example.Text=Result.Format(page,1,1)+".pdf";
            paperExample.Text="示例    "+string.Join("      ",new[]{"A0+1/8","A0+1/4","A0+1/2","A0+3/4"}.Select(Result.Paper));
            var keys=Result.Supplemental();string id=string.Join(",",keys);
            if(visibleFields==id)return;
            visibleFields=id;
            while(extra.Controls.Count>0)extra.Controls[0].Dispose();
            int y=0;
            if(keys.Length!=0){
                extra.Controls.Add(new Label{Top=2,Width=414,Text="补充字段    仅用于缺少相应图签属性的图纸",ForeColor=Color.SlateGray});y=27;
                for(int i=0;i<keys.Length;i++){
                    var k=keys[i];int x=i%2*211,top=y+i/2*30;
                    extra.Controls.Add(new Label{Left=x,Top=top+3,Text=k,Width=67});
                    var box=new TextBox{Left=x+68,Top=top,Width=134,Text=Result.Defaults.TryGetValue(k,out var v)?v:""};
                    box.TextChanged+=(s,e)=>{Result.Defaults[k]=box.Text;UpdateSample();};
                    extra.Controls.Add(box);
                }
                y+=(keys.Length+1)/2*30;
            }
            extra.Height=y;footer.Top=extra.Top+y;
            ClientSize=new Size(446,footer.Bottom);
        }
    }
}
