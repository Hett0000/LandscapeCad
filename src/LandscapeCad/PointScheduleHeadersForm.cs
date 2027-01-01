using System;
using System.Drawing;
using System.Windows.Forms;

namespace CadPlugins.LandscapeCad
{
    internal sealed class PointScheduleHeadersForm : Form
    {
        internal PointScheduleHeadersForm(string[] headers, bool[] visible, string[] fields = null)
        {
            Text = "列头设置";
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(420, headers.Length > 8 ? 382 : 310);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            AutoScaleMode = AutoScaleMode.Dpi;

            var grid = new DataGridView
            {
                Dock = DockStyle.Fill, AllowUserToAddRows = false, AllowUserToDeleteRows = false,
                RowHeadersVisible = false, BackgroundColor = SystemColors.Window
            };
            grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "字段", ReadOnly = true, Width = 122 });
            grid.Columns.Add(new DataGridViewTextBoxColumn
            {
                HeaderText = "列标题", MaxInputLength = 60, AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill
            });
            grid.Columns.Add(new DataGridViewCheckBoxColumn { HeaderText = "输出", Width = 60 });
            for (var i = 0; i < headers.Length; i++) grid.Rows.Add((fields ?? PointScheduleData.DefaultHeaders)[i], headers[i], visible[i]);
            grid.Rows[fields == GroundColumns.Headers ? GroundColumns.Name : 1].Cells[2].ReadOnly = true;

            var save = new Button { Text = "确定", AutoSize = true };
            var cancel = new Button { Text = "取消", AutoSize = true, DialogResult = DialogResult.Cancel };
            save.Click += (sender, args) =>
            {
                if (!grid.EndEdit()) return;
                var newHeaders = new string[headers.Length];
                for (var i = 0; i < headers.Length; i++)
                {
                    newHeaders[i] = Convert.ToString(grid.Rows[i].Cells[1].Value).Trim();
                    if (newHeaders[i].Length > 0) continue;
                    grid.CurrentCell = grid.Rows[i].Cells[1];
                    MessageBox.Show(this, "请填写列标题。", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }
                for (var i = 0; i < headers.Length; i++)
                {
                    headers[i] = newHeaders[i];
                    visible[i] = (bool)grid.Rows[i].Cells[2].Value;
                }
                DialogResult = DialogResult.OK;
            };
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, FlowDirection = FlowDirection.RightToLeft };
            buttons.Controls.Add(cancel);
            buttons.Controls.Add(save);
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(10), ColumnCount = 1, RowCount = 2 };
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.Controls.Add(grid, 0, 0);
            layout.Controls.Add(buttons, 0, 1);
            Controls.Add(layout);
            AcceptButton = save;
            CancelButton = cancel;
        }
    }
}
