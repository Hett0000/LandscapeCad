using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Windows.Forms;

namespace CadPlugins.LandscapeCad
{
    internal enum ProjectIcon { Folder, Drawing, Frame, Number, Refresh, Directory, Print, Clear, History, Calendar, PrintStyle }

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
                void Surface(float x,float y,float w,float h,float r,int light,int dark)
                {
                    var area=new RectangleF(x,y,w,h);
                    using(var path=Round(x,y,w,h,r))
                    using(var fill=new LinearGradientBrush(area,Color.FromArgb(light|unchecked((int)0xFF000000)),
                        Color.FromArgb(dark|unchecked((int)0xFF000000)),90f))
                    using(var shine=new Pen(Color.FromArgb(95,255,255,255),.8f)){
                        g.FillPath(fill,path);
                        g.DrawPath(shine,path);
                    }
                }
                void Line(float x,float y,float a,float b)=>g.DrawLine(white,x,y,a,b);
                switch(icon)
                {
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
