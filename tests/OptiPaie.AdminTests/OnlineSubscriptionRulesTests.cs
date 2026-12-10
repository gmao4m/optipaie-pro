using System;
using System.Globalization;
using System.Linq;
using NUnit.Framework;
using OptiPaie.Admin.Api;

namespace OptiPaie.AdminTests
{
    /// <summary>1.61.0 — « Abonnements en ligne »: the warnings and the cost line.</summary>
    public sealed class OnlineSubscriptionRulesTests
    {
        private static OnlineSubscriptionRow Row(string name, string status, int seats, int days, int members = 0) => new OnlineSubscriptionRow
        {
            LicenseKey = "PAY-" + name, CompanyName = name, Status = status, Seats = seats, Members = members, Enabled = status != "suspended",
            ExpiresAt = DateTime.UtcNow.AddDays(days).ToString("o", CultureInfo.InvariantCulture)
        };

        [Test]
        public void No_warning_when_there_is_nothing_to_say()
        {
            Assert.That(OnlineText.Alerts(new[] { Row("A", "active", 2, 200), Row("B", "active", 1, 90) }), Is.Empty);
            Assert.That(OnlineText.Alerts(null), Is.Empty);
        }

        [Test]
        public void Ending_ended_and_suspended_each_get_one_line_with_the_names_soonest_first()
        {
            var rows = new[]
            {
                Row("Alpha", "soon", 2, 20), Row("Beta", "soon", 1, 5), Row("Gamma", "soon", 3, 28),
                Row("Delta", "expired", 1, -3), Row("Epsilon", "suspended", 2, 100), Row("Zeta", "active", 4, 300)
            };
            var a = OnlineText.Alerts(rows);
            Assert.That(a.Select(x => x.Text), Is.EqualTo(new[]
            {
                "3 abonnements expirent dans les 30 jours :", "1 abonnement a expiré :", "1 abonnement est suspendu :"
            }));
            Assert.That(a[0].Customers.Select(c => c.Customer), Is.EqualTo(new[] { "Beta", "Alpha", "Gamma" }), "the soonest end first");
            Assert.That(a[1].Customers.Single().LicenseKey, Is.EqualTo("PAY-Delta"), "a name opens that customer");
        }

        [Test]
        public void The_cost_line_counts_only_running_places_at_1500_DA_a_year()
        {
            var rows = new[] { Row("A", "active", 3, 200), Row("B", "soon", 1, 10), Row("C", "expired", 5, -1), Row("D", "suspended", 2, 50) };
            var u = new OnlineUsageRow { Calls = 12345, BytesIn = 1000, OnlineBytes = 2 * 1024 * 1024, DatabaseBytes = 50L * 1024 * 1024 };
            string line = OnlineText.CostLine(u, rows);
            StringAssert.Contains("4 place(s) × 1", line);              // 3 + 1 running; ended and suspended are not charged
            StringAssert.Contains("= 500 DA/mois", line);               // 4 × 1 500 / 12
            StringAssert.Contains("12", line);
            StringAssert.Contains("coût serveur : 0 DA", line);
            StringAssert.Contains("Non mesuré ici", line);
            StringAssert.Contains("10 % des 500 Mo", line);
        }

        [Test]
        public void States_read_as_words()
        {
            Assert.That(Row("A", "active", 1, 100).StatusDisplay, Is.EqualTo("Actif"));
            Assert.That(Row("A", "soon", 1, 12).StatusDisplay, Does.StartWith("Expire bientôt (12 j"));
            Assert.That(Row("A", "expired", 1, -2).StatusDisplay, Is.EqualTo("Expiré"));
            Assert.That(Row("A", "suspended", 1, 50).StatusDisplay, Is.EqualTo("Suspendu"));
            Assert.That(Row("A", "active", 3, 100, members: 1).SeatsDisplay, Is.EqualTo("1 / 3"));
        }

        [Test]
        public void The_end_is_the_Algiers_day()
        {
            // 23:59:59 Algiers is stored as 22:59:59 UTC: the day shown is the Algiers day.
            Assert.That(OnlineText.AlgiersDay("2027-12-08T22:59:59+00:00"), Is.EqualTo("08/12/2027"));
        }
    }
}
