using System;
using System.Linq;
using System.Web.Script.Serialization;
using LandscapeCad.Compatibility;
using CadPlugins.LandscapeCad;

internal static class HostTests
{
    private static int count;
    private static void Check(bool condition,string label)
    {
        if(!condition) throw new InvalidOperationException(label);
        Console.WriteLine("PASS "+label);
        count++;
    }
    public sealed class Record
    {
        public string Name { get; set; }
        public double Scale;
        [ScriptIgnore] public string Local { get; set; }
    }
    public static void Main()
    {
        var host=new Version(24,2,0,0);
        var versions=new[]{"23.1","24.0","24.1","24.2","24.3","25.0","25.1"};
        for(int i=0;i<versions.Length;i++)
            Check(HostCatalog.Year(new Version(versions[i]))==(2020+i).ToString(),"R"+versions[i]);
        Check(HostCatalog.Year(new Version(24,9))==null,"unregistered release");
        Check(HostCatalog.ProfileKey(host)==@"Software\LandscapeCad\AutoCAD2023\Profiles\","legacy profile");
        Check(versions.Select(s=>HostCatalog.ProfileKey(new Version(s))).Distinct().Count()==7,"isolated profiles");
        Check(HostCatalog.StyleRoot(host,@"C:\Roaming")==@"C:\Roaming\Autodesk\AutoCAD 2023\R24.2","style fallback");
        Check(versions.All(s=>HostCatalog.SvgCandidate(new Version(s))) &&
            !HostCatalog.SvgCandidate(new Version(26,0)),"SVG version fence");
        const string hash="69D55D44AEF2914EA7E359B190EC2CA88AA5DC883089C9A44B02A996FDA0CCF2";
        Check(HostCatalog.Tangent(24,hash)=="T20 V9" && HostCatalog.Tangent(25,hash)==null,"kernel ABI");
        Check(HostCatalog.Tangent(24,"unknown")==null,"unknown kernel");
        Check(HostCatalog.Scale(150,1)==150 && HostCatalog.Scale(0.15,1000)==150,"paper ratio mm and m");
        Check(HostCatalog.Scale(0,1)==null && HostCatalog.Scale(double.NaN,1)==null &&
            HostCatalog.Scale(double.PositiveInfinity,1)==null,"invalid scale");
        var json=new ProjectJson();
        var item=new Record{Name="绿化 / A2",Scale=150,Local="hidden"};
        string old=new JavaScriptSerializer().Serialize(item);
        Check(old==json.Serialize(item) && !old.Contains("hidden"),"legacy field and attribute format");
        Check(json.Deserialize<Record>(old).Scale==150 && json.Deserialize<Record>(old).Name==item.Name,"legacy record");
        var worker=new ProjectJson(true);
        var large=new string('x',2200000);
        Check(worker.Deserialize<string>(worker.Serialize(large))==large,"large worker request");
        Console.WriteLine("TOTAL "+count+" PASS");
    }
}
