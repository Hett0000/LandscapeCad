using System;
using System.Linq;
using System.Globalization;

namespace CadPlugins.LandscapeCad
{
    // Column numbers include the serial number. Stored row values omit it.
    internal static class GroundColumns
    {
        internal const int Legend = 1, Name = 2, Latin = 3, Height = 4, Crown = 5, Density = 6,
            Area = 7, Unit = 8, Count = 9, Notes = 10;
        internal static readonly string[] Headers =
            { "序号", "图例", "名称", "拉丁名", "高度(cm)", "冠幅(cm)", "密度(株/㎡)", "面积(㎡)", "单位", "数量(株)", "备注" };
        internal static readonly int[] Widths = { 5, 9, 15, 21, 10, 10, 12, 10, 6, 10, 34 };
        private static readonly int[] OldManager = { 0, Name, Latin, Height, Crown, Density, Area, Count, Notes };
        private static readonly int[] OldArea = { 0, Legend, Name, Height, Crown, Area, Unit, Notes };

        private static T[] Expand<T>(T[] source, T[] defaults)
        {
            var result = (T[])defaults.Clone();
            if (source == null) return result;
            var map = source.Length == OldManager.Length ? OldManager : source.Length == OldArea.Length ? OldArea : null;
            for (int i = 0; i < Math.Min(source.Length, result.Length); i++)
                result[map == null ? i : map[i]] = source[i];
            return result;
        }

        internal static string[] Titles(ProjectSettings settings) => Expand(settings.GroundHeaders, Headers);
        internal static bool[] Visible(ProjectSettings settings)
        {
            var visible = Expand(settings.GroundColumns, Enumerable.Repeat(true, Headers.Length).ToArray());
            visible[Name] = true;
            return visible;
        }

        internal static bool Set(ProjectSettings settings, string[] headers, bool[] visible)
        {
            if (Titles(settings).SequenceEqual(headers) && Visible(settings).SequenceEqual(visible)) return false;
            settings.GroundHeaders = (string[])headers.Clone();
            settings.GroundColumns = (bool[])visible.Clone();
            return true;
        }

        internal static string[] Values(GroundPlant plant, double? area, int precision)
        {
            return new[] { plant.Fill ? plant.Pattern : "", plant.Name, plant.Latin, plant.Height, plant.Crown,
                plant.Density > 0 ? plant.Density.ToString("0.###") : "",
                area?.ToString("F" + precision, CultureInfo.CurrentCulture) ?? "", "m²",
                area.HasValue && plant.Density > 0 ? RegionGeometry.Plants(area.Value, plant.Density).ToString("0") : "",
                plant.Notes };
        }

        internal static string[] LengthValues(GroundPlant plant, double meters)
        {
            var values = Values(plant, null, 1);
            values[Area - 1] = meters.ToString("F1", CultureInfo.CurrentCulture);
            values[Unit - 1] = "m";
            values[Density - 1] = "";
            return values;
        }

        internal static void Apply(PointScheduleData data, ProjectSettings settings)
        {
            if (!data.GroundSchedule) return;
            // Preserve per-table custom titles in old drawings until shared settings have been saved.
            data.Headers = settings.GroundHeaders == null && data.Headers != null
                ? Expand(data.Headers, Headers) : Titles(settings);
            data.VisibleColumns = settings.GroundColumns == null && data.VisibleColumns != null
                ? Expand(data.VisibleColumns, Visible(settings)) : Visible(settings);
            data.VisibleColumns[Name] = true;
            foreach (var row in data.Rows)
            {
                if (row.Values.Length != OldArea.Length - 1) continue;
                double? area = double.TryParse(row.At(4), out var number) ? (double?)number : null;
                var expanded = Values(row.Ground ?? new GroundPlant(), area, settings.GroundAreaPrecision);
                var changes = row.Overrides == null ? null : new string[expanded.Length];
                for (int i = 1; i < OldArea.Length; i++)
                {
                    expanded[OldArea[i] - 1] = row.Values[i - 1];
                    if (changes != null) changes[OldArea[i] - 1] = row.Overrides[i - 1];
                }
                row.Values = expanded;
                row.Overrides = changes;
            }
        }
    }
}
