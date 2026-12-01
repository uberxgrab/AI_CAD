using System;
using System.Collections.Generic;
using System.Globalization;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Runtime;
using HvacAiCadAddin.Load;
using HvacAiCadAddin.Review;
using HvacAiCadAddin.Rooms;

namespace HvacAiCadAddin.Commands
{
    // HVACLOADUNITS: review of the loads and the indoor units, one window for both (phase D1 of docs/SIZING_REVIEW_PLAN.md,
    // section 3.D). The user selects room outlines (or types All); heat_load.py runs as HVACLOAD does, UnitSelector chooses the
    // model as HVACPLACEUNITS's dialog does as it opens, and the units are placed as DRAFTS: real FCU-CAS-n kW blocks on the
    // unit layer tagged HVACAI_UNITDRAFT, each room tagged HVACAI_LOADDRAFT with its type, W/m2 and flags. The window lists one row
    // per room (type, m2, W/m2, kW, model, n, units, warnings); pointing at a row lights the room and its units up, a double click
    // zooms. Editing a cell recomputes the kW in C# (LoadCore.RoomLoad, the formula of heat_load.py) and chooses or swaps the
    // units; a unit the user moved is never replaced without asking (the row warns, "Reset units" places them again). Commit runs
    // heat_load.py once more with the rows' types and W/m2, writes HVACAI_LOAD, the kW line and the CSV as HVACLOAD does, and turns
    // the draft units into HVACAI_PLACED units where they stand; Cancel erases the drafts. HVACLOAD and HVACPLACEUNITS are unchanged.
    //
    //   HVACLOADUNITS   starts a review, or continues the one whose drafts are still in the drawing (after [x], a restart, a reopened file)
    public class HvacLoadUnitsCommand
    {
        [CommandMethod("HVACLOADUNITS", CommandFlags.UsePickSet)]
        public void HvacLoadUnits()
        {
            Document document = Application.DocumentManager.MdiActiveDocument;
            if (document == null)
                return;

            try
            {
                Run(document);
            }
            catch (System.Exception ex)
            {
                document.Editor.WriteMessage("\nHVACLOADUNITS stopped: " + ex.Message);
            }
        }

        private static void Run(Document document)
        {
            Database db = document.Database;
            Editor editor = document.Editor;
            Action<string> log = text => editor.WriteMessage("{0}", text);

            LoadUnitsEnvironment environment = LoadUnitsEnvironment.Resolve(log);
            if (environment == null)
                return;

            // 0. Drafts of an earlier run that are still in the drawing: review them or start again.
            List<ObjectId> draftRooms;
            List<ObjectId> draftUnits;
            LoadUnitsSession.FindDrafts(document, out draftRooms, out draftUnits);
            if (draftRooms.Count > 0)
            {
                PromptKeywordOptions ask = new PromptKeywordOptions(string.Format(CultureInfo.InvariantCulture,
                    "\n{0} rooms with {1} draft units of an earlier HVACLOADUNITS are still in the drawing. [Continue review/Discard and select again] <Continue>: ",
                    draftRooms.Count, draftUnits.Count));
                ask.Keywords.Add("Continue");
                ask.Keywords.Add("Discard");
                ask.Keywords.Default = "Continue";
                ask.AllowNone = true;
                PromptResult answer = editor.GetKeywords(ask);
                if (answer.Status != PromptStatus.OK && answer.Status != PromptStatus.None)
                    return;
                if (answer.Status == PromptStatus.None || answer.StringResult == "Continue")
                {
                    LoadUnitsOperation.OpenReview(document, environment, log);
                    return;
                }

                int erased = LoadUnitsSession.Discard(document, draftRooms, draftUnits);
                log(string.Format(CultureInfo.InvariantCulture, "\nHVACLOADUNITS: {0} draft units discarded.", erased));
                // A review that the AI bridge opened (propose_load_units) ends here as abandoned: it never reaches Commit or Cancel.
                LoadUnitsApp.Instance.NotifyEnd(document, new ReviewEnd
                {
                    State = ReviewEnd.Abandoned,
                    Reason = "the user ran HVACLOADUNITS again and discarded the drafts"
                });
            }
            else if (draftUnits.Count > 0)
            {
                // Draft units whose rooms are gone (an erased outline): nothing to review, they would only be in the way.
                int erased = LoadUnitsSession.Discard(document, new List<ObjectId>(), draftUnits);
                log(string.Format(CultureInfo.InvariantCulture, "\nHVACLOADUNITS: {0} draft units without a room were erased.", erased));
            }

            // 1. The rooms: the pickfirst set or a new selection of HVAC-ROOM polylines (All selects every room).
            List<LoadRoomRef> rooms = new List<LoadRoomRef>();
            PromptSelectionResult selection = editor.SelectImplied();
            if (selection.Status == PromptStatus.OK && selection.Value != null)
                rooms = LoadOperation.ReadRooms(db, selection.Value.GetObjectIds());
            if (rooms.Count == 0)
            {
                PromptSelectionOptions options = new PromptSelectionOptions
                {
                    MessageForAdding = "\nSelect room outlines on " + RoomsSettings.RoomLayer + " (made by HVACROOMS), or type All for every room: "
                };
                SelectionFilter filter = new SelectionFilter(new[]
                {
                    new TypedValue((int)DxfCode.Start, "LWPOLYLINE"),
                    new TypedValue((int)DxfCode.LayerName, RoomsSettings.RoomLayer)
                });
                selection = editor.GetSelection(options, filter);
                if (selection.Status != PromptStatus.OK)
                    return;
                rooms = LoadOperation.ReadRooms(db, selection.Value.GetObjectIds());
            }

            if (rooms.Count == 0)
            {
                editor.WriteMessage("\nNo room outlines with {0} data were selected. Run HVACROOMS first.", RoomsSettings.XDataApp);
                return;
            }

            // 2. heat_load.py, the draft rooms and units (this command's undo group), then the window.
            int units = LoadUnitsOperation.Begin(document, rooms, environment, log);
            if (units < 0)
                return;
            LoadUnitsOperation.OpenReview(document, environment, log);
        }
    }
}
