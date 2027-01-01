using System;
using System.Collections.Generic;
using System.IO;
using Autodesk.AutoCAD.DatabaseServices;

namespace CadPlugins.LandscapeCad
{
    // Captured from the active T20 V9 drawing. Store STYLE and _TCH values only.
    // AutoCAD resolves the SHX files through the host's own font search path.
    internal static class TangentTextStyles
    {
        internal const string Dimension="_TCH_DIM", Label="_TCH_LABEL", BigFont="gbcbig.shx";
        internal static readonly string[] Names={Dimension,Label};
        internal static string Font(string name) => string.Equals(name,Label,StringComparison.OrdinalIgnoreCase)
            ? "complex.shx" : "simplex.shx";
        internal static string Canonical(string name) => Array.Find(Names,n=>string.Equals(n,name,StringComparison.OrdinalIgnoreCase));

        internal sealed class Inspection
        {
            internal string Name,Current,Problem;
            internal bool Missing,Blocked;
            internal bool NeedsChange => !Blocked && (Missing || Problem.Length!=0);
            internal string Status => Blocked?"无法修复":Missing?"缺失":NeedsChange?"不一致":"一致";
        }

        static bool SameFont(string value,string expected)
        {
            var file=Path.GetFileName(value??"");
            return string.Equals(file,expected,StringComparison.OrdinalIgnoreCase) ||
                string.Equals(file,Path.GetFileNameWithoutExtension(expected),StringComparison.OrdinalIgnoreCase);
        }

        internal static Inspection Inspect(Database db,Transaction tx,string name)
        {
            if(Canonical(name)==null)throw new ArgumentException(nameof(name));
            var table=(TextStyleTable)tx.GetObject(db.TextStyleTableId,OpenMode.ForRead);
            if(!table.Has(name))return new Inspection{Name=name,Current="—",Missing=true,Problem="标注时自动创建"};
            var s=(TextStyleTableRecord)tx.GetObject(table[name],OpenMode.ForRead);
            if(s.IsDependent || s.IsShapeFile)
                return new Inspection{Name=name,Current="不可用",Blocked=true,Problem="外部参照或形文件"};
            var problems=new List<string>();
            if(!SameFont(s.FileName,Font(name)))problems.Add("主字体");
            if(!SameFont(s.BigFontFileName,BigFont))problems.Add("大字体");
            if(Math.Abs(s.XScale-1)>1e-8)problems.Add("宽度");
            if(Math.Abs(s.TextSize)>1e-8)problems.Add("字高");
            if(Math.Abs(s.ObliquingAngle)>1e-8)problems.Add("倾斜");
            if(s.IsVertical || s.FlagBits!=0)problems.Add("方向");
            using(var x=s.GetXDataForApplication("_TCH"))
            {
                var a=x?.AsArray();
                if(a==null || a.Length!=4 || a[1].TypeCode!=1040 || a[2].TypeCode!=1040 ||
                    a[3].TypeCode!=1070 || Math.Abs((double)a[1].Value-.85)>1e-8 ||
                    Math.Abs((double)a[2].Value-.6)>1e-8 || (short)a[3].Value!=7)
                    problems.Add("天正参数");
            }
            return new Inspection{Name=name,Current=Path.GetFileName(s.FileName)+" / "+Path.GetFileName(s.BigFontFileName),
                Problem=string.Join("、",problems)};
        }

        // Existing records always win during ordinary annotation. Only the repair
        // command passes replace=true. Never change TEXTSTYLE or replace a record ID.
        internal static ObjectId Ensure(Database db,Transaction tx,string name,bool replace=false)
        {
            name=Canonical(name)??throw new ArgumentException(nameof(name));
            var table=(TextStyleTable)tx.GetObject(db.TextStyleTableId,OpenMode.ForRead);
            TextStyleTableRecord s;
            if(table.Has(name))
            {
                s=(TextStyleTableRecord)tx.GetObject(table[name],OpenMode.ForRead);
                if(s.IsDependent || s.IsShapeFile)throw new InvalidOperationException(name+" 不是可用的本地文字样式。");
                if(!replace || !Inspect(db,tx,name).NeedsChange)return s.ObjectId;
                tx.GetObject(s.ObjectId,OpenMode.ForWrite);
            }
            else
            {
                tx.GetObject(table.ObjectId,OpenMode.ForWrite);
                s=new TextStyleTableRecord{Name=name,PriorSize=name==Dimension?350:300};
                table.Add(s);tx.AddNewlyCreatedDBObject(s,true);
            }
            s.FileName=Font(name);
            s.BigFontFileName=BigFont;
            s.TextSize=0;s.XScale=1;s.ObliquingAngle=0;s.FlagBits=0;s.IsVertical=false;
            var apps=(RegAppTable)tx.GetObject(db.RegAppTableId,OpenMode.ForRead);
            if(!apps.Has("_TCH"))
            {
                tx.GetObject(apps.ObjectId,OpenMode.ForWrite);
                var app=new RegAppTableRecord{Name="_TCH"};
                apps.Add(app);tx.AddNewlyCreatedDBObject(app,true);
            }
            using(var x=new ResultBuffer(new TypedValue(1001,"_TCH"),new TypedValue(1040,.85),
                new TypedValue(1040,.6),new TypedValue(1070,(short)7)))s.XData=x;
            return s.ObjectId;
        }
    }
}
