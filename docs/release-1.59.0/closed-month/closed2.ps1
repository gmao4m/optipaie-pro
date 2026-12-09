# STEP 2 - the SAME data folder opened by another build: reprint the CLOSED November, try to redo it,
# then run a NEW month (December) with the same situation.
try { [void]$s.Trial.StartTrial() } catch { }
. (Join-Path $W "work\closedlib.ps1")
"BUILD|" + $exe.GetName().Version + "|" + [Diagnostics.FileVersionInfo]::GetVersionInfo($exe.Location).ProductVersion
$co = Company "SARL Mois Clos"; $cid = [long]$co.Id; try { $s.CompanyContext.SetActive($cid) } catch { }
$ids = @{}; foreach ($e in $s.Employees.GetByCompany($cid, $true)) { $ids[$e.LastNameFr] = $e.Id }
"== the closed November, reprinted"
foreach ($n in "AMRANI","CHERIF","DJABRI") {
  $emp = $s.Employees.Get($ids[$n]); $p = SlipOf $ids[$n] 2026 11; Dump $n $s.Archive.GetPayslip($p.Id)
  Render $co $emp $p.Id 2026 11 $false ("nov-" + $n + "-fr-" + $Tag)
  Render $co $emp $p.Id 2026 11 $true ("nov-" + $n + "-ar-" + $Tag) }
"== run November again (no redo asked)"
$res = $s.Batch.Run($cid, 2026, 11, $null)
foreach ($x in ($res.Results | Sort-Object EmployeeName)) { "RERUN|" + $x.EmployeeName + "|" + $x.Outcome + "|" + $x.Code }
foreach ($n in "AMRANI","CHERIF","DJABRI") { $p = SlipOf $ids[$n] 2026 11; Dump ($n + " after re-run") $s.Archive.GetPayslip($p.Id) }
"== a NEW month: December, the same marks (Saturday 5/12)"
Ok ($s.Attendance.SetDayStatus($ids["AMRANI"], (D 2026 12 5), (E "AttendanceStatus" "Absent"))) "AMRANI absent Saturday 5/12 (NOT his working day)"
Ok ($s.Attendance.SetDayStatus($ids["CHERIF"], (D 2026 12 5), (E "AttendanceStatus" "Absent"))) "CHERIF absent Saturday 5/12 (his working day)"
$res = $s.Batch.Run($cid, 2026, 12, $null)
"RUN|December 2026|succeeded " + $res.Succeeded + "|failed " + $res.Failed
foreach ($n in "AMRANI","CHERIF","DJABRI") { $p = SlipOf $ids[$n] 2026 12; Dump ("DEC " + $n) $s.Archive.GetPayslip($p.Id) }
