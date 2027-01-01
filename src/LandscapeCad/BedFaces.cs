using System;
using System.Collections.Generic;
using System.Linq;
using NetTopologySuite.Geometries;
using NetTopologySuite.Index.Strtree;
using NetTopologySuite.Operation.Overlay;
using NetTopologySuite.Operation.OverlayNG;
using NetTopologySuite.Operation.Polygonize;

namespace CadPlugins.LandscapeCad
{
    internal static class BedFaces
    {
        internal static readonly GeometryFactory Factory = new GeometryFactory();
        private sealed class Edge
        {
            internal LineSegment Segment;
            internal readonly List<Coordinate> Cuts = new List<Coordinate>();
        }

        internal static IEnumerable<Polygon> Extract(IList<LineString> lines, double tolerance, IList<Polygon> existing)
        {
            if (lines.Count == 0) yield break;
            var bounds = new Envelope();
            foreach (var line in lines) bounds.ExpandToInclude(line.EnvelopeInternal);
            var magnitude = new[] { bounds.MinX, bounds.MaxX, bounds.MinY, bounds.MaxY }.Max(Math.Abs);
            var grid = Math.Max(1e-9, Math.Max(magnitude * 1e-14, tolerance * 1e-8));
            var precision = new PrecisionModel(1 / grid);
            var noded = UnaryUnionNG.Union(lines.Cast<Geometry>(), Factory, precision);
            if (tolerance > 0) noded = CloseGaps(noded, tolerance, precision);
            var polygonizer = new Polygonizer();
            polygonizer.Add(noded);
            var previous = new STRtree<Polygon>();
            foreach (var p in existing) previous.Insert(p.EnvelopeInternal, p);
            foreach (Polygon face in polygonizer.GetPolygons())
            {
                Geometry available = face;
                foreach (var used in previous.Query(face.EnvelopeInternal))
                {
                    if (available.IsEmpty) break;
                    available = OverlayNG.Overlay(available, used, SpatialFunction.Difference, precision);
                }
                foreach (var piece in SimplePolygons(available, precision)) yield return piece;
            }
        }

        // Node the original network first. A real junction must never be interpreted as a gap.
        private static Geometry CloseGaps(Geometry noded, double tolerance, PrecisionModel precision)
        {
            var degree = new Dictionary<Coordinate,int>();
            var edges = new List<Edge>();
            var index = new STRtree<Edge>();
            for (int i = 0; i < noded.NumGeometries; i++)
            {
                var points = noded.GetGeometryN(i).Coordinates;
                for (int j = 1; j < points.Length; j++)
                {
                    var edge = new Edge { Segment = new LineSegment(points[j-1], points[j]) };
                    edges.Add(edge);
                    index.Insert(new Envelope(points[j-1], points[j]), edge);
                    foreach (var p in new[] { points[j-1], points[j] })
                        degree[p] = degree.TryGetValue(p, out var value) ? value + 1 : 1;
                }
            }
            var connections = new List<Geometry>();
            var repairs = new NetTopologySuite.Index.Quadtree.Quadtree<LineSegment>();
            var intersection = new NetTopologySuite.Algorithm.RobustLineIntersector();
            foreach (var edge in edges)
            foreach (var tip in new[] { edge.Segment.P0, edge.Segment.P1 })
            {
                if (degree[tip] != 1) continue;
                var window = new Envelope(tip);
                window.ExpandBy(tolerance);
                var from = tip.Equals2D(edge.Segment.P0) ? edge.Segment.P1 : edge.Segment.P0;
                Edge nearest = null;
                Coordinate end = null;
                double best = tolerance;
                foreach (var candidate in index.Query(window))
                {
                    var segment = candidate.Segment;
                    if (candidate == edge || segment.P0.Equals2D(from) || segment.P1.Equals2D(from)) continue;
                    var hit = segment.ClosestPoint(tip);
                    var distance = tip.Distance(hit);
                    if (distance == 0 || distance > best) continue;
                    if ((tip.X-from.X)*(hit.X-tip.X) + (tip.Y-from.Y)*(hit.Y-tip.Y) < -1e-10) continue;
                    if (end != null && distance == best && hit.CompareTo(end) >= 0) continue;
                    nearest = candidate;
                    end = hit;
                    best = distance;
                }
                if (nearest == null) continue;
                var reach = new Envelope(tip, end);
                if (repairs.Query(reach).Any(other =>
                {
                    intersection.ComputeIntersection(tip, end, other.P0, other.P1);
                    return intersection.IsProper;
                })) continue;
                repairs.Insert(reach, new LineSegment(tip,end));
                nearest.Cuts.Add(end);
                connections.Add(Factory.CreateLineString(new[] { tip, end }));
            }
            if (connections.Count == 0) return noded;
            foreach (var edge in edges)
            {
                var segment = edge.Segment;
                var points = new[] { segment.P0 }.Concat(edge.Cuts.OrderBy(segment.ProjectionFactor))
                    .Concat(new[] { segment.P1 }).Distinct().ToArray();
                connections.Add(Factory.CreateLineString(points));
            }
            return UnaryUnionNG.Union(connections, Factory, precision);
        }

        // A single closed PLINE cannot describe a hole. Cut the surrounding face through
        // the interior of one hole, leaving the island as its own separate face.
        private static IEnumerable<Polygon> SimplePolygons(Geometry input, PrecisionModel precision)
        {
            if (input.IsEmpty || input.Dimension != Dimension.Surface) yield break;
            if (!(input is Polygon face))
            {
                for (int i = 0; i < input.NumGeometries; i++)
                    foreach (var p in SimplePolygons(input.GetGeometryN(i), precision)) yield return p;
                yield break;
            }
            if (face.NumInteriorRings == 0) { yield return face; yield break; }
            var hole = Factory.CreatePolygon(face.GetInteriorRingN(0).Coordinates);
            var y = hole.InteriorPoint.Y;
            var box = face.EnvelopeInternal;
            foreach (var half in new[] { new Envelope(box.MinX,box.MaxX,box.MinY,y), new Envelope(box.MinX,box.MaxX,y,box.MaxY) })
            {
                var clipped = OverlayNG.Overlay(face, Factory.ToGeometry(half), SpatialFunction.Intersection, precision);
                if (clipped.EqualsTopologically(face))
                {
                    var triangles = NetTopologySuite.Triangulate.Polygon.PolygonTriangulator.Triangulate(face);
                    for (int i = 0; i < triangles.NumGeometries; i++) yield return (Polygon)triangles.GetGeometryN(i);
                    yield break;
                }
                foreach (var p in SimplePolygons(clipped, precision)) yield return p;
            }
        }
    }
}
