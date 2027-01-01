using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;

namespace CadAutoIME
{
    internal sealed class InputSwitcher : IDisposable
    {
        static Guid keyboardCategory = LanguageProfiles.KeyboardCategory;
        object profilesObject;
        ITfInputProcessorProfileMgr profiles;
        ITfInputProcessorProfiles languages;
        ITfThreadMgr threadManager;
        bool activated, switching;
        TfProfile chinese;
        readonly List<TfProfile> choices = new List<TfProfile>();
        ProfilePreference preference;
        IntPtr english;
        readonly ImeChangeSink sink = new ImeChangeSink();
        ITfSource profileSource;
        uint profileCookie;
        bool subscribed;
        Action changed;
        public Action Changed { set { changed=value; } }
        public string Error { get; private set; }
        public bool Ready { get; private set; }

        public InputSwitcher() : this(Path.Combine(Settings.DirectoryPath,"chinese-profile.ini")) {}
        internal InputSwitcher(string preferencePath)
        {
            try {
                profilesObject = Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("33c53a50-f456-4884-b049-85fd643ecfed")));
                profiles = (ITfInputProcessorProfileMgr)profilesObject;
                languages = (ITfInputProcessorProfiles)profilesObject;
                preference = new ProfilePreference(preferencePath);
                IEnumTfInputProcessorProfiles e;
                if (profiles.EnumProfiles(0,out e) == 0 && e != null) {
                    try {
                        TfProfile p; uint count;
                        while(e.Next(1,out p,out count) == 0 && count == 1)
                            if(LanguageProfiles.Eligible(p)) choices.Add(p);
                    } finally {Marshal.ReleaseComObject(e);}
                }
                int n=Native.GetKeyboardLayoutList(0,null);
                var layouts=new IntPtr[n]; Native.GetKeyboardLayoutList(n,layouts);
                foreach(IntPtr h in layouts) {
                    if((h.ToInt64() & 0xffffffffL) == 0x04090409L) english=h;
                    // Legacy IMM32 IMEs may only expose their keyboard layout.
                    ushort language=unchecked((ushort)h.ToInt64());
                    if(LanguageProfiles.IsChinese(language) && Native.ImmIsIME(h)) {
                        var legacy=new TfProfile {Type=2,Language=language,Hkl=h,Flags=2,Category=keyboardCategory};
                        if(!LanguageProfiles.Find(choices,LanguageProfiles.Key(legacy)).HasValue) choices.Add(legacy);
                    }
                }
                TfProfile active;
                TfProfile? current=CurrentIsChinese() && profiles.GetActiveProfile(ref keyboardCategory,out active) == 0 ? (TfProfile?)active : null;
                if(!current.HasValue && CurrentIsChinese()) current=LegacyCurrent();
                TfProfile? defaultProfile=null;
                foreach(var p in choices) {
                    if(p.Type != 1) continue;
                    Guid cls,pro;
                    if(languages.GetDefaultLanguageProfile(p.Language,ref keyboardCategory,out cls,out pro) == 0 && cls == p.Clsid && pro == p.Profile) {defaultProfile=p;break;}
                }
                var selected=LanguageProfiles.Select(choices,current,preference.Value,defaultProfile);
                if(!selected.HasValue || english == IntPtr.Zero) {
                    Error="未找到已启用的中文输入法或英语(美国)键盘；请配置后执行 IMEON。";
                    return;
                }
                chinese=selected.Value;
                if(Native.TF_GetThreadMgr(out threadManager) != 0 || threadManager == null)
                    Marshal.ThrowExceptionForHR(Native.TF_CreateThreadMgr(out threadManager));
                uint client;
                Marshal.ThrowExceptionForHR(threadManager.Activate(out client)); activated=true;
                sink.Changed=delegate {
                    if(changed != null) changed();
                };
                profileSource=profilesObject as ITfSource;
                Guid iid=typeof(IProfileSink).GUID;
                if(profileSource != null) subscribed=profileSource.AdviseSink(ref iid,sink,out profileCookie) == 0;
                Ready=true;
            } catch(Exception ex) {Error="输入法初始化失败 " + ex.GetType().Name + " (0x" + ex.HResult.ToString("X8") + ")";}
        }

        bool CurrentIsChinese()
        {
            IntPtr h=Native.GetKeyboardLayout(0);
            if(h != IntPtr.Zero) return LanguageProfiles.IsChinese(unchecked((ushort)h.ToInt64()));
            ushort language;
            return languages.GetCurrentLanguage(out language) == 0 && LanguageProfiles.IsChinese(language);
        }
        TfProfile? LegacyCurrent()
        {
            IntPtr h=Native.GetKeyboardLayout(0);
            foreach(var p in choices) if(p.Type == 2 && p.Hkl == h) return p;
            return null;
        }
        void RememberCurrentChinese()
        {
            if(!CurrentIsChinese()) return;
            TfProfile active;
            var found=profiles.GetActiveProfile(ref keyboardCategory,out active) == 0
                ? LanguageProfiles.Find(choices,LanguageProfiles.Key(active)) : null;
            if(!found.HasValue) found=LegacyCurrent();
            if(found.HasValue) chinese=found.Value;
        }
        public void ObserveCurrentLanguage() {if(!switching) RememberCurrentChinese();}

        public bool Matches(InputMode mode,IntPtr hwnd)
        {
            if(!Ready) return false;
            // A Chinese IME in its own English mode still matches Chinese language.
            // Do not inspect or write conversion/open/close/punctuation/shape.
            return mode == InputMode.Chinese ? CurrentIsChinese() : Native.GetKeyboardLayout(0) == english;
        }

        public bool IsComposing(IntPtr hwnd)
        {
            IntPtr imc=Native.ImmGetContext(hwnd);
            if(imc != IntPtr.Zero) {
                try {if(Native.ImmGetCompositionStringW(imc,8,IntPtr.Zero,0) > 0) return true;}
                finally {Native.ImmReleaseContext(hwnd,imc);}
            }
            ITfDocumentMgr doc=null; object context=null; IEnumITfCompositionView e=null;
            try {
                if(threadManager != null && threadManager.GetFocus(out doc) == 0 && doc != null && doc.GetTop(out context) == 0 && context != null) {
                    var compositions=context as ITfContextComposition;
                    if(compositions != null && compositions.EnumCompositions(out e) == 0 && e != null) {
                        IntPtr view; uint fetched;
                        int hr=e.Next(1,out view,out fetched);
                        if(view != IntPtr.Zero) Marshal.Release(view);
                        if(hr == 0 && fetched > 0) return true;
                    }
                }
            } finally {
                if(e != null) Marshal.ReleaseComObject(e);
                if(context != null) Marshal.ReleaseComObject(context);
                if(doc != null) Marshal.ReleaseComObject(doc);
            }
            return false;
        }

        public bool Apply(InputMode mode,IntPtr hwnd)
        {
            if(!Ready) return false;
            RememberCurrentChinese();
            if(Matches(mode,hwnd)) {Error=null;return true;}
            if(IsComposing(hwnd)) return false;
            TfProfile target=chinese;
            ushort language=mode == InputMode.Chinese ? target.Language : (ushort)0x0409;
            int hr=0;
            switching=true;
            try {
                ushort current;
                if(languages.GetCurrentLanguage(out current) != 0 || current != language) {
                    hr=languages.ChangeCurrentLanguage(language);
                    if(hr != 0) {Error="ChangeCurrentLanguage 0x"+hr.ToString("X8");return false;}
                }
                Guid cls=mode == InputMode.Chinese ? target.Clsid : Guid.Empty;
                Guid pro=mode == InputMode.Chinese ? target.Profile : Guid.Empty;
                uint type=mode == InputMode.Chinese ? target.Type : 2u;
                IntPtr hkl=mode == InputMode.Chinese ? (type == 2 ? target.Hkl : IntPtr.Zero) : english;
                hr=profiles.ActivateProfile(type,language,ref cls,ref pro,hkl,0);
                if(type == 2 && Native.GetKeyboardLayout(0) != hkl) Native.ActivateKeyboardLayout(hkl,0);
            } finally {switching=false;}
            bool ok=Matches(mode,hwnd);
            if(ok) RememberCurrentChinese();
            Error=ok ? null : "目标语言尚未确认 (0x"+hr.ToString("X8")+")";
            return ok;
        }

        public string Describe(IntPtr hwnd)
        {
            if(!Ready) return Error;
            if(Matches(InputMode.English,hwnd)) return "英语(美国)";
            if(Matches(InputMode.Chinese,hwnd)) return "中文输入语言（保留输入法自身中英文模式）";
            return "其他输入语言";
        }

        public void Dispose()
        {
            if(Ready) {try {RememberCurrentChinese();} catch(COMException) {}}
            Ready=false; changed=null; sink.Changed=null;
            if(subscribed) {try {profileSource.UnadviseSink(profileCookie);} catch {} subscribed=false;}
            if(preference != null && chinese.Language != 0) {
                try {preference.Save(LanguageProfiles.Key(chinese));} catch(IOException) {} catch(UnauthorizedAccessException) {}
            }
            if(threadManager != null) {
                try {if(activated) threadManager.Deactivate();}
                catch(COMException) {}
                finally {Marshal.ReleaseComObject(threadManager);threadManager=null;activated=false;}
            }
            if(profilesObject != null) {Marshal.ReleaseComObject(profilesObject);profilesObject=null;profiles=null;languages=null;profileSource=null;}
        }
    }
}
