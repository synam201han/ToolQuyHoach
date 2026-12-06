using System;
using System.Collections.Generic;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;

namespace ToolQuyHoach.Common
{
    // Tiện ích hình học AutoCAD dùng chung
    internal static class CadKit
    {
        // Wipeout theo đa giác (tự khép kín). Chưa thêm vào bản vẽ; null nếu không tạo được (đã báo qua warn)
        public static Wipeout NewWipeout(IEnumerable<Point2d> poly, Action<string> warn)
        {
            try
            {
                try { SystemObjects.DynamicLinker.LoadModule("AcIsmobj24.dbx", false, false); } catch { }
                var pts = new Point2dCollection();
                foreach (var p in poly) pts.Add(p);
                if (pts.Count < 3) return null;
                if (!pts[0].IsEqualTo(pts[pts.Count - 1])) pts.Add(pts[0]);
                var wo = new Wipeout();
                wo.SetFrom(pts, Vector3d.ZAxis);
                return wo;
            }
            catch (System.Exception ex)
            {
                warn?.Invoke("[Cảnh báo] Không tạo được Wipeout: " + ex.Message);
                return null;
            }
        }
    }
}
