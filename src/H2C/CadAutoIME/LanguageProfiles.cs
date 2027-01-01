using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace CadAutoIME
{
    internal static class LanguageProfiles
    {
        internal static readonly Guid KeyboardCategory = new Guid("34745c63-b2f0-4784-8b67-5e12c8701a31");
        internal static bool IsChinese(ushort language) { return (language & 0x03ff) == 4; }
        internal static bool Eligible(TfProfile p)
        {
            return IsChinese(p.Language) && (p.Flags & 2) != 0 &&
                ((p.Type == 1 && p.Category == KeyboardCategory) || (p.Type == 2 && p.Hkl != IntPtr.Zero));
        }
        internal static string Key(TfProfile p)
        {
            return p.Type.ToString(CultureInfo.InvariantCulture) + ":" + p.Language.ToString("X4",CultureInfo.InvariantCulture) + ":" +
                p.Clsid.ToString("D") + ":" + p.Profile.ToString("D") + ":" +
                (p.Type == 2 ? p.Hkl.ToInt64().ToString("X16",CultureInfo.InvariantCulture) : "0");
        }
        internal static TfProfile? Find(IList<TfProfile> profiles,string key)
        {
            if(string.IsNullOrEmpty(key)) return null;
            foreach(var p in profiles) if(Eligible(p) && Key(p) == key) return p;
            return null;
        }
        internal static TfProfile? Select(IList<TfProfile> profiles,TfProfile? current,string saved,TfProfile? systemDefault)
        {
            TfProfile? p = current.HasValue ? Find(profiles,Key(current.Value)) : null;
            if(p.HasValue) return p;
            p = Find(profiles,saved);
            if(p.HasValue) return p;
            p = systemDefault.HasValue ? Find(profiles,Key(systemDefault.Value)) : null;
            if(p.HasValue) return p;
            foreach(var candidate in profiles) if(Eligible(candidate)) return candidate;
            return null;
        }
    }

    internal sealed class ProfilePreference
    {
        readonly string path;
        string saved;
        internal ProfilePreference(string filePath)
        {
            path=filePath;
            try { if(File.Exists(path)) { string value=File.ReadAllText(path,Encoding.UTF8).Trim(); if(value.Length<=180) saved=value; } }
            catch(IOException) {} catch(UnauthorizedAccessException) {}
        }
        internal string Value {get {return saved;}}
        // Save outside the input-switch hot path on orderly disable/shutdown.
        internal void Save(string value)
        {
            if(string.IsNullOrEmpty(value) || value == saved) return;
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
            try {
                File.WriteAllText(temp,value,Encoding.UTF8);
                if(File.Exists(path)) File.Replace(temp,path,null); else File.Move(temp,path);
                saved=value;
            } finally {if(File.Exists(temp)) File.Delete(temp);}
        }
    }
}
