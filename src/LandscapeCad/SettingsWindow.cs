using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace CadPlugins.LandscapeCad
{
    internal abstract class SettingsWindow : Form
    {
        protected static readonly Color Teal=Color.FromArgb(0,105,102), Ink=Color.FromArgb(26,43,52),
            Muted=Color.FromArgb(82,102,113), Edge=Color.FromArgb(220,229,232),
            Accent=Color.FromArgb(217,240,236), Paper=Color.FromArgb(245,248,249);
        protected readonly Label hint=Caption("",Muted);
        private readonly Button[] tabs;
        private readonly Control[] pages;
        protected readonly Font bold;
        private readonly Font title;
        protected int active=-1;
        private readonly TableLayoutPanel nav;
        private readonly Panel content;
        protected static Label Caption(string text,Color color)=>new Label{Text=text,AutoSize=true,
            ForeColor=color,Anchor=AnchorStyles.Left,TextAlign=ContentAlignment.MiddleLeft};
        protected Label Heading(string text)=>new Label{Text=text,Font=bold,AutoSize=true,Anchor=AnchorStyles.Left};
        protected static Button ActionButton(string text,int width=84,bool primary=false)
        {
            var button=new Button{Text=text,FlatStyle=FlatStyle.Flat,Size=new Size(width,30),Anchor=AnchorStyles.Left,
                BackColor=primary?Teal:Color.White,ForeColor=primary?Color.White:Ink,Cursor=Cursors.Hand};
            button.FlatAppearance.BorderColor=primary?Teal:Color.FromArgb(191,207,211);
            return button;
        }

        // Positive sizes are logical pixels, zero shares remaining space, negative fits the control.
        protected static TableLayoutPanel LayoutFor(int[] widths,params int[] heights)
        {
            var panel=new TableLayoutPanel{Dock=DockStyle.Fill,Margin=Padding.Empty,ColumnCount=widths.Length,RowCount=heights.Length};
            foreach(int w in widths)panel.ColumnStyles.Add(w==0?new ColumnStyle(SizeType.Percent,100):
                w<0?new ColumnStyle(SizeType.AutoSize):new ColumnStyle(SizeType.Absolute,w));
            foreach(int h in heights)panel.RowStyles.Add(h==0?new RowStyle(SizeType.Percent,100):new RowStyle(SizeType.Absolute,h));
            return panel;
        }

        protected SettingsWindow(string caption,int pageCount)
        {
            tabs=new Button[pageCount];pages=new Control[pageCount];
            Text=caption;Font=new Font("Microsoft YaHei UI",9);bold=new Font(Font,FontStyle.Bold);
            title=new Font(Font.FontFamily,13,FontStyle.Bold);
            AutoScaleDimensions=new SizeF(96,96);AutoScaleMode=AutoScaleMode.Dpi;
            ClientSize=new Size(824,498);MinimumSize=new Size(760,458);
            ShowInTaskbar=false;StartPosition=FormStartPosition.CenterParent;
            BackColor=Color.White;ForeColor=Ink;
            SuspendLayout();
            var root=LayoutFor(new[]{160,0},0,56);
            Controls.Add(root);
            var heights=new int[pageCount+2];heights[0]=58;
            for(int i=1;i<=pageCount;i++)heights[i]=42;
            nav=LayoutFor(new[]{0},heights);
            nav.BackColor=Paper;
            nav.Controls.Add(Caption("设置分类",Muted),0,0);
            nav.GetControlFromPosition(0,0).Margin=new Padding(20,0,0,0);
            root.Controls.Add(nav,0,0);
            content=new Panel{Dock=DockStyle.Fill,Margin=new Padding(22,0,22,10)};
            root.Controls.Add(content,1,0);
            var footer=LayoutFor(new[]{0,-1,-1},0);
            footer.Padding=new Padding(16,1,19,0);
            footer.Paint+=(s,e)=>{using(var pen=new Pen(Edge))e.Graphics.DrawLine(pen,0,0,footer.Width,0);};
            var accept=ActionButton("确定",86,true);var cancel=ActionButton("取消",86);
            cancel.DialogResult=DialogResult.Cancel;CancelButton=cancel;AcceptButton=accept;
            hint.AutoSize=false;hint.Dock=DockStyle.Fill;hint.AutoEllipsis=true;
            footer.Controls.Add(hint);footer.Controls.Add(accept);footer.Controls.Add(cancel);
            root.Controls.Add(footer,0,1);root.SetColumnSpan(footer,2);
        }

        protected void Ready()
        {
            SwitchPage(0);
            ResumeLayout(true);
        }

        protected void AddPage(int index,string id,string name,Control body,Control status=null)
        {
            var button=tabs[index]=ActionButton(name);
            button.Name="Nav"+id;button.Dock=DockStyle.Fill;button.Margin=Padding.Empty;
            button.FlatAppearance.BorderSize=0;button.FlatAppearance.MouseOverBackColor=Accent;
            button.TextAlign=ContentAlignment.MiddleLeft;button.Padding=new Padding(45,0,0,0);
            button.Paint+=(s,e)=>PaintTab(e.Graphics,button,index);
            button.Click+=(s,e)=>SwitchPage(index);
            nav.Controls.Add(button,0,index+1);
            var page=LayoutFor(new[]{0},58,0);
            pages[index]=page;page.Name=id+"Page";page.Visible=false;
            var header=LayoutFor(new[]{0,-1},0);
            var label=Heading(name);label.Font=title;
            header.Controls.Add(label);
            if(status!=null)header.Controls.Add(status);
            header.Paint+=(s,e)=>{using(var pen=new Pen(Edge))e.Graphics.DrawLine(pen,0,header.Height-1,header.Width,header.Height-1);};
            page.Controls.Add(header,0,0);page.Controls.Add(body,0,1);
            content.Controls.Add(page);
        }

        protected void SwitchPage(int index)
        {
            if(index==active || !CanLeavePage())return;
            active=index;
            for(int i=0;i<pages.Length;i++)
            {
                bool selected=i==index;
                tabs[i].BackColor=selected?Accent:Paper;
                tabs[i].ForeColor=selected?Teal:Ink;
                tabs[i].Font=selected?bold:Font;
                pages[i].Visible=selected;
            }
            hint.Text="";
            PageChanged();
        }

        protected virtual bool CanLeavePage()=>true;
        protected virtual void PageChanged()
        {
        }

        private void PaintTab(Graphics g,Button button,int index)
        {
            var state=g.Save();
            float unit=button.Height/42f;
            g.ScaleTransform(unit,unit);
            if(active==index)using(var brush=new SolidBrush(Teal))g.FillRectangle(brush,0,0,3,42);
            g.TranslateTransform(19,12);
            g.SmoothingMode=SmoothingMode.AntiAlias;
            using(var pen=new Pen(button.ForeColor,1.5f){LineJoin=LineJoin.Round})
            {
                if(button.Name=="NavPaper"){
                    g.DrawRectangle(pen,2,1,14,16);
                    g.DrawRectangle(pen,5,4,8,7);
                    g.DrawLine(pen,8,14,13,14);
                }else if(button.Name=="NavLabels"){
                    g.DrawEllipse(pen,8,1,9,9);g.DrawLine(pen,8,5.5f,17,5.5f);
                    g.DrawLines(pen,new[]{new Point(1,16),new Point(6,6),new Point(8,6)});
                    g.DrawLine(pen,9,15,17,15);
                }else if(button.Name=="NavIme"){
                    g.DrawRectangle(pen,2,4,14,9);g.DrawLine(pen,9,1,9,17);
                }else if(button.Name=="NavEditing"){
                    g.DrawLines(pen,new[]{new Point(2,6),new Point(2,3),new Point(16,3),new Point(16,6)});
                    g.DrawLine(pen,9,3,9,16);g.DrawLine(pen,5,16,13,16);
                }else if(button.Name=="NavShortcuts"){
                    g.DrawRectangle(pen,1,3,17,12);
                    for(int x=4;x<=16;x+=3){g.DrawLine(pen,x,6,x+1,6);g.DrawLine(pen,x,9,x+1,9);}
                    g.DrawLine(pen,6,12,13,12);
                }else{
                    g.DrawArc(pen,2,2,14,14,-130,336);
                    g.DrawLines(pen,new[]{new Point(4,1),new Point(4,5),new Point(8,5)});
                    g.DrawLines(pen,new[]{new Point(9,6),new Point(9,10),new Point(12,11)});
                }
            }
            g.Restore(state);
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if(disposing){bold?.Dispose();title?.Dispose();}
        }
    }
}
