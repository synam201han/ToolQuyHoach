using System;
using System.Collections.Generic;
using System.Linq;

namespace ToolQuyHoach.Tkl
{
    // Lô ghép từ vòng kín của đồ thị
    public sealed class LotFace
    {
        public List<Vtx> Vs;
        public P2 Seed;
    }

    // 2 lô kề nhau: chung 1 cạnh dài Len, góc cạnh Ang
    public struct Adj
    {
        public readonly int I, J;
        public readonly double Len, Ang;
        public Adj(int i, int j, double len, double ang) { I = i; J = j; Len = len; Ang = ang; }
    }

    public sealed class BuildResult
    {
        public List<LotFace> Lots = new List<LotFace>();
        public List<Adj> Adj = new List<Adj>();
        public int NEnts, NSegs, NCross, NEnds, NVirt, NLeaf, NOut;
        public int NChain;   // khối ghép từ nét bao gãy / hở
        public int NHeal;    // chỗ hở giữa 2 đầu nét được nối ảo
    }

    // CHẾ ĐỘ 1: dựng tất cả lô từ các nét bằng hình học (đồ thị phẳng)
    //  - tìm giao điểm, cắt nét tại giao điểm -> cạnh đồ thị
    //  - nét chia hở ngắn -> nối ẢO tới nét gần nhất (không vẽ vào bản vẽ)
    //  - mỗi vòng kín ngược kim đồng hồ = 1 lô
    public sealed class LotBuilder
    {
        struct Edge
        {
            public readonly int U, V;
            public readonly double B;
            public Edge(int u, int v, double b) { U = u; V = v; B = b; }
        }

        sealed class SegRec
        {
            public int K, Ent;
            public P2 P, Q;
            public double B;
            public Arc2 A;
            public Box Box;
        }

        // Nét kín (KHỐI): dùng để loại vùng đường / ngoài khối
        sealed class Outline
        {
            public List<P2> Pts;
            public Box Box;
            public double Area;
            public P2? Centroid;
        }

        readonly double tol, cs;
        readonly Dictionary<(long, long), List<int>> grid = new Dictionary<(long, long), List<int>>();
        readonly List<P2> nodes = new List<P2>();
        readonly List<Edge> edges = new List<Edge>();

        LotBuilder(double tol, double cs) { this.tol = tol; this.cs = cs; }

        // layers: layer của từng nét ; snap: khoảng cách tối đa để ghép 2 đầu nét hở với nhau
        public static BuildResult Build(IList<List<Seg>> ents, IList<string> layers, double tol, double diag, double gap, double snap) =>
            new LotBuilder(tol, Math.Max(diag * 1e-3, 10.0 * tol)).Run(ents, layers, diag, gap, snap);

        static List<Seg> Reversed(List<Seg> es)
        {
            var r = new List<Seg>(es.Count);
            for (int i = es.Count - 1; i >= 0; i--) r.Add(new Seg(es[i].Q, es[i].P, -es[i].B));
            return r;
        }

        // NÉT BAO GÃY: ghép các nét hở có đầu mút gần nhau (<= snap) thành chuỗi.
        //  - chỗ nhiều đầu nét gặp nhau: ưu tiên cùng layer, gần nhau, đi thẳng tiếp
        //  - chuỗi khép vòng -> KHỐI ; chỗ hở giữa 2 đầu đã ghép -> nối ảo
        // Trả về: các khối ghép được, các đoạn nối ảo, cờ "đầu nét đã ghép" (2k = đầu, 2k+1 = cuối của nét hở k)
        (List<List<Seg>> loops, List<(P2 a, P2 b)> heal, bool[] paired) ChainOpen(
            List<(int ent, List<Seg> es)> opens, IList<string> layers, double snap)
        {
            int m = opens.Count, ne = 2 * m;
            var pt = new P2[ne];
            var dir = new P2[ne];
            var len = new double[m];
            for (int k = 0; k < m; k++)
            {
                var es = opens[k].es;
                pt[2 * k] = es[0].P;
                dir[2 * k] = G.DirOut(es[0], true);
                pt[2 * k + 1] = es[es.Count - 1].Q;
                dir[2 * k + 1] = G.DirOut(es[es.Count - 1], false);
                len[k] = es.Sum(s => G.SegLen(s.P, s.Q, s.B));
            }
            string Lay(int e) => layers != null && opens[e / 2].ent < layers.Count ? layers[opens[e / 2].ent] : "";

            // cặp đầu nét gần nhau, chấm điểm: khác layer bị phạt, xa bị phạt, gãy hướng bị phạt
            var cands = new List<(double score, int a, int b, double d)>();
            var order = Enumerable.Range(0, ne).OrderBy(e => pt[e].X).ToArray();
            for (int i = 0; i < ne; i++)
            {
                int a = order[i];
                for (int j = i + 1; j < ne && pt[order[j]].X - pt[a].X <= snap; j++)
                {
                    int b = order[j];
                    double d = G.Dist(pt[a], pt[b]);
                    if (d > snap) continue;
                    // 2 đầu của cùng 1 nét: chỉ ghép khi nét đủ dài (polyline gần kín), không ghép đoạn ngắn
                    if (a / 2 == b / 2 && len[a / 2] <= 4.0 * snap) continue;
                    // hướng đi tiếp: đầu b phải quay ngược hướng đầu a
                    double turn = Math.Acos(Math.Max(-1.0, Math.Min(1.0, -G.Dot(dir[a], dir[b]))));
                    double score = (Lay(a) == Lay(b) ? 0.0 : 10.0 * snap) + d + 0.5 * snap * turn / Math.PI;
                    cands.Add((score, a, b, d));
                }
            }
            var link = Enumerable.Repeat(-1, ne).ToArray();
            var heal = new List<(P2, P2)>();
            foreach (var c in cands.OrderBy(c => c.score))
            {
                if (link[c.a] >= 0 || link[c.b] >= 0) continue;
                link[c.a] = c.b;
                link[c.b] = c.a;
                if (c.d > tol) heal.Add((pt[c.a], pt[c.b]));
            }

            // đi theo chuỗi: vào nét ở 1 đầu, ra ở đầu kia, sang nét được ghép với đầu ra
            var loops = new List<List<Seg>>();
            var used = new bool[m];
            for (int k = 0; k < m; k++)
            {
                if (used[k]) continue;
                var chain = new List<Seg>();
                var ks = new HashSet<int>();
                int cur = k, enter = 2 * k;
                bool closed = false;
                while (true)
                {
                    ks.Add(cur);
                    var part = enter % 2 == 0 ? opens[cur].es : Reversed(opens[cur].es);
                    if (chain.Count > 0 && G.Dist(chain[chain.Count - 1].Q, part[0].P) > tol)
                        chain.Add(new Seg(chain[chain.Count - 1].Q, part[0].P, 0.0));
                    chain.AddRange(part);
                    int p = link[enter ^ 1];
                    if (p < 0) break;
                    if (p == 2 * k)
                    {
                        if (G.Dist(chain[chain.Count - 1].Q, chain[0].P) > tol)
                            chain.Add(new Seg(chain[chain.Count - 1].Q, chain[0].P, 0.0));
                        closed = true;
                        break;
                    }
                    if (used[p / 2] || ks.Contains(p / 2)) break;
                    cur = p / 2;
                    enter = p;
                }
                if (!closed) continue;
                foreach (var x in ks) used[x] = true;
                loops.Add(chain);
            }
            return (loops, heal, link.Select(l => l >= 0).ToArray());
        }

        // Tìm / tạo nút tại điểm p (gộp các điểm cách nhau < tol)
        int Node(P2 p)
        {
            long ix = (long)Math.Truncate(p.X / cs), iy = (long)Math.Truncate(p.Y / cs);
            for (long dx = -1; dx <= 1; dx++)
                for (long dy = -1; dy <= 1; dy++)
                    if (grid.TryGetValue((ix + dx, iy + dy), out var cell))
                        for (int k = cell.Count - 1; k >= 0; k--)
                            if (G.Dist(p, nodes[cell[k]]) < tol) return cell[k];
            int r = nodes.Count;
            nodes.Add(p);
            if (!grid.TryGetValue((ix, iy), out var c)) grid[(ix, iy)] = c = new List<int>();
            c.Add(r);
            return r;
        }

        void AddEdge(P2 P, P2 Q, double b)
        {
            int u = Node(P), v = Node(Q);
            if (u != v) edges.Add(u < v ? new Edge(u, v, b) : new Edge(v, u, -b));
        }

        static List<P2> SegX(SegRec s1, SegRec s2, double tl)
        {
            if (s1.A == null && s2.A == null) return G.LlX(s1.P, s1.Q, s2.P, s2.Q, tl);
            if (s1.A == null) return G.LaX(s1.P, s1.Q, s2.A, tl);
            if (s2.A == null) return G.LaX(s2.P, s2.Q, s1.A, tl);
            return G.AaX(s1.A, s2.A, tl);
        }

        static Outline OutlineOf(List<Seg> es)
        {
            var pts = new List<P2>();
            foreach (var sg in es)
            {
                pts.Add(sg.P);
                pts.AddRange(G.ArcInnerPts(sg.P, sg.Q, sg.B));
            }
            return new Outline { Pts = pts, Box = Box.Of(pts), Area = G.PolyArea(pts), Centroid = InnerPt(pts) };
        }

        // Điểm chắc chắn nằm TRONG vòng kín: trọng tâm, khối lõm (chữ C, chữ L) thì lấy sát giữa cạnh dài nhất
        static P2? InnerPt(List<P2> pts)
        {
            if (pts.Count < 3) return null;
            var c = G.Centroid(pts);
            if (c.HasValue && G.Inside(c.Value, pts)) return c;
            int n = pts.Count, bi = -1;
            double bl = 0;
            for (int i = 0; i < n; i++)
            {
                double l = G.Dist(pts[i], pts[(i + 1) % n]);
                if (l > bl) { bl = l; bi = i; }
            }
            if (bi < 0 || bl <= 0) return c;
            P2 P = pts[bi], Q = pts[(bi + 1) % n];
            var mid = new P2((P.X + Q.X) / 2.0, (P.Y + Q.Y) / 2.0);
            var nor = new P2((P.Y - Q.Y) / bl, (Q.X - P.X) / bl);
            for (double e = 0.01 * bl; e > 1e-6 * bl; e /= 4)
                foreach (var sg in new[] { 1.0, -1.0 })
                {
                    var q = new P2(mid.X + sg * e * nor.X, mid.Y + sg * e * nor.Y);
                    if (G.Inside(q, pts)) return q;
                }
            return c;
        }

        // Khối "lá": không chứa khối nhỏ hơn bên trong (ranh giới cả khu chứa các khối -> bỏ qua).
        // b nằm trong a: điểm trong của b nằm trong a VÀ quá nửa đỉnh của b nằm trong a
        // (khối lõm kề bên có trọng tâm lọt sang khối khác không bị tính là "nằm trong")
        static List<Outline> LeafOutlines(List<Outline> outl) =>
            outl.Where(a => !outl.Any(b => !ReferenceEquals(a, b) && b.Area < a.Area && b.Centroid.HasValue
                                           && a.Box.Contains(b.Centroid.Value, 0.0)
                                           && G.Inside(b.Centroid.Value, a.Pts)
                                           && 2 * b.Pts.Count(p => G.Inside(p, a.Pts)) > b.Pts.Count)).ToList();

        static bool InLeaf(P2 p, List<Outline> leaf) => leaf.Any(o => o.Box.Contains(p, 0.0) && G.Inside(p, o.Pts));

        // Cắt 1 đoạn tại các điểm cắt -> thêm cạnh vào đồ thị
        void SplitSeg(SegRec sg, List<P2> cuts)
        {
            P2 P = sg.P, Q = sg.Q;
            var A = sg.A;
            double L = A != null ? A.R * Math.Abs(A.Sweep) : G.Dist(P, Q);
            var us = new List<double>();
            foreach (var X in cuts)
            {
                double u = A != null ? G.ArcU(A, X) : G.Dot(X - P, Q - P) / (L * L);
                if (u * L > tol && (1.0 - u) * L > tol) us.Add(u);
            }
            us.Sort();
            us.Add(1.0);
            double ua = 0.0;
            P2 Pa = P;
            foreach (var ub in us)
            {
                P2 Pb = ub == 1.0 ? Q : A != null ? G.ArcPt(A, ub) : P + (Q - P) * ub;
                AddEdge(Pa, Pb, A != null ? Math.Tan((ub - ua) * A.Sweep / 4.0) : 0.0);
                ua = ub;
                Pa = Pb;
            }
        }

        // Bỏ cạnh trùng nhau
        static List<Edge> Dedupe(List<Edge> lst)
        {
            var sorted = lst.Select((e, i) => (e, i)).OrderBy(t => t.e.U).ThenBy(t => t.e.V).ThenBy(t => t.e.B).ThenBy(t => t.i);
            var res = new List<Edge>();
            Edge? prev = null;
            foreach (var t in sorted)
            {
                var e = t.e;
                if (!(prev.HasValue && prev.Value.U == e.U && prev.Value.V == e.V && Math.Abs(prev.Value.B - e.B) <= 1e-6))
                    res.Add(e);
                prev = e;
            }
            return res;
        }

        // Bỏ các cạnh cụt (đầu thừa, nét vượt qua biên)
        static List<Edge> Prune(List<Edge> lst)
        {
            while (lst.Count > 0)
            {
                var deg = new Dictionary<int, int>();
                foreach (var e in lst)
                {
                    deg[e.U] = deg.TryGetValue(e.U, out var a) ? a + 1 : 1;
                    deg[e.V] = deg.TryGetValue(e.V, out var b) ? b + 1 : 1;
                }
                var next = lst.Where(e => deg[e.U] != 1 && deg[e.V] != 1).ToList();
                if (next.Count == lst.Count) break;
                lst = next;
            }
            return lst;
        }

        // Tất cả vòng kín của đồ thị -> (đỉnh, id nửa cạnh). Nửa cạnh 2i = U->V, 2i+1 = V->U
        static List<(List<Vtx> vs, List<int> ids)> Faces(List<Edge> lst, List<P2> nodeArr)
        {
            int m = lst.Count * 2;
            var from = new int[m];
            var to = new int[m];
            var bul = new double[m];
            for (int i = 0; i < lst.Count; i++)
            {
                from[2 * i] = lst[i].U; to[2 * i] = lst[i].V; bul[2 * i] = lst[i].B;
                from[2 * i + 1] = lst[i].V; to[2 * i + 1] = lst[i].U; bul[2 * i + 1] = -lst[i].B;
            }
            // góc tiếp tuyến tại nút đầu của mỗi nửa cạnh
            var ang = new double[m];
            for (int h = 0; h < m; h++)
                ang[h] = G.Norm(G.Ang(nodeArr[from[h]], nodeArr[to[h]]) - 2.0 * Math.Atan(bul[h]));
            // nửa cạnh đi ra từ mỗi nút, xếp ngược chiều kim đồng hồ
            var outl = new List<int>[nodeArr.Count];
            var posIn = new int[m];
            foreach (var h in Enumerable.Range(0, m).OrderBy(h => from[h]).ThenBy(h => ang[h]).ThenBy(h => h))
            {
                var l = outl[from[h]] ?? (outl[from[h]] = new List<int>());
                posIn[h] = l.Count;
                l.Add(h);
            }
            // nửa cạnh tiếp theo khi đi vòng quanh mặt (mặt nằm bên trái)
            int Next(int h)
            {
                int tw = h ^ 1;
                var l = outl[to[h]];
                int pos = posIn[tw];
                return pos == 0 ? l[l.Count - 1] : l[pos - 1];
            }
            var visited = new bool[m];
            var res = new List<(List<Vtx>, List<int>)>();
            for (int h = 0; h < m; h++)
            {
                if (visited[h]) continue;
                var cyc = new List<int>();
                int x = h, guard = 0;
                while (guard < m && !(cyc.Count > 0 && x == h))
                {
                    cyc.Add(x);
                    visited[x] = true;
                    x = Next(x);
                    guard++;
                }
                if (x == h)
                    res.Add((cyc.Select(id => new Vtx(nodeArr[from[id]], bul[id])).ToList(), cyc));
            }
            res.Reverse();
            return res;
        }

        BuildResult Run(IList<List<Seg>> ents, IList<string> layers, double diag, double gap, double snap)
        {
            var r = new BuildResult { NEnts = ents.Count };
            var segs = new List<SegRec>();
            var outl = new List<Outline>();
            var opens = new List<(int ent, List<Seg> es)>();
            var ends = new List<(P2 p, P2 dir, int ent)>();

            // 1. đọc đoạn 2D từ các nét
            int k = 0;
            for (int i = 0; i < ents.Count; i++)
            {
                var es = ents[i];
                if (es == null || es.Count == 0) continue;
                foreach (var sg in es)
                    segs.Add(new SegRec
                    {
                        K = k++, Ent = i, P = sg.P, Q = sg.Q, B = sg.B,
                        A = G.IsArc(sg.B) ? G.ArcInfo(sg.P, sg.Q, sg.B) : null,
                        Box = G.SegBox(sg.P, sg.Q, sg.B)
                    });
                Seg first = es[0], last = es[es.Count - 1];
                if (G.Dist(first.P, last.Q) <= tol)
                    outl.Add(OutlineOf(es));          // nét kín -> KHỐI
                else
                    opens.Add((i, es));
            }

            // nét bao gãy / hở: ghép các nét hở nối đầu nhau thành KHỐI, nối ảo chỗ hở
            var ch = ChainOpen(opens, layers, Math.Max(snap, 2.0 * tol));
            foreach (var lp in ch.loops) outl.Add(OutlineOf(lp));
            r.NChain = ch.loops.Count;
            r.NHeal = ch.heal.Count;
            // đầu mút chưa ghép với nét nào -> xét nối ảo theo hướng nét (bước 3)
            for (int o = 0; o < opens.Count; o++)
            {
                var es = opens[o].es;
                if (!ch.paired[2 * o]) ends.Add((es[0].P, G.DirOut(es[0], true), opens[o].ent));
                if (!ch.paired[2 * o + 1]) ends.Add((es[es.Count - 1].Q, G.DirOut(es[es.Count - 1], false), opens[o].ent));
            }
            var leaf = LeafOutlines(outl);

            // 2. giao điểm: quét theo trục X
            var lc = new List<(int seg, P2 x)>();
            var lx = new Dictionary<int, List<P2>>();
            void AddLx(int ent, P2 x)
            {
                if (!lx.TryGetValue(ent, out var l)) lx[ent] = l = new List<P2>();
                l.Add(x);
            }
            var srt = segs.OrderBy(s => s.Box.MinX).ToList();
            int ncross = 0;
            for (int a = 0; a < srt.Count; a++)
            {
                var r1 = srt[a];
                double lim = r1.Box.MaxX + tol;
                for (int c = a + 1; c < srt.Count && srt[c].Box.MinX <= lim; c++)
                {
                    var r2 = srt[c];
                    if (r1.Ent == r2.Ent || !r1.Box.Overlaps(r2.Box, tol)) continue;
                    foreach (var X in SegX(r1, r2, tol))
                    {
                        lc.Add((r1.K, X)); lc.Add((r2.K, X));
                        AddLx(r1.Ent, X); AddLx(r2.Ent, X);
                        ncross++;
                    }
                }
            }

            // 3. nét hở: nối ẢO tới nét gần nhất (không vẽ vào bản vẽ)
            var virt = new List<(P2 a, P2 b)>();
            foreach (var en in ends)
            {
                lx.TryGetValue(en.ent, out var xs);
                bool touch = xs != null && xs.Any(X => G.Dist(X, en.p) <= 2.0 * tol);
                bool hit = xs != null && xs.Any(X => G.Dist(X, en.p) <= gap);
                // chỉ nối ảo từ đầu nét nằm TRONG khối (không bắn qua đường)
                if (touch || hit || (leaf.Count > 0 && !InLeaf(en.p, leaf))) continue;
                var rayEnd = en.p + en.dir * gap;
                var rec = new SegRec { K = -1, Ent = -1, P = en.p, Q = rayEnd, B = 0.0, Box = G.SegBox(en.p, rayEnd, 0.0) };
                double bd = double.MaxValue;
                P2 bx = default;
                int bk = -1;
                foreach (var sg in segs)
                {
                    if (!rec.Box.Overlaps(sg.Box, tol)) continue;
                    foreach (var X in SegX(rec, sg, tol))
                    {
                        double d = G.Dist(en.p, X);
                        if (d > 2.0 * tol && d < bd) { bd = d; bx = X; bk = sg.K; }
                    }
                }
                if (bk >= 0)
                {
                    virt.Add((en.p, bx));
                    lc.Add((bk, bx));
                }
            }

            // 4. cắt đoạn tại điểm cắt -> cạnh đồ thị
            var cuts = lc.GroupBy(c => c.seg).ToDictionary(g => g.Key, g => g.Select(c => c.x).ToList());
            var none = new List<P2>();
            foreach (var sg in segs) SplitSeg(sg, cuts.TryGetValue(sg.K, out var xs) ? xs : none);
            foreach (var v in virt) AddEdge(v.a, v.b, 0.0);
            foreach (var h in ch.heal) AddEdge(h.a, h.b, 0.0);

            // 5. bỏ cạnh trùng, cạnh cụt
            var edgeList = Prune(Dedupe(edges));

            // 6. vòng kín = lô
            double areaTol = Math.Max(100.0 * tol * tol, diag * diag * 1e-10);
            var pairs = new List<(int edge, int lot)>();
            foreach (var f in Faces(edgeList, nodes))
            {
                if (G.FaceArea(f.vs) <= areaTol) continue;
                var vs = G.Simplify(f.vs);
                var sd = G.Seed(vs, diag * 0.002);
                // vùng nằm ngoài mọi khối (đường, vỉa hè) -> không phải lô
                if (leaf.Count > 0 && !InLeaf(sd, leaf)) { r.NOut++; continue; }
                int li = r.Lots.Count;
                r.Lots.Add(new LotFace { Vs = vs, Seed = sd });
                foreach (var id in f.ids) pairs.Add((id / 2, li));
            }

            // 7. lô kề nhau: 1 cạnh thuộc 2 lô
            pairs = pairs.OrderBy(p => p.edge).ThenBy(p => p.lot).ToList();
            for (int i = 1; i < pairs.Count; i++)
            {
                var prev = pairs[i - 1];
                var pr = pairs[i];
                if (pr.edge != prev.edge || pr.lot == prev.lot) continue;
                var ed = edgeList[pr.edge];
                P2 P = nodes[ed.U], Q = nodes[ed.V];
                r.Adj.Add(new Adj(prev.lot, pr.lot, G.Dist(P, Q), G.Ang(P, Q)));
            }
            r.Adj.Reverse();

            r.NSegs = segs.Count;
            r.NCross = ncross;
            r.NEnds = ends.Count;
            r.NVirt = virt.Count;
            r.NLeaf = leaf.Count;
            return r;
        }
    }
}
