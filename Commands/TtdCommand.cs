using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Application;

[assembly: CommandClass(typeof(ToolQuyHoach.Commands.TtdCommand))]

namespace ToolQuyHoach.Commands
{
    // TTD: đưa polyline tới cạnh đích (line / cạnh pline / cung, trong block / xref cũng được).
    //  - Dời (mặc định): tịnh tiến NGUYÊN HÌNH theo hướng 2 cạnh dọc của đầu gần cạnh đích, tới khi chạm cạnh đích.
    //    Hình không biến dạng (đoạn cong giữ nguyên).
    //  - Kéo: giữ thân, kéo dài / cắt ngắn 2 cạnh dọc để cạnh đầu nằm đúng trên cạnh đích (cạnh đầu nghiêng theo đích).
    public class TtdCommand
    {
        sealed class Line2
        {
            public Point2d A; public Vector2d U;
            public Line2(Point2d a, Vector2d u) { A = a; U = u.Length > 1e-9 ? u / u.Length : new Vector2d(1, 0); }
        }

        [CommandMethod("TTD", CommandFlags.Modal | CommandFlags.UsePickSet)]
        public void Ttd()
        {
            var doc = AcApp.DocumentManager.MdiActiveDocument;
            var ed = doc.Editor;
            try { Go(doc.Database, ed); }
            catch (System.Exception ex) { ed.WriteMessage("\nLỗi TTD: " + ex.Message); }
        }

        static void Go(Database db, Editor ed)
        {
            var sel = ed.SelectImplied();
            if (sel.Status != PromptStatus.OK)
                sel = ed.GetSelection(new PromptSelectionOptions { MessageForAdding = "\nChọn các polyline cần đưa tới cạnh đích: " },
                                      new SelectionFilter(new[] { new TypedValue((int)DxfCode.Start, "LWPOLYLINE") }));
            if (sel.Status != PromptStatus.OK) return;
            var ids = sel.Value.GetObjectIds();
            // vùng quét (crossing / window / polygon) của từng polyline: đỉnh nằm trong vùng = đầu sẽ kéo (giống lệnh STRETCH)
            var wins = new Dictionary<ObjectId, List<Point2d>>();
            var picks = new Dictionary<ObjectId, Point2d>();     // click chọn: click gần đầu nào thì kéo đầu đó
            foreach (SelectedObject so in sel.Value)
            {
                if (so == null) continue;
                var w = WinPoly(so);
                if (w != null) wins[so.ObjectId] = w;
                else if (so is PickPointSelectedObject ps && so.SelectionMethod == SelectionMethod.PickPoint)
                {
                    var q = ps.PickPoint.PointOnLine;
                    picks[so.ObjectId] = new Point2d(q.X, q.Y);
                }
            }
            ed.SetImpliedSelection(new ObjectId[0]);

            // đích: quét / chọn 1 hay nhiều đối tượng (line, pline, cung, spline..., cả block / xref)
            var tsel = ed.GetSelection(new PromptSelectionOptions { MessageForAdding = "\nQuét / chọn các đường ĐÍCH cần kéo tới: " },
                new SelectionFilter(new[] { new TypedValue((int)DxfCode.Start, "LINE,LWPOLYLINE,POLYLINE,ARC,CIRCLE,SPLINE,ELLIPSE,INSERT") }));
            if (tsel.Status != PromptStatus.OK) return;

            int ok = 0, fail = 0, lck = 0, moved = 0, byWin = 0, byPick = 0;
            var lens = new List<double>();
            var segs = new List<Curve>();
            try
            {
                using (var tr = db.TransactionManager.StartTransaction())
                {
                    var mine = new HashSet<ObjectId>(ids);
                    foreach (var tid in tsel.Value.GetObjectIds())
                        if (!mine.Contains(tid)) Collect(tr, (Entity)tr.GetObject(tid, OpenMode.ForRead), Matrix3d.Identity, segs, 0);
                    if (segs.Count == 0) { ed.WriteMessage("\n>> Không có đường đích nào (chỉ chọn trúng polyline cần kéo?)."); tr.Commit(); return; }

                    foreach (var id in ids)
                    {
                        var pl = (Polyline)tr.GetObject(id, OpenMode.ForRead);
                        if (((LayerTableRecord)tr.GetObject(pl.LayerId, OpenMode.ForRead)).IsLocked) { lck++; continue; }
                        pl.UpgradeOpen();
                        // thử các cạnh đích gần polyline trước ; luôn KÉO đầu ôm theo cạnh đích,
                        // không kéo được với cạnh nào (cạnh dọc là cung...) thì dời nguyên hình tới cạnh gần nhất
                        var near = segs.Select(s => (s, d: Gap(pl, s))).OrderBy(x => x.d).Take(8).Select(x => x.s).ToList();
                        double? d = null;
                        int nv = pl.NumberOfVertices, cnt = 0;
                        bool[] inside = null;
                        if (wins.TryGetValue(id, out var poly))
                        {
                            inside = new bool[nv];
                            for (int i = 0; i < nv; i++) if (inside[i] = InPoly(pl.GetPoint2dAt(i), poly)) cnt++;
                        }
                        if (cnt > 0 && cnt < nv)
                        {
                            byWin++;
                            d = StretchRuns(pl, inside, segs);      // chỉ kéo các đỉnh nằm trong vùng quét
                        }
                        else if (cnt == 0 && picks.TryGetValue(id, out var pk) && (d = StretchPick(pl, pk, segs)) != null)
                            byPick++;
                        else
                        {
                            if (cnt < nv) foreach (var T in near) if ((d = Stretch(pl, T)) != null) break;
                            if (d == null && (d = Move(pl, near[0])) != null) moved++;   // cả hình trong vùng quét -> dời nguyên hình
                        }
                        if (d == null) fail++; else { ok++; lens.Add(d.Value); }
                    }
                    tr.Commit();
                }
            }
            finally { foreach (var s in segs) s.Dispose(); }
            ed.WriteMessage($"\n>> Đã kéo {ok} polyline tới cạnh đích" + (lens.Count > 0 ? $" ({lens.Min():0.###} - {lens.Max():0.###} m)" : "") + ".");
            if (byWin > 0) ed.WriteMessage($"\n>> {byWin} polyline kéo theo vùng quét (chỉ các đỉnh nằm trong vùng quét).");
            if (byPick > 0) ed.WriteMessage($"\n>> {byPick} polyline kéo đầu gần chỗ click chọn.");
            if (moved > 0) ed.WriteMessage($"\n>> {moved} polyline được dời nguyên hình tới chạm (cả hình nằm trong vùng quét, hoặc không kéo đầu được).");
            if (fail > 0) ed.WriteMessage($"\n>> {fail} polyline không tới được cạnh đích -> giữ nguyên.");
            if (lck > 0) ed.WriteMessage($"\n>> Bỏ qua {lck} polyline nằm trên layer khóa.");
        }

        // khoảng hở giữa polyline và 1 cạnh đích (mặt bằng)
        static double Gap(Polyline pl, Curve s)
        {
            double d = double.MaxValue;
            for (int i = 0; i < pl.NumberOfVertices; i++)
            {
                var v = pl.GetPoint2dAt(i);
                d = Math.Min(d, s.GetClosestPointTo(P3(v), false).DistanceTo(P3(v)));
            }
            foreach (var e in new[] { s.StartPoint, s.EndPoint })
            {
                var q = pl.GetClosestPointTo(new Point3d(e.X, e.Y, pl.Elevation), Vector3d.ZAxis, false);
                d = Math.Min(d, new Point2d(q.X, q.Y).GetDistanceTo(new Point2d(e.X, e.Y)));
            }
            return d;
        }

        // tách đối tượng đích thành từng đoạn (line / cung / ...) phẳng Z = 0 trong WCS ; block / xref đi vào trong
        static void Collect(Transaction tr, Entity e, Matrix3d xf, List<Curve> outList, int depth)
        {
            if (depth > 8) return;
            if (e is BlockReference br)
            {
                var btr = (BlockTableRecord)tr.GetObject(br.BlockTableRecord, OpenMode.ForRead);
                var m = xf * br.BlockTransform;
                foreach (ObjectId id in btr)
                    if (tr.GetObject(id, OpenMode.ForRead) is Entity ce && (ce is Curve || ce is BlockReference))
                        Collect(tr, ce, m, outList, depth + 1);
                return;
            }
            if (!(e is Curve)) return;
            Curve c;
            try { c = (Curve)e.GetTransformedCopy(xf); } catch { return; }
            var parts = new List<Curve>();
            if (c is Polyline || c is Polyline2d || c is Polyline3d)
            {
                var col = new DBObjectCollection();
                try { c.Explode(col); } catch { }
                c.Dispose();
                foreach (DBObject o in col) if (o is Curve cc) parts.Add(cc); else o.Dispose();
            }
            else parts.Add(c);
            var plane = new Plane(Point3d.Origin, Vector3d.ZAxis);
            foreach (var p in parts)
            {
                Curve f;
                try { f = p.GetOrthoProjectedCurve(plane); } catch { f = null; }
                p.Dispose();
                if (f != null) outList.Add(f);
            }
        }

        static double Cross(Vector2d a, Vector2d b) => a.X * b.Y - a.Y * b.X;
        static Point3d P3(Point2d p) => new Point3d(p.X, p.Y, 0);

        // quãng đi từ v theo hướng u tới cạnh đích (cạnh thẳng kéo dài vô hạn): ưu tiên điểm chạm phía trước gần nhất,
        // không có thì điểm phía sau gần nhất (âm = đang vượt quá) ; null = không cắt
        static double? Hit(Point2d v, Vector2d u, Curve T)
        {
            var pts = new Point3dCollection();
            const double R = 1e6;
            using (var xl = new Line(P3(v - u * R), P3(v + u * R)))
            {
                try { T.IntersectWith(xl, Intersect.ExtendThis, pts, IntPtr.Zero, IntPtr.Zero); } catch { return null; }
            }
            double? fw = null, bw = null;
            foreach (Point3d p in pts)
            {
                double s = (new Point2d(p.X, p.Y) - v).DotProduct(u);
                if (s >= -1e-9) { if (fw == null || s < fw) fw = s; }
                else if (bw == null || s > bw) bw = s;
            }
            return fw ?? bw;
        }

        // đường thẳng tiếp tuyến của cạnh đích tại chỗ gần polyline nhất
        static Line2 Local(Polyline pl, Curve T, out Point2d near, out Point2d onT)
        {
            near = default; onT = default;
            double bd = double.MaxValue; Point3d bc = default;
            for (int i = 0; i < pl.NumberOfVertices; i++)
            {
                var v = pl.GetPoint2dAt(i);
                var cp = T.GetClosestPointTo(P3(v), true);
                double d = cp.DistanceTo(P3(v));
                if (d < bd) { bd = d; bc = cp; near = v; }
            }
            onT = new Point2d(bc.X, bc.Y);
            Vector3d tg;
            try { tg = T.GetFirstDerivative(T.GetClosestPointTo(bc, false)); } catch { return null; }
            return new Line2(onT, new Vector2d(tg.X, tg.Y));
        }

        sealed class End { public int Side, A, B; public Vector2d U1, U2; }

        // các đầu polyline hướng về cạnh đích (gần trước): cạnh gần song song cạnh đích (lệch < 45 độ) + các cạnh ngắn kề bên,
        // U1/U2 = hướng 2 cạnh dọc đi về phía đầu (phải là cạnh thẳng). VD hình chữ U: cả 2 đầu.
        static List<End> FindEnds(Polyline pl, Line2 L, Curve T, bool anyWay = false)
        {
            int n = pl.NumberOfVertices;
            bool closed = pl.Closed;
            int nseg = closed ? n : n - 1;
            if (nseg < 3) return new List<End>();
            int W(int i) => ((i % n) + n) % n;
            Point2d V(int i) => pl.GetPoint2dAt(W(i));
            double Len(int k) => V(k).GetDistanceTo(V(k + 1));
            bool Has(int k) => closed || (k >= 0 && k < nseg);
            bool Straight(int k) => Math.Abs(pl.GetBulgeAt(W(k))) < 1e-9;

            // hướng từ thân polyline về phía cạnh đích (để bỏ đầu quay lưng lại cạnh đích)
            var cen = new Vector2d();
            for (int i = 0; i < n; i++) cen += V(i).GetAsVector();
            var c0 = new Point2d(cen.X / n, cen.Y / n);
            Vector2d toward;
            try { var q = T.GetClosestPointTo(P3(c0), true); toward = new Point2d(q.X, q.Y) - c0; } catch { toward = new Vector2d(); }

            var nT = new Vector2d(-L.U.Y, L.U.X);
            var cand = new List<(int k, double d)>();
            for (int k = 0; k < nseg; k++)
            {
                if (Len(k) < 1e-6) continue;          // cạnh đầu có thể là cung (xét theo dây cung)
                var u = (V(k + 1) - V(k)) / Len(k);
                if (Math.Abs(Cross(u, L.U)) > Math.Sin(45 * Math.PI / 180)) continue;
                var mid = V(k) + (V(k + 1) - V(k)) * 0.5;
                cand.Add((k, Math.Abs(nT.DotProduct(mid - L.A))));
            }
            var res = new List<End>();
            var used = new HashSet<int>();
            foreach (var (side, _) in cand.OrderBy(x => x.d))
            {
                if (used.Contains(W(side)) || used.Contains(W(side + 1))) continue;
                double sl = Len(side);
                int a = side, b = side + 1, guard = 0;
                while (Has(a - 1) && Len(a - 1) < 0.6 * sl && !used.Contains(W(a - 1)) && b - (a - 1) < n - 1 && guard++ < n) a--;
                while (Has(b) && Len(b) < 0.6 * sl && !used.Contains(W(b + 1)) && (b + 1) - a < n - 1 && guard++ < 2 * n) b++;
                if (!Has(a - 1) || !Has(b) || !Straight(a - 1) || !Straight(b)) continue;
                if (V(a - 1).GetDistanceTo(V(a)) < 1e-9 || V(b + 1).GetDistanceTo(V(b)) < 1e-9) continue;
                var u1 = V(a) - V(a - 1); var u2 = V(b) - V(b + 1);
                u1 /= u1.Length; u2 /= u2.Length;
                if (!anyWay && toward.Length > 1e-9 && (u1 + u2).DotProduct(toward) <= 0) continue;   // đầu quay lưng lại cạnh đích
                res.Add(new End { Side = side, A = a, B = b, U1 = u1, U2 = u2 });
                for (int i = a; i <= b; i++) used.Add(W(i));
            }
            return res;
        }

        // DỜI: tịnh tiến nguyên hình tới khi chạm cạnh đích (không điểm nào vượt qua)
        static double? Move(Polyline pl, Curve T)
        {
            var L = Local(pl, T, out var near, out var onT);
            if (L == null) return null;
            var toward = onT - near;
            Vector2d dir;
            var end = FindEnds(pl, L, T).FirstOrDefault();
            var um = end == null ? default : end.U1 + end.U2;
            if (end != null && um.Length > 1e-9 && Math.Abs(Cross(um / um.Length, L.U)) > Math.Sin(10 * Math.PI / 180))
                dir = um / um.Length;
            else
            {
                dir = new Vector2d(-L.U.Y, L.U.X);                       // vuông góc cạnh đích
                if (toward.Length > 1e-9 && dir.DotProduct(toward) < 0) dir = -dir;
            }
            if (toward.Length > 1e-9 && dir.DotProduct(toward) < 0) dir = -dir;

            // điểm thử: các đỉnh + điểm chia trên mỗi đoạn (để đoạn cong / cạnh dài cũng không lấn qua cạnh đích)
            int n = pl.NumberOfVertices, nseg = pl.Closed ? n : n - 1;
            const int K = 16;
            double? t = null;
            for (int i = 0; i < nseg; i++)
                for (int k = 0; k < (i == nseg - 1 && !pl.Closed ? K + 1 : K); k++)
                {
                    var q = pl.GetPointAtParameter(i + (double)k / K);
                    var s = Hit(new Point2d(q.X, q.Y), dir, T);
                    if (s != null && (t == null || s < t)) t = s;
                }
            if (t == null) return null;
            pl.TransformBy(Matrix3d.Displacement(new Vector3d(dir.X * t.Value, dir.Y * t.Value, 0)));
            return Math.Abs(t.Value);
        }

        // KÉO: đỉnh đầu chạy dọc 2 cạnh dọc tới cạnh đích ; cạnh vát ngắn đi theo đỉnh cạnh đầu gần nó
        static double? Stretch(Polyline pl, Curve T)
        {
            var L = Local(pl, T, out _, out _);
            if (L == null) return null;
            int n = pl.NumberOfVertices;
            int W(int i) => ((i % n) + n) % n;
            Point2d V(int i) => pl.GetPoint2dAt(W(i));
            // tính hết các đầu trước (trên tọa độ gốc), rồi mới sửa polyline
            var np = new List<(int i, Point2d p)>();
            var sides = new List<(int k, Point2d p0, Point2d p1)>();
            var dist = new List<double>();
            foreach (var end in FindEnds(pl, L, T))
            {
                var um = end.U1 + end.U2;
                um = um.Length > 1e-9 ? um / um.Length : end.U1;
                Vector2d DirOf(int i) => i == end.A ? end.U1 : i == end.B ? end.U2 : um;
                if (Math.Abs(Cross(DirOf(end.Side), L.U)) < Math.Sin(10 * Math.PI / 180) ||
                    Math.Abs(Cross(DirOf(end.Side + 1), L.U)) < Math.Sin(10 * Math.PI / 180)) continue;   // cạnh dọc song song cạnh đích
                double? t0 = Hit(V(end.Side), DirOf(end.Side), T), t1 = Hit(V(end.Side + 1), DirOf(end.Side + 1), T);
                if (t0 == null || t1 == null) continue;
                for (int i = end.A; i <= end.B; i++)
                    np.Add((i, V(i) + DirOf(i) * (i <= end.Side ? t0.Value : t1.Value)));
                sides.Add((end.Side, V(end.Side) + DirOf(end.Side) * t0.Value, V(end.Side + 1) + DirOf(end.Side + 1) * t1.Value));
                dist.Add((Math.Abs(t0.Value) + Math.Abs(t1.Value)) / 2);
            }
            if (sides.Count == 0) return null;
            foreach (var (i, p) in np) pl.SetPointAt(W(i), p);
            // cạnh đầu ôm theo cạnh đích: thẳng nếu đích thẳng, cong theo nếu đích là cung / đường cong
            foreach (var (k, p0, p1) in sides) pl.SetBulgeAt(W(k), Bulge(p0, p1, T));
            return dist.Max();
        }

        // ---------- kéo theo vùng quét ----------

        static List<Point2d> WinPoly(SelectedObject so)
        {
            if (!(so is CrossingOrWindowSelectedObject cw)) return null;
            if (so.SelectionMethod != SelectionMethod.Crossing && so.SelectionMethod != SelectionMethod.Window) return null;
            PickPointDescriptor[] pp;
            try { pp = cw.GetPickPoints(); } catch { return null; }
            if (pp == null || pp.Length < 2) return null;
            var pts = pp.Select(p => new Point2d(p.PointOnLine.X, p.PointOnLine.Y)).ToList();
            if (pts.Count == 2)
            {
                double x0 = Math.Min(pts[0].X, pts[1].X), x1 = Math.Max(pts[0].X, pts[1].X);
                double y0 = Math.Min(pts[0].Y, pts[1].Y), y1 = Math.Max(pts[0].Y, pts[1].Y);
                pts = new List<Point2d> { new Point2d(x0, y0), new Point2d(x1, y0), new Point2d(x1, y1), new Point2d(x0, y1) };
            }
            return pts;
        }

        static bool InPoly(Point2d p, List<Point2d> poly)
        {
            bool c = false;
            for (int i = 0, j = poly.Count - 1; i < poly.Count; j = i++)
                if ((poly[i].Y > p.Y) != (poly[j].Y > p.Y) &&
                    p.X < (poly[j].X - poly[i].X) * (p.Y - poly[i].Y) / (poly[j].Y - poly[i].Y) + poly[i].X) c = !c;
            return c;
        }

        // mỗi dải đỉnh liên tiếp nằm trong vùng quét = 1 đầu: chạy dọc 2 cạnh kề (ngoài vùng) tới cạnh đích gần nhất
        static double? StretchRuns(Polyline pl, bool[] inside, List<Curve> segs)
        {
            int n = pl.NumberOfVertices;
            bool closed = pl.Closed;
            int W(int i) => ((i % n) + n) % n;
            Point2d V(int i) => pl.GetPoint2dAt(W(i));

            var runs = new List<(int a, int b)>();
            if (closed)
            {
                int s = Array.IndexOf(inside, false);
                for (int i = s + 1; i <= s + n; i++)
                    if (inside[W(i)])
                    {
                        int a = i;
                        while (i + 1 <= s + n && inside[W(i + 1)]) i++;
                        runs.Add((a, i));
                    }
            }
            else
                for (int i = 0; i < n; i++)
                    if (inside[i])
                    {
                        int a = i;
                        while (i + 1 < n && inside[i + 1]) i++;
                        runs.Add((a, i));
                    }

            var np = new List<(int i, Point2d p)>();
            var sides = new List<(int k, Point2d p0, Point2d p1, Curve T)>();
            var dist = new List<double>();
            foreach (var (a, b) in runs)
            {
                var rp = Enumerable.Range(a, b - a + 1).Select(V).ToList();
                var cands = segs.Select(s => (s, d: rp.Min(v => s.GetClosestPointTo(P3(v), false).DistanceTo(P3(v)))))
                                .OrderBy(x => x.d).Take(8).Select(x => x.s);
                foreach (var T in cands)
                {
                    var L = LocalAt(rp, T);
                    if (L == null) continue;
                    var end = RunEnd(pl, a, b, L);
                    if (end == null) break;                   // dải này không có cạnh kề thẳng để kéo theo
                    if (end.Side >= 0)
                    {
                        // cạnh đích phải gần song song cạnh đầu (lệch < 45 độ), không thì thử cạnh đích khác
                        var ch = V(end.Side + 1) - V(end.Side);
                        if (ch.Length > 1e-9 && Math.Abs(Cross(ch / ch.Length, L.U)) > Math.Sin(45 * Math.PI / 180)) continue;
                    }
                    int c0 = np.Count, s0 = sides.Count;
                    var r = Calc(pl, end, L, T, np, sides);                    if (r != null) { dist.Add(r.Value); break; }
                    np.RemoveRange(c0, np.Count - c0); sides.RemoveRange(s0, sides.Count - s0);
                }
            }
            if (dist.Count == 0) return null;
            foreach (var (i, p) in np) pl.SetPointAt(W(i), p);
            foreach (var (k, p0, p1, T) in sides) pl.SetBulgeAt(W(k), Bulge(p0, p1, T));
            return dist.Max();
        }

        // click chọn: đầu chứa đỉnh gần chỗ click nhất (không có thì đầu gần chỗ click nhất) -> kéo tới cạnh đích gần đầu đó
        static double? StretchPick(Polyline pl, Point2d pk, List<Curve> segs)
        {
            int n = pl.NumberOfVertices;
            int W(int i) => ((i % n) + n) % n;
            Point2d V(int i) => pl.GetPoint2dAt(W(i));
            int nv = Enumerable.Range(0, n).OrderBy(i => V(i).GetDistanceTo(pk)).First();
            var cands = segs.Select(s => (s, d: s.GetClosestPointTo(P3(V(nv)), false).DistanceTo(P3(V(nv)))))
                            .OrderBy(x => x.d).Take(8).Select(x => x.s);
            // mọi cặp (cạnh đích, đầu) ; ưu tiên đầu có cạnh đầu gần chỗ click nhất, rồi cạnh đích gần hơn
            var opts = new List<(Curve T, Line2 L, End e, double d)>();
            foreach (var T in cands)
            {
                var L = LocalAt(new List<Point2d> { V(nv) }, T);
                if (L == null) continue;
                var facing = new HashSet<int>(FindEnds(pl, L, T).Select(e => W(e.Side)));
                foreach (var e in FindEnds(pl, L, T, true))
                {
                    var mid = V(e.Side) + (V(e.Side + 1) - V(e.Side)) * 0.5;
                    // click giữa thân (cách 2 đầu gần bằng nhau) -> ưu tiên đầu hướng về cạnh đích
                    opts.Add((T, L, e, mid.GetDistanceTo(pk) * (facing.Contains(W(e.Side)) ? 1.0 : 1.5)));
                }
            }
            foreach (var (T, L, end, _) in opts.OrderBy(o => o.d))
            {
                var np = new List<(int i, Point2d p)>();
                var sides = new List<(int k, Point2d p0, Point2d p1, Curve T)>();
                var r = Calc(pl, end, L, T, np, sides);
                if (r == null) continue;
                foreach (var (i, p) in np) pl.SetPointAt(W(i), p);
                foreach (var (k, p0, p1, TT) in sides) pl.SetBulgeAt(W(k), Bulge(p0, p1, TT));
                return r;
            }
            return null;
        }

        static Line2 LocalAt(List<Point2d> pts, Curve T)
        {
            double bd = double.MaxValue; Point3d bc = default;
            foreach (var v in pts)
            {
                Point3d cp;
                try { cp = T.GetClosestPointTo(P3(v), true); } catch { return null; }
                double d = cp.DistanceTo(P3(v));
                if (d < bd) { bd = d; bc = cp; }
            }
            Vector3d tg;
            try { tg = T.GetFirstDerivative(T.GetClosestPointTo(bc, false)); } catch { return null; }
            return new Line2(new Point2d(bc.X, bc.Y), new Vector2d(tg.X, tg.Y));
        }

        // dải đỉnh a..b -> đầu cần kéo: 2 cạnh kề ngoài dải phải thẳng ; cạnh đầu = cạnh dài nhất trong dải
        static End RunEnd(Polyline pl, int a, int b, Line2 L)
        {
            int n = pl.NumberOfVertices;
            bool closed = pl.Closed;
            int W(int i) => ((i % n) + n) % n;
            Point2d V(int i) => pl.GetPoint2dAt(W(i));
            bool Straight(int k) => Math.Abs(pl.GetBulgeAt(W(k))) < 1e-9;
            Vector2d Unit(Vector2d v) => v.Length > 1e-9 ? v / v.Length : new Vector2d();

            if (!closed && (a == 0 || b == n - 1))
            {
                // pline hở, chỉ chọn 1 đỉnh mút -> kéo dài / cắt ngắn đoạn đầu / cuối (như EXTEND)
                if (a != b || n < 2) return null;
                int k = a == 0 ? 0 : n - 2;
                if (!Straight(k)) return null;
                var u = Unit(a == 0 ? V(0) - V(1) : V(n - 1) - V(n - 2));
                return u.Length < 0.5 ? null : new End { Side = -1, A = a, B = a, U1 = u, U2 = u };
            }
            if (!Straight(a - 1) || !Straight(b)) return null;
            var u1 = Unit(V(a) - V(a - 1)); var u2 = Unit(V(b) - V(b + 1));
            if (u1.Length < 0.5 || u2.Length < 0.5) return null;
            int side = -1;
            double best = double.MaxValue;
            for (int k = a; k < b; k++)
            {
                var c = V(k + 1) - V(k);
                if (c.Length < 1e-6) continue;
                // cạnh đầu = cạnh dài nhất trong dải (cạnh vát ngắn đi kèm) ; dài gần bằng nhau thì lấy cạnh song song cạnh đích hơn
                double s = -c.Length + 0.3 * c.Length * Math.Abs(Cross(c / c.Length, L.U));
                if (s < best - 1e-9) { best = s; side = k; }
            }
            return new End { Side = side, A = a, B = b, U1 = u1, U2 = u2 };
        }

        // tính chỗ mới cho các đỉnh của 1 đầu (chưa sửa polyline)
        static double? Calc(Polyline pl, End end, Line2 L, Curve T, List<(int i, Point2d p)> np, List<(int k, Point2d p0, Point2d p1, Curve T)> sides)
        {
            int n = pl.NumberOfVertices;
            Point2d V(int i) => pl.GetPoint2dAt(((i % n) + n) % n);
            double lim = Math.Sin(10 * Math.PI / 180);
            var um = end.U1 + end.U2;
            um = um.Length > 1e-9 ? um / um.Length : end.U1;
            if (end.Side < 0)
            {
                if (Math.Abs(Cross(um, L.U)) < lim) return null;
                var t = Hit(V(end.A), um, T);
                if (t == null) return null;
                np.Add((end.A, V(end.A) + um * t.Value));
                return Math.Abs(t.Value);
            }
            Vector2d DirOf(int i) => i == end.A ? end.U1 : i == end.B ? end.U2 : um;
            if (Math.Abs(Cross(DirOf(end.Side), L.U)) < lim || Math.Abs(Cross(DirOf(end.Side + 1), L.U)) < lim) return null;
            double? t0 = Hit(V(end.Side), DirOf(end.Side), T), t1 = Hit(V(end.Side + 1), DirOf(end.Side + 1), T);
            if (t0 == null || t1 == null) return null;
            for (int i = end.A; i <= end.B; i++)
                np.Add((i, V(i) + DirOf(i) * (i <= end.Side ? t0.Value : t1.Value)));
            sides.Add((end.Side, V(end.Side) + DirOf(end.Side) * t0.Value, V(end.Side + 1) + DirOf(end.Side + 1) * t1.Value, T));
            return (Math.Abs(t0.Value) + Math.Abs(t1.Value)) / 2;
        }

        // độ cong (bulge) của đoạn p0 -> p1 nằm trên cạnh đích T: lấy điểm giữa trên T, dựng cung qua 3 điểm
        static double Bulge(Point2d p0, Point2d p1, Curve T)
        {
            var c = p1 - p0;
            double a = c.Length / 2;
            if (a < 1e-9) return 0;
            var m = p0 + c * 0.5;
            Point3d q;
            try { q = T.GetClosestPointTo(P3(m), true); } catch { return 0; }
            var pm = new Point2d(q.X, q.Y);
            double cr = Cross(c, pm - p0) / c.Length;     // >0: điểm giữa nằm bên trái dây cung
            double h = Math.Abs(cr);
            if (h < 1e-6 || h > a) return 0;              // gần như thẳng / bất thường -> để thẳng
            return -Math.Sign(cr) * h / a;
        }
    }
}
