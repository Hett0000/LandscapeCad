using System;
using System.Drawing;
using System.IO;
using System.Windows.Forms;
using Microsoft.Win32;

namespace CadPlugins.LandscapeCad
{
    // Row selection drives sorting and deletion, not the clipboard payload.
    internal class SingleCellCopyGrid : DataGridView
    {
        public override DataObject GetClipboardContent()
        {
            if(CurrentCell==null)return null;
            string value;
            if(EditingControl is TextBoxBase text)
                value=text.SelectionLength>0?text.SelectedText:text.Text;
            else if(EditingControl is ComboBox choice)
                value=choice.SelectionLength>0?choice.SelectedText:choice.Text;
            else
                value=Convert.ToString(CurrentCell.FormattedValue);
            if(string.IsNullOrEmpty(value))return null;
            var data=new DataObject();
            data.SetText(value,TextDataFormat.UnicodeText);
            return data;
        }
    }

    internal static class ManagerGrid
    {
        private static readonly Color selectedBackground = Color.FromArgb(219,232,225);

        internal static void Configure(DataGridView grid, bool multiSelect)
        {
            grid.Dock = DockStyle.Fill;
            grid.AllowUserToAddRows = grid.AllowUserToDeleteRows = grid.AutoGenerateColumns = false;
            grid.EditMode = DataGridViewEditMode.EditOnKeystrokeOrF2;
            grid.MultiSelect = multiSelect;
            grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            grid.RowHeadersVisible = false;
            grid.AllowUserToResizeRows = false;
            grid.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.None;
            grid.RowTemplate.Height = 24;
            grid.DefaultCellStyle.WrapMode = DataGridViewTriState.False;
            grid.DefaultCellStyle.BackColor = Color.White;
            grid.AlternatingRowsDefaultCellStyle.BackColor = Color.FromArgb(243,245,244);
            grid.DefaultCellStyle.SelectionBackColor = selectedBackground;
            grid.DefaultCellStyle.SelectionForeColor = Color.FromArgb(29,43,36);
            grid.BackgroundColor = Color.White;
            grid.EditingControlShowing += (s,e) =>
            {
                e.Control.BackColor = selectedBackground;
                e.Control.ForeColor = grid.DefaultCellStyle.SelectionForeColor;
            };
        }

        internal static void ColumnWidths(DataGridView grid, string path, bool save)
        {
            try
            {
                using (var key = save ? Registry.CurrentUser.CreateSubKey(path) : Registry.CurrentUser.OpenSubKey(path))
                {
                    if (key == null) return;
                    foreach (DataGridViewColumn column in grid.Columns)
                    {
                        if (column.Resizable == DataGridViewTriState.False) continue;
                        if (save) key.SetValue(column.Name, column.Width, RegistryValueKind.DWord);
                        else if (key.GetValue(column.Name) is int width && width >= column.MinimumWidth && width <= 65536)
                            column.Width = width;
                    }
                }
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException ||
                                          error is System.Security.SecurityException)
            {
                System.Diagnostics.Trace.WriteLine(error.Message);
            }
        }

    }
}
