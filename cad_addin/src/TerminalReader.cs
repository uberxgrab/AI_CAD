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
        /// <summary>"block Supply Hepa_610x610", "text near the end", or empty.</summary>
        public string Source = "";
    }

    // Reads the airflow of the terminals (diffusers, grilles, units) at the leaf ends of a single-line duct tree
    // (docs/SIZING_REVIEW_PLAN.md, section 3.A), in this order: a block at the end whose name, definition text or
    // attribute carries a CMH / m3/h / L/s number (Supply Hepa_*, FCU-n kW, AHU-nn, Fan nnnnCMH), then TEXT / MTEXT
    // near the end ("500 CMH", "250 L/s"). Nothing is read from the room load; a terminal with no reading stays empty
    // for the user to type or bulk fill. Only the current space is searched. The number parsing is FlowText
    // (AutoCAD-free). Shared with the planned water sizing, which will ask for kW / LPM instead.
    internal static class TerminalReader
    {
        internal const double BlockRadius = 400;
        internal const double TextRadius = 600;

        private sealed class BlockItem
        {
            public Vec2 Position;
            public bool HasExtents;
            public double MinX, MinY, MaxX, MaxY;
            public double Cmh;
            public string Name;
        }

        private sealed class TextItem
        {
            public Vec2 Position;
            public double Cmh;
            public string Text;
        }

        /// <summary>The airflow at each point, parallel to points. The drawing is not changed.</summary>
        internal static TerminalReading[] ReadAirflow(Database db, IList<Vec2> points)
        {
            List<BlockItem> blocks = new List<BlockItem>();
            List<TextItem> texts = new List<TextItem>();
            Collect(db, blocks, texts);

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
                if (distance <= BlockRadius && distance < bestDistance)
                {
                    bestDistance = distance;
                    bestBlock = block;
                }
            }

            if (bestBlock != null)
            {
                reading.Cmh = bestBlock.Cmh;
                reading.Source = "block " + bestBlock.Name;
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
                reading.Source = "text \"" + Shorten(bestText.Text) + "\"";
            }

            return reading;
        }

        private static string Shorten(string text)
        {
            string flat = FlowText.Clean(text).Replace('\n', ' ').Replace('\r', ' ').Trim();
            return flat.Length <= 24 ? flat : flat.Substring(0, 24) + "...";
        }

        private static void Collect(Database db, List<BlockItem> blocks, List<TextItem> texts)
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
                        AddBlock(transaction, block, definitionText, blocks);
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
                    if (content != null && FlowText.TryAirflow(content, out cmh))
                        texts.Add(new TextItem { Position = at, Cmh = cmh, Text = content });
                }

                transaction.Commit();
            }
        }

        private static void AddBlock(Transaction transaction, BlockReference block,
            Dictionary<ObjectId, string> definitionText, List<BlockItem> blocks)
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

            double cmh;
            bool found = FlowText.TryAirflow(name, out cmh);
            if (!found)
            {
                string text;
                if (!definitionText.TryGetValue(block.BlockTableRecord, out text))
                {
                    text = DefinitionText(transaction, block.BlockTableRecord);
                    definitionText[block.BlockTableRecord] = text;
                }

                found = FlowText.TryAirflow(text, out cmh);
            }

            if (!found)
            {
                foreach (ObjectId attributeId in block.AttributeCollection)
                {
                    AttributeReference attribute = transaction.GetObject(attributeId, OpenMode.ForRead) as AttributeReference;
                    if (attribute != null && FlowText.TryAirflow(attribute.TextString, out cmh))
                    {
                        found = true;
                        break;
                    }
                }
            }

            if (!found)
                return;

            BlockItem item = new BlockItem
            {
                Position = new Vec2(block.Position.X, block.Position.Y),
                Cmh = cmh,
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
