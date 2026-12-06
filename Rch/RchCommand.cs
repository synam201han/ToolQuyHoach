using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Runtime;
using ToolQuyHoach.Common;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Application;

[assembly: CommandClass(typeof(ToolQuyHoach.Rch.RchCommands))]

namespace ToolQuyHoach.Rch
{
    public class RchCommands
    {
        // RCH (gõ tắt RH): rải cây theo mật độ trong hatch
        [CommandMethod("RCH")]
        public void Rch() => Run();

        [CommandMethod("RH")]
        public void Rh() => Run();

        static void Run()
        {
            var doc = AcApp.DocumentManager.MdiActiveDocument;
            var db = doc.Database;
            var ed = doc.Editor;
            var sel = ed.GetSelection(new PromptSelectionOptions { MessageForAdding = "\n=> CHỌN CÁC VÙNG HATCH CẦN RẢI CÂY: " },
                                      new SelectionFilter(new[] { new TypedValue(0, "HATCH") }));
            if (sel.Status != PromptStatus.OK) { ed.WriteMessage("\nKhông chọn được HATCH nào."); return; }

            try
            {
                var zones = new List<(List<Loop> loops, double area)>();
                double total = 0;
                using (var tr = db.TransactionManager.StartTransaction())
                {
                    foreach (var id in sel.Value.GetObjectIds())
                    {
                        var h = (Hatch)tr.GetObject(id, OpenMode.ForRead);
                        var loops = RchHatch.Loops(h);
                        if (loops.Count == 0) { ed.WriteMessage("\nCảnh báo: 1 HATCH không đọc được biên - đã bỏ qua."); continue; }
                        double a = RchHatch.AreaOf(h, loops);
                        zones.Add((loops, a));
                        total += a;
                    }
                    tr.Commit();
                }
                if (zones.Count == 0 || total <= 0) { ed.WriteMessage("\nKhông lấy được biên HATCH."); return; }

                var s = SettingsStore.Load<RchSettings>("rch");
                using (var tr = db.TransactionManager.StartTransaction())
                {
                    var bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
                    s.Blocks.RemoveAll(b => !bt.Has(b.Name));   // block mẫu lưu từ bản vẽ khác
                    tr.Commit();
                }
                while (true)
                {
                    System.Windows.Forms.DialogResult r;
                    using (var f = new RchForm(s, total))
                        r = AcApp.ShowModalDialog(f);
                    if (r == System.Windows.Forms.DialogResult.Retry) { PickBlocks(doc, s); continue; }
                    if (r != System.Windows.Forms.DialogResult.OK) { ed.WriteMessage("\nĐã hủy lệnh."); return; }
                    break;
                }
                SettingsStore.Save("rch", s);
                Place(doc, s, zones, total);
            }
            catch (System.Exception ex) { ed.WriteMessage("\nLỗi: " + ex.Message); }
        }

        // Quét chọn block mẫu: lấy tỉ lệ gốc và bán kính tán (1/2 cạnh lớn nhất của hộp bao)
        static void PickBlocks(Document doc, RchSettings s)
        {
            var ed = doc.Editor;
            var sel = ed.GetSelection(new PromptSelectionOptions { MessageForAdding = "\n=> Quét chọn các BLOCK cây làm mẫu: " },
                                      new SelectionFilter(new[] { new TypedValue(0, "INSERT") }));
            if (sel.Status != PromptStatus.OK) return;
            using (var tr = doc.Database.TransactionManager.StartTransaction())
            {
                foreach (var id in sel.Value.GetObjectIds())
                {
                    var br = (BlockReference)tr.GetObject(id, OpenMode.ForRead);
                    string nm = ((BlockTableRecord)tr.GetObject(br.IsDynamicBlock ? br.DynamicBlockTableRecord : br.BlockTableRecord, OpenMode.ForRead)).Name;
                    if (s.Blocks.Any(b => string.Equals(b.Name, nm, StringComparison.OrdinalIgnoreCase))) continue;
                    double bs = Math.Abs(br.ScaleFactors.X), rad = 0;
                    if (bs <= 1e-9) bs = 1;
                    try
                    {
                        var ex = br.GeometricExtents;
                        rad = 0.5 * Math.Max(ex.MaxPoint.X - ex.MinPoint.X, ex.MaxPoint.Y - ex.MinPoint.Y);
                    }
                    catch { }
                    s.Blocks.Add(new RchBlock { Name = nm, Scale = bs, Radius = rad });
                }
                tr.Commit();
            }
            ed.WriteMessage($"\n=> Đã có {s.Blocks.Count} block mẫu. Bán kính tán TB = {s.AvgRadius:0.00} (đơn vị bản vẽ).");
        }

        static void Place(Document doc, RchSettings s, List<(List<Loop> loops, double area)> zones, double total)
        {
            var db = doc.Database;
            var ed = doc.Editor;
            var plan = s.MakePlan(total);
            double smin = s.SMin > 0 ? s.SMin : 1, smax = s.SMax > 0 ? s.SMax : 1;
            if (smin > smax) { double t = smin; smin = smax; smax = t; }
            double jit = s.Even ? 0.45 : 1.0, eoff = Math.Abs(s.EOff);
            ed.WriteMessage($"\nDiện tích: {total * s.UnitF * s.UnitF:0.00} m² | Số cây: {plan.N} | Khoảng cách tâm-tâm tối thiểu: {plan.MinDist:0.00}");
            if (plan.Limited) ed.WriteMessage("\n(*) Số cây đã được TỰ ĐỘNG GIẢM để các tán không chồng lên nhau.");
            ed.WriteMessage("\nĐang rải...");

            var rc = new RchScatter();
            int done = 0;
            using (var tr = db.TransactionManager.StartTransaction())
            {
                if (!string.IsNullOrEmpty(s.Lay)) Gk.GkLayouts.MkLayer(tr, db, s.Lay, 3, true);
                var bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
                var space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
                foreach (var (loops, area) in zones)
                {
                    int q = (int)(plan.N * area / total + 0.5);
                    foreach (var p in rc.Scatter(loops, area, q, plan.MinDist, eoff, jit))
                    {
                        var b = s.Blocks[rc.RandInt(s.Blocks.Count)];
                        double scale = b.Scale * (smin + rc.Rand() * (smax - smin));
                        RchHatch.InsertTree(tr, space, bt[b.Name], p, scale, s.RRot ? rc.Rand() * 2 * Math.PI : 0, s.Lay);
                        done++;
                    }
                }
                tr.Commit();
            }
            ed.WriteMessage($"\n=> ĐÃ RẢI XONG {done}/{plan.N} cây.");
            if (done < plan.N)
                ed.WriteMessage($"\n   Vùng chỉ chứa được {done} cây với khoảng cách {plan.MinDist:0.00}. Muốn dày hơn: giảm 'Hệ số chạm tán' hoặc giảm tỉ lệ cây.");
        }
    }
}
