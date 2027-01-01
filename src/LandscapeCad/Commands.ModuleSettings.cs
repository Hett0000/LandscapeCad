using System;
using System.Drawing;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using CadApp=Autodesk.AutoCAD.ApplicationServices.Application;
using Forms=System.Windows.Forms;

namespace CadPlugins.LandscapeCad
{
    public sealed partial class Commands
    {
        internal static void EditModuleSettings(Database db,Transaction tx,Editor ed,BlockReference block,DrawingItem item)
        {
            var settings=Drawing.ReadSettings(db,tx);
            if(item.LineDesign!=null)
            {
                var design=item.LineDesign;
                var tile=design.Tile();
                tile.Name=item.Name;
                LinePattern[] patterns;
                try {patterns=LinePattern.Library(msg=>ed.WriteMessage("\n"+msg));}
                catch(InvalidOperationException) {patterns=Array.Empty<LinePattern>();}
                var known=patterns.FirstOrDefault(t=>t.Name==tile.Name);
                tile.Samples=known?.Samples??5;
                patterns=known==null ? new[]{tile}.Concat(patterns).ToArray() :
                    patterns.Select(t=>t==known ? tile : t).ToArray();
                using(var form=new LinePatternForm(patterns,tile,design.Width,design.Side,true))
                {
                    if(CadApp.ShowModalDialog(form)!=Forms.DialogResult.OK) return;
                    using(var path=design.Baseline(design.Path))
                    {
                        item.LineDesign=LinePatternDesign.Capture(path,form.Pattern,form.BandWidth,form.Baseline);
                        item.LineDesign.Path=design.Path;
                        item.Name=form.Pattern.Name;
                    }
                }
            }
            else if(item.Border!=null)
            {
                item.TrimRegions=null;
                BorderDialog(db,tx,ed,settings,item,block);
                return;
            }
            else
            {
                using(var form=new TrimSettingsForm(item))
                {
                    if(CadApp.ShowModalDialog(form)!=Forms.DialogResult.OK) return;
                    form.Apply(item);
                }
            }
            PavingModule.Rebuild(block,tx,settings,item);
        }
    }

    internal sealed class TrimSettingsForm : Forms.Form
    {
        private readonly Forms.TextBox scale,angle;
        private readonly Forms.CheckBox restore,maxArc;
        internal TrimSettingsForm(DrawingItem item)
        {
            bool loft=item.LoftWidth>0;
            Text=loft?"超级放样":"超级填充";
            Font=new System.Drawing.Font("Microsoft YaHei UI",9);
            FormBorderStyle=Forms.FormBorderStyle.FixedDialog;
            MaximizeBox=MinimizeBox=ShowInTaskbar=false;
            StartPosition=Forms.FormStartPosition.CenterParent;
            int y=14;
            ClientSize=new Size(292,loft?228:198);
            Controls.Add(new Forms.Label{Text=item.Name+"  ·  "+item.Pattern,AutoEllipsis=true,Bounds=new Rectangle(15,y,260,22)});
            y+=30;
            Forms.TextBox Field(string name,double value)
            {
                Controls.Add(new Forms.Label{Text=name,Bounds=new Rectangle(15,y+3,103,23)});
                var field=new Forms.TextBox{Text=value.ToString("G"),Bounds=new Rectangle(119,y,155,24)};
                Controls.Add(field);y+=32;
                return field;
            }
            scale=Field("填充比例",item.PatternScale);
            angle=Field("角度 (°)",item.PatternAngle*180/Math.PI);
            scale.Enabled=angle.Enabled=item.Pattern!="SOLID";
            if(loft)
            {
                maxArc=new Forms.CheckBox{Text="以最大弧为标准尺寸分割",Checked=item.LoftMaxArc,Bounds=new Rectangle(15,y,260,23)};
                Controls.Add(maxArc);y+=30;
            }
            restore=new Forms.CheckBox{Text="恢复修剪前的完整图案",Checked=true,Bounds=new Rectangle(15,y,260,23)};
            Controls.Add(restore);
            var ok=new Forms.Button{Text="确定",Bounds=new Rectangle(109,y+40,80,28)};
            var cancel=new Forms.Button{Text="取消",DialogResult=Forms.DialogResult.Cancel,Bounds=new Rectangle(195,y+40,80,28)};
            ok.Click+=(s,e)=>{
                if(scale.Enabled && (!double.TryParse(scale.Text,out var a) || !(a>1e-8 && a<=1e9) ||
                   !double.TryParse(angle.Text,out var b) || !(Math.Abs(b)<=1e9)))
                {Forms.MessageBox.Show(this,"请填写有效的正数比例和角度。");return;}
                DialogResult=Forms.DialogResult.OK;
            };
            Controls.Add(ok);Controls.Add(cancel);AcceptButton=ok;CancelButton=cancel;
        }
        internal void Apply(DrawingItem item)
        {
            if(scale.Enabled)
            {
                double value=double.Parse(scale.Text);
                if(item.LoftLength>0) item.LoftLength*=value/item.PatternScale;
                item.PatternScale=value;
                item.PatternAngle=double.Parse(angle.Text)*Math.PI/180;
            }
            if(maxArc!=null) item.LoftMaxArc=maxArc.Checked;
            if(restore.Checked) item.TrimRegions=null;
        }
    }
}
