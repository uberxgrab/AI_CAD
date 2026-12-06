using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using HvacAiCadAddin.Ducts;
using HvacAiCadAddin.Pipes;
using HvacAiCadAddin.Review;
using HvacAiCadAddin.Rooms;

namespace HvacAiCadAddin.Commands
{
    // HVACROOMS: finds the rooms of one floor plan, semi-automatically. The user selects the plan
    // (window/crossing; bound xrefs and blocks are fine) and ticks which layers are walls in the
    // dialog. The selection is copied to a DXF snapshot and arch_rooms.py runs on it as a separate
    // python.exe process (Python is never loaded into AutoCAD). The rooms it returns are previewed as
    // transient graphics; on Yes each room becomes a closed LWPOLYLINE on HVAC-ROOM (shafts, found by
    // their X mark or a HKT/gen/shaft text, in colour 6) with an MText "name / area" on
    // HVAC-ROOM-TEXT, in one undo group. Lines on HVAC-ROOM-SPLIT always count as walls, so the user
    // can split an open space and run the command again; a new run replaces the earlier rooms inside
    // the selected area. No changes are made before Yes.
    //
    // Since phase C1 of docs/SIZING_REVIEW_PLAN.md the default is a review window instead of the Yes/No: the rooms are written as
    // drafts on HVAC-ROOM-DRAFT, a window lists them (rename, room/shaft, delete, grips on the outlines), and Commit writes the
    // same result as Yes; Cancel erases the drafts. The dialog's "quick" option keeps the Yes/No path.
    public class HvacRoomsCommand
    {
        [CommandMethod("HVACROOMS", CommandFlags.UsePickSet)]
        public void HvacRooms()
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
                document.Editor.WriteMessage("\nHVACROOMS stopped: " + ex.Message);
            }
        }

        private static void Run(Document document)
        {
            Database db = document.Database;
            Editor editor = document.Editor;

            Action<string> log = text => editor.WriteMessage("{0}", text);

            // O5 of docs/ROOM_ORDER_PLAN.md: the layer of the floor frames exists, so the user only draws on it.
            RoomsWriter.EnsureFloorLayer(db);

            // 0. Drafts of an earlier run that are still in the drawing: review them or start again.
            if (!RoomsSettingsStore.Load().QuickReview)
            {
                List<ObjectId> drafts = RoomsReviewSession.FindDrafts(document);
                if (drafts.Count > 0)
                {
                    PromptKeywordOptions ask = new PromptKeywordOptions(string.Format(CultureInfo.InvariantCulture,
                        "\n{0} drafts of an earlier HVACROOMS are still on {1}. [Continue review/Discard and find again] <Continue>: ",
                        drafts.Count, RoomsSettings.DraftLayer));
                    ask.Keywords.Add("Continue");
                    ask.Keywords.Add("Discard");
                    ask.Keywords.Default = "Continue";
                    ask.AllowNone = true;
                    PromptResult answer = editor.GetKeywords(ask);
                    if (answer.Status != PromptStatus.OK && answer.Status != PromptStatus.None)
                        return;
                    if (answer.Status == PromptStatus.None || answer.StringResult == "Continue")
                    {
                        RoomsOperation.OpenReview(document, log);
                        return;
                    }

                    log("\nHVACROOMS: " + RoomsReviewSession.EraseObjects(document, drafts) + " drafts discarded.");
                    // A review that the AI bridge opened (propose_rooms) ends here as abandoned: it never reaches Commit or Cancel.
                    ReviewApp.Instance.NotifyEnd(document, new ReviewEnd
                    {
                        State = ReviewEnd.Abandoned,
                        Reason = "the user ran HVACROOMS again and discarded the drafts"
                    });
                }
            }

            // 1. The plan: the pickfirst set or a new selection. Window/crossing areas give the region.
            PromptSelectionResult selection = editor.SelectImplied();
            if (selection.Status != PromptStatus.OK || selection.Value == null || selection.Value.Count == 0)
            {
                PromptSelectionOptions options = new PromptSelectionOptions
                {
                    MessageForAdding = "\nSelect one floor plan (window or crossing around it): "
                };
                selection = editor.GetSelection(options);
                if (selection.Status != PromptStatus.OK)
                    return;
            }

            List<ObjectId> ids = new List<ObjectId>(selection.Value.GetObjectIds());
            double[][] region = RoomsExchangeCore.RegionFromPoints(RoomsOperation.SelectionAreaPoints(selection.Value));

            // 2. Which layers are walls.
            SortedDictionary<string, int> layers = RoomsExchange.CollectLayers(db, ids);
            RoomsSettings settings;
            string script;
            string python;
            string addinFolder = Path.GetDirectoryName(typeof(HvacRoomsCommand).Assembly.Location);
            using (RoomsSettingsForm form = new RoomsSettingsForm(layers, addinFolder))
            {
                if (DialogHost.ShowModal(form) != System.Windows.Forms.DialogResult.OK)
                    return;
                settings = form.Settings;
                script = form.ResolvedScript;
                python = form.ResolvedPython;
            }

            // 3. Snapshot, request, Python.
            RoomsResult result = RoomsOperation.FindRooms(db, ids, region, settings, python, script, log);
            if (result == null)
                return;

            List<RoomItem> rooms = RoomsOperation.UsableRooms(result, log, db, settings.FloorGapMm, region);
            if (rooms.Count == 0)
            {
                log(RoomsOperation.NoRoomsMessage);
                return;
            }

            // 4. The review window (default): the rooms become drafts that the user checks, edits and commits there.
            if (!settings.QuickReview)
            {
                RoomsOperation.BeginReview(document, rooms, result, settings, region, log);
                return;
            }

            // 4. Quick: preview and confirm.
            if (RoomsOperation.Confirm(editor, rooms, result, settings) != ConfirmAnswer.Yes)
            {
                editor.WriteMessage("\nNothing was written.");
                return;
            }

            // 5. Write (one undo group), replacing earlier rooms inside the same area.
            int written;
            int erased;
            RoomsOperation.Write(db, editor, rooms, settings, region, log, out written, out erased);
        }
    }

    // HVACROOMS without its dialog and selection prompt (docs/PHASE2_PLAN.md section 3, step 6): the snapshot and the
    // Python run, the usable rooms, the preview with Yes/No and the writer. The command and the AI bridge (apply_rooms)
    // both call it; messages go through log (the command line).
    internal static class RoomsOperation
    {
        internal const int PythonTimeoutMs = 300000;

        internal static string NoRoomsMessage
        {
            get
            {
                return string.Format(CultureInfo.CurrentCulture,
                    "\nNo rooms were found. Tick more wall layers (facade, glass, doors) or draw "
                    + "the missing walls on {0}, then run HVACROOMS again.", RoomsSettings.SplitLayer);
            }
        }

        /// <summary>
        /// The DXF snapshot of the selection, the request and arch_rooms.py as a separate python.exe. Returns the parsed
        /// result, or null after a message (no result file, or Python reported an error).
        /// </summary>
        internal static RoomsResult FindRooms(Database db, List<ObjectId> ids, double[][] region, RoomsSettings settings,
            string python, string script, Action<string> log)
        {
            string folder = RoomsExchange.NewWorkFolder();
            string requestPath = Path.Combine(folder, "request.json");
            RoomsRequest request = RoomsRequest.From(settings, region);
            log(string.Format(CultureInfo.CurrentCulture, "\nHVACROOMS: copying {0} objects to {1}", ids.Count, folder));
            RoomsExchange.WriteSnapshot(db, ids, Path.Combine(folder, request.Dxf));
            RoomsExchange.WriteRequest(requestPath, request);

            log("\nHVACROOMS: finding rooms (Python)... ");
            System.Windows.Forms.Application.DoEvents();
            string output;
            int exitCode = RoomsExchange.RunPython(python, script, requestPath, PythonTimeoutMs, out output);
            string resultPath = Path.Combine(folder, request.Out);
            if (!File.Exists(resultPath))
            {
                log(string.Format(CultureInfo.CurrentCulture, "\nPython wrote no result (exit code {0}).\n{1}", exitCode, Shorten(output)));
                return null;
            }

            RoomsResult result = RoomsExchangeCore.ParseResult(File.ReadAllText(resultPath));
            if (!result.IsOk)
            {
                log(string.Format(CultureInfo.CurrentCulture, "\nPython reported an error: {0}\nFiles kept in {1}", result.Message, folder));
                return null;
            }

            return result;
        }

        /// <summary>
        /// The rooms with a usable polygon, after the result's warnings were written, in list order with their floor ids
        /// (docs/ROOM_ORDER_PLAN.md: the floors come from the HVAC-FLOOR frames of the drawing and <paramref name="floorGapMm"/>; python's
        /// R1... ids are replaced). The one place that gives the ids of the review, the quick Yes/No path and the AI bridge.
        /// </summary>
        /// <remarks>
        /// O5: the committed rooms of the drawing that stay (outside the box this run replaces: <see cref="ReplaceBox"/> of
        /// <paramref name="region"/> and the rooms, as the writers erase) are the context: they place and number the floors (a floor of
        /// committed rooms 101... stays floor 1, so a run on the next floor gives 201...) and their ids are skipped.
        /// </remarks>
        internal static List<RoomItem> UsableRooms(RoomsResult result, Action<string> log, Database db, double floorGapMm, double[][] region)
        {
            List<RoomItem> rooms = Usable(result, log);
            if (rooms.Count > 0)
                AssignIds(rooms, log, db, floorGapMm, CommittedRoomReader.Read(db, null, ReplaceBox(region, rooms), null));
            return rooms;
        }

        /// <summary>As above with the committed context given by the caller (the review's "Recompute from walls" uses the review's own).</summary>
        internal static List<RoomItem> UsableRooms(RoomsResult result, Action<string> log, Database db, double floorGapMm, IList<CommittedRoom> committed)
        {
            List<RoomItem> rooms = Usable(result, log);
            if (rooms.Count > 0)
                AssignIds(rooms, log, db, floorGapMm, committed);
            return rooms;
        }

        private static List<RoomItem> Usable(RoomsResult result, Action<string> log)
        {
            foreach (string warning in result.Warnings)
                log("\nWarning: " + warning);

            List<RoomItem> rooms = new List<RoomItem>();
            foreach (RoomItem room in result.Rooms)
            {
                if (RoomsExchangeCore.IsUsable(room))
                    rooms.Add(room);
            }

            return rooms;
        }

        private static void AssignIds(List<RoomItem> rooms, Action<string> log, Database db, double floorGapMm, IList<CommittedRoom> committed)
        {
            FloorLayout layout = RoomOrder.AssignRoomIds(rooms, FloorFrameReader.Read(db), floorGapMm, committed);
            foreach (string warning in layout.Warnings)
                log("\nWarning: " + warning);
        }

        /// <summary>
        /// The review window path: writes the rooms as drafts (one undo group), opens the window, and (test mode only) lets the
        /// scripted answer or operations drive it. The rooms are written as rooms only by Commit.
        /// </summary>
        internal static void BeginReview(Document document, List<RoomItem> rooms, RoomsResult result, RoomsSettings settings,
            double[][] region, Action<string> log)
        {
            WriteDrafts(document, rooms, result, settings, region, log);
            OpenReview(document, log);
        }

        /// <summary>Writes the rooms as drafts on HVAC-ROOM-DRAFT (inside the running command: one undo group) and says so. Returns how many.</summary>
        internal static int WriteDrafts(Document document, List<RoomItem> rooms, RoomsResult result, RoomsSettings settings,
            double[][] region, Action<string> log)
        {
            Database db = document.Database;
            int shafts = 0;
            double total = 0;
            foreach (RoomItem room in rooms)
            {
                total += room.AreaM2;
                if (room.IsShaft)
                    shafts++;
            }

            // Phase C3: the review context goes with the drafts (wall layers and thresholds for "Recompute from walls", the closed
            // openings the window draws, the drafts as written), in the same transaction.
            ReviewContext context = ReviewContext.From(settings, result.Bridges);
            int written = RoomsWriter.WriteDrafts(db, SymbolUtilityServices.GetBlockModelSpaceId(db), rooms, settings, region, context, null);
            log(string.Format(CultureInfo.InvariantCulture,
                "\nHVACROOMS: found {0} rooms and {1} shafts, {2:0.0} m2 in total ({3} openings closed); wrote {4} drafts on {5}. Nothing is written as rooms until Commit.",
                rooms.Count - shafts, shafts, total, result.Stats != null ? result.Stats.Bridges : 0, written, RoomsSettings.DraftLayer));
            return written;
        }

        /// <summary>Opens the review window on the drafts of the drawing and prints how to use it.</summary>
        internal static void OpenReview(Document document, Action<string> log)
        {
            OpenReviewWindow(document, log);
            ReviewTestDriver.Run(document, log);
        }

        /// <summary>Attaches the review to the drawing and shows the window (no test driver: the AI bridge runs that after it answered).</summary>
        internal static void OpenReviewWindow(Document document, Action<string> log)
        {
            ReviewApp app = ReviewApp.Instance;
            app.Attach(document);
            log("\n" + app.Open());
        }

        /// <summary>The preview (rooms green, shafts colour 6, name and area) and the Yes/No question.</summary>
        internal static ConfirmAnswer Confirm(Editor editor, List<RoomItem> rooms, RoomsResult result, RoomsSettings settings)
        {
            int shafts = 0;
            double total = 0;
            foreach (RoomItem room in rooms)
            {
                total += room.AreaM2;
                if (room.IsShaft)
                    shafts++;
            }

            string message = string.Format(
                CultureInfo.InvariantCulture,
                "\nFound {0} rooms and {1} shafts, {2:0.0} m2 in total ({3} openings closed). Write them? [Yes/No] <Yes>: ",
                rooms.Count - shafts, shafts, total, result.Stats != null ? result.Stats.Bridges : 0);
            return ProposalConfirm.Ask(editor, message, preview =>
            {
                foreach (RoomItem room in rooms)
                {
                    Outline outline = new Outline { Closed = true };
                    foreach (double[] p in room.Polygon)
                        outline.Add(new Vec2(p[0], p[1]));
                    preview.AddOutline(outline, 0, room.IsShaft ? RoomsSettings.ShaftColor : (short)3, 0);
                    Point2d at = RoomsWriter.LabelPoint(room);
                    string name = string.IsNullOrWhiteSpace(room.Name) ? (room.IsShaft ? "HKT" : room.Id) : room.Name;
                    preview.AddText(new Vec2(at.X, at.Y), name + " " + room.AreaM2.ToString("0.0", CultureInfo.InvariantCulture),
                        settings.TextHeight, 2, 0);
                }
            });
        }

        /// <summary>
        /// Writes the rooms in one transaction, replacing the earlier HVACROOMS objects inside the region (or the box around
        /// the new rooms when there is no region), and reports it.
        /// </summary>
        internal static void Write(Database db, Editor editor, List<RoomItem> rooms, RoomsSettings settings, double[][] region,
            Action<string> log, out int written, out int erased)
        {
            Extents3d? replaceBox = ReplaceBox(region, rooms);
            RoomsWriter.Write(db, db.CurrentSpaceId, rooms, settings, EarlierRoomEntities(editor),
                replaceBox, out written, out erased);
            log(string.Format(CultureInfo.CurrentCulture, "\nHVACROOMS: wrote {0} rooms on {1}{2}.", written, RoomsSettings.RoomLayer,
                erased > 0 ? string.Format(CultureInfo.InvariantCulture, " and replaced {0} objects of an earlier run", erased) : ""));
        }

        // Corners of the window/crossing areas of the selection, on the WCS XY plane.
        internal static List<double[]> SelectionAreaPoints(SelectionSet set)
        {
            List<double[]> points = new List<double[]>();
            foreach (SelectedObject selected in set)
            {
                CrossingOrWindowSelectedObject byArea = selected as CrossingOrWindowSelectedObject;
                if (byArea == null)
                    continue;
                PickPointDescriptor[] picks = byArea.GetPickPoints();
                if (picks == null)
                    continue;
                foreach (PickPointDescriptor pick in picks)
                {
                    Point3d point = pick.PointOnLine;
                    Vector3d direction = pick.Direction;
                    if (Math.Abs(direction.Z) > 1e-9)
                        point = point + direction * (-point.Z / direction.Z);
                    points.Add(new[] { point.X, point.Y });
                }
            }

            return points;
        }

        internal static List<ObjectId> EarlierRoomEntities(Editor editor)
        {
            SelectionFilter filter = new SelectionFilter(new[]
            {
                new TypedValue((int)DxfCode.ExtendedDataRegAppName, RoomsSettings.XDataApp)
            });
            PromptSelectionResult all = editor.SelectAll(filter);
            return all.Status == PromptStatus.OK && all.Value != null
                ? new List<ObjectId>(all.Value.GetObjectIds())
                : new List<ObjectId>();
        }

        // The selected area, or the box around the new rooms when the plan was picked object by object.
        internal static Extents3d? ReplaceBox(double[][] region, List<RoomItem> rooms)
        {
            List<double[]> points = new List<double[]>();
            if (region != null)
                points.AddRange(region);
            else
            {
                foreach (RoomItem room in rooms)
                    points.AddRange(room.Polygon);
            }

            double[][] box = RoomsExchangeCore.RegionFromPoints(points);
            if (box == null)
                return null;
            return new Extents3d(new Point3d(box[0][0], box[0][1], 0), new Point3d(box[2][0], box[2][1], 0));
        }

        /// <summary>
        /// The interpreter and arch_rooms.py of a run without the dialog ("Recompute from walls"): the paths the user entered in the
        /// HVACROOMS dialog (test mode: the HVACAI_TEST_SETTINGS file), else the script found from the add-in folder and its venv.
        /// Returns a problem, or null.
        /// </summary>
        internal static string ResolvePython(out string python, out string script)
        {
            RoomsSettings remembered = RoomsSettingsStore.Load();
            string addinFolder = Path.GetDirectoryName(typeof(RoomsOperation).Assembly.Location);
            RoomsExchangeCore.ResolvePaths(remembered.ScriptPath, remembered.PythonExe, addinFolder, out script, out python);
            if (script == null || !File.Exists(script))
                return RoomsExchangeCore.ScriptName + " was not found; enter its path in the HVACROOMS dialog";
            if (python == null || !File.Exists(python))
                return "python.exe was not found at " + (python ?? "(none)") + "; enter its path in the HVACROOMS dialog";
            return null;
        }

        /// <summary>
        /// The model-space objects a crossing window over the region would select ("Recompute from walls" copies the same area
        /// again): every object whose extents meet the region's box, except those on layers that are off or frozen and the
        /// command's own output (rooms, labels, drafts). Lines on HVAC-ROOM-SPLIT are kept: they are walls.
        /// </summary>
        internal static List<ObjectId> ObjectsInRegion(Database db, double[][] region)
        {
            double[][] box = RoomsExchangeCore.RegionFromPoints(region);
            List<ObjectId> found = new List<ObjectId>();
            if (box == null)
                return found;
            Dictionary<ObjectId, bool> hidden = new Dictionary<ObjectId, bool>();
            using (Transaction transaction = db.TransactionManager.StartOpenCloseTransaction())
            {
                BlockTableRecord model = (BlockTableRecord)transaction.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(db), OpenMode.ForRead);
                foreach (ObjectId id in model)
                {
                    Entity entity = transaction.GetObject(id, OpenMode.ForRead) as Entity;
                    if (entity == null || entity.IsErased)
                        continue;
                    string layer = entity.Layer;
                    if (string.Equals(layer, RoomsSettings.RoomLayer, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(layer, RoomsSettings.TextLayer, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(layer, RoomsSettings.DraftLayer, StringComparison.OrdinalIgnoreCase))
                        continue;
                    bool off;
                    if (!hidden.TryGetValue(entity.LayerId, out off))
                    {
                        LayerTableRecord record = transaction.GetObject(entity.LayerId, OpenMode.ForRead) as LayerTableRecord;
                        off = record != null && (record.IsOff || record.IsFrozen);
                        hidden[entity.LayerId] = off;
                    }

                    if (off)
                        continue;
                    Extents3d extents;
                    try
                    {
                        extents = entity.GeometricExtents;
                    }
                    catch (Autodesk.AutoCAD.Runtime.Exception)
                    {
                        continue;
                    }

                    if (extents.MaxPoint.X < box[0][0] || extents.MinPoint.X > box[2][0] || extents.MaxPoint.Y < box[0][1] || extents.MinPoint.Y > box[2][1])
                        continue;
                    found.Add(id);
                }

                transaction.Commit();
            }

            return found;
        }

        private static string Shorten(string text)
        {
            text = text ?? "";
            return text.Length <= 1500 ? text : text.Substring(text.Length - 1500);
        }
    }
}
