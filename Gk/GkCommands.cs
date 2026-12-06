using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Runtime;
using ToolQuyHoach.Common;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Application;

[assembly: CommandClass(typeof(ToolQuyHoach.Gk.GkCommands))]

namespace ToolQuyHoach.Gk
{
    // GK: ghép khung in -> layout ; GKMV: khung có sẵn -> layout ; GKFIX / GKXOA / GKTEXT: lệnh phụ
    public class GkCommands
    {
        [CommandMethod("GK")]
        public void Gk() => Run(false);

        [CommandMethod("GKMV")]
        public void Gkmv() => Run(true);

        static void Run(bool forceCoSan)
        {
            var doc = AcApp.DocumentManager.MdiActiveDocument;
            var ed = doc.Editor;
            var s = SettingsStore.Load<GkSettings>("gk");
            if (forceCoSan) { s.CoSan = true; s.Act = 1; }
            SdCfg sd;
            using (var tr = doc.Database.TransactionManager.StartTransaction())
            {
                sd = GkSoDo.Load(tr, doc.Database);
                tr.Commit();
            }
            while (true)
            {
                System.Windows.Forms.DialogResult r;
                int what;
                using (var f = new GkForm(s, sd))
                {
                    r = AcApp.ShowModalDialog(f);
                    what = f.PickWhat;
                }
                if (r == System.Windows.Forms.DialogResult.Retry)
                {
                    if (what == 3) SdDialog(doc, sd);
                    else PickTitleBlock(doc, s, what == 1);
                    continue;
                }
                if (r != System.Windows.Forms.DialogResult.OK) { ed.WriteMessage("\nĐã hủy."); return; }
                break;
            }
            SettingsStore.Save("gk", s);
            // chức năng phụ: chạy ngay
            var cmds = new GkCommands();
            switch (s.Act)
            {
                case 2: cmds.GkFix(); return;
                case 3: cmds.GkSd(); return;
                case 4: cmds.GkText(); return;
                case 5:
                {
                    var k = new PromptKeywordOptions("\nXóa TOÀN BỘ khung + số hiệu do GK vẽ bên model? [Co/Khong]", "Co Khong") { AllowNone = true };
                    k.Keywords.Default = "Khong";
                    var kr = ed.GetKeywords(k);
                    if (kr.Status == PromptStatus.OK && kr.StringResult == "Co") cmds.GkXoa();
                    else ed.WriteMessage("\nKhông xóa.");
                    return;
                }
            }
            try
            {
                if (Application.GetSystemVariable("TILEMODE") is short tm && tm != 1) Application.SetSystemVariable("TILEMODE", 1);
                if (s.CoSan) new GkCoSan(doc, s, sd).Run();
                else new GkRaiMoi(doc, s, sd).Run();
            }
            catch (System.Exception ex) { ed.WriteMessage("\nLỗi: " + ex.Message); }
        }

        // Hộp thoại con sơ đồ chia tờ: nút "Chọn <" tạm đóng hộp thoại để chọn trên màn hình rồi mở lại
        static bool SdDialog(Document doc, SdCfg c)
        {
            var ed = doc.Editor;
            bool ok;
            while (true)
            {
                System.Windows.Forms.DialogResult r;
                int what;
                using (var f = new GkSdForm(c))
                {
                    r = AcApp.ShowModalDialog(f);
                    what = f.PickWhat;
                }
                if (r != System.Windows.Forms.DialogResult.Retry) { ok = r == System.Windows.Forms.DialogResult.OK; break; }
                var peo = new PromptEntityOptions(what == 1 ? "\nChọn block TỔNG (sơ đồ tất cả các tờ): "
                    : what == 2 ? "\nChọn block ĐÁNH DẤU tờ hiện tại: " : "\nClick vào KHUNG TÊN mẫu (block) có ô SƠ ĐỒ CHIA TỜ: ");
                peo.SetRejectMessage("\n  ! Đối tượng vừa chọn không phải block.");
                peo.AddAllowedClass(typeof(BlockReference), false);
                var pr = ed.GetEntity(peo);
                if (pr.Status != PromptStatus.OK) { ed.WriteMessage("\n  Đã hủy."); continue; }
                using (var tr = doc.Database.TransactionManager.StartTransaction())
                {
                    var br = (BlockReference)tr.GetObject(pr.ObjectId, OpenMode.ForRead);
                    string nm = ((BlockTableRecord)tr.GetObject(br.IsDynamicBlock ? br.DynamicBlockTableRecord : br.BlockTableRecord, OpenMode.ForRead)).Name;
                    if (what == 1)
                    {
                        c.Tong = nm;
                        int n = GkSoDo.CountCells(tr, doc.Database, nm);
                        ed.WriteMessage($"\n  -> {nm}   (đọc được {n} ô có số hiệu)");
                        if (n == 0) ed.WriteMessage("\n  ! Mỗi ô phải là polyline KÍN 4 đỉnh, bên trong có số hiệu TEXT / MTEXT.");
                    }
                    else if (what == 2)
                    {
                        c.Mark = nm;
                        ed.WriteMessage($"\n  -> {nm}");
                    }
                    else PickRegion(ed, br, nm, c);
                    tr.Commit();
                }
            }
            if (ok && !string.IsNullOrEmpty(c.Tong)) c.On = true;
            using (var tr = doc.Database.TransactionManager.StartTransaction())
            {
                GkSoDo.Save(tr, doc.Database, c);
                tr.Commit();
            }
            return ok;
        }

        // Vùng đặt sơ đồ: 2 góc trên khung tên mẫu, lưu theo tỉ lệ so với hộp bao khung tên
        static void PickRegion(Editor ed, BlockReference br, string nm, SdCfg c)
        {
            Autodesk.AutoCAD.DatabaseServices.Extents3d ex;
            try { ex = br.GeometricExtents; }
            catch { ed.WriteMessage("\n  ! Không đo được khung bao của block này."); return; }
            double w = ex.MaxPoint.X - ex.MinPoint.X, h = ex.MaxPoint.Y - ex.MinPoint.Y;
            if (w <= 1e-9 || h <= 1e-9) { ed.WriteMessage("\n  ! Không đo được khung bao của block này."); return; }
            var p1 = ed.GetPoint("\nGóc thứ nhất của ô đặt sơ đồ: ");
            if (p1.Status != PromptStatus.OK) return;
            var p2 = ed.GetCorner("\nGóc đối diện: ", p1.Value);
            if (p2.Status != PromptStatus.OK) return;
            var a = p1.Value.TransformBy(ed.CurrentUserCoordinateSystem);
            var b = p2.Value.TransformBy(ed.CurrentUserCoordinateSystem);
            double u0 = (Math.Min(a.X, b.X) - ex.MinPoint.X) / w, u1 = (Math.Max(a.X, b.X) - ex.MinPoint.X) / w;
            double v0 = (Math.Min(a.Y, b.Y) - ex.MinPoint.Y) / h, v1 = (Math.Max(a.Y, b.Y) - ex.MinPoint.Y) / h;
            if (u1 - u0 < 1e-6 || v1 - v0 < 1e-6) { ed.WriteMessage("\n  ! Vùng quá nhỏ."); return; }
            c.Regs.RemoveAll(r => string.Equals(r.Name, nm, StringComparison.OrdinalIgnoreCase));
            c.Regs.Insert(0, new SdReg { Name = nm, U0 = u0, V0 = v0, U1 = u1, V1 = v1 });
            ed.WriteMessage($"\n  -> Vùng đặt sơ đồ trên \"{nm}\": {(u1 - u0) * w:0.#} x {(v1 - v0) * h:0.#} (đơn vị của block).");
        }

        // GKSD: đặt lại sơ đồ chia tờ trên các layout ĐÃ TẠO (xóa sơ đồ cũ trên layer GK_SODO rồi đặt lại)
        [CommandMethod("GKSD")]
        public void GkSd()
        {
            var doc = AcApp.DocumentManager.MdiActiveDocument;
            var db = doc.Database;
            var ed = doc.Editor;
            var s = SettingsStore.Load<GkSettings>("gk");
            SdCfg c;
            using (var tr = db.TransactionManager.StartTransaction())
            {
                c = GkSoDo.Load(tr, db);
                tr.Commit();
            }
            if (!SdDialog(doc, c)) { ed.WriteMessage("\nĐã hủy."); return; }
            c.On = true;
            try
            {
                int n = 0;
                using (var tr = db.TransactionManager.StartTransaction())
                {
                    GkSoDo.Save(tr, db, c);
                    var sd = new GkSoDo(db, c, s.Le, m => ed.WriteMessage("\n" + m));
                    sd.Init(tr);
                    if (sd.Ok)
                    {
                        var names = new[] { s.Bkn, s.Bkd }.Concat(c.Regs.Select(r => r.Name)).Where(x => !string.IsNullOrEmpty(x)).ToList();
                        foreach (DBDictionaryEntry de in (DBDictionary)tr.GetObject(db.LayoutDictionaryId, OpenMode.ForRead))
                        {
                            var lay = (Layout)tr.GetObject(de.Value, OpenMode.ForRead);
                            if (lay.ModelType) continue;
                            var ps = (BlockTableRecord)tr.GetObject(lay.BlockTableRecordId, OpenMode.ForWrite);
                            var ents = ps.Cast<ObjectId>().Select(id => tr.GetObject(id, OpenMode.ForRead)).ToList();
                            var vps = ents.OfType<Viewport>().Where(v => GkLayouts.ReadStamp(v) != null).ToList();
                            if (vps.Count == 0) continue;
                            var blocks = ents.OfType<BlockReference>().ToList();
                            foreach (var b in blocks.Where(b => string.Equals(b.Layer, GkSoDo.Lay, StringComparison.OrdinalIgnoreCase)))
                            {
                                b.UpgradeOpen();
                                b.Erase();
                            }
                            foreach (var vp in vps)
                            {
                                string nm = GkLayouts.ReadName(vp) ?? (vps.Count == 1 ? lay.LayoutName : null);
                                if (nm == null)
                                {
                                    ed.WriteMessage($"\n  ! Layout {lay.LayoutName}: nhiều khung nhưng không biết số hiệu từng khung - bỏ qua.");
                                    continue;
                                }
                                double ccx = vp.CenterPoint.X, ccy = vp.CenterPoint.Y;
                                // khung tên của khung này: block trùng tên đã khai, trùm lên tâm viewport
                                BlockReference tb = null;
                                string tbn = vp.Width >= vp.Height ? s.Bkn : s.Bkd;
                                foreach (var b in blocks)
                                {
                                    if (b.IsErased) continue;
                                    string bn = ((BlockTableRecord)tr.GetObject(b.IsDynamicBlock ? b.DynamicBlockTableRecord : b.BlockTableRecord, OpenMode.ForRead)).Name;
                                    if (!names.Contains(bn, StringComparer.OrdinalIgnoreCase)) continue;
                                    try
                                    {
                                        var ex = b.GeometricExtents;
                                        if (ex.MinPoint.X <= ccx && ccx <= ex.MaxPoint.X && ex.MinPoint.Y <= ccy && ccy <= ex.MaxPoint.Y) { tb = b; tbn = bn; }
                                    }
                                    catch { }
                                }
                                sd.Put(tr, ps, nm, ccx, ccy, vp.Width, vp.Height, tb, tbn);
                                n++;
                            }
                        }
                        sd.Done();
                    }
                    tr.Commit();
                }
                ed.WriteMessage(n > 0 ? $"\n>> Đã xử lý sơ đồ cho {n} khung." : "\nKhông có layout nào do lệnh GK / GKMV tạo ra.");
                ed.Regen();
            }
            catch (System.Exception ex) { ed.WriteMessage("\nLỗi: " + ex.Message); }
        }

        // Nút "Chọn <": click 1 block trên màn hình làm khung tên tờ ngang / dọc
        static void PickTitleBlock(Document doc, GkSettings s, bool ngang)
        {
            var peo = new PromptEntityOptions($"\nChọn khung tên (block) cho tờ {(ngang ? "NGANG" : "ĐỨNG")}: ");
            peo.SetRejectMessage("\n  ! Đối tượng vừa chọn không phải block / xref.");
            peo.AddAllowedClass(typeof(BlockReference), false);
            var r = doc.Editor.GetEntity(peo);
            if (r.Status != PromptStatus.OK) { doc.Editor.WriteMessage("\n  Đã hủy."); return; }
            using (var tr = doc.Database.TransactionManager.StartTransaction())
            {
                var br = (BlockReference)tr.GetObject(r.ObjectId, OpenMode.ForRead);
                var btr = (BlockTableRecord)tr.GetObject(br.IsDynamicBlock ? br.DynamicBlockTableRecord : br.BlockTableRecord, OpenMode.ForRead);
                if (ngang) s.Bkn = btr.Name; else s.Bkd = btr.Name;
                string info = "";
                try
                {
                    var ex = br.GeometricExtents;
                    double bw = ex.MaxPoint.X - ex.MinPoint.X, bh = ex.MaxPoint.Y - ex.MinPoint.Y;
                    info = $"   (khổ đo được: {bw:0} x {bh:0})";
                    if (ngang ? bh > bw : bw > bh)
                        info += $"\n  ! Lưu ý: block này đang {(bw > bh ? "NẰM NGANG" : "ĐỨNG")} nhưng bạn gán cho tờ {(ngang ? "NGANG" : "ĐỨNG")}.";
                }
                catch { }
                doc.Editor.WriteMessage($"\n  -> {btr.Name}{(btr.IsFromExternalReference ? "  [XREF]" : "")}{info}");
                tr.Commit();
            }
        }

        // GKFIX: áp lại view cho mọi viewport do GK / GKMV tạo (đọc dữ liệu đóng dấu trên viewport)
        [CommandMethod("GKFIX")]
        public void GkFix()
        {
            var doc = AcApp.DocumentManager.MdiActiveDocument;
            var s = SettingsStore.Load<GkSettings>("gk");
            int n = 0;
            using (var tr = doc.Database.TransactionManager.StartTransaction())
            {
                var dict = (DBDictionary)tr.GetObject(doc.Database.LayoutDictionaryId, OpenMode.ForRead);
                foreach (DBDictionaryEntry de in dict)
                {
                    var lay = (Layout)tr.GetObject(de.Value, OpenMode.ForRead);
                    if (lay.ModelType) continue;
                    foreach (ObjectId id in (BlockTableRecord)tr.GetObject(lay.BlockTableRecordId, OpenMode.ForRead))
                    {
                        if (id.ObjectClass.DxfName != "VIEWPORT") continue;
                        var vp = (Viewport)tr.GetObject(id, OpenMode.ForRead);
                        var st = GkLayouts.ReadStamp(vp);
                        if (st == null) continue;
                        vp.UpgradeOpen();
                        vp.Locked = false;
                        GkLayouts.ApplyView(vp, st[0], st[1], st[3], st[4], s.TwUp);
                        vp.Locked = s.VpLock;
                        n++;
                    }
                }
                tr.Commit();
            }
            doc.Editor.WriteMessage(n > 0
                ? $"\n>> Đã áp lại view cho {n} viewport - chiều xem: {(s.TwUp ? "chuẩn hóa cho chữ đứng." : "đúng chiều khung bên model.")}"
                : "\n>> Không có viewport nào mang dữ liệu view của lệnh GK.\n   Layout tạo bởi bản LISP cũ (trước v4.3) phải chạy lại GK / GKMV.");
        }

        // GKXOA: xóa khung + số hiệu do GK vẽ bên Model
        [CommandMethod("GKXOA")]
        public void GkXoa()
        {
            var doc = AcApp.DocumentManager.MdiActiveDocument;
            var r = doc.Editor.SelectAll(new SelectionFilter(new[]
            {
                new TypedValue(8, GkGeo.LayFrame + "," + GkGeo.LayText), new TypedValue(410, "Model")
            }));
            if (r.Status != PromptStatus.OK) { doc.Editor.WriteMessage("\nKhông có gì để xóa."); return; }
            using (var tr = doc.Database.TransactionManager.StartTransaction())
            {
                foreach (var id in r.Value.GetObjectIds()) tr.GetObject(id, OpenMode.ForWrite).Erase();
                tr.Commit();
            }
            doc.Editor.WriteMessage($"\nĐã xóa {r.Value.Count} đối tượng.");
        }

        // GKTEXT: chẩn đoán - vì sao khung có / không nhận được số hiệu
        [CommandMethod("GKTEXT")]
        public void GkText()
        {
            var doc = AcApp.DocumentManager.MdiActiveDocument;
            var ed = doc.Editor;
            var s = SettingsStore.Load<GkSettings>("gk");
            var r = ed.GetEntity("\nChọn 1 khung (pline kín 4 đỉnh) hoặc XREF/BLOCK chứa khung: ");
            if (r.Status != PromptStatus.OK) { ed.WriteMessage("\nKhông chọn được đối tượng."); return; }
            using (var tr = doc.Database.TransactionManager.StartTransaction())
            {
                var e = (Entity)tr.GetObject(r.ObjectId, OpenMode.ForRead);
                var rs = e is BlockReference br
                    ? GkGeo.FramesIn(tr, br, m => ed.WriteMessage("\n" + m))
                    : new[] { GkGeo.RectOf(tr, e, Autodesk.AutoCAD.Geometry.Matrix3d.Identity) }.Where(f => f != null).ToList();
                if (rs.Count == 0) { ed.WriteMessage("\n! Đối tượng này không được nhận là khung (pline kín 4 đỉnh, vuông góc)."); return; }
                var texts = GkGeo.ModelTexts(tr, doc.Database, s.TxLay);
                ed.WriteMessage($"\nĐọc được {texts.Count} TEXT / MTEXT / ATTRIB trên toàn bản vẽ (Model).");
                var nms = GkGeo.NamesFor(rs, texts, m => ed.WriteMessage("\n" + m));
                for (int k = 0; k < rs.Count && k < 25; k++)
                {
                    var fr = rs[k];
                    int n = texts.Count(t => GkGeo.InFrame(fr, t.X, t.Y));
                    string nm = nms[k];
                    ed.WriteMessage($"\nKhung {k + 1} ({fr.W:0.##} x {fr.H:0.##}): {n} text nằm trong ; số hiệu sẽ lấy = {(nm != null ? "\"" + nm + "\"" : "<KHÔNG CÓ>")}");
                    if (nm != null && nm != GkGeo.LayFix(nm))
                        ed.WriteMessage($"\n     tên gốc có ký tự không hợp lệ cho layout -> sẽ đổi thành \"{GkGeo.LayFix(nm)}\"");
                    if (n == 0 && texts.Count > 0)
                    {
                        var best = texts.OrderBy(t => GkGeo.OutDist(fr, t.X, t.Y)).First();
                        ed.WriteMessage($"\n     text gần nhất \"{best.S}\" nằm NGOÀI khung {GkGeo.OutDist(fr, best.X, best.Y):0.##} đơn vị bản vẽ.");
                    }
                }
                if (rs.Count > 25) ed.WriteMessage($"\n... còn {rs.Count - 25} khung nữa.");
                tr.Commit();
            }
        }
    }

    // Chế độ "KHUNG CÓ SẴN": không vẽ khung mới, chỉ đưa các khung bên Model sang layout
    internal sealed class GkCoSan
    {
        readonly Document doc;
        readonly Database db;
        readonly Editor ed;
        readonly GkSettings s;
        readonly SdCfg sd;

        public GkCoSan(Document doc, GkSettings s, SdCfg sd)
        {
            this.doc = doc;
            db = doc.Database;
            ed = doc.Editor;
            this.s = s;
            this.sd = sd;
        }

        void Msg(string m) => ed.WriteMessage("\n" + m);

        List<Frame> FramesOf(Transaction tr, ObjectId id)
        {
            var e = (Entity)tr.GetObject(id, OpenMode.ForRead);
            if (e is BlockReference br) return GkGeo.AskSizes(GkGeo.FramesIn(tr, br, Msg), Msg);
            var f = GkGeo.RectOf(tr, e, Autodesk.AutoCAD.Geometry.Matrix3d.Identity);
            return f != null ? new List<Frame> { f } : new List<Frame>();
        }

        // Chọn LẦN LƯỢT: click từng khung theo thứ tự, click lại = bỏ chọn, Enter = xong
        List<(ObjectId id, List<Frame> fr)> PickSeq()
        {
            var grp = new List<(ObjectId id, List<Frame> fr)>();
            Msg("Chọn LẦN LƯỢT từng khung theo thứ tự muốn (click lại = bỏ chọn).");
            Msg("  (Click thẳng vào XREF / BLOCK = lấy hết các khung bên trong nó.)");
            while (true)
            {
                var r = ed.GetEntity(new PromptEntityOptions($"\n>> Khung thứ {grp.Sum(g => g.fr.Count) + 1}  <Enter = xong>: ") { AllowNone = true });
                if (r.Status == PromptStatus.None || r.Status == PromptStatus.Cancel) break;
                if (r.Status != PromptStatus.OK) { Msg("   ! Trượt, chọn lại."); continue; }
                using (var tr = db.TransactionManager.StartTransaction())
                {
                    var e = (Entity)tr.GetObject(r.ObjectId, OpenMode.ForRead);
                    int at = grp.FindIndex(g => g.id == r.ObjectId);
                    if (at >= 0)
                    {
                        grp.RemoveAt(at);
                        e.Unhighlight();
                        Msg($"   - bỏ chọn, còn {grp.Sum(g => g.fr.Count)} khung.");
                    }
                    else
                    {
                        var rs = FramesOf(tr, r.ObjectId);
                        if (rs.Count > 0)
                        {
                            grp.Add((r.ObjectId, rs));
                            e.Highlight();
                            Msg($"   + đã chọn {grp.Sum(g => g.fr.Count)} khung" + (rs.Count > 1 ? $" (đọc được {rs.Count} khung trong xref/block)." : "."));
                        }
                        else Msg(e is BlockReference
                            ? "   ! Trong xref/block này không có khung hợp lệ (pline kín 4 đỉnh, vuông góc)."
                            : "   ! Đối tượng này không phải khung (pline kín 4 đỉnh, vuông góc).");
                    }
                    tr.Commit();
                }
            }
            using (var tr = db.TransactionManager.StartTransaction())
            {
                foreach (var g in grp) ((Entity)tr.GetObject(g.id, OpenMode.ForRead)).Unhighlight();
                tr.Commit();
            }
            return grp;
        }

        public void Run()
        {
            var kw = new PromptKeywordOptions("\nCách chọn khung [Lanluot tung khung theo thu tu/Quet chon] <Lanluot>: ") { AllowNone = true };
            kw.Keywords.Add("Lanluot");
            kw.Keywords.Add("Quet");
            var rk = ed.GetKeywords(kw);
            if (rk.Status != PromptStatus.OK && rk.Status != PromptStatus.None) return;
            bool seq = !(rk.Status == PromptStatus.OK && rk.StringResult == "Quet");
            bool renum = false;
            List<(ObjectId id, List<Frame> fr)> grp;
            if (seq)
            {
                var k2 = new PromptKeywordOptions("\nSố hiệu / tên layout [Cosan trong khung/Danhlai theo thu tu chon] <Cosan>: ") { AllowNone = true };
                k2.Keywords.Add("Cosan");
                k2.Keywords.Add("Danhlai");
                var r2 = ed.GetKeywords(k2);
                if (r2.Status != PromptStatus.OK && r2.Status != PromptStatus.None) return;
                renum = r2.Status == PromptStatus.OK && r2.StringResult == "Danhlai";
                grp = PickSeq();
            }
            else
            {
                var sel = ed.GetSelection(new PromptSelectionOptions { MessageForAdding = "\nQuét chọn các KHUNG đã có sẵn (pline kín 4 đỉnh) - chọn cả XREF / BLOCK cũng được: " },
                                          new SelectionFilter(new[] { new TypedValue(0, "LWPOLYLINE,POLYLINE,INSERT") }));
                grp = new List<(ObjectId, List<Frame>)>();
                if (sel.Status == PromptStatus.OK)
                {
                    Msg("Đang đọc khung ...");
                    using (var tr = db.TransactionManager.StartTransaction())
                    {
                        foreach (var id in sel.Value.GetObjectIds())
                        {
                            var rs = FramesOf(tr, id);
                            if (rs.Count > 0) grp.Add((id, rs));
                        }
                        tr.Commit();
                    }
                }
            }
            if (grp.Count == 0) { Msg("Không chọn được khung nào."); return; }

            double f = s.UnitM ? 0.001 : 1.0, cs = 1.0 / (s.Scale * f);
            var frs = grp.SelectMany(g => g.fr).ToList();
            // quét chọn dính cả ô chữ nhật khác khổ (ô lô, khung tên nhỏ...) -> chọn khổ khung in
            if (!seq && frs.Count > 1)
            {
                var keep = GkGeo.AskSizes(frs, Msg);
                if (keep.Count < frs.Count) Msg($"   Bỏ {frs.Count - keep.Count} hình chữ nhật khác khổ.");
                frs = keep;
            }

            // số hiệu mẫu: chỉ nhận chữ cùng layer + cỡ chữ với mẫu -> không lấy nhầm tên lô, ghi chú, kích thước
            TextRec? smp = null;
            if (!renum)
            {
                var po = new PromptNestedEntityOptions("\nClick 1 SỐ HIỆU tờ mẫu (chữ trong khung) <Enter = tự tìm>: ") { AllowNone = true };
                var pr = ed.GetNestedEntity(po);
                if (pr.Status == PromptStatus.OK)
                    using (var tr = db.TransactionManager.StartTransaction())
                    {
                        var o = tr.GetObject(pr.ObjectId, OpenMode.ForRead) as Entity;
                        if (o != null && GkGeo.TextOf(o, out _, out var ss, out _, out var hh))
                        {
                            double k = o is AttributeReference ? 1.0 : new Autodesk.AutoCAD.Geometry.Vector3d(0, 1, 0).TransformBy(pr.Transform).Length;
                            string lay = o.Layer;
                            int bar = lay.LastIndexOf('|');
                            if (bar >= 0) lay = lay.Substring(bar + 1);
                            smp = new TextRec { S = ss, H = hh * k, Lay = lay };
                            Msg($"   Số hiệu mẫu \"{ss}\": layer {lay}, cao chữ {hh * k:0.##}.");
                        }
                        else Msg("   ! Đối tượng vừa chọn không phải chữ -> tự tìm như cũ.");
                        tr.Commit();
                    }
            }

            List<TextRec?> nms;
            using (var tr = db.TransactionManager.StartTransaction())
            {
                var texts = GkGeo.ModelTexts(tr, db, s.TxLay);
                if (smp.HasValue)
                {
                    texts = GkGeo.LikeSample(texts, smp.Value);
                    Msg($"   {texts.Count} chữ cùng layer + cỡ chữ với mẫu.");
                }
                nms = GkGeo.TextsFor(frs, texts, Msg);
                tr.Commit();
            }
            int nNo = nms.Count(x => x == null);
            if (nNo > 0 && !renum) Msg($"  ! {nNo} khung không tìm được số hiệu -> đánh số mới theo tiền tố \"{s.Pre}\".");
            var items = frs.Select((fr, i) => new SheetItem
            {
                Name = nms[i]?.S,
                TextAng = nms[i]?.Rot,
                Cx = fr.Cx, Cy = fr.Cy, Ang = fr.A,
                Fw = fr.W * cs, Fh = fr.H * cs,
                Ar = fr.Ar
            }).ToList();
            Msg($"Đọc được {items.Count} khung.");

            if (seq) Msg("Giữ đúng thứ tự bạn đã chọn.");
            else if (items.All(x => x.Name != null))
                items = items.OrderBy(x => x.Name, Comparer<string>.Create(GkGeo.NatCmp)).ToList();
            else
            {
                items = GkGeo.FromBottomRight(items, x => x.Cx, x => x.Cy, x => x.Ang, 0.8 * items.Min(x => Math.Max(x.Fw, x.Fh)) / cs);
            }

            // khung chưa có tên thì đánh số mới theo tiền tố
            int cnt = s.Start - 1;
            foreach (var it in items)
            {
                if (renum) it.Name = null;
                if (it.Name != null) continue;
                cnt++;
                it.Name = s.Pre + (cnt < 10 ? "0" : "") + cnt;
            }

            if (!s.MkLay) { Msg(">> Đã đọc khung nhưng ô \"Tạo layout + viewport\" đang tắt -> không tạo layout."); return; }
            Msg($"Đang tạo layout ({(s.NPer > 1 ? s.NPer + " khung / layout" : "1 khung / layout")}) ...");
            int made;
            using (doc.LockDocument())
                made = new GkLayouts(doc, s, sd).Build(items, cs, seq);
            try { LayoutManager.Current.CurrentLayout = "Model"; } catch { }
            Msg($">> Hoàn tất: {items.Count} khung -> {made} layout.");
        }
    }
}
