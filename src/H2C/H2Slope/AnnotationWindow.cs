using System;
using System.Drawing;
using System.Globalization;
using System.Windows.Forms;
using SymbolUtilityServices = Autodesk.AutoCAD.DatabaseServices.SymbolUtilityServices;

namespace H2Slope
{
    internal sealed class AppearanceControls
    {
        private readonly ComboBox font = SettingsWindow.Choice("自动使用天正样式");
        private readonly ComboBox arrow = SettingsWindow.Choice("箭头", "半箭头", "点", "工字", "斜线", "无");
        private readonly ComboBox layer = new ComboBox { AutoCompleteMode = AutoCompleteMode.SuggestAppend,
            AutoCompleteSource = AutoCompleteSource.ListItems };
        private readonly NumericUpDown paper = SettingsWindow.Number(0.1M, 100M, 0.1M, 2);
        private readonly NumericUpDown width = SettingsWindow.Number(0.1M, 5M, 0.05M, 2);
        private readonly NumericUpDown gap = SettingsWindow.Number(0, 5M, 0.05M, 2);
        private readonly NumericUpDown arrowSize = SettingsWindow.Number(0.1M, 100M, 0.1M, 2);
        internal readonly TableLayoutPanel TextSection, ArrowSection;

        internal AppearanceControls(Settings settings, string[] styles, string[] layers)
        {
            font.Items.AddRange(styles);
            if (settings.TextStyle.Length > 0 && font.FindStringExact(settings.TextStyle) < 0)
                font.Items.Add(settings.TextStyle);
            font.SelectedIndex = Math.Max(0, font.FindStringExact(settings.TextStyle));
            layer.Items.AddRange(layers);
            layer.Text = settings.Layer;
            paper.Value = (decimal)Math.Max(0.1, Math.Min(100, settings.PaperMm));
            width.Value = (decimal)settings.WidthFactor;
            arrow.SelectedIndex = settings.ArrowStyle;
            arrowSize.Value = (decimal)settings.ArrowMm;
            gap.Value = (decimal)settings.Gap;
            arrow.SelectedIndexChanged += delegate { arrowSize.Enabled = arrow.SelectedIndex != 5; };
            arrowSize.Enabled = arrow.SelectedIndex != 5;
            layer.Width = font.Width = arrow.Width = 136;
            TextSection = DialogLayout.Section("图层与文字",
                DialogLayout.Fields("标注图层", layer, "文字样式", font),
                DialogLayout.Fields("字高 (mm)", paper, "宽度因子", width));
            ArrowSection = DialogLayout.Section("箭头与间距",
                DialogLayout.Fields("箭头样式", arrow, "大小 (mm)", arrowSize),
                DialogLayout.Fields("间距 / 字高", gap, "", DialogLayout.Label("")));

        }

        internal bool Apply(Form window, Settings settings)
        {
            string layerName = layer.Text.Trim();
            try
            {
                if (layerName.Length == 0)
                    throw new SlopeFault("请输入图层名称。");
                SymbolUtilityServices.ValidateSymbolName(layerName, false);
            }
            catch (Exception)
            {
                MessageBox.Show(window, "请输入有效的本地图层名称。", window.Text,
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return false;
            }
            settings.TextStyle = font.SelectedIndex > 0 ? (string)font.SelectedItem : "";
            settings.PaperMm = (double)paper.Value;
            settings.WidthFactor = (double)width.Value;
            settings.Layer = layerName;
            settings.ArrowStyle = arrow.SelectedIndex;
            settings.ArrowMm = (double)arrowSize.Value;
            settings.Gap = (double)gap.Value;
            return true;
        }
    }

    internal sealed class AnnotationWindow : Form
    {
        private readonly Relation relation;
        private readonly Settings defaults;
        private readonly Settings style;
        private readonly AppearanceControls appearance;
        private readonly CheckBox showSlope = new CheckBox { Checked = true, Text = "坡度 (%)", AutoSize = true };
        private readonly CheckBox showLength = new CheckBox { Text = "平面距离", AutoSize = true };
        private readonly CheckBox unit = new CheckBox { Text = "显示单位", AutoSize = true };
        private readonly TextBox slope = new TextBox { MaxLength = 24, AccessibleName = "坡度覆盖值" };
        private readonly TextBox length = new TextBox { MaxLength = 24, AccessibleName = "长度覆盖值" };
        internal string Action { get; private set; }

        internal AnnotationWindow(Relation relation, Settings defaults, Result computed, string[] styles, string[] layers)
        {
            this.relation = relation;
            this.defaults = defaults;
            style = new Settings().WithStyle(defaults.WithStyle(relation.Style));
            appearance = new AppearanceControls(style, styles, layers);
            DialogLayout.Configure(this, "编辑坡度标注");
            unit.Checked = relation.ShowLengthUnit ?? defaults.ShowLengthUnit;
            showSlope.Checked = relation.ShowSlope;
            showLength.Checked = relation.DisplaysLength(defaults);
            slope.Text = relation.SlopeOverride;
            length.Text = relation.LengthOverride;
            showSlope.CheckedChanged += delegate { slope.Enabled = showSlope.Checked; };
            showLength.CheckedChanged += delegate { unit.Enabled = length.Enabled = showLength.Checked; };
            slope.Enabled = showSlope.Checked;
            unit.Enabled = length.Enabled = showLength.Checked;

            var values = new TableLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 4, RowCount = 3, Anchor = AnchorStyles.Left, Margin = Padding.Empty };
            values.Controls.Add(DialogLayout.Label("覆盖值（留空自动）"), 2, 0);
            values.Controls.Add(DialogLayout.Label("计算值"), 3, 0);
            values.Controls.Add(showSlope, 0, 1);
            values.Controls.Add(showLength, 0, 2);
            values.Controls.Add(unit, 1, 2);
            slope.Width = length.Width = 91;
            values.Controls.Add(slope, 2, 1);
            values.Controls.Add(length, 2, 2);
            values.Controls.Add(DialogLayout.Label(computed == null ? "无法计算" : computed.Label(defaults.Decimals)), 3, 1);
            values.Controls.Add(DialogLayout.Label(computed == null ? "无法计算" :
                computed.Length.ToString("F2", CultureInfo.InvariantCulture) + " m"), 3, 2);
            foreach (Control control in values.Controls)
            {
                control.Anchor = AnchorStyles.Left;
                control.Margin = new Padding(0, 1, 8, 2);
            }

            var save = DialogLayout.Button("确定");
            save.Click += Save;
            var cancel = DialogLayout.Button("取消", DialogResult.Cancel);
            var place = ActionButton("调整位置", "Place");
            var bind = ActionButton("重选端点", "Bind");
            var detach = ActionButton("转为普通块", "Detach");
            AcceptButton = save;
            CancelButton = cancel;
            DialogLayout.Mount(this, new Control[] { DialogLayout.Section("图面文字", values), appearance.TextSection, appearance.ArrowSection },
                DialogLayout.Row(place, bind, detach, save, cancel));
        }

        private Button ActionButton(string text, string action)
        {
            var button = DialogLayout.Button(text);
            button.Click += delegate { Action = action; DialogResult = DialogResult.OK; };
            return button;
        }

        private void Save(object sender, EventArgs args)
        {
            string slopeValue, lengthValue;
            if (!ReadNumber(slope.Text, true, out slopeValue) || !ReadNumber(length.Text, false, out lengthValue))
            {
                MessageBox.Show(this, "请输入有效数字或留空。长度须大于或等于零。", Text,
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            if (!appearance.Apply(this, style))
                return;
            relation.ShowSlope = showSlope.Checked;
            if (showLength.Checked != relation.DisplaysLength(defaults))
                relation.ShowDistance = showLength.Checked ? 1 : 0;
            if (unit.Checked != (relation.ShowLengthUnit ?? defaults.ShowLengthUnit))
                relation.ShowLengthUnit = unit.Checked == defaults.ShowLengthUnit ? (bool?)null : unit.Checked;
            relation.SlopeOverride = slopeValue;
            relation.LengthOverride = lengthValue;
            relation.Style = style.HasSameStyle(defaults) ? null : style;
            DialogResult = DialogResult.OK;
        }

        internal static bool ReadNumber(string input, bool slope, out string value)
        {
            value = input.Trim();
            if (value.EndsWith(slope ? "%" : "m", StringComparison.OrdinalIgnoreCase))
                value = value.Substring(0, value.Length - 1).Trim();
            if (value.Length == 0)
                return input.Trim().Length == 0;
            double parsed;
            if ((!double.TryParse(value, NumberStyles.Float, CultureInfo.CurrentCulture, out parsed) &&
                !double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out parsed)) ||
                !Result.Finite(parsed) || (!slope && parsed < 0))
                return false;
            string separator = CultureInfo.CurrentCulture.NumberFormat.NumberDecimalSeparator;
            if (separator != ".")
                value = value.Replace(separator, ".");
            return true;
        }
    }
}
