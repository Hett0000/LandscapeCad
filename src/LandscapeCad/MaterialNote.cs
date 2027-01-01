using System;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using CadApp=Autodesk.AutoCAD.ApplicationServices.Application;

namespace CadPlugins.LandscapeCad
{
    // Per-callout overrides. The schedule continues to use the selected material ID.
    public sealed class MaterialNote
    {
        public string Upper {get;set;}
        public string Lower {get;set;}
        public string Style {get;set;}
        public double Height {get;set;}
        public double Size {get;set;}
        public LabelArrow Arrow {get;set;}
        public bool Mask {get;set;}
        public int Alignment {get;set;}
        public bool Parallel {get;set;}
        public bool Equal {get;set;}
        public bool Common {get;set;}
        internal const int ParallelFlag=4, EqualFlag=8, CommonFlag=16, BranchFlag=32;
        internal int Flags=>Alignment|(Parallel?ParallelFlag:0)|(Equal?EqualFlag:0)|(Common?CommonFlag:0);

        internal static string[] Lines(DrawingItem item)
        {
            var defaults=item.Material.Lines(item.MaterialLayout);
            return new[]{item.MaterialNote?.Upper??defaults[0],item.MaterialNote?.Lower??defaults.ElementAtOrDefault(1)??""};
        }

        internal static MaterialNote Read(MLeader leader,Transaction tx,DrawingItem item,ProjectSettings settings)
        {
            var n=item.MaterialNote??new MaterialNote();
            var lines=Lines(item);
            var units=settings.ActiveScale/settings.MillimetersPerUnit;
            var arrow=leader.ArrowSymbolId;
            string name=arrow.IsNull?"":((BlockTableRecord)tx.GetObject(arrow,OpenMode.ForRead)).Name.ToUpperInvariant();
            using(var text=leader.MText)
                return new MaterialNote{Upper=lines[0],Lower=lines[1],Style=((TextStyleTableRecord)tx.GetObject(text.TextStyleId,OpenMode.ForRead)).Name,
                    Height=leader.TextHeight/units,Size=leader.ArrowSize/units,Mask=text.BackgroundFill,
                    Arrow=name=="_DOT"?LabelArrow.Dot:name=="_OBLIQUE"?LabelArrow.Tick:name=="_NONE"?LabelArrow.None:
                        name=="-0LS_标注_十字"?LabelArrow.Cross:LabelArrow.Arrow,
                    Alignment=n.Alignment,Parallel=n.Parallel,Equal=n.Equal,Common=n.Common};
        }

        // AutoCAD shares the terminal vertex across all lines of one cluster.
        // Add branches from the shared end backwards, after positioning the text.
        internal static void AddBranches(MLeader leader,int line,int flags,Point3d[] points)
        {
            var bend=leader.GetVertex(line,1);
            var leg=bend-leader.GetFirstVertex(line);
            var axis=ViewLabelGeometry.Axis(leader);
            var up=Vector3d.ZAxis.CrossProduct(axis);
            int group=(int)leader.GetLeaderIndexes()[0];
            foreach(var point in points){
                var start=point;
                var joint=bend;
                if((flags&ParallelFlag)!=0 && Math.Abs(leg.DotProduct(up))>1e-7){
                    joint=start+leg*((bend-start).DotProduct(up)/leg.DotProduct(up));
                    if((flags&EqualFlag)!=0)start=joint-leg;
                }else if((flags&CommonFlag)!=0){
                    joint=start+up*((bend-start).DotProduct(up));
                }
                int i=leader.AddLeaderLine(group);
                leader.AddFirstVertex(i,joint);
                leader.AddFirstVertex(i,start);
            }
        }
    }

    public sealed partial class Commands
    {
        internal static bool EditableMaterial(Database db,Transaction tx,ObjectId id)
        {
            if(id.IsNull||id.Database!=db||id.IsErased||!(tx.GetObject(id,OpenMode.ForRead) is MLeader leader)||
               leader.OwnerId!=db.CurrentSpaceId||!leader.Visible||leader.ExtensionDictionary.IsNull||
               !PointLabelGrips.TryLine(leader,out _))return false;
            var layer=(LayerTableRecord)tx.GetObject(leader.LayerId,OpenMode.ForRead);
            if(layer.IsLocked||layer.IsFrozen||layer.IsOff)return false;
            var item=Drawing.ReadItem(leader,tx,Drawing.ReadSettings(db,tx));
            return item?.Role==Drawing.Label&&item.Material!=null&&item.LabelPlacement==LabelPlacement.ViewAligned;
        }

        [CommandMethod("LANDCAD_EDITMATERIAL",CommandFlags.Modal)]
        public void EditMaterialNote()=>Run((doc,db,ed)=>{
            var id=PointScheduleDoubleClick.TakeMaterial(doc);
            if(id.IsNull)id=Pick(ed,"点选物料标注：",false,typeof(MLeader));
            using(var tx=db.TransactionManager.StartTransaction()){
                if(!EditableMaterial(db,tx,id))throw new InvalidOperationException("请选择当前空间可编辑的物料标注。");
                var leader=(MLeader)tx.GetObject(id,OpenMode.ForRead);
                var settings=MaterialSettings(db,tx);
                var item=Drawing.ReadItem(leader,tx,settings);
                using(var dialog=new MaterialNoteDialog(ed,tx,leader,item,settings)){
                    if(CadApp.ShowModalDialog(dialog)!=System.Windows.Forms.DialogResult.OK)return;
                    ApplyMaterialNote(leader,tx,settings,item,dialog.Note,dialog.Heads.ToArray());
                }
                tx.Commit();
            }
        },modelOnly:false);

        internal static void ApplyMaterialNote(MLeader leader,Transaction tx,ProjectSettings settings,DrawingItem item,
            MaterialNote note,Point3d[] heads=null)
        {
            if(!PointLabelGrips.TryLine(leader,out var line))throw new InvalidOperationException("物料引线结构不完整。");
            var db=leader.Database;
            var end=ViewLabelGeometry.End(leader,line);
            var bend=leader.GetVertex(line,1);
            var start=leader.GetFirstVertex(line);
            if(!leader.IsWriteEnabled)leader.UpgradeOpen();
            if(heads!=null){
                var group=(int)leader.GetLeaderIndexes()[0];
                foreach(int i in leader.GetLeaderLineIndexes(group).Cast<int>().OrderByDescending(v=>v).ToArray())
                    if(i!=line)leader.RemoveLeaderLine(i);
                start=heads[0];
            }
            var defaults=item.Material.Lines(item.MaterialLayout);
            if(note.Upper==defaults[0]&&note.Lower==(defaults.ElementAtOrDefault(1)??""))note.Upper=note.Lower=null;
            item.MaterialNote=note;
            var style=ResolveTextStyle(db,tx,settings,note.Style);
            double unit=settings.ActiveScale/settings.MillimetersPerUnit;
            var format=TangentLeaderText.Formatter(tx,style)??LeaderSymbols.Contents;
            using(var text=leader.MText){
                leader.TextStyleId=text.TextStyleId=style;
                text.TextHeight=unit*note.Height;
                text.BackgroundFill=note.Mask;
                text.UseBackgroundColor=note.Mask;
                var lines=MaterialNote.Lines(item);
                text.Contents=format(lines[0])+(lines[1].Length==0?"":@"\P"+format(lines[1]));
                leader.MText=text;
            }
            leader.TextHeight=unit*note.Height;
            leader.ArrowSymbolId=LabelArrows.Resolve(db,tx,note.Arrow);
            leader.ArrowSize=unit*note.Size;
            SetLeaderColor(leader,true);
            ViewLabelGeometry.Configure(leader,SplitMaterial(item));
            leader.SetFirstVertex(line,start);
            leader.SetVertex(line,1,bend);
            var headCount=heads?.Length??leader.GetLeaderLineIndexes((int)leader.GetLeaderIndexes()[0]).Count;
            var flags=note.Flags|(headCount>1?MaterialNote.BranchFlag:0);
            ViewLabelGeometry.SetEnd(leader,line,end,flags);
            if(heads?.Length>1)MaterialNote.AddBranches(leader,line,flags,heads.Skip(1).ToArray());
            PointLabelRotation.Stamp(leader,line,flags);
            Drawing.SaveItem(leader,item,tx,settings);
        }
    }
}
