using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using ToolQuyHoach.Common;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Application;

[assembly: CommandClass(typeof(ToolQuyHoach.Commands.FdtCommand))]

namespace ToolQuyHoach.Commands
{
    // Cài đặt lệnh FDT (lưu %APPDATA%\ToolQuyHoach\fdt.xml)
    public class FdtSettings
    {
        public int Dec = 2;          // làm chẵn cạnh / diện tích tới số lẻ này
        public double Tol = 0.005;   // cạnh lệch số chẵn tối đa bao nhiêu m thì sửa
    }

    // FDT: sửa lô bo xong đo diện tích ra x,99999999 (cạnh đo đều chẵn).
    // Dời đỉnh rất nhỏ cho: cạnh = số chẵn, góc gần vuông = đúng 90°, đỉnh gần thẳng hàng = thẳng hàng,
    // diện tích = số chẵn. Đỉnh chung giữa các lô liền kề dời cùng nhau (không hở mép).
    public class FdtCommand
    {
        sealed class Lot
        {
            public ObjectId Id;
            public int[] N;          // node của từng đỉnh (bỏ đỉnh cuối trùng đỉnh đầu)
            public double[] B;       // bulge
            public bool DupLast;     // polyline hở có đỉnh cuối trùng đỉnh đầu
            public bool Arc;
            public Polyline Pl;
            public double TA = double.NaN;
        }

        sealed class Con { public int K; public int[] Nd; public double T; }   // K: 0 cạnh, 1 vuông, 2 thẳng hàng, 3 diện tích

        // Cài đặt FDT (số lẻ, độ lệch cạnh)
        [CommandMethod("FDTS")]
        public void FdtS()
        {
            var s = SettingsStore.Load<FdtSettings>("fdt");
            using (var f = new FdtForm(s))
                if (AcApp.ShowModalDialog(f) != DialogResult.OK) return;
            s.Dec = Math.Max(0, Math.Min(6, s.Dec));
            if (s.Tol <= 0) s.Tol = 0.005;
            SettingsStore.Save("fdt", s);
        }

        // Gõ là quét luôn 1 lượt (không hộp thoại), dùng cài đặt đã lưu
        [CommandMethod("FDT", CommandFlags.UsePickSet | CommandFlags.Redraw)]
        public void Fdt()
        {
            var doc = AcApp.DocumentManager.MdiActiveDocument;
            var db = doc.Database;
            var ed = doc.Editor;
            var s = SettingsStore.Load<FdtSettings>("fdt");
            s.Dec = Math.Max(0, Math.Min(6, s.Dec));
            if (s.Tol <= 0) s.Tol = 0.005;

            var filter = new SelectionFilter(new[] { new TypedValue((int)DxfCode.Start, "LWPOLYLINE,LINE") });
            var sel = ed.SelectImplied();
            if (sel.Status != PromptStatus.OK)
            {
                var pso = new PromptSelectionOptions
                {
                    MessageForAdding = $"\n[FDT: chẵn {s.Dec} số lẻ, cạnh lệch ≤ {s.Tol.ToString("0.####", CultureInfo.InvariantCulture)}m] Quét chọn các lô + nét chia lô "
                };
                pso.Keywords.Add("Thietlap");
                pso.MessageForAdding += pso.Keywords.GetDisplayString(true) + ": ";
                // T = mở cài đặt ngay trong lúc chọn (thay lệnh FDTS)
                pso.KeywordInput += (o, e) =>
                {
                    FdtS();
                    var n = SettingsStore.Load<FdtSettings>("fdt");
                    s.Dec = Math.Max(0, Math.Min(6, n.Dec));
                    s.Tol = n.Tol > 0 ? n.Tol : 0.005;
                    ed.WriteMessage($"\n>> FDT: chẵn {s.Dec} số lẻ, cạnh lệch ≤ {s.Tol.ToString("0.####", CultureInfo.InvariantCulture)}m");
                };
                sel = ed.GetSelection(pso, filter);
            }
            if (sel.Status != PromptStatus.OK) return;

            int nLot, nFix, nArea, nFail, nNet;
            var fails = new List<ObjectId>();
            using (var tr = db.TransactionManager.StartTransaction())
            {
                var lots = new List<Lot>();
                var nets = new List<Entity>();
                foreach (var id in sel.Value.GetObjectIds())
                {
                    var e = tr.GetObject(id, OpenMode.ForRead);
                    if (e is Polyline pl && pl.NumberOfVertices >= 3) lots.Add(new Lot { Id = id, Pl = pl });
                    else if (e is Polyline || e is Line) nets.Add((Entity)e);
                }
                Run(lots, nets, s.Dec, s.Tol, fails, out nLot, out nFix, out nArea, out nNet);
                nFail = fails.Count;
                tr.Commit();
            }
            ed.WriteMessage($"\n-> FDT: {nLot} lô, đã sửa {nFix} lô; {nArea} lô diện tích đã chẵn {s.Dec} số lẻ; {nNet} nét chia dời theo đỉnh lô.");
            if (nFail > 0)
            {
                ed.WriteMessage($"\n   {nFail} lô không sửa được (cạnh/góc không khớp nhau, giữ nguyên) - đang được chọn sẵn.");
                ed.SetImpliedSelection(fails.ToArray());
            }
        }

        internal static void Run(List<Polyline> pls, List<Entity> nets, int dec, double tol, out int nFix, out int nArea, out int nNet, List<ObjectId> fails)
        {
            var lots = pls.Select(p => new Lot { Id = p.ObjectId, Pl = p }).ToList();
            Run(lots, nets, dec, tol, fails, out _, out nFix, out nArea, out nNet);
        }

        static void Run(List<Lot> lots, List<Entity> nets, int dec, double tol, List<ObjectId> fails, out int nLot, out int nFix, out int nArea, out int nNet)
        {
            nFix = nArea = nNet = 0;
            nets = nets == null ? new List<Entity>() : new List<Entity>(nets);
            // ---- gom đỉnh chung thành node ----
            var X = new List<double>(); var Y = new List<double>();
            var cell = new Dictionary<(long, long), List<int>>();
            double ox = double.NaN, oy = 0, mt = 1e-6;
            int Node(Point2d p)
            {
                if (double.IsNaN(ox)) { ox = p.X; oy = p.Y; }
                double x = p.X - ox, y = p.Y - oy;
                long cx = (long)Math.Floor(x / mt), cy = (long)Math.Floor(y / mt);
                for (long i = cx - 1; i <= cx + 1; i++)
                    for (long j = cy - 1; j <= cy + 1; j++)
                        if (cell.TryGetValue((i, j), out var l))
                            foreach (var k in l) if (Math.Abs(X[k] - x) <= mt && Math.Abs(Y[k] - y) <= mt) return k;
                X.Add(x); Y.Add(y);
                if (!cell.TryGetValue((cx, cy), out var lst)) cell[(cx, cy)] = lst = new List<int>();
                lst.Add(X.Count - 1);
                return X.Count - 1;
            }
            var good = new List<Lot>();
            foreach (var l in lots)
            {
                var pl = l.Pl;
                int n = pl.NumberOfVertices;
                var p0 = pl.GetPoint2dAt(0);
                bool dup = pl.GetPoint2dAt(n - 1).GetDistanceTo(p0) <= mt;
                if (!pl.Closed && !dup) { nets.Add(pl); continue; }   // polyline hở = nét chia
                if (dup) n--;
                if (n < 3) { nets.Add(pl); continue; }
                var nd = new List<int>(); var bu = new List<double>();
                for (int i = 0; i < n; i++)
                {
                    int k = Node(pl.GetPoint2dAt(i));
                    double b = pl.GetBulgeAt(i);
                    if (nd.Count > 0 && nd[nd.Count - 1] == k) { bu[bu.Count - 1] = b; continue; }   // đỉnh trùng liên tiếp
                    nd.Add(k); bu.Add(b);
                }
                if (nd.Count > 1 && nd[nd.Count - 1] == nd[0]) { nd.RemoveAt(nd.Count - 1); bu.RemoveAt(bu.Count - 1); }
                if (nd.Count < 3 || nd.Distinct().Count() != nd.Count) { nets.Add(pl); continue; }   // tự cắt / quay lại đỉnh cũ: không sửa, chỉ dời theo
                l.N = nd.ToArray(); l.B = bu.ToArray(); l.DupLast = dup; l.Arc = l.B.Any(b => Math.Abs(b) > 1e-9);
                good.Add(l);
            }
            nLot = good.Count;
            if (good.Count == 0) return;

            int nn = X.Count;
            var x0 = X.ToArray(); var y0 = Y.ToArray();
            var xs = X.ToArray(); var ys = Y.ToArray();
            var fix = new bool[nn];
            foreach (var l in good)
                for (int i = 0; i < l.N.Length; i++)
                    if (l.Arc && (Math.Abs(l.B[i]) > 1e-9 || Math.Abs(l.B[(i + l.N.Length - 1) % l.N.Length]) > 1e-9)) fix[l.N[i]] = true;   // đầu cung: giữ nguyên

            // ---- nhóm các lô dính nhau ----
            var par = Enumerable.Range(0, nn).ToArray();
            int Find(int a) { while (par[a] != a) a = par[a] = par[par[a]]; return a; }
            foreach (var l in good) for (int i = 1; i < l.N.Length; i++) par[Find(l.N[i])] = Find(l.N[0]);
            double step = Math.Pow(10, -dec);
            double sinA = Math.Sin(0.05 * Math.PI / 180);

            foreach (var comp in good.GroupBy(l => Find(l.N[0])))
            {
                var cl = comp.ToList();
                var nodes = cl.SelectMany(l => l.N).Distinct().ToList();
                // ràng buộc cạnh / góc / diện tích
                var cons = new List<Con>();
                var dev = new Dictionary<Con, double>();
                var areaC = new List<Con>();
                foreach (var l in cl)
                {
                    if (l.Arc) continue;
                    // diện tích gần số chẵn -> về số chẵn; còn lại giữ nguyên diện tích cũ (làm chẵn cạnh không được làm sai diện tích)
                    double A = Math.Abs(Area(xs, ys, l.N)), T = Math.Round(A / step) * step;
                    areaC.Add(new Con { K = 3, Nd = l.N, T = Math.Abs(A - T) <= 0.1 * step ? T : A });
                }
                var seenE = new HashSet<(int, int)>();
                foreach (var l in cl)
                {
                    int m = l.N.Length;
                    for (int i = 0; i < m; i++)
                    {
                        int a = l.N[i], b = l.N[(i + 1) % m];
                        if (Math.Abs(l.B[i]) > 1e-9) continue;
                        var key = a < b ? (a, b) : (b, a);
                        if (!seenE.Add(key)) continue;
                        double L = Dist(xs, ys, a, b), T = Math.Round(L / step) * step;
                        if (T > 0 && Math.Abs(L - T) <= tol) { var cn = new Con { K = 0, Nd = new[] { a, b }, T = T }; cons.Add(cn); dev[cn] = Math.Abs(L - T); }
                    }
                    for (int i = 0; i < m; i++)
                    {
                        int ip = (i + m - 1) % m;
                        if (Math.Abs(l.B[ip]) > 1e-9 || Math.Abs(l.B[i]) > 1e-9) continue;
                        int a = l.N[ip], b = l.N[i], c = l.N[(i + 1) % m];
                        double e1x = xs[a] - xs[b], e1y = ys[a] - ys[b], e2x = xs[c] - xs[b], e2y = ys[c] - ys[b];
                        double nrm = Math.Sqrt((e1x * e1x + e1y * e1y) * (e2x * e2x + e2y * e2y));
                        if (nrm < 1e-12) continue;
                        double cs = (e1x * e2x + e1y * e2y) / nrm, sn = (e1x * e2y - e1y * e2x) / nrm;
                        if (Math.Abs(cs) < sinA) cons.Add(new Con { K = 1, Nd = new[] { a, b, c } });
                        else if (Math.Abs(sn) < sinA && cs < 0) cons.Add(new Con { K = 2, Nd = new[] { a, b, c } });
                    }
                }
                void Revert() { foreach (var k in nodes) { xs[k] = x0[k]; ys[k] = y0[k]; } }
                bool Ok() => nodes.All(k => Math.Abs(xs[k] - x0[k]) <= 2 * tol && Math.Abs(ys[k] - y0[k]) <= 2 * tol);

                // thử từ đủ tới bớt: cạnh lệch nhiều (có thể là cạnh lẻ thật) bỏ trước.
                // Góc vuông / thẳng hàng (nét chia vuông góc mặt tiền) KHÔNG BAO GIỜ bỏ: không giữ được thì để nguyên lô.
                var len = cons.Where(c => c.K == 0).ToList();
                var ang = cons.Where(c => c.K != 0).ToList();
                var tries = new List<List<Con>>
                {
                    len.Concat(ang).Concat(areaC).ToList(),
                    len.Where(c => dev[c] <= tol / 20).Concat(ang).Concat(areaC).ToList(),
                    ang.Concat(areaC).ToList(),
                    len.Concat(ang).ToList(),
                    ang.ToList(),
                };
                bool ok = false;
                foreach (var t in tries)
                {
                    if (t.Count == 0) continue;
                    ok = Solve(t, xs, ys, fix) && Ok();
                    if (ok) break;
                    Revert();
                }
                if (!ok) fails.AddRange(cl.Select(l => l.Id));
            }

            // ---- ghi lại đỉnh ----
            var uses = new Dictionary<int, List<(Lot l, int i)>>();
            foreach (var l in good) for (int i = 0; i < l.N.Length; i++)
                {
                    if (!uses.TryGetValue(l.N[i], out var u)) uses[l.N[i]] = u = new List<(Lot, int)>();
                    u.Add((l, i));
                }
            var changed = new HashSet<Lot>();
            void Put(int k)
            {
                foreach (var (l, i) in uses[k])
                {
                    var p = new Point2d(ox + xs[k], oy + ys[k]);
                    SetPt(l, i, p);
                    changed.Add(l);
                }
            }
            for (int k = 0; k < nn; k++) if (xs[k] != x0[k] || ys[k] != y0[k]) Put(k);

            // ---- tinh chỉnh cuối (dời vài phần tỷ mm) cho CAD đo ra đúng số chẵn ----
            double Err(Lot l) => double.IsNaN(l.TA) ? 0 : Math.Abs(Math.Abs(l.Pl.Area) - l.TA);
            foreach (var l in good)
            {
                if (l.Arc) continue;
                double A = Math.Abs(l.Pl.Area), T = Math.Round(A / step) * step;
                if (Math.Abs(A - T) <= 1e-5) l.TA = T;
            }
            foreach (var l in good)
            {
                if (double.IsNaN(l.TA)) continue;
                for (int pass = 0; pass < 4 && Err(l) > 0; pass++)
                {
                    bool imp = false;
                    foreach (var k in l.N.OrderBy(k => uses[k].Count))
                    {
                        if (fix[k]) continue;
                        foreach (int ulp in new[] { 1, -1, 2, -2, 4, -4, 8, -8, 16, -16, 64, -64 })
                            for (int ax = 0; ax < 2; ax++)
                            {
                                if (Err(l) == 0) goto done;
                                var aff = uses[k].Select(u => u.l).Distinct().ToList();
                                double before = aff.Sum(Err);
                                double sx = xs[k], sy = ys[k];
                                double wx = ox + sx, wy = oy + sy;
                                if (ax == 0) wx = Ulp(wx, ulp); else wy = Ulp(wy, ulp);
                                xs[k] = wx - ox; ys[k] = wy - oy;
                                foreach (var (ll, i) in uses[k]) SetPt(ll, i, new Point2d(wx, wy));
                                double after = aff.Sum(Err);
                                if (after < before) { imp = true; foreach (var a in aff) changed.Add(a); }
                                else
                                {
                                    xs[k] = sx; ys[k] = sy;
                                    foreach (var (ll, i) in uses[k]) SetPt(ll, i, new Point2d(ox + sx, oy + sy));
                                }
                            }
                    }
                done:
                    if (!imp) break;
                }
            }
            // ---- nét chia lô: đầu nét / đỉnh trùng đỉnh lô cũ -> dời theo đỉnh lô mới ----
            int FindOld(double wx, double wy)
            {
                const double nt = 1e-5;
                double x = wx - ox, y = wy - oy;
                long cx = (long)Math.Floor(x / mt), cy = (long)Math.Floor(y / mt), r = (long)Math.Ceiling(nt / mt);
                int best = -1; double bd = nt;
                for (long i = cx - r; i <= cx + r; i++)
                    for (long j = cy - r; j <= cy + r; j++)
                        if (cell.TryGetValue((i, j), out var l))
                            foreach (var k in l)
                            {
                                double d = Math.Max(Math.Abs(x0[k] - x), Math.Abs(y0[k] - y));
                                if (d <= bd) { bd = d; best = k; }
                            }
                return best;
            }
            bool Moved(int k) => k >= 0 && (xs[k] != x0[k] || ys[k] != y0[k]);
            foreach (var e in nets)
            {
                bool any = false;
                if (e is Line ln)
                {
                    int a = FindOld(ln.StartPoint.X, ln.StartPoint.Y), b = FindOld(ln.EndPoint.X, ln.EndPoint.Y);
                    if (Moved(a) || Moved(b))
                    {
                        if (!ln.ObjectId.IsNull && !ln.IsWriteEnabled) ln.UpgradeOpen();
                        if (Moved(a)) ln.StartPoint = new Point3d(ox + xs[a], oy + ys[a], ln.StartPoint.Z);
                        if (Moved(b)) ln.EndPoint = new Point3d(ox + xs[b], oy + ys[b], ln.EndPoint.Z);
                        any = true;
                    }
                }
                else if (e is Polyline pl)
                    for (int i = 0; i < pl.NumberOfVertices; i++)
                    {
                        var p = pl.GetPoint2dAt(i);
                        int k = FindOld(p.X, p.Y);
                        if (!Moved(k)) continue;
                        if (!pl.ObjectId.IsNull && !pl.IsWriteEnabled) pl.UpgradeOpen();
                        pl.SetPointAt(i, new Point2d(ox + xs[k], oy + ys[k]));
                        any = true;
                    }
                if (any) nNet++;
            }

            nFix = changed.Count;
            nArea = good.Count(l => !l.Arc && Math.Abs(Math.Abs(l.Pl.Area) - Math.Round(Math.Abs(l.Pl.Area) / step) * step) < 1e-9);
        }

        static void SetPt(Lot l, int i, Point2d p)
        {
            if (!l.Pl.ObjectId.IsNull && !l.Pl.IsWriteEnabled) l.Pl.UpgradeOpen();
            l.Pl.SetPointAt(i, p);
            if (i == 0 && l.DupLast) l.Pl.SetPointAt(l.Pl.NumberOfVertices - 1, p);
        }

        // Số double kế cận (dời k bước nhỏ nhất máy tính biểu diễn được)
        static double Ulp(double v, int k)
        {
            long b = BitConverter.DoubleToInt64Bits(v);
            b += v >= 0 ? k : -k;
            return BitConverter.Int64BitsToDouble(b);
        }

        static double Dist(double[] x, double[] y, int a, int b) => Math.Sqrt((x[b] - x[a]) * (x[b] - x[a]) + (y[b] - y[a]) * (y[b] - y[a]));

        static double Area(double[] x, double[] y, int[] n)
        {
            double s = 0; int m = n.Length;
            for (int i = 0; i < m; i++) { int a = n[i], b = n[(i + 1) % m]; s += x[a] * y[b] - x[b] * y[a]; }
            return s / 2;
        }

        // Chiếu lần lượt từng ràng buộc (Kaczmarz) tới khi tất cả khớp; dời đỉnh ít nhất
        static bool Solve(List<Con> cons, double[] x, double[] y, bool[] fix)
        {
            if (cons.Count == 0) return true;
            var g = new List<(int n, double gx, double gy)>();
            for (int it = 0; it < 3000; it++)
            {
                double worst = 0;
                foreach (var c in cons)
                {
                    g.Clear();
                    double r = Eval(c, x, y, g);
                    worst = Math.Max(worst, Math.Abs(r));
                    double den = 0;
                    foreach (var t in g) if (!fix[t.n]) den += t.gx * t.gx + t.gy * t.gy;
                    if (den < 1e-30) continue;
                    double lam = r / den;
                    foreach (var t in g) if (!fix[t.n]) { x[t.n] -= lam * t.gx; y[t.n] -= lam * t.gy; }
                }
                if (worst < 1e-11) return true;
                if (double.IsNaN(worst)) return false;
            }
            return false;
        }

        static double Eval(Con c, double[] x, double[] y, List<(int, double, double)> g)
        {
            var n = c.Nd;
            switch (c.K)
            {
                case 0:
                    {
                        int a = n[0], b = n[1];
                        double dx = x[b] - x[a], dy = y[b] - y[a], L = Math.Sqrt(dx * dx + dy * dy);
                        if (L < 1e-12) return 0;
                        g.Add((a, -dx / L, -dy / L)); g.Add((b, dx / L, dy / L));
                        return L - c.T;
                    }
                case 1:
                case 2:
                    {
                        int a = n[0], b = n[1], d = n[2];
                        double e1x = x[a] - x[b], e1y = y[a] - y[b], e2x = x[d] - x[b], e2y = y[d] - y[b];
                        double nr = Math.Sqrt((e1x * e1x + e1y * e1y) * (e2x * e2x + e2y * e2y));
                        if (nr < 1e-12) return 0;
                        if (c.K == 1)
                        {
                            g.Add((a, e2x / nr, e2y / nr)); g.Add((d, e1x / nr, e1y / nr)); g.Add((b, -(e1x + e2x) / nr, -(e1y + e2y) / nr));
                            return (e1x * e2x + e1y * e2y) / nr;
                        }
                        g.Add((a, e2y / nr, -e2x / nr)); g.Add((d, -e1y / nr, e1x / nr)); g.Add((b, (e1y - e2y) / nr, (e2x - e1x) / nr));
                        return (e1x * e2y - e1y * e2x) / nr;
                    }
                default:
                    {
                        double A = Area(x, y, n), sg = A >= 0 ? 1 : -1;
                        int m = n.Length;
                        for (int i = 0; i < m; i++)
                        {
                            int p = n[(i + m - 1) % m], q = n[(i + 1) % m];
                            g.Add((n[i], sg * (y[q] - y[p]) / 2, sg * (x[p] - x[q]) / 2));
                        }
                        return Math.Abs(A) - c.T;
                    }
            }
        }
    }

    internal sealed class FdtForm : Form
    {
        public FdtForm(FdtSettings s)
        {
            FormKit.Setup(this, "Sửa lô diện tích lẻ x,9999 (FDT)");
            var root = new TableLayoutPanel { ColumnCount = 1, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink };
            var g = FormKit.Grid();
            var tD = FormKit.Row(g, "Làm chẵn tới số lẻ:", s.Dec.ToString(CultureInfo.InvariantCulture), 60);
            var tT = FormKit.Row(g, "Cạnh lệch tối đa được sửa (m):", s.Tol.ToString("0.#####", CultureInfo.InvariantCulture), 60);
            FormKit.Note(g, "Quét các lô (polyline kín). Lệnh dời đỉnh rất nhỏ cho cạnh ra số chẵn, góc gần vuông thành đúng 90°, diện tích ra số chẵn. Đỉnh chung giữa các lô dời cùng nhau nên không hở mép. Lô có cạnh cong giữ nguyên 2 đầu cung.");
            root.Controls.Add(FormKit.Group("Thông số", g));
            root.Controls.Add(FormKit.OkCancel(this, () => { s.Dec = (int)FormKit.Num(tD, s.Dec); s.Tol = FormKit.Num(tT, s.Tol); }));
            Controls.Add(root);
            Theme.Apply(this);
        }
    }
}
