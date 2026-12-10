using System;
using System.Collections.Generic;
using System.Globalization;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using HvacAiCadAddin.Ducts;

namespace HvacAiCadAddin.Pipes
{
    // Temporary graphics for the pipe commands: a highlight of the run HVACPIPESIZE found, and the
    // preview, size labels and problem markers of HVACREFRIG. Transient graphics never touch the drawing.
    internal sealed class PipeTransients : IDisposable
    {
        private readonly List<Entity> _shown = new List<Entity>();

        /// <summary>About one percent of the view height: a size in drawing units for markers.</summary>
        internal static double ViewSize()
        {
            try
            {
                double view = Convert.ToDouble(
                    Application.GetSystemVariable("VIEWSIZE"), CultureInfo.InvariantCulture);
                return view > 1e-9 ? view : 1000.0;
            }
            catch (System.Exception)
            {
                return 1000.0;
            }
        }

        public void AddOutline(Outline outline, double elevation, short colorIndex, double width)
        {
            Polyline polyline = new Polyline();
            for (int i = 0; i < outline.Vertices.Count; i++)
            {
                OutlineVertex vertex = outline.Vertices[i];
                polyline.AddVertexAt(i, new Point2d(vertex.X, vertex.Y), vertex.Bulge, 0, 0);
            }

            polyline.Closed = outline.Closed;
            polyline.Elevation = elevation;
            polyline.ColorIndex = colorIndex;
            if (width > 0)
                polyline.ConstantWidth = width;
            Show(polyline);
        }

        public void AddPolyline(IList<Vec2> points, double elevation, short colorIndex, double width)
        {
            Outline outline = new Outline { Closed = false };
            foreach (Vec2 point in points)
                outline.Add(point, 0);
            AddOutline(outline, elevation, colorIndex, width);
        }

        public void AddCircle(Vec2 centre, double radius, double elevation, short colorIndex)
        {
            Circle circle = new Circle(new Point3d(centre.X, centre.Y, elevation), Vector3d.ZAxis, radius);
            circle.ColorIndex = colorIndex;
            Show(circle);
        }

        /// <summary>A text label at a point, as a transient (left-aligned at its base point).</summary>
        public void AddText(Vec2 position, string text, double height, short colorIndex, double elevation)
        {
            DBText label = new DBText();
            try
            {
                label.SetDatabaseDefaults();
            }
            catch (System.Exception)
            {
                // Without the database defaults the text may use no style; the label is still shown.
            }

            label.Position = new Point3d(position.X, position.Y, elevation);
            label.Height = height;
            label.TextString = text;
            label.ColorIndex = colorIndex;
            Show(label);
        }

        private void Show(Entity entity)
        {
            Autodesk.AutoCAD.GraphicsInterface.TransientManager.CurrentTransientManager.AddTransient(
                entity, Autodesk.AutoCAD.GraphicsInterface.TransientDrawingMode.DirectShortTerm, 128, new IntegerCollection());
            _shown.Add(entity);
        }

        public void Clear()
        {
            foreach (Entity entity in _shown)
            {
                try
                {
                    Autodesk.AutoCAD.GraphicsInterface.TransientManager.CurrentTransientManager.EraseTransient(entity, new IntegerCollection());
                }
                catch (System.Exception)
                {
                }

                entity.Dispose();
            }

            _shown.Clear();
        }

        public void Dispose()
        {
            Clear();
        }
    }

    // Where the pending point of a GetPoint preview is (HVACDUCT, HVACFLEXDUCT): the PointMonitor point, with ortho applied unless AutoCAD
    // already did, or an object snap or typed input decided the point.
    internal sealed class OrthoCursor
    {
        private readonly bool _ortho;
        private readonly Vec2 _uAxis;

        public OrthoCursor(Matrix3d ucs)
        {
            try
            {
                _ortho = Convert.ToInt32(Application.GetSystemVariable("ORTHOMODE"), CultureInfo.InvariantCulture) != 0;
            }
            catch (System.Exception)
            {
                _ortho = false;
            }

            Vector3d x = ucs.CoordinateSystem3d.Xaxis;
            _uAxis = new Vec2(x.X, x.Y).Normalized();
            if (_uAxis.Length < 0.5)
                _uAxis = new Vec2(1, 0);
        }

        public Vec2 At(PointMonitorEventArgs e, Vec2 current)
        {
            Point3d computed = e.Context.ComputedPoint;
            Vec2 cursor = new Vec2(computed.X, computed.Y);
            bool decided = (e.Context.History & (PointHistoryBits.ObjectSnapped
                | PointHistoryBits.Ortho | PointHistoryBits.FromKeyboard)) != 0;
            if (!_ortho || decided)
                return cursor;
            Vec2 v = _uAxis.Left;
            Vec2 d = cursor - current;
            double a = d.Dot(_uAxis);
            double b = d.Dot(v);
            return Math.Abs(a) >= Math.Abs(b) ? current + _uAxis * a : current + v * b;
        }
    }
}
