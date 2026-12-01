using System;
using System.Collections.Generic;
using System.Globalization;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using HvacAiCadAddin.Ducts;
using HvacAiCadAddin.Pipes;
using HvacAiCadAddin.Sizing;

namespace HvacAiCadAddin.Commands
{
    // HVACWATERSIZE (phase B2 of docs/SIZING_REVIEW_PLAN.md, section 3.B): sizes a chilled, condenser or hot water network
    // that is already drawn as single lines. The user selects the LINEs and polylines of ONE network (supply or return) and
    // picks its plant end (chiller, pump or riser). The network is welded as in HVACPIPESIZE (PipeNetwork, no geometry is
    // moved), grown into a tree from the root, the load of each terminal is read from the drawing (FCU / AHU block names
    // and text such as "Water-FCU 2.2 KW", "15 kw", "6.32 LPM", HVACAI_PLACED, an HVAC-NAME OF EQUIPMENTS label) or typed
    // or bulk filled in the table, and WaterSizer picks a steel pipe size for every segment (ASHRAE limits, never smaller
    // toward the plant). Apply moves the pipes onto the template layers EIA_1 <type> DN<n> (imported from the template,
    // never invented; CWS / CWR / HWS / HWR layers are created as in HVACPIPESIZE), cutting curves where the size changes
    // (PipeRunFinder.PlanSplits + PipeDrawingLibrary.ApplyLayers), in one undo group. Cancel writes nothing. The shapes
    // are never changed, so HVACQTO counts the steel rows from the new layers as before.
    public class HvacWaterSizeCommand
    {
        [CommandMethod("HVACWATERSIZE", CommandFlags.UsePickSet)]
        public void HvacWaterSize()
        {
            Document document = Application.DocumentManager.MdiActiveDocument;
            if (document == null)
                return;

            Editor editor = document.Editor;
            try
            {
                Run(document);
            }
            catch (System.Exception ex)
            {
                editor.WriteMessage("\nHVACWATERSIZE stopped: " + ex.Message);
            }
        }

        private static void Run(Document document)
        {
            Database db = document.Database;
            Editor editor = document.Editor;

            // 1. The network: the pickfirst set, or a new selection.
            PromptSelectionResult selection = editor.SelectImplied();
            if (selection.Status != PromptStatus.OK || selection.Value == null || selection.Value.Count == 0)
            {
                SelectionFilter filter = new SelectionFilter(new[]
                {
                    new TypedValue((int)DxfCode.Start, "LINE,LWPOLYLINE")
                });
                selection = editor.GetSelection(filter);
                if (selection.Status != PromptStatus.OK)
                    return;
            }

            Action<string> log = text => editor.WriteMessage("{0}", text);
            List<PipeSource> sources;
            if (!WaterSizeOperation.ReadSources(db, selection.Value.GetObjectIds(), log, out sources))
                return;

            // 2. The root: the plant end of the network.
            PromptPointResult rootResult = editor.GetPoint(new PromptPointOptions(
                "\nPick the plant end of the network (the chiller, pump or riser end, the root): "));
            if (rootResult.Status != PromptStatus.OK)
                return;
            Point3d root = rootResult.Value.TransformBy(editor.CurrentUserCoordinateSystem);

            // 3. The tree.
            WaterNetwork network;
            if (!WaterSizeOperation.BuildNetwork(sources, new Vec2(root.X, root.Y), log, out network))
                return;

            // 4. Settings and the table.
            WaterSizingOutcome outcome = WaterSizingSession.Run(editor, db, network, text => editor.WriteMessage(text));
            if (outcome == null)
            {
                editor.WriteMessage("\nCancelled: nothing was changed.");
                return;
            }

            // 5. Write.
            using (PipeTemplateHolder template = new PipeTemplateHolder(editor))
            {
                string error;
                if (!WaterSizeOperation.Write(db, sources, network, outcome, template.Open, text => editor.WriteMessage(text), out error))
                {
                    editor.WriteMessage("\n" + error + " Nothing was changed.");
                    return;
                }
            }

            foreach (string warning in outcome.Sizing.Warnings)
                editor.WriteMessage("\nWarning: " + warning);
        }
    }

    // The steps of HVACWATERSIZE that need no prompt: the layers, the cuts and the labels. Apart from the layer imports, the
    // curves are changed in one transaction (ApplyLayers) and the labels in a second one; the command is one undo group.
    internal static class WaterSizeOperation
    {
        internal const string LabelApp = "HVACAI_WATERLABEL";
        internal const string LabelLayer = "EIA_1 PIPE ANNOTATIONS";

        /// <summary>The LINEs and polylines of the selection as pipe sources; false (and why, in the log) when none can be used.</summary>
        internal static bool ReadSources(Database db, IEnumerable<ObjectId> ids, Action<string> log, out List<PipeSource> sources)
        {
            int skipped;
            sources = PipeDrawingLibrary.ReadCurves(db, ids, null, out skipped);
            if (sources.Count == 0)
            {
                log("\nNo LINEs or polylines were selected.");
                return false;
            }

            if (skipped > 0)
                log(string.Format(CultureInfo.InvariantCulture, "\n{0} polyline(s) not in the XY plane were left out of the selection.", skipped));
            foreach (PipeSource source in sources)
            {
                if (source.Locked)
                {
                    log(string.Format(CultureInfo.InvariantCulture,
                        "\nThe selection includes a curve on the locked layer {0}. Unlock it first.", source.Curve.Layer));
                    return false;
                }
            }

            return true;
        }

        /// <summary>Welds the network and grows its tree from the node nearest the picked plant end; false when there is nothing to size.</summary>
        internal static bool BuildNetwork(List<PipeSource> sources, Vec2 root, Action<string> log, out WaterNetwork network)
        {
            network = null;
            double weld = PipeSizeSettingsStore.Load().WeldTolerance;
            PipeNetwork net = PipeNetwork.Build(sources.ConvertAll(s => s.Curve), weld);
            int rootNode = WaterNetwork.NearestNode(net, root);
            if (rootNode < 0)
            {
                log("\nThe selection has no pipe segment long enough to use.");
                return false;
            }

            network = WaterNetwork.Build(net, rootNode);
            Vec2 rootAt = net.Nodes[rootNode].Point;
            log(string.Format(CultureInfo.InvariantCulture, "\nRoot at {0}, {1} ({2} mm from the picked point). {3} segment(s), {4} terminal(s).",
                Number(rootAt.X), Number(rootAt.Y), Number(rootAt.DistanceTo(root)), network.Segments.Count, network.Terminals.Count));
            if (network.Segments.Count == 0)
            {
                log("\nThe root has no pipe: nothing to size.");
                return false;
            }

            return true;
        }

        private static string Number(double value)
        {
            return value.ToString("0.###", CultureInfo.InvariantCulture);
        }

        internal static bool Write(
            Database db,
            IList<PipeSource> sources,
            WaterNetwork network,
            WaterSizingOutcome outcome,
            Func<TemplateSource> template,
            Action<string> log,
            out string error)
        {
            error = null;
            WaterSizeOptions options = outcome.Options;
            WaterNetworkSizing sizing = outcome.Sizing;

            // Every size layer must be in the drawing before the cuts.
            Dictionary<int, string> layerOfDn = new Dictionary<int, string>();
            foreach (WaterSegmentSizing row in sizing.Segments)
            {
                int dn = row.Result.Dn;
                if (layerOfDn.ContainsKey(dn))
                    continue;
                string layer;
                string note;
                if (!PipeDrawingLibrary.EnsureLayer(db, options.Kind, "DN" + dn.ToString(CultureInfo.InvariantCulture), template,
                    out layer, out note, out error))
                    return false;
                layerOfDn[dn] = layer;
                if (note != null)
                    log("\n" + note);
            }

            bool labels = options.WriteLabels;
            if (labels)
            {
                string note;
                string labelError;
                if (!PipeDrawingLibrary.EnsureNamedLayer(db, LabelLayer, template, out note, out labelError))
                {
                    log("\n" + labelError + " The labels were not written.");
                    labels = false;
                }
                else if (note != null)
                {
                    log("\n" + note);
                }
            }

            List<MultiLayerSplit> splits = sizing.PlanLayers(network.Net, dn => layerOfDn[dn]);
            ApplySummary summary;
            if (!PipeDrawingLibrary.ApplyLayers(db, sources, splits, out summary, out error))
                return false;

            log(string.Format(CultureInfo.InvariantCulture,
                "\nMoved the network onto {0} size layer(s): {1} curve(s) changed, {2} new piece(s) created.",
                layerOfDn.Count, summary.Curves, summary.NewEntities));
            foreach (WaterSegmentSizing row in sizing.Segments)
            {
                log(string.Format(CultureInfo.InvariantCulture, "\n  S{0}: {1} kW, {2} m3/h, DN{3}, {4} m/s, {5} Pa/m{6}",
                    row.Segment.Index + 1,
                    row.Kw.ToString("0.##", CultureInfo.InvariantCulture),
                    row.Result.FlowM3h.ToString("0.00", CultureInfo.InvariantCulture),
                    row.Result.Dn,
                    row.Result.Velocity.ToString("0.00", CultureInfo.InvariantCulture),
                    row.Result.PaPerM.ToString("0", CultureInfo.InvariantCulture),
                    row.Note.Length > 0 ? " (" + row.Note + ")" : ""));
            }

            if (labels)
            {
                try
                {
                    int written = WriteLabels(db, sources[0].Curve.Elevation, network, sizing, options);
                    log("\nLabels: " + written.ToString(CultureInfo.InvariantCulture) + " written on " + LabelLayer + ".");
                }
                catch (System.Exception ex)
                {
                    log("\nThe labels were not written: " + ex.Message);
                }
            }

            return true;
        }

        private static int WriteLabels(Database db, double elevation, WaterNetwork network, WaterNetworkSizing sizing, WaterSizeOptions options)
        {
            int written = 0;
            ObjectId style = PipeDrawingLibrary.FindTextStyle(db, RefrigSizeWriter.TemplateLabelStyle);
            SizedWriteOptions writeOptions = new SizedWriteOptions
            {
                WriteLabels = true,
                LabelHeight = options.LabelHeight,
                LabelLayer = LabelLayer,
                LabelStyle = style
            };
            using (Transaction transaction = db.TransactionManager.StartTransaction())
            {
                BlockTableRecord space = (BlockTableRecord)transaction.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
                RefrigSizeWriter.EnsureRegApp(transaction, db, LabelApp);
                List<IList<Vec2>> geometry = new List<IList<Vec2>>();
                foreach (WaterSegment segment in network.Segments)
                    geometry.Add(segment.Points);
                RefrigSizeWriter.RemoveOldLabels(transaction, space, geometry, Math.Max(600, 4 * options.LabelHeight),
                    new WriteSummary(), LabelApp);
                foreach (WaterSegmentSizing row in sizing.Segments)
                {
                    SizeLabelPlacement placement;
                    if (!SizeLabels.TryPlace(row.Segment.Points, options.LabelHeight,
                        WaterSizeOptions.LabelText(row.Result.Dn, row.Result.FlowM3h), out placement))
                        continue;
                    RefrigSizeWriter.AddLabel(transaction, db, space, placement, elevation, writeOptions, LabelApp, LabelLayer);
                    written++;
                }

                transaction.Commit();
            }

            return written;
        }
    }
}
