using System;
using System.Windows.Forms;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using WorldDraw=Autodesk.AutoCAD.GraphicsInterface.WorldDraw;

namespace CadPlugins.LandscapeCad
{
    // Preview and commit use the same resolved WCS position. Drawing the
    // guides in the jig keeps them independent of transient registration.
    internal sealed class GuidePointJig:DrawJig
    {
        readonly LabelGripAlignment alignment;
        readonly Action<WorldDraw,Point3d> preview;
        readonly bool free,diagonal;
        readonly Point3d? orthoBase;
        readonly string prompt;
        JigPromptPointOptions options;
        PromptPointResult input;
        internal Point3d Position{get;private set;}
        internal Point3d? First{get;private set;}
        internal Point3d? Second{get;private set;}
        internal bool Modify=>input?.Status==PromptStatus.Keyword&&input.StringResult=="M";

        internal GuidePointJig(string message,LabelGripAlignment align,Action<WorldDraw,Point3d> draw=null,
            bool free=true,bool diagonal=false,Point3d? orthoBase=null)
        {
            prompt="\n"+message;
            alignment=align;
            preview=draw;
            this.free=free;
            this.diagonal=diagonal;
            this.orthoBase=orthoBase;
        }

        internal Point3d? Pick(Editor ed,bool allowNone=false,bool materialStart=false)
        {
            options=new JigPromptPointOptions(prompt){UserInputControls=UserInputControls.Accept3dCoordinates};
            if(allowNone)options.UserInputControls|=UserInputControls.NullResponseAccepted;
            if(materialStart)options.Keywords.Add("M","M","修改(M)");
            if(orthoBase.HasValue){
                options.UseBasePoint=true;
                options.BasePoint=orthoBase.Value;
                options.UserInputControls|=UserInputControls.GovernedByOrthoMode;
            }
            input=null;
            var result=ed.Drag(this);
            if(allowNone&&input?.Status==PromptStatus.None||Modify)return null;
            if(result.Status!=PromptStatus.OK||input?.Status!=PromptStatus.OK)throw new OperationCanceledException();
            return Position;
        }

        protected override SamplerStatus Sampler(JigPrompts prompts)
        {
            input=prompts.AcquirePoint(options);
            if(input.Status!=PromptStatus.OK)return SamplerStatus.Cancel;
            Update(input.Value,(Control.ModifierKeys&Keys.Shift)!=0);
            return SamplerStatus.OK;
        }

        internal void Update(Point3d cursor,bool shift=false)
        {
            Second=null;
            if(free){
                if(orthoBase.HasValue&&Convert.ToInt32(Autodesk.AutoCAD.ApplicationServices.Core.Application.GetSystemVariable("ORTHOMODE"))!=0){
                    var axis=cursor-orthoBase.Value;
                    if(axis.Length<1e-9){Position=cursor;First=null;return;}
                    (Position,First)=alignment.ResolveIndexBend(cursor,orthoBase.Value,axis.GetNormal());
                }else (Position,First,Second)=alignment.ResolvePoint(cursor);
            }else (Position,First)=diagonal?alignment.ResolveDiagonal(cursor):alignment.Resolve(cursor,shift);
        }

        protected override bool WorldDraw(WorldDraw draw)
        {
            preview?.Invoke(draw,Position);
            DrawGuides(draw);
            return true;
        }

        internal void DrawGuides(WorldDraw draw)
        {
            Dash(draw,Position,First,alignment.Pixel);
            Dash(draw,Position,Second,alignment.Pixel);
        }

        internal static void Dash(WorldDraw draw,Point3d start,Point3d? target,double pixel)
        {
            if(!target.HasValue)return;
            var vector=target.Value-start;
            var length=vector.Length;
            if(length<=Math.Max(pixel,1e-9))return;
            var direction=vector/length;
            var dash=Math.Min(length*.4,Math.Max(pixel*6,length/300));
            draw.SubEntityTraits.Color=2;
            using(var line=new Point3dCollection{start,start})
                for(double i=0;i<length;i+=dash*1.65){
                    line[0]=start+direction*i;
                    line[1]=start+direction*Math.Min(i+dash,length);
                    draw.Geometry.Polyline(line,Vector3d.ZAxis,IntPtr.Zero);
                }
        }
    }
}
