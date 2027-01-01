using Autodesk.AutoCAD.DatabaseServices;
namespace CadPlugins.LandscapeCad
{
    internal static class SheetRecords
    {
        internal const string Index="LS_INDEX_V1",Directory="LS_DIRECTORY_V1";
        internal static bool Has(Entity entity, Transaction tx,string key)=>!entity.ExtensionDictionary.IsNull &&
            ((DBDictionary)tx.GetObject(entity.ExtensionDictionary,OpenMode.ForRead)).Contains(key);
        internal static T Read<T>(Entity entity,Transaction tx,string key) where T:class=>
            entity.ExtensionDictionary.IsNull?null:Drawing.Read<T>((DBDictionary)tx.GetObject(entity.ExtensionDictionary,OpenMode.ForRead),key,tx);
        internal static void Save(Entity entity,Transaction tx,string key,object value)
        {
            if(!entity.IsWriteEnabled)entity.UpgradeOpen();
            if(entity.ExtensionDictionary.IsNull)entity.CreateExtensionDictionary();
            Drawing.Write((DBDictionary)tx.GetObject(entity.ExtensionDictionary,OpenMode.ForRead),key,value,tx);
        }
    }
}
