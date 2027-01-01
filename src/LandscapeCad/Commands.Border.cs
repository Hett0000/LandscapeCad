using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using CadApp=Autodesk.AutoCAD.ApplicationServices.Application;
using DialogResult=System.Windows.Forms.DialogResult;

namespace CadPlugins.LandscapeCad
{
    public sealed partial class Commands
    {
        [CommandMethod("LANDCAD_BORDER",CommandFlags.Modal)]
        public void Border() => Run((doc,db,ed)=>
        {
            using(var tx=db.TransactionManager.StartTransaction())
            {
                var settings=PavingSettings(db,tx);
                var item=new DrawingItem{Role=Drawing.PavingArea,Name="波打线",Border=BorderDesign.Default(PavingUnits(db,settings))};
                item.Border.FillLayer=LayerMapping.Name(db,tx,"铺装-填充");
                item.Border.LineLayer=LayerMapping.Name(db,tx,"铺装-分割线");
                BorderDialog(db,tx,ed,settings,item,null);
                tx.Commit();
            }
        },modelOnly:false);

        private static void BorderDialog(Database db,Transaction tx,Editor ed,ProjectSettings settings,DrawingItem item,BlockReference block)
        {
            var design=item.Border;
            var layers=((LayerTable)tx.GetObject(db.LayerTableId,OpenMode.ForRead)).Cast<ObjectId>()
                .Select(id=>(LayerTableRecord)tx.GetObject(id,OpenMode.ForRead))
                .Where(l=>!l.IsOff && !l.IsFrozen && !l.IsLocked && !l.IsDependent && l.Name!=PavingModule.EdgeLayer && l.Name!=LayerMapping.Name(db,tx,LayerMapping.Edge))
                .Select(l=>l.Name).OrderBy(name=>name).ToArray();
            Point3d? anchor=null;
            bool hasAnchor=block!=null && design.Alignment==2;
            using(var form=new BorderForm(design,GroundPatterns.Read(db),layers,block!=null))
            {
                while(true)
                {
                    form.DialogResult=DialogResult.None;
                    if(CadApp.ShowModalDialog(form)!=DialogResult.Retry) throw new OperationCanceledException();
                    if(form.Request=="Anchor" || form.Request=="Hatch")
                    {
                        try
                        {
                            if(form.Request=="Anchor") anchor=Point(ed,"点取对齐参考点：");
                            else
                            {
                                var result=ed.GetNestedEntity("\n选择 CAD 图案填充：");
                                if(result.Status!=PromptStatus.OK) throw new OperationCanceledException();
                                if(!(tx.GetObject(result.ObjectId,OpenMode.ForRead) is Hatch hatch))
                                    throw new InvalidOperationException("点取填充图案上的线条。");
                                ReadBorderHatch(tx,hatch,form.Target);
                                form.RefreshSample();
                            }
                        }
                        catch(OperationCanceledException) {}
                        catch(InvalidOperationException ex){ed.WriteMessage("\n"+ex.Message);}
                        continue;
                    }
                    if(design.Alignment==2 && !anchor.HasValue && !hasAnchor) anchor=Point(ed,"指定自定义对齐参考点：");
                    if(block!=null)
                    {
                        using(var path=design.Baseline())
                            if(anchor.HasValue) design.Anchor=path.GetDistAtPoint(path.GetClosestPointTo(anchor.Value.TransformBy(block.BlockTransform.Inverse()),false));
                        RebuildBorder(db,tx,settings,block,item);
                        return;
                    }
                    using(var path=form.Request=="Draw" ? DrawBorderPath(ed,settings) :
                        PavingLoft.Path((Curve)tx.GetObject(Pick(ed,"选择波打线路径：",false,
                            typeof(Line),typeof(Arc),typeof(Circle),typeof(Polyline)),OpenMode.ForRead)))
                    {
                        design.Closed=path.Closed;
                        if(design.Position==3)
                        {
                            var point=Point(ed,"点取波打线铺设的一侧：");
                            var near=path.GetClosestPointTo(point,false);
                            var cross=path.GetFirstDerivative(near).CrossProduct(point-near).Z;
                            if(Math.Abs(cross)<1e-8) throw new InvalidOperationException("请在基线一侧点取。");
                            bool left=cross>0;
                            if(path.Closed && PavingLoft.CounterClockwise(path)) left=!left;
                            design.Position=left ? 2 : 1;
                        }
                        if(anchor.HasValue) design.Anchor=path.GetDistAtPoint(path.GetClosestPointTo(anchor.Value,false));
                        BorderGeometry.Layer(db,tx,design.LineLayer);
                        item.Code="BD-"+db.Handseed.ToString();
                        item.Specification="总宽 "+design.Total.ToString("0.###");
                        Drawing.SaveSettings(db,tx,settings);
                        PavingModule.Create(db,tx,Drawing.CurrentSpace(db,tx),settings,item,new List<Polyline>{path},db.LayerZero);
                        ed.WriteMessage("\n已生成波打线，共 {0} 道，总宽 {1:G}。双击分割线、基线或填充可分别编辑。",design.Rows.Sum(r=>r.Count),design.Total);
                        return;
                    }
                }
            }
        }

        internal static void ReadBorderHatch(Transaction tx,Hatch hatch,BorderCourse target)
        {
            if(!hatch.IsHatch || hatch.PatternType==HatchPatternType.UserDefined)
                throw new InvalidOperationException("请选择命名图案填充或 SOLID。");
            short aci=(short)hatch.ColorIndex;
            if(aci==256) aci=((LayerTableRecord)tx.GetObject(hatch.LayerId,OpenMode.ForRead)).Color.ColorIndex;
            target.Color=aci<1 || aci>255 ? (short)7 : aci;
            target.Pattern=hatch.PatternName;
            target.Custom=hatch.PatternType==HatchPatternType.CustomDefined;
            target.Angle=hatch.PatternAngle*180/Math.PI;
            target.Scale=hatch.PatternScale>0 ? hatch.PatternScale : 1;
        }

        private static Polyline DrawBorderPath(Editor ed,ProjectSettings settings)
        {
            var first=Point(ed,"指定波打线基线起点：");
            var pts=new List<Point3d>{first};
            bool closed=false;
            while(true)
            {
                var ask=new PromptPointOptions("\n指定下一点或")
                {
                    UseBasePoint=true,BasePoint=pts.Last().TransformBy(ed.CurrentUserCoordinateSystem.Inverse()),
                    AllowNone=pts.Count>=2
                };
                if(pts.Count>1) ask.Keywords.Add("U","U","撤销(U)");
                if(pts.Count>2) ask.Keywords.Add("C","C","闭合(C)");
                PromptPointResult reply;
                using(var preview=new LabelPathPreview(settings.PavingEdgeColor))
                {
                    foreach(var p in pts) preview.Append(p);
                    reply=ed.GetPoint(ask);
                }
                if(reply.Status==PromptStatus.None && pts.Count>1) break;
                if(reply.Status==PromptStatus.Keyword)
                {
                    if(reply.StringResult=="C"){closed=true;break;}
                    pts.RemoveAt(pts.Count-1);continue;
                }
                if(reply.Status!=PromptStatus.OK) throw new OperationCanceledException();
                var pt=reply.Value.TransformBy(ed.CurrentUserCoordinateSystem);
                pt=new Point3d(pt.X,pt.Y,first.Z);
                if(pt.DistanceTo(pts.Last())<1e-7) continue;
                if(pts.Count>=3 && pt.DistanceTo(first)<1e-7){closed=true;break;}
                pts.Add(pt);
            }
            var path=new Polyline(pts.Count){Elevation=first.Z,Closed=closed};
            foreach(var p in pts) path.AddVertexAt(path.NumberOfVertices,new Point2d(p.X,p.Y),0,0,0);
            return path;
        }

        private static void RebuildBorder(Database db,Transaction tx,ProjectSettings settings,BlockReference block,DrawingItem item)
        {
            item.Specification="总宽 "+item.Border.Total.ToString("0.###");
            PavingModule.Rebuild(block,tx,settings,item);
        }

        // -2 controls the path, -1 opens parameters, nonnegative values are course rows.
        internal static int BorderPart(Transaction tx,BlockReference block,BorderDesign design,Point3d local,double tolerance)
        {
            var def=(BlockTableRecord)tx.GetObject(block.BlockTableRecord,OpenMode.ForRead);
            var p=new Point3d(local.X,local.Y,0);
            double best=tolerance;
            int? hit=null;
            foreach(ObjectId id in def)
            {
                if(id.ObjectClass.DxfName!="LINE" && id.ObjectClass.DxfName!="LWPOLYLINE") continue;
                var line=(Curve)tx.GetObject(id,OpenMode.ForRead);
                var layer=(LayerTableRecord)tx.GetObject(line.LayerId,OpenMode.ForRead);
                if(layer.IsOff || layer.IsFrozen) continue;
                var d=p.DistanceTo(line.GetClosestPointTo(p,false));
                bool baseline=LayerMapping.IsControl(line,tx);
                if(d>best || (hit.HasValue && !baseline && d>=best-1e-8)) continue;
                best=d;hit=baseline ? -2 : -1;
            }
            if(hit.HasValue) return hit.Value;
            int row=0,repeat=0;
            foreach(ObjectId id in def)
            {
                if(id.ObjectClass.DxfName!="HATCH") continue;
                var hatch=(Hatch)tx.GetObject(id,OpenMode.ForRead);
                var loops=new List<double[]>();
                for(int i=0;i<hatch.NumberOfLoops;i++)
                {
                    var vertices=hatch.GetLoopAt(i).Polyline;
                    int n=vertices.Count;
                    if(n>1 && vertices[0].Vertex.IsEqualTo(vertices[n-1].Vertex)) n--;
                    var ring=new double[3*n];
                    for(int j=0;j<n;j++)
                    {
                        var v=vertices[j];
                        ring[3*j]=v.Vertex.X;ring[3*j+1]=v.Vertex.Y;ring[3*j+2]=v.Bulge;
                    }
                    loops.Add(ring);
                }
                if(PavingGeometry.Contains(loops.ToArray(),p)) return row;
                if(++repeat>=design.Rows[row].Count){row++;repeat=0;}
            }
            return -1;
        }

        internal static void EditBorder(Database db,Transaction tx,Editor ed,BlockReference block,DrawingItem item,Point3d picked,double tolerance)
        {
            var settings=PavingSettings(db,tx);
            var local=picked.TransformBy(block.BlockTransform.Inverse());
            int part=BorderPart(tx,block,item.Border,local,tolerance/Math.Abs(block.ScaleFactors.X));
            if(part==-1){BorderDialog(db,tx,ed,settings,item,block);return;}
            if(part>=0)
            {
                var row=item.Border.Rows[part];
                row.Scale=AskNumber(ed,"输入 "+row.Pattern+" 的填充比例",row.Scale);
            }
            else EditBaseline(ed,block,item.Border,local);
            RebuildBorder(db,tx,settings,block,item);
        }

        private static void EditBaseline(Editor ed,BlockReference block,BorderDesign design,Point3d local)
        {
            using(var path=design.Baseline())
            {
                var p=path.GetClosestPointTo(local,false);
                int segments=path.NumberOfVertices-(path.Closed?0:1);
                int i=Math.Min(segments-1,(int)path.GetParameterAtPoint(p));
                bool arc=Math.Abs(path.GetBulgeAt(i))>1e-10;
                var ask=new PromptKeywordOptions("\n编辑波打线基线"){AllowNone=true};
                ask.Keywords.Add("S","S",arc?"转为直线(S)":"转化为弧(S)");
                ask.Keywords.Add("A","A","添加顶点(A)");
                ask.Keywords.Add("D","D","删除顶点(D)");
                ask.Keywords.Add("W","W","道路宽度(W)");
                ask.Keywords.Default="S";
                var option=ed.GetKeywords(ask);
                if(option.Status!=PromptStatus.OK && option.Status!=PromptStatus.None) throw new OperationCanceledException();
                var inverse=block.BlockTransform.Inverse();
                switch(option.StringResult)
                {
                    case "W":
                        double ratio=AskNumber(ed,"输入波打线总宽",design.Total)/design.Total;
                        foreach(var r in design.Rows) r.Width*=ratio;
                        break;
                    case "D":
                        if(path.NumberOfVertices<=2 || (path.Closed && path.NumberOfVertices<=3 && Enumerable.Range(0,path.NumberOfVertices).All(k=>path.GetBulgeAt(k)==0)))
                            throw new InvalidOperationException("基线的顶点数不足，无法删除。");
                        int v=Enumerable.Range(0,path.NumberOfVertices).OrderBy(k=>p.DistanceTo(path.GetPoint3dAt(k))).First();
                        if(v>0 || path.Closed) path.SetBulgeAt((v+path.NumberOfVertices-1)%path.NumberOfVertices,0);
                        path.RemoveVertexAt(v);break;
                    case "A":
                        var added=Point(ed,"指定新增顶点：").TransformBy(inverse);
                        path.SetBulgeAt(i,0);
                        path.AddVertexAt(i+1,new Point2d(added.X,added.Y),0,0,0);break;
                    default:
                        if(arc){path.SetBulgeAt(i,0);break;}
                        var through=Point(ed,"指定圆弧经过的点：").TransformBy(inverse);
                        var a=path.GetPoint3dAt(i);var b=path.GetPointAtParameter(i+1);
                        var u=a-new Point3d(through.X,through.Y,0);
                        var z=b-new Point3d(through.X,through.Y,0);
                        double cross=u.CrossProduct(z).Z;
                        if(Math.Abs(cross)<1e-9) throw new InvalidOperationException("圆弧经过点不能与两端共线。");
                        double angle=Math.Atan2(Math.Abs(cross),u.DotProduct(z));
                        path.SetBulgeAt(i,-Math.Sign(cross)*Math.Tan((Math.PI-angle)/2));break;
                }
                design.Path=PavingGeometry.Encode(path,Point3d.Origin);
            }
        }
    }
}
