using System;
using System.Collections.Generic;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;

namespace CadPlugins.LandscapeCad
{
    internal sealed class LabelGripAlignment
    {
        private readonly int grip;
        private readonly Point3d[] points;
        private readonly Vector3d tailAxis;
        private readonly Vector3d right;
        private readonly Vector3d up;
        private readonly Editor editor;
        private double tolerance;
        private ViewBounds window;
        private readonly IReadOnlyList<Point3d> targets;

        // View centre is in display coordinates. Test individual snap points,
        // even when only part of a leader or index block is on the screen.
        internal readonly struct ViewBounds
        {
            readonly Vector3d right, up;
            readonly Point3d centre;
            readonly double halfWidth, halfHeight;
            internal ViewBounds(ViewTableRecord view)
            {
                var plane = Matrix3d.PlaneToWorld(view.ViewDirection);
                right = Vector3d.XAxis.TransformBy(plane).RotateBy(-view.ViewTwist, view.ViewDirection);
                up = Vector3d.YAxis.TransformBy(plane).RotateBy(-view.ViewTwist, view.ViewDirection);
                centre = view.Target + right * view.CenterPoint.X + up * view.CenterPoint.Y;
                halfWidth = view.Width * .5;
                halfHeight = view.Height * .5;
            }
            internal bool Contains(Point3d point)
            {
                var delta = point - centre;
                return Math.Abs(delta.DotProduct(right)) <= halfWidth && Math.Abs(delta.DotProduct(up)) <= halfHeight;
            }
        }

        private void RefreshView()
        {
            if (editor == null) return;
            using (var view = editor.GetCurrentView())
            {
                window = new ViewBounds(view);
                tolerance = BlockFindMarkers.UnitsPerPixel(view) * 10;
            }
        }
        internal bool Visible(Point3d p) => editor == null || window.Contains(p);
        internal double Pixel => tolerance / 10;

        // A free centre or section endpoint can align in both directions at
        // once. The individual guides may come from different symbols.
        internal (Point3d Position,Point3d? Column,Point3d? Row) ResolvePoint(Point3d cursor)
        {
            RefreshView();
            var column=Nearest(cursor,cursor,right);
            var row=Nearest(cursor,cursor,up);
            var position=cursor;
            if(column.HasValue)position+=right*(column.Value-cursor).DotProduct(right);
            if(row.HasValue)position+=up*(row.Value-cursor).DotProduct(up);
            if(!Visible(position))return (cursor,null,null);
            return (position,column,row);
        }

        internal LabelGripAlignment(int grip, Point3d[] points, Vector3d tailAxis, Vector3d right,
            double tolerance, IReadOnlyList<Point3d> targets, Editor editor = null)
        {
            this.grip = grip;
            this.points = points;
            this.tailAxis = tailAxis;
            this.right = right;
            up = Vector3d.ZAxis.CrossProduct(right);
            this.tolerance = tolerance;
            this.targets = targets;
            this.editor = editor;
        }

        internal (Point3d Position, Point3d? Guide) Resolve(Point3d cursor, bool shift, bool freeEnd = false)
        {
            RefreshView();
            var bend = points[1];
            var desired = new Point3d(cursor.X, cursor.Y, bend.Z);
            if (grip == 2 && !freeEnd) desired = bend + tailAxis * (desired - bend).DotProduct(tailAxis);
            if (shift && grip == 1)
            {
                var head = points[0];
                var fromHead = desired - head;
                var x = fromHead.DotProduct(right);
                var y = fromHead.DotProduct(up);
                var axis = Math.Abs(x) >= Math.Abs(y) ? right : up;
                var hit = OnAxis(desired, new Point3d(head.X,head.Y,bend.Z), axis);
                if(hit.Guide.HasValue)return hit;
                return (hit.Position, Visible(head) && Visible(hit.Position) ? (Point3d?)head : null);
            }

            // The cursor and the projected landing can be far apart after a
            // viewport twist. Measure the aperture before projecting the tail.
            var nearest = Nearest(cursor, desired, grip == 2 ? right : up);
            if (!nearest.HasValue) return (desired, null);
            if (grip == 1) return (desired + up * (nearest.Value - desired).DotProduct(up), nearest);
            if (freeEnd) return (desired + right * (nearest.Value - desired).DotProduct(right), nearest);
            return TryAlignEnd(bend, tailAxis, right, nearest.Value, out var aligned) && Visible(aligned) ? (aligned, nearest) : (desired, null);
        }

        // Keep the active axis while intersecting the nearest peer's guide.
        // UCS axes can differ from the view axes used for alignment.
        internal (Point3d Position, Point3d? Guide) ResolveIndexBend(Point3d cursor, Point3d origin, Vector3d axis)
        {
            RefreshView();
            return OnAxis(cursor,origin,axis);
        }

        private (Point3d Position, Point3d? Guide) OnAxis(Point3d cursor, Point3d origin, Vector3d axis)
        {
            var projected = origin + axis * (cursor - origin).DotProduct(axis);
            var normal = Math.Abs(axis.DotProduct(right)) >= Math.Abs(axis.DotProduct(up)) ? right : up;
            var peer = Nearest(projected, projected, normal);
            if (peer.HasValue && TryAlignEnd(origin, axis, normal, peer.Value, out var snapped) && Visible(snapped))
                return (snapped, peer);
            return (projected, null);
        }

        private Point3d? Nearest(Point3d cursor, Point3d desired, Vector3d normal)
        {
            if (!Visible(desired)) return null;
            Point3d? nearest = null;
            var best = tolerance;
            var screenDistance = double.PositiveInfinity;
            foreach (var target in targets)
            {
                var delta = target - desired;
                var miss = Math.Abs((target - cursor).DotProduct(normal));
                var separation = delta.DotProduct(delta);
                if (miss > best || Math.Abs(miss - best) < 1e-9 && separation >= screenDistance) continue;
                if (!Visible(target)) continue;
                best = miss;
                screenDistance = separation;
                nearest = new Point3d(target.X, target.Y, desired.Z);
            }
            return nearest;
        }

        // Project onto the closest view diagonal. When snapping, move along the
        // same diagonal to the target bend's height so the first segment stays at 45°.
        internal (Point3d Position, Point3d? Guide) ResolveDiagonal(Point3d cursor)
        {
            var origin = points[0];
            var delta = cursor - origin;
            var x = delta.DotProduct(right);
            var y = delta.DotProduct(up);
            var run = (Math.Abs(x) + Math.Abs(y)) * 0.5;
            var direction = (x < 0 ? -right : right) + (y < 0 ? -up : up);
            var projected = origin + direction * run;
            var target = Resolve(projected, false).Guide;
            if (target.HasValue)
            {
                var rise = (target.Value - origin).DotProduct(up);
                if (Math.Abs(rise) > 1e-9 && (rise < 0) == (y < 0))
                {
                    var snapped = origin + direction * Math.Abs(rise);
                    if(Visible(snapped))return (snapped, target);
                }
            }
            return (projected, null);
        }

        internal static bool TryAlignEnd(Point3d bend, Vector3d tailAxis, Vector3d right, Point3d target, out Point3d end)
        {
            var horizontal = tailAxis.DotProduct(right);
            end = bend;
            if (Math.Abs(horizontal) < 1e-7) return false;
            end += tailAxis * ((target - bend).DotProduct(right) / horizontal);
            return true;
        }

        internal bool PeerOffset(int peerGrip, Point3d[] peer, Vector3d peerAxis, Point3d destination, out Vector3d offset)
        {
            if (peerGrip == 1)
            {
                offset = up * (destination - points[1]).DotProduct(up);
                return true;
            }
            var canAlign = TryAlignEnd(peer[1], peerAxis, right, destination, out var end);
            offset = end - peer[2];
            return canAlign;
        }
    }
}
