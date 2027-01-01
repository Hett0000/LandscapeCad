using System;
using System.Linq;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;

namespace CadPlugins.LandscapeCad
{
    public sealed partial class Commands
    {
        private static int PickLabelArcSide(Editor ed, Point3d[] centers, LabelPathPreview preview)
        {
            var chords = centers.Take(centers.Length - 1).Select((center, i) =>
                (Start: new Point2d(center.X, center.Y),
                 Direction: new Vector2d(centers[i + 1].X - center.X, centers[i + 1].Y - center.Y)))
                .Where(chord => chord.Direction.Length > 1e-8).ToArray();
            if (chords.Length == 0) throw new InvalidOperationException("请选取圆心位置不同的苗木。");

            int SideAt(Point3d point)
            {
                var bestDistance = double.PositiveInfinity;
                var side = 0;
                foreach (var chord in chords)
                {
                    var delta = new Point2d(point.X, point.Y) - chord.Start;
                    var vector = chord.Direction;
                    var fraction = delta.DotProduct(vector) / vector.DotProduct(vector);
                    var offset = delta - vector * Math.Max(0, Math.Min(1, fraction));
                    var distance = offset.DotProduct(offset);
                    if (distance >= bestDistance) continue;
                    bestDistance = distance;
                    var signedDistance = (vector.X * delta.Y - vector.Y * delta.X) / vector.Length;
                    side = Math.Abs(signedDistance) <= 1e-8 ? 0 : Math.Sign(signedDistance);
                }
                return side;
            }

            var sideShown = 1;
            preview.Bulge(sideShown);
            void ShowSide(int side)
            {
                if (side == 0 || side == sideShown) return;
                sideShown = side;
                preview.Bulge(side);
            }
            void Move(object sender, PointMonitorEventArgs args) => ShowSide(SideAt(args.Context.RawPoint));

            if (preview.Visible) ed.PointMonitor += Move;
            try
            {
                return WithoutPointSnapping(() =>
                {
                    while (true)
                    {
                        var point = Point(ed, "在线的左侧或右侧点取，确定圆弧方向");
                        var side = SideAt(point);
                        if (side != 0)
                        {
                            ShowSide(side);
                            return side;
                        }
                        ed.WriteMessage("\n请在线的一侧点取，避开苗木中心连线及其延长线。");
                    }
                });
            }
            finally { if (preview.Visible) ed.PointMonitor -= Move; }
        }
    }
}
