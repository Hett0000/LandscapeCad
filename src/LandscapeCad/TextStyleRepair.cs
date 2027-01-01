using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using Autodesk.AutoCAD.Runtime;
using CadApp=Autodesk.AutoCAD.ApplicationServices.Application;

namespace CadPlugins.LandscapeCad
{
    internal sealed class TextStyleRepairForm:Form
    {
        readonly List<CheckBox> choices=new List<CheckBox>();
        internal IEnumerable<string> Selected=>choices.Where(c=>c.Checked).Select(c=>c.Text);

        internal TextStyleRepairForm(TangentTextStyles.Inspection[] rows)
        {
            Text="文字样式修复";Font=new Font("Microsoft YaHei UI",9);
            AutoScaleMode=AutoScaleMode.Dpi;
            ShowInTaskbar=false;StartPosition=FormStartPosition.CenterParent;
            MaximizeBox=MinimizeBox=false;FormBorderStyle=FormBorderStyle.FixedDialog;
            ClientSize=new Size(726,270);BackColor=Color.White;
            var main=new TableLayoutPanel{Dock=DockStyle.Fill,Padding=new Padding(14,12,14,8),RowCount=6,ColumnCount=4};
            Controls.Add(main);
            foreach(int width in new[]{138,206,196,158})main.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,width));
            foreach(int height in new[]{30,46,46,38,43,46})main.RowStyles.Add(new RowStyle(SizeType.Absolute,height));
            var teal=Color.FromArgb(0,105,102);
            void Cell(string value,int col,int row,Color ink,bool full=false)
            {
                var label=new Label{Text=value,Dock=DockStyle.Fill,ForeColor=ink,
                    BackColor=row==0?Color.FromArgb(235,243,244):Color.White,Margin=Padding.Empty,
                    Padding=new Padding(6,0,3,0),TextAlign=ContentAlignment.MiddleLeft,AutoEllipsis=true,UseMnemonic=false};
                main.Controls.Add(label,col,row);
                if(full)main.SetColumnSpan(label,4);
            }
            string[] titles={"文字样式","当前图纸","插件标准","检查结果"};
            for(int col=0;col<4;col++)Cell(titles[col],col,0,teal);
            var apply=new Button{Text="修复所选",Size=new Size(96,29),DialogResult=DialogResult.OK};
            for(int i=0;i<rows.Length;i++)
            {
                var item=rows[i];
                var check=new CheckBox{Text=item.Name,Name=item.Name,Checked=item.NeedsChange,
                    Enabled=item.NeedsChange,AutoSize=true,Anchor=AnchorStyles.Left};
                choices.Add(check);
                check.CheckedChanged+=(s,e)=>apply.Enabled=Selected.Any();
                main.Controls.Add(check,0,i+1);
                Cell(item.Current,1,i+1,Color.Black);
                Cell(TangentTextStyles.Font(item.Name)+" / "+TangentTextStyles.BigFont,2,i+1,Color.Black);
                Cell(item.Status+(item.Problem.Length>0?"\n"+item.Problem:""),3,i+1,
                    item.Blocked?Color.Firebrick:item.NeedsChange?Color.FromArgb(169,76,21):teal);
            }
            Cell("标准参数    字高 0    ·    宽度 1    ·    倾斜 0°    ·    天正西文字高 0.85、字宽 0.6",0,3,Color.DimGray,true);
            Cell("修复会更新当前图纸中所有使用所选样式的文字。缺失的样式将新建，其他样式保持原样。",0,4,Color.Black,true);
            var cancel=new Button{Text="关闭",Size=new Size(82,29),DialogResult=DialogResult.Cancel};
            var buttons=new FlowLayoutPanel{Dock=DockStyle.Fill,FlowDirection=FlowDirection.RightToLeft};
            buttons.Controls.Add(cancel);buttons.Controls.Add(apply);
            main.Controls.Add(buttons,0,5);main.SetColumnSpan(buttons,4);
            apply.Enabled=Selected.Any();AcceptButton=apply;CancelButton=cancel;
        }
    }

    public sealed partial class Commands
    {
        [CommandMethod("LANDCAD_STYLEFIX",CommandFlags.Modal)]
        public void RepairTextStyles()=>Run((doc,db,ed)=>RepairStyles(db,ed),false);

        private static void RepairStyles(Autodesk.AutoCAD.DatabaseServices.Database db,Autodesk.AutoCAD.EditorInput.Editor ed)
        {
            TangentTextStyles.Inspection[] rows;
            using(var tx=db.TransactionManager.StartOpenCloseTransaction())
                rows=TangentTextStyles.Names.Select(name=>TangentTextStyles.Inspect(db,tx,name)).ToArray();
            using(var dialog=new TextStyleRepairForm(rows))
            {
                if(CadApp.ShowModalDialog(dialog)!=DialogResult.OK)return;
                var selected=dialog.Selected.ToArray();
                if(selected.Length==0)return;
                using(var tx=db.TransactionManager.StartTransaction())
                {
                    foreach(var name in selected)
                    {
                        TangentTextStyles.Ensure(db,tx,name,true);
                        var result=TangentTextStyles.Inspect(db,tx,name);
                        if(result.NeedsChange || result.Blocked)
                            throw new InvalidOperationException(name+" 修复失败，本次修改已撤销。"+result.Problem);
                    }
                    tx.Commit();
                }
                ed.Regen();
                ed.WriteMessage("\n已修复文字样式 "+string.Join("、",selected)+"。保存图纸后生效于下次打开。\n");
            }
        }
    }
}
