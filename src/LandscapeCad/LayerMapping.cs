using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Runtime;
using CadApp=Autodesk.AutoCAD.ApplicationServices.Application;

namespace CadPlugins.LandscapeCad
{
    public sealed class LayerBinding
    {
        public string Role {get;set;}
        public string Target {get;set;}
        public int Color {get;set;}
        public string Pattern {get;set;}="Continuous";
        public int Weight {get;set;}=-3;
        public bool EditStyle {get;set;}
        internal LayerBinding Copy()=> (LayerBinding)MemberwiseClone();
        internal bool SameStyle(LayerBinding other)=>Color==other.Color && Weight==other.Weight &&
            string.Equals(Pattern,other.Pattern,StringComparison.OrdinalIgnoreCase);
    }

    public sealed class LayerTemplate
    {
        public string Name {get;set;}="默认配置";
        public List<LayerBinding> Rows {get;set;}=new List<LayerBinding>();
        public int PresetVersion {get;set;}
        internal LayerTemplate Copy(string name)=>new LayerTemplate{Name=name,PresetVersion=PresetVersion,Rows=Rows.Select(r=>r.Copy()).ToList()};
    }

    public sealed class LayerProfiles
    {
        public List<LayerTemplate> Templates {get;set;}=new List<LayerTemplate>();
        public int Active {get;set;}
    }

    internal static class LayerMapping
    {
        internal const string Edge="铺装-控制边界";
        internal const string Index="出图-索引", Symbol="出图-符号";
        internal const string PavingFill="0L-Hatch 填充", PavingLines="0L-Pave 铺装图案";
        internal const string GridDash="DASH";
        private static readonly string[] Retired={"绿化-苗木表","图库-图块","铺装-材料表","出图-目录"};
        private const string Key="LANDSCAPECAD_LAYERS_V1";
        private static readonly ConditionalWeakTable<Transaction,Dictionary<string,LayerBinding>> Cache=
            new ConditionalWeakTable<Transaction,Dictionary<string,LayerBinding>>();

        internal static LayerTemplate Defaults(short edgeColor)
        {
            var profile=new LayerTemplate{Name="JUND 2023",PresetVersion=1};
            // Keep indexed colours as ACI for colour-dependent plot styles. Weight is in 0.01 mm.
            void Row(string role,int aci,string target=null,int weight=-3,string pattern="Continuous")=>
                profile.Rows.Add(new LayerBinding{Role=role,Target=target??"-0LS "+role,
                    Color=-100-aci,Weight=weight,Pattern=pattern});
            Row("绿化-常绿乔木",122); Row("绿化-落叶乔木",60);
            Row("绿化-常绿灌木",92); Row("绿化-落叶灌木",210);
            Row("绿化-球",83); Row("绿化-坐标点",7);
            Row("绿化-乔木标注",12,weight:25); Row("绿化-灌木标注",210,weight:25); Row("绿化-球标注",6,weight:25);
            Row("绿化-地被线",83); Row("绿化-草坪线",83);
            Row("绿化-地被线填充",252,weight:25); Row("绿化-地被线标注",6,weight:25);
            Row("绿化-提取封闭线",10);
            Row("铺装-填充",8,PavingFill); Row("铺装-分割线",142,PavingLines);
            Row("铺装-边界",4,"0L-Border 景观边线"); Row("铺装-标注",3,"DIM_LEAD");
            Row(Index,3,"DIM_IDEN"); Row(Symbol,3,"DIM_SYMB");
            Row(GridDrawing.Minor,9,"Grid",pattern:GridDash);
            Row(GridDrawing.Major,7,"DIM_COOR_GRID"); Row(GridDrawing.Labels,3,"DIM_COOR");
            Row(Edge,edgeColor,pattern:PavingModule.EdgeType);
            return profile;
        }

        internal static void Upgrade(LayerTemplate template,LayerTemplate defaults)
        {
            if(template?.Rows==null) return;
            if(template.Rows.Any(r=>r==null))throw new InvalidOperationException("图层模板含有空行。");
            var rows=template.Rows.Where(r=>!Retired.Contains(r.Role)).ToList();
            var roles=rows.Select(r=>r.Role);
            var current=defaults.Rows.Select(r=>r.Role);
            var legacy=current.Except(new[]{GridDrawing.Minor,GridDrawing.Major,GridDrawing.Labels});
            if(!roles.SequenceEqual(current) && !roles.SequenceEqual(legacy) &&
                !roles.SequenceEqual(legacy.Where(role=>role!=Index && role!=Symbol)))return;
            if(rows.Count!=template.Rows.Count)
            {
                // Only old templates had dedicated table rows. A newly chosen -0LS target must survive a reload.
                foreach(var row in rows.Where(r=>r.Role==Index || r.Role==Symbol))
                    if(string.Equals(row.Target,"-0LS "+row.Role,StringComparison.OrdinalIgnoreCase))
                        row.Target=defaults.Rows.Single(r=>r.Role==row.Role).Target;
            }
            var old=rows.ToDictionary(r=>r.Role);
            template.Rows=defaults.Rows.Select(r=>{
                if(!old.TryGetValue(r.Role,out var existing))return r.Copy();
                // Only migrate untouched legacy assignments once. A later explicit -0LS mapping is intentional.
                if(template.PresetVersion<defaults.PresetVersion && !existing.EditStyle &&
                    r.Role!=Index && r.Role!=Symbol && r.Role!=Edge && existing.Target=="-0LS "+r.Role)
                    return r.Copy();
                return existing;
            }).ToList();
            template.PresetVersion=Math.Max(template.PresetVersion,defaults.PresetVersion);
        }

        internal static LayerProfiles Load(Database db,Transaction tx)
        {
            var root=(DBDictionary)tx.GetObject(db.NamedObjectsDictionaryId,OpenMode.ForRead);
            var data=Drawing.Read<LayerProfiles>(root,Key,tx);
            var defaults=Defaults(Drawing.ReadSettings(db,tx).PavingEdgeColor);
            if(data!=null)
            {
                foreach(var template in data.Templates) Upgrade(template,defaults);
                return data;
            }
            return new LayerProfiles{Templates={defaults}};
        }

        private static Dictionary<string,LayerBinding> Read(Database db,Transaction tx)
        {
            return Cache.GetValue(tx,t=>{
                var data=Load(db,t);
                return data.Templates[data.Active].Rows.ToDictionary(r=>r.Role);
            });
        }
        internal static LayerBinding Get(Database db,Transaction tx,string role)=>
            Read(db,tx).TryGetValue(role,out var value)?value:null;
        internal static string Name(Database db,Transaction tx,string role)=>Get(db,tx,role)?.Target??"-0LS "+role;
        internal static bool IsPlantLayer(Database db,Transaction tx,string layer)=>
            Read(db,tx).Values.Any(b=>string.Equals(layer,b.Target,StringComparison.OrdinalIgnoreCase) &&
                new[]{"绿化-常绿乔木","绿化-落叶乔木","绿化-常绿灌木","绿化-落叶灌木","绿化-球"}.Contains(b.Role));
        internal static bool IsPointLabel(Database db,Transaction tx,string layer)=>
            new[]{"绿化-乔木标注","绿化-灌木标注","绿化-球标注"}.Any(s=>layer=="-0LS "+s ||
                string.Equals(layer,Name(db,tx,s),StringComparison.OrdinalIgnoreCase));
        internal static bool IsControl(Entity entity,Transaction tx)=>
            entity.Layer==PavingModule.EdgeLayer || entity.Linetype==PavingModule.EdgeType ||
            string.Equals(entity.Layer,Name(entity.Database,tx,Edge),StringComparison.OrdinalIgnoreCase);

        internal static LayerBinding Describe(LayerTableRecord layer,Transaction tx)
        {
            using(var color=layer.Color)
                return new LayerBinding{Target=layer.Name,Color=PointScheduleData.ColorValue(color),
                    Pattern=((LinetypeTableRecord)tx.GetObject(layer.LinetypeObjectId,OpenMode.ForRead)).Name,
                    Weight=(int)layer.LineWeight};
        }

        internal static void SetStyle(Database db,Transaction tx,LayerTableRecord layer,LayerBinding binding)
        {
            var types=(LinetypeTable)tx.GetObject(db.LinetypeTableId,OpenMode.ForRead);
            if(binding.Pattern==GridDash && !types.Has(GridDash))
            {
                if(!types.IsWriteEnabled)types.UpgradeOpen();
                var dash=new LinetypeTableRecord{Name=GridDash,AsciiDescription="Dashed __ __ __",PatternLength=.35,NumDashes=2};
                dash.SetDashLengthAt(0,.25);
                dash.SetDashLengthAt(1,-.10);
                types.Add(dash);
                tx.AddNewlyCreatedDBObject(dash,true);
            }
            if(!types.Has(binding.Pattern) || types[binding.Pattern]==db.ByBlockLinetype || types[binding.Pattern]==db.ByLayerLinetype)
                throw new InvalidOperationException("当前图纸未加载可用线型 "+binding.Pattern+"，请调整 "+binding.Role);
            if((binding.Color<0 && (binding.Color< -355 || binding.Color> -101)) || binding.Color>0xFFFFFF ||
                !Enum.IsDefined(typeof(LineWeight),binding.Weight) || binding.Weight<0 && binding.Weight!=-3)
                throw new InvalidOperationException("颜色或线宽无效，检查 "+binding.Role);
            if(!layer.IsWriteEnabled) layer.UpgradeOpen();
            using(var color=new PointScheduleData{TextColor=binding.Color}.CreateColor()) layer.Color=color;
            layer.LinetypeObjectId=types[binding.Pattern];
            layer.LineWeight=(LineWeight)binding.Weight;
        }

        internal static void Apply(Database db,Transaction tx,LayerProfiles data)
        {
            var settings=Drawing.ReadSettings(db,tx);
            var active=data.Templates[data.Active];
            var defaults=Defaults(settings.PavingEdgeColor);
            if(!active.Rows.Select(r=>r.Role).SequenceEqual(defaults.Rows.Select(r=>r.Role)))
                throw new InvalidOperationException("图层模板的用途不完整。");
            foreach(var row in active.Rows)
            {
                if(string.IsNullOrWhiteSpace(row.Target)) throw new InvalidOperationException(row.Role+" 未指定图层。");
                row.Target=row.Target.Trim();
                SymbolUtilityServices.ValidateSymbolName(row.Target,false);
            }
            var table=(LayerTable)tx.GetObject(db.LayerTableId,OpenMode.ForRead);
            foreach(var group in active.Rows.GroupBy(r=>r.Target,StringComparer.OrdinalIgnoreCase))
            {
                var chosen=group.FirstOrDefault(r=>r.EditStyle)??group.First();
                if(group.Any(r=>r.Role==Edge) && group.Count()!=1 ||
                    chosen.Role!=Edge && group.Key.Equals(PavingModule.EdgeLayer,StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("铺装控制边界必须使用独立的不打印图层。");
                if(group.Any(r=>r.EditStyle && !r.SameStyle(chosen)))
                    throw new InvalidOperationException(group.Key+" 对应的多项样式不一致。");
                if(table.Has(group.Key))
                {
                    var existing=(LayerTableRecord)tx.GetObject(table[group.Key],OpenMode.ForRead);
                    if(existing.IsDependent || existing.IsLocked || existing.IsOff || existing.IsFrozen)
                        throw new InvalidOperationException("图层不可用，请解锁、打开、解冻或重新指定 "+group.Key);
                    if(chosen.Role==Edge && existing.IsPlottable)
                        throw new InvalidOperationException("控制边界请指定不打印图层。");
                }
            }
            var root=(DBDictionary)tx.GetObject(db.NamedObjectsDictionaryId,OpenMode.ForRead);
            Drawing.Write(root,Key,data,tx);
            Cache.Remove(tx);
            foreach(var group in active.Rows.GroupBy(r=>r.Target,StringComparer.OrdinalIgnoreCase))
            {
                var row=group.FirstOrDefault(r=>r.EditStyle)??group.First();
                if(row.Role==Edge) { PavingModule.EdgeStyle(db,tx,settings,out _); continue; }
                if(!table.Has(row.Target)) Drawing.Layer(db,tx,row.Role,row.Color);
                else if(row.EditStyle)
                    SetStyle(db,tx,(LayerTableRecord)tx.GetObject(table[row.Target],OpenMode.ForRead),row);
            }
        }
    }

    public sealed partial class Commands
    {
        [CommandMethod("LANDCAD_LAYERS",CommandFlags.Modal)]
        public void ManageLayers()=>Run((doc,db,ed)=>{
            LayerProfiles profiles;
            LayerTemplate defaults;
            LayerBinding[] available;
            string[] patterns;
            using(var tx=db.TransactionManager.StartOpenCloseTransaction())
            {
                profiles=LayerMapping.Load(db,tx);
                defaults=LayerMapping.Defaults(Drawing.ReadSettings(db,tx).PavingEdgeColor);
                available=((LayerTable)tx.GetObject(db.LayerTableId,OpenMode.ForRead)).Cast<ObjectId>()
                    .Select(id=>(LayerTableRecord)tx.GetObject(id,OpenMode.ForRead)).Where(l=>!l.IsDependent)
                    .Select(l=>LayerMapping.Describe(l,tx)).OrderBy(r=>r.Target).ToArray();
                patterns=((LinetypeTable)tx.GetObject(db.LinetypeTableId,OpenMode.ForRead)).Cast<ObjectId>()
                    .Where(id=>id!=db.ByBlockLinetype && id!=db.ByLayerLinetype)
                    .Select(id=>((LinetypeTableRecord)tx.GetObject(id,OpenMode.ForRead)).Name)
                    .Concat(new[]{LayerMapping.GridDash}).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            }
            using(var form=new LayerManagerForm(profiles,defaults,available,patterns))
            {
                while(CadApp.ShowModalDialog(form)==System.Windows.Forms.DialogResult.OK)
                {
                    try
                    {
                        using(var tx=db.TransactionManager.StartTransaction())
                        {
                            LayerMapping.Apply(db,tx,profiles);
                            tx.Commit();
                        }
                        ed.WriteMessage("\n已应用图层模板「"+profiles.Templates[profiles.Active].Name+"」，已有图元保持原图层。");
                        break;
                    }
                    catch(System.Exception ex){form.DialogResult=System.Windows.Forms.DialogResult.None;form.Error(ex.Message);}
                }
            }
        },false);
    }
}
