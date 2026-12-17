using System.IO;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace GuideBook
{
    /// <summary>The Arabic gate: one page that must come out right before any book is written.</summary>
    public static class TestPage
    {
        public static void Write(string path)
        {
            Fonts.Register();
            string[] cases =
            {
                "يحسب البرنامج أجر كل عامل من أيام حضوره ومن العناصر الثابتة في عقده، ثم يقتطع اشتراك الضمان الاجتماعي والضريبة على الدخل، ويطبع لك كشف الراتب جاهزا للتوقيع. لا تحتاج إلى أي حساب يدوي، وإذا غيرت يوما واحدا في الحضور يتغير الأجر تلقائيا في الكشف التالي، فلا يضيع دينار ولا يحسب مرتين.",
                "اضغط على الزر Enregistrer لحفظ العامل.",
                "افتح البطاقة « Diagnostic de lenteur » من الإعدادات.",
                "الأجر الصافي 38 422,30 دج عن شهر 01/2026، والنسخة 1.64.3.",
                "اشتراك العامل (CNAS) هو 9% من الأجر الخاضع.",
                "اضغط على «حفظ» ثم على « تأكيد » لينتهي الأمر.",
                "هذه جملة طويلة جدا تمتد على عدة أسطر في الصفحة حتى نرى ما يحدث عندما تقع كلمات فرنسية طويلة عند نهاية السطر مثل « Diagnostic de lenteur sur un poste sans accélération graphique » ثم يكمل النص بالعربية بعد ذلك بشكل عادي.",
            };
            Document.Create(c => c.Page(p =>
            {
                p.Size(PageSizes.A4); p.Margin(40);
                p.DefaultTextStyle(t => t.FontFamily(Fonts.Family).FontSize(12));
                p.ContentFromRightToLeft();
                p.Content().Column(col =>
                {
                    col.Spacing(6);
                    col.Item().Text(Bidi.Rtl("صفحة اختبار الحروف العربية")).FontSize(18).Bold();
                    foreach (string s in cases) col.Item().PaddingTop(4).Text(Bidi.Rtl(s)).LineHeight(1.5f);
                    col.Item().PaddingTop(10).Table(t =>
                    {
                        t.ColumnsDefinition(cd => { cd.RelativeColumn(3); cd.RelativeColumn(1); cd.RelativeColumn(2); cd.RelativeColumn(2); cd.RelativeColumn(2); });
                        string[] head = { "العامل", "الأيام", "الأجر الخام", "الصافي", "التاريخ" };
                        foreach (string h in head) t.Cell().Background("#E6F2EC").Padding(4).Text(Bidi.Rtl(h)).Bold();
                        string[][] rows =
                        {
                            new[] { "بن علي كريم", "22", "45 000,00", "38 422,30", "31/01/2026" },
                            new[] { "سعيداني أمينة", "21,5", "52 300,00", "44 108,75", "28/02/2026" },
                            new[] { "Mourad Haddad", "26", "128 000,00", "101 576,40", "31/03/2026" },
                        };
                        foreach (var r in rows) foreach (string v in r) t.Cell().BorderBottom(0.5f).Padding(4).Text(Bidi.Rtl(v));
                    });
                });
            })).GeneratePdf(path);
        }
    }
}
