using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using OptiPaie.Core.Entities;
using OptiPaie.Core.Enums;
using OptiPaie.Core.Interfaces.Repositories;
using OptiPaie.Core.TimeClock;
using OptiPaie.Data.Context;
using OptiPaie.Data.Migrations;
using OptiPaie.Services.TimeClock;

namespace OptiPaie.Tests
{
    /// <summary>
    /// 1.58.0 Part 3 — THE RULE, as a test: a generated technical report must never contain anything that looks like
    /// a name or an amount. Every kind of attempt (search, address, read, clock, USB file, Excel/CSV file, a device
    /// that misbehaves, an error carrying a name and an amount) is generated on a temporary database whose
    /// employees, salaries and company are known, against a device whose stored names ARE those employees (Latin
    /// and Arabic). Each report is then read back and searched. The detector itself is proven on a deliberately
    /// leaky report first (it must catch every planted leak), so a pass means something.
    /// </summary>
    [TestFixture]
    public class DeviceReportPrivacyTests
    {
        private string _dir;
        private IUnitOfWorkFactory _uow;
        private TimeClockService _svc;
        private long _company;

        /// <summary>Common Algerian first and last names — anything that looks like a name (beyond the ones in the database).</summary>
        internal static readonly string[] CommonNames =
        {
            "Mohamed", "Mohammed", "Ahmed", "Ali", "Karim", "Yacine", "Youcef", "Sofiane", "Nabil", "Samir", "Samira", "Amina", "Fatima",
            "Khadidja", "Meriem", "Nadia", "Rachid", "Walid", "Nouri", "Hocine", "Abdelkader", "Abdelaziz", "Mustapha", "Omar", "Bilal",
            "Imane", "Ilyes", "Houda", "Sarah", "Lamia", "Farid", "Djamel", "Kamel", "Said", "Saida", "Zohra", "Hamza", "Riad", "Amine",
            "Benali", "Khelifi", "Boudiaf", "Hamidi", "Meziane", "Brahimi", "Saidi", "Belkacem", "Bouzid", "Taleb", "Zerrouki", "Mansouri",
            "Haddad", "Belaid", "Cherif", "Djebbar", "Larbi", "Ouali", "Rahmani", "Slimani", "Toumi", "Yahiaoui", "Zitouni", "Benamar",
            "محمد", "أحمد", "كريم", "ياسين", "سميرة", "نبيل", "بن علي", "خليفي", "بوضياف", "حميدي", "مزيان", "أمينة", "فاطمة", "يوسف"
        };

        [SetUp]
        public void SetUp()
        {
            _dir = Path.Combine(Path.GetTempPath(), "optipaie-reportprivacy-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_dir);
            SqliteTypeHandlers.Register();
            var factory = new SqliteConnectionFactory(Path.Combine(_dir, "test.db"));
            using (var c = factory.CreateOpenConnection()) new MigrationRunner(c).Run();
            _uow = new UnitOfWorkFactory(factory);
            _svc = DeviceHardeningTests.Service(_uow, _dir);
            using (IUnitOfWork uow = _uow.Create())
            {
                uow.BeginTransaction();
                _company = uow.Companies.Insert(new Company { NameFr = "SARL Ouarsenis Distribution", NameAr = "شركة الونشريس للتوزيع", Nif = "000000000000000", ManagerName = "Rachid TOUMI" });
                foreach (var p in DeviceHardeningTests.People)
                    uow.Employees.Insert(new Employee
                    {
                        CompanyId = _company, LastNameFr = p.Last, FirstNameFr = p.First, LastNameAr = p.LastAr, FirstNameAr = p.FirstAr,
                        Gender = Gender.Male, MaritalStatus = MaritalStatus.Single, PaymentMode = PaymentMode.Cash, ContractType = ContractType.Cdi,
                        HireDate = new DateTime(2020, 1, 1), BaseSalary = p.Salary, IsActive = true
                    });
                uow.Commit();
            }
        }

        [TearDown]
        public void TearDown()
        {
            System.Data.SQLite.SQLiteConnection.ClearAllPools();
            try { Directory.Delete(_dir, true); } catch (IOException) { }
        }

        // ------------------------------------------------------------------ the detector

        private List<string> Forbidden()
        {
            var words = new List<string>();
            foreach (var p in DeviceHardeningTests.People) words.AddRange(new[] { p.Last, p.First, p.LastAr, p.FirstAr });
            words.AddRange(new[] { "Ouarsenis", "Distribution", "الونشريس", "للتوزيع", "Toumi", "Rachid" });
            words.AddRange(CommonNames);
            return words.SelectMany(w => w.Split(' ')).Where(w => w.Length >= 3).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }

        private static readonly Regex Amount = new Regex(@"\d{1,3}(?:[ \u00A0\u202F.,']\d{3})+(?:[.,]\d{1,2})?|\d+[.,]\d{2}(?!\d)|\b(?:DA|DZD|DZA)\b|دج", RegexOptions.Compiled);
        private static readonly Regex ArabicWord = new Regex(@"[\u0600-\u06FF\u0750-\u077F\uFB50-\uFDFF\uFE70-\uFEFF]{2,}", RegexOptions.Compiled);

        /// <summary>Every place the report leaks something that looks like a name or an amount.</summary>
        internal static List<string> Leaks(string text, IEnumerable<string> forbidden)
        {
            var found = new List<string>();
            JToken root = JToken.Parse(text); // must be a well-formed report
            foreach (JValue v in root.SelectTokens("$..*").OfType<JValue>().Where(v => v.Type == JTokenType.String))
            {
                string path = v.Path;
                string s = (string)v.Value;
                // The device's own self-description may hold version numbers (« Ver 6.60 »): checked for names, not for amounts.
                bool deviceSaid = path == "model" || path == "firmware" || path == "serial" || path == "programVersion" || path == "windowsVersion";
                foreach (string w in forbidden)
                {
                    if (Regex.IsMatch(s, @"(?<!\p{L})" + Regex.Escape(w) + @"(?!\p{L})", RegexOptions.IgnoreCase))
                        found.Add(path + ": name « " + w + " » in " + s);
                }
                // The approved mask (two letters, then the length: « BE·12 », « حم·11 ») is the only form a name may take.
                string unmasked = Regex.Replace(s, @"\p{L}{1,2}·\d+", string.Empty);
                if (ArabicWord.IsMatch(unmasked)) found.Add(path + ": Arabic word in " + s);
                if (!deviceSaid)
                {
                    Match m = Amount.Match(s);
                    if (m.Success) found.Add(path + ": amount « " + m.Value + " » in " + s);
                }
                if (path.StartsWith("names.samples", StringComparison.Ordinal) && !Regex.IsMatch(s, @"^\p{L}{0,2}·\d+$"))
                    found.Add(path + ": a sample that is not masked: " + s);
            }
            return found;
        }

        [Test]
        public void TheDetector_CatchesEveryPlantedLeak()
        {
            var leaky = new DeviceReport { Kind = "read", Model = "MB360", Errors = { "row for BENALI Karim", "salary 61 234,56", "net 48750.00 DA", "اسم خليفي" } };
            leaky.Names = new DeviceReportNames { Samples = { "BENALI" } };
            string text = Newtonsoft.Json.JsonConvert.SerializeObject(leaky, new Newtonsoft.Json.JsonSerializerSettings
            {
                ContractResolver = new Newtonsoft.Json.Serialization.CamelCasePropertyNamesContractResolver()
            });
            List<string> leaks = Leaks(text, Forbidden());
            TestContext.WriteLine(string.Join(Environment.NewLine, leaks));
            Assert.That(leaks.Any(l => l.Contains("BENALI")), Is.True, "a raw name is caught");
            Assert.That(leaks.Any(l => l.Contains("61 234,56")), Is.True, "an amount with a space is caught");
            Assert.That(leaks.Any(l => l.Contains("48750.00")), Is.True, "an amount with a point is caught");
            Assert.That(leaks.Any(l => l.Contains("Arabic word")), Is.True, "an Arabic word is caught");
            Assert.That(leaks.Any(l => l.Contains("not masked")), Is.True, "an unmasked sample is caught");
        }

        // ------------------------------------------------------------------ every kind of report, generated and searched

        private ClockDevice Linked(int port)
        {
            var info = new ClockInfo { Address = "127.0.0.1", Port = port, Reach = ClockReach.Ok, SerialNumber = "CKUH204560123", Model = "MB360" };
            long id = _svc.LinkDevice(_company, info, 0, "Entrée").Value;
            return _svc.GetDevices(_company).Single(d => d.Id == id);
        }

        private List<DeviceReport> EveryKindOfReport()
        {
            var reports = new List<DeviceReport>();
            using (ZkSimulator sim = DeviceHardeningTests.Device())
            {
                sim.ClockOffset = TimeSpan.FromMinutes(37);
                ClockDevice dev = Linked(sim.Port);
                _svc.SearchPort = sim.Port;
                reports.Add(_svc.SearchReported(_company, CancellationToken.None).Report);
                reports.Add(_svc.ProbeReported(_company, "127.0.0.1", sim.Port, 0, CancellationToken.None).Report);
                ClockReading read = _svc.ReadDeviceReported(_company, dev, CancellationToken.None);
                Assert.That(read.Ok, Is.True, read.Problem);
                Assert.That(read.Users.Select(u => u.Name), Has.Some.Contains("BENALI"), "the device really holds the employees' names");
                reports.Add(read.Report);
                reports.Add(_svc.SetDeviceClockReported(_company, dev, CancellationToken.None).Report);
                foreach (ZkSimulator.Misbehaviour m in new[] { ZkSimulator.Misbehaviour.DropMidRead, ZkSimulator.Misbehaviour.Garbage })
                {
                    sim.Misbehave = m;
                    reports.Add(_svc.ReadDeviceReported(_company, dev, CancellationToken.None).Report);
                }
                sim.Misbehave = ZkSimulator.Misbehaviour.None;
                sim.Serial = "AEYU198700456";
                reports.Add(_svc.ReadDeviceReported(_company, dev, CancellationToken.None).Report);
            }

            // USB files: a device file, a CSV export with names and amounts, an encrypted one — each named after a person.
            string attlog = Path.Combine(_dir, "BENALI Karim 1_attlog.dat");
            File.WriteAllText(attlog, "10\t2026-11-02 07:55:00\t1\t0\t1\t0\n11\t2026-11-02 07:56:00\t1\t0\t1\t0\n", Encoding.ASCII);
            reports.Add(_svc.ReadFileReported(_company, attlog).Reading.Report);
            string csv = Path.Combine(_dir, "pointage KHELIFI Ahmed novembre.csv");
            File.WriteAllText(csv, "Nom;Prénom;Salaire;Date;Heure\nKHELIFI;Ahmed;48 750,00;02/11/2026;07:55\nBENALI;Karim;61 234,56;02/11/2026;17:02\n", new UTF8Encoding(false));
            reports.Add(_svc.ReadFileReported(_company, csv).Reading.Report);
            string enc = Path.Combine(_dir, "Samira HAMIDI.dat");
            File.WriteAllBytes(enc, Enumerable.Range(0, 400).Select(i => (byte)((i * 37) % 256)).ToArray());
            reports.Add(_svc.ReadFileReported(_company, enc).Reading.Report);
            return reports;
        }

        [Test]
        public void NoReport_EverContainsANameOrAnAmount()
        {
            List<DeviceReport> reports = EveryKindOfReport();
            Assert.That(reports.Count, Is.EqualTo(10));
            List<string> forbidden = Forbidden();
            int checkedReports = 0;
            foreach (DeviceReport r in reports)
            {
                Assert.That(r, Is.Not.Null);
                Assert.That(r.SavedText, Is.Not.Null.And.Not.Empty);
                Assert.That(File.Exists(r.SavedPath), Is.True, "saved on this PC");
                string onDisk = File.ReadAllText(r.SavedPath);
                Assert.That(onDisk, Is.EqualTo(r.SavedText), "what is copied / sent is exactly what is saved");
                List<string> leaks = Leaks(onDisk, forbidden);
                Assert.That(leaks, Is.Empty, r.Kind + "/" + r.Outcome + " leaks:" + Environment.NewLine + string.Join(Environment.NewLine, leaks));
                Assert.That(onDisk.Length, Is.LessThan(64 * 1024), "a few kilobytes");
                checkedReports++;
            }
            Assert.That(checkedReports, Is.EqualTo(10));
            // And what IS there: the technical truth.
            DeviceReport read = reports[2];
            Assert.That(read.Model, Is.EqualTo("MB360"));
            Assert.That(read.Firmware, Is.EqualTo("Ver 6.60 Sim 2026"));
            Assert.That(read.Serial, Is.EqualTo("CKUH204560123"));
            Assert.That(read.UsersRead, Is.EqualTo(5));
            Assert.That(read.PunchesRead, Is.EqualTo(50));
            Assert.That(read.ClockOffsetMinutes, Is.InRange(36, 38));
            Assert.That(read.Names.Latin, Is.EqualTo(4));
            Assert.That(read.Names.Arabic, Is.EqualTo(1));
            Assert.That(read.Names.Samples, Has.Some.EqualTo("BE·12"));
            Assert.That(read.ProgramVersion, Is.Not.Null);
            Assert.That(read.WindowsVersion, Does.Contain("Windows"));
            DeviceReport csvReport = reports[8];
            Assert.That(csvReport.File.Name, Does.Contain("pointage").And.Contain(".csv"));
            Assert.That(csvReport.File.FirstLineShape, Is.EqualTo("Aaa;Aaaaaa;Aaaaaaa;Aaaa;Aaaaa"));
            Assert.That(reports[9].File.Format, Is.EqualTo("encrypted"));
            Assert.That(reports[7].File.Format, Is.EqualTo("zk_attlog"));
            Assert.That(reports[7].File.Recognised, Is.True);
        }

        [Test]
        public void AnErrorCarryingANamePathAndAmount_IsCleaned()
        {
            var ex = new InvalidDataException("Ligne 'BENALI Karim' : salaire 61 234,56 refusé dans C:\\Users\\Karim\\Desktop\\paie BENALI.xlsx (اسم خليفي)");
            string line = DeviceReports.Error("file", ex);
            var r = new DeviceReport { Kind = "file", Outcome = "file_not_understood" };
            r.Errors.Add(line);
            string text = DeviceReports.ToText(r, new[] { "BENALI Karim" });
            List<string> leaks = Leaks(text, Forbidden());
            Assert.That(leaks, Is.Empty, string.Join(Environment.NewLine, leaks));
            Assert.That(text, Does.Contain("System.IO.InvalidDataException"), "the technical detail stays");
        }

        [Test]
        public void TheLastNet_ScrubsADeviceName_WhereverItWouldAppear()
        {
            var r = new DeviceReport { Kind = "read", Model = "MEZIANE-K40" };
            r.Errors.Add("something about Nabil");
            string text = DeviceReports.ToText(r, new[] { "MEZIANE Nabil" });
            Assert.That(text, Does.Not.Contain("MEZIANE").And.Not.Contain("Nabil"));
            Assert.That(text, Does.Contain("ME·7"));
        }

        // ------------------------------------------------------------------ Part 4 — sending (only on « Envoyer »)

        private static (HttpListener L, string Url) Listen(Func<HttpListenerContext, Task> handle)
        {
            for (int i = 0; i < 20; i++)
            {
                int port = new Random().Next(30000, 60000);
                var l = new HttpListener();
                l.Prefixes.Add("http://127.0.0.1:" + port + "/");
                try { l.Start(); }
                catch (HttpListenerException) { continue; }
                Task.Run(async () =>
                {
                    while (l.IsListening)
                    {
                        HttpListenerContext c;
                        try { c = await l.GetContextAsync(); } catch { return; }
                        _ = Task.Run(() => handle(c));
                    }
                });
                return (l, "http://127.0.0.1:" + port + "/device-report");
            }
            throw new InvalidOperationException("no free port");
        }

        [Test]
        public void Sending_Works_AndCarriesOnlyTheReport()
        {
            string received = null;
            var (l, url) = Listen(async c =>
            {
                using (var sr = new StreamReader(c.Request.InputStream)) received = await sr.ReadToEndAsync();
                c.Response.StatusCode = 201;
                c.Response.Close();
            });
            using (l)
            {
                var r = new DeviceReport { Kind = "read", Outcome = "busy", Model = "MB360" };
                string text = DeviceReports.ToText(r);
                var sender = new DeviceReportSender(url, "anon", () => "PAY-AAAA-BBBB-CCCC", () => "dev-1");
                Assert.That(sender.SendAsync(r, text).Result, Is.True);
                JObject body = JObject.Parse(received);
                Assert.That((string)body["kind"], Is.EqualTo("read"));
                Assert.That((string)body["report"]["model"], Is.EqualTo("MB360"));
                Assert.That(received.Length, Is.LessThan(64 * 1024));
            }
        }

        [Test]
        public void Sending_Fails_Calmly_WhenTheServerIsMissing_Slow_OrRefuses()
        {
            var r = new DeviceReport { Kind = "read", Outcome = "busy" };
            string text = DeviceReports.ToText(r);

            var (l404, url404) = Listen(c => { c.Response.StatusCode = 404; c.Response.Close(); return Task.CompletedTask; });
            using (l404) Assert.That(new DeviceReportSender(url404, "anon").SendAsync(r, text).Result, Is.False, "not deployed yet");

            var (lSlow, urlSlow) = Listen(async c => { await Task.Delay(15000); try { c.Response.Close(); } catch { } });
            using (lSlow)
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                Assert.That(new DeviceReportSender(urlSlow, "anon") { Timeout = TimeSpan.FromSeconds(1) }.SendAsync(r, text).Result, Is.False);
                Assert.That(sw.ElapsedMilliseconds, Is.LessThan(4000), "never waits long");
            }

            Assert.That(new DeviceReportSender("http://127.0.0.1:1/device-report", "anon").SendAsync(r, text).Result, Is.False, "nothing listening");
            Assert.That(new DeviceReportSender(null, null).SendAsync(r, text).Result, Is.False, "not configured");
        }
    }
}
