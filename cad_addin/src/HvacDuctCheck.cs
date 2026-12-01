using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Runtime;
using HvacAiCadAddin.Ducts;
using HvacAiCadAddin.Pipes;
using HvacAiCadAddin.Sizing;

namespace HvacAiCadAddin.Commands
{
    // HVACDUCTCHECK (phase E of docs/SIZING_REVIEW_PLAN.md): a read-only check of duct blocks that are already drawn. The user selects
    // the duct blocks (REC_WxH / Round D) of one network; the airflow of each comes from its HVACAI_FLOW xdata (written by
    // HVACDUCTLINE in the calculate mode), or is typed once for the ducts that have none. For every duct the command prints the size,
    // length, airflow, velocity and Pa/m against the limits of the system preset (the layer's system, else the last preset of the
    // calculate mode), and colours the ducts with transient graphics: green within the limits, yellow a warning (close to a limit or an
    // aspect ratio over its limit), red over a limit, grey no airflow. Nothing is written to the drawing; Enter clears the colours.
    // The evaluation is the AutoCAD-free DuctChecker (DuctSizingCore.cs).
    public class HvacDuctCheckCommand
    {
        [CommandMethod("HVACDUCTCHECK", CommandFlags.UsePickSet)]
        public void HvacDuctCheck()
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
                document.Editor.WriteMessage("\nHVACDUCTCHECK stopped: " + ex.Message);
            }
        }

        private static void Run(Document document)
        {
            Database db = document.Database;
            Editor editor = document.Editor;
            Action<string> log = text => editor.WriteMessage("{0}", text);

            PromptSelectionResult selection = editor.SelectImplied();
            if (selection.Status != PromptStatus.OK || selection.Value == null || selection.Value.Count == 0)
            {
                PromptSelectionOptions options = new PromptSelectionOptions
                {
                    MessageForAdding = "\nSelect the duct blocks of one network to check: "
                };
                selection = editor.GetSelection(options, new SelectionFilter(new[] { new TypedValue((int)DxfCode.Start, "INSERT") }));
                if (selection.Status != PromptStatus.OK)
                    return;
            }

            List<DuctCheckSource> sources = DuctCheckOperation.ReadDucts(db, selection.Value.GetObjectIds());
            if (sources.Count == 0)
            {
                log("\nNo duct blocks (REC_WxH or Round D) were selected.");
                return;
            }

            // The airflow of the ducts that carry no HVACAI_FLOW: typed once (Enter = unknown).
            int untagged = sources.Count(s => !s.Input.FlowCmh.HasValue);
            if (untagged > 0)
            {
                PromptStringOptions ask = new PromptStringOptions(string.Format(CultureInfo.InvariantCulture,
                    "\n{0} duct(s) have no HVACAI_FLOW airflow. Airflow for them (CMH, or 250 L/s; Enter = unknown): ", untagged))
                {
                    AllowSpaces = true
                };
                PromptResult typed = editor.GetString(ask);
                if (typed.Status != PromptStatus.OK && typed.Status != PromptStatus.None)
                    return;
                double cmh;
                if (!string.IsNullOrWhiteSpace(typed.StringResult))
                {
                    if (!FlowText.TryTypedAirflow(typed.StringResult, out cmh))
                    {
                        log("\nThat is not an airflow (type 3600, or 250 L/s). Nothing was checked.");
                        return;
                    }

                    foreach (DuctCheckSource source in sources.Where(s => !s.Input.FlowCmh.HasValue))
                        source.Input.FlowCmh = cmh;
                }
            }

            DuctSizingOptions last = DuctSizingStore.Load();
            DuctPreset? fromLayers = DuctSizingSettings.PresetForSystems(sources.SelectMany(s => DuctCheckOperation.SystemsOfLayer(s.Layer)));
            DuctPreset preset = fromLayers ?? last.Preset;
            DuctSizingSettings settings = last.ToSettings(preset);
            List<DuctCheckRow> rows = DuctChecker.Check(sources.Select(s => s.Input).ToList(), settings);

            log(string.Format(CultureInfo.InvariantCulture,
                "\nHVACDUCTCHECK: {0} duct(s), preset {1} (velocity {2:0.#} / {3:0.#} m/s main / branch{4}).", rows.Count,
                preset.ToString().ToLowerInvariant(), settings.MaxVelocityMain, settings.MaxVelocityBranch,
                settings.UseFriction ? string.Format(CultureInfo.InvariantCulture, ", R {0:0.##} Pa/m", settings.FrictionPaPerM) : ", velocity only"));
            foreach (DuctCheckRow row in rows.Take(MaxLines))
                log("\n  " + DuctChecker.Line(row));
            if (rows.Count > MaxLines)
                log(string.Format(CultureInfo.InvariantCulture, "\n  ... and {0} more.", rows.Count - MaxLines));

            int ok = DuctChecker.Count(rows, DuctCheckStatus.Ok);
            int warning = DuctChecker.Count(rows, DuctCheckStatus.Warning);
            int over = DuctChecker.Count(rows, DuctCheckStatus.Over);
            int noFlow = DuctChecker.Count(rows, DuctCheckStatus.NoFlow);
            string summary = string.Format(CultureInfo.InvariantCulture, "{0} ok, {1} warning, {2} over a limit, {3} without airflow.", ok, warning, over, noFlow);
            log("\nHVACDUCTCHECK: " + summary);
            TestMode.Log("ductcheck: " + rows.Count.ToString(CultureInfo.InvariantCulture) + " ducts, " + summary);

            using (PipeTransients colours = new PipeTransients())
            {
                for (int i = 0; i < rows.Count; i++)
                {
                    DuctGeometry g = sources[i].Geometry;
                    colours.AddOutline(FittingShapes.Straight(g.Start, g.Axis, g.Length, g.Width), sources[i].Elevation, ColourOf(rows[i].Status), 0);
                }

                try
                {
                    editor.UpdateScreen();
                }
                catch (System.Exception)
                {
                    // A refused repaint only delays the colours.
                }

                if (!TestMode.Enabled)
                {
                    editor.GetString(new PromptStringOptions(
                        "\nGreen = within the limits, yellow = warning, red = over a limit, grey = no airflow. Press Enter to clear the colours: ")
                    {
                        AllowSpaces = true
                    });
                }
            }
        }

        private const int MaxLines = 60;

        private static short ColourOf(DuctCheckStatus status)
        {
            switch (status)
            {
                case DuctCheckStatus.Over: return 1;
                case DuctCheckStatus.Warning: return 2;
                case DuctCheckStatus.NoFlow: return 8;
                default: return 3;
            }
        }
    }

    /// <summary>A duct block with its check input, geometry and layer.</summary>
    internal sealed class DuctCheckSource
    {
        public DuctCheckInput Input;
        public DuctGeometry Geometry;
        public double Elevation;
        public string Layer;
    }

    // The steps of HVACDUCTCHECK that read the drawing (nothing is written).
    internal static class DuctCheckOperation
    {
        /// <summary>The system codes whose template layer is this layer (SA -> EIA_1 SUPPLY AIR ...).</summary>
        internal static IEnumerable<string> SystemsOfLayer(string layer)
        {
            foreach (string code in new[] { "SA", "RA", "OA", "EA", "TA", "KE", "SE", "PE", "MA", "PA" })
            {
                string known = DuctLinePlanner.LayerForSystem(code);
                if (known != null && string.Equals(known, layer, StringComparison.OrdinalIgnoreCase))
                    yield return code;
            }
        }

        /// <summary>The duct blocks among the objects (others are skipped), in the order given, with the airflow of their HVACAI_FLOW tag.</summary>
        internal static List<DuctCheckSource> ReadDucts(Database db, IEnumerable<ObjectId> ids)
        {
            List<DuctCheckSource> sources = new List<DuctCheckSource>();
            using (Transaction transaction = db.TransactionManager.StartOpenCloseTransaction())
            {
                foreach (ObjectId id in ids)
                {
                    BlockReference block = transaction.GetObject(id, OpenMode.ForRead) as BlockReference;
                    DuctInfo info;
                    if (block == null || !DuctBlockLibrary.TryReadDuct(transaction, block, out info))
                        continue;
                    sources.Add(new DuctCheckSource
                    {
                        Input = new DuctCheckInput
                        {
                            Size = info.Size,
                            LengthMm = info.Geometry.Length,
                            FlowCmh = ReadFlow(block),
                            Handle = block.Handle.ToString()
                        },
                        Geometry = info.Geometry,
                        Elevation = info.Elevation,
                        Layer = info.Layer
                    });
                }

                transaction.Commit();
            }

            return sources;
        }

        /// <summary>The airflow (CMH) of the HVACAI_FLOW tag [app][m3/h][Pa/m][m/s], or null.</summary>
        internal static double? ReadFlow(Entity entity)
        {
            using (ResultBuffer data = entity.GetXDataForApplication(DuctLineWriteExtras.FlowApp))
            {
                if (data == null)
                    return null;
                TypedValue[] values = data.AsArray();
                for (int i = 1; i < values.Length; i++)
                {
                    if (values[i].TypeCode == (short)DxfCode.ExtendedDataReal)
                        return (double)values[i].Value;
                }
            }

            return null;
        }
    }
}
