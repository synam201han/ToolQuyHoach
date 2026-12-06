using System;
using System.Collections.Generic;
using System.Linq;

namespace ToolQuyHoach.Rch
{
    // Thuật toán rải cây (không dùng AutoCAD)
    internal struct Pt
    {
        public double X, Y;
        public Pt(double x, double y) { X = x; Y = y; }
    }

    // 1 vòng biên hatch (điểm đầu = điểm cuối) + hộp bao
    internal sealed class Loop
    {
        public List<Pt> P;
        public double X0, Y0, X1, Y1;

        public Loop(List<Pt> p)
        {
            P = p;
            X0 = p.Min(q => q.X); Y0 = p.Min(q => q.Y);
            X1 = p.Max(q => q.X); Y1 = p.Max(q => q.Y);
        }

        public double Area()
        {
            double a = 0;
            for (int i = 0; i + 1 < P.Count; i++) a += P[i].X * P[i + 1].Y - P[i + 1].X * P[i].Y;
            return Math.Abs(a) / 2;
        }
    }

    // Kế hoạch rải: số cây, khoảng cách tâm-tâm tối thiểu, có bị giảm số cây cho đủ tán không
    internal struct RchPlan
    {
        public int N;
        public double MinDist;
        public bool Limited;
    }

    internal sealed class RchScatter
    {
        readonly Random rnd;

        public RchScatter(int? seed = null)
        {
            rnd = seed != null ? new Random(seed.Value) : new Random();
        }

        public double Rand() => rnd.NextDouble();
        public int RandInt(int n) => rnd.Next(n);

        // Số cây theo mật độ (dens cây / basis m²), khoảng cách theo TÁN THẬT hoặc theo mật độ.
        // prio: mật độ quá dày so với tán thì tự giảm số cây, không bao giờ nới khoảng cách
        public static RchPlan Plan(double areaRaw, double unitF, double dens, double basis, double gap, double canopy, double dmin,
                                   double smin, double smax, double avgRadius, bool prio)
        {
            int n = (int)(areaRaw * unitF * unitF * dens / basis + 0.5);
            if (gap <= 0) gap = 0.95;
            if (canopy <= 0) canopy = 0.85;
            if (smin <= 0) smin = 1;
            if (smax <= 0) smax = 1;
            double r = avgRadius * 0.5 * (smin + smax);
            dmin = Math.Abs(dmin);
            double md = dmin > 0 ? dmin : Math.Max(2 * r * canopy, n > 0 ? gap * Math.Sqrt(areaRaw / n) : 0);
            bool lim = false;
            if (md > 0 && prio)
            {
                // sức chứa tối đa của vùng với khoảng cách md (gieo ngẫu nhiên ~ S / (1.25 d²))
                int cap = (int)(areaRaw / (1.25 * md * md));
                if (cap < n) { n = Math.Max(cap, 0); lim = true; }
            }
            return new RchPlan { N = n, MinDist = md, Limited = lim };
        }

        static bool Pip(double x, double y, List<Pt> p)
        {
            bool inside = false;
            for (int i = 0; i + 1 < p.Count; i++)
            {
                Pt a = p[i], b = p[i + 1];
                if ((a.Y > y) != (b.Y > y) && x < a.X + (y - a.Y) * (b.X - a.X) / (b.Y - a.Y)) inside = !inside;
            }
            return inside;
        }

        // Chẵn lẻ qua mọi vòng: nằm trong đảo / lỗ thì không tính
        public static bool Inside(double x, double y, List<Loop> loops)
        {
            bool inside = false;
            foreach (var l in loops)
                if (x >= l.X0 && x <= l.X1 && y >= l.Y0 && y <= l.Y1 && Pip(x, y, l.P)) inside = !inside;
            return inside;
        }

        static double DistSeg(double x, double y, Pt a, Pt b)
        {
            double dx = b.X - a.X, dy = b.Y - a.Y, l2 = dx * dx + dy * dy;
            double t = l2 < 1e-16 ? 0 : Math.Max(0, Math.Min(1, ((x - a.X) * dx + (y - a.Y) * dy) / l2));
            double px = a.X + t * dx - x, py = a.Y + t * dy - y;
            return Math.Sqrt(px * px + py * py);
        }

        static bool FarFromEdge(double x, double y, List<Loop> loops, double d)
        {
            foreach (var l in loops)
            {
                if (x < l.X0 - d || x > l.X1 + d || y < l.Y0 - d || y > l.Y1 + d) continue;
                for (int i = 0; i + 1 < l.P.Count; i++)
                    if (DistSeg(x, y, l.P[i], l.P[i + 1]) < d) return false;
            }
            return true;
        }

        // Rải n điểm trong 1 vùng. mind = khoảng cách tâm-tâm tối thiểu (CỨNG, không nới lỏng) ;
        // edge = lùi mép ; jit = biên độ xê dịch trong ô lưới (0.45 = đều, 1 = tự nhiên)
        public List<Pt> Scatter(List<Loop> loops, double area, int n, double mind, double edge, double jit)
        {
            var pts = new List<Pt>();
            if (n <= 0 || loops.Count == 0) return pts;
            double x0 = loops.Min(l => l.X0), y0 = loops.Min(l => l.Y0), w = loops.Max(l => l.X1) - x0, h = loops.Max(l => l.Y1) - y0;
            double a = Math.Max(area, 1e-9);
            double cs = mind > 0 ? mind : Math.Max(1e-6, Math.Sqrt(a / n));
            var grid = new Dictionary<(long, long), List<Pt>>();

            bool Try(double x, double y)
            {
                if (!Inside(x, y, loops)) return false;
                if (edge > 0 && !FarFromEdge(x, y, loops, edge)) return false;
                long gx = (long)Math.Floor(x / cs), gy = (long)Math.Floor(y / cs);
                if (mind > 0)
                    for (long iy = -1; iy <= 1; iy++)
                        for (long ix = -1; ix <= 1; ix++)
                            if (grid.TryGetValue((gx + ix, gy + iy), out var c))
                                foreach (var q in c)
                                    if ((x - q.X) * (x - q.X) + (y - q.Y) * (y - q.Y) < mind * mind) return false;
                if (!grid.TryGetValue((gx, gy), out var cell)) grid[(gx, gy)] = cell = new List<Pt>();
                var p = new Pt(x, y);
                cell.Add(p);
                pts.Add(p);
                return true;
            }

            // bước 1: gieo theo ô lưới có xê dịch (bám đều, tỷ lệ nhận cao)
            double cw = Math.Max(mind, Math.Sqrt(a / n));
            int nx = Math.Max(1, (int)(0.999 + w / cw)), ny = Math.Max(1, (int)(0.999 + h / cw));
            var cells = new List<(int, int)>(nx * ny);
            for (int i = 0; i < nx; i++)
                for (int j = 0; j < ny; j++) cells.Add((i, j));
            for (int i = cells.Count - 1; i > 0; i--)
            {
                int k = rnd.Next(i + 1);
                var t = cells[i]; cells[i] = cells[k]; cells[k] = t;
            }
            foreach (var (i, j) in cells)
            {
                if (pts.Count >= n) break;
                Try(x0 + cw * (i + 0.5 + jit * (Rand() - 0.5)), y0 + cw * (j + 0.5 + jit * (Rand() - 0.5)));
            }
            // bước 2: gieo ngẫu nhiên bù phần còn thiếu (vẫn giữ nguyên mind)
            int lim = Math.Max(1, n - pts.Count) * 120;
            for (int tries = 0; pts.Count < n && tries < lim; tries++)
                Try(x0 + Rand() * w, y0 + Rand() * h);
            return pts;
        }
    }
}
