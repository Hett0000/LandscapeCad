using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Windows.Automation;

namespace CadAutoIME
{
    internal sealed class FocusInfo
    {
        public IntPtr Hwnd;
        public string Identity = "";
        public string Class = "";
        public bool Drawing, Command, Editable;
        public string Container = "", Field = "";
        public bool PendingAccessibility;
        public bool NativeTextRule;
        public int Revision;

        internal void MergeNative(FocusInfo native)
        {
            Drawing=native.Drawing;
            Editable=Editable || native.Editable;
            if(native.NativeTextRule) {Container=native.Container;Field=native.Field;NativeTextRule=true;}
            if(Container.Length == 0) Container=native.Container;
            if(Field.Length == 0) Field=native.Field;
        }

        internal static FocusInfo NativeSnapshot(IntPtr hwnd)
        {
            var f = new FocusInfo { Hwnd = hwnd, Class = Native.Class(hwnd), Identity = hwnd.ToInt64().ToString() };
            f.Editable = f.Class.Equals("Edit",StringComparison.OrdinalIgnoreCase) || f.Class.StartsWith("RichEdit",StringComparison.OrdinalIgnoreCase);
            IntPtr directParent=Native.GetParent(hwnd);
            bool mdi=false;
            string tangentDialog="";
            // Observed 2023 in-place editor shares the drawing HWND, ID 59648.
            // Require MDI ancestry, not a process-specific Afx class address.
            for (IntPtr p = hwnd; p != IntPtr.Zero; p = Native.GetParent(p)) {
                string c = Native.Class(p);
                if (c == "MDIClient") {mdi=true;f.Drawing = Native.GetDlgCtrlID(hwnd) == 59648 && f.Class.StartsWith("Afx:",StringComparison.Ordinal);}
                if (c == "#32770") {
                    string label=Native.Label(p);
                    if(tangentDialog.Length == 0) tangentDialog=TangentRules.DialogKind(label);
                    string container = InputPolicy.ContainerFromLabel(label);
                    if (container.Length != 0) f.Container = container;
                }
            }
            if (f.Editable) {
                IntPtr sibling = Native.GetWindow(hwnd,3); // GW_HWNDPREV
                if (Native.Class(sibling) == "Static") f.Field = InputPolicy.FieldFromLabel(Native.Label(sibling));
            }
            if(f.Editable && tangentDialog.Length != 0) {
                f.Container="tangent-annotation";
                string field=TangentRules.Field(tangentDialog,Native.GetDlgCtrlID(hwnd),Native.GetDlgCtrlID(directParent));
                if(field.Length != 0) {f.Field=field;f.NativeTextRule=true;}
            }
            if(TangentRules.IsInline(f.Class,Native.GetDlgCtrlID(hwnd),Native.GetWindowStyle(hwnd,-16),Native.Class(directParent),Native.GetDlgCtrlID(directParent),mdi)) {
                f.Editable=true;f.Container="tangent-inline";f.Field="content";f.NativeTextRule=true;
            }
            f.PendingAccessibility = !f.Drawing && !f.NativeTextRule;
            return f;
        }
    }

    // UIA clients must not inspect their own WPF tree on AutoCAD's UI thread.
    // All UIA calls, including subscription and removal, run on this MTA worker.
    internal sealed class FocusObserver : IDisposable
    {
        readonly uint pid;
        readonly Action<FocusInfo> publish;
        readonly BlockingCollection<Action> jobs = new BlockingCollection<Action>(32);
        readonly Thread worker;
        readonly AutomationFocusChangedEventHandler changed;
        volatile bool disposed;
        int request;

        public FocusObserver(uint processId, Action<FocusInfo> onFocus)
        {
            pid = processId; publish = onFocus;
            changed = delegate(object sender, AutomationFocusChangedEventArgs args) {
                if (disposed) return;
                // Do not traverse another application's tree.
                var element = sender as AutomationElement;
                if (element == null) return;
                int generation = Interlocked.Increment(ref request);
                Enqueue(delegate { Capture(element,IntPtr.Zero,generation); });
            };
            worker = new Thread(Run) { IsBackground = true, Name = "CAD AutoIME UIA" };
            worker.SetApartmentState(ApartmentState.MTA); worker.Start();
        }
        void Enqueue(Action action) { if (!disposed) { try { jobs.TryAdd(action); } catch (InvalidOperationException) {} } }
        void Run()
        {
            bool subscribed = false;
            try {
                try { Automation.AddAutomationFocusChangedEventHandler(changed); subscribed = true; } catch {}
                foreach (Action action in jobs.GetConsumingEnumerable()) {
                    if (disposed) break;
                    try { action(); } catch (Exception) { /* unavailable/destroyed provider; native fallback remains */ }
                }
            } finally {
                if(subscribed) try { Automation.RemoveAutomationFocusChangedEventHandler(changed); } catch {}
            }
        }
        public void Request(IntPtr hwnd)
        {
            int generation = Interlocked.Increment(ref request);
            Enqueue(delegate {
                if (generation != request) return;
                Capture(AutomationElement.FocusedElement,hwnd,generation);
            });
        }
        void Capture(AutomationElement element, IntPtr expected, int generation)
        {
            if (disposed || element == null || (generation != 0 && generation != request)) return;
            var current = element.Current;
            if ((uint)current.ProcessId != pid || !current.HasKeyboardFocus) return;
            IntPtr hwnd = new IntPtr(current.NativeWindowHandle);
            var f = new FocusInfo();
            f.Editable = current.ControlType == ControlType.Edit || current.ControlType == ControlType.Document;
            f.Class = current.ClassName;
            f.Identity = "uia:" + string.Join(".",Array.ConvertAll(element.GetRuntimeId(),i => i.ToString()));
            if (current.LabeledBy != null) f.Field = InputPolicy.FieldFromLabel(current.LabeledBy.Current.Name);
            // Edit.Name may contain the user's text. Do not read it or Value/TextPattern.
            if (f.Field.Length == 0 && f.Editable) {
                var previous = TreeWalker.ControlViewWalker.GetPreviousSibling(element);
                if (previous != null && previous.Current.ControlType == ControlType.Text)
                    f.Field = InputPolicy.FieldFromLabel(previous.Current.Name);
            }
            bool listView = false;
            AutomationElement parent = element;
            for (int i = 0; parent != null && i < 8; i++,parent = TreeWalker.ControlViewWalker.GetParent(parent)) {
                var p = parent.Current;
                if ((uint)p.ProcessId != pid) break;
                if (hwnd == IntPtr.Zero && p.NativeWindowHandle != 0) hwnd = new IntPtr(p.NativeWindowHandle);
                if (p.ClassName == "CommandLineControl" || p.AutomationId == "local:AutoCompleteEdit_1") f.Command = true;
                if(f.Field.Length == 0 && f.Editable && p.ControlType == ControlType.ComboBox && p.LabeledBy != null)
                    f.Field=InputPolicy.FieldFromLabel(p.LabeledBy.Current.Name);
                if (p.ControlType == ControlType.List || p.ControlType == ControlType.DataGrid) listView = true;
                if (p.ControlType == ControlType.Window || p.ControlType == ControlType.Pane || p.ControlType == ControlType.Custom) {
                    string tag = InputPolicy.ContainerFromLabel(p.Name);
                    if (tag.Length != 0) f.Container = tag;
                }
            }
            if (hwnd == IntPtr.Zero || (expected != IntPtr.Zero && hwnd != expected)) return;
            if (!f.Editable) f.Identity = hwnd.ToInt64().ToString();
            f.Hwnd = hwnd;
            // List inline editing in Layer Manager is the layer name; the search
            // box is outside the list and must remain English.
            if (f.Container == "layer" && f.Editable && listView && f.Field.Length == 0) f.Field = "name";
            // A provider can take time to answer. Never publish an old virtual
            // field after a newer focus notification, even if it shares its HWND.
            f.Revision = generation;
            if (!disposed && generation == request && element.Current.HasKeyboardFocus) publish(f);
        }
        public void Dispose()
        {
            disposed = true; Interlocked.Increment(ref request); jobs.CompleteAdding();
            // Never wait for a stalled accessibility provider on AutoCAD's UI thread.
        }
    }
}
