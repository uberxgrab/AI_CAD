# HVACSHEETRENAME: batch rename of sheet set sheets

Plan approved by the user 25/12/2026 (section 1). S0 findings in section 2, rules that differ from the plan in section 3, progress in
section 5.

## 1. Approved plan (25/12)

- `HVACSHEETRENAME` uses the sheet sets open in the CAD's Sheet Set Manager (`GetDatabaseEnumerator`): one is used, several are offered
  in the dialog, none gives a clear message. There is NO API for the sheets selected in the SSM palette.
- Dialog (WinForms): the sheets with their subsets in SSM order, columns Number | Sheet Title | Layout name | DWG file | New value | Status;
  rows selected by click / Shift / Ctrl.
- Field: exactly one of Sheet Title / Layout name / Number.
- Modes: (a) New value pattern: text with a `{n}` counter (start, step, digits; `{n:2}` sets the digits for that place), placeholders
  `{title}` `{number}` `{layout}` for the old values, in the order of the selected rows; (b) Find / Replace in the chosen field (plain
  text, every occurrence, match case on or off).
- The New value column updates live. Invalid rows are red, not applied, with the reason in Status: empty, unchanged, layout name invalid
  (the CAD's symbol name rules, "Model", length) or a duplicate layout name in the same DWG (layouts not in the selection count);
  a duplicate number in the set is a warning only (the SSM allows it).
- Apply: back up the `.dst` first (`<name>.dst.<yyyyMMdd-HHmmss>.bak` beside it). Title / Number in one `LockDb` / `UnlockDb(commit)`
  with `GetLockStatus` checked, in try/finally. Layout name per DWG: a DWG open in the CAD is renamed in that document under its
  document lock and NOT saved (the user saves it); a closed DWG is read into a side database, renamed, saved in its own version;
  read-only / locked by another user / missing: that sheet is skipped and reported; the layout reference in the `.dst` is changed only
  after the DWG rename succeeded. Final report: changed / skipped with reasons. Not undoable with U: the dialog says so.
- Out of scope: renaming DWG files.

## 2. S0 findings (25/12, scratch sheet set built by the spike, never `CAD\` or the user's sheet sets)

The spike is `tests/SheetRenameAcad/Spike.cs` (commands `SSSPIKEBUILD`, `SSSPIKEDUMP`, `SSSPIKERENAME`, `SSSPIKENAMES`,
`SSSPIKEPROBE`; folder from `SSSPIKE_DIR`), built for ZWCAD by `tests/Zw/ZwSheetRenameTests`.

### AutoCAD 2023

- **The COM server works in accoreconsole.** `AcSmComponents.AcSmSheetSetMgr.24` (registered, `AcSmComponents.dll`, apartment) is
  created from the ProgID inside accoreconsole: `CreateDatabase`, `LockDb` / `UnlockDb`, `GetSheetSet`, `CreateSubset`, `ImportSheet`
  of a new `AcSmComponents.AcSmAcDbLayoutReference.24` (`InitNew(db)`, `SetFileName`, `SetName`, `SetAcDbHandle`), `InsertComponent`,
  `OpenDatabase`, `GetDatabaseEnumerator`, `GetSheetEnumerator` (subsets recurse), `FindObject(handle)`, `SetTitle`, `SetNumber`,
  `GetLayout().SetName`, `UpdateInMemoryDwgHints` (no error) and `Close`; a reopened `.dst` shows every change.
- **The interfaces are IUnknown only** (no IDispatch: PowerShell and `dynamic` see no methods), so late binding does not work. The add-in
  declares the interfaces itself (`cad_addin/src/SheetSetCom.cs`, vtable order flattened from IUnknown, only the used prefix) instead of
  referencing `AcSmComponents.Interop.dll`; `AcSmComponents.dll` has no embedded type library, the slot order comes from the interop.
- `FindOpenDatabase` of a sheet set that is not open fails with `E_FAIL` (not null): `SmFactory.FindOpen` turns that into null.
- `InsertComponent(x, null)` inserts at the START of the parent.
- The sheet's `GetName` is made by the server from number and title ("01 Title A1"; after `SetNumber("M-01")` + `SetTitle` it is
  "M-01 New Title A1"): the command only calls `SetTitle` / `SetNumber`.
- Object ids are `g<GUID>` strings (`GetObjectId().GetHandle()`), kept across locks and found again with `FindObject`.
- **Layout rename.** `LayoutManager.Current.RenameLayout` with the database made the working database: works in the open document
  (under `LockDocument`; the layout keeps its handle) and in a side database read with `OpenForReadAndWriteNoShare` + `CloseInput(true)`
  and saved with `SaveAs(path, OriginalFileVersion)` (AC1032 kept). The layout reference keeps file and handle; only its name changes.
- **Name rules** (`SymbolUtilityServices.ValidateSymbolName(name, false)` and `RenameLayout`): refused are empty, a leading or trailing
  space, a tab, and any of `< > / \ " : ; ? * | , =` and the backquote; accepted `' . - _ # ~`, inner spaces and Vietnamese letters.
  `ValidateSymbolName` accepts 256 characters but `RenameLayout` refuses them (`eRenameInvalidLayoutName`): at most 255. "Model" passes
  `ValidateSymbolName` but `RenameLayout` refuses it (`eRenameLayoutAlreadyExists`). A change of case only ("lower" -> "LOWER") works.
- Not checked (needs a full `acad.exe` with a screen): whether the SSM palette shows a change at once. Starting an own `acad.exe` loads
  the user's profile and its plug-ins (docs/TESTING.md), so this is a manual test.

### ZWCAD 2026: not supported

- `ZwDST.dll` holds the type library (`IZcSm*`, the same slots as AutoCAD except two extra subset slots
  `Get/SetOverrideSheetPublish` before `GetSheetEnumerator`), but no class of it can be created: the ProgID
  `ZcSmComponents.ZcSmSheetSetMgr.24` and the CLSIDs are not registered (`REGDB_E_CLASSNOTREG`), the DLL's own `DllGetClassObject`
  answers `CLASS_E_CLASSNOTAVAILABLE` for every class except `CZcadPersist`, also after `SHEETSET` loaded `ZwSheetSet.zrx`, and the
  ActiveX `GetInterfaceObject("ZcSmComponents.ZcSmSheetSetMgr.24")` answers "Class not registered". The palette module uses the native
  C++ `ZcSmSheetSetMgr` (`zcadGetSheetSetMgr`), which has no managed or COM door. The ZWCAD build therefore compiles the command and
  it says that ZWCAD 2026 is not supported; registering `ZwDST.dll` would not help (its class factory refuses the class) and is not done.
- Same as AutoCAD: `RenameLayout` on a side database, the refused characters, 255 characters, "Model". Different: ZWCAD accepts a
  trailing space (`ValidateSymbolName` and `RenameLayout`); the core refuses it on both CADs (one rule set).

## 3. Rules that differ from the plan or that the plan left open

- ZWCAD: not supported (section 2).
- No sheet set open: the command asks on the command line to open a `.dst` file (file prompt; a script can type the path); a sheet set
  the command opened itself is closed again at the end.
- The counter follows the order of the selected rows in the SSM tree (not the click order).
- Layout names: a leading or trailing space, empty, the refused characters, more than 255 characters and "Model" (any case) are invalid
  on both CADs. Duplicates in one DWG compare without case (the layout dictionary ignores case).
- Two selected layouts of one DWG that swap names are renamed through temporary names.
- Every sheet is selected when the dialog opens (Ctrl + click / Shift + click to narrow it); subset rows cannot be selected.
- The `.dst` is locked (`LockDb`) BEFORE the first DWG is touched and unlocked with commit at the end: a sheet set locked by someone
  else changes nothing. The layout references are still changed only after their DWG was renamed and (closed DWG) saved.
- Layout renames go per DWG, all or nothing: a step that fails undoes the steps done in that DWG; a closed DWG is then not saved.
- The layout rename in a drawing open in the CAD is made with undo recording off (`Database.DisableUndoRecording`), so a `U` after the
  command does not rename it back in the drawing only (which would break the link to the `.dst`). Checked headless with `_.UNDO 2`.
- DWG files are not backed up (only the `.dst`); a closed DWG is saved in its own version.
- Four new source files instead of two or three: `SheetRenameCore.cs`, `SheetSetCom.cs`, `HvacSheetRename.cs`, `SheetRenameForm.cs`.
- Test mode: `HVACAI_TEST_SHEETS` (comma list of current sheet numbers) chooses the selected rows.

## 4. Steps

- S0 spike on both CADs (section 2).
- S1 code: AutoCAD-free core, CAD side (COM, DWG layout rename), dialog, command.
- S2 tests: core tests, headless accoreconsole test on copies of a scratch sheet set, builds of both add-ins; docs.

## 5. Progress

- 25/12 S0 done: AutoCAD works headless, ZWCAD 2026 has no usable sheet set server (section 2).
- 25/12 S1 done: `cad_addin/src/SheetRenameCore.cs` (core), `SheetSetCom.cs` (COM), `HvacSheetRename.cs` (command, reading, apply,
  DWG layout rename), `SheetRenameForm.cs` (dialog). Both add-ins build with 0 errors and 0 warnings (the ZWCAD one into a temporary
  folder: `bin\Zw` is held by the user's running ZWCAD).
- 25/12 S2 done: `tests/DuctCoreTests/SheetRenameTests.cs` 107 checks x 3 cultures (DuctCoreTests 8376 / 8376 pass);
  `tests/SheetRenameAcad/run-tests.ps1` 7 scenarios, 62 / 62 checks on AutoCAD 2023 accoreconsole; on ZWCAD 2026 (own instance)
  `HVACSHEETRENAME` reports "not supported". Left: manual T153-T155 (the dialog with a real mouse, the SSM palette refresh, several
  open drawings, a sheet set locked on another machine).
