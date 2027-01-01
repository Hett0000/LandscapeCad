using System;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.Geometry;

namespace CadPlugins.AttributeInPlaceEditor
{
    internal static class DoubleClickCapture
    {
        private static readonly object Gate = new object();
        private static Document capturedDocument;
        private static Point3d capturedLocation;
        private static DateTime capturedAtUtc;

        public static void Capture(Document document, Point3d location)
        {
            lock (Gate)
            {
                capturedDocument = document;
                capturedLocation = location;
                capturedAtUtc = DateTime.UtcNow;
            }
        }

        public static bool TryConsume(Document document, TimeSpan maximumAge, out Point3d location)
        {
            lock (Gate)
            {
                var isCurrent = ReferenceEquals(document, capturedDocument) &&
                                DateTime.UtcNow - capturedAtUtc <= maximumAge;
                location = capturedLocation;
                capturedDocument = null;
                capturedAtUtc = DateTime.MinValue;
                return isCurrent;
            }
        }
    }
}
