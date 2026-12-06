using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;

[assembly: CommandClass(typeof(ToolQuyHoach.TestCommands))]

namespace ToolQuyHoach
{
    public class TestCommands
    {
        // Gõ TEST trong AutoCAD: hiện thông báo và vẽ một đường thẳng từ (0,0) đến (100,100)
        [CommandMethod("TEST")]
        public void Test()
        {
            Document doc = Application.DocumentManager.MdiActiveDocument;
            Database db = doc.Database;
            Editor ed = doc.Editor;

            ed.WriteMessage("\nXin chào từ ToolQuyHoach!");

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                var modelSpace = (BlockTableRecord)tr.GetObject(
                    SymbolUtilityServices.GetBlockModelSpaceId(db), OpenMode.ForWrite);

                var line = new Line(new Point3d(0, 0, 0), new Point3d(100, 100, 0));
                modelSpace.AppendEntity(line);
                tr.AddNewlyCreatedDBObject(line, true);

                tr.Commit();
            }

            ed.WriteMessage("\nĐã vẽ đường thẳng từ (0,0) đến (100,100).");
        }
    }
}
