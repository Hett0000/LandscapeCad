using System;
using System.Globalization;
using System.Text.RegularExpressions;
using Autodesk.AutoCAD.DatabaseServices;

namespace CadPlugins.LandscapeCad
{
    // Tianzheng stores the height and advance factors for Western characters
    // separately from STYLE.XScale. Keep the user's style and the raw strings intact.
    internal static class TangentLeaderText
    {
        internal const string Dimension = TangentTextStyles.Dimension;
        internal const string Label = TangentTextStyles.Label;
        static readonly Regex Runs = new Regex(
            @"(?<big>[\u2E80-\u9FFF\uF900-\uFAFF\uFF01-\uFF60]+)|[^\u2E80-\u9FFF\uF900-\uFAFF\uFF01-\uFF60]+");

        // Null keeps the ordinary leader formatter and the original index dimensions.
        internal static Func<string,string> Formatter(Transaction tx, ObjectId id)
        {
            var style = (TextStyleTableRecord)tx.GetObject(id, OpenMode.ForRead);
            // Converted T3 styles and manually narrowed fonts already have a width override.
            if (!style.Name.StartsWith("_TCH_", StringComparison.OrdinalIgnoreCase) ||
                style.Name.EndsWith("_T3", StringComparison.OrdinalIgnoreCase) ||
                Math.Abs(style.XScale - 1) > 1e-6 || string.IsNullOrEmpty(style.BigFontFileName))
                return null;

            double height = .85, advance = .6;
            using (var data = style.GetXDataForApplication("_TCH"))
            {
                var a = data?.AsArray();
                if (a != null && a.Length >= 3 && a[1].TypeCode == 1040 && a[2].TypeCode == 1040 &&
                    a[1].Value is double h && a[2].Value is double w && h >= .1 && h <= 4 && w >= .1 && w <= 4)
                {
                    height = h;
                    advance = w;
                }
                else if (!style.Name.Equals(Dimension, StringComparison.OrdinalIgnoreCase) &&
                         !style.Name.Equals(Label, StringComparison.OrdinalIgnoreCase))
                    return null;
            }
            string Factor(double n) => n.ToString("0.########", CultureInfo.InvariantCulture);
            var western = @"{\H" + Factor(height) + @"x;\W" + Factor(advance / height) + ";";
            // GBCBIG text in the reference drawing measures 3.574468 for a nominal 3.5.
            var chinese = string.Equals(System.IO.Path.GetFileNameWithoutExtension(style.BigFontFileName),
                "gbcbig", StringComparison.OrdinalIgnoreCase) ? @"{\H" + Factor(.96 / .94) + "x;" : "{";
            return raw => Runs.Replace(raw ?? "", m => (m.Groups["big"].Success ? chinese : western)
                + LeaderSymbols.Contents(m.Value) + "}");
        }
    }
}
