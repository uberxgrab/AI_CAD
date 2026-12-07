# The runtime checks of the room review window (docs/SIZING_REVIEW_PLAN.md: R1-R8 of phase P0, carried over to the real session of
# phase C1), the headless half on AutoCAD 2023: accoreconsole.
#
#   powershell -File tests\ReviewSpike\run-acad-spike.ps1 [-Acc <accoreconsole.exe>] [-TimeoutSec 180] [-NoBuild]
#
# accoreconsole has no Windows.PaletteSet (AcMgd) and no window, so the review window itself is NOT created here
# (HVACAI_REVIEW_HOST=none); what runs is everything under it, with the same code the palette calls: the review session on five
# draft rooms (HVAC-ROOM-DRAFT), the flags and the summary, the labels and the transient highlight (R3), zoom by SetCurrentView
# outside a command (R4), the queued writes run by the hidden command HVACREVIEWDO (switch room/shaft, delete, rename, Commit,
# Cancel; the script itself plays the role of SendStringToExecute here), database events on a write, an erase and U (R6),
# U after Commit and after Cancel, HVACREVIEW reopening, SetImpliedSelection (R7). R1 (palette), the real mouse (R2), grips and
# typing (R7, R9) and drawing switches (R8) need a window: ZWCAD runs them (tests\Zw\run-zw-tests.ps1 -Suite palette), and
# docs/MANUAL_TESTS.md lists what only a person can check on either CAD.
#
# Safety: the production add-in DLL is copied and run in a separate accoreconsole with /isolate (own profile folder),
# SECURELOAD 0 before NETLOAD and 1 before QUIT, on a COPY of the template. acad.exe is never started or touched.
# The add-in is built with the normal command (cad_addin\bin\x64\Debug\net48), which no running CAD of ours holds.
# Exit code 0: every check passed; 1 failed checks; 2 the run did not finish.
param(
    [string]$Acc = 'C:\Program Files\Autodesk\AutoCAD 2023\accoreconsole.exe',
    [int]$TimeoutSec = 180,
    [switch]$NoBuild,
    [string]$Work = ''
)

$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
if (-not (Test-Path -LiteralPath $Acc)) { Write-Error "accoreconsole.exe not found: $Acc"; exit 2 }
if (-not $NoBuild) {
    $out = & dotnet build (Join-Path $repo 'cad_addin\HvacAiCadAddin.csproj') -c Debug -p:Platform=x64 2>&1
    if ($LASTEXITCODE -ne 0) { $out | Select-Object -Last 15 | ForEach-Object { Write-Output $_ }; Write-Error 'build failed'; exit 2 }
}
$addinSrc = Join-Path $repo 'cad_addin\bin\x64\Debug\net48\HvacAiCadAddin.dll'
if (-not (Test-Path -LiteralPath $addinSrc)) { Write-Error "missing $addinSrc (build first)"; exit 2 }

$stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
if (-not $Work) { $Work = Join-Path $env:TEMP "HvacReviewRuntime\$stamp\acad" }
$iso = Join-Path $env:TEMP 'HvacReviewRuntime\iso-acad'
New-Item -ItemType Directory -Force $Work, $iso | Out-Null
$addin = Join-Path $Work 'HvacAiCadAddin.dll'
Copy-Item -LiteralPath $addinSrc $addin -Force
$dwg = Join-Path $Work 'review_work.dwg'
Copy-Item -LiteralPath (Join-Path $repo 'CAD\MEP_DWT_3.dwg') $dwg -Force
$log = Join-Path $Work 'review.log'
Remove-Item $log -ErrorAction SilentlyContinue

$env:HVACAI_TEST = '1'
$env:HVACAI_REVIEW_HOST = 'none'
$env:HVACAI_REVIEW_LOG = $log
$env:HVACAI_REVIEW_QUITFILE = (Join-Path $Work 'done.txt')
$env:HVACAI_TEST_WORK = $Work

# The test command runs the steps up to its next wait and returns. A queued string (the window code's HVACREVIEWDO and U) only
# runs after the script has ended in accoreconsole, so here the script itself runs HVACREVIEWDO (the button's write) and U
# (the undo of that write) between the calls, in the order the steps wait for them: switch room/shaft, delete, rename, Commit,
# Cancel (five pairs). Then phase C3: add from a polyline (HVACREVIEWDO), add around a point with -BOUNDARY (HVACREVIEWDO; accoreconsole
# has no BOUNDARY command, so only the refusal is checked and no U follows), Commit (HVACREVIEWDO), U of the Commit. Calls after the
# last step do nothing. Phase D1 follows (see below).
$lines = @('SECURELOAD', '0', 'NETLOAD', "`"$addin`"")
$lines += 'HVACREVIEWTEST'
for ($i = 0; $i -lt 5; $i++) { $lines += @('HVACREVIEWDO', 'HVACREVIEWTEST', '_.U', 'HVACREVIEWTEST') }
$lines += @('HVACREVIEWDO', 'HVACREVIEWTEST', 'HVACREVIEWDO', 'HVACREVIEWTEST', 'HVACREVIEWDO', 'HVACREVIEWTEST', '_.U', 'HVACREVIEWTEST')
# Phase D1 (HVACLOADUNITS window): the fixture and the lit rows run in the call that ends C3; then the W/m2 edit (HVACREVIEWDO), its U,
# the multi-row Wall edit (one HVACREVIEWDO for three rows), its U, and Cancel (HVACREVIEWDO).
$lines += @('HVACREVIEWDO', 'HVACREVIEWTEST', '_.U', 'HVACREVIEWTEST', 'HVACREVIEWDO', 'HVACREVIEWTEST', '_.U', 'HVACREVIEWTEST', 'HVACREVIEWDO', 'HVACREVIEWTEST')
for ($i = 0; $i -lt 3; $i++) { $lines += 'HVACREVIEWTEST' }
$lines += @('SECURELOAD', '1', '_.QUIT', '_Y')
$scr = Join-Path $Work 'run.scr'
Set-Content -Encoding ASCII -Path $scr -Value $lines

$argList = "/isolate hvacreview `"$iso`" /i `"$dwg`" /s `"$scr`" /l en-US"
$p = Start-Process -FilePath $Acc -ArgumentList $argList -RedirectStandardOutput (Join-Path $Work 'stdout.txt') -PassThru -NoNewWindow
$null = $p.Handle
$sw = [Diagnostics.Stopwatch]::StartNew()
$finished = $p.WaitForExit($TimeoutSec * 1000)
if (-not $finished) {
    Write-Host "TIMEOUT after $TimeoutSec s: stopping my accoreconsole pid $($p.Id)"
    Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue
    $null = $p.WaitForExit(15000)
}
Write-Host ("accoreconsole exit {0} after {1} s" -f $(if ($p.HasExited) { $p.ExitCode } else { 'n/a' }), [int]$sw.Elapsed.TotalSeconds)
foreach ($v in 'HVACAI_TEST', 'HVACAI_REVIEW_HOST', 'HVACAI_REVIEW_LOG', 'HVACAI_REVIEW_QUITFILE', 'HVACAI_TEST_WORK') { Remove-Item "Env:$v" -ErrorAction SilentlyContinue }

if (-not (Test-Path $log)) { Write-Host "no log written: $log"; exit 2 }
$text = @(Get-Content $log -Encoding UTF8)
$text | Where-Object { $_ -like 'FAIL*' -or $_ -like 'INFO*' } | ForEach-Object { Write-Host $_ }
$summary = $text | Where-Object { $_ -like 'SUMMARY*' } | Select-Object -Last 1
Write-Host "$summary   log: $log"
if (-not $summary) { exit 2 }
if ($summary -match 'failed=(\d+)' -and [int]$Matches[1] -gt 0) { exit 1 }
exit 0
