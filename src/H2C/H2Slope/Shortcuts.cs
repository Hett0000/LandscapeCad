using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;

namespace H2Slope
{
    internal static class Shortcuts
    {
        internal static readonly string[] Commands = { "H2SLOPE", "H2SPEDIT", "H2SPSET", "H2SPSCALE", "H2SPCHECK" };
        private static readonly string path = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "H2Slope", "aliases.txt");
        private static Dictionary<string, string> active;

        internal static string Find(string alias)
        {
            string command;
            return Current.TryGetValue(alias, out command) ? command : null;
        }

        private static Dictionary<string, string> Current
        {
            get
            {
                if (active == null)
                    active = Load(path);
                return active;
            }
        }

        private static Dictionary<string, string> Load(string location)
        {
            var lines = new string[Commands.Length];
            if (File.Exists(location))
            {
                try
                {
                    foreach (string line in File.ReadLines(location))
                    {
                        int split = line.IndexOf('=');
                        if (split <= 0)
                            continue;
                        int index = Array.IndexOf(Commands, line.Substring(0, split));
                        if (index >= 0)
                            lines[index] = line.Substring(split + 1);
                    }
                    return Parse(lines);
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                catch (SlopeFault) { }
            }
            return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }

        internal static Dictionary<string, string> Parse(string[] fields)
        {
            var aliases = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < Commands.Length; i++)
            {
                foreach (string alias in (fields[i] ?? "").ToUpperInvariant()
                    .Split(new[] { ',', '，', ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    if (!Regex.IsMatch(alias, @"\A[A-Z][A-Z0-9_]{0,19}\z"))
                        throw new SlopeFault("命令别名须以英文字母开头，可包含字母、数字和下划线，最多 20 个字符。");
                    if (Array.IndexOf(Commands, alias) >= 0 || aliases.ContainsKey(alias))
                        throw new SlopeFault("命令别名重复或与插件命令同名：" + alias);
                    aliases.Add(alias, Commands[i]);
                }
            }
            return aliases;
        }
    }
}
