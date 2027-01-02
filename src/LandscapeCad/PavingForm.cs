using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;

namespace CadPlugins.LandscapeCad
{
    internal sealed class PavingForm : Form
    {
        internal const string DefaultLayer = LayerMapping.PavingFill;
        internal string Request;
        internal bool Inside, Holes, PickOrigin;
        private readonly CheckBox maxArc;
        private readonly bool loft;
        internal double DefaultWidth => drawing.Checked && sample?.StandardSegment==true ? Number(1) :
            values[1].Enabled ? Number(1)*Number(4) : fallbackWidth;
        private readonly double fallbackWidth;
        internal string LayerName => layers.Text;
        internal DrawingItem Result;
        private readonly GroundPatterns patterns;
        private readonly GroundPreview preview;
        private readonly Label warning;
        private readonly RadioButton custom, drawing, library;
        private readonly ComboBox preset, layers, material;
        private readonly TextBox[] values = new TextBox[6];
        private readonly Button[] picks = new Button[6];
        private readonly ToolTip tips = new ToolTip();
        private readonly Button place;
        private readonly ContextMenuStrip options = new ContextMenuStrip();
        private readonly List<DrawingItem> materials;
        private PavingSample sample;
        private string libraryName = "ANSI31";
        private bool busy;
        private string suggested = "";
        private string oldLength, oldWidth, freeWidth;
        private string error;
        private const string PreviewKey = "#LS_PREVIEW";
        private readonly Color accent = Color.FromArgb(13,103,96);

        internal PavingForm(GroundPatterns patterns, string[] layerNames, List<DrawingItem> materials, double unit, bool loft = false, string defaultLayer = DefaultLayer)
        {
            this.patterns = patterns;
            this.materials = materials;
            this.loft=loft;
            fallbackWidth=200/unit;
            Text = loft ? "超级放样" : "超级填充";
            Font = new Font("Microsoft YaHei UI", 9);
            ClientSize = new Size(222, 538);
            MaximizeBox = MinimizeBox = ShowInTaskbar = false;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterParent;
            BackColor = Color.FromArgb(246,248,249);
            ForeColor = Color.FromArgb(30,46,56);
            var panel = new Panel { Bounds = new Rectangle(10,10,202,164), BackColor = Color.FromArgb(19,26,32) };
            preview = new GroundPreview(patterns) { BackColor = panel.BackColor, Paving = true };
            warning = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter,
                Padding = new Padding(9), ForeColor = Color.White, Visible = false };
            panel.Controls.Add(warning);
            panel.Controls.Add(preview);
            Controls.Add(panel);
            var group = new GroupBox { Text = "填充图案", Bounds = new Rectangle(10,179,202,81) };
            Controls.Add(group);
            RadioButton Mode(string title, int x, int y)
            {
                var radio = new RadioButton { Text = title, AutoSize = true, Location = new Point(x,y) };
                group.Controls.Add(radio);
                return radio;
            }
            custom = Mode("自定义",7,20);
            drawing = Mode("图面提取",7,50);
            library = Mode("图库",117,50);
            preset = LegendManager.Choice(PavingPattern.Names);
            preset.Name = "Preset";
            preset.Bounds = new Rectangle(79,18,116,25);
            group.Controls.Add(preset);
            var extract = ActionButton(group,"",84,47,26,26);
            SetPickIcon(extract, loft ? "拾取填充作为标准段，接着选择放样路径" : "从图面提取填充或线条单元");
            extract.Name = "Extract";
            extract.Click += (s,e) => { drawing.Checked = true; Ask("Extract"); };
            var browse = ActionButton(group,"…",169,47,26,26);
            browse.Click += (s,e) =>
            {
                patterns.Remove(PreviewKey);
                using (var dialog = new GroundPatternPicker(patterns,new GroundPlant { Pattern=libraryName, Scale=100, Color=8 },true))
                {
                    if (dialog.ShowDialog(this) != DialogResult.OK) { RefreshPattern(); return; }
                    libraryName = dialog.Selected;
                    library.Checked = true;
                    UpdateForm();
                }
            };
            layers = LegendManager.Choice(new[] { defaultLayer }.Concat(layerNames.Where(n => n != defaultLayer)).ToArray());
            layers.Name = "Layer";
            material = new ComboBox { Name = "Material", DropDownStyle = ComboBoxStyle.DropDown };
            material.Items.AddRange(materials.Select(m => m.Name).Distinct().ToArray());
            void Caption(string text, int y) => Controls.Add(new Label { Text = text, TextAlign = ContentAlignment.MiddleRight,
                Bounds = new Rectangle(3,y,61,26) });
            Caption("图层",267);
            Caption("名称",296);
            layers.Bounds = new Rectangle(71,267,141,25);
            material.Bounds = new Rectangle(71,296,141,25);
            layers.DropDownWidth = material.DropDownWidth = 255;
            Controls.Add(layers);
            Controls.Add(material);
            var captions = new[] { "长度","宽度","列间距","行间距","比例","角度 (°)" };
            var keys = new[] { "Length","Width","Column","Row","Scale","Angle" };
            var initial = new[] { 400/unit, 200/unit, 400/unit, 200/unit, 1, 0 };
            for (int i=0; i<6; i++)
            {
                int y=325+i*29, field=i;
                if (loft && i>=4) y-=58;
                if (!loft || i<2 || i>=4) Caption(captions[i],y);
                var box = values[i] = new TextBox { Name=keys[i], Text=Format(initial[i]), Bounds=new Rectangle(71,y,i==4?141:110,25) };
                Controls.Add(box);
                if (i != 4)
                {
                    var button = picks[i] = ActionButton(this,"",186,y-1,26,26);
                    button.Name = "Pick" + keys[i];
                    SetPickIcon(button,"图面量取" + (i==5 ? "角度" : captions[i]));
                    button.Click += (s,e) => Ask(keys[field]);
                }
                if (loft && (i==2 || i==3)) box.Visible=picks[i].Visible=false;
                box.TextChanged += (s,e) => UpdateForm(field);
            }
            maxArc=new CheckBox { Name="MaxArc",Text="以最大弧为标准尺寸分割",Checked=true,
                Bounds=new Rectangle(18,441,200,26),Visible=loft };
            Controls.Add(maxArc);
            if (loft) ClientSize=new Size(222,508);
            int bottom=loft ? 474 : 504;
            place = ActionButton(this,loft ? "放样" : "布置",10,bottom,loft ? 97 : 72,27);
            place.Name = "Place";
            place.ForeColor = Color.White;
            place.BackColor = accent;
            place.Click += (s,e) => Place(false,false);
            var more = ActionButton(this,"▾",82,504,25,27);
            more.Visible=!loft;
            more.Click += (s,e) => options.Show(more, new Point(0,more.Height));
            options.Items.Add("选择边界",null,(s,e)=>Place(false,false));
            options.Items.Add("点取内部",null,(s,e)=>Place(true,false));
            options.Items.Add("选择边界并扣除内岛",null,(s,e)=>Place(false,true));
            options.Items.Add(new ToolStripSeparator());
            var origin = new ToolStripMenuItem("指定起铺点") { CheckOnClick = true };
            origin.CheckedChanged += (s,e)=>PickOrigin=origin.Checked;
            options.Items.Add(origin);
            var close = ActionButton(this,"关闭",119,bottom,93,27);
            close.DialogResult = DialogResult.Cancel;
            CancelButton = close;
            AcceptButton = place;
            custom.CheckedChanged += (s,e) => { if (custom.Checked) UpdateForm(); };
            library.CheckedChanged += (s,e) => { if (library.Checked) UpdateForm(); };
            drawing.CheckedChanged += (s,e) => { if (drawing.Checked) UpdateForm(); };
            preset.SelectedIndexChanged += (s,e)=>UpdateForm();
            material.TextChanged += (s,e)=> { if (!busy) RefreshPattern(); };
            custom.Checked = true;
        }

        private Button ActionButton(Control parent, string text, int x, int y, int width, int height)
        {
            var b = new Button { Text=text, FlatStyle=FlatStyle.Flat, BackColor=Color.White, Bounds=new Rectangle(x,y,width,height),
                Padding=Padding.Empty, Margin=Padding.Empty };
            b.FlatAppearance.BorderColor=Color.FromArgb(194,205,210);
            parent.Controls.Add(b);
            return b;
        }

        private void SetPickIcon(Button button, string hint)
        {
            tips.SetToolTip(button,hint);
            button.AccessibleName = hint;
            button.Paint += (s,e) =>
            {
                var g=e.Graphics;
                g.SmoothingMode=System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                g.ScaleTransform(button.Width/26f, button.Height/26f);
                using (var pen=new Pen(button.Enabled ? accent : Color.Silver,1.5f))
                {
                    g.DrawRectangle(pen,5,5,10,10);
                    g.DrawLines(pen,new[]{new Point(11,11),new Point(21,15),new Point(17,16),new Point(19,20),new Point(17,21),new Point(14,17),new Point(12,20),new Point(11,11)});
                }
            };
        }

        private void Ask(string action) { Request=action; DialogResult=DialogResult.Retry; }
        private void Place(bool inside, bool holes)
        {
            RefreshPattern();
            if (Result==null) { MessageBox.Show(this,error,Text); return; }
            if (loft) PrepareLoft();
            Inside=inside; Holes=holes;
            Ask("Place");
        }

        internal void PrepareLoft()
        {
            if(Result==null) throw new InvalidOperationException(error);
            if(!string.Equals(Result.Pattern,"SOLID",StringComparison.OrdinalIgnoreCase) || Result.LoftTile!=null)
            {
                Result.LoftMaxArc=maxArc.Checked;
                double pitch=0;
                if (custom.Checked) pitch=Number(0);
                else if (drawing.Checked) pitch=Number(2);
                else if (patterns.TryGetValue(libraryName,out var families))
                    pitch=families.Select(row=>Math.Abs(row[4])).DefaultIfEmpty(0).Max();
                Result.LoftLength=pitch*Result.PatternScale;
            }
        }

        internal void SetSample(PavingSample value)
        {
            sample=value;
            busy=true;
            drawing.Checked=true;
            values[4].Text="1"; values[5].Text="0";
            busy=false;
            UpdateForm();
        }

        internal void Measured(string key, double value)
        {
            var box=values.Single(v=>v.Name==key);
            box.Text=Format(value);
            box.SelectAll();
        }

        private static string Format(double value) => value.ToString("G12",CultureInfo.CurrentCulture);

        private double Number(int i)
        {
            if (!double.TryParse(values[i].Text,NumberStyles.Float,CultureInfo.CurrentCulture,out double n) ||
                double.IsNaN(n) || Math.Abs(n)>1e9 || (i!=5 && n<1e-8))
                throw new InvalidOperationException(i==5 ? "请输入有效角度。" : "请填写有效的正数尺寸和比例。");
            return n;
        }

        private void UpdateForm(int changed=-1)
        {
            if (busy) return;
            busy=true;
            try
            {
                preset.Enabled=custom.Checked;
                bool spacing = drawing.Checked && sample!=null;
                bool dimensions = custom.Checked || spacing && !sample.FromHatch;
                bool solid = library.Checked && libraryName=="SOLID" || spacing && sample.Solid;
                for (int i=0;i<6;i++)
                {
                    values[i].Enabled=i<2 ? dimensions : i<4 ? spacing : !solid;
                    if (picks[i]!=null) picks[i].Enabled=values[i].Enabled;
                }
                if (changed<0)
                {
                    if (drawing.Checked && sample!=null)
                    {
                        if (oldLength==null) { oldLength=values[0].Text; oldWidth=values[1].Text; }
                        values[0].Text=values[2].Text=Format(sample.Length);
                        values[1].Text=values[3].Text=Format(sample.Width);
                    }
                    else if (oldLength!=null)
                    {
                        values[0].Text=oldLength; values[1].Text=oldWidth;
                        oldLength=oldWidth=null;
                    }
                    string next=custom.Checked ? preset.Text : library.Checked ? libraryName : sample?.Name ?? "图面提取";
                    if (material.Text==suggested || string.IsNullOrWhiteSpace(material.Text)) material.Text=next;
                    suggested=next;
                }
                if (loft && spacing && dimensions)
                {
                    values[2].Text=values[0].Text; values[3].Text=values[1].Text;
                }
                if (custom.Checked)
                {
                    int ratio=PavingPattern.Ratio(preset.SelectedIndex);
                    if (ratio==0 && freeWidth!=null)
                    {
                        values[1].Text=freeWidth;
                        freeWidth=null;
                    }
                    if (ratio>0)
                    {
                        if (freeWidth==null) freeWidth=values[1].Text;
                        if (changed==1) values[0].Text=Format(Number(1)*ratio);
                        else values[1].Text=Format(Number(0)/ratio);
                    }
                    values[2].Text=values[0].Text; values[3].Text=values[1].Text;
                }
            }
            catch(InvalidOperationException) { /* A numeric field is being typed. */ }
            finally { busy=false; }
            RefreshPattern();
        }

        private void RefreshPattern()
        {
            Result=null;
            try
            {
                var item=new DrawingItem { Role=Drawing.PavingArea, Name=material.Text.Trim(), Pattern=suggested };
                if (item.Name.Length==0) item.Name=suggested;
                if (library.Checked) item.Pattern=libraryName;
                if (item.Name.Length>100) throw new InvalidOperationException("物料名称请控制在 100 字以内。");
                bool tile=drawing.Checked && sample?.StandardSegment==true;
                bool solid=library.Checked && libraryName=="SOLID" || tile && sample.Solid;
                item.PatternScale=solid ? 1 : Number(4);
                item.PatternAngle=solid ? 0 : (Number(5)%360+360)%360*Math.PI/180;
                preview.PreviewSpan=null;
                preview.TilePreset=-1;
                preview.TileSegments=null;
                preview.SingleTile=tile;
                string key=libraryName;
                if(tile)
                {
                    double length=Number(0),width=Number(1);
                    item.Specification=Format(length)+"×"+Format(width);
                    if(solid) item.Pattern=key="SOLID";
                    else
                    {
                        item.LoftTile=LoftTile.Pack(sample,length,width);
                        preview.TileSegments=sample.Segments;
                        preview.TileLength=preview.ColumnPitch=length;
                        preview.TileWidth=preview.RowPitch=width;
                        preview.PreviewSpan=Math.Max(length,width);
                        key=PreviewKey;
                        patterns[key]=new List<double[]>();
                    }
                }
                else if (!library.Checked)
                {
                    if (drawing.Checked && sample==null) throw new InvalidOperationException("点击提取按钮，选择已有填充或线条单元。");
                    double length=Number(0),width=Number(1);
                    var family=custom.Checked ? PavingPattern.Preset(preset.SelectedIndex,length,width)
                        : sample.Build(length,width,Number(2),Number(3));
                    if (custom.Checked)
                    {
                        preview.TilePreset=preset.SelectedIndex;
                        preview.TileLength=length;
                        preview.TileWidth=width;
                    }
                    else if (!sample.FromHatch)
                    {
                        preview.TileSegments=sample.Segments;
                        preview.TileLength=length;
                        preview.TileWidth=width;
                        preview.ColumnPitch=Number(2);
                        preview.RowPitch=Number(3);
                    }
                    item.PavingLines=family.ToArray();
                    patterns[PreviewKey]=family;
                    key=PreviewKey;
                    double span=custom.Checked ? Math.Max(length,width) : Math.Max(Number(2),Number(3));
                    if (family.Any(a => Math.Abs(a[4])<1e-10 || a.Length>11))
                        throw new InvalidOperationException("当前间距或图案线超出 CAD 图案支持范围。");
                    preview.PreviewSpan=span*4/Math.Max(.25,Math.Min(3,item.PatternScale));
                    item.Specification=Format(length)+"×"+Format(width);
                }
                else item.Specification=libraryName;
                if (drawing.Checked && sample.FromHatch) item.Specification=Format(Number(2))+"×"+Format(Number(3));
                if (!library.Checked && item.PatternScale!=1) item.Specification+=" × "+Format(item.PatternScale);
                var previous=materials.FirstOrDefault(m=>m.Name==item.Name && m.Specification==item.Specification);
                if (previous!=null) item.Code=previous.Code;
                preview.Plant=new GroundPlant { Pattern=key, Color=8, Scale=item.PatternScale*100, Angle=item.PatternAngle*180/Math.PI };
                Result=item;
                warning.Visible=false;
                preview.Invalidate();
            }
            catch(InvalidOperationException ex)
            {
                warning.Text=error=ex.Message;
                warning.Visible=true;
                warning.BringToFront();
            }
            place.Enabled=Result!=null;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { tips.Dispose(); options.Dispose(); }
            base.Dispose(disposing);
        }
    }
}
