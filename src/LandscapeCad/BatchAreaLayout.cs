using System;
using System.Linq;
using Autodesk.AutoCAD.Geometry;

namespace CadPlugins.LandscapeCad
{
    // All spacing is measured in the current view, in model units.
    internal sealed class BatchAreaLayout
    {
        internal sealed class Row
        {
            internal Point3d Anchor, Bend, End;
            internal double X, Y, Width, SafeShift;
            internal DrawingItem Item;
            internal string Text;
        }

        internal readonly Row[] Rows;
        internal readonly Vector3d Axis, Up;
        internal readonly double Low, High, Middle;
        private readonly Point3d origin;
        private readonly double height, spacing, widest, left, right;
        private readonly double[] baselines, stems;
        private readonly int[] byX;
        private readonly (double X,int Level)[] obstacles;

        internal BatchAreaLayout(Row[] rows, Vector3d axis, double textHeight)
        {
            Rows=rows;
            Axis=axis;
            Up=Vector3d.ZAxis.CrossProduct(axis);
            height=textHeight;
            spacing=height*2.2;
            origin=rows[0].Anchor;
            foreach(var row in rows)
            {
                row.X=(row.Anchor-origin).DotProduct(Axis);
                row.Y=(row.Anchor-origin).DotProduct(Up);
            }
            Low=rows.Min(r=>r.Y);
            High=rows.Max(r=>r.Y);
            left=rows.Min(r=>r.X);
            right=rows.Max(r=>r.X);
            Middle=(left+right)/2;
            widest=rows.Max(r=>r.Width);
            var byY=Enumerable.Range(0,rows.Length).OrderBy(i=>rows[i].Y).ThenBy(i=>rows[i].X).ToArray();
            byX=Enumerable.Range(0,rows.Length).OrderBy(i=>rows[i].X).ThenBy(i=>rows[i].Y).ToArray();
            baselines=Spread(byY,i=>rows[i].Y,spacing);
            stems=Spread(byX,i=>rows[i].X,height*.65);
            obstacles=new (double,int)[rows.Length];
        }

        // Subtract the required pitch, then pool adjacent out-of-order runs.
        // This gives minimum squared movement, sharing the displacement among
        // crowded neighbours without pushing distant labels away from their rows.
        private static double[] Spread(int[] order,Func<int,double> value,double pitch)
        {
            var mean=new double[order.Length];
            var count=new int[order.Length];
            int groups=0;
            for(int i=0;i<order.Length;i++)
            {
                mean[groups]=value(order[i])-i*pitch;
                count[groups++]=1;
                while(groups>1 && mean[groups-2]>mean[groups-1])
                {
                    int b=--groups,a=b-1;
                    count[a]+=count[b];
                    mean[a]+=(mean[b]-mean[a])*count[b]/count[a];
                }
            }
            var result=new double[order.Length];
            int k=0;
            for(int g=0;g<groups;g++)
                for(int j=0;j<count[g];j++,k++)
                    result[order[k]]=mean[g]+k*pitch;
            return result;
        }

        internal Point3d At(double x,double y) => origin + Axis*x + Up*y;
        private Point3d Point(Row row,double x,double y) => At(x,y)+Vector3d.ZAxis*(row.Anchor.Z-origin.Z);

        internal void Place(Point3d cursor)
        {
            double x=(cursor-origin).DotProduct(Axis),y=(cursor-origin).DotProduct(Up);
            int side=x<Middle ? -1 : 1;
            if(y<=High && y>=Low)
            {
                double end=side>0 ? Math.Max(x,right+widest+height) : Math.Min(x,left-widest-height);
                for(int i=0;i<Rows.Length;i++)
                {
                    var row=Rows[i];
                    row.Anchor=Point(row,row.X,row.Y);
                    row.Bend=Point(row,end-side*widest,baselines[i]);
                    row.End=Point(row,end,baselines[i]);
                }
                return;
            }

            int vertical=y>High ? 1 : -1;
            double baseY=vertical>0 ? Math.Max(y,High+height) : Math.Min(y,Low-height);
            // A long landing may pass several shorter, separated groups.
            // Keep a stack of exposed stems. Once a landing clears them, its
            // own stem becomes the taller, nearer obstacle for all later rows.
            int pending=0;
            for(int k=0;k<byX.Length;k++)
            {
                int i=byX[side>0 ? byX.Length-1-k : k];
                var row=Rows[i];
                double stem=stems[i];
                double shift=Math.Max(-row.SafeShift,Math.Min(row.SafeShift,stem-row.X));
                row.Anchor=Point(row,row.X+shift,row.Y);
                double end=Math.Max(side*x,side*stem+row.Width);
                int level=0;
                while(pending>0 && end+height*.35>=obstacles[pending-1].X)
                    level=Math.Max(level,obstacles[--pending].Level+1);
                obstacles[pending++]=(side*stem,level);
                double baseline=baseY+vertical*level*spacing;
                row.Bend=Point(row,stem,baseline);
                row.End=Point(row,side*end,baseline);
            }
        }
    }
}
