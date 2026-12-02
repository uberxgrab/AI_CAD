using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Runtime;
using HvacAiCadAddin.Norm;
using HvacAiCadAddin.Takeoff;

namespace HvacAiCadAddin.Commands
{
    /// <summary>
    /// Creates an Excel-compatible SpreadsheetML workbook from the pickfirst set or
    /// a new selection. Drawing units are assumed to be millimetres.
    /// </summary>
    public class HvacQuantityTakeoffCommand
    {
        [CommandMethod("HVACQTO", CommandFlags.UsePickSet)]
        public void CreateQuantityTakeoff()
        {
            Document document = Application.DocumentManager.MdiActiveDocument;
            if (document == null)
                return;

            Editor editor = document.Editor;
            Action<string> log = text => editor.WriteMessage("{0}", text);
            PromptSelectionResult selection = editor.SelectImplied();
            if (selection.Status != PromptStatus.OK || selection.Value == null || selection.Value.Count == 0)
            {
                selection = editor.GetSelection(TakeoffReader.Filter());
                if (selection.Status != PromptStatus.OK)
                    return;
            }

            TakeoffOptions options;
            using (TakeoffSettingsForm form = new TakeoffSettingsForm())
            {
                if (DialogHost.ShowModal(form) != System.Windows.Forms.DialogResult.OK)
                    return;
                options = form.Options;
            }

            string workbookPath = TakeoffRun.AskWorkbookPath(editor, TakeoffRun.DefaultFileName);
            if (workbookPath == null)
                return;

            TakeoffReading reading;
            Database database = document.Database;
            using (Transaction transaction = database.TransactionManager.StartTransaction())
            {
                reading = TakeoffReader.Read(transaction, selection.Value.GetObjectIds());
                transaction.Commit();
            }

            TakeoffResult result = TakeoffAggregator.Aggregate(reading.Blocks, reading.Curves, options);
            string error;
            if (!TakeoffRun.Export(workbookPath, result, out error))
            {
                log(string.Format("\nCould not write workbook: {0}", error));
                return;
            }

            TakeoffRun.Report(workbookPath, result, options, reading.SkippedFittings, log, reading.SkippedDrafts);
        }
    }

    /// <summary>What HVACQTO reads from the selected objects: blocks, curves and the generated fittings it skips.</summary>
    internal sealed class TakeoffReading
    {
        internal readonly List<TakeoffBlockInput> Blocks = new List<TakeoffBlockInput>();
        internal readonly List<TakeoffCurveInput> Curves = new List<TakeoffCurveInput>();
        /// <summary>Fittings drawn by HVACDUCT/HVACDUCTALIGN (HVACAI_FITTING): not taken off and not reported.</summary>
        internal int SkippedFittings;
        /// <summary>Draft units and draft assembly parts of an open HVACLOADUNITS review (HVACAI_UNITDRAFT / HVACAI_UNITPARTDRAFT): not taken off.</summary>
        internal int SkippedDrafts;
    }

    // Reads the takeoff input from drawing objects, shared by HVACQTO and the AI bridge (export_boq).
    internal static class TakeoffReader
    {
        // Registered xdata application on fittings drawn by the duct commands
        // (see AGENTS.md, "Drafting commands").
        private const string FittingXDataApp = "HVACAI_FITTING";
        private const string RiserXDataApp = "HVACAI_MEPRISER";
        // Unit families (step U6 of docs/UNIT_FAMILIES_PLAN.md): placed units, committed assembly parts and the review drafts (UnitSettings).
        private const string PlacedXDataApp = "HVACAI_PLACED";
        private const string UnitPartXDataApp = "HVACAI_UNITPART";
        private static readonly string[] DraftXDataApps = { "HVACAI_UNITDRAFT", "HVACAI_UNITPARTDRAFT" };

        /// <summary>The object types HVACQTO asks for when nothing is preselected.</summary>
        internal static SelectionFilter Filter()
        {
            return new SelectionFilter(new[]
            {
                new TypedValue((int)DxfCode.Start, "INSERT,LINE,LWPOLYLINE,POLYLINE,SPLINE,ARC")
            });
        }

        /// <summary>Blocks and curve lengths of the objects; tables and other types are ignored.</summary>
        internal static TakeoffReading Read(Transaction transaction, IEnumerable<ObjectId> ids)
        {
            TakeoffReading reading = new TakeoffReading();
            foreach (ObjectId id in ids)
            {
                if (id.IsNull)
                    continue;

                Entity entity = transaction.GetObject(id, OpenMode.ForRead) as Entity;
                if (entity == null || entity is Table)
                    continue;

                // Only committed units and parts count: the drafts of an open HVACLOADUNITS review are left out.
                if (IsDraft(entity))
                {
                    reading.SkippedDrafts++;
                    continue;
                }

                BlockReference block = entity as BlockReference;
                if (block != null)
                {
                    reading.Blocks.Add(ReadBlock(block, transaction));
                    continue;
                }

                // Fittings drawn by HVACDUCT/HVACDUCTALIGN are not taken off
                // (user decision) and are not reported as unexported curves.
                if (IsGeneratedFitting(entity))
                {
                    reading.SkippedFittings++;
                    continue;
                }

                string partKind = ReadUnitPartKind(entity);
                if (partKind != null)
                {
                    // a part of a unit assembly: a flexible duct counts the distance from its first to its last vertex (the profile's
                    // flexible duct length; the zigzag symbol itself is much longer)
                    Curve partCurve = entity as Curve;
                    double chord = partCurve == null ? 0 : partCurve.StartPoint.DistanceTo(partCurve.EndPoint);
                    reading.Curves.Add(new TakeoffCurveInput(entity.Layer, chord) { UnitPartKind = partKind });
                    continue;
                }

                double length;
                if (entity is Line)
                    length = ((Line)entity).Length;
                else if (entity is Polyline)
                    length = ((Polyline)entity).Length;
                else if (entity is Polyline2d || entity is Polyline3d || entity is Spline || entity is Arc)
                    length = GetCurveLength(entity);
                else
                    continue;

                // HVACNORM size tags (pipes kept on another office's layer, single-line ducts).
                reading.Curves.Add(new TakeoffCurveInput(entity.Layer, length) { Tag = NormWriter.ReadTag(entity) });
            }

            return reading;
        }

        private static TakeoffBlockInput ReadBlock(BlockReference block, Transaction transaction)
        {
            TakeoffBlockInput input = new TakeoffBlockInput(GetEffectiveBlockName(block, transaction));
            input.Riser = ReadRiser(block);
            input.Layer = block.Layer;
            input.UnitPartKind = ReadUnitPartKind(block);
            input.UnitKw = ReadPlacedKw(block);
            foreach (ObjectId id in block.AttributeCollection)
            {
                AttributeReference attribute = transaction.GetObject(id, OpenMode.ForRead) as AttributeReference;
                if (attribute != null)
                    input.AddAttribute(attribute.Tag, attribute.TextString);
            }
            if (!block.IsDynamicBlock)
                return input;

            foreach (DynamicBlockReferenceProperty property in block.DynamicBlockReferencePropertyCollection)
            {
                try
                {
                    input.AddDynamicProperty(property.PropertyName,
                        Convert.ToString(property.Value, CultureInfo.InvariantCulture));
                    if (string.Equals(property.PropertyName, "Distance3", StringComparison.OrdinalIgnoreCase))
                        input.Distance3 = Convert.ToDouble(property.Value, CultureInfo.InvariantCulture);
                }
                catch
                {
                    // A property value that AutoCAD cannot expose as text is omitted.
                }
            }
            return input;
        }

        /// <summary>The HVACAI_MEPRISER xdata of a riser block (HVACMEPRISER, HVACRISER c-sec option): code, size text, segment length mm.</summary>
        private static TakeoffRiserInput ReadRiser(BlockReference block)
        {
            using (ResultBuffer data = block.GetXDataForApplication(RiserXDataApp))
            {
                if (data == null)
                    return null;
                List<TypedValue> values = new List<TypedValue>(data.AsArray());
                if (values.Count < 4 || !(values[1].Value is string) || !(values[2].Value is string) || !(values[3].Value is double))
                    return null;
                return new TakeoffRiserInput((string)values[1].Value, (string)values[2].Value, (double)values[3].Value);
            }
        }

        /// <summary>The kind of the HVACAI_UNITPART tag ([room id][unit number][kind][part id]), "" when it has no kind, null when untagged.</summary>
        private static string ReadUnitPartKind(Entity entity)
        {
            using (ResultBuffer data = entity.GetXDataForApplication(UnitPartXDataApp))
            {
                if (data == null)
                    return null;
                TypedValue[] values = data.AsArray();
                return values.Length > 3 && values[3].Value is string ? ((string)values[3].Value).Trim() : "";
            }
        }

        /// <summary>The nominal kW of the HVACAI_PLACED tag ([room id][index][kW][n][of]), or null.</summary>
        private static double? ReadPlacedKw(BlockReference block)
        {
            using (ResultBuffer data = block.GetXDataForApplication(PlacedXDataApp))
            {
                if (data == null)
                    return null;
                TypedValue[] values = data.AsArray();
                return values.Length > 3 && values[3].Value is double ? (double?)(double)values[3].Value : null;
            }
        }

        private static bool IsDraft(Entity entity)
        {
            foreach (string app in DraftXDataApps)
            {
                using (ResultBuffer data = entity.GetXDataForApplication(app))
                {
                    if (data != null)
                        return true;
                }
            }

            return false;
        }

        private static string GetEffectiveBlockName(BlockReference block, Transaction transaction)
        {
            ObjectId nameId = block.IsDynamicBlock ? block.DynamicBlockTableRecord : block.BlockTableRecord;
            BlockTableRecord definition = transaction.GetObject(nameId, OpenMode.ForRead) as BlockTableRecord;
            return definition == null ? "(unknown block)" : definition.Name;
        }

        private static bool IsGeneratedFitting(Entity entity)
        {
            using (ResultBuffer data = entity.GetXDataForApplication(FittingXDataApp))
            {
                return data != null;
            }
        }

        private static double GetCurveLength(Entity entity)
        {
            Curve curve = entity as Curve;
            if (curve == null)
                return 0;
            try
            {
                return curve.GetDistanceAtParameter(curve.EndParam) -
                    curve.GetDistanceAtParameter(curve.StartParam);
            }
            catch
            {
                return 0;
            }
        }
    }

    // Writes and reports the HVACQTO workbook, shared by HVACQTO and the AI bridge (export_boq).
    internal static class TakeoffRun
    {
        internal const string DefaultFileName = "HVAC_Quantity_Takeoff.xml";
        private const int MaxReportedLayers = 10;

        /// <summary>
        /// The CAD's Save dialog for the workbook (on the command line when FILEDIA is 0); null when cancelled.
        /// In test mode the file goes to HVACAI_TEST_WORK without asking. Must run in a command.
        /// </summary>
        internal static string AskWorkbookPath(Editor editor, string initialFileName)
        {
            if (TestMode.Enabled)
                return TestMode.OutputPath(DefaultFileName);

            PromptSaveFileOptions saveOptions = new PromptSaveFileOptions(
                "\nSave HVAC quantity workbook")
            {
                Filter = "Excel XML Workbook (*.xml)|*.xml",
                DialogCaption = "Save HVAC quantity takeoff",
                InitialFileName = initialFileName
            };
            PromptFileNameResult file = editor.GetFileNameForSave(saveOptions);
            return file.Status == PromptStatus.OK ? file.StringResult : null;
        }

        /// <summary>Writes the workbook; false with the reason when the file cannot be written (open in Excel?).</summary>
        internal static bool Export(string path, TakeoffResult result, out string error)
        {
            try
            {
                TakeoffWorkbookWriter.Write(path, result);
                error = null;
                return true;
            }
            catch (System.Exception exception)
            {
                error = exception.Message;
                return false;
            }
        }

        /// <summary>The summary HVACQTO prints after saving.</summary>
        internal static void Report(string path, TakeoffResult result, TakeoffOptions options, int skippedFittings, Action<string> log,
            int skippedDrafts = 0)
        {
            log(string.Format(
                "\nHVAC takeoff saved: {0}\nEquipment rows: {1}; duct sizes: {2}; copper rows: {3}; uPVC rows: {4}; steel rows: {5}; other pipe rows: {6}",
                path, result.EquipmentRows.Count, result.DuctSizeRows.Count,
                result.CopperRows.Count, result.UpvcRows.Count, result.SteelRows.Count, result.OtherRows.Count));
            if (result.TaggedCurveCount > 0)
                log(string.Format("\nCurves sized by HVACNORM tags: {0}", result.TaggedCurveCount));
            log(string.Format("\nCurves not exported: {0}", result.NotExportedCurveCount));
            if (result.NotExportedLayers.Count > 0)
            {
                log(string.Format(" (layers: {0})",
                    string.Join(", ", result.NotExportedLayers.Take(MaxReportedLayers))));
            }
            if (skippedFittings > 0)
                log(string.Format("\nGenerated duct fittings skipped: {0}", skippedFittings));
            if (skippedDrafts > 0)
                log(string.Format("\nReview drafts not taken off (HVACLOADUNITS not committed): {0}", skippedDrafts));
            if (result.FlexRows.Count > 0)
            {
                log(string.Format("\nFlexible ducts of unit assemblies: {0} m",
                    TakeoffClassifier.FormatNumber(result.FlexRows.Sum(row => row.LengthMeters))));
            }
            if (result.SkippedAssemblyOutlineCount > 0)
                log(string.Format("\nUnit assembly outlines / transitions not taken off: {0}", result.SkippedAssemblyOutlineCount));
            log(string.Format("\nHVAC_PUMP blocks excluded: {0}", result.ExcludedPumpBlockCount));
            log(string.Format("\nDucts below the first band: {0}", result.DuctsBelowFirstBandCount));
            log(string.Format("\nContingency factor: {0}; shaft rows added: {1}",
                TakeoffClassifier.FormatNumber(options.ContingencyFactor), options.ShaftPipes.Count));
        }
    }
}
