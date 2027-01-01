using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;

namespace CadPlugins.LandscapeCad
{
    internal sealed class SettingsForm : Form
    {
        private readonly TableLayoutPanel content = new TableLayoutPanel { Dock = DockStyle.Fill, AutoScroll = true,
            ColumnCount = 4, Padding = new Padding(12) };
        private int row;
        private int pairHeight=34;

        internal SettingsForm(string title, Size size)
        {
            Text = title;
            ClientSize = size;
            MinimumSize = size;
            StartPosition = FormStartPosition.CenterParent;
            Font = new Font("Microsoft YaHei UI", 9f);
            content.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            content.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            content.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            content.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            var footer = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 45, Padding = new Padding(8,5,8,4),
                FlowDirection = FlowDirection.RightToLeft };
            var cancel = new Button { Text = "取消", AutoSize = true, DialogResult = DialogResult.Cancel };
            var save = new Button { Text = "确定", AutoSize = true };
            footer.Controls.Add(cancel);
            footer.Controls.Add(save);
            Controls.Add(content);
            Controls.Add(footer);
            AcceptButton = save;
            CancelButton = cancel;
        }

        internal void Pair(string first, Control left, string second, Control right)
        {
            content.RowStyles.Add(new RowStyle(SizeType.Absolute, pairHeight));
            content.Controls.Add(Caption(first), 0, row);
            content.Controls.Add(left, 1, row);
            content.Controls.Add(Caption(second), 2, row);
            content.Controls.Add(right, 3, row++);
            left.Dock = right.Dock = DockStyle.Fill;
        }

        internal void Wide(Control control, int height)
        {
            content.RowStyles.Add(new RowStyle(height == 0 ? SizeType.Percent : SizeType.Absolute, height == 0 ? 100 : height));
            content.Controls.Add(control, 0, row++);
            content.SetColumnSpan(control, 4);
            control.Dock = DockStyle.Fill;
        }

        internal void OnSave(Action save)
        {
            ((Button)AcceptButton).Click += (s,e) =>
            {
                try { save(); DialogResult = DialogResult.OK; }
                catch (System.Exception error)
                { MessageBox.Show(this, error.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Information); }
            };
        }

        private static Label Caption(string text) => new Label { Text = text, AutoSize = true, Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft, Margin = new Padding(3,0,8,5) };

        internal static NumericUpDown Number(double value, int places, decimal min, decimal max) =>
            new NumericUpDown { Minimum = min, Maximum = max, DecimalPlaces = places,
                Value = (decimal)Math.Min((double)max, Math.Max((double)min, value)) };

        internal static Color IndexColor(short index)
        {
            if (index == 7) return Color.White;
            using (var c = Autodesk.AutoCAD.Colors.Color.FromColorIndex(Autodesk.AutoCAD.Colors.ColorMethod.ByAci,index))
                return c.ColorValue;
        }

        private static Button ColorButton(string name, short index, Action<short> change)
        {
            var button = new Button { Name=name, FlatStyle=FlatStyle.Flat, Size=new Size(20,20),
                Cursor=Cursors.Hand, UseVisualStyleBackColor=false, Anchor=AnchorStyles.Left,
                Margin=new Padding(0,0,10,0), AutoSize=false };
            button.FlatAppearance.BorderSize=0;
            var tip=new ToolTip();
            void Update()
            {
                var color=IndexColor(index);
                button.BackColor=button.FlatAppearance.MouseOverBackColor=button.FlatAppearance.MouseDownBackColor=color;
                button.AccessibleName="选择颜色，当前 ACI "+index;
                tip.SetToolTip(button,"ACI "+index+"  ·  点击更改颜色");
            }
            Update();
            button.Disposed+=(s,e)=>tip.Dispose();
            button.Click += (s,e) =>
            {
                var dialog = new Autodesk.AutoCAD.Windows.ColorDialog { IncludeByBlockByLayer = false,
                    Color = Autodesk.AutoCAD.Colors.Color.FromColorIndex(Autodesk.AutoCAD.Colors.ColorMethod.ByAci,index) };
                dialog.SetDialogTabs(Autodesk.AutoCAD.Windows.ColorDialog.ColorTabs.ACITab);
                if (dialog.ShowDialog() != DialogResult.OK) return;
                index = dialog.Color.ColorIndex;
                Update();
                change(index);
            };
            return button;
        }

        private static void DrawDash(Graphics g,Color color,int style,double scale,float x,float y,float end)
        {
            using (var pen=new Pen(color,1.5f))
            {
                pen.DashPattern=PavingModule.DashPattern(style,scale).Select(d=>(float)Math.Abs(d*10)).ToArray();
                g.DrawLine(pen,x,y,end,y);
            }
        }

        private static ComboBox EdgeStyles(int current)
        {
            var box=LegendManager.Choice("标准虚线","短虚线","长虚线","点划线");
            box.Name="PavingEdgeStyle";
            box.DrawMode=DrawMode.OwnerDrawFixed;
            box.ItemHeight=19;
            box.DrawItem+=(s,e)=>
            {
                if(e.Index<0) return;
                e.DrawBackground();
                var rect=e.Bounds;
                var text=(string)box.Items[e.Index];
                TextRenderer.DrawText(e.Graphics,text,e.Font,new Rectangle(rect.X+3,rect.Y,rect.Width-3,rect.Height),
                    e.ForeColor,TextFormatFlags.Left|TextFormatFlags.VerticalCenter|TextFormatFlags.NoPadding);
                int sample=rect.Left+TextRenderer.MeasureText(e.Graphics,"标准虚线",e.Font).Width+7;
                if(sample<rect.Right-6)
                    DrawDash(e.Graphics,e.ForeColor,e.Index,1,sample,rect.Top+rect.Height/2,rect.Right-5);
            };
            box.SelectedIndex=Math.Max(0,Math.Min(3,current));
            return box;
        }

        private ComboBox labelStyles, tableStyles, indexStyles;
        private Label styleSummary;
        private string automaticStyle;
        private Dictionary<string, string> styleFonts;

        internal void LoadTextStyles(ProjectSettings settings, string automatic, Dictionary<string, string> fonts)
        {
            var labelName = labelStyles.Items.Count == 0 ? settings.TextStyleName : labelStyles.SelectedIndex > 0 ? labelStyles.Text : null;
            var tableName = tableStyles.Items.Count == 0 ? settings.TableTextStyleName : tableStyles.SelectedIndex > 0 ? tableStyles.Text : null;
            var indexName = indexStyles.Items.Count == 0 ? settings.IndexTextStyleName : indexStyles.SelectedIndex > 0 ? indexStyles.Text : null;
            automaticStyle = automatic;
            styleFonts = fonts;
            var names = fonts.Keys.OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase).ToArray();
            void Populate(ComboBox box, string first, string selected)
            {
                box.BeginUpdate();
                box.Items.Clear();
                box.Items.Add(first);
                box.Items.AddRange(names);
                box.SelectedIndex = 1 + Array.FindIndex(names, name => string.Equals(name, selected, StringComparison.OrdinalIgnoreCase));
                box.DropDownWidth = Math.Min(500, Math.Max(200, box.Items.Cast<string>().Max(n => TextRenderer.MeasureText(n, box.Font).Width) + 30));
                box.EndUpdate();
            }
            Populate(labelStyles, "自动", labelName);
            Populate(tableStyles, "跟随标注", tableName);
            Populate(indexStyles, "自动（优先天正）", indexName);
            UpdateStyleSummary();
        }

        private void UpdateStyleSummary()
        {
            if (labelStyles.SelectedIndex < 0 || tableStyles.SelectedIndex < 0) return;
            string Describe(string name) => styleFonts.TryGetValue(name, out var font) && !string.IsNullOrWhiteSpace(font)
                ? name + " (" + font + ")" : name;
            var label = labelStyles.SelectedIndex == 0 ? automaticStyle : labelStyles.Text;
            styleSummary.Text = tableStyles.SelectedIndex == 0
                ? "标注与表格   " + Describe(label)
                : "标注   " + Describe(label) + "      表格   " + Describe(tableStyles.Text);
        }

        internal static SettingsForm Drawing(ProjectSettings settings, int precision, Action<double,int> save)
        {
            var form = new SettingsForm("绘图设置", new Size(648, 728)) { pairHeight=32 };
            form.MinimumSize=new Size(648,510);
            form.Height=Math.Min(form.Height, Screen.FromPoint(Cursor.Position).WorkingArea.Height-12);
            var scale = Number(settings.ActiveScale, 2, 0.01m, 10000000m);
            var units = new ComboBox { DropDownStyle = ComboBoxStyle.DropDown };
            units.Items.AddRange(new object[] { "MM", "CM", "M", "IN", "FT" });
            var unitsByName = new Dictionary<string,double>(StringComparer.OrdinalIgnoreCase)
                { ["MM"] = 1, ["CM"] = 10, ["M"] = 1000, ["IN"] = 25.4, ["FT"] = 304.8 };
            units.Text = unitsByName.FirstOrDefault(pair => pair.Value == settings.MillimetersPerUnit).Key ??
                (settings.MillimetersPerUnit > 0 ? settings.MillimetersPerUnit.ToString("G") : "MM");
            var labelHeight = Number(settings.PaperTextHeight, 2, 0.01m, 1000);
            var tableHeight = Number(settings.PaperTableHeight > 0 ? settings.PaperTableHeight : settings.PaperTextHeight, 2, 0.01m, 1000);
            var style = LegendManager.Choice();
            style.Name = "LabelTextStyle";
            var tableStyle = LegendManager.Choice();
            tableStyle.Name = "TableTextStyle";
            form.labelStyles = style;
            form.tableStyles = tableStyle;
            form.indexStyles=LegendManager.Choice();
            form.indexStyles.Name="IndexTextStyle";
            var sheetRatio=Number(settings.IndexSheetRatio>0?settings.IndexSheetRatio*100:50,0,10,100);
            sheetRatio.Name="IndexSheetRatio";
            sheetRatio.Increment=5;
            var scaleHeight=Number(settings.IndexScaleHeight>0?settings.IndexScaleHeight:3.5,2,.01m,1000);
            scaleHeight.Name="IndexScaleHeight";
            var overflow=new CheckBox{Name="IndexSheetOverflow",Text="允许超出索引圈",
                Checked=settings.IndexSheetOverflow,AutoSize=true};
            var align = new CheckBox { Text = "标注自动对齐", Checked = settings.AlignLabels, AutoSize = true };
            var angle = new CheckBox { Text = "角度锁定", Checked = settings.LockLabelAngle, AutoSize = true };
            var byLayer = new CheckBox { Text = "文字颜色随层", Checked = settings.TextColorByLayer, AutoSize = true };
            var mask = new CheckBox { Text = "文字遮挡", Checked = settings.TextMask, AutoSize = true };
            var showTrees = new CheckBox { Text = "乔木显示单位", Checked = settings.ShowTreeLabelUnits, AutoSize = true };
            var showGround = new CheckBox { Text = "地被显示单位", Checked = settings.ShowGroundCoverLabelUnits, AutoSize = true };
            var arrows = LegendManager.Choice(LabelArrows.Choices.Select(choice => choice.Text).ToArray());
            arrows.SelectedItem = LabelArrows.Choices.FirstOrDefault(choice => choice.Style == settings.ArrowStyle).Text ?? "点";
            var groundDigits = Number(settings.GroundAreaPrecision, 0, 0, 6);
            var width = Number(settings.ReminderWidth, 0, 1, 32);
            var opacity = Number(settings.ReminderOpacity, 0, 0, 100);
            var pathColor = settings.LabelPathColor;
            var markerColor = settings.ReminderColor;
            var preview = new Panel { BackColor = Color.FromArgb(30,40,52), Margin = new Padding(3,7,3,1) };
            var chooseColor = ColorButton("LabelPathColor", pathColor, n => { pathColor = n; preview.Invalidate(); });
            var marker = ColorButton("ReminderColor", markerColor, n => { markerColor = n; preview.Invalidate(); });
            var edgeColor=settings.PavingEdgeColor;
            var edge=ColorButton("PavingEdgeColor",edgeColor,n=>{edgeColor=n;preview.Invalidate();});
            var dash=EdgeStyles(settings.PavingEdgeStyle);
            var dashScale=Number(settings.PavingEdgeScale>0 ? settings.PavingEdgeScale : 1,2,.01m,100m);
            dashScale.Name="PavingEdgeScale";
            dashScale.Increment=.1m;
            dashScale.ValueChanged+=(s,e)=>preview.Invalidate();
            dash.SelectedIndexChanged+=(s,e)=>preview.Invalidate();
            var accent = Color.FromArgb(15, 107, 103);
            form.BackColor = Color.FromArgb(245,245,245);
            form.ForeColor = Color.FromArgb(38, 53, 66);
            form.MaximizeBox = false;
            form.MinimizeBox = false;
            form.ShowInTaskbar = false;
            form.FormBorderStyle = FormBorderStyle.FixedDialog;
            // Keep the two columns symmetrical. The gutter belongs to the second
            // caption so section headers and the preview span the entire width.
            const int gutter = 42, captionWidth = 112;
            form.content.Padding = new Padding(22, 6, 22, 4);
            form.content.ColumnStyles[0] = new ColumnStyle(SizeType.Absolute, captionWidth);
            form.content.ColumnStyles[2] = new ColumnStyle(SizeType.Absolute, captionWidth + gutter);
            var saveButton = (Button)form.AcceptButton;
            var footer = (FlowLayoutPanel)saveButton.Parent;
            footer.Height = 52;
            footer.Padding = new Padding(3,6,19,6);
            foreach (Button button in footer.Controls)
            {
                button.AutoSize = false;
                button.Size = new Size(88,30);
                button.FlatStyle = FlatStyle.Flat;
                button.FlatAppearance.BorderColor = button == saveButton ? accent : Color.FromArgb(196,206,212);
                button.BackColor = button == saveButton ? accent : Color.White;
                button.ForeColor = button == saveButton ? Color.White : form.ForeColor;
            }
            var muted = Color.FromArgb(91,106,118);
            void Section(string title, string info = "")
            {
                var heading = new Panel { Margin = new Padding(0,5,0,3) };
                var label = new Label { Text=title, AutoSize=true, ForeColor=accent, Dock=DockStyle.Left,
                    Padding=new Padding(0,4,9,0), Font=new Font(form.Font, FontStyle.Bold) };
                var note = new Label { Text=info, AutoSize=true, ForeColor=muted, Dock=DockStyle.Right,
                    Padding=new Padding(8,4,0,0), Visible=info.Length>0 };
                heading.Controls.Add(label);
                heading.Controls.Add(note);
                heading.Paint += (s,e) =>
                {
                    int mid=heading.Height/2;
                    using(var pen=new Pen(Color.FromArgb(207,216,220)))
                        e.Graphics.DrawLine(pen,label.Right,mid,note.Visible ? note.Left : heading.Width,mid);
                };
                form.Wide(heading,32);
            }
            void Fields(string first, Control left, string second, Control right)
            {
                form.Pair(first,left,second,right);
                var rightCaption=form.content.GetControlFromPosition(2,form.row-1);
                rightCaption.Margin=new Padding(gutter+3,0,6,0);
                form.content.GetControlFromPosition(0,form.row-1).Margin=new Padding(3,0,6,0);
                foreach(Control field in new[]{left,right})
                {
                    field.Dock=DockStyle.None;
                    field.Anchor=AnchorStyles.Left|AnchorStyles.Right;
                    field.Margin=new Padding(3,0,3,0);
                    field.AccessibleName=field==left ? first : second;
                }
            }
            Section("图纸设置", settings.TangentScale.HasValue ? "比例来源   天正当前图纸" : "比例来源   本图独立设置");
            Fields("出图比例   1 ∶", scale, "绘图单位", units);

            Section("文字样式");
            Fields("标注字高 (mm)", labelHeight, "表格字高 (mm)", tableHeight);
            Fields("标注文字样式", style, "表格文字样式", tableStyle);
            var details = new Panel { Margin = new Padding(3,3,3,2) };
            form.styleSummary = new Label { Dock = DockStyle.Fill, AutoEllipsis = true,
                TextAlign = ContentAlignment.MiddleLeft, ForeColor = muted };
            var manage = new Button { Name = "ManageTextStyles", Text = "管理文字样式…", ForeColor = accent,
                BackColor = Color.White, FlatStyle = FlatStyle.Flat, Dock = DockStyle.Right, Width = 124,
                DialogResult = DialogResult.Retry };
            manage.FlatAppearance.BorderColor = Color.FromArgb(185,206,207);
            details.Controls.Add(form.styleSummary);
            details.Controls.Add(manage);
            form.Wide(details, 32);
            style.SelectedIndexChanged += (s,e) => form.UpdateStyleSummary();
            tableStyle.SelectedIndexChanged += (s,e) => form.UpdateStyleSummary();

            Section("索引符号", "图号字高按圈内上方编号字高计算");
            Fields("索引文字样式",form.indexStyles,"比例字高 (mm)",scaleHeight);
            Fields("图号字高比例 (%)",sheetRatio,"图号范围",overflow);

            Section("标注与精度", "长度保留 1 位小数");
            var digits=Number(precision,0,0,6);
            digits.Name="Precision";
            var sample=new Label{AutoSize=true,ForeColor=accent,TextAlign=ContentAlignment.MiddleLeft};
            void Example() => sample.Text=12.3456789.ToString("F"+(int)digits.Value)+" m²";
            Example();
            digits.ValueChanged+=(s,e)=>Example();
            Fields("标注箭头", arrows, "通用面积示例", sample);
            Fields("通用面积小数位", digits, "地被面积小数位", groundDigits);
            var flags = new FlowLayoutPanel { Margin = new Padding(3,3,3,1) };
            foreach (var check in new[] { align, showTrees, byLayer, angle, showGround, mask })
            {
                check.AutoSize = false;
                check.Height = 24;
                check.Margin = Padding.Empty;
                flags.Controls.Add(check);
            }
            flags.SizeChanged += (s,e) =>
            {
                foreach (Control check in flags.Controls) check.Width = flags.ClientSize.Width/3;
            };
            form.Wide(flags,56);

            Section("线条与颜色");
            var chips=new TableLayoutPanel { ColumnCount=3, RowCount=1, Margin=new Padding(3,0,3,2) };
            chips.RowStyles.Add(new RowStyle(SizeType.Percent,100));
            void Swatch(int column, string caption, Button chip)
            {
                chips.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100f/3));
                var pair=new FlowLayoutPanel { Anchor=AnchorStyles.Left, Margin=Padding.Empty, WrapContents=false,
                    AutoSize=true, AutoSizeMode=AutoSizeMode.GrowAndShrink };
                var label=new Label { Text=caption, AutoSize=true, Anchor=AnchorStyles.Left,
                    Cursor=Cursors.Hand, Margin=new Padding(0,0,6,0) };
                label.Click+=(s,e)=>chip.PerformClick();
                chip.Margin=Padding.Empty;
                pair.Controls.Add(label);
                pair.Controls.Add(chip);
                chips.Controls.Add(pair,column,0);
            }
            Swatch(0,"苗木连线颜色",chooseColor);
            Swatch(1,"提醒框颜色",marker);
            Swatch(2,"铺装边界颜色",edge);
            form.Wide(chips,34);
            Fields("提醒框粗细 (px)",width,"铺装边界线型",dash);
            Fields("不透明度 (%)",opacity,"线型比例",dashScale);
            form.Wide(preview,92);
            preview.Paint += (s,e) =>
            {
                var g = e.Graphics;
                g.SmoothingMode = global::System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                g.ScaleTransform(preview.Width / 552f, preview.Height / 96f);
                using (var grid = new Pen(Color.FromArgb(39,51,64)))
                using (var line = new Pen(Color.FromArgb(240,70,68),1.45f))
                using (var path = new Pen(IndexColor(pathColor),1.5f))
                using (var ring = new Pen(Color.FromArgb((int)(opacity.Value*255/100),IndexColor(markerColor)),(float)width.Value))
                using (var ink = new SolidBrush(byLayer.Checked ? Color.LightSteelBlue : Color.White))
                using (var label = new Font("Microsoft YaHei UI",14,FontStyle.Regular,GraphicsUnit.Pixel))
                {
                    for(int x=0;x<552;x+=20) g.DrawLine(grid,x,0,x,96);
                    for(int y=0;y<96;y+=20) g.DrawLine(grid,0,y,552,y);
                    g.DrawEllipse(ring,457,20,56,56);
                    DrawDash(g,IndexColor(edgeColor),dash.SelectedIndex,(double)dashScale.Value,112,77,409);
                    g.DrawLines(path,new[]{new Point(21,59), new Point(46,40), new Point(72,65)});
                    foreach(var p in new[]{new Point(21,59),new Point(46,40),new Point(72,65)})
                        g.DrawEllipse(path,p.X-7,p.Y-7,14,14);
                    void DrawLabel(int x, int right, string text)
                    {
                        g.DrawLines(line,new[]{new Point(x,65),new Point(x+31,37),new Point(right,37)});
                        switch (LabelArrows.Choices[arrows.SelectedIndex].Style)
                        {
                            case LabelArrow.Dot: g.FillEllipse(Brushes.IndianRed,x-3,62,6,6); break;
                            case LabelArrow.Arrow: g.FillPolygon(Brushes.IndianRed,new[]{new Point(x,65),new Point(x+6,55),new Point(x+11,61)}); break;
                            case LabelArrow.Cross: g.DrawLine(line,x-5,65,x+5,65);g.DrawLine(line,x,60,x,70);break;
                            case LabelArrow.Tick: g.DrawLine(line,x-4,60,x+4,70);break;
                        }
                        g.DrawString(text,label,ink,right-g.MeasureString(text,label).Width,14);
                    }
                    DrawLabel(72,190,"香樟 1"+(showTrees.Checked ? " 株" : ""));
                    DrawLabel(231,410,"吉祥草 "+3.4.ToString("F"+(int)groundDigits.Value)+(showGround.Checked ? " m²" : ""));
                }
            };
            foreach (var check in new[]{ byLayer, showTrees, showGround }) check.CheckedChanged += (s,e)=>preview.Invalidate();
            foreach (var n in new[]{ groundDigits, opacity, width }) n.ValueChanged += (s,e)=>preview.Invalidate();
            arrows.SelectedIndexChanged += (s,e)=>preview.Invalidate();
            form.OnSave(() =>
            {
                if (!unitsByName.TryGetValue(units.Text.Trim(), out var mm) &&
                    (!double.TryParse(units.Text.Trim(), NumberStyles.Float, CultureInfo.CurrentCulture, out mm) ||
                     !(mm > 0) || double.IsInfinity(mm)))
                    throw new InvalidOperationException("请选择单位，或输入每绘图单位的毫米数。");
                settings.MillimetersPerUnit = mm;
                settings.PaperTextHeight = (double)labelHeight.Value;
                settings.PaperTableHeight = (double)tableHeight.Value;
                settings.TextStyleName = style.SelectedIndex > 0 ? style.Text : null;
                settings.TableTextStyleName = tableStyle.SelectedIndex > 0 ? tableStyle.Text : null;
                settings.IndexTextStyleName = form.indexStyles.SelectedIndex>0?form.indexStyles.Text:null;
                settings.IndexSheetRatio = (double)sheetRatio.Value/100;
                settings.IndexScaleHeight = (double)scaleHeight.Value;
                settings.IndexSheetOverflow = overflow.Checked;
                settings.AlignLabels = align.Checked;
                settings.LockLabelAngle = angle.Checked;
                settings.TextColorByLayer = byLayer.Checked;
                settings.TextMask = mask.Checked;
                settings.ShowTreeLabelUnits = showTrees.Checked;
                settings.ShowGroundCoverLabelUnits = showGround.Checked;
                settings.ArrowStyle = LabelArrows.Choices[arrows.SelectedIndex].Style;
                settings.GroundAreaPrecision = (int)groundDigits.Value;
                settings.PavingEdgeStyle=dash.SelectedIndex;
                settings.PavingEdgeScale=(double)dashScale.Value;
                settings.PavingEdgeColor=edgeColor;
                settings.ReminderColor = markerColor;
                settings.ReminderWidth = (int)width.Value;
                settings.ReminderOpacity = (int)opacity.Value;
                settings.LabelPathColor = pathColor;
                save((double)scale.Value,(int)digits.Value);
            });
            return form;
        }

        internal static SystemSettingsForm System(UserPreferences settings, Action<UserPreferences> save) =>
            new SystemSettingsForm(settings,save);
    }
}
