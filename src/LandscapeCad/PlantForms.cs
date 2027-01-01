using System;
using System.Drawing;
using Image = System.Drawing.Image;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Autodesk.AutoCAD.DatabaseServices;

namespace CadPlugins.LandscapeCad
{
    internal static class PlantForms
    {
        [DllImport("gdi32.dll")]
        private static extern bool DeleteObject(IntPtr handle);

        internal static void SetPreview(PictureBox target, BlockTableRecord block)
        {
            var old = target.Image;
            var size = Math.Max(32, Math.Min(target.ClientSize.Width, target.ClientSize.Height));
            target.Image = block == null ? null : Preview(block, size);
            old?.Dispose();
        }

        private static Image Preview(BlockTableRecord block, int size)
        {
            using (var rendered = Render(block, size * 2))
            {
                if (rendered == null) return block.PreviewIcon;
                if (rendered.Width != size * 2 || rendered.Height != size * 2) return new Bitmap(rendered);
                var bitmap = new Bitmap(size,size);
                // Preserve thin CAD strokes when reducing each 2x2 group to a display pixel.
                for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                {
                    var ink = Color.FromArgb(38,48,43);
                    int contrast = 0;
                    for (int j = 0; j < 2; j++)
                    for (int i = 0; i < 2; i++)
                    {
                        var pixel = rendered.GetPixel(x * 2 + i, y * 2 + j);
                        int distance = Math.Abs(pixel.R - 38) + Math.Abs(pixel.G - 48) + Math.Abs(pixel.B - 43);
                        if (distance > contrast) { contrast = distance; ink = pixel; }
                    }
                    bitmap.SetPixel(x,y,ink);
                }
                return bitmap;
            }
        }

        private static Bitmap Render(BlockTableRecord block, int size)
        {
            try
            {
                var handle = Autodesk.AutoCAD.Internal.Utils.GetBlockImage(block.ObjectId, size, size, Autodesk.AutoCAD.Colors.Color.FromRgb(38, 48, 43));
                if (handle == IntPtr.Zero) return null;
                try { return Image.FromHbitmap(handle); }
                finally { DeleteObject(handle); }
            }
            catch (Autodesk.AutoCAD.Runtime.Exception) { return null; }
        }

    }
}
