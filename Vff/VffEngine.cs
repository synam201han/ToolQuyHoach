using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;

namespace ToolQuyHoach.Vff
{
    internal enum VffMode { Vat = 0, Bo = 1, VatBo = 2 }

    // Xử lý 1 lần quét khung: tìm góc (giao 2 đối tượng / đỉnh polyline) rồi vát hoặc bo tròn, trim về cạnh tương ứng
    internal sealed class VffEngine
    {
        const int MaxCorners = 4;
        const double Eps = 1e-6;

        // Góc: IsP = giao 2 đối tượng, ngược lại = đỉnh polyline (E1 = E2)
        sealed class Corner
        {
            public bool IsP;
            public ObjectId E1, E2;
            public V2 P;
            public double S1, S2, Sc;
        }

        // Điểm mốc trên 1 đối tượng; T = điểm trim (không giữ, không bỏ khoảng nào)
        sealed class Item
        {
            public int Id;
            public double S;
            public bool T;
        }

        sealed class TabRow
        {
            public ObjectId En;
            public List<Item> Items = new List<Item>();
        }

        sealed class Ref
        {
            public Seg Sg;
            public V2 Kv;
            public int Sgn;
            public string Lay;
        }

        // Khe vát / bo tại đỉnh polyline
        sealed class Gap
        {
            public double S, A, B, Bu;
        }

        // Khoảng giữ lại trên đối tượng; Eb = khe cuối khi polyline vẫn kín
        sealed class Keep
        {
            public double A, B;
            public Gap Eb;
            public List<Gap> Gg = new List<Gap>();
        }

        sealed class Fil
        {
            public V2 C, T1, T2;
        }

        readonly Database db;
        readonly Editor ed;
        readonly Matrix3d ucs, wcs2ucs;
        readonly Dictionary<string, List<Chain>> trimCache = new Dictionary<string, List<Chain>>(StringComparer.OrdinalIgnoreCase);
        string lay, layf;
        double rad;
        public bool NoCorner;                           // lần chạy gần nhất không tìm thấy góc nào
        public bool Failed;                             // có góc nhưng không vát / bo được (cạnh quá ngắn...)
        bool qc;                                        // vát theo quy chuẩn: khoảng vát tự chọn theo góc giao
        readonly List<string> qcLog = new List<string>();

        // Kích thước vát góc theo góc giao nhau giữa 2 lộ giới (độ): góc nhọn (< 90) = 8m ; 90 = 4m ; góc tù (> 90) = 2m
        // (người dùng bỏ mức 5m cho 45..<90 và mức 3m cho >90..135)
        public static double QcVat(double deg)
        {
            if (Math.Abs(deg - 90) <= 1.0) return 4;     // 89..91 độ coi là vuông góc
            return deg < 90 ? 8 : 2;
        }

        // góc giữa 2 hướng (độ, 0..180)
        static double Deg(V2 a, V2 b) => Math.Abs(Math.Atan2(V2.Cr(a, b), V2.Dot(a, b))) * 180 / Math.PI;

        public VffEngine(Database db, Editor ed)
        {
            this.db = db;
            this.ed = ed;
            ucs = ed.CurrentUserCoordinateSystem;
            wcs2ucs = ucs.Inverse();
        }

        public static string ModeName(VffMode m) => m == VffMode.Bo ? "BO TRÒN" : m == VffMode.VatBo ? "VÁT + BO" : "VÁT GÓC";

        // lay / layf: layer cạnh vát / cạnh bo (null = mọi layer). p1, p2 theo UCS. Trả về thông báo kết quả
        public string Run(VffMode mode, string lay, string layf, double rad, List<ObjectId> ens, Point3d p1, Point3d p2, double d1, double d2, bool qc = false)
        {
            this.lay = lay;
            this.layf = layf;
            this.rad = rad;
            this.qc = qc;
            qcLog.Clear();
            if (mode != VffMode.VatBo)
                return Run1(ByLayer(ens, mode == VffMode.Bo ? layf : lay), p1, p2, d1, d2, mode);
            if (lay == null || layf == null) return "Chế độ Vát + Bo: hãy chọn cả Layer vát và Layer bo trong hộp thoại (T).";
            if (string.Equals(lay, layf, StringComparison.OrdinalIgnoreCase)) return "Chế độ Vát + Bo: Layer vát và Layer bo phải khác nhau.";
            // lọc 2 nhóm TRƯỚC khi sửa (đối tượng bị vát sẽ được tạo lại)
            List<ObjectId> e1 = ByLayer(ens, lay), e2 = ByLayer(ens, layf);
            string m1 = Run1(e1, p1, p2, d1, d2, VffMode.Vat), m2 = Run1(e2, p1, p2, d1, d2, VffMode.Bo);
            return $"[{lay}] {m1}  |  [{layf}] {m2}";
        }

        List<ObjectId> ByLayer(List<ObjectId> ens, string layer)
        {
            if (layer == null) return ens;
            var res = new List<ObjectId>();
            using (var tr = db.TransactionManager.StartTransaction())
            {
                foreach (var id in ens)
                    if (string.Equals(((Entity)tr.GetObject(id, OpenMode.ForRead)).Layer, layer, StringComparison.OrdinalIgnoreCase)) res.Add(id);
                tr.Commit();
            }
            return res;
        }

        string Run1(List<ObjectId> ens, Point3d p1, Point3d p2, double d1, double d2, VffMode mode)
        {
            trimCache.Clear();
            var w = p1.TransformBy(ucs);
            var pw = InPt ?? new V2(w.X, w.Y);
            using (var tr = db.TransactionManager.StartTransaction())
            {
                var chs = new List<Chain>();
                foreach (var id in ens)
                {
                    var c = Chain.From((Entity)tr.GetObject(id, OpenMode.ForRead));
                    if (c != null) chs.Add(c);
                }
                var cns = FindCorners(chs, p1, p2);
                if (cns.Count == 0) { NoCorner = true; return "Không tìm thấy góc nào trong vùng quét."; }
                cns = cns.OrderBy(c => V2.Dist(c.P, pw)).Take(One ? 1 : MaxCorners).ToList();
                string err = Multi(tr, cns, chs, pw, d1, d2, mode);
                if (err != null) { Failed = true; return $"Không {ModeName(mode)} được: {err}"; }
                tr.Commit();
                return $"Đã {ModeName(mode)} {cns.Count} góc." + (mode != VffMode.Bo && qc && qcLog.Count > 0 ? " Theo quy chuẩn: " + string.Join(" ; ", qcLog) : "");
            }
        }

        // Vùng quét TỰ DO (kéo chuột): đa giác WCS + điểm phía trong góc (WCS). null = khung chữ nhật p1, p2
        internal static List<V2> Lasso;
        internal static V2? InPt;
        // chọn 2 cạnh (như FILLET / CHAMFER): chỉ làm 1 góc gần InPt nhất
        internal static bool One;

        internal static bool InPoly(List<V2> poly, V2 p)
        {
            bool c = false;
            for (int i = 0, j = poly.Count - 1; i < poly.Count; j = i++)
            {
                V2 a = poly[i], b = poly[j];
                if ((a.Y > p.Y) != (b.Y > p.Y) && p.X < (b.X - a.X) * (p.Y - a.Y) / (b.Y - a.Y) + a.X) c = !c;
            }
            return c;
        }

        bool InWin(V2 p, Point3d a, Point3d b)
        {
            var q = new Point3d(p.X, p.Y, 0).TransformBy(wcs2ucs);
            bool inBox = Math.Min(a.X, b.X) - 1e-6 <= q.X && q.X <= Math.Max(a.X, b.X) + 1e-6
                && Math.Min(a.Y, b.Y) - 1e-6 <= q.Y && q.Y <= Math.Max(a.Y, b.Y) + 1e-6;
            return inBox && (Lasso == null || Lasso.Count < 3 || InPoly(Lasso, p));
        }

        List<Corner> FindCorners(List<Chain> chs, Point3d a, Point3d b)
        {
            // khung quét đổi sang WCS
            Box? wbn = null;
            foreach (var c in new[] { a, b, new Point3d(a.X, b.Y, 0), new Point3d(b.X, a.Y, 0) })
            {
                var q = new Point3d(c.X, c.Y, 0).TransformBy(ucs);
                var bx = Box.Of(new V2(q.X, q.Y));
                wbn = wbn == null ? bx : wbn.Value.Add(bx);
            }
            Box wb = wbn.Value;
            var acts = chs.ToDictionary(c => c.En, c => c.Segs.Where(x => Box.Hit(x.Bx, wb, 1e-6) || c.IsEnd(x)).ToList());
            var res = new List<Corner>();

            for (int i = 0; i < chs.Count; i++)
                for (int j = i + 1; j < chs.Count; j++)
                {
                    Chain c1 = chs[i], c2 = chs[j];
                    foreach (var q in Chain.Ints(c1, c2, acts[c1.En], acts[c2.En], true))
                    {
                        if (!InWin(q.P, a, b)) continue;
                        // điểm = mức độ kéo dài (0 = 2 cạnh thật chạm nhau)
                        double sc = c1.Ext(q.S1) + c2.Ext(q.S2);
                        var cn = new Corner { IsP = true, E1 = c1.En, E2 = c2.En, P = q.P, S1 = q.S1, S2 = q.S2, Sc = sc };
                        int old = res.FindLastIndex(o => V2.Dist(o.P, q.P) < Vg.PTol(q.P));
                        if (old < 0) res.Add(cn);
                        // cùng vị trí: giữ cặp cạnh THẬT (ít kéo dài hơn), bỏ cặp nội suy ảo
                        else if (sc < res[old].Sc - 1e-9) res[old] = cn;
                    }
                }

            foreach (var c in chs)
            {
                if (c.Kind != ChainKind.Poly || c.Segs.Count < 2) continue;
                var y = c.Closed ? c.Segs[c.Segs.Count - 1] : null;
                foreach (var x in c.Segs)
                {
                    if (y != null && Box.Hit(x.Bx, wb, 1e-6))
                    {
                        var p = x.Sg.Pt(0);
                        double tol = Vg.PTol(p);
                        if (Math.Abs(V2.Cr(y.Sg.Tan(y.Sg.Len), x.Sg.Tan(0))) > 1e-6 && InWin(p, a, b) && !res.Any(o => V2.Dist(o.P, p) < tol))
                            res.Add(new Corner { E1 = c.En, E2 = c.En, P = p, S1 = x.S0, S2 = x.S0 });
                    }
                    y = x;
                }
            }
            return res;
        }

        static double Pos(double x, double L) => x <= 1e-9 ? x + L : x;

        // Chiều dài 2 phía của điểm mốc id trên chuỗi C
        static (double L, double R) Lr(Chain C, List<Item> items, int id)
        {
            var o = items.OrderBy(x => x.S).ToList();
            int n = o.Count, j = o.FindIndex(x => x.Id == id);
            double s = o[j].S;
            if (C.Closed)
                return (Pos(s - o[(j + n - 1) % n].S, C.Total), Pos(o[(j + 1) % n].S - s, C.Total));
            return (s - (j > 0 ? o[j - 1].S : Math.Min(0, o[0].S)),
                    (j < n - 1 ? o[j + 1].S : Math.Max(C.Total, o[n - 1].S)) - s);
        }

        static int PDir((double L, double R) lr, double k) =>
            lr.L <= 1e-7 ? 1 : lr.R <= 1e-7 ? -1 : k > 1e-9 ? 1 : k < -1e-9 ? -1 : lr.R >= lr.L ? 1 : -1;

        static Ref MkRef(Chain C, double s, V2 kv, V2 cp, V2 ip, double tol) =>
            new Ref { Sg = C.SegAt(s), Kv = kv, Sgn = Vg.Sgn(V2.Dot(kv, cp - ip), tol), Lay = C.Layer };

        static Ref FindRef(string layer, Seg sg, List<Ref> refs)
        {
            var c1 = refs.Where(x => Seg.Para(sg, x.Sg)).ToList();
            return c1.FirstOrDefault(x => string.Equals(x.Lay, layer, StringComparison.OrdinalIgnoreCase)) ?? c1.FirstOrDefault();
        }

        // Độ dài dọc chuỗi để khoảng cách dây cung từ điểm s = d; null nếu không đủ
        static double? Delta(Chain C, double s, int dir, double d, double lim)
        {
            if (d < 1e-9) return 0;
            var ip = C.Pt(s);
            double a = 0, b = d / 8;
            for (int k = 0; V2.Dist(C.Pt(s + dir * b), ip) < d && b < lim && k < 400; k++) { a = b; b += d / 8; }
            if (b > lim) b = lim;
            if (V2.Dist(C.Pt(s + dir * b), ip) < d - 1e-9) return null;
            for (int i = 0; i < 60; i++)
            {
                double m = (a + b) / 2;
                if (V2.Dist(C.Pt(s + dir * m), ip) < d) a = m; else b = m;
            }
            return (a + b) / 2;
        }

        // Các cạnh cùng layer trong không gian hiện hành, để tìm cạnh trim
        List<Chain> TrimCandidates(Transaction tr, string layer)
        {
            if (trimCache.TryGetValue(layer, out var res)) return res;
            res = new List<Chain>();
            var sel = ed.SelectAll(new SelectionFilter(new[] { new TypedValue(0, "LINE,ARC,LWPOLYLINE"), new TypedValue(8, WcEsc(layer)) }));
            if (sel.Status == PromptStatus.OK)
                foreach (var id in sel.Value.GetObjectIds())
                {
                    var e = (Entity)tr.GetObject(id, OpenMode.ForRead);
                    if (e.OwnerId != db.CurrentSpaceId || !Chain.IsFlat(e)) continue;
                    var c = Chain.From(e);
                    if (c != null) res.Add(c);
                }
            trimCache[layer] = res;
            return res;
        }

        // Thoát ký tự đặc biệt trong tên layer cho bộ lọc chọn
        static string WcEsc(string s)
        {
            var b = new StringBuilder();
            foreach (char c in s)
            {
                if ("#@.*?~[]-,`".IndexOf(c) >= 0) b.Append('`');
                b.Append(c);
            }
            return b.ToString();
        }

        // Cạnh tương ứng: đối tượng CÙNG LAYER với cạnh kia của góc, cắt chuỗi C ở phía dir từ s và gần song song với cạnh kia.
        // Không có -> null (cắt hết đầu cạnh như CHAMFER, tránh trim nhầm vào cạnh layer khác)
        double? FindTrim(Transaction tr, Chain C, double s, int dir, V2 t2, string lay2, ObjectId skip)
        {
            t2 = t2.Unit;
            var segs = C.Closed ? C.Segs : C.Segs.Where(x => dir == 1 ? x.S0 + x.Sg.Len > s : x.S0 < s).ToList();
            if (segs.Count == 0) return null;
            double? best = null, bd = null;
            foreach (var C2 in TrimCandidates(tr, lay2))
            {
                if (C2.En == skip) continue;
                foreach (var q in Chain.Ints(C, C2, segs, null, false))
                {
                    double ds = dir * (q.S1 - s);
                    // giao điểm THẬT trên cả 2 đối tượng (không trên phần kéo dài)
                    if (ds > 1e-6 && q.S1 >= -1e-6 && q.S1 <= C.Total + 1e-6 && q.S2 >= -1e-6 && q.S2 <= C2.Total + 1e-6
                        && Math.Abs(V2.Cr(t2, C2.Tan(q.S2))) < 0.18 && (bd == null || ds < bd))
                    {
                        bd = ds;
                        best = q.S1;
                    }
                }
            }
            return best;
        }

        // Hình học đoạn offset về phía n một khoảng rf (chỉ dùng để tính giao); null nếu không offset được
        static Seg OffSeg(Seg sg, V2 ip, V2 n, double rf)
        {
            if (sg.IsLine) return Seg.Line(ip + n * rf, sg.D);
            double ro = V2.Dot(n, sg.P - ip) > 0 ? sg.R - rf : sg.R + rf;
            return ro > 1e-9 ? Seg.Circle(sg.P, ro) : null;
        }

        // Chân vuông góc từ p lên đường thẳng / đường tròn của đoạn
        static V2 Foot(Seg sg, V2 p) =>
            sg.IsLine ? sg.P + sg.D * V2.Dot(p - sg.P, sg.D) : V2.Polar(sg.P, V2.Ang(sg.P, p), sg.R);

        // Cung bo tại góc ip: g1 / g2 là đoạn, v1 / v2 là hướng giữ
        static Fil Fillet(V2 ip, Seg g1, V2 v1, Seg g2, V2 v2, double rf)
        {
            int sd = Vg.Sgn(V2.Cr(v1, v2), 1e-9);
            if (sd == 0) return null;
            V2 u1 = v1.Unit, u2 = v2.Unit;
            Seg o1 = OffSeg(g1, ip, u1.Perp * sd, rf), o2 = OffSeg(g2, ip, u2.Perp * -sd, rf);
            if (o1 == null || o2 == null) return null;
            V2? best = null;
            double bd = 0;
            foreach (var p in Seg.Ints(o1, o2))
                if (V2.Dot(p - ip, u1 + u2) > 0 && (best == null || V2.Dist(p, ip) < bd))
                {
                    bd = V2.Dist(p, ip);
                    best = p;
                }
            return best == null ? null : new Fil { C = best.Value, T1 = Foot(g1, best.Value), T2 = Foot(g2, best.Value) };
        }

        // Độ dài dọc chuỗi từ s đến tiếp điểm p theo hướng k; null nếu ngoài phạm vi lim
        static double? FPar(Chain C, double s, int k, V2 p, double lim)
        {
            var st = C.Par(p, 10 * Vg.PTol(p));
            if (st == null) return null;
            double d = k * (st.Value - s);
            if (C.Closed && d < -1e-9) d += C.Total;
            return d >= -1e-9 && d <= lim + 1e-9 ? Math.Max(d, 0) : (double?)null;
        }

        static bool HasNext(Chain C, List<Item> items, double s, int dir) =>
            C.Closed ? items.Count > 1 : items.Any(x => dir * (x.S - s) > 1e-6);

        // Xét khoảng [lb, rb] giữa 2 điểm mốc: giữ nếu có góc giữ nó, hoặc không có góc nào bỏ nó
        static void KeepSeg(List<Keep> segs, ObjectId en, Item cl, Item cr, double lb, double rb,
                            Dictionary<(int, ObjectId), int> dirs, Dictionary<(int, ObjectId), double?> dps)
        {
            bool kl = cl != null && !cl.T && dirs[(cl.Id, en)] == 1,
                 kr = cr != null && !cr.T && dirs[(cr.Id, en)] == -1,
                 rl = cl != null && !cl.T && !kl,
                 rr = cr != null && !cr.T && !kr;
            if (!(kl || kr || !(rl || rr))) return;
            double a = lb + (kl ? dps[(cl.Id, en)] ?? 0 : 0), b = rb - (kr ? dps[(cr.Id, en)] ?? 0 : 0);
            // đoạn thừa dài 0 (không gắn góc giữ) -> bỏ qua
            if (kl || kr || b - a > 1e-6) segs.Add(new Keep { A = a, B = b });
        }

        // Xử lý các góc đã chọn. Trả về lý do lỗi (khi đó không sửa gì), null nếu xong
        string Multi(Transaction tr, List<Corner> cns, List<Chain> chs, V2 pw, double d1, double d2, VffMode mode)
        {
            var byEn = chs.ToDictionary(c => c.En);
            var tab = new List<TabRow>();
            TabRow Row(ObjectId en) => tab.FirstOrDefault(r => r.En == en);

            // 1. Gom điểm mốc theo từng đối tượng
            for (int cid = 0; cid < cns.Count; cid++)
            {
                var c = cns[cid];
                if (c.IsP)
                    foreach (var (en, s) in new[] { (c.E1, c.S1), (c.E2, c.S2) })
                    {
                        var r = Row(en);
                        if (r == null) { r = new TabRow { En = en }; tab.Insert(0, r); }
                        r.Items.Insert(0, new Item { Id = cid, S = s });
                    }
                else if (Row(c.E1) == null) tab.Insert(0, new TabRow { En = c.E1 });
            }
            var cp = new V2(cns.Average(c => c.P.X), cns.Average(c => c.P.Y));

            // 2. Góc chính (gần điểm quét 1 nhất) quyết định nhánh giữ
            var c0 = cns[0];
            var ip0 = c0.P;
            double tol0 = 1e-6 * (1 + V2.Dist(cp, ip0));
            ObjectId e1 = ObjectId.Null, e2 = ObjectId.Null;
            int k10 = 0, k20 = 0;
            List<Ref> refs;
            if (c0.IsP)
            {
                e1 = c0.E1;
                e2 = c0.E2;
                Chain C1 = byEn[e1], C2 = byEn[e2];
                V2 t1 = C1.Tan(c0.S1), t2 = C2.Tan(c0.S2);
                bool has = Vg.Coef(t1, t2, pw - ip0, out double ka, out double kb);
                k10 = PDir(Lr(C1, Row(e1).Items, 0), has ? ka : 0);
                k20 = PDir(Lr(C2, Row(e2).Items, 0), has ? kb : 0);
                refs = new List<Ref> { MkRef(C1, c0.S1, t1 * k10, cp, ip0, tol0), MkRef(C2, c0.S2, t2 * k20, cp, ip0, tol0) };
            }
            else
            {
                var C1 = byEn[c0.E1];
                refs = new List<Ref> { MkRef(C1, c0.S1 - Eps, C1.Tan(c0.S1 - Eps) * -1, cp, ip0, tol0), MkRef(C1, c0.S1, C1.Tan(c0.S1), cp, ip0, tol0) };
            }

            // 3. Hướng giữ tại mỗi giao điểm
            var dirs = new Dictionary<(int, ObjectId), int>();
            foreach (var r in tab)
            {
                var C = byEn[r.En];
                foreach (var it in r.Items)
                {
                    var ip = cns[it.Id].P;
                    var lr = Lr(C, r.Items, it.Id);
                    var te = C.Tan(it.S);
                    var rf = FindRef(C.Layer, C.SegAt(it.S), refs);
                    int kp, dir;
                    if (lr.L <= 1e-7) dir = 1;
                    else if (lr.R <= 1e-7) dir = -1;
                    else if (it.Id == 0 && r.En == e1) dir = k10;
                    else if (it.Id == 0 && r.En == e2) dir = k20;
                    else if (rf != null && rf.Sgn != 0 && (kp = Vg.Sgn(V2.Dot(te, cp - ip), 1e-6 * (1 + V2.Dist(cp, ip)))) != 0) dir = kp * rf.Sgn;
                    else if (rf != null && (kp = Vg.Sgn(V2.Dot(te, rf.Kv), 1e-6)) != 0) dir = kp;
                    else dir = lr.R >= lr.L ? 1 : -1;
                    dirs[(it.Id, r.En)] = dir;
                }
            }

            // 4. Cạnh tương ứng để TRIM: phía bị cắt của mỗi cạnh dừng tại cạnh song song (cùng layer) với cạnh kia của góc
            int tid = cns.Count;
            for (int cid = 0; cid < cns.Count; cid++)
            {
                var c = cns[cid];
                if (!c.IsP) continue;
                foreach (var (en, s, en2, s2) in new[] { (c.E1, c.S1, c.E2, c.S2), (c.E2, c.S2, c.E1, c.S1) })
                {
                    Chain C = byEn[en], C2 = byEn[en2];
                    var r = Row(en);
                    int dir = -dirs[(cid, en)];
                    var lr = Lr(C, r.Items, cid);
                    // chỉ tìm khi phía bị cắt không có điểm mốc khác
                    if ((dir == 1 ? lr.R : lr.L) > 1e-7 && !HasNext(C, r.Items, s, dir))
                    {
                        var ts = FindTrim(tr, C, s, dir, C2.Tan(s2), C2.Layer, en);
                        if (ts != null) r.Items.Insert(0, new Item { Id = tid++, S = ts.Value, T = true });
                    }
                }
            }

            // 5. D1 / D2 và độ dài vát
            string err = null;
            var dps = new Dictionary<(int, ObjectId), double?>();
            var cens = new Dictionary<int, V2>();
            var gaps = new Dictionary<ObjectId, List<Gap>>();
            for (int cid = 0; cid < cns.Count; cid++)
            {
                var c = cns[cid];
                double? a, b;
                if (c.IsP)
                {
                    Chain C1 = byEn[c.E1], C2 = byEn[c.E2];
                    int k1 = dirs[(cid, c.E1)], k2 = dirs[(cid, c.E2)];
                    V2 t1 = C1.Tan(c.S1) * k1, t2 = C2.Tan(c.S2) * k2;
                    bool ccw = V2.Cr(t1, t2) >= 0;
                    double da = ccw ? d1 : d2, db = ccw ? d2 : d1;
                    if (qc && mode != VffMode.Bo)
                    {
                        double deg = Deg(t1, t2), v = QcVat(deg);
                        da = db = v;
                        qcLog.Add($"góc {deg:0.#}° -> vát {v:0.##}m");
                    }
                    var lr1 = Lr(C1, Row(c.E1).Items, cid);
                    var lr2 = Lr(C2, Row(c.E2).Items, cid);
                    double l1 = k1 == 1 ? lr1.R : lr1.L, l2 = k2 == 1 ? lr2.R : lr2.L;
                    if (mode != VffMode.Bo)
                    {
                        a = Delta(C1, c.S1, k1, da, l1);
                        b = Delta(C2, c.S2, k2, db, l2);
                        if (a == null || b == null) err = "cạnh quá ngắn hoặc khoảng vát lớn hơn cung";
                    }
                    else if (rad <= 1e-9) a = b = 0;
                    else
                    {
                        var fc = Fillet(c.P, C1.SegAt(c.S1), t1, C2.SegAt(c.S2), t2, rad);
                        a = b = null;
                        if (fc != null)
                        {
                            a = FPar(C1, c.S1, k1, fc.T1, l1);
                            b = FPar(C2, c.S2, k2, fc.T2, l2);
                            cens[cid] = fc.C;
                        }
                        if (fc == null || a == null || b == null) err = "bán kính bo tròn quá lớn so với cạnh";
                    }
                    dps[(cid, c.E1)] = a;
                    dps[(cid, c.E2)] = b;
                }
                else
                {
                    var C1 = byEn[c.E1];
                    double s = c.S1, bu = 0;
                    V2 tin = C1.Tan(s - Eps), tout = C1.Tan(s);
                    double l1 = C1.SegAt(s - Eps).Len, l2 = C1.SegAt(s).Len;
                    bool ccw = V2.Cr(tin * -1, tout) >= 0;
                    double da = ccw ? d1 : d2, db = ccw ? d2 : d1;
                    if (qc && mode != VffMode.Bo)
                    {
                        double deg = Deg(tin * -1, tout), v = QcVat(deg);
                        da = db = v;
                        qcLog.Add($"góc {deg:0.#}° -> vát {v:0.##}m");
                    }
                    if (mode != VffMode.Bo)
                    {
                        a = Delta(C1, s, -1, da, l1);
                        b = Delta(C1, s, 1, db, l2);
                        if (a == null || b == null) err = "đoạn polyline quá ngắn so với khoảng vát";
                    }
                    else if (rad <= 1e-9) a = b = 0;
                    else
                    {
                        var fc = Fillet(c.P, C1.SegAt(s - Eps), tin * -1, C1.SegAt(s), tout, rad);
                        a = b = null;
                        if (fc != null)
                        {
                            a = FPar(C1, s, -1, fc.T1, l1);
                            b = FPar(C1, s, 1, fc.T2, l2);
                        }
                        if (fc != null && a != null && b != null) bu = Vg.Tan4(Vg.Swp(fc.C, C1.Pt(s - a.Value), C1.Pt(s + b.Value)));
                        else err = "bán kính bo tròn quá lớn so với đoạn polyline";
                    }
                    if (a != null && b != null && (a > 1e-9 || b > 1e-9))
                    {
                        if (!gaps.TryGetValue(c.E1, out var gl)) gaps[c.E1] = gl = new List<Gap>();
                        gl.Insert(0, new Gap { S = s, A = a.Value, B = b.Value, Bu = bu });
                    }
                }
            }
            if (err != null) return err;

            // 6. Khoảng giữ lại trên mỗi đối tượng
            var res = new List<(ObjectId en, List<Keep> segs)>();
            foreach (var r in tab)
            {
                var C = byEn[r.En];
                var items = r.Items.OrderBy(x => x.S).ToList();
                int n = items.Count;
                var segs = new List<Keep>();
                gaps.TryGetValue(r.En, out var gl);
                if (n == 0)
                {
                    if (gl == null) continue;      // không thay đổi
                    if (C.Closed)
                    {
                        // Eb = khe đầu tiên (đoạn đóng của polyline kín)
                        var g0 = gl.OrderBy(q => q.S).First();
                        segs.Add(new Keep { A = g0.S + g0.B, B = g0.S - g0.A + C.Total, Eb = g0 });
                    }
                    else segs.Add(new Keep { A = 0, B = C.Total });
                }
                else if (!C.Closed)
                {
                    for (int j = 0; j <= n; j++)
                        KeepSeg(segs, r.En, j > 0 ? items[j - 1] : null, j < n ? items[j] : null,
                                j == 0 ? Math.Min(0, items[0].S) : items[j - 1].S,
                                j == n ? Math.Max(C.Total, items[n - 1].S) : items[j].S, dirs, dps);
                }
                else
                {
                    for (int j = 0; j < n; j++)
                    {
                        Item cl = items[j], cr = items[(j + 1) % n];
                        double lb = cl.S, rb = cr.S;
                        if (rb <= lb) rb += C.Total;
                        KeepSeg(segs, r.En, cl, cr, lb, rb, dirs, dps);
                    }
                }
                if (segs.Any(sg => sg.B - sg.A <= 1e-6)) err = "cạnh quá ngắn so với khoảng vát";
                if (n > 0 || segs.Count > 0) res.Add((r.En, segs));
            }
            if (err != null) return err;

            // 7. Gán khe vát đỉnh polyline vào từng khoảng, kiểm tra chồng lấn
            foreach (var (en, segs) in res)
            {
                var C = byEn[en];
                gaps.TryGetValue(en, out var gl);
                foreach (var sg in segs)
                {
                    foreach (var q in gl ?? new List<Gap>())
                        foreach (double s in C.Closed ? new[] { q.S, q.S + C.Total, q.S - C.Total } : new[] { q.S })
                            if (s > sg.A && s < sg.B) sg.Gg.Add(new Gap { S = s, A = q.A, B = q.B, Bu = q.Bu });
                    sg.Gg = sg.Gg.OrderBy(q => q.S).ToList();
                    double x = sg.A;
                    foreach (var q in sg.Gg)
                    {
                        if (q.S - q.A <= x + 1e-9) err = "các góc vát chồng lấn nhau";
                        x = q.S + q.B;
                    }
                    if (sg.Gg.Count > 0 && x >= sg.B - 1e-9) err = "các góc vát chồng lấn nhau";
                }
            }
            if (err != null) return err;

            // 8. Dựng lại đối tượng
            var space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
            var lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
            foreach (var (en, segs) in res)
            {
                var src = (Entity)tr.GetObject(en, OpenMode.ForWrite);
                foreach (var sg in segs) Emit(tr, space, byEn[en], src, sg);
                src.Erase();
            }

            // 9. Đường vát / cung bo cho giao 2 đối tượng; layer theo hộp thoại, không có thì theo cạnh
            for (int cid = 0; cid < cns.Count; cid++)
            {
                var c = cns[cid];
                if (!c.IsP) continue;
                Chain C1 = byEn[c.E1], C2 = byEn[c.E2];
                V2 a = C1.Pt(c.S1 + dirs[(cid, c.E1)] * dps[(cid, c.E1)].Value),
                   b = C2.Pt(c.S2 + dirs[(cid, c.E2)] * dps[(cid, c.E2)].Value);
                if (V2.Dist(a, b) <= 1e-8) continue;
                if (cens.TryGetValue(cid, out var fc))
                {
                    double x = Vg.Swp(fc, a, b);
                    AddNew(tr, space, new Arc(new Point3d(fc.X, fc.Y, 0), rad, V2.Ang(fc, x > 0 ? a : b), V2.Ang(fc, x > 0 ? b : a)),
                           layf != null && lt.Has(layf) ? layf : C1.Layer);
                }
                else
                    AddNew(tr, space, new Line(new Point3d(a.X, a.Y, 0), new Point3d(b.X, b.Y, 0)),
                           lay != null && lt.Has(lay) ? lay : C1.Layer);
            }
            return null;
        }

        // Đường vát / cung bo mới: màu, nét theo layer
        void AddNew(Transaction tr, BlockTableRecord space, Entity e, string layer)
        {
            e.SetDatabaseDefaults(db);
            e.Layer = layer;
            e.ColorIndex = 256;
            e.Linetype = "ByLayer";
            e.LineWeight = LineWeight.ByLayer;
            e.LinetypeScale = 1;
            space.AppendEntity(e);
            tr.AddNewlyCreatedDBObject(e, true);
            VffRestore.MarkWhole(tr, db, e);            // đánh dấu: đường vát / cung bo do VFF tạo
        }

        // Các đoạn con trong khoảng [x, y]: (điểm đầu, bulge)
        static List<(V2 p, double b)> Pieces(Chain C, double x, double y)
        {
            var o = new List<(V2, double)>();
            double tot = C.Total;
            if (C.Closed)
            {
                while (x < 0) { x += tot; y += tot; }
                while (x >= tot) { x -= tot; y -= tot; }
            }
            int n = C.Segs.Count;
            foreach (double off in C.Closed ? new[] { 0.0, tot } : new[] { 0.0 })
                for (int i = 0; i < n; i++)
                {
                    var e = C.Segs[i];
                    double s0 = e.S0 + off,
                           lo = i == 0 && !C.Closed ? -1e99 : s0,
                           hi = i == n - 1 && !C.Closed ? 1e99 : s0 + e.Sg.Len,
                           u0 = Math.Max(x, lo), u1 = Math.Min(y, hi);
                    if (u1 - u0 > 1e-9) o.Add((e.Sg.Pt(u0 - s0), e.Sg.Bulge(u1 - u0)));
                }
            return o;
        }

        // Đỉnh của khoảng giữ lại, có các khe vát / bo đỉnh polyline; marks = đỉnh đầu các đoạn vát / bo
        static List<(V2 p, double b)> Verts(Chain C, Keep k, List<V2> marks)
        {
            var vs = new List<(V2, double)>();
            double x = k.A;
            foreach (var q in k.Gg)
            {
                vs.AddRange(Pieces(C, x, q.S - q.A));
                vs.Add((C.Pt(q.S - q.A), q.Bu));
                marks.Add(C.Pt(q.S - q.A));
                x = q.S + q.B;
            }
            vs.AddRange(Pieces(C, x, k.B));
            vs.Add((C.Pt(k.B), k.Eb?.Bu ?? 0));
            if (k.Eb != null) marks.Add(C.Pt(k.B));       // đoạn đóng của polyline kín = đoạn vát
            return vs;
        }

        void Emit(Transaction tr, BlockTableRecord space, Chain C, Entity src, Keep k)
        {
            var marks = new List<V2>();
            var vs = Verts(C, k, marks);
            V2 f = vs[0].p, e = vs[vs.Count - 1].p;
            Entity ne;
            if (src is Line ln)
                ne = new Line(new Point3d(f.X, f.Y, ln.StartPoint.Z), new Point3d(e.X, e.Y, ln.EndPoint.Z));
            else if (src is Arc ar)
            {
                var c = new V2(ar.Center.X, ar.Center.Y);
                ne = new Arc(ar.Center, ar.Radius, V2.Ang(c, f), V2.Ang(c, e));
            }
            else
            {
                var sp = (Polyline)src;
                var pl = new Polyline();
                for (int i = 0; i < vs.Count; i++) pl.AddVertexAt(i, new Point2d(vs[i].p.X, vs[i].p.Y), vs[i].b, 0, 0);
                pl.Closed = k.Eb != null;
                pl.Elevation = sp.Elevation;
                pl.Thickness = sp.Thickness;
                pl.Plinegen = sp.Plinegen;
                try { pl.ConstantWidth = sp.ConstantWidth; } catch (System.Exception) { }   // polyline nhiều bề rộng
                ne = pl;
            }
            ne.SetPropertiesFrom(src);
            space.AppendEntity(ne);
            tr.AddNewlyCreatedDBObject(ne, true);
            if (ne is Polyline np)
            {
                // giữ dấu vát cũ còn trên polyline mới + dấu vát mới
                var pts = VffRestore.Marks(src).Select(p => new V2(p.X, p.Y)).Concat(marks).ToList();
                VffRestore.SetMarks(tr, db, np, pts.Select(p => new Point2d(p.X, p.Y)));
            }
        }
    }
}
