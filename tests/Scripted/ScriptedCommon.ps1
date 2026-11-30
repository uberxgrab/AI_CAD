# Shared by run-acad-scripted.ps1 and tests\Zw\run-zw-tests.ps1 (-Suite scripted).

# The scenario names: every tests\Scripted\scenarios\<name>.scr, or the comma-separated list asked for.
function Get-ScenarioNames {
    param([string]$ScenarioDir, [string]$Wanted)
    $all = @(Get-ChildItem -LiteralPath $ScenarioDir -Filter '*.scr' | ForEach-Object { $_.BaseName } | Sort-Object)
    if (-not $Wanted -or $Wanted -eq 'all') { return $all }
    $names = @($Wanted -split '[,;]' | ForEach-Object { $_.Trim() } | Where-Object { $_ })
    foreach ($n in $names) { if ($all -notcontains $n) { throw "unknown scenario '$n'; known: $($all -join ', ')" } }
    return $names
}

# The script body of one scenario: tests\Scripted\scenarios\<name>.scr. A <name>.<cad>.scr beside it replaces it for
# that CAD (only when a real prompt difference needs it). Blank lines are meaningful (Enter); lines that start with
# a semicolon are comments (AutoCAD and ZWCAD both skip them). %SCENARIOS% is replaced by the scenarios folder (the
# AI-bridge scenarios name their requests file tests\Scripted\scenarios\<name>.requests.jsonl with it).
function Get-ScenarioBody {
    param([string]$ScenarioDir, [string]$Name, [string]$Cad)
    $own = Join-Path $ScenarioDir "$Name.$Cad.scr"
    $path = if (Test-Path -LiteralPath $own) { $own } else { Join-Path $ScenarioDir "$Name.scr" }
    $full = (Resolve-Path -LiteralPath $ScenarioDir).Path
    return @(Get-Content -LiteralPath $path -Encoding ASCII | ForEach-Object { $_.Replace('%SCENARIOS%', $full) })
}

# The environment variables of one scenario: tests\Scripted\scenarios\<name>.env, KEY=VALUE per line (a line that starts with
# a semicolon is a comment; %SCENARIOS% is the scenarios folder). They are set in the CAD process of that scenario only
# (the review scenarios say there how the review window is answered: HVACAI_TEST_ANSWER, HVACAI_TEST_REVIEW; the quick Yes/No
# test of HVACROOMS says HVACAI_ROOMS_REVIEW=quick). Returns an ordered hashtable, empty when the scenario has no file.
function Get-ScenarioEnv {
    param([string]$ScenarioDir, [string]$Name)
    $result = [ordered]@{}
    $path = Join-Path $ScenarioDir "$Name.env"
    if (-not (Test-Path -LiteralPath $path)) { return $result }
    $full = (Resolve-Path -LiteralPath $ScenarioDir).Path
    foreach ($line in (Get-Content -LiteralPath $path -Encoding UTF8)) {
        $text = $line.Trim()
        if ($text.Length -eq 0 -or $text.StartsWith(';')) { continue }
        $at = $text.IndexOf('=')
        if ($at -le 0) { throw "bad line in ${path}: $line" }
        $result[$text.Substring(0, $at).Trim()] = $text.Substring($at + 1).Trim().Replace('%SCENARIOS%', $full)
    }
    return $result
}

# Reads the log lines of a run (UTF-8). Returns the lines.
function Read-ScenarioLog {
    param([string]$Log)
    if (-not (Test-Path -LiteralPath $Log)) { return @() }
    return @(Get-Content -LiteralPath $Log -Encoding UTF8)
}

# Runs tests\Scripted\compare.py (repo venv): each dump against its expectations, and the CADs against each other.
# Known failures (tests\Scripted\known-failures.json) are reported as KNOWN and do not fail the run unless -Strict.
# Returns the exit code, the SUMMARY line and every output line.
function Invoke-ScenarioCompare {
    param([string]$Repo, [string]$DumpDir, [string[]]$Scenarios, [string[]]$Cads, [string]$ReportPath, [switch]$Strict)
    $python = Join-Path $Repo 'venv\Scripts\python.exe'
    $script = Join-Path $Repo 'tests\Scripted\compare.py'
    $expected = Join-Path $Repo 'tests\Scripted\expected'
    $known = Join-Path $Repo 'tests\Scripted\known-failures.json'
    $cmdArgs = @('-I', $script, '--expected', $expected, '--dumps', $DumpDir, '--scenarios', ($Scenarios -join ','), '--cads', ($Cads -join ','), '--report', $ReportPath, '--known', $known)
    if ($Strict) { $cmdArgs += '--strict' }
    $lines = @(& $python @cmdArgs)
    $code = $LASTEXITCODE
    $lines | ForEach-Object { Write-Host $_ }
    $summary = $lines | Where-Object { "$_" -like 'SUMMARY*' } | Select-Object -Last 1
    return [pscustomobject]@{ ExitCode = $code; Summary = "$summary"; Lines = $lines }
}

# Builds the script lines of one scenario. $Pre is what runs before the body (info, trace, zoom), $Footer what
# ends the run (quit). A body line ";;DEFER" splits the body: the lines after it, then HVACTESTDUMP and the footer,
# go to $TailPath and run as typed input once the command before the marker has ended and the script has ended
# (see HVACTESTDEFER). HVACSTRETCH needs this: it queues native STRETCH with SendStringToExecute, and a CAD runs a
# queued string only after the script has ended, so the second point and everything after it must be queued behind
# that string. Without the marker the whole script runs in order and ends with the dump and the footer.
function New-ScenarioScript {
    param([string[]]$Pre, [string[]]$Body, [string[]]$Footer, [string]$TailPath)
    $at = [Array]::IndexOf($Body, ';;DEFER')
    if ($at -lt 0) {
        return [pscustomobject]@{ Lines = @($Pre + $Body + @('HVACTESTDUMP') + $Footer); Deferred = $false }
    }
    [string[]]$before = if ($at -gt 0) { @($Body[0..($at - 1)]) } else { @() }
    [string[]]$after = if ($at + 1 -lt $Body.Count) { @($Body[($at + 1)..($Body.Count - 1)]) } else { @() }
    Set-Content -Encoding ASCII -Path $TailPath -Value @($after + @('HVACTESTDUMP') + $Footer)
    return [pscustomobject]@{ Lines = @($Pre + @('HVACTESTDEFER', $TailPath) + $before); Deferred = $true }
}
# Test-mode settings of the commands that run Python as a separate python.exe (HVACROOMS, HVACLOAD): the repository's
# venv interpreter and script, because the add-in DLL runs from a copy in the work folder, where it cannot find the
# repository by walking up. Only those two files are written (HVACAI_TEST_SETTINGS), so no other command changes.
function New-ScenarioSettings {
    param([string]$Repo, [string]$Work)
    $dir = Join-Path $Work 'settings'
    New-Item -ItemType Directory -Force $dir | Out-Null
    $python = Join-Path $Repo 'venv\Scripts\python.exe'
    Set-Content -Encoding ASCII -Path (Join-Path $dir 'HVACROOMS.settings') -Value @("python=$python", "script=$(Join-Path $Repo 'arch_rooms.py')")
    Set-Content -Encoding ASCII -Path (Join-Path $dir 'HVACLOAD.settings') -Value @("python=$python", "script=$(Join-Path $Repo 'heat_load.py')")
    return $dir
}

# The AI-bridge scenarios whose tool has a Python step in the MCP server (tests\Scripted\scenarios\<name>.calls.json:
# bridge_rooms, bridge_loads): their script runs "HVACAIBRIDGE _Serve", and tests\Scripted\bridge_client.py calls the
# real MCP tool functions against it, beside the CAD run. The client gets the bridge home of the add-in in test mode
# (<work>\bridge-home) and an aitools config whose work folder is <work>\aiwork, so nothing reaches the user's
# %LOCALAPPDATA%. It writes <work>\<name>.responses.jsonl, which HVACTESTDUMP copies next to the dump. Returns the
# process, or $null when the scenario has no calls file.
function Start-ScenarioClient {
    param([string]$Repo, [string]$ScenarioDir, [string]$Name, [string]$Work, [int]$TimeoutSec = 120)
    $calls = Join-Path $ScenarioDir "$Name.calls.json"
    if (-not (Test-Path -LiteralPath $calls)) { return $null }
    $config = Join-Path $Work 'aitools_config.json'
    if (-not (Test-Path -LiteralPath $config)) {
        @{ work_dir = (Join-Path $Work 'aiwork'); drawing_dirs = @($Work); bridge_queue_timeout_s = 60; bridge_user_timeout_s = 120 } |
            ConvertTo-Json | Set-Content -Encoding ASCII -Path $config
    }
    $info = New-Object System.Diagnostics.ProcessStartInfo
    $info.FileName = Join-Path $Repo 'venv\Scripts\python.exe'
    $info.Arguments = "-I `"$(Join-Path $Repo 'tests\Scripted\bridge_client.py')`" `"$calls`" `"$(Join-Path $Work "$Name.responses.jsonl")`" $TimeoutSec"
    $info.UseShellExecute = $false
    $info.CreateNoWindow = $true
    $info.EnvironmentVariables['HVACAI_BRIDGE_HOME'] = Join-Path $Work 'bridge-home'
    $info.EnvironmentVariables['AITOOLS_CONFIG'] = $config
    return [System.Diagnostics.Process]::Start($info)
}

# Waits for a client of Start-ScenarioClient (it ends when its calls are done); stops only that process.
function Stop-ScenarioClient {
    param($Process)
    if ($null -eq $Process) { return }
    if (-not $Process.WaitForExit(30000)) {
        Write-Host "bridge client did not finish: stopping my python pid $($Process.Id)"
        Stop-Process -Id $Process.Id -Force -ErrorAction SilentlyContinue
    }
}
