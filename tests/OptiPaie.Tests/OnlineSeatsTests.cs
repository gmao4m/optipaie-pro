using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using OptiPaie.Core.Enums;
using OptiPaie.Core.Online;
using OptiPaie.Services;
using OptiPaie.Services.Online;

namespace OptiPaie.Tests
{
    /// <summary>
    /// 1.55.0: the online option is sold per user, per year. The number of online users and the end date come from the
    /// key; the administrator's PC is never counted; after the end the administrator loses nothing; a new key extends
    /// without anybody joining again. Same fixture as <see cref="OnlineLinkTests"/>: the local server logic, or the real
    /// server with ONLINE_REAL.
    /// </summary>
    public sealed partial class OnlineLinkTests
    {
        /// <summary>
        /// The end of a subscription is a whole day in Algiers (UTC+1, no summer time). Compare days in Algiers, not on
        /// the machine's clock: a build server on UTC between 23:00 and midnight is already on the next Algiers day.
        /// </summary>
        private static DateTime AlgiersToday => DateTime.UtcNow.AddHours(1).Date;

        private static DateTime? AlgiersDay(DateTime? when) =>
            when == null ? (DateTime?)null : (when.Value.Kind == DateTimeKind.Local ? when.Value.ToUniversalTime() : when.Value).AddHours(1).Date;

        /// <summary>
        /// The key the customer types: N online users for M months. Locally the test server's key; for real a key made by
        /// the admin console's own function, entered through the real activate-module.
        /// </summary>
        private async Task<JObject> EnterKey(int seats, int months)
        {
            string code = "TEST-ONLINE-" + seats + "-" + months, licence = "PAY-TEST-TEST-TEST", device = "PC-ADMIN";
            if (Real != null)
            {
                licence = (string)_lic["key"];
                device = (string)_lic["host"];
                code = (string)Sql("select key_code from generate_online_key('" + licence + "', " + seats + ", " + months + ")")[0]["key_code"];
            }
            using (var m = new HttpRequestMessage(HttpMethod.Post, _url + "/activate-module"))
            {
                m.Content = new StringContent(JsonConvert.SerializeObject(new { productKey = "payroll", licenseKey = licence, deviceId = device, activationKey = code, appVersion = "1.55.0" }),
                    Encoding.UTF8, "application/json");
                m.Headers.TryAddWithoutValidation("Authorization", "Bearer " + _key);
                m.Headers.TryAddWithoutValidation("apikey", _key);
                using (HttpResponseMessage r = await Http.SendAsync(m))
                {
                    JObject o = JObject.Parse(await r.Content.ReadAsStringAsync());
                    Assert.That((int)r.StatusCode, Is.EqualTo(200), "the key is accepted: " + o["error"]);
                    o.Remove("token");
                    TestContext.WriteLine("key for " + seats + " users, " + months + " months entered: " + o.ToString(Formatting.None));
                    return o;
                }
            }
        }

        /// <summary>Asks the server now, as the slow check would, and waits for the answer to be known here.</summary>
        private async Task Check(Func<bool> until, string what)
        {
            _host.Retry();
            await Until(until, what, Real != null ? 60 : 20);
        }

        private bool Saves(Action<string> guard, EmployeeService s, string name)
        {
            try { return Save(guard, s, Emp(name)).IsSuccess; }
            catch (SectionBusyException) { return false; }
        }

        /// <summary>The server's own refusal, asked directly (not the program's own count).</summary>
        private async Task<string> ServerAddRefusal()
        {
            HostFile f = OnlineFile.Read<HostFile>(OnlineFile.Host(_dir), new Plain());
            try
            {
                await Server(false).Call("host.add", new { workspaceId = f.WorkspaceId, hostSecret = f.Secret, tokenHash = new string('a', 64) }, default(System.Threading.CancellationToken));
                return null;
            }
            catch (OnlineRefusedException ex) { return ex.Code; }
        }

        [Test]
        public async Task A_key_for_two_users_refuses_a_third_and_the_server_refuses_it_too()
        {
            await Control("{\"subscription\":\"off\"}");
            Assert.That(Assert.ThrowsAsync<OnlineRefusedException>(() => _host.TurnOn(User("Amine", UserRole.Hr))).Code, Is.EqualTo("module_inactive"), "no key yet: asked for one");
            await EnterKey(2, 12);

            OnlineUser a = await _host.TurnOn(User("Nadia", UserRole.Payroll));
            OnlineUser b = await _host.TurnOn(User("Karim", UserRole.Hr));
            Assert.That(_host.Seats, Is.EqualTo(2), "the number comes from the key");
            Assert.That(AlgiersDay(_host.Until), Is.EqualTo(AlgiersToday.AddMonths(12)), "for 12 months");

            long third = User("Sofiane", UserRole.ReadOnly);
            var no = Assert.ThrowsAsync<OnlineRefusedException>(() => _host.TurnOn(third));
            Assert.That(no.Code, Is.EqualTo("too_many_users"));
            Assert.That(await ServerAddRefusal(), Is.EqualTo("too_many_users"), "the server enforces the key, not only this PC");
            Assert.That(_host.Users.Count, Is.EqualTo(2));
            Assert.That(_host.Users.Any(u => u.UserId == third), Is.False);
        }

        [Test]
        public async Task A_key_for_five_users_five_join_and_all_five_work()
        {
            await EnterKey(5, 12);
            var pcs = new List<Pc>();
            try
            {
                string[] names = { "Nadia", "Karim", "Sofiane", "Lina", "Yacine" };
                foreach (string n in names) pcs.Add(await Join(await _host.TurnOn(User(n, UserRole.Hr)), "PC-" + n));
                Assert.That(_host.Seats, Is.EqualTo(5));
                Assert.That(Assert.ThrowsAsync<OnlineRefusedException>(() => _host.TurnOn(User("Sixth", UserRole.Hr))).Code, Is.EqualTo("too_many_users"), "a sixth: refused");
                await Until(() => pcs.All(p => p.Link.Connected), "all five connected", Real != null ? 120 : 30);
                for (int i = 0; i < pcs.Count; i++)
                {
                    Pc p = pcs[i];
                    string who = "FIVE-" + names[i].ToUpperInvariant();
                    await Until(() => Saves(p.Link.BeforeWrite, p.Employees, who), names[i] + " saves", Real != null ? 60 : 20);
                    p.Link.Enter("dashboard");
                }
                foreach (string n in names) await Until(() => Sees(_admin, "FIVE-" + n.ToUpperInvariant()), "the office has " + n + "'s save", 30);
                foreach (Pc p in pcs) foreach (string n in names) await Until(() => Sees(p.Db, "FIVE-" + n.ToUpperInvariant()), "every PC has every save", 40);
                TestContext.WriteLine("five online users, five saves, every PC has all five");
            }
            finally { foreach (Pc p in pcs) p.Dispose(); }
        }

        [Test]
        public async Task Switching_one_off_frees_his_place_at_once_and_nobody_needs_a_new_code()
        {
            await EnterKey(2, 12);
            OnlineUser a = await _host.TurnOn(User("Nadia", UserRole.Payroll));
            OnlineUser b = await _host.TurnOn(User("Karim", UserRole.Hr));
            long c = User("Lina", UserRole.Hr);
            using (Pc pa = await Join(a, "PC-NADIA"))
            {
                await Until(() => pa.Link.Connected, "Nadia connected");
                Assert.That(Assert.ThrowsAsync<OnlineRefusedException>(() => _host.TurnOn(c)).Code, Is.EqualTo("too_many_users"));

                await _host.Remove(b.UserId); // switched off: his place is free at once
                OnlineUser lc = await _host.TurnOn(c);
                Assert.That(_host.Users.Select(u => u.UserId), Is.EquivalentTo(new[] { a.UserId, c }));
                using (Pc pc = await Join(lc, "PC-LINA"))
                {
                    await Until(() => pc.Link.Connected, "Lina connected");
                    // Nadia never joined again: the same PC, the same code, still working.
                    await Until(() => Saves(pa.Link.BeforeWrite, pa.Employees, "MOVED-NADIA"), "Nadia saves with her old code");
                    pa.Link.Enter("dashboard");
                    await Until(() => Saves(pc.Link.BeforeWrite, pc.Employees, "MOVED-LINA"), "Lina saves in the freed place");
                    await Until(() => Sees(_admin, "MOVED-NADIA") && Sees(_admin, "MOVED-LINA"), "both at the office");
                    Assert.That(pa.Closed, Is.False);
                }
            }
        }

        [Test]
        public async Task The_subscription_ends_the_online_user_stops_the_administrator_loses_nothing_a_new_key_resumes_everything()
        {
            await EnterKey(3, 12);
            OnlineUser u = await _host.TurnOn(User("Nadia", UserRole.Payroll));
            using (Pc p = await Join(u, "PC-NADIA"))
            {
                await Until(() => p.Link.Connected, "connected");
                Assert.That(Saves(p.Link.BeforeWrite, p.Employees, "BEFORE-END"), "she works");
                p.Link.Enter("dashboard");

                // It ends tomorrow: the administrator's PC knows the date (the reminder is drawn from it).
                DateTime tomorrow = DateTime.SpecifyKind(AlgiersToday.AddDays(1).AddHours(23).AddMinutes(59).AddHours(-1), DateTimeKind.Utc);
                await Control(new JObject { ["until"] = tomorrow.ToString("o") }.ToString());
                await Check(() => AlgiersDay(_host.Until) == AlgiersToday.AddDays(1), "the end date of tomorrow is known");

                // 1.66.0: the night after the last day (closed at 04:00 only): somebody still at work finishes and saves.
                DateTime night = DateTime.UtcNow.AddHours(-1);
                await Control(new JObject { ["until"] = night.ToString("o") }.ToString());
                await Check(() => _host.Until < DateTime.UtcNow, "the office knows the last day is over");
                Assert.That(_host.Problem, Is.Null, "not stopped in the middle of the evening");
                Assert.That(p.Link.Ended, Is.Null);
                await Until(() => Saves(p.Link.BeforeWrite, p.Employees, "IN-THE-NIGHT"), "she still saves", Real != null ? 60 : 20);
                p.Link.Enter("dashboard");

                // Then the 4 hours are over (some seconds from now: the clock is not changed on this PC).
                DateTime soon = DateTime.UtcNow.AddSeconds(Real != null ? 40 : 8);
                await Control(new JObject { ["until"] = soon.AddHours(-4).ToString("o") }.ToString());
                while (DateTime.UtcNow < soon.AddSeconds(1)) await Task.Delay(500);
                var told = Stopwatch.StartNew();
                await Check(() => _host.Problem == "subscription_ended", "the administrator's PC knows it ended");
                await Until(() => p.Link.Ended == "subscription_ended", "the online user is told at once", Real != null ? 60 : 20);
                TestContext.WriteLine("the online user knew it " + told.ElapsedMilliseconds + " ms after the office's check");
                Assert.That(Assert.Throws<SectionBusyException>(() => Save(p.Link.BeforeWrite, p.Employees, Emp("AFTER-END-USER"))).Reason, Is.EqualTo(SectionBusyReason.Ended));
                Assert.That(Sees(p.Db, "BEFORE-END"), "she still reads");
                Assert.That(p.Closed, Is.False, "nothing erased on her PC");

                // The administrator: every section saves, every row is there, nothing is locked.
                foreach (string section in new[] { "employees", "payroll", "attendance", "leave", "loans", "contracts", "cnas", "recruitment", "performance", "training", "assets" })
                    Assert.DoesNotThrow(() => _host.BeforeWrite(section), section);
                Assert.That(Save(_host.BeforeWrite, _employees, Emp("AFTER-END-ADMIN")).IsSuccess);
                Assert.That(Sees(_admin, "BENALI") && Sees(_admin, "BEFORE-END") && Sees(_admin, "AFTER-END-ADMIN"));
                Assert.That(_host.IsOn && _host.Users.Count == 1, "the online user stays switched on: nothing to redo later");

                // A new key: everything resumes. Same PC, same code, no new join.
                JObject k = await EnterKey(3, 12);
                await Check(() => _host.Problem == null, "the office's PC goes on");
                await Until(() => p.Link.Ended == null, "the online user goes on by herself", Real != null ? 60 : 20);
                await Until(() => p.Link.Connected, "connected again", Real != null ? 60 : 20);
                await Until(() => Sees(p.Db, "AFTER-END-ADMIN"), "she receives what the office did meanwhile", 40);
                await Until(() => Saves(p.Link.BeforeWrite, p.Employees, "AFTER-RENEWAL"), "she saves again");
                await Until(() => Sees(_admin, "AFTER-RENEWAL"), "at the office");
                Assert.That(AlgiersDay(_host.Until), Is.EqualTo(AlgiersToday.AddMonths(12)), "ended: 12 months from today");

                // Renewed early, 30 days before: the months are ADDED to the end date, nothing is lost.
                await EnterKey(3, 12);
                await Check(() => AlgiersDay(_host.Until) == AlgiersToday.AddMonths(24), "an early renewal adds its 12 months");
                Assert.That(p.Link.Ended, Is.Null, "she was never stopped");
                await Until(() => Saves(p.Link.BeforeWrite, p.Employees, "AFTER-EARLY-RENEWAL"), "she saves as before", Real != null ? 60 : 20);
                await Until(() => Sees(_admin, "AFTER-EARLY-RENEWAL"), "at the office");
            }
        }

        /// <summary>
        /// 1.61.0: « Ajouter des places » in the admin console changes the number of places on the server (same end
        /// date; admin_online_set_seats). The customer at 1 place moves to 3 without losing the one he has, without typing
        /// anything and without anybody joining again.
        /// </summary>
        [Test]
        public async Task Adding_places_mid_term_keeps_the_end_date_and_the_user_he_has()
        {
            await EnterKey(1, 12);
            OnlineUser u = await _host.TurnOn(User("Nadia", UserRole.Payroll));
            DateTime? end = AlgiersDay(_host.Until);
            Assert.That(end, Is.EqualTo(AlgiersToday.AddMonths(12)), "1 place for 12 months");
            using (Pc p = await Join(u, "PC-NADIA"))
            {
                await Until(() => p.Link.Connected, "connected");
                Assert.That(Assert.ThrowsAsync<OnlineRefusedException>(() => _host.TurnOn(User("Karim", UserRole.Hr))).Code, Is.EqualTo("too_many_users"), "1 place: a second is refused");

                if (Real != null) Assert.Ignore("the real run goes through the admin console (docs/online-users/proof)");
                await Control("{\"seats\":3}"); // what admin_online_set_seats does on the real server: seats only
                await Check(() => _host.Seats == 3, "3 places now");
                Assert.That(AlgiersDay(_host.Until), Is.EqualTo(end), "the end date did not move");
                Assert.That(AlgiersDay(_host.Until), Is.EqualTo(AlgiersToday.AddMonths(12)));

                Assert.That(_host.Users.Count, Is.EqualTo(1), "the user he had is still there");
                await Until(() => p.Link.Connected, "she never had to join again", Real != null ? 60 : 20);
                await Until(() => Saves(p.Link.BeforeWrite, p.Employees, "AFTER-PLACES"), "she works as before", Real != null ? 60 : 20);
                await Until(() => Sees(_admin, "AFTER-PLACES"), "at the office");

                await _host.TurnOn(User("Karim2", UserRole.Hr));
                await _host.TurnOn(User("Lina", UserRole.Hr));
                Assert.That(_host.Users.Count, Is.EqualTo(3));
                Assert.That(Assert.ThrowsAsync<OnlineRefusedException>(() => _host.TurnOn(User("Fourth", UserRole.Hr))).Code, Is.EqualTo("too_many_users"));
                Assert.That(await ServerAddRefusal(), Is.EqualTo("too_many_users"), "the server enforces 3");
            }
        }

        [Test]
        public async Task Renewed_for_fewer_users_the_last_one_waits_and_gets_his_place_back_without_joining_again()
        {
            await EnterKey(2, 12);
            OnlineUser a = await _host.TurnOn(User("Nadia", UserRole.Payroll));
            OnlineUser b = await _host.TurnOn(User("Karim", UserRole.Hr));
            using (Pc pa = await Join(a, "PC-NADIA"))
            using (Pc pb = await Join(b, "PC-KARIM"))
            {
                await Until(() => pa.Link.Connected && pb.Link.Connected, "both connected");
                await EnterKey(1, 12);
                await Check(() => _host.Seats == 1, "renewed for one user");
                await Until(() => pb.Link.Ended == "too_many_users", "the second one is told his place is not in it");
                Assert.That(Assert.Throws<SectionBusyException>(() => Save(pb.Link.BeforeWrite, pb.Employees, Emp("NO-PLACE"))).Reason, Is.EqualTo(SectionBusyReason.NoPlace));
                Assert.That(Saves(pa.Link.BeforeWrite, pa.Employees, "FIRST-STILL"), "the first one works");
                pa.Link.Enter("dashboard");

                await EnterKey(2, 12);
                await Check(() => _host.Seats == 2, "two again");
                await Until(() => pb.Link.Ended == null && pb.Link.Connected, "he goes on, same code", Real != null ? 60 : 20);
                await Until(() => Saves(pb.Link.BeforeWrite, pb.Employees, "SECOND-BACK"), "he saves");
                await Until(() => Sees(_admin, "SECOND-BACK"), "at the office");
            }
        }

        /// <summary>
        /// What saving all day costs, in what Supabase bills: Realtime messages (one sent + one per receiver) and function
        /// calls. HEAVY_USERS online users (default 1) each save HEAVY_SAVES times (default 20), one save every
        /// HEAVY_GAP seconds (default 6: more than the 5 s after which a « still there? » is asked first, so every save
        /// pays for it - the worst case).
        /// </summary>
        [Test, Explicit("measurement")]
        public async Task What_saving_all_day_costs()
        {
            int users = int.Parse(Environment.GetEnvironmentVariable("HEAVY_USERS") ?? "1");
            int saves = int.Parse(Environment.GetEnvironmentVariable("HEAVY_SAVES") ?? "20");
            int gap = int.Parse(Environment.GetEnvironmentVariable("HEAVY_GAP") ?? "6");
            await EnterKey(Math.Max(users, 1), 12);
            var pcs = new List<Pc>();
            try
            {
                for (int i = 0; i < users; i++) pcs.Add(await Join(await _host.TurnOn(User("Heavy" + i, UserRole.Hr)), "PC-H" + i));
                await Until(() => pcs.All(p => p.Link.Connected), "connected", 120);
                await Task.Delay(TimeSpan.FromSeconds(Real != null ? 20 : 3)); // the joining and the first copies are over
                Func<Task<long>> msgs = async () => Real != null ? OnlineLine.Sent + OnlineLine.Received : (long)(await Control("{}"))["messages"];
                long m0 = await msgs(); int c0 = Counted.Calls;
                long lineSent0 = OnlineLine.Sent, lineRecv0 = OnlineLine.Received;
                var clock = Stopwatch.StartNew();
                int done = 0;
                for (int n = 0; n < saves; n++)
                    for (int i = 0; i < users; i++)
                    {
                        Pc p = pcs[i];
                        string who = "HEAVY-" + i + "-" + n;
                        await Until(() => Saves(p.Link.BeforeWrite, p.Employees, who), who, 60);
                        p.Link.Enter("dashboard");
                        done++;
                        await Task.Delay(TimeSpan.FromSeconds(gap));
                    }
                foreach (Pc p in pcs) await Until(() => Sees(p.Db, "HEAVY-" + (users - 1) + "-" + (saves - 1)), "every PC has the last save", 60);
                await Task.Delay(3000);
                long m = await msgs() - m0; int c = Counted.Calls - c0;
                double minutes = clock.Elapsed.TotalMinutes;
                TestContext.WriteLine("heavy: " + users + " online user(s), " + done + " saves in " + minutes.ToString("0.0") + " min, every " + gap + " s");
                TestContext.WriteLine("heavy: messages " + m + " = " + ((double)m / done).ToString("0.0") + " per save; function calls " + c + " = " + ((double)c / done).ToString("0.00") + " per save");
                TestContext.WriteLine("heavy: line counts on this PC (all PCs here): sent " + (OnlineLine.Sent - lineSent0) + ", received " + (OnlineLine.Received - lineRecv0));
            }
            finally { foreach (Pc p in pcs) p.Dispose(); }
        }
    }
}
