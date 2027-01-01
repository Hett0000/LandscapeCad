using System;
using System.Collections.Generic;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;

namespace H2Slope
{
    internal static class SlopeGraphic
    {
        internal static IEnumerable<Entity> Arrow(Point3d center, Vector3d tangent, double height,
            int shape, int style, double size)
        {
            if (shape == 3)
                yield break;

            var axis = tangent * height;
            var left = new Vector3d(-axis.Y, axis.X, 0);
            double half = Math.Max(2.5, size * 0.70);
            yield return new Line(center - axis * half, center + axis * half) { ColorIndex = 3 };
            if (shape == 2 || style == 5)
                yield break;

            var direction = shape == 0 ? axis : -axis;
            var tip = center + direction * half;
            if (NeedsFlip(Math.Atan2(tangent.Y, tangent.X)))
                left = -left;
            var back = tip - direction * size;
            var wing = left * (size * 0.30);
            switch (style)
            {
                case 0:
                    yield return new Solid(tip, back + wing * 0.5, back - wing * 0.5) { ColorIndex = 3 };
                    break;
                case 1:
                    yield return new Solid(tip, back, back + wing) { ColorIndex = 3 };
                    break;
                case 2:
                    yield return new Circle(tip, Vector3d.ZAxis, height * size * 0.22) { ColorIndex = 3 };
                    break;
                case 3:
                    yield return new Line(tip - left * size * 0.27, tip + left * size * 0.27) { ColorIndex = 3 };
                    break;
                case 4:
                    var diagonal = (left + direction) * (size * 0.28);
                    yield return new Line(tip - diagonal, tip + diagonal) { ColorIndex = 3 };
                    break;
            }
        }

        internal static int ReadableShape(double angle, int shape)
        {
            return shape < 2 && NeedsFlip(angle) ? 1 - shape : shape;
        }

        internal static double TextAngle(double angle)
        {
            return Drawing.Normalize(NeedsFlip(angle) ? angle + Math.PI : angle);
        }

        private static bool NeedsFlip(double angle)
        {
            double cosine = Math.Cos(angle);
            return cosine < -1e-10 || Math.Abs(cosine) <= 1e-10 && Math.Sin(angle) < 0;
        }

        internal static void PlaceText(DBText text, ObjectId style, string label, double height,
            double width, Point3d position, double angle)
        {
            text.TextStyleId = style;
            text.ColorIndex = 7;
            text.TextString = label;
            text.Height = height;
            text.WidthFactor = width;
            text.Justify = AttachmentPoint.BaseLeft;
            text.Rotation = angle;
            text.Position = position;
        }

        internal static Point3d TextPosition(ObjectId style, string label, double height, double width,
            Point3d shaftCenter, double angle, double gap, bool below = false)
        {

            // Measure in text coordinates. A baseline-left insertion avoids
            // AttributeReference.AdjustAlignment relocating text as a block scales.
            using (var measure = new DBText())
            {
                measure.TextStyleId = style;
                measure.TextString = label;
                measure.Height = height;
                measure.WidthFactor = width;
                double center = label.Length * height * width * 0.26;
                double edge = below ? height : 0;
                try
                {
                    var bounds = measure.GeometricExtents;
                    center = (bounds.MinPoint.X + bounds.MaxPoint.X) * 0.5;
                    edge = below ? bounds.MaxPoint.Y : bounds.MinPoint.Y;
                }
                catch (Autodesk.AutoCAD.Runtime.Exception ex)
                {
                    if (ex.ErrorStatus != Autodesk.AutoCAD.Runtime.ErrorStatus.InvalidExtents)
                        throw;
                }
                var axis = new Vector3d(Math.Cos(angle), Math.Sin(angle), 0);
                var normal = new Vector3d(-axis.Y, axis.X, 0);
                return shaftCenter - axis * center + normal * ((below ? -height * gap : height * gap) - edge);
            }
        }
    }
}
