using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Runtime;
using Autodesk.AutoCAD.EditorInput;

namespace CadPlugins.LandscapeCad
{
    public sealed partial class Commands
    {
        [CommandMethod("LANDCAD_GROUNDBRUSH", CommandFlags.Modal)]
        public void GroundBrush() => Run((doc,db,ed) =>
        {
            using (var tx = db.TransactionManager.StartOpenCloseTransaction())
                GroundNamePicker.Open(doc,GroundChoices(db,tx,Settings(db,tx)),false,brush:true);
        });

        private static bool BrushGroundPick(Database db,Editor ed,GroundNamePicker picker)
        {
            var options=new PromptSelectionOptions
            {
                SingleOnly=true, RejectObjectsFromNonCurrentSpace=true,
                MessageForAdding="\n点选或框选地被标注，单击列表切换品种，Esc 退出："
            };
            var result=ed.GetSelection(options,new SelectionFilter(new[]{
                new TypedValue((int)DxfCode.Start,"MULTILEADER,LEADER,MTEXT")
            }));
            if(result.Status==PromptStatus.Cancel) throw new OperationCanceledException();
            if(result.Status!=PromptStatus.OK || picker.IsDisposed) return false;
            using (var tx=db.TransactionManager.StartTransaction())
            {
                // Resolve the current choice after the pick. A modeless list
                // change during GetSelection applies to the very next mark.
                var settings=Settings(db,tx);
                var plant=GroundChoices(db,tx,settings).FirstOrDefault(p=>p.Name==picker.ChosenName);
                if(plant==null) throw new InvalidOperationException("地被名称已变更，请重新选择。");
                var changed=BrushGround(db,tx,settings,plant,result.Value.GetObjectIds(),out var locked);
                if(changed>0)
                {
                    Drawing.SaveSettings(db,tx,settings);
                    tx.Commit();
                    ed.UpdateScreen();
                }
                ed.WriteMessage("\n「{0}」已修改 {1} 处，跳过 {2} 处锁层标注。",plant.Name,changed,locked);
            }
            return true;
        }

        internal static int BrushGround(Database db, Transaction tx, ProjectSettings settings,
            GroundPlant plant, IEnumerable<ObjectId> ids, out int locked)
        {
            var model = Drawing.Model(db,tx);
            var marks = new HashSet<ObjectId>();
            var changed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            locked = 0;
            foreach (var id in ids)
            {
                if (id.IsErased || !(tx.GetObject(id, OpenMode.ForRead) is Entity entity) ||
                    entity.OwnerId != model.ObjectId) continue;
                if (entity is Leader leader)
                {
                    if (!leader.Annotation.IsNull && !leader.Annotation.IsErased) marks.Add(leader.Annotation);
                }
                else if (entity is MText || entity is MLeader) marks.Add(id);
            }
            var lockedTexts = new HashSet<ObjectId>();
            if (marks.Any(id => id.ObjectClass.DxfName == "MTEXT"))
                foreach (var id in model.Cast<ObjectId>().Where(i => i.ObjectClass.DxfName == "LEADER"))
                {
                    var leader = (Leader)tx.GetObject(id,OpenMode.ForRead);
                    if (marks.Contains(leader.Annotation) && Drawing.IsLocked(leader,tx)) lockedTexts.Add(leader.Annotation);
                }
            foreach (var id in marks)
            {
                if (!(tx.GetObject(id,OpenMode.ForRead) is Entity mark) || mark.OwnerId != model.ObjectId) continue;
                var old = ReadGroundMark(mark, tx, settings, out _, out var area);
                var item = mark is MLeader ? Drawing.ReadItem(mark,tx,settings) : null;
                if (old == null && !(item?.Role == Drawing.Label && item.GroundLabelMode == "area")) continue;
                if (lockedTexts.Contains(id) || Drawing.IsLocked(mark,tx)) { locked++; continue; }
                if (mark is MLeader native)
                {
                    var lines = LabelLines(native);
                    if (lines.Length != 1 || native.ContentType != ContentType.MTextContent) continue;
                    if (item.LabelPlacement == LabelPlacement.ViewAligned && !PointLabelGrips.TryLine(native,out _)) continue;
                    var position = LabelTextPosition(native,lines[0],item.LabelPlacement);
                    var wasAreaOnly = item.GroundLabelMode == "area";
                    if (item.GroundLabelMode == null || wasAreaOnly)
                    {
                        if (item.GroundArea <= 0) item.GroundArea = area;
                        item.GroundLabelMode = "ground-area";
                    }
                    item.Ground = plant.Copy();
                    native.UpgradeOpen();
                    using (var text = native.MText)
                    {
                        // Preserve the original displayed measurement even if the source was edited.
                        var prefix = LeaderSymbols.Contents(old?.Name);
                        if (wasAreaOnly) text.Contents = LeaderSymbols.Contents(plant.Name) + " " + text.Contents;
                        else if (item.GroundLabelMode != "name" && prefix.Length > 0 &&
                            text.Contents.StartsWith(prefix, StringComparison.Ordinal))
                            text.Contents = LeaderSymbols.Contents(plant.Name) + text.Contents.Substring(prefix.Length);
                        else text.Contents = GroundPlantText(item,settings);
                        native.MText = text;
                    }
                    PlaceLabelText(native,lines[0],position,item.LabelPlacement);
                    Drawing.SaveItem(native,item,tx,settings);
                }
                else if (mark is MText note && old != null)
                {
                    if (!BrushYida(note,old.Name,plant)) continue;
                }
                else continue;
                changed.Add(mark.Handle.ToString());
            }
            if (changed.Count > 0)
            {
                foreach (var entry in settings.GroundPlants)
                    entry.Sources.RemoveAll(changed.Contains);
                plant.Sources.AddRange(changed);
            }
            return changed.Count;
        }

        private static bool BrushYida(MText note, string previous, GroundPlant plant)
        {
            // Some drawings contain rounded or edited text that differs from SFEntityValue.
            // Change only the plant name in the displayed text, preserving both measurements.
            var content = note.Contents;
            var at = content.IndexOf(previous,StringComparison.Ordinal);
            if (at < 0) return false;
            var values = new Dictionary<string,string>
            {
                ["名称"]=plant.Name, ["拉丁名"]=plant.Latin ?? "", ["高度"]=plant.Height ?? "",
                ["冠幅"]=plant.Crown ?? "", ["密度"]=plant.Density > 0 ? plant.Density.ToString("G", CultureInfo.InvariantCulture) : "",
                ["备注"]=plant.Notes ?? "", ["填充名字"]=plant.Pattern ?? "",
                ["填充角度"]=plant.Angle.ToString("G", CultureInfo.InvariantCulture),
                ["填充比例"]=plant.Scale.ToString("G", CultureInfo.InvariantCulture),
                ["填充颜色"]=plant.Color.ToString(), ["是否填充"]=plant.Fill ? "1" : "0"
            };
            TypedValue[] fields;
            using (var original = note.XData) fields = original.AsArray();
            for (int i = 1; i < fields.Length; i++)
            {
                if (fields[i-1].TypeCode != 1001 || fields[i].TypeCode != 1000) continue;
                var name = Regex.Replace((string)fields[i-1].Value, @"^(?:\$\d+\$)+", "");
                if (values.TryGetValue(name,out var next)) fields[i] = new TypedValue(1000,next);
            }
            note.UpgradeOpen();
            note.Contents = content.Substring(0,at) + LeaderSymbols.Contents(plant.Name) + content.Substring(at+previous.Length);
            using (var replacement = new ResultBuffer(fields)) note.XData = replacement;
            return true;
        }
    }
}
