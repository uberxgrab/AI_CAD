using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.IO;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using HvacAiCadAddin.Commands;
using HvacAiCadAddin.Load;
using HvacAiCadAddin.Rooms;
using HvacAiCadAddin.Units;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Application;

namespace HvacAiCadAddin.Review
{
    /// <summary>One row of the HVACLOADUNITS window, as it is shown.</summary>
    internal sealed class LoadUnitsRowView
    {
        internal string Key;
        internal string Id;
        internal string Name;
        internal string Type;
        internal double AreaM2;
        internal bool Cooled;
        internal double WPerM2;
        internal bool WByUser;
        internal double LoadKw;
        internal int PinIndex;
        internal int PinCount;
        internal string UnitsText;
        internal string Flags;
        internal bool Skipped;

        /// <summary>The unit family chosen for the room (null: the project default), its assembly variant and flexible duct length (null / 0:
        /// the room type's profile, shown as <see cref="ProfileVariant"/> / <see cref="ProfileFlexMm"/>), and whether the family has an assembly.</summary>
        internal string Family;
        internal string Variant;
        internal double FlexMm;
        internal string ProfileVariant;
        internal double ProfileFlexMm;
        internal bool HasAssembly;

        /// <summary>S4a: the variants the library has for the row's family and model (the Var. drop-down); null when not known.</summary>
        internal List<string> Variants;

        /// <summary>Plan P3: the unit to supply diffuser distance of the room (0: the profile's, <see cref="ProfileReachMm"/>; 0 there too: the sample's).</summary>
        internal double ReachMm;
        internal double ProfileReachMm;

        /// <summary>S5: the room's own wall distance, gaps and rows (null: not set) and the values in force (row > project > room type > default; wall -1: the ducted unit's offset).</summary>
        internal double? WallMm;
        internal double? GapAlongMm;
        internal double? GapAcrossMm;
        internal int? Rows;
        internal double EffWallMm = -1;
        internal double EffGapAlongMm;
        internal double EffGapAcrossMm;
        internal int EffRows;

        /// <summary>F2: the room's own row facing (null: not set) and the one in force (same / face / back).</summary>
        internal string RowFacing;
        internal string EffRowFacing = UnitSpacing.FacingSame;

        /// <summary>B2 (docs/UNIT_BACKGAP_PLAN.md): the room's own back gap (null: not set) and the one in force (0: not set, gap across used).</summary>
        internal double? GapBackMm;
        internal double EffGapBackMm;

        /// <summary>Part C (3.3): model kW x number of units of the row; null without a choice.</summary>
        internal double? UnitKwTotal;

        /// <summary>The models of the row's family (its own, else the project default): pin key and label, the Model cell's pick list.</summary>
        internal List<KeyValuePair<int, string>> Models = new List<KeyValuePair<int, string>>();
    }

    /// <summary>What HVACLOADUNITS needs from outside the drawing: heat_load.py, python.exe, the W/m2 table and the remembered settings.</summary>
    internal sealed class LoadUnitsEnvironment
    {
        internal string Python;
        internal string Script;
        internal string TablePath;
        internal LoadTable Table;
        internal LoadSettings Load;
        internal UnitSettings Units;

        /// <summary>As HVACLOAD finds them (its remembered settings, test mode: HVACAI_TEST_SETTINGS); null after a message.</summary>
        internal static LoadUnitsEnvironment Resolve(Action<string> log)
        {
            LoadSettings settings = LoadSettingsStore.Load();
            string addinFolder = Path.GetDirectoryName(typeof(LoadUnitsEnvironment).Assembly.Location);
            string script = settings.ScriptPath.Length > 0 ? settings.ScriptPath : LoadCore.FindScript(addinFolder);
            if (script == null || !File.Exists(script))
            {
                log(string.Format(CultureInfo.CurrentCulture, "\n{0} was not found next to the add-in or above it.", LoadCore.ScriptName));
                return null;
            }

            string python = settings.PythonExe.Length > 0 ? settings.PythonExe : LoadCore.DefaultPython(script);
            if (python == null || !File.Exists(python))
            {
                log(string.Format(CultureInfo.CurrentCulture,
                    "\npython.exe was not found at {0}. Set python= in %APPDATA%\\HvacAiCadAddin\\HVACLOAD.settings.", python ?? "(none)"));
                return null;
            }

            string tablePath = Path.Combine(Path.GetDirectoryName(script), LoadCore.TableName);
            LoadTable table;
            try
            {
                table = LoadCore.ParseTable(File.ReadAllText(tablePath));
            }
            catch (System.Exception ex)
            {
                log(string.Format(CultureInfo.CurrentCulture, "\nThe table {0} cannot be read: {1}", tablePath, ex.Message));
                return null;
            }

            return new LoadUnitsEnvironment
            {
                Python = python, Script = script, TablePath = tablePath, Table = table, Load = settings, Units = UnitSettingsStore.Load()
            };
        }
    }

    /// <summary>
    /// The review of loads and units of ONE drawing (phase D1 of docs/SIZING_REVIEW_PLAN.md, section 3.D): reads the rooms tagged
    /// HVACAI_LOADDRAFT and the draft units (HVACAI_UNITDRAFT) into a <see cref="LoadUnitsModel"/>, lights a row's room and units up with
    /// transients, applies the edits in command context (HVACREVIEWDO, one undo group each), and ends with Commit or Cancel. No window
    /// type is used here, so accoreconsole runs the same code.
    /// </summary>
    internal sealed class LoadUnitsSession : IDisposable
    {
        private readonly Document _document;
        private readonly List<Entity> _highlight = new List<Entity>();
        private readonly Dictionary<string, ObjectId> _rooms = new Dictionary<string, ObjectId>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, ObjectId> _units = new Dictionary<string, ObjectId>(StringComparer.OrdinalIgnoreCase);

        // the draft parts of the ducted units' assemblies (HVACAI_UNITPARTDRAFT), by the handle of their room outline
        private readonly Dictionary<string, List<ObjectId>> _parts = new Dictionary<string, List<ObjectId>>(StringComparer.OrdinalIgnoreCase);

        internal readonly LoadUnitsModel Model = new LoadUnitsModel { LibraryProvider = () => UnitAssets.Library(null) };
        internal readonly LoadUnitsEnvironment Environment;
        internal string Hovered;
        internal string Selected;
        internal bool Dirty;

        internal LoadUnitsSession(Document document, LoadUnitsEnvironment environment)
        {
            _document = document;
            Environment = environment;
            Model.Table = environment.Table;
            Model.Settings = environment.Units ?? new UnitSettings();
            Model.Safety = environment.Load != null ? environment.Load.SafetyFactor : 1.1;
            Database db = document.Database;
            db.ObjectAppended += OnChanged;
            db.ObjectModified += OnChanged;
            db.ObjectErased += OnErased;
            db.ObjectReappended += OnChanged;
            db.ObjectUnappended += OnChanged;
            Reload();
        }

        internal Document Document { get { return _document; } }

        internal int HighlightCount { get { return _highlight.Count; } }

        // ---- database events mark the session dirty (nothing is opened in a handler)
        private void OnChanged(object sender, ObjectEventArgs e)
        {
            Dirty |= Concerns(e.DBObject);
        }

        private void OnErased(object sender, ObjectErasedEventArgs e)
        {
            Dirty |= Concerns(e.DBObject);
        }

        private bool Concerns(DBObject changed)
        {
            try
            {
                Polyline polyline = changed as Polyline;
                if (polyline != null)
                    return _rooms.ContainsValue(polyline.ObjectId)
                        || string.Equals(polyline.Layer, RoomsSettings.RoomLayer, StringComparison.OrdinalIgnoreCase);
                BlockReference reference = changed as BlockReference;
                if (reference != null)
                    return _units.ContainsValue(reference.ObjectId)
                        || string.Equals(reference.Layer, UnitSettings.UnitLayer, StringComparison.OrdinalIgnoreCase);
                return false;
            }
            catch (System.Exception)
            {
                return true;
            }
        }

        // ---- reading
        /// <summary>Reads the rooms under review and the draft units again (model space). No undo step, no change.</summary>
        internal void Reload()
        {
            List<LoadUnitsRow> rows = new List<LoadUnitsRow>();
            List<LoadUnitsUnit> units = new List<LoadUnitsUnit>();
            Dictionary<string, ObjectId> rooms = new Dictionary<string, ObjectId>(StringComparer.OrdinalIgnoreCase);
            Dictionary<string, ObjectId> unitIds = new Dictionary<string, ObjectId>(StringComparer.OrdinalIgnoreCase);
            Dictionary<string, List<ObjectId>> partIds = new Dictionary<string, List<ObjectId>>(StringComparer.OrdinalIgnoreCase);
            double safety = 0;
            FloorFrameReader frames = new FloorFrameReader();
            using (_document.LockDocument())
            using (Transaction transaction = _document.TransactionManager.StartOpenCloseTransaction())
            {
                BlockTable table = (BlockTable)transaction.GetObject(_document.Database.BlockTableId, OpenMode.ForRead);
                BlockTableRecord model = (BlockTableRecord)transaction.GetObject(table[BlockTableRecord.ModelSpace], OpenMode.ForRead);
                foreach (ObjectId id in model)
                {
                    Entity entity = transaction.GetObject(id, OpenMode.ForRead) as Entity;
                    if (entity == null || entity.IsErased)
                        continue;
                    frames.Offer(entity);
                    if (entity is Polyline)
                    {
                        List<object> values = Values(entity, LoadUnitsTags.RoomDraftApp);
                        if (values == null)
                        {
                            AddPart(entity, id, partIds);
                            continue;
                        }

                        LoadRoomRef room = LoadWriter.ReadRoom(transaction, id);
                        if (room == null)
                            continue;
                        LoadUnitsRow row = new LoadUnitsRow
                        {
                            Key = entity.Handle.ToString(),
                            Id = room.Id,
                            Name = room.Name,
                            Kind = room.Kind == "shaft" ? "shaft" : "room",
                            AreaM2 = room.AreaM2,
                            Polygon = UnitOperation.ToPolygon((Polyline)entity)
                        };
                        double rowSafety;
                        if (!LoadUnitsTags.ReadRoom(values, row, out rowSafety))
                            continue;
                        if (safety <= 0)
                            safety = rowSafety;
                        rows.Add(row);
                        rooms[row.Key] = id;
                    }
                    else if (entity is BlockReference)
                    {
                        List<object> values = Values(entity, LoadUnitsTags.UnitDraftApp);
                        LoadUnitsUnit unit = values == null ? null : LoadUnitsTags.ReadUnit(values);
                        if (unit == null)
                        {
                            if (values == null)
                                AddPart(entity, id, partIds);
                            continue;
                        }

                        BlockReference reference = (BlockReference)entity;
                        unit.BlockName = reference.Name;
                        if (reference.IsDynamicBlock)
                            unit.BlockName = ((BlockTableRecord)transaction.GetObject(reference.DynamicBlockTableRecord, OpenMode.ForRead)).Name;
                        unit.Key = entity.Handle.ToString();
                        unit.X = reference.Position.X;
                        unit.Y = reference.Position.Y;
                        unit.Rotation = reference.Rotation;
                        units.Add(unit);
                        unitIds[unit.Key] = id;
                    }
                }

                transaction.Commit();
            }

            if (safety > 0)
                Model.Safety = safety;
            Model.Frames = frames.Frames();
            Model.FloorGapMm = RoomsSettingsStore.Load().FloorGapMm;
            Model.Sync(rows, units);
            _rooms.Clear();
            foreach (KeyValuePair<string, ObjectId> pair in rooms)
                _rooms[pair.Key] = pair.Value;
            _units.Clear();
            foreach (KeyValuePair<string, ObjectId> pair in unitIds)
                _units[pair.Key] = pair.Value;
            _parts.Clear();
            foreach (KeyValuePair<string, List<ObjectId>> pair in partIds)
                _parts[pair.Key] = pair.Value;
            Dirty = false;
        }

        // A cloned part of an assembly draft: [app][room id][unit number][kind][part id][handle of the room outline].
        private static void AddPart(Entity entity, ObjectId id, Dictionary<string, List<ObjectId>> parts)
        {
            List<object> values = Values(entity, UnitSettings.PartDraftApp);
            if (values == null || values.Count < 6)
                return;
            string roomKey = values[5] as string ?? "";
            List<ObjectId> list;
            if (!parts.TryGetValue(roomKey, out list))
                parts[roomKey] = list = new List<ObjectId>();
            list.Add(id);
        }

        /// <summary>The draft assembly parts of these rooms (by outline handle) and of the units whose room is not under review.</summary>
        private List<ObjectId> PartsOf(IEnumerable<LoadUnitsRow> rows, IEnumerable<LoadUnitsUnit> orphans)
        {
            List<ObjectId> ids = new List<ObjectId>();
            List<string> keys = new List<string>();
            foreach (LoadUnitsRow row in rows)
                keys.Add(row.Key);
            if (orphans != null)
            {
                foreach (LoadUnitsUnit unit in orphans)
                    keys.Add(unit.RoomKey);
            }

            foreach (string key in keys)
            {
                List<ObjectId> list;
                if (key != null && _parts.TryGetValue(key, out list))
                    ids.AddRange(list);
            }

            return ids;
        }

        private static List<object> Values(Entity entity, string app)
        {
            using (ResultBuffer buffer = entity.GetXDataForApplication(app))
            {
                if (buffer == null)
                    return null;
                List<object> values = new List<object>();
                foreach (TypedValue value in buffer)
                    values.Add(value.Value);
                return values;
            }
        }

        internal List<LoadUnitsRowView> Rows()
        {
            List<LoadUnitsRowView> rows = new List<LoadUnitsRowView>();
            foreach (LoadUnitsRow row in Model.Rows)
            {
                UnitFamily rowFamily = Model.FamilyOf(row);
                bool assembly = LoadUnitsModel.IsAssemblyFamily(rowFamily);
                AssemblyLibrary library = assembly ? UnitAssets.Library(null) : null;
                RoomAssemblyProfile profile = library == null ? null : library.ProfileFor(RoomProfiles.OfType(row.Type));
                bool ducted = rowFamily.Mount == UnitMount.Ducted || rowFamily.Mount == UnitMount.Packaged;
                SpacingValues spacing = UnitSpacing.Resolve(new RoomSpacing { WallMm = row.WallMm, GapAlongMm = row.GapAlongMm, GapAcrossMm = row.GapAcrossMm, Rows = row.Rows, RowFacing = row.RowFacing,
                    GapBackMm = row.GapBackMm },
                    Model.Settings, UnitAssets.Spacing(RoomProfiles.OfType(row.Type), ducted), ducted, rowFamily.Mount == UnitMount.Wall);
                rows.Add(new LoadUnitsRowView
                {
                    WallMm = row.WallMm, GapAlongMm = row.GapAlongMm, GapAcrossMm = row.GapAcrossMm, Rows = row.Rows, RowFacing = row.RowFacing,
                    EffWallMm = spacing.WallMm, EffGapAlongMm = spacing.GapAlongMm, EffGapAcrossMm = spacing.GapAcrossMm, EffRows = spacing.Rows,
                    EffRowFacing = spacing.RowFacing, GapBackMm = row.GapBackMm, EffGapBackMm = spacing.GapBackMm, UnitKwTotal = row.UnitKwTotal,
                    Family = row.Family, Variant = row.Variant, FlexMm = row.FlexMm, HasAssembly = assembly, Variants = Model.VariantsFor(row), Models = LoadUnitsModel.ModelChoices(rowFamily),
                    ProfileVariant = profile == null ? null : profile.Variant, ProfileFlexMm = profile == null ? 0 : profile.FlexMm,
                    ReachMm = row.ReachMm, ProfileReachMm = profile == null ? 0 : profile.ReachMm,
                    Key = row.Key, Id = row.Id, Name = row.Name, Type = row.Type, AreaM2 = row.AreaM2, Cooled = row.Cooled,
                    WPerM2 = row.WPerM2, WByUser = row.WOverride.HasValue, LoadKw = row.LoadKw, PinIndex = row.PinIndex, PinCount = row.PinCount,
                    UnitsText = LoadUnitsModel.UnitsText(row), Flags = Model.FlagTextOf(row), Skipped = row.Skipped
                });
            }

            return rows;
        }

        internal string PlaceholderNote()
        {
            return Model.Placeholder
                ? "W/m2 values are PLACEHOLDERS (heat_load_table.json): check them before using the result."
                : "";
        }

        private ObjectId RoomOf(LoadUnitsRow row)
        {
            ObjectId id;
            return row != null && row.Key != null && _rooms.TryGetValue(row.Key, out id) ? id : ObjectId.Null;
        }

        private List<ObjectId> UnitsOf(IEnumerable<LoadUnitsUnit> units)
        {
            List<ObjectId> ids = new List<ObjectId>();
            foreach (LoadUnitsUnit unit in units)
            {
                ObjectId id;
                if (unit.Key != null && _units.TryGetValue(unit.Key, out id))
                    ids.Add(id);
            }

            return ids;
        }

        // ---- highlight: the room outline and the bodies of its units (transients)
        internal void Highlight(string key)
        {
            ClearHighlight();
            LoadUnitsRow row = Model.Find(key);
            if (row == null || row.Polygon.Length < 3)
                return;

            double width = RoomsReviewSession.ViewSize() * 0.01;
            Polyline outline = new Polyline();
            for (int i = 0; i < row.Polygon.Length; i++)
                outline.AddVertexAt(i, new Point2d(row.Polygon[i][0], row.Polygon[i][1]), 0, 0, 0);
            outline.Closed = true;
            outline.ColorIndex = 2;
            outline.ConstantWidth = width;
            RoomsReviewSession.AddTransient(outline, _highlight);

            UnitFamily family = Model.FamilyOf(row);
            foreach (LoadUnitsUnit unit in row.Units)
            {
                UnitModel unitModel = DrawnModel(_document.Database, family, unit, ModelOf(family, unit));
                double[][] corners = UnitPlacer.Corners(CentreOf(_document.Database, unit, family, unitModel), family.WidthOf(unitModel), family.HeightOf(unitModel));
                Polyline body = new Polyline();
                for (int i = 0; i < corners.Length; i++)
                    body.AddVertexAt(i, new Point2d(corners[i][0], corners[i][1]), 0, 0, 0);
                body.Closed = true;
                body.ColorIndex = 2;
                body.ConstantWidth = width;
                RoomsReviewSession.AddTransient(body, _highlight);
            }
        }

        /// <summary>
        /// The body pose of a unit from its insertion (the inverse of UnitPlacer.InsertionPoint). A cassette's body is the one of the block that
        /// stands there, read from its definition in the drawing (plan F0, <see cref="DrawnModel"/>); the other families use <paramref name="model"/>.
        /// </summary>
        internal static PlacedUnitPose CentreOf(Database db, LoadUnitsUnit unit, UnitFamily family, UnitModel model = null)
        {
            model = DrawnModel(db, family, unit, model);
            double cx = family.CentreXOf(model), cy = family.CentreYOf(model);
            double cos = Math.Cos(unit.Rotation), sin = Math.Sin(unit.Rotation);
            return new PlacedUnitPose { X = unit.X + cx * cos - cy * sin, Y = unit.Y + cx * sin + cy * cos, Rotation = unit.Rotation };
        }

        /// <summary>
        /// Plan F0: for a cassette, the model of the block that stands (its own block, else <paramref name="model"/>) with the body of its
        /// definition in the drawing (UnitPlacementWriter.DrawnFootprint); <paramref name="model"/> itself for the other families or when it
        /// already carries a drawn footprint.
        /// </summary>
        internal static UnitModel DrawnModel(Database db, UnitFamily family, LoadUnitsUnit unit, UnitModel model)
        {
            if (family == null || family.Mount != UnitMount.Cassette || (model != null && model.Width > 0))
                return model;
            return UnitPlacementWriter.DrawnFootprint(db, family, ModelOf(family, unit) ?? model, unit.BlockName);
        }

        /// <summary>The model of a draft unit in its family: the block and the kW it was written with (null: not found, the family's body is used).</summary>
        internal static UnitModel ModelOf(UnitFamily family, LoadUnitsUnit unit)
        {
            UnitModel byBlock = null;
            foreach (UnitModel model in family.Models)
            {
                if (unit.BlockName == null || !string.Equals(model.BlockName, unit.BlockName, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (Math.Abs(model.Kw - unit.Kw) < 1e-6)
                    return model;
                byBlock = byBlock ?? model;
            }

            return byBlock;
        }

        internal void ClearHighlight()
        {
            RoomsReviewSession.Erase(_highlight);
        }

        internal void SelectInDrawing(string key)
        {
            if (RoomsReviewSession.NoWindow || RoomsReviewSession.CmdActive() != 0)
                return;
            LoadUnitsRow row = Model.Find(key);
            List<ObjectId> ids = new List<ObjectId>();
            if (row != null)
            {
                ObjectId room = RoomOf(row);
                if (!room.IsNull)
                    ids.Add(room);
                ids.AddRange(UnitsOf(row.Units));
            }

            using (_document.LockDocument())
                RoomsReviewSession.SetPickfirst(_document, ids.ToArray());
        }

        internal bool ZoomTo(string key)
        {
            LoadUnitsRow row = Model.Find(key);
            if (row == null || row.Polygon.Length == 0)
                return false;
            double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
            foreach (double[] p in row.Polygon)
            {
                minX = Math.Min(minX, p[0]); minY = Math.Min(minY, p[1]);
                maxX = Math.Max(maxX, p[0]); maxY = Math.Max(maxY, p[1]);
            }

            using (_document.LockDocument())
                RoomsReviewSession.ZoomToBox(_document, minX, minY, maxX, maxY);
            return true;
        }

        // ---- writes: in command context (HVACREVIEWDO, or inside HVACLOADUNITS in test mode)
        /// <summary>Applies one planned edit (the row's tag, then what it does to the row's draft units). Returns a problem, or null.</summary>
        internal string Apply(LoadUnitsEdit edit, Action<string> log)
        {
            Reload();
            log = log ?? (text => { });
            Database db = _document.Database;
            if (edit.Kind == LoadUnitsEditKind.Safety)
            {
                List<KeyValuePair<LoadUnitsRow, UnitAction>> actions = Model.SafetyActions(edit.Safety);
                using (Transaction transaction = db.TransactionManager.StartTransaction())
                {
                    foreach (KeyValuePair<LoadUnitsRow, UnitAction> pair in actions)
                        WriteRoomTag(transaction, pair.Key, edit.Safety);
                    transaction.Commit();
                }

                Model.Safety = edit.Safety;
                foreach (KeyValuePair<LoadUnitsRow, UnitAction> pair in actions)
                    DoAction(pair.Key, pair.Value, log);
                return null;
            }

            LoadUnitsRow row = Model.Find(edit.RowKey);
            if (row == null || RoomOf(row).IsNull)
                return "row " + edit.RowId + " is gone";

            switch (edit.Kind)
            {
                case LoadUnitsEditKind.ResetUnits:
                    DoAction(row, row.Choice == null ? UnitAction.Erase : UnitAction.Replace, log);
                    return null;
                case LoadUnitsEditKind.MoveUnit:
                    foreach (LoadUnitsUnit unit in row.Units)
                    {
                        if (unit.Number != edit.Unit)
                            continue;
                        // the unit and the draft parts of its assembly move as one (U5: the parts used to stay behind)
                        MovableUnit mover;
                        using (Transaction transaction = db.TransactionManager.StartTransaction())
                        {
                            mover = UnitMover.Read(transaction, _units[unit.Key]);
                            transaction.Commit();
                        }

                        if (mover == null)
                            continue;
                        UnitMover.AttachParts(db, mover);
                        if (edit.KeepDiffusers)
                        {
                            // plan P3: the supply diffusers stay, the rigid duct between takes the move, then the flexible ducts
                            if (string.IsNullOrEmpty(mover.RoomKey))
                                mover.RoomKey = row.Key;
                            string problem = MoveKeepingDiffusers(row, unit, mover, edit.X, edit.Y, log);
                            if (problem != null)
                                return problem;
                            continue;
                        }

                        UnitMover.Apply(db, mover, edit.X - mover.X, edit.Y - mover.Y, 0, mover.X, mover.Y);
                    }

                    return null;
                case LoadUnitsEditKind.MovePart:
                {
                    // plan P2: one draft part moved as the user does with MOVE (the flexible ducts stay until reconnect_flex)
                    MovableUnit owner = DraftUnit(row, edit.Unit);
                    if (owner == null)
                        return "room " + row.Id + " has no draft unit " + edit.Unit.ToString(CultureInfo.InvariantCulture);
                    return UnitMover.MovePart(db, owner, edit.Part, edit.X, edit.Y)
                        ? null
                        : "unit " + edit.Unit.ToString(CultureInfo.InvariantCulture) + " of room " + row.Id + " has no part " + edit.Part + " that is a block";
                }
                case LoadUnitsEditKind.Reconnect:
                    return Reconnect(row, log);
            }

            // A row edit: the tag, then the units.
            LoadUnitsRow next = edit.Row;
            next.Key = row.Key;
            next.Units = row.Units;
            Model.Compute(next);
            using (Transaction transaction = db.TransactionManager.StartTransaction())
            {
                WriteRoomTag(transaction, next, Model.Safety);
                transaction.Commit();
            }

            UnitAction action = LoadUnitsModel.ActionFor(next);
            if (edit.Kind == LoadUnitsEditKind.Assembly && (action == UnitAction.None || action == UnitAction.Swap))
                action = UnitAction.Swap;
            if (edit.Kind == LoadUnitsEditKind.Placement)
                action = next.Choice == null ? UnitAction.Erase : UnitAction.Replace;   // another wall offset: the units are placed again
            if (action == UnitAction.Keep)
                log(string.Format(CultureInfo.InvariantCulture,
                    "\nHVACLOADUNITS: room {0} asks for {1}, but its units were moved by hand: they stay. Reset units places them again.",
                    next.Id, LoadUnitsModel.UnitsText(next)));
            DoAction(next, action, log);
            return null;
        }

        // The draft unit `number` of a row with the draft parts of its assembly, or null.
        private MovableUnit DraftUnit(LoadUnitsRow row, int number)
        {
            Database db = _document.Database;
            foreach (LoadUnitsUnit unit in row.Units)
            {
                ObjectId id;
                if (unit.Number != number || unit.Key == null || !_units.TryGetValue(unit.Key, out id))
                    continue;
                MovableUnit mover;
                using (Transaction transaction = db.TransactionManager.StartTransaction())
                {
                    mover = UnitMover.Read(transaction, id);
                    transaction.Commit();
                }

                if (mover == null)
                    continue;
                if (string.IsNullOrEmpty(mover.RoomKey))
                    mover.RoomKey = row.Key;
                UnitMover.AttachParts(db, mover);
                return mover;
            }

            return null;
        }

        // reconnect_flex (plan P2): the flexible ducts of every draft unit of the row drawn again between their end parts where they stand (plan P3: a
        // straight REC_ duct before diffusers moved further is lengthened first, see UnitMover.ReconnectFlex); the
        // sample (model, variant of the row or of its room type's profile) tells which parts end each duct. Warnings on the command line.
        // The sample assembly a draft unit of the row was placed with: its model and the row's variant (else the room type's profile's).
        private AssemblySample SampleOf(LoadUnitsRow row, LoadUnitsUnit unit, AssemblyLibrary library)
        {
            UnitFamily family = Model.FamilyOf(row);
            RoomAssemblyProfile profile = library.ProfileFor(RoomProfiles.OfType(row.Type));
            string variant = string.IsNullOrEmpty(row.Variant) ? profile.Variant : row.Variant;
            UnitModel model = ModelOf(family, unit);
            AssemblyPick pick = model == null ? null : library.Pick(family, model, variant);
            return pick == null ? null : pick.Sample;
        }

        // move_unit with keep_diffusers (plan P3): the draft unit moves, its supply diffusers stay, the rigid duct between takes the move along it,
        // then the flexible ducts are drawn again (UnitMover.MoveKeepingDiffusers).
        private string MoveKeepingDiffusers(LoadUnitsRow row, LoadUnitsUnit unit, MovableUnit mover, double x, double y, Action<string> log)
        {
            AssemblyLibrary library = UnitAssets.Library(log);
            AssemblySample sample = library == null ? null : SampleOf(row, unit, library);
            if (sample == null)
                return "keep_diffusers: the sample assembly of unit " + unit.Number.ToString(CultureInfo.InvariantCulture) + " of room " + row.Id + " is not available";
            double dx = x - mover.X, dy = y - mover.Y;
            UnitMoveStretch plan = UnitMover.KeepDiffusersPlan(_document.Database, mover, sample, dx, dy);
            List<string> warnings = new List<string>(), notes = new List<string>();
            UnitMover.MoveKeepingDiffusers(_document.Database, mover, sample, plan, dx, dy, library.MaxFlex, warnings, notes);
            foreach (string note in notes)
                log(string.Format(CultureInfo.InvariantCulture, "\nHVACLOADUNITS: room {0}, unit {1}: {2}.", row.Id, unit.Number, note));
            foreach (string warning in warnings)
                log(string.Format(CultureInfo.CurrentCulture, "\nWarning: room {0}, unit {1}: {2}", row.Id, unit.Number, warning));
            return null;
        }

        private string Reconnect(LoadUnitsRow row, Action<string> log)
        {
            AssemblyLibrary library = UnitAssets.Library(log);
            if (library == null)
                return "the sample assemblies of the template are not available";
            int redrawn = 0;
            foreach (LoadUnitsUnit unit in row.Units)
            {
                MovableUnit mover = DraftUnit(row, unit.Number);
                AssemblySample sample = SampleOf(row, unit, library);
                if (mover == null || sample == null)
                    continue;
                List<string> warnings = new List<string>(), notes = new List<string>();
                redrawn += UnitMover.ReconnectFlex(_document.Database, mover, sample, library.MaxFlex, warnings, notes);
                foreach (string note in notes)
                    log(string.Format(CultureInfo.InvariantCulture, "\nHVACLOADUNITS: room {0}, unit {1}: {2}.", row.Id, unit.Number, note));
                foreach (string warning in warnings)
                    log(string.Format(CultureInfo.CurrentCulture, "\nWarning: room {0}, unit {1}: {2}", row.Id, unit.Number, warning));
            }

            log(string.Format(CultureInfo.InvariantCulture, "\nHVACLOADUNITS: room {0}: {1} flexible duct(s) reconnected.", row.Id, redrawn));
            return redrawn > 0 ? null : "room " + row.Id + " has no flexible duct to reconnect";
        }

        private void WriteRoomTag(Transaction transaction, LoadUnitsRow row, double safety)
        {
            Polyline polyline = (Polyline)transaction.GetObject(RoomOf(row), OpenMode.ForWrite);
            using (ResultBuffer tag = RoomTag(row, safety))
            {
                polyline.XData = tag;
            }
        }

        /// <summary>The HVACAI_LOADDRAFT tag of a row (see LoadUnitsTags).</summary>
        internal static ResultBuffer RoomTag(LoadUnitsRow row, double safety)
        {
            object[] values = LoadUnitsTags.RoomValues(row, safety);
            ResultBuffer tag = new ResultBuffer(
                new TypedValue((int)DxfCode.ExtendedDataRegAppName, LoadUnitsTags.RoomDraftApp),
                new TypedValue((int)DxfCode.ExtendedDataAsciiString, (string)values[0]),
                new TypedValue((int)DxfCode.ExtendedDataReal, (double)values[1]),
                new TypedValue((int)DxfCode.ExtendedDataReal, (double)values[2]),
                new TypedValue((int)DxfCode.ExtendedDataInteger16, (short)values[3]),
                new TypedValue((int)DxfCode.ExtendedDataInteger32, (int)values[4]),
                new TypedValue((int)DxfCode.ExtendedDataInteger16, (short)values[5]));
            return values.Length < 9 ? tag : WithAssembly(tag, values);
        }

        // The family, assembly variant and flexible duct length (and the wall offset, plan P1, and the reach, plan P3) follow the six values when the room has them
        // (see LoadUnitsTags.RoomValues).
        private static ResultBuffer WithAssembly(ResultBuffer six, object[] values)
        {
            List<TypedValue> all = new List<TypedValue>(six.AsArray());
            six.Dispose();
            all.Add(new TypedValue((int)DxfCode.ExtendedDataAsciiString, (string)values[6]));
            all.Add(new TypedValue((int)DxfCode.ExtendedDataAsciiString, (string)values[7]));
            all.Add(new TypedValue((int)DxfCode.ExtendedDataReal, (double)values[8]));
            if (values.Length > 9)
                all.Add(new TypedValue((int)DxfCode.ExtendedDataReal, (double)values[9]));
            if (values.Length > 10)
                all.Add(new TypedValue((int)DxfCode.ExtendedDataReal, (double)values[10]));
            // plan S5: wall distance, gap along, gap across (mm) and rows; without them an edit of Wall / Gap L / Gap W / Rows was lost at the next reading
            if (values.Length > 14)
            {
                for (int i = 11; i <= 13; i++)
                    all.Add(new TypedValue((int)DxfCode.ExtendedDataReal, (double)values[i]));
                all.Add(new TypedValue((int)DxfCode.ExtendedDataInteger32, (int)values[14]));
            }
            // plan F2: the row facing (0 same, 1 face, 2 back) when the room has one; without it an edit of the Huong column was lost at the next reading
            if (values.Length > 15)
                all.Add(new TypedValue((int)DxfCode.ExtendedDataInteger32, (int)values[15]));
            // B2 (docs/UNIT_BACKGAP_PLAN.md 3.4): the back gap (mm) at index 16; without it an edit of the Gap B column was lost at the next reading
            if (values.Length > 16)
                all.Add(new TypedValue((int)DxfCode.ExtendedDataReal, (double)values[16]));
            return new ResultBuffer(all.ToArray());
        }

        // What an edit does to the row's draft units: erase them, swap the model where they stand, or place them again.
        private void DoAction(LoadUnitsRow row, UnitAction action, Action<string> log)
        {
            if (action == UnitAction.None || action == UnitAction.Keep)
                return;
            Database db = _document.Database;
            List<ObjectId> old = UnitsOf(row.Units);
            List<ObjectId> oldParts = PartsOf(new[] { row }, null);
            List<PlannedUnit> planned = new List<PlannedUnit>();
            if (action == UnitAction.Swap)
            {
                UnitFamily family = Model.FamilyOf(row);
                foreach (LoadUnitsUnit unit in row.Units)
                {
                    PlannedUnit swapped = new PlannedUnit
                    {
                        RoomId = row.Id, RoomKey = row.Key, Family = family, Model = row.Choice.Model, Number = unit.Number, OfCount = unit.Of,
                        Pose = CentreOf(db, unit, family, row.Choice.Model), Original = new[] { unit.OrigX, unit.OrigY, unit.OrigRotation }
                    };
                    if (LoadUnitsModel.IsAssemblyFamily(family))
                    {
                        UnitOperation.Assemble(swapped, row.Polygon, RoomProfiles.OfType(row.Type), row.Variant, row.FlexMm, log, row.ReachMm);
                        foreach (string warning in swapped.Warnings)
                            log(string.Format(CultureInfo.CurrentCulture, "\nWarning: room {0}: {1}", row.Id, warning));
                    }

                    planned.Add(swapped);
                }
            }
            else if (action == UnitAction.Replace)
            {
                planned = LoadUnitsOperation.PlanUnits(row, Model, log);
            }

            if (old.Count > 0 || oldParts.Count > 0)
                RoomsReviewSession.EraseObjects(_document, new List<ObjectId>(old.Union(oldParts)));
            if (planned.Count > 0)
                UnitOperation.WriteWithTemplate(db, _document.Editor, planned, new List<string>(), log, true);
        }

        /// <summary>The result of Commit.</summary>
        internal sealed class CommitResult
        {
            internal bool Ok;
            internal int Rooms;
            internal int Units;
            internal int ErasedEarlier;
            internal double TotalKw;
            internal int Skipped;
            internal string Csv;
            internal string Message;
        }

        /// <summary>
        /// heat_load.py once more with the rows' types, W/m2 overrides and safety factor, HVACAI_LOAD + label lines + CSV as HVACLOAD writes
        /// them, the draft units made HVACAI_PLACED units where they stand (earlier units of the same rooms replaced as HVACPLACEUNITS does,
        /// units of skipped rooms erased), and the draft tags removed. Nothing is written when Python fails.
        /// </summary>
        internal CommitResult Commit(Action<string> log)
        {
            Reload();
            CommitResult result = new CommitResult();
            Database db = _document.Database;
            List<LoadUnitsRow> committed = new List<LoadUnitsRow>();
            List<LoadUnitsUnit> keep = new List<LoadUnitsUnit>();
            List<LoadUnitsUnit> drop = new List<LoadUnitsUnit>(Model.Orphans);
            List<LoadUnitsRow> skippedRows = new List<LoadUnitsRow>();
            List<string> roomIds = new List<string>();
            foreach (LoadUnitsRow row in Model.Rows)
            {
                if (row.Skipped)
                {
                    drop.AddRange(row.Units);
                    skippedRows.Add(row);
                    continue;
                }

                committed.Add(row);
                keep.AddRange(row.Units);
                if (row.Choice != null && !roomIds.Contains(row.Id))
                    roomIds.Add(row.Id);
            }

            if (committed.Count > 0)
            {
                List<LoadRoomRef> refs = new List<LoadRoomRef>();
                using (Transaction transaction = db.TransactionManager.StartOpenCloseTransaction())
                {
                    foreach (LoadUnitsRow row in committed)
                        refs.Add(LoadWriter.ReadRoom(transaction, RoomOf(row)));
                    transaction.Commit();
                }

                string[] types = new string[committed.Count];
                double?[] overrides = new double?[committed.Count];
                for (int i = 0; i < committed.Count; i++)
                {
                    types[i] = committed[i].Type;
                    overrides[i] = committed[i].WOverride;
                }

                string folder = LoadOperation.NewWorkFolder();
                LoadResult loads = LoadOperation.RunPython(log, Environment.Python, Environment.Script, folder, "request_commit.json", "load_commit.json",
                    Environment.TablePath, Model.Safety, refs, types, overrides);
                if (loads == null)
                {
                    result.Message = "HVACLOADUNITS: heat_load.py failed; nothing was written, the review stays open.";
                    return result;
                }

                int labels;
                string csv;
                result.Rooms = LoadOperation.Write(db, _document.Editor, refs, loads, folder, log, out labels, out csv);
                result.TotalKw = loads.TotalKw;
                result.Csv = Path.GetFileName(csv);
            }

            int erasedEarlier;
            result.Units = UnitPlacementWriter.CommitDrafts(db, db.CurrentSpaceId, UnitsOf(keep), UnitsOf(drop), roomIds, out erasedEarlier,
                PartsOf(committed, null), PartsOf(skippedRows, Model.Orphans));
            result.ErasedEarlier = erasedEarlier;
            result.Skipped = Model.Rows.Count - committed.Count;
            ClearRoomTags(Model.Rows);
            result.Ok = true;
            result.Message = string.Format(CultureInfo.CurrentCulture,
                "HVACLOADUNITS: wrote the loads of {0} rooms ({1} kW) and {2} indoor units on {3}{4}{5}.",
                result.Rooms, LoadCore.KwText(result.TotalKw), result.Units, UnitSettings.UnitLayer,
                erasedEarlier > 0 ? string.Format(CultureInfo.InvariantCulture, ", replacing {0} units of an earlier run", erasedEarlier) : "",
                committed.Count < Model.Rows.Count
                    ? string.Format(CultureInfo.InvariantCulture, "; {0} skipped rooms were left as they were", Model.Rows.Count - committed.Count)
                    : "");
            return result;
        }

        /// <summary>Cancel: the draft units are erased and the draft tags removed (one transaction); nothing else changes. Returns the units erased.</summary>
        internal int Cancel()
        {
            Reload();
            List<LoadUnitsUnit> all = new List<LoadUnitsUnit>(Model.Orphans);
            foreach (LoadUnitsRow row in Model.Rows)
                all.AddRange(row.Units);
            List<ObjectId> ids = UnitsOf(all);
            List<ObjectId> parts = PartsOf(Model.Rows, Model.Orphans);
            List<ObjectId> rooms = new List<ObjectId>();
            foreach (LoadUnitsRow row in Model.Rows)
            {
                ObjectId id = RoomOf(row);
                if (!id.IsNull)
                    rooms.Add(id);
            }

            if (parts.Count > 0)
                RoomsReviewSession.EraseObjects(_document, parts);
            return Discard(_document, rooms, ids);
        }

        private void ClearRoomTags(IEnumerable<LoadUnitsRow> rows)
        {
            List<ObjectId> ids = new List<ObjectId>();
            foreach (LoadUnitsRow row in rows)
            {
                ObjectId id = RoomOf(row);
                if (!id.IsNull)
                    ids.Add(id);
            }

            Discard(_document, ids, new List<ObjectId>());
        }

        /// <summary>Erases draft units and removes the HVACAI_LOADDRAFT tag of rooms, in one transaction. Returns the units erased.</summary>
        internal static int Discard(Document document, IEnumerable<ObjectId> rooms, IEnumerable<ObjectId> units)
        {
            int erased = 0;
            using (Transaction transaction = document.Database.TransactionManager.StartTransaction())
            {
                foreach (ObjectId id in units)
                {
                    DBObject unit = transaction.GetObject(id, OpenMode.ForWrite, true);
                    if (!unit.IsErased)
                    {
                        unit.Erase();
                        erased++;
                    }
                }

                foreach (ObjectId id in rooms)
                {
                    DBObject room = transaction.GetObject(id, OpenMode.ForWrite, true);
                    if (room.IsErased)
                        continue;
                    using (ResultBuffer clear = new ResultBuffer(new TypedValue((int)DxfCode.ExtendedDataRegAppName, LoadUnitsTags.RoomDraftApp)))
                    {
                        room.XData = clear;
                    }
                }

                transaction.Commit();
            }

            return erased;
        }

        /// <summary>The rooms with a HVACAI_LOADDRAFT tag and the draft units of a drawing (model space), without a session.</summary>
        internal static void FindDrafts(Document document, out List<ObjectId> rooms, out List<ObjectId> units)
        {
            rooms = new List<ObjectId>();
            units = new List<ObjectId>();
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
                    if (entity is Polyline && Has(entity, LoadUnitsTags.RoomDraftApp))
                        rooms.Add(id);
                    else if (entity is BlockReference && Has(entity, LoadUnitsTags.UnitDraftApp))
                        units.Add(id);
                }

                transaction.Commit();
            }
        }

        private static bool Has(Entity entity, string app)
        {
            using (ResultBuffer buffer = entity.GetXDataForApplication(app))
            {
                return buffer != null;
            }
        }

        public void Dispose()
        {
            ClearHighlight();
            try
            {
                Database db = _document.Database;
                db.ObjectAppended -= OnChanged;
                db.ObjectModified -= OnChanged;
                db.ObjectErased -= OnErased;
                db.ObjectReappended -= OnChanged;
                db.ObjectUnappended -= OnChanged;
            }
            catch (System.Exception)
            {
            }
        }
    }

    /// <summary>HVACLOADUNITS without its prompts: the first heat_load.py run, the draft rooms and units, and the window.</summary>
    internal static class LoadUnitsOperation
    {
        /// <summary>
        /// Starts a review: heat_load.py classifies the rooms and computes their loads (HVACLOAD's first run), the rooms get the
        /// HVACAI_LOADDRAFT tag and their units are placed as drafts (UnitOperation's choice and placement), all in the running command.
        /// Returns the number of draft units, or -1 after a message.
        /// </summary>
        internal static int Begin(Document document, List<LoadRoomRef> rooms, LoadUnitsEnvironment environment, Action<string> log)
        {
            string folder = LoadOperation.NewWorkFolder();
            LoadResult first = LoadOperation.RunPython(log, environment.Python, environment.Script, folder, "request1.json", "load1.json",
                environment.TablePath, environment.Load.SafetyFactor, rooms, null);
            if (first == null)
                return -1;

            string[] types = new string[rooms.Count];
            for (int i = 0; i < rooms.Count; i++)
                types[i] = first.Rooms[i].RoomType;
            return WriteDrafts(document, rooms, types, environment, log);
        }

        /// <summary>
        /// The part of <see cref="Begin"/> that needs no Python: the rooms get the HVACAI_LOADDRAFT tag with the type heat_load.py chose
        /// (<paramref name="types"/>, one per room) and their units are placed as drafts. Returns the number of draft units.
        /// </summary>
        internal static int WriteDrafts(Document document, List<LoadRoomRef> rooms, string[] types, LoadUnitsEnvironment environment, Action<string> log)
        {
            Database db = document.Database;
            LoadUnitsModel model = new LoadUnitsModel { Table = environment.Table, Settings = environment.Units, Safety = environment.Load.SafetyFactor };
            List<LoadUnitsRow> rows = new List<LoadUnitsRow>();
            using (Transaction transaction = db.TransactionManager.StartOpenCloseTransaction())
            {
                for (int i = 0; i < rooms.Count; i++)
                {
                    Polyline polyline = (Polyline)transaction.GetObject(rooms[i].Polyline, OpenMode.ForRead);
                    LoadUnitsRow row = new LoadUnitsRow
                    {
                        Key = polyline.Handle.ToString(),
                        Id = rooms[i].Id,
                        Name = rooms[i].Name,
                        Kind = rooms[i].Kind == "shaft" ? "shaft" : "room",
                        AreaM2 = rooms[i].AreaM2,
                        Polygon = UnitOperation.ToPolygon(polyline),
                        Type = types[i]
                    };
                    // A room that already has HVACAI_LOAD (HVACLOAD or an earlier commit) keeps its type and its W/m2: the type counts as the
                    // user's when it differs from the one heat_load.py chose, the W/m2 as an override when it differs from the table's.
                    string prior = rooms[i].PriorType;
                    bool keepPrior = !string.IsNullOrEmpty(prior) && environment.Table != null && environment.Table.Types != null
                        && environment.Table.Types.ContainsKey(prior);
                    if (keepPrior && prior != row.Type)
                    {
                        row.Type = prior;
                        row.TypeByUser = true;
                    }

                    row.WOverride = LoadCore.PriorOverride(environment.Table, row.Type, row.Kind, rooms[i].PriorWPerM2);
                    string mine = LoadCore.Classify(row.Name, row.Kind, environment.Table);
                    if (!keepPrior && mine != row.Type)
                        log(string.Format(CultureInfo.InvariantCulture, "\nNote: room {0}: heat_load.py says {1}, LoadCore.Classify says {2}.", row.Id, row.Type, mine));
                    rows.Add(row);
                }

                transaction.Commit();
            }

            model.Sync(rows, new List<LoadUnitsUnit>());
            List<PlannedUnit> units = new List<PlannedUnit>();
            foreach (LoadUnitsRow row in model.Rows)
                units.AddRange(PlanUnits(row, model, log));

            using (Transaction transaction = db.TransactionManager.StartTransaction())
            {
                RegAppTable apps = (RegAppTable)transaction.GetObject(db.RegAppTableId, OpenMode.ForRead);
                if (!apps.Has(LoadUnitsTags.RoomDraftApp))
                {
                    apps.UpgradeOpen();
                    RegAppTableRecord app = new RegAppTableRecord { Name = LoadUnitsTags.RoomDraftApp };
                    apps.Add(app);
                    transaction.AddNewlyCreatedDBObject(app, true);
                }

                foreach (LoadUnitsRow row in model.Rows)
                {
                    Polyline polyline = (Polyline)transaction.GetObject(rooms.Find(r => r.Polyline.Handle.ToString() == row.Key).Polyline, OpenMode.ForWrite);
                    using (ResultBuffer tag = LoadUnitsSession.RoomTag(row, model.Safety))
                    {
                        polyline.XData = tag;
                    }
                }

                transaction.Commit();
            }

            int written = 0;
            if (units.Count > 0)
                written = UnitOperation.WriteWithTemplate(db, document.Editor, units, new List<string>(), log, true).Inserted;

            int earlier = EarlierUnits(document, model.Rows);
            log(string.Format(CultureInfo.InvariantCulture,
                "\nHVACLOADUNITS: {0} rooms, {1:0.0} kW, {2} draft units on {3}.{4} Nothing is written as loads or placed units until Commit.",
                model.Rows.Count, model.TotalKw, written, UnitSettings.UnitLayer,
                earlier > 0 ? string.Format(CultureInfo.InvariantCulture, " {0} units placed earlier for these rooms are replaced at Commit.", earlier) : ""));
            if (model.Placeholder)
                log("\nHVACLOADUNITS: the W/m2 table holds PLACEHOLDER values: check them before using the result.");
            return written;
        }

        /// <summary>The units of a row's choice placed in its polygon (UnitPlacer, as HVACPLACEUNITS), with its warnings.</summary>
        internal static List<PlannedUnit> PlanUnits(LoadUnitsRow row, LoadUnitsModel model, Action<string> log)
        {
            List<PlannedUnit> units = new List<PlannedUnit>();
            if (row.Choice == null || row.Polygon.Length < 3)
                return units;
            UnitFamily family = model.FamilyOf(row);
            RoomUnitPlan plan = new RoomUnitPlan
            {
                Room = new RoomUnitInput { Id = row.Id, Name = row.Name, AreaM2 = row.AreaM2, Polygon = row.Polygon },
                Choice = row.Choice, Family = row.Family, Variant = row.Variant, FlexMm = row.FlexMm, OffsetMm = row.OffsetMm, ReachMm = row.ReachMm,
                WallMm = row.WallMm, GapAlongMm = row.GapAlongMm, GapAcrossMm = row.GapAcrossMm, Rows = row.Rows, RowFacing = row.RowFacing,
                GapBackMm = row.GapBackMm,
                ProfileKey = RoomProfiles.OfType(row.Type)
            };
            List<RoomUnitInput> neighbours = new List<RoomUnitInput>();
            foreach (LoadUnitsRow other in model.Rows)
            {
                neighbours.Add(ReferenceEquals(other, row)
                    ? plan.Room
                    : new RoomUnitInput { Id = other.Id, Name = other.Name, AreaM2 = other.AreaM2, Polygon = other.Polygon });
            }

            units = UnitOperation.PlaceRoom(plan, family, model.Settings, neighbours, log);
            int tight = 0;
            foreach (PlannedUnit unit in units)
            {
                unit.RoomKey = row.Key;
                if (!unit.Pose.Fits)
                    tight++;
                foreach (string warning in unit.Warnings)
                    log(string.Format(CultureInfo.CurrentCulture, "\nWarning: room {0}: {1}", row.Id, warning));
            }

            if (tight > 0)
                log(string.Format(CultureInfo.CurrentCulture,
                    "\nWarning: room {0}: {1} unit(s) do not fit with the {2:0} mm clearance (placed anyway).", row.Id, tight, model.Settings.Clearance));
            if (row.Choice.Undersized)
                log(string.Format(CultureInfo.CurrentCulture, "\nWarning: room {0}: the units are smaller than the load.", row.Id));
            return units;
        }

        // Units tagged HVACAI_PLACED for the rooms under review (HVACPLACEUNITS or an earlier commit): Commit replaces them.
        private static int EarlierUnits(Document document, IList<LoadUnitsRow> rows)
        {
            HashSet<string> ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (LoadUnitsRow row in rows)
                ids.Add(row.Id);
            int count = 0;
            using (Transaction transaction = document.Database.TransactionManager.StartOpenCloseTransaction())
            {
                BlockTableRecord space = (BlockTableRecord)transaction.GetObject(document.Database.CurrentSpaceId, OpenMode.ForRead);
                foreach (ObjectId id in space)
                {
                    BlockReference reference = transaction.GetObject(id, OpenMode.ForRead) as BlockReference;
                    if (reference == null || reference.IsErased)
                        continue;
                    string room = UnitPlacementWriter.PlacedRoomId(reference);
                    if (room != null && ids.Contains(room))
                        count++;
                }

                transaction.Commit();
            }

            return count;
        }

        /// <summary>Opens the window on the review of the drawing, then the test driver (test mode only).</summary>
        internal static void OpenReview(Document document, LoadUnitsEnvironment environment, Action<string> log)
        {
            OpenWindow(document, environment, log);
            LoadUnitsTestDriver.Run(document, log);
        }

        /// <summary>Attaches the drawing and shows the window (the AI bridge's propose_load_units opens it before it answers, then runs the test driver).</summary>
        internal static void OpenWindow(Document document, LoadUnitsEnvironment environment, Action<string> log)
        {
            LoadUnitsApp app = LoadUnitsApp.Instance;
            app.Attach(document, environment);
            log("\n" + app.Open());
        }
    }

    /// <summary>
    /// The one HVACLOADUNITS window and the session of the drawing it shows. As the room review (ReviewApp): refreshes from a 250 ms timer
    /// when the CAD is idle and the session is dirty, greys the write buttons while a command runs, follows the active drawing, hides
    /// when the review ended. Writes run as the hidden command HVACREVIEWDO (the queue of ReviewActions).
    /// </summary>
    internal sealed class LoadUnitsApp : ILoadUnitsPaletteActions
    {
        private static LoadUnitsApp _instance;
        private IReviewHost _host;
        private System.Windows.Forms.Timer _timer;
        private bool _hooked;
        private bool _hadRows;
        private bool _wasVisible;
        private Document _hookedDocument;
        private LoadUnitsEnvironment _environment;

        // The requests of the AI bridge that opened a review (propose_load_units, phase D2) and wait to hear how it ends, one per drawing.
        // One-shot, as ReviewApp: the first end (Commit, Cancel, the drafts gone, the drawing closed, HVACLOADUNITS Discard) is reported.
        private readonly Dictionary<Document, Action<ReviewEnd>> _watches = new Dictionary<Document, Action<ReviewEnd>>();

        internal static LoadUnitsApp Instance { get { return _instance ?? (_instance = new LoadUnitsApp()); } }

        internal LoadUnitsSession Session;
        internal LoadUnitsPalette Palette;
        internal int Ended;
        internal readonly List<string> Log = new List<string>();

        internal string HostKind { get { return _host == null ? "none" : _host.Kind; } }

        /// <summary>Asks to be told how the review of this drawing ends (the AI bridge: review_open -> committed / cancelled / abandoned).</summary>
        internal void Watch(Document document, Action<ReviewEnd> onEnd)
        {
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

        internal bool WindowVisible { get { return _host != null && _host.Visible; } }

        /// <summary>Makes the drawing the one the window shows (a new session when it is another drawing or the environment changed).</summary>
        internal void Attach(Document document, LoadUnitsEnvironment environment)
        {
            if (environment != null)
                _environment = environment;
            if (Session != null && Session.Document == document && (environment == null || Session.Environment == environment))
                return;
            if (Session != null)
                Session.Dispose();
            Session = null;
            UnhookCommands();
            if (_environment == null)
                return;
            RoomsReviewSession.NoWindow = ReviewHost.Mode() == "none";
            Session = new LoadUnitsSession(document, _environment);
            _hadRows = Session.Model.Rows.Count > 0;
            if (!_hadRows)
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

        /// <summary>Shows the window (creating it once) and returns the line to print.</summary>
        internal string Open()
        {
            if (Session == null)
                return "No drawing is attached.";
            Session.Reload();
            _hadRows = Session.Model.Rows.Count > 0;
            string error = Show();
            string summary = Session.Model.Summary();
            if (error != null)
                return error + " The review is in the drawing (" + summary + "); HVACLOADUNITS continues it.";
            return "Review window (" + HostKind + ") opened: " + summary + ". Point at a row to light its room and units up, edit Type, W/m2, "
                + "Model and n in the list, move units in the drawing, then Commit or Cancel. Reopen with HVACLOADUNITS.";
        }

        internal string Show()
        {
            if (Session == null)
                return "No drawing is attached.";
            if (_host == null)
            {
                if (ReviewHost.Mode() == "none")
                    return "No review window in this host (accoreconsole).";
                Palette = new LoadUnitsPalette(this);
                _host = ReviewHost.Create("HVAC: review loads and units", Palette, ReviewHost.LoadUnitsPaletteId);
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
            return null;
        }

        private void Fill()
        {
            if (Palette == null || Session == null)
                return;
            Palette.SetChoices(Session.Model.TypeKeys());
            Palette.SetFamilies(new List<string>(UnitCatalog.Families.Select(f => f.Name)));
            Palette.SetRows(Session.Rows());
            Palette.SetSummary(Session.Model.Summary(), Session.PlaceholderNote(), Session.Model.MovedText(), Session.Model.Safety);
        }

        private void OnTick()
        {
            try
            {
                if (_host != null && _wasVisible && !_host.Visible)
                {
                    _wasVisible = false;
                    if (Session != null)
                    {
                        Session.ClearHighlight();
                        if (RoomsReviewSession.CmdActive() == 0)
                            Session.Document.Editor.WriteMessage("\nLoads and units window closed. The drafts stay in the drawing; HVACLOADUNITS continues the review.");
                    }
                }

                RefreshIfDirty();
            }
            catch (System.Exception ex)
            {
                Log.Add("tick failed: " + ex.Message);
            }
        }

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
            if (Session.Model.Rows.Count == 0 && _hadRows)
            {
                // Nothing left to review (Commit, Cancel, or a U of the drafts).
                EndReview();
                return;
            }

            if (Session.Model.Rows.Count > 0)
                _hadRows = true;
            Fill();
            if (Session.Hovered == null && Session.Selected != null)
                Session.Highlight(Session.Selected);
        }

        internal void EndReview()
        {
            Ended++;
            _hadRows = false;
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
                Palette.SetRows(new List<LoadUnitsRowView>());
                Palette.SetSummary("", "", "", 0);
            }

            if (_host != null && _host.Visible)
                _host.Hide();
            _wasVisible = false;
        }

        private void OnDocumentActivated(object sender, DocumentCollectionEventArgs e)
        {
            try
            {
                if (Session != null || _environment != null)
                    Attach(e.Document, null);
            }
            catch (System.Exception ex)
            {
                Log.Add("activate failed: " + ex.Message);
            }
        }

        private void OnDocumentToBeDestroyed(object sender, DocumentCollectionEventArgs e)
        {
            if (_watches.ContainsKey(e.Document))
                NotifyEnd(e.Document, new ReviewEnd { State = ReviewEnd.Abandoned, Reason = "the drawing was closed; the drafts stay in the file (HVACLOADUNITS continues the review)" });
            if (Session != null && Session.Document == e.Document)
            {
                UnhookCommands();
                Session.Dispose();
                Session = null;
                if (Palette != null)
                    Palette.SetRows(new List<LoadUnitsRowView>());
            }
        }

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

        // ---- ILoadUnitsPaletteActions (the main thread)
        public void Hover(string key)
        {
            if (Session == null)
                return;
            Session.Hovered = key;
            Session.Highlight(key ?? Session.Selected);
            Update();
        }

        public void Select(string key)
        {
            if (Session == null)
                return;
            Session.Selected = key;
            Session.Highlight(key);
            try
            {
                Session.SelectInDrawing(key);
            }
            catch (System.Exception ex)
            {
                Log.Add("select in drawing failed: " + ex.Message);
            }

            Update();
        }

        public void Zoom(string key)
        {
            if (Session != null)
                Session.ZoomTo(key);
        }

        public void SetType(string key, string type)
        {
            Edit(new LoadUnitsOp { Op = "set_type", Id = key, Type = type });
        }

        public void SetWm2(string key, double? value)
        {
            Edit(new LoadUnitsOp { Op = "set_wm2", Id = key, Value = value ?? -1 });
        }

        public void SetSafety(double value)
        {
            Edit(new LoadUnitsOp { Op = "set_safety", Value = value });
        }

        public void SetModel(string key, int index, int count)
        {
            Edit(new LoadUnitsOp { Op = "set_model", Id = key, Index = index, Count = count });
        }

        public void SetFamily(string key, string family)
        {
            Edit(new LoadUnitsOp { Op = "set_family", Id = key, Family = family ?? "" });
        }

        public void SetVariant(string key, string variant)
        {
            Edit(new LoadUnitsOp { Op = "set_variant", Id = key, Variant = variant ?? "" });
        }

        public void SetFlex(string key, double mm)
        {
            Edit(new LoadUnitsOp { Op = "set_flex", Id = key, Value = mm });
        }

        public void SetReach(string key, double mm)
        {
            Edit(new LoadUnitsOp { Op = "set_reach", Id = key, Value = mm });
        }

        public void SetWall(string key, double? mm)
        {
            Edit(new LoadUnitsOp { Op = "set_wall", Id = key, Value = mm });
        }

        public void SetGapAlong(string key, double? mm)
        {
            Edit(new LoadUnitsOp { Op = "set_gap_along", Id = key, Value = mm });
        }

        public void SetGapAcross(string key, double? mm)
        {
            Edit(new LoadUnitsOp { Op = "set_gap_across", Id = key, Value = mm });
        }

        public void SetGapBack(string key, double? mm)
        {
            Edit(new LoadUnitsOp { Op = "set_gap_back", Id = key, Value = mm });
        }

        public void SetRows(string key, int? rows)
        {
            Edit(new LoadUnitsOp { Op = "set_rows", Id = key, Value = rows });
        }

        public void SetFacing(string key, string facing)
        {
            Edit(new LoadUnitsOp { Op = "set_facing", Id = key, Facing = facing });
        }

        public void AutoModel(string key)
        {
            Edit(new LoadUnitsOp { Op = "auto_model", Id = key });
        }

        public void Skip(string key)
        {
            Edit(new LoadUnitsOp { Op = "skip", Id = key });
        }

        public void ResetUnits(string key)
        {
            Edit(new LoadUnitsOp { Op = "reset_units", Id = key });
        }

        public void ReconnectFlex(string key)
        {
            Edit(new LoadUnitsOp { Op = "reconnect_flex", Id = key });
        }

        public void Refresh()
        {
            if (Session == null)
                return;
            Session.Reload();
            AfterReload();
        }

        public void Commit()
        {
            if (Session == null)
                return;
            Run("commit", document =>
            {
                LoadUnitsSession session = Session;
                if (session == null)
                    return;
                LoadUnitsSession.CommitResult result = session.Commit(text => document.Editor.WriteMessage(text));
                document.Editor.WriteMessage("\n" + result.Message);
                if (!result.Ok)
                {
                    SetStatus(result.Message);
                    return;
                }

                NotifyEnd(document, new ReviewEnd
                {
                    State = ReviewEnd.Committed, Written = result.Rooms, Units = result.Units, Replaced = result.ErasedEarlier,
                    TotalKw = result.TotalKw, Skipped = result.Skipped, Csv = result.Csv
                });
                EndReview();
            });
        }

        public void Cancel()
        {
            if (Session == null)
                return;
            Run("cancel", document =>
            {
                LoadUnitsSession session = Session;
                if (session == null)
                    return;
                int erased = session.Cancel();
                document.Editor.WriteMessage("\nHVACLOADUNITS review cancelled: " + erased + " draft units erased, nothing was written.");
                NotifyEnd(document, new ReviewEnd { State = ReviewEnd.Cancelled, Erased = erased });
                EndReview();
            });
        }

        // Multi-row edit (Batch): the planned edits collected instead of queued one by one, the refused count and the first reason.
        private List<LoadUnitsEdit> _batch;
        private int _batchRefused;
        private string _batchReason;

        /// <summary>
        /// Multi-row edit of the window: every Set* call made inside <paramref name="edits"/> is planned, then all are applied in ONE queued write
        /// (one HVACREVIEWDO: one undo group). True when that write was queued.
        /// </summary>
        public bool Batch(Action edits, out int planned, out int refused, out string reason)
        {
            planned = 0;
            refused = 0;
            reason = null;
            if (Session == null || _batch != null)
                return false;
            List<LoadUnitsEdit> list;
            _batch = new List<LoadUnitsEdit>();
            _batchRefused = 0;
            _batchReason = null;
            try
            {
                edits();
            }
            finally
            {
                list = _batch;
                refused = _batchRefused;
                reason = _batchReason;
                _batch = null;
            }

            planned = list.Count;
            if (list.Count == 0)
            {
                if (refused > 0)
                    Fill();
                return false;
            }

            string label = list.Count == 1 ? list[0].Describe() : list[0].Op + " on " + list.Count.ToString(CultureInfo.InvariantCulture) + " rows";
            bool queued = Run(label, document =>
            {
                foreach (LoadUnitsEdit edit in list)
                {
                    string problem = Session == null ? "no review" : Session.Apply(edit, text => document.Editor.WriteMessage(text));
                    if (problem != null)
                        document.Editor.WriteMessage("\nHVACLOADUNITS: " + problem);
                    if (Session == null)
                        break;
                }

                if (Session != null)
                {
                    Session.Reload();
                    AfterReload();
                }
            });
            if (!queued)
                Fill();
            return queued;
        }

        /// <summary>Plans an operation and queues it; false (and the reason in the window) when it is refused. Inside Batch: only planned.</summary>
        internal bool Edit(LoadUnitsOp op)
        {
            if (Session == null)
                return false;
            string error;
            LoadUnitsEdit edit = Session.Model.Plan(op, out error);
            if (_batch != null)
            {
                if (edit == null)
                {
                    _batchRefused++;
                    if (_batchReason == null)
                        _batchReason = (op.Id ?? "") + ": " + error;
                    Log.Add("not done: " + op.Op + " " + op.Id + ": " + error);
                    return false;
                }

                _batch.Add(edit);
                return true;
            }

            if (edit == null)
            {
                SetStatus("Not done: " + error);
                Fill();
                return false;
            }

            bool queued = Run(edit.Describe(), document =>
            {
                string problem = Session == null ? "no review" : Session.Apply(edit, text => document.Editor.WriteMessage(text));
                if (problem != null)
                    document.Editor.WriteMessage("\nHVACLOADUNITS: " + problem);
                if (Session != null)
                {
                    Session.Reload();
                    AfterReload();
                }
            });
            if (!queued)
                Fill();
            return queued;
        }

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
    /// Test mode of HVACLOADUNITS (docs/SIZING_REVIEW_PLAN.md, section 5): HVACAI_TEST_ANSWER yes commits at once, no or esc cancels;
    /// otherwise HVACAI_TEST_REVIEW names a JSON file of operations (LoadUnitsScript) run in order inside the command, through the
    /// window's own controls where the host has a window (cells, buttons), ending with commit or cancel. Neither: nothing happens.
    /// </summary>
    internal static class LoadUnitsTestDriver
    {
        internal static bool Run(Document document, Action<string> log)
        {
            if (!TestMode.Enabled)
                return false;
            LoadUnitsApp app = LoadUnitsApp.Instance;
            if (app.Session == null)
                return false;

            ConfirmAnswer answer;
            string script = (System.Environment.GetEnvironmentVariable(ReviewTestDriver.ScriptVariable) ?? "").Trim();
            bool answered = ProposalConfirm.TryTestAnswer(out answer);
            if (!answered && script.Length == 0)
                return false;

            ReviewActions.Inline = true;
            try
            {
                LoadUnitsPalette palette = app.Palette;
                TestMode.Log("load-units review driven through " + (palette != null ? "the controls of the window (" + app.HostKind + ")" : "the session (no window in this host)"));
                if (palette != null)
                    palette.SetWriteEnabled(true);
                if (answered)
                {
                    TestMode.Log("load-units review " + ProposalConfirm.ToText(answer) + " from HVACAI_TEST_ANSWER");
                    End(app, answer == ConfirmAnswer.Yes);
                    return true;
                }

                TestMode.Log("load-units review script " + script);
                LoadUnitsScript ops = LoadUnitsScript.Parse(File.ReadAllText(script));
                foreach (LoadUnitsOp op in ops.Ops)
                {
                    if (op.IsEnd)
                    {
                        End(app, op.IsOp("commit"));
                        return true;
                    }

                    if (app.Session == null)
                        break;
                    Step(app, op, log);
                }

                log("\nHVACLOADUNITS: the review script ended without commit or cancel; the review stays open.");
                return true;
            }
            finally
            {
                ReviewActions.Inline = false;
            }
        }

        /// <summary>The AI bridge's test tool test_review (kind load_units): presses Commit or Cancel now (inside the running command).</summary>
        internal static void EndNow(LoadUnitsApp app, bool commit)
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

        private static void End(LoadUnitsApp app, bool commit)
        {
            LoadUnitsPalette palette = app.Palette;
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

        private static void Step(LoadUnitsApp app, LoadUnitsOp op, Action<string> log)
        {
            LoadUnitsPalette palette = app.Palette;
            app.Session.Reload();
            if (palette != null)
                palette.SetRows(app.Session.Rows());

            if (palette != null && op.IsOp("set_safety"))
            {
                palette.SimulateSafety(op.Value.HasValue ? op.Value.Value.ToString("R", CultureInfo.InvariantCulture) : "");
                return;
            }

            int row = palette == null || op.Id == null ? -1 : palette.IndexOf(op.Id);
            if (palette != null && row >= 0)
            {
                if (op.IsOp("set_type"))
                {
                    palette.SimulateEdit(row, LoadUnitsPalette.TypeColumn, string.IsNullOrEmpty(op.Type) ? LoadUnitsPalette.Auto : op.Type);
                    return;
                }

                if (op.IsOp("set_wm2"))
                {
                    palette.SimulateEdit(row, LoadUnitsPalette.WColumn,
                        op.Value.HasValue && op.Value.Value >= 0 ? op.Value.Value.ToString("R", CultureInfo.InvariantCulture) : "");
                    return;
                }

                if (op.IsOp("set_model") && !op.Model.HasValue)
                {
                    // Two cells, as the user edits them: the model, then the number of units.
                    palette.SimulateEdit(row, LoadUnitsPalette.ModelColumn, palette.LabelOfIndex(row, op.Index));
                    app.Session.Reload();
                    palette.SetRows(app.Session.Rows());
                    row = palette.IndexOf(op.Id);
                    palette.SimulateEdit(row, LoadUnitsPalette.CountColumn, op.Count > 0 ? op.Count.ToString(CultureInfo.InvariantCulture) : "");
                    return;
                }

                if (op.IsOp("set_family"))
                {
                    palette.SimulateEdit(row, LoadUnitsPalette.FamilyColumn, string.IsNullOrEmpty(op.Family) ? LoadUnitsPalette.DefaultFamily : op.Family);
                    return;
                }

                if (op.IsOp("set_variant"))
                {
                    palette.SimulateEdit(row, LoadUnitsPalette.VariantColumn, op.Variant ?? "");
                    return;
                }

                if (op.IsOp("set_flex"))
                {
                    palette.SimulateEdit(row, LoadUnitsPalette.FlexColumn,
                        op.Value.HasValue && op.Value.Value > 0 ? op.Value.Value.ToString("R", CultureInfo.InvariantCulture) : "");
                    return;
                }

                if (op.IsOp("set_reach"))
                {
                    palette.SimulateEdit(row, LoadUnitsPalette.ReachColumn,
                        op.Value.HasValue && op.Value.Value > 0 ? op.Value.Value.ToString("R", CultureInfo.InvariantCulture) : "");
                    return;
                }

                if (op.IsOp("set_wall") || op.IsOp("set_gap_along") || op.IsOp("set_gap_across") || op.IsOp("set_gap_back") || op.IsOp("set_rows"))
                {
                    int column = op.IsOp("set_wall") ? LoadUnitsPalette.WallColumn : op.IsOp("set_gap_along") ? LoadUnitsPalette.GapAlongColumn
                        : op.IsOp("set_gap_across") ? LoadUnitsPalette.GapAcrossColumn : op.IsOp("set_gap_back") ? LoadUnitsPalette.GapBackColumn
                        : LoadUnitsPalette.RowsColumn;
                    palette.SimulateEdit(row, column,
                        op.Value.HasValue && op.Value.Value >= 0 ? op.Value.Value.ToString("R", CultureInfo.InvariantCulture) : "");
                    return;
                }

                if (op.IsOp("set_facing"))
                {
                    palette.SimulateEdit(row, LoadUnitsPalette.FacingColumn,
                        UnitSpacing.NormalizeFacing(op.Facing) != null ? LoadUnitsPalette.FacingLabel(op.Facing) : (op.Facing ?? "").Trim());
                    return;
                }

                if (op.IsOp("auto_model") || op.IsOp("skip") || op.IsOp("reset_units") || op.IsOp("reconnect_flex"))
                {
                    palette.SimulateSelect(row);
                    palette.Press(op.IsOp("auto_model") ? palette.AutoModelButton : op.IsOp("skip") ? palette.SkipButton
                        : op.IsOp("reconnect_flex") ? palette.ReconnectButton : palette.ResetButton);
                    return;
                }
            }

            if (!app.Edit(op))
            {
                log("\nHVACLOADUNITS review script: operation " + op.Op + " " + op.Id + " was refused.");
                TestMode.Log("load-units review op refused: " + op.Op + " " + op.Id);
            }
        }
    }
}
