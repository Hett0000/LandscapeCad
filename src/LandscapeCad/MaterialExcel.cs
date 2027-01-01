using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Xml;
using System.Xml.Linq;

namespace CadPlugins.LandscapeCad
{
    internal static class MaterialExcel
    {
        private static readonly XNamespace sheet="http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        static readonly string[] Required={"类型","名称","颜色","饰面","规格","单位","备注"};
        internal static readonly string[] Headers={"类型","名称","颜色","饰面","规格","做法提示","单位","备注","索引色"};
        internal static string[] Values(MaterialVariant m)=>new[]{m.Type,m.Name,m.Color,m.Finish,m.Spec,
            m.MethodHint,m.Unit,m.Notes,m.ColorIndex>0?m.ColorIndex.ToString():""};

        internal static void Write(string path,IEnumerable<MaterialVariant> records)
        {
            var rows=new XElement(sheet+"sheetData");
            int n=0;
            foreach(var values in new[]{Headers}.Concat(records.Select(Values)))
            {
                n++;
                rows.Add(new XElement(sheet+"row",new XAttribute("r",n),
                    values.Select((v,c)=>PointScheduleExcel.Cell(v,c,n,n==1?1:0,false))));
            }
            var cols=new XElement(sheet+"cols",new[]{16,24,16,16,26,20,10,40,12}.Select((w,i)=>
                new XElement(sheet+"col",new XAttribute("min",i+1),new XAttribute("max",i+1),
                    new XAttribute("width",w),new XAttribute("customWidth",1))));
            var tab=new XElement(sheet+"worksheet",cols,rows,
                new XElement(sheet+"autoFilter",new XAttribute("ref","A1:I"+n)));
            var temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
            try
            {
                PointScheduleExcel.WriteWorkbook(temp,"物料管理库",tab);
                if(File.Exists(path)) File.Replace(temp,path,null);
                else File.Move(temp,path);
            }
            finally {if(File.Exists(temp)) File.Delete(temp);}
        }

        internal static MaterialVariant[] Read(string path)
        {
            using(var file=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite))
            using(var zip=new ZipArchive(file,ZipArchiveMode.Read))
            {
                XElement Part(string name)
                {
                    var entry=zip.GetEntry(name);
                    if(entry==null) return null;
                    using(var stream=entry.Open())
                    using(var reader=XmlReader.Create(stream,new XmlReaderSettings{
                        DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=16000000}))
                        return XElement.Load(reader);
                }
                string Text(XElement node)=>string.Concat(node.Descendants(sheet+"t").Select(t=>t.Value));
                var shared=Part("xl/sharedStrings.xml")?.Elements(sheet+"si").Select(Text).ToArray()??Array.Empty<string>();
                var data=Part("xl/worksheets/sheet1.xml")?.Element(sheet+"sheetData");
                if(data==null) throw new InvalidDataException("未找到物料工作表，请使用导出的 Excel 模板。");
                var rows=new List<MaterialVariant>();
                var columns=new Dictionary<string,string>();
                foreach(var row in data.Elements(sheet+"row"))
                {
                    var cells=new Dictionary<string,string>();
                    foreach(var cell in row.Elements(sheet+"c"))
                    {
                        var col=new string(((string)cell.Attribute("r")??"").TakeWhile(char.IsLetter).ToArray());
                        string type=(string)cell.Attribute("t"),value=(string)cell.Element(sheet+"v")??"";
                        if(type=="inlineStr") value=Text(cell);
                        if(type=="s")
                        {
                            if(!int.TryParse(value,out int i) || i<0 || i>=shared.Length)
                                throw new InvalidDataException("工作簿文字索引无效。");
                            value=shared[i];
                        }
                        if(type=="e" || cell.Element(sheet+"f")!=null && value.Length==0)
                            throw new InvalidDataException("请检查 Excel 单元格 "+(string)cell.Attribute("r")+" 的公式或改为文本。");
                        value=MaterialVariant.Clean(value);
                        if(value.Length>0) cells[col]=value;
                    }
                    if(cells.Count==0) continue;
                    if(columns.Count==0)
                    {
                        foreach(var pair in cells) columns[pair.Value=="面层"?"饰面":pair.Value]=pair.Key;
                        if(!Required.All(columns.ContainsKey)) throw new InvalidDataException("首行应包含 "+string.Join("、",Required)+"。");
                        continue;
                    }
                    string Get(string key)=>columns.TryGetValue(key,out var column)&&cells.TryGetValue(column,out var value)?value:"";
                    short aci=0;
                    if(Get("索引色")!=""&&(!short.TryParse(Get("索引色"),out aci)||aci<1||aci>255))
                        throw new InvalidDataException("第 "+(string)row.Attribute("r")+" 行索引色应为 1 到 255，或留空。");
                    var m=new MaterialVariant{Type=Get("类型"),Name=Get("名称"),Color=Get("颜色"),Finish=Get("饰面"),
                        Spec=Get("规格"),MethodHint=Get("做法提示"),ColorIndex=aci,Unit=Get("单位"),Notes=Get("备注")};
                    if(m.Type=="" || m.Name=="") throw new InvalidDataException("第 "+(string)row.Attribute("r")+" 行缺少类型或名称。");
                    rows.Add(m);
                }
                if(rows.Count==0) throw new InvalidDataException("没有可导入的物料。");
                return rows.ToArray();
            }
        }
    }
}
