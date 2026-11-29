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
using HvacAiCadAddin.Norm;
using HvacAiCadAddin.Pipes;
using HvacAiCadAddin.Takeoff;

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
            DuctLinePlan plan = DuctLineOperation.Plan(curves, new Vec2(rootWcs.X, rootWcs.Y), settings, log.Add);
            if (!plan.Ok)
                throw new BridgeException(BridgeErrorCodes.Failed, "The network could not be planned from the picked point: " + plan.Error +
                    " Nothing was drawn; ask the user to pick the fan / AHU end of the selected lines and call again.");

            hub.Progress(work, BridgeStages.WaitingYesNo);
            ConfirmAnswer answer = DuctLineOperation.Confirm(editor, plan, settings.Fittings);
            string text = ProposalConfirm.ToText(answer);
            BridgeJsonWriter json = new BridgeJsonWriter().BeginObject().Prop("answer", text);
            WriteDuctPlan(json, plan, options, curves, rootWcs);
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

            DuctLineWriteSummary written = DuctLineOperation.Write(db, plan, options, templatePath, catalog, settings.Fittings, curveIds, log.Add);
            json.Name("written").BeginObject()
                .Prop("runs", (long)written.Runs)
                .Prop("ducts", (long)written.Ducts)
                .Prop("fittings", (long)written.Fittings)
                .Prop("taps", (long)written.Taps)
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
                .Prop("erase_lines", options.EraseLines)
                .EndObject()
                .Name("planned").BeginObject()
                .Prop("runs", (long)(plan.Runs.Count - failed.Count))
                .Prop("runs_failed", (long)failed.Count)
                .Prop("ducts", (long)plan.Runs.Where(r => r.Ok).Sum(r => r.Result.Straights.Count(s => s.Length > 1e-6)))
                .Prop("fittings", (long)plan.Runs.Where(r => r.Ok).Sum(r => r.Result.Fittings.Count))
                .Prop("tees", (long)plan.Tees)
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

            TakeoffRun.Report(path, result, options, reading.SkippedFittings, log.Add);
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

        // ---- shared -------------------------------------------------------------------------------------------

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
