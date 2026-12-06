using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using ToolQuyHoach.Common;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Application;

[assembly: CommandClass(typeof(ToolQuyHoach.Commands.WbCommand))]

namespace ToolQuyHoach.Commands
{
    // WB: tạo Wipeout che nền cho đối tượng (theo [WB] Wipeoutblock_final.lsp)
    //  - Không chèn vào block: Circle / Ellipse / Pline kín / Block -> Wipeout nằm ngay dưới đối tượng,
    //    các đối tượng nằm gọn bên trong hình được đưa lên trên Wipeout (chỉ che nét chạy xuyên qua)
    //  - Chèn vào block: Wipeout theo đường bao ngoài của block, đặt dưới cùng trong định nghĩa block
    //  - Đường bao block tự tính từ nét vẽ (WbOutline); block không có nét khép kín thì dùng khung chữ nhật bao
    public class WbCommand
    {
        const string App = "TQH_WB";            // đánh dấu Wipeout do WB tạo trong block -> chạy lại thì thay
        static bool intoBlock;                  // nhớ lựa chọn lần trước

        [CommandMethod("WB", CommandFlags.Modal)]
        public void Wb()
        {
            var doc = AcApp.DocumentManager.MdiActiveDocument;
            var ed = doc.Editor;
            try { Run(doc.Database, ed); }
            catch (System.Exception ex) { ed.WriteMessage("\nLỗi WB: " + ex.Message); }
        }

        void Run(Database db, Editor ed)
        {
            var ko = new PromptKeywordOptions($"\nChèn Wipeout vào trong block? [Co/Khong] <{(intoBlock ? "Co" : "Khong")}>: ", "Co Khong") { AllowNone = true };
            var kr = ed.GetKeywords(ko);
            if (kr.Status == PromptStatus.OK) intoBlock = kr.StringResult == "Co";
            else if (kr.Status != PromptStatus.None) return;

            var filter = new SelectionFilter(new[] { new TypedValue((int)DxfCode.Start, intoBlock ? "INSERT" : "CIRCLE,ELLIPSE,LWPOLYLINE,INSERT") });
            var sel = ed.GetSelection(new PromptSelectionOptions
            {
                MessageForAdding = intoBlock ? "\nChọn các block cần tạo Wipeout: " : "\nChọn đối tượng (Circle / Ellipse / Pline kín / Block): "
            }, filter);
            if (sel.Status != PromptStatus.OK) { ed.WriteMessage("\nKhông có đối tượng nào được chọn."); return; }
            var ids = sel.Value.GetObjectIds();

            // block hợp lệ -> nhóm theo định nghĩa (mỗi định nghĩa chỉ dò đường bao 1 lần)
            var blkFirst = new Dictionary<ObjectId, ObjectId>();     // định nghĩa -> 1 insert đại diện
            var blkName = new Dictionary<ObjectId, string>();
            using (var tr = db.TransactionManager.StartTransaction())
            {
                foreach (var id in ids)
                {
                    if (!(tr.GetObject(id, OpenMode.ForRead) is BlockReference br)) continue;
                    var btr = (BlockTableRecord)tr.GetObject(br.BlockTableRecord, OpenMode.ForRead);
                    string eff = br.IsDynamicBlock ? ((BlockTableRecord)tr.GetObject(br.DynamicBlockTableRecord, OpenMode.ForRead)).Name : btr.Name;
                    if (btr.IsFromExternalReference || btr.IsDependent || btr.IsLayout) continue;
                    if (eff.StartsWith("*") && eff.Length > 1 && "DTUPM".IndexOf(char.ToUpper(eff[1])) >= 0 && !br.IsDynamicBlock) continue;
                    if (!blkFirst.ContainsKey(btr.ObjectId)) { blkFirst[btr.ObjectId] = id; blkName[btr.ObjectId] = eff; }
                }
                tr.Commit();
            }

            // dò đường bao (tọa độ trong block) cho từng định nghĩa
            var shapes = new Dictionary<ObjectId, List<List<Point2d>>>();
            var boxOnly = new HashSet<ObjectId>();
            using (var tr = db.TransactionManager.StartTransaction())
            {
                foreach (var kv in blkFirst)
                {
                    var btr = (BlockTableRecord)tr.GetObject(kv.Key, OpenMode.ForRead);
                    var loops = WbOutline.Of(tr, btr);
                    if (loops.Count == 0)
                    {
                        // không có nét khép kín (chỉ có chữ / hatch...) -> khung chữ nhật bao
                        var box = Box(tr, btr);
                        if (box == null) continue;
                        loops.Add(box);
                        boxOnly.Add(kv.Key);
                    }
                    shapes[kv.Key] = loops;
                }
                tr.Commit();
            }

            int nW = 0, nBlk = 0, nFail = 0;
            using (var tr = db.TransactionManager.StartTransaction())
            {
                if (intoBlock)
                {
                    Reg(tr, db);
                    foreach (var kv in blkFirst)
                    {
                        if (!shapes.TryGetValue(kv.Key, out var loops)) { nFail++; ed.WriteMessage($"\n Không tìm được đường bao cho block [{blkName[kv.Key]}]."); continue; }
                        var btr = (BlockTableRecord)tr.GetObject(kv.Key, OpenMode.ForWrite);
                        // xóa Wipeout WB tạo lần trước
                        foreach (ObjectId eid in btr)
                            if (eid.ObjectClass.DxfName == "WIPEOUT")
                            {
                                var w = (Entity)tr.GetObject(eid, OpenMode.ForRead);
                                if (w.GetXDataForApplication(App) != null) { w.UpgradeOpen(); w.Erase(); }
                            }
                        var newIds = new ObjectIdCollection();
                        foreach (var loop in loops)
                        {
                            var wo = CadKit.NewWipeout(loop, m => ed.WriteMessage("\n" + m));
                            if (wo == null) continue;
                            wo.Layer = "0";
                            newIds.Add(btr.AppendEntity(wo)); tr.AddNewlyCreatedDBObject(wo, true);
                            wo.XData = new ResultBuffer(new TypedValue((int)DxfCode.ExtendedDataRegAppName, App),
                                                        new TypedValue((int)DxfCode.ExtendedDataAsciiString, "WB"));
                            nW++;
                        }
                        if (newIds.Count == 0) { nFail++; continue; }
                        var dot = (DrawOrderTable)tr.GetObject(btr.DrawOrderTableId, OpenMode.ForWrite);
                        dot.MoveToBottom(newIds);
                        nBlk++;
                        ed.WriteMessage($"\n Đã thêm Wipeout vào block [{blkName[kv.Key]}]" + (boxOnly.Contains(kv.Key) ? " (theo khung chữ nhật bao)." : "."));
                    }
                    // đưa các block đã chọn lên trên để Wipeout che được nét phía sau
                    var groups = ids.Select(id => (id, br: tr.GetObject(id, OpenMode.ForRead) as BlockReference))
                                    .Where(x => x.br != null && shapes.ContainsKey(x.br.BlockTableRecord))
                                    .GroupBy(x => x.br.OwnerId);
                    foreach (var g in groups) Top(tr, g.Key, g.Select(x => x.id));
                    foreach (var id in ids)
                        if (tr.GetObject(id, OpenMode.ForRead) is BlockReference br && shapes.ContainsKey(br.BlockTableRecord))
                        { br.UpgradeOpen(); br.RecordGraphicsModified(true); }
                }
                else
                {
                    foreach (var id in ids)
                    {
                        var e = (Entity)tr.GetObject(id, OpenMode.ForRead);
                        if (Locked(tr, e)) { nFail++; continue; }
                        List<List<Point2d>> loops = null;
                        bool shape = false;
                        if (e is BlockReference br)
                        {
                            if (shapes.TryGetValue(br.BlockTableRecord, out var bl))
                                loops = bl.Select(l => l.Select(p => To2(new Point3d(p.X, p.Y, 0).TransformBy(br.BlockTransform))).ToList()).ToList();
                        }
                        else if (e is Curve c && c.Closed)
                        {
                            var pts = WbOutline.Sample(c).Select(To2).ToList();
                            if (pts.Count > 2) { loops = new List<List<Point2d>> { pts }; shape = true; }
                        }
                        if (loops == null) { nFail++; continue; }

                        var owner = (BlockTableRecord)tr.GetObject(e.OwnerId, OpenMode.ForWrite);
                        var made = new List<ObjectId>();
                        foreach (var loop in loops)
                        {
                            var wo = CadKit.NewWipeout(loop, m => ed.WriteMessage("\n" + m));
                            if (wo == null) continue;
                            wo.Layer = e.Layer;
                            made.Add(owner.AppendEntity(wo)); tr.AddNewlyCreatedDBObject(wo, true);
                            nW++;
                        }
                        if (made.Count == 0) { nFail++; continue; }
                        // thứ tự: Wipeout -> đối tượng -> các đối tượng nằm gọn bên trong (pline / circle)
                        Top(tr, owner.ObjectId, made);
                        Top(tr, owner.ObjectId, new[] { id });
                        if (shape) Top(tr, owner.ObjectId, InsideOf(tr, owner, loops[0], id, made));
                        nBlk++;
                    }
                }
                tr.Commit();
            }
            if (intoBlock && nBlk > 0) ed.Regen();
            ed.WriteMessage($"\nĐã tạo {nW} Wipeout cho {nBlk} " + (intoBlock ? "định nghĩa block." : "đối tượng.") +
                            (nFail > 0 ? $" Bỏ qua {nFail} (không dò được đường bao / pline hở / layer khóa)." : ""));
        }

        static Point2d To2(Point3d p) => new Point2d(p.X, p.Y);

        static bool Locked(Transaction tr, Entity e) => ((LayerTableRecord)tr.GetObject(e.LayerId, OpenMode.ForRead)).IsLocked;

        static void Reg(Transaction tr, Database db)
        {
            var rat = (RegAppTable)tr.GetObject(db.RegAppTableId, OpenMode.ForRead);
            if (rat.Has(App)) return;
            rat.UpgradeOpen();
            var r = new RegAppTableRecord { Name = App };
            rat.Add(r); tr.AddNewlyCreatedDBObject(r, true);
        }

        static void Top(Transaction tr, ObjectId space, IEnumerable<ObjectId> ids)
        {
            var col = new ObjectIdCollection(ids.ToArray());
            if (col.Count == 0) return;
            var btr = (BlockTableRecord)tr.GetObject(space, OpenMode.ForRead);
            var dot = (DrawOrderTable)tr.GetObject(btr.DrawOrderTableId, OpenMode.ForWrite);
            dot.MoveToTop(col);
        }

        // các đối tượng nằm gọn trong đa giác (giống chọn WP: khung bao nằm trọn bên trong)
        static List<ObjectId> InsideOf(Transaction tr, BlockTableRecord space, List<Point2d> poly, ObjectId self, List<ObjectId> skip)
        {
            double x0 = poly.Min(p => p.X), x1 = poly.Max(p => p.X), y0 = poly.Min(p => p.Y), y1 = poly.Max(p => p.Y);
            var res = new List<ObjectId>();
            foreach (ObjectId id in space)
            {
                if (id == self || skip.Contains(id)) continue;
                var e = tr.GetObject(id, OpenMode.ForRead) as Entity;
                if (e == null) continue;
                Extents3d ex;
                try { ex = e.GeometricExtents; } catch { continue; }
                var a = ex.MinPoint; var b = ex.MaxPoint;
                if (a.X < x0 || a.Y < y0 || b.X > x1 || b.Y > y1) continue;
                if (new[] { new Point2d(a.X, a.Y), new Point2d(b.X, a.Y), new Point2d(b.X, b.Y), new Point2d(a.X, b.Y) }.All(p => In(p, poly)))
                    res.Add(id);
            }
            return res;
        }

        static bool In(Point2d p, List<Point2d> pl) => WbOutline.Inside(p, pl);

        // khung chữ nhật bao các đối tượng trong định nghĩa block (tọa độ block)
        static List<Point2d> Box(Transaction tr, BlockTableRecord btr)
        {
            Extents3d? all = null;
            foreach (ObjectId id in btr)
            {
                if (!(tr.GetObject(id, OpenMode.ForRead) is Entity e) || e is AttributeDefinition) continue;
                try
                {
                    var ex = e.GeometricExtents;
                    if (all == null) all = ex; else { var a = all.Value; a.AddExtents(ex); all = a; }
                }
                catch { }
            }
            if (all == null) return null;
            var p0 = all.Value.MinPoint; var p1 = all.Value.MaxPoint;
            if (p1.X - p0.X < 1e-9 || p1.Y - p0.Y < 1e-9) return null;
            return new List<Point2d> { new Point2d(p0.X, p0.Y), new Point2d(p1.X, p0.Y), new Point2d(p1.X, p1.Y), new Point2d(p0.X, p1.Y) };
        }
    }
}