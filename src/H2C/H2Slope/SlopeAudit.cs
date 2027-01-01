using System;
using System.Collections.Generic;
using Autodesk.AutoCAD.DatabaseServices;

namespace H2Slope
{
    // One instance per read or update pass. Never cache source elevations across CAD commands.
    internal sealed class SlopeAudit
    {
        private readonly Database db;
        private readonly ObjectId model;
        private readonly Settings settings;
        private readonly bool readOnly;
        private readonly Func<Entity, Sample> sample;
        private readonly Dictionary<ObjectId, Sample> samples = new Dictionary<ObjectId, Sample>();
        private readonly Dictionary<ObjectId, SlopeFault> errors = new Dictionary<ObjectId, SlopeFault>();

        internal SlopeAudit(Database db, Transaction tr, bool readOnly, Func<Entity, Sample> sample)
        {
            this.db = db;
            this.model = Drawing.ModelSpace(db);
            this.settings = Drawing.ReadSettings(db, tr);
            this.readOnly = readOnly;
            this.sample = sample;
        }

        private Sample Read(Transaction tr, ObjectId id)
        {
            if (samples.TryGetValue(id, out var value)) return value;
            if (errors.TryGetValue(id, out var error)) throw new SlopeFault(error.Message, error.ReaderUnavailable);
            try { return samples[id] = sample(Drawing.Source(tr, model, id)); }
            catch (SlopeFault ex) { errors[id] = ex; throw; }
        }

        private Result Measure(Transaction tr, BlockReference block, Relation relation)
        {
            if (settings == null) throw new SlopeFault("请先运行 H2SPSET 设置当前图纸。");
            if (relation == null || !Drawing.Owns(block, relation, settings))
                throw new SlopeFault("复制或导入的标注需要重新绑定。");
            if (relation.A.Id == relation.B.Id)
                throw new SlopeFault("两个端点不能引用同一对象。");
            return Result.Calculate(Read(tr, relation.A.Id), Read(tr, relation.B.Id), relation, settings);
        }

        internal (ObjectId Id,string Computed,string Displayed,string Issue,string Detail,bool Update,bool Bind)[] Scan(Transaction tr)
        {
            var rows = new List<(ObjectId,string,string,string,string,bool,bool)>();
            var space = (BlockTableRecord)tr.GetObject(model, OpenMode.ForRead);
            foreach (ObjectId id in space)
            {
                if (!id.IsValid || id.IsErased || id.ObjectClass.DxfName != "INSERT") continue;
                var block = tr.GetObject(id, OpenMode.ForRead) as BlockReference;
                if (block == null || block.ExtensionDictionary.IsNull) continue;
                var dict = (DBDictionary)tr.GetObject(block.ExtensionDictionary, OpenMode.ForRead);
                if (!dict.Contains(Drawing.RelationKey)) continue;
                string computed = "—", displayed = "—", issue = "记录异常", detail;
                bool bind = false, update = false;
                try
                {
                    var relation = Drawing.ReadRelation(block, tr);
                    foreach (ObjectId attrId in block.AttributeCollection)
                    {
                        if (!attrId.IsErased && tr.GetObject(attrId, OpenMode.ForRead) is AttributeReference attr &&
                            attr.Tag == "SLOPE" && !attr.Invisible) displayed = attr.TextString;
                    }
                    bool locked = ((LayerTableRecord)tr.GetObject(block.LayerId, OpenMode.ForRead)).IsLocked;
                    bind = settings != null && !readOnly && !locked;
                    issue = settings == null ? "缺少设置" : "关联失效";
                    var result = Measure(tr, block, relation);
                    bind = false;
                    computed = result.Label(settings.Decimals);
                    detail = "A #" + relation.A.Id.Handle + " → B #" + relation.B.Id.Handle +
                        "    平距 " + result.Length.ToString("0.##") + " m";
                    if (!relation.ShowSlope) detail += "    坡度隐藏";
                    else if (relation.SlopeOverride.Length != 0) detail += "    手动指定坡度";
                    if (relation.LengthOverride.Length != 0) detail += "    手动指定平距";
                    issue = locked ? "图层锁定" : "无法更新";
                    bool changed = Drawing.Render(db, tr, block, relation, settings, result, inspectOnly:true);
                    update = changed && !readOnly;
                    issue = changed ? (readOnly ? "只读 · 待更新" : "待更新") :
                        relation.ShowSlope && relation.SlopeOverride.Length != 0 && displayed != computed ? "手动指定" : null;
                }
                catch (SlopeFault ex) when (ex.ReaderUnavailable)
                {
                    bind = false;
                    issue = "天正不可用";
                    detail = ex.Message;
                }
                catch (Exception ex)
                {
                    detail = ex.Message;
                    if (ex is Autodesk.AutoCAD.Runtime.Exception) bind = false;
                }
                rows.Add((id, computed, displayed, issue, detail, update, bind));
            }
            return rows.ToArray();
        }

        internal bool Update(Transaction tr, ObjectId id)
        {
            if (readOnly || id.IsNull || !id.IsValid || id.IsErased || id.Database != db) return false;
            var block = tr.GetObject(id, OpenMode.ForRead) as BlockReference;
            if (block == null || block.OwnerId != model) return false;
            var relation = Drawing.ReadRelation(block, tr);
            var result = Measure(tr, block, relation);
            return Drawing.Render(db, tr, block, relation, settings, result);
        }
    }
}
