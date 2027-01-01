using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;
using Autodesk.AutoCAD.DatabaseServices;

namespace CadPlugins.LandscapeCad
{
    internal sealed class GroundPatterns : Dictionary<string,List<double[]>>
    {
        private GroundPatterns() : base(StringComparer.OrdinalIgnoreCase) {}
        private readonly Dictionary<string,string> descriptions = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> standard=new HashSet<string>(StringComparer.OrdinalIgnoreCase){"SOLID","ANSI31","DOTS","AR-SAND"};
        internal bool IsStandard(string key)=>standard.Contains(key);
        internal string Caption(string key) => descriptions.TryGetValue(key,out string label) && label.Length>0 ? key+"  ·  "+label : key;

        internal static string Decode(byte[] data)
        {
            if (data.Length>=2 && ((data[0]==0xff && data[1]==0xfe) || (data[0]==0xfe && data[1]==0xff)))
                return (data[0]==0xff ? Encoding.Unicode : Encoding.BigEndianUnicode).GetString(data,2,data.Length-2);
            // AutoCAD's Chinese PAT files commonly use GBK. Preserve Unicode libraries.
            try { return new UTF8Encoding(false,true).GetString(data).TrimStart('\uFEFF'); }
            catch (DecoderFallbackException) { return Encoding.GetEncoding(54936).GetString(data); }
        }

        internal static GroundPatterns Read(Database db)
        {
            var result = new GroundPatterns { ["SOLID"] = new List<double[]>() };
            var files = new List<string>();
            foreach (var name in new[] { "acadiso.pat", "acad.pat" })
            {
                try { files.Add(HostApplicationServices.Current.FindFile(name, db, FindFileHint.Default)); }
                catch (Autodesk.AutoCAD.Runtime.Exception) { }
            }
            foreach (var folder in files.Select(Path.GetDirectoryName).Where(Directory.Exists).Distinct().ToArray())
                files.AddRange(Directory.GetFiles(folder, "*.pat"));
            foreach (var file in files.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                List<double[]> lines = null;
                string content;
                try { content=Decode(File.ReadAllBytes(file)); }
                catch (IOException) { continue; }
                catch (UnauthorizedAccessException) { continue; }
                foreach (var raw in content.Split('\n'))
                {
                    var line = raw.Split(';')[0].Trim();
                    if (line.StartsWith("*"))
                    {
                        string key = line.Substring(1).Split(',')[0].Trim();
                        if (result.ContainsKey(key) || key.Length == 0) lines = null;
                        else
                        {
                            result[key] = lines = new List<double[]>();
                            var source=Path.GetFileNameWithoutExtension(file);
                            if(source.Equals("acadiso",StringComparison.OrdinalIgnoreCase) || source.Equals("acad",StringComparison.OrdinalIgnoreCase))
                                result.standard.Add(key);
                            var comma=line.IndexOf(',');
                            if (comma>=0) result.descriptions[key]=line.Substring(comma+1).Trim();
                        }
                        continue;
                    }
                    if (lines == null || line.Length == 0) continue;
                    var parts = line.Split(',');
                    var nums = new double[parts.Length];
                    if (nums.Length >= 5 && Enumerable.Range(0, nums.Length).All(i =>
                        double.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out nums[i]) &&
                        !double.IsInfinity(nums[i]) && !double.IsNaN(nums[i]))) lines.Add(nums);
                }
            }
            if (!result.ContainsKey("ANSI31")) result["ANSI31"] = new List<double[]> { new double[] { 45,0,0,0,3.175 } };
            return result;
        }
    }

    internal sealed class GroundPreview : Control
    {
        private readonly GroundPatterns patterns;
        internal GroundPlant Plant;
        internal double? PreviewSpan;
        internal bool Paving;
        internal int TilePreset=-1;
        internal double TileLength, TileWidth, ColumnPitch, RowPitch;
        internal List<double[]> TileSegments;
        internal bool SingleTile;
        internal GroundPreview(GroundPatterns list)
        {
            patterns = list;
            BackColor = Color.Black;
            DoubleBuffered = true;
            Dock = DockStyle.Fill;
        }
        // Clip the sample by whole paving units rather than trimming a PAT through the last course.
        private void DrawTiles(Graphics g, Color color, float size)
        {
            int type=TilePreset;
            double unit=Math.Max(Math.Max(TileLength,TileWidth),TileSegments==null ? 0 : Math.Max(ColumnPitch,RowPitch));
            double length=TileLength/unit, width=TileWidth/unit;
            double span=PreviewSpan.Value/unit;
            int Count(double pitch) => (int)Math.Max(1,Math.Min(48,Math.Round(span/pitch)));
            var tiles=new List<RectangleF>();
            void Tile(double x,double y,double dx,double dy) =>
                tiles.Add(new RectangleF((float)x,(float)y,(float)dx,(float)dy));
            if(TileSegments!=null)
            {
                double col=ColumnPitch/unit,row=RowPitch/unit;
                int cols=SingleTile ? 1 : Count(col),rows=SingleTile ? 1 : Count(row);
                for(int r=0;r<rows;r++)
                    for(int c=0;c<cols;c++) Tile(c*col,r*row,length,width);
            }
            else if(type<5)
            {
                int cols=Count(length),rows=Count(width),period=type+1;
                for(int r=0;r<rows;r++)
                    for(int c=0;c<cols;c++)
                        Tile((c+(r%period)/(double)period)*length,r*width,length,width);
            }
            else if(type==5 || type==6)
            {
                int n=PavingPattern.Ratio(type);
                int cells=Math.Max(n+1,Count(width));
                for(int i=0;i<cells;i++)
                    for(int j=0;j<cells;j++)
                    {
                        if((i-j)%(2*n)==0 && i+n<=cells) Tile(i,j,n,1);
                        if((j-i-1)%(2*n)==0 && j+n<=cells) Tile(i,j,1,n);
                    }
            }
            else if(type==7)
            {
                double pitch=length+width;
                for(int row=0;row<Count(pitch);row++)
                    for(int col=0;col<Count(pitch);col++)
                    {
                        double x=col*pitch,y=row*pitch;
                        Tile(x,y,length,width);
                        Tile(x+length,y,width,length);
                        Tile(x+width,y+length,length,width);
                        Tile(x,y+width,width,length);
                    }
            }
            else
            {
                int n=PavingPattern.Ratio(type);
                for(int r=0;r<Count(length);r++)
                    for(int c=0;c<Count(length);c++)
                        for(int j=0;j<n;j++)
                            if((c+r)%2==0) Tile(c*n,r*n+j,n,1);
                            else Tile(c*n+j,r*n,1,n);
            }

            double w=tiles.Max(t=>t.Right),h=tiles.Max(t=>t.Bottom);
            double radians=Plant.Angle*Math.PI/180;
            double cs=Math.Abs(Math.Cos(radians)),sn=Math.Abs(Math.Sin(radians));
            double factor=Math.Min(size/(w*cs+h*sn),size/(w*sn+h*cs));
            var state=g.Save();
            try
            {
                g.TranslateTransform(Width/2,Height/2);
                g.ScaleTransform(1,-1);
                g.RotateTransform((float)Plant.Angle);
                bool square=!SingleTile && Math.Min(cs,sn)<1e-7;
                // Keep simple rectangular courses on an integral pixel pitch.
                if(square && type==0 && TileSegments==null)
                {
                    double pitch=Math.Min(length,width);
                    if(pitch*factor>=8) factor=Math.Floor(pitch*factor)/pitch;
                }
                g.SmoothingMode=square ? SmoothingMode.None : SmoothingMode.AntiAlias;
                float Pixel(double v) => (float)(square ? Math.Round(v*factor) : v*factor);
                using(var lines=new GraphicsPath())
                using(var pen=new Pen(color,1f))
                {
                    foreach(var t in tiles)
                    {
                        if(TileSegments!=null)
                        {
                            foreach(var segment in TileSegments)
                            {
                                lines.StartFigure();
                                lines.AddLine(Pixel(t.Left-w/2+segment[0]*length),Pixel(t.Top-h/2+segment[1]*width),
                                    Pixel(t.Left-w/2+segment[2]*length),Pixel(t.Top-h/2+segment[3]*width));
                            }
                            continue;
                        }
                        float x=Pixel(t.Left-w/2),y=Pixel(t.Top-h/2);
                        float dx=Pixel(t.Right-w/2)-x,dy=Pixel(t.Bottom-h/2)-y;
                        if(dx>0 && dy>0) lines.AddRectangle(new RectangleF(x,y,dx,dy));
                    }
                    if(lines.PointCount>0) g.DrawPath(pen,lines);
                }
            }
            finally { g.Restore(state); }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (Plant == null) return;
            var g = e.Graphics;
            float size = Math.Min(Width,Height) * .80f;
            if (size < 8 || !patterns.TryGetValue(Plant.Pattern ?? "",out var family)) return;
            var bounds = new RectangleF((Width-size)/2,(Height-size)/2,size,size);
            var color = Color.White;
            if (Plant.Color > 0 && Plant.Color < 256)
                using (var ac = Autodesk.AutoCAD.Colors.Color.FromColorIndex(Autodesk.AutoCAD.Colors.ColorMethod.ByAci,Plant.Color))
                    color = ac.ColorValue;
            if (Paving && (TilePreset>=0 || TileSegments!=null) && PreviewSpan.HasValue)
            {
                DrawTiles(g,color,size);
                return;
            }
            using (var pen = new Pen(color, 1f))
            {
                if (PreviewSpan.HasValue && !Paving) g.SmoothingMode = SmoothingMode.AntiAlias;
                g.DrawRectangle(Paving ? pen : Pens.Gray,bounds.X,bounds.Y,size,size);
                g.SetClip(bounds);
                if (Plant.Pattern.Equals("SOLID",StringComparison.OrdinalIgnoreCase))
                {
                    using (var brush = new SolidBrush(color)) g.FillRectangle(brush,bounds);
                    return;
                }
                if (family.Count == 0) return;
                double typical = family.Select(a=>Math.Abs(a[4])).Where(v=>v>0).DefaultIfEmpty(1).OrderBy(v=>v).ElementAt(
                    Math.Max(0,(family.Count(a=>Math.Abs(a[4])>0)-1)/2));
                var factor = size / 6 / typical * Math.Max(.06,Math.Min(16,Plant.Scale/100));
                if (PreviewSpan.HasValue) factor = size / PreviewSpan.Value;
                g.TranslateTransform(Width/2f,Height/2f);
                g.ScaleTransform(1,-1);
                g.RotateTransform((float)(Plant.Angle % 360));
                foreach (var line in family)
                {
                    var state = g.Save();
                    g.TranslateTransform((float)(line[1]*factor),(float)(line[2]*factor));
                    g.RotateTransform((float)line[0]);
                    double pitch = line[4]*factor;
                    if (Math.Abs(pitch) < 0.001) { g.Restore(state); continue; }
                    // Project the visible square into the local line coordinates, including the PAT origin.
                    RectangleF clip = g.VisibleClipBounds;
                    if (Math.Abs(clip.Top/pitch)>1e7 || Math.Abs(clip.Bottom/pitch)>1e7) { g.Restore(state); continue; }
                    int first=(int)Math.Floor(Math.Min(clip.Top/pitch,clip.Bottom/pitch))-1;
                    int last=(int)Math.Ceiling(Math.Max(clip.Top/pitch,clip.Bottom/pitch))+1;
                    int stride=Math.Max(1,(last-first)/400);
                    var dash = line.Skip(5).Select(d=>d*factor).ToArray();
                    double cycle=dash.Sum(Math.Abs);
                    for (int i=first;i<=last;i+=stride)
                    {
                        float y=(float)(i*pitch);
                        if (cycle < 1) { g.DrawLine(pen,clip.Left,y,clip.Right,y); continue; }
                        double shift=i*line[3]*factor;
                        double start=clip.Left+(shift-clip.Left)%cycle-cycle;
                        int remaining = 600;
                        for (var x=start;x<clip.Right && remaining-- > 0;x+=cycle)
                        {
                            double cursor=x;
                            foreach (var run in dash)
                            {
                                if (run >= 0) g.DrawLine(pen,(float)cursor,y,(float)(cursor+Math.Max(.7,run)),y);
                                cursor+=Math.Abs(run);
                            }
                        }
                    }
                    g.Restore(state);
                }
            }
        }
    }

    internal sealed class GroundPatternPicker : Form
    {
        internal string Selected;
        internal GroundPatternPicker(GroundPatterns patterns, GroundPlant plant, bool paving=false)
        {
            Text="选择填充样式"; Font=new System.Drawing.Font("Microsoft YaHei UI",9f); StartPosition=FormStartPosition.CenterParent; ClientSize=new Size(294,460);
            var box=new TableLayoutPanel { Dock=DockStyle.Fill,ColumnCount=1,RowCount=4,Padding=new Padding(8) };
            box.RowStyles.Add(new RowStyle(SizeType.Absolute,110));
            box.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            box.RowStyles.Add(new RowStyle(SizeType.Percent,100));
            box.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            var preview=new GroundPreview(patterns){Plant=plant.Copy(), Paving=paving};
            var search=new TextBox {Dock=DockStyle.Fill};
            var list=new ListBox {Dock=DockStyle.Fill,IntegralHeight=false,HorizontalScrollbar=true,FormattingEnabled=true};
            list.Format+=(s,e)=>e.Value=patterns.Caption((string)e.ListItem);
            var bar=new FlowLayoutPanel { Dock=DockStyle.Fill,AutoSize=true,FlowDirection=System.Windows.Forms.FlowDirection.RightToLeft };
            var ok=new Button {Text="确定",DialogResult=DialogResult.OK};
            var cancel=new Button {Text="取消",DialogResult=DialogResult.Cancel};
            bar.Controls.Add(cancel);bar.Controls.Add(ok);
            void Filter()
            {
                list.BeginUpdate();list.Items.Clear();
                list.Items.AddRange(patterns.Keys.Where(k=>patterns.Caption(k).IndexOf(search.Text,StringComparison.OrdinalIgnoreCase)>=0)
                    .OrderBy(k=>k,StringComparer.OrdinalIgnoreCase).ToArray());
                list.SelectedItem=plant.Pattern;
                if(list.SelectedIndex<0 && list.Items.Count>0) list.SelectedIndex=0;
                ok.Enabled=list.SelectedIndex>=0;
                list.EndUpdate();
            }
            list.SelectedIndexChanged+=(s,e)=>{Selected=list.SelectedItem as string;preview.Plant.Pattern=Selected;preview.Invalidate();};
            search.TextChanged+=(s,e)=>Filter();
            list.DoubleClick+=(s,e)=>{if(ok.Enabled)ok.PerformClick();};
            Filter();box.Controls.Add(preview,0,0);box.Controls.Add(search,0,1);box.Controls.Add(list,0,2);box.Controls.Add(bar,0,3);
            Controls.Add(box);AcceptButton=ok;CancelButton=cancel;
        }
    }
}
