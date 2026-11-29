# Headless test of the AI bridge commands (HVACAIBRIDGE / HVACAIRUN, docs/PHASE2_PLAN.md step 3) in AutoCAD's core console.
#
#   powershell -File tests\BridgeCoreTests\Acad\run-replay.ps1 [-AcadDir <AutoCAD folder>] [-TimeoutSec 300] [-NoBuild] [-NoPipe]
#
# Run 1 (replay): opens a COPY of CAD\MEP_DWT_3.dwg, adds a tagged room polyline and a line on layer BRIDGE-TEST
#   (LISP entmakex), and runs "HVACAIBRIDGE _Replay" twice: requests_empty.jsonl with an empty pickfirst set and
#   requests_selected.jsonl with the two BRIDGE-TEST objects selected (sssetfirst). Every request goes through the
#   real hub, checks, read tools and the HVACAIRUN command-tool path (test_confirm, answered by HVACAI_TEST_ANSWER=no).
# Run 2 (pipe, unless -NoPipe): "HVACAIBRIDGE _Serve" starts the real bridge (named pipe + session file) and runs its
#   requests inside that command for up to 60 s, while bridge_acad_check.py connects as a real pipe client
#   (HVACAI_TEST_ANSWER=yes); then "HVACAIBRIDGE _Status" and "_Stop" (the session file must be gone).
# accoreconsole has no Idle loop for a user, so the Idle / timer dispatcher and SendStringToExecute("_.HVACAIRUN ")
# are NOT exercised here; they need a manual test in AutoCAD.
#
# - The template is only COPIED (under %TEMP%); no drawing is saved.
# - HVACAI_BRIDGE_HOME points the session file, the request log and the snapshots at the work folder, so nothing is
#   written into the user's %LOCALAPPDATA%\HvacAiCad; test mode (HVACAI_TEST=1) never reads or writes %APPDATA%.
# - accoreconsole runs with /isolate and its own profile folder; SECURELOAD is 0 before NETLOAD and 1 before QUIT.
# - Only the accoreconsole and python processes this script starts are ever stopped. acad.exe is never touched.
# - Exit code 0 means every check passed.
param(
    [string]$AcadDir = 'C:\Program Files\Autodesk\AutoCAD 2021',
    [int]$TimeoutSec = 300,
    [switch]$NoBuild,
    [switch]$NoPipe
)

$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..\..\..')).Path
$acc = Join-Path $AcadDir 'accoreconsole.exe'
if (-not (Test-Path -LiteralPath $acc)) { Write-Error "accoreconsole.exe not found: $acc"; exit 2 }
$python = Join-Path $repo 'venv\Scripts\python.exe'
$checker = Join-Path $PSScriptRoot 'bridge_acad_check.py'
$work = Join-Path $env:TEMP 'HvacAcadTests\bridge'
$iso = Join-Path $env:TEMP 'HvacAcadTests\iso-bridge'
if (Test-Path -LiteralPath $work) { Remove-Item -LiteralPath $work -Recurse -Force }
New-Item -ItemType Directory -Force $work, $iso | Out-Null

if (-not $NoBuild) {
    $out = & dotnet build (Join-Path $repo 'cad_addin\HvacAiCadAddin.csproj') -p:Configuration=Debug -p:Platform=x64 "-p:AcadDir=$AcadDir" 2>&1
    if ($LASTEXITCODE -ne 0) { $out | Select-Object -Last 15 | ForEach-Object { Write-Output $_ }; Write-Error 'build failed'; exit 2 }
    $out | Where-Object { $_ -match '\d+ (Warning|Error)\(s\)' } | ForEach-Object { Write-Output $_.Trim() }
}
$builtDll = Join-Path $repo 'cad_addin\bin\x64\Debug\net48\HvacAiCadAddin.dll'
if (-not (Test-Path -LiteralPath $builtDll)) { Write-Error "missing $builtDll"; exit 2 }
$dllDir = Join-Path $work 'dll'
New-Item -ItemType Directory -Force $dllDir | Out-Null
Copy-Item -LiteralPath $builtDll $dllDir -Force
$dll = Join-Path $dllDir 'HvacAiCadAddin.dll'

$drawing = Join-Path $work 'bridge_work.dwg'
Copy-Item -LiteralPath (Join-Path $repo 'CAD\MEP_DWT_3.dwg') $drawing -Force
foreach ($f in @('requests_empty.jsonl', 'requests_selected.jsonl')) { Copy-Item -LiteralPath (Join-Path $PSScriptRoot $f) $work -Force }

$log = Join-Path $work 'testmode.log'
$env:HVACAI_TEST = '1'
$env:HVACAI_TEST_LOG = $log
$env:HVACAI_TEST_WORK = $work
$env:HVACAI_TEST_TEMPLATE = $drawing
$env:HVACAI_BRIDGE_HOME = Join-Path $work 'home'
Remove-Item Env:HVACAI_TEST_SETTINGS -ErrorAction SilentlyContinue

# The objects every run starts with: a closed room polyline with HVACAI_ROOM + HVACAI_LOAD xdata, and a line.
$setup = @(
    '(setvar "PICKFIRST" 1)',
    '(regapp "HVACAI_ROOM")',
    '(regapp "HVACAI_LOAD")',
    "(entmakex '((0 . `"LWPOLYLINE`") (100 . `"AcDbEntity`") (8 . `"BRIDGE-TEST`") (100 . `"AcDbPolyline`") (90 . 4) (70 . 1) (10 0.0 0.0) (10 5000.0 0.0) (10 5000.0 4000.0) (10 0.0 4000.0) (-3 (`"HVACAI_ROOM`" (1000 . `"R1`") (1000 . `"room`") (1000 . `"Office A`") (1040 . 20.0)) (`"HVACAI_LOAD`" (1000 . `"office`") (1040 . 150.0) (1040 . 3.0) (1040 . 1.0)))))",
    "(entmakex '((0 . `"LINE`") (8 . `"BRIDGE-TEST`") (10 100.0 100.0 0.0) (11 900.0 100.0 0.0)))"
)
$selectTest = "(sssetfirst nil (ssget `"_X`" '((8 . `"BRIDGE-TEST`"))))"
$header = @('SECURELOAD', '0', 'NETLOAD', "`"$dll`"") + $setup
$footer = @('SECURELOAD', '1', '_.QUIT', '_Y')

function Invoke-Acc {
    param([string]$Label, [string[]]$ScriptLines)
    $scr = Join-Path $work "$Label.scr"
    Set-Content -Encoding ASCII -Path $scr -Value $ScriptLines
    $out = Join-Path $work "$Label.stdout.txt"
    $argList = "/isolate hvacbridge `"$iso`" /i `"$drawing`" /s `"$scr`" /l en-US"
    $p = Start-Process -FilePath $acc -ArgumentList $argList -RedirectStandardOutput $out -PassThru -NoNewWindow
    $null = $p.Handle
    $sw = [Diagnostics.Stopwatch]::StartNew()
    if (-not $p.WaitForExit($TimeoutSec * 1000)) {
        Write-Host "[$Label] TIMEOUT after $TimeoutSec s: stopping my accoreconsole pid $($p.Id)"
        Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue
        $null = $p.WaitForExit(15000)
        return $false
    }
    Write-Host ("[{0}] accoreconsole exit {1} after {2} s" -f $Label, $p.ExitCode, [int]$sw.Elapsed.TotalSeconds)
    return $true
}

# ---- run 1: replay
$env:HVACAI_TEST_ANSWER = 'no'
$replay = $header + @(
    '(sssetfirst nil nil)',
    'HVACAIBRIDGE', '_Replay', (Join-Path $work 'requests_empty.jsonl'), (Join-Path $work 'responses_empty.jsonl'),
    $selectTest,
    'HVACAIBRIDGE', '_Replay', (Join-Path $work 'requests_selected.jsonl'), (Join-Path $work 'responses_selected.jsonl')
) + $footer
$ok = Invoke-Acc -Label 'replay' -ScriptLines $replay
if (-not $ok) { exit 2 }

# ---- run 2: real pipe client against the bridge served inside HVACAIBRIDGE _Serve
$checkArgs = @('check', $work)
if ($NoPipe) {
    $checkArgs += '--no-pipe'
} else {
    $env:HVACAI_TEST_ANSWER = 'yes'
    $clientOut = Join-Path $work 'client.stdout.txt'
    $clientErr = Join-Path $work 'client.stderr.txt'
    $client = Start-Process -FilePath $python -ArgumentList @('-I', "`"$checker`"", 'client', "`"$work`"", '--timeout', '120') `
        -RedirectStandardOutput $clientOut -RedirectStandardError $clientErr -PassThru -NoNewWindow
    $null = $client.Handle
    $serve = $header + @($selectTest, 'HVACAIBRIDGE', '_Serve', '60', 'HVACAIBRIDGE', '_Status', 'HVACAIBRIDGE', '_Stop') + $footer
    $ok = Invoke-Acc -Label 'serve' -ScriptLines $serve
    if (-not $client.WaitForExit(30000)) {
        Write-Output "client did not finish: stopping my python pid $($client.Id)"
        Stop-Process -Id $client.Id -Force -ErrorAction SilentlyContinue
    }
    Get-Content -LiteralPath $clientErr -ErrorAction SilentlyContinue | ForEach-Object { Write-Output "client: $_" }
    if (-not $ok) { exit 2 }
}
Remove-Item Env:HVACAI_TEST_ANSWER, Env:HVACAI_BRIDGE_HOME -ErrorAction SilentlyContinue

# ---- checks
$lines = & $python -I $checker @checkArgs
$code = $LASTEXITCODE
$lines | Where-Object { $_ -like 'FAIL*' -or $_ -like 'SUMMARY*' } | ForEach-Object { Write-Output $_ }
Get-Content -LiteralPath $log -ErrorAction SilentlyContinue | ForEach-Object { Write-Output $_ }
Write-Output "work folder: $work"
exit $code
