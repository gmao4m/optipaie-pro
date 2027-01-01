using System.Collections.Generic;
using System.Windows.Input;
using OptiPaie.Core.TimeClock;

namespace OptiPaie.Desktop.ViewModels.Attendance
{
    /// <summary>1.73.0 — the three answers to « Comment enregistrez-vous la présence ? », in plain words (FR / AR), shared by
    /// the question on the attendance screen and « Réglages du pointage ».</summary>
    public static class RecordModeTexts
    {
        public static string Question(bool ar) => ar ? "كيف تسجّل الحضور؟" : "Comment enregistrez-vous la présence ?";
        public static string Intro(bool ar) => ar
            ? "اختر مرة واحدة، ويمكنك التغيير متى شئت في « إعدادات الحضور ». التغيير لا يحذف أي يوم مسجّل."
            : "Choisissez une fois ; vous pourrez changer à tout moment dans « Réglages du pointage ». Changer n'efface aucun jour déjà saisi.";
        public static string Recommended(bool ar) => ar ? "مُقترح" : "Conseillé";

        public static string Title(RecordMode m, bool ar)
        {
            switch (m)
            {
                case RecordMode.Manual: return ar ? "إدخال يدوي" : "Saisie manuelle";
                case RecordMode.Device: return ar ? "جهاز البصمة" : "Pointeuse (appareil d'empreinte)";
                default: return ar ? "الاثنان معا" : "Les deux";
            }
        }

        public static string Text(RecordMode m, bool ar)
        {
            switch (m)
            {
                case RecordMode.Manual: return ar ? "أنت من يسجّل الحضور بنفسه. لا جهاز ولا مزامنة: جدول إدخال بسيط فقط."
                                                  : "Vous saisissez la présence vous-même. Pas d'appareil, pas de synchronisation : une grille simple, rien d'autre.";
                case RecordMode.Device: return ar ? "الحضور يُقرأ من جهاز البصمة تلقائيا. ترى حالة الجهاز وآخر قراءة والبصمات."
                                                  : "La présence est lue sur la pointeuse, toute seule. Vous voyez l'appareil, sa dernière lecture et les pointages.";
                default: return ar ? "الجهاز يسجّل، وأنت تصحّح يدويا عند الحاجة. اليوم المصحّح يُعلَّم، ومن صحّحه ومتى، مع قيمة الجهاز بجانبه."
                                   : "La pointeuse enregistre, vous corrigez à la main si besoin. Un jour corrigé est marqué (par qui, quand), la valeur de la pointeuse reste à côté.";
            }
        }
    }

    /// <summary>One answer of the question (a big button).</summary>
    public sealed class RecordModeOption
    {
        public RecordMode Mode { get; set; }
        public string Title { get; set; }
        public string Text { get; set; }
        public bool IsRecommended { get; set; }
        public string RecommendedText { get; set; }
        public ICommand Command { get; set; }
    }
}
