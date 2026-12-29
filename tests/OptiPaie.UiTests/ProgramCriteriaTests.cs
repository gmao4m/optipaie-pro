using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using OptiPaie.Desktop.Localization;

namespace OptiPaie.UiTests
{
    /// <summary>1.65.0: the evaluation criteria the program writes itself must have an Arabic name for the Arabic screens.</summary>
    [TestFixture]
    public sealed class ProgramCriteriaTests
    {
        [Test]
        public void Every_criterion_written_by_the_program_has_an_arabic_name()
        {
            string root = TestContext.CurrentContext.TestDirectory;
            while (root != null && !File.Exists(Path.Combine(root, "OptiPaie.sln"))) root = Path.GetDirectoryName(root);
            Assert.That(root, Is.Not.Null, "the repository was not found");

            string sql = File.ReadAllText(Path.Combine(root, @"src\OptiPaie.Data\Sql\Migrations\0028_PerformanceRebuild.sql"));
            string demo = File.ReadAllText(Path.Combine(root, @"src\OptiPaie.Services\DemoDataSeeder.cs"));
            var names = Regex.Matches(sql, @"Department IS NULL\), '((?:[^']|'')+)'").Cast<Match>().Select(m => m.Groups[1].Value.Replace("''", "'"))
                .Concat(Regex.Matches(demo, @"(?:Crit|Kpi)\(""([^""]+)""").Cast<Match>().Select(m => m.Groups[1].Value))
                .Concat(new[] { "Modèle de base", "Grille de l'entreprise (1 à 5)" })
                .Concat(OptiPaie.Services.PerformanceService.QuickDefaultCriteria).Distinct().ToList();

            Assert.That(names.Count, Is.GreaterThanOrEqualTo(19), "the criteria were not read from the sources");
            Assert.That(names.Where(n => !UiNames.IsProgramCriterion(n)).ToList(), Is.Empty, "no Arabic name");
        }
    }
}
