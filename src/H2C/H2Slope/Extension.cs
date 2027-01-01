using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using CadApp = Autodesk.AutoCAD.ApplicationServices.Core.Application;

namespace H2Slope
{
    public sealed class Extension : Autodesk.AutoCAD.Runtime.IExtensionApplication
    {
        private static readonly Dictionary<Document, DrawingSession> sessions =
            new Dictionary<Document, DrawingSession>();

        internal static DrawingSession Session(Document doc)
        {
            DrawingSession session;
            if (!sessions.TryGetValue(doc, out session))
                sessions[doc] = session = new DrawingSession(doc);
            return session;
        }

        public void Initialize()
        {
            var docs = CadApp.DocumentManager;
            foreach (Document doc in docs)
                Session(doc);
            docs.DocumentCreated += Created;
            docs.DocumentToBeDestroyed += Closing;
            CadApp.Idle += Idle;
            CadApp.PreTranslateMessage += DoubleClick;
        }

        public void Terminate()
        {
            CadApp.Idle -= Idle;
            CadApp.PreTranslateMessage -= DoubleClick;
            CadApp.DocumentManager.DocumentCreated -= Created;
            CadApp.DocumentManager.DocumentToBeDestroyed -= Closing;
            foreach (var session in sessions.Values)
                session.Dispose();
            sessions.Clear();
        }

        private static void Created(object sender, DocumentCollectionEventArgs args)
        {
            Session(args.Document);
        }

        private static void Closing(object sender, DocumentCollectionEventArgs args)
        {
            DrawingSession session;
            if (sessions.TryGetValue(args.Document, out session))
            {
                session.Dispose();
                sessions.Remove(args.Document);
            }
        }

        [DllImport("user32.dll")]
        private static extern bool IsChild(IntPtr parent, IntPtr child);
        [DllImport("user32.dll")]
        private static extern int MapWindowPoints(IntPtr from, IntPtr to, ref System.Drawing.Point point, uint count);

        private static void DoubleClick(object sender, PreTranslateMessageEventArgs args)
        {
            // Consume the actual drawing click before the CUI macro queues an editor command and its pick point.
            if (args.Handled || args.Message.message != 0x0203) return; // WM_LBUTTONDBLCLK
            var doc = CadApp.DocumentManager.MdiActiveDocument;
            if (doc == null || doc.IsReadOnly || !string.IsNullOrEmpty(doc.CommandInProgress)) return;
            try
            {
                var msg = args.Message;
                var window = doc.Window.Handle;
                if (msg.hwnd != window && !IsChild(window, msg.hwnd)) return;
                if (Convert.ToInt32(CadApp.GetSystemVariable("DBLCLKEDIT")) == 0 ||
                    doc.Database.CurrentSpaceId != Drawing.ModelSpace(doc.Database)) return;
                long packed = msg.lParam.ToInt64();
                var pixel = new System.Drawing.Point(unchecked((short)packed), unchecked((short)(packed >> 16)));
                // Editor.PointToWorld expects drawing-client pixels, including with a rotated UCS.
                MapWindowPoints(msg.hwnd, window, ref pixel, 1);
                var point = new System.Windows.Point(pixel.X, pixel.Y);
                // The first click already activated this viewport. GetViewportNumber can return 0
                // for valid model-space pixels on AutoCAD 2026.
                int viewport = Convert.ToInt32(CadApp.GetSystemVariable("CVPORT"));
                args.Handled = Session(doc).QueueDoubleClick(doc.Editor.PointToWorld(point, viewport));
            }
            catch (Autodesk.AutoCAD.Runtime.Exception) { }
        }

        private static void Idle(object sender, EventArgs args)
        {
            var doc = CadApp.DocumentManager.MdiActiveDocument;
            if (doc == null || !string.IsNullOrEmpty(doc.CommandInProgress) ||
                !doc.Editor.IsQuiescent)
                return;
            var session = Session(doc);
            try
            {
                if (session.RunMove() || session.RunDoubleClick() || session.RunAlias() || doc.IsReadOnly)
                    return;
                session.ObserveScale();
                if (!session.Ready)
                    return;
                session.QueueRefresh();
            }
            catch (System.Exception ex)
            {
                session.RetryLater(ex.Message);
            }
        }
    }

    internal sealed class DrawingSession : IDisposable
    {
        private readonly Document doc;
        private readonly Database db;
        private readonly Dictionary<ObjectId, HashSet<ObjectId>> links =
            new Dictionary<ObjectId, HashSet<ObjectId>>();
        private readonly HashSet<ObjectId> pending = new HashSet<ObjectId>();
        private readonly HashSet<ObjectId> candidates = new HashSet<ObjectId>();
        private readonly Dictionary<ObjectId, string> malformed = new Dictionary<ObjectId, string>();
        private readonly Dictionary<ObjectId, double> scaleChanges = new Dictionary<ObjectId, double>();
        private ObjectId[] selection = new ObjectId[0];
        private ObjectId[] scaleSelection = new ObjectId[0];
        private double observedScale;
        private DateTime nextScalePoll;
        private string scaleCommand;
        private readonly Dictionary<ObjectId, Relation> relations = new Dictionary<ObjectId, Relation>();
        private bool rebuild = true;
        private bool writing;
        private bool refreshQueued;
        private DateTime retry;
        private string lastProblem;
        private string queuedAlias;
        private ObjectId doubleClickId;
        private bool doubleClickQueued;
        private ObjectId moveId;
        private bool moveQueued;
        private TangentExport export;

        internal bool Ready
        {
            get { return !writing && !refreshQueued && DateTime.UtcNow >= retry && (rebuild || pending.Count > 0 || candidates.Count > 0); }
        }

        internal DrawingSession(Document document)
        {
            doc = document;
            db = doc.Database;
            db.ObjectModified += Modified;
            db.ObjectErased += Erased;
            db.ObjectAppended += Appended;
            db.ObjectReappended += Appended;
            db.ObjectUnappended += Appended;
            doc.ImpliedSelectionChanged += SelectionChanged;
            doc.CommandWillStart += CommandStarting;
            doc.CommandEnded += CommandEnded;
            doc.CommandCancelled += CommandInterrupted;
            doc.CommandFailed += CommandInterrupted;
            doc.UnknownCommand += UnknownCommand;
        }

        public void Dispose()
        {
            if (export != null) export.Dispose();
            doc.UnknownCommand -= UnknownCommand;
            doc.CommandFailed -= CommandInterrupted;
            doc.CommandCancelled -= CommandInterrupted;
            doc.CommandEnded -= CommandEnded;
            doc.CommandWillStart -= CommandStarting;
            doc.ImpliedSelectionChanged -= SelectionChanged;
            db.ObjectUnappended -= Appended;
            db.ObjectReappended -= Appended;
            db.ObjectAppended -= Appended;
            db.ObjectErased -= Erased;
            db.ObjectModified -= Modified;
        }

        internal bool QueueDoubleClick(Autodesk.AutoCAD.Geometry.Point3d point)
        {
            var options = new PromptNestedEntityOptions("")
            {
                UseNonInteractivePickPoint = true,
                NonInteractivePickPoint = point.TransformBy(doc.Editor.CurrentUserCoordinateSystem.Inverse())
            };
            var hit = doc.Editor.GetNestedEntity(options);
            if (hit.Status != PromptStatus.OK)
                return false;
            var owners = hit.GetContainers();
            var id = Commands.AnnotationOwner(db, owners.Length == 0 ? hit.ObjectId : owners[owners.Length - 1]);
            if (id.IsNull) return false;
            doubleClickId = id;
            doubleClickQueued = true;
            return true;
        }

        internal bool RunDoubleClick()
        {
            if (!doubleClickQueued) return false;
            doubleClickQueued = false;
            doc.SendStringToExecute("H2SPEDIT ", false, false, false);
            return true;
        }

        internal ObjectId TakeDoubleClick()
        {
            var id = doubleClickId;
            doubleClickId = ObjectId.Null;
            return id;
        }

        internal void QueueMove(ObjectId id)
        {
            moveId = id;
            moveQueued = true;
        }

        internal bool RunMove()
        {
            if (!moveQueued)
                return false;
            moveQueued = false;
            try
            {
                doc.SendStringToExecute("H2SPMOVE ", false, false, false);
                return true;
            }
            catch
            {
                moveId = ObjectId.Null;
                throw;
            }
        }

        internal ObjectId TakeMove()
        {
            var id = moveId;
            moveId = ObjectId.Null;
            moveQueued = false;
            return id;
        }

        private void UnknownCommand(object sender, UnknownCommandEventArgs args)
        {
            queuedAlias = Shortcuts.Find(args.GlobalCommandName);
        }

        internal bool RunAlias()
        {
            if (queuedAlias == null)
                return false;
            string command = queuedAlias;
            queuedAlias = null;
            doc.SendStringToExecute(command + " ", false, false, false);
            return true;
        }

        internal void InspectLater(ObjectId id)
        {
            candidates.Add(id);
            retry = DateTime.MinValue;
        }

        internal void RefreshAll()
        {
            pending.UnionWith(relations.Keys);
            retry = DateTime.MinValue;
        }

        private void SelectionChanged(object sender, EventArgs args)
        {
            if (writing || CadApp.DocumentManager.MdiActiveDocument != doc)
                return;
            if (selection.Length > 0 && scaleCommand == null && string.IsNullOrEmpty(doc.CommandInProgress))
                CheckScale(selection);
            selection = CurrentSelection();
        }

        private ObjectId[] CurrentSelection()
        {
            var picked = doc.Editor.SelectImplied();
            return picked.Status == PromptStatus.OK ? picked.Value.GetObjectIds()
                .Where(id => relations.ContainsKey(id) || candidates.Contains(id)).ToArray() : new ObjectId[0];
        }

        private void CommandStarting(object sender, CommandEventArgs args)
        {
            if (TangentExport.IsCommand(args.GlobalCommandName))
            {
                if (export == null)
                {
                    try { export = new TangentExport(doc); }
                    catch (System.Exception ex)
                    {
                        doc.Editor.WriteMessage("\nH2Slope：无法准备天正导出关联处理，" + ex.Message);
                    }
                }
                return;
            }
            string name = args.GlobalCommandName.ToUpperInvariant();
            if (name != "TPSCALE" && name != "TCHSCALE" && name != "DQBL" && name != "GBBL" &&
                name != "TUNIONSCALE" && name != "TSETTING" && name != "TSETTINGEX" &&
                name != "TOPTIONS" && name != "TUNITSET")
                return;
            scaleCommand = name;
            observedScale = TangentElevation.CurrentScale();
            scaleSelection = CurrentSelection();
        }

        internal void ObserveScale()
        {
            if (DateTime.UtcNow < nextScalePoll || scaleCommand != null)
                return;
            nextScalePoll = DateTime.UtcNow.AddMilliseconds(200);
            CheckScale(selection);
        }

        private void CheckScale(ObjectId[] targets)
        {
            if (relations.Count == 0 && candidates.Count == 0)
                return;
            double scale = TangentElevation.CurrentScale();
            if (scale > 0 && observedScale > 0 && Math.Abs(scale - observedScale) > 1e-9)
                SetScale(targets, scale);
            if (scale > 0)
                observedScale = scale;
        }

        internal int SetScale(IEnumerable<ObjectId> targets, double scale)
        {
            int count = 0;
            foreach (var id in targets)
            {
                if (!id.IsValid || id.IsErased || id.IsNull || id.Database != db ||
                    id.ObjectClass.DxfName != "INSERT")
                    continue;
                if (!relations.ContainsKey(id) && !candidates.Contains(id))
                    continue;
                scaleChanges[id] = scale;
                pending.Add(id);
                count++;
            }
            if (count > 0)
                retry = DateTime.MinValue;
            return count;
        }

        internal void Rebuild()
        {
            rebuild = true;
            retry = DateTime.MinValue;
        }

        private void CommandInterrupted(object sender, CommandEventArgs args)
        {
            FinishExport(args.GlobalCommandName, false);
            if (string.Equals(args.GlobalCommandName, "H2SPUPDATE", StringComparison.OrdinalIgnoreCase))
                refreshQueued = false;
            if (string.Equals(scaleCommand, args.GlobalCommandName, StringComparison.OrdinalIgnoreCase))
            {
                scaleCommand = null;
                scaleSelection = new ObjectId[0];
                observedScale = TangentElevation.CurrentScale();
            }
            if (pending.Count > 0 || candidates.Count > 0)
                retry = DateTime.MinValue;
        }

        private void CommandEnded(object sender, CommandEventArgs args)
        {
            FinishExport(args.GlobalCommandName, true);
            if (string.Equals(scaleCommand, args.GlobalCommandName, StringComparison.OrdinalIgnoreCase))
            {
                scaleCommand = null;
                CheckScale(scaleSelection);
                scaleSelection = new ObjectId[0];
                selection = CurrentSelection();
            }
            // A command can finish with notification suppressed by the source object.
            switch (args.GlobalCommandName.ToUpperInvariant())
            {
                case "U":
                case "UNDO":
                case "REDO":
                case "MREDO":
                case "RECOVER":
                case "AUDIT":
                    Rebuild();
                    return;
            }

            // Keep derived graphics in the original user command when it still owns the write lock.
            if (!doc.IsReadOnly && !writing && pending.Count > 0 &&
                !args.GlobalCommandName.StartsWith("H2SP", StringComparison.OrdinalIgnoreCase))
            {
                try { Refresh(false, false, true); }
                catch (Autodesk.AutoCAD.Runtime.Exception) { }
            }
        }

        private void FinishExport(string command, bool completed)
        {
            if (export == null || !TangentExport.IsCommand(command))
                return;
            var current = export;
            export = null;
            current.Finish(completed);
        }

        private void Modified(object sender, ObjectEventArgs args)
        {
            OnChange(args.DBObject, false);
        }

        private void Erased(object sender, ObjectErasedEventArgs args)
        {
            OnChange(args.DBObject, true);
        }

        private void Appended(object sender, ObjectEventArgs args)
        {
            OnChange(args.DBObject, true);
        }

        private void OnChange(DBObject obj, bool structural)
        {
            if (writing)
                return;
            var id = obj.ObjectId;
            if (id.IsNull)
                return;
            HashSet<ObjectId> affected;
            if (links.TryGetValue(id, out affected))
                pending.UnionWith(affected);
            if (relations.ContainsKey(id))
                pending.Add(id);
            if (obj is LayerTableRecord && pending.Count > 0)
                retry = DateTime.MinValue;
            if (structural && obj is BlockReference)
                candidates.Add(id);
        }

        private void Index(ObjectId id, Relation relation)
        {
            Relation old;
            if (relations.TryGetValue(id, out old))
            {
                Unlink(old.A.Id, id);
                Unlink(old.B.Id, id);
                relations.Remove(id);
            }
            if (relation == null)
                return;
            relations[id] = relation;
            Link(relation.A.Id, id);
            Link(relation.B.Id, id);
            pending.Add(id);
        }

        private void Link(ObjectId source, ObjectId block)
        {
            if (source.IsNull)
                return;
            HashSet<ObjectId> refs;
            if (!links.TryGetValue(source, out refs))
                links[source] = refs = new HashSet<ObjectId>();
            refs.Add(block);
        }

        private void Unlink(ObjectId source, ObjectId block)
        {
            HashSet<ObjectId> refs;
            if (links.TryGetValue(source, out refs))
            {
                refs.Remove(block);
                if (refs.Count == 0)
                    links.Remove(source);
            }
        }

        private void Inspect(Transaction tr, ObjectId id)
        {
            Index(id, null);
            malformed.Remove(id);
            pending.Remove(id);
            if (!id.IsValid || id.IsErased)
            {
                scaleChanges.Remove(id);
                return;
            }
            BlockReference block = tr.GetObject(id, OpenMode.ForRead) as BlockReference;
            if (block == null || block.OwnerId != Drawing.ModelSpace(db))
                return;
            try
            {
                Index(id, Drawing.ReadRelation(block, tr));
            }
            catch (Exception ex)
            {
                malformed[id] = ex.Message;
            }
        }

        internal void RetryLater(string message)
        {
            retry = DateTime.UtcNow.AddSeconds(2);
            if (message != lastProblem)
                doc.Editor.WriteMessage("\nH2Slope 待更新：" + message);
            lastProblem = message;
        }

        internal void QueueRefresh()
        {
            refreshQueued = true;
            try
            {
                doc.SendStringToExecute("H2SPUPDATE ", false, false, false);
            }
            catch
            {
                refreshQueued = false;
                throw;
            }
        }

        internal void RunQueuedRefresh()
        {
            if (!refreshQueued)
                return;
            refreshQueued = false;
            if (!doc.IsReadOnly)
                Refresh(false);
        }

        internal void Refresh(bool report, bool derived = true, bool finishEdit = false)
        {
            writing = true;
            try
            {
                RefreshCore(report, derived, finishEdit);
            }
            finally
            {
                writing = false;
            }
        }

        private void RefreshCore(bool report, bool derived, bool finishEdit)
        {
            Settings settings;
            using (var tr = db.TransactionManager.StartTransaction())
            {
                if (rebuild || report)
                {
                    links.Clear();
                    relations.Clear();
                    pending.Clear();
                    malformed.Clear();
                    var space = (BlockTableRecord)tr.GetObject(Drawing.ModelSpace(db), OpenMode.ForRead);
                    foreach (ObjectId id in space)
                        if (id.IsValid && !id.IsErased && id.ObjectClass.DxfName == "INSERT")
                            Inspect(tr, id);
                    candidates.Clear();
                    rebuild = false;
                }
                foreach (var id in candidates.ToArray())
                    Inspect(tr, id);
                candidates.Clear();
                foreach (var id in scaleChanges.Keys.ToArray())
                    if (!relations.ContainsKey(id))
                        scaleChanges.Remove(id);

                if (relations.Count == 0)
                {
                    if (report)
                    {
                        foreach (var item in malformed)
                            Report(item.Key, item.Value);
                        doc.Editor.WriteMessage("\n正常 0，待更新 0，失效 " + malformed.Count + "。");
                    }
                    return;
                }
                settings = Drawing.ReadSettings(db, tr);
                if (settings == null && !doc.IsReadOnly)
                {
                    // An imported block can arrive without drawing settings. Its text must not
                    // keep presenting a previous slope as live.
                    settings = new Settings { ModelM = 0.001 };
                }
            }

            var samples = new Dictionary<ObjectId, Sample>();
            var faults = new Dictionary<ObjectId, string>();
            int ok = 0, invalid = malformed.Count, waiting = 0;
            bool changed = false;
            if (report)
                foreach (var item in malformed)
                    Report(item.Key, item.Value);
            var batch = pending.ToArray();
            var start = System.Diagnostics.Stopwatch.StartNew();
            foreach (var id in batch)
            {
                if (!report && !finishEdit && start.ElapsedMilliseconds > 20 && ok + invalid + waiting > malformed.Count)
                    break;
                string reason = null;
                try
                {
                    using (var tr = db.TransactionManager.StartTransaction())
                    {
                        var block = (BlockReference)tr.GetObject(id, OpenMode.ForRead);
                        var relation = relations[id];
                        double originalScale = relation.PlotFactor;
                        Result result = null;
                        try
                        {
                            if (!Drawing.Owns(block, relation, settings))
                                throw new SlopeFault("复制或导入的标注需要重新绑定。");
                            if (relation.A.Id == relation.B.Id)
                                throw new SlopeFault("两个端点不能引用同一对象。");
                            var a = ReadSample(tr, relation.A.Id, samples, faults);
                            var b = ReadSample(tr, relation.B.Id, samples, faults);
                            result = Result.Calculate(a, b, relation, settings);
                        }
                        catch (SlopeFault ex)
                        {
                            reason = ex.Message;
                        }
                        if (doc.IsReadOnly)
                            throw new SlopeFault("图纸为只读或缺少坡度设置。");
                        double newScale = 0;
                        bool rescale = result != null && scaleChanges.TryGetValue(id, out newScale);
                        try
                        {
                            if (rescale)
                                relation.PlotFactor = newScale;
                            bool graphicsChanged = Drawing.Render(db, tr, block, relation, settings, result, derived && !rescale);
                            if (rescale)
                            {
                                if (!block.IsWriteEnabled)
                                    tr.GetObject(id, OpenMode.ForWrite);
                                Drawing.SaveRelation(block, tr, relation);
                            }
                            if (graphicsChanged)
                                db.TransactionManager.QueueForGraphicsFlush();
                            tr.Commit();
                            changed |= graphicsChanged;
                        }
                        catch
                        {
                            relation.PlotFactor = originalScale;
                            throw;
                        }
                    }
                    scaleChanges.Remove(id);
                    pending.Remove(id);
                    if (reason == null)
                        ok++;
                    else
                    {
                        invalid++;
                        if (report)
                            Report(id, reason);
                    }
                }
                catch (Exception ex)
                {
                    waiting++;
                    pending.Remove(id);
                    pending.Add(id);
                    if (report)
                        Report(id, ex.Message);
                }
            }
            if (waiting > 0)
                RetryLater(waiting + " 条标注，需要时运行 H2SPCHECK 查看句柄和原因。");
            else
            {
                lastProblem = null;
                retry = DateTime.MinValue;
            }

            if (changed)
                doc.Editor.UpdateScreen();
            if (report)
                doc.Editor.WriteMessage("\n正常 " + ok + "，待更新 " + waiting + "，失效 " + invalid + "。");
        }

        private Sample ReadSample(Transaction tr, ObjectId id, Dictionary<ObjectId, Sample> samples,
            Dictionary<ObjectId, string> faults)
        {
            string fault;
            if (faults.TryGetValue(id, out fault))
                throw new SlopeFault(fault);
            Sample sample;
            if (samples.TryGetValue(id, out sample))
                return sample;
            try
            {
                sample = TangentElevation.Read(Drawing.Source(tr, Drawing.ModelSpace(db), id));
                samples.Add(id, sample);
                return sample;
            }
            catch (SlopeFault ex)
            {
                faults[id] = ex.Message;
                throw;
            }
        }

        private void Report(ObjectId id, string reason)
        {
            doc.Editor.WriteMessage("\n坡度标注 #" + id.Handle + "  " + reason);
        }
    }

}
