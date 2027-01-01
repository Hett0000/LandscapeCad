using System;
using System.IO;
using CadAutoIME;

class BackendSmoke
{
    // Operates only on this disposable process's own STA thread; no GUI input.
    [STAThread]
    static int Main(string[] args)
    {
        if(args.Length!=1) return 2;
        IntPtr initial=Native.GetKeyboardLayout(0);
        try {
            using(var backend=new InputSwitcher(Path.Combine(args[0],"test-profile.ini"))) {
                Console.WriteLine("Scope=isolated STA process, not AutoCAD or physical keystrokes");
                Console.WriteLine("Ready="+backend.Ready+" Error="+backend.Error);
                if(!backend.Ready) return 3;
                bool chinese=backend.Apply(InputMode.Chinese,IntPtr.Zero) && backend.Matches(InputMode.Chinese,IntPtr.Zero);
                Console.WriteLine("ChineseLanguageConfirmed="+chinese);
                bool preservesMode=false;
                ITfThreadMgr manager;
                if(chinese && Native.TF_GetThreadMgr(out manager)==0 && manager!=null) {
                    uint client; manager.Activate(out client);
                    try {
                        Guid id=new Guid("ccf05dd8-4a87-11d7-a6e2-00065b84435c");
                        ITfCompartment conversion;
                        ((ITfCompartmentMgr)manager).GetCompartment(ref id,out conversion);
                        try {
                            object initialMode;conversion.GetValue(out initialMode);
                            // TEST ONLY: emulate an IME currently in English mode.
                            object englishMode=(initialMode is int ? (int)initialMode : 0)&~1;
                            int set=conversion.SetValue(client,ref englishMode);
                            object before;conversion.GetValue(out before);
                            backend.Apply(InputMode.Chinese,IntPtr.Zero);
                            object after;conversion.GetValue(out after);
                            preservesMode=set==0 && before is int && after is int && ((int)before&1)==0 && (int)before==(int)after;
                            if(initialMode is int) conversion.SetValue(client,ref initialMode);
                        } finally {System.Runtime.InteropServices.Marshal.ReleaseComObject(conversion);}
                    } finally {manager.Deactivate();System.Runtime.InteropServices.Marshal.ReleaseComObject(manager);}
                }
                Console.WriteLine("ExistingImeEnglishModePreserved="+preservesMode);
                bool english=backend.Apply(InputMode.English,IntPtr.Zero) && backend.Matches(InputMode.English,IntPtr.Zero);
                Console.WriteLine("EnglishLanguageConfirmed="+english);
                Console.WriteLine("Error="+backend.Error);
                return chinese && english && preservesMode ? 0 : 4;
            }
        } catch(Exception ex) {Console.WriteLine(ex);return 1;}
        finally {Native.ActivateKeyboardLayout(initial,0);}
    }
}
