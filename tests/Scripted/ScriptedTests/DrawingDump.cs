using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;

namespace ScriptedTests
{
    // Writes the model space of a drawing as canonical UTF-8 JSON: one object per entity, no handles, numbers rounded
    // to 0.01, entities sorted by their own text. tests\Scripted\compare.py reads it. The code is AutoCAD-first and
    // compiled for ZWCAD through the namespace mapping, so both CADs write the same shape.
    internal static class DrawingDump
    {
        internal static double R(double value)
        {
            double rounded = Math.Round(value, 2, MidpointRounding.AwayFromZero);
            return rounded == 0 ? 0 : rounded;
        }

        internal static string Write(Database db, string scenario, string cad, string cadVersion, string path)
        {
            List<string> entities = new List<string>();
            using (Transaction transaction = db.TransactionManager.StartTransaction())
            {
                BlockTable table = (BlockTable)transaction.GetObject(db.BlockTableId, OpenMode.ForRead);
                BlockTableRecord model = (BlockTableRecord)transaction.GetObject(
                    table[BlockTableRecord.ModelSpace], OpenMode.ForRead);
                foreach (ObjectId id in model)
                {
                    Entity entity = transaction.GetObject(id, OpenMode.ForRead) as Entity;
                    if (entity == null)
                        continue;
                    SortedDictionary<string, object> item;
                    try
                    {
                        item = Describe(transaction, entity);
                    }
                    catch (System.Exception ex)
                    {
                        item = new SortedDictionary<string, object>
                        {
                            { "type", entity.GetType().Name }, { "layer", entity.Layer }, { "error", ex.Message }
                        };
                    }

                    entities.Add(Json.Write(item));
                }

                // Paper space too, only for the scenarios that ask for it (HVACCOPYTOLAYOUTS), so that no other dump changes.
                if (Environment.GetEnvironmentVariable("HVACTEST_DUMP_LAYOUTS") == "1")
                    AddPaperSpace(transaction, db, entities);

                transaction.Commit();
            }

            entities.Sort(StringComparer.Ordinal);
            StringBuilder text = new StringBuilder();
            text.Append("{\"scenario\":").Append(Json.Quote(scenario));
            text.Append(",\"cad\":").Append(Json.Quote(cad));
            text.Append(",\"cadVersion\":").Append(Json.Quote(cadVersion));
            text.Append(",\"entities\":[\n");
            text.Append(string.Join(",\n", entities));
            text.Append("\n]}\n");
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, text.ToString(), new UTF8Encoding(false));
            return text.ToString();
        }

        // Every entity of every paper space layout with "layout" (its name) and "order" (its place in the layout's draw order, 0 = bottom:
        // the SortentsTable when the layout has one, else the record order). Viewports with centre, size and whether a boundary clips them;
        // "groups" = how many groups hold the entity, "fields" = true when it holds a field (both only when there is one).
        private static void AddPaperSpace(Transaction transaction, Database db, List<string> entities)
        {
            DBDictionary layouts = (DBDictionary)transaction.GetObject(db.LayoutDictionaryId, OpenMode.ForRead);
            foreach (DBDictionaryEntry entry in layouts)
            {
                Layout layout = transaction.GetObject(entry.Value, OpenMode.ForRead) as Layout;
                if (layout == null || layout.ModelType)
                    continue;
                BlockTableRecord space = (BlockTableRecord)transaction.GetObject(layout.BlockTableRecordId, OpenMode.ForRead);
                List<ObjectId> ordered = PaperOrder(transaction, space);
                // Page setups and viewport views too, only for the scenarios of the alignment.
                bool setups = Environment.GetEnvironmentVariable("HVACTEST_DUMP_PAGESETUP") == "1";
                if (setups)
                    entities.Add(Json.Write(DescribeLayout(layout, FirstLayout(transaction, layouts))));
                for (int i = 0; i < ordered.Count; i++)
                {
                    Entity entity = transaction.GetObject(ordered[i], OpenMode.ForRead) as Entity;
                    if (entity == null)
                        continue;
                    SortedDictionary<string, object> item;
                    try
                    {
                        item = Describe(transaction, entity);
                        Viewport viewport = entity as Viewport;
                        if (viewport != null)
                        {
                            item["type"] = "VIEWPORT";
                            item["center"] = Pt(viewport.CenterPoint.X, viewport.CenterPoint.Y);
                            item["size"] = new List<object> { R(viewport.Width), R(viewport.Height) };
                            item["clip"] = viewport.NonRectClipOn;
                            if (!viewport.NonRectClipEntityId.IsNull)
                                item["clipby"] = viewport.NonRectClipEntityId.ObjectClass.DxfName;
                            if (setups)
                            {
                                item["view"] = Pt(viewport.ViewCenter.X, viewport.ViewCenter.Y);
                                item["viewheight"] = R(viewport.ViewHeight);
                                item["scale1to"] = viewport.CustomScale > 0 ? R(1 / viewport.CustomScale) : 0;
                                item["twist"] = R(viewport.TwistAngle * 180 / Math.PI);
                                item["displaylock"] = viewport.Locked;
                                item["frozenlayers"] = (double)viewport.GetFrozenLayers().Count;
                            }
                        }

                        int groups = 0;
                        ObjectIdCollection reactors = entity.GetPersistentReactorIds();
                        if (reactors != null)
                            foreach (ObjectId reactor in reactors)
                                if (!reactor.IsNull && !reactor.IsErased && reactor.ObjectClass.DxfName == "GROUP")
                                    groups++;
                        if (groups > 0)
                            item["groups"] = (double)groups;
                        if (entity.HasFields)
                            item["fields"] = true;
                    }
                    catch (System.Exception ex)
                    {
                        item = new SortedDictionary<string, object>
                        {
                            { "type", entity.GetType().Name }, { "layer", entity.Layer }, { "error", ex.Message }
                        };
                    }

                    item["layout"] = layout.LayoutName;
                    item["order"] = (double)i;
                    entities.Add(Json.Write(item));
                }
            }

            AddXrefs(transaction, db, entities);

            // The groups of the drawing: name (an unnamed group is "*A"), selectable, and the layout of every member (sorted).
            DBDictionary groupTable = (DBDictionary)transaction.GetObject(db.GroupDictionaryId, OpenMode.ForRead);
            foreach (DBDictionaryEntry entry in groupTable)
            {
                Group group = transaction.GetObject(entry.Value, OpenMode.ForRead) as Group;
                if (group == null)
                    continue;
                List<string> members = new List<string>();
                foreach (ObjectId id in group.GetAllEntityIds())
                {
                    if (id.IsErased)
                        continue;
                    Entity entity = (Entity)transaction.GetObject(id, OpenMode.ForRead);
                    BlockTableRecord owner = (BlockTableRecord)transaction.GetObject(entity.OwnerId, OpenMode.ForRead);
                    members.Add(owner.IsLayout ? ((Layout)transaction.GetObject(owner.LayoutId, OpenMode.ForRead)).LayoutName : owner.Name);
                }

                members.Sort(StringComparer.Ordinal);
                SortedDictionary<string, object> item = new SortedDictionary<string, object>
                {
                    { "type", "GROUP" },
                    { "name", group.IsAnonymous ? "*A" : entry.Key },
                    { "selectable", group.Selectable },
                    { "members", members }
                };
                entities.Add(Json.Write(item));
            }
        }

        // Every external reference of the drawing: name, file name, attachment or overlay, load status (only drawings with an xref get these).
        private static void AddXrefs(Transaction transaction, Database db, List<string> entities)
        {
            foreach (ObjectId id in (BlockTable)transaction.GetObject(db.BlockTableId, OpenMode.ForRead))
            {
                BlockTableRecord record = (BlockTableRecord)transaction.GetObject(id, OpenMode.ForRead);
                if (!record.IsFromExternalReference)
                    continue;
                entities.Add(Json.Write(new SortedDictionary<string, object>
                {
                    { "type", "XREF" }, { "name", record.Name }, { "file", Path.GetFileName(record.PathName) },
                    { "xref", XrefKind(record) }, { "status", record.XrefStatus.ToString() }
                }));
            }
        }

        private static string XrefKind(BlockTableRecord record)
        {
            return record.IsFromOverlayReference ? "overlay" : "attachment";
        }

        private static Layout FirstLayout(Transaction transaction, DBDictionary layouts)
        {
            Layout first = null;
            foreach (DBDictionaryEntry entry in layouts)
            {
                Layout layout = transaction.GetObject(entry.Value, OpenMode.ForRead) as Layout;
                if (layout != null && !layout.ModelType && (first == null || layout.TabOrder < first.TabOrder))
                    first = layout;
            }

            return first;
        }

        // A layout with its page setup; "differs" = the fields that are not those of the first layout in tab order (the source of the
        // copylayouts_far* scenarios). A field the CAD cannot read is "!".
        private static SortedDictionary<string, object> DescribeLayout(Layout layout, Layout first)
        {
            SortedDictionary<string, object> setup = PageSetup(layout), other = PageSetup(first);
            List<string> differs = new List<string>();
            foreach (KeyValuePair<string, object> field in setup)
                if (Json.Write(field.Value) != Json.Write(other[field.Key]))
                    differs.Add(field.Key);
            return new SortedDictionary<string, object>
            {
                { "type", "LAYOUT" }, { "name", layout.LayoutName }, { "tab", (double)layout.TabOrder }, { "setup", setup }, { "differs", differs }
            };
        }

        private static SortedDictionary<string, object> PageSetup(PlotSettings s)
        {
            SortedDictionary<string, object> setup = new SortedDictionary<string, object>();
            Action<string, Func<object>> add = (name, read) =>
            {
                try
                {
                    setup[name] = read() ?? "";
                }
                catch (System.Exception)
                {
                    setup[name] = "!";
                }
            };
            add("device", () => s.PlotConfigurationName);
            add("paper", () => s.CanonicalMediaName);
            add("units", () => s.PlotPaperUnits.ToString());
            add("area", () => s.PlotType.ToString());
            add("window", () => new List<object> { R(s.PlotWindowArea.MinPoint.X), R(s.PlotWindowArea.MinPoint.Y), R(s.PlotWindowArea.MaxPoint.X), R(s.PlotWindowArea.MaxPoint.Y) });
            add("offset", () => Pt(s.PlotOrigin.X, s.PlotOrigin.Y));
            add("centred", () => s.PlotCentered);
            add("rotation", () => s.PlotRotation.ToString());
            add("standardscale", () => s.UseStandardScale);
            add("scale", () => Pt(s.CustomPrintScale.Numerator, s.CustomPrintScale.Denominator));
            add("styletable", () => s.CurrentStyleSheet);
            add("plotstyles", () => s.PlotPlotStyles);
            add("lineweights", () => s.PrintLineweights);
            add("transparency", () => s.PlotTransparency);
            add("paperspacelast", () => s.DrawViewportsFirst);
            add("setupname", () => s.PlotSettingsName);
            return setup;
        }

        private static List<ObjectId> PaperOrder(Transaction transaction, BlockTableRecord space)
        {
            List<ObjectId> plain = new List<ObjectId>();
            foreach (ObjectId id in space)
                if (!id.IsErased)
                    plain.Add(id);
            if (space.ExtensionDictionary.IsNull)
                return plain;
            DBDictionary dictionary = transaction.GetObject(space.ExtensionDictionary, OpenMode.ForRead) as DBDictionary;
            if (dictionary == null || !dictionary.Contains("ACAD_SORTENTS"))
                return plain;
            DrawOrderTable table = (DrawOrderTable)transaction.GetObject(dictionary.GetAt("ACAD_SORTENTS"), OpenMode.ForRead);
            HashSet<ObjectId> members = new HashSet<ObjectId>(plain);
            HashSet<ObjectId> seen = new HashSet<ObjectId>();
            List<ObjectId> ordered = new List<ObjectId>();
            foreach (ObjectId id in table.GetFullDrawOrder(0))
                if (members.Contains(id) && seen.Add(id))
                    ordered.Add(id);
            foreach (ObjectId id in plain)
                if (seen.Add(id))
                    ordered.Add(id);
            return ordered;
        }

        // Handles differ from drawing to drawing and between CADs; a handle stored in xdata (hex digits with at least
        // one digit, like "12C") is replaced by a marker so that dumps stay comparable.
        private static string ScrubHandle(string text)
        {
            if (text != null && text.Length >= 2 && text.Length <= 8)
            {
                bool hex = true;
                bool digit = false;
                foreach (char c in text)
                {
                    if (c >= '0' && c <= '9')
                        digit = true;
                    else if (!(c >= 'A' && c <= 'F'))
                        hex = false;
                }

                if (hex && digit)
                    return "<handle>";
            }

            return text;
        }

        private static List<object> Pt(double x, double y)
        {
            return new List<object> { R(x), R(y) };
        }

        private static SortedDictionary<string, object> Describe(Transaction transaction, Entity entity)
        {
            SortedDictionary<string, object> item = new SortedDictionary<string, object>();
            item["type"] = entity.GetType().Name;
            item["layer"] = entity.Layer;
            if (!entity.Color.IsByLayer)
                item["color"] = entity.Color.IsByBlock ? "ByBlock" : entity.Color.ColorIndex.ToString(CultureInfo.InvariantCulture);
            if (!string.Equals(entity.Linetype, "ByLayer", StringComparison.OrdinalIgnoreCase))
                item["linetype"] = entity.Linetype;

            Line line = entity as Line;
            Polyline polyline = entity as Polyline;
            BlockReference block = entity as BlockReference;
            DBText text = entity as DBText;
            MText mtext = entity as MText;
            Circle circle = entity as Circle;
            Arc arc = entity as Arc;
            if (line != null)
            {
                item["type"] = "LINE";
                List<List<object>> ends = new List<List<object>>
                {
                    Pt(line.StartPoint.X, line.StartPoint.Y), Pt(line.EndPoint.X, line.EndPoint.Y)
                };
                ends.Sort((a, b) => ((double)a[0] != (double)b[0])
                    ? ((double)a[0]).CompareTo((double)b[0])
                    : ((double)a[1]).CompareTo((double)b[1]));
                item["line"] = new List<object> { ends[0][0], ends[0][1], ends[1][0], ends[1][1] };
            }
            else if (polyline != null)
            {
                item["type"] = "LWPOLYLINE";
                List<object> vertices = new List<object>();
                for (int i = 0; i < polyline.NumberOfVertices; i++)
                {
                    Point2d p = polyline.GetPoint2dAt(i);
                    vertices.Add(new List<object> { R(p.X), R(p.Y), R(polyline.GetBulgeAt(i)) });
                }

                item["vertices"] = vertices;
                item["closed"] = polyline.Closed;
            }
            else if (block != null)
            {
                item["type"] = block is Table ? "ACAD_TABLE" : "INSERT";
                string name = block.Name;
                if (block.IsDynamicBlock)
                {
                    BlockTableRecord definition = (BlockTableRecord)transaction.GetObject(
                        block.DynamicBlockTableRecord, OpenMode.ForRead);
                    name = definition.Name;
                    SortedDictionary<string, object> dyn = new SortedDictionary<string, object>();
                    foreach (DynamicBlockReferenceProperty property in block.DynamicBlockReferencePropertyCollection)
                    {
                        object value = property.Value;
                        if (value is double || value is float || value is int || value is short)
                            dyn[property.PropertyName] = R(Convert.ToDouble(value, CultureInfo.InvariantCulture));
                        else if (value is string)
                            dyn[property.PropertyName] = (string)value;
                    }

                    item["dyn"] = dyn;
                }

                item["block"] = name;
                BlockTableRecord external = transaction.GetObject(block.BlockTableRecord, OpenMode.ForRead) as BlockTableRecord;
                if (external != null && external.IsFromExternalReference)
                    item["xref"] = XrefKind(external);
                item["pos"] = new List<object> { R(block.Position.X), R(block.Position.Y), R(block.Position.Z) };
                item["rot"] = R(block.Rotation * 180.0 / Math.PI);
                item["scale"] = new List<object> { R(block.ScaleFactors.X), R(block.ScaleFactors.Y), R(block.ScaleFactors.Z) };
                if (block.AttributeCollection.Count > 0)
                {
                    SortedDictionary<string, object> attributes = new SortedDictionary<string, object>();
                    foreach (ObjectId attributeId in block.AttributeCollection)
                    {
                        AttributeReference attribute = transaction.GetObject(attributeId, OpenMode.ForRead) as AttributeReference;
                        if (attribute != null)
                            attributes[attribute.Tag] = attribute.TextString;
                    }

                    item["attributes"] = attributes;
                }
            }
            else if (text != null)
            {
                item["type"] = "TEXT";
                item["text"] = text.TextString;
                item["height"] = R(text.Height);
                item["pos"] = Pt(text.Position.X, text.Position.Y);
            }
            else if (mtext != null)
            {
                item["type"] = "MTEXT";
                item["text"] = mtext.Contents;
                item["height"] = R(mtext.TextHeight);
                item["pos"] = Pt(mtext.Location.X, mtext.Location.Y);
            }
            else if (circle != null && arc == null)
            {
                item["type"] = "CIRCLE";
                item["center"] = Pt(circle.Center.X, circle.Center.Y);
                item["radius"] = R(circle.Radius);
            }
            else if (arc != null)
            {
                item["type"] = "ARC";
                item["center"] = Pt(arc.Center.X, arc.Center.Y);
                item["radius"] = R(arc.Radius);
                item["angles"] = new List<object> { R(arc.StartAngle * 180 / Math.PI), R(arc.EndAngle * 180 / Math.PI) };
            }

            ResultBuffer xdata = entity.XData;
            if (xdata != null)
            {
                SortedDictionary<string, object> apps = new SortedDictionary<string, object>();
                string current = null;
                List<object> values = null;
                foreach (TypedValue value in xdata)
                {
                    if (value.TypeCode == (int)DxfCode.ExtendedDataRegAppName)
                    {
                        current = Convert.ToString(value.Value, CultureInfo.InvariantCulture);
                        values = new List<object>();
                        apps[current] = values;
                    }
                    else if (current != null && current.StartsWith("HVACAI_", StringComparison.Ordinal))
                    {
                        object v = value.Value;
                        if (v is double)
                            values.Add(R((double)v));
                        else if (v is short || v is int)
                            values.Add(Convert.ToDouble(v, CultureInfo.InvariantCulture));
                        else if (v is Point3d)
                            values.Add(Pt(((Point3d)v).X, ((Point3d)v).Y));
                        else
                            // The size text of a riser (HVACAI_MEPRISER: "D27") is hex digits like a handle but is compared as written.
                            values.Add(current == "HVACAI_MEPRISER"
                                ? Convert.ToString(v, CultureInfo.InvariantCulture)
                                : ScrubHandle(Convert.ToString(v, CultureInfo.InvariantCulture)));
                    }
                }

                // A draft room (HVACROOMS review window) remembers the searched region, which comes from the pick box of the
                // crossing selection and so depends on the view of the CAD: its four numbers are not compared.
                List<object> draft;
                object draftValues;
                if (apps.TryGetValue("HVACAI_ROOMDRAFT", out draftValues) && (draft = draftValues as List<object>) != null && draft.Count >= 13)
                    for (int i = 9; i < 13; i++)
                        draft[i] = "<region>";
                xdata.Dispose();
                item["xdata"] = apps;
            }

            return item;
        }
    }

    internal static class Json
    {
        internal static string Quote(string s)
        {
            StringBuilder sb = new StringBuilder("\"");
            foreach (char c in s ?? "")
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4"));
                        else sb.Append(c);
                        break;
                }
            }

            return sb.Append('"').ToString();
        }

        internal static string Write(object value)
        {
            StringBuilder sb = new StringBuilder();
            Append(sb, value);
            return sb.ToString();
        }

        private static void Append(StringBuilder sb, object value)
        {
            if (value == null) { sb.Append("null"); return; }
            if (value is string) { sb.Append(Quote((string)value)); return; }
            if (value is bool) { sb.Append((bool)value ? "true" : "false"); return; }
            if (value is double)
            {
                double d = (double)value;
                sb.Append(d == Math.Floor(d) && Math.Abs(d) < 1e15
                    ? ((long)d).ToString(CultureInfo.InvariantCulture)
                    : d.ToString("0.##########", CultureInfo.InvariantCulture));
                return;
            }

            SortedDictionary<string, object> map = value as SortedDictionary<string, object>;
            if (map != null)
            {
                sb.Append('{');
                bool first = true;
                foreach (KeyValuePair<string, object> pair in map)
                {
                    if (!first) sb.Append(',');
                    first = false;
                    sb.Append(Quote(pair.Key)).Append(':');
                    Append(sb, pair.Value);
                }

                sb.Append('}');
                return;
            }

            System.Collections.IEnumerable list = value as System.Collections.IEnumerable;
            if (list != null)
            {
                sb.Append('[');
                bool first = true;
                foreach (object o in list)
                {
                    if (!first) sb.Append(',');
                    first = false;
                    Append(sb, o);
                }

                sb.Append(']');
                return;
            }

            sb.Append(Quote(Convert.ToString(value, CultureInfo.InvariantCulture)));
        }
    }
}
