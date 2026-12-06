using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using ToolQuyHoach.Common;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Application;

[assembly: CommandClass(typeof(ToolQuyHoach.Commands.ClCommand))]

namespace ToolQuyHoach.Commands
{
    // Chuyển NGUYÊN SI từ "lisp cad\ca1 CL chia lo.lsp" (CA1 v21): lệnh CL (chia lô) và CLZ (chỉ vẽ zigzag song lập).
    // Mỗi hàm C# ứng với 1 hàm ca1-xxx của LISP, giữ nguyên thuật toán / sai số / thứ tự xử lý.
    public class ClCommand
    {
        // ---- biến toàn cục *ca1_xxx* của LISP (nhớ trong phiên AutoCAD) ----
        internal static string sWidth = "5", sDir = "perp", sTol = "10", sDim = "1", sPick = "1", sClr = "1",
                               sSl = "0", sBk = "none", sL = "60", sBn = "8", sG = "4", sB1 = "";
        // layer nét chia GIỮA 2 LÔ NGẮT (ranh giới 2 dãy); "" = layer hiện hành
        internal static string sLnLay = "";
        // lô góc có VÁT GÓC: đo mặt tiền từ góc giao 2 cạnh kéo dài (góc chưa vát) - bổ sung ngoài LISP
        internal static string sVat = "1";
        string lnLay;

        sealed class Item   // (wd kind flex block)
        {
            public double W; public string Kind; public bool Flex; public int Blk;
            public Item(double w, string k, bool f, int b) { W = w; Kind = k; Flex = f; Blk = b; }
        }
        sealed class Rec    // (nd pt d p item goc-vach top-hau?)
        {
            public double Nd; public Point3d Pt; public double D; public Point3d P; public Item It; public double? Th; public bool Top;
        }

        // ---- biến của lệnh ----
        Database db; Editor ed; Transaction tr; BlockTableRecord spc; ObjectId layoutBtr;
        Curve obj;
        double w, lmax, bn, gcx, diag, off, orient, clen;
        double? b1;
        bool closedP, dimon, clearon;
        double[] fixV;
        int nclr, count, lots, ncx;

        void Msg(string s) => ed.WriteMessage(s);

        // ================= tiện ích thay cho vlax-curve-xxx =================
        Vector3d? Deriv(double par) { try { return obj.GetFirstDerivative(par); } catch { return null; } }
        double DistAtParam(double par) => obj.GetDistanceAtParameter(par);
        double ParamAtDist(double d) => obj.GetParameterAtDistance(d);
        Point3d Closest(Point3d p) => obj.GetClosestPointTo(p, false);
        double? DistAtPoint(Point3d p) { try { return obj.GetDistAtPoint(p); } catch { return null; } }
        double? ParamAtPoint(Point3d p) { try { return obj.GetParameterAtPoint(p); } catch { return null; } }
        static double D2(Point3d a, Point3d b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

        // atof của LISP: đọc phần số ở đầu chuỗi, không đọc được = 0
        static double Atof(string s)
        {
            var m = Regex.Match(s ?? "", @"^\s*[-+]?(\d+\.?\d*|\.\d+)([eE][-+]?\d+)?");
            return m.Success && double.TryParse(m.Value.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : 0.0;
        }

        // rtos v 2 prec (theo DIMZIN như AutoCAD)
        static string Rtos(double v, int prec)
        {
            string s = v.ToString("F" + prec, CultureInfo.InvariantCulture);
            int dz = 0;
            try { dz = Convert.ToInt32(AcApp.GetSystemVariable("DIMZIN")); } catch { }
            if ((dz & 8) != 0 && s.Contains(".")) s = s.TrimEnd('0').TrimEnd('.');
            if ((dz & 4) != 0) { if (s.StartsWith("0.")) s = s.Substring(1); else if (s.StartsWith("-0.")) s = "-" + s.Substring(2); }
            if (s == "" || s == "-") s = "0";
            return s;
        }

        // các LINE / đối tượng thuộc layout hiện hành (ssget "_X" ... (410 . CTAB))
        IEnumerable<Entity> LayoutEnts()
        {
            var btr = (BlockTableRecord)tr.GetObject(layoutBtr, OpenMode.ForRead);
            foreach (ObjectId id in btr)
                if (tr.GetObject(id, OpenMode.ForRead) is Entity e) yield return e;
        }

        static bool Erase(Entity e)
        {
            try { if (!e.IsWriteEnabled) e.UpgradeOpen(); e.Erase(); return true; } catch { return false; }
        }

        void AddEnt(Entity e)
        {
            e.SetDatabaseDefaults(db);
            spc.AppendEntity(e);
            tr.AddNewlyCreatedDBObject(e, true);
        }

        void MakeLine(Point3d a, Point3d b, string layer = null)
        {
            var ln = new Line(a, b);
            AddEnt(ln);
            if (layer != null) ln.Layer = layer;
        }

        // ================= các hàm ca1-xxx =================

        // ca1-wd
        double Wd(double d)
        {
            if (closedP)
            {
                d = d % clen;
                if (d < 0.0) d += clen;
                return d >= clen ? 0.0 : d;
            }
            return Math.Max(0.0, Math.Min(clen, d));
        }

        // ca1-inr
        double? Inr(double? x, double a, double b)
        {
            if (x == null) return null;
            double v = x.Value;
            if (v >= a && v <= b) return v;
            if (closedP && v + clen >= a && v + clen <= b) return v + clen;
            if (closedP && v - clen >= a && v - clen <= b) return v - clen;
            return null;
        }

        // ca1-pt
        Point3d Pt(double d)
        {
            try { return obj.GetPointAtDist(Wd(d)); } catch { return obj.EndPoint; }
        }

        // ca1-smooth-vertex-p
        bool Smooth(double param)
        {
            double sp = obj.StartParam, ep = obj.EndParam;
            var d1 = Deriv(closedP && param <= sp + 1e-9 ? ep - 1e-5 : param - 1e-5);
            var d2 = Deriv(closedP && param >= ep - 1e-9 ? sp + 1e-5 : param + 1e-5);
            if (d1 == null || d2 == null) return false;
            double l1 = Math.Sqrt(d1.Value.X * d1.Value.X + d1.Value.Y * d1.Value.Y), l2 = Math.Sqrt(d2.Value.X * d2.Value.X + d2.Value.Y * d2.Value.Y);
            if (!(l1 > 1e-6 && l2 > 1e-6)) return false;
            return (d1.Value.X * d2.Value.X + d1.Value.Y * d2.Value.Y) / (l1 * l2) > 0.82;
        }

        // ca1-tan: tiếp tuyến tại par; đúng góc gấp -> trung bình 2 phía (phân giác)
        double[] Tan(double par)
        {
            double sp = obj.StartParam, ep = obj.EndParam;
            var a = Deriv(closedP && par - sp < 1e-6 ? ep - 1e-6 : Math.Max(sp, par - 1e-6));
            var b = Deriv(closedP && par > ep - 1e-6 ? sp + 1e-6 : Math.Min(ep, par + 1e-6));
            double la = a != null ? Math.Sqrt(a.Value.X * a.Value.X + a.Value.Y * a.Value.Y) : 0.0;
            double lb = b != null ? Math.Sqrt(b.Value.X * b.Value.X + b.Value.Y * b.Value.Y) : 0.0;
            if (la > 1e-9 && lb > 1e-9)
            {
                double vx = a.Value.X / la + b.Value.X / lb, vy = a.Value.Y / la + b.Value.Y / lb;
                return vx * vx + vy * vy < 1e-12 ? new[] { a.Value.X, a.Value.Y } : new[] { vx, vy };
            }
            if (la > 1e-9) return new[] { a.Value.X, a.Value.Y };
            if (lb > 1e-9) return new[] { b.Value.X, b.Value.Y };
            var c = Deriv(par);
            return c != null ? new[] { c.Value.X, c.Value.Y } : new[] { 0.0, 0.0 };
        }

        // ca1-proj
        static Point3d Proj(Point3d p, Point3d bs, double nx, double ny)
        {
            double tt = (p.X - bs.X) * nx + (p.Y - bs.Y) * ny;
            return new Point3d(bs.X + nx * tt, bs.Y + ny * tt, bs.Z);
        }

        // ca1-orient: 1 = CCW, -1 = CW
        double Orient()
        {
            double len = DistAtParam(obj.EndParam), a = 0.0;
            int n = 400;
            var p = Pt(0.0);
            for (int i = 1; i <= n; i++)
            {
                var q = Pt(len * ((double)i / n));
                a += p.X * q.Y - q.X * p.Y;
                p = q;
            }
            var q0 = Pt(0.0);
            a += p.X * q0.Y - q0.X * p.Y;
            return a >= 0.0 ? 1.0 : -1.0;
        }

        // ca1-out-vec
        double[] OutVec(double dA, double dB, Point3d pa, Point3d pb)
        {
            double vx, vy;
            if (dB > dA) { vx = pb.X - pa.X; vy = pb.Y - pa.Y; }
            else { vx = pa.X - pb.X; vy = pa.Y - pb.Y; }
            double vl = Math.Sqrt(vx * vx + vy * vy);
            if (vl < 1e-9) return new[] { 0.0, 1.0 };
            return new[] { orient * (vy / vl), orient * (-vx / vl) };
        }

        // ca1-add-label: kích thước kiểm tra giữa 2 điểm giao (layer CA1_KT)
        void AddLabel(double dA, double dB, Point3d pa, Point3d pb)
        {
            var u = OutVec(dA, dB, pa, pb);
            var mid = new Point3d(0.5 * (pa.X + pb.X), 0.5 * (pa.Y + pb.Y), 0.5 * (pa.Z + pb.Z));
            var pc = Pt(0.5 * (dA + dB));
            double sag = (pc.X - mid.X) * u[0] + (pc.Y - mid.Y) * u[1];
            double dd = off + Math.Max(0.0, sag);
            var loc = new Point3d(mid.X + dd * u[0], mid.Y + dd * u[1], pa.Z);
            var o = new AlignedDimension(pa, pb, loc, "", db.Dimstyle);
            AddEnt(o);
            o.Layer = "CA1_KT";
        }

        // ca1-add-cx: chữ "CAY XANH" giữa khoảng ngắt
        void AddCx(double dA, double dB, Point3d pa, Point3d pb)
        {
            var u = OutVec(dA, dB, pa, pb);
            var pc = Pt(0.5 * (dA + dB));
            var loc = new Point3d(pc.X - 2.0 * off * u[0], pc.Y - 2.0 * off * u[1], pc.Z);
            double ang = Math.Atan2(pb.Y - pa.Y, pb.X - pa.X);
            if (ang < 0) ang += 2 * Math.PI;
            if (ang > 0.5 * Math.PI && ang <= 1.5 * Math.PI) ang += Math.PI;
            var o = new DBText();
            o.SetDatabaseDefaults(db);
            o.TextString = "CAY XANH " + Rtos(pa.DistanceTo(pb), 2);
            o.Position = loc;
            o.Height = off * 0.4;
            o.HorizontalMode = TextHorizontalMode.TextCenter;
            o.VerticalMode = TextVerticalMode.TextVerticalMid;
            o.AlignmentPoint = loc;
            o.Rotation = ang;
            spc.AppendEntity(o);
            tr.AddNewlyCreatedDBObject(o, true);
            o.AdjustAlignment(db);
            o.Layer = "CA1_KT";
        }

        // ca1-vmod / ca1-vdist / ca1-edge-range / ca1-edge-at
        static int Vmod(int k, int ns) { int m = k % ns; return m < 0 ? m + ns : m; }

        double Vdist(int k, int ns, double ep)
        {
            if (closedP)
            {
                int m = Vmod(k, ns);
                return DistAtParam(m) + clen * ((k - m) / ns);
            }
            return DistAtParam(k >= ns ? ep : Math.Max(0, k));
        }

        double[] EdgeRange(double par)
        {
            double ep = obj.EndParam;
            int ns = Math.Max(1, (int)(ep + 0.0001));
            int sg = (int)par, n = 0;
            if (sg >= ns) sg = ns - 1;
            int s0 = sg, s1 = sg + 1;
            while (n < ns && (closedP || s0 > 0) && Smooth(Vmod(s0, ns))) { s0--; n++; }
            while (n < ns && (closedP || s1 < ns) && Smooth(Vmod(s1, ns))) { s1++; n++; }
            var r = new[] { Vdist(s0, ns, ep), Vdist(s1, ns, ep) };
            if (closedP && r[1] - r[0] > clen) r[1] = r[0] + clen;
            return r;
        }

        double[] EdgeAt(double d) => EdgeRange(ParamAtDist(Wd(d)));

        // ca1-on-curve-d
        double? OnCurveD(Point3d? p)
        {
            if (p == null) return null;
            var c = Closest(p.Value);
            return D2(c, p.Value) < 1e-3 ? DistAtPoint(c) : null;
        }

        // ca1-clear-old: xóa vạch chia cũ + kích thước / chữ / zigzag cũ trên đoạn mặt tiền d1..d2
        int ClearOld(double d1, double d2)
        {
            double lo = Math.Min(d1, d2), hi = Math.Max(d1, d2), tol = 1e-3;
            int n = 0;
            if (hi - lo > 2.0 * tol)
            {
                var ents = LayoutEnts().ToList();
                foreach (var e in ents.OfType<Line>())
                {
                    if (e.IsErased || e.ObjectId == obj.ObjectId) continue;
                    var p = e.StartPoint; var q = e.EndPoint;
                    double? dp, dq;
                    if ((dp = OnCurveD(p)) != null && (dq = OnCurveD(q)) != null
                        && OnCurveD(new Point3d(0.5 * (p.X + q.X), 0.5 * (p.Y + q.Y), 0.5 * (p.Z + q.Z))) == null
                        && (Inr(dp, lo + tol, hi - tol) != null || Inr(dq, lo + tol, hi - tol) != null))
                    { if (Erase(e)) n++; }
                }
                foreach (var e in ents)
                {
                    if (e.IsErased || !e.Layer.Equals("CA1_KT", StringComparison.OrdinalIgnoreCase)) continue;
                    if (e is AlignedDimension || e is RotatedDimension)
                    {
                        Point3d p13 = e is AlignedDimension ad ? ad.XLine1Point : ((RotatedDimension)e).XLine1Point;
                        Point3d p14 = e is AlignedDimension ad2 ? ad2.XLine2Point : ((RotatedDimension)e).XLine2Point;
                        double? dp = Inr(OnCurveD(p13), lo - tol, hi + tol);
                        double? dq = Inr(OnCurveD(p14), lo - tol, hi + tol);
                        if (dp != null && dq != null && Math.Abs(dp.Value - dq.Value) > tol) Erase(e);
                    }
                    else if (e is DBText t && (t.TextString.StartsWith("L=") || t.TextString.StartsWith("CAY XANH")))
                    {
                        var p = t.AlignmentPoint;
                        if (p.DistanceTo(Point3d.Origin) <= 1e-9) p = t.Position;
                        var c = Closest(p);
                        if (c.DistanceTo(p) < w)
                        {
                            var dp = DistAtPoint(c);
                            if (Inr(dp, lo + tol, hi - tol) != null) Erase(e);
                        }
                    }
                }
                foreach (var e in ents.OfType<Polyline>())
                {
                    if (e.IsErased || !e.Layer.Equals("CA1_SL", StringComparison.OrdinalIgnoreCase)) continue;
                    bool hit = false;
                    for (int i = 0; i < e.NumberOfVertices; i++)
                    {
                        var v = e.GetPoint2dAt(i);
                        var p = new Point3d(v.X, v.Y, 0.0);
                        var c = Closest(p);
                        if (c.DistanceTo(p) < w && Inr(DistAtPoint(c), lo + tol, hi - tol) != null) hit = true;
                    }
                    if (hit) Erase(e);
                }
            }
            return n;
        }

        // ca1-first-b1
        List<Item> FirstB1(List<Item> items)
        {
            if (b1 != null && b1 > 1e-6 && items.Count > 0 && items[0].Kind == "lo" && !items[0].Flex)
            {
                var r = new List<Item>(items);
                r[0] = new Item(b1.Value, "lo", false, items[0].Blk);
                return r;
            }
            return items;
        }

        // ca1-step: điểm cách prev-pt đúng wd (chim bay)
        double? Step(double cur, double limit, Point3d prev, double wd, double dir)
        {
            double step = wd / 50.0, lo = cur, hi = cur;
            bool found = false;
            while (!found && lo != limit)
            {
                hi = lo + dir * step;
                if (dir * (hi - limit) > 0.0) hi = limit;
                if (prev.DistanceTo(Pt(hi)) >= wd - 1e-9) found = true; else lo = hi;
            }
            if (found)
            {
                for (int k = 0; k < 60; k++)
                {
                    double m = 0.5 * (lo + hi);
                    if (prev.DistanceTo(Pt(m)) < wd) lo = m; else hi = m;
                }
                double mid = 0.5 * (lo + hi);
                return Math.Abs(limit - mid) < 1e-6 ? limit : mid;
            }
            if (prev.DistanceTo(Pt(limit)) >= wd - 1e-4) return limit;
            return null;
        }

        // Hướng CẠNH MẶT TIỀN thẳng chứa par: gộp các đoạn thẳng liền nhau gần như thẳng hàng (lệch < 0.0006°,
        // vd đỉnh thừa do nối / offset) thành 1 cạnh, lấy hướng đầu-cuối cạnh đó -> mọi vạch trên cùng 1 cạnh thẳng
        // VUÔNG GÓC đúng cạnh mặt tiền và song song tuyệt đối với nhau. Đoạn cong / đỉnh gấp thật: null (dùng tiếp tuyến)
        double[] RunTan(double par)
        {
            if (!(obj is Polyline pl)) return null;
            try
            {
                int n = pl.NumberOfVertices, nseg = closedP ? n : n - 1;
                if (nseg < 1) return null;
                int M(int i) { int m = i % nseg; return m < 0 ? m + nseg : m; }
                bool Straight(int i) => Math.Abs(pl.GetBulgeAt(M(i))) < 1e-9;
                Vector2d Dir(int i) { int j = M(i); return pl.GetPoint2dAt((j + 1) % n) - pl.GetPoint2dAt(j); }
                bool Same(int i, int j)
                {
                    Vector2d a = Dir(i), b = Dir(j);
                    return Straight(i) && Straight(j) && a.Length > 1e-9 && b.Length > 1e-9 && a.GetAngleTo(b) < 1e-5;
                }
                double fl = Math.Floor(par + 1e-9);
                int k = (int)fl;
                if (!closedP) k = Math.Max(0, Math.Min(nseg - 1, k));
                // đúng tại 1 đỉnh: 2 đoạn 2 bên phải thẳng hàng, không thì là đỉnh gấp (để Tan lấy phân giác)
                if (Math.Abs(par - Math.Round(par)) < 1e-6)
                {
                    int v = (int)Math.Round(par);
                    if (closedP || (v > 0 && v < nseg))
                    {
                        if (!Same(v - 1, v)) return null;
                        k = v;
                    }
                }
                if (!Straight(k)) return null;
                int s = k, e = k, guard = 0;
                while (guard++ < nseg && (closedP || s > 0) && Same(s - 1, s)) s--;
                while (guard++ < 2 * nseg && (closedP || e < nseg - 1) && Same(e, e + 1)) e++;
                if (e - s + 1 >= nseg && closedP) return null;
                var p0 = pl.GetPoint2dAt(M(s));
                var p1 = pl.GetPoint2dAt((M(e) + 1) % n);
                var dv = p1 - p0;
                if (dv.Length < 1e-9) return null;
                // cùng chiều với tiếp tuyến tại par
                var tg = Deriv(M(k) + 0.5);
                if (tg != null && dv.X * tg.Value.X + dv.Y * tg.Value.Y < 0) dv = -dv;
                return new[] { dv.X, dv.Y };
            }
            catch { return null; }
        }

        // ca1-normal: (nx ny song-song-mặt-tiền?)
        (double nx, double ny, bool par) Normal(double d)
        {
            double pa = ParamAtDist(Wd(d));
            var t = RunTan(pa) ?? Tan(pa);
            double tx = t[0], ty = t[1], dl = Math.Sqrt(tx * tx + ty * ty), nx, ny;
            if (fixV != null) { nx = fixV[0]; ny = fixV[1]; }
            else { nx = -ty / dl; ny = tx / dl; }
            return (nx, ny, fixV != null && Math.Abs((nx * tx + ny * ty) / dl) > 0.985);
        }

        // ca1-segs: 1 đoạn vạch từ pt đi vào PHÍA TRONG lô tới giao điểm GẦN NHẤT
        List<(Point3d a, Point3d b)> Segs(Point3d pt, double nx, double ny)
        {
            var res = new List<(Point3d, Point3d)>();
            var pts = new Point3dCollection();
            try
            {
                using (var ray = new Line(new Point3d(pt.X - nx * diag, pt.Y - ny * diag, pt.Z), new Point3d(pt.X + nx * diag, pt.Y + ny * diag, pt.Z)))
                    ray.IntersectWith(obj, Intersect.OnBothOperands, pts, IntPtr.Zero, IntPtr.Zero);
            }
            catch { pts.Clear(); }
            var cp = Closest(pt);
            var par = ParamAtPoint(cp);
            if (par == null) return res;
            var tg = Tan(par.Value);
            double tx = tg[0], ty = tg[1];
            double sgn = orient * (nx * -ty + ny * tx);
            if (Math.Abs(sgn) > 1e-6 * Math.Sqrt(tx * tx + ty * ty))
            {
                sgn = sgn > 0.0 ? 1.0 : -1.0;
                Point3d? best = null; double? bt = null;
                foreach (Point3d q in pts)
                {
                    double tt = sgn * ((q.X - pt.X) * nx + (q.Y - pt.Y) * ny);
                    if (tt > 1e-4 && (bt == null || tt < bt)) { bt = tt; best = q; }
                }
                if (best != null) res.Add((pt, Proj(best.Value, pt, nx, ny)));
            }
            return res;
        }

        // ca1-back2: điểm MẶT SAU của vạch tại d (hướng lấy tại dn)
        Point3d? Back2(double d, double dn)
        {
            var pt = Pt(d);
            var nn = Normal(dn);
            Point3d? back = null;
            if (!nn.par)
                foreach (var s in Segs(pt, nn.nx, nn.ny))
                {
                    if (s.a.DistanceTo(pt) < 1e-6) back = s.b;
                    else if (s.b.DistanceTo(pt) < 1e-6) back = s.a;
                }
            return back != null && back.Value.DistanceTo(pt) > 1e-6 ? back : null;
        }

        // điểm d nằm trên ĐOẠN GÓC (vát / bo) của đường bao: đoạn ngắn (<= 12m, < 1/2 2 đoạn kề), gấp >= 20° ở cả 2 đầu
        bool OnCornerPiece(double d)
        {
            if (!(obj is Polyline pl)) return false;
            try
            {
                int n = pl.NumberOfVertices, nseg = closedP ? n : n - 1;
                if (nseg < 3) return false;
                double par = ParamAtDist(Wd(d));
                int k = Math.Min(nseg - 1, (int)Math.Floor(par + 1e-9));
                int M(int i) { int m = i % nseg; return m < 0 ? m + nseg : m; }
                double L(int i) { int j = M(i); double a = pl.GetDistanceAtParameter(j), b = j + 1 >= n ? pl.GetDistanceAtParameter(pl.EndParam) : pl.GetDistanceAtParameter(j + 1); return b - a; }
                if (!closedP && (k == 0 || k == nseg - 1)) return false;
                double lk = L(k);
                if (lk > 12 || lk >= 0.5 * L(k - 1) || lk >= 0.5 * L(k + 1)) return false;
                Vector2d Dv(double p) { var v = pl.GetFirstDerivative(p); return new Vector2d(v.X, v.Y); }
                double T(int vtx)
                {
                    var a = Dv(M(vtx - 1) + 1 - 1e-6); var b = Dv(M(vtx) + 1e-6);
                    return a.Length < 1e-12 || b.Length < 1e-12 ? 180 : a.GetAngleTo(b) * 180 / Math.PI;
                }
                return T(k) >= 20 && T(k + 1) >= 20;
            }
            catch { return false; }
        }

        // ca1-draw-vach
        void DrawVach(double d, Point3d pt, string layer = null)
        {
            if (OnCornerPiece(d)) { Msg("\n  ! 1 điểm chia rơi vào đoạn vát / bo góc - không vẽ vạch vuông góc đoạn vát."); return; }
            var nn = Normal(d);
            if (nn.par) { Msg("\n  ! Hướng vạch gần trùng mặt tiền tại 1 điểm giao - bỏ qua vạch này."); return; }
            var ss = Segs(pt, nn.nx, nn.ny);
            if (ss.Count > 0)
                foreach (var s in ss) { MakeLine(s.a, s.b, layer); count++; }
            else Msg("\n  ! Không tìm thấy cạnh đối diện cho 1 vạch - bỏ qua (kiểm tra đường bao kín).");
        }

        // ca1-iw
        static double Iw(Item it, double f) => it.Flex ? f : it.W;

        // ca1-sim: mô phỏng đặt các phần tử. (dư-cuối danh-sách-d); dư < 0 = tràn
        (double rest, List<double> ds) Sim(double cur, double limit, Point3d prev, Point3d pLimit, double dir, List<Item> items, double f)
        {
            double d = cur; var p = prev; var ds = new List<double>();
            int i = 0; bool fail = false;
            while (i < items.Count && !fail)
            {
                var nd = Step(d, limit, p, Iw(items[i], f), dir);
                if (nd != null) { ds.Add(nd.Value); d = nd.Value; p = Pt(nd.Value); i++; }
                else fail = true;
            }
            if (fail)
            {
                double rest = 0.0;
                for (int j = i; j < items.Count; j++) rest += Iw(items[j], f);
                return (p.DistanceTo(pLimit) - rest, ds);
            }
            return (p.DistanceTo(pLimit), ds);
        }

        // ca1-fit: bề rộng linh hoạt f lấp kín đoạn mặt tiền
        double Fit(double cur, double limit, Point3d prev, Point3d pLimit, double dir, List<Item> items, double f0, double fmax, int nflex)
        {
            if (nflex == 0) return f0;
            double fa = f0, ra = Sim(cur, limit, prev, pLimit, dir, items, fa).rest;
            if (ra <= 1e-5) return fa;
            double fb = Math.Min(fmax, fa + ra / nflex), rb = Sim(cur, limit, prev, pLimit, dir, items, fb).rest;
            int i = 0;
            while (i < 12 && Math.Abs(rb) > 1e-5 && Math.Abs(rb - ra) > 1e-12)
            {
                double fc = fb - rb * (fb - fa) / (rb - ra);
                fc = Math.Max(f0, Math.Min(fmax, fc));
                if (Math.Abs(fc - fb) <= 1e-12) i = 99;
                else { fa = fb; ra = rb; fb = fc; rb = Sim(cur, limit, prev, pLimit, dir, items, fb).rest; }
                i++;
            }
            if (rb < -1e-5) return ra >= 0.0 ? fa : f0;
            return fb;
        }

        // ca1-flex-ends: phần lẻ dồn lô cuối (lô linh hoạt). (items nflex f0 fmax)
        (List<Item> items, int nflex, double f0, double fmax) FlexEnds(List<Item> items)
        {
            int? i1 = null, i2 = null;
            for (int j = 0; j < items.Count; j++)
                if (items[j].Kind == "lo") { if (i1 == null) i1 = j; i2 = j; }
            if (i1 == null) return (items, 0, w, w);
            var outl = items.Select((it, j) => j == i2 ? new Item(it.W, it.Kind, true, it.Blk) : it).ToList();
            double fmax = 1e9;
            int b = outl[i2.Value].Blk;
            double oth = 0.0; int nf = 0;
            foreach (var it in outl)
                if (it.Blk == b) { if (it.Flex) nf++; else oth += it.W; }
            if (nf > 0) fmax = Math.Min(fmax, (lmax - oth) / nf);
            return (outl, 1, w, Math.Max(w, fmax));
        }

        // ca1-plan: chia đoạn dài tt thành k dãy cân đối, mỗi dãy <= leff
        (List<Item> items, int nflex, double f0, double fmax)? Plan(double tt, double leff)
        {
            int u = sSl == "1" ? 2 : 1;
            if (tt <= leff + 1e-6)
            {
                int m = (int)(tt / w + 1e-6);
                m = u * (m / u);
                if (m >= 1)
                {
                    var items = new List<Item>();
                    for (int i = 0; i < m; i++) items.Add(new Item(w, "lo", false, 0));
                    return FlexEnds(items);
                }
                return null;
            }
            int k = 2;
            List<int> res = null;
            while (res == null && k <= 200)
            {
                double brk = sBk == "lo" ? 2.0 * (k - 1) * bn : (k - 1) * gcx;
                int m = (int)((tt - brk) / w + 1e-6);
                m = u * (m / u);
                if (m < u * k) { k = 999; continue; }
                var caps = new List<int>();
                for (int i = 0; i < k; i++)
                    caps.Add(sBk == "lo" ? (int)((leff - bn * (i == 0 || i == k - 1 ? 1 : 2)) / w + 1e-6) : (int)(leff / w + 1e-6));
                caps = caps.Select(c => u * (c / u)).ToList();
                if (caps.Any(c => c < u)) k = 999;
                else if (m > caps.Sum()) k++;
                else
                {
                    var ns = new List<int>(caps);
                    int e = (caps.Sum() - m) / u;
                    var ord = new List<int>();
                    int a = 0, z = k - 1;
                    while (a <= z) { if (a == z) ord.Add(a); else { ord.Add(a); ord.Add(z); } a++; z--; }
                    ord.Reverse();   // ưu tiên bớt ở giữa -> dãy đối xứng
                    for (int r = 0; r < e; r++)
                    {
                        int? best = null; double bestl = -1.0;
                        foreach (var x in ord)
                        {
                            double bl = ns[x] * w + (sBk == "lo" ? bn * (x == 0 || x == k - 1 ? 1 : 2) : 0.0);
                            if (ns[x] > u && bl > bestl + 1e-9) { best = x; bestl = bl; }
                        }
                        if (best != null) ns[best.Value] -= u;
                    }
                    res = ns;
                }
            }
            if (res == null) return null;
            var its = new List<Item>();
            for (int i = 0; i < k; i++)
            {
                if (sBk == "lo" && i > 0) its.Add(new Item(bn, "ln", false, i));
                for (int r = 0; r < res[i]; r++) its.Add(new Item(w, "lo", false, i));
                if (sBk == "lo" && i < k - 1) its.Add(new Item(bn, "ln", false, i));
                if (sBk == "cx" && i < k - 1) its.Add(new Item(gcx, "cx", false, -1));
            }
            return FlexEnds(its);
        }

        // ca1-max-day: chiều dài lớn nhất của các dãy, đo cả mặt tiền lẫn mặt sau
        double MaxDay(double cur, double limit, double dir, List<double> ds, List<Item> items, double f)
        {
            var dl = new List<double> { cur }; dl.AddRange(ds);
            var backs = new List<Point3d?>();
            for (int j = 0; j < dl.Count; j++)
            {
                double d = dl[j];
                backs.Add(j == 0 ? Back2(d, d + dir * 0.01)
                          : Math.Abs(d - limit) < 1e-4 ? Back2(d, d - dir * 0.01)
                          : Back2(d, d));
            }
            var blk = new Dictionary<int, double[]>();
            for (int j = 0; j < items.Count; j++)
            {
                var it = items[j];
                if (j < ds.Count && it.Blk >= 0)
                {
                    double fr = Iw(it, f);
                    var pa = backs[j]; var pb = backs[j + 1];
                    double bk = pa != null && pb != null ? pa.Value.DistanceTo(pb.Value) : 0.0;
                    if (blk.TryGetValue(it.Blk, out var v)) { v[0] += fr; v[1] += bk; }
                    else blk[it.Blk] = new[] { fr, bk };
                }
            }
            double mx = 0.0;
            foreach (var v in blk.Values) mx = Math.Max(mx, Math.Max(v[0], v[1]));
            return mx;
        }

        // ca1-cont-items: lô B liên tục; song lập -> số lô chẵn
        List<Item> ContItems(double cur, double limit, Point3d prev, Point3d pLimit, double dir, double tt)
        {
            var items = new List<Item>();
            int cnt = 2 + (int)(tt / w);
            for (int i = 0; i < cnt; i++) items.Add(new Item(w, "lo", false, 0));
            if (sSl == "1")
            {
                int n = Sim(cur, limit, prev, pLimit, dir, items, 0.0).ds.Count;
                n = 2 * (n / 2);
                items = new List<Item>();
                for (int i = 0; i < n; i++) items.Add(new Item(w, "lo", false, 0));
            }
            return items;
        }

        // ---------- DỒN TÓP HẬU ----------
        double Ang(double d) { var nn = Normal(d); return Math.Atan2(nn.ny, nn.nx); }

        static double Adiff(double a, double b)
        {
            double x = a - b;
            while (x > Math.PI) x -= 2.0 * Math.PI;
            while (x <= -Math.PI) x += 2.0 * Math.PI;
            return x;
        }

        // ca1-back-dir
        Point3d? BackDir(Point3d pt, double th)
        {
            Point3d? back = null;
            foreach (var s in Segs(pt, Math.Cos(th), Math.Sin(th)))
            {
                if (s.a.DistanceTo(pt) < 1e-6) back = s.b;
                else if (s.b.DistanceTo(pt) < 1e-6) back = s.a;
            }
            return back;
        }

        // ca1-rect-step: lô CHỮ NHẬT, khoảng cách vuông góc giữa 2 vạch song song = wd
        double? RectStep(double d0, double limit, Point3d p0, double th, double wd, double dir)
        {
            double tx = -Math.Sin(th), ty = Math.Cos(th);
            var tg = Deriv(ParamAtDist(Wd(d0))) ?? new Vector3d(0, 0, 0);
            if (dir * (tx * tg.X + ty * tg.Y) < 0.0) { tx = -tx; ty = -ty; }
            double Prj(double d) { var q = Pt(d); return (q.X - p0.X) * tx + (q.Y - p0.Y) * ty; }
            double step = wd / 50.0, lo = d0, hi = d0;
            bool found = false;
            while (!found && lo != limit)
            {
                hi = lo + dir * step;
                if (dir * (hi - limit) > 0.0) hi = limit;
                if (Prj(hi) >= wd - 1e-9) found = true; else lo = hi;
            }
            if (found)
            {
                for (int k = 0; k < 50; k++) { double m = 0.5 * (lo + hi); if (Prj(m) < wd) lo = m; else hi = m; }
                double mid = 0.5 * (lo + hi);
                return Math.Abs(limit - mid) < 1e-6 ? limit : mid;
            }
            if (Prj(limit) >= wd - 1e-4) return limit;
            return null;
        }

        // ca1-wedge-step: lô TÓP HẬU, cạnh hẹp nhất (mặt tiền hoặc mặt sau) >= wd
        double? WedgeStep(double d0, double limit, Point3d p0, Point3d? b0, double th1, double wd, double dir)
        {
            double Mw(double d)
            {
                var q = Pt(d); var bk = BackDir(q, th1);
                return bk != null && b0 != null ? Math.Min(p0.DistanceTo(q), b0.Value.DistanceTo(bk.Value)) : p0.DistanceTo(q);
            }
            double step = wd / 25.0, lo = d0, hi = d0;
            bool found = false;
            while (!found && lo != limit)
            {
                hi = lo + dir * step;
                if (dir * (hi - limit) > 0.0) hi = limit;
                if (Mw(hi) >= wd - 1e-9) found = true; else lo = hi;
            }
            if (!found) return null;
            for (int k = 0; k < 40; k++) { double m = 0.5 * (lo + hi); if (Mw(m) < wd) lo = m; else hi = m; }
            double mid = 0.5 * (lo + hi);
            return Math.Abs(limit - mid) < 1e-6 ? limit : mid;
        }

        // ca1-layout-grp: đặt lô theo chế độ DỒN TÓP HẬU
        List<Rec> LayoutGrp(double cur, double limit, Point3d prev, double dir, List<Item> items, double f)
        {
            double tol = Math.PI * (Atof(sTol) / 180.0);
            double a0 = Ang(cur), a1 = Ang(cur + dir * Math.Min(w, 0.5 * Math.Abs(limit - cur)));
            double df = Adiff(a1, a0);
            double sg = df > 1e-9 ? 1.0 : df < -1e-9 ? -1.0 : 0.0;
            double th = a0 + sg * tol, d = cur;
            var p = prev;
            var recs = new List<Rec>();
            bool stop = false;
            foreach (var it in items)
            {
                if (stop) continue;
                double wd = Iw(it, f);
                var nd = RectStep(d, limit, p, th, wd, dir);
                if (nd != null && Math.Abs(Adiff(Ang(nd.Value), th)) <= tol + 1e-9)
                {
                    var pt = Pt(nd.Value);
                    recs.Add(new Rec { Nd = nd.Value, Pt = pt, D = d, P = p, It = it, Th = th, Top = false });
                    d = nd.Value; p = pt;
                }
                else
                {
                    double aref = Ang(nd ?? d + dir * Math.Min(wd, Math.Abs(limit - d)));
                    double sg2 = Adiff(aref, th) >= 0.0 ? 1.0 : -1.0;
                    double th2 = aref + sg2 * tol;
                    var bprev = BackDir(p, th);
                    nd = WedgeStep(d, limit, p, bprev, th2, wd, dir);
                    int k2 = 0;
                    while (nd != null && k2 < 4)
                    {
                        th2 = Ang(nd.Value) + sg2 * tol;
                        nd = WedgeStep(d, limit, p, bprev, th2, wd, dir);
                        k2++;
                    }
                    if (nd == null) stop = true;
                    else
                    {
                        var pt = Pt(nd.Value);
                        recs.Add(new Rec { Nd = nd.Value, Pt = pt, D = d, P = p, It = it, Th = th2, Top = true });
                        th = th2; d = nd.Value; p = pt;
                    }
                }
            }
            return recs;
        }

        // ca1-draw-vach-dir
        void DrawVachDir(Point3d pt, double nx, double ny, string layer = null)
        {
            foreach (var s in Segs(pt, nx, ny)) { MakeLine(s.a, s.b, layer); count++; }
        }

        // ---------- NÉT ZIGZAG ĐÁNH DẤU CẶP LÔ SONG LẬP ----------
        static Point3d Lerp(Point3d a, Point3d b, double t) => new Point3d(a.X + t * (b.X - a.X), a.Y + t * (b.Y - a.Y), 0.0);

        // ca1-zz-flush
        void ZzFlush(List<(Point3d f, Point3d? b)> bnds)
        {
            int n = bnds.Count;
            if (n < 3 || bnds.Any(x => x.b == null)) return;
            var pts = new List<Point3d>();
            for (int k = 0; 2 * k <= n - 1; k++)
            {
                var b = bnds[2 * k];
                double side = k % 2 == 0 ? 0.0 : 1.0;   // đỉnh zigzag nằm đúng điểm giao vạch - đường bao
                pts.Add(Lerp(b.f, b.b.Value, side));
            }
            if (pts.Count < 2) return;
            var lt = (LinetypeTable)tr.GetObject(db.LinetypeTableId, OpenMode.ForRead);
            string ltn = lt.Has("DASHED") ? "DASHED" : "CONTINUOUS";
            double pat = 0;
            try { pat = ((LinetypeTableRecord)tr.GetObject(lt[ltn], OpenMode.ForRead)).PatternLength; } catch { }
            double sc = pat > 1e-9 ? 0.15 * w / pat : 1.0;   // tỉ lệ nét đứt theo B
            var pl = new Polyline();
            for (int i = 0; i < pts.Count; i++) pl.AddVertexAt(i, new Point2d(pts[i].X, pts[i].Y), 0, 0, 0);
            pl.SetDatabaseDefaults(db);
            pl.Layer = "CA1_SL";
            pl.Linetype = ltn;
            pl.LinetypeScale = sc;
            spc.AppendEntity(pl);
            tr.AddNewlyCreatedDBObject(pl, true);
        }

        // ca1-draw-zigzag
        void DrawZigzag(double cur, double limit, double dir, List<Rec> recs)
        {
            var bnds = new List<(Point3d, Point3d?)> { (Pt(cur), Back2(cur, cur + dir * 0.01)) };
            foreach (var r in recs)
            {
                Point3d? bk = Math.Abs(limit - r.Nd) < 1e-4 ? Back2(r.Nd, r.Nd - dir * 0.01)
                            : r.Th != null ? BackDir(r.Pt, r.Th.Value)
                            : Back2(r.Nd, r.Nd);
                if (r.It.Kind == "cx") { ZzFlush(bnds); bnds = new List<(Point3d, Point3d?)> { (r.Pt, bk) }; }
                else bnds.Add((r.Pt, bk));
            }
            ZzFlush(bnds);
        }

        // lô góc vát / bo: bề rộng lô đầu (B1, trống = B) đo VUÔNG GÓC vạch chia từ đầu đoạn vát trên cạnh bên (firstRef)
        // -> đổi ra khoảng chim bay trên mặt tiền tính từ góc giao, dùng làm B1 cho lần chia này
        (Point3d p, double th, double wd)? refDim;

        // khoảng cách từ điểm r tới vạch chia tại d, đo VUÔNG GÓC vạch (dương theo chiều chia dir)
        double PerpFrom(Point3d r, double d, double dir)
        {
            var nn = Normal(d);
            double tx = -nn.ny, ty = nn.nx;
            var tg = Deriv(ParamAtDist(Wd(d)));
            if (tg != null && dir * (tx * tg.Value.X + ty * tg.Value.Y) < 0.0) { tx = -tx; ty = -ty; }
            var q = Pt(d);
            return (q.X - r.X) * tx + (q.Y - r.Y) * ty;
        }

        // điểm p (click) trùng 1 ĐỈNH GẤP của đường bao (đầu đoạn vát / góc) -> trả về đỉnh đó
        Point3d? CornerVertex(Point3d p)
        {
            try
            {
                var c = Closest(p);
                if (D2(c, p) > 0.05) return null;
                double par = obj.GetParameterAtPoint(c), k = Math.Round(par);
                if (k < obj.StartParam - 1e-9 || k > obj.EndParam + 1e-9) return null;
                var v = obj.GetPointAtParameter(k);
                if (D2(v, p) > 0.05) return null;
                double sp = obj.StartParam, ep = obj.EndParam;
                var d1 = Deriv(closedP && k <= sp + 1e-9 ? ep - 1e-5 : k - 1e-5);
                var d2 = Deriv(closedP && k >= ep - 1e-9 ? sp + 1e-5 : k + 1e-5);
                if (d1 == null || d2 == null) return v;      // đầu đường hở
                var a = new Vector2d(d1.Value.X, d1.Value.Y); var b = new Vector2d(d2.Value.X, d2.Value.Y);
                if (a.Length < 1e-9 || b.Length < 1e-9) return null;
                return a.GetAngleTo(b) > 8 * Math.PI / 180 ? v : (Point3d?)null;
            }
            catch { return null; }
        }

        // vị trí vạch đầu tiên: cách điểm r đúng wd (vuông góc vạch)
        double? PerpStep(double cur, double limit, Point3d r, double wd, double dir)
        {
            double step = wd / 50.0, lo = cur, hi = cur;
            bool found = false;
            int guard = 0;
            while (!found && lo != limit && guard++ < 100000)
            {
                hi = lo + dir * step;
                if (dir * (hi - limit) > 0.0) hi = limit;
                if (PerpFrom(r, hi, dir) >= wd - 1e-9) found = true; else lo = hi;
            }
            if (!found) return null;
            for (int k = 0; k < 60; k++) { double m = 0.5 * (lo + hi); if (PerpFrom(r, m, dir) < wd) lo = m; else hi = m; }
            return 0.5 * (lo + hi);
        }

        double RunDir(double cur, double limit, Point3d prev, Point3d pLimit, double dir)
        {
            double? b1Save = b1;
            refDim = null;
            try
            {
                if (firstRef != null)
                {
                    double wd0 = b1 ?? w;
                    var nd0 = PerpStep(cur, limit, firstRef.Value, wd0, dir);
                    if (nd0 != null)
                    {
                        b1 = prev.DistanceTo(Pt(nd0.Value));
                        refDim = (firstRef.Value, 0.0, wd0);
                    }
                }
                return RunDirCore(cur, limit, prev, pLimit, dir);
            }
            finally { b1 = b1Save; refDim = null; firstRef = null; }
        }

        // kích thước lô đầu: đo vuông góc vạch chia, từ điểm 1 (đầu vát trên cạnh bên) tới vạch đầu tiên
        void AddLabelRef(Point3d pRef, double th, double dA, double dB, Point3d pa, Point3d pb)
        {
            var u = OutVec(dA, dB, pa, pb);
            var nn = Normal(dB);
            double tx = -nn.ny, ty = nn.nx;
            var mid = new Point3d(0.5 * (pa.X + pb.X), 0.5 * (pa.Y + pb.Y), pa.Z);
            var loc = new Point3d(mid.X + 2.0 * off * u[0], mid.Y + 2.0 * off * u[1], pa.Z);
            var o = new RotatedDimension(Math.Atan2(ty, tx), new Point3d(pRef.X, pRef.Y, pa.Z), pb, loc, "", db.Dimstyle);
            AddEnt(o);
            o.Layer = "CA1_KT";
        }

        // ca1-run-dir: chia lô theo 1 hướng từ cur đến limit; trả về chiều dài phần dư
        double RunDirCore(double cur, double limit, Point3d prev, Point3d pLimit, double dir)
        {
            if (clearon) nclr += ClearOld(cur, limit);
            double tt = Math.Abs(limit - cur), f = 0.0;
            List<Item> items = null;

            if (sBk == "none")
                items = FirstB1(ContItems(cur, limit, prev, pLimit, dir, tt));
            else
            {
                double leff = lmax;
                int tries = 0; bool done = false;
                try
                {
                    while (!done && tries < 15)
                    {
                        var plan = Plan(tt, leff);
                        if (plan == null) { done = true; items = null; }
                        else
                        {
                            items = FirstB1(plan.Value.items);
                            f = Fit(cur, limit, prev, pLimit, dir, items, plan.Value.f0, plan.Value.fmax, plan.Value.nflex);
                            var sim = Sim(cur, limit, prev, pLimit, dir, items, f);
                            if (sim.rest < -1e-4) tt -= 0.5 * w;                 // tràn (do cong) -> bớt
                            else
                            {
                                double mx = MaxDay(cur, limit, dir, sim.ds, items, f);
                                if (mx > lmax + 1e-3) leff = leff - (mx - lmax) - 0.01;   // mặt sau dài hơn L -> bớt
                                else done = true;
                            }
                        }
                        tries++;
                    }
                }
                catch (System.Exception ex)
                {
                    Msg("\n  ! Lỗi khi lập phương án ngắt: " + ex.Message);
                    items = null;
                }
                if (items == null || items.Count == 0)
                {
                    Msg("\n  ! Không lập được phương án ngắt cho đoạn này - chia lô B liên tục.");
                    tt = Math.Abs(limit - cur); f = 0.0;
                    items = FirstB1(ContItems(cur, limit, prev, pLimit, dir, tt));
                }
                if (items.Count > 0)
                {
                    int nday = 1 + items.Max(it => it.Blk);
                    Msg("\n  Phương án: " + nday + " dãy lô"
                        + (sBk == "lo" && nday > 1 ? ", lô ngắt = " + Rtos(bn, 2) : sBk == "cx" && nday > 1 ? ", cây xanh = " + Rtos(gcx, 2) : "")
                        + ", lô cuối = " + Rtos(f, 3));
                    for (int j = 0; j < nday; j++)
                    {
                        double dsum = 0.0; int pc = 0;
                        foreach (var it in items)
                            if (it.Blk == j) { dsum += Iw(it, f); if (it.Kind == "lo") pc++; }
                        Msg("\n    Dãy " + (j + 1) + ": " + pc + " lô thường, dài " + Rtos(dsum, 2) + "m");
                    }
                }
            }

            // --- vị trí các điểm giao (chưa vẽ) ---
            List<Rec> recs;
            if (sDir == "grp")
                recs = LayoutGrp(cur, limit, prev, dir, items, f);
            else
            {
                double d = cur; var p = prev;
                recs = new List<Rec>();
                foreach (var it in items)
                {
                    var nd = Step(d, limit, p, Iw(it, f), dir);
                    if (nd == null) break;
                    var pt = Pt(nd.Value);
                    recs.Add(new Rec { Nd = nd.Value, Pt = pt, D = d, P = p, It = it });
                    d = nd.Value; p = pt;
                }
            }
            if (sDir == "grp")
                Msg("\n  Dồn tóp hậu: lô thường là chữ nhật rộng B, " + recs.Count(r => r.Top) + " lô tóp hậu.");

            // --- vẽ ---
            double dd = cur; var pp = prev;
            for (int ri = 0; ri < recs.Count; ri++)
            {
                var r = recs[ri];
                dd = r.D; pp = r.P;
                string kind = r.It.Kind;
                // vạch cuối lô ngắt mà lô kế tiếp cũng là lô ngắt = nét chia GIỮA 2 LÔ NGẮT (ranh giới 2 dãy) -> layer riêng
                string vl = kind == "ln" && ri + 1 < recs.Count && recs[ri + 1].It.Kind == "ln" ? lnLay : null;
                if (Math.Abs(limit - r.Nd) > 1e-4)
                {
                    if (r.Th != null) DrawVachDir(r.Pt, Math.Cos(r.Th.Value), Math.Sin(r.Th.Value), vl);
                    else DrawVach(r.Nd, r.Pt, vl);
                }
                bool byRef = ri == 0 && refDim != null && kind == "lo" && !r.It.Flex;
                if (dimon) try { if (byRef) AddLabelRef(refDim.Value.p, refDim.Value.th, dd, r.Nd, pp, r.Pt); else AddLabel(dd, r.Nd, pp, r.Pt); } catch { }
                if (kind == "cx") { ncx++; try { AddCx(dd, r.Nd, pp, r.Pt); } catch { } }
                else lots++;
                Msg("\n   " + (kind == "cx" ? "Khoảng CÂY XANH"
                                : kind == "ln" ? "Lô " + lots + " (LÔ NGẮT)"
                                : r.It.Flex ? "Lô " + lots + " (lô cuối)"
                                : "Lô " + lots)
                    + (r.Top ? " (TÓP HẬU)" : "") + ": mặt tiền = " + Rtos(pp.DistanceTo(r.Pt), 3)
                    + (byRef ? "; rộng " + Rtos(refDim.Value.wd, 3) + " đo vuông góc vạch chia từ điểm 1 (đầu vát)" : ""));
                dd = r.Nd; pp = r.Pt;
            }
            if (sSl == "1" && recs.Count > 0) try { DrawZigzag(cur, limit, dir, recs); } catch { }
            double rem = pp.DistanceTo(pLimit);
            if (dimon && rem > 1e-3) try { AddLabel(dd, limit, pp, pLimit); } catch { }
            return rem;
        }

        void EnsureLayer(string name, short color, string ltype)
        {
            var lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
            if (lt.Has(name)) return;
            lt.UpgradeOpen();
            var r = new LayerTableRecord { Name = name, Color = Autodesk.AutoCAD.Colors.Color.FromColorIndex(Autodesk.AutoCAD.Colors.ColorMethod.ByAci, color) };
            if (ltype != null)
            {
                var ltt = (LinetypeTable)tr.GetObject(db.LinetypeTableId, OpenMode.ForRead);
                if (ltt.Has(ltype)) r.LinetypeObjectId = ltt[ltype];
            }
            lt.Add(r);
            tr.AddNewlyCreatedDBObject(r, true);
        }

        // ca1-ensure-sl: layer CA1_SL + nạp nét DASHED
        static void LoadDashed(Database db)
        {
            using (var t = db.TransactionManager.StartTransaction())
            {
                bool has = ((LinetypeTable)t.GetObject(db.LinetypeTableId, OpenMode.ForRead)).Has("DASHED");
                t.Commit();
                if (has) return;
            }
            try { db.LoadLineTypeFile("DASHED", "acadiso.lin"); } catch { }
            using (var t = db.TransactionManager.StartTransaction())
            {
                bool has = ((LinetypeTable)t.GetObject(db.LinetypeTableId, OpenMode.ForRead)).Has("DASHED");
                t.Commit();
                if (has) return;
            }
            try { db.LoadLineTypeFile("DASHED", "acad.lin"); } catch { }
        }

        ObjectId CurrentLayoutBtr()
        {
            var lm = LayoutManager.Current;
            var lay = (Layout)tr.GetObject(lm.GetLayoutId(lm.CurrentLayout), OpenMode.ForRead);
            return lay.BlockTableRecordId;
        }

        void Prepare(Curve c)
        {
            obj = c;
            clen = DistAtParam(obj.EndParam);
            closedP = obj.Closed || D2(obj.StartPoint, obj.EndPoint) < 1e-6 && Math.Abs(obj.StartPoint.Z - obj.EndPoint.Z) < 1e-6;
            var ex = obj.GeometricExtents;
            diag = 2.0 * ex.MinPoint.DistanceTo(ex.MaxPoint);
        }

        Point3d Ucs2W(Point3d p) => p.TransformBy(ed.CurrentUserCoordinateSystem);
        Point3d W2Ucs(Point3d p) => p.TransformBy(ed.CurrentUserCoordinateSystem.Inverse());

        // ======================= LỆNH CL =======================
        [CommandMethod("CL")]
        public void Cl()
        {
            var doc = AcApp.DocumentManager.MdiActiveDocument;
            db = doc.Database; ed = doc.Editor;
            try { RunCl(); }
            catch (System.Exception ex) { ed.WriteMessage("\nLỗi: " + ex.Message); }
        }

        void RunCl()
        {
            // --- 1. hộp thoại ---
            var layers = new List<string>();
            using (var t = db.TransactionManager.StartTransaction())
            {
                foreach (ObjectId id in (LayerTable)t.GetObject(db.LayerTableId, OpenMode.ForRead))
                {
                    var lr = (LayerTableRecord)t.GetObject(id, OpenMode.ForRead);
                    if (!lr.IsDependent) layers.Add(lr.Name);
                }
                t.Commit();
            }
            layers.Sort(StringComparer.OrdinalIgnoreCase);
            while (true)
            {
                DialogResult dr;
                using (var f = new ClForm(layers)) dr = AcApp.ShowModalDialog(f);
                if (dr == DialogResult.OK) break;
                if (dr != DialogResult.Retry) return;
                // nút "Chọn...": click 1 đối tượng trên màn hình (trong block cũng được) để lấy layer
                var pr = ed.GetNestedEntity(new PromptNestedEntityOptions("\nClick 1 đối tượng để lấy layer nét chia giữa 2 lô ngắt: "));
                if (pr.Status != PromptStatus.OK) continue;
                using (var t = db.TransactionManager.StartTransaction())
                {
                    string nm = ((Entity)t.GetObject(pr.ObjectId, OpenMode.ForRead)).Layer;
                    t.Commit();
                    if (nm.Contains("|")) { Msg("\n>> Layer \"" + nm + "\" thuộc bản vẽ tham chiếu (xref), hãy chọn đối tượng khác."); continue; }
                    if (!layers.Contains(nm, StringComparer.OrdinalIgnoreCase)) { layers.Add(nm); layers.Sort(StringComparer.OrdinalIgnoreCase); }
                    sLnLay = nm;
                    Msg("\n>> Layer nét chia giữa 2 lô ngắt: " + nm);
                }
            }

            // --- 2. chuẩn bị ---
            w = Atof(sWidth);
            if (w <= 0) { Msg("\nKhoảng cách B phải > 0!"); return; }
            dimon = sDim == "1";
            clearon = sClr == "1";
            off = 0.25 * w;
            b1 = Atof(sB1) > 1e-9 ? Atof(sB1) : (double?)null;
            lmax = Atof(sL); bn = Atof(sBn); gcx = Atof(sG);
            if (sBk == "lo")
            {
                if (bn <= 0) { Msg("\nBn phải > 0!"); return; }
                if (lmax < w + bn) { Msg("\nL quá nhỏ: L phải >= B + Bn!"); return; }
            }
            else if (sBk == "cx")
            {
                if (gcx <= 0) { Msg("\nKhoảng cách cây xanh G phải > 0!"); return; }
                if (lmax < w) { Msg("\nChiều dài dãy L phải >= B!"); return; }
            }
            if (sSl == "1") LoadDashed(db);
            using (tr = db.TransactionManager.StartTransaction())
            {
                if (sSl == "1") EnsureLayer("CA1_SL", 7, "DASHED");
                EnsureLayer("CA1_KT", 3, null);
                // layer nét chia giữa 2 lô ngắt: không chọn / không còn trong bản vẽ -> layer hiện hành
                var lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
                lnLay = !string.IsNullOrWhiteSpace(sLnLay) && lt.Has(sLnLay) ? sLnLay : null;
                tr.Commit();
            }

            fixV = null;
            if (sDir == "fix")
            {
                var r1 = ed.GetPoint("\nChọn điểm thứ nhất của hướng vạch chia: ");
                if (r1.Status != PromptStatus.OK) return;
                var r2 = ed.GetPoint(new PromptPointOptions("\nChọn điểm thứ hai: ") { UseBasePoint = true, BasePoint = r1.Value });
                if (r2.Status != PromptStatus.OK) return;
                var p1 = Ucs2W(r1.Value); var p2 = Ucs2W(r2.Value);
                double dlen = D2(p1, p2);
                if (dlen < 1e-9) { Msg("\nHướng không hợp lệ!"); return; }
                fixV = new[] { (p2.X - p1.X) / dlen, (p2.Y - p1.Y) / dlen };
            }

            // --- 3. chia lô ---
            while (true)
            {
                var pe = new PromptEntityOptions("\nClick vào cạnh mặt tiền (Enter để thoát): ") { AllowNone = true };
                var sel = ed.GetEntity(pe);
                if (sel.Status != PromptStatus.OK) break;
                var pickPt = Ucs2W(sel.PickedPoint);
                using (tr = db.TransactionManager.StartTransaction())
                {
                    if (!(tr.GetObject(sel.ObjectId, OpenMode.ForRead) is Curve c))
                    {
                        Msg("\nĐối tượng không phải đường (Polyline/Line/Arc)!");
                        tr.Commit();
                        continue;
                    }
                    spc = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
                    layoutBtr = CurrentLayoutBtr();
                    if (!OneFront(c, pickPt)) { tr.Abort(); return; }   // Esc: thoát lệnh như LISP
                    tr.Commit();
                }
            }
        }

        // Xác định lại mặt tiền theo ĐIỂM 1 và ĐIỂM 2: đoạn đường bao ngắn hơn giữa 2 điểm, bỏ góc vát / bo ở 2 đầu
        // (kéo tới góc giao). Điểm trong vùng góc vát -> bắt đúng góc giao. false = không làm được (giữ nguyên như cũ)
        // bản sao đường bao đã chuẩn hóa: bỏ đỉnh trùng liên tiếp (đoạn dài 0), điểm cuối trùng điểm đầu -> bỏ đỉnh cuối,
        // bật Closed (polyline vẽ khép bằng snap chứ không gõ C). null = không khép kín
        static Polyline Normalize(Polyline src)
        {
            var pts = new List<(Point2d p, double b)>();
            for (int i = 0; i < src.NumberOfVertices; i++)
            {
                var p = src.GetPoint2dAt(i);
                double b = src.GetBulgeAt(i);
                if (pts.Count > 0 && pts[pts.Count - 1].p.GetDistanceTo(p) < 1e-6) { pts[pts.Count - 1] = (pts[pts.Count - 1].p, b); continue; }
                pts.Add((p, b));
            }
            if (pts.Count > 1 && pts[0].p.GetDistanceTo(pts[pts.Count - 1].p) < 1e-6) pts.RemoveAt(pts.Count - 1);
            if (pts.Count < 3) return null;
            if (!src.Closed && src.GetPoint2dAt(0).GetDistanceTo(src.GetPoint2dAt(src.NumberOfVertices - 1)) >= 1e-6) return null;
            var pl = new Polyline();
            for (int i = 0; i < pts.Count; i++) pl.AddVertexAt(i, pts[i].p, pts[i].b, 0, 0);
            pl.Closed = true;
            pl.Elevation = src.Elevation;
            pl.Normal = src.Normal;
            return pl;
        }

        bool Refit(Polyline src0, Point3d p1, Point3d p2, out double sd, out double ed, out Point3d? fref)
        {
            sd = ed = 0; fref = null;
            var keep = (obj, clen, closedP, diag, snapS, snapE, refS, refE);
            bool ok = false;
            var src = Normalize(src0);
            if (src == null) return false;
            try
            {
                Prepare(src);
                double? d1 = DistAtPoint(Closest(p1)), d2 = DistAtPoint(Closest(p2));
                if (d1 == null || d2 == null) return false;
                double fw = (d2.Value - d1.Value) % clen;
                if (fw < 0) fw += clen;
                double mid = fw <= clen - fw ? d1.Value + fw / 2 : d1.Value - (clen - fw) / 2;
                snapS = snapE = 0; refS = refE = null;
                var vv = Unchamfer(src, ParamAtDist(Wd(mid)));
                if (vv == null) return false;
                Prepare(vv.Value.pl);
                double s = vv.Value.s, e = vv.Value.e;
                Point3d ps = Pt(s), pe = Pt(e);
                double Loc(Point3d p)
                {
                    bool nS = snapS > 0 && D2(p, ps) <= snapS, nE = snapE > 0 && D2(p, pe) <= snapE;
                    if (nS && (!nE || D2(p, ps) <= D2(p, pe))) return s;
                    if (nE) return e;
                    return Inr(DistAtPoint(Closest(p)), s - 1e-6, e + 1e-6) ?? double.NaN;
                }
                sd = Loc(p1); ed = Loc(p2);
                if (double.IsNaN(sd) || double.IsNaN(ed) || Math.Abs(sd - ed) < 1e-6) return false;
                fref = Math.Abs(sd - s) < 1e-3 ? refS : Math.Abs(sd - e) < 1e-3 ? refE : CornerVertex(p1);
                Msg("\n  Mặt tiền theo điểm 1 - 2. Góc khu đất: " + vv.Value.info);
                ok = true;
                return true;
            }
            catch { return false; }
            finally
            {
                if (!ok) (obj, clen, closedP, diag, snapS, snapE, refS, refE) = keep;
            }
        }

        double snapS, snapE;    // bán kính vùng góc vát / bo ở đầu 1 / đầu 2 mặt tiền (0 = không có)
        Point3d? refS, refE;    // đầu đoạn vát / bo trên cạnh bên ở đầu 1 / đầu 2
        Point3d? firstRef;      // lô đầu tiên đo bề rộng từ điểm này (vuông góc vạch chia), null = đo từ điểm đầu chia

        // phần thân vòng lặp chia lô của c:CL cho 1 lần click; false = người dùng hủy
        bool OneFront(Curve c, Point3d pickPt)
        {
            Prepare(c);
            double endPar = obj.EndParam;
            int numSeg = Math.Max(1, (int)(endPar + 0.0001));
            if (!closedP)
                Msg("\n  ! Cảnh báo: đường bao KHÔNG KÍN - vạch chia có thể sai. Nên dùng polyline kín cho khu đất.");

            var clickPt = Closest(pickPt);
            double clickPar = ParamAtPoint(clickPt) ?? obj.StartParam;

            var tg = EdgeRange(clickPar);
            double sDist = tg[0], eDist = tg[1];
            if (eDist - sDist < w)
            {
                int bestSeg = 0; double maxLen = -1.0;
                for (int k = 0; k < numSeg; k++)
                {
                    double d1 = DistAtParam(k), d2 = DistAtParam(Math.Min(k + 1, endPar));
                    if (d2 - d1 > maxLen) { maxLen = d2 - d1; bestSeg = k; }
                }
                sDist = DistAtParam(bestSeg);
                eDist = DistAtParam(Math.Min(bestSeg + 1, endPar));
                clickPar = bestSeg + 0.5;
                Msg("\nCạnh click quá ngắn, tự động chuyển sang cạnh dài nhất.");
            }
            // góc khu đất có VÁT / BO: mặt tiền dừng ở đoạn góc; chia trên đường bao "chưa vát / chưa bo" (kéo mặt tiền tới góc giao)
            snapS = snapE = 0;
            refS = refE = firstRef = null;
            var plv = sVat == "1" && obj is Polyline pl0 && closedP ? Normalize(pl0) : null;
            if (plv != null)
            {
                double cpv;
                try { cpv = plv.GetParameterAtPoint(plv.GetClosestPointTo(clickPt, false)); } catch { cpv = 0; }
                var vv = Unchamfer(plv, cpv);
                if (vv != null)
                {
                    Prepare(vv.Value.pl);
                    sDist = vv.Value.s; eDist = vv.Value.e;
                    clickPt = Closest(clickPt);
                    Msg("\n  Góc khu đất: " + vv.Value.info);
                }
            }
            var pStart = Pt(sDist); var pEnd = Pt(eDist);
            orient = Orient();

            // --- chọn điểm bắt đầu chia ---
            Point3d? sp = null;
            if (sPick == "1")
            {
                var r = ed.GetPoint(new PromptPointOptions("\nChọn ĐIỂM ĐẦU chia trên mặt tiền <Enter = đầu cạnh gần chỗ click>: ") { AllowNone = true });
                if (r.Status == PromptStatus.OK) sp = r.Value;
                else if (r.Status != PromptStatus.None) return false;
            }

            count = 0; lots = 0; ncx = 0; nclr = 0;
            double? rem1 = null, rem2 = null;
            if (sp != null)
            {
                var spRaw = Ucs2W(sp.Value);
                var spOn = Closest(spRaw);
                double sd = DistAtPoint(spOn) ?? sDist;
                var inr = Inr(sd, sDist - 1e-6, eDist + 1e-6);
                // click trong vùng góc vát / bo -> điểm đầu = đúng góc giao (không lệch theo chỗ click)
                if (snapS > 0 && D2(spRaw, pStart) <= snapS) sd = sDist;
                else if (snapE > 0 && D2(spRaw, pEnd) <= snapE) sd = eDist;
                else if (inr != null) sd = inr.Value;
                else
                {
                    // điểm đầu nằm ở cạnh khác -> lấy cạnh liền mạch chứa điểm đầu
                    tg = EdgeAt(sd); sDist = tg[0]; eDist = tg[1];
                    sd = Inr(sd, sDist - 1e-6, eDist + 1e-6) ?? sd;
                    pStart = Pt(sDist); pEnd = Pt(eDist);
                    refS = refE = null; snapS = snapE = 0;
                }
                spOn = Pt(sd);
                // điểm đầu ở góc vát / bo -> lô đầu đo từ đầu đoạn vát trên cạnh bên
                var refAt = Math.Abs(sd - sDist) < 1e-3 ? refS : Math.Abs(sd - eDist) < 1e-3 ? refE : null;
                // không nhận ra góc vát nhưng điểm 1 click đúng đỉnh gấp (đầu vát) -> lô đầu đo từ chính điểm đó
                if (refAt == null) refAt = CornerVertex(spRaw);

                var po = new PromptPointOptions("\nClick ĐIỂM CUỐI mặt tiền (đi qua góc gấp được) [2Phia] <Enter = hết cạnh liền mạch>: ")
                { AllowNone = true, UseBasePoint = true, BasePoint = W2Ucs(spOn) };
                po.Keywords.Add("2Phia");
                var rd = ed.GetPoint(po);
                if (rd.Status == PromptStatus.Keyword)
                {
                    firstRef = null;
                    rem1 = RunDir(sd, eDist, spOn, pEnd, 1.0);
                    rem2 = RunDir(sd, sDist, spOn, pStart, -1.0);
                }
                else if (rd.Status == PromptStatus.None)
                {
                    firstRef = refAt;
                    if (eDist - sd >= sd - sDist) rem1 = RunDir(sd, eDist, spOn, pEnd, 1.0);
                    else rem1 = RunDir(sd, sDist, spOn, pStart, -1.0);
                }
                else if (rd.Status == PromptStatus.OK && sVat == "1" && c is Polyline src0
                         && Refit(src0, spRaw, Ucs2W(rd.Value), out var rsd, out var red, out var rref))
                {
                    // mặt tiền + góc vát xác định lại theo đoạn giữa điểm 1 và điểm 2 (không theo cạnh click ban đầu)
                    if (Math.Abs(red - rsd) < w) Msg("\nĐoạn từ điểm đầu đến điểm cuối ngắn hơn B - bỏ qua.");
                    else
                    {
                        firstRef = rref;
                        rem1 = RunDir(rsd, red, Pt(rsd), Pt(red), red > rsd ? 1.0 : -1.0);
                    }
                }
                else if (rd.Status == PromptStatus.OK)
                {
                    var epRaw = Ucs2W(rd.Value);
                    var epOn = Closest(epRaw);
                    double? edd = DistAtPoint(epOn);
                    bool snapped = false;
                    // click trong vùng góc vát / bo -> điểm cuối = đúng góc giao
                    if (snapE > 0 && D2(epRaw, pEnd) <= snapE && Math.Abs(sd - eDist) > 1e-6) { edd = eDist; snapped = true; }
                    else if (snapS > 0 && D2(epRaw, pStart) <= snapS && Math.Abs(sd - sDist) > 1e-6) { edd = sDist; snapped = true; }
                    // đường kín -> đi theo chiều NGẮN HƠN
                    if (edd != null && closedP && !snapped)
                    {
                        double fwd = (edd.Value - sd) % clen;
                        if (fwd < 0.0) fwd += clen;
                        double bwd = clen - fwd;
                        edd = fwd <= bwd ? sd + fwd : sd - bwd;
                    }
                    if (edd == null || Math.Abs(edd.Value - sd) < w)
                        Msg("\nĐoạn từ điểm đầu đến điểm cuối ngắn hơn B - bỏ qua.");
                    else
                    {
                        epOn = Pt(edd.Value);
                        firstRef = refAt;
                        rem1 = RunDir(sd, edd.Value, spOn, epOn, edd.Value > sd ? 1.0 : -1.0);
                    }
                }
                else return false;
            }
            else
            {
                if (clickPt.DistanceTo(pEnd) < clickPt.DistanceTo(pStart))
                { firstRef = refE; rem1 = RunDir(eDist, sDist, pEnd, pStart, -1.0); }
                else
                { firstRef = refS; rem1 = RunDir(sDist, eDist, pStart, pEnd, 1.0); }
            }

            double r1v = rem1 ?? 0.0;
            string msgRem = "lô cuối còn dư " + Rtos(r1v, 2);
            if (rem2 != null) msgRem = "dư 2 đầu: " + Rtos(r1v, 2) + " / " + Rtos(rem2.Value, 2);
            Msg("\n-> Đã vẽ " + count + " vạch, " + lots + " lô"
                + (ncx > 0 ? ", " + ncx + " khoảng cây xanh" : "")
                + ", B = " + Rtos(w, 2) + " (khoảng cách chim bay giữa điểm giao)"
                + ", " + msgRem + "."
                + (nclr > 0 ? " Đã xóa " + nclr + " vạch cũ." : ""));
            return true;
        }

        // ---------- GÓC KHU ĐẤT CÓ VÁT / BO (bổ sung ngoài LISP) ----------
        // Mặt tiền = chuỗi đoạn liền mạch chứa chỗ click, DỪNG ở góc gấp >= 35° hoặc ở ĐOẠN GÓC:
        //   đoạn vát = đoạn thẳng ngắn (< 35% đoạn mặt tiền kề) gấp >= 8° ; đoạn bo = cung ngắn (< 35%) quay >= 10°
        //   (cung bo tiếp tuyến cạnh nên CL cũ coi là liền mạch và chia vòng qua góc)
        // Góc giao = giao đường mặt tiền kéo dài với cạnh bên kéo dài -> lô góc đo mặt tiền từ góc giao (chưa vát / chưa bo).
        // Trả về bản sao polyline (không vào bản vẽ) đã thay đoạn góc bằng góc giao, 2 đầu mặt tiền, mô tả.
        (Polyline pl, double s, double e, string info)? Unchamfer(Polyline src, double clickPar)
        {
            int n = src.NumberOfVertices;
            if (n < 4 || !src.Closed) return null;
            int M(int i) { int m = i % n; return m < 0 ? m + n : m; }
            Point2d P(int i) => src.GetPoint2dAt(M(i));
            bool Straight(int i) => Math.Abs(src.GetBulgeAt(M(i))) < 1e-9;
            double total = src.GetDistanceAtParameter(src.EndParam);
            double SegLen(int i)
            {
                int k = M(i);
                double d0 = src.GetDistanceAtParameter(k), d1 = k + 1 >= n ? total : src.GetDistanceAtParameter(k + 1);
                return d1 - d0;
            }
            Vector2d Dir(double par)
            {
                var v = src.GetFirstDerivative(par);
                var d = new Vector2d(v.X, v.Y);
                return d.Length < 1e-12 ? d : d / d.Length;
            }
            Vector2d TS(int i) => Dir(M(i) + 1e-6);              // tiếp tuyến đầu đoạn i
            Vector2d TE(int i) => Dir(M(i) + 1 - 1e-6);          // tiếp tuyến cuối đoạn i
            double TurnAt(int v)                                  // góc gấp tại đỉnh v (giữa đoạn v-1 và đoạn v), độ
            {
                var a = TE(v - 1); var b = TS(v);
                if (a.Length < 1e-9 || b.Length < 1e-9) return 180;
                return a.GetAngleTo(b) * 180 / Math.PI;
            }
            double Sweep(int i) => Math.Abs(4 * Math.Atan(src.GetBulgeAt(M(i)))) * 180 / Math.PI;
            // đoạn seg là đoạn góc (vát / bo) cạnh đoạn mặt tiền nb
            int Piece(int seg, int nb)
            {
                // đoạn góc: ngắn hơn 35% mặt tiền, hoặc là vát / bo nút giao thường gặp (<= 12m, vát 6-7m dài ~9-10m)
                double ls = SegLen(seg), ln = SegLen(nb);
                if (!(ls < 0.35 * ln || ls <= 12 && ls < 0.8 * ln)) return 0;
                if (Straight(seg)) return TurnAt(M(seg) == M(nb + 1) ? seg : nb) >= 8 ? 1 : 0;   // 1 = vát
                return Sweep(seg) >= 10 ? 2 : 0;                                                     // 2 = bo
            }

            int k0 = M((int)Math.Floor(Math.Min(clickPar, n - 1e-9)));
            int a = k0, b = k0, cnt = 1;
            while (cnt < n && TurnAt(b + 1) < 35 && Piece(b + 1, b) == 0) { b = M(b + 1); cnt++; }
            while (cnt < n && TurnAt(a) < 35 && Piece(a - 1, a) == 0) { a = M(a - 1); cnt++; }
            if (cnt >= n - 2) return null;
            int kS = Piece(a - 1, a), kE = Piece(b + 1, b);
            if (kS == 0 && kE == 0) return null;          // không có đoạn góc -> chia như CL cũ

            // f0 = đầu mặt tiền, df = hướng đi VÀO mặt tiền; c1 = đầu cạnh bên (cuối đoạn góc), de = hướng đi dọc cạnh bên ra xa
            Point2d? Corner(Point2d f0, Vector2d df, double lf, Point2d c1, Vector2d de, double le)
            {
                double lc = (c1 - f0).Length;
                if (df.Length < 1e-9 || de.Length < 1e-9 || lc < 1e-9) return null;
                double ang = Math.Acos(Math.Max(-1, Math.Min(1, df.DotProduct(de))));
                if (ang < 20 * Math.PI / 180 || ang > 160 * Math.PI / 180) return null;   // không phải góc
                double cr = df.X * de.Y - df.Y * de.X;
                if (Math.Abs(cr) < 1e-9) return null;
                // f0 - t*df = c1 - u*de
                var r = c1 - f0;
                double t = -(r.X * de.Y - r.Y * de.X) / cr, u = -(r.X * df.Y - r.Y * df.X) / cr;
                if (t <= 1e-6 || u <= 1e-6) return null;                  // góc giao phải nằm "sau" đoạn góc
                // đoạn góc phải ngắn hơn mặt tiền, cạnh bên; khoảng lùi tới góc giao <= max(B, 12m)
                // (vát chỉ giới 6-7m theo bảng ODA thường dài hơn bề rộng lô B)
                if (t >= Math.Max(0.95 * w, 12) || t >= lf || lc >= le) return null;
                return f0 - df * t;
            }

            Point2d? vs = null, ve = null;
            int sideS = M(a - 2), sideE = M(b + 2);
            if (kS > 0 && Straight(a) && Straight(sideS) && M(a - 1) != M(b + 1) && sideS != M(b + 1) && sideS != b)
                vs = Corner(P(a), (P(a + 1) - P(a)).GetNormal(), SegLen(a), P(a - 1), (P(a - 2) - P(a - 1)).GetNormal(), SegLen(sideS));
            if (kE > 0 && Straight(b) && Straight(sideE) && M(b + 2) != M(a - 1) && M(b + 2) != M(a) && sideE != M(a - 1) && sideE != a)
                ve = Corner(P(b + 1), (P(b) - P(b + 1)).GetNormal(), SegLen(b), P(b + 2), (P(b + 3) - P(b + 2)).GetNormal(), SegLen(sideE));

            var drop = new HashSet<int>();
            if (vs != null) drop.Add(M(a - 1));
            if (ve != null) { if (drop.Contains(M(b + 2))) ve = null; else drop.Add(M(b + 2)); }
            int iS = M(a), iE = M(b + 1);
            var pl = new Polyline();
            int k = 0;
            for (int i = 0; i < n; i++)
            {
                if (drop.Contains(i)) continue;
                var p = i == iS && vs != null ? vs.Value : i == iE && ve != null ? ve.Value : src.GetPoint2dAt(i);
                double bg = i == iE && ve != null ? 0.0 : src.GetBulgeAt(i);   // đỉnh cuối mặt tiền -> nối thẳng sang cạnh bên
                pl.AddVertexAt(k++, p, bg, 0, 0);
            }
            pl.Closed = true;
            pl.Elevation = src.Elevation;
            pl.Normal = src.Normal;
            double s, e, z = src.Elevation;
            try
            {
                var ps = vs != null ? new Point3d(vs.Value.X, vs.Value.Y, z) : new Point3d(P(iS).X, P(iS).Y, z);
                var pe = ve != null ? new Point3d(ve.Value.X, ve.Value.Y, z) : new Point3d(P(iE).X, P(iE).Y, z);
                s = pl.GetDistAtPoint(pl.GetClosestPointTo(ps, false));
                e = pl.GetDistAtPoint(pl.GetClosestPointTo(pe, false));
            }
            catch { pl.Dispose(); return null; }
            double len = pl.GetDistanceAtParameter(pl.EndParam);
            if (e <= s + 1e-9) e += len;      // mặt tiền đi qua điểm đầu polyline
            string Kind(int kk) => kk == 1 ? "vát" : "bo";
            string End(int kk, Point2d? v) => kk == 0 ? "góc thường" : Kind(kk) + (v != null ? " -> đo từ góc giao" : " (đoạn góc dài hơn B -> đo từ đầu cạnh)");
            // vùng góc: click điểm đầu / cuối trong bán kính này quanh góc giao -> bắt đúng góc giao
            snapS = vs != null ? Math.Max((P(a) - vs.Value).Length, (P(a - 1) - vs.Value).Length) + 1.0 : 0;
            snapE = ve != null ? Math.Max((P(b + 1) - ve.Value).Length, (P(b + 2) - ve.Value).Length) + 1.0 : 0;
            // đầu đoạn vát / bo nằm trên CẠNH BÊN: lô góc đo bề rộng (vuông góc vạch chia) từ điểm này
            refS = vs != null ? new Point3d(P(a - 1).X, P(a - 1).Y, z) : (Point3d?)null;
            refE = ve != null ? new Point3d(P(b + 2).X, P(b + 2).Y, z) : (Point3d?)null;
            return (pl, s, e, "đầu 1 " + End(kS, vs) + "; đầu 2 " + End(kE, ve) + ".");
        }

        // ======================= LỆNH CLZ =======================
        // chỉ vẽ nét zigzag đếm lô (song lập) trên các lô ĐÃ CHIA SẴN

        // ca1-near-d
        double? NearD(Point3d p, double tol)
        {
            var c = Closest(p);
            return D2(c, p) < tol ? DistAtPoint(c) : null;
        }

        // ca1-clear-zz
        int ClearZz(double lo, double hi, double tol)
        {
            int n = 0;
            foreach (var e in LayoutEnts().OfType<Polyline>().ToList())
            {
                if (!e.Layer.Equals("CA1_SL", StringComparison.OrdinalIgnoreCase)) continue;
                bool hit = false;
                for (int i = 0; i < e.NumberOfVertices && !hit; i++)
                {
                    var v = e.GetPoint2dAt(i);
                    var p = new Point3d(v.X, v.Y, 0.0);
                    var c = Closest(p);
                    if (c.DistanceTo(p) < tol && Inr(DistAtPoint(c), lo + 1e-3, hi - 1e-3) != null) hit = true;
                }
                if (hit && Erase(e)) n++;
            }
            return n;
        }

        // CLZ cũ (click cạnh mặt tiền + điểm đầu / cuối) -> giữ tên CLZM; CLZ giờ = quét nét chia lô (CLQ)
        [CommandMethod("CLZM")]
        public void Clz()
        {
            var doc = AcApp.DocumentManager.MdiActiveDocument;
            db = doc.Database; ed = doc.Editor;
            try { RunClz(); }
            catch (System.Exception ex) { ed.WriteMessage("\nLỗi: " + ex.Message); }
        }

        void RunClz()
        {
            fixV = null;
            const double tol = 0.01;
            LoadDashed(db);
            using (tr = db.TransactionManager.StartTransaction())
            {
                EnsureLayer("CA1_SL", 7, "DASHED");
                tr.Commit();
            }
            while (true)
            {
                var sel = ed.GetEntity(new PromptEntityOptions("\n[CLZM] Click cạnh mặt tiền của đường bao (Enter để thoát): ") { AllowNone = true });
                if (sel.Status != PromptStatus.OK) break;
                var pickPt = Ucs2W(sel.PickedPoint);
                using (tr = db.TransactionManager.StartTransaction())
                {
                    if (!(tr.GetObject(sel.ObjectId, OpenMode.ForRead) is Curve c))
                    {
                        Msg("\nĐối tượng không phải đường bao!");
                        tr.Commit();
                        continue;
                    }
                    spc = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
                    layoutBtr = CurrentLayoutBtr();
                    Prepare(c);
                    orient = Orient();
                    var clickPt = Closest(pickPt);
                    var tg = EdgeRange(ParamAtPoint(clickPt) ?? obj.StartParam);
                    double sDist = tg[0], eDist = tg[1];

                    // --- đoạn cần đánh dấu d0 -> d1 ---
                    double d0, d1;
                    var rs = ed.GetPoint(new PromptPointOptions("\nChọn ĐIỂM ĐẦU dãy lô (lô đầu tiên của cặp) <Enter = cả cạnh, từ đầu gần chỗ click>: ") { AllowNone = true });
                    if (rs.Status == PromptStatus.OK)
                    {
                        double sd = DistAtPoint(Closest(Ucs2W(rs.Value))) ?? sDist;
                        var inr = Inr(sd, sDist - 1e-6, eDist + 1e-6);
                        if (inr != null) sd = inr.Value;
                        else
                        {
                            tg = EdgeAt(sd); sDist = tg[0]; eDist = tg[1];
                            sd = Inr(sd, sDist - 1e-6, eDist + 1e-6) ?? sd;
                        }
                        var rd = ed.GetPoint(new PromptPointOptions("\nClick ĐIỂM CUỐI dãy lô (qua góc gấp được) <Enter = hết cạnh phía dài hơn>: ")
                        { AllowNone = true, UseBasePoint = true, BasePoint = W2Ucs(Pt(sd)) });
                        if (rd.Status == PromptStatus.OK)
                        {
                            double edd = DistAtPoint(Closest(Ucs2W(rd.Value))) ?? sd;
                            if (closedP)
                            {
                                double fwd = (edd - sd) % clen;
                                if (fwd < 0.0) fwd += clen;
                                double bwd = clen - fwd;
                                edd = fwd <= bwd ? sd + fwd : sd - bwd;
                            }
                            d0 = sd; d1 = edd;
                        }
                        else if (rd.Status == PromptStatus.None)
                        { d0 = sd; d1 = eDist - sd >= sd - sDist ? eDist : sDist; }
                        else { tr.Abort(); return; }
                    }
                    else if (rs.Status == PromptStatus.None)
                    {
                        if (clickPt.DistanceTo(Pt(eDist)) < clickPt.DistanceTo(Pt(sDist))) { d0 = eDist; d1 = sDist; }
                        else { d0 = sDist; d1 = eDist; }
                    }
                    else { tr.Abort(); return; }

                    ZzRange(d0, d1, tol);
                    tr.Commit();
                }
            }
        }

        // CLZ: vẽ lại zigzag trên đoạn d0 -> d1 của đường bao obj (lô đầu tại d0)
        void ZzRange(double d0, double d1, double tol)
        {
                    if (Math.Abs(d1 - d0) < tol) Msg("\nĐoạn quá ngắn - bỏ qua.");
                    else
                    {
                        double dir = d1 > d0 ? 1.0 : -1.0, lo = Math.Min(d0, d1), hi = Math.Max(d0, d1);
                        // --- tìm vạch chia có sẵn: (d mặt-tiền mặt-sau) ---
                        var recs = new List<(double d, Point3d f, Point3d? b)>();
                        foreach (var e in LayoutEnts().OfType<Line>().ToList())
                        {
                            if (e.ObjectId == obj.ObjectId) continue;
                            var p = e.StartPoint; var q = e.EndPoint;
                            double? dpp, dqq, ff;
                            if ((dpp = NearD(p, tol)) != null && (dqq = NearD(q, tol)) != null && p.DistanceTo(q) > tol
                                && NearD(new Point3d(0.5 * (p.X + q.X), 0.5 * (p.Y + q.Y), 0.5 * (p.Z + q.Z)), 1e-3) == null)
                            {
                                if ((ff = Inr(dpp, lo - tol, hi + tol)) != null) recs.Add((ff.Value, p, q));
                                else if ((ff = Inr(dqq, lo - tol, hi + tol)) != null) recs.Add((ff.Value, q, p));
                            }
                        }
                        recs = recs.OrderBy(r => dir * r.d).ToList();
                        // bỏ vạch trùng nhau
                        var uniq = new List<(double d, Point3d f, Point3d? b)>();
                        foreach (var r in recs)
                            if (uniq.Count == 0 || Math.Abs(r.d - uniq[uniq.Count - 1].d) > tol) uniq.Add(r);
                        recs = uniq;
                        // biên đầu / cuối đoạn nếu chưa có vạch (thường là góc khu đất)
                        if (recs.Count == 0 || Math.Abs(recs[0].d - d0) > tol)
                            recs.Insert(0, (d0, Pt(d0), Back2(d0, d0 + dir * 0.01)));
                        if (Math.Abs(recs[recs.Count - 1].d - d1) > tol)
                            recs.Add((d1, Pt(d1), Back2(d1, d1 - dir * 0.01)));
                        // mặt sau không xác định -> lấy theo mặt tiền
                        var bnds = recs.Select(r => (r.f, (Point3d?)(r.b ?? r.f))).ToList();
                        int nlot = bnds.Count - 1;
                        if (nlot < 2) Msg("\nĐoạn này chưa có đủ 2 lô (không tìm thấy vạch chia) - bỏ qua.");
                        else
                        {
                            w = (hi - lo) / nlot;
                            int nc = ClearZz(lo, hi, 2.0 * w);
                            ZzFlush(bnds);
                            Msg("\n-> Dãy có " + nlot + " lô = " + (nlot / 2) + " cặp song lập"
                                + (nlot % 2 == 1 ? " + 1 LÔ LẺ (lô cuối không có cặp)" : "")
                                + (nc > 0 ? ". Đã xóa " + nc + " nét zigzag cũ." : "."));
                        }
                    }
        }

        // vạch chia có sẵn trên đường bao obj: LINE có 2 đầu nằm trên đường bao, điểm giữa không nằm trên nó
        bool IsVach(Line e, double tol, out double dp, out double dq)
        {
            dp = dq = 0;
            if (e.ObjectId == obj.ObjectId) return false;
            var p = e.StartPoint; var q = e.EndPoint;
            double? a, b;
            if ((a = NearD(p, tol)) == null || (b = NearD(q, tol)) == null || p.DistanceTo(q) <= tol) return false;
            if (NearD(new Point3d(0.5 * (p.X + q.X), 0.5 * (p.Y + q.Y), 0.5 * (p.Z + q.Z)), 1e-3) != null) return false;
            dp = a.Value; dq = b.Value;
            return true;
        }

        // ======================= LỆNH CLQ =======================
        // QUÉT các nét chia lô của dãy song lập -> tự tìm đường bao, dãy lô, xóa zigzag cũ và vẽ lại
        [CommandMethod("CLZ", CommandFlags.Modal | CommandFlags.UsePickSet)]
        public void Clz2() => Clq();

        [CommandMethod("CLQ", CommandFlags.Modal | CommandFlags.UsePickSet)]
        public void Clq()
        {
            var doc = AcApp.DocumentManager.MdiActiveDocument;
            db = doc.Database; ed = doc.Editor;
            try { RunClq(); }
            catch (System.Exception ex) { ed.WriteMessage("\nLỗi: " + ex.Message); }
        }

        // điểm bấm đầu tiên của lần chọn (góc đầu khung quét / điểm click), WCS; không có = null
        static Point3d? FirstPick(SelectionSet ss)
        {
            foreach (SelectedObject so in ss)
            {
                if (so == null) continue;
                try
                {
                    if (so is PickPointSelectedObject pp) return pp.PickPoint.PointOnLine;
                    if (so is CrossingOrWindowSelectedObject cw)
                    {
                        var d = cw.GetPickPoints();
                        if (d != null && d.Length > 0) return d[0].PointOnLine;
                    }
                }
                catch { }
            }
            return null;
        }

        // lô SONG LẬP (nhóm 2) theo bộ phân loại TKL (thông số TKL đang lưu, chế độ tự bo lô); null = không bo được lô
        List<List<Tkl.P2>> SlLots(ObjectId[] ids)
        {
            try
            {
                var cfg = Tkl.TklSettings.Current.Clone();
                cfg.Mode = 0;
                cfg.Xls = false;
                // như TKL: bỏ nét bo lô / chữ của TKL, nét zigzag, kích thước CL
                string lay = string.IsNullOrWhiteSpace(cfg.Lay) ? "LO_DAT" : cfg.Lay;
                var skip = new HashSet<string>(new[] { lay, lay + "_TEXT", "CA1_SL", "CA1_KT" }, StringComparer.OrdinalIgnoreCase);
                ids = ids.Where(id => !skip.Contains(((Entity)tr.GetObject(id, OpenMode.ForRead)).Layer)).ToArray();
                if (ids.Length == 0) return null;
                var run = new Tkl.TklRun(AcApp.DocumentManager.MdiActiveDocument, cfg) { Ids = ids, ClassifyOnly = true, Quiet = true };
                run.Run();
                if (run.Out == null || run.Types == null) return null;
                return run.Out.Where(o => run.Types[o.pos].Group == 2).Select(o => o.pts).ToList();
            }
            catch { return null; }
        }

        void RunClq()
        {
            bool first = true;
            fixV = null;
            const double tol = 0.01;
            LoadDashed(db);
            using (tr = db.TransactionManager.StartTransaction())
            {
                EnsureLayer("CA1_SL", 7, "DASHED");
                tr.Commit();
            }
            while (true)
            {
                // chọn như lệnh CAD thường (click, quét trái/phải, F, WP, CP...); đã chọn sẵn trước khi gõ lệnh thì dùng luôn
                var sel = first ? ed.SelectImplied() : null;
                if (sel == null || sel.Status != PromptStatus.OK)
                {
                    if (first) ed.SetImpliedSelection(new ObjectId[0]);
                    sel = ed.GetSelection(new PromptSelectionOptions { MessageForAdding = "\n[CLZ] Quét chọn khu lô (nét bao + nét chia) - tự nhận lô SONG LẬP như TKL <thoát>: " },
                        new SelectionFilter(new[] { new TypedValue(0, "LINE,LWPOLYLINE,POLYLINE,ARC,SPLINE") }));
                }
                first = false;
                if (sel.Status != PromptStatus.OK) break;
                var p1w = FirstPick(sel.Value);
                using (tr = db.TransactionManager.StartTransaction())
                {
                    spc = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
                    layoutBtr = CurrentLayoutBtr();
                    var lines = sel.Value.GetObjectIds().Select(id => tr.GetObject(id, OpenMode.ForRead)).OfType<Line>()
                        .Where(l => !l.Layer.Equals("CA1_SL", StringComparison.OrdinalIgnoreCase)).ToList();
                    // đường bao: đường cong (không phải LINE) mà nhiều nét quét được có 2 đầu nằm trên nó nhất
                    var cands = new List<(Curve c, List<Line> ls)>();
                    foreach (var e in LayoutEnts().OfType<Curve>().ToList())
                    {
                        if (e is Line || e.Layer.Equals("CA1_SL", StringComparison.OrdinalIgnoreCase) || e.Layer.Equals("CA1_KT", StringComparison.OrdinalIgnoreCase)) continue;
                        Extents3d ex;
                        try { ex = e.GeometricExtents; } catch { continue; }
                        bool InEx(Point3d p) => p.X >= ex.MinPoint.X - tol && p.X <= ex.MaxPoint.X + tol && p.Y >= ex.MinPoint.Y - tol && p.Y <= ex.MaxPoint.Y + tol;
                        var on = lines.Where(l => InEx(l.StartPoint) && InEx(l.EndPoint)).ToList();
                        if (on.Count == 0) continue;
                        Prepare(e);
                        on = on.Where(l => IsVach(l, tol, out _, out _)).ToList();
                        if (on.Count > 0) cands.Add((e, on));
                    }
                    // nhận diện lô SONG LẬP bằng bộ phân loại của TKL (bo lô ảo, không vẽ gì)
                    var sl = SlLots(sel.Value.GetObjectIds().Concat(cands.Select(x => x.c.ObjectId)).Distinct().ToArray());
                    bool InSl(Point3d p) => sl == null || sl.Any(pg => Tkl.G.Inside(new Tkl.P2(p.X, p.Y), pg));
                    if (sl != null)
                    {
                        if (sl.Count == 0) { Msg("\nKhông có lô SONG LẬP nào trong vùng chọn (theo cách nhận diện của TKL)."); tr.Commit(); continue; }
                        // chỉ giữ nét chia nằm sát lô song lập (1 trong 2 bên nét là lô SL)
                        bool Near(Line l)
                        {
                            var m = new Point3d(0.5 * (l.StartPoint.X + l.EndPoint.X), 0.5 * (l.StartPoint.Y + l.EndPoint.Y), 0);
                            var u = (l.EndPoint - l.StartPoint).GetNormal();
                            var nv = new Vector3d(-u.Y, u.X, 0) * 0.05;
                            return InSl(m + nv) || InSl(m - nv);
                        }
                        cands = cands.Select(x => (x.c, x.ls.Where(Near).ToList())).Where(x => x.Item2.Count > 0).ToList();
                    }
                    else Msg("\n(Không bo được lô để nhận diện song lập - vẽ zigzag cho cả dãy đã chọn.)");
                    var used = new HashSet<ObjectId>();
                    int rows = 0;
                    foreach (var cd in cands.OrderByDescending(x => x.ls.Count))
                    {
                        var ls = cd.ls.Where(l => !used.Contains(l.ObjectId)).ToList();
                        if (ls.Count == 0) continue;
                        foreach (var l in ls) used.Add(l.ObjectId);
                        Prepare(cd.c);
                        orient = Orient();
                        // vạch chia (cả vạch không quét) trên đường bao này
                        var all = new List<(double dp, double dq, Point3d p, Point3d q)>();
                        foreach (var e in LayoutEnts().OfType<Line>().ToList())
                            if (!e.Layer.Equals("CA1_SL", StringComparison.OrdinalIgnoreCase) && IsVach(e, tol, out var a, out var b)) all.Add((a, b, e.StartPoint, e.EndPoint));
                        var mine = new List<(double dp, double dq, Point3d p, Point3d q)>();
                        foreach (var l in ls) if (IsVach(l, tol, out var a, out var b)) mine.Add((a, b, l.StartPoint, l.EndPoint));
                        // chia theo cạnh mặt tiền: mỗi lượt lấy cạnh có nhiều đầu vạch nhất
                        while (mine.Count > 0)
                        {
                            double Key(double d) { double s = EdgeAt(d)[0] % clen; if (s < 0) s += clen; return Math.Round(s, 3); }
                            var cnt = new Dictionary<double, int>();
                            foreach (var m in mine)
                                foreach (var k in new[] { Key(m.dp), Key(m.dq) }.Distinct())
                                    cnt[k] = (cnt.TryGetValue(k, out var v) ? v : 0) + 1;
                            int best = cnt.Values.Max();
                            // hòa: lấy cạnh chứa đầu vạch gần điểm quét 1
                            double ka = mine.SelectMany(m => new[] { (m.dp, m.p), (m.dq, m.q) })
                                .Where(t => cnt[Key(t.Item1)] == best).OrderBy(t => p1w == null ? 0 : D2(t.Item2, p1w.Value)).Select(t => Key(t.Item1)).First();
                            var rng = EdgeAt(mine.Select(m => Key(m.dp) == ka ? m.dp : m.dq).First());
                            double eLo = rng[0], eHi = rng[1];
                            var fs = new List<double>();
                            foreach (var m in mine.ToList())
                            {
                                double? f = Key(m.dp) == ka ? Inr(m.dp, eLo - tol, eHi + tol) : Key(m.dq) == ka ? Inr(m.dq, eLo - tol, eHi + tol) : null;
                                if (f == null) continue;
                                fs.Add(f.Value);
                                mine.Remove(m);
                            }
                            if (fs.Count == 0) break;
                            double lo = fs.Min(), hi = fs.Max();
                            // mọi vạch chia trên cạnh này (kể cả vạch không chọn) + 2 đầu cạnh: (d mặt tiền, điểm mặt tiền, điểm mặt sau)
                            var pos = new List<(double d, Point3d f, Point3d b)>();
                            foreach (var t in all)
                            {
                                double? f = Inr(t.dp, eLo - tol, eHi + tol);
                                if (f != null) { pos.Add((f.Value, t.p, t.q)); continue; }
                                f = Inr(t.dq, eLo - tol, eHi + tol);
                                if (f != null) pos.Add((f.Value, t.q, t.p));
                            }
                            pos = pos.Where(x => x.d > eLo + tol && x.d < eHi - tol).ToList();
                            pos.Add((eLo, Pt(eLo), Back2(eLo, eLo + 0.01) ?? Pt(eLo)));
                            pos.Add((eHi, Pt(eHi), Back2(eHi, eHi - 0.01) ?? Pt(eHi)));
                            pos = pos.OrderBy(x => x.d).ToList();
                            var up = new List<(double d, Point3d f, Point3d b)>();
                            foreach (var x in pos) if (up.Count == 0 || x.d - up[up.Count - 1].d > tol) up.Add(x);
                            // các khoảng lô liền nhau là SONG LẬP -> 1 đoạn zigzag. Không nhận diện được: như cũ
                            // (từ vạch chọn đầu đến cuối, lô góc thuộc dãy nếu không còn vạch nào tới đầu cạnh)
                            var runs = new List<(double a, double b)>();
                            if (sl == null)
                            {
                                if (!up.Any(x => x.d > eLo + tol && x.d < lo - tol)) lo = eLo;
                                if (!up.Any(x => x.d < eHi - tol && x.d > hi + tol)) hi = eHi;
                                runs.Add((lo, hi));
                            }
                            else
                            {
                                double? rs = null;
                                for (int k = 0; k + 1 < up.Count; k++)
                                {
                                    var A = up[k]; var B = up[k + 1];
                                    var c = new Point3d((A.f.X + A.b.X + B.f.X + B.b.X) / 4, (A.f.Y + A.b.Y + B.f.Y + B.b.Y) / 4, 0);
                                    if (InSl(c)) { if (rs == null) rs = A.d; }
                                    else if (rs != null) { runs.Add((rs.Value, A.d)); rs = null; }
                                }
                                if (rs != null) runs.Add((rs.Value, up[up.Count - 1].d));
                                // chỉ đoạn có nét chia đã chọn
                                runs = runs.Where(r => fs.Any(f => f >= r.a - tol && f <= r.b + tol)).ToList();
                            }
                            foreach (var (ra, rb) in runs)
                            {
                                // lô đầu = đầu gần điểm bấm đầu tiên
                                bool fromLo = p1w == null || D2(Pt(ra), p1w.Value) <= D2(Pt(rb), p1w.Value);
                                ZzRange(fromLo ? ra : rb, fromLo ? rb : ra, tol);
                                rows++;
                            }
                        }
                    }
                    if (rows == 0) Msg("\nKhông tìm thấy đường bao chứa 2 đầu các nét chia lô đã quét.");
                    tr.Commit();
                }
            }
        }
    }

    // Hộp thoại CL (giống DCL "Chia Lo Thang & Cong - [CA1 v21]")
    internal sealed class ClForm : Form
    {
        const string CurLay = "(layer hiện hành)";

        public ClForm(List<string> layers)
        {
            FormKit.Setup(this, "Chia Lô Thẳng & Cong - [CA1 v21]");
            var root = new TableLayoutPanel { ColumnCount = 1, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink };

            // --- Thông số chia lô ---
            var g = FormKit.Grid();
            var tW = FormKit.Row(g, "Khoảng cách mặt tiền (B):", ClCommand.sWidth, 90);
            FormKit.Note(g, "(B = khoảng cách chim bay giữa 2 điểm giao trên mặt tiền)");
            var tB1 = FormKit.Row(g, "Mặt tiền LÔ ĐẦU TIÊN (B1, để trống = như B):", ClCommand.sB1, 90);

            var dirBox = new GroupBox { Text = "Hướng vạch chia:", AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(6) };
            var dirP = new FlowLayoutPanel { FlowDirection = System.Windows.Forms.FlowDirection.TopDown, AutoSize = true, WrapContents = false, Location = new Point(8, 20) };
            var rPerp = new RadioButton { Text = "Vuông góc với mặt tiền tại điểm giao", AutoSize = true };
            var rGrp = new RadioButton { Text = "DỒN TÓP HẬU: lô chữ nhật rộng B, phần vát dồn vào 1 lô", AutoSize = true };
            var rFix = new RadioButton { Text = "Song song theo 1 hướng chọn (2 điểm)", AutoSize = true };
            var tolRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
            tolRow.Controls.Add(new Label { Text = "   Góc lệch tối đa so với vuông góc (độ):", AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 6, 3, 3) });
            var tTol = new TextBox { Text = ClCommand.sTol, Width = 50 };
            tolRow.Controls.Add(tTol);
            dirP.Controls.AddRange(new Control[] { rPerp, rGrp, rFix, tolRow });
            dirBox.Controls.Add(dirP);
            g.Controls.Add(dirBox); g.SetColumnSpan(dirBox, 2);
            (ClCommand.sDir == "fix" ? rFix : ClCommand.sDir == "grp" ? rGrp : rPerp).Checked = true;
            void DirTiles() => tTol.Enabled = rGrp.Checked;
            rPerp.CheckedChanged += (o, e) => DirTiles(); rGrp.CheckedChanged += (o, e) => DirTiles(); rFix.CheckedChanged += (o, e) => DirTiles();
            DirTiles();

            var cPick = FormKit.Check(g, "Chọn điểm đầu / điểm cuối chia (chia qua góc gấp được)", ClCommand.sPick == "1");
            var cSl = FormKit.Check(g, "SONG LẬP: số lô chẵn, vẽ nét zigzag đánh dấu từng cặp", ClCommand.sSl == "1");
            var cClr = FormKit.Check(g, "Chia lại: XÓA vạch chia cũ trên đoạn mặt tiền trước khi chia", ClCommand.sClr == "1");
            var cDim = FormKit.Check(g, "Ghi kích thước kiểm tra giữa các điểm giao", ClCommand.sDim == "1");
            var cVat = FormKit.Check(g, "Lô góc có VÁT: đo mặt tiền từ góc giao 2 cạnh (chưa vát)", ClCommand.sVat == "1");
            root.Controls.Add(FormKit.Group("Thông số chia lô", g));

            // --- Khoảng ngắt dãy lô ---
            var g2 = FormKit.Grid();
            var bkRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
            var rNone = new RadioButton { Text = "Không ngắt", AutoSize = true };
            var rLo = new RadioButton { Text = "Ngắt bằng lô", AutoSize = true };
            var rCx = new RadioButton { Text = "Ngắt bằng cây xanh", AutoSize = true };
            bkRow.Controls.AddRange(new Control[] { rNone, rLo, rCx });
            g2.Controls.Add(bkRow); g2.SetColumnSpan(bkRow, 2);
            var tL = FormKit.Row(g2, "Chiều dài dãy liền kề tối đa (L, m):", ClCommand.sL, 70);
            var tBn = FormKit.Row(g2, "Mặt tiền lô ngắt (Bn):", ClCommand.sBn, 70);
            var tG = FormKit.Row(g2, "Khoảng cách cây xanh (G):", ClCommand.sG, 70);
            var items = new[] { CurLay }.Concat(layers).ToArray();
            int li = string.IsNullOrEmpty(ClCommand.sLnLay) ? 0 : Array.FindIndex(items, x => x.Equals(ClCommand.sLnLay, StringComparison.OrdinalIgnoreCase));
            FormKit.Label(g2, "Layer nét chia giữa 2 lô ngắt:");
            var lnRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
            var cLn = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 200 };
            cLn.Items.AddRange(items);
            cLn.SelectedIndex = li < 0 ? 0 : li;
            var bPick = new Button { Text = "Chọn...", AutoSize = true, DialogResult = DialogResult.Retry };
            lnRow.Controls.Add(cLn); lnRow.Controls.Add(bPick);
            g2.Controls.Add(lnRow);
            (ClCommand.sBk == "lo" ? rLo : ClCommand.sBk == "cx" ? rCx : rNone).Checked = true;
            void BkTiles() { tL.Enabled = !rNone.Checked; tBn.Enabled = rLo.Checked; tG.Enabled = rCx.Checked; cLn.Enabled = bPick.Enabled = rLo.Checked; }
            rNone.CheckedChanged += (o, e) => BkTiles(); rLo.CheckedChanged += (o, e) => BkTiles(); rCx.CheckedChanged += (o, e) => BkTiles();
            BkTiles();
            root.Controls.Add(FormKit.Group("Khoảng ngắt dãy lô", g2));

            Action save = null;
            bPick.Click += (o, e) => save();      // giữ các ô đang nhập khi tạm đóng hộp thoại để chọn layer
            root.Controls.Add(FormKit.OkCancel(this, save = () =>
            {
                ClCommand.sWidth = tW.Text;
                ClCommand.sDir = rFix.Checked ? "fix" : rGrp.Checked ? "grp" : "perp";
                ClCommand.sTol = tTol.Text;
                ClCommand.sPick = cPick.Checked ? "1" : "0";
                ClCommand.sB1 = tB1.Text;
                ClCommand.sClr = cClr.Checked ? "1" : "0";
                ClCommand.sSl = cSl.Checked ? "1" : "0";
                ClCommand.sDim = cDim.Checked ? "1" : "0";
                ClCommand.sVat = cVat.Checked ? "1" : "0";
                ClCommand.sL = tL.Text;
                ClCommand.sBn = tBn.Text; ClCommand.sG = tG.Text;
                ClCommand.sBk = rLo.Checked ? "lo" : rCx.Checked ? "cx" : "none";
                ClCommand.sLnLay = cLn.SelectedIndex <= 0 ? "" : (string)cLn.SelectedItem;
            }));
            Controls.Add(root);
            Theme.Apply(this);
        }
    }
}
