using System;
using System.Linq;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using CadApp = Autodesk.AutoCAD.ApplicationServices.Core.Application;

namespace CadPlugins.LandscapeCad
{
    internal sealed class SelectedLabelScale
    {
        private Document active;
        private ObjectId[] selected = Array.Empty<ObjectId>();
        private double? factor;
        private bool selectionChanged;

        private void Changed(object sender, EventArgs args) => selectionChanged = true;

        internal void Detach(Document doc)
        {
            if (doc == null || active != doc) return;
            active.ImpliedSelectionChanged -= Changed;
            active = null;
            selected = Array.Empty<ObjectId>();
            factor = null;
        }

        internal void Poll()
        {
            var doc = CadApp.DocumentManager.MdiActiveDocument;
            if (doc != active)
            {
                Detach(active);
                if (doc == null) return;
                active = doc;
                active.ImpliedSelectionChanged += Changed;
                selectionChanged = true;
            }
            if (doc == null || !TangentPlotScale.IsLoaded || !doc.Database.TileMode ||
                !doc.Editor.IsQuiescent || !string.IsNullOrEmpty(doc.CommandInProgress)) return;
            if (!selectionChanged && selected.Length == 0) return;
            try
            {
                var current = TangentPlotScale.Read(1);
                if (!current.HasValue) return;
                // A scale command may clear PICKFIRST before returning control to the editor.
                if (factor.HasValue && Math.Abs(current.Value - factor.Value) > 1e-10 && selected.Length > 0)
                {
                    using (doc.LockDocument())
                        Apply(doc.Database, selected, current.Value);
                    doc.Editor.UpdateScreen();
                }
                factor = current;
                if (!selectionChanged) return;
                selectionChanged = false;
                var result = doc.Editor.SelectImplied();
                selected = result.Status == PromptStatus.OK
                    ? result.Value.GetObjectIds().Where(id => id.ObjectClass.DxfName == "MULTILEADER").ToArray()
                    : Array.Empty<ObjectId>();
            }
            catch (System.Exception error)
            {
                factor = null;
                selected = Array.Empty<ObjectId>();
                selectionChanged = false;
                doc.Editor.WriteMessage("\n天正比例联动失败：" + error.Message);
            }
        }

        internal static int Apply(Database db, ObjectId[] ids, double unitsPerPaperMillimeter)
        {
            int count = 0;
            using (var tx = db.TransactionManager.StartTransaction())
            {
                var settings = Drawing.ReadSettings(db, tx);
                var height = settings.PaperTextHeight * unitsPerPaperMillimeter;
                if (!(height > 0) || double.IsInfinity(height)) return 0;
                foreach (var id in ids)
                {
                    if (!id.IsValid || id.IsErased || id.Database != db ||
                        !(tx.GetObject(id, OpenMode.ForRead) is MLeader leader) ||
                        leader.OwnerId != db.CurrentSpaceId || Drawing.IsLocked(leader, tx)) continue;
                    var item = Drawing.ReadItem(leader, tx, settings);
                    if (item?.Role != Drawing.Label ||
                        leader.ContentType != ContentType.MTextContent || leader.TextHeight <= 0) continue;
                    height = (item.MaterialNote?.Height ?? settings.PaperTextHeight) * unitsPerPaperMillimeter;
                    var ratio = height / leader.TextHeight;
                    if (Math.Abs(ratio - 1) < 1e-9) continue;
                    int line = 0;
                    var aligned = item.LabelPlacement == LabelPlacement.ViewAligned && PointLabelGrips.TryLine(leader, out line);
                    var end = aligned ? ViewLabelGeometry.End(leader, line) : leader.TextLocation;
                    using (var text = leader.MText)
                    {
                        if (text == null) continue;
                        leader.UpgradeOpen();
                        leader.ArrowSize *= ratio;
                        if (leader.EnableDogleg) leader.DoglegLength *= ratio;
                        text.TextHeight = height;
                        leader.MText = text;
                        leader.TextHeight = height;
                        if (aligned) ViewLabelGeometry.SetEnd(leader, line, end);
                        else leader.TextLocation = end;
                        count++;
                    }
                }
                tx.Commit();
            }
            return count;
        }
    }
}
