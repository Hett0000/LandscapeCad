using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;

namespace H2Slope
{
    internal sealed class TangentExport : IDisposable
    {
        private const int WhCallWndProc = 4;
        private const int WmCommand = 0x111;
        private const int IdOk = 1;
        private const int Cmb1 = 1136; // Windows file dialog's Save as type control.
        private const int CbGetCurSel = 0x147;
        private const int CbGetLbText = 0x148;
        private const int CbGetLbTextLen = 0x149;

        private readonly Document source;
        private readonly IntPtr sourceDatabase;
        private readonly WindowHook callback;
        private readonly Dictionary<IntPtr, Database> copies = new Dictionary<IntPtr, Database>();
        private readonly HashSet<IntPtr> exportCopies = new HashSet<IntPtr>();
        private readonly HashSet<ObjectId> sourceRelations = new HashSet<ObjectId>();
        private readonly Dictionary<IntPtr, HashSet<ObjectId>> clonedRelations =
            new Dictionary<IntPtr, HashSet<ObjectId>>();
        private readonly Settings sourceSettings;
        private IntPtr hook;
        private bool? exportT3;
        private int count;
        private string error;

        private delegate IntPtr WindowHook(int code, IntPtr wParam, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        private struct WindowMessage
        {
            internal IntPtr LParam;
            internal IntPtr WParam;
            internal uint Message;
            internal IntPtr Window;
        }

        [DllImport("kernel32.dll")]
        private static extern uint GetCurrentThreadId();
        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SetWindowsHookEx(int kind, WindowHook procedure, IntPtr module, uint thread);
        [DllImport("user32.dll")]
        private static extern bool UnhookWindowsHookEx(IntPtr handle);
        [DllImport("user32.dll")]
        private static extern IntPtr CallNextHookEx(IntPtr handle, int code, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")]
        private static extern IntPtr GetDlgItem(IntPtr window, int id);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClassName(IntPtr window, StringBuilder name, int size);
        [DllImport("user32.dll", EntryPoint = "SendMessageW")]
        private static extern IntPtr SendMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll", EntryPoint = "SendMessageW", CharSet = CharSet.Unicode)]
        private static extern IntPtr SendMessageText(IntPtr window, int message, IntPtr wParam, StringBuilder text);

        internal static bool IsCommand(string command)
        {
            switch (command.TrimStart('.', '_').ToUpperInvariant())
            {
                case "TSAVEAS":
                case "TPARTSAVEAS":
                case "ARCHDWGEXPORT":
                    return true;
                default:
                    return false;
            }
        }

        internal TangentExport(Document source)
        {
            this.source = source;
            sourceDatabase = source.Database.UnmanagedObject;
            using (var tr = source.Database.TransactionManager.StartOpenCloseTransaction())
            {
                sourceSettings = Drawing.ReadSettings(source.Database, tr);
                if (sourceSettings == null)
                    return;
                var model = (BlockTableRecord)tr.GetObject(Drawing.ModelSpace(source.Database), OpenMode.ForRead);
                foreach (ObjectId id in model)
                {
                    if (id.IsErased || id.ObjectClass.DxfName != "INSERT")
                        continue;
                    var block = (BlockReference)tr.GetObject(id, OpenMode.ForRead);
                    try
                    {
                        var relation = Drawing.ReadRelation(block, tr);
                        if (relation != null && Drawing.Owns(block, relation, sourceSettings))
                            sourceRelations.Add(id);
                    }
                    catch (SlopeFault) { }
                }
            }
            callback = ObserveDialog;
            hook = SetWindowsHookEx(WhCallWndProc, callback, IntPtr.Zero, GetCurrentThreadId());
            if (hook != IntPtr.Zero)
                Database.DatabaseConstructed += ObserveDatabase;
            else
                error = "无法识别图形导出的保存类型。";
        }

        private IntPtr ObserveDialog(int code, IntPtr wParam, IntPtr lParam)
        {
            if (code >= 0 && lParam != IntPtr.Zero)
            {
                try
                {
                    var message = (WindowMessage)Marshal.PtrToStructure(lParam, typeof(WindowMessage));
                    if (message.Message == WmCommand && (message.WParam.ToInt64() & 0xffff) == IdOk)
                        ReadExportType(message.Window);
                }
                catch (System.Exception ex) { error = ex.Message; }
            }
            return CallNextHookEx(hook, code, wParam, lParam);
        }

        private void ReadExportType(IntPtr window)
        {
            var type = GetDlgItem(window, Cmb1);
            var name = new StringBuilder(32);
            if (type == IntPtr.Zero || GetClassName(type, name, name.Capacity) == 0 || name.ToString() != "ComboBox")
                return;
            var index = SendMessage(type, CbGetCurSel, IntPtr.Zero, IntPtr.Zero);
            var size = SendMessage(type, CbGetLbTextLen, index, IntPtr.Zero).ToInt64();
            if (size <= 0 || size > 512)
                return;
            var text = new StringBuilder((int)size + 1);
            if (SendMessageText(type, CbGetLbText, index, text).ToInt64() <= 0)
                return;
            string label = text.ToString().Replace(" ", "").TrimStart();
            if (label.StartsWith("天正", StringComparison.Ordinal))
                exportT3 = label.StartsWith("天正3文件(", StringComparison.Ordinal) ||
                    label.StartsWith("天正T3文件(", StringComparison.OrdinalIgnoreCase);
        }

        private void ObserveDatabase(object sender, EventArgs args)
        {
            if (!exportT3.HasValue)
                return;
            try
            {
                var copy = sender as Database;
                if (copy == null)
                    return;
                var key = copy.UnmanagedObject;
                if (key == sourceDatabase || copies.ContainsKey(key))
                    return;
                copy.BeginDeepClone += ObserveClone;
                copy.BeginDeepCloneTranslation += CollectClonedRelations;
                copy.BeginSave += PrepareCopy;
                copy.DatabaseToBeDestroyed += CopyDestroyed;
                copies.Add(key, copy);
            }
            catch (System.Exception ex) { error = ex.Message; }
        }

        private void ObserveClone(object sender, IdMappingEventArgs args)
        {
            try
            {
                var map = args.IdMapping;
                if (map.DeepCloneContext == DeepCloneType.Wblock && map.OriginalDatabase.UnmanagedObject == sourceDatabase)
                    exportCopies.Add(((Database)sender).UnmanagedObject);
            }
            catch (Autodesk.AutoCAD.Runtime.Exception ex)
            {
                if (ex.ErrorStatus != Autodesk.AutoCAD.Runtime.ErrorStatus.NotApplicable)
                    error = ex.Message;
            }
        }

        private void CopyDestroyed(object sender, EventArgs args)
        {
            var key = ((Database)sender).UnmanagedObject;
            copies.Remove(key);
            exportCopies.Remove(key);
            clonedRelations.Remove(key);
        }

        private void CollectClonedRelations(object sender, IdMappingEventArgs args)
        {
            var key = ((Database)sender).UnmanagedObject;
            if (exportT3 != false || !exportCopies.Contains(key))
                return;
            try
            {
                var map = args.IdMapping;
                if (map.DeepCloneContext != DeepCloneType.Wblock || map.OriginalDatabase.UnmanagedObject != sourceDatabase)
                    return;
                HashSet<ObjectId> destinationIds;
                if (!clonedRelations.TryGetValue(key, out destinationIds))
                    clonedRelations.Add(key, destinationIds = new HashSet<ObjectId>());
                foreach (IdPair pair in map)
                    if (pair.IsCloned && sourceRelations.Contains(pair.Key))
                        destinationIds.Add(pair.Value);
            }
            catch (Autodesk.AutoCAD.Runtime.Exception ex)
            {
                if (ex.ErrorStatus != Autodesk.AutoCAD.Runtime.ErrorStatus.NotApplicable)
                    error = ex.Message;
            }
        }

        private void PrepareCopy(object sender, DatabaseIOEventArgs args)
        {
            var copy = (Database)sender;
            if (!exportT3.HasValue || !exportCopies.Contains(copy.UnmanagedObject) ||
                !string.Equals(System.IO.Path.GetExtension(args.FileName), ".dwg", StringComparison.OrdinalIgnoreCase))
                return;
            try
            {
                using (var tr = copy.TransactionManager.StartTransaction())
                {
                    int detached = 0;
                    if (!exportT3.Value)
                    {
                        PreserveCopyBindings(copy, tr);
                        tr.Commit();
                        return;
                    }
                    var table = (BlockTable)tr.GetObject(copy.BlockTableId, OpenMode.ForRead);
                    foreach (ObjectId recordId in table)
                    {
                        var record = (BlockTableRecord)tr.GetObject(recordId, OpenMode.ForRead);
                        if (record.IsFromExternalReference || record.IsDependent)
                            continue;
                        foreach (ObjectId id in record)
                        {
                            if (id.IsErased || id.ObjectClass.DxfName != "INSERT")
                                continue;
                            var block = (BlockReference)tr.GetObject(id, OpenMode.ForRead);
                            if (Drawing.Detach(block, tr, true))
                                detached++;
                        }
                    }
                    tr.Commit();
                    count += detached;
                }
            }
            catch (System.Exception ex) { error = ex.Message; }
        }

        private void PreserveCopyBindings(Database copy, Transaction tr)
        {
            HashSet<ObjectId> ids;
            if (!clonedRelations.TryGetValue(copy.UnmanagedObject, out ids) || ids.Count == 0)
                return;
            var model = Drawing.ModelSpace(copy);
            var settings = Drawing.ReadSettings(copy, tr);
            if (settings != null && settings.DrawingId != sourceSettings.DrawingId)
                return;
            foreach (var id in ids)
            {
                if (id.IsNull || !id.IsValid || id.IsErased)
                    continue;
                var block = tr.GetObject(id, OpenMode.ForRead) as BlockReference;
                if (block == null || block.OwnerId != model)
                    continue;
                var relation = Drawing.ReadRelation(block, tr);
                if (relation == null || relation.DrawingId != sourceSettings.DrawingId ||
                    relation.A.Id == relation.B.Id || !IsElevation(copy, relation.A.Id) || !IsElevation(copy, relation.B.Id))
                    continue;
                if (settings == null)
                {
                    Drawing.SaveSettings(copy, tr, sourceSettings);
                    settings = sourceSettings;
                }
                if (!Drawing.Owns(block, relation, settings))
                    Drawing.SaveRelation(block, tr, relation);
            }
        }

        private static bool IsElevation(Database db, ObjectId id)
        {
            return !id.IsNull && id.IsValid && !id.IsErased && id.Database.UnmanagedObject == db.UnmanagedObject &&
                id.ObjectClass.DxfName == "TCH_ELEVATION";
        }

        internal void Finish(bool completed)
        {
            Dispose();
            if (!completed)
                return;
            if (error != null)
                source.Editor.WriteMessage("\nH2Slope：天正导出关联处理失败，" + error);
            else if (count > 0)
                source.Editor.WriteMessage("\nH2Slope：T3 导出副本中已解除 " + count + " 条坡度绑定。");
        }

        public void Dispose()
        {
            if (hook == IntPtr.Zero)
                return;
            Database.DatabaseConstructed -= ObserveDatabase;
            UnhookWindowsHookEx(hook);
            hook = IntPtr.Zero;
            foreach (var copy in copies.Values)
            {
                copy.BeginDeepClone -= ObserveClone;
                copy.BeginDeepCloneTranslation -= CollectClonedRelations;
                copy.BeginSave -= PrepareCopy;
                copy.DatabaseToBeDestroyed -= CopyDestroyed;
            }
            copies.Clear();
            exportCopies.Clear();
            clonedRelations.Clear();
        }
    }
}
