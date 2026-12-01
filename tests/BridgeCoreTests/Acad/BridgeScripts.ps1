# The script lines of the AI-bridge CAD tests, shared by run-replay.ps1 (accoreconsole) and tests\Zw\run-zw-tests.ps1
# (-Suite bridge, ZWCAD). One definition of the objects every run starts with, of the selections and of what each run
# asks the bridge to do, so the two CADs run the same requests (tests\BridgeCoreTests\Acad\requests_*.jsonl) and the same
# checker (bridge_acad_check.py) judges both. See run-replay.ps1 for what each run covers.

# The request files every run needs, copied beside the work folder's drawing.
$script:BridgeRequestFiles = @('requests_empty.jsonl', 'requests_selected.jsonl', 'requests_duct.jsonl', 'requests_boq.jsonl',
    'requests_cancel.jsonl', 'requests_units.jsonl', 'requests_routes.jsonl', 'requests_sized_duct.jsonl', 'requests_sized_water.jsonl')

function Copy-BridgeRequestFiles {
    param([string]$From, [string]$Work)
    foreach ($f in $script:BridgeRequestFiles) { Copy-Item -LiteralPath (Join-Path $From $f) $Work -Force }
}

# The objects every run starts with: a tagged room polyline and a line on BRIDGE-TEST, three single-line ducts on
# BRIDGE-DUCT (far from anything else), a CHWS DN100 line (for export_boq), two pipes "of another office" with their
# size labels (for propose_norm). -ZeroOsmode: the AutoCAD run sets OSMODE 0 in its own isolated profile so that a typed
# pick point is not snapped; the ZWCAD runs use HVACTESTSAFE / HVACTESTRESTORE for that instead (the user's profile).
function Get-BridgeSetupLines {
    param([switch]$ZeroOsmode)
    $lines = @('(setvar "PICKFIRST" 1)')
    if ($ZeroOsmode) { $lines += '(setvar "OSMODE" 0)' }
    $lines += @(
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
        "(entmakex '((0 . `"TEXT`") (8 . `"BRIDGE-NOTE`") (10 -498000.0 -469850.0 0.0) (40 . 250.0) (1 . `"CHWS-DN50`")))")
    return $lines
}

# The selections (pickfirst sets) of the runs.
$script:SelectTest = "(sssetfirst nil (ssget `"_X`" '((8 . `"BRIDGE-TEST`"))))"
$script:SelectDuct = "(sssetfirst nil (ssget `"_X`" '((8 . `"BRIDGE-DUCT`"))))"
$script:SelectBoq = '(sssetfirst nil (ssadd hvbq))'
$script:SelectWater = "(sssetfirst nil (ssget `"_X`" '((8 . `"BRIDGE-WATER`"))))"
$script:SelectPlaced = "(sssetfirst nil (ssget `"_X`" '((0 . `"INSERT`") (-3 (`"HVACAI_PLACED`")))))"
$script:SelectServe = "(sssetfirst nil (ssget `"_X`" '((8 . `"BRIDGE-TEST,M-P-WS,M-HVAC-CHWS,BRIDGE-NOTE`"))))"

# What each run does after its header (and before its footer): replay (HVACAI_TEST_ANSWER=no), proposals (yes),
# cancel (cancel), serve (yes; a real pipe client runs beside it). The test answer of each is in Get-BridgeAnswer.
function Get-BridgeBodies {
    param([string]$Work)
    $r = @{}
    $r.replay = @(
        '(sssetfirst nil nil)',
        'HVACAIBRIDGE', '_Replay', (Join-Path $Work 'requests_empty.jsonl'), (Join-Path $Work 'responses_empty.jsonl'),
        $script:SelectTest,
        'HVACAIBRIDGE', '_Replay', (Join-Path $Work 'requests_selected.jsonl'), (Join-Path $Work 'responses_selected.jsonl'))
    $r.proposals = @(
        $script:SelectDuct,
        'HVACAIBRIDGE', '_Replay', (Join-Path $Work 'requests_duct.jsonl'), (Join-Path $Work 'responses_duct.jsonl'),
        '-500000,-500000',
        $script:SelectBoq,
        'HVACAIBRIDGE', '_Replay', (Join-Path $Work 'requests_boq.jsonl'), (Join-Path $Work 'responses_boq.jsonl'),
        $script:SelectTest,
        'HVACAIBRIDGE', '_Replay', (Join-Path $Work 'requests_units.jsonl'), (Join-Path $Work 'responses_units.jsonl'),
        $script:SelectPlaced,
        'HVACAIBRIDGE', '_Replay', (Join-Path $Work 'requests_routes.jsonl'), (Join-Path $Work 'responses_routes.jsonl'),
        '2500,-3000')
    $r.cancel = @(
        $script:SelectBoq,
        'HVACAIBRIDGE', '_Replay', (Join-Path $Work 'requests_cancel.jsonl'), (Join-Path $Work 'responses_cancel.jsonl'))
    # Phase E (sizing through the bridge, HVACAI_TEST_ANSWER=yes): the three BRIDGE-DUCT lines with propose_ductline size_mode calculate (the pick is the
    # next script line, the A2 table is accepted by test mode, then Yes), and a two-line water network of its own (made here, so the other runs'
    # drawing is unchanged) with propose_water_sizes (plant end given, the B2 table accepted by test mode).
    $r.sized = @(
        "(entmakex '((0 . `"LINE`") (8 . `"BRIDGE-WATER`") (10 -520000.0 -540000.0 0.0) (11 -512000.0 -540000.0 0.0)))",
        "(entmakex '((0 . `"LINE`") (8 . `"BRIDGE-WATER`") (10 -516000.0 -540000.0 0.0) (11 -516000.0 -544000.0 0.0)))",
        $script:SelectDuct,
        'HVACAIBRIDGE', '_Replay', (Join-Path $Work 'requests_sized_duct.jsonl'), (Join-Path $Work 'responses_sized_duct.jsonl'),
        '-500000,-500000',
        $script:SelectWater,
        'HVACAIBRIDGE', '_Replay', (Join-Path $Work 'requests_sized_water.jsonl'), (Join-Path $Work 'responses_sized_water.jsonl'))
    $r.serve = @($script:SelectServe, 'HVACAIBRIDGE', '_Serve', '120', 'HVACAIBRIDGE', '_Status', 'HVACAIBRIDGE', '_Stop')
    # Run 5 (phase C2, the room review): the same selection and the same served bridge, but with NO test answer, so a review
    # stays open until the client's test_review ends it (bridge_acad_check.py client --review).
    $r.servereview = $r.serve
    # Run 6 (phase D2, the loads and units review): its own room outline on HVAC-ROOM (HVACAI_ROOM data, 20 m2, far from the other
    # objects), the only object selected, no test answer (bridge_acad_check.py client --loadunits).
    $r.serveloadunits = @(
        "(entmakex '((0 . `"LWPOLYLINE`") (100 . `"AcDbEntity`") (8 . `"HVAC-ROOM`") (100 . `"AcDbPolyline`") (90 . 4) (70 . 1) (10 20000.0 0.0) (10 25000.0 0.0) (10 25000.0 4000.0) (10 20000.0 4000.0) (-3 (`"HVACAI_ROOM`" (1000 . `"R9`") (1000 . `"room`") (1000 . `"Office B`") (1040 . 20.0)))))",
        "(sssetfirst nil (ssget `"_X`" '((8 . `"HVAC-ROOM`"))))",
        'HVACAIBRIDGE', '_Serve', '120', 'HVACAIBRIDGE', '_Status', 'HVACAIBRIDGE', '_Stop')
    return $r
}

$script:BridgeAnswers = @{ replay = 'no'; proposals = 'yes'; sized = 'yes'; cancel = 'cancel'; serve = 'yes'; servereview = ''; serveloadunits = '' }
function Get-BridgeAnswer { param([string]$Run) return $script:BridgeAnswers[$Run] }

# Run 1's snapshot gets a result file, so that run 2's apply_norm reaches the session check (another CAD process).
function Set-BridgeSnapshotResult {
    param([string]$Work)
    $snapFolder = Join-Path $Work 'home\work\bridge\s-snap'
    if (Test-Path -LiteralPath $snapFolder) { Set-Content -Encoding ASCII -Path (Join-Path $snapFolder 'norm.json') -Value '{"version":1,"status":"ok"}' }
}

# HVACQTO's workbook of test mode lands in the work folder; each run's copy is kept under its own name.
function Move-BridgeWorkbook {
    param([string]$Work, [string]$To)
    $workbook = Join-Path $Work 'HVAC_Quantity_Takeoff.xml'
    if (Test-Path -LiteralPath $workbook) { Move-Item -LiteralPath $workbook (Join-Path $Work $To) -Force }
}

# The settings folder of test mode (HVACAI_TEST_SETTINGS) for the runs: propose_load_units runs heat_load.py in the add-in, which finds
# python.exe and its script through HVACLOAD.settings (the repo's venv and heat_load.py). Nothing else is overridden.
function New-BridgeSettings {
    param([string]$Repo, [string]$Work)
    $dir = Join-Path $Work 'settings'
    New-Item -ItemType Directory -Force $dir | Out-Null
    Set-Content -Encoding ASCII -Path (Join-Path $dir 'HVACLOAD.settings') -Value @("python=$(Join-Path $Repo 'venv\Scripts\python.exe')", "script=$(Join-Path $Repo 'heat_load.py')")
    return $dir
}

# The aitools config of the Python side (its work folder and the project maps beside it stay in the test folder).
function Write-BridgeAiConfig {
    param([string]$Work)
    $aiConfig = Join-Path $Work 'aitools_config.json'
    @{ work_dir = (Join-Path $Work 'aiwork'); drawing_dirs = @($Work); bridge_queue_timeout_s = 60; bridge_user_timeout_s = 120 } |
        ConvertTo-Json | Set-Content -Encoding ASCII -Path $aiConfig
    return $aiConfig
}
