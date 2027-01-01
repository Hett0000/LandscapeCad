using System;
using LandscapeCad.Compatibility;
using System.Globalization;
using System.Runtime.InteropServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;

namespace H2Slope
{
    internal sealed class SlopeFault : Exception
    {
        internal bool ReaderUnavailable { get; }
        internal SlopeFault(string message, bool readerUnavailable = false) : base(message)
        {
            ReaderUnavailable = readerUnavailable;
        }
    }

    internal sealed class Settings
    {
        internal string DrawingId = Guid.NewGuid().ToString("N");
        internal double ModelM;
        internal double ElevationM = 1;
        internal double? RelativeZero;
        internal double Scale = 100;
        internal double PaperMm = 2.5;
        internal double WidthFactor = 0.75;
        internal string Layer = "DIM_SYMB";
        internal int ArrowStyle = 1;
        internal double ArrowMm = 3;
        internal double Gap = 0.2;
        internal int Decimals = 2;
        internal bool ShowDistance;
        internal bool ShowLengthUnit = true;
        internal string TextStyle = "";
        internal int DatumMode;
        internal bool IsValid
        {
            get
            {
                return Result.Finite(ModelM) && ModelM > 0 && Result.Finite(ElevationM) && ElevationM > 0 &&
                    (!RelativeZero.HasValue || Result.Finite(RelativeZero.Value)) && Decimals >= 0 && Decimals <= 4 &&
                    Result.Finite(Height) && Height > 0 &&
                    Result.Finite(WidthFactor) && WidthFactor >= 0.10 && WidthFactor <= 5 &&
                    !string.IsNullOrWhiteSpace(Layer) && ArrowStyle >= 0 && ArrowStyle <= 5 &&
                    Result.Finite(ArrowMm) && ArrowMm >= 0.1 && ArrowMm <= 100 &&
                    Result.Finite(Gap) && Gap >= 0 && Gap <= 5;
            }
        }

        internal Settings WithStyle(Settings style)
        {
            if (style == null)
                return this;
            var copy = (Settings)MemberwiseClone();
            copy.Layer = style.Layer;
            copy.TextStyle = style.TextStyle;
            copy.PaperMm = style.PaperMm;
            copy.WidthFactor = style.WidthFactor;
            copy.Gap = style.Gap;
            copy.ArrowStyle = style.ArrowStyle;
            copy.ArrowMm = style.ArrowMm;
            return copy;
        }

        internal bool HasSameStyle(Settings other)
        {
            return Layer == other.Layer && TextStyle == other.TextStyle && PaperMm == other.PaperMm &&
                WidthFactor == other.WidthFactor && Gap == other.Gap &&
                ArrowStyle == other.ArrowStyle && ArrowMm == other.ArrowMm;
        }

        internal double HeightFor(double modelPerPaperMm)
        {
            return PaperMm * (modelPerPaperMm > 0 ? modelPerPaperMm : Scale / (1000 * ModelM));
        }
        internal double Height { get { return HeightFor(0); } }
    }

    internal sealed class End
    {
        internal ObjectId Id;
        internal int Field = 1;
        internal bool Relative;

        internal End Copy()
        {
            return new End { Id = Id, Field = Field, Relative = Relative };
        }
    }

    internal sealed class Sample
    {
        internal Point3d Point;
        internal double? First;
        internal double? Second;

        internal double Value(End end)
        {
            var field = end.Field == 1 ? First : Second;
            if (!field.HasValue)
                throw new SlopeFault("标高字段已为空或无法读取，请重新绑定。");
            return field.Value;
        }
    }

    internal sealed class Relation
    {
        internal string DrawingId;
        internal string OwnerHandle;
        internal string Id = Guid.NewGuid().ToString("N");
        internal End A;
        internal End B;
        internal double Along;
        internal double Side;
        internal int ShowDistance = -1;
        internal bool? ShowLengthUnit;
        internal double PlotFactor;
        internal bool ShowSlope = true;
        internal string SlopeOverride = "";
        internal string LengthOverride = "";
        internal Settings Style;

        internal bool DisplaysLength(Settings settings)
        {
            return ShowDistance == 1 || (ShowDistance < 0 && settings.ShowDistance);
        }

        internal string SlopeText(Result result, Settings settings)
        {
            return !ShowSlope ? "" : SlopeOverride.Length == 0 ? result.Label(settings.Decimals) : SlopeOverride + "%";
        }

        internal string LengthText(Result result, Settings settings)
        {
            return !DisplaysLength(settings) ? "" : (LengthOverride.Length == 0
                ? result.Length.ToString("F2", CultureInfo.InvariantCulture) : LengthOverride) +
                ((ShowLengthUnit ?? settings.ShowLengthUnit) ? " m" : "");
        }
    }

    internal sealed class Result
    {
        internal double Length;
        internal double Percent;
        internal Vector3d Tangent;
        internal Point3d Midpoint;
        internal int Shape { get { return Percent < 0 ? 0 : Percent > 0 ? 1 : 2; } }
        internal double Angle { get { return Math.Atan2(Tangent.Y, Tangent.X); } }
        internal Vector3d Left { get { return new Vector3d(-Tangent.Y, Tangent.X, 0); } }

        internal Point3d Position(Relation relation)
        {
            return Midpoint + Tangent * relation.Along + Left * relation.Side;
        }

        internal void SetOffset(Relation relation, Point3d position)
        {
            var offset = position - Midpoint;
            relation.Along = offset.DotProduct(Tangent);
            relation.Side = offset.DotProduct(Left);
        }

        internal string Label(int decimals)
        {
            var format = "F" + decimals;
            double magnitude = Math.Abs(Percent);
            double step = Math.Pow(10, -decimals);
            if (magnitude > 0 && magnitude < step)
                return "<" + step.ToString(format, CultureInfo.InvariantCulture) + "%";
            return Math.Round(magnitude, decimals, MidpointRounding.AwayFromZero)
                .ToString(format, CultureInfo.InvariantCulture) + "%";
        }

        internal static Result Calculate(Sample a, Sample b, Relation relation, Settings settings)
        {
            double dx = b.Point.X - a.Point.X;
            double dy = b.Point.Y - a.Point.Y;
            double raw = Math.Sqrt(dx * dx + dy * dy);
            double length = raw * settings.ModelM;
            if (!Finite(length) || length <= 0.001)
                throw new SlopeFault("平距必须大于 0.001 m，请检查测点和图纸单位。");

            double delta = (b.Value(relation.B) - a.Value(relation.A)) * settings.ElevationM;
            if (relation.A.Relative != relation.B.Relative)
            {
                if (!settings.RelativeZero.HasValue)
                    throw new SlopeFault("相对与绝对标高混用，请在 H2SPSET 设置相对零点的绝对高程。");
                delta += relation.B.Relative ? settings.RelativeZero.Value : -settings.RelativeZero.Value;
            }
            double slope = Math.Abs(delta) <= 1e-9 ? 0 : 100 * delta / length;
            if (!Finite(slope))
                throw new SlopeFault("标高或坡度超出有效范围。");
            return new Result
            {
                Length = length,
                Percent = slope,
                Tangent = new Vector3d(dx / raw, dy / raw, 0),
                Midpoint = new Point3d(a.Point.X + dx / 2, a.Point.Y + dy / 2, 0)
            };
        }

        internal static bool Finite(double value)
        {
            return !double.IsNaN(value) && !double.IsInfinity(value);
        }
    }

    internal static class TangentElevation
    {
        // MSVC x64 returns the non-trivial TADSGePoint3d by caller-owned storage.
        [StructLayout(LayoutKind.Sequential)]
        private struct Location { internal double X, Y, Z; }

        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        private delegate IntPtr ReadLocation(IntPtr instance, out Location point);

        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        [return: MarshalAs(UnmanagedType.I1)]
        private delegate bool ReadValue(IntPtr instance, out double elevation);

        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        private delegate IntPtr ReadText(IntPtr instance);

        private static TangentKernel boundKernel;
        private static ReadLocation location;
        private static ReadValue first;
        private static ReadValue second;
        private static ReadText primaryText;
        internal static double CurrentScale() => TangentKernel.Current.Read(1) ?? 0;

        internal static Sample Read(Entity entity)
        {
            if (entity is ProxyEntity)
                throw new SlopeFault("源为代理对象，请从天正环境打开图纸。", readerUnavailable:true);
            var rx = entity.GetRXClass();
            if (rx.DxfName != "TCH_ELEVATION" || rx.Name != "TDbSymbElevation")
                throw new SlopeFault("请选择天正总图标高或单值建筑平面标高（TCH_ELEVATION）。");
            Bind();
            var native = entity.UnmanagedObject;
            if (native == IntPtr.Zero)
                throw new SlopeFault("无法打开天正标高。");
            Location point;
            location(native, out point);
            if (!Result.Finite(point.X) || !Result.Finite(point.Y))
                throw new SlopeFault("天正标高测点无效。");
            double one, two;
            bool hasOne = first(native, out one) && Result.Finite(one);
            bool hasTwo = second(native, out two) && Result.Finite(two);
            // Some legacy single-value labels store zero as the AutoCAD plus/minus control code.
            if (!hasOne)
            {
                string text = Marshal.PtrToStringUni(primaryText(native));
                if (text != null && (text.StartsWith("%%p", StringComparison.OrdinalIgnoreCase) ||
                    text.StartsWith("±", StringComparison.Ordinal)))
                {
                    int start = text[0] == '%' ? 3 : 1;
                    string number = text.Substring(start);
                    hasOne = double.TryParse(number, NumberStyles.AllowDecimalPoint,
                        CultureInfo.InvariantCulture, out one) && one == 0;
                }
            }
            if (!hasOne && !hasTwo)
                throw new SlopeFault("未读取到标高数值。请选择单个测点的标高符号。");
            return new Sample
            {
                Point = new Point3d(point.X, point.Y, point.Z),
                First = hasOne ? (double?)one : null,
                Second = hasTwo ? (double?)two : null
            };
        }

        private static void Bind()
        {
            var kernel = TangentKernel.Current;
            if (kernel == boundKernel) return;
            if (kernel.Product == null) throw new SlopeFault(kernel.Status, readerUnavailable:true);
            var readPoint = kernel.Export<ReadLocation>("?GetLocation@TDbSymbElevation@@QEBA?AVTADSGePoint3d@@XZ");
            var readFirst = kernel.Export<ReadValue>("?GetElev1@TDbSymbElevation@@QEBA_NAEAN@Z");
            var readSecond = kernel.Export<ReadValue>("?GetElev2@TDbSymbElevation@@QEBA_NAEAN@Z");
            var readText = kernel.Export<ReadText>("?GetText@TDbSymbElevation@@QEBAPEB_WXZ");
            if (readPoint == null || readFirst == null || readSecond == null || readText == null)
                throw new SlopeFault("天正标高读取接口缺失。",readerUnavailable:true);
            location = readPoint;
            first = readFirst;
            second = readSecond;
            primaryText = readText;
            boundKernel = kernel;
        }
    }
}
