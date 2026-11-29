# Headless test of the AI bridge (HVACAIBRIDGE / HVACAIRUN and the MVP proposals, docs/PHASE2_PLAN.md steps 3 and 4)
# in AutoCAD's core console.
#
#   powershell -File tests\BridgeCoreTests\Acad\run-replay.ps1 [-AcadDir <AutoCAD folder>] [-TimeoutSec 300] [-NoBuild] [-NoPipe]
#
# Every run opens a COPY of CAD\MEP_DWT_3.dwg and adds test objects with LISP entmakex: a tagged room polyline and a
# line on BRIDGE-TEST, three single-line ducts on BRIDGE-DUCT (far from the template's own objects), a CHWS DN100 line
# (for export_boq), and two pipes from "another office" with their size labels (M-P-WS + WS-PPR-DN63, M-HVAC-CHWS +
# CHWS-DN50 on BRIDGE-NOTE, for propose_norm).
# Run 1 (replay, HVACAI_TEST_ANSWER=no): "HVACAIBRIDGE _Replay" with requests_empty.jsonl (empty pickfirst set: every
#   tool that needs a selection is refused with nothing_selected, bad args before any prompt) and requests_selected.jsonl
#   (the two BRIDGE-TEST objects selected with sssetfirst: read tools, snapshot, test_confirm, export_boq with nothing to
#   export).
# Run 2 (proposals, HVACAI_TEST_ANSWER=yes): requests_duct.jsonl with the duct lines selected (propose_ductline: the
#   next script line answers "Pick the start of the network", then the ducts are drawn; apply_norm of run 1's snapshot is
#   refused as another session), and requests_boq.jsonl with the CHWS line selected (export_boq saves the workbook in
#   the test work folder, where test mode puts it instead of the Save dialog); then (step 6) requests_units.jsonl with the
#   BRIDGE-TEST room selected (propose_units places one cassette for its 3 kW load) and requests_routes.jsonl with that
#   cassette selected (propose_routes: no shaft in the copy -> failed; target pick -> the next script line, a draft).
# Run 3 (cancel, HVACAI_TEST_ANSWER=cancel): export_boq as if the user cancelled the Save dialog: answer cancelled, no file.
# Run 4 (pipe, unless -NoPipe, HVACAI_TEST_ANSWER=yes): "HVACAIBRIDGE _Serve" starts the real bridge (named pipe +
#   session file) and runs its requests inside that command for up to 120 s, while bridge_acad_check.py connects as a
#   real client: first with the standard library (protocol), then through the real MCP tool functions of
#   aitools/cad_tools.py (cad_sessions, propose_norm without and with a map -> snapshot, mep_normalize.py here,
#   apply_norm in CAD; cad_tagged, cad_drawing_info, export_boq; step 6: propose_loads with no HVAC-ROOM outline,
#   propose_units, propose_rooms without and with wall layers -> arch_rooms.py here, apply_rooms in CAD); then
#   "HVACAIBRIDGE _Status" and "_Stop".
# accoreconsole has no Idle loop for a user, so the Idle / timer dispatcher and SendStringToExecute("_.HVACAIRUN ")
# are NOT exercised here, nor the real Save dialog, picking with a mouse or the preview; they need a manual test.
#
# - The template is only COPIED (under %TEMP%); no drawing is saved.
# - HVACAI_BRIDGE_HOME points the session file, the request log and the snapshots at the work folder, and AITOOLS_CONFIG
#   points the Python work folder and the project maps there, so nothing is written into the user's
#   %LOCALAPPDATA%\HvacAiCad (mep_maps included); test mode (HVACAI_TEST=1) never reads or writes %APPDATA%.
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
foreach ($f in @('requests_empty.jsonl', 'requests_selected.jsonl', 'requests_duct.jsonl', 'requests_boq.jsonl', 'requests_cancel.jsonl',
        'requests_units.jsonl', 'requests_routes.jsonl')) {
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot $f) $work -Force
}

$log = Join-Path $work 'testmode.log'
$env:HVACAI_TEST = '1'
$env:HVACAI_TEST_LOG = $log
$env:HVACAI_TEST_WORK = $work
$env:HVACAI_TEST_TEMPLATE = $drawing
$env:HVACAI_BRIDGE_HOME = Join-Path $work 'home'
Remove-Item Env:HVACAI_TEST_SETTINGS -ErrorAction SilentlyContinue
# The Python side (run 4): its work folder and the project maps (beside it) stay in the test folder.
$aiConfig = Join-Path $work 'aitools_config.json'
@{ work_dir = (Join-Path $work 'aiwork'); drawing_dirs = @($work); bridge_queue_timeout_s = 60; bridge_user_timeout_s = 120 } |
    ConvertTo-Json | Set-Content -Encoding ASCII -Path $aiConfig
$env:AITOOLS_CONFIG = $aiConfig

# The objects every run starts with (see the header). OSMODE 0 so the typed pick point is not snapped.
$setup = @(
    '(setvar "PICKFIRST" 1)',
    '(setvar "OSMODE" 0)',
    '(regapp "HVACAI_ROOM")',
    '(regapp "HVACAI_LOAD")',
    "(entmakex '((0 . `"LWPOLYLINE`") (100 . `"AcDbEntity`") (8 . `"BRIDGE-TEST`") (100 . `"AcDbPolyline`") (90 . 4) (70 . 1) (10 0.0 0.0) (10 5000.0 0.0) (10 5000.0 4000.0) (10 0.0 4000.0) (-3 (`"HVACAI_ROOM`" (1000 . `"R1`") (1000 . `"room`") (1000 . `"Office A`") (1040 . 20.0)) (`"HVACAI_LOAD`" (1000 . `"office`") (1040 . 150.0) (1040 . 3.0) (1040 . 1.0)))))",
    "(entmakex '((0 . `"LINE`") (8 . `"BRIDGE-TEST`") (10 100.0 100.0 0.0) (11 900.0 100.0 0.0)))",
    "(entmakex '((0 . `"LINE`") (8 . `"BRIDGE-DUCT`") (10 -500000.0 -500000.0 0.0) (11 -494000.0 -500000.0 0.0)))",
    "(entmakex '((0 . `"LINE`") (8 . `"BRIDGE-DUCT`") (10 -494000.0 -500000.0 0.0) (11 -494000.0 -496000.0 0.0)))",
    "(entmakex '((0 . `"LINE`") (8 . `"BRIDGE-DUCT`") (10 -497000.0 -500000.0 0.0) (11 -497000.0 -503000.0 0.0)))",
    "(setq hvbq (entmakex '((0 . `"LINE`") (8 . `"EIA_1 CHWS DN100`") (10 -500000.0 -510000.0 0.0) (11 -490000.0 -510000.0 0.0))))",
    "(entmakex '((0 . `"LINE`") (8 . `"M-P-WS`") (10 -500000.0 -480000.0 0.0) (11 -490000.0 -480000.0 0.0)))",
    "(entmakex '((0 . `"TEXT`") (8 . `"BRIDGE-NOTE`") (10 -495000.0 -479850.0 0.0) (40 . 250.0) (1 . `"WS-PPR-DN63`")))",
    "(entmakex '((0 . `"LINE`") (8 . `"M-HVAC-CHWS`") (10 -500000.0 -470000.0 0.0) (11 -495000.0 -470000.0 0.0)))",
    "(entmakex '((0 . `"TEXT`") (8 . `"BRIDGE-NOTE`") (10 -498000.0 -469850.0 0.0) (40 . 250.0) (1 . `"CHWS-DN50`")))"
)
$selectTest = "(sssetfirst nil (ssget `"_X`" '((8 . `"BRIDGE-TEST`"))))"
$selectDuct = "(sssetfirst nil (ssget `"_X`" '((8 . `"BRIDGE-DUCT`"))))"
$selectBoq = '(sssetfirst nil (ssadd hvbq))'
$selectPlaced = "(sssetfirst nil (ssget `"_X`" '((0 . `"INSERT`") (-3 (`"HVACAI_PLACED`")))))"
$selectServe = "(sssetfirst nil (ssget `"_X`" '((8 . `"BRIDGE-TEST,M-P-WS,M-HVAC-CHWS,BRIDGE-NOTE`"))))"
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

# ---- run 1: replay with an empty and a small selection
$env:HVACAI_TEST_ANSWER = 'no'
$replay = $header + @(
    '(sssetfirst nil nil)',
    'HVACAIBRIDGE', '_Replay', (Join-Path $work 'requests_empty.jsonl'), (Join-Path $work 'responses_empty.jsonl'),
    $selectTest,
    'HVACAIBRIDGE', '_Replay', (Join-Path $work 'requests_selected.jsonl'), (Join-Path $work 'responses_selected.jsonl')
) + $footer
$ok = Invoke-Acc -Label 'replay' -ScriptLines $replay
if (-not $ok) { exit 2 }

# Run 1's snapshot gets a result file, so that run 2's apply_norm reaches the session check (another CAD process).
$snapFolder = Join-Path $work 'home\work\bridge\s-snap'
if (Test-Path -LiteralPath $snapFolder) { Set-Content -Encoding ASCII -Path (Join-Path $snapFolder 'norm.json') -Value '{"version":1,"status":"ok"}' }

# ---- run 2: propose_ductline (the pick is the script line after the replay) and export_boq
$env:HVACAI_TEST_ANSWER = 'yes'
$proposals = $header + @(
    $selectDuct,
    'HVACAIBRIDGE', '_Replay', (Join-Path $work 'requests_duct.jsonl'), (Join-Path $work 'responses_duct.jsonl'),
    '-500000,-500000',
    $selectBoq,
    'HVACAIBRIDGE', '_Replay', (Join-Path $work 'requests_boq.jsonl'), (Join-Path $work 'responses_boq.jsonl'),
    $selectTest,
    'HVACAIBRIDGE', '_Replay', (Join-Path $work 'requests_units.jsonl'), (Join-Path $work 'responses_units.jsonl'),
    $selectPlaced,
    'HVACAIBRIDGE', '_Replay', (Join-Path $work 'requests_routes.jsonl'), (Join-Path $work 'responses_routes.jsonl'),
    '2500,-3000'
) + $footer
$ok = Invoke-Acc -Label 'proposals' -ScriptLines $proposals
if (-not $ok) { exit 2 }
$workbook = Join-Path $work 'HVAC_Quantity_Takeoff.xml'
if (Test-Path -LiteralPath $workbook) { Move-Item -LiteralPath $workbook (Join-Path $work 'boq_replay.xml') -Force }

# ---- run 3: the Save dialog of export_boq cancelled
$env:HVACAI_TEST_ANSWER = 'cancel'
$cancel = $header + @(
    $selectBoq,
    'HVACAIBRIDGE', '_Replay', (Join-Path $work 'requests_cancel.jsonl'), (Join-Path $work 'responses_cancel.jsonl')
) + $footer
$ok = Invoke-Acc -Label 'cancel' -ScriptLines $cancel
if (-not $ok) { exit 2 }
if (Test-Path -LiteralPath $workbook) { Move-Item -LiteralPath $workbook (Join-Path $work 'boq_after_cancel.xml') -Force }

# ---- run 4: real pipe clients (standard library, then the MCP tool functions) against HVACAIBRIDGE _Serve
$checkArgs = @('check', $work)
if ($NoPipe) {
    $checkArgs += '--no-pipe'
} else {
    $env:HVACAI_TEST_ANSWER = 'yes'
    $clientOut = Join-Path $work 'client.stdout.txt'
    $clientErr = Join-Path $work 'client.stderr.txt'
    $client = Start-Process -FilePath $python -ArgumentList @('-I', "`"$checker`"", 'client', "`"$work`"", '--timeout', '240', '--tools') `
        -RedirectStandardOutput $clientOut -RedirectStandardError $clientErr -PassThru -NoNewWindow
    $null = $client.Handle
    $serve = $header + @($selectServe, 'HVACAIBRIDGE', '_Serve', '120', 'HVACAIBRIDGE', '_Status', 'HVACAIBRIDGE', '_Stop') + $footer
    $ok = Invoke-Acc -Label 'serve' -ScriptLines $serve
    if (-not $client.WaitForExit(30000)) {
        Write-Output "client did not finish: stopping my python pid $($client.Id)"
        Stop-Process -Id $client.Id -Force -ErrorAction SilentlyContinue
    }
    Get-Content -LiteralPath $clientErr -ErrorAction SilentlyContinue | Select-Object -Last 30 | ForEach-Object { Write-Output "client: $_" }
    if (-not $ok) { exit 2 }
    if (Test-Path -LiteralPath $workbook) { Move-Item -LiteralPath $workbook (Join-Path $work 'boq_serve.xml') -Force }
}
Remove-Item Env:HVACAI_TEST_ANSWER, Env:HVACAI_BRIDGE_HOME, Env:AITOOLS_CONFIG -ErrorAction SilentlyContinue

# ---- checks
$lines = & $python -I $checker @checkArgs
$code = $LASTEXITCODE
$lines | Where-Object { $_ -like 'FAIL*' -or $_ -like 'SUMMARY*' } | ForEach-Object { Write-Output $_ }
Get-Content -LiteralPath $log -ErrorAction SilentlyContinue | ForEach-Object { Write-Output $_ }
Write-Output "work folder: $work"
exit $code
