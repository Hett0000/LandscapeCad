using System.Collections.Generic;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Runtime;

namespace CadPlugins.LandscapeCad
{
    internal sealed class PolylineLabelLink : ObjectOverrule
    {
        private const string AppName = "LANDCAD_LABEL_PATH";
        private static PolylineLabelLink active;
        private readonly HashSet<ObjectId> erasing = new HashSet<ObjectId>();
        private static RXClass LeaderClass => RXObject.GetClass(typeof(MLeader));
        private static RXClass PolylineClass => RXObject.GetClass(typeof(Polyline));

        internal static void Register()
        {
            if (active != null) return;
            active = new PolylineLabelLink();
            active.SetXDataFilter(AppName);
            AddOverrule(LeaderClass, active, false);
            AddOverrule(PolylineClass, active, false);
        }

        internal static void Unregister()
        {
            if (active == null) return;
            RemoveOverrule(PolylineClass, active);
            RemoveOverrule(LeaderClass, active);
            active.Dispose();
            active = null;
        }

        internal static void Bind(MLeader leader, Polyline path, Transaction tx)
        {
            var registry = (RegAppTable)tx.GetObject(leader.Database.RegAppTableId, OpenMode.ForRead);
            if (!registry.Has(AppName))
            {
                registry.UpgradeOpen();
                var app = new RegAppTableRecord { Name = AppName };
                registry.Add(app);
                tx.AddNewlyCreatedDBObject(app, true);
            }
            WriteLink(leader, path);
            WriteLink(path, leader);
        }

        private static void WriteLink(Entity entity, Entity partner)
        {
            using (var data = new ResultBuffer(new TypedValue((int)DxfCode.ExtendedDataRegAppName, AppName),
                new TypedValue((int)DxfCode.ExtendedDataHandle, partner.Handle.ToString())))
                entity.XData = data;
        }

        // A chain reduced to one surviving plant becomes an ordinary leader.
        internal static void RemovePath(MLeader leader, Polyline path)
        {
            if (!path.IsWriteEnabled) path.UpgradeOpen();
            using (var empty = new ResultBuffer(new TypedValue((int)DxfCode.ExtendedDataRegAppName, AppName)))
            {
                leader.XData = empty;
                path.XData = empty;
            }
            path.Erase();
        }

        private static string LinkedHandle(Entity entity)
        {
            using (var data = entity.GetXDataForApplication(AppName))
            {
                var values = data?.AsArray();
                return values?.Length == 2 && values[1].TypeCode == (int)DxfCode.ExtendedDataHandle
                    ? values[1].Value?.ToString() : null;
            }
        }

        internal static Entity Partner(Entity subject, Transaction tx)
        {
            var partner = Drawing.Find(subject.Database, tx, LinkedHandle(subject), subject.OwnerId);
            if (!(subject is MLeader && partner is Polyline) && !(subject is Polyline && partner is MLeader)) return null;
            return LinkedHandle(partner) == subject.Handle.ToString() ? partner : null;
        }

        public override void Erase(DBObject subject, bool erase)
        {
            if (!erase || subject.IsUndoing || subject.ObjectId.IsNull || erasing.Contains(subject.ObjectId))
            {
                base.Erase(subject, erase);
                return;
            }
            var manager = subject.Database.TransactionManager;
            if (manager.TopTransaction is Transaction existing)
            {
                ErasePair((Entity)subject, existing);
                return;
            }
            using (var tx = manager.StartOpenCloseTransaction())
            {
                ErasePair((Entity)subject, tx);
                tx.Commit();
            }
        }

        private void ErasePair(Entity subject, Transaction tx)
        {
            var partner = Partner(subject, tx);
            if (partner == null)
            {
                base.Erase(subject, true);
                return;
            }
            if (!partner.IsWriteEnabled) partner.UpgradeOpen();
            erasing.Add(partner.ObjectId);
            try
            {
                base.Erase(subject, true);
                partner.Erase();
            }
            finally { erasing.Remove(partner.ObjectId); }
        }
    }
}
