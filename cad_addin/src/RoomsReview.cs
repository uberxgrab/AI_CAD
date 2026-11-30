using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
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
        private readonly Dictionary<string, ObjectId> _objects = new Dictionary<string, ObjectId>(StringComparer.Ordinal);

        internal readonly ReviewModel Model = new ReviewModel();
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
                    || string.Equals(polyline.Layer, RoomsSettings.DraftLayer, StringComparison.OrdinalIgnoreCase);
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
            using (_document.LockDocument())
            using (Transaction transaction = _document.TransactionManager.StartOpenCloseTransaction())
            {
                BlockTable table = (BlockTable)transaction.GetObject(_document.Database.BlockTableId, OpenMode.ForRead);
                BlockTableRecord model = (BlockTableRecord)transaction.GetObject(table[BlockTableRecord.ModelSpace], OpenMode.ForRead);
                foreach (ObjectId id in model)
                {
                    Polyline polyline = transaction.GetObject(id, OpenMode.ForRead) as Polyline;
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
            Model.Sync(read);
            _objects.Clear();
            foreach (KeyValuePair<string, ObjectId> pair in objects)
                _objects[pair.Key] = pair.Value;
            Dirty = false;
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
                    Flags = ReviewModel.FlagText(room),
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

        private static void AddTransient(Entity entity, List<Entity> into)
        {
            Autodesk.AutoCAD.GraphicsInterface.TransientManager.CurrentTransientManager.AddTransient(
                entity, Autodesk.AutoCAD.GraphicsInterface.TransientDrawingMode.DirectTopmost, 128, new IntegerCollection());
            into.Add(entity);
        }

        private static void Erase(List<Entity> shown)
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
                label.ColorIndex = ReviewModel.Flags(room).Count > 0 ? (short)1 : (short)4;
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
        private static void SetPickfirst(Document document, ObjectId[] ids)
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
        private static void ZoomToBox(Document document, double minX, double minY, double maxX, double maxY)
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
        internal string Apply(ReviewEdit edit)
        {
            Reload();
            Database db = _document.Database;
            if (edit.Kind == ReviewEditKind.Add)
            {
                RoomsWriter.AddDraft(db, SymbolUtilityServices.GetBlockModelSpaceId(db), edit.NewId, edit.RoomKind, edit.Name, edit.Points,
                    Model.TextHeight, Model.Region);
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
            result.Written = RoomsWriter.CommitDrafts(_document.Database, ids, commit.Rooms, settings,
                RoomsOperation.EarlierRoomEntities(_document.Editor), replaceBox, out erased);
            result.Erased = erased;
            result.Message = string.Format(CultureInfo.CurrentCulture, "HVACROOMS: wrote {0} rooms on {1}{2}{3}.", result.Written, RoomsSettings.RoomLayer,
                erased > 0 ? string.Format(CultureInfo.InvariantCulture, " and replaced {0} objects of an earlier run", erased) : "",
                result.Left > 0 ? string.Format(CultureInfo.InvariantCulture, "; {0} invalid outlines were left as drafts", result.Left) : "");
            return result;
        }

        /// <summary>Cancel: erases every draft (one transaction); nothing else is touched. Returns how many.</summary>
        internal int Cancel()
        {
            Reload();
            int erased = 0;
            using (Transaction transaction = _document.Database.TransactionManager.StartTransaction())
            {
                foreach (DraftRoom room in Model.Rooms)
                {
                    ObjectId id = ObjectOf(room.Id);
                    if (id.IsNull)
                        continue;
                    transaction.GetObject(id, OpenMode.ForWrite).Erase();
                    erased++;
                }

                transaction.Commit();
            }

            return erased;
        }

        public void Dispose()
        {
            ClearHighlight();
            ClearLabels();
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
