using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;

namespace ToolQuyHoach.Tkl
{
    // Đọc hình học 2D từ đối tượng AutoCAD (bỏ qua cao độ Z)
    internal static class CadGeom
    {
        public static P2 P(Point3d p) => new P2(p.X, p.Y);

        public static Box? Extents(Entity e)
        {
            try
            {
                var ex = e.GeometricExtents;
                return new Box(ex.MinPoint.X, ex.MinPoint.Y, ex.MaxPoint.X, ex.MaxPoint.Y);
            }
            catch { return null; }
        }

        internal static bool IsClosed(Curve c)
        {
            try { return c.Closed || c.StartPoint.DistanceTo(c.EndPoint) < 1e-9; }
            catch { return false; }
        }

        // Các đoạn 2D của 1 đối tượng
        public static List<Seg> EntSegs(Entity e, Transaction tr)
        {
            var pts = new List<P2>();
            var bl = new List<double>();
            switch (e)
            {
                case Line ln:
                    return new List<Seg> { new Seg(P(ln.StartPoint), P(ln.EndPoint), 0.0) };
                case Polyline pl:
                    for (int i = 0; i < pl.NumberOfVertices; i++)
                    {
                        pts.Add(P(pl.GetPoint3dAt(i)));
                        bl.Add(pl.GetBulgeAt(i));
                    }
                    return G.ChainSegs(pts, bl, pl.Closed, pl.Normal.Z < 0.0);
                case Polyline2d p2:
                    if (p2.PolyType != Poly2dType.SimplePoly) return SampleSegs(p2);   // polyline làm trơn
                    foreach (ObjectId vid in p2)
                    {
                        var v = (Vertex2d)tr.GetObject(vid, OpenMode.ForRead);
                        if (v.VertexType == Vertex2dType.SplineControlVertex) continue;
                        pts.Add(P(p2.VertexPosition(v)));
                        bl.Add(v.Bulge);
                    }
                    return G.ChainSegs(pts, bl, p2.Closed, p2.Normal.Z < 0.0);
                case Polyline3d p3:
                    if (p3.PolyType != Poly3dType.SimplePoly) return SampleSegs(p3);
                    foreach (ObjectId vid in p3)
                    {
                        var v = (PolylineVertex3d)tr.GetObject(vid, OpenMode.ForRead);
                        if (v.VertexType == Vertex3dType.ControlVertex) continue;
                        pts.Add(P(v.Position));
                        bl.Add(0.0);
                    }
                    return G.ChainSegs(pts, bl, p3.Closed, false);
                case Arc a:
                    return ArcSegs(a.Center, a.Normal, a.Ecs, a.Radius, a.StartAngle, a.EndAngle);
                case Circle c:
                    return ArcSegs(c.Center, c.Normal, c.Ecs, c.Radius, 0.0, G.TwoPi);
                case Curve cv:
                    return SampleSegs(cv);       // spline, ellipse...
                default:
                    return null;
            }
        }

        // Cung tròn / đường tròn -> các cung <= 150 độ
        static List<Seg> ArcSegs(Point3d c, Vector3d nrm, Matrix3d ecs, double r, double a0, double a1)
        {
            double d = a1 - a0;
            while (d <= 1e-12) d += G.TwoPi;
            while (d > G.TwoPi + 1e-12) d -= G.TwoPi;
            int k = 1 + (int)(d / 2.6);
            double b = Math.Tan(d / k / 4.0);
            if (nrm.Z < 0.0) b = -b;
            var ux = Vector3d.XAxis.TransformBy(ecs);
            var uy = Vector3d.YAxis.TransformBy(ecs);
            P2 Pt(double a) => P(c + ux * (r * Math.Cos(a)) + uy * (r * Math.Sin(a)));
            var res = new List<Seg>();
            for (int j = 0; j < k; j++)
                res.Add(new Seg(Pt(a0 + d * j / k), Pt(a0 + d * (j + 1) / k), b));
            return res;
        }

        // Đường cong khác (spline, ellipse, polyline làm trơn): chia thành đoạn thẳng,
        // chia dày ở chỗ cong để dây cung lệch đường cong <= 1/10000 chiều dài (tối thiểu 64 đoạn)
        static List<Seg> SampleSegs(Curve cv)
        {
            var res = new List<Seg>();
            try
            {
                double p0 = cv.StartParam, p1 = cv.EndParam;
                double len = cv.GetDistanceAtParameter(p1) - cv.GetDistanceAtParameter(p0);
                double dev = Math.Max(len * 1e-4, 1e-9);
                P2 At(double t) => P(cv.GetPointAtParameter(t));
                var pts = new List<P2> { At(p0) };
                void Split(double a, double b, P2 pa, P2 pb, int depth)
                {
                    double m = (a + b) / 2;
                    var pm = At(m);
                    double L = G.Dist(pa, pb);
                    double off = L > 1e-12 ? Math.Abs(G.Crs(pb - pa, pm - pa)) / L : G.Dist(pa, pm);
                    if (depth < 12 && off > dev)
                    {
                        Split(a, m, pa, pm, depth + 1);
                        Split(m, b, pm, pb, depth + 1);
                    }
                    else pts.Add(pb);
                }
                const int n = 64;
                for (int i = 0; i < n; i++)
                {
                    double a = p0 + (p1 - p0) * i / n, b = p0 + (p1 - p0) * (i + 1) / n;
                    Split(a, b, At(a), At(b), 0);
                }
                for (int i = 1; i < pts.Count; i++)
                    if (G.Dist(pts[i - 1], pts[i]) > 1e-9) res.Add(new Seg(pts[i - 1], pts[i], 0.0));
                    else pts[i] = pts[i - 1];
            }
            catch { }
            return res;
        }

        // Đỉnh + bulge của polyline kín, bỏ đỉnh trùng
        public static List<Vtx> PlVs(Curve c, Transaction tr)
        {
            var raw = new List<Vtx>();
            switch (c)
            {
                case Polyline pl:
                {
                    double f = pl.Normal.Z < 0.0 ? -1.0 : 1.0;
                    for (int i = 0; i < pl.NumberOfVertices; i++)
                        raw.Add(new Vtx(P(pl.GetPoint3dAt(i)), pl.GetBulgeAt(i) * f));
                    break;
                }
                case Polyline2d p2:
                {
                    double f = p2.Normal.Z < 0.0 ? -1.0 : 1.0;
                    bool simple = p2.PolyType == Poly2dType.SimplePoly;
                    foreach (ObjectId vid in p2)
                    {
                        var v = (Vertex2d)tr.GetObject(vid, OpenMode.ForRead);
                        if (v.VertexType == Vertex2dType.SplineControlVertex) continue;
                        raw.Add(new Vtx(P(p2.VertexPosition(v)), simple ? v.Bulge * f : 0.0));
                    }
                    break;
                }
                case Polyline3d p3:
                    foreach (ObjectId vid in p3)
                    {
                        var v = (PolylineVertex3d)tr.GetObject(vid, OpenMode.ForRead);
                        if (v.VertexType == Vertex3dType.ControlVertex) continue;
                        raw.Add(new Vtx(P(v.Position), 0.0));
                    }
                    break;
            }
            var res = new List<Vtx>();
            foreach (var v in raw)
                if (res.Count == 0 || G.Dist(v.P, res[res.Count - 1].P) >= 1e-9) res.Add(v);
            // đỉnh cuối trùng đỉnh đầu
            if (res.Count > 1 && G.Dist(res[res.Count - 1].P, res[0].P) < 1e-9) res.RemoveAt(res.Count - 1);
            return res;
        }

        public static double Area(Curve c, List<Vtx> vs)
        {
            try { return Math.Abs(c.Area); }
            catch { return vs.Count >= 3 ? G.PolyArea(G.PtsOfVs(vs)) : 0.0; }
        }

        // CHẾ ĐỘ 2: polyline kín >= 3 đỉnh làm lô, bỏ đường bao khu (chứa lô khác)
        // 2 lô trùng nhau (vẽ chồng): khung bao lệch <= tol và diện tích lệch <= 0,2%
        public static bool SameShape(Box a, double arA, Box b, double arB, double tol) =>
            Math.Abs(a.MinX - b.MinX) <= tol && Math.Abs(a.MinY - b.MinY) <= tol &&
            Math.Abs(a.MaxX - b.MaxX) <= tol && Math.Abs(a.MaxY - b.MaxY) <= tol &&
            Math.Abs(Math.Abs(arA) - Math.Abs(arB)) <= Math.Max(1e-9, 0.002 * Math.Max(Math.Abs(arA), Math.Abs(arB)));

        // Chỉ số các phần tử trùng với 1 phần tử đứng trước (giữ cái đầu tiên)
        public static HashSet<int> Dups(IList<(Box bx, double ar)> items, double tol)
        {
            var res = new HashSet<int>();
            var ord = Enumerable.Range(0, items.Count).OrderBy(i => items[i].bx.MinX).ToList();
            for (int a = 0; a < ord.Count; a++)
            {
                int i = ord[a];
                if (res.Contains(i)) continue;
                for (int b = a + 1; b < ord.Count && items[ord[b]].bx.MinX - items[i].bx.MinX <= tol; b++)
                {
                    int j = ord[b];
                    if (!res.Contains(j) && SameShape(items[i].bx, items[i].ar, items[j].bx, items[j].ar, tol)) res.Add(j);
                }
            }
            return res;
        }

        public static List<(ObjectId id, P2 seed)> ExistLots(List<Entity> ents, Transaction tr) => ExistLots(ents, tr, 0, out _);

        // tol > 0: bỏ polyline trùng nhau (vẽ chồng) - giữ cái vẽ trước, dup = số cái bỏ
        public static List<(ObjectId id, P2 seed)> ExistLots(List<Entity> ents, Transaction tr, double tol, out int dup)
        {
            dup = 0;
            if (tol > 0)
            {
                var pl = ents.Where(e => (e is Polyline || e is Polyline2d || e is Polyline3d) && IsClosed((Curve)e))
                             .OrderBy(e => e.Handle.Value).ToList();
                var items = pl.Select(e => { var vs = PlVs((Curve)e, tr); return (Box.Of(G.PtsOfVs(vs)), vs.Count >= 3 ? Area((Curve)e, vs) : 0.0); }).ToList();
                var dd = Dups(items, tol);
                dup = dd.Count;
                if (dd.Count > 0)
                {
                    var drop = new HashSet<ObjectId>(dd.Select(i => pl[i].ObjectId));
                    ents = ents.Where(e => !drop.Contains(e.ObjectId)).ToList();
                }
            }
            var cand = new List<(ObjectId id, List<P2> pts, double ar, P2 seed, Box bx)>();
            foreach (var e in ents)
            {
                if (!(e is Polyline || e is Polyline2d || e is Polyline3d)) continue;
                var c = (Curve)e;
                if (!IsClosed(c)) continue;
                var vs = PlVs(c, tr);
                if (vs.Count < 3) continue;
                var pts = G.PtsOfVs(vs);
                double ar = Area(c, vs);
                cand.Add((e.ObjectId, pts, ar, G.Seed(G.Ccw(vs), 0.05 * Math.Sqrt(ar)), Box.Of(pts)));
            }
            return cand.Where(a => !cand.Any(b => a.ar > b.ar && a.bx.Contains(b.seed, 0.0) && G.Inside(b.seed, a.pts)))
                       .Select(a => (a.id, a.seed)).ToList();
        }

        // Độ dài phần chồng nhau của 2 đoạn thẳng thẳng hàng (null nếu không)
        static double? Overlap(P2 aP, P2 aQ, P2 bP, P2 bQ, double tl)
        {
            double L = G.Dist(aP, aQ);
            if (L <= tl) return null;
            double ux = (aQ.X - aP.X) / L, uy = (aQ.Y - aP.Y) / L;
            double d1 = Math.Abs(ux * (bP.Y - aP.Y) - uy * (bP.X - aP.X));
            double d2 = Math.Abs(ux * (bQ.Y - aP.Y) - uy * (bQ.X - aP.X));
            if (d1 > tl || d2 > tl) return null;
            double t1 = ux * (bP.X - aP.X) + uy * (bP.Y - aP.Y);
            double t2 = ux * (bQ.X - aP.X) + uy * (bQ.Y - aP.Y);
            double ov = Math.Min(L, Math.Max(t1, t2)) - Math.Max(0.0, Math.Min(t1, t2));
            return ov > tl ? ov : (double?)null;
        }

        // Lô kề nhau giữa các polyline có sẵn
        public static List<Adj> AdjFromPlines(List<Curve> lots, List<List<Vtx>> vsl, double tl)
        {
            var items = new List<(int i, Box bb, List<(P2 P, P2 Q)> segs)>();
            for (int i = 0; i < lots.Count; i++)
            {
                var vs = vsl[i];
                int n = vs.Count;
                var segs = new List<(P2, P2)>();
                for (int k = 0; k < n; k++)
                    if (Math.Abs(vs[k].B) <= 1e-9) segs.Add((vs[k].P, vs[(k + 1) % n].P));
                items.Add((i, Extents(lots[i]) ?? Box.Of(vs.Select(v => v.P)), segs));
            }
            var srt = items.OrderBy(t => t.bb.MinX).ToList();
            var res = new List<Adj>();
            for (int a = 0; a < srt.Count; a++)
            {
                var r1 = srt[a];
                double lim = r1.bb.MaxX + tl;
                for (int c = a + 1; c < srt.Count && srt[c].bb.MinX <= lim; c++)
                {
                    var r2 = srt[c];
                    if (!r1.bb.Overlaps(r2.bb, tl)) continue;
                    foreach (var sa in r1.segs)
                        foreach (var sb in r2.segs)
                        {
                            var ov = Overlap(sa.P, sa.Q, sb.P, sb.Q, tl);
                            if (ov.HasValue)
                                res.Add(new Adj(Math.Min(r1.i, r2.i), Math.Max(r1.i, r2.i), ov.Value, G.Ang(sa.P, sa.Q)));
                        }
                }
            }
            res.Reverse();
            return res;
        }

        // Lô kề nhau theo danh sách đỉnh (cạnh = dây cung giữa 2 đỉnh liền nhau)
        public static List<Adj> AdjFromPts(List<List<P2>> pts, double tl)
        {
            var items = pts.Select((p, i) => (i, bb: Box.Of(p), segs: p.Select((q, k) => (P: q, Q: p[(k + 1) % p.Count])).ToList())).OrderBy(t => t.bb.MinX).ToList();
            var res = new List<Adj>();
            for (int a = 0; a < items.Count; a++)
            {
                var r1 = items[a];
                double lim = r1.bb.MaxX + tl;
                for (int c = a + 1; c < items.Count && items[c].bb.MinX <= lim; c++)
                {
                    var r2 = items[c];
                    if (!r1.bb.Overlaps(r2.bb, tl)) continue;
                    foreach (var sa in r1.segs)
                        foreach (var sb in r2.segs)
                        {
                            var ov = Overlap(sa.P, sa.Q, sb.P, sb.Q, tl);
                            if (ov.HasValue) res.Add(new Adj(Math.Min(r1.i, r2.i), Math.Max(r1.i, r2.i), ov.Value, G.Ang(sa.P, sa.Q)));
                        }
                }
            }
            return res;
        }
    }
}
