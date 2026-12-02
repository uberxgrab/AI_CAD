# Runs the ZWCAD tests: a smoke test of the add-in loaded into ZWCAD, and the writer tests that also
# exist for accoreconsole (HVACDUCT/HVACDUCTALIGN, HVACPLACEUNITS, HVACPLACEODU/HVACRISER, HVACNORM/
# HVACDUCTLINE), run inside ZWCAD on COPIES of the drawings.
#
#   powershell -File tests\Zw\run-zw-tests.ps1 [-Suite smoke|writers|scripted|bridge|palette|all|duct|unit|oduriser|norm] [-Scenario all|name,name] [-ZwDir D:\ZWCAD] [-TimeoutSec 300] [-NoBuild] [-AddinDll <dll>]
#
# Suites: smoke, the writer suites (duct, unit, oduriser, norm), scripted (the commands, tests\Scripted) and bridge (the AI
# bridge, the ZWCAD twin of tests\BridgeCoreTests\Acad\run-replay.ps1, see the bridge section below) and palette (phase P0 of
# docs/SIZING_REVIEW_PLAN.md, the review window, see the palette section below). "all" runs norm last: it
# never leaves by itself, so the runner stops it, and the next ZWCAD start shows a "Crashed in your last running" box (answered).
#
# ZWCAD has no console like accoreconsole, so every suite runs in its own, separate ZWCAD.exe instance
# (started with  ZWCAD.exe [drawing] /b run.scr ), with the user's ZWCAD profile and settings. The script
# NETLOADs DLL copies from a fresh work folder %TEMP%\HvacAiZwTests\<timestamp>\, so the build output is
# never locked. Results come from log files the test DLLs write (PASS/FAIL/SUMMARY lines).
#
# Drawings: ZWCAD opens a drawing with missing SHX fonts (the template has them) with a blocking "Missing SHX Files"
# dialog, so the duct suite does not open its work copy as a document: HVACZWUSEWORKDWG (ZwSmokeTests) reads it into
# a side database and makes that the working database. The unit suite gets a synthetic rooms drawing from
# HVACZWMAKEROOMS the same way. The oduriser and norm suites use the blank Drawing1 ZWCAD starts with.
#
# The scripted suite (tests\Scripted, see docs/TESTING.md) is different: it runs the COMMANDS of the add-in, with HVACAI_TEST=1 in the
# environment of its own ZWCAD instances (test mode: dialogs accepted with their defaults, nothing remembered). One instance
# builds the scenario drawings (HVACTESTBUILD), then one instance per scenario opens that DWG, feeds
# tests\Scripted\scenarios\<name>.scr and dumps the model space as JSON; tests\Scripted\compare.py checks the dumps. The
# dumps go to <work folder>\scripted\dump (hand that folder to run-acad-scripted.ps1 -ZwDump for the AutoCAD comparison).
#
# Safety:
# - The runner records the process id of every ZWCAD it starts and only ever stops THAT id (on timeout, or
#   when the instance did not leave by itself after the run). A ZWCAD, acad.exe or EXCEL.EXE of the user
#   is never closed, attached to or sent input.
# - If a dialog blocks the run, the instance is stopped at the timeout and the titles of its windows are
#   printed. No security/trust setting is changed. CAD\MEP_DWT_3.dwg is only copied, never opened.
# - If the per-user autoload key of register-zwcad.ps1 exists, the test instance would load the add-in a
#   second time; the run warns about it (the smoke test then fails "loaded exactly once").
# - Exit code 0 means every suite finished and every check passed; 1 failed checks; 2 a suite did not finish.
param(
    [ValidateSet('smoke', 'writers', 'scripted', 'bridge', 'palette', 'all', 'duct', 'unit', 'oduriser', 'norm')][string]$Suite = 'all',
    [string]$Scenario = 'all',
    [switch]$StrictKnown,
    [string]$ZwDir = 'D:\ZWCAD',
    [int]$TimeoutSec = 300,
    [switch]$NoBuild,
    [string]$AddinDll = ''
)

$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$zwExe = Join-Path $ZwDir 'ZWCAD.exe'
if (-not (Test-Path -LiteralPath $zwExe)) { Write-Error "ZWCAD.exe not found in $ZwDir (use -ZwDir)"; exit 2 }
$buildRoot = Join-Path $env:TEMP 'HvacAiZwTests\build'
$stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
$work = Join-Path $env:TEMP "HvacAiZwTests\$stamp"
New-Item -ItemType Directory -Force $work | Out-Null

Add-Type -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
public static class ZwWindows {
    delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc p, IntPtr l);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
    public static List<string> Titles(int pid) {
        var list = new List<string>();
        EnumWindows((h, l) => {
            uint p; GetWindowThreadProcessId(h, out p);
            if (p == (uint)pid && IsWindowVisible(h)) {
                var sb = new StringBuilder(256); GetWindowText(h, sb, 256);
                if (sb.Length > 0) list.Add(sb.ToString());
            }
            return true; }, IntPtr.Zero);
        return list;
    }
}
'@

# After an instance of ours was stopped (the norm suite never leaves by itself, a timeout), the NEXT ZWCAD start shows a modal
# "ZWCAD Crashed in your last running, do you want to send diagnostic information back to ZWSOFT?" box, which stops the script
# (found 30/11: instances after a stopped one stalled until the timeout). The poll loop answers "No" to that box in the
# instance it started itself (nothing is sent, "Remember my choice" is not ticked, no setting changes).
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
using System.Text;
public static class ZwCrashDialog {
    delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc p, IntPtr l);
    [DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr p, EnumProc cb, IntPtr l);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
    public static bool AnswerNo(int pid) {
        IntPtr no = IntPtr.Zero; bool found = false;
        EnumWindows((h, l) => {
            uint p; GetWindowThreadProcessId(h, out p);
            if (p != (uint)pid || !IsWindowVisible(h)) return true;
            var cn = new StringBuilder(64); GetClassName(h, cn, 64);
            if (cn.ToString() != "#32770") return true;
            IntPtr candidate = IntPtr.Zero; bool text = false;
            EnumChildWindows(h, (c, l2) => {
                var t = new StringBuilder(512); GetWindowText(c, t, 512);
                var k = new StringBuilder(64); GetClassName(c, k, 64);
                if (k.ToString() == "Static" && t.ToString().IndexOf("Crashed in your last running", StringComparison.OrdinalIgnoreCase) >= 0) text = true;
                if (k.ToString() == "Button" && t.ToString() == "No") candidate = c;
                return true; }, IntPtr.Zero);
            if (text && candidate != IntPtr.Zero) { no = candidate; found = true; }
            return true; }, IntPtr.Zero);
        if (!found) return false;
        SendMessage(no, 0x00F5, IntPtr.Zero, IntPtr.Zero);   // BM_CLICK
        return true;
    }
}
'@

# ---------------------------------------------------------------- warnings about the environment
$others = @(Get-Process -Name ZWCAD -ErrorAction SilentlyContinue)
if ($others.Count -gt 0) {
    Write-Output ("NOTE: ZWCAD is already running (pid {0}); it is not touched. Each suite starts its own instance." -f (($others | ForEach-Object Id) -join ','))
}
$autoload = @(Get-ChildItem 'HKCU:\Software\ZWSOFT\ZWCAD\2026' -ErrorAction SilentlyContinue |
    ForEach-Object { Join-Path $_.PSPath 'Applications\HvacAiCadAddin' } | Where-Object { Test-Path $_ })
if ($autoload.Count -gt 0) {
    Write-Output "WARNING: the autoload key exists ($($autoload -join '; ')). The test instance loads the add-in from it too, so the smoke test 'loaded exactly once' will fail. Run register-zwcad.ps1 -Unregister to test cleanly."
}

# ---------------------------------------------------------------- build
$projects = [ordered]@{
    # The add-in is built into its own folder (OutDir), never into cad_addin\bin\Zw: a ZWCAD with the autoload key holds
    # that DLL locked. -AddinDll <path> runs an add-in DLL that is already built instead (no build of it).
    addin    = @{ Proj = 'cad_addin\HvacAiCadAddin.Zw.csproj'; Dll = "$buildRoot\addin\HvacAiCadAddin.dll" }
    smoke    = @{ Proj = 'tests\Zw\ZwSmokeTests\ZwSmokeTests.csproj'; Dll = "$buildRoot\smoke\bin\Debug\net48\ZwSmokeTests.dll" }
    duct     = @{ Proj = 'tests\Zw\ZwDuctTests\ZwDuctTests.csproj'; Dll = "$buildRoot\duct\bin\Debug\net48\DuctAcadTests.dll" }
    unit     = @{ Proj = 'tests\Zw\ZwUnitTests\ZwUnitTests.csproj'; Dll = "$buildRoot\unit\bin\Debug\net48\UnitAcadTests.dll" }
    oduriser = @{ Proj = 'tests\Zw\ZwOduRiserTests\ZwOduRiserTests.csproj'; Dll = "$buildRoot\oduriser\bin\Debug\net48\OduRiserAcadTests.dll" }
    norm     = @{ Proj = 'tests\Zw\ZwNormTests\ZwNormTests.csproj'; Dll = "$buildRoot\norm\bin\Debug\net48\NormAcadTests.dll" }
    scripted = @{ Proj = 'tests\Zw\ZwScriptedTests\ZwScriptedTests.csproj'; Dll = "$buildRoot\scripted\bin\Debug\net48\ScriptedTests.dll" }
}
$suites = switch ($Suite) { 'writers' { @('duct', 'unit', 'oduriser', 'norm') } 'all' { @('smoke', 'duct', 'unit', 'oduriser', 'scripted', 'bridge', 'palette', 'norm') } default { @($Suite) } }
# The bridge suite uses the test commands of the scripted suite (HVACTESTSAFE / RESTORE / TRACE / INFO), so it needs that DLL too.
$needed = @('addin', 'smoke') + @($suites | ForEach-Object { if ($_ -eq 'bridge') { 'scripted' } elseif ($_ -eq 'palette') { 'smoke' } else { $_ } } | Where-Object { $_ -ne 'smoke' } | Select-Object -Unique)

if (-not $NoBuild) {
    foreach ($name in $needed) {
        Write-Output "building $name"
        if ($name -eq 'addin' -and $AddinDll) { continue }
        [string[]]$extra = if ($name -eq 'addin') { @("-p:OutDir=$buildRoot\addin\") } else { @() }
        $out = & dotnet build (Join-Path $repo $projects[$name].Proj) -c Debug -p:Platform=x64 "-p:ZwDir=$ZwDir" @extra 2>&1
        if ($LASTEXITCODE -ne 0) { $out | Select-Object -Last 15 | ForEach-Object { Write-Output $_ }; Write-Error "build of $name failed"; exit 2 }
    }
}

# ---------------------------------------------------------------- copies: DLLs, drawings
$dllDir = Join-Path $work 'dll'
New-Item -ItemType Directory -Force $dllDir | Out-Null
$dlls = @{}
foreach ($name in $needed) {
    $src = $projects[$name].Dll
    if ($name -eq 'addin' -and $AddinDll) { $src = $AddinDll }
    if (-not [System.IO.Path]::IsPathRooted($src)) { $src = Join-Path $repo $src }
    if (-not (Test-Path -LiteralPath $src)) { Write-Error "missing $src (build first)"; exit 2 }
    $target = Join-Path $dllDir (Split-Path $src -Leaf)
    Copy-Item -LiteralPath $src $target -Force
    $dlls[$name] = $target
}
$template = Join-Path $work 'template.dwg'
Copy-Item -LiteralPath (Join-Path $repo 'CAD\MEP_DWT_3.dwg') $template -Force

# ---------------------------------------------------------------- one ZWCAD instance per suite
function Invoke-ZwSuite {
    param([string]$Name, [string[]]$Netload, [string[]]$Commands, [hashtable]$Env, [string]$Drawing = '', [string]$Log, [switch]$NoSummary, [switch]$NoFinish, [scriptblock]$OnPoll)

    $dir = Join-Path $work $Name
    New-Item -ItemType Directory -Force $dir | Out-Null
    $done = Join-Path $dir 'done.txt'
    Remove-Item $Log, $done -ErrorAction SilentlyContinue

    $lines = @()
    foreach ($dll in $Netload) { $lines += '_.NETLOAD'; $lines += "`"$dll`"" }
    $lines += $Commands
    if (-not $NoFinish) {   # a deferred scenario ends with HVACZWFINISH in its own queued tail
        $lines += 'HVACZWFINISH'
        $lines += '_.QUIT'      # reached only if HVACZWFINISH could not quit
        $lines += '_N'
    }
    $scr = Join-Path $dir 'run.scr'
    Set-Content -Encoding ASCII -Path $scr -Value $lines

    $Env['HVACZW_LOG'] = $Log
    $Env['HVACZW_DONE'] = $done
    $Env['HVACZW_TEMPLATE'] = $template
    $Env['HVACZW_ADDIN'] = $dlls['addin']
    foreach ($key in $Env.Keys) { Set-Item -Path "Env:$key" -Value $Env[$key] }

    $argList = @()
    if ($Drawing) { $argList += "`"$Drawing`"" }
    $argList += '/b'
    $argList += "`"$scr`""
    $before = @(Get-Process -Name ZWCAD -ErrorAction SilentlyContinue | ForEach-Object Id)
    $p = Start-Process -FilePath $zwExe -ArgumentList ($argList -join ' ') -WorkingDirectory $ZwDir -PassThru
    $pidMine = $p.Id
    Write-Host "[$Name] started ZWCAD pid $pidMine ($($argList -join ' '))"

    $sw = [Diagnostics.Stopwatch]::StartNew()
    $doneSeen = $null
    $crashAnswered = $false
    $finished = $false
    $summary = $null
    while ($sw.Elapsed.TotalSeconds -lt $TimeoutSec) {
        if ($p.HasExited) { $finished = $true; break }
        if ($OnPoll) { & $OnPoll }
        if (-not $crashAnswered -and [ZwCrashDialog]::AnswerNo($pidMine)) { $crashAnswered = $true; Write-Host "[$Name] answered No to the 'ZWCAD Crashed in your last running' box (an earlier instance of this run was stopped)" }
        if (Test-Path $done) {
            if (-not $doneSeen) { $doneSeen = [Diagnostics.Stopwatch]::StartNew() }
            elseif ($doneSeen.Elapsed.TotalSeconds -gt 25) { break }   # asked to quit, but did not (the norm suite does this, see docs/TESTING.md)
        }
        Start-Sleep -Milliseconds 500
    }
    $timedOut = -not $finished -and -not $doneSeen
    if (-not $p.HasExited) {
        $titles = @([ZwWindows]::Titles($pidMine))
        if ($timedOut) { Write-Host "[$Name] TIMEOUT after $TimeoutSec s; windows of pid ${pidMine}: $($titles -join ' | ')" }
        else {
            Write-Host "[$Name] done, but ZWCAD did not quit; windows: $($titles -join ' | ')"
            $kids = @(Get-CimInstance Win32_Process -Filter "ParentProcessId=$pidMine" -ErrorAction SilentlyContinue | ForEach-Object { "$($_.Name) pid $($_.ProcessId)" })
            Write-Host "[$Name] child processes of pid ${pidMine}: $($kids -join ', ')"
        }
        Write-Host "[$Name] stopping my own ZWCAD pid $pidMine"
        Stop-Process -Id $pidMine -Force -ErrorAction SilentlyContinue
        $null = $p.WaitForExit(15000)
    }
    $exit = if ($p.HasExited) { $p.ExitCode } else { 'n/a' }
    Write-Host "[$Name] ZWCAD exit code $exit after $([int]$sw.Elapsed.TotalSeconds) s"

    $result = [pscustomobject]@{ Name = $Name; Passed = 0; Failed = 0; Finished = $false; Fails = @(); Notes = @(); TimedOut = $timedOut }
    if ($NoSummary) {
        # Scripted suite: no SUMMARY line; the run counts as finished when HVACZWFINISH ran (the done file).
        $result.Finished = (Test-Path $done)
        return $result
    }
    if (-not (Test-Path $Log)) {
        Write-Host "[$Name] no log written (did the instance start and run the script? exit $exit)"
        return $result
    }
    $text = @(Get-Content $Log -Encoding UTF8)
    $summaryLine = $text | Where-Object { $_ -like 'SUMMARY*' } | Select-Object -Last 1
    $result.Fails = @($text | Where-Object { $_ -like 'FAIL*' })
    $result.Notes = @($text | Where-Object { $_ -like 'INFO*' })
    if ($summaryLine -match 'passed=(\d+) failed=(\d+)') {
        $result.Passed = [int]$Matches[1]; $result.Failed = [int]$Matches[2]; $result.Finished = $true
    } else {
        Write-Host "[$Name] no SUMMARY line; last log lines:"
        $text | Select-Object -Last 8 | ForEach-Object { Write-Host "    $_" }
    }
    $result.Notes | ForEach-Object { Write-Host "[$Name] $_" }
    $result.Fails | ForEach-Object { Write-Host "[$Name] $_" }
    Write-Host "[$Name] $summaryLine   log: $Log"
    return $result
}

# An instance that stalls at startup (seen on 30/11: twice, one in 30 instances, nothing at all in the log, only the ZWCAD
# frame) is run once more; a second timeout counts as the failure it is. Not for runs with a pipe client beside them.
function Invoke-ZwSuiteRetry {
    param([string]$Name, [string[]]$Netload, [string[]]$Commands, [hashtable]$Env, [string]$Drawing = '', [string]$Log, [switch]$NoSummary, [switch]$NoFinish, [scriptblock]$OnPoll)
    $r = Invoke-ZwSuite @PSBoundParameters
    if ($r.TimedOut) {
        Write-Host "[$Name] timed out: running it once more"
        $r = Invoke-ZwSuite @PSBoundParameters
    }
    return $r
}

$results = @()
foreach ($name in ($suites | Where-Object { $_ -ne 'scripted' -and $_ -ne 'bridge' -and $_ -ne 'palette' })) {
    $log = Join-Path $work "$name\$name.log"
    New-Item -ItemType Directory -Force (Join-Path $work $name) | Out-Null
    switch ($name) {
        'smoke' {
            $results += Invoke-ZwSuite -Name 'smoke' -Netload @($dlls['addin'], $dlls['smoke']) -Commands @('HVACZWSMOKE') -Env @{} -Log $log
        }
        'duct' {
            $drawing = Join-Path $work 'duct\work.dwg'
            Copy-Item -LiteralPath $template $drawing -Force
            $results += Invoke-ZwSuite -Name 'duct' -Netload @($dlls['smoke'], $dlls['duct']) -Commands @('HVACZWUSEWORKDWG', 'DUCTTEST') -Log $log -Env @{
                HVACDUCT_LOG = $log; HVACDUCT_TEMPLATE = $template; HVACZW_WORKDWG = $drawing }
        }
        'unit' {
            $results += Invoke-ZwSuite -Name 'unit' -Netload @($dlls['smoke'], $dlls['unit']) -Commands @('HVACZWMAKEROOMS', 'UNITTEST') -Log $log -Env @{
                HVACUNITS_LOG = $log; HVACUNITS_TEMPLATE = $template; HVACUNITS_GOLDEN = (Join-Path $repo 'tests\UnitCoreTests\unit_assemblies_golden.txt') }
        }
        'oduriser' {
            $results += Invoke-ZwSuite -Name 'oduriser' -Netload @($dlls['smoke'], $dlls['oduriser']) -Commands @('ODURISERTEST') -Log $log -Env @{
                HVACODU_LOG = $log; HVACODU_TEMPLATE = $template }
        }
        'norm' {
            $results += Invoke-ZwSuite -Name 'norm' -Netload @($dlls['smoke'], $dlls['norm']) -Commands @('NORMTEST', 'DUCTLINETEST') -Log $log -Env @{
                HVACNORM_LOG = $log; HVACNORM_TEMPLATE = $template
                HVACNORM_PYTHON = (Join-Path $repo 'venv\Scripts\python.exe'); HVACNORM_SCRIPT = (Join-Path $repo 'mep_normalize.py') }
        }
    }
}

if ($suites -contains 'scripted') {
    . (Join-Path $repo 'tests\Scripted\ScriptedCommon.ps1')
    $scenarioDir = Join-Path $repo 'tests\Scripted\scenarios'
    $names = Get-ScenarioNames -ScenarioDir $scenarioDir -Wanted $Scenario
    $sWork = Join-Path $work 'scripted'
    $dumpDir = Join-Path $sWork 'dump'
    New-Item -ItemType Directory -Force $sWork, $dumpDir | Out-Null
    $sLog = Join-Path $sWork 'scripted.log'
    $testEnv = @{
        HVACAI_TEST = '1'; HVACAI_TEST_TEMPLATE = $template; HVACAI_TEST_LOG = $sLog; HVACAI_TEST_WORK = $sWork; HVACAI_TEST_DATA = $repo
        HVACTEST_WORK = $sWork; HVACTEST_LOG = $sLog; HVACTEST_CAD = 'zwcad'; HVACTEST_CAD_VERSION = 'ZWCAD 2026'
        HVACTEST_ONLY = ($names -join ','); HVACAI_TEST_SETTINGS = (New-ScenarioSettings -Repo $repo -Work $sWork) }
    # Instance 1 builds the scenario drawings; then one instance per scenario.
    $null = Invoke-ZwSuiteRetry -Name 'scripted-build' -Netload @($dlls['smoke'], $dlls['scripted']) -Commands @('HVACTESTBUILD') -Env $testEnv -Log (Join-Path $sWork 'build.zwlog') -NoSummary
    $notFinished = @()
    foreach ($name in $names) {
        $dwg = Join-Path $sWork "drawings\$name.dwg"
        if (-not (Test-Path -LiteralPath $dwg)) { Write-Host "[scripted] scenario drawing not built: $name"; $notFinished += $name; continue }
        $body = Get-ScenarioBody -ScenarioDir $scenarioDir -Name $name -Cad 'zwcad'
        $built = New-ScenarioScript -Pre @('HVACTESTINFO', 'HVACTESTTRACE', 'HVACTESTSAFE', '_.ZOOM', '_E') -Body $body -Footer @('HVACTESTRESTORE', 'HVACZWFINISH') -TailPath (Join-Path $sWork "$name.tail.scr")
        # An instance that hangs before its script runs (seen once on 30/11, a startup stall: nothing in the log) is run once
        # more; a second timeout counts as the failure it is.
        for ($attempt = 1; $attempt -le 2; $attempt++) {
            $client = Start-ScenarioClient -Repo $repo -ScenarioDir $scenarioDir -Name $name -Work $sWork -TimeoutSec $TimeoutSec
            # The scenario's own variables (tests\Scripted\scenarios\<name>.env) are set for this instance only.
            $scenarioEnv = Get-ScenarioEnv -ScenarioDir $scenarioDir -Name $name
            $runEnv = $testEnv.Clone()
            foreach ($key in $scenarioEnv.Keys) { $runEnv[$key] = $scenarioEnv[$key] }
            $ran = Invoke-ZwSuite -Name "s_$name" -Netload @($dlls['addin'], $dlls['smoke'], $dlls['scripted']) -Commands $built.Lines -NoFinish:$built.Deferred -Drawing $dwg -Env $runEnv -Log (Join-Path $sWork "$name.zwlog") -NoSummary
            foreach ($key in $scenarioEnv.Keys) { Remove-Item "Env:$key" -ErrorAction SilentlyContinue }
            Stop-ScenarioClient $client
            if (-not $ran.TimedOut) { break }
            Write-Host "[scripted] $name timed out (attempt $attempt of 2)"
        }
        if (-not (Test-Path (Join-Path $dumpDir "$name.zwcad.json"))) { $notFinished += $name }
    }
    # HVACTESTSAFE sets OSMODE 0 in the user's ZWCAD profile and HVACTESTRESTORE puts it back; a killed instance leaves
    # <work>\osmode.orig behind, and one more instance restores the value from it.
    if (Test-Path (Join-Path $sWork 'osmode.orig')) {
        Write-Host "[scripted] WARNING: OSMODE was not restored by a killed instance; restoring it from osmode.orig"
        $null = Invoke-ZwSuite -Name 'scripted-repair' -Netload @($dlls['smoke'], $dlls['scripted']) -Commands @('HVACTESTRESTORE') -Env $testEnv -Log (Join-Path $sWork 'repair.zwlog') -NoSummary
    }
    foreach ($key in $testEnv.Keys) { Remove-Item "Env:$key" -ErrorAction SilentlyContinue }
    Read-ScenarioLog $sLog | Where-Object { $_ -like 'FAIL*' -or $_ -like 'TESTMODE*' } | ForEach-Object { Write-Host "[scripted] $_" }
    $cmp = Invoke-ScenarioCompare -Repo $repo -DumpDir $dumpDir -Scenarios $names -Cads @('zwcad') -ReportPath (Join-Path $sWork 'report.txt') -Strict:$StrictKnown
    $summary = $cmp.Summary
    $r = [pscustomobject]@{ Name = 'scripted'; Passed = 0; Failed = 0; Finished = ($notFinished.Count -eq 0 -and [bool]$summary); Fails = @(); Notes = @() }
    if ("$summary" -match 'passed=(\d+) failed=(\d+)') { $r.Passed = [int]$Matches[1]; $r.Failed = [int]$Matches[2] }
    if ($notFinished.Count -gt 0) { Write-Host "[scripted] did not finish: $($notFinished -join ', ')" }
    $results += $r
}

# ---------------------------------------------------------------- the bridge suite (Phase 2 step 7)
# The ZWCAD twin of tests\BridgeCoreTests\Acad\run-replay.ps1: the same objects, selections, request files and checker
# (bridge_acad_check.py --cad ZWCAD), from tests\BridgeCoreTests\Acad\BridgeScripts.ps1, one ZWCAD instance per run (the
# test answer is an environment variable of the instance):
#   replay (answer no), proposals (yes), cancel (cancel): "HVACAIBRIDGE _Replay" inside the command;
#   serve (yes): "HVACAIBRIDGE _Serve" with a real pipe client beside it (standard library, then the MCP tool functions).
# The drawing is a BLANK one made by HVACZWMAKEBLANK (ZWCAD opens the template with a blocking "Missing SHX Files" dialog);
# the template's blocks and layers come in through HVACAI_TEST_TEMPLATE, as in the scripted suite. OSMODE goes through
# HVACTESTSAFE / HVACTESTRESTORE (the user's profile). The bridge home, the Python work folder and the project maps are in
# the work folder, so nothing reaches the user's %LOCALAPPDATA%\HvacAiCad and a bridge the user started is never contacted.
if ($suites -contains 'bridge') {
    . (Join-Path $repo 'tests\BridgeCoreTests\Acad\BridgeScripts.ps1')
    . (Join-Path $repo 'tests\Scripted\ScriptedCommon.ps1')
    $bridgeSrc = Join-Path $repo 'tests\BridgeCoreTests\Acad'
    $checker = Join-Path $bridgeSrc 'bridge_acad_check.py'
    $python = Join-Path $repo 'venv\Scripts\python.exe'
    $bWork = Join-Path $work 'bridge'
    New-Item -ItemType Directory -Force $bWork | Out-Null
    $bLog = Join-Path $bWork 'testmode.log'
    $bridgeDwg = Join-Path $bWork 'bridge_work.dwg'
    Copy-BridgeRequestFiles -From $bridgeSrc -Work $bWork
    $bEnv = @{
        HVACAI_TEST = '1'; HVACAI_TEST_TEMPLATE = $template; HVACAI_TEST_LOG = $bLog; HVACAI_TEST_WORK = $bWork
        HVACTEST_WORK = $bWork; HVACTEST_LOG = $bLog; HVACTEST_CAD = 'zwcad'; HVACTEST_CAD_VERSION = 'ZWCAD 2026'
        HVACAI_BRIDGE_HOME = (Join-Path $bWork 'home'); AITOOLS_CONFIG = (Write-BridgeAiConfig -Work $bWork); HVACZW_BLANKDWG = $bridgeDwg }
    # propose_load_units (the servereview run, phase D2) runs heat_load.py in the add-in: HVACLOAD.settings names python.exe and the script.
    $bEnv['HVACAI_TEST_SETTINGS'] = New-BridgeSettings -Repo $repo -Work $bWork
    $bridgeDlls = @($dlls['addin'], $dlls['smoke'], $dlls['scripted'])
    $bodies = Get-BridgeBodies -Work $bWork
    $bNotFinished = @()
    $liveVariants = @('units', 'boq', 'review')

    # One run: its own ZWCAD instance on a copy of the blank drawing, the setup objects, then the body of the run.
    function Invoke-BridgeRun {
        param([string]$Label, [string[]]$Body, [string]$Answer, [switch]$Live, [switch]$Retry, [scriptblock]$OnPoll)
        $env2 = $bEnv.Clone()
        $env2['HVACAI_TEST_ANSWER'] = $Answer
        # bridge_work.dwg in a folder per run: the checks expect that drawing name
        New-Item -ItemType Directory -Force (Join-Path $bWork "run-$Label") | Out-Null
        $dwg = Join-Path $bWork "run-$Label\bridge_work.dwg"
        Copy-Item -LiteralPath $bridgeDwg $dwg -Force
        $lines = @('HVACTESTINFO', 'HVACTESTTRACE', 'HVACTESTSAFE') + (Get-BridgeSetupLines) + @('_.ZOOM', '_E') + $Body
        if (-not $Live) { $lines += 'HVACTESTRESTORE' }
        $run = if ($Retry) { 'Invoke-ZwSuiteRetry' } else { 'Invoke-ZwSuite' }
        $r = & $run -Name "b_$Label" -Netload $bridgeDlls -Commands $lines -NoFinish:$Live -Drawing $dwg -Env $env2 -Log (Join-Path $bWork "$Label.zwlog") -NoSummary -OnPoll $OnPoll
        if (-not $r.Finished) { $script:bNotFinished += $Label }
        return $r
    }

    # The blank drawing.
    $null = Invoke-ZwSuiteRetry -Name 'b_blank' -Netload @($dlls['smoke']) -Commands @('HVACZWMAKEBLANK') -Env $bEnv.Clone() -Log (Join-Path $bWork 'blank.zwlog') -NoSummary
    if (-not (Test-Path -LiteralPath $bridgeDwg)) {
        Write-Host '[bridge] the blank drawing was not made; no bridge run'
        $bNotFinished += 'blank'
    } else {
        $null = Invoke-BridgeRun -Retry -Label 'replay' -Body $bodies.replay -Answer (Get-BridgeAnswer 'replay')
        Set-BridgeSnapshotResult -Work $bWork
        $null = Invoke-BridgeRun -Retry -Label 'proposals' -Body $bodies.proposals -Answer (Get-BridgeAnswer 'proposals')
        Move-BridgeWorkbook -Work $bWork -To 'boq_replay.xml'
        $null = Invoke-BridgeRun -Retry -Label 'sized' -Body $bodies.sized -Answer (Get-BridgeAnswer 'sized')
        $null = Invoke-BridgeRun -Retry -Label 'cancel' -Body $bodies.cancel -Answer (Get-BridgeAnswer 'cancel')
        Move-BridgeWorkbook -Work $bWork -To 'boq_after_cancel.xml'

        # serve: the pipe client starts first and waits for the session file.
        $env:HVACAI_BRIDGE_HOME = $bEnv.HVACAI_BRIDGE_HOME; $env:AITOOLS_CONFIG = $bEnv.AITOOLS_CONFIG
        $client = Start-Process -FilePath $python -ArgumentList @('-I', "`"$checker`"", 'client', "`"$bWork`"", '--timeout', '240', '--tools', '--cad', 'ZWCAD') `
            -RedirectStandardOutput (Join-Path $bWork 'client.stdout.txt') -RedirectStandardError (Join-Path $bWork 'client.stderr.txt') -PassThru -WindowStyle Hidden
        $null = $client.Handle
        $null = Invoke-BridgeRun -Label 'serve' -Body $bodies.serve -Answer (Get-BridgeAnswer 'serve')
        if (-not $client.WaitForExit(30000)) {
            Write-Host "[bridge] client did not finish: stopping my python pid $($client.Id)"
            Stop-Process -Id $client.Id -Force -ErrorAction SilentlyContinue
        }
        Get-Content -LiteralPath (Join-Path $bWork 'client.stderr.txt') -ErrorAction SilentlyContinue | Select-Object -Last 30 | ForEach-Object { Write-Host "[bridge] client: $_" }
        Move-BridgeWorkbook -Work $bWork -To 'boq_serve.xml'

        # servereview (phase C2): the room review through the real tool functions with NO test answer (a review stays open until
        # the client's test_review ends it); the same run as run 5 of run-replay.ps1.
        $reviewClient = Start-Process -FilePath $python -ArgumentList @('-I', "`"$checker`"", 'client', "`"$bWork`"", '--timeout', '240', '--review', '--cad', 'ZWCAD') `
            -RedirectStandardOutput (Join-Path $bWork 'review.client.stdout.txt') -RedirectStandardError (Join-Path $bWork 'review.client.stderr.txt') -PassThru -WindowStyle Hidden
        $null = $reviewClient.Handle
        $null = Invoke-BridgeRun -Label 'servereview' -Body $bodies.servereview -Answer (Get-BridgeAnswer 'servereview')
        if (-not $reviewClient.WaitForExit(30000)) {
            Write-Host "[bridge] review client did not finish: stopping my python pid $($reviewClient.Id)"
            Stop-Process -Id $reviewClient.Id -Force -ErrorAction SilentlyContinue
        }
        Get-Content -LiteralPath (Join-Path $bWork 'review.client.stderr.txt') -ErrorAction SilentlyContinue | Select-Object -Last 30 | ForEach-Object { Write-Host "[bridge] review client: $_" }

        # serveloadunits (phase D2): the loads and units review through the real tool functions with NO test answer; the same run as run 6
        # of run-replay.ps1 (its own room outline R9 on HVAC-ROOM).
        $luClient = Start-Process -FilePath $python -ArgumentList @('-I', "`"$checker`"", 'client', "`"$bWork`"", '--timeout', '240', '--loadunits', '--cad', 'ZWCAD') `
            -RedirectStandardOutput (Join-Path $bWork 'loadunits.client.stdout.txt') -RedirectStandardError (Join-Path $bWork 'loadunits.client.stderr.txt') -PassThru -WindowStyle Hidden
        $null = $luClient.Handle
        $null = Invoke-BridgeRun -Label 'serveloadunits' -Body $bodies.serveloadunits -Answer (Get-BridgeAnswer 'serveloadunits')
        if (-not $luClient.WaitForExit(30000)) {
            Write-Host "[bridge] loads and units client did not finish: stopping my python pid $($luClient.Id)"
            Stop-Process -Id $luClient.Id -Force -ErrorAction SilentlyContinue
        }
        Get-Content -LiteralPath (Join-Path $bWork 'loadunits.client.stderr.txt') -ErrorAction SilentlyContinue | Select-Object -Last 30 | ForEach-Object { Write-Host "[bridge] loads and units client: $_" }

        # live: the script starts the bridge and ENDS, so ZWCAD sits idle (nothing is running, CMDACTIVE 0) and the Idle / timer
        # dispatcher and "_.HVACAIRUN " (SendStringToExecute) work as for a user. HVACZWQUITWHEN quits ZWCAD when the pipe
        # client has ended (the OnPoll block writes the quit file); a bridge home per run keeps the sessions apart. The selection
        # comes last in the script (a command after it would clear the pickfirst set); a command tool uses it, so each variant
        # has its own run: units (the room: reads, test_confirm, propose_units) and boq (the CHWS line: export_boq).
        $liveSelect = @{ units = $script:SelectTest; boq = $script:SelectBoq; review = $script:SelectTest }
        foreach ($variant in $liveVariants) {
            $liveHome = Join-Path $bWork "home-live-$variant"
            $quitFile = Join-Path $bWork "live-$variant.quit"
            Remove-Item -LiteralPath $quitFile -ErrorAction SilentlyContinue
            $env:HVACAI_BRIDGE_HOME = $liveHome
            $liveClient = Start-Process -FilePath $python -ArgumentList @('-I', "`"$checker`"", 'live', "`"$bWork`"", '--timeout', '120', '--home', "`"$liveHome`"", '--cad', 'ZWCAD', '--variant', $variant) `
                -RedirectStandardOutput (Join-Path $bWork "live-$variant.stdout.txt") -RedirectStandardError (Join-Path $bWork "live-$variant.stderr.txt") -PassThru -WindowStyle Hidden
            $null = $liveClient.Handle
            $bEnv['HVACAI_BRIDGE_HOME'] = $liveHome
            $bEnv['HVACZW_QUITFILE'] = $quitFile
            $bEnv['HVACZW_QUITAFTER'] = '150'
            $liveBody = @('HVACAIBRIDGE', 'Start', 'HVACTESTRESTORE', 'HVACZWQUITWHEN', $liveSelect[$variant])
            $liveAnswer = if ($variant -eq 'review') { Get-BridgeAnswer 'servereview' } else { Get-BridgeAnswer 'serve' }
            $null = Invoke-BridgeRun -Label "live-$variant" -Body $liveBody -Answer $liveAnswer -Live -OnPoll {
                if ($liveClient.HasExited -and -not (Test-Path -LiteralPath $quitFile)) { Set-Content -Path $quitFile -Value 'client ended' }
            }
            if (-not $liveClient.WaitForExit(30000)) {
                Write-Host "[bridge] live client ($variant) did not finish: stopping my python pid $($liveClient.Id)"
                Stop-Process -Id $liveClient.Id -Force -ErrorAction SilentlyContinue
            }
            Get-Content -LiteralPath (Join-Path $bWork "live-$variant.stderr.txt") -ErrorAction SilentlyContinue | Select-Object -Last 30 | ForEach-Object { Write-Host "[bridge] live client ($variant): $_" }
            Move-BridgeWorkbook -Work $bWork -To "boq_live_$variant.xml"
        }
    }

    # HVACTESTSAFE sets OSMODE 0 in the user's profile; a killed instance leaves <work>\osmode.orig, which one more instance restores.
    if (Test-Path (Join-Path $bWork 'osmode.orig')) {
        Write-Host '[bridge] WARNING: OSMODE was not restored by a killed instance; restoring it from osmode.orig'
        $null = Invoke-ZwSuite -Name 'b_repair' -Netload @($dlls['smoke'], $dlls['scripted']) -Commands @('HVACTESTRESTORE') -Env $bEnv.Clone() -Log (Join-Path $bWork 'repair.zwlog') -NoSummary
    }
    foreach ($key in @($bEnv.Keys) + @('HVACAI_TEST_ANSWER')) { Remove-Item "Env:$key" -ErrorAction SilentlyContinue }

    Read-ScenarioLog $bLog | Where-Object { $_ -like 'FAIL*' -or $_ -like 'TESTMODE*' } | ForEach-Object { Write-Host "[bridge] $_" }
    $lines = @(& $python -I $checker check $bWork --cad ZWCAD --live ($liveVariants -join ',') --review --loadunits)
    $lines | Where-Object { $_ -like 'FAIL*' -or $_ -like 'SUMMARY*' } | ForEach-Object { Write-Host "[bridge] $_" }
    $summary = $lines | Where-Object { $_ -like 'SUMMARY*' } | Select-Object -Last 1
    $r = [pscustomobject]@{ Name = 'bridge'; Passed = 0; Failed = 0; Finished = ($bNotFinished.Count -eq 0 -and [bool]$summary); Fails = @(); Notes = @() }
    if ("$summary" -match 'passed=(\d+) failed=(\d+)') { $r.Passed = [int]$Matches[1]; $r.Failed = [int]$Matches[2] }
    if ($bNotFinished.Count -gt 0) { Write-Host "[bridge] did not finish: $($bNotFinished -join ', ')" }
    $results += $r
}

# ---------------------------------------------------------------- the palette suite (phase P0 of docs/SIZING_REVIEW_PLAN.md)
# The review window runtime checks (phase P0 spike, carried over to the real session in C1): HVACREVIEWTEST (add-in, test mode) builds a few draft rooms in the blank drawing the instance starts
# with, opens the REAL review window, and runs the runtime checks R1-R8 as a chain of steps advanced by a timer while ZWCAD is
# idle (the script ends right after arming it; HVACZWQUITWHEN quits ZWCAD when the test writes its quit file). Two instances:
# the PaletteSet (the plan's choice) and, as the fallback, the modeless form (HVACAI_REVIEW_HOST=form). The same steps run
# headless on AutoCAD 2023 in tests\ReviewSpike\run-acad-spike.ps1. What needs a person is listed in docs\MANUAL_TESTS.md.
if ($suites -contains 'palette') {
    foreach ($mode in @('palette', 'form')) {
        $pName = if ($mode -eq 'palette') { 'palette' } else { 'palette-form' }
        $pDir = Join-Path $work $pName
        New-Item -ItemType Directory -Force $pDir | Out-Null
        $pLog = Join-Path $pDir "$pName.log"
        $quitFile = Join-Path $pDir 'quit.txt'
        $pEnv = @{ HVACAI_TEST = '1'; HVACAI_REVIEW_HOST = $mode; HVACAI_REVIEW_LOG = $pLog; HVACAI_REVIEW_QUITFILE = $quitFile
                   HVACZW_QUITFILE = $quitFile; HVACZW_QUITAFTER = '150'; HVACAI_TEST_WORK = $pDir }
        $r = Invoke-ZwSuiteRetry -Name $pName -Netload @($dlls['addin'], $dlls['smoke']) -Commands @('HVACREVIEWTEST', 'HVACZWQUITWHEN') -NoFinish -Env $pEnv -Log $pLog
        $r.Name = $pName
        $results += $r
        foreach ($key in $pEnv.Keys) { Remove-Item "Env:$key" -ErrorAction SilentlyContinue }
    }
}

# ---------------------------------------------------------------- summary
Write-Output ''
Write-Output 'ZWCAD test summary'
$exitCode = 0
foreach ($r in $results) {
    $state = if (-not $r.Finished) { 'DID NOT FINISH' } elseif ($r.Failed -gt 0) { 'FAIL' } else { 'PASS' }
    Write-Output ('  {0,-9} {1,-14} passed={2} failed={3}' -f $r.Name, $state, $r.Passed, $r.Failed)
    if (-not $r.Finished) { $exitCode = 2 } elseif ($r.Failed -gt 0 -and $exitCode -eq 0) { $exitCode = 1 }
}
$totalPass = ($results | Measure-Object Passed -Sum).Sum
$totalFail = ($results | Measure-Object Failed -Sum).Sum
Write-Output "TOTAL passed=$totalPass failed=$totalFail   work folder: $work"
exit $exitCode
