using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Forms;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using CadApp = Autodesk.AutoCAD.ApplicationServices.Core.Application;
using WorldDraw = Autodesk.AutoCAD.GraphicsInterface.WorldDraw;

namespace CadPlugins.LandscapeCad
{
    internal sealed class LabelGrip : GripData
    {
        internal readonly int Index;

        internal LabelGrip(int index, Point3d position)
        {
            Index = index;
            GripPoint = position;
            TriggerGrip = index != 0;
        }

        public override ReturnValue OnHotGrip(ObjectId entityId, Context contextFlags)
        {
            if (Index == 0) return base.OnHotGrip(entityId, contextFlags);
            return LabelGripEdit.Queue(entityId, Index) ? ReturnValue.GripHotToWarm : ReturnValue.Failure;
        }
    }

    internal static class LabelGripEdit
    {
        private sealed class Request
        {
            internal Document Document;
            internal ObjectId Primary;
            internal int Grip;
            internal ObjectId[] Selected;
        }

        private sealed class Member
        {
            internal MLeader Leader;
            internal int Line;
            internal Point3d[] Points;
            internal Vector3d Axis;
        }

        private static Request pending;

        internal static bool Queue(ObjectId id, int grip)
        {
            var doc = CadApp.DocumentManager.MdiActiveDocument;
            if (doc == null || id.IsNull || id.Database != doc.Database) return false;
            try
            {
                var selected = doc.Editor.SelectImplied();
                pending = new Request { Document = doc, Primary = id, Grip = grip,
                    Selected = selected.Status == PromptStatus.OK ? selected.Value.GetObjectIds() : Array.Empty<ObjectId>() };
                doc.SendStringToExecute("LANDCAD_LABELGRIP\n", false, false, false);
                return true;
            }
            catch (Autodesk.AutoCAD.Runtime.Exception)
            {
                pending = null;
                return false;
            }
        }

        internal static void Forget(Document doc)
        {
            if (pending?.Document == doc) pending = null;
        }

        internal static void Run(Document doc, Database db, Editor ed)
        {
            var request = pending;
            if (request?.Document != doc) return;
            pending = null;
            using (var tx = db.TransactionManager.StartTransaction())
            {
                var ids = new[] { request.Primary }.Concat(request.Selected).Distinct().ToArray();
                var members = new List<Member>();
                foreach (var id in ids)
                {
                    if (id.IsErased || id.ObjectClass.DxfName != "MULTILEADER" || !(tx.GetObject(id, OpenMode.ForRead) is MLeader leader) ||
                        leader.OwnerId != db.CurrentSpaceId || !IsLandscapeLabel(leader) ||
                        !PointLabelGrips.TryLine(leader, out var line) || Drawing.IsLocked(leader, tx)) continue;
                    members.Add(new Member { Leader = leader, Line = line, Points = PointLabelGrips.Positions(leader, line),
                        Axis = ViewLabelGeometry.Axis(leader) });
                }
                if (members.Count == 0 || members[0].Leader.ObjectId != request.Primary)
                    throw new InvalidOperationException("请选择可编辑的苗木标注夹点。");

                var edited = new HashSet<ObjectId>(members.Select(member => member.Leader.ObjectId));
                var guides = new IndexSymbol.Guides(ed,db,tx,ObjectId.Null,edited);
                var primary = members[0];
                var alignment = guides.Leader(request.Grip, primary.Points, primary.Axis);
                var jig = new PlacementJig(members, request.Grip, alignment);
                try
                {
                    if (ed.Drag(jig).Status != PromptStatus.OK) return;
                    jig.Commit();
                    tx.Commit();
                }
                finally { jig.Release(); }
            }
        }

        internal static bool IsLandscapeLabel(MLeader leader)
        {
            using (var data = leader.GetXDataForApplication(PointLabelGrips.AppName)) return data != null;
        }

        private sealed class PlacementJig : DrawJig
        {
            private readonly List<Member> members;
            private readonly MLeader[] previews;
            private readonly int[] indices;
            private readonly LabelGripAlignment alignment;

            private Point3d destination;
            private Point3d? guide;

            internal PlacementJig(List<Member> members, int index, LabelGripAlignment alignment)
            {
                this.members = members;
                this.alignment = alignment;
                indices = new[] { index };
                destination = members[0].Points[index];
                previews = members.Select(member => (MLeader)member.Leader.Clone()).ToArray();
            }

            protected override SamplerStatus Sampler(JigPrompts prompts)
            {
                var bend = indices[0] == 1;
                var result = prompts.AcquirePoint(new JigPromptPointOptions(bend
                    ? "\n指定第二点，按住 Shift 以第一点为基准正交对齐" : "\n指定第三点，靠近其他端点可竖向对齐")
                {
                    BasePoint = members[0].Points[indices[0]], UseBasePoint = true,
                    UserInputControls = UserInputControls.Accept3dCoordinates
                });
                if (result.Status != PromptStatus.OK) return SamplerStatus.Cancel;
                var next = alignment.Resolve(result.Value, (Control.ModifierKeys & Keys.Shift) != 0);
                if (destination == next.Position && guide == next.Guide) return SamplerStatus.NoChange;
                destination = next.Position;
                guide = next.Guide;
                for (var i = 0; i < members.Count; i++) Move(i, previews[i]);
                return SamplerStatus.OK;
            }

            private void Move(int i, MLeader target)
            {
                var source = members[i];
                Vector3d offset;
                if (i == 0) offset = destination - source.Points[indices[0]];
                else if (!alignment.PeerOffset(indices[0], source.Points, source.Axis, destination, out offset)) return;
                if (!target.IsWriteEnabled && !target.ObjectId.IsNull) target.UpgradeOpen();
                PointLabelGrips.Move(target, source.Line, source.Points, indices, offset);
            }

            protected override bool WorldDraw(WorldDraw draw)
            {
                foreach (var preview in previews) draw.Geometry.Draw(preview);
                GuidePointJig.Dash(draw,destination,guide,alignment.Pixel);
                return true;
            }

            internal void Commit()
            {
                for (var i = 0; i < members.Count; i++) Move(i, members[i].Leader);
            }

            internal void Release()
            {
                foreach (var preview in previews) preview.Dispose();
            }
        }
    }

    public sealed partial class Commands
    {
        [CommandMethod("LANDCAD_LABELGRIP", CommandFlags.Modal | CommandFlags.Redraw | CommandFlags.NoHistory)]
        public void EditLabelGrip() => Run(LabelGripEdit.Run, false);
    }
}
