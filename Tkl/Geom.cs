using System;
using System.Collections.Generic;
using System.Linq;

namespace ToolQuyHoach.Tkl
{
    // Điểm 2D (bỏ qua cao độ Z)
    public struct P2
    {
        public readonly double X, Y;
        public P2(double x, double y) { X = x; Y = y; }
        public static P2 operator +(P2 a, P2 b) => new P2(a.X + b.X, a.Y + b.Y);
        public static P2 operator -(P2 a, P2 b) => new P2(a.X - b.X, a.Y - b.Y);
        public static P2 operator *(P2 a, double k) => new P2(a.X * k, a.Y * k);
    }

    // Đỉnh polyline: điểm + bulge của đoạn đi ra từ đỉnh này
    public struct Vtx
    {
        public readonly P2 P;
        public readonly double B;
        public Vtx(P2 p, double b) { P = p; B = b; }
    }

    // Đoạn P -> Q, B = bulge (0 = đoạn thẳng)
    public struct Seg
    {
        public readonly P2 P, Q;
        public readonly double B;
        public Seg(P2 p, P2 q, double b) { P = p; Q = q; B = b; }
    }

    // Cung: tâm, bán kính, góc đầu, góc quét có dấu (+ = ngược kim)
    public sealed class Arc2
    {
        public P2 C;
        public double R, A0, Sweep;
    }

    // Hình chữ nhật nhỏ nhất bao lô: rộng <= dài, góc trục dài
    public sealed class Dims
    {
        public readonly double W, L, Ang;
        public Dims(double w, double l, double ang) { W = w; L = l; Ang = ang; }
    }

    public struct Box
    {
        public readonly double MinX, MinY, MaxX, MaxY;
        public Box(double minX, double minY, double maxX, double maxY) { MinX = minX; MinY = minY; MaxX = maxX; MaxY = maxY; }

        public bool Overlaps(Box o, double tol) =>
            MinX - tol <= o.MaxX && o.MinX - tol <= MaxX && MinY - tol <= o.MaxY && o.MinY - tol <= MaxY;

        public bool Contains(P2 p, double m) =>
            p.X >= MinX - m && p.X <= MaxX + m && p.Y >= MinY - m && p.Y <= MaxY + m;

        public Box Union(Box o) =>
            new Box(Math.Min(MinX, o.MinX), Math.Min(MinY, o.MinY), Math.Max(MaxX, o.MaxX), Math.Max(MaxY, o.MaxY));

        public static Box Of(IEnumerable<P2> pts)
        {
            double x0 = double.MaxValue, y0 = double.MaxValue, x1 = double.MinValue, y1 = double.MinValue;
            foreach (var p in pts)
            {
                x0 = Math.Min(x0, p.X); y0 = Math.Min(y0, p.Y);
                x1 = Math.Max(x1, p.X); y1 = Math.Max(y1, p.Y);
            }
            return new Box(x0, y0, x1, y1);
        }
    }

    // Hình học 2D dùng chung
    public static class G
    {
        public const double TwoPi = 2.0 * Math.PI;

        public static double Dist(P2 a, P2 b) => Math.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Y - a.Y) * (b.Y - a.Y));
        public static double Crs(P2 a, P2 b) => a.X * b.Y - a.Y * b.X;
        public static double Dot(P2 a, P2 b) => a.X * b.X + a.Y * b.Y;
        public static bool IsArc(double b) => Math.Abs(b) > 1e-9;
        public static P2 Polar(P2 c, double a, double r) => new P2(c.X + r * Math.Cos(a), c.Y + r * Math.Sin(a));

        // Góc từ a tới b trong [0, 2pi) (như hàm angle của AutoLISP)
        public static double Ang(P2 a, P2 b) => Norm(Math.Atan2(b.Y - a.Y, b.X - a.X));

        public static double Norm(double a)
        {
            if (double.IsNaN(a) || double.IsInfinity(a)) return 0.0;
            a %= TwoPi;
            if (a < 0.0) a += TwoPi;
            if (a >= TwoPi) a -= TwoPi;
            return a;
        }

        // Hiệu 2 góc trong (-pi, pi]
        public static double AngDiff(double a, double b)
        {
            double d = Norm(a - b);
            return d > Math.PI ? d - TwoPi : d;
        }

        // ---------------------------- CUNG ----------------------------

        public static Arc2 ArcInfo(P2 P, P2 Q, double b)
        {
            double c = Dist(P, Q), th = 4.0 * Math.Atan(b);
            double r = c * (1.0 + b * b) / (4.0 * Math.Abs(b));
            double h = (r - Math.Abs(b) * c / 2.0) * (b > 0.0 ? 1.0 : -1.0);
            var mc = new P2((P.X + Q.X) / 2.0, (P.Y + Q.Y) / 2.0);
            var cen = new P2(mc.X + h * (P.Y - Q.Y) / c, mc.Y + h * (Q.X - P.X) / c);
            return new Arc2 { C = cen, R = r, A0 = Ang(cen, P), Sweep = th };
        }

        // Tham số (0..1) của điểm X trên cung A
        public static double ArcU(Arc2 A, P2 X)
        {
            double th = Math.Abs(A.Sweep), d = Ang(A.C, X) - A.A0;
            if (A.Sweep < 0.0) d = -d;
            d = Norm(d);
            // điểm hơi trước điểm đầu -> tham số âm nhỏ
            if (d > th + (TwoPi - th) / 2.0) d -= TwoPi;
            return d / th;
        }

        public static P2 ArcPt(Arc2 A, double u) => Polar(A.C, A.A0 + u * A.Sweep, A.R);

        // Điểm giữa cung P -> Q (bulge b)
        public static P2 ArcMid(P2 P, P2 Q, double b) =>
            new P2((P.X + Q.X) / 2.0 + 0.5 * b * (Q.Y - P.Y), (P.Y + Q.Y) / 2.0 + 0.5 * b * (P.X - Q.X));

        // Chiều dài đoạn (thẳng hoặc cung)
        public static double SegLen(P2 P, P2 Q, double b)
        {
            double c = Dist(P, Q);
            if (Math.Abs(b) < 1e-9) return c;
            double th = Math.Abs(4.0 * Math.Atan(b));
            return c * (th / 2.0) / Math.Sin(th / 2.0);
        }

        // ------------------------- GIAO ĐIỂM --------------------------

        // X nằm trên đoạn thẳng P-Q (sai số tl)?
        public static bool OnLine(P2 X, P2 P, P2 Q, double tl)
        {
            double L = Dist(P, Q), u = Dot(X - P, Q - P) / (L * L);
            return u >= -tl / L && u <= 1.0 + tl / L && Math.Abs(Crs(Q - P, X - P)) / L <= tl;
        }

        // X nằm trên cung A (sai số tl)?
        public static bool OnArc(Arc2 A, P2 X, double tl)
        {
            double La = A.R * Math.Abs(A.Sweep), u = ArcU(A, X);
            return u >= -tl / La && u <= 1.0 + tl / La && Math.Abs(Dist(A.C, X) - A.R) <= tl;
        }

        // Giao 2 đoạn thẳng (kể cả chồng nhau thẳng hàng)
        public static List<P2> LlX(P2 P, P2 Q, P2 P2_, P2 Q2, double tl)
        {
            var res = new List<P2>();
            P2 r = Q - P, sv = Q2 - P2_, w = P2_ - P;
            double L1 = Dist(P, Q), L2 = Dist(P2_, Q2), den = Crs(r, sv);
            if (Math.Abs(den) > 1e-10 * L1 * L2)
            {
                double ta = Crs(w, sv) / den, ua = Crs(w, r) / den;
                if (ta >= -tl / L1 && ta <= 1.0 + tl / L1 && ua >= -tl / L2 && ua <= 1.0 + tl / L2)
                    res.Add(P + r * ta);
            }
            else if (Math.Abs(Crs(r, w)) / L1 <= tl)
            {
                // song song thẳng hàng: lấy các đầu mút nằm trên đoạn kia
                foreach (var X in new[] { P2_, Q2 }) if (OnLine(X, P, Q, tl)) res.Add(X);
                foreach (var X in new[] { P, Q }) if (OnLine(X, P2_, Q2, tl)) res.Add(X);
            }
            return res;
        }

        // Giao đoạn thẳng P-Q với cung A
        public static List<P2> LaX(P2 P, P2 Q, Arc2 A, double tl)
        {
            var res = new List<P2>();
            P2 d = Q - P;
            double L = Dist(P, Q), f = Dot(A.C - P, d) / (L * L);
            double h = Dist(A.C, P + d * f);
            if (h > A.R + tl) return res;
            double hw = Math.Sqrt(Math.Max(0.0, A.R * A.R - h * h)) / L;
            foreach (var ta in hw < 1e-12 ? new[] { f } : new[] { f - hw, f + hw })
            {
                var X = P + d * ta;
                if (ta >= -tl / L && ta <= 1.0 + tl / L && OnArc(A, X, tl)) res.Add(X);
            }
            return res;
        }

        // Giao 2 cung
        public static List<P2> AaX(Arc2 A1, Arc2 A2, double tl)
        {
            var res = new List<P2>();
            P2 C1 = A1.C, C2 = A2.C;
            double r1 = A1.R, r2 = A2.R, D = Dist(C1, C2);
            if (D > 1e-9 && D <= r1 + r2 + tl && D >= Math.Abs(r1 - r2) - tl)
            {
                double a = (r1 * r1 - r2 * r2 + D * D) / (2.0 * D);
                double h = Math.Sqrt(Math.Max(0.0, r1 * r1 - a * a));
                var M = C1 + (C2 - C1) * (a / D);
                double px = h * (C2.Y - C1.Y) / D, py = h * (C2.X - C1.X) / D;
                var cands = h < 1e-12 ? new[] { M } : new[] { new P2(M.X + px, M.Y - py), new P2(M.X - px, M.Y + py) };
                foreach (var X in cands)
                    if (OnArc(A1, X, tl) && OnArc(A2, X, tl)) res.Add(X);
            }
            return res;
        }

        // Khung bao đoạn (cung <= 150 độ nằm trong dây cung mở rộng thêm độ võng)
        public static Box SegBox(P2 P, P2 Q, double b)
        {
            double s = 0.5 * Math.Abs(b) * Dist(P, Q);
            return new Box(Math.Min(P.X, Q.X) - s, Math.Min(P.Y, Q.Y) - s, Math.Max(P.X, Q.X) + s, Math.Max(P.Y, Q.Y) + s);
        }

        // Hướng ra ngoài tại đầu mút của đoạn
        public static P2 DirOut(Seg sg, bool atStart)
        {
            double a = atStart
                ? Math.PI + (Ang(sg.P, sg.Q) - 2.0 * Math.Atan(sg.B))
                : Ang(sg.P, sg.Q) + 2.0 * Math.Atan(sg.B);
            return new P2(Math.Cos(a), Math.Sin(a));
        }

        // Chia cung lớn (> 150 độ) thành các cung nhỏ
        public static List<Seg> SplitBig(P2 P, P2 Q, double b)
        {
            double th = 4.0 * Math.Atan(b);
            if (!IsArc(b) || Math.Abs(th) <= 2.6) return new List<Seg> { new Seg(P, Q, b) };
            int k = 1 + (int)(Math.Abs(th) / 2.6);
            var A = ArcInfo(P, Q, b);
            double bb = Math.Tan(th / k / 4.0);
            var res = new List<Seg>();
            for (int j = 0; j < k; j++)
                res.Add(new Seg(j == 0 ? P : ArcPt(A, (double)j / k), j == k - 1 ? Q : ArcPt(A, (double)(j + 1) / k), bb));
            return res;
        }

        // Chuỗi đỉnh -> danh sách đoạn
        public static List<Seg> ChainSegs(List<P2> pts, List<double> bl, bool closed, bool flip)
        {
            var res = new List<Seg>();
            int n = pts.Count;
            int cnt = closed ? n : Math.Max(0, n - 1);
            for (int i = 0; i < cnt; i++)
            {
                P2 P = pts[i], Q = pts[(i + 1) % n];
                double b = i < bl.Count ? bl[i] : 0.0;
                if (flip) b = -b;
                if (Dist(P, Q) > 1e-9) res.AddRange(SplitBig(P, Q, b));
            }
            return res;
        }

        // ------------------------- ĐA GIÁC ----------------------------

        // Diện tích có dấu (dương = ngược kim đồng hồ), tính cả phần cung
        public static double FaceArea(List<Vtx> vs)
        {
            double s = 0.0;
            int n = vs.Count;
            P2 o = vs[0].P;
            for (int i = 0; i < n; i++)
            {
                P2 P = vs[i].P - o, Q = vs[(i + 1) % n].P - o;
                double b = vs[i].B;
                s += Crs(P, Q) / 2.0;
                if (Math.Abs(b) > 1e-9)
                {
                    double c = Dist(P, Q), th = 4.0 * Math.Atan(b), sh = Math.Sin(th / 2.0);
                    s += c * c / (8.0 * sh * sh) * (th - Math.Sin(th));
                }
            }
            return s;
        }

        public static bool Collinear(P2 A, P2 B, P2 C)
        {
            P2 u = B - A, v = C - B;
            double lu = Dist(A, B), lv = Dist(B, C);
            return lu > 0.0 && lv > 0.0 && Math.Abs(Crs(u, v)) < 1e-7 * lu * lv && Dot(u, v) > 0.0;
        }

        // Bỏ đỉnh thẳng hàng thừa
        public static List<Vtx> Simplify(List<Vtx> vs)
        {
            int n = vs.Count;
            if (n <= 3) return vs;
            var res = new List<Vtx>();
            for (int i = 0; i < n; i++)
            {
                Vtx pv = vs[(i + n - 1) % n], cv = vs[i], nv = vs[(i + 1) % n];
                if (!(Math.Abs(pv.B) <= 1e-9 && Math.Abs(cv.B) <= 1e-9 && Collinear(pv.P, cv.P, nv.P)))
                    res.Add(cv);
            }
            return res.Count >= 3 ? res : vs;
        }

        // Điểm nằm chắc chắn trong lô (bên trái cạnh thẳng dài nhất)
        public static P2 Seed(List<Vtx> vs, double eps)
        {
            int n = vs.Count;
            double bl = 0.0;
            bool found = false;
            P2 bP = default, bQ = default;
            for (int i = 0; i < n; i++)
            {
                P2 P = vs[i].P, Q = vs[(i + 1) % n].P;
                double l = Dist(P, Q);
                if (Math.Abs(vs[i].B) <= 1e-9 && l > bl) { bl = l; bP = P; bQ = Q; found = true; }
            }
            if (!found) return vs[0].P;
            eps = Math.Min(eps, 0.25 * bl);
            return new P2((bP.X + bQ.X) / 2.0 + eps * (bP.Y - bQ.Y) / bl,
                          (bP.Y + bQ.Y) / 2.0 + eps * (bQ.X - bP.X) / bl);
        }

        // Diện tích đa giác (không dấu)
        public static double PolyArea(List<P2> pts)
        {
            double s = 0.0;
            int n = pts.Count;
            P2 o = pts[0];
            for (int i = 0; i < n; i++) s += Crs(pts[i] - o, pts[(i + 1) % n] - o);
            return Math.Abs(s / 2.0);
        }

        // Trọng tâm đa giác (null nếu suy biến)
        public static P2? Centroid(List<P2> pts)
        {
            int n = pts.Count;
            double a = 0.0, cx = 0.0, cy = 0.0;
            P2 o = pts[0];
            for (int i = 0; i < n; i++)
            {
                P2 P = pts[i] - o, Q = pts[(i + 1) % n] - o;
                double cr = Crs(P, Q);
                a += cr;
                cx += (P.X + Q.X) * cr;
                cy += (P.Y + Q.Y) * cr;
            }
            if (Math.Abs(a) <= 1e-12) return null;
            return new P2(o.X + cx / (3.0 * a), o.Y + cy / (3.0 * a));
        }

        // Điểm p nằm trong đa giác pl
        public static bool Inside(P2 p, List<P2> pl)
        {
            bool inside = false;
            P2 a = pl[pl.Count - 1];
            foreach (var b in pl)
            {
                if ((a.Y > p.Y) != (b.Y > p.Y) &&
                    p.X < a.X + (b.X - a.X) * (p.Y - a.Y) / (b.Y - a.Y))
                    inside = !inside;
                a = b;
            }
            return inside;
        }

        // Điểm bên trong cung P -> Q, bước <= 5 độ (để đa giác bám sát cung: lô cong, vành khuyên)
        public static IEnumerable<P2> ArcInnerPts(P2 P, P2 Q, double b)
        {
            if (!IsArc(b) || Dist(P, Q) <= 1e-12) yield break;
            var A = ArcInfo(P, Q, b);
            int k = Math.Max(2, (int)Math.Ceiling(Math.Abs(A.Sweep) / (Math.PI / 36.0)));
            for (int j = 1; j < k; j++) yield return ArcPt(A, (double)j / k);
        }

        // Điểm của lô: đỉnh + các điểm dày trên đoạn cung (dùng cho kiểm tra trong/ngoài, khung bao)
        public static List<P2> PtsOfVs(List<Vtx> vs)
        {
            var res = new List<P2>();
            int n = vs.Count;
            for (int k = 0; k < n; k++)
            {
                res.Add(vs[k].P);
                res.AddRange(ArcInnerPts(vs[k].P, vs[(k + 1) % n].P, vs[k].B));
            }
            return res;
        }

        // Đưa về chiều ngược kim đồng hồ
        public static List<Vtx> Ccw(List<Vtx> vs)
        {
            if (FaceArea(vs) >= 0.0) return vs;
            int n = vs.Count;
            var r = new List<Vtx>();
            r.Add(new Vtx(vs[0].P, -vs[n - 1].B));
            for (int i = n - 1; i >= 1; i--) r.Add(new Vtx(vs[i].P, -vs[i - 1].B));
            return r;
        }

        // Hình chữ nhật nhỏ nhất bao quanh tập điểm
        public static Dims DimsOfPts(List<P2> pts)
        {
            int n = pts.Count;
            double bestA = double.MaxValue;
            Dims best = null;
            for (int i = 0; i < n; i++)
            {
                P2 P = pts[i], Q = pts[(i + 1) % n];
                double L = Dist(P, Q);
                if (L <= 1e-9) continue;
                double ux = (Q.X - P.X) / L, uy = (Q.Y - P.Y) / L;
                double mn1 = double.MaxValue, mx1 = double.MinValue, mn2 = double.MaxValue, mx2 = double.MinValue;
                foreach (var pt in pts)
                {
                    double s = (pt.X - P.X) * ux + (pt.Y - P.Y) * uy;
                    double s2 = (pt.Y - P.Y) * ux - (pt.X - P.X) * uy;
                    mn1 = Math.Min(mn1, s); mx1 = Math.Max(mx1, s);
                    mn2 = Math.Min(mn2, s2); mx2 = Math.Max(mx2, s2);
                }
                double w = mx1 - mn1, d = mx2 - mn2, ar = w * d;
                double ang = w >= d ? Math.Atan2(uy, ux) : Math.Atan2(uy, ux) + Math.PI / 2.0;
                if (ar < bestA) { bestA = ar; best = new Dims(Math.Min(w, d), Math.Max(w, d), ang); }
            }
            return best;
        }

        // Điểm ghi tên: trọng tâm, nếu nằm ngoài lô thì dùng seed
        public static P2 LabelPt(List<P2> pts, P2 seed)
        {
            var c = Centroid(pts);
            return c.HasValue && Inside(c.Value, pts) ? c.Value : seed;
        }

        // Sắp xếp ổn định (merge sort) - không ném lỗi khi phép so sánh không bắc cầu
        public static List<T> StableSort<T>(List<T> lst, Comparison<T> cmp)
        {
            if (lst.Count <= 1) return new List<T>(lst);
            int mid = lst.Count / 2;
            var a = StableSort(lst.GetRange(0, mid), cmp);
            var b = StableSort(lst.GetRange(mid, lst.Count - mid), cmp);
            var res = new List<T>(lst.Count);
            int i = 0, j = 0;
            while (i < a.Count && j < b.Count) res.Add(cmp(b[j], a[i]) < 0 ? b[j++] : a[i++]);
            while (i < a.Count) res.Add(a[i++]);
            while (j < b.Count) res.Add(b[j++]);
            return res;
        }

        // Lấy số nguyên ở đầu chuỗi (như atoi)
        public static int Atoi(string s)
        {
            int i = 0, sign = 1, v = 0;
            while (i < s.Length && char.IsWhiteSpace(s[i])) i++;
            if (i < s.Length && (s[i] == '-' || s[i] == '+')) { if (s[i] == '-') sign = -1; i++; }
            while (i < s.Length && char.IsDigit(s[i]) && v < 100000000) v = v * 10 + (s[i++] - '0');
            return sign * v;
        }

        // Số gọn: 5.00 -> "5", 4.50 -> "4.5"
        public static string Fmt(double x, int dec)
        {
            dec = Math.Max(0, Math.Min(8, dec));
            double r = Math.Round(x, dec, MidpointRounding.AwayFromZero);
            return r.ToString(dec == 0 ? "0" : "0." + new string('#', dec), System.Globalization.CultureInfo.InvariantCulture);
        }

        public static List<T> Uniq<T>(IEnumerable<T> lst) => lst.Distinct().ToList();
    }
}
