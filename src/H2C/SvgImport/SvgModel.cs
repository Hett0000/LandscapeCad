using System;
using System.Collections.Generic;
using System.Globalization;

namespace CadPlugins.SvgImport
{
    internal struct SvgPoint
    {
        public SvgPoint(double x, double y)
        {
            X = x;
            Y = y;
        }

        public double X;
        public double Y;

        public static SvgPoint operator +(SvgPoint a, SvgPoint b)
        {
            return new SvgPoint(a.X + b.X, a.Y + b.Y);
        }

        public static SvgPoint operator -(SvgPoint a, SvgPoint b)
        {
            return new SvgPoint(a.X - b.X, a.Y - b.Y);
        }

        public static SvgPoint operator *(SvgPoint p, double value)
        {
            return new SvgPoint(p.X * value, p.Y * value);
        }
    }

    internal struct SvgMatrix
    {
        public double A;
        public double B;
        public double C;
        public double D;
        public double E;
        public double F;

        public static SvgMatrix Identity
        {
            get
            {
                return new SvgMatrix { A = 1.0, D = 1.0 };
            }
        }

        public SvgPoint Transform(SvgPoint point)
        {
            return new SvgPoint(
                A * point.X + C * point.Y + E,
                B * point.X + D * point.Y + F);
        }

        public static SvgMatrix operator *(SvgMatrix left, SvgMatrix right)
        {
            return new SvgMatrix
            {
                A = left.A * right.A + left.C * right.B,
                B = left.B * right.A + left.D * right.B,
                C = left.A * right.C + left.C * right.D,
                D = left.B * right.C + left.D * right.D,
                E = left.A * right.E + left.C * right.F + left.E,
                F = left.B * right.E + left.D * right.F + left.F
            };
        }

        public double AverageScale()
        {
            var x = Math.Sqrt(A * A + B * B);
            var y = Math.Sqrt(C * C + D * D);
            return (x + y) / 2.0;
        }
    }

    internal sealed class SvgColor
    {
        public byte R;
        public byte G;
        public byte B;
    }

    internal sealed class SvgStyle
    {
        public SvgColor Fill;
        public SvgColor Stroke;
        public double Opacity = 1.0;
        public double FillOpacity = 1.0;
        public double StrokeOpacity = 1.0;
        public double StrokeWidth = 1.0;
        public string FillRule = "nonzero";
        public bool Display = true;

        public SvgStyle Clone()
        {
            return (SvgStyle)MemberwiseClone();
        }
    }

    internal abstract class SvgSegment
    {
        protected SvgSegment(SvgPoint start, SvgPoint end)
        {
            Start = start;
            End = end;
        }

        public SvgPoint Start;
        public SvgPoint End;

        public abstract IList<SvgPoint> Flatten(double tolerance);
    }

    internal sealed class SvgLineSegment : SvgSegment
    {
        public SvgLineSegment(SvgPoint start, SvgPoint end)
            : base(start, end)
        {
        }

        public override IList<SvgPoint> Flatten(double tolerance)
        {
            return new[] { Start, End };
        }
    }

    internal sealed class SvgCubicSegment : SvgSegment
    {
        public SvgCubicSegment(SvgPoint start, SvgPoint c1, SvgPoint c2, SvgPoint end)
            : base(start, end)
        {
            Control1 = c1;
            Control2 = c2;
        }

        public SvgPoint Control1;
        public SvgPoint Control2;

        public override IList<SvgPoint> Flatten(double tolerance)
        {
            var length = Distance(Start, Control1) + Distance(Control1, Control2) + Distance(Control2, End);
            var count = Math.Max(4, Math.Min(96, (int)Math.Ceiling(length / Math.Max(tolerance, 0.25))));
            var points = new List<SvgPoint>(count + 1);
            for (var i = 0; i <= count; i++)
            {
                var t = (double)i / count;
                var u = 1.0 - t;
                points.Add(Start * (u * u * u)
                    + Control1 * (3.0 * u * u * t)
                    + Control2 * (3.0 * u * t * t)
                    + End * (t * t * t));
            }

            return points;
        }

        private static double Distance(SvgPoint a, SvgPoint b)
        {
            var dx = b.X - a.X;
            var dy = b.Y - a.Y;
            return Math.Sqrt(dx * dx + dy * dy);
        }
    }

    internal sealed class SvgQuadraticSegment : SvgSegment
    {
        public SvgQuadraticSegment(SvgPoint start, SvgPoint control, SvgPoint end)
            : base(start, end)
        {
            Control = control;
        }

        public SvgPoint Control;

        public override IList<SvgPoint> Flatten(double tolerance)
        {
            var cubic1 = Start + (Control - Start) * (2.0 / 3.0);
            var cubic2 = End + (Control - End) * (2.0 / 3.0);
            return new SvgCubicSegment(Start, cubic1, cubic2, End).Flatten(tolerance);
        }
    }

    internal sealed class SvgArcSegment : SvgSegment
    {
        public SvgArcSegment(
            SvgPoint start,
            double radiusX,
            double radiusY,
            double rotation,
            bool largeArc,
            bool sweep,
            SvgPoint end)
            : base(start, end)
        {
            RadiusX = Math.Abs(radiusX);
            RadiusY = Math.Abs(radiusY);
            Rotation = rotation;
            LargeArc = largeArc;
            Sweep = sweep;
        }

        public double RadiusX;
        public double RadiusY;
        public double Rotation;
        public bool LargeArc;
        public bool Sweep;

        public override IList<SvgPoint> Flatten(double tolerance)
        {
            if (RadiusX < 1e-9 || RadiusY < 1e-9)
            {
                return new[] { Start, End };
            }

            var phi = Rotation * Math.PI / 180.0;
            var cosPhi = Math.Cos(phi);
            var sinPhi = Math.Sin(phi);
            var dx = (Start.X - End.X) / 2.0;
            var dy = (Start.Y - End.Y) / 2.0;
            var x1 = cosPhi * dx + sinPhi * dy;
            var y1 = -sinPhi * dx + cosPhi * dy;

            var rx = RadiusX;
            var ry = RadiusY;
            var lambda = x1 * x1 / (rx * rx) + y1 * y1 / (ry * ry);
            if (lambda > 1.0)
            {
                var scale = Math.Sqrt(lambda);
                rx *= scale;
                ry *= scale;
            }

            var numerator = rx * rx * ry * ry - rx * rx * y1 * y1 - ry * ry * x1 * x1;
            var denominator = rx * rx * y1 * y1 + ry * ry * x1 * x1;
            var sign = LargeArc == Sweep ? -1.0 : 1.0;
            var factor = denominator <= 1e-20 ? 0.0 : sign * Math.Sqrt(Math.Max(0.0, numerator / denominator));
            var cx1 = factor * rx * y1 / ry;
            var cy1 = factor * -ry * x1 / rx;
            var cx = cosPhi * cx1 - sinPhi * cy1 + (Start.X + End.X) / 2.0;
            var cy = sinPhi * cx1 + cosPhi * cy1 + (Start.Y + End.Y) / 2.0;

            var ux = (x1 - cx1) / rx;
            var uy = (y1 - cy1) / ry;
            var vx = (-x1 - cx1) / rx;
            var vy = (-y1 - cy1) / ry;
            var startAngle = Math.Atan2(uy, ux);
            var delta = SignedAngle(ux, uy, vx, vy);
            if (!Sweep && delta > 0.0)
            {
                delta -= Math.PI * 2.0;
            }
            else if (Sweep && delta < 0.0)
            {
                delta += Math.PI * 2.0;
            }

            var arcLength = Math.Abs(delta) * Math.Max(rx, ry);
            var count = Math.Max(4, Math.Min(144, (int)Math.Ceiling(arcLength / Math.Max(tolerance, 0.25))));
            var points = new List<SvgPoint>(count + 1);
            for (var i = 0; i <= count; i++)
            {
                var angle = startAngle + delta * i / count;
                var x = rx * Math.Cos(angle);
                var y = ry * Math.Sin(angle);
                points.Add(new SvgPoint(
                    cosPhi * x - sinPhi * y + cx,
                    sinPhi * x + cosPhi * y + cy));
            }

            points[0] = Start;
            points[points.Count - 1] = End;
            return points;
        }

        private static double SignedAngle(double ux, double uy, double vx, double vy)
        {
            return Math.Atan2(ux * vy - uy * vx, ux * vx + uy * vy);
        }
    }

    internal sealed class SvgSubpath
    {
        public readonly List<SvgSegment> Segments = new List<SvgSegment>();
        public bool Closed;

        public IList<SvgPoint> Flatten(double tolerance)
        {
            var result = new List<SvgPoint>();
            foreach (var segment in Segments)
            {
                var points = segment.Flatten(tolerance);
                for (var i = result.Count == 0 ? 0 : 1; i < points.Count; i++)
                {
                    result.Add(points[i]);
                }
            }

            if (Closed && result.Count > 1 && !AlmostEqual(result[0], result[result.Count - 1]))
            {
                result.Add(result[0]);
            }

            return result;
        }

        private static bool AlmostEqual(SvgPoint a, SvgPoint b)
        {
            return Math.Abs(a.X - b.X) < 1e-8 && Math.Abs(a.Y - b.Y) < 1e-8;
        }
    }

    internal sealed class SvgShape
    {
        public readonly List<SvgSubpath> Paths = new List<SvgSubpath>();
        public SvgStyle Style;
        public SvgMatrix Transform;
    }

    internal sealed class SvgDrawing
    {
        public readonly List<SvgShape> Shapes = new List<SvgShape>();
        public readonly List<string> Warnings = new List<string>();
        public double MinX = double.PositiveInfinity;
        public double MinY = double.PositiveInfinity;
        public double MaxX = double.NegativeInfinity;
        public double MaxY = double.NegativeInfinity;

        public bool HasBounds
        {
            get { return !double.IsInfinity(MinX); }
        }

        public void CalculateBounds()
        {
            MinX = MinY = double.PositiveInfinity;
            MaxX = MaxY = double.NegativeInfinity;
            foreach (var shape in Shapes)
            {
                var tolerance = 0.5 / Math.Max(shape.Transform.AverageScale(), 1e-6);
                var shapeMinX = double.PositiveInfinity;
                var shapeMinY = double.PositiveInfinity;
                var shapeMaxX = double.NegativeInfinity;
                var shapeMaxY = double.NegativeInfinity;
                foreach (var path in shape.Paths)
                {
                    foreach (var point in path.Flatten(tolerance))
                    {
                        var transformed = shape.Transform.Transform(point);
                        shapeMinX = Math.Min(shapeMinX, transformed.X);
                        shapeMinY = Math.Min(shapeMinY, transformed.Y);
                        shapeMaxX = Math.Max(shapeMaxX, transformed.X);
                        shapeMaxY = Math.Max(shapeMaxY, transformed.Y);
                    }
                }

                if (!double.IsInfinity(shapeMinX))
                {
                    var strokePadding = shape.Style.Stroke == null
                        || shape.Style.StrokeWidth <= 0.0
                        || shape.Style.Opacity * shape.Style.StrokeOpacity <= 0.0
                            ? 0.0
                            : shape.Style.StrokeWidth / 2.0;
                    MinX = Math.Min(MinX, shapeMinX - strokePadding);
                    MinY = Math.Min(MinY, shapeMinY - strokePadding);
                    MaxX = Math.Max(MaxX, shapeMaxX + strokePadding);
                    MaxY = Math.Max(MaxY, shapeMaxY + strokePadding);
                }
            }
        }
    }

    internal static class SvgNumbers
    {
        public static double Parse(string value, double fallback)
        {
            double result;
            return double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out result)
                ? result
                : fallback;
        }
    }
}
