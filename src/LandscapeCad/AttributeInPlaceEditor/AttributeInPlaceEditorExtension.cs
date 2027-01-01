using System;
using System.Collections.Generic;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using AcApplication = Autodesk.AutoCAD.ApplicationServices.Core.Application;

namespace CadPlugins.AttributeInPlaceEditor
{
    public sealed class AttributeInPlaceEditorExtension
    {
        private static readonly TimeSpan DoubleClickMaximumAge = TimeSpan.FromSeconds(2.0);
        // The double-click macro may clear PICKFIRST before AIPEDIT starts.
        // Resolve the leaf at the cursor while the original view is still active.
        internal static ObjectId Capture(Document doc, Point3d point,out ObjectId leader)=>
            Capture(doc,point,out leader,out _);

        internal static ObjectId Capture(Document doc, Point3d point,out ObjectId leader,out ObjectId picked)
        {
            var id=PickTarget(doc,point,out _,out leader,out picked);
            if(!id.IsNull)DoubleClickCapture.Capture(doc,point);
            return id;
        }

        internal static ObjectId PickTarget(Document doc, Point3d point,out BlockText blockText)=>
            PickTarget(doc,point,out blockText,out _,out _);

        static ObjectId PickTarget(Document doc,Point3d point,out BlockText blockText,out ObjectId leader,out ObjectId picked)
        {
            picked=ObjectId.Null;
            leader=ObjectId.Null;
            blockText=null;
            var editor=doc.Editor;
            var options=new PromptNestedEntityOptions("\n指定块内文字")
            {
                UseNonInteractivePickPoint=true,
                NonInteractivePickPoint=point.TransformBy(editor.CurrentUserCoordinateSystem.Inverse())
            };
            var hit=editor.GetNestedEntity(options);
            if(hit.Status!=PromptStatus.OK||hit.ObjectId.IsNull||hit.ObjectId.Database!=doc.Database)return ObjectId.Null;
            var containers=hit.GetContainers()??Array.Empty<ObjectId>();
            picked=containers.Length==0?hit.ObjectId:containers[containers.Length-1];
            var type=hit.ObjectId.ObjectClass;
            if(type==RXObject.GetClass(typeof(MLeader))&&containers.Length==0){leader=hit.ObjectId;return ObjectId.Null;}
            bool isText=type.IsDerivedFrom(RXObject.GetClass(typeof(DBText)))||type==RXObject.GetClass(typeof(MText));
            if(!isText&&containers.Length==0&&type!=RXObject.GetClass(typeof(BlockReference)))return ObjectId.Null;
            using(var tx=doc.Database.TransactionManager.StartOpenCloseTransaction())
            {
                if(isText&&UserSettings.IsEnabled)
                {
                    if(type.IsDerivedFrom(RXObject.GetClass(typeof(AttributeReference)))&&
                       DirectAttribute(hit.ObjectId,doc.Database,tx))return hit.ObjectId;
                    blockText=BlockText.Resolve(doc.Database,tx,hit.ObjectId,containers);
                    if(blockText!=null)return blockText.Id;
                }
                // A picked line belongs to the definition. EATTEDIT needs the
                // actual outer INSERT in this space, never the definition or line.
                return AttributeBlock(picked,doc.Database,tx);
            }
        }

        internal static ObjectId AttributeBlock(ObjectId id,Database db,Transaction tx)
        {
            if(id.IsNull||id.IsErased||id.Database!=db)return ObjectId.Null;
            var item=tx.GetObject(id,OpenMode.ForRead);
            if(item is AttributeReference a)item=tx.GetObject(a.OwnerId,OpenMode.ForRead);
            if(!(item is BlockReference block)||block.GetType()!=typeof(BlockReference)||
               block.OwnerId!=db.CurrentSpaceId||!block.Visible||block.AttributeCollection.Count==0)return ObjectId.Null;
            var layer=(LayerTableRecord)tx.GetObject(block.LayerId,OpenMode.ForRead);
            if(layer.IsLocked||layer.IsOff||layer.IsFrozen)return ObjectId.Null;
            var def=(BlockTableRecord)tx.GetObject(block.BlockTableRecord,OpenMode.ForRead);
            return def.IsFromExternalReference||def.IsFromOverlayReference?ObjectId.Null:block.ObjectId;
        }

        internal static bool DirectAttribute(ObjectId id,Database db,Transaction tx)
        {
            var attribute=tx.GetObject(id,OpenMode.ForRead) as AttributeReference;
            if (!Editable(attribute,tx)||attribute.OwnerId.IsNull) return false;
            var owner=tx.GetObject(attribute.OwnerId,OpenMode.ForRead) as BlockReference;
            if(owner==null||!owner.Visible||owner.OwnerId!=db.CurrentSpaceId) return false;
            var layer=(LayerTableRecord)tx.GetObject(owner.LayerId,OpenMode.ForRead);
            var definition=(BlockTableRecord)tx.GetObject(owner.BlockTableRecord,OpenMode.ForRead);
            return !layer.IsLocked&&!layer.IsOff&&!layer.IsFrozen&&!definition.IsFromExternalReference&&!definition.IsFromOverlayReference;
        }

        [CommandMethod("AIPEDIT", CommandFlags.UsePickSet | CommandFlags.NoHistory)]
        public void EditFromDoubleClick()
        {
            var doc=AcApplication.DocumentManager.MdiActiveDocument;
            if(doc==null)return;
            var editor=doc.Editor;
            var captured=CadPlugins.LandscapeCad.PointScheduleDoubleClick.TakeAttribute(doc);
            try
            {
                Point3d point;
                bool fresh=DoubleClickCapture.TryConsume(doc,DoubleClickMaximumAge,out point);
                if(!fresh&&!captured.IsNull)return;
                ObjectId blockId=ObjectId.Null;
                if(!captured.IsNull&&captured.ObjectClass==RXObject.GetClass(typeof(BlockReference)))
                {
                    // The original INSERT remains authoritative even after PICKFIRST
                    // changes or the cursor moves to another instance.
                    using(var tx=doc.Database.TransactionManager.StartOpenCloseTransaction())
                        blockId=AttributeBlock(captured,doc.Database,tx);
                    if(blockId.IsNull)return;
                }
                else if(fresh)
                {
                    var target=PickTarget(doc,point,out var blockText);
                    if(!captured.IsNull && target!=captured)return;
                    if(target.IsNull)return;
                    if(target.ObjectClass==RXObject.GetClass(typeof(BlockReference)))blockId=target;
                    else
                    {
                        // Passing an ATTRIB as implied selection can select the INSERT
                        // instead. Supply the exact click to AutoCAD's nested picker.
                        editor.SetImpliedSelection(new ObjectId[0]);
                        if(blockText!=null)blockText.Edit(doc);
                        else editor.Command("_.ATTIPEDIT","_non",point.TransformBy(editor.CurrentUserCoordinateSystem.Inverse()));
                        return;
                    }
                }

                if(blockId.IsNull)
                using(var tx=doc.Database.TransactionManager.StartOpenCloseTransaction())
                {
                    foreach(var id in GetImpliedEntities(editor))
                    {
                        blockId=AttributeBlock(id,doc.Database,tx);
                        if(!blockId.IsNull)break;
                    }
                }
                if(!blockId.IsNull)
                {
                    editor.SetImpliedSelection(new ObjectId[0]);
                    editor.Command("_.EATTEDIT",blockId);
                }
            }
            catch(Autodesk.AutoCAD.Runtime.Exception error) when(error.ErrorStatus==ErrorStatus.UserBreak) {}
            catch(System.Exception error)
            {
                editor.WriteMessage("\n块内文字编辑失败："+error.Message);
            }
        }
        [CommandMethod("AIPON")]
        public void Enable()
        {
            var persisted = UserSettings.SetEnabled(true);
            WriteMessage(persisted
                ? "\n双击编辑块内文字已启用。"
                : "\n无法保存用户设置，原位编辑设置未更改。");
        }

        [CommandMethod("AIPOFF")]
        public void Disable()
        {
            var persisted = UserSettings.SetEnabled(false);
            WriteMessage(persisted
                ? "\n双击编辑块内文字已停用，双击图块时恢复默认编辑方式。"
                : "\n无法保存用户设置，原位编辑设置未更改。");
        }

        [CommandMethod("AIPSTATUS")]
        public void Status()
        {
            var enabledText = UserSettings.IsEnabled ? "已启用" : "已停用";
            var pickFirst = GetSystemVariableInt("PICKFIRST", 0);
            var doubleClickEdit = GetSystemVariableInt("DBLCLKEDIT", 0);
            WriteMessage("\n双击编辑块内文字: " + enabledText +
                         "；PICKFIRST=" + pickFirst +
                         "；DBLCLKEDIT=" + doubleClickEdit + "。");

            if (pickFirst != 1 || doubleClickEdit != 1)
            {
                WriteMessage("\n提示：原生双击菜单建议将 PICKFIRST 和 DBLCLKEDIT 设为 1。");
            }
        }

        private static List<ObjectId> GetImpliedEntities(Editor editor)
        {
            var result = new List<ObjectId>();
            var selection = editor.SelectImplied();
            if (selection.Status != PromptStatus.OK || selection.Value == null)
            {
                return result;
            }

            foreach (SelectedObject selectedObject in selection.Value)
            {
                if (selectedObject != null && !selectedObject.ObjectId.IsNull)
                {
                    result.Add(selectedObject.ObjectId);
                }
            }

            return result;
        }

        internal static bool Editable(AttributeReference attribute,Transaction transaction)
        {
            if(attribute==null||attribute.Invisible||attribute.IsConstant||!attribute.Visible||
               string.IsNullOrEmpty(attribute.TextString))return false;
            var layer=(LayerTableRecord)transaction.GetObject(attribute.LayerId,OpenMode.ForRead);
            return !layer.IsOff&&!layer.IsFrozen&&!layer.IsLocked;
        }

        private static int GetSystemVariableInt(string name, int fallback)
        {
            try
            {
                return Convert.ToInt32(AcApplication.GetSystemVariable(name));
            }
            catch
            {
                return fallback;
            }
        }

        private static void WriteMessage(string message)
        {
            var document = AcApplication.DocumentManager.MdiActiveDocument;
            if (document != null)
            {
                document.Editor.WriteMessage(message);
            }
        }
    }
}
