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
using HvacAiCadAddin.Units;

namespace HvacAiCadAddin.Commands
{
    // HVACFLEXDUCT: draws flexible ducts as the zigzag symbol of the template samples (FlexDuctCore, the same code the unit placement uses).
    // Two modes (user request 10/12):
    //   - points: the start, then any number of bend points; Enter ends the duct at the last point. The whole symbol follows the cursor
    //     (PointMonitor + transient graphics as in HVACDUCT, so osnap, ortho and typed points work). Legs are joined by arcs of radius D.
    //   - [Line]: a picked LINE / LWPOLYLINE / ARC / SPLINE becomes the centre line of the duct and is erased; repeats until Enter.
    // The diameter comes from a `VCD D250` block at a picked point (the template's diffusers carry no neck size) or a flexible duct at the
    // start, else it is the last value of the session (250 mm at first); [Diameter] sets it by hand. [Flat] / [Round] chooses the shape of the
    // far end, a flat cap like the start's or the round end (the first one), remembered in the session. The layer is the air layer (EIA_1 SUPPLY
    // AIR / RETURN AIR ...) of the followed line, else of the object at the start, else at the end, else asked [Supply/Return].
    // The duct is tagged HVACAI_UNITPART [room][unit][flex][x<n>] like a flexible duct of an assembly, so HVACQTO counts its centre line; when
    // a picked object belongs to a unit (its assembly part or the unit itself) the duct joins that unit's assembly (moves with it, a draft in
    // an open HVACLOADUNITS review), else room "" and unit 0. Lengths over 3000 mm or under 300 mm are drawn with a warning. One undo group.
    // Test mode: HVACAI_TEST_SETTINGS\HVACFLEXDUCT.settings replaces the picks (FlexDuctInput).
    public class HvacFlexDuctCommand
    {
        /// <summary>How far (mm) from a picked point an object still counts as the one picked (as AssemblyExtractor.FlexEndTol).</summary>
        private const double PickTolerance = AssemblyExtractor.FlexEndTol;

        private const string Undrawn = "\nNothing was drawn.";

        private static double _lastDiameter = FlexDuctCore.DefaultDiameter;

        // The far end is a flat cap like the start's (user request 11/12). The keyword is not "End", which is the osnap typed at a point prompt.
        private static bool _flatEnd;

        private static string EndKeyword { get { return _flatEnd ? "Round" : "Flat"; } }

        private static string EndText { get { return _flatEnd ? ", flat end" : ""; } }

        private static bool SwitchEnd(Editor editor, string keyword)
        {
            if (keyword != EndKeyword)
                return false;
            _flatEnd = !_flatEnd;
            editor.WriteMessage(_flatEnd ? "\nThe far end is now flat, like the start." : "\nThe far end is now round.");
            return true;
        }

        [CommandMethod("HVACFLEXDUCT", CommandFlags.Modal)]
        public void HvacFlexDuct()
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
                document.Editor.WriteMessage("\nHVACFLEXDUCT stopped: " + ex.Message);
                TestMode.Log("HVACFLEXDUCT stopped: " + ex);
            }
        }

        // What is at a picked point: a block or polyline of model space, with its unit tag when it has one.
        private sealed class Picked
        {
            public string Name = "";
            public string Layer = "";
            public double Diameter;
            public bool Draft;
            public string RoomId;
            public int Unit;
            public string RoomKey;

            public bool InUnit { get { return RoomId != null; } }
        }

        // The diameter of the next duct: the last one, until a VCD / flexible duct at a picked point or the user tells another.
        private sealed class Size
        {
            public double Value = _lastDiameter;

            /// <summary>Told by the user or by a picked object: later objects do not change it.</summary>
            public bool Known;

            public void Offer(Editor editor, Picked picked)
            {
                if (Known || picked == null || !(picked.Diameter > 0))
                    return;
                Known = true;
                Value = picked.Diameter;
                if (editor != null)
                    editor.WriteMessage(string.Format(CultureInfo.InvariantCulture, "\nDiameter {0:0} mm from {1}.", Value,
                        picked.Name.Length > 0 ? picked.Name : "the flexible duct there"));
            }

            public void Ask(Editor editor)
            {
                PromptDoubleResult typed = editor.GetDouble(new PromptDoubleOptions("\nDiameter of the flexible duct (mm)")
                {
                    DefaultValue = Value, UseDefaultValue = true, AllowNegative = false, AllowZero = false
                });
                if (typed.Status != PromptStatus.OK)
                    return;
                Value = typed.Value;
                Known = true;
            }
        }

        private static void Run(Document document)
        {
            Editor editor = document.Editor;
            Database db = document.Database;
            FlexDuctInput input = TestMode.Enabled ? TestMode.LoadSettings("HVACFLEXDUCT.settings", FlexDuctInput.Parse, (FlexDuctInput)null) : null;
            if (input != null && (input.Line != null || input.Points() != null))
            {
                RunInput(db, editor, input);
                return;
            }

            // In the prompts below the CAD prints nothing that stands after the [keywords], so every hint comes before them.
            Matrix3d ucs = editor.CurrentUserCoordinateSystem;
            Size size = new Size();
            while (true)
            {
                PromptPointResult first = editor.GetPoint(new PromptPointOptions(string.Format(CultureInfo.InvariantCulture,
                    "\nFlexible duct D{0:0}{1}. Start point (box outlet, VCD or duct end) or [Line/Diameter/{2}]: ", size.Value, EndText, EndKeyword),
                    "Line Diameter " + EndKeyword)
                {
                    AllowNone = true
                });
                if (first.Status == PromptStatus.Keyword && first.StringResult == "Diameter")
                {
                    size.Ask(editor);
                    continue;
                }

                if (first.Status == PromptStatus.Keyword && SwitchEnd(editor, first.StringResult))
                    continue;
                if (first.Status == PromptStatus.Keyword)
                    FollowLines(db, editor, size);
                else if (first.Status == PromptStatus.OK)
                    DrawPoints(db, editor, size, first.Value.TransformBy(ucs), ucs);
                return;
            }
        }

        // ---- the points mode

        private static void DrawPoints(Database db, Editor editor, Size size, Point3d start, Matrix3d ucs)
        {
            List<double[]> points = new List<double[]> { new[] { start.X, start.Y } };
            size.Offer(editor, Find(db, points[0], true));
            using (FlexPreview preview = new FlexPreview(editor, points, size))
            {
                while (true)
                {
                    double[] last = points[points.Count - 1];
                    PromptPointOptions next = new PromptPointOptions(string.Format(CultureInfo.InvariantCulture,
                        points.Count > 1 ? "\nNext point (D{0:0}{1}), Enter to finish, or [Undo/Diameter/{2}]: "
                            : "\nNext point (D{0:0}{1}) or [Undo/Diameter/{2}]: ",
                        size.Value, EndText, EndKeyword), "Undo Diameter " + EndKeyword)
                    {
                        UseBasePoint = true, BasePoint = new Point3d(last[0], last[1], start.Z).TransformBy(ucs.Inverse()), UseDashedLine = true,
                        AllowNone = true
                    };
                    PromptPointResult picked;
                    preview.Begin(ucs);
                    try
                    {
                        picked = editor.GetPoint(next);
                    }
                    finally
                    {
                        preview.End();
                    }

                    if (picked.Status == PromptStatus.Keyword)
                    {
                        if (picked.StringResult == "Diameter")
                            size.Ask(editor);
                        else if (SwitchEnd(editor, picked.StringResult))
                            continue;
                        else if (points.Count > 1)
                            points.RemoveAt(points.Count - 1);
                        else
                            editor.WriteMessage("\nOnly the start point is left; Esc cancels the command.");
                        continue;
                    }

                    if (picked.Status == PromptStatus.None)
                        break;
                    if (picked.Status != PromptStatus.OK)
                    {
                        editor.WriteMessage(Undrawn);
                        return;
                    }

                    Point3d world = picked.Value.TransformBy(ucs);
                    double[] point = { world.X, world.Y };
                    if (FlexDuctCore.Distance(last, point) < 1e-6)
                        continue;
                    points.Add(point);
                    size.Offer(editor, Find(db, point, false));
                }
            }

            if (points.Count < 2)
            {
                editor.WriteMessage(Undrawn);
                return;
            }

            string asked = null;
            Draw(db, editor, points, size.Value, null, 0, ref asked);
        }

        // Shows the duct through the picked points and the cursor while GetPoint waits. A failure here must never stop the user picking.
        private sealed class FlexPreview : IDisposable
        {
            /// <summary>Above this many diameters only the centre line is shown (the cursor far away before a zoom).</summary>
            private const double MaxDiameters = 100;

            private readonly Editor _editor;
            private readonly List<double[]> _points;
            private readonly Size _size;
            private readonly PipeTransients _shown = new PipeTransients();
            private OrthoCursor _cursor;
            private bool _attached;

            public FlexPreview(Editor editor, List<double[]> points, Size size)
            {
                _editor = editor;
                _points = points;
                _size = size;
            }

            public void Begin(Matrix3d ucs)
            {
                _cursor = new OrthoCursor(ucs);
                _editor.PointMonitor += OnPointMonitor;
                _attached = true;
                Show(null);
            }

            public void End()
            {
                if (_attached)
                    _editor.PointMonitor -= OnPointMonitor;
                _attached = false;
                _shown.Clear();
            }

            private void OnPointMonitor(object sender, PointMonitorEventArgs e)
            {
                try
                {
                    if (!e.Context.PointComputed)
                        return;
                    double[] last = _points[_points.Count - 1];
                    Vec2 cursor = _cursor.At(e, new Vec2(last[0], last[1]));
                    Show(new[] { cursor.X, cursor.Y });
                }
                catch (System.Exception)
                {
                    _shown.Clear();
                }
            }

            private void Show(double[] cursor)
            {
                try
                {
                    _shown.Clear();
                    List<double[]> points = new List<double[]>(_points);
                    if (cursor != null && FlexDuctCore.Distance(points[points.Count - 1], cursor) > 1e-6)
                        points.Add(cursor);
                    if (points.Count < 2)
                        return;

                    double length = 0;
                    Outline outline = new Outline { Closed = false };
                    for (int i = 0; i < points.Count; i++)
                    {
                        length += i == 0 ? 0 : FlexDuctCore.Distance(points[i - 1], points[i]);
                        outline.Add(new Vec2(points[i][0], points[i][1]), 0);
                    }

                    if (length <= MaxDiameters * _size.Value)
                    {
                        outline = new Outline { Closed = false };
                        foreach (double[] vertex in FlexDuctCore.BuildAlong(points, _size.Value, _flatEnd).Vertices)
                            outline.Add(new Vec2(vertex[0], vertex[1]), vertex[2]);
                    }

                    _shown.AddOutline(outline, 0, 3, 0);
                }
                catch (System.Exception)
                {
                    _shown.Clear();
                }
            }

            public void Dispose()
            {
                End();
                _shown.Dispose();
            }
        }

        // ---- the line mode

        private static void FollowLines(Database db, Editor editor, Size typed)
        {
            string role = null;
            while (true)
            {
                PromptEntityOptions options = new PromptEntityOptions(string.Format(CultureInfo.InvariantCulture,
                    "\nFlexible duct D{0:0}{1}. Select a line to follow (it is erased), Enter to finish, or [Diameter/{2}]: ", typed.Value, EndText,
                    EndKeyword), "Diameter " + EndKeyword)
                {
                    AllowNone = true
                };
                options.SetRejectMessage("\nSelect a line, polyline, arc or spline.");
                options.AddAllowedClass(typeof(Line), true);
                options.AddAllowedClass(typeof(Polyline), true);
                options.AddAllowedClass(typeof(Arc), true);
                options.AddAllowedClass(typeof(Spline), true);
                PromptEntityResult picked = editor.GetEntity(options);
                if (picked.Status == PromptStatus.Keyword)
                {
                    if (!SwitchEnd(editor, picked.StringResult))
                        typed.Ask(editor);
                    continue;
                }

                if (picked.Status == PromptStatus.Error)
                    continue;     // nothing under the pick box
                if (picked.Status != PromptStatus.OK)
                    return;
                if (!Follow(db, editor, picked.ObjectId, typed, ref role))
                    return;
            }
        }

        // One duct along the curve, which is erased. False when the user cancelled the layer question.
        private static bool Follow(Database db, Editor editor, ObjectId id, Size typed, ref string role)
        {
            string refused, lineLayer;
            double elevation;
            List<double[]> points = ReadLine(db, id, typed.Value, out lineLayer, out elevation, out refused);
            if (points == null)
            {
                editor.WriteMessage("\n" + refused);
                TestMode.Log("HVACFLEXDUCT refused: " + refused);
                return true;
            }

            // each line has its own ends: a VCD found here is not the diameter of the next line
            Size size = new Size { Value = typed.Value, Known = typed.Known };
            size.Offer(editor, Find(db, points[0], true));
            size.Offer(editor, Find(db, points[points.Count - 1], false));
            return Draw(db, editor, points, size.Value, new Followed { Id = id, Layer = lineLayer }, elevation, ref role);
        }

        private sealed class Followed
        {
            public ObjectId Id;
            public string Layer;
        }

        // The centre line {x, y, bulge} of the curve, or null and why it cannot be a flexible duct.
        private static List<double[]> ReadLine(Database db, ObjectId id, double diameter, out string layer, out double elevation, out string refused)
        {
            List<double[]> points = new List<double[]>();
            refused = null;
            using (Transaction transaction = db.TransactionManager.StartOpenCloseTransaction())
            {
                Curve curve = (Curve)transaction.GetObject(id, OpenMode.ForRead);
                layer = curve.Layer;
                elevation = 0;
                Polyline polyline = curve as Polyline;
                if (curve.OwnerId != SymbolUtilityServices.GetBlockModelSpaceId(db))
                    refused = "The line is not in model space.";
                else if (((LayerTableRecord)transaction.GetObject(curve.LayerId, OpenMode.ForRead)).IsLocked)
                    refused = "The line is on the locked layer " + layer + ".";
                else if (curve.Closed)
                    refused = "A closed line cannot be a flexible duct.";
                else if (polyline != null && FlexDuctCore.EndsOf(Vertices(polyline)) != null)
                    refused = "This is already a flexible duct.";
                if (refused != null)
                {
                    transaction.Commit();     // as in CurveAt
                    return null;
                }

                elevation = curve.StartPoint.Z;
                Arc arc = curve as Arc;
                if (polyline != null)
                {
                    double side = polyline.Normal.Z < 0 ? -1 : 1;
                    for (int i = 0; i < polyline.NumberOfVertices; i++)
                    {
                        Point3d p = polyline.GetPoint3dAt(i);
                        points.Add(new[] { p.X, p.Y, side * polyline.GetBulgeAt(i) });
                    }
                }
                else if (arc != null)
                {
                    double sweep = arc.EndAngle - arc.StartAngle;
                    if (sweep < 0)
                        sweep += 2 * Math.PI;
                    points.Add(new[] { arc.StartPoint.X, arc.StartPoint.Y, (arc.Normal.Z < 0 ? -1 : 1) * Math.Tan(sweep / 4) });
                    points.Add(new[] { arc.EndPoint.X, arc.EndPoint.Y, 0 });
                }
                else
                {
                    // a line: its ends; a spline: points eight to a diameter
                    double length = curve.GetDistanceAtParameter(curve.EndParam);
                    int steps = curve is Line ? 1 : (int)Math.Min(40000, Math.Max(32, Math.Ceiling(length / diameter * 8)));
                    for (int i = 0; i <= steps; i++)
                    {
                        Point3d p = i == 0 ? curve.StartPoint : i == steps ? curve.EndPoint : curve.GetPointAtDist(length * i / steps);
                        points.Add(new[] { p.X, p.Y, 0 });
                    }
                }

                transaction.Commit();
            }

            return points;
        }

        // ---- both modes

        // Draws the duct (and erases the followed line in the same transaction). False when the user cancelled the layer question, whose
        // answer is kept in role for the next line.
        private static bool Draw(Database db, Editor editor, List<double[]> points, double diameter, Followed line, double elevation, ref string role)
        {
            FlexDuct flex;
            try
            {
                flex = FlexDuctCore.BuildAlong(points, diameter, _flatEnd);
            }
            catch (ArgumentException ex)
            {
                editor.WriteMessage("\nHVACFLEXDUCT: " + ex.Message);
                TestMode.Log("HVACFLEXDUCT not drawn: " + ex.Message);
                return true;
            }

            Picked atStart = Find(db, points[0], true);
            Picked atEnd = Find(db, points[points.Count - 1], false);

            // the air layer of the line, else of what was picked, else supply / return
            string layer = line != null && FlexDuctCore.RoleOfLayer(line.Layer) != null ? line.Layer
                : atStart != null && FlexDuctCore.RoleOfLayer(atStart.Layer) != null ? atStart.Layer
                : atEnd != null && FlexDuctCore.RoleOfLayer(atEnd.Layer) != null ? atEnd.Layer : null;
            if (layer == null)
            {
                if (role == null && !TestMode.Enabled)
                {
                    PromptKeywordOptions which = new PromptKeywordOptions("\nAir side of the flexible duct [Supply/Return]: ", "Supply Return")
                    {
                        AllowNone = true
                    };
                    which.Keywords.Default = "Supply";
                    PromptResult answer = editor.GetKeywords(which);
                    if (answer.Status != PromptStatus.OK && answer.Status != PromptStatus.None)
                    {
                        editor.WriteMessage(Undrawn);
                        return false;
                    }

                    role = answer.Status == PromptStatus.OK ? answer.StringResult : "Supply";
                }

                layer = FlexDuctCore.LayerOfRole(role);
            }

            _lastDiameter = diameter;
            Picked owner = atStart != null && atStart.InUnit ? atStart : atEnd != null && atEnd.InUnit ? atEnd : null;
            string partId = Write(db, editor, flex, layer, owner, elevation, line == null ? ObjectId.Null : line.Id);
            editor.WriteMessage(string.Format(CultureInfo.InvariantCulture,
                "\nHVACFLEXDUCT: flexible duct D{0:0}{7} on {1}, {2:0} mm along its centre line ({3} cells), part {4}{5}{6}.",
                diameter, layer, flex.PathMm, flex.Cells, partId,
                owner == null ? " (no unit)" : " of unit " + owner.Unit.ToString(CultureInfo.InvariantCulture) + " in room " + owner.RoomId,
                line == null ? "" : "; the line was erased", EndText));
            foreach (string warning in flex.Warnings)
                editor.WriteMessage("\nWarning: " + warning);
            return true;
        }

        // Test mode: the picks and answers from HVACFLEXDUCT.settings.
        private static void RunInput(Database db, Editor editor, FlexDuctInput input)
        {
            Size size = new Size();
            _flatEnd = input.FlatEnd;
            if (input.Diameter > 0)
            {
                size.Value = input.Diameter;
                size.Known = true;
            }

            string role = input.Role;
            if (input.Line != null)
            {
                TestMode.Log("HVACFLEXDUCT settings: line");
                ObjectId id = CurveAt(db, input.Line);
                if (id.IsNull)
                    TestMode.Log("HVACFLEXDUCT: no line at the point of the settings");
                else
                    Follow(db, editor, id, size, ref role);
                return;
            }

            List<double[]> points = input.Points();
            TestMode.Log("HVACFLEXDUCT settings: start, end" + (points.Count == 3 ? ", bend" : points.Count > 3 ? ", " + (points.Count - 2) + " bends" : ""));
            size.Offer(editor, Find(db, points[0], true));
            size.Offer(editor, Find(db, points[points.Count - 1], false));
            Draw(db, editor, points, size.Value, null, 0, ref role);
        }

        private static ObjectId CurveAt(Database db, double[] point)
        {
            using (Transaction transaction = db.TransactionManager.StartOpenCloseTransaction())
            {
                BlockTableRecord space = (BlockTableRecord)transaction.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(db), OpenMode.ForRead);
                foreach (ObjectId id in space)
                {
                    Curve curve = transaction.GetObject(id, OpenMode.ForRead) as Curve;
                    if (curve == null)
                        continue;
                    Point3d near = curve.GetClosestPointTo(new Point3d(point[0], point[1], curve.StartPoint.Z), false);
                    if (FlexDuctCore.Distance(new[] { near.X, near.Y }, point) >= 1)
                        continue;
                    transaction.Commit();     // on ZWCAD the duct drawn afterwards was undone without it (docs/TESTING.md)
                    return id;
                }

                transaction.Commit();
            }

            return ObjectId.Null;
        }

        /// <summary>The vertices {x, y} of a polyline.</summary>
        internal static List<double[]> Vertices(Polyline polyline)
        {
            List<double[]> vertices = new List<double[]>();
            for (int i = 0; i < polyline.NumberOfVertices; i++)
            {
                Point2d p = polyline.GetPoint2dAt(i);
                vertices.Add(new[] { p.X, p.Y });
            }

            return vertices;
        }

        // The block (else the polyline) of model space nearest to the point within the pick tolerance, with what it tells the duct; null when none.
        private static Picked Find(Database db, double[] point, bool start)
        {
            Picked best = null;
            double bestDistance = double.MaxValue, bestArea = double.MaxValue;
            bool bestIsBlock = false;
            using (Transaction transaction = db.TransactionManager.StartOpenCloseTransaction())
            {
                BlockTableRecord space = (BlockTableRecord)transaction.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(db), OpenMode.ForRead);
                foreach (ObjectId id in space)
                {
                    string dxf = id.ObjectClass.DxfName;
                    if (id.IsErased || (dxf != "INSERT" && dxf != "LWPOLYLINE"))
                        continue;
                    Entity entity = transaction.GetObject(id, OpenMode.ForRead) as Entity;
                    if (entity == null)
                        continue;
                    double distance, area;
                    try
                    {
                        Extents3d box = entity.GeometricExtents;
                        double dx = Math.Max(0, Math.Max(box.MinPoint.X - point[0], point[0] - box.MaxPoint.X));
                        double dy = Math.Max(0, Math.Max(box.MinPoint.Y - point[1], point[1] - box.MaxPoint.Y));
                        distance = Math.Sqrt(dx * dx + dy * dy);
                        area = (box.MaxPoint.X - box.MinPoint.X) * (box.MaxPoint.Y - box.MinPoint.Y);
                    }
                    catch (System.Exception)
                    {
                        continue;
                    }

                    // a block before a polyline, then the nearer one, then the smaller one (a box inside the extents of its unit)
                    bool isBlock = entity is BlockReference;
                    if (distance > PickTolerance)
                        continue;
                    bool better = best == null || (isBlock && !bestIsBlock)
                        || (isBlock == bestIsBlock && (distance < bestDistance - 1e-6 || (distance <= bestDistance + 1e-6 && area < bestArea)));
                    if (!better)
                        continue;

                    Picked picked = Describe(transaction, entity, start);
                    if (picked == null)
                        continue;
                    best = picked;
                    bestDistance = distance;
                    bestArea = area;
                    bestIsBlock = isBlock;
                }

                transaction.Commit();
            }

            return best;
        }

        private static Picked Describe(Transaction transaction, Entity entity, bool start)
        {
            Picked picked = new Picked { Layer = entity.Layer };
            BlockReference block = entity as BlockReference;
            if (block != null)
            {
                picked.Name = block.IsDynamicBlock
                    ? ((BlockTableRecord)transaction.GetObject(block.DynamicBlockTableRecord, OpenMode.ForRead)).Name : block.Name;
                picked.Diameter = FlexDuctCore.DiameterOfName(picked.Name);
            }
            else
            {
                Polyline polyline = (Polyline)entity;
                if (polyline.Closed)
                    return null;
                FlexEnds ends = FlexDuctCore.EndsOf(Vertices(polyline));
                if (ends == null)
                    return null;     // only a flexible duct counts among the polylines (a room outline is no end of a duct)
                if (start)
                    picked.Diameter = ends.Diameter;
            }

            ReadUnit(entity, picked);
            return picked;
        }

        // The unit a picked object belongs to: its assembly part tag (placed or draft) or the unit's own tag.
        private static void ReadUnit(Entity entity, Picked picked)
        {
            TypedValue[] values = Tag(entity, UnitSettings.PartApp);
            if (values != null && values.Length >= 5)
            {
                string room = values[1].Value as string ?? "";
                int number = Convert.ToInt32(values[2].Value, CultureInfo.InvariantCulture);
                if (room.Length == 0 && number == 0)
                    return;     // a flexible duct or VCD of no unit (HVACFLEXDUCT, HVACDUCTLINE)
                picked.RoomId = room;
                picked.Unit = number;
                return;
            }

            values = Tag(entity, UnitSettings.PartDraftApp);
            if (values != null && values.Length >= 6)
            {
                picked.RoomId = values[1].Value as string ?? "";
                picked.Unit = Convert.ToInt32(values[2].Value, CultureInfo.InvariantCulture);
                picked.Draft = true;
                picked.RoomKey = values[5].Value as string;
                return;
            }

            values = Tag(entity, UnitSettings.PlacedApp);
            if (values != null && values.Length >= 6)
            {
                picked.RoomId = values[1].Value as string ?? "";
                picked.Unit = Convert.ToInt32(values[4].Value, CultureInfo.InvariantCulture);
                return;
            }

            values = Tag(entity, UnitSettings.DraftApp);
            if (values != null && values.Length >= 10)
            {
                picked.RoomId = values[1].Value as string ?? "";
                picked.Unit = Convert.ToInt32(values[4].Value, CultureInfo.InvariantCulture);
                picked.Draft = true;
                picked.RoomKey = values[9].Value as string;
            }
        }

        private static TypedValue[] Tag(Entity entity, string app)
        {
            using (ResultBuffer buffer = entity.GetXDataForApplication(app))
            {
                return buffer == null ? null : buffer.AsArray();
            }
        }

        // The duct on its layer (from the template, else a plain one), tagged as a flexible duct part; the followed line is erased with it.
        // Returns its part id.
        private static string Write(Database db, Editor editor, FlexDuct flex, string layer, Picked owner, double elevation, ObjectId followed)
        {
            EnsureLayer(db, editor, layer);
            string app = owner != null && owner.Draft ? UnitSettings.PartDraftApp : UnitSettings.PartApp;
            string roomId = owner == null ? "" : owner.RoomId;
            int unit = owner == null ? 0 : owner.Unit;
            using (Transaction transaction = db.TransactionManager.StartTransaction())
            {
                BlockTableRecord space = (BlockTableRecord)transaction.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(db), OpenMode.ForWrite);
                string partId = FlexDuctCore.NextPartId(FlexPartIds(transaction, space, app, roomId, unit));
                AppendFlex(db, transaction, space, flex, layer, app, roomId, unit, partId, owner != null && owner.Draft ? owner.RoomKey ?? "" : null, elevation);
                if (!followed.IsNull)
                    transaction.GetObject(followed, OpenMode.ForWrite).Erase();
                transaction.Commit();
                return partId;
            }
        }

        /// <summary>The part ids of the flexible ducts in the space tagged app for that room and unit (room "" unit 0: no unit).</summary>
        internal static List<string> FlexPartIds(Transaction transaction, BlockTableRecord space, string app, string roomId, int unit)
        {
            List<string> ids = new List<string>();
            foreach (ObjectId id in space)
            {
                if (id.IsErased || id.ObjectClass.DxfName != "LWPOLYLINE")
                    continue;
                TypedValue[] values = Tag((Entity)transaction.GetObject(id, OpenMode.ForRead), app);
                if (values != null && values.Length >= 5 && string.Equals(values[1].Value as string, roomId, StringComparison.OrdinalIgnoreCase)
                    && Convert.ToInt32(values[2].Value, CultureInfo.InvariantCulture) == unit)
                    ids.Add(values[4].Value as string);
            }

            return ids;
        }

        /// <summary>
        /// The duct as one LWPOLYLINE on the layer (which must exist), tagged app [room id][unit][flex][part id] (+ the room key of a draft
        /// when roomKey is not null), the tag HVACQTO counts by the centre line. Shared by HVACFLEXDUCT and HVACDUCTLINE (L6 of
        /// docs/DUCTLINE_FIX_PLAN.md). The xdata is set after AppendEntity (ZWCAD side databases).
        /// </summary>
        internal static ObjectId AppendFlex(Database db, Transaction transaction, BlockTableRecord space, FlexDuct flex, string layer, string app,
            string roomId, int unit, string partId, string roomKey, double elevation)
        {
            UnitPlacementWriter.EnsureRegApp(transaction, db, app);
            Polyline polyline = new Polyline();
            polyline.SetDatabaseDefaults(db);
            polyline.Layer = layer;
            for (int i = 0; i < flex.Vertices.Count; i++)
                polyline.AddVertexAt(i, new Point2d(flex.Vertices[i][0], flex.Vertices[i][1]), flex.Vertices[i][2], 0, 0);
            polyline.Elevation = elevation;
            ObjectId added = space.AppendEntity(polyline);
            transaction.AddNewlyCreatedDBObject(polyline, true);
            List<TypedValue> tag = new List<TypedValue>
            {
                new TypedValue((int)DxfCode.ExtendedDataRegAppName, app),
                new TypedValue((int)DxfCode.ExtendedDataAsciiString, roomId ?? ""),
                new TypedValue((int)DxfCode.ExtendedDataInteger16, (short)unit),
                new TypedValue((int)DxfCode.ExtendedDataAsciiString, "flex"),
                new TypedValue((int)DxfCode.ExtendedDataAsciiString, partId)
            };
            if (roomKey != null)
                tag.Add(new TypedValue((int)DxfCode.ExtendedDataAsciiString, roomKey));
            using (ResultBuffer buffer = new ResultBuffer(tag.ToArray()))
            {
                polyline.XData = buffer;
            }

            return added;
        }

        // The layer from the template (its colour and linetype), else a plain layer of that name.
        private static void EnsureLayer(Database db, Editor editor, string layer)
        {
            using (Transaction transaction = db.TransactionManager.StartTransaction())
            {
                LayerTable layers = (LayerTable)transaction.GetObject(db.LayerTableId, OpenMode.ForRead);
                bool has = layers.Has(layer);
                transaction.Commit();
                if (has)
                    return;
            }

            string path = TemplateLocator.GetTemplatePath(editor, false);
            if (path != null)
            {
                string error;
                using (TemplateSource template = TemplateSource.TryOpen(path, out error))
                {
                    List<string> missing;
                    if (template != null)
                    {
                        template.ImportLayers(db, new[] { layer }, out missing);
                        if (missing.Count == 0)
                            return;
                    }
                }
            }

            using (Transaction transaction = db.TransactionManager.StartTransaction())
            {
                LayerTable layers = (LayerTable)transaction.GetObject(db.LayerTableId, OpenMode.ForWrite);
                if (!layers.Has(layer))
                {
                    LayerTableRecord record = new LayerTableRecord { Name = layer };
                    layers.Add(record);
                    transaction.AddNewlyCreatedDBObject(record, true);
                }

                transaction.Commit();
            }
        }
    }
}
