using System;
using System.Collections.Generic;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;

namespace ToolQuyHoach.Common
{
    internal static class ViewUtil
    {
        // Zoom để các điểm (WCS) vừa khít màn hình - không dùng lệnh ZOOM
        public static void ZoomWcs(Editor ed, IEnumerable<Point3d> pts)
        {
            using (var view = ed.GetCurrentView())
            {
                // WCS -> DCS (hệ tọa độ màn hình của khung nhìn hiện hành)
                var dcs2wcs = Matrix3d.Rotation(-view.ViewTwist, view.ViewDirection, view.Target)
                            * Matrix3d.Displacement(view.Target - Point3d.Origin)
                            * Matrix3d.PlaneToWorld(view.ViewDirection);
                var wcs2dcs = dcs2wcs.Inverse();
                double x0 = double.MaxValue, y0 = double.MaxValue, x1 = double.MinValue, y1 = double.MinValue;
                foreach (var p in pts)
                {
                    var q = p.TransformBy(wcs2dcs);
                    x0 = Math.Min(x0, q.X); y0 = Math.Min(y0, q.Y);
                    x1 = Math.Max(x1, q.X); y1 = Math.Max(y1, q.Y);
                }
                if (x0 > x1) return;
                double w = x1 - x0, h = y1 - y0, min = Math.Max(Math.Max(w, h) * 0.01, 1e-6);
                view.CenterPoint = new Point2d((x0 + x1) / 2, (y0 + y1) / 2);
                view.Width = Math.Max(w, min);
                view.Height = Math.Max(h, min);
                ed.SetCurrentView(view);
            }
        }
    }
}
