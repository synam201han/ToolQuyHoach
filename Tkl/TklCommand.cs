using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Runtime;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Application;

[assembly: CommandClass(typeof(ToolQuyHoach.Tkl.TklCommands))]

namespace ToolQuyHoach.Tkl
{
    public class TklCommands
    {
        static bool ShowSettings()
        {
            using (var f = new TklForm(TklSettings.Current))
                return AcApp.ShowModalDialog(f) == System.Windows.Forms.DialogResult.OK;
        }

        // TKLS: chỉ mở bảng cài đặt
        [CommandMethod("TKLS")]
        public void Tkls()
        {
            if (ShowSettings()) AcApp.DocumentManager.MdiActiveDocument.Editor.WriteMessage("\nĐã lưu cài đặt TKL.");
        }

        // TKL: hộp thoại -> quét chọn -> tự bo lô + bộ đếm lô
        [CommandMethod("TKL")]
        public void Tkl()
        {
            var doc = AcApp.DocumentManager.MdiActiveDocument;
            if (!ShowSettings()) { doc.Editor.WriteMessage("\nĐã hủy."); return; }
            try { new TklRun(doc, TklSettings.Current.Clone()).Run(); }
            catch (System.Exception ex) { doc.Editor.WriteMessage("\nLỗi: " + ex.Message); }
        }
    }

    internal sealed class TklRun
    {
        readonly Document doc;
        readonly Database db;
        readonly Editor ed;
        readonly TklSettings s;

        // tham số đã chuẩn hóa
        string lay, txtLay, hpre, pre;
        double fac, txh, hsc, gap;
        int mode;
        Draw dw;
        List<LotType> types;

        // kết quả hiện hộp thoại (sau khi commit)
        string l1, l2;
        List<Section> secOut;
        bool showStats;

        public TklRun(Document doc, TklSettings s)
        {
            this.doc = doc;
            db = doc.Database;
            ed = doc.Editor;
            this.s = s;
        }

        void Msg(string m) { if (!Quiet) ed.WriteMessage("\n" + m); }
        public bool Quiet;      // CLQ dùng phân loại lô: không in thông báo

        // RDL dùng lại phần phân loại: Ids = lô có sẵn (polyline kín), ClassifyOnly -> chỉ trả Out, không vẽ
        public ObjectId[] Ids;
        public bool ClassifyOnly;
        public List<(ObjectId id, P2 lp, int pos, List<P2> pts, double[] kd)> Out;   // kd (m): R rộng dài, V a b vát
        public List<LotType> Types => types;

        public void Run()
        {
            mode = Math.Max(0, Math.Min(2, s.Mode));
            lay = string.IsNullOrWhiteSpace(s.Lay) ? "LO_DAT" : s.Lay;
            txtLay = lay + "_TEXT";
            fac = new[] { 1.0, 0.001, 0.01 }[Math.Max(0, Math.Min(2, s.Unt))];   // đổi đơn vị vẽ -> mét
            txh = s.Txh > 0 ? s.Txh : 2.5;
            hsc = s.Hsc > 0 ? s.Hsc : 1.0;
            hpre = s.Hpre ?? "";
            pre = s.Pre ?? "";
            if (mode == 2 && hpre == "") hpre = "HATCH_";

            var ids = Ids ?? Select();
            if (ids == null) { if (!selWhy) Msg("Chưa chọn đối tượng nào."); return; }

            using (var tr = db.TransactionManager.StartTransaction())
            {
                var space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
                dw = new Draw(db, tr, space);
                dw.VnStyle();
                types = Catalog.BuildTypes(new[]
                {
                    Catalog.ParseSizes(s.Cdl), Catalog.ParseSizes(s.Clk), Catalog.ParseSizes(s.Csl)
                });
                var ents = ids.Select(id => (Entity)tr.GetObject(id, OpenMode.ForRead)).ToList();
                Box? bbN = null;
                foreach (var e in ents)
                {
                    var b = CadGeom.Extents(e);
                    if (b.HasValue) bbN = bbN.HasValue ? bbN.Value.Union(b.Value) : b.Value;
                }
                if (!bbN.HasValue) { Msg("Không đọc được kích thước vùng chọn."); return; }
                var bb = bbN.Value;
                double diag = G.Dist(new P2(bb.MinX, bb.MinY), new P2(bb.MaxX, bb.MaxY));
                double tol = Math.Max(1e-8, diag * 1e-5);
                // tự động: 3% vùng chọn, tối đa 2m
                gap = s.Gap > 0 ? s.Gap : Math.Min(diag * 0.03, 2.0 / fac);

                bool ok = mode == 2 ? Mode3(ents, tr, bb, diag) : MakeAndCount(ents, tr, bb, diag, tol);
                if (!ok) return;
                tr.Commit();
            }
            if (s.Xls && (s.Tkn || s.Tkl)) ToExcel();
            if (showStats)
                using (var f = new TklResultForm(l1, l2, secOut))
                    AcApp.ShowModalDialog(f);
        }

        // số liệu xuất Excel
        List<string> xCols;
        List<Dictionary<int, string>> xRows;
        List<Section> xSec;
        (int n, double area) xTot;

        // Xuất Excel như XTB: chọn sheet đang mở (ghi đè) / thêm sheet / file mới.
        // Trên: danh sách từng lô ; dưới: bộ đếm lô theo nhóm + tổng
        void ToExcel()
        {
            if (xCols == null || xRows == null) return;
            try
            {
                dynamic sht = ToolQuyHoach.Commands.ExcelCommands.PickTargetSheet(ed);
                if (sht == null) return;
                ToolQuyHoach.Commands.XtbTable.Write(sht, xCols, xRows, true);
                int r = xRows.Count + 3;
                var sum = new List<object[]>();
                if (xSec != null && xSec.Count > 0)
                {
                    sum.Add(new object[] { "BỘ ĐẾM LÔ", null, null, null });
                    sum.Add(new object[] { "Nhóm", "Loại lô", "Số lô", "Tên các lô" });
                    foreach (var sc in xSec)
                        foreach (var row in sc.Rows)
                            sum.Add(new object[] { sc.Title.TrimEnd(':'), row.Label, (double)row.Count, row.NamesAll ?? "" });
                }
                sum.Add(new object[] { "TỔNG SỐ LÔ", null, (double)xTot.n, null });
                sum.Add(new object[] { "TỔNG DIỆN TÍCH (m2)", null, Math.Round(xTot.area, 2), null });
                var arr = new object[sum.Count, 4];
                for (int i = 0; i < sum.Count; i++) for (int c = 0; c < 4; c++) arr[i, c] = sum[i][c];
                dynamic rng = sht.Range[sht.Cells[r, 1], sht.Cells[r + sum.Count - 1, 4]];
                rng.Cells.Columns[4].NumberFormat = "@";
                rng.Value2 = arr;
                sht.Cells[r, 1].Font.Bold = true;
                sht.Range[sht.Cells[1, 1], sht.Cells[1, xCols.Count]].Font.Bold = true;
                if (xSec != null && xSec.Count > 0) sht.Range[sht.Cells[r + 1, 1], sht.Cells[r + 1, 4]].Font.Bold = true;
                sht.Range[sht.Cells[r + sum.Count - 2, 1], sht.Cells[r + sum.Count - 1, 4]].Font.Bold = true;
                sht.Columns.AutoFit();
                sht.Activate();
                Msg($"[TKL] Đã xuất Excel: {xRows.Count} lô + bộ đếm lô.");
            }
            catch (System.Exception ex) { AcApp.ShowAlertDialog("Lỗi khi ghi Excel: " + ex.Message); }
        }

        // Quét chọn KHÔNG lọc rồi tự lọc: vùng quét không có nét dùng được -> báo LÝ DO (layer nét bo của TKL, block / xref, hatch...)
        // thay vì "0 found" không rõ vì sao
        bool selWhy;
        ObjectId[] Select()
        {
            string[] types0;
            string prompt;
            if (mode == 0)
            {
                // không lấy đường tròn / elip (ký hiệu cây...), lô đã bo (layer nét bo), bảng thống kê cũ
                prompt = "\nQuét chọn NÉT BAO và NÉT CHIA LÔ: ";
                types0 = new[] { "LINE", "LWPOLYLINE", "POLYLINE", "ARC", "SPLINE" };
            }
            else if (mode == 1)
            {
                prompt = "\nQuét chọn các LÔ ĐÃ CÓ (polyline kín): ";
                types0 = new[] { "LWPOLYLINE", "POLYLINE" };
            }
            else
            {
                prompt = "\nQuét chọn các HATCH LÔ (layer " + hpre + "...): ";
                types0 = new[] { "HATCH" };
            }
            var res = ed.GetSelection(new PromptSelectionOptions { MessageForAdding = prompt });
            if (res.Status != PromptStatus.OK) return null;
            var all = res.Value.GetObjectIds();
            var keep = new List<ObjectId>();
            int nLay = 0, nBlk = 0, nHat = 0, nPl = 0, nOther = 0;
            using (var tr = db.TransactionManager.StartOpenCloseTransaction())
                foreach (var id in all)
                {
                    string dxf = id.ObjectClass.DxfName;
                    if (!types0.Contains(dxf))
                    {
                        if (dxf == "INSERT") nBlk++;
                        else if (dxf == "HATCH") nHat++;
                        else if (dxf == "LWPOLYLINE" || dxf == "POLYLINE") nPl++;
                        else nOther++;
                        continue;
                    }
                    string ly = ((Entity)tr.GetObject(id, OpenMode.ForRead)).Layer;
                    bool ok = mode == 0 ? !ly.Equals(lay, StringComparison.OrdinalIgnoreCase) && !ly.Equals(txtLay, StringComparison.OrdinalIgnoreCase)
                            : mode == 1 ? !ly.Equals(txtLay, StringComparison.OrdinalIgnoreCase)
                            : ly.StartsWith(hpre, StringComparison.OrdinalIgnoreCase);
                    if (ok) keep.Add(id); else nLay++;
                }
            var why = new List<string>();
            if (nLay > 0)
                why.Add(mode == 0 ? $"{nLay} nét trên layer {lay} (layer nét bo của TKL - lô ĐÃ BO: chọn chế độ \"Đã có nét bo\", rải block thì dùng RDL)"
                      : mode == 1 ? $"{nLay} polyline trên layer chữ {txtLay}"
                      : $"{nLay} hatch không nằm trên layer {hpre}...");
            if (nBlk > 0) why.Add($"{nBlk} block / xref (nét nằm trong block: explode hoặc bind xref trước)");
            if (nHat > 0) why.Add($"{nHat} hatch" + (mode == 0 ? " (rải block vào lô đã hatch: dùng RDL)" : ""));
            if (nPl > 0) why.Add($"{nPl} polyline");
            if (nOther > 0) why.Add($"{nOther} đối tượng loại khác (chữ, dim, đường tròn...)");
            if (keep.Count == 0)
            {
                selWhy = true;
                ed.WriteMessage($"\n[TKL] Vùng quét có {all.Length} đối tượng nhưng không có " +
                                (mode == 0 ? "nét bao / nét chia lô" : mode == 1 ? "polyline lô" : "hatch lô") + " nào dùng được:\n  - " +
                                string.Join("\n  - ", why));
                return null;
            }
            if (nLay > 0 && mode == 0) Msg($"[TKL] Bỏ {nLay} nét trên layer {lay} (nét bo lô của TKL).");
            return keep.ToArray();
        }

        // Điểm đặt bảng: người dùng chọn, Enter/Esc = tự đặt bên phải khu
        (double x, double y) TablePoint(Box bb, double diag)
        {
            double x = bb.MaxX + Math.Max(6.0 * txh, diag * 0.03), y = bb.MaxY;
            if (s.Tkv && s.Tkp && (s.Tkn || s.Tkl))
            {
                var r = ed.GetPoint(new PromptPointOptions("\nChọn điểm đặt BẢNG THỐNG KÊ <Enter = tự đặt>: ") { AllowNone = true });
                if (r.Status == PromptStatus.OK) { x = r.Value.X; y = r.Value.Y; }
            }
            return (x, y);
        }

        static string JoinNames(List<string> lst, int maxc)
        {
            var s = string.Join(", ", lst);
            return s.Length > maxc ? s.Substring(0, maxc) + " ..." : s;
        }

        SecRow MakeRow(string layer, string label, List<string> names) => MakeRow(pre, layer, label, names);

        internal static SecRow MakeRow(string pre, string layer, string label, List<string> names)
        {
            int k = (pre ?? "").Length;
            var nms = G.StableSort(names.Where(x => x != null).ToList(),
                                   (a, b) => G.Atoi(a.Substring(Math.Min(k, a.Length))).CompareTo(G.Atoi(b.Substring(Math.Min(k, b.Length)))));
            return new SecRow { Layer = layer, Label = label, Count = names.Count, Names60 = JoinNames(nms, 60), Names200 = JoinNames(nms, 200), NamesAll = string.Join(", ", nms) };
        }

        // Bộ đếm theo 4 mục; mẫu điển hình luôn hiện (kể cả 0 lô), biến thể / ngoài chuẩn hóa chỉ hiện khi có lô
        // số hatch vừa tạo theo loại lô (vị trí trong types); null = lần chạy này không tạo
        Dictionary<int, int> hatCnt;

        void Counts(SecRow row, IEnumerable<int> pos)
        {
            if (hatCnt != null) row.NHat = pos.Sum(p => hatCnt.TryGetValue(p, out var n) ? n : 0);
        }

        // Bộ đếm TKL theo chuẩn hóa lô: 4 mục, mỗi loại lô 1 dòng = 1 layer hatch (ký hiệu = màu hatch).
        // Mẫu điển hình luôn hiện (kể cả 0 lô), biến thể / ngoài chuẩn hóa chỉ hiện khi có lô
        List<Section> BuildSec(List<(int pos, string name)> items)
        {
            var sec = new List<Section>();
            for (int g = 0; g < 4; g++)
            {
                var rows = new List<SecRow>();
                // mẫu điển hình + chuẩn hóa đầu mỏm trước (luôn hiện), sau đó biến thể / ngoài chuẩn hóa / lỗi
                foreach (int k in Enumerable.Range(0, types.Count).OrderBy(k => types[k].Kind == "R" ? 0 : types[k].Kind == "M" ? 1 : 2))
                {
                    var tp = types[k];
                    if (tp.Group != g) continue;
                    var nms = items.Where(x => x.pos == k).Select(x => x.name).ToList();
                    if (tp.Kind != "R" && tp.Kind != "M" && nms.Count == 0) continue;
                    var row = MakeRow(dw.MkLayer(hpre + tp.Key, Draw.TypeColor(tp, k)), tp.Label, nms);
                    Counts(row, new[] { k });
                    row.Rgb = Draw.TypeColor(tp, k).ColorValue;
                    rows.Add(row);
                }
                if (rows.Count > 0) sec.Add(new Section { Title = Catalog.Sect[g], Rows = rows });
            }
            return sec;
        }

        // Bảng ĐẾM LÔ (dùng cho RDL): chỉ 3 nhóm Biệt thự đơn lập, Liền kề, Song lập. Mỗi nhóm = các mẫu điển hình
        // (luôn hiện, kể cả 0 lô) + 1 dòng "Khác" gộp mọi loại còn lại (biến thể vát góc, ngoài chuẩn hóa, ĐL lỗi; xẻ khe vào Liền kề).
        // layerOf(pos) = layer làm ô ký hiệu; cnt = số đối tượng theo loại (cột "theo hatch"/"theo block"), null = không có
        internal static List<Section> DemLo(List<LotType> types, List<(int pos, string name)> items, string pre,
                                            Func<int, string> layerOf, Dictionary<int, int> cnt)
        {
            void Counts(SecRow row, IEnumerable<int> pos)
            {
                if (cnt != null) row.NHat = pos.Sum(p => cnt.TryGetValue(p, out var n) ? n : 0);
            }
            SecRow MakeRow(string layer, string label, List<string> names) => TklRun.MakeRow(pre, layer, label, names);
            var sec = new List<Section>();
            var grp = new[] { (g: 3, title: "NHÓM BIỆT THỰ ĐƠN LẬP:", lbl: "Đếm Lô Biệt Thự Đơn Lập ", other: "Đếm Lô Biệt Thự Khác"),
                              (g: 0, title: "NHÓM LIỀN KỀ:", lbl: "Đếm Lô Liền Kề ", other: "Đếm Lô Liền Kề Khác"),
                              (g: 2, title: "NHÓM SONG LẬP:", lbl: "Đếm Lô Song Lập ", other: "Đếm Lô Song Lập Khác") };
            foreach (var gr in grp)
            {
                var rows = new List<SecRow>();
                var other = new List<string>();
                var otherPos = new List<int>();
                int ngPos = -1;
                for (int k = 0; k < types.Count; k++)
                {
                    var tp = types[k];
                    int g = tp.Group == 1 ? 0 : tp.Group;           // xẻ khe tính vào Liền kề
                    if (g != gr.g) continue;
                    var nms = items.Where(x => x.pos == k).Select(x => x.name).ToList();
                    if (tp.Kind == "R" || tp.Kind == "M")
                    {
                        var row = MakeRow(layerOf(k), gr.lbl + (tp.Kind == "M" ? "Chuẩn Hóa Đầu Mỏm" : tp.Code.Replace("DL ", "ĐL ")), nms);
                        Counts(row, new[] { k });
                        row.Rgb = Draw.TypeColor(tp, k).ColorValue;
                        rows.Add(row);
                    }
                    else
                    {
                        other.AddRange(nms);
                        otherPos.Add(k);
                        if (tp.Kind == "NG" && !Catalog.IsLoi(tp.Key) && ngPos < 0) ngPos = k;
                    }
                }
                if (ngPos < 0) ngPos = types.FindIndex(t => (t.Group == 1 ? 0 : t.Group) == gr.g && t.Kind != "R");
                string ngLay = ngPos >= 0 ? layerOf(ngPos) : "0";
                var orow = MakeRow(ngLay, gr.other, other);
                Counts(orow, otherPos);
                if (ngPos >= 0) orow.Rgb = Draw.TypeColor(types[ngPos], ngPos).ColorValue;
                rows.Add(orow);
                sec.Add(new Section { Title = gr.title, Rows = rows });
            }
            return sec;
        }

        // Bảng ĐẾM LÔ CHI TIẾT theo loại lô TKL: mỗi nhóm (ĐL / LK / SL) tách 2 mục LÔ CHUẨN HÓA (mẫu điển hình, đầu mỏm,
        // biến thể vát góc PL2, xẻ khe) và LÔ KHÔNG CHUẨN HÓA (ngoài chuẩn hóa, ĐL / SL lỗi); mỗi loại lô 1 dòng = 1 layer block.
        // Mẫu điển hình, đầu mỏm, ngoài chuẩn hóa luôn hiện (kể cả 0 lô); vát góc, xẻ khe, lỗi chỉ hiện khi có lô
        // subs (song song items, có thể null): đuôi mặt tiền + vát của lô góc vát ("MT13_V4") -> loại vát góc tách 1 dòng / 1 layer
        // theo từng mặt tiền + vát (subLay(k, sub) = layer block dòng đó)
        internal static List<Section> DemLoCt(List<LotType> types, List<(int pos, string name)> items, string pre,
                                              Func<int, string> layerOf, Dictionary<int, int> cnt, out int nChuan, out int nKhong,
                                              IList<string> subs = null, Func<int, string, string> subLay = null)
        {
            int Ord(LotType t) => t.Kind == "R" ? 0 : t.Kind == "M" ? 1 : t.Kind == "V" ? 2 : t.Kind == "XK" ? 3 : Catalog.IsLoi(t.Key) ? 5 : 4;
            string Lbl(LotType t) =>
                t.Kind == "R" ? t.Code.Replace("DL ", "ĐL ") :
                t.Kind == "M" ? "Chuẩn Hóa Đầu Mỏm" :
                t.Kind == "V" ? t.Code + " (vát góc)" :
                t.Kind == "XK" ? "Xẻ Khe 8m" :
                Catalog.IsLoi(t.Key) ? "Lỗi (cần kiểm tra)" : "Ngoài Chuẩn Hóa";
            var sec = new List<Section>();
            nChuan = nKhong = 0;
            var grp = new[] { (g: 3, title: "NHÓM BIỆT THỰ ĐƠN LẬP", lbl: "Đếm Lô Biệt Thự Đơn Lập "),
                              (g: 0, title: "NHÓM LIỀN KỀ", lbl: "Đếm Lô Liền Kề "),
                              (g: 2, title: "NHÓM SONG LẬP", lbl: "Đếm Lô Song Lập ") };
            foreach (var gr in grp)
                foreach (bool chuan in new[] { true, false })
                {
                    var rows = new List<SecRow>();
                    int n = 0;
                    foreach (int k in Enumerable.Range(0, types.Count).OrderBy(k => Ord(types[k])))
                    {
                        var tp = types[k];
                        if ((tp.Group == 1 ? 0 : tp.Group) != gr.g || Catalog.IsChuan(tp) != chuan) continue;   // xẻ khe tính vào Liền kề
                        var nms = items.Where(x => x.pos == k).Select(x => x.name).ToList();
                        bool always = tp.Kind == "R" || tp.Kind == "M" || tp.Kind == "NG" && !Catalog.IsLoi(tp.Key);
                        if (!always && nms.Count == 0) continue;
                        // lô góc vát: mỗi mặt tiền + vát 1 dòng ("Đếm Lô Song Lập SL11 MT13 vát 4")
                        var its = Enumerable.Range(0, items.Count).Where(i => items[i].pos == k).ToList();
                        if (tp.Kind == "V" && subs != null && subLay != null && its.Any(i => subs[i] != null))
                        {
                            foreach (var sg in its.GroupBy(i => subs[i] ?? "").OrderBy(g => Catalog.VTagNums(g.Key).f).ThenBy(g => Catalog.VTagNums(g.Key).v))
                            {
                                var sn = sg.Select(i => items[i].name).ToList();
                                bool has = sg.Key != "";
                                var sr = MakeRow(pre, has ? subLay(k, sg.Key) : layerOf(k),
                                                 gr.lbl + (has ? tp.Code + " " + sg.Key.Replace("_V", " vát ") : Lbl(tp)), sn);
                                if (cnt != null) sr.NHat = sn.Count;
                                sr.Rgb = Draw.TypeColor(tp, k).ColorValue;
                                rows.Add(sr);
                            }
                            n += nms.Count;
                            continue;
                        }
                        var row = MakeRow(pre, layerOf(k), gr.lbl + Lbl(tp), nms);
                        if (cnt != null) row.NHat = cnt.TryGetValue(k, out var c) ? c : 0;
                        row.Rgb = Draw.TypeColor(tp, k).ColorValue;
                        rows.Add(row);
                        n += nms.Count;
                    }
                    if (chuan) nChuan += n; else nKhong += n;
                    if (rows.Count > 0)
                        sec.Add(new Section { Title = gr.title + (chuan ? " - LÔ CHUẨN HÓA" : " - LÔ KHÔNG CHUẨN HÓA") + $" ({n} lô):", Rows = rows });
                }
            return sec;
        }

        void DrawStats(Box bb, double diag, List<Section> sec, int ntot, double totA)
        {
            var tp = TablePoint(bb, diag);
            if (s.Tkn || s.Tkl || s.Tkv) dw.MkLayer(txtLay, Draw.Aci(7));
            if (s.Tkl && s.Tkv)
                dw.DrawCounter(tp.x, tp.y, txh, txtLay, "BỘ ĐẾM LÔ", sec,
                               s.Tkn ? ("TỔNG SỐ LÔ", ntot.ToString()) : ((string, string)?)null, s.Lbl);
            if (s.Tkn && !s.Tkl && s.Tkv)
                dw.DrawTable(tp.x, tp.y, txh, txtLay, "THỐNG KÊ SỐ LƯỢNG LÔ", new[] { "Mục", "Giá trị" },
                             new List<string[]>
                             {
                                 new[] { "Tổng số lô", ntot.ToString() },
                                 new[] { "Tổng diện tích (m2)", G.Fmt(totA * fac * fac, 2) }
                             });
        }

        // Đường biên mặt nước: polyline / hatch ở Model trên layer tên có "mat nuoc", "songsuoi" (bỏ layer TEM ghi chú)
        static readonly System.Text.RegularExpressions.Regex WaterLay = new System.Text.RegularExpressions.Regex(
            @"^(?!TEM).*(mat[\s_]*nuoc|songsuoi)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

        static List<List<P2>> WaterLines(Database db, Transaction tr)
        {
            var res = new List<List<P2>>();
            var ms = (BlockTableRecord)tr.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(db), OpenMode.ForRead);
            foreach (ObjectId id in ms)
            {
                try
                {
                    if (!(tr.GetObject(id, OpenMode.ForRead) is Entity e) || !WaterLay.IsMatch(e.Layer)) continue;
                    if (e is Hatch h)
                        foreach (var lp in Rch.RchHatch.Loops(h)) res.Add(lp.P.Select(q => new P2(q.X, q.Y)).ToList());
                    else if (e is Polyline || e is Polyline2d || e is Polyline3d)
                        res.Add(G.PtsOfVs(CadGeom.PlVs((Curve)e, tr)));
                }
                catch { }
            }
            return res;
        }

        // ===================== CHẾ ĐỘ 1 + 2 =====================
        bool MakeAndCount(List<Entity> ents, Transaction tr, Box bb, double diag, double tol)
        {
            var lotIds = new List<ObjectId>();
            var seeds = new List<P2>();
            List<Adj> adj;
            BuildResult mk = null;
            if (mode == 0)
            {
                // tự bo tất cả lô (hình học 2D, nét hở được nối ẢO, nét của bạn giữ nguyên)
                dw.MkLayer(lay, Draw.Aci(Math.Max(1, Math.Min(255, s.Col))));
                var segs = ents.Select(e => CadGeom.EntSegs(e, tr)).ToList();
                // ghép đầu nét bao gãy: theo ô "nối ảo" nếu bạn nhập, tự động thì tối đa 1m
                double snap = s.Gap > 0 ? s.Gap : Math.Min(gap, 1.0 / fac);
                mk = LotBuilder.Build(segs, ents.Select(e => e.Layer).ToList(), tol, diag, gap, snap);
                // bỏ mảnh dưới 4 cạnh hoặc < 20 m2: không phải lô đất
                var keepIdx = new Dictionary<int, int>();
                // 1 lô chỉ 1 nét bo: bỏ mảnh trùng nhau (nét gốc vẽ chồng), lô đã có nét bo (chạy lại) -> dùng lại nét cũ
                double stol = Math.Max(tol * 10, 0.01 / fac);
                var olds = OldLots(tr, bb, stol);
                var made = new List<(Box bx, double ar)>();
                int nSmall = 0, nDup = 0, nReuse = 0;
                for (int k = 0; k < mk.Lots.Count; k++)
                {
                    var f = mk.Lots[k];
                    double far = Math.Abs(G.FaceArea(f.Vs));
                    if (!Catalog.ValidLot(f.Vs, far * fac * fac)) { nSmall++; continue; }
                    var fbx = Box.Of(G.PtsOfVs(f.Vs));
                    if (made.Any(m => CadGeom.SameShape(m.bx, m.ar, fbx, far, stol))) { nDup++; continue; }
                    made.Add((fbx, far));
                    keepIdx[k] = lotIds.Count;
                    int oi = olds.FindIndex(o => CadGeom.SameShape(o.bx, o.ar, fbx, far, stol));
                    if (oi >= 0) { lotIds.Add(olds[oi].id); nReuse++; }
                    else lotIds.Add(dw.MkPline(f.Vs, lay));
                    seeds.Add(f.Seed);
                }
                if (nSmall > 0) Msg($"[TKL] Bỏ {nSmall} mảnh dưới 4 cạnh hoặc nhỏ hơn 20 m².");
                if (nDup > 0) Msg($"[TKL] Bỏ {nDup} lô trùng nhau (nét gốc vẽ chồng) - mỗi lô chỉ 1 nét bo.");
                if (nReuse > 0) Msg($"[TKL] {nReuse} lô đã có nét bo trên layer {lay} -> dùng lại, không vẽ chồng.");
                adj = mk.Adj.Where(a => keepIdx.ContainsKey(a.I) && keepIdx.ContainsKey(a.J) && keepIdx[a.I] != keepIdx[a.J])
                            .Select(a => new Adj(keepIdx[a.I], keepIdx[a.J], a.Len, a.Ang)).ToList();
                Msg($"[TKL] Đọc {mk.NEnts} nét -> {mk.NSegs} đoạn, {mk.NCross} giao điểm, {mk.NEnds} đầu nét hở, " +
                    $"nối ảo {mk.NVirt}, tạo {mk.Lots.Count} lô." +
                    (mk.NChain > 0 ? $" Ghép {mk.NChain} khối từ nét bao gãy/hở (nối ảo {mk.NHeal} chỗ hở)." : "") +
                    (mk.NLeaf > 0 ? $" Khối: {mk.NLeaf}, loại {mk.NOut} vùng ngoài khối (đường)."
                                  : " (không có nét bao kín - không lọc đường)"));
            }
            else
            {
                // dùng lô có sẵn, tìm lô kề nhau
                OldLots(tr, bb, Math.Max(tol * 10, 0.01 / fac));   // hatch đã có -> không hatch chồng
                var ex = CadGeom.ExistLots(ents, tr, Math.Max(tol * 10, 0.01 / fac), out int nDupL);
                if (nDupL > 0) Msg($"[TKL] Bỏ {nDupL} nét bo trùng nhau (vẽ chồng) - mỗi lô chỉ tính 1 lần.");
                int exAll = ex.Count;
                ex = ex.Where(x =>
                {
                    var c = (Curve)tr.GetObject(x.id, OpenMode.ForRead);
                    var vs = CadGeom.PlVs(c, tr);
                    return Catalog.ValidLot(vs, fac * fac * CadGeom.Area(c, vs));
                }).ToList();
                if (ex.Count < exAll) Msg($"[TKL] Bỏ {exAll - ex.Count} mảnh dưới 4 cạnh hoặc nhỏ hơn 20 m².");
                lotIds = ex.Select(x => x.id).ToList();
                seeds = ex.Select(x => x.seed).ToList();
                adj = null;
                Msg($"Nhận {lotIds.Count} lô có sẵn.");
            }
            int nl = lotIds.Count;
            if (nl == 0)
            {
                if (Quiet) return false;
                AcApp.ShowAlertDialog(mode == 0
                    ? "Không bo được lô nào.\n" +
                      $"Đọc {mk.NEnts} nét, {mk.NSegs} đoạn, {mk.NCross} giao điểm, {mk.NEnds} đầu nét hở.\n" +
                      "Kiểm tra nét chia có chạm tới nét bao không. Nét bao hở rộng thì tăng ô \"Nối ảo nét hở\"."
                    : "Không có polyline kín nào để làm lô.");
                return false;
            }

            // ---- hình dạng, dãy lô, xếp loại theo mẫu PL1 + PL2 ----
            var curves = lotIds.Select(id => (Curve)tr.GetObject(id, OpenMode.ForRead)).ToList();
            var vsl = curves.Select(c => CadGeom.PlVs(c, tr)).ToList();
            if (adj == null) adj = CadGeom.AdjFromPlines(curves, vsl, Math.Max(diag * 1e-5, tol));
            var ptsl = vsl.Select(G.PtsOfVs).ToList();
            var dims = ptsl.Select(p => G.DimsOfPts(p) ?? new Dims(0, 0, 0)).ToList();   // dùng để tìm dãy
            var comp = Catalog.Rows(nl, dims, adj, out var side);
            var rowsL = Catalog.RowGroups(comp);
            var nrs = new int[nl];
            foreach (var g in rowsL) foreach (var i in g) nrs[i] = g.Count;
            var areas = curves.Select((c, i) => fac * fac * CadGeom.Area(c, vsl[i])).ToList();
            double xg = s.Vgoc * Math.PI / 180.0;
            double rmin = 1.0 - 0.01 * Math.Min(90.0, Math.Max(0.0, s.Vcanh));
            var shs = vsl.Select(vs => Catalog.GetShape(vs, xg, rmin, s.Vat)).ToList();
            // lô có cạnh cong (cung hoặc đường cong vẽ bằng nhiều đoạn thẳng) -> ngoài chuẩn hóa, không đi theo lô bên cạnh
            var cong = s.Vat ? vsl.Select(Catalog.Curved).ToArray() : null;
            // kích thước (m): R (rộng dài), V (a b vát), X khung bao
            var kdims = shs.Select((sh, i) => (sh.Kind == "X" ? new[] { dims[i].W, dims[i].L } : sh.D)
                                              .Select(x => x * fac).ToArray()).ToList();
            var wid = kdims.Select(d => Math.Min(d[0], d[1])).ToArray();
            // lô lớn kiểu biệt thự: cạnh ngắn >= btw và cạnh dài >= btl (m); 0 = tắt
            var big = kdims.Select(d => s.Btw > 0 && s.Btl > 0 && Math.Min(d[0], d[1]) >= s.Btw && Math.Max(d[0], d[1]) >= s.Btl).ToArray();
            double ktol = Math.Max(0, s.Ktol), atol = Math.Max(0, s.Atol);
            var cnds = shs.Select((sh, i) => sh.Kind != "X" ? Catalog.Cands(sh, kdims[i], areas[i], types, ktol, atol) : null).ToList();
            // mặt tiền theo đường chim bay (m); lô không phải 4 góc -> dùng rộng của khung bao
            // (cạnh chung với lô kề không tính là mặt tiền)
            var nbs = Enumerable.Range(0, nl).Select(_ => new HashSet<int>()).ToArray();
            foreach (var a in adj) { nbs[a.I].Add(a.J); nbs[a.J].Add(a.I); }
            double shareTol = Math.Max(tol * 20, 0.05 / fac);
            var water = WaterLines(curves[0].Database, tr);
            // cạnh lô cách mặt nước <= 5m: mặt sau giáp hồ / sông, không tính là mặt tiền
            var sides = vsl.Select((vs, i) => Catalog.LotSides(vs, nbs[i].Select(j => ptsl[j]), shareTol, water, 5.0 / fac)).ToList();
            // lô 2 cạnh dài song song: dùng CHIỀU NGANG vuông góc giữa 2 cạnh dài
            // (lô nông quay lưng vào nhau: mặt tiền là cạnh dài giáp đường)
            var cornerFan = Catalog.CornerFans(sides, nbs, fac, ktol);
            // LÔ GÓC NỐI TIẾP: lô quạt ở góc, chung cạnh với lô của dãy KHÁC (2 dãy gặp nhau tại góc) -> là phần nối tiếp
            // của dãy, mặt tiền đo ở cạnh hẹp (không lấy cạnh cong rộng bên ngoài để xếp ĐL)
            bool CornerJoin(int i) => sides[i].FanInner.HasValue && nbs[i].Any(j => comp[j] != comp[i]);
            var fro = sides.Select((sd, i) => cornerFan[i] || CornerJoin(i) ? sd.FanInner.Value * fac : sd.FrontLong ? sd.Front.Value * fac : sd.Parallel ? sd.Width * fac : sd.Front.HasValue ? sd.Front.Value * fac : wid[i]).ToArray();
            // lô góc ngã 3 / ngã 4: cùng dãy với lô khác nhưng 1 cạnh dài giáp đường
            var corner = sides.Select((sd, i) => nrs[i] >= 2 && sd.FreeLong == 1 && !sd.FrontLong).ToArray();
            var dep = kdims.Select(d => Math.Max(d[0], d[1])).ToArray();   // chiều sâu lô (m)
            var rowNb = Catalog.Neighbors(side);
            var shSide = new List<double>[nl];      // cạnh thẳng chung với lô cùng dãy (m)
            var endDims = vsl.Select((vs, i) =>
            {
                var r = Catalog.EndDims(vs, rowNb.TryGetValue(i, out var rn) ? rn.Select(j => ptsl[j]) : null, shareTol, out var sh);
                shSide[i] = sh.Select(x => x * fac).ToList();
                return r;
            }).ToList();
            // lô ĐẦU MỎM: khớp hình mẫu VÀ đi theo cụm như bản mẫu (cạnh lô đầu mỏm cùng cụm)
            var momIdx = vsl.Select((vs, i) => Catalog.MomIdx(vs, fac, areas[i], ktol, atol)).ToArray();
            var momOk = Catalog.MomSets(momIdx, nbs);
            int nMomLe = momIdx.Where((m, i) => m >= 0 && !momOk[i]).Count();
            if (nMomLe > 0) Msg($"[TKL] {nMomLe} lô giống hình mẫu ĐẦU MỎM nhưng không đi theo cụm (không cạnh lô đầu mỏm cùng cụm) -> xếp loại như lô thường.");
            var pos = Catalog.Decide(shs, cnds, wid, nrs, rowsL, types, Math.Max(0, Math.Min(3, s.Nhom)), ktol, big, fro, dep, side,
                                      corner, nbs, areas.ToArray(), cornerFan, Catalog.UTurnFans(sides, nbs, fac),
                                      sides.Select(sd => sd.Front.HasValue).ToArray(),
                                      endDims.Select(e => e.depth * fac).ToArray(), endDims.Select(e => e.gap * fac).ToArray(),
                                      ptsl.Select(p => Catalog.WaterDist(G.Centroid(p) ?? p[0], water)).ToArray(),
                                      adj, dims.Select(d => d.Ang).ToArray(),
                                      sides.Select(sd => sd.FanInner.HasValue).ToArray(),
                                      momOk,
                                      vsl.Select((vs, i) => Catalog.RinCands(Catalog.RectIn(vs, xg), fac, areas[i], types, ktol)).ToList(),
                                      sides.Select((sd, i) => sd.Narrow.HasValue ? sd.Narrow.Value * fac : wid[i]).ToArray(), fac, shSide, cong);
            int nCong = cong == null ? 0 : pos.Where((p, i) => cong[i] && !Catalog.IsChuan(types[p])).Count();
            if (nCong > 0) Msg($"[TKL] {nCong} lô có cạnh cong -> ngoài chuẩn hóa (trừ lô ĐẦU MỎM và lô cạnh đầu mỏm).");
            int nCongMom = cong == null ? 0 : pos.Where((p, i) => cong[i] && Catalog.IsChuan(types[p]) && types[p].Kind != "M").Count();
            if (nCongMom > 0) Msg($"[TKL] {nCongMom} lô cong cạnh lô ĐẦU MỎM -> đi theo lô bên cạnh (vd SL 9x18 chuẩn hóa).");
            if (Catalog.NLkGoc > 0) Msg($"[TKL] {Catalog.NLkGoc} lô góc của dãy liền kề (cạnh chung dài bằng chiều sâu lô LK bên cạnh) -> LIỀN KỀ, không xếp SL / ĐL.");
            if (Catalog.NLoe > 0) Msg($"[TKL] {Catalog.NLoe} lô song lập không vuông, cạnh sau loe, diện tích vượt mẫu SL quá 20% -> ĐƠN LẬP KHÁC.");
            if (Catalog.NSlPair > 0) Msg($"[TKL] {Catalog.NSlPair} lô ĐL khác nằm cạnh dãy SONG LẬP lẻ -> SL khác cho đủ cặp (không để lô đầu dãy thành SL lỗi).");
            if (Catalog.NBigFan > 0) Msg($"[TKL] {Catalog.NBigFan} lô góc cạnh cong / lô quạt to (>= 1,5 lần mẫu SL cùng chiều sâu) -> ĐƠN LẬP ngoài chuẩn hóa.");
            if (Catalog.NoDlDep > 0) Msg($"[TKL] {Catalog.NoDlDep} lô trong dãy có chiều sâu khác 18 / 20m -> không xếp SONG LẬP / ĐƠN LẬP (biệt thự chỉ sâu 18, 20m), chuyển LIỀN KỀ.");
            int nMom = pos.Count(p => types[p].Key == Catalog.MomKey);
            if (nMom > 0) Msg($"[TKL] {nMom} lô ĐL chuẩn hóa ĐẦU MỎM (layer {hpre}{Catalog.MomKey}).");
            int nLoi = pos.Count(p => types[p].Key == Catalog.DlLoi);
            if (nLoi > 0) Msg($"[TKL] {nLoi} lô ĐL lỗi (layer {hpre}{Catalog.DlLoi}): dãy song lập bị lẻ, lô không đủ điều kiện đơn lập - cần kiểm tra.");
            int nSlLoi = pos.Count(p => types[p].Key == Catalog.SlLoi);
            if (nSlLoi > 0) Msg($"[TKL] {nSlLoi} lô SL lỗi (layer {hpre}{Catalog.SlLoi}): dãy song lập không chẵn, lô đầu dãy chưa đủ mặt tiền 12m để làm đơn lập - cần kiểm tra.");
            int nvat = shs.Count(sh => sh.Kind == "X");

            // ---- bản ghi lô, xếp trên xuống dưới, trái sang phải rồi đặt tên ----
            var recs = Enumerable.Range(0, nl).Select(i => new
            {
                Id = lotIds[i], Lp = G.LabelPt(ptsl[i], seeds[i]), Pos = pos[i], Kd = kdims[i],
                Area = areas[i] / (fac * fac), Bx = Box.Of(ptsl[i]), Shape = shs[i].Kind, Nr = nrs[i], Big = big[i],
                // layer hatch: lô góc vát thêm đuôi sâu-vát + mặt tiền (HATCH_LK18_14-6_MT8.5)
                HLay = hpre + types[pos[i]].Key + (Catalog.HTag(types[pos[i]], shs[i].Kind, kdims[i], fro[i]) is string ht ? "_" + ht : "")
            }).ToList();
            double ytol = 3 * txh;
            recs = G.StableSort(recs, (a, b) => Math.Abs(a.Lp.Y - b.Lp.Y) <= ytol ? a.Lp.X.CompareTo(b.Lp.X) : b.Lp.Y.CompareTo(a.Lp.Y));
            if (ClassifyOnly)
            {
                // RDL: chỉ lấy loại lô + điểm tâm, không vẽ gì
                Out = recs.Select(r => (r.Id, r.Lp, r.Pos, ptsl[lotIds.IndexOf(r.Id)], r.Kd)).ToList();
                return false;
            }
            var names = recs.Select((r, i) => pre + (s.Num + i)).ToList();
            double totA = recs.Sum(r => r.Area);

            // chẩn đoán: lô rơi vào "ngoài chuẩn hóa" (tối đa 30 lô)
            int nd = 0;
            for (int i = 0; i < recs.Count && nd < 30; i++)
            {
                var r = recs[i];
                if (types[r.Pos].Kind != "NG") continue;
                Msg($"[TKL] {names[i]} -> {types[r.Pos].Label} | hình {r.Shape} | dãy {r.Nr} lô | " +
                    $"{G.Fmt(r.Kd[0], 1)}x{G.Fmt(r.Kd[1], 1)}m" + (r.Shape == "V" && r.Kd.Length > 2 ? $" vát {G.Fmt(r.Kd[2], 1)}m" : "") +
                    (r.Shape == "X" ? " (không nhận ra hình: góc không vuông / cạnh cong / vát không đều)" : "") + $"{(r.Big ? " | lô lớn" : "")}");
                nd++;
            }

            // ---- hatch + ghi chú lô ----
            if (s.Lbl || s.Kt || s.Tkn || s.Tkl) dw.MkLayer(txtLay, Draw.Aci(7));
            var hatches = new List<ObjectId>();
            var hlc = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            int kdc = Math.Max(0, s.Kdc);
            hatCnt = s.Hat ? new Dictionary<int, int>() : null;
            int nHadHat = 0;
            for (int i = 0; i < recs.Count; i++)
            {
                var r = recs[i];
                var tp = types[r.Pos];
                // lô đã có hatch (chạy lại) -> không hatch chồng
                bool hadHat = oldHat != null && oldHat.Any(o => CadGeom.SameShape(o.bx, o.ar, r.Bx, r.Area, Math.Max(1e-6, 0.01 / fac)));
                if (hadHat)
                {
                    nHadHat++;
                    if (hatCnt != null) hatCnt[r.Pos] = (hatCnt.TryGetValue(r.Pos, out var nh0) ? nh0 : 0) + 1;
                }
                if (s.Hat && !hadHat)
                {
                    // layer hatch: mỗi loại 1 layer (màu layer = màu loại); lô góc vát tách theo sâu-vát + mặt tiền
                    if (!hlc.TryGetValue(r.HLay, out var hl))
                        hlc[r.HLay] = hl = dw.MkLayer(r.HLay, Draw.TypeColor(types[r.Pos], r.Pos));
                    var col = s.Hmd == 1 ? Draw.ByLayer : Draw.Aci(Draw.AciList[i % Draw.AciList.Length]);
                    var h = dw.AddHatch(r.Id, string.IsNullOrWhiteSpace(s.Pat) ? "SOLID" : s.Pat, hsc, col, hl, s.Hasc);
                    if (!h.IsNull)
                    {
                        hatches.Add(h);
                        hatCnt[r.Pos] = (hatCnt.TryGetValue(r.Pos, out var nh) ? nh : 0) + 1;
                    }
                }
                // ghi lô: mã loại + kích thước (biến thể: chỉ mã)
                string nm = tp.Kind == "V" || tp.Kind == "M" ? tp.Code
                          : tp.Code + " " + G.Fmt(Math.Min(r.Kd[0], r.Kd[1]), kdc) + "x" + G.Fmt(Math.Max(r.Kd[0], r.Kd[1]), kdc);
                if (s.Lbl && s.Kt)
                {
                    dw.Text(new P2(r.Lp.X, r.Lp.Y + 0.65 * txh), txh, names[i], txtLay);
                    dw.Text(new P2(r.Lp.X, r.Lp.Y - 0.65 * txh), 0.8 * txh, nm, txtLay);
                }
                else if (s.Lbl) dw.Text(r.Lp, txh, names[i], txtLay);
                else if (s.Kt) dw.Text(r.Lp, txh, nm, txtLay);
            }
            if (s.Hat && nHadHat > 0) Msg($"[TKL] {nHadHat} lô đã có hatch -> không hatch chồng.");
            if (s.Hat)
                Msg($"[TKL] Hatch: {hatches.Count}/{recs.Count - nHadHat} lô." + (hatches.Count == 0 ? " (không tạo được hatch nào - kiểm tra mẫu hatch)" : ""));

            // ---- bộ đếm lô ----
            List<Section> sec = null;
            if (s.Tkl) sec = BuildSec(recs.Select((r, i) => (r.Pos, names[i])).ToList());

            // ---- số liệu xuất Excel: mỗi lô 1 dòng ----
            xCols = new List<string> { "STT", "Tên lô", "Loại lô", "Ký hiệu", "Rộng (m)", "Dài (m)", "Diện tích (m2)", "Layer hatch" };
            xRows = recs.Select((r, i) =>
            {
                var tp = types[r.Pos];
                string kh = tp.Kind == "V" || tp.Kind == "M" ? tp.Code
                          : tp.Code + " " + G.Fmt(Math.Min(r.Kd[0], r.Kd[1]), kdc) + "x" + G.Fmt(Math.Max(r.Kd[0], r.Kd[1]), kdc);
                return new Dictionary<int, string>
                {
                    [0] = (i + 1).ToString(), [1] = names[i], [2] = tp.Label, [3] = kh,
                    [4] = G.Fmt(Math.Min(r.Kd[0], r.Kd[1]), 2), [5] = G.Fmt(Math.Max(r.Kd[0], r.Kd[1]), 2),
                    [6] = G.Fmt(r.Area * fac * fac, 2), [7] = r.HLay
                };
            }).ToList();
            xSec = sec;
            xTot = (recs.Count, totA * fac * fac);
            DrawStats(bb, diag, sec ?? new List<Section>(), recs.Count, totA);

            // thứ tự vẽ: hatch lô trên hatch cũ; nét chia + nét lô + chữ + bảng trên hatch
            if (hatches.Count > 0)
                dw.DrawOrder(hatches, (mode == 0 ? ents.Select(e => e.ObjectId) : Enumerable.Empty<ObjectId>())
                                      .Concat(lotIds).Concat(dw.Created));

            Msg($"Xong: đã bo {recs.Count} lô." + (nvat > 0 ? $" {nvat} lô không vuông 90 / cong / nhọn -> ngoài chuẩn hóa." : ""));

            if (s.Tkh && (s.Tkn || s.Tkl))
            {
                showStats = true;
                secOut = sec;
                l1 = $"Tổng số lô: {recs.Count}     Tổng diện tích: {G.Fmt(totA * fac * fac, 2)} m2";
                l2 = s.Tkl ? $"Mẫu PL1 + lô góc vát Bảng 1. Kích thước ±{G.Fmt(ktol, 2)}m, diện tích ±{G.Fmt(atol, 1)}%. " +
                             $"Ngoài chuẩn hóa do không vuông/cong: {nvat}." : "";
            }
            return true;
        }

        // ===================== CHẾ ĐỘ 3: ĐÃ CÓ HATCH =====================
        // Loại lô = tên layer hatch (HATCH_LK_5x14 -> LK 5x14); tên lô = chữ L1, L2... nằm trong lô
        bool Mode3(List<Entity> ents, Transaction tr, Box bb, double diag)
        {
            var txts = NameTexts(tr);
            var recs = new List<(string tn, int? pos, string nm, double ar)>();
            int noname = 0;
            // hatch trùng nhau (vẽ chồng) chỉ tính 1 lần
            var hs = ents.OfType<Hatch>().OrderBy(h => h.Handle.Value).ToList();
            var hItems = hs.Select(h => { var p = HatchPts(h); double a = 0; try { a = h.Area; } catch { } return (p != null ? Box.Of(p) : CadGeom.Extents(h) ?? new Box(0, 0, 0, 0), a); }).ToList();
            var hDup = CadGeom.Dups(hItems, Math.Max(1e-6, 0.01 / fac));
            if (hDup.Count > 0) Msg($"[TKL] Bỏ {hDup.Count} hatch trùng nhau (vẽ chồng) - mỗi lô chỉ tính 1 lần.");
            foreach (var e in hs.Where((h, i) => !hDup.Contains(i)))
            {
                string layer = e.Layer;
                string tn = layer.Length >= hpre.Length ? layer.Substring(hpre.Length) : layer;
                var src = HatchBound(e, tr);
                List<P2> pts = src != null ? G.PtsOfVs(CadGeom.PlVs(src, tr)) : HatchPts(e);
                var bx = CadGeom.Extents(e);
                string nm = null;
                foreach (var t in txts)
                    if ((!bx.HasValue || bx.Value.Contains(t.p, 0.0)) && (pts == null || G.Inside(t.p, pts))) { nm = t.s; break; }
                double ar;
                try { ar = e.Area; }
                catch { ar = src != null ? CadGeom.Area(src, CadGeom.PlVs(src, tr)) : 0.0; }
                if (nm == null) noname++;
                recs.Add((tn, Catalog.TPos(tn, types), nm, ar));
            }
            int ntot = recs.Count;
            double totA = recs.Sum(r => r.ar);
            // chế độ 3: mỗi lô là 1 hatch -> cột "theo hatch" = số hatch quét được của loại đó
            hatCnt = recs.Where(r => r.pos.HasValue).GroupBy(r => r.pos.Value).ToDictionary(g => g.Key, g => g.Count());
            // bộ đếm theo mẫu + layer hatch không có trong danh mục -> NHÓM KHÁC
            var sec = BuildSec(recs.Where(r => r.pos.HasValue).Select(r => (r.pos.Value, r.nm)).ToList());
            var ext = recs.Where(r => !r.pos.HasValue).Select(r => r.tn).Distinct().ToList();
            if (ext.Count > 0)
                sec.Add(new Section
                {
                    Title = "NHÓM KHÁC (LAYER NGOÀI DANH MỤC):",
                    Rows = ext.Select(x => MakeRow(hpre + x, x, recs.Where(r => !r.pos.HasValue && r.tn == x).Select(r => r.nm).ToList())).ToList()
                });

            DrawStats(bb, diag, sec, ntot, totA);
            xCols = new List<string> { "STT", "Tên lô", "Loại lô", "Diện tích (m2)", "Layer hatch" };
            int k0 = pre.Length;
            xRows = G.StableSort(recs.ToList(), (a, b) => G.Atoi((a.nm ?? "").Substring(Math.Min(k0, (a.nm ?? "").Length)))
                                                       .CompareTo(G.Atoi((b.nm ?? "").Substring(Math.Min(k0, (b.nm ?? "").Length)))))
                     .Select((r, i) => new Dictionary<int, string>
                     {
                         [0] = (i + 1).ToString(), [1] = r.nm ?? "", [2] = r.pos.HasValue ? types[r.pos.Value].Label : r.tn,
                         [3] = G.Fmt(r.ar * fac * fac, 2), [4] = hpre + r.tn
                     }).ToList();
            xSec = s.Tkl ? sec : null;
            xTot = (ntot, totA * fac * fac);
            Msg($"Xong (chế độ 3): thống kê lại {ntot} lô từ hatch." +
                (noname > 0 ? $" {noname} lô không tìm thấy tên ({pre}..)." : "") +
                (ext.Count > 0 ? $" Có {ext.Count} layer hatch ngoài danh mục -> NHÓM KHÁC." : ""));
            if (s.Tkh && (s.Tkn || s.Tkl))
            {
                showStats = true;
                secOut = s.Tkl ? sec : null;
                l1 = $"Tổng số lô: {ntot}     Tổng diện tích: {G.Fmt(totA * fac * fac, 2)} m2";
                l2 = $"Chế độ 3: loại lô theo LAYER HATCH. Lô chưa có tên: {noname}.";
            }
            return true;
        }

        // Chữ tên lô trong bản vẽ (layer <lay>_TEXT, dạng L + số)
        List<(string s, P2 p)> NameTexts(Transaction tr)
        {
            var res = new List<(string, P2)>();
            var sel = ed.SelectAll(new SelectionFilter(new[]
            {
                new TypedValue((int)DxfCode.Start, "TEXT"), new TypedValue((int)DxfCode.LayerName, txtLay)
            }));
            if (sel.Status != PromptStatus.OK) return res;
            foreach (var id in sel.Value.GetObjectIds())
            {
                var t = (DBText)tr.GetObject(id, OpenMode.ForRead);
                string str = t.TextString;
                if (!(str.StartsWith(pre, StringComparison.Ordinal) && str.Length > pre.Length && char.IsDigit(str[pre.Length])))
                    continue;
                bool justified = t.HorizontalMode != TextHorizontalMode.TextLeft || t.VerticalMode != TextVerticalMode.TextBase;
                res.Add((str, CadGeom.P(justified ? t.AlignmentPoint : t.Position)));
            }
            return res;
        }

        // Nét bo lô đã có (polyline kín trên layer lô) và hatch lô đã có (layer tiền tố hatch) trong vùng chọn
        List<(ObjectId id, Box bx, double ar)> OldLots(Transaction tr, Box bb, double m)
        {
            var res = new List<(ObjectId, Box, double)>();
            oldHat = new List<(Box, double)>();
            var space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForRead);
            foreach (ObjectId id in space)
            {
                if (!id.ObjectClass.IsDerivedFrom(RXObject.GetClass(typeof(Curve))) && !id.ObjectClass.IsDerivedFrom(RXObject.GetClass(typeof(Hatch)))) continue;
                var e = (Entity)tr.GetObject(id, OpenMode.ForRead);
                try
                {
                    if (e is Hatch h)
                    {
                        if (hpre == "" || !h.Layer.StartsWith(hpre, StringComparison.OrdinalIgnoreCase)) continue;
                        var hp = HatchPts(h);
                        if (hp == null) continue;
                        var hb = Box.Of(hp);
                        if (bb.Overlaps(hb, m)) oldHat.Add((hb, h.Area));
                        continue;
                    }
                    if (!string.Equals(e.Layer, lay, StringComparison.OrdinalIgnoreCase)) continue;
                    if (!(e is Polyline || e is Polyline2d || e is Polyline3d) || !CadGeom.IsClosed((Curve)e)) continue;
                    var vs = CadGeom.PlVs((Curve)e, tr);
                    if (vs.Count < 3) continue;
                    var bx = Box.Of(G.PtsOfVs(vs));
                    if (bb.Overlaps(bx, m)) res.Add((id, bx, CadGeom.Area((Curve)e, vs)));
                }
                catch { }
            }
            return res;
        }

        List<(Box bx, double ar)> oldHat;

        // Nét bo liên kết của hatch (polyline kín), null nếu hatch không liên kết
        static Curve HatchBound(Hatch h, Transaction tr)
        {
            if (!h.Associative) return null;
            foreach (ObjectId id in h.GetAssociatedObjectIds())
            {
                if (id.IsNull || id.IsErased) continue;
                if (tr.GetObject(id, OpenMode.ForRead) is Curve c && (c is Polyline || c is Polyline2d || c is Polyline3d) && c.Closed)
                    return c;
            }
            return null;
        }

        // Các đỉnh biên ngoài của hatch, null nếu không đọc được
        static List<P2> HatchPts(Hatch h)
        {
            try
            {
                if (h.NumberOfLoops == 0) return null;
                var loop = h.GetLoopAt(0);
                var res = new List<P2>();
                if (loop.IsPolyline)
                    foreach (BulgeVertex v in loop.Polyline) res.Add(new P2(v.Vertex.X, v.Vertex.Y));
                else
                    foreach (Autodesk.AutoCAD.Geometry.Curve2d c in loop.Curves) res.Add(new P2(c.StartPoint.X, c.StartPoint.Y));
                return res.Count >= 3 ? res : null;
            }
            catch { return null; }
        }
    }
}
