# AGENTS.md

Instructions for coding agents (OpenAI Codex and others) working in this repository.

**Read `CLAUDE.md` first.** It is the authoritative project guide: product, layout, commands, architecture, rules. Detail:
`docs/COMMANDS.md` (every command), `docs/TESTING.md` (tests, ZWCAD facts, template API facts), `docs/SESSION_HANDOFF.md`
(history, user decisions, open work). The old long version of this file is `docs/COMMAND_SPECS.md` (detailed specs to 01/12;
`CLAUDE.md` wins where they differ).

To work on a drawing with the HVAC tools (not on the code), use the host folder made by `hosts\setup-ai-hosts.ps1`
(default `C:\Users\Admin\HVAC_AI_HOST`), not this repository.

Rules that apply before anything else:

- Present a plan and wait for the user's approval before a major change (a new command or feature, a new `.cs` file, a change to a
  command's control flow, a broad change). Plans must be feasible and tested on both AutoCAD 2023 and ZWCAD 2026.
- Never kill, attach to or close the user's `acad.exe`, `ZWCAD.exe` or `EXCEL.EXE`. Drawings in `CAD/` are read-only: work on
  copies. Run `accoreconsole` only with `/isolate`.
- Commit by explicit paths only, never push (the user pushes). Do not commit `out/`, `venv/` or test output.
- Reply to the user in Vietnamese.
