using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;

namespace ToolQuyHoach.Vff
{
    // Véc tơ 2D
    internal readonly struct V2
    {
        public readonly double X, Y;
        public V2(double x, double y) { X = x; Y = y; }
        public static V2 operator +(V2 a, V2 b) => new V2(a.X + b.X, a.Y + b.Y);
        public static V2 operator -(V2 a, V2 b) => new V2(a.X - b.X, a.Y - b.Y);
        public static V2 operator *(V2 a, double s) => new V2(a.X * s, a.Y * s);
        public static double Dot(V2 a, V2 b) => a.X * b.X + a.Y * b.Y;
        public static double Cr(V2 a, V2 b) => a.X * b.Y - a.Y * b.X;
        public static double Dist(V2 a, V2 b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));
        public double Len => Math.Sqrt(X * X + Y * Y);
        public V2 Unit => Len > 1e-12 ? this * (1.0 / Len) : default;
        public V2 Perp => new V2(-Y, X);
        // góc từ a đến b, trong [0, 2pi)
        public static double Ang(V2 a, V2 b) => Vg.Norm(Math.Atan2(b.Y - a.Y, b.X - a.X));
        public static V2 Polar(V2 p, double a, double d) => new V2(p.X + d * Math.Cos(a), p.Y + d * Math.Sin(a));
    }

    internal readonly struct Box
    {
        public readonly double X0, Y0, X1, Y1;
        public Box(double x0, double y0, double x1, double y1) { X0 = x0; Y0 = y0; X1 = x1; Y1 = y1; }
        public static Box Of(V2 p) => new Box(p.X, p.Y, p.X, p.Y);
        public Box Add(Box b) => new Box(Math.Min(X0, b.X0), Math.Min(Y0, b.Y0), Math.Max(X1, b.X1), Math.Max(Y1, b.Y1));
        public static bool Hit(Box a, Box b, double tol) =>
            a.X0 <= b.X1 + tol && b.X0 <= a.X1 + tol && a.Y0 <= b.Y1 + tol && b.Y0 <= a.Y1 + tol;
    }

    internal static class Vg
    {
        public const double Pi2 = 2 * Math.PI;

        public static double Norm(double a)
        {
            while (a < 0) a += Pi2;
            while (a >= Pi2) a -= Pi2;
            return a;
        }

        public static int Sgn(double x, double tol) => x > tol ? 1 : x < -tol ? -1 : 0;
        public static double PTol(V2 p) => Math.Max(1e-6, 1e-9 * (Math.Abs(p.X) + Math.Abs(p.Y)));
        // Góc quét từ a đến b quanh tâm c, trong (-pi, pi]
        public static double Swp(V2 c, V2 a, V2 b)
        {
            double x = V2.Ang(c, b) - V2.Ang(c, a);
            while (x > Math.PI) x -= Pi2;
            while (x <= -Math.PI) x += Pi2;
            return x;
        }
        public static double Tan4(double x) => Math.Sin(x / 4) / Math.Cos(x / 4);

        // Hai vector tiếp tuyến -> hệ số phân tích v theo t1, t2
        public static bool Coef(V2 t1, V2 t2, V2 v, out double k1, out double k2)
        {
            k1 = k2 = 0;
            double det = V2.Cr(t1, t2);
            if (Math.Abs(det) <= 1e-9) return false;
            k1 = V2.Cr(v, t2) / det;
            k2 = V2.Cr(t1, v) / det;
            return true;
        }
    }

    // 1 đoạn: thẳng (P = gốc, D = hướng) hoặc cung (P = tâm, R, A0 = góc đầu, Sw = góc quét; dương = ngược kim đồng hồ)
    internal sealed class Seg
    {
        public bool IsLine;
        public V2 P, D;
        public double R, A0, Sw, Len;

        public static Seg Line(V2 p, V2 d, double len = 0) => new Seg { IsLine = true, P = p, D = d, Len = len };
        public static Seg Circle(V2 c, double r) => new Seg { P = c, R = r };

        // Đoạn từ p đến q với bulge b; null nếu 2 điểm trùng
        public static Seg Make(V2 p, V2 q, double b)
        {
            double ch = V2.Dist(p, q);
            if (ch < 1e-9) return null;
            if (Math.Abs(b) < 1e-9) return Line(p, (q - p).Unit, ch);
            double sw = 4 * Math.Atan(b), r = ch / (2 * Math.Sin(Math.Abs(sw) / 2));
            var c = V2.Polar(p, V2.Ang(p, q) + (b > 0 ? 1 : -1) * (Math.PI / 2 - Math.Abs(sw) / 2), r);
            return new Seg { P = c, R = r, A0 = V2.Ang(c, p), Sw = sw, Len = r * Math.Abs(sw) };
        }

        public double Dir => Sw < 0 ? -1 : 1;
        public V2 Pt(double u) => IsLine ? P + D * u : V2.Polar(P, A0 + Dir * (u / R), R);
        public V2 Tan(double u)
        {
            if (IsLine) return D;
            double a = A0 + Dir * (u / R);
            return new V2(-Math.Sin(a), Math.Cos(a)) * Dir;
        }

        // Các giá trị u ứng viên của điểm p trên đoạn
        public double[] Par(V2 p)
        {
            if (IsLine) return new[] { V2.Dot(p - P, D) };
            double d = Vg.Norm(Dir * (V2.Ang(P, p) - A0));
            return new[] { R * d, R * (d - Vg.Pi2) };
        }

        public Box Bounds()
        {
            if (!IsLine) return new Box(P.X - R, P.Y - R, P.X + R, P.Y + R);
            return Box.Of(P).Add(Box.Of(Pt(Len)));
        }

        public double Bulge(double du) => IsLine ? 0 : Dir * Math.Tan(du / R / 4);

        // Song song (thẳng) hoặc đồng tâm (cung); cho phép lệch nhỏ vì vẽ tay
        public static bool Para(Seg g, Seg h)
        {
            if (g.IsLine && h.IsLine) return Math.Abs(V2.Cr(g.D, h.D)) < 0.035;
            if (!g.IsLine && !h.IsLine) return V2.Dist(g.P, h.P) < 0.02 * Math.Max(g.R, h.R);
            return false;
        }

        // Giao điểm khi kéo dài vô hạn
        public static List<V2> Ints(Seg a, Seg b)
        {
            if (a.IsLine && b.IsLine)
            {
                double det = V2.Cr(a.D, b.D);
                if (Math.Abs(det) < 1e-12) return new List<V2>();
                return new List<V2> { a.P + a.D * (V2.Cr(b.P - a.P, b.D) / det) };
            }
            if (a.IsLine) return LineCircle(a.P, a.D, b.P, b.R);
            if (b.IsLine) return LineCircle(b.P, b.D, a.P, a.R);
            return CircleCircle(a.P, a.R, b.P, b.R);
        }

        static List<V2> LineCircle(V2 p, V2 u, V2 c, double r)
        {
            var f = p + u * V2.Dot(c - p, u);
            double h = V2.Dist(c, f);
            if (h > r + 1e-9) return new List<V2>();
            if (h > r - 1e-9) return new List<V2> { f };
            double k = Math.Sqrt(r * r - h * h);
            return new List<V2> { f + u * k, f - u * k };
        }

        static List<V2> CircleCircle(V2 c1, double r1, V2 c2, double r2)
        {
            double d = V2.Dist(c1, c2);
            if (d <= 1e-9 || d > r1 + r2 + 1e-9 || d < Math.Abs(r1 - r2) - 1e-9) return new List<V2>();
            double a = (r1 * r1 - r2 * r2 + d * d) / (2 * d), h = Math.Sqrt(Math.Max(0, r1 * r1 - a * a));
            V2 u = (c2 - c1).Unit, n = u.Perp, pm = c1 + u * a;
            if (h < 1e-9) return new List<V2> { pm };
            return new List<V2> { pm + n * h, pm - n * h };
        }
    }

    // 1 đoạn trong chuỗi: S0 = tham số đầu đoạn
    internal sealed class Entry
    {
        public double S0;
        public Seg Sg;
        public Box Bx;
    }

    // Giao điểm giữa 2 chuỗi
    internal readonly struct Hit
    {
        public readonly V2 P;
        public readonly double S1, S2;
        public Hit(V2 p, double s1, double s2) { P = p; S1 = s1; S2 = s2; }
    }

    internal enum ChainKind { Line, Arc, Poly }

    // Chuỗi đoạn của 1 đối tượng, tham số s = độ dài dọc chuỗi (âm hoặc quá Total = phần kéo dài)
    internal sealed class Chain
    {
        public ObjectId En;
        public ChainKind Kind;
        public bool Closed;
        public string Layer;
        public readonly List<Entry> Segs = new List<Entry>();
        public double Total;

        public static bool IsFlat(Entity e)
        {
            Autodesk.AutoCAD.Geometry.Vector3d n;
            if (e is Line l) n = l.Normal;
            else if (e is Arc a) n = a.Normal;
            else if (e is Polyline p) n = p.Normal;
            else return false;
            return n.IsEqualTo(Autodesk.AutoCAD.Geometry.Vector3d.ZAxis, new Autodesk.AutoCAD.Geometry.Tolerance(1e-6, 1e-6));
        }

        // Đọc LINE / ARC / LWPOLYLINE; null nếu không có đoạn nào
        public static Chain From(Entity e)
        {
            var segs = new List<Seg>();
            var c = new Chain { En = e.ObjectId, Layer = e.Layer };
            if (e is Line ln)
            {
                c.Kind = ChainKind.Line;
                var sg = Seg.Make(new V2(ln.StartPoint.X, ln.StartPoint.Y), new V2(ln.EndPoint.X, ln.EndPoint.Y), 0);
                if (sg != null) segs.Add(sg);
            }
            else if (e is Arc ar)
            {
                c.Kind = ChainKind.Arc;
                double sw = Vg.Norm(ar.EndAngle - ar.StartAngle);
                if (sw > 1e-9)
                    segs.Add(new Seg { P = new V2(ar.Center.X, ar.Center.Y), R = ar.Radius, A0 = ar.StartAngle, Sw = sw, Len = ar.Radius * sw });
            }
            else if (e is Polyline pl)
            {
                c.Kind = ChainKind.Poly;
                c.Closed = pl.Closed;
                int n = pl.NumberOfVertices;
                if (n > 1)
                    for (int i = 0; i < (c.Closed ? n : n - 1); i++)
                    {
                        var a = pl.GetPoint2dAt(i);
                        var b = pl.GetPoint2dAt((i + 1) % n);
                        var sg = Seg.Make(new V2(a.X, a.Y), new V2(b.X, b.Y), pl.GetBulgeAt(i));
                        if (sg != null) segs.Add(sg);
                    }
            }
            if (segs.Count == 0) return null;
            foreach (var sg in segs)
            {
                c.Segs.Add(new Entry { S0 = c.Total, Sg = sg, Bx = sg.Bounds() });
                c.Total += sg.Len;
            }
            return c;
        }

        public double Wrap(double s)
        {
            if (!Closed) return s;
            while (s < 0) s += Total;
            while (s >= Total) s -= Total;
            return s;
        }

        // Đoạn chứa tham số s (ngoài phạm vi -> đoạn đầu / cuối để kéo dài)
        Entry At(double s)
        {
            var r = Segs[0];
            foreach (var x in Segs) if (s >= x.S0) r = x;
            return r;
        }

        public V2 Pt(double s) { s = Wrap(s); var x = At(s); return x.Sg.Pt(s - x.S0); }
        public V2 Tan(double s) { s = Wrap(s); var x = At(s); return x.Sg.Tan(s - x.S0); }
        public Seg SegAt(double s) => At(Wrap(s)).Sg;
        public bool IsEnd(Entry x) => !Closed && (ReferenceEquals(x, Segs[0]) || ReferenceEquals(x, Segs[Segs.Count - 1]));
        // Độ kéo dài cần thiết để điểm s nằm trên chuỗi
        public double Ext(double s) => Closed ? 0 : Math.Max(0, -s) + Math.Max(0, s - Total);

        // Tham số của điểm p (chuỗi hở: cho phép kéo dài đầu / cuối); null nếu không nằm trên
        public double? Par(V2 p, double tol)
        {
            double? best = null;
            double be = 0;
            int n = Segs.Count;
            for (int i = 0; i < n; i++)
            {
                var x = Segs[i];
                if (i != 0 && i != n - 1 && !Box.Hit(x.Bx, Box.Of(p), tol)) continue;
                foreach (double u in x.Sg.Par(p))
                {
                    double L = x.Sg.Len;
                    bool ok = u >= -tol && u <= L + tol ? true
                        : Closed ? false
                        : (i == 0 && u < 0) || (i == n - 1 && u > L);
                    if (!ok) continue;
                    double e = V2.Dist(x.Sg.Pt(u), p), ex = u < 0 ? -u : u > L ? u - L : 0;
                    if (e < tol && (best == null || ex < be)) { best = x.S0 + u; be = ex; }
                }
            }
            return best;
        }

        // Giao điểm giữa 2 chuỗi. l1 / l2: đoạn cần xét (null hoặc rỗng = tất cả). virt: cho phép giao ảo ở đoạn đầu / cuối
        public static List<Hit> Ints(Chain c1, Chain c2, List<Entry> l1, List<Entry> l2, bool virt)
        {
            var res = new List<Hit>();
            foreach (var x in l1 != null && l1.Count > 0 ? l1 : c1.Segs)
                foreach (var y in l2 != null && l2.Count > 0 ? l2 : c2.Segs)
                {
                    if (!Box.Hit(x.Bx, y.Bx, 1e-6) && !(virt && (c1.IsEnd(x) || c2.IsEnd(y)))) continue;
                    foreach (var p in Seg.Ints(x.Sg, y.Sg))
                    {
                        double tol = Vg.PTol(p);
                        if (res.Any(q => V2.Dist(q.P, p) < tol)) continue;
                        var s1 = c1.Par(p, tol);
                        var s2 = s1 == null ? null : c2.Par(p, tol);
                        if (s2 != null) res.Insert(0, new Hit(p, s1.Value, s2.Value));
                    }
                }
            return res;
        }
    }
}
