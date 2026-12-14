using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using HvacAiCadAddin.Bridge;
using HvacAiCadAddin.Ducts;
using HvacAiCadAddin.Pipes;
using HvacAiCadAddin.Risers;
using HvacAiCadAddin.Sizing;
using HvacAiCadAddin.Vrv;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Application;
using AcDocument = Autodesk.AutoCAD.ApplicationServices.Document;

namespace HvacAiCadAddin.Commands
{
    // HVACMEPRISER (docs/MEP_RISER_PLAN.md, step R2): duct, water and drain risers through a shaft, one block per riser per
    // floor. The floor plans of a building sit side by side in model space, so every floor has a reference point (picked, the
    // farthest floor first as HVACRISER does) and the risers stand at the same place relative to it on every floor. The shaft
    // is defined on the first floor: optionally a closed outline, then the inner corner and a direction. Demands come from the
    // drawn network of each floor (HVACAI_FLOW of the ducts or the airflow of the terminals; the kW / LPM of the water units;
    // the kW of the indoor units for a drain) or are typed in the table. MepRiserSizer / MepRiserLayout (AutoCAD-free core, R1)
    // size every segment and place the risers; the table shows the result and takes edits (heights, demands, sizes); Apply
    // writes REC-UP (duct, a dynamic block) or c-sec (pipe, scaled to its outside diameter) per riser and floor, a label per
    // floor and a schedule in one undo group (MepRiserWriter). Nothing is written before the last Yes.
    public class HvacMepRiserCommand
    {
        [CommandMethod("HVACMEPRISER")]
        public void HvacMepRiser()
        {
            AcDocument document = AcApp.DocumentManager.MdiActiveDocument;
            if (document == null)
                return;

            try
            {
                Run(document, null);
            }
            catch (System.Exception ex)
            {
                document.Editor.WriteMessage("\nHVACMEPRISER stopped: " + ex.Message);
            }
        }

        /// <summary>
        /// The whole command. <paramref name="ai"/> (the AI bridge, propose_risers; R4) answers the kind, the pair / single choice, the system settings
        /// (no dialogs: the remembered settings with the AI's fields over them) and the name / height / demand of the floors; the user still picks the
        /// floors and the shaft, edits and applies the table and answers the last Yes/No in CAD. The end is left in ai.Answer.
        /// </summary>
        internal static void Run(AcDocument document, MepRiserAi ai)
        {
            Database db = document.Database;
            Editor editor = document.Editor;
            Action<string> log = text => editor.WriteMessage("{0}", text);
            MepRiserTestInput test = TestMode.Enabled ? MepRiserTestInput.Load() : null;
            RiserSettings riserSettings = RiserSettingsStore.Load();
            if (ai != null)
                ai.Answer = "esc";

            // 1. The kind of riser and its system(s).
            MepRiserKind kind;
            if (ai != null)
                kind = ai.Kind;
            else if (test != null && test.Kind.HasValue)
                kind = test.Kind.Value;
            else if (!MepRiserPrompts.AskKind(editor, out kind))
                return;

            MepRiserInput input = new MepRiserInput { Kind = kind };
            if (!MepRiserPrompts.BuildSystems(editor, db, input, test, log, ai))
                return;

            // 2 and 3. The floors with their reference points and demands.
            if (ai != null)
                ai.Stage(BridgeStages.WaitingUserPick, "Pick the reference point of each floor in CAD (the farthest floor from the source first), Enter to finish.");
            if (!MepRiserPrompts.AskFloors(editor, db, input, test, riserSettings.FloorHeight, log, ai))
                return;

            // 4. The shaft on the first floor.
            if (ai != null)
                ai.Stage(BridgeStages.WaitingUserPick, "Pick the shaft outline (or Enter), the inner corner of the shaft and the direction of its first wall in CAD.");
            if (!MepRiserPrompts.AskShaft(editor, db, input, test, log))
                return;

            // 5. Sizes and layout; a pair that does not fit gets a second position.
            List<RiserFootprint> existing = MepRiserOperation.ReadExisting(db);
            MepRiserPlan plan = MepRiserOperation.Compute(input, existing);
            if (!plan.AllFit && input.Specs.Count > 1 && input.Specs.All(s => s.Group == 0))
            {
                foreach (string warning in plan.Warnings)
                    log("\nWarning: " + warning);
                Vec2 second;
                if (MepRiserPrompts.AskSecondPosition(editor, input, test, out second))
                {
                    input.SetSecondPosition(second);
                    plan = MepRiserOperation.Compute(input, existing);
                }
            }

            // 6. The table.
            if (ai != null)
                ai.Stage(BridgeStages.WaitingUserTable,
                    "The riser size table is open in CAD: the user checks the floors, demands and sizes, then Applies or Cancels.");
            using (MepRiserForm form = new MepRiserForm(input, () => MepRiserOperation.Compute(input, existing)))
            {
                if (DialogHost.ShowModal(form) != System.Windows.Forms.DialogResult.OK || form.Plan == null)
                {
                    log("\nNothing was drawn.");
                    if (ai != null)
                    {
                        ai.Answer = "cancelled";
                        ai.Input = input;
                    }

                    return;
                }

                plan = form.Plan;
            }

            foreach (string warning in plan.Warnings)
                log("\nWarning: " + warning);

            // 7. The schedule point, the preview and the last question.
            Vec2 schedule;
            if (ai != null && ai.Schedule.HasValue)
            {
                schedule = ai.Schedule.Value;
            }
            else if (test != null && test.Schedule.HasValue)
            {
                schedule = test.Schedule.Value;
            }
            else
            {
                if (ai != null)
                    ai.Stage(BridgeStages.WaitingUserPick, "Pick the top-left point of the riser schedule in CAD.");
                PromptPointResult scheduleResult = editor.GetPoint(new PromptPointOptions("\nTop-left point of the riser schedule: "));
                if (scheduleResult.Status != PromptStatus.OK)
                {
                    log("\nNothing was drawn.");
                    return;
                }

                Point3d wcs = scheduleResult.Value.TransformBy(editor.CurrentUserCoordinateSystem);
                schedule = new Vec2(wcs.X, wcs.Y);
            }

            string question = string.Format(CultureInfo.InvariantCulture,
                "\n{0} riser(s) x {1} floor(s): {2} blocks, labels and a schedule. Draw them? [Yes/No] <Yes>: ",
                plan.Risers.Count, input.Floors.Count, plan.Blocks.Count);
            if (ai != null)
            {
                ai.Stage(BridgeStages.WaitingYesNo, "The riser preview is shown in CAD: waiting for the user's Yes / No.");
                ai.Input = input;
                ai.Plan = plan;
            }

            ConfirmAnswer last = ProposalConfirm.Ask(editor, question, preview => MepRiserOperation.Preview(preview, plan, riserSettings.TextHeight));
            if (last != ConfirmAnswer.Yes)
            {
                log("\nNothing was drawn.");
                if (ai != null)
                    ai.Answer = ProposalConfirm.ToText(last);
                return;
            }

            // 8. Write.
            using (PipeTemplateHolder template = new PipeTemplateHolder(editor))
            {
                MepRiserWriteOptions options = new MepRiserWriteOptions
                {
                    TextHeight = riserSettings.TextHeight,
                    ScheduleX = schedule.X,
                    ScheduleY = schedule.Y
                };
                MepRiserWriteResult result = MepRiserWriter.Write(db, plan, options, template.Open, log);
                if (ai != null)
                    ai.Written = result;
                if (!result.Ok)
                {
                    log("\n" + result.Error + " Nothing was drawn.");
                    if (ai != null)
                        ai.Answer = "failed";
                    return;
                }

                if (ai != null)
                    ai.Answer = "applied";

                log(string.Format(CultureInfo.InvariantCulture,
                    "\nHVACMEPRISER: {0} blocks ({1} REC-UP, {2} c-sec), {3} labels, schedule as {4}.",
                    result.Blocks, result.Ducts, result.Pipes, result.Labels, result.UsedTable ? "a table" : "an MText"));
                foreach (string note in result.Notes)
                    log("\nNote: " + note);
            }
        }
    }

    // ------------------------------------------------------------------------------------------------------------------------
    // The model of one run (no prompts, no dialogs): what the user chose, the floors, the shaft.

    /// <summary>One floor the AI names (propose_risers): by order, the n-th floor the user picks. Only what is given is used; the rest is asked as before.</summary>
    internal sealed class MepRiserAiFloor
    {
        public string Name;
        public double? HeightMm;

        /// <summary>The demand as typed in the table: CMH for a duct, "15 kW" / "300 LPM" for water, kW for a drain.</summary>
        public string Demand;
    }

    /// <summary>
    /// What the AI bridge passes to HVACMEPRISER (propose_risers, step R4): the kind, pair or single, the duct preset or the water options (the
    /// remembered ones with the AI's fields over them, never saved), the name / height / demand of the floors and the schedule point. The AI never
    /// decides a size: the table opens in CAD for the user. The end is read back from <see cref="Answer"/> (applied, cancelled, no, esc, failed).
    /// </summary>
    internal sealed class MepRiserAi
    {
        public MepRiserKind Kind;
        public bool Pair = true;
        public DuctPreset? Preset;
        public WaterSizeOptions Water;
        public readonly List<MepRiserAiFloor> Floors = new List<MepRiserAiFloor>();
        public Vec2? Schedule;
        public Action<string, string> Progress;

        public string Answer = "esc";
        public MepRiserInput Input;
        public MepRiserPlan Plan;
        public MepRiserWriteResult Written;

        public void Stage(string stage, string message)
        {
            if (Progress != null)
                Progress(stage, message);
        }
    }

    /// <summary>One riser to draw (one system; a pair is two of these). Specs with the same SizingOwner share one sizing.</summary>
    internal sealed class MepRiserSpec
    {
        /// <summary>"SA-1": the system code and a number that is new in the drawing.</summary>
        public string Id = "";
        /// <summary>"SA", "RA", "SE", "EA", "CHWS", "CHWR", ..., "DRAIN".</summary>
        public string Code = "";
        public RiserSystem System;
        public PipeKind Kind;
        public DuctPreset Preset;
        /// <summary>Duct: the settings of the dialog (velocity caps, limits); copied before the shaft cap is applied.</summary>
        public DuctSizingSettings DuctSettings;
        /// <summary>The template layer of a duct riser.</summary>
        public string DuctLayer = "";
        /// <summary>The index (in MepRiserInput.Specs) of the spec whose sizing this one uses; its own index = it sizes itself.</summary>
        public int SizingOwner;
        /// <summary>Placement group: specs of one group stand in one shaft frame.</summary>
        public int Group;
    }

    internal sealed class MepRiserFloorInput
    {
        public MepRiserFloor Core = new MepRiserFloor();
        public Vec2 Reference;
        /// <summary>Where the demand came from: "typed", "HVACAI_FLOW (3 ducts)", "3 terminals", "".</summary>
        public string Source = "";
    }

    internal sealed class MepRiserInput
    {
        public MepRiserKind Kind;
        public readonly List<MepRiserSpec> Specs = new List<MepRiserSpec>();
        public readonly List<MepRiserFloorInput> Floors = new List<MepRiserFloorInput>();
        /// <summary>The shaft of the first floor in world coordinates (open: no size limit).</summary>
        public RiserShaft Shaft;
        /// <summary>Frames of the placement groups above 0: where a riser that did not fit the shaft stands.</summary>
        public readonly Dictionary<int, RiserShaft> OwnFrames = new Dictionary<int, RiserShaft>();
        /// <summary>Sizes typed in the table: owner spec index and floor index to the typed text.</summary>
        public readonly Dictionary<string, string> SizeOverrides = new Dictionary<string, string>();
        public WaterSizingSettings Water;
        public DrainSlope Slope = DrainSlope.OneIn100;
        public double DrainFactor = DrainSettings.DefaultCondensateFactor;

        public static string OverrideKey(int owner, int floor)
        {
            return MepRiserTableEdit.OverrideKey(owner, floor);
        }

        public IEnumerable<int> Owners()
        {
            for (int i = 0; i < Specs.Count; i++)
            {
                if (Specs[i].SizingOwner == i)
                    yield return i;
            }
        }

        /// <summary>Moves the second spec out of the shaft to its own place (same direction, no size limit).</summary>
        public void SetSecondPosition(Vec2 corner)
        {
            RiserShaft frame = RiserShaft.Open(corner.X, corner.Y, Shaft.AngleDeg, Shaft.FlipV);
            OwnFrames[1] = frame;
            for (int i = 1; i < Specs.Count; i++)
                Specs[i].Group = 1;
        }

        public RiserShaft FrameOf(int group)
        {
            RiserShaft frame;
            return group > 0 && OwnFrames.TryGetValue(group, out frame) ? frame : Shaft;
        }
    }

    /// <summary>The block of one riser on one floor.</summary>
    internal sealed class MepRiserBlock
    {
        public int Spec;
        public int Floor;
        public string FloorName = "";
        public string Id = "";
        public string Code = "";
        public bool IsCircle;
        /// <summary>The insertion point (REC-UP: its base point, 100 mm diagonally off the duct's fixed corner; c-sec: the centre).</summary>
        public double X;
        public double Y;
        /// <summary>REC-UP only: degrees, scale of Y (-1 when the shaft frame is mirrored), Distance1 (along local Y), Distance2 (along local X).</summary>
        public double RotationDeg;
        public double ScaleY = 1;
        public double Distance1;
        public double Distance2;
        /// <summary>c-sec only: the uniform scale (the true outside diameter).</summary>
        public double Diameter;
        /// <summary>"DN80" or "D34": the size of the layer of a pipe.</summary>
        public string PipeSize = "";
        public PipeKind Kind;
        public string SizeText = "";
        public double LengthMm;
        public string DemandText = "";
        public string CumulativeText = "";
        /// <summary>The footprint in world coordinates (for the preview, the overlap check and the label).</summary>
        public RiserFootprint Footprint;
    }

    /// <summary>The computed result of the model: sizes, placements and warnings.</summary>
    internal sealed class MepRiserPlan
    {
        public readonly List<MepRiserSizing> Sizings = new List<MepRiserSizing>();
        /// <summary>One entry per spec, the sizing of its owner.</summary>
        public readonly List<MepRiserSizing> Risers = new List<MepRiserSizing>();
        public readonly List<MepRiserBlock> Blocks = new List<MepRiserBlock>();
        public readonly List<string> Warnings = new List<string>();
        /// <summary>One fit result per placement group.</summary>
        public readonly List<RiserFit> Fits = new List<RiserFit>();
        public readonly HashSet<string> Manual = new HashSet<string>();
        public bool AllFit = true;
        public bool CanApply { get { return Blocks.Count > 0; } }
        public string ShaftText = "";
        public MepRiserKind Kind;
        /// <summary>The template layer of each spec (duct risers).</summary>
        public readonly List<string> DuctLayers = new List<string>();
    }

    // ------------------------------------------------------------------------------------------------------------------------
    // The steps without dialogs or prompts.

    internal static class MepRiserOperation
    {
        internal const string App = "HVACAI_MEPRISER";
        private const double LpmToM3h = MepRiserTableEdit.LpmToM3h;

        internal static string SystemCodeOfPreset(DuctPreset preset)
        {
            switch (preset)
            {
                case DuctPreset.Return: return "RA";
                case DuctPreset.Emergency: return "SE";
                case DuctPreset.Process: return "EA";
                default: return "SA";
            }
        }

        internal static RiserSystem WaterSystem(PipeKind kind)
        {
            if (kind == PipeKind.Cws || kind == PipeKind.Cwr)
                return RiserSystem.CondenserWater;
            if (kind == PipeKind.Hws || kind == PipeKind.Hwr)
                return RiserSystem.HotWater;
            return RiserSystem.ChilledWater;
        }

        /// <summary>The return pipe of a supply kind, or the kind itself when it is a return or has no partner.</summary>
        internal static PipeKind ReturnOf(PipeKind kind)
        {
            switch (kind)
            {
                case PipeKind.Chws: return PipeKind.Chwr;
                case PipeKind.Cws: return PipeKind.Cwr;
                case PipeKind.Hws: return PipeKind.Hwr;
                default: return kind;
            }
        }

        internal static PipeKind SupplyOf(PipeKind kind)
        {
            switch (kind)
            {
                case PipeKind.Chwr: return PipeKind.Chws;
                case PipeKind.Cwr: return PipeKind.Cws;
                case PipeKind.Hwr: return PipeKind.Hws;
                default: return kind;
            }
        }

        // ---- ids and existing risers ----

        /// <summary>"SA-1": the code and the first number that no riser of the drawing has.</summary>
        internal static string NewId(Database db, string code, IEnumerable<string> alsoTaken)
        {
            HashSet<string> taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string id in ReadExistingIds(db))
                taken.Add(id);
            foreach (string id in alsoTaken)
                taken.Add(id);
            for (int n = 1; ; n++)
            {
                string candidate = code + "-" + n.ToString(CultureInfo.InvariantCulture);
                if (!taken.Contains(candidate))
                    return candidate;
            }
        }

        private static List<string> ReadExistingIds(Database db)
        {
            List<string> ids = new List<string>();
            using (Transaction transaction = db.TransactionManager.StartOpenCloseTransaction())
            {
                foreach (BlockReference block in RiserBlocks(db, transaction))
                {
                    IList<object> values = Vrv.VrvUnitReader.ReadValues(block, App);
                    string id = values.Count > 6 ? values[6] as string : null;
                    if (!string.IsNullOrEmpty(id) && !ids.Contains(id))
                        ids.Add(id);
                }

                transaction.Commit();
            }

            return ids;
        }

        private static IEnumerable<BlockReference> RiserBlocks(Database db, Transaction transaction)
        {
            BlockTableRecord space = (BlockTableRecord)transaction.GetObject(db.CurrentSpaceId, OpenMode.ForRead);
            foreach (ObjectId id in space)
            {
                if (id.ObjectClass.DxfName != "INSERT")
                    continue;
                BlockReference block = transaction.GetObject(id, OpenMode.ForRead, false) as BlockReference;
                if (block == null || block.IsErased)
                    continue;
                if (Vrv.VrvUnitReader.HasApp(block, App))
                    yield return block;
            }
        }

        /// <summary>The footprints of the risers already in the drawing (blocks with HVACAI_MEPRISER xdata), named "id floor".</summary>
        internal static List<RiserFootprint> ReadExisting(Database db)
        {
            List<RiserFootprint> found = new List<RiserFootprint>();
            using (Transaction transaction = db.TransactionManager.StartOpenCloseTransaction())
            {
                foreach (BlockReference block in RiserBlocks(db, transaction))
                {
                    IList<object> values = Vrv.VrvUnitReader.ReadValues(block, App);
                    string name = (values.Count > 6 ? values[6] as string : null) ?? "riser";
                    if (values.Count > 5 && values[5] is string)
                        name += " " + (string)values[5];
                    RiserFootprint footprint = FootprintOf(block);
                    if (footprint != null)
                    {
                        footprint.Name = name;
                        found.Add(footprint);
                    }
                }

                transaction.Commit();
            }

            return found;
        }

        /// <summary>The plan shape of a drawn riser block: a REC-UP from its distances and transform, a c-sec from its scale.</summary>
        internal static RiserFootprint FootprintOf(BlockReference block)
        {
            double d1 = 0;
            double d2 = 0;
            bool recUp = false;
            if (block.IsDynamicBlock)
            {
                foreach (DynamicBlockReferenceProperty property in block.DynamicBlockReferencePropertyCollection)
                {
                    if (string.Equals(property.PropertyName, "Distance1", StringComparison.OrdinalIgnoreCase))
                    {
                        d1 = Convert.ToDouble(property.Value, CultureInfo.InvariantCulture);
                        recUp = true;
                    }
                    else if (string.Equals(property.PropertyName, "Distance2", StringComparison.OrdinalIgnoreCase))
                    {
                        d2 = Convert.ToDouble(property.Value, CultureInfo.InvariantCulture);
                    }
                }
            }

            if (!recUp)
            {
                double diameter = Math.Abs(block.ScaleFactors.X);
                RiserFootprint circle = RiserFootprint.Circle("", diameter);
                circle.CenterX = block.Position.X;
                circle.CenterY = block.Position.Y;
                return diameter > 0 ? circle : null;
            }

            // The fixed corner is (-100, 100) from the base in the block's frame; the duct grows toward -X by Distance2 and -Y by Distance1.
            Matrix3d m = block.BlockTransform;
            Point3d centre = new Point3d(-100 - d2 / 2.0, 100 - d1 / 2.0, 0).TransformBy(m);
            Point3d origin = new Point3d(0, 0, 0).TransformBy(m);
            Point3d unitX = new Point3d(1, 0, 0).TransformBy(m);
            RiserFootprint rect = RiserFootprint.Rect("", d2, d1);
            rect.CenterX = centre.X;
            rect.CenterY = centre.Y;
            rect.AngleDeg = Math.Atan2(unitX.Y - origin.Y, unitX.X - origin.X) * 180.0 / Math.PI;
            return rect.Width > 0 && rect.Depth > 0 ? rect : null;
        }

        // ---- demand of a floor ----

        /// <summary>What a floor's selection says about its demand; null Demand = nothing found.</summary>
        internal sealed class DemandReading
        {
            public double? Demand;
            public bool IsLpm;
            public int Units;
            public string Source = "";
        }

        /// <summary>The objects of the current space whose insertion point lies in the window (blocks, TEXT, MTEXT), for the test mode.</summary>
        internal static List<ObjectId> IdsInWindow(Database db, double x1, double y1, double x2, double y2)
        {
            List<ObjectId> ids = new List<ObjectId>();
            double minX = Math.Min(x1, x2), maxX = Math.Max(x1, x2), minY = Math.Min(y1, y2), maxY = Math.Max(y1, y2);
            using (Transaction transaction = db.TransactionManager.StartOpenCloseTransaction())
            {
                BlockTableRecord space = (BlockTableRecord)transaction.GetObject(db.CurrentSpaceId, OpenMode.ForRead);
                foreach (ObjectId id in space)
                {
                    Entity entity = transaction.GetObject(id, OpenMode.ForRead, false) as Entity;
                    if (entity == null || entity.IsErased)
                        continue;
                    Vec2? at = PositionOf(entity);
                    if (at.HasValue && at.Value.X >= minX && at.Value.X <= maxX && at.Value.Y >= minY && at.Value.Y <= maxY)
                        ids.Add(id);
                }

                transaction.Commit();
            }

            return ids;
        }

        private static Vec2? PositionOf(Entity entity)
        {
            BlockReference block = entity as BlockReference;
            if (block != null)
                return new Vec2(block.Position.X, block.Position.Y);
            DBText text = entity as DBText;
            if (text != null)
                return new Vec2(text.Position.X, text.Position.Y);
            MText mtext = entity as MText;
            if (mtext != null)
                return new Vec2(mtext.Location.X, mtext.Location.Y);
            return null;
        }

        /// <summary>
        /// Duct: the largest HVACAI_FLOW of the selected duct blocks (the root of a network drawn by HVACDUCTLINE carries the floor's
        /// flow); without a tagged duct the sum of the airflow read at the selected terminals. Water and drain: the sum of the kW (or
        /// LPM) of the selected units and texts, read like HVACWATERSIZE; the label blocks of the equipment are not counted twice.
        /// </summary>
        internal static DemandReading ReadDemand(Database db, MepRiserKind kind, IList<ObjectId> ids, WaterSizingSettings water)
        {
            DemandReading reading = new DemandReading();
            if (ids == null || ids.Count == 0)
                return reading;

            if (kind == MepRiserKind.Duct)
            {
                List<DuctCheckSource> ducts = DuctCheckOperation.ReadDucts(db, ids);
                double best = 0;
                int tagged = 0;
                foreach (DuctCheckSource duct in ducts)
                {
                    if (duct.Input.FlowCmh.HasValue)
                    {
                        tagged++;
                        best = Math.Max(best, duct.Input.FlowCmh.Value);
                    }
                }

                if (tagged > 0)
                {
                    reading.Demand = best;
                    reading.Source = "HVACAI_FLOW (" + tagged.ToString(CultureInfo.InvariantCulture) + " ducts)";
                    return reading;
                }
            }

            List<Vec2> points = new List<Vec2>();
            List<string> contents = new List<string>();
            using (Transaction transaction = db.TransactionManager.StartOpenCloseTransaction())
            {
                foreach (ObjectId id in ids)
                {
                    Entity entity = transaction.GetObject(id, OpenMode.ForRead, false) as Entity;
                    BlockReference block = entity as BlockReference;
                    if (block != null)
                    {
                        if (string.Equals(block.Name, TerminalReader.LabelBlockName, StringComparison.OrdinalIgnoreCase)
                            || Vrv.VrvUnitReader.HasApp(block, App))
                            continue;
                        DuctInfo ductInfo;
                        if (kind == MepRiserKind.Duct && DuctBlockLibrary.TryReadDuct(transaction, block, out ductInfo))
                            continue;
                        points.Add(new Vec2(block.Position.X, block.Position.Y));
                        continue;
                    }

                    DBText text = entity as DBText;
                    MText mtext = entity as MText;
                    if (text != null)
                        contents.Add(text.TextString);
                    else if (mtext != null)
                        contents.Add(mtext.Contents);
                }

                transaction.Commit();
            }

            double sum = 0;
            int found = 0;
            if (kind == MepRiserKind.Duct)
            {
                TerminalReading[] readings = TerminalReader.ReadAirflow(db, points);
                foreach (TerminalReading r in readings)
                {
                    if (r.Cmh.HasValue)
                    {
                        sum += r.Cmh.Value;
                        found++;
                    }
                }

                foreach (string content in contents)
                {
                    double cmh;
                    if (FlowText.TryAirflow(content, out cmh))
                    {
                        sum += cmh;
                        found++;
                    }
                }

                if (found > 0)
                {
                    reading.Demand = sum;
                    reading.Source = found.ToString(CultureInfo.InvariantCulture) + " terminals";
                }

                return reading;
            }

            double kw = 0;
            double lpm = 0;
            int units = 0;
            foreach (TerminalReading r in TerminalReader.ReadWater(db, points))
                Add(r.Water, ref kw, ref lpm, ref units, ref found, true);
            foreach (string content in contents)
            {
                FlowReading text;
                if (FlowText.TryWater(content, out text))
                    Add(text, ref kw, ref lpm, ref units, ref found, false);
            }

            if (found > 0)
            {
                // Both kinds on one floor: the LPM is turned back into the kW the sizing settings would make of it.
                if (kw > 0 && lpm > 0 && water != null)
                {
                    double perKw = water.ThermalFactor * water.Diversity * WaterSizer.M3hPerKw(water);
                    kw += perKw > 0 ? lpm * LpmToM3h / perKw : 0;
                    lpm = 0;
                }

                reading.IsLpm = kw <= 0 && lpm > 0;
                reading.Demand = Math.Round(reading.IsLpm ? lpm : kw, 6);
                reading.Units = units;
                reading.Source = found.ToString(CultureInfo.InvariantCulture) + " units";
            }

            return reading;
        }

        private static void Add(FlowReading reading, ref double kw, ref double lpm, ref int units, ref int found, bool isUnit)
        {
            if (reading == null)
                return;
            if (reading.Kind == FlowReadingKind.Kw)
            {
                kw += reading.Value;
                found++;
                if (isUnit)
                    units++;
            }
            else if (!reading.IsAir)
            {
                lpm += reading.Value / LpmToM3h;
                found++;
                if (isUnit)
                    units++;
            }
        }

        /// <summary>A demand typed in the table or the test settings: airflow for a duct; kW ("15", "15 kW") or LPM ("300 LPM") otherwise.</summary>
        internal static bool TryParseDemand(MepRiserKind kind, string text, out double value, out bool isLpm)
        {
            return MepRiserTableEdit.TryParseDemand(kind, text, out value, out isLpm);
        }

        internal static string DemandText(MepRiserKind kind, MepRiserFloor floor)
        {
            if (!floor.Demand.HasValue)
                return "";
            string number = floor.Demand.Value.ToString("0.##", CultureInfo.InvariantCulture);
            if (kind == MepRiserKind.Water)
                return number + (floor.DemandIsLpm ? " LPM" : " kW");
            return number;
        }

        internal static string CumulativeText(MepRiserKind kind, MepRiserSegment segment)
        {
            string number = segment.Cumulative.ToString("0.##", CultureInfo.InvariantCulture);
            switch (kind)
            {
                case MepRiserKind.Duct: return number + " CMH";
                case MepRiserKind.Water:
                    return number + " kW / " + segment.CumulativeLpm.ToString("0.#", CultureInfo.InvariantCulture) + " LPM";
                default: return number + " kW";
            }
        }

        // ---- shaft ----

        /// <summary>
        /// The shaft frame of a closed outline: the origin is the outline vertex nearest to the picked corner, u runs along the picked
        /// direction (snapped to an edge of the outline within 20 degrees), v is turned toward the middle of the outline, and the
        /// width and depth are the extents of the outline along u and v.
        /// </summary>
        internal static RiserShaft ShaftFromOutline(IList<Vec2> ring, Vec2 cornerPick, Vec2 directionPick)
        {
            int nearest = 0;
            for (int i = 1; i < ring.Count; i++)
            {
                if (ring[i].DistanceTo(cornerPick) < ring[nearest].DistanceTo(cornerPick))
                    nearest = i;
            }

            Vec2 o = ring[nearest];
            double angle = Math.Atan2(directionPick.Y - o.Y, directionPick.X - o.X);
            double snapped = angle;
            double bestDiff = 20.0 * Math.PI / 180.0;
            foreach (int step in new[] { -1, 1 })
            {
                Vec2 neighbour = ring[(nearest + step + ring.Count) % ring.Count];
                double edge = Math.Atan2(neighbour.Y - o.Y, neighbour.X - o.X);
                double diff = Math.Abs(Math.Atan2(Math.Sin(edge - angle), Math.Cos(edge - angle)));
                if (diff < bestDiff)
                {
                    bestDiff = diff;
                    snapped = edge;
                }
            }

            double ux = Math.Cos(snapped);
            double uy = Math.Sin(snapped);
            double cx = 0, cy = 0;
            foreach (Vec2 p in ring)
            {
                cx += p.X;
                cy += p.Y;
            }

            cx /= ring.Count;
            cy /= ring.Count;
            bool flip = (cx - o.X) * -uy + (cy - o.Y) * ux < 0;
            double vx = flip ? uy : -uy;
            double vy = flip ? -ux : ux;
            double width = 0;
            double depth = 0;
            foreach (Vec2 p in ring)
            {
                width = Math.Max(width, (p.X - o.X) * ux + (p.Y - o.Y) * uy);
                depth = Math.Max(depth, (p.X - o.X) * vx + (p.Y - o.Y) * vy);
            }

            RiserShaft shaft = RiserShaft.Open(o.X, o.Y, snapped * 180.0 / Math.PI, flip);
            if (width > 1 && depth > 1)
            {
                shaft.Width = width;
                shaft.Depth = depth;
            }

            return shaft;
        }

        // ---- the computation ----

        private static DuctSizingSettings CloneDuct(DuctSizingSettings s)
        {
            return new DuctSizingSettings
            {
                Preset = s.Preset,
                UseFriction = s.UseFriction,
                FrictionPaPerM = s.FrictionPaPerM,
                MaxVelocityMain = s.MaxVelocityMain,
                MaxVelocityBranch = s.MaxVelocityBranch,
                MaxVelocityEnd = s.MaxVelocityEnd,
                MinSize = s.MinSize,
                SizeStep = s.SizeStep,
                MaxHeight = s.MaxHeight,
                MaxWidth = s.MaxWidth,
                AspectWarn = s.AspectWarn,
                KeepHeight = s.KeepHeight,
                KeepHeightAreaSlack = s.KeepHeightAreaSlack,
                MainShare = s.MainShare,
                Round = false,   // the riser block REC-UP is rectangular
                FlowUnitToM3s = s.FlowUnitToM3s,
                Fluid = s.Fluid
            };
        }

        /// <summary>Sizes, layout, blocks, fit and overlap warnings of the model. Never throws for a user input problem: it warns.</summary>
        internal static MepRiserPlan Compute(MepRiserInput input, IList<RiserFootprint> existing)
        {
            MepRiserPlan plan = new MepRiserPlan { Kind = input.Kind };
            plan.DuctLayers.AddRange(input.Specs.Select(s => s.DuctLayer));
            List<MepRiserFloor> floors = input.Floors.Select(f => f.Core).ToList();
            if (floors.Count == 0 || input.Specs.Count == 0)
            {
                plan.Warnings.Add("Chưa có tầng hoặc hệ thống nào.");
                return plan;
            }

            // Sizing, one per owner.
            MepRiserSizing[] sizingOf = new MepRiserSizing[input.Specs.Count];
            foreach (int owner in input.Owners())
            {
                MepRiserSpec spec = input.Specs[owner];
                MepRiserSizing sizing;
                if (input.Kind == MepRiserKind.Duct)
                {
                    DuctSizingSettings settings = CloneDuct(spec.DuctSettings);
                    int sharing = input.Specs.Count(s => s.Group == spec.Group);
                    MepRiserLayout.ApplyDuctCap(settings, input.FrameOf(spec.Group), Math.Max(1, sharing));
                    sizing = MepRiserSizer.SizeDuct(floors, settings);
                }
                else if (input.Kind == MepRiserKind.Water)
                {
                    sizing = MepRiserSizer.SizeWater(floors, input.Water);
                }
                else
                {
                    sizing = MepRiserSizer.SizeDrain(floors, input.Slope, input.DrainFactor);
                }

                ApplyOverrides(input, plan, owner, sizing);
                sizingOf[owner] = sizing;
                plan.Sizings.Add(sizing);
                foreach (string warning in sizing.Warnings)
                    plan.Warnings.Add(spec.Code + ": " + warning);
            }

            for (int i = 0; i < input.Specs.Count; i++)
                plan.Risers.Add(sizingOf[input.Specs[i].SizingOwner]);

            // Layout per placement group.
            RiserFit[] fitOf = new RiserFit[input.Specs.Count];
            foreach (int group in input.Specs.Select(s => s.Group).Distinct().OrderBy(g => g))
            {
                List<int> members = new List<int>();
                for (int i = 0; i < input.Specs.Count; i++)
                {
                    if (input.Specs[i].Group == group)
                        members.Add(i);
                }

                RiserFootprint[] items = members
                    .Select(i => plan.Risers[i].LargestFootprint(input.Specs[i].Id)).ToArray();
                RiserFit fit = MepRiserLayout.Place(input.Specs[members[0]].System, items, input.FrameOf(group), null, null);
                plan.Fits.Add(fit);
                plan.ShaftText += (plan.ShaftText.Length > 0 ? " | " : "") + fit.Reason;
                if (!fit.Fits)
                {
                    plan.AllFit = false;
                    plan.Warnings.Add(fit.Reason);
                }

                for (int m = 0; m < members.Count; m++)
                    fitOf[members[m]] = fit;
            }

            // Blocks: every riser on every floor.
            List<RiserFootprint> placed = new List<RiserFootprint>();
            for (int i = 0; i < input.Specs.Count; i++)
            {
                MepRiserSpec spec = input.Specs[i];
                MepRiserSizing sizing = plan.Risers[i];
                RiserFit fit = fitOf[i];
                RiserPlacement placement = fit.Placements[PlacementIndex(input, i)];
                RiserShaft frame = input.FrameOf(spec.Group);
                for (int k = 0; k < input.Floors.Count; k++)
                {
                    MepRiserSegment segment = sizing.Segments[k];
                    double dx = input.Floors[k].Reference.X - input.Floors[0].Reference.X;
                    double dy = input.Floors[k].Reference.Y - input.Floors[0].Reference.Y;
                    MepRiserBlock block = new MepRiserBlock
                    {
                        Spec = i,
                        Floor = k,
                        FloorName = segment.FloorName,
                        Id = spec.Id,
                        Code = spec.Code,
                        Kind = spec.Kind,
                        SizeText = segment.SizeText,
                        LengthMm = segment.LengthMm,
                        DemandText = DemandText(input.Kind, input.Floors[k].Core),
                        CumulativeText = CumulativeText(input.Kind, segment),
                        IsCircle = segment.IsCircle
                    };
                    if (segment.IsCircle)
                    {
                        block.X = placement.Footprint.CenterX + dx;
                        block.Y = placement.Footprint.CenterY + dy;
                        block.Diameter = segment.Diameter;
                        block.PipeSize = input.Kind == MepRiserKind.Drain ? "DN" + segment.DrainSize.ToString(CultureInfo.InvariantCulture)
                            : segment.SizeText;
                        RiserFootprint circle = RiserFootprint.Circle(spec.Id + " " + segment.FloorName, segment.Diameter);
                        circle.CenterX = block.X;
                        circle.CenterY = block.Y;
                        block.Footprint = circle;
                    }
                    else
                    {
                        double du = placement.Swapped ? segment.Depth : segment.Width;
                        double dv = placement.Swapped ? segment.Width : segment.Depth;
                        block.Distance2 = du;
                        block.Distance1 = dv;
                        block.RotationDeg = frame.AngleDeg + 180.0;
                        block.ScaleY = frame.FlipV ? -1 : 1;
                        block.X = placement.BaseX + dx;
                        block.Y = placement.BaseY + dy;
                        double minU = placement.BaseU + RiserGaps.DuctCornerOffset;
                        double minV = placement.BaseV - RiserGaps.DuctCornerOffset;
                        double cx, cy;
                        frame.ToWorld(minU + du / 2.0, minV + dv / 2.0, out cx, out cy);
                        RiserFootprint rect = RiserFootprint.Rect(spec.Id + " " + segment.FloorName, du, dv);
                        rect.CenterX = cx + dx;
                        rect.CenterY = cy + dy;
                        rect.AngleDeg = frame.AngleDeg;
                        block.Footprint = rect;
                    }

                    plan.Blocks.Add(block);
                    placed.Add(block.Footprint);
                }
            }

            // Two of the new risers on one floor must not share area; the drawn ones are checked too.
            for (int a = 0; a < placed.Count; a++)
            {
                for (int b = a + 1; b < placed.Count; b++)
                {
                    if (RiserOverlap.Intersects(placed[a], placed[b]))
                        plan.Warnings.Add("Ống đứng \"" + placed[a].Name + "\" chồng lên \"" + placed[b].Name + "\".");
                }
            }

            if (existing != null)
                plan.Warnings.AddRange(RiserOverlap.Check(placed, existing));
            return plan;
        }

        /// <summary>The index of a spec's placement in the fit of its group (the members in spec order).</summary>
        private static int PlacementIndex(MepRiserInput input, int spec)
        {
            int index = 0;
            for (int i = 0; i < spec; i++)
            {
                if (input.Specs[i].Group == input.Specs[spec].Group)
                    index++;
            }

            return index;
        }

        private static void ApplyOverrides(MepRiserInput input, MepRiserPlan plan, int owner, MepRiserSizing sizing)
        {
            for (int k = 0; k < sizing.Segments.Count; k++)
            {
                string text;
                if (!input.SizeOverrides.TryGetValue(MepRiserInput.OverrideKey(owner, k), out text) || string.IsNullOrWhiteSpace(text))
                    continue;
                MepRiserSegment segment = sizing.Segments[k];
                bool ok = false;
                if (input.Kind == MepRiserKind.Duct)
                {
                    DuctSize size;
                    if (DuctSize.TryParseAny(text, false, out size) && !size.IsRound && size.IsValid)
                    {
                        segment.Width = size.Width;
                        segment.Depth = size.Height;
                        segment.SizeText = size.Label;
                        ok = true;
                    }
                }
                else if (input.Kind == MepRiserKind.Water)
                {
                    int dn;
                    string digits = new string(text.Where(char.IsDigit).ToArray());
                    WaterPipeSize pipe = int.TryParse(digits, NumberStyles.Integer, CultureInfo.InvariantCulture, out dn) ? WaterPipeTable.Find(dn) : null;
                    if (pipe != null)
                    {
                        if (segment.Water != null)
                            segment.Water.Dn = dn;
                        segment.Diameter = pipe.OuterMm;
                        segment.Width = pipe.OuterMm;
                        segment.Depth = pipe.OuterMm;
                        segment.SizeText = "DN" + dn.ToString(CultureInfo.InvariantCulture);
                        ok = true;
                    }
                }
                else
                {
                    int size;
                    if (DrainSizing.TryParseSize(text, out size))
                    {
                        segment.DrainSize = size;
                        segment.Diameter = size;
                        segment.Width = size;
                        segment.Depth = size;
                        segment.SizeText = DrainSizing.SizeText(size);
                        ok = true;
                    }
                }

                if (ok)
                {
                    plan.Manual.Add(MepRiserInput.OverrideKey(owner, k));
                    sizing.Warnings.Add("Tầng " + segment.FloorName + ": cỡ " + segment.SizeText + " do người dùng nhập, không tính lại.");
                }
                else
                {
                    sizing.Warnings.Add("Tầng " + segment.FloorName + ": không hiểu cỡ \"" + text + "\", dùng cỡ tính.");
                }
            }
        }

        // ---- preview ----

        internal static void Preview(PipeTransients preview, MepRiserPlan plan, double textHeight)
        {
            foreach (MepRiserBlock block in plan.Blocks)
            {
                RiserFootprint f = block.Footprint;
                if (f.IsCircle)
                {
                    preview.AddCircle(new Vec2(f.CenterX, f.CenterY), f.Diameter / 2.0, 0, 3);
                }
                else
                {
                    double t = f.AngleDeg * Math.PI / 180.0;
                    double ux = Math.Cos(t), uy = Math.Sin(t);
                    double hw = f.Width / 2.0, hd = f.Depth / 2.0;
                    List<Vec2> corners = new List<Vec2>();
                    foreach (double[] s in new[] { new[] { -1.0, -1.0 }, new[] { 1.0, -1.0 }, new[] { 1.0, 1.0 }, new[] { -1.0, 1.0 }, new[] { -1.0, -1.0 } })
                        corners.Add(new Vec2(f.CenterX + s[0] * hw * ux - s[1] * hd * uy, f.CenterY + s[0] * hw * uy + s[1] * hd * ux));
                    preview.AddPolyline(corners, 0, 3, 0);
                }

                preview.AddText(new Vec2(f.CenterX + Math.Max(f.Width, f.Depth) / 2.0 + textHeight, f.CenterY - textHeight / 2.0),
                    block.Id + " " + block.SizeText, textHeight, 3, 0);
            }
        }
    }

    // ------------------------------------------------------------------------------------------------------------------------
    // The test-mode input (HVACAI_TEST=1): HVACAI_TEST_SETTINGS\HVACMEPRISER.settings, so a scripted test needs no pick:
    //   kind=duct|water|drain      pair=1|0 (default 1)
    //   floor=name|refx|refy|height|demand|units|x1,y1,x2,y2    (one line per floor, farthest first; empty fields = unknown;
    //                                    a window reads the demand from the blocks and texts whose insertion point is in it)
    //   shaft=cornerx,cornery,angle,flip(0|1)[,width,depth]      (width and depth together = a shaft outline of that size)
    //   second=x,y     schedule=x,y
    // The dialogs (HVACDUCTSIZE.settings, HVACWATERSIZE.settings, HVACDRAIN.settings) are answered by test mode as usual.

    internal sealed class MepRiserTestInput
    {
        internal sealed class Floor
        {
            public string Name = "";
            public Vec2 Reference;
            public double? Height;
            public string Demand = "";
            public int Units;
            public double[] Window;
        }

        public MepRiserKind? Kind;
        public bool Pair = true;
        public readonly List<Floor> Floors = new List<Floor>();
        public double[] Shaft;
        public Vec2? Second;
        public Vec2? Schedule;

        internal static MepRiserTestInput Load()
        {
            return TestMode.LoadSettings("HVACMEPRISER.settings", Parse, new MepRiserTestInput());
        }

        private static double[] Numbers(string text)
        {
            List<double> values = new List<double>();
            foreach (string part in (text ?? "").Split(','))
            {
                double number;
                if (double.TryParse(part.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out number))
                    values.Add(number);
            }

            return values.ToArray();
        }

        internal static MepRiserTestInput Parse(string text)
        {
            MepRiserTestInput input = new MepRiserTestInput();
            foreach (string raw in (text ?? "").Split('\n'))
            {
                string line = raw.TrimEnd('\r');
                int equals = line.IndexOf('=');
                if (equals <= 0)
                    continue;
                string key = line.Substring(0, equals).Trim();
                string value = line.Substring(equals + 1).Trim();
                switch (key)
                {
                    case "kind":
                        MepRiserKind kind;
                        if (Enum.TryParse(value, true, out kind))
                            input.Kind = kind;
                        break;
                    case "pair":
                        input.Pair = value != "0";
                        break;
                    case "floor":
                        string[] f = value.Split('|');
                        Floor floor = new Floor { Name = f[0].Trim() };
                        double rx = 0, ry = 0, height;
                        if (f.Length > 2)
                        {
                            double.TryParse(f[1], NumberStyles.Float, CultureInfo.InvariantCulture, out rx);
                            double.TryParse(f[2], NumberStyles.Float, CultureInfo.InvariantCulture, out ry);
                        }

                        floor.Reference = new Vec2(rx, ry);
                        if (f.Length > 3 && double.TryParse(f[3], NumberStyles.Float, CultureInfo.InvariantCulture, out height) && height > 0)
                            floor.Height = height;
                        if (f.Length > 4)
                            floor.Demand = f[4].Trim();
                        int units;
                        if (f.Length > 5 && int.TryParse(f[5], NumberStyles.Integer, CultureInfo.InvariantCulture, out units))
                            floor.Units = units;
                        if (f.Length > 6)
                        {
                            double[] w = Numbers(f[6]);
                            if (w.Length == 4)
                                floor.Window = w;
                        }

                        input.Floors.Add(floor);
                        break;
                    case "shaft":
                        double[] shaft = Numbers(value);
                        if (shaft.Length >= 4)
                            input.Shaft = shaft;
                        break;
                    case "second":
                        double[] second = Numbers(value);
                        if (second.Length >= 2)
                            input.Second = new Vec2(second[0], second[1]);
                        break;
                    case "schedule":
                        double[] schedule = Numbers(value);
                        if (schedule.Length >= 2)
                            input.Schedule = new Vec2(schedule[0], schedule[1]);
                        break;
                }
            }

            return input;
        }
    }

    // ------------------------------------------------------------------------------------------------------------------------
    // The prompts of the command (every one is skipped when the test input answers it).

    internal static class MepRiserPrompts
    {
        internal static bool AskKind(Editor editor, out MepRiserKind kind)
        {
            kind = MepRiserKind.Duct;
            PromptKeywordOptions options = new PromptKeywordOptions("\nRiser of [Duct/Water/Drain] <Duct>: ");
            options.Keywords.Add("Duct");
            options.Keywords.Add("Water");
            options.Keywords.Add("Drain");
            options.Keywords.Default = "Duct";
            options.AllowNone = true;
            PromptResult result = editor.GetKeywords(options);
            if (result.Status == PromptStatus.None)
                return true;
            if (result.Status != PromptStatus.OK)
                return false;
            kind = result.StringResult == "Water" ? MepRiserKind.Water
                : result.StringResult == "Drain" ? MepRiserKind.Drain : MepRiserKind.Duct;
            return true;
        }

        private static bool AskPair(Editor editor, string caption, out bool pair)
        {
            pair = true;
            PromptKeywordOptions options = new PromptKeywordOptions("\n" + caption + " [Pair/Single] <Pair>: ");
            options.Keywords.Add("Pair");
            options.Keywords.Add("Single");
            options.Keywords.Default = "Pair";
            options.AllowNone = true;
            PromptResult result = editor.GetKeywords(options);
            if (result.Status == PromptStatus.None)
                return true;
            if (result.Status != PromptStatus.OK)
                return false;
            pair = result.StringResult != "Single";
            return true;
        }

        /// <summary>The system(s) of the run: the settings dialogs of A2 (duct) and B2 (water), the stored HVACDRAIN values (drain).</summary>
        internal static bool BuildSystems(Editor editor, Database db, MepRiserInput input, MepRiserTestInput test, Action<string> log,
            MepRiserAi ai = null)
        {
            bool pair = true;
            if (input.Kind != MepRiserKind.Drain)
            {
                if (ai != null)
                    pair = ai.Pair;
                else if (test != null)
                    pair = test.Pair;
                else if (!AskPair(editor, input.Kind == MepRiserKind.Duct ? "Supply + return duct risers or one riser?" : "Supply + return pipes or one pipe?", out pair))
                    return false;
            }

            List<string> taken = new List<string>();
            if (input.Kind == MepRiserKind.Duct)
            {
                DuctSizingOptions last = DuctSizingStore.Load();
                DuctPreset[] presets = pair ? new[] { DuctPreset.Supply, DuctPreset.Return } : new[] { ai != null && ai.Preset.HasValue ? ai.Preset.Value : last.Preset };
                foreach (DuctPreset preset in presets)
                {
                    string note = pair
                        ? "Riser of the " + (preset == DuctPreset.Supply ? "supply (SA)" : "return (RA)") + " duct."
                        : "Choose the system preset of the riser.";
                    DuctSizingChoice choice;
                    if (ai != null)
                    {
                        // The AI bridge: the remembered settings of the preset, no dialog (the table has its own Settings button).
                        last.Preset = preset;
                        choice = new DuctSizingChoice { Settings = last.ToSettings(preset), Options = last };
                    }
                    else
                    {
                        using (DuctSizingSettingsForm form = new DuctSizingSettingsForm(last, preset, note))
                        {
                            if (DialogHost.ShowModal(form) != System.Windows.Forms.DialogResult.OK)
                                return false;
                            choice = form.Choice;
                        }
                    }

                    DuctPreset used = choice.Settings.Preset;
                    string code = MepRiserOperation.SystemCodeOfPreset(used);
                    string layer = DuctLinePlanner.LayerForSystem(code);
                    int at = input.Specs.Count;
                    MepRiserSpec spec = new MepRiserSpec
                    {
                        Code = code,
                        System = RiserSystem.Duct,
                        Preset = used,
                        DuctSettings = choice.Settings,
                        DuctLayer = layer,
                        SizingOwner = at,
                        Group = 0
                    };
                    spec.Id = MepRiserOperation.NewId(db, code, taken);
                    taken.Add(spec.Id);
                    input.Specs.Add(spec);
                }

                return true;
            }

            if (input.Kind == MepRiserKind.Water)
            {
                WaterSizeOptions last = WaterSizeStore.Load();
                WaterSizeOptions options;
                if (ai != null && ai.Water != null)
                {
                    options = ai.Water;
                }
                else
                {
                    using (WaterSizeSettingsForm form = new WaterSizeSettingsForm(last))
                    {
                        if (DialogHost.ShowModal(form) != System.Windows.Forms.DialogResult.OK)
                            return false;
                        options = form.Options;
                    }
                }

                input.Water = options.ToSettings();
                PipeKind[] kinds = pair
                    ? new[] { MepRiserOperation.SupplyOf(options.Kind), MepRiserOperation.ReturnOf(options.Kind) }
                    : new[] { options.Kind };
                for (int i = 0; i < kinds.Length; i++)
                {
                    string code = PipeCatalog.Label(kinds[i]).ToUpperInvariant();
                    MepRiserSpec spec = new MepRiserSpec
                    {
                        Code = code,
                        System = MepRiserOperation.WaterSystem(kinds[i]),
                        Kind = kinds[i],
                        SizingOwner = 0,
                        Group = 0
                    };
                    spec.Id = MepRiserOperation.NewId(db, code, taken);
                    taken.Add(spec.Id);
                    input.Specs.Add(spec);
                }

                return true;
            }

            DrainSettings drain = DrainSettingsStore.Load();
            input.Slope = drain.Slope;
            input.DrainFactor = drain.CondensateFactor;
            MepRiserSpec drainSpec = new MepRiserSpec { Code = "DRAIN", System = RiserSystem.Drain, Kind = PipeKind.Condensate, SizingOwner = 0 };
            drainSpec.Id = MepRiserOperation.NewId(db, "DRAIN", taken);
            input.Specs.Add(drainSpec);
            return true;
        }

        // The floor the AI named at this position (null: none), and what it says over a floor read from the test input or the prompts.
        private static MepRiserAiFloor AiFloor(MepRiserAi ai, int order)
        {
            return ai != null && order < ai.Floors.Count ? ai.Floors[order] : null;
        }

        private static void ApplyAiFloor(MepRiserInput input, MepRiserFloorInput floor, MepRiserAiFloor named)
        {
            if (named == null)
                return;
            if (!string.IsNullOrWhiteSpace(named.Name))
                floor.Core.Name = named.Name.Trim();
            if (named.HeightMm.HasValue)
                floor.Core.HeightMm = named.HeightMm.Value;
            double demand;
            bool lpm;
            if (MepRiserOperation.TryParseDemand(input.Kind, named.Demand, out demand, out lpm))
            {
                floor.Core.Demand = demand;
                floor.Core.DemandIsLpm = lpm;
                floor.Source = "typed (AI)";
            }
        }

        internal static bool AskFloors(Editor editor, Database db, MepRiserInput input, MepRiserTestInput test, double defaultHeight, Action<string> log,
            MepRiserAi ai = null)
        {
            if (test != null)
            {
                foreach (MepRiserTestInput.Floor t in test.Floors)
                {
                    MepRiserFloorInput floor = new MepRiserFloorInput { Reference = t.Reference };
                    floor.Core.Name = string.IsNullOrEmpty(t.Name) ? "Floor " + (input.Floors.Count + 1).ToString(CultureInfo.InvariantCulture) : t.Name;
                    floor.Core.HeightMm = t.Height ?? defaultHeight;
                    double demand;
                    bool lpm;
                    if (MepRiserOperation.TryParseDemand(input.Kind, t.Demand, out demand, out lpm))
                    {
                        floor.Core.Demand = demand;
                        floor.Core.DemandIsLpm = lpm;
                        floor.Core.Units = t.Units;
                        floor.Source = "typed";
                    }
                    else if (t.Window != null)
                    {
                        List<ObjectId> ids = MepRiserOperation.IdsInWindow(db, t.Window[0], t.Window[1], t.Window[2], t.Window[3]);
                        ApplyReading(floor, MepRiserOperation.ReadDemand(db, input.Kind, ids, input.Water));
                    }

                    ApplyAiFloor(input, floor, AiFloor(ai, input.Floors.Count));
                    input.Floors.Add(floor);
                }

                return input.Floors.Count > 0;
            }

            log("\nHVACMEPRISER: go from the floor FARTHEST from the source to the nearest one; the riser of a floor carries the demand of that floor and of every floor before it. Press Enter at the reference point prompt to finish.");
            while (true)
            {
                int order = input.Floors.Count;
                if (ai != null && ai.Floors.Count > 0 && order >= ai.Floors.Count)
                    break;   // the AI named every floor: the user does not have to press Enter
                PromptPointOptions pointOptions = new PromptPointOptions(
                    "\nReference point of floor " + (order + 1).ToString(CultureInfo.InvariantCulture) + " (the same feature on every floor; Enter to finish): ")
                {
                    AllowNone = true
                };
                PromptPointResult picked = editor.GetPoint(pointOptions);
                if (picked.Status == PromptStatus.None)
                    break;
                if (picked.Status != PromptStatus.OK)
                    return false;
                Point3d wcs = picked.Value.TransformBy(editor.CurrentUserCoordinateSystem);

                string defaultName = "Floor " + (order + 1).ToString(CultureInfo.InvariantCulture);
                MepRiserAiFloor named = AiFloor(ai, order);
                MepRiserFloorInput floor = new MepRiserFloorInput { Reference = new Vec2(wcs.X, wcs.Y) };
                floor.Core.Name = defaultName;
                floor.Core.HeightMm = defaultHeight;
                if (named != null && !string.IsNullOrWhiteSpace(named.Name))
                {
                    floor.Core.Name = named.Name.Trim();
                }
                else
                {
                    PromptStringOptions nameOptions = new PromptStringOptions("\nFloor name <" + defaultName + ">: ")
                    {
                        AllowSpaces = true,
                        DefaultValue = defaultName,
                        UseDefaultValue = true
                    };
                    PromptResult nameResult = editor.GetString(nameOptions);
                    if (nameResult.Status != PromptStatus.OK)
                        return false;
                    floor.Core.Name = string.IsNullOrWhiteSpace(nameResult.StringResult) ? defaultName : nameResult.StringResult.Trim();
                }

                double typed;
                bool typedLpm;
                bool aiDemand = named != null && MepRiserOperation.TryParseDemand(input.Kind, named.Demand, out typed, out typedLpm);
                if (!aiDemand)
                {
                    PromptSelectionOptions selectOptions = new PromptSelectionOptions
                    {
                        MessageForAdding = input.Kind == MepRiserKind.Duct
                            ? "\nSelect the floor's ducts and terminals for its airflow (Enter = type it in the table): "
                            : "\nSelect the floor's units and load texts for its demand (Enter = type it in the table): "
                    };
                    PromptSelectionResult selected = editor.GetSelection(selectOptions);
                    if (selected.Status == PromptStatus.OK && selected.Value != null)
                        ApplyReading(floor, MepRiserOperation.ReadDemand(db, input.Kind, selected.Value.GetObjectIds(), input.Water));
                    else if (selected.Status != PromptStatus.None && selected.Status != PromptStatus.Error)
                        return false;
                }

                ApplyAiFloor(input, floor, named);

                log("\n" + floor.Core.Name + ": " + (floor.Core.Demand.HasValue
                    ? MepRiserOperation.DemandText(input.Kind, floor.Core) + " (" + floor.Source + ")"
                    : "no demand read, type it in the table") + ".");
                input.Floors.Add(floor);
            }

            if (input.Floors.Count == 0)
            {
                log("\nNo floor was entered.");
                return false;
            }

            return true;
        }

        private static void ApplyReading(MepRiserFloorInput floor, MepRiserOperation.DemandReading reading)
        {
            if (!reading.Demand.HasValue)
                return;
            floor.Core.Demand = reading.Demand;
            floor.Core.DemandIsLpm = reading.IsLpm;
            floor.Core.Units = reading.Units;
            floor.Source = reading.Source;
        }

        /// <summary>The shaft of the first floor: an optional closed outline, the inner corner and a direction.</summary>
        internal static bool AskShaft(Editor editor, Database db, MepRiserInput input, MepRiserTestInput test, Action<string> log)
        {
            if (test != null)
            {
                double[] s = test.Shaft ?? new double[] { input.Floors[0].Reference.X, input.Floors[0].Reference.Y, 0, 0 };
                input.Shaft = RiserShaft.Open(s[0], s[1], s[2], s.Length > 3 && s[3] != 0);
                if (s.Length >= 6 && s[4] > 0 && s[5] > 0)
                {
                    input.Shaft.Width = s[4];
                    input.Shaft.Depth = s[5];
                }

                return true;
            }

            List<Vec2> ring = null;
            PromptEntityOptions outlineOptions = new PromptEntityOptions("\nSelect the closed shaft outline on the first floor (Enter = no outline, no size limit): ")
            {
                AllowNone = true
            };
            outlineOptions.SetRejectMessage("\nSelect a polyline.");
            outlineOptions.AddAllowedClass(typeof(Autodesk.AutoCAD.DatabaseServices.Polyline), true);
            PromptEntityResult outline = editor.GetEntity(outlineOptions);
            if (outline.Status == PromptStatus.OK)
            {
                ring = ReadRing(db, outline.ObjectId);
                if (ring == null)
                    log("\nThat polyline is not closed with at least three corners: no outline is used.");
            }
            else if (outline.Status != PromptStatus.None)
            {
                return false;
            }

            PromptPointResult corner = editor.GetPoint(new PromptPointOptions(
                "\nPick the inner corner of the shaft, where the first riser stands against the walls: "));
            if (corner.Status != PromptStatus.OK)
                return false;
            Point3d cornerWcs = corner.Value.TransformBy(editor.CurrentUserCoordinateSystem);

            bool flip = false;
            Point3d directionWcs;
            while (true)
            {
                PromptPointOptions directionOptions = new PromptPointOptions(
                    "\nPick a point in the direction of the first wall (REC-UP direction)"
                    + (ring == null ? " [Flip side] (the risers grow to the " + (flip ? "right" : "left") + "): " : ": "))
                {
                    UseBasePoint = true,
                    BasePoint = corner.Value
                };
                if (ring == null)
                    directionOptions.Keywords.Add("Flip");
                PromptPointResult direction = editor.GetPoint(directionOptions);
                if (direction.Status == PromptStatus.Keyword)
                {
                    flip = !flip;
                    continue;
                }

                if (direction.Status != PromptStatus.OK)
                    return false;
                directionWcs = direction.Value.TransformBy(editor.CurrentUserCoordinateSystem);
                break;
            }

            if (ring != null)
            {
                input.Shaft = MepRiserOperation.ShaftFromOutline(ring, new Vec2(cornerWcs.X, cornerWcs.Y), new Vec2(directionWcs.X, directionWcs.Y));
                log(string.Format(CultureInfo.InvariantCulture, "\nShaft {0:0.#} x {1:0.#} mm.", input.Shaft.Width, input.Shaft.Depth));
            }
            else
            {
                double angle = Math.Atan2(directionWcs.Y - cornerWcs.Y, directionWcs.X - cornerWcs.X) * 180.0 / Math.PI;
                input.Shaft = RiserShaft.Open(cornerWcs.X, cornerWcs.Y, angle, flip);
            }

            return true;
        }

        private static List<Vec2> ReadRing(Database db, ObjectId id)
        {
            using (Transaction transaction = db.TransactionManager.StartOpenCloseTransaction())
            {
                Autodesk.AutoCAD.DatabaseServices.Polyline polyline =
                    transaction.GetObject(id, OpenMode.ForRead) as Autodesk.AutoCAD.DatabaseServices.Polyline;
                if (polyline == null || polyline.NumberOfVertices < 3 || !polyline.Closed)
                    return null;
                List<Vec2> ring = new List<Vec2>();
                for (int i = 0; i < polyline.NumberOfVertices; i++)
                {
                    Point2d p = polyline.GetPoint2dAt(i);
                    ring.Add(new Vec2(p.X, p.Y));
                }

                transaction.Commit();
                return ring;
            }
        }

        /// <summary>A pair that did not fit the shaft: the user picks the corner where the second riser stands (same direction).</summary>
        internal static bool AskSecondPosition(Editor editor, MepRiserInput input, MepRiserTestInput test, out Vec2 corner)
        {
            corner = new Vec2(0, 0);
            if (test != null)
            {
                if (!test.Second.HasValue)
                    return false;
                corner = test.Second.Value;
                return true;
            }

            PromptPointOptions options = new PromptPointOptions(
                "\nThe pair does not fit the shaft. Pick the corner where the second riser (" + input.Specs[1].Id + ") stands, Enter to keep both in the shaft: ")
            {
                AllowNone = true
            };
            PromptPointResult result = editor.GetPoint(options);
            if (result.Status != PromptStatus.OK)
                return false;
            Point3d wcs = result.Value.TransformBy(editor.CurrentUserCoordinateSystem);
            corner = new Vec2(wcs.X, wcs.Y);
            return true;
        }
    }

    // ------------------------------------------------------------------------------------------------------------------------
    // The editable table: floors on the rows (heights, demands, sizes per riser), the fit and the warnings below. Every edit
    // changes the model and the plan is computed again by MepRiserOperation.Compute; the form holds no sizing rules.

    internal sealed class MepRiserForm : System.Windows.Forms.Form
    {
        private const int FixedColumns = 6;
        private const string ManualMark = "✎";

        private readonly MepRiserInput input;
        private readonly Func<MepRiserPlan> recompute;
        private readonly List<int> owners;
        // Shift / Ctrl select cells of one column (also across rows); typing sets them all (docs/SIZING_TABLE_EDIT_PLAN.md).
        private readonly HvacAiCadAddin.Review.MultiEditGrid grid = new HvacAiCadAddin.Review.MultiEditGrid
        {
            Dock = System.Windows.Forms.DockStyle.Fill,
            AllowUserToAddRows = false,
            AllowUserToDeleteRows = false,
            AllowUserToResizeRows = false,
            RowHeadersVisible = false,
            SelectionMode = System.Windows.Forms.DataGridViewSelectionMode.CellSelect,
            MultiSelect = true,
            BackgroundColor = System.Drawing.SystemColors.Window,
            AutoSizeRowsMode = System.Windows.Forms.DataGridViewAutoSizeRowsMode.None,
            KeepSelectionOnEnter = true
        };
        private readonly System.Windows.Forms.Label header = new System.Windows.Forms.Label
        {
            AutoSize = true,
            Margin = new System.Windows.Forms.Padding(3, 3, 3, 6)
        };
        private readonly System.Windows.Forms.TextBox warningBox = new System.Windows.Forms.TextBox
        {
            Multiline = true,
            ReadOnly = true,
            ScrollBars = System.Windows.Forms.ScrollBars.Vertical,
            Dock = System.Windows.Forms.DockStyle.Fill,
            BackColor = System.Drawing.SystemColors.Window
        };
        private readonly System.Windows.Forms.Button applyButton = new System.Windows.Forms.Button { Text = "Apply", Width = 90 };
        private readonly System.Windows.Forms.Label statusLabel = new System.Windows.Forms.Label
        {
            AutoSize = true,
            Margin = new System.Windows.Forms.Padding(3, 9, 12, 3)
        };
        private bool busy;
        /// <summary>Set when the user's text is committed to a cell (not after Esc or an unchanged cell): only then does an edit apply.</summary>
        private bool committed;

        internal MepRiserPlan Plan { get; private set; }

        internal MepRiserForm(MepRiserInput input, Func<MepRiserPlan> recompute)
        {
            this.input = input;
            this.recompute = recompute;
            owners = input.Owners().ToList();

            Text = "HVACMEPRISER: riser sizes by floor";
            AutoScaleDimensions = new System.Drawing.SizeF(96F, 96F);
            AutoScaleMode = System.Windows.Forms.AutoScaleMode.Dpi;
            ClientSize = new System.Drawing.Size(1100, 600);
            MinimumSize = new System.Drawing.Size(860, 440);
            FormBorderStyle = System.Windows.Forms.FormBorderStyle.Sizable;
            MaximizeBox = true;
            MinimizeBox = false;
            ShowInTaskbar = false;
            StartPosition = System.Windows.Forms.FormStartPosition.CenterParent;

            System.Windows.Forms.TableLayoutPanel root = new System.Windows.Forms.TableLayoutPanel
            {
                Dock = System.Windows.Forms.DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 4,
                Padding = new System.Windows.Forms.Padding(10)
            };
            root.RowStyles.Add(new System.Windows.Forms.RowStyle(System.Windows.Forms.SizeType.AutoSize));
            root.RowStyles.Add(new System.Windows.Forms.RowStyle(System.Windows.Forms.SizeType.Percent, 100));
            root.RowStyles.Add(new System.Windows.Forms.RowStyle(System.Windows.Forms.SizeType.Absolute, 130));
            root.RowStyles.Add(new System.Windows.Forms.RowStyle(System.Windows.Forms.SizeType.AutoSize));
            root.Controls.Add(header, 0, 0);
            BuildGrid();
            root.Controls.Add(grid, 0, 1);
            System.Windows.Forms.GroupBox warnings = new System.Windows.Forms.GroupBox { Text = "Warnings", Dock = System.Windows.Forms.DockStyle.Fill };
            warnings.Controls.Add(warningBox);
            root.Controls.Add(warnings, 0, 2);
            root.Controls.Add(BuildButtons(), 0, 3);
            Controls.Add(root);

            grid.CellEndEdit += OnCellEdited;
            grid.BeforeMouseDown = grid.KeepSelectionClick;
            grid.CellBeginEdit += (s, e) => committed = false;
            grid.CellValueChanged += (s, e) =>
            {
                if (!busy)
                    committed = true;
            };
            Shown += (s, e) =>
            {
                grid.ClearSelection();
                Recalculate();
            };
        }

        private static System.Windows.Forms.DataGridViewTextBoxColumn Column(string title, int width, bool readOnly)
        {
            return new System.Windows.Forms.DataGridViewTextBoxColumn
            {
                HeaderText = title,
                Width = width,
                ReadOnly = readOnly,
                SortMode = System.Windows.Forms.DataGridViewColumnSortMode.NotSortable
            };
        }

        private string DemandHeader()
        {
            switch (input.Kind)
            {
                case MepRiserKind.Duct: return "Airflow (CMH)";
                case MepRiserKind.Water: return "Load (15 kW or 300 LPM)";
                default: return "Indoor units (kW)";
            }
        }

        private void BuildGrid()
        {
            grid.Columns.Add(Column("Floor", 110, true));
            grid.Columns.Add(Column("Height (mm)", 90, false));
            grid.Columns.Add(Column(DemandHeader(), 150, false));
            grid.Columns.Add(Column("Units", 55, input.Kind != MepRiserKind.Drain));
            grid.Columns.Add(Column("Source", 140, true));
            grid.Columns.Add(Column("Cumulative", 150, true));
            foreach (int owner in owners)
            {
                List<string> ids = new List<string>();
                for (int i = 0; i < input.Specs.Count; i++)
                {
                    if (input.Specs[i].SizingOwner == owner)
                        ids.Add(input.Specs[i].Id);
                }

                grid.Columns.Add(Column("Size " + string.Join(" + ", ids), 110, false));
                grid.Columns.Add(Column("", 24, true));
            }

            System.Windows.Forms.DataGridViewTextBoxColumn warning = Column("Warning", 200, true);
            warning.AutoSizeMode = System.Windows.Forms.DataGridViewAutoSizeColumnMode.Fill;
            grid.Columns.Add(warning);
            foreach (MepRiserFloorInput floor in input.Floors)
            {
                int at = grid.Rows.Add();
                grid.Rows[at].Cells[0].Value = floor.Core.Name;
            }
        }

        private System.Windows.Forms.Control BuildButtons()
        {
            System.Windows.Forms.FlowLayoutPanel panel = new System.Windows.Forms.FlowLayoutPanel
            {
                Dock = System.Windows.Forms.DockStyle.Fill,
                AutoSize = true,
                FlowDirection = System.Windows.Forms.FlowDirection.RightToLeft
            };
            System.Windows.Forms.Button cancel = new System.Windows.Forms.Button
            {
                Text = "Cancel",
                Width = 90,
                DialogResult = System.Windows.Forms.DialogResult.Cancel
            };
            applyButton.Click += (s, e) =>
            {
                if (Plan != null && Plan.CanApply)
                    DialogResult = System.Windows.Forms.DialogResult.OK;
            };
            System.Windows.Forms.Button recalculate = new System.Windows.Forms.Button { Text = "Recalculate", Width = 100 };
            recalculate.Click += (s, e) => Recalculate();
            panel.Controls.Add(cancel);
            panel.Controls.Add(applyButton);
            panel.Controls.Add(recalculate);
            panel.Controls.Add(statusLabel);
            AcceptButton = applyButton;
            CancelButton = cancel;
            return panel;
        }

        private void OnCellEdited(object sender, System.Windows.Forms.DataGridViewCellEventArgs e)
        {
            if (busy || e.RowIndex < 0 || e.RowIndex >= input.Floors.Count || !committed)
                return;
            committed = false;
            if (grid.SelectedCells.Count > 1 && grid.Rows[e.RowIndex].Cells[e.ColumnIndex].Selected)
            {
                OnCellsEdited(e.RowIndex, e.ColumnIndex);
                return;
            }

            statusLabel.Text = "";
            MepRiserFloorInput floor = input.Floors[e.RowIndex];
            string text = (Convert.ToString(grid.Rows[e.RowIndex].Cells[e.ColumnIndex].Value, CultureInfo.InvariantCulture) ?? "").Trim();
            if (e.ColumnIndex == 1)
            {
                double height;
                if (double.TryParse(text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out height) && height > 0)
                    floor.Core.HeightMm = height;
            }
            else if (e.ColumnIndex == 2)
            {
                double value;
                bool lpm;
                if (text.Length == 0)
                {
                    floor.Core.Demand = null;
                }
                else if (MepRiserOperation.TryParseDemand(input.Kind, text, out value, out lpm))
                {
                    floor.Core.Demand = value;
                    floor.Core.DemandIsLpm = lpm;
                    floor.Source = "typed";
                }
            }
            else if (e.ColumnIndex == 3)
            {
                int units;
                if (int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out units) && units >= 0)
                    floor.Core.Units = units;
            }
            else if (e.ColumnIndex >= FixedColumns && (e.ColumnIndex - FixedColumns) % 2 == 0)
            {
                int owner = owners[(e.ColumnIndex - FixedColumns) / 2];
                string key = MepRiserInput.OverrideKey(owner, e.RowIndex);
                if (text.Length == 0)
                    input.SizeOverrides.Remove(key);
                else
                    input.SizeOverrides[key] = text;
            }

            Recalculate();
        }

        // Several cells selected: the text goes to the selected cells of the edited column (MepRiserTableEdit), cells of other columns are
        // skipped, then one Recalculate.
        private void OnCellsEdited(int rowIndex, int columnIndex)
        {
            MepRiserColumn column;
            int owner = -1;
            if (columnIndex == 1)
            {
                column = MepRiserColumn.Height;
            }
            else if (columnIndex == 2)
            {
                column = MepRiserColumn.Demand;
            }
            else if (columnIndex == 3)
            {
                column = MepRiserColumn.Units;
            }
            else if (columnIndex >= FixedColumns && (columnIndex - FixedColumns) % 2 == 0)
            {
                column = MepRiserColumn.Size;
                owner = owners[(columnIndex - FixedColumns) / 2];
            }
            else
            {
                return;
            }

            List<int> rows = new List<int> { rowIndex };
            int otherCells = 0;
            foreach (System.Windows.Forms.DataGridViewCell cell in grid.SelectedCells)
            {
                if (cell.ColumnIndex != columnIndex || cell.ReadOnly)
                    otherCells++;
                else if (!rows.Contains(cell.RowIndex))
                    rows.Add(cell.RowIndex);
            }

            rows.Sort(1, rows.Count - 1, null);
            string text = Convert.ToString(grid.Rows[rowIndex].Cells[columnIndex].Value, CultureInfo.InvariantCulture) ?? "";
            TableEditResult result = MepRiserTableEdit.Apply(input.Kind, column, text, input.Floors.Select(f => f.Core).ToList(), rows, owner,
                input.SizeOverrides);
            if (column == MepRiserColumn.Demand && text.Trim().Length > 0)
            {
                foreach (int k in result.Edited)
                    input.Floors[k].Source = "typed";
            }

            Recalculate();
            statusLabel.Text = result.Status(otherCells);
        }

        internal void Recalculate()
        {
            Plan = recompute();
            busy = true;
            try
            {
                for (int k = 0; k < input.Floors.Count && k < grid.Rows.Count; k++)
                {
                    MepRiserFloorInput floor = input.Floors[k];
                    System.Windows.Forms.DataGridViewCellCollection cells = grid.Rows[k].Cells;
                    cells[1].Value = floor.Core.HeightMm.ToString("0.##", CultureInfo.InvariantCulture);
                    cells[2].Value = MepRiserOperation.DemandText(input.Kind, floor.Core);
                    cells[3].Value = floor.Core.Units > 0 ? floor.Core.Units.ToString(CultureInfo.InvariantCulture) : "";
                    cells[4].Value = string.IsNullOrEmpty(floor.Source) ? "-" : floor.Source;
                    List<string> rowWarnings = new List<string>();
                    for (int o = 0; o < owners.Count; o++)
                    {
                        MepRiserSizing sizing = Plan.Sizings.Count > o ? Plan.Sizings[o] : null;
                        if (sizing == null || sizing.Segments.Count <= k)
                            continue;
                        MepRiserSegment segment = sizing.Segments[k];
                        if (o == 0)
                            cells[5].Value = MepRiserOperation.CumulativeText(input.Kind, segment);
                        cells[FixedColumns + o * 2].Value = segment.SizeText;
                        cells[FixedColumns + o * 2 + 1].Value = Plan.Manual.Contains(MepRiserInput.OverrideKey(owners[o], k)) ? ManualMark : "";
                        if (segment.Warning.Length > 0)
                            rowWarnings.Add(segment.Warning);
                    }

                    cells[grid.Columns.Count - 1].Value = string.Join("; ", rowWarnings);
                }
            }
            finally
            {
                busy = false;
            }

            string shaft = input.Shaft.IsOpen
                ? "Shaft: no outline (no size limit)."
                : string.Format(CultureInfo.InvariantCulture, "Shaft {0:0.#} x {1:0.#} mm.", input.Shaft.Width, input.Shaft.Depth);
            header.Text = input.Kind + " risers " + string.Join(", ", input.Specs.Select(s => s.Id)) + ". " + shaft + " "
                + (Plan.AllFit ? Plan.ShaftText : "The risers do not fit the shaft.")
                + "  Type a height, a demand or a size (500x400, DN80, D34) to change it; empty goes back to the calculated size;"
                + " Shift / Ctrl select cells of one column to type one value into all.";
            warningBox.Text = string.Join(Environment.NewLine, Plan.Warnings);
            applyButton.Enabled = Plan.CanApply;
        }
    }
}
