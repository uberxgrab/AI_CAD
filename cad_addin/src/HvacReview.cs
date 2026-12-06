using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Runtime;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Application;
using HvacAiCadAddin.Commands;
using HvacAiCadAddin.Review;
using HvacAiCadAddin.Rooms;

namespace HvacAiCadAddin.Commands
{
    // The room review window (phase C1 of docs/SIZING_REVIEW_PLAN.md). HVACROOMS writes the rooms it found as DRAFTS (closed
    // polylines on HVAC-ROOM-DRAFT, tagged HVACAI_ROOMDRAFT) and opens this window; the drawing keeps the state, the window
    // is only a view of it. Pointing at a row (or selecting it) lights the outline up with a transient, double-click zooms to
    // it, selecting a row makes the outline the pickfirst set (grips), the buttons rename / switch room and shaft / delete
    // (each one runs as the hidden command HVACREVIEWDO: one undo group in command context, like HVACAIRUN of the AI bridge)
    // and Commit writes the usual HVACROOMS result in one undo group, Cancel erases the drafts.
    // Phase C3: the openings Python closed are drawn as red dashes ("Show closed openings"), "Add room..." adds a row from the
    // boundary around a picked point (-BOUNDARY) or from a closed polyline, and "Recompute from walls" runs arch_rooms.py again on
    // the same area (after lines on HVAC-ROOM-SPLIT), keeping the rows the user added or changed.
    //
    //   HVACREVIEW      opens the window for the drafts of the active drawing (after [x], a restart, or a U of the commit)
    //   HVACREVIEWDO    hidden: runs what the window queued (typed by hand it does nothing)
    //   HVACREVIEWTEST  test mode only (HVACAI_TEST=1): the runtime checks of the window, see ReviewRuntimeTest
    public class HvacReviewCommands
    {
        [CommandMethod("HVACREVIEW", CommandFlags.UsePickSet)]
        public void Review()
        {
            Document document = AcApp.DocumentManager.MdiActiveDocument;
            if (document == null)
                return;

            try
            {
                Editor editor = document.Editor;
                List<ObjectId> reopen = new List<ObjectId>();
                PromptSelectionResult implied = editor.SelectImplied();
                if (implied.Status == PromptStatus.OK && implied.Value != null)
                    reopen = CommittedRooms(document.Database, implied.Value.GetObjectIds());

                // O5 of docs/ROOM_ORDER_PLAN.md: the layer of the floor frames exists, so the user only draws on it.
                RoomsWriter.EnsureFloorLayer(document.Database);
                ReviewApp app = ReviewApp.Instance;
                app.Attach(document);
                app.Session.Reload();
                if (reopen.Count == 0 && app.Session.Model.Rooms.Count == 0)
                {
                    PromptSelectionOptions options = new PromptSelectionOptions { MessageForAdding = "\nSelect committed rooms to reopen: " };
                    SelectionFilter filter = new SelectionFilter(new[]
                    {
                        new TypedValue((int)DxfCode.LayerName, RoomsSettings.RoomLayer),
                        new TypedValue((int)DxfCode.ExtendedDataRegAppName, RoomsSettings.XDataApp)
                    });
                    PromptSelectionResult picked = editor.GetSelection(options, filter);
                    if (picked.Status == PromptStatus.OK && picked.Value != null)
                        reopen = CommittedRooms(document.Database, picked.Value.GetObjectIds());
                }

                if (reopen.Count > 0)
                {
                    int done = RoomsWriter.ReopenRooms(document.Database, reopen, app.Session.Model.TextHeight);
                    app.Session.Reload();
                    editor.WriteMessage("\nReopened " + done + " committed rooms as drafts on " + RoomsSettings.DraftLayer + ".");
                }

                if (app.Session.Model.Rooms.Count == 0)
                {
                    document.Editor.WriteMessage("\nNo HVACROOMS drafts on " + RoomsSettings.DraftLayer + " in this drawing. Run HVACROOMS first.");
                    return;
                }

                document.Editor.WriteMessage("\n" + app.Open());
            }
            catch (System.Exception ex)
            {
                document.Editor.WriteMessage("\nHVACREVIEW stopped: " + ex.Message);
            }
        }

        // Closed polylines on HVAC-ROOM with HVACAI_ROOM data among the ids (the ones HVACREVIEW can reopen).
        internal static List<ObjectId> CommittedRooms(Database db, IEnumerable<ObjectId> ids)
        {
            List<ObjectId> result = new List<ObjectId>();
            using (Transaction transaction = db.TransactionManager.StartOpenCloseTransaction())
            {
                foreach (ObjectId id in ids)
                {
                    Polyline polyline = transaction.GetObject(id, OpenMode.ForRead) as Polyline;
                    if (polyline == null || polyline.IsErased || !polyline.Closed
                        || !string.Equals(polyline.Layer, RoomsSettings.RoomLayer, StringComparison.OrdinalIgnoreCase))
                        continue;
                    using (ResultBuffer xdata = polyline.GetXDataForApplication(RoomsSettings.XDataApp))
                    {
                        if (xdata != null)
                            result.Add(id);
                    }
                }

                transaction.Commit();
            }

            return result;
        }

        [CommandMethod("HVACREVIEWDO", CommandFlags.NoHistory)]
        public void ReviewDo()
        {
            Document document = AcApp.DocumentManager.MdiActiveDocument;
            if (document == null)
                return;

            try
            {
                if (!ReviewActions.RunPending(document))
                    document.Editor.WriteMessage("\nHVACREVIEWDO only runs what the review window queued; nothing is waiting.");
            }
            catch (System.Exception ex)
            {
                document.Editor.WriteMessage("\nHVACREVIEWDO stopped: " + ex.Message);
            }
        }

        [CommandMethod("HVACREVIEWTEST", CommandFlags.NoHistory | CommandFlags.NoUndoMarker)]
        public void ReviewTestCommand()
        {
            if (!TestMode.Enabled)
                return;
            Document document = AcApp.DocumentManager.MdiActiveDocument;
            if (document == null)
                return;
            try
            {
                ReviewRuntimeTest.Start(document);
            }
            catch (System.Exception ex)
            {
                ReviewRuntimeTest.Fail("HVACREVIEWTEST crashed :: " + ex);
            }
        }
    }
}

namespace HvacAiCadAddin.Review
{
    /// <summary>Writes queued by the review window, run by HVACREVIEWDO (or at once, inside HVACROOMS, in test mode).</summary>
    internal static class ReviewActions
    {
        private static readonly Queue<KeyValuePair<string, Action<Document>>> Pending = new Queue<KeyValuePair<string, Action<Document>>>();

        /// <summary>How many queued writes ran in the command, and the facts seen from inside it (for the tests).</summary>
        internal static int Ran;
        internal static int CmdActiveInside = -1;
        internal static bool? ButtonEnabledInside;

        /// <summary>Test mode: a queued write runs at once, in the command that is running (HVACROOMS), instead of in HVACREVIEWDO.</summary>
        internal static bool Inline;

        /// <summary>The runtime test in accoreconsole: its script runs HVACREVIEWDO itself (a queued string only runs after the script has ended there).</summary>
        internal static bool ScriptRuns;

        internal static void Enqueue(string label, Action<Document> work)
        {
            Pending.Enqueue(new KeyValuePair<string, Action<Document>>(label, work));
        }

        internal static bool HasPending { get { return Pending.Count > 0; } }

        internal static void Clear()
        {
            Pending.Clear();
        }

        internal static bool RunPending(Document document)
        {
            if (Pending.Count == 0)
                return false;
            CmdActiveInside = RoomsReviewSession.CmdActive();
            ReviewPalette palette = ReviewApp.Instance.Palette;
            ButtonEnabledInside = palette == null ? (bool?)null : palette.WriteEnabled;
            while (Pending.Count > 0)
            {
                KeyValuePair<string, Action<Document>> item = Pending.Dequeue();
                try
                {
                    using (document.LockDocument())
                        item.Value(document);
                }
                catch (System.Exception ex)
                {
                    document.Editor.WriteMessage("\n" + item.Key + " failed: " + ex.Message);
                    Pending.Clear();
                    Ran++;
                    return true;
                }

                Ran++;
            }

            return true;
        }
    }

    /// <summary>How a review ended, as the AI bridge is told (phase C2): committed, cancelled or abandoned.</summary>
    internal sealed class ReviewEnd
    {
        internal const string Committed = "committed";
        internal const string Cancelled = "cancelled";
        internal const string Abandoned = "abandoned";

        internal string State;

        /// <summary>Committed: rooms written, objects of an earlier run replaced, invalid outlines left as drafts. Cancelled: Erased drafts.</summary>
        internal int Written;
        internal int Replaced;
        internal int Left;
        internal int Erased;

        /// <summary>
        /// Committed review of loads and units (phase D2): Written = rooms whose load was written, Units = indoor units placed,
        /// Replaced = units of an earlier run replaced, TotalKw, Skipped = rooms the user skipped, Csv = the file name of the CSV.
        /// </summary>
        internal int Units;
        internal int Skipped;
        internal double TotalKw;
        internal string Csv;

        /// <summary>Abandoned: why (the drafts were erased or undone, every row deleted, the drawing was closed, HVACROOMS discarded them).</summary>
        internal string Reason;
    }

    /// <summary>
    /// The one review window and the session of the ACTIVE drawing. Follows DocumentActivated; refreshes from a 250 ms
    /// WinForms timer when the CAD is idle and the session is dirty; greys the write buttons while a command is active; ends the
    /// review (window hidden, transients gone) when Commit or Cancel ran or the drafts are gone (U).
    /// </summary>
    internal sealed class ReviewApp : IReviewPaletteActions
    {
        private static ReviewApp _instance;
        private IReviewHost _host;
        private System.Windows.Forms.Timer _timer;
        private bool _hooked;
        private bool _hadDrafts;
        private bool _wasVisible;
        private Document _hookedDocument;

        internal static ReviewApp Instance { get { return _instance ?? (_instance = new ReviewApp()); } }

        // The requests of the AI bridge that opened a review and wait to hear how it ends (phase C2), one per drawing. One-shot: the
        // first end (Commit that wrote rooms, Cancel, the drafts gone, the drawing closed) is reported, later ones are not.
        private readonly Dictionary<Document, Action<ReviewEnd>> _watches = new Dictionary<Document, Action<ReviewEnd>>();

        internal RoomsReviewSession Session;
        internal ReviewPalette Palette;
        internal int Activated;
        internal int Destroyed;
        internal int Ended;
        internal readonly List<string> Log = new List<string>();

        internal string HostKind { get { return _host == null ? "none" : _host.Kind; } }

        internal IReviewHost Host { get { return _host; } }

        /// <summary>Makes the drawing the one the window shows (a new session when it is another drawing).</summary>
        internal void Attach(Document document)
        {
            if (Session != null && Session.Document == document)
                return;

            if (Session != null)
                Session.Dispose();
            UnhookCommands();
            RoomsReviewSession.NoWindow = ReviewHost.Mode() == "none";
            Session = new RoomsReviewSession(document);
            _hadDrafts = Session.Model.Rooms.Count > 0;
            if (!_hadDrafts)
                NotifyEnd(document, new ReviewEnd { State = ReviewEnd.Abandoned, Reason = "the drafts were gone when the drawing was activated again" });
            HookCommands(document);
            if (Palette != null)
                Fill();
            if (!_hooked)
            {
                _hooked = true;
                AcApp.DocumentManager.DocumentActivated += OnDocumentActivated;
                AcApp.DocumentManager.DocumentToBeDestroyed += OnDocumentToBeDestroyed;
            }
        }

        /// <summary>Asks to be told how the review of this drawing ends (the AI bridge: review_open -> committed / cancelled / abandoned).</summary>
        internal void Watch(Document document, Action<ReviewEnd> onEnd)
        {
            // A review that was still watched in this drawing was never ended by its user: a newer one replaces it.
            NotifyEnd(document, new ReviewEnd { State = ReviewEnd.Abandoned, Reason = "a newer review was opened in the same drawing" });
            _watches[document] = onEnd;
        }

        internal bool Watching { get { return _watches.Count > 0; } }

        /// <summary>Tells the watcher of the drawing how its review ended, once. A failing watcher never breaks the command that ended the review.</summary>
        internal void NotifyEnd(Document document, ReviewEnd end)
        {
            Action<ReviewEnd> watch;
            if (document == null || !_watches.TryGetValue(document, out watch))
                return;
            _watches.Remove(document);
            try
            {
                watch(end);
            }
            catch (System.Exception ex)
            {
                Log.Add("review end not reported: " + ex.Message);
            }
        }

        /// <summary>Reloads a dirty session now (the bridge dispatcher calls it, so a review whose drafts were erased ends even when no timer runs).</summary>
        internal void PollWatched(bool force = false)
        {
            if (Session != null && _watches.ContainsKey(Session.Document))
                RefreshIfDirty(force);
        }

        /// <summary>Shows the window (creating it once) and returns the line to print. In a host without windows only the drafts exist.</summary>
        internal string Open()
        {
            if (Session == null)
                return "No drawing is attached.";
            Session.Reload();
            _hadDrafts = Session.Model.Rooms.Count > 0;
            string error = Show();
            string count = Session.Model.Summary();
            if (error != null)
                return error + " The drafts are on " + RoomsSettings.DraftLayer + " (" + count + "); run HVACROOMS with the quick review there.";
            return "Review window (" + HostKind + ") opened: " + count + ". Point at a row to light it up, double-click to zoom, "
                + "edit outlines with grips, then Commit or Cancel. Reopen with HVACREVIEW.";
        }

        /// <summary>Creates the window if needed and shows it. Returns an error text, or null.</summary>
        internal string Show()
        {
            if (Session == null)
                return "No drawing is attached.";
            if (_host == null)
            {
                if (ReviewHost.Mode() == "none")
                    return "No review window in this host (accoreconsole).";
                Palette = new ReviewPalette(this);
                _host = ReviewHost.Create("HVAC: review rooms", Palette);
                Palette.SetWriteEnabled(RoomsReviewSession.CmdActive() == 0);
                if (_timer == null)
                {
                    _timer = new System.Windows.Forms.Timer { Interval = 250 };
                    _timer.Tick += (sender, args) => OnTick();
                    _timer.Start();
                }
            }

            Fill();
            _host.Show();
            _wasVisible = true;
            Session.ShowLabels();
            ShowOrClearBridges();
            return null;
        }

        private void Fill()
        {
            if (Palette == null || Session == null)
                return;
            Palette.SetRows(Session.Rows());
            Palette.SetSummary(Session.Model.Summary());
        }

        private void OnTick()
        {
            try
            {
                if (_host != null && _wasVisible && !_host.Visible)
                {
                    // The user closed the window with [x]: the drafts stay in the drawing.
                    _wasVisible = false;
                    if (Session != null)
                    {
                        Session.ClearHighlight();
                        Session.ClearLabels();
                        Session.ClearBridges();
                        if (RoomsReviewSession.CmdActive() == 0)
                            Session.Document.Editor.WriteMessage("\nReview window closed. The drafts stay on " + RoomsSettings.DraftLayer + "; reopen with HVACREVIEW.");
                    }
                }

                RefreshIfDirty();
            }
            catch (System.Exception ex)
            {
                Log.Add("tick failed: " + ex.Message);
            }
        }

        /// <summary>Reloads the session and the list when a database event marked them dirty and no command is active.</summary>
        internal bool RefreshIfDirty(bool force = false)
        {
            try
            {
                if (Session == null || !Session.Dirty || (!force && RoomsReviewSession.CmdActive() != 0))
                    return false;
                Session.Reload();
                AfterReload();
                return true;
            }
            catch (System.Exception ex)
            {
                Log.Add("refresh failed: " + ex.Message);
                return false;
            }
        }

        private void AfterReload()
        {
            Fill();
            if (Session.Hovered == null && Session.Selected != null && Session.Model.Find(Session.Selected) == null)
                Session.Selected = null;
            if (Session.Model.Rooms.Count == 0 && _hadDrafts)
            {
                // The last draft is gone (a U of the drafts, or the rows were deleted): nothing left to review.
                EndReview();
                return;
            }

            if (Session.Model.Rooms.Count > 0)
                _hadDrafts = true;
            if (_host != null && _host.Visible)
            {
                Session.ShowLabels();
                ShowOrClearBridges();
            }
        }

        // The closed openings are drawn while the window shows and its "Show closed openings" box is ticked.
        private void ShowOrClearBridges()
        {
            if (Session == null)
                return;
            if (Palette == null || Palette.BridgesTicked)
                Session.ShowBridges();
            else
                Session.ClearBridges();
        }

        /// <summary>The window is hidden, the transients are gone and the session is dropped (HVACREVIEW or HVACROOMS starts a new one). Drafts, if any, stay in the drawing.</summary>
        internal void EndReview()
        {
            Ended++;
            _hadDrafts = false;
            if (Session != null)
                NotifyEnd(Session.Document, new ReviewEnd { State = ReviewEnd.Abandoned, Reason = "the drafts are gone: erased or undone in the drawing, or every row deleted" });
            if (Session != null)
            {
                Session.Dispose();
                Session = null;
            }

            UnhookCommands();

            if (Palette != null)
            {
                Palette.SetRows(new List<ReviewRow>());
                Palette.SetSummary("");
            }

            if (_host != null && _host.Visible)
                _host.Hide();
            _wasVisible = false;
        }

        // ---- the drawing changes
        private void OnDocumentActivated(object sender, DocumentCollectionEventArgs e)
        {
            Activated++;
            try
            {
                Attach(e.Document);
            }
            catch (System.Exception ex)
            {
                Log.Add("activate failed: " + ex.Message);
            }
        }

        private void OnDocumentToBeDestroyed(object sender, DocumentCollectionEventArgs e)
        {
            Destroyed++;
            if (_watches.ContainsKey(e.Document))
                NotifyEnd(e.Document, new ReviewEnd { State = ReviewEnd.Abandoned, Reason = "the drawing was closed; the drafts stay in the file (HVACREVIEW reopens the review)" });
            if (Session != null && Session.Document == e.Document)
            {
                UnhookCommands();
                Session.Dispose();
                Session = null;
                if (Palette != null)
                    Palette.SetRows(new List<ReviewRow>());
            }
        }

        // ---- a command starts: the write buttons go grey, they come back when it ends
        private void HookCommands(Document document)
        {
            _hookedDocument = document;
            document.CommandWillStart += OnCommandStart;
            document.CommandEnded += OnCommandEnd;
            document.CommandCancelled += OnCommandEnd;
            document.CommandFailed += OnCommandEnd;
        }

        private void UnhookCommands()
        {
            if (_hookedDocument == null)
                return;
            try
            {
                _hookedDocument.CommandWillStart -= OnCommandStart;
                _hookedDocument.CommandEnded -= OnCommandEnd;
                _hookedDocument.CommandCancelled -= OnCommandEnd;
                _hookedDocument.CommandFailed -= OnCommandEnd;
            }
            catch (System.Exception)
            {
            }

            _hookedDocument = null;
        }

        private void OnCommandStart(object sender, CommandEventArgs e)
        {
            if (Palette != null)
                Palette.SetWriteEnabled(false);
        }

        private void OnCommandEnd(object sender, CommandEventArgs e)
        {
            if (Palette != null)
                Palette.SetWriteEnabled(true);
        }

        // ---- IReviewPaletteActions: called from the palette on the main thread
        public void Hover(string id)
        {
            if (Session == null)
                return;
            Session.Hovered = id;
            // Pointing lights the hovered row; leaving the list lights the selected one again (or nothing).
            Session.Highlight(id ?? Session.Selected);
            Update();
        }

        public void Select(string id)
        {
            if (Session == null)
                return;
            Session.Selected = id;
            Session.Highlight(id);
            try
            {
                Session.SelectInDrawing(id);
            }
            catch (System.Exception ex)
            {
                Log.Add("select in drawing failed: " + ex.Message);
            }

            Update();
        }

        public void Zoom(string id)
        {
            if (Session != null)
                Session.ZoomTo(id);
        }

        public void Rename(string id, string name)
        {
            Edit(new ReviewOp { Op = "rename", Id = id, Name = name });
        }

        public void ToggleKind(string id)
        {
            Edit(new ReviewOp { Op = "shaft", Id = id });
        }

        public void Delete(string id)
        {
            Edit(new ReviewOp { Op = "delete", Id = id });
        }

        public void Refresh()
        {
            if (Session == null)
                return;
            Session.Reload();
            AfterReload();
        }

        public void ShowBridges(bool show)
        {
            if (Session == null)
                return;
            if (show)
                Session.ShowBridges();
            else
                Session.ClearBridges();
            Update();
        }

        /// <summary>"Add room...": the hidden command asks for points inside rooms (-BOUNDARY) or [Polyline] until Enter.</summary>
        public void AddRoom()
        {
            if (Session == null)
                return;
            Run("add room", document =>
            {
                if (Session == null)
                    return;
                Session.AddInteractive(text => document.Editor.WriteMessage(text));
                Session.Reload();
                AfterReload();
            });
        }

        /// <summary>"Recompute from walls": arch_rooms.py again on the same area; the rows the user added or changed stay.</summary>
        public void Recompute()
        {
            Edit(new ReviewOp { Op = "recompute" });
        }

        public void Commit()
        {
            if (Session == null)
                return;
            Run("commit", document =>
            {
                RoomsReviewSession session = Session;
                if (session == null)
                    return;
                RoomsReviewSession.CommitResult result = session.Commit();
                document.Editor.WriteMessage("\n" + result.Message);
                if (result.Written > 0)
                    NotifyEnd(document, new ReviewEnd { State = ReviewEnd.Committed, Written = result.Written, Replaced = result.Erased, Left = result.Left });
                session.Reload();
                if (session.Model.Rooms.Count == 0)
                    EndReview();
                else
                    AfterReload();
            });
        }

        public void Cancel()
        {
            if (Session == null)
                return;
            Run("cancel", document =>
            {
                RoomsReviewSession session = Session;
                if (session == null)
                    return;
                int erased = session.Cancel();
                string restored = session.Restored > 0 || session.RestoreFailed > 0
                    ? " " + session.Restored + " reopened rooms restored" + (session.RestoreFailed > 0 ? ", " + session.RestoreFailed + " could not be restored (erased)" : "") + ";"
                    : "";
                document.Editor.WriteMessage("\nHVACROOMS review cancelled: " + erased + " drafts erased," + restored + " nothing was written.");
                NotifyEnd(document, new ReviewEnd { State = ReviewEnd.Cancelled, Erased = erased });
                EndReview();
            });
        }

        /// <summary>Plans an operation against the rows, and queues the change it asks for. Returns false (and says why in the window) when it is refused.</summary>
        internal bool Edit(ReviewOp op)
        {
            if (Session == null)
                return false;
            string error;
            ReviewEdit edit = Session.Model.Plan(op, out error);
            if (edit == null)
            {
                SetStatus("Not done: " + error);
                return false;
            }

            return Run(edit.Describe(), document =>
            {
                string problem = Session == null ? "no review" : Session.Apply(edit, text => document.Editor.WriteMessage(text));
                if (problem != null)
                    document.Editor.WriteMessage("\nHVACREVIEW: " + problem);
                if (Session != null)
                {
                    Session.Reload();
                    AfterReload();
                }
            });
        }

        // The window code starts the hidden command when the CAD is idle (no line break, only when CMDACTIVE is 0: the same rule as
        // HVACAIRUN of the AI bridge). In test mode the work runs at once inside the command that is running.
        private bool Run(string label, Action<Document> work)
        {
            if (Session == null)
                return false;
            if (!ReviewActions.Inline && !ReviewActions.ScriptRuns && RoomsReviewSession.CmdActive() != 0)
            {
                SetStatus("A command is active: try again when it ends.");
                return false;
            }

            ReviewActions.Enqueue(label, work);
            if (ReviewActions.Inline)
                ReviewActions.RunPending(Session.Document);
            else if (!ReviewActions.ScriptRuns)
                Session.Document.SendStringToExecute("_.HVACREVIEWDO ", true, false, false);
            return true;
        }

        private void SetStatus(string text)
        {
            if (Palette != null)
                Palette.SetStatus(text);
            Log.Add(text);
        }

        private void Update()
        {
            try
            {
                if (Session != null)
                    UpdateScreen(Session.Document);
            }
            catch (System.Exception)
            {
            }
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private static void UpdateScreen(Document document)
        {
            document.Editor.UpdateScreen();
        }
    }

    /// <summary>
    /// Test mode of the review (docs/SIZING_REVIEW_PLAN.md, section 5). HVACROOMS calls it after it wrote the drafts and opened the
    /// window. HVACAI_TEST_ANSWER yes commits at once, no or esc cancels; otherwise HVACAI_TEST_REVIEW names a JSON file of
    /// operations (ReviewScript) that run in order, ending with commit or cancel (without either the review stays open, as for
    /// a user). With neither variable nothing happens. The work runs inside the HVACROOMS command (ReviewActions.Inline), through
    /// the same entry points the buttons use; where the host has a window the real palette controls are driven (select a row,
    /// type a name, click the button), so the palette code is part of the scripted test.
    /// </summary>
    internal static class ReviewTestDriver
    {
        internal const string ScriptVariable = "HVACAI_TEST_REVIEW";

        /// <summary>True when test mode took over the review (it ended, or its script left it open).</summary>
        internal static bool Run(Document document, Action<string> log)
        {
            if (!TestMode.Enabled)
                return false;
            ReviewApp app = ReviewApp.Instance;
            if (app.Session == null)
                return false;

            ConfirmAnswer answer;
            string script = (Environment.GetEnvironmentVariable(ScriptVariable) ?? "").Trim();
            bool answered = ProposalConfirm.TryTestAnswer(out answer);
            if (!answered && script.Length == 0)
                return false;

            ReviewActions.Inline = true;
            try
            {
                ReviewPalette palette = app.Palette;
                TestMode.Log("review driven through " + (palette != null ? "the controls of the window (" + app.HostKind + ")" : "the session (no window in this host)"));
                if (palette != null)
                    palette.SetWriteEnabled(true);
                if (answered)
                {
                    TestMode.Log("review " + ProposalConfirm.ToText(answer) + " from HVACAI_TEST_ANSWER");
                    End(app, answer == ConfirmAnswer.Yes);
                    return true;
                }

                TestMode.Log("review script " + script);
                ReviewScript ops = ReviewScript.Parse(File.ReadAllText(script));
                foreach (ReviewOp op in ops.Ops)
                {
                    if (op.IsEnd)
                    {
                        End(app, op.IsOp("commit"));
                        return true;
                    }

                    Step(app, op, log);
                }

                log("\nHVACROOMS: the review script ended without commit or cancel; the review stays open.");
                return true;
            }
            finally
            {
                ReviewActions.Inline = false;
            }
        }

        /// <summary>The AI bridge's test tool test_review: presses Commit or Cancel now (inside the running command).</summary>
        internal static void EndNow(ReviewApp app, bool commit)
        {
            bool before = ReviewActions.Inline;
            ReviewActions.Inline = true;
            try
            {
                End(app, commit);
            }
            finally
            {
                ReviewActions.Inline = before;
            }
        }

        private static void End(ReviewApp app, bool commit)
        {
            ReviewPalette palette = app.Palette;
            if (palette != null)
            {
                palette.SetWriteEnabled(true);
                palette.Press(commit ? palette.CommitButton : palette.CancelButton);
            }
            else if (commit)
                app.Commit();
            else
                app.Cancel();
        }

        private static void Step(ReviewApp app, ReviewOp op, Action<string> log)
        {
            ReviewPalette palette = app.Palette;
            app.Session.Reload();
            if (palette != null)
                palette.SetRows(app.Session.Rows());

            int row = palette == null || op.Id == null ? -1 : palette.IndexOf(op.Id);
            if (palette != null && op.IsOp("recompute"))
            {
                // The window's own button (phase C3).
                palette.Press(palette.RecomputeButton);
            }
            else if (palette != null && row >= 0 && (op.IsOp("rename") || op.IsOp("shaft") || op.IsOp("delete")))
            {
                // The palette's own controls: select the row, then type the name or click the button.
                palette.SimulateSelect(row);
                if (op.IsOp("rename"))
                    palette.SimulateRename(row, (op.Name ?? "").Trim());
                else
                    palette.Press(op.IsOp("shaft") ? palette.ToggleButton : palette.DeleteButton);
            }
            else if (!app.Edit(op))
            {
                log("\nHVACROOMS review script: operation " + op.Op + " " + op.Id + " was refused.");
                TestMode.Log("review op refused: " + op.Op + " " + op.Id);
            }
        }
    }
}
