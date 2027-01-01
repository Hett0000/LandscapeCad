using System;
using System.IO;
using System.Xml.Linq;

namespace H2Slope
{
    internal static class SettingsMemory
    {
        internal static string PathForUser
        {
            get
            {
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "H2Slope", "settings.xml");
            }
        }

        internal static Settings Load(string path)
        {
            try
            {
                var root = XElement.Load(path);
                if (root.Name != "H2SlopeSettings" || (string)root.Attribute("version") != "1")
                    return null;

                var settings = new Settings
                {
                    ModelM = (double)root.Element("ModelM"),
                    ElevationM = (double)root.Element("ElevationM"),
                    RelativeZero = (double?)root.Element("RelativeZero"),
                    Scale = (double)root.Element("Scale"),
                    PaperMm = (double)root.Element("PaperMm"),
                    WidthFactor = (double)root.Element("WidthFactor"),
                    Layer = (string)root.Element("Layer"),
                    ArrowStyle = (int)root.Element("ArrowStyle"),
                    ArrowMm = (double)root.Element("ArrowMm"),
                    Gap = (double)root.Element("Gap"),
                    Decimals = (int)root.Element("Decimals"),
                    ShowDistance = (bool)root.Element("ShowDistance"),
                    ShowLengthUnit = (bool?)root.Element("ShowLengthUnit") ?? true,
                    TextStyle = (string)root.Element("TextStyle") ?? "",
                    DatumMode = (int)root.Element("DatumMode")
                };
                return settings.IsValid && settings.DatumMode >= 0 && settings.DatumMode <= 2 ? settings : null;
            }
            catch (Exception ex)
            {
                if (ex is IOException || ex is UnauthorizedAccessException || ex is System.Xml.XmlException ||
                    ex is FormatException || ex is OverflowException || ex is ArgumentNullException)
                    return null;
                throw;
            }
        }

        internal static void Save(string path, Settings settings)
        {
            var xml = new XElement("H2SlopeSettings", new XAttribute("version", 1),
                new XElement("ModelM", settings.ModelM),
                new XElement("ElevationM", settings.ElevationM),
                settings.RelativeZero.HasValue ? new XElement("RelativeZero", settings.RelativeZero.Value) : null,
                new XElement("Scale", settings.Scale),
                new XElement("PaperMm", settings.PaperMm),
                new XElement("WidthFactor", settings.WidthFactor),
                new XElement("Layer", settings.Layer),
                new XElement("ArrowStyle", settings.ArrowStyle),
                new XElement("ArrowMm", settings.ArrowMm),
                new XElement("Gap", settings.Gap),
                new XElement("Decimals", settings.Decimals),
                new XElement("ShowDistance", settings.ShowDistance),
                new XElement("ShowLengthUnit", settings.ShowLengthUnit),
                new XElement("TextStyle", settings.TextStyle),
                new XElement("DatumMode", settings.DatumMode));

            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                xml.Save(temporary);
                if (File.Exists(path))
                    File.Replace(temporary, path, null);
                else
                    File.Move(temporary, path);
            }
            finally
            {
                if (File.Exists(temporary))
                    File.Delete(temporary);
            }
        }
    }
}
