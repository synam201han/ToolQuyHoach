using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using ToolQuyHoach.Common;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Application;

[assembly: CommandClass(typeof(ToolQuyHoach.Commands.ZoomCommands))]

namespace ToolQuyHoach.Commands
{
    public class ZoomCommands
    {
        // ZR: chọn hình có sẵn -> zoom theo khung bao; Enter -> pick 2 góc
        [CommandMethod("ZR")]
        public void Zr()
        {
            var doc = AcApp.DocumentManager.MdiActiveDocument;
            var ed = doc.Editor;
            var per = ed.GetEntity(new PromptEntityOptions("\nChọn hình chữ nhật có sẵn hoặc [Enter] để pick 2 điểm: ") { AllowNone = true });
            if (per.Status == PromptStatus.OK)
            {
                Extents3d ex;
                using (var tr = doc.Database.TransactionManager.StartTransaction())
                {
                    var ent = (Entity)tr.GetObject(per.ObjectId, OpenMode.ForRead);
                    try { ex = ent.GeometricExtents; }
                    catch { ed.WriteMessage("\nĐối tượng không có khung bao."); return; }
                    tr.Commit();
                }
                Point3d a = ex.MinPoint, b = ex.MaxPoint;
                ViewUtil.ZoomWcs(ed, new[]
                {
                    a, new Point3d(b.X, a.Y, a.Z), new Point3d(a.X, b.Y, a.Z), new Point3d(b.X, b.Y, a.Z),
                    new Point3d(a.X, a.Y, b.Z), new Point3d(b.X, a.Y, b.Z), new Point3d(a.X, b.Y, b.Z), b
                });
            }
            else if (per.Status == PromptStatus.None)
            {
                var p1 = ed.GetPoint("\nChọn góc thứ nhất: ");
                if (p1.Status != PromptStatus.OK) return;
                var p2 = ed.GetCorner("\nChọn góc đối diện: ", p1.Value);
                if (p2.Status != PromptStatus.OK) return;
                var ucs = ed.CurrentUserCoordinateSystem;     // điểm pick ở UCS -> WCS
                ViewUtil.ZoomWcs(ed, new[] { p1.Value.TransformBy(ucs), p2.Value.TransformBy(ucs) });
            }
        }
    }
}
