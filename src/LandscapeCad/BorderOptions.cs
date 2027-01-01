using System;
using System.Drawing;
using System.Windows.Forms;

namespace CadPlugins.LandscapeCad
{
    internal sealed class BorderOptions : Form
    {
        private readonly Label hint;
        private int top=40;
        private BorderOptions(string title,string group)
        {
            Text=title;Font=new Font("Microsoft YaHei UI",9);BackColor=Color.White;
            ClientSize=new Size(286,276);ShowInTaskbar=MinimizeBox=MaximizeBox=false;
            StartPosition=FormStartPosition.CenterParent;FormBorderStyle=FormBorderStyle.FixedDialog;
            Controls.Add(new Label {Text=group,BackColor=Color.FromArgb(232,243,243),ForeColor=Color.FromArgb(13,103,96),
                TextAlign=ContentAlignment.MiddleLeft,Bounds=new Rectangle(10,9,266,26)});
            hint=new Label{Bounds=new Rectangle(10,171,266,60),BackColor=Color.FromArgb(244,247,248), Padding=new Padding(6)};
            var ok=new Button{Text="确定",DialogResult=DialogResult.OK,Bounds=new Rectangle(112,238,78,27)};
            var cancel=new Button{Text="取消",DialogResult=DialogResult.Cancel,Bounds=new Rectangle(197,238,78,27)};
            Controls.AddRange(new Control[]{hint,ok,cancel});AcceptButton=ok;CancelButton=cancel;
        }
        private void Add(string caption,Control control,string description)
        {
            var label=new Label{Text=caption,Bounds=new Rectangle(14,top,110,25),TextAlign=ContentAlignment.MiddleLeft};
            control.Bounds=new Rectangle(127,top,146,26);
            void Help(object s, EventArgs e) => hint.Text=caption+"\n"+description;
            if(top==40) Help(null,EventArgs.Empty);
            label.MouseEnter+=Help;control.Enter+=Help;control.MouseEnter+=Help;
            Controls.AddRange(new[]{label,control});top+=32;
        }
        internal static void Advanced(Form owner,BorderDesign data)
        {
            using(var f=new BorderOptions("高级设置","  基本信息"))
            {
                var ends=new CheckBox{Checked=data.EndCuts};
                var edges=new CheckBox{Checked=data.Edges};
                var longest=new CheckBox{Checked=data.MaxArc};
                f.Add("保留首尾分割线",ends,"在开放路径的起点和终点绘制横向分割线。");
                f.Add("生成边线",edges,"绘制各带平行于路径的可打印边线。控制基线始终不打印。");
                f.Add("最大弧分割",longest,"按较长的弧分割。取消后按两边平均弧长分割。");
                if(f.ShowDialog(owner)!=DialogResult.OK) return;
                data.EndCuts=ends.Checked;data.Edges=edges.Checked;data.MaxArc=longest.Checked;
            }
        }
        internal static bool Fill(Form owner,BorderCourse row,GroundPatterns patterns)
        {
            using(var f=new BorderOptions("填充设置","  填充设置"))
            {
                var name=new Button{Text=row.Pattern,TextAlign=ContentAlignment.MiddleLeft,AutoEllipsis=true};
                name.Paint+=(s,e)=>e.Graphics.DrawString("…",name.Font,Brushes.Black,name.Width-23,3);
                var scale=SettingsForm.Number(row.Scale,5,.00001m,1000000000);
                var angle=SettingsForm.Number(row.Angle,2,-36000,36000);
                short aci=row.Color;
                var color=new Button();
                void Update()
                {
                    using(var c=Autodesk.AutoCAD.Colors.Color.FromColorIndex(Autodesk.AutoCAD.Colors.ColorMethod.ByAci,aci))
                    {
                        color.BackColor=aci==7 ? Color.White : c.ColorValue;
                        color.ForeColor=color.BackColor.GetBrightness()>.55 ? Color.Black : Color.White;
                        color.Text="ACI "+aci+"  …";
                    }
                }
                Update();
                name.Click+=(s,e)=>{
                    using(var p=new GroundPatternPicker(patterns,new GroundPlant{ Pattern=name.Text, Scale=100, Color=aci,Angle=(double)angle.Value }))
                        if(p.ShowDialog(f)==DialogResult.OK && p.Selected!=null) name.Text=p.Selected;
                };
                color.Click+=(s,e)=>{
                    var picker=new Autodesk.AutoCAD.Windows.ColorDialog{IncludeByBlockByLayer=false,
                        Color=Autodesk.AutoCAD.Colors.Color.FromColorIndex(Autodesk.AutoCAD.Colors.ColorMethod.ByAci,aci)};
                    picker.SetDialogTabs(Autodesk.AutoCAD.Windows.ColorDialog.ColorTabs.ACITab);
                    if(picker.ShowDialog()==DialogResult.OK){aci=picker.Color.ColorIndex;Update();}
                };
                f.Add("填充名称",name,"点击选择 CAD 图案库中的填充样式。");
                f.Add("比例",scale,"设置当前参数行的填充比例。");
                f.Add("角度 (°)",angle,"从 X 轴逆时针旋转的角度。");
                f.Add("填充颜色",color,"点击选择 CAD 索引色。");
                if(f.ShowDialog(owner)!=DialogResult.OK) return false;
                if(row.Pattern!=name.Text) row.Custom=!patterns.IsStandard(name.Text);
                row.Pattern=name.Text;row.Scale=(double)scale.Value;row.Angle=(double)angle.Value;row.Color=aci;
                return true;
            }
        }
    }
}