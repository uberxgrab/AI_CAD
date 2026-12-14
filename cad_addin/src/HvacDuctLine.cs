using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using HvacAiCadAddin.Ducts;
using HvacAiCadAddin.Pipes;

namespace HvacAiCadAddin.Commands
{
    // HVACDUCTLINE: draws a single-line duct network (centrelines, as other offices draw them) as duct
    // blocks and fittings, like HVACREFRIG / HVACDRAIN redraw rough pipe networks. The user selects the
    // lines of one system and picks the fan / AHU end. Sizes come from the HVACNORM tags (untagged lines
    // get the dialog's size), the layer from the tag's system (SA -> EIA_1 SUPPLY AIR ...). DuctLinePlanner
    // straightens bends and hops, joins ends and tees, grows the tree and solves each run with the
    // HVACDUCT RouteSolver (elbows, transitions; branches start with a tap on the main's side wall). The
    // result is previewed (green ducts, cyan fittings, red runs that do not fit, yellow reported points)
    // and written on Yes in one undo group; the single lines are erased or kept without their size tag.
    // The steps without UI are in DuctLineOperation, which the AI bridge calls too (docs/PHASE2_PLAN.md).
    public class HvacDuctLineCommand
    {
        [CommandMethod("HVACDUCTLINE", CommandFlags.UsePickSet)]
        public void HvacDuctLine()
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
                document.Editor.WriteMessage("\nHVACDUCTLINE stopped: " + ex.Message);
            }
        }

        private static void Run(Document document)
        {
            Database db = document.Database;
            Editor editor = document.Editor;
            Action<string> log = text => editor.WriteMessage("{0}", text);

            // 1. The single lines of one system.
            PromptSelectionResult selection = editor.SelectImplied();
            if (selection.Status != PromptStatus.OK || selection.Value == null || selection.Value.Count == 0)
            {
                PromptSelectionOptions options = new PromptSelectionOptions
                {
                    MessageForAdding = "\nSelect the single-line ducts of one system: "
                };
                selection = editor.GetSelection(options, DuctLineOperation.CurveFilter());
                if (selection.Status != PromptStatus.OK)
                    return;
            }

            Dictionary<int, ObjectId> curveIds;
            List<DuctLineCurve> curves = DuctLineOperation.ReadCurves(db, selection.Value.GetObjectIds(), out curveIds);
            if (curves.Count == 0)
            {
                log("\nNo lines or polylines were selected.");
                return;
            }

            PromptPointResult rootPick = editor.GetPoint("\nPick the start of the network (the fan / AHU end): ");
            if (rootPick.Status != PromptStatus.OK)
                return;
            Point3d rootWcs = rootPick.Value.TransformBy(editor.CurrentUserCoordinateSystem);

            // 2. Template catalogue (sizes, layers) and the dialog.
            string templatePath = TemplateLocator.GetTemplatePath(editor, false);
            TemplateCatalog catalog = DuctLineOperation.ReadCatalog(templatePath, log);
            List<string> layers = DuctLineOperation.DuctLayers(db, catalog);

            DuctLineOptions options2;
            using (DuctLineForm form = new DuctLineForm(layers, DuctLineOperation.SelectionSummary(curves)))
            {
                if (DialogHost.ShowModal(form) != System.Windows.Forms.DialogResult.OK)
                    return;
                options2 = form.Options;
            }

            DuctLineSettings settings = DuctLineOperation.Settings(options2);

            // 3. Plan (sizes from the tags, one fixed size, or calculated from the airflow with the table).
            DuctLinePlan plan;
            DuctLineWriteExtras extras = null;
            if (options2.SizeMode == DuctLineSizeMode.Calculate)
            {
                plan = DuctLineOperation.PlanCalculated(editor, db, curves, new Vec2(rootWcs.X, rootWcs.Y), settings, log, out extras);
                if (plan == null)
                    return;
            }
            else
            {
                if (options2.SizeMode == DuctLineSizeMode.Fixed)
                    DuctLineOperation.IgnoreTags(curves);
                plan = DuctLineOperation.Plan(db, curves, new Vec2(rootWcs.X, rootWcs.Y), settings, log);
                extras = DuctLineOperation.SizeLabelExtras(options2);
            }

            if (!plan.Ok)
                return;

            // 4. Preview and confirm.
            if (DuctLineOperation.Confirm(editor, plan, settings.Fittings) != ConfirmAnswer.Yes)
            {
                log("\nNothing was drawn.");
                return;
            }

            // 5. Write.
            DuctLineOperation.Write(db, plan, options2, templatePath, catalog, settings.Fittings, curveIds, log, extras);
        }
    }

    // The HVACDUCTLINE steps without dialogs or prompts, shared by the command and the AI bridge. Messages go to
    // the log callback. Write must run in the command that owns the undo group.
    internal static class DuctLineOperation
    {
        /// <summary>The curve types HVACDUCTLINE reads.</summary>
        internal static SelectionFilter CurveFilter()
        {
            return new SelectionFilter(new[]
            {
                new TypedValue((int)DxfCode.Start, "LINE,LWPOLYLINE,POLYLINE,ARC,SPLINE")
            });
        }

        /// <summary>The single lines among the objects (others are skipped), with each curve's object.</summary>
        internal static List<DuctLineCurve> ReadCurves(Database db, IEnumerable<ObjectId> ids, out Dictionary<int, ObjectId> curveIds)
        {
            List<DuctLineCurve> curves = new List<DuctLineCurve>();
            curveIds = new Dictionary<int, ObjectId>();
            using (Transaction transaction = db.TransactionManager.StartOpenCloseTransaction())
            {
                foreach (ObjectId id in ids)
                {
                    Entity entity = transaction.GetObject(id, OpenMode.ForRead) as Entity;
                    if (entity == null)
                        continue;
                    DuctLineCurve curve = DuctLineReader.Read(entity, curves.Count);
                    if (curve == null || curve.Vertices.Count < 2)
                        continue;
                    curveIds[curve.Id] = id;
                    curves.Add(curve);
                }

                transaction.Commit();
            }

            return curves;
        }

        /// <summary>The template's duct sizes and layers, or null (no template, or it cannot be read: logged).</summary>
        internal static TemplateCatalog ReadCatalog(string templatePath, Action<string> log)
        {
            if (templatePath == null)
                return null;
            string catalogError;
            TemplateCatalog catalog = TemplateCatalog.Read(templatePath, out catalogError);
            if (catalog == null)
                log("\n" + catalogError);
            return catalog;
        }

        /// <summary>The duct layers of the drawing and the template, sorted.</summary>
        internal static List<string> DuctLayers(Database db, TemplateCatalog catalog)
        {
            List<string> layers = DuctBlockLibrary.ListDuctLayers(db);
            if (catalog != null)
            {
                foreach (string layer in catalog.DuctLayers)
                {
                    if (!layers.Contains(layer))
                        layers.Add(layer);
                }
            }

            layers.Sort(StringComparer.OrdinalIgnoreCase);
            return layers;
        }

        /// <summary>"n lines selected, m with an HVACNORM size tag (systems ...)."</summary>
        internal static string SelectionSummary(List<DuctLineCurve> curves)
        {
            int tagged = curves.Count(c => c.Size != null);
            string systems = string.Join(", ", curves.Where(c => c.System.Length > 0).Select(c => c.System.ToUpperInvariant()).Distinct());
            return string.Format(CultureInfo.InvariantCulture,
                "{0} lines selected, {1} with an HVACNORM size tag{2}.", curves.Count, tagged,
                systems.Length > 0 ? " (systems " + systems + ")" : "");
        }

        /// <summary>Planner settings from the dialog options (validate them first with DuctLineOptions.IsValid).</summary>
        internal static DuctLineSettings Settings(DuctLineOptions options)
        {
            DuctSize defaultSize;
            options.TryGetSize(out defaultSize);
            return new DuctLineSettings
            {
                WeldTolerance = options.WeldTolerance,
                DefaultSize = defaultSize,
                Fittings = DuctSettingsStore.Load().Fittings,
                FlexToTerminals = options.FlexToTerminals,
                FlexMm = options.FlexMm,
                FlexDiameter = options.FlexDiameter,
                FlexFlatEnd = options.FlexFlatEnd,
                BranchDampers = options.BranchDampers,
                RoundLast = options.RoundLast && options.FlexToTerminals && options.SizeMode == DuctLineSizeMode.Calculate,
                ContinueExisting = options.ContinueExisting
            };
        }

        /// <summary>The open ends of the ducts already drawn near the picked start, or null when the option is off.</summary>
        private static List<DuctLineOpenEnd> OpenEnds(Database db, Vec2 root, DuctLineSettings settings)
        {
            // The network starts at the line end within RootTolerance of the pick; the duct's end is ContinueGap from that at most, and
            // up to half its width to the side.
            return settings.ContinueExisting
                ? DuctBlockLibrary.ReadOpenEnds(db, root, settings.RootTolerance + settings.ContinueGap + 2000) : null;
        }

        /// <summary>
        /// Plans the network from the root point, with the diffusers of the drawing under the ducts as inline terminals.
        /// Reports, and the error when the plan is not Ok, are logged.
        /// </summary>
        internal static DuctLinePlan Plan(Database db, List<DuctLineCurve> curves, Vec2 root, DuctLineSettings settings, Action<string> log)
        {
            return Report(DuctLinePlanner.Plan(curves, root, settings, TerminalReader.ReadDiffusers(db),
                OpenEnds(db, root, settings)), settings, log, true);
        }

        private static DuctLinePlan Report(DuctLinePlan plan, DuctLineSettings settings, Action<string> log, bool sizesFromTags)
        {
            foreach (string report in plan.Reports.Distinct().Take(15))
                log("\n  " + report);
            if (!plan.Ok)
            {
                log("\n" + plan.Error);
                return plan;
            }

            if (sizesFromTags && plan.UntaggedCurves > 0)
                log(string.Format("\n{0} lines have no size tag and use {1}.", plan.UntaggedCurves, settings.DefaultSize.Label));
            return plan;
        }

        /// <summary>Fixed size mode: the HVACNORM size tags are ignored, every line gets the dialog size.</summary>
        internal static void IgnoreTags(List<DuctLineCurve> curves)
        {
            foreach (DuctLineCurve curve in curves)
                curve.Size = null;
        }

        /// <summary>
        /// Calculate mode (phase A2): builds the network, lets the user check the terminals' airflow and the sizes in the
        /// table, sets the sizes on the network and lays the runs out. Null when the user cancels or the network fails.
        /// </summary>
        internal static DuctLinePlan PlanCalculated(Editor editor, Database db, List<DuctLineCurve> curves, Vec2 root,
            DuctLineSettings settings, Action<string> log, out DuctLineWriteExtras extras)
        {
            bool cancelled;
            string error;
            return PlanCalculated(editor, db, curves, root, settings, log, null, out extras, out cancelled, out error);
        }

        /// <summary>
        /// The same with the AI bridge's input (phase E; null = the command): the settings dialog is skipped and the AI's airflows are in
        /// the table. Null result: cancelled = the user closed the table without applying; otherwise error says why the network failed.
        /// </summary>
        internal static DuctLinePlan PlanCalculated(Editor editor, Database db, List<DuctLineCurve> curves, Vec2 root,
            DuctLineSettings settings, Action<string> log, DuctSizingAi ai, out DuctLineWriteExtras extras, out bool cancelled,
            out string error)
        {
            extras = null;
            cancelled = false;
            error = null;
            DuctLineNetwork network = DuctLinePlanner.BuildNetwork(curves, root, settings, TerminalReader.ReadDiffusers(db),
                OpenEnds(db, root, settings));
            if (!network.Ok)
            {
                Report(network.Base, settings, log, false);
                error = network.Base.Error;
                return null;
            }

            DuctSizingOutcome outcome = DuctSizingSession.Run(editor, db, network,
                curves.Where(c => c.System.Length > 0).Select(c => c.System), log, ai,
                settings.FlexToTerminals ? (double?)settings.FlexDiameter : null, settings.RoundLast);
            if (outcome == null)
            {
                log("\nNothing was drawn.");
                cancelled = true;
                return null;
            }

            outcome.Sizing.ApplyTo(network);
            DuctLinePlan plan = Report(DuctLinePlanner.Layout(network, settings), settings, log, false);
            extras = new DuctLineWriteExtras
            {
                FlowTag = outcome.Options.WriteFlowTag,
                Labels = outcome.Options.WriteLabels,
                LabelFlow = outcome.Options.LabelFlow,
                LabelHeight = outcome.Options.LabelHeight
            };
            return plan;
        }

        /// <summary>Tags / fixed modes: the size labels when the option is on, else null (nothing besides the ducts).</summary>
        internal static DuctLineWriteExtras SizeLabelExtras(DuctLineOptions options)
        {
            return options.SizeLabels
                ? new DuctLineWriteExtras { Labels = true, LabelFlow = false, LabelHeight = options.LabelHeight }
                : null;
        }

        /// <summary>Preview of the ducts and fittings (runs that do not fit in red), then Yes/No.</summary>
        internal static ConfirmAnswer Confirm(Editor editor, DuctLinePlan plan, FittingSettings fittingSettings)
        {
            int failed = plan.Runs.Count(run => !run.Ok);
            int ducts = plan.Runs.Where(run => run.Ok).Sum(run => run.Result.Straights.Count(s => s.Length > 1e-6));
            int fittings = plan.Runs.Where(run => run.Ok).Sum(run => run.Result.Fittings.Count);
            int flexes = plan.Runs.Count(run => run.Ok && run.Flex != null);
            int dampers = plan.Runs.Count(run => run.Ok && run.Damper != null);
            string message = string.Format(CultureInfo.InvariantCulture,
                "\n{0} runs: {1} ducts, {2} elbows/transitions, {3} tees{5}; {4} runs do not fit (red). Draw them? [Yes/No] <Yes>: ",
                plan.Runs.Count - failed, ducts, fittings, plan.Tees, failed,
                (flexes > 0 ? ", " + flexes.ToString(CultureInfo.InvariantCulture) + " flexible ducts (magenta)" : "")
                    + (dampers > 0 ? ", " + dampers.ToString(CultureInfo.InvariantCulture) + " volume dampers (yellow)" : ""));
            return ProposalConfirm.Ask(editor, message, preview =>
            {
                foreach (DuctLineRun run in plan.Runs)
                {
                    if (!run.Ok)
                    {
                        preview.AddPolyline(run.Points, run.Elevation, 1, 0);
                        continue;
                    }

                    foreach (RouteStraight straight in run.Result.Straights)
                    {
                        if (straight.Length <= 1e-6)
                            continue;
                        preview.AddOutline(FittingShapes.Straight(straight.Start, straight.Direction, straight.Length,
                            straight.Size.Width), run.Elevation, 3, 0);
                    }

                    foreach (RouteFitting fitting in run.Result.Fittings)
                        preview.AddOutline(fitting.Shape, run.Elevation, 4, 0);

                    if (run.StartsWithTap)
                    {
                        preview.AddOutline(FittingShapes.Tap(run.TapWallPoint, run.TapMainAxis, run.TapOutward,
                            run.Sizes[0], fittingSettings, run.TapMainRound), run.Elevation, 4, 0);
                    }

                    if (run.Damper != null)
                    {
                        foreach (Outline shape in run.Damper.Shapes())
                            preview.AddOutline(shape, run.Elevation, 2, 0);
                    }

                    if (run.Flex != null)
                    {
                        Outline zigzag = new Outline { Closed = false };
                        foreach (double[] vertex in DuctLineWriter.BuildFlex(run.Flex).Vertices)
                            zigzag.Add(new Vec2(vertex[0], vertex[1]), vertex[2]);
                        preview.AddOutline(zigzag, run.Elevation, 6, 0);
                    }
                }

                foreach (Vec2 point in plan.ReportPoints)
                    preview.AddCircle(point, 400, 0, 2);
            });
        }

        /// <summary>
        /// Writes the plan: blocks and fittings on the system's layer (else options.Layer), sizes imported or
        /// cloned from the template; the single lines erased or kept without their size tag.
        /// </summary>
        internal static DuctLineWriteSummary Write(Database db, DuctLinePlan plan, DuctLineOptions options, string templatePath,
            TemplateCatalog catalog, FittingSettings fittings, Dictionary<int, ObjectId> curveIds, Action<string> log,
            DuctLineWriteExtras extras = null)
        {
            Func<DuctLineRun, string> layerOf = run =>
                DuctLinePlanner.LayerForSystem(run.Group) ?? options.Layer;
            TemplateSource template = null;
            string error;
            if (templatePath != null)
                template = TemplateSource.TryOpen(templatePath, out error);
            try
            {
                DuctLineWriteSummary written = DuctLineWriter.Write(db, plan, layerOf, template,
                    catalog == null ? null : catalog.Sizes, fittings, curveIds, options.EraseLines, extras);
                foreach (string note in written.Notes.Distinct().Take(10))
                    log("\n  " + note);
                foreach (string problem in written.Errors.Distinct())
                    log("\n  Not drawn: " + problem);
                log(string.Format("\nHVACDUCTLINE: {0} runs, {1} ducts, {2} elbows/transitions, {3} taps{5}; single lines {4}.",
                    written.Runs, written.Ducts, written.Fittings, written.Taps,
                    options.EraseLines
                        ? written.LinesErased + " erased"
                        : "kept (" + written.TagsCleared + " size tags removed so HVACQTO counts only the blocks)",
                    (written.Flexes > 0 ? ", " + written.Flexes.ToString(CultureInfo.InvariantCulture) + " flexible ducts" : "")
                        + (written.Dampers > 0 ? ", " + written.Dampers.ToString(CultureInfo.InvariantCulture) + " volume dampers (VCD)" : "")));
                return written;
            }
            finally
            {
                if (template != null)
                    template.Dispose();
            }
        }
    }
}
