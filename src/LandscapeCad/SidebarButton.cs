using System;
using System.Drawing;
using System.Windows.Forms;

namespace CadPlugins.LandscapeCad
{
    // Keep a real Button for keyboard navigation, accessibility and IME status updates.
    internal sealed class SidebarButton : Button
    {
        private const TextFormatFlags Metrics = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix;
        private readonly Font normal, small, narrow;
        private readonly int group;
        private readonly string command;
        private bool active;
        private bool hover, pressed;
        private int inset, textLeft, textRight, lineHeight;
        private bool Header => command == null;
        private TextFormatFlags CaptionFormat => Metrics | (Header ? TextFormatFlags.SingleLine : TextFormatFlags.WordBreak);
        private bool ShortHeader => Header && Width<Px(74);
        private string Caption => Header ? Text.Substring(2) : Text;
        private int Px(int value) => (int)Math.Round(value * DeviceDpi / 96d);
        private const int LeftMargin=5, IconSize=16, Gap=4;

        internal static int CaptionWidth(string text,Font font) =>
            TextRenderer.MeasureText(text,font,Size.Empty,Metrics|TextFormatFlags.SingleLine).Width;

        internal static int PreferredMenuWidth(int longest,int glyphWidth,int dpi) =>
            Sidebar.Scaled(LeftMargin,dpi)+Sidebar.Scaled(IconSize,dpi)+Sidebar.Scaled(Gap,dpi)
            +longest+(int)Math.Round(1.5*glyphWidth);

        internal SidebarButton(string title, int section, string key, bool expanded, Font body, Font smaller, Font smallest)
        {
            group=section;
            command=key;
            active=expanded;
            SetStyle(ControlStyles.OptimizedDoubleBuffer|ControlStyles.AllPaintingInWmPaint|ControlStyles.Opaque,true);
            normal=body;
            small=smaller;
            narrow=smallest;
            FlatStyle=FlatStyle.Flat;
            FlatAppearance.BorderSize=0;
            Dock=DockStyle.Top;
            Margin=Padding.Empty;
            UseMnemonic=false;
            Text=title;
            ForeColor=Color.Black;
            BackColor=active ? SidebarIcons.HeaderColor(group,false,false) : Header ? Color.FromArgb(240,244,247) : Color.White;
            SizeChanged += (s,e) => Fit();
            TextChanged += (s,e) => Fit();
            HandleCreated += (s,e) => Fit();
            DpiChangedAfterParent += (s,e) => Fit();
            Fit();
        }

        internal void SetExpanded(bool value)
        {
            if(!Header||active==value)return;
            active=value;
            BackColor=active?SidebarIcons.HeaderColor(group,false,false):Color.FromArgb(240,244,247);
            Text=(active?"− ":"+ ")+Caption;
        }

        private void Fit()
        {
            if(Width < 20 || IsDisposed || Disposing) return;
            bool tight=Width<Px(93);
            var size=Px(ShortHeader ? 12 : tight ? 14 : IconSize);
            if(Image == null || Image.Width != size)
            {
                var previous=Image;
                Image=SidebarIcons.Create(group,command,size);
                previous?.Dispose();
            }
            inset=Px(tight ? 2 : LeftMargin);
            textLeft=inset+size+Px(ShortHeader ? 1 : tight ? 2 : Gap);
            textRight=Width-Px(ShortHeader ? 9 : Header ? 14 : 2);
            int space=Math.Max(1,textRight-textLeft);
            var caption=Caption;
            Font=CaptionWidth(caption,normal)<=space ? normal : CaptionWidth(caption,small)<=space ? small : narrow;
            lineHeight=TextRenderer.MeasureText(caption,Font,new Size(space,int.MaxValue),CaptionFormat).Height;
            Height=Math.Max(Px(Header ? 25 : 21),lineHeight+Px(3));
            Invalidate();
        }

        protected override void OnMouseEnter(EventArgs e){base.OnMouseEnter(e); hover=true; Invalidate();}
        protected override void OnMouseLeave(EventArgs e){base.OnMouseLeave(e); hover=pressed=false; Invalidate();}
        protected override void OnMouseDown(MouseEventArgs e){base.OnMouseDown(e); pressed=true; Invalidate();}
        protected override void OnMouseUp(MouseEventArgs e){pressed=false; Invalidate(); base.OnMouseUp(e);}

        protected override void OnPaint(PaintEventArgs e)
        {
            var g=e.Graphics;
            g.Clear(active ? SidebarIcons.HeaderColor(group,hover,pressed) :
                pressed ? SidebarIcons.Tint(group,55) : hover ? SidebarIcons.Tint(group,23) : BackColor);
            if(Image==null) return;
            if(Header)
            {
                using(var pen=new Pen(SidebarIcons.ColorFor(group),Math.Max(1,Px(1))))
                {
                    if(active)using(var stripe=pen.Brush)g.FillRectangle(stripe,0,0,Px(3),Height);
                    int x=Width-Px(ShortHeader ? 5 : 8),y=Height/2,d=Px(ShortHeader ? 2 : 3);
                    g.DrawLine(pen,x-d,y,x+d,y);
                    if(!active) g.DrawLine(pen,x,y-d,x,y+d);
                }
            }
            g.DrawImageUnscaled(Image,inset,(Height-Image.Height)/2);
            var bounds=new Rectangle(textLeft,(Height-lineHeight)/2,Math.Max(1,textRight-textLeft),lineHeight);
            // Avoid ClearType colour fringes on small labels in a docked CAD palette.
            g.TextRenderingHint=System.Drawing.Text.TextRenderingHint.SingleBitPerPixelGridFit;
            TextRenderer.DrawText(g,Caption,Font,bounds,Color.Black,CaptionFormat);
            if(Focused && ShowFocusCues)ControlPaint.DrawFocusRectangle(g,Rectangle.Inflate(ClientRectangle,-1,-1));
        }

        protected override void Dispose(bool disposing)
        {
            if(disposing) { var icon=Image; Image=null; icon?.Dispose(); }
            base.Dispose(disposing);
        }
    }
}
