using System;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using OptiPaie.Core.Licensing;

namespace OptiPaie.Tests
{
    /// <summary>1.66.0: what a customer may type in the online box. The server's twin is backend/scripts/online-keys.test.ts.</summary>
    [TestFixture]
    public sealed class OnlineKeyTests
    {
        [TestCase("ONLINE-ABCDE-FGHJK-LMNPQ", "ONLINE-ABCDE-FGHJK-LMNPQ")]
        [TestCase("  online abcde fghjk lmnpq ", "ONLINE-ABCDE-FGHJK-LMNPQ")]
        [TestCase("online--abcde – fghjk—lmnpq-", "ONLINE-ABCDE-FGHJK-LMNPQ")]
        [TestCase("OnlineABCDEfghjkLMNPQ", "ONLINE-ABCDE-FGHJK-LMNPQ")]
        [TestCase("mod pay abcd efgh jklm", "MOD-PAY-ABCD-EFGH-JKLM")]
        [TestCase("MOD-PAY-ABCD-EFGH-JKLM", "MOD-PAY-ABCD-EFGH-JKLM")]
        [TestCase(" something-else ", "SOMETHING-ELSE")]
        [TestCase("", "")]
        [TestCase(null, "")]
        public void The_key_is_read_whatever_the_spaces_dashes_and_case(string typed, string expected)
        {
            Assert.That(OnlineKey.Canonical(typed), Is.EqualTo(expected));
        }

        [TestCase("PAY-ABCD-EFGH-JKLM", true)]
        [TestCase("pay abcd efgh jklm", true)]
        [TestCase("OFF-ABCD-EFGH-JKLM", true)]
        [TestCase("ONLINE-ABCDE-FGHJK-LMNPQ", false)]
        [TestCase("MOD-PAY-ABCD-EFGH-JKLM", false)]
        [TestCase("PAY-12", false)]
        [TestCase("", false)]
        [TestCase(null, false)]
        public void A_licence_key_is_recognised(string typed, bool licence)
        {
            Assert.That(OnlineKey.IsLicenceKey(typed), Is.EqualTo(licence));
        }
    }
}
