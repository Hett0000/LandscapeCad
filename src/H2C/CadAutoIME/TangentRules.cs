using System;

namespace CadAutoIME
{
    // T20 V9 / AutoCAD 2023 metadata captured from real edit controls.
    // A dialog name or a Tianzheng command alone never selects Chinese.
    internal static class TangentRules
    {
        internal static string DialogKind(string title)
        {
            string s=(title ?? "").Trim();
            if(s.StartsWith("编辑",StringComparison.Ordinal)) s=s.Substring(2);
            if(s == "引出标注") return "leader";
            if(s == "箭头引注") return "arrow";
            if(s == "做法标注") return "composing";
            if(s == "图名标注") return "drawing-name";
            return "";
        }
        internal static string Field(string dialogKind,int editId,int parentId)
        {
            if(editId == 1001) {
                if(dialogKind == "leader" && (parentId == 1032 || parentId == 1035)) return "content";
                if(dialogKind == "arrow" && (parentId == 1048 || parentId == 1103)) return "content";
                if(dialogKind == "drawing-name" && parentId == 1095) return "content";
            }
            if(dialogKind == "composing" && editId == 1023 && parentId == 0) return "content";
            return "";
        }
        internal static bool IsInline(string nativeClass,int editId,int style,string parentClass,int parentId,bool mdi)
        {
            return nativeClass.Equals("Edit",StringComparison.OrdinalIgnoreCase) && editId == 6000 &&
                (style & 4) != 0 && (style & (0x800 | 0x2000)) == 0 &&
                mdi && parentId == 59648 && parentClass.StartsWith("Afx:",StringComparison.Ordinal);
        }
    }
}
