using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using OptiPaie.Core.Enums;

namespace OptiPaie.Tests
{
    /// <summary>
    /// 1.68.0: what one save costs on the server (function calls and line messages), with 1, 3 and 5 online users. The
    /// same test runs on the 1.67.0 code for the « before » numbers of docs/sync/PROOFS.md. Explicit: about a minute per case.
    /// </summary>
    public sealed partial class OnlineLinkTests
    {
        [Explicit, TestCase(1), TestCase(3), TestCase(5)]
        public async Task Cost_of_one_save_with_N_online_users(int users)
        {
            await EnterKey(5, 12);
            var pcs = new List<Pc>();
            try
            {
                for (int i = 0; i < users; i++) pcs.Add(await Join(await _host.TurnOn(User("U" + i, UserRole.Hr)), "PC-" + i));
                await Until(() => pcs.All(p => p.Link.Connected), "all connected", 60);
                await Task.Delay(8000); // everything settles
                JObject before = await Control("{}");
                const int saves = 10;
                for (int i = 0; i < saves; i++)
                {
                    string name = "COST-" + i;
                    await Until(() => Saves(pcs[0].Link.BeforeWrite, pcs[0].Employees, name), "saved " + name, 30);
                    await Task.Delay(2000); // a clerk saves every few seconds
                }
                foreach (Pc p in pcs) await Until(() => Sees(p.Db, "COST-" + (saves - 1)), "every PC has the last save", 60);
                await Until(() => Sees(_admin, "COST-" + (saves - 1)), "the office has it", 60);
                await Task.Delay(8000); // answers and rings settle
                JObject after = await Control("{}");
                int calls = (int)after["calls"] - (int)before["calls"], messages = (int)after["messages"] - (int)before["messages"];
                TestContext.Progress.WriteLine("COST | users " + users + " | " + saves + " saves | calls " + calls + " (" + (calls / (double)saves).ToString("0.0") + "/save)"
                    + " | messages " + messages + " (" + (messages / (double)saves).ToString("0.0") + "/save)");
                await Task.Delay(20000);
                JObject idle = await Control("{}");
                TestContext.Progress.WriteLine("COST | users " + users + " | 20 s idle afterwards | calls " + ((int)idle["calls"] - (int)after["calls"]) + " | messages " + ((int)idle["messages"] - (int)after["messages"]));
            }
            finally { foreach (Pc p in pcs) p.Dispose(); }
        }
    }
}
