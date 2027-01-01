using System;
using System.Collections.Generic;

namespace CadPlugins.AttributeInPlaceEditor
{
    internal struct ScreenPoint
    {
        public ScreenPoint(double x, double y)
        {
            X = x;
            Y = y;
        }

        public double X { get; }
        public double Y { get; }
    }

    internal struct ScreenBounds
    {
        public ScreenBounds(double minX, double minY, double maxX, double maxY)
        {
            MinX = Math.Min(minX, maxX);
            MinY = Math.Min(minY, maxY);
            MaxX = Math.Max(minX, maxX);
            MaxY = Math.Max(minY, maxY);
        }

        public double MinX { get; }
        public double MinY { get; }
        public double MaxX { get; }
        public double MaxY { get; }

        public double Area
        {
            get { return Math.Max(0.0, MaxX - MinX) * Math.Max(0.0, MaxY - MinY); }
        }

        public bool Contains(ScreenPoint point, double tolerance)
        {
            return point.X >= MinX - tolerance &&
                   point.X <= MaxX + tolerance &&
                   point.Y >= MinY - tolerance &&
                   point.Y <= MaxY + tolerance;
        }

        public double CenterDistanceSquared(ScreenPoint point)
        {
            var dx = point.X - ((MinX + MaxX) * 0.5);
            var dy = point.Y - ((MinY + MaxY) * 0.5);
            return (dx * dx) + (dy * dy);
        }
    }

    internal static class HitTesting
    {
        public static int SelectBest(IList<ScreenBounds> candidates, ScreenPoint point, double tolerance)
        {
            var bestIndex = -1;
            var bestDistance = double.MaxValue;
            var bestArea = double.MaxValue;

            for (var index = 0; index < candidates.Count; index++)
            {
                var bounds = candidates[index];
                if (!bounds.Contains(point, tolerance))
                {
                    continue;
                }

                var distance = bounds.CenterDistanceSquared(point);
                if (distance < bestDistance ||
                    (Math.Abs(distance - bestDistance) < 0.001 && bounds.Area < bestArea))
                {
                    bestIndex = index;
                    bestDistance = distance;
                    bestArea = bounds.Area;
                }
            }

            return bestIndex;
        }
    }
}
