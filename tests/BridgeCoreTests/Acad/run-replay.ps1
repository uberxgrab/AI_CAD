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
# Run 2b (sized, HVACAI_TEST_ANSWER=yes; phase E of docs/SIZING_REVIEW_PLAN.md): requests_sized_duct.jsonl (propose_ductline size_mode=calculate
#   with the preset and two terminal airflows by position: the pick, then the A2 airflow and size table, which test mode accepts, then Yes)
#   and requests_sized_water.jsonl on a two-line BRIDGE-WATER network made in that run (propose_water_sizes with the plant end as a point and
#   two loads by position: the B2 table, which test mode accepts, then Apply moves the pipes onto the EIA_1 CHWS DN layers).
# Run 3 (cancel, HVACAI_TEST_ANSWER=cancel): export_boq as if the user cancelled the Save dialog: answer cancelled, no file.
# Run 4 (pipe, unless -NoPipe, HVACAI_TEST_ANSWER=yes): "HVACAIBRIDGE _Serve" starts the real bridge (named pipe +
#   session file) and runs its requests inside that command for up to 120 s, while bridge_acad_check.py connects as a
#   real client: first with the standard library (protocol), then through the real MCP tool functions of
#   aitools/cad_tools.py (cad_sessions, propose_norm without and with a map -> snapshot, mep_normalize.py here,
#   apply_norm in CAD; cad_tagged, cad_drawing_info, export_boq; step 6: propose_loads with no HVAC-ROOM outline,
#   propose_units, propose_rooms without and with wall layers -> arch_rooms.py here, apply_rooms in CAD); then
#   "HVACAIBRIDGE _Status" and "_Stop".
# Run 5 (review, unless -NoPipe, NO HVACAI_TEST_ANSWER / HVACAI_TEST_REVIEW; phase C2 of docs/SIZING_REVIEW_PLAN.md): the same
#   served bridge, with bridge_acad_check.py client --review calling the real propose_rooms (default review=true): the request
#   answers review_open at once and the queue is free, cad_result says review_open, a second review is refused, and the test
#   tool test_review plays the user (erase the drafts -> abandoned, Commit -> committed, Cancel -> cancelled); run 4 also
#   runs propose_rooms with the review committed by HVACAI_TEST_ANSWER=yes (and the Yes/No path with review=false).
# Run 6 (phase D2, unless -NoPipe): its own room outline R9 on HVAC-ROOM, bridge_acad_check.py client --loadunits calls the real
#   propose_load_units: review_open at once (heat_load.py runs in the add-in), a second review and review=false refused, and
#   test_review kind load_units plays the user (erase -> abandoned, Cancel -> cancelled, Commit -> committed).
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
. (Join-Path $PSScriptRoot 'BridgeScripts.ps1')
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
Copy-BridgeRequestFiles -From $PSScriptRoot -Work $work

$log = Join-Path $work 'testmode.log'
$env:HVACAI_TEST = '1'
$env:HVACAI_TEST_LOG = $log
$env:HVACAI_TEST_WORK = $work
$env:HVACAI_TEST_TEMPLATE = $drawing
$env:HVACAI_BRIDGE_HOME = Join-Path $work 'home'
# propose_load_units (run 5) runs heat_load.py in the add-in: HVACLOAD.settings names python.exe and the script.
$env:HVACAI_TEST_SETTINGS = New-BridgeSettings -Repo $repo -Work $work
# The Python side (run 4): its work folder and the project maps (beside it) stay in the test folder.
$aiConfig = Write-BridgeAiConfig -Work $work
$env:AITOOLS_CONFIG = $aiConfig

# The objects every run starts with (see the header), the selections and the runs: BridgeScripts.ps1.
$setup = Get-BridgeSetupLines -ZeroOsmode
$bodies = Get-BridgeBodies -Work $work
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
$env:HVACAI_TEST_ANSWER = Get-BridgeAnswer 'replay'
$ok = Invoke-Acc -Label 'replay' -ScriptLines ($header + $bodies.replay + $footer)
if (-not $ok) { exit 2 }
Set-BridgeSnapshotResult -Work $work

# ---- run 2: propose_ductline (the pick is the script line after the replay), export_boq, propose_units, propose_routes
$env:HVACAI_TEST_ANSWER = Get-BridgeAnswer 'proposals'
$ok = Invoke-Acc -Label 'proposals' -ScriptLines ($header + $bodies.proposals + $footer)
if (-not $ok) { exit 2 }
Move-BridgeWorkbook -Work $work -To 'boq_replay.xml'

# ---- run 2b (phase E): propose_ductline size_mode=calculate and propose_water_sizes, the tables accepted by test mode
$env:HVACAI_TEST_ANSWER = Get-BridgeAnswer 'sized'
$ok = Invoke-Acc -Label 'sized' -ScriptLines ($header + $bodies.sized + $footer)
if (-not $ok) { exit 2 }

# ---- run 3: the Save dialog of export_boq cancelled
$env:HVACAI_TEST_ANSWER = Get-BridgeAnswer 'cancel'
$ok = Invoke-Acc -Label 'cancel' -ScriptLines ($header + $bodies.cancel + $footer)
if (-not $ok) { exit 2 }
Move-BridgeWorkbook -Work $work -To 'boq_after_cancel.xml'

# ---- run 4: real pipe clients (standard library, then the MCP tool functions) against HVACAIBRIDGE _Serve
$checkArgs = @('check', $work)
if ($NoPipe) {
    $checkArgs += '--no-pipe'
} else {
    $env:HVACAI_TEST_ANSWER = Get-BridgeAnswer 'serve'
    $clientOut = Join-Path $work 'client.stdout.txt'
    $clientErr = Join-Path $work 'client.stderr.txt'
    $client = Start-Process -FilePath $python -ArgumentList @('-I', "`"$checker`"", 'client', "`"$work`"", '--timeout', '240', '--tools') `
        -RedirectStandardOutput $clientOut -RedirectStandardError $clientErr -PassThru -NoNewWindow
    $null = $client.Handle
    $ok = Invoke-Acc -Label 'serve' -ScriptLines ($header + $bodies.serve + $footer)
    if (-not $client.WaitForExit(30000)) {
        Write-Output "client did not finish: stopping my python pid $($client.Id)"
        Stop-Process -Id $client.Id -Force -ErrorAction SilentlyContinue
    }
    Get-Content -LiteralPath $clientErr -ErrorAction SilentlyContinue | Select-Object -Last 30 | ForEach-Object { Write-Output "client: $_" }
    if (-not $ok) { exit 2 }
    Move-BridgeWorkbook -Work $work -To 'boq_serve.xml'

    # ---- run 5: the room review through the real tool functions, no test answer (a review stays open until test_review)
    Remove-Item Env:HVACAI_TEST_ANSWER, Env:HVACAI_TEST_REVIEW -ErrorAction SilentlyContinue
    $clientOut = Join-Path $work 'review.client.stdout.txt'
    $clientErr = Join-Path $work 'review.client.stderr.txt'
    $client = Start-Process -FilePath $python -ArgumentList @('-I', "`"$checker`"", 'client', "`"$work`"", '--timeout', '240', '--review') `
        -RedirectStandardOutput $clientOut -RedirectStandardError $clientErr -PassThru -NoNewWindow
    $null = $client.Handle
    $ok = Invoke-Acc -Label 'servereview' -ScriptLines ($header + $bodies.servereview + $footer)
    if (-not $client.WaitForExit(30000)) {
        Write-Output "review client did not finish: stopping my python pid $($client.Id)"
        Stop-Process -Id $client.Id -Force -ErrorAction SilentlyContinue
    }
    Get-Content -LiteralPath $clientErr -ErrorAction SilentlyContinue | Select-Object -Last 30 | ForEach-Object { Write-Output "review client: $_" }
    if (-not $ok) { exit 2 }
    $checkArgs += '--review'

    # ---- run 6 (phase D2): the loads and units review through the real tool functions, no test answer
    $clientOut = Join-Path $work 'loadunits.client.stdout.txt'
    $clientErr = Join-Path $work 'loadunits.client.stderr.txt'
    $client = Start-Process -FilePath $python -ArgumentList @('-I', "`"$checker`"", 'client', "`"$work`"", '--timeout', '240', '--loadunits') `
        -RedirectStandardOutput $clientOut -RedirectStandardError $clientErr -PassThru -NoNewWindow
    $null = $client.Handle
    $ok = Invoke-Acc -Label 'serveloadunits' -ScriptLines ($header + $bodies.serveloadunits + $footer)
    if (-not $client.WaitForExit(30000)) {
        Write-Output "loads and units client did not finish: stopping my python pid $($client.Id)"
        Stop-Process -Id $client.Id -Force -ErrorAction SilentlyContinue
    }
    Get-Content -LiteralPath $clientErr -ErrorAction SilentlyContinue | Select-Object -Last 30 | ForEach-Object { Write-Output "loads and units client: $_" }
    if (-not $ok) { exit 2 }
    $checkArgs += '--loadunits'
}
Remove-Item Env:HVACAI_TEST_ANSWER, Env:HVACAI_BRIDGE_HOME, Env:AITOOLS_CONFIG, Env:HVACAI_TEST_SETTINGS -ErrorAction SilentlyContinue

# ---- checks
$lines = & $python -I $checker @checkArgs
$code = $LASTEXITCODE
$lines | Where-Object { $_ -like 'FAIL*' -or $_ -like 'SUMMARY*' } | ForEach-Object { Write-Output $_ }
Get-Content -LiteralPath $log -ErrorAction SilentlyContinue | ForEach-Object { Write-Output $_ }
Write-Output "work folder: $work"
exit $code
