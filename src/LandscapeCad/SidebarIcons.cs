using System;
using System.Drawing;
using System.Drawing.Drawing2D;

namespace CadPlugins.LandscapeCad
{
    internal static class SidebarIcons
    {
        // 16-unit drawing grid. The accent belongs to the section, the glyph to the command.
        private static readonly Color[] Colors={
            Color.FromArgb(73,98,125),Color.FromArgb(26,128,72),Color.FromArgb(0,128,134),
            Color.FromArgb(98,84,181),Color.FromArgb(180,92,19),Color.FromArgb(35,101,189),
            Color.FromArgb(121,67,166)
        };
        private static readonly string[] Headers={"Settings","Tree","Leaves","Gallery","Pavers","Tools","Sheets"};
        internal static Color ColorFor(int group)=>Colors[group];
        internal static Color HeaderColor(int group,bool hover,bool pressed)
        {
            return Tint(group,pressed ? 100 : hover ? 82 : 65);
        }
        internal static Color Tint(int group,int strength)
        {
            var c=Colors[group];
            return Color.FromArgb(255-(255-c.R)*strength/255,255-(255-c.G)*strength/255,255-(255-c.B)*strength/255);
        }

        internal static Bitmap Create(int group,string command,int size)
        {
            var bitmap=new Bitmap(size,size);
            var line=Colors[group];
            using(var g=Graphics.FromImage(bitmap))
            using(var ink=new Pen(line,1.35f){LineJoin=LineJoin.Round,StartCap=LineCap.Round,EndCap=LineCap.Round})
            using(var fill=new SolidBrush(Tint(group,55)))
            using(var solid=new SolidBrush(line))
            {
                g.SmoothingMode=SmoothingMode.AntiAlias;
                g.ScaleTransform(size/16f,size/16f);
                g.TranslateTransform(.5f,.5f);
                Point[] Points(int[] values)
                {
                    var points=new Point[values.Length/2];
                    for(int i=0;i<points.Length;i++) points[i]=new Point(values[2*i],values[2*i+1]);
                    return points;
                }
                void L(params int[] xy)=>g.DrawLines(ink,Points(xy));
                void Shape(params int[] xy){var p=Points(xy);g.FillPolygon(fill,p);g.DrawPolygon(ink,p);}
                void Box(int x,int y,int w,int h){g.FillRectangle(fill,x,y,w,h);g.DrawRectangle(ink,x,y,w,h);}
                void Ring(int x,int y,int d){g.FillEllipse(fill,x,y,d,d);g.DrawEllipse(ink,x,y,d,d);}
                void Dot(int x,int y)=>g.FillEllipse(solid,x-1.55f,y-1.55f,3.1f,3.1f);
                void Tick(){L(7,11,10,14,14,8);}
                void Search(){Ring(6,6,6);L(11,11,14,14);}
                void Plus(){L(9,11,15,11);L(12,8,12,14);}
                void Update(){g.DrawArc(ink,7,7,7,7,-60,285);L(7,7,7,10,10,10);}
                void Table(){Box(1,2,13,11);L(1,5,14,5);L(1,9,14,9);L(5,5,5,13);}
                void Grid(){Box(2,2,11,11);L(6,2,6,13);L(10,2,10,13);L(2,6,13,6);L(2,10,13,10);}
                void Cube(){Shape(2,4,8,1,14,4,14,11,8,14,2,11);L(2,4,8,7,14,4);L(8,7,8,14);}
                void Leader(){L(6,10,10,5,14,5);L(11,2,14,2);}
                void Sliders(){L(1,3,14,3);L(1,8,14,8);L(1,13,14,13);Ring(3,1,4);Ring(9,6,4);Ring(5,11,4);}
                void Picture(){Box(1,2,13,11);Ring(4,4,2);L(1,12,5,8,7,10,11,6,14,10);}
                void Axes(){L(2,1,2,13,14,13);Dot(6,10);Dot(11,10);}
                void Page(){Shape(2,1,10,1,14,5,14,14,2,14);L(10,1,10,5,14,5);}
                void Frame(){L(1,5,1,1,5,1);L(10,1,14,1,14,5);L(1,10,1,14,5,14);L(10,14,14,14,14,10);}
                var key=command??Headers[group];
                if(key.StartsWith("LANDCAD_",StringComparison.Ordinal))key=key.Substring(8);
                switch(key)
                {
                    case "Settings":
                        for(int i=0;i<8;i++){
                            double a=i*Math.PI/4;
                            g.DrawLine(ink,7.5f,7.5f,7.5f+6.6f*(float)Math.Cos(a),7.5f+6.6f*(float)Math.Sin(a));
                        }
                        Ring(2,2,11);Ring(5,5,5);break;
                    case "SYSTEM":Box(1,2,13,9);L(8,11,8,14);L(5,14,11,14);L(4,5,6,7,4,9);L(8,8,11,8);break;
                    case "Tree": Ring(2,1,11);L(8,14,8,6);L(5,7,8,10,11,7);break;
                    case "Leaves":
                        g.FillPie(fill,1,5,7,7,0,360);g.DrawBezier(ink,8,12,8,5,5,5,1,5);
                        g.DrawBezier(ink,1,5,1,11,3,12,8,12);g.DrawBezier(ink,8,10,7,3,10,2,14,1);
                        g.DrawBezier(ink,14,1,15,7,13,10,8,10);L(8,14,8,10,11,6);break;
                    case "Gallery":Picture();break;
                    case "Pavers":Box(1,2,13,12);L(1,6,14,6);L(1,10,14,10);L(7,2,7,6);L(4,6,4,10);L(11,6,11,10);L(7,10,7,14);break;
                    case "Tools":Shape(1,12,8,5,8,2,11,1,10,4,12,5,14,3,14,6,11,8,9,8,3,14);break;
                    case "Sheets":Box(4,1,10,11);Box(1,4,10,10);L(3,7,9,7);L(3,10,7,10);break;
                    case "DRAWSET":Sliders();break;
                    case "SCALE":Shape(1,10,10,1,14,5,5,14);L(4,7,6,9);L(7,4,9,6);break;
                    case "LAYERS":case "QLAY":Shape(1,4,8,1,14,4,8,7);L(1,7,8,10,14,7);L(1,10,8,14,14,10);break;
                    case "BLOCKSET":Cube();break;
                    case "LEGEND":Ring(1,1,9);Dot(5,5);Plus();break;
                    case "ALONG":g.DrawBezier(ink,1,13,3,2,10,10,14,2);Ring(1,9,4);Ring(6,5,4);Ring(11,1,4);break;
                    case "POINTLABEL":Ring(1,7,7);Leader();break;
                    case "CHAINLABEL":L(2,8,5,13,9,10,11,5,14,5);Dot(2,8);Dot(5,13);Dot(9,10);L(11,2,14,2);break;
                    case "ARCLABEL":g.DrawArc(ink,1,3,10,10,0,180);Dot(1,8);Dot(6,13);Dot(11,8);L(11,8,12,4,14,4);break;
                    case "BOXLABEL":Frame();Dot(5,6);Dot(8,10);Dot(10,5);break;
                    case "REPLACE":L(1,5,14,5,10,1);L(14,10,1,10,5,14);break;
                    case "BLOCKBASE":Box(3,3,9,9);L(1,8,14,8);L(8,1,8,14);Dot(8,8);break;
                    case "FINDBLOCK":Box(1,1,8,8);Search();break;
                    case "CHECKPOINTLABEL":Ring(1,1,9);Dot(5,5);Tick();break;
                    case "POINTTABLE":case "AREATABLE":case "PAVETABLE":Table();break;
                    case "POINTEXCEL":case "AREAEXCEL":Page();L(5,5,10,12);L(10,5,5,12);break;
                    case "REFRESHPOINTTABLE":case "REFRESHAREATABLE":Box(1,1,10,9);L(1,4,11,4);L(4,4,4,10);Update();break;
                    case "PLANTRATIO":g.FillPie(fill,1,2,12,12,0,270);g.DrawArc(ink,1,2,12,12,0,270);L(7,2,7,8,13,8);g.FillPie(solid,3,0,12,12,270,90);break;
                    case "EXPORTCOORD":Axes();L(5,5,13,5,10,2);L(13,5,10,8);break;
                    case "IMPORTCOORD":Axes();L(13,5,5,5,8,2);L(5,5,8,8);break;
                    case "GROUNDMANAGER":Sliders();break;
                    case "GROUNDNAME":Shape(1,6,6,1,14,1,14,9,9,14);Dot(10,5);break;
                    case "CLOSEDAREA":Shape(1,6,7,1,14,5,12,13,3,14);L(4,9,8,5);L(7,11,11,7);break;
                    case "EXTRACTBEDS":Frame();Shape(4,8,8,4,11,8,7,11);break;
                    case "GROUNDAREA":Shape(1,9,4,5,9,8,7,14,2,13);Leader();break;
                    case "BATCHAREA":Box(1,1,5,5);Box(1,9,5,5);L(6,4,9,1,14,1);L(6,12,9,9,14,9);break;
                    case "GROUNDBRUSH":Shape(1,11,6,6,8,7,13,1,15,3,9,8,10,10,5,14);L(4,8,8,12);break;
                    case "CHECKAREALABEL":Box(1,1,10,10);L(4,4,8,4);L(4,7,6,7);Tick();break;
                    case "CLEAN":Shape(1,10,9,2,14,7,7,14,5,14);L(5,6,10,11);L(6,14,14,14);break;
                    case "GROUNDLENGTH":L(1,4,1,12);L(14,4,14,12);L(2,8,13,8);L(5,5,2,8,5,11);L(10,5,13,8,10,11);break;
                    case "FINDGROUND":L(1,3,11,3);L(1,7,4,7);L(1,11,4,11);Search();break;
                    case "LIBRARY":Picture();Plus();break;
                    case "PAVE":Box(1,1,13,13);L(1,7,7,1);L(1,13,13,1);L(7,14,14,7);break;
                    case "PAVELOFT":g.DrawArc(ink,1,1,26,26,180,90);g.DrawArc(ink,6,6,16,16,180,90);L(3,7,7,10);L(7,3,10,7);break;
                    case "BORDER":L(1,14,1,1,14,1);L(6,14,6,6,14,6);L(6,1,6,6,1,6);L(10,1,10,6);L(1,10,6,10);break;
                    case "LINEPATTERN":L(1,8,4,3,8,13,12,3,15,8);break;
                    case "ADDHOLE":Box(1,1,13,13);g.FillEllipse(Brushes.White,4,4,7,7);g.DrawEllipse(ink,4,4,7,7);break;
                    case "PATCHHOLE":Box(1,1,13,13);g.FillEllipse(solid,4,4,7,7);break;
                    case "SUPERTRIM":Ring(1,10,4);Ring(10,10,4);L(4,11,13,1);L(11,11,2,1);break;
                    case "MATERIAL":Shape(1,6,6,1,14,1,14,9,9,14);Dot(10,5);break;
                    case "GRID":Grid();break;
                    case "FITGRID":Frame();Box(4,4,7,7);L(4,8,11,8);L(8,4,8,11);break;
                    case "GRIDLABEL":Box(1,6,8,8);L(1,10,9,10);L(5,6,5,14);L(9,6,11,3,14,3);Dot(9,6);break;
                    case "UPDATEGRIDLABEL":Box(1,1,9,9);L(1,5,10,5);L(5,1,5,10);Update();break;
                    case "H2SLOPE":Shape(1,13,14,3,14,13);L(3,6,9,1,9,4);break;
                    case "H2SPSET":Sliders();break;
                    case "H2SPSCALE":L(1,6,12,6,9,3);L(14,10,3,10,6,13);break;
                    case "H2SPCHECK":Ring(1,1,6);Ring(5,4,6);Tick();break;
                    case "H2SPDETACH":L(1,8,1,11,4,14,8,10);L(7,5,11,1,14,4,14,7,12,9);L(2,2,5,5);L(10,11,13,14);break;
                    case "BB":Cube();Plus();break;
                    case "MBU":Box(1,1,9,9);Box(6,6,8,8);Dot(10,10);break;
                    case "SVGIMPORT":L(1,11,1,14,14,14,14,11);L(8,1,8,10);L(4,6,8,10,12,6);break;
                    case "IMESTATUS":Box(1,3,13,10);for(int x=4;x<=12;x+=4){Dot(x,6);}L(5,10,10,10);break;
                    case "ImeAction":g.DrawArc(ink,2,2,11,11,180,145);g.DrawArc(ink,2,2,11,11,0,145);L(13,1,13,5,9,5);L(2,14,2,10,6,10);break;
                    case "PROJECT":Shape(1,3,6,3,8,5,14,5,14,13,1,13);L(1,7,14,7);break;
                    case "DIRECTORY":Page();L(5,5,7,5);L(5,8,11,8);L(5,11,11,11);break;
                    case "BATCHPLOT":Box(4,1,8,5);Box(1,5,13,6);Box(4,9,8,5);Dot(11,7);break;
                    default:throw new ArgumentException("Missing sidebar icon: "+key);
                }
            }
            return bitmap;
        }
    }
}
