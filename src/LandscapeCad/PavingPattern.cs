using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Core.Application;

namespace CadPlugins.LandscapeCad
{
    // PAT rows: angle in degrees, origin, local tangential and normal steps, then signed dash lengths.
    internal static class PavingPattern
    {
        internal static readonly string[] Names = { "对缝", "工字铺", "工字铺(1/3)", "工字铺(1/4)", "工字铺(1/5)",
            "人字铺2:1", "人字铺5:1", "回形", "席铺1", "席铺2" };

        internal static int Ratio(int index) => index == 5 || index == 8 ? 2 : index == 6 ? 5 : index == 9 ? 3 : 0;

        internal static List<double[]> Preset(int index, double length, double width)
        {
            var lines = new List<double[]>();
            void Row(params double[] a) => lines.Add(a);
            if (index < 5)
            {
                int n = index + 1;
                Row(0, 0, 0, 0, width);
                if (n == 1) Row(90, 0, 0, 0, length);
                else for (int i = 0; i < n; i++)
                    Row(90, i * length / n, i * width, 0, length, width, -(n - 1) * width);
            }
            else if (index == 5 || index == 6)
            {
                // The two sets of L-joints advance one brick width along the diagonal.
                Row(0, -width, 0, width, width, length + width, width - length);
                Row(90, 0, 0, -width, width, length + width, width - length);
            }
            else if (index == 7)
            {
                if (width >= length) throw new InvalidOperationException("回形铺装的宽度须小于长度。");
                double pitch = length + width;
                Row(0, 0, 0, 0, pitch);
                Row(90, 0, 0, 0, pitch);
                Row(0, 0, width, 0, pitch, length, -width);
                Row(0, width, length, 0, pitch, length, -width);
                Row(90, length, 0, 0, pitch, length, -width);
                Row(90, width, width, 0, pitch, length, -width);
            }
            else
            {
                Row(0, 0, 0, 0, length);
                Row(90, 0, 0, 0, length);
                for (int i = 1; i < Ratio(index); i++)
                {
                    Row(0, 0, i * width, length, length, length, -length);
                    Row(90, length + i * width, 0, length, length, length, -length);
                }
            }
            return lines;
        }

        internal static void Apply(Hatch hatch, DrawingItem item)
        {
            // AutoCAD looks up a custom PAT by its basename. The evaluated HATCH embeds
            // the definition; the DWG item retains a copy for later material edits.
            var name = "LS" + Guid.NewGuid().ToString("N").Substring(0,20).ToUpperInvariant();
            var folder = Path.Combine((string)AcApp.GetSystemVariable("ROAMABLEROOTPREFIX"), "Support");
            var file = Path.Combine(folder, name + ".pat");
            var rows = item.PavingLines.Select(FormatRow).ToArray();
            var output = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            try
            {
                using (output)
                using (var writer = new StreamWriter(output, System.Text.Encoding.ASCII))
                {
                    writer.WriteLine("*" + name + ", LandscapeCad");
                    foreach (var line in rows) writer.WriteLine(line);
                    writer.WriteLine();
                }
                hatch.SetHatchPattern(HatchPatternType.CustomDefined, name);
                hatch.PatternScale = item.PatternScale;
                hatch.PatternAngle = item.PatternAngle;
                hatch.Origin = new Point2d(item.OriginX ?? 0, item.OriginY ?? 0);
                hatch.SetHatchPattern(HatchPatternType.CustomDefined, name);
                if (hatch.NumberOfPatternDefinitions != rows.Length)
                    throw new InvalidOperationException("CAD 未完整加载图案，请检查单元尺寸与间距。");
                hatch.EvaluateHatch(true);
            }
            finally { File.Delete(file); }
        }

        private static string FormatRow(double[] line)
        {
            if (line.Length < 5 || line.Length > 11 || Math.Abs(line[4]) < 1e-10 ||
                line.Any(x => double.IsNaN(x) || double.IsInfinity(x)))
                throw new InvalidOperationException("填充图案线或间距无效。");
            for (int digits = 11; digits >= 5; digits--)
            {
                var row = string.Join(",", line.Select(x => Math.Abs(x) < 1e-11 ? "0" :
                    x.ToString("G" + digits, CultureInfo.InvariantCulture)));
                if (row.Length <= 80) return row;
            }
            throw new InvalidOperationException("图案参数超出 CAD 单行长度，请简化图案。");
        }
    }

    internal sealed class PavingSample
    {
        internal double Length, Width;
        internal string Name;
        internal List<double[]> Families;
        internal readonly List<double[]> Segments = new List<double[]>();
        internal bool FromHatch => Families != null;
        internal bool StandardSegment, Solid;

        internal static PavingSample Read(IEnumerable<Entity> selected)
        {
            var entities = selected.ToArray();
            if (entities.Length == 1 && entities[0] is Hatch fill) return FromFill(fill);
            var sample = new PavingSample { Name = "图面提取" };
            void Segment(Point3d a, Point3d b)
            {
                if (Math.Abs(a.Z - b.Z) > 1e-7) throw new InvalidOperationException("请选择水平面上的线条。");
                if (a.DistanceTo(b) > 1e-8) sample.Segments.Add(new[] { a.X, a.Y, b.X, b.Y });
            }
            foreach (var e in entities)
            {
                if (e is Line line) Segment(line.StartPoint, line.EndPoint);
                else if (e is Polyline poly)
                {
                    for (int i = 0; i < poly.NumberOfVertices - (poly.Closed ? 0 : 1); i++)
                    {
                        if (poly.GetBulgeAt(i) != 0) throw new InvalidOperationException("请用直线段组成提取单元，或直接选择填充。");
                        Segment(poly.GetPoint3dAt(i), poly.GetPoint3dAt((i + 1) % poly.NumberOfVertices));
                    }
                }
                else throw new InvalidOperationException("请单选一个填充，或选择一组直线和直线多段线。");
            }
            var segments = sample.Segments;
            if (segments.Count == 0 || segments.Count > 256) throw new InvalidOperationException("请选取由 1 至 256 条线段构成的重复单元。");
            double x = segments.Min(s => Math.Min(s[0], s[2])), y = segments.Min(s => Math.Min(s[1], s[3]));
            sample.Length = segments.Max(s => Math.Max(s[0], s[2])) - x;
            sample.Width = segments.Max(s => Math.Max(s[1], s[3])) - y;
            if (sample.Length < 1e-8) sample.Length = sample.Width;
            if (sample.Width < 1e-8) sample.Width = sample.Length;
            foreach (var s in segments)
                for (int i = 0; i < 4; i++) s[i] = (s[i] - (i % 2 == 0 ? x : y)) / (i % 2 == 0 ? sample.Length : sample.Width);
            return sample;
        }

        internal static PavingSample FromModule(BlockReference block, DrawingItem item)
        {
            if (item?.PavingLines==null || !PavingModule.Tagged(block))
                throw new InvalidOperationException("请选择带图案线的超级填充模块。");
            var sample=new PavingSample { Name=item.Name,Families=new List<double[]>() };
            double angle=item.PatternAngle+block.Rotation;
            var scale=block.ScaleFactors;
            if (scale.X<=0 || scale.Y<=0 || Math.Abs(scale.X-scale.Y)>1e-8)
                throw new InvalidOperationException("请选择未镜像且等比缩放的铺装模块。");
            foreach (var source in item.PavingLines)
            {
                var line=(double[])source.Clone();
                for(int i=1;i<line.Length;i++) line[i]*=item.PatternScale*scale.X;
                var start=new Vector2d(line[1],line[2]).RotateBy(angle);
                line[1]=start.X; line[2]=start.Y;
                line[0]+=angle*180/Math.PI;
                sample.Families.Add(line);
            }
            return sample.WithSpacing();
        }

        internal static PavingSample FromFill(Hatch h,bool edgeLinesOnly=false)
        {
            if (!h.IsHatch || h.NumberOfPatternDefinitions < 1 || (!edgeLinesOnly && h.NumberOfPatternDefinitions > 256))
                throw new InvalidOperationException("请选取具有线条的图案填充。实心填充请在图库中选择 SOLID。");
            var sample = new PavingSample { Name = h.PatternName, Families = new List<double[]>() };
            for (int i = 0; i < h.NumberOfPatternDefinitions; i++)
            {
                var p = h.GetPatternDefinitionAt(i);
                double c = Math.Cos(p.Angle), s = Math.Sin(p.Angle);
                if(edgeLinesOnly && Math.Min(Math.Abs(c),Math.Abs(s))>1e-9) continue;
                var line = new List<double> { p.Angle * 180 / Math.PI, p.BaseX - h.Origin.X, p.BaseY - h.Origin.Y,
                    p.OffsetX * c + p.OffsetY * s, p.OffsetY * c - p.OffsetX * s };
                line.AddRange(p.GetDashes().Cast<double>());
                sample.Families.Add(line.ToArray());
            }
            return sample.WithSpacing();
        }

        private PavingSample WithSpacing()
        {
            foreach (var line in Families)
            {
                var angle=line[0]*Math.PI/180;
                if (Math.Abs(Math.Sin(angle))>.7) Length=Math.Max(Length,Math.Abs(line[4]));
                if (Math.Abs(Math.Cos(angle))>.7) Width=Math.Max(Width,Math.Abs(line[4]));
            }
            if (Length<1e-8) Length=Width;
            if (Width<1e-8) Width=Length;
            return this;
        }

        internal List<double[]> Build(double length, double width, double column, double row)
        {
            if (FromHatch) return Families.Select(line => Stretch(line, column / Length, row / Width)).ToList();
            var lines = new List<double[]>();
            foreach (var segment in Segments)
            {
                double x = segment[0] * length, y = segment[1] * width;
                double dx = segment[2] * length - x, dy = segment[3] * width - y;
                if (dx < 0 || dx == 0 && dy < 0) { x += dx; y += dy; dx = -dx; dy = -dy; }
                lines.Add(Repeat(x, y, dx, dy, column, row));
            }
            return lines;
        }

        // Transform the direction, normal step and dashes together under independent X/Y scaling.
        private static double[] Stretch(double[] source, double sx, double sy)
        {
            var result = (double[])source.Clone();
            double a = source[0] * Math.PI / 180, c = Math.Cos(a), s = Math.Sin(a);
            double k = Math.Sqrt(c * c * sx * sx + s * s * sy * sy);
            result[0] = Math.Atan2(s * sy, c * sx) * 180 / Math.PI;
            result[1] *= sx; result[2] *= sy;
            result[3] = k * source[3] + c * s * (sy * sy - sx * sx) * source[4] / k;
            result[4] *= sx * sy / k;
            for (int i = 5; i < result.Length; i++) result[i] *= k;
            return result;
        }

        // A PAT line repeats along a primitive lattice vector (u,v). A companion
        // vector with determinant 1 reaches the next parallel line without gaps.
        private static double[] Repeat(double x, double y, double dx, double dy, double column, double row)
        {
            double span = Math.Sqrt(dx * dx + dy * dy);
            int u = 0, v = 1;
            if (dx > 1e-9)
            {
                double slope = dy * column / (dx * row), best = double.MaxValue;
                for (int n = 1; n <= 256; n++)
                {
                    double m = Math.Round(n * slope);
                    if (Math.Abs(m) > 256) break;
                    double error = Math.Abs(n * slope - m) / n;
                    if (error < best) { best = error; u = n; v = (int)m; }
                    if (best < 1e-9) break;
                }
                if (best > 1e-5) throw new InvalidOperationException("斜线与重复间距无法组成精确的 PAT 图案，请调整列、行间距。");
            }
            int gcd = u, remainder = Math.Abs(v);
            while (remainder != 0) { int r = gcd % remainder; gcd = remainder; remainder = r; }
            u /= gcd; v /= gcd;
            int b = 0, a = -1;
            if (u != 0)
            {
                for (a = 0; a < u && (v * a + 1) % u != 0; a++) { }
                if (a == u) throw new InvalidOperationException("请简化重复单元的斜线。");
                b = (v * a + 1) / u;
            }
            double px = u * column, py = v * row, cycle = Math.Sqrt(px * px + py * py);
            double shift = (a * column * px + b * row * py) / cycle;
            var line = new List<double> { Math.Atan2(py, px) * 180 / Math.PI, x, y, shift, column * row / cycle };
            if (span < cycle * (1 - 1e-9)) { line.Add(span); line.Add(span - cycle); }
            return line.ToArray();
        }
    }
}
