using System;
using System.Collections.Generic;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;

namespace CadPlugins.LandscapeCad
{
    internal static class RegionGeometry
    {
        internal static bool Supported(Polyline poly) =>
            poly != null && poly.Closed && poly.NumberOfVertices >= 2 &&
            poly.Normal.IsEqualTo(Vector3d.ZAxis);

        internal static Region Shape(Polyline poly)
        {
            if (!Supported(poly))
                throw new InvalidOperationException("区域须为 XY 平面上有效的闭合二维多段线。");

            var curves = new DBObjectCollection();
            try
            {
                poly.Explode(curves);
                var shapes = Region.CreateFromCurves(curves);
                if (shapes.Count == 1 && shapes[0] is Region region)
                {
                    try
                    {
                        var area = poly.Area;
                        if (region.Area > 0 && Math.Abs(region.Area - area) <= Math.Max(area * 1e-8, 1e-10))
                            return region;
                    }
                    catch
                    {
                        region.Dispose();
                        throw;
                    }
                }
                foreach (DBObject shape in shapes) shape.Dispose();
                throw new InvalidOperationException("边界自交或面积无效。");
            }
            finally
            {
                foreach (DBObject curve in curves) curve.Dispose();
            }
        }

        internal static Region Net(Polyline outer, IEnumerable<Polyline> holes)
        {
            var result = Shape(outer);
            try
            {
                foreach (var hole in holes)
                {
                    if (hole == null || Math.Abs(outer.Elevation - hole.Elevation) > 1e-7)
                        throw new InvalidOperationException("内岛已删除或与外界不共面。");
                    using (var part = Shape(hole))
                    {
                        var innerArea = part.Area;
                        using (var before = (Region)result.Clone())
                        {
                            result.BooleanOperation(BooleanOperationType.BoolSubtract, part);
                            if (result.IsNull || Math.Abs(before.Area - result.Area - innerArea) > Math.Max(innerArea * 1e-8, 1e-10))
                                throw new InvalidOperationException("内岛须完全在外界以内且互不重叠。");
                        }
                    }
                }
                return result;
            }
            catch
            {
                result.Dispose();
                throw;
            }
        }

        internal static double SquareMeters(double area, ProjectSettings settings)
        {
            var metersPerUnit = settings.MillimetersPerUnit / 1000.0;
            return area * metersPerUnit * metersPerUnit;
        }

        internal static double Plants(double squareMeters, double density)
        {
            var raw = squareMeters * density;
            var integral = Math.Round(raw);
            if (Math.Abs(raw - integral) <= Math.Max(1, raw) * 1e-12) raw = integral;
            return Math.Ceiling(raw);
        }

        internal static double Overlap(Region first, Region second)
        {
            var a = first.GeometricExtents;
            var b = second.GeometricExtents;
            if (a.MaxPoint.X <= b.MinPoint.X || b.MaxPoint.X <= a.MinPoint.X ||
                a.MaxPoint.Y <= b.MinPoint.Y || b.MaxPoint.Y <= a.MinPoint.Y ||
                Math.Abs(a.MinPoint.Z - b.MinPoint.Z) > 1e-7) return 0;
            using (var left = (Region)first.Clone())
            using (var right = (Region)second.Clone())
            {
                left.BooleanOperation(BooleanOperationType.BoolIntersect, right);
                return left.IsNull ? 0 : left.Area;
            }
        }

    }
}
