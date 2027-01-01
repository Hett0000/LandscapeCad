using System;
using System.Linq;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;

namespace H2Slope
{
    public sealed partial class Commands
    {
        // The standalone module and the Core Console still have a command-line report.
        // Resolve only the already-loaded UI host. Do not load another copy from disk.
        private delegate void ShowAudit(Document doc,
            Func<Transaction,(ObjectId,string,string,string,string,bool,bool)[]> scan, Action<ObjectId[],bool> apply);

        private static ShowAudit ResolveAuditHost()
        {
            var host = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == "LandscapeCad");
            var method = host?.GetType("CadPlugins.LandscapeCad.SlopeAuditHost")?.GetMethod("Open");
            return method == null ? null : (ShowAudit)Delegate.CreateDelegate(typeof(ShowAudit), method);
        }

        private static bool OpenAudit(Document doc)
        {
            var show = ResolveAuditHost();
            if (show == null) return false;
            using (var process = System.Diagnostics.Process.GetCurrentProcess())
                if (process.ProcessName.Equals("accoreconsole", StringComparison.OrdinalIgnoreCase)) return false;
            if (!doc.Database.TileMode) throw new SlopeFault("请切换至模型选项卡检查坡度关联。");
            show(doc, tr => new SlopeAudit(doc.Database, tr, doc.IsReadOnly, TangentElevation.Read).Scan(tr),
                (ids, rebind) => ApplyAudit(doc, ids, rebind));
            return true;
        }

        private static void ApplyAudit(Document doc, ObjectId[] ids, bool rebind)
        {
            RequireModel(doc);
            var db = doc.Database;
            if (rebind)
            {
                if (ids.Length != 1) return;
                var settings = GetSettings(db);
                if (settings == null) throw new SlopeFault("请先设置坡度标注。");
                Relation relation;
                bool owns;
                using (var tr = db.TransactionManager.StartTransaction())
                {
                    var block = AnnotationBlock(tr, ids[0], Drawing.ModelSpace(db));
                    if (block == null) throw new SlopeFault("标注已删除或已解除关联。");
                    relation = Drawing.ReadRelation(block, tr);
                    owns = Drawing.Owns(block, relation, settings);
                }
                Bind(doc, ids[0], relation, settings, owns);
                return;
            }

            int count = 0;
            SlopeAudit audit;
            using (var tr = db.TransactionManager.StartTransaction())
                audit = new SlopeAudit(db, tr, doc.IsReadOnly, TangentElevation.Read);
            foreach (var id in ids)
            {
                try
                {
                    using (var tr = db.TransactionManager.StartTransaction())
                    {
                        if (!audit.Update(tr, id)) continue;
                        tr.Commit();
                        count++;
                    }
                }
                catch (Exception ex) { doc.Editor.WriteMessage("\n坡度标注 #" + id.Handle + "  " + ex.Message); }
            }
            if (count > 0) doc.Editor.UpdateScreen();
            doc.Editor.WriteMessage("\n已更新 " + count + " 条坡度标注，跳过 " + (ids.Length - count) + " 条。");
        }

        private static void Bind(Document doc, ObjectId id, Relation relation, Settings settings, bool owns)
        {
            relation.A = SelectEnd(doc, "A", settings);
            if (relation.A == null) return;
            relation.B = SelectEnd(doc, "B", settings);
            if (relation.B == null) return;
            var measured = Compute(doc.Database, relation, settings);
            if (!owns) relation.Id = Guid.NewGuid().ToString("N");
            relation.DrawingId = settings.DrawingId;
            SaveEdit(doc, id, relation, settings, measured);
        }
    }
}
