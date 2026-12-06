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
                EnsureLayer(transaction, db, RoomsSettings.FloorLayer, RoomsSettings.FloorLayerColor, false);
                transaction.Commit();
            }
        }

        /// <summary>
        /// O5: creates layer HVAC-FLOOR (not plotted, colour 30) when missing, so the user only draws the floor frames on it; HVACROOMS
        /// and HVACREVIEW call it at their start. The add-in never draws a frame.
        /// </summary>
        internal static void EnsureFloorLayer(Database db)
        {
            using (Transaction transaction = db.TransactionManager.StartTransaction())
            {
                EnsureLayer(transaction, db, RoomsSettings.FloorLayer, RoomsSettings.FloorLayerColor, false);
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
                EnsureLayer(transaction, db, RoomsSettings.FloorLayer, RoomsSettings.FloorLayerColor, false);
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
                EnsureLayer(transaction, db, RoomsSettings.FloorLayer, RoomsSettings.FloorLayerColor, false);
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
        internal static int ReopenRooms(Database db, IList<ObjectId> ids, double textHeight, double floorGapMm = 0)
        {
            int count = 0;
            using (Transaction transaction = db.TransactionManager.StartTransaction())
            {
                EnsureLayer(transaction, db, RoomsSettings.DraftLayer, RoomsSettings.DraftLayerColor, false);
                EnsureLayer(transaction, db, RoomsSettings.FloorLayer, RoomsSettings.FloorLayerColor, false);
                EnsureRegApp(transaction, db, RoomsSettings.DraftXDataApp);
                ReviewContext context = ReadContext(transaction, db) ?? new ReviewContext();
                if (floorGapMm > 0)
                    context.FloorGapMm = floorGapMm;   // docs/ROOM_ORDER_PLAN.md: the gap this review was asked for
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
                EnsureLayer(transaction, db, RoomsSettings.FloorLayer, RoomsSettings.FloorLayerColor, false);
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
                EnsureLayer(transaction, db, RoomsSettings.FloorLayer, RoomsSettings.FloorLayerColor, false);
                EnsureRegApp(transaction, db, RoomsSettings.XDataApp);

                if (snapshots != null)
                    EraseOldLabels(transaction, earlierList, drafts, rooms, snapshots);
                if (replaceBox.HasValue)
                    erased = EraseEarlier(transaction, earlierList, replaceBox.Value);

                // docs/ROOM_ORDER_PLAN.md: a reopened room may get another id; the units of the room carry the old one. O5: an old id that
                // two committed rooms carry (legacy drawings) is remapped only for the units inside the reopened room.
                List<RoomIdChange> renumbered = new List<RoomIdChange>();
                HashSet<string> duplicated = snapshots != null ? DuplicatedRoomIds(transaction, SymbolUtilityServices.GetBlockModelSpaceId(db)) : null;

                for (int i = 0; i < drafts.Count; i++)
                {
                    RoomItem room = rooms[i];
                    ReviewSnapshot snapshot = snapshots != null && i < snapshots.Count ? snapshots[i] : null;
                    Polyline polyline = (Polyline)transaction.GetObject(drafts[i], OpenMode.ForWrite);
                    BlockTableRecord space = (BlockTableRecord)transaction.GetObject(polyline.OwnerId, OpenMode.ForWrite);
                    if (snapshot != null)
                    {
                        string oldId = CommittedId(transaction, drafts[i]);
                        if (!string.IsNullOrEmpty(oldId) && !string.Equals(oldId, room.Id, StringComparison.Ordinal))
                            renumbered.Add(new RoomIdChange { OldId = oldId, NewId = room.Id ?? "", OldPolygon = snapshot.Polygon, NewPolygon = room.Polygon });
                    }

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

                if (renumbered.Count > 0)
                {
                    int parts = RemapUnitRoomIds(transaction, SymbolUtilityServices.GetBlockModelSpaceId(db), renumbered, duplicated);
                    if (parts > 0 && notes != null)
                        notes.Add(string.Format(System.Globalization.CultureInfo.InvariantCulture,
                            "{0} rooms were renumbered; the room id of {1} unit objects was updated.", renumbered.Count, parts));
                }

                transaction.Commit();
            }

            return written;
        }

        /// <summary>
        /// docs/ROOM_ORDER_PLAN.md: the room id of every unit object (HVACAI_PLACED, HVACAI_UNITPART, and the drafts of HVACLOADUNITS) that
        /// carries an old id of <paramref name="changes"/> becomes the new id; the map is applied once to each object, so swapped ids are safe.
        /// O5: an old id in <paramref name="duplicated"/> (two committed rooms carry it) is remapped only for a unit whose point lies in that
        /// reopened room (ReviewReopen.UnitRoomTarget). Returns the number of objects changed.
        /// </summary>
        private static int RemapUnitRoomIds(Transaction transaction, ObjectId spaceId, IList<RoomIdChange> changes, ICollection<string> duplicated)
        {
            string[] apps = { UnitSettings.PlacedApp, UnitSettings.PartApp, UnitSettings.DraftApp, UnitSettings.PartDraftApp };
            HashSet<string> oldIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (RoomIdChange change in changes)
                oldIds.Add(change.OldId);
            int changed = 0;
            BlockTableRecord space = (BlockTableRecord)transaction.GetObject(spaceId, OpenMode.ForRead);
            foreach (ObjectId id in space)
            {
                Entity entity = transaction.GetObject(id, OpenMode.ForRead) as Entity;
                if (entity == null || entity.IsErased)
                    continue;
                bool touched = false;
                double[] point = null;
                bool pointRead = false;
                foreach (string app in apps)
                {
                    TypedValue[] values;
                    using (ResultBuffer buffer = entity.GetXDataForApplication(app))
                    {
                        if (buffer == null)
                            continue;
                        values = buffer.AsArray();
                    }

                    if (values.Length < 2 || !(values[1].Value is string) || !oldIds.Contains((string)values[1].Value))
                        continue;
                    if (!pointRead)
                    {
                        point = UnitPoint(entity);
                        pointRead = true;
                    }

                    string target = ReviewReopen.UnitRoomTarget((string)values[1].Value, point, changes, duplicated);
                    if (target == null)
                        continue;
                    values[1] = new TypedValue(values[1].TypeCode, target);
                    if (!touched && !entity.IsWriteEnabled)
                        entity.UpgradeOpen();
                    touched = true;
                    using (ResultBuffer replaced = new ResultBuffer(values))
                    {
                        entity.XData = replaced;
                    }
                }

                if (touched)
                    changed++;
            }

            return changed;
        }

        // O5: the room ids that two or more committed room outlines carry (closed polylines with HVACAI_ROOM, the reopened ones on the
        // draft layer included), read before Commit rewrites them.
        private static HashSet<string> DuplicatedRoomIds(Transaction transaction, ObjectId spaceId)
        {
            Dictionary<string, int> count = new Dictionary<string, int>(StringComparer.Ordinal);
            BlockTableRecord space = (BlockTableRecord)transaction.GetObject(spaceId, OpenMode.ForRead);
            foreach (ObjectId id in space)
            {
                Polyline polyline = transaction.GetObject(id, OpenMode.ForRead) as Polyline;
                if (polyline == null || polyline.IsErased || !polyline.Closed)
                    continue;
                string roomId = CommittedId(transaction, id);
                if (string.IsNullOrEmpty(roomId))
                    continue;
                int n;
                count.TryGetValue(roomId, out n);
                count[roomId] = n + 1;
            }

            HashSet<string> duplicated = new HashSet<string>(StringComparer.Ordinal);
            foreach (KeyValuePair<string, int> pair in count)
            {
                if (pair.Value > 1)
                    duplicated.Add(pair.Key);
            }

            return duplicated;
        }

        // O5: where a unit object is: a block's insertion point, a curve's start (a polyline's first vertex), a text's position, else the
        // centre of its extents; null when none can be read.
        private static double[] UnitPoint(Entity entity)
        {
            try
            {
                BlockReference block = entity as BlockReference;
                if (block != null)
                    return new[] { block.Position.X, block.Position.Y };
                Curve curve = entity as Curve;
                if (curve != null)
                    return new[] { curve.StartPoint.X, curve.StartPoint.Y };
                DBText text = entity as DBText;
                if (text != null)
                    return new[] { text.Position.X, text.Position.Y };
                MText mtext = entity as MText;
                if (mtext != null)
                    return new[] { mtext.Location.X, mtext.Location.Y };
                Extents3d extents = entity.GeometricExtents;
                return new[] { (extents.MinPoint.X + extents.MaxPoint.X) / 2, (extents.MinPoint.Y + extents.MaxPoint.Y) / 2 };
            }
            catch (Autodesk.AutoCAD.Runtime.Exception)
            {
                return null;
            }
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
    /// <summary>
    /// The floor frames of the drawing (docs/ROOM_ORDER_PLAN.md): closed polylines on layer HVAC-FLOOR, and the text / mtext on that
    /// layer inside each frame that names the floor. Feed it every entity of model space (<see cref="Offer"/>), then ask for the frames.
    /// Read only. Never throws on a bad entity.
    /// </summary>
    internal sealed class FloorFrameReader
    {
        private readonly List<double[][]> _outlines = new List<double[][]>();
        private readonly List<KeyValuePair<double[], string>> _texts = new List<KeyValuePair<double[], string>>();

        internal void Offer(Entity entity)
        {
            try
            {
                if (entity == null || entity.IsErased || !string.Equals(entity.Layer, RoomsSettings.FloorLayer, StringComparison.OrdinalIgnoreCase))
                    return;
                Polyline polyline = entity as Polyline;
                DBText text = entity as DBText;
                MText mtext = entity as MText;
                if (polyline != null)
                {
                    int n = polyline.NumberOfVertices;
                    if (n < 3)
                        return;
                    bool repeated = polyline.GetPoint2dAt(0).GetDistanceTo(polyline.GetPoint2dAt(n - 1)) < 1e-6;
                    if (!polyline.Closed && !repeated)
                        return;
                    if (repeated && !polyline.Closed)
                        n--;
                    double[][] outline = new double[n][];
                    for (int i = 0; i < n; i++)
                    {
                        Point2d p = polyline.GetPoint2dAt(i);
                        outline[i] = new[] { p.X, p.Y };
                    }

                    _outlines.Add(outline);
                }
                else if (text != null)
                {
                    _texts.Add(new KeyValuePair<double[], string>(new[] { text.Position.X, text.Position.Y }, text.TextString ?? ""));
                }
                else if (mtext != null)
                {
                    _texts.Add(new KeyValuePair<double[], string>(new[] { mtext.Location.X, mtext.Location.Y }, RoomOrder.PlainMText(mtext.Contents)));
                }
            }
            catch (Autodesk.AutoCAD.Runtime.Exception)
            {
            }
        }

        /// <summary>The frames; the text of a frame is the first text inside it (top first, then left) that holds a floor number, else the first one.</summary>
        internal List<FloorFrame> Frames()
        {
            List<FloorFrame> frames = new List<FloorFrame>();
            foreach (double[][] outline in _outlines)
                frames.Add(new FloorFrame { Polygon = outline });
            List<KeyValuePair<double[], string>> texts = new List<KeyValuePair<double[], string>>(_texts);
            texts.Sort((a, b) =>
            {
                int byY = b.Key[1].CompareTo(a.Key[1]);
                return byY != 0 ? byY : a.Key[0].CompareTo(b.Key[0]);
            });
            foreach (KeyValuePair<double[], string> text in texts)
            {
                if (string.IsNullOrWhiteSpace(text.Value))
                    continue;
                FloorFrame inside = null;
                double smallest = double.MaxValue;
                foreach (FloorFrame frame in frames)
                {
                    double area = ReviewGeometry.AreaMm2(frame.Polygon, null);
                    if (area < smallest && ReviewGeometry.Contains(frame.Polygon, text.Key[0], text.Key[1]))
                    {
                        inside = frame;
                        smallest = area;
                    }
                }

                if (inside == null)
                    continue;
                if (inside.Text == null || (RoomOrder.FirstInteger(inside.Text) < 0 && RoomOrder.FirstInteger(text.Value) > 0))
                    inside.Text = text.Value;
            }

            return frames;
        }

        /// <summary>The frames of a drawing's model space (own transaction, nothing written).</summary>
        internal static List<FloorFrame> Read(Database db)
        {
            FloorFrameReader reader = new FloorFrameReader();
            using (Transaction transaction = db.TransactionManager.StartOpenCloseTransaction())
            {
                BlockTableRecord model = (BlockTableRecord)transaction.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(db), OpenMode.ForRead);
                foreach (ObjectId id in model)
                    reader.Offer(transaction.GetObject(id, OpenMode.ForRead) as Entity);
                transaction.Commit();
            }

            return reader.Frames();
        }
    }

    /// <summary>
    /// O5 of docs/ROOM_ORDER_PLAN.md: the committed rooms that stay in the drawing, the context of the floor layout and the ids no new
    /// room may take. Feed it entities (<see cref="Offer"/>), then ask for <see cref="Rooms"/> with the box a run / Commit replaces and the
    /// handles of the reopened rooms. Every entity with HVACAI_ROOM data gives its id; a closed polyline on HVAC-ROOM also gives its
    /// outline. An entity whose extents centre lies in the replace box is left out (it is erased then, its id freed), as are the reopened
    /// polylines and the old labels of reopened rooms (their id is the reopened room's own). Read only. Never throws on a bad entity.
    /// </summary>
    internal sealed class CommittedRoomReader
    {
        private sealed class Item
        {
            internal string Handle;
            internal string Id;
            internal double[][] Polygon;
            internal double[] Centre;
        }

        private readonly List<Item> _items = new List<Item>();
        private readonly HashSet<string> _reopenedIds = new HashSet<string>(StringComparer.Ordinal);
        private readonly HashSet<string> _reopenedHandles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        internal void Offer(Entity entity)
        {
            try
            {
                if (entity == null || entity.IsErased)
                    return;
                string id;
                using (ResultBuffer buffer = entity.GetXDataForApplication(RoomsSettings.XDataApp))
                {
                    if (buffer == null)
                        return;
                    TypedValue[] values = buffer.AsArray();
                    id = values.Length > 1 ? values[1].Value as string : null;
                }

                if (string.IsNullOrEmpty(id))
                    return;
                Polyline polyline = entity as Polyline;
                string handle = entity.Handle.ToString();
                if (polyline != null && string.Equals(polyline.Layer, RoomsSettings.DraftLayer, StringComparison.OrdinalIgnoreCase))
                {
                    // A reopened room (it keeps HVACAI_ROOM on the draft layer): a row of the review, not context.
                    _reopenedIds.Add(id);
                    _reopenedHandles.Add(handle);
                    return;
                }

                Item item = new Item { Handle = handle, Id = id };
                if (polyline != null && polyline.Closed && polyline.NumberOfVertices >= 3
                    && string.Equals(polyline.Layer, RoomsSettings.RoomLayer, StringComparison.OrdinalIgnoreCase))
                {
                    item.Polygon = new double[polyline.NumberOfVertices][];
                    for (int i = 0; i < item.Polygon.Length; i++)
                    {
                        Point2d p = polyline.GetPoint2dAt(i);
                        item.Polygon[i] = new[] { p.X, p.Y };
                    }
                }

                try
                {
                    Extents3d extents = entity.GeometricExtents;
                    item.Centre = new[] { (extents.MinPoint.X + extents.MaxPoint.X) / 2, (extents.MinPoint.Y + extents.MaxPoint.Y) / 2 };
                }
                catch (Autodesk.AutoCAD.Runtime.Exception)
                {
                }

                _items.Add(item);
            }
            catch (Autodesk.AutoCAD.Runtime.Exception)
            {
            }
        }

        /// <summary>
        /// The committed rooms that stay: not in <paramref name="replaceBox"/> (by the centre of the extents, as RoomsWriter erases; an entity
        /// without extents is left out when there is a box), not reopened (<paramref name="reopenedHandles"/> and the reopened polylines the
        /// reader saw), and no label carrying a reopened room's id. Labels give an id without an outline.
        /// </summary>
        internal List<CommittedRoom> Rooms(Extents3d? replaceBox, ICollection<string> reopenedHandles)
        {
            List<CommittedRoom> rooms = new List<CommittedRoom>();
            foreach (Item item in _items)
            {
                if (_reopenedHandles.Contains(item.Handle) || (reopenedHandles != null && reopenedHandles.Contains(item.Handle)))
                    continue;
                if (item.Polygon == null && _reopenedIds.Contains(item.Id))
                    continue;
                if (replaceBox.HasValue)
                {
                    Extents3d box = replaceBox.Value;
                    if (item.Centre == null)
                        continue;
                    double x = item.Centre[0], y = item.Centre[1];
                    if (x >= box.MinPoint.X && x <= box.MaxPoint.X && y >= box.MinPoint.Y && y <= box.MaxPoint.Y)
                        continue;
                }

                rooms.Add(new CommittedRoom { Id = item.Id, Polygon = item.Polygon });
            }

            return rooms;
        }

        /// <summary>
        /// The committed rooms that stay, read in an own transaction from <paramref name="entities"/> (null: every entity of model space).
        /// </summary>
        internal static List<CommittedRoom> Read(Database db, IEnumerable<ObjectId> entities, Extents3d? replaceBox, ICollection<string> reopenedHandles)
        {
            CommittedRoomReader reader = new CommittedRoomReader();
            using (Transaction transaction = db.TransactionManager.StartOpenCloseTransaction())
            {
                IEnumerable<ObjectId> ids = entities;
                if (ids == null)
                {
                    List<ObjectId> all = new List<ObjectId>();
                    BlockTableRecord model = (BlockTableRecord)transaction.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(db), OpenMode.ForRead);
                    foreach (ObjectId id in model)
                        all.Add(id);
                    ids = all;
                }

                foreach (ObjectId id in ids)
                {
                    if (id.IsNull || id.IsErased)
                        continue;
                    reader.Offer(transaction.GetObject(id, OpenMode.ForRead) as Entity);
                }

                transaction.Commit();
            }

            return reader.Rooms(replaceBox, reopenedHandles);
        }
    }
}
