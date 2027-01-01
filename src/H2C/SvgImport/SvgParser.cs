using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Xml;

namespace CadPlugins.SvgImport
{
    internal sealed class SvgParser
    {
        private readonly SvgDrawing _drawing = new SvgDrawing();
        private readonly Dictionary<string, XmlElement> _elementsById =
            new Dictionary<string, XmlElement>(StringComparer.Ordinal);
        private readonly HashSet<string> _useStack = new HashSet<string>(StringComparer.Ordinal);
        private readonly HashSet<string> _warningSet = new HashSet<string>(StringComparer.Ordinal);

        private SvgParser()
        {
        }

        public static SvgDrawing Load(string fileName)
        {
            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                IgnoreComments = true,
                IgnoreProcessingInstructions = true
            };
            var document = new XmlDocument { XmlResolver = null };
            using (var stream = File.OpenRead(fileName))
            using (var reader = XmlReader.Create(stream, settings))
            {
                document.Load(reader);
            }

            if (document.DocumentElement == null
                || !document.DocumentElement.LocalName.Equals("svg", StringComparison.OrdinalIgnoreCase))
            {
                throw new FormatException("The selected file does not have an SVG root element.");
            }

            var parser = new SvgParser();
            parser.IndexIds(document.DocumentElement);

            var rootStyle = DefaultStyle();
            rootStyle = parser.ApplyStyle(document.DocumentElement, rootStyle);
            var rootMatrix = parser.GetViewportTransform(document.DocumentElement, true);
            rootMatrix = rootMatrix * ParseTransform(document.DocumentElement.GetAttribute("transform"));

            foreach (XmlNode node in document.DocumentElement.ChildNodes)
            {
                var child = node as XmlElement;
                if (child != null)
                {
                    parser.ProcessElement(child, rootStyle, rootMatrix, false);
                }
            }

            parser._drawing.CalculateBounds();
            if (!parser._drawing.HasBounds)
            {
                throw new FormatException("The SVG contains no supported visible vector geometry.");
            }

            return parser._drawing;
        }

        private void IndexIds(XmlElement element)
        {
            var id = element.GetAttribute("id");
            if (!string.IsNullOrWhiteSpace(id) && !_elementsById.ContainsKey(id))
            {
                _elementsById.Add(id, element);
            }

            foreach (XmlNode node in element.ChildNodes)
            {
                var child = node as XmlElement;
                if (child != null)
                {
                    IndexIds(child);
                }
            }
        }

        private void ProcessElement(XmlElement element, SvgStyle inherited, SvgMatrix parentTransform, bool fromUse)
        {
            var name = element.LocalName.ToLowerInvariant();
            if (name == "defs" && !fromUse)
            {
                return;
            }

            var style = ApplyStyle(element, inherited);
            if (!style.Display)
            {
                return;
            }

            var transform = parentTransform;
            if (name == "svg")
            {
                transform = transform * GetViewportTransform(element, false);
            }
            transform = transform * ParseTransform(element.GetAttribute("transform"));

            switch (name)
            {
                case "g":
                case "svg":
                case "symbol":
                    ProcessChildren(element, style, transform, fromUse);
                    break;
                case "use":
                    ProcessUse(element, style, transform);
                    break;
                case "path":
                    AddPath(element.GetAttribute("d"), style, transform, ElementLabel(element));
                    break;
                case "line":
                    AddLine(element, style, transform);
                    break;
                case "polyline":
                    AddPoly(element, style, transform, false);
                    break;
                case "polygon":
                    AddPoly(element, style, transform, true);
                    break;
                case "rect":
                    AddRect(element, style, transform);
                    break;
                case "circle":
                    AddEllipse(element, style, transform, true);
                    break;
                case "ellipse":
                    AddEllipse(element, style, transform, false);
                    break;
                case "defs":
                    ProcessChildren(element, style, transform, true);
                    break;
                case "title":
                case "desc":
                case "metadata":
                    break;
                case "text":
                case "tspan":
                case "image":
                case "lineargradient":
                case "radialgradient":
                case "clippath":
                case "mask":
                case "filter":
                case "pattern":
                case "animate":
                case "animatetransform":
                    Warn("Skipped unsupported <" + name + "> element.");
                    break;
                default:
                    Warn("Skipped unknown <" + name + "> element.");
                    break;
            }
        }

        private void ProcessChildren(XmlElement element, SvgStyle style, SvgMatrix transform, bool fromUse)
        {
            foreach (XmlNode node in element.ChildNodes)
            {
                var child = node as XmlElement;
                if (child != null)
                {
                    ProcessElement(child, style, transform, fromUse);
                }
            }
        }

        private void ProcessUse(XmlElement element, SvgStyle style, SvgMatrix transform)
        {
            var href = element.GetAttribute("href");
            if (string.IsNullOrEmpty(href))
            {
                href = element.GetAttribute("href", "http://www.w3.org/1999/xlink");
            }

            if (string.IsNullOrEmpty(href) || href[0] != '#')
            {
                Warn("Skipped <use> with a missing or external href.");
                return;
            }

            var id = href.Substring(1);
            XmlElement referenced;
            if (!_elementsById.TryGetValue(id, out referenced))
            {
                Warn("Skipped <use>; target #" + id + " was not found.");
                return;
            }

            if (!_useStack.Add(id))
            {
                Warn("Skipped recursive <use> reference #" + id + ".");
                return;
            }

            try
            {
                var x = ParseLength(element.GetAttribute("x"), 0.0);
                var y = ParseLength(element.GetAttribute("y"), 0.0);
                var placement = Translation(x, y);
                ProcessElement(referenced, style, transform * placement, true);
            }
            finally
            {
                _useStack.Remove(id);
            }
        }

        private void AddPath(string data, SvgStyle style, SvgMatrix transform, string label)
        {
            if (string.IsNullOrWhiteSpace(data))
            {
                return;
            }

            try
            {
                var shape = NewShape(style, transform);
                shape.Paths.AddRange(SvgPathParser.Parse(data));
                if (shape.Paths.Count > 0)
                {
                    _drawing.Shapes.Add(shape);
                }
            }
            catch (Exception ex)
            {
                Warn("Skipped invalid path " + label + ": " + ex.Message);
            }
        }

        private void AddLine(XmlElement element, SvgStyle style, SvgMatrix transform)
        {
            var start = new SvgPoint(
                ParseLength(element.GetAttribute("x1"), 0.0),
                ParseLength(element.GetAttribute("y1"), 0.0));
            var end = new SvgPoint(
                ParseLength(element.GetAttribute("x2"), 0.0),
                ParseLength(element.GetAttribute("y2"), 0.0));
            var path = new SvgSubpath();
            path.Segments.Add(new SvgLineSegment(start, end));
            AddShape(path, style, transform);
        }

        private void AddPoly(XmlElement element, SvgStyle style, SvgMatrix transform, bool closed)
        {
            var values = ParseNumberList(element.GetAttribute("points"));
            if (values.Count < 4)
            {
                return;
            }

            var path = new SvgSubpath { Closed = closed };
            var start = new SvgPoint(values[0], values[1]);
            var current = start;
            for (var i = 2; i + 1 < values.Count; i += 2)
            {
                var next = new SvgPoint(values[i], values[i + 1]);
                path.Segments.Add(new SvgLineSegment(current, next));
                current = next;
            }
            if (closed && !AlmostEqual(current, start))
            {
                path.Segments.Add(new SvgLineSegment(current, start));
            }
            AddShape(path, style, transform);
        }

        private void AddRect(XmlElement element, SvgStyle style, SvgMatrix transform)
        {
            var x = ParseLength(element.GetAttribute("x"), 0.0);
            var y = ParseLength(element.GetAttribute("y"), 0.0);
            var width = ParseLength(element.GetAttribute("width"), 0.0);
            var height = ParseLength(element.GetAttribute("height"), 0.0);
            if (width <= 0.0 || height <= 0.0)
            {
                return;
            }

            var rx = ParseLength(element.GetAttribute("rx"), 0.0);
            var ry = ParseLength(element.GetAttribute("ry"), 0.0);
            if (rx > 0.0 && ry <= 0.0)
            {
                ry = rx;
            }
            else if (ry > 0.0 && rx <= 0.0)
            {
                rx = ry;
            }
            rx = Math.Min(Math.Abs(rx), width / 2.0);
            ry = Math.Min(Math.Abs(ry), height / 2.0);

            var path = new SvgSubpath { Closed = true };
            if (rx <= 0.0 || ry <= 0.0)
            {
                var p0 = new SvgPoint(x, y);
                var p1 = new SvgPoint(x + width, y);
                var p2 = new SvgPoint(x + width, y + height);
                var p3 = new SvgPoint(x, y + height);
                path.Segments.Add(new SvgLineSegment(p0, p1));
                path.Segments.Add(new SvgLineSegment(p1, p2));
                path.Segments.Add(new SvgLineSegment(p2, p3));
                path.Segments.Add(new SvgLineSegment(p3, p0));
            }
            else
            {
                var p0 = new SvgPoint(x + rx, y);
                var p1 = new SvgPoint(x + width - rx, y);
                var p2 = new SvgPoint(x + width, y + ry);
                var p3 = new SvgPoint(x + width, y + height - ry);
                var p4 = new SvgPoint(x + width - rx, y + height);
                var p5 = new SvgPoint(x + rx, y + height);
                var p6 = new SvgPoint(x, y + height - ry);
                var p7 = new SvgPoint(x, y + ry);
                path.Segments.Add(new SvgLineSegment(p0, p1));
                path.Segments.Add(new SvgArcSegment(p1, rx, ry, 0, false, true, p2));
                path.Segments.Add(new SvgLineSegment(p2, p3));
                path.Segments.Add(new SvgArcSegment(p3, rx, ry, 0, false, true, p4));
                path.Segments.Add(new SvgLineSegment(p4, p5));
                path.Segments.Add(new SvgArcSegment(p5, rx, ry, 0, false, true, p6));
                path.Segments.Add(new SvgLineSegment(p6, p7));
                path.Segments.Add(new SvgArcSegment(p7, rx, ry, 0, false, true, p0));
            }
            AddShape(path, style, transform);
        }

        private void AddEllipse(XmlElement element, SvgStyle style, SvgMatrix transform, bool circle)
        {
            var cx = ParseLength(element.GetAttribute("cx"), 0.0);
            var cy = ParseLength(element.GetAttribute("cy"), 0.0);
            var rx = ParseLength(element.GetAttribute(circle ? "r" : "rx"), 0.0);
            var ry = circle ? rx : ParseLength(element.GetAttribute("ry"), 0.0);
            if (rx <= 0.0 || ry <= 0.0)
            {
                return;
            }

            var left = new SvgPoint(cx - rx, cy);
            var right = new SvgPoint(cx + rx, cy);
            var path = new SvgSubpath { Closed = true };
            path.Segments.Add(new SvgArcSegment(left, rx, ry, 0, false, true, right));
            path.Segments.Add(new SvgArcSegment(right, rx, ry, 0, false, true, left));
            AddShape(path, style, transform);
        }

        private void AddShape(SvgSubpath path, SvgStyle style, SvgMatrix transform)
        {
            var shape = NewShape(style, transform);
            shape.Paths.Add(path);
            _drawing.Shapes.Add(shape);
        }

        private static SvgShape NewShape(SvgStyle style, SvgMatrix transform)
        {
            var shapeStyle = style.Clone();
            shapeStyle.StrokeWidth *= transform.AverageScale();
            return new SvgShape
            {
                Style = shapeStyle,
                Transform = transform
            };
        }

        private SvgStyle ApplyStyle(XmlElement element, SvgStyle inherited)
        {
            var style = inherited.Clone();
            if (element.HasAttribute("clip-path") || element.HasAttribute("mask") || element.HasAttribute("filter"))
            {
                Warn("An unsupported clip-path, mask, or filter was ignored.");
            }
            var properties = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            AddPresentationAttribute(element, properties, "fill");
            AddPresentationAttribute(element, properties, "stroke");
            AddPresentationAttribute(element, properties, "stroke-width");
            AddPresentationAttribute(element, properties, "fill-opacity");
            AddPresentationAttribute(element, properties, "stroke-opacity");
            AddPresentationAttribute(element, properties, "opacity");
            AddPresentationAttribute(element, properties, "fill-rule");
            AddPresentationAttribute(element, properties, "display");
            AddPresentationAttribute(element, properties, "visibility");
            AddPresentationAttribute(element, properties, "color");

            var inline = element.GetAttribute("style");
            foreach (var item in inline.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var separator = item.IndexOf(':');
                if (separator > 0)
                {
                    properties[item.Substring(0, separator).Trim()] = item.Substring(separator + 1).Trim();
                }
            }

            string value;
            var currentColor = properties.TryGetValue("color", out value)
                ? ParseColor(value, null)
                : null;
            if (properties.TryGetValue("fill", out value))
            {
                if (value.TrimStart().StartsWith("url(", StringComparison.OrdinalIgnoreCase))
                {
                    Warn("An unsupported gradient or pattern fill was ignored.");
                }
                style.Fill = ParseColor(value, currentColor);
            }
            if (properties.TryGetValue("stroke", out value))
            {
                if (value.TrimStart().StartsWith("url(", StringComparison.OrdinalIgnoreCase))
                {
                    Warn("An unsupported gradient or pattern stroke was ignored.");
                }
                style.Stroke = ParseColor(value, currentColor);
            }
            if (properties.TryGetValue("stroke-width", out value))
            {
                style.StrokeWidth = Math.Max(0.0, ParseLength(value, style.StrokeWidth));
            }
            if (properties.TryGetValue("fill-opacity", out value))
            {
                style.FillOpacity = Clamp01(ParseOpacity(value, style.FillOpacity));
            }
            if (properties.TryGetValue("stroke-opacity", out value))
            {
                style.StrokeOpacity = Clamp01(ParseOpacity(value, style.StrokeOpacity));
            }
            if (properties.TryGetValue("opacity", out value))
            {
                style.Opacity *= Clamp01(ParseOpacity(value, 1.0));
            }
            if (properties.TryGetValue("fill-rule", out value))
            {
                style.FillRule = value.Equals("evenodd", StringComparison.OrdinalIgnoreCase) ? "evenodd" : "nonzero";
            }
            if (properties.TryGetValue("display", out value) && value.Equals("none", StringComparison.OrdinalIgnoreCase))
            {
                style.Display = false;
            }
            if (properties.TryGetValue("visibility", out value)
                && (value.Equals("hidden", StringComparison.OrdinalIgnoreCase)
                    || value.Equals("collapse", StringComparison.OrdinalIgnoreCase)))
            {
                style.Display = false;
            }

            return style;
        }

        private SvgMatrix GetViewportTransform(XmlElement element, bool root)
        {
            var x = root ? 0.0 : ParseLength(element.GetAttribute("x"), 0.0);
            var y = root ? 0.0 : ParseLength(element.GetAttribute("y"), 0.0);
            var viewBox = ParseNumberList(element.GetAttribute("viewBox"));
            if (viewBox.Count != 4 || viewBox[2] <= 0.0 || viewBox[3] <= 0.0)
            {
                return Translation(x, y);
            }

            var width = ParseLength(element.GetAttribute("width"), viewBox[2]);
            var height = ParseLength(element.GetAttribute("height"), viewBox[3]);
            if (width <= 0.0)
            {
                width = viewBox[2];
            }
            if (height <= 0.0)
            {
                height = viewBox[3];
            }

            var preserve = element.GetAttribute("preserveAspectRatio").Trim();
            if (preserve.StartsWith("none", StringComparison.OrdinalIgnoreCase))
            {
                return Translation(x, y)
                    * Scale(width / viewBox[2], height / viewBox[3])
                    * Translation(-viewBox[0], -viewBox[1]);
            }

            var slice = preserve.IndexOf("slice", StringComparison.OrdinalIgnoreCase) >= 0;
            var sx = width / viewBox[2];
            var sy = height / viewBox[3];
            var scale = slice ? Math.Max(sx, sy) : Math.Min(sx, sy);
            var remainingX = width - viewBox[2] * scale;
            var remainingY = height - viewBox[3] * scale;
            var alignX = preserve.IndexOf("xMin", StringComparison.OrdinalIgnoreCase) >= 0 ? 0.0
                : preserve.IndexOf("xMax", StringComparison.OrdinalIgnoreCase) >= 0 ? remainingX
                : remainingX / 2.0;
            var alignY = preserve.IndexOf("YMin", StringComparison.OrdinalIgnoreCase) >= 0 ? 0.0
                : preserve.IndexOf("YMax", StringComparison.OrdinalIgnoreCase) >= 0 ? remainingY
                : remainingY / 2.0;
            return Translation(x + alignX, y + alignY)
                * Scale(scale, scale)
                * Translation(-viewBox[0], -viewBox[1]);
        }

        internal static SvgMatrix ParseTransform(string value)
        {
            var result = SvgMatrix.Identity;
            if (string.IsNullOrWhiteSpace(value))
            {
                return result;
            }

            var index = 0;
            while (index < value.Length)
            {
                while (index < value.Length && (char.IsWhiteSpace(value[index]) || value[index] == ','))
                {
                    index++;
                }
                var start = index;
                while (index < value.Length && char.IsLetter(value[index]))
                {
                    index++;
                }
                if (start == index)
                {
                    break;
                }
                var name = value.Substring(start, index - start).ToLowerInvariant();
                while (index < value.Length && char.IsWhiteSpace(value[index]))
                {
                    index++;
                }
                if (index >= value.Length || value[index] != '(')
                {
                    break;
                }
                var close = value.IndexOf(')', ++index);
                if (close < 0)
                {
                    break;
                }
                var values = ParseNumberList(value.Substring(index, close - index));
                var next = SvgMatrix.Identity;
                if (name == "matrix" && values.Count >= 6)
                {
                    next = new SvgMatrix
                    {
                        A = values[0],
                        B = values[1],
                        C = values[2],
                        D = values[3],
                        E = values[4],
                        F = values[5]
                    };
                }
                else if (name == "translate" && values.Count >= 1)
                {
                    next = Translation(values[0], values.Count > 1 ? values[1] : 0.0);
                }
                else if (name == "scale" && values.Count >= 1)
                {
                    next = Scale(values[0], values.Count > 1 ? values[1] : values[0]);
                }
                else if (name == "rotate" && values.Count >= 1)
                {
                    var radians = values[0] * Math.PI / 180.0;
                    var rotation = new SvgMatrix
                    {
                        A = Math.Cos(radians),
                        B = Math.Sin(radians),
                        C = -Math.Sin(radians),
                        D = Math.Cos(radians)
                    };
                    next = values.Count >= 3
                        ? Translation(values[1], values[2]) * rotation * Translation(-values[1], -values[2])
                        : rotation;
                }
                else if (name == "skewx" && values.Count >= 1)
                {
                    next = SvgMatrix.Identity;
                    next.C = Math.Tan(values[0] * Math.PI / 180.0);
                }
                else if (name == "skewy" && values.Count >= 1)
                {
                    next = SvgMatrix.Identity;
                    next.B = Math.Tan(values[0] * Math.PI / 180.0);
                }
                result = result * next;
                index = close + 1;
            }
            return result;
        }

        internal static double ParseLength(string value, double fallback)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return fallback;
            }
            value = value.Trim();
            if (value.EndsWith("%", StringComparison.Ordinal))
            {
                return fallback;
            }

            var index = 0;
            if (index < value.Length && (value[index] == '+' || value[index] == '-'))
            {
                index++;
            }
            while (index < value.Length && (char.IsDigit(value[index]) || value[index] == '.'))
            {
                index++;
            }
            if (index < value.Length && (value[index] == 'e' || value[index] == 'E'))
            {
                index++;
                if (index < value.Length && (value[index] == '+' || value[index] == '-'))
                {
                    index++;
                }
                while (index < value.Length && char.IsDigit(value[index]))
                {
                    index++;
                }
            }
            if (index == 0)
            {
                return fallback;
            }

            double number;
            if (!double.TryParse(value.Substring(0, index), NumberStyles.Float, CultureInfo.InvariantCulture, out number))
            {
                return fallback;
            }
            var unit = value.Substring(index).Trim().ToLowerInvariant();
            switch (unit)
            {
                case "":
                case "px":
                    return number;
                case "in":
                    return number * 96.0;
                case "cm":
                    return number * 96.0 / 2.54;
                case "mm":
                    return number * 96.0 / 25.4;
                case "q":
                    return number * 96.0 / 101.6;
                case "pt":
                    return number * 96.0 / 72.0;
                case "pc":
                    return number * 16.0;
                default:
                    return number;
            }
        }

        internal static List<double> ParseNumberList(string value)
        {
            var result = new List<double>();
            if (string.IsNullOrWhiteSpace(value))
            {
                return result;
            }

            var normalized = new StringBuilder(value.Length * 2);
            for (var i = 0; i < value.Length; i++)
            {
                var ch = value[i];
                if ((ch == '-' || ch == '+') && i > 0 && value[i - 1] != 'e' && value[i - 1] != 'E')
                {
                    normalized.Append(' ');
                }
                normalized.Append(ch == ',' ? ' ' : ch);
            }
            foreach (var token in normalized.ToString().Split((char[])null, StringSplitOptions.RemoveEmptyEntries))
            {
                double number;
                if (double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out number))
                {
                    result.Add(number);
                }
            }
            return result;
        }

        private static SvgStyle DefaultStyle()
        {
            return new SvgStyle
            {
                Fill = new SvgColor { R = 0, G = 0, B = 0 },
                Stroke = null
            };
        }

        private static void AddPresentationAttribute(
            XmlElement element,
            IDictionary<string, string> properties,
            string name)
        {
            if (element.HasAttribute(name))
            {
                properties[name] = element.GetAttribute(name).Trim();
            }
        }

        private static SvgColor ParseColor(string value, SvgColor currentColor)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return null;
            }
            value = value.Trim().ToLowerInvariant();
            if (value == "none" || value.StartsWith("url(", StringComparison.Ordinal))
            {
                return null;
            }
            if (value == "currentcolor")
            {
                return currentColor ?? new SvgColor { R = 0, G = 0, B = 0 };
            }
            if (value[0] == '#')
            {
                var hex = value.Substring(1);
                if (hex.Length == 3)
                {
                    return new SvgColor
                    {
                        R = Convert.ToByte(new string(hex[0], 2), 16),
                        G = Convert.ToByte(new string(hex[1], 2), 16),
                        B = Convert.ToByte(new string(hex[2], 2), 16)
                    };
                }
                if (hex.Length >= 6)
                {
                    return new SvgColor
                    {
                        R = Convert.ToByte(hex.Substring(0, 2), 16),
                        G = Convert.ToByte(hex.Substring(2, 2), 16),
                        B = Convert.ToByte(hex.Substring(4, 2), 16)
                    };
                }
            }
            if (value.StartsWith("rgb(", StringComparison.Ordinal) && value.EndsWith(")", StringComparison.Ordinal))
            {
                var parts = value.Substring(4, value.Length - 5).Split(',');
                if (parts.Length == 3)
                {
                    return new SvgColor
                    {
                        R = ParseColorComponent(parts[0]),
                        G = ParseColorComponent(parts[1]),
                        B = ParseColorComponent(parts[2])
                    };
                }
            }

            SvgColor named;
            return NamedColors.TryGetValue(value, out named) ? named : null;
        }

        private static byte ParseColorComponent(string value)
        {
            value = value.Trim();
            if (value.EndsWith("%", StringComparison.Ordinal))
            {
                return (byte)Math.Round(255.0 * Clamp01(SvgNumbers.Parse(value.TrimEnd('%'), 0.0) / 100.0));
            }
            return (byte)Math.Max(0, Math.Min(255, (int)Math.Round(SvgNumbers.Parse(value, 0.0))));
        }

        private static double ParseOpacity(string value, double fallback)
        {
            value = value.Trim();
            return value.EndsWith("%", StringComparison.Ordinal)
                ? SvgNumbers.Parse(value.TrimEnd('%'), fallback * 100.0) / 100.0
                : SvgNumbers.Parse(value, fallback);
        }

        private static double Clamp01(double value)
        {
            return Math.Max(0.0, Math.Min(1.0, value));
        }

        private static SvgMatrix Translation(double x, double y)
        {
            var result = SvgMatrix.Identity;
            result.E = x;
            result.F = y;
            return result;
        }

        private static SvgMatrix Scale(double x, double y)
        {
            return new SvgMatrix { A = x, D = y };
        }

        private static bool AlmostEqual(SvgPoint a, SvgPoint b)
        {
            return Math.Abs(a.X - b.X) < 1e-8 && Math.Abs(a.Y - b.Y) < 1e-8;
        }

        private static string ElementLabel(XmlElement element)
        {
            var id = element.GetAttribute("id");
            return string.IsNullOrEmpty(id) ? string.Empty : "#" + id;
        }

        private void Warn(string warning)
        {
            if (_warningSet.Add(warning))
            {
                _drawing.Warnings.Add(warning);
            }
        }

        private static readonly Dictionary<string, SvgColor> NamedColors =
            new Dictionary<string, SvgColor>(StringComparer.OrdinalIgnoreCase)
            {
                { "black", new SvgColor { R = 0, G = 0, B = 0 } },
                { "white", new SvgColor { R = 255, G = 255, B = 255 } },
                { "red", new SvgColor { R = 255, G = 0, B = 0 } },
                { "green", new SvgColor { R = 0, G = 128, B = 0 } },
                { "blue", new SvgColor { R = 0, G = 0, B = 255 } },
                { "yellow", new SvgColor { R = 255, G = 255, B = 0 } },
                { "cyan", new SvgColor { R = 0, G = 255, B = 255 } },
                { "magenta", new SvgColor { R = 255, G = 0, B = 255 } },
                { "gray", new SvgColor { R = 128, G = 128, B = 128 } },
                { "grey", new SvgColor { R = 128, G = 128, B = 128 } },
                { "orange", new SvgColor { R = 255, G = 165, B = 0 } },
                { "purple", new SvgColor { R = 128, G = 0, B = 128 } },
                { "brown", new SvgColor { R = 165, G = 42, B = 42 } },
                { "transparent", null }
            };
    }
}
