using System;
using System.Collections.Generic;
using System.IO;
using Autodesk.AutoCAD.Colors;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;

namespace CadPlugins.SvgImport
{
    internal sealed class SvgWriteResult
    {
        public string BlockName;
        public int StrokeEntities;
        public int FillEntities;
        public readonly List<string> Warnings = new List<string>();
    }

    internal static class AutoCadSvgWriter
    {
        public static SvgWriteResult Write(
            Database database,
            Editor editor,
            Transaction transaction,
            SvgDrawing drawing,
            string sourceFile,
            Point3d insertionPoint)
        {
            var result = new SvgWriteResult();
            result.Warnings.AddRange(drawing.Warnings);
            var unitsPerPixel = UnitsPerCssPixel(database.Insunits);

            var blockTable = (BlockTable)transaction.GetObject(database.BlockTableId, OpenMode.ForRead);
            var blockName = NextBlockName(SanitizeBlockName(Path.GetFileNameWithoutExtension(sourceFile)), blockTable);
            blockTable.UpgradeOpen();

            var definition = new BlockTableRecord
            {
                Name = blockName,
                Origin = Point3d.Origin
            };
            var definitionId = blockTable.Add(definition);
            transaction.AddNewlyCreatedDBObject(definition, true);

            foreach (var shape in drawing.Shapes)
            {
                if (shape.Style.Fill != null && shape.Style.Opacity * shape.Style.FillOpacity > 0.0)
                {
                    TryAddFill(definition, transaction, drawing, shape, unitsPerPixel, result);
                }

                if (shape.Style.Stroke != null
                    && shape.Style.StrokeWidth > 0.0
                    && shape.Style.Opacity * shape.Style.StrokeOpacity > 0.0)
                {
                    AddOutlines(
                        definition,
                        transaction,
                        drawing,
                        shape,
                        unitsPerPixel,
                        shape.Style.Stroke,
                        shape.Style.Opacity * shape.Style.StrokeOpacity,
                        shape.Style.StrokeWidth,
                        false,
                        result);
                }
                else if (shape.Style.Fill != null
                    && shape.Style.Opacity * shape.Style.FillOpacity > 0.0)
                {
                    AddOutlines(
                        definition,
                        transaction,
                        drawing,
                        shape,
                        unitsPerPixel,
                        shape.Style.Fill,
                        shape.Style.Opacity * shape.Style.FillOpacity,
                        0.0,
                        true,
                        result);
                }
            }

            var currentSpace = (BlockTableRecord)transaction.GetObject(database.CurrentSpaceId, OpenMode.ForWrite);
            var reference = new BlockReference(Point3d.Origin, definitionId);
            reference.SetDatabaseDefaults(database);
            currentSpace.AppendEntity(reference);
            transaction.AddNewlyCreatedDBObject(reference, true);
            OrientReferenceToCurrentUcs(reference, editor, insertionPoint);

            result.BlockName = blockName;
            return result;
        }

        private static void AddOutlines(
            BlockTableRecord definition,
            Transaction transaction,
            SvgDrawing drawing,
            SvgShape shape,
            double unitsPerPixel,
            SvgColor color,
            double opacity,
            double strokeWidth,
            bool closeForFill,
            SvgWriteResult result)
        {
            foreach (var path in shape.Paths)
            {
                foreach (var segment in path.Segments)
                {
                    foreach (var entity in CreateCurveEntities(
                        drawing,
                        shape,
                        segment,
                        unitsPerPixel))
                    {
                        entity.SetDatabaseDefaults(definition.Database);
                        ApplyAppearance(
                            entity,
                            color,
                            opacity,
                            strokeWidth);
                        definition.AppendEntity(entity);
                        transaction.AddNewlyCreatedDBObject(entity, true);
                        result.StrokeEntities++;
                    }
                }

                if (closeForFill && path.Segments.Count > 0)
                {
                    var start = path.Segments[0].Start;
                    var end = path.Segments[path.Segments.Count - 1].End;
                    if (!AlmostEqual(start, end))
                    {
                        var closingLine = new Line(
                            ToCadPoint(drawing, shape, end, unitsPerPixel),
                            ToCadPoint(drawing, shape, start, unitsPerPixel));
                        closingLine.SetDatabaseDefaults(definition.Database);
                        ApplyAppearance(closingLine, color, opacity, strokeWidth);
                        definition.AppendEntity(closingLine);
                        transaction.AddNewlyCreatedDBObject(closingLine, true);
                        result.StrokeEntities++;
                    }
                }
            }
        }

        private static IEnumerable<Entity> CreateCurveEntities(
            SvgDrawing drawing,
            SvgShape shape,
            SvgSegment segment,
            double unitsPerPixel)
        {
            var line = segment as SvgLineSegment;
            if (line != null)
            {
                yield return new Line(
                    ToCadPoint(drawing, shape, line.Start, unitsPerPixel),
                    ToCadPoint(drawing, shape, line.End, unitsPerPixel));
                yield break;
            }

            var cubic = segment as SvgCubicSegment;
            if (cubic != null)
            {
                yield return CreateBezierSpline(
                    3,
                    new[]
                    {
                        ToCadPoint(drawing, shape, cubic.Start, unitsPerPixel),
                        ToCadPoint(drawing, shape, cubic.Control1, unitsPerPixel),
                        ToCadPoint(drawing, shape, cubic.Control2, unitsPerPixel),
                        ToCadPoint(drawing, shape, cubic.End, unitsPerPixel)
                    },
                    new[] { 1.0, 1.0, 1.0, 1.0 });
                yield break;
            }

            var quadratic = segment as SvgQuadraticSegment;
            if (quadratic != null)
            {
                yield return CreateBezierSpline(
                    2,
                    new[]
                    {
                        ToCadPoint(drawing, shape, quadratic.Start, unitsPerPixel),
                        ToCadPoint(drawing, shape, quadratic.Control, unitsPerPixel),
                        ToCadPoint(drawing, shape, quadratic.End, unitsPerPixel)
                    },
                    new[] { 1.0, 1.0, 1.0 });
                yield break;
            }

            var arc = segment as SvgArcSegment;
            if (arc != null)
            {
                foreach (var spline in CreateArcSplines(drawing, shape, arc, unitsPerPixel))
                {
                    yield return spline;
                }
                yield break;
            }

            throw new NotSupportedException("Unsupported SVG curve segment.");
        }

        private static Spline CreateBezierSpline(
            int degree,
            IList<Point3d> controlPoints,
            IList<double> weights)
        {
            var points = new Point3dCollection();
            var knotValues = new DoubleCollection();
            var weightValues = new DoubleCollection();
            foreach (var point in controlPoints)
            {
                points.Add(point);
            }
            foreach (var weight in weights)
            {
                weightValues.Add(weight);
            }

            for (var i = 0; i <= degree; i++)
            {
                knotValues.Add(0.0);
            }
            for (var i = 0; i <= degree; i++)
            {
                knotValues.Add(1.0);
            }

            var rational = false;
            foreach (var weight in weights)
            {
                if (Math.Abs(weight - 1.0) > 1e-12)
                {
                    rational = true;
                    break;
                }
            }

            return new Spline(
                degree,
                rational,
                false,
                false,
                points,
                knotValues,
                weightValues,
                1e-9,
                1e-9);
        }

        private static IEnumerable<Spline> CreateArcSplines(
            SvgDrawing drawing,
            SvgShape shape,
            SvgArcSegment arc,
            double unitsPerPixel)
        {
            SvgArcCenter center;
            if (!TryGetArcCenter(arc, out center))
            {
                yield return CreateBezierSpline(
                    1,
                    new[]
                    {
                        ToCadPoint(drawing, shape, arc.Start, unitsPerPixel),
                        ToCadPoint(drawing, shape, arc.End, unitsPerPixel)
                    },
                    new[] { 1.0, 1.0 });
                yield break;
            }

            var pieceCount = Math.Max(1, (int)Math.Ceiling(Math.Abs(center.DeltaAngle) / (Math.PI / 2.0)));
            for (var i = 0; i < pieceCount; i++)
            {
                var startAngle = center.StartAngle + center.DeltaAngle * i / pieceCount;
                var endAngle = center.StartAngle + center.DeltaAngle * (i + 1) / pieceCount;
                var halfDelta = (endAngle - startAngle) / 2.0;
                var middleAngle = (startAngle + endAngle) / 2.0;
                var weight = Math.Cos(halfDelta);

                var start = ArcPoint(center, startAngle);
                var end = ArcPoint(center, endAngle);
                var control = new SvgPoint(
                    center.Center.X
                        + (center.AxisX.X * Math.Cos(middleAngle)
                            + center.AxisY.X * Math.Sin(middleAngle)) / weight,
                    center.Center.Y
                        + (center.AxisX.Y * Math.Cos(middleAngle)
                            + center.AxisY.Y * Math.Sin(middleAngle)) / weight);

                if (i == 0)
                {
                    start = arc.Start;
                }
                if (i == pieceCount - 1)
                {
                    end = arc.End;
                }

                yield return CreateBezierSpline(
                    2,
                    new[]
                    {
                        ToCadPoint(drawing, shape, start, unitsPerPixel),
                        ToCadPoint(drawing, shape, control, unitsPerPixel),
                        ToCadPoint(drawing, shape, end, unitsPerPixel)
                    },
                    new[] { 1.0, weight, 1.0 });
            }
        }

        private static bool TryGetArcCenter(SvgArcSegment arc, out SvgArcCenter result)
        {
            result = new SvgArcCenter();
            if (arc.RadiusX < 1e-12
                || arc.RadiusY < 1e-12
                || AlmostEqual(arc.Start, arc.End))
            {
                return false;
            }

            var phi = arc.Rotation * Math.PI / 180.0;
            var cosPhi = Math.Cos(phi);
            var sinPhi = Math.Sin(phi);
            var dx = (arc.Start.X - arc.End.X) / 2.0;
            var dy = (arc.Start.Y - arc.End.Y) / 2.0;
            var x1 = cosPhi * dx + sinPhi * dy;
            var y1 = -sinPhi * dx + cosPhi * dy;

            var rx = arc.RadiusX;
            var ry = arc.RadiusY;
            var lambda = x1 * x1 / (rx * rx) + y1 * y1 / (ry * ry);
            if (lambda > 1.0)
            {
                var scale = Math.Sqrt(lambda);
                rx *= scale;
                ry *= scale;
            }

            var numerator = rx * rx * ry * ry
                - rx * rx * y1 * y1
                - ry * ry * x1 * x1;
            var denominator = rx * rx * y1 * y1 + ry * ry * x1 * x1;
            var factor = denominator <= 1e-20
                ? 0.0
                : (arc.LargeArc == arc.Sweep ? -1.0 : 1.0)
                    * Math.Sqrt(Math.Max(0.0, numerator / denominator));
            var cx1 = factor * rx * y1 / ry;
            var cy1 = factor * -ry * x1 / rx;

            result.Center = new SvgPoint(
                cosPhi * cx1 - sinPhi * cy1 + (arc.Start.X + arc.End.X) / 2.0,
                sinPhi * cx1 + cosPhi * cy1 + (arc.Start.Y + arc.End.Y) / 2.0);
            result.AxisX = new SvgPoint(rx * cosPhi, rx * sinPhi);
            result.AxisY = new SvgPoint(-ry * sinPhi, ry * cosPhi);

            var ux = (x1 - cx1) / rx;
            var uy = (y1 - cy1) / ry;
            var vx = (-x1 - cx1) / rx;
            var vy = (-y1 - cy1) / ry;
            result.StartAngle = Math.Atan2(uy, ux);
            result.DeltaAngle = Math.Atan2(ux * vy - uy * vx, ux * vx + uy * vy);
            if (!arc.Sweep && result.DeltaAngle > 0.0)
            {
                result.DeltaAngle -= Math.PI * 2.0;
            }
            else if (arc.Sweep && result.DeltaAngle < 0.0)
            {
                result.DeltaAngle += Math.PI * 2.0;
            }
            return true;
        }

        private static SvgPoint ArcPoint(SvgArcCenter arc, double angle)
        {
            return new SvgPoint(
                arc.Center.X + arc.AxisX.X * Math.Cos(angle) + arc.AxisY.X * Math.Sin(angle),
                arc.Center.Y + arc.AxisX.Y * Math.Cos(angle) + arc.AxisY.Y * Math.Sin(angle));
        }

        private static void TryAddFill(
            BlockTableRecord definition,
            Transaction transaction,
            SvgDrawing drawing,
            SvgShape shape,
            double unitsPerPixel,
            SvgWriteResult result)
        {
            var contours = new List<FillContour>();
            foreach (var path in shape.Paths)
            {
                var flattened = path.Flatten(
                    0.35 / Math.Max(shape.Transform.AverageScale(), 1e-6));
                var points = new List<Point2d>();
                foreach (var point in flattened)
                {
                    var cad = ToCadPoint(drawing, shape, point, unitsPerPixel);
                    var next = new Point2d(cad.X, cad.Y);
                    if (points.Count == 0 || points[points.Count - 1].GetDistanceTo(next) > 1e-9)
                    {
                        points.Add(next);
                    }
                }
                if (points.Count > 1 && points[0].GetDistanceTo(points[points.Count - 1]) < 1e-9)
                {
                    points.RemoveAt(points.Count - 1);
                }
                if (points.Count >= 3 && Math.Abs(SignedArea(points)) > 1e-12)
                {
                    contours.Add(new FillContour(points));
                }
            }

            if (contours.Count == 0)
            {
                return;
            }

            contours.Sort(delegate(FillContour left, FillContour right)
            {
                return Math.Abs(right.Area).CompareTo(Math.Abs(left.Area));
            });
            for (var i = 0; i < contours.Count; i++)
            {
                var depth = 0;
                var windingOutside = 0;
                for (var j = 0; j < i; j++)
                {
                    if (PointInPolygon(contours[i].Points[0], contours[j].Points))
                    {
                        depth++;
                        windingOutside += Math.Sign(contours[j].Area);
                    }
                }

                if (shape.Style.FillRule == "evenodd")
                {
                    contours[i].IsOuter = depth % 2 == 0;
                }
                else
                {
                    var windingInside = windingOutside + Math.Sign(contours[i].Area);
                    var outsideFilled = windingOutside != 0;
                    var insideFilled = windingInside != 0;
                    contours[i].Include = outsideFilled != insideFilled;
                    contours[i].IsOuter = !outsideFilled && insideFilled;
                }
            }

            Hatch hatch = null;
            try
            {
                hatch = new Hatch();
                hatch.SetDatabaseDefaults(definition.Database);
                ApplyAppearance(
                    hatch,
                    shape.Style.Fill,
                    shape.Style.Opacity * shape.Style.FillOpacity,
                    0.0);
                definition.AppendEntity(hatch);
                transaction.AddNewlyCreatedDBObject(hatch, true);
                hatch.SetHatchPattern(HatchPatternType.PreDefined, "SOLID");
                hatch.Associative = false;

                foreach (var contour in contours)
                {
                    if (!contour.Include)
                    {
                        continue;
                    }
                    var points = new Point2dCollection();
                    var bulges = new DoubleCollection();
                    foreach (var point in contour.Points)
                    {
                        points.Add(point);
                        bulges.Add(0.0);
                    }
                    var loopType = HatchLoopTypes.Polyline
                        | (contour.IsOuter
                            ? HatchLoopTypes.External | HatchLoopTypes.Outermost
                            : HatchLoopTypes.Default);
                    hatch.AppendLoop(loopType, points, bulges);
                }
                hatch.EvaluateHatch(true);
                result.FillEntities++;
            }
            catch (Exception ex)
            {
                if (hatch != null && !hatch.IsErased)
                {
                    hatch.Erase();
                }
                result.Warnings.Add("A complex fill was skipped: " + ex.Message);
            }
        }

        private static Point3d ToCadPoint(
            SvgDrawing drawing,
            SvgShape shape,
            SvgPoint point,
            double unitsPerPixel)
        {
            var transformed = shape.Transform.Transform(point);
            return new Point3d(
                (transformed.X - drawing.MinX) * unitsPerPixel,
                (drawing.MaxY - transformed.Y) * unitsPerPixel,
                0.0);
        }

        private static void ApplyAppearance(Entity entity, SvgColor color, double opacity, double strokeWidthPx)
        {
            if (color != null)
            {
                entity.Color = Color.FromRgb(color.R, color.G, color.B);
            }
            entity.Transparency = new Transparency((byte)Math.Round(255.0 * Clamp01(opacity)));
            if (strokeWidthPx > 0.0)
            {
                entity.LineWeight = NearestLineWeight(strokeWidthPx * 25.4 / 96.0);
            }
        }

        private static LineWeight NearestLineWeight(double millimeters)
        {
            var hundredths = (int)Math.Round(millimeters * 100.0);
            var values = new[]
            {
                0, 5, 9, 13, 15, 18, 20, 25, 30, 35, 40, 50, 53, 60,
                70, 80, 90, 100, 106, 120, 140, 158, 200, 211
            };
            var nearest = values[0];
            foreach (var value in values)
            {
                if (Math.Abs(value - hundredths) < Math.Abs(nearest - hundredths))
                {
                    nearest = value;
                }
            }
            return (LineWeight)nearest;
        }

        private static double UnitsPerCssPixel(UnitsValue units)
        {
            const double metersPerPixel = 0.0254 / 96.0;
            double metersPerUnit;
            switch (units)
            {
                case UnitsValue.Inches:
                case UnitsValue.USSurveyInch:
                    metersPerUnit = 0.0254;
                    break;
                case UnitsValue.Feet:
                case UnitsValue.USSurveyFeet:
                    metersPerUnit = 0.3048;
                    break;
                case UnitsValue.Yards:
                case UnitsValue.USSurveyYard:
                    metersPerUnit = 0.9144;
                    break;
                case UnitsValue.Miles:
                case UnitsValue.USSurveyMile:
                    metersPerUnit = 1609.344;
                    break;
                case UnitsValue.Millimeters:
                case UnitsValue.Undefined:
                    metersPerUnit = 0.001;
                    break;
                case UnitsValue.Centimeters:
                    metersPerUnit = 0.01;
                    break;
                case UnitsValue.Decimeters:
                    metersPerUnit = 0.1;
                    break;
                case UnitsValue.Meters:
                    metersPerUnit = 1.0;
                    break;
                case UnitsValue.Dekameters:
                    metersPerUnit = 10.0;
                    break;
                case UnitsValue.Hectometers:
                    metersPerUnit = 100.0;
                    break;
                case UnitsValue.Kilometers:
                    metersPerUnit = 1000.0;
                    break;
                case UnitsValue.MicroInches:
                    metersPerUnit = 0.0254e-6;
                    break;
                case UnitsValue.Mils:
                    metersPerUnit = 0.0254e-3;
                    break;
                case UnitsValue.Nanometers:
                    metersPerUnit = 1e-9;
                    break;
                case UnitsValue.Microns:
                    metersPerUnit = 1e-6;
                    break;
                default:
                    metersPerUnit = 0.001;
                    break;
            }
            return metersPerPixel / metersPerUnit;
        }

        private static void OrientReferenceToCurrentUcs(
            BlockReference reference,
            Editor editor,
            Point3d insertionPoint)
        {
            var ucs = editor.CurrentUserCoordinateSystem.CoordinateSystem3d;
            var orientation = Matrix3d.AlignCoordinateSystem(
                Point3d.Origin,
                Vector3d.XAxis,
                Vector3d.YAxis,
                Vector3d.ZAxis,
                insertionPoint,
                ucs.Xaxis,
                ucs.Yaxis,
                ucs.Zaxis);
            reference.TransformBy(orientation);
        }

        private static string SanitizeBlockName(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return "SVG";
            }

            var invalid = "<>/\\\":;?*|,=`";
            var chars = value.Trim().ToCharArray();
            for (var i = 0; i < chars.Length; i++)
            {
                if (char.IsControl(chars[i]) || invalid.IndexOf(chars[i]) >= 0)
                {
                    chars[i] = '_';
                }
            }
            var result = new string(chars).Trim(' ', '.');
            if (result.StartsWith("*", StringComparison.Ordinal))
            {
                result = "SVG_" + result.TrimStart('*');
            }
            return string.IsNullOrWhiteSpace(result) ? "SVG" : result;
        }

        private static string NextBlockName(string baseName, BlockTable blockTable)
        {
            if (!blockTable.Has(baseName))
            {
                return baseName;
            }
            var index = 1;
            while (blockTable.Has(baseName + "_" + index.ToString("D3")))
            {
                index++;
            }
            return baseName + "_" + index.ToString("D3");
        }

        private static double SignedArea(IList<Point2d> points)
        {
            var area = 0.0;
            for (var i = 0; i < points.Count; i++)
            {
                var next = (i + 1) % points.Count;
                area += points[i].X * points[next].Y - points[next].X * points[i].Y;
            }
            return area / 2.0;
        }

        private static bool PointInPolygon(Point2d point, IList<Point2d> polygon)
        {
            var inside = false;
            for (int i = 0, j = polygon.Count - 1; i < polygon.Count; j = i++)
            {
                var a = polygon[i];
                var b = polygon[j];
                if ((a.Y > point.Y) != (b.Y > point.Y)
                    && point.X < (b.X - a.X) * (point.Y - a.Y) / (b.Y - a.Y) + a.X)
                {
                    inside = !inside;
                }
            }
            return inside;
        }

        private static double Clamp01(double value)
        {
            return Math.Max(0.0, Math.Min(1.0, value));
        }

        private static bool AlmostEqual(SvgPoint left, SvgPoint right)
        {
            return Math.Abs(left.X - right.X) < 1e-9
                && Math.Abs(left.Y - right.Y) < 1e-9;
        }

        private sealed class FillContour
        {
            public FillContour(List<Point2d> points)
            {
                Points = points;
                Area = SignedArea(points);
            }

            public readonly List<Point2d> Points;
            public readonly double Area;
            public bool Include = true;
            public bool IsOuter;
        }

        private sealed class SvgArcCenter
        {
            public SvgPoint Center;
            public SvgPoint AxisX;
            public SvgPoint AxisY;
            public double StartAngle;
            public double DeltaAngle;
        }
    }
}
