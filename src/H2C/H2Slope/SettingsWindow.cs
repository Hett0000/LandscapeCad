using System;
using System.Drawing;
using System.Globalization;
using System.Windows.Forms;

namespace H2Slope
{
    // Both dialogs use the same content-sized rows and standard keyboard navigation.
    internal static class DialogLayout
    {
        internal static void Configure(Form form, string title)
        {
            form.Text = title;
            form.Font = SystemFonts.MessageBoxFont;
            form.BackColor = Color.FromArgb(240, 240, 240);
            form.ForeColor = SystemColors.WindowText;
            form.StartPosition = FormStartPosition.CenterParent;
            form.FormBorderStyle = FormBorderStyle.FixedDialog;
            form.MaximizeBox = form.MinimizeBox = form.ShowInTaskbar = false;
            form.AutoScaleMode = AutoScaleMode.Font;
            form.AutoSize = true;
            form.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        }

        internal static TableLayoutPanel Stack()
        {
            return new TableLayoutPanel { ColumnCount = 1, AutoSize = true, Anchor = AnchorStyles.Left,
                AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = Padding.Empty, Padding = Padding.Empty };
        }

        internal static TableLayoutPanel Row(params Control[] controls)
        {
            var row = new TableLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = controls.Length, RowCount = 1, Margin = Padding.Empty, Anchor = AnchorStyles.Left };
            row.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            for (int i = 0; i < controls.Length; i++)
            {
                var control = controls[i];
                control.Anchor = AnchorStyles.Left;
                var combo = control as ComboBox;
                if (combo != null)
                {
                    // Keep the outline outside the native HWND so CAD themes cannot erase its lower edge.
                    var frame = Stack();
                    frame.Padding = new Padding(1);
                    frame.BackColor = SystemColors.ControlDark;
                    combo.FlatStyle = FlatStyle.Flat;
                    combo.Anchor = AnchorStyles.Top | AnchorStyles.Left;
                    combo.Margin = Padding.Empty;
                    frame.Controls.Add(combo);
                    // Native combo boxes can be taller than GetPreferredSize after handle creation.
                    EventHandler fit = delegate {
                        frame.MinimumSize = new Size(0, Math.Max(combo.Height, combo.PreferredHeight) + frame.Padding.Vertical);
                    };
                    combo.SizeChanged += fit;
                    combo.HandleCreated += fit;
                    combo.FontChanged += fit;
                    fit(combo, EventArgs.Empty);
                    control = frame;
                }
                control.Margin = new Padding(0, 3, i == controls.Length - 1 ? 0 : 7, 3);
                row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
                row.Controls.Add(control, i, 0);
            }
            return row;
        }

        // Identical field tracks across sections and across both dialogs.
        internal static TableLayoutPanel Fields(string left, Control first, string right, Control second)
        {
            var row = Row(Label(left), first, Label(right), second);
            int[] widths = { 85, 150, 88 };
            for (int i = 0; i < widths.Length; i++)
            {
                row.ColumnStyles[i].SizeType = SizeType.Absolute;
                row.ColumnStyles[i].Width = widths[i];
            }
            return row;
        }

        internal static Label Label(string text)
        {
            return new Label { Text = text, AutoSize = true, TextAlign = ContentAlignment.MiddleLeft };
        }

        internal static TableLayoutPanel Section(string title, params Control[] rows)
        {
            var section = Stack();
            section.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            section.Margin = new Padding(0, 0, 0, 5);
            var header = Label(title);
            header.ForeColor = SystemInformation.HighContrast ? SystemColors.WindowText : Color.FromArgb(40, 76, 101);
            header.Font = new Font(SystemFonts.MessageBoxFont, FontStyle.Bold);
            header.Margin = new Padding(0, 2, 0, 2);
            var heading = new TableLayoutPanel { AutoSize = true, ColumnCount = 2, Dock = DockStyle.Top,
                Margin = Padding.Empty };
            heading.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            heading.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            heading.Controls.Add(header, 0, 0);
            heading.Controls.Add(new Panel { Height = 1, Anchor = AnchorStyles.Left | AnchorStyles.Right,
                BackColor = SystemColors.ControlLight, Margin = new Padding(8, 0, 0, 0) }, 1, 0);
            section.Controls.Add(heading);
            foreach (var row in rows)
                section.Controls.Add(row);
            return section;
        }

        internal static Button Button(string title, DialogResult result = DialogResult.None)
        {
            return new Button { Text = title, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Padding = new Padding(7, 1, 7, 1), MinimumSize = new Size(55, 25),
                UseVisualStyleBackColor = true, DialogResult = result };
        }

        internal static void Mount(Form form, Control[] sections, Control footer)
        {
            var body = Stack();
            body.Padding = new Padding(10, 6, 10, 7);
            foreach (var section in sections)
                body.Controls.Add(section);
            var rule = new Panel { Height = 1, Dock = DockStyle.Top, BackColor = SystemColors.ControlLight,
                Margin = new Padding(0, 0, 0, 3) };
            body.Controls.Add(rule);
            body.Controls.Add(footer);
            body.Anchor = AnchorStyles.Top | AnchorStyles.Left;
            form.Controls.Add(body);
            form.ClientSize = body.PreferredSize;
        }
    }

    internal sealed class SettingsWindow : Form
    {
        private readonly Settings settings;
        private readonly ComboBox model = Choice("毫米 (mm)", "米 (m)");
        private readonly ComboBox elevation = Choice("毫米 (mm)", "米 (m)");
        private readonly ComboBox datum = Choice("两端同一基准", "逐点选择绝对或相对", "两端为相对标高");
        private readonly AppearanceControls appearance;
        private readonly TextBox zero = new TextBox { Width = 77 };
        private readonly NumericUpDown decimals = Number(0, 4, 1, 0);
        private readonly CheckBox distance = new CheckBox { Text = "显示平面距离", AutoSize = true };
        private readonly CheckBox unit = new CheckBox { Text = "显示单位", AutoSize = true };

        internal SettingsWindow(Settings settings, double tangentScale, string[] styles, string[] layers)
        {
            this.settings = settings;
            DialogLayout.Configure(this, "坡度标注设置");
            model.SelectedIndex = settings.ModelM == 1 ? 1 : 0;
            elevation.SelectedIndex = settings.ElevationM == 1 ? 1 : 0;
            datum.SelectedIndex = settings.DatumMode <= 2 ? settings.DatumMode : 0;
            zero.Text = settings.RelativeZero.HasValue ? settings.RelativeZero.Value.ToString("G", CultureInfo.CurrentCulture) : "";
            decimals.Value = settings.Decimals;
            distance.Checked = settings.ShowDistance;
            unit.Checked = settings.ShowLengthUnit;
            distance.CheckedChanged += delegate { unit.Enabled = distance.Checked; };
            unit.Enabled = distance.Checked;
            appearance = new AppearanceControls(settings, styles, layers);
            model.Width = elevation.Width = datum.Width = 136;
            decimals.Width = zero.Width = 76;
            var calculation = DialogLayout.Section("单位与基准",
                DialogLayout.Fields("模型单位", model, "标高单位", elevation),
                DialogLayout.Fields("高程基准", datum, "相对零点 (m)", zero));
            var content = DialogLayout.Row(DialogLayout.Label("图面内容"), distance, unit);
            content.ColumnStyles[0].SizeType = SizeType.Absolute;
            content.ColumnStyles[0].Width = 85;
            var display = DialogLayout.Section("标注显示",
                DialogLayout.Fields("小数位数", decimals, "天正比例",
                    DialogLayout.Label(tangentScale > 0 ? "1:" + tangentScale.ToString("G", CultureInfo.CurrentCulture) : "图纸备用比例")),
                content);

            var save = DialogLayout.Button("确定");
            save.Click += Save;
            var cancel = DialogLayout.Button("取消", DialogResult.Cancel);
            AcceptButton = save;
            CancelButton = cancel;
            var commands = DialogLayout.Label("H2SLOPE 创建   H2SPEDIT 编辑   H2SPMOVE 移位   H2SPSET 设置\n" +
                "H2SPDETACH 转普通块   H2SPSCALE 比例   H2SPCHECK 检查");
            commands.ForeColor = SystemColors.GrayText;
            var footer = DialogLayout.Row(save, cancel);
            footer.Anchor = AnchorStyles.Right;
            DialogLayout.Mount(this, new Control[] { appearance.TextSection, appearance.ArrowSection, calculation, display, commands }, footer);
        }

        internal static NumericUpDown Number(decimal min, decimal max, decimal increment, int decimals)
        {
            return new NumericUpDown { Minimum = min, Maximum = max, Increment = increment,
                DecimalPlaces = decimals, Width = 76 };
        }

        internal static ComboBox Choice(params string[] values)
        {
            var box = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
            box.Items.AddRange(values);
            return box;
        }

        private void Save(object sender, EventArgs e)
        {
            double value;
            if (zero.Text.Trim().Length != 0 &&
                (!double.TryParse(zero.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out value) || !Result.Finite(value)))
            {
                MessageBox.Show(this, "请输入有效的高程，或留空。", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            if (!appearance.Apply(this, settings))
                return;
            settings.ModelM = model.SelectedIndex == 1 ? 1 : 0.001;
            settings.ElevationM = elevation.SelectedIndex == 1 ? 1 : 0.001;
            settings.DatumMode = datum.SelectedIndex;
            settings.RelativeZero = double.TryParse(zero.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out value) ? (double?)value : null;
            settings.Decimals = (int)decimals.Value;
            settings.ShowDistance = distance.Checked;
            settings.ShowLengthUnit = unit.Checked;
            DialogResult = DialogResult.OK;
        }
    }
}
