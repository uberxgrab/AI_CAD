using System;
using System.Collections.Generic;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using HvacAiCadAddin.Ducts;
using HvacAiCadAddin.Sizing;

namespace HvacAiCadAddin.Commands
{
    /// <summary>The airflow found at one terminal and where it came from.</summary>
    internal sealed class TerminalReading
    {
        /// <summary>CMH (m3/h), or null when nothing was found.</summary>
        public double? Cmh;
        /// <summary>The water reading (kW, or a water volume) of the water sizing; null when nothing was found.</summary>
        public FlowReading Water;
        /// <summary>"block Supply Hepa_610x610", "text near the end", or empty.</summary>
        public string Source = "";
    }

    // Reads the airflow of the terminals (diffusers, grilles, units) at the leaf ends of a single-line duct tree
    // (docs/SIZING_REVIEW_PLAN.md, section 3.A), in this order: a block at the end whose name, definition text or
    // attribute carries a CMH / m3/h / L/s number (Supply Hepa_*, FCU-n kW, AHU-nn, Fan nnnnCMH), then TEXT / MTEXT
    // near the end ("500 CMH", "250 L/s"). Nothing is read from the room load; a terminal with no reading stays empty
    // for the user to type or bulk fill. Only the current space is searched. The number parsing is FlowText
    // (AutoCAD-free). The water sizing (HVACWATERSIZE) asks for kW / LPM instead (ReadWater): the block name, the text in
    // the definition and the attributes (FlowText.TryWater), the HVACAI_PLACED xdata of the block, an equipment label
    // block (HVAC-NAME OF EQUIPMENTS, within LabelRadius), then TEXT / MTEXT near the end.
    internal static class TerminalReader
    {
        internal const double BlockRadius = 400;
        internal const double TextRadius = 600;
        internal const double LabelRadius = 1500;
        internal const string PlacedApp = "HVACAI_PLACED";
        internal const string LabelBlockName = "HVAC-NAME OF EQUIPMENTS";

        private sealed class BlockItem
        {
            public Vec2 Position;
            public bool HasExtents;
            public double MinX, MinY, MaxX, MaxY;
            public double Cmh;
            public FlowReading Water;
            public bool IsLabel;
            public string Name;
        }

        private sealed class TextItem
        {
            public Vec2 Position;
            public double Cmh;
            public FlowReading Water;
            public string Text;
        }

        /// <summary>The airflow at each point, parallel to points. The drawing is not changed.</summary>
        internal static TerminalReading[] ReadAirflow(Database db, IList<Vec2> points)
        {
            return Read(db, points, false);
        }

        /// <summary>The kW or water volume at each point (TerminalReading.Water), parallel to points.</summary>
        internal static TerminalReading[] ReadWater(Database db, IList<Vec2> points)
        {
            return Read(db, points, true);
        }

        /// <summary>
        /// The diffusers of the current space for HVACDUCTLINE's inline terminals (docs/DUCTLINE_FIX_PLAN.md, L1): block references
        /// whose true name (the dynamic block definition's name) passes AssemblyExtractor.IsDiffuserName, on any layer; xrefs and
        /// nested blocks are not searched. The drawing is not changed.
        /// </summary>
        internal static List<DuctLineDiffuser> ReadDiffusers(Database db)
        {
            List<DuctLineDiffuser> diffusers = new List<DuctLineDiffuser>();
            using (Transaction transaction = db.TransactionManager.StartOpenCloseTransaction())
            {
                BlockTableRecord space = (BlockTableRecord)transaction.GetObject(db.CurrentSpaceId, OpenMode.ForRead);
                foreach (ObjectId id in space)
                {
                    BlockReference block = transaction.GetObject(id, OpenMode.ForRead, false) as BlockReference;
                    if (block == null || block.IsErased)
                        continue;
                    BlockTableRecord definition = transaction.GetObject(block.BlockTableRecord, OpenMode.ForRead) as BlockTableRecord;
                    if (definition == null || definition.IsFromExternalReference || definition.IsLayout)
                        continue;
                    string name = TrueName(transaction, block);
                    if (!HvacAiCadAddin.Units.AssemblyExtractor.IsDiffuserName(name))
                        continue;
                    DuctLineDiffuser diffuser = new DuctLineDiffuser
                    {
                        Point = new Vec2(block.Position.X, block.Position.Y),
                        Name = name
                    };
                    try
                    {
                        Extents3d extents = block.GeometricExtents;
                        diffuser.HasExtents = true;
                        diffuser.Min = new Vec2(extents.MinPoint.X, extents.MinPoint.Y);
                        diffuser.Max = new Vec2(extents.MaxPoint.X, extents.MaxPoint.Y);
                    }
                    catch (Autodesk.AutoCAD.Runtime.Exception)
                    {
                        // No extents: the default footprint is used.
                    }

                    diffusers.Add(diffuser);
                }

                transaction.Commit();
            }

            return diffusers;
        }

        internal static string TrueName(Transaction transaction, BlockReference block)
        {
            try
            {
                if (block.IsDynamicBlock)
                    return ((BlockTableRecord)transaction.GetObject(block.DynamicBlockTableRecord, OpenMode.ForRead)).Name;
            }
            catch (Autodesk.AutoCAD.Runtime.Exception)
            {
                // Keep the plain name.
            }

            return block.Name;
        }

        private static TerminalReading[] Read(Database db, IList<Vec2> points, bool water)
        {
            List<BlockItem> blocks = new List<BlockItem>();
            List<TextItem> texts = new List<TextItem>();
            Collect(db, blocks, texts, water);

            TerminalReading[] result = new TerminalReading[points.Count];
            for (int i = 0; i < points.Count; i++)
                result[i] = ReadAt(points[i], blocks, texts);
            return result;
        }

        private static TerminalReading ReadAt(Vec2 point, List<BlockItem> blocks, List<TextItem> texts)
        {
            TerminalReading reading = new TerminalReading();
            BlockItem bestBlock = null;
            double bestDistance = double.MaxValue;
            foreach (BlockItem block in blocks)
            {
                double distance = block.Position.DistanceTo(point);
                if (block.HasExtents && point.X >= block.MinX && point.X <= block.MaxX
                    && point.Y >= block.MinY && point.Y <= block.MaxY)
                    distance = Math.Min(distance, 0);
                if (distance <= (block.IsLabel ? LabelRadius : BlockRadius) && distance < bestDistance)
                {
                    bestDistance = distance;
                    bestBlock = block;
                }
            }

            if (bestBlock != null)
            {
                reading.Cmh = bestBlock.Cmh;
                reading.Water = bestBlock.Water;
                reading.Source = (bestBlock.IsLabel ? "label " : "block ") + bestBlock.Name;
                return reading;
            }

            TextItem bestText = null;
            bestDistance = double.MaxValue;
            foreach (TextItem text in texts)
            {
                double distance = text.Position.DistanceTo(point);
                if (distance <= TextRadius && distance < bestDistance)
                {
                    bestDistance = distance;
                    bestText = text;
                }
            }

            if (bestText != null)
            {
                reading.Cmh = bestText.Cmh;
                reading.Water = bestText.Water;
                reading.Source = "text \"" + Shorten(bestText.Text) + "\"";
            }

            return reading;
        }

        private static string Shorten(string text)
        {
            string flat = FlowText.Clean(text).Replace('\n', ' ').Replace('\r', ' ').Trim();
            return flat.Length <= 24 ? flat : flat.Substring(0, 24) + "...";
        }

        private static void Collect(Database db, List<BlockItem> blocks, List<TextItem> texts, bool water)
        {
            Dictionary<ObjectId, string> definitionText = new Dictionary<ObjectId, string>();
            using (Transaction transaction = db.TransactionManager.StartOpenCloseTransaction())
            {
                BlockTableRecord space = (BlockTableRecord)transaction.GetObject(db.CurrentSpaceId, OpenMode.ForRead);
                foreach (ObjectId id in space)
                {
                    Entity entity = transaction.GetObject(id, OpenMode.ForRead, false) as Entity;
                    if (entity == null || entity.IsErased)
                        continue;

                    BlockReference block = entity as BlockReference;
                    if (block != null)
                    {
                        AddBlock(transaction, block, definitionText, blocks, water);
                        continue;
                    }

                    string content = null;
                    Vec2 at = new Vec2(0, 0);
                    DBText text = entity as DBText;
                    MText mtext = entity as MText;
                    if (text != null)
                    {
                        content = text.TextString;
                        at = new Vec2(text.Position.X, text.Position.Y);
                    }
                    else if (mtext != null)
                    {
                        content = mtext.Contents;
                        at = new Vec2(mtext.Location.X, mtext.Location.Y);
                    }

                    double cmh;
                    FlowReading found;
                    if (content != null && water && FlowText.TryWater(content, out found))
                        texts.Add(new TextItem { Position = at, Water = found, Text = content });
                    else if (content != null && !water && FlowText.TryAirflow(content, out cmh))
                        texts.Add(new TextItem { Position = at, Cmh = cmh, Text = content });
                }

                transaction.Commit();
            }
        }

        private static void AddBlock(Transaction transaction, BlockReference block,
            Dictionary<ObjectId, string> definitionText, List<BlockItem> blocks, bool water)
        {
            string name = block.Name;
            try
            {
                if (block.IsDynamicBlock)
                {
                    BlockTableRecord dynamic = (BlockTableRecord)transaction.GetObject(block.DynamicBlockTableRecord, OpenMode.ForRead);
                    name = dynamic.Name;
                }
            }
            catch (Autodesk.AutoCAD.Runtime.Exception)
            {
                // Keep the plain name.
            }

            double cmh = 0;
            FlowReading reading = null;
            bool found = Find(name, water, ref cmh, ref reading);
            if (!found)
            {
                string text;
                if (!definitionText.TryGetValue(block.BlockTableRecord, out text))
                {
                    text = DefinitionText(transaction, block.BlockTableRecord);
                    definitionText[block.BlockTableRecord] = text;
                }

                found = Find(text, water, ref cmh, ref reading);
            }

            if (!found)
            {
                foreach (ObjectId attributeId in block.AttributeCollection)
                {
                    AttributeReference attribute = transaction.GetObject(attributeId, OpenMode.ForRead) as AttributeReference;
                    if (attribute != null && Find(attribute.TextString, water, ref cmh, ref reading))
                    {
                        found = true;
                        break;
                    }
                }
            }

            if (!found && water)
            {
                double kw;
                if (TryPlacedKw(block, out kw))
                {
                    reading = new FlowReading { Kind = FlowReadingKind.Kw, Value = kw, Unit = "KW" };
                    found = true;
                }
            }

            if (!found)
                return;

            BlockItem item = new BlockItem
            {
                Position = new Vec2(block.Position.X, block.Position.Y),
                Cmh = cmh,
                Water = reading,
                IsLabel = water && string.Equals(name, LabelBlockName, StringComparison.OrdinalIgnoreCase),
                Name = name
            };
            try
            {
                Extents3d extents = block.GeometricExtents;
                item.HasExtents = true;
                item.MinX = extents.MinPoint.X;
                item.MinY = extents.MinPoint.Y;
                item.MaxX = extents.MaxPoint.X;
                item.MaxY = extents.MaxPoint.Y;
            }
            catch (Autodesk.AutoCAD.Runtime.Exception)
            {
                // No extents: only the insertion point counts.
            }

            blocks.Add(item);
        }

        private static bool Find(string text, bool water, ref double cmh, ref FlowReading reading)
        {
            return water ? FlowText.TryWater(text, out reading) : FlowText.TryAirflow(text, out cmh);
        }

        // The capacity HVACPLACEUNITS stored on the unit: HVACAI_PLACED [1000 room id][1071 index][1040 kW]...
        private static bool TryPlacedKw(BlockReference block, out double kw)
        {
            kw = 0;
            using (ResultBuffer buffer = block.GetXDataForApplication(PlacedApp))
            {
                if (buffer == null)
                    return false;
                foreach (TypedValue value in buffer)
                {
                    if (value.TypeCode == (short)DxfCode.ExtendedDataReal)
                    {
                        kw = Convert.ToDouble(value.Value, System.Globalization.CultureInfo.InvariantCulture);
                        return kw > 0;
                    }
                }
            }

            return false;
        }

        // The text inside a block definition (TEXT, MTEXT, attribute definitions), one line each.
        private static string DefinitionText(Transaction transaction, ObjectId definitionId)
        {
            System.Text.StringBuilder builder = new System.Text.StringBuilder();
            BlockTableRecord definition = (BlockTableRecord)transaction.GetObject(definitionId, OpenMode.ForRead);
            foreach (ObjectId id in definition)
            {
                Entity entity = transaction.GetObject(id, OpenMode.ForRead, false) as Entity;
                if (entity is AttributeDefinition)
                    builder.Append(((AttributeDefinition)entity).TextString).Append('\n');
                else if (entity is DBText)
                    builder.Append(((DBText)entity).TextString).Append('\n');
                else if (entity is MText)
                    builder.Append(((MText)entity).Contents).Append('\n');
            }

            return builder.ToString();
        }
    }
}
