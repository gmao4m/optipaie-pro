using System;
using System.IO;
using NUnit.Framework;
using OptiPaie.Admin.Api;

namespace OptiPaie.AdminTests
{
    [TestFixture]
    public sealed class AdminPathsTests
    {
        /// <summary>1.66.0: the owner's saved sign-in stays where it has always been, outside the install folder: an update keeps it.</summary>
        [Test]
        public void The_saved_sign_in_stays_where_it_was()
        {
            Assert.That(AdminPaths.Local, Is.EqualTo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OptiPaie PRO Admin")));
        }

        [TestCase("unused", true, null, "Pas encore utilisée")]
        [TestCase("unused", false, "SARL X", "Pas encore utilisée (faite pour SARL X)")]
        [TestCase("used", true, "SARL X", "SARL X")]
        [TestCase("revoked", true, null, "Annulée")]
        public void The_record_says_who_used_a_key(string status, bool onDemand, string company, string expected)
        {
            Assert.That(new OnlineKeyRow { Status = status, OnDemand = onDemand, CompanyName = company }.WhoDisplay, Is.EqualTo(expected));
        }
    }
}
