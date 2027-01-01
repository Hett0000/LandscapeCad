using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using CadApp=Autodesk.AutoCAD.ApplicationServices.Application;
using DialogResult=System.Windows.Forms.DialogResult;
using WorldDraw=Autodesk.AutoCAD.GraphicsInterface.WorldDraw;

namespace CadPlugins.LandscapeCad
{
    public sealed partial class Commands
    {
        private static string lastLinePattern;
        private static double lastPatternWidth=120;
        private static int lastPatternSide;

        [CommandMethod("LANDCAD_LINEPATTERN",CommandFlags.Modal)]
        public void PlaceLinePattern() => Run((doc,db,ed)=>
        {
            var library=LinePattern.Library(msg=>ed.WriteMessage("\n"+msg));
            var current=library.FirstOrDefault(p=>p.Name==lastLinePattern) ?? library[0];
            using(var form=new LinePatternForm(library,current,lastPatternWidth,lastPatternSide))
            {
                if(CadApp.ShowModalDialog(form)!=DialogResult.OK) return;
                lastLinePattern=form.Pattern.Name;
                lastPatternWidth=form.BandWidth;
                lastPatternSide=form.Baseline;
                using(var tx=db.TransactionManager.StartTransaction())
                using(var path=form.DrawPath ? new PatternPathJig(form).DrawPath(ed) :
                    PavingLoft.Path((Curve)tx.GetObject(Pick(ed,"选择线图案路径：",false,
                        typeof(Line),typeof(Arc),typeof(Circle),typeof(Polyline)),OpenMode.ForRead)))
                {
                    InsertLinePattern(db,tx,path,form.Pattern,form.BandWidth,form.Baseline);
                    tx.Commit();
                }
                ed.WriteMessage("\n已生成线图案「{0}」，宽度 {1:G}。",form.Pattern.Name,form.BandWidth);
            }
        },modelOnly:false);

        internal static BlockReference InsertLinePattern(Database db,Transaction tx,Polyline path,LinePattern pattern,double width,int side)
        {
            var layer=BorderGeometry.Layer(db,tx,BorderGeometry.DefaultLine);
            var design=LinePatternDesign.Capture(path,pattern,width,side);
            var def=PavingModule.NewDefinition(db,tx);
            design.Draw(db,tx,def);
            var block=new BlockReference(path.StartPoint,def.ObjectId);
            Drawing.Append(Drawing.CurrentSpace(db,tx),tx,block,layer);
            PavingModule.Tag(block,tx);
            Drawing.SavePaving(block,new DrawingItem {
                Role=LinePatternDesign.Role,Name=pattern.Name,LineDesign=design
            },tx,Drawing.ReadSettings(db,tx));
            return block;
        }

        private sealed class PatternPathJig : DrawJig
        {
            private readonly List<Point3d> points=new List<Point3d>();
            private readonly LinePatternForm form;
            private Point3d cursor;
            private PromptPointResult input;
            private Point3d[][] strokes;
            internal PatternPathJig(LinePatternForm form){this.form=form;}

            private Polyline Build(bool close)
            {
                var path=new Polyline(points.Count+1){Elevation=points[0].Z,Closed=close};
                foreach(var p in points) path.AddVertexAt(path.NumberOfVertices,new Point2d(p.X,p.Y),0,0,0);
                return path;
            }

            internal Polyline DrawPath(Editor ed)
            {
                points.Add(Point(ed,"指定线图案基线起点："));
                while(true)
                {
                    cursor=points.Last();
                    input=null;
                    strokes=null;
                    ed.Drag(this);
                    if(input==null) throw new OperationCanceledException();
                    if(input.Status==PromptStatus.None && points.Count>1) return Build(false);
                    if(input.Status==PromptStatus.Keyword)
                    {
                        if(input.StringResult=="C") return Build(true);
                        if(input.StringResult=="U"){points.RemoveAt(points.Count-1);continue;}
                    }
                    if(input.Status!=PromptStatus.OK) throw new OperationCanceledException();
                    if(cursor.DistanceTo(points.Last())<1e-7) continue;
                    if(points.Count>=3 && cursor.DistanceTo(points[0])<1e-7) return Build(true);
                    points.Add(cursor);
                }
            }

            protected override SamplerStatus Sampler(JigPrompts prompts)
            {
                var opts=new JigPromptPointOptions(points.Count==1 ? "\n指定下一点：" : "\n指定下一点，空格完成或")
                {
                    BasePoint=points.Last(),UseBasePoint=true,
                    UserInputControls=UserInputControls.Accept3dCoordinates | UserInputControls.GovernedByOrthoMode
                };
                if(points.Count>=2)
                {
                    opts.UserInputControls|=UserInputControls.NullResponseAccepted;
                    opts.Keywords.Add("U","U","撤销(U)");
                }
                if(points.Count>=3) opts.Keywords.Add("C","C","闭合(C)");
                input=prompts.AcquirePoint(opts);
                if(input.Status!=PromptStatus.OK) return SamplerStatus.Cancel;
                var next=new Point3d(input.Value.X,input.Value.Y,points[0].Z);
                if(cursor==next) return SamplerStatus.NoChange;
                cursor=next;
                strokes=null;
                try
                {
                    bool close=points.Count>=3 && cursor.DistanceTo(points[0])<1e-7;
                    using(var path=Build(close))
                    {
                        if(!close && cursor.DistanceTo(points.Last())>1e-7)
                            path.AddVertexAt(points.Count,new Point2d(cursor.X,cursor.Y),0,0,0);
                        if(path.NumberOfVertices>=2)
                            strokes=form.Pattern.Along(path,form.BandWidth,form.Baseline,3000).ToArray();
                    }
                }
                // While a corner is too tight or the preview too dense, show the baseline.
                catch(InvalidOperationException) {}
                catch(Autodesk.AutoCAD.Runtime.Exception) {}
                return SamplerStatus.OK;
            }

            protected override bool WorldDraw(WorldDraw draw)
            {
                draw.SubEntityTraits.Color=7;
                if(strokes==null)
                {
                    using(var line=new Point3dCollection(points.Concat(new[]{cursor}).ToArray()))
                        draw.Geometry.Polyline(line,Vector3d.ZAxis,IntPtr.Zero);
                }
                else foreach(var stroke in strokes)
                    using(var line=new Point3dCollection(stroke))
                        draw.Geometry.Polyline(line,Vector3d.ZAxis,IntPtr.Zero);
                return true;
            }
        }
    }
}
