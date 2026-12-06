using System;
using System.Collections.Generic;
using System.Linq;

namespace ToolQuyHoach.Gk
{
    // Thuật toán chia khung (không dùng AutoCAD, chạy kiểm tra được ngoài CAD)
    internal struct Cell
    {
        public double X, Y;
        public Cell(double x, double y) { X = x; Y = y; }
    }

    // Khung: hộp bao + kích thước + góc + tâm
    internal sealed class Tile
    {
        public double X0, Y0, X1, Y1, W, H, A, Cx, Cy;

        public static Tile Mk(double x0, double y0, double x1, double y1, double w, double h) =>
            new Tile { X0 = x0, Y0 = y0, X1 = x1, Y1 = y1, W = w, H = h, A = 0, Cx = (x0 + x1) / 2, Cy = (y0 + y1) / 2 };

        public static Tile MkRot(double cx, double cy, double w, double h, double a)
        {
            var t = new Tile { W = w, H = h, A = a, Cx = cx, Cy = cy };
            var p = t.Corners();
            t.X0 = p.Min(q => q.X); t.Y0 = p.Min(q => q.Y);
            t.X1 = p.Max(q => q.X); t.Y1 = p.Max(q => q.Y);
            return t;
        }

        public Cell[] Corners()
        {
            double ca = Math.Cos(A), sa = Math.Sin(A), hw = W / 2, hh = H / 2;
            return new[]
            {
                new Cell(Cx - hw * ca + hh * sa, Cy - hw * sa - hh * ca),
                new Cell(Cx + hw * ca + hh * sa, Cy + hw * sa - hh * ca),
                new Cell(Cx + hw * ca - hh * sa, Cy + hw * sa + hh * ca),
                new Cell(Cx - hw * ca - hh * sa, Cy - hw * sa + hh * ca)
            };
        }

        public bool Has(Cell c) =>
            c.X >= X0 - 1e-9 && c.X <= X1 + 1e-9 && c.Y >= Y0 - 1e-9 && c.Y <= Y1 + 1e-9;
    }

    // Tim tuyến: dãy đỉnh thẳng (Verts) hoặc đường cong (Length + At theo khoảng cách)
    internal sealed class RouteSrc
    {
        public List<Cell> Verts;
        public double Length;
        public Func<double, Cell> At;
    }

    internal sealed class Tiler
    {
        public bool Opt = true, Absb = true;
        public int Iter = 40;
        public int LastUncovered;     // số điểm đất còn hở của phương án vừa chọn (bình thường = 0)
        const int MaxTiles = 5000;
        public Func<double, double, double, double, bool> Hit;   // vùng có đối tượng? (khi không có đường ranh)
        double seed = 20240917.0;

        double Rnd()
        {
            seed = (seed * 1664525.0 + 1013904223.0) % 2147483648.0;
            return seed / 2147483648.0;
        }

        // ---------------------------- tiện ích ----------------------------

        static int Ceil(double x)
        {
            double r = Math.Round(x);
            return (int)(Math.Abs(x - r) < 1e-9 ? r : Math.Ceiling(x));
        }

        static double DAng(double a, double b)
        {
            double d = b - a;
            while (d > Math.PI) d -= 2 * Math.PI;
            while (d < -Math.PI) d += 2 * Math.PI;
            return d;
        }

        static double Tan(double a)
        {
            double c = Math.Cos(a);
            return Math.Abs(c) < 1e-6 ? 1e6 : Math.Sin(a) / c;
        }

        static double Dist(Cell a, Cell b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));
        static double Ang(Cell a, Cell b) => Math.Atan2(b.Y - a.Y, b.X - a.X);

        static double Step(double s, double ovm)
        {
            double st = s - ovm;
            return st <= 1e-9 ? s / 2 : st;
        }

        // Số khung cần để phủ chiều dài L bằng khung cạnh s, phủ bì ovm
        static int NCover(double L, double s, double ovm) => Math.Max(1, Ceil((L - ovm) / Step(s, ovm)));

        // Dãy giá trị giảm dần -> các cụm (trên, dưới), cắt ở chỗ trống rộng hơn gap
        static List<(double top, double bot)> Clusters(List<double> vals, double gap)
        {
            var o = new List<(double, double)>();
            if (vals.Count == 0) return o;
            double top = vals[0], prev = vals[0];
            for (int i = 1; i < vals.Count; i++)
            {
                if (prev - vals[i] > gap) { o.Add((top, prev)); top = vals[i]; }
                prev = vals[i];
            }
            o.Add((top, prev));
            return o;
        }

        static bool CellsIn(List<Cell> cells, double x0, double y0, double x1, double y1)
        {
            foreach (var c in cells)
                if (c.X >= x0 - 1e-9 && c.X <= x1 + 1e-9 && c.Y >= y0 - 1e-9 && c.Y <= y1 + 1e-9) return true;
            return false;
        }

        // ---------------------------- hình học ranh ----------------------------

        static List<double> RowX(List<Cell> pts, double y)
        {
            var res = new List<double>();
            var p1 = pts[pts.Count - 1];
            foreach (var p2 in pts)
            {
                if ((p1.Y > y && p2.Y <= y) || (p1.Y <= y && p2.Y > y))
                    res.Add(p1.X + (y - p1.Y) * (p2.X - p1.X) / (p2.Y - p1.Y));
                p1 = p2;
            }
            res.Sort();
            return res;
        }

        public static bool PtInPoly(double x, double y, List<Cell> pts)
        {
            bool inside = false;
            var p1 = pts[pts.Count - 1];
            foreach (var p2 in pts)
            {
                if ((p1.Y > y && p2.Y <= y) || (p1.Y <= y && p2.Y > y))
                    if (x < p1.X + (y - p1.Y) * (p2.X - p1.X) / (p2.Y - p1.Y)) inside = !inside;
                p1 = p2;
            }
            return inside;
        }

        // Tâm các ô vuông nhỏ nằm trong ranh + các điểm trên ranh = "điểm đất" cần phủ
        public static List<Cell> NeedCells(List<Cell> pts, double xmin, double ymin, double xmax, double ymax, double cs)
        {
            int nx = Math.Max(1, Ceil((xmax - xmin) / cs)), ny = Math.Max(1, Ceil((ymax - ymin) / cs));
            var lst = new List<Cell>();
            for (int j = 0; j < ny; j++)
            {
                double y = ymin + (j + 0.5) * cs;
                var xs = RowX(pts, y);
                for (int k = 0; k + 1 < xs.Count; k += 2)
                {
                    int i0 = Math.Max(0, Ceil((xs[k] - xmin) / cs - 0.5));
                    int i1 = Math.Min(nx - 1, (int)Math.Floor((xs[k + 1] - xmin) / cs - 0.5 + 1e-9));
                    for (int i = i0; i <= i1; i++) lst.Add(new Cell(xmin + (i + 0.5) * cs, y));
                }
            }
            lst.AddRange(pts);
            return lst;
        }

        // Tờ giấy đủ phủ vùng: ước lượng số ô lưới quét ranh cho khỏi quá nặng
        public static double CellSize(double w, double h, double twA, double thA)
        {
            double cs = Math.Min(twA, thA) / 8.0;
            while ((double)Ceil(w / cs) * Ceil(h / cs) > 12000.0) cs *= 1.4;
            return cs;
        }

        // ---------------------------- lưới thẳng hàng ----------------------------

        List<Tile> Grid(double xmin, double ymin, double xmax, double ymax, double tw, double th, double ovm)
        {
            double W = xmax - xmin, H = ymax - ymin, stx = Step(tw, ovm), sty = Step(th, ovm);
            int cols = Math.Max(1, Ceil((W - ovm) / stx)), rows = Math.Max(1, Ceil((H - ovm) / sty));
            double offx = xmin - (cols * stx + ovm - W) / 2, offy = ymax + (rows * sty + ovm - H) / 2;
            var lst = new List<Tile>();
            for (int j = 0; j < rows; j++)
                for (int i = 0; i < cols; i++)
                {
                    double x0 = offx + i * stx, y1 = offy - j * sty;
                    if (Hit == null || Hit(x0, y1 - th, x0 + tw, y1)) lst.Add(Tile.Mk(x0, y1 - th, x0 + tw, y1, tw, th));
                }
            return lst;
        }

        static List<(int i, int j)> GridHits(List<Cell> cells, double ox, double oy, double stx, double sty, int ni, int nj, bool[] flags)
        {
            Array.Clear(flags, 0, flags.Length);
            var res = new List<(int, int)>();
            foreach (var c in cells)
            {
                int i = (int)((c.X - ox) / stx), j = (int)((c.Y - oy) / sty);
                if (i < 0 || i >= ni || j < 0 || j >= nj) continue;
                int idx = j * ni + i;
                if (flags[idx]) continue;
                flags[idx] = true;
                res.Add((i, j));
            }
            return res;
        }

        // Đánh số: hàng trên trước, trong hàng từ trái sang phải
        static List<Tile> HitsToTiles(List<(int i, int j)> hits, double ox, double oy, double stx, double sty, double tw, double th) =>
            hits.OrderByDescending(h => h.j).ThenBy(h => h.i).Select(h =>
            {
                double x0 = ox + h.i * stx, y0 = oy + h.j * sty;
                return Tile.Mk(x0, y0, x0 + tw, y0 + th, tw, th);
            }).ToList();

        // Lưới đặt theo TÂM trang đầu tiên do người dùng chọn
        List<Tile> GridAnchor(List<Cell> cells, double xmin, double ymin, double xmax, double ymax, double tw, double th, double ovm, Cell a)
        {
            double stx = Step(tw, ovm), sty = Step(th, ovm), ox = a.X - tw / 2, oy = a.Y - th / 2;
            while (ox > xmin) ox -= stx;
            while (oy > ymin) oy -= sty;
            int ni = 2 + Ceil((xmax - ox) / stx), nj = 2 + Ceil((ymax - oy) / sty);
            if (cells != null)
                return HitsToTiles(GridHits(cells, ox, oy, stx, sty, ni, nj, new bool[ni * nj]), ox, oy, stx, sty, tw, th);
            var lst = new List<Tile>();
            for (int j = nj - 1; j >= 0; j--)
                for (int i = 0; i < ni; i++)
                {
                    double x0 = ox + i * stx, y0 = oy + j * sty;
                    if (Hit == null || Hit(x0, y0, x0 + tw, y0 + th)) lst.Add(Tile.Mk(x0, y0, x0 + tw, y0 + th, tw, th));
                }
            return lst;
        }

        // Trượt lưới ns x ns vị trí, lấy vị trí ít khung nhất
        static List<Tile> BestGrid(List<Cell> cells, double xmin, double ymin, double xmax, double ymax, double tw, double th, double ovm, int ns)
        {
            double stx = Step(tw, ovm), sty = Step(th, ovm);
            int ni = 3 + Ceil((xmax - xmin) / stx), nj = 3 + Ceil((ymax - ymin) / sty);
            var flags = new bool[ni * nj];
            List<(int, int)> best = null;
            double bx = 0, by = 0;
            for (int dx = 0; dx < ns; dx++)
            {
                double ox = xmin - stx * dx / ns;
                for (int dy = 0; dy < ns; dy++)
                {
                    double oy = ymin - sty * dy / ns;
                    var hits = GridHits(cells, ox, oy, stx, sty, ni, nj, flags);
                    if (best == null || hits.Count < best.Count) { best = hits; bx = ox; by = oy; }
                }
            }
            return HitsToTiles(best, bx, by, stx, sty, tw, th);
        }

        List<Tile> OneGrid(List<Cell> cells, double xmin, double ymin, double xmax, double ymax, double tw, double th, double ovm, Cell? apt)
        {
            if (apt != null) return GridAnchor(cells, xmin, ymin, xmax, ymax, tw, th, ovm, apt.Value);
            return cells != null ? BestGrid(cells, xmin, ymin, xmax, ymax, tw, th, ovm, 6) : Grid(xmin, ymin, xmax, ymax, tw, th, ovm);
        }

        // ---------------------------- bám hành lang ----------------------------

        static List<Tile> ColTiles(List<Cell> cells, double w, double h, double ovm, double phase)
        {
            double sx = Step(w, ovm), sy = Step(h, ovm), x = cells.Min(c => c.X) - phase, xmax = cells.Max(c => c.X);
            var lst = new List<Tile>();
            while (x < xmax + 1e-9 && lst.Count < MaxTiles)
            {
                double xc = x;
                var sub = cells.Where(c => c.X >= xc - 1e-9 && c.X < xc + sx).ToList();
                if (sub.Count > 0)
                {
                    var ys = sub.Select(c => c.Y).OrderByDescending(v => v).ToList();
                    foreach (var cl in Clusters(ys, sy))
                    {
                        int nrow = NCover(cl.top - cl.bot, h, ovm);
                        double yt = cl.top + (nrow * sy + ovm - (cl.top - cl.bot)) / 2;
                        for (int k = 0; k < nrow && lst.Count < MaxTiles; k++)
                        {
                            double y1 = yt - k * sy;
                            if (CellsIn(sub, x, y1 - h, x + w, y1)) lst.Add(Tile.Mk(x, y1 - h, x + w, y1, w, h));
                        }
                    }
                }
                x += sx;
            }
            return lst;
        }

        static List<Tile> ColBest(List<Cell> cells, double w, double h, double ovm)
        {
            List<Tile> best = null;
            for (int k = 0; k < 4; k++)
            {
                var t = ColTiles(cells, w, h, ovm, (w - ovm) * k / 4.0);
                if (t.Count > 0 && (best == null || t.Count < best.Count)) best = t;
            }
            return best;
        }

        static List<Tile> RowTiles(List<Cell> cells, double w, double h, double ovm)
        {
            double sx = Step(w, ovm), sy = Step(h, ovm);
            var lst = new List<Tile>();
            foreach (var cy in Clusters(cells.Select(c => c.Y).OrderByDescending(v => v).ToList(), sy))
            {
                int nrow = NCover(cy.top - cy.bot, h, ovm);
                double yt = cy.top + (nrow * sy + ovm - (cy.top - cy.bot)) / 2;
                for (int j = 0; j < nrow && lst.Count < MaxTiles; j++)
                {
                    double y1 = yt - j * sy, y0 = y1 - sy;
                    var band = cells.Where(c => c.Y <= y1 + 1e-9 && c.Y > y0 - 1e-9).ToList();
                    if (band.Count == 0) continue;
                    foreach (var cx in Clusters(band.Select(c => c.X).OrderByDescending(v => v).ToList(), sx))
                    {
                        int ncol = NCover(cx.top - cx.bot, w, ovm);
                        double xs0 = cx.bot - (ncol * sx + ovm - (cx.top - cx.bot)) / 2;
                        for (int k = 0; k < ncol && lst.Count < MaxTiles; k++)
                        {
                            double x = xs0 + k * sx;
                            if (CellsIn(band, x, y1 - h, x + w, y1)) lst.Add(Tile.Mk(x, y1 - h, x + w, y1, w, h));
                        }
                    }
                }
            }
            return lst;
        }

        // ---------------- quy hoạch động: cột dọc tự chọn khung ngang / đứng ----------------

        sealed class Bins
        {
            public double X0, X1, Q;
            public const int Nb = 400;
            public double[] Min = new double[Nb], Max = new double[Nb];
        }

        static Bins MkBins(List<Cell> cells)
        {
            var b = new Bins { X0 = cells.Min(c => c.X), X1 = cells.Max(c => c.X) };
            b.Q = Math.Max(1e-9, b.X1 - b.X0) / Bins.Nb;
            for (int i = 0; i < Bins.Nb; i++) { b.Min[i] = 1e30; b.Max[i] = -1e30; }
            foreach (var c in cells)
            {
                int idx = Math.Min(Bins.Nb - 1, Math.Max(0, (int)((c.X - b.X0) / b.Q)));
                if (c.Y < b.Min[idx]) b.Min[idx] = c.Y;
                if (c.Y > b.Max[idx]) b.Max[idx] = c.Y;
            }
            return b;
        }

        static (double lo, double hi)? BinRange(Bins b, double x, double xe)
        {
            int i0 = Math.Max(0, (int)((x - b.X0) / b.Q)), i1 = Math.Min(Bins.Nb - 1, (int)((xe - b.X0) / b.Q));
            double lo = 1e30, hi = -1e30;
            for (int i = i0; i <= i1; i++)
            {
                if (b.Min[i] < lo) lo = b.Min[i];
                if (b.Max[i] > hi) hi = b.Max[i];
            }
            if (lo > hi) return null;
            return (lo, hi);
        }

        // F(x) = (số khung ít nhất từ x về cuối, bề rộng nên chọn ở cột đầu)
        static (int n, double? w) Dp(double x, double xend, double A, double B, double ovm, Bins bins, Dictionary<long, (int, double?)> memo)
        {
            if (x >= xend) return (0, null);
            long key = (long)((x - bins.X0) / Math.Max(1e-9, (Math.Min(A, B) - ovm) / 1000.0));
            if (memo.TryGetValue(key, out var m)) return m;
            (int n, double? w) best = (int.MaxValue, null);
            foreach (var (w, h) in new[] { (A, B), (B, A) })
            {
                double sx = Math.Max(1e-6, w - ovm);
                var rg = BinRange(bins, x, x + sx - 1e-9);
                int c = rg != null ? NCover(rg.Value.hi - rg.Value.lo, h, ovm) : 0;
                int n = c + Dp(x + sx, xend, A, B, ovm, bins, memo).n;
                if (n < best.n) best = (n, w);
            }
            memo[key] = best;
            return best;
        }

        static List<Tile> DpTiles(List<Cell> cells, double A, double B, double ovm, double phase)
        {
            var bins = MkBins(cells);
            double x = bins.X0 - phase, xend = bins.X1 + 1e-9;
            if ((xend - x) / Math.Max(1e-9, Math.Min(A, B) - ovm) > 250.0) return null;   // vùng quá rộng so với khổ giấy
            var memo = new Dictionary<long, (int, double?)>();
            var lst = new List<Tile>();
            while (x < xend && lst.Count < MaxTiles)
            {
                var r = Dp(x, xend, A, B, ovm, bins, memo);
                if (r.w == null) break;
                double w = r.w.Value, h = Math.Abs(w - A) <= 1e-9 ? B : A, sx = Math.Max(1e-6, w - ovm), xc = x;
                var sub = cells.Where(c => c.X >= xc - 1e-9 && c.X < xc + sx).ToList();
                if (sub.Count > 0)
                {
                    foreach (var cl in Clusters(sub.Select(c => c.Y).OrderByDescending(v => v).ToList(), h - ovm))
                    {
                        int nrow = NCover(cl.top - cl.bot, h, ovm);
                        double yt = cl.top + (nrow * (h - ovm) + ovm - (cl.top - cl.bot)) / 2;
                        for (int k = 0; k < nrow && lst.Count < MaxTiles; k++)
                        {
                            double y1 = yt - k * (h - ovm);
                            if (CellsIn(sub, x, y1 - h, x + w, y1)) lst.Add(Tile.Mk(x, y1 - h, x + w, y1, w, h));
                        }
                    }
                }
                x += sx;
            }
            return lst;
        }

        static List<Tile> DpBest(List<Cell> cells, double A, double B, double ovm)
        {
            List<Tile> best = null;
            var flip = cells.Select(c => new Cell(c.Y, c.X)).ToList();
            for (int k = 0; k < 4; k++)
            {
                double ph = Math.Max(1e-9, Math.Min(A, B) - ovm) * k / 4.0;
                var t = DpTiles(cells, A, B, ovm, ph);
                if (t != null && t.Count > 0 && (best == null || t.Count < best.Count)) best = t;
                t = DpTiles(flip, A, B, ovm, ph)?.Select(r => Tile.Mk(r.Y0, r.X0, r.Y1, r.X1, r.H, r.W)).ToList();
                if (t != null && t.Count > 0 && (best == null || t.Count < best.Count)) best = t;
            }
            return best;
        }

        // ---------------- lưới nhị phân: ô (i, j) còn CẦN được phủ ----------------

        sealed class Gr
        {
            public double Ox, Oy, G;
            public int Nx, Ny;
            public int[] Flg;
            public List<int> Keys = new List<int>();
        }

        struct Box { public int I0, I1, J0, J1; }

        static Gr GrMake(List<Cell> cells, double sh, double ovm)
        {
            double x0 = cells.Min(c => c.X), x1 = cells.Max(c => c.X), y0 = cells.Min(c => c.Y), y1 = cells.Max(c => c.Y);
            double g = Math.Max(1e-9, sh - ovm) / 4.0;
            while ((3 + (x1 - x0) / g) * (3 + (y1 - y0) / g) > 5000.0) g *= 1.25;
            var gr = new Gr { G = g, Nx = 3 + Ceil((x1 - x0) / g), Ny = 3 + Ceil((y1 - y0) / g), Ox = x0 - g, Oy = y0 - g };
            gr.Flg = new int[gr.Nx * gr.Ny];
            foreach (var c in cells)
            {
                int i = (int)((c.X - gr.Ox) / g), j = (int)((c.Y - gr.Oy) / g);
                if (i < 0 || i >= gr.Nx || j < 0 || j >= gr.Ny) continue;
                int k = j * gr.Nx + i;
                if (gr.Flg[k] == 0) { gr.Flg[k] = 1; gr.Keys.Add(k); }
            }
            return gr;
        }

        static void GrReset(Gr gr)
        {
            foreach (var k in gr.Keys) gr.Flg[k] = 1;
        }

        // Các ô NẰM TRỌN trong hình chữ nhật thực
        static Box? GrBox(Gr gr, double x0, double y0, double x1, double y1)
        {
            int i0 = Math.Max(0, Ceil((x0 - gr.Ox) / gr.G - 1e-7)), i1 = Math.Min(gr.Nx - 1, (int)((x1 - gr.Ox) / gr.G + 1e-7) - 1);
            int j0 = Math.Max(0, Ceil((y0 - gr.Oy) / gr.G - 1e-7)), j1 = Math.Min(gr.Ny - 1, (int)((y1 - gr.Oy) / gr.G + 1e-7) - 1);
            if (i0 > i1 || j0 > j1) return null;
            return new Box { I0 = i0, I1 = i1, J0 = j0, J1 = j1 };
        }

        static int GrCnt(Gr gr, Box? b)
        {
            if (b == null) return 0;
            int n = 0;
            for (int j = b.Value.J0; j <= b.Value.J1; j++)
                for (int i = b.Value.I0; i <= b.Value.I1; i++) n += gr.Flg[j * gr.Nx + i];
            return n;
        }

        static void GrClr(Gr gr, Box? b)
        {
            if (b == null) return;
            for (int j = b.Value.J0; j <= b.Value.J1; j++)
                for (int i = b.Value.I0; i <= b.Value.I1; i++) gr.Flg[j * gr.Nx + i] = 0;
        }

        // Thứ tự quét: 0 trên-trái, 1 trên-phải, 2 dưới-trái, 3 dưới-phải
        static List<int> GrOrder(Gr gr, int dir)
        {
            int nx = gr.Nx;
            var q = dir < 2 ? gr.Keys.OrderByDescending(k => k / nx) : gr.Keys.OrderBy(k => k / nx);
            return (dir == 1 || dir == 3 ? q.ThenByDescending(k => k % nx) : q.ThenBy(k => k % nx)).ToList();
        }

        // ---------------- giao nhau ----------------

        // Diện tích GIAO THẬT của 2 khung (2 khung kề nhau được chung đúng bằng phủ bì)
        static double OvlCore(double x0, double y0, double x1, double y1, Tile b, double ovm)
        {
            double m = 0.5 * ovm;
            double dx = Math.Min(x1 - m, b.X1 - m) - Math.Max(x0 + m, b.X0 + m);
            double dy = Math.Min(y1 - m, b.Y1 - m) - Math.Max(y0 + m, b.Y0 + m);
            return dx > 1e-7 && dy > 1e-7 ? dx * dy : 0;
        }

        static double OvlCore(Tile a, Tile b, double ovm) => OvlCore(a.X0, a.Y0, a.X1, a.Y1, b, ovm);

        public static double OvlSum(List<Tile> t, double ovm)
        {
            double s = 0;
            for (int i = 0; i < t.Count; i++)
                for (int j = i + 1; j < t.Count; j++) s += OvlCore(t[i], t[j], ovm);
            return s;
        }

        static bool HasOvl(List<Tile> t, double ovm) => OvlSum(t, ovm) > 1e-6;

        static double HitAny(double x0, double y0, double x1, double y1, IEnumerable<Tile> nb, double ovm)
        {
            double s = 0;
            foreach (var o in nb) s += OvlCore(x0, y0, x1, y1, o, ovm);
            return s;
        }

        static List<Tile> Near(double cx, double cy, double w, double h, IEnumerable<Tile> lst, double k) =>
            lst.Where(o => Math.Abs(o.Cx - cx) < k * (w + o.W) && Math.Abs(o.Cy - cy) < k * (h + o.H)).ToList();

        // ---------------- tham lam phủ lớn nhất, neo ngẫu nhiên ----------------

        sealed class Ev
        {
            public int Rank, NegCnt;
            public double Ov, Tx, Ty, W, H;
            public Box? Bx;

            public bool Lt(Ev b)
            {
                if (Rank != b.Rank) return Rank < b.Rank;
                if (NegCnt != b.NegCnt) return NegCnt < b.NegCnt;
                return Ov < b.Ov - 1e-9;
            }
        }

        // hạng 9: không phủ được ô nào ; 1: còn giao khung khác ; 0: sạch
        static Ev GgEv(double tx, double ty, double ww, double hh, double we, double he, Gr gr, List<Tile> nb, double ovm)
        {
            double ov = HitAny(tx, ty - hh, tx + ww, ty, nb, ovm);
            var bx = GrBox(gr, tx, ty - he, tx + we, ty);
            int cnt = GrCnt(gr, bx);
            return new Ev { Rank = cnt < 1 ? 9 : ov > 1e-6 ? 1 : 0, NegCnt = -cnt, Ov = ov, Tx = tx, Ty = ty, Bx = bx, W = ww, H = hh };
        }

        List<Tile> GrGreedy(Gr gr, List<int> order, double w, double h, double ovm, bool jit)
        {
            double ox = gr.Ox, oy = gr.Oy, g = gr.G;
            int nx = gr.Nx;
            var lst = new List<Tile>();
            foreach (int k in order)
            {
                if (lst.Count >= MaxTiles) break;
                if (gr.Flg[k] == 0) continue;
                int i = k % nx, j = k / nx;
                double sx0 = ox + i * g, sx1 = sx0 + g, sy0 = oy + j * g, sy1 = sy0 + g;
                Ev best = null;
                foreach (var (ww, hh) in new[] { (w, h), (h, w) })
                {
                    double we = Math.Max(g, ww - ovm), he = Math.Max(g, hh - ovm);
                    double lox = sx1 - we, hix = sx0, loy = sy1, hiy = sy0 + he;
                    // chỉ xét 3 khung đặt gần nhất
                    var nb = new List<Tile>();
                    for (int q = lst.Count - 1; q >= 0 && nb.Count < 3; q--)
                    {
                        var o = lst[q];
                        if (Math.Abs(o.Cx - sx0) < 1.2 * (ww + o.W) && Math.Abs(o.Cy - sy0) < 1.2 * (hh + o.H)) nb.Add(o);
                    }
                    var xs = new List<double> { hix, lox };
                    var ys = new List<double> { loy, hiy };
                    if (jit)
                    {
                        xs.Add(lox + Rnd() * (hix - lox));
                        ys.Add(loy + Rnd() * (hiy - loy));
                    }
                    foreach (var o in nb)
                    {
                        foreach (var v in new[] { o.X1 - ovm, o.X0 - ww + ovm })
                            if (v >= lox - 1e-9 && v <= hix + 1e-9) xs.Add(Math.Min(Math.Max(v, lox), hix));
                        foreach (var v in new[] { o.Y1 + hh - ovm, o.Y0 + ovm })
                            if (v >= loy - 1e-9 && v <= hiy + 1e-9) ys.Add(Math.Min(Math.Max(v, loy), hiy));
                    }
                    double tx = hix, ty = loy;
                    var cur = GgEv(tx, ty, ww, hh, we, he, gr, nb, ovm);
                    foreach (var v in xs)
                    {
                        var c = GgEv(v, ty, ww, hh, we, he, gr, nb, ovm);
                        if (c.Lt(cur)) { cur = c; tx = v; }
                    }
                    foreach (var v in ys)
                    {
                        var c = GgEv(tx, v, ww, hh, we, he, gr, nb, ovm);
                        if (c.Lt(cur)) { cur = c; ty = v; }
                    }
                    if (best == null || cur.Lt(best)) best = cur;
                }
                GrClr(gr, best.Bx);
                gr.Flg[k] = 0;      // ô mốc luôn được xóa để vòng lặp tiến lên (Repair vá nếu còn hở)
                lst.Add(Tile.Mk(best.Tx, best.Ty - best.H, best.Tx + best.W, best.Ty, best.W, best.H));
            }
            return lst;
        }

        // Chạy nhiều lượt: ưu tiên lượt KHÔNG có khung giao nhau, rồi tới ít giấy
        List<Tile> GrAnneal(Gr gr, double w, double h, double ovm, int iter)
        {
            var ords = Enumerable.Range(0, 4).Select(d => GrOrder(gr, d)).ToList();
            List<Tile> best = null;
            bool bo = false;
            for (int k = 0; k < iter; k++)
            {
                GrReset(gr);
                var t = GrGreedy(gr, ords[k % 4], w, h, ovm, k >= 4);
                if (t.Count == 0) continue;
                bool o1 = HasOvl(t, ovm);
                if (best == null || (bo && !o1) || (bo == o1 && t.Count < best.Count)) { best = t; bo = o1; }
            }
            GrReset(gr);
            return best;
        }

        // ---------------- chia vùng thành các chữ nhật lớn nhất ----------------

        // Hình chữ nhật ĐẶC lớn nhất trong lưới hiện tại -> (i0, j0, rộng, cao)
        static (int i0, int j0, int rw, int rh)? GrMaxRect(Gr gr)
        {
            int nx = gr.Nx, ny = gr.Ny, area = 0;
            var hgt = new int[nx];
            (int, int, int, int)? best = null;
            var st = new Stack<(int s, int h)>();
            for (int j = 0; j < ny; j++)
            {
                int row = j * nx;
                for (int i = 0; i < nx; i++) hgt[i] = gr.Flg[row + i] == 1 ? hgt[i] + 1 : 0;
                st.Clear();
                for (int i = 0; i <= nx; i++)
                {
                    int h = i == nx ? 0 : hgt[i], s = i;
                    while (st.Count > 0 && st.Peek().h >= h)
                    {
                        var top = st.Pop();
                        s = top.s;
                        if (top.h * (i - s) > area)
                        {
                            area = top.h * (i - s);
                            best = (s, j + 1 - top.h, i - s, top.h);
                        }
                    }
                    if (h > 0) st.Push((s, h));
                }
            }
            return best;
        }

        // Rải giấy cho từng chữ nhật. Khung sẽ GIAO khung đã đặt thì bỏ qua, để vòng sau lo.
        // fx = true: ép đúng hướng (w x h) ; false: mỗi chữ nhật tự chọn hướng
        static List<Tile> GrMr(Gr gr, double w, double h, double ovm, bool fx)
        {
            GrReset(gr);
            double ox = gr.Ox, oy = gr.Oy, g = gr.G;
            var lst = new List<Tile>();
            for (int guard = 0; lst.Count < MaxTiles && guard < 4 * MaxTiles; guard++)
            {
                var r = GrMaxRect(gr);
                if (r == null) break;
                double x0 = ox + r.Value.i0 * g, y0 = oy + r.Value.j0 * g, x1 = x0 + r.Value.rw * g, y1 = y0 + r.Value.rh * g;
                double W = x1 - x0, H = y1 - y0;
                double ww = w, hh = h;
                int nc = NCover(W, w, ovm), nr = NCover(H, h, ovm);
                if (!fx)
                {
                    int nc2 = NCover(W, h, ovm), nr2 = NCover(H, w, ovm);
                    if (nc2 * nr2 < nc * nr) { ww = h; hh = w; nc = nc2; nr = nr2; }
                }
                double we = Math.Max(1e-9, ww - ovm), he = Math.Max(1e-9, hh - ovm);
                double tx = x0 - (nc * we + ovm - W) / 2, ty = y1 + (nr * he + ovm - H) / 2;
                int placed = 0, fbCnt = 0;
                Tile fb = null;
                Box? fbBox = null;
                for (int k = 0; k < nc; k++)
                    for (int m = 0; m < nr; m++)
                    {
                        double px = tx + k * we, py = ty - m * he;
                        var bx = GrBox(gr, px, py - he, px + we, py);
                        int cnt = GrCnt(gr, bx);
                        if (cnt <= 0) continue;
                        var cand = Tile.Mk(px, py - hh, px + ww, py, ww, hh);
                        if (HitAny(cand.X0, cand.Y0, cand.X1, cand.Y1, lst, ovm) <= 1e-6)
                        {
                            GrClr(gr, bx);
                            lst.Add(cand);
                            placed++;
                        }
                        else if (fb == null || cnt > fbCnt) { fb = cand; fbCnt = cnt; fbBox = bx; }
                    }
                if (placed == 0)
                {
                    if (fb == null) break;
                    GrClr(gr, fbBox);
                    lst.Add(fb);
                }
            }
            GrReset(gr);
            return lst;
        }

        // ---------------- chỉ mục ô lưới cho điểm đất ----------------

        sealed class Bk
        {
            public double X0, Y0, Bw, Bh;
            public const int N = 8;
            public List<Cell>[] Arr = new List<Cell>[N * N];

            public Bk(List<Cell> cells)
            {
                X0 = cells.Min(c => c.X);
                Y0 = cells.Min(c => c.Y);
                Bw = Math.Max(1e-9, cells.Max(c => c.X) - X0) / N;
                Bh = Math.Max(1e-9, cells.Max(c => c.Y) - Y0) / N;
                for (int i = 0; i < Arr.Length; i++) Arr[i] = new List<Cell>();
                foreach (var c in cells)
                    Arr[Math.Min(N - 1, Math.Max(0, (int)((c.Y - Y0) / Bh))) * N + Math.Min(N - 1, Math.Max(0, (int)((c.X - X0) / Bw)))].Add(c);
            }

            // Các điểm thuộc các ô có thể nằm trong hình chữ nhật
            public IEnumerable<Cell> In(double x0, double y0, double x1, double y1)
            {
                int i0 = x0 < X0 ? 0 : Math.Min(N - 1, (int)((x0 - X0) / Bw)), i1 = x1 < X0 ? -1 : Math.Min(N - 1, (int)((x1 - X0) / Bw));
                int j0 = y0 < Y0 ? 0 : Math.Min(N - 1, (int)((y0 - Y0) / Bh)), j1 = y1 < Y0 ? -1 : Math.Min(N - 1, (int)((y1 - Y0) / Bh));
                for (int j = j0; j <= j1; j++)
                    for (int i = i0; i <= i1; i++)
                        foreach (var c in Arr[j * N + i]) yield return c;
            }
        }

        static List<Tile> TilesIn(List<Tile> tiles, double x0, double y0, double x1, double y1) =>
            tiles.Where(o => o.X0 < x1 + 1e-9 && o.X1 > x0 - 1e-9 && o.Y0 < y1 + 1e-9 && o.Y1 > y0 - 1e-9).ToList();

        static bool AnyAngled(List<Tile> t) => t.Any(r => Math.Abs(r.A) > 1e-9);

        // Bỏ khung mà toàn bộ phần đất của nó đã được khung khác phủ
        static List<Tile> Prune(List<Tile> tiles, List<Cell> cells, Bk bk)
        {
            if (tiles == null || cells == null || tiles.Count < 2 || AnyAngled(tiles)) return tiles;
            if (bk == null) bk = new Bk(cells);
            var keep = new List<Tile>(tiles);
            foreach (var r in tiles)
            {
                var nb = TilesIn(keep, r.X0, r.Y0, r.X1, r.Y1).Where(q => !ReferenceEquals(q, r)).ToList();
                bool uniq = false;
                foreach (var p in bk.In(r.X0, r.Y0, r.X1, r.Y1))
                    if (r.Has(p) && !nb.Any(q => q.Has(p))) { uniq = true; break; }
                if (!uniq) keep.Remove(r);
            }
            return keep.Count > 0 ? keep : tiles;
        }

        // Đánh số: tờ 1 ở góc dưới cùng bên phải: hàng dưới trước, trong hàng từ phải sang trái (so sánh có dung sai -> không dùng List.Sort)
        static List<Tile> SortTiles(List<Tile> t, double tol)
        {
            bool Lt(Tile a, Tile b)
            {
                if (b.Cy - a.Cy > tol) return true;
                if (a.Cy - b.Cy > tol) return false;
                return a.Cx - b.Cx > 1e-9;
            }
            var o = new List<Tile>(t);
            for (int i = 1; i < o.Count; i++)
            {
                var v = o[i];
                int j = i - 1;
                while (j >= 0 && Lt(v, o[j])) { o[j + 1] = o[j]; j--; }
                o[j + 1] = v;
            }
            return o;
        }

        // ---------------- hút mẩu thừa ----------------

        sealed class Bb
        {
            public double X0, Y0, X1, Y1;
            public static Bb Add(Bb b, double x, double y) =>
                b == null ? new Bb { X0 = x, Y0 = y, X1 = x, Y1 = y }
                          : new Bb { X0 = Math.Min(b.X0, x), Y0 = Math.Min(b.Y0, y), X1 = Math.Max(b.X1, x), Y1 = Math.Max(b.Y1, y) };
            public static Bb Mrg(Bb a, Bb b) =>
                a == null ? b : b == null ? a
                : new Bb { X0 = Math.Min(a.X0, b.X0), Y0 = Math.Min(a.Y0, b.Y0), X1 = Math.Max(a.X1, b.X1), Y1 = Math.Max(a.Y1, b.Y1) };
        }

        // Với mỗi điểm đất: số khung phủ + chỉ số 2 khung đầu
        static List<(double x, double y, int n, int a, int b)> CovMap(List<Tile> tiles, Bk bk)
        {
            var o = new List<(double, double, int, int, int)>();
            for (int jj = 0; jj < Bk.N; jj++)
                for (int ii = 0; ii < Bk.N; ii++)
                {
                    var ps = bk.Arr[jj * Bk.N + ii];
                    if (ps.Count == 0) continue;
                    double x0 = bk.X0 + ii * bk.Bw, y0 = bk.Y0 + jj * bk.Bh;
                    var nb = new List<int>();
                    for (int q = 0; q < tiles.Count; q++)
                    {
                        var t = tiles[q];
                        if (t.X0 < x0 + bk.Bw + 1e-9 && t.X1 > x0 - 1e-9 && t.Y0 < y0 + bk.Bh + 1e-9 && t.Y1 > y0 - 1e-9) nb.Add(q);
                    }
                    foreach (var p in ps)
                    {
                        int n = 0, a = -1, b = -1;
                        foreach (int q in nb)
                            if (tiles[q].Has(p))
                            {
                                n++;
                                if (a == -1) a = q; else if (b == -1) b = q;
                            }
                        o.Add((p.X, p.Y, n, a, b));
                    }
                }
            return o;
        }

        // Bỏ tờ giấy chỉ phủ mẩu đất nhỏ, bằng cách xê dịch khung bên cạnh nuốt luôn mẩu đó
        static List<Tile> Absorb(List<Tile> tiles, List<Cell> cells, double ovm)
        {
            if (tiles == null || cells == null || cells.Count == 0 || tiles.Count < 2 || AnyAngled(tiles)) return tiles;
            var bk = new Bk(cells);
            bool chg = true;
            for (int rd = 0; chg && rd < 8 && tiles.Count > 1; rd++)
            {
                chg = false;
                var cm = CovMap(tiles, bk);
                var ub = new Dictionary<int, Bb>();
                var uc = new Dictionary<int, int>();
                foreach (var e in cm)
                {
                    if (e.n != 1) continue;
                    ub.TryGetValue(e.a, out var b0);
                    ub[e.a] = Bb.Add(b0, e.x, e.y);
                    uc.TryGetValue(e.a, out int c0);
                    uc[e.a] = c0 + 1;
                }
                foreach (var ord in uc.OrderBy(k => k.Value).ThenBy(k => k.Key).Take(5).ToList())
                {
                    int t1 = ord.Key;
                    var tt = tiles[t1];
                    // các điểm chỉ do t1 và MỘT khung khác phủ -> gom theo khung đó
                    var pr = new Dictionary<int, Bb>();
                    foreach (var e in cm)
                    {
                        if (e.n != 2 || (e.a != t1 && e.b != t1)) continue;
                        int o = e.a == t1 ? e.b : e.a;
                        pr.TryGetValue(o, out var b0);
                        pr[o] = Bb.Add(b0, e.x, e.y);
                    }
                    double? bestd = null;
                    int bests = -1;
                    Tile bestr = null;
                    for (int s = 0; s < tiles.Count; s++)
                    {
                        var r = tiles[s];
                        if (s == t1 || Math.Abs(r.Cx - tt.Cx) >= 3.0 * (r.W + tt.W) || Math.Abs(r.Cy - tt.Cy) >= 3.0 * (r.H + tt.H)) continue;
                        ub.TryGetValue(t1, out var u1);
                        ub.TryGetValue(s, out var u2);
                        pr.TryGetValue(s, out var p2);
                        var V = Bb.Mrg(Bb.Mrg(u1, u2), p2);
                        if (V == null) continue;
                        double w = r.W, h = r.H, lox = V.X1 - w, hix = V.X0, loy = V.Y1 - h, hiy = V.Y0;
                        if (lox > hix + 1e-9 || loy > hiy + 1e-9) continue;
                        int si = s;
                        var oth = tiles.Where((q, m) => m != t1 && m != si);
                        var nb = Near(r.Cx, r.Cy, w, h, oth, 3.0);
                        var xs = new List<double> { Math.Min(Math.Max(r.X0, lox), hix), lox, hix };
                        var ys = new List<double> { Math.Min(Math.Max(r.Y0, loy), hiy), loy, hiy };
                        foreach (var o in nb)
                        {
                            foreach (var v in new[] { o.X1 - ovm, o.X0 - w + ovm })
                                if (v >= lox - 1e-9 && v <= hix + 1e-9) xs.Add(Math.Min(Math.Max(v, lox), hix));
                            foreach (var v in new[] { o.Y1 - ovm, o.Y0 - h + ovm })
                                if (v >= loy - 1e-9 && v <= hiy + 1e-9) ys.Add(Math.Min(Math.Max(v, loy), hiy));
                        }
                        foreach (var x0 in xs)
                            foreach (var y0 in ys)
                            {
                                if (HitAny(x0, y0, x0 + w, y0 + h, nb, ovm) > 1e-6) continue;
                                double d = Math.Abs(x0 - r.X0) + Math.Abs(y0 - r.Y0);
                                if (bestd == null || d < bestd) { bestd = d; bests = s; bestr = Tile.Mk(x0, y0, x0 + w, y0 + h, w, h); }
                            }
                    }
                    if (bestd != null)
                    {
                        var nw = new List<Tile>();
                        for (int s = 0; s < tiles.Count; s++)
                        {
                            if (s == t1) continue;
                            nw.Add(s == bests ? bestr : tiles[s]);
                        }
                        tiles = nw;
                        chg = true;
                        break;
                    }
                }
            }
            return tiles;
        }

        // ---------------- vá lại + dọn khung ----------------

        static List<Cell> Uncov(List<Tile> tiles, Bk bk)
        {
            var o = new List<Cell>();
            if (bk == null) return o;
            for (int j = 0; j < Bk.N; j++)
                for (int i = 0; i < Bk.N; i++)
                {
                    var ps = bk.Arr[j * Bk.N + i];
                    if (ps.Count == 0) continue;
                    double x0 = bk.X0 + i * bk.Bw, y0 = bk.Y0 + j * bk.Bh;
                    var nb = TilesIn(tiles, x0, y0, x0 + bk.Bw, y0 + bk.Bh);
                    foreach (var p in ps) if (!nb.Any(q => q.Has(p))) o.Add(p);
                }
            return o;
        }

        // Còn điểm đất chưa phủ thì thêm khung, ưu tiên vị trí KHÔNG giao khung nào
        static List<Tile> Repair(List<Tile> tiles, Bk bk, double w, double h, double ovm)
        {
            tiles = new List<Tile>(tiles);
            var bad = Uncov(tiles, bk);
            for (int n = 0; bad.Count > 0 && n < MaxTiles; n++)
            {
                double ty = bad.Max(c => c.Y);
                double tx = bad.Where(c => c.Y > ty - 1e-9).Min(c => c.X);
                Tile best = null;
                (int rank, int neg, double ov) key = default;
                foreach (var (ww, hh) in new[] { (w, h), (h, w) })
                {
                    var nb = Near(tx, ty, ww, hh, tiles, 2.0);
                    var xs = new List<double> { tx };
                    var ys = new List<double> { ty };
                    foreach (var r in nb)
                    {
                        foreach (var x0 in new[] { r.X1 - ovm, r.X0 - ww + ovm })
                            if (x0 <= tx + 1e-9 && x0 + ww >= tx - 1e-9) xs.Add(x0);
                        foreach (var y1 in new[] { r.Y1 + hh - ovm, r.Y0 + ovm })
                            if (y1 >= ty - 1e-9 && y1 - hh <= ty + 1e-9) ys.Add(y1);
                    }
                    foreach (var x0 in xs)
                        foreach (var y1 in ys)
                        {
                            var r = Tile.Mk(x0, y1 - hh, x0 + ww, y1, ww, hh);
                            int cnt = bad.Count(c => r.Has(c));
                            if (cnt <= 0) continue;
                            double ov = HitAny(r.X0, r.Y0, r.X1, r.Y1, nb, ovm);
                            var k = (ov > 1e-6 ? 1 : 0, -cnt, ov);
                            if (best == null || k.Item1 < key.rank || (k.Item1 == key.rank && (k.Item2 < key.neg || (k.Item2 == key.neg && ov < key.ov - 1e-9))))
                            {
                                best = r;
                                key = k;
                            }
                        }
                }
                if (best == null) best = Tile.Mk(tx, ty - h, tx + w, ty, w, h);
                tiles.Add(best);
                var b = best;
                bad = bad.Where(c => !b.Has(c)).ToList();
            }
            return tiles;
        }

        // Trượt từng khung trong khoảng vẫn giữ được phần đất riêng, chọn vị trí KHÔNG giao khung khác,
        // ưu tiên vị trí ăn khớp mép khung bên cạnh
        static List<Tile> Tidy(List<Tile> tiles, List<Cell> cells, double ovm)
        {
            if (tiles == null || cells == null || cells.Count == 0 || tiles.Count < 2 || AnyAngled(tiles)) return tiles;
            var bk = new Bk(cells);
            tiles = new List<Tile>(tiles);
            bool mv = true;
            for (int rd = 0; mv && rd < 3; rd++)
            {
                mv = false;
                var ord = tiles.Select((r, s) => (s, o: tiles.Where(e => !ReferenceEquals(e, r)).Sum(e => OvlCore(r, e, ovm))))
                               .OrderByDescending(x => x.o).ThenBy(x => x.s).ToList();
                foreach (var e in ord)
                {
                    int i = e.s;
                    var t0 = tiles[i];
                    double w = t0.W, h = t0.H;
                    var ex = TilesIn(tiles, t0.X0, t0.Y0, t0.X1, t0.Y1).Where(q => !ReferenceEquals(q, t0)).ToList();
                    Bb U = null;
                    foreach (var p in bk.In(t0.X0, t0.Y0, t0.X1, t0.Y1))
                        if (t0.Has(p) && !ex.Any(q => q.Has(p))) U = Bb.Add(U, p.X, p.Y);
                    if (U == null) continue;
                    double lox = U.X1 - w, hix = U.X0, loy = U.Y1 - h, hiy = U.Y0;
                    if (lox > hix + 1e-9 || loy > hiy + 1e-9) continue;
                    if (lox > hix) lox = hix;
                    if (loy > hiy) loy = hiy;
                    var nb = Near(t0.Cx, t0.Cy, w, h, ex, 2.0);
                    double ucx = (U.X0 + U.X1) / 2, ucy = (U.Y0 + U.Y1) / 2, kw = 0.5 * Math.Min(w, h);
                    (double ov, double rest) Cost(double x0, double y0) =>
                        (HitAny(x0, y0, x0 + w, y0 + h, nb, ovm),
                         kw * (Math.Abs(x0 + w / 2 - ucx) + Math.Abs(y0 + h / 2 - ucy)) + 1e-6 * (Math.Abs(x0 - t0.X0) + Math.Abs(y0 - t0.Y0)));
                    bool CLt((double ov, double rest) a, (double ov, double rest) b) =>
                        Math.Abs(a.ov - b.ov) > 1e-7 ? a.ov < b.ov : a.rest < b.rest - 1e-9;
                    List<double> Cand(double lo, double hi, double cur, int axis, double sz)
                    {
                        var cs = new List<double> { Math.Min(Math.Max(cur, lo), hi), lo, hi };
                        foreach (var o in nb)
                        {
                            double a = axis == 0 ? o.X0 : o.Y0, b = axis == 0 ? o.X1 : o.Y1;
                            foreach (var v in new[] { b - ovm, a - sz + ovm, a, b - sz })
                                if (v >= lo - 1e-9 && v <= hi + 1e-9) cs.Add(Math.Min(Math.Max(v, lo), hi));
                        }
                        return cs;
                    }
                    double bx = t0.X0, by = t0.Y0;
                    var bc = Cost(bx, by);
                    for (int k = 0; k < 2; k++)
                    {
                        foreach (var v in Cand(lox, hix, bx, 0, w))
                        {
                            var c2 = Cost(v, by);
                            if (CLt(c2, bc)) { bc = c2; bx = v; }
                        }
                        foreach (var v in Cand(loy, hiy, by, 1, h))
                        {
                            var c2 = Cost(bx, v);
                            if (CLt(c2, bc)) { bc = c2; by = v; }
                        }
                    }
                    if (Math.Abs(bx - t0.X0) > 1e-9 || Math.Abs(by - t0.Y0) > 1e-9)
                    {
                        tiles[i] = Tile.Mk(bx, by, bx + w, by + h, w, h);
                        mv = true;
                    }
                }
            }
            return tiles;
        }

        static List<Cell> Sample(List<Cell> cells, int n)
        {
            if (cells == null || cells.Count <= n) return cells;
            int k = Math.Max(2, Ceil((double)cells.Count / n));
            return cells.Where((c, i) => i % k == 0).ToList();
        }

        // Tỉa -> hút mẩu thừa -> dọn khung (chạy trên MẪU điểm cho nhanh)
        // -> vá và tỉa lần cuối trên TOÀN BỘ điểm thật (nên không bao giờ hở)
        List<Tile> Finish(List<Tile> tiles, List<Cell> cells, Bk bk, double w, double h, double ovm)
        {
            var t1 = Prune(tiles, cells, bk);
            if (Absb && t1 != null && t1.Count > 1 && cells != null)
            {
                var sm = Sample(cells, Math.Max(300, 120000 / Math.Max(1, t1.Count)));
                t1 = Absorb(t1, sm, ovm);
                t1 = Tidy(t1, sm, ovm);
                t1 = Repair(t1, bk, w, h, ovm);
                t1 = Prune(t1, cells, bk);
            }
            return t1;
        }

        static bool Better(List<Tile> a, List<Tile> b, double ovm)
        {
            if (a == null) return false;
            if (b == null) return true;
            if (a.Count != b.Count) return a.Count < b.Count;
            return OvlSum(a, ovm) < OvlSum(b, ovm) - 1e-9;
        }

        // Chọn phương án: bắt buộc KHÔNG giao nhau ; ít tờ giấy nhất ; bằng nhau thì ít chồm hơn
        List<Tile> Pick(IEnumerable<List<Tile>> cand, List<Cell> cells, double twA, double thA, double ovm)
        {
            var lst = cand.Where(c => c != null && c.Count > 0).ToList();
            if (lst.Count == 0) return new List<Tile>();
            var bk = cells != null && cells.Count > 0 ? new Bk(cells) : null;
            lst = lst.Select(c => Prune(c, cells, bk)).ToList();
            // phương án phủ thiếu đất luôn xếp sau, dù ít tờ hơn
            var idx = lst.Select((c, i) => (un: bk != null && Uncov(c, bk).Count > 0 ? 1 : 0, ovl: HasOvl(c, ovm) ? 1 : 0, n: c.Count, i, c))
                         .OrderBy(x => x.un).ThenBy(x => x.ovl).ThenBy(x => x.n).ThenBy(x => x.i).ToList();
            var fin = new List<List<Tile>>();
            foreach (var e in idx.Take(2))
            {
                var f = Finish(e.c, cells, bk, twA, thA, ovm);
                if (f != null) fin.Add(f);
            }
            List<Tile> best = null;
            foreach (var f in fin)
                if (!HasOvl(f, ovm) && Better(f, best, ovm)) best = f;
            if (best == null)
                foreach (var f in fin)
                    if (Better(f, best, ovm)) best = f;
            var res = best ?? lst[0];
            LastUncovered = bk != null ? Uncov(res, bk).Count : 0;
            return best != null ? SortTiles(best, 0.4 * Math.Min(twA, thA)) : res;
        }

        IEnumerable<List<Tile>> OptTiles(List<Cell> cells, double twA, double thA, double ovm)
        {
            if (cells == null || !Opt || cells.Count < 2) yield break;
            double A = Math.Max(twA, thA), B = Math.Min(twA, thA);
            var gr = GrMake(cells, B, ovm);
            int it = Math.Max(4, Math.Min(Math.Max(4, Iter), (int)(120000.0 / Math.Max(1, gr.Keys.Count))));
            yield return GrMr(gr, A, B, ovm, false);
            yield return GrAnneal(gr, A, B, ovm, it);
        }

        List<List<Tile>> CorridorCand(List<Cell> cells, double twA, double thA, double ovm)
        {
            double A = Math.Max(twA, thA), B = Math.Min(twA, thA);
            var cand = new List<List<Tile>>
            {
                ColBest(cells, twA, thA, ovm), ColBest(cells, thA, twA, ovm),
                RowTiles(cells, twA, thA, ovm), RowTiles(cells, thA, twA, ovm)
            };
            if (Opt) cand.Add(DpBest(cells, A, B, ovm));
            cand.AddRange(OptTiles(cells, twA, thA, ovm));
            return cand;
        }

        // ---------------------------- theo tuyến ----------------------------

        static double NextStation(RouteSrc e, double s, double L, double d)
        {
            var p0 = e.At(s);
            double hi = Math.Min(L, s + d * 3.0);
            if (Dist(p0, e.At(hi)) < d) return hi;
            double lo = s;
            for (int i = 0; i < 40; i++)
            {
                double mid = (lo + hi) / 2;
                if (Dist(p0, e.At(mid)) < d) lo = mid; else hi = mid;
            }
            return hi;
        }

        static List<Cell> CleanVerts(List<Cell> v, double tol)
        {
            var o = new List<Cell>();
            foreach (var p in v)
                if (o.Count == 0 || Dist(p, o[o.Count - 1]) > tol) o.Add(p);
            return o;
        }

        // Bỏ đỉnh gãy vụn gần như thẳng hàng
        static List<Cell> MergeCol(List<Cell> v, double tolang)
        {
            if (v.Count < 3) return v;
            var res = new List<Cell> { v[0] };
            for (int i = 1; i < v.Count - 1; i++)
            {
                Cell a = res[res.Count - 1], b = v[i], c = v[i + 1];
                if (Dist(a, b) > 1e-9 && Dist(b, c) > 1e-9 && Math.Abs(DAng(Ang(a, b), Ang(b, c))) > tolang) res.Add(b);
            }
            res.Add(v[v.Count - 1]);
            return res;
        }

        static List<Tile> RouteSeg(List<Cell> verts, double tw, double th, double ovm, double? s0)
        {
            double step = Math.Max(1e-6, tw - ovm), acc = 0;
            double? aprev = null;
            var lst = new List<Tile>();
            for (int i = 0; i < verts.Count - 1 && lst.Count < 500; i++)
            {
                Cell p = verts[i], q = verts[i + 1];
                double d = Dist(p, q);
                if (d > tw * 0.02)
                {
                    double a = Ang(p, q);
                    // lùi khung đầu đoạn để kín góc cua
                    double back = aprev != null ? Math.Min(tw * 0.5, ovm + th / 2 * Math.Abs(Tan(DAng(aprev.Value, a) / 2))) : 0;
                    double Ld = d + back, stp = 0;
                    int n = 1;
                    if (Ld > tw)
                    {
                        n = 1 + Ceil((Ld - tw) / step);
                        stp = (Ld - tw) / (n - 1);
                    }
                    for (int k = 0; k < n && lst.Count < 500; k++)
                    {
                        double t0 = -back + k * stp;
                        if (s0 == null || acc + t0 + tw >= s0)
                            lst.Add(Tile.MkRot(p.X + (t0 + tw / 2) * Math.Cos(a), p.Y + (t0 + tw / 2) * Math.Sin(a), tw, th, a));
                    }
                    aprev = a;
                }
                acc += d;
            }
            return lst;
        }

        static List<Tile> RouteCrv(RouteSrc e, double tw, double th, double ovm, double? s0)
        {
            var lst = new List<Tile>();
            double L = e.Length;
            if (L <= 1e-9) return lst;
            double step = Math.Max(1e-6, tw - ovm), s = s0 != null ? Math.Max(0, Math.Min(s0.Value, L)) : 0;
            while (s < L - 1e-6 && lst.Count < 500)
            {
                double s2 = NextStation(e, s, L, step);
                Cell p1 = e.At(s), p2 = e.At(s2);
                if (Dist(p1, p2) > 1e-9)
                {
                    double a = Ang(p1, p2);
                    double s3 = NextStation(e, s2, L, step);
                    var p3 = e.At(s3);
                    if (Dist(p2, p3) > 1e-9)
                    {
                        double del = Math.Abs(DAng(a, Ang(p2, p3)));
                        if (del > 0.02)
                        {
                            double st2 = Math.Max(tw * 0.25, step - th / 2 * Math.Abs(Tan(del / 2)));
                            s2 = NextStation(e, s, L, st2);
                            p2 = e.At(s2);
                            if (Dist(p1, p2) > 1e-9) a = Ang(p1, p2);
                        }
                    }
                    lst.Add(Tile.MkRot(p1.X + tw / 2 * Math.Cos(a), p1.Y + tw / 2 * Math.Sin(a), tw, th, a));
                }
                s = s2 <= s + 1e-9 ? L : s2;
            }
            return lst;
        }

        // s0 = vị trí TÂM trang đầu tiên trên tuyến
        public static List<Tile> RouteTiles(RouteSrc r, double tw, double th, double ovm, double? s0)
        {
            if (s0 != null) s0 = Math.Max(0, s0.Value - 0.5 * tw);
            var v = r.Verts != null ? MergeCol(CleanVerts(r.Verts, tw * 0.02), 0.0175) : null;
            return v != null && v.Count > 1 ? RouteSeg(v, tw, th, ovm, s0) : RouteCrv(r, tw, th, ovm, s0);
        }

        // ---------------------------- chọn phương án ----------------------------

        // mode: AUTO | DAI | TUYEN | NGANG | DUNG. cells = null khi không có đường ranh
        public List<Tile> MakeTiles(string mode, List<Cell> cells, double xmin, double ymin, double xmax, double ymax,
                                    double twA, double thA, double ovm, Cell? apt, RouteSrc route, double? rs)
        {
            double A = Math.Max(twA, thA), B = Math.Min(twA, thA);
            switch (mode)
            {
                case "TUYEN":
                    return RouteTiles(route, A, B, ovm, rs);
                case "DAI":
                    return Pick(CorridorCand(cells, twA, thA, ovm), cells, twA, thA, ovm);
                case "NGANG":
                    return Pick(new[] { OneGrid(cells, xmin, ymin, xmax, ymax, A, B, ovm, apt) }, cells, twA, thA, ovm);
                case "DUNG":
                    return Pick(new[] { OneGrid(cells, xmin, ymin, xmax, ymax, B, A, ovm, apt) }, cells, twA, thA, ovm);
            }
            var cand = new List<List<Tile>>
            {
                OneGrid(cells, xmin, ymin, xmax, ymax, twA, thA, ovm, apt),
                OneGrid(cells, xmin, ymin, xmax, ymax, thA, twA, ovm, apt)
            };
            if (cells != null && apt == null) cand.AddRange(CorridorCand(cells, twA, thA, ovm));
            return Pick(cand, cells, twA, thA, ovm);
        }
    }
}
