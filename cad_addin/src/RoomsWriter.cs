using System;
using System.Collections.Generic;
using Autodesk.AutoCAD.Colors;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using HvacAiCadAddin.Review;
using HvacAiCadAddin.Load;
using HvacAiCadAddin.Units;

namespace HvacAiCadAddin.Rooms
{
    // Writes the HVACROOMS result in one transaction (one undo group): a closed LWPOLYLINE per room on
    // HVAC-ROOM (shafts in colour 6) and an MText label on HVAC-ROOM-TEXT, both tagged with the
    // HVACAI_ROOM xdata (id, kind, name, area). Room polylines and labels of an earlier run inside the
    // same area are erased first, so running the command again replaces them.
    internal static class RoomsWriter
    {
        /// <summary>Creates the three HVACROOMS layers when missing (the split layer is for the user).</summary>
        internal static void EnsureLayers(Database db)
        {
            using (Transaction transaction = db.TransactionManager.StartTransaction())
            {
                EnsureLayer(transaction, db, RoomsSettings.RoomLayer, RoomsSettings.RoomLayerColor);
                EnsureLayer(transaction, db, RoomsSettings.TextLayer, RoomsSettings.TextLayerColor);
                EnsureLayer(transaction, db, RoomsSettings.SplitLayer, RoomsSettings.SplitLayerColor);
                transaction.Commit();
            }
        }

        private static void EnsureRegApp(Transaction transaction, Database db, string name)
        {
            RegAppTable table = (RegAppTable)transaction.GetObject(db.RegAppTableId, OpenMode.ForRead);
            if (table.Has(name))
                return;
            table.UpgradeOpen();
            RegAppTableRecord record = new RegAppTableRecord { Name = name };
            table.Add(record);
            transaction.AddNewlyCreatedDBObject(record, true);
        }

        private static void EnsureLayer(Transaction transaction, Database db, string name, short colour, bool plottable = true)
        {
            LayerTable table = (LayerTable)transaction.GetObject(db.LayerTableId, OpenMode.ForRead);
            if (table.Has(name))
                return;
            table.UpgradeOpen();
            LayerTableRecord record = new LayerTableRecord
            {
                Name = name,
                Color = Color.FromColorIndex(ColorMethod.ByAci, colour)
            };
            if (!plottable)
                record.IsPlottable = false;
            table.Add(record);
            transaction.AddNewlyCreatedDBObject(record, true);
        }

        /// <summary>
        /// Erases the given earlier HVACROOMS entities whose extents centre lies in the box, then writes
        /// the rooms. Returns false (writing nothing) when there is nothing usable.
        /// </summary>
        internal static bool Write(
            Database db, ObjectId spaceId, IList<RoomItem> rooms, RoomsSettings settings,
            IEnumerable<ObjectId> earlier, Extents3d? replaceBox, out int written, out int erased)
        {
            written = 0;
            erased = 0;
            if (rooms.Count == 0)
                return false;

            using (Transaction transaction = db.TransactionManager.StartTransaction())
            {
                EnsureLayer(transaction, db, RoomsSettings.RoomLayer, RoomsSettings.RoomLayerColor);
                EnsureLayer(transaction, db, RoomsSettings.TextLayer, RoomsSettings.TextLayerColor);
                EnsureLayer(transaction, db, RoomsSettings.SplitLayer, RoomsSettings.SplitLayerColor);
                EnsureRegApp(transaction, db, RoomsSettings.XDataApp);

                if (replaceBox.HasValue)
                    erased = EraseEarlier(transaction, earlier, replaceBox.Value);

                BlockTableRecord space = (BlockTableRecord)transaction.GetObject(spaceId, OpenMode.ForWrite);
                foreach (RoomItem room in rooms)
                {
                    if (!RoomsExchangeCore.IsUsable(room))
                        continue;
                    AddRoom(transaction, db, space, room, settings);
                    written++;
                }

                transaction.Commit();
            }

            return written > 0;
        }

        private static int EraseEarlier(Transaction transaction, IEnumerable<ObjectId> earlier, Extents3d box)
        {
            int erased = 0;
            foreach (ObjectId id in earlier)
            {
                // The old label of a reopened room is erased earlier in the same transaction: opening it again would throw eWasErased.
                if (id.IsNull || id.IsErased)
                    continue;
                Entity entity = transaction.GetObject(id, OpenMode.ForRead) as Entity;
                if (entity == null || entity.IsErased)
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

                double x = (extents.MinPoint.X + extents.MaxPoint.X) / 2;
                double y = (extents.MinPoint.Y + extents.MaxPoint.Y) / 2;
                if (x < box.MinPoint.X || x > box.MaxPoint.X || y < box.MinPoint.Y || y > box.MaxPoint.Y)
                    continue;
                entity.UpgradeOpen();
                entity.Erase();
                erased++;
            }

            return erased;
        }

        private static void AddRoom(Transaction transaction, Database db, BlockTableRecord space, RoomItem room, RoomsSettings settings)
        {
            Polyline polyline = AddOutline(transaction, db, space, room.Polygon, null, RoomsSettings.RoomLayer, room.IsShaft);
            using (ResultBuffer tag = new ResultBuffer(
                new TypedValue((int)DxfCode.ExtendedDataRegAppName, RoomsSettings.XDataApp),
                new TypedValue((int)DxfCode.ExtendedDataAsciiString, room.Id ?? ""),
                new TypedValue((int)DxfCode.ExtendedDataAsciiString, room.Kind ?? "room"),
                new TypedValue((int)DxfCode.ExtendedDataAsciiString, room.Name ?? ""),
                new TypedValue((int)DxfCode.ExtendedDataReal, room.AreaM2)))
            {
                polyline.XData = tag;
            }

            AddLabel(transaction, db, space, room, settings.TextHeight);
        }

        // A closed LWPOLYLINE on the layer (a shaft in colour 6), appended to the space. The caller sets its xdata after the append
        // (ZWCAD resolves the application name against the entity's own database).
        private static Polyline AddOutline(Transaction transaction, Database db, BlockTableRecord space, double[][] polygon,
            double[] bulges, string layer, bool shaft)
        {
            Polyline polyline = new Polyline();
            polyline.SetDatabaseDefaults(db);
            for (int i = 0; i < polygon.Length; i++)
                polyline.AddVertexAt(i, new Point2d(polygon[i][0], polygon[i][1]), bulges != null && i < bulges.Length ? bulges[i] : 0, 0, 0);
            polyline.Closed = true;
            polyline.Layer = layer;
            if (shaft)
                polyline.ColorIndex = RoomsSettings.ShaftColor;
            space.AppendEntity(polyline);
            transaction.AddNewlyCreatedDBObject(polyline, true);
            return polyline;
        }

        private static MText AddLabel(Transaction transaction, Database db, BlockTableRecord space, RoomItem room, double textHeight)
        {
            Point2d at = LabelPoint(room);
            MText label = new MText();
            label.SetDatabaseDefaults(db);
            label.Location = new Point3d(at.X, at.Y, 0);
            label.TextHeight = textHeight;
            label.Attachment = AttachmentPoint.MiddleCenter;
            label.Contents = RoomsExchangeCore.LabelText(room);
            label.Layer = RoomsSettings.TextLayer;
            space.AppendEntity(label);
            transaction.AddNewlyCreatedDBObject(label, true);
            using (ResultBuffer tag = new ResultBuffer(
                new TypedValue((int)DxfCode.ExtendedDataRegAppName, RoomsSettings.XDataApp),
                new TypedValue((int)DxfCode.ExtendedDataAsciiString, room.Id ?? ""),
                new TypedValue((int)DxfCode.ExtendedDataAsciiString, "label")))
            {
                label.XData = tag;
            }

            return label;
        }

        // ---- draft rooms of the palette review (phase C1 of docs/SIZING_REVIEW_PLAN.md)

        /// <summary>The tag of a draft (see <see cref="RoomsSettings.DraftXDataApp"/>).</summary>
        internal static ResultBuffer DraftTag(string id, string kind, string name, string source, double[] label, double labelArea,
            double textHeight, double[][] region)
        {
            bool hasRegion = region != null && region.Length >= 3;
            double minX = hasRegion ? region[0][0] : 0, minY = hasRegion ? region[0][1] : 0;
            double maxX = hasRegion ? region[2][0] : 0, maxY = hasRegion ? region[2][1] : 0;
            return new ResultBuffer(
                new TypedValue((int)DxfCode.ExtendedDataRegAppName, RoomsSettings.DraftXDataApp),
                new TypedValue((int)DxfCode.ExtendedDataAsciiString, id ?? ""),
                new TypedValue((int)DxfCode.ExtendedDataAsciiString, kind ?? "room"),
                new TypedValue((int)DxfCode.ExtendedDataAsciiString, name ?? ""),
                new TypedValue((int)DxfCode.ExtendedDataAsciiString, source ?? "auto"),
                new TypedValue((int)DxfCode.ExtendedDataReal, label != null && label.Length >= 2 ? label[0] : 0),
                new TypedValue((int)DxfCode.ExtendedDataReal, label != null && label.Length >= 2 ? label[1] : 0),
                new TypedValue((int)DxfCode.ExtendedDataReal, labelArea),
                new TypedValue((int)DxfCode.ExtendedDataReal, textHeight),
                new TypedValue((int)DxfCode.ExtendedDataInteger16, (short)(hasRegion ? 1 : 0)),
                new TypedValue((int)DxfCode.ExtendedDataReal, minX),
                new TypedValue((int)DxfCode.ExtendedDataReal, minY),
                new TypedValue((int)DxfCode.ExtendedDataReal, maxX),
                new TypedValue((int)DxfCode.ExtendedDataReal, maxY));
        }

        /// <summary>
        /// Writes the rooms as drafts (one transaction = one undo group): a closed outline per room on the draft layer (shafts in
        /// colour 6) tagged with the draft application, nothing else. Returns the number written.
        /// </summary>
        internal static int WriteDrafts(Database db, ObjectId spaceId, IList<RoomItem> rooms, RoomsSettings settings, double[][] region)
        {
            return WriteDrafts(db, spaceId, rooms, settings, region, null, null);
        }

        /// <summary>
        /// The same, and (phase C3) the review context: every draft written is recorded in it (handle, id, kind, name, shape key,
        /// X mark) and the context is stored in the drawing (<see cref="WriteContext"/>), all in the same transaction. Drafts listed
        /// in <paramref name="erase"/> are erased first ("Recompute from walls" replaces them). <paramref name="foundNames"/> (optional,
        /// one per room, null = the room's own name) is the name recorded as written when a draft carries the user's name instead.
        /// </summary>
        internal static int WriteDrafts(Database db, ObjectId spaceId, IList<RoomItem> rooms, RoomsSettings settings, double[][] region,
            ReviewContext context, IEnumerable<ObjectId> erase, IList<string> foundNames = null)
        {
            int written = 0;
            using (Transaction transaction = db.TransactionManager.StartTransaction())
            {
                EnsureLayer(transaction, db, RoomsSettings.DraftLayer, RoomsSettings.DraftLayerColor, false);
                EnsureRegApp(transaction, db, RoomsSettings.DraftXDataApp);
                if (erase != null)
                {
                    foreach (ObjectId id in erase)
                    {
                        DBObject old = transaction.GetObject(id, OpenMode.ForWrite, true);
                        if (!old.IsErased)
                            old.Erase();
                    }
                }

                BlockTableRecord space = (BlockTableRecord)transaction.GetObject(spaceId, OpenMode.ForWrite);
                for (int i = 0; i < rooms.Count; i++)
                {
                    RoomItem room = rooms[i];
                    if (!RoomsExchangeCore.IsUsable(room))
                        continue;
                    Polyline polyline = AddOutline(transaction, db, space, room.Polygon, null, RoomsSettings.DraftLayer, room.IsShaft);
                    using (ResultBuffer tag = DraftTag(room.Id, room.Kind, room.Name, "auto", room.LabelPoint,
                        room.LabelAreaM2.HasValue ? room.LabelAreaM2.Value : 0, settings.TextHeight, region))
                    {
                        polyline.XData = tag;
                    }

                    if (context != null)
                        context.AddOriginal(polyline.Handle.ToString(), room, foundNames != null && i < foundNames.Count ? foundNames[i] : null);
                    written++;
                }

                if (context != null)
                    WriteContext(transaction, db, context);
                transaction.Commit();
            }

            return written;
        }

        // ---- the review context (phase C3): one xrecord in the named objects dictionary, written with the drafts

        /// <summary>Reads the review context of the drawing, or null when there is none (or it cannot be read).</summary>
        internal static ReviewContext ReadContext(Transaction transaction, Database db)
        {
            DBDictionary dictionary = (DBDictionary)transaction.GetObject(db.NamedObjectsDictionaryId, OpenMode.ForRead);
            if (!dictionary.Contains(RoomsSettings.ReviewContextKey))
                return null;
            Xrecord record = transaction.GetObject(dictionary.GetAt(RoomsSettings.ReviewContextKey), OpenMode.ForRead) as Xrecord;
            if (record == null || record.Data == null)
                return null;
            List<KeyValuePair<int, object>> values = new List<KeyValuePair<int, object>>();
            using (ResultBuffer data = record.Data)
            {
                foreach (TypedValue value in data.AsArray())
                    values.Add(new KeyValuePair<int, object>(value.TypeCode, value.Value));
            }

            return ReviewContext.Decode(values);
        }

        /// <summary>Stores the review context (replacing an earlier one) in the transaction of the caller.</summary>
        internal static void WriteContext(Transaction transaction, Database db, ReviewContext context)
        {
            using (ResultBuffer data = new ResultBuffer())
            {
                foreach (KeyValuePair<int, object> pair in context.Encode())
                    data.Add(new TypedValue(pair.Key, pair.Value));

                DBDictionary dictionary = (DBDictionary)transaction.GetObject(db.NamedObjectsDictionaryId, OpenMode.ForRead);
                if (dictionary.Contains(RoomsSettings.ReviewContextKey))
                {
                    Xrecord existing = transaction.GetObject(dictionary.GetAt(RoomsSettings.ReviewContextKey), OpenMode.ForWrite) as Xrecord;
                    if (existing != null)
                    {
                        existing.Data = data;
                        return;
                    }

                    RemoveContext(transaction, db);
                }

                dictionary.UpgradeOpen();
                Xrecord record = new Xrecord { Data = data };
                dictionary.SetAt(RoomsSettings.ReviewContextKey, record);
                transaction.AddNewlyCreatedDBObject(record, true);
            }
        }

        /// <summary>Removes the review context (Commit wrote every draft, or Cancel); undone with the command.</summary>
        internal static void RemoveContext(Transaction transaction, Database db)
        {
            DBDictionary dictionary = (DBDictionary)transaction.GetObject(db.NamedObjectsDictionaryId, OpenMode.ForRead);
            if (!dictionary.Contains(RoomsSettings.ReviewContextKey))
                return;
            DBObject record = transaction.GetObject(dictionary.GetAt(RoomsSettings.ReviewContextKey), OpenMode.ForWrite);
            dictionary.UpgradeOpen();
            dictionary.Remove(RoomsSettings.ReviewContextKey);
            record.Erase();
        }

        /// <summary>
        /// Reopens committed rooms in place (docs/REVIEW_REOPEN_PLAN.md, V2), one transaction: each closed polyline on the room layer
        /// with HVACAI_ROOM data gets a snapshot in the review context, moves to the draft layer and gets the draft tag. HVACAI_ROOM and
        /// HVACAI_LOAD are kept. Returns the number reopened.
        /// </summary>
        internal static int ReopenRooms(Database db, IList<ObjectId> ids, double textHeight)
        {
            int count = 0;
            using (Transaction transaction = db.TransactionManager.StartTransaction())
            {
                EnsureLayer(transaction, db, RoomsSettings.DraftLayer, RoomsSettings.DraftLayerColor, false);
                EnsureRegApp(transaction, db, RoomsSettings.DraftXDataApp);
                ReviewContext context = ReadContext(transaction, db) ?? new ReviewContext();
                foreach (ObjectId id in ids)
                {
                    Polyline polyline = transaction.GetObject(id, OpenMode.ForRead) as Polyline;
                    if (polyline == null || polyline.IsErased || !polyline.Closed
                        || !string.Equals(polyline.Layer, RoomsSettings.RoomLayer, StringComparison.OrdinalIgnoreCase))
                        continue;
                    string handle = polyline.Handle.ToString();
                    if (context.Snapshot(handle) != null)
                        continue;
                    List<object> values = new List<object>();
                    using (ResultBuffer xdata = polyline.GetXDataForApplication(RoomsSettings.XDataApp))
                    {
                        if (xdata == null)
                            continue;
                        foreach (TypedValue value in xdata.AsArray())
                            values.Add(value.Value);
                    }

                    DraftRoom room = ReviewReopen.DraftFromRoomXData(handle, values);
                    if (room == null)
                        continue;

                    int n = polyline.NumberOfVertices;
                    double[][] polygon = new double[n][];
                    double[] bulges = new double[n];
                    for (int i = 0; i < n; i++)
                    {
                        Point2d p = polyline.GetPoint2dAt(i);
                        polygon[i] = new[] { p.X, p.Y };
                        bulges[i] = polyline.GetBulgeAt(i);
                    }

                    context.Snapshots.Add(ReviewSnapshot.Of(handle, polyline.Layer, polygon, bulges));
                    polyline.UpgradeOpen();
                    polyline.Layer = RoomsSettings.DraftLayer;
                    using (ResultBuffer tag = DraftTag(room.Id, room.Kind, room.Name, room.Source, null, room.LabelAreaM2, textHeight, null))
                    {
                        polyline.XData = tag;
                    }

                    count++;
                }

                if (count > 0)
                    WriteContext(transaction, db, context);
                transaction.Commit();
            }

            return count;
        }

        /// <summary>Adds one draft outline the user asked for (an "add outline" edit); returns its object id.</summary>
        internal static ObjectId AddDraft(Database db, ObjectId spaceId, string id, string kind, string name, double[][] polygon,
            double textHeight, double[][] region)
        {
            return AddDraft(db, spaceId, id, kind, name, polygon, null, textHeight, region);
        }

        /// <summary>The same with arcs (bulges per vertex): an outline taken from a boundary or a polyline of the drawing (phase C3).</summary>
        internal static ObjectId AddDraft(Database db, ObjectId spaceId, string id, string kind, string name, double[][] polygon,
            double[] bulges, double textHeight, double[][] region)
        {
            using (Transaction transaction = db.TransactionManager.StartTransaction())
            {
                EnsureLayer(transaction, db, RoomsSettings.DraftLayer, RoomsSettings.DraftLayerColor, false);
                EnsureRegApp(transaction, db, RoomsSettings.DraftXDataApp);
                BlockTableRecord space = (BlockTableRecord)transaction.GetObject(spaceId, OpenMode.ForWrite);
                Polyline polyline = AddOutline(transaction, db, space, polygon, bulges, RoomsSettings.DraftLayer, kind == "shaft");
                using (ResultBuffer tag = DraftTag(id, kind, name, "user", null, 0, textHeight, region))
                {
                    polyline.XData = tag;
                }

                ObjectId created = polyline.ObjectId;
                transaction.Commit();
                return created;
            }
        }

        /// <summary>
        /// Commit: the earlier HVACROOMS objects inside the box are erased, then each draft becomes a room in place (layer
        /// HVAC-ROOM, colour ByLayer or 6 for a shaft, the draft tag replaced by the HVACAI_ROOM tag) and gets its label.
        /// One transaction.
        /// </summary>
        internal static int CommitDrafts(Database db, IList<ObjectId> drafts, IList<RoomItem> rooms, RoomsSettings settings,
            IEnumerable<ObjectId> earlier, Extents3d? replaceBox, out int erased)
        {
            return CommitDrafts(db, drafts, rooms, settings, earlier, replaceBox, null, null, out erased);
        }

        /// <summary>
        /// As above; <paramref name="snapshots"/> (aligned with the drafts, null entries for new drafts) marks the reopened rooms
        /// (docs/REVIEW_REOPEN_PLAN.md, V3): their old label is erased wherever it is, their HVACAI_LOAD is recomputed (rewritten, the new
        /// label carries it) and a note is added to <paramref name="notes"/> when the kW changed. The caller leaves the reopened polylines
        /// out of <paramref name="earlier"/>.
        /// </summary>
        internal static int CommitDrafts(Database db, IList<ObjectId> drafts, IList<RoomItem> rooms, RoomsSettings settings,
            IEnumerable<ObjectId> earlier, Extents3d? replaceBox, IList<ReviewSnapshot> snapshots, IList<string> notes, out int erased)
        {
            erased = 0;
            int written = 0;
            List<ObjectId> earlierList = earlier == null ? new List<ObjectId>() : new List<ObjectId>(earlier);
            using (Transaction transaction = db.TransactionManager.StartTransaction())
            {
                EnsureLayer(transaction, db, RoomsSettings.RoomLayer, RoomsSettings.RoomLayerColor);
                EnsureLayer(transaction, db, RoomsSettings.TextLayer, RoomsSettings.TextLayerColor);
                EnsureLayer(transaction, db, RoomsSettings.SplitLayer, RoomsSettings.SplitLayerColor);
                EnsureRegApp(transaction, db, RoomsSettings.XDataApp);

                if (snapshots != null)
                    EraseOldLabels(transaction, earlierList, drafts, rooms, snapshots);
                if (replaceBox.HasValue)
                    erased = EraseEarlier(transaction, earlierList, replaceBox.Value);

                for (int i = 0; i < drafts.Count; i++)
                {
                    RoomItem room = rooms[i];
                    ReviewSnapshot snapshot = snapshots != null && i < snapshots.Count ? snapshots[i] : null;
                    Polyline polyline = (Polyline)transaction.GetObject(drafts[i], OpenMode.ForWrite);
                    BlockTableRecord space = (BlockTableRecord)transaction.GetObject(polyline.OwnerId, OpenMode.ForWrite);
                    polyline.Layer = RoomsSettings.RoomLayer;
                    polyline.ColorIndex = room.IsShaft ? RoomsSettings.ShaftColor : (short)256;
                    using (ResultBuffer clear = new ResultBuffer(new TypedValue((int)DxfCode.ExtendedDataRegAppName, RoomsSettings.DraftXDataApp)))
                    {
                        polyline.XData = clear;
                    }

                    using (ResultBuffer tag = new ResultBuffer(
                        new TypedValue((int)DxfCode.ExtendedDataRegAppName, RoomsSettings.XDataApp),
                        new TypedValue((int)DxfCode.ExtendedDataAsciiString, room.Id ?? ""),
                        new TypedValue((int)DxfCode.ExtendedDataAsciiString, room.Kind ?? "room"),
                        new TypedValue((int)DxfCode.ExtendedDataAsciiString, room.Name ?? ""),
                        new TypedValue((int)DxfCode.ExtendedDataReal, room.AreaM2)))
                    {
                        polyline.XData = tag;
                    }

                    MText label = AddLabel(transaction, db, space, room, settings.TextHeight);
                    if (snapshot != null)
                        UpdateReopenedLoad(transaction, polyline, room, snapshot, label, notes);
                    written++;
                }

                transaction.Commit();
            }

            return written;
        }

        // V3: the old label of each reopened room is erased, inside the replace box or not.
        private static void EraseOldLabels(Transaction transaction, IList<ObjectId> earlier, IList<ObjectId> drafts, IList<RoomItem> rooms,
            IList<ReviewSnapshot> snapshots)
        {
            List<string> fallback = new List<string>();
            foreach (RoomItem room in rooms)
                fallback.Add(room.Id);
            foreach (ObjectId label in OldLabels(transaction, earlier, drafts, fallback, snapshots))
            {
                if (label.IsNull || label.IsErased)
                    continue;
                transaction.GetObject(label, OpenMode.ForWrite).Erase();
            }
        }

        /// <summary>
        /// V5: the old labels of reopened rooms that Commit leaves as drafts (invalid outlines); the caller keeps them out of the
        /// replace-box erase list, so a room that stays a draft keeps its label.
        /// </summary>
        internal static List<ObjectId> ReopenedLabels(Database db, IEnumerable<ObjectId> earlier, IList<ObjectId> polylines,
            IList<ReviewSnapshot> snapshots)
        {
            List<ObjectId> labels = new List<ObjectId>();
            using (Transaction transaction = db.TransactionManager.StartTransaction())
            {
                foreach (ObjectId label in OldLabels(transaction, new List<ObjectId>(earlier), polylines, null, snapshots))
                {
                    if (!label.IsNull)
                        labels.Add(label);
                }

                transaction.Commit();
            }

            return labels;
        }

        // The old label of each reopened polyline (aligned with it; ObjectId.Null when none or no snapshot): among the HVACAI_ROOM labels
        // of "earlier", one carrying the id the room had when it was committed (the reopened polyline still holds it in HVACAI_ROOM, the row
        // may have been renamed in the review; else fallbackIds[i]) and nearest to the old outline (ReviewReopen.NearestLabelIndex). A label
        // is given to one room only.
        private static List<ObjectId> OldLabels(Transaction transaction, IList<ObjectId> earlier, IList<ObjectId> polylines,
            IList<string> fallbackIds, IList<ReviewSnapshot> snapshots)
        {
            List<ObjectId> found = new List<ObjectId>();
            Dictionary<string, List<MText>> byId = null;
            for (int i = 0; i < polylines.Count; i++)
            {
                found.Add(ObjectId.Null);
                if (snapshots == null || i >= snapshots.Count || snapshots[i] == null)
                    continue;
                if (byId == null)
                    byId = LabelsById(transaction, earlier);
                string oldId = CommittedId(transaction, polylines[i])
                    ?? (fallbackIds != null && i < fallbackIds.Count ? fallbackIds[i] : null) ?? "";
                List<MText> candidates;
                if (!byId.TryGetValue(oldId, out candidates) || candidates.Count == 0)
                    continue;
                List<double[]> points = new List<double[]>();
                foreach (MText text in candidates)
                    points.Add(new[] { text.Location.X, text.Location.Y });
                int index = ReviewReopen.NearestLabelIndex(points, snapshots[i].Polygon);
                if (index < 0)
                    continue;
                found[i] = candidates[index].ObjectId;
                candidates.RemoveAt(index);
            }

            return found;
        }

        private static Dictionary<string, List<MText>> LabelsById(Transaction transaction, IEnumerable<ObjectId> earlier)
        {
            Dictionary<string, List<MText>> byId = new Dictionary<string, List<MText>>(StringComparer.Ordinal);
            foreach (ObjectId id in earlier)
            {
                if (id.IsNull || id.IsErased)
                    continue;
                MText text = transaction.GetObject(id, OpenMode.ForRead) as MText;
                if (text == null || text.IsErased)
                    continue;
                using (ResultBuffer buffer = text.GetXDataForApplication(RoomsSettings.XDataApp))
                {
                    if (buffer == null)
                        continue;
                    TypedValue[] values = buffer.AsArray();
                    if (values.Length < 3 || !string.Equals(values[2].Value as string, "label", StringComparison.Ordinal))
                        continue;
                    string roomId = values[1].Value as string ?? "";
                    List<MText> list;
                    if (!byId.TryGetValue(roomId, out list))
                        byId[roomId] = list = new List<MText>();
                    list.Add(text);
                }
            }

            return byId;
        }

        // The id in the HVACAI_ROOM xdata of a polyline (a reopened room keeps it on the draft layer), or null.
        private static string CommittedId(Transaction transaction, ObjectId id)
        {
            if (id.IsNull || id.IsErased)
                return null;
            Entity entity = transaction.GetObject(id, OpenMode.ForRead) as Entity;
            if (entity == null)
                return null;
            using (ResultBuffer buffer = entity.GetXDataForApplication(RoomsSettings.XDataApp))
            {
                if (buffer == null)
                    return null;
                TypedValue[] values = buffer.AsArray();
                return values.Length > 1 ? values[1].Value as string : null;
            }
        }

        // V3: HVACAI_LOAD of a reopened room is rewritten with the kW of the new outline and the new label carries it.
        private static void UpdateReopenedLoad(Transaction transaction, Polyline polyline, RoomItem room, ReviewSnapshot snapshot,
            MText label, IList<string> notes)
        {
            List<object> values = new List<object>();
            using (ResultBuffer buffer = polyline.GetXDataForApplication(LoadSettings.XDataApp))
            {
                if (buffer == null)
                    return;
                foreach (TypedValue value in buffer.AsArray())
                    values.Add(value.Value);
            }

            RoomTags.LoadTag load = RoomTags.ParseLoad(values);
            if (load == null)
                return;
            int n = polyline.NumberOfVertices;
            double[][] polygon = new double[n][];
            double[] bulges = new double[n];
            for (int i = 0; i < n; i++)
            {
                Point2d p = polyline.GetPoint2dAt(i);
                polygon[i] = new[] { p.X, p.Y };
                bulges[i] = polyline.GetBulgeAt(i);
            }

            bool cooled = load.WattsPerM2 > 0;
            double kw = ReviewReopen.RecomputeLoadKw(snapshot.Shape, ReviewGeometry.ShapeKey(polygon, bulges), room.AreaM2,
                load.WattsPerM2, cooled, load.SafetyFactor, load.LoadKw);
            using (ResultBuffer tag = new ResultBuffer(
                new TypedValue((int)DxfCode.ExtendedDataRegAppName, LoadSettings.XDataApp),
                new TypedValue((int)DxfCode.ExtendedDataAsciiString, load.RoomType ?? "other"),
                new TypedValue((int)DxfCode.ExtendedDataReal, load.WattsPerM2),
                new TypedValue((int)DxfCode.ExtendedDataReal, kw),
                new TypedValue((int)DxfCode.ExtendedDataReal, load.SafetyFactor)))
            {
                polyline.XData = tag;
            }

            label.Contents = LoadCore.LabelWithLoad(label.Contents, kw, cooled);
            string note = ReviewReopen.LoadChangeMessage(room.Name, room.Id, load.LoadKw, kw);
            if (note != null && notes != null)
                notes.Add(note);
        }

        internal static Point2d LabelPoint(RoomItem room)
        {
            if (room.LabelPoint != null && room.LabelPoint.Length >= 2)
                return new Point2d(room.LabelPoint[0], room.LabelPoint[1]);
            double x = 0, y = 0;
            foreach (double[] p in room.Polygon)
            {
                x += p[0];
                y += p[1];
            }

            return new Point2d(x / room.Polygon.Length, y / room.Polygon.Length);
        }
    }
}
