using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Runtime;
using Clipboard = System.Windows.Forms.Clipboard;
using CadApp = Autodesk.AutoCAD.ApplicationServices.Core.Application;

namespace CadPlugins.LandscapeCad
{
    public sealed partial class Commands
    {
        // Register QQ as a command, before PGP and the fallback UnknownCommand handlers.
        [CommandMethod("QQ", CommandFlags.Modal)]
        [CommandMethod("QLAY", CommandFlags.Modal)]
        [CommandMethod("LANDCAD_LAYERCONTROL", CommandFlags.Modal)]
        public void ControlLayer() => Run((doc,db,ed) =>
        {
            var prompt=new PromptNestedEntityOptions("\n点选要控制图层的对象（可穿透图块和外部参照）或");
            prompt.Keywords.Add("R","R","恢复上一图层状态(R)");
            var pick=ed.GetNestedEntity(prompt);
            if(pick.Status==PromptStatus.Keyword)
            {
                ed.WriteMessage("\n执行 _LayerP 恢复上一图层状态。");
                ed.Command("_LayerP");
                return;
            }
            if(pick.Status!=PromptStatus.OK) return;
            LayerTarget target;
            ObjectId viewport;
            bool locked;
            using(var tr=db.TransactionManager.StartOpenCloseTransaction())
            {
                target=LayerTarget.From(tr,pick.ObjectId,pick.GetContainers());
                viewport=LayerTarget.ActiveViewport(db,tr,ed);
                locked=((LayerTableRecord)tr.GetObject(target.Id,OpenMode.ForRead)).IsLocked;
            }
            ed.WriteMessage("\n对象图层：{0}",target.Source);
            if(target.Reference.Length!=0) ed.WriteMessage("\n外部参照：{0}",target.Reference);
            if(target.Source!=target.Name) ed.WriteMessage("\n当前图纸控制图层：{0}",target.Name);
            bool interactive=!CadHost.Console && (Convert.ToInt32(CadApp.GetSystemVariable("CMDACTIVE")) & 4)==0;
            var options=LayerTarget.Options(!viewport.IsNull,locked);
            string choice=null;
            if(interactive)
            {
                try { Clipboard.SetText(target.Source); }
                catch(ExternalException){ed.WriteMessage("\n剪贴板正忙，未复制图层名。");}
                catch(System.Threading.ThreadStateException){ed.WriteMessage("\n当前环境无法写入剪贴板。");}
                ed.WriteMessage("\n选择图层操作，按 Esc 仅复制图层名。");
                choice=LayerMenu.Pick(options,target.Name);
            }
            if(choice==null)
            {
                var result=ed.GetKeywords(options);
                if(result.Status!=PromptStatus.OK) return;
                choice=result.StringResult;
            }
            if(choice.Length==0)return;
            string action;
            using(var tr=db.TransactionManager.StartTransaction())
            {
                action=target.Apply(db,tr,choice,viewport);
                tr.Commit();
            }
            ed.Regen();
            ed.WriteMessage("\n已{0}图层「{1}」。输入 U 可撤销。",action,target.Name);
        },false);
    }

    // Native popup returns immediately on a mnemonic or click. CAD's keyword prompt
    // omits disabled options, so build the desktop menu from the same keyword list.
    internal static class LayerMenu
    {
        private const uint Disabled=0x1, ReturnCommand=0x100, NoNotify=0x80;
        [StructLayout(LayoutKind.Sequential)]
        private struct MenuInfo
        {
            public uint Size,Mask,Style,MaxHeight;
            public IntPtr Background;
            public uint HelpId;
            public UIntPtr Data;
        }
        [DllImport("user32.dll")] private static extern bool SetMenuInfo(IntPtr menu,ref MenuInfo info);
        [DllImport("user32.dll")] private static extern IntPtr CreatePopupMenu();
        [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern bool AppendMenu(IntPtr menu,uint flags,UIntPtr id,string text);
        [DllImport("user32.dll")] private static extern int TrackPopupMenuEx(IntPtr menu,uint flags,int x,int y,IntPtr window,IntPtr parameters);
        [DllImport("user32.dll")] private static extern bool DestroyMenu(IntPtr menu);

        internal static IntPtr Create(Keyword[] items,string layer)
        {
            var menu=CreatePopupMenu();
            if(menu==IntPtr.Zero)return menu;
            // MIM_STYLE | MNS_NOCHECK removes the empty left checkmark gutter.
            var info=new MenuInfo{Size=(uint)Marshal.SizeOf(typeof(MenuInfo)),Mask=0x10,Style=0x80000000};
            SetMenuInfo(menu,ref info);
            if(!AppendMenu(menu,Disabled,UIntPtr.Zero,layer.Replace("&","&&")) ||
                !AppendMenu(menu,0x800,UIntPtr.Zero,null))
            {
                DestroyMenu(menu);
                return IntPtr.Zero;
            }
            for(int i=0;i<items.Length;i++)
            {
                var item=items[i];
                var caption="&"+item.GlobalName+"  "+item.DisplayName.Split('(')[0];
                if(AppendMenu(menu,item.Enabled?0:Disabled,new UIntPtr((uint)i+1),caption))continue;
                DestroyMenu(menu);
                return IntPtr.Zero;
            }
            return menu;
        }

        internal static string Pick(PromptKeywordOptions options,string layer)
        {
            var owner=Autodesk.AutoCAD.ApplicationServices.Application.MainWindow?.Handle??IntPtr.Zero;
            if(owner==IntPtr.Zero)return null;
            var items=options.Keywords.Cast<Keyword>().ToArray();
            var menu=Create(items,layer);
            if(menu==IntPtr.Zero)return null;
            try
            {
                var point=System.Windows.Forms.Cursor.Position;
                int index=TrackPopupMenuEx(menu,ReturnCommand|NoNotify,point.X+8,point.Y+6,owner,IntPtr.Zero)-1;
                return index>=0 && index<items.Length && items[index].Enabled?items[index].GlobalName:"";
            }
            finally { DestroyMenu(menu); }
        }
    }

    internal sealed class LayerTarget
    {
        internal ObjectId Id;
        internal string Name, Source, Reference;
        private ObjectId leafLayer;
        private ObjectId[] path;

        private void UseLayer(Entity entity)
        {
            Id=entity.LayerId;
            Name=entity.Layer;
            int separator=Name.LastIndexOf('|');
            Source=separator<0?Name:Name.Substring(separator+1);
        }

        internal static LayerTarget From(Transaction tr,ObjectId id,ObjectId[] parents)
        {
            var entity=tr.GetObject(id,OpenMode.ForRead) as Entity;
            if(entity==null) throw new InvalidOperationException("无法读取对象图层。");
            if(entity is BlockReference)
                throw new InvalidOperationException("未能识别图块内部元素，请直接点选块内的线条或文字。");
            if(entity is Vertex2d || entity is PolylineVertex3d)
                entity=(Entity)tr.GetObject(entity.OwnerId,OpenMode.ForRead);
            parents=parents??Array.Empty<ObjectId>();
            // A picked ATTRIB may omit its owning INSERT from GetContainers().
            if(entity is AttributeReference && (parents.Length==0||parents[0]!=entity.OwnerId)){
                var full=new ObjectId[parents.Length+1];
                full[0]=entity.OwnerId;
                parents.CopyTo(full,1);
                parents=full;
            }
            var result=new LayerTarget {path=parents,Reference=""};
            result.UseLayer(entity);
            result.leafLayer=result.Id;
            // The pick path is ordered inside out. Only qualified xref names
            // need the rest of the path for the command-line reference trail.
            var refs=result.Name.IndexOf('|')>=0?new List<string>():null;
            foreach(var parent in parents)
            {
                if(result.Source!="0"&&refs==null)break;
                if(!(tr.GetObject(parent,OpenMode.ForRead) is BlockReference insert)) continue;
                if(result.Source=="0")result.UseLayer(insert);
                if(refs==null)continue;
                var definition=(BlockTableRecord)tr.GetObject(insert.BlockTableRecord,OpenMode.ForRead);
                if(definition.IsFromExternalReference || definition.IsFromOverlayReference)
                    refs.Insert(0,definition.Name.Split('|').Last());
            }
            if(refs!=null)result.Reference=string.Join(" → ",refs);
            return result;
        }

        internal static ObjectId ActiveViewport(Database db,Transaction tr,Editor ed)
        {
            if(db.TileMode || db.CurrentSpaceId!=SymbolUtilityServices.GetBlockModelSpaceId(db))
                return ObjectId.Null;
            var id=ed.CurrentViewportObjectId;
            return !id.IsNull && tr.GetObject(id,OpenMode.ForRead) is Viewport view && view.Number>1
                ? id : ObjectId.Null;
        }

        internal static PromptKeywordOptions Options(bool floating,bool locked)
        {
            var options=new PromptKeywordOptions("\n选择图层操作 <仅复制图层名>"){AllowNone=true};
            options.Keywords.Add("C","C","关闭图层(C)");
            options.Keywords.Add("D","D","冻结图层(D)");
            options.Keywords.Add("F","F","隔离图层(F)");
            options.Keywords.Add("V","V","视口冻结(V)",true,floating);
            options.Keywords.Add("L","L",locked?"解锁图层(L)":"锁定图层(L)");
            return options;
        }

        internal string Apply(Database db,Transaction tr,string action,ObjectId viewport)
        {
            var layer=(LayerTableRecord)tr.GetObject(Id,OpenMode.ForRead);
            switch(action)
            {
                case "V":
                    if(viewport.IsNull || !(tr.GetObject(viewport,OpenMode.ForWrite) is Viewport view) || view.Number<=1)
                        throw new InvalidOperationException("请先激活布局中的模型视口。");
                    view.FreezeLayersInViewport(new[]{Id}.GetEnumerator());
                    return "在当前视口冻结";
                case "F":
                    // Defer the full walk until isolation. Keep the source geometry
                    // on layer 0 visible even when its effective layer is inherited.
                    var containers=new HashSet<ObjectId>{leafLayer};
                    foreach(var parent in path)
                        if(tr.GetObject(parent,OpenMode.ForRead) is BlockReference insert)
                            containers.Add(insert.LayerId);
                    var table=(LayerTable)tr.GetObject(db.LayerTableId,OpenMode.ForRead);
                    if(db.Clayer!=Id && !containers.Contains(db.Clayer))
                    {
                        foreach(var candidate in new[]{Id}.Concat(containers))
                        {
                            var current=(LayerTableRecord)tr.GetObject(candidate,OpenMode.ForRead);
                            if(current.IsDependent || current.IsFrozen || current.IsOff || current.IsLocked) continue;
                            db.Clayer=candidate;
                            break;
                        }
                    }
                    foreach(ObjectId other in table)
                    {
                        if(other==Id || containers.Contains(other)) continue;
                        var record=(LayerTableRecord)tr.GetObject(other,OpenMode.ForRead);
                        if(record.IsOff) continue;
                        tr.GetObject(other,OpenMode.ForWrite);
                        record.IsOff=true;
                    }
                    return "隔离";
                case "D":
                    if(db.Clayer==Id) throw new InvalidOperationException("当前图层不能冻结。请先将其他图层设为当前图层。");
                    tr.GetObject(Id,OpenMode.ForWrite);
                    layer.IsFrozen=true;
                    return "冻结";
                case "C":
                    tr.GetObject(Id,OpenMode.ForWrite);
                    layer.IsOff=true;
                    return "关闭";
                case "L":
                    tr.GetObject(Id,OpenMode.ForWrite);
                    layer.IsLocked=!layer.IsLocked;
                    return layer.IsLocked?"锁定":"解锁";
                default: throw new InvalidOperationException("未知图层操作。");
            }
        }
    }
}
