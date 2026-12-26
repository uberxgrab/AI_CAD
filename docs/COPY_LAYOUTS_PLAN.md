# `HVACCOPYTOLAYOUTS` plan (copy the paper space objects of one layout to other layouts)

User request and approval 25/12 (variant A, with the user's rule in item 2). Progress in section 5. Alignment of the kept viewports and copy
of the page setup, the user's rule of 26/12: section 6 (where it differs from section 1, section 6 is right).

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
Manual tests T156-T159 (`docs/MANUAL_TESTS.md`).

## 5. Progress

- 25/12: implemented (three files above), core tests 72 checks per culture pass, AutoCAD 2023 scripted 6 scenarios / 144 checks pass,
  both add-in builds compile with 0 errors. Left: run the six scenarios on ZWCAD (not run 25/12: the user's ZWCAD was open, which also
  locked `bin\Zw\Debug\net48\HvacAiCadAddin.dll`, so that copy is older than the sources); manual T156-T158.
- 26/12, the user's report on ZWCAD "it erases the objects but does not copy them into the layout" (own drawing, no command-line output).
  Ruled out by runs in own ZWCAD 2026 instances: the real path (no test mode, the dialog and the Yes/No clicked by UI Automation) copies and
  the copies show at once on the target layouts (screenshots), also with the current layout as a target and on a copy of a real drawing
  (`CAD/C1-DHTG...`, 110 objects of Layout1 to the never set-up Layout2); a failure before the commit (test hook) is rolled back at once on
  ZWCAD, and a dialog after the command undoes nothing. The pickfirst made in model space (through a viewport) cannot cause it: "Only the
  selected objects" is then off and everything is copied. Cause found in the code: with an EMPTY source (the dialog's default is the
  current layout, so an empty sheet the user stood on, or the first layout when run from Model) the command erased every target and copied
  0 objects, which matched the report. CORRECTION, same day: this was a real defect but NOT the user's case; the user stood on a filled layout and
  the real cause is in section 6 (the copies were made, away from the sheets of the farther layouts). Fix (approved in spirit by item 5 "nothing changes if a copy fails"): nothing to copy -> OK off with a
  red "Nothing to copy" line, the command stops before any erase; every target gets its copies FIRST and the old objects are erased only
  when every copy is in place (a short copy throws, nothing changes); the result in a box and as the last command-line line. Core 87 checks
  per culture; three new scenarios `copylayouts_nothing`, `copylayouts_nothing_dialog`, `copylayouts_failed`; manual T159.
- 26/12, ZWCAD: the scenario drawing was not equivalent (all 24 old failures came from it): `Layout.Initialize` is "Unsupported method!"
  (P4 had no viewport at all), a Field set with `SetField` reads "####", and ZWCAD adds a default viewport to the layout from which the
  session FIRST returns to Model (P1 then had 4). The builder now makes new layouts P1..P4, emulates `Initialize` on ZWCAD (a viewport appended
  and erased leaves the layout's own one) and writes the CTAB field code into the contents where `SetField` gives no field; every
  `copylayouts*` script starts with a prelude that takes that first return to Model and erases the extra viewport (no-op on AutoCAD). Left:
  ZWCAD evaluates the CTAB field live (it reads "Model" in the dump), 4 checks KNOWN in `known-failures.json`. Results 26/12, the nine
  scenarios: AutoCAD 2023 172/172, ZWCAD 2026 168 pass + 4 KNOWN, 0 fail. Left: manual T156-T159.

## 6. Alignment of the viewports and page setup (26/12, the user's rule)

Cause of the report "it erases but does not copy on the farther layouts", confirmed by the user: the copies ARE made, at the source's
coordinates, but the farther layouts have their sheet at other coordinates, so the copies land away from their viewports and plot area. The
user's originals have the lower left corner of the title block at 0,0,0.

Rules, per target:

1. Mark, searched before anything is erased, always in the whole source layout (also with "Only the selected objects"):
   a. frame block: the largest block (extents in the source) that both layouts have, by true name; used only when there is one reference in each
      and scale, rotation and normal are the same, else the next largest common block (the dialog says which one was not used and why);
   b. plot window: its lower left corner, when both layouts plot by Window;
   c. none: no move, flagged.
2. The copies stay at the source's coordinates. The floating viewports of the target and their clip boundaries move by "source mark - target
   mark" (X, Y), also on locked, frozen and off layers. The layout's own paper space viewport does not move; the model views do not change.
3. Then the page setup of the source is copied (the user wrote "layout dich"; read as the layout copied from). Name, tab order, block table
   record and viewports of the target stay.
4. One transaction, order: copies on every target, erases, moves, page setups. A move or a page setup that fails (each is read back and
   compared) stops the command with NOTHING changed: moved viewports with the old plot window would plot an empty sheet. The message says to
   untick the page setup.

Dialog: "Align by" Auto (a, b, c) / Frame block / Plot window / Keep coordinates; "Copy the page setup of the source layout" (on); a column with
the mark and the move. Yellow: no mark, or block and plot window more than 1 mm apart. Test mode: `align=auto|block|window|keep`, `setup=yes|no`.

Layouts already filled by the version of 25/12: the frame there is a copy at the source's place, the viewports and the plot window are still at the
old one. Auto finds the frame in place (no move) and flags the row; align these layouts by Plot window. Do it in the FIRST run: a run with Auto
that copies the page setup replaces the old plot window, which was the only trace of the old place (then: U, and run again by Plot window).

Findings, AutoCAD 2023 (probes and scenarios 26/12):

- `PlotWindowArea` of a layout is in paper space coordinates, whatever the plot offset and the paper units are (a window typed in `-PLOT` reads back
  as typed).
- A clipped viewport follows its boundary when the transaction ends; `TransformBy` on the viewport itself does nothing. The command moves the
  boundary and sets the viewport's centre to its final place, so it moves once either way; the places are read again after the commit.
- `Viewport.Number` is -1 in a layout that is not active: the paper space viewport is the one with number 1, else the first of the record.
- `Layout.CopyFrom` through a `PlotSettings` copies every field and leaves name, tab and record alone; a device that is not installed is copied by name.
- An aborted transaction does not roll back `PlotTransparency` after `CopyFrom`: the command puts it back after a failure (U restores it by itself).
- The view of a layout is not moved: a layout may open on an empty view until ZOOM Extents (the result says so).

Progress:

- 26/12: done and tested on AutoCAD 2023: core tests; eight scenarios `copylayouts_far*` (a source and eight targets at different places: plain
  viewport, clipped by a polyline and by a circle, display-locked, on a locked layer, plot window only, no mark, filled by the old version, two
  frames), all 17 `copylayouts*` scenarios 592 checks, 0 failed. ZWCAD 2026: not run at that time (the user's ZWCAD was open; run later on 26/12, below). Then left on
  ZWCAD: the 17 scenarios, and with them how it answers `Layout.CopyFrom`, `PlotWindowArea` and a moved clip boundary; manual T160-T161.

- 26/12, ZWCAD 2026 run of the 17 scenarios: 587 pass, 5 KNOWN, 0 fail (AutoCAD 2023 again 592/592). First run 124 failures with ONE cause:
  ZWCAD does not open a viewport or a clip boundary on a locked layer for writing, even with `forceOpenOnLockedLayer` (`eOnLockedLayer`); the
  command stopped and changed nothing. Fixed on both CADs: the locked layers of what moves are unlocked for the move and locked again, in the
  command's transaction (`LockedLayersToMove`, `SetLocked`). `Layout.CopyFrom`, `PlotWindowArea` and clipped viewports behave as on AutoCAD.
  KNOWN: U on ZWCAD does not restore the "plot transparency" option of the target layouts (setting the property explicitly does not help);
  everything else comes back. Left: manual T156-T161.

- 26/12, title block as an XREF (user request, tests only, `src` unchanged): four scenarios `copylayouts_xref*` (source and seven targets, never made
  current). AutoCAD 2023: all 21 `copylayouts*` scenarios 860 checks, 0 failed. ZWCAD 2026: 854 pass, 6 KNOWN (one new: U and the plot transparency, as in `copylayouts_far_undo`), 0 fail. Confirmed on both: the insertion point of the common
  xref is the mark (attachment, overlay, on a locked layer); the same file under another name is not a common block (plot window instead); one reference
  per xref afterwards, to the same definitions, load status unchanged; a second run changes nothing. An UNLOADED xref is no mark (no extents: flagged,
  not moved). OPEN for the user: an xref whose file is NOT FOUND is a mark, unflagged, because both CADs draw its path as a small text (about 19 x 0.27,
  so every real common block goes first); its insertion point is still the right place when it is the frame. Left: manual T156-T162.
