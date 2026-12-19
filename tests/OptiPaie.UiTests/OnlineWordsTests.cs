using System;
using NUnit.Framework;
using OptiPaie.Desktop.Composition;
using OptiPaie.Desktop.Localization;
using OptiPaie.Localization;

namespace OptiPaie.UiTests
{
    /// <summary>1.66.0: every key has its own date. What the customer reads, word for word, in both languages.</summary>
    [TestFixture]
    public sealed class OnlineWordsTests
    {
        private static readonly DateTime June = new DateTime(2027, 6, 19, 22, 59, 59, DateTimeKind.Utc);

        private static void In(string lang)
        {
            var l = new LocalizationService();
            l.SetLanguage(lang);
            TranslationSource.Instance.Attach(l);
        }

        [Test]
        public void The_one_line_in_french_and_arabic()
        {
            In("fr");
            Assert.That(OnlineUi.Have(4, June, 2), Is.EqualTo("4 utilisateurs en ligne — les 2 premiers jusqu'au 19/06/2027."));
            Assert.That(OnlineUi.Have(3, June, 1), Is.EqualTo("3 utilisateurs en ligne — le premier jusqu'au 19/06/2027."));
            Assert.That(OnlineUi.Have(2, June, 2), Is.EqualTo("Vous avez 2 utilisateurs en ligne, jusqu'au 19/06/2027."));
            Assert.That(OnlineUi.Have(1, June, 1), Is.EqualTo("Vous avez 1 utilisateur en ligne, jusqu'au 19/06/2027."));
            In("ar");
            Assert.That(OnlineUi.Have(4, June, 2), Is.EqualTo("عدد المستخدمين أونلاين عندك: 4 — أول 2 منهم حتى 19/06/2027."));
            In("fr");
        }

        /// <summary>The line at the top of the window has two lines of about 220 units: these sentences were cut in French (1.55 to 1.65).</summary>
        [Test, Apartment(System.Threading.ApartmentState.STA)]
        public void The_line_of_a_stopped_user_fits_on_two_lines()
        {
            foreach (string lang in new[] { "fr", "ar" })
            {
                In(lang);
                foreach (string key in new[] { "Online_Ended_subscription_ended", "Online_Ended_too_many_users" })
                {
                    var t = new System.Windows.Controls.TextBlock
                    {
                        Text = TranslationSource.Instance[key], FontSize = 12, FontWeight = System.Windows.FontWeights.SemiBold,
                        FontFamily = new System.Windows.Media.FontFamily("Segoe UI"), TextWrapping = System.Windows.TextWrapping.Wrap
                    };
                    t.Measure(new System.Windows.Size(215, double.PositiveInfinity));
                    Assert.That(t.DesiredSize.Height, Is.LessThanOrEqualTo(40), lang + " " + t.Text);
                }
            }
            In("fr");
        }

        [Test]
        public void The_warning_says_how_many_when_who_and_that_the_program_goes_on()
        {
            In("fr");
            string some = OnlineUi.Warning(4, 2, "19/06/2027", new[] { "Karim Ait Ali", "Nadia Belkacem" });
            StringAssert.Contains("Le 19/06/2027, 2 de vos 4 places en ligne se terminent. Les 2 autres continuent.", some);
            StringAssert.Contains("Karim Ait Ali, Nadia Belkacem", some);
            StringAssert.Contains("Votre programme sur ce PC continue", some);
            StringAssert.DoesNotContain("ne pourront plus", OnlineUi.Warning(4, 2, "19/06/2027", new string[0]), "nobody stops: no name, no alarm");
            foreach (string lang in new[] { "fr", "ar" })
            {
                In(lang);
                StringAssert.DoesNotContain("{", OnlineUi.Warning(4, 2, "x", new[] { "y" }) + OnlineUi.Warning(2, 2, "x", new[] { "y" }) + OnlineUi.Have(4, June, 1) + OnlineUi.Have(4, null, 0));
            }
            In("fr");
        }
    }
}
