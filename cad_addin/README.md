# HVAC AI CAD add-in

A managed C# add-in (not ObjectARX/C++) that runs inside AutoCAD 2021–2024 and ZWCAD 2026
Professional. It targets .NET Framework 4.8, x64, C# 7.3. AutoCAD 2025 and later use .NET 8
and cannot load it.

The command list, what each command does, and its test status are in the "AutoCAD commands"
table of the repository's `CLAUDE.md` (full text: `docs/COMMANDS.md`), which is authoritative. This file only covers building
and loading.

## Layout

- `src/`: every AutoCAD API call and all CAD UI. Reusable HVAC analysis stays in the Python
  modules at the repository root; commands that need it (for example `HVACROOMS`,
  `HVACLOAD`, `HVACNORM`) start `python.exe` as a separate process and exchange JSON files.
  No Python or AI code runs inside the CAD process.
- `HvacAiCadAddin.csproj` + `AcadDir.props`: the AutoCAD build. Without `-p:AcadDir=...` it
  references the first installed of AutoCAD 2023, 2021, 2024 (they share API R24).
- `HvacAiCadAddin.Zw.csproj` + `ZwDir.props` + `ZwMap.targets`: the ZWCAD 2026 build of the
  same `src/`, with the namespaces swapped at build time (`D:\ZWCAD` by default,
  `-p:ZwDir=...` for another install).
- `start.scr`, `start_zw.scr`: `NETLOAD` scripts for the debugger start action.
- `register-zwcad.ps1`: autoload key for ZWCAD (current user only); `-Unregister` removes it.
- `python_bridge.py`: read-only discovery helper behind `main.py --cad-status` (which add-in
  DLLs exist, their modified times, and the AutoCAD installs). It never loads or starts a CAD.

Autodesk and ZWCAD references are `Private=False`, so their DLLs are never copied to the
output folder.

## Build

From the repository root:

```powershell
dotnet build cad_addin\HvacAiCadAddin.csproj -p:Configuration=Debug -p:Platform=x64
dotnet build cad_addin\HvacAiCadAddin.csproj -p:Configuration=Debug -p:Platform=x64 "-p:AcadDir=C:\Program Files\Autodesk\AutoCAD 2024"
dotnet build cad_addin\HvacAiCadAddin.Zw.csproj -p:Configuration=Debug -p:Platform=x64
```

Output folders:

| Build | DLL |
| --- | --- |
| AutoCAD, `-p:Platform=x64` | `bin\x64\Debug\net48\HvacAiCadAddin.dll` (the one `start.scr` loads) |
| AutoCAD, no platform | `bin\Debug\net48\HvacAiCadAddin.dll` (not used; build with `-p:Platform=x64`) |
| ZWCAD | `bin\Zw\Debug\net48\HvacAiCadAddin.dll` (the one `start_zw.scr` loads) |

## Load

1. In AutoCAD or ZWCAD run `NETLOAD` and pick the DLL of the build you just made. The two
   AutoCAD folders above are easy to mix up; `venv\Scripts\python.exe main.py --cad-status`
   shows which DLLs exist and when each was built.
2. Run a command, for example `HVACQTO` or `HVACDUCT`.

A CAD keeps a loaded assembly until it exits, so restart it before loading a rebuilt DLL.
With the ZWCAD autoload key set, a running ZWCAD locks `bin\Zw\...\HvacAiCadAddin.dll` and
the Zw build fails until ZWCAD exits.

`start.scr` and `start_zw.scr` hard-code the `NETLOAD` path under `C:\Users\Admin\AI_CAD`
(the repo folder, user decision 2026-11-29); edit them if the clone lives elsewhere. The
csproj files' `StartArguments` find the script through `$(MSBuildThisFileDirectory)`.

## Tests

The AutoCAD-free cores, the headless `accoreconsole` writer tests, the ZWCAD suites and the
scripted command tests are listed under "Commands" in `CLAUDE.md`. Dialogs, jigs and previews
with a real mouse are not covered and must be tried by hand.
