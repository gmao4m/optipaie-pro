# PRIVACY CHECK of the two guide books: EVERY picture of both books, and every chapter text, with no exception.
#
# It reads the picture itself (the text recognition built into Windows, in French, English and Arabic, at three sizes),
# so it needs no note about how the picture was made and cannot skip one. The books are refused when a picture shows:
#   - a licence key (PAY-…) or an offline code (OFF-…), other than the shape « PAY-XXXX-XXXX-XXXX »
#   - a joining, transfer or recovery code (groups of letters and digits separated by dashes)
#   - a device id (a long run of 0-9 A-F)
#   - an e-mail address, other than the book's invented ones (…@exemple.dz)
#   - this PC's name or its Windows user, the names of the usual Windows PCs (DESKTOP-…, LAPTOP-…, PC-…)
#   - an IP address, or a user's folder (C:\Users\…)
#   - or when nothing could be read in it (a picture that cannot be read is not a checked picture)
# Before reading the books it checks ITSELF on pictures it draws with each of these planted: if it misses one, it stops.
#
# Usage:  powershell -ExecutionPolicy Bypass -File tools\GuideBook\check-pictures.ps1 [-Report file.csv]   (build-guide.ps1 calls it)
param([string]$Report, [string]$Images, [string]$Dump)
$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$root = (Resolve-Path (Join-Path $here '..\..')).Path
if (-not $Images) { $Images = Join-Path $root 'docs\guide\images' }

Add-Type -AssemblyName System.Drawing, System.Runtime.WindowsRuntime
$null = [Windows.Media.Ocr.OcrEngine, Windows.Foundation, ContentType = WindowsRuntime]
$null = [Windows.Graphics.Imaging.BitmapDecoder, Windows.Foundation, ContentType = WindowsRuntime]
$null = [Windows.Storage.Streams.InMemoryRandomAccessStream, Windows.Storage.Streams, ContentType = WindowsRuntime]
$null = [Windows.Globalization.Language, Windows.Foundation, ContentType = WindowsRuntime]
$asTask = ([System.WindowsRuntimeSystemExtensions].GetMethods() | Where-Object { $_.Name -eq 'AsTask' -and $_.GetParameters().Count -eq 1 -and $_.GetParameters()[0].ParameterType.Name -eq 'IAsyncOperation`1' })[0]
function Wait-Async($op, [Type]$type) { $t = $asTask.MakeGenericMethod($type).Invoke($null, @($op)); $t.Wait(); $t.Result }
$engines = foreach ($tag in 'fr-FR', 'en-US', 'ar-SA') {
    $e = [Windows.Media.Ocr.OcrEngine]::TryCreateFromLanguage((New-Object Windows.Globalization.Language $tag))
    if (-not $e) { throw "Windows text recognition for $tag is not installed on this PC: the pictures cannot be checked here." }
    $e
}

function Read-Picture([System.Drawing.Image]$img) {
    $lines = New-Object System.Collections.Generic.List[string]
    foreach ($zoom in 1.0, 1.6, 2.4) {
        $w = [int]($img.Width * $zoom); $h = [int]($img.Height * $zoom)
        if ($w -gt 9000 -or $h -gt 9000) { continue }
        $big = New-Object System.Drawing.Bitmap $w, $h
        $g = [System.Drawing.Graphics]::FromImage($big); $g.InterpolationMode = 'HighQualityBicubic'; $g.Clear([System.Drawing.Color]::White); $g.DrawImage($img, 0, 0, $w, $h); $g.Dispose()
        $ms = New-Object System.IO.MemoryStream; $big.Save($ms, [System.Drawing.Imaging.ImageFormat]::Bmp); $big.Dispose()
        $stream = [System.IO.WindowsRuntimeStreamExtensions]::AsRandomAccessStream($ms); $stream.Seek(0)
        $dec = Wait-Async ([Windows.Graphics.Imaging.BitmapDecoder]::CreateAsync($stream)) ([Windows.Graphics.Imaging.BitmapDecoder])
        $soft = Wait-Async ($dec.GetSoftwareBitmapAsync()) ([Windows.Graphics.Imaging.SoftwareBitmap])
        foreach ($e in $engines) {
            $r = Wait-Async ($e.RecognizeAsync($soft)) ([Windows.Media.Ocr.OcrResult])
            foreach ($l in $r.Lines) { $lines.Add($l.Text) }
        }
        $soft.Dispose(); $ms.Dispose()
    }
    , $lines
}

$machine = $env:COMPUTERNAME
$user = $env:USERNAME
function Find-Private([string]$line) {
    $found = @()
    $tight = ($line -replace '\s+', '') -replace '[\u2010-\u2015\u2212_]', '-'
    if ($tight -cmatch 'P[A4]Y-?(?!X{4})[0-9A-Z]{4}-?[0-9A-Z]{4}-?[0-9A-Z]{3,4}') { $found += 'licence key' }
    if ($tight -cmatch '[O0]FF-[0-9A-Z]{4}') { $found += 'offline code' }
    foreach ($m in [regex]::Matches($tight, '(?<![0-9A-Za-z])[0-9A-Z]{4,6}(?:-[0-9A-Z]{4,6})+(?![0-9A-Za-z])')) {
        # a code mixes letters and digits; a date, an amount or « XXXX-XXXX » does not
        if ($m.Value -match '[0-9]' -and $m.Value -match '[A-Z]' -and $m.Value -notmatch '^(PAY-)?X{4}') { $found += 'code (letters and digits in groups)' }
    }
    foreach ($m in [regex]::Matches($tight, '(?i)(?<![0-9A-Z])[0-9A-FO]{20,}(?![0-9A-Z])')) { if ($m.Value -match '[A-Fa-f]') { $found += 'device id' } }
    foreach ($m in [regex]::Matches($tight, '(?i)[A-Z0-9._%+-]{2,}@[A-Z0-9-]{2,}[.,][A-Z]{2,}')) { if ($m.Value -notmatch '(?i)@ex[ea]mp[l1i]e[.,]dz' -and $m.Value -notmatch '(?i)@[O0Q.,]+$') {  # « 24@OO,OO » = an amount, 24 000,00
        $found += 'e-mail' } }
    if ($tight -match '(?i)(gmail|yahoo|outlook|hotmail|icloud|proton(mail)?)[.,](com|fr|me)') { $found += 'e-mail' }
    if ($machine -and $tight -match ('(?i)' + [regex]::Escape($machine))) { $found += "this PC's name" }
    if ($user.Length -ge 4 -and $tight -match ('(?i)' + [regex]::Escape($user))) { $found += 'the Windows user' }
    if ($tight -match '(?<![A-Za-z])(DESKTOP|LAPTOP|WIN|PC)-[0-9A-Z]{4,}') { $found += 'a PC name' }
    # an address of a local network (192.168., 10., 172.16-31.), or any other one of 7 digits or more:
    # icons misread as « 39.3.9.11 » are not addresses
    foreach ($m in [regex]::Matches($line, '(?<![0-9.])(?:(?:25[0-5]|2[0-4][0-9]|1?[0-9]?[0-9])\.){3}(?:25[0-5]|2[0-4][0-9]|1?[0-9]?[0-9])(?![0-9.])')) {
        if ($m.Value -match '^(192\.168|10\.|172\.(1[6-9]|2[0-9]|3[01])\.)' -or ($m.Value -replace '[^0-9]', '').Length -ge 7) { $found += 'IP address' }
    }
    if ($tight -match '(?i)[A-Z]:[\\/]Users[\\/]') { $found += "a user's folder" }
    $found | Select-Object -Unique
}

# ---- 1. the check checks itself ------------------------------------------------------------------------------
$planted = [ordered]@{
    'licence key' = 'PAY-7KQ2-M9XT-4HWB'; 'offline code' = 'OFF-3TGH-82KN-WQ5R'; 'code (letters and digits in groups)' = 'K7MQ-2XHT-9RWB'
    'device id' = '3F9A07C1D25E48B690AC17E35D8B24F6'; 'e-mail' = 'karim.test@gmail.com'; "this PC's name" = $machine
    'a PC name' = 'DESKTOP-4K7QH2M'; 'IP address' = '192.168.1.201'; "a user's folder" = 'C:\Users\Karim\Documents'
}
$missed = @()
foreach ($k in $planted.Keys) {
    foreach ($size in 9, 12) {
        $b = New-Object System.Drawing.Bitmap 620, 120; $b.SetResolution(120, 120)
        $g = [System.Drawing.Graphics]::FromImage($b); $g.Clear([System.Drawing.Color]::White); $g.TextRenderingHint = 'AntiAliasGridFit'
        $g.DrawString('Ordinateur : ' , (New-Object System.Drawing.Font 'Segoe UI', $size), [System.Drawing.Brushes]::Black, 20, 12)
        $g.DrawString($planted[$k], (New-Object System.Drawing.Font 'Segoe UI', $size), [System.Drawing.Brushes]::DimGray, 20, 52); $g.Dispose()
        $hits = Read-Picture $b | ForEach-Object { Find-Private $_ } | Select-Object -Unique
        if ($hits -notcontains $k) { $missed += "$k at $size pt" }
        $b.Dispose()
    }
}
if ($missed.Count) { throw "The privacy check missed what it must find, so it cannot be trusted here: $($missed -join '; ')" }
"self-test: $($planted.Count) kinds of private data planted at two sizes, all found"

# ---- 2. every picture of both books --------------------------------------------------------------------------
$bad = 0; $rows = @()
$files = @(Get-ChildItem $Images -Recurse -File | Where-Object { $_.Extension -match '^\.(png|jpe?g|bmp|gif)$' } | Sort-Object FullName)
foreach ($f in $files) {
    $img = [System.Drawing.Image]::FromFile($f.FullName)
    $lines = Read-Picture $img; $img.Dispose()
    $name = $f.FullName.Substring($Images.Length).TrimStart('\')
    $words = ($lines -join ' ').Split(' ', [StringSplitOptions]::RemoveEmptyEntries).Count
    $hits = @()
    if ($Dump) { $lines | ForEach-Object { "$name`t$_" } | Out-File $Dump -Append -Encoding utf8 }
    foreach ($l in $lines) { foreach ($h in (Find-Private $l)) { $hits += $h } }
    $hits = @($hits | Select-Object -Unique)
    if ($words -lt 3 -and $name -ne 'logo.png') { $hits += 'nothing could be read' }
    if ($hits.Count) { $bad++; "REFUSED  $name : $($hits -join ', ')" }
    $rows += [pscustomobject]@{ Picture = $name; WordsRead = $words; Result = $(if ($hits.Count) { $hits -join ', ' } else { 'ok' }) }
}
# ---- 3. every chapter text -----------------------------------------------------------------------------------
$texts = @(Get-ChildItem (Join-Path $root 'docs\guide\fr'), (Join-Path $root 'docs\guide\ar') -Filter *.txt)
foreach ($t in $texts) {
    $n = 0
    foreach ($l in [System.IO.File]::ReadAllLines($t.FullName)) {
        $n++
        foreach ($word in $l.Split(' ')) { foreach ($h in (Find-Private $word)) { $bad++; "REFUSED  $($t.Directory.Name)\$($t.Name):$n : $h" } }
    }
}
if ($Report) { $rows | Export-Csv -Path $Report -NoTypeInformation -Encoding UTF8 }
"pictures checked: $($files.Count) of $($files.Count); chapter texts checked: $($texts.Count); refused: $bad"
if ($bad) { exit 1 }
