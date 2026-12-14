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
using HvacAiCadAddin.Bridge;
using HvacAiCadAddin.Ducts;
using HvacAiCadAddin.Load;
using HvacAiCadAddin.Norm;
using HvacAiCadAddin.Pipes;
using HvacAiCadAddin.Review;
using HvacAiCadAddin.Risers;
using HvacAiCadAddin.Rooms;
using HvacAiCadAddin.Routes;
using HvacAiCadAddin.Sizing;
using HvacAiCadAddin.Takeoff;
using HvacAiCadAddin.Units;

namespace HvacAiCadAddin.Commands
{
    // The MVP proposal tools of the AI bridge (docs/PHASE2_PLAN.md section 3, step 4 of section 7). They run inside
    // HVACAIRUN (or HVACAIBRIDGE _Replay / _Serve in tests), so each is one command and one undo group, and they call
    // the same Operation classes as the commands (NormOperation, DuctLineOperation, TakeoffReader / TakeoffRun):
    //   apply_norm        HVACNORM on a cad_selection snapshot that the MCP server ran mep_normalize.py on (propose_norm):
    //                     plan, colour preview, Yes/No, template layers, NormWriter.
    //   propose_ductline  HVACDUCTLINE on the pickfirst set: the user picks the fan / AHU end, preview, Yes/No, writer.
    //   export_boq        HVACQTO on the pickfirst set: aggregate first, then the CAD Save dialog EVERY time; Cancel is the
    //                     answer "cancelled" (a result, not an error). The drawing is not changed, so no Yes/No.
    // Settings: the command's remembered values (its settings store; the defaults in test mode) with the fields the AI
    // passed laid over them. Nothing is saved back (decision 29/11). The dialogs are never shown.
    // Test mode: HVACAI_TEST_ANSWER answers Yes/No (ProposalConfirm); "cancel" cancels export_boq's Save dialog, whose
    // path is otherwise HVACAI_TEST_WORK\HVAC_Quantity_Takeoff.xml as for HVACQTO.
    internal static class BridgeHandlers
    {
        private const string Undo = "U once";
        private const int MaxListed = 15;

        /// <summary>The arg checks that need the add-in's cores; bad args are refused before the request is queued.</summary>
        internal static BridgeArgChecks ArgChecks()
        {
            return new BridgeArgChecks
            {
                DuctLine = args =>
                {
                    Ducts.DuctSize size;
                    if (args.DefaultSize != null && !Ducts.DuctSize.TryParseAny(args.DefaultSize.Trim(), false, out size))
                        return "default_size must look like 600x300 or D250.";
                    return null;
                },
                Boq = args =>
                {
                    string error;
                    TakeoffOptions options;
                    return TryBoqOptions(TakeoffOptions.CreateDefault(), args, out options, out error) ? null : error;
                },
                Units = args =>
                {
                    string error;
                    UnitSettings settings = UnitSettingsFor(new UnitSettings(), args, out error);
                    if (settings == null)
                        return error;
                    // the project default family is only known here when the AI passes it (else the dialog's remembered one, read in CAD)
                    return RoomOverridesFor(args.Rooms, args.Family == null ? null : settings, out error) == null ? error : null;
                },
                Routes = args =>
                {
                    string error;
                    return RouteSettingsFor(new RouteDraftSettings(), args, out error) == null ? error : null;
                }
            };
        }

        // ---- apply_norm ---------------------------------------------------------------------------------------

        internal static void ApplyNorm(BridgeHub hub, BridgeWork work, Document document)
        {
            BridgeApplyNormArgs args = work.ArgsAs<BridgeApplyNormArgs>();
            Database db = document.Database;
            Editor editor = document.Editor;
            Messages log = new Messages(editor);

            string folder = BridgePaths.SnapshotFolder(args.Snapshot);
            string metaPath = Path.Combine(folder, BridgeSnapshotMeta.FileName);
            string handlesPath = Path.Combine(folder, "handles.json");
            string resultPath = Path.Combine(folder, args.ResultFile);
            if (!File.Exists(metaPath) || !File.Exists(handlesPath))
                throw new BridgeException(BridgeErrorCodes.BadArgs, "There is no snapshot " + args.Snapshot +
                    " in this CAD session. Call propose_norm again (it takes a new snapshot of the selection).");
            if (!File.Exists(resultPath))
                throw new BridgeException(BridgeErrorCodes.BadArgs, "The snapshot " + args.Snapshot + " has no " + args.ResultFile +
                    " (mep_normalize.py has not run on it).");

            BridgeSnapshotMeta meta = BridgeJson.FromJson<BridgeSnapshotMeta>(File.ReadAllText(metaPath, Encoding.UTF8));
            string mismatch = meta.Mismatch(BridgeEnvironment.Pid, BridgeEnvironment.DrawingName(document));
            if (mismatch != null)
                throw new BridgeException(BridgeErrorCodes.DocumentChanged, mismatch);

            Dictionary<string, ObjectId> handles = ReadHandles(db, handlesPath);
            NormResult result = NormExchangeCore.ParseResult(File.ReadAllText(resultPath, Encoding.UTF8));
            if (!result.IsOk)
                throw new BridgeException(BridgeErrorCodes.Failed, "mep_normalize.py reported an error: " + result.Message);

            NormSettings settings = NormSettingsStore.Load();
            if (args.MinConfidence != null)
                settings.MinConfidence = args.MinConfidence;
            if (args.FixOverrides.HasValue)
                settings.FixOverrides = args.FixOverrides.Value;
            if (args.EraseDuplicates.HasValue)
                settings.EraseDuplicates = args.EraseDuplicates.Value;
            if (args.MoveToStandard.HasValue)
                settings.MoveToStandard = args.MoveToStandard.Value;

            log.Add(string.Format(CultureInfo.InvariantCulture, "\nAI bridge, apply_norm: {0} objects of the snapshot{1}.",
                meta.Objects, string.IsNullOrEmpty(args.MapName) ? "" : ", map " + args.MapName));
            NormOperation.Report(result, log.Add);

            TemplateSource template = null;
            string error;
            string templatePath = TemplateLocator.GetTemplatePath(editor, false);
            if (templatePath != null)
                template = TemplateSource.TryOpen(templatePath, out error);
            try
            {
                NormSummary summary;
                HashSet<string> drawingLayers;
                List<EntityPlan> plans = NormOperation.Plan(db, result, settings, template, log.Add, out summary, out drawingLayers);
                BridgeJsonWriter json = new BridgeJsonWriter().BeginObject();
                if (plans.Count == 0)
                {
                    log.Add(NormOperation.NothingToChangeMessage(summary));
                    json.Prop("answer", "nothing_to_do");
                    WriteNormPlan(json, args, settings, summary, meta);
                    log.Write(json);
                    hub.Succeed(work, json.EndObject().ToString(), Outcome("nothing_to_do", NormCounts(summary, null)));
                    return;
                }

                hub.Progress(work, BridgeStages.WaitingYesNo);
                ConfirmAnswer answer = NormOperation.Confirm(editor, result, plans, summary);
                string text = ProposalConfirm.ToText(answer);
                json.Prop("answer", text);
                WriteNormPlan(json, args, settings, summary, meta);
                if (answer != ConfirmAnswer.Yes)
                {
                    log.Add("\nNothing was written.");
                    log.Write(json);
                    hub.Succeed(work, json.EndObject().ToString(), Outcome(text, NormCounts(summary, null)));
                    return;
                }

                NormWriteSummary written = NormOperation.Apply(db, template, plans, summary, drawingLayers, handles, log.Add);
                json.Name("written").BeginObject()
                    .Prop("moved", (long)written.Moved)
                    .Prop("tagged", (long)written.Tagged)
                    .Prop("reset", (long)written.Reset)
                    .Prop("erased", (long)written.Erased)
                    .Prop("split", (long)written.Split)
                    .Prop("missing", (long)written.Missing)
                    .Prop("locked", (long)written.Locked)
                    .Prop("split_failed", (long)written.SplitFailed)
                    .EndObject();
                json.Prop("undo", Undo);
                log.Write(json);
                hub.Succeed(work, json.EndObject().ToString(), Outcome(text, NormCounts(summary, written)));
            }
            finally
            {
                if (template != null)
                    template.Dispose();
            }
        }

        private static void WriteNormPlan(BridgeJsonWriter json, BridgeApplyNormArgs args, NormSettings settings, NormSummary summary,
            BridgeSnapshotMeta meta)
        {
            if (!string.IsNullOrEmpty(args.MapName))
                json.Prop("map_name", args.MapName);
            json.Prop("snapshot_objects", (long)meta.Objects);
            json.Name("settings").BeginObject()
                .Prop("min_confidence", settings.MinConfidence)
                .Prop("fix_overrides", settings.FixOverrides)
                .Prop("erase_duplicates", settings.EraseDuplicates)
                .Prop("move_to_standard", settings.MoveToStandard)
                .EndObject();
            json.Name("planned").BeginObject()
                .Prop("entities", (long)summary.Entities)
                .Prop("moved", (long)summary.Moved)
                .Prop("tagged", (long)summary.Tagged)
                .Prop("reset", (long)summary.Reset)
                .Prop("erased", (long)summary.Erased)
                .Prop("splits", (long)summary.Splits)
                .Prop("in_block", (long)summary.InBlock)
                .Prop("unsized_m", Math.Round(summary.UnsizedM, 2))
                .Prop("below_threshold_m", Math.Round(summary.BelowThresholdM, 2))
                .Name("target_layers").BeginArray();
            foreach (string layer in summary.TargetLayers)
                json.String(layer);
            json.EndArray().EndObject();
        }

        private static Dictionary<string, double> NormCounts(NormSummary summary, NormWriteSummary written)
        {
            Dictionary<string, double> counts = new Dictionary<string, double>
            {
                { "entities", summary.Entities }, { "moved", summary.Moved }, { "tagged", summary.Tagged },
                { "reset", summary.Reset }, { "erased", summary.Erased }, { "splits", summary.Splits }
            };
            if (written != null)
            {
                counts["written_moved"] = written.Moved;
                counts["written_tagged"] = written.Tagged;
                counts["missing"] = written.Missing;
                counts["locked"] = written.Locked;
            }

            return counts;
        }

        /// <summary>handles.json (snapshot handle -> drawing handle) as snapshot handle -> object id; unknown handles are left out.</summary>
        private static Dictionary<string, ObjectId> ReadHandles(Database db, string path)
        {
            Dictionary<string, string> raw = BridgeJson.FromJson<Dictionary<string, string>>(File.ReadAllText(path, Encoding.UTF8));
            Dictionary<string, ObjectId> handles = new Dictionary<string, ObjectId>(StringComparer.OrdinalIgnoreCase);
            foreach (KeyValuePair<string, string> pair in raw)
            {
                long value;
                if (!long.TryParse(pair.Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value))
                    continue;
                try
                {
                    ObjectId id = db.GetObjectId(false, new Handle(value), 0);
                    if (!id.IsNull)
                        handles[pair.Key] = id;
                }
                catch (System.Exception)
                {
                    // Erased or never in this drawing: NormWriter counts it as missing.
                }
            }

            return handles;
        }

        // ---- propose_ductline ---------------------------------------------------------------------------------

        internal static void ProposeDuctLine(BridgeHub hub, BridgeWork work, Document document, BridgeSelection selection)
        {
            BridgeDuctLineArgs args = work.ArgsAs<BridgeDuctLineArgs>();
            Database db = document.Database;
            Editor editor = document.Editor;
            Messages log = new Messages(editor);

            Dictionary<int, ObjectId> curveIds;
            List<DuctLineCurve> curves = DuctLineOperation.ReadCurves(db, Live(selection), out curveIds);
            if (curves.Count == 0)
            {
                string data = new BridgeJsonWriter().BeginObject()
                    .Prop("answer", "nothing_to_do")
                    .Prop("message", string.Format(CultureInfo.InvariantCulture,
                        "None of the {0} selected objects is a line, polyline, arc or spline.", selection.Ids.Length))
                    .Prop("selected", (long)selection.Ids.Length)
                    .EndObject().ToString();
                hub.Succeed(work, data, Outcome("nothing_to_do", new Dictionary<string, double> { { "lines", 0 } }));
                return;
            }

            // The template and the options first, so bad args are refused before the user is asked to pick.
            string templatePath = TemplateLocator.GetTemplatePath(editor, false);
            TemplateCatalog catalog = DuctLineOperation.ReadCatalog(templatePath, log.Add);
            List<string> layers = DuctLineOperation.DuctLayers(db, catalog);
            DuctLineOptions options = DuctLineOptionsFor(args, layers);

            log.Add("\nAI bridge, propose_ductline: " + DuctLineOperation.SelectionSummary(curves));
            hub.Progress(work, BridgeStages.WaitingUserPick, "Pick the start of the network (the fan / AHU end) in CAD.");
            PromptPointResult rootPick = editor.GetPoint("\nPick the start of the network (the fan / AHU end): ");
            if (rootPick.Status != PromptStatus.OK)
            {
                string data = new BridgeJsonWriter().BeginObject()
                    .Prop("answer", "esc")
                    .Prop("message", "The user did not pick the start of the network; nothing was drawn.")
                    .Prop("lines", (long)curves.Count)
                    .EndObject().ToString();
                hub.Succeed(work, data, Outcome("esc", new Dictionary<string, double> { { "lines", curves.Count } }));
                return;
            }

            Point3d rootWcs = rootPick.Value.TransformBy(editor.CurrentUserCoordinateSystem);

            DuctLineSettings settings = DuctLineOperation.Settings(options);
            Vec2 rootAt = new Vec2(rootWcs.X, rootWcs.Y);
            DuctLinePlan plan;
            DuctLineWriteExtras extras = null;
            DuctSizingAi sizingAi = null;
            if (options.SizeMode == DuctLineSizeMode.Calculate)
            {
                // Phase E: the A2 airflow and size table opens in CAD for the user; the AI only passes airflows and the preset.
                sizingAi = DuctSizingAiFor(args);
                hub.Progress(work, BridgeStages.WaitingUserTable,
                    "The airflow and duct size table is open in CAD: the user checks the airflows and sizes, then Applies or Cancels.");
                bool cancelled;
                string planError;
                plan = DuctLineOperation.PlanCalculated(editor, db, curves, rootAt, settings, log.Add, sizingAi, out extras, out cancelled,
                    out planError);
                if (plan == null)
                {
                    if (!cancelled)
                        throw new BridgeException(BridgeErrorCodes.Failed, "The network could not be planned from the picked point: " + planError +
                            " Nothing was drawn; ask the user to pick the fan / AHU end of the selected lines and call again.");
                    string data = new BridgeJsonWriter().BeginObject()
                        .Prop("answer", "cancelled")
                        .Prop("message", "The user closed the sizing table without applying it; nothing was drawn.")
                        .Prop("lines", (long)curves.Count)
                        .EndObject().ToString();
                    hub.Succeed(work, data, Outcome("cancelled", new Dictionary<string, double> { { "lines", curves.Count } }));
                    return;
                }
            }
            else
            {
                if (options.SizeMode == DuctLineSizeMode.Fixed)
                    DuctLineOperation.IgnoreTags(curves);
                plan = DuctLineOperation.Plan(db, curves, rootAt, settings, log.Add);
                extras = DuctLineOperation.SizeLabelExtras(options);
            }

            if (!plan.Ok)
                throw new BridgeException(BridgeErrorCodes.Failed, "The network could not be planned from the picked point: " + plan.Error +
                    " Nothing was drawn; ask the user to pick the fan / AHU end of the selected lines and call again.");

            hub.Progress(work, BridgeStages.WaitingYesNo);
            ConfirmAnswer answer = DuctLineOperation.Confirm(editor, plan, settings.Fittings);
            string text = ProposalConfirm.ToText(answer);
            BridgeJsonWriter json = new BridgeJsonWriter().BeginObject().Prop("answer", text);
            WriteDuctPlan(json, plan, options, curves, rootWcs);
            if (sizingAi != null)
                WriteDuctSizing(json, plan, sizingAi);
            Dictionary<string, double> counts = new Dictionary<string, double>
            {
                { "lines", curves.Count }, { "runs", plan.Runs.Count }, { "runs_failed", plan.Runs.Count(r => !r.Ok) }
            };
            if (answer != ConfirmAnswer.Yes)
            {
                log.Add("\nNothing was drawn.");
                log.Write(json);
                hub.Succeed(work, json.EndObject().ToString(), Outcome(text, counts));
                return;
            }

            DuctLineWriteSummary written = DuctLineOperation.Write(db, plan, options, templatePath, catalog, settings.Fittings, curveIds, log.Add,
                extras);
            json.Name("written").BeginObject()
                .Prop("runs", (long)written.Runs)
                .Prop("ducts", (long)written.Ducts)
                .Prop("fittings", (long)written.Fittings)
                .Prop("taps", (long)written.Taps)
                .Prop("flexes", (long)written.Flexes)
                .Prop("lines_erased", (long)written.LinesErased)
                .Prop("tags_cleared", (long)written.TagsCleared)
                .EndObject();
            WriteTexts(json, "notes", written.Notes.Distinct());
            WriteTexts(json, "errors", written.Errors.Distinct());
            json.Prop("undo", Undo);
            log.Write(json);
            counts["ducts"] = written.Ducts;
            counts["fittings"] = written.Fittings;
            counts["taps"] = written.Taps;
            hub.Succeed(work, json.EndObject().ToString(), Outcome(text, counts));
        }

        /// <summary>
        /// The HVACDUCTLINE dialog's values without the dialog: the remembered options, the layer chosen as the dialog
        /// chooses it (the remembered one, else EIA_1 SUPPLY AIR, else the first duct layer), then the AI's fields.
        /// </summary>
        private static DuctLineOptions DuctLineOptionsFor(BridgeDuctLineArgs args, List<string> layers)
        {
            DuctLineOptions last = DuctLineSettingsStore.Load();
            int index = layers.IndexOf(last.Layer);
            if (index < 0)
                index = layers.IndexOf("EIA_1 SUPPLY AIR");
            string layer = layers.Count > 0 ? layers[Math.Max(0, index)] : "";
            DuctLineOptions options = new DuctLineOptions
            {
                SizeText = (last.SizeText ?? "").Trim(),
                Layer = layer,
                WeldTolerance = last.WeldTolerance,
                EraseLines = last.EraseLines
            };
            if (args.DefaultSize != null)
                options.SizeText = args.DefaultSize.Trim();
            if (args.WeldTolerance.HasValue)
                options.WeldTolerance = args.WeldTolerance.Value;
            if (args.EraseLines.HasValue)
                options.EraseLines = args.EraseLines.Value;
            // L7: the flex option is not remembered either: absent means off, 1500 mm, D250.
            options.FlexToTerminals = args.FlexToTerminals ?? false;
            if (args.FlexMm.HasValue)
                options.FlexMm = args.FlexMm.Value;
            if (args.FlexDiameter.HasValue)
                options.FlexDiameter = args.FlexDiameter.Value;
            // Nor are the size labels (absent = none) and the joint with an existing duct (absent = on).
            options.SizeLabels = args.Labels == "size";
            options.ContinueExisting = args.ContinueExisting ?? true;
            // The remembered mode is not used: without size_mode the tool is what it was (the HVACNORM tags).
            options.SizeMode = args.SizeMode == "calculate" ? DuctLineSizeMode.Calculate
                : args.SizeMode == "fixed" ? DuctLineSizeMode.Fixed : DuctLineSizeMode.Tags;
            if (args.DefaultLayer != null)
            {
                string wanted = layers.FirstOrDefault(l => string.Equals(l, args.DefaultLayer.Trim(), StringComparison.OrdinalIgnoreCase));
                if (wanted == null)
                    throw new BridgeException(BridgeErrorCodes.BadArgs, "default_layer " + args.DefaultLayer +
                        " is not a duct layer of the drawing or the template. Duct layers: " +
                        string.Join(", ", layers.Take(40)) + (layers.Count > 40 ? ", ..." : "") + ".");
                options.Layer = wanted;
            }

            string error;
            if (!options.IsValid(out error))
                throw new BridgeException(BridgeErrorCodes.BadArgs, error);
            if (options.Layer.Length == 0)
                throw new BridgeException(BridgeErrorCodes.Failed, "No duct layer is available (the template drawing was not found).");
            return options;
        }

        private static void WriteDuctPlan(BridgeJsonWriter json, DuctLinePlan plan, DuctLineOptions options, List<DuctLineCurve> curves,
            Point3d root)
        {
            List<DuctLineRun> failed = plan.Runs.Where(r => !r.Ok).ToList();
            json.Name("root").Numbers(Round(root.X), Round(root.Y))
                .Prop("lines", (long)curves.Count)
                .Prop("tagged_lines", (long)curves.Count(c => c.Size != null))
                .Name("settings").BeginObject()
                .Prop("default_size", options.SizeText)
                .Prop("default_layer", options.Layer)
                .Prop("weld_tolerance", options.WeldTolerance)
                .Prop("erase_lines", options.EraseLines);
            // The reply of the default mode is what it was before phase E: size_mode is named only when it is not the HVACNORM tags.
            if (options.SizeMode != DuctLineSizeMode.Tags)
                json.Prop("size_mode", options.SizeMode.ToString().ToLowerInvariant());
            if (options.FlexToTerminals)
                json.Prop("flex_to_terminals", true).Prop("flex_mm", options.FlexMm).Prop("flex_diameter", options.FlexDiameter);
            if (options.SizeLabels && options.SizeMode != DuctLineSizeMode.Calculate)
                json.Prop("labels", "size");
            if (!options.ContinueExisting)
                json.Prop("continue_existing", false);
            json.EndObject()
                .Name("planned").BeginObject()
                .Prop("runs", (long)(plan.Runs.Count - failed.Count))
                .Prop("runs_failed", (long)failed.Count)
                .Prop("ducts", (long)plan.Runs.Where(r => r.Ok).Sum(r => r.Result.Straights.Count(s => s.Length > 1e-6)))
                .Prop("fittings", (long)plan.Runs.Where(r => r.Ok).Sum(r => r.Result.Fittings.Count))
                .Prop("tees", (long)plan.Tees)
                .Prop("flexes", (long)plan.Runs.Count(r => r.Ok && r.Flex != null))
                .Prop("untagged_lines", (long)plan.UntaggedCurves)
                .EndObject()
                .Name("failed_runs").BeginArray();
            foreach (DuctLineRun run in failed.Take(MaxListed))
            {
                json.BeginObject();
                if (run.Points.Count > 0)
                    json.Name("start").Numbers(Round(run.Points[0].X), Round(run.Points[0].Y));
                json.Prop("reason", run.Error ?? (run.Result == null ? "not solved" : "the fittings do not fit"));
                json.EndObject();
            }

            json.EndArray();
            WriteTexts(json, "reports", plan.Reports.Distinct());
        }

        /// <summary>The AI's part of the calculate mode: the preset, the bulk airflow and the named terminals (validated by CheckDuctLine).</summary>
        private static DuctSizingAi DuctSizingAiFor(BridgeDuctLineArgs args)
        {
            DuctSizingAi ai = new DuctSizingAi { FillCmh = args.FillCmh, Labels = args.Labels };
            if (args.Preset != null)
            {
                DuctPreset preset;
                if (!Enum.TryParse(args.Preset, true, out preset) || !Enum.IsDefined(typeof(DuctPreset), preset))
                    throw new BridgeException(BridgeErrorCodes.BadArgs, "preset must be supply, return, emergency or process.");
                ai.Preset = preset;
            }

            if (args.Terminals != null)
            {
                foreach (BridgeTerminalArgs terminal in args.Terminals)
                {
                    ai.TerminalPoints.Add(new[] { terminal.Point[0], terminal.Point[1] });
                    ai.TerminalCmh.Add(terminal.Cmh.Value);
                }
            }

            return ai;
        }

        /// <summary>What the user's table gave: the sizes of the planned runs and what was passed by the AI and not found.</summary>
        private static void WriteDuctSizing(BridgeJsonWriter json, DuctLinePlan plan, DuctSizingAi ai)
        {
            json.Name("sizing").BeginObject()
                .Prop("preset", ai.UsedPreset.HasValue ? ai.UsedPreset.Value.ToString().ToLowerInvariant() : "")
                .Prop("terminals", (long)ai.Terminals)
                .Prop("terminals_with_airflow", (long)ai.WithFlow)
                .Prop("terminals_named_by_ai", (long)ai.TerminalPoints.Count)
                .Name("unmatched_terminals").BeginArray();
            foreach (double[] point in ai.Unmatched.Take(MaxListed))
                json.BeginArray().Number(Round(point[0])).Number(Round(point[1])).EndArray();
            json.EndArray().Name("sizes").BeginArray();
            foreach (IGrouping<string, Ducts.DuctSize> group in plan.Runs.Where(r => r.Ok).SelectMany(r => r.Sizes)
                .GroupBy(s => s.Label).OrderBy(g => g.Key, StringComparer.Ordinal).Take(MaxListed))
            {
                json.BeginObject().Prop("size", group.Key).Prop("pieces", (long)group.Count()).EndObject();
            }

            json.EndArray().EndObject();
        }

        // ---- export_boq ---------------------------------------------------------------------------------------

        internal static void ExportBoq(BridgeHub hub, BridgeWork work, Document document, BridgeSelection selection)
        {
            BridgeBoqArgs args = work.ArgsAs<BridgeBoqArgs>();
            Database db = document.Database;
            Editor editor = document.Editor;
            Messages log = new Messages(editor);

            TakeoffOptions options;
            string error;
            if (!TryBoqOptions(TakeoffSettingsStore.Load(), args, out options, out error))
                throw new BridgeException(BridgeErrorCodes.BadArgs, error);

            // Read and aggregate BEFORE the Save dialog, so "nothing to export" never makes the user choose a file.
            TakeoffReading reading;
            using (Transaction transaction = db.TransactionManager.StartTransaction())
            {
                reading = TakeoffReader.Read(transaction, Live(selection));
                transaction.Commit();
            }

            TakeoffResult result = TakeoffAggregator.Aggregate(reading.Blocks, reading.Curves, options);
            int rows = result.EquipmentRows.Count + result.DuctSizeRows.Count + result.CopperRows.Count
                + result.UpvcRows.Count + result.SteelRows.Count + result.OtherRows.Count;
            if (rows == 0 && options.ShaftPipes.Count == 0)
            {
                BridgeJsonWriter none = new BridgeJsonWriter().BeginObject()
                    .Prop("answer", "nothing_to_do")
                    .Prop("message", "Nothing in the selection is taken off (no duct blocks, equipment or pipe curves on takeoff layers); no file was written.");
                WriteBoqCounts(none, result, options, reading);
                hub.Succeed(work, none.EndObject().ToString(), Outcome("nothing_to_do", BoqCounts(result)));
                return;
            }

            string fileName = BridgeProposalArgs.WorkbookFileName(args.FileName);
            hub.Progress(work, BridgeStages.WaitingSaveDialog, "Choose the folder and file name in the CAD Save dialog.");
            string path = AskSavePath(editor, fileName);
            if (path == null)
            {
                log.Add("\nAI bridge, export_boq: the Save dialog was cancelled; no file was written.");
                BridgeJsonWriter cancelled = new BridgeJsonWriter().BeginObject()
                    .Prop("answer", "cancelled")
                    .Prop("message", "The user cancelled the Save dialog; no file was written.");
                hub.Succeed(work, cancelled.EndObject().ToString(), Outcome("cancelled", BoqCounts(result)));
                return;
            }

            if (!TakeoffRun.Export(path, result, out error))
                throw new BridgeException(BridgeErrorCodes.Failed, "The workbook could not be written to " + Path.GetFileName(path) + ": " + error +
                    " If it is open in Excel, ask the user to close it there, then call export_boq again.");

            TakeoffRun.Report(path, result, options, reading.SkippedFittings, log.Add, reading.SkippedDrafts);
            BridgeJsonWriter json = new BridgeJsonWriter().BeginObject().Prop("answer", "saved");
            if (BridgeReadJson.KeepsText(work.Privacy))
                json.Prop("path", path);
            json.Prop("file", Path.GetFileName(path));
            WriteBoqCounts(json, result, options, reading);
            hub.Succeed(work, json.EndObject().ToString(), Outcome("saved", BoqCounts(result)));
        }

        /// <summary>The Save dialog (test mode: HVACAI_TEST_WORK, or null for HVACAI_TEST_ANSWER=cancel). Null = cancelled.</summary>
        private static string AskSavePath(Editor editor, string fileName)
        {
            if (TestMode.Enabled && string.Equals((Environment.GetEnvironmentVariable(ProposalConfirm.TestAnswerVariable) ?? "").Trim(),
                "cancel", StringComparison.OrdinalIgnoreCase))
            {
                TestMode.Log("export_boq Save dialog cancelled from " + ProposalConfirm.TestAnswerVariable);
                return null;
            }

            return TakeoffRun.AskWorkbookPath(editor, fileName);
        }

        private static void WriteBoqCounts(BridgeJsonWriter json, TakeoffResult result, TakeoffOptions options, TakeoffReading reading)
        {
            json.Name("rows_by_group").BeginObject()
                .Prop("equipment", (long)result.EquipmentRows.Count)
                .Prop("duct_bands", (long)result.DuctBandRows.Count(b => b.AreaSquareMeters > 0))
                .Prop("duct_sizes", (long)result.DuctSizeRows.Count)
                .Prop("copper", (long)result.CopperRows.Count)
                .Prop("upvc", (long)result.UpvcRows.Count)
                .Prop("steel", (long)result.SteelRows.Count)
                .Prop("other_pipes", (long)result.OtherRows.Count)
                .EndObject()
                .Prop("shaft_rows", (long)options.ShaftPipes.Count)
                .Prop("contingency_factor", options.ContingencyFactor)
                .Prop("tagged_curves", (long)result.TaggedCurveCount)
                .Prop("not_exported_curves", (long)result.NotExportedCurveCount)
                .Name("not_exported_layers").BeginArray();
            foreach (string layer in result.NotExportedLayers.Take(10))
                json.String(layer);
            json.EndArray()
                .Prop("skipped_fittings", (long)reading.SkippedFittings)
                .Prop("skipped_drafts", (long)reading.SkippedDrafts)
                .Prop("excluded_pump_blocks", (long)result.ExcludedPumpBlockCount)
                .Prop("ducts_below_first_band", (long)result.DuctsBelowFirstBandCount);
        }

        private static Dictionary<string, double> BoqCounts(TakeoffResult result)
        {
            return new Dictionary<string, double>
            {
                { "equipment", result.EquipmentRows.Count }, { "duct_sizes", result.DuctSizeRows.Count },
                { "copper", result.CopperRows.Count }, { "upvc", result.UpvcRows.Count }, { "steel", result.SteelRows.Count },
                { "other_pipes", result.OtherRows.Count }, { "not_exported_curves", result.NotExportedCurveCount }
            };
        }

        /// <summary>The takeoff options: <paramref name="baseOptions"/> with the AI's fields laid over them, validated.</summary>
        internal static bool TryBoqOptions(TakeoffOptions baseOptions, BridgeBoqArgs args, out TakeoffOptions options, out string error)
        {
            options = null;
            DuctGaugeSettings gauge = baseOptions.Gauge;
            if (args.GaugeBands != null)
            {
                gauge = new DuctGaugeSettings(args.GaugeBands.Select(b => new DuctGaugeBand(b.From.Value, b.To, b.Thickness.Value)));
            }

            IEnumerable<ShaftPipeInput> shafts = baseOptions.ShaftPipes;
            if (args.ShaftPipes != null)
            {
                List<ShaftPipeInput> list = new List<ShaftPipeInput>();
                for (int i = 0; i < args.ShaftPipes.Length; i++)
                {
                    BridgeShaftPipeArgs shaft = args.ShaftPipes[i];
                    ShaftPipeKind kind;
                    if (!TryShaftKind(shaft.Kind, out kind))
                    {
                        error = "shaft_pipes[" + i.ToString(CultureInfo.InvariantCulture) +
                            "]: kind must be duct, steel, condensate, ppr, hdpe or upvc_waste.";
                        return false;
                    }

                    list.Add(new ShaftPipeInput(kind, shaft.Size, shaft.HeightM.Value, shaft.Count ?? 1));
                }

                shafts = list;
            }

            TakeoffOptions built = new TakeoffOptions(gauge, args.ContingencyFactor ?? baseOptions.ContingencyFactor, shafts);
            if (!built.TryValidate(out error))
                return false;
            options = built;
            return true;
        }

        private static bool TryShaftKind(string text, out ShaftPipeKind kind)
        {
            string value = (text ?? "").Trim().ToLowerInvariant().Replace("-", "_").Replace(" ", "_");
            switch (value)
            {
                case "condensate":
                    kind = ShaftPipeKind.Upvc;
                    return true;
                case "upvc_waste":
                case "waste":
                    kind = ShaftPipeKind.UpvcWaste;
                    return true;
            }

            return TakeoffOptions.TryParseShaftKind(text, out kind);
        }

        // ---- snapshot defaults (propose_rooms / propose_loads) ----------------------------------------------------

        internal const string DefaultsFileName = "defaults.json";

        /// <summary>
        /// defaults.json beside a cad_selection snapshot: the values the HVACROOMS and HVACLOAD dialogs would open with
        /// (their remembered settings; the defaults in test mode), the layers the HVACROOMS dialog would list for this
        /// selection (counts include objects inside blocks) and the ticks it would suggest. Only the Python side of
        /// propose_rooms / propose_loads in the MCP server reads it (a local file, never sent to the AI as it is), so
        /// those tools start from the same values as the commands. Nothing is saved.
        /// </summary>
        internal static void WriteDefaults(Database db, IList<ObjectId> ids, string path)
        {
            RoomsSettings rooms = RoomsSettingsStore.Load();
            LoadSettings load = LoadSettingsStore.Load();
            SortedDictionary<string, int> layers = RoomsExchange.CollectLayers(db, ids);
            List<string> listed = layers.Keys.Where(l => !RoomsExchangeCore.IsOwnLayer(l)).ToList();
            HashSet<string> remembered = new HashSet<string>(rooms.WallLayers, StringComparer.OrdinalIgnoreCase);
            bool anyRemembered = listed.Any(remembered.Contains);
            BridgeJsonWriter json = new BridgeJsonWriter().BeginObject()
                .Prop("version", 1L)
                .Name("rooms").BeginObject()
                .Name("remembered_walls").BeginArray();
            foreach (string layer in rooms.WallLayers)
                json.String(layer);
            json.EndArray().Name("suggested_walls").BeginArray();
            foreach (string layer in listed.Where(l => anyRemembered ? remembered.Contains(l) : RoomsExchangeCore.SuggestWall(l)))
                json.String(layer);
            json.EndArray()
                .Prop("suggested_from", anyRemembered ? "remembered" : "layer_names")
                .Prop("max_opening", rooms.MaxOpening)
                .Prop("min_room_area_m2", rooms.MinRoomAreaM2)
                .Prop("min_room_width", rooms.MinRoomWidth)
                .Prop("text_height", rooms.TextHeight)
                .EndObject()
                .Name("layers").BeginObject();
            foreach (string layer in listed)
                json.Prop(layer, (long)layers[layer]);
            json.EndObject()
                .Name("load").BeginObject().Prop("safety_factor", load.SafetyFactor).EndObject();
            File.WriteAllText(path, json.EndObject().ToString(), new UTF8Encoding(false));
        }

        /// <summary>The snapshot folder of a snapshot tool, its meta (checked against this session and drawing) and its result file.</summary>
        private static BridgeSnapshotMeta OpenSnapshot(Document document, string snapshot, string resultFile, string tool, string pythonTool,
            out string folder, out string resultPath)
        {
            folder = BridgePaths.SnapshotFolder(snapshot);
            string metaPath = Path.Combine(folder, BridgeSnapshotMeta.FileName);
            resultPath = Path.Combine(folder, resultFile);
            if (!File.Exists(metaPath))
                throw new BridgeException(BridgeErrorCodes.BadArgs, "There is no snapshot " + snapshot +
                    " in this CAD session. Call " + pythonTool + " again (it takes a new snapshot of the selection).");
            if (!File.Exists(resultPath))
                throw new BridgeException(BridgeErrorCodes.BadArgs, "The snapshot " + snapshot + " has no " + resultFile +
                    " (" + pythonTool + " has not run its Python step on it).");
            BridgeSnapshotMeta meta = BridgeJson.FromJson<BridgeSnapshotMeta>(File.ReadAllText(metaPath, Encoding.UTF8));
            string mismatch = meta.Mismatch(BridgeEnvironment.Pid, BridgeEnvironment.DrawingName(document), pythonTool);
            if (mismatch != null)
                throw new BridgeException(BridgeErrorCodes.DocumentChanged, mismatch);
            return meta;
        }

        // ---- apply_rooms --------------------------------------------------------------------------------------

        internal static void ApplyRooms(BridgeHub hub, BridgeWork work, Document document, BridgeSelection selection)
        {
            BridgeApplyRoomsArgs args = work.ArgsAs<BridgeApplyRoomsArgs>();
            Database db = document.Database;
            Editor editor = document.Editor;
            Messages log = new Messages(editor);
            if (args.ReopenRequested)
            {
                ApplyRoomsReopen(hub, work, document, selection, args, log);
                return;
            }

            string folder;
            string resultPath;
            BridgeSnapshotMeta meta = OpenSnapshot(document, args.Snapshot, args.ResultFile, "apply_rooms", "propose_rooms",
                out folder, out resultPath);
            RoomsResult result = RoomsExchangeCore.ParseResult(File.ReadAllText(resultPath, Encoding.UTF8));
            if (!result.IsOk)
                throw new BridgeException(BridgeErrorCodes.Failed, "arch_rooms.py reported an error: " + result.Message);

            RoomsSettings settings = RoomsSettingsStore.Load();
            if (args.TextHeight.HasValue)
                settings.TextHeight = args.TextHeight.Value;
            if (args.FloorGapMm.HasValue)
                settings.FloorGapMm = args.FloorGapMm.Value;      // docs/ROOM_ORDER_PLAN.md: this review's floor gap (the context keeps it)

            // Phase C3: the wall layers and thresholds the MCP server ran arch_rooms.py with (its request in the snapshot folder) go
            // into the review context, so that the review window's "Recompute from walls" can run it again on the same area.
            string requestPath = Path.Combine(folder, "request_rooms.json");
            RoomsRequest request = File.Exists(requestPath) ? RoomsExchangeCore.ParseRequest(File.ReadAllText(requestPath, Encoding.UTF8)) : null;
            if (request != null)
            {
                settings.WallLayers = new List<string>(request.WallLayers);
                settings.MaxOpening = request.MaxOpening;
                settings.MinRoomAreaM2 = request.MinRoomAreaM2;
                settings.MinRoomWidth = request.MinRoomWidth;
            }

            log.Add(string.Format(CultureInfo.InvariantCulture, "\nAI bridge, apply_rooms: rooms found in a snapshot of {0} objects.", meta.Objects));
            List<RoomItem> rooms = RoomsOperation.UsableRooms(result, log.Add, db, settings.FloorGapMm, RegionOf(meta));
            bool keepText = BridgeReadJson.KeepsText(work.Privacy);
            BridgeJsonWriter json = new BridgeJsonWriter().BeginObject();
            if (rooms.Count == 0)
            {
                log.Add(RoomsOperation.NoRoomsMessage);
                json.Prop("answer", "nothing_to_do")
                    .Prop("message", "arch_rooms.py found no room in the selection: more wall layers (facade, glass, doors) may be " +
                        "needed, or the user draws the missing walls on " + RoomsSettings.SplitLayer + ". Nothing was written.");
                WriteRoomsPlan(json, rooms, result, settings, meta, keepText);
                log.Write(json);
                hub.Succeed(work, json.EndObject().ToString(), Outcome("nothing_to_do", new Dictionary<string, double> { { "rooms", 0 } }));
                return;
            }

            if (args.ReviewRequested)
            {
                ApplyRoomsReview(hub, work, document, meta, result, rooms, settings, log, keepText, json);
                return;
            }

            hub.Progress(work, BridgeStages.WaitingYesNo);
            ConfirmAnswer answer = RoomsOperation.Confirm(editor, rooms, result, settings);
            string text = ProposalConfirm.ToText(answer);
            json.Prop("answer", text);
            WriteRoomsPlan(json, rooms, result, settings, meta, keepText);
            Dictionary<string, double> counts = new Dictionary<string, double>
            {
                { "rooms", rooms.Count(r => !r.IsShaft) }, { "shafts", rooms.Count(r => r.IsShaft) }
            };
            if (answer != ConfirmAnswer.Yes)
            {
                log.Add("\nNothing was written.");
                log.Write(json);
                hub.Succeed(work, json.EndObject().ToString(), Outcome(text, counts));
                return;
            }

            int written;
            int erased;
            double[][] region = RegionOf(meta);
            RoomsOperation.Write(db, editor, rooms, settings, region, log.Add, out written, out erased);
            json.Name("written").BeginObject()
                .Prop("rooms", (long)written)
                .Prop("replaced_earlier", (long)erased)
                .Prop("layer", RoomsSettings.RoomLayer)
                .Prop("label_layer", RoomsSettings.TextLayer)
                .EndObject()
                .Prop("undo", Undo);
            log.Write(json);
            counts["written"] = written;
            counts["replaced"] = erased;
            hub.Succeed(work, json.EndObject().ToString(), Outcome(text, counts));
        }

        private static double[][] RegionOf(BridgeSnapshotMeta meta)
        {
            return meta.Box != null && meta.Box.Length == 4
                ? RoomsExchangeCore.RegionFromPoints(new List<double[]> { new[] { meta.Box[0], meta.Box[1] }, new[] { meta.Box[2], meta.Box[3] } })
                : null;
        }

        /// <summary>
        /// apply_rooms with review (phase C2 of docs/SIZING_REVIEW_PLAN.md): the rooms are written as drafts (this command's one
        /// undo group), the review window opens, and the request ends AT ONCE with answer review_open, which frees the queue
        /// while the user checks the rooms in CAD. How the review ends (Commit, Cancel, the drafts gone, the drawing closed) is
        /// recorded on the hub when it happens (ReportReviewEnd) and read with cad_result. A review that is still open in the
        /// drawing refuses a second one. In test mode the scripted answer or operations then run (ReviewTestDriver), after the
        /// request has answered, so the test sees review_open first and committed in cad_result.
        /// </summary>
        private static void ApplyRoomsReview(BridgeHub hub, BridgeWork work, Document document, BridgeSnapshotMeta meta, RoomsResult result,
            List<RoomItem> rooms, RoomsSettings settings, Messages log, bool keepText, BridgeJsonWriter json)
        {
            List<ObjectId> earlier = RoomsReviewSession.FindDrafts(document);
            if (earlier.Count > 0)
                throw new BridgeException(BridgeErrorCodes.Failed, string.Format(CultureInfo.InvariantCulture,
                    "A room review is still open in this drawing ({0} drafts on {1}). Nothing was written. Ask the user to Commit or " +
                    "Cancel it in the review window (HVACREVIEW reopens the window), then call again.",
                    earlier.Count, RoomsSettings.DraftLayer));

            int drafts = RoomsOperation.WriteDrafts(document, rooms, result, settings, RegionOf(meta), log.Add);
            string windowError = null;
            try
            {
                RoomsOperation.OpenReviewWindow(document, log.Add);
            }
            catch (System.Exception ex)
            {
                windowError = ex.Message;
                log.Add("\nHVACROOMS: the review window could not be opened (" + ex.Message + "); the drafts stay on " +
                    RoomsSettings.DraftLayer + ", HVACREVIEW opens the window.");
            }

            ReviewApp app = ReviewApp.Instance;
            int flagged = app.Session == null ? 0 : app.Session.Model.Rooms.Count(r => app.Session.Model.FlagsOf(r).Count > 0);
            string id = work.Id;
            string tool = work.Tool.Name;
            app.Watch(document, end => ReportReviewEnd(hub, id, tool, end));
            ReviewKinds[id] = RoomsReviewKind;

            json.Prop("answer", BridgeReviewStates.Open)
                .Prop("review_id", id)
                .Prop("drafts", (long)drafts)
                .Prop("flagged_rows", (long)flagged)
                .Prop("layer", RoomsSettings.DraftLayer)
                .Prop("window", app.HostKind);
            if (windowError != null)
                json.Prop("window_error", windowError);
            json.Prop("message", "The room review is open in CAD: the user checks the rooms (names, room / shaft, outlines) and presses " +
                "Commit or Cancel there. Nothing is written as rooms until Commit. Do not call the next step; ask the user, then " +
                "read the end with cad_result(" + id + ").");
            WriteRoomsPlan(json, rooms, result, settings, meta, keepText);
            log.Write(json);
            Dictionary<string, double> counts = new Dictionary<string, double>
            {
                { "rooms", rooms.Count(r => !r.IsShaft) }, { "shafts", rooms.Count(r => r.IsShaft) }, { "drafts", drafts }
            };
            hub.SucceedReview(work, json.EndObject().ToString(), Outcome(BridgeReviewStates.Open, counts));
            ReviewTestDriver.Run(document, log.Add);
        }

        /// <summary>
        /// apply_rooms with reopen (plan V4 of docs/REVIEW_REOPEN_PLAN.md): the committed rooms (HVAC-ROOM with HVACAI_ROOM) of the
        /// pickfirst set move in place to the draft layer (RoomsWriter.ReopenRooms, as HVACREVIEW does) and the review window opens
        /// exactly as for apply_rooms with review; no snapshot, no arch_rooms.py. The request answers review_open at once.
        /// </summary>
        private static void ApplyRoomsReopen(BridgeHub hub, BridgeWork work, Document document, BridgeSelection selection,
            BridgeApplyRoomsArgs args, Messages log)
        {
            List<ObjectId> earlier = RoomsReviewSession.FindDrafts(document);
            if (earlier.Count > 0)
                throw new BridgeException(BridgeErrorCodes.Failed, string.Format(CultureInfo.InvariantCulture,
                    "A room review is still open in this drawing ({0} drafts on {1}). Nothing was changed. Ask the user to Commit or " +
                    "Cancel it in the review window (HVACREVIEW reopens the window), then call again.",
                    earlier.Count, RoomsSettings.DraftLayer));

            List<ObjectId> committed = selection == null || selection.Ids == null
                ? new List<ObjectId>()
                : HvacReviewCommands.CommittedRooms(document.Database, Live(selection));
            if (committed.Count == 0)
                throw new BridgeException(BridgeErrorCodes.Failed, "Select committed rooms (HVAC-ROOM) in CAD first: none of the selected " +
                    "objects is a closed polyline on " + RoomsSettings.RoomLayer + " with " + RoomsSettings.XDataApp + " data. Nothing was changed.");

            RoomsSettings settings = RoomsSettingsStore.Load();
            if (args.TextHeight.HasValue)
                settings.TextHeight = args.TextHeight.Value;
            int drafts = RoomsWriter.ReopenRooms(document.Database, committed, settings.TextHeight, args.FloorGapMm ?? 0);
            log.Add(string.Format(CultureInfo.InvariantCulture, "\nAI bridge, apply_rooms: {0} committed rooms reopened as drafts on {1}.",
                drafts, RoomsSettings.DraftLayer));
            string windowError = null;
            try
            {
                RoomsOperation.OpenReviewWindow(document, log.Add);
            }
            catch (System.Exception ex)
            {
                windowError = ex.Message;
                log.Add("\nHVACREVIEW: the review window could not be opened (" + ex.Message + "); the drafts stay on " +
                    RoomsSettings.DraftLayer + ", HVACREVIEW opens the window.");
            }

            ReviewApp app = ReviewApp.Instance;
            string id = work.Id;
            string tool = work.Tool.Name;
            app.Watch(document, end => ReportReviewEnd(hub, id, tool, end));
            ReviewKinds[id] = RoomsReviewKind;

            BridgeJsonWriter json = new BridgeJsonWriter().BeginObject()
                .Prop("answer", BridgeReviewStates.Open)
                .Prop("review_id", id)
                .Prop("drafts", (long)drafts)
                .Prop("reopened", (long)drafts)
                .Prop("layer", RoomsSettings.DraftLayer)
                .Prop("window", app.HostKind);
            if (windowError != null)
                json.Prop("window_error", windowError);
            json.Prop("message", "The committed rooms are reopened in the review window in CAD: the user checks them and presses " +
                "Commit or Cancel there (Cancel restores them). Do not call the next step; ask the user, then read the end with cad_result(" +
                id + ").");
            log.Write(json);
            hub.SucceedReview(work, json.EndObject().ToString(), Outcome(BridgeReviewStates.Open,
                new Dictionary<string, double> { { "drafts", drafts } }));
            ReviewTestDriver.Run(document, log.Add);
        }

        /// <summary>The late end of a review that a request opened: what cad_result reads and the request log gets (event review_end).</summary>
        internal static void ReportReviewEnd(BridgeHub hub, string id, string tool, ReviewEnd end)
        {
            BridgeJsonWriter json = new BridgeJsonWriter().BeginObject();
            Dictionary<string, double> counts = new Dictionary<string, double>();
            switch (end.State)
            {
                case ReviewEnd.Committed:
                    json.Name("written").BeginObject()
                        .Prop("rooms", (long)end.Written)
                        .Prop("replaced_earlier", (long)end.Replaced)
                        .Prop("layer", RoomsSettings.RoomLayer)
                        .Prop("label_layer", RoomsSettings.TextLayer)
                        .EndObject()
                        .Prop("left_as_drafts", (long)end.Left)
                        .Prop("undo", Undo);
                    counts["written"] = end.Written;
                    counts["replaced"] = end.Replaced;
                    break;
                case ReviewEnd.Cancelled:
                    json.Prop("drafts_erased", (long)end.Erased);
                    counts["drafts_erased"] = end.Erased;
                    break;
                default:
                    json.Prop("reason", end.Reason ?? "the review ended without Commit or Cancel");
                    break;
            }

            hub.EndReview(id, tool, end.State, json.EndObject().ToString(), new BridgeOutcome { Answer = end.State, Counts = counts });
        }

        // ---- propose_load_units (phase D2 of docs/SIZING_REVIEW_PLAN.md) -----------------------------------------

        /// <summary>
        /// HVACLOADUNITS on the selected room outlines, through the review window as propose_rooms does since C2: heat_load.py runs in
        /// the add-in (as the command does), the loads and units are written as DRAFTS (this command's one undo group), the window
        /// opens and the request ends AT ONCE with answer review_open (the queue is free while the user reviews). Commit / Cancel /
        /// the drafts gone / the drawing closed / HVACLOADUNITS Discard are recorded when they happen (ReportLoadUnitsEnd) and read
        /// with cad_result. Settings: the remembered ones of HVACLOAD / HVACPLACEUNITS with the AI's fields over them, never saved.
        /// A review of loads and units that is still open in the drawing refuses a second one.
        /// </summary>
        internal static void ProposeLoadUnits(BridgeHub hub, BridgeWork work, Document document, BridgeSelection selection)
        {
            BridgeLoadUnitsArgs args = work.ArgsAs<BridgeLoadUnitsArgs>();
            Database db = document.Database;
            Messages log = new Messages(document.Editor);
            string problem = null;
            LoadUnitsEnvironment environment = LoadUnitsEnvironment.Resolve(text =>
            {
                problem = (problem ?? "") + text;
                log.Add(text);
            });
            if (environment == null)
                throw new BridgeException(BridgeErrorCodes.Failed, "HVACLOADUNITS cannot start:" + (problem ?? " python.exe or heat_load.py was not found.").Trim() +
                    " Nothing was written.");
            if (args.SafetyFactor.HasValue)
                environment.Load.SafetyFactor = args.SafetyFactor.Value;
            string error;
            UnitSettings unitSettings = UnitSettingsFor(environment.Units ?? new UnitSettings(), args.ToUnitsArgs(), out error);
            if (unitSettings == null)
                throw new BridgeException(BridgeErrorCodes.BadArgs, error);
            environment.Units = unitSettings;
            Dictionary<string, RoomUnitOverride> overrides = RoomOverridesFor(args.Rooms, unitSettings, out error);
            if (overrides == null)
                throw new BridgeException(BridgeErrorCodes.BadArgs, error);

            List<ObjectId> draftRooms;
            List<ObjectId> draftUnits;
            LoadUnitsSession.FindDrafts(document, out draftRooms, out draftUnits);
            if (draftRooms.Count > 0)
                throw new BridgeException(BridgeErrorCodes.Failed, string.Format(CultureInfo.InvariantCulture,
                    "A loads and units review is still open in this drawing ({0} rooms with {1} draft units). Nothing was written. Ask the " +
                    "user to Commit or Cancel it in the review window (HVACLOADUNITS reopens the window), then call again.",
                    draftRooms.Count, draftUnits.Count));
            if (draftUnits.Count > 0)
                LoadUnitsSession.Discard(document, new List<ObjectId>(), draftUnits);

            List<LoadRoomRef> rooms = LoadOperation.ReadRooms(db, Live(selection));
            if (rooms.Count == 0)
            {
                string data = new BridgeJsonWriter().BeginObject()
                    .Prop("answer", "nothing_to_do")
                    .Prop("message", string.Format(CultureInfo.InvariantCulture,
                        "None of the {0} selected objects is a room outline ({1} with {2} data). Run propose_rooms first (and Commit), " +
                        "or ask the user to select the rooms. Nothing was written.", selection.Ids.Length, UnitSettings.RoomLayer, UnitSettings.RoomApp))
                    .Prop("selected", (long)selection.Ids.Length)
                    .EndObject().ToString();
                hub.Succeed(work, data, Outcome("nothing_to_do", new Dictionary<string, double> { { "rooms", 0 } }));
                return;
            }

            log.Add("\nAI bridge, propose_load_units:");
            int drafts = LoadUnitsOperation.Begin(document, rooms, environment, log.Add);
            if (drafts < 0)
                throw new BridgeException(BridgeErrorCodes.Failed, "heat_load.py failed on the selected rooms. Nothing was written (see the command line).");

            string windowError = null;
            try
            {
                LoadUnitsOperation.OpenWindow(document, environment, log.Add);
            }
            catch (System.Exception ex)
            {
                windowError = ex.Message;
                log.Add("\nHVACLOADUNITS: the review window could not be opened (" + ex.Message + "); the drafts stay in the drawing, " +
                    "HVACLOADUNITS continues the review.");
            }

            LoadUnitsApp app = LoadUnitsApp.Instance;
            LoadUnitsModel model = app.Session == null ? null : app.Session.Model;
            List<string> notFound = new List<string>();
            List<string> refused = new List<string>();
            if (model != null && overrides.Count > 0)
            {
                ApplyRoomOverrides(app, overrides, log.Add, notFound, refused);
                model = app.Session == null ? null : app.Session.Model;
            }

            string id = work.Id;
            string tool = work.Tool.Name;
            app.Watch(document, end => ReportLoadUnitsEnd(hub, id, tool, end));
            ReviewKinds[id] = LoadUnitsReviewKind;

            bool keepText = BridgeReadJson.KeepsText(work.Privacy);
            int flagged = model == null ? 0 : model.Rows.Count(r => model.FlagsOf(r).Count > 0);
            BridgeJsonWriter json = new BridgeJsonWriter().BeginObject()
                .Prop("answer", BridgeReviewStates.Open)
                .Prop("review_id", id)
                .Prop("kind", "load_units")
                .Prop("rooms", (long)(model == null ? rooms.Count : model.Rows.Count))
                .Prop("cooled", (long)(model == null ? 0 : model.Rows.Count(r => r.Cooled)))
                .Prop("drafts", (long)drafts)
                .Prop("total_kw", model == null ? 0.0 : Math.Round(model.TotalKw, 3))
                .Prop("safety_factor", environment.Load.SafetyFactor)
                .Prop("flagged_rows", (long)flagged)
                .Prop("table_is_placeholder", model == null || model.Placeholder)
                .Prop("layer", UnitSettings.UnitLayer)
                .Prop("window", app.HostKind);
            if (windowError != null)
                json.Prop("window_error", windowError);
            json.Prop("message", "The loads and units review is open in CAD: the user checks the room types, W/m2, the unit models and numbers " +
                "(and may move units), then presses Commit or Cancel there. Nothing is written as loads or placed units until Commit; the W/m2 " +
                "values are PLACEHOLDERS. Do not call propose_routes or another step; ask the user, then read the end with cad_result(" + id + ").");
            json.Name("settings").BeginObject()
                .Prop("family", UnitCatalog.Find(environment.Units.Family).Name)
                .Prop("max_units", (long)environment.Units.MaxUnitsPerRoom)
                .Prop("clearance", environment.Units.Clearance)
                .Prop("wall_mm", environment.Units.WallMm)
                .Prop("gap_along_mm", environment.Units.GapAlongMm)
                .Prop("gap_across_mm", environment.Units.GapAcrossMm)
                .Prop("rows", (long)environment.Units.Rows)
                .Prop("row_facing", UnitSpacing.NormalizeFacing(environment.Units.RowFacing) ?? UnitSpacing.FacingSame)
                .Prop("tolerance_pct", Math.Round(environment.Units.Tolerance * 100.0, 3));
            // B2 (docs/UNIT_BACKGAP_PLAN.md): the back gap only when set, so the echo without it stays as before
            if (environment.Units.GapBackMm > 0)
                json.Prop("gap_back_mm", environment.Units.GapBackMm);
            json.EndObject()
                .Name("items").BeginArray();
            if (model != null)
                WriteLoadUnitsRows(json, model, model.Rows, keepText);
            json.EndArray();
            WriteTexts(json, "rooms_not_found", notFound);
            WriteTexts(json, "room_options_refused", refused);
            log.Write(json);
            Dictionary<string, double> counts = new Dictionary<string, double>
            {
                { "rooms", model == null ? rooms.Count : model.Rows.Count }, { "drafts", drafts }
            };
            hub.SucceedReview(work, json.EndObject().ToString(), Outcome(BridgeReviewStates.Open, counts));
            LoadUnitsTestDriver.Run(document, log.Add);
        }

        /// <summary>The rows of a loads and units review as the AI reads them (propose_load_units, review_read, review_edit).</summary>
        private static void WriteLoadUnitsRows(BridgeJsonWriter json, LoadUnitsModel model, IEnumerable<LoadUnitsRow> rows, bool keepText)
        {
            foreach (LoadUnitsRow row in rows.Take(MaxRows))
            {
                json.BeginObject().Prop("id", row.Id).Prop("floor", (long)row.Floor).Prop("type", row.Type).Prop("cooled", row.Cooled)
                    .Prop("area_m2", Math.Round(row.AreaM2, 2)).Prop("w_per_m2", row.WPerM2).Prop("load_kw", Math.Round(row.LoadKw, 3))
                    .Prop("units", (long)row.Units.Count);
                if (row.Choice != null)
                    json.Prop("model", row.Choice.Model.BlockName).Prop("unit_kw", Math.Round(row.Choice.Model.Kw, 3));
                double? kwTotal = row.UnitKwTotal;   // part C of docs/UNIT_BACKGAP_PLAN.md: model kW x number of units
                if (kwTotal.HasValue)
                    json.Prop("unit_kw_total", Math.Round(kwTotal.Value, 3));
                json.Prop("family", model.FamilyOf(row).Name);
                if (row.WOverride.HasValue)
                    json.Prop("w_by_user", true);
                if (row.Pinned)
                {
                    UnitModel pinned = model.ModelOf(row.PinIndex, model.FamilyOf(row));
                    if (pinned != null)
                        json.Prop("pinned_kw", Math.Round(pinned.Kw, 3));
                    if (row.PinCount > 0)
                        json.Prop("pinned_units", (long)row.PinCount);
                }

                if (row.Skipped)
                    json.Prop("skipped", true);
                if (!string.IsNullOrEmpty(row.Variant))
                    json.Prop("variant", row.Variant);
                // S4a: the variants set_variant accepts for this row (assembly families, model known, library loaded)
                List<string> variants = model.VariantsFor(row);
                if (variants != null)
                {
                    json.Name("variants").BeginArray();
                    foreach (string variant in variants)
                        json.String(variant);
                    json.EndArray();
                }

                if (row.FlexMm > 0)
                    json.Prop("flex_mm", row.FlexMm);
                if (row.OffsetMm.HasValue)
                    json.Prop("offset_mm", row.OffsetMm.Value);
                if (row.ReachMm > 0)
                    json.Prop("reach_mm", row.ReachMm);
                if (row.WallMm.HasValue)
                    json.Prop("wall_mm", row.WallMm.Value);
                if (row.GapAlongMm.HasValue)
                    json.Prop("gap_along_mm", row.GapAlongMm.Value);
                if (row.GapAcrossMm.HasValue)
                    json.Prop("gap_across_mm", row.GapAcrossMm.Value);
                if (row.Rows.HasValue)
                    json.Prop("rows", (long)row.Rows.Value);
                if (row.RowFacing != null)
                    json.Prop("row_facing", row.RowFacing);
                if (row.GapBackMm.HasValue)
                    json.Prop("gap_back_mm", row.GapBackMm.Value);
                string flags = model.FlagTextOf(row);
                if (flags.Length > 0)
                    json.Prop("flags", flags);
                if (keepText && !string.IsNullOrWhiteSpace(row.Name))
                    json.Prop("name", row.Name);
                json.EndObject();
            }
        }

        /// <summary>
        /// U5: the AI's family / variant / flexible duct length per room, as the review's own operations (set_family, set_variant, set_flex), in command
        /// context. Plan P1 adds the room type, W/m2, model (kW) and number of units and the wall offset (set_type, set_wm2, set_model, set_offset), plan P3
        /// the unit to supply diffuser distance (set_reach), in an order where each one reads the row as the one before left it (type before W/m2, family
        /// before model).
        /// </summary>
        private static void ApplyRoomOverrides(LoadUnitsApp app, Dictionary<string, RoomUnitOverride> overrides, Action<string> log,
            List<string> notFound, List<string> refused)
        {
            foreach (KeyValuePair<string, RoomUnitOverride> pair in overrides)
            {
                LoadUnitsRow row = app.Session.Model.Find(pair.Key);
                if (row == null)
                {
                    notFound.Add(pair.Key);
                    continue;
                }

                RoomUnitOverride own = pair.Value;
                List<LoadUnitsOp> ops = new List<LoadUnitsOp>();
                if (own.Type != null)
                    ops.Add(new LoadUnitsOp { Op = "set_type", Id = row.Key, Type = own.Type });
                if (own.WPerM2.HasValue)
                    ops.Add(new LoadUnitsOp { Op = "set_wm2", Id = row.Key, Value = own.WPerM2 });
                if (own.Family != null)
                    ops.Add(new LoadUnitsOp { Op = "set_family", Id = row.Key, Family = own.Family });
                if (own.ModelKw.HasValue || own.Units > 0)
                    ops.Add(new LoadUnitsOp { Op = "set_model", Id = row.Key, Model = own.ModelKw, Count = own.Units });
                if (own.Variant != null)
                    ops.Add(new LoadUnitsOp { Op = "set_variant", Id = row.Key, Variant = own.Variant });
                if (own.FlexMm > 0)
                    ops.Add(new LoadUnitsOp { Op = "set_flex", Id = row.Key, Value = own.FlexMm });
                if (own.OffsetMm.HasValue)
                    ops.Add(new LoadUnitsOp { Op = "set_offset", Id = row.Key, Value = own.OffsetMm });
                if (own.ReachMm > 0)
                    ops.Add(new LoadUnitsOp { Op = "set_reach", Id = row.Key, Value = own.ReachMm });
                // plan S4: the spacing of the room (the project's / the room type's value where a room does not give one)
                if (own.WallMm.HasValue)
                    ops.Add(new LoadUnitsOp { Op = "set_wall", Id = row.Key, Value = own.WallMm });
                if (own.GapAlongMm.HasValue)
                    ops.Add(new LoadUnitsOp { Op = "set_gap_along", Id = row.Key, Value = own.GapAlongMm });
                if (own.GapAcrossMm.HasValue)
                    ops.Add(new LoadUnitsOp { Op = "set_gap_across", Id = row.Key, Value = own.GapAcrossMm });
                if (own.Rows.HasValue)
                    ops.Add(new LoadUnitsOp { Op = "set_rows", Id = row.Key, Value = own.Rows });
                if (own.RowFacing != null)
                    ops.Add(new LoadUnitsOp { Op = "set_facing", Id = row.Key, Facing = own.RowFacing });
                if (own.GapBackMm.HasValue)
                    ops.Add(new LoadUnitsOp { Op = "set_gap_back", Id = row.Key, Value = own.GapBackMm });
                foreach (LoadUnitsOp op in ops)
                {
                    string error = RunLoadUnitsOp(app, op, log);
                    if (error != null)
                        refused.Add(pair.Key + ": " + error);
                }
            }
        }

        /// <summary>
        /// One operation of the loads and units review, as the window runs it (LoadUnitsApp.Edit: plan, then the write of HVACREVIEWDO's queue run at
        /// once inside this command, then the window refreshed). Returns null, or why it was refused.
        /// </summary>
        private static string RunLoadUnitsOp(LoadUnitsApp app, LoadUnitsOp op, Action<string> log)
        {
            if (app.Session == null)
                return "the review has ended";
            string error;
            if (app.Session.Model.Plan(op, out error) == null)
                return error;
            bool before = ReviewActions.Inline;
            ReviewActions.Inline = true;
            try
            {
                return app.Edit(op) ? null : "refused by the review window";
            }
            finally
            {
                ReviewActions.Inline = before;
            }
        }

        /// <summary>The late end of a loads and units review that a request opened: what cad_result reads and the request log gets (event review_end).</summary>
        internal static void ReportLoadUnitsEnd(BridgeHub hub, string id, string tool, ReviewEnd end)
        {
            BridgeJsonWriter json = new BridgeJsonWriter().BeginObject().Prop("kind", "load_units");
            Dictionary<string, double> counts = new Dictionary<string, double>();
            switch (end.State)
            {
                case ReviewEnd.Committed:
                    json.Name("written").BeginObject()
                        .Prop("rooms", (long)end.Written)
                        .Prop("units", (long)end.Units)
                        .Prop("replaced_earlier", (long)end.Replaced)
                        .Prop("total_kw", Math.Round(end.TotalKw, 3))
                        .Prop("skipped_rooms", (long)end.Skipped)
                        .Prop("unit_layer", UnitSettings.UnitLayer);
                    if (!string.IsNullOrEmpty(end.Csv))
                        json.Prop("csv_file", end.Csv);
                    json.EndObject().Prop("undo", Undo);
                    counts["rooms"] = end.Written;
                    counts["units"] = end.Units;
                    counts["replaced"] = end.Replaced;
                    break;
                case ReviewEnd.Cancelled:
                    json.Prop("drafts_erased", (long)end.Erased);
                    counts["drafts_erased"] = end.Erased;
                    break;
                default:
                    json.Prop("reason", end.Reason ?? "the review ended without Commit or Cancel");
                    break;
            }

            hub.EndReview(id, tool, end.State, json.EndObject().ToString(), new BridgeOutcome { Answer = end.State, Counts = counts });
        }

        // ---- review_read / review_edit (plan P1 of docs/AI_EDIT_FLEX_PLAN.md) ------------------------------------

        private const string RoomsReviewKind = "rooms";
        private const string LoadUnitsReviewKind = "load_units";

        /// <summary>The kind of each review a request of this session opened (its id = the request id): rooms or load_units.</summary>
        private static readonly Dictionary<string, string> ReviewKinds = new Dictionary<string, string>(StringComparer.Ordinal);

        /// <summary>The review windows (kinds) with a live session on this drawing, however they were opened (cad_drawing_info review_windows).</summary>
        internal static List<string> OpenReviewWindows(Document document)
        {
            List<string> kinds = new List<string>();
            if (HasWindowSession(RoomsReviewKind, document))
                kinds.Add(RoomsReviewKind);
            if (HasWindowSession(LoadUnitsReviewKind, document))
                kinds.Add(LoadUnitsReviewKind);
            return kinds;
        }

        private static bool HasWindowSession(string kind, Document document)
        {
            Document reviewed = kind == RoomsReviewKind
                ? (ReviewApp.Instance.Session == null ? null : ReviewApp.Instance.Session.Document)
                : (LoadUnitsApp.Instance.Session == null ? null : LoadUnitsApp.Instance.Session.Document);
            return reviewed != null && reviewed == document;
        }

        /// <summary>
        /// review_id of a review_read / review_edit (plan P4). A real id is returned as it is. Omitted or "open" means the review window of
        /// <paramref name="kind"/> (or the only one) open in the active drawing: the id the hub already knows for it (opened by the AI), else the
        /// window the user opened by hand is registered under a new id and watched, so its end reaches cad_result like any other review.
        /// </summary>
        private static string ResolveReviewId(BridgeHub hub, BridgeWork work, string reviewId, string kind, Document document)
        {
            if (!BridgeProposalArgs.IsOpenAlias(reviewId))
                return reviewId;
            List<string> open = OpenReviewWindows(document);
            if (!string.IsNullOrEmpty(kind))
                open = open.Where(k => k == kind).ToList();
            if (open.Count == 0)
                throw new BridgeException(BridgeErrorCodes.Failed, "Khong co cua so review nao dang mo" + (string.IsNullOrEmpty(kind) ? "" : " (kind " + kind + ")") +
                    " trong ban ve hien hanh. / No review window is open in the active drawing: ask the user to open HVACROOMS / HVACREVIEW (rooms) " +
                    "or HVACLOADUNITS (loads and units), or use propose_rooms / propose_load_units. Nothing was changed.");
            if (open.Count > 1)
                throw new BridgeException(BridgeErrorCodes.Failed, "Both a rooms review and a loads and units review are open in the active drawing. " +
                    "Call again with kind = rooms or kind = load_units (ask the user which one to edit). Nothing was changed.");
            string found = open[0];
            foreach (KeyValuePair<string, string> known in ReviewKinds)
            {
                string state;
                string data;
                if (known.Value == found && hub.Queue.TryGetReview(known.Key, out state, out data) && state == BridgeReviewStates.Open)
                    return known.Key;
            }

            string id = "review-" + Guid.NewGuid().ToString("N").Substring(0, 8);
            string tool = "review_by_user";
            hub.Queue.SetReview(id, BridgeReviewStates.Open, new BridgeJsonWriter().BeginObject().Prop("kind", found).Prop("opened_by", "user").EndObject().ToString());
            ReviewKinds[id] = found;
            if (found == RoomsReviewKind)
                ReviewApp.Instance.Watch(document, end => ReportReviewEnd(hub, id, tool, end));
            else
                LoadUnitsApp.Instance.Watch(document, end => ReportLoadUnitsEnd(hub, id, tool, end));
            return id;
        }

        /// <summary>
        /// The review a review_read / review_edit names, if it is still open in this drawing: its kind, else a refusal that says how it ended
        /// (the states of cad_result) or why it cannot be reached.
        /// </summary>
        private static string OpenReviewKind(BridgeHub hub, string id, Document document)
        {
            string state;
            string data;
            string kind;
            if (!hub.Queue.TryGetReview(id, out state, out data) || !ReviewKinds.TryGetValue(id, out kind))
                throw new BridgeException(BridgeErrorCodes.Failed, "No review window was opened by the request " + id + " in this CAD session " +
                    "(the id is not a review_id of propose_rooms / propose_load_units, or CAD was restarted). Nothing was changed.");
            if (state != BridgeReviewStates.Open)
                throw new BridgeException(BridgeErrorCodes.Failed, "The review " + id + " has ended: " + state + " (as cad_result says). Nothing was " +
                    "changed; the review window and its drafts are gone.");
            Document reviewed = kind == RoomsReviewKind
                ? (ReviewApp.Instance.Session == null ? null : ReviewApp.Instance.Session.Document)
                : (LoadUnitsApp.Instance.Session == null ? null : LoadUnitsApp.Instance.Session.Document);
            if (reviewed == null)
                throw new BridgeException(BridgeErrorCodes.Failed, "The review " + id + " has no window session now (" +
                    (kind == RoomsReviewKind ? "HVACREVIEW" : "HVACLOADUNITS") + " reopens it). Nothing was changed; ask the user to reopen it.");
            if (reviewed != document)
                throw new BridgeException(BridgeErrorCodes.Failed, "The review " + id + " is open in another drawing; ask the user to make that " +
                    "drawing the active one. Nothing was changed.");
            return kind;
        }

        /// <summary>review_read: the rows, flags and summary of an open review (read tool: nothing is changed).</summary>
        internal static string ReviewRead(BridgeHub hub, BridgeWork work, Document document)
        {
            BridgeReviewReadArgs args = work.ArgsAs<BridgeReviewReadArgs>();
            args.ReviewId = ResolveReviewId(hub, work, args.ReviewId, args.Kind, document);
            string kind = OpenReviewKind(hub, args.ReviewId, document);
            if (kind == RoomsReviewKind)
                ReviewApp.Instance.RefreshIfDirty(true);
            else
                LoadUnitsApp.Instance.RefreshIfDirty(true);
            kind = OpenReviewKind(hub, args.ReviewId, document);   // a refresh that found the drafts gone ended the review
            BridgeJsonWriter json = new BridgeJsonWriter().BeginObject();
            WriteReview(json, args.ReviewId, kind, null, BridgeReadJson.KeepsText(work.Privacy));
            return json.EndObject().ToString();
        }

        /// <summary>
        /// review_edit: the operations of the review scripts, run in order through the window's own Edit (HVACREVIEWDO's queue, run at once in this
        /// command: one undo group for the call). A refused operation is reported and the others still run; commit / cancel were refused before.
        /// </summary>
        internal static void ReviewEdit(BridgeHub hub, BridgeWork work, Document document)
        {
            BridgeReviewEditArgs args = work.ArgsAs<BridgeReviewEditArgs>();
            args.ReviewId = ResolveReviewId(hub, work, args.ReviewId, args.Kind, document);
            string kind = OpenReviewKind(hub, args.ReviewId, document);
            string[] allowed = kind == RoomsReviewKind ? BridgeReviewOpArgs.RoomOps : BridgeReviewOpArgs.LoadUnitsOps;
            Messages log = new Messages(document.Editor);
            log.Add("\nAI bridge, review_edit (" + kind + "): " + args.Ops.Length.ToString(CultureInfo.InvariantCulture) + " operation(s).");
            List<string> touched = new List<string>();
            bool all = false;
            BridgeJsonWriter results = new BridgeJsonWriter().BeginArray();
            int applied = 0;
            foreach (BridgeReviewOpArgs item in args.Ops)
            {
                string name = item.Op.Trim().ToLowerInvariant();
                string error;
                if (Array.IndexOf(allowed, name) < 0)
                    error = "not an operation of the " + (kind == RoomsReviewKind ? "room" : "loads and units") + " review (" + string.Join(", ", allowed) + ")";
                else if (kind == RoomsReviewKind)
                    error = RunRoomsOp(new ReviewOp
                    {
                        Op = name, Id = item.Id, Name = item.Name, Kind = item.Kind ?? item.Type,
                        Index = item.Index ?? -1, X = item.X ?? double.NaN, Y = item.Y ?? double.NaN
                    });
                else
                    error = RunLoadUnitsOp(LoadUnitsApp.Instance, new LoadUnitsOp
                    {
                        Op = name, Id = item.Id, Type = item.Type, Value = item.Value, Index = item.Index ?? 0, Count = item.Count ?? 0, Model = item.Model,
                        Family = item.Family, Variant = item.Variant, X = item.X ?? double.NaN, Y = item.Y ?? double.NaN, Part = item.Part,
                        KeepDiffusers = item.KeepDiffusers == true, Facing = item.Facing
                    }, log.Add);
                results.BeginObject().Prop("op", name);
                if (item.Id != null)
                    results.Prop("id", item.Id);
                results.Prop("ok", error == null);
                if (error != null)
                    results.Prop("error", error);
                results.EndObject();
                if (error == null)
                    applied++;
                if (item.Id != null && !touched.Contains(item.Id, StringComparer.OrdinalIgnoreCase))
                    touched.Add(item.Id);
                all |= name == "set_safety";   // every row may change: the reply lists them all
            }

            results.EndArray();
            log.Add(string.Format(CultureInfo.InvariantCulture, "\nAI bridge, review_edit: {0} of {1} operation(s) applied.", applied, args.Ops.Length));
            BridgeJsonWriter json = new BridgeJsonWriter().BeginObject()
                .Prop("answer", applied > 0 ? "edited" : "nothing_to_do")
                .Prop("applied", (long)applied)
                .Prop("refused", (long)(args.Ops.Length - applied))
                .PropRaw("results", results.ToString());
            bool open = true;
            try
            {
                OpenReviewKind(hub, args.ReviewId, document);
            }
            catch (BridgeException)
            {
                open = false;   // the edits ended the review (every row deleted)
            }

            if (open)
                WriteReview(json, args.ReviewId, kind, all ? null : touched, BridgeReadJson.KeepsText(work.Privacy));
            else
                json.Prop("review_id", args.ReviewId).Prop("state", "ended");
            if (applied > 0)
                json.Prop("undo", Undo);
            log.Write(json);
            hub.Succeed(work, json.EndObject().ToString(), Outcome(applied > 0 ? "edited" : "nothing_to_do",
                new Dictionary<string, double> { { "applied", applied }, { "refused", args.Ops.Length - applied } }));
        }

        /// <summary>One operation of the room review, as the window runs it (ReviewApp.Edit with HVACREVIEWDO's queue run at once in this command).</summary>
        private static string RunRoomsOp(ReviewOp op)
        {
            ReviewApp app = ReviewApp.Instance;
            if (app.Session == null)
                return "the review has ended";
            string error;
            if (app.Session.Model.Plan(op, out error) == null)
                return error;
            bool before = ReviewActions.Inline;
            ReviewActions.Inline = true;
            try
            {
                return app.Edit(op) ? null : "refused by the review window";
            }
            finally
            {
                ReviewActions.Inline = before;
            }
        }

        /// <summary>The state of an open review for the AI: summary and rows (all, or only <paramref name="only"/>: ids of the rows an edit touched).</summary>
        private static void WriteReview(BridgeJsonWriter json, string id, string kind, List<string> only, bool keepText)
        {
            json.Prop("review_id", id).Prop("kind", kind).Prop("state", BridgeReviewStates.Open);
            if (kind == RoomsReviewKind)
            {
                ReviewModel model = ReviewApp.Instance.Session.Model;
                json.Prop("summary", model.Summary())
                    .Prop("rooms", (long)model.RoomCount)
                    .Prop("shafts", (long)model.ShaftCount)
                    .Prop("total_area_m2", Math.Round(model.TotalAreaM2, 2))
                    .Name("rows").BeginArray();
                foreach (DraftRoom room in model.Rooms.Where(r => only == null || only.Contains(r.Id, StringComparer.OrdinalIgnoreCase)).Take(MaxRows))
                {
                    json.BeginObject().Prop("id", room.Id).Prop("floor", (long)room.Floor).Prop("kind", room.IsShaft ? "shaft" : "room")
                        .Prop("area_m2", room.AreaM2).Prop("source", room.Source);
                    if (keepText && !string.IsNullOrWhiteSpace(room.Name))
                        json.Prop("name", room.Name);
                    string flags = model.FlagTextOf(room);
                    if (flags.Length > 0)
                        json.Prop("flags", flags);
                    json.Name("vertices").BeginArray();
                    foreach (double[] point in room.Polygon.Take(64))
                        json.Numbers(Math.Round(point[0], 1), Math.Round(point[1], 1));
                    json.EndArray().EndObject();
                }

                json.EndArray();
                if (model.FloorWarnings.Count > 0)
                    WriteTexts(json, "floor_warnings", model.FloorWarnings.ToArray());
                return;
            }

            LoadUnitsModel units = LoadUnitsApp.Instance.Session.Model;
            json.Prop("summary", units.Summary())
                .Prop("safety_factor", units.Safety)
                .Prop("total_kw", Math.Round(units.TotalKw, 3))
                .Prop("units", (long)units.UnitCount)
                .Prop("family", units.Family.Name)
                .Prop("models_kw", UnitCatalog.KwListText(units.Family))
                .Prop("table_is_placeholder", units.Placeholder)
                .Name("rows").BeginArray();
            WriteLoadUnitsRows(json, units, units.Rows.Where(r => only == null || only.Contains(r.Id, StringComparer.OrdinalIgnoreCase)), keepText);
            json.EndArray();
        }

        // ---- test_review (test mode) ---------------------------------------------------------------------------

        /// <summary>
        /// Test mode: ends the open review as the user would. commit / cancel press the window's buttons (the session when the host
        /// has no window); erase erases every draft (E or U), then lets the window notice it, so that the review ends as abandoned.
        /// </summary>
        internal static void TestReview(BridgeHub hub, BridgeWork work, Document document)
        {
            BridgeTestReviewArgs testArgs = work.ArgsAs<BridgeTestReviewArgs>();
            string action = testArgs.Action;
            if (testArgs.IsLoadUnits)
            {
                TestLoadUnitsReview(hub, work, document, action);
                return;
            }

            ReviewApp app = ReviewApp.Instance;
            int erased = 0;
            if (action == "erase")
            {
                erased = RoomsReviewSession.EraseObjects(document, RoomsReviewSession.FindDrafts(document));
                app.PollWatched(true);
            }
            else
            {
                if (app.Session == null)
                    throw new BridgeException(BridgeErrorCodes.Failed, "No room review is open in this drawing.");
                ReviewTestDriver.EndNow(app, action == "commit");
            }

            hub.Succeed(work, new BridgeJsonWriter().BeginObject().Prop("action", action).Prop("erased", (long)erased).EndObject().ToString(),
                Outcome(action, new Dictionary<string, double> { { "erased", erased } }));
        }

        /// <summary>test_review with kind load_units: Commit / Cancel pressed through the window's controls, or the drafts erased (E / U).</summary>
        private static void TestLoadUnitsReview(BridgeHub hub, BridgeWork work, Document document, string action)
        {
            LoadUnitsApp app = LoadUnitsApp.Instance;
            int erased = 0;
            if (action == "erase")
            {
                List<ObjectId> draftRooms;
                List<ObjectId> draftUnits;
                LoadUnitsSession.FindDrafts(document, out draftRooms, out draftUnits);
                erased = LoadUnitsSession.Discard(document, draftRooms, draftUnits);
                app.PollWatched(true);
            }
            else
            {
                if (app.Session == null)
                    throw new BridgeException(BridgeErrorCodes.Failed, "No loads and units review is open in this drawing.");
                LoadUnitsTestDriver.EndNow(app, action == "commit");
            }

            hub.Succeed(work, new BridgeJsonWriter().BeginObject().Prop("action", action).Prop("erased", (long)erased).EndObject().ToString(),
                Outcome(action, new Dictionary<string, double> { { "erased", erased } }));
        }

        private static void WriteRoomsPlan(BridgeJsonWriter json, List<RoomItem> rooms, RoomsResult result, RoomsSettings settings,
            BridgeSnapshotMeta meta, bool keepText)
        {
            json.Prop("snapshot_objects", (long)meta.Objects)
                .Prop("rooms", (long)rooms.Count(r => !r.IsShaft))
                .Prop("shafts", (long)rooms.Count(r => r.IsShaft))
                .Prop("total_area_m2", Math.Round(rooms.Sum(r => r.AreaM2), 2))
                .Prop("openings_closed", (long)(result.Stats != null ? result.Stats.Bridges : 0))
                .Name("settings").BeginObject().Prop("text_height", settings.TextHeight).EndObject()
                .Name("items").BeginArray();
            foreach (RoomItem room in rooms.Take(MaxRows))
            {
                json.BeginObject().Prop("id", room.Id).Prop("kind", room.Kind).Prop("area_m2", Math.Round(room.AreaM2, 2));
                if (keepText && !string.IsNullOrWhiteSpace(room.Name))
                    json.Prop("name", room.Name);
                json.EndObject();
            }

            json.EndArray();
            WriteTexts(json, "warnings", result.Warnings);
        }

        // ---- apply_loads --------------------------------------------------------------------------------------

        internal static void ApplyLoads(BridgeHub hub, BridgeWork work, Document document)
        {
            BridgeApplyLoadsArgs args = work.ArgsAs<BridgeApplyLoadsArgs>();
            Database db = document.Database;
            Editor editor = document.Editor;
            Messages log = new Messages(editor);
            string folder;
            string resultPath;
            BridgeSnapshotMeta meta = OpenSnapshot(document, args.Snapshot, args.ResultFile, "apply_loads", "propose_loads",
                out folder, out resultPath);
            string text = File.ReadAllText(resultPath, Encoding.UTF8);
            LoadResult result = LoadCore.ParseResult(text);
            if (!result.IsOk)
                throw new BridgeException(BridgeErrorCodes.Failed, "heat_load.py reported an error: " + result.Message);
            string[] handles = BridgeJson.FromJson<BridgeLoadsHandles>(text).Handles ?? new string[0];
            if (handles.Length != result.Rooms.Length)
                throw new BridgeException(BridgeErrorCodes.BadArgs, string.Format(CultureInfo.InvariantCulture,
                    "{0} has {1} rooms but {2} handles.", args.ResultFile, result.Rooms.Length, handles.Length));

            // The rooms by handle; a room erased or changed since the snapshot is left out (counted as missing).
            List<LoadRoomRef> rooms = new List<LoadRoomRef>();
            List<LoadRoomOut> rows = new List<LoadRoomOut>();
            int missing = 0;
            using (Transaction transaction = db.TransactionManager.StartOpenCloseTransaction())
            {
                for (int i = 0; i < handles.Length; i++)
                {
                    ObjectId id = IdOf(db, handles[i]);
                    LoadRoomRef room = id.IsNull || id.IsErased ? null : LoadWriter.ReadRoom(transaction, id);
                    if (room == null || !string.Equals(room.Id ?? "", result.Rooms[i].Id ?? "", StringComparison.Ordinal))
                    {
                        missing++;
                        continue;
                    }

                    rooms.Add(room);
                    rows.Add(result.Rooms[i]);
                }

                transaction.Commit();
            }

            if (missing > 0)
            {
                result.Rooms = rows.ToArray();
                result.TotalKw = Math.Round(rows.Sum(r => r.LoadKw), 4, MidpointRounding.AwayFromZero);
            }

            bool keepText = BridgeReadJson.KeepsText(work.Privacy);
            log.Add(string.Format(CultureInfo.InvariantCulture, "\nAI bridge, apply_loads: {0} rooms (safety factor {1:0.###}; the W/m2 table holds PLACEHOLDER values).",
                rooms.Count, result.SafetyFactor));
            BridgeJsonWriter json = new BridgeJsonWriter().BeginObject();
            if (rooms.Count == 0)
            {
                json.Prop("answer", "nothing_to_do")
                    .Prop("message", "None of the rooms of the snapshot is still a room outline in the drawing; nothing was written.");
                WriteLoadsPlan(json, result, missing, keepText);
                log.Write(json);
                hub.Succeed(work, json.EndObject().ToString(), Outcome("nothing_to_do", new Dictionary<string, double> { { "rooms", 0 }, { "missing", missing } }));
                return;
            }

            foreach (string warning in result.Warnings)
                log.Add("\nWarning: " + warning);
            log.Add(LoadsTable(result));
            hub.Progress(work, BridgeStages.WaitingYesNo);
            ConfirmAnswer answer = ConfirmLoads(editor, db, rooms, result);
            string answerText = ProposalConfirm.ToText(answer);
            json.Prop("answer", answerText);
            WriteLoadsPlan(json, result, missing, keepText);
            Dictionary<string, double> counts = new Dictionary<string, double>
            {
                { "rooms", rooms.Count }, { "total_kw", Math.Round(result.TotalKw, 3) }, { "missing", missing }
            };
            if (answer != ConfirmAnswer.Yes)
            {
                log.Add("\nNothing was written.");
                log.Write(json);
                hub.Succeed(work, json.EndObject().ToString(), Outcome(answerText, counts));
                return;
            }

            int labels;
            string csvPath;
            int tagged = LoadOperation.Write(db, editor, rooms, result, folder, log.Add, out labels, out csvPath);
            json.Name("written").BeginObject()
                .Prop("rooms_tagged", (long)tagged)
                .Prop("labels_updated", (long)labels)
                .EndObject();
            if (keepText)
                json.Prop("csv_path", csvPath);
            json.Prop("csv_file", Path.GetFileName(csvPath)).Prop("undo", Undo);
            log.Write(json);
            counts["tagged"] = tagged;
            hub.Succeed(work, json.EndObject().ToString(), Outcome(answerText, counts));
        }

        private static ObjectId IdOf(Database db, string handle)
        {
            long value;
            if (string.IsNullOrEmpty(handle) || !long.TryParse(handle, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value))
                return ObjectId.Null;
            try
            {
                return db.GetObjectId(false, new Handle(value), 0);
            }
            catch (System.Exception)
            {
                return ObjectId.Null;
            }
        }

        /// <summary>The command-line table of the loads (HVACLOAD shows it in its dialog).</summary>
        private static string LoadsTable(LoadResult result)
        {
            StringBuilder text = new StringBuilder();
            text.Append("\n  Room       Type          Area m2   W/m2      kW");
            foreach (LoadRoomOut room in result.Rooms)
            {
                text.Append(string.Format(CultureInfo.InvariantCulture, "\n  {0,-10} {1,-12} {2,8:0.0} {3,6:0} {4,7:0.00}{5}",
                    Clip(room.Id, 10), Clip(room.RoomType, 12), room.AreaM2, room.WPerM2, room.LoadKw, room.Cooled ? "" : "  (not cooled)"));
            }

            text.Append(string.Format(CultureInfo.InvariantCulture, "\n  Total {0:0.00} kW, safety factor {1:0.###}.", result.TotalKw, result.SafetyFactor));
            return text.ToString();
        }

        private static string Clip(string text, int length)
        {
            text = text ?? "";
            return text.Length <= length ? text : text.Substring(0, length);
        }

        /// <summary>The preview (type and kW at the middle of each room) and the Yes/No question.</summary>
        private static ConfirmAnswer ConfirmLoads(Editor editor, Database db, List<LoadRoomRef> rooms, LoadResult result)
        {
            List<KeyValuePair<Vec2, string>> labels = new List<KeyValuePair<Vec2, string>>();
            using (Transaction transaction = db.TransactionManager.StartOpenCloseTransaction())
            {
                for (int i = 0; i < rooms.Count; i++)
                {
                    Entity entity = transaction.GetObject(rooms[i].Polyline, OpenMode.ForRead) as Entity;
                    Extents3d extents;
                    if (entity == null || !TryExtents(entity, out extents))
                        continue;
                    LoadRoomOut row = result.Rooms[i];
                    labels.Add(new KeyValuePair<Vec2, string>(
                        new Vec2((extents.MinPoint.X + extents.MaxPoint.X) / 2, (extents.MinPoint.Y + extents.MaxPoint.Y) / 2),
                        row.RoomType + " " + LoadCore.KwText(row.LoadKw) + " kW"));
                }

                transaction.Commit();
            }

            string message = string.Format(CultureInfo.InvariantCulture,
                "\nWrite the loads of {0} rooms, {1:0.0} kW in total? [Yes/No] <Yes>: ", rooms.Count, result.TotalKw);
            return ProposalConfirm.Ask(editor, message, preview =>
            {
                double height = Math.Max(PipeTransients.ViewSize() / 80.0, 1.0);
                foreach (KeyValuePair<Vec2, string> label in labels)
                    preview.AddText(label.Key, label.Value, height, 2, 0);
            });
        }

        private static bool TryExtents(Entity entity, out Extents3d extents)
        {
            try
            {
                extents = entity.GeometricExtents;
                return true;
            }
            catch (System.Exception)
            {
                extents = new Extents3d();
                return false;
            }
        }

        private static void WriteLoadsPlan(BridgeJsonWriter json, LoadResult result, int missing, bool keepText)
        {
            json.Prop("rooms", (long)result.Rooms.Length)
                .Prop("cooled", (long)result.Rooms.Count(r => r.Cooled))
                .Prop("total_kw", Math.Round(result.TotalKw, 3))
                .Prop("safety_factor", result.SafetyFactor)
                .Prop("missing", (long)missing)
                .Prop("table_is_placeholder", true)
                .Name("items").BeginArray();
            foreach (LoadRoomOut room in result.Rooms.Take(MaxRows))
            {
                json.BeginObject().Prop("id", room.Id).Prop("type", room.RoomType).Prop("cooled", room.Cooled)
                    .Prop("area_m2", Math.Round(room.AreaM2, 2)).Prop("w_per_m2", room.WPerM2).Prop("load_kw", Math.Round(room.LoadKw, 3));
                if (keepText && !string.IsNullOrWhiteSpace(room.Name))
                    json.Prop("name", room.Name);
                json.EndObject();
            }

            json.EndArray();
            WriteTexts(json, "warnings", result.Warnings);
        }

        // ---- propose_units ------------------------------------------------------------------------------------

        /// <summary>The HVACPLACEUNITS settings: the remembered ones with the AI's fields laid over them, or null + error.</summary>
        internal static UnitSettings UnitSettingsFor(UnitSettings baseSettings, BridgeUnitsArgs args, out string error)
        {
            UnitSettings settings = UnitSettings.Deserialize(baseSettings.Serialize());
            if (args.Family != null)
            {
                UnitFamily chosen = UnitCatalog.TryFind(args.Family.Trim());
                if (chosen == null)
                {
                    error = FamilyNamesText("family");
                    return null;
                }

                settings.Family = chosen.Name;
            }

            UnitFamily family = UnitCatalog.Find(settings.Family);
            if (args.MaxKw.HasValue)
            {
                UnitModel largest = family.Models.LastOrDefault(m => m.Kw <= args.MaxKw.Value + 1e-9);
                if (largest == null)
                {
                    error = string.Format(CultureInfo.InvariantCulture, "max_kw must be at least {0:0.0} kW (the smallest {1} unit).",
                        family.Models[0].Kw, family.Name);
                    return null;
                }

                settings.MaxIndex = largest.Index;
            }

            if (args.MaxUnits.HasValue)
                settings.MaxUnitsPerRoom = args.MaxUnits.Value;
            if (args.Clearance.HasValue)
                settings.Clearance = args.Clearance.Value;
            if (args.WallMm.HasValue)
            {
                settings.WallMm = args.WallMm.Value;
                settings.WallIsLegacyClearance = false;
            }
            if (args.GapAlongMm.HasValue)
                settings.GapAlongMm = args.GapAlongMm.Value;
            if (args.GapAcrossMm.HasValue)
                settings.GapAcrossMm = args.GapAcrossMm.Value;
            if (args.Rows.HasValue)
                settings.Rows = args.Rows.Value;
            if (args.RowFacing != null)
                settings.RowFacing = UnitSpacing.NormalizeFacing(args.RowFacing) ?? args.RowFacing;
            if (args.GapBackMm.HasValue)
                settings.GapBackMm = args.GapBackMm.Value;
            if (args.TolerancePct.HasValue)
                settings.Tolerance = args.TolerancePct.Value / 100.0;
            return settings.IsValid(out error) ? settings : null;
        }

        private static string FamilyNamesText(string what)
        {
            return what + " must be one of " + string.Join(", ", UnitCatalog.AllFamilies.Select(f => f.Name)) + ".";
        }

        /// <summary>
        /// U5: the per-room choices by room id (family names checked against the catalog, flexible duct length against the profile limits), or null +
        /// error. Plan P1: the model (kW) must be one of the room's family (its own, else <paramref name="settings"/>' default; not checked when
        /// both are unknown), the wall offset is for ducted / packaged units only.
        /// </summary>
        internal static Dictionary<string, RoomUnitOverride> RoomOverridesFor(BridgeRoomUnitArgs[] rooms, UnitSettings settings, out string error)
        {
            error = null;
            Dictionary<string, RoomUnitOverride> result = new Dictionary<string, RoomUnitOverride>(StringComparer.OrdinalIgnoreCase);
            if (rooms == null)
                return result;
            foreach (BridgeRoomUnitArgs item in rooms)
            {
                string room = item.Room.Trim();
                UnitFamily family = item.Family == null ? null : UnitCatalog.TryFind(item.Family.Trim());
                if (item.Family != null && family == null)
                {
                    error = "room " + room + ": " + FamilyNamesText("family");
                    return null;
                }

                double flex = item.FlexMm ?? 0;
                if (flex != 0 && (flex < AssemblyLibrary.MinFlexMm || flex > AssemblyLibrary.MaxFlexMm))
                {
                    error = string.Format(CultureInfo.InvariantCulture, "room {0}: flex_mm must be between {1:0} and {2:0} mm.",
                        room, AssemblyLibrary.MinFlexMm, AssemblyLibrary.MaxFlexMm);
                    return null;
                }

                UnitFamily effective = family ?? (settings == null ? null : UnitCatalog.Find(settings.Family));
                if (item.Model.HasValue && effective != null && UnitCatalog.ModelOfKw(effective, item.Model.Value) == null)
                {
                    error = string.Format(CultureInfo.InvariantCulture, "room {0}: model {1:0.0##} kW is not a {2} model; the models are {3}.",
                        room, item.Model.Value, effective.Name, UnitCatalog.KwListText(effective));
                    return null;
                }

                if (item.OffsetMm.HasValue && effective != null && !LoadUnitsModel.IsAssemblyFamily(effective))
                {
                    error = "room " + room + ": offset_mm is for ducted and packaged units only (the family " + effective.Name + " has no wall offset).";
                    return null;
                }

                if (item.ReachMm.HasValue && effective != null && !LoadUnitsModel.IsAssemblyFamily(effective))
                {
                    error = "room " + room + ": reach_mm is for ducted and packaged units only (the family " + effective.Name + " has no supply diffusers of its own).";
                    return null;
                }

                result[room] = new RoomUnitOverride
                {
                    Family = family == null ? null : family.Name, Variant = item.Variant == null ? null : item.Variant.Trim(), FlexMm = flex,
                    ModelKw = item.Model, Units = item.Units ?? 0, OffsetMm = item.OffsetMm, ReachMm = item.ReachMm ?? 0,
                    WallMm = item.WallMm, GapAlongMm = item.GapAlongMm, GapAcrossMm = item.GapAcrossMm, Rows = item.Rows,
                    RowFacing = UnitSpacing.NormalizeFacing(item.RowFacing), GapBackMm = item.GapBackMm,
                    Type = item.Type == null ? null : item.Type.Trim(), WPerM2 = item.WPerM2
                };
            }

            return result;
        }

        internal static void ProposeUnits(BridgeHub hub, BridgeWork work, Document document, BridgeSelection selection)
        {
            BridgeUnitsArgs args = work.ArgsAs<BridgeUnitsArgs>();
            Database db = document.Database;
            Editor editor = document.Editor;
            Messages log = new Messages(editor);
            string error;
            UnitSettings settings = UnitSettingsFor(UnitSettingsStore.Load(), args, out error);
            if (settings == null)
                throw new BridgeException(BridgeErrorCodes.BadArgs, error);
            Dictionary<string, RoomUnitOverride> overrides = RoomOverridesFor(args.Rooms, settings, out error);
            if (overrides == null)
                throw new BridgeException(BridgeErrorCodes.BadArgs, error);

            int shafts;
            List<RoomUnitInput> rooms = UnitOperation.ReadRooms(db, Live(selection), out shafts);
            bool keepText = BridgeReadJson.KeepsText(work.Privacy);
            if (rooms.Count == 0)
            {
                string data = new BridgeJsonWriter().BeginObject()
                    .Prop("answer", "nothing_to_do")
                    .Prop("message", string.Format(CultureInfo.InvariantCulture,
                        "None of the {0} selected objects is a room outline ({1} with {2} data; {3} shafts skipped). Run propose_rooms first, " +
                        "or ask the user to select the rooms.", selection.Ids.Length, UnitSettings.RoomLayer, UnitSettings.RoomApp, shafts))
                    .Prop("selected", (long)selection.Ids.Length)
                    .EndObject().ToString();
                hub.Succeed(work, data, Outcome("nothing_to_do", new Dictionary<string, double> { { "rooms", 0 } }));
                return;
            }

            log.Add("\nAI bridge, propose_units:");
            log.Add(UnitOperation.RoomsReadMessage(rooms.Count, shafts));
            List<RoomUnitPlan> plans = UnitOperation.DefaultPlans(rooms, settings, overrides);
            List<string> notFound = overrides.Keys.Where(k => !rooms.Any(r => string.Equals(r.Id, k, StringComparison.OrdinalIgnoreCase))).ToList();
            List<RoomUnitInput> noLoad = rooms.Where(r => double.IsNaN(r.LoadKw) || r.LoadKw <= 0).ToList();
            BridgeJsonWriter json = new BridgeJsonWriter().BeginObject();
            if (plans.Count == 0)
            {
                json.Prop("answer", "nothing_to_do")
                    .Prop("message", "None of the selected rooms has a cooling load (HVACAI_LOAD): run propose_loads first. Nothing was written.");
                WriteUnitsPlan(json, settings, plans, new List<PlannedUnit>(), noLoad, shafts, keepText);
                hub.Succeed(work, json.EndObject().ToString(), Outcome("nothing_to_do", new Dictionary<string, double> { { "rooms", rooms.Count } }));
                return;
            }

            UnitFamily family;
            List<string> roomIds;
            List<PlannedUnit> units = UnitOperation.Place(plans, settings, log.Add, out family, out roomIds, rooms);
            hub.Progress(work, BridgeStages.WaitingYesNo);
            ConfirmAnswer answer = UnitOperation.Confirm(editor, units, family, plans.Count);
            string text = ProposalConfirm.ToText(answer);
            json.Prop("answer", text);
            WriteUnitsPlan(json, settings, plans, units, noLoad, shafts, keepText);
            WriteTexts(json, "rooms_not_found", notFound);
            Dictionary<string, double> counts = new Dictionary<string, double> { { "rooms", plans.Count }, { "units", units.Count } };
            if (answer != ConfirmAnswer.Yes)
            {
                log.Add("\nNothing was written.");
                log.Write(json);
                hub.Succeed(work, json.EndObject().ToString(), Outcome(text, counts));
                return;
            }

            UnitWriteResult written = UnitOperation.Write(db, editor, units, roomIds, log.Add);
            json.Name("written").BeginObject()
                .Prop("inserted", (long)written.Inserted)
                .Prop("replaced_earlier", (long)written.Erased)
                .Prop("layer", UnitSettings.UnitLayer)
                .EndObject();
            WriteTexts(json, "notes", written.Notes);
            json.Prop("undo", Undo);
            log.Write(json);
            counts["inserted"] = written.Inserted;
            hub.Succeed(work, json.EndObject().ToString(), Outcome(text, counts));
        }

        private static void WriteUnitsPlan(BridgeJsonWriter json, UnitSettings settings, List<RoomUnitPlan> plans, List<PlannedUnit> units,
            List<RoomUnitInput> noLoad, int shafts, bool keepText)
        {
            UnitFamily family = UnitCatalog.Find(settings.Family);
            UnitModel largest = family.Models.LastOrDefault(m => m.Index <= settings.MaxIndex) ?? family.Models[0];
            json.Name("settings").BeginObject()
                .Prop("family", family.Name)
                .Prop("max_index", (long)settings.MaxIndex)
                .Prop("max_kw", largest.Kw)
                .Prop("max_units", (long)settings.MaxUnitsPerRoom)
                .Prop("clearance", settings.Clearance)
                .Prop("wall_mm", settings.WallMm)
                .Prop("gap_along_mm", settings.GapAlongMm)
                .Prop("gap_across_mm", settings.GapAcrossMm)
                .Prop("rows", (long)settings.Rows)
                .Prop("row_facing", UnitSpacing.NormalizeFacing(settings.RowFacing) ?? UnitSpacing.FacingSame)
                .Prop("tolerance_pct", Math.Round(settings.Tolerance * 100.0, 3));
            // B2 (docs/UNIT_BACKGAP_PLAN.md): the back gap only when set, so the echo without it stays as before
            if (settings.GapBackMm > 0)
                json.Prop("gap_back_mm", settings.GapBackMm);
            json.EndObject()
                .Prop("rooms", (long)plans.Count)
                .Prop("units", (long)units.Count)
                .Prop("shafts_skipped", (long)shafts)
                .Name("items").BeginArray();
            foreach (RoomUnitPlan plan in plans.Take(MaxRows))
            {
                json.BeginObject()
                    .Prop("room", plan.Room.Id)
                    .Prop("load_kw", Math.Round(plan.Room.LoadKw, 3))
                    .Prop("units", (long)plan.Choice.Units)
                    .Prop("family", UnitCatalog.FamilyFor(plan.Family, settings).Name)
                    .Prop("model", plan.Choice.Model.BlockName)
                    .Prop("index", (long)plan.Choice.Model.Index)
                    .Prop("unit_kw", plan.Choice.Model.Kw)
                    .Prop("undersized", plan.Choice.Undersized)
                    .Prop("not_fitting", (long)units.Count(u => u.RoomId == plan.Room.Id && !u.Pose.Fits));
                if (plan.GapBackMm.HasValue)
                    json.Prop("gap_back_mm", plan.GapBackMm.Value);
                PlannedUnit first = units.FirstOrDefault(u => u.RoomId == plan.Room.Id && u.Assembly != null);
                if (first != null)
                {
                    json.Prop("variant", first.Variant).Prop("flex_mm", first.FlexMm);
                    if (!double.IsNaN(first.ReachMm))
                        json.Prop("reach_mm", Math.Round(first.ReachMm));
                }
                if (keepText && !string.IsNullOrWhiteSpace(plan.Room.Name))
                    json.Prop("name", plan.Room.Name);
                json.EndObject();
            }

            json.EndArray().Name("rooms_without_load").BeginArray();
            foreach (RoomUnitInput room in noLoad.Take(MaxRows))
                json.String(room.Id);
            json.EndArray();
        }

        // ---- propose_routes -----------------------------------------------------------------------------------

        /// <summary>The HVACROUTEDRAFT settings: the remembered ones with the AI's fields laid over them, or null + error.</summary>
        internal static RouteDraftSettings RouteSettingsFor(RouteDraftSettings baseSettings, BridgeRoutesArgs args, out string error)
        {
            RouteDraftSettings settings = baseSettings;
            if (args.Kinds != null)
            {
                settings.DrawRefrig = args.Kinds.Contains("refrig");
                settings.DrawDrain = args.Kinds.Contains("drain");
                settings.DrawPower = args.Kinds.Contains("power");
            }

            if (args.Mode != null)
                settings.Mode = args.Mode;
            else if (settings.Mode == RouteDraftSettings.ModeLine && BridgeProposalArgs.GivesTarget(args))
                settings.Mode = RouteDraftSettings.ModeCorridor; // the remembered trunk line mode cannot use a given target
            if (args.PortMode != null)
                settings.PortMode = args.PortMode;
            if (args.MinStub.HasValue)
                settings.MinStub = args.MinStub.Value;
            if (args.CrossToleranceMm.HasValue)
                settings.CrossToleranceMm = args.CrossToleranceMm.Value;
            return settings.IsValid(out error) ? settings : null;
        }

        internal static void ProposeRoutes(BridgeHub hub, BridgeWork work, Document document, BridgeSelection selection)
        {
            BridgeRoutesArgs args = work.ArgsAs<BridgeRoutesArgs>();
            Database db = document.Database;
            Editor editor = document.Editor;
            Messages log = new Messages(editor);
            string error;
            RouteDraftSettings settings = RouteSettingsFor(RouteDraftSettingsStore.Load(), args, out error);
            if (settings == null)
                throw new BridgeException(BridgeErrorCodes.BadArgs, error);

            List<RouteDraftOperation.UnitRef> units = RouteDraftOperation.ReadUnits(db, Live(selection), log.Add);
            if (units.Count == 0)
            {
                string data = new BridgeJsonWriter().BeginObject()
                    .Prop("answer", "nothing_to_do")
                    .Prop("message", string.Format(CultureInfo.InvariantCulture,
                        "None of the {0} selected objects is a block reference (indoor unit); nothing was drawn.", selection.Ids.Length))
                    .Prop("selected", (long)selection.Ids.Length)
                    .EndObject().ToString();
                hub.Succeed(work, data, Outcome("nothing_to_do", new Dictionary<string, double> { { "units", 0 } }));
                return;
            }

            log.Add(string.Format(CultureInfo.InvariantCulture, "\nAI bridge, propose_routes: {0} unit block(s).", units.Count));
            RoutePortsReport ports = PickModelPorts(hub, work, editor, db, units, settings, args.PickPorts, log);
            Vec2 centroid = RouteDraftOperation.Centroid(units);
            RouteDraftOperation.RouteTarget target;
            string targetHow = args.Target ?? BridgeRoutesArgs.TargetPick;
            if (!ResolveTarget(hub, work, editor, db, settings, targetHow, args.Point, RouteDraftOperation.MainTarget, centroid, log, out target))
            {
                EscRoutes(hub, work, units.Count, settings.Mode == RouteDraftSettings.ModeLine
                    ? "The user did not pick or draw the trunk line; nothing was drawn."
                    : "The user did not pick the target point; nothing was drawn.", ports);
                return;
            }

            RouteDraftOperation.RouteTarget drainTarget = target;
            RouteDraftOperation.RouteTarget powerTarget = target;
            if (settings.DrawDrain && args.DrainTarget != null
                && !ResolveTarget(hub, work, editor, db, settings, args.DrainTarget, args.DrainPoint, "drain", centroid, log, out drainTarget))
            {
                EscRoutes(hub, work, units.Count, "The user did not pick the drain target; nothing was drawn.", ports);
                return;
            }

            if (settings.DrawPower && args.PowerTarget != null
                && !ResolveTarget(hub, work, editor, db, settings, args.PowerTarget, args.PowerPoint, "power", centroid, log, out powerTarget))
            {
                EscRoutes(hub, work, units.Count, "The user did not pick the power supply point; nothing was drawn.", ports);
                return;
            }

            int pieces;
            List<RouteDraftSet> sets = RouteDraftOperation.Build(editor, db, units, settings, target, drainTarget, powerTarget, log.Add, out pieces);
            BridgeJsonWriter json = new BridgeJsonWriter().BeginObject();
            if (pieces == 0)
            {
                log.Add("\nNothing to draw: every unit lies on its target.");
                json.Prop("answer", "nothing_to_do").Prop("message", "Every unit lies on its target; nothing to draw.");
                WriteRoutesPlan(json, settings, sets, units.Count, target.Point, targetHow, ports);
                hub.Succeed(work, json.EndObject().ToString(), Outcome("nothing_to_do", new Dictionary<string, double> { { "units", units.Count } }));
                return;
            }

            hub.Progress(work, BridgeStages.WaitingYesNo);
            ConfirmAnswer answer = RouteDraftOperation.Confirm(editor, sets, units.Count);
            string text = ProposalConfirm.ToText(answer);
            json.Prop("answer", text);
            WriteRoutesPlan(json, settings, sets, units.Count, target.Point, targetHow, ports);
            Dictionary<string, double> counts = new Dictionary<string, double> { { "units", units.Count }, { "polylines", pieces } };
            if (answer != ConfirmAnswer.Yes)
            {
                log.Add("\nNothing was written.");
                log.Write(json);
                hub.Succeed(work, json.EndObject().ToString(), Outcome(text, counts));
                return;
            }

            int written;
            int erased;
            bool ok = RouteDraftOperation.Write(db, editor, sets, units, log.Add, out written, out erased);
            json.Name("written").BeginObject()
                .Prop("polylines", (long)(ok ? written : 0))
                .Prop("replaced_earlier", (long)(ok ? erased : 0))
                .EndObject()
                .Name("next_steps").BeginArray();
            foreach (RouteDraftSet set in sets.Where(s => s.Result.Polylines.Count > 0))
                json.String(string.Format(CultureInfo.InvariantCulture, "{0} on the {1} lines, root at {2:0.###},{3:0.###}",
                    RouteDraftOperation.CleanerCommand(set.Kind), RouteDraftWriter.LayerOf(set.Kind), set.Result.Root.X, set.Result.Root.Y));
            json.EndArray().Prop("undo", Undo);
            log.Write(json);
            counts["written"] = ok ? written : 0;
            hub.Succeed(work, json.EndObject().ToString(), Outcome(text, counts));
        }

        /// <summary>
        /// pick (the user picks it in CAD, or types Shaft there; in the line mode the trunk, picked or drawn), shaft (the nearest
        /// shaft) or point. False = Esc at the pick.
        /// </summary>
        private static bool ResolveTarget(BridgeHub hub, BridgeWork work, Editor editor, Database db, RouteDraftSettings settings, string how,
            double[] point, string kind, Vec2 centroid, Messages log, out RouteDraftOperation.RouteTarget target)
        {
            if (how == BridgeRoutesArgs.TargetPoint)
            {
                target = RouteDraftOperation.RouteTarget.At(new Vec2(point[0], point[1]));
                return true;
            }

            if (how == BridgeRoutesArgs.TargetShaft)
            {
                Vec2 shaft;
                if (!RouteDraftOperation.NearestShaft(editor, db, centroid, log.Add, out shaft))
                    throw new BridgeException(BridgeErrorCodes.Failed, "The drawing has no shaft (an HVAC-ROOM outline of kind shaft): run " +
                        "propose_rooms first, or call again with target = pick or a point. Nothing was drawn.");
                target = RouteDraftOperation.RouteTarget.At(shaft);
                return true;
            }

            hub.Progress(work, BridgeStages.WaitingUserPick, RouteDraftOperation.TargetPrompt(settings, kind) +
                (settings.Mode == RouteDraftSettings.ModeLine ? " in CAD (or type Draw there and draw it)." : " in CAD (or type Shaft there)."));
            return RouteDraftOperation.AskTarget(editor, db, settings, kind, centroid, out target);
        }

        private static void EscRoutes(BridgeHub hub, BridgeWork work, int units, string message, RoutePortsReport ports)
        {
            BridgeJsonWriter json = new BridgeJsonWriter().BeginObject()
                .Prop("answer", "esc")
                .Prop("message", message)
                .Prop("units", (long)units);
            WriteRoutePorts(json, ports);
            hub.Succeed(work, json.EndObject().ToString(), Outcome("esc", new Dictionary<string, double> { { "units", units } }));
        }

        /// <summary>The ports each selected model got (picked now, an existing rule, or the insertion point) and the pick_ports note.</summary>
        private sealed class RoutePortsReport
        {
            internal readonly List<KeyValuePair<string, string>> Models = new List<KeyValuePair<string, string>>();
            internal readonly List<PortRule> Rules = new List<PortRule>();
            internal string Note;
        }

        /// <summary>
        /// pick_ports (port mode only): for each selected model in block-name order (all of them, or those without a port rule), one
        /// unit of the model is highlighted and the user picks its ports on the command line (<see cref="RouteDraftOperation.PickPorts"/>).
        /// A picked rule goes into the remembered HVACROUTEDRAFT settings at once (the stored ones, not the AI's overrides of this
        /// call), so it stays even when the routes are answered No, and into <paramref name="settings"/> for this run. Esc skips the
        /// model. Returns the ports every model ends up with.
        /// </summary>
        private static RoutePortsReport PickModelPorts(BridgeHub hub, BridgeWork work, Editor editor, Database db,
            List<RouteDraftOperation.UnitRef> units, RouteDraftSettings settings, string pickPorts, Messages log)
        {
            List<RouteDraftOperation.UnitRef> models = units
                .GroupBy(u => u.BlockName, StringComparer.OrdinalIgnoreCase)
                .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.First())
                .ToList();
            RoutePortsReport report = new RoutePortsReport();
            bool portMode = settings.PortMode == RouteDraftSettings.PortsBlock;
            bool wanted = pickPorts == BridgeRoutesArgs.PickPortsMissing || pickPorts == BridgeRoutesArgs.PickPortsAll;
            if (wanted && !portMode)
                report.Note = "pick_ports was ignored: port_mode is insertion, so the pipes end at the block insertion points.";

            HashSet<string> picked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            List<RouteDraftOperation.UnitRef> toPick = !wanted || !portMode ? new List<RouteDraftOperation.UnitRef>()
                : models.Where(m => pickPorts == BridgeRoutesArgs.PickPortsAll || RoutePorts.Find(settings.PortRules, m.BlockName) == null).ToList();
            if (toPick.Count > 0)
            {
                // The pickfirst set may still be highlighted: only the unit whose ports are asked for is.
                foreach (RouteDraftOperation.UnitRef unit in units)
                    SetHighlight(db, unit.Id, false);
            }

            foreach (RouteDraftOperation.UnitRef model in toPick)
            {
                hub.Progress(work, BridgeStages.WaitingUserPick, "The user picks the ports of " + model.BlockName +
                    " in CAD (one unit of the model is highlighted; Esc skips the model).");
                log.Add("\nPorts of " + model.BlockName + ":");
                PortRule rule;
                bool ok;
                SetHighlight(db, model.Id, true);
                try
                {
                    ok = RouteDraftOperation.PickPorts(editor, db, model.Id, out rule);
                }
                finally
                {
                    SetHighlight(db, model.Id, false);
                }

                if (!ok)
                {
                    log.Add("\nPorts of " + model.BlockName + " skipped: " + (RoutePorts.Find(settings.PortRules, model.BlockName) != null
                        ? "its existing port rule is used." : "its pipes end at the insertion point."));
                    continue;
                }

                RouteDraftSettings stored = RouteDraftSettingsStore.Load();
                RoutePorts.Upsert(stored.PortRules, rule.Clone());
                RouteDraftSettingsStore.Save(stored);
                RoutePorts.Upsert(settings.PortRules, rule);
                picked.Add(model.BlockName);
                log.Add("\nPort rule \"" + rule.Pattern + "\" saved in the HVACROUTEDRAFT settings.");
            }

            foreach (RouteDraftOperation.UnitRef model in models)
            {
                PortRule rule = portMode ? RoutePorts.Find(settings.PortRules, model.BlockName) : null;
                string source = rule == null ? "insertion" : picked.Contains(model.BlockName) ? "picked" : "rule";
                report.Models.Add(new KeyValuePair<string, string>(model.BlockName, source));
                report.Rules.Add(rule);
            }

            return report;
        }

        // Highlight is only a visual cue: a failure is ignored.
        private static void SetHighlight(Database db, ObjectId id, bool on)
        {
            if (id.IsNull)
                return;
            try
            {
                using (Transaction transaction = db.TransactionManager.StartTransaction())
                {
                    Entity entity = transaction.GetObject(id, OpenMode.ForRead) as Entity;
                    if (entity != null && !entity.IsErased)
                    {
                        if (on)
                            entity.Highlight();
                        else
                            entity.Unhighlight();
                    }

                    transaction.Commit();
                }
            }
            catch (Autodesk.AutoCAD.Runtime.Exception)
            {
            }
        }

        // "ports": one entry per selected model {block, source, pattern (rule only), refrig, drain}, [x, y, dir] in block coordinates
        // (dir null when the rule gives none) or null at the insertion point; then "pick_ports_note" when pick_ports was ignored.
        private static void WriteRoutePorts(BridgeJsonWriter json, RoutePortsReport ports)
        {
            if (ports == null)
                return;
            json.Name("ports").BeginArray();
            for (int i = 0; i < ports.Models.Count && i < MaxRows; i++)
            {
                PortRule rule = ports.Rules[i];
                json.BeginObject()
                    .Prop("block", ports.Models[i].Key)
                    .Prop("source", ports.Models[i].Value);
                if (rule != null && ports.Models[i].Value == "rule")
                    json.Prop("pattern", rule.Pattern);
                json.Name("refrig");
                WritePort(json, rule, rule == null ? 0 : rule.RefrigX, rule == null ? 0 : rule.RefrigY, rule == null ? null : rule.RefrigDir);
                json.Name("drain");
                WritePort(json, rule, rule == null ? 0 : rule.DrainX, rule == null ? 0 : rule.DrainY, rule == null ? null : rule.DrainDir);
                json.EndObject();
            }

            json.EndArray();
            if (ports.Note != null)
                json.Prop("pick_ports_note", ports.Note);
        }

        private static void WritePort(BridgeJsonWriter json, PortRule rule, double x, double y, string dir)
        {
            if (rule == null)
            {
                json.Null();
                return;
            }

            json.BeginArray().Number(Round(x)).Number(Round(y));
            if (string.IsNullOrEmpty(dir))
                json.Null();
            else
                json.String(dir);
            json.EndArray();
        }

        private static void WriteRoutesPlan(BridgeJsonWriter json, RouteDraftSettings settings, List<RouteDraftSet> sets, int units,
            Vec2 target, string targetHow, RoutePortsReport ports)
        {
            json.Prop("units", (long)units)
                .Name("target").Numbers(Round(target.X), Round(target.Y))
                .Prop("target_from", targetHow)
                .Name("settings").BeginObject()
                .Name("kinds").BeginArray();
            if (settings.DrawRefrig)
                json.String("refrig");
            if (settings.DrawDrain)
                json.String("drain");
            if (settings.DrawPower)
                json.String("power");
            json.EndArray()
                .Prop("mode", settings.Mode)
                .Prop("port_mode", settings.PortMode)
                .Prop("min_stub", settings.MinStub)
                .Prop("port_lead", settings.PortLead)
                .Prop("cross_tolerance_mm", settings.CrossToleranceMm)
                .EndObject()
                .Name("drafts").BeginArray();
            foreach (RouteDraftSet set in sets)
            {
                RouteDraftResult r = set.Result;
                json.BeginObject()
                    .Prop("kind", set.Kind)
                    .Prop("layer", RouteDraftWriter.LayerOf(set.Kind))
                    .Prop("polylines", (long)r.Polylines.Count)
                    .Prop("length_m", Math.Round(r.TotalLength / 1000.0, 2))
                    .Prop("farthest_m", Math.Round(RouteDraftOperation.Farthest(r) / 1000.0, 2))
                    .Prop("mode_used", r.ModeUsed)
                    .Prop("facing_crosses", (long)r.FacingCrosses)
                    .Name("root").Numbers(Round(r.Root.X), Round(r.Root.Y));
                WriteTexts(json, "warnings", r.Warnings);
                json.EndObject();
            }

            json.EndArray()
                .Prop("ports_note", settings.PortMode == RouteDraftSettings.PortsBlock
                    ? "The cassette ports (FCU-CAS / IU-CAS: refrigerant and drain at the insertion point, the pipe connection in the middle " +
                      "of the body's -X edge, pipes leaving along -X) follow the template blocks; the ceiling-suspended FCU-CES ports are " +
                      "ASSUMED at the insertion point (middle of the back edge, no leaving direction); check them on the real units."
                    : "The pipes end at the block insertion points.");
            WriteRoutePorts(json, ports);
        }

        // ---- propose_water_sizes (phase E) --------------------------------------------------------------------

        /// <summary>
        /// HVACWATERSIZE for the AI: the selected LINEs / polylines are the network, the plant end is picked or given, the B2 table opens
        /// in CAD with the AI's loads in it and the user edits and Applies there (the AI never decides a size). Apply moves the pipes onto
        /// the EIA_1 type DN layers in this one undo group. The answer is applied or cancelled, with the size summary.
        /// </summary>
        internal static void ProposeWaterSizes(BridgeHub hub, BridgeWork work, Document document, BridgeSelection selection)
        {
            BridgeWaterSizesArgs args = work.ArgsAs<BridgeWaterSizesArgs>();
            Database db = document.Database;
            Editor editor = document.Editor;
            Messages log = new Messages(editor);

            // The options first, so bad args are refused before the user is asked to pick.
            WaterSizeOptions options = WaterSizeOptionsFor(args);
            WaterSizingAi ai = new WaterSizingAi { Options = options };
            if (args.Terminals != null)
            {
                foreach (BridgeTerminalArgs terminal in args.Terminals)
                {
                    ai.TerminalPoints.Add(new[] { terminal.Point[0], terminal.Point[1] });
                    ai.TerminalKw.Add(terminal.Kw.Value);
                }
            }

            List<PipeSource> sources;
            if (!WaterSizeOperation.ReadSources(db, Live(selection), log.Add, out sources))
            {
                string data = new BridgeJsonWriter().BeginObject()
                    .Prop("answer", "nothing_to_do")
                    .Prop("message", string.Format(CultureInfo.InvariantCulture,
                        "None of the {0} selected objects is a usable LINE or polyline (not on a locked layer).", selection.Ids.Length))
                    .Prop("selected", (long)selection.Ids.Length)
                    .EndObject().ToString();
                hub.Succeed(work, data, Outcome("nothing_to_do", new Dictionary<string, double> { { "lines", 0 } }));
                return;
            }

            log.Add("\nAI bridge, propose_water_sizes: " + sources.Count.ToString(CultureInfo.InvariantCulture) + " lines, "
                + PipeCatalog.Label(options.Kind) + ".");
            Vec2 root;
            string plantFrom;
            if (args.PlantEnd == BridgeWaterSizesArgs.PlantEndPoint)
            {
                root = new Vec2(args.PlantPoint[0], args.PlantPoint[1]);
                plantFrom = "point";
            }
            else
            {
                hub.Progress(work, BridgeStages.WaitingUserPick, "Pick the plant end of the network (the chiller, pump or riser end) in CAD.");
                PromptPointResult pick = editor.GetPoint(new PromptPointOptions(
                    "\nPick the plant end of the network (the chiller, pump or riser end, the root): "));
                if (pick.Status != PromptStatus.OK)
                {
                    string data = new BridgeJsonWriter().BeginObject()
                        .Prop("answer", "esc")
                        .Prop("message", "The user did not pick the plant end of the network; nothing was changed.")
                        .Prop("lines", (long)sources.Count)
                        .EndObject().ToString();
                    hub.Succeed(work, data, Outcome("esc", new Dictionary<string, double> { { "lines", sources.Count } }));
                    return;
                }

                Point3d wcs = pick.Value.TransformBy(editor.CurrentUserCoordinateSystem);
                root = new Vec2(wcs.X, wcs.Y);
                plantFrom = "pick";
            }

            WaterNetwork network;
            if (!WaterSizeOperation.BuildNetwork(sources, root, log.Add, out network))
                throw new BridgeException(BridgeErrorCodes.Failed, "The network could not be built from the plant end: the selected lines have no " +
                    "usable pipe at that point. Nothing was changed; ask the user to select the lines of ONE network and give or pick its plant end.");

            hub.Progress(work, BridgeStages.WaitingUserTable,
                "The water load and pipe size table is open in CAD: the user checks the loads and sizes, then Applies or Cancels.");
            WaterSizingOutcome outcome = WaterSizingSession.Run(editor, db, network, log.Add, ai);
            BridgeJsonWriter json = new BridgeJsonWriter().BeginObject();
            Dictionary<string, double> counts = new Dictionary<string, double>
            {
                { "lines", sources.Count }, { "segments", network.Segments.Count }, { "terminals", network.Terminals.Count }
            };
            if (outcome == null)
            {
                log.Add("\nCancelled: nothing was changed.");
                json.Prop("answer", "cancelled")
                    .Prop("message", "The user closed the sizing table without applying it; nothing was changed.");
                WriteWaterPlan(json, options, network, plantFrom, ai);
                log.Write(json);
                hub.Succeed(work, json.EndObject().ToString(), Outcome("cancelled", counts));
                return;
            }

            string error;
            using (PipeTemplateHolder template = new PipeTemplateHolder(editor))
            {
                if (!WaterSizeOperation.Write(db, sources, network, outcome, template.Open, log.Add, out error))
                    throw new BridgeException(BridgeErrorCodes.Failed, error + " Nothing was changed.");
            }

            json.Prop("answer", "applied");
            WriteWaterPlan(json, options, network, plantFrom, ai);
            WaterNetworkSizing sizing = outcome.Sizing;
            json.Name("sizing").BeginObject()
                .Prop("terminal_total_kw", Math.Round(sizing.TerminalTotalKw, 2))
                .Prop("root_flow_m3h", Math.Round(sizing.RootM3h, 2))
                .Name("by_dn").BeginArray();
            foreach (IGrouping<int, WaterSegmentSizing> group in sizing.Segments.GroupBy(r => r.Result.Dn).OrderBy(g => g.Key))
                json.BeginObject().Prop("dn", (long)group.Key).Prop("segments", (long)group.Count()).EndObject();
            json.EndArray().Name("segments").BeginArray();
            foreach (WaterSegmentSizing row in sizing.Segments.Take(MaxRows))
            {
                json.BeginObject()
                    .Prop("segment", (long)(row.Segment.Index + 1))
                    .Prop("kw", Math.Round(row.Kw, 2))
                    .Prop("flow_m3h", Math.Round(row.Result.FlowM3h, 2))
                    .Prop("dn", (long)row.Result.Dn)
                    .Prop("velocity", Math.Round(row.Result.Velocity, 2))
                    .Prop("pa_per_m", Math.Round(row.Result.PaPerM, 0))
                    .Prop("typed_by_user", row.Manual)
                    .Prop("note", row.Note)
                    .EndObject();
            }

            json.EndArray();
            WriteTexts(json, "warnings", sizing.Warnings);
            json.EndObject().Prop("undo", Undo);
            log.Write(json);
            counts["dn_layers"] = sizing.Segments.Select(r => r.Result.Dn).Distinct().Count();
            hub.Succeed(work, json.EndObject().ToString(), Outcome("applied", counts));
        }

        /// <summary>The HVACWATERSIZE dialog's values without the dialog: the remembered options, then the AI's fields (validated like the dialog).</summary>
        private static WaterSizeOptions WaterSizeOptionsFor(BridgeWaterSizesArgs args)
        {
            WaterSizeOptions options = WaterSizeStore.Load();
            if (args.PipeType != null)
            {
                PipeKind kind;
                if (!Enum.TryParse(args.PipeType.Trim(), true, out kind) || Array.IndexOf(WaterSizeOptions.Kinds, kind) < 0)
                    throw new BridgeException(BridgeErrorCodes.BadArgs, "pipe_type must be CHWS, CHWR, CWS, CWR, HWS or HWR.");
                options.Kind = kind;
            }

            if (args.DeltaT.HasValue)
                options.DeltaT = args.DeltaT.Value;
            if (args.Cop.HasValue)
                options.Cop = args.Cop.Value;
            if (args.Diversity.HasValue)
                options.Diversity = args.Diversity.Value;
            if (args.MinDn.HasValue)
                options.MinDn = args.MinDn.Value;
            if (args.FillKw.HasValue)
                options.FillKw = args.FillKw.Value;
            string error;
            if (!options.IsValid(out error))
                throw new BridgeException(BridgeErrorCodes.BadArgs, error);
            return options;
        }

        private static void WriteWaterPlan(BridgeJsonWriter json, WaterSizeOptions options, WaterNetwork network, string plantFrom, WaterSizingAi ai)
        {
            Vec2 rootAt = network.Net.Nodes[network.RootNetNode].Point;
            json.Name("root").Numbers(Round(rootAt.X), Round(rootAt.Y))
                .Prop("plant_end_from", plantFrom)
                .Prop("pipe_type", PipeCatalog.Label(options.Kind))
                .Prop("segments", (long)network.Segments.Count)
                .Prop("terminals", (long)network.Terminals.Count)
                .Name("settings").BeginObject()
                .Prop("delta_t", options.DeltaT)
                .Prop("cop", options.Cop)
                .Prop("diversity", options.Diversity)
                .Prop("min_dn", (long)options.MinDn);
            if (options.FillKw.HasValue)
                json.Prop("fill_kw", options.FillKw.Value);
            json.EndObject()
                .Prop("terminals_named_by_ai", (long)ai.TerminalPoints.Count)
                .Name("unmatched_terminals").BeginArray();
            foreach (double[] point in ai.Unmatched.Take(MaxListed))
                json.BeginArray().Number(Round(point[0])).Number(Round(point[1])).EndArray();
            json.EndArray();
        }

        // ---- move_unit (unit-families plan U5) ---------------------------------------------------------------

        /// <summary>
        /// Moves ONE placed unit (HVACAI_PLACED) or draft unit of an open loads and units review (HVACAI_UNITDRAFT) from the selection, together with the
        /// parts of its assembly, as one rigid group: to a picked or given point (the insertion point of the unit), or against a side of its room at an
        /// offset, optionally turned. The U4b checks run again on the drawn parts and only the NEW problems are listed; preview and Yes/No in CAD,
        /// one undo group. The unit is told by room / unit when the selection holds several.
        /// </summary>
        internal static void MoveUnit(BridgeHub hub, BridgeWork work, Document document, BridgeSelection selection)
        {
            BridgeMoveUnitArgs args = work.ArgsAs<BridgeMoveUnitArgs>();
            Database db = document.Database;
            Editor editor = document.Editor;
            Messages log = new Messages(editor);

            List<MovableUnit> found = UnitMover.FindUnits(db, Live(selection));
            List<MovableUnit> candidates = found.Where(u =>
                (args.Room == null || string.Equals(u.RoomId, args.Room.Trim(), StringComparison.OrdinalIgnoreCase))
                && (!args.Unit.HasValue || u.Number == args.Unit.Value)).ToList();
            if (candidates.Count == 0)
            {
                string data = new BridgeJsonWriter().BeginObject()
                    .Prop("answer", "nothing_to_do")
                    .Prop("message", string.Format(CultureInfo.InvariantCulture,
                        "None of the {0} selected objects is a placed unit ({1} data) or a draft unit of an open review ({2}){3}. Ask the user to select the unit " +
                        "block (and its room outline if you name room / unit). Nothing was moved.", selection.Ids.Length, UnitSettings.PlacedApp,
                        UnitSettings.DraftApp, found.Count > 0 ? "; the selection holds " + found.Count.ToString(CultureInfo.InvariantCulture) +
                        " units, none of them matches room / unit" : ""))
                    .Prop("selected", (long)selection.Ids.Length)
                    .EndObject().ToString();
                hub.Succeed(work, data, Outcome("nothing_to_do", new Dictionary<string, double> { { "units", 0 } }));
                return;
            }

            if (candidates.Count > 1)
                throw new BridgeException(BridgeErrorCodes.BadArgs, "The selection holds " + candidates.Count.ToString(CultureInfo.InvariantCulture) +
                    " units (" + string.Join(", ", candidates.Take(12).Select(u => "room " + u.RoomId + " unit " + u.Number.ToString(CultureInfo.InvariantCulture))) +
                    "): pass room and unit to name the one to move, or ask the user to select just that unit. Nothing was moved.");

            MovableUnit unit = candidates[0];
            UnitMover.AttachParts(db, unit);
            double[] unitBox = UnitMover.UnitBox(db, unit);
            if (unitBox == null)
                throw new BridgeException(BridgeErrorCodes.Failed, "The extents of the unit block cannot be measured. Nothing was moved.");
            List<DrawnPart> parts = UnitMover.DrawnParts(db, unit);
            double[] group = UnitMover.GroupBox(unitBox, parts);
            int shafts;
            double[][] room = UnitOperation.ReadRooms(db, UnitOperation.AllRoomPolylines(editor), out shafts)
                .Where(r => string.Equals(r.Id, unit.RoomId, StringComparison.OrdinalIgnoreCase)).Select(r => r.Polygon).FirstOrDefault();

            string how = args.Target ?? BridgeMoveUnitArgs.TargetPick;
            UnitMoveRequest request = new UnitMoveRequest { RotationDeg = args.Rotation };
            if (how == BridgeMoveUnitArgs.TargetPoint)
            {
                request.X = args.Point[0];
                request.Y = args.Point[1];
            }
            else if (how == BridgeMoveUnitArgs.TargetWall)
            {
                request.Mode = UnitMoveRequest.ModeWall;
                request.Wall = args.Wall;
                request.OffsetMm = args.OffsetMm ?? 0;
            }
            else
            {
                hub.Progress(work, BridgeStages.WaitingUserPick, "Pick the new position of the insertion point of the unit in CAD.");
                PromptPointOptions pickOptions = new PromptPointOptions("\nPick the new position of the unit (its insertion point, the parts follow): ")
                {
                    UseBasePoint = true,
                    BasePoint = new Point3d(unit.X, unit.Y, 0).TransformBy(editor.CurrentUserCoordinateSystem.Inverse())
                };
                PromptPointResult pick = editor.GetPoint(pickOptions);
                if (pick.Status != PromptStatus.OK)
                {
                    string data = new BridgeJsonWriter().BeginObject()
                        .Prop("answer", "esc")
                        .Prop("message", "The user did not pick the new position; nothing was moved.")
                        .EndObject().ToString();
                    hub.Succeed(work, data, Outcome("esc", new Dictionary<string, double> { { "units", 1 } }));
                    return;
                }

                Point3d wcs = pick.Value.TransformBy(editor.CurrentUserCoordinateSystem);
                request.X = wcs.X;
                request.Y = wcs.Y;
            }

            UnitMovePlan plan = UnitMoveCore.Plan(request, unit.X, unit.Y, unit.RotationDeg, group, room);
            if (!plan.Ok)
                throw new BridgeException(BridgeErrorCodes.Failed, plan.Error + " Nothing was moved.");

            // plan P3, keep_diffusers: the supply diffusers stay, the rigid duct between takes the move along it, then the flexible ducts
            bool keep = args.KeepDiffusers == true;
            AssemblySample sample = null;
            AssemblyLibrary library = null;
            UnitMoveStretch kept = null;
            if (keep)
            {
                if (Math.Abs(plan.RotateRad) > 1e-9)
                    throw new BridgeException(BridgeErrorCodes.BadArgs, "keep_diffusers moves the unit without turning it. Nothing was moved.");
                library = UnitAssets.Library(log.Add);
                sample = library == null ? null : library.SampleOfDrawn(unit.BlockName, UnitMover.PartKinds(db, unit));
                if (sample == null)
                    throw new BridgeException(BridgeErrorCodes.BadArgs, "keep_diffusers needs a ducted or packaged unit with the parts of its assembly (the " +
                        "sample it was placed with is not found). Nothing was moved.");
                kept = UnitMover.KeepDiffusersPlan(db, unit, sample, plan.Dx, plan.Dy);
            }

            Func<DrawnPart, DrawnPart> movedPart = p => kept == null ? UnitMoveCore.Moved(p, plan) : UnitMoveCore.MovedBy(p, UnitMoveCore.ShiftOf(p, plan.Dx, plan.Dy, kept.Shift));
            List<string> warnings = kept == null
                ? UnitMoveCore.NewWarnings(parts, unitBox, room, AssemblyLibrary.MaxFlexMm, plan)
                : UnitMoveCore.NewWarnings(parts, unitBox, room, AssemblyLibrary.MaxFlexMm, plan.Dx, plan.Dy, kept.Shift);
            log.Add(string.Format(CultureInfo.InvariantCulture, "\nAI bridge, move_unit: room {0} unit {1} ({2}, {3} parts) by {4:0.#}, {5:0.#}{6}.",
                unit.RoomId, unit.Number, unit.BlockName, unit.Parts.Count, plan.Dx, plan.Dy,
                Math.Abs(plan.RotateRad) > 1e-9 ? string.Format(CultureInfo.InvariantCulture, ", turned {0:0.#} degrees", plan.RotateRad * 180.0 / Math.PI) : ""));
            foreach (string warning in warnings)
                log.Add("\nWarning: " + warning);

            hub.Progress(work, BridgeStages.WaitingYesNo);
            string question = keep
                ? string.Format(CultureInfo.InvariantCulture, "\nMove unit {0} of room {1}, its {2} supply diffuser(s) staying{3}? [Yes/No] <Yes>: ",
                    unit.Number, unit.RoomId, kept.Kept.Count, kept.DuctId == null ? ""
                        : string.Format(CultureInfo.InvariantCulture, ", rigid duct {0} {1:0} -> {2:0} mm", kept.DuctId, kept.LengthMm - kept.ChangeMm, kept.LengthMm))
                : string.Format(CultureInfo.InvariantCulture, "\nMove unit {0} of room {1} with its {2} parts? [Yes/No] <Yes>: ",
                    unit.Number, unit.RoomId, unit.Parts.Count);
            short colour = warnings.Count > 0 ? (short)1 : (short)4;
            ConfirmAnswer answer = ProposalConfirm.Ask(editor, question, preview =>
            {
                foreach (double[] box in new[] { UnitMoveCore.Moved(unitBox, plan) }.Concat(parts.Where(p => p.Vertices == null).Select(p => movedPart(p).Box)))
                {
                    Outline outline = new Outline { Closed = true };
                    outline.Add(new Vec2(box[0], box[1]));
                    outline.Add(new Vec2(box[2], box[1]));
                    outline.Add(new Vec2(box[2], box[3]));
                    outline.Add(new Vec2(box[0], box[3]));
                    preview.AddOutline(outline, 0, colour, 0);
                }

                foreach (DrawnPart flex in parts.Where(p => p.Vertices != null))
                    preview.AddPolyline(movedPart(flex).Vertices.Select(v => new Vec2(v[0], v[1])).ToArray(), 0, 3, 0);
            });
            string text = ProposalConfirm.ToText(answer);
            BridgeJsonWriter json = new BridgeJsonWriter().BeginObject().Prop("answer", text)
                .Name("unit").BeginObject()
                .Prop("room", unit.RoomId).Prop("number", (long)unit.Number).Prop("block", unit.BlockName).Prop("draft", unit.Draft)
                .Prop("parts", (long)unit.Parts.Count)
                .EndObject()
                .Name("from").Numbers(Round(unit.X), Round(unit.Y))
                .Name("to").Numbers(Round(unit.X + plan.Dx), Round(unit.Y + plan.Dy))
                .Prop("rotation_deg", Math.Round(unit.RotationDeg + plan.RotateRad * 180.0 / Math.PI, 3))
                .Prop("target_from", how)
                .Name("group_box").Numbers(Round(plan.Box[0]), Round(plan.Box[1]), Round(plan.Box[2]), Round(plan.Box[3]));
            if (how == BridgeMoveUnitArgs.TargetWall)
                json.Prop("wall", args.Wall).Prop("offset_mm", request.OffsetMm);
            if (keep)
            {
                json.Prop("keep_diffusers", true).Prop("sample", sample.Model + " " + sample.Variant);
                WriteTexts(json, "kept", kept.Kept);
                if (kept.DuctId != null)
                    json.Name("rigid_duct").BeginObject().Prop("part", kept.DuctId).Prop("from_mm", Math.Round(kept.LengthMm - kept.ChangeMm, 1))
                        .Prop("to_mm", Math.Round(kept.LengthMm, 1)).Prop("at_minimum", kept.AtMinimum).EndObject();
            }

            WriteTexts(json, "new_warnings", warnings);
            Dictionary<string, double> counts = new Dictionary<string, double> { { "units", 1 }, { "parts", unit.Parts.Count } };
            if (answer != ConfirmAnswer.Yes)
            {
                log.Add("\nNothing was moved.");
                log.Write(json);
                hub.Succeed(work, json.EndObject().ToString(), Outcome(text, counts));
                return;
            }

            if (keep)
            {
                List<string> flexWarnings = new List<string>(), notes = new List<string>();
                int redrawn = UnitMover.MoveKeepingDiffusers(db, unit, sample, kept, plan.Dx, plan.Dy, library.MaxFlex, flexWarnings, notes);
                foreach (string note in notes)
                    log.Add("\nAI bridge, move_unit: " + note + ".");
                foreach (string warning in flexWarnings)
                    log.Add("\nWarning: " + warning);
                json.Prop("flex_redrawn", (long)redrawn);
                WriteTexts(json, "flex_warnings", flexWarnings);
            }
            else
                UnitMover.Apply(db, unit, plan.Dx, plan.Dy, plan.RotateRad, plan.PivotX, plan.PivotY);
            if (unit.Draft && LoadUnitsApp.Instance.Session != null)
                LoadUnitsApp.Instance.Refresh();
            json.Prop("note", keep
                ? "The unit moved, its supply diffusers stayed; the rigid duct between took the move along it (rigid_duct) and the flexible ducts were drawn " +
                  "again between their ends (flex_warnings: over 3000 mm). The checks above are the ones the move adds."
                : "The unit and its parts moved as one rigid group: the assembly (variant, flexible duct lengths) is not fitted again. The checks above " +
                  "are the ones the move adds; the footprints of the parts are their extents.").Prop("undo", Undo);
            log.Write(json);
            hub.Succeed(work, json.EndObject().ToString(), Outcome(text, counts));
        }

        // ---- propose_risers (docs/MEP_RISER_PLAN.md, step R4) -------------------------------------------------

        /// <summary>
        /// HVACMEPRISER for the AI: the kind, pair / single, the duct preset or water options and the name / height / demand of the floors come
        /// from the AI (no settings dialogs; the remembered settings with the AI's fields over them, never saved); the USER picks the floors and
        /// the shaft in CAD, edits and Applies the riser table and answers the last Yes/No. The AI never decides a size. Answer applied /
        /// cancelled / no / esc, with the floors and the blocks as the user left them.
        /// </summary>
        internal static void ProposeRisers(BridgeHub hub, BridgeWork work, Document document)
        {
            BridgeRisersArgs args = work.ArgsAs<BridgeRisersArgs>();
            Messages log = new Messages(document.Editor);
            MepRiserAi ai = new MepRiserAi
            {
                Kind = args.Kind == BridgeRisersArgs.KindWater ? MepRiserKind.Water : args.Kind == BridgeRisersArgs.KindDrain ? MepRiserKind.Drain : MepRiserKind.Duct,
                Pair = args.Pair != false,
                Progress = (stage, text) => hub.Progress(work, stage, text)
            };
            if (args.Preset != null)
            {
                DuctPreset preset;
                if (!Enum.TryParse(args.Preset, true, out preset) || !Enum.IsDefined(typeof(DuctPreset), preset))
                    throw new BridgeException(BridgeErrorCodes.BadArgs, "preset must be supply, return, emergency or process.");
                ai.Preset = preset;
            }

            if (ai.Kind == MepRiserKind.Water)
                ai.Water = WaterSizeOptionsFor(args.ToWaterArgs());
            if (args.SchedulePoint != null)
                ai.Schedule = new Vec2(args.SchedulePoint[0], args.SchedulePoint[1]);
            foreach (BridgeRiserFloorArgs floor in args.Floors ?? new BridgeRiserFloorArgs[0])
            {
                ai.Floors.Add(new MepRiserAiFloor
                {
                    Name = floor.Name,
                    HeightMm = floor.HeightMm,
                    Demand = floor.Demand.HasValue
                        ? floor.Demand.Value.ToString("0.######", CultureInfo.InvariantCulture) + (floor.DemandUnit == "lpm" ? " LPM" : ai.Kind == MepRiserKind.Duct ? "" : " kW")
                        : null
                });
            }

            log.Add("\nAI bridge, propose_risers: " + args.Kind + (ai.Kind == MepRiserKind.Drain ? "" : ai.Pair ? ", pair" : ", single") + ", " +
                ai.Floors.Count.ToString(CultureInfo.InvariantCulture) + " floors named.");
            HvacMepRiserCommand.Run(document, ai);

            BridgeJsonWriter json = new BridgeJsonWriter().BeginObject()
                .Prop("answer", ai.Answer)
                .Prop("kind", args.Kind);
            if (ai.Kind != MepRiserKind.Drain)
                json.Prop("pair", ai.Pair);
            Dictionary<string, double> counts = new Dictionary<string, double>();
            if (ai.Input != null)
            {
                json.Name("risers").BeginArray();
                foreach (MepRiserSpec spec in ai.Input.Specs)
                    json.BeginObject().Prop("id", spec.Id).Prop("code", spec.Code).EndObject();
                json.EndArray().Name("floors").BeginArray();
                foreach (MepRiserFloorInput floor in ai.Input.Floors.Take(MaxRows))
                {
                    json.BeginObject().Prop("name", floor.Core.Name).Prop("height_mm", floor.Core.HeightMm)
                        .Prop("demand", MepRiserOperation.DemandText(ai.Input.Kind, floor.Core)).Prop("source", floor.Source).EndObject();
                }

                json.EndArray();
                counts["floors"] = ai.Input.Floors.Count;
                counts["risers"] = ai.Input.Specs.Count;
            }

            if (ai.Plan != null)
            {
                json.Name("blocks").BeginArray();
                foreach (MepRiserBlock block in ai.Plan.Blocks.Take(MaxRows))
                    json.BeginObject().Prop("id", block.Id).Prop("floor", block.FloorName).Prop("size", block.SizeText).Prop("length_mm", Math.Round(block.LengthMm, 0)).EndObject();
                json.EndArray();
                WriteTexts(json, "warnings", ai.Plan.Warnings);
                counts["blocks"] = ai.Plan.Blocks.Count;
            }

            if (ai.Written != null && ai.Written.Ok)
            {
                json.Name("written").BeginObject()
                    .Prop("blocks", (long)ai.Written.Blocks).Prop("duct_blocks", (long)ai.Written.Ducts).Prop("pipe_blocks", (long)ai.Written.Pipes)
                    .Prop("labels", (long)ai.Written.Labels).Prop("schedule", ai.Written.UsedTable ? "table" : "mtext")
                    .EndObject();
                WriteTexts(json, "notes", ai.Written.Notes);
                json.Prop("undo", Undo);
            }
            else if (ai.Answer == "failed" && ai.Written != null)
                json.Prop("message", ai.Written.Error);
            else if (ai.Answer == "esc")
                json.Prop("message", "The user pressed Esc at a pick or the prompt in CAD; nothing was drawn.");
            else if (ai.Answer == "cancelled")
                json.Prop("message", "The user closed the riser table without applying it; nothing was drawn.");
            log.Write(json);
            hub.Succeed(work, json.EndObject().ToString(), Outcome(ai.Answer, counts));
        }

        // ---- shared -------------------------------------------------------------------------------------------

        private const int MaxRows = 200;

        /// <summary>The selected objects that still exist (an earlier proposal in the same command may have erased some).</summary>
        private static ObjectId[] Live(BridgeSelection selection)
        {
            return selection.Ids.Where(id => !id.IsNull && !id.IsErased).ToArray();
        }

        private static BridgeOutcome Outcome(string answer, Dictionary<string, double> counts)
        {
            return new BridgeOutcome { Answer = answer, Counts = counts };
        }

        private static void WriteTexts(BridgeJsonWriter json, string name, IEnumerable<string> texts)
        {
            json.Name(name).BeginArray();
            foreach (string text in texts.Where(t => !string.IsNullOrWhiteSpace(t)).Take(MaxListed))
                json.String(text.Trim());
            json.EndArray();
        }

        private static double Round(double value)
        {
            return Math.Round(value, 3, MidpointRounding.AwayFromZero);
        }

        /// <summary>The command-line messages of a proposal: written to CAD as they come, and the last ones kept for the reply.</summary>
        private sealed class Messages
        {
            private readonly Editor editor;
            private readonly List<string> kept = new List<string>();

            internal Messages(Editor editor)
            {
                this.editor = editor;
            }

            internal void Add(string text)
            {
                if (string.IsNullOrEmpty(text))
                    return;
                editor.WriteMessage("{0}", text);
                foreach (string line in text.Split('\n'))
                {
                    string trimmed = line.Trim();
                    if (trimmed.Length > 0)
                        kept.Add(trimmed.Length > 300 ? trimmed.Substring(0, 300) : trimmed);
                }
            }

            /// <summary>"messages": the last 20 lines written to the command line.</summary>
            internal void Write(BridgeJsonWriter json)
            {
                json.Name("messages").BeginArray();
                foreach (string line in kept.Skip(Math.Max(0, kept.Count - 20)))
                    json.String(line);
                json.EndArray();
            }
        }
    }
}
