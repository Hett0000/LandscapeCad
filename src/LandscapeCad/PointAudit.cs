using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Runtime;

namespace CadPlugins.LandscapeCad
{
    internal sealed class PointAuditRow
    {
        internal string Name, ActualText, Issue;
        internal ObjectId Leader;
        internal ObjectId[] Plants;
        internal int? Marked;
        internal bool CanUpdate;
        internal bool Missing => Leader.IsNull;
        internal ObjectId Key => Missing ? Plants[0] : Leader;
    }

    public sealed partial class Commands
    {
        [CommandMethod("LANDCAD_CHECKPOINTLABEL", CommandFlags.Modal)]
        public void CheckPointLabels() => Run((doc,db,ed)=>{
            var selection=SelectAuditScope(ed);
            PointAuditRow[] rows;
            using(var tx=db.TransactionManager.StartOpenCloseTransaction())
                rows=AuditPoints(db,tx,selection);
            if(rows.Length==0) { ed.WriteMessage("\n没有找到可检查的乔灌图块或标注。");return; }
            PointAuditForm.Open(doc,selection,rows);
        });

        internal static ObjectId[] SelectAuditScope(Editor ed)
        {
            var result=ed.GetSelection(new PromptSelectionOptions{
                MessageForAdding="\n请选择乔灌图块和标注，空格确认 <直接空格检查全部>：",
                RejectObjectsFromNonCurrentSpace=true
            });
            if(result.Status==PromptStatus.Cancel) throw new OperationCanceledException();
            return result.Status==PromptStatus.OK?result.Value.GetObjectIds():null;
        }

        // Match by stored handles, never by the possibly edited label text or by proximity.
        // Scan only insertions and leaders. Reading the whole survey would also intersect all beds.
        internal static PointAuditRow[] AuditPoints(Database db,Transaction tx,ObjectId[] selected)
        {
            var model=Drawing.Model(db,tx);
            var settings=Drawing.ReadSettings(db,tx);
            var catalog=new PlantLabelCatalog(tx,settings,true);
            var scope=selected==null?null:new HashSet<ObjectId>(selected);
            var plants=new Dictionary<string,(ObjectId Id,DrawingItem Item)>(StringComparer.OrdinalIgnoreCase);
            var labels=new List<(MLeader Leader,DrawingItem Spec)>();
            foreach(ObjectId id in model)
            {
                if(id.IsErased) continue;
                var kind=id.ObjectClass.DxfName;
                if(kind=="INSERT" && tx.GetObject(id,OpenMode.ForRead) is BlockReference block && !PavingModule.Tagged(block))
                {
                    var item=catalog.Read(block);
                    if(item?.Role==Drawing.Point) plants[id.Handle.ToString()]=(id,item);
                }
                else if(kind=="MULTILEADER")
                {
                    var leader=(MLeader)tx.GetObject(id,OpenMode.ForRead);
                    var spec=Drawing.ReadItem(leader,tx,settings);
                    if(spec?.Role==Drawing.Label && spec.Material==null && spec.GroundLabelMode==null &&
                        (spec.Category==Drawing.Point || string.IsNullOrEmpty(spec.Category))) labels.Add((leader,spec));
                }
            }
            var rows=new List<PointAuditRow>();
            var uses=new Dictionary<ObjectId,int>();
            foreach(var entry in labels)
            {
                var spec=entry.Spec;
                var leader=entry.Leader;
                var handles=spec.Sources??Array.Empty<string>();
                var members=handles.Where(h=>h!=null && plants.ContainsKey(h)).Distinct(StringComparer.OrdinalIgnoreCase)
                    .Select(h=>plants[h]).ToArray();
                if(members.Length==0 && spec.Category!=Drawing.Point && !spec.CenterChain &&
                    !LayerMapping.IsPointLabel(db,tx,leader.Layer)) continue;
                foreach(var m in members) uses[m.Id]=uses.TryGetValue(m.Id,out var n)?n+1:1;
                if(scope!=null && !scope.Contains(leader.ObjectId) && !members.Any(m=>scope.Contains(m.Id))) continue;
                var row=new PointAuditRow{Leader=leader.ObjectId,Plants=members.Select(m=>m.Id).ToArray(),
                    Name=members.Length==0?"来源已丢失":members[0].Item.Name};
                rows.Add(row);
                if(leader.ContentType!=ContentType.MTextContent || LabelLines(leader).Length!=1 ||
                    spec.LabelPlacement==LabelPlacement.ViewAligned && !PointLabelGrips.TryLine(leader,out _))
                { row.Issue="引线结构异常";continue; }
                using(var text=leader.MText) row.ActualText=text?.Text?.Trim()??"";
                var match=Regex.Match(row.ActualText,@"^(.*?)\s+([0-9]+)\s*([^\s\d]*)$");
                if(match.Success && int.TryParse(match.Groups[2].Value,out int marked)) row.Marked=marked;
                if(members.Length==0) {row.Issue="来源缺失";continue;}
                var first=members[0].Item;
                if(members.Any(m=>!string.Equals(m.Item.Code,first.Code,StringComparison.OrdinalIgnoreCase) ||
                    m.Item.Name!=first.Name))
                {row.Issue="混合品种";continue;}
                var issues=new List<string>();
                if(!match.Success || match.Groups[1].Value.Trim()!=first.Name) issues.Add("名称");
                if(row.Marked!=members.Length) issues.Add("数量");
                if(handles.Length!=members.Length) issues.Add("来源");
                if(issues.Count==0) continue;
                row.Issue=string.Join("、",issues)+"不符";
                row.CanUpdate=true;
                if(Drawing.IsLocked(leader,tx)){row.CanUpdate=false;row.Issue+="·锁定";}
                if(spec.CenterChain && handles.Length!=members.Length)
                {
                    var path=PolylineLabelLink.Partner(leader,tx) as Polyline;
                    if(path==null || Drawing.IsLocked(path,tx)){row.CanUpdate=false;row.Issue="连线缺失或锁定";}
                }
            }
            foreach(var row in rows)
                if(row.Plants.Any(id=>uses[id]>1)) row.Issue=string.IsNullOrEmpty(row.Issue)?"重复标注":row.Issue+"·重复";
            foreach(var m in plants.Values)
                if(!uses.ContainsKey(m.Id) && (scope==null || scope.Contains(m.Id)))
                    rows.Add(new PointAuditRow{Plants=new[]{m.Id},Name=m.Item.Name,Marked=0,Issue="未标注"});
            return rows.OrderBy(r=>string.IsNullOrEmpty(r.Issue)).ThenBy(r=>r.Name,StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(r=>r.Key.Handle.Value).ToArray();
        }

        internal static void CorrectPointLabel(Database db,Transaction tx,PointAuditRow row)
        {
            if(!row.CanUpdate || row.Plants.Length==0) throw new InvalidOperationException("该行需要手动检查。");
            var settings=Drawing.ReadSettings(db,tx);
            var catalog=new PlantLabelCatalog(tx,settings,true);
            var blocks=row.Plants.Select(id=>(BlockReference)tx.GetObject(id,OpenMode.ForRead)).ToArray();
            var plant=catalog.Read(blocks[0]);
            var leader=(MLeader)tx.GetObject(row.Leader,OpenMode.ForRead);
            var spec=Drawing.ReadItem(leader,tx,settings);
            var line=LabelLines(leader).Single();
            var end=LabelTextPosition(leader,line,spec.LabelPlacement);
            var changed=spec.Sources.Length!=blocks.Length;
            leader.UpgradeOpen();
            if(changed)
            {
                if(spec.CenterChain)
                {
                    var path=(Polyline)PolylineLabelLink.Partner(leader,tx);
                    if(blocks.Length==1)
                    {
                        PolylineLabelLink.RemovePath(leader,path);
                        spec.CenterChain=false;
                        spec.ArcSide=0;
                    }
                    else WriteLabelPath(path,blocks.Select(PlantCenter).ToArray(),spec.ArcSide);
                }
                leader.SetFirstVertex(line,PlantCenter(spec.CenterChain?blocks.Last():blocks.First()));
                spec.Sources=blocks.Select(b=>b.Handle.ToString()).ToArray();
                spec.OriginX=spec.OriginY=null;
                spec.Category=Drawing.Point;
                Drawing.SaveItem(leader,spec,tx,settings);
            }
            using(var text=leader.MText)
            {
                text.Contents=PointLabelText(plant,blocks.Length,settings.ShowTreeLabelUnits);
                leader.MText=text;
            }
            PlaceLabelText(leader,line,end,spec.LabelPlacement);
        }

        [CommandMethod("LANDCAD_AUDITACTION",CommandFlags.Modal)]
        public void AuditAction()=>Run((doc,db,ed)=>{
            var form=PointAuditForm.Pending(doc);
            if(form==null) return;
            try
            {
                if(form.SlopeAction!=null)
                {
                    form.SlopeAction(form.Requested,form.Rebind);
                    return;
                }
                using(var tx=db.TransactionManager.StartTransaction())
                {
                    var targets=new HashSet<ObjectId>(form.Requested);
                    var rows=AuditPoints(db,tx,form.Requested);
                    int count=0;
                    foreach(var row in rows.Where(r=>targets.Contains(r.Key)))
                    {
                        if(row.Missing)
                        {
                            var settings=Settings(db,tx);
                            if(string.IsNullOrEmpty(settings.ProjectId)) Drawing.SaveSettings(db,tx,settings);
                            var block=(BlockReference)tx.GetObject(row.Key,OpenMode.ForRead);
                            var plant=new PlantLabelCatalog(tx,settings,true).Read(block);
                            var spec=new DrawingItem{Role=Drawing.Label,LabelPlacement=LabelPlacement.ViewAligned,
                                Sources=new[]{block.Handle.ToString()}};
                            CreatePointLabel(ed,db,tx,Drawing.Model(db,tx),settings,spec,plant,PlantCenter(block));
                        }
                        else if(row.CanUpdate) CorrectPointLabel(db,tx,row);
                        else continue;
                        count++;
                    }
                    tx.Commit();
                    ed.WriteMessage("\n已处理 {0} 条乔灌标注。",count);
                }
            }
            finally {form.Completed();}
        });
    }
}
