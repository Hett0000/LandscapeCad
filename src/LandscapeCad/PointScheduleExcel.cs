using System;
using System.Diagnostics;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Xml.Linq;

namespace CadPlugins.LandscapeCad
{
    internal static class PointScheduleExcel
    {
        private static readonly XNamespace Sheet = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        private const string OfficeRelationship = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        private static readonly XNamespace Rel = "http://schemas.openxmlformats.org/package/2006/relationships";
        private static readonly XNamespace Types = "http://schemas.openxmlformats.org/package/2006/content-types";

        internal static string Open(PointScheduleData data)
        {
            var folder = Path.Combine(Path.GetTempPath(), "LandscapeCad", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            var file = Path.Combine(folder, data.GroundSchedule ? "灌木地被面积表.xlsx" : "乔灌苗木统计表.xlsx");
            Write(file, data);
            return OpenFile(file);
        }

        internal static string OpenFile(string file)
        {
            try
            {
                using (Process.Start(new ProcessStartInfo("excel.exe", "\"" + file + "\"") { UseShellExecute = true })) { }
            }
            catch (System.ComponentModel.Win32Exception error)
            {
                throw new InvalidOperationException("报表已生成。无法启动 Excel，请手动打开：" + Environment.NewLine + file, error);
            }
            return file;
        }

        internal static void Write(string file, PointScheduleData data)
        {
            var columns = data.OutputColumns();
            var rows = new XElement(Sheet + "sheetData",
                new XElement(Sheet + "row", new XAttribute("r", 1), Cell(data.Title, 0, 1, 1, false)),
                MakeRow(columns.Select(data.OutputHeader).ToArray(), 2, 1));
            var values = data.OutputRows();
            for (var index = 0; index < values.Count; index++)
                rows.Add(MakeRow(columns.Select(col => values[index][col]).ToArray(), index + 3, 0));
            var worksheet = new XElement(Sheet + "worksheet",
                new XElement(Sheet + "cols", columns.Select((col, index) => new XElement(Sheet + "col",
                    new XAttribute("min", index + 1), new XAttribute("max", index + 1),
                    new XAttribute("width", (data.GroundSchedule ? GroundColumns.Widths : PointScheduleData.ColumnWidths)[col] * 1.7), new XAttribute("customWidth", 1)))),
                rows);
            if (columns.Length > 1)
                worksheet.Add(new XElement(Sheet + "mergeCells",
                    new XElement(Sheet + "mergeCell", new XAttribute("ref", "A1:" + (char)('A' + columns.Length - 1) + "1"))));
            WriteWorkbook(file, data.GroundSchedule ? (data.Title == "灌木地被苗木表" ? data.Title : "灌木地被面积表") : "苗木统计表", worksheet);
            XElement MakeRow(string[] cells, int row, int style) =>
                new XElement(Sheet + "row", new XAttribute("r", row), cells.Select((value, index) =>
                    Cell(value, index, row, style, row > 2 && (columns[index] == 0 || columns[index] == data.AmountIndex + 1 ||
                        data.GroundSchedule && (columns[index] == GroundColumns.Density || columns[index] == GroundColumns.Count)))));

        }

        internal static void WriteCoordinates(string file, System.Collections.Generic.List<PlantCoordinate> points)
        {
            var rows = new XElement(Sheet + "sheetData");
            var headers = new[] { "编号", "图例名称", "X坐标", "Y坐标", "Z坐标" };
            rows.Add(new XElement(Sheet + "row", headers.Select((v, c) => Cell(v, c, 1, 1, false))));
            for (var i = 0; i < points.Count; i++)
            {
                var row = i + 2;
                var point = points[i];
                rows.Add(new XElement(Sheet + "row", new XAttribute("r", row),
                    Cell((i + 1).ToString(), 0, row, 0, true), Cell(point.Name, 1, row, 0, false),
                    Number(point.X, 2), Number(point.Y, 3), Number(point.Z, 4)));
                XElement Number(double number, int c) => new XElement(Sheet + "c",
                    new XAttribute("r", (char)('A' + c) + row.ToString(CultureInfo.InvariantCulture)), new XElement(Sheet + "v",
                    number.ToString("R", CultureInfo.InvariantCulture)));
            }
            WriteWorkbook(file, "植物坐标", new XElement(Sheet + "worksheet", new XElement(Sheet + "cols",
                new XElement(Sheet + "col", new XAttribute("min", 2), new XAttribute("max", 5),
                    new XAttribute("width", 20), new XAttribute("customWidth", 1))), rows));
        }

        internal static void WriteWorkbook(string file, string sheetName, XElement worksheet)
        {
            using (var stream = new FileStream(file, FileMode.CreateNew))
            using (var archive = new ZipArchive(stream, ZipArchiveMode.Create))
            {
                Part("[Content_Types].xml", new XElement(Types + "Types",
                    new XElement(Types + "Default", new XAttribute("Extension", "rels"),
                        new XAttribute("ContentType", "application/vnd.openxmlformats-package.relationships+xml")),
                    new XElement(Types + "Default", new XAttribute("Extension", "xml"), new XAttribute("ContentType", "application/xml")),
                    Override("/xl/workbook.xml", "sheet.main"), Override("/xl/worksheets/sheet1.xml", "worksheet"),
                    Override("/xl/styles.xml", "styles")));
                Part("_rels/.rels", new XElement(Rel + "Relationships", Relationship("rId1", "officeDocument", "xl/workbook.xml")));
                Part("xl/_rels/workbook.xml.rels", new XElement(Rel + "Relationships",
                    Relationship("rId1", "worksheet", "worksheets/sheet1.xml"), Relationship("rId2", "styles", "styles.xml")));
                Part("xl/workbook.xml", new XElement(Sheet + "workbook",
                    new XElement(Sheet + "sheets", new XElement(Sheet + "sheet", new XAttribute("name", sheetName),
                        new XAttribute("sheetId", 1), new XAttribute(XName.Get("id", OfficeRelationship), "rId1")))));
                Part("xl/styles.xml", Styles());

                Part("xl/worksheets/sheet1.xml", worksheet);
                void Part(string path, XElement root)
                {
                    using (var content = archive.CreateEntry(path).Open()) new XDocument(root).Save(content);
                }
            }
        }

        private static XElement Override(string name, string type) => new XElement(Types + "Override",
            new XAttribute("PartName", name), new XAttribute("ContentType", "application/vnd.openxmlformats-officedocument.spreadsheetml." + type + "+xml"));

        private static XElement Relationship(string id, string type, string target) => new XElement(Rel + "Relationship",
            new XAttribute("Id", id), new XAttribute("Type", OfficeRelationship + "/" + type), new XAttribute("Target", target));

        internal static XElement Cell(string value, int col, int row, int style, bool numeric)
        {
            var cell = new XElement(Sheet + "c", new XAttribute("r", (char)('A' + col) + row.ToString(CultureInfo.InvariantCulture)),
                new XAttribute("s", style));
            if (numeric && decimal.TryParse(value, out var number))
                cell.Add(new XElement(Sheet + "v", number.ToString(CultureInfo.InvariantCulture)));
            else
                cell.Add(new XAttribute("t", "inlineStr"), new XElement(Sheet + "is",
                    new XElement(Sheet + "t", new XAttribute(XNamespace.Xml + "space", "preserve"), value ?? "")));
            return cell;
        }

        private static XElement Styles()
        {
            return new XElement(Sheet + "styleSheet",
                new XElement(Sheet + "fonts", new XAttribute("count", 2), Font(false), Font(true)),
                XElement.Parse("<fills xmlns='" + Sheet + "' count='2'><fill><patternFill patternType='none'/></fill><fill><patternFill patternType='gray125'/></fill></fills>"),
                new XElement(Sheet + "borders", new XAttribute("count", 1), new XElement(Sheet + "border")),
                new XElement(Sheet + "cellStyleXfs", new XAttribute("count", 1), Format(0, false)),
                new XElement(Sheet + "cellXfs", new XAttribute("count", 2), Format(0, true), Format(1, true)),
                new XElement(Sheet + "cellStyles", new XAttribute("count", 1), new XElement(Sheet + "cellStyle",
                    new XAttribute("name", "Normal"), new XAttribute("xfId", 0), new XAttribute("builtinId", 0))));
        }

        private static XElement Font(bool bold) => new XElement(Sheet + "font",
            bold ? new XElement(Sheet + "b") : null, new XElement(Sheet + "sz", new XAttribute("val", 11)));

        private static XElement Format(int fontId, bool centered) => new XElement(Sheet + "xf",
            new XAttribute("numFmtId", 0), new XAttribute("fontId", fontId), new XAttribute("fillId", 0), new XAttribute("borderId", 0),
            centered ? new object[] { new XAttribute("xfId", 0), new XAttribute("applyFont", 1), new XAttribute("applyAlignment", 1),
                new XElement(Sheet + "alignment", new XAttribute("horizontal", "center"), new XAttribute("vertical", "center"), new XAttribute("wrapText", 1)) } : null);
    }
}
