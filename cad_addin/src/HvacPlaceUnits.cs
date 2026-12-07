using System;
using System.Collections.Generic;
using System.Globalization;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using HvacAiCadAddin.Ducts;
using HvacAiCadAddin.Load;
using HvacAiCadAddin.Pipes;
using HvacAiCadAddin.Units;

namespace HvacAiCadAddin.Commands
{
    // HVACPLACEUNITS: chooses and places VRV indoor units (Daikin cassette, FCU-CAS-n kW blocks of the
    // template) in the rooms HVACROOMS found. It reads the HVAC-ROOM polylines (HVACAI_ROOM xdata) and,
    // when the heat-load command has run, their HVACAI_LOAD load; a room without a load can be given a kW
    // in the dialog. Per room the smallest unit that covers the load is chosen, or the load is split into
    // equal units when it exceeds the largest allowed unit. The units are previewed as transient outlines;
    // on Yes they are inserted on the template's indoor-unit layer in one undo group and tagged with the
    // HVACAI_PLACED xdata. A new run replaces the units earlier tagged for the same rooms. Nothing is
    // changed before Yes. Pre-selected room polylines limit the run to those rooms.
    public class HvacPlaceUnitsCommand
    {
        [CommandMethod("HVACPLACEUNITS", CommandFlags.UsePickSet)]
        public void HvacPlaceUnits()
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
                document.Editor.WriteMessage("\nHVACPLACEUNITS stopped: " + ex.Message);
            }
        }

        private static void Run(Document document)
        {
            Database db = document.Database;
            Editor editor = document.Editor;
            Action<string> log = text => editor.WriteMessage("{0}", text);

            // 1. The rooms: the pickfirst set when it holds room polylines, otherwise every room of the space.
            List<ObjectId> candidates = new List<ObjectId>();
            PromptSelectionResult implied = editor.SelectImplied();
            if (implied.Status == PromptStatus.OK && implied.Value != null)
                candidates.AddRange(implied.Value.GetObjectIds());
            int shafts;
            List<RoomUnitInput> rooms = UnitOperation.ReadRooms(db, candidates, out shafts);
            if (rooms.Count == 0 && candidates.Count > 0)
                rooms = UnitOperation.ReadRooms(db, UnitOperation.AllRoomPolylines(editor), out shafts);
            if (rooms.Count == 0 && candidates.Count == 0)
                rooms = UnitOperation.ReadRooms(db, UnitOperation.AllRoomPolylines(editor), out shafts);
            if (rooms.Count == 0)
            {
                log(UnitOperation.NoRoomsMessage);
                return;
            }

            log(UnitOperation.RoomsReadMessage(rooms.Count, shafts));

            // 2. Dialog.
            UnitSettings settings;
            List<RoomUnitPlan> plans;
            using (UnitPlacementForm form = new UnitPlacementForm(rooms))
            {
                if (DialogHost.ShowModal(form) != System.Windows.Forms.DialogResult.OK)
                    return;
                settings = form.Settings;
                plans = form.Plans;
            }

            // 3. Place inside each polygon.
            UnitFamily family;
            List<string> roomIds;
            List<PlannedUnit> units = UnitOperation.Place(plans, settings, log, out family, out roomIds, rooms);

            // 4. Preview and confirm.
            if (UnitOperation.Confirm(editor, units, family, plans.Count) != ConfirmAnswer.Yes)
            {
                editor.WriteMessage("\nNothing was written.");
                return;
            }

            // 5. Write in one undo group; the template supplies missing blocks and the layer.
            UnitOperation.Write(db, editor, units, roomIds, log);
        }
    }

    // HVACPLACEUNITS without its dialog (docs/PHASE2_PLAN.md section 3, step 6): reading the rooms, the dialog's default
    // choice of units, placing them in the polygons, the preview with Yes/No and the writer. The command and the AI
    // bridge (propose_units) both call it; messages go through log (the command line).
    internal static class UnitOperation
    {
        internal static string NoRoomsMessage
        {
            get
            {
                return string.Format(CultureInfo.CurrentCulture,
                    "\nNo rooms found. Run HVACROOMS first (closed polylines on {0} with {1} data).",
                    UnitSettings.RoomLayer, UnitSettings.RoomApp);
            }
        }

        internal static string RoomsReadMessage(int rooms, int shafts)
        {
            return string.Format(CultureInfo.CurrentCulture, "\nHVACPLACEUNITS: {0} rooms read{1}.", rooms,
                shafts > 0 ? string.Format(CultureInfo.InvariantCulture, " ({0} shafts skipped)", shafts) : "");
        }

        internal static List<ObjectId> AllRoomPolylines(Editor editor)
        {
            SelectionFilter filter = new SelectionFilter(new[]
            {
                new TypedValue((int)DxfCode.ExtendedDataRegAppName, UnitSettings.RoomApp),
                new TypedValue((int)DxfCode.LayerName, UnitSettings.RoomLayer)
            });
            PromptSelectionResult all = editor.SelectAll(filter);
            return all.Status == PromptStatus.OK && all.Value != null
                ? new List<ObjectId>(all.Value.GetObjectIds())
                : new List<ObjectId>();
        }

        /// <summary>Closed polylines that carry HVACAI_ROOM data, sorted by room id. Shafts are counted, not returned.</summary>
        internal static List<RoomUnitInput> ReadRooms(Database db, IList<ObjectId> ids, out int shafts)
        {
            shafts = 0;
            List<RoomUnitInput> rooms = new List<RoomUnitInput>();
            using (Transaction transaction = db.TransactionManager.StartTransaction())
            {
                foreach (ObjectId id in ids)
                {
                    Polyline polyline = transaction.GetObject(id, OpenMode.ForRead) as Polyline;
                    if (polyline == null || polyline.IsErased || polyline.NumberOfVertices < 3)
                        continue;

                    RoomTags.RoomTag room = RoomTags.ParseRoom(ReadXData(polyline, UnitSettings.RoomApp));
                    if (room == null)
                        continue;
                    if (room.IsShaft)
                    {
                        shafts++;
                        continue;
                    }

                    double[][] polygon = ToPolygon(polyline);
                    if (polygon.Length < 3)
                        continue;

                    RoomUnitInput input = new RoomUnitInput
                    {
                        Id = room.Id,
                        Name = room.Name,
                        AreaM2 = room.AreaM2,
                        Polygon = polygon
                    };
                    RoomTags.LoadTag load = RoomTags.ParseLoad(ReadXData(polyline, UnitSettings.LoadApp));
                    if (load != null && load.LoadKw > 0)
                        input.LoadKw = load.LoadKw;
                    rooms.Add(input);
                }

                transaction.Commit();
            }

            rooms.Sort((a, b) => string.Compare(a.Id, b.Id, StringComparison.OrdinalIgnoreCase));
            return rooms;
        }

        /// <summary>
        /// What the dialog settles on when it is accepted as it opens: every room with a load is ticked and gets
        /// UnitSelector.Choose with the settings and no fixed number of units; rooms without a load are left out.
        /// </summary>
        internal static List<RoomUnitPlan> DefaultPlans(IList<RoomUnitInput> rooms, UnitSettings settings,
            IDictionary<string, RoomUnitOverride> overrides = null)
        {
            UnitFamily family = UnitCatalog.Find(settings.Family);
            List<RoomUnitPlan> plans = new List<RoomUnitPlan>();
            foreach (RoomUnitInput room in rooms)
            {
                if (double.IsNaN(room.LoadKw) || room.LoadKw <= 0)
                    continue;
                RoomUnitOverride own = null;
                if (overrides != null)
                    overrides.TryGetValue(room.Id, out own);
                UnitFamily roomFamily = own != null && UnitCatalog.TryFind(own.Family) != null ? UnitCatalog.TryFind(own.Family) : family;
                // plan P1: a pinned model (kW of the room's family) and / or number of units, as HVACLOADUNITS pins them; a model smaller
                // than the load is still placed (the choice says Undersized, the caller warns)
                UnitModel pinned = own != null && own.ModelKw.HasValue ? UnitCatalog.ModelOfKw(roomFamily, own.ModelKw.Value) : null;
                UnitChoice choice = UnitSelector.ChoosePinned(room.LoadKw, roomFamily, settings, pinned, own == null ? 0 : own.Units);
                if (choice == null)
                    continue;
                RoomUnitPlan plan = new RoomUnitPlan { Room = room, Choice = choice };
                if (own != null)
                {
                    plan.Family = UnitCatalog.TryFind(own.Family) == null ? null : roomFamily.Name;
                    plan.Variant = string.IsNullOrEmpty(own.Variant) ? null : own.Variant;
                    plan.FlexMm = own.FlexMm;
                    plan.OffsetMm = own.OffsetMm;
                    plan.ReachMm = own.ReachMm;
                    plan.WallMm = own.WallMm;
                    plan.GapAlongMm = own.GapAlongMm;
                    plan.GapAcrossMm = own.GapAcrossMm;
                    plan.Rows = own.Rows;
                    plan.RowFacing = own.RowFacing;
                    plan.GapBackMm = own.GapBackMm;
                }

                plans.Add(plan);
            }

            return plans;
        }

        /// <summary>
        /// The units of each plan placed in its room (warnings for tight and undersized rooms). A plan's own family (null: the project
        /// default of the settings) decides how: cassettes at the roomiest point of the polygon as before; wall, ceiling-suspended and
        /// floor-standing units with their back on the best wall; ducted and packaged units inside the room at the profile's wall offset
        /// with the assembly of their model (UNIT_FAMILIES_PLAN U3). <paramref name="allRooms"/> are the rooms next to them (their
        /// names tell the WC / balcony walls); null: the rooms of the plans.
        /// </summary>
        internal static List<PlannedUnit> Place(List<RoomUnitPlan> plans, UnitSettings settings, Action<string> log,
            out UnitFamily family, out List<string> roomIds, IList<RoomUnitInput> allRooms = null)
        {
            family = UnitCatalog.Find(settings.Family);
            List<PlannedUnit> units = new List<PlannedUnit>();
            roomIds = new List<string>();
            if (allRooms == null)
            {
                allRooms = new List<RoomUnitInput>();
                foreach (RoomUnitPlan plan in plans)
                    allRooms.Add(plan.Room);
            }

            foreach (RoomUnitPlan plan in plans)
            {
                roomIds.Add(plan.Room.Id);
                UnitFamily roomFamily = UnitCatalog.FamilyFor(plan.Family, settings);
                List<PlannedUnit> placed = PlaceRoom(plan, roomFamily, settings, allRooms, log);
                int tight = 0;
                foreach (PlannedUnit unit in placed)
                {
                    if (!unit.Pose.Fits)
                        tight++;
                    foreach (string warning in unit.Warnings)
                        log(string.Format(CultureInfo.CurrentCulture, "\nWarning: room {0}: {1}", plan.Room.Id, warning));
                }

                units.AddRange(placed);
                if (tight > 0)
                    log(string.Format(CultureInfo.CurrentCulture,
                        "\nWarning: room {0}: {1} unit(s) do not fit with the {2:0} mm clearance (placed anyway).",
                        plan.Room.Id, tight, settings.Clearance));
                if (plan.Choice.Undersized)
                    log(string.Format(CultureInfo.CurrentCulture, "\nWarning: room {0}: the units are smaller than the load.", plan.Room.Id));
            }

            return units;
        }

        /// <summary>The units of one plan in its room (see <see cref="Place"/>); the assembly of a ducted unit is in PlannedUnit.Assembly.</summary>
        internal static List<PlannedUnit> PlaceRoom(RoomUnitPlan plan, UnitFamily family, UnitSettings settings,
            IList<RoomUnitInput> allRooms, Action<string> log)
        {
            List<PlannedUnit> units = new List<PlannedUnit>();
            UnitModel model = plan.Choice.Model;
            int count = plan.Choice.Units;
            bool isDucted = family.Mount == UnitMount.Ducted || family.Mount == UnitMount.Packaged;
            // plan S4: row > project settings > room type (profile of a ducted family, "layout" block of the others) > default
            SpacingValues spacing = UnitSpacing.Resolve(plan.Own(), settings,
                UnitAssets.Spacing(plan.ProfileKey ?? RoomProfiles.OfName(plan.Room.Name, UnitAssets.Table()), isDucted), isDucted, family.Mount == UnitMount.Wall);
            if (family.Mount == UnitMount.Cassette)
            {
                List<PlacedUnitPose> poses = UnitPlacer.Place(
                    plan.Room.Polygon, count, family.WidthOf(model), family.HeightOf(model),
                    spacing.WallMm, spacing.GapAlongMm, spacing.GapAcrossMm, spacing.Rows, spacing.RowFacing, spacing.GapBackMm);
                for (int i = 0; i < poses.Count; i++)
                    units.Add(NewUnit(plan, family, model, i, poses.Count, poses[i]));
                return units;
            }

            LoadTable table = UnitAssets.Table();
            List<RoomNeighbour> neighbours = new List<RoomNeighbour>();
            foreach (RoomUnitInput other in allRooms)
            {
                if (!ReferenceEquals(other, plan.Room))
                    neighbours.Add(new RoomNeighbour { Polygon = other.Polygon, Wet = RoomProfiles.IsWetOrBalcony(other.Name, table) });
            }

            WallChoice wall = UnitWalls.Choose(plan.Room.Polygon, neighbours);
            if (wall == null)
                return units;
            if (!isDucted)
            {
                List<PlacedUnitPose> poses = UnitWalls.PlaceBacked(
                    wall, family, model, count, spacing.WallMm, spacing.GapAlongMm, spacing.GapAcrossMm, spacing.Rows, plan.Room.Polygon);
                for (int i = 0; i < poses.Count; i++)
                    units.Add(NewUnit(plan, family, model, i, poses.Count, poses[i]));
                // F1 (docs/UNIT_FACING_PLAN.md answer 4): wall, ceiling-suspended and floor-standing units ignore row_facing
                if (units.Count > 0 && UnitSpacing.Alternates(spacing.RowFacing))
                    units[0].Warnings.Add(UnitSpacing.FacingIgnoredNote);
                return units;
            }

            // ducted: the profile of the room type gives the variant, the flexible duct length, the wall offset and the reach (plan P3)
            AssemblyLibrary library = UnitAssets.Library(log);
            RoomAssemblyProfile profile = library == null ? null : library.ProfileFor(plan.ProfileKey ?? RoomProfiles.OfName(plan.Room.Name, table));
            string variant = !string.IsNullOrEmpty(plan.Variant) ? plan.Variant : profile == null ? "1" : profile.Variant;
            double flex = plan.FlexMm > 0 ? plan.FlexMm : profile == null ? 0 : profile.FlexMm;
            double offset = plan.OffsetMm.HasValue ? plan.OffsetMm.Value : profile == null ? 500 : profile.OffsetMm;
            double reach = plan.ReachMm > 0 ? plan.ReachMm : profile == null ? 0 : profile.ReachMm;
            AssemblyPick pick = library == null ? null : library.Pick(family, model, variant);
            double maxFlex = library == null ? AssemblyLibrary.MaxFlexMm : library.MaxFlex;
            List<DuctedPlacement> ducted = DuctedPlacement.Place(
                wall, family, model, pick == null ? null : pick.Sample, count, offset, flex, maxFlex, plan.Room.Polygon, reach,
                spacing.WallMm, spacing.GapAlongMm, spacing.GapAcrossMm, spacing.Rows, spacing.RowFacing, spacing.GapBackMm);
            for (int i = 0; i < ducted.Count; i++)
            {
                PlannedUnit unit = NewUnit(plan, family, model, i, ducted.Count, ducted[i].Pose);
                unit.Assembly = ducted[i].Assembly;
                unit.Warnings.AddRange(ducted[i].Warnings);
                unit.Variant = pick != null && pick.Sample != null ? pick.Sample.Variant : variant;
                unit.FlexMm = flex;
                unit.ReachMm = unit.Assembly == null ? double.NaN : AssemblyFit.SupplyReach(unit.Assembly, unit.Pose.Rotation);
                if (i == 0 && pick != null)
                    unit.Warnings.AddRange(pick.Warnings);
                if (unit.Assembly != null)
                {
                    unit.Warnings.AddRange(unit.Assembly.Warnings);
                    unit.Warnings.AddRange(AssemblyChecks.Run(unit.Assembly, plan.Room.Polygon, maxFlex));
                }

                units.Add(unit);
            }

            return units;
        }

        /// <summary>
        /// The assembly of a ducted unit that stands where it is (HVACLOADUNITS: a model, variant, flexible duct length or reach changed): the
        /// sample of its model and <paramref name="variant"/> (null: the profile's) at its insertion, flexible ducts at <paramref name="flexMm"/>
        /// (0: the profile's), supply diffusers at <paramref name="reachMm"/> from the unit (0: the profile's; plan P3); the warnings of the pick
        /// and the checks go to the unit.
        /// </summary>
        internal static void Assemble(PlannedUnit unit, double[][] room, string profileKey, string variant, double flexMm, Action<string> log,
            double reachMm = 0)
        {
            AssemblyLibrary library = UnitAssets.Library(log);
            if (library == null)
                return;
            RoomAssemblyProfile profile = library.ProfileFor(profileKey);
            string wanted = string.IsNullOrEmpty(variant) ? profile.Variant : variant;
            double flex = flexMm > 0 ? flexMm : profile.FlexMm;
            double reach = reachMm > 0 ? reachMm : profile.ReachMm;
            AssemblyPick pick = library.Pick(unit.Family, unit.Model, wanted);
            unit.Warnings.AddRange(pick.Warnings);
            if (pick.Sample == null)
                return;
            double[] at = UnitPlacer.InsertionPoint(unit.Pose, unit.Family, unit.Model);
            unit.Assembly = AssemblyFit.Place(pick.Sample, at[0], at[1], unit.Pose.Rotation, false, flex, library.MaxFlex, room, reach);
            unit.Variant = pick.Sample.Variant;
            unit.FlexMm = flex;
            unit.ReachMm = AssemblyFit.SupplyReach(unit.Assembly, unit.Pose.Rotation);
            unit.Warnings.AddRange(unit.Assembly.Warnings);
            unit.Warnings.AddRange(AssemblyChecks.Run(unit.Assembly, room, library.MaxFlex));
        }

        private static PlannedUnit NewUnit(RoomUnitPlan plan, UnitFamily family, UnitModel model, int index, int of, PlacedUnitPose pose)
        {
            PlannedUnit unit = new PlannedUnit { RoomId = plan.Room.Id, Family = family, Model = model, Number = index + 1, OfCount = of, Pose = pose };
            if (!string.IsNullOrEmpty(pose.Warning))
                unit.Warnings.Add(pose.Warning);
            return unit;
        }

        /// <summary>The preview (unit outlines with their diagonals and kW, red when a unit does not fit) and Yes/No.</summary>
        internal static ConfirmAnswer Confirm(Editor editor, List<PlannedUnit> units, UnitFamily family, int rooms)
        {
            string message = string.Format(
                CultureInfo.InvariantCulture,
                "\nPlace {0} indoor units in {1} rooms? [Yes/No] <Yes>: ", units.Count, rooms);
            return ProposalConfirm.Ask(editor, message, preview =>
            {
                foreach (PlannedUnit unit in units)
                {
                    UnitFamily shape = unit.Family ?? family;
                    double[][] corners = UnitPlacer.Corners(unit.Pose, shape.WidthOf(unit.Model), shape.HeightOf(unit.Model));
                    Outline outline = new Outline { Closed = true };
                    foreach (double[] corner in corners)
                        outline.Add(new Vec2(corner[0], corner[1]));
                    short colour = unit.Pose.Fits ? (short)4 : (short)1;
                    preview.AddOutline(outline, 0, colour, 0);
                    preview.AddPolyline(new[] { new Vec2(corners[0][0], corners[0][1]), new Vec2(corners[2][0], corners[2][1]) }, 0, colour, 0);
                    preview.AddPolyline(new[] { new Vec2(corners[1][0], corners[1][1]), new Vec2(corners[3][0], corners[3][1]) }, 0, colour, 0);
                    preview.AddText(new Vec2(corners[0][0] + 40, unit.Pose.Y - 60),
                        unit.Model.Kw.ToString("0.0", CultureInfo.InvariantCulture) + " kW", 120, colour, 0);
                    if (unit.Assembly != null)
                    {
                        foreach (PlacedPart part in unit.Assembly.Parts)
                        {
                            if (part.Vertices != null)
                            {
                                Vec2[] line = new Vec2[part.Vertices.Length];
                                for (int i = 0; i < line.Length; i++)
                                    line[i] = new Vec2(part.Vertices[i][0], part.Vertices[i][1]);
                                preview.AddPolyline(line, 0, 3, 0);
                            }
                            else
                            {
                                Outline box = new Outline { Closed = true };
                                foreach (double[] corner in part.Corners)
                                    box.Add(new Vec2(corner[0], corner[1]));
                                preview.AddOutline(box, 0, 3, 0);
                            }
                        }
                    }
                }
            });
        }

        /// <summary>Inserts the units (one undo group; the template supplies missing blocks and the layer) and reports it.</summary>
        internal static UnitWriteResult Write(Database db, Editor editor, List<PlannedUnit> units, List<string> roomIds, Action<string> log)
        {
            UnitWriteResult result = WriteWithTemplate(db, editor, units, roomIds, log, false);
            log(string.Format(CultureInfo.CurrentCulture, "\nHVACPLACEUNITS: inserted {0} indoor units on {1}{2}.", result.Inserted, UnitSettings.UnitLayer,
                result.Erased > 0
                    ? string.Format(CultureInfo.InvariantCulture, " and replaced {0} units of an earlier run", result.Erased)
                    : ""));
            return result;
        }

        /// <summary>
        /// The writer with the template opened for it (missing blocks and the layer come from there), its notes on the command line.
        /// <paramref name="draft"/>: HVACLOADUNITS draft units (HVACAI_UNITDRAFT, nothing erased).
        /// </summary>
        internal static UnitWriteResult WriteWithTemplate(Database db, Editor editor, List<PlannedUnit> units, List<string> roomIds,
            Action<string> log, bool draft)
        {
            string error;
            TemplateSource template = null;
            string templatePath = TemplateLocator.GetTemplatePath(editor, false);
            if (templatePath != null)
                template = TemplateSource.TryOpen(templatePath, out error);
            else
                log("\nTemplate drawing not selected: missing unit blocks are drawn as simple blocks.");

            UnitWriteResult result;
            try
            {
                result = UnitPlacementWriter.Write(db, db.CurrentSpaceId, units, roomIds, template, draft);
            }
            finally
            {
                if (template != null)
                    template.Dispose();
            }

            foreach (string note in result.Notes)
                log("\nNote: " + note);
            return result;
        }

        private static IList<object> ReadXData(Entity entity, string app)
        {
            List<object> values = new List<object>();
            using (ResultBuffer buffer = entity.GetXDataForApplication(app))
            {
                if (buffer == null)
                    return values;
                foreach (TypedValue value in buffer)
                    values.Add(value.Value);
            }

            return values;
        }

        internal static double[][] ToPolygon(Polyline polyline)
        {
            List<double[]> points = new List<double[]>();
            for (int i = 0; i < polyline.NumberOfVertices; i++)
            {
                Point2d point = polyline.GetPoint2dAt(i);
                points.Add(new[] { point.X, point.Y });
            }

            if (points.Count > 1)
            {
                double[] first = points[0], last = points[points.Count - 1];
                if (Math.Abs(first[0] - last[0]) < 1e-9 && Math.Abs(first[1] - last[1]) < 1e-9)
                    points.RemoveAt(points.Count - 1);
            }

            return points.ToArray();
        }
    }

    // The unit assemblies and the room names. The sample assemblies are read from the template at run time (step U4a: no
    // unit_assemblies.json; cached per template path and file write time, so saving the template is picked up by the next command);
    // unit_profiles.json and heat_load_table.json come from the add-in folder or above it (the repository); test mode: the folder of
    // HVACAI_TEST_DATA (the add-in runs from a copy there).
    internal static class UnitAssets
    {
        private static AssemblyLibrary _library;
        private static LoadTable _table;
        private static string _folder;
        private static string _error;
        private static string _libraryKey;
        private static bool _libraryBuilt;

        private static string Folder
        {
            get
            {
                string test = TestMode.Enabled ? Environment.GetEnvironmentVariable("HVACAI_TEST_DATA") : null;
                return !string.IsNullOrEmpty(test) ? test : System.IO.Path.GetDirectoryName(typeof(UnitAssets).Assembly.Location);
            }
        }

        private static void Reset()
        {
            string folder = Folder;
            if (folder == _folder)
                return;
            _folder = folder;
            _library = null;
            _libraryBuilt = false;
            _table = null;
            _error = null;
            try
            {
                string path = LoadCore.FindFile(folder, LoadCore.TableName);
                if (path != null)
                    _table = LoadCore.ParseTable(System.IO.File.ReadAllText(path));
            }
            catch (System.Exception)
            {
                _table = null;
            }
        }

        // Reads the samples of the template at <path>; sets _library or _error.
        private static void Build(string path)
        {
            _library = null;
            _error = null;
            try
            {
                string profiles = AssemblyLibrary.FindProfiles(_folder);
                if (profiles == null)
                    throw new System.IO.FileNotFoundException(AssemblyLibrary.ProfilesName + " was not found next to the add-in or above it.");
                string error;
                using (TemplateSource template = TemplateSource.TryOpen(path, out error))
                {
                    if (template == null)
                        throw new System.IO.IOException(error);
                    _library = AssemblyLibrary.FromEntities(UnitSampleReader.Read(template.SideDatabase), profiles, System.IO.Path.GetFileName(path));
                }
            }
            catch (System.Exception ex)
            {
                _library = null;
                _error = ex.Message;
            }
        }

        /// <summary>
        /// The room type's spacing from unit_profiles.json alone (no template needed, so cassette and wall families need no library); an
        /// unreadable or missing file gives an empty spacing.
        /// </summary>
        internal static RoomSpacing Spacing(string roomType, bool ducted)
        {
            Reset();
            try
            {
                string text = AssemblyLibrary.FindProfiles(_folder);
                if (text != null)
                    return LoadCore.Read<ProfileFile>(text, AssemblyLibrary.ProfilesName).SpacingFor(roomType, ducted);
            }
            catch (System.Exception)
            {
            }

            return new RoomSpacing();
        }

        /// <summary>The assemblies of the template and the profiles, or null (a note on the command line) when they are not usable.</summary>
        internal static AssemblyLibrary Library(Action<string> log)
        {
            Reset();
            string path = TemplateLocator.GetTemplatePath(null, false);
            string key = path != null && System.IO.File.Exists(path) ? path + "|" + System.IO.File.GetLastWriteTimeUtc(path).Ticks : null;
            if (!_libraryBuilt || key != _libraryKey)
            {
                _libraryBuilt = true;
                _libraryKey = key;
                if (key == null)
                {
                    _library = null;
                    _error = "template drawing not found";
                }
                else
                {
                    Build(path);
                }
            }

            if (_library == null && _error != null && log != null)
            {
                log("\nNote: the sample unit assemblies of the template / unit_profiles.json are not usable (" + _error + "): ducted units are placed without their assembly.");
                _error = null;
            }

            return _library;
        }

        /// <summary>The heat-load table whose keywords tell the room types (null: only the VS / VSH names count as wet).</summary>
        internal static LoadTable Table()
        {
            Reset();
            return _table;
        }
    }
}
