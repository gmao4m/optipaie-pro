# STEP 1 - the OLD build (published 1.58.0): a customer-like November, an « absent » typed on a day that is
# NOT a working day for the employee (Saturday, the company works Sunday-Thursday). Closed, then printed.
try { [void]$s.Trial.StartTrial() } catch { }
. (Join-Path $W "work\closedlib.ps1")
"BUILD|" + $exe.GetName().Version + "|" + [Diagnostics.FileVersionInfo]::GetVersionInfo($exe.Location).ProductVersion
$co = [Activator]::CreateInstance((T "Company")); $co.NameFr = "SARL Mois Clos"; $co.Nif = "000000000000002"
$cid = [long]$s.Companies.Create($co).Value; try { $s.CompanyContext.SetActive($cid) } catch { }
$cal = $s.WorkCalendar.GetSettings($cid); "WEEK|company works Mon " + $cal.WorkMon + " Tue " + $cal.WorkTue + " Wed " + $cal.WorkWed + " Thu " + $cal.WorkThu + " Fri " + $cal.WorkFri + " Sat " + $cal.WorkSat + " Sun " + $cal.WorkSun + "|basis " + $cal.ProrationBasis
$ids = @{}
foreach ($n in "AMRANI","CHERIF","DJABRI") {
  $e = [Activator]::CreateInstance((T "Employee")); $e.CompanyId = $cid; $e.LastNameFr = $n; $e.FirstNameFr = "Test"; $e.Poste = "Agent"
  $e.Gender = (E "Gender" "Male"); $e.MaritalStatus = (E "MaritalStatus" "Single"); $e.PaymentMode = (E "PaymentMode" "Cash"); $e.ContractType = (E "ContractType" "Cdi")
  $e.HireDate = (D 2020 1 1); $e.BaseSalary = [decimal]40000; $e.IsActive = $true
  $id = [long]$s.Employees.Create($e).Value; [void]$s.Contracts.Activate([long]$s.Contracts.CreateDraftFromEmployee($id).Value); $ids[$n] = $id }
# CHERIF works Saturday too (his own week) - his Saturday absence is a real absence (control).
$c = $s.Employees.Get($ids["CHERIF"]); $c.UsesOwnSchedule = $true; $c.SchedSat = $true; Ok ($s.Employees.Update($c)) "CHERIF works Saturday"
Ok ($s.Attendance.SetDayStatus($ids["AMRANI"], (D 2026 11 7), (E "AttendanceStatus" "Absent"))) "AMRANI absent Saturday 7/11 (NOT his working day)"
Ok ($s.Attendance.SetDayStatus($ids["CHERIF"], (D 2026 11 7), (E "AttendanceStatus" "Absent"))) "CHERIF absent Saturday 7/11 (his working day)"
$res = $s.Batch.Run($cid, 2026, 11, $null)
"CLOSE|November 2026|succeeded " + $res.Succeeded + "|failed " + $res.Failed
foreach ($n in "AMRANI","CHERIF","DJABRI") {
  $emp = $s.Employees.Get($ids[$n]); $p = SlipOf $ids[$n] 2026 11; Dump $n $s.Archive.GetPayslip($p.Id)
  Render $s.Companies.Get($cid) $emp $p.Id 2026 11 $false ("nov-" + $n + "-fr-" + $Tag)
  Render $s.Companies.Get($cid) $emp $p.Id 2026 11 $true ("nov-" + $n + "-ar-" + $Tag) }
