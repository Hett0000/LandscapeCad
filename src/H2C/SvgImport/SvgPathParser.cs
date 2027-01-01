using System;
using System.Collections.Generic;
using System.Globalization;

namespace CadPlugins.SvgImport
{
    internal sealed class SvgPathParser
    {
        private readonly List<string> _tokens;
        private int _index;
        private SvgPoint _current;
        private SvgPoint _subpathStart;
        private SvgPoint _lastCubicControl;
        private SvgPoint _lastQuadraticControl;
        private char _previousCommand;

        private SvgPathParser(string data)
        {
            _tokens = Tokenize(data);
        }

        public static IList<SvgSubpath> Parse(string data)
        {
            return new SvgPathParser(data ?? string.Empty).ParseInternal();
        }

        private IList<SvgSubpath> ParseInternal()
        {
            var paths = new List<SvgSubpath>();
            SvgSubpath path = null;
            char command = '\0';

            while (_index < _tokens.Count)
            {
                if (IsCommand(_tokens[_index]))
                {
                    command = _tokens[_index++][0];
                }
                else if (command == '\0')
                {
                    throw new FormatException("SVG path data must begin with a command.");
                }

                var relative = char.IsLower(command);
                var upper = char.ToUpperInvariant(command);
                if (upper == 'Z')
                {
                    if (path != null && !AlmostEqual(_current, _subpathStart))
                    {
                        path.Segments.Add(new SvgLineSegment(_current, _subpathStart));
                    }
                    if (path != null)
                    {
                        path.Closed = true;
                    }
                    _current = _subpathStart;
                    _previousCommand = command;
                    command = '\0';
                    continue;
                }

                if (!HasNumber())
                {
                    throw new FormatException("SVG path command has insufficient parameters: " + command);
                }

                switch (upper)
                {
                    case 'M':
                    {
                        var point = ReadPoint(relative);
                        _current = point;
                        _subpathStart = point;
                        path = new SvgSubpath();
                        paths.Add(path);
                        command = relative ? 'l' : 'L';
                        while (HasNumber())
                        {
                            var end = ReadPoint(relative);
                            path.Segments.Add(new SvgLineSegment(_current, end));
                            _current = end;
                        }
                        break;
                    }
                    case 'L':
                        EnsurePath(path);
                        while (HasNumber())
                        {
                            var end = ReadPoint(relative);
                            path.Segments.Add(new SvgLineSegment(_current, end));
                            _current = end;
                        }
                        break;
                    case 'H':
                        EnsurePath(path);
                        while (HasNumber())
                        {
                            var x = ReadNumber();
                            var end = new SvgPoint(relative ? _current.X + x : x, _current.Y);
                            path.Segments.Add(new SvgLineSegment(_current, end));
                            _current = end;
                        }
                        break;
                    case 'V':
                        EnsurePath(path);
                        while (HasNumber())
                        {
                            var y = ReadNumber();
                            var end = new SvgPoint(_current.X, relative ? _current.Y + y : y);
                            path.Segments.Add(new SvgLineSegment(_current, end));
                            _current = end;
                        }
                        break;
                    case 'C':
                        EnsurePath(path);
                        while (HasNumber())
                        {
                            var c1 = ReadPoint(relative);
                            var c2 = ReadPoint(relative);
                            var end = ReadPoint(relative);
                            path.Segments.Add(new SvgCubicSegment(_current, c1, c2, end));
                            _current = end;
                            _lastCubicControl = c2;
                            _previousCommand = command;
                        }
                        break;
                    case 'S':
                        EnsurePath(path);
                        while (HasNumber())
                        {
                            var c1 = IsPrevious('C', 'S')
                                ? Reflect(_lastCubicControl, _current)
                                : _current;
                            var c2 = ReadPoint(relative);
                            var end = ReadPoint(relative);
                            path.Segments.Add(new SvgCubicSegment(_current, c1, c2, end));
                            _current = end;
                            _lastCubicControl = c2;
                            _previousCommand = command;
                        }
                        break;
                    case 'Q':
                        EnsurePath(path);
                        while (HasNumber())
                        {
                            var control = ReadPoint(relative);
                            var end = ReadPoint(relative);
                            path.Segments.Add(new SvgQuadraticSegment(_current, control, end));
                            _current = end;
                            _lastQuadraticControl = control;
                            _previousCommand = command;
                        }
                        break;
                    case 'T':
                        EnsurePath(path);
                        while (HasNumber())
                        {
                            var control = IsPrevious('Q', 'T')
                                ? Reflect(_lastQuadraticControl, _current)
                                : _current;
                            var end = ReadPoint(relative);
                            path.Segments.Add(new SvgQuadraticSegment(_current, control, end));
                            _current = end;
                            _lastQuadraticControl = control;
                            _previousCommand = command;
                        }
                        break;
                    case 'A':
                        EnsurePath(path);
                        while (HasNumber())
                        {
                            var rx = ReadNumber();
                            var ry = ReadNumber();
                            var rotation = ReadNumber();
                            var largeArc = ReadNumber() != 0.0;
                            var sweep = ReadNumber() != 0.0;
                            var end = ReadPoint(relative);
                            path.Segments.Add(new SvgArcSegment(_current, rx, ry, rotation, largeArc, sweep, end));
                            _current = end;
                        }
                        break;
                    default:
                        throw new FormatException("Unsupported SVG path command: " + command);
                }

                _previousCommand = command;
            }

            return paths;
        }

        private SvgPoint ReadPoint(bool relative)
        {
            var point = new SvgPoint(ReadNumber(), ReadNumber());
            return relative ? _current + point : point;
        }

        private double ReadNumber()
        {
            if (!HasNumber())
            {
                throw new FormatException("Expected a number in SVG path data.");
            }

            return double.Parse(_tokens[_index++], NumberStyles.Float, CultureInfo.InvariantCulture);
        }

        private bool HasNumber()
        {
            return _index < _tokens.Count && !IsCommand(_tokens[_index]);
        }

        private bool IsPrevious(char first, char second)
        {
            var value = char.ToUpperInvariant(_previousCommand);
            return value == first || value == second;
        }

        private static SvgPoint Reflect(SvgPoint point, SvgPoint center)
        {
            return center * 2.0 - point;
        }

        private static void EnsurePath(SvgSubpath path)
        {
            if (path == null)
            {
                throw new FormatException("SVG path draws before the first move command.");
            }
        }

        private static bool AlmostEqual(SvgPoint a, SvgPoint b)
        {
            return Math.Abs(a.X - b.X) < 1e-9 && Math.Abs(a.Y - b.Y) < 1e-9;
        }

        private static bool IsCommand(string token)
        {
            return token.Length == 1 && char.IsLetter(token[0]);
        }

        private static List<string> Tokenize(string data)
        {
            var result = new List<string>();
            var index = 0;
            while (index < data.Length)
            {
                var ch = data[index];
                if (char.IsWhiteSpace(ch) || ch == ',')
                {
                    index++;
                    continue;
                }

                if (char.IsLetter(ch))
                {
                    result.Add(ch.ToString());
                    index++;
                    continue;
                }

                var start = index;
                if (ch == '+' || ch == '-')
                {
                    index++;
                }

                var hasDigits = false;
                while (index < data.Length && char.IsDigit(data[index]))
                {
                    hasDigits = true;
                    index++;
                }

                if (index < data.Length && data[index] == '.')
                {
                    index++;
                    while (index < data.Length && char.IsDigit(data[index]))
                    {
                        hasDigits = true;
                        index++;
                    }
                }

                if (!hasDigits)
                {
                    throw new FormatException("Invalid SVG path token near: " + data.Substring(start, Math.Min(12, data.Length - start)));
                }

                if (index < data.Length && (data[index] == 'e' || data[index] == 'E'))
                {
                    index++;
                    if (index < data.Length && (data[index] == '+' || data[index] == '-'))
                    {
                        index++;
                    }
                    while (index < data.Length && char.IsDigit(data[index]))
                    {
                        index++;
                    }
                }

                result.Add(data.Substring(start, index - start));
            }

            return result;
        }
    }
}
