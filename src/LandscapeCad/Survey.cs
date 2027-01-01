using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;

namespace CadPlugins.LandscapeCad
{
    internal sealed class MeasuredItem : IDisposable
    {
        internal Entity Entity { get; set; }
        internal DrawingItem Item { get; set; }
        internal Region Geometry { get; set; }
        internal string Issue { get; set; }
        internal double Area { get; set; }

        internal string Unit => Item.Role == Drawing.Point ? Item.Unit ?? "株" : Item.Density > 0 ? "株" : "m²";
        internal double Quantity => Item.Role == Drawing.Point ? 1 :
            Item.Density > 0 ? RegionGeometry.Plants(Area, Item.Density) : Area;
        public void Dispose() => Geometry?.Dispose();
    }

    internal sealed class Survey : IDisposable
    {
        internal readonly Dictionary<string, MeasuredItem> Items =
            new Dictionary<string, MeasuredItem>(StringComparer.OrdinalIgnoreCase);
        internal readonly List<Entity> Outputs = new List<Entity>();
        internal int TemporaryCount { get; private set; }
        private readonly Database database;
        private readonly Transaction transaction;
        private readonly ObjectId owner;
        private readonly PlantLabelCatalog labelCatalog;

        private Survey(Database db, Transaction tx, ObjectId model, ProjectSettings settings)
        {
            database = db;
            transaction = tx;
            owner = model;
            labelCatalog = new PlantLabelCatalog(tx, settings, includeYida: true);
        }

        internal MeasuredItem LabelSource(string handle)
        {
            if (Items.TryGetValue(handle, out var registered)) return registered;
            if (!(Drawing.Find(database, transaction, handle, owner) is BlockReference block)) return null;
            var item = labelCatalog.Read(block);
            return item == null ? null : new MeasuredItem { Entity = block, Item = item };
        }

        internal static Survey Read(Database db, Transaction tx, BlockTableRecord model, ProjectSettings settings)
        {
            var survey = new Survey(db, tx, model.ObjectId, settings);
            try
            {
                foreach (ObjectId id in model)
                {
                    if (id.IsErased) continue;
                    var entity = tx.GetObject(id, OpenMode.ForRead, false) as Entity;
                    var item = Drawing.ReadItem(entity, tx, settings);
                    if (item == null) continue;
                    if (item.Role == Drawing.Temporary) { survey.TemporaryCount++; continue; }
                    if (item.Role == Drawing.Table || item.Role == Drawing.Label) { survey.Outputs.Add(entity); continue; }
                    if (item.Role != Drawing.Point && item.Role != Drawing.PlantArea && item.Role != Drawing.PavingArea) continue;

                    var measured = new MeasuredItem { Entity = entity, Item = item };
                    survey.Items.Add(entity.Handle.ToString(), measured);
                    if (item.Role == Drawing.Point)
                    {
                        if (!(entity is Autodesk.AutoCAD.DatabaseServices.BlockReference))
                            measured.Issue = "点状对象类型不符";
                        continue;
                    }

                    try
                    {
                        if (entity is BlockReference module && item.PavingLoops != null && item.Role == Drawing.PavingArea)
                        {
                            measured.Geometry = PavingModule.WorldRegion(module, item);
                            measured.Area = RegionGeometry.SquareMeters(measured.Geometry.Area, settings);
                            continue;
                        }
                        if (!(entity is Polyline poly)) throw new InvalidOperationException("正式边界类型不符");
                        var fill = Drawing.Find(db, tx, item.Hatch, model.ObjectId) as Hatch;
                        if (fill == null) throw new InvalidOperationException("关联填充已删除");
                        measured.Geometry = RegionGeometry.Net(poly, (item.Sources ?? Array.Empty<string>())
                            .Select(handle => Drawing.Find(db, tx, handle, model.ObjectId) as Polyline));
                        measured.Area = RegionGeometry.SquareMeters(measured.Geometry.Area, settings);
                        if (!fill.Associative)
                            measured.Issue = "填充已失去边界关联";
                    }
                    catch (InvalidOperationException error) { measured.Issue = error.Message; }
                    catch (Autodesk.AutoCAD.Runtime.Exception error) { measured.Issue = "边界运算失败：" + error.ErrorStatus; }
                }

                var regions = survey.Items.Values.Where(item => item.Geometry != null).ToList();
                for (var a = 0; a < regions.Count; a++)
                for (var b = a + 1; b < regions.Count; b++)
                {
                    if (regions[a].Item.Role != regions[b].Item.Role) continue;
                    try
                    {
                        var overlap = RegionGeometry.SquareMeters(RegionGeometry.Overlap(regions[a].Geometry, regions[b].Geometry), settings);
                        if (overlap <= Math.Max(1e-10, Math.Min(regions[a].Area, regions[b].Area) * 1e-9)) continue;
                        regions[a].Issue = "区块存在重叠";
                        regions[b].Issue = "区块存在重叠";
                    }
                    catch (Autodesk.AutoCAD.Runtime.Exception)
                    {
                        regions[a].Issue = "区块交叠运算失败";
                        regions[b].Issue = "区块交叠运算失败";
                    }
                }
                return survey;
            }
            catch
            {
                survey.Dispose();
                throw;
            }
        }

        public void Dispose()
        {
            foreach (var item in Items.Values) item.Dispose();
        }
    }
}
