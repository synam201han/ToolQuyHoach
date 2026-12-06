using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Forms;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Runtime;
using ToolQuyHoach.Common;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Application;
using AcColor = Autodesk.AutoCAD.Colors.Color;

[assembly: CommandClass(typeof(ToolQuyHoach.Tkl.RdlCommand))]

namespace ToolQuyHoach.Tkl
{
    // Cài đặt lệnh RDL (lưu %APPDATA%\ToolQuyHoach\rdl.xml)
    public class RdlSettings
    {
        public string BlkName = "";
        public double Sc = 1;
        public string Hpre = "HATCH_";     // (cũ, không dùng) tiền tố layer hatch lô nay lấy theo cài đặt TKL
        public string Pre = "BLK_";        // tiền tố layer block
        public string Tag = "";            // attribute ghi tên lô
        public bool Skip = true;           // bỏ qua lô đã có block này
        public bool Dem = true;            // vẽ bảng ĐẾM LÔ (3 nhóm ĐL / LK / SL)
        public bool Stt = false;           // đánh số thứ tự lô (theo dãy lô, như N2) vào attribute Tag
        public string SttPre = "";         // tiền tố số thứ tự: "L" -> L1, L2...
        public int SttStart = 1;           // số bắt đầu
        public int Mode = 0;               // 0 rải block vào tâm lô (+ đếm) ; 1 chọn block đã rải -> thống kê số lô
        public int Kieu = 0;               // bảng ĐẾM LÔ: 0 gộp (mẫu điển hình + 1 dòng Khác) ; 1 chi tiết theo loại lô TKL (chuẩn hóa / không chuẩn hóa)
        public int Theo = 0;               // phân loại lô: 0 loại lô TKL (layer hatch) ; 1 màu hatch (mỗi màu hatch = 1 loại, layer BLK_MAU_..)
        public int Ten = 1;                // tên layer block: 1 theo bảng đếm ("Đếm Lô Liền Kề LK 5x14", như layer người dùng tự đặt) ; 0 tiền tố + mã loại (BLK_LK_5x14)
        public int Src = 2;                // rải block - lô lấy từ: 1 nét bo lô (polyline kín, phân loại như TKL) ; 2 hatch lô (phân loại theo hatch)
    }

    // RDL: rải block vào tâm từng lô theo hatch lô (của TKL). Layer block = tiền tố + loại lô lấy từ layer hatch
    // (HATCH_LK_5x14 -> BLK_LK_5x14) hoặc theo màu hatch (BLK_MAU_30); màu layer block lấy bảng màu riêng, không trùng màu hatch
    public class RdlCommand
    {
        [CommandMethod("RDL", CommandFlags.Modal | CommandFlags.UsePickSet)]
        public void Rdl()
        {
            var doc = AcApp.DocumentManager.MdiActiveDocument;
            var db = doc.Database;
            var ed = doc.Editor;
            var pre = ed.SelectImplied();
            var preIds = pre.Status == PromptStatus.OK ? pre.Value.GetObjectIds() : null;

            var s = SettingsStore.Load<RdlSettings>("rdl");
            while (true)
            {
                DialogResult r;
                using (var f = new RdlForm(s)) r = AcApp.ShowModalDialog(f);
                if (r == DialogResult.Cancel) return;
                if (r == DialogResult.OK) break;
                // nút "Chọn <": pick 1 block trên bản vẽ
                var peo = new PromptEntityOptions("\nPick chọn 1 Block mẫu để rải vào tâm lô: ");
                peo.SetRejectMessage("\nĐối tượng bạn chọn không phải là Block!");
                peo.AddAllowedClass(typeof(BlockReference), false);
                var pr = ed.GetEntity(peo);
                if (pr.Status != PromptStatus.OK) continue;
                using (var tr = db.TransactionManager.StartTransaction())
                {
                    var br = (BlockReference)tr.GetObject(pr.ObjectId, OpenMode.ForRead);
                    var btrId = br.IsDynamicBlock ? br.DynamicBlockTableRecord : br.BlockTableRecord;
                    s.BlkName = ((BlockTableRecord)tr.GetObject(btrId, OpenMode.ForRead)).Name;
                    tr.Commit();
                }
                ed.WriteMessage($"\n>> Block rải vào tâm lô: {s.BlkName}");
            }
            SettingsStore.Save("rdl", s);

            // chức năng 2: chọn các block lô đã rải -> thống kê số lô theo layer block
            if (s.Mode == 1)
            {
                ObjectId[] bids = preIds;
                if (bids == null)
                {
                    var pso = new PromptSelectionOptions { MessageForAdding = "\nQuét chọn các BLOCK lô cần thống kê (layer Đếm Lô ... / " + s.Pre + "...): " };
                    var res = ed.GetSelection(pso, new SelectionFilter(new[] { new TypedValue((int)DxfCode.Start, "INSERT") }));
                    if (res.Status != PromptStatus.OK) { ed.WriteMessage("\nĐã hủy."); return; }
                    bids = res.Value.GetObjectIds();
                }
                try { if (s.Theo == 1) RunCountMau(doc, s, bids); else RunCount(doc, s, bids); }
                catch (System.Exception ex) { ed.WriteMessage("\nLỗi: " + ex.Message); }
                return;
            }

            if (string.IsNullOrWhiteSpace(s.BlkName)) { ed.WriteMessage("\nChưa chọn block."); return; }
            // kiểm tra block TRƯỚC khi bắt quét chọn lô
            using (var tr = db.TransactionManager.StartOpenCloseTransaction())
                if (!((BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead)).Has(s.BlkName))
                {
                    ed.WriteMessage($"\n[RDL] Bản vẽ không có block \"{s.BlkName}\" -> không rải được. Chạy lại RDL, chọn block trong danh sách hoặc bấm \"Chọn <\".");
                    return;
                }

            // rải block: 1 ĐÃ CÓ NÉT BO LÔ (polyline kín, phân loại như TKL), 2 ĐÃ CÓ HATCH (phân loại theo hatch)
            int src = s.Src == 2 ? 2 : 1;
            var okT = src == 1 ? new[] { "LWPOLYLINE", "POLYLINE" } : new[] { "HATCH" };
            ObjectId[] ids = preIds?.Where(id => okT.Contains(id.ObjectClass.DxfName)).ToArray();
            if (ids != null && ids.Length == 0) ids = null;
            if (ids == null)
            {
                var pso = new PromptSelectionOptions
                {
                    MessageForAdding = src == 1 ? "\nQuét chọn các LÔ ĐÃ CÓ (nét bo lô polyline kín): "
                                     : s.Theo == 1 ? "\nQuét chọn các HATCH lô (mỗi màu hatch = 1 loại lô): "
                                     : "\nQuét chọn các HATCH lô (layer hatch lô của TKL): "
                };
                // quét không lọc rồi tự lọc: không có lô nào dùng được -> báo lý do (chọn nhầm chế độ, block / xref...)
                var res = ed.GetSelection(pso);
                if (res.Status != PromptStatus.OK) { ed.WriteMessage("\nĐã hủy."); return; }
                var all = res.Value.GetObjectIds();
                ids = all.Where(id => okT.Contains(id.ObjectClass.DxfName)).ToArray();
                if (ids.Length == 0)
                {
                    int nLine = all.Count(id => new[] { "LINE", "ARC", "SPLINE" }.Contains(id.ObjectClass.DxfName));
                    int nPl = all.Count(id => id.ObjectClass.DxfName == "LWPOLYLINE" || id.ObjectClass.DxfName == "POLYLINE");
                    int nHat = all.Count(id => id.ObjectClass.DxfName == "HATCH");
                    int nBlk = all.Count(id => id.ObjectClass.DxfName == "INSERT");
                    var why = new List<string>();
                    if (nHat > 0) why.Add($"{nHat} hatch -> chọn chức năng \"2. ĐÃ CÓ HATCH\"");
                    if (nPl > 0) why.Add($"{nPl} polyline -> nét bo lô kín: chọn chức năng \"1. ĐÃ CÓ NÉT BO LÔ\"");
                    if (nLine > 0) why.Add($"{nLine} line / arc / spline: nét bao / nét chia CHƯA BO -> chạy TKL bo lô trước rồi RDL");
                    if (nBlk > 0) why.Add($"{nBlk} block / xref (block lô đã rải: chọn chức năng \"3. ĐÃ CÓ BLOCK\"; lô nằm trong block: explode hoặc bind xref trước)");
                    int nOther = all.Length - nPl - nLine - nHat - nBlk;
                    if (nOther > 0) why.Add($"{nOther} đối tượng loại khác (chữ, dim, đường tròn...)");
                    ed.WriteMessage($"\n[RDL] Vùng quét có {all.Length} đối tượng nhưng không có " +
                                    (src == 1 ? "nét bo lô (polyline kín)" : "hatch lô") + " nào:\n  - " + string.Join("\n  - ", why));
                    return;
                }
            }

            try { Run(doc, s, ids, src); }
            catch (System.Exception ex) { ed.WriteMessage("\nLỗi: " + ex.Message); }
        }

        sealed class Lot
        {
            public List<P2> Pts;
            public P2 Lp;
            public int? Pos;       // vị trí loại lô trong danh mục, null = layer hatch ngoài danh mục
            public string Key;     // mã loại (đuôi tên layer)
            public AcColor Col;    // màu hatch đang hiện của lô; null = nét bo lô chưa hatch
            public string CKey;    // mã màu hatch (MAU_30, MAU_255-128-0) - phân loại theo màu hatch
            public string HLay;    // layer hatch
            public string Sub;     // lô góc vát: mặt tiền + vát ("MT13_V4") -> layer block riêng (bảng chi tiết)
            public string Name = "";
        }

        // lô góc vát (loại V) từ đường biên: đo lại a x b vát như TKL -> đuôi "MT13_V4"; không phải hình vát -> null
        internal static string SubOf(List<LotType> types, int pos, List<P2> pts, TklSettings cfg)
        {
            if (pts == null || types[pos].Kind != "V") return null;
            double fac = new[] { 1.0, 0.001, 0.01 }[Math.Max(0, Math.Min(2, cfg.Unt))];
            double xg = cfg.Vgoc * Math.PI / 180.0, rmin = 1.0 - 0.01 * Math.Min(90.0, Math.Max(0.0, cfg.Vcanh));
            var sh = Catalog.GetShape(pts.Select(p => new Vtx(p, 0)).ToList(), xg, rmin, false);
            return sh.Kind == "V" ? Catalog.VTag(types[pos], sh.D.Select(x => x * fac).ToArray()) : null;
        }

        static void Run(Autodesk.AutoCAD.ApplicationServices.Document doc, RdlSettings s, ObjectId[] ids, int src)
        {
            var db = doc.Database;
            var ed = doc.Editor;
            var cfg = TklSettings.Current.Clone();
            var types = Catalog.BuildTypes(new[] { Catalog.ParseSizes(cfg.Cdl), Catalog.ParseSizes(cfg.Clk), Catalog.ParseSizes(cfg.Csl) });
            string bpre = s.Pre ?? "";
            var hpres = HatchPres(cfg);
            bool mau = src == 2 && s.Theo == 1;
            var lots = new List<Lot>();
            string RowKey(int k) => RdlCommand.RowKey(types, k);

            // 1. ĐÃ CÓ HATCH: loại lô theo layer hatch (hoặc theo màu hatch)
            int nBadH = 0, nOtherH = 0;
            if (src == 2)
                using (var tr = db.TransactionManager.StartTransaction())
                {
                    foreach (var id in ids)
                    {
                        if (!(tr.GetObject(id, OpenMode.ForRead) is Hatch h)) continue;
                        string key = HatchKey(h.Layer, hpres, types, out var pos);
                        // theo loại lô TKL: chỉ lấy hatch lô của TKL (layer HATCH_...), bỏ hatch quy hoạch / mặt nước... quét lẫn vào
                        if (!mau && !pos.HasValue && !hpres.Any(p => h.Layer.StartsWith(p, StringComparison.OrdinalIgnoreCase))) { nOtherH++; continue; }
                        var pts = OuterPts(h);
                        if (pts == null) { nBadH++; continue; }
                        // màu hatch đang hiện: ByLayer / ByBlock -> màu layer hatch
                        var col = h.Color.IsByLayer || h.Color.IsByBlock
                            ? ((LayerTableRecord)tr.GetObject(h.LayerId, OpenMode.ForRead)).Color : h.Color;
                        lots.Add(new Lot { Pts = pts, Lp = G.LabelPt(pts, Interior(pts)), Pos = pos, Key = pos.HasValue ? RowKey(pos.Value) : key, Col = col,
                                           CKey = ColorKey(col), HLay = h.Layer, Sub = pos.HasValue && !mau ? SubOf(types, pos.Value, pts, cfg) : null });
                    }
                    tr.Commit();
                }
            if (nBadH > 0) ed.WriteMessage($"\n[RDL] Bỏ qua {nBadH} hatch không đọc được đường biên.");
            if (nOtherH > 0) ed.WriteMessage($"\n[RDL] Bỏ qua {nOtherH} hatch không phải hatch lô TKL (layer không bắt đầu bằng {string.Join(" / ", hpres)}).");
            // ô ký hiệu màu trong bảng đếm của TKL (hatch chữ nhật nhỏ trên layer HATCH_..) quét lẫn: không phải lô
            if (lots.Count >= 3)
            {
                var ars = lots.Select(l => Math.Abs(Area(l.Pts))).OrderBy(a => a).ToList();
                double med = ars[ars.Count / 2];
                int nSw = lots.RemoveAll(l =>
                {
                    double a = Math.Abs(Area(l.Pts));
                    var b = Box.Of(l.Pts);
                    return l.Pts.Count <= 5 && a < 0.1 * med && Math.Abs((b.MaxX - b.MinX) * (b.MaxY - b.MinY) - a) <= 0.01 * a;
                });
                if (nSw > 0) ed.WriteMessage($"\n[RDL] Bỏ qua {nSw} hatch chữ nhật quá nhỏ (ô ký hiệu màu của bảng đếm).");
            }
            // 2. ĐÃ CÓ NÉT BO LÔ (polyline kín): phân loại như TKL chế độ 2 (dùng cài đặt phân loại của TKL), không hatch
            if (src == 1)
            {
                cfg.Mode = 1;
                var tk = new TklRun(doc, cfg) { Ids = ids, ClassifyOnly = true };
                tk.Run();
                if (tk.Out == null || tk.Out.Count == 0) { ed.WriteMessage("\n[RDL] Không có lô nào để rải block."); return; }
                foreach (var r in tk.Out)
                    lots.Add(new Lot { Pts = r.pts, Lp = r.lp, Pos = r.pos, Key = RowKey(r.pos), Sub = Catalog.VTag(types[r.pos], r.kd) });
            }
            if (lots.Count == 0) { ed.WriteMessage("\nKhông có lô nào (polyline kín / hatch) đọc được."); return; }
            // lô trùng nhau (hatch / nét bo vẽ chồng): 1 lô chỉ 1 block
            double dtol = Math.Max(1e-6, 0.01 / new[] { 1.0, 0.001, 0.01 }[Math.Max(0, Math.Min(2, cfg.Unt))]);
            var dd = CadGeom.Dups(lots.Select(l => (Box.Of(l.Pts), Area(l.Pts))).ToList(), dtol);
            if (dd.Count > 0)
            {
                lots = lots.Where((l, i) => !dd.Contains(i)).ToList();
                ed.WriteMessage($"\n[RDL] Bỏ {dd.Count} lô trùng nhau (vẽ chồng) - mỗi lô chỉ 1 block.");
            }
            // đánh số thứ tự: sắp lô theo dãy thật (như N2), không phụ thuộc trục X của CAD
            if (s.Stt && lots.Count > 1)
            {
                var map = new Dictionary<N2.N2Run.Lot, Lot>();
                var nl = new List<N2.N2Run.Lot>();
                foreach (var l in lots)
                {
                    var k = new N2.N2Run.Lot { Pts = l.Pts, Area = Math.Abs(Area(l.Pts)), Bx = Box.Of(l.Pts), C = l.Lp };
                    map[k] = l; nl.Add(k);
                }
                try { lots = N2.N2Run.Order(nl).Select(k => map[k]).ToList(); }
                catch { lots = lots.OrderByDescending(l => Math.Round(l.Lp.Y, 0)).ThenBy(l => l.Lp.X).ToList(); }
            }
            int stt = s.SttStart;

            using (var tr = db.TransactionManager.StartTransaction())
            {
                var bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
                if (!bt.Has(s.BlkName)) { ed.WriteMessage($"\nKhông có block \"{s.BlkName}\" trong bản vẽ."); return; }
                var blkId = bt[s.BlkName];
                var space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
                var dw = new Draw(db, tr, space);

                double minX = lots.Min(l => l.Pts.Min(p => p.X)), maxX = lots.Max(l => l.Pts.Max(p => p.X));
                double minY = lots.Min(l => l.Pts.Min(p => p.Y)), maxY = lots.Max(l => l.Pts.Max(p => p.Y));
                bool InBox(double x, double y) => x >= minX && x <= maxX && y >= minY && y <= maxY;

                // chữ (tên lô) + block đã có trong vùng
                var texts = new List<(P2 p, double h, string v)>();
                var olds = new List<(P2 p, ObjectId id)>();
                foreach (ObjectId eid in space)
                {
                    var o = tr.GetObject(eid, OpenMode.ForRead);
                    if (o is DBText t && InBox(t.Position.X, t.Position.Y))
                    {
                        var p = t.HorizontalMode == TextHorizontalMode.TextLeft && t.VerticalMode == TextVerticalMode.TextBase ? t.Position : t.AlignmentPoint;
                        texts.Add((new P2(p.X, p.Y), t.Height, t.TextString));
                    }
                    else if (o is MText m && InBox(m.Location.X, m.Location.Y))
                        texts.Add((new P2(m.Location.X, m.Location.Y), m.TextHeight, m.Text));
                    else if (o is BlockReference br && InBox(br.Position.X, br.Position.Y))
                    {
                        var btrId = br.IsDynamicBlock ? br.DynamicBlockTableRecord : br.BlockTableRecord;
                        if (btrId == blkId) olds.Add((new P2(br.Position.X, br.Position.Y), eid));
                    }
                }

                int n = 0, nSkip = 0, nMove = 0, nLock = 0;
                var cnt = new SortedDictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                var blkCnt = new Dictionary<int, int>();     // số block (mới + đã có) trong lô theo loại
                var lay = new BlkLays(db, tr, dw, types, bpre, s.Kieu == 1, hpres[0], s.Ten == 1);
                var ml = mau ? MauLays(tr, db, dw, lots, bpre) : null;
                foreach (var lot in lots)
                {
                    // tên lô = chữ cao nhất nằm trong lô
                    lot.Name = texts.Where(t => G.Inside(t.p, lot.Pts)).OrderByDescending(t => t.h).Select(t => t.v).FirstOrDefault() ?? "";
                    // layer block theo loại lô chuẩn hóa / theo màu hatch (màu layer block riêng, không trùng màu hatch)
                    string bl = mau ? ml[lot.CKey].lay : lot.Pos.HasValue ? lay.Of(lot.Pos.Value, lot.Sub) : lay.Other(lot.Key, lot.Col);
                    var had = olds.Where(o => G.Inside(o.p, lot.Pts)).ToList();
                    if (had.Count > 0 && s.Skip)
                    {
                        // lô đã có block (rải lần trước, có thể theo cách phân loại khác): không rải chồng,
                        // chuyển block có sẵn sang layer theo loại lô hiện tại
                        nSkip++;
                        if (lot.Pos.HasValue) blkCnt[lot.Pos.Value] = (blkCnt.TryGetValue(lot.Pos.Value, out var c0) ? c0 : 0) + 1;
                        foreach (var o in had)
                        {
                            var ob = (BlockReference)tr.GetObject(o.id, OpenMode.ForRead);
                            if (string.Equals(ob.Layer, bl, StringComparison.OrdinalIgnoreCase)) continue;
                            if (((LayerTableRecord)tr.GetObject(ob.LayerId, OpenMode.ForRead)).IsLocked) { nLock++; continue; }
                            if (!ob.IsWriteEnabled) ob.UpgradeOpen();
                            ob.Layer = bl;
                            nMove++;
                        }
                        continue;
                    }
                    if (s.Stt) lot.Name = (s.SttPre ?? "") + (stt++).ToString();
                    // đánh số mà chưa đặt Tag -> ghi vào attribute đầu tiên của block
                    dw.InsertBlock(blkId, lot.Lp, s.Sc, bl, s.Stt && string.IsNullOrEmpty(s.Tag) ? "*" : s.Tag, lot.Name);
                    n++;
                    cnt[bl] = (cnt.TryGetValue(bl, out var c) ? c : 0) + 1;
                    if (lot.Pos.HasValue) blkCnt[lot.Pos.Value] = (blkCnt.TryGetValue(lot.Pos.Value, out var c1) ? c1 : 0) + 1;
                }

                // 3. bảng ĐẾM LÔ: theo màu hatch (mỗi màu 1 dòng) hoặc 3 nhóm Biệt thự đơn lập / Liền kề / Song lập
                if (s.Dem && mau)
                {
                    var rows = ml.Select(kv => (kv.Value.lay, kv.Value.label, MauOrd(kv.Key),
                                                lots.Where(l => l.CKey == kv.Key).Select(l => l.Name).ToList())).ToList();
                    PlaceDem(ed, dw, cfg, DemMau(rows, cfg.Pre), lots.Count, !string.IsNullOrEmpty(s.Tag) || lots.Any(l => l.Name != ""),
                             null, minX, minY, maxX, maxY);
                }
                else if (s.Dem)
                {
                    var items = lots.Where(l => l.Pos.HasValue).Select(l => (l.Pos.Value, l.Name)).ToList();
                    var subs = lots.Where(l => l.Pos.HasValue).Select(l => l.Sub).ToList();
                    DemTable(ed, dw, cfg, types, items, lay.Of, blkCnt, minX, minY, maxX, maxY,
                             !string.IsNullOrEmpty(s.Tag) || items.Any(i => i.Name != ""), s.Kieu == 1, subs, lay.Of);
                    int nOut = lots.Count(l => !l.Pos.HasValue);
                    if (nOut > 0) ed.WriteMessage($"\n[RDL] {nOut} lô có layer hatch ngoài danh mục -> không có trong bảng ĐẾM LÔ.");
                }
                tr.Commit();
                if (lay.Fixed > 0) ed.WriteMessage($"\n[RDL] Đổi màu {lay.Fixed} layer block cũ đang trùng màu hatch lô sang màu riêng.");
                if (mau) ed.WriteMessage($"\n[RDL] Phân loại theo màu hatch: {ml.Count} màu.");
                ed.WriteMessage($"\n[RDL] {lots.Count} lô: rải {n} block \"{s.BlkName}\" vào tâm lô" +
                                (nSkip > 0 ? $", {nSkip} lô đã có block (không rải chồng)" : "") + ".");
                foreach (var kv in cnt) ed.WriteMessage($"\n   {kv.Key}: {kv.Value}");
                if (nMove > 0) ed.WriteMessage($"\n[RDL] Chuyển {nMove} block \"{s.BlkName}\" có sẵn trong lô sang layer theo loại lô hiện tại.");
                if (nLock > 0) ed.WriteMessage($"\n[RDL] {nLock} block có sẵn nằm trên layer đang khóa -> giữ nguyên layer.");
                if (n == 0 && nSkip > 0)
                    ed.WriteMessage($"\n[RDL] Mọi lô đã có block \"{s.BlkName}\" -> không rải thêm. Muốn rải chồng: bỏ tick \"Bỏ qua lô đã có block này\".");
            }
        }

        // loại lô -> dòng bảng ĐẾM LÔ: mẫu điển hình giữ nguyên; còn lại (vát góc PL2, ngoài chuẩn hóa, ĐL / SL lỗi, xẻ khe)
        // về dòng "Khác" của nhóm -> mỗi dòng bảng = 1 layer block = 1 ký hiệu màu
        static int RowPos(List<LotType> types, int k)
        {
            if (types[k].Kind == "R" || types[k].Kind == "M") return k;
            int g = types[k].Group == 1 ? 0 : types[k].Group;
            int ng = types.FindIndex(t => (t.Group == 1 ? 0 : t.Group) == g && t.Kind == "NG" && !Catalog.IsLoi(t.Key));
            return ng >= 0 ? ng : k;
        }

        static string RowKey(List<LotType> types, int k)
        {
            var key = types[RowPos(types, k)].Key;
            return key.EndsWith("_NGOAI") ? key.Substring(0, key.Length - 6) + "_KHAC" : key;
        }

        // tiền tố layer hatch lô: theo cài đặt TKL (HATCH_), thêm HATCH_ mặc định nếu TKL đặt khác
        static string[] HatchPres(TklSettings cfg) =>
            new[] { string.IsNullOrWhiteSpace(cfg.Hpre) ? "HATCH_" : cfg.Hpre.Trim(), "HATCH_" }
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

        // layer hatch (HATCH_SL_9x18) -> mã loại (SL_9x18) + vị trí trong danh mục; không thuộc danh mục: pos null
        static string HatchKey(string layer, string[] pres, List<LotType> types, out int? pos)
        {
            string first = null;
            foreach (var p in pres)
            {
                if (!layer.StartsWith(p, StringComparison.OrdinalIgnoreCase)) continue;
                var k = layer.Substring(p.Length);
                pos = Catalog.TPos(k, types);
                if (pos.HasValue) return k;
                if (first == null) first = k;
            }
            pos = Catalog.TPos(layer, types);
            return pos.HasValue ? layer : first ?? layer;
        }

        // đuôi tên layer block (LK_5x14, SL_KHAC...) -> loại lô; không thuộc danh mục: null
        static int? KeyPos(string key, List<LotType> types)
        {
            if (key.EndsWith("_KHAC", StringComparison.OrdinalIgnoreCase)) key = key.Substring(0, key.Length - 5) + "_NGOAI";
            return Catalog.TPos(key, types);
        }

        // ---- TÊN LAYER BLOCK THEO BẢNG ĐẾM (quy ước người dùng đang dùng khi rải block tay) ----
        // "Đếm Lô Liền Kề LK 5x14", "Đếm Lô Song Lập SL 9x20", "Đếm Lô Đơn Lập ĐL 12x20", "Đếm Lô Đơn Lập Khác"...

        // so tên layer: dựng sẵn / tổ hợp dấu như nhau, không phân biệt hoa thường, gộp khoảng trắng
        static string Norm(string s) =>
            System.Text.RegularExpressions.Regex.Replace((s ?? "").Normalize(System.Text.NormalizationForm.FormC), @"\s+", " ").Trim().ToLowerInvariant();

        static string GrpName(int g) => g == 3 ? "Đơn Lập" : g == 2 ? "Song Lập" : "Liền Kề";   // xẻ khe tính vào Liền kề

        // tên layer hợp lệ: bỏ ký tự CAD không cho dùng trong tên
        static string SafeLay(string n)
        {
            foreach (var ch in "<>/\\\":;?*|,=`") n = n.Replace(ch, '_');
            return n.Trim();
        }

        // tên layer block của loại k: [0] = tên chuẩn, sau đó tên cũ cũng nhận (bảng ghi "Đếm Lô Biệt Thự Đơn Lập ...")
        // ct = chi tiết: loại ngoài mẫu điển hình / đầu mỏm có layer riêng; gộp: về layer "... Khác" của nhóm
        // sub = đuôi mặt tiền + vát của lô góc vát ("MT13_V4") -> "Đếm Lô Song Lập SL11 MT13 V4"; "" = chỉ mã ("Đếm Lô Song Lập SL11")
        static string[] DemNames(List<LotType> types, int k, bool ct, string sub = null)
        {
            var t = types[k];
            string tail = t.Kind == "R" ? t.Code.Replace("DL ", "ĐL ")
                        : t.Kind == "M" ? "Chuẩn Hóa Đầu Mỏm"
                        : !ct ? "Khác"
                        : t.Kind == "V" ? t.Code + (sub == null ? " vát góc" : sub == "" ? "" : " " + sub.Replace('_', ' '))
                        : t.Kind == "XK" ? "Xẻ Khe 8m"
                        : Catalog.IsLoi(t.Key) ? "Lỗi" : "Ngoài Chuẩn Hóa";
            var res = new List<string> { SafeLay("Đếm Lô " + GrpName(t.Group) + " " + tail) };
            if (t.Group == 3) res.Add(SafeLay(tail == "Khác" ? "Đếm Lô Biệt Thự Khác" : "Đếm Lô Biệt Thự Đơn Lập " + tail));
            return res.ToArray();
        }

        // layer block lô góc vát có đuôi mặt tiền + vát: "LK_SL11_MT13_V4", "Đếm Lô Song Lập SL11 MT13 V4"
        // -> trả đuôi "MT13_V4", lay bỏ đuôi; không có đuôi -> null
        static readonly System.Text.RegularExpressions.Regex SubRx = new System.Text.RegularExpressions.Regex(
            @"[ _](MT[\d.]+)[ _](V[\d.]+)$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

        static string SplitSub(ref string lay)
        {
            var m = SubRx.Match(lay);
            if (!m.Success) return null;
            lay = lay.Substring(0, m.Index);
            return (m.Groups[1].Value + "_" + m.Groups[2].Value).ToUpperInvariant();
        }

        // layer "Đếm Lô ..." -> loại lô (gộp "Khác" -> ngoài chuẩn hóa của nhóm, khac = true)
        static Dictionary<string, (int pos, bool khac)> DemMap(List<LotType> types)
        {
            // khóa = Norm(tên layer)
            var res = new Dictionary<string, (int, bool)>();
            for (int k = 0; k < types.Count; k++)
            {
                bool other = types[k].Kind != "R" && types[k].Kind != "M";
                foreach (var n in DemNames(types, k, false)) if (!res.ContainsKey(Norm(n))) res[Norm(n)] = (RowPos(types, k), other);
                foreach (var n in DemNames(types, k, true)) if (!res.ContainsKey(Norm(n))) res[Norm(n)] = (k, false);
                // lô góc vát đã bỏ đuôi mặt tiền + vát ("Đếm Lô Song Lập SL11")
                if (types[k].Kind == "V")
                    foreach (var n in DemNames(types, k, true, "")) if (!res.ContainsKey(Norm(n))) res[Norm(n)] = (k, false);
            }
            return res;
        }

        // Layer block theo dòng bảng ĐẾM LÔ. Màu lấy từ bảng màu RIÊNG của block (Draw.BlkColor), không trùng màu hatch lô TKL:
        // layer block cũ đang cùng màu hatch -> đổi sang màu riêng; layer người dùng đã tự đổi màu thì giữ nguyên.
        sealed class BlkLays
        {
            readonly Database db; readonly Transaction tr; readonly Draw dw; readonly List<LotType> types; readonly string pre, hpre;
            readonly List<int> rows, extra;
            readonly bool ct, dem;
            readonly Dictionary<string, int> others = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            readonly Dictionary<int, AcColor> hcols = new Dictionary<int, AcColor>();
            public int Fixed;

            // ct = bảng chi tiết theo loại lô TKL: mỗi loại lô 1 layer block (BLK_LKBT10.04.01, BLK_LK_NGOAI, BLK_SL_LOI...)
            // dem = tên layer theo bảng đếm ("Đếm Lô Liền Kề LK 5x14"); layer đã có giữ nguyên màu người dùng đặt
            public BlkLays(Database db, Transaction tr, Draw dw, List<LotType> types, string pre, bool ct, string hpre, bool dem)
            {
                this.db = db; this.tr = tr; this.dw = dw; this.types = types; this.pre = pre ?? ""; this.ct = ct; this.dem = dem;
                this.hpre = hpre ?? "";
                rows = Enumerable.Range(0, types.Count).Where(k => RowPos(types, k) == k).ToList();
                extra = Enumerable.Range(0, types.Count).Where(k => types[k].Kind != "R" && types[k].Kind != "M").ToList();
            }

            public static bool Same(AcColor a, AcColor b) => a.ColorValue.ToArgb() == b.ColorValue.ToArgb();

            // đuôi tên layer block của loại lô k
            public string KeyOf(int k) => ct ? types[k].Key : RowKey(types, k);

            // tên layer block đầy đủ của loại lô k (không tạo layer); layer có sẵn so tên bỏ qua dấu dựng sẵn / tổ hợp, khoảng trắng thừa
            Dictionary<string, string> exist;
            // sub: đuôi mặt tiền + vát lô góc vát ("MT13_V4"), chỉ dùng ở bảng chi tiết -> LK_SL11_MT13_V4 / Đếm Lô Song Lập SL11 MT13 V4
            string SubOk(int k, string sub) => ct && types[k].Kind == "V" && !string.IsNullOrEmpty(sub) ? sub : null;

            public string NameOf(int k, string sub = null)
            {
                sub = SubOk(k, sub);
                if (!dem) return pre + KeyOf(k) + (sub != null ? "_" + sub : "");
                if (exist == null)
                {
                    exist = new Dictionary<string, string>();
                    var lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
                    foreach (ObjectId id in lt)
                    {
                        var n = ((LayerTableRecord)tr.GetObject(id, OpenMode.ForRead)).Name;
                        if (!exist.ContainsKey(Norm(n))) exist[Norm(n)] = n;
                    }
                }
                var names = DemNames(types, k, ct, sub);
                foreach (var n in names) if (exist.TryGetValue(Norm(n), out var real)) return real;
                return names[0];
            }

            // màu hatch lô TKL của loại k = màu layer hatch (HATCH_SL_9x18) trong bản vẽ; chưa có layer -> màu TKL sẽ đặt
            public AcColor HatchCol(int k)
            {
                if (hcols.TryGetValue(k, out var c)) return c;
                var lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
                string n = hpre + types[k].Key;
                c = lt.Has(n) ? ((LayerTableRecord)tr.GetObject(lt[n], OpenMode.ForRead)).Color : Draw.TypeColor(types[k], k);
                hcols[k] = c;
                return c;
            }

            public string Of(int k) => Of(k, null);

            // sub: lô góc vát tách layer theo mặt tiền + vát (cùng màu với loại lô)
            public string Of(int k, string sub)
            {
                // chi tiết: loại ngoài mẫu điển hình / đầu mỏm -> layer riêng, màu nối tiếp sau các dòng bảng gộp
                bool own = ct && types[k].Kind != "R" && types[k].Kind != "M";
                int rp = RowPos(types, k);
                int idx = own ? rows.Count + extra.IndexOf(k) : rows.IndexOf(rp) < 0 ? rows.Count : rows.IndexOf(rp);
                // theo bảng đếm: layer có sẵn (người dùng tự đặt màu) dùng luôn, chưa có thì tạo màu riêng
                if (dem) return dw.MkLayer(NameOf(k, sub), Draw.BlkColor(idx));
                return own ? Make(NameOf(k, sub), Draw.BlkColor(idx), HatchCol(k))
                           : Make(pre + RowKey(types, k), Draw.BlkColor(idx), HatchCol(rp));
            }

            // layer hatch ngoài danh mục: màu riêng nối tiếp sau các dòng bảng
            public string Other(string key, AcColor hatchCol)
            {
                if (!others.TryGetValue(key, out var i)) others[key] = i = others.Count;
                var col = Draw.BlkColor(rows.Count + extra.Count + 1 + i);
                return dem ? dw.MkLayer(SafeLay("Đếm Lô " + key), col) : Make(pre + key, col, hatchCol);
            }

            string Make(string name, AcColor col, AcColor old)
            {
                var lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
                if (lt.Has(name) && old != null)
                {
                    var ltr = (LayerTableRecord)tr.GetObject(lt[name], OpenMode.ForRead);
                    if (Same(ltr.Color, old) && !Same(ltr.Color, col))
                    {
                        if (!ltr.IsWriteEnabled) ltr.UpgradeOpen();
                        ltr.Color = col;
                        Fixed++;
                    }
                }
                return dw.MkLayer(name, col);
            }
        }

        // ---- PHÂN LOẠI THEO MÀU HATCH: mỗi màu hatch = 1 loại lô = 1 layer block (BLK_MAU_30, BLK_MAU_255-128-0) ----

        static readonly string[] AciName = { "", "đỏ", "vàng", "xanh lá", "xanh lơ", "xanh dương", "hồng tím", "trắng" };

        static bool IsAci(AcColor c) => c.ColorMethod == Autodesk.AutoCAD.Colors.ColorMethod.ByAci;

        // mã màu dùng làm đuôi tên layer block
        static string ColorKey(AcColor c) => IsAci(c) ? "MAU_" + c.ColorIndex : $"MAU_{c.Red}-{c.Green}-{c.Blue}";

        static string ColorLabel(AcColor c) => IsAci(c)
            ? "Lô hatch màu " + c.ColorIndex + (c.ColorIndex >= 1 && c.ColorIndex <= 7 ? " (" + AciName[c.ColorIndex] + ")" : "")
            : $"Lô hatch màu RGB {c.Red},{c.Green},{c.Blue}";

        // thứ tự dòng bảng: màu ACI theo số màu, sau đó màu RGB
        static int MauOrd(string key)
        {
            int i = key.LastIndexOf("MAU_", StringComparison.OrdinalIgnoreCase);
            string k = i >= 0 ? key.Substring(i + 4) : key;
            if (int.TryParse(k, out var n)) return n;
            var p = k.Split('-');
            if (p.Length == 3 && int.TryParse(p[0], out var r) && int.TryParse(p[1], out var g) && int.TryParse(p[2], out var b))
                return 1000 + (r << 16) + (g << 8) + b;
            return int.MaxValue;
        }

        // layer block cho từng màu hatch: màu layer lấy bảng màu riêng, bỏ các màu trùng màu hatch đang chọn;
        // layer đã có giữ nguyên màu. Mô tả layer = nhãn dòng bảng (để "Thống kê block đã rải" đọc lại)
        static Dictionary<string, (string lay, string label)> MauLays(Transaction tr, Database db, Draw dw, List<Lot> lots, string bpre)
        {
            var res = new Dictionary<string, (string, string)>(StringComparer.OrdinalIgnoreCase);
            var lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
            var used = new HashSet<int>(lots.Select(l => l.Col.ColorValue.ToArgb()));
            var grp = lots.GroupBy(l => l.CKey, StringComparer.OrdinalIgnoreCase).OrderBy(g => MauOrd(g.Key)).ToList();
            foreach (var g in grp)
                if (lt.Has(bpre + g.Key)) used.Add(((LayerTableRecord)tr.GetObject(lt[bpre + g.Key], OpenMode.ForRead)).Color.ColorValue.ToArgb());
            int j = 0;
            foreach (var g in grp)
            {
                var hl = g.Select(l => l.HLay).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                string label = ColorLabel(g.First().Col) + (hl.Count == 1 ? " (" + hl[0] + ")" : "");
                string name = bpre + g.Key;
                if (!lt.Has(name))
                {
                    AcColor bc;
                    do bc = Draw.BlkColor(j++); while (used.Contains(bc.ColorValue.ToArgb()) && j < 500);
                    used.Add(bc.ColorValue.ToArgb());
                    dw.MkLayer(name, bc);
                }
                var ltr = (LayerTableRecord)tr.GetObject(lt[name], OpenMode.ForRead);
                // mô tả layer chỉ để thống kê đọc lại nhãn: lỗi thì bỏ qua, không làm hỏng cả lệnh
                try { if (ltr.Description != label) { if (!ltr.IsWriteEnabled) ltr.UpgradeOpen(); ltr.Description = label; } }
                catch { }
                res[g.Key] = (name, label);
            }
            return res;
        }

        // bảng ĐẾM LÔ theo màu hatch: 1 mục, mỗi màu 1 dòng
        static List<Section> DemMau(List<(string lay, string label, int ord, List<string> names)> rows, string pre) =>
            new List<Section>
            {
                new Section { Title = "THEO MÀU HATCH:", Rows = rows.OrderBy(r => r.ord).Select(r => TklRun.MakeRow(pre, r.lay, r.label, r.names)).ToList() }
            };

        // CHỨC NĂNG 2 theo màu hatch: đếm block lô trên các layer BLK_MAU_..; nhãn dòng = mô tả layer
        static void RunCountMau(Autodesk.AutoCAD.ApplicationServices.Document doc, RdlSettings s, ObjectId[] ids)
        {
            var db = doc.Database;
            var ed = doc.Editor;
            var cfg = TklSettings.Current.Clone();
            string mp = (s.Pre ?? "") + "MAU_";
            using (var tr = db.TransactionManager.StartTransaction())
            {
                var grp = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
                int nOut = 0;
                double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
                foreach (var id in ids)
                {
                    if (!(tr.GetObject(id, OpenMode.ForRead) is BlockReference br)) continue;
                    if (!br.Layer.StartsWith(mp, StringComparison.OrdinalIgnoreCase)) { nOut++; continue; }
                    if (!grp.TryGetValue(br.Layer, out var l)) grp[br.Layer] = l = new List<string>();
                    l.Add(AttText(tr, br, s.Tag));
                    var p = br.Position;
                    minX = Math.Min(minX, p.X); minY = Math.Min(minY, p.Y); maxX = Math.Max(maxX, p.X); maxY = Math.Max(maxY, p.Y);
                }
                if (grp.Count == 0)
                {
                    ed.WriteMessage($"\n[RDL] Không có block nào nằm trên layer {mp}... (block rải theo màu hatch)." +
                                    (nOut > 0 ? $" Đã chọn {nOut} block trên layer khác." : ""));
                    return;
                }
                var lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
                var rows = grp.Select(kv =>
                {
                    string d = lt.Has(kv.Key) ? ((LayerTableRecord)tr.GetObject(lt[kv.Key], OpenMode.ForRead)).Description : "";
                    return (kv.Key, string.IsNullOrWhiteSpace(d) ? "Lô " + kv.Key.Substring((s.Pre ?? "").Length) : d, MauOrd(kv.Key), kv.Value);
                }).ToList();
                var space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
                var dw = new Draw(db, tr, space);
                int tot = grp.Values.Sum(v => v.Count);
                PlaceDem(ed, dw, cfg, DemMau(rows, cfg.Pre), tot, grp.Values.Any(v => v.Any(x => x != "")), null, minX, minY, maxX, maxY);
                tr.Commit();
                ed.WriteMessage($"\n[RDL] Thống kê {tot} lô theo màu hatch ({grp.Count} màu).");
                foreach (var kv in grp.OrderBy(k => MauOrd(k.Key))) ed.WriteMessage($"\n   {kv.Key}: {kv.Value.Count}");
                if (nOut > 0) ed.WriteMessage($"\n[RDL] Bỏ qua {nOut} block không nằm trên layer {mp}...");
            }
        }

        // Vẽ bảng ĐẾM LÔ: gộp (3 nhóm Biệt thự đơn lập / Liền kề / Song lập + Khác) hoặc
        // ct = chi tiết theo loại lô TKL (mỗi nhóm tách LÔ CHUẨN HÓA / LÔ KHÔNG CHUẨN HÓA + 2 dòng tổng)
        static void DemTable(Editor ed, Draw dw, TklSettings cfg, List<LotType> types, List<(int, string)> items,
                             Func<int, string> layerOf, Dictionary<int, int> cnt,
                             double minX, double minY, double maxX, double maxY, bool names, bool ct,
                             IList<string> subs = null, Func<int, string, string> subLay = null)
        {
            List<Section> sec;
            List<(string, string)> sub = null;
            if (ct)
            {
                sec = TklRun.DemLoCt(types, items, cfg.Pre, layerOf, cnt, out var n1, out var n2, subs, subLay);
                sub = new List<(string, string)> { ("TỔNG LÔ CHUẨN HÓA", n1.ToString()), ("TỔNG LÔ KHÔNG CHUẨN HÓA", n2.ToString()) };
                ed.WriteMessage($"\n[RDL] Lô chuẩn hóa: {n1} ; lô không chuẩn hóa: {n2}.");
            }
            else sec = TklRun.DemLo(types, items, cfg.Pre, layerOf, cnt);
            PlaceDem(ed, dw, cfg, sec, items.Count, names, sub, minX, minY, maxX, maxY);
        }

        // Hỏi điểm đặt (Enter = cạnh phải vùng lô) rồi vẽ bảng ĐẾM LÔ
        static void PlaceDem(Editor ed, Draw dw, TklSettings cfg, List<Section> sec, int total, bool names,
                             IList<(string, string)> sub, double minX, double minY, double maxX, double maxY)
        {
            double txh = cfg.Txh > 0 ? cfg.Txh : 2.5;
            string txtLay = dw.MkLayer((string.IsNullOrWhiteSpace(cfg.Lay) ? "LO_DAT" : cfg.Lay) + "_TEXT", Draw.Aci(7));
            dw.VnStyle();
            double x = maxX + Math.Max(6.0 * txh, Math.Max(maxX - minX, maxY - minY) * 0.03), y = maxY;
            var r = ed.GetPoint(new PromptPointOptions("\nChọn điểm đặt bảng ĐẾM LÔ <Enter = tự đặt>: ") { AllowNone = true });
            if (r.Status == PromptStatus.OK) { x = r.Value.X; y = r.Value.Y; }
            dw.DrawCounter(x, y, txh, txtLay, "ĐẾM LÔ", sec, ("TỔNG SỐ LÔ", total.ToString()), names, sub);
        }

        // Chữ của attribute: theo Tag; Tag trống = attribute đầu tiên có chữ
        static string AttText(Transaction tr, BlockReference br, string tag)
        {
            foreach (ObjectId id in br.AttributeCollection)
            {
                if (!(tr.GetObject(id, OpenMode.ForRead) is AttributeReference a)) continue;
                if (!string.IsNullOrEmpty(tag)) { if (string.Equals(a.Tag, tag, StringComparison.OrdinalIgnoreCase)) return a.TextString ?? ""; }
                else if (!string.IsNullOrWhiteSpace(a.TextString)) return a.TextString;
            }
            return "";
        }

        // CHỨC NĂNG 2: thống kê số lô từ các block lô đã rải - loại lô lấy theo layer block (BLK_LK_5x14, BLK_SL_KHAC...)
        static void RunCount(Autodesk.AutoCAD.ApplicationServices.Document doc, RdlSettings s, ObjectId[] ids)
        {
            var db = doc.Database;
            var ed = doc.Editor;
            var cfg = TklSettings.Current.Clone();
            var types = Catalog.BuildTypes(new[] { Catalog.ParseSizes(cfg.Cdl), Catalog.ParseSizes(cfg.Clk), Catalog.ParseSizes(cfg.Csl) });
            string bpre = s.Pre ?? "";
            bool ct = s.Kieu == 1;
            using (var tr = db.TransactionManager.StartTransaction())
            {
                var items = new List<(int, string)>();
                var cnt = new Dictionary<int, int>();
                var outLays = new SortedDictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                var khac = new List<(int i, P2 p)>();      // block trên layer gộp ..._KHAC / "Đếm Lô ... Khác" (rải ở kiểu bảng gộp)
                var dmap = DemMap(types);
                double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
                var subs = new List<string>();             // lô góc vát: đuôi mặt tiền + vát đọc từ layer block (LK_SL11_MT13_V4)
                foreach (var id in ids)
                {
                    if (!(tr.GetObject(id, OpenMode.ForRead) is BlockReference br)) continue;
                    int? pos = null;
                    bool isKhac = false;
                    string sub = null;
                    // thử bỏ đuôi mặt tiền + vát trước, không ra loại lô thì đọc nguyên tên layer
                    string lay0 = br.Layer, lay1 = lay0, sb = SplitSub(ref lay1);
                    foreach (var lay in sb != null ? new[] { lay1, lay0 } : new[] { lay0 })
                    {
                        isKhac = lay.EndsWith("_KHAC", StringComparison.OrdinalIgnoreCase);
                        // layer theo bảng đếm ("Đếm Lô Liền Kề LK 5x14") hoặc tiền tố + mã loại (BLK_LK_5x14)
                        if (dmap.TryGetValue(Norm(lay), out var dm)) { pos = dm.pos; isKhac = dm.khac; }
                        else if (bpre == "" || lay.StartsWith(bpre, StringComparison.OrdinalIgnoreCase)) pos = KeyPos(lay.Substring(bpre.Length), types);
                        if (pos.HasValue) { sub = lay == lay1 && sb != null && types[pos.Value].Kind == "V" ? sb : null; break; }
                    }
                    if (!pos.HasValue) { outLays[lay0] = (outLays.TryGetValue(lay0, out var c0) ? c0 : 0) + 1; continue; }
                    var p = br.Position;
                    if (ct && isKhac) khac.Add((items.Count, new P2(p.X, p.Y)));
                    items.Add((pos.Value, AttText(tr, br, s.Tag)));
                    subs.Add(sub);
                    minX = Math.Min(minX, p.X); minY = Math.Min(minY, p.Y); maxX = Math.Max(maxX, p.X); maxY = Math.Max(maxY, p.Y);
                }
                // bảng chi tiết: block trên layer gộp _KHAC (vát góc + ngoài chuẩn hóa + lỗi chung 1 layer) -> lấy loại lô
                // theo hatch lô TKL nằm dưới block; không có hatch -> tính "ngoài chuẩn hóa"
                int nKhacFix = 0;
                if (khac.Count > 0)
                {
                    var hs = KhacHatches(tr, db, HatchPres(cfg), types, minX, minY, maxX, maxY);
                    foreach (var kb in khac)
                    {
                        var f = hs.Where(x => x.bb.Contains(kb.p, 0) && G.Inside(kb.p, x.pts)).OrderBy(x => x.area).ToList();
                        if (f.Count == 0) continue;
                        items[kb.i] = (f[0].pos, items[kb.i].Item2);
                        subs[kb.i] = SubOf(types, f[0].pos, f[0].pts, cfg);
                        nKhacFix++;
                    }
                }
                foreach (var it in items) cnt[it.Item1] = (cnt.TryGetValue(it.Item1, out var c1) ? c1 : 0) + 1;
                int nOut = outLays.Values.Sum();
                if (items.Count == 0)
                {
                    ed.WriteMessage($"\n[RDL] Không có block nào nằm trên layer block lô (Đếm Lô Liền Kề LK 5x14..., {bpre}LK_..., {bpre}SL_..., {bpre}DL_...)." +
                                    (nOut > 0 ? $" Đã chọn {nOut} block trên layer khác." : ""));
                    return;
                }
                var space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
                var dw = new Draw(db, tr, space);
                var lay2 = new BlkLays(db, tr, dw, types, bpre, ct, HatchPres(cfg)[0], s.Ten == 1);
                DemTable(ed, dw, cfg, types, items, lay2.Of, cnt, minX, minY, maxX, maxY, items.Any(i => i.Item2 != ""), ct, subs, lay2.Of);
                tr.Commit();
                ed.WriteMessage($"\n[RDL] Thống kê {items.Count} lô theo {items.Count} block lô đã chọn.");
                if (khac.Count > 0)
                    ed.WriteMessage($"\n[RDL] {khac.Count} block trên layer gộp \"Khác\": {nKhacFix} lấy loại lô theo hatch lô bên dưới" +
                                    (khac.Count > nKhacFix ? $", {khac.Count - nKhacFix} không có hatch -> tính ngoài chuẩn hóa" : "") + ".");
                foreach (var g in items.Select((it, i) => lay2.NameOf(it.Item1, subs[i])).GroupBy(x => x, StringComparer.OrdinalIgnoreCase).OrderBy(g => g.Key))
                    ed.WriteMessage($"\n   {g.Key}: {g.Count()}");
                if (lay2.Fixed > 0) ed.WriteMessage($"\n[RDL] Đổi màu {lay2.Fixed} layer block cũ đang trùng màu hatch lô sang màu riêng.");
                if (nOut > 0)
                {
                    ed.WriteMessage($"\n[RDL] Bỏ qua {nOut} block không nằm trên layer block lô:");
                    foreach (var kv in outLays) ed.WriteMessage($"\n   {kv.Key}: {kv.Value}");
                }
            }
        }

        // Hatch lô TKL (layer tiền tố hatch + loại lô trong danh mục) ở không gian hiện hành, trong vùng các block
        static List<(List<P2> pts, Box bb, double area, int pos)> KhacHatches(Transaction tr, Database db, string[] hpres,
                                                                               List<LotType> types, double x0, double y0, double x1, double y1)
        {
            var res = new List<(List<P2>, Box, double, int)>();
            var space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForRead);
            foreach (ObjectId id in space)
            {
                try
                {
                    if (!id.ObjectClass.IsDerivedFrom(RXObject.GetClass(typeof(Hatch)))) continue;
                    var h = (Hatch)tr.GetObject(id, OpenMode.ForRead);
                    HatchKey(h.Layer, hpres, types, out var pos);
                    if (!pos.HasValue) continue;
                    var ex = h.GeometricExtents;
                    if (ex.MaxPoint.X < x0 || ex.MinPoint.X > x1 || ex.MaxPoint.Y < y0 || ex.MinPoint.Y > y1) continue;
                    var pts = OuterPts(h);
                    if (pts == null) continue;
                    res.Add((pts, Box.Of(pts), Math.Abs(Area(pts)), pos.Value));
                }
                catch { }
            }
            return res;
        }

        // Biên ngoài hatch = vòng có diện tích lớn nhất
        internal static List<P2> OuterPts(Hatch h)
        {
            List<P2> best = null;
            double bestA = 0;
            try
            {
                for (int i = 0; i < h.NumberOfLoops; i++)
                {
                    var loop = h.GetLoopAt(i);
                    var res = new List<P2>();
                    if (loop.IsPolyline)
                        foreach (BulgeVertex v in loop.Polyline) res.Add(new P2(v.Vertex.X, v.Vertex.Y));
                    else
                        foreach (Autodesk.AutoCAD.Geometry.Curve2d c in loop.Curves)
                        {
                            // cung / spline: lấy thêm điểm giữa để đa giác bám sát
                            res.Add(new P2(c.StartPoint.X, c.StartPoint.Y));
                            if (!(c is Autodesk.AutoCAD.Geometry.LineSegment2d))
                            {
                                var iv = c.GetInterval();
                                for (int k = 1; k < 8; k++)
                                {
                                    var q = c.EvaluatePoint(iv.LowerBound + (iv.UpperBound - iv.LowerBound) * k / 8.0);
                                    res.Add(new P2(q.X, q.Y));
                                }
                            }
                        }
                    if (res.Count < 3) continue;
                    double a = Math.Abs(Area(res));
                    if (a > bestA) { bestA = a; best = res; }
                }
            }
            catch { }
            return best;
        }

        static double Area(List<P2> p)
        {
            double s = 0;
            for (int i = 0; i < p.Count; i++)
            {
                var a = p[i]; var b = p[(i + 1) % p.Count];
                s += a.X * b.Y - b.X * a.Y;
            }
            return s / 2;
        }

        // Điểm chắc chắn trong lô (khi trọng tâm rơi ra ngoài): giữa đoạn cắt ngang dài nhất qua giữa lô
        internal static P2 Interior(List<P2> pts)
        {
            double y0 = pts.Min(p => p.Y), y1 = pts.Max(p => p.Y);
            P2 best = pts[0];
            double bestW = -1;
            for (int k = 0; k < 10; k++)
            {
                double y = y0 + (y1 - y0) * (k + 0.5) / 10.0;
                var xs = new List<double>();
                for (int i = 0; i < pts.Count; i++)
                {
                    var a = pts[i]; var b = pts[(i + 1) % pts.Count];
                    if ((a.Y > y) != (b.Y > y)) xs.Add(a.X + (b.X - a.X) * (y - a.Y) / (b.Y - a.Y));
                }
                xs.Sort();
                for (int i = 0; i + 1 < xs.Count; i += 2)
                    if (xs[i + 1] - xs[i] > bestW) { bestW = xs[i + 1] - xs[i]; best = new P2((xs[i] + xs[i + 1]) / 2, y); }
            }
            return best;
        }
    }

    internal sealed class RdlForm : Form
    {
        readonly RdlSettings s;
        readonly ComboBox cbBlk;
        readonly TextBox tSc, tPre, tTag, tSttPre, tSttStart;
        readonly CheckBox cSkip, cDem, cStt;
        readonly ComboBox cbMode;     // 0 rải block vào nét bo lô, 1 rải block theo hatch lô, 2 thống kê block đã rải
        readonly RadioButton rLoai, rMau, rGop, rCt, rTenDem, rTenPre;
        readonly List<string> blkNames = TklForm.BlockNames();   // block có trong bản vẽ

        static Label L(string text) => new Label { Text = text, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 6, 3, 3), UseMnemonic = false };

        static TextBox T(string v, int w) => new TextBox { Text = v ?? "", Width = w };

        // 1 dòng lưới: first ở cột nhãn, các ô còn lại xếp ngang ở cột 2; first = null -> cả dòng xếp ngang
        static void Line(TableLayoutPanel g, Control first, params Control[] rest)
        {
            var f = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = Padding.Empty };
            foreach (var c in rest) f.Controls.Add(c);
            if (first != null) g.Controls.Add(first);
            g.Controls.Add(f);
            if (first == null) g.SetColumnSpan(f, 2);
        }

        public RdlForm(RdlSettings settings)
        {
            s = settings;
            FormKit.Setup(this, "RDL - Rải block vào tâm lô theo loại lô");
            var root = new TableLayoutPanel { ColumnCount = 1, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink };
            var tip = new ToolTip { AutoPopDelay = 30000 };

            // ---- chế độ (như TKL) ----
            var g0 = FormKit.Grid();
            cbMode = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 560 };
            cbMode.Items.AddRange(new object[]
            {
                "1. ĐÃ CÓ NÉT BO LÔ: quét nét bo lô (polyline kín) -> phân loại như TKL -> rải block -> đếm",
                "2. ĐÃ CÓ HATCH: quét hatch lô -> phân loại theo hatch -> rải block -> đếm",
                "3. ĐÃ CÓ BLOCK: quét block lô đã rải -> thống kê (bảng ĐẾM LÔ)"
            });
            cbMode.SelectedIndex = s.Mode == 1 ? 2 : s.Src == 2 ? 1 : 0;
            tip.SetToolTip(cbMode, "1. Lô đã bo (polyline kín): phân loại như TKL chế độ 2 rồi rải block, không hatch.\n" +
                                   "2. Lô đã hatch: loại lô theo layer hatch của TKL (HATCH_SL_9x18) hoặc theo màu hatch.\n" +
                                   "3. Quét các block lô đã rải -> bảng ĐẾM LÔ theo layer block (Đếm Lô Liền Kề LK 5x14..., LK_SL11_MT13_V4...).\n" +
                                   "Lô góc vát (Bảng chi tiết): layer block thêm mặt tiền + vát, vd LK_SL11_MT13_V4, LK_LK22_MT10.5_V6.");
            Line(g0, null, cbMode);
            // phân loại lô (2 nút chọn riêng 1 nhóm) - chỉ chế độ hatch / thống kê
            rLoai = new RadioButton { Text = "Loại lô TKL", AutoSize = true, Checked = s.Theo != 1 };
            rMau = new RadioButton { Text = "Màu hatch", AutoSize = true, Checked = s.Theo == 1 };
            tip.SetToolTip(rLoai, "Loại lô đọc từ layer hatch của TKL (HATCH_SL_9x18 -> block layer BLK_SL_9x18).");
            tip.SetToolTip(rMau, "Mỗi màu hatch = 1 loại lô: block layer BLK_MAU_30, BLK_MAU_255-128-0..., bảng ĐẾM LÔ mỗi màu 1 dòng.\n" +
                                 "Hatch bất kỳ (không cần layer của TKL), màu lấy theo màu hatch đang hiện (ByLayer = màu layer).\n" +
                                 "Màu layer block lấy bảng màu riêng, không trùng màu hatch.");
            Line(g0, L("Hatch phân loại theo:"), rLoai, rMau);
            root.Controls.Add(FormKit.Group("Chế độ", g0));

            // ---- block + layer + màu ----
            var g1 = FormKit.Grid();
            cbBlk = new ComboBox { DropDownStyle = ComboBoxStyle.DropDown, Width = 170, Text = s.BlkName ?? "" };
            cbBlk.Items.AddRange(blkNames.ToArray());
            var bPick = new Button { Text = "Chọn <", AutoSize = true };
            bPick.Click += (o, e) => { Save(); DialogResult = DialogResult.Retry; };
            tip.SetToolTip(bPick, "Pick 1 block trên bản vẽ để lấy tên");
            Line(g1, L("Block:"), cbBlk, bPick);
            tSc = T(s.Sc.ToString(System.Globalization.CultureInfo.InvariantCulture), 50);
            tTag = T(s.Tag, 80);
            tip.SetToolTip(tTag, "Attribute có tag này được ghi tên lô (chữ to nhất nằm trong lô: L1, L2...). Để trống = giữ mặc định");
            Line(g1, L("Tỉ lệ:"), tSc, L("Tag tên lô:"), tTag);
            cStt = new CheckBox { Text = "Đánh số lô", Checked = s.Stt, AutoSize = true, Anchor = AnchorStyles.Left };
            tSttPre = T(s.SttPre, 45);
            tSttStart = T(s.SttStart.ToString(), 45);
            tip.SetToolTip(cStt, "Ghi số thứ tự lô vào Tag (Tag trống = attribute đầu tiên của block).\n" +
                                 "Thứ tự đi dọc từng dãy lô (dãy ngang: trái -> phải, dãy đứng: trên -> dưới), không phụ thuộc trục X.");
            Line(g1, cStt, L("Tiền tố:"), tSttPre, L("Từ số:"), tSttStart);
            cSkip = FormKit.Check(g1, "Bỏ qua lô đã có block này", s.Skip);
            tip.SetToolTip(cSkip, "Lô đã có block này (rải lần trước): không rải chồng, chỉ chuyển block có sẵn sang layer theo loại lô / màu hatch hiện tại.\n" +
                                  "Bỏ tick = rải thêm block mới vào cả lô đã có.");
            // tên layer block: theo bảng đếm (như rải block tay) hoặc tiền tố + mã loại
            rTenDem = new RadioButton { Text = "Đếm Lô Liền Kề LK 5x14", AutoSize = true, Checked = s.Ten == 1 };
            rTenPre = new RadioButton { Text = "Tiền tố:", AutoSize = true, Checked = s.Ten != 1 };
            tip.SetToolTip(rTenDem, "Mỗi dòng bảng ĐẾM LÔ = 1 layer block: Đếm Lô Liền Kề LK 5x14, Đếm Lô Song Lập SL 9x20,\n" +
                                    "Đếm Lô Đơn Lập ĐL 12x20, Đếm Lô Đơn Lập Chuẩn Hóa Đầu Mỏm, Đếm Lô Liền Kề Khác...\n" +
                                    "Layer đã có trong bản vẽ: dùng luôn, giữ màu đang đặt. Chưa có: tự tạo, màu không trùng hatch.\n" +
                                    "Loại lô đọc từ layer hatch của TKL (HATCH_SL_9x20 -> Đếm Lô Song Lập SL 9x20).");
            tPre = T(s.Pre, 50);
            tip.SetToolTip(tPre, "Tiền tố layer block + mã loại: BLK_LK_5x14, BLK_SL_9x18, BLK_LK_KHAC...\n" +
                                 "Bảng chi tiết: BLK_LK_NGOAI, BLK_SL_LOI..., lô góc vát thêm mặt tiền + vát: BLK_SL11_MT13_V4\n" +
                                 "Phân loại theo màu hatch luôn dùng tiền tố: BLK_MAU_30, BLK_MAU_255-128-0...");
            Line(g1, L("Layer block:"), rTenDem, rTenPre, tPre);
            root.Controls.Add(FormKit.Group("Block", g1));

            // ---- bảng ĐẾM LÔ ----
            var g3 = FormKit.Grid();
            cDem = FormKit.Check(g3, "Vẽ bảng ĐẾM LÔ (Biệt thự đơn lập / Liền kề / Song lập)", s.Dem);
            rGop = new RadioButton { Text = "Bảng gộp", AutoSize = true, Checked = s.Kieu != 1 };
            rCt = new RadioButton { Text = "Chi tiết theo TKL (chuẩn hóa / không chuẩn hóa)", AutoSize = true, Checked = s.Kieu == 1 };
            tip.SetToolTip(rGop, "Mỗi nhóm (ĐL / LK / SL): các mẫu điển hình + 1 dòng \"Khác\" (vát góc, ngoài chuẩn hóa, lỗi, xẻ khe).");
            tip.SetToolTip(rCt, "Mỗi nhóm (ĐL / LK / SL) chia 2 mục, mỗi loại lô TKL 1 dòng:\n" +
                                "- LÔ CHUẨN HÓA: mẫu điển hình, đầu mỏm, lô góc vát Bảng 1 (LK06, SL05, DL03...), xẻ khe\n" +
                                "- LÔ KHÔNG CHUẨN HÓA: ngoài chuẩn hóa, ĐL / SL lỗi\n" +
                                "Cuối bảng: TỔNG LÔ CHUẨN HÓA, TỔNG LÔ KHÔNG CHUẨN HÓA, TỔNG SỐ LÔ.\n" +
                                "Thống kê block cũ nằm trên layer ..._KHAC: lấy loại lô theo hatch lô TKL bên dưới block.");
            Line(g3, null, rGop, rCt);
            root.Controls.Add(FormKit.Group("Bảng ĐẾM LÔ", g3));

            var hint = new Label { AutoSize = true, ForeColor = Theme.Accent, Margin = new Padding(3, 4, 3, 4) };
            // thống kê block đã rải: không dùng các ô rải block; bảng luôn vẽ
            void Upd()
            {
                int m = cbMode.SelectedIndex;
                bool rai = m != 2, theo = m >= 1, mau = theo && rMau.Checked;
                rLoai.Enabled = rMau.Enabled = theo;
                hint.Text = m == 0 ? "OK -> quét chọn các nét bo lô (polyline kín)."
                          : m == 1 ? (mau ? "OK -> quét chọn các HATCH lô (mỗi màu hatch = 1 loại)." : "OK -> quét chọn các HATCH lô của TKL.")
                          : "OK -> quét chọn các BLOCK lô đã rải." + (mau ? " (layer BLK_MAU_..)" : "");
                foreach (Control c in new Control[] { cbBlk, bPick, tSc, cStt, cSkip, cDem }) c.Enabled = rai;
                tSttPre.Enabled = tSttStart.Enabled = rai && cStt.Checked;
                rGop.Enabled = rCt.Enabled = !mau && (!rai || cDem.Checked);
                rTenDem.Enabled = rTenPre.Enabled = !mau;
                tPre.Enabled = mau || rTenPre.Checked;
            }
            Upd();
            cbMode.SelectedIndexChanged += (o, e) => Upd();
            rMau.CheckedChanged += (o, e) => Upd();
            rTenPre.CheckedChanged += (o, e) => Upd();
            cStt.CheckedChanged += (o, e) => Upd();
            cDem.CheckedChanged += (o, e) => Upd();
            root.Controls.Add(hint);
            // OK: block phải có trong bản vẽ (rải block) - sai tên thì giữ hộp thoại, không bắt quét lô rồi mới báo
            root.Controls.Add(FormKit.OkCancel(this, () => { Save(); if (!CheckBlk()) DialogResult = DialogResult.None; }));
            Controls.Add(root);
            Theme.Apply(this);
        }

        // Tên block không có trong bản vẽ: báo ngay; có đúng 1 block tên gần giống ("dem lo" -> "DEM LO 1") thì chọn sẵn
        bool CheckBlk()
        {
            if (cbMode.SelectedIndex == 2) return true;
            string nm = cbBlk.Text.Trim();
            var hit = blkNames.FirstOrDefault(x => string.Equals(x, nm, StringComparison.OrdinalIgnoreCase));
            if (hit != null) { s.BlkName = hit; return true; }
            var near = nm == "" ? new List<string>()
                     : blkNames.Where(x => x.IndexOf(nm, StringComparison.OrdinalIgnoreCase) >= 0 || nm.IndexOf(x, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
            string msg = nm == "" ? "Chưa chọn block để rải vào tâm lô." : $"Bản vẽ này không có block \"{nm}\".";
            if (near.Count == 1)
            {
                cbBlk.Text = s.BlkName = near[0];
                msg += $"\n\nĐã chọn block gần đúng: \"{near[0]}\". Bấm OK lần nữa nếu đúng.";
            }
            else msg += "\n\nChọn block trong danh sách hoặc bấm \"Chọn <\" để pick block trên bản vẽ.";
            MessageBox.Show(this, msg, "RDL", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            cbBlk.Focus();
            return false;
        }

        void Save()
        {
            s.Mode = cbMode.SelectedIndex == 2 ? 1 : 0;
            if (cbMode.SelectedIndex < 2) s.Src = cbMode.SelectedIndex + 1;
            s.Kieu = rCt.Checked ? 1 : 0;
            s.BlkName = cbBlk.Text.Trim();
            double sc = FormKit.Num(tSc, s.Sc);
            if (sc > 0) s.Sc = sc;
            s.Tag = tTag.Text.Trim();
            s.Skip = cSkip.Checked;
            s.Dem = cDem.Checked;
            s.Stt = cStt.Checked;
            s.SttPre = tSttPre.Text.Trim();
            if (int.TryParse(tSttStart.Text.Trim(), out var st)) s.SttStart = st;
            s.Pre = tPre.Text.Trim();
            s.Theo = rMau.Checked ? 1 : 0;
            s.Ten = rTenDem.Checked ? 1 : 0;
        }
    }
}
