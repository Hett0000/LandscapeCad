using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Nts=NetTopologySuite.Geometries;

namespace CadPlugins.LandscapeCad
{
    // Coordinates in this edit are local to the fill. Retain bulges for CAD
    // output and area, using flattened rings only for planar topology checks.
    internal sealed class PavingHoles
    {
        private sealed class Boundary
        {
            internal readonly double[] Data;
            internal readonly Nts.Polygon Shape;
            internal readonly int Index;
            internal bool Partial;
            internal readonly ObjectId Source;

            internal Boundary(double[] data,int index=-1,ObjectId source=default)
            {
                Data=data; Index=index; Source=source;
                Shape=new Nts.Polygon(new Nts.LinearRing(PavingGeometry.Ring(data)));
                if(Shape.IsEmpty || !Shape.IsValid || !(Shape.Area>0))
                    throw new InvalidOperationException("边界自交或没有有效面积。");
            }

            // A circular cut can be stored with a different seam, winding or
            // vertex order, particularly after COPY, MIRROR or a grip edit.
            internal bool Same(Boundary other)
            {
                var a=Shape.EnvelopeInternal;
                var b=other.Shape.EnvelopeInternal;
                if(!a.Intersects(b)) return false;
                if(Data.SequenceEqual(other.Data)) return true;
                using(var first=PavingGeometry.Outline(Data))
                using(var second=PavingGeometry.Outline(other.Data))
                {
                    double tolerance=Math.Max(1e-7,first.Length*1e-9);
                    if(Math.Abs(first.Length-second.Length)>tolerance ||
                        Math.Abs(first.Area-second.Area)>first.Length*tolerance) return false;
                    bool On(Polyline src,Polyline dst)
                    {
                        for(int i=0;i<src.NumberOfVertices*2;i++)
                        {
                            var p=src.GetPointAtParameter(i*.5);
                            if(p.DistanceTo(dst.GetClosestPointTo(p,false))>tolerance) return false;
                        }
                        return true;
                    }
                    return On(first,second) && On(second,first);
                }
            }
        }

        private const string CutKey="LANDCAD_HATCH_EDGES_V1";
        private readonly DrawingItem saved;
        private readonly Database db;
        private readonly Transaction tx;
        private readonly BlockReference block;
        private readonly DrawingItem item;
        private readonly Hatch hatch;
        private readonly Matrix3d inverse;
        private readonly Boundary shell;
        private readonly List<Boundary> holes=new List<Boundary>();
        private readonly List<Boundary> toggled=new List<Boundary>();
        private readonly List<int> removed=new List<int>();
        private readonly List<Boundary> nativePatch;
        internal int Count=>holes.Count;

        internal PavingHoles(Database db,Transaction tx,ObjectId id,bool patchOnly=false)
        {
            this.db=db; this.tx=tx;
            var entity=(Entity)tx.GetObject(id,OpenMode.ForRead);
            if(entity.OwnerId!=db.CurrentSpaceId || Drawing.IsLocked(entity,tx))
                throw new InvalidOperationException("请选择当前空间中未锁定的填充。");
            block=entity as BlockReference;
            hatch=entity as Hatch;
            if(block!=null)
            {
                item=Drawing.PavingRecord(block,tx);
                if(item==null || item.Border!=null || item.LoftWidth>0 ||
                    !block.Normal.IsParallelTo(Vector3d.ZAxis))
                    throw new InvalidOperationException("请选择超级填充或 CAD 图案填充。");
                inverse=block.BlockTransform.Inverse();
                shell=new Boundary(item.PavingLoops[0]);
                foreach(var loop in item.PavingLoops.Skip(1)) holes.Add(new Boundary(loop));
                if(item.EdgeCuts!=null) foreach(var loop in item.EdgeCuts) holes.Add(new Boundary(loop){Partial=true});
                return;
            }
            if(hatch==null || hatch.NumberOfLoops<1 || !hatch.Normal.IsEqualTo(Vector3d.ZAxis) ||
                (hatch.HatchStyle==HatchStyle.Ignore && hatch.NumberOfLoops>1))
                throw new InvalidOperationException("请选择水平、可识别内岛的填充。");
            inverse=Matrix3d.Displacement(-Vector3d.ZAxis*hatch.Elevation);
            if(!hatch.ExtensionDictionary.IsNull)
                saved=Drawing.Read<DrawingItem>((DBDictionary)tx.GetObject(hatch.ExtensionDictionary,OpenMode.ForRead),CutKey,tx);
            if(saved?.EdgeCuts?.Length>0)
            {
                // Refuse to overwrite a hatch changed outside the tool.
                if(saved.TrimRegions.Length!=hatch.NumberOfLoops ||
                    saved.TrimRegions.Where((r,i)=>!new Boundary(r[0]).Same(ReadHatchLoop(i))).Any())
                    throw new InvalidOperationException("原生填充轮廓已改变，不能按旧边界恢复。");
                var original=saved.PavingLoops.Select((ring,i)=>{
                    var source=saved.Sources==null || saved.Owner!=hatch.Handle.ToString() ? null :
                        Drawing.Find(db,tx,saved.Sources[i],hatch.OwnerId) as Curve;
                    return new Boundary(ring,-1,source?.ObjectId??ObjectId.Null);
                }).ToList();
                shell=original[0];holes.AddRange(original.Skip(1));
                foreach(var edge in saved.EdgeCuts) holes.Add(new Boundary(edge){Partial=true});
                return;
            }
            var all=Enumerable.Range(0,hatch.NumberOfLoops).Select(ReadHatchLoop)
                .OrderByDescending(b=>b.Shape.Area).ToList();
            shell=all[0];
            if(patchOnly)
            {
                // Containment at the pick is enough. A hatch may have several
                // independent shells. Do not test every pair of unrelated rings.
                nativePatch=all;
                holes.AddRange(all.Skip(1));
                return;
            }
            foreach(var loop in all.Skip(1))
            {
                if(!CanAdd(loop)) throw new InvalidOperationException("暂不支持多个外轮廓或多重嵌套的原生填充。");
                holes.Add(loop);
            }
        }

        private bool CanAdd(Boundary candidate)
        {
            var p=candidate.Shape;
            return shell.Shape.Contains(p) && !shell.Shape.Boundary.Intersects(p) &&
                holes.All(h=>!h.Shape.EnvelopeInternal.Intersects(p.EnvelopeInternal) || h.Shape.Disjoint(p));
        }

        internal int Toggle(ObjectId id)
        {
            if(id.IsNull || id.IsErased || !(tx.GetObject(id,OpenMode.ForRead) is Curve curve) ||
                curve.OwnerId!=db.CurrentSpaceId || !curve.Closed) return 0;
            Boundary candidate;
            try
            {
                candidate=new Boundary(Encode(curve),-1,id);
                if(toggled.Any(t=>t.Same(candidate))) return 0;
                var match=holes.FirstOrDefault(h=>h.Same(candidate));
                if(match!=null)
                {
                    Remove(match);
                    toggled.Add(candidate);
                    return -1;
                }
                if(!CanAdd(candidate))
                {
                    if(holes.Any(h=>h.Shape.Intersects(candidate.Shape))) return 0;
                    double area=shell.Shape.Intersection(candidate.Shape).Area;
                    if(area<1e-8 || shell.Shape.Area-area<1e-8) return 0;
                    candidate.Partial=true;
                }
                if(block!=null)
                    using(var pl=PavingGeometry.Outline(candidate.Data))
                    using(RegionGeometry.Shape(pl)) { }
            }
            catch(System.Exception ex) when(ex is InvalidOperationException || ex is ArgumentException ||
                ex is Autodesk.AutoCAD.Runtime.Exception || ex is Nts.TopologyException) {return 0;}
            holes.Add(candidate);
            toggled.Add(candidate);
            return 1;
        }

        private void Remove(Boundary boundary)
        {
            holes.Remove(boundary);
            if(boundary.Index>=0) removed.Add(boundary.Index);
        }

        internal bool Patch(Point3d click)
        {
            var p=click.TransformBy(inverse);
            var point=new Nts.Point(p.X,p.Y);
            if(nativePatch!=null)
            {
                var rings=nativePatch.Where(b=>b.Shape.Covers(point)).ToList();
                if(rings.Count<2 || (hatch.HatchStyle==HatchStyle.Normal && rings.Count%2!=0))return false;
                var cut=hatch.HatchStyle==HatchStyle.Outer?rings[1]:rings.Last();
                if(!rings[0].Shape.Covers(cut.Shape))return false;
                // Remove contained islands as well, otherwise their fill parity flips.
                foreach(var b in nativePatch)
                    if(b==cut || (b.Shape.Area<cut.Shape.Area && cut.Shape.Covers(b.Shape)))Remove(b);
                return true;
            }
            if(!shell.Shape.Covers(point)) return false;
            var match=holes.FirstOrDefault(h=>h.Shape.Covers(point));
            if(match==null) return false;
            Remove(match);
            return true;
        }

        private double[] Encode(Curve curve)
        {
            var box=curve.GeometricExtents;
            if(Math.Abs(box.MinPoint.TransformBy(inverse).Z)>1e-6 ||
               Math.Abs(box.MaxPoint.TransformBy(inverse).Z)>1e-6)
                throw new InvalidOperationException("边界和填充不共面。");
            var result=new List<double>();
            var x=Vector3d.XAxis.TransformBy(inverse);
            var y=Vector3d.YAxis.TransformBy(inverse);
            double sign=Math.Sign(x.CrossProduct(y).Z);
            bool uniform=Math.Abs(x.Length-y.Length)<1e-9*Math.Max(x.Length,y.Length);
            void Add(Point3d p,double bulge=0)
            {
                var local=p.TransformBy(inverse);
                if(result.Count>0 && Math.Abs(local.X-result[result.Count-3])<1e-9 &&
                    Math.Abs(local.Y-result[result.Count-2])<1e-9) return;
                result.Add(local.X);result.Add(local.Y);result.Add(sign*bulge);
            }
            if(curve is Circle circle && uniform)
            {
                Add(circle.Center-Vector3d.XAxis*circle.Radius,1);
                Add(circle.Center+Vector3d.XAxis*circle.Radius,1);
            }
            else if(curve is Polyline poly)
            {
                for(int i=0;i<poly.NumberOfVertices;i++)
                {
                    double bulge=poly.GetBulgeAt(i)*Math.Sign(poly.Normal.Z);
                    if(uniform || bulge==0) Add(poly.GetPoint3dAt(i),bulge);
                    else
                    {
                        int count=Math.Max(2,(int)Math.Ceiling(Math.Abs(Math.Atan(bulge))*720/Math.PI));
                        for(int k=0;k<count;k++) Add(poly.GetPointAtParameter(i+k/(double)count));
                    }
                }
            }
            else if(curve is Polyline2d || curve is Polyline3d)
            {
                for(int i=0;i<curve.EndParam;i++)
                {
                    var a=curve.GetPointAtParameter(i);
                    var b=curve.GetPointAtParameter(i+1);
                    var mid=curve.GetPointAtParameter(i+.5);
                    double chord=a.DistanceTo(b);
                    if(chord<1e-9) continue;
                    double bulge=2*(mid-a).CrossProduct(b-a).Z/(chord*chord);
                    Add(a,bulge);
                }
            }
            else if(curve is Ellipse || curve is Spline || curve is Circle)
            {
                for(int i=0;i<256;i++)
                    Add(curve.GetPointAtParameter(curve.StartParam+(curve.EndParam-curve.StartParam)*i/256));
            }
            else throw new InvalidOperationException("不支持的边界类型。");
            int n=result.Count;
            if(n>=9 && Math.Abs(result[0]-result[n-3])<1e-9 && Math.Abs(result[1]-result[n-2])<1e-9)
                result.RemoveRange(n-3,3);
            if(result.Count<6) throw new InvalidOperationException("无效的闭合边界。");
            return result.ToArray();
        }

        private Boundary ReadHatchLoop(int index)
        {
            if(hatch.Associative)
            {
                var ids=hatch.GetAssociatedObjectIdsAt(index);
                if(ids.Count==1 && !ids[0].IsErased && tx.GetObject(ids[0],OpenMode.ForRead) is Curve c && c.Closed)
                    return new Boundary(Encode(c),index,c.ObjectId);
            }
            var loop=hatch.GetLoopAt(index);
            var data=new List<double>();
            if(loop.IsPolyline)
            {
                var vertices=loop.Polyline;
                int n=vertices.Count;
                if(n>1 && vertices[0].Vertex.IsEqualTo(vertices[n-1].Vertex)) n--;
                for(int i=0;i<n;i++)
                {
                    var v=vertices[i];
                    data.Add(v.Vertex.X); data.Add(v.Vertex.Y); data.Add(v.Bulge);
                }
            }
            else foreach(Curve2d edge in loop.Curves)
            {
                if(edge is CircularArc2d arc)
                {
                    var start=arc.StartPoint;
                    var end=arc.EndPoint;
                    double sign=arc.IsClockWise ? -1 : 1;
                    data.Add(start.X); data.Add(start.Y);
                    if(start.IsEqualTo(end))
                    {
                        data.Add(sign);data.Add(2*arc.Center.X-start.X);data.Add(2*arc.Center.Y-start.Y);data.Add(sign);
                    }
                    else data.Add(sign*Math.Tan(Math.Abs(arc.EndAngle-arc.StartAngle)/4));
                }
                else if(edge is LineSegment2d line)
                {
                    data.Add(line.StartPoint.X);data.Add(line.StartPoint.Y);data.Add(0);
                }
                else
                {
                    // Ellipse/spline loops in non-associative hatches have no source entity.
                    // Use the same parameter spacing as Encode so selecting
                    // the same ellipse twice cancels the first cut.
                    using(var range=edge.GetInterval())
                    for(int k=0;k<256;k++)
                    {
                        var p=edge.EvaluatePoint(range.LowerBound+(range.UpperBound-range.LowerBound)*k/256);
                        data.Add(p.X);data.Add(p.Y);data.Add(0);
                    }
                }
            }
            if(data.Count<6) throw new InvalidOperationException("填充轮廓不完整。");
            return new Boundary(data.ToArray(),index);
        }

        private void ApplyEdgeCuts(double[][] loops,ProjectSettings settings)
        {
            var original=new[]{shell}.Concat(holes.Where(h=>!h.Partial)).ToList();
            var partial=holes.Where(h=>h.Partial).Select(h=>h.Data).ToArray();
            if(hatch.Associative && (original.Any(b=>b.Source.IsNull) ||
                Drawing.ReadItem((Entity)tx.GetObject(shell.Source,OpenMode.ForRead),tx,settings)?.Hatch==hatch.Handle.ToString()))
                throw new InvalidOperationException("多实体关联边界或旧版登记区域不支持越界开洞。");
            bool linked=hatch.Associative || saved?.Sources!=null;
            var state=new DrawingItem{PavingLoops=loops,EdgeCuts=partial,Owner=hatch.Handle.ToString()};
            if(linked && original.All(b=>!b.Source.IsNull))
                state.Sources=original.Select(b=>b.Source.Handle.ToString()).ToArray();
            if(hatch.Associative) hatch.Associative=false;
            for(int i=hatch.NumberOfLoops-1;i>=0;i--) hatch.RemoveLoopAt(i);
            if(partial.Length==0 && state.Sources!=null &&
                original.All(b=>b.Same(new Boundary(Encode((Curve)tx.GetObject(b.Source,OpenMode.ForRead))))))
            {
                hatch.Associative=true;
                foreach(var b in original)
                    hatch.AppendLoop(b==shell ? HatchLoopTypes.External|HatchLoopTypes.Outermost : HatchLoopTypes.Default,
                        new ObjectIdCollection(new[]{b.Source}));
            }
            else
            {
                var regions=partial.Length==0 ? new[]{loops} :
                    PavingClip.Parts<Nts.Polygon>(PavingClip.Visible(loops,PavingClip.Mask(state))).Select(PavingClip.Encode).ToArray();
                foreach(var region in regions)
                foreach(var data in region)
                {
                    var vertices=new Point2dCollection();
                    var bulges=new DoubleCollection();
                    for(int j=0;j<=data.Length;j+=3)
                    {
                        int k=j%data.Length;
                        vertices.Add(new Point2d(data[k],data[k+1]));
                        bulges.Add(j==data.Length ? 0 : data[k+2]);
                    }
                    var flags=data==region[0] ? HatchLoopTypes.External|HatchLoopTypes.Outermost : HatchLoopTypes.Default;
                    hatch.AppendLoop(flags|HatchLoopTypes.Polyline,vertices,bulges);
                }
            }
            hatch.EvaluateHatch(true);
            hatch.RecordGraphicsModified(true);
            if(hatch.ExtensionDictionary.IsNull) hatch.CreateExtensionDictionary();
            var root=(DBDictionary)tx.GetObject(hatch.ExtensionDictionary,OpenMode.ForWrite);
            if(partial.Length==0) root.Remove(CutKey);
            else
            {
                state.TrimRegions=Enumerable.Range(0,hatch.NumberOfLoops).Select(i=>new[]{ReadHatchLoop(i).Data}).ToArray();
                Drawing.Write(root,CutKey,state,tx);
            }
        }

        internal void Apply()
        {
            var loops=new[]{shell.Data}.Concat(holes.Where(h=>!h.Partial).Select(h=>h.Data)).ToArray();
            var settings=Drawing.ReadSettings(db,tx);
            if(block!=null)
            {
                using(PavingGeometry.Net(loops)) { }
                item.PavingLoops=loops;
                item.EdgeCuts=holes.Where(h=>h.Partial).Select(h=>h.Data).ToArray();
                PavingModule.Rebuild(block,tx,settings,item);
                return;
            }
            if(!hatch.IsWriteEnabled) hatch.UpgradeOpen();
            // In AutoCAD 2023 an Outer non-associative hatch can subtract a Default
            // loop from Area yet keep all pattern strokes inside it. We accept only
            // one level of islands, so Normal gives the intended cut in both paths.
            if(nativePatch==null && hatch.HatchStyle!=HatchStyle.Normal) hatch.HatchStyle=HatchStyle.Normal;
            if(saved?.EdgeCuts?.Length>0 || holes.Any(h=>h.Partial))
            {
                ApplyEdgeCuts(loops,settings);
                return;
            }
            // ACIS Region.CreateFromCurves fails at large survey coordinates.
            // Keep original CAD loops, bulges and associations in the hatch itself.
            int before=hatch.NumberOfLoops;
            foreach(int i in removed.OrderByDescending(i=>i)) hatch.RemoveLoopAt(i);
            // AutoCAD copies the curve geometry for a non-associative hatch,
            // and tracks the same source ID for an associative one.
            foreach(var h in holes.Where(b=>b.Index<0))
                hatch.AppendLoop(HatchLoopTypes.Default,new ObjectIdCollection(new[]{h.Source}));
            hatch.EvaluateHatch(true);
            if(nativePatch!=null && hatch.NumberOfLoops!=before-removed.Count)
                throw new InvalidOperationException("补洞后轮廓数量异常，已取消本次修改。");
            hatch.RecordGraphicsModified(true);
            // Older area commands keep a list of linked polyline handles for quantity takeoff.
            if(!shell.Source.IsNull && tx.GetObject(shell.Source,OpenMode.ForRead) is Polyline outer)
            {
                var record=Drawing.ReadItem(outer,tx,settings);
                if(record?.Hatch==hatch.Handle.ToString())
                {
                    if(Drawing.IsLocked(outer,tx) || holes.Any(h=>h.Source.IsNull || h.Source.ObjectClass.DxfName!="LWPOLYLINE"))
                        throw new InvalidOperationException("旧版登记区域须使用闭合多段线，且外边界不能锁定。");
                    record.Sources=holes.Select(h=>h.Source.Handle.ToString()).ToArray();
                    if(!outer.IsWriteEnabled) outer.UpgradeOpen();
                    Drawing.SaveItem(outer,record,tx,settings);
                }
            }
        }
    }
}
