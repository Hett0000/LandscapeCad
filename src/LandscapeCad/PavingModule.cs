using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;

namespace CadPlugins.LandscapeCad
{
    internal static class PavingModule
    {
        internal const string AppName = "LANDCAD_PAVE_MODULE";
        internal const string EdgeLayer = "-0LS 铺装-控制边界";
        internal const string EdgeType = "LS_PAVE_DASH";

        internal static bool Tagged(BlockReference block)
        {
            using (var data = block.GetXDataForApplication(AppName)) return data != null;
        }

        internal static void Tag(BlockReference block, Transaction tx)
        {
            var apps = (RegAppTable)tx.GetObject(block.Database.RegAppTableId,OpenMode.ForRead);
            if (!apps.Has(AppName))
            {
                apps.UpgradeOpen();
                var record = new RegAppTableRecord { Name=AppName };
                apps.Add(record);
                tx.AddNewlyCreatedDBObject(record,true);
            }
            using (var rb = new ResultBuffer(new TypedValue((int)DxfCode.ExtendedDataRegAppName,AppName),
                new TypedValue((int)DxfCode.ExtendedDataInteger16,(short)1)))
                block.XData=rb;
        }

        // Scale the shared definition so existing and new boundaries stay in sync.
        private static readonly double[][] Patterns = {
            new[]{.62,-.38}, new[]{.3,-.2}, new[]{1.2,-.6}, new[]{.8,-.3,.1,-.3}
        };

        internal static double[] DashPattern(int style,double scale)
        {
            if (!(scale>0) || double.IsInfinity(scale)) scale=1;
            return Patterns[Math.Max(0,Math.Min(Patterns.Length-1,style))].Select(d=>d*scale).ToArray();
        }

        private static void SetDash(LinetypeTableRecord type,ProjectSettings settings)
        {
            var pattern=DashPattern(settings.PavingEdgeStyle,settings.PavingEdgeScale);
            type.NumDashes=pattern.Length;
            type.PatternLength=pattern.Sum(Math.Abs);
            for(int i=0;i<pattern.Length;i++) type.SetDashLengthAt(i,pattern[i]);
        }

        internal static void SyncEdgeStyle(Database db,Transaction tx,ProjectSettings settings)
        {
            var layers=(LayerTable)tx.GetObject(db.LayerTableId,OpenMode.ForRead);
            var edgeName=LayerMapping.Name(db,tx,LayerMapping.Edge);
            if(!layers.Has(edgeName)) return;
            var layer=(LayerTableRecord)tx.GetObject(layers[edgeName],OpenMode.ForWrite);
            layer.Color=Autodesk.AutoCAD.Colors.Color.FromColorIndex(Autodesk.AutoCAD.Colors.ColorMethod.ByAci,settings.PavingEdgeColor);
            layer.IsPlottable=false;
            var types=(LinetypeTable)tx.GetObject(db.LinetypeTableId,OpenMode.ForRead);
            if(types.Has(EdgeType)) SetDash((LinetypeTableRecord)tx.GetObject(types[EdgeType],OpenMode.ForWrite),settings);
        }

        internal static ObjectId EdgeStyle(Database db, Transaction tx, ProjectSettings settings,out ObjectId linetype)
        {
            var types=(LinetypeTable)tx.GetObject(db.LinetypeTableId,OpenMode.ForRead);
            if (!types.Has(EdgeType))
            {
                types.UpgradeOpen();
                var dashed=new LinetypeTableRecord { Name=EdgeType, AsciiDescription="LandscapeCad - - -", NumDashes=2, PatternLength=1 };
                SetDash(dashed,settings);
                types.Add(dashed);
                tx.AddNewlyCreatedDBObject(dashed,true);
            }
            linetype=types[EdgeType];
            var table=(LayerTable)tx.GetObject(db.LayerTableId,OpenMode.ForRead);
            var edgeName=LayerMapping.Name(db,tx,LayerMapping.Edge);
            if (!table.Has(edgeName))
            {
                table.UpgradeOpen();
                var layer=new LayerTableRecord { Name=edgeName, IsPlottable=false, LinetypeObjectId=linetype,
                    Color=Autodesk.AutoCAD.Colors.Color.FromColorIndex(Autodesk.AutoCAD.Colors.ColorMethod.ByAci,settings.PavingEdgeColor) };
                var id=table.Add(layer);
                tx.AddNewlyCreatedDBObject(layer,true);
                return id;
            }
            var existing=(LayerTableRecord)tx.GetObject(table[edgeName],OpenMode.ForRead);
            if (existing.IsLocked || existing.IsPlottable || existing.IsOff || existing.IsFrozen)
                throw new InvalidOperationException("请将 "+edgeName+" 设为可见、解锁且不打印。");
            return existing.ObjectId;
        }

        internal static void ResolvePattern(Database db, DrawingItem item)
        {
            if (item.LoftTile!=null || item.PavingLines!=null || item.Pattern=="SOLID") return;
            if (!GroundPatterns.Read(db).TryGetValue(item.Pattern,out var lines) || lines.Count==0)
                throw new InvalidOperationException("当前图库中没有可用的图案 "+item.Pattern);
            item.PavingLines=lines.ToArray();
        }

        internal static BlockReference Create(Database db,Transaction tx,BlockTableRecord model,ProjectSettings settings,
            DrawingItem item, List<Polyline> loops,ObjectId layer)
        {
            var origin=loops[0].GeometricExtents.MinPoint;
            if(item.Border!=null) item.Border.Path=PavingGeometry.Encode(loops[0],origin);
            item.PavingLoops=loops.Select(loop=>PavingGeometry.Encode(loop,origin)).ToArray();
            item.OriginX=(item.OriginX??0)-origin.X;
            item.OriginY=(item.OriginY??0)-origin.Y;
            item.Sources=Array.Empty<string>();
            item.Hatch=null;
            var def=NewDefinition(db,tx);
            Draw(db,tx,def,item,settings);
            var block=(BlockReference)Drawing.Append(model,tx,new BlockReference(origin,def.ObjectId),layer);
            Tag(block,tx);
            Drawing.SavePaving(block,item,tx,settings);
            return block;
        }

        internal static BlockTableRecord NewDefinition(Database db,Transaction tx)
        {
            var table=(BlockTable)tx.GetObject(db.BlockTableId,OpenMode.ForWrite);
            var def=new BlockTableRecord { Name="*U" };
            table.Add(def);
            tx.AddNewlyCreatedDBObject(def,true);
            return def;
        }

        private static void Draw(Database db,Transaction tx,BlockTableRecord def,DrawingItem item,ProjectSettings settings)
        {
            if(item.LineDesign!=null)
            {
                item.LineDesign.Draw(db,tx,def);
                return;
            }
            var layer=EdgeStyle(db,tx,settings,out var linetype);
            var mask=PavingClip.Mask(item);
            if(item.Border!=null)
            {
                BorderGeometry.Draw(db,tx,def,item,layer,linetype,mask);
                PavingClip.ClipSeams(def,tx,mask);
                return;
            }
            ResolvePattern(db,item);
            int count=0;
            bool loft=item.LoftWidth>0 && (item.PavingLines!=null || item.LoftTile!=null);
            var artwork=loft ? PavingLoft.Draw(item) : mask==null ? PavingGeometry.Artwork(item) :
                PavingClip.Parts<NetTopologySuite.Geometries.Polygon>(PavingClip.Visible(item.PavingLoops,mask))
                    .SelectMany(p=>PavingGeometry.Artwork(item,PavingClip.Encode(p)));
            foreach (var piece in artwork)
            {
                if (++count>150000) { piece.Dispose(); throw PavingGeometry.Dense(); }
                Drawing.Append(def,tx,piece,db.LayerZero);
                piece.ColorIndex=0;
            }
            if(loft) PavingClip.ClipSeams(def,tx,mask);
            foreach (var loop in item.PavingLoops)
            {
                var outline=PavingGeometry.Outline(loop);
                ControlLine(db,tx,def,outline,layer,linetype);
            }
        }

        internal static void ControlLine(Database db,Transaction tx,BlockTableRecord def,Polyline outline,ObjectId layer,ObjectId linetype)
        {
            Drawing.Append(def,tx,outline,layer);
            outline.LinetypeId=linetype;
            outline.LinetypeScale=Math.Max(1e-8,outline.Length / Math.Max(40,outline.NumberOfVertices*12) / db.Ltscale);
            outline.Plinegen=true;
        }

        internal static void Rebuild(BlockReference block,Transaction tx,ProjectSettings settings,DrawingItem item)
        {
            if (!Tagged(block) || Drawing.IsLocked(block,tx) || (item?.PavingLoops==null && item?.LineDesign==null))
                throw new InvalidOperationException("请选择未锁定的超级填充模块。");
            var db=block.Database;
            var def=(BlockTableRecord)tx.GetObject(block.BlockTableRecord,OpenMode.ForRead);
            if (!def.IsAnonymous || def.IsLayout || def.IsFromExternalReference)
                throw new InvalidOperationException("铺装模块定义不符。");
            if (!block.IsWriteEnabled) block.UpgradeOpen();
            // A CAD copy initially shares its definition. Detach only the reference being edited.
            // A freshly appended clone is not yet in the definition's reference list.
            var references=def.GetBlockReferenceIds(true,false);
            if (references.Count!=1 || references[0]!=block.ObjectId)
            {
                def=NewDefinition(db,tx);
                block.BlockTableRecord=def.ObjectId;
            }
            else
            {
                def.UpgradeOpen();
                foreach (var id in def.Cast<ObjectId>().ToArray()) tx.GetObject(id,OpenMode.ForWrite).Erase();
            }
            Draw(db,tx,def,item,settings);
            Drawing.SavePaving(block,item,tx,settings);
            block.RecordGraphicsModified(true);
        }

        internal static void Rebase(BlockReference block,Transaction tx,ProjectSettings settings,DrawingItem item,Point3d point)
        {
            var local=point.TransformBy(block.BlockTransform.Inverse());
            item.OriginX=local.X;
            item.OriginY=local.Y;
            Rebuild(block,tx,settings,item);
        }

        internal static Region WorldRegion(BlockReference block, DrawingItem item)
        {
            var region=PavingClip.Net(item);
            try { region.TransformBy(block.BlockTransform); return region; }
            catch { region.Dispose(); throw; }
        }

        internal static Point3d Anchor(BlockReference block, DrawingItem item, DrawingItem label)
        {
            using (var shell=PavingGeometry.Outline(item.PavingLoops[0]))
            {
                var matrix=block.BlockTransform;
                var p=shell.StartPoint.TransformBy(matrix);
                var world=new Point3d(label.OriginX??p.X,label.OriginY??p.Y,p.Z);
                return shell.GetClosestPointTo(world.TransformBy(matrix.Inverse()),false).TransformBy(matrix);
            }
        }
    }
}
