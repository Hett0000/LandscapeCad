using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.VisualBasic.FileIO;

namespace CadPlugins.LandscapeCad
{
    internal sealed class PlantCoordinate
    {
        internal string Name;
        internal double X, Y, Z; // Survey coordinates in metres: X north, Y east.
    }

    internal static class CoordinateFile
    {
        internal static List<PlantCoordinate> Read(string file)
        {
            var ext = Path.GetExtension(file).ToLowerInvariant();
            if (ext == ".xlsx" || ext == ".xls") return ReadExcel(file);
            if (ext != ".txt" && ext != ".dat") throw new InvalidDataException("请选择 TXT、DAT、XLS 或 XLSX 文件。");
            string text;
            try { text = File.ReadAllText(file, new UTF8Encoding(false, true)); }
            catch (DecoderFallbackException) { text = File.ReadAllText(file, Encoding.GetEncoding(936)); }
            var lines = Regex.Split(text, @"\r\n|\r|\n").Where(line => !string.IsNullOrWhiteSpace(line)).ToArray();
            var first = lines.FirstOrDefault() ?? "";
            var separator = new[] { "\t", ",", "，", ";" }.FirstOrDefault(first.Contains);
            var cells = new List<string[]>();
            if (separator == null)
                cells.AddRange(lines.Select(line => Regex.Split(line.Trim(), @"\s+")));
            else
            {
                using (var parser = new TextFieldParser(new StringReader(text)))
                {
                    parser.SetDelimiters(separator);
                    parser.HasFieldsEnclosedInQuotes = true;
                    while (!parser.EndOfData) cells.Add(parser.ReadFields());
                }
            }
            return Parse(cells) ?? throw new InvalidDataException("未找到坐标，请检查图例名称及 X、Y 坐标列。");
        }

        private static List<PlantCoordinate> ReadExcel(string file)
        {
            var type = Type.GetTypeFromProgID("Excel.Application");
            if (type == null) throw new InvalidOperationException("读取 Excel 工作簿需要安装 Microsoft Excel。");
            dynamic excel = Activator.CreateInstance(type);
            dynamic book = null;
            try
            {
                excel.DisplayAlerts = false;
                excel.EnableEvents = false;
                excel.AutomationSecurity = 3;
                book = excel.Workbooks.Open(Path.GetFullPath(file), UpdateLinks: 0, ReadOnly: true,
                    IgnoreReadOnlyRecommended: true, AddToMru: false);
                for (int s = 1; s <= book.Worksheets.Count; s++)
                {
                    dynamic sheet = book.Worksheets[s];
                    dynamic range = sheet.UsedRange;
                    object raw = range.Value2;
                    if (!(raw is object[,] matrix)) continue;
                    var rows = new List<string[]>();
                    for (int r = 1; r <= matrix.GetLength(0); r++)
                    {
                        var values = new string[matrix.GetLength(1)];
                        for (int c = 1; c <= values.Length; c++)
                            values[c - 1] = Convert.ToString(matrix[r, c], CultureInfo.InvariantCulture).Trim();
                        if (values.Any(v => v.Length != 0)) rows.Add(values);
                    }
                    var data = Parse(rows);
                    if (data != null) return data;
                }
                throw new InvalidDataException("工作簿中没有找到可识别的坐标表。");
            }
            finally
            {
                try { if ((object)book != null) book.Close(false); }
                finally
                {
                    if ((object)book != null) Marshal.FinalReleaseComObject((object)book);
                    excel.Quit();
                    Marshal.FinalReleaseComObject((object)excel);
                }
            }
        }

        private static List<PlantCoordinate> Parse(List<string[]> rows)
        {
            if (rows.Count == 0) return null;
            int x = -1, y = -1, z = -1, name = -1, start = 0;
            double[] units = { 1, 1, 1 };
            for (int r = 0; r < rows.Count; r++)
            {
                var headings = rows[r].Select(v => Regex.Replace(v.Trim().ToUpperInvariant(), @"[\(（\[].*?[\)）\]]|\s", "")).ToArray();
                int Column(params string[] labels) => Array.FindIndex(headings, labels.Contains);
                x = Column("X", "X坐标", "坐标X", "北坐标", "N", "NORTHING");
                y = Column("Y", "Y坐标", "坐标Y", "东坐标", "E", "EASTING");
                if (x < 0 || y < 0) continue;
                z = Column("Z", "Z坐标", "坐标Z", "高程", "标高", "H", "ELEVATION");
                name = Column("图例名称", "名称", "图块名", "块名", "图块名称", "苗木名称", "植物名称", "类型", "编码", "代码", "NAME", "TYPE", "CODE");
                units = new[] { x, y, z }.Select(i =>
                {
                    var value = i < 0 ? "" : rows[r][i].ToUpperInvariant();
                    return value.Contains("MM") || value.Contains("毫米") ? 0.001 :
                        value.Contains("CM") || value.Contains("厘米") ? 0.01 : 1.0;
                }).ToArray();
                start = r + 1;
                break;
            }
            if (x < 0 || y < 0)
            {
                var a = rows[0];
                bool Num(int i) => i < a.Length && Number(a[i], out _);
                if (a.Length >= 5 && Num(2) && Num(3)) { name = 1; x = 2; y = 3; z = 4; }
                else if (a.Length == 4 && !Num(3) && Num(0) && Num(1) && Num(2)) { name = 3; x = 0; y = 1; z = 2; }
                else if (a.Length == 4 && !Num(1) && Num(2) && Num(3)) { name = 1; x = 2; y = 3; }
                else if (a.Length == 4 || a.Length == 3 && !Num(0)) { name = 0; x = 1; y = 2; z = a.Length == 4 ? 3 : -1; }
                else if ((a.Length == 2 || a.Length == 3) && Num(0)) { x = 0; y = 1; z = a.Length == 3 ? 2 : -1; }
                else return null;
                if (!Num(x) || !Num(y)) return null;
            }
            var points = new List<PlantCoordinate>();
            for (var r = start; r < rows.Count; r++)
            {
                var line = rows[r];
                string At(int c) => c < 0 || c >= line.Length ? "" : line[c].Trim();
                double elevation = 0;
                if (!Number(At(x), out var east) || !Number(At(y), out var north) ||
                    At(z).Length > 0 && !Number(At(z), out elevation))
                    throw new InvalidDataException("第 " + (r + 1) + " 行坐标无效。");
                points.Add(new PlantCoordinate { Name = At(name).Length == 0 ? "坐标点" : At(name),
                    X = east * units[0], Y = north * units[1], Z = elevation * units[2] });
            }
            return points.Count == 0 ? null : points;
        }

        private static bool Number(string value, out double number) =>
            double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out number) &&
            !double.IsInfinity(number) && !double.IsNaN(number);
    }
}
