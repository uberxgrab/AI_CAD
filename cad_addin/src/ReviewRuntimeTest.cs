using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Application;
using HvacAiCadAddin.Commands;
using HvacAiCadAddin.Load;
using HvacAiCadAddin.Rooms;
using HvacAiCadAddin.Units;

namespace HvacAiCadAddin.Review
{
    /// <summary>
    /// The automated runtime checks of the review window (docs/SIZING_REVIEW_PLAN.md: R1-R8 of phase P0, carried over to the real
    /// session of phase C1, plus the paths the scripted tests cannot take: the buttons that queue the hidden command HVACREVIEWDO,
    /// Commit and Cancel as queued writes, U after them, HVACREVIEW reopening). Run by the command HVACREVIEWTEST in test mode,
    /// in ZWCAD (palette suite of tests\Zw\run-zw-tests.ps1) and in accoreconsole (tests\ReviewSpike\run-acad-spike.ps1, where
    /// there is no window). The checks are steps of an iterator. In ZWCAD a timer advances it while the CAD is idle (the script
    /// has ended, so the queued HVACREVIEWDO and U really run); in accoreconsole each call of the command advances it up to the
    /// next wait, and the script calls the command again (a queued string runs when the command ends). Results go to
    /// HVACAI_REVIEW_LOG (PASS / FAIL / INFO / SUMMARY). HVACAI_REVIEW_QUITFILE is written when the run is over.
    /// </summary>
    internal static class ReviewRuntimeTest
    {
        private static IEnumerator<bool> _steps;
        private static System.Windows.Forms.Timer _timer;
        private static int _passed, _failed;
        private static bool _finished;
        private static bool _headless;
        private static Document _document;
        private static int _calls;

        private static void Write(string line)
        {
            string path = Environment.GetEnvironmentVariable("HVACAI_REVIEW_LOG");
            if (string.IsNullOrEmpty(path))
                return;
            try { File.AppendAllText(path, line + Environment.NewLine, new UTF8Encoding(false)); } catch (IOException) { }
        }

        private static void Check(string name, bool ok, string detail = "")
        {
            if (ok) { _passed++; Write("PASS " + name + (detail.Length > 0 ? " :: " + detail : "")); }
            else { _failed++; Write("FAIL " + name + " :: " + detail); }
        }

        private static void Info(string text)
        {
            Write("INFO " + text);
        }

        internal static void Fail(string text)
        {
            _failed++;
            Write("FAIL " + text);
            Finish();
        }

        internal static void Start(Document document)
        {
            _calls++;
            if (_steps == null)
            {
                _document = document;
                _headless = ReviewHost.Mode() == "none";
                RoomsReviewSession.NoWindow = _headless;
                ReviewActions.ScriptRuns = _headless;
                _steps = Steps().GetEnumerator();
                Info("started " + DateTime.Now.ToString("o") + " host mode " + ReviewHost.Mode());
                if (!_headless)
                {
                    // ZWCAD: the script ends right after this command; the timer then runs the steps while the CAD is idle.
                    _timer = new System.Windows.Forms.Timer { Interval = 250 };
                    _timer.Tick += (sender, args) => Tick();
                    _timer.Start();
                    return;
                }
            }

            if (_headless)
                Pump();
        }

        private static void Tick()
        {
            if (_finished || RoomsReviewSession.CmdActive() != 0)
                return;
            Pump();
        }

        // One step: runs to the next wait. In headless mode a wait ends the command (so that a queued string can run).
        private static void Pump()
        {
            if (_finished)
                return;
            try
            {
                if (!_steps.MoveNext())
                    Finish();
            }
            catch (System.Exception ex)
            {
                Fail("test crashed :: " + ex);
            }
        }

        private static void Finish()
        {
            if (_finished)
                return;
            _finished = true;
            if (_timer != null) { _timer.Stop(); }
            try { ReviewApp.Instance.Session?.ClearHighlight(); ReviewApp.Instance.Session?.ClearLabels(); } catch (System.Exception) { }
            Write("SUMMARY passed=" + _passed + " failed=" + _failed);
            string quit = Environment.GetEnvironmentVariable("HVACAI_REVIEW_QUITFILE");
            if (!string.IsNullOrEmpty(quit))
                try { File.WriteAllText(quit, DateTime.Now.ToString("o")); } catch (IOException) { }
        }

        private static RoomItem Room(string id, string kind, string name, double[][] polygon, double? label)
        {
            return new RoomItem
            {
                Id = id, Kind = kind, Name = name, Polygon = polygon, LabelAreaM2 = label, Texts = new string[0],
                AreaM2 = Math.Round(ReviewGeometry.AreaMm2(polygon, null) / 1e6, 2)
            };
        }

        // Five drafts written by the same code HVACROOMS uses (RoomsWriter.WriteDrafts).
        private static void Fixture(Document document)
        {
            double[][][] shapes =
            {
                new[] { new[] { 0.0, 0 }, new[] { 4000.0, 0 }, new[] { 4000.0, 3000 }, new[] { 0.0, 3000 } },
                new[] { new[] { 5000.0, 0 }, new[] { 10000.0, 0 }, new[] { 10000.0, 6000 }, new[] { 5000.0, 6000 } },
                new[] { new[] { 0.0, 7000 }, new[] { 8000.0, 7000 }, new[] { 8000.0, 17000 }, new[] { 0.0, 17000 } },
                new[] { new[] { 11000.0, 0 }, new[] { 23000.0, 0 }, new[] { 23000.0, 12000 }, new[] { 11000.0, 12000 } },
                new[] { new[] { 24000.0, 0 }, new[] { 25000.0, 0 }, new[] { 25000.0, 1000 }, new[] { 24000.0, 1000 } },
            };
            string[] names = { "Room 1", "Meeting", "Office", "Open office", "" };
            double?[] labels = { null, null, 80.0, 100.0, null };
            List<RoomItem> rooms = new List<RoomItem>();
            for (int i = 0; i < shapes.Length; i++)
                rooms.Add(Room("R" + (i + 1), i == 4 ? "shaft" : "room", names[i], shapes[i], labels[i]));
            Database db = document.Database;
            using (document.LockDocument())
                RoomsWriter.WriteDrafts(db, SymbolUtilityServices.GetBlockModelSpaceId(db), rooms, new RoomsSettings { TextHeight = 250 }, null);
        }

        private static IEnumerable<bool> Steps()
        {
            Document doc = _document;
            Editor editor = doc.Editor;
            ReviewApp app = ReviewApp.Instance;
            bool window = !_headless;

            // ---- fixture and session
            Fixture(doc);
            app.Attach(doc);
            RoomsReviewSession session = app.Session;
            Check("fixture: 5 drafts read back from the drawing", session.Model.Rooms.Count == 5, session.Model.Rooms.Count.ToString());
            DraftRoom r3 = session.Model.Find("R3");
            Check("room names and areas come from the drawing", r3 != null && r3.Name == "Office" && Math.Abs(r3.AreaM2 - 80.0) < 0.01,
                r3 == null ? "R3 missing" : r3.Name + " " + r3.AreaM2);
            Check("summary", session.Model.Summary() == "4 rooms, 1 shafts, 267.0 m2", session.Model.Summary());
            Check("flags: the room whose area differs from its DT label by more than 15 % is flagged", ReviewModel.FlagText(session.Model.Find("R4")).Contains("khác nhãn"),
                ReviewModel.FlagText(session.Model.Find("R4")));
            Check("flags: the matching label and a named room are clean", ReviewModel.FlagText(r3).Length == 0, ReviewModel.FlagText(r3));

            // ---- R1: the window shows, docks, hides and shows again
            if (window)
            {
                string text = app.Open();
                Check("R1 window created (" + app.HostKind + ")", app.Host != null, text);
                for (int i = 0; i < 20 && !(app.Host != null && app.Host.Visible && app.Palette.IsHandleCreated); i++)
                    yield return true;
                Check("R1 window visible", app.Host != null && app.Host.Visible, app.Host == null ? "no host" : app.Host.Describe());
                Check("R1 palette control has a window handle (the grid was built in the CAD window)", app.Palette.IsHandleCreated);
                Check("R1 list shows the 5 rows", app.Palette.RowCount == 5, app.Palette.RowCount.ToString());
                Check("R1 summary line", app.Palette.SummaryText == "4 rooms, 1 shafts, 267.0 m2", app.Palette.SummaryText);
                Info("R1 " + app.Host.Describe() + "; palette control " + app.Palette.Width + "x" + app.Palette.Height);
                Check("R1 the palette control has a real size", app.Palette.Width > 50 && app.Palette.Height > 50, app.Palette.Width + "x" + app.Palette.Height);
                Check("labels: one transient label per draft", session.LabelCount == 5, session.LabelCount.ToString());
                app.Host.Hide();
                yield return true;
                Check("R1 hide works", !app.Host.Visible);
                app.Host.Show();
                yield return true;
                Check("R1 shows again after hide", app.Host.Visible);
            }
            else
            {
                Info("R1 skipped: no window in this host (accoreconsole has no Windows.PaletteSet)");
                session.ShowLabels();
                Check("labels: one transient label per draft", session.LabelCount == 5, session.LabelCount.ToString());
                session.ClearLabels();
                Check("labels: cleared", session.LabelCount == 0);
            }

            // ---- R2 plumbing and R3: the events a mouse raises light the outline up with a transient
            // A grid selects its first row when it is shown, so start from no selection.
            if (window) app.Palette.ClearSelection(); else app.Select(null);
            Check("R2 precondition: no row selected, nothing lit", session.Selected == null && session.HighlightCount == 0, session.Selected + " shown " + session.HighlightCount);
            if (window) app.Palette.SimulateHover(1); else app.Hover("R2");
            Check("R2 (event chain) hover over a row lights that room", session.Hovered == "R2" && session.HighlightCount >= 1,
                session.Hovered + " shown " + session.HighlightCount);
            app.Hover(null);
            Check("R2 (event chain) leaving the list with no selection clears the highlight", session.HighlightCount == 0, session.HighlightCount.ToString());
            if (window) app.Palette.SimulateSelect(2); else app.Select("R3");
            Check("R3 selecting a row lights it (transient added without error)", session.Selected == "R3" && session.HighlightCount >= 1,
                session.Selected + " shown " + session.HighlightCount);
            int lit = session.HighlightCount;
            if (window)
            {
                int implied = ImpliedCount(editor);
                Check("R7 selecting a row in the palette made the outline the drawing's pickfirst set (grips are for a person to see)", implied == 1, "count " + implied);
            }

            string regen = RegenScreen(editor);
            Check("R3 regen and screen update with the transient shown do not fail", regen == "ok", regen);
            Check("R3 the transient is still registered after the regen", session.HighlightCount == lit);
            app.Hover("R4");
            Check("R3 hovering another row replaces the highlight", session.HighlightCount >= 1 && session.Hovered == "R4");
            app.Hover(null);
            Check("R3 leaving the list lights the selected row again", session.HighlightCount == lit && session.Hovered == null && session.Selected == "R3");

            // ---- R4: zoom from the UI, outside a command, under LockDocument
            string zoomError = "ok";
            ViewTableRecord before = null, after = null;
            try
            {
                before = GetView(editor);
                if (window) app.Palette.SimulateDoubleClick(2); else app.Zoom("R3");
                after = GetView(editor);
            }
            catch (System.Exception ex) { zoomError = ex.GetType().Name + ": " + ex.Message; }
            Check("R4 zoom from the UI (SetCurrentView outside a command) does not fail", zoomError == "ok", zoomError);
            if (zoomError == "ok")
            {
                Point3d dcs = new Point3d(4000, 12000, 0).TransformBy(RoomsReviewSession.WcsToDcs(after));
                Info("R4 view before: centre " + before.CenterPoint + " h " + before.Height.ToString("0.#", CultureInfo.InvariantCulture)
                    + "; after: centre " + after.CenterPoint + " w " + after.Width.ToString("0.#", CultureInfo.InvariantCulture) + " h " + after.Height.ToString("0.#", CultureInfo.InvariantCulture));
                Check("R4 the view is centred on the room (R3 centre 4000,12000)", Math.Abs(after.CenterPoint.X - dcs.X) < 1 && Math.Abs(after.CenterPoint.Y - dcs.Y) < 1,
                    after.CenterPoint + " vs " + dcs);
                Check("R4 the view shows the whole room (R3 is 8000 x 10000)", after.Height >= 10000 - 1 && after.Height < 40000, "h " + after.Height);
            }

            // ---- R3 on screen (best effort): the main window is photographed with the highlight on and off; the number of
            // yellow pixels (the highlight colour) must differ. Another window over the CAD, or a CAD that draws on the GPU
            // where the copy cannot see it, makes the photo useless: then the result is only an INFO line, never a failure.
            if (window)
            {
                app.Select("R3");
                UpdateScreen(editor);
                for (int i = 0; i < 3; i++)
                    yield return true;
                int on = YellowPixels();
                string photoOn = _lastPhoto;
                session.ClearHighlight();
                UpdateScreen(editor);
                for (int i = 0; i < 3; i++)
                    yield return true;
                int off = YellowPixels();
                app.Select("R3");
                // The highlight must also survive a regen and a zoom away and back (transients are drawn by the CAD itself).
                RegenScreen(editor);
                for (int i = 0; i < 3; i++)
                    yield return true;
                int afterRegen = YellowPixels();
                app.Zoom("R4");
                UpdateScreen(editor);
                for (int i = 0; i < 3; i++)
                    yield return true;
                app.Zoom("R3");
                UpdateScreen(editor);
                for (int i = 0; i < 3; i++)
                    yield return true;
                int afterZoom = YellowPixels();
                Info("R3 screen check after regen: " + afterRegen + ", after zooming away and back: " + afterZoom);
                if (afterRegen >= 0 && afterZoom >= 0)
                {
                    Check("R3 the highlight is still on screen after a regen (yellow pixels " + afterRegen + ")", afterRegen - off > 50);
                    Check("R3 the highlight is still on screen after zooming to another room and back (yellow pixels " + afterZoom + ")", afterZoom - off > 50);
                }

                Info("R3 screen check: yellow pixels with the highlight " + on + ", without " + off + "; photo with:" + photoOn + " photo without:" + _lastPhoto);
                if (on >= 0 && off >= 0 && on - off > 50)
                    Check("R3 the highlight is visible on screen (yellow pixels with it: " + on + ", without: " + off + ")", true);
                else
                    Info("R3 screen check inconclusive (window covered, minimised or drawn by the GPU); see docs/MANUAL_TESTS.md");
            }

            // ---- R5: the button runs the hidden command (one undo group, in command context); R6: events and U
            // (accoreconsole: the script itself runs HVACREVIEWDO and U between the calls of this command, see run-acad-spike.ps1)
            int ran0 = ReviewActions.Ran;
            int modified0 = EventCount(session, "Modified");
            if (window) app.Palette.SimulateSelect(1); else app.Select("R2");
            Check("R5 the write buttons are enabled while the CAD is idle", !window || app.Palette.WriteEnabled);
            if (window) app.Palette.Press(app.Palette.ToggleButton); else app.ToggleKind("R2");
            for (int i = 0; i < 24 && ReviewActions.Ran == ran0; i++)
                yield return true;
            Check("R5 the button's queued write ran in the hidden command HVACREVIEWDO", ReviewActions.Ran == ran0 + 1, "ran " + (ReviewActions.Ran - ran0));
            Check("R5 CMDACTIVE was > 0 inside the command (command context)", ReviewActions.CmdActiveInside > 0, ReviewActions.CmdActiveInside.ToString());
            if (window)
            {
                Check("R5 the write buttons were grey while the command ran", ReviewActions.ButtonEnabledInside == false, Convert.ToString(ReviewActions.ButtonEnabledInside));
                for (int i = 0; i < 10 && !app.Palette.WriteEnabled; i++)
                    yield return true;
                Check("R5 the write buttons are enabled again after the command", app.Palette.WriteEnabled);
            }

            for (int i = 0; i < 24 && !(app.Session != null && app.Session.Model.Find("R2") != null && app.Session.Model.Find("R2").IsShaft); i++)
            {
                app.RefreshIfDirty(_headless);
                if (app.Session != null && app.Session.Model.Find("R2") != null && app.Session.Model.Find("R2").IsShaft)
                    break;
                yield return true;
            }

            session = app.Session;
            Check("R6 ObjectModified fired for the write and the list refreshed from it (not inside the handler)",
                EventCount(session, "Modified") > modified0 && session.Model.Find("R2").IsShaft, session.Model.Find("R2").Kind + " " + Counts(session));
            Check("R5 the palette list has the new type and summary", !window || (app.Palette.RowCount == 5 && app.Palette.SummaryText == "3 rooms, 2 shafts, 267.0 m2"),
                window ? app.Palette.SummaryText : "");

            RequestUndo(doc);
            for (int i = 0; i < 24 && !Refreshed(app, session, "R2", false); i++)
                yield return true;
            Check("R5 one U undid the whole write (the write is one undo group)", !session.Model.Find("R2").IsShaft, session.Model.Find("R2").Kind + " " + Counts(session));

            // E and U: an erase run as the hidden command, then U
            int ran1 = ReviewActions.Ran;
            int erased0 = EventCount(session, "Erased");
            app.Delete("R5");
            for (int i = 0; i < 24 && ReviewActions.Ran == ran1; i++)
                yield return true;
            for (int i = 0; i < 24 && !RoomCountIs(app, session, 4); i++)
                yield return true;
            Check("R6 ObjectErased fired and the row disappeared after the refresh", session.Model.Rooms.Count == 4 && EventCount(session, "Erased") > erased0, session.Model.Rooms.Count + " " + Counts(session));
            if (window) Check("R6 the palette list lost the row", app.Palette.RowCount == 4, app.Palette.RowCount.ToString());
            int unerased0 = EventCount(session, "Unerased") + EventCount(session, "Reappended");
            RequestUndo(doc);
            for (int i = 0; i < 24 && !RoomCountIs(app, session, 5); i++)
                yield return true;
            Check("R6 U brought the draft back: the events of the undo marked the list dirty and the row returned", session.Model.Rooms.Count == 5, session.Model.Rooms.Count + " " + Counts(session));
            Check("R6 the undo of the erase raised ObjectUnerased or ObjectReappended", EventCount(session, "Unerased") + EventCount(session, "Reappended") > unerased0, Counts(session));
            Info("R6 events seen: " + Counts(session));
            if (window) Check("R6 the palette list has the row again", app.Palette.RowCount == 5, app.Palette.RowCount.ToString());

            // rename: the Name cell of the list (a typed name), as the user does it
            int ran2 = ReviewActions.Ran;
            if (window) app.Palette.SimulateRename(app.Palette.IndexOf("R2"), "Renamed by HVACREVIEWDO"); else app.Rename("R2", "Renamed by HVACREVIEWDO");
            for (int i = 0; i < 24 && ReviewActions.Ran == ran2; i++)
                yield return true;
            for (int i = 0; i < 24 && !RenamedTo(app, "R2", "Renamed by HVACREVIEWDO"); i++)
                yield return true;
            Check("a typed name in the list is written to the draft's tag by the hidden command", RenamedTo(app, "R2", "Renamed by HVACREVIEWDO"), session.Model.Find("R2").Name);
            if (window) Check("the list shows the new name", app.Palette.NameOf("R2") == "Renamed by HVACREVIEWDO", app.Palette.NameOf("R2"));
            RequestUndo(doc);
            for (int i = 0; i < 24 && !RenamedTo(app, "R2", "Meeting"); i++)
                yield return true;
            Check("one U undid the rename", RenamedTo(app, "R2", "Meeting"), session.Model.Find("R2").Name);

            // ---- R7: select from the palette, so that the drawing shows the object selected
            string r7 = "ok";
            int selected = -1;
            try
            {
                selected = ImplySelect(editor, session.ObjectOf("R3"));
            }
            catch (System.Exception ex) { r7 = ex.GetType().Name + ": " + ex.Message; }
            Check("R7 SetImpliedSelection then SelectImplied returns the outline", r7 == "ok" && selected == 1, r7 + " count " + selected);
            Info("R7 grips on the selected outline can only be seen by a person: docs/MANUAL_TESTS.md");
            try { ClearImplied(editor); } catch (System.Exception) { }

            // ---- Commit as the button does it (queued write, hidden command), then U, then HVACREVIEW reopens
            int ran3 = ReviewActions.Ran;
            app.Session.ClearHighlight();
            if (window) app.Palette.Press(app.Palette.CommitButton); else app.Commit();
            for (int i = 0; i < 24 && ReviewActions.Ran == ran3; i++)
                yield return true;
            Check("Commit ran in the hidden command", ReviewActions.Ran == ran3 + 1, "ran " + (ReviewActions.Ran - ran3));
            Check("Commit: five rooms on HVAC-ROOM with the HVACAI_ROOM tag, no draft left", CountLayer(doc, RoomsSettings.RoomLayer) == 5 && CountLayer(doc, RoomsSettings.DraftLayer) == 0,
                CountLayer(doc, RoomsSettings.RoomLayer) + " rooms, " + CountLayer(doc, RoomsSettings.DraftLayer) + " drafts");
            Check("Commit: five labels on HVAC-ROOM-TEXT", CountLayer(doc, RoomsSettings.TextLayer) == 5, CountLayer(doc, RoomsSettings.TextLayer).ToString());
            Check("Commit ended the review (window hidden, nothing lit, session dropped)", app.Session == null && (!window || !app.Host.Visible) && app.Ended > 0,
                (app.Session == null ? "no session" : "session") + " ended " + app.Ended);
            RequestUndo(doc);
            for (int i = 0; i < 24 && !(CountLayer(doc, RoomsSettings.DraftLayer) == 5 && CountLayer(doc, RoomsSettings.RoomLayer) == 0); i++)
                yield return true;
            Check("one U undid the whole Commit: the drafts are back, no room, no label", CountLayer(doc, RoomsSettings.DraftLayer) == 5 && CountLayer(doc, RoomsSettings.RoomLayer) == 0
                && CountLayer(doc, RoomsSettings.TextLayer) == 0, CountLayer(doc, RoomsSettings.DraftLayer) + " drafts, " + CountLayer(doc, RoomsSettings.RoomLayer) + " rooms, " + CountLayer(doc, RoomsSettings.TextLayer) + " labels");
            app.Attach(doc);
            app.Session.Reload();
            Check("HVACREVIEW reopens the drafts after the undo of the commit", app.Session.Model.Rooms.Count == 5, app.Session.Model.Rooms.Count.ToString());
            if (window)
            {
                app.Open();
                for (int i = 0; i < 8 && !(app.Host.Visible && app.Palette.RowCount == 5); i++)
                    yield return true;
                Check("the window is shown again with the five rows", app.Host.Visible && app.Palette.RowCount == 5, app.Palette.RowCount.ToString());
            }

            // ---- Cancel as the button does it, then U
            session = app.Session;
            int ran4 = ReviewActions.Ran;
            if (window) app.Palette.Press(app.Palette.CancelButton); else app.Cancel();
            for (int i = 0; i < 24 && ReviewActions.Ran == ran4; i++)
                yield return true;
            Check("Cancel ran in the hidden command", ReviewActions.Ran == ran4 + 1, "ran " + (ReviewActions.Ran - ran4));
            Check("Cancel: no draft, nothing written as a room", CountLayer(doc, RoomsSettings.DraftLayer) == 0 && CountLayer(doc, RoomsSettings.RoomLayer) == 0 && CountLayer(doc, RoomsSettings.TextLayer) == 0,
                CountLayer(doc, RoomsSettings.DraftLayer) + " drafts, " + CountLayer(doc, RoomsSettings.RoomLayer) + " rooms");
            RequestUndo(doc);
            for (int i = 0; i < 24 && CountLayer(doc, RoomsSettings.DraftLayer) != 5; i++)
                yield return true;
            Check("one U undid the Cancel: the five drafts are back", CountLayer(doc, RoomsSettings.DraftLayer) == 5, CountLayer(doc, RoomsSettings.DraftLayer).ToString());
            app.Attach(doc);
            app.Session.Reload();
            session = app.Session;

            // ---- phase C3: the review context, the closed openings, the shaft without an X, "Add room" from a polyline and from -BOUNDARY
            foreach (bool step in C3Steps(doc, app, window))
                yield return step;
            session = app.Session;

            // ---- R8: another drawing is activated, and the window follows it
            if (window)
            {
                string second = Path.Combine(Path.GetTempPath(), "hvacreview_second_" + Guid.NewGuid().ToString("N") + ".dwg");
                string r8 = "ok";
                Document other = null;
                int act0 = app.Activated;
                try
                {
                    using (Database blank = new Database(true, true))
                        blank.SaveAs(second, DwgVersion.Current);
                    other = OpenDocument(second);
                }
                catch (System.Exception ex) { r8 = ex.GetType().Name + ": " + ex.Message; }
                Check("R8 a second drawing opens from the timer context", r8 == "ok" && other != null, r8);
                if (other != null)
                {
                    for (int i = 0; i < 24 && !(app.Session != null && app.Session.Document == other); i++)
                        yield return true;
                    Check("R8 DocumentActivated fired and the window follows the new drawing", app.Activated > act0 && app.Session != null && app.Session.Document == other,
                        "activated " + (app.Activated - act0));
                    Check("R8 the new drawing has no drafts (the first drawing's drafts are not shown)", app.Session != null && app.Session.Model.Rooms.Count == 0 && app.Palette.RowCount == 0,
                        app.Palette.RowCount.ToString());
                    string r8b = "ok";
                    try { ActivateDocument(doc); } catch (System.Exception ex) { r8b = ex.GetType().Name + ": " + ex.Message; }
                    Check("R8 the first drawing can be made active again", r8b == "ok", r8b);
                    for (int i = 0; i < 24 && !(app.Session != null && app.Session.Document == doc && app.Session.Model.Rooms.Count == 5); i++)
                        yield return true;
                    Check("R8 the window shows the first drawing's drafts again", app.Session != null && app.Session.Document == doc && app.Session.Model.Rooms.Count == 5,
                        app.Session == null ? "no session" : app.Session.Model.Rooms.Count + " rows " + app.Palette.RowCount);
                    int destroyed0 = app.Destroyed;
                    string r8c = "ok";
                    try { CloseDocument(other); } catch (System.Exception ex) { r8c = ex.GetType().Name + ": " + ex.Message; }
                    for (int i = 0; i < 24 && app.Destroyed == destroyed0; i++)
                        yield return true;
                    Check("R8 closing the other drawing fires DocumentToBeDestroyed and the window stays on the first drawing",
                        r8c == "ok" && app.Destroyed > destroyed0 && app.Session != null && app.Session.Document == doc, r8c + " destroyed " + (app.Destroyed - destroyed0));
                }

                try { File.Delete(second); } catch (System.Exception) { }
            }
            else
            {
                Info("R8 skipped: accoreconsole has one drawing");
            }

            // ---- phase D1: the window of HVACLOADUNITS (loads and units), after everything above
            foreach (bool step in D1Steps(doc, window))
                yield return step;

            if (window)
                app.Host.Hide();
            Info("log of the window code: " + string.Join(" | ", app.Log));
            Info("log of the loads and units window code: " + string.Join(" | ", LoadUnitsApp.Instance.Log));
        }

        // The W/m2 table of the D1 steps: written here so that the run needs no heat_load_table.json (the add-in is copied away from the repo).
        private const string D1Table =
            "{\"version\":1,\"note\":\"PLACEHOLDER table of the runtime test\",\"safety_factor\":1.1,\"types\":{"
            + "\"wc\":{\"w_per_m2\":0,\"cooled\":false,\"label_vi\":\"WC\",\"keywords\":[\"wc\"]},"
            + "\"shaft\":{\"w_per_m2\":0,\"cooled\":false,\"label_vi\":\"HKT\",\"keywords\":[\"shaft\"]},"
            + "\"office\":{\"w_per_m2\":180,\"cooled\":true,\"label_vi\":\"Van phong\",\"keywords\":[\"office\"]},"
            + "\"meeting\":{\"w_per_m2\":250,\"cooled\":true,\"label_vi\":\"Hop\",\"keywords\":[\"meeting\"]},"
            + "\"other\":{\"w_per_m2\":180,\"cooled\":true,\"label_vi\":\"Khac\",\"keywords\":[]}}}";

        private static int CountTagged(Document document, string app)
        {
            int n = 0;
            using (document.LockDocument())
            using (Transaction transaction = document.TransactionManager.StartOpenCloseTransaction())
            {
                BlockTable table = (BlockTable)transaction.GetObject(document.Database.BlockTableId, OpenMode.ForRead);
                BlockTableRecord model = (BlockTableRecord)transaction.GetObject(table[BlockTableRecord.ModelSpace], OpenMode.ForRead);
                foreach (ObjectId id in model)
                {
                    Entity entity = transaction.GetObject(id, OpenMode.ForRead) as Entity;
                    if (entity == null || entity.IsErased)
                        continue;
                    using (ResultBuffer buffer = entity.GetXDataForApplication(app))
                    {
                        if (buffer != null)
                            n++;
                    }
                }

                transaction.Commit();
            }

            return n;
        }

        // Phase D1 (docs/SIZING_REVIEW_PLAN.md, section 3.D): two rooms written as HVACROOMS writes them (an office and a WC), their draft
        // units placed by the code HVACLOADUNITS uses (no Python here), then the window code: rows and summary, a room and its units lit
        // by pointing or selecting, zoom, an edit of W/m2 run by the hidden command (the cell in a window, the session without one) that
        // swaps the unit, U, and Cancel. The headless script runs HVACREVIEWDO / U for the three waits below (run-acad-spike.ps1).
        private static IEnumerable<bool> D1Steps(Document doc, bool window)
        {
            Info("D1 begins at call " + _calls);
            Database db = doc.Database;
            LoadUnitsApp app = LoadUnitsApp.Instance;
            double[][] office = { new[] { 40000.0, 0 }, new[] { 46000.0, 0 }, new[] { 46000.0, 5000 }, new[] { 40000.0, 5000 } };
            double[][] wc = { new[] { 47000.0, 0 }, new[] { 50000.0, 0 }, new[] { 50000.0, 2000 }, new[] { 47000.0, 2000 } };
            using (doc.LockDocument())
            {
                int written, erased;
                RoomsWriter.Write(db, SymbolUtilityServices.GetBlockModelSpaceId(db),
                    new List<RoomItem> { Room("R1", "room", "Office", office, null), Room("R2", "room", "WC", wc, null) },
                    new RoomsSettings { TextHeight = 250 }, null, null, out written, out erased);
            }

            LoadUnitsEnvironment environment = new LoadUnitsEnvironment
            {
                Table = LoadCore.ParseTable(D1Table), Load = new LoadSettings(), Units = new UnitSettings()
            };
            List<ObjectId> ids = new List<ObjectId>();
            using (doc.LockDocument())
            using (Transaction transaction = doc.TransactionManager.StartOpenCloseTransaction())
            {
                BlockTable table = (BlockTable)transaction.GetObject(db.BlockTableId, OpenMode.ForRead);
                BlockTableRecord model = (BlockTableRecord)transaction.GetObject(table[BlockTableRecord.ModelSpace], OpenMode.ForRead);
                foreach (ObjectId id in model)
                {
                    Polyline polyline = transaction.GetObject(id, OpenMode.ForRead) as Polyline;
                    if (polyline != null && !polyline.IsErased && polyline.Layer == RoomsSettings.RoomLayer && polyline.GetPoint2dAt(0).X > 39000)
                        ids.Add(id);
                }

                transaction.Commit();
            }

            List<LoadRoomRef> rooms = LoadOperation.ReadRooms(doc.Database, ids);
            rooms.Sort((a, b) => string.Compare(a.Id, b.Id, StringComparison.Ordinal));
            Check("D1 fixture: two rooms with HVACROOMS data", rooms.Count == 2, rooms.Count.ToString());
            int units;
            using (doc.LockDocument())
                units = LoadUnitsOperation.WriteDrafts(doc, rooms, new[] { "office", "wc" }, environment, text => Info("D1 writer :: " + text.Replace("\n", " ")));
            // 30 m2 x 180 W/m2 x 1.1 = 5.94 kW: one 7.1 kW cassette (index 63). The WC is not cooled.
            Check("D1 one draft unit placed (office 5.94 kW), none for the WC", units == 1, units.ToString());
            Check("D1 the drafts are tagged: two rooms with HVACAI_LOADDRAFT, one unit with HVACAI_UNITDRAFT",
                CountTagged(doc, LoadUnitsTags.RoomDraftApp) == 2 && CountTagged(doc, LoadUnitsTags.UnitDraftApp) == 1,
                CountTagged(doc, LoadUnitsTags.RoomDraftApp) + " rooms, " + CountTagged(doc, LoadUnitsTags.UnitDraftApp) + " units");

            app.Attach(doc, environment);
            LoadUnitsSession session = app.Session;
            Check("D1 the session reads two rows and one unit back from the drawing", session != null && session.Model.Rows.Count == 2 && session.Model.UnitCount == 1,
                session == null ? "no session" : session.Model.Rows.Count + " rows, " + session.Model.UnitCount + " units");
            LoadUnitsRow r1 = session.Model.Find("R1");
            string summary = "2 rooms, 5.9 kW, 1 units";
            Check("D1 R1: office 180 W/m2, 5.94 kW, one unit of 7.1 kW", r1 != null && r1.Type == "office" && Math.Abs(r1.LoadKw - 5.94) < 1e-6
                && r1.Units.Count == 1 && r1.Units[0].Index == 63 && !r1.Units[0].Moved, r1 == null ? "none" : r1.Type + " " + r1.LoadKw + " " + r1.Units.Count);
            Check("D1 summary", session.Model.Summary() == summary, session.Model.Summary());
            Check("D1 the table is a placeholder and the window says so", session.Model.Placeholder && session.PlaceholderNote().Contains("PLACEHOLDER"));
            // B3 (docs/UNIT_BACKGAP_PLAN.md 3.2): hidden columns by name; room / flags / key never hidden, unknown text ignored
            HashSet<string> parsedHidden = LoadUnitsColumnSettings.Parse("junk\r\nhidden_columns= wall , GapAlong,room,flags,key,,unitkw\r\n");
            Check("B3 hidden columns parse", parsedHidden.Count == 3 && parsedHidden.Contains("wall") && parsedHidden.Contains("gapalong")
                && parsedHidden.Contains("unitkw") && !parsedHidden.Contains("room"), string.Join(",", parsedHidden));
            Check("B3 hidden columns serialize", LoadUnitsColumnSettings.Serialize(new[] { "wall", "room", "wall", "unitkw" }).Trim() == "hidden_columns=wall,unitkw",
                LoadUnitsColumnSettings.Serialize(new[] { "wall", "room", "wall", "unitkw" }));
            Check("B3 an empty or corrupt file hides nothing", LoadUnitsColumnSettings.Parse("").Count == 0 && LoadUnitsColumnSettings.Parse("\u0000=,=").Count == 0);
            string r1Key = r1.Key;

            if (window)
            {
                string text = app.Open();
                Check("D1 window created (" + app.HostKind + ")", app.Palette != null && app.HostKind != "none", text);
                Check("D1 palette control has a window handle", app.Palette.IsHandleCreated);
                Check("D1 list shows the two rows", app.Palette.RowCount == 2, app.Palette.RowCount.ToString());
                Check("D1 summary line", app.Palette.SummaryText == summary, app.Palette.SummaryText);
                Check("D1 the PLACEHOLDER note is shown", app.Palette.NoteText.Contains("PLACEHOLDER"), app.Palette.NoteText);
                Check("D1 R1 row: type office, 5.94 kW, model Auto, units 7.1 kW",
                    app.Palette.CellText("R1", LoadUnitsPalette.TypeColumn) == "office" && app.Palette.CellText("R1", LoadUnitsPalette.KwColumn) == "5.94"
                    && app.Palette.CellText("R1", LoadUnitsPalette.UnitsColumn) == "7.1 kW" && app.Palette.CellText("R1", LoadUnitsPalette.ModelColumn) == LoadUnitsPalette.Auto,
                    app.Palette.CellText("R1", LoadUnitsPalette.TypeColumn) + " " + app.Palette.CellText("R1", LoadUnitsPalette.KwColumn) + " "
                    + app.Palette.CellText("R1", LoadUnitsPalette.UnitsColumn));
                Check("D1 the WC row has no unit and its W/m2 shows a dash", app.Palette.CellText("R2", LoadUnitsPalette.UnitsColumn) == "-"
                    && app.Palette.CellText("R2", LoadUnitsPalette.WColumn) == "-", app.Palette.CellText("R2", LoadUnitsPalette.WColumn));
                Check("D1 the palette control has a real size", app.Palette.Width > 50 && app.Palette.Height > 50, app.Palette.Width + "x" + app.Palette.Height);
            }

            // pointing at or selecting a row lights the room AND its units
            Check("D1 precondition: nothing lit", session.HighlightCount == 0, session.HighlightCount.ToString());
            if (window)
            {
                app.Palette.SimulateHover(0);
                Check("D1 (event chain) hovering the row lights the room outline and the body of its unit (2 transients)", session.Hovered == r1Key && session.HighlightCount == 2,
                    session.Hovered + " " + session.HighlightCount);
            }
            else
            {
                app.Hover(r1Key);
                Check("D1 hovering a row lights the room outline and the body of its unit (2 transients)", session.Hovered == r1Key && session.HighlightCount == 2, session.HighlightCount.ToString());
            }

            app.Hover(null);
            Check("D1 leaving the list with no selection clears the highlight", session.HighlightCount == 0, session.HighlightCount.ToString());
            app.Hover(session.Model.Find("R2").Key);
            Check("D1 a room without a unit lights only its outline", session.HighlightCount == 1, session.HighlightCount.ToString());
            app.Hover(null);
            app.Select(r1Key);
            Check("D1 selecting a row lights it", session.Selected == r1Key && session.HighlightCount == 2, session.HighlightCount.ToString());
            if (window)
            {
                int implied = ImpliedCount(doc.Editor);
                Check("D1 selecting a row made the room and its unit the pickfirst set (grips)", implied == 2, "count " + implied);
            }

            string zoomError = "ok";
            try { app.Zoom(r1Key); } catch (System.Exception ex) { zoomError = ex.GetType().Name + ": " + ex.Message; }
            Check("D1 zoom to the room does not fail", zoomError == "ok", zoomError);
            if (window)
            {
                ViewTableRecord view = GetView(doc.Editor);
                Check("D1 the view is centred on the office (43000, 2500)", Math.Abs(view.CenterPoint.X - 43000) < 600 && Math.Abs(view.CenterPoint.Y - 2500) < 600,
                    view.CenterPoint.X + "," + view.CenterPoint.Y);
            }

            // an edit of W/m2 is a write: the hidden command (one undo group). 30 x 300 x 1.1 = 9.9 kW: 11.2 kW (index 100), swapped where it stands.
            int ran0 = ReviewActions.Ran;
            if (window)
            {
                app.Palette.SimulateSelect(0);
                app.Palette.SimulateEdit(0, LoadUnitsPalette.WColumn, "300");
            }
            else
                app.SetWm2(r1Key, 300);
            for (int i = 0; i < 24 && ReviewActions.Ran == ran0; i++)
                yield return true;
            Check("D1 the edit ran in the hidden command HVACREVIEWDO", ReviewActions.Ran == ran0 + 1, "ran " + (ReviewActions.Ran - ran0));
            Check("D1 CMDACTIVE was > 0 inside the command", ReviewActions.CmdActiveInside > 0, ReviewActions.CmdActiveInside.ToString());
            session = app.Session;
            for (int i = 0; i < 24 && !D1UnitIs(app, 100); i++)
                yield return true;

            r1 = session.Model.Find("R1");
            Check("D1 the room's load is 9.9 kW at 300 W/m2 and its unit is the 11.2 kW cassette (index 100), swapped in place",
                Math.Abs(r1.LoadKw - 9.9) < 1e-6 && r1.WOverride == 300 && r1.Units.Count == 1 && r1.Units[0].Index == 100 && !r1.Units[0].Moved,
                r1.LoadKw + " " + r1.WOverride + " " + r1.Units.Count + " " + (r1.Units.Count > 0 ? r1.Units[0].Index.ToString() : ""));
            Check("D1 the summary follows (9.9 kW)", session.Model.Summary() == "2 rooms, 9.9 kW, 1 units", session.Model.Summary());
            if (window)
                Check("D1 the list shows 300 and 11.2 kW", app.Palette.CellText("R1", LoadUnitsPalette.WColumn) == "300" && app.Palette.CellText("R1", LoadUnitsPalette.UnitsColumn) == "11.2 kW",
                    app.Palette.CellText("R1", LoadUnitsPalette.WColumn) + " " + app.Palette.CellText("R1", LoadUnitsPalette.UnitsColumn));

            RequestUndo(doc);
            for (int i = 0; i < 24 && !D1UnitIs(app, 63); i++)
                yield return true;

            r1 = session.Model.Find("R1");
            Check("D1 one U undid the whole edit (tag and unit): 180 W/m2 and the 7.1 kW cassette again",
                r1 != null && r1.WOverride == null && r1.Units.Count == 1 && r1.Units[0].Index == 63, r1 == null ? "no row" : r1.WOverride + " " + r1.Units.Count);

            // Multi-row edit (T114): two more offices (R3, R4); Wall 500 typed in R1 with R1-R4 selected goes to the three office rows in ONE
            // write (one HVACREVIEWDO), the WC row (read-only cell) is skipped and counted; one U undoes all three.
            foreach (bool step in D1MultiEditSteps(doc, app, environment, window))
                yield return step;

            // Cancel erases the draft units and the draft tags and writes nothing
            int ran1 = ReviewActions.Ran;
            int ended0 = app.Ended;
            if (window) app.Palette.Press(app.Palette.CancelButton); else app.Cancel();
            for (int i = 0; i < 24 && ReviewActions.Ran == ran1; i++)
                yield return true;
            Check("D1 Cancel ran in the hidden command", ReviewActions.Ran == ran1 + 1, "ran " + (ReviewActions.Ran - ran1));
            Check("D1 Cancel: no draft unit and no draft tag is left, nothing is written as a load",
                CountTagged(doc, LoadUnitsTags.UnitDraftApp) == 0 && CountTagged(doc, LoadUnitsTags.RoomDraftApp) == 0 && CountTagged(doc, LoadSettings.XDataApp) == 0,
                CountTagged(doc, LoadUnitsTags.UnitDraftApp) + " units, " + CountTagged(doc, LoadUnitsTags.RoomDraftApp) + " rooms, " + CountTagged(doc, LoadSettings.XDataApp) + " loads");
            Check("D1 Cancel ended the review (session dropped, window hidden)", app.Session == null && app.Ended > ended0 && (!window || !app.WindowVisible),
                "ended " + (app.Ended - ended0));
        }

        private static readonly string[] D1MultiIds = { "R1", "R3", "R4" };

        private static IEnumerable<bool> D1MultiEditSteps(Document doc, LoadUnitsApp app, LoadUnitsEnvironment environment, bool window)
        {
            Database db = doc.Database;
            double[][] office3 = { new[] { 51000.0, 0 }, new[] { 57000.0, 0 }, new[] { 57000.0, 5000 }, new[] { 51000.0, 5000 } };
            double[][] office4 = { new[] { 58000.0, 0 }, new[] { 64000.0, 0 }, new[] { 64000.0, 5000 }, new[] { 58000.0, 5000 } };
            using (doc.LockDocument())
            {
                int written, erased;
                RoomsWriter.Write(db, SymbolUtilityServices.GetBlockModelSpaceId(db),
                    new List<RoomItem> { Room("R3", "room", "Office 3", office3, null), Room("R4", "room", "Office 4", office4, null) },
                    new RoomsSettings { TextHeight = 250 }, null, null, out written, out erased);
            }

            List<ObjectId> ids = new List<ObjectId>();
            using (doc.LockDocument())
            using (Transaction transaction = doc.TransactionManager.StartOpenCloseTransaction())
            {
                BlockTable table = (BlockTable)transaction.GetObject(db.BlockTableId, OpenMode.ForRead);
                BlockTableRecord model = (BlockTableRecord)transaction.GetObject(table[BlockTableRecord.ModelSpace], OpenMode.ForRead);
                foreach (ObjectId id in model)
                {
                    Polyline polyline = transaction.GetObject(id, OpenMode.ForRead) as Polyline;
                    if (polyline != null && !polyline.IsErased && polyline.Layer == RoomsSettings.RoomLayer && polyline.GetPoint2dAt(0).X > 50500)
                        ids.Add(id);
                }

                transaction.Commit();
            }

            List<LoadRoomRef> rooms = LoadOperation.ReadRooms(db, ids);
            rooms.Sort((a, b) => string.Compare(a.Id, b.Id, StringComparison.Ordinal));
            using (doc.LockDocument())
                LoadUnitsOperation.WriteDrafts(doc, rooms, new[] { "office", "office" }, environment, text => Info("D1 multi writer :: " + text.Replace("\n", " ")));
            app.Refresh();
            LoadUnitsSession session = app.Session;
            Check("D1 multi fixture: four rows (R1-R4), no Wall set", session != null && session.Model.Rows.Count == 4 && D1WallsAre(app, null),
                session == null ? "no session" : session.Model.Rows.Count + " rows");
            if (session == null)
                yield break;

            int ran = ReviewActions.Ran;
            if (window)
            {
                List<int> selected = new List<int> { app.Palette.IndexOf("R1"), app.Palette.IndexOf("R2"), app.Palette.IndexOf("R3"), app.Palette.IndexOf("R4") };
                Check("D1 multi: the list shows the four rows", app.Palette.RowCount == 4 && !selected.Contains(-1), app.Palette.RowCount.ToString());
                if (selected.Contains(-1))
                    yield break;
                app.Palette.SimulateMultiEdit(selected, selected[0], LoadUnitsPalette.WallColumn, "500");
                Check("D1 multi: the status says 3 rows edited and the read-only WC row skipped", app.Palette.StatusText.StartsWith("Edited 3 rows, skipped 1",
                    StringComparison.Ordinal), app.Palette.StatusText);
            }
            else
            {
                // no window here: the batch of the window code, with the three office rows (the read-only skip is the window's, checked on ZWCAD)
                int planned, refused;
                string reason;
                bool queued = app.Batch(() =>
                {
                    foreach (string id in D1MultiIds)
                        app.SetWall(session.Model.Find(id).Key, 500);
                }, out planned, out refused, out reason);
                Check("D1 multi: three edits planned into one queued write", queued && planned == 3 && refused == 0,
                    queued + " " + planned + " " + refused + " " + reason);
            }

            for (int i = 0; i < 24 && ReviewActions.Ran == ran; i++)
                yield return true;
            Check("D1 multi: the batch ran as ONE write of the hidden command HVACREVIEWDO", ReviewActions.Ran == ran + 1, "ran " + (ReviewActions.Ran - ran));
            for (int i = 0; i < 24 && !D1WallsAre(app, 500); i++)
                yield return true;
            LoadUnitsRow wc = app.Session == null ? null : app.Session.Model.Find("R2");
            Check("D1 multi: R1, R3 and R4 have Wall 500, the WC row is unchanged", D1WallsAre(app, 500) && wc != null && wc.WallMm == null, D1Walls(app));
            if (window)
                Check("D1 multi: the four rows stay selected after the list was filled again", app.Palette.SelectedCount == 4, app.Palette.SelectedCount.ToString());

            RequestUndo(doc);
            for (int i = 0; i < 24 && !D1WallsAre(app, null); i++)
                yield return true;
            Check("D1 multi: one U undid the whole multi-row edit (Wall empty on R1, R3 and R4)", D1WallsAre(app, null), D1Walls(app));
        }

        private static bool D1WallsAre(LoadUnitsApp app, double? mm)
        {
            app.RefreshIfDirty(_headless);
            if (app.Session == null)
                return false;
            foreach (string id in D1MultiIds)
            {
                LoadUnitsRow row = app.Session.Model.Find(id);
                if (row == null || row.WallMm != mm)
                    return false;
            }

            return true;
        }

        private static string D1Walls(LoadUnitsApp app)
        {
            if (app.Session == null)
                return "no session";
            return string.Join(", ", app.Session.Model.Rows.Select(r => r.Id + "=" + (r.WallMm.HasValue ? r.WallMm.Value.ToString(CultureInfo.InvariantCulture) : "-")));
        }

        // The list is refreshed from the drawing first (database events only mark it dirty), then R1 has one unit of that Daikin index.
        private static bool D1UnitIs(LoadUnitsApp app, int index)
        {
            app.RefreshIfDirty(_headless);
            LoadUnitsRow row = app.Session == null ? null : app.Session.Model.Find("R1");
            return row != null && row.Units.Count == 1 && row.Units[0].Index == index;
        }

        // Phase C3 (docs/SIZING_REVIEW_PLAN.md): a review written with its context (as HVACROOMS does): two rooms, a shaft found by its
        // text (no X) and one with an X, two closed openings. The headless script runs HVACREVIEWDO / U for the five waits below.
        private static IEnumerable<bool> C3Steps(Document doc, ReviewApp app, bool window)
        {
            using (doc.LockDocument())
            {
                RoomsReviewSession.EraseObjects(doc, RoomsReviewSession.FindDrafts(doc));
                C3Fixture(doc);
            }

            app.Attach(doc);
            app.Session.Reload();
            RoomsReviewSession session = app.Session;
            ReviewContext context = session.Context;
            Check("C3 the review context is read back from the drawing", context != null && context.WallLayers.Count == 1 && context.WallLayers[0] == "C3-WALL"
                && context.Bridges.Count == 2 && context.Originals.Count == 4,
                context == null ? "none" : context.WallLayers.Count + " layers, " + context.Bridges.Count + " bridges, " + context.Originals.Count + " originals");
            Check("C3 four drafts", session.Model.Rooms.Count == 4, session.Model.Rooms.Count.ToString());
            Check("C3 the shaft found by its text has the flag 'shaft without an X mark'", ReviewModel.FlagText(session.Model.Find("R3")).Contains(ReviewFlags.ShaftWithoutX),
                ReviewModel.FlagText(session.Model.Find("R3")));
            Check("C3 the shaft with an X has no flag", ReviewModel.FlagText(session.Model.Find("R4")).Length == 0, ReviewModel.FlagText(session.Model.Find("R4")));

            string shown = "ok";
            try
            {
                app.ShowBridges(true);
            }
            catch (System.Exception ex) { shown = ex.GetType().Name + ": " + ex.Message; }
            Check("C3 the two closed openings are drawn (transients, red dashes)", shown == "ok" && session.BridgesShown == 2, shown + " " + session.BridgesShown);
            if (window)
            {
                app.Palette.SetBridgesTicked(false);
                Check("C3 untick 'Show closed openings' hides them", session.BridgesShown == 0, session.BridgesShown.ToString());
                app.Palette.SetBridgesTicked(true);
                Check("C3 tick it again shows them", session.BridgesShown == 2, session.BridgesShown.ToString());
            }
            else
            {
                app.ShowBridges(false);
                Check("C3 hiding the openings clears them", session.BridgesShown == 0, session.BridgesShown.ToString());
                app.ShowBridges(true);
            }

            // "Add room", option Polyline: a closed polyline on another layer is copied as a row (the polyline stays).
            using (doc.LockDocument())
                C3Geometry(doc);
            int ran0 = ReviewActions.Ran;
            app.Edit(new ReviewOp { Op = "add_from_polyline", X = 32000, Y = 1500 });
            for (int i = 0; i < 24 && ReviewActions.Ran == ran0; i++)
                yield return true;
            for (int i = 0; i < 24 && !RoomCountIs(app, session, 5); i++)
                yield return true;
            // docs/ROOM_ORDER_PLAN.md: a new row takes the next free number of its floor (no longer U1); it is the only row of the user.
            DraftRoom copied = session.Model.Rooms.FirstOrDefault(r => r.Source == DraftRoom.SourceUser);
            Check("C3 add from a polyline: a row of the user, 12 m2", copied != null && copied.Source == DraftRoom.SourceUser && Math.Abs(copied.AreaM2 - 12.0) < 0.01,
                copied == null ? "missing " + session.Model.Rooms.Count : copied.Source + " " + copied.AreaM2);
            Check("C3 the source polyline stays on its layer", CountLayer(doc, "C3-AREA") == 1, CountLayer(doc, "C3-AREA").ToString());
            Check("C3 a point inside a row is found (Add room refuses it)", session.RowAt(2000, 3000) == "R1", Convert.ToString(session.RowAt(2000, 3000)));

            // "Add room" with a point: -BOUNDARY through Editor.Command inside the hidden command.
            string zoom = "ok";
            try
            {
                app.Zoom(copied == null ? "" : copied.Id);
            }
            catch (System.Exception ex) { zoom = ex.GetType().Name + ": " + ex.Message; }
            int before = CountAll(doc);
            int ran1 = ReviewActions.Ran;
            app.Edit(new ReviewOp { Op = "add_boundary", X = 34350, Y = 750 });
            for (int i = 0; i < 24 && ReviewActions.Ran == ran1; i++)
                yield return true;
            if (!window)
            {
                // accoreconsole has no BOUNDARY command (-BOUNDARY ends at once there), so only the refusal is checked headless; the real
                // trace is checked in the ZWCAD palette suite and by hand (docs/MANUAL_TESTS.md).
                Check("C3 add with a point where -BOUNDARY finds nothing: no row, nothing written (zoom " + zoom + ")", RoomCountIs(app, session, 5) && CountAll(doc) == before,
                    session.Model.Rooms.Count + " rows, " + (CountAll(doc) - before));
                Info("R10 -BOUNDARY is not available in accoreconsole: the traced room is checked in the ZWCAD palette suite and by hand");
            }
            else
            {
                for (int i = 0; i < 24 && !RoomCountIs(app, session, 6); i++)
                    yield return true;
                DraftRoom traced = session.Model.Rooms.FirstOrDefault(r => r.Source == DraftRoom.SourceUser && copied != null && r.Id != copied.Id);
                Check("C3 add with a point: -BOUNDARY traced the 0.5 x 0.5 m box as a second row of the user (zoom " + zoom + ")",
                    traced != null && traced.Source == DraftRoom.SourceUser && Math.Abs(traced.AreaM2 - 0.25) < 0.01,
                    traced == null ? "missing; rows " + session.Model.Rooms.Count + "; log " + string.Join(" | ", app.Log) : traced.AreaM2.ToString(CultureInfo.InvariantCulture));
                Check("C3 nothing that -BOUNDARY made is left: one object more (the draft)", CountAll(doc) == before + 1, (CountAll(doc) - before).ToString());
                RequestUndo(doc);
                for (int i = 0; i < 24 && !RoomCountIs(app, session, 5); i++)
                    yield return true;
                Check("C3 one U undid the boundary add", session.Model.Rooms.All(r => r.Source != DraftRoom.SourceUser || (copied != null && r.Id == copied.Id)) && CountAll(doc) == before, session.Model.Rooms.Count + " rows, " + (CountAll(doc) - before));
            }

            // Commit removes the context; U brings it back with the drafts.
            int ran2 = ReviewActions.Ran;
            session.ClearHighlight();
            if (window) app.Palette.Press(app.Palette.CommitButton); else app.Commit();
            for (int i = 0; i < 24 && ReviewActions.Ran == ran2; i++)
                yield return true;
            Check("C3 Commit wrote the five rows and removed the review context", CountLayer(doc, RoomsSettings.DraftLayer) == 0 && CountLayer(doc, RoomsSettings.RoomLayer) == 5
                && ContextOf(doc) == null, CountLayer(doc, RoomsSettings.RoomLayer) + " rooms, context " + (ContextOf(doc) != null));
            RequestUndo(doc);
            for (int i = 0; i < 24 && CountLayer(doc, RoomsSettings.DraftLayer) != 5; i++)
                yield return true;
            ReviewContext back = ContextOf(doc);
            Check("C3 one U brought the drafts and the context back", CountLayer(doc, RoomsSettings.DraftLayer) == 5 && back != null && back.Originals.Count == 4,
                CountLayer(doc, RoomsSettings.DraftLayer) + " drafts, context " + (back == null ? "none" : back.Originals.Count.ToString()));
            app.Attach(doc);
            app.Session.Reload();
        }

        private static void C3Fixture(Document document)
        {
            double[][][] shapes =
            {
                new[] { new[] { 0.0, 0 }, new[] { 4900.0, 0 }, new[] { 4900.0, 6000 }, new[] { 0.0, 6000 } },
                new[] { new[] { 5100.0, 0 }, new[] { 10000.0, 0 }, new[] { 10000.0, 6000 }, new[] { 5100.0, 6000 } },
                new[] { new[] { 0.0, 6000 }, new[] { 1400.0, 6000 }, new[] { 1400.0, 7400 }, new[] { 0.0, 7400 } },
                new[] { new[] { 2000.0, 6000 }, new[] { 3400.0, 6000 }, new[] { 3400.0, 7400 }, new[] { 2000.0, 7400 } },
            };
            string[] names = { "Room A", "Room B", "HKT", "" };
            bool?[] marks = { false, false, false, true };
            List<RoomItem> rooms = new List<RoomItem>();
            for (int i = 0; i < shapes.Length; i++)
            {
                RoomItem room = Room("R" + (i + 1), i >= 2 ? "shaft" : "room", names[i], shapes[i], null);
                room.XMark = marks[i];
                rooms.Add(room);
            }

            RoomsSettings settings = new RoomsSettings { TextHeight = 250, WallLayers = new List<string> { "C3-WALL" } };
            ReviewContext context = ReviewContext.From(settings, new[] { new[] { 4900.0, 2500, 4900, 3400 }, new[] { 5100.0, 2500, 5100, 3400 } });
            double[][] region = { new[] { -1000.0, -1000 }, new[] { 36000.0, -1000 }, new[] { 36000.0, 9000 }, new[] { -1000.0, 9000 } };
            Database db = document.Database;
            RoomsWriter.WriteDrafts(db, SymbolUtilityServices.GetBlockModelSpaceId(db), rooms, settings, region, context, null);
        }

        // A closed polyline on C3-AREA (copied by "Add room", Polyline) and a 0.5 x 0.5 m box of lines on C3-WALL beside it (-BOUNDARY).
        private static void C3Geometry(Document document)
        {
            Database db = document.Database;
            using (Transaction transaction = db.TransactionManager.StartTransaction())
            {
                LayerTable layers = (LayerTable)transaction.GetObject(db.LayerTableId, OpenMode.ForWrite);
                foreach (string name in new[] { "C3-AREA", "C3-WALL" })
                {
                    if (layers.Has(name))
                        continue;
                    LayerTableRecord record = new LayerTableRecord { Name = name };
                    layers.Add(record);
                    transaction.AddNewlyCreatedDBObject(record, true);
                }

                BlockTableRecord model = (BlockTableRecord)transaction.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(db), OpenMode.ForWrite);
                Polyline area = new Polyline();
                area.SetDatabaseDefaults(db);
                double[,] corners = { { 30000, 0 }, { 34000, 0 }, { 34000, 3000 }, { 30000, 3000 } };
                for (int i = 0; i < 4; i++)
                    area.AddVertexAt(i, new Point2d(corners[i, 0], corners[i, 1]), 0, 0, 0);
                area.Closed = true;
                area.Layer = "C3-AREA";
                model.AppendEntity(area);
                transaction.AddNewlyCreatedDBObject(area, true);
                double[,] box = { { 34100, 500 }, { 34600, 500 }, { 34600, 1000 }, { 34100, 1000 } };
                for (int i = 0; i < 4; i++)
                {
                    Line line = new Line(new Point3d(box[i, 0], box[i, 1], 0), new Point3d(box[(i + 1) % 4, 0], box[(i + 1) % 4, 1], 0));
                    line.SetDatabaseDefaults(db);
                    line.Layer = "C3-WALL";
                    model.AppendEntity(line);
                    transaction.AddNewlyCreatedDBObject(line, true);
                }

                transaction.Commit();
            }
        }

        private static ReviewContext ContextOf(Document document)
        {
            using (document.LockDocument())
            using (Transaction transaction = document.TransactionManager.StartOpenCloseTransaction())
            {
                ReviewContext context = RoomsWriter.ReadContext(transaction, document.Database);
                transaction.Commit();
                return context;
            }
        }

        private static int CountAll(Document document)
        {
            int n = 0;
            using (document.LockDocument())
            using (Transaction transaction = document.TransactionManager.StartOpenCloseTransaction())
            {
                BlockTable table = (BlockTable)transaction.GetObject(document.Database.BlockTableId, OpenMode.ForRead);
                BlockTableRecord model = (BlockTableRecord)transaction.GetObject(table[BlockTableRecord.ModelSpace], OpenMode.ForRead);
                foreach (ObjectId id in model)
                {
                    DBObject item = transaction.GetObject(id, OpenMode.ForRead);
                    if (!item.IsErased)
                        n++;
                }

                transaction.Commit();
            }

            return n;
        }

        private static int CountLayer(Document document, string layer)
        {
            int n = 0;
            using (document.LockDocument())
            using (Transaction transaction = document.TransactionManager.StartOpenCloseTransaction())
            {
                BlockTable table = (BlockTable)transaction.GetObject(document.Database.BlockTableId, OpenMode.ForRead);
                BlockTableRecord model = (BlockTableRecord)transaction.GetObject(table[BlockTableRecord.ModelSpace], OpenMode.ForRead);
                foreach (ObjectId id in model)
                {
                    Entity entity = transaction.GetObject(id, OpenMode.ForRead) as Entity;
                    if (entity != null && !entity.IsErased && string.Equals(entity.Layer, layer, StringComparison.OrdinalIgnoreCase))
                        n++;
                }

                transaction.Commit();
            }

            return n;
        }

        private static bool RenamedTo(ReviewApp app, string id, string name)
        {
            app.RefreshIfDirty(_headless);
            DraftRoom room = app.Session == null ? null : app.Session.Model.Find(id);
            return room != null && room.Name == name;
        }

        private static bool Refreshed(ReviewApp app, RoomsReviewSession session, string id, bool shaft)
        {
            app.RefreshIfDirty(_headless);
            DraftRoom room = session.Model.Find(id);
            return room != null && room.IsShaft == shaft;
        }

        private static bool RoomCountIs(ReviewApp app, RoomsReviewSession session, int count)
        {
            app.RefreshIfDirty(_headless);
            return session.Model.Rooms.Count == count;
        }

        private static int EventCount(RoomsReviewSession session, string name)
        {
            int n;
            session.Events.TryGetValue(name, out n);
            return n;
        }

        // The window code sends "_.U " when the CAD is idle; accoreconsole runs a queued string only after the script has
        // ended, so there the script itself has the U line.
        private static void RequestUndo(Document document)
        {
            if (!_headless)
                document.SendStringToExecute("_.U ", true, false, false);
        }

        private static string Counts(RoomsReviewSession session)
        {
            return string.Join(", ", session.Events.OrderBy(p => p.Key).Select(p => p.Key + "=" + p.Value));
        }

        // Each call that may be missing in a host without the full editor (accoreconsole) sits in its own method, so that
        // the JIT compiles it only when it is reached and a failure points at it.
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private static string RegenScreen(Editor editor)
        {
            try { editor.Regen(); editor.UpdateScreen(); return "ok"; } catch (System.Exception ex) { return ex.GetType().Name + ": " + ex.Message; }
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private static ViewTableRecord GetView(Editor editor)
        {
            return editor.GetCurrentView();
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private static int ImpliedCount(Editor editor)
        {
            PromptSelectionResult result = editor.SelectImplied();
            return result.Status == PromptStatus.OK ? result.Value.Count : 0;
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private static int ImplySelect(Editor editor, ObjectId id)
        {
            editor.SetImpliedSelection(new[] { id });
            PromptSelectionResult result = editor.SelectImplied();
            return result.Status == PromptStatus.OK ? result.Value.Count : 0;
        }


        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private static Document OpenDocument(string path)
        {
            return AcApp.DocumentManager.Open(path, false);
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private static void ActivateDocument(Document document)
        {
            AcApp.DocumentManager.MdiActiveDocument = document;
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private static void CloseDocument(Document document)
        {
            document.CloseAndDiscard();
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private static void ClearImplied(Editor editor)
        {
            editor.SetImpliedSelection(new ObjectId[0]);
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private static void UpdateScreen(Editor editor)
        {
            editor.UpdateScreen();
        }

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        private struct NativeRect { public int Left, Top, Right, Bottom; }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr window, out NativeRect rect);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool PrintWindow(IntPtr window, IntPtr deviceContext, uint flags);

        private static string _lastPhoto = "";

        /// <summary>Yellow pixels in a picture of this process's main window, or -1 when it cannot be taken. The window is
        /// copied with PrintWindow (works when another window covers it), and from the screen if that gives a flat picture.</summary>
        private static int YellowPixels()
        {
            _lastPhoto = "";
            try
            {
                IntPtr handle = System.Diagnostics.Process.GetCurrentProcess().MainWindowHandle;
                NativeRect rect;
                if (handle == IntPtr.Zero || !GetWindowRect(handle, out rect))
                    return -1;
                int width = rect.Right - rect.Left, height = rect.Bottom - rect.Top;
                if (width < 300 || height < 300)
                    return -1;
                int best = -1;
                for (int method = 0; method < 2; method++)
                {
                    using (System.Drawing.Bitmap bitmap = new System.Drawing.Bitmap(width, height, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
                    {
                        using (System.Drawing.Graphics graphics = System.Drawing.Graphics.FromImage(bitmap))
                        {
                            if (method == 0)
                            {
                                IntPtr dc = graphics.GetHdc();
                                try { PrintWindow(handle, dc, 2); } finally { graphics.ReleaseHdc(dc); }
                            }
                            else
                            {
                                graphics.CopyFromScreen(rect.Left, rect.Top, 0, 0, new System.Drawing.Size(width, height));
                            }
                        }

                        System.Drawing.Imaging.BitmapData data = bitmap.LockBits(new System.Drawing.Rectangle(0, 0, width, height),
                            System.Drawing.Imaging.ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
                        try
                        {
                            byte[] bytes = new byte[Math.Abs(data.Stride) * height];
                            System.Runtime.InteropServices.Marshal.Copy(data.Scan0, bytes, 0, bytes.Length);
                            int yellow = 0;
                            HashSet<int> colours = new HashSet<int>();
                            for (int i = 0; i + 3 < bytes.Length; i += 4)
                            {
                                if (bytes[i + 2] > 200 && bytes[i + 1] > 200 && bytes[i] < 80)   // BGRA: R and G high, B low
                                    yellow++;
                                if (colours.Count < 5000)
                                    colours.Add((bytes[i + 2] << 16) | (bytes[i + 1] << 8) | bytes[i]);
                            }

                            _lastPhoto += (method == 0 ? " PrintWindow " : " screen ") + width + "x" + height + " colours " + colours.Count + " yellow " + yellow + ";";
                            // A picture with a few hundred colours is a real drawing window; a flat one is not.
                            if (colours.Count >= 200)
                                return yellow;
                        }
                        finally
                        {
                            bitmap.UnlockBits(data);
                        }
                    }
                }

                return best;
            }
            catch (System.Exception ex)
            {
                _lastPhoto += " error " + ex.Message;
                return -1;
            }
        }
    }
}
