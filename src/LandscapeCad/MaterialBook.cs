using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Runtime;
using CadApp = Autodesk.AutoCAD.ApplicationServices.Application;
using Forms = System.Windows.Forms;

namespace CadPlugins.LandscapeCad
{
    // One stable ID per specification. The picker groups rows by their common finish.
    public sealed class MaterialVariant
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string Type { get; set; } = "";
        public string Name { get; set; } = "";
        public string Color { get; set; } = "";
        public short ColorIndex { get; set; }
        public string Finish { get; set; } = "";
        public string Spec { get; set; } = "";
        public string MethodHint { get; set; } = "";
        public string Unit { get; set; } = "m²";
        public string Notes { get; set; } = "";

        internal string Description => string.Concat(Color?.Trim(),Finish?.Trim(),Name?.Trim());

        internal MaterialVariant Copy() => (MaterialVariant)MemberwiseClone();
        internal static string Clean(string text) => (text ?? "").Replace('\r',' ').Replace('\n',' ').Trim();
        internal void Normalize()
        {
            Type=Clean(Type); Name=Clean(Name); Color=Clean(Color); Finish=Clean(Finish);
            Spec=Clean(Spec); MethodHint=Clean(MethodHint); Unit=Clean(Unit); Notes=Clean(Notes);
        }
        internal string Family => string.Join("\t", Type, Name, Color, Finish);
        private static string Dimensions(string text) => text.Replace(" ","").Replace('x','×').Replace('X','×').Replace('*','×');
        internal string SpecKey => Family + "\t" + Dimensions(Spec);
        internal string Key => SpecKey + "\t" + Clean(MethodHint);
        internal bool Matches(string type,string search)
        {
            if (!string.IsNullOrEmpty(type) && Type!=type) return false;
            var haystack=Family+"\t"+Spec+"\t"+MethodHint+"\t"+Notes;
            var dimensions=Dimensions(Spec);
            return search.Split(new[]{' '},StringSplitOptions.RemoveEmptyEntries)
                .All(w=>haystack.IndexOf(w,StringComparison.CurrentCultureIgnoreCase)>=0 ||
                        dimensions.IndexOf(Dimensions(w),StringComparison.OrdinalIgnoreCase)>=0);
        }
        private string WithHint(string text)
        {
            var hint=Clean(MethodHint);
            return hint.Length==0?text:text.TrimEnd()+" "+hint;
        }
        internal string SpecCaption => WithHint(string.IsNullOrWhiteSpace(Spec)?"未指定规格":Spec);
        internal string[] Lines(int layout)
        {
            var description=Description;
            if(string.IsNullOrWhiteSpace(Spec)) return new[]{WithHint(description)};
            if(layout==1) return new[]{Spec,WithHint(description)};
            if(layout==2) return new[]{description,WithHint(Spec)};
            return new[]{WithHint(Spec+" "+description)};
        }
    }

    internal sealed class MaterialBook
    {
        const string Key = "LANDSCAPECAD_MATERIALS_V1";
        public List<MaterialVariant> Rows {get;set;} = new List<MaterialVariant>();
        public string LastId {get;set;}
        public int Layout {get;set;}

        internal IEnumerable<MaterialVariant[]> Families(string type,string search) =>
            Rows.Where(m=>m.Matches(type,search.Trim()))
                .GroupBy(m=>m.Family,StringComparer.OrdinalIgnoreCase)
                .Select(group=>group.ToArray());

        internal static MaterialBook Read(Database db, Transaction tx)
        {
            var root=(DBDictionary)tx.GetObject(db.NamedObjectsDictionaryId,OpenMode.ForRead);
            var book=Drawing.Read<MaterialBook>(root,Key,tx);
            if(book==null) return Examples();
            // Match only unchanged factory records. Keep their IDs for existing leaders.
            var defaults=Examples().Rows;
            foreach(var row in book.Rows)
            {
                var sample=defaults.Take(6).FirstOrDefault(r=>r.Id==row.Id);
                if(sample==null || row.Type!=sample.Type || row.Spec!=sample.Spec || row.Notes!=sample.Notes ||
                    row.Unit!=sample.Unit || row.Finish!=sample.Finish || row.Name!=sample.Color+"花岗岩") continue;
                var oldColor=sample.Color=="芝麻灰"?"浅灰":sample.Color=="芝麻黑"?"深灰":"米黄";
                if(row.Color==oldColor) {row.Name=sample.Name; row.Color=sample.Color;}
            }
            return book;
        }
        internal void Save(Database db,Transaction tx)
        {
            var root=(DBDictionary)tx.GetObject(db.NamedObjectsDictionaryId,OpenMode.ForRead);
            Drawing.Write(root,Key,this,tx);
        }
        internal static string Check(MaterialVariant row,HashSet<string> keys)
        {
            row.Normalize();
            if(row.Type.Length==0 || row.Name.Length==0) return "请填写类型和名称。";
            if(!keys.Add(row.Key)) return "同一品种下已有相同规格和做法提示，请合并重复行。";
            return null;
        }
        internal static MaterialBook Examples()
        {
            var book=new MaterialBook();
            void Add(string type,string name,string color,string finish,string note,params string[] specs)
            {
                foreach(var spec in specs) book.Rows.Add(new MaterialVariant {
                    Id="sample-"+book.Rows.Count, Type=type, Name=name, Color=color, Finish=finish, Spec=spec, Notes=note });
            }
            Add("天然石材","花岗岩","芝麻灰","火烧面","园路铺面","600×300×30","600×300×50","300×300×30");
            Add("天然石材","花岗岩","芝麻黑","荔枝面","波打线","600×150×30","600×200×30");
            Add("天然石材","花岗岩","黄金麻","火烧面","广场铺面","600×300×30");
            Add("铺装砖","陶土砖","红棕","自然面","步道","200×100×50","240×115×50");
            Add("铺装砖","透水砖","中灰","透水面","园路铺面","200×100×60","300×150×60");
            Add("木材","防腐木","原木色","拉丝面","木平台","1200×100×30");
            Add("金属","不锈钢收边","银灰","拉丝面","铺装收边","100×5");
            book.Rows.Last().Unit="m";
            return book;
        }
        internal static IEnumerable<MaterialVariant> FromDrawing(Database db,Transaction tx,ProjectSettings settings)
        {
            var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach(ObjectId id in (BlockTableRecord)tx.GetObject(db.CurrentSpaceId,OpenMode.ForRead))
            {
                var kind=id.ObjectClass.DxfName;
                if(kind!="LWPOLYLINE" && kind!="INSERT" && kind!="MULTILEADER") continue;
                var item=Drawing.ReadItem((Entity)tx.GetObject(id,OpenMode.ForRead),tx,settings);
                if(item==null) continue;
                var row=item.Material?.Copy();
                if(item.Role==Drawing.PavingArea)
                    row=new MaterialVariant{Type="图面铺装",Name=item.Name,Spec=item.Specification,Notes=item.Notes};
                if(row==null) continue;
                row.Normalize();
                if(row.Name.Length>0 && seen.Add(row.Key)) yield return row;
            }
        }
    }

    public sealed partial class Commands
    {
        // A floating viewport edits model space even though the layout tab is active.
        internal static ProjectSettings MaterialSettings(Database db,Transaction tx,bool initialize=false)
        {
            bool paper=db.CurrentSpaceId!=SymbolUtilityServices.GetBlockModelSpaceId(db);
            var settings=paper?Drawing.ReadSettings(db,tx):Settings(db,tx);
            if(initialize&&string.IsNullOrEmpty(settings.ProjectId))Drawing.SaveSettings(db,tx,settings);
            // Only the transient rendering settings use paper units. Never persist
            // these overrides as the drawing's model scale or insertion units.
            if(paper){
                settings.MillimetersPerUnit=1;
                settings.Scale=1;
                settings.TangentScale=TangentPlotScale.IsLoaded?1d:(double?)null;
            }
            return settings;
        }

        internal static bool SplitMaterial(DrawingItem item) => item.Material != null &&
            !string.IsNullOrWhiteSpace(MaterialNote.Lines(item)[1]);

        internal static string MaterialContents(MaterialVariant material,int layout,Func<string,string> format=null) =>
            string.Join("\\P",material.Lines(layout).Select(format ?? LeaderSymbols.Contents));

        [CommandMethod("LANDCAD_MATERIAL",CommandFlags.Modal)]
        public void MaterialLabel() => Run((doc,db,ed)=>
        {
            using(var tx=db.TransactionManager.StartOpenCloseTransaction())
                MaterialPicker.Open(doc,MaterialBook.Read(db,tx));
        },modelOnly:false);

        [CommandMethod("LANDCAD_MATERIALS",CommandFlags.Modal)]
        public void ManageMaterials() => Run((doc,db,ed)=>
        {
            var picker=MaterialPicker.Active(doc);
            MaterialBook book;
            using(var tx=db.TransactionManager.StartOpenCloseTransaction()) book=MaterialBook.Read(db,tx);
            MaterialVariant[] Import()
            {
                using(var tx=db.TransactionManager.StartOpenCloseTransaction())
                    return MaterialBook.FromDrawing(db,tx,Drawing.ReadSettings(db,tx)).ToArray();
            }
            using(var editor=new MaterialManager(book.Rows,picker?.Selected?.Id??book.LastId,Import))
            {
                if(CadApp.ShowModalDialog(editor)!=Forms.DialogResult.OK) return;
                var updated=new MaterialBook {Rows=editor.Result,LastId=editor.SelectedId,Layout=picker?.LayoutIndex??book.Layout};
                using(var tx=db.TransactionManager.StartTransaction())
                {
                    updated.Save(db,tx);
                    tx.Commit();
                }
                picker?.Reload(updated);
            }
        },modelOnly:false);

        internal static void ReplaceMaterial(MLeader leader,Transaction tx,ProjectSettings settings,MaterialVariant row)
        {
            if(leader.OwnerId!=leader.Database.CurrentSpaceId)throw new InvalidOperationException("请选择当前空间的物料标注。");
            var item=Drawing.ReadItem(leader,tx,settings);
            if(item?.Role!=Drawing.Label || item.Material==null || !PointLabelGrips.TryLine(leader,out var line))
                throw new InvalidOperationException("请选择本插件生成的物料标注。");
            if(Drawing.IsLocked(leader,tx)) throw new InvalidOperationException("物料标注所在图层已锁定。");
            var end=LabelTextPosition(leader,line,item.LabelPlacement);
            item.Material=row.Copy();
            if(item.MaterialNote!=null){
                item.MaterialNote.Upper=item.MaterialNote.Lower=null;
                ApplyMaterialNote(leader,tx,settings,item,item.MaterialNote);
                return;
            }
            if(!leader.IsWriteEnabled) leader.UpgradeOpen();
            using(var text=leader.MText)
            {
                text.Contents=MaterialContents(row,item.MaterialLayout,TangentLeaderText.Formatter(tx,text.TextStyleId));
                leader.MText=text;
            }
            SetLeaderColor(leader,true);
            ViewLabelGeometry.Configure(leader,SplitMaterial(item));
            PlaceLabelText(leader,line,end,item.LabelPlacement);
            Drawing.SaveItem(leader,item,tx,settings);
        }

        internal static MLeader CreateMaterialLabel(Editor ed,Database db,Transaction tx,ProjectSettings settings,
            MaterialVariant row,int layout,Autodesk.AutoCAD.Geometry.Point3d anchor,bool diagonal,IndexSymbol.Guides guides=null)
        {
            var item=new DrawingItem { Role=Drawing.Label, LabelPlacement=LabelPlacement.ViewAligned,
                Material=row.Copy(), MaterialLayout=layout, Sources=Array.Empty<string>() };
            var space=(BlockTableRecord)tx.GetObject(db.CurrentSpaceId,OpenMode.ForRead);
            var format=TangentLeaderText.Formatter(tx,OutputTextStyle(db,tx,settings));
            return CreateInteractiveLabel(ed,db,tx,space,settings,item,
                new DrawingItem{Role=Drawing.PavingArea,Name=row.Name},anchor,MaterialContents(row,layout,format),diagonal,guides);
        }

        [CommandMethod("LANDCAD_PLACEMATERIAL",CommandFlags.Modal)]
        public void PlaceMaterial() => Run((doc,db,ed)=>
        {
            var picker=MaterialPicker.Active(doc);
            if(picker==null) { MaterialLabel(); return; }
            RunMaterialSession(doc,()=>MaterialPicker.Active(doc)==picker,
                ()=> (picker.Selected,picker.LayoutIndex,picker.Diagonal),picker.Reload);
        },modelOnly:false);

        internal static void RunMaterialSession(Autodesk.AutoCAD.ApplicationServices.Document doc,Func<bool> active,
            Func<(MaterialVariant row,int layout,bool diagonal)> current,Action<MaterialBook> reload)
        {
            var db=doc.Database;
            var ed=doc.Editor;
            using(var tx=db.TransactionManager.StartOpenCloseTransaction()) MaterialSettings(db,tx);
            bool modify=false;
            do
            {
                IndexSymbol.Guides guides=null;
                Autodesk.AutoCAD.Geometry.Point3d? point=null;
                var target=ObjectId.Null;
                if(modify)
                {
                    var pick=PickMaterialTarget(ed,out bool resume);
                    if(resume){modify=false;continue;}
                    if(pick.IsNull)return;
                    target=pick;
                }
                else
                {
                    using(var read=db.TransactionManager.StartOpenCloseTransaction())
                        guides=new IndexSymbol.Guides(ed,db,read,ObjectId.Null);
                    var start=new GuidePointJig("点取物料标注第一点，回车结束，或",guides.Free());
                    using(var key=new MaterialModeKey(doc,Forms.Keys.M))
                    {
                        point=start.Pick(ed,allowNone:true,materialStart:true);
                        if(key.Pressed||start.Modify){modify=true;continue;}
                    }
                    if(!point.HasValue)return;
                }
                if(!active())return;
                using(var tx=db.TransactionManager.StartTransaction())
                {
                    var book=MaterialBook.Read(db,tx);
                    var (selected,layout,diagonal)=current();
                    if(selected==null) throw new InvalidOperationException("请先选择品种和规格。");
                    var row=book.Rows.FirstOrDefault(v=>v.Id==selected.Id);
                    if(row==null || row.Key!=selected.Key)
                    {
                        reload(book);
                        throw new InvalidOperationException("图纸物料库已更改，请重新选择规格。");
                    }
                    var settings=MaterialSettings(db,tx,initialize:true);
                    if(modify)
                    {
                        var leader=(MLeader)tx.GetObject(target,OpenMode.ForRead);
                        try{ReplaceMaterial(leader,tx,settings,row);}
                        catch(InvalidOperationException error){ed.WriteMessage("\n"+error.Message);continue;}
                    }
                    else
                    {
                        CreateMaterialLabel(ed,db,tx,settings,row,layout,point.Value,diagonal,guides);
                    }
                    if(book.LastId!=row.Id || book.Layout!=layout)
                    {
                        book.LastId=row.Id;
                        book.Layout=layout;
                        book.Save(db,tx);
                    }
                    tx.Commit();
                }
            } while(active());
        }

        internal static ObjectId PickMaterialTarget(Editor ed,out bool resume)
        {
            var options=new PromptEntityOptions("\n点选物料标注连续换材，回车结束，或"){AllowNone=true};
            options.Keywords.Add("S","S","常规标注(S)");
            options.SetRejectMessage("\n请点选物料标注。");
            options.AddAllowedClass(typeof(MLeader),true);
            using(var key=new MaterialModeKey(CadApp.DocumentManager.MdiActiveDocument,Forms.Keys.S))
            {
                var pick=ed.GetEntity(options);
                resume=key.Pressed||pick.Status==PromptStatus.Keyword&&pick.StringResult=="S";
                return pick.Status==PromptStatus.OK?pick.ObjectId:ObjectId.Null;
            }
        }
    }
}
