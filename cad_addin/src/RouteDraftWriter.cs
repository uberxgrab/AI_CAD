using System;
using System.Collections.Generic;
using Autodesk.AutoCAD.Colors;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using HvacAiCadAddin.Ducts;

namespace HvacAiCadAddin.Routes
{
    /// <summary>One draft to write: the kind ("refrig", "drain" or "power") and its tree.</summary>
    internal sealed class RouteDraftSet
    {
        public string Kind;
        public RouteDraftResult Result;

        /// <summary>The points the pipes end at (unit ports or insertion points), in unit order.</summary>
        public List<Vec2> Points = new List<Vec2>();

        /// <summary>
        /// Where each unit's pipe really ends, in unit order: <see cref="Points"/>, except the power wire ends of a facing
        /// pair joined at a cross (<see cref="RouteDraftResult.UnitEnds"/>).
        /// </summary>
        public IList<Vec2> Ends
        {
            get
            {
                Vec2[] ends = Result == null ? null : Result.UnitEnds;
                return ends != null && ends.Length == Points.Count ? (IList<Vec2>)ends : Points;
            }
        }

        /// <summary>The picked trunk line this tree replaces (line mode), or null.</summary>
        public ObjectId Line = ObjectId.Null;
    }

    // Writes the HVACROUTEDRAFT result in one transaction (one undo group): one LWPOLYLINE per tree piece
    // on HVAC-DRAFT-REFRIG / -DRAIN / -POWER (created when missing), each tagged with the HVACAI_DRAFT
    // xdata [1001 app][1000 kind][1000 "units"][1000 handle]...[1000 "ends"][1000 handle]... (DraftTag: the
    // units of the run and the units at the piece's ends). Earlier drafts of the same kind are erased first
    // (DraftReplace.ShouldErase): those touching a unit point, those ending at a selected unit (also at a port
    // picked elsewhere since) and whole earlier runs whose units are all selected again, so running the
    // command again on the same units replaces them. The trunk line picked in the line mode is erased in the same
    // transaction (user decision 10/12).
    internal static class RouteDraftWriter
    {
        /// <summary>A draft piece this close to a unit point (mm) counts as touching it.</summary>
        internal const double TouchTolerance = 1.0;

        internal static string LayerOf(string kind)
        {
            switch (kind)
            {
                case "drain":
                    return RouteDraftSettings.DrainLayer;
                case "power":
                    return RouteDraftSettings.PowerLayer;
                default:
                    return RouteDraftSettings.RefrigLayer;
            }
        }

        internal static short ColorOf(string kind)
        {
            switch (kind)
            {
                case "drain":
                    return RouteDraftSettings.DrainColor;
                case "power":
                    return RouteDraftSettings.PowerColor;
                default:
                    return RouteDraftSettings.RefrigColor;
            }
        }

        private static void EnsureRegApp(Transaction transaction, Database db, string name)
        {
            RegAppTable table = (RegAppTable)transaction.GetObject(db.RegAppTableId, OpenMode.ForRead);
            if (table.Has(name))
                return;
            table.UpgradeOpen();
            RegAppTableRecord record = new RegAppTableRecord { Name = name };
            table.Add(record);
            transaction.AddNewlyCreatedDBObject(record, true);
        }

        private static void EnsureLayer(Transaction transaction, Database db, string name, short colour)
        {
            LayerTable table = (LayerTable)transaction.GetObject(db.LayerTableId, OpenMode.ForRead);
            if (table.Has(name))
                return;
            table.UpgradeOpen();
            LayerTableRecord record = new LayerTableRecord
            {
                Name = name,
                Color = Color.FromColorIndex(ColorMethod.ByAci, colour)
            };
            table.Add(record);
            transaction.AddNewlyCreatedDBObject(record, true);
        }

        /// <summary>
        /// Erases the earlier drafts (entities carrying the HVACAI_DRAFT xdata) of the written kinds that
        /// <see cref="DraftReplace.ShouldErase"/> picks, then writes the new trees tagged with a <see cref="DraftTag"/>.
        /// <paramref name="unitHandles"/> are the handles of the units in the order of each set's
        /// <see cref="RouteDraftSet.Points"/>. The picked trunk lines the trees follow are erased too (<paramref name="trunks"/>),
        /// except on a locked layer (<paramref name="lockedTrunks"/>). Returns false (writing nothing) when there is nothing to write.
        /// </summary>
        internal static bool Write(
            Database db, ObjectId spaceId, IList<RouteDraftSet> sets, IList<Vec2> unitPoints, IList<string> unitHandles,
            IEnumerable<ObjectId> earlier, out int written, out int erased, out int trunks, out int lockedTrunks)
        {
            written = 0;
            erased = 0;
            trunks = 0;
            lockedTrunks = 0;
            int pieces = 0;
            foreach (RouteDraftSet set in sets)
                pieces += set.Result.Polylines.Count;
            if (pieces == 0)
                return false;

            HashSet<string> kinds = new HashSet<string>();
            foreach (RouteDraftSet set in sets)
                kinds.Add(set.Kind);

            using (Transaction transaction = db.TransactionManager.StartTransaction())
            {
                foreach (RouteDraftSet set in sets)
                    EnsureLayer(transaction, db, LayerOf(set.Kind), ColorOf(set.Kind));
                EnsureRegApp(transaction, db, RouteDraftSettings.XDataApp);

                HashSet<string> selected = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                List<string> runUnits = new List<string>();
                foreach (string handle in unitHandles ?? new string[0])
                {
                    if (!string.IsNullOrEmpty(handle) && selected.Add(handle))
                        runUnits.Add(handle);
                }

                erased = EraseEarlier(transaction, earlier, kinds, unitPoints, selected);
                HashSet<ObjectId> lines = new HashSet<ObjectId>();
                foreach (RouteDraftSet set in sets)
                {
                    if (set.Line.IsNull || !set.Result.AlongTrunk || !lines.Add(set.Line))
                        continue;
                    if (EraseTrunk(transaction, set.Line))
                        trunks++;
                    else
                        lockedTrunks++;
                }

                BlockTableRecord space = (BlockTableRecord)transaction.GetObject(spaceId, OpenMode.ForWrite);
                foreach (RouteDraftSet set in sets)
                {
                    foreach (List<Vec2> line in set.Result.Polylines)
                    {
                        if (line.Count < 2)
                            continue;
                        DraftTag tag = new DraftTag
                        {
                            Kind = set.Kind,
                            Units = runUnits.Count <= DraftTag.MaxRunUnits ? runUnits : null,
                            Ends = DraftReplace.EndUnits(line, set.Ends, unitHandles, TouchTolerance)
                        };
                        AddPolyline(transaction, db, space, line, tag);
                        written++;
                    }
                }

                transaction.Commit();
            }

            return written > 0;
        }

        // False when the line stays because its layer is locked. A line that was an earlier draft may be gone already.
        private static bool EraseTrunk(Transaction transaction, ObjectId id)
        {
            if (id.IsErased)
                return true;
            Entity entity = (Entity)transaction.GetObject(id, OpenMode.ForRead);
            if (((LayerTableRecord)transaction.GetObject(entity.LayerId, OpenMode.ForRead)).IsLocked)
                return false;
            entity.UpgradeOpen();
            entity.Erase();
            return true;
        }

        private static void AddPolyline(Transaction transaction, Database db, BlockTableRecord space, List<Vec2> line, DraftTag tag)
        {
            Polyline polyline = new Polyline();
            polyline.SetDatabaseDefaults(db);
            for (int i = 0; i < line.Count; i++)
                polyline.AddVertexAt(i, new Point2d(line[i].X, line[i].Y), 0, 0, 0);
            polyline.Layer = LayerOf(tag.Kind);
            space.AppendEntity(polyline);
            transaction.AddNewlyCreatedDBObject(polyline, true);
            using (ResultBuffer data = new ResultBuffer(new TypedValue((int)DxfCode.ExtendedDataRegAppName, RouteDraftSettings.XDataApp)))
            {
                foreach (string value in tag.ToStrings())
                    data.Add(new TypedValue((int)DxfCode.ExtendedDataAsciiString, value));
                polyline.XData = data;
            }
        }

        private static int EraseEarlier(
            Transaction transaction, IEnumerable<ObjectId> earlier, HashSet<string> kinds, IList<Vec2> unitPoints,
            ICollection<string> selected)
        {
            int erased = 0;
            foreach (ObjectId id in earlier)
            {
                Entity entity = transaction.GetObject(id, OpenMode.ForRead) as Entity;
                if (entity == null || entity.IsErased)
                    continue;
                DraftTag tag = TagOf(entity);
                if (tag == null || !kinds.Contains(tag.Kind))
                    continue;
                if (!DraftReplace.ShouldErase(tag, Touches(entity, unitPoints), selected))
                    continue;
                entity.UpgradeOpen();
                entity.Erase();
                erased++;
            }

            return erased;
        }

        /// <summary>The HVACAI_DRAFT xdata of the entity, or null when it has none.</summary>
        internal static DraftTag TagOf(Entity entity)
        {
            using (ResultBuffer data = entity.GetXDataForApplication(RouteDraftSettings.XDataApp))
            {
                if (data == null)
                    return null;
                List<string> values = new List<string>();
                bool first = true;
                foreach (TypedValue value in data)
                {
                    if (first)
                    {
                        first = false; // the application name
                        continue;
                    }

                    if (value.TypeCode == (int)DxfCode.ExtendedDataAsciiString)
                        values.Add(value.Value as string ?? "");
                }

                return DraftTag.Parse(values);
            }
        }

        private static bool Touches(Entity entity, IList<Vec2> unitPoints)
        {
            List<Point2d> vertices = new List<Point2d>();
            Polyline polyline = entity as Polyline;
            Line line = entity as Line;
            if (polyline != null)
            {
                for (int i = 0; i < polyline.NumberOfVertices; i++)
                    vertices.Add(polyline.GetPoint2dAt(i));
            }
            else if (line != null)
            {
                vertices.Add(new Point2d(line.StartPoint.X, line.StartPoint.Y));
                vertices.Add(new Point2d(line.EndPoint.X, line.EndPoint.Y));
            }

            foreach (Point2d v in vertices)
            {
                foreach (Vec2 u in unitPoints)
                {
                    if (Math.Abs(v.X - u.X) <= TouchTolerance && Math.Abs(v.Y - u.Y) <= TouchTolerance)
                        return true;
                }
            }

            return false;
        }
    }
}
