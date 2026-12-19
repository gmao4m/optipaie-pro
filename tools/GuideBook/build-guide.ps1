# Rebuilds both guide books (French + Arabic) from docs/guide/.
#   text      : docs/guide/fr/*.txt, docs/guide/ar/*.txt (one file per chapter, 00-book.txt = cover, contents, words)
#   pictures  : docs/guide/images/fr/*.png, docs/guide/images/ar/*.png, docs/guide/images/logo.png
#   output    : docs/guide/out/OptiPaie-PRO-Guide-FR-<version>.pdf and ...-AR-<version>.pdf
# The version on the cover is the program's version (Directory.Build.props), read at build time.
# Usage:  powershell -ExecutionPolicy Bypass -File tools\GuideBook\build-guide.ps1
$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$root = (Resolve-Path (Join-Path $here '..\..')).Path
# Privacy first: every picture and every text is read; one key, code, e-mail or machine name and no book is built.
& powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $here 'check-pictures.ps1')
if ($LASTEXITCODE -ne 0) { throw 'A picture or a text shows something private (see the list above). No book was built.' }
dotnet build (Join-Path $here 'GuideBook.csproj') -c Release --nologo -v q
if ($LASTEXITCODE -ne 0) { throw 'GuideBook build failed' }
& (Join-Path $here 'bin\Release\GuideBook.exe') build $root
if ($LASTEXITCODE -ne 0) { throw "GuideBook stopped with code $LASTEXITCODE (a picture is missing?)" }
