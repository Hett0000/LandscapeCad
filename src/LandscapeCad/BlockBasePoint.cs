using System;
using System.Collections.Generic;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;

namespace CadPlugins.LandscapeCad
{
    public sealed partial class Commands
    {
        [CommandMethod("LANDCAD_BLOCKBASE", CommandFlags.Modal)]
        public void BlockBasePoint() => Run((doc, db, ed) =>
        {
            var id = Pick(ed, "选择要更改基点的图块", false, typeof(BlockReference));
            using (var tx = db.TransactionManager.StartTransaction())
            {
                var selected = (BlockReference)tx.GetObject(id, OpenMode.ForRead);
                var definition = (BlockTableRecord)tx.GetObject(selected.BlockTableRecord, OpenMode.ForRead);
                if (selected.IsDynamicBlock || definition.IsDynamicBlock || definition.IsAnonymous ||
                    definition.IsDependent || definition.IsFromExternalReference || definition.IsFromOverlayReference)
                    throw new InvalidOperationException("请选择本图中的普通命名图块。动态块及外部参照需在各自的编辑环境中调整。");

                var newPoint = Point(ed, "点取新的图块基点");
                var origin = newPoint.TransformBy(selected.BlockTransform.Inverse());
                var delta = origin - definition.Origin;
                if (delta.Length < 1e-9) return;

                var references = new List<(BlockReference Block, Point3d Position)>();
                foreach (ObjectId referenceId in definition.GetBlockReferenceIds(true, true))
                {
                    if (referenceId.IsErased) continue;
                    var reference = (BlockReference)tx.GetObject(referenceId, OpenMode.ForRead);
                    if (Drawing.IsLocked(reference, tx))
                        throw new InvalidOperationException("同名图块存在锁定图层上的引用，请先解锁其所在图层。");
                    references.Add((reference, reference.Position + delta.TransformBy(reference.BlockTransform)));
                }

                // Moving the origin and insertion points by matching offsets preserves each instance's transform.
                definition.UpgradeOpen();
                definition.Origin = origin;
                foreach (var reference in references)
                {
                    reference.Block.UpgradeOpen();
                    reference.Block.Position = reference.Position;
                    reference.Block.RecordGraphicsModified(true);
                }
                tx.Commit();
                ed.WriteMessage("\n图块基点已更新，已保持 {0} 个引用的图形位置。", references.Count);
            }
        }, false);
    }
}
