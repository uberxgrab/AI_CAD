using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using HvacAiCadAddin.Commands;
using HvacAiCadAddin.Rooms;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Application;

namespace HvacAiCadAddin.Review
{
    /// <summary>
    /// The review of the draft rooms of ONE drawing (phase C1 of docs/SIZING_REVIEW_PLAN.md): reads the closed outlines on
    /// HVAC-ROOM-DRAFT into a <see cref="ReviewModel"/>, shows the highlight and the labels as transients, applies edits to the
    /// outlines (run inside the hidden command HVACREVIEWDO, one undo group each), and ends with Commit or Cancel. No window
    /// type is used here, so accoreconsole runs the same code (the tests); the window is HvacReview.cs / ReviewPalette.cs.
    /// </summary>
    internal sealed class RoomsReviewSession : IDisposable
    {
        private readonly Document _document;
        private readonly List<Entity> _highlight = new List<Entity>();
        private readonly List<Entity> _labels = new List<Entity>();
        private readonly List<Entity> _bridgeMarks = new List<Entity>();
        private string _bridgesShown;
        private readonly Dictionary<string, ObjectId> _objects = new Dictionary<string, ObjectId>(StringComparer.Ordinal);

        internal readonly ReviewModel Model = new ReviewModel();

        /// <summary>Phase C3: the review context stored with the drafts (wall layers, closed openings, the drafts as written), or null.</summary>
        internal ReviewContext Context;
        internal readonly Dictionary<string, int> Events = new Dictionary<string, int>();
        internal string Hovered;
        internal string Selected;
        internal bool Dirty;

        /// <summary>True when there is no window (accoreconsole): nothing selects in the drawing or zooms by the user's hand.</summary>
        internal static bool NoWindow;

        internal RoomsReviewSession(Document document)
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

        internal int HighlightCount { get { return _highlight.Count; } }

        internal int LabelCount { get { return _labels.Count; } }

        /// <summary>How many closed openings are drawn now (each as a few red dashes).</summary>
        internal int BridgesShown { get; private set; }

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
            Dirty |= Concerns(e.DBObject);
        }

        private void OnModified(object sender, ObjectEventArgs e)
        {
            Count("Modified");
            Dirty |= Concerns(e.DBObject);
        }

        private void OnErased(object sender, ObjectErasedEventArgs e)
        {
            Count(e.Erased ? "Erased" : "Unerased");
            Dirty |= Concerns(e.DBObject);
        }

        private void OnReappended(object sender, ObjectEventArgs e)
        {
            Count("Reappended");
            Dirty |= Concerns(e.DBObject);
        }

        private void OnUnappended(object sender, ObjectEventArgs e)
        {
            Count("Unappended");
            Dirty |= Concerns(e.DBObject);
        }

        // Only a polyline that is on the draft layer, or was a draft at the last reading (the user moved it to another layer), can change
        // the list; the object is open inside the event, so reading its layer is fine. Anything unexpected counts as a change.
        private bool Concerns(DBObject changed)
        {
            try
            {
                Polyline polyline = changed as Polyline;
                if (polyline == null)
                    return false;
                return _objects.ContainsValue(polyline.ObjectId)
                    || string.Equals(polyline.Layer, RoomsSettings.DraftLayer, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(polyline.Layer, RoomsSettings.FloorLayer, StringComparison.OrdinalIgnoreCase);
            }
            catch (System.Exception)
            {
                return true;
            }
        }

        // ---- reading
        /// <summary>Reads the drafts again (model space). Safe in a command or when none is active: no undo step, no change.</summary>
        internal void Reload()
        {
            List<DraftRoom> read = new List<DraftRoom>();
            Dictionary<string, ObjectId> objects = new Dictionary<string, ObjectId>(StringComparer.Ordinal);
            double textHeight = 0;
            double[][] region = null;
            ReviewContext context;
            FloorFrameReader frames = new FloorFrameReader();
            CommittedRoomReader committed = new CommittedRoomReader();
            using (_document.LockDocument())
            using (Transaction transaction = _document.TransactionManager.StartOpenCloseTransaction())
            {
                context = RoomsWriter.ReadContext(transaction, _document.Database);
                BlockTable table = (BlockTable)transaction.GetObject(_document.Database.BlockTableId, OpenMode.ForRead);
                BlockTableRecord model = (BlockTableRecord)transaction.GetObject(table[BlockTableRecord.ModelSpace], OpenMode.ForRead);
                foreach (ObjectId id in model)
                {
                    Entity entity = transaction.GetObject(id, OpenMode.ForRead) as Entity;
                    frames.Offer(entity);
                    committed.Offer(entity);
                    Polyline polyline = entity as Polyline;
                    if (polyline == null || polyline.IsErased || !polyline.Closed
                        || !string.Equals(polyline.Layer, RoomsSettings.DraftLayer, StringComparison.OrdinalIgnoreCase))
                        continue;

                    DraftRoom room = new DraftRoom { Key = polyline.Handle.ToString(), Source = DraftRoom.SourceUser };
                    ResultBuffer xdata = polyline.GetXDataForApplication(RoomsSettings.DraftXDataApp);
                    if (xdata != null)
                    {
                        ReadTag(xdata.AsArray(), room, ref textHeight, ref region);
                        xdata.Dispose();
                    }

                    ReviewOriginal original = context == null ? null : context.Original(room.Key);
                    if (original != null)
                        room.XMark = original.XMark;
                    room.Reopened = context != null && context.Snapshot(room.Key) != null;

                    int n = polyline.NumberOfVertices;
                    room.Polygon = new double[n][];
                    room.Bulges = new double[n];
                    for (int i = 0; i < n; i++)
                    {
                        Point2d p = polyline.GetPoint2dAt(i);
                        room.Polygon[i] = new[] { p.X, p.Y };
                        room.Bulges[i] = polyline.GetBulgeAt(i);
                    }

                    read.Add(room);
                    objects[room.Key] = id;
                }

                transaction.Commit();
            }

            if (textHeight > 0)
                Model.TextHeight = textHeight;
            Model.Region = region;
            Context = context;
            // docs/ROOM_ORDER_PLAN.md: the floor frames and the gap decide the list order and the ids of rows without one.
            Model.Frames = frames.Frames();
            Model.FloorGapMm = context != null && context.FloorGapMm > 0 ? context.FloorGapMm : RoomsSettingsStore.Load().FloorGapMm;
            // O5: the committed rooms that stay at Commit (outside its replace box, not reopened) place and number the floors, and their
            // ids are never given to a row, so the floor shown and a new draft's id agree with what Commit gives.
            Model.Committed = committed.Rooms(RoomsOperation.ReplaceBox(region, UsableOutlines(read)), ReopenedHandles(context));
            Model.NameNotCarried = context == null
                ? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, string>(context.NameNotCarried, StringComparer.OrdinalIgnoreCase);
            Model.Sync(read);
            _objects.Clear();
            foreach (KeyValuePair<string, ObjectId> pair in objects)
                _objects[pair.Key] = pair.Value;
            Dirty = false;
        }

        // The drafts with a usable outline, as rooms (the box Commit replaces is around them when the review has no searched area).
        private static List<RoomItem> UsableOutlines(IEnumerable<DraftRoom> drafts)
        {
            List<RoomItem> rooms = new List<RoomItem>();
            foreach (DraftRoom draft in drafts)
            {
                if (draft.Polygon != null && draft.Polygon.Length >= 3)
                    rooms.Add(new RoomItem { Id = draft.Id, Polygon = draft.Polygon });
            }

            return rooms;
        }

        private static HashSet<string> ReopenedHandles(ReviewContext context)
        {
            HashSet<string> handles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (context != null)
            {
                foreach (ReviewSnapshot snapshot in context.Snapshots)
                    handles.Add(snapshot.Handle);
            }

            return handles;
        }

        private static void ReadTag(TypedValue[] values, DraftRoom room, ref double textHeight, ref double[][] region)
        {
            if (values.Length >= 5)
            {
                room.Id = Text(values[1]);
                room.Kind = Text(values[2]) == "shaft" ? "shaft" : "room";
                room.Name = Text(values[3]);
                room.Source = Text(values[4]) == DraftRoom.SourceUser ? DraftRoom.SourceUser : DraftRoom.SourceAuto;
            }

            if (values.Length >= 8)
            {
                double lx = Real(values[5]), ly = Real(values[6]);
                if (Math.Abs(lx) > 1e-9 || Math.Abs(ly) > 1e-9)
                    room.LabelPoint = new[] { lx, ly };
                room.LabelAreaM2 = Real(values[7]);
            }

            if (values.Length >= 9 && textHeight <= 0)
                textHeight = Real(values[8]);
            if (values.Length >= 14 && region == null && Convert.ToInt32(values[9].Value, CultureInfo.InvariantCulture) == 1)
            {
                double minX = Real(values[10]), minY = Real(values[11]), maxX = Real(values[12]), maxY = Real(values[13]);
                region = new[] { new[] { minX, minY }, new[] { maxX, minY }, new[] { maxX, maxY }, new[] { minX, maxY } };
            }
        }

        private static string Text(TypedValue value)
        {
            return Convert.ToString(value.Value, CultureInfo.InvariantCulture) ?? "";
        }

        private static double Real(TypedValue value)
        {
            return Convert.ToDouble(value.Value, CultureInfo.InvariantCulture);
        }

        internal List<ReviewRow> Rows()
        {
            List<ReviewRow> rows = new List<ReviewRow>();
            foreach (DraftRoom room in Model.Rooms)
            {
                rows.Add(new ReviewRow
                {
                    Id = room.Id,
                    Name = room.Name,
                    Kind = room.IsShaft ? "shaft" : "room",
                    AreaM2 = room.AreaM2,
                    Flags = Model.FlagTextOf(room),
                    Source = room.Source
                });
            }

            return rows;
        }

        internal bool Has(string id)
        {
            DraftRoom room = Model.Find(id);
            return room != null && room.Key != null && _objects.ContainsKey(room.Key);
        }

        internal ObjectId ObjectOf(string id)
        {
            DraftRoom room = Model.Find(id);
            return room != null && room.Key != null && _objects.ContainsKey(room.Key) ? _objects[room.Key] : ObjectId.Null;
        }

        // ---- highlight and labels: transient graphics (never touch the drawing, nothing to open later)
        internal void Highlight(string id)
        {
            ClearHighlight();
            DraftRoom room = Model.Find(id);
            if (room == null)
                return;

            Polyline outline = OutlineOf(room);
            outline.ColorIndex = 2;
            outline.ConstantWidth = ViewSize() * 0.01;
            AddTransient(outline, _highlight);
            TryAddFill(room);
        }

        // A faint filled copy of the outline (solid hatch, 70 % transparent). Not every CAD draws a hatch that is not in a
        // drawing, so a failure only means the outline alone shows.
        private void TryAddFill(DraftRoom room)
        {
            try
            {
                Hatch hatch = new Hatch();
                hatch.SetDatabaseDefaults();
                hatch.SetHatchPattern(HatchPatternType.PreDefined, "SOLID");
                hatch.ColorIndex = 2;
                hatch.Transparency = new Autodesk.AutoCAD.Colors.Transparency((byte)(255 * 0.3));
                Point2dCollection vertices = new Point2dCollection();
                DoubleCollection bulges = new DoubleCollection();
                for (int i = 0; i < room.Polygon.Length; i++)
                {
                    vertices.Add(new Point2d(room.Polygon[i][0], room.Polygon[i][1]));
                    bulges.Add(room.Bulges != null && i < room.Bulges.Length ? room.Bulges[i] : 0);
                }

                vertices.Add(vertices[0]);
                bulges.Add(0);
                hatch.AppendLoop(HatchLoopTypes.Default, vertices, bulges);
                hatch.EvaluateHatch(true);
                AddTransient(hatch, _highlight);
            }
            catch (System.Exception)
            {
            }
        }

        private static Polyline OutlineOf(DraftRoom room)
        {
            Polyline outline = new Polyline();
            for (int i = 0; i < room.Polygon.Length; i++)
                outline.AddVertexAt(i, new Point2d(room.Polygon[i][0], room.Polygon[i][1]), room.Bulges != null && i < room.Bulges.Length ? room.Bulges[i] : 0, 0, 0);
            outline.Closed = true;
            return outline;
        }

        internal static void AddTransient(Entity entity, List<Entity> into)
        {
            Autodesk.AutoCAD.GraphicsInterface.TransientManager.CurrentTransientManager.AddTransient(
                entity, Autodesk.AutoCAD.GraphicsInterface.TransientDrawingMode.DirectTopmost, 128, new IntegerCollection());
            into.Add(entity);
        }

        internal static void Erase(List<Entity> shown)
        {
            foreach (Entity entity in shown)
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

            shown.Clear();
        }

        internal void ClearHighlight()
        {
            Erase(_highlight);
        }

        internal void ClearLabels()
        {
            Erase(_labels);
        }

        internal void ClearBridges()
        {
            Erase(_bridgeMarks);
            BridgesShown = 0;
            _bridgesShown = null;
        }

        /// <summary>
        /// Phase C3: the openings arch_rooms.py closed (the "bridges" of its result, kept in the review context), drawn as red dashes
        /// (three per opening; a transient cannot rely on a linetype being loaded). Drawn again only when they changed.
        /// </summary>
        internal void ShowBridges()
        {
            List<double[]> bridges = Context == null ? new List<double[]>() : Context.Bridges;
            StringBuilder key = new StringBuilder();
            key.Append(bridges.Count);
            foreach (double[] b in bridges)
                key.Append(';').Append((b[0] + b[1] + b[2] + b[3]).ToString("R", CultureInfo.InvariantCulture));
            if (_bridgesShown == key.ToString())
                return;

            ClearBridges();
            foreach (double[] b in bridges)
            {
                // dash, gap, dash, gap, dash: fifths of the opening
                for (int k = 0; k < 5; k += 2)
                {
                    Line dash = new Line(
                        new Point3d(b[0] + (b[2] - b[0]) * k / 5.0, b[1] + (b[3] - b[1]) * k / 5.0, 0),
                        new Point3d(b[0] + (b[2] - b[0]) * (k + 1) / 5.0, b[1] + (b[3] - b[1]) * (k + 1) / 5.0, 0));
                    dash.ColorIndex = 1;
                    AddTransient(dash, _bridgeMarks);
                }
            }

            BridgesShown = bridges.Count;
            _bridgesShown = key.ToString();
        }

        /// <summary>The "name  area" text of every draft at its label point (red when the row has a warning). Not written to the drawing.</summary>
        internal void ShowLabels()
        {
            ClearLabels();
            double height = Model.TextHeight > 0 ? Model.TextHeight : 250;
            foreach (DraftRoom room in Model.Rooms)
            {
                if (room.Polygon == null || room.Polygon.Length < 3)
                    continue;
                double[] at = ReviewModel.LabelPointOf(room);
                string name = string.IsNullOrWhiteSpace(room.Name) ? (room.IsShaft ? "HKT" : room.Id) : room.Name;
                DBText label = new DBText();
                try
                {
                    label.SetDatabaseDefaults();
                }
                catch (System.Exception)
                {
                }

                label.Position = new Point3d(at[0], at[1], 0);
                label.Height = height;
                label.TextString = name + "  " + room.AreaM2.ToString("0.0", CultureInfo.InvariantCulture) + " m2";
                label.ColorIndex = Model.FlagsOf(room).Count > 0 ? (short)1 : (short)4;
                AddTransient(label, _labels);
            }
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

        // ---- the row's outline becomes the drawing's pickfirst set, so that its grips show at once (idle CAD only)
        internal void SelectInDrawing(string id)
        {
            if (NoWindow || CmdActive() != 0)
                return;
            ObjectId objectId = ObjectOf(id);
            using (_document.LockDocument())
                SetPickfirst(_document, objectId.IsNull ? new ObjectId[0] : new[] { objectId });
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        internal static void SetPickfirst(Document document, ObjectId[] ids)
        {
            document.Editor.SetImpliedSelection(ids);
        }

        // ---- zoom from the UI, outside any command: SetCurrentView (the Editor has no Zoom method)
        internal bool ZoomTo(string id)
        {
            DraftRoom room = Model.Find(id);
            if (room == null || room.Polygon.Length == 0)
                return false;

            double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
            foreach (double[] p in room.Polygon)
            {
                minX = Math.Min(minX, p[0]); minY = Math.Min(minY, p[1]);
                maxX = Math.Max(maxX, p[0]); maxY = Math.Max(maxY, p[1]);
            }

            using (_document.LockDocument())
                ZoomToBox(_document, minX, minY, maxX, maxY);
            return true;
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        internal static void ZoomToBox(Document document, double minX, double minY, double maxX, double maxY)
        {
            Editor editor = document.Editor;
            ViewTableRecord view = editor.GetCurrentView();
            double aspect = view.Height > 1e-9 && view.Width > 1e-9 ? view.Width / view.Height : 1.5;
            double w = Math.Max(maxX - minX, 1.0) * 1.4;
            double h = Math.Max(maxY - minY, 1.0) * 1.4;
            if (w / h > aspect)
                h = w / aspect;
            else
                w = h * aspect;

            Point3d centre = new Point3d((minX + maxX) / 2, (minY + maxY) / 2, 0);
            Point3d dcs = centre.TransformBy(WcsToDcs(view));
            view.CenterPoint = new Point2d(dcs.X, dcs.Y);
            view.Width = w;
            view.Height = h;
            editor.SetCurrentView(view);
        }

        internal static Matrix3d WcsToDcs(ViewTableRecord view)
        {
            Matrix3d dcsToWcs = Matrix3d.Rotation(-view.ViewTwist, view.ViewDirection, view.Target)
                * Matrix3d.Displacement(view.Target - Point3d.Origin)
                * Matrix3d.PlaneToWorld(view.ViewDirection);
            return dcsToWcs.Inverse();
        }

        // ---- writes: they run in command context (HVACREVIEWDO, or inside HVACROOMS in test mode)
        /// <summary>Applies one planned edit to the outlines in the drawing (one transaction). Reads the drafts first.</summary>
        internal string Apply(ReviewEdit edit, Action<string> log = null)
        {
            Reload();
            Database db = _document.Database;
            log = log ?? (text => { });
            switch (edit.Kind)
            {
                case ReviewEditKind.Add:
                    RoomsWriter.AddDraft(db, SymbolUtilityServices.GetBlockModelSpaceId(db), edit.NewId, edit.RoomKind, edit.Name, edit.Points,
                        Model.TextHeight, Model.Region);
                    return null;
                case ReviewEditKind.AddBoundary:
                    return AddFromBoundary(edit.X, edit.Y, edit.NewId, edit.RoomKind, edit.Name, log);
                case ReviewEditKind.AddFromPolyline:
                    ObjectId around = PolylineAround(edit.X, edit.Y);
                    if (around.IsNull)
                        return string.Format(CultureInfo.InvariantCulture, "no closed polyline around {0:0.#},{1:0.#}", edit.X, edit.Y);
                    return AddFromPolyline(around, edit.NewId, edit.RoomKind, edit.Name, log);
                case ReviewEditKind.Recompute:
                    return Recompute(log);
                case ReviewEditKind.DrawSplit:
                    DrawSplitLine(edit.Points[0], edit.Points[1]);
                    return null;
            }

            DraftRoom room = Model.Find(edit.Id);
            ObjectId objectId = ObjectOf(edit.Id);
            if (room == null || objectId.IsNull)
                return "row " + edit.Id + " is gone";

            using (Transaction transaction = db.TransactionManager.StartTransaction())
            {
                Polyline polyline = (Polyline)transaction.GetObject(objectId, OpenMode.ForWrite);
                switch (edit.Kind)
                {
                    case ReviewEditKind.Delete:
                        polyline.Erase();
                        break;
                    case ReviewEditKind.MoveVertex:
                        polyline.SetPointAt(edit.Index, new Point2d(edit.X, edit.Y));
                        break;
                    case ReviewEditKind.Rename:
                        WriteTag(polyline, room, room.Kind, edit.Name);
                        break;
                    default:
                        WriteTag(polyline, room, edit.RoomKind, room.Name);
                        polyline.ColorIndex = edit.RoomKind == "shaft" ? RoomsSettings.ShaftColor : (short)256;
                        break;
                }

                transaction.Commit();
            }

            return null;
        }

        private void WriteTag(Polyline polyline, DraftRoom room, string kind, string name)
        {
            using (ResultBuffer tag = RoomsWriter.DraftTag(room.Id, kind, name, room.Source, room.LabelPoint, room.LabelAreaM2,
                Model.TextHeight, Model.Region))
            {
                polyline.XData = tag;
            }
        }

        // ---- phase C3: add a room from a boundary or a polyline, recompute from walls (all in command context)

        /// <summary>The row whose outline holds the point, or null.</summary>
        internal string RowAt(double x, double y)
        {
            foreach (DraftRoom room in Model.Rooms)
            {
                if (room.Polygon != null && room.Polygon.Length >= 3 && ReviewGeometry.Contains(room.Polygon, x, y))
                    return room.Id;
            }

            return null;
        }

        /// <summary>
        /// "Add room" with a point: the CAD's own -BOUNDARY traces the closed area around the point (the objects on screen are its
        /// boundary set, islands included). The polyline that holds the point becomes a new draft (source user); everything
        /// -BOUNDARY made is erased again. Returns a problem, or null.
        /// </summary>
        private string AddFromBoundary(double x, double y, string id, string kind, string name, Action<string> log)
        {
            string inside = RowAt(x, y);
            if (inside != null)
                return "the point is inside row " + inside + " already (edit that outline, or delete the row first)";

            Database db = _document.Database;
            List<ObjectId> made = new List<ObjectId>();
            ObjectEventHandler collect = (sender, e) =>
            {
                if (e.DBObject is Entity)
                    made.Add(e.DBObject.ObjectId);
            };
            db.ObjectAppended += collect;
            try
            {
                RunBoundary(_document, new Point3d(x, y, 0));
            }
            finally
            {
                db.ObjectAppended -= collect;
            }

            double[][] best = null;
            double[] bestBulges = null;
            double bestArea = double.MaxValue;
            int closed = 0;
            using (Transaction transaction = db.TransactionManager.StartTransaction())
            {
                foreach (ObjectId madeId in made)
                {
                    Entity entity = transaction.GetObject(madeId, OpenMode.ForWrite, true) as Entity;
                    if (entity == null || entity.IsErased)
                        continue;
                    Polyline polyline = entity as Polyline;
                    double[][] polygon;
                    double[] bulges;
                    if (polyline != null && ReadOutline(polyline, out polygon, out bulges))
                    {
                        closed++;
                        double area = ReviewGeometry.AreaMm2(polygon, bulges);
                        if (ReviewGeometry.Contains(polygon, x, y) && area < bestArea)
                        {
                            best = polygon;
                            bestBulges = bulges;
                            bestArea = area;
                        }
                    }

                    entity.Erase();
                }

                transaction.Commit();
            }

            if (best == null)
            {
                return made.Count == 0
                    ? string.Format(CultureInfo.InvariantCulture, "no closed boundary around {0:0.#},{1:0.#} (the area must be closed and on screen)", x, y)
                    : closed == 0
                        ? "-BOUNDARY made no closed polyline (set its object type to Polyline: -BOUNDARY, Advanced options, Object type)"
                        : "no boundary polyline holds the point";
            }

            if (best.Length < 3 || bestArea / 1e6 < ReviewThresholds.MinWritableM2)
                return "the boundary around the point has no area";
            RoomsWriter.AddDraft(db, SymbolUtilityServices.GetBlockModelSpaceId(db), id, kind, name, best, bestBulges, Model.TextHeight, Model.Region);
            log(string.Format(CultureInfo.InvariantCulture, "\nHVACREVIEW: added {0} from the boundary around {1:0.#},{2:0.#}: {3:0.00} m2.",
                id, x, y, bestArea / 1e6));
            return null;
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private static void RunBoundary(Document document, Point3d point)
        {
            // The command-line BOUNDARY: one internal point, then Enter. It makes its polylines on the current layer.
            document.Editor.Command("_.-BOUNDARY", point, "");
        }

        /// <summary>The vertices and bulges of a closed LWPOLYLINE (Closed, or first vertex repeated at the end); false when it is not closed.</summary>
        private static bool ReadOutline(Polyline polyline, out double[][] polygon, out double[] bulges)
        {
            int n = polyline.NumberOfVertices;
            polygon = null;
            bulges = null;
            if (n < 3)
                return false;
            bool repeated = polyline.GetPoint2dAt(0).GetDistanceTo(polyline.GetPoint2dAt(n - 1)) < 1e-6;
            if (!polyline.Closed && !repeated)
                return false;
            if (repeated)
                n--;
            if (n < 3)
                return false;
            polygon = new double[n][];
            bulges = new double[n];
            for (int i = 0; i < n; i++)
            {
                Point2d p = polyline.GetPoint2dAt(i);
                polygon[i] = new[] { p.X, p.Y };
                bulges[i] = polyline.GetBulgeAt(i);
            }

            return true;
        }

        /// <summary>The smallest closed LWPOLYLINE of model space (not a draft) whose outline holds the point, or null.</summary>
        internal ObjectId PolylineAround(double x, double y)
        {
            ObjectId best = ObjectId.Null;
            double bestArea = double.MaxValue;
            using (Transaction transaction = _document.TransactionManager.StartOpenCloseTransaction())
            {
                BlockTable table = (BlockTable)transaction.GetObject(_document.Database.BlockTableId, OpenMode.ForRead);
                BlockTableRecord model = (BlockTableRecord)transaction.GetObject(table[BlockTableRecord.ModelSpace], OpenMode.ForRead);
                foreach (ObjectId id in model)
                {
                    Polyline polyline = transaction.GetObject(id, OpenMode.ForRead) as Polyline;
                    double[][] polygon;
                    double[] bulges;
                    if (polyline == null || polyline.IsErased || string.Equals(polyline.Layer, RoomsSettings.DraftLayer, StringComparison.OrdinalIgnoreCase)
                        || !ReadOutline(polyline, out polygon, out bulges) || !ReviewGeometry.Contains(polygon, x, y))
                        continue;
                    double area = ReviewGeometry.AreaMm2(polygon, bulges);
                    if (area < bestArea)
                    {
                        best = id;
                        bestArea = area;
                    }
                }

                transaction.Commit();
            }

            return best;
        }

        /// <summary>"Add room", option Polyline: a copy of a closed polyline of the drawing becomes a new draft (source user); the polyline stays.</summary>
        internal string AddFromPolyline(ObjectId source, string id, string kind, string name, Action<string> log)
        {
            Database db = _document.Database;
            double[][] polygon;
            double[] bulges;
            string layer;
            using (Transaction transaction = db.TransactionManager.StartOpenCloseTransaction())
            {
                Polyline polyline = transaction.GetObject(source, OpenMode.ForRead) as Polyline;
                if (polyline == null || polyline.IsErased)
                    return "that is not a polyline";
                layer = polyline.Layer;
                if (string.Equals(layer, RoomsSettings.DraftLayer, StringComparison.OrdinalIgnoreCase))
                    return "that polyline is a draft (a row) already";
                if (!ReadOutline(polyline, out polygon, out bulges))
                    return "that polyline is not closed";
                transaction.Commit();
            }

            double area = ReviewGeometry.AreaMm2(polygon, bulges) / 1e6;
            if (area < ReviewThresholds.MinWritableM2)
                return "that polyline has no area";
            id = id ?? Model.NextIdFor(polygon);
            RoomsWriter.AddDraft(db, SymbolUtilityServices.GetBlockModelSpaceId(db), id, kind, name, polygon, bulges, Model.TextHeight, Model.Region);
            log(string.Format(CultureInfo.InvariantCulture, "\nHVACREVIEW: added {0} from a closed polyline on {1}: {2:0.00} m2 (the polyline stays).", id, layer, area));
            return null;
        }

        /// <summary>
        /// The "Add room" button (in the hidden command): points picked inside rooms (-BOUNDARY), or [Polyline] to pick closed
        /// polylines, until Enter. Each new row is a draft of the user; the whole click is one undo group.
        /// </summary>
        internal void AddInteractive(Action<string> log)
        {
            for (int guard = 0; guard < 1000; guard++)
            {
                Reload();
                Point3d point;
                string answer = AskPoint(_document, out point);
                if (answer == null)
                    return;
                string problem;
                if (answer == "Polyline")
                {
                    ObjectId picked = AskPolyline(_document);
                    if (picked.IsNull)
                        continue;
                    problem = AddFromPolyline(picked, null, "room", "", log);
                }
                else
                {
                    problem = AddFromBoundary(point.X, point.Y, Model.NextIdAt(point.X, point.Y), "room", "", log);
                }

                if (problem != null)
                    log("\nHVACREVIEW: not added: " + problem + ".");
            }
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private static string AskPoint(Document document, out Point3d point)
        {
            Editor editor = document.Editor;
            point = Point3d.Origin;
            PromptPointOptions options = new PromptPointOptions("\nPick a point inside the room to add or [Polyline] <done>: ");
            options.Keywords.Add("Polyline");
            options.AllowNone = true;
            PromptPointResult result = editor.GetPoint(options);
            if (result.Status == PromptStatus.Keyword)
                return "Polyline";
            if (result.Status != PromptStatus.OK)
                return null;
            point = result.Value.TransformBy(editor.CurrentUserCoordinateSystem);
            return "Point";
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private static ObjectId AskPolyline(Document document)
        {
            PromptEntityOptions options = new PromptEntityOptions("\nSelect a closed polyline to copy as a room: ");
            options.SetRejectMessage("\nSelect a polyline.");
            options.AddAllowedClass(typeof(Polyline), true);
            PromptEntityResult result = document.Editor.GetEntity(options);
            return result.Status == PromptStatus.OK ? result.ObjectId : ObjectId.Null;
        }

        /// <summary>
        /// "Recompute from walls" (section 3.C of docs/SIZING_REVIEW_PLAN.md): the objects of the same area (the searched area of the
        /// review, else the box around the drafts) are copied to a new snapshot, arch_rooms.py runs again with the wall layers and
        /// thresholds of the review (lines on HVAC-ROOM-SPLIT count as walls), the rows the user added or changed stay, and the others
        /// are replaced by what was found, in one transaction (the hidden command's undo group). Returns a problem, or null.
        /// </summary>
        private string Recompute(Action<string> log)
        {
            if (Context != null && !Context.HasWallLayers && Context.Snapshots.Count > 0)
                return "this review holds reopened rooms only, its wall layers are not known: edit the outlines by hand, or run HVACROOMS on the plan";
            if (Context == null || !Context.HasWallLayers)
                return "the wall layers of this review are not known (drafts of an older run): run HVACROOMS again";
            double[][] region = Model.Region ?? DraftsBox(1000);
            if (region == null)
                return "no area to search: the review has no searched area and no draft";
            string python;
            string script;
            string problem = RoomsOperation.ResolvePython(out python, out script);
            if (problem != null)
                return problem;

            Database db = _document.Database;
            List<ObjectId> ids = RoomsOperation.ObjectsInRegion(db, region);
            RoomsSettings settings = Context.ToSettings(Model.TextHeight);
            log("\nHVACREVIEW: recompute from walls: " + ids.Count + " objects of the searched area, wall layers " + string.Join(", ", settings.WallLayers)
                + " and " + RoomsSettings.SplitLayer + ".");
            RoomsResult result = RoomsOperation.FindRooms(db, ids, region, settings, python, script, log);
            if (result == null)
                return "arch_rooms.py gave no result (see above); the drafts are unchanged";
            List<RoomItem> found = RoomsOperation.UsableRooms(result, log, db, Model.FloorGapMm, Model.Committed);
            RecomputePlan plan = ReviewMerge.Plan(Model.Rooms, Context, found, (room, taken) => Model.NextIdFor(room.Polygon, taken));

            // The context goes on: the same layers, the new openings, the kept drafts as they were first written, the renamed rows whose
            // name could not be carried (flagged while their outline stays), and the new drafts (a carried row is recorded with the name
            // Python gave it, so it still counts as renamed at the next recompute).
            ReviewContext next = ReviewContext.From(settings, result.Bridges);
            next.FloorGapMm = Model.FloorGapMm;
            // Reopened committed rooms keep their snapshots, else Cancel would erase them instead of restoring them.
            next.Snapshots.AddRange(Context.Snapshots);
            foreach (DraftRoom kept in plan.Kept)
            {
                ReviewOriginal original = Context.Original(kept.Key);
                if (original != null)
                    next.Originals.Add(original);
            }

            foreach (DraftRoom row in plan.NotCarried)
            {
                if (row.Key != null)
                    next.NameNotCarried[row.Key] = ReviewGeometry.ShapeKey(row.Polygon, row.Bulges);
            }

            List<ObjectId> erase = new List<ObjectId>();
            List<DraftRoom> gone = new List<DraftRoom>(plan.Replaced);
            foreach (ReviewCarry carried in plan.Carried)
                gone.Add(carried.Row);
            foreach (DraftRoom replaced in gone)
            {
                ObjectId id = ObjectOf(replaced.Id);
                if (!id.IsNull)
                    erase.Add(id);
            }

            List<string> foundNames;
            List<RoomItem> write = plan.ToWrite(out foundNames);
            RoomsWriter.WriteDrafts(db, SymbolUtilityServices.GetBlockModelSpaceId(db), write, settings, Model.Region, next, erase, foundNames);
            log("\nHVACREVIEW: recompute from walls: " + plan.Summary() + ".");
            LastRecompute = plan;
            return null;
        }

        /// <summary>The last "Recompute from walls" of this session (the tests read it).</summary>
        internal RecomputePlan LastRecompute;

        private double[][] DraftsBox(double margin)
        {
            List<double[]> points = new List<double[]>();
            foreach (DraftRoom room in Model.Rooms)
            {
                if (room.Polygon != null)
                    points.AddRange(room.Polygon);
            }

            double[][] box = RoomsExchangeCore.RegionFromPoints(points);
            if (box == null)
                return null;
            return RoomsExchangeCore.RegionFromPoints(new List<double[]>
            {
                new[] { box[0][0] - margin, box[0][1] - margin }, new[] { box[2][0] + margin, box[2][1] + margin }
            });
        }

        /// <summary>Test mode stand-in for the user drawing a line on HVAC-ROOM-SPLIT (the layer is created as HVACROOMS does).</summary>
        private void DrawSplitLine(double[] a, double[] b)
        {
            Database db = _document.Database;
            RoomsWriter.EnsureLayers(db);
            using (Transaction transaction = db.TransactionManager.StartTransaction())
            {
                BlockTableRecord model = (BlockTableRecord)transaction.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(db), OpenMode.ForWrite);
                Line line = new Line(new Point3d(a[0], a[1], 0), new Point3d(b[0], b[1], 0));
                line.SetDatabaseDefaults(db);
                line.Layer = RoomsSettings.SplitLayer;
                model.AppendEntity(line);
                transaction.AddNewlyCreatedDBObject(line, true);
                transaction.Commit();
            }
        }


        /// <summary>The result of Commit: how many rooms were written, earlier ones replaced, drafts left (invalid outlines).</summary>
        internal sealed class CommitResult
        {
            internal int Written;
            internal int Erased;
            internal int Left;
            internal string Message;
        }

        /// <summary>
        /// Makes the drafts the HVACROOMS result (layer HVAC-ROOM, the HVACAI_ROOM tag, labels), replacing earlier rooms inside the
        /// searched area, in one transaction. Outlines that cannot be written stay drafts.
        /// </summary>
        internal CommitResult Commit()
        {
            Reload();
            ReviewCommit commit = Model.BuildCommit();
            CommitResult result = new CommitResult { Left = commit.Skipped.Count };
            if (commit.Rooms.Count == 0)
            {
                result.Message = "Nothing to write: no valid draft outline.";
                return result;
            }

            List<ObjectId> ids = new List<ObjectId>();
            foreach (DraftRoom draft in commit.Drafts)
                ids.Add(_objects[draft.Key]);
            RoomsSettings settings = new RoomsSettings { TextHeight = Model.TextHeight > 0 ? Model.TextHeight : 250 };
            Extents3d? replaceBox = RoomsOperation.ReplaceBox(Model.Region, commit.Rooms);
            int erased;

            // V3: reopened polylines keep HVACAI_ROOM while on the draft layer; the replace box must never erase them.
            List<ReviewSnapshot> snapshots = new List<ReviewSnapshot>();
            bool anyReopened = false;
            foreach (DraftRoom draft in commit.Drafts)
            {
                ReviewSnapshot snapshot = Context == null ? null : Context.Snapshot(draft.Key);
                snapshots.Add(snapshot);
                anyReopened |= snapshot != null;
            }

            HashSet<string> reopened = new HashSet<string>(StringComparer.Ordinal);
            if (Context != null)
            {
                foreach (ReviewSnapshot snapshot in Context.Snapshots)
                    reopened.Add(snapshot.Handle);
            }

            List<ObjectId> all = RoomsOperation.EarlierRoomEntities(_document.Editor);
            List<ObjectId> earlier = ReviewReopen.WithoutReopened(all, id => id.Handle.ToString(), reopened);

            // docs/ROOM_ORDER_PLAN.md: the rooms are renumbered per floor in list order, skipping the ids of the committed rooms that stay.
            // O5: the same committed rooms (outside the replace box, not reopened) place and number the floors, as in the list.
            Model.UseCommitted(CommittedRoomReader.Read(_document.Database, all, replaceBox, reopened));
            commit = Model.BuildCommit();

            // V5: a reopened room left as a draft (invalid outline) keeps its old label: it is not erased by the replace box.
            List<ObjectId> leftPolylines = new List<ObjectId>();
            List<ReviewSnapshot> leftSnapshots = new List<ReviewSnapshot>();
            foreach (DraftRoom draft in commit.Skipped)
            {
                ReviewSnapshot snapshot = Context == null ? null : Context.Snapshot(draft.Key);
                ObjectId polyline;
                if (snapshot == null || draft.Key == null || !_objects.TryGetValue(draft.Key, out polyline))
                    continue;
                leftPolylines.Add(polyline);
                leftSnapshots.Add(snapshot);
            }

            if (leftPolylines.Count > 0)
            {
                HashSet<ObjectId> keep = new HashSet<ObjectId>(RoomsWriter.ReopenedLabels(_document.Database, earlier, leftPolylines, leftSnapshots));
                earlier.RemoveAll(keep.Contains);
            }

            List<string> notes = new List<string>();
            result.Written = RoomsWriter.CommitDrafts(_document.Database, ids, commit.Rooms, settings,
                earlier, replaceBox, anyReopened ? snapshots : null, notes, out erased);
            result.Erased = erased;
            if (result.Left == 0)
                RemoveContext();
            else if (anyReopened && Context != null)
                DropSnapshots(commit.Drafts);
            result.Message = string.Format(CultureInfo.CurrentCulture, "HVACROOMS: wrote {0} rooms on {1}{2}{3}.", result.Written, RoomsSettings.RoomLayer,
                erased > 0 ? string.Format(CultureInfo.InvariantCulture, " and replaced {0} objects of an earlier run", erased) : "",
                result.Left > 0 ? string.Format(CultureInfo.InvariantCulture, "; {0} invalid outlines were left as drafts", result.Left) : "");
            foreach (string note in notes)
                result.Message += "\n" + note;
            return result;
        }

        /// <summary>Rooms put back by the last Cancel (reopened rooms) and reopened rooms it could not restore (erased by the user for good).</summary>
        internal int Restored;
        internal int RestoreFailed;

        // V3: after a Commit that left drafts, the snapshots of the rooms just written go (the others stay for Cancel / the next Commit).
        private void DropSnapshots(IList<DraftRoom> committed)
        {
            foreach (DraftRoom draft in committed)
            {
                ReviewSnapshot snapshot = Context.Snapshot(draft.Key);
                if (snapshot != null)
                    Context.Snapshots.Remove(snapshot);
            }

            using (Transaction transaction = _document.Database.TransactionManager.StartTransaction())
            {
                RoomsWriter.WriteContext(transaction, _document.Database, Context);
                transaction.Commit();
            }
        }

        /// <summary>
        /// Cancel: erases every new draft and puts every reopened room back (layer, vertices, bulges from its snapshot, draft tag removed,
        /// HVACAI_ROOM / HVACAI_LOAD kept; an outline the user erased is unerased first), one transaction. Returns how many drafts were erased.
        /// </summary>
        internal int Cancel()
        {
            Reload();
            int erased = 0;
            Restored = 0;
            RestoreFailed = 0;
            using (Transaction transaction = _document.Database.TransactionManager.StartTransaction())
            {
                HashSet<string> restored = new HashSet<string>(StringComparer.Ordinal);
                List<ReviewSnapshot> failed = new List<ReviewSnapshot>();
                if (Context != null)
                {
                    foreach (ReviewSnapshot snapshot in Context.Snapshots)
                    {
                        if (Restore(transaction, snapshot))
                        {
                            restored.Add(snapshot.Handle);
                            Restored++;
                        }
                        else
                        {
                            RestoreFailed++;
                            failed.Add(snapshot);
                        }
                    }
                }

                foreach (DraftRoom room in Model.Rooms)
                {
                    if (restored.Contains(room.Key) || (Context != null && Context.Snapshot(room.Key) != null))
                        continue;
                    ObjectId id = ObjectOf(room.Id);
                    if (id.IsNull)
                        continue;
                    transaction.GetObject(id, OpenMode.ForWrite).Erase();
                    erased++;
                }

                if (failed.Count == 0)
                    RoomsWriter.RemoveContext(transaction, _document.Database);
                else
                {
                    // A room that could not be restored stays a reopened draft: HVACREVIEW finds it again and Cancel can retry.
                    ReviewContext left = new ReviewContext();
                    left.Snapshots.AddRange(failed);
                    RoomsWriter.WriteContext(transaction, _document.Database, left);
                }
                transaction.Commit();
            }

            return erased;
        }

        // One nested transaction per room: when a restore fails half way, its changes are rolled back (the inner transaction is
        // disposed without Commit) and the room stays the untouched draft, its snapshot kept for the next Cancel.
        private bool Restore(Transaction outer, ReviewSnapshot snapshot)
        {
            try
            {
                ObjectId id;
                if (!_document.Database.TryGetObjectId(new Handle(Convert.ToInt64(snapshot.Handle, 16)), out id) || id.IsNull)
                    return false;
                using (Transaction transaction = _document.Database.TransactionManager.StartTransaction())
                {
                    if (!RestoreIn(transaction, id, snapshot))
                        return false;
                    transaction.Commit();
                    return true;
                }
            }
            catch (System.Exception)
            {
                return false;
            }
        }

        private static bool RestoreIn(Transaction transaction, ObjectId id, ReviewSnapshot snapshot)
        {
            Polyline polyline = transaction.GetObject(id, OpenMode.ForWrite, true) as Polyline;
            if (polyline == null)
                return false;
            if (polyline.IsErased)
                polyline.Erase(false);
            int n = snapshot.Polygon.Length;
            if (polyline.NumberOfVertices != n)
            {
                // The new vertices go in after the old ones before any is removed: a polyline is never left without vertices.
                int old = polyline.NumberOfVertices;
                for (int i = 0; i < n; i++)
                    polyline.AddVertexAt(old + i, new Point2d(snapshot.Polygon[i][0], snapshot.Polygon[i][1]), snapshot.Bulges[i], 0, 0);
                for (int i = old - 1; i >= 0; i--)
                    polyline.RemoveVertexAt(i);
            }
            else
            {
                for (int i = 0; i < n; i++)
                {
                    polyline.SetPointAt(i, new Point2d(snapshot.Polygon[i][0], snapshot.Polygon[i][1]));
                    polyline.SetBulgeAt(i, snapshot.Bulges[i]);
                }
            }

            polyline.Closed = true;
            using (ResultBuffer clear = new ResultBuffer(new TypedValue((int)DxfCode.ExtendedDataRegAppName, RoomsSettings.DraftXDataApp)))
            {
                polyline.XData = clear;
            }

            polyline.Layer = snapshot.Layer;
            return true;
        }

        // The review context goes with the last draft (Commit of every draft): one more transaction of the same command, undone with it.
        private void RemoveContext()
        {
            using (Transaction transaction = _document.Database.TransactionManager.StartTransaction())
            {
                RoomsWriter.RemoveContext(transaction, _document.Database);
                transaction.Commit();
            }

            Context = null;
        }

        public void Dispose()
        {
            ClearHighlight();
            ClearLabels();
            ClearBridges();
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

        /// <summary>The drafts in a drawing, without starting a session (HVACROOMS asks what to do with earlier drafts).</summary>
        internal static List<ObjectId> FindDrafts(Document document)
        {
            List<ObjectId> found = new List<ObjectId>();
            using (document.LockDocument())
            using (Transaction transaction = document.TransactionManager.StartOpenCloseTransaction())
            {
                BlockTable table = (BlockTable)transaction.GetObject(document.Database.BlockTableId, OpenMode.ForRead);
                BlockTableRecord model = (BlockTableRecord)transaction.GetObject(table[BlockTableRecord.ModelSpace], OpenMode.ForRead);
                foreach (ObjectId id in model)
                {
                    Polyline polyline = transaction.GetObject(id, OpenMode.ForRead) as Polyline;
                    if (polyline != null && !polyline.IsErased && polyline.Closed
                        && string.Equals(polyline.Layer, RoomsSettings.DraftLayer, StringComparison.OrdinalIgnoreCase))
                        found.Add(id);
                }

                transaction.Commit();
            }

            return found;
        }

        internal static int EraseObjects(Document document, IEnumerable<ObjectId> ids)
        {
            int erased = 0;
            using (Transaction transaction = document.Database.TransactionManager.StartTransaction())
            {
                foreach (ObjectId id in ids)
                {
                    transaction.GetObject(id, OpenMode.ForWrite).Erase();
                    erased++;
                }

                transaction.Commit();
            }

            return erased;
        }
    }
}
