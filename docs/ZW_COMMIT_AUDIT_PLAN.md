# Audit: transactions left without `Commit` (ZWCAD undoes the result later)

Recorded on 12/12 at the user's request ("add Commit to LineVertices first, put the rest into a review plan for later"). NOT started: no code is
changed for A1-A4 until the user says so. Implementation language: C# 7.3, same sources for AutoCAD 2023 and ZWCAD 2026.

## 1. What is known

- On ZWCAD 2026, a transaction that is disposed without `Commit`, even one that only reads, can undo the work of the command later. Seen twice:
  - 10/12 `HVACFLEXDUCT` (`CurveAt`, scenario `flexduct_line`): the duct was drawn and the line erased, then both were gone once the `HVACQTO` dialog had opened.
  - 12/12 `HVACROUTEDRAFT` trunk pick (`LineVertices`): the drafts were written, then the next dialog (the settings of `HVACREFRIG`) undid the whole
    result, the picked trunk came back, and `HVACREFRIG` stopped on the pipes it had selected (`eWasErased` in the test, "Object reference not set to
    an instance of an object" for the user). Fixed 12/12 by a `Commit`.
- AutoCAD 2023 keeps the result in both cases. The undo shows only after a dialog: a scripted dump straight after the command does not see it, so a
  passing scenario does not prove a path safe. Detail: `docs/TESTING.md`, ZWCAD section.

## 2. Work

- A1. Find every `StartTransaction` / `StartOpenCloseTransaction` in `cad_addin/src` that can be left without `Commit`: no `Commit` at all, a `return`,
  `continue` or `break` out of the `using` block before the `Commit`, or an exception that is caught inside it. The quick scan of 10/12 (a script that
  looked for a `return` without a `Commit` in the 3 lines before it) found `DuctAligner.cs` 211, `HvacMepRiser.cs` 1640, `HvacPlaceOdu.cs` 661,
  `RoomsReview.cs` 760 and 1128 (and `HvacRouteDraft.cs` 746, now fixed); a full read is needed, the scan misses other shapes.
- A2. Commit before each such exit. Where a write must really be thrown away (a failed half write), keep that and note it in a comment.
- A3. Scenarios: add `HVACREFRIG` (or another command with a dialog) after `HVACROUTEDRAFT` in `routedraft_line`, and the same "dialog after the
  command" step after the commands A1 touches, so a later undo shows in the dump.
- A4. Leftovers found on the way: the `HVACROUTEDRAFT` question prints `[Yes/No] <Yes>` twice on AutoCAD (`ProposalConfirm` message plus the appended
  keywords); `HvacRouteDraft.RefreshScreen` (uncommitted work of another session, 12/12, for "the drafts appear only after reopening the drawing"):
  check whether it is still needed once the `Commit` is in.

## 3. Check

Each changed command's scenarios on AutoCAD 2023 and ZWCAD 2026 (the user's ZWCAD may stay open, but no new ZWCAD should be started during a run:
the runner unregisters the autoload key for its length). No AI tool, setting or host brief changes.

## 4. Progress

- 12/12: `HvacRouteDraft.LineVertices` commits (the user's report); `routedraft`, `routedraft_line` pass on ZWCAD (26/26), and `routedraft_line`
  followed by `HVACREFRIG` writes the sized pipes and the refnet on ZWCAD. AutoCAD not rerun (the user's AutoCAD locked the DLL). A1-A4 not started.
