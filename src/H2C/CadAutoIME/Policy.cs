using System;
using System.Collections.Generic;
using System.Globalization;

namespace CadAutoIME
{
    public enum InputMode { English, Chinese }
    public enum PromptKind { None, String, Numeric, Point, Selection, Keyword }

    // Pure policy: no AutoCAD, COM, HWND or file dependencies. Never stores entered text.
    public sealed class InputContext
    {
        public string Command = "";
        public PromptKind Prompt;
        public bool ChineseStringPrompt;
        public bool InPlaceEditor;
        public bool DrawingFocus;
        public bool CommandFocus;
        public bool Editable;
        public bool Numeric;
        public string Container = "";
        public string Field = "";
    }

    public static class InputPolicy
    {
        public static InputMode Classify(InputContext c)
        {
            if (c.Numeric) return InputMode.English;
            if (c.InPlaceEditor && c.DrawingFocus) return InputMode.Chinese;
            if ((c.CommandFocus || c.DrawingFocus) && c.Prompt == PromptKind.String && c.ChineseStringPrompt)
                return InputMode.Chinese;
            if (!c.Editable) return InputMode.English;
            if ((c.Container == "tangent-annotation" || c.Container == "tangent-inline") && c.Field == "content") return InputMode.Chinese;
            if (c.Container == "layer" && c.Field == "name") return InputMode.Chinese;
            if ((c.Container == "block" || c.Container == "rename") && c.Field == "name") return InputMode.Chinese;
            if (c.Container == "attribute" && c.Field == "value") return InputMode.Chinese;
            if (c.Container == "properties" && c.Field == "content") return InputMode.Chinese;
            return InputMode.English;
        }

        public static string NormalizeCommand(string command)
        {
            return (command ?? "").TrimStart('_', '.', '\'').ToUpperInvariant();
        }

        public static bool IsChinesePrompt(string command, string message)
        {
            string c = NormalizeCommand(command);
            string m = (message ?? "").ToLowerInvariant();
            if (ContainsAny(m,"样式", "style", "文件", "file name", "filename", "路径", "path")) return false;
            // A string prompt alone is NOT evidence that Chinese is wanted (paths,
            // expressions, style names, command keywords also use GetString).
            if (c == "TEXT" || c == "DTEXT" || c == "-TEXT" || c == "-MTEXT")
                return ContainsAny(m, "输入文字", "输入文本", "enter text", "text:", "文字:", "文字：");
            if (c.StartsWith("DIM", StringComparison.Ordinal) || c == "-DIMENSION" || c == "MLEADER" || c == "QLEADER")
                return ContainsAny(m, "标注文字", "注释文字", "注释文本", "dimension text", "annotation text", "enter text");
            if (c == "-LAYER" || c == "LAYER")
                return ContainsAny(m, "新图层", "要创建的图层", "new layer", "layer name");
            if (c == "-BLOCK" || c == "BLOCK" || c == "-WBLOCK")
                return ContainsAny(m, "块名", "块名称", "block name") && !ContainsAny(m, "文件", "file", "路径", "path");
            if (c == "-RENAME" || c == "RENAME")
                return ContainsAny(m, "新名称", "旧名称", "new name", "old name");
            if (c == "-ATTEDIT" || c == "ATTEDIT" || c == "-INSERT" || c == "INSERT")
                return ContainsAny(m, "属性值", "attribute value", "新值", "new value");
            return false;
        }

        internal static bool ContainsAny(string text, params string[] words)
        {
            foreach (string s in words) if (text.IndexOf(s, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return false;
        }

        internal static string FieldFromLabel(string label)
        {
            string s = (label ?? "").Trim().Replace("&", "").ToLowerInvariant();
            if (ContainsAny(s,"文件", "file", "搜索", "search", "路径", "path", "样式", "style", "字体", "font")) return "";
            if (ContainsAny(s,"高度", "height", "字高", "角度", "angle", "距离", "distance", "宽度", "width", "比例", "scale", "坐标", "position", "rotation")) return "numeric";
            if (ContainsAny(s,"新名称", "旧名称", "图层名", "块名", "new name", "old name", "block name", "layer name") ||
                s == "name" || s.StartsWith("name(") || s.StartsWith("name:") || s == "名称" || s.StartsWith("名称(") || s.StartsWith("名称（") || s.StartsWith("名称:")) return "name";
            if (s == "value" || s.StartsWith("value:") || s.StartsWith("value(") || s.StartsWith("值(") || s.StartsWith("值（") || s == "值" || s.StartsWith("值:") || ContainsAny(s,"属性值", "attribute value")) return "value";
            if (ContainsAny(s,"文字内容", "文本内容", "文字替代", "上标注文字", "下标注文字", "上标文字", "下标文字", "text contents", "text override") || s == "contents" || s == "内容") return "content";
            return "";
        }

        internal static string ContainerFromLabel(string label)
        {
            string s = (label ?? "").Trim();
            if (ContainsAny(s,"图层特性管理器", "Layer Properties Manager")) return "layer";
            if (s == "块定义" || s == "Block Definition" || s == "写块" || s == "Write Block") return "block";
            if (s == "重命名" || s == "Rename") return "rename";
            if (ContainsAny(s,"增强属性编辑器", "Enhanced Attribute Editor", "编辑属性", "Edit Attributes")) return "attribute";
            if (s == "特性" || s == "Properties") return "properties";
            return "";
        }
    }

    // Once per logical input location. Duplicate focus/IME notifications cannot
    // reactivate a scene after success or manual override.
    public sealed class SwitchSession
    {
        public string Key { get; private set; }
        public InputMode Target { get; private set; }
        public bool Pending { get; private set; }
        public bool Manual { get; private set; }
        public int Attempts { get; private set; }
        public long Started { get; private set; }
        public int Generation { get; private set; }
        public bool Enter(string key, InputMode target, long now)
        {
            if (Key == key && Target == target) return false;
            Key = key; Target = target; Pending = true; Manual = false;
            Attempts = 0; Started = now; Generation++; return true;
        }
        public bool CanAttempt(long now) { return Pending && !Manual && Attempts < 3 && now - Started <= 150; }
        public void Attempted() { Attempts++; }
        public void Complete() { Pending = false; }
        public void Override() { Manual = true; Pending = false; }
        public void Reset() { Key = null; Pending = false; Manual = false; Generation++; }
    }
}
