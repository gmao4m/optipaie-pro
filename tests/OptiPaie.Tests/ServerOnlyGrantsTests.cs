using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Dapper;
using Newtonsoft.Json;
using NUnit.Framework;
using OptiPaie.Core.Licensing;
using OptiPaie.Data.Context;
using OptiPaie.Data.Licensing;
using OptiPaie.Data.Migrations;
using OptiPaie.Services.Licensing;
using Org.BouncyCastle.Crypto;
using Org.BouncyCastle.Crypto.Generators;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Crypto.Signers;
using Org.BouncyCastle.Security;

namespace OptiPaie.Tests
{
    /// <summary>
    /// 1.56.0 — THE SERVER CAN ONLY GRANT PERMISSION. IT CAN NEVER REMOVE IT.
    /// Real pipeline (LicensingService + Ed25519LicenseVerifier + SqliteLicenseStore on a temp database +
    /// LicenseGrantFile in a temp folder + LicenseGate); the server is either a fake that signs with a
    /// test key, or the REAL HTTP client talking to a local server that fails on purpose.
    /// A lifetime, multi-company licence with three modules is activated first; every test then checks it
    /// is still exactly that — unless the test sends a correctly signed stop for this key and this PC.
    /// </summary>
    [TestFixture]
    public sealed class ServerOnlyGrantsTests
    {
        private const string Key = "PAY-GRNT-0001";
        private const string Device = "DEV-GRANT-1";
        private static readonly string[] ThreeModules = { "payroll", "loans", "attendance" };

        private string _dir;
        private SqliteConnectionFactory _factory;
        private Ed25519PrivateKeyParameters _serverKey, _offlineKey, _strangerKey;
        private LicensingOptions _options;
        private SigningServer _server;
        private DateTime _now = DateTime.UtcNow;
        private string _deviceId = Device;

        [SetUp]
        public void SetUp()
        {
            _dir = Path.Combine(Path.GetTempPath(), "optipaie-grant-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_dir);
            SqliteTypeHandlers.Register();
            _factory = new SqliteConnectionFactory(Path.Combine(_dir, "test.db"));
            using (var c = _factory.CreateOpenConnection()) new MigrationRunner(c).Run();
            _serverKey = NewKey(out string serverHex);
            _offlineKey = NewKey(out string offlineHex);
            _strangerKey = NewKey(out _);
            _options = new LicensingOptions
            {
                ProductKey = "payroll", ActivateUrl = "https://example.invalid/activate", ValidateUrl = "https://example.invalid/validate",
                AnonKey = "anon", PublicKeyHex = serverHex, OfflinePublicKeyHex = offlineHex, AppVersion = "1.56.0"
            };
            _server = new SigningServer(this);
        }

        [TearDown]
        public void TearDown()
        {
            SQLiteConnection.ClearAllPools();
            foreach (string f in Directory.GetFiles(_dir, "*", SearchOption.AllDirectories))
                try { File.SetAttributes(f, FileAttributes.Normal); } catch { }
            try { Directory.Delete(_dir, true); } catch (IOException) { }
        }

        // ---------------------------------------------------------------- building blocks

        private string GrantPath => Path.Combine(_dir, "licence.grant");

        private LicensingService Client(ILicenseBackend backend = null, ILicenseStore store = null, ILocalCipher cipher = null, LicensingOptions options = null)
        {
            LicensingOptions o = options ?? _options;
            return new LicensingService(backend ?? _server, new Ed25519LicenseVerifier(o, new NullLogger()), new Device_(() => _deviceId),
                store ?? new SqliteLicenseStore(_factory), cipher ?? new PlainCipher(), o, new NullLogger(),
                new LicenseGrantFile(new[] { GrantPath }, new NullLogger()), () => _now);
        }

        private LicensingService ActivatedLifetimeMulti()
        {
            LicensingService client = Client();
            LicenseResult r = client.ActivateAsync(Key, "Atlas Groupe", "rh@atlas.dz", CancellationToken.None).GetAwaiter().GetResult();
            Assert.That(r.Kind, Is.EqualTo(LicenseResultKind.Ok), r.Message);
            AssertStillTheSame(client, "right after activation");
            return client;
        }

        private static void AssertStillTheSame(LicensingService client, string when)
        {
            LicenseSnapshot s = client.Current;
            var gate = new LicenseGate(client, new NoTrial());
            Assert.Multiple(() =>
            {
                Assert.That(s.State, Is.EqualTo(LicenseStateKind.Active), when + ": state");
                Assert.That(s.IsUsable, Is.True, when + ": usable");
                Assert.That(s.LicenseKey, Is.EqualTo(Key), when + ": key");
                Assert.That(s.ExpiresAtUtc, Is.Null, when + ": still lifetime");
                Assert.That(s.IsMultiCompany, Is.True, when + ": still multi-company");
                Assert.That(gate.CanAddCompany(25), Is.True, when + ": a 26th company can still be created");
                foreach (string m in ThreeModules) Assert.That(s.Modules, Does.Contain(m), when + ": module " + m);
                Assert.That(gate.IsEnabled(ModuleKeys.Loans) && gate.IsEnabled(ModuleKeys.Attendance), Is.True, when + ": loans + attendance");
            });
        }

        private static void AssertNoFrighteningWords(LicenseResult result, LicensingService client)
        {
            Assert.That(result.Kind, Is.Not.EqualTo(LicenseResultKind.Revoked).And.Not.EqualTo(LicenseResultKind.Suspended)
                .And.Not.EqualTo(LicenseResultKind.InvalidKey).And.Not.EqualTo(LicenseResultKind.DeviceMismatch));
            string report = LicenseScopeChange.RefreshReport(result, client.Current, client.Current);
            foreach (string scary in new[] { "révoqu", "suspend", "invalide", "expir", "restrict", "Upgrade", "<html", "server_error" })
                Assert.That(report, Does.Not.Contain(scary).IgnoreCase, "the customer never reads: " + scary);
        }

        private string StoredToken()
        {
            using (var c = _factory.CreateOpenConnection())
                return c.ExecuteScalar<string>("SELECT SignedToken FROM LicenseState WHERE Id = 1;");
        }

        // ---------------------------------------------------------------- 1. every broken answer = no news

        private static IEnumerable<TestCaseData> BrokenAnswers()
        {
            yield return new TestCaseData("no internet (exception)").SetName("G1_NoInternet");
            yield return new TestCaseData("timeout").SetName("G1_Timeout");
            yield return new TestCaseData("403 restricted").SetName("G1_403");
            yield return new TestCaseData("402 payment required").SetName("G1_402");
            yield return new TestCaseData("404 invalid_key").SetName("G1_404_InvalidKey");
            yield return new TestCaseData("409 device_mismatch").SetName("G1_409_DeviceMismatch");
            yield return new TestCaseData("500 server_error").SetName("G1_500");
            yield return new TestCaseData("503").SetName("G1_503");
            yield return new TestCaseData("200 with no token").SetName("G1_200_NoToken");
            yield return new TestCaseData("200 garbage token").SetName("G1_200_GarbageToken");
            yield return new TestCaseData("200 truncated token").SetName("G1_200_TruncatedToken");
            yield return new TestCaseData("200 revoked signed by a stranger").SetName("G1_RevokedSignedByStranger");
            yield return new TestCaseData("200 revoked unsigned").SetName("G1_RevokedUnsigned");
            yield return new TestCaseData("200 revoked for another PC").SetName("G1_RevokedForAnotherPc");
            yield return new TestCaseData("200 revoked for another product").SetName("G1_RevokedForAnotherProduct");
            yield return new TestCaseData("null answer").SetName("G1_NullAnswer");
            yield return new TestCaseData("error code revoked, unsigned").SetName("G1_ErrorCodeRevoked");
            yield return new TestCaseData("error code suspended, unsigned").SetName("G1_ErrorCodeSuspended");
        }

        [TestCaseSource(nameof(BrokenAnswers))]
        public void G1_EveryBrokenAnswer_IsNoNews_TheLicenceStaysExactlyTheSame(string answer)
        {
            LicensingService client = ActivatedLifetimeMulti();
            string before = StoredToken();
            _server.Next = answer;

            LicenseResult result = client.SynchronizeAsync(CancellationToken.None).GetAwaiter().GetResult();

            AssertStillTheSame(client, answer);
            AssertNoFrighteningWords(result, client);
            Assert.That(StoredToken(), Is.EqualTo(before), "the stored licence was not touched");
            AssertStillTheSame(Client(), answer + ", after a restart");
        }

        // ---------------------------------------------------------------- 2. signed, but grants less = ignored

        private static IEnumerable<TestCaseData> NarrowerSignedAnswers()
        {
            yield return new TestCaseData("mono").SetName("G2_SignedMonoInsteadOfMulti");
            yield return new TestCaseData("annual").SetName("G2_SignedEndDateInsteadOfLifetime");
            yield return new TestCaseData("fewer modules").SetName("G2_SignedFewerModules");
            yield return new TestCaseData("status expired").SetName("G2_SignedStatusExpired");
            yield return new TestCaseData("status pending").SetName("G2_SignedStatusPending");
            yield return new TestCaseData("status empty").SetName("G2_SignedStatusEmpty");
            yield return new TestCaseData("already ended").SetName("G2_SignedEndDateInThePast");
        }

        [TestCaseSource(nameof(NarrowerSignedAnswers))]
        public void G2_ACorrectlySignedAnswerThatGrantsLess_IsIgnored(string answer)
        {
            LicensingService client = ActivatedLifetimeMulti();
            string before = StoredToken();
            _server.Next = answer;

            LicenseResult result = client.SynchronizeAsync(CancellationToken.None).GetAwaiter().GetResult();

            AssertStillTheSame(client, answer);
            AssertNoFrighteningWords(result, client);
            Assert.That(StoredToken(), Is.EqualTo(before));
            AssertStillTheSame(Client(), answer + ", after a restart");
        }

        [Test]
        public void G3_ACorrectlySignedAnswerThatGrantsMore_IsTaken()
        {
            LicensingService client = ActivatedLifetimeMulti();
            _server.Modules = ThreeModules.Concat(new[] { "performance" }).ToArray();
            client.SynchronizeAsync(CancellationToken.None).GetAwaiter().GetResult();
            Assert.That(client.Current.Modules, Does.Contain("performance"));
            AssertStillTheSame(client, "after a wider grant");
            Assert.That(Client().Current.Modules, Does.Contain("performance"), "kept after a restart");
        }

        // ---------------------------------------------------------------- 3. the ONLY stop: signed, same key, same PC

        [TestCase("revoked", LicenseStateKind.Revoked)]
        [TestCase("suspended", LicenseStateKind.Suspended)]
        public void G4_ACorrectlySignedStop_ForThisKeyAndThisPc_StopsIt_AndAnUndoRestoresIt(string status, LicenseStateKind expected)
        {
            LicensingService client = ActivatedLifetimeMulti();
            _server.Next = "signed " + status;
            LicenseResult r = client.SynchronizeAsync(CancellationToken.None).GetAwaiter().GetResult();
            Assert.That(client.Current.State, Is.EqualTo(expected));
            Assert.That(r.Kind, Is.EqualTo(status == "revoked" ? LicenseResultKind.Revoked : LicenseResultKind.Suspended));
            Assert.That(Client().Current.State, Is.EqualTo(expected), "the stop survives a restart");

            _server.Next = null; // the owner lifts it: a signed active licence again
            client.SynchronizeAsync(CancellationToken.None).GetAwaiter().GetResult();
            AssertStillTheSame(client, "after the stop was lifted");
        }

        [Test]
        public void G4b_ASignedStopForAnotherLicenceKey_IsIgnored()
        {
            LicensingService client = ActivatedLifetimeMulti();
            _server.Next = "signed revoked, other key";
            client.SynchronizeAsync(CancellationToken.None).GetAwaiter().GetResult();
            AssertStillTheSame(client, "stop for another key");
        }

        [Test]
        public void G4c_TheRuleItself()
        {
            var held = new SignedLicensePayload { LicenseKey = Key, DeviceId = Device, Status = "active", MaxCompanies = 0, Modules = ThreeModules };
            Func<SignedLicensePayload, bool> may = p => LicensingService.MayReplace(p, held, heldIsUsable: true);
            Assert.Multiple(() =>
            {
                Assert.That(may(new SignedLicensePayload { LicenseKey = Key, DeviceId = Device, Status = "active", MaxCompanies = 0, Modules = ThreeModules }), Is.True, "same");
                Assert.That(may(new SignedLicensePayload { LicenseKey = Key, DeviceId = Device, Status = "revoked" }), Is.True, "signed stop");
                Assert.That(may(new SignedLicensePayload { LicenseKey = "PAY-OTHER", DeviceId = Device, Status = "revoked" }), Is.False, "stop, other key");
                Assert.That(may(new SignedLicensePayload { LicenseKey = Key, DeviceId = "OTHER-PC", Status = "revoked" }), Is.False, "stop, other PC");
                Assert.That(may(new SignedLicensePayload { LicenseKey = Key, DeviceId = Device, Status = "active", MaxCompanies = 1, Modules = ThreeModules }), Is.False, "mono");
                Assert.That(may(new SignedLicensePayload { LicenseKey = Key, DeviceId = Device, Status = "active", MaxCompanies = null, Modules = ThreeModules }), Is.False, "mono (null)");
                Assert.That(may(new SignedLicensePayload { LicenseKey = Key, DeviceId = Device, Status = "active", MaxCompanies = 0, Modules = new[] { "payroll" } }), Is.False, "fewer modules");
                Assert.That(may(new SignedLicensePayload { LicenseKey = Key, DeviceId = Device, Status = "active", MaxCompanies = 0, Modules = ThreeModules, ExpiresAt = DateTime.UtcNow.AddYears(50) }), Is.False, "any end date < lifetime");
                Assert.That(may(new SignedLicensePayload { LicenseKey = Key, DeviceId = Device, Status = "expired", MaxCompanies = 0, Modules = ThreeModules }), Is.False, "status expired is not a stop");
                Assert.That(LicensingService.MayReplace(new SignedLicensePayload { Status = "active" }, held, heldIsUsable: false), Is.True, "anything when nothing usable is held");
            });
        }

        // ---------------------------------------------------------------- 4. the REAL HTTP client against a failing server

        private static IEnumerable<TestCaseData> RealHttpFaults()
        {
            yield return new TestCaseData(FaultHttpServer.Mode.Status, 403).SetName("H_403");
            yield return new TestCaseData(FaultHttpServer.Mode.Status, 402).SetName("H_402");
            yield return new TestCaseData(FaultHttpServer.Mode.Status, 500).SetName("H_500");
            yield return new TestCaseData(FaultHttpServer.Mode.Status, 503).SetName("H_503");
            yield return new TestCaseData(FaultHttpServer.Mode.Html, 200).SetName("H_HtmlRestrictionPage_200");
            yield return new TestCaseData(FaultHttpServer.Mode.Html, 403).SetName("H_HtmlRestrictionPage_403");
            yield return new TestCaseData(FaultHttpServer.Mode.Garbage, 200).SetName("H_Garbage");
            yield return new TestCaseData(FaultHttpServer.Mode.Empty, 200).SetName("H_EmptyBody");
            yield return new TestCaseData(FaultHttpServer.Mode.Truncated, 200).SetName("H_TruncatedMidTransfer");
        }

        [TestCaseSource(nameof(RealHttpFaults))]
        public void H_TheRealClient_AgainstAFailingServer_ChangesNothing(FaultHttpServer.Mode mode, int code)
        {
            ActivatedLifetimeMulti();
            using (var web = new FaultHttpServer { Handler = (p, b) => new FaultHttpServer.Reply { Mode = mode, Code = code, Body = "{\"error\":\"revoked\",\"message\":\"Licence révoquée\"}" } })
            {
                LicensingOptions o = WithUrls(web.BaseUrl);
                LicensingService client = Client(new SupabaseLicenseBackend(o, new NullLogger()), options: o);
                LicenseResult r = client.SynchronizeAsync(CancellationToken.None).GetAwaiter().GetResult();
                Assert.That(web.Count("/validate"), Is.EqualTo(1));
                AssertStillTheSame(client, mode + " " + code);
                AssertNoFrighteningWords(r, client);
            }
        }

        [Test]
        public void H_TheProjectIsGone_SomeoneElseAnswersWithAWellFormedRevocation_ChangesNothing()
        {
            ActivatedLifetimeMulti();
            string forged = Sign(Payload("revoked", 0, null, ThreeModules, Device, Key), _strangerKey);
            using (var web = new FaultHttpServer { Handler = (p, b) => new FaultHttpServer.Reply { Body = JsonConvert.SerializeObject(new { token = forged, status = "revoked" }) } })
            {
                LicensingOptions o = WithUrls(web.BaseUrl);
                LicensingService client = Client(new SupabaseLicenseBackend(o, new NullLogger()), options: o);
                LicenseResult r = client.SynchronizeAsync(CancellationToken.None).GetAwaiter().GetResult();
                AssertStillTheSame(client, "foreign server");
                AssertNoFrighteningWords(r, client);
            }
        }

        [Test]
        public void H_NameDoesNotResolve_ChangesNothing()
        {
            ActivatedLifetimeMulti();
            LicensingOptions o = WithUrls("https://optipaie-server-gone.invalid/functions/v1");
            LicensingService client = Client(new SupabaseLicenseBackend(o, new NullLogger()), options: o);
            LicenseResult r = client.SynchronizeAsync(CancellationToken.None).GetAwaiter().GetResult();
            AssertStillTheSame(client, "unresolvable name");
            AssertNoFrighteningWords(r, client);
        }

        [Test, Category("Slow")]
        public void H_TheServerHangs_TheCheckGivesUp_AndNothingWaitsForIt()
        {
            ActivatedLifetimeMulti();
            using (var web = new FaultHttpServer { Handler = (p, b) => new FaultHttpServer.Reply { Mode = FaultHttpServer.Mode.Hang } })
            {
                LicensingOptions o = WithUrls(web.BaseUrl);
                var started = DateTime.UtcNow;
                LicensingService client = Client(new SupabaseLicenseBackend(o, new NullLogger()), options: o);
                Assert.That((DateTime.UtcNow - started).TotalSeconds, Is.LessThan(5), "opening never waits for the server");
                Task<LicenseResult> check = client.SynchronizeAsync(CancellationToken.None);
                AssertStillTheSame(client, "while the server hangs");
                LicenseResult r = check.GetAwaiter().GetResult();
                AssertStillTheSame(client, "after the check gave up");
                AssertNoFrighteningWords(r, client);
            }
        }

        // ---------------------------------------------------------------- 5. storage trouble never loses a grant

        [Test]
        public void S1_DatabaseCopyUnreadable_TheGrantFileKeepsTheLicence()
        {
            ActivatedLifetimeMulti();
            var broken = new FlakyStore(new SqliteLicenseStore(_factory)) { FailLoad = true };
            AssertStillTheSame(Client(store: broken), "database copy unreadable");
        }

        [Test]
        public void S2_WindowsUserProtectionLost_TheGrantFileKeepsTheLicence()
        {
            // The database copy was sealed for a Windows user whose keys are gone (password reset by an admin,
            // rebuilt profile): it no longer opens. The grant (sealed for the MACHINE) still does.
            LicensingService first = Client(cipher: new SealingCipher());
            first.ActivateAsync(Key, "Atlas Groupe", "rh@atlas.dz", CancellationToken.None).GetAwaiter().GetResult();
            AssertStillTheSame(first, "activated");
            AssertStillTheSame(Client(cipher: new LostKeysCipher()), "after the user's keys were lost");
        }

        [Test]
        public void S3_OldBackupRestored_WithoutTheLicence_TheGrantPutsItBack()
        {
            ActivatedLifetimeMulti();
            using (var c = _factory.CreateOpenConnection()) c.Execute("DELETE FROM LicenseState; DELETE FROM LicenseModules;");
            LicensingService client = Client();
            AssertStillTheSame(client, "after an old backup without the licence was restored");
            Assert.That(StoredToken(), Is.Not.Null.And.Not.Empty, "the database copy was healed");
        }

        [Test]
        public void S4_ThePcWasRenamed_TheLicenceFollows_AndServerChecksUseTheGrantedId()
        {
            ActivatedLifetimeMulti();
            _deviceId = "DEV-GRANT-1-RENAMED";
            LicensingService client = Client();
            AssertStillTheSame(client, "after the rename");
            Assert.That(client.DeviceId, Is.EqualTo(Device), "keeps the identifier it was granted to");
            client.SynchronizeAsync(CancellationToken.None).GetAwaiter().GetResult();
            Assert.That(_server.LastDevice, Is.EqualTo(Device));
            AssertStillTheSame(client, "after a check with the granted identifier");
        }

        [Test]
        public void S5_ReadOnlyGrantFile_AndADatabaseThatRefusesWrites_StillWorks()
        {
            ActivatedLifetimeMulti();
            File.SetAttributes(GrantPath, FileAttributes.ReadOnly);
            var store = new FlakyStore(new SqliteLicenseStore(_factory)) { FailWrites = true };
            LicensingService client = Client(store: store);
            AssertStillTheSame(client, "read-only grant + database refusing writes");
            _server.Modules = ThreeModules.Concat(new[] { "training" }).ToArray();
            client.SynchronizeAsync(CancellationToken.None).GetAwaiter().GetResult();
            AssertStillTheSame(client, "after a check that could not be saved");
            Assert.That(client.Current.Modules, Does.Contain("training"), "this session keeps the new grant in memory");
        }

        [Test]
        public void S6_ReadOnlyFolder_FreshActivationStillWorksForTheSession()
        {
            string ro = Path.Combine(_dir, "ro");
            Directory.CreateDirectory(ro);
            var store = new FlakyStore(new SqliteLicenseStore(_factory)) { FailWrites = true };
            var client = new LicensingService(_server, new Ed25519LicenseVerifier(_options, new NullLogger()), new Device_(() => _deviceId),
                store, new PlainCipher(), _options, new NullLogger(), new ReadOnlyGrant(), () => _now);
            LicenseResult r = client.ActivateAsync(Key, "Atlas Groupe", "rh@atlas.dz", CancellationToken.None).GetAwaiter().GetResult();
            Assert.That(r.Kind, Is.EqualTo(LicenseResultKind.Ok));
            AssertStillTheSame(client, "activation with nothing writable");
        }

        // ---------------------------------------------------------------- 6. the clock

        [TestCase(-2 * 365, TestName = "C1_ClockBackTwoYears")]
        [TestCase(10 * 365, TestName = "C2_ClockForwardTenYears")]
        public void C_TheClockMoves_ALifetimeLicenceDoesNotCare(int days)
        {
            ActivatedLifetimeMulti();
            _now = DateTime.UtcNow.AddDays(days);
            LicensingService client = Client();
            AssertStillTheSame(client, "clock moved " + days + " days");
            _now = DateTime.UtcNow;
            AssertStillTheSame(Client(), "clock put back to the right date");
        }

        // ---------------------------------------------------------------- 7. offline codes (no server at all)

        [Test]
        public void O1_AnOfflineCode_ActivatesAFreshPcWithNoServer_AndNoServerIsEverAsked()
        {
            string code = Sign(Payload("active", 0, null, ThreeModules, Device, "OFF-ABCD-EFGH-JKLM"), _offlineKey);
            var noServer = new CountingNoServer();
            LicensingService client = Client(noServer);
            Assert.That(client.Current.IsActivated, Is.False, "fresh install");
            LicenseResult r = client.ActivateOffline(code);
            Assert.That(r.Kind, Is.EqualTo(LicenseResultKind.Ok), r.Message);
            Assert.That(client.Current.IsUsable && client.Current.IsMultiCompany && client.Current.ExpiresAtUtc == null, Is.True);
            client.SynchronizeAsync(CancellationToken.None).GetAwaiter().GetResult();
            Assert.That(noServer.Calls, Is.EqualTo(0), "an offline licence never asks a server");
            Assert.That(Client(noServer).Current.IsUsable, Is.True, "survives a restart");
        }

        [Test]
        public void O2_AnOfflineCode_ForAnotherPc_OrTampered_OrSignedByAStranger_IsRefused()
        {
            LicensingService client = Client(new CountingNoServer());
            string otherPc = Sign(Payload("active", 0, null, ThreeModules, "SOMEONE-ELSE", "OFF-AAAA-BBBB-CCCC"), _offlineKey);
            Assert.That(client.ActivateOffline(otherPc).Kind, Is.EqualTo(LicenseResultKind.DeviceMismatch));
            string good = Sign(Payload("active", 0, null, ThreeModules, Device, "OFF-AAAA-BBBB-CCCC"), _offlineKey);
            string tampered = good.Substring(0, 20) + (good[20] == 'A' ? 'B' : 'A') + good.Substring(21);
            Assert.That(client.ActivateOffline(tampered).Kind, Is.EqualTo(LicenseResultKind.InvalidKey));
            string stranger = Sign(Payload("active", 0, null, ThreeModules, Device, "OFF-AAAA-BBBB-CCCC"), _strangerKey);
            Assert.That(client.ActivateOffline(stranger).Kind, Is.EqualTo(LicenseResultKind.InvalidKey));
            Assert.That(client.Current.IsActivated, Is.False);
            Assert.That(client.ActivateOffline(" " + good.Insert(30, "\r\n ") + "\n").Kind, Is.EqualTo(LicenseResultKind.Ok), "spaces and line breaks from a message are tolerated");
        }

        [Test]
        public void O3_TheCustomersOwnDeactivateButton_RemovesEveryCopy()
        {
            LicensingService client = ActivatedLifetimeMulti();
            client.Deactivate();
            Assert.That(client.Current.IsActivated, Is.False);
            Assert.That(File.Exists(GrantPath), Is.False);
            Assert.That(Client().Current.IsActivated, Is.False, "nothing comes back after a restart");
        }

        // ---------------------------------------------------------------- fakes

        private LicensingOptions WithUrls(string baseUrl) => new LicensingOptions
        {
            ProductKey = _options.ProductKey, ActivateUrl = baseUrl + "/activate", ValidateUrl = baseUrl + "/validate",
            AnonKey = "anon", PublicKeyHex = _options.PublicKeyHex, OfflinePublicKeyHex = _options.OfflinePublicKeyHex, AppVersion = "1.56.0"
        };

        private object Payload(string status, int? maxCompanies, DateTime? expiresAt, string[] modules, string device, string key, string product = "payroll") => new
        {
            v = 1, product, licenseKey = key, companyName = "Atlas Groupe", email = "rh@atlas.dz", deviceId = device, status,
            type = expiresAt.HasValue ? "annual" : "lifetime", maxCompanies, modules, issuedAt = DateTime.UtcNow, expiresAt
        };

        /// <summary>The backend, signing like the deployed functions; <see cref="Next"/> picks the misbehaviour.</summary>
        private sealed class SigningServer : ILicenseBackend
        {
            private readonly ServerOnlyGrantsTests _t;
            public SigningServer(ServerOnlyGrantsTests t) { _t = t; }
            public string Next { get; set; }
            public string[] Modules { get; set; } = ThreeModules;
            public string LastDevice { get; private set; }

            public Task<BackendLicenseResponse> ActivateAsync(ActivationRequest request, CancellationToken cancellationToken)
            {
                LastDevice = request.DeviceId;
                return Task.FromResult(Ok(_t.Payload("active", 0, null, Modules, request.DeviceId, Key)));
            }

            public Task<BackendLicenseResponse> ValidateAsync(ValidationRequest request, CancellationToken cancellationToken)
            {
                LastDevice = request.DeviceId;
                string d = request.DeviceId;
                switch (Next)
                {
                    case null: return Task.FromResult(Ok(_t.Payload("active", 0, null, Modules, d, Key)));
                    case "no internet (exception)": throw new HttpRequestException("No such host is known.");
                    case "timeout": throw new TaskCanceledException("A task was canceled.");
                    case "403 restricted": return Err("restricted", "Project restricted: usage limits exceeded");
                    case "402 payment required": return Err("payment_required", "Upgrade your plan");
                    case "404 invalid_key": return Err("invalid_key", "Licence inconnue");
                    case "409 device_mismatch": return Err("device_mismatch", "Licence liée à un autre appareil");
                    case "500 server_error": return Err("server_error", "server_error");
                    case "503": return Err(null, null);
                    case "200 with no token": return Task.FromResult(new BackendLicenseResponse { Success = true });
                    case "200 garbage token": return Task.FromResult(new BackendLicenseResponse { Success = true, Token = "<html>restricted</html>", Status = "revoked" });
                    case "200 truncated token":
                        string full = Sign(_t.Payload("revoked", 0, null, Modules, d, Key), _t._serverKey);
                        return Task.FromResult(new BackendLicenseResponse { Success = true, Token = full.Substring(0, full.Length - 9), Status = "revoked" });
                    case "200 revoked signed by a stranger": return Task.FromResult(Ok(_t.Payload("revoked", 0, null, Modules, d, Key), _t._strangerKey));
                    case "200 revoked unsigned":
                        string body = B64(Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(_t.Payload("revoked", 0, null, Modules, d, Key))));
                        return Task.FromResult(new BackendLicenseResponse { Success = true, Token = body + "." + B64(new byte[64]), Status = "revoked" });
                    case "200 revoked for another PC": return Task.FromResult(Ok(_t.Payload("revoked", 0, null, Modules, "ANOTHER-PC", Key)));
                    case "200 revoked for another product": return Task.FromResult(Ok(_t.Payload("revoked", 0, null, Modules, d, Key, product: "gmao")));
                    case "null answer": return Task.FromResult<BackendLicenseResponse>(null);
                    case "error code revoked, unsigned": return Err("revoked", "Licence révoquée");
                    case "error code suspended, unsigned": return Err("suspended", "Licence suspendue");
                    case "mono": return Task.FromResult(Ok(_t.Payload("active", 1, null, Modules, d, Key)));
                    case "annual": return Task.FromResult(Ok(_t.Payload("active", 0, DateTime.UtcNow.AddYears(1), Modules, d, Key)));
                    case "fewer modules": return Task.FromResult(Ok(_t.Payload("active", 0, null, new[] { "payroll" }, d, Key)));
                    case "status expired": return Task.FromResult(Ok(_t.Payload("expired", 0, null, Modules, d, Key)));
                    case "status pending": return Task.FromResult(Ok(_t.Payload("pending", 0, null, Modules, d, Key)));
                    case "status empty": return Task.FromResult(Ok(_t.Payload("", 0, null, Modules, d, Key)));
                    case "already ended": return Task.FromResult(Ok(_t.Payload("active", 0, DateTime.UtcNow.AddDays(-1), Modules, d, Key)));
                    case "signed revoked": return Task.FromResult(Ok(_t.Payload("revoked", 0, null, Modules, d, Key)));
                    case "signed suspended": return Task.FromResult(Ok(_t.Payload("suspended", 0, null, Modules, d, Key)));
                    case "signed revoked, other key": return Task.FromResult(Ok(_t.Payload("revoked", 0, null, Modules, d, "PAY-OTHER-9999")));
                    default: throw new InvalidOperationException(Next);
                }
            }

            public Task<BackendLicenseResponse> ActivateModuleAsync(ModuleActivationRequest request, CancellationToken cancellationToken) =>
                throw new NotSupportedException();

            private BackendLicenseResponse Ok(object payload, Ed25519PrivateKeyParameters key = null) =>
                new BackendLicenseResponse { Success = true, Token = Sign(payload, key ?? _t._serverKey), Status = "active" };

            private static Task<BackendLicenseResponse> Err(string code, string message) =>
                Task.FromResult(new BackendLicenseResponse { Success = false, ErrorCode = code, ErrorMessage = message });
        }

        private sealed class CountingNoServer : ILicenseBackend
        {
            public int Calls;
            public Task<BackendLicenseResponse> ActivateAsync(ActivationRequest r, CancellationToken c) { Calls++; throw new HttpRequestException("no server"); }
            public Task<BackendLicenseResponse> ValidateAsync(ValidationRequest r, CancellationToken c) { Calls++; throw new HttpRequestException("no server"); }
            public Task<BackendLicenseResponse> ActivateModuleAsync(ModuleActivationRequest r, CancellationToken c) { Calls++; throw new HttpRequestException("no server"); }
        }

        private sealed class FlakyStore : ILicenseStore
        {
            private readonly ILicenseStore _inner;
            public FlakyStore(ILicenseStore inner) { _inner = inner; }
            public bool FailLoad { get; set; }
            public bool FailWrites { get; set; }
            public StoredLicense Load() => FailLoad ? throw new SQLiteException("database is locked") : _inner.Load();
            public IReadOnlyList<string> LoadModules() => FailLoad ? throw new SQLiteException("database is locked") : _inner.LoadModules();
            public void Save(StoredLicense license, IEnumerable<string> modules) { if (FailWrites) throw new SQLiteException("attempt to write a readonly database"); _inner.Save(license, modules); }
            public void UpdateLastSeen(string lastSeenUtc) { if (FailWrites) throw new SQLiteException("attempt to write a readonly database"); _inner.UpdateLastSeen(lastSeenUtc); }
            public void Clear() { if (FailWrites) throw new SQLiteException("attempt to write a readonly database"); _inner.Clear(); }
        }

        private sealed class ReadOnlyGrant : ILicenseGrant
        {
            public LicenseGrantRecord Read() => null;
            public bool Write(LicenseGrantRecord record) => false;
            public void Clear() { }
        }

        private sealed class Device_ : IDeviceIdentity
        {
            private readonly Func<string> _id;
            public Device_(Func<string> id) { _id = id; }
            public string GetDeviceId() => _id();
            public string GetDeviceInfo() => "test";
        }

        private sealed class PlainCipher : ILocalCipher
        {
            public string Protect(string plainText) => plainText;
            public string Unprotect(string protectedBase64) => protectedBase64;
        }

        /// <summary>Seals like DPAPI would (the stored value is not the plain token).</summary>
        private sealed class SealingCipher : ILocalCipher
        {
            public string Protect(string plainText) => plainText == null ? null : "SEALED:" + Convert.ToBase64String(Encoding.UTF8.GetBytes(plainText));
            public string Unprotect(string p) => p != null && p.StartsWith("SEALED:") ? Encoding.UTF8.GetString(Convert.FromBase64String(p.Substring(7))) : null;
        }

        /// <summary>The Windows user's protection keys are gone: nothing sealed before opens any more.</summary>
        private sealed class LostKeysCipher : ILocalCipher
        {
            public string Protect(string plainText) => plainText;
            public string Unprotect(string p) => null;
        }

        private sealed class NoTrial : ITrialService
        {
            public TrialInfo GetStatus() => TrialInfo.NotStarted();
            public TrialInfo StartTrial() => TrialInfo.NotStarted();
        }

        private sealed class NullLogger : OptiPaie.Common.Logging.ILogger
        {
            public void Info(string message) { }
            public void Warn(string message) { }
            public void Error(string message) { }
            public void Error(string message, Exception exception) { }
        }

        private static Ed25519PrivateKeyParameters NewKey(out string publicHex)
        {
            var gen = new Ed25519KeyPairGenerator();
            gen.Init(new Ed25519KeyGenerationParameters(new SecureRandom()));
            AsymmetricCipherKeyPair pair = gen.GenerateKeyPair();
            byte[] pub = ((Ed25519PublicKeyParameters)pair.Public).GetEncoded();
            var sb = new StringBuilder();
            foreach (byte b in pub) sb.Append(b.ToString("x2"));
            publicHex = sb.ToString();
            return (Ed25519PrivateKeyParameters)pair.Private;
        }

        private static string Sign(object payload, Ed25519PrivateKeyParameters key)
        {
            string body = B64(Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(payload)));
            byte[] message = Encoding.ASCII.GetBytes(body);
            var signer = new Ed25519Signer();
            signer.Init(true, key);
            signer.BlockUpdate(message, 0, message.Length);
            return body + "." + B64(signer.GenerateSignature());
        }

        private static string B64(byte[] bytes) => Convert.ToBase64String(bytes).Replace('+', '-').Replace('/', '_').TrimEnd('=');
    }
}
