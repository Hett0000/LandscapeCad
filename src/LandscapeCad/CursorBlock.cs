using System;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.GraphicsInterface;

namespace CadPlugins.LandscapeCad
{
    // The editor retains its normal point prompt, including snaps, UCS and typed coordinates.
    internal sealed class CursorBlock : IDisposable
    {
        private readonly Editor editor;
        private readonly Func<BlockReference> create;
        private readonly Func<int> revision;
        private readonly IntegerCollection viewports = new IntegerCollection();
        private BlockReference preview;
        private int version;
        private bool visible;
        private bool reported;

        internal CursorBlock(Editor editor, Func<BlockReference> create, Func<int> revision = null)
        {
            this.editor = editor;
            this.create = create;
            this.revision = revision;
            editor.PointMonitor += OnPoint;
        }

        private void Refresh()
        {
            int current = revision?.Invoke() ?? 0;
            if (preview != null && current == version) return;
            Clear();
            preview = create();
            version = current;
        }

        private void OnPoint(object sender, PointMonitorEventArgs e)
        {
            if (!e.Context.PointComputed) return;
            try
            {
                MoveTo(e.Context.ComputedPoint);
            }
            catch (Exception error)
            {
                if (!reported) editor.WriteMessage("\n图块预览：" + error.Message);
                reported = true;
            }
        }

        internal bool MoveTo(Point3d position)
        {
            Refresh();
            if (preview == null) return false;
            preview.Position = position;
            var graphics = TransientManager.CurrentTransientManager;
            if (visible) graphics.UpdateTransient(preview, viewports);
            else visible = graphics.AddTransient(preview, TransientDrawingMode.DirectShortTerm, 128, viewports);
            return visible;
        }

        internal BlockReference At(Point3d position)
        {
            Refresh();
            var reference = (BlockReference)preview.Clone();
            reference.Position = position;
            return reference;
        }

        private void Clear()
        {
            if (visible) TransientManager.CurrentTransientManager.EraseTransient(preview, viewports);
            visible = false;
            preview?.Dispose();
            preview = null;
        }

        public void Dispose()
        {
            editor.PointMonitor -= OnPoint;
            Clear();
        }
    }
}
