using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace ToolQuyHoach.Tkl
{
    // 1 LOẠI LÔ trong bộ đếm
    internal sealed class LotType
    {
        public string Key;     // khóa layer: "LK_5x14", "LK06", "LK_NGOAI"
        public string Label;   // chữ trong bảng
        public string Code;    // mã ghi trên lô
        public int Group;      // 0 LK, 1 xẻ khe, 2 SL, 3 DL
        public string Kind;    // "R" mẫu điển hình, "V" lô góc vát (Bảng 1), "M" chuẩn hóa đầu mỏm, "XK" xẻ khe, "NG" ngoài chuẩn hóa
        public double W, L;                    // R: rộng x dài
        public double Depth; public double[] Vats, Fronts;   // V: sâu, các vát (4 / 6 / 4;6), các mặt tiền
        public int Ci = -1;    // số màu layer hatch cố định (giữ màu các loại đã có khi thêm mã mới); -1 = theo vị trí
    }

    // Hình dạng lô (đơn vị bản vẽ):
    //  R (rộng dài)      4 góc vuông, cạnh đối gần bằng nhau
    //  V (a b vát)       chữ nhật a x b vát 1 góc
    //  X                 không vuông / cạnh cong / nhọn / hình khác
    internal sealed class Shape
    {
        public string Kind;
        public double[] D = new double[0];
    }

    internal static class Catalog
    {
        // Tiêu đề 4 mục của bộ đếm: 0 LK, 1 xẻ khe, 2 SL, 3 DL
        public static readonly string[] Sect =
        {
            "NHÓM LIỀN KỀ:", "LÔ XẺ KHE:", "NHÓM SONG LẬP:", "NHÓM BIỆT THỰ ĐƠN LẬP:"
        };

        // LÔ GÓC VÁT theo BẢNG 1 (chuẩn hóa kích thước lô đất thấp tầng) - 32 mã: LK06..LK22, LK24,
        // SL05..SL12, DL03..DL08 (bỏ LK góc 02 mặt tiền LK27, LK28). Cách đo theo hình mẫu LK06 (6,5 x 10 vát 4):
        //  - W (mặt tiền đất lô) = CẢ bề rộng lô, tính luôn chân vát (2,5 + 4 = 6,5)
        //  - D (chiều sâu) = cạnh còn lại của khung chữ nhật bao lô (10)
        //  - V (vát) = chân vát đo dọc mỗi cạnh (4), lấy trung bình 2 chân
        //  Khung đo theo hướng cạnh lô (lô xoay / lật đối xứng / vát ở góc nào cũng như nhau); W, D thử cả 2 chiều.
        // Khoảng mặt tiền bung theo bước 0,5: 6,5 - 7,5 -> 6,5 ; 7 ; 7,5 (ngoại lệ LK10: 9,25 ; 9,5).
        // "4 ; 6" = vát 4 HOẶC vát 6 (LK22, LK24). Khớp: |D - mẫu| <= sai số kích thước, W trong khoảng mẫu ± sai số, |V - mẫu| <= 1m.
        // slot: vị trí của mẫu PL2 cũ tương ứng (LKBT10.04.01 = LK06...) để giữ màu layer hatch; -1 = mã mới
        static readonly double[] V4 = { 4.0 }, V6 = { 6.0 }, V46 = { 4.0, 6.0 };
        static readonly (string name, int g, double depth, double[] vat, double[] fr, int slot)[] Var =
        {
            ("LK06", 0, 10, V4, Wr(6.5, 7.5), 0),
            ("LK07", 0, 10, V4, Wr(8, 8.5), 1),
            ("LK08", 0, 10, V4, Wr(9, 10), 2),
            ("LK09", 0, 10, V6, Wr(8.5, 9), 3),
            ("LK10", 0, 10, V6, Wr(9.25, 9.5), 4),
            ("LK11", 0, 10, V6, Wr(10, 10.5), 5),
            ("LK12", 0, 10, V6, Wr(11, 11.5), 6),
            ("LK13", 0, 10, V6, Wr(12, 12.5), 7),
            ("LK14", 0, 12, V4, Wr(6.5, 7.5), 8),
            ("LK15", 0, 12, V4, Wr(8.5, 9.5), 9),
            ("LK16", 0, 12, V6, Wr(8.5, 9.5), 10),
            ("LK17", 0, 14, V4, Wr(7, 8), 11),
            ("LK18", 0, 14, V6, Wr(8.5, 9.5), 13),
            ("LK19", 0, 14, V6, Wr(10, 11), 14),
            ("LK20", 0, 16, V4, Wr(7, 8), -1),
            ("LK21", 0, 16, V4, Wr(8.5, 9.5), -1),
            ("LK22", 0, 16, V46, Wr(10, 11), -1),
            ("LK24", 0, 20, V46, Wr(10, 12), -1),
            // LK27, LK28 (LK GÓC 02 MẶT TIỀN) bỏ qua theo người dùng -> lô 8,5 x 17 / 8,5-10 x 15 vát là ngoài chuẩn hóa
            ("SL05", 2, 18, V4, Wr(9, 10), 0),
            ("SL06", 2, 18, V4, Wr(10.5, 11), 1),
            ("SL07", 2, 18, V4, Wr(12, 12.5), 2),
            ("SL08", 2, 18, V4, Wr(13, 13.5), 3),
            ("SL09", 2, 18, V6, Wr(10, 11.5), 4),
            ("SL10", 2, 18, V6, Wr(12.5, 13.5), 5),
            ("SL11", 2, 20, V4, Wr(13, 13.5), 6),
            ("SL12", 2, 20, V6, Wr(11, 12), 7),
            ("DL03", 3, 18, V4, Wr(13, 14), 0),
            ("DL04", 3, 18, V6, Wr(12, 12.5), 1),
            ("DL05", 3, 18, V6, Wr(14.5, 16.5), 2),
            ("DL06", 3, 18, V6, Wr(17, 19), 3),
            ("DL07", 3, 20, V6, Wr(13, 15), 4),
            ("DL08", 3, 20, V6, Wr(17, 18), 5),
        };
        // số mẫu vát góc PL2 cũ của từng nhóm (0 LK, 1 xẻ khe, 2 SL, 3 DL) - giữ chỗ màu
        static readonly int[] OldVarCount = { 15, 0, 8, 6 };

        // khoảng mặt tiền lo - hi bước 0,5 (luôn có hi): 6,5 - 7,5 -> 6,5 ; 7 ; 7,5 ; 9,25 - 9,5 -> 9,25 ; 9,5
        static double[] Wr(double lo, double hi)
        {
            var r = new List<double>();
            for (double x = lo; x < hi - 1e-9; x += 0.5) r.Add(Math.Round(x, 2));
            r.Add(hi);
            return r.ToArray();
        }

        // tên layer hatch / block theo mã PL2 cũ (TKL trước 01/12/2026) -> mã Bảng 1 (thống kê lại từ hatch cũ)
        static readonly Dictionary<string, string> OldKey = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["LKBT10.04.01"] = "LK06", ["LKBT10.04.02"] = "LK07", ["LKBT10.04.03"] = "LK08",
            ["LKBT10.06.01"] = "LK09", ["LKBT10.06.02"] = "LK10", ["LKBT10.06.03"] = "LK11",
            ["LKBT10.06.04"] = "LK12", ["LKBT10.06.05"] = "LK13", ["LKBT12.04.1"] = "LK14",
            ["LKBT12.04.03"] = "LK15", ["LKBT12.06.01"] = "LK16", ["LKBT14.04.01"] = "LK17",
            ["LKBT14.04.02"] = "LK_NGOAI",      // 8,5 x 14 vát 4: không có trong Bảng 1
            ["LKBT14.06.1"] = "LK18", ["LKBT14.06.2"] = "LK19",
            ["BTSL_18.04.1"] = "SL05", ["BTSL_18.04.2"] = "SL06", ["BTSL_18.04.3"] = "SL07", ["BTSL_18.04.4"] = "SL08",
            ["BTSL_18.06.1"] = "SL09", ["BTSL_18.06.2"] = "SL10", ["BTSL_20.04.1"] = "SL11", ["BTSL_20.06.1"] = "SL12",
            ["BTDL_18.04.1"] = "DL03", ["BTDL_18.06.1"] = "DL04", ["BTDL_18.06.2"] = "DL05", ["BTDL_18.06.3"] = "DL06",
            ["BTDL_20.06.1"] = "DL07", ["BTDL_20.06.2"] = "DL08",
        };

        // khoảng cách nhỏ nhất từ vát v tới các vát của mẫu
        static double VatDiff(double[] vats, double v) => vats.Min(x => Math.Abs(v - x));

        // LÔ GÓC VÁT: đuôi tên ngắn "MT13.5_V4" = mặt tiền + vát làm tròn về giá trị của mẫu (bước 0,5 ; vát 4 / 6),
        // đo như khi khớp mẫu (W x D thử 2 chiều). dm (m) = {a, b, vát}; không phải lô góc vát -> null
        public static string VTag(LotType tp, double[] dm)
        {
            if (tp == null || tp.Kind != "V" || dm == null || dm.Length < 3 || tp.Fronts == null || tp.Vats == null) return null;
            var (f, v) = VFit(tp, dm);
            return "MT" + Fn(f) + "_V" + Fn(v);
        }

        static string Fn(double x) => x.ToString("0.##", CultureInfo.InvariantCulture);

        // mặt tiền + vát của lô góc vát làm tròn về giá trị mẫu (W x D thử 2 chiều)
        static (double f, double v) VFit(LotType tp, double[] dm)
        {
            double fw = 0, bs = double.MaxValue;
            foreach (var o in new[] { (dm[0], dm[1]), (dm[1], dm[0]) })
            {
                double sc = Math.Abs(o.Item2 - tp.Depth) + tp.Fronts.Min(x => Math.Abs(o.Item1 - x));
                if (sc < bs) { bs = sc; fw = o.Item1; }
            }
            return (tp.Fronts.OrderBy(x => Math.Abs(fw - x)).First(), tp.Vats.OrderBy(x => Math.Abs(dm[2] - x)).First());
        }

        // TKL: đuôi LAYER HATCH lô góc vát "14-6_MT8.5" = sâu-vát + mặt tiền (người dùng 02/12: HATCH_LK18_14-6_MT8.5,
        // HATCH_LK_NGOAI_15-6_MT10.5). shape = hình lô, dm (m) = {a, b, vát}, fro (m) = mặt tiền TKL đo.
        //  - lô khớp mẫu Bảng 1 (loại V): sâu, vát, mặt tiền làm tròn về giá trị mẫu (như VTag)
        //  - lô góc vát NGOÀI CHUẨN HÓA (hình V, loại ..._NGOAI): kích thước thật làm tròn 0,5m;
        //    mặt tiền = cạnh gần fro hơn (không có fro: cạnh ngắn), sâu = cạnh còn lại
        // không phải lô góc vát -> null (layer như cũ)
        public static string HTag(LotType tp, string shape, double[] dm, double fro)
        {
            if (tp == null || shape != "V" || dm == null || dm.Length < 3) return null;
            if (tp.Kind == "V")
            {
                if (tp.Fronts == null || tp.Vats == null) return null;
                var (f, v) = VFit(tp, dm);
                return Fn(tp.Depth) + "-" + Fn(v) + "_MT" + Fn(f);
            }
            if (tp.Kind != "NG" || !tp.Key.EndsWith("_NGOAI", StringComparison.OrdinalIgnoreCase)) return null;
            double H(double x) => Math.Round(x * 2, MidpointRounding.AwayFromZero) / 2;
            double a = dm[0], b = dm[1];
            bool aFr = fro > 0 ? Math.Abs(a - fro) <= Math.Abs(b - fro) : a <= b;
            return Fn(H(aFr ? b : a)) + "-" + Fn(H(dm[2])) + "_MT" + Fn(H(aFr ? a : b));
        }

        // đuôi layer hatch lô góc vát ("LK18_14-6_MT8.5" -> "LK18")
        static readonly System.Text.RegularExpressions.Regex HTagRx = new System.Text.RegularExpressions.Regex(
            @"_\d+(?:\.\d+)?-\d+(?:\.\d+)?_MT\d+(?:\.\d+)?$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

        // "MT13.5_V4" -> (13.5, 4) để xếp thứ tự; sai dạng -> (max, max)
        public static (double f, double v) VTagNums(string tag)
        {
            var m = System.Text.RegularExpressions.Regex.Match(tag ?? "", @"MT([\d.]+)[ _]V([\d.]+)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if (m.Success && double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var f)
                && double.TryParse(m.Groups[2].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var v)) return (f, v);
            return (double.MaxValue, double.MaxValue);
        }

        // CA1: các mặt tiền mẫu lô góc cùng nhóm (0 LK, 2 SL, 3 DL), chiều sâu (± ktol), vát (± 1m như khi đếm)
        public static List<(string name, double front)> Pl2Fronts(int g, double depth, double vat, double ktol) =>
            Var.Where(v => v.g == g && Math.Abs(v.depth - depth) <= ktol && VatDiff(v.vat, vat) <= 1.0)
               .SelectMany(v => v.fr.Select(f => (v.name, f))).ToList();

        // CA1: lô vát 1 góc (a x b, vát) khớp mẫu lô góc nào (cùng luật với bộ đếm TKL); null = không khớp
        public static string Pl2Match(int g, double a, double b, double vat, double ktol)
        {
            string best = null;
            double bs = double.MaxValue;
            foreach (var v in Var.Where(x => x.g == g && VatDiff(x.vat, vat) <= 1.0))
                foreach (var (fw, dp) in new[] { (a, b), (b, a) })
                {
                    if (Math.Abs(dp - v.depth) > ktol || fw < v.fr.Min() - ktol || fw > v.fr.Max() + ktol) continue;
                    double sc = Math.Abs(dp - v.depth) + v.fr.Min(x => Math.Abs(fw - x)) + 0.1 * VatDiff(v.vat, vat);
                    if (sc < bs) { bs = sc; best = v.name; }
                }
            return best;
        }

        // số đoạn SONG LẬP bị lẻ ở lần xếp loại gần nhất (lô đầu đoạn đổi sang "SL lỗi")
        public static int OddSl;
        // số lô trong dãy bị bỏ ĐL vì chiều sâu khác 18 / 20m ở lần xếp loại gần nhất
        public static int NoDlDep;
        // số lô SONG LẬP LOE (diện tích vượt mẫu SL > 20%) đổi sang ĐL khác ở lần xếp loại gần nhất
        public static int NLoe;
        // số lô góc của dãy liền kề (đang SL / ĐL) đổi về LK ở lần xếp loại gần nhất
        public static int NLkGoc;
        // lô SL không vuông, cạnh sau loe: diện tích vượt mẫu SL cùng chiều sâu quá 20% -> ĐƠN LẬP KHÁC (người dùng)
        const double LoeMax = 1.2;
        // số lô QUẠT GÓC TO (diện tích >= 1,5 lần mẫu SL cùng chiều sâu) xếp ĐƠN LẬP ở lần xếp loại gần nhất
        public static int NBigFan;
        const double BigFanK = 1.5;
        // số lô ĐL khác kề đoạn SONG LẬP lẻ đổi về SL khác cho đủ cặp (thay vì sinh lô SL lỗi) ở lần xếp loại gần nhất
        public static int NSlPair;

        public const string DlLoi = "DL_LOI";    // lô đổi sang ĐL để dãy SL đủ chẵn, chưa đủ điều kiện ĐL -> layer riêng để kiểm tra
        public const string SlLoi = "SL_LOI";    // lô lẻ của dãy SONG LẬP không chẵn (không đủ điều kiện ĐL) -> layer riêng để kiểm tra
        public const string MomKey = "DL_CHMOM"; // ĐƠN LẬP chuẩn hóa ĐẦU MỎM (layer HATCH_DL_CHMOM, màu 132)

        // Mẫu lô ĐẦU MỎM: diện tích (m2), các cạnh THẲNG phải có (m), bán kính cung (m, 0 = không xét).
        // Lật / xoay đều nhận. Sai số: cạnh, bán kính <= ktol ; diện tích <= atol %
        static readonly (double area, double[] edges, double r)[] Mom =
        {
            (376.5, new[] { 16.5, 9.5 }, 22.0),
            (356.4, new[] { 16.5, 9.5 }, 20.7),
            (315.4, new[] { 17.1, 16.0 }, 0.0),
        };

        // Cạnh của lô (m): các đoạn thẳng liền nhau gần thẳng hàng (lệch < 2°) gộp thành 1 cạnh; bán kính các cung
        static (List<double> lines, List<double> radii) EdgesOf(List<Vtx> vs, double fac)
        {
            var sv = G.Simplify(vs);
            int n = sv.Count;
            var lines = new List<double>();
            var radii = new List<double>();
            if (n < 3) return (lines, radii);
            bool Str(int i) => Math.Abs(sv[i % n].B) < 1e-9;
            double Dir(int i) => G.Ang(sv[i % n].P, sv[(i + 1) % n].P);
            bool Join(int i) => Str(i) && Str(i + n - 1) && Math.Abs(G.AngDiff(Dir(i), Dir(i + n - 1))) < 0.035;
            int s0 = Enumerable.Range(0, n).FirstOrDefault(i => !Join(i));
            double cur = 0.0;
            for (int t = 0; t < n; t++)
            {
                int i = (s0 + t) % n;
                var a = sv[i]; var b = sv[(i + 1) % n];
                double c = G.Dist(a.P, b.P) * fac;
                if (!Str(i))
                {
                    if (cur > 0) { lines.Add(cur); cur = 0.0; }
                    radii.Add(c * (1 + a.B * a.B) / (4.0 * Math.Abs(a.B)));
                    continue;
                }
                if (cur > 0 && !Join(i)) { lines.Add(cur); cur = 0.0; }
                cur += c;
            }
            if (cur > 0) lines.Add(cur);
            return (lines, radii);
        }

        // Lô khớp 1 mẫu ĐẦU MỎM? (ar: diện tích m2)
        public static bool MomMatch(List<Vtx> vs, double fac, double ar, double ktol, double atol) =>
            MomIdx(vs, fac, ar, ktol, atol) >= 0;

        // Lô ĐẦU MỎM chỉ đi THEO CỤM như bản mẫu (người dùng): 2 lô 376.5 cạnh nhau ; cụm 2 lô 356.4 + 2 lô 315.4.
        // Lô khớp hình mẫu mà không có lô đầu mỏm cùng cụm bên cạnh -> không phải đầu mỏm (xếp loại như lô thường).
        // idx: mẫu khớp của từng lô (MomIdx, -1 = không khớp)
        public static bool[] MomSets(int[] idx, HashSet<int>[] nbs)
        {
            bool Pair(int a, int b) => a == 0 ? b == 0 : a == 1 ? b == 1 || b == 2 : a == 2 && b == 1;
            return idx.Select((m, i) => m >= 0 && nbs[i].Any(k => idx[k] >= 0 && Pair(m, idx[k]))).ToArray();
        }

        // Mẫu ĐẦU MỎM lô khớp (vị trí trong Mom), -1 = không khớp
        public static int MomIdx(List<Vtx> vs, double fac, double ar, double ktol, double atol)
        {
            double at = Math.Max(0.01 * atol, 0.005);
            if (!Mom.Any(m => Math.Abs(ar - m.area) <= at * m.area)) return -1;
            var (lines, radii) = EdgesOf(vs, fac);
            double kt = Math.Max(ktol, 0.05);
            for (int mi = 0; mi < Mom.Length; mi++)
            {
                var m = Mom[mi];
                if (Math.Abs(ar - m.area) > at * m.area) continue;
                // mỗi cạnh mẫu ứng với 1 cạnh thẳng khác nhau của lô
                var used = new HashSet<int>();
                bool ok = true;
                foreach (var e in m.edges)
                {
                    int best = -1;
                    for (int j = 0; j < lines.Count; j++)
                        if (!used.Contains(j) && Math.Abs(lines[j] - e) <= kt && (best < 0 || Math.Abs(lines[j] - e) < Math.Abs(lines[best] - e))) best = j;
                    if (best < 0) { ok = false; break; }
                    used.Add(best);
                }
                if (!ok) continue;
                // bán kính: chỉ xét khi lô có cung thật (cung vẽ bằng nhiều đoạn thẳng thì bỏ qua)
                if (m.r > 0 && radii.Count > 0 && !radii.Any(r => Math.Abs(r - m.r) <= kt)) continue;
                return mi;
            }
            return -1;
        }

        // loại "lỗi" (cần kiểm tra): không dùng làm dòng / layer "Khác" của nhóm
        public static bool IsLoi(string key) => key == DlLoi || key == SlLoi;

        // loại lô CHUẨN HÓA: mẫu điển hình, đầu mỏm, biến thể vát góc PL2, xẻ khe ; còn lại (ngoài chuẩn hóa, ĐL / SL lỗi) = KHÔNG chuẩn hóa
        public static bool IsChuan(LotType t) => t.Kind == "R" || t.Kind == "M" || t.Kind == "V" || t.Kind == "XK";

        // Khoảng cách từ điểm tới các đường mặt nước (không có mặt nước: vô cùng)
        public static double WaterDist(P2 p, List<List<P2>> water)
        {
            double best = double.PositiveInfinity;
            if (water != null)
                foreach (var pl in water)
                    if (pl.Count >= 2) best = Math.Min(best, DistToPoly(p, pl));
            return best;
        }

        // "5x10 5x12" -> ((5 10) (5 12)), rộng <= dài
        public static List<(double w, double l)> ParseSizes(string s)
        {
            var res = new List<(double, double)>();
            foreach (var tok in (s ?? "").ToLowerInvariant().Split(new[] { ' ', ',', ';', '\t' }, StringSplitOptions.RemoveEmptyEntries))
            {
                int p = tok.IndexOf('x');
                if (p < 0) continue;
                double w = Atof(tok.Substring(0, p)), l = Atof(tok.Substring(p + 1));
                if (w > 0 && l > 0) res.Add((Math.Min(w, l), Math.Max(w, l)));
            }
            return res;
        }

        static double Atof(string s) =>
            double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : 0.0;

        static string Rtos0(double x) => Math.Round(x, MidpointRounding.AwayFromZero).ToString("0", CultureInfo.InvariantCulture);

        // Danh sách LOẠI LÔ. cat: [DL, LK, SL]
        public static List<LotType> BuildTypes(List<(double w, double l)>[] cat)
        {
            var res = new List<LotType>();
            string[] pf = { "LK", "", "SL", "DL" };
            string[] ng = { "LK", "", "SL", "ĐL" };
            int[] catOf = { 1, -1, 2, 0 };
            // ci: số màu theo thứ tự danh sách CŨ (trước Bảng 1) -> các loại đã có giữ nguyên màu layer hatch;
            // mã lô góc mới (LK20, LK21...) lấy màu nối tiếp sau cùng
            int ci = 0;
            var fresh = new List<LotType>();
            for (int g = 0; g < 4; g++)
            {
                if (g == 1)
                {
                    res.Add(new LotType { Key = "XK", Label = "Lô xẻ khe 8m", Code = "XK", Group = 1, Kind = "XK", Ci = ci++ });
                    continue;
                }
                // dùng kích thước làm mã lô thay cho LK01 / SL01 / DL1
                foreach (var sz in cat[catOf[g]])
                {
                    string code = pf[g] + " " + Rtos0(sz.w) + "x" + Rtos0(sz.l);
                    res.Add(new LotType
                    {
                        Key = pf[g] + "_" + Rtos0(sz.w) + "x" + Rtos0(sz.l), Label = code, Code = code,
                        Group = g, Kind = "R", W = sz.w, L = sz.l, Ci = ci++
                    });
                }
                foreach (var v in Var.Where(v => v.g == g))
                {
                    var t = new LotType
                    {
                        Key = v.name.Replace(' ', '_'),
                        Label = v.name + " (sâu " + Rtos0(v.depth) + ", vát " + string.Join(";", v.vat.Select(Rtos0)) + ")",
                        Code = v.name, Group = g, Kind = "V", Depth = v.depth, Vats = v.vat, Fronts = v.fr,
                        Ci = v.slot >= 0 ? ci + v.slot : -1
                    };
                    res.Add(t);
                    if (v.slot < 0) fresh.Add(t);
                }
                ci += OldVarCount[g];
                res.Add(new LotType
                {
                    Key = pf[g] + "_NGOAI", Label = ng[g] + " ngoài chuẩn hóa", Code = ng[g], Group = g, Kind = "NG", Ci = ci++
                });
            }
            res.Add(new LotType { Key = DlLoi, Label = "ĐL lỗi (dãy SL lẻ - cần kiểm tra)", Code = "ĐL lỗi", Group = 3, Kind = "NG", Ci = ci++ });
            res.Add(new LotType { Key = SlLoi, Label = "SL lỗi (dãy SL lẻ - cần kiểm tra)", Code = "SL lỗi", Group = 2, Kind = "NG", Ci = ci++ });
            // đặt cuối danh sách: không làm đổi màu các loại đã có
            res.Add(new LotType { Key = MomKey, Label = "ĐL chuẩn hóa đầu mỏm", Code = "DL CHMOM", Group = 3, Kind = "M", Ci = ci++ });
            foreach (var t in fresh) t.Ci = ci++;
            return res;
        }

        // Vị trí loại theo khóa layer (không phân biệt hoa thường)
        public static int? TPos(string key, List<LotType> types)
        {
            string k = HTagRx.Replace(key ?? "", "").ToUpperInvariant();
            // mã lô góc PL2 cũ (HATCH_LKBT10.04.01, HATCH_BTSL_18.04.1...) -> mã Bảng 1 (LK06, SL05...)
            if (OldKey.TryGetValue(k, out var nk)) k = nk.ToUpperInvariant();
            // layer hatch cũ (v3.4): HATCH_LK_KHAC = LK ngoài chuẩn hóa
            if (k == "LK_KHAC" || k.StartsWith("LK_NGOAI_")) k = "LK_NGOAI";
            for (int i = 0; i < types.Count; i++)
                if (types[i].Key.ToUpperInvariant() == k) return i;
            return null;
        }

        // Loại "ngoài chuẩn hóa" của nhóm g0 (0 LK, 2 SL, 3 DL)
        public static int NgPos(int g0, List<LotType> types) =>
            TPos(new[] { "LK", "LK", "SL", "DL" }[g0] + "_NGOAI", types) ?? 0;

        // ------------------------- HÌNH DẠNG ---------------------------

        // Góc của lô: đỉnh mà hướng nét gãy > 25 độ (cung tròn / polyline mô phỏng đường cong: không tính)
        static List<(int i, double turn)> Corners(List<Vtx> sv)
        {
            int n = sv.Count;
            var res = new List<(int, double)>();
            for (int i = 0; i < n; i++)
            {
                Vtx pv = sv[(i + n - 1) % n], cv = sv[i], nv = sv[(i + 1) % n];
                double din = G.Ang(pv.P, cv.P) + 2.0 * Math.Atan(pv.B);
                double dout = G.Ang(cv.P, nv.P) - 2.0 * Math.Atan(cv.B);
                double tn = Math.Abs(G.AngDiff(dout, din));
                if (tn > 25.0 * Math.PI / 180.0) res.Add((i, tn));
            }
            return res;
        }

        // MÔ HÌNH 4 CẠNH (nhận cả lô cong): rộng/dài = trung bình 2 cặp cạnh đối
        static (int n, double w, double l, double dev, double ratio) Sides(List<Vtx> vs)
        {
            var sv = G.Simplify(vs);
            int n = sv.Count;
            var cs = Corners(sv);
            if (cs.Count != 4) return (cs.Count, 0, 0, 0, 0);
            var lens = new double[4];
            for (int k = 0; k < 4; k++)
            {
                int j = cs[k].i, end = cs[(k + 1) % 4].i;
                double L = 0.0;
                while (j != end)
                {
                    L += G.SegLen(sv[j].P, sv[(j + 1) % n].P, sv[j].B);
                    j = (j + 1) % n;
                }
                lens[k] = L;
            }
            double a = (lens[0] + lens[2]) / 2.0, c = (lens[1] + lens[3]) / 2.0;
            double dev = cs.Max(x => Math.Abs(x.turn - Math.PI / 2.0));      // lệch lớn nhất so với góc vuông
            double r1 = Math.Min(lens[0], lens[2]) / Math.Max(lens[0], lens[2]);   // tỉ lệ 2 cạnh đối
            double r2 = Math.Min(lens[1], lens[3]) / Math.Max(lens[1], lens[3]);
            return (4, Math.Min(a, c), Math.Max(a, c), dev, Math.Min(r1, r2));
        }

        // LÔ CÓ CẠNH CONG: có cung (bulge), hoặc 1 cạnh (giữa 2 góc gãy > 25 độ) là đường cong vẽ bằng nhiều đoạn thẳng
        // (spline / polyline làm trơn / polyline nhiều đỉnh): >= 2 đỉnh giữa cạnh gãy CÙNG CHIỀU, lệch khỏi dây cung > 0,25%
        // dây cung (cạnh thẳng có đỉnh lô kề chen giữa, vẽ lệch vài mm: gãy lộn xộn / lệch rất nhỏ -> không tính là cong)
        public static bool Curved(List<Vtx> vs)
        {
            var sv = G.Simplify(vs);
            int n = sv.Count;
            if (sv.Any(v => Math.Abs(v.B) > 1e-6)) return true;
            var cs = Corners(sv);
            if (cs.Count < 3) return n > 6;
            for (int k = 0; k < cs.Count; k++)
            {
                int a = cs[k].i, b = cs[(k + 1) % cs.Count].i;
                P2 pa = sv[a].P, pb = sv[b].P;
                double ch = G.Dist(pa, pb);
                if (ch < 1e-9) continue;
                int cnt = 0, sgn = 0;
                bool same = true;
                double dev = 0.0;
                for (int j = (a + 1) % n; j != b; j = (j + 1) % n)
                {
                    P2 p0 = sv[(j + n - 1) % n].P, p1 = sv[j].P, p2 = sv[(j + 1) % n].P;
                    int s = Math.Sign(G.Crs(p1 - p0, p2 - p1));
                    if (s == 0 || (sgn != 0 && s != sgn)) { same = false; break; }
                    sgn = s;
                    cnt++;
                    dev = Math.Max(dev, Math.Abs(G.Crs(pb - pa, p1 - pa)) / ch);
                }
                if (same && cnt >= 2 && dev > 0.0025 * ch) return true;
            }
            return false;
        }

        // vat: lô cạnh cong -> ngoài chuẩn hóa (hình X)
        public static Shape GetShape(List<Vtx> vs, double xg, double rmin, bool vat)
        {
            if (vat && Curved(vs)) return new Shape { Kind = "X" };
            var sv = G.Simplify(vs);
            bool arc = sv.Any(v => Math.Abs(v.B) > 1e-6);
            // bỏ đỉnh gần thẳng hàng (gãy < 2 độ) của lô cạnh thẳng
            if (!arc)
            {
                int m = sv.Count;
                var keep = new List<Vtx>();
                for (int i = 0; i < m; i++)
                {
                    P2 p0 = sv[(i + m - 1) % m].P, p1 = sv[i].P, p2 = sv[(i + 1) % m].P;
                    if (Math.Abs(G.AngDiff(G.Ang(p1, p2), G.Ang(p0, p1))) > 0.035) keep.Add(sv[i]);
                }
                if (keep.Count >= 3) sv = keep;
            }
            int n = sv.Count;
            if (!arc && n == 5)
            {
                var tr = new double[n];
                for (int i = 0; i < n; i++)
                {
                    P2 p0 = sv[(i + n - 1) % n].P, p1 = sv[i].P, p2 = sv[(i + 1) % n].P;
                    tr[i] = Math.Abs(G.AngDiff(G.Ang(p1, p2), G.Ang(p0, p1)));
                }
                // cạnh vát: 2 đỉnh liên tiếp gãy 20..70 độ, 3 đỉnh còn lại ~90 độ
                int k = -1;
                for (int i = 0; i < n && k < 0; i++)
                    if (tr[i] >= 0.35 && tr[i] <= 1.22 && tr[(i + 1) % n] >= 0.35 && tr[(i + 1) % n] <= 1.22
                        && new[] { 2, 3, 4 }.All(j => Math.Abs(tr[(i + j) % n] - Math.PI / 2.0) <= xg))
                        k = i;
                if (k < 0) return new Shape { Kind = "X" };
                P2 q0 = sv[(k + n - 1) % n].P, q1 = sv[k].P, q2 = sv[(k + 1) % n].P;
                double ang = G.Ang(q0, q1), ux = Math.Cos(ang), uy = Math.Sin(ang);
                double mn1 = double.MaxValue, mx1 = double.MinValue, mn2 = double.MaxValue, mx2 = double.MinValue;
                foreach (var v in sv)
                {
                    double s1 = v.P.X * ux + v.P.Y * uy, s2 = v.P.Y * ux - v.P.X * uy;
                    mn1 = Math.Min(mn1, s1); mx1 = Math.Max(mx1, s1);
                    mn2 = Math.Min(mn2, s2); mx2 = Math.Max(mx2, s2);
                }
                double du = Math.Abs((q2.X - q1.X) * ux + (q2.Y - q1.Y) * uy);
                double dv = Math.Abs((q2.Y - q1.Y) * ux - (q2.X - q1.X) * uy);
                return new Shape { Kind = "V", D = new[] { mx1 - mn1, mx2 - mn2, (du + dv) / 2.0 } };
            }
            var sd = Sides(vs);
            if (sd.n == 4 && (!vat || !arc) && (arc || (sd.dev <= xg && sd.ratio >= rmin)))
                return new Shape { Kind = "R", D = new[] { sd.w, sd.l } };
            return new Shape { Kind = "X" };
        }

        // MẶT TIỀN (đường chim bay): lô 4 góc -> trong 2 cạnh đối NGẮN HƠN, lấy cạnh LỘ RA NGOÀI
        // (không chung với lô bên cạnh = cạnh giáp đường); cả 2 cùng lộ (lô quạt đầu hồi) -> cạnh rộng hơn;
        // cả 2 cùng bị che -> cạnh ngắn hơn. Đo bằng khoảng cách thẳng giữa 2 góc. Không phải 4 góc -> null
        // neigh: điểm biên của các lô kề ; tl: sai số coi là chung cạnh
        public static double? FrontChord(List<Vtx> vs, IEnumerable<List<P2>> neigh = null, double tl = 0.0) =>
            LotSides(vs, neigh, tl).Front;

        // Thông tin cạnh của lô 4 góc
        internal sealed class SideInfo
        {
            public double? Front;     // mặt tiền (null: không phải 4 góc)
            public bool Parallel;     // 2 cạnh dài song song (lệch <= 2 độ)
            public double Width;      // chiều ngang = khoảng cách vuông góc giữa 2 cạnh dài (khi Parallel)
            public int FreeLong = -1; // số cạnh dài lộ ra ngoài (0..2), -1 nếu không phải 4 góc
            public bool FrontLong;    // lô nông: mặt tiền nằm trên cạnh dài (2 cạnh ngắn đều giáp lô khác)
            public double? FanInner;  // lô quạt (kẹp giữa 2 lô, 2 cạnh ngắn cùng lộ): cạnh trong, hẹp hơn
            public double FanTurn;    // lô quạt: góc xòe giữa 2 cạnh bên (rad)
            public double? Narrow;    // cạnh ngắn HẸP hơn trong cặp cạnh ngắn (lô quạt / hình thang: đầu hẹp), null: không phải 4 góc
        }

        // water / wtol: cạnh ngắn nằm sát mặt nước (hồ, sông) là MẶT SAU, không phải mặt tiền
        public static SideInfo LotSides(List<Vtx> vs, IEnumerable<List<P2>> neigh, double tl, List<List<P2>> water = null, double wtol = 0.0)
        {
            var info = new SideInfo();
            var sv = G.Simplify(vs);
            int n = sv.Count;
            var cs = Corners(sv);
            if (cs.Count != 4)
            {
                LooseFan(sv, neigh?.ToList(), tl, info);
                return info;
            }
            var cp = cs.Select(c => sv[c.i].P).ToList();
            var d = Enumerable.Range(0, 4).Select(k => G.Dist(cp[k], cp[(k + 1) % 4])).ToArray();
            int s1, s2;
            if (d[0] + d[2] <= d[1] + d[3]) { s1 = 0; s2 = 2; } else { s1 = 1; s2 = 3; }
            int o1 = s1 + 1, o2 = (s2 + 1) % 4;      // cặp cạnh dài
            info.Narrow = Math.Min(d[s1], d[s2]);

            // 2 cạnh dài song song -> chiều ngang vuông góc
            P2 a0 = cp[o1], a1 = cp[(o1 + 1) % 4], b0 = cp[o2], b1 = cp[(o2 + 1) % 4];
            double la = G.Dist(a0, a1), lb = G.Dist(b0, b1);
            if (la > 1e-9 && lb > 1e-9 && Math.Abs(G.Crs(a1 - a0, b0 - b1)) / (la * lb) <= Math.Sin(2.0 * Math.PI / 180.0))
            {
                info.Parallel = true;
                var mb = (b0 + b1) * 0.5;
                info.Width = Math.Abs(G.Crs(a1 - a0, mb - a0)) / la;
            }

            var nb = neigh?.ToList();
            if (nb == null || nb.Count == 0)
            {
                info.FreeLong = 2;
                info.Front = Math.Min(d[s1], d[s2]);
                return info;
            }

            // điểm giữa (theo chiều dài) của cạnh từ góc k tới góc k+1
            P2 SideMid(int k)
            {
                int j0 = cs[k].i, j1 = cs[(k + 1) % 4].i;
                var segs = new List<(P2 P, P2 Q, double B, double L)>();
                for (int j = j0; j != j1; j = (j + 1) % n)
                    segs.Add((sv[j].P, sv[(j + 1) % n].P, sv[j].B, G.SegLen(sv[j].P, sv[(j + 1) % n].P, sv[j].B)));
                double half = segs.Sum(x => x.L) / 2.0;
                for (int q = 0; q < segs.Count; q++)
                {
                    var s = segs[q];
                    if (half <= s.L || q == segs.Count - 1)
                    {
                        double u = s.L > 1e-12 ? Math.Min(1.0, half / s.L) : 0.0;
                        return G.IsArc(s.B) ? G.ArcPt(G.ArcInfo(s.P, s.Q, s.B), u) : s.P + (s.Q - s.P) * u;
                    }
                    half -= s.L;
                }
                return cp[k];
            }
            bool Shared(int k)
            {
                var m = SideMid(k);
                return nb.Any(pl => DistToPoly(m, pl) <= tl);
            }
            bool Wet(int k) => water != null && water.Count > 0 && wtol > 0 && WaterDist(SideMid(k), water) <= wtol;
            bool f1 = !Shared(s1), f2 = !Shared(s2);
            // 2 cạnh ngắn cùng lộ mà 1 cạnh giáp mặt nước -> cạnh còn lại (giáp đường) là mặt tiền
            if (f1 && f2)
            {
                bool w1 = Wet(s1), w2 = Wet(s2);
                if (w1 != w2) { if (w1) f1 = false; else f2 = false; }
            }
            bool l1 = Shared(o1), l2 = Shared(o2);
            info.FreeLong = (l1 ? 0 : 1) + (l2 ? 0 : 1);
            // 2 cạnh ngắn đều giáp lô khác, chỉ 1 cạnh dài giáp đường -> cạnh dài đó là mặt tiền (lô quay lưng vào nhau)
            if (!f1 && !f2 && l1 != l2)
            {
                info.FrontLong = true;
                info.Front = l1 ? d[o2] : d[o1];
            }
            else if (f1 && !f2) info.Front = d[s1];
            else if (f2 && !f1) info.Front = d[s2];
            else if (!f1) info.Front = Math.Min(d[s1], d[s2]);
            // 2 cạnh ngắn cùng lộ ra ngoài: chỉ lô bị KẸP giữa 2 lô ở cả 2 cạnh bên (lô quạt đầu hồi)
            // mới lấy cạnh rộng hơn; lô góc (1 cạnh bên giáp đường) giữ cạnh ngắn hơn như bản LISP
            else info.Front = l1 && l2 ? Math.Max(d[s1], d[s2]) : Math.Min(d[s1], d[s2]);

            // lô quạt: 1 cặp cạnh đối cùng lộ, cặp kia cùng giáp lô khác, cạnh ngoài rộng hơn hẳn cạnh trong (lô thẳng giữa dãy không tính).
            // Xét cả 2 cặp vì lô quạt sâu có cạnh bên xấp xỉ cạnh trong + ngoài
            double? Fan(double a, double b) => Math.Max(a, b) >= 1.2 * Math.Min(a, b) ? Math.Min(a, b) : (double?)null;
            double Spread(int p, int q)
            {
                P2 u = cp[(p + 1) % 4] - cp[p], w = cp[(q + 1) % 4] - cp[q];
                return Math.Asin(Math.Min(1.0, Math.Abs(G.Crs(u, w)) / Math.Max(1e-12, d[p] * d[q])));
            }
            if (f1 && f2 && l1 && l2) { info.FanInner = Fan(d[s1], d[s2]); info.FanTurn = Spread(o1, o2); }
            else if (!f1 && !f2 && !l1 && !l2) { info.FanInner = Fan(d[o1], d[o2]); info.FanTurn = Spread(s1, s2); }
            return info;
        }

        // Lô có đủ 4 cạnh và >= 20 m2 mới là lô đất (m2: diện tích theo mét)
        public static bool ValidLot(List<Vtx> vs, double m2)
        {
            var sv = G.Simplify(vs);
            if (!sv.Any(v => Math.Abs(v.B) > 1e-6))
            {
                int m = sv.Count, kept = 0;
                for (int i = 0; i < m; i++)
                {
                    P2 p0 = sv[(i + m - 1) % m].P, p1 = sv[i].P, p2 = sv[(i + 1) % m].P;
                    if (Math.Abs(G.AngDiff(G.Ang(p1, p2), G.Ang(p0, p1))) > 0.035) kept++;
                }
                if (kept < 4) return false;
            }
            else if (sv.Count < 4) return false;
            return m2 >= 20.0;
        }

        const double UTurnDeg = 120.0;

        // Lô cong trên ĐƯỜNG CONG / Ở GÓC: lô quạt có cạnh trong 8..12m -> mặt tiền là cạnh trong (SONG LẬP).
        // Cụm từ 3 lô quạt liền nhau quay từ 120 độ là nút quay đầu -> giữ cách đo cạnh ngoài (ĐƠN LẬP)
        public static bool[] CornerFans(List<SideInfo> sides, HashSet<int>[] nbs, double fac, double ktol) =>
            FanGroups(sides, nbs, fac, ktol, out _);

        // Lô quạt thuộc nút quay đầu
        public static bool[] UTurnFans(List<SideInfo> sides, HashSet<int>[] nbs, double fac = 1.0)
        {
            FanGroups(sides, nbs, fac, 0.0, out var ut);
            return ut;
        }

        // bán kính cong lớn nhất (m) của nút quay đầu: vòng quay xe thật ~ 12-13m tính tới chỉ giới lô;
        // đường cong thường (lô loe sau nhà) bán kính lớn hơn -> không phải quay đầu
        const double UTurnMaxR = 16.0;

        static bool[] FanGroups(List<SideInfo> sides, HashSet<int>[] nbs, double fac, double ktol, out bool[] uTurn)
        {
            int n = sides.Count;
            var res = new bool[n];
            uTurn = new bool[n];
            var seen = new bool[n];
            for (int i = 0; i < n; i++)
            {
                if (seen[i] || !sides[i].FanInner.HasValue) continue;
                var comp = new List<int>();
                var st = new Stack<int>();
                st.Push(i);
                seen[i] = true;
                while (st.Count > 0)
                {
                    int c = st.Pop();
                    comp.Add(c);
                    foreach (var k in nbs[c])
                        if (!seen[k] && sides[k].FanInner.HasValue) { seen[k] = true; st.Push(k); }
                }
                // từ 3 lô trở lên mới là quay đầu: góc nhọn chỉ có 2 lô cong vẫn có thể quay quá 120 độ
                // và cong gắt: bán kính = tổng cạnh trong / tổng góc xòe nhỏ (đường cong dài bán kính lớn thì vẫn là dãy lô thường)
                double turn = comp.Sum(c => sides[c].FanTurn);
                double rad = turn > 1e-9 ? comp.Sum(c => sides[c].FanInner.Value) * fac / turn : double.PositiveInfinity;
                if (comp.Count >= 3 && turn >= UTurnDeg * Math.PI / 180.0 && rad <= UTurnMaxR)
                {
                    foreach (var c in comp) uTurn[c] = true;
                    continue;
                }
                foreach (var c in comp)
                {
                    double w = sides[c].FanInner.Value * fac;
                    res[c] = w >= 8.0 - ktol && w < 12.0 - ktol;
                }
            }
            return res;
        }

        // Lô quạt không đủ đúng 4 góc (cạnh ngoài có điểm gãy, đoạn thừa rất ngắn): nhận theo 2 cạnh bên giáp lô khác,
        // nối với nhau phía trong bằng 1 cạnh duy nhất; cạnh trong hẹp hơn hẳn cạnh ngoài
        static void LooseFan(List<Vtx> sv, List<List<P2>> nb, double tl, SideInfo info)
        {
            if (nb == null || nb.Count < 2) return;
            int n = sv.Count;
            var ed = Enumerable.Range(0, n).Select(i => (P: sv[i].P, Q: sv[(i + 1) % n].P, B: sv[i].B)).ToList();
            double per = ed.Sum(e => G.Dist(e.P, e.Q));
            ed = ed.Where(e => G.Dist(e.P, e.Q) >= 0.015 * per).ToList();      // bỏ đoạn thừa rất ngắn
            int m = ed.Count;
            if (m < 4) return;
            var sh = ed.Select(e => Math.Abs(e.B) <= 1e-6 && nb.Any(pl => DistToPoly((e.P + e.Q) * 0.5, pl) <= tl)).ToList();
            // chia vòng cạnh thành các đoạn liên tiếp cùng loại, bắt đầu ngay sau chỗ chuyển sang cạnh giáp lô
            int st = Enumerable.Range(0, m).FirstOrDefault(i => sh[i] && !sh[(i + m - 1) % m]);
            if (!sh[st]) return;
            var runs = new List<List<int>>();
            for (int k = 0; k < m; k++)
            {
                int i = (st + k) % m;
                if (runs.Count == 0 || sh[runs[runs.Count - 1][0]] != sh[i]) runs.Add(new List<int>());
                runs[runs.Count - 1].Add(i);
            }
            if (runs.Count != 4) return;                                       // giáp - lộ - giáp - lộ
            P2 a0 = ed[runs[0][0]].P, a1 = ed[runs[0].Last()].Q, b0 = ed[runs[2][0]].P, b1 = ed[runs[2].Last()].Q;
            double c1 = G.Dist(a1, b0), c2 = G.Dist(b1, a0);
            var innerRun = c1 <= c2 ? runs[1] : runs[3];
            double inner = Math.Min(c1, c2), outer = Math.Max(c1, c2);
            if (innerRun.Count != 1 || outer < 1.2 * inner) return;
            double la = G.Dist(a0, a1), lb = G.Dist(b0, b1);
            info.FanInner = inner;
            info.FanTurn = Math.Asin(Math.Min(1.0, Math.Abs(G.Crs(a1 - a0, b1 - b0)) / Math.Max(1e-12, la * lb)));
        }

        // Đo lô góc / lô đầu dãy: depth = cạnh bên chung với lô cùng dãy (không có lô cùng dãy: cạnh dài nhất);
        // gap = khoảng cách NGẮN NHẤT từ cạnh đó tới cạnh bên đối diện (cạnh không kề, gần song song nhất là cạnh dài nhất)
        public static (double depth, double gap) EndDims(List<Vtx> vs, IEnumerable<List<P2>> rowNeigh, double tl) =>
            EndDims(vs, rowNeigh, tl, out _);

        // shared: chiều dài các cạnh THẲNG chung với lô cùng dãy (chiều sâu thật của lô trong dãy; rỗng = không có)
        public static (double depth, double gap) EndDims(List<Vtx> vs, IEnumerable<List<P2>> rowNeigh, double tl, out List<double> shared)
        {
            shared = new List<double>();
            var sv = G.Simplify(vs);
            int m = sv.Count;
            // gộp đỉnh gần thẳng hàng trên đoạn thẳng
            var keep = new List<Vtx>();
            for (int i = 0; i < m; i++)
            {
                Vtx pv = sv[(i + m - 1) % m], cv = sv[i], nv = sv[(i + 1) % m];
                bool straight = Math.Abs(pv.B) <= 1e-6 && Math.Abs(cv.B) <= 1e-6
                                && Math.Abs(G.AngDiff(G.Ang(cv.P, nv.P), G.Ang(pv.P, cv.P))) <= 0.035;
                if (!straight) keep.Add(cv);
            }
            int n = keep.Count;
            if (n < 3) return (0.0, 0.0);
            var ed = Enumerable.Range(0, n).Select(i => (P: keep[i].P, Q: keep[(i + 1) % n].P)).ToList();
            var len = ed.Select(e => G.Dist(e.P, e.Q)).ToList();
            var nb = rowNeigh?.ToList() ?? new List<List<P2>>();
            bool Shared((P2 P, P2 Q) e) => new[] { 0.25, 0.5, 0.75 }.Any(u =>
                nb.Any(pl => DistToPoly(e.P + (e.Q - e.P) * u, pl) <= tl));
            int ia = -1;
            for (int i = 0; i < n; i++)
            {
                if (!Shared(ed[i])) continue;
                if (Math.Abs(keep[i].B) <= 1e-6) shared.Add(len[i]);
                if (ia < 0 || len[i] > len[ia]) ia = i;
            }
            if (ia < 0) ia = len.IndexOf(len.Max());
            // cạnh bên đối diện: ưu tiên cạnh lệch <= 30 độ
            int ib = -1;
            bool first = true;
            foreach (var par in new[] { true, false })
            {
                for (int i = 0; i < n; i++)
                {
                    if (i == ia || i == (ia + 1) % n || i == (ia + n - 1) % n) continue;
                    double sn = Math.Abs(G.Crs(ed[ia].Q - ed[ia].P, ed[i].Q - ed[i].P)) / Math.Max(1e-12, len[ia] * len[i]);
                    if (par && sn > 0.5) continue;
                    if (ib < 0 || len[i] > len[ib]) ib = i;
                }
                if (ib >= 0 || !first) break;
                first = false;
            }
            if (ib < 0) return (len[ia], 0.0);
            double DistSeg(P2 p, P2 a, P2 b) => DistToPoly(p, new List<P2> { a, b });
            double gap = new[]
            {
                DistSeg(ed[ia].P, ed[ib].P, ed[ib].Q), DistSeg(ed[ia].Q, ed[ib].P, ed[ib].Q),
                DistSeg(ed[ib].P, ed[ia].P, ed[ia].Q), DistSeg(ed[ib].Q, ed[ia].P, ed[ia].Q)
            }.Min();
            return (len[ia], gap);
        }

        // Khoảng cách từ điểm tới biên đa giác
        static double DistToPoly(P2 p, List<P2> pl)
        {
            double best = double.MaxValue;
            for (int i = 0; i < pl.Count; i++)
            {
                P2 a = pl[i], b = pl[(i + 1) % pl.Count], ab = b - a;
                double l2 = G.Dot(ab, ab);
                double t = l2 > 1e-18 ? Math.Max(0.0, Math.Min(1.0, G.Dot(p - a, ab) / l2)) : 0.0;
                best = Math.Min(best, G.Dist(p, a + ab * t));
            }
            return best;
        }

        const double MaxDepth8 = 16.0;
        // mặt tiền lô rộng được tính vào mẫu LK rộng 5m cùng chiều sâu
        static readonly double[] WideFronts = { 7.0, 8.0, 9.0 };

        // Mẫu LK rộng 5m, sâu tới 16m: lô mặt tiền 8m cùng chiều sâu được tính vào mẫu này
        static bool IsLk5(LotType tp) => tp.Group == 0 && tp.Kind == "R" && tp.W == 5.0 && tp.L <= MaxDepth8;

        // Các loại khớp với lô, xếp từ khớp nhất. dm (m): R (rộng dài), V (a b vát); ar: diện tích m2
        public static List<(int k, double sc)> Cands(Shape sh, double[] dm, double ar, List<LotType> types, double ktol, double atol)
        {
            var res = new List<(int k, double sc)>();
            for (int k = 0; k < types.Count; k++)
            {
                var tp = types[k];
                if (sh.Kind == "R" && tp.Kind == "R")
                {
                    double w = Math.Min(dm[0], dm[1]), l = Math.Max(dm[0], dm[1]);
                    // khớp khi đủ 2 điều kiện: kích thước lệch <= ktol VÀ diện tích lệch <= atol %
                    if (Math.Abs(w - tp.W) <= ktol && Math.Abs(l - tp.L) <= ktol
                        && Math.Abs(ar - tp.W * tp.L) <= 0.01 * atol * tp.W * tp.L)
                        res.Add((k, Math.Abs(w - tp.W) + Math.Abs(l - tp.L)));
                    // lô mặt tiền 7m / 8m / 9m, sâu đúng bằng mẫu LK rộng 5m -> tính là mẫu đó (7x14, 8x14, 9x14 = LK 5x14)
                    // (cộng 0.001: nếu danh sách mẫu có sẵn 7x14 / 8x14 / 9x14 thì ưu tiên mẫu đó)
                    else if (IsLk5(tp))
                        foreach (var fw in WideFronts)
                            if (Math.Abs(w - fw) <= ktol && Math.Abs(l - tp.L) <= ktol
                                && Math.Abs(ar - fw * tp.L) <= 0.01 * atol * fw * tp.L)
                            {
                                res.Add((k, Math.Abs(w - fw) + Math.Abs(l - tp.L) + 0.001));
                                break;
                            }
                }
                else if (sh.Kind == "V" && tp.Kind == "R")
                {
                    // lô chữ nhật bị cắt 1 góc NHỎ (vd 8x20 vát 3x2 = 157m2): khung bao khớp mẫu điển hình và diện tích vẫn
                    // trong sai số -> tính là mẫu đó (vd lô SL đứng cạnh lô SL 8x20 -> SL 8x20). Mẫu vát góc PL2 khớp được thì ưu tiên hơn
                    // (áp cho mọi mẫu: 8x20, 9x20... ; phần góc cắt đi <= 2,5% diện tích mẫu, hoặc sai số diện tích nếu lớn hơn)
                    double w = Math.Min(dm[0], dm[1]), l = Math.Max(dm[0], dm[1]);
                    if (Math.Abs(w - tp.W) <= ktol && Math.Abs(l - tp.L) <= ktol
                        && Math.Abs(ar - tp.W * tp.L) <= 0.01 * Math.Max(atol, 2.5) * tp.W * tp.L)
                        res.Add((k, Math.Abs(w - tp.W) + Math.Abs(l - tp.L) + 0.5));
                }
                else if (sh.Kind == "V" && tp.Kind == "V")
                {
                    // lô góc vát (Bảng 1): W = cả bề rộng tính chân vát, D = chiều sâu, V = chân vát; thử cả 2 chiều W x D
                    double mn = tp.Fronts.Min(), mx = tp.Fronts.Max(), dv = VatDiff(tp.Vats, dm[2]);
                    double? best = null;
                    if (dv <= 1.0)
                        foreach (var o in new[] { (dm[0], dm[1]), (dm[1], dm[0]) })
                        {
                            double fw = o.Item1;
                            if (Math.Abs(o.Item2 - tp.Depth) <= ktol && fw >= mn - ktol && fw <= mx + ktol)
                            {
                                double sc = Math.Abs(o.Item2 - tp.Depth) + tp.Fronts.Min(x => Math.Abs(fw - x))
                                            + 0.1 * dv;
                                if (best == null || sc < best) best = sc;
                            }
                        }
                    if (best.HasValue) res.Add((k, best.Value));
                }
            }
            return res.OrderBy(c => c.sc).ToList();
        }

        // KHUNG CHỮ NHẬT TRONG LÔ (lô hình thang vuông, lô góc có cạnh cong / cạnh xiên): cạnh THẲNG có 2 đầu vuông góc
        // x đoạn NGẮN hơn trong 2 cạnh kề (đo vuông góc với cạnh đó). Vd lô 18 | 8,1 | xiên | cong -> 8,1 x 18 ;
        // hình thang 5 | 14 | 12 -> 5 x 12. Trả về các cặp (rộng, dài) theo đơn vị bản vẽ
        public static List<(double w, double l)> RectIn(List<Vtx> vs, double xg)
        {
            var res = new List<(double, double)>();
            var sv = G.Simplify(vs);
            int n = sv.Count;
            var cs = Corners(sv);
            int m = cs.Count;
            if (m < 4) return res;
            double tolA = Math.Max(xg, 3.0 * Math.PI / 180.0);
            bool Right(int c) => Math.Abs(cs[c].turn - Math.PI / 2.0) <= tolA;
            for (int c = 0; c < m; c++)
            {
                int c1 = (c + 1) % m;
                if (!Right(c) || !Right(c1)) continue;
                P2 a = sv[cs[c].i].P, b = sv[cs[c1].i].P;
                double le = G.Dist(a, b), path = 0.0;
                bool straight = true;
                for (int j = cs[c].i; j != cs[c1].i; j = (j + 1) % n)
                {
                    if (Math.Abs(sv[j].B) > 1e-6) { straight = false; break; }
                    path += G.Dist(sv[j].P, sv[(j + 1) % n].P);
                }
                if (!straight || le < 1e-9 || path > 1.005 * le) continue;
                var nrm = new P2(-(b.Y - a.Y) / le, (b.X - a.X) / le);
                P2 pPrev = sv[cs[(c + m - 1) % m].i].P, pNext = sv[cs[(c1 + 1) % m].i].P;
                double w = Math.Min(Math.Abs(G.Dot(pPrev - a, nrm)), Math.Abs(G.Dot(pNext - b, nrm)));
                if (w < 1e-9) continue;
                res.Add((Math.Min(le, w), Math.Max(le, w)));
            }
            return res;
        }

        // Mẫu điển hình khớp KHUNG CHỮ NHẬT TRONG LÔ: rộng, dài lệch <= ktol ; diện tích lô (m2) không nhỏ hơn khung
        // và không quá 1,5 lần mẫu. rects: đơn vị bản vẽ, fac: đổi ra m
        public static List<(int k, double sc)> RinCands(List<(double w, double l)> rects, double fac, double ar, List<LotType> types, double ktol)
        {
            var res = new List<(int k, double sc)>();
            if (rects == null || rects.Count == 0) return res;
            for (int k = 0; k < types.Count; k++)
            {
                var tp = types[k];
                if (tp.Kind != "R") continue;
                double best = double.MaxValue;
                foreach (var r in rects)
                {
                    double w = r.w * fac, l = r.l * fac;
                    if (Math.Abs(w - tp.W) > ktol || Math.Abs(l - tp.L) > ktol) continue;
                    if (ar < 0.98 * w * l || ar > 1.5 * tp.W * tp.L) continue;
                    best = Math.Min(best, Math.Abs(w - tp.W) + Math.Abs(l - tp.L));
                }
                if (best < double.MaxValue) res.Add((k, best + 1.0));
            }
            return res.OrderBy(c => c.sc).ToList();
        }

        // ------------------------- DÃY LÔ ---------------------------

        // Chiều dài lô theo hướng a: gần trục dài -> dài, ngược lại -> rộng
        static double ExtAlong(Dims dm, double a)
        {
            double d = Math.Abs(a - dm.Ang) % Math.PI;
            if (d > Math.PI / 2.0) d = Math.PI - d;
            return d < Math.PI / 4.0 ? dm.L : dm.W;
        }

        // Chiều sâu 2 lô (dọc cạnh chung) lệch <= 25%
        static bool SameDepth(Dims di, Dims dj, double a)
        {
            double ei = ExtAlong(di, a), ej = ExtAlong(dj, a);
            return Math.Min(ei, ej) / Math.Max(Math.Max(ei, ej), 1e-9) >= 0.75;
        }

        // Chia dãy lô: 2 lô cùng dãy khi chung CẠNH BÊN (song song trục dài của lô)
        // -> số hiệu dãy của từng lô; side = các cặp lô cùng dãy
        public static int[] Rows(int n, List<Dims> dims, List<Adj> adj, out List<(int i, int j)> side)
        {
            var sums = new Dictionary<(int, int), double>();
            var order = new List<(int, int)>();
            foreach (var a in adj)
            {
                Dims di = dims[a.I], dj = dims[a.J];
                var rf = di.L / Math.Max(1e-9, di.W) >= dj.L / Math.Max(1e-9, dj.W) ? di : dj;
                double d = Math.Abs(a.Ang - rf.Ang) % Math.PI;
                if (d > Math.PI / 2.0) d = Math.PI - d;
                if (d < Math.PI / 6.0 && SameDepth(di, dj, a.Ang))
                {
                    var key = (a.I, a.J);
                    if (sums.ContainsKey(key)) sums[key] += a.Len;
                    else { sums[key] = a.Len; order.Add(key); }
                }
            }
            side = order.Where(key => sums[key] >= 0.25 * Math.Min(dims[key.Item1].L, dims[key.Item2].L)).ToList();
            // nhóm liên thông
            var nb = Neighbors(side);
            var comp = Enumerable.Repeat(-1, n).ToArray();
            int cid = 0;
            for (int i = 0; i < n; i++)
            {
                if (comp[i] >= 0) continue;
                var q = new Stack<int>();
                q.Push(i);
                comp[i] = cid;
                while (q.Count > 0)
                {
                    int cur = q.Pop();
                    if (nb.TryGetValue(cur, out var ns))
                        foreach (var x in ns)
                            if (comp[x] < 0) { comp[x] = cid; q.Push(x); }
                }
                cid++;
            }
            return comp;
        }

        public static Dictionary<int, List<int>> Neighbors(List<(int i, int j)> pairs)
        {
            var nb = new Dictionary<int, List<int>>();
            void Push(int k, int v)
            {
                if (!nb.TryGetValue(k, out var l)) nb[k] = l = new List<int>();
                l.Insert(0, v);
            }
            foreach (var p in pairs) { Push(p.i, p.j); Push(p.j, p.i); }
            return nb;
        }

        public static List<List<int>> RowGroups(int[] comp) =>
            Enumerable.Range(0, comp.Length).GroupBy(i => comp[i]).Select(g => g.ToList()).ToList();

        // Nhóm theo số lô trong dãy (hoặc nhóm ép trong hộp thoại): 1 lô DL, 2 lô SL, 3+ LK
        static int NRule(int nr, int nhom)
        {
            if (nhom == 1) return 0;
            if (nhom == 2) return 2;
            if (nhom == 3) return 3;
            if (nr == 1) return 3;
            if (nr == 2) return 2;
            return 0;
        }

        static List<int> GrpsOf(List<(int k, double sc)> cl, List<LotType> types) =>
            cl.Select(c => types[c.k].Group).Distinct().ToList();

        // XẾP LOẠI từng lô -> vị trí loại trong types
        //  - lô khớp đúng 1 nhóm mẫu -> mẫu đó
        //  - lô khớp mẫu ở nhiều nhóm -> nhóm đa số trong dãy, không có thì theo số lô trong dãy
        //  - lô không khớp / không vuông / cong / nhọn -> "ngoài chuẩn hóa" của nhóm
        //  - lô LỚN kiểu biệt thự, hoặc MẶT TIỀN >= 9m và sâu >= 16m -> SL / DL ngoài chuẩn hóa
        //  - lô xẻ khe 8m -> tính vào loại điển hình của lô liền kề bên cạnh
        public static int[] Decide(List<Shape> shs, List<List<(int k, double sc)>> cnds, double[] wid, int[] nrs,
                                   List<List<int>> rowsL, List<LotType> types, int nhom, double ktol, bool[] big,
                                   double[] fro, double[] dep, List<(int i, int j)> side,
                                   bool[] corner, HashSet<int>[] nbAll, double[] area, bool[] cornerFan, bool[] uTurn, bool[] four,
                                   double[] depA, double[] gap, double[] waterD, List<Adj> adj, double[] axis,
                                   bool[] fanAny = null, bool[] mom = null, List<List<(int k, double sc)>> rin = null,
                                   double[] nar = null, double fac = 1.0, List<double>[] shSide = null, bool[] cong = null)
        {
            int n = shs.Count;
            cnds = cnds.ToList();       // bản sao: luật khung chữ nhật trong lô thêm ứng viên cho lô
            OddSl = 0;
            NoDlDep = 0;
            NLoe = 0;
            NLkGoc = 0;
            NSlPair = 0;
            // lô khớp mẫu ĐẦU MỎM: luôn là "ĐL chuẩn hóa đầu mỏm", các luật đổi nhóm không đụng tới
            int momPos = TPos(MomKey, types) ?? -1;
            bool IsMom(int i) => momPos >= 0 && (mom?[i] ?? false);
            // LÔ GÓC CONG TO (người dùng 01/12, KHU 3: lô 9,5 | 20 | cong R ~24m, 347m2 ở góc giữa lô ĐL khác 377m2 và dãy
            // LK 8x20 -> ĐƠN LẬP, như cặp lô góc R20 ~380m2 đều là ĐL): lô quạt ở góc HOẶC lô có cạnh cong (cạnh cong sát mặt
            // nước thì không nhận ra là lô quạt), hình không vuông, diện tích >= 1,5 lần mẫu SL lớn nhất cùng chiều sâu
            // -> ĐƠN LẬP ngoài chuẩn hóa: không lấy cạnh trong làm mặt tiền (lô quạt góc cỡ thường vẫn là SL), không theo dãy
            // liền kề (lô góc dãy LK), không đổi về SL theo lô bên cạnh / dãy đối lưng / dãy SL lẻ. Vẫn giữ luật biệt thự sâu 18 / 20m.
            NBigFan = 0;
            var slR0 = types.Where(t => t.Group == 2 && t.Kind == "R").ToList();
            double dTol0 = Math.Max(ktol, 0.6);
            var bigFan = new bool[n];
            if (nhom == 0 && area != null && slR0.Count > 0)
                for (int i = 0; i < n; i++)
                {
                    if (shs[i].Kind != "X" || IsMom(i) || uTurn[i] || !(cornerFan[i] || (fanAny?[i] ?? false) || (cong?[i] ?? false))) continue;
                    if (nbAll != null && nbAll[i].Any(IsMom)) continue;
                    var ds = shSide?[i] != null && shSide[i].Count > 0 ? shSide[i] : new List<double> { depA[i] };
                    var ms = slR0.Where(s => ds.Any(d => Math.Abs(d - s.L) <= dTol0)).Select(s => s.W * s.L).ToList();
                    double ra = ms.Count > 0 ? ms.Max() : slR0.Max(s => s.W * s.L);
                    bigFan[i] = area[i] >= BigFanK * ra;
                }
            // nhóm đa số trong dãy (chỉ tính lô khớp mẫu của đúng 1 nhóm)
            var rowG = new int?[n];
            foreach (var rw in rowsL)
            {
                var cnt = new Dictionary<int, int>();
                foreach (var i in rw)
                {
                    if (cnds[i] == null || cnds[i].Count == 0) continue;
                    var gs = GrpsOf(cnds[i], types);
                    if (gs.Count == 1) cnt[gs[0]] = cnt.TryGetValue(gs[0], out var c) ? c + 1 : 1;
                }
                int? best = null;
                int bc = 0;
                foreach (var kv in cnt)
                {
                    if (kv.Value > bc) { best = kv.Key; bc = kv.Value; }
                    else if (kv.Value == bc) best = null;
                }
                foreach (var i in rw) rowG[i] = best;
            }

            // lô mặt tiền 8m (8..9m) là SONG LẬP khác: hình không vuông và diện tích lớn hơn lô 8x20,
            // hoặc sâu >= 16m mà dãy không phải liền kề
            bool Sl8(int i) => fro[i] >= 8.0 - ktol && fro[i] < 9.0 - ktol
                               && ((shs[i].Kind == "X" && area != null && area[i] > 8.0 * 20.0 + 0.5)
                                   || (dep[i] >= 16.0 - ktol && rowG[i] != 0));

            var res = new int[n];
            for (int i = 0; i < n; i++)
            {
                var sh = shs[i];
                var cl = cnds[i];
                if (IsMom(i)) { res[i] = momPos; continue; }
                bool outside = sh.Kind == "X" || cl == null || cl.Count == 0;
                int g0 = nhom == 0 && rowG[i].HasValue ? rowG[i].Value : NRule(nrs[i], nhom);
                // DÃY BIỆT THỰ 8x20 (người dùng 01/12, KHU 3: dãy hồng 8x20 và lô góc 12x20 vát 6 cuối dãy là SONG LẬP):
                // lô khớp mẫu CẢ LK và SL (8x20 có trong cả 2 danh sách; LK24 / SL12), sâu 18 / 20m, dãy KHÔNG PHẢI dãy LK
                // (không có lô chỉ khớp 1 nhóm, hoặc đa số là ĐL mà lô không khớp mẫu ĐL - vd dãy 16 lô 8x20 có 1 đầu là
                // lô góc DL07 13x20 vát 6) -> SONG LẬP thay vì LK theo số lô trong dãy (SL = mặt tiền 8 và 9, biệt thự sâu 18 / 20)
                if (nhom == 0 && rowG[i] != 0 && cl != null && dep[i] >= 18.0 - ktol
                    && cl.Any(c => types[c.k].Group == 0) && cl.Any(c => types[c.k].Group == 2)
                    && !(rowG[i] == 3 && cl.Any(c => types[c.k].Group == 3)))
                    g0 = 2;
                // lô lớn (vd 21x14, 21x12) không thuộc mẫu nào -> không thể là liền kề
                if (g0 == 0 && nhom != 1 && big[i] && outside) g0 = nrs[i] == 1 ? 3 : 2;
                // ưu tiên CHIỀU NGANG / MẶT TIỀN: >= 12m -> DL (mọi chiều sâu), 9..12m -> SL (khi sâu >= 16m).
                // Lô góc ngã 3 / ngã 4 (cùng dãy, 1 cạnh dài giáp đường) không lên DL theo luật này.
                if ((g0 == 0 || g0 == 2 || g0 == 3) && nhom == 0 && outside)
                {
                    bool wide = fro[i] >= 12.0 - ktol && !corner[i];
                    if (wide) g0 = 3;
                    else if (fro[i] >= 9.0 - ktol && dep[i] >= 16.0 - ktol) g0 = 2;
                    // mặt tiền 8m: lô không vuông, diện tích lớn hơn 8x20 (hoặc sâu >= 16m, không nằm trong dãy liền kề)
                    // -> SONG LẬP khác
                    else if (Sl8(i)) g0 = 2;
                }
                if (bigFan[i]) g0 = 3;

                if (outside) res[i] = NgPos(g0, types);
                else if (GrpsOf(cl, types).Count == 1) res[i] = cl[0].k;
                else
                {
                    int g1 = NRule(nrs[i], nhom);
                    int pk = cl.FindIndex(c => types[c.k].Group == g0);
                    if (pk < 0) pk = cl.FindIndex(c => types[c.k].Group == g1);
                    res[i] = cl[pk < 0 ? 0 : pk].k;
                }
            }

            // LÔ QUẠT / HÌNH THANG / LÔ GÓC CẠNH CONG đứng cạnh lô MẪU ĐIỂN HÌNH (lô ngoài chuẩn hóa):
            //  1. ĐI THEO LÔ BÊN CẠNH: chung trọn cạnh bên dài bằng chiều sâu mẫu của lô bên cạnh (± ktol), đầu hẹp
            //     từ 85% bề rộng mẫu tới bề rộng mẫu + 1m, diện tích từ 1 tới 1,5 lần mẫu -> cùng mẫu với lô bên cạnh
            //     (vd lô quạt sâu 18, đầu hẹp 8,1, ~200m2 cạnh lô SL 9x18 -> SL 9x18 ; lô 18 x 8,1 cạnh cong cạnh SL 8x18 -> SL 8x18)
            //  2. KHUNG CHỮ NHẬT TRONG LÔ khớp mẫu điển hình CÙNG NHÓM với lô bên cạnh -> mẫu đó (ưu tiên đúng mẫu lô bên cạnh)
            //     (vd hình thang 5 x 14/12 cạnh lô LK 5x14: nhỏ hơn mẫu 5x14 -> LK 5x12)
            // Lặp để lan qua các lô như vậy nằm liền nhau.
            // LÔ CÓ CẠNH CONG (cong[i], khi bật "Lô cạnh cong -> ngoài chuẩn hóa") KHÔNG áp 2 luật này: lô cong luôn
            // ngoài chuẩn hóa (người dùng). TRỪ lô cong nằm CẠNH LÔ ĐẦU MỎM (lô SL bo R22 ~197m2 luôn đứng giữa lô
            // ĐL chuẩn hóa đầu mỏm và lô SL 9x18): được ĐI THEO LÔ BÊN CẠNH (luật 1) -> SL 9x18 chuẩn hóa (người dùng 01/12)
            var shLen = new Dictionary<(int, int), double>();
            if (adj != null)
                foreach (var a in adj)
                {
                    var key = (Math.Min(a.I, a.J), Math.Max(a.I, a.J));
                    shLen[key] = (shLen.TryGetValue(key, out var v0) ? v0 : 0.0) + a.Len * fac;
                }
            double ShLen(int i, int k) => shLen.TryGetValue((Math.Min(i, k), Math.Max(i, k)), out var v1) ? v1 : 0.0;
            int Follow(int i)
            {
                if (nar == null || area == null) return -1;
                int best = -1;
                double bs = double.MaxValue;
                foreach (var k in nbAll[i])
                {
                    var tp = types[res[k]];
                    if (tp.Kind != "R") continue;
                    double sl = ShLen(i, k), ta = tp.W * tp.L;
                    if (Math.Abs(sl - tp.L) > ktol || nar[i] < 0.85 * tp.W || nar[i] > tp.W + 1.0
                        || area[i] < 0.98 * ta || area[i] > 1.5 * ta) continue;
                    if (Math.Abs(sl - tp.L) < bs) { bs = Math.Abs(sl - tp.L); best = res[k]; }
                }
                return best;
            }
            var rinSet = new HashSet<int>();
            if (nbAll != null)
                for (bool changed = true; changed;)
                {
                    changed = false;
                    for (int i = 0; i < n; i++)
                    {
                        bool cg = cong?[i] ?? false;
                        if (IsMom(i) || bigFan[i] || rinSet.Contains(i) || types[res[i]].Kind != "NG" || (cg && !nbAll[i].Any(IsMom))) continue;
                        int fk = Follow(i);
                        if (fk >= 0)
                        {
                            res[i] = fk;
                            cnds[i] = new List<(int k, double sc)> { (fk, 1.0) }.Concat(rin?[i] ?? new List<(int k, double sc)>()).ToList();
                            rinSet.Add(i);
                            changed = true;
                            continue;
                        }
                        if (cg || rin == null || rin[i] == null || rin[i].Count == 0) continue;
                        var nk = nbAll[i].Where(k => types[res[k]].Kind == "R").ToList();
                        if (nk.Count == 0) continue;
                        int pk = rin[i].FindIndex(c => nk.Any(k => res[k] == c.k));
                        if (pk < 0) pk = rin[i].FindIndex(c => nk.Any(k => types[res[k]].Group == types[c.k].Group));
                        if (pk < 0) continue;
                        res[i] = rin[i][pk].k;
                        cnds[i] = rin[i];
                        rinSet.Add(i);
                        changed = true;
                    }
                }

            // lô xẻ khe 8m
            var nb = Neighbors(side);
            List<int> Nb(int k) => nb.TryGetValue(k, out var l) ? l : new List<int>();
            bool Is8(int k) => shs[k].Kind == "R" && Math.Abs(wid[k] - 8.0) <= ktol;
            bool Narrow(int k) => wid[k] < 8.0 - ktol;
            // lô 8m đã tính theo chiều sâu của chính nó (8x14 = LK 5x14): giữ nguyên, không đổi theo lô bên cạnh
            bool Own8(int k) => Is8(k) && cnds[k] != null && cnds[k].Any(c => IsLk5(types[c.k]));
            // lô 7m / 9m chỉ tính vào mẫu LK 5m cùng chiều sâu khi ĐỨNG MỘT MÌNH (2 bên cùng dãy không có lô cùng bề rộng);
            // dãy có nhiều lô 7m (hoặc 9m) liền nhau -> bỏ cách tính này (lấy mẫu khớp khác, không có -> ngoài chuẩn hóa)
            bool IsW(int k, double f) => shs[k].Kind == "R" && Math.Abs(wid[k] - f) <= ktol;
            foreach (var f in new[] { 7.0, 9.0 })
                for (int i = 0; i < n; i++)
                {
                    if (!IsW(i, f) || !IsLk5(types[res[i]]) || !Nb(i).Any(k => IsW(k, f))) continue;
                    int alt = cnds[i]?.FindIndex(c => !IsLk5(types[c.k])) ?? -1;
                    res[i] = alt >= 0 ? cnds[i][alt].k : NgPos(types[res[i]].Group, types);
                }
            // lô 7m / 8m / 9m đã tính vào mẫu LK 5m cùng chiều sâu: không đổi sang ĐL theo diện tích
            bool OwnWide(int k) => shs[k].Kind == "R" && WideFronts.Any(f => Math.Abs(wid[k] - f) <= ktol)
                                   && IsLk5(types[res[k]]);
            var xl = new HashSet<int>();
            for (int i = 0; i < n; i++)
            {
                if (!Is8(i)) continue;
                var ns = Nb(i);
                var ps = ns.Where(Is8).ToList();
                if (ps.Count == 1)
                {
                    // cặp 2 lô 8m cạnh nhau, mỗi bên ngoài là lô hẹp hơn 8m
                    int j = ps[0];
                    if (ns.Any(k => k != j && Narrow(k)) && Nb(j).Any(k => k != i && Narrow(k))) xl.Add(i);
                }
                else if (ps.Count == 0)
                {
                    // lô 8m đứng một mình kẹp giữa lô hẹp, hoặc lô 8m nông (< 16m) làm đệm
                    if ((ns.Count >= 1 && ns.All(Narrow)) || (dep[i] < 16.0 - ktol && ns.Any(Narrow))) xl.Add(i);
                }
            }
            // lô xẻ khe -> loại điển hình phổ biến nhất của các lô liền kề (hẹp) bên cạnh
            var fin = (int[])res.Clone();
            foreach (var i in xl)
            {
                if (Own8(i)) continue;
                var cnt = new List<(int pos, int c)>();
                foreach (var k in Nb(i))
                {
                    if (xl.Contains(k) || !Narrow(k) || types[res[k]].Kind != "R") continue;
                    int idx = cnt.FindIndex(x => x.pos == res[k]);
                    if (idx >= 0) cnt[idx] = (res[k], cnt[idx].c + 1);
                    else cnt.Add((res[k], 1));
                }
                int bc = 0;
                foreach (var x in cnt)
                    if (x.c > bc) { fin[i] = x.pos; bc = x.c; }
            }

            // lô đã KHỚP MẪU chuẩn hóa (mẫu điển hình / biến thể vát góc) mà luật đổi nhóm không tìm được mẫu khớp ở
            // nhóm mới -> giữ nguyên mẫu đang khớp, không đẩy ra "ngoài chuẩn hóa"
            // (chỉ áp cho biến thể VÁT GÓC PL2; lô chữ nhật giữ luật cũ: dãy SL lẻ vẫn đổi / đánh dấu ĐL lỗi)
            // lô theo khung chữ nhật trong lô: giữ mẫu như biến thể vát góc
            bool KeepStd(int i, int alt) => (alt < 0 && (types[fin[i]].Kind == "V" || rinSet.Contains(i) && types[fin[i]].Kind == "R"))
                                            || types[fin[i]].Kind == "M";

            // lô ĐƠN LẬP nằm cùng dãy, chung cạnh với lô SONG LẬP -> không thể đơn lập -> SONG LẬP
            // (ưu tiên mẫu SL mà lô khớp, vd biến thể vát góc BTSL; không có -> SL ngoài chuẩn hóa).
            // Lặp tới khi ổn định để lan dọc dãy.
            for (bool changed = true; changed;)
            {
                changed = false;
                for (int i = 0; i < n; i++)
                {
                    if (types[fin[i]].Group != 3 || bigFan[i] || !Nb(i).Any(k => types[fin[k]].Group == 2)) continue;
                    int alt = cnds[i]?.FindIndex(c => types[c.k].Group == 2) ?? -1;
                    if (KeepStd(i, alt)) continue;
                    // chiều ngang >= 12m là ĐƠN LẬP theo luật chiều ngang -> giữ nguyên: lô vuông vức và lô quạt
                    // (không thì 2 lô quạt đối xứng ở góc ra 2 loại). Lô vát góc cuối dãy SL vẫn đi theo dãy.
                    if (fro[i] >= 12.0 - ktol && shs[i].Kind != "V") continue;
                    fin[i] = alt >= 0 ? cnds[i][alt].k : NgPos(2, types);
                    changed = true;
                }
            }

            // VỊ TRÍ QUAY ĐẦU: từ lô đơn lập đầu hồi (hình không vuông, kẹp giữa >= 2 lô) lan ra các lô kề
            // có diện tích LỚN HƠN lô liền kề thường trong dãy (>= 1.25 lần trung vị) -> ĐƠN LẬP.
            // Dừng khi gặp lô cỡ thường; không áp cho lô góc ngã 3 / ngã 4.
            var nearU = new HashSet<int>();     // lô lan ra từ nút quay đầu
            if (nhom == 0 && nbAll != null && area != null)
            {
                var rowOf = new int[n];
                for (int r = 0; r < rowsL.Count; r++) foreach (var i in rowsL[r]) rowOf[i] = r;
                double Median(List<double> v) { v.Sort(); return v.Count == 0 ? 0 : v[v.Count / 2]; }
                double Typical(int k)
                {
                    var row = rowsL[rowOf[k]];
                    var lk = row.Where(j => types[fin[j]].Group == 0).Select(j => area[j]).ToList();
                    return Median(lk.Count > 0 ? lk : row.Select(j => area[j]).ToList());
                }
                var q = new Queue<int>(Enumerable.Range(0, n)
                    .Where(i => types[fin[i]].Group == 3 && shs[i].Kind != "R" && nbAll[i].Count >= 2));
                while (q.Count > 0)
                {
                    int h = q.Dequeue();
                    foreach (var k in nbAll[h])
                    {
                        if (types[fin[k]].Group == 3 || corner[k] || OwnWide(k) || area[k] < 1.25 * Typical(k)) continue;
                        // mặt tiền 9..12m, sâu >= 16m là SONG LẬP theo chiều ngang, dù to hơn lô liền kề cùng dãy
                        if (fro[k] >= 9.0 - ktol && fro[k] < 12.0 - ktol && dep[k] >= 16.0 - ktol) continue;
                        if (Sl8(k)) continue;
                        int alt = cnds[k]?.FindIndex(c => types[c.k].Group == 3) ?? -1;
                        if (KeepStd(k, alt)) continue;
                        fin[k] = alt >= 0 ? cnds[k][alt].k : NgPos(3, types);
                        if (uTurn[h] || nearU.Contains(h)) nearU.Add(k);
                        q.Enqueue(k);
                    }
                }
            }

            // ĐƠN LẬP 4 GÓC PHẢI ĐỦ MẶT TIỀN 12m (trừ lô ở vị trí quay đầu). Không đủ: 9..12m và sâu >= 16m -> SL, còn lại -> LK
            // ĐƠN LẬP KHÁC (ngoài mẫu DL, trừ lô sát nút quay đầu): sâu 18 / 20m, 2 cạnh bên cách nhau ít nhất 13m
            // lô CHỮ NHẬT (4 góc vuông) sâu 18 / 20m, mặt tiền từ 12m -> ĐL ngoài chuẩn hóa (người dùng; không cần 13m)
            bool OtherDlOk(int i) => (cnds[i]?.Any(c => types[c.k].Group == 3) ?? false) || nbAll[i].Any(k => uTurn[k])
                                     || (depA[i] >= 18.0 - ktol && gap[i] >= 13.0 - 0.01)
                                     || (shs[i].Kind == "R" && depA[i] >= 18.0 - ktol && gap[i] >= 12.0 - ktol);
            bool Under12(int i) => nhom == 0 && four[i] && !uTurn[i] && !nearU.Contains(i) && fro[i] < 12.0 - ktol;
            bool NotDl(int i) => Under12(i) || (nhom == 0 && !uTurn[i] && !nearU.Contains(i) && !OtherDlOk(i));
            for (int i = 0; i < n; i++)
            {
                if (types[fin[i]].Group != 3 || bigFan[i] || !NotDl(i)) continue;
                int g = (Math.Max(fro[i], gap[i]) >= 9.0 - ktol && depA[i] >= 16.0 - ktol) || Sl8(i) ? 2 : 0;
                int alt = cnds[i]?.FindIndex(c => types[c.k].Group == g) ?? -1;
                if (KeepStd(i, alt)) continue;
                fin[i] = alt >= 0 ? cnds[i][alt].k : NgPos(g, types);
            }

            // BIỆT THỰ (SONG LẬP và ĐƠN LẬP) CHỈ SÂU 18 / 20m (người dùng, không phân biệt SL / ĐL): lô nằm trong dãy
            // (có cạnh thẳng chung với lô cùng dãy) mà không cạnh chung nào dài 18..20m -> không phải biệt thự -> LIỀN KỀ,
            // kể cả khi khớp hình mẫu SL / ĐL (vd lô góc to của dãy liền kề 20 x 12 khớp mẫu ĐL 12x20 nhưng sâu 12).
            // Không áp cho lô đầu mỏm, lô thuộc nút quay đầu, khi chọn nhóm cố định, lô không có lô cùng dãy bên cạnh.
            double dTol = Math.Max(ktol, 0.6);
            bool DepOk(int i) => nhom != 0 || shSide == null || shSide[i] == null || shSide[i].Count == 0 || uTurn[i]
                                 || IsMom(i) || types[fin[i]].Kind == "M"
                                 || shSide[i].Any(d => d >= 18.0 - dTol && d <= 20.0 + dTol);
            // LÔ GÓC CỦA DÃY LIỀN KỀ (người dùng: "lô góc liền kề để ý chiều sâu"): lô SL / ĐL ở góc (vát góc, góc ngã 3 / ngã 4
            // hoặc đầu dãy) chung cạnh bên với lô LK cùng dãy, cạnh chung dài bằng CHIỀU SÂU lô LK đó -> thuộc dãy liền kề -> LK
            // (vd lô 13x20 vát 6 cuối dãy LK 8x20 khớp mẫu BTDL 20.06.1 -> LK; dãy LK 8x20 cũng sâu 20 nên luật 18/20 không bắt được)
            bool LkCorner(int i) => nhom == 0 && adj != null && !uTurn[i] && !IsMom(i) && !bigFan[i] && types[fin[i]].Kind != "M"
                                    && (shs[i].Kind == "V" || corner[i] || Nb(i).Count == 1)
                                    && Nb(i).Any(k => types[fin[k]].Group <= 1 && depA[k] > 0 && Math.Abs(ShLen(i, k) - depA[k]) <= dTol);
            void DepFix(int i)
            {
                if (types[fin[i]].Group < 2) return;
                bool goc = LkCorner(i);
                if (!goc && DepOk(i)) return;
                int alt = cnds[i]?.FindIndex(c => types[c.k].Group == 0) ?? -1;
                fin[i] = alt >= 0 ? cnds[i][alt].k : NgPos(0, types);
                if (goc) NLkGoc++; else NoDlDep++;
            }
            for (int i = 0; i < n; i++) DepFix(i);

            // 2 DÃY SONG SONG ĐỐI LƯNG: lô tựa lưng vào lô SL của dãy kia thì đi theo dãy kia là SL.
            // backs[i]: các lô dãy khác mà i tựa lưng (cạnh chung vuông góc với trục dài lô kia, dài từ 3m)
            var rowIdx = new int[n];
            for (int r = 0; r < rowsL.Count; r++) foreach (var i in rowsL[r]) rowIdx[i] = r;
            var backs = Enumerable.Range(0, n).Select(_ => new List<int>()).ToArray();
            void AddBack(int i, int k, Adj a)
            {
                double dd = Math.Abs(a.Ang - axis[k]) % Math.PI;
                if (dd > Math.PI / 2.0) dd = Math.PI - dd;
                if (a.Len >= 3.0 && dd >= 70.0 * Math.PI / 180.0) backs[i].Add(k);
            }
            foreach (var a in adj)
                if (rowIdx[a.I] != rowIdx[a.J]) { AddBack(a.I, a.J, a); AddBack(a.J, a.I, a); }
            bool BackedSl(int i) => backs[i].Any(k => types[fin[k]].Group == 2);
            if (nhom == 0)
                for (bool changed = true; changed;)
                {
                    changed = false;
                    for (int i = 0; i < n; i++)
                    {
                        if (types[fin[i]].Group != 3 || types[fin[i]].Kind != "NG" || bigFan[i] || uTurn[i] || nearU.Contains(i)
                            || nbAll[i].Any(k => uTurn[k]) || !BackedSl(i)) continue;
                        int alt = cnds[i]?.FindIndex(c => types[c.k].Group == 2) ?? -1;
                        fin[i] = alt >= 0 ? cnds[i][alt].k : NgPos(2, types);
                        changed = true;
                    }
                }

            // LÔ SONG LẬP LOE (người dùng): lô SL KHÔNG VUÔNG (hình thang, góc bo cong...) cạnh sau loe to, diện tích vượt
            // mẫu SL quá ~20% -> ĐƠN LẬP KHÁC. Mẫu so sánh: mẫu SL lô đang khớp / đi theo; lô SL ngoài chuẩn hóa: mẫu SL lớn nhất
            // cùng chiều sâu (cạnh chung với lô cùng dãy). Vd lô góc 18 | 8,1 | bo R22 = 197m2 > 1,2 x 162 (SL 9x18).
            // Lô chữ nhật giữ SL (mặt tiền 9,5..12m = SL ngoài chuẩn hóa). Giữ SL: lô cạnh lô ĐẦU MỎM (cụm đầu mỏm chuẩn hóa
            // có lô SL 197m2 đi kèm), lô quạt ở góc / nút quay đầu. Đoạn SL lẻ cần lô loe để đủ cặp -> lô loe về lại SL khác
            // (luật SL đi cặp bên dưới).
            var loe = new HashSet<int>();
            if (nhom == 0 && area != null && nbAll != null)
            {
                var slR = types.Where(t => t.Group == 2 && t.Kind == "R").ToList();
                double RefA(int i)
                {
                    var t = types[fin[i]];
                    if (t.Kind == "R") return t.W * t.L;
                    var ds = shSide?[i] != null && shSide[i].Count > 0 ? shSide[i] : new List<double> { depA[i] };
                    var m = slR.Where(s => ds.Any(d => Math.Abs(d - s.L) <= dTol)).Select(s => s.W * s.L).ToList();
                    if (m.Count == 0) m = slR.Select(s => s.W * s.L).ToList();
                    return m.Count > 0 ? m.Max() : 0.0;
                }
                for (int i = 0; i < n; i++)
                {
                    // lô khớp mẫu biến thể vát góc PL2 (BTSL...) giữ mẫu
                    if (types[fin[i]].Group != 2 || types[fin[i]].Kind == "V" || shs[i].Kind == "R" || uTurn[i] || cornerFan[i]
                        || (fanAny?[i] ?? false) || nbAll[i].Any(IsMom)) continue;
                    double ra = RefA(i);
                    if (ra <= 0 || area[i] <= LoeMax * ra) continue;
                    int alt = cnds[i]?.FindIndex(c => types[c.k].Group == 3) ?? -1;
                    fin[i] = alt >= 0 ? cnds[i][alt].k : NgPos(3, types);
                    loe.Add(i);
                }
                NLoe = loe.Count;
            }

            // SONG LẬP ĐI THEO CẶP: xét TỪNG ĐOẠN SL liền nhau trong dãy (lô DL chen giữa chia dãy thành nhiều đoạn).
            // Đoạn LẺ: có lô DL hình tự do ở cuối dãy, kề đoạn -> lô đó về SL cho chẵn;
            // không có -> 1 lô đầu đoạn là ĐƠN LẬP (ưu tiên lô ngoài mẫu, rồi đầu đoạn ít lô phía ngoài hơn để 2 đầu dãy cân nhau).
            // Trong dãy có lô liền kề, đoạn dưới 3 lô (vd 1 lô góc SL) không thuộc luật này.
            if (nhom == 0)
                foreach (var rw in rowsL)
                {
                    if (rw.Count < 2) continue;
                    bool hasLk = rw.Any(i => types[fin[i]].Group < 2);
                    var rwSet = new HashSet<int>(rw);
                    var done = new HashSet<int>();
                    foreach (var st in rw)
                    {
                        if (done.Contains(st) || types[fin[st]].Group != 2) continue;
                        var set = new HashSet<int> { st };
                        var stk = new Stack<int>();
                        stk.Push(st);
                        while (stk.Count > 0)
                            foreach (var k in Nb(stk.Pop()))
                                if (rwSet.Contains(k) && types[fin[k]].Group == 2 && set.Add(k)) stk.Push(k);
                        done.UnionWith(set);
                        if (hasLk && set.Count < 3) continue;
                        // lô hình tự do kề đoạn SL, không giáp lô dãy khác, không thuộc / sát nút quay đầu
                        var free = rw.Where(i => types[fin[i]].Group == 3 && types[fin[i]].Kind != "M" && !rinSet.Contains(i) && !loe.Contains(i) && !bigFan[i] && shs[i].Kind == "X" && Nb(i).Any(set.Contains)
                                                 && nbAll[i].All(rwSet.Contains) && !uTurn[i] && !nbAll[i].Any(k => uTurn[k]))
                                     .OrderBy(i => fro[i]).ToList();
                        void ToSl(int i)
                        {
                            int a2 = cnds[i]?.FindIndex(c => types[c.k].Group == 2) ?? -1;
                            fin[i] = a2 >= 0 ? cnds[i][a2].k : NgPos(2, types);
                        }
                        // đoạn CHẴN có 2 lô tự do ở 2 đầu: cả dãy cùng mặt tiền -> cả 2 về SL
                        if (set.Count % 2 == 0)
                        {
                            if (free.Count == 2) { ToSl(free[0]); ToSl(free[1]); }
                            continue;
                        }
                        var ends = set.Where(i => Nb(i).Count(set.Contains) <= 1).ToList();
                        if (set.Count > 1 && ends.Count != 2) continue;      // dãy phân nhánh / vòng kín: bỏ qua
                        // lô cong ở góc đi cặp với lô SL của dãy bên kia góc: dãy chưa thực sự kết thúc
                        // (mọi lô QUẠT ở góc: 2 lô quạt của 2 dãy gặp nhau tại góc = 1 cặp song lập)
                        if (ends.Any(i => (cornerFan[i] || (fanAny?[i] ?? false))
                                          && nbAll[i].Any(k => !rwSet.Contains(k) && types[fin[k]].Group == 2))) continue;
                        // đoạn LẺ có lô SL LOE (vừa đổi sang ĐL khác) nằm kề đầu đoạn: lô đó là CẶP của lô đầu đoạn
                        // -> về lại SL khác, không để lô đầu đoạn thành "SL lỗi" (người dùng: lô góc 10,2 | 8,9 x 20 vát,
                        // ~240m2 cuối dãy SL 9x20 là SONG LẬP KHÁC). Đoạn chẵn: lô loe giữ ĐL khác như cũ.
                        int lp = rw.Where(i => loe.Contains(i) && types[fin[i]].Group == 3 && Nb(i).Any(set.Contains)
                                               && !uTurn[i] && !nbAll[i].Any(k => uTurn[k]))
                                   .OrderBy(i => area?[i] ?? 0.0).DefaultIfEmpty(-1).First();
                        if (lp >= 0)
                        {
                            fin[lp] = NgPos(2, types);      // to hơn mẫu SL quá 20% -> không phải mẫu -> SL ngoài chuẩn hóa
                            loe.Remove(lp);
                            continue;
                        }
                        // đoạn LẺ có lô tự do -> lô đó về SL cho đủ cặp
                        if (free.Count > 0)
                        {
                            ToSl(free[0]);
                            continue;
                        }
                        int Rank(int i) => (shs[i].Kind != "R" || types[fin[i]].Kind != "R") ? 1 : 0;
                        int Beyond(int i)       // số lô của dãy nằm phía ngoài đầu đoạn i
                        {
                            var seen = new HashSet<int>(set);
                            var q2 = new Stack<int>();
                            q2.Push(i);
                            int c = 0;
                            while (q2.Count > 0)
                                foreach (var k in Nb(q2.Pop()))
                                    if (rwSet.Contains(k) && seen.Add(k)) { c++; q2.Push(k); }
                            return c;
                        }
                        // dãy chẵn ưu tiên hơn điều kiện 13m của đơn lập khác (vd lô vát 11m cuối dãy lẻ -> ĐL);
                        // lô 4 góc mặt tiền dưới 12m không đủ điều kiện ĐL: đổi lô đầu đoạn gần mặt nước nhất sang "ĐL lỗi" để người dùng kiểm tra
                        // lô tựa lưng vào lô SL của dãy đối lưng giữ nguyên SL, không đổi sang ĐL / ĐL lỗi
                        if (ends.All(BackedSl)) continue;
                        // đầu đoạn đang khớp mẫu SL (vd BTSL vát góc) mà không khớp mẫu ĐL nào: không đổi -> giữ mẫu chuẩn hóa
                        bool Lose(int i) => KeepStd(i, cnds[i]?.FindIndex(c => types[c.k].Group == 3) ?? -1);
                        // lô đầu đoạn sâu khác 18 / 20m không làm ĐL được
                        var can = ends.Where(i => !Under12(i) && !BackedSl(i) && !Lose(i) && DepOk(i) && !LkCorner(i)).ToList();
                        if (can.Count == 0)
                        {
                            ends = ends.Where(i => !BackedSl(i) && !Lose(i)).ToList();
                            if (ends.Count == 0) continue;
                            // lô ĐL KHÁC (ngoài chuẩn hóa) kề đoạn cùng dãy - vd lô góc cạnh cong / quạt to, lô loe - là CẶP
                            // của lô đầu đoạn -> về SL khác, không để lô đầu đoạn thành "SL lỗi" (người dùng 01-02/12:
                            // lô song lập bị thống kê ĐL khác làm dãy SL lẻ sinh SL lỗi; SL khác đúng hơn SL lỗi)
                            int dp = rw.Where(i => types[fin[i]].Group == 3 && types[fin[i]].Kind == "NG" && !IsMom(i)
                                                   && Nb(i).Any(set.Contains) && !uTurn[i] && !nearU.Contains(i) && !nbAll[i].Any(k => uTurn[k]))
                                       .OrderBy(i => area?[i] ?? 0.0).DefaultIfEmpty(-1).First();
                            if (dp >= 0)
                            {
                                int a3 = bigFan[dp] ? -1 : cnds[dp]?.FindIndex(c => types[c.k].Group == 2) ?? -1;
                                fin[dp] = a3 >= 0 ? cnds[dp][a3].k : NgPos(2, types);
                                NSlPair++;
                                continue;
                            }
                            // lô đầu đoạn không đủ điều kiện ĐL (mặt tiền < 12m) -> "SL lỗi" (dãy song lập không chẵn, cần kiểm tra)
                            int bad = ends.OrderBy(i => waterD?[i] ?? double.PositiveInfinity).ThenBy(Beyond).First();
                            fin[bad] = TPos(SlLoi, types) ?? NgPos(2, types);
                            OddSl++;
                            continue;
                        }
                        int e = can.OrderByDescending(Rank).ThenBy(Beyond).ThenByDescending(i => area?[i] ?? 0.0).First();
                        int alt = cnds[e]?.FindIndex(c => types[c.k].Group == 3) ?? -1;
                        fin[e] = alt >= 0 ? cnds[e][alt].k : NgPos(3, types);
                    }
                }
            NLoe = loe.Count;       // lô loe về lại SL để đủ cặp không tính
            for (int i = 0; i < n; i++) DepFix(i);      // lô vừa đổi sang ĐL ở các luật sau (dãy SL lẻ, ...)
            for (int i = 0; i < n; i++) if (IsMom(i)) fin[i] = momPos;
            NBigFan = Enumerable.Range(0, n).Count(i => bigFan[i] && types[fin[i]].Group == 3);
            return fin;
        }
    }
}
