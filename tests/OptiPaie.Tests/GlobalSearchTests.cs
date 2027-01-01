using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OptiPaie.Core.Entities;
using OptiPaie.Core.Enums;
using OptiPaie.Core.Interfaces.Repositories;
using OptiPaie.Core.Search;
using OptiPaie.Data.Context;
using OptiPaie.Data.Migrations;
using OptiPaie.Services.Search;

namespace OptiPaie.Tests
{
    [TestFixture]
    public class GlobalSearchTests
    {
        [TestCase("Élodie  BENALÍ", "elodie benali")]
        [TestCase("Mohammed", "mohamed")]
        [TestCase("Djamel", "jamel")]
        [TestCase("أحمد", "احمد")]
        [TestCase("فاطِمة", "فاطمه")]
        public void Fold_AccentsCaseSpacesArabicVariants(string input, string expected) => Assert.That(SearchText.Fold(input), Is.EqualTo(expected));

        [TestCase("Mohamed", "محمد")]
        [TestCase("Medjahed", "مجاهد")]
        [TestCase("Cherif", "شريف")]
        [TestCase("Khadidja", "خديجة")]
        [TestCase("Rachid", "رشيد")]
        [TestCase("Saidi", "سعيدي")]
        public void Skeleton_SameNameInBothAlphabets(string fr, string ar) =>
            Assert.That(SearchText.Skeleton(SearchText.Fold(fr)), Is.EqualTo(SearchText.Skeleton(SearchText.Fold(ar))).And.Not.Empty);

        [Test]
        public void Score_AnyOrder_Partial()
        {
            string target = SearchText.Fold("BENALI Karim بن علي كريم");
            Assert.That(SearchText.Score(SearchText.Words(SearchText.Fold("karim benali")), target), Is.GreaterThan(0), "other order");
            Assert.That(SearchText.Score(SearchText.Words(SearchText.Fold("ben kar")), target), Is.GreaterThan(0), "partial");
            Assert.That(SearchText.Score(SearchText.Words(SearchText.Fold("kareem")), target), Is.EqualTo(0));
        }

        [TestCase("novembre 2026", 2026, 11)]
        [TestCase("11/2026", 2026, 11)]
        [TestCase("nov", 0, 11)]
        [TestCase("نوفمبر 2026", 2026, 11)]
        [TestCase("août", 0, 8)]
        [TestCase("karim", 0, 0)]
        public void MonthOf(string q, int y, int m) => Assert.That(GlobalSearchService.MonthOf(SearchText.Fold(q)), Is.EqualTo((y, m)));

        private string _dir;
        private IUnitOfWorkFactory _uow;

        [TearDown]
        public void TearDown()
        {
            System.Data.SQLite.SQLiteConnection.ClearAllPools();
            if (_dir != null) try { Directory.Delete(_dir, true); } catch (IOException) { }
        }

        [Test]
        public void Search_FindsPeopleTheirItems_AndStaysInsideTheCompany()
        {
            _dir = Path.Combine(Path.GetTempPath(), "optipaie-search-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_dir);
            SqliteTypeHandlers.Register();
            var f = new SqliteConnectionFactory(Path.Combine(_dir, "t.db"));
            using (var c = f.CreateOpenConnection()) new MigrationRunner(c).Run();
            _uow = new UnitOfWorkFactory(f);
            long a, b, karim, other;
            using (IUnitOfWork u = _uow.Create())
            {
                u.BeginTransaction();
                a = u.Companies.Insert(new Company { NameFr = "SARL A", Nif = "000000000000901" });
                b = u.Companies.Insert(new Company { NameFr = "SARL B", Nif = "000000000000902" });
                Employee E(long cid, string l, string fn, string la, string fa, string nss) => new Employee
                {
                    CompanyId = cid, LastNameFr = l, FirstNameFr = fn, LastNameAr = la, FirstNameAr = fa, Nss = nss, Gender = Gender.Male, MaritalStatus = MaritalStatus.Single,
                    PaymentMode = PaymentMode.Cash, ContractType = ContractType.Cdi, HireDate = new DateTime(2020, 1, 1), BaseSalary = 45000m, IsActive = true, Department = "Finance"
                };
                karim = u.Employees.Insert(E(a, "BENALI", "Karim", "بن علي", "كريم", "000123456789"));
                u.Employees.Insert(E(a, "MEDJAHED", "Djamel", "مجاهد", "جمال", "111222333444"));
                other = u.Employees.Insert(E(b, "BENALI", "Karima", "بن علي", "كريمة", "999888777666"));
                u.Commit();
            }
            var s = new GlobalSearchService(_uow);
            IReadOnlyList<SearchHit> H(string q) => s.Search(a, q).Hits;

            Assert.That(H("karim benali").First().EmployeeId, Is.EqualTo(karim), "order does not matter");
            Assert.That(H("BÉNALI").Any(h => h.EmployeeId == karim));
            Assert.That(H("كريم").Any(h => h.EmployeeId == karim), "Arabic name");
            Assert.That(H("محمد").Count, Is.EqualTo(0));
            Assert.That(H("مجاهد").Single(h => h.Kind == SearchKind.Employee).TitleFr, Does.StartWith("MEDJAHED"));
            Assert.That(H("Mejahed").Any(h => h.Kind == SearchKind.Employee), "dj / j");
            Assert.That(H("123456").Single(h => h.Kind == SearchKind.Employee).EmployeeId, Is.EqualTo(karim), "part of the social security number");
            Assert.That(H("benali").All(h => h.EmployeeId != other), "never another company's employee");
            Assert.That(H("   ").Count, Is.EqualTo(0));
            Assert.That(H("zzzz").Count, Is.EqualTo(0), "nonsense finds nothing");
        }

        /// <summary>SEARCH_DB = a COPY of a 300-employee company. Prints the time of 20 real searches.</summary>
        [Test, Explicit]
        public void Measure_300()
        {
            string db = Environment.GetEnvironmentVariable("SEARCH_DB");
            if (string.IsNullOrEmpty(db)) Assert.Inconclusive("SEARCH_DB");
            Assert.That(db.IndexOf("OptiPaie DZ", StringComparison.OrdinalIgnoreCase), Is.LessThan(0));
            _dir = Path.Combine(Path.GetTempPath(), "optipaie-search-m-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_dir);
            File.Copy(db, Path.Combine(_dir, "t.db"));
            SqliteTypeHandlers.Register();
            _uow = new UnitOfWorkFactory(new SqliteConnectionFactory(Path.Combine(_dir, "t.db")));
            var s = new GlobalSearchService(_uow);
            var queries = new[] { "ferhat", "rachid ferhat", "FERHAT Rachid", "فرحات", "رشيد", "medj", "khadija", "خديجة", "cherif walid", "شريف", "saidi",
                                  "bilal", "ATT-2026", "novembre 2026", "11/2026", "finance", "000", "amina", "ait ahmed", "zzzz" };
            var times = new List<long>();
            var sw = Stopwatch.StartNew();
            SearchResult first = s.Search(1, "ferhat");
            long cold = sw.ElapsedMilliseconds;
            s.Invalidate();
            sw.Restart(); s.Warm(1); long warm = sw.ElapsedMilliseconds;
            TestContext.Progress.WriteLine($"very first search in a new program (loads the search code and the 300 people): {cold} ms; the same reading done ahead in the background after a company is opened: {warm} ms");
            TestContext.Progress.WriteLine("error: " + first.Error);
            foreach (string q in queries)
            {
                sw.Restart();
                SearchResult r = s.Search(1, q);
                times.Add(sw.ElapsedMilliseconds);
                TestContext.Progress.WriteLine($"« {q} »: {r.Hits.Count} results ({string.Join(", ", r.Hits.GroupBy(h => h.Kind).Select(g => g.Key + " " + g.Count()))}) in {sw.ElapsedMilliseconds} ms");
            }
            TestContext.Progress.WriteLine($"searches typed by the customer: average {times.Average():0.0} ms, slowest {times.Max()} ms");
            Assert.That(times.Max(), Is.LessThan(200));
        }
    }
}
