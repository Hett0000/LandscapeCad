using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.Colors;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using CadApp = Autodesk.AutoCAD.ApplicationServices.Core.Application;
using TransientDrawingMode = Autodesk.AutoCAD.GraphicsInterface.TransientDrawingMode;
using TransientManager = Autodesk.AutoCAD.GraphicsInterface.TransientManager;

namespace CadPlugins.LandscapeCad
{
    public sealed partial class Commands
    {
        [CommandMethod("LANDCAD_FINDGROUND", CommandFlags.Modal)]
        public void FindGround() => Run((doc,db,ed) =>
        {
            var spec = SelectGroundSchedule(ed, true);
            BlockFindGroup[] groups;
            using (var tx = db.TransactionManager.StartOpenCloseTransaction())
                groups = GroundGroups(db,tx,Settings(db,tx),spec);
            if (groups.Length == 0)
                throw new InvalidOperationException("未找到符合条件的灌木地被标注。仅有名称的标注可用 T 加入。");
            BlockFinderForm.Open(doc, groups, true);
        });

        internal static BlockFindGroup[] GroundGroups(Database db, Transaction tx, ProjectSettings settings, DrawingItem spec)
        {
            var model = Drawing.Model(db,tx);
            var matches = new Dictionary<ObjectId,string>();
            ReadGroundSchedule(db, tx, model, settings, spec, matches);
            var related = new Dictionary<ObjectId,ObjectId[]>();
            if (matches.Keys.Any(id => id.ObjectClass.DxfName == "MTEXT"))
                related = model.Cast<ObjectId>().Where(id => id.ObjectClass.DxfName=="LEADER")
                    .Select(id => (Leader)tx.GetObject(id,OpenMode.ForRead))
                    .Where(l => matches.ContainsKey(l.Annotation)).GroupBy(l => l.Annotation)
                    .ToDictionary(g => g.Key, g => g.Select(l => l.ObjectId).ToArray());
            return matches.GroupBy(pair=>pair.Value,StringComparer.OrdinalIgnoreCase)
                .OrderBy(g=>g.Key,StringComparer.CurrentCultureIgnoreCase)
                .Select(g=>new BlockFindGroup(g.Key,null,g.Select(pair=>pair.Key)
                    .OrderBy(id=>id.Handle.Value).ToArray(), related)).ToArray();
        }

        [CommandMethod("LANDCAD_FINDBLOCK", CommandFlags.Modal)]
        public void FindBlock() => Run((doc, db, ed) =>
        {
            var ids = Select(ed, "框选要查找的图块，空格／回车完成", "INSERT");
            BlockFindGroup[] groups;
            using (var tx = db.TransactionManager.StartOpenCloseTransaction())
                groups = BlockFindGroup.Read(db, tx, ids);
            if (groups.Length == 0) throw new InvalidOperationException("当前空间未选到可定位的图块。");
            BlockFinderForm.Open(doc, groups);
        }, false);
    }

    internal sealed class BlockFindGroup
    {
        internal string Name { get; }
        internal string Code { get; }
        internal ObjectId[] Blocks { get; }

        internal Dictionary<ObjectId,ObjectId[]> Related { get; }
        internal BlockFindGroup(string name, string code, ObjectId[] blocks, Dictionary<ObjectId,ObjectId[]> related = null)
        {
            Name = name;
            Code = code;
            Blocks = blocks;
            Related = related;
        }

        internal static BlockFindGroup[] Read(Database db, Transaction tx, IEnumerable<ObjectId> ids)
        {
            var catalog = new PlantLabelCatalog(tx, Drawing.ReadSettings(db, tx), includeYida: true);
            var definitions = new Dictionary<ObjectId, string>();
            var entries = new List<(string Key, string Name, string Code, ObjectId Id)>();
            foreach (var id in ids.Distinct())
            {
                if (id.IsErased || !(tx.GetObject(id, OpenMode.ForRead) is BlockReference block) || block.OwnerId != db.CurrentSpaceId || PavingModule.Tagged(block))
                    continue;
                var definition = block.IsDynamicBlock ? block.DynamicBlockTableRecord : block.BlockTableRecord;
                if (!definitions.TryGetValue(definition, out var name))
                {
                    name = ((BlockTableRecord)tx.GetObject(definition, OpenMode.ForRead)).Name;
                    definitions.Add(definition, name);
                }
                var plant = catalog.Read(block);
                var code = plant?.Code;
                var caption = string.IsNullOrWhiteSpace(plant?.Name) ? name : plant.Name;
                var key = string.IsNullOrWhiteSpace(code) ? "block:" + definition.Handle : "plant:" + code;
                entries.Add((key, caption, code, id));
            }
            return entries.GroupBy(entry => entry.Key, StringComparer.OrdinalIgnoreCase)
                .Select(group => new BlockFindGroup(group.First().Name, group.First().Code,
                    group.OrderBy(entry => entry.Id.Handle.Value).Select(entry => entry.Id).ToArray()))
                .OrderBy(group => group.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(group => group.Code).ToArray();
        }
    }

    internal sealed class BlockFindMarkers : IDisposable
    {
        internal const double WidthPixels = 5;
        private readonly List<Polyline> rings = new List<Polyline>();
        private readonly List<Point3d> centers = new List<Point3d>();
        private TransientManager graphics;
        private IntegerCollection viewports;
        private int viewport;
        private Matrix3d orientation;
        private double unitsPerPixel;

        private int markerWidth = 5;
        internal bool Visible => rings.Count > 0;

        internal static Polyline FrameOutline(IReadOnlyList<Point3d> corners,double width)
        {
            var outline=new Polyline(corners.Count);
            for(int i=0;i<corners.Count;i++)
                outline.AddVertexAt(i,new Point2d(corners[i].X,corners[i].Y),0,0,0);
            outline.Closed=true;
            outline.ConstantWidth=width;
            return outline;
        }

        internal int Locate(Editor editor, IReadOnlyList<Extents3d> bounds,Point3d[] frame=null)
        {
            Clear();
            if (bounds.Count == 0) return 0;
            using (var view = editor.GetCurrentView())
            {
                var toWorld = Matrix3d.Displacement(view.Target - Point3d.Origin) * Orientation(view);
                var toView = toWorld.Inverse();
                var projected = frame!=null ? frame.Select(p=>{
                    var point=p.TransformBy(toView);
                    return new Extents3d(point,point);
                }).ToArray() : bounds.Select(box =>
                {
                    box.TransformBy(toView);
                    return box;
                }).ToArray();
                var left = projected.Min(box => box.MinPoint.X);
                var right = projected.Max(box => box.MaxPoint.X);
                var bottom = projected.Min(box => box.MinPoint.Y);
                var top = projected.Max(box => box.MaxPoint.Y);
                var aspect = view.Width / view.Height;
                var height = Math.Max((top - bottom) * 1.2, (right - left) * 1.2 / aspect);
                if (height < 1e-8) height = Math.Max(view.Height * 0.02, 1e-6);
                view.CenterPoint = new Point2d(left + (right - left) * 0.5, bottom + (top - bottom) * 0.5);
                view.Height = height;
                view.Width = height * aspect;
                editor.SetCurrentView(view);
            }

            using (var view = editor.GetCurrentView())
            {
                unitsPerPixel = UnitsPerPixel(view);
                orientation = Orientation(view);
                graphics = TransientManager.CurrentTransientManager;
                if (graphics == null) return 0;
                viewport = Convert.ToInt32(CadApp.GetSystemVariable("CVPORT"));
                viewports = new IntegerCollection(new[] { viewport });
                ProjectSettings style;
                var db = editor.Document.Database;
                using (var tx = db.TransactionManager.StartOpenCloseTransaction()) style = Drawing.ReadSettings(db, tx);
                markerWidth = style.ReminderWidth;
                foreach (var box in bounds)
                {
                    var center = box.MinPoint + (box.MaxPoint - box.MinPoint) * 0.5;
                    var toWorld = Matrix3d.Displacement(center - Point3d.Origin) * orientation;
                    var size = box.MaxPoint - box.MinPoint;
                    var radius = Math.Max(size.X, size.Y) * 0.55;
                    if (radius <= 1e-8) radius = unitsPerPixel * 12;
                    var ring = frame==null ? CreateRing(Point3d.Origin, radius, unitsPerPixel * markerWidth, toWorld)
                        : FrameOutline(frame,unitsPerPixel*markerWidth);
                    ApplyStyle(ring, style);
                    var added = false;
                    try
                    {
                        added = graphics.AddTransient(ring, TransientDrawingMode.DirectTopmost, 128, viewports);
                        if (added)
                        {
                            rings.Add(ring);
                            centers.Add(center);
                        }
                    }
                    finally { if (!added) ring.Dispose(); }
                }
            }
            editor.UpdateScreen();
            return rings.Count;
        }

        internal void Refresh(Editor editor)
        {
            if (!Visible) return;
            if (viewport != Convert.ToInt32(CadApp.GetSystemVariable("CVPORT")))
            {
                Clear();
                return;
            }
            using (var view = editor.GetCurrentView())
            {
                var scale = UnitsPerPixel(view);
                var next = Orientation(view);
                if (Math.Abs(scale - unitsPerPixel) <= unitsPerPixel * 1e-6 && next.Equals(orientation)) return;
                var turned = !next.Equals(orientation);
                var change = next * orientation.Inverse();
                unitsPerPixel = scale;
                orientation = next;
                for (var i = 0; i < rings.Count; i++)
                {
                    if (turned && rings[i].NumberOfVertices==2)
                    {
                        var displacement = Matrix3d.Displacement(centers[i] - Point3d.Origin);
                        rings[i].TransformBy(displacement * change * displacement.Inverse());
                    }
                    rings[i].ConstantWidth = scale * markerWidth;
                    graphics.UpdateTransient(rings[i], viewports);
                }
            }
            editor.UpdateScreen();
        }

        internal static void ApplyStyle(Polyline outline, ProjectSettings settings)
        {
            outline.ColorIndex = settings.ReminderColor;
            outline.Transparency = new Transparency((byte)Math.Round(255 * settings.ReminderOpacity / 100.0));
        }

        internal static double UnitsPerPixel(ViewTableRecord view)
        {
            var pixels = CadApp.GetSystemVariable("SCREENSIZE") is Point2d screen && screen.Y > 0 ? screen.Y : 700;
            return view.Height / pixels;
        }

        private static Matrix3d Orientation(ViewTableRecord view) =>
            Matrix3d.Rotation(-view.ViewTwist, view.ViewDirection, Point3d.Origin) * Matrix3d.PlaneToWorld(view.ViewDirection);

        internal static Polyline CreateRing(Point3d center, double radius, double width, Matrix3d toWorld)
        {
            var ring = new Polyline(2) { Color = Color.FromRgb(255, 0, 0), Transparency = new Transparency(128), Elevation = center.Z };
            ring.AddVertexAt(0, new Point2d(center.X - radius, center.Y), 1, width, width);
            ring.AddVertexAt(1, new Point2d(center.X + radius, center.Y), 1, width, width);
            ring.Closed = true;
            ring.TransformBy(toWorld);
            return ring;
        }

        internal void Clear()
        {
            foreach (var ring in rings)
            {
                try { graphics.EraseTransient(ring, viewports); }
                catch (Autodesk.AutoCAD.Runtime.Exception error) { System.Diagnostics.Trace.WriteLine(error.Message); }
                finally { ring.Dispose(); }
            }
            rings.Clear();
            centers.Clear();
            viewports = null;
            graphics = null;
        }

        public void Dispose() => Clear();
    }
}
