using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Windows.Forms;

namespace CadPlugins.LandscapeCad
{
    internal enum ProjectIcon
    {
        Folder, Drawing, Frame, Number, Refresh, Directory, Print, Clear, History, Calendar, PrintStyle,
        SystemSettings, DrawingSettings, Editing, Shortcuts, Ime, Updates, Paper, Labels, About, Landscape
    }

    internal static class ProjectIcons
    {
        // Draw at four times the output resolution so fine strokes remain smooth
        // in the native tree's 32-bit image list, including the selected state.
        internal static ImageList Create(int size)
        {
            var images=new ImageList{ColorDepth=ColorDepth.Depth32Bit,ImageSize=new Size(size,size)};
            foreach(var icon in new[]{ProjectIcon.Folder,ProjectIcon.Drawing,ProjectIcon.Frame,ProjectIcon.Number})
                images.Images.Add(icon.ToString(),Draw(icon,size));
            return images;
        }

        internal static GraphicsPath Round(float x,float y,float w,float h,float r)
        {
            var path=new GraphicsPath();
            float d=r*2;
            path.AddArc(x,y,d,d,180,90);
            path.AddArc(x+w-d,y,d,d,270,90);
            path.AddArc(x+w-d,y+h-d,d,d,0,90);
            path.AddArc(x,y+h-d,d,d,90,90);
            path.CloseFigure();
            return path;
        }

        internal static Bitmap Draw(ProjectIcon icon,int size)
        {
            var bitmap=new Bitmap(size,size,PixelFormat.Format32bppArgb);
            using(var large=new Bitmap(size*4,size*4,PixelFormat.Format32bppPArgb))
            using(var g=Graphics.FromImage(large))
            using(var white=new Pen(Color.White,2.1f){LineJoin=LineJoin.Round,StartCap=LineCap.Round,EndCap=LineCap.Round})
            {
                g.SmoothingMode=SmoothingMode.AntiAlias;
                g.ScaleTransform(large.Width/24f,large.Height/24f);
                void Finish(GraphicsPath path,int light,int dark)
                {
                    using(var fill=new LinearGradientBrush(path.GetBounds(),Color.FromArgb(light|unchecked((int)0xFF000000)),
                        Color.FromArgb(dark|unchecked((int)0xFF000000)),90f))
                    using(var shine=new Pen(Color.FromArgb(95,255,255,255),.8f){LineJoin=LineJoin.Round}){
                        g.FillPath(fill,path);
                        g.DrawPath(shine,path);
                    }
                }
                void Surface(float x,float y,float w,float h,float r,int light,int dark)
                {
                    using(var path=Round(x,y,w,h,r))Finish(path,light,dark);
                }
                void Line(float x,float y,float a,float b)=>g.DrawLine(white,x,y,a,b);
                switch(icon)
                {
                    case ProjectIcon.SystemSettings:
                        // Wide teeth and two concentric hubs stay distinct in the 14 px narrow menu.
                        using(var gear=new GraphicsPath())
                        {
                            PointF Polar(double degrees,float r)
                            {
                                double a=degrees*Math.PI/180;
                                return new PointF(12+r*(float)Math.Cos(a),12+r*(float)Math.Sin(a));
                            }
                            for(int a=0;a<360;a+=45){
                                gear.AddLine(Polar(a-16,9),Polar(a-11,11.35f));
                                gear.AddArc(.65f,.65f,22.7f,22.7f,a-11,22);
                                gear.AddLine(Polar(a+11,11.35f),Polar(a+16,9));
                                gear.AddArc(3,3,18,18,a+16,13);
                            }
                            gear.CloseFigure();
                            Finish(gear,0x65baff,0x1c52cd);
                        }
                        Surface(5.5f,5.5f,13,13,6.5f,0x1b57c6,0x80c6ff);
                        g.FillEllipse(Brushes.White,6.5f,6.5f,11,11);
                        Surface(9,9,6,6,3,0x3986ee,0x1543bb);
                        break;
                    case ProjectIcon.DrawingSettings:
                        Surface(1,2,19,20,4,0x3ddccd,0x008787);
                        white.Width=1.8f;
                        Line(5,16,5,6);Line(5,6,13,6);Line(5,11,9,11);Line(9,11,9,14);
                        using(var pencil=new GraphicsPath()){
                            pencil.AddPolygon(new[]{new PointF(9,21),new PointF(10,16),new PointF(19,7),
                                new PointF(23,11),new PointF(14,20)});
                            using(var border=new Pen(Color.FromArgb(0,119,125),1.7f){LineJoin=LineJoin.Round})g.DrawPath(border,pencil);
                            Finish(pencil,0xffdf62,0xf68b0b);
                        }
                        g.FillPolygon(Brushes.White,new[]{new Point(9,21),new Point(10,16),new Point(14,20)});
                        white.Width=1.4f;Line(17,9,21,13);
                        break;
                    case ProjectIcon.Editing:
                        Surface(1.5f,1.5f,21,21,5.5f,0xff9082,0xe63158);
                        white.Width=2.4f;
                        Line(5.5f,8,5.5f,6.5f);Line(5.5f,6.5f,14,6.5f);Line(14,6.5f,14,8);
                        Line(9.75f,7,9.75f,17.5f);Line(7.75f,17.5f,11.75f,17.5f);
                        white.Width=1.45f;
                        Line(18,5.5f,18,18.5f);Line(16.8f,5.5f,19.2f,5.5f);Line(16.8f,18.5f,19.2f,18.5f);
                        break;
                    case ProjectIcon.Shortcuts:
                        Surface(.5f,5,23,16,4,0x7a4cdc,0x4b25b8);
                        Surface(.5f,3.5f,23,16,4,0xc19aff,0x7941ec);
                        for(int x=0;x<4;x++)
                            for(int y=0;y<2;y++)
                                Line(5+x*4.4f,7.8f+y*3.9f,5.9f+x*4.4f,7.8f+y*3.9f);
                        Line(7.5f,15.6f,16.5f,15.6f);
                        break;
                    case ProjectIcon.Ime:
                        using(var bubble=new GraphicsPath()){
                            bubble.AddArc(1,1.5f,12,12,180,90);bubble.AddArc(11,1.5f,12,12,270,90);
                            bubble.AddArc(11,8,12,12,0,90);
                            bubble.AddLine(11,20,6,23);bubble.AddLine(6,23,6,20);
                            bubble.AddArc(1,10,10,10,90,90);bubble.CloseFigure();
                            Finish(bubble,0x7ce879,0x0aaa60);
                        }
                        white.Width=1.95f;
                        g.DrawRectangle(white,6.5f,7.5f,11,6.5f);Line(12,4.8f,12,17.2f);
                        break;
                    case ProjectIcon.About:
                        Surface(1,1,22,22,11,0x8b9eff,0x5541ca);
                        g.FillEllipse(Brushes.White,10.35f,5,3.3f,3.3f);
                        white.Width=2.4f;
                        Line(10,11,12,11);Line(12,11,12,18);Line(9.8f,18,14.2f,18);
                        break;
                    case ProjectIcon.Landscape:
                        Surface(1,1,22,22,5.5f,0x24cba2,0x006563);
                        g.FillEllipse(Brushes.White,14.5f,5,3.7f,3.7f);
                        white.Width=1.45f;
                        Line(4.8f,15,10,7);Line(10,7,16.7f,17.3f);
                        Line(13.3f,12,15.3f,10.8f);Line(15.3f,10.8f,19.4f,17.3f);
                        Line(5,17.3f,19.4f,17.3f);
                        break;
                    case ProjectIcon.Updates:
                        Surface(1,1,22,22,11,0x63ccff,0x2262e4);
                        white.Width=2.45f;
                        Line(12,6,12,15);Line(7.5f,10.5f,12,6);Line(12,6,16.5f,10.5f);
                        white.Width=1.75f;Line(7.5f,18.3f,16.5f,18.3f);
                        break;
                    case ProjectIcon.Paper:
                        Surface(1,4,17.5f,19,3.5f,0xffda60,0xf39009);
                        Surface(4.5f,1,18,20,3.5f,0x67bdff,0x255ee5);
                        white.Width=2.15f;
                        Line(9.5f,13,13.5f,5.5f);Line(13.5f,5.5f,17.5f,13);Line(11,11,16,11);
                        white.Width=1.65f;Line(9,17,18,17);
                        break;
                    case ProjectIcon.Labels:
                        Surface(1.5f,1.5f,21,21,5.5f,0xffc84c,0xf37212);
                        g.FillEllipse(Brushes.White,3.8f,12,4.6f,4.6f);
                        Line(6,14,10,9);Line(10,9,13,9);
                        g.DrawEllipse(white,13,5.8f,6.4f,6.4f);
                        white.Width=1.7f;
                        Line(5.5f,18.5f,8,18.5f);Line(11,18.5f,13.5f,18.5f);Line(16.5f,18.5f,19,18.5f);
                        break;
                    case ProjectIcon.Folder:
                        Surface(1,3,11,10,3,0xffca43,0xe88308);
                        Surface(1,5,22,17,4,0xffba25,0xdb6b00);
                        Surface(3,8,18,11,2,0xfff9ce,0xffde85);
                        Surface(1,10,22,12,3,0xffcf48,0xff8a05);
                        Line(5,14,10,14);
                        break;
                    case ProjectIcon.Drawing:
                        using(var red=new LinearGradientBrush(new Rectangle(2,1,20,22),Color.FromArgb(255,87,94),Color.FromArgb(182,0,42),90f))
                            g.FillPolygon(red,new[]{new PointF(1,21),new PointF(10,2),new PointF(15,2),
                                new PointF(23,21),new PointF(17,21),new PointF(12,8),new PointF(9.8f,14),
                                new PointF(13,14),new PointF(14.7f,18),new PointF(8,18),new PointF(7,21)});
                        break;
                    case ProjectIcon.Frame:
                        using(var edge=new Pen(Color.FromArgb(0,148,136),2.4f){LineJoin=LineJoin.Round}){
                            g.DrawRectangle(edge,2,5,20,14);
                            g.DrawLines(edge,new[]{new Point(11,19),new Point(11,14),new Point(21,14)});
                        }
                        break;
                    case ProjectIcon.Number:
                        white.Color=Color.FromArgb(124,74,211);white.Width=3;
                        Line(10,4,7,20);Line(17,4,14,20);Line(5,9,20,9);Line(4,15,19,15);
                        break;
                    case ProjectIcon.Refresh:
                        white.Color=Color.FromArgb(0,155,133);white.Width=2.9f;
                        g.DrawArc(white,4,4,16,16,10,305);
                        Line(19,3,19,8);Line(19,8,13.5f,8);
                        break;
                    case ProjectIcon.Directory:
                        white.Color=Color.FromArgb(43,112,210);white.Width=2.8f;
                        for(int i=5;i<=19;i+=7){Line(3,i,4,i);Line(9,i,21,i);}
                        break;
                    case ProjectIcon.Calendar:
                        Surface(2,4,20,18,4,0xff9756,0xe45334);
                        Line(7,2,7,6);Line(17,2,17,6);
                        Line(5,9,19,9);
                        for(int x=7;x<=17;x+=5){Line(x,13,x+1,13);Line(x,17,x+1,17);}
                        break;
                    case ProjectIcon.PrintStyle:
                        // A style sheet with ink samples and a pencil. The dark keyline
                        // keeps the pencil distinct on both paper and the button face.
                        using(var page=Round(2,1.8f,15.4f,19.6f,1.6f))
                        using(var outline=new Pen(Color.FromArgb(43,74,109),1.55f){LineJoin=LineJoin.Round})
                        using(var body=new SolidBrush(Color.FromArgb(255,190,56))){
                            g.FillPath(Brushes.White,page);
                            g.DrawPath(outline,page);
                            white.Width=2.1f;
                            white.Color=Color.FromArgb(32,112,198);Line(5.5f,6,13.7f,6);
                            white.Color=Color.FromArgb(21,139,118);Line(5.5f,10,11.5f,10);
                            white.Color=Color.FromArgb(202,65,58);Line(5.5f,14,8,14);
                            var pencil=new[]{new PointF(8.7f,22),new PointF(9.8f,17.2f),new PointF(19.1f,7.9f),
                                new PointF(22.8f,11.6f),new PointF(13.5f,20.9f)};
                            g.FillPolygon(body,pencil);g.DrawPolygon(outline,pencil);
                            g.DrawLine(outline,16.9f,10.1f,20.6f,13.8f);
                            g.DrawLine(outline,9.8f,17.2f,13.5f,20.9f);
                        }
                        break;
                    case ProjectIcon.Print:
                        white.Color=Color.FromArgb(118,79,202);
                        g.DrawRectangle(white,6,2,12,6);
                        Surface(1,7,22,11,3,0xa27bff,0x6940c6);
                        g.FillRectangle(Brushes.White,6,14,12,7);
                        g.DrawRectangle(white,6,14,12,7);
                        g.FillEllipse(Brushes.White,17,9,2.5f,2.5f);
                        break;
                    case ProjectIcon.Clear:
                        white.Color=Color.FromArgb(228,69,73);white.Width=2.5f;
                        g.DrawPolygon(white,new[]{new Point(2,14),new Point(14,2),new Point(22,10),new Point(12,20),new Point(8,20)});
                        Line(8,8,16,16);Line(10,20,21,20);
                        break;
                    case ProjectIcon.History:
                        white.Color=Color.FromArgb(63,121,211);white.Width=2.45f;
                        g.DrawArc(white,4,3,17,18,205,314);
                        Line(2,4,3.5f,9);Line(3.5f,9,8,8);Line(12.5f,7,12.5f,12);Line(12.5f,12,16,14.5f);
                        break;
                }
                using(var output=Graphics.FromImage(bitmap))
                {
                    output.InterpolationMode=InterpolationMode.HighQualityBicubic;
                    output.PixelOffsetMode=PixelOffsetMode.HighQuality;
                    output.DrawImage(large,0,0,size,size);
                }
            }
            return bitmap;
        }
    }
}
