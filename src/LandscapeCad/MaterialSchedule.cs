using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using CadApp = Autodesk.AutoCAD.ApplicationServices.Application;

namespace CadPlugins.LandscapeCad
{
    public sealed partial class Commands
    {
        internal static bool IsMaterialSchedule(DrawingItem item) =>
            item?.Role==Drawing.Table && item.Category=="Material" && item.MaterialRows!=null;

        [CommandMethod("LANDCAD_PAVETABLE",CommandFlags.Modal)]
        public void PavingTable()=>Run((doc,db,ed)=>{
            var candidates=new Dictionary<ObjectId,MaterialVariant>();
            using(var tx=db.TransactionManager.StartOpenCloseTransaction())
            {
                var settings=MaterialSettings(db,tx);
                foreach(ObjectId id in (BlockTableRecord)tx.GetObject(db.CurrentSpaceId,OpenMode.ForRead))
                {
                    if(id.ObjectClass.DxfName!="MULTILEADER") continue;
                    var leader=(MLeader)tx.GetObject(id,OpenMode.ForRead);
                    var item=Drawing.ReadItem(leader,tx,settings);
                    if(item?.Role==Drawing.Label && item.Material!=null) candidates.Add(id,item.Material);
                }
            }
            if(candidates.Count==0) throw new InvalidOperationException("当前空间中没有物料标注。");
            var ids=SelectMaterialMarks(ed,db,candidates.Keys.ToArray());
            if(ids.Length==0) throw new InvalidOperationException("所选内容没有物料标注。");
            var spec=new DrawingItem{Role=Drawing.Table,Category="Material",
                Sources=ids.Select(id=>id.Handle.ToString()).ToArray(),
                MaterialRows=ids.Select(id=>candidates[id]).GroupBy(m=>m.SpecKey,StringComparer.OrdinalIgnoreCase)
                    .Select(group=>group.First().Copy()).ToList()};
            var options=new PromptPointOptions("\n指定物料表插入点或");
            options.Keywords.Add("M","M","更新已有物料表(M)");
            var point=ed.GetPoint(options);
            if(point.Status==PromptStatus.Keyword)
                SaveMaterialSchedule(db,spec,Pick(ed,"请选择要更新的物料表：",false,typeof(Table)),Point3d.Origin);
            else if(point.Status==PromptStatus.OK)
                SaveMaterialSchedule(db,spec,ObjectId.Null,point.Value.TransformBy(ed.CurrentUserCoordinateSystem));
            else return;
            ed.WriteMessage("\n已汇总 {0} 条物料标注，共 {1} 条规格。",ids.Length,spec.MaterialRows.Count);
        },modelOnly:false);

        private static ObjectId[] SelectMaterialMarks(Editor ed,Database db,ObjectId[] candidates)
        {
            const string keys="[全部(A)]";
            var filter=new SelectionFilter(new[]{new TypedValue((int)DxfCode.Start,"MULTILEADER")});
            var options=new PromptSelectionOptions{SingleOnly=true,RejectObjectsFromNonCurrentSpace=true,
                MessageForAdding="\n点选或框选物料标注，或 "+keys};
            options.RemoveKeywordsFromFullList(SubtractedKeywords.AddRemove);
            options.SetKeywords(keys,"A");
            bool all=false;
            options.KeywordInput+=(s,e)=>{
                if(!string.Equals(e.Input,"A",StringComparison.OrdinalIgnoreCase)) return;
                all=true;
                e.AddObjects(candidates);
            };
            var result=ed.GetSelection(options,filter);
            if(result.Status!=PromptStatus.OK) throw new OperationCanceledException();
            if(all) return candidates;
            var first=result.Value.GetObjectIds().Intersect(candidates).ToArray();
            using(var tx=db.TransactionManager.StartOpenCloseTransaction())
            {
                var picked=first.Select(id=>(Entity)tx.GetObject(id,OpenMode.ForRead)).ToList();
                try
                {
                    foreach(var item in picked) item.Highlight();
                    var more=ed.GetSelection(new PromptSelectionOptions{RejectObjectsFromNonCurrentSpace=true,
                        MessageForAdding="\n继续选择物料标注，空格确认"},filter);
                    if(more.Status==PromptStatus.Cancel) throw new OperationCanceledException();
                    return more.Status==PromptStatus.OK?first.Union(more.Value.GetObjectIds()).Intersect(candidates).ToArray():first;
                }
                finally { foreach(var item in picked) item.Unhighlight(); }
            }
        }

        private static bool EditMaterialSchedule(Database db,ObjectId id)
        {
            DrawingItem spec;
            using(var tx=db.TransactionManager.StartOpenCloseTransaction())
            {
                var table=(Table)tx.GetObject(id,OpenMode.ForRead);
                spec=Drawing.ReadItem(table,tx,Drawing.ReadSettings(db,tx));
                if(!IsMaterialSchedule(spec)) return false;
                if(table.OwnerId!=db.CurrentSpaceId)throw new InvalidOperationException("请选择当前空间的物料表。");
                if(Drawing.IsLocked(table,tx)) throw new InvalidOperationException("物料表图层已锁定。");
            }
            using(var editor=new MaterialManager(spec.MaterialRows,null,null))
            {
                if(CadApp.ShowModalDialog(editor)!=System.Windows.Forms.DialogResult.OK) return true;
                spec.MaterialRows=editor.Result;
            }
            SaveMaterialSchedule(db,spec,id,Point3d.Origin);
            return true;
        }

        internal static void SaveMaterialSchedule(Database db,DrawingItem spec,ObjectId id,Point3d position)
        {
            using(var tx=db.TransactionManager.StartTransaction())
            {
                var settings=MaterialSettings(db,tx);
                var space=(BlockTableRecord)tx.GetObject(db.CurrentSpaceId,OpenMode.ForRead);
                Table table;
                if(id.IsNull)
                {
                    table=new Table{TableStyle=db.Tablestyle,Position=position};
                    Drawing.Append(space,tx,table,Drawing.Layer(db,tx,"铺装-材料表",0xFFFFFF));
                }
                else
                {
                    table=(Table)tx.GetObject(id,OpenMode.ForRead);
                    if(!IsMaterialSchedule(Drawing.ReadItem(table,tx,settings)) || table.OwnerId!=space.ObjectId)
                        throw new InvalidOperationException("请选择当前空间由物料标注生成的物料表。");
                    if(Drawing.IsLocked(table,tx)) throw new InvalidOperationException("物料表图层已锁定。");
                    table.UpgradeOpen();
                }
                WriteMaterialSchedule(table,spec.MaterialRows,settings.ModelTableHeight,TableTextStyle(db,tx,settings));
                Drawing.SaveItem(table,spec,tx,settings);
                tx.Commit();
            }
        }

        private static void WriteMaterialSchedule(Table table,List<MaterialVariant> rows,double height,ObjectId style)
        {
            var cells=new List<string[]>{new[]{"序号","类型","名称","颜色","饰面","规格","单位","备注"}};
            cells.AddRange(rows.Select((m,i)=>new[]{(i+1).ToString(),m.Type,m.Name,m.Color,m.Finish,m.Spec,m.Unit,m.Notes}));
            int n=cells[0].Length;
            if(table.Rows.Count>0 && table.Columns.Count>0)
            {
                if(table.Cells[0,0].IsMerged==true) table.UnmergeCells(table.Cells[0,0].GetMergeRange());
                table.DeleteContent(CellRange.Create(table,0,0,table.Rows.Count-1,table.Columns.Count-1));
            }
            table.SetSize(cells.Count+1,n);
            table.IsTitleSuppressed=false;
            table.IsHeaderSuppressed=false;
            table.HorizontalCellMargin=height*.22;
            table.VerticalCellMargin=height*.08;
            table.SetRowHeight(height*1.75);
            table.Rows[0].Height=height*2;
            using(var measure=new MText{TextStyleId=style,TextHeight=height,Width=0})
            {
                for(int c=0;c<n;c++)
                {
                    double width=height*2;
                    foreach(var value in cells.Select(row=>row[c]).Where(v=>!string.IsNullOrEmpty(v)).Distinct())
                    {
                        measure.Contents=EscapeText(value);
                        width=Math.Max(width,measure.ActualWidth);
                    }
                    table.Columns[c].Width=width+height*.95;
                    for(int r=0;r<cells.Count;r++) Set(r+1,c,cells[r][c],height);
                }
            }
            var title=CellRange.Create(table,0,0,0,n-1);
            table.UnmergeCells(title);
            table.MergeCells(title);
            Set(0,0,"物料表",height*1.2);
            table.GenerateLayout();
            table.RecomputeTableBlock(true);
            table.RecordGraphicsModified(true);
            void Set(int r,int c,string value,double size)
            {
                var cell=table.Cells[r,c];
                cell.TextStyleId=style;
                cell.TextHeight=size;
                cell.TextString=EscapeText(value??"");
                cell.Alignment=CellAlignment.MiddleCenter;
            }
        }
    }
}
