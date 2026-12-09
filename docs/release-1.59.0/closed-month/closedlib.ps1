# Shared: render a SAVED payslip exactly as the archive reprint does (FicheService.FromPayslip),
# (1) through the program's own export, (2) the same document with the PDF's two clock fields fixed.
$OUT = Join-Path $W "closed"
$qp = [System.Reflection.Assembly]::LoadFrom((Join-Path $inst "QuestPDF.dll"))
$desk = $exe
$ficheT = $desk.GetType("OptiPaie.Desktop.Documents.FicheService")
$docT = $desk.GetType("OptiPaie.Desktop.Documents.FichePaieDocument")
Add-Type -AssemblyName PresentationFramework
if (-not [System.Windows.Application]::Current) { [void](New-Object System.Windows.Application) }
[void]$desk.GetType("OptiPaie.Desktop.Documents.PdfFonts").GetMethod("Register").Invoke($null, @())
$fiche = [Activator]::CreateInstance($ficheT)
$ns = @([IO.Path]::Combine($env:WINDIR, "Microsoft.NET", "Framework", "v4.0.30319", "netstandard.dll")) | Where-Object { Test-Path $_ }
if (-not ("OptiPaieHarness.FixedClock" -as [type])) {
$refDir = Join-Path $env:TEMP ("ophref" + [Guid]::NewGuid().ToString("N")); [void](New-Item -ItemType Directory $refDir); Copy-Item (Join-Path $inst "OptiPaie PRO.exe") (Join-Path $refDir "OptiPaieRef.exe"); Copy-Item (Join-Path $inst "QuestPDF.dll") (Join-Path $refDir "QuestPDF.dll")
$code = @"
namespace OptiPaieHarness {
  public static class FixedClock {
    public static void Render(object model, string path) {
      var m = (OptiPaie.Desktop.Documents.FichePaieModel)model;
      var doc = QuestPDF.Fluent.Document.Create(c => new OptiPaie.Desktop.Documents.FichePaieDocument(m).Compose(c));
      doc = doc.WithMetadata(new QuestPDF.Drawing.DocumentMetadata { CreationDate = new System.DateTime(2026, 12, 1), ModifiedDate = new System.DateTime(2026, 12, 1) });
      QuestPDF.Fluent.GenerateExtensions.GeneratePdf(doc, path);
    }
  }
}
"@
$cp = New-Object System.CodeDom.Compiler.CompilerParameters; $cp.GenerateInMemory = $true
foreach ($r in @((Join-Path $refDir "QuestPDF.dll"), (Join-Path $refDir "OptiPaieRef.exe"), "System.dll", "System.Core.dll") + $ns) { [void]$cp.ReferencedAssemblies.Add($r) }
$cr = (New-Object Microsoft.CSharp.CSharpCodeProvider).CompileAssemblyFromSource($cp, $code)
if ($cr.Errors.HasErrors) { $cr.Errors | ForEach-Object { "COMPILE " + $_.ToString() }; throw "helper did not compile" }
}
$metaT = $qp.GetType("QuestPDF.Drawing.DocumentMetadata")
$contT = $qp.GetType("QuestPDF.Infrastructure.IDocumentContainer")
$docCls = $qp.GetType("QuestPDF.Fluent.Document")
$genT = $qp.GetType("QuestPDF.Fluent.GenerateExtensions")
function Company($name) { $s.Companies.GetAll() | Where-Object { $_.NameFr -eq $name } | Select-Object -First 1 }
function SlipOf($empId, $y, $m) { $s.Archive.GetPayslipsByEmployee($empId) | Where-Object { $_.Status -eq 1 } | Where-Object { $r = $s.Archive.GetRun($_.RunId); $r.PeriodYear -eq $y -and $r.PeriodMonth -eq $m } | Select-Object -First 1 }
function Render($co, $emp, $slipId, $y, $m, $ar, $tag) {
  $p = $s.Archive.GetPayslip($slipId)
  $model = $fiche.FromPayslip($co, $emp, $p, $ar, $y, $m, $null)
  $real = Join-Path $OUT ($tag + "-real.pdf"); $fiche.ExportPdf($model, $real)
  $fixed = Join-Path $OUT ($tag + "-fixed.pdf")
  [OptiPaieHarness.FixedClock]::Render($model, $fixed)
  $h1 = (Get-FileHash $fixed -Algorithm SHA256).Hash.Substring(0,16)
  $bytes = [IO.File]::ReadAllBytes($real); $txt = [Text.Encoding]::GetEncoding(28591).GetString($bytes)
  $masked = [regex]::Replace($txt, "\(D:[0-9+\-Z']+\)", "(D:masked)")
  $sha = [Security.Cryptography.SHA256]::Create(); $h2 = ([BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::GetEncoding(28591).GetBytes($masked))) -replace "-","").Substring(0,16)
  "PDF|" + $tag + "|fixed-clock sha " + $h1 + "|program export sha (clock masked) " + $h2 + "|size " + $bytes.Length
}
function Dump($label, $p) {
  $lines = ($p.Details | Sort-Object DisplayOrder | ForEach-Object { $_.LabelFr + "=" + $_.Amount.ToString("0.00") + $(if ($_.Quantity) { "(" + $_.Quantity + ")" } else { "" }) }) -join "; "
  "SLIP|" + $label + "|id " + $p.Id + "|jours " + $p.WorkedDays + "/" + $p.WorkableDays + "|brut " + $p.SalaireBrut.ToString("0.00") + "|cnas " + $p.CnasEmployee.ToString("0.00") + "|imposable " + $p.BaseImposable.ToString("0.00") + "|irg " + $p.Irg.ToString("0.00") + "|net " + $p.NetSalaire.ToString("0.00") + "|" + $lines
}
