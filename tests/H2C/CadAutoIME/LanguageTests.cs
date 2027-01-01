using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using CadAutoIME;

class LanguageTests
{
    static int passed;
    static void Check(bool ok,string label) {if(!ok) throw new Exception("FAIL "+label);passed++;Console.WriteLine("PASS "+label);}
    static TfProfile Profile(string id,ushort language,uint flags)
    {
        return new TfProfile {Type=1,Language=language,Clsid=new Guid(id),Profile=Guid.NewGuid(),Category=LanguageProfiles.KeyboardCategory,Flags=flags};
    }
    static bool Same(TfProfile? result,TfProfile expected) {return result.HasValue && LanguageProfiles.Key(result.Value)==LanguageProfiles.Key(expected);}
    static int Main(string[] args)
    {
        try {
            foreach(ushort id in new ushort[]{0x0804,0x0404,0x0c04,0x1004,0x1404}) Check(LanguageProfiles.IsChinese(id),"Chinese language "+id.ToString("X4"));
            foreach(ushort id in new ushort[]{0x0409,0x0809,0x0411,0x0412,0}) Check(!LanguageProfiles.IsChinese(id),"exclude non-Chinese "+id.ToString("X4"));
            // Arbitrary vendor GUIDs: neither Microsoft nor Sogou is hardcoded.
            var a=Profile("11111111-1111-1111-1111-111111111111",0x0804,2);
            var b=Profile("22222222-2222-2222-2222-222222222222",0x0804,2);
            var traditional=Profile("33333333-3333-3333-3333-333333333333",0x0404,2);
            var disabled=Profile("44444444-4444-4444-4444-444444444444",0x0804,0);
            var foreign=Profile("55555555-5555-5555-5555-555555555555",0x0411,2);
            var speech=a;speech.Category=Guid.NewGuid();
            var legacy=new TfProfile {Type=2,Language=0x0804,Hkl=new IntPtr(0xe0200804L),Flags=2};
            Check(LanguageProfiles.Eligible(a),"arbitrary vendor A eligible");
            Check(LanguageProfiles.Eligible(b),"arbitrary vendor B eligible");
            Check(LanguageProfiles.Eligible(traditional),"traditional Chinese eligible");
            Check(!LanguageProfiles.Eligible(disabled),"disabled IME excluded");
            Check(!LanguageProfiles.Eligible(foreign),"Japanese IME excluded");
            Check(!LanguageProfiles.Eligible(speech),"non-keyboard text service excluded");
            Check(LanguageProfiles.Eligible(legacy),"legacy Chinese keyboard layout eligible");
            var emptyLegacy=legacy;emptyLegacy.Hkl=IntPtr.Zero;
            Check(!LanguageProfiles.Eligible(emptyLegacy),"empty legacy HKL excluded");
            var choices=new List<TfProfile>{disabled,foreign,speech,a,b,traditional,legacy};
            Check(Same(LanguageProfiles.Select(choices,b,LanguageProfiles.Key(a),a),b),"current user IME wins over saved and default");
            Check(Same(LanguageProfiles.Select(choices,null,LanguageProfiles.Key(b),a),b),"saved user IME wins over default");
            Check(Same(LanguageProfiles.Select(choices,null,"removed IME",b),b),"removed preference falls back to system default");
            Check(Same(LanguageProfiles.Select(choices,null,null,null),a),"fallback chooses an enabled keyboard IME");
            Check(Same(LanguageProfiles.Select(new List<TfProfile>{b},null,null,null),b),"third-party-only configuration needs no Microsoft IME");
            Check(!LanguageProfiles.Select(new List<TfProfile>{disabled,foreign,speech},null,null,null).HasValue,"missing Chinese input pauses selection");
            Check(Same(LanguageProfiles.Select(choices,traditional,null,a),traditional),"active traditional Chinese preserved");
            Check(Same(LanguageProfiles.Select(choices,legacy,null,a),legacy),"active legacy IME preserved");
            Check(Same(LanguageProfiles.Select(choices,disabled,LanguageProfiles.Key(b),a),b),"disabled active identity cannot override enabled preference");
            var changedLayout=b;changedLayout.Hkl=new IntPtr(123);
            Check(LanguageProfiles.Key(changedLayout)==LanguageProfiles.Key(b),"TSF identity does not depend on incidental HKL");
            var otherLanguage=b;otherLanguage.Language=0x0404;
            Check(LanguageProfiles.Key(otherLanguage)!=LanguageProfiles.Key(b),"different Chinese regions retain distinct identities");
            var oldCulture=System.Threading.Thread.CurrentThread.CurrentCulture;
            string key=LanguageProfiles.Key(b);
            try {System.Threading.Thread.CurrentThread.CurrentCulture=new CultureInfo("ar-SA");Check(key==LanguageProfiles.Key(b),"preference identity is culture independent");}
            finally {System.Threading.Thread.CurrentThread.CurrentCulture=oldCulture;}
            if(args.Length!=1) throw new Exception("Pass an isolated writable test directory.");
            string path=Path.Combine(args[0],"chinese-profile.ini");
            var pref=new ProfilePreference(path);
            Check(pref.Value==null,"missing preference starts empty");
            pref.Save(key);
            Check(new ProfilePreference(path).Value==key,"selected IME survives preference reload");
            pref.Save(LanguageProfiles.Key(a));
            Check(new ProfilePreference(path).Value==LanguageProfiles.Key(a),"new manual choice replaces old preference");
            pref.Save(null);
            Check(new ProfilePreference(path).Value==LanguageProfiles.Key(a),"empty preference does not erase selection");
            File.WriteAllText(path,new string('x',181));
            Check(new ProfilePreference(path).Value==null,"oversized preference ignored");
            Check(typeof(Native).GetMethod("ImmSetConversionStatus",BindingFlags.NonPublic|BindingFlags.Static)==null,"no native conversion-mode writer in backend interop");
            Check(typeof(Native).GetMethod("ImmSetOpenStatus",BindingFlags.NonPublic|BindingFlags.Static)==null,"no native IME-open writer in backend interop");
            bool hasCompartment=false;
            foreach(var field in typeof(InputSwitcher).GetFields(BindingFlags.NonPublic|BindingFlags.Instance)) if(field.FieldType==typeof(ITfCompartment)) hasCompartment=true;
            Check(!hasCompartment,"backend has no conversion compartment access");
            Console.WriteLine("TOTAL "+passed+" PASS");return 0;
        } catch(Exception ex) {Console.Error.WriteLine(ex);return 1;}
    }
}
