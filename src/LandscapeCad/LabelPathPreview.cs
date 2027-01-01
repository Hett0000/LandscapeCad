using System;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using TransientDrawingMode = Autodesk.AutoCAD.GraphicsInterface.TransientDrawingMode;
using TransientManager = Autodesk.AutoCAD.GraphicsInterface.TransientManager;

namespace CadPlugins.LandscapeCad
{
    internal sealed class LabelPathPreview : IDisposable
    {
        private readonly TransientManager graphics = TransientManager.CurrentTransientManager;
        private readonly IntegerCollection viewports = new IntegerCollection();
        private readonly Polyline path;

        internal LabelPathPreview(short color) => path = new Polyline { ColorIndex = color };
        internal bool Visible { get; private set; }

        internal void Append(Point3d center)
        {
            if (path.NumberOfVertices == 0) path.Elevation = center.Z;
            path.AddVertexAt(path.NumberOfVertices, new Point2d(center.X, center.Y), 0, 0, 0);
            if (Visible) graphics.UpdateTransient(path, viewports);
            else if (path.NumberOfVertices >= 2 && graphics != null)
                Visible = graphics.AddTransient(path, TransientDrawingMode.DirectShortTerm, 128, viewports);
        }

        internal void Bulge(int side)
        {
            Commands.WriteLabelArcBulges(path, side);
            if (Visible) graphics.UpdateTransient(path, viewports);
        }

        public void Dispose()
        {
            try { if (Visible) graphics.EraseTransient(path, viewports); }
            finally
            {
                Visible = false;
                path.Dispose();
            }
        }
    }
}
