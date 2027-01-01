using System;
using System.Linq;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using System.Globalization;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;

namespace CadPlugins.LandscapeCad
{
    public sealed class SheetDetail
    {
        public string Name="",Number="",Scale="",Source="";
        public double X,Y;
        public bool Review;
        public string Label(string sheet)=> (Number.Length>0?Number:"?")+"/"+sheet+"  "+Name+
            (Scale.Length>0?" ("+Scale+")":"")+(Review?"  · 待配对":"");
    }

    public sealed class SheetPage
    {
        public string File="", Space="", Frame="",Number="",Title="",Scale="",Paper="",Evidence="",Warning="",Stamp="";
        public bool Model,Manual;
        public bool HasTangent,UnresolvedTangent;
        // In-process identity only. A new scan also invalidates pages when only an xref changed.
        internal object ScanVersion;
        public SheetDate IssueDate;
        public Dictionary<string,string> TitleFields=new Dictionary<string,string>();
        public double X,Y,W,H,Angle,WidthMm,HeightMm;
        public List<SheetDetail> Details=new List<SheetDetail>();
        internal string Key=>File+"|"+Space+"|"+Frame;
        internal bool Valid=>W>0&&H>0;
        internal bool HasFrame=>Valid&&(Manual||!Frame.StartsWith("@",StringComparison.Ordinal));
        internal string PrintIssue="";
        internal string FrameIssue=>HasFrame?"":"缺少独立图框";
        internal static string ByNumber(string number)=>string.IsNullOrWhiteSpace(number)?"\uffff":Natural(number.Trim());
        internal string Label=>(Number==""?"待核图号":Number)+"  "+(Title==""?"待核图名":Title);
        internal string Dimensions=>WidthMm>0&&HeightMm>0?$"{WidthMm:0.##} × {HeightMm:0.##} mm":"未定纸张";
        internal SheetPage ForOutput(string paper){
            if(string.IsNullOrEmpty(paper)||paper==Paper)return this;
            var copy=(SheetPage)MemberwiseClone();copy.Paper=paper;return copy;
        }
        internal Point3d Corner(double x,double y)=> new Point3d(X+x*Math.Cos(Angle)-y*Math.Sin(Angle),Y+x*Math.Sin(Angle)+y*Math.Cos(Angle),0);
        internal Point2d Local(Point3d p)=>new Point2d((p.X-X)*Math.Cos(Angle)+(p.Y-Y)*Math.Sin(Angle),
            (p.Y-Y)*Math.Cos(Angle)-(p.X-X)*Math.Sin(Angle));
        internal bool Contains(Point3d p)
        {
            var q=Local(p);
            return q.X>=-W*.001&&q.X<=W*1.001&&q.Y>=-H*.001&&q.Y<=H*1.001;
        }
        internal Point3d[] Corners=>new[]{Corner(0,0),Corner(W,0),Corner(W,H),Corner(0,H)};
        internal static string Natural(string text)=>Regex.Replace(text??"","[0-9]+",m=>m.Value.PadLeft(12,'0'));
        internal void Warn(string value){if(!Warning.Contains(value)) Warning+=(Warning==""?"":"、")+value;}
        internal static string Standard(double width,double height)=>FrameRecognition.Standard.Label(width,height);
        internal void Size(double unitsPerMm)
        {
            if(unitsPerMm<=0)return;
            WidthMm=Math.Round(W/unitsPerMm,3);HeightMm=Math.Round(H/unitsPerMm,3);
            Paper=FrameRecognition.Current.Label(WidthMm,HeightMm);
            if(Paper=="")Paper=Dimensions.Replace(" mm","");
        }
    }

    internal sealed class SheetScan
    {
        private sealed class Word
        {
            internal SheetDate Date;
            internal Word Rebase(string prefix,Vector3d offset)
            {
                var copy=(Word)MemberwiseClone();
                copy.Owner=prefix+Owner;
                copy.Point+=offset;
                if(Id.StartsWith("/"))copy.Id=prefix+Id;
                return copy;
            }
            internal string Value,Tag,Owner,Hint;
            internal Point3d Point;
            internal double Height,Rotation; internal string Id;
        }
        private sealed class Frame
        {
            internal SheetPage Page;
            internal bool Known;
        }
        private readonly List<Frame> frames=new List<Frame>();
        private readonly FrameRecognition rules=FrameRecognition.Current;
        private readonly HashSet<string> matchedNames=new HashSet<string>();
        private readonly Dictionary<string,string> frameNames=new Dictionary<string,string>();
        private static readonly Regex NamedPaper=new Regex(@"(?<![A-Z0-9])A[0-4](?:\+(?:\d+/\d+|0\.\d+|\d+))?(?![A-Z0-9])",RegexOptions.IgnoreCase);
        private readonly List<Word> words=new List<Word>();
        private readonly Dictionary<Point3d,List<Tuple<Point3d,string>>> links=new Dictionary<Point3d,List<Tuple<Point3d,string>>>();
        private readonly HashSet<ObjectId> path=new HashSet<ObjectId>();
        private readonly Dictionary<ObjectId,bool> layers=new Dictionary<ObjectId,bool>();
        internal sealed class Batch
        {
            internal readonly Dictionary<string,SheetScan> References=new Dictionary<string,SheetScan>();
        }
        internal sealed class NeedsResolution:Exception {}
        bool hasTangent,unresolvedTangent;
        internal static bool IsTangent(ProxyEntity proxy)
        {
            if((proxy.OriginalDxfName??"").StartsWith("TCH",StringComparison.OrdinalIgnoreCase)||
               (proxy.OriginalClassName??"").StartsWith("TCH",StringComparison.OrdinalIgnoreCase))return true;
            var app=proxy.ApplicationDescription??"";
            return app.IndexOf("Tangent",StringComparison.OrdinalIgnoreCase)>=0||app.Contains("天正");
        }
        private Batch batch;
        private Dictionary<string,string> dependencies;
        private string sourceFile;
        private readonly HashSet<string> missing=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly List<Point3d[]> views=new List<Point3d[]>();
        private int skipped,proxies;
        private string file,space;
        private bool model,unitMissing;
        private double mm;
        private static readonly Regex NumberPattern=new Regex(@"^(?:[A-Za-z]{1,9}\s*[-_.－]\s*[A-Za-z0-9]+(?:[-_.－][A-Za-z0-9]+)*|[A-Za-z]{1,6}\d+\.\d+)$");
        private static readonly Regex Ratio=new Regex(@"^(?:比例\s*)?(?:1\s*[:：]\s*\d+(?:\.\d+)?|图示|详见各图|多比例|不按比例)$");
        private static readonly Regex Title=new Regex(@"(图|详|表|目录|说明|大样|平面|立面|剖面|索引|节点|设计)");
        private static readonly Regex FrameHint=new Regex(@"图框|图纸框|TITLE.?BLOCK|(?:^|\s)(?:BORDER|FRAME)(?:\s|$)|^(?:[\w]+-)?A[0-4]($|[^0-9])",RegexOptions.IgnoreCase);
        private static readonly Regex DetailHint=new Regex("图名标注|索引图名|详图编号|图名符号|TCH.*(TITLE|INDEX)|索引编号|^图名$|图名（",RegexOptions.IgnoreCase);
        private static readonly Regex PaperHint=new Regex(@"^A[0-4](?:\+\d+(?:/\d+)?)?$",RegexOptions.IgnoreCase);
        private static string Clean(string s)=>Regex.Replace((s??"").Trim(),@"\s+"," ");
        private static Point3d Flat(Point3d p)=>new Point3d(p.X,p.Y,0);
        private static Point3d Snap(Point3d p)=>new Point3d(Math.Round(p.X,4),Math.Round(p.Y,4),0);

        internal static List<SheetPage> Read(Database db,string file,Dictionary<string,string> dependencies=null,Batch batch=null)
        {
            var list=new List<SheetPage>();
            bool native=false,proxy=false;
            using(var tr=db.TransactionManager.StartOpenCloseTransaction())
            {
                var layouts=(DBDictionary)tr.GetObject(db.LayoutDictionaryId,OpenMode.ForRead);
                var spaces=new List<Layout>();
                foreach(DBDictionaryEntry pair in layouts)spaces.Add((Layout)tr.GetObject(pair.Value,OpenMode.ForRead));
                foreach(var layout in spaces.OrderBy(l=>l.TabOrder))
                {
                    var scan=new SheetScan{file=file,sourceFile=file,space=layout.LayoutName,model=layout.ModelType,dependencies=dependencies,batch=batch};
                    scan.mm=scan.model?Drawing.ReadSettings(db,tr).MillimetersPerUnit:
                        layout.PlotPaperUnits==PlotPaperUnit.Inches?25.4:1;
                    if(scan.mm<=0){scan.mm=1;scan.unitMissing=true;}
                    var rec=(BlockTableRecord)tr.GetObject(layout.BlockTableRecordId,OpenMode.ForRead);
                    scan.Walk(rec,tr,Matrix3d.Identity,"","",0);
                    native|=scan.hasTangent;
                    proxy|=scan.unresolvedTangent;
                    if(dependencies!=null&&scan.missing.Any(v=>!v.EndsWith(" 裁剪待核")))dependencies[""]="";
                    if(!scan.model&&scan.words.Any(v=>v.Hint.Contains("PUB_TEXT")&&v.Height>=1))scan.mm=1;
                    scan.LineFrames();
                    // A default Letter page setup can coexist with full-size metric frames.
                    if(!scan.model&&scan.frames.Any(f=>scan.rules.Label(f.Page.W,f.Page.H)!=""))scan.mm=1;
                    list.AddRange(scan.Resolve(layout));
                }
            }
            // A paper-space viewport may display model objects from any referenced block.
            foreach(var page in list){page.HasTangent=native||proxy;page.UnresolvedTangent=proxy;}
            return list;
        }

        // Reuse geometry across translated inserts. Retain rotation, scale and layer context.
        // Only plain data survives the lifetime of a side database.
        private void ReadLeaf(string name,Matrix3d transform,string token,string hint)
        {
            string stamp=SheetLibrary.Stamp(name);
            if(stamp=="")throw new NeedsResolution();
            if(dependencies!=null)dependencies[name]=stamp;
            var offset=Flat(Point3d.Origin.TransformBy(transform))-Point3d.Origin;
            var local=Matrix3d.Displacement(-offset)*transform;
            string key=name+"|"+stamp+"|"+hint+"|"+mm.ToString("R",CultureInfo.InvariantCulture)+"|"+
                string.Join(",",local.ToArray().Select(d=>d.ToString("R",CultureInfo.InvariantCulture)));
            if(!batch.References.TryGetValue(key,out var part)){
                part=new SheetScan{file=file,sourceFile=name,mm=mm,model=model,space=space};
                using(var side=new Database(false,true)){
                    side.ReadDwgFile(name,FileOpenMode.OpenForReadAndAllShare,false,null);
                    using(var sub=side.TransactionManager.StartOpenCloseTransaction())
                        part.Walk(Drawing.Model(side,sub),sub,local,"",hint,1);
                }
                if(part.hasReferences)throw new NeedsResolution();
                if(part.skipped==0&&batch.References.Count<96){
                    part.layers.Clear();
                    batch.References[key]=part;
                }
            }
            skipped+=part.skipped;proxies+=part.proxies;missing.UnionWith(part.missing);
            hasTangent|=part.hasTangent;unresolvedTangent|=part.unresolvedTangent;
            foreach(var match in part.matchedNames)matchedNames.Add(token+match);
            foreach(var pair in part.frameNames)frameNames[token+pair.Key]=pair.Value;
            foreach(var word in part.words)words.Add(word.Rebase(token,offset));
            foreach(var pair in part.links)
                foreach(var end in pair.Value)Link(Snap(pair.Key+offset),Snap(end.Item1+offset),token+end.Item2);
            foreach(var frame in part.frames){
                var p=frame.Page;
                frames.Add(new Frame{Known=frame.Known,Page=new SheetPage{File=file,Space=space,Model=model,
                    Frame=token+p.Frame,X=p.X+offset.X,Y=p.Y+offset.Y,W=p.W,H=p.H,Angle=p.Angle}});
            }
        }
        bool hasReferences;
        private void Walk(BlockTableRecord rec,Transaction tx,Matrix3d m,string owner,string hint,int depth)
        {
            if(depth>18||!path.Add(rec.ObjectId))return;
            try
            {
                foreach(ObjectId id in rec)
                {
                    if(id.IsErased)continue;
                    var dxf=id.ObjectClass.DxfName;
                    if(!model&&depth==0&&dxf=="VIEWPORT")
                    {
                        var vp=(Viewport)tx.GetObject(id,OpenMode.ForRead);
                        if(vp.Number!=1&&vp.Width>0&&vp.Height>0)views.Add(new[]{vp.CenterPoint-new Vector3d(vp.Width/2,vp.Height/2,0),vp.CenterPoint+new Vector3d(vp.Width/2,vp.Height/2,0)});
                    }
                    if(dxf!="INSERT"&&dxf!="TEXT"&&dxf!="MTEXT"&&dxf!="LWPOLYLINE"&&dxf!="LINE"&&dxf!="ATTDEF"&&dxf!="POLYLINE"
                        &&!dxf.StartsWith("TCH",StringComparison.OrdinalIgnoreCase)&&dxf!="ACAD_PROXY_ENTITY") continue;
                    try
                    {
                        var e=tx.GetObject(id,OpenMode.ForRead) as Entity;
                        if(e==null)continue;
                        if(e is ProxyEntity proxy){if(!unresolvedTangent&&IsTangent(proxy))unresolvedTangent=true;}
                        else if(dxf.StartsWith("TCH",StringComparison.OrdinalIgnoreCase))hasTangent=true;
                        if(!e.Visible)continue;
                        var layerId=e.LayerId;
                        if(!layers.TryGetValue(layerId,out bool visible)){
                            var layer=(LayerTableRecord)tx.GetObject(layerId,OpenMode.ForRead);
                            layers[layerId]=visible=!layer.IsFrozen&&!layer.IsOff;
                        }
                        if(!visible)continue;
                        var token=owner+"/"+id.Handle;
                        if(e is BlockReference b)
                        {
                            var def=(BlockTableRecord)tx.GetObject(b.BlockTableRecord,OpenMode.ForRead);
                            string name=b.IsDynamicBlock?((BlockTableRecord)tx.GetObject(b.DynamicBlockTableRecord,OpenMode.ForRead)).Name:def.Name;
                            if(name.StartsWith("-0LS")||name.StartsWith("_YD_IndexDim")||b.Layer=="YD-索引实体"||b.Layer=="YD-符号标注"||
                                SheetRecords.Has(b,tx,SheetRecords.Index)||PavingModule.Tagged(b))continue;
                            var context=name+" "+b.Layer;
                            if(rules.Matches(context))matchedNames.Add(token);
                            if(model&&(FrameHint.IsMatch(context)||NamedPaper.IsMatch(name)))frameNames[token]=context;
                            foreach(ObjectId aid in b.AttributeCollection)
                            {
                                var attr=(AttributeReference)tx.GetObject(aid,OpenMode.ForRead);
                                if(!attr.Invisible) Text(attr,m,token,context,attr.Tag);
                            }
                            if(def.IsFromExternalReference||def.IsFromOverlayReference)
                            {
                                hasReferences=true;
                                if(def.IsUnloaded){missing.Add(name);continue;}
                                if(!b.ExtensionDictionary.IsNull&&((DBDictionary)tx.GetObject(b.ExtensionDictionary,OpenMode.ForRead)).Contains("ACAD_FILTER")) missing.Add(name+" 裁剪待核");
                                // Read accessible leaf references once. Let AutoCAD resolve search paths,
                                // nested references and overlays if a direct read is not possible.
                                if(batch!=null&&depth==0){
                                    try{
                                        var full=Path.GetFullPath(Path.Combine(Path.GetDirectoryName(file),def.PathName));
                                        if(!full.EndsWith(".dwg",StringComparison.OrdinalIgnoreCase))throw new NeedsResolution();
                                        ReadLeaf(full,m*b.BlockTransform,token,context);
                                        continue;
                                    }catch(Exception){throw new NeedsResolution();}
                                }
                                if(batch!=null)throw new NeedsResolution();
                                if(def.XrefStatus!=XrefStatus.Resolved){missing.Add(name);continue;}
                                var source=def.GetXrefDatabase(false);
                                if(source!=null){
                                    var host=sourceFile;
                                    try{
                                        sourceFile=source.Filename;
                                        if(dependencies!=null)dependencies[sourceFile]=SheetLibrary.Stamp(sourceFile);
                                        using(var sub=source.TransactionManager.StartOpenCloseTransaction())
                                            Walk(Drawing.Model(source,sub),sub,m*b.BlockTransform,token,context,depth+1);
                                    }finally{sourceFile=host;}
                                    continue;
                                }
                                missing.Add(name);continue;
                            }
                            Walk(def,tx,m*b.BlockTransform,token,context,depth+1);
                        }
                        else if(e is Polyline p&&p.NumberOfVertices>=4&&p.NumberOfVertices<=5)
                        {
                            if(rules.Matches(e.Layer))matchedNames.Add(token);
                            if((p.Closed||p.StartPoint.DistanceTo(p.EndPoint)<1e-4)&&
                                (p.NumberOfVertices==4||p.GetPoint3dAt(0).DistanceTo(p.GetPoint3dAt(4))<1e-4)&&
                                Enumerable.Range(0,4).All(i=>Math.Abs(p.GetBulgeAt(i))<1e-8))
                                Candidate(Enumerable.Range(0,4).Select(i=>Flat(p.GetPoint3dAt(i).TransformBy(m))).ToArray(),token,FrameHint.IsMatch(hint+" "+e.Layer));
                        }
                        else if(model&&e is Polyline2d legacy&&legacy.Closed&&legacy.PolyType==Poly2dType.SimplePoly)
                        {
                            if(rules.Matches(e.Layer))matchedNames.Add(token);
                            var vertices=new List<Point3d>();
                            foreach(ObjectId vid in legacy){
                                var vertex=(Vertex2d)tx.GetObject(vid,OpenMode.ForRead);
                                if(Math.Abs(vertex.Bulge)>1e-8||vertices.Count==5){vertices.Clear();break;}
                                vertices.Add(Flat(legacy.VertexPosition(vertex).TransformBy(m)));
                            }
                            if(vertices.Count==4||vertices.Count==5&&vertices[0].DistanceTo(vertices[4])<1e-4)
                                Candidate(vertices.Take(4).ToArray(),token,FrameHint.IsMatch(hint+" "+e.Layer));
                        }
                        else if(e is Line l)
                        {
                            if(rules.Matches(e.Layer))matchedNames.Add(token);
                            var a=Snap(l.StartPoint.TransformBy(m));var b2=Snap(l.EndPoint.TransformBy(m));
                            if(a.DistanceTo(b2)*mm>=120){Link(a,b2,token);Link(b2,a,token);}
                        }
                        else if(e is AttributeDefinition ad){if(ad.Constant&&!ad.Invisible) Text(ad,m,owner,hint,ad.Tag);}
                        else if(e is DBText||e is MText)Text(e,m,owner,hint,"");
                        else if(dxf.StartsWith("TCH")||dxf=="ACAD_PROXY_ENTITY")
                        {
                            var parts=new DBObjectCollection();
                            int before=words.Count;
                            try
                            {
                                e.Explode(parts);
                                foreach(DBObject part in parts) if(part is Entity ent)Text(ent,m,token,dxf+" "+e.Layer,"");
                            }
                            catch(Autodesk.AutoCAD.Runtime.Exception){}
                            finally{foreach(DBObject part in parts)part.Dispose();}
                            if(words.Count==before)proxies++;
                        }
                    }
                    catch(NeedsResolution){throw;}
                    catch(System.Exception){skipped++;}
                }
            }
            finally{path.Remove(rec.ObjectId);}
        }
        private void Text(Entity e,Matrix3d m,string owner,string hint,string tag)
        {
            string value;Point3d pt; double h;
            if(e is MText mt){value=mt.Text;pt=mt.Location;h=mt.TextHeight;}
            else if(e is DBText t){value=t.TextString;pt=t.Position;h=t.Height;}
            else return;
            value=Clean(value);
            if(value.Length==0||value.Length>240||h<.0001)return;
            var direction=(e is MText multi?multi.Direction:
                Vector3d.XAxis.RotateBy(((DBText)e).Rotation,Vector3d.ZAxis)).TransformBy(m);
            var date=SheetDate.Detect(e,value,tag,sourceFile,file,owner);
            words.Add(new Word{Date=date,Id=e.ObjectId.IsNull?owner:e.Handle.ToString(),Rotation=Math.Atan2(direction.Y,direction.X),Value=value,Point=Flat(pt.TransformBy(m)),Tag=Clean(tag).ToUpperInvariant(),
                Owner=owner,Hint=hint+" "+e.Layer,Height=h*Vector3d.YAxis.TransformBy(m).Length});
        }
        private void Link(Point3d a,Point3d b,string id)
        {
            if(!links.TryGetValue(a,out var ends))links[a]=ends=new List<Tuple<Point3d,string>>();
            if(ends.Count<10)ends.Add(Tuple.Create(b,id));
        }
        private void LineFrames()
        {
            foreach(var pair in links)
            {
                var a=pair.Key;
                foreach(var x in pair.Value)
                foreach(var y in pair.Value)
                {
                    if(string.CompareOrdinal(x.Item2,y.Item2)>=0)continue;
                    var c=Snap(x.Item1+(y.Item1-a));
                    if(!links.TryGetValue(c,out var tail)||!tail.Any(z=>z.Item1==x.Item1)||!tail.Any(z=>z.Item1==y.Item1))continue;
                    if(new[]{x.Item1,y.Item1,c}.Any(p=>p.Y<a.Y||p.Y==a.Y&&p.X<a.X))continue;
                    Candidate(new[]{a,x.Item1,c,y.Item1},x.Item2+"+"+y.Item2,false);
                }
            }
        }
        private void Candidate(Point3d[] pts,string id,bool known)
        {
            var x=pts[1]-pts[0];var y=pts[3]-pts[0];
            if(Math.Min(x.Length,y.Length)*mm<140 || Math.Abs(x.DotProduct(y))>x.Length*y.Length*.001 ||
                (pts[0]+x+y).DistanceTo(pts[2])>Math.Min(x.Length,y.Length)*.001)return;
            if(Math.Abs(y.X/y.Length)>Math.Abs(x.X/x.Length)){var temp=x;x=y;y=temp;}
            var o=pts[0];
            if(x.X<0){o+=x;x=-x;}
            if(y.Y<0){o+=y;y=-y;}
            var p=new SheetPage{File=file,Model=model,Space=space,X=o.X,Y=o.Y,Frame=id,W=x.Length,H=y.Length,Angle=Math.Atan2(x.Y,x.X)};
            frames.Add(new Frame{Page=p,Known=known});
        }

        private bool MatchesName(string frame)
        {
            foreach(var id in frame.Split('+')){
                string token=id;
                while(token.Length!=0){
                    if(matchedNames.Contains(token))return true;
                    int cut=token.LastIndexOf('/');
                    if(cut<=0)break;
                    token=token.Substring(0,cut);
                }
            }
            return false;
        }

        private string FrameName(SheetPage page)
        {
            string token=page.Frame.Split('+')[0];
            int cut;
            while((cut=token.LastIndexOf('/'))>0){
                token=token.Substring(0,cut);
                if(frameNames.TryGetValue(token,out var name))return name;
            }
            return "";
        }

        private List<SheetPage> Resolve(Layout layout)
        {
            var pages=new List<SheetPage>();
            var numbers=words.Where(IsSheetNumber).ToArray();
            var scales=words.Where(v=>Ratio.IsMatch(v.Value)||v.Tag=="比例"||v.Tag=="图纸比例"||v.Tag=="SCALE").ToArray();
            foreach(var f in frames.OrderByDescending(t=>t.Page.W*t.Page.H))
            {
                var p=f.Page;
                if(rules.Restricted){
                    if(!MatchesName(p.Frame))continue;
                    f.Known=true;
                }
                if(pages.Any(other=>(other.W*other.H<p.W*p.H*1.36||SameBlock(other,p))&&p.Corners.All(other.Contains)))continue;
                // Layout frames already have a paper scale. Keep their footprint for
                // containment checks, but skip title and detail searches for disabled sheets.
                if(!model&&rules.Label(p.W*mm,p.H*mm)!=""&&!rules.Accept(p.W*mm,p.H*mm)){
                    p.Size(1/mm);
                    pages.Add(p);
                    continue;
                }
                var codes=numbers.Where(n=>p.Contains(n.Point)).ToArray();
                // For an unnamed model rectangle without a sheet number, require
                // a real title and scale on a recognized sheet size.
                bool unnumberedOutline=!f.Known&&codes.Length==0&&model&&FrameName(p)=="";
                if(unnumberedOutline&&!scales.Any(v=>p.Contains(v.Point)))continue;
                if(!model&&Math.Min(p.W,p.H)*mm<(f.Known?140:190))continue;
                var nearby=words.Where(v=>p.Contains(v.Point)).ToList();
                Identify(p,nearby);
                if(unnumberedOutline&&(p.Title==""||p.Scale==""||rules.Label(p.WidthMm,p.HeightMm)==""))continue;
                if(model&&p.Number==""&&p.Title==""&&p.Paper=="")continue;
                if(!f.Known&&p.Number==""&&(p.Title==""||p.Scale=="")&&(!model||FrameName(p)=="")&&(model||rules.Label(p.WidthMm,p.HeightMm)==""))continue;
                // A detail code inside an arbitrary model rectangle is not a title block.
                if(!f.Known&&model&&p.Title==""&&rules.Label(p.WidthMm,p.HeightMm)==""&&
                    !codes.Any(c=>IsNumberTag(c.Tag)))continue;
                // Suppress a container of several sheets, never a frame because it
                // contains its own title cells, detail numbers or viewport border.
                if(!f.Known&&codes.Select(c=>c.Value).Distinct().Count()>1&&frames.Count(child=>
                    child.Page.W*child.Page.H<p.W*p.H*.65&&!SameBlock(child.Page,p)&&
                    Math.Min(child.Page.W,child.Page.H)*mm>=140&&child.Page.Corners.All(p.Contains)&&
                    codes.Any(n=>child.Page.Contains(n.Point)))>=2)continue;
                p.Evidence=(f.Known?"图框块":p.Frame.Contains("+")?"四边线":"矩形")+" "+p.Frame+"  "+p.Evidence;
                pages.Add(p);
            }
            // Missing sheet references: infer a provisional window only for a repeated publication title strip.
            if(!model&&!rules.Restricted)
            foreach(var n in numbers.Where(v=>v.Hint.Contains("PUB_TEXT")&&v.Value.Any(char.IsDigit)&&!pages.Any(z=>z.Contains(v.Point))))
            {
                var fields=words.Where(v=>v!=n&&v.Hint.Contains("PUB_TEXT")&&v.Point.DistanceTo(n.Point)<110).ToList();
                var title=fields.Where(v=>!Ratio.IsMatch(v.Value)&&v.Value.Length>2&&!NumberPattern.IsMatch(v.Value)).OrderBy(v=>v.Point.DistanceTo(n.Point)).FirstOrDefault();
                if(title==null||title.Value.StartsWith("DRAWING TITLE",StringComparison.OrdinalIgnoreCase))continue;
                var p=new SheetPage{File=file,Space=space,Frame="@text/"+n.Id,Angle=n.Rotation,Evidence="图签定位 · PUB_TEXT"};
                var end=n.Point+new Vector3d(45+n.Value.Length*n.Height*.33,-14.2,0).RotateBy(n.Rotation,Vector3d.ZAxis);
                p.X=end.X;p.Y=end.Y;
                var boxes=views.Select(a=>a.Select(p.Local).ToArray()).Where(a=>a.All(q=>q.X<=1&&q.X>=-1500&&q.Y>=-1&&q.Y<870)&&a.Max(q=>q.X)>-350).ToList();
                double len=boxes.Count==0?800:-boxes.Min(a=>a.Min(q=>q.X));
                double h=boxes.Count==0?560:boxes.Max(a=>a.Max(q=>q.Y));
                p.H=h>594?841:h>420||len>745?594:420;
                double basic=p.H==841?1189:p.H==594?841:594;
                p.W=basic*Math.Max(1,Math.Ceiling(len/basic*4)/4);
                var origin=p.Corner(-p.W,0);p.X=origin.X;p.Y=origin.Y;
                Identify(p,words.Where(v=>p.Contains(v.Point)).ToList());
                p.Number=n.Value;p.Title=title.Value;p.Scale=fields.FirstOrDefault(v=>Ratio.IsMatch(v.Value))?.Value??"";
                p.Warn("无外框，推算范围待核");pages.Add(p);
            }
            if(pages.Count==0)
            {
                var p=new SheetPage{File=file,Space=space,Model=model,Frame="@layout",Evidence=$"未检测到独立外框 · 矩形 {frames.Count} 文字 {words.Count} 图号候选 {numbers.Length}"};
                if(!rules.Restricted&&!model&&words.Count>0&&!words.Any(v=>v.Value.StartsWith("DRAWING TITLE",StringComparison.OrdinalIgnoreCase)))
                {
                    var sz=layout.PlotPaperSize;
                    if(sz.X>0&&sz.Y>0)
                    {
                        bool turn=layout.PlotRotation==PlotRotation.Degrees090||layout.PlotRotation==PlotRotation.Degrees270;
                        p.W=(turn?sz.Y:sz.X)/mm;p.H=(turn?sz.X:sz.Y)/mm;
                        Identify(p,words);
                        p.Warn("布局纸张待确认");
                    }
                }
                if(!p.Valid)p.Warn("未识别图框");
                pages.Add(p);
            }
            // Filter after suppressing inner borders, so they cannot replace a disabled outer sheet.
            pages.RemoveAll(p=>p.Valid&&!rules.Accept(p.WidthMm,p.HeightMm));
            if(pages.Count==0)pages.Add(new SheetPage{File=file,Space=space,Model=model,Frame="@layout",Warning="图幅已过滤"});
            // A reusable title-block DWG often has no sheet number or scale. Keep
            // its date on the space record without making it a printable sheet.
            if(pages.Count==1&&pages[0].Frame=="@layout")
                pages[0].IssueDate=TemplateDate();
            foreach(var p in pages)
            {
                if(unitMissing&&p.Valid)p.Warn("模型单位未知，暂按毫米");
                if(missing.Count>0)p.Warn("参照待核 "+string.Join(" ",missing.Take(3)));
                if(skipped+proxies>0)p.Evidence+="  未读 "+skipped+" / 代理 "+proxies;
                if(p.Valid&&p.Title=="")p.Warn("缺图名");
                if(p.Valid&&p.Number=="")p.Warn("缺图号");
                if(p.Valid&&p.Details.Any(d=>d.Review))p.Warn("子图待配对");
                if(p.WidthMm<=0)p.Warn("纸幅待定");
            }
            return pages;
        }

        private SheetDate TemplateDate()
        {
            var local=words.Where(w=>w.Date!=null&&string.Equals(w.Date.File,file,StringComparison.OrdinalIgnoreCase)).ToList();
            if(local.Count==0)return null;
            var captions=words.Where(w=>Regex.IsMatch(w.Value,@"^(出图日期|制图日期|日期|ISSUE\s*DATE|DATE)[:：]?$",RegexOptions.IgnoreCase)).ToArray();
            var name=Path.GetFileNameWithoutExtension(file);
            bool template=NamedPaper.IsMatch(name)||name.Contains("图框")||name.Contains("图签");
            var candidates=local.Where(w=>w.Date.Explicit||captions.Any(t=>
                t.Point.DistanceTo(w.Point)<=30*Math.Max(t.Height,w.Height))||
                (template&&captions.Length>0)).Select(w=>w.Date)
                .GroupBy(d=>d.Handle).Select(g=>g.First()).ToList();
            if(candidates.Any(d=>d.Explicit))candidates.RemoveAll(d=>!d.Explicit);
            if(candidates.Count>1)return new SheetDate{Problem="有多个候选日期，请人工核对"};
            return candidates.FirstOrDefault();
        }

        private static bool SameBlock(SheetPage a,SheetPage b)
        {
            int end=a.Frame.LastIndexOf('/');
            return end>0&&end==b.Frame.LastIndexOf('/')&&string.CompareOrdinal(a.Frame,0,b.Frame,0,end)==0;
        }
        private static bool IsNumberTag(string s)=>Regex.IsMatch(s,@"^(图纸图号|图号|图纸编号|图纸号|DWG[ _-]?(NO|NUMBER)|SHEET[ _-]?(NO|NUMBER)|DRAWING[ _-]?(NO|NUMBER))$");
        private static bool IsSheetNumber(Word v)
        {
            if(v.Hint.IndexOf("DIM_LEAD",StringComparison.OrdinalIgnoreCase)>=0||IsDetail(v))return false;
            if(IsNumberTag(v.Tag))return v.Value.Any(char.IsLetterOrDigit);
            return v.Value.Any(char.IsDigit)&&NumberPattern.IsMatch(v.Value);
        }
        private static bool IsDetail(Word v)=>!FrameHint.IsMatch(v.Hint)&&(DetailHint.IsMatch(v.Hint.Trim())||
            Regex.IsMatch(v.Hint,@"(^|\s)图名(\s|$)")||v.Tag=="索引编号"||v.Tag=="编号");
        private void Identify(SheetPage p,List<Word> pool)
        {
            // Keep the physical frame unchanged. Rank title cells in the reading
            // direction of the drawing number, including rotated nested xrefs.
            double Score(Word v,double angle)
            {
                var q=p.Local(v.Point);
                double x=q.X/p.W,y=q.Y/p.H;
                switch(((int)Math.Round((angle-p.Angle)*2/Math.PI)%4+4)%4)
                {
                    case 1:return 2-x-y;
                    case 2:return x+1-y;
                    case 3:return x+y;
                    default:return 1-x+y;
                }
            }
            var main=pool.Where(v=>!IsDetail(v)).ToList();
            var number=main.Where(IsSheetNumber).OrderByDescending(v=>IsNumberTag(v.Tag))
                .ThenByDescending(v=>Regex.IsMatch(v.Value,@"^[A-Za-z]+[-－]\d+(?:\.\d+)*$"))
                .ThenByDescending(v=>v.Hint.Contains("PUB_TEXT")).ThenBy(v=>Score(v,v.Rotation)).FirstOrDefault();
            p.Number=number?.Value??"";
            double reading=number?.Rotation??p.Angle;
            double RelativeDistance(Word v)=>number==null?0:number.Point.DistanceTo(v.Point)/Math.Max(p.W,p.H);
            main=main.OrderBy(v=>Score(v,reading)+RelativeDistance(v)+.24*(1-Math.Cos(v.Rotation-reading))).ToList();
            bool Within(Word v)=>Score(v,reading)<.53||number!=null&&RelativeDistance(v)<.26;
            foreach(var word in main){
                if(word.Tag.Length==0&&(!Within(word)||word.Value.IndexOfAny(new[]{':','：'})<0))continue;
                PrintName.ReadField(p,word.Tag,word.Value);
            }
            var dates=main.Where(v=>v.Date!=null&&(v.Date.Explicit||Within(v))).ToList();
            if(dates.Any(v=>v.Date.Explicit))dates.RemoveAll(v=>!v.Date.Explicit);
            if(dates.Count==1)p.IssueDate=dates[0].Date;
            else if(dates.Count>1)p.IssueDate=new SheetDate{Problem="有多个候选日期，请人工核对"};
            Word Field(string pattern)=>main.FirstOrDefault(v=>Regex.IsMatch(v.Tag,pattern));
            var title=Field("^(图名|图纸名称|图纸名|工程图名|TITLE|SHEET_?NAME|DRAWING_?TITLE)$")??
                main.FirstOrDefault(v=>v.Date==null&&Within(v)&&v.Value.Length>=3&&(Title.IsMatch(v.Value)||v.Value.Contains("清单"))&&!Ratio.IsMatch(v.Value)&&v!=number&&
                    !Regex.IsMatch(v.Value,@"^(图纸名称|图纸编号|图纸图号|图名|图号|设计|设计人|图幅|制图|审图|图纸比例|图纸目录表头|设计阶段|设计总负责人|.*设计单位)$|有限公司"));
            p.Title=title?.Value??"";
            p.Scale=(Field("^(比例|图纸比例|SCALE)$")??main.FirstOrDefault(v=>Within(v)&&Ratio.IsMatch(v.Value)))?.Value??"";
            var paper=Field("^(图幅|图纸规格|纸张|SIZE)$")??main.FirstOrDefault(v=>Within(v)&&PaperHint.IsMatch(v.Value));
            p.Evidence+=number!=null&&number.Tag!=""?"图号属性 "+number.Tag:"标题栏文字";
            if(!model)p.Size(rules.Label(p.W,p.H)!=""?1:1/mm);
            else
            {
                var ratio=Regex.Match(p.Scale,@"1\s*[:：]\s*(\d+(?:\.\d+)?)");
                if(ratio.Success)p.Size(double.Parse(ratio.Groups[1].Value,CultureInfo.InvariantCulture)/mm);
                if(p.WidthMm<=0||rules.Label(p.WidthMm,p.HeightMm)=="")
                {
                    var choices=new[]{1,2,5,10,20,25,30,40,50,60,75,80,100,120,125,150,200,250,300,400,500,600,750,800,1000,1500,2000,5000}
                        .Where(n=>rules.Label(p.W*mm/n,p.H*mm/n)!="").ToList();
                    // A 594 × 420 frame could be A2 at 1:1 or A4 at 1:2. Match the
                    // actual outline against the title field and its enclosing insert first.
                    string named=NamedPaper.Match(FrameName(p)).Value;
                    if(named=="")named=NamedPaper.Match(Path.GetFileNameWithoutExtension(file)).Value;
                    string expected=(paper?.Value??named).ToUpperInvariant().Replace("+0.25","+1/4").Replace("+0.5","+1/2").Replace("+0.75","+3/4");
                    int choice=choices.FirstOrDefault(n=>rules.Label(p.W*mm/n,p.H*mm/n)==expected);
                    if(choice==0&&choices.Contains(1))choice=1;
                    if(choice==0&&choices.Count==1)choice=choices[0];
                    if(choice>0){
                        p.Size(choice/mm);
                        p.Evidence+=" · 模型图框 1:"+choice;
                        if(p.Scale=="")p.Scale="1:"+choice;
                        if(ratio.Success||expected!=""&&expected!=p.Paper||choice!=1&&expected=="")p.Warn("模型比例待核");
                    }
                    else if(expected!=""&&rules.Label(p.W,p.H)==expected){
                        p.Size(1);
                        p.Warn("模型单位待核");
                    }
                    else p.Warn("非标准图幅待核");
                }
            }
            if(!rules.Accept(p.WidthMm,p.HeightMm))return;
            if(paper!=null)
            {
                if(paper.Value!=p.Paper)p.Warn("图幅与实测待核");
                p.Paper=paper.Value;
            }
            var candidates=pool.Where(v=>IsDetail(v)||Regex.IsMatch(v.Hint,"图名|INDEX|索引",RegexOptions.IgnoreCase)).ToList();
            var owners=new HashSet<string>(candidates.Select(v=>v.Owner).Where(o=>o!=""));
            var identified=new HashSet<Word>(candidates);
            var digits=pool.Where(v=>owners.Contains(v.Owner)||identified.Contains(v)).Where(v=>Regex.IsMatch(v.Value,@"^\d{1,4}$")).ToArray();
            foreach(var t in candidates.Where(v=>v!=title&&!Ratio.IsMatch(v.Value)&&!NumberPattern.IsMatch(v.Value)&&
                (v.Tag=="图名"||v.Tag=="名称"||v.Value.Length>2&&Title.IsMatch(v.Value))))
            {
                var group=digits.Where(n=>n.Owner!=""&&n.Owner==t.Owner).ToArray();
                var near=(group.Length>0?group:digits.Where(n=>t.Point.DistanceTo(n.Point)<=8*Math.Max(t.Height,n.Height)))
                    .OrderBy(n=>t.Point.DistanceTo(n.Point)).Take(2).ToArray();
                bool uncertain=near.Length==0||near.Length>1&&t.Point.DistanceTo(near[1].Point)-t.Point.DistanceTo(near[0].Point)<.5*t.Height;
                string num=uncertain?"":near[0].Value;
                var scale=candidates.FirstOrDefault(n=>n.Owner==t.Owner&&n.Owner!=""&&Ratio.IsMatch(n.Value));
                p.Details.Add(new SheetDetail{Number=num,Name=t.Value,X=t.Point.X,Y=t.Point.Y,Scale=scale?.Value??"",Source=t.Owner,
                    Review=uncertain||group.Length==0});
            }
            foreach(var g in p.Details.Where(d=>d.Number!="").GroupBy(d=>d.Number).Where(g=>g.Count()>1))
                foreach(var d in g)d.Review=true;
        }
    }
}
