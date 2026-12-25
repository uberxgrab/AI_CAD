# Runs the headless HVACSHEETRENAME tests in AutoCAD's core console (docs/SHEET_RENAME_PLAN.md).
#
#   powershell -File tests\SheetRenameAcad\run-tests.ps1 [-Scenario name,name] [-AcadDir "C:\Program Files\Autodesk\AutoCAD 2023"] [-TimeoutSec 120] [-NoBuild]
#
# Each scenario gets its own folder under %TEMP%\HvacAcadTests\sheetrename\<stamp>\: one accoreconsole builds a sample sheet set there
# (SRTESTBUILD: three DWGs and Set.dst made through the Sheet Set Manager COM server, never a drawing of CAD\ or a sheet set of the user),
# one runs HVACSHEETRENAME of the production add-in in test mode (HVACAI_TEST=1: the dialog is accepted with the scenario's settings,
# HVACAI_TEST_SHEETS selects the rows) and checks what it can see in that process (SRTESTAFTER), and one reopens everything from disk
# and checks it (SRTESTCHECK).
# - accoreconsole runs with /isolate and its own profile folder; SECURELOAD is 0 only around NETLOAD.
# - Only the accoreconsole processes this script starts are ever stopped. acad.exe is never touched.
# - Exit code 0 means every check passed.
param(
    [string]$Scenario = 'all',
    [string]$AcadDir = 'C:\Program Files\Autodesk\AutoCAD 2023',
    [int]$TimeoutSec = 120,
    [switch]$NoBuild
)

$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$acc = Join-Path $AcadDir 'accoreconsole.exe'
if (-not (Test-Path -LiteralPath $acc)) { Write-Error "accoreconsole.exe not found in $AcadDir"; exit 2 }
$stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
$work = Join-Path $env:TEMP "HvacAcadTests\sheetrename\$stamp"
$iso = Join-Path $env:TEMP 'HvacAcadTests\iso-sheetrename'
New-Item -ItemType Directory -Force $work, $iso | Out-Null

if (-not $NoBuild) {
    $out = & dotnet build (Join-Path $repo 'tests\SheetRenameAcad\SheetRenameAcad.csproj') -c Debug -p:Platform=x64 "-p:AcadDir=$AcadDir" 2>&1
    if ($LASTEXITCODE -ne 0) { $out | Select-Object -Last 10; Write-Error 'build of the tests failed'; exit 2 }
    $out = & dotnet build (Join-Path $repo 'cad_addin\HvacAiCadAddin.csproj') -c Debug -p:Platform=x64 "-p:AcadDir=$AcadDir" "-p:OutDir=$env:TEMP\SheetRenameAcad\addin\" 2>&1
    if ($LASTEXITCODE -ne 0) { $out | Select-Object -Last 10; Write-Error 'build of the add-in failed'; exit 2 }
}

$dllDir = Join-Path $work 'dll'
New-Item -ItemType Directory -Force $dllDir | Out-Null
Copy-Item (Join-Path $env:TEMP 'SheetRenameAcad\bin\x64\Debug\net48\SheetRenameAcad.dll') $dllDir -Force
Copy-Item (Join-Path $env:TEMP 'SheetRenameAcad\addin\HvacAiCadAddin.dll') $dllDir -Force
$testDll = Join-Path $dllDir 'SheetRenameAcad.dll'
$addinDll = Join-Path $dllDir 'HvacAiCadAddin.dll'

# Scenarios. Settings = the lines of HVACSHEETRENAME.settings; Expect = SRTESTCHECK lines; After = SRTESTAFTER lines.
$scenarios = [ordered]@{
    title_pattern = @{
        Note = 'no sheet set open: the command asks for the .dst on the command line, renames every title, closes the set again'
        Settings = @('field=Title', 'mode=Pattern', 'pattern=Plan {n} - {title}', 'digits=1')
        After = @('open 0')
        Expect = @('sheet 1 title=Plan 1 - Ground floor|number=01', 'sheet 2 title=Plan 2 - First floor', 'sheet 3 title=Plan 3 - Chiller plant',
            'sheet 4 title=Plan 4 - Roof plant|number=04', 'order 01,02,03,04', 'backups 1', 'dwg A.dwg L-A1,L-A2,Spare')
    }
    number_selected_open = @{
        Note = 'the set is already open (as by the palette): only the selected sheets 03 and 04 are renumbered; the set stays open'
        Open = $true; Sheets = '03,04'
        Settings = @('field=Number', 'mode=Pattern', 'pattern=M-{n}', 'start=1', 'step=1', 'digits=2')
        After = @('open 1')
        Expect = @('order 01,02,M-01,M-02', 'sheet 3 title=Chiller plant', 'backups 1')
    }
    number_duplicate_warning = @{
        Note = 'a number already used by another sheet is only a warning: it is applied'
        Open = $true; Sheets = '02'
        Settings = @('field=Number', 'mode=Pattern', 'pattern=01')
        After = @('open 1')
        Expect = @('order 01,01,03,04', 'backups 1')
    }
    layout_open_and_closed = @{
        Note = 'A.dwg is the open drawing (renamed in memory, not saved, U does not undo it), B.dwg closed (saved), C.dwg read-only (skipped)'
        Drawing = 'A.dwg'; ReadOnly = 'C.dwg'; Undo = $true
        Settings = @('field=Layout', 'mode=Replace', 'find=L-', 'replace=M-')
        After = @('open 0', 'doc M-A1,M-A2,Spare')
        Expect = @('sheet 1 layout=M-A1', 'sheet 2 layout=M-A2', 'sheet 3 layout=M-B1', 'sheet 4 layout=L-C1',
            'dwg A.dwg L-A1,L-A2,Spare', 'dwg B.dwg M-B1', 'dwg C.dwg L-C1', 'links B.dwg,C.dwg', 'backups 1')
    }
    layout_swap = @{
        Note = 'L-A1 and L-A2 of A.dwg swap names (through temporary names), B.dwg L-B1 -> L-A0; C.dwg not selected'
        Sheets = '01,02,03'
        Settings = @('field=Layout', 'mode=Pattern', 'pattern=L-A{n:0}', 'start=2', 'step=-1')
        After = @('open 0')
        Expect = @('sheet 1 layout=L-A2', 'sheet 2 layout=L-A1', 'sheet 3 layout=L-A0', 'sheet 4 layout=L-C1',
            'dwg A.dwg L-A1,L-A2,Spare', 'dwg B.dwg L-A0', 'links A.dwg,B.dwg,C.dwg', 'backups 1')
    }
    layout_locked = @{
        Note = 'B.dwg is held open with no sharing by the runner (as by another user): its sheet is skipped, A.dwg and C.dwg are renamed'
        Lock = 'B.dwg'
        Settings = @('field=Layout', 'mode=Replace', 'find=L-', 'replace=M-')
        After = @('open 0')
        Expect = @('sheet 1 layout=M-A1', 'sheet 2 layout=M-A2', 'sheet 3 layout=L-B1', 'sheet 4 layout=M-C1',
            'dwg A.dwg M-A1,M-A2,Spare', 'dwg B.dwg L-B1', 'dwg C.dwg M-C1', 'links A.dwg,B.dwg,C.dwg', 'backups 1')
    }
    layout_duplicate = @{
        Note = 'a layout name A.dwg already has (Spare): the only row is not applied, Apply stays disabled, nothing changes'
        Sheets = '01'
        Settings = @('field=Layout', 'mode=Pattern', 'pattern=spare')
        After = @('open 0')
        Expect = @('sheet 1 layout=L-A1', 'dwg A.dwg L-A1,L-A2,Spare', 'links A.dwg', 'backups 0')
    }
}
$names = if ($Scenario -eq 'all') { @($scenarios.Keys) } else { @($Scenario -split ',' | ForEach-Object { $_.Trim() }) }

function Invoke-Acc {
    param([string]$Dir, [string]$Name, [string[]]$Commands, [string]$Drawing = '')
    $scr = Join-Path $Dir "$Name.scr"
    $lines = @('SECURELOAD', '0', '_.NETLOAD', "`"$testDll`"") + $Commands + @('SECURELOAD', '1', '_.QUIT', '_Y')
    Set-Content -Encoding ASCII -Path $scr -Value $lines
    $argList = "/isolate hvacsheetrename `"$iso`" "
    if ($Drawing) { $argList += "/i `"$Drawing`" " }
    $argList += "/s `"$scr`" /l en-US"
    $p = Start-Process -FilePath $acc -ArgumentList $argList -RedirectStandardOutput (Join-Path $Dir "$Name.stdout") -PassThru -NoNewWindow
    $null = $p.Handle
    if (-not $p.WaitForExit($TimeoutSec * 1000)) {
        Write-Output "  TIMEOUT: stopping my accoreconsole pid $($p.Id)"
        Stop-Process -Id $p.Id -Force
    }
}

$totalPassed = 0; $totalFailed = 0; $broken = @()
foreach ($name in $names) {
    if (-not $scenarios.Contains($name)) { Write-Output "unknown scenario $name"; $broken += $name; continue }
    $s = $scenarios[$name]
    $dir = Join-Path $work $name
    $settingsDir = Join-Path $dir 'settings'
    New-Item -ItemType Directory -Force $dir, $settingsDir | Out-Null
    $log = Join-Path $dir 'check.log'
    Set-Content -Encoding UTF8 (Join-Path $settingsDir 'HVACSHEETRENAME.settings') $s.Settings
    Set-Content -Encoding UTF8 (Join-Path $dir 'after.txt') $s.After
    Set-Content -Encoding UTF8 (Join-Path $dir 'expect.txt') $s.Expect
    $env:HVACSR_DIR = $dir
    $env:HVACSR_LOG = $log
    $env:HVACSR_READONLY = $s.ReadOnly
    $env:HVACSR_AFTER = Join-Path $dir 'after.txt'
    $env:HVACSR_EXPECT = Join-Path $dir 'expect.txt'
    $env:HVACAI_TEST = $null; $env:HVACAI_TEST_SETTINGS = $null; $env:HVACAI_TEST_LOG = $null; $env:HVACAI_TEST_SHEETS = $null
    Write-Output "[$name] $($s.Note)"

    Invoke-Acc -Dir $dir -Name 'build' -Commands @('SRTESTBUILD', 'SRTESTSUMMARY')

    $env:HVACAI_TEST = '1'
    $env:HVACAI_TEST_SETTINGS = $settingsDir
    $env:HVACAI_TEST_LOG = Join-Path $dir 'testmode.log'
    $env:HVACAI_TEST_SHEETS = $s.Sheets
    $cmds = @('_.NETLOAD', "`"$addinDll`"")
    if ($s.Open) { $cmds += 'SRTESTOPEN' }
    $cmds += 'HVACSHEETRENAME'
    if (-not $s.Open) { $cmds += (Join-Path $dir 'Set.dst') }
    $cmds += 'SRTESTAFTER'
    if ($s.Undo) { $cmds += @('_.UNDO', '2', 'SRTESTAFTER') }
    $cmds += 'SRTESTSUMMARY'
    $drawing = if ($s.Drawing) { Join-Path $dir $s.Drawing } else { '' }
    $held = $null
    if ($s.Lock) { $held = [IO.File]::Open((Join-Path $dir $s.Lock), 'Open', 'ReadWrite', 'None') }
    try { Invoke-Acc -Dir $dir -Name 'rename' -Commands $cmds -Drawing $drawing }
    finally { if ($held) { $held.Dispose() } }
    $env:HVACAI_TEST = $null; $env:HVACAI_TEST_SETTINGS = $null; $env:HVACAI_TEST_LOG = $null; $env:HVACAI_TEST_SHEETS = $null

    Invoke-Acc -Dir $dir -Name 'check' -Commands @('SRTESTCHECK', 'SRTESTSUMMARY')

    $testLog = Join-Path $dir 'testmode.log'
    if (Test-Path $testLog) { Get-Content $testLog -Encoding UTF8 | Where-Object { $_ -match 'sheetrename|dialog' } | ForEach-Object { Write-Output "  $_" } }
    if (-not (Test-Path $log)) { Write-Output "  no log written"; $broken += $name; continue }
    $text = @(Get-Content $log -Encoding UTF8)
    $text | Where-Object { $_ -like 'FAIL*' } | ForEach-Object { Write-Output "  $_" }
    $summaries = @($text | Where-Object { $_ -like 'SUMMARY*' })
    if ($summaries.Count -lt 3) { Write-Output "  only $($summaries.Count) of 3 processes finished (see $dir)"; $broken += $name }
    $last = $summaries | Select-Object -Last 1
    $p = @($text | Where-Object { $_ -like 'PASS*' }).Count
    $f = @($text | Where-Object { $_ -like 'FAIL*' }).Count
    $totalPassed += $p; $totalFailed += $f
    Write-Output "  passed=$p failed=$f   ($dir)"
}

Write-Output ''
Write-Output "SUMMARY scenarios=$($names.Count) passed=$totalPassed failed=$totalFailed broken=$($broken.Count) $($broken -join ',')"
Write-Output "work: $work"
if ($broken.Count -gt 0) { exit 2 }
if ($totalFailed -gt 0) { exit 1 }
exit 0
