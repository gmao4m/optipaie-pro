using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using NUnit.Framework;
using OptiPaie.Core.Dtos;
using OptiPaie.Core.Entities;
using OptiPaie.Core.Primitives;
using OptiPaie.Data.Context;
using OptiPaie.Data.Migrations;
using OptiPaie.Services;
using OptiPaie.Services.ImportExport;
using OptiPaie.Services.Validation;

namespace OptiPaie.Tests
{
    /// <summary>
    /// Proof P1 of the import brief: a customer's own file, on a temporary database made by the migrations. [Explicit]:
    /// runs only when IMPORTCHECK_FILE names the file. The output names rows by number and columns by title; a value is
    /// printed only for the non-personal columns, every other value is replaced by its shape.
    /// </summary>
    [TestFixture, Explicit]
    public sealed class ImportCheckClientHarness
    {
        private static readonly string[] Safe =
        {
            "Sexe", "Personnes à charge", "Mode de paiement", "Type de contrat", "Situation familiale", "Actif", "Fin de contrat",
            "Solde", "Date de recrutement", "Salaire de base", "Indemnité", "Avec ou sans contrat"
        };

        private static string Shape(string v)
        {
            if (string.IsNullOrEmpty(v)) return "vide";
            if (v.All(char.IsDigit)) return v.Length + " chiffres" + (v.StartsWith("000") ? " commençant par trois zéros" : v.StartsWith("0") ? " commençant par un zéro" : "");
            return v.Length + " caractères";
        }

        private static string Mask(ImportIssue n)
        {
            if (Safe.Any(s => n.Column.StartsWith(s, StringComparison.Ordinal))) return n.Message;
            return Regex.Replace(n.Message, "« (.*?) »", m => "« " + Shape(m.Groups[1].Value) + " »");
        }

        [Test]
        public void P1_the_customers_file()
        {
            string file = Environment.GetEnvironmentVariable("IMPORTCHECK_FILE");
            string outPath = Environment.GetEnvironmentVariable("IMPORTCHECK_OUT");
            if (string.IsNullOrEmpty(file) || !File.Exists(file)) Assert.Ignore("IMPORTCHECK_FILE not set");

            string dir = Path.Combine(Path.GetTempPath(), "optipaie-p1-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            var sb = new StringBuilder();
            try
            {
                SqliteTypeHandlers.Register();
                var factory = new SqliteConnectionFactory(Path.Combine(dir, "p1.db"));
                using (var c = factory.CreateOpenConnection()) new MigrationRunner(c).Run();
                var uow = new UnitOfWorkFactory(factory);
                long company = new CompanyService(uow, new CompanyValidator(), OptiPaie.Core.Security.AccessContext.Unrestricted)
                    .Create(new Company { NameFr = "SARL Test", Nif = "000000000000000" }).Value;
                var io = new EmployeeImportExportService(uow, new EmployeeValidator(), OptiPaie.Core.Security.AccessContext.Unrestricted);

                ImportTable t = EmployeeImportExportService.ForEmployees(io.Read(file));
                ImportPreview p = io.BuildPreview(company, t, null);
                sb.AppendLine("Aperçu : " + p.TotalRows + " ligne(s) · à créer " + p.NewCount + " · déjà présents " + p.DuplicateCount
                    + " · sans nom/prénom " + p.ErrorCount + " · valeurs complétées " + p.CompletedCount);
                sb.AppendLine("Colonnes manquantes : " + (p.MissingColumns.Count == 0 ? "aucune" : string.Join(", ", p.MissingColumns)));
                sb.AppendLine("Colonnes ignorées : " + (p.IgnoredColumns.Count == 0 ? "aucune" : string.Join(", ", p.IgnoredColumns)));
                sb.AppendLine("Colonnes calculées par le programme : " + (p.CalculatedColumns.Count == 0 ? "aucune" : string.Join(", ", p.CalculatedColumns)));

                Result<ImportSummary> done = io.Commit(company, t, null, DuplicateResolution.SkipDuplicates, "client.xlsx");
                sb.AppendLine("Import : " + (done.IsSuccess
                    ? "créés " + done.Value.Created + ", contrats en vigueur " + done.Value.ActiveContracts + ", déjà présents " + done.Value.SkippedDuplicates + ", non importés " + done.Value.NotImported
                    : "ÉCHEC " + done.Error));
                if (done.IsSuccess)
                {
                    int n = 0;
                    foreach (ImportRowPreview r in done.Value.Rows)
                    {
                        n++;
                        sb.AppendLine("Ligne " + r.RowNumber + " · Employé " + n + " · " + r.Status
                            + (r.Notes.Count == 0 ? " · rien à finir" : ""));
                        foreach (ImportIssue x in r.Notes) sb.AppendLine("    " + x.Column + " — " + Mask(x));
                        foreach (ImportIssue x in r.Issues) sb.AppendLine("    BLOQUANT " + x.Column + " — " + Mask(x));
                    }
                    // Byte for byte: each identifier as stored against the same cell of the file.
                    List<Employee> stored = new EmployeeService(uow, new EmployeeValidator(), OptiPaie.Core.Security.AccessContext.Unrestricted)
                        .GetByCompany(company, true).OrderBy(e => e.Id).ToList();
                    int nssCol = EmployeeImportColumns.FindHeader(EmployeeImportColumns.ByKey(EmployeeImportColumns.Nss), t.Headers);
                    int idCol = EmployeeImportColumns.FindHeader(EmployeeImportColumns.ByKey(EmployeeImportColumns.NationalId), t.Headers);
                    int same = 0, compared = 0;
                    for (int i = 0; i < stored.Count && i < t.Rows.Count; i++)
                    {
                        foreach (var pair in new[] { (nssCol, stored[i].Nss), (idCol, stored[i].NationalId) })
                        {
                            if (pair.Item1 < 0) continue;
                            string cell = (t.Rows[i][pair.Item1] ?? string.Empty).Trim();
                            if (cell.Length == 0) continue;
                            compared++;
                            if (string.Equals(cell, pair.Item2, StringComparison.Ordinal)) same++;
                        }
                    }
                    sb.AppendLine("Identifiants identiques octet pour octet au fichier : " + same + " / " + compared);
                    // The identifiers, by shape only, as stored.
                    foreach (Employee e in new EmployeeService(uow, new EmployeeValidator(), OptiPaie.Core.Security.AccessContext.Unrestricted).GetByCompany(company, true).OrderBy(e => e.Id))
                        sb.AppendLine("Stocké : N° SS " + Shape(e.Nss) + " · pièce d'identité " + Shape(e.NationalId) + " · sexe " + e.Gender + " · salaire " + (e.BaseSalary > 0 ? "lu" : "0"));
                }
            }
            finally
            {
                System.Data.SQLite.SQLiteConnection.ClearAllPools();
                try { Directory.Delete(dir, true); } catch (IOException) { }
            }
            if (!string.IsNullOrEmpty(outPath)) File.WriteAllText(outPath, sb.ToString(), new UTF8Encoding(true));
            TestContext.Out.WriteLine(sb.ToString());
        }
    }
}
