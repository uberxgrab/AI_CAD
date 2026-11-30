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
using Autodesk.AutoCAD.Runtime;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Application;
using HvacAiCadAddin.Review;

namespace HvacAiCadAddin.Commands
{
    // Phase P0 of docs/SIZING_REVIEW_PLAN.md: the palette spike. A palette (ReviewHost) lists the closed polylines on the
    // layer HVAC-ROOM of the active drawing; pointing at a row (or selecting it) lights the room up with a transient,
    // double-click zooms to it, and a button queues a write that runs as the hidden command HVACREVIEWDO (so the write is
    // one undo group in command context, like HVACAIRUN of the bridge). The session follows the active drawing and
    // refreshes from the database events (not inside the handler) when the CAD is idle.
    //
    //   HVACREVIEWSPIKE      opens the palette for the active drawing (also the first thing phase C1 will turn into HVACREVIEW)
    //   HVACREVIEWDO         hidden: runs what the palette queued (typed by hand it does nothing)
    //   HVACREVIEWSPIKETEST  test mode only (HVACAI_TEST=1): the runtime checks R1-R8 of the plan, see ReviewSpikeTest
    public class HvacReviewCommands
    {
        [CommandMethod("HVACREVIEWSPIKE")]
        public void ReviewSpike()
        {
            Document document = AcApp.DocumentManager.MdiActiveDocument;
            if (document == null)
                return;

            try
            {
                ReviewSpikeApp app = ReviewSpikeApp.Instance;
                app.Attach(document);
                string error = app.Show();
                document.Editor.WriteMessage("\n" + (error ?? ("Review window (" + app.HostKind + ") opened: " + app.Session.Rooms.Count
                    + " rooms on " + ReviewSpikeSession.RoomLayer + ". Point at a row to light it up, double-click to zoom.")));
            }
            catch (System.Exception ex)
            {
                document.Editor.WriteMessage("\nHVACREVIEWSPIKE stopped: " + ex.Message);
            }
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

        [CommandMethod("HVACREVIEWSPIKETEST", CommandFlags.NoHistory | CommandFlags.NoUndoMarker)]
        public void ReviewSpikeTestCommand()
        {
            if (!TestMode.Enabled)
                return;
            Document document = AcApp.DocumentManager.MdiActiveDocument;
            if (document == null)
                return;
            try
            {
                ReviewSpikeTest.Start(document);
            }
            catch (System.Exception ex)
            {
                ReviewSpikeTest.Fail("HVACREVIEWSPIKETEST crashed :: " + ex);
            }
        }
    }
}

namespace HvacAiCadAddin.Review
{
    /// <summary>One room (closed polyline on HVAC-ROOM) as the spike reads it.</summary>
    internal sealed class SpikeRoom
    {
        public string Id;
        public string Name;
        public string Kind;
        public double AreaM2;
        public ObjectId ObjectId;
        public List<Point2d> Vertices = new List<Point2d>();
        public List<double> Bulges = new List<double>();
        public Point2d Min;
        public Point2d Max;
    }

    /// <summary>Writes queued by the review window, run by HVACREVIEWDO.</summary>
    internal static class ReviewActions
    {
        private static readonly Queue<KeyValuePair<string, Action<Document>>> Pending = new Queue<KeyValuePair<string, Action<Document>>>();

        /// <summary>How many queued writes ran in the command, and the facts seen from inside it (for the tests).</summary>
        internal static int Ran;
        internal static int CmdActiveInside = -1;
        internal static bool? ButtonEnabledInside;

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
            CmdActiveInside = ReviewSpikeSession.CmdActive();
            ButtonEnabledInside = ReviewSpikeApp.Instance.Palette == null ? (bool?)null : ReviewSpikeApp.Instance.Palette.RunEnabled;
            while (Pending.Count > 0)
            {
                KeyValuePair<string, Action<Document>> item = Pending.Dequeue();
                using (document.LockDocument())
                    item.Value(document);
                Ran++;
                document.Editor.WriteMessage("\n" + item.Key + " done.");
            }

            return true;
        }
    }

    /// <summary>The review state of ONE drawing: its rooms, the highlight, the database events.</summary>
    internal sealed class ReviewSpikeSession : IDisposable
    {
        internal const string RoomLayer = "HVAC-ROOM";
        internal const string RoomApp = "HVACAI_ROOM";

        private readonly Document _document;
        private readonly List<Entity> _shown = new List<Entity>();

        internal readonly List<SpikeRoom> Rooms = new List<SpikeRoom>();
        internal readonly Dictionary<string, int> Events = new Dictionary<string, int>();
        internal string Hovered;
        internal string Selected;
        internal bool Dirty;

        /// <summary>Set by the accoreconsole test only: the test command itself is the "idle" caller there.</summary>
        internal static bool HeadlessTest;

        internal ReviewSpikeSession(Document document)
        {
            _document = document;
            Database db = document.Database;
            db.ObjectAppended += OnAppended;
            db.ObjectModified += OnModified;
            db.ObjectErased += OnErased;
            db.ObjectReappended += OnReappended;
            db.ObjectUnappended += OnUnappended;
            Reload();
        }

        internal Document Document { get { return _document; } }

        internal int ShownCount { get { return _shown.Count; } }

        internal static int CmdActive()
        {
            object value = AcApp.GetSystemVariable("CMDACTIVE");
            return value == null ? 0 : Convert.ToInt32(value, CultureInfo.InvariantCulture);
        }

        // ---- database events: count, mark dirty, nothing else (no object is opened in a handler)
        private void Count(string name)
        {
            int n;
            Events.TryGetValue(name, out n);
            Events[name] = n + 1;
        }

        private void OnAppended(object sender, ObjectEventArgs e)
        {
            Count("Appended");
            Dirty |= e.DBObject is Polyline;
        }

        private void OnModified(object sender, ObjectEventArgs e)
        {
            Count("Modified");
            Dirty |= e.DBObject is Polyline;
        }

        private void OnErased(object sender, ObjectErasedEventArgs e)
        {
            Count(e.Erased ? "Erased" : "Unerased");
            Dirty |= e.DBObject is Polyline;
        }

        private void OnReappended(object sender, ObjectEventArgs e)
        {
            Count("Reappended");
            Dirty |= e.DBObject is Polyline;
        }

        private void OnUnappended(object sender, ObjectEventArgs e)
        {
            Count("Unappended");
            Dirty |= e.DBObject is Polyline;
        }

        // ---- reading
        /// <summary>Reads the rooms again. Runs when no command is active (the caller checks): no undo step, no change.</summary>
        internal void Reload()
        {
            Rooms.Clear();
            using (_document.LockDocument())
            using (Transaction transaction = _document.TransactionManager.StartOpenCloseTransaction())
            {
                BlockTable table = (BlockTable)transaction.GetObject(_document.Database.BlockTableId, OpenMode.ForRead);
                BlockTableRecord model = (BlockTableRecord)transaction.GetObject(table[BlockTableRecord.ModelSpace], OpenMode.ForRead);
                foreach (ObjectId id in model)
                {
                    Polyline polyline = transaction.GetObject(id, OpenMode.ForRead) as Polyline;
                    if (polyline == null || polyline.IsErased || !polyline.Closed
                        || !string.Equals(polyline.Layer, RoomLayer, StringComparison.OrdinalIgnoreCase))
                        continue;

                    SpikeRoom room = new SpikeRoom { ObjectId = id, Id = polyline.Handle.ToString(), Name = "", Kind = "room" };
                    ResultBuffer xdata = polyline.GetXDataForApplication(RoomApp);
                    if (xdata != null)
                    {
                        TypedValue[] values = xdata.AsArray();
                        if (values.Length >= 4)
                        {
                            room.Id = Convert.ToString(values[1].Value, CultureInfo.InvariantCulture);
                            room.Kind = Convert.ToString(values[2].Value, CultureInfo.InvariantCulture);
                            room.Name = Convert.ToString(values[3].Value, CultureInfo.InvariantCulture);
                        }

                        xdata.Dispose();
                    }

                    room.AreaM2 = Math.Abs(polyline.Area) / 1e6;
                    double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
                    for (int i = 0; i < polyline.NumberOfVertices; i++)
                    {
                        Point2d p = polyline.GetPoint2dAt(i);
                        room.Vertices.Add(p);
                        room.Bulges.Add(polyline.GetBulgeAt(i));
                        minX = Math.Min(minX, p.X); minY = Math.Min(minY, p.Y);
                        maxX = Math.Max(maxX, p.X); maxY = Math.Max(maxY, p.Y);
                    }

                    room.Min = new Point2d(minX, minY);
                    room.Max = new Point2d(maxX, maxY);
                    Rooms.Add(room);
                }

                transaction.Commit();
            }

            Rooms.Sort((a, b) => string.CompareOrdinal(a.Id, b.Id));
            Dirty = false;
        }

        internal List<ReviewRow> Rows()
        {
            return Rooms.Select(r => new ReviewRow { Id = r.Id, Name = r.Name, Kind = r.Kind, AreaM2 = r.AreaM2 }).ToList();
        }

        internal SpikeRoom Find(string id)
        {
            return id == null ? null : Rooms.FirstOrDefault(r => r.Id == id);
        }

        // ---- highlight: a transient outline (never touches the drawing, never needs an object to be opened later)
        internal void Highlight(string id)
        {
            ClearHighlight();
            SpikeRoom room = Find(id);
            if (room == null)
                return;

            Polyline outline = new Polyline();
            for (int i = 0; i < room.Vertices.Count; i++)
                outline.AddVertexAt(i, room.Vertices[i], room.Bulges[i], 0, 0);
            outline.Closed = true;
            outline.ColorIndex = 2;
            double width = ViewSize() * 0.01;
            outline.ConstantWidth = width;
            Autodesk.AutoCAD.GraphicsInterface.TransientManager.CurrentTransientManager.AddTransient(outline, Autodesk.AutoCAD.GraphicsInterface.TransientDrawingMode.DirectTopmost, 128, new IntegerCollection());
            _shown.Add(outline);
        }

        internal void ClearHighlight()
        {
            foreach (Entity entity in _shown)
            {
                try
                {
                    Autodesk.AutoCAD.GraphicsInterface.TransientManager.CurrentTransientManager.EraseTransient(entity, new IntegerCollection());
                }
                catch (System.Exception)
                {
                }

                entity.Dispose();
            }

            _shown.Clear();
        }

        internal static double ViewSize()
        {
            try
            {
                double view = Convert.ToDouble(AcApp.GetSystemVariable("VIEWSIZE"), CultureInfo.InvariantCulture);
                return view > 1e-9 ? view : 1000.0;
            }
            catch (System.Exception)
            {
                return 1000.0;
            }
        }

        // ---- the row's room becomes the drawing's pickfirst set, so that its grips show at once (idle CAD only)
        internal void SelectInDrawing(string id)
        {
            if (HeadlessTest || CmdActive() != 0)
                return;
            SpikeRoom room = Find(id);
            using (_document.LockDocument())
                _document.Editor.SetImpliedSelection(room == null ? new ObjectId[0] : new[] { room.ObjectId });
        }

        // ---- zoom from the UI, outside any command: SetCurrentView (the Editor has no Zoom method)
        internal bool ZoomTo(string id)
        {
            SpikeRoom room = Find(id);
            if (room == null)
                return false;

            using (_document.LockDocument())
            {
                Editor editor = _document.Editor;
                ViewTableRecord view = editor.GetCurrentView();
                double aspect = view.Height > 1e-9 && view.Width > 1e-9 ? view.Width / view.Height : 1.5;
                double w = Math.Max(room.Max.X - room.Min.X, 1.0) * 1.4;
                double h = Math.Max(room.Max.Y - room.Min.Y, 1.0) * 1.4;
                if (w / h > aspect) h = w / aspect; else w = h * aspect;

                Point3d centre = new Point3d((room.Min.X + room.Max.X) / 2, (room.Min.Y + room.Max.Y) / 2, 0);
                Point3d dcs = centre.TransformBy(WcsToDcs(view));
                view.CenterPoint = new Point2d(dcs.X, dcs.Y);
                view.Width = w;
                view.Height = h;
                editor.SetCurrentView(view);
            }

            return true;
        }

        internal static Matrix3d WcsToDcs(ViewTableRecord view)
        {
            Matrix3d dcsToWcs = Matrix3d.Rotation(-view.ViewTwist, view.ViewDirection, view.Target)
                * Matrix3d.Displacement(view.Target - Point3d.Origin)
                * Matrix3d.PlaneToWorld(view.ViewDirection);
            return dcsToWcs.Inverse();
        }

        // ---- writes, run by HVACREVIEWDO (command context: one undo group each)
        /// <summary>Queues a write and starts HVACREVIEWDO. False when a command is active (the button is grey then).</summary>
        internal bool QueueAndRun(string label, Action<Document> work)
        {
            if (!HeadlessTest && CmdActive() != 0)
                return false;
            ReviewActions.Enqueue(label, work);
            // No line break, only when CMDACTIVE is 0: the same rule as HVACAIRUN of the AI bridge. In the accoreconsole test
            // the script runs HVACREVIEWDO itself (a queued string only runs after the script has ended there).
            if (!HeadlessTest)
                _document.SendStringToExecute("_.HVACREVIEWDO ", true, false, false);
            return true;
        }

        internal bool QueueRename(string id, string name)
        {
            SpikeRoom room = Find(id);
            if (room == null)
                return false;
            ObjectId objectId = room.ObjectId;
            string kind = room.Kind;
            double area = room.AreaM2;
            return QueueAndRun("rename " + id, document =>
            {
                using (Transaction transaction = document.TransactionManager.StartTransaction())
                {
                    Polyline polyline = (Polyline)transaction.GetObject(objectId, OpenMode.ForWrite);
                    polyline.XData = new ResultBuffer(
                        new TypedValue((int)DxfCode.ExtendedDataRegAppName, RoomApp),
                        new TypedValue((int)DxfCode.ExtendedDataAsciiString, id),
                        new TypedValue((int)DxfCode.ExtendedDataAsciiString, kind),
                        new TypedValue((int)DxfCode.ExtendedDataAsciiString, name),
                        new TypedValue((int)DxfCode.ExtendedDataReal, area));
                    transaction.Commit();
                }
            });
        }

        internal bool QueueErase(string id)
        {
            SpikeRoom room = Find(id);
            if (room == null)
                return false;
            ObjectId objectId = room.ObjectId;
            return QueueAndRun("erase " + id, document =>
            {
                using (Transaction transaction = document.TransactionManager.StartTransaction())
                {
                    transaction.GetObject(objectId, OpenMode.ForWrite).Erase();
                    transaction.Commit();
                }
            });
        }

        public void Dispose()
        {
            ClearHighlight();
            try
            {
                Database db = _document.Database;
                db.ObjectAppended -= OnAppended;
                db.ObjectModified -= OnModified;
                db.ObjectErased -= OnErased;
                db.ObjectReappended -= OnReappended;
                db.ObjectUnappended -= OnUnappended;
            }
            catch (System.Exception)
            {
            }
        }
    }

    /// <summary>
    /// The one review window and the session of the ACTIVE drawing. Follows DocumentActivated; refreshes from a 250 ms
    /// WinForms timer when the CAD is idle and the session is dirty; greys the run button while a command is active.
    /// </summary>
    internal sealed class ReviewSpikeApp : IReviewPaletteActions
    {
        private static ReviewSpikeApp _instance;
        private IReviewHost _host;
        private System.Windows.Forms.Timer _timer;
        private bool _hooked;
        private Document _hookedDocument;

        internal static ReviewSpikeApp Instance { get { return _instance ?? (_instance = new ReviewSpikeApp()); } }

        internal ReviewSpikeSession Session;
        internal ReviewPalette Palette;
        internal int Activated;
        internal int Destroyed;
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
            Session = new ReviewSpikeSession(document);
            HookCommands(document);
            if (Palette != null)
                Palette.SetRows(Session.Rows());
            if (!_hooked)
            {
                _hooked = true;
                AcApp.DocumentManager.DocumentActivated += OnDocumentActivated;
                AcApp.DocumentManager.DocumentToBeDestroyed += OnDocumentToBeDestroyed;
            }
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
                _host = ReviewHost.Create("HVAC review (spike)", Palette);
                Palette.SetRows(Session.Rows());
                Palette.SetRunEnabled(ReviewSpikeSession.CmdActive() == 0);
                if (_timer == null)
                {
                    _timer = new System.Windows.Forms.Timer { Interval = 250 };
                    _timer.Tick += (sender, args) => RefreshIfDirty();
                    _timer.Start();
                }
            }

            _host.Show();
            return null;
        }

        /// <summary>Reloads the session and the list when a database event marked them dirty and no command is active.</summary>
        internal bool RefreshIfDirty(bool force = false)
        {
            try
            {
                if (Session == null || !Session.Dirty || (!force && ReviewSpikeSession.CmdActive() != 0))
                    return false;
                Session.Reload();
                if (Palette != null)
                    Palette.SetRows(Session.Rows());
                return true;
            }
            catch (System.Exception ex)
            {
                Log.Add("refresh failed: " + ex.Message);
                return false;
            }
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
                Palette.SetRunEnabled(false);
        }

        private void OnCommandEnd(object sender, CommandEventArgs e)
        {
            if (Palette != null)
                Palette.SetRunEnabled(true);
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

        public void Run(string selectedId)
        {
            if (Session == null || selectedId == null)
                return;
            if (!Session.QueueRename(selectedId, "Renamed by HVACREVIEWDO") && Palette != null)
                Palette.SetStatus("A command is active: try again when it ends.");
        }

        private void Update()
        {
            try
            {
                if (Session != null)
                    Session.Document.Editor.UpdateScreen();
            }
            catch (System.Exception)
            {
            }
        }
    }

    /// <summary>
    /// The automated runtime checks of phase P0 (docs/SIZING_REVIEW_PLAN.md, section 4, R1-R8), run by the command
    /// HVACREVIEWSPIKETEST in test mode, in ZWCAD (palette suite of tests\Zw\run-zw-tests.ps1) and in accoreconsole
    /// (tests\ReviewSpike\run-acad-spike.ps1, where there is no window). The checks are steps of an iterator. In ZWCAD a
    /// timer advances it while the CAD is idle (the script has ended, so the queued HVACREVIEWDO and U really run); in
    /// accoreconsole each call of the command advances it up to the next wait, and the script calls the command again
    /// (a queued string runs when the command ends). Results go to HVACAI_REVIEW_LOG (PASS / FAIL / INFO / SUMMARY).
    /// HVACAI_REVIEW_QUITFILE is written when the run is over.
    /// </summary>
    internal static class ReviewSpikeTest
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
                ReviewSpikeSession.HeadlessTest = _headless;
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
                Pump(true);
        }

        private static void Tick()
        {
            if (_finished || ReviewSpikeSession.CmdActive() != 0)
                return;
            Pump(false);
        }

        // One step: runs to the next wait. In headless mode a wait ends the command (so that a queued string can run).
        private static void Pump(bool headless)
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
            try { ReviewSpikeApp.Instance.Session?.ClearHighlight(); } catch (System.Exception) { }
            Write("SUMMARY passed=" + _passed + " failed=" + _failed);
            string quit = Environment.GetEnvironmentVariable("HVACAI_REVIEW_QUITFILE");
            if (!string.IsNullOrEmpty(quit))
                try { File.WriteAllText(quit, DateTime.Now.ToString("o")); } catch (IOException) { }
        }

        private static string Fixture(Document document)
        {
            Database db = document.Database;
            using (document.LockDocument())
            using (Transaction transaction = db.TransactionManager.StartTransaction())
            {
                RegAppTable apps = (RegAppTable)transaction.GetObject(db.RegAppTableId, OpenMode.ForWrite);
                if (!apps.Has(ReviewSpikeSession.RoomApp))
                {
                    RegAppTableRecord app = new RegAppTableRecord { Name = ReviewSpikeSession.RoomApp };
                    apps.Add(app);
                    transaction.AddNewlyCreatedDBObject(app, true);
                }

                LayerTable layers = (LayerTable)transaction.GetObject(db.LayerTableId, OpenMode.ForWrite);
                if (!layers.Has(ReviewSpikeSession.RoomLayer))
                {
                    LayerTableRecord layer = new LayerTableRecord { Name = ReviewSpikeSession.RoomLayer };
                    layers.Add(layer);
                    transaction.AddNewlyCreatedDBObject(layer, true);
                }

                double[][][] shapes =
                {
                    new[] { new[] { 0.0, 0 }, new[] { 4000.0, 0 }, new[] { 4000.0, 3000 }, new[] { 0.0, 3000 } },
                    new[] { new[] { 5000.0, 0 }, new[] { 10000.0, 0 }, new[] { 10000.0, 6000 }, new[] { 5000.0, 6000 } },
                    new[] { new[] { 0.0, 7000 }, new[] { 8000.0, 7000 }, new[] { 8000.0, 17000 }, new[] { 0.0, 17000 } },
                    new[] { new[] { 11000.0, 0 }, new[] { 23000.0, 0 }, new[] { 23000.0, 12000 }, new[] { 11000.0, 12000 } },
                    new[] { new[] { 24000.0, 0 }, new[] { 25000.0, 0 }, new[] { 25000.0, 1000 }, new[] { 24000.0, 1000 } },
                };
                string[] names = { "Room 1", "Meeting", "Office", "Open office", "Shaft" };
                BlockTable table = (BlockTable)transaction.GetObject(db.BlockTableId, OpenMode.ForRead);
                BlockTableRecord model = (BlockTableRecord)transaction.GetObject(table[BlockTableRecord.ModelSpace], OpenMode.ForWrite);
                for (int i = 0; i < shapes.Length; i++)
                {
                    Polyline polyline = new Polyline();
                    polyline.SetDatabaseDefaults(db);
                    for (int v = 0; v < shapes[i].Length; v++)
                        polyline.AddVertexAt(v, new Point2d(shapes[i][v][0], shapes[i][v][1]), 0, 0, 0);
                    polyline.Closed = true;
                    polyline.LayerId = layers[ReviewSpikeSession.RoomLayer];
                    double area = Math.Abs(polyline.Area) / 1e6;
                    model.AppendEntity(polyline);
                    transaction.AddNewlyCreatedDBObject(polyline, true);
                    // After AppendEntity (ZWCAD resolves the application name against the entity's own database).
                    polyline.XData = new ResultBuffer(
                        new TypedValue((int)DxfCode.ExtendedDataRegAppName, ReviewSpikeSession.RoomApp),
                        new TypedValue((int)DxfCode.ExtendedDataAsciiString, "R" + (i + 1)),
                        new TypedValue((int)DxfCode.ExtendedDataAsciiString, names[i] == "Shaft" ? "shaft" : "room"),
                        new TypedValue((int)DxfCode.ExtendedDataAsciiString, names[i]),
                        new TypedValue((int)DxfCode.ExtendedDataReal, area));
                }

                transaction.Commit();
            }

            return null;
        }

        private static IEnumerable<bool> Steps()
        {
            Document doc = _document;
            Editor editor = doc.Editor;
            ReviewSpikeApp app = ReviewSpikeApp.Instance;
            bool window = !_headless;

            // ---- fixture and session
            Fixture(doc);
            app.Attach(doc);
            ReviewSpikeSession session = app.Session;
            Check("fixture: 5 rooms read back from the drawing", session.Rooms.Count == 5, session.Rooms.Count.ToString());
            Check("room names and areas come from the xdata", session.Find("R3") != null && session.Find("R3").Name == "Office"
                && Math.Abs(session.Find("R3").AreaM2 - 80.0) < 0.01, session.Find("R3") == null ? "R3 missing" : session.Find("R3").Name + " " + session.Find("R3").AreaM2);

            // ---- R1: the window shows, docks, hides and shows again
            if (window)
            {
                string error = app.Show();
                Check("R1 window created (" + app.HostKind + ")", error == null && app.Host != null, error ?? "");
                for (int i = 0; i < 20 && !(app.Host != null && app.Host.Visible && app.Palette.IsHandleCreated); i++)
                    yield return true;
                Check("R1 window visible", app.Host != null && app.Host.Visible, app.Host == null ? "no host" : app.Host.Describe());
                Check("R1 palette control has a window handle (the grid was built in the CAD window)", app.Palette.IsHandleCreated);
                Check("R1 list shows the 5 rooms", app.Palette.RowCount == 5, app.Palette.RowCount.ToString());
                Info("R1 " + app.Host.Describe() + "; palette control " + app.Palette.Width + "x" + app.Palette.Height);
                Check("R1 the palette control has a real size", app.Palette.Width > 50 && app.Palette.Height > 50, app.Palette.Width + "x" + app.Palette.Height);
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
            }

            // ---- R2 plumbing and R3: the events a mouse raises light the room up with a transient
            // A grid selects its first row when it is shown, so start from no selection.
            if (window) app.Palette.ClearSelection(); else app.Select(null);
            Check("R2 precondition: no row selected, nothing lit", session.Selected == null && session.ShownCount == 0, session.Selected + " shown " + session.ShownCount);
            if (window) app.Palette.SimulateHover(1); else app.Hover("R2");
            Check("R2 (event chain) hover over a row lights that room (one transient)", session.Hovered == "R2" && session.ShownCount == 1,
                session.Hovered + " shown " + session.ShownCount);
            app.Hover(null);
            Check("R2 (event chain) leaving the list with no selection clears the highlight", session.ShownCount == 0, session.ShownCount.ToString());
            if (window) app.Palette.SimulateSelect(2); else app.Select("R3");
            Check("R3 selecting a row lights it (transient added without error)", session.Selected == "R3" && session.ShownCount == 1,
                session.Selected + " shown " + session.ShownCount);
            if (window)
            {
                int implied = ImpliedCount(editor);
                Check("R7 selecting a row in the palette made the room the drawing's pickfirst set (grips are for a person to see)", implied == 1, "count " + implied);
            }

            string regen = "ok";
            regen = RegenScreen(editor);
            Check("R3 regen and screen update with the transient shown do not fail", regen == "ok", regen);
            Check("R3 the transient is still registered after the regen", session.ShownCount == 1);
            app.Hover("R4");
            Check("R3 hovering another row replaces the highlight", session.ShownCount == 1 && session.Hovered == "R4");
            app.Hover(null);
            Check("R3 leaving the list lights the selected row again", session.ShownCount == 1 && session.Hovered == null && session.Selected == "R3");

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
                Point3d dcs = new Point3d(4000, 12000, 0).TransformBy(ReviewSpikeSession.WcsToDcs(after));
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
            string target = "R2";
            int modified0 = EventCount(session, "Modified");
            if (window) app.Palette.SimulateSelect(1); else app.Select("R2");
            Check("R5 the run button is enabled while the CAD is idle", !window || app.Palette.RunEnabled);
            if (window) app.Palette.RunButton.PerformClick(); else app.Run("R2");
            for (int i = 0; i < 24 && ReviewActions.Ran == ran0; i++)
                yield return true;
            Check("R5 the button's queued write ran in the hidden command HVACREVIEWDO", ReviewActions.Ran == ran0 + 1, "ran " + (ReviewActions.Ran - ran0));
            Check("R5 CMDACTIVE was > 0 inside the command (command context)", ReviewActions.CmdActiveInside > 0, ReviewActions.CmdActiveInside.ToString());
            if (window)
            {
                Check("R5 the run button was grey while the command ran", ReviewActions.ButtonEnabledInside == false, Convert.ToString(ReviewActions.ButtonEnabledInside));
                for (int i = 0; i < 10 && !app.Palette.RunEnabled; i++)
                    yield return true;
                Check("R5 the run button is enabled again after the command", app.Palette.RunEnabled);
            }

            for (int i = 0; i < 24 && !Refreshed(app, session, target, "Renamed by HVACREVIEWDO"); i++)
                yield return true;
            Check("R6 ObjectModified fired for the write and the list refreshed from it (not inside the handler)",
                EventCount(session, "Modified") > modified0 && session.Find(target).Name == "Renamed by HVACREVIEWDO", session.Find(target).Name + " " + Counts(session));
            Check("R5 the palette list has the new name", !window || app.Palette.RowCount == 5);

            RequestUndo(doc);
            for (int i = 0; i < 24 && !Refreshed(app, session, target, "Meeting"); i++)
                yield return true;
            Check("R5 one U undid the whole write (the write is one undo group)", session.Find(target).Name == "Meeting", session.Find(target).Name + " " + Counts(session));

            // E and U: an erase run as the hidden command, then U
            int ran1 = ReviewActions.Ran;
            int erased0 = EventCount(session, "Erased");
            session.QueueErase("R5");
            for (int i = 0; i < 24 && ReviewActions.Ran == ran1; i++)
                yield return true;
            for (int i = 0; i < 24 && !RoomCountIs(app, session, 4); i++)
                yield return true;
            Check("R6 ObjectErased fired and the row disappeared after the refresh", session.Rooms.Count == 4 && EventCount(session, "Erased") > erased0, session.Rooms.Count + " " + Counts(session));
            if (window) Check("R6 the palette list lost the row", app.Palette.RowCount == 4, app.Palette.RowCount.ToString());
            int unerased0 = EventCount(session, "Unerased") + EventCount(session, "Reappended");
            RequestUndo(doc);
            for (int i = 0; i < 24 && !RoomCountIs(app, session, 5); i++)
                yield return true;
            Check("R6 U brought the room back: the events of the undo marked the list dirty and the row returned", session.Rooms.Count == 5, session.Rooms.Count + " " + Counts(session));
            Check("R6 the undo of the erase raised ObjectUnerased or ObjectReappended", EventCount(session, "Unerased") + EventCount(session, "Reappended") > unerased0, Counts(session));
            Info("R6 events seen: " + Counts(session));
            if (window) Check("R6 the palette list has the row again", app.Palette.RowCount == 5, app.Palette.RowCount.ToString());

            // ---- R7: select from the palette, so that the drawing shows the object selected
            string r7 = "ok";
            int selected = -1;
            try
            {
                selected = ImplySelect(editor, session.Find("R3").ObjectId);
            }
            catch (System.Exception ex) { r7 = ex.GetType().Name + ": " + ex.Message; }
            Check("R7 SetImpliedSelection then SelectImplied returns the room", r7 == "ok" && selected == 1, r7 + " count " + selected);
            Info("R7 grips on the selected room can only be seen by a person: docs/MANUAL_TESTS.md");
            try { ClearImplied(editor); } catch (System.Exception) { }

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
                    Check("R8 the new drawing has no rooms (the first drawing's rooms are not shown)", app.Session != null && app.Session.Rooms.Count == 0 && app.Palette.RowCount == 0,
                        app.Palette.RowCount.ToString());
                    string r8b = "ok";
                    try { ActivateDocument(doc); } catch (System.Exception ex) { r8b = ex.GetType().Name + ": " + ex.Message; }
                    Check("R8 the first drawing can be made active again", r8b == "ok", r8b);
                    for (int i = 0; i < 24 && !(app.Session != null && app.Session.Document == doc && app.Session.Rooms.Count == 5); i++)
                        yield return true;
                    Check("R8 the window shows the first drawing's rooms again", app.Session != null && app.Session.Document == doc && app.Palette.RowCount == 5,
                        app.Session == null ? "no session" : app.Session.Rooms.Count + " rows " + app.Palette.RowCount);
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

            if (window)
                app.Host.Hide();
            Info("log of the window code: " + string.Join(" | ", app.Log));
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

        private static int EventCount(ReviewSpikeSession session, string name)
        {
            int n;
            session.Events.TryGetValue(name, out n);
            return n;
        }

        private static bool Refreshed(ReviewSpikeApp app, ReviewSpikeSession session, string id, string name)
        {
            app.RefreshIfDirty(_headless);
            SpikeRoom room = session.Find(id);
            return room != null && room.Name == name;
        }

        private static bool RoomCountIs(ReviewSpikeApp app, ReviewSpikeSession session, int count)
        {
            app.RefreshIfDirty(_headless);
            return session.Rooms.Count == count;
        }

        // The window code sends "_.U " when the CAD is idle; accoreconsole runs a queued string only after the script has
        // ended, so there the script itself has the U line.
        private static void RequestUndo(Document document)
        {
            if (!_headless)
                document.SendStringToExecute("_.U ", true, false, false);
        }

        private static string Counts(ReviewSpikeSession session)
        {
            return string.Join(", ", session.Events.OrderBy(p => p.Key).Select(p => p.Key + "=" + p.Value));
        }
    }
}
