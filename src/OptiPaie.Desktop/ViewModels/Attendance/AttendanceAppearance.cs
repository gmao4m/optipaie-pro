using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using OptiPaie.Core.Enums;

namespace OptiPaie.Desktop.ViewModels.Attendance
{
    /// <summary>
    /// The single source of truth for how an attendance status looks in the matrix:
    /// its colour, its one-letter code and its French label. Kept in one place so the
    /// grid cells, the status palette and the legend stay consistent.
    /// </summary>
    public static class AttendanceAppearance
    {
        private static Brush Frozen(byte r, byte g, byte b)
        {
            var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
            brush.Freeze();
            return brush;
        }

        // Cell fills (soft, high-contrast against dark text).
        public static readonly Brush PresentFill = Frozen(0xA5, 0xD6, 0xA7); // green
        public static readonly Brush AbsentFill  = Frozen(0xEF, 0x9A, 0x9A); // red
        public static readonly Brush LateFill     = Frozen(0xFF, 0xCC, 0x80); // orange
        public static readonly Brush MissionFill  = Frozen(0x90, 0xCA, 0xF9); // blue
        public static readonly Brush LeaveFill     = Frozen(0xCE, 0x93, 0xD8); // purple
        public static readonly Brush HolidayFill   = Frozen(0xFF, 0xF5, 0x9D); // yellow
        public static readonly Brush WeekendFill   = Frozen(0xCF, 0xD8, 0xDC); // gray
        public static readonly Brush EmptyFill     = Frozen(0xFF, 0xFF, 0xFF); // white
        public static readonly Brush FutureFill    = Frozen(0xF4, 0xF6, 0xF8); // very light
        public static readonly Brush EraserFill    = Frozen(0xEC, 0xEF, 0xF1); // neutral — the eraser brush

        // Dark ink for a letter sitting on a light status pastel (correct in both themes).
        public static readonly Brush StatusInk = Frozen(0x18, 0x2B, 0x26);

        // Resolve a brush from the ACTIVE theme (so neutral cells follow light/dark); falls
        // back to the given RGB if no application/theme is present (e.g. design-time).
        private static Brush Themed(string key, byte r, byte g, byte b)
        {
            Application app = Application.Current;
            // ResourceDictionary's indexer searches merged dictionaries (Contains does not),
            // and returns null for a missing key rather than throwing.
            if (app != null && app.Resources[key] is Brush themed) return themed;
            return Frozen(r, g, b);
        }

        /// <summary>Letter ink: fixed dark on a status pastel, themed on a neutral cell.</summary>
        public static Brush Ink(AttendanceStatus? status) =>
            status.HasValue ? StatusInk : Themed("TextSecondary", 0x5B, 0x6B, 0x66);

        /// <summary>Cell background, given the (optional) status, weekend and future flags.</summary>
        public static Brush Background(AttendanceStatus? status, bool isWeekend, bool isFuture)
        {
            if (status.HasValue)
            {
                return Fill(status.Value);
            }

            // Neutral cells follow the theme so dark mode is not a bright white slab.
            if (isWeekend) return Themed("SurfaceMuted", 0xCF, 0xD8, 0xDC);
            if (isFuture) return Themed("Canvas", 0xF4, 0xF6, 0xF8);
            return Themed("Surface", 0xFF, 0xFF, 0xFF);
        }

        public static Brush Fill(AttendanceStatus status)
        {
            switch (status)
            {
                case AttendanceStatus.Present: return PresentFill;
                case AttendanceStatus.Absent: return AbsentFill;
                case AttendanceStatus.Late: return LateFill;
                case AttendanceStatus.Mission: return MissionFill;
                case AttendanceStatus.Leave: return LeaveFill;
                case AttendanceStatus.Holiday: return HolidayFill;
                case AttendanceStatus.Rest: return WeekendFill;
                case AttendanceStatus.JustifiedAbsence: return JustifiedFill;
                case AttendanceStatus.HalfDay: return HalfDayFill;
                case AttendanceStatus.RestWorked: return RestWorkedFill;
                default: return EmptyFill;
            }
        }

        public static readonly Brush JustifiedFill  = Frozen(0x80, 0xCB, 0xC4); // teal — justified absence (no deduct)
        public static readonly Brush HalfDayFill     = Frozen(0xFF, 0xE0, 0x82); // amber — half day (0.5 deduct)
        public static readonly Brush RestWorkedFill  = Frozen(0x9F, 0xA8, 0xDA); // indigo — worked a rest day

        /// <summary>One-letter code shown inside a cell - 1.64.0: in the screen's language (Arabic letters on an
        /// Arabic screen, explained by the legend). Display only: nothing reads these letters back.</summary>
        public static string Letter(AttendanceStatus? status, bool isWeekend)
        {
            string latin = LatinLetter(status, isWeekend);
            if (latin.Length == 0 || latin == "½" || !OptiPaie.Desktop.Localization.TranslationSource.Instance.IsRightToLeft) return latin;
            string ar = OptiPaie.Desktop.Localization.TranslationSource.Instance["Att_LetterAr_" + latin];
            return string.IsNullOrEmpty(ar) || ar.StartsWith("Att_LetterAr_", System.StringComparison.Ordinal) ? latin : ar;
        }

        private static string LatinLetter(AttendanceStatus? status, bool isWeekend)
        {
            if (status.HasValue)
            {
                switch (status.Value)
                {
                    case AttendanceStatus.Present: return "P";
                    case AttendanceStatus.Absent: return "A";
                    case AttendanceStatus.Late: return "R";
                    case AttendanceStatus.Mission: return "M";
                    case AttendanceStatus.Leave: return "C";
                    case AttendanceStatus.Holiday: return "F";
                    case AttendanceStatus.Rest: return "W";
                    case AttendanceStatus.JustifiedAbsence: return "J";
                    case AttendanceStatus.HalfDay: return "½";
                    case AttendanceStatus.RestWorked: return "T";
                }
            }

            return isWeekend ? "W" : string.Empty;
        }

        public static string Label(AttendanceStatus status)
        {
            switch (status)
            {
                case AttendanceStatus.Present: return L("Att_St_Present");
                case AttendanceStatus.Absent: return L("Att_St_Absent");
                case AttendanceStatus.Late: return L("Att_St_Late");
                case AttendanceStatus.Mission: return L("Att_St_Mission");
                case AttendanceStatus.Leave: return L("Att_St_Leave");
                case AttendanceStatus.Holiday: return L("Att_St_Holiday");
                case AttendanceStatus.Rest: return L("Att_St_Rest");
                case AttendanceStatus.JustifiedAbsence: return L("Att_St_Justified");
                case AttendanceStatus.HalfDay: return L("Att_St_Half");
                case AttendanceStatus.RestWorked: return L("Att_St_RestWorked");
                default: return string.Empty;
            }
        }

        private static string L(string key) => OptiPaie.Desktop.Localization.TranslationSource.Instance[key];

        /// <summary>The palette order shown in the toolbar (the paintable statuses).</summary>
        public static IReadOnlyList<AttendanceStatus> Palette { get; } = new[]
        {
            AttendanceStatus.Present,
            AttendanceStatus.Absent,          // unjustified — the only status that deducts
            AttendanceStatus.JustifiedAbsence,
            AttendanceStatus.HalfDay,
            AttendanceStatus.Leave,
            AttendanceStatus.RestWorked,
            AttendanceStatus.Late,
            AttendanceStatus.Mission,
            AttendanceStatus.Holiday,
            AttendanceStatus.Rest
        };
    }
}
