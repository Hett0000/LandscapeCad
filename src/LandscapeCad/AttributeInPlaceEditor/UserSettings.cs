using Microsoft.Win32;
using CadPlugins.LandscapeCad;

namespace CadPlugins.AttributeInPlaceEditor
{
    internal static class UserSettings
    {
        // Import the stand-alone editor preference only for profiles with no saved switch.
        static readonly System.Lazy<bool> original=new System.Lazy<bool>(()=>{
            try{
                using(var key=Registry.CurrentUser.OpenSubKey(@"Software\CadPlugins\AttributeInPlaceEditor"))
                    return System.Convert.ToInt32(key?.GetValue("Enabled",1)??1)!=0;
            }catch(System.Exception){return true;}
        });
        internal static bool LegacyDefault()=>original.Value;
        internal static bool IsEnabled=>UserPreferences.Read().AttributeInPlace;

        internal static bool SetEnabled(bool enabled)
        {
            try{
                var preferences=UserPreferences.Read();
                preferences.AttributeInPlace=enabled;
                preferences.Save();
                return true;
            }catch(System.Exception ex){
                System.Diagnostics.Trace.WriteLine(ex.Message);
                return false;
            }
        }
    }
}