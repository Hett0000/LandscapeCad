using System;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;

namespace CadPlugins.LandscapeCad
{
    internal sealed class PointLabelRotation : ObjectOverrule
    {
        private static PointLabelRotation active;
        private static RXClass LeaderClass => RXObject.GetClass(typeof(MLeader));

        internal static void Register()
        {
            if (active != null) return;
            active = new PointLabelRotation();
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

        private struct Geometry
        {
            internal double Angle, Distance;
            internal Vector3d Leg;

            internal Geometry(MLeader leader, int line)
            {
                var axis = ViewLabelGeometry.Axis(leader);
                var bend = leader.GetVertex(line, 1);
                Angle = Math.Atan2(axis.Y, axis.X);
                Distance = (ViewLabelGeometry.End(leader, line) - bend).DotProduct(axis);
                Leg = bend - leader.GetFirstVertex(line);
            }

            internal Geometry(TypedValue[] values)
            {
                Angle = (double)values[2].Value;
                Distance = (double)values[3].Value;
                Leg = new Vector3d((double)values[4].Value, (double)values[5].Value, (double)values[6].Value);
            }

            internal bool SameDirection(Vector3d direction) =>
                (Vector3d.XAxis.RotateBy(Angle, Vector3d.ZAxis) - direction).Length < 1e-9;

            internal void Write(MLeader leader,int? flags=null)
            {
                using (var info = new ResultBuffer(
                    new TypedValue((int)DxfCode.ExtendedDataRegAppName, PointLabelGrips.AppName),
                    new TypedValue((int)DxfCode.ExtendedDataInteger16, 2),
                    Real(Angle), Real(Distance), Real(Leg.X), Real(Leg.Y), Real(Leg.Z)))
                {
                    int value=flags??Flags(leader);
                    if(value!=0)info.Add(new TypedValue(1070,(short)value));
                    leader.XData = info;
                }
            }

            private static TypedValue Real(double value) => new TypedValue((int)DxfCode.ExtendedDataReal, value);
        }

        internal static int Flags(MLeader leader)
        {
            using(var data=leader.GetXDataForApplication(PointLabelGrips.AppName)){
                var a=data?.AsArray();
                return a?.Length==8&&a[7].TypeCode==1070?Convert.ToInt32(a[7].Value):0;
            }
        }
        internal static void Stamp(MLeader leader, int line,int? flags=null) => new Geometry(leader, line).Write(leader,flags);

        public override void Close(DBObject subject)
        {
            var leader = (MLeader)subject;
            try
            {
                if (leader.IsWriteEnabled && leader.IsModified && !leader.IsErased && PointLabelGrips.TryLine(leader, out var line))
                    RestoreTail(leader, line);
            }
            catch (Autodesk.AutoCAD.Runtime.Exception error)
            {
                System.Diagnostics.Trace.WriteLine(error.Message);
            }
            finally { base.Close(subject); }
        }

        private static void RestoreTail(MLeader leader, int line)
        {
            TypedValue[] values;
            using (var info = leader.GetXDataForApplication(PointLabelGrips.AppName)) values = info?.AsArray();
            if (values == null) return;
            var previous = values.Length == 7 || values.Length == 8 ? new Geometry(values) : (Geometry?)null;
            var current = new Geometry(leader, line);
            using (var text = leader.MText)
            {
                var direction = new Vector3d(text.Direction.X, text.Direction.Y, 0);
                if (direction.Length < 1e-9) return;
                direction = direction.GetNormal();
                var sameLeg = previous.HasValue && (previous.Value.Leg - current.Leg).Length < 1e-7;
                var changedAngle = sameLeg && !previous.Value.SameDirection(direction);
                var bendToTail = leader.GetLastVertex(line) - leader.GetVertex(line, 1);
                var end = leader.GetLastVertex(line);
                var pointTolerance = Math.Max(1e-7, Math.Max(Math.Abs(end.X), Math.Abs(end.Y)) * 1e-14);
                var offAxis = bendToTail.CrossProduct(direction).Length > pointTolerance;
                var exact = ViewLabelGeometry.UsesExactEnd(leader);
                var lostGap = exact && !ViewLabelGeometry.SplitText(leader) && (leader.ConnectionPoint(ViewLabelGeometry.TextSide(leader, line)) -
                    leader.GetLastVertex(line)).DotProduct(Vector3d.ZAxis.CrossProduct(direction)) <= 1e-7;
                if (changedAngle || offAxis || lostGap)
                {
                    // The stock rotation property edits the text orientation while the old tail remains behind.
                    // Write the pivot correction before close so it shares the native edit's undo record.
                    var distance = changedAngle || offAxis
                        ? previous?.Distance ?? (text.Attachment == AttachmentPoint.TopRight ? -1 : 1) *
                          (bendToTail.Length + (exact ? 0 : text.ActualWidth))
                        : current.Distance;
                    ViewLabelGeometry.RotateAtBend(leader, line, direction, distance);
                    current = new Geometry(leader, line);
                }
            }
            if (!previous.HasValue || !previous.Value.SameDirection(Vector3d.XAxis.RotateBy(current.Angle, Vector3d.ZAxis)) ||
                Math.Abs(previous.Value.Distance - current.Distance) > 1e-7 || (previous.Value.Leg - current.Leg).Length > 1e-7)
                current.Write(leader);
        }
    }
}
