using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace CadPlugins.LandscapeCad
{
    internal static class LeaderSymbols
    {
        internal static readonly string[] Codes={"m²","%%d","%%p","%%c","%","≥","≤","^1","^2","^3","^4"};
        static readonly string[] Glyphs={"m²","°","±","Φ","%","≥","≤"};
        static readonly string[] Names={"面积","角度","正负号","直径","百分号","大于等于","小于等于","一级钢","二级钢","三级钢","四级钢"};

        // Keep the typed tokens in the record. Only format the actual CAD text.
        internal static string Contents(string value)
        {
            var s=(value??"").Replace(@"\",@"\\").Replace("{",@"\{").Replace("}",@"\}");
            if(s.IndexOf('^')<0)return s;
            // MText accepts SHX codes 130–133 as Unicode escapes in a local font run.
            for(int grade=1;grade<=4;grade++)
                s=s.Replace("^"+grade,@"{\Ftssdeng.shx;\U+008"+(grade+1)+"}");
            return s;
        }

        sealed class KeyButton:Button
        {
            readonly int index;
            readonly float scale;
            internal KeyButton(int i,float scale)
            {
                this.scale=scale;
                index=i;TabStop=false;
                FlatStyle=FlatStyle.Flat;FlatAppearance.BorderSize=0;
                FlatAppearance.MouseOverBackColor=Color.FromArgb(213,232,241);
                FlatAppearance.MouseDownBackColor=Color.FromArgb(187,219,233);
                AccessibleName=Names[i]+" ("+Codes[i]+")";
                Margin=Padding.Empty;
            }
            protected override void OnPaint(PaintEventArgs e)
            {
                base.OnPaint(e);
                var g=e.Graphics;
                var ink=Color.FromArgb(26,51,63);
                if(index<Glyphs.Length){
                    using(var font=new Font("Segoe UI",Height*scale*(index==0?.60f:.70f),FontStyle.Regular,GraphicsUnit.Pixel))
                        TextRenderer.DrawText(g,Glyphs[index],font,ClientRectangle,ink,
                            TextFormatFlags.VerticalCenter|TextFormatFlags.HorizontalCenter|TextFormatFlags.NoPadding|TextFormatFlags.SingleLine);
                    return;
                }
                int grade=index-6;
                g.SmoothingMode=SmoothingMode.AntiAlias;
                float unit=Math.Min(Width,Height)*scale/32f;
                g.TranslateTransform(Width*.5f,Height*.5f);
                g.ScaleTransform(unit,unit);
                using(var stroke=new Pen(ink,1.7f)){
                    g.DrawEllipse(stroke,-6.5f,-6.5f,13,13);
                    if(grade<3)g.DrawLine(stroke,0,-10,0,10);
                    else{g.DrawLine(stroke,-2,-10, -2,10);g.DrawLine(stroke,2,-10,2,10);}
                    if(grade>=2)g.DrawLine(stroke,-6,10,6,10);
                    if(grade==4)g.DrawLine(stroke,-6,-10,6,-10);
                }
            }
        }
        internal static FlowLayoutPanel Toolbar(ToolTip hints,Action<string> insert,int step,float scale=1)
        {
            var row=new FlowLayoutPanel{WrapContents=false,Height=35,Margin=Padding.Empty,Padding=Padding.Empty};
            for(int i=0;i<Codes.Length;i++){
                string code=Codes[i];
                var key=new KeyButton(i,scale){Width=step,Height=32};
                hints.SetToolTip(key,key.AccessibleName);
                key.Click+=(s,e)=>insert(code);
                row.Controls.Add(key);
            }
            return row;
        }

        internal static void DrawTextPicker(Graphics g,Size size)
        {
            var state=g.Save();
            float unit=Math.Min(size.Width,size.Height)/32f;
            g.TranslateTransform(size.Width*.5f,size.Height*.5f);
            g.ScaleTransform(unit,unit);
            g.SmoothingMode=SmoothingMode.AntiAlias;
            using(var ink=new Pen(Color.FromArgb(26,51,63),1.6f){LineJoin=LineJoin.Round})
            using(var arrow=new SolidBrush(Color.FromArgb(0,118,137))){
                g.DrawLines(ink,new[]{new PointF(7,-2),new PointF(7,-8),new PointF(-8,-8),new PointF(-8,7),new PointF(-2,7)});
                g.DrawLine(ink,-5,-4,3,-4);
                g.DrawLine(ink,-1,-4,-1,4);
                g.FillPolygon(arrow,new[]{new PointF(1,0),new PointF(10,4),new PointF(6,5),new PointF(9,8),
                    new PointF(7,10),new PointF(4,6),new PointF(3,9)});
            }
            g.Restore(state);
        }

        internal static void DrawIndex(Graphics g,Size size,int variant,bool selected)
        {
            // All four tiles share a common grid and a single stroke width.
            var state=g.Save();
            float unit=Math.Min(size.Width/40f,size.Height/44f);
            g.TranslateTransform((size.Width-40*unit)*.5f,(size.Height-44*unit)*.5f);
            g.ScaleTransform(unit,unit);
            g.SmoothingMode=SmoothingMode.AntiAlias;
            using(var pen=new Pen(Color.FromArgb(93,243,139),1.45f){LineJoin=LineJoin.Miter,StartCap=LineCap.Round,EndCap=LineCap.Round}){
                g.DrawEllipse(pen,19,6,16,16);
                g.DrawLine(pen,13,14,35,14);
                g.DrawLine(pen,27,9,27,11);
                g.DrawLine(pen,24,18,30,18);
                g.DrawLine(pen,13,14,13,variant==0?34:24);
                if(variant==0)g.FillEllipse(Brushes.LightGreen,11,32,4,4);
                if(variant==1)g.DrawEllipse(pen,6.5f,24,13,13);
                if(variant==2)g.DrawRectangle(pen,5,24,16,12);
                if(variant==3){
                    using(var p=new GraphicsPath()){
                        p.AddArc(5,24,8,8,180,90);p.AddArc(13,24,8,8,270,90);
                        p.AddArc(13,28,8,8,0,90);p.AddArc(5,28,8,8,90,90);
                        p.CloseFigure();g.DrawPath(pen,p);
                    }
                }
            }
            g.Restore(state);
            if(selected)using(var frame=new Pen(Color.FromArgb(246,65,56),2){Alignment=PenAlignment.Inset})
                g.DrawRectangle(frame,0,0,size.Width-1,size.Height-1);
        }
    }
}
