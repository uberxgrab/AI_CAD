# End-to-end test of the AI bridge MVP (docs/PHASE2_PLAN.md step 5) on COPIES of real tender drawings, driven like
# Copilot drives it: mcp_server.py over stdio with the mcp package's client, calling the MCP tools of the manual test
# list (docs/MANUAL_TESTS.md, part 1) while AutoCAD's core console serves the bridge.
#
#   powershell -File tests\BridgeCoreTests\Acad\run-e2e-real.ps1 -Drawings <folder> [-NormDrawing 'M-1-07*']
#       [-DuctDrawing 'M-4-12*'] [-ArchDrawing <dwg>] [-AcadDir <AutoCAD folder>] [-TimeoutSec 600] [-NoBuild]
#       [-Run norm_yes,norm_no,boq_cancel,duct,rooms_chain]
#
# -Drawings is the folder of the tender drawings (nothing in it is changed: the two drawings are COPIED into
# %TEMP%\HvacAcadTests\bridge-e2e; neither the originals nor the copies ever go into the repository). The wastewater
# drawing (-NormDrawing) is used for propose_norm and export_boq, the ventilation drawing (-DuctDrawing) for
# propose_norm + propose_ductline + export_boq.
#
# Runs (each one accoreconsole on a copy, test mode HVACAI_TEST=1, one Python driver, bridge_e2e_real.py):
#   norm_yes   (HVACAI_TEST_ANSWER=yes) phase 1, empty pickfirst: cad_sessions (1), a second (fake) CAD bridge ->
#              cad_sessions 2 and a tool without session refused, export_boq / cad_selection -> nothing_selected;
#              phase 2, all of model space selected: cad_selection, propose_norm without a map -> needs_map, mep_map on the
#              DXF copy -> proposal, mep_map with layer_map + map_name -> map saved, propose_norm(map_name) -> yes and
#              written, cad_tagged, export_boq -> saved (rows, workbook); then the script types U and keeps CAD busy for
#              12 s (a LISP loop): a request meanwhile -> busy; phase 3: the undo left no tag and every layer count as before.
#   norm_no    (no)     propose_norm(map_name) -> answer no, drawing unchanged.
#   boq_cancel (cancel) export_boq -> answer cancelled, no file.
#   duct       (yes)    propose_norm with layer_map on the ventilation copy (size tags), then ONE exhaust-air network
#              selected (chosen beforehand from the DXF copy by "prepare") and propose_ductline: the script answers the
#              pick prompt with a LISP expression that waits 20 s and then returns the fan end, so the tool (user timeout
#              3 s) returns pending and cad_result reads the drawn result later; then export_boq of the drawn ducts.
#   rooms_chain (yes)  step 6 on a COPY of the architecture drawing -ArchDrawing (default CAD\P-KT_dieu chinh_2.11.dwg, its
#              floor 9 plan; the wall layers are this test's choice, see ARCH_WALLS in bridge_e2e_real.py): phase 1, a crossing
#              around the plan: propose_rooms without wall_layers -> needs_wall_layers, then with them -> yes; phase 2, the
#              HVAC-ROOM outlines selected: propose_loads -> yes (CSV next to the copy), propose_units -> yes; phase 3, the
#              placed units selected: propose_routes(target shaft) -> yes; then the script types U: phase 4, the drafts are
#              gone and the units are still there (one undo group per step).
# Finally "check": the CAD request log and Python's bridge.jsonl, and every run's checks. Exit code 0 = all passed.
#
# What this cannot cover (needs a person at a screen): the real Save dialog, a mouse pick with osnap, the preview
# graphics, a human Yes/No, the Idle / timer dispatcher and SendStringToExecute("_.HVACAIRUN ") of a real acad.exe, the
# Copilot chat itself and its time limit, ZWCAD.
#
# Safety: acad.exe is never started or touched; only the accoreconsole, python and fake-server processes this script
# starts are stopped. accoreconsole runs with /isolate (own profile) and SECURELOAD 0 only around NETLOAD. Session files,
# request logs, snapshots, the Python work folder and the project maps all live in the test folder (HVACAI_BRIDGE_HOME,
# AITOOLS_CONFIG); test mode never reads or writes %APPDATA%. %LOCALAPPDATA%\HvacAiCad and %APPDATA%\HvacAiCadAddin are
# listed before and after and compared.
param(
    [Parameter(Mandatory = $true)][string]$Drawings,
    [string]$NormDrawing = 'M-1-07*',
    [string]$DuctDrawing = 'M-4-12*',
    [string]$ArchDrawing = '',
    [string]$AcadDir = 'C:\Program Files\Autodesk\AutoCAD 2021',
    [int]$TimeoutSec = 600,
    [switch]$NoBuild,
    [string[]]$Run = @('norm_yes', 'norm_no', 'boq_cancel', 'duct', 'rooms_chain')
)

$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..\..\..')).Path
$acc = Join-Path $AcadDir 'accoreconsole.exe'
if (-not (Test-Path -LiteralPath $acc)) { Write-Error "accoreconsole.exe not found: $acc"; exit 2 }
$python = Join-Path $repo 'venv\Scripts\python.exe'
$driver = Join-Path $PSScriptRoot 'bridge_e2e_real.py'
$inv = [Globalization.CultureInfo]::InvariantCulture

function Find-Drawing([string]$Pattern) {
    $found = @(Get-ChildItem -LiteralPath $Drawings -Filter '*.dwg' | Where-Object { $_.Name -like $Pattern } | Sort-Object Name)
    if ($found.Count -eq 0) { Write-Error "no drawing like '$Pattern' in $Drawings"; exit 2 }
    return $found[0].FullName
}
$normSrc = Find-Drawing $NormDrawing
$ductSrc = Find-Drawing $DuctDrawing
Write-Output "wastewater drawing: $(Split-Path $normSrc -Leaf)"
Write-Output "ventilation drawing: $(Split-Path $ductSrc -Leaf)"
if (-not $ArchDrawing) { $ArchDrawing = Join-Path $repo 'CAD\P-KT_dieu chinh_2.11.dwg' }
if (-not (Test-Path -LiteralPath $ArchDrawing)) { Write-Error "architecture drawing not found: $ArchDrawing"; exit 2 }
Write-Output "architecture drawing: $(Split-Path $ArchDrawing -Leaf)"

$work = Join-Path $env:TEMP 'HvacAcadTests\bridge-e2e'
$iso = Join-Path $env:TEMP 'HvacAcadTests\iso-bridge-e2e'
if (Test-Path -LiteralPath $work) { Remove-Item -LiteralPath $work -Recurse -Force }
New-Item -ItemType Directory -Force $work, $iso | Out-Null

function Get-AppDataListing {
    foreach ($p in @((Join-Path $env:LOCALAPPDATA 'HvacAiCad'), (Join-Path $env:APPDATA 'HvacAiCadAddin'))) {
        if (Test-Path -LiteralPath $p) {
            Get-ChildItem -LiteralPath $p -Recurse -Force | ForEach-Object { "{0}|{1}|{2}" -f $_.FullName, $_.Length, $_.LastWriteTimeUtc.Ticks }
        }
    }
}
$appBefore = @(Get-AppDataListing)

if (-not $NoBuild) {
    $out = & dotnet build (Join-Path $repo 'cad_addin\HvacAiCadAddin.csproj') -p:Configuration=Debug -p:Platform=x64 "-p:AcadDir=$AcadDir" 2>&1
    if ($LASTEXITCODE -ne 0) { $out | Select-Object -Last 15 | ForEach-Object { Write-Output $_ }; Write-Error 'build failed'; exit 2 }
    $out | Where-Object { $_ -match '\d+ (Warning|Error)\(s\)' } | ForEach-Object { Write-Output $_.Trim() }
    $out = & dotnet build (Join-Path $repo 'tests\BridgeCoreTests\BridgeCoreTests.csproj') -c Debug 2>&1
    if ($LASTEXITCODE -ne 0) { $out | Select-Object -Last 15 | ForEach-Object { Write-Output $_ }; Write-Error 'BridgeCoreTests build failed'; exit 2 }
}
$builtDll = Join-Path $repo 'cad_addin\bin\x64\Debug\net48\HvacAiCadAddin.dll'
if (-not (Test-Path -LiteralPath $builtDll)) { Write-Error "missing $builtDll"; exit 2 }
New-Item -ItemType Directory -Force (Join-Path $work 'dll') | Out-Null
Copy-Item -LiteralPath $builtDll (Join-Path $work 'dll') -Force
$dll = Join-Path $work 'dll\HvacAiCadAddin.dll'

$normDwg = Join-Path $work 'norm_work.dwg'
$ductDwg = Join-Path $work 'duct_work.dwg'
Copy-Item -LiteralPath $normSrc $normDwg -Force
Copy-Item -LiteralPath $ductSrc $ductDwg -Force
$archDwg = Join-Path $work 'arch_work.dwg'
Copy-Item -LiteralPath $ArchDrawing $archDwg -Force
Copy-Item -LiteralPath (Join-Path $repo 'CAD\MEP_DWT_3.dwg') (Join-Path $work 'template.dwg') -Force

function Invoke-Acc {
    param([string]$Label, [string]$Drawing, [string[]]$ScriptLines)
    $scr = Join-Path $work "$Label.scr"
    Set-Content -Encoding ASCII -Path $scr -Value $ScriptLines
    $argList = "/isolate hvacbridgee2e `"$iso`" /i `"$Drawing`" /s `"$scr`" /l en-US"
    $p = Start-Process -FilePath $acc -ArgumentList $argList -RedirectStandardOutput (Join-Path $work "$Label.stdout.txt") -PassThru -NoNewWindow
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

# ---- DXF copies (the input of "prepare" and of the mep_map tool)
$dxfout = @()
foreach ($pair in @(@($normDwg, 'norm_copy.dxf'), @($ductDwg, 'duct_copy.dxf'), @($archDwg, 'arch_copy.dxf'))) {
    $lines = @('_.DXFOUT', ('"' + (Join-Path $work $pair[1]) + '"'), '16', '_.QUIT', '_Y')
    $null = Invoke-Acc -Label ('dxfout_' + [IO.Path]::GetFileNameWithoutExtension($pair[1])) -Drawing $pair[0] -ScriptLines $lines
    if (-not (Test-Path -LiteralPath (Join-Path $work $pair[1]))) { Write-Error "DXFOUT of $($pair[0]) failed"; exit 2 }
}

# ---- the Python side: work folder and project maps in the test folder; the DXF copies are its "drawing folder"
$aiConfig = Join-Path $work 'aitools_config.json'
@{ work_dir = (Join-Path $work 'aiwork'); drawing_dirs = @($work); acad_order = @('2021', '2024', '2023');
   bridge_queue_timeout_s = 120; bridge_user_timeout_s = 240 } | ConvertTo-Json | Set-Content -Encoding ASCII -Path $aiConfig
$env:AITOOLS_CONFIG = $aiConfig
# Only rooms_chain: no tender drawing is analysed (the two stand-in copies above are never used by a run).
$prepareArgs = @('prepare', "`"$work`"")
if (@($Run | Where-Object { $_ -ne 'rooms_chain' }).Count -eq 0) { $prepareArgs += '--arch-only' }
& $python -I $driver @prepareArgs
if ($LASTEXITCODE -ne 0) { Write-Error 'prepare failed'; exit 2 }
$planFile = Join-Path $work 'plan.json'
$plan = if (Test-Path -LiteralPath $planFile) { Get-Content -Raw -LiteralPath $planFile | ConvertFrom-Json } else { [pscustomobject]@{ layer = ''; bbox = @(0, 0, 0, 0); root = @(0, 0) } }
$arch = Get-Content -Raw -LiteralPath (Join-Path $work 'arch_plan.json') | ConvertFrom-Json

$env:HVACAI_TEST = '1'
$env:HVACAI_TEST_LOG = Join-Path $work 'testmode.log'
$env:HVACAI_TEST_WORK = $work
$env:HVACAI_TEST_TEMPLATE = Join-Path $work 'template.dwg'
$env:HVACAI_BRIDGE_HOME = Join-Path $work 'home'
Remove-Item Env:HVACAI_TEST_SETTINGS -ErrorAction SilentlyContinue

$header = @('SECURELOAD', '0', 'NETLOAD', "`"$dll`"", '(setvar "PICKFIRST" 1)', '(setvar "OSMODE" 0)')
$footer = @('HVACAIBRIDGE', '_Stop', 'SECURELOAD', '1', '_.QUIT', '_Y')
$serve = @('HVACAIBRIDGE', '_Serve', '300')
$selAll = "(sssetfirst nil (ssget `"_X`" '((410 . `"Model`"))))"
$selNone = '(sssetfirst nil nil)'
$busy = '(progn (setq hvt0 (getvar "MILLISECS")) (while (< (- (getvar "MILLISECS") hvt0) 12000)) (princ))'
$b = $plan.bbox
$selNet = [string]::Format($inv, "(progn (setq hvss (ssadd) hvall (ssget `"_X`" '((8 . `"{0}`") (410 . `"Model`"))) hvi 0) " +
    "(repeat (sslength hvall) (setq hve (ssname hvall hvi) hvi (1+ hvi) hvok T) (foreach hvg (entget hve) " +
    "(if (member (car hvg) '(10 11)) (if (not (and (>= (cadr hvg) {1}) (<= (cadr hvg) {3}) (>= (caddr hvg) {2}) (<= (caddr hvg) {4}))) (setq hvok nil)))) " +
    "(if hvok (ssadd hve hvss))) (sssetfirst nil hvss) (princ))", $plan.layer, $b[0], $b[1], $b[2], $b[3])
$ab = $arch.bbox
$zoomArch = [string]::Format($inv, '(command "_.ZOOM" "_W" (list {0} {1}) (list {2} {3}))', $ab[0], $ab[1], $ab[2], $ab[3])
$selArch = [string]::Format($inv, '(sssetfirst nil (ssget "_C" (list {0} {1}) (list {2} {3})))', $ab[0], $ab[1], $ab[2], $ab[3])
$selRooms = "(sssetfirst nil (ssget `"_X`" '((0 . `"LWPOLYLINE`") (8 . `"HVAC-ROOM`"))))"
$selUnits = "(sssetfirst nil (ssget `"_X`" '((0 . `"INSERT`") (-3 (`"HVACAI_PLACED`")))))"
$slowPick = [string]::Format($inv, '(progn (setq hvt0 (getvar "MILLISECS")) (while (< (- (getvar "MILLISECS") hvt0) 20000)) (list {0} {1} 0.0))',
    $plan.root[0], $plan.root[1])

$runs = [ordered]@{
    norm_yes   = @{ answer = 'yes'; dwg = $normDwg; lines = $header + @($selNone) + $serve + @($selAll) + $serve + @('_.U', $busy, $selAll) + $serve + $footer }
    norm_no    = @{ answer = 'no'; dwg = $normDwg; lines = $header + @($selAll) + $serve + $footer }
    boq_cancel = @{ answer = 'cancel'; dwg = $normDwg; lines = $header + @($selAll) + $serve + $footer }
    duct       = @{ answer = 'yes'; dwg = $ductDwg; lines = $header + @($selAll) + $serve + @($selNet) + $serve + @($slowPick, $selAll) + $serve + $footer }
    rooms_chain = @{ answer = 'yes'; dwg = $archDwg; lines = $header + @($zoomArch, $selArch) + $serve + @($selRooms) + $serve + @($selUnits) + $serve + @('_.U', $selNone) + $serve + $footer }
}

$workbook = Join-Path $work 'HVAC_Quantity_Takeoff.xml'
foreach ($name in $runs.Keys) {
    if ($Run -notcontains $name) { continue }
    $r = $runs[$name]
    $env:HVACAI_TEST_ANSWER = $r.answer
    $dOut = Join-Path $work "$name.driver.txt"
    $dErr = Join-Path $work "$name.driver.err.txt"
    $drv = Start-Process -FilePath $python -ArgumentList @('-I', "`"$driver`"", 'drive', $name, "`"$work`"") `
        -RedirectStandardOutput $dOut -RedirectStandardError $dErr -PassThru -NoNewWindow
    $null = $drv.Handle
    Start-Sleep -Seconds 2
    $ok = Invoke-Acc -Label $name -Drawing $r.dwg -ScriptLines $r.lines
    if (-not $drv.WaitForExit(60000)) {
        Write-Output "[$name] driver did not finish: stopping my python pid $($drv.Id)"
        Stop-Process -Id $drv.Id -Force -ErrorAction SilentlyContinue
    }
    Get-Content -LiteralPath $dOut -ErrorAction SilentlyContinue | Where-Object { $_ -like 'FAIL*' } | ForEach-Object { Write-Output "[$name] $_" }
    Get-Content -LiteralPath $dErr -ErrorAction SilentlyContinue | Select-Object -Last 15 | ForEach-Object { Write-Output "[$name] driver: $_" }
    if (Test-Path -LiteralPath $workbook) { Move-Item -LiteralPath $workbook (Join-Path $work "$name.boq.xml") -Force }
}
Remove-Item Env:HVACAI_TEST_ANSWER, Env:HVACAI_BRIDGE_HOME, Env:AITOOLS_CONFIG -ErrorAction SilentlyContinue

# ---- checks, and nothing written into the user's AppData
$lines = & $python -I $driver check $work
$code = $LASTEXITCODE
$lines | Where-Object { $_ -like 'FAIL*' -or $_ -like 'SUMMARY*' } | ForEach-Object { Write-Output $_ }
$appAfter = @(Get-AppDataListing)
$changed = @(Compare-Object $appBefore $appAfter | ForEach-Object { $_.InputObject.Split('|')[0] } | Sort-Object -Unique)
# The user's own MCP server (VS Code) may write its log there at any time; this test's server logs into the test folder.
$userLog = Join-Path $env:LOCALAPPDATA 'HvacAiCad\work\mcp_server.log'
$foreign = @($changed | Where-Object { $_ -ne $userLog })
if ($foreign.Count -gt 0) {
    Write-Output "FAIL files changed in the user's AppData: $($foreign -join ', ')"
    $code = 1
} else {
    Write-Output "PASS nothing written into %LOCALAPPDATA%\HvacAiCad or %APPDATA%\HvacAiCadAddin$(if ($changed.Count) { ' (only the user''s own mcp_server.log changed)' })"
}
Write-Output "work folder: $work"
exit $code
