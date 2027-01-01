using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;

namespace CadPlugins.LandscapeCad
{
    internal sealed class SettingsForm : SettingsWindow
    {
        private SettingsForm():base("绘图设置",2,ProjectIcon.DrawingSettings)
        {
            ClientSize=new Size(886,576);
            MinimumSize=new Size(822,602);
        }

        protected override void PageChanged()
        {
            hint.Text=active==1?"图号字高以圈内编号为基准，长度保留 1 位小数。":"字高以纸面毫米为单位，样式修复会单独应用到当前图纸。";
        }

        private sealed class DrawingPreview : Panel
        {
            internal DrawingPreview(){DoubleBuffered=true;ResizeRedraw=true;}
        }

        private Control Section(string text,string info="")
        {
            var bar=LayoutFor(new[]{0,-1},0);
            var label=Heading(text);label.ForeColor=Teal;
            bar.Controls.Add(label);
            if(info.Length!=0)bar.Controls.Add(Caption(info,Muted));
            return bar;
        }

        private static TableLayoutPanel Fields(string first,Control left,string second,Control right)
        {
            var row=LayoutFor(new[]{116,0,26,116,0},0);
            row.ColumnStyles[1].Width=row.ColumnStyles[4].Width=50;
            void Place(int col,string caption,Control value)
            {
                row.Controls.Add(Caption(caption,Ink),col,0);
                value.Anchor=AnchorStyles.Left|AnchorStyles.Right;
                value.Margin=new Padding(3,0,3,0);
                value.AccessibleName=caption;
                row.Controls.Add(value,col+1,0);
            }
            Place(0,first,left);Place(3,second,right);
            return row;
        }

        private static Control Options(params Control[] controls)
        {
            var row=LayoutFor(controls.Length==2?new[]{0,26,0}:controls.Select(c=>0).ToArray(),0);
            for(int i=0;i<controls.Length;i++)
            {
                var control=controls[i];
                control.Anchor=AnchorStyles.Left;
                row.Controls.Add(control,controls.Length==2?i*2:i,0);
            }
            return row;
        }

        private static Control Swatch(Button chip)
        {
            var pair=LayoutFor(new[]{-1,0},0);
            pair.Controls.Add(chip);
            var code=Caption(chip.AccessibleDescription,Muted);
            code.Cursor=Cursors.Hand;
            code.Click+=(s,e)=>chip.PerformClick();
            chip.Click+=(s,e)=>code.Text=chip.AccessibleDescription;
            pair.Controls.Add(code);
            return pair;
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
                button.AccessibleDescription="ACI "+index;
                button.BackColor=button.FlatAppearance.MouseOverBackColor=button.FlatAppearance.MouseDownBackColor=color;
                button.AccessibleName="选择颜色，当前 ACI "+index;
                tip.SetToolTip(button,"ACI "+index+"  ·  点击更改颜色");
            }
            Update();
            // ACI 7 switches between black and white with the drawing background.
            button.Paint+=(s,e)=>{
                if(index==7)e.Graphics.FillPolygon(Brushes.Black,new[]{new Point(0,0),new Point(0,button.Height),new Point(button.Width,button.Height)});
            };
            button.Disposed+=(s,e)=>tip.Dispose();
            button.Click += (s,e) =>
            {
                var dialog = new Autodesk.AutoCAD.Windows.ColorDialog { IncludeByBlockByLayer = false,
                    Color = Autodesk.AutoCAD.Colors.Color.FromColorIndex(Autodesk.AutoCAD.Colors.ColorMethod.ByAci,index) };
                dialog.SetDialogTabs(Autodesk.AutoCAD.Windows.ColorDialog.ColorTabs.ACITab);
                if (dialog.ShowDialog() != DialogResult.OK) return;
                index = dialog.Color.ColorIndex;
                Update();
                button.Invalidate();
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
        private readonly Label labelSummary=new Label(),tableSummary=new Label(),indexSummary=new Label();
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
            labelSummary.Text=Describe(label);
            tableSummary.Text=Describe(tableStyles.SelectedIndex==0?label:tableStyles.Text);
            indexSummary.Text=Describe(indexStyles.SelectedIndex<=0?TangentTextStyles.Label:indexStyles.Text);
        }

        internal static SettingsForm Drawing(ProjectSettings settings, int precision, Action<double,int> save)
        {
            var form = new SettingsForm();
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
            var preview = new DrawingPreview { BackColor = Color.FromArgb(30,40,52), Margin = new Padding(3,7,3,1) };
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
            var paper=LayoutFor(new[]{0},48,41,41,54,41,41,41,64,0);
            scale.Name="PlotScale";units.Name="DrawingUnits";
            labelHeight.Name="LabelHeight";tableHeight.Name="TableHeight";
            paper.Controls.Add(form.Section("出图比例与字高",settings.TangentScale.HasValue?"比例来源   天正当前图纸":"比例来源   本图独立设置"));
            paper.Controls.Add(Fields("出图比例   1 ∶",scale,"绘图单位",units));
            paper.Controls.Add(Fields("标注字高 (mm)",labelHeight,"表格字高 (mm)",tableHeight));
            paper.Controls.Add(form.Section("文字样式","当前样式与字体"));
            void StyleRow(string name,ComboBox choice,Label summary)
            {
                var row=LayoutFor(new[]{116,0,26,0,116},0);
                row.Controls.Add(Caption(name,Ink));
                choice.Anchor=AnchorStyles.Left|AnchorStyles.Right;
                choice.AccessibleName=name;
                row.Controls.Add(choice);
                summary.ForeColor=Muted;summary.UseMnemonic=false;
                summary.Dock=DockStyle.Fill;summary.TextAlign=ContentAlignment.MiddleLeft;
                summary.AutoEllipsis=true;summary.Margin=new Padding(3,0,3,0);
                row.Controls.Add(summary,3,0);row.SetColumnSpan(summary,2);
                choice.SelectedIndexChanged+=(s,e)=>form.UpdateStyleSummary();
                paper.Controls.Add(row);
            }
            StyleRow("标注文字",style,form.labelSummary);
            StyleRow("表格文字",tableStyle,form.tableSummary);
            StyleRow("索引文字",form.indexStyles,form.indexSummary);
            var actions=LayoutFor(new[]{116,-1,-1,0},0);
            var manage=ActionButton("管理文字样式…",124);
            manage.Name="ManageTextStyles";manage.DialogResult=DialogResult.Retry;
            var repair=ActionButton("文字样式修复…",124);
            repair.Name="RepairTextStyles";repair.DialogResult=DialogResult.Yes;
            actions.Controls.Add(manage,1,0);actions.Controls.Add(repair,2,0);
            paper.Controls.Add(actions);
            form.AddPage(0,ProjectIcon.Paper,"图纸与文字",paper);

            // Use the same column tracks for every label, editor and colour sample.
            var labels=LayoutFor(new[]{116,0,28,116,0},34,30,30,30,30,30,30,36,30,30,30,0);
            void Place(Control control,int column,int row,int span=1)
            {
                labels.Controls.Add(control,column,row);
                if(span>1)labels.SetColumnSpan(control,span);
            }
            void Field(int col,int row,string name,Control editor)
            {
                var caption=Caption(name,Ink);
                Place(caption,col,row);
                if(editor is Button chip)
                {
                    caption.Cursor=Cursors.Hand;
                    caption.Click+=(s,e)=>chip.PerformClick();
                    editor=Swatch(chip);
                }
                else editor.AccessibleName=name;
                if(editor.Dock!=DockStyle.Fill)editor.Anchor=AnchorStyles.Left|AnchorStyles.Right;
                editor.Margin=new Padding(3,0,3,0);
                Place(editor,col+1,row);
            }
            var digits=Number(precision,0,0,6);
            digits.Name="Precision";groundDigits.Name="GroundPrecision";
            width.Name="ReminderWidth";opacity.Name="ReminderOpacity";arrows.Name="LabelArrow";
            var sample=Caption("",Muted);
            void Example()=>sample.Text="面积示例   "+12.3456789.ToString("F"+(int)digits.Value)+" m²";
            Example();digits.ValueChanged+=(s,e)=>Example();
            Place(form.Section("标注与精度"),0,0,2);
            Field(0,1,"标注箭头",arrows);
            Field(0,2,"通用面积小数位",digits);
            Field(0,3,"地被面积小数位",groundDigits);
            Place(Options(showTrees,showGround),0,4,2);
            Place(Options(align,angle),0,5,2);
            Place(Options(byLayer,mask),0,6,2);
            Place(form.Section("索引符号"),0,7,2);
            Field(0,8,"图号字高比例 (%)",sheetRatio);
            Field(0,9,"比例字高 (mm)",scaleHeight);
            overflow.Text="允许图纸编号超出索引圈";
            Place(Options(overflow),0,10,2);

            Place(form.Section("苗木连线"),3,0,2);
            Field(3,1,"连线颜色",chooseColor);
            var reminder=form.Section("提醒框");
            reminder.Margin=new Padding(0,8,0,0);
            Place(reminder,3,2,2);
            Field(3,3,"提醒框颜色",marker);
            Field(3,4,"描边粗细 (px)",width);
            Field(3,5,"不透明度 (%)",opacity);
            Place(form.Section("铺装边界"),3,7,2);
            Field(3,8,"边界颜色",edge);
            Field(3,9,"边界线型",dash);
            Field(3,10,"线型比例",dashScale);
            preview.Dock=DockStyle.Fill;
            preview.Name="DrawingPreview";preview.Margin=new Padding(3,8,3,0);
            Place(preview,0,11,5);
            form.AddPage(1,ProjectIcon.Labels,"标注与线型",labels,sample);
            form.Ready();
            preview.Paint += (s,e) =>
            {
                var g = e.Graphics;
                g.SmoothingMode = global::System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                float zoom=Math.Min(preview.Width / 650f,preview.Height / 96f);
                g.TranslateTransform((preview.Width-650*zoom)/2,(preview.Height-96*zoom)/2);
                g.ScaleTransform(zoom,zoom);
                using (var grid = new Pen(Color.FromArgb(39,51,64)))
                using (var line = new Pen(Color.FromArgb(240,70,68),1.45f))
                using (var path = new Pen(IndexColor(pathColor),1.5f))
                using (var ring = new Pen(Color.FromArgb((int)(opacity.Value*255/100),IndexColor(markerColor)),(float)width.Value))
                using (var ink = new SolidBrush(byLayer.Checked ? Color.LightSteelBlue : Color.White))
                using (var label = new Font("Microsoft YaHei UI",14,FontStyle.Regular,GraphicsUnit.Pixel))
                {
                    var bounds=g.VisibleClipBounds;
                    for(int x=20*(int)(bounds.Left/20);x<bounds.Right;x+=20) g.DrawLine(grid,x,bounds.Top,x,bounds.Bottom);
                    for(int y=20*(int)(bounds.Top/20);y<bounds.Bottom;y+=20) g.DrawLine(grid,bounds.Left,y,bounds.Right,y);
                    g.DrawEllipse(ring,444,20,56,56);
                    // Match the detail symbol's paper proportions. Limit extreme heights to this sample.
                    using(var outline=new Pen(Color.LimeGreen,2))
                    using(var center=new StringFormat{Alignment=StringAlignment.Center,LineAlignment=StringAlignment.Center})
                    {
                        g.DrawEllipse(outline,539,13,68,68);
                        g.DrawLine(outline,539,47,607,47);
                        void IndexText(string text,float x,float y,float size,float maxWidth)
                        {
                            using(var font=new Font(label.FontFamily,Math.Max(1,size),GraphicsUnit.Pixel))
                            {
                                var state=g.Save();
                                g.TranslateTransform(x,y);
                                float fit=Math.Min(1,maxWidth/g.MeasureString(text,font).Width);
                                g.ScaleTransform(fit,fit);
                                g.DrawString(text,font,ink,0,0,center);
                                g.Restore(state);
                            }
                        }
                        IndexText("1",573,30,22,48);
                        IndexText("LP-2.1",573,61,22*(float)sheetRatio.Value/100,overflow.Checked?102:54);
                        IndexText("1:50",621,81,(float)scaleHeight.Value*4,50);
                    }
                    DrawDash(g,IndexColor(edgeColor),dash.SelectedIndex,(double)dashScale.Value,112,77,409);
                    g.DrawLines(path,new[]{new Point(21,59), new Point(46,40), new Point(72,65)});
                    foreach(var p in new[]{new Point(21,59),new Point(46,40),new Point(72,65)})
                        g.DrawEllipse(path,p.X-7,p.Y-7,14,14);
                    void DrawLabel(int x, int right, string text)
                    {
                        int y=align.Checked || x==72 ? 37 : 46;
                        int elbow=x+(angle.Checked?65-y:38);
                        g.DrawLines(line,new[]{new Point(x,65),new Point(elbow,y),new Point(right,y)});
                        switch (LabelArrows.Choices[arrows.SelectedIndex].Style)
                        {
                            case LabelArrow.Dot: g.FillEllipse(Brushes.IndianRed,x-3,62,6,6); break;
                            case LabelArrow.Arrow: g.FillPolygon(Brushes.IndianRed,new[]{new Point(x,65),new Point(x+6,55),new Point(x+11,61)}); break;
                            case LabelArrow.Cross: g.DrawLine(line,x-5,65,x+5,65);g.DrawLine(line,x,60,x,70);break;
                            case LabelArrow.Tick: g.DrawLine(line,x-4,60,x+4,70);break;
                        }
                        var box=g.MeasureString(text,label);
                        if(mask.Checked)using(var background=new SolidBrush(preview.BackColor))
                            g.FillRectangle(background,right-box.Width,y-23,box.Width,box.Height);
                        g.DrawString(text,label,ink,right-box.Width,y-23);
                    }
                    DrawLabel(72,190,"香樟 1"+(showTrees.Checked ? " 株" : ""));
                    DrawLabel(231,410,"吉祥草 "+3.4.ToString("F"+(int)groundDigits.Value)+(showGround.Checked ? " m²" : ""));
                }
            };
            foreach (var check in new[]{ align, angle, byLayer, showTrees, showGround, mask, overflow }) check.CheckedChanged += (s,e)=>preview.Invalidate();
            foreach (var n in new[]{ groundDigits, opacity, width, sheetRatio, scaleHeight }) n.ValueChanged += (s,e)=>preview.Invalidate();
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
