using System;
using System.Globalization;

using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;

namespace H2Slope
{
    internal static class Drawing
    {
        internal const string RelationKey = "H2_SLOPE";
        internal const string SettingsKey = "H2_SLOPE_SETTINGS";

        internal static ObjectId ModelSpace(Database db)
        {
            return SymbolUtilityServices.GetBlockModelSpaceId(db);
        }

        internal static Settings ReadSettings(Database db, Transaction tr)
        {
            var settings = new Settings();
            var dictionary = (DBDictionary)tr.GetObject(db.NamedObjectsDictionaryId, OpenMode.ForRead);
            if (!dictionary.Contains(SettingsKey))
                return null;
            var data = ReadRecord(tr, dictionary.GetAt(SettingsKey));
            if (!(data.Length == 9 && Equals(data[0].Value, (short)1)) &&
                !(data.Length == 10 && Equals(data[0].Value, (short)2)) &&
                !(data.Length == 11 && Equals(data[0].Value, (short)3)) &&
                !(data.Length == 15 && Equals(data[0].Value, (short)4)))
                throw new SlopeFault("无法读取当前图纸的坡度配置版本。");
            settings.DrawingId = (string)data[1].Value;
            settings.ModelM = (double)data[2].Value;
            settings.ElevationM = (double)data[3].Value;
            settings.RelativeZero = (short)data[4].Value == 1 ? (double?)data[5].Value : null;
            settings.Scale = (double)data[6].Value;
            settings.PaperMm = (double)data[7].Value;
            int flags = (short)data[8].Value;
            settings.Decimals = flags & 7;
            settings.ShowDistance = (flags & 8) != 0;
            settings.ShowLengthUnit = (flags & 64) == 0;
            settings.DatumMode = (flags >> 4) & 3;
            settings.TextStyle = data.Length >= 10 ? (string)data[9].Value : "";
            if (data.Length >= 11)
                settings.WidthFactor = (double)data[10].Value;
            if (data.Length == 15)
            {
                settings.Layer = (string)data[11].Value;
                settings.ArrowStyle = (short)data[12].Value;
                settings.ArrowMm = (double)data[13].Value;
                settings.Gap = (double)data[14].Value;
            }
            if (!settings.IsValid)
                throw new SlopeFault("坡度配置无效，请检查图纸。");
            return settings;
        }

        internal static void SaveSettings(Database db, Transaction tr, Settings settings)
        {
            var dictionary = (DBDictionary)tr.GetObject(db.NamedObjectsDictionaryId, OpenMode.ForRead);
            WriteRecord(tr, dictionary, SettingsKey, false,
                Short(4), Text(settings.DrawingId), Real(settings.ModelM), Real(settings.ElevationM),
                Short(settings.RelativeZero.HasValue ? 1 : 0), Real(settings.RelativeZero.GetValueOrDefault()),
                Real(settings.Scale), Real(settings.PaperMm),
                Short(settings.Decimals | (settings.ShowDistance ? 8 : 0) | settings.DatumMode << 4 |
                    (settings.ShowLengthUnit ? 0 : 64)),
                Text(settings.TextStyle), Real(settings.WidthFactor), Text(settings.Layer),
                Short(settings.ArrowStyle), Real(settings.ArrowMm), Real(settings.Gap));
        }

        internal static Relation ReadRelation(BlockReference block, Transaction tr)
        {
            if (block.ExtensionDictionary.IsNull)
                return null;
            var dictionary = (DBDictionary)tr.GetObject(block.ExtensionDictionary, OpenMode.ForRead);
            if (!dictionary.Contains(RelationKey))
                return null;
            var data = ReadRecord(tr, dictionary.GetAt(RelationKey));
            if (!(data.Length == 11 && Equals(data[0].Value, (short)1)) &&
                !(data.Length == 12 && Equals(data[0].Value, (short)2)) &&
                !(data.Length == 23 && Equals(data[0].Value, (short)3)) &&
                !(data.Length == 24 && Equals(data[0].Value, (short)4)))
                throw new SlopeFault("无法读取坡度关联版本。");
            var relation = new Relation
            {
                DrawingId = (string)data[1].Value,
                OwnerHandle = (string)data[10].Value,
                Id = (string)data[2].Value,
                A = ReadEnd(data[3], data[5]),
                B = ReadEnd(data[4], data[6]),
                Along = (double)data[7].Value,
                Side = (double)data[8].Value,
                ShowDistance = (short)data[9].Value,
                PlotFactor = data.Length >= 12 ? (double)data[11].Value : 0
            };
            if (data.Length >= 23)
            {
                relation.ShowSlope = (short)data[12].Value != 0;
                relation.SlopeOverride = (string)data[13].Value;
                relation.LengthOverride = (string)data[14].Value;
                if ((short)data[15].Value == 1)
                    relation.Style = new Settings
                    {
                        Layer = (string)data[16].Value,
                        TextStyle = (string)data[17].Value,
                        PaperMm = (double)data[18].Value,
                        WidthFactor = (double)data[19].Value,
                        Gap = (double)data[20].Value,
                        ArrowStyle = (short)data[21].Value,
                        ArrowMm = (double)data[22].Value
                    };
            }
            if (data.Length == 24 && (short)data[23].Value >= 0)
                relation.ShowLengthUnit = (short)data[23].Value == 1;
            return relation;
        }

        private static End ReadEnd(TypedValue pointer, TypedValue flags)
        {
            int value = (short)flags.Value;
            return new End
            {
                Id = pointer.Value is ObjectId ? (ObjectId)pointer.Value : ObjectId.Null,
                Field = (value & 1) + 1,
                Relative = (value & 2) != 0
            };
        }

        internal static void SaveRelation(BlockReference block, Transaction tr, Relation relation)
        {
            if (block.ExtensionDictionary.IsNull)
                block.CreateExtensionDictionary();
            var dictionary = (DBDictionary)tr.GetObject(block.ExtensionDictionary, OpenMode.ForRead);
            var style = relation.Style ?? new Settings();
            WriteRecord(tr, dictionary, RelationKey, true, Short(4), Text(relation.DrawingId),
                Text(relation.Id), new TypedValue((int)DxfCode.SoftPointerId, relation.A.Id),
                new TypedValue((int)DxfCode.SoftPointerId, relation.B.Id),
                Short((relation.A.Field - 1) | (relation.A.Relative ? 2 : 0)),
                Short((relation.B.Field - 1) | (relation.B.Relative ? 2 : 0)),
                Real(relation.Along), Real(relation.Side), Short(relation.ShowDistance), Text(block.Handle.ToString()), Real(relation.PlotFactor),
                Short(relation.ShowSlope ? 1 : 0), Text(relation.SlopeOverride), Text(relation.LengthOverride),
                Short(relation.Style == null ? 0 : 1), Text(style.Layer), Text(style.TextStyle),
                Real(style.PaperMm), Real(style.WidthFactor), Real(style.Gap), Short(style.ArrowStyle), Real(style.ArrowMm),
                Short(relation.ShowLengthUnit.HasValue ? (relation.ShowLengthUnit.Value ? 1 : 0) : -1));
        }

        internal static bool Owns(BlockReference block, Relation relation, Settings settings)
        {
            return settings != null && relation.DrawingId == settings.DrawingId &&
                string.Equals(relation.OwnerHandle, block.Handle.ToString(), StringComparison.OrdinalIgnoreCase);
        }

        internal static bool Detach(BlockReference block, Transaction tr, bool exportCopy = false)
        {
            if (block.ExtensionDictionary.IsNull)
                return false;
            var dictionary = (DBDictionary)tr.GetObject(block.ExtensionDictionary, OpenMode.ForRead);
            if (!dictionary.Contains(RelationKey))
                return false;
            var redLabels = new System.Collections.Generic.List<AttributeReference>();
            foreach (ObjectId id in block.AttributeCollection)
            {
                if (id.IsErased) continue;
                var label = tr.GetObject(id, OpenMode.ForRead) as AttributeReference;
                if (label == null || label.ColorIndex != 1 || (label.Tag != "SLOPE" && label.Tag != "LENGTH"))
                    continue;
                if (!exportCopy && IsLabelLocked(tr, label))
                    return false;
                redLabels.Add(label);
            }
            if (redLabels.Count != 0)
            {
                foreach (var label in redLabels)
                {
                    tr.GetObject(label.ObjectId, OpenMode.ForWrite, false, exportCopy);
                    label.ColorIndex = 7;
                }
                tr.GetObject(block.ObjectId, OpenMode.ForWrite, false, exportCopy);
                block.RecordGraphicsModified(true);
            }
            tr.GetObject(dictionary.ObjectId, OpenMode.ForWrite);
            tr.GetObject(dictionary.Remove(RelationKey), OpenMode.ForWrite).Erase();
            return true;
        }

        internal static Entity Source(Transaction tr, ObjectId model, ObjectId id)
        {
            if (id.IsNull || !id.IsValid || id.IsErased || id.Database != model.Database)
                throw new SlopeFault("源标高已删除或需重新绑定。");
            var entity = tr.GetObject(id, OpenMode.ForRead) as Entity;
            if (entity == null || entity.OwnerId != model)
                throw new SlopeFault("请选择当前图纸模型空间中的顶层标高。");
            return entity;
        }

        internal static BlockReference Create(Database db, Transaction tr, Relation relation, Settings settings)
        {
            settings = settings.WithStyle(relation.Style);
            var model = (BlockTableRecord)tr.GetObject(ModelSpace(db), OpenMode.ForWrite);
            var block = new BlockReference(Point3d.Origin, ShapeId(db, tr, 0, settings));
            block.SetDatabaseDefaults(db);
            block.LayerId = EnsureLayer(db, tr, settings.Layer);
            model.AppendEntity(block);
            tr.AddNewlyCreatedDBObject(block, true);
            SaveRelation(block, tr, relation);
            AppendLabel(db, tr, block, "SLOPE");
            if (relation.DisplaysLength(settings))
                AppendLabel(db, tr, block, "LENGTH");
            return block;
        }

        private static AttributeReference AppendLabel(Database db, Transaction tr, BlockReference block, string tag)
        {
            var label = new AttributeReference();
            label.SetDatabaseDefaults(db);
            label.Layer = "0";
            label.Tag = tag;
            label.Height = 1;
            label.Invisible = true;
            label.TextString = " ";
            block.AttributeCollection.AppendAttribute(label);
            tr.AddNewlyCreatedDBObject(label, true);
            return label;
        }

        internal static bool Render(Database db, Transaction tr, BlockReference block,
            Relation relation, Settings settings, Result result, bool derived = false, bool inspectOnly = false)
        {
            AttributeReference upper = null, lower = null;
            foreach (ObjectId id in block.AttributeCollection)
            {
                if (id.IsErased)
                    continue;
                var attribute = tr.GetObject(id, OpenMode.ForRead) as AttributeReference;
                if (attribute == null)
                    continue;
                if (attribute.Tag == "SLOPE")
                    upper = attribute;
                if (attribute.Tag == "LENGTH")
                    lower = attribute;
            }

            // The attributes already store the last rendered values in the DWG.
            if (result == null && inspectOnly)
                throw new SlopeFault("缺少坡度计算结果。");
            if (result == null)
                return MarkUnavailable(tr, block, upper, lower, derived);

            settings = settings.WithStyle(relation.Style);
            double axisAngle = result.Angle;
            var definition = ShapeId(db, tr, SlopeGraphic.ReadableShape(axisAngle, result.Shape), settings, inspectOnly);
            var position = result.Position(relation);
            double rotation = SlopeGraphic.TextAngle(axisAngle);
            double height = settings.HeightFor(relation.PlotFactor);
            var textStyle = SlopeTextStyle(db, tr, settings.TextStyle,!inspectOnly);
            string slope = relation.SlopeText(result, settings);
            string length = relation.LengthText(result, settings);
            var layer = EnsureLayer(db, tr, settings.Layer, inspectOnly);
            bool blockChanged = block.BlockTableRecord != definition || block.LayerId != layer ||
                block.Position.DistanceTo(position) > 1e-8 || AngleDiff(block.Rotation, rotation) > 1e-10 ||
                Math.Abs(block.ScaleFactors.X - height) > 1e-8 ||
                Math.Abs(block.ScaleFactors.Y - height) > 1e-8 ||
                Math.Abs(block.ScaleFactors.Z - height) > 1e-8;
            var upperPosition = LabelPosition(textStyle, slope, height, settings, position, rotation, false);
            var lowerPosition = LabelPosition(textStyle, length, height, settings, position, rotation, true);
            bool upperChanged = LabelChanged(upper, slope, upperPosition, textStyle, height, rotation, settings.WidthFactor);
            bool lowerChanged = LabelChanged(lower, length, lowerPosition, textStyle, height, rotation, settings.WidthFactor);
            if (!blockChanged && !upperChanged && !lowerChanged)
                return false;

            if (((LayerTableRecord)tr.GetObject(block.LayerId, OpenMode.ForRead)).IsLocked ||
                (!layer.IsNull && ((LayerTableRecord)tr.GetObject(layer, OpenMode.ForRead)).IsLocked) ||
                IsLabelLocked(tr, upper) || IsLabelLocked(tr, lower))
                throw new SlopeFault("坡度标注所在图层已锁定。");

            if (inspectOnly) return true;
            if (derived)
                block.DisableUndoRecording(true);
            try
            {
                if (!block.IsWriteEnabled)
                    tr.GetObject(block.ObjectId, OpenMode.ForWrite);
                if (blockChanged)
                {
                    block.BlockTableRecord = definition;
                    block.LayerId = layer;
                    block.Position = position;
                    block.Rotation = Normalize(rotation);
                    block.ScaleFactors = new Scale3d(height);
                }

                if (upperChanged || blockChanged && slope.Length > 0)
                    UpdateLabel(db, tr, block, upper, "SLOPE", slope, upperPosition, textStyle, height, rotation, settings.WidthFactor, derived);
                if (lowerChanged || blockChanged && length.Length > 0)
                    UpdateLabel(db, tr, block, lower, "LENGTH", length, lowerPosition, textStyle, height, rotation, settings.WidthFactor, derived);
                block.RecordGraphicsModified(true);
            }
            finally
            {
                if (derived)
                    block.DisableUndoRecording(false);
            }
            return true;
        }

        private static bool MarkUnavailable(Transaction tr, BlockReference block, AttributeReference upper,
            AttributeReference lower, bool derived)
        {
            bool upperChanged = NeedsWarningColor(upper);
            bool lowerChanged = NeedsWarningColor(lower);
            if (!upperChanged && !lowerChanged)
                return false;
            if (((LayerTableRecord)tr.GetObject(block.LayerId, OpenMode.ForRead)).IsLocked ||
                upperChanged && IsLabelLocked(tr, upper) || lowerChanged && IsLabelLocked(tr, lower))
                throw new SlopeFault("坡度标注所在图层已锁定。");

            if (derived)
                block.DisableUndoRecording(true);
            try
            {
                if (upperChanged)
                    WarnLabel(tr, upper, derived);
                if (lowerChanged)
                    WarnLabel(tr, lower, derived);
                if (!block.IsWriteEnabled)
                    tr.GetObject(block.ObjectId, OpenMode.ForWrite);
                block.RecordGraphicsModified(true);
            }
            finally
            {
                if (derived)
                    block.DisableUndoRecording(false);
            }
            return true;
        }

        private static bool NeedsWarningColor(AttributeReference label)
        {
            return label != null && !label.Invisible && !string.IsNullOrWhiteSpace(label.TextString) &&
                label.ColorIndex != 1;
        }

        private static void WarnLabel(Transaction tr, AttributeReference label, bool derived)
        {
            if (derived)
                label.DisableUndoRecording(true);
            try
            {
                if (!label.IsWriteEnabled)
                    tr.GetObject(label.ObjectId, OpenMode.ForWrite);
                label.ColorIndex = 1;
            }
            finally
            {
                if (derived)
                    label.DisableUndoRecording(false);
            }
        }

        private static bool IsLabelLocked(Transaction tr, AttributeReference label)
        {
            return label != null && ((LayerTableRecord)tr.GetObject(label.LayerId, OpenMode.ForRead)).IsLocked;
        }

        private static Point3d LabelPosition(ObjectId style, string label, double height, Settings settings,
            Point3d position, double rotation, bool below)
        {
            return label.Length == 0 ? position :
                SlopeGraphic.TextPosition(style, label, height, settings.WidthFactor, position, rotation, settings.Gap, below);
        }

        private static bool LabelChanged(AttributeReference label, string text, Point3d position, ObjectId style,
            double height, double rotation, double width)
        {
            if (text.Length == 0)
                return label != null && !label.Invisible;
            return label == null || label.Invisible || label.TextString != text || label.ColorIndex != 7 ||
                label.TextStyleId != style || label.Justify != AttachmentPoint.BaseLeft ||
                Math.Abs(label.Height - height) > 1e-8 || Math.Abs(label.WidthFactor - width) > 1e-10 ||
                label.Position.DistanceTo(position) > 1e-8 || AngleDiff(label.Rotation, rotation) > 1e-10;
        }

        private static void UpdateLabel(Database db, Transaction tr, BlockReference block, AttributeReference label,
            string tag, string text, Point3d position, ObjectId style, double height, double rotation, double width, bool derived)
        {
            if (label == null)
                label = AppendLabel(db, tr, block, tag);
            if (derived)
                label.DisableUndoRecording(true);
            try
            {
                if (!label.IsWriteEnabled)
                    tr.GetObject(label.ObjectId, OpenMode.ForWrite);
                if (text.Length > 0)
                    SlopeGraphic.PlaceText(label, style, text, height, width, position, rotation);
                label.Invisible = text.Length == 0;
            }
            finally
            {
                if (derived)
                    label.DisableUndoRecording(false);
            }
        }
        internal static ObjectId SlopeTextStyle(Database db, Transaction tr, string name,bool create=false)
        {
            var styles = (TextStyleTable)tr.GetObject(db.TextStyleTableId, OpenMode.ForRead);
            if (!string.IsNullOrEmpty(name) && styles.Has(name))
                return styles[name];
            if(create)return CadPlugins.LandscapeCad.TangentTextStyles.Ensure(db,tr,
                CadPlugins.LandscapeCad.TangentTextStyles.Canonical(name)??CadPlugins.LandscapeCad.TangentTextStyles.Dimension);
            if (styles.Has("_TCH_DIM"))
                return styles["_TCH_DIM"];
            if (styles.Has("_TCH_NUMBER"))
                return styles["_TCH_NUMBER"];
            if (styles.Has("_KCYD_DIM"))
                return styles["_KCYD_DIM"];
            return db.Textstyle;
        }

        internal static string[] TextStyles(Database db, Transaction tr)
        {
            var styles = (TextStyleTable)tr.GetObject(db.TextStyleTableId, OpenMode.ForRead);
            var names = new System.Collections.Generic.List<string>();
            foreach (ObjectId id in styles)
            {
                var record = (TextStyleTableRecord)tr.GetObject(id, OpenMode.ForRead);
                if (!record.IsShapeFile && !record.IsDependent)
                    names.Add(record.Name);
            }
            foreach(var style in CadPlugins.LandscapeCad.TangentTextStyles.Names)
                if(!names.Exists(n=>string.Equals(n,style,StringComparison.OrdinalIgnoreCase)))names.Add(style);
            names.Sort(StringComparer.CurrentCultureIgnoreCase);
            return names.ToArray();
        }

        internal static string[] Layers(Database db, Transaction tr)
        {
            var table = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
            var names = new System.Collections.Generic.List<string>();
            foreach (ObjectId id in table)
            {
                var record = (LayerTableRecord)tr.GetObject(id, OpenMode.ForRead);
                if (!record.IsDependent)
                    names.Add(record.Name);
            }
            names.Sort(StringComparer.CurrentCultureIgnoreCase);
            return names.ToArray();
        }

        internal static double Normalize(double angle)
        {
            angle %= 2 * Math.PI;
            return angle < 0 ? angle + 2 * Math.PI : angle;
        }

        private static double AngleDiff(double a, double b)
        {
            double delta = Normalize(a - b);
            return Math.Min(delta, 2 * Math.PI - delta);
        }

        private static ObjectId EnsureLayer(Database db, Transaction tr, string name, bool inspectOnly = false)
        {
            var table = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
            if (table.Has(name))
                return table[name];
            if (inspectOnly) return ObjectId.Null;
            tr.GetObject(table.ObjectId, OpenMode.ForWrite);
            var record = new LayerTableRecord { Name = name };
            var id = table.Add(record);
            tr.AddNewlyCreatedDBObject(record, true);
            return id;
        }

        internal static void EnsureShapes(Database db, Transaction tr, Settings settings)
        {
            for (int i = 0; i < 4; i++)
                ShapeId(db, tr, i, settings);
        }

        private static ObjectId ShapeId(Database db, Transaction tr, int shape, Settings settings, bool inspectOnly = false)
        {
            var blocks = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
            double size = settings.ArrowMm / settings.PaperMm;
            int style = shape < 2 ? settings.ArrowStyle : 5;
            string name = "H2Slope_0_4_" + shape + "_" + style + "_" +
                (style == 5 && size <= 2.5 / 0.70 ? "0" : BitConverter.DoubleToInt64Bits(size).ToString("X16", CultureInfo.InvariantCulture));
            if (blocks.Has(name))
                return blocks[name];
            if (inspectOnly) return ObjectId.Null;
            tr.GetObject(blocks.ObjectId, OpenMode.ForWrite);
            var definition = new BlockTableRecord { Name = name, Origin = Point3d.Origin };
            var id = blocks.Add(definition);
            tr.AddNewlyCreatedDBObject(definition, true);
            foreach (var entity in SlopeGraphic.Arrow(Point3d.Origin, Vector3d.XAxis, 1, shape, settings.ArrowStyle, size))
            {
                entity.Layer = "0";
                definition.AppendEntity(entity);
                tr.AddNewlyCreatedDBObject(entity, true);
            }
            return id;
        }

        private static TypedValue[] ReadRecord(Transaction tr, ObjectId id)
        {
            var record = (Xrecord)tr.GetObject(id, OpenMode.ForRead);
            using (var buffer = record.Data)
                return buffer == null ? new TypedValue[0] : buffer.AsArray();
        }

        private static void WriteRecord(Transaction tr, DBDictionary dictionary, string key,
            bool translate, params TypedValue[] fields)
        {
            Xrecord record;
            if (dictionary.Contains(key))
                record = (Xrecord)tr.GetObject(dictionary.GetAt(key), OpenMode.ForWrite);
            else
            {
                tr.GetObject(dictionary.ObjectId, OpenMode.ForWrite);
                record = new Xrecord();
                dictionary.SetAt(key, record);
                tr.AddNewlyCreatedDBObject(record, true);
            }
            record.XlateReferences = translate;
            using (var buffer = new ResultBuffer(fields))
                record.Data = buffer;
        }

        private static TypedValue Short(int value) { return new TypedValue(70, (short)value); }
        private static TypedValue Text(string value) { return new TypedValue(1, value); }
        private static TypedValue Real(double value) { return new TypedValue(40, value); }
    }
}
