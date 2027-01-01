using System;
using System.Text;
using System.Runtime.InteropServices;

namespace CadAutoIME
{
    internal static class Native
    {
        internal delegate void WinEventProc(IntPtr hook, uint ev, IntPtr hwnd, int obj, int child, uint tid, uint time);
        [DllImport("user32.dll")] internal static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr module, WinEventProc cb, uint pid, uint tid, uint flags);
        [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool UnhookWinEvent(IntPtr hook);
        [DllImport("user32.dll")] internal static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] internal static extern IntPtr GetFocus();
        [DllImport("user32.dll")] internal static extern short GetKeyState(int key);
        [DllImport("user32.dll")] internal static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
        [DllImport("kernel32.dll")] internal static extern uint GetCurrentThreadId();
        [DllImport("user32.dll")] internal static extern IntPtr GetParent(IntPtr hwnd);
        [DllImport("user32.dll")] internal static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);
        [DllImport("user32.dll")] internal static extern IntPtr GetWindow(IntPtr hwnd, uint command);
        [DllImport("user32.dll")] internal static extern int GetDlgCtrlID(IntPtr hwnd);
        [DllImport("user32.dll",EntryPoint="GetWindowLongW")] internal static extern int GetWindowStyle(IntPtr hwnd,int index);
        [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern int GetClassName(IntPtr hwnd, StringBuilder b, int n);
        [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern int GetWindowText(IntPtr hwnd, StringBuilder b, int n);
        [DllImport("user32.dll")] internal static extern IntPtr GetKeyboardLayout(uint thread);
        [DllImport("user32.dll")] internal static extern int GetKeyboardLayoutList(int size, [Out] IntPtr[] layouts);
        [DllImport("user32.dll")] internal static extern IntPtr ActivateKeyboardLayout(IntPtr layout, uint flags);
        [DllImport("imm32.dll")] internal static extern IntPtr ImmGetContext(IntPtr hwnd);
        [DllImport("imm32.dll")] internal static extern bool ImmReleaseContext(IntPtr hwnd, IntPtr imc);
        [DllImport("imm32.dll")] internal static extern bool ImmIsIME(IntPtr layout);
        [DllImport("imm32.dll", CharSet=CharSet.Unicode)] internal static extern int ImmGetCompositionStringW(IntPtr imc, uint index, IntPtr buffer, uint length);
        [DllImport("msctf.dll")] internal static extern int TF_GetThreadMgr([MarshalAs(UnmanagedType.Interface)] out ITfThreadMgr manager);
        [DllImport("msctf.dll")] internal static extern int TF_CreateThreadMgr([MarshalAs(UnmanagedType.Interface)] out ITfThreadMgr manager);
        internal static string Class(IntPtr w) { var b = new StringBuilder(256); GetClassName(w,b,b.Capacity); return b.ToString(); }
        // Read only static labels / known container titles. Never call on an Edit.
        internal static string Label(IntPtr w) { var b = new StringBuilder(128); GetWindowText(w,b,b.Capacity); return b.ToString(); }
        internal static uint Pid(IntPtr w) { uint p; GetWindowThreadProcessId(w,out p); return p; }
        internal static bool Candidate(string c) { return c == "IME" || c == "MSCTFIME UI" || c == "Microsoft.IME.UIManager.CandidateWindow.Host" || c == "MSCandUIWindow_Candidate"; }
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct TfProfile
    {
        public uint Type; public ushort Language;
        public Guid Clsid, Profile, Category;
        public IntPtr Substitute;
        public uint Caps;
        public IntPtr Hkl;
        public uint Flags;
    }

    // Vtable order from Windows SDK msctf.idl; do not reorder alphabetically.
    [ComImport, Guid("71c6e74c-0f28-11d8-a82a-00065b84435c"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface ITfInputProcessorProfileMgr
    {
        [PreserveSig] int ActivateProfile(uint type, ushort lang, ref Guid clsid, ref Guid profile, IntPtr hkl, uint flags);
        [PreserveSig] int DeactivateProfile(uint type, ushort lang, ref Guid clsid, ref Guid profile, IntPtr hkl, uint flags);
        [PreserveSig] int GetProfile(uint type, ushort lang, ref Guid clsid, ref Guid profile, IntPtr hkl, out TfProfile result);
        [PreserveSig] int EnumProfiles(ushort lang, out IEnumTfInputProcessorProfiles result);
        [PreserveSig] int ReleaseInputProcessor(ref Guid clsid, uint flags);
        [PreserveSig] int RegisterProfile(ref Guid clsid, ushort lang, ref Guid profile, IntPtr desc, uint descLength, IntPtr icon, uint iconLength, uint index, IntPtr substitute, uint layout, [MarshalAs(UnmanagedType.Bool)] bool enabled, uint flags);
        [PreserveSig] int UnregisterProfile(ref Guid clsid, ushort lang, ref Guid profile, uint flags);
        [PreserveSig] int GetActiveProfile(ref Guid category, out TfProfile result);
    }
    [ComImport, Guid("71c6e74d-0f28-11d8-a82a-00065b84435c"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IEnumTfInputProcessorProfiles
    {
        [PreserveSig] int Clone(out IEnumTfInputProcessorProfiles other);
        [PreserveSig] int Next(uint count, out TfProfile profile, out uint fetched);
        [PreserveSig] int Reset();
        [PreserveSig] int Skip(uint count);
    }
    [ComImport, Guid("1f02b6c5-7842-4ee6-8a0b-9a24183a95ca"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface ITfInputProcessorProfiles
    {
        [PreserveSig] int Register(ref Guid clsid);
        [PreserveSig] int Unregister(ref Guid clsid);
        [PreserveSig] int AddLanguageProfile(ref Guid clsid, ushort lang, ref Guid profile, IntPtr desc, uint len, IntPtr icon, uint iconLen, uint index);
        [PreserveSig] int RemoveLanguageProfile(ref Guid clsid, ushort lang, ref Guid profile);
        [PreserveSig] int EnumInputProcessorInfo(out IntPtr enumerator);
        [PreserveSig] int GetDefaultLanguageProfile(ushort lang, ref Guid category, out Guid clsid, out Guid profile);
        [PreserveSig] int SetDefaultLanguageProfile(ushort lang, ref Guid clsid, ref Guid profile);
        [PreserveSig] int ActivateLanguageProfile(ref Guid clsid, ushort lang, ref Guid profile);
        [PreserveSig] int GetActiveLanguageProfile(ref Guid clsid, out ushort lang, out Guid profile);
        [PreserveSig] int GetLanguageProfileDescription(ref Guid clsid, ushort lang, ref Guid profile, out IntPtr description);
        [PreserveSig] int GetCurrentLanguage(out ushort lang);
        [PreserveSig] int ChangeCurrentLanguage(ushort lang);
    }
    [ComImport, Guid("aa80e801-2021-11d2-93e0-0060b067b86e"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface ITfThreadMgr
    {
        [PreserveSig] int Activate(out uint clientId);
        [PreserveSig] int Deactivate();
        [PreserveSig] int CreateDocumentMgr(out IntPtr doc);
        [PreserveSig] int EnumDocumentMgrs(out IntPtr docs);
        [PreserveSig] int GetFocus(out ITfDocumentMgr doc);
    }
    [ComImport, Guid("aa80e7f4-2021-11d2-93e0-0060b067b86e"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface ITfDocumentMgr
    {
        [PreserveSig] int CreateContext(uint owner, uint flags, IntPtr unknown, out IntPtr context, out uint cookie);
        [PreserveSig] int Push(IntPtr context);
        [PreserveSig] int Pop(uint flags);
        [PreserveSig] int GetTop([MarshalAs(UnmanagedType.IUnknown)] out object context);
    }
    [ComImport, Guid("D40C8AAE-AC92-4FC7-9A11-0EE0E23AA39B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface ITfContextComposition
    {
        [PreserveSig] int StartComposition(uint cookie, IntPtr range, IntPtr sink, out IntPtr composition);
        [PreserveSig] int EnumCompositions(out IEnumITfCompositionView compositions);
    }
    [ComImport, Guid("5EFD22BA-7838-46CB-88E2-CADB14124F8F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IEnumITfCompositionView
    {
        [PreserveSig] int Clone(out IEnumITfCompositionView clone);
        [PreserveSig] int Next(uint count, out IntPtr view, out uint fetched);
        [PreserveSig] int Reset();
        [PreserveSig] int Skip(uint count);
    }
    [ComImport, Guid("7dcf57ac-18ad-438b-824d-979bffb74b7c"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface ITfCompartmentMgr
    {
        [PreserveSig] int GetCompartment(ref Guid id, out ITfCompartment compartment);
        [PreserveSig] int ClearCompartment(uint client, ref Guid id);
        [PreserveSig] int EnumCompartments(out IntPtr enumerator);
    }
    [ComImport, Guid("bb08f7a9-607a-4384-8623-056892b64371"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface ITfCompartment
    {
        [PreserveSig] int SetValue(uint client, [In, MarshalAs(UnmanagedType.Struct)] ref object value);
        [PreserveSig] int GetValue([MarshalAs(UnmanagedType.Struct)] out object value);
    }

    [ComImport, Guid("4ea48a35-60ae-446f-8fd6-e6a8d82459f7"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface ITfSource
    {
        [PreserveSig] int AdviseSink(ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] object sink, out uint cookie);
        [PreserveSig] int UnadviseSink(uint cookie);
    }
    [ComVisible(true), Guid("743abd5f-f26d-48df-8cc5-238492419b64"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface ICompartmentSink
    {
        [PreserveSig] int OnChange(ref Guid id);
    }
    [ComVisible(true), Guid("71c6e74e-0f28-11d8-a82a-00065b84435c"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IProfileSink
    {
        [PreserveSig] int OnActivated(uint type, ushort language, ref Guid clsid, ref Guid category, ref Guid profile, IntPtr hkl, uint flags);
    }
    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    public sealed class ImeChangeSink : ICompartmentSink, IProfileSink
    {
        internal Action Changed = null;
        public int OnChange(ref Guid id) { try { if (Changed != null) Changed(); } catch {} return 0; }
        public int OnActivated(uint type, ushort language, ref Guid clsid, ref Guid category, ref Guid profile, IntPtr hkl, uint flags)
        { try { if ((flags & 1) != 0 && Changed != null) Changed(); } catch {} return 0; }
    }
}
