using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;

namespace CadPlugins.LandscapeCad
{
    internal static class BoxLabelLayout
    {
        internal struct Box
        {
            internal readonly double Left, Bottom, Right, Top;

            internal Box(double left, double bottom, double right, double top)
            {
                Left = left;
                Bottom = bottom;
                Right = right;
                Top = top;
            }

            internal double Span => Math.Max(Right - Left, Top - Bottom);
        }

        internal sealed class Plant
        {
            internal ObjectId Id;
            internal DrawingItem Item;
            internal Point3d Center;
            internal Point2d Position;
            internal Box Crown;
        }

        internal sealed class Row
        {
            internal Plant[] Path;
            internal string Text;
            internal double Width, Height;
            internal double BendX, EndX, Baseline;
            internal Plant Anchor => Path[Path.Length - 1];
        }

        internal static IEnumerable<List<Plant>> Group(IEnumerable<Plant> plants, double textHeight, double elevationTolerance)
        {
            foreach (var species in plants.GroupBy(plant => plant.Item.Code, StringComparer.OrdinalIgnoreCase))
            {
                var groups = new List<List<Plant>>();
                foreach (var plant in species.OrderBy(entry => entry.Position.X).ThenBy(entry => entry.Position.Y)
                    .ThenBy(entry => entry.Id.Handle.Value))
                {
                    List<Plant> nearest = null;
                    var best = 1.0;
                    foreach (var group in groups)
                    {
                        var score = Proximity(plant, group, textHeight, elevationTolerance);
                        if (score > best) continue;
                        nearest = group;
                        best = score;
                    }
                    if (nearest == null) groups.Add(new List<Plant> { plant });
                    else nearest.Add(plant);
                }
                foreach (var group in groups) yield return group;
            }
        }

        private static double Proximity(Plant plant, IEnumerable<Plant> group, double textHeight, double elevationTolerance)
        {
            var best = double.PositiveInfinity;
            foreach (var member in group)
            {
                if (Math.Abs(plant.Center.Z - member.Center.Z) > elevationTolerance) return double.PositiveInfinity;
                var reach = Math.Max((plant.Crown.Span + member.Crown.Span) * 0.75, textHeight * 5);
                var distance = plant.Position.GetDistanceTo(member.Position) / reach;
                // A nearby neighbor can join the cluster, but a chain of neighbors cannot span the entire drawing.
                if (distance > 2) return double.PositiveInfinity;
                best = Math.Min(best, distance);
            }
            return best;
        }

        internal static IEnumerable<Row> Arrange(IEnumerable<List<Plant>> groups, Box envelope, IReadOnlyList<Box> obstacles,
            double textHeight, Func<Plant, int, Row> measure)
        {
            var left = new List<Row>();
            var right = new List<Row>();
            foreach (var group in groups.OrderBy(items => items.Average(plant => plant.Position.Y)))
            {
                var west = group.OrderBy(plant => plant.Position.X).First();
                var east = group.OrderByDescending(plant => plant.Position.X).First();
                double Crowding(List<Row> rows, Plant anchor) => textHeight * rows.Count(row =>
                    Math.Abs(row.Anchor.Position.Y - anchor.Position.Y) < textHeight * 2.5);
                var useLeft = west.Position.X - envelope.Left + Crowding(left, west)
                    <= envelope.Right - east.Position.X + Crowding(right, east);
                var anchorPlant = useLeft ? west : east;
                var rowToAdd = measure(anchorPlant, group.Count);
                rowToAdd.Path = PathTo(group, anchorPlant);
                (useLeft ? left : right).Add(rowToAdd);
            }
            LayoutColumn(left, envelope.Left, -1, obstacles, textHeight);
            LayoutColumn(right, envelope.Right, 1, obstacles, textHeight);
            return left.Concat(right);
        }

        private static Plant[] PathTo(List<Plant> group, Plant anchor)
        {
            var backwards = new List<Plant> { anchor };
            var rest = group.Where(plant => plant != anchor).ToList();
            while (rest.Count != 0)
            {
                var origin = backwards[backwards.Count - 1].Position;
                var next = rest.OrderBy(plant => plant.Position.GetDistanceTo(origin)).First();
                backwards.Add(next);
                rest.Remove(next);
            }
            backwards.Reverse();
            return backwards.ToArray();
        }

        private static void LayoutColumn(List<Row> rows, double boundary, int side, IReadOnlyList<Box> obstacles, double h)
        {
            if (rows.Count == 0) return;
            var gap = h * 0.25;
            var bend = boundary + side * h * 1.5;
            var end = bend + side * (rows.Max(row => row.Width) + h * 0.8);
            var laneMin = Math.Min(bend, end) - gap;
            var laneMax = Math.Max(bend, end) + gap;
            var occupied = obstacles.Where(box => box.Left < laneMax && box.Right > laneMin).ToArray();
            var ordered = rows.OrderBy(row => row.Anchor.Position.Y).ThenBy(row => row.Anchor.Position.X).ToArray();
            var bandHeight = ordered.Max(row => row.Height);
            foreach (var row in ordered) row.Height = bandHeight;
            var preferred = PackRows(ordered, gap, h * 0.15);
            var up = AvoidOccupied(ordered, preferred, occupied, gap, 1);
            var down = AvoidOccupied(ordered, preferred, occupied, gap, -1);
            double Cost(double[] positions) => positions.Select((y, i) => Math.Pow(y - preferred[i], 2)).Sum();
            var centers = Cost(up) <= Cost(down) ? up : down;
            var baselineOffset = h * 0.15 - bandHeight / 2;
            UncrossStems(ordered, centers, bend, baselineOffset);
            for (var i = 0; i < ordered.Length; i++)
            {
                ordered[i].BendX = bend;
                ordered[i].EndX = end;
                ordered[i].Baseline = centers[i] + baselineOffset;
            }
        }

        private static void UncrossStems(Row[] rows, double[] centers, double bendX, double baselineOffset)
        {
            // Equal-height slots can be exchanged without changing clearances. Swapping intersecting stems shortens both routes in total.
            for (var pass = 0; pass < Math.Min(rows.Length, 24); pass++)
            {
                var changed = false;
                for (var i = 0; i < rows.Length; i++)
                for (var j = i + 1; j < rows.Length; j++)
                {
                    var from = rows[i].Anchor.Position;
                    var to = new Point2d(bendX, centers[i] + baselineOffset);
                    var otherFrom = rows[j].Anchor.Position;
                    var otherTo = new Point2d(bendX, centers[j] + baselineOffset);
                    if (!Intersects(from, to, otherFrom, otherTo)) continue;
                    var first = rows[i];
                    rows[i] = rows[j];
                    rows[j] = first;
                    changed = true;
                }
                if (!changed) return;
            }
        }

        internal static bool Intersects(Point2d a, Point2d b, Point2d c, Point2d d)
        {
            double Side(Point2d start, Point2d end, Point2d point) =>
                (end.X - start.X) * (point.Y - start.Y) - (end.Y - start.Y) * (point.X - start.X);
            return Side(a, b, c) * Side(a, b, d) < 0 && Side(c, d, a) * Side(c, d, b) < 0;
        }

        private static double[] PackRows(Row[] rows, double gap, double lowerPadding)
        {
            var offsets = new double[rows.Length];
            var counts = new int[rows.Length];
            var sums = new double[rows.Length];
            var last = -1;
            for (var i = 0; i < rows.Length; i++)
            {
                if (i > 0) offsets[i] = offsets[i - 1] + (rows[i - 1].Height + rows[i].Height) / 2 + gap;
                var goal = rows[i].Anchor.Position.Y + rows[i].Height / 2 - lowerPadding;
                sums[++last] = goal - offsets[i];
                counts[last] = 1;
                // Adjacent rows that compete for the same space move together, minimizing vertical displacement.
                while (last > 0 && sums[last - 1] / counts[last - 1] > sums[last] / counts[last])
                {
                    sums[last - 1] += sums[last];
                    counts[last - 1] += counts[last];
                    last--;
                }
            }
            var result = new double[rows.Length];
            var rowIndex = 0;
            for (var pool = 0; pool <= last; pool++)
                for (var i = 0; i < counts[pool]; i++, rowIndex++)
                    result[rowIndex] = offsets[rowIndex] + sums[pool] / counts[pool];
            return result;
        }

        private static double[] AvoidOccupied(Row[] rows, double[] preferred, IEnumerable<Box> obstacles, double gap, int direction)
        {
            var bands = obstacles.Select(box => direction > 0 ? (Start: box.Bottom, End: box.Top) : (Start: -box.Top, End: -box.Bottom))
                .OrderBy(band => band.Start).ToArray();
            var result = new double[rows.Length];
            var previousTop = double.NegativeInfinity;
            for (var step = 0; step < rows.Length; step++)
            {
                var i = direction > 0 ? step : rows.Length - 1 - step;
                var half = rows[i].Height / 2;
                var center = Math.Max(preferred[i] * direction, previousTop + gap + half);
                foreach (var band in bands)
                {
                    if (center + half + gap <= band.Start) break;
                    center = Math.Max(center, band.End + gap + half);
                }
                previousTop = center + half;
                result[i] = center * direction;
            }
            return result;
        }
    }
}
