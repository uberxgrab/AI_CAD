# `HVACCOPYTOLAYOUTS` plan (copy the paper space objects of one layout to other layouts)

User request and approval 25/12 (variant A, with the user's rule in item 2). Progress in section 5.

## 1. Behaviour (approved)

1. Dialog (WinForms, English like the other commands): the drawing's paper space layouts in tab order (Model never listed); ONE source
   (default: the current layout when it is a paper space layout, else the first one); ticked targets (default: every other paper space
   layout). "Only the selected objects": available when the pickfirst selection made before the command lies on the source and the source is
   the current layout (default ticked then); otherwise everything of the source's paper space is copied.
2. USER RULE: on each target FIRST erase all objects except viewports, then copy. No Viewport entity is ever erased or copied (the
   layout's own paper space viewport included). Objects on locked layers are erased too (`forceOpenOnLockedLayer`, the layers stay locked),
   and on frozen / off layers.
3. The dialog shows per target how many objects will be erased and copied (and what is kept); OK asks for confirmation (Yes/No box).
4. Copy: `Database.DeepCloneObjects` into each target layout's block table record: same coordinates, layers, blocks, attribute values of
   the source; the copies in the source's draw order (`SortentsTable` when the source has one).
5. One transaction inside one command: a single U undoes the erase and the copies of every layout. Command body in try/catch; a failed
   copy leaves the transaction uncommitted (nothing changes). Command line: erased / copied per layout, kept viewports, skipped objects with
   the reason.
6. Test mode: `HVACAI_TEST_LAYOUTS` = `source=P1;targets=P2|P3;selected=no` (every part optional) chooses without the dialog; without it
   the dialog is accepted with its defaults (`DialogHost`) and asks no confirmation.

## 2. Files

- `cad_addin/src/CopyLayoutsCore.cs` (AutoCAD-free): listed layouts and defaults, what is copied / erased from `PaperItem` descriptors
  (handle, object / viewport / clip boundary, locked layer), validation, the test choice, the confirmation and the summary.
- `cad_addin/src/HvacCopyToLayouts.cs`: the command, `CopyLayoutsOperation.Scan` (layouts, draw order, clip boundaries, locked layers) and
  `Apply` (erase, clone, draw order, group links).
- `cad_addin/src/CopyLayoutsForm.cs`: the dialog.
- Tests: `tests/DuctCoreTests/CopyLayoutsTests.cs`; `tests/Scripted/ScriptedTests/LayoutScenarios.cs` and the scenarios `copylayouts*`.

## 3. Findings (AutoCAD 2023 accoreconsole, 25/12)

- Clip boundaries: the boundary of a clipped viewport is an ordinary entity linked by `Viewport.NonRectClipEntityId`. It is never copied
  (it would be a stray outline) and, on a target, never erased: erasing it erases its viewport too (checked: `entdel` of the circle in
  P3 took the viewport with it). Both are counted as "kept" / "skipped" in the dialog and the summary.
- Locked layers: erasing with `forceOpenOnLockedLayer` works; `DeepCloneObjects` copies objects of locked, frozen and off layers without
  any special step; the layer flags stay as they were.
- Draw order: the copies are put in the source's order with `DrawOrderTable.SetRelativeDrawOrder`; they sit above what the target keeps
  (its viewports and clip boundaries), so an object drawn below a viewport on the source is above the viewports on the target. The source's
  sortents table is only read (never created).
- Fields: copied as fields. A CTAB field shows the cached source value ("P1") until the target is regenerated; after the layout is made
  current and regenerated it reads the target's name ("P2"). The command does not evaluate or rewrite fields.
- Groups: the copies of grouped objects are not members of the group (it keeps only the source objects), but each clone kept the group's
  persistent reactor. AutoCAD 2023's .NET API has no `RemovePersistentReactor`, so the command appends the copy to the group and removes it
  again, which drops the reactor; the group ends as it was. No new group is made.
- Attributes: values as in the source (S-01, the definition says S-00).
- ZWCAD 2026: the same APIs exist (checked by reflection: `DeepCloneObjects`, `SetRelativeDrawOrder`, `GetFullDrawOrder`,
  `NonRectClipEntityId`, 4-argument `GetObject`, `LayoutManager.CreateLayout`, `Layout.Initialize`); not run yet (section 5).

## 4. Checks

Core tests (`DuctCoreTests`, en-US, vi-VN, tr-TR). Scripted scenarios on both CADs: `copylayouts_built` (the drawing as built),
`copylayouts` (dialog defaults), `copylayouts_twice` (same_as `copylayouts`: no doubling), `copylayouts_undo` (one U, same_as
`copylayouts_built`), `copylayouts_selected` (pickfirst only), `copylayouts_env` (`HVACAI_TEST_LAYOUTS`, source not the current layout).
The scenarios set `HVACTEST_DUMP_LAYOUTS=1` so `HVACTESTDUMP` also writes paper space (layout, draw order, viewports, fields, groups).
Manual tests T156-T158 (`docs/MANUAL_TESTS.md`).

## 5. Progress

- 25/12: implemented (three files above), core tests 72 checks per culture pass, AutoCAD 2023 scripted 6 scenarios / 144 checks pass,
  both add-in builds compile with 0 errors. Left: run the six scenarios on ZWCAD (not run 25/12: the user's ZWCAD was open, which also
  locked `bin\Zw\Debug\net48\HvacAiCadAddin.dll`, so that copy is older than the sources); manual T156-T158.
