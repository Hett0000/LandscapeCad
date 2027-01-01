using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Autodesk.AutoCAD.Colors;
using Autodesk.AutoCAD.DatabaseServices;

namespace CadPlugins.LandscapeCad
{
    public sealed class ProjectSettings
    {
        public string ProjectId { get; set; }
        public List<PlantLegend> Legends { get; set; } = new List<PlantLegend>();
        public List<GroundPlant> GroundPlants { get; set; } = new List<GroundPlant>();
        public string GroundOrder { get; set; } = "默认";
        public string[] GroundHeaders { get; set; }
        public bool[] GroundColumns { get; set; }
        public double MillimetersPerUnit { get; set; }
        public string LegendOrder { get; set; } = PlantLegend.DefaultSort;
        public double AlongSpacing { get; set; } = 4500;
        public double AlongOffset { get; set; } = 2000;
        public double Scale { get; set; } = 100;
        public double PaperTextHeight { get; set; } = 2.5;
        public double PaperTableHeight { get; set; }
        public string TextStyleName { get; set; }
        public string TableTextStyleName { get; set; }
        public string IndexTextStyleName { get; set; }
        public double IndexSheetRatio { get; set; } = .5;
        public bool IndexSheetOverflow { get; set; }
        public double IndexScaleHeight { get; set; } = 3.5;
        public bool AlignLabels { get; set; } = true;
        public bool LockLabelAngle { get; set; }
        public bool TextColorByLayer { get; set; }
        public bool TextMask { get; set; }
        public bool ShowTreeLabelUnits { get; set; }
        public bool ShowGroundCoverLabelUnits { get; set; } = true;
        public int GroundAreaPrecision { get; set; } = 1;
        public LabelArrow ArrowStyle { get; set; } = LabelArrow.Dot;
        public short LabelPathColor { get; set; } = 7;
        public short PavingEdgeColor { get; set; } = 151;
        public int PavingEdgeStyle { get; set; }
        public double PavingEdgeScale { get; set; } = 1;
        public double BedGapTolerance { get; set; } = 120;
        public int ReminderWidth { get; set; } = 5;
        public int ReminderOpacity { get; set; } = 50;
        public short ReminderColor { get; set; } = 1;
        internal double? TangentScale { get; set; }
        internal double ActiveScale => TangentScale ?? Scale;
        public double ModelTextHeight => PaperTextHeight * ActiveScale / MillimetersPerUnit;
        internal double ModelTableHeight => (PaperTableHeight > 0 ? PaperTableHeight : PaperTextHeight) * ActiveScale / MillimetersPerUnit;
        internal IEnumerable<PlantLegend> OrderedLegends() =>
            PlantLegend.Sort(Legends.OrderBy(r => r.DefaultOrder), LegendOrder);
    }

    public enum LabelPlacement { Standard, HorizontalTail, PickedText, ViewAligned }

    public sealed class DrawingItem
    {
        public string ProjectId { get; set; }
        public string Owner { get; set; }
        public string Role { get; set; }
        public string Code { get; set; }
        public string Name { get; set; }
        public string Unit { get; set; }
        public string Specification { get; set; }
        public string Latin { get; set; }
        public string Category { get; set; }
        public string Form { get; set; }
        public string Foliage { get; set; }
        public bool Conifer { get; set; }
        public bool FrameworkTree { get; set; }
        public bool ColoredFoliage { get; set; }
        public string Notes { get; set; }
        public PointScheduleData PointSchedule { get; set; }
        public MaterialVariant Material { get; set; }
        public List<MaterialVariant> MaterialRows { get; set; }
        public int MaterialLayout { get; set; }
        public MaterialNote MaterialNote { get; set; }
        public GroundPlant Ground { get; set; }
        public string GroundLabelMode { get; set; }
        public double GroundArea { get; set; }
        public double GroundLength { get; set; }
        public Dictionary<string, double> GroundTotals { get; set; }
        public Dictionary<string, double> GroundLengths { get; set; }
        public double Density { get; set; }
        public string[] Sources { get; set; }
        public string Hatch { get; set; }
        public BorderDesign Border { get; set; }
        public LinePatternDesign LineDesign { get; set; }
        public double LoftWidth { get; set; }
        public bool LoftMaxArc { get; set; }
        public double LoftGap { get; set; }
        public double LoftLength { get; set; }
        public LoftTile LoftTile { get; set; }
        public double[][] PavingLoops { get; set; }
        public double[][] EdgeCuts { get; set; }
        public double[][][] TrimRegions { get; set; }
        public double[][] PavingLines { get; set; }
        public string Pattern { get; set; }
        public double PatternScale { get; set; }
        public double PatternAngle { get; set; }
        public double? OriginX { get; set; }
        public double? OriginY { get; set; }
        public double AnchorZ { get; set; }
        public LabelPlacement LabelPlacement { get; set; }
        public bool CenterChain { get; set; }
        public int ArcSide { get; set; }
    }

    internal static class Drawing
    {
        private const string ProjectKey = "LANDSCAPECAD_PROJECT_V1";
        private const string EntityKey = "LANDSCAPECAD_ENTITY_V1";
        private static readonly ProjectJson Serializer = new ProjectJson();

        internal const string Point = "point";
        internal const string PlantArea = "plant-area";
        internal const string PavingArea = "paving-area";
        internal const string Temporary = "temporary";
        internal const string Label = "label";
        internal const string Table = "table";

        internal static ProjectSettings ReadSettings(Database db, Transaction tx)
        {
            var root = (DBDictionary)tx.GetObject(db.NamedObjectsDictionaryId, OpenMode.ForRead);
            var settings = Read<ProjectSettings>(root, ProjectKey, tx);
            if (settings != null) return settings;
            return new ProjectSettings { MillimetersPerUnit = Millimeters(db.Insunits) };
        }

        internal static void SaveSettings(Database db, Transaction tx, ProjectSettings settings)
        {
            if (string.IsNullOrEmpty(settings.ProjectId)) settings.ProjectId = Guid.NewGuid().ToString("N");
            var root = (DBDictionary)tx.GetObject(db.NamedObjectsDictionaryId, OpenMode.ForRead);
            Write(root, ProjectKey, settings, tx);
        }

        internal static double Millimeters(UnitsValue units)
        {
            switch (units)
            {
                case UnitsValue.Millimeters: return 1;
                case UnitsValue.Centimeters: return 10;
                case UnitsValue.Meters: return 1000;
                case UnitsValue.Inches: return 25.4;
                case UnitsValue.Feet: return 304.8;
                default: return 0;
            }
        }

        internal static DrawingItem PavingRecord(Entity entity, Transaction tx)
        {
            var item=GripRecord(entity,tx);
            return item?.Role==PavingArea ? item : null;
        }

        internal static DrawingItem GripRecord(Entity entity, Transaction tx)
        {
            if (!(entity is BlockReference block) || !PavingModule.Tagged(block)) return null;
            var definition = tx.GetObject(block.BlockTableRecord,OpenMode.ForRead);
            if (definition.ExtensionDictionary.IsNull) return null;
            var root = (DBDictionary)tx.GetObject(definition.ExtensionDictionary,OpenMode.ForRead);
            var item = Read<DrawingItem>(root,EntityKey,tx);
            if (item?.Role==LinePatternDesign.Role && item.LineDesign?.Path?.Length>=6) return item;
            return item?.Role == PavingArea && item.PavingLoops?.Length > 0 ? item : null;
        }

        // Keep module geometry on the anonymous definition. Both COPY and shallow
        // clones retain it, even when the reference has no extension dictionary.
        internal static void SavePaving(BlockReference block, DrawingItem item, Transaction tx, ProjectSettings settings)
        {
            var definition=tx.GetObject(block.BlockTableRecord,OpenMode.ForWrite);
            if (definition.ExtensionDictionary.IsNull) definition.CreateExtensionDictionary();
            item.ProjectId=settings.ProjectId;
            item.Owner=block.Handle.ToString();
            var root=(DBDictionary)tx.GetObject(definition.ExtensionDictionary,OpenMode.ForRead);
            Write(root,EntityKey,item,tx);
        }

        internal static DrawingItem ReadItem(Entity entity, Transaction tx, ProjectSettings settings)
        {
            if (entity is BlockReference block && PavingModule.Tagged(block)) return PavingRecord(block,tx);
            if (entity == null || settings.ProjectId == null || entity.ExtensionDictionary.IsNull) return null;
            var root = (DBDictionary)tx.GetObject(entity.ExtensionDictionary, OpenMode.ForRead);
            var item = Read<DrawingItem>(root, EntityKey, tx);
            if (item == null || item.ProjectId != settings.ProjectId) return null;
            // Material labels have no external geometry links. A same-drawing COPY is independent.
            if (entity is MLeader && item.Role == Label && item.Material != null) return item;
            return item.Role == Point || item.Owner == entity.Handle.ToString() ? item : null;
        }

        internal static void SaveItem(Entity entity, DrawingItem item, Transaction tx, ProjectSettings settings)
        {
            if (!entity.IsWriteEnabled) entity.UpgradeOpen();
            if (entity.ExtensionDictionary.IsNull) entity.CreateExtensionDictionary();
            item.ProjectId = settings.ProjectId;
            item.Owner = entity.Handle.ToString();
            var root = (DBDictionary)tx.GetObject(entity.ExtensionDictionary, OpenMode.ForRead);
            Write(root, EntityKey, item, tx);
        }

        internal static T Read<T>(DBDictionary dictionary, string key, Transaction tx) where T : class
        {
            if (!dictionary.Contains(key)) return null;
            var record = (Xrecord)tx.GetObject(dictionary.GetAt(key), OpenMode.ForRead);
            using (var data = record.Data)
            {
                if (data == null) throw new InvalidOperationException("图纸中的景观记录为空。");
                var encoded = string.Concat(data.Cast<TypedValue>().Select(v => (string)v.Value));
                return Serializer.Deserialize<T>(Encoding.UTF8.GetString(Convert.FromBase64String(encoded)));
            }
        }

        internal static void Write(DBDictionary dictionary, string key, object value, Transaction tx)
        {
            Xrecord record;
            if (dictionary.Contains(key))
                record = (Xrecord)tx.GetObject(dictionary.GetAt(key), OpenMode.ForWrite);
            else
            {
                if (!dictionary.IsWriteEnabled) dictionary.UpgradeOpen();
                record = new Xrecord();
                dictionary.SetAt(key, record);
                tx.AddNewlyCreatedDBObject(record, true);
            }
            var text = Convert.ToBase64String(Encoding.UTF8.GetBytes(Serializer.Serialize(value)));
            var parts = new List<TypedValue>();
            for (var i = 0; i < text.Length; i += 240)
                parts.Add(new TypedValue((int)DxfCode.Text, text.Substring(i, Math.Min(240, text.Length - i))));
            using (var data = new ResultBuffer(parts.ToArray())) record.Data = data;
        }

        internal static BlockTableRecord CurrentSpace(Database db, Transaction tx) =>
            (BlockTableRecord)tx.GetObject(db.CurrentSpaceId,OpenMode.ForRead);

        internal static BlockTableRecord Model(Database db, Transaction tx)
        {
            var blocks = (BlockTable)tx.GetObject(db.BlockTableId, OpenMode.ForRead);
            return (BlockTableRecord)tx.GetObject(blocks[BlockTableRecord.ModelSpace], OpenMode.ForRead);
        }

        internal static Entity Find(Database db, Transaction tx, string handle, ObjectId owner)
        {
            if (!long.TryParse(handle, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var value)) return null;
            if (!db.TryGetObjectId(new Handle(value), out var id) || id.IsErased || !id.IsValid) return null;
            var entity = tx.GetObject(id, OpenMode.ForRead, false) as Entity;
            return entity != null && entity.OwnerId == owner ? entity : null;
        }

        internal static Entity Append(BlockTableRecord space, Transaction tx, Entity entity, ObjectId layer)
        {
            if (!space.IsWriteEnabled) space.UpgradeOpen();
            space.AppendEntity(entity);
            tx.AddNewlyCreatedDBObject(entity, true);
            entity.LayerId = layer;
            return entity;
        }

        internal static void AppendBlock(BlockTableRecord space, Transaction tx, BlockReference reference, ObjectId layer)
        {
            Append(space, tx, reference, layer);
            var definition = (BlockTableRecord)tx.GetObject(reference.BlockTableRecord, OpenMode.ForRead);
            if (!definition.HasAttributeDefinitions) return;
            foreach (ObjectId id in definition)
            {
                if (!(tx.GetObject(id, OpenMode.ForRead, false) is AttributeDefinition attribute) || attribute.Constant) continue;
                var value = new AttributeReference();
                value.SetAttributeFromBlock(attribute, reference.BlockTransform);
                value.TextString = attribute.TextString;
                reference.AttributeCollection.AppendAttribute(value);
                tx.AddNewlyCreatedDBObject(value, true);
            }
        }

        internal static bool IsLocked(Entity entity, Transaction tx) =>
            ((LayerTableRecord)tx.GetObject(entity.LayerId, OpenMode.ForRead)).IsLocked;

        internal static ObjectId Layer(Database db, Transaction tx, string suffix, int rgb)
        {
            var binding=LayerMapping.Get(db,tx,suffix);
            var name=binding?.Target??LayerMapping.DefaultName(suffix);
            var table = (LayerTable)tx.GetObject(db.LayerTableId, OpenMode.ForRead);
            if (!table.Has(name))
            {
                if (!table.IsWriteEnabled) table.UpgradeOpen();
                var layer = new LayerTableRecord
                {
                    Name = name,
                    Color = suffix==LayerMapping.Index || suffix==LayerMapping.Symbol
                        ? Color.FromColorIndex(Autodesk.AutoCAD.Colors.ColorMethod.ByAci,3)
                        : Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb),
                    IsPlottable = suffix != "绿化-临时闭合边界"
                };
                var id = table.Add(layer);
                tx.AddNewlyCreatedDBObject(layer, true);
                if(binding!=null) LayerMapping.SetStyle(db,tx,layer,binding);
                return id;
            }
            return AvailableLayer(tx,table[name],suffix);
        }

        internal static ObjectId ZeroLayer(Database db,Transaction tx)=>AvailableLayer(tx,db.LayerZero,null);

        private static ObjectId AvailableLayer(Transaction tx,ObjectId id,string suffix)
        {
            var existing = (LayerTableRecord)tx.GetObject(id, OpenMode.ForRead);
            var name=existing.Name;
            if (existing.IsDependent || existing.IsLocked || existing.IsOff || existing.IsFrozen)
                throw new InvalidOperationException("目标图层已锁定、关闭或冻结：" + name);
            if (suffix == "绿化-临时闭合边界" && existing.IsPlottable)
                throw new InvalidOperationException("请先将 " + name + " 设置为不打印。");
            return existing.ObjectId;
        }

        internal static ObjectId PointLayer(Database db, Transaction tx, string category)
        {
            switch (category)
            {
                case "UNKNOWN": return Layer(db, tx, "绿化-坐标点", 0xFFFFFF);
                case "ET": return Layer(db, tx, "绿化-常绿乔木", 0x00CC99);
                case "DT": return Layer(db, tx, "绿化-落叶乔木", 0xBFFF00);
                case "ES": return Layer(db, tx, "绿化-常绿灌木", 0x00CC00);
                case "DS": return Layer(db, tx, "绿化-落叶灌木", 0xFF00FF);
                default: return Layer(db, tx, "绿化-球", 0x7FCC66);
            }
        }

        internal static ObjectId LabelLayer(Database db, Transaction tx, DrawingItem item)
        {
            if (item.Role == PavingArea) return Layer(db, tx, "铺装-标注", 0xFFFFFF);
            if (item.Role == PlantArea) return Layer(db, tx, "绿化-地被线标注", 0xFF00FF);
            if (item.Category == "ET" || item.Category == "DT") return Layer(db, tx, "绿化-乔木标注", 0xCC0000);
            if (item.Category == "BALL") return Layer(db, tx, "绿化-球标注", 0xFF00FF);
            return Layer(db, tx, "绿化-灌木标注", 0xFF00FF);
        }
    }
}
