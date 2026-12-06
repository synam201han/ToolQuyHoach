using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;

namespace ToolQuyHoach.Vff
{
    // Vát lại / bo lại: trước khi VFF xử lý vùng quét, tìm đường vát cũ (đoạn thẳng nối 2 cạnh) và cung bo cũ
    // (cung tiếp xúc 2 cạnh) trong vùng quét, xóa đi và kéo 2 cạnh về lại đỉnh góc ban đầu.
    // Vát / bo do VFF tạo được đánh dấu (XData): chỉ cần vùng quét CHẠM vào là nhận ra (không vát chồng lên vát cũ).
    // Vát không có dấu (vẽ tay / bản cũ): phải nằm trọn trong vùng quét như trước.
    internal static class VffRestore
    {
        const double Tol = 1e-4;
        const string App = "TQH_VFF";

        static Point2d P2(Point3d p) => new Point2d(p.X, p.Y);
        static double Cross(Vector2d a, Vector2d b) => a.X * b.Y - a.Y * b.X;

        // ---------------- dấu vát ----------------

        static void RegApp(Transaction tr, Database db)
        {
            var rat = (RegAppTable)tr.GetObject(db.RegAppTableId, OpenMode.ForRead);
            if (rat.Has(App)) return;
            rat.UpgradeOpen();
            var r = new RegAppTableRecord { Name = App };
            rat.Add(r);
            tr.AddNewlyCreatedDBObject(r, true);
        }

        // line / cung rời = cả đối tượng là đường vát / bo
        public static void MarkWhole(Transaction tr, Database db, Entity e)
        {
            RegApp(tr, db);
            e.XData = new ResultBuffer(new TypedValue((int)DxfCode.ExtendedDataRegAppName, App), new TypedValue((int)DxfCode.ExtendedDataAsciiString, "VAT"));
        }

        static bool IsWhole(Entity e)
        {
            var rb = e.GetXDataForApplication(App);
            return rb != null && rb.AsArray().Any(v => v.TypeCode == (int)DxfCode.ExtendedDataAsciiString && (string)v.Value == "VAT");
        }

        // polyline: đỉnh đầu các đoạn vát / bo
        public static List<Point2d> Marks(Entity e)
        {
            var res = new List<Point2d>();
            var rb = e.GetXDataForApplication(App);
            if (rb == null) return res;
            foreach (var v in rb.AsArray())
                if (v.TypeCode == (int)DxfCode.ExtendedDataWorldXCoordinate && v.Value is Point3d p) res.Add(new Point2d(p.X, p.Y));
            return res;
        }

        // ghi lại dấu, chỉ giữ điểm còn là đỉnh của polyline
        public static void SetMarks(Transaction tr, Database db, Polyline pl, IEnumerable<Point2d> pts)
        {
            int n = pl.NumberOfVertices;
            var vs = Enumerable.Range(0, n).Select(pl.GetPoint2dAt).ToList();
            var keep = new List<Point2d>();
            foreach (var p in pts)
                if (vs.Any(v => v.GetDistanceTo(p) <= Tol) && !keep.Any(k => k.GetDistanceTo(p) <= Tol)) keep.Add(p);
            if (keep.Count == 0)
            {
                if (pl.GetXDataForApplication(App) != null) pl.XData = new ResultBuffer(new TypedValue((int)DxfCode.ExtendedDataRegAppName, App));
                return;
            }
            RegApp(tr, db);
            var tv = new List<TypedValue> { new TypedValue((int)DxfCode.ExtendedDataRegAppName, App), new TypedValue((int)DxfCode.ExtendedDataAsciiString, "PL") };
            tv.AddRange(keep.Select(p => new TypedValue((int)DxfCode.ExtendedDataWorldXCoordinate, new Point3d(p.X, p.Y, 0))));
            pl.XData = new ResultBuffer(tv.ToArray());
        }

        // ---------------- chạy ----------------

        // Trả về các đỉnh góc đã khôi phục (WCS)
        public static List<Point2d> Run(Document doc, Point3d p1, Point3d p2) => Run(doc, p1, p2, out _);

        // mids = điểm giữa đoạn vát / bo cũ (nằm phía TRONG góc) tương ứng từng đỉnh góc
        public static List<Point2d> Run(Document doc, Point3d p1, Point3d p2, out List<Point2d> mids)
        {
            var ed = doc.Editor;
            var db = doc.Database;
            var tips = new List<Point2d>();
            var ms = mids = new List<Point2d>();
            var w2u = ed.CurrentUserCoordinateSystem.Inverse();
            double x0 = Math.Min(p1.X, p2.X), x1 = Math.Max(p1.X, p2.X), y0 = Math.Min(p1.Y, p2.Y), y1 = Math.Max(p1.Y, p2.Y);
            Point2d U(Point2d p) { var q = new Point3d(p.X, p.Y, 0).TransformBy(w2u); return new Point2d(q.X, q.Y); }
            bool In(Point2d p)
            {
                var q = U(p);
                return q.X >= x0 - Tol && q.X <= x1 + Tol && q.Y >= y0 - Tol && q.Y <= y1 + Tol;
            }
            // đoạn thẳng a-b (WCS) cắt vùng quét (Liang-Barsky trong UCS)
            bool SegHit(Point2d a, Point2d b)
            {
                Point2d ua = U(a), ub = U(b);
                double t0 = 0, t1 = 1, dx = ub.X - ua.X, dy = ub.Y - ua.Y;
                foreach (var (p, q) in new[] { (-dx, ua.X - (x0 - Tol)), (dx, (x1 + Tol) - ua.X), (-dy, ua.Y - (y0 - Tol)), (dy, (y1 + Tol) - ua.Y) })
                {
                    if (Math.Abs(p) < 1e-15) { if (q < 0) return false; continue; }
                    double r = q / p;
                    if (p < 0) { if (r > t1) return false; if (r > t0) t0 = r; }
                    else { if (r < t0) return false; if (r < t1) t1 = r; }
                }
                return true;
            }
            // đường cong chạm vùng quét: lấy mẫu 24 đoạn
            bool Touch(Func<double, Point2d> f)
            {
                var prev = f(0);
                for (int i = 1; i <= 24; i++) { var p = f(i / 24.0); if (SegHit(prev, p)) return true; prev = p; }
                return false;
            }
            double diag = Math.Sqrt((x1 - x0) * (x1 - x0) + (y1 - y0) * (y1 - y0));
            // vát cũ không dấu: nằm trọn trong vùng quét, hoặc vùng quét cắt qua giữa đoạn và đoạn không dài hơn vùng quét
            bool Cand(Point2d a, Point2d b, Point2d mid) =>
                In(a) && In(b) || In(mid) && a.GetDistanceTo(b) <= diag + Tol;
            var sel = ed.SelectCrossingWindow(p1, p2, new SelectionFilter(new[] { new TypedValue(0, "LINE,ARC,LWPOLYLINE") }));
            if (sel.Status != PromptStatus.OK) return tips;

            using (var tr = db.TransactionManager.StartTransaction())
            {
                bool Ok(Entity e) => !((LayerTableRecord)tr.GetObject(e.LayerId, OpenMode.ForRead)).IsLocked && Chain.IsFlat(e);
                var ents = new List<Entity>();
                foreach (var id in sel.Value.GetObjectIds())
                {
                    var e = (Entity)tr.GetObject(id, OpenMode.ForRead);
                    if (Ok(e)) ents.Add(e);
                }
                // cạnh kề của vát có dấu có thể nằm ngoài vùng quét -> tìm trong toàn bộ không gian hiện hành (lấy 1 lần khi cần)
                List<Entity> all = null;
                List<Entity> All()
                {
                    if (all != null) return all;
                    all = new List<Entity>(ents);
                    var space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForRead);
                    var cl = new[] { typeof(Line), typeof(Arc), typeof(Polyline) }.Select(Autodesk.AutoCAD.Runtime.RXObject.GetClass).ToList();
                    var have = new HashSet<ObjectId>(ents.Select(x => x.ObjectId));
                    foreach (ObjectId id in space)
                    {
                        if (have.Contains(id) || !cl.Contains(id.ObjectClass)) continue;
                        var e = (Entity)tr.GetObject(id, OpenMode.ForRead);
                        if (!e.IsErased && Ok(e)) all.Add(e);
                    }
                    return all;
                }

                // 1. đoạn vát / cung bo ngay trong polyline
                foreach (var pl in ents.OfType<Polyline>())
                {
                    var mk = Marks(pl);
                    bool changed = false;
                    for (int pass = 0; pass < 8; pass++)
                        if (InPoly(pl, In, Cand, Touch, mk, tips, ms)) changed = true; else break;
                    if (changed && mk.Count > 0) SetMarks(tr, db, pl, mk);
                }

                // 2. line / cung rời nối 2 cạnh
                foreach (var e in ents.ToList())
                {
                    if (e.IsErased || !(e is Line || e is Arc)) continue;
                    var c = (Curve)e;
                    Point2d a = P2(c.StartPoint), b = P2(c.EndPoint);
                    Point2d mid;
                    try { mid = P2(c.GetPointAtDist(c.GetDistanceAtParameter(c.EndParam) / 2)); } catch { continue; }
                    bool mkd = IsWhole(e);       // có dấu: được chọn qua khung = đã chạm vùng quét
                    if (!mkd && !Cand(a, b, mid) || a.GetDistanceTo(b) < Tol) continue;
                    var pool = mkd ? All() : ents;
                    var na = Neighbor(pool, e, a, In, mkd); var nb = Neighbor(pool, e, b, In, mkd);
                    if (na == null || nb == null || na.Value.e == nb.Value.e && na.Value.atStart == nb.Value.atStart) continue;
                    Vector2d ua = na.Value.u, ub = nb.Value.u;     // hướng cạnh đi VỀ đầu chạm (ra phía góc)
                    if (e is Arc)
                    {
                        // cung bo: tiếp xúc 2 cạnh
                        if (!Tangent(c, c.StartParam, ua) || !Tangent(c, c.EndParam, ub)) continue;
                    }
                    else
                    {
                        var ch = (b - a).GetNormal();
                        if (Math.Abs(Cross(ch, ua)) < 0.035 || Math.Abs(Cross(ch, ub)) < 0.035) continue;   // thẳng hàng, không phải vát
                    }
                    var P = Tip(a, ua, b, ub, a.GetDistanceTo(b), na.Value.c, nb.Value.c);
                    if (P == null) continue;
                    if (!SetEnd(tr, db, na.Value.e, na.Value.atStart, P.Value, na.Value.c) || !SetEnd(tr, db, nb.Value.e, nb.Value.atStart, P.Value, nb.Value.c)) continue;
                    e.UpgradeOpen();
                    e.Erase();
                    tips.Add(P.Value);
                    ms.Add(mid);
                }
                tr.Commit();
            }
            return tips;
        }

        // đường tròn của cung (cạnh kề cong) ; null = cạnh thẳng
        internal struct Circ { public Point2d C; public double R; public double Sg; }

        // đường tròn của đoạn a -> b có bulge bu
        static Circ? CircOf(Point2d a, Point2d b, double bu)
        {
            if (Math.Abs(bu) < 1e-9) return null;
            var ch = b - a; double L = ch.Length;
            if (L < 1e-12) return null;
            var u = ch / L; var right = new Vector2d(u.Y, -u.X);
            double s = bu * L / 2, r = L * (1 + bu * bu) / (4 * Math.Abs(bu));
            return new Circ { C = a + ch * 0.5 + right * (s - r * Math.Sign(bu)), R = r, Sg = Math.Sign(bu) };
        }

        // bulge của cung trên đường tròn c từ p tới q, cùng chiều quay c.Sg
        static double Bul(Circ c, Point2d p, Point2d q)
        {
            double a0 = Math.Atan2(p.Y - c.C.Y, p.X - c.C.X), a1 = Math.Atan2(q.Y - c.C.Y, q.X - c.C.X);
            double sw = c.Sg > 0 ? a1 - a0 : a0 - a1;
            while (sw < 0) sw += 2 * Math.PI;
            while (sw >= 2 * Math.PI) sw -= 2 * Math.PI;
            return c.Sg * Math.Tan(sw / 4);
        }

        // tiếp tuyến cuối đoạn p -> q (bulge bu) theo chiều đi
        static Vector2d EndTan(Point2d p, Point2d q, double bu) => (q - p).GetNormal().RotateBy(2 * Math.Atan(bu));
        // tiếp tuyến đầu đoạn p -> q theo chiều đi
        static Vector2d StartTan(Point2d p, Point2d q, double bu) => (q - p).GetNormal().RotateBy(-2 * Math.Atan(bu));

        static List<Point2d> LineCircle(Point2d p, Vector2d d, Circ c)
        {
            var res = new List<Point2d>();
            d = d.GetNormal();
            var f = p - c.C; double bq = f.DotProduct(d), cq = f.DotProduct(f) - c.R * c.R, disc = bq * bq - cq;
            if (disc < -1e-12) return res;
            double sq = Math.Sqrt(Math.Max(0, disc));
            res.Add(p + d * (-bq - sq)); res.Add(p + d * (-bq + sq));
            return res;
        }

        // đỉnh góc = giao 2 cạnh kéo dài (cạnh thẳng kéo thẳng, cạnh cong kéo theo đường tròn của nó),
        // phải nằm phía trước 2 đầu chạm và không quá xa
        static Point2d? Tip(Point2d a, Vector2d ua, Point2d b, Vector2d ub, double chord, Circ? ca = null, Circ? cb = null)
        {
            if (ca == null && cb == null)
            {
                double den = Cross(ua, ub);
                if (Math.Abs(den) < 1e-9) return null;
                double s = Cross(b - a, ub) / den;
                var P = a + ua * s;
                double t = (P - b).DotProduct(ub);
                if (s < -Tol || t < -Tol) return null;
                if (P.GetDistanceTo(a) > 10 * chord + 1 || P.GetDistanceTo(b) > 10 * chord + 1) return null;
                return P;
            }
            var cands = new List<Point2d>();
            if (ca != null && cb != null)
            {
                Circ c1 = ca.Value, c2 = cb.Value;
                double dd = c1.C.GetDistanceTo(c2.C);
                if (dd < 1e-12 || dd > c1.R + c2.R + 1e-9 || dd < Math.Abs(c1.R - c2.R) - 1e-9) return null;
                double x = (dd * dd + c1.R * c1.R - c2.R * c2.R) / (2 * dd), y = Math.Sqrt(Math.Max(0, c1.R * c1.R - x * x));
                var u = (c2.C - c1.C) / dd; var nr = new Vector2d(-u.Y, u.X);
                cands.Add(c1.C + u * x + nr * y); cands.Add(c1.C + u * x - nr * y);
            }
            else if (ca != null) cands.AddRange(LineCircle(b, ub, ca.Value));
            else cands.AddRange(LineCircle(a, ua, cb.Value));
            var mid = new Point2d((a.X + b.X) / 2, (a.Y + b.Y) / 2);
            Point2d? best = null; double bd = double.MaxValue;
            foreach (var P in cands)
            {
                // phía trước 2 đầu chạm (theo tiếp tuyến), không quá xa
                if ((P - a).DotProduct(ua) < -Tol || (P - b).DotProduct(ub) < -Tol) continue;
                if (P.GetDistanceTo(a) > 10 * chord + 1 || P.GetDistanceTo(b) > 10 * chord + 1) continue;
                double d = P.GetDistanceTo(mid);
                if (d < bd) { bd = d; best = P; }
            }
            return best;
        }

        static bool Tangent(Curve c, double par, Vector2d u)
        {
            Vector3d t;
            try { t = c.GetFirstDerivative(par); } catch { return false; }
            var v = new Vector2d(t.X, t.Y);
            if (v.Length < 1e-12) return false;
            return Math.Abs(Cross(v.GetNormal(), u)) < Math.Sin(3 * Math.PI / 180);
        }

        // cạnh nối vào điểm p: line hoặc đầu / cuối polyline (đoạn đầu thẳng).
        // Vát không dấu: đầu kia của cạnh phải NGOÀI vùng quét. u = hướng cạnh đi tới p
        // cạnh kề có thể CONG (ARC, đoạn cong đầu / cuối polyline): c = đường tròn để kéo dài đúng hình
        static (Entity e, bool atStart, Vector2d u, Circ? c)? Neighbor(List<Entity> ents, Entity self, Point2d p, Func<Point2d, bool> inWin, bool marked)
        {
            bool Far(Point2d q) => marked || !inWin(q);
            foreach (var e in ents)
            {
                if (e == self || e.IsErased || IsWhole(e)) continue;
                if (e is Line ln)
                {
                    Point2d s = P2(ln.StartPoint), t = P2(ln.EndPoint);
                    if (s.GetDistanceTo(t) < Tol) continue;
                    if (s.GetDistanceTo(p) <= Tol && Far(t)) return (e, true, (s - t).GetNormal(), null);
                    if (t.GetDistanceTo(p) <= Tol && Far(s)) return (e, false, (t - s).GetNormal(), null);
                }
                else if (e is Arc ac)
                {
                    Point2d s = P2(ac.StartPoint), t = P2(ac.EndPoint);
                    if (s.GetDistanceTo(t) < Tol) continue;
                    var c = new Circ { C = P2(ac.Center), R = ac.Radius, Sg = ac.Normal.Z >= 0 ? 1 : -1 };
                    Vector2d D(double par) { var v = ac.GetFirstDerivative(par); return new Vector2d(v.X, v.Y).GetNormal(); }
                    if (s.GetDistanceTo(p) <= Tol && Far(t)) return (e, true, -D(ac.StartParam), c);
                    if (t.GetDistanceTo(p) <= Tol && Far(s)) return (e, false, D(ac.EndParam), c);
                }
                else if (e is Polyline pl && !pl.Closed && pl.NumberOfVertices >= 2)
                {
                    int n = pl.NumberOfVertices;
                    Point2d v0 = pl.GetPoint2dAt(0), v1 = pl.GetPoint2dAt(1), w0 = pl.GetPoint2dAt(n - 1), w1 = pl.GetPoint2dAt(n - 2);
                    double b0 = pl.GetBulgeAt(0), b1 = pl.GetBulgeAt(n - 2);
                    if (v0.GetDistanceTo(p) <= Tol && Far(v1))
                        return (e, true, -StartTan(v0, v1, b0), CircOf(v0, v1, b0));
                    if (w0.GetDistanceTo(p) <= Tol && Far(w1))
                        return (e, false, EndTan(w1, w0, b1), CircOf(w1, w0, b1));
                }
            }
            return null;
        }

        static bool SetEnd(Transaction tr, Database db, Entity e, bool atStart, Point2d P, Circ? c = null)
        {
            e.UpgradeOpen();
            if (e is Line ln)
            {
                if (atStart) ln.StartPoint = new Point3d(P.X, P.Y, ln.StartPoint.Z);
                else ln.EndPoint = new Point3d(P.X, P.Y, ln.EndPoint.Z);
                return true;
            }
            if (e is Arc ac)
            {
                // kéo cung tới đỉnh góc dọc đường tròn của nó
                double ang = Math.Atan2(P.Y - ac.Center.Y, P.X - ac.Center.X);
                if (ac.Normal.Z < 0) ang = Math.PI - ang;
                if (atStart) ac.StartAngle = ang; else ac.EndAngle = ang;
                return true;
            }
            if (e is Polyline pl)
            {
                var mk = Marks(pl);
                int n = pl.NumberOfVertices;
                if (atStart)
                {
                    pl.SetPointAt(0, P);
                    if (c != null) pl.SetBulgeAt(0, Bul(c.Value, P, pl.GetPoint2dAt(1)));
                }
                else
                {
                    pl.SetPointAt(n - 1, P);
                    if (c != null) pl.SetBulgeAt(n - 2, Bul(c.Value, pl.GetPoint2dAt(n - 2), P));
                }
                if (mk.Count > 0) SetMarks(tr, db, pl, mk);
                return true;
            }
            return false;
        }

        // Đoạn polyline QUÁ NGẮN ở góc (ngắn hơn khoảng vát / bo cần): xóa đoạn đó, kéo 2 đoạn 2 bên (thẳng hoặc cong)
        // giao nhau -> góc mới vát / bo bằng đoạn phía sau. Chỉ xét đỉnh nằm trong vùng quét. Trả về số đoạn đã xóa
        public static int CollapseShort(Transaction tr, Database db, Editor ed, IEnumerable<ObjectId> ids, Point3d p1, Point3d p2, double need)
        {
            var w2u = ed.CurrentUserCoordinateSystem.Inverse();
            double x0 = Math.Min(p1.X, p2.X), x1 = Math.Max(p1.X, p2.X), y0 = Math.Min(p1.Y, p2.Y), y1 = Math.Max(p1.Y, p2.Y);
            bool In(Point2d p)
            {
                var q = new Point3d(p.X, p.Y, 0).TransformBy(w2u);
                return q.X >= x0 - Tol && q.X <= x1 + Tol && q.Y >= y0 - Tol && q.Y <= y1 + Tol;
            }
            int cnt = 0;
            foreach (var id in ids)
            {
                if (!(tr.GetObject(id, OpenMode.ForRead) is Polyline pl) || !Chain.IsFlat(pl)) continue;
                if (((LayerTableRecord)tr.GetObject(pl.LayerId, OpenMode.ForRead)).IsLocked) continue;
                var mk = Marks(pl);
                bool any = false;
                for (int pass = 0; pass < 6; pass++)
                {
                    bool did = false;
                    int n = pl.NumberOfVertices, nseg = pl.Closed ? n : n - 1;
                    if (nseg < 3) break;
                    for (int i = 0; i < n && !did; i++)
                    {
                        if (!In(pl.GetPoint2dAt(i))) continue;
                        // 2 đoạn kề đỉnh góc i: đoạn sau (i) và đoạn trước (i - 1)
                        foreach (int k in new[] { i, i - 1 })
                        {
                            if (!pl.Closed && (k < 0 || k >= nseg)) continue;
                            int kk = ((k % n) + n) % n;
                            double len;
                            try { len = pl.GetDistanceAtParameter(kk + 1 == n && pl.Closed ? pl.EndParam : kk + 1) - pl.GetDistanceAtParameter(kk); } catch { continue; }
                            if (len >= need - 1e-9) continue;
                            if (Collapse(pl, kk, need, mk)) { did = any = true; cnt++; break; }
                        }
                    }
                    if (!did) break;
                }
                if (any && mk.Count > 0) SetMarks(tr, db, pl, mk);
            }
            return cnt;
        }

        // xóa đoạn k của polyline, thay 2 đỉnh của nó bằng giao điểm 2 đoạn kề kéo dài
        static bool Collapse(Polyline pl, int k, double need, List<Point2d> marks)
        {
            int n = pl.NumberOfVertices;
            bool closed = pl.Closed;
            int nseg = closed ? n : n - 1;
            if (nseg < 3) return false;
            int W(int i) => ((i % n) + n) % n;
            if (!closed && (k - 1 < 0 || k + 1 >= nseg)) return false;        // đoạn đầu / cuối polyline hở: không có đoạn kề
            Point2d V(int i) => pl.GetPoint2dAt(W(i));
            double bp = pl.GetBulgeAt(W(k - 1)), bn = pl.GetBulgeAt(W(k + 1));
            if (Math.Abs(bp) > 1 + 1e-9 || Math.Abs(bn) > 1 + 1e-9) return false;
            Point2d a = V(k), b = V(k + 1), pk = V(k - 1), pn = V(k + 2);
            double chord = a.GetDistanceTo(b);
            Vector2d ua = EndTan(pk, a, bp), ub = -StartTan(b, pn, bn);
            Circ? ca = CircOf(pk, a, bp), cb = CircOf(b, pn, bn);
            var P = Tip(a, ua, b, ub, Math.Max(chord, need), ca, cb);
            if (P == null) return false;
            if (!pl.IsWriteEnabled) pl.UpgradeOpen();
            int ia = W(k), ib = W(k + 1), ip = W(k - 1);
            pl.SetPointAt(ia, P.Value);
            if (ca != null) pl.SetBulgeAt(ip, Bul(ca.Value, pk, P.Value));
            pl.SetBulgeAt(ia, cb != null ? Bul(cb.Value, P.Value, pn) : 0);
            pl.RemoveVertexAt(ib);
            marks.RemoveAll(m => m.GetDistanceTo(a) <= Tol || m.GetDistanceTo(b) <= Tol);
            return true;
        }

        // 1 đoạn vát / cung bo trong polyline: 2 đoạn kề thẳng.
        // Có dấu: chỉ cần chạm vùng quét. Không dấu: nằm trọn trong vùng quét, đầu xa của 2 đoạn kề ngoài vùng quét
        static bool InPoly(Polyline pl, Func<Point2d, bool> inWin, Func<Point2d, Point2d, Point2d, bool> cand,
                           Func<Func<double, Point2d>, bool> touch, List<Point2d> marks, List<Point2d> tips, List<Point2d> mids)
        {
            int n = pl.NumberOfVertices;
            bool closed = pl.Closed;
            int nseg = closed ? n : n - 1;
            if (nseg < 3) return false;
            int W(int i) => ((i % n) + n) % n;
            Point2d V(int i) => pl.GetPoint2dAt(W(i));
            bool Has(int k) => closed || (k >= 0 && k < nseg);
            double Bu(int k) => pl.GetBulgeAt(W(k));
            for (int k = 0; k < nseg; k++)
            {
                if (!Has(k - 1) || !Has(k + 1)) continue;
                // 2 đoạn kề: thẳng hoặc CONG (mép đường cong), cong không quá nửa đường tròn
                if (Math.Abs(Bu(k - 1)) > 1 + 1e-9 || Math.Abs(Bu(k + 1)) > 1 + 1e-9) continue;
                Point2d a = V(k), b = V(k + 1);
                Point2d mid;
                try { var m3 = pl.GetPointAtParameter(W(k) + 0.5); mid = new Point2d(m3.X, m3.Y); } catch { continue; }
                bool mkd = marks.Any(m => m.GetDistanceTo(a) <= Tol);
                if (mkd)
                {
                    int kk = W(k);
                    if (!touch(t => { var q = pl.GetPointAtParameter(kk + t); return new Point2d(q.X, q.Y); })) continue;
                }
                else if (!cand(a, b, mid) || inWin(V(k - 1)) || inWin(V(k + 2))) continue;
                double chord = a.GetDistanceTo(b);
                if (chord < Tol) continue;
                double bp = Bu(k - 1), bn = Bu(k + 1);
                // hướng cạnh kề đi VỀ a / b (cạnh cong: tiếp tuyến tại đầu chạm)
                Vector2d ua = EndTan(V(k - 1), a, bp), ub = -StartTan(b, V(k + 2), bn);
                Circ? ca = CircOf(V(k - 1), a, bp), cb = CircOf(b, V(k + 2), bn);
                // cạnh kề cong phải dài hẳn so với đoạn vát (không phải chuỗi cung chia nhỏ của 1 đường cong)
                if (ca != null && V(k - 1).GetDistanceTo(a) < 2 * chord || cb != null && V(k + 2).GetDistanceTo(b) < 2 * chord) continue;
                double bu = Bu(k);
                if (Math.Abs(bu) > 1e-9)
                {
                    // cung: tiếp tuyến tại 2 đầu (theo bulge) phải trùng hướng 2 đoạn kề
                    double th = 4 * Math.Atan(bu);
                    var ch = (b - a).GetNormal();
                    var ta = ch.RotateBy(-th / 2);           // tiếp tuyến tại a theo chiều a -> b
                    var tb = ch.RotateBy(th / 2);            // tiếp tuyến tại b theo chiều a -> b
                    if (Math.Abs(Cross(ta, ua)) > 0.05 || ta.DotProduct(ua) < 0) continue;
                    if (Math.Abs(Cross(tb, -ub)) > 0.05 || tb.DotProduct(-ub) < 0) continue;
                }
                else
                {
                    var ch = (b - a).GetNormal();
                    if (Math.Abs(Cross(ch, ua)) < 0.035 || Math.Abs(Cross(ch, ub)) < 0.035) continue;
                }
                var P = Tip(a, ua, b, ub, chord, ca, cb);
                if (P == null) continue;
                pl.UpgradeOpen();
                // thay 2 đỉnh a, b bằng đỉnh góc P ; cạnh kề cong: tính lại bulge để cung kéo dài tới P trên đúng đường tròn cũ
                int ia = W(k), ib = W(k + 1), ip = W(k - 1);
                var pk = V(k - 1); var pn = V(k + 2);
                pl.SetPointAt(ia, P.Value);
                if (ca != null) pl.SetBulgeAt(ip, Bul(ca.Value, pk, P.Value));
                pl.SetBulgeAt(ia, cb != null ? Bul(cb.Value, P.Value, pn) : 0);
                pl.RemoveVertexAt(ib);
                marks.RemoveAll(m => m.GetDistanceTo(a) <= Tol);
                tips.Add(P.Value);
                mids.Add(mid);
                return true;
            }
            return false;
        }
    }
}
