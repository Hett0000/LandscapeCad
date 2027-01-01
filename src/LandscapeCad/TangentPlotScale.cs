using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using LandscapeCad.Compatibility;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Runtime;
using CadApp = Autodesk.AutoCAD.ApplicationServices.Core.Application;

namespace CadPlugins.LandscapeCad
{
    internal static class TangentPlotScale
    {
        private static readonly Dictionary<Document, (int Ticket, ProjectSettings Settings, Action Commit)> pending =
            new Dictionary<Document, (int, ProjectSettings, Action)>();
        private static int nextTicket;

        internal static bool IsLoaded => TangentKernel.Current.Loaded;

        private static double Units(double millimetersPerUnit) => millimetersPerUnit > 0 ? millimetersPerUnit : 1;

        internal static double? Read(double millimetersPerUnit) => TangentKernel.Current.Read(millimetersPerUnit);

        internal static void Apply(Document doc, ProjectSettings settings, double scale, Action commit)
        {
            if (!(scale > 0) || double.IsInfinity(scale)) throw new InvalidOperationException("出图比例分母须为有限正数。");
            var current = Read(settings.MillimetersPerUnit);
            settings.Scale = scale;
            settings.TangentScale = current;
            if (!current.HasValue || Math.Abs(current.Value - scale) <= 1e-9)
            {
                commit();
                return;
            }

            // The vendor setter is an AutoLISP function. Run it in the document's normal Lisp command context.
            var ticket = ++nextTicket;
            pending[doc] = (ticket, settings, commit);
            var factor = (scale / Units(settings.MillimetersPerUnit)).ToString("G17", CultureInfo.InvariantCulture);
            try
            {
                doc.SendStringToExecute("(progn (vl-catch-all-apply 'TSetPScale (list (float " + factor +
                    "))) (LANDCAD_SCALE_RESULT " + ticket.ToString(CultureInfo.InvariantCulture) + "))\n", false, false, false);
            }
            catch
            {
                pending.Remove(doc);
                throw;
            }
        }

        internal static void Forget(Document doc) => pending.Remove(doc);

        internal static void Complete(ResultBuffer args)
        {
            var doc = CadApp.DocumentManager.MdiActiveDocument;
            var value = args?.AsArray().FirstOrDefault().Value;
            if (doc == null || value == null || !pending.TryGetValue(doc, out var change) ||
                !int.TryParse(value.ToString(), out var ticket) || change.Ticket != ticket) return;
            pending.Remove(doc);
            var confirmed = Read(change.Settings.MillimetersPerUnit);
            if (!confirmed.HasValue || Math.Abs(confirmed.Value - change.Settings.Scale) > 1e-6)
            {
                doc.Editor.WriteMessage("\n天正未接受该比例，请检查天正当前比例。");
                return;
            }
            try
            {
                using (doc.LockDocument())
                {
                    change.Settings.TangentScale = confirmed;
                    change.Commit();
                }
            }
            catch (System.Exception error) { doc.Editor.WriteMessage("\n保存出图比例失败：" + error.Message); }
        }
    }
}
