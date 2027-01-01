using System;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using CadApp = Autodesk.AutoCAD.ApplicationServices.Core.Application;

namespace CadPlugins.AttributeInPlaceEditor
{
    // Ordinary text is owned by a block definition. An attribute on a nested
    // INSERT belongs to that INSERT inside its parent definition.
    internal sealed class BlockText
    {
        internal readonly ObjectId Id, Definition;
        internal readonly Matrix3d ToWorld;

        private BlockText(ObjectId id,ObjectId definition,Matrix3d toWorld)
        {
            Id=id;
            Definition=definition;
            ToWorld=toWorld;
        }

        static bool Available(Entity entity,Transaction tx)
        {
            if(entity==null||!entity.Visible)return false;
            var layer=(LayerTableRecord)tx.GetObject(entity.LayerId,OpenMode.ForRead);
            return !layer.IsOff&&!layer.IsFrozen&&!layer.IsLocked;
        }

        internal static BlockText Resolve(Database db,Transaction tx,ObjectId id,ObjectId[] containers)
        {
            if(containers==null||containers.Length==0||id.Database!=db)return null;
            var text=tx.GetObject(id,OpenMode.ForRead) as Entity;
            if(!(text is DBText || text is MText)||text is AttributeDefinition ||
                !Available(text,tx)||text.HasFields)return null;
            ObjectId definition=text.OwnerId;
            if(text is AttributeReference attribute)
            {
                if(!AttributeInPlaceEditorExtension.Editable(attribute,tx))return null;
                var owner=tx.GetObject(attribute.OwnerId,OpenMode.ForRead) as BlockReference;
                if(!Available(owner,tx))return null;
                definition=owner.OwnerId;
            }

            // Walk the actual pick path, not a name lookup. Never write into
            // an xref or generated anonymous graphics (tables, grids, etc.).
            var current=definition;
            var matrix=Matrix3d.Identity;
            foreach(var container in containers)
            {
                if(container.Database!=db)return null;
                if(text is AttributeReference && container==text.OwnerId)continue;
                var insert=tx.GetObject(container,OpenMode.ForRead) as BlockReference;
                if(insert==null||insert.GetType()!=typeof(BlockReference)||
                   !Available(insert,tx)||insert.BlockTableRecord!=current)return null;
                var def=(BlockTableRecord)tx.GetObject(current,OpenMode.ForRead);
                if(def.IsLayout||def.IsAnonymous||def.IsDynamicBlock||def.IsDependent||
                   def.IsFromExternalReference||def.IsFromOverlayReference)return null;
                matrix=insert.BlockTransform*matrix;
                current=insert.OwnerId;
            }
            if(current!=db.CurrentSpaceId||definition==current)return null;
            return new BlockText(id,definition,matrix);
        }

        static Entity CopyText(Entity source)
        {
            if(!(source is AttributeReference a))return (Entity)source.Clone();
            if(a.IsMTextAttribute)return a.MTextAttribute;
            // TEXTEDIT requires standalone TEXT, not an orphaned ATTRIB.
            var t=new DBText();
            t.SetPropertiesFrom(a);
            t.Normal=a.Normal;
            t.TextStyleId=a.TextStyleId;
            t.TextString=a.TextString;
            t.Height=a.Height;
            t.WidthFactor=a.WidthFactor;
            t.Oblique=a.Oblique;
            t.Rotation=a.Rotation;
            t.IsMirroredInX=a.IsMirroredInX;
            t.IsMirroredInY=a.IsMirroredInY;
            t.Position=a.Position;
            t.Justify=a.Justify;
            if(!a.IsDefaultAlignment)t.AlignmentPoint=a.AlignmentPoint;
            return t;
        }

        static string Content(Entity e)=>e is MText m?m.Contents:((DBText)e).TextString;

        internal void Edit(Document doc)
        {
            var db=doc.Database;
            string result;
            // Give the native editor a top-level entity at the clicked instance.
            // Abort even on success so the temporary object never enters the DWG.
            using(var tx=db.TransactionManager.StartTransaction())
            {
                var source=(Entity)tx.GetObject(Id,OpenMode.ForRead);
                var space=(BlockTableRecord)tx.GetObject(db.CurrentSpaceId,OpenMode.ForWrite);
                var copy=CopyText(source);
                var id=space.AppendEntity(copy);
                tx.AddNewlyCreatedDBObject(copy,true);
                copy.TransformBy(ToWorld);
                string before=Content(copy);
                if(Convert.ToInt32(CadApp.GetSystemVariable("TEXTEDITMODE"))==0)
                    doc.Editor.Command("_.TEXTEDIT",id,"");
                else doc.Editor.Command("_.TEXTEDIT",id);
                if(id.IsErased)return;
                var edited=(Entity)tx.GetObject(id,OpenMode.ForRead);
                result=Content(edited);
                if(string.IsNullOrEmpty(result)||result==before||edited.HasFields)return;
            }
            Apply(db,result);
            doc.Editor.Regen();
        }

        internal void Apply(Database db,string value)
        {
            using(var tx=db.TransactionManager.StartTransaction())
            {
                var source=(Entity)tx.GetObject(Id,OpenMode.ForWrite);
                if(source is MText m)m.Contents=value;
                else if(source is AttributeReference a&&a.IsMTextAttribute)
                {
                    using(var mt=a.MTextAttribute){mt.Contents=value;a.MTextAttribute=mt;}
                    a.UpdateMTextAttribute();
                }
                else
                {
                    var t=(DBText)source;
                    t.TextString=value;
                    t.AdjustAlignment(db);
                }
                var def=(BlockTableRecord)tx.GetObject(Definition,OpenMode.ForRead);
                // Include indirect references through every containing definition.
                foreach(ObjectId refId in def.GetBlockReferenceIds(false,true))
                {
                    if(refId.IsErased)continue;
                    var reference=(BlockReference)tx.GetObject(refId,OpenMode.ForRead);
                    if(((LayerTableRecord)tx.GetObject(reference.LayerId,OpenMode.ForRead)).IsLocked)continue;
                    tx.GetObject(refId,OpenMode.ForWrite);
                    reference.RecordGraphicsModified(true);
                }
                tx.Commit();
            }
        }
    }
}
