using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq.Expressions;
using System.Reflection;
using System.Windows.Forms;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.EditorInput;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Core.Application;

namespace CadAutoIME
{
    internal sealed class EventBindings : IDisposable
    {
        readonly List<Action> remove = new List<Action>();
        readonly Action<Action> guard;
        internal EventBindings(Action<Action> protect) { guard = protect; }
        internal void Add(object target, Type type, string name, Action<object,object> callback)
        {
            Action<object,object> original = callback;
            callback = delegate(object s,object e) { guard(delegate { original(s,e); }); };
            EventInfo ev = type.GetEvent(name);
            if(ev == null) throw new MissingMemberException(type.FullName,name);
            var signature = ev.EventHandlerType.GetMethod("Invoke").GetParameters();
            var sender = Expression.Parameter(signature[0].ParameterType,"s");
            var args = Expression.Parameter(signature[1].ParameterType,"e");
            var body = Expression.Call(Expression.Constant(callback),typeof(Action<object,object>).GetMethod("Invoke"),Expression.Convert(sender,typeof(object)),Expression.Convert(args,typeof(object)));
            Delegate d = Expression.Lambda(ev.EventHandlerType,body,sender,args).Compile();
            ev.AddEventHandler(target,d);
            remove.Add(delegate { ev.RemoveEventHandler(target,d); });
        }
        public void Dispose() { for(int i=remove.Count-1;i>=0;i--) try {remove[i]();} catch {} remove.Clear(); }
    }

    internal sealed class Controller : IDisposable
    {
        readonly Settings settings;
        internal readonly Diagnostics Log = new Diagnostics();
        readonly Control dispatch = new Control();
        readonly Timer retry = new Timer();
        readonly Timer accessibilityDeadline = new Timer();
        readonly Stopwatch clock = Stopwatch.StartNew();
        readonly SwitchSession session = new SwitchSession();
        readonly uint pid = (uint)Process.GetCurrentProcess().Id;
        readonly uint thread = Native.GetCurrentThreadId();
        EventBindings appEvents, docEvents;
        Native.WinEventProc focusCallback, foregroundCallback;
        IntPtr focusHook, foregroundHook;
        InputSwitcher switcher;
        FocusObserver observer;
        Document document;
        FocusInfo focus;
        PromptKind prompt;
        bool chinesePrompt, applying, queued, disposed, enabled;
        bool preserveManual;
        string command = "";
        long epoch;
        int retryGeneration, lifetime;
        int focusRevision;
        public bool Enabled { get { return enabled; } }

        public Controller(Settings s)
        {
            settings = s;
            var handle = dispatch.Handle;
            retry.Tick += delegate { retry.Stop(); Guard(delegate { if (retryGeneration == session.Generation) Attempt(); }); };
            accessibilityDeadline.Interval = 40;
            accessibilityDeadline.Tick += delegate {
                accessibilityDeadline.Stop();
                Guard(delegate {
                    if(!enabled || focus == null || !focus.PendingAccessibility) return;
                    // Unknown/unresponsive accessibility providers get the native
                    // rule (English unless explicitly identified), never a hang.
                    focus.PendingAccessibility = false;
                    Log.Write("FOCUS","native-fallback"); Evaluate();
                });
            };
            if (settings.Error != null) Log.Error(settings.Error);
        }

        internal void Tell(string text)
        {
            var d = AcApp.DocumentManager.MdiActiveDocument;
            if (d != null) d.Editor.WriteMessage("\n[CAD AutoIME] " + text);
        }
        void Guard(Action action)
        {
            try { if(!disposed) action(); }
            catch (Exception ex) {
                session.Complete(); retry.Stop();
                Log.Error(ex.GetType().Name + " 0x" + ex.HResult.ToString("X8"));
            }
        }
        void Post(Action action)
        {
            if(disposed || dispatch.IsDisposed) return;
            try { dispatch.BeginInvoke((Action)delegate { Guard(action); }); } catch (InvalidOperationException) {}
        }
        void QueueEvaluate()
        {
            if(!enabled || queued) return;
            queued = true; int generation = lifetime;
            Post(delegate { queued = false; if(enabled && lifetime == generation) Evaluate(); });
        }

        public void Enable()
        {
            if(enabled) return;
            try {
                switcher = new InputSwitcher();
                if (!switcher.Ready) { string error = switcher.Error; switcher.Dispose(); switcher = null; Log.Error(error); Tell(error); return; }
                switcher.Changed = delegate {
                    if (applying || !enabled) return;
                    if (Native.GetCurrentThreadId() == thread) Guard(OnInputChanged); else Post(OnInputChanged);
                };
                enabled = true; lifetime++;
                appEvents = new EventBindings(Guard);
                appEvents.Add(AcApp.DocumentManager,typeof(DocumentCollection),"DocumentActivated",delegate { AttachDocument(); });
                appEvents.Add(AcApp.DocumentManager,typeof(DocumentCollection),"DocumentToBeDestroyed",delegate(object s,object e) {
                    if (((DocumentCollectionEventArgs)e).Document == document) { DetachDocument(); session.Reset(); retry.Stop(); }
                });
                appEvents.Add(null,typeof(AcApp),"SystemVariableChanged",delegate(object s,object e) {
                    var v = (SystemVariableChangedEventArgs)e;
                    if(v.Name == "TEXTEDITOR") { epoch++; Evaluate(); QueueEvaluate(); }
                });
                appEvents.Add(null,typeof(AcApp),"PreTranslateMessage",delegate(object s,object e) { OnMessage((PreTranslateMessageEventArgs)e); });
                appEvents.Add(null,typeof(AcApp),"EnterModal",delegate { QueueEvaluate(); });
                appEvents.Add(null,typeof(AcApp),"LeaveModal",delegate { epoch++; QueueEvaluate(); });
                int observingLifetime = lifetime;
                observer = new FocusObserver(pid,delegate(FocusInfo f) {
                    Post(delegate {
                        if(!enabled || lifetime != observingLifetime || f.Revision < focusRevision || Native.GetFocus() != f.Hwnd || !IsForeground()) return;
                        focusRevision = f.Revision;
                        accessibilityDeadline.Stop();
                        preserveManual = session.Manual && focus != null && focus.Hwnd == f.Hwnd && !focus.Identity.StartsWith("uia:",StringComparison.Ordinal);
                        var native = FocusInfo.NativeSnapshot(f.Hwnd);
                        // T20 reports its in-place Edit as UIA Pane. Preserve the
                        // captured native rule instead of downgrading it later.
                        f.MergeNative(native);
                        focus = f; Evaluate();
                    });
                });
                focusCallback = delegate(IntPtr h,uint ev,IntPtr w,int obj,int child,uint tid,uint time) {
                    Guard(delegate {
                        if(!enabled || Native.Candidate(Native.Class(w))) return;
                        ObserveFocus();
                    });
                };
                foregroundCallback = delegate(IntPtr h,uint ev,IntPtr w,int obj,int child,uint tid,uint time) {
                    Guard(delegate {
                        if(!enabled) return;
                        string c = Native.Class(w);
                        if(Native.Candidate(c) || c == "Shell_InputSwitchTopLevelWindow") { retry.Stop(); session.Override(); return; }
                        if(Native.Pid(w) != pid) {
                            retry.Stop();
                            // Third-party candidate windows need not use Microsoft
                            // window classes. Preserve an active composition scene.
                            if(focus != null && switcher.IsComposing(focus.Hwnd)) {session.Complete();return;}
                            session.Reset(); focus = null;
                        }
                        else ObserveFocus();
                    });
                };
                focusRevision = 0;
                focusHook = Native.SetWinEventHook(0x8005,0x8005,IntPtr.Zero,focusCallback,pid,0,0);
                foregroundHook = Native.SetWinEventHook(3,3,IntPtr.Zero,foregroundCallback,0,0,0);
                if (focusHook == IntPtr.Zero || foregroundHook == IntPtr.Zero) throw new InvalidOperationException("WinEventHook");
                AttachDocument(); ObserveFocus();
            } catch (Exception ex) {
                Disable(); Log.Error("启用失败 " + ex.GetType().Name + " 0x" + ex.HResult.ToString("X8")); Tell(Log.LastError);
            }
        }

        void AttachDocument()
        {
            DetachDocument();
            document = AcApp.DocumentManager.MdiActiveDocument;
            command = document == null ? "" : InputPolicy.NormalizeCommand(document.CommandInProgress);
            prompt = PromptKind.None; chinesePrompt = false; epoch++; session.Reset(); retry.Stop();
            if(document == null) return;
            docEvents = new EventBindings(Guard);
            docEvents.Add(document,typeof(Document),"CommandWillStart",delegate(object s,object e) {
                command = InputPolicy.NormalizeCommand(((CommandEventArgs)e).GlobalCommandName);
                prompt = PromptKind.None; chinesePrompt = false; epoch++; QueueEvaluate();
            });
            foreach (string name in new[]{"CommandEnded","CommandCancelled","CommandFailed"})
                docEvents.Add(document,typeof(Document),name,delegate {
                    command = InputPolicy.NormalizeCommand(document.CommandInProgress);
                    prompt = PromptKind.None; chinesePrompt = false; epoch++; QueueEvaluate();
                });
            Editor ed = document.Editor;
            docEvents.Add(ed,typeof(Editor),"PromptingForString",delegate(object s,object e) {
                var options = ((PromptStringOptionsEventArgs)e).Options;
                chinesePrompt = InputPolicy.IsChinesePrompt(command,options.Message);
                prompt = PromptKind.String; epoch++; Guard(Evaluate);
            });
            BindPrompt(ed,"Point",PromptKind.Point);
            BindPrompt(ed,"Corner",PromptKind.Point);
            BindPrompt(ed,"Distance",PromptKind.Numeric);
            BindPrompt(ed,"Angle",PromptKind.Numeric);
            BindPrompt(ed,"Double",PromptKind.Numeric);
            BindPrompt(ed,"Integer",PromptKind.Numeric);
            BindPrompt(ed,"Keyword",PromptKind.Keyword);
            BindPrompt(ed,"Entity",PromptKind.Selection);
            BindPrompt(ed,"NestedEntity",PromptKind.Selection);
            BindPrompt(ed,"Selection",PromptKind.Selection);
            foreach(string suffix in new[]{"String","Point","Corner","Distance","Angle","Double","Integer","Keyword","Entity","NestedEntity","Selection"})
                docEvents.Add(ed,typeof(Editor),"PromptedFor" + suffix,delegate { prompt = PromptKind.None; chinesePrompt = false; QueueEvaluate(); });
            docEvents.Add(ed,typeof(Editor),"EnteringQuiescentState",delegate {
                command = ""; prompt = PromptKind.None; chinesePrompt = false; QueueEvaluate();
            });
            QueueEvaluate();
        }
        void BindPrompt(Editor ed,string suffix,PromptKind kind)
        {
            docEvents.Add(ed,typeof(Editor),"PromptingFor" + suffix,delegate {
                prompt = kind; chinesePrompt = false; epoch++; Guard(Evaluate);
            });
        }
        void DetachDocument() { if(docEvents != null) {docEvents.Dispose(); docEvents = null;} document = null; }

        bool IsForeground()
        {
            IntPtr w = Native.GetForegroundWindow();
            if(Native.Candidate(Native.Class(w))) return false;
            return Native.Pid(w) == pid;
        }
        void ObserveFocus()
        {
            if(!enabled || !IsForeground()) return;
            IntPtr w = Native.GetFocus();
            if(w == IntPtr.Zero || Native.Candidate(Native.Class(w))) return;
            uint p;
            if(Native.GetWindowThreadProcessId(w,out p) != thread || p != pid) { retry.Stop(); return; }
            if(focus == null || focus.Hwnd != w) {
                retry.Stop(); session.Reset(); focus = FocusInfo.NativeSnapshot(w);
                if(focus.PendingAccessibility) { observer.Request(w); accessibilityDeadline.Stop(); accessibilityDeadline.Start(); }
            }
            Evaluate();
        }
        void Evaluate()
        {
            if(!enabled || applying || !IsForeground() || document == null) return;
            IntPtr w = Native.GetFocus();
            if(w == IntPtr.Zero || Native.Candidate(Native.Class(w))) return;
            uint p;
            if(Native.GetWindowThreadProcessId(w,out p) != thread || p != pid) return;
            if(focus == null || focus.Hwnd != w) {
                retry.Stop(); session.Reset();
                focus = FocusInfo.NativeSnapshot(w);
                if(focus.PendingAccessibility) { observer.Request(w); accessibilityDeadline.Stop(); accessibilityDeadline.Start(); }
            }
            // Give the background UIA lookup up to 40 ms before native fallback.
            if(focus.PendingAccessibility) return;
            bool text = false;
            try { text = Convert.ToInt32(AcApp.GetSystemVariable("TEXTEDITOR"),CultureInfo.InvariantCulture) != 0; } catch {}
            var c = new InputContext {
                Command = command, Prompt = prompt, ChineseStringPrompt = chinesePrompt,
                InPlaceEditor = text, DrawingFocus = focus.Drawing, CommandFocus = focus.Command,
                Editable = focus.Editable, Container = focus.Container, Field = focus.Field, Numeric = focus.Field == "numeric"
            };
            InputMode mode = InputPolicy.Classify(c);
            string key = epoch.ToString(CultureInfo.InvariantCulture) + ":" + focus.Identity + ":" + (text ? "1" : "0");
            if(session.Enter(key,mode,clock.ElapsedMilliseconds)) {
                retry.Stop();
                Log.Write("SCENE","mode=" + mode + " field=" + focus.Field + " container=" + focus.Container + " drawing=" + focus.Drawing + " commandline=" + focus.Command + " editor=" + text + " prompt=" + prompt);
                if(preserveManual) session.Override(); else Attempt();
            }
            preserveManual = false;
        }

        void Attempt()
        {
            if(!enabled || switcher == null || !session.Pending || focus == null) return;
            if(!IsForeground() || Native.GetFocus() != focus.Hwnd) { session.Complete(); return; }
            if(!session.CanAttempt(clock.ElapsedMilliseconds)) {
                session.Complete(); Log.Error("切换超时；已保留当前输入法，下一输入场景重试。"); return;
            }
            if(switcher.IsComposing(focus.Hwnd)) {
                session.Complete(); Log.Write("SKIP","composition-active"); return;
            }
            applying = true; bool ok;
            try { session.Attempted(); ok = switcher.Apply(session.Target,focus.Hwnd); }
            finally { applying = false; }
            if(ok) {
                session.Complete();
                Log.Write("CONFIRMED","mode=" + session.Target + " elapsedMs=" + (clock.ElapsedMilliseconds-session.Started) + " attempts=" + session.Attempts);
            } else if(session.CanAttempt(clock.ElapsedMilliseconds)) {
                retryGeneration = session.Generation; retry.Interval = session.Attempts == 1 ? 30 : 50; retry.Start();
            } else { session.Complete(); Log.Error(switcher.Error ?? "切换未确认"); }
        }
        void OnInputChanged()
        {
            if(!enabled || applying || session.Key == null || focus == null || !IsForeground()) return;
            switcher.ObserveCurrentLanguage();
            if(switcher.Matches(session.Target,focus.Hwnd)) {
                if(session.Pending) { session.Complete(); retry.Stop(); Log.Write("CONFIRMED","mode=" + session.Target + " elapsedMs=" + (clock.ElapsedMilliseconds-session.Started) + " asynchronous=1"); }
            } else {
                session.Override(); retry.Stop(); Log.Write("MANUAL","until-next-scene");
            }
        }
        void OnMessage(PreTranslateMessageEventArgs e)
        {
            if(!enabled) return;
            var m = e.Message;
            if(m.message == 0x100 || m.message == 0x104) {
                int key = m.wParam.ToInt32();
                if (key == 0x20 && (Native.GetKeyState(0x5b) < 0 || Native.GetKeyState(0x5c) < 0)) {
                    session.Override(); retry.Stop();
                } else if(session.Pending && session.Attempts > 0) {
                    // Never retry halfway through the user's first keystroke.
                    session.Complete(); retry.Stop(); Log.Write("SKIP","user-input-before-confirmation");
                }
            }
            if(m.message == 0x51) Guard(OnInputChanged);
            if(m.message == 0x7 || m.message == 0x10e) QueueEvaluate();
        }

        public void SetEnabled(bool value)
        {
            settings.Enabled = value;
            if(value) Enable(); else Disable();
            try {settings.Save();} catch(Exception ex) { Log.Error("开关未能保存: " + ex.GetType().Name); Tell(Log.LastError); }
            Tell(value ? (enabled ? "已开启；自动状态已保存。" : "自动切换未启动，请用 IMESTATUS 查看原因。") : "已关闭；当前输入法保持不变。" );
        }
        public void ToggleDebug()
        {
            Log.Enabled = !Log.Enabled;
            Log.Write("DEBUG","enabled=1");
            Tell(Log.Enabled ? "诊断已开启: " + Log.LogPath : "诊断已关闭。");
        }
        public string Status()
        {
            return "状态=" + (enabled ? "开启" : "关闭/暂停") + "; 保存开关=" + settings.Enabled +
                "\n目标: 中文输入语言（不限品牌、不强制中英文模式） / 英语(美国)\n当前=" + (switcher == null ? "未接管" : switcher.Describe(Native.GetFocus())) +
                "; 场景=" + (session.Key == null ? "无" : session.Target.ToString()) + "; 手动覆盖=" + session.Manual +
                "\n最近错误=" + (Log.LastError ?? "无") + "; 日志=" + (Log.Enabled ? Log.LogPath : "关闭");
        }
        public void Disable()
        {
            enabled = false; lifetime++; retry.Stop(); accessibilityDeadline.Stop(); session.Reset(); queued = false;
            if(focusHook != IntPtr.Zero) {Native.UnhookWinEvent(focusHook);focusHook=IntPtr.Zero;}
            if(foregroundHook != IntPtr.Zero) {Native.UnhookWinEvent(foregroundHook);foregroundHook=IntPtr.Zero;}
            if(observer != null) {observer.Dispose();observer=null;}
            if(appEvents != null) {appEvents.Dispose();appEvents=null;}
            DetachDocument();
            if(switcher != null) {switcher.Dispose();switcher=null;}
            focus = null;
        }
        public void Dispose() { Disable(); disposed=true; retry.Dispose(); accessibilityDeadline.Dispose(); dispatch.Dispose(); Log.Dispose(); }
    }
}
