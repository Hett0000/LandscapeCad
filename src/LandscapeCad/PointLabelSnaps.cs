using System;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;

namespace CadPlugins.LandscapeCad
{
    internal sealed class PointLabelSnaps : OsnapOverrule
    {
        private static PointLabelSnaps active;
        private static RXClass LeaderClass => RXObject.GetClass(typeof(MLeader));

        internal static void Register()
        {
            if (active != null) return;
            active = new PointLabelSnaps();
            active.SetXDataFilter(PointLabelGrips.AppName);
            AddOverrule(LeaderClass, active, false);
        }

        internal static void Unregister()
        {
            if (active == null) return;
            RemoveOverrule(LeaderClass, active);
            active.Dispose();
            active = null;
        }

        public override void GetObjectSnapPoints(Entity entity, ObjectSnapModes mode, IntPtr marker,
            Point3d pick, Point3d last, Matrix3d view, Point3dCollection points, IntegerCollection ids)
        {
            if (!AddLeaderPoints((MLeader)entity, mode, pick, points, Matrix3d.Identity))
                base.GetObjectSnapPoints(entity, mode, marker, pick, last, view, points, ids);
        }

        public override void GetObjectSnapPoints(Entity entity, ObjectSnapModes mode, IntPtr marker,
            Point3d pick, Point3d last, Matrix3d view, Point3dCollection points, IntegerCollection ids, Matrix3d insertion)
        {
            if (!AddLeaderPoints((MLeader)entity, mode, pick, points, insertion))
                base.GetObjectSnapPoints(entity, mode, marker, pick, last, view, points, ids, insertion);
        }

        private static bool AddLeaderPoints(MLeader leader, ObjectSnapModes mode, Point3d pick,
            Point3dCollection output, Matrix3d insertion)
        {
            if (!PointLabelGrips.TryLine(leader, out var line)) return false;
            if (mode == ObjectSnapModes.ModeIns || mode == ObjectSnapModes.ModeNode) return true;
            if (mode != ObjectSnapModes.ModeEnd && mode != ObjectSnapModes.ModeMid && mode != ObjectSnapModes.ModeNear)
                return false;

            var points = PointLabelGrips.Positions(leader, line);
            for (var i = 0; i < points.Length; i++) points[i] = points[i].TransformBy(insertion);
            if (mode == ObjectSnapModes.ModeEnd)
            {
                foreach (var point in points) output.Add(point);
            }
            else
            {
                for (var i = 1; i < points.Length; i++)
                {
                    var start = points[i - 1];
                    var span = points[i] - start;
                    if (span.Length < 1e-9) continue;
                    var t = mode == ObjectSnapModes.ModeMid ? 0.5 :
                        Math.Min(1, Math.Max(0, (pick - start).DotProduct(span) / span.DotProduct(span)));
                    output.Add(start + span * t);
                }
            }
            return true;
        }
    }
}
