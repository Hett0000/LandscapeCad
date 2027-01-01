using System;
using System.IO;
using System.Linq;
using System.Xml.Linq;

namespace LandscapeCad.Compatibility
{
    // Embedded separately into the two assemblies so the slope module remains standalone.
    internal static class HostCatalog
    {
        private static readonly XElement Matrix = Load();

        private static XElement Load()
        {
            using (var stream = typeof(HostCatalog).Assembly.GetManifestResourceStream("LandscapeCad.Hosts.xml"))
                return XElement.Load(stream);
        }

        internal static string Year(Version version) =>
            (string)Matrix.Elements("AutoCAD").SingleOrDefault(e =>
                (string)e.Attribute("release") == version.ToString(2))?.Attribute("year");

        internal static string Tangent(int major, string hash) =>
            (string)Matrix.Elements("Tangent").SingleOrDefault(e =>
                (int)e.Attribute("major") == major &&
                string.Equals((string)e.Attribute("sha256"),hash,StringComparison.OrdinalIgnoreCase))?.Attribute("name");

        internal static string ProfileKey(Version version) =>
            @"Software\LandscapeCad\AutoCAD" + (Year(version) ?? "R"+version.ToString(2)) + @"\Profiles\";

        internal static bool SvgCandidate(Version version) => Year(version)!=null;

        internal static string StyleRoot(Version version,string roaming) =>
            Year(version)==null ? null :
            Path.Combine(roaming,"Autodesk","AutoCAD "+Year(version),"R"+version.ToString(2));

        internal static double? Scale(double factor,double mmPerUnit)
        {
            double denominator=factor * (mmPerUnit>0 ? mmPerUnit : 1);
            return denominator>0 && !double.IsInfinity(denominator) ? (double?)denominator : null;
        }
    }
}
