using System.Collections.Generic;
using System.Text.RegularExpressions;
using Autodesk.AutoCAD.DatabaseServices;

namespace CadPlugins.LandscapeCad
{
    internal static class YidaPlant
    {
        // WblockCloneObjects can mangle both the symbol name and registered application names.
        private static readonly Regex ClonePrefix = new Regex(@"^(?:\$[0-9]+\$)+");

        internal static PlantLegend Read(BlockTableRecord block)
        {
            var fields = new Dictionary<string,string>();
            using (var data = block.XData)
            {
                if (data == null) return null;
                string key = null;
                foreach (TypedValue value in data)
                {
                    if (value.TypeCode == 1001)
                        key = ClonePrefix.Replace((string)value.Value, "");
                    else if (key != null && value.TypeCode == 1000)
                    {
                        fields[key] = (string)value.Value;
                        key = null;
                    }
                }
            }
            string Field(string name) => fields.TryGetValue(name, out var value) ? value : "";
            bool Flag(string name) => Regex.IsMatch(Field(name).Trim(), @"^(1|是|有|true|√|" + name + ")$", RegexOptions.IgnoreCase);
            var form = Field("形态");
            var foliage = Field("类别");
            var herbOrVine = form == "藤本" || form == "草本";
            if ((!herbOrVine && form != "乔木" && form != "灌木" && form != "球形") ||
                (!herbOrVine && foliage != "常绿" && foliage != "落叶") || !fields.ContainsKey("冠幅")) return null;
            return new PlantLegend
            {
                Name = ClonePrefix.Replace(block.Name, ""), Form = form, Foliage = foliage,
                Conifer = Flag("针叶"), FrameworkTree = Flag("骨干") || Flag("骨干树种"), ColoredFoliage = Flag("色叶"),
                Latin = Field("拉丁名"), Diameter = Field("胸径"), Height = Field("高度"),
                Crown = Field("冠幅"), Unit = string.IsNullOrWhiteSpace(Field("单位")) ? "株" : Field("单位"),
                Notes = Field("备注")
            };
        }
    }
}
