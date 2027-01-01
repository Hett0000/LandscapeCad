using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using NetTopologySuite.Index.Strtree;
using Coordinate = NetTopologySuite.Geometries.Coordinate;
using Envelope = NetTopologySuite.Geometries.Envelope;
using WorldDraw = Autodesk.AutoCAD.GraphicsInterface.WorldDraw;
using Row = CadPlugins.LandscapeCad.BatchAreaLayout.Row;

namespace CadPlugins.LandscapeCad
{
    public sealed partial class Commands
    {
        [CommandMethod("LANDCAD_BATCHAREA",CommandFlags.Modal)]
        public void BatchAreaLabels()
        {
            AppDomain.CurrentDomain.AssemblyResolve += ResolveTopologyBuffers;
            try { Run((doc,db,ed)=>BatchAreas(db,ed)); }
            finally { AppDomain.CurrentDomain.AssemblyResolve -= ResolveTopologyBuffers; }
        }

        private static void BatchAreas(Database db,Editor ed)
        {
            double minimum=.001;
            bool skip=true;
            var prompt=new PromptSelectionOptions { RejectObjectsFromNonCurrentSpace=true };
            prompt.SetKeywords("[最大忽略面积(S)/忽略已标区域(D)]","S D");
            void UpdatePrompt()
            {
                prompt.MessageForAdding="\n请选择需要批量标注的区域或 [最大忽略面积(S)<"+minimum.ToString("0.########")+
                    ">/忽略已标区域(D)<"+(skip?"是":"否")+">]：";
            }
            UpdatePrompt();
            prompt.KeywordInput+=(s,e)=>
            {
                if(e.Input.Equals("S",StringComparison.OrdinalIgnoreCase))
                    minimum=AskNumber(ed,"最大忽略面积（平方米，0 表示不忽略）",minimum,true);
                else if(e.Input.Equals("D",StringComparison.OrdinalIgnoreCase)) skip=!skip;
                UpdatePrompt();
                ed.WriteMessage(prompt.MessageForAdding);
            };
            var selection=ed.GetSelection(prompt,new SelectionFilter(new[]{new TypedValue((int)DxfCode.Start,"LWPOLYLINE")}));
            if(selection.Status!=PromptStatus.OK) return;
            using(var tx=db.TransactionManager.StartTransaction())
            {
                var settings=Settings(db,tx);
                var model=Drawing.Model(db,tx);
                var rows=BatchRows(tx,model,settings,selection.Value.GetObjectIds(),minimum,skip,out int small,out int marked);
                ed.WriteMessage("\n可标注 {0} 个区域，忽略小面积 {1} 个、已标区域 {2} 个。",rows.Length,small,marked);
                if(rows.Length==0)
                {
                    if(small+marked==0) ed.WriteMessage("\n请点选或框选「提取选择区域」生成的有效临时灌木边界。");
                    return;
                }
                if(string.IsNullOrEmpty(settings.ProjectId)) Drawing.SaveSettings(db,tx,settings);
                var layout=new BatchAreaLayout(rows,ViewLabelGeometry.ViewHorizontal(ed),settings.ModelTextHeight);
                layout.Place(layout.At(layout.Middle,layout.High+settings.ModelTextHeight*3));
                var source=new DrawingItem { Role=Drawing.PlantArea, Name="未名植物" };
                using(var jig=new BatchAreaJig(layout))
                {
                    foreach(var row in rows)
                    {
                        var leader=CreateViewLabel(db,tx,model,settings,row.Item,source,row.Anchor,
                            row.Bend,row.End,layout.Axis,row.Text);
                        jig.Add(leader);
                    }
                    if(WithoutPointSnapping(()=>ed.Drag(jig)).Status!=PromptStatus.OK) return;
                    jig.Commit();
                }
                tx.Commit();
                ed.WriteMessage("\n已生成 {0} 条地被面积标注，可用「地被刷」指定植物。",rows.Length);
            }
        }

        private static Row[] BatchRows(Transaction tx,BlockTableRecord model,ProjectSettings settings,
            IEnumerable<ObjectId> ids,double minimum,bool skip,out int small,out int marked)
        {
            var linked=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var points=new STRtree<Point3d>();
            if(skip) IndexAreaMarks(model,tx,settings,linked,points);
            small=marked=0;
            var rows=new List<Row>();
            var plant=new GroundPlant { Name="未名植物" };
            var reader=new BedLineReader(tx,settings,false,.1/settings.MillimetersPerUnit);
            using(var sample=new MText())
            {
                sample.SetDatabaseDefaults(model.Database);
                sample.TextStyleId=OutputTextStyle(model.Database,tx,settings);
                sample.TextHeight=settings.ModelTextHeight;
                foreach(var id in ids.Distinct())
                {
                    if(id.IsErased || !(tx.GetObject(id,OpenMode.ForRead) is Polyline poly) ||
                        poly.OwnerId!=model.ObjectId || !RegionGeometry.Supported(poly) ||
                        !IsTemporaryBed(poly,tx,settings)) continue;
                    var key=poly.Handle.ToString();
                    if(linked.Contains(key)){marked++;continue;}
                    var ring=reader.Sample(poly,Matrix3d.Identity);
                    if(ring==null || ring.NumPoints<4) continue;
                    var polygon=BedFaces.Factory.CreatePolygon(ring.Coordinates);
                    if(!polygon.IsValid || polygon.IsEmpty) continue;
                    double area=RegionGeometry.SquareMeters(poly.Area,settings);
                    if(!(area>minimum)){small++;continue;}
                    if(skip && points.Query(polygon.EnvelopeInternal).Any(p=>
                        Math.Abs(p.Z-poly.Elevation)<1e-6 && polygon.Contains(BedFaces.Factory.CreatePoint(new Coordinate(p.X,p.Y)))))
                    {marked++;continue;}
                    var center=polygon.Centroid;
                    if(!polygon.Contains(center)) center=polygon.InteriorPoint;
                    var item=new DrawingItem { Role=Drawing.Label, LabelPlacement=LabelPlacement.ViewAligned,
                        Ground=plant.Copy(), GroundLabelMode="ground-area", Sources=new[]{key}, GroundArea=area };
                    string text=GroundPlantText(item,settings);
                    sample.Contents=text;
                    rows.Add(new Row { Anchor=new Point3d(center.X,center.Y,poly.Elevation), Item=item, Text=text,
                        // A shift within this disk stays inside even a narrow or concave bed.
                        SafeShift=polygon.Boundary.Distance(center)*.8,
                        Width=ViewLabelGeometry.DefaultLength(sample.ActualWidth,sample.TextHeight) });
                }
            }
            return rows.ToArray();
        }

        // Handle links survive grip edits. The spatial index also finds marks on
        // recreated boundaries and ground-cover leaders imported from other drawings.
        private static void IndexAreaMarks(BlockTableRecord model,Transaction tx,ProjectSettings settings,
            HashSet<string> linked,STRtree<Point3d> points)
        {
            void Add(Point3d point) => points.Insert(new Envelope(point.X,point.X,point.Y,point.Y),point);
            foreach(ObjectId id in model)
            {
                if(id.IsErased) continue;
                if(id.ObjectClass.DxfName=="MULTILEADER")
                {
                    var leader=(MLeader)tx.GetObject(id,OpenMode.ForRead);
                    var item=Drawing.ReadItem(leader,tx,settings);
                    if(item?.Role!=Drawing.Label || item.GroundLabelMode=="length" ||
                        (item.Category!=Drawing.PlantArea && item.GroundLabelMode!="area" && item.GroundLabelMode!="ground-area")) continue;
                    if(item.Sources!=null) linked.UnionWith(item.Sources);
                    foreach(int line in LabelLines(leader)) Add(leader.GetFirstVertex(line));
                }
                else if(id.ObjectClass.DxfName=="LEADER")
                {
                    var leader=(Leader)tx.GetObject(id,OpenMode.ForRead);
                    if(leader.NumVertices>0 && !leader.Annotation.IsNull && !leader.Annotation.IsErased &&
                        tx.GetObject(leader.Annotation,OpenMode.ForRead) is MText note &&
                        ReadGroundMark(note,tx,settings,out _,out _)!=null) Add(leader.VertexAt(0));
                }
            }
        }

        private sealed class BatchAreaJig : DrawJig,IDisposable
        {
            private readonly BatchAreaLayout layout;
            private readonly List<(MLeader Actual,MLeader Image,int Line)> labels=new List<(MLeader,MLeader,int)>();
            private readonly Xline[] guides;
            private Point3d? last;

            internal BatchAreaJig(BatchAreaLayout layout)
            {
                this.layout=layout;
                guides=new[]{
                    new Xline { BasePoint=layout.At(0,layout.High), UnitDir=layout.Axis, ColorIndex=1 },
                    new Xline { BasePoint=layout.At(0,layout.Low), UnitDir=layout.Axis, ColorIndex=5 },
                    new Xline { BasePoint=layout.At(layout.Middle,0), UnitDir=layout.Up, ColorIndex=3 }
                };
            }

            internal void Add(MLeader leader)
            {
                if(!PointLabelGrips.TryLine(leader,out var line)) throw new InvalidOperationException("无法生成地被引线。");
                labels.Add((leader,(MLeader)leader.Clone(),line));
                leader.Visible=false;
            }

            protected override SamplerStatus Sampler(JigPrompts prompts)
            {
                var input=prompts.AcquirePoint(new JigPromptPointOptions("\n指定标注位置，辅助线之间水平标注，上下方垂直引出：")
                    { UserInputControls=UserInputControls.Accept3dCoordinates });
                if(input.Status!=PromptStatus.OK) return SamplerStatus.Cancel;
                if(last.HasValue && last.Value==input.Value) return SamplerStatus.NoChange;
                last=input.Value;
                layout.Place(input.Value);
                for(int i=0;i<labels.Count;i++)
                {
                    var label=labels[i];
                    var row=layout.Rows[i];
                    var image=label.Image;
                    var oldBend=image.GetVertex(label.Line,1);
                    var delta=row.Bend-oldBend;
                    var tail=image.GetLastVertex(label.Line)-oldBend;
                    if((tail-(row.End-row.Bend)).Length<1e-8)
                    {
                        if(delta.Length>1e-9) image.TransformBy(Matrix3d.Displacement(delta));
                        if(image.GetFirstVertex(label.Line).DistanceTo(row.Anchor)>1e-9)
                            image.SetFirstVertex(label.Line,row.Anchor);
                    }
                    else Position(image,label.Line,row);
                }
                return SamplerStatus.OK;
            }

            private static void Position(MLeader leader,int line,Row row)
            {
                leader.SetFirstVertex(line,row.Anchor);
                leader.SetVertex(line,1,row.Bend);
                ViewLabelGeometry.SetEnd(leader,line,row.End);
            }

            protected override bool WorldDraw(WorldDraw draw)
            {
                foreach(var guide in guides) draw.Geometry.Draw(guide);
                foreach(var label in labels) draw.Geometry.Draw(label.Image);
                return true;
            }

            internal void Commit()
            {
                for(int i=0;i<labels.Count;i++)
                {
                    var label=labels[i];
                    Position(label.Actual,label.Line,layout.Rows[i]);
                    label.Actual.Visible=true;
                    PointLabelRotation.Stamp(label.Actual,label.Line);
                }
            }

            public void Dispose()
            {
                foreach(var label in labels) label.Image.Dispose();
                foreach(var guide in guides) guide.Dispose();
            }
        }
    }
}
