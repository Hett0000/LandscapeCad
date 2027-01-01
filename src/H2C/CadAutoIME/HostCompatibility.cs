namespace CadAutoIME
{
    internal static class HostCompatibility
    {
#if ACAD2020
        internal const string Band = "2020";
        internal const string Framework = ".NETFramework,Version=v4.8";
        internal static bool Supports(int major,int minor) { return major == 23 && minor == 1; }
#elif ACAD2021_2024
        internal const string Band = "2021-2024";
        internal const string Framework = ".NETFramework,Version=v4.8";
        internal static bool Supports(int major,int minor) { return major == 24 && minor >= 0 && minor <= 3; }
#elif ACAD2025_2026
        internal const string Band = "2025-2026";
        internal const string Framework = ".NETCoreApp,Version=v8.0";
        internal static bool Supports(int major,int minor) { return major == 25 && minor >= 0 && minor <= 1; }
#elif ACAD2027
        internal const string Band = "2027";
        internal const string Framework = ".NETCoreApp,Version=v10.0";
        internal static bool Supports(int major,int minor) { return major == 26 && minor == 0; }
#else
#error Select an explicit AutoCAD target band before building.
#endif
    }
}
