# THE SPEED CHECK ON THIS PC (1.66.0). Seconds are only fair between two versions measured on the same machine, in the same hour.
# It builds the last PUBLISHED release (its git tag) in a temporary copy, then measures it and this version in turn, $Rounds times each:
# old, new, new, old, ... Medians are compared with the release rule: an action is slower when it takes more than 1.5 x AND 0.5 s more.
#   powershell -ExecutionPolicy Bypass -File tools\speed-check.ps1 [-Rounds 3] [-Against v1.65.0]
# This version must be built first (Release). Report: tests\OptiPaie.UiTests\bin\Release\speed-same-pc.md. Exit 1 = something is slower.
param([int]$Rounds = 3, [string]$Against = "")
$ErrorActionPreference = "Stop"; $inv = [Globalization.CultureInfo]::InvariantCulture
$root = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
[xml]$props = Get-Content (Join-Path $root "Directory.Build.props"); $now = ([string]$props.Project.PropertyGroup.Version).Trim()
if (-not $Against) {
  $Against = git -C $root tag --list "v*" | Where-Object { $_ -match '^v\d+\.\d+\.\d+$' -and [version]$_.Substring(1) -lt [version]$now } | Sort-Object { [version]$_.Substring(1) } | Select-Object -Last 1 }
if (-not $Against) { throw "no published release tag found (git fetch --tags)" }
$old = Join-Path ([IO.Path]::GetTempPath()) ("optipaie-speed-" + $Against)
if (-not (Test-Path $old)) { git -C $root worktree add -q --detach $old $Against; if ($LASTEXITCODE) { throw "cannot open $Against" } }
$proj = "tests\OptiPaie.UiTests\OptiPaie.UiTests.csproj"
Push-Location $old; dotnet build $proj -c Release --nologo -v q | Out-Null; $code = $LASTEXITCODE; Pop-Location; if ($code) { throw "$Against does not build" }
function Wait-Quiet { $n = 0; while ($n -lt 3) { if ((Get-Counter '\Processor(_Total)\% Processor Time' -SampleInterval 5).CounterSamples[0].CookedValue -lt 40) { $n++ } else { $n = 0 } } }
function Measure-One($dir) {
  Wait-Quiet; $csv = Join-Path $dir "tests\OptiPaie.UiTests\bin\Release\speed-now.csv"; Remove-Item $csv -ErrorAction SilentlyContinue
  Push-Location $dir; dotnet test $proj -c Release --no-build --nologo --filter "TestCategory=SpeedCheck" | Out-Null; Pop-Location  # its own verdict is not used here
  if (-not (Test-Path $csv)) { throw "nothing measured in $dir" }; Import-Csv $csv }
function Get-Median($v) { $s = @($v | Sort-Object); if ($s.Count % 2) { $s[($s.Count - 1) / 2] } else { ($s[$s.Count / 2 - 1] + $s[$s.Count / 2]) / 2 } }
$runs = @{ old = @(); new = @() }
for ($i = 0; $i -lt $Rounds; $i++) { foreach ($w in $(if ($i % 2) { "new", "old" } else { "old", "new" })) {
  $dir = if ($w -eq "old") { $old } else { $root }; $runs[$w] += , (Measure-One $dir); Write-Host ("round " + ($i + 1) + " " + $w + " done " + (Get-Date -Format HH:mm:ss)) } }
$bad = @(); $sumOld = 0; $sumNew = 0
$md = @("## Speed on this PC: $Against (published) and $now, $Rounds runs each, in turn", "", "| action | $Against s | $now s | requests | verdict |", "|---|---:|---:|---|---|")
foreach ($a in $runs.new[0].action) {
  $o = @($runs.old | ForEach-Object { $_ | Where-Object action -eq $a }); $n = @($runs.new | ForEach-Object { $_ | Where-Object action -eq $a }); if (-not $o.Count) { continue }
  $so = Get-Median ($o | ForEach-Object { [double]::Parse($_.seconds, $inv) }); $sn = Get-Median ($n | ForEach-Object { [double]::Parse($_.seconds, $inv) })
  $qo = [int]$o[0].queries; $qn = [int]$n[0].queries; $sumOld += $so; $sumNew += $sn
  $v = if ($qn -gt $qo * 1.25 + 20) { "MORE REQUESTS" } elseif ($sn -gt $so * 1.5 -and $sn -gt $so + 0.5) { "SLOWER" } else { "ok" }
  if ($v -ne "ok") { $bad += "$v`: $a - $($sn.ToString('0.00',$inv)) s, was $($so.ToString('0.00',$inv)) s" }
  $md += "| $a | $($so.ToString('0.00',$inv)) | $($sn.ToString('0.00',$inv)) | $qo -> $qn | $v |" }
$md += "| **all together** | **$($sumOld.ToString('0.00',$inv))** | **$($sumNew.ToString('0.00',$inv))** | | |", "", $(if ($bad) { "**Slower - tell the owner in the FIRST LINE:** " + ($bad -join "; ") } else { "**Nothing is slower than $Against on this PC.**" })
$out = Join-Path $root "tests\OptiPaie.UiTests\bin\Release\speed-same-pc.md"; $md | Out-File $out -Encoding utf8; $md
git -C $root worktree remove --force $old
if ($bad) { exit 1 }
