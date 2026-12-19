using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using NUnit.Framework;
using OptiPaie.Core.TimeClock;
using OptiPaie.Services.TimeClock;

namespace OptiPaie.Tests
{
    /// <summary>
    /// 1.57.0 Part 12 — matching device names to employees on a set of real-shaped Algerian names.
    /// THE NUMBER THAT MATTERS: wrong automatic matches = 0. A wrong automatic match sends one worker's
    /// attendance to another worker's payslip; a question to the user costs one click.
    /// </summary>
    [TestFixture]
    public class NameMatchingTests
    {
        private static NameMatcher.Person P(long id, string lastFr, string firstFr, string lastAr, string firstAr, bool active = true) =>
            new NameMatcher.Person { Id = id, LastFr = lastFr, FirstFr = firstFr, LastAr = lastAr, FirstAr = firstAr, Active = active };

        /// <summary>48 employees. Ids 1..48 = the matricule shown in the app, so device numbers DO collide with them.</summary>
        internal static List<NameMatcher.Person> Roster() => new List<NameMatcher.Person>
        {
            P(1, "BENALI", "Mohamed", "بن علي", "محمد"),
            P(2, "BENALI", "Karim", "بن علي", "كريم"),
            P(3, "BENALI", "Amina", "بن علي", "أمينة"),
            P(4, "BENALI", "Youcef", "بن علي", "يوسف"),
            P(5, "BENALI", "Sofiane", "بن علي", "سفيان"),
            P(6, "BOUZID", "Mohammed", "بوزيد", "محمد"),
            P(7, "MEZIANE", "Nabil", "مزيان", "نبيل"),
            P(8, "MEZIANE", "Nabil", "مزيان", "نبيل"),
            P(9, "KHELIFI", "Ahmed", "خليفي", "أحمد"),
            P(10, "KHELIFI", "Abdelkader", "خليفي", "عبد القادر"),
            P(11, null, null, "زروقي", "عبد القادر"),
            P(12, null, null, "حمادي", "فاطمة الزهراء"),
            P(13, "AÏT AHMED", "Saïd", "آيت أحمد", "سعيد"),
            P(14, "M'BAREK", "Lakhdar", "مبارك", "لخضر"),
            P(15, "HAMMOUDI", "Rachid", "حمودي", "رشيد"),
            P(16, "BENNACER", "Leïla", "بن ناصر", "ليلى"),
            P(17, "BOUMEDIENE", "Abdelkrim", "بومدين", "عبد الكريم"),
            P(18, "BOUMEDIENE", "Abdelkader", "بومدين", "عبد القادر"),
            P(19, "BELKACEM", "Djamel", "بلقاسم", "جمال"),
            P(20, "CHERIF", "Ouahiba", "شريف", "وهيبة"),
            P(21, "TCHOUAR", "Mourad", "تشوار", "مراد"),
            P(22, "GHERBI", "Khadidja", "غربي", "خديجة"),
            P(23, "DJEBBAR", "Nassima", "جبار", "نسيمة"),
            P(24, "SAADI", "Hocine", "سعدي", "حسين"),
            P(25, "OULD ALI", "Samir", "ولد علي", "سمير"),
            P(26, "BEN YOUCEF", "Imène", "بن يوسف", "إيمان"),
            P(27, "LAKHAL", "Zineb", "لكحل", "زينب"),
            P(28, "HADJ AISSA", "Boualem", "حاج عيسى", "بوعلام"),
            P(29, "BOUDIAF", "Mustapha", "بوضياف", "مصطفى"),
            P(30, "TALEB", "Yasmine", "طالب", "ياسمين"),
            P(31, "MANSOURI", "Walid", "منصوري", "وليد"),
            P(32, "ZITOUNI", "Farid", "زيتوني", "فريد"),
            P(33, "REZKI", "Nour El Houda", "رزقي", "نور الهدى"),
            P(34, "AMRANI", "Toufik", "عمراني", "توفيق"),
            P(35, "SLIMANI", "Hakim", "سليماني", "حكيم"),
            P(36, "FERHAT", "Lynda", "فرحات", "ليندة"),
            P(37, "BELHADJ", "Abderrahmane", "بلحاج", "عبد الرحمن"),
            P(38, "CHAOUCHE", "Redouane", "شاوش", "رضوان"),
            P(39, "KADDOUR", "Meriem", "قدور", "مريم"),
            P(40, "ZEGHOUDI", "Amar", "زغودي", "عمار"),
            P(41, "BRAHIMI", "Selma", "براهيمي", "سلمى"),
            P(42, "GUEDDOUDA", "Salim", "قدودة", "سليم"),
            P(43, "OUARDI", "Kamel", "وردي", "كمال"),
            P(44, "HAMIDI", "Sara", "حميدي", "سارة", active: false),
            P(45, "NAIT", "Djaffar", "نايت", "جعفر"),
            P(46, "BOUCHAMA", "Lamia", "بوشامة", "لمياء"),
            P(47, "MEKKI", "Abdelaziz", "مكي", "عبد العزيز"),
            P(48, "DAHMANI", "Chafia", "دحماني", "شافية"),
        };

        internal sealed class Case
        {
            public string Source, Number, Name, Kind;
            /// <summary>The person this really is (null = not an employee / cannot be known from the name).</summary>
            public long? Truth;
            public Case(string source, string number, string name, long? truth, string kind) { Source = source; Number = number; Name = name; Truth = truth; Kind = kind; }
        }

        /// <summary>Four doors (sn:A main 72-byte, sn:B second site, sn:C old device, sn:D 28-byte device keeping 8 letters) + one USB file.</summary>
        internal static List<Case> Cases() => new List<Case>
        {
            // exact, reversed, case — five employees share the surname BENALI
            new Case("sn:A", "101", "BENALI MOHAMED", 1, "same surname ×5"),
            new Case("sn:A", "102", "KARIM BENALI", 2, "reversed + same surname ×5"),
            new Case("sn:A", "103", "Benali Amina", 3, "same surname ×5"),
            new Case("sn:A", "104", "BENALI YOUSSEF", 4, "transliteration + same surname ×5"),
            new Case("sn:A", "105", "BENALI", 5, "surname only, shared by 5"),
            new Case("sn:D", "106", "BENALI S", 5, "truncated to 8 + same surname ×5"),
            new Case("sn:D", "1", "BENALI M", 1, "truncated to 8 + number collides with the matricule"),
            // one person written four ways, on four doors
            new Case("sn:A", "107", "BOUZID MOHAMED", 6, "same person 4 ways (1)"),
            new Case("sn:B", "7", "MOHAMMAD BOUZID", 6, "same person 4 ways (2) + number = another matricule"),
            new Case("sn:C", "233", "BOUZID MUHAMMAD", 6, "same person 4 ways (3)"),
            new Case("file:usb", "6", "Bouzid Mohammed", 6, "same person 4 ways (4) + number = matricule"),
            // a device name matching two employees equally
            new Case("sn:A", "108", "MEZIANE NABIL", 7, "two employees with the same name"),
            new Case("sn:A", "109", "KHELIFI A", 9, "matches two equally (Ahmed / Abdelkader)"),
            new Case("sn:A", "110", "KHELIFI ABDELKADER", 10, "exact"),
            new Case("sn:A", "117", "BOUMEDIENE ABDELK", 17, "truncated: matches two equally"),
            new Case("sn:A", "118", "BOUMEDIENE ABDELKR", 17, "truncated: one fits"),
            // employees recorded only in Arabic
            new Case("sn:A", "111", "ZERROUKI ABDELKADER", 11, "device Latin vs Arabic record"),
            new Case("sn:A", "112", "HAMMADI FATMA ZOHRA", 12, "device Latin vs Arabic record (article)"),
            new Case("sn:B", "151", "زروقي عبد القادر", 11, "Arabic on device, Arabic record"),
            // Arabic typed on the device
            new Case("sn:B", "149", "بن علي كريم", 2, "Arabic on device"),
            new Case("sn:B", "150", "خديجة غربي", 22, "Arabic on device, reversed"),
            new Case("sn:B", "952", "سليماني حكيم", 35, "Arabic on device"),
            new Case("sn:B", "953", "منصوري", 31, "Arabic on device, surname only"),
            // accents, apostrophes, hyphens
            new Case("sn:A", "113", "AIT AHMED SAID", 13, "accents"),
            new Case("sn:A", "114", "MBAREK LAKHDAR", 14, "apostrophe"),
            new Case("sn:A", "125", "OULD-ALI SAMIR", 25, "hyphen"),
            new Case("sn:A", "126", "BENYOUCEF IMENE", 26, "space removed + accent"),
            new Case("sn:B", "526", "BEN YOUSSEF IMANE", 26, "transliteration"),
            // doubled letters
            new Case("sn:A", "115", "HAMOUDI RACHID", 15, "doubled letter"),
            new Case("sn:A", "116", "BENACER LEILA", 16, "doubled letter + accent"),
            new Case("sn:B", "316", "BENASSER LEILA", 16, "transliteration"),
            new Case("sn:A", "139", "KADOUR MERIEM", 39, "doubled letter"),
            new Case("sn:A", "140", "ZEGHOUDI AMMAR", 40, "doubled letter"),
            new Case("sn:A", "142", "GUEDOUDA SALIM", 42, "doubled letter"),
            new Case("sn:A", "145", "NAIT DJAFAR", 45, "doubled letter"),
            new Case("sn:A", "147", "MEKI ABDELAZIZ", 47, "doubled letter"),
            // transliteration variants
            new Case("sn:A", "119", "BELGACEM DJAMEL", 19, "transliteration Q/G"),
            new Case("sn:A", "120", "CHERIF WAHIBA", 20, "transliteration OU/W"),
            new Case("sn:A", "121", "TCHOUAR MOURAD", 21, "exact"),
            new Case("sn:B", "421", "CHOUAR MOURAD", 21, "transliteration TCH/CH"),
            new Case("sn:A", "122", "GHARBI KHADIDJA", 22, "transliteration"),
            new Case("sn:A", "123", "DJABBAR NASSIMA", 23, "transliteration"),
            new Case("sn:A", "124", "SAADI HOUCINE", 24, "transliteration"),
            new Case("sn:A", "129", "BOUDIAF MOSTEFA", 29, "transliteration"),
            new Case("sn:A", "130", "TALEB YASMINA", 30, "transliteration"),
            new Case("sn:A", "136", "FERHAT LINDA", 36, "transliteration Y/I"),
            new Case("sn:C", "838", "CHAOUCH RIDOUANE", 38, "transliteration"),
            new Case("sn:A", "141", "BRAHIMI SALMA", 41, "transliteration"),
            new Case("sn:B", "742", "KEDDOUDA SALIM", 42, "transliteration G/K"),
            new Case("sn:A", "143", "WARDI KAMEL", 43, "transliteration OU/W"),
            // reversed order
            new Case("sn:A", "128", "BOUALEM HADJ AISSA", 28, "reversed"),
            new Case("sn:A", "137", "ABDERRAHMANE BELHADJ", 37, "reversed"),
            // plain exact, with and without a colliding number
            new Case("sn:A", "27", "LAKHAL ZINEB", 27, "number = matricule, same name"),
            new Case("sn:A", "48", "DAHMANI CHAFIA", 48, "number = matricule, same name"),
            new Case("sn:C", "3", "BENALI KARIM", 2, "number = ANOTHER employee's matricule"),
            new Case("sn:A", "131", "MANSOURI WALID", 31, "exact"),
            new Case("sn:A", "132", "ZITOUNI FARID", 32, "exact"),
            new Case("sn:A", "133", "REZKI NOUR EL HOUDA", 33, "exact, three words"),
            new Case("sn:B", "633", "REZKI NOURELHOUDA", 33, "spaces removed"),
            new Case("sn:A", "134", "AMRANI TOUFIK", 34, "exact"),
            new Case("sn:A", "135", "SLIMANI HAKIM", 35, "exact"),
            new Case("sn:A", "138", "CHAOUCHE REDOUANE", 38, "exact"),
            new Case("sn:A", "146", "BOUCHAMA LAMIA", 46, "exact"),
            // truncation (24-character and 8-character devices)
            new Case("sn:D", "231", "MANSOURI", 31, "truncated to 8 = surname only"),
            new Case("sn:D", "234", "AMRANI T", 34, "truncated to 8"),
            new Case("sn:D", "236", "FERHAT L", 36, "truncated to 8"),
            new Case("sn:C", "237", "BELHADJ ABDERRAHM", 37, "truncated to 17"),
            // not employees / not knowable
            new Case("sn:A", "144", "HAMIDI SARA", null, "left the company (inactive employee)"),
            new Case("sn:A", "153", "ADMIN", null, "non-employee"),
            new Case("sn:A", "154", "TEST", null, "non-employee"),
            new Case("sn:A", "155", "", null, "no name on the device"),
            new Case("sn:A", "156", "VISITEUR 1", null, "non-employee"),
            new Case("sn:A", "157", "SECURITE NUIT", null, "non-employee"),
            new Case("sn:A", "158", "FEMME MENAGE", null, "non-employee"),
            new Case("sn:A", "159", "MOHAMED", null, "first name only (two Mohameds)"),
            new Case("sn:A", "160", "YACINE BOUKHARI", null, "not on the payroll"),
            new Case("sn:A", "161", "BENALI MOURAD", null, "shares the surname, not an employee"),
        };

        internal sealed class Outcome
        {
            public Case Case;
            public MatchVerdict Verdict;
            public bool WrongAutomatic => Verdict.IsAutomatic && Verdict.EmployeeId != Case.Truth;
            public bool WrongProposal => Verdict.Level == MatchLevel.Likely && Verdict.EmployeeId.HasValue && Verdict.EmployeeId != Case.Truth;
        }

        internal static List<Outcome> RunAll(List<ClockLink> links = null, NameMatcher.Learned learned = null)
        {
            var matcher = new NameMatcher(Roster(), links ?? new List<ClockLink>(), learned ?? new NameMatcher.Learned());
            var all = new List<Outcome>();
            foreach (var bySource in Cases().GroupBy(c => c.Source))
            {
                var users = bySource.Select(c => new ClockUser { Number = c.Number, Name = c.Name }).ToList();
                List<MatchVerdict> verdicts = matcher.MatchAll(bySource.Key, users);
                all.AddRange(bySource.Zip(verdicts, (c, v) => new Outcome { Case = c, Verdict = v }));
            }
            return all;
        }

        [Test]
        public void TheSet_HasAtLeast60Names_CoveringEveryKind()
        {
            List<Case> cases = Cases();
            Assert.That(cases.Count, Is.GreaterThanOrEqualTo(60));
            foreach (string kind in new[] { "truncated", "Arabic record", "transliteration", "reversed", "accent", "doubled", "same surname ×5", "4 ways", "matches two equally", "Arabic on device", "non-employee" })
                Assert.That(cases.Any(c => c.Kind.Contains(kind)), Is.True, "missing kind: " + kind);
            Assert.That(cases.Count(c => c.Truth == 6), Is.EqualTo(4), "the same person written four ways");
            Assert.That(Roster().Count(p => p.LastFr == "BENALI"), Is.EqualTo(5), "five employees share a surname");
        }

        [Test]
        public void ZeroWrongAutomaticMatches_AndTheTableIsReported()
        {
            List<Outcome> all = RunAll();
            var wrong = all.Where(o => o.WrongAutomatic).ToList();
            string table = Report(all);
            TestContext.Out.WriteLine(table);
            File.WriteAllText(Path.Combine(TestContext.CurrentContext.WorkDirectory, "matching-table-1.57.0.md"), table, Encoding.UTF8);

            Assert.That(wrong.Select(o => o.Case.Name + " -> " + o.Verdict.EmployeeId), Is.Empty, "WRONG AUTOMATIC MATCHES MUST BE ZERO");
            Assert.That(all.Where(o => o.WrongProposal).Select(o => o.Case.Name + " -> " + o.Verdict.EmployeeId), Is.Empty, "a level-3 proposal is never wrong on this set either");
        }

        [Test]
        public void SafetyCases_AlwaysAsk()
        {
            Dictionary<string, Outcome> by = RunAll().ToDictionary(o => o.Case.Source + "|" + o.Case.Number);
            // A near-tie is always level 4.
            foreach (string key in new[] { "sn:A|108", "sn:A|109", "sn:A|117", "sn:A|105", "sn:A|159" })
                Assert.That(by[key].Verdict.Level, Is.EqualTo(MatchLevel.Ambiguous), key);
            // A number pointing to another employee than the name: ask.
            Assert.That(by["sn:C|3"].Verdict.Level, Is.EqualTo(MatchLevel.Ambiguous));
            Assert.That(by["sn:C|3"].Verdict.Reason, Is.EqualTo(MatchReason.NumberButOtherName));
            Assert.That(by["sn:B|7"].Verdict.Level, Is.EqualTo(MatchLevel.Ambiguous));
            // Non-employees and the employee who left: never matched by themselves.
            foreach (Outcome o in by.Values.Where(x => x.Case.Truth == null))
                Assert.That(o.Verdict.IsAutomatic || o.Verdict.Level == MatchLevel.Likely, Is.False, o.Case.Name);
            // The number agreeing with the name is certain.
            Assert.That(by["sn:A|27"].Verdict.Level, Is.EqualTo(MatchLevel.Certain));
            Assert.That(by["file:usb|6"].Verdict.Level, Is.EqualTo(MatchLevel.Certain));
        }

        [Test]
        public void Level3_IsProposedOnlyWithExactlyOneCloseCandidate()
        {
            foreach (Outcome o in RunAll().Where(x => x.Verdict.Level == MatchLevel.Likely))
                Assert.That(o.Verdict.Candidates.Count(c => c.Score >= NameMatcher.Close), Is.EqualTo(1), o.Case.Name);
        }

        /// <summary>Found by the 1.57.0 harness: « BRAHIMI IMANE » (a doubled letter across the space) was only proposed.</summary>
        [Test]
        public void ADoubledLetterAcrossTheSpace_StaysAnExactName()
        {
            var roster = new List<NameMatcher.Person>
            {
                new NameMatcher.Person { Id = 1, LastFr = "BRAHIMI", FirstFr = "Imane" },
                new NameMatcher.Person { Id = 2, LastFr = "SAIDI", FirstFr = "Ilyes" },
                new NameMatcher.Person { Id = 3, LastFr = "BRAHIM", FirstFr = "Imane" } // the trap: merged, both read BRAHIMIMANE
            };
            var m = new NameMatcher(roster, new List<ClockLink>(), new NameMatcher.Learned());
            MatchVerdict a = m.Match("sn:A", new ClockUser { Number = "900", Name = "SAIDI ILYES" });
            Assert.That(a.IsAutomatic && a.EmployeeId == 2, Is.True, a.Level + "/" + a.Reason);
            MatchVerdict b = m.Match("sn:A", new ClockUser { Number = "901", Name = "BRAHIMI IMANE" });
            Assert.That(b.IsAutomatic, Is.False, "two employees read the same once merged: the user chooses");
        }

        [Test]
        public void TwoDeviceUsers_NeverLandOnTheSameEmployeeByThemselves()
        {
            var matcher = new NameMatcher(Roster(), new List<ClockLink>(), new NameMatcher.Learned());
            var users = new List<ClockUser>
            {
                new ClockUser { Number = "500", Name = "SLIMANI HAKIM" },
                new ClockUser { Number = "501", Name = "SLIMANI HAKIM" }, // enrolled twice
            };
            List<MatchVerdict> v = matcher.MatchAll("sn:A", users);
            Assert.That(v.All(x => x.Level == MatchLevel.Ambiguous && !x.EmployeeId.HasValue), Is.True);
        }

        [Test]
        public void LearnsForEver_TheLinkByNumber_TheTruncationLength_AndTheSpelling()
        {
            List<NameMatcher.Person> roster = Roster();
            var learned = new NameMatcher.Learned();
            var links = new List<ClockLink>();

            // 1. The user confirms « BOUMEDIENE ABDELKR » (17 letters cut) = employee 17.
            var cut = new ClockUser { Number = "118", Name = "BOUMEDIENE ABDELKR" };
            NameMatcher.Learn(learned, "sn:A", cut, roster.First(p => p.Id == 17));
            links.Add(new ClockLink { SourceKey = "sn:A", UserNumber = "118", DeviceName = cut.Name, EmployeeId = 17, ByUser = true });
            Assert.That(learned.CutLength["sn:A"], Is.EqualTo(cut.Name.Length));

            var m = new NameMatcher(roster, links, learned);
            // the same device user next month: certain, by its number
            Assert.That(m.Match("sn:A", cut).Level, Is.EqualTo(MatchLevel.Certain));
            // another name cut at the same length on the same device: recognised, but ASKED (1.64.4 - a cut name is never linked by itself)
            MatchVerdict other = m.Match("sn:A", new ClockUser { Number = "237", Name = "BELHADJ ABDERRAHMA" });
            Assert.That(other.Reason, Is.EqualTo(MatchReason.TruncatedLearned));
            Assert.That(other.IsAutomatic, Is.False);
            Assert.That(other.Level, Is.EqualTo(MatchLevel.Likely));
            Assert.That(other.EmployeeId, Is.EqualTo(37));

            // 2. The user confirms « BELGACEM DJAMEL » = BELKACEM Djamel: the spelling is learned word by word.
            var g = new ClockUser { Number = "119", Name = "BELGACEM DJAMEL" };
            NameMatcher.Learn(learned, "sn:A", g, roster.First(p => p.Id == 19));
            Assert.That(learned.Pairs.Any(p => p[0] == "BELGACEM" && p[1] == "BELKACEM"), Is.True);
            m = new NameMatcher(roster, links, learned);
            MatchVerdict again = m.Match("sn:B", new ClockUser { Number = "919", Name = "DJAMEL BELGACEM" });
            Assert.That(again.Reason, Is.EqualTo(MatchReason.SpellingLearned));
            Assert.That(again.EmployeeId, Is.EqualTo(19));

            // 3. Ignored for ever, until undone.
            links.Add(new ClockLink { SourceKey = "sn:A", UserNumber = "153", DeviceName = "ADMIN", Ignored = true, ByUser = true });
            m = new NameMatcher(roster, links, learned);
            Assert.That(m.Match("sn:A", new ClockUser { Number = "153", Name = "ADMIN" }).Ignored, Is.True);

            // 4. The device was reset and renumbered everyone: the confirmed name pair still finds the person.
            MatchVerdict renumbered = m.Match("sn:A", new ClockUser { Number = "9001", Name = "BOUMEDIENE ABDELKR" });
            Assert.That(renumbered.EmployeeId, Is.EqualTo(17));
            Assert.That(renumbered.Reason, Is.EqualTo(MatchReason.SameNamePairConfirmed));
            Assert.That(renumbered.IsAutomatic, Is.False, "the name is cut: asked again under its new number");
        }

        /// <summary>
        /// Audit 2026-12-09: once one cut name was confirmed, « BOUZIDI MOHAMED AMI » (a night guard, BOUZIDI Mohamed
        /// Amir, not on the payroll) was linked by itself to the employee BOUZIDI Mohamed Amine. 1.64.4: whatever else
        /// agrees - learned length, same number, same badge, another door, an old automatic link - a cut name is asked.
        /// </summary>
        [Test]
        public void ACutName_IsNeverLinkedByItself_WhateverElseAgrees()
        {
            var roster = new List<NameMatcher.Person>
            {
                P(12, "BOUZIDI", "Mohamed Amine", "بوزيدي", "محمد أمين"),
                P(13, "BELHADJ", "Abderrahmane", "بلحاج", "عبد الرحمن"),
                P(14, null, null, "بوزيدي", "عبد الرحمن"),
            };
            const string cut = "BOUZIDI MOHAMED AMI";
            var learned = new NameMatcher.Learned();
            NameMatcher.Learn(learned, "sn:A", new ClockUser { Number = "40", Name = "BELHADJ ABDERRAHMAN" }, roster[1]);
            Assert.That(learned.CutLength["sn:A"], Is.EqualTo(cut.Length), "the trap is set: same cut length");

            ClockLink L(string door, string n, bool byUser, string card = null) => new ClockLink { SourceKey = door, UserNumber = n, DeviceName = cut, EmployeeId = 12, ByUser = byUser, Card = card };
            void Asks(string why, MatchVerdict v)
            {
                Assert.That(v.IsAutomatic, Is.False, why);
                Assert.That(v.Level, Is.EqualTo(MatchLevel.Likely), why);
                Assert.That(v.EmployeeId, Is.EqualTo(12), why + ": proposed, one click");
            }
            var none = new List<ClockLink>();
            Asks("learned cut length", new NameMatcher(roster, none, learned).Match("sn:A", new ClockUser { Number = "900", Name = cut }));
            Asks("same number as the employee", new NameMatcher(roster, none, learned).Match("sn:A", new ClockUser { Number = "12", Name = cut }));
            Asks("same badge", new NameMatcher(roster, new List<ClockLink> { L("sn:B", "7", true, "998877") }, learned).Match("sn:A", new ClockUser { Number = "900", Name = cut, Card = "998877" }));
            Asks("same number and name on another door", new NameMatcher(roster, new List<ClockLink> { L("sn:B", "900", true) }, learned).Match("sn:A", new ClockUser { Number = "900", Name = cut }));
            Asks("the same cut name confirmed under another number", new NameMatcher(roster, new List<ClockLink> { L("sn:B", "7", true) }, learned).Match("sn:A", new ClockUser { Number = "900", Name = cut }));
            Asks("linked by itself by an earlier version", new NameMatcher(roster, new List<ClockLink> { L("sn:A", "900", false) }, learned).Match("sn:A", new ClockUser { Number = "900", Name = cut }));
            // Arabic cut on the device, and a cut Latin name against a record kept only in Arabic, with the same number.
            Assert.That(new NameMatcher(roster, none, learned).Match("sn:A", new ClockUser { Number = "12", Name = "بوزيدي محمد أم" }).IsAutomatic, Is.False);
            Assert.That(new NameMatcher(roster, none, learned).Match("sn:A", new ClockUser { Number = "14", Name = "BOUZIDI ABDERRAH" }).IsAutomatic, Is.False);

            // Confirmed by a person for THIS number: followed, never asked again.
            MatchVerdict ok = new NameMatcher(roster, new List<ClockLink> { L("sn:A", "900", true) }, learned).Match("sn:A", new ClockUser { Number = "900", Name = cut });
            Assert.That(ok.Level, Is.EqualTo(MatchLevel.Certain));
            // A full name is still linked by itself.
            Assert.That(new NameMatcher(roster, none, learned).Match("sn:A", new ClockUser { Number = "900", Name = "BOUZIDI MOHAMED AMINE" }).IsAutomatic, Is.True);
        }

        [Test]
        public void OnTheWholeSet_NoCutNameIsAutomatic()
        {
            var learned = new NameMatcher.Learned();
            foreach (string door in new[] { "sn:A", "sn:B", "sn:C", "sn:D" }) learned.CutLength[door] = door == "sn:D" ? 8 : 17;
            foreach (Outcome o in RunAll(null, learned).Where(x => x.Case.Kind.Contains("truncated")))
                Assert.That(o.Verdict.IsAutomatic, Is.False, o.Case.Name + " " + o.Verdict.Reason);
        }

        [Test]
        public void ReCheckBeforeEveryImport_ALinkToAnEmployeeWhoLeft_IsAskedAgain()
        {
            List<NameMatcher.Person> roster = Roster();
            var links = new List<ClockLink> { new ClockLink { SourceKey = "sn:A", UserNumber = "144", DeviceName = "HAMIDI SARA", EmployeeId = 44, ByUser = true } };
            var m = new NameMatcher(roster.Where(p => p.Active).ToList(), links, new NameMatcher.Learned());
            MatchVerdict v = m.Match("sn:A", new ClockUser { Number = "144", Name = "HAMIDI SARA" });
            Assert.That(v.IsAutomatic, Is.False, "the employee left: the old link does not carry punches by itself");
        }

        [Test]
        public void TheRefusalSentence_IsExact()
        {
            Assert.That(NameMatcher.RefusalSentence("fr"), Is.EqualTo("Nous n'avons pas rapproché celui-ci automatiquement, car une erreur ici enverrait le pointage d'un salarié sur la fiche de paie d'un autre salarié."));
            Assert.That(NameMatcher.RefusalSentence("ar"), Does.Contain("لم نربط"));
        }

        // ------------------------------------------------------------------ report

        internal static string Report(List<Outcome> all)
        {
            var sb = new StringBuilder();
            int n = all.Count;
            int l1 = all.Count(o => o.Verdict.IsAutomatic && o.Verdict.Level == MatchLevel.Certain);
            int l2 = all.Count(o => o.Verdict.IsAutomatic && o.Verdict.Level == MatchLevel.VeryStrong);
            int l3 = all.Count(o => o.Verdict.Level == MatchLevel.Likely);
            int l4 = all.Count(o => o.Verdict.Level == MatchLevel.Ambiguous && !o.Verdict.Ignored);
            sb.AppendLine("# Matching table — 1.57.0 (" + n + " device names, 48 employees, 5 doors)");
            sb.AppendLine();
            sb.AppendLine("| Result | Count |");
            sb.AppendLine("|---|---|");
            sb.AppendLine("| Level 1 — certain, linked by itself | " + l1 + " |");
            sb.AppendLine("| Level 2 — very strong, linked by itself | " + l2 + " |");
            sb.AppendLine("| Level 3 — likely, proposed (one click to confirm) | " + l3 + " |");
            sb.AppendLine("| Level 4 — the user chooses | " + l4 + " |");
            sb.AppendLine("| **WRONG AUTOMATIC MATCHES** | **" + all.Count(o => o.WrongAutomatic) + "** |");
            sb.AppendLine("| Wrong level-3 proposals | " + all.Count(o => o.WrongProposal) + " |");
            sb.AppendLine("| Questions to the user (level 3 + level 4) | " + (l3 + l4) + " |");
            sb.AppendLine();
            sb.AppendLine("| Door | No. | Device name | Kind | Truth | Level | Result | Reason |");
            sb.AppendLine("|---|---|---|---|---|---|---|---|");
            foreach (Outcome o in all)
            {
                string result = o.Verdict.EmployeeId.HasValue ? "#" + o.Verdict.EmployeeId : "—";
                string mark = o.WrongAutomatic ? " ❌" : o.Verdict.IsAutomatic ? " ✓" : "";
                sb.AppendLine("| " + o.Case.Source + " | " + o.Case.Number + " | " + (o.Case.Name.Length == 0 ? "(empty)" : o.Case.Name) + " | " + o.Case.Kind
                              + " | " + (o.Case.Truth.HasValue ? "#" + o.Case.Truth : "not an employee") + " | L" + (int)o.Verdict.Level
                              + " | " + result + mark + " | " + o.Verdict.Reason + " |");
            }
            return sb.ToString();
        }
    }
}
