<#
Sets up the host folder where Claude Code and / or OpenAI Codex use the hvac-cad MCP server (docs/AI_HOSTS_PLAN.md).
Idempotent: rerun after a repo move or a prompt change. Never touches .vscode/mcp.json or the repo's .mcp.json.
  -Target             host folder (default C:\Users\Admin\HVAC_AI_HOST, outside the repo)
  -Claude / -Codex    which host to set up (neither given = both)
  -WriteCodexConfig   also add / update only the [mcp_servers.hvac-cad] block in %USERPROFILE%\.codex\config.toml (backup first)
#>
param(
    [string]$Target = 'C:\Users\Admin\HVAC_AI_HOST',
    [switch]$Claude,
    [switch]$Codex,
    [switch]$WriteCodexConfig
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$py = Join-Path $repo 'venv\Scripts\python.exe'
if (-not (Test-Path $py)) { throw "venv not found: $py" }
if (-not $Claude -and -not $Codex) { $Claude = $true; $Codex = $true }
$a = @((Join-Path $PSScriptRoot 'setup_hosts.py'), '--target', $Target)
if ($Claude) { $a += '--claude' }
if ($Codex) { $a += '--codex' }
if ($WriteCodexConfig) { $a += '--write-codex-config' }
& $py @a
exit $LASTEXITCODE
