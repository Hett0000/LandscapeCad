using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using CadApp = Autodesk.AutoCAD.ApplicationServices.Core.Application;

namespace CadPlugins.LandscapeCad
{
    internal static class ViewLabelGeometry
    {
        internal static Vector3d ViewHorizontal(Editor ed)
        {
            using (var view = ed.GetCurrentView())
            {
                var normal = view.ViewDirection.GetNormal();
                var screenUp = Vector3d.YAxis.TransformBy(Matrix3d.PlaneToWorld(normal)).RotateBy(-view.ViewTwist, normal);
                var right = screenUp.CrossProduct(normal);
                var axis = screenUp.CrossProduct(Vector3d.ZAxis);
                if (axis.Length < 1e-9) axis = new Vector3d(right.X, right.Y, 0);
                return (axis.DotProduct(right) < 0 ? -axis : axis).GetNormal();
            }
        }

        internal static Vector3d Axis(MLeader leader)
        {
            using (var plane = leader.GetPlane()) return plane.GetCoordinateSystem().Xaxis.GetNormal();
        }

        internal static void Configure(MLeader leader, bool split)
        {
            leader.EnableLanding = true;
            leader.EnableDogleg = false;
            leader.LandingGap = 0;
            leader.TextAngleType = TextAngleType.HorizontalAngle;
            leader.TextAttachmentDirection = TextAttachmentDirection.AttachmentHorizontal;
            SetAttachment(leader, split ? TextAttachmentType.AttachmentMiddle : TextAttachmentType.AttachmentBottomOfBottom);
        }

        private static void SetAttachment(MLeader leader, TextAttachmentType attachment)
        {
            leader.SetTextAttachmentType(attachment, LeaderDirectionType.LeftLeader);
            leader.SetTextAttachmentType(attachment, LeaderDirectionType.RightLeader);
        }

        internal static bool SplitText(MLeader leader) =>
            leader.GetTextAttachmentType(LeaderDirectionType.LeftLeader) == TextAttachmentType.AttachmentMiddle &&
            leader.GetTextAttachmentType(LeaderDirectionType.RightLeader) == TextAttachmentType.AttachmentMiddle;

        internal static bool UsesExactEnd(MLeader leader) => SplitText(leader) ||
            leader.GetTextAttachmentType(LeaderDirectionType.LeftLeader) == TextAttachmentType.AttachmentBottomOfBottom &&
            leader.GetTextAttachmentType(LeaderDirectionType.RightLeader) == TextAttachmentType.AttachmentBottomOfBottom;

        internal static Point3d End(MLeader leader, int line)
        {
            if (UsesExactEnd(leader)) return leader.GetLastVertex(line);
            var axis = Axis(leader);
            var direction = (leader.GetLastVertex(line) - leader.GetVertex(line, 1)).DotProduct(axis) < 0 ? -axis : axis;
            return leader.ConnectionPoint(direction);
        }

        internal static double DefaultLength(double textWidth, double textHeight) =>
            Math.Max(textHeight * 1.5, textWidth + textHeight * 0.25);

        internal static Vector3d TextSide(MLeader leader, int line)
        {
            var axis = Axis(leader);
            var side = (End(leader, line) - leader.GetVertex(line, 1)).DotProduct(axis);
            if (Math.Abs(side) < 1e-9)
                side = -leader.GetDogleg((int)leader.GetLeaderIndexes()[0]).DotProduct(axis);
            return side < 0 ? -axis : axis;
        }

        internal static void RotateAtBend(MLeader leader, int line, Vector3d direction, double distance)
        {
            var head = leader.GetFirstVertex(line);
            var elbow = leader.GetVertex(line, 1);
            var axis = Axis(leader);
            if ((axis - direction).Length > 1e-9)
            {
                leader.TransformBy(Matrix3d.Rotation(axis.GetAngleTo(direction, Vector3d.ZAxis), Vector3d.ZAxis, elbow));
                leader.SetFirstVertex(line, head);
            }
            using (var text = leader.MText)
            {
                if ((text.Direction - direction).Length > 1e-9)
                {
                    text.Direction = direction;
                    leader.MText = text;
                }
            }
            SetEnd(leader, line, elbow + direction * distance);
        }

        internal static void SetEnd(MLeader leader, int line, Point3d requested,int? editFlags=null)
        {
            var elbow = leader.GetVertex(line, 1);
            var axis = Axis(leader);
            var distance = (requested - elbow).DotProduct(axis);
            var direction = Math.Abs(distance) < 1e-9 ? TextSide(leader, line) : distance < 0 ? -axis : axis;
            var end = elbow + axis * distance;
            var up = Vector3d.ZAxis.CrossProduct(axis);
            bool split = SplitText(leader);
            int flags=editFlags??PointLabelRotation.Flags(leader);
            Point3d[] branches=null;
            if((flags&MaterialNote.BranchFlag)!=0){
                var extra=leader.GetLeaderLineIndexes((int)leader.GetLeaderIndexes()[0]).Cast<int>().Where(i=>i!=line).ToArray();
                branches=extra.Select(i=>leader.GetFirstVertex(i)).ToArray();
                foreach(int i in extra.Reverse())leader.RemoveLeaderLine(i);
            }
            int alignment=flags&3;
            Configure(leader, split);
            // Anchor both paragraphs at the third vertex, even after crossing the bend.
            if (split)
                leader.TextAlignmentType = alignment==1?TextAlignmentType.CenterAlignment:
                    (direction.DotProduct(axis)<0) ^ (alignment==2)?TextAlignmentType.LeftAlignment:TextAlignmentType.RightAlignment;
            leader.SetDogleg((int)leader.GetLeaderIndexes()[0], -direction);
            double gap = 0;
            if (!split)
            {
                SetAttachment(leader, TextAttachmentType.AttachmentBottomLine);
                leader.TextLocation = end;
                var oldBaseline = leader.ConnectionPoint(direction);
                SetAttachment(leader, TextAttachmentType.AttachmentBottomOfBottom);
                leader.TextLocation = end;
                gap = (leader.ConnectionPoint(direction) - oldBaseline).DotProduct(up) * 1.5;
            }
            leader.TextLocation = end;
            var edge = leader.ConnectionPoint(direction);
            leader.TextLocation += end - edge + up * gap;
            if(alignment!=0)
                using(var text=leader.MText)
                    leader.TextLocation-=direction*((Math.Abs(distance)-text.ActualWidth)*(alignment==1?.5:1));
            // Appending the terminal vertex preserves the text lift, whereas changing it in place moves the text.
            leader.RemoveLastVertex(line);
            leader.AddLastVertex(line, end);
            leader.SetVertex(line, 1, elbow);
            if(branches?.Length>0)MaterialNote.AddBranches(leader,line,flags,branches);
        }
    }

    internal sealed class PointLabelGrips : GripOverrule
    {
        internal const string AppName = "LANDCAD_LABEL_GRIPS";
        private static PointLabelGrips active;
        private readonly HashSet<ObjectId> displayed = new HashSet<ObjectId>();
        private static RXClass LeaderClass => RXObject.GetClass(typeof(MLeader));

        internal static void Register()
        {
            if (active != null) return;
            active = new PointLabelGrips();
            active.SetXDataFilter(AppName);
            AddOverrule(LeaderClass, active, false);
            Overruling = true;
        }

        internal static void Unregister()
        {
            if (active == null) return;
            RemoveOverrule(LeaderClass, active);
            active.Dispose();
            active = null;
        }

        internal static void Forget(Database db) => active?.displayed.RemoveWhere(id => !id.IsValid || id.Database == db);

        internal static void Tag(MLeader leader, Transaction tx)
        {
            var registry = (RegAppTable)tx.GetObject(leader.Database.RegAppTableId, OpenMode.ForRead);
            if (!registry.Has(AppName))
            {
                registry.UpgradeOpen();
                var app = new RegAppTableRecord { Name = AppName };
                registry.Add(app);
                tx.AddNewlyCreatedDBObject(app, true);
            }
            if (TryLine(leader, out var line)) PointLabelRotation.Stamp(leader, line);
        }

        internal static bool TryLine(MLeader leader, out int line)
        {
            line = 0;
            var clusters = leader.GetLeaderIndexes();
            if (clusters.Count != 1 || leader.ContentType != ContentType.MTextContent) return false;
            var lines = leader.GetLeaderLineIndexes((int)clusters[0]);
            if(lines.Count==0||lines.Count>1&&(PointLabelRotation.Flags(leader)&MaterialNote.BranchFlag)==0)return false;
            line=(int)lines[0];
            return leader.VerticesCount(line)==3;
        }

        internal static Point3d[] Positions(MLeader leader, int line) => new[]
        {
            leader.GetFirstVertex(line), leader.GetVertex(line, 1), ViewLabelGeometry.End(leader, line)
        };

        private static Point3d[] DisplayPositions(MLeader leader, int line)
        {
            var points = Positions(leader, line);
            var end = points[2];
            var spacing = GripSpacing(leader);
            bool IsCrowded(Point3d candidate) => candidate.DistanceTo(points[0]) < spacing ||
                candidate.DistanceTo(points[1]) < spacing;
            if (IsCrowded(end))
            {
                // Offset only the grip glyph, perpendicular to the stretch axis. Snaps still use the real vertex.
                var shift = Vector3d.ZAxis.CrossProduct(ViewLabelGeometry.Axis(leader)) * (spacing * 2);
                var lower = end - shift;
                points[2] = IsCrowded(lower) ? end + shift : lower;
            }
            return points;
        }

        private static double GripSpacing(MLeader leader)
        {
            var doc = CadApp.DocumentManager.MdiActiveDocument;
            if (doc != null && doc.Database == leader.Database &&
                CadApp.GetSystemVariable("SCREENSIZE") is Point2d screen && screen.Y > 0)
            {
                using (var view = doc.Editor.GetCurrentView())
                    return view.Height / screen.Y * (2 * Convert.ToDouble(CadApp.GetSystemVariable("GRIPSIZE")) + 2);
            }
            return Math.Max(leader.TextHeight * 0.1, 1e-7);
        }

        public override void GetGripPoints(Entity entity, GripDataCollection grips, double viewSize, int gripSize,
            Vector3d viewDirection, GetGripPointsFlags flags)
        {
            var leader = (MLeader)entity;
            if (!TryLine(leader, out var line))
            {
                base.GetGripPoints(entity, grips, viewSize, gripSize, viewDirection, flags);
                return;
            }
            // AutoCAD may request the same custom grips again before its previous grip data is deleted.
            if (!entity.ObjectId.IsNull && !displayed.Add(entity.ObjectId)) return;
            var points = DisplayPositions(leader, line);
            for (var i = 0; i < points.Length; i++) grips.Add(new LabelGrip(i, points[i]));
        }

        public override void OnGripStatusChanged(Entity entity, GripStatus status)
        {
            if (status == GripStatus.GripsToBeDeleted) displayed.Remove(entity.ObjectId);
            base.OnGripStatusChanged(entity, status);
        }

        public override void GetGripPoints(Entity entity, Point3dCollection points,
            IntegerCollection modes, IntegerCollection geometryIds)
        {
            var leader = (MLeader)entity;
            if (!TryLine(leader, out var line)) base.GetGripPoints(entity, points, modes, geometryIds);
            else foreach (var point in DisplayPositions(leader, line)) points.Add(point);
        }

        public override void MoveGripPointsAt(Entity entity, IntegerCollection indices, Vector3d offset)
        {
            var leader = (MLeader)entity;
            if (!TryLine(leader, out var line)) base.MoveGripPointsAt(entity, indices, offset);
            else Move(leader, line, Positions(leader, line), indices.Cast<int>().ToArray(), offset);
        }

        public override void MoveGripPointsAt(Entity entity, GripDataCollection grips, Vector3d offset, MoveGripPointsFlags flags)
        {
            var leader = (MLeader)entity;
            if (!TryLine(leader, out var line))
            {
                base.MoveGripPointsAt(entity, grips, offset, flags);
                return;
            }
            var display = DisplayPositions(leader, line);
            var indices = grips.Cast<GripData>().Select(grip => grip is LabelGrip custom ? custom.Index :
                Enumerable.Range(0, display.Length).OrderBy(i => display[i].DistanceTo(grip.GripPoint)).First()).ToArray();
            Move(leader, line, Positions(leader, line), indices, offset);
        }

        public override void GetStretchPoints(Entity entity, Point3dCollection points)
        {
            var leader = (MLeader)entity;
            if (!TryLine(leader, out var line)) base.GetStretchPoints(entity, points);
            else foreach (var point in Positions(leader, line)) points.Add(point);
        }

        public override void MoveStretchPointsAt(Entity entity, IntegerCollection indices, Vector3d offset)
        {
            var leader = (MLeader)entity;
            if (!TryLine(leader, out var line)) base.MoveStretchPointsAt(entity, indices, offset);
            else Move(leader, line, Positions(leader, line), indices.Cast<int>().ToArray(), offset);
        }

        internal static void Move(MLeader leader, int line, Point3d[] points, int[] indices, Vector3d offset)
        {
            if (indices.Length == 0) return;
            var delta = new Vector3d(offset.X, offset.Y, 0);
            var head = points[0];
            if (indices.Contains(0))
            {
                head += delta;
                leader.SetFirstVertex(line, head);
            }
            var axis = ViewLabelGeometry.Axis(leader);
            var bendMoves = indices.Contains(1);
            var end = points[2];
            if (bendMoves)
            {
                var bend = points[1] + delta;
                var distance = (end - points[1]).DotProduct(axis);
                var before = (points[1] - points[0]).DotProduct(axis);
                var after = (bend - head).DotProduct(axis);
                if (Math.Abs(before) < 1e-9) before = distance;
                if (Math.Abs(after) >= 1e-9 && before * after < 0)
                    distance = Math.Sign(after) * Math.Abs(distance);
                leader.SetVertex(line, 1, bend);
                end = bend + axis * distance;
            }
            else if (indices.Contains(2)) end += axis * delta.DotProduct(axis);
            ViewLabelGeometry.SetEnd(leader, line, end);
            // Update the committed layout snapshot before the native close hook inspects the edit.
            if (!leader.ObjectId.IsNull) PointLabelRotation.Stamp(leader, line);
        }
    }
}
