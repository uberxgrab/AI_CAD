using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using HvacAiCadAddin.Sizing;

namespace HvacAiCadAddin.Commands
{
    // HVACSUMTEXT: adds up the numbers of the selected TEXT / MTEXT per unit (SumTextCore.cs), prints the totals and the skipped texts, then asks
    // for a point to write the total in the look of the first summed text (Enter or Esc = nothing is written). One unit: a TEXT; several: one
    // MTEXT with a line per unit. Every prompt can be answered from a script, so there is no test mode here.
    public class HvacSumTextCommand
    {
        [CommandMethod("HVACSUMTEXT", CommandFlags.Modal | CommandFlags.UsePickSet)]
        public void HvacSumText()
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
                document.Editor.WriteMessage("{0}", "\nHVACSUMTEXT stopped: " + ex.Message);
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
                PromptSelectionOptions options = new PromptSelectionOptions { MessageForAdding = "\nSelect the texts to add up: " };
                selection = editor.GetSelection(options, new SelectionFilter(new[] { new TypedValue((int)DxfCode.Start, "TEXT,MTEXT") }));
                if (selection.Status == PromptStatus.Cancel)
                    return;
            }

            List<KeyValuePair<ObjectId, string>> texts = selection.Status == PromptStatus.OK
                ? SumTextOperation.Read(db, selection.Value.GetObjectIds())
                : new List<KeyValuePair<ObjectId, string>>();
            if (texts.Count == 0)
            {
                log("\nNo TEXT or MTEXT was selected.");
                return;
            }

            SumTextResult result = SumText.Sum(texts.Select(t => t.Value).ToList());
            log("\n" + (result.Totals.Count > 0 ? result.TotalLine : "None of the selected texts holds a number to add up."));
            if (result.Skipped.Count > 0)
                log("\n" + result.SkippedLine);
            if (result.Totals.Count == 0)
                return;

            ObjectId first = texts[result.First].Key;
            string locked = SumTextOperation.LockedLayer(db, first);
            if (locked != null)
            {
                log(string.Format(CultureInfo.InvariantCulture, "\nThe layer \"{0}\" of the first text is locked: the total cannot be written there.", locked));
                return;
            }

            PromptPointResult picked = editor.GetPoint(new PromptPointOptions(
                "\nPoint to write " + string.Join("; ", result.Totals.Select(t => t.Text)) + " (Enter = do not write it): ")
            {
                AllowNone = true
            });
            if (picked.Status != PromptStatus.OK)
                return;

            SumTextOperation.Write(db, first, result, picked.Value.TransformBy(editor.CurrentUserCoordinateSystem));
        }
    }

    // The steps of HVACSUMTEXT that read and write the drawing.
    internal static class SumTextOperation
    {
        /// <summary>The TEXT and MTEXT among the objects with their content (MTEXT: the plain text of the CAD, lines kept), in the order given.</summary>
        internal static List<KeyValuePair<ObjectId, string>> Read(Database db, IEnumerable<ObjectId> ids)
        {
            List<KeyValuePair<ObjectId, string>> texts = new List<KeyValuePair<ObjectId, string>>();
            using (Transaction transaction = db.TransactionManager.StartOpenCloseTransaction())
            {
                foreach (ObjectId id in ids)
                {
                    DBObject entity = transaction.GetObject(id, OpenMode.ForRead);
                    DBText text = entity as DBText;
                    MText mtext = entity as MText;
                    if (text != null && !(text is AttributeDefinition))
                        texts.Add(new KeyValuePair<ObjectId, string>(id, text.TextString));
                    else if (mtext != null)
                        texts.Add(new KeyValuePair<ObjectId, string>(id, mtext.Text));
                }

                transaction.Commit();
            }

            return texts;
        }

        /// <summary>The layer of the entity when it is locked, else null.</summary>
        internal static string LockedLayer(Database db, ObjectId id)
        {
            using (Transaction transaction = db.TransactionManager.StartOpenCloseTransaction())
            {
                Entity entity = (Entity)transaction.GetObject(id, OpenMode.ForRead);
                LayerTableRecord layer = (LayerTableRecord)transaction.GetObject(entity.LayerId, OpenMode.ForRead);
                string locked = layer.IsLocked ? layer.Name : null;
                transaction.Commit();
                return locked;
            }
        }

        /// <summary>Writes the totals at a world point in the current space with the layer, colour, style, height, plane and rotation of a text.</summary>
        internal static void Write(Database db, ObjectId like, SumTextResult result, Point3d at)
        {
            using (Transaction transaction = db.TransactionManager.StartTransaction())
            {
                Entity source = (Entity)transaction.GetObject(like, OpenMode.ForRead);
                DBText text = source as DBText;
                MText mtext = source as MText;
                ObjectId styleId = text != null ? text.TextStyleId : mtext.TextStyleId;
                double height = text != null ? text.Height : mtext.TextHeight;
                double rotation = text != null ? text.Rotation : mtext.Rotation;
                Vector3d normal = text != null ? text.Normal : mtext.Normal;

                Entity total;
                if (result.Totals.Count == 1)
                {
                    TextStyleTableRecord style = (TextStyleTableRecord)transaction.GetObject(styleId, OpenMode.ForRead);
                    DBText line = new DBText();
                    line.SetDatabaseDefaults(db);
                    line.Normal = normal;
                    line.TextStyleId = styleId;
                    line.Height = height;
                    line.WidthFactor = text != null ? text.WidthFactor : style.XScale;
                    line.Oblique = text != null ? text.Oblique : style.ObliquingAngle;
                    line.Rotation = rotation;
                    line.Position = at;
                    line.TextString = result.Totals[0].Text;
                    total = line;
                }
                else
                {
                    MText lines = new MText();
                    lines.SetDatabaseDefaults(db);
                    lines.Normal = normal;
                    lines.TextStyleId = styleId;
                    lines.TextHeight = height;
                    lines.Attachment = AttachmentPoint.TopLeft;
                    lines.Rotation = rotation;
                    lines.Location = at;
                    lines.Contents = string.Join("\\P", result.Totals.Select(t => t.Text));
                    total = lines;
                }

                total.LayerId = source.LayerId;
                total.Color = source.Color;
                BlockTableRecord space = (BlockTableRecord)transaction.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
                space.AppendEntity(total);
                transaction.AddNewlyCreatedDBObject(total, true);
                transaction.Commit();
            }
        }
    }
}
