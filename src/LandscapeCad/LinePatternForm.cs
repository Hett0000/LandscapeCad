using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;
using CadApp=Autodesk.AutoCAD.ApplicationServices.Application;

namespace CadPlugins.LandscapeCad
{
    internal sealed class LinePatternTile : Control
    {
        internal LinePattern Pattern;
        internal bool Chosen,Caption;
        internal LinePatternTile(LinePattern pattern,bool caption)
        {
            DoubleBuffered=true;
            SetStyle(ControlStyles.StandardDoubleClick | ControlStyles.ResizeRedraw,true);
            Caption=caption;
            Pattern=pattern;
            Cursor=Cursors.Hand;
            AccessibleRole=AccessibleRole.PushButton;
            AccessibleName=pattern.Name;
            TabStop=true;
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if(e.KeyCode==Keys.Space || e.KeyCode==Keys.Enter)
            { e.Handled=true; e.SuppressKeyPress=true; OnClick(EventArgs.Empty); }
            else base.OnKeyDown(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g=e.Graphics;
            int w=Width,h=Height-(Caption?22:0);
            if(w<10 || h<10) return;
            g.FillRectangle(Brushes.Black,0,0,w,h);
            int count=Math.Min(Pattern.Samples,Math.Max(1,w/6));
            double scale=Math.Min((h-5)*.82,(w-6)*.84/(count*Pattern.Aspect));
            double pitch=scale*Pattern.Aspect;
            double left=(w-count*pitch)/2, bottom=(h+scale)/2;
            g.SmoothingMode=SmoothingMode.AntiAlias;
            using(var pen=new Pen(Color.White,Caption?1.55f:1.35f)
                { StartCap=LineCap.Round,EndCap=LineCap.Round,LineJoin=LineJoin.Round })
            {
                foreach(var path in Pattern.Strokes)
                {
                    var pts=new PointF[path.Length];
                    for(int k=0;k<count;k++)
                    {
                        for(int i=0;i<pts.Length;i++) pts[i]=new PointF((float)(left+(k+path[i].X)*pitch),
                            (float)(bottom-path[i].Y*scale));
                        g.DrawLines(pen,pts);
                    }
                }
            }
            g.SmoothingMode=SmoothingMode.None;
            if(Caption)
            {
                g.FillRectangle(Chosen?Brushes.White:Brushes.WhiteSmoke,0,h,w,22);
                TextRenderer.DrawText(g,Pattern.Name,Font,new Rectangle(3,h,w-6,21),Color.Black,
                    TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter|TextFormatFlags.EndEllipsis);
            }
            ControlPaint.DrawBorder(g,ClientRectangle,Chosen?Color.Red:Color.Silver,ButtonBorderStyle.Solid);
            if(Chosen && Caption) g.DrawRectangle(Pens.Red,1,1,w-3,Height-3);
        }
    }

    internal sealed class LinePatternGallery : Form
    {
        private readonly TreeView tree=new TreeView { Dock=DockStyle.Fill,HideSelection=false };
        private readonly Panel grid=new Panel { Dock=DockStyle.Fill,AutoScroll=true };
        private readonly LinePatternTile[] tiles;
        internal LinePattern Selected { get; private set; }

        internal LinePatternGallery(LinePattern[] patterns,LinePattern current)
        {
            Text="线图案";
            StartPosition=FormStartPosition.CenterParent;
            Font=new Font("Microsoft YaHei UI",9);
            AutoScaleMode=AutoScaleMode.None;
            ShowInTaskbar=false;
            MinimumSize=new Size(660,430);
            var screen=Screen.FromPoint(Cursor.Position).WorkingArea;
            Size=new Size(Math.Min(1880,screen.Width-32),Math.Min(1030,screen.Height-36));
            Padding=new Padding(10,7,10,6);
            var footer=new FlowLayoutPanel { Dock=DockStyle.Bottom,Height=36,FlowDirection=FlowDirection.RightToLeft,Padding=new Padding(0,4,0,0) };
            var ok=new Button { Text="确定",DialogResult=DialogResult.OK };
            var cancel=new Button { Text="取消",DialogResult=DialogResult.Cancel };
            footer.Controls.Add(cancel);footer.Controls.Add(ok);
            AcceptButton=ok;CancelButton=cancel;
            var types=new GroupBox { Text="类型", Dock=DockStyle.Left,Width=Math.Min(210,Width/5),Padding=new Padding(6,4,6,6) };
            types.Controls.Add(tree);
            var choices=new GroupBox { Text="参数",Dock=DockStyle.Fill,Padding=new Padding(6,4,6,6) };
            choices.Controls.Add(grid);
            Controls.Add(choices);
            Controls.Add(types);
            Controls.Add(footer);
            var root=tree.Nodes.Add("线图案");
            tiles=patterns.Select(p=>new LinePatternTile(p,true)).ToArray();
            foreach(var tile in tiles)
            {
                var node=root.Nodes.Add(tile.Pattern.Name);
                node.Tag=tile;
                tile.Click+=(s,e)=>tree.SelectedNode=node;
                tile.DoubleClick+=(s,e)=>{ tree.SelectedNode=node;DialogResult=DialogResult.OK; };
                tile.Enter+=(s,e)=>tree.SelectedNode=node;
                grid.Controls.Add(tile);
            }
            tree.AfterSelect+=(s,e)=>{
                if(!(e.Node.Tag is LinePatternTile chosen)) return;
                Selected=chosen.Pattern;
                foreach(var tile in tiles)
                {
                    bool active=tile==chosen;
                    if(active!=tile.Chosen){tile.Chosen=active;tile.Invalidate();}
                }
                grid.ScrollControlIntoView(chosen);
            };
            tree.NodeMouseDoubleClick+=(s,e)=>{if(e.Node.Tag!=null)DialogResult=DialogResult.OK;};
            root.Expand();
            grid.SizeChanged+=(s,e)=>Arrange();
            int index=Math.Max(0,Array.IndexOf(patterns,current));
            Selected=tiles[index].Pattern;
            tiles[index].Chosen=true;
            tree.SelectedNode=root.Nodes[index];
            Shown+=(s,e)=>{Arrange();grid.ScrollControlIntoView(tiles.First(t=>t.Chosen));};
        }

        private void Arrange()
        {
            if(tiles.Length==0 || grid.Width<100 || grid.Height<100) return;
            grid.SuspendLayout();
            try
            {
                int cols=Math.Min(6,Math.Max(1,grid.Width/178));
                int rows=(tiles.Length+cols-1)/cols;
                int h=Math.Max(106,Math.Min(186,grid.Height/Math.Max(5,rows)));
                int w=(grid.Width-(h*rows>grid.Height ? SystemInformation.VerticalScrollBarWidth : 0))/cols;
                var scroll=grid.AutoScrollPosition;
                for(int i=0;i<tiles.Length;i++)
                    tiles[i].SetBounds(scroll.X+i%cols*w+2,scroll.Y+i/cols*h+2,w-4,h-4);
            }
            finally { grid.ResumeLayout(); }
        }
    }

    internal sealed class LinePatternForm : Form
    {
        private readonly LinePatternTile preview;
        private readonly TextBox width=new TextBox { Name="PatternWidth",TextAlign=HorizontalAlignment.Left };
        internal LinePattern Pattern=>preview.Pattern;
        internal int Baseline { get; private set; }
        internal double BandWidth { get; private set; }
        internal bool DrawPath { get; private set; }

        internal LinePatternForm(LinePattern[] patterns,LinePattern current,double initial,int position,bool edit=false)
        {
            Text="线图案";
            Font=new Font("Microsoft YaHei UI",9);
            AutoScaleMode=AutoScaleMode.None;
            StartPosition=FormStartPosition.CenterParent;
            ShowInTaskbar=MaximizeBox=MinimizeBox=false;
            FormBorderStyle=FormBorderStyle.FixedDialog;
            ClientSize=new Size(188,148);
            preview=new LinePatternTile(current,false){Name="PatternPreview"};
            preview.SetBounds(10,10,168,34);
            Controls.Add(preview);
            preview.Click+=(s,e)=>{
                using(var gallery=new LinePatternGallery(patterns,Pattern))
                {
                    if(CadApp.ShowModalDialog(this,gallery,false)!=DialogResult.OK) return;
                    preview.Pattern=gallery.Selected;
                    preview.AccessibleName=Pattern.Name;
                    preview.Invalidate();
                }
            };
            var side=new GroupBox { Text="基线位置" };
            side.SetBounds(10,47,70,94);
            Controls.Add(side);
            Baseline=position;
            var names=new[]{"中间","左边","右边"};
            for(int i=0;i<3;i++)
            {
                int index=i;
                var radio=new RadioButton{Text=names[i],Checked=i==position,AutoSize=true};
                radio.Location=new Point(9,20+23*i);
                radio.CheckedChanged+=(s,e)=>{if(radio.Checked)Baseline=index;};
                side.Controls.Add(radio);
            }
            Controls.Add(new Label { Text="宽度",AutoSize=true,Location=new Point(86,58) });
            width.SetBounds(124,55,54,24);
            width.Text=initial.ToString("G");
            Controls.Add(width);
            Button ActionButton(string caption,int top,bool draw)
            {
                var button=new Button { Text=caption };
                button.SetBounds(86,top,92,26);
                button.Click+=(s,e)=>{
                    if(!double.TryParse(width.Text,out double value) || !(value>1e-8) || double.IsInfinity(value))
                    {
                        MessageBox.Show(this,"宽度须为正数。",Text);
                        width.Focus();width.SelectAll();return;
                    }
                    BandWidth=value;
                    DrawPath=draw;
                    DialogResult=DialogResult.OK;
                };
                Controls.Add(button);return button;
            }
            AcceptButton=ActionButton(edit?"确定":"选择路径",84,false);
            if(edit)
            {
                var cancel=new Button {Text="取消",DialogResult=DialogResult.Cancel};
                cancel.SetBounds(86,113,92,26);
                Controls.Add(cancel);CancelButton=cancel;
            }
            else ActionButton("动态绘制",113,true);
            Shown+=(s,e)=>{width.Focus();width.SelectAll();};
            KeyPreview=true;
            KeyDown+=(s,e)=>{ if(e.KeyCode==Keys.Escape) DialogResult=DialogResult.Cancel; };
        }
    }
}
