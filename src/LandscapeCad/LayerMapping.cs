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
        internal LayerTemplate Copy(string name)=>new LayerTemplate{Name=name,Rows=Rows.Select(r=>r.Copy()).ToList()};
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
        private static readonly string[] Retired={"绿化-苗木表","图库-图块","铺装-材料表","出图-目录"};
        internal static string DefaultName(string role)=>
            role==Index?"DIM_IDEN":role==Symbol?"DIM_SYMB":"-0LS "+role;
        private const string Key="LANDSCAPECAD_LAYERS_V1";
        private static readonly ConditionalWeakTable<Transaction,Dictionary<string,LayerBinding>> Cache=
            new ConditionalWeakTable<Transaction,Dictionary<string,LayerBinding>>();

        internal static LayerTemplate Defaults(short edgeColor)
        {
            var profile=new LayerTemplate();
            void Row(string role,int rgb)=>profile.Rows.Add(new LayerBinding{Role=role,Target=DefaultName(role),Color=rgb});
            Row("绿化-常绿乔木",0x00CC99); Row("绿化-落叶乔木",0xBFFF00);
            Row("绿化-常绿灌木",0x00CC00); Row("绿化-落叶灌木",0xFF00FF);
            Row("绿化-球",0x7FCC66); Row("绿化-坐标点",0xFFFFFF);
            Row("绿化-乔木标注",0xCC0000); Row("绿化-灌木标注",0xFF00FF); Row("绿化-球标注",0xFF00FF);
            Row("绿化-地被线",0x7FCC66); Row("绿化-草坪线",0x7FCC66);
            Row("绿化-地被线填充",0x848484); Row("绿化-地被线标注",0xFF00FF);
            Row("绿化-提取封闭线",0xFF0000);
            Row("铺装-填充",0x848484); Row("铺装-分割线",-107);
            Row("铺装-边界",0xFFFFFF); Row("铺装-标注",0xFFFFFF);
            Row(Index,-103); Row(Symbol,-103);
            Row(GridDrawing.Minor,-108); Row(GridDrawing.Major,-107); Row(GridDrawing.Labels,-107);
            Row(Edge,-100-edgeColor);
            profile.Rows.Last().Pattern=PavingModule.EdgeType;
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
                        row.Target=DefaultName(row.Role);
            }
            var old=rows.ToDictionary(r=>r.Role);
            template.Rows=defaults.Rows.Select(r=>old.TryGetValue(r.Role,out var existing)?existing:r.Copy()).ToList();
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
                var root=(DBDictionary)t.GetObject(db.NamedObjectsDictionaryId,OpenMode.ForRead);
                if(!root.Contains(Key)) return new Dictionary<string,LayerBinding>();
                var data=Load(db,t);
                return data.Templates[data.Active].Rows.ToDictionary(r=>r.Role);
            });
        }
        internal static LayerBinding Get(Database db,Transaction tx,string role)=>
            Read(db,tx).TryGetValue(role,out var value)?value:null;
        internal static string Name(Database db,Transaction tx,string role)=>Get(db,tx,role)?.Target??DefaultName(role);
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
                    .Select(id=>((LinetypeTableRecord)tx.GetObject(id,OpenMode.ForRead)).Name).ToArray();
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
