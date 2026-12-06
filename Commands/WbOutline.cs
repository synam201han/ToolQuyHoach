using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;

namespace ToolQuyHoach.Commands
{
    // Đường bao ngoài của nét vẽ trong 1 định nghĩa block (tọa độ block).
    //  - bẻ mọi nét (line, pline, cung, tròn, elip, spline, block lồng nhau, khung chữ) thành đoạn thẳng
    //  - cắt nhau tại giao điểm -> đồ thị phẳng ; bỏ các nét cụt (đầu tự do)
    //  - mỗi cụm liên thông: đi vòng biên ngoài (luôn rẽ phải nhất) ; bỏ các vòng nằm trong vòng khác
    internal static class WbOutline
    {
        struct S { public Point2d A, B; public S(Point2d a, Point2d b) { A = a; B = b; } }

        public static List<List<Point2d>> Of(Transaction tr, BlockTableRecord btr)
        {
            var segs = new List<S>();
            Collect(tr, btr, Matrix3d.Identity, segs, 0);
            if (segs.Count == 0) return new List<List<Point2d>>();
            double x0 = segs.Min(s => Math.Min(s.A.X, s.B.X)), x1 = segs.Max(s => Math.Max(s.A.X, s.B.X));
            double y0 = segs.Min(s => Math.Min(s.A.Y, s.B.Y)), y1 = segs.Max(s => Math.Max(s.A.Y, s.B.Y));
            double tol = Math.Max(Math.Sqrt((x1 - x0) * (x1 - x0) + (y1 - y0) * (y1 - y0)) * 1e-7, 1e-9);
            return Loops(segs, tol);
        }

        static Point2d P(Point3d p, Matrix3d m) { var q = p.TransformBy(m); return new Point2d(q.X, q.Y); }

        static void Add(List<S> segs, List<Point2d> pts, bool closed)
        {
            for (int i = 0; i + 1 < pts.Count; i++) segs.Add(new S(pts[i], pts[i + 1]));
            if (closed && pts.Count > 2) segs.Add(new S(pts[pts.Count - 1], pts[0]));
        }

        static void Collect(Transaction tr, BlockTableRecord btr, Matrix3d m, List<S> segs, int depth)
        {
            if (depth > 16) return;
            foreach (ObjectId id in btr)
            {
                var e = tr.GetObject(id, OpenMode.ForRead) as Entity;
                if (e == null || !e.Visible) continue;
                try
                {
                    switch (e)
                    {
                        case BlockReference br:
                        {
                            var d = (BlockTableRecord)tr.GetObject(br.BlockTableRecord, OpenMode.ForRead);
                            if (!d.IsFromExternalReference) Collect(tr, d, m * br.BlockTransform, segs, depth + 1);
                            break;
                        }
                        case Line l:
                            segs.Add(new S(P(l.StartPoint, m), P(l.EndPoint, m)));
                            break;
                        case Polyline pl:
                            Add(segs, Sample(pl).Select(p => P(p, m)).ToList(), pl.Closed);
                            break;
                        case Curve c when !(c is Ray) && !(c is Xline):
                            Add(segs, Sample(c).Select(p => P(p, m)).ToList(), c.Closed);
                            break;
                        case DBText _:
                        case MText _:
                        case Solid _:
                        {
                            if (e is AttributeDefinition) break;      // thẻ attribute: không vẽ trên block
                            var ex = e.GeometricExtents;
                            var a = ex.MinPoint; var b = ex.MaxPoint;
                            Add(segs, new[] { new Point3d(a.X, a.Y, 0), new Point3d(b.X, a.Y, 0), new Point3d(b.X, b.Y, 0), new Point3d(a.X, b.Y, 0) }
                                .Select(p => P(p, m)).ToList(), true);
                            break;
                        }
                    }
                }
                catch { }
            }
        }

        // điểm dọc đường cong (cung chia ~5 độ) ; đường kín không lặp lại điểm đầu
        public static List<Point3d> Sample(Curve c)
        {
            var pts = new List<Point3d>();
            if (c is Polyline pl)
            {
                int n = pl.NumberOfVertices;
                int segN = pl.Closed ? n : n - 1;
                for (int i = 0; i < n; i++)
                {
                    pts.Add(pl.GetPoint3dAt(i));
                    if (i >= segN) break;
                    double b = pl.GetBulgeAt(i);
                    if (Math.Abs(b) < 1e-9) continue;
                    int k = Math.Max(2, (int)Math.Ceiling(4 * Math.Atan(Math.Abs(b)) / (Math.PI / 36)));
                    double d0 = pl.GetDistanceAtParameter(i), d1 = pl.GetDistanceAtParameter(i + 1);
                    for (int j = 1; j < k; j++) pts.Add(pl.GetPointAtDist(d0 + (d1 - d0) * j / k));
                }
            }
            else if (c is Line l) { pts.Add(l.StartPoint); pts.Add(l.EndPoint); }
            else
            {
                double len = c.GetDistanceAtParameter(c.EndParam);
                int k = 72;
                if (c is Arc a) k = Math.Max(2, (int)Math.Ceiling(a.TotalAngle / (Math.PI / 36)));
                for (int j = 0; j <= k; j++)
                {
                    if (j == k && c.Closed) break;
                    pts.Add(c.GetPointAtDist(Math.Min(len, len * j / k)));
                }
            }
            var r = new List<Point3d>();
            foreach (var p in pts) if (r.Count == 0 || r[r.Count - 1].DistanceTo(p) > 1e-9) r.Add(p);
            if (c.Closed && r.Count > 1 && r[0].DistanceTo(r[r.Count - 1]) < 1e-9) r.RemoveAt(r.Count - 1);
            return r;
        }

        static List<List<Point2d>> Loops(List<S> segs, double tol)
        {
            // 1. điểm cắt trên từng đoạn (quét theo X)
            int n = segs.Count;
            var cuts = new List<double>[n];
            for (int i = 0; i < n; i++) cuts[i] = new List<double> { 0, 1 };
            var ord = Enumerable.Range(0, n).OrderBy(i => Math.Min(segs[i].A.X, segs[i].B.X)).ToArray();
            for (int oi = 0; oi < n; oi++)
            {
                int i = ord[oi];
                var si = segs[i];
                double ix1 = Math.Max(si.A.X, si.B.X) + tol, iy0 = Math.Min(si.A.Y, si.B.Y) - tol, iy1 = Math.Max(si.A.Y, si.B.Y) + tol;
                for (int oj = oi + 1; oj < n; oj++)
                {
                    int j = ord[oj];
                    var sj = segs[j];
                    if (Math.Min(sj.A.X, sj.B.X) > ix1) break;
                    if (Math.Max(sj.A.Y, sj.B.Y) < iy0 || Math.Min(sj.A.Y, sj.B.Y) > iy1) continue;
                    Cross(si, sj, tol, cuts[i], cuts[j]);
                }
            }

            // 2. đỉnh (gộp theo dung sai) + cạnh
            var key = new Dictionary<(long, long), int>();
            var vs = new List<Point2d>();
            int V(Point2d p)
            {
                long kx = (long)Math.Round(p.X / tol), ky = (long)Math.Round(p.Y / tol);
                for (long dx = -1; dx <= 1; dx++)
                    for (long dy = -1; dy <= 1; dy++)
                        if (key.TryGetValue((kx + dx, ky + dy), out int v)) return v;
                key[(kx, ky)] = vs.Count; vs.Add(p);
                return vs.Count - 1;
            }
            var adj = new List<HashSet<int>>();
            for (int i = 0; i < n; i++)
            {
                var t = cuts[i].Distinct().OrderBy(x => x).ToList();
                int prev = -1;
                foreach (var u in t)
                {
                    int v = V(segs[i].A + (segs[i].B - segs[i].A) * u);
                    while (adj.Count < vs.Count) adj.Add(new HashSet<int>());
                    if (prev >= 0 && prev != v) { adj[prev].Add(v); adj[v].Add(prev); }
                    prev = v;
                }
            }
            while (adj.Count < vs.Count) adj.Add(new HashSet<int>());

            // 3. bỏ nét cụt
            var q = new Queue<int>(Enumerable.Range(0, vs.Count).Where(v => adj[v].Count == 1));
            while (q.Count > 0)
            {
                int v = q.Dequeue();
                if (adj[v].Count != 1) continue;
                int w = adj[v].First();
                adj[v].Clear(); adj[w].Remove(v);
                if (adj[w].Count == 1) q.Enqueue(w);
            }

            // 4. từng cụm liên thông -> biên ngoài
            var seen = new bool[vs.Count];
            var loops = new List<List<Point2d>>();
            for (int s0 = 0; s0 < vs.Count; s0++)
            {
                if (seen[s0] || adj[s0].Count == 0) continue;
                var comp = new List<int>();
                var st = new Stack<int>(); st.Push(s0); seen[s0] = true;
                while (st.Count > 0)
                {
                    int v = st.Pop(); comp.Add(v);
                    foreach (var w in adj[v]) if (!seen[w]) { seen[w] = true; st.Push(w); }
                }
                int s = comp.OrderBy(v => vs[v].X).ThenBy(v => vs[v].Y).First();
                var loop = Walk(vs, adj, s);
                if (loop != null && loop.Count > 2 && Area(loop) > tol * tol) loops.Add(loop);
            }
            // bỏ vòng nằm trong vòng khác
            loops = loops.OrderByDescending(Area).ToList();
            var res = new List<List<Point2d>>();
            foreach (var l in loops)
                if (!res.Any(o => Inside(l[0], o) && Inside(l[l.Count / 2], o))) res.Add(l);
            return res;
        }

        // đi vòng ngược chiều kim đồng hồ, luôn chọn cạnh rẽ phải nhất -> ôm sát mặt ngoài
        static List<Point2d> Walk(List<Point2d> vs, List<HashSet<int>> adj, int s)
        {
            var res = new List<Point2d>();
            int prev = -1, cur = s;
            var back = new Vector2d(0, -1);
            int first = -1, limit = 4 * vs.Count + 10;
            for (int step = 0; step < limit; step++)
            {
                int best = -1; double bestA = double.MaxValue;
                double ra = Math.Atan2(back.Y, back.X);
                foreach (var w in adj[cur])
                {
                    var d = vs[w] - vs[cur];
                    double a = Math.Atan2(d.Y, d.X) - ra;
                    while (a <= 1e-12) a += 2 * Math.PI;
                    while (a > 2 * Math.PI + 1e-12) a -= 2 * Math.PI;
                    if (w == prev && adj[cur].Count > 1) a = 2 * Math.PI + 1;   // quay đầu chỉ khi bắt buộc
                    if (a < bestA) { bestA = a; best = w; }
                }
                if (best < 0) return null;
                if (step == 0) first = best;
                else if (cur == s && best == first) return res;
                res.Add(vs[cur]);
                back = vs[cur] - vs[best];
                prev = cur; cur = best;
            }
            return null;
        }

        static void Cross(S a, S b, double tol, List<double> ta, List<double> tb)
        {
            var r = a.B - a.A; var s = b.B - b.A;
            double rr = r.Length, sl = s.Length;
            if (rr < tol || sl < tol) return;
            double den = r.X * s.Y - r.Y * s.X;
            var qp = b.A - a.A;
            if (Math.Abs(den) > 1e-12 * rr * sl)
            {
                double t = (qp.X * s.Y - qp.Y * s.X) / den;
                double u = (qp.X * r.Y - qp.Y * r.X) / den;
                double et = tol / rr, eu = tol / sl;
                if (t >= -et && t <= 1 + et && u >= -eu && u <= 1 + eu)
                {
                    ta.Add(Math.Min(1, Math.Max(0, t)));
                    tb.Add(Math.Min(1, Math.Max(0, u)));
                }
                return;
            }
            // song song: nếu trùng phương thì chia tại đầu mút nằm trên đoạn kia
            if (Math.Abs(qp.X * r.Y - qp.Y * r.X) / rr > tol) return;
            void On(Point2d p, S seg, Vector2d d, double len, List<double> t)
            {
                double u = (p - seg.A).DotProduct(d) / (len * len);
                if (u > 0 && u < 1) t.Add(u);
            }
            On(b.A, a, r, rr, ta); On(b.B, a, r, rr, ta);
            On(a.A, b, s, sl, tb); On(a.B, b, s, sl, tb);
        }

        public static double Area(List<Point2d> p)
        {
            double s = 0;
            for (int i = 0, j = p.Count - 1; i < p.Count; j = i++) s += (p[j].X * p[i].Y - p[i].X * p[j].Y);
            return Math.Abs(s) / 2;
        }

        public static bool Inside(Point2d p, List<Point2d> pl)
        {
            bool c = false;
            for (int i = 0, j = pl.Count - 1; i < pl.Count; j = i++)
                if ((pl[i].Y > p.Y) != (pl[j].Y > p.Y) &&
                    p.X < (pl[j].X - pl[i].X) * (p.Y - pl[i].Y) / (pl[j].Y - pl[i].Y) + pl[i].X) c = !c;
            return c;
        }
    }
}
