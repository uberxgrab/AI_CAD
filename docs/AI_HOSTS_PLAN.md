# AI hosts plan: Claude Code and OpenAI Codex for the hvac-cad MCP server

Approved 03/12/2026 (host folder `C:\Users\Admin\HVAC_AI_HOST`; the script writes the Codex config with a backup). Starts after U6
of docs/UNIT_FAMILIES_PLAN.md.

## 1. Why

The user finds VS Code + Copilot weak (03/12) and wants Claude Code and a ChatGPT host. ChatGPT: the user chose OpenAI Codex
(VS Code extension / CLI, ChatGPT login), which runs the local stdio server like Claude Code; the ChatGPT web/desktop connector
(remote HTTPS endpoint + tunnel) is not in this plan. The user will try Codex with a free ChatGPT account; whether Free includes
Codex in the IDE / CLI is unclear (03/12 search found only third-party sources), so the plan must not depend on it.

## 2. Design

- **A separate host folder, outside the repo** (default `C:\Users\Admin\HVAC_AI_HOST`, chosen by a parameter). Running a host inside
  the repo loads the developer instructions (`CLAUDE.md`, `AGENTS.md`, ~30 KB) on every request; the host folder carries only a short
  Vietnamese assistant brief, so each session costs less and the host does not try to edit the code.
- **One source for the brief:** the `hvac_assistant` prompt and the server instructions already in `mcp_server.py`. A setup script
  writes them into the host folder as `CLAUDE.md` (Claude Code) and `AGENTS.md` (Codex); no second hand-kept copy.
- **Claude Code files:** `.mcp.json` (server `hvac-cad` = the repo's `venv\Scripts\python.exe mcp_server.py`, absolute paths, same as the
  repo's `.mcp.json`), `.claude/settings.json` allowing the read-only tools without a prompt (`cad_sessions`, `cad_drawing_info`,
  `cad_selection`, `cad_tagged`, `cad_result`, `get_privacy_mode`, `list_drawings`, `drawing_overview`, `layer_profile`,
  `render_region`, `find_rooms`, `cooling_load`, `get_unit_profiles`); every tool that changes the drawing or a file still asks, and
  CAD still shows its own preview + Yes/No. A `/hvac` command that starts the guided flow.
- **Codex files:** `AGENTS.md` in the host folder; the server entry `[mcp_servers.hvac-cad]` (command, args, env, a longer tool timeout for
  the CAD tools that wait for the user) in the Codex config. The script prints the block and, only with `-WriteCodexConfig`, adds it
  to `%USERPROFILE%\.codex\config.toml` with a backup (project-level config if the installed Codex supports it; checked at build time).
- **Script:** `hosts\setup-ai-hosts.ps1 [-Target <folder>] [-Claude] [-Codex] [-WriteCodexConfig]`; idempotent (rerun after a repo move
  or a prompt change). Templates live in `hosts/` in the repo.
- **Not changed:** `.vscode/mcp.json` (user decision 30/11), the server, the tools, the bridge.

## 3. Steps

| Step | Content | Checks |
| --- | --- | --- |
| H1 | `hosts/` templates + setup script, Claude Code part | Python unittest: generated JSON valid, paths exist, brief = server prompt; `claude mcp list` in the host folder shows hvac-cad connected (if the CLI is on PATH) |
| H2 | Codex part | unittest: TOML block parses; `codex mcp list` if Codex is installed |
| H3 | Vietnamese section in `docs/AI_BRIDGE_GUIDE.md` (install, login, first use, limits of a free account); manual tests T74-T75 | — |

## 4. Questions

1. Host folder `C:\Users\Admin\HVAC_AI_HOST` all right, or another place (on machine `PC` the same path)?
2. May the script write `%USERPROFILE%\.codex\config.toml` (with a backup) when you pass `-WriteCodexConfig`, or only print the block?

## 5. Progress

- 03/12: draft written. Q1 answered: host folder `C:\Users\Admin\HVAC_AI_HOST` (same path on `PC`). Q2 answered:
  way 1 (the script writes `%USERPROFILE%\.codex\config.toml` with `-WriteCodexConfig`, backup first). Added after the user's questions: the host folder denies file edits and shell commands (Claude Code `permissions.deny`
  for Edit / Write / Bash; Codex read-only sandbox), so the host can only use the hvac-cad tools.
