using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using ToolQuyHoach.Common;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Application;

[assembly: CommandClass(typeof(ToolQuyHoach.Commands.RkhCommand))]

namespace ToolQuyHoach.Commands
{
    // Cài đặt RKH (lưu %APPDATA%\ToolQuyHoach\rkh.xml)
    public class RkhSettings
    {
        public bool Xuoi = true;    // chữ luôn đọc xuôi
        public bool Ne = true;      // tự né chữ đã có
        public bool VuongGoc;       // nhãn vuông góc cạnh (Shift), không = song song
    }

    // RKH (rải ký hiệu): đặt bản sao 1 block mẫu (block nhãn động: mũi tên + leader + khung chữ) song song cạnh, pick từng điểm.
    //  - chọn block mẫu -> rê chuột tới cạnh, khung nhãn (bóng) chạy theo cạnh -> click đặt
    //  - điểm chèn (chân mũi tên) nằm trên cạnh, góc xoay = hướng cạnh tại điểm đó (chữ đọc xuôi)
    //  - Alt: lật nhãn trái / phải (tham số Flip của block; vuông góc: đối xứng nhãn dọc cạnh)
    //  - Tab: đổi nhãn sang bên kia cạnh (đối xứng qua cạnh, attribute được sửa cho đọc xuôi)
    //  - Shift (nhấn rồi nhả riêng): song song <-> vuông góc cạnh (block quay 90 độ, chữ chạy ra xa cạnh, vẫn đọc xuôi)
    //  - né chữ: giữ hướng trái / phải đang chọn, thử nâng nhãn -> dời nhãn dọc cạnh (tham số điểm Position),
    //    hết chỗ mới lật sang hướng kia
    //    để nhãn không đè TEXT / MTEXT / attribute / chữ trong block, xref / chữ MLEADER, DIM / nhãn vừa đặt
    //  - rê chuột không đụng tới bản vẽ: cạnh được chia thành đoạn thẳng / cung tròn, xếp vào lưới ô vuông 1 lần lúc đầu lệnh
    public class RkhCommand
    {
        const string CurveTypes = "LINE,LWPOLYLINE,POLYLINE,ARC,CIRCLE,SPLINE,ELLIPSE";

        Document doc;
        Database db;
        Editor ed;
        RkhSettings s;
        ObjectId srcId, spaceId;
        Point3d ip0;
        double r0;
        Model model;
        bool side;      // Tab: nhãn ở bên kia cạnh
        bool flipR;     // Alt: nhãn lật (Flip) trái / phải
        HashSet<ObjectId> hidden;

        // chữ đã có: chỉ mục khung bao + khung chữ chi tiết (tính khi cần)
        List<ObRef> obsIdx;
        readonly Dictionary<ObjectId, List<Ob>> obsCache = new Dictionary<ObjectId, List<Ob>>();
        // chữ trong định nghĩa block (tọa độ block) / block có chữ không
        readonly Dictionary<ObjectId, List<Ob>> defObs = new Dictionary<ObjectId, List<Ob>>();
        readonly Dictionary<ObjectId, bool> defHasText = new Dictionary<ObjectId, bool>();

        // nhãn vừa đặt + vị trí đang rê
        readonly List<Ob> extraObs = new List<Ob>();
        Target tgt;
        Choice cur;
        bool hoverErr;

        [CommandMethod("RKH", CommandFlags.Modal)]
        public void Rkh()
        {
            doc = AcApp.DocumentManager.MdiActiveDocument;
            db = doc.Database;
            ed = doc.Editor;
            s = SettingsStore.Load<RkhSettings>("rkh");
            try
            {
                side = false;
                flipR = false;
                model = null;
                obsIdx = null;
                hidden = null;
                obsCache.Clear();
                defObs.Clear();
                defHasText.Clear();
                extraObs.Clear();
                tgt = null;
                cur = null;
                hoverErr = false;

                var peo = new PromptEntityOptions("\nChọn block mẫu (đã chỉnh sẵn thuộc tính động, chữ, layer): ");
                peo.SetRejectMessage("\n  Đối tượng vừa chọn không phải block.");
                peo.AddAllowedClass(typeof(BlockReference), true);
                var per = ed.GetEntity(peo);
                if (per.Status != PromptStatus.OK) return;
                srcId = per.ObjectId;
                using (var tr = db.TransactionManager.StartTransaction())
                {
                    var br = (BlockReference)tr.GetObject(srcId, OpenMode.ForRead);
                    if (((LayerTableRecord)tr.GetObject(br.LayerId, OpenMode.ForRead)).IsLocked)
                    {
                        ed.WriteMessage("\nLayer của block mẫu đang khóa - mở khóa layer rồi chạy lại.");
                        return;
                    }
                    spaceId = br.OwnerId;
                    ip0 = br.Position;
                    r0 = br.Rotation;
                    hidden = HiddenLayers(tr, db);
                    try { model = BuildModel(tr, br); }
                    catch (System.Exception ex) { model = null; Log("BuildModel: " + ex); }
                    tr.Commit();
                }
                ModelMsg();
                Run();
            }
            catch (System.Exception ex)
            {
                Log(ex.ToString());
                ed.WriteMessage("\nLỗi RKH: " + ex.Message + "  (chi tiết: %APPDATA%\\ToolQuyHoach\\rkh.log)");
            }
            finally
            {
                ClearPv();
                SettingsStore.Save("rkh", s);
            }
        }

        static void Log(string m)
        {
            try
            {
                string p = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ToolQuyHoach", "rkh.log");
                System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(p));
                if (System.IO.File.Exists(p) && new System.IO.FileInfo(p).Length > 512 * 1024) System.IO.File.Delete(p);
                System.IO.File.AppendAllText(p, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss ") + m + Environment.NewLine);
            }
            catch { }
        }

        static string CK(bool b) => b ? "Có" : "Không";
        static string F(double v) => v.ToString("0.##");

        void ModelMsg()
        {
            if (model == null) { ed.WriteMessage("\nBlock mẫu không có chữ -> không né chữ được."); return; }
            var b = model.Base;
            string t = $"\nNhãn mẫu: khung chữ {F(b.X2 - b.X1)} x {F(b.Y2 - b.Y1)}, {model.Cands.Count} cách đặt để né chữ";
            if (model.Px != null) t += $" (dời nhãn bằng {model.Px}" + (model.Fl != null ? $", lật bằng {model.Fl})." : ").");
            else t += ". Block không có tham số điểm (Position) -> chỉ báo đỏ khi đè chữ, không tự dời nhãn được.";
            ed.WriteMessage(t);
        }

        // ------------------------------------------------------------------ hình học

        // Hình chữ nhật xoay (hoặc hình bình hành): 4 góc WCS (theo vòng) + khung bao
        sealed class Ob
        {
            public readonly Point2d[] P;
            public readonly double X1, Y1, X2, Y2;

            public Ob(IEnumerable<Point2d> pts)
            {
                P = pts.ToArray();
                X1 = P.Min(q => q.X); Y1 = P.Min(q => q.Y);
                X2 = P.Max(q => q.X); Y2 = P.Max(q => q.Y);
            }

            public bool BoxHit(double x1, double y1, double x2, double y2) => X1 <= x2 && x1 <= X2 && Y1 <= y2 && y1 <= Y2;

            // 2 hình chồng nhau (khung bao + trục tách SAT)
            public bool Hit(Ob b)
            {
                if (!BoxHit(b.X1, b.Y1, b.X2, b.Y2)) return false;
                foreach (var q in new[] { P, b.P })
                    foreach (var k in new[] { 1, 3 })
                    {
                        double ax = q[0].Y - q[k].Y, ay = q[k].X - q[0].X;
                        Proj(P, ax, ay, out var a1, out var a2);
                        Proj(b.P, ax, ay, out var b1, out var b2);
                        if (a2 < b1 || b2 < a1) return false;
                    }
                return true;
            }

            static void Proj(Point2d[] p, double ax, double ay, out double lo, out double hi)
            {
                lo = double.MaxValue; hi = double.MinValue;
                foreach (var q in p)
                {
                    double d = q.X * ax + q.Y * ay;
                    if (d < lo) lo = d;
                    if (d > hi) hi = d;
                }
            }
        }

        // 1 cách đặt nhãn, tọa độ cục bộ: gốc = chân mũi tên, trục x theo cạnh, trục y về phía nhãn
        sealed class Cand
        {
            public Point2d? Knee;       // điểm gập leader (tham số điểm), null = không đổi
            public object Flip;         // giá trị Flip mới, null = không đổi
            public double X1, Y1, X2, Y2;   // khung nhãn
            public double Cost;
            public bool Base;           // = block mẫu, không đổi gì
        }

        // Mô hình nhãn của block mẫu
        sealed class Model
        {
            public string Px, Py, Fl;   // tên thuộc tính động: điểm X / Y, Flip
            public double Sx = 1, Sy = 1;
            public List<Cand> Cands;    // không lật trước rồi tới lật, mỗi nhóm xếp theo chi phí tăng dần; [0] = giữ nguyên
            public List<Cand> CandsF;   // lật trước rồi tới không lật; null = block không lật được
            public List<Cand> CandsP;   // vuông góc: trượt dọc cạnh / đẩy ra xa cạnh, không dùng Flip
            public double Gx = 1;       // nhãn mẫu nằm phía +x (1) / -x (-1) của chân mũi tên
            public double Reach;        // tầm xa nhất của khung nhãn tính từ chân mũi tên
            public Cand Base => Cands[0];
        }

        // Khung đặt block: chân mũi tên + trục x / y cục bộ của block (WCS, trực chuẩn; ngược chiều = lật gương qua cạnh)
        sealed class Frame
        {
            public Point3d Pt;
            public Vector2d Ax, Ay;
            public Vector2d Sd;         // phía đặt nhãn (pháp tuyến cạnh)
            public bool Rev;            // chữ phải xoay 180 độ cho đọc xuôi
            public bool Mir => Ax.X * Ay.Y - Ax.Y * Ay.X < 0;
        }

        sealed class Choice { public Frame Fr; public Cand Cd; public Ob Box; public bool Ok; public Pv Pv; }

        // Bóng block thật của 1 cách đặt: hình nổ (Explode) bản sao block mẫu đã chỉnh thuộc tính động + bản sao attribute,
        // tọa độ ngay chỗ block mẫu (vẽ bằng ma trận PlaceMat)
        sealed class Pv
        {
            public readonly List<Entity> Ents = new List<Entity>();
            public readonly List<Entity> Atts = new List<Entity>();
            public readonly List<Point3d> AttC = new List<Point3d>();   // tâm chữ
            public readonly List<bool> AttM = new List<bool>();         // attribute mẫu đang lật gương
        }
        sealed class Item { public ObjectId Id; public Ob Box; }
        sealed class Target { public Point3d Pt; public double Ang; public int Cv; }
        sealed class ObRef { public ObjectId Id; public double X1, Y1, X2, Y2; }

        // Đưa góc về khoảng chữ đọc xuôi (-90, 90] độ; cạnh gần thẳng đứng luôn ra 90 độ
        static double Xuoi(double a)
        {
            const double tol = 1e-6;
            a %= 2 * Math.PI;
            if (a < 0) a += 2 * Math.PI;
            return a > 0.5 * Math.PI + tol && a <= 1.5 * Math.PI + tol ? a - Math.PI : a;
        }

        double Ang(Curve cv, double par)
        {
            var d = cv.GetFirstDerivative(par);
            double a = Math.Abs(d.X) + Math.Abs(d.Y) > 1e-12 ? Math.Atan2(d.Y, d.X) : 0;
            return s.Xuoi ? Xuoi(a) : a;
        }

        // Khung đặt nhãn tại chân mũi tên pt, cạnh hướng ang (đã xuôi chữ nếu bật)
        //  - song song: trục x theo cạnh, trục y về phía nhãn (Tab = bên kia cạnh -> lật gương)
        //  - vuông góc: trục x ra xa cạnh (về phía nhãn), trục y dọc cạnh (Alt / alt = phía kia dọc cạnh);
        //    chữ ngược thì xoay 180 độ cho đọc xuôi
        Frame MakeFrame(Point3d pt, double ang, bool alt)
        {
            var t = new Vector2d(Math.Cos(ang), Math.Sin(ang));
            var n = new Vector2d(-t.Y, t.X);
            var sd = side ? -n : n;
            var f = new Frame { Pt = pt, Sd = sd, Ax = t, Ay = sd };
            if (!s.VuongGoc) return f;
            double g = model?.Gx ?? 1;
            f.Ax = sd * g;
            f.Ay = t * (flipR ^ alt ? g : -g);
            if (s.Xuoi)
            {
                double a = Math.Atan2(f.Ax.Y, f.Ax.X);
                f.Rev = Math.Cos(Xuoi(a) - a) < 0;
            }
            return f;
        }

        // tọa độ cục bộ (x, y) của block -> WCS
        static Point2d L2W(Frame f, double x, double y) =>
            new Point2d(f.Pt.X + x * f.Ax.X + y * f.Ay.X, f.Pt.Y + x * f.Ax.Y + y * f.Ay.Y);

        static Ob RectW(Frame f, Cand c) =>
            new Ob(new[] { L2W(f, c.X1, c.Y1), L2W(f, c.X2, c.Y1), L2W(f, c.X2, c.Y2), L2W(f, c.X1, c.Y2) });

        static Point2d P2(Point3d p) => new Point2d(p.X, p.Y);

        static double PxSize(double px)
        {
            try
            {
                double vs = Convert.ToDouble(AcApp.GetSystemVariable("VIEWSIZE"));
                var sc = (Point2d)AcApp.GetSystemVariable("SCREENSIZE");
                return px * vs / Math.Max(1.0, sc.Y);
            }
            catch { return px; }
        }

        static int PickBox()
        {
            try { return Convert.ToInt32(AcApp.GetSystemVariable("PICKBOX")); } catch { return 3; }
        }

        // ------------------------------------------------------------------ CHỈ MỤC CẠNH (lưới ô vuông trong bộ nhớ)

        // 1 đoạn của cạnh: đoạn thẳng (X1,Y1)-(X2,Y2) hoặc cung tròn tâm (Cx,Cy) bán kính R, góc đầu A0, góc quét Sw (+ ngược kim đồng hồ)
        struct Seg
        {
            public double X1, Y1, X2, Y2, Z, Cx, Cy, R, A0, Sw;
            public bool Arc;
            public int Cv;
        }

        readonly List<Seg> segL = new List<Seg>();
        Seg[] segs = new Seg[0];
        readonly List<ObjectId> cvIds = new List<ObjectId>();
        readonly List<bool> cvApx = new List<bool>();     // cạnh chia nhỏ gần đúng (spline, ellipse...) -> click thì tính lại trên cạnh thật
        Dictionary<long, List<int>> grid;
        double cell = 1, gx0, gy0, bx1, by1, bx2, by2, totLen;
        int[] mark = new int[0];
        int stamp;

        int Ix(double x) => (int)Math.Floor((x - gx0) / cell);
        int Iy(double y) => (int)Math.Floor((y - gy0) / cell);
        static long Key(int i, int j) => ((long)i << 32) | (uint)j;

        void Grow(double x, double y)
        {
            if (x < bx1) bx1 = x; if (x > bx2) bx2 = x;
            if (y < by1) by1 = y; if (y > by2) by2 = y;
        }

        void AddL(double x1, double y1, double x2, double y2, double z, int ci)
        {
            double l = Math.Sqrt((x2 - x1) * (x2 - x1) + (y2 - y1) * (y2 - y1));
            if (l < 1e-12) return;
            segL.Add(new Seg { X1 = x1, Y1 = y1, X2 = x2, Y2 = y2, Z = z, Cv = ci });
            Grow(x1, y1); Grow(x2, y2);
            totLen += l;
        }

        void AddA(double cx, double cy, double r, double a0, double sw, double z, int ci)
        {
            if (r < 1e-12 || Math.Abs(sw) < 1e-12) return;
            segL.Add(new Seg
            {
                Arc = true, Cx = cx, Cy = cy, R = r, A0 = a0, Sw = sw, Z = z, Cv = ci,
                X1 = cx + r * Math.Cos(a0), Y1 = cy + r * Math.Sin(a0), X2 = cx + r * Math.Cos(a0 + sw), Y2 = cy + r * Math.Sin(a0 + sw)
            });
            Grow(cx - r, cy - r); Grow(cx + r, cy + r);
            totLen += r * Math.Abs(sw);
        }

        // cung polyline a -> b có bulge bu
        void AddB(Point2d a, Point2d b, double bu, double z, int ci)
        {
            double c = a.GetDistanceTo(b);
            double ux = (b.X - a.X) / c, uy = (b.Y - a.Y) / c;
            double h = c * (1 - bu * bu) / (4 * bu);                 // tâm lệch về bên trái a->b (bulge > 0)
            double cx = (a.X + b.X) / 2 - uy * h, cy = (a.Y + b.Y) / 2 + ux * h;
            double r = c * (1 + bu * bu) / (4 * Math.Abs(bu));
            AddA(cx, cy, r, Math.Atan2(a.Y - cy, a.X - cx), 4 * Math.Atan(bu), z, ci);
        }

        // Tách cạnh thành đoạn; trả về true = chia nhỏ gần đúng
        bool AddCurve(Curve cv, int ci)
        {
            if (cv is Line ln)
            {
                AddL(ln.StartPoint.X, ln.StartPoint.Y, ln.EndPoint.X, ln.EndPoint.Y, ln.StartPoint.Z, ci);
                return false;
            }
            if (cv is Polyline pl && Math.Abs(pl.Normal.Z - 1) < 1e-9)
            {
                int n = pl.NumberOfVertices;
                int ns = pl.Closed ? n : n - 1;
                double z = pl.Elevation;
                for (int k = 0; k < ns; k++)
                {
                    var a = pl.GetPoint2dAt(k);
                    var b = pl.GetPoint2dAt((k + 1) % n);
                    if (a.GetDistanceTo(b) < 1e-12) continue;
                    double bu = pl.GetBulgeAt(k);
                    if (Math.Abs(bu) < 1e-9) AddL(a.X, a.Y, b.X, b.Y, z, ci);
                    else AddB(a, b, bu, z, ci);
                }
                return false;
            }
            if (cv is Arc ar && Math.Abs(ar.Normal.Z - 1) < 1e-9)
            {
                double sw = ar.EndAngle - ar.StartAngle;
                while (sw <= 0) sw += 2 * Math.PI;
                AddA(ar.Center.X, ar.Center.Y, ar.Radius, ar.StartAngle, sw, ar.Center.Z, ci);
                return false;
            }
            if (cv is Circle c && Math.Abs(c.Normal.Z - 1) < 1e-9)
            {
                AddA(c.Center.X, c.Center.Y, c.Radius, 0, 2 * Math.PI, c.Center.Z, ci);
                return false;
            }
            // spline, ellipse, polyline 2D / 3D, cung không nằm mặt phẳng XY: chia nhỏ theo tham số
            double sp = cv.StartParam, ep = cv.EndParam;
            double dg = 0, len;
            try { var ex = cv.GeometricExtents; dg = (ex.MaxPoint - ex.MinPoint).Length; } catch { }
            try { len = cv.GetDistanceAtParameter(ep) - cv.GetDistanceAtParameter(sp); } catch { len = dg; }
            int nn = (int)Math.Max(64, Math.Min(8000, Math.Max((ep - sp) * 8, dg > 0 ? 256 * len / dg : 64)));
            var pv = cv.GetPointAtParameter(sp);
            for (int k = 1; k <= nn; k++)
            {
                var q = cv.GetPointAtParameter(sp + (ep - sp) * k / nn);
                AddL(pv.X, pv.Y, q.X, q.Y, pv.Z, ci);
                pv = q;
            }
            return true;
        }

        void Ins(int si, double x, double y, ref long last)
        {
            long k = Key(Ix(x), Iy(y));
            if (k == last) return;
            last = k;
            if (!grid.TryGetValue(k, out var l)) grid[k] = l = new List<int>(4);
            if (l.Count == 0 || l[l.Count - 1] != si) l.Add(si);
        }

        // Đọc mọi cạnh (layer bật) trong không gian hiện hành -> đoạn thẳng / cung + lưới ô vuông
        void BuildEdges()
        {
            segL.Clear(); cvIds.Clear(); cvApx.Clear();
            bx1 = by1 = double.MaxValue; bx2 = by2 = double.MinValue; totLen = 0;
            var types = new HashSet<string>(CurveTypes.Split(','));
            using (var tr = db.TransactionManager.StartOpenCloseTransaction())
            {
                var space = (BlockTableRecord)tr.GetObject(spaceId, OpenMode.ForRead);
                foreach (ObjectId id in space)
                {
                    if (!types.Contains(id.ObjectClass.DxfName)) continue;
                    if (!(tr.GetObject(id, OpenMode.ForRead) is Curve cv) || hidden.Contains(cv.LayerId) || !cv.Visible) continue;
                    int ci = cvIds.Count;
                    cvIds.Add(id);
                    bool apx;
                    try { apx = AddCurve(cv, ci); } catch { apx = true; }
                    cvApx.Add(apx);
                }
                tr.Commit();
            }
            segs = segL.ToArray();
            segL.Clear();
            mark = new int[segs.Length];
            stamp = 0;
            grid = new Dictionary<long, List<int>>();
            if (segs.Length == 0) return;
            double diag = Math.Sqrt((bx2 - bx1) * (bx2 - bx1) + (by2 - by1) * (by2 - by1));
            cell = Math.Max(Math.Max(diag / 1500, totLen / 2e6), 1e-6);
            gx0 = bx1; gy0 = by1;
            double st = 0.5 * cell;
            for (int si = 0; si < segs.Length; si++)
            {
                var g = segs[si];
                long last = long.MinValue;
                if (!g.Arc)
                {
                    double l = Math.Sqrt((g.X2 - g.X1) * (g.X2 - g.X1) + (g.Y2 - g.Y1) * (g.Y2 - g.Y1));
                    int n = (int)Math.Min(200000, Math.Ceiling(l / st));
                    for (int k = 0; k <= n; k++)
                        Ins(si, g.X1 + (g.X2 - g.X1) * k / Math.Max(1, n), g.Y1 + (g.Y2 - g.Y1) * k / Math.Max(1, n), ref last);
                }
                else
                {
                    int n = (int)Math.Min(200000, Math.Max(1, Math.Ceiling(g.R * Math.Abs(g.Sw) / st)));
                    for (int k = 0; k <= n; k++)
                    {
                        double a = g.A0 + g.Sw * k / n;
                        Ins(si, g.Cx + g.R * Math.Cos(a), g.Cy + g.R * Math.Sin(a), ref last);
                    }
                }
            }
        }

        static double Mod2Pi(double a)
        {
            a %= 2 * Math.PI;
            return a < 0 ? a + 2 * Math.PI : a;
        }

        // khoảng cách từ (px, py) tới đoạn g, điểm gần nhất q, hướng cạnh tại q
        static double SegDist(ref Seg g, double px, double py, out double qx, out double qy, out double ang)
        {
            if (!g.Arc)
            {
                double dx = g.X2 - g.X1, dy = g.Y2 - g.Y1, l2 = dx * dx + dy * dy;
                double t = l2 > 0 ? ((px - g.X1) * dx + (py - g.Y1) * dy) / l2 : 0;
                t = Math.Max(0, Math.Min(1, t));
                qx = g.X1 + t * dx; qy = g.Y1 + t * dy;
                ang = Math.Atan2(dy, dx);
            }
            else
            {
                double f = Math.Atan2(py - g.Cy, px - g.Cx);
                double t = g.Sw >= 0 ? Mod2Pi(f - g.A0) : Mod2Pi(g.A0 - f);
                if (t > Math.Abs(g.Sw))
                {
                    double d1 = (px - g.X1) * (px - g.X1) + (py - g.Y1) * (py - g.Y1);
                    double d2 = (px - g.X2) * (px - g.X2) + (py - g.Y2) * (py - g.Y2);
                    f = d1 <= d2 ? g.A0 : g.A0 + g.Sw;
                }
                qx = g.Cx + g.R * Math.Cos(f); qy = g.Cy + g.R * Math.Sin(f);
                ang = g.Sw >= 0 ? f + 0.5 * Math.PI : f - 0.5 * Math.PI;
            }
            return Math.Sqrt((px - qx) * (px - qx) + (py - qy) * (py - qy));
        }

        // cạnh gần con trỏ nhất (trong 5 lần ô chọn): chân mũi tên + góc - chỉ dùng lưới trong bộ nhớ, không mở bản vẽ
        Target FindTarget(Point3d p)
        {
            if (segs.Length == 0 || grid == null) return null;
            double tol = PxSize(5 * Math.Max(PickBox(), 5));
            if (++stamp == int.MaxValue) { Array.Clear(mark, 0, mark.Length); stamp = 1; }
            int best = -1;
            double bd = tol, bqx = 0, bqy = 0, ba = 0;
            void Test(int si)
            {
                if (mark[si] == stamp) return;
                mark[si] = stamp;
                double d = SegDist(ref segs[si], p.X, p.Y, out var qx, out var qy, out var a);
                if (d <= bd) { bd = d; best = si; bqx = qx; bqy = qy; ba = a; }
            }
            int ia = Ix(p.X - tol) - 1, ib = Ix(p.X + tol) + 1, ja = Iy(p.Y - tol) - 1, jb = Iy(p.Y + tol) + 1;
            if ((double)(ib - ia + 1) * (jb - ja + 1) > 60000)
                for (int si = 0; si < segs.Length; si++) Test(si);       // thu nhỏ quá: duyệt hết
            else
                for (int i = ia; i <= ib; i++)
                    for (int j = ja; j <= jb; j++)
                        if (grid.TryGetValue(Key(i, j), out var l))
                            foreach (var si in l) Test(si);
            if (best < 0) return null;
            return new Target { Pt = new Point3d(bqx, bqy, segs[best].Z), Ang = s.Xuoi ? Xuoi(ba) : ba, Cv = segs[best].Cv };
        }

        // cạnh chia nhỏ gần đúng (spline, ellipse...): lúc click tính lại điểm + hướng trên cạnh thật
        Target Refine(Target t, Point3d p)
        {
            if (t == null || t.Cv < 0 || t.Cv >= cvApx.Count || !cvApx[t.Cv]) return t;
            try
            {
                using (var tr = db.TransactionManager.StartOpenCloseTransaction())
                {
                    var cv = (Curve)tr.GetObject(cvIds[t.Cv], OpenMode.ForRead);
                    Point3d q;
                    try { q = cv.GetClosestPointTo(p, Vector3d.ZAxis, false); } catch { q = cv.GetClosestPointTo(t.Pt, false); }
                    double par;
                    try { par = cv.GetParameterAtPoint(q); }
                    catch { q = cv.GetClosestPointTo(q, false); par = cv.GetParameterAtPoint(q); }
                    var r = new Target { Pt = q, Ang = Ang(cv, par), Cv = t.Cv };
                    tr.Commit();
                    return r;
                }
            }
            catch { return t; }
        }

        // ------------------------------------------------------------------ khung chữ

        static Ob BoxOb(Entity e)
        {
            try
            {
                var x = e.GeometricExtents;
                return new Ob(new[] { new Point2d(x.MinPoint.X, x.MinPoint.Y), new Point2d(x.MaxPoint.X, x.MinPoint.Y),
                                      new Point2d(x.MaxPoint.X, x.MaxPoint.Y), new Point2d(x.MinPoint.X, x.MaxPoint.Y) });
            }
            catch { return null; }
        }

        // TEXT / ATTRIB 1 dòng: khung xoay theo chữ (xoay bản sao về 0 độ, đo, xoay lại)
        static Ob TextOb(DBText t)
        {
            if (string.IsNullOrWhiteSpace(t.TextString)) return null;
            if (Math.Abs(t.Rotation) < 1e-9 && t.Normal.Z > 0.999999) return BoxOb(t);
            try
            {
                using (var c = (DBText)t.Clone())
                {
                    var flat = Matrix3d.Rotation(-t.Rotation, t.Normal, t.Position);
                    c.TransformBy(flat);
                    var e = c.GeometricExtents;
                    var back = flat.Inverse();
                    double z = e.MinPoint.Z;
                    return new Ob(new[]
                    {
                        new Point3d(e.MinPoint.X, e.MinPoint.Y, z), new Point3d(e.MaxPoint.X, e.MinPoint.Y, z),
                        new Point3d(e.MaxPoint.X, e.MaxPoint.Y, z), new Point3d(e.MinPoint.X, e.MaxPoint.Y, z)
                    }.Select(p => P2(p.TransformBy(back))));
                }
            }
            catch { return BoxOb(t); }
        }

        // MTEXT: khung xoay theo hướng chữ, tính từ điểm bám + bề rộng / cao thực
        static Ob MTextOb(MText m)
        {
            if (string.IsNullOrWhiteSpace(m.Text)) return null;
            try
            {
                double w = m.ActualWidth, h = m.ActualHeight;
                if (!(w > 0) || !(h > 0)) return BoxOb(m);
                var dir = m.Direction.GetNormal();
                var up = m.Normal.CrossProduct(dir).GetNormal();
                double fx = 0, fy = 1;
                switch (m.Attachment)
                {
                    case AttachmentPoint.TopCenter: fx = 0.5; break;
                    case AttachmentPoint.TopRight: fx = 1; break;
                    case AttachmentPoint.MiddleLeft: fy = 0.5; break;
                    case AttachmentPoint.MiddleCenter: fx = 0.5; fy = 0.5; break;
                    case AttachmentPoint.MiddleRight: fx = 1; fy = 0.5; break;
                    case AttachmentPoint.BottomLeft: fy = 0; break;
                    case AttachmentPoint.BottomCenter: fx = 0.5; fy = 0; break;
                    case AttachmentPoint.BottomRight: fx = 1; fy = 0; break;
                }
                var bl = m.Location - dir * (w * fx) - up * (h * fy);
                return new Ob(new[] { bl, bl + dir * w, bl + dir * w + up * h, bl + up * h }.Select(P2));
            }
            catch { return BoxOb(m); }
        }

        static Ob AttOb(AttributeReference a)
        {
            if (a.Invisible || !a.Visible) return null;
            if (a.IsMTextAttribute)
            {
                try { using (var m = a.MTextAttribute) return MTextOb(m); }
                catch { return BoxOb(a); }
            }
            return TextOb(a);
        }

        static Ob Xf(Ob o, Matrix3d xf) =>
            new Ob(o.P.Select(q => P2(new Point3d(q.X, q.Y, 0).TransformBy(xf))));

        static void Add(List<Ob> l, Ob o) { if (o != null) l.Add(o); }

        static HashSet<ObjectId> HiddenLayers(Transaction tr, Database db)
        {
            var h = new HashSet<ObjectId>();
            var lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
            foreach (ObjectId id in lt)
            {
                var l = (LayerTableRecord)tr.GetObject(id, OpenMode.ForRead);
                if (l.IsOff || l.IsFrozen) h.Add(id);
            }
            return h;
        }

        // layer tắt / đóng băng (đối tượng layer 0 trong block theo layer của block -> không bỏ)
        bool Hid(Entity e) => !e.Visible || (e.LayerId != db.LayerZero && hidden.Contains(e.LayerId));

        // định nghĩa block (kể cả xref, block lồng nhau) có chữ hiện không
        bool HasText(Transaction tr, ObjectId btrId, int depth)
        {
            if (defHasText.TryGetValue(btrId, out var b)) return b;
            defHasText[btrId] = false;          // chặn vòng lặp
            bool r = false;
            if (depth <= 4 && tr.GetObject(btrId, OpenMode.ForRead) is BlockTableRecord btr)
                foreach (ObjectId id in btr)
                {
                    string dx = id.ObjectClass.DxfName;
                    if (dx == "TEXT" || dx == "MTEXT") { r = true; break; }
                    if (dx == "ATTDEF" && tr.GetObject(id, OpenMode.ForRead) is AttributeDefinition ad && ad.Constant && !ad.Invisible) { r = true; break; }
                    if (dx == "INSERT" && tr.GetObject(id, OpenMode.ForRead) is BlockReference nb
                        && (nb.AttributeCollection.Count > 0 || HasText(tr, nb.BlockTableRecord, depth + 1))) { r = true; break; }
                }
            defHasText[btrId] = r;
            return r;
        }

        // khung chữ trong định nghĩa block (tọa độ block), gồm block lồng nhau
        List<Ob> DefObs(Transaction tr, ObjectId btrId, int depth)
        {
            if (defObs.TryGetValue(btrId, out var l)) return l;
            l = new List<Ob>();
            defObs[btrId] = l;
            if (depth > 4 || !(tr.GetObject(btrId, OpenMode.ForRead) is BlockTableRecord btr)) return l;
            foreach (ObjectId id in btr)
            {
                if (l.Count > 50000) break;
                string dx = id.ObjectClass.DxfName;
                if (dx != "TEXT" && dx != "MTEXT" && dx != "ATTDEF" && dx != "INSERT") continue;
                try
                {
                    if (!(tr.GetObject(id, OpenMode.ForRead) is Entity e) || Hid(e)) continue;
                    if (e is AttributeDefinition ad) { if (ad.Constant && !ad.Invisible) Add(l, TextOb(ad)); }
                    else if (e is DBText t) Add(l, TextOb(t));
                    else if (e is MText m) Add(l, MTextOb(m));
                    else if (e is BlockReference nb)
                    {
                        foreach (ObjectId aid in nb.AttributeCollection)
                            if (tr.GetObject(aid, OpenMode.ForRead) is AttributeReference a) Add(l, AttOb(a));
                        if (HasText(tr, nb.BlockTableRecord, depth + 1))
                        {
                            var xf = nb.BlockTransform;
                            foreach (var o in DefObs(tr, nb.BlockTableRecord, depth + 1)) l.Add(Xf(o, xf));
                        }
                    }
                }
                catch { }
            }
            return l;
        }

        // Chỉ mục đối tượng có chữ trong không gian hiện hành: TEXT, MTEXT, MLEADER, DIM, block có attribute / có chữ
        // bên trong (kể cả xref) - layer tắt / đóng băng bỏ qua
        void BuildObs()
        {
            obsIdx = new List<ObRef>();
            using (var tr = db.TransactionManager.StartOpenCloseTransaction())
            {
                var space = (BlockTableRecord)tr.GetObject(spaceId, OpenMode.ForRead);
                foreach (ObjectId id in space)
                {
                    var dxf = id.ObjectClass.DxfName;
                    if (dxf != "TEXT" && dxf != "MTEXT" && dxf != "INSERT" && dxf != "MULTILEADER" && dxf != "DIMENSION") continue;
                    try
                    {
                        if (!(tr.GetObject(id, OpenMode.ForRead) is Entity e) || Hid(e)) continue;
                        if (e is BlockReference br && br.AttributeCollection.Count == 0 && !HasText(tr, br.BlockTableRecord, 0)) continue;
                        var x = e.GeometricExtents;
                        obsIdx.Add(new ObRef { Id = id, X1 = x.MinPoint.X, Y1 = x.MinPoint.Y, X2 = x.MaxPoint.X, Y2 = x.MaxPoint.Y });
                    }
                    catch { }
                }
                tr.Commit();
            }
        }

        List<Ob> ObsOf(Transaction tr, ObjectId id)
        {
            var l = new List<Ob>();
            if (id.IsErased) return l;
            var e = tr.GetObject(id, OpenMode.ForRead);
            if (e is MText m) Add(l, MTextOb(m));
            else if (e is BlockReference br)
            {
                foreach (ObjectId aid in br.AttributeCollection)
                    if (tr.GetObject(aid, OpenMode.ForRead) is AttributeReference a) Add(l, AttOb(a));
                if (HasText(tr, br.BlockTableRecord, 0))
                {
                    var xf = br.BlockTransform;
                    foreach (var o in DefObs(tr, br.BlockTableRecord, 0)) l.Add(Xf(o, xf));
                }
            }
            else if (e is DBText t) Add(l, TextOb(t));
            else if (e is MLeader ml)
            {
                if (ml.ContentType == ContentType.MTextContent)
                    using (var mt = ml.MText) Add(l, MTextOb(mt));
            }
            else if (e is Dimension dm)
            {
                // chữ kích thước: nằm trong block hiển thị của DIM (tọa độ WCS)
                if (!dm.DimBlockId.IsNull) l.AddRange(DefObs(tr, dm.DimBlockId, 0));
            }
            return l;
        }

        // chữ trong tầm nhãn quanh pt + vật cản thêm (nhãn vừa đặt)
        List<Ob> Near(Point3d pt, IEnumerable<Ob> extra)
        {
            double r = model.Reach, x1 = pt.X - r, y1 = pt.Y - r, x2 = pt.X + r, y2 = pt.Y + r;
            var res = new List<Ob>();
            if (obsIdx != null)
            {
                Transaction tr = null;
                try
                {
                    foreach (var o in obsIdx)
                    {
                        if (o.X1 > x2 || o.X2 < x1 || o.Y1 > y2 || o.Y2 < y1) continue;
                        if (!obsCache.TryGetValue(o.Id, out var l))
                        {
                            if (tr == null) tr = db.TransactionManager.StartOpenCloseTransaction();
                            try { l = ObsOf(tr, o.Id); } catch { l = new List<Ob>(); }
                            obsCache[o.Id] = l;
                        }
                        foreach (var b in l) if (b.BoxHit(x1, y1, x2, y2)) res.Add(b);
                    }
                }
                finally
                {
                    if (tr != null) { tr.Commit(); tr.Dispose(); }
                }
            }
            if (extra != null)
                foreach (var b in extra) if (b != null && b.BoxHit(x1, y1, x2, y2)) res.Add(b);
            return res;
        }

        // Chọn cách đặt nhãn tại (pt, ang) không đè chữ; không cách nào -> giữ nguyên, Ok = false
        // vuông góc: hết chỗ mới lật nhãn sang phía kia dọc cạnh
        Choice Choose(Point3d pt, double ang, IEnumerable<Ob> extra)
        {
            var f = MakeFrame(pt, ang, false);
            if (model == null) return new Choice { Fr = f, Ok = true };
            var frs = s.VuongGoc ? new[] { f, MakeFrame(pt, ang, true) } : new[] { f };
            var list = s.VuongGoc ? model.CandsP : flipR && model.CandsF != null ? model.CandsF : model.Cands;
            if (s.Ne)
            {
                var near = Near(pt, extra);
                foreach (var fr in frs)
                    foreach (var c in list)
                    {
                        var b = RectW(fr, c);
                        if (!near.Any(o => b.Hit(o))) return new Choice { Fr = fr, Cd = c, Box = b, Ok = true };
                    }
            }
            return new Choice { Fr = f, Cd = list[0], Box = RectW(f, list[0]), Ok = !s.Ne };
        }

        // ------------------------------------------------------------------ mô hình nhãn của block mẫu

        Point2d ToLocal(Point2d w)
        {
            double dx = w.X - ip0.X, dy = w.Y - ip0.Y, c = Math.Cos(r0), sn = Math.Sin(r0);
            return new Point2d(c * dx + sn * dy, -sn * dx + c * dy);
        }

        static bool IsNum(object v) => v is double || v is float || v is int || v is short;

        Model BuildModel(Transaction tr, BlockReference br)
        {
            var pts = new List<Point2d>();
            double th = 0;
            foreach (ObjectId aid in br.AttributeCollection)
            {
                if (!(tr.GetObject(aid, OpenMode.ForRead) is AttributeReference a)) continue;
                var ob = AttOb(a);
                if (ob == null) continue;
                pts.AddRange(ob.P.Select(ToLocal));
                th = Math.Max(th, a.Height);
            }
            // không có attribute: lấy chữ nằm sẵn trong block (TEXT / MTEXT / block lồng), cao chữ ~ cạnh ngắn khung chữ
            if (pts.Count == 0 && HasText(tr, br.BlockTableRecord, 0))
            {
                var xf = br.BlockTransform;
                foreach (var o in DefObs(tr, br.BlockTableRecord, 0))
                {
                    var w = Xf(o, xf);
                    pts.AddRange(w.P.Select(ToLocal));
                    if (w.P.Length >= 3) th = Math.Max(th, Math.Min(w.P[0].GetDistanceTo(w.P[1]), w.P[1].GetDistanceTo(w.P[2])));
                }
            }
            string px = null, py = null, fl = null;
            Point2d? k0 = null;
            object f1 = null;
            double sx = br.ScaleFactors.X, sy = br.ScaleFactors.Y;
            if (br.IsDynamicBlock)
            {
                var props = br.DynamicBlockReferencePropertyCollection.Cast<DynamicBlockReferenceProperty>().ToList();
                foreach (var p in props)
                {
                    var n = p.PropertyName ?? "";
                    if (px == null && n.EndsWith(" X", StringComparison.OrdinalIgnoreCase) && !p.ReadOnly)
                    {
                        var ny = n.Substring(0, n.Length - 1) + "Y";
                        var q = props.FirstOrDefault(o => string.Equals(o.PropertyName, ny, StringComparison.OrdinalIgnoreCase));
                        if (q != null && IsNum(p.Value) && IsNum(q.Value))
                        {
                            px = n;
                            py = q.PropertyName;
                            k0 = new Point2d(Convert.ToDouble(p.Value) * sx, Convert.ToDouble(q.Value) * sy);
                        }
                    }
                    else if (fl == null && n.StartsWith("Flip", StringComparison.OrdinalIgnoreCase) && !p.ReadOnly)
                    {
                        var f0 = p.Value;
                        try { f1 = p.GetAllowedValues()?.FirstOrDefault(v => !Equals(v, f0)); } catch { f1 = null; }
                        if (f1 == null && f0 is short sv) f1 = (short)(1 - sv);
                        if (f1 != null) fl = n;
                    }
                }
            }
            return MakeModel(px, py, fl, sx, sy, k0, f1, pts, th);
        }

        // Các cách đặt nhãn: lật khung (Flip) x nâng nhãn (1 / 1,6 / 2,2 / 2,8 lần) x dời dọc cạnh (0, ±s, ±2s, ±3s)
        static Model MakeModel(string px, string py, string fl, double sx, double sy, Point2d? k0, object f1, List<Point2d> pts, double th)
        {
            if (pts.Count == 0) return null;
            if (k0.HasValue) pts = pts.Concat(new[] { k0.Value }).ToList();
            th = Math.Max(th, 1e-6);
            double m = 0.35 * th;
            double x1 = pts.Min(p => p.X) - m, y1 = pts.Min(p => p.Y) - m, x2 = pts.Max(p => p.X) + m, y2 = pts.Max(p => p.Y) + m;
            double sh = Math.Max(0.5 * (x2 - x1), th);
            var cands = new List<Cand>();
            double reach = 0;
            var flips = fl != null && k0.HasValue ? new[] { false, true } : new[] { false };
            foreach (var flip in flips)
            {
                Point2d? kb = k0.HasValue && flip ? new Point2d(-k0.Value.X, k0.Value.Y) : k0;
                double bx1 = flip ? -x2 : x1, bx2 = flip ? -x1 : x2;
                foreach (var hf in k0.HasValue ? new[] { 1.0, 1.6, 2.2, 2.8 } : new[] { 1.0 })
                    foreach (var dx in k0.HasValue ? new[] { 0.0, sh, -sh, 2 * sh, -2 * sh, 3 * sh, -3 * sh } : new[] { 0.0 })
                    {
                        double dy = kb.HasValue ? kb.Value.Y * (hf - 1) : 0;
                        var c = new Cand
                        {
                            Knee = kb.HasValue ? new Point2d(kb.Value.X + dx, kb.Value.Y + dy) : (Point2d?)null,
                            Flip = flip ? f1 : null,
                            X1 = bx1 + dx, Y1 = y1 + dy, X2 = bx2 + dx, Y2 = y2 + dy,
                            Cost = Math.Abs(dx) / sh + 1.5 * (hf - 1),
                            Base = !flip && hf == 1.0 && dx == 0
                        };
                        reach = Math.Max(reach, Math.Max(Math.Abs(c.X1), Math.Abs(c.X2)) + Math.Max(Math.Abs(c.Y1), Math.Abs(c.Y2)));
                        cands.Add(c);
                    }
            }
            // vuông góc: trục x cục bộ ra xa cạnh, trục y dọc cạnh. Khung nhãn vắt qua chân mũi tên (nhãn mẫu đặt giữa)
            // -> dời ra cho nằm hẳn 1 bên cạnh; né chữ: trượt dọc cạnh 2 phía x đẩy ra xa cạnh
            double gx = x1 + x2 >= 0 ? 1 : -1;
            var cp = new List<Cand>();
            if (k0.HasValue)
            {
                double h = y2 - y1, sv = Math.Max(0.5 * h, th), sa = Math.Max(h, 2 * th);
                double near0 = gx > 0 ? x1 : -x2, d0 = near0 < 0 ? m - near0 : 0;
                for (int j = 0; j <= 3; j++)
                    for (int i = -6; i <= 6; i++)
                    {
                        double dx = gx * (d0 + j * sa), dy = i * sv;
                        cp.Add(new Cand
                        {
                            Knee = new Point2d(k0.Value.X + dx, k0.Value.Y + dy),
                            X1 = x1 + dx, Y1 = y1 + dy, X2 = x2 + dx, Y2 = y2 + dy,
                            Cost = 0.5 * Math.Abs(i) + 0.9 * j,
                            Base = dx == 0 && dy == 0
                        });
                    }
            }
            else cp.Add(new Cand { X1 = x1, Y1 = y1, X2 = x2, Y2 = y2, Base = true });
            foreach (var c in cp)
                reach = Math.Max(reach, Math.Max(Math.Abs(c.X1), Math.Abs(c.X2)) + Math.Max(Math.Abs(c.Y1), Math.Abs(c.Y2)));
            var all = cands.OrderBy(c => c.Cost).ToList();
            var n = all.Where(c => c.Flip == null).Concat(all.Where(c => c.Flip != null)).ToList();
            var f = flips.Length > 1 ? all.Where(c => c.Flip != null).Concat(all.Where(c => c.Flip == null)).ToList() : null;
            return new Model
            {
                Px = px, Py = py, Fl = fl, Sx = sx, Sy = sy, Cands = n, CandsF = f,
                CandsP = cp.OrderBy(c => c.Cost).ToList(), Gx = gx, Reach = reach
            };
        }

        // ------------------------------------------------------------------ đặt block

        // Ma trận đưa block mẫu về khung f: quay trục x theo Ax, khung ngược chiều thì lật gương qua đường Ax
        Matrix3d PlaceMat(Frame f)
        {
            double a = Math.Atan2(f.Ax.Y, f.Ax.X);
            var m = Matrix3d.Displacement(f.Pt - ip0) * Matrix3d.Rotation(a - r0, Vector3d.ZAxis, ip0);
            if (f.Mir) m = Matrix3d.Mirroring(new Plane(f.Pt, new Vector3d(-f.Ax.Y, f.Ax.X, 0))) * m;
            return m;
        }

        static void SetProp(BlockReference br, string name, object v)
        {
            foreach (DynamicBlockReferenceProperty p in br.DynamicBlockReferencePropertyCollection)
            {
                if (!string.Equals(p.PropertyName, name, StringComparison.OrdinalIgnoreCase) || p.ReadOnly) continue;
                try
                {
                    if (p.Value is double) p.Value = Convert.ToDouble(v);
                    else if (p.Value is short) p.Value = Convert.ToInt16(v);
                    else if (p.Value is int) p.Value = Convert.ToInt32(v);
                    else p.Value = v;
                }
                catch (System.Exception ex) { Log($"SetProp {name} = {v}: {ex.Message}"); }
                return;
            }
        }

        // đặt Flip trước rồi tới điểm gập (Flip làm đổi luôn giá trị điểm)
        void SetDyn(BlockReference br, Cand cd)
        {
            if (model.Fl != null && cd.Flip != null) SetProp(br, model.Fl, cd.Flip);
            if (model.Px != null && cd.Knee.HasValue)
            {
                SetProp(br, model.Px, cd.Knee.Value.X / model.Sx);
                SetProp(br, model.Py, cd.Knee.Value.Y / model.Sy);
            }
        }

        // Sửa attribute quanh tâm chữ (giữ đúng chỗ) cho đọc xuôi theo Ax (Rev: theo -Ax):
        //  - bị lật gương (block lật qua cạnh) -> lật lại qua đường // Ax (Rev: đường vuông góc Ax)
        //  - không lật gương mà Rev -> xoay 180 độ
        static void FixAtt(Transaction tr, BlockReference br, Frame f)
        {
            var n = f.Rev ? new Vector3d(f.Ax.X, f.Ax.Y, 0) : new Vector3d(-f.Ax.Y, f.Ax.X, 0);
            foreach (ObjectId aid in br.AttributeCollection)
            {
                if (!(tr.GetObject(aid, OpenMode.ForWrite) is AttributeReference a)) continue;
                bool mir = AttMir(a);
                if (!mir && !f.Rev) continue;
                Point3d c;
                try { var e = a.GeometricExtents; c = e.MinPoint + (e.MaxPoint - e.MinPoint) / 2; }
                catch { c = a.Position; }
                a.TransformBy(mir ? Matrix3d.Mirroring(new Plane(c, n)) : Matrix3d.Rotation(Math.PI, Vector3d.ZAxis, c));
            }
        }

        // Chép block mẫu (giữ thuộc tính động, attribute) -> đặt nhãn theo cd -> đưa tới cạnh theo khung f
        ObjectId Put(Transaction tr, Frame f, Cand cd)
        {
            var map = new IdMapping();
            db.DeepCloneObjects(new ObjectIdCollection(new[] { srcId }), spaceId, map, false);
            var id = map[srcId].Value;
            var br = (BlockReference)tr.GetObject(id, OpenMode.ForWrite);
            if (cd != null && !cd.Base && model != null) SetDyn(br, cd);
            br.TransformBy(PlaceMat(f));
            if (f.Mir || f.Rev) FixAtt(tr, br, f);
            return id;
        }

        // ------------------------------------------------------------------ bóng block thật

        readonly Dictionary<Cand, Pv> pvCache = new Dictionary<Cand, Pv>();
        Pv pvBase;
        bool pvErr;

        static bool AttMir(AttributeReference a)
        {
            int k = a.Normal.Z < 0 ? 1 : 0;
            if (!a.IsMTextAttribute)
            {
                if (a.IsMirroredInX) k++;
                if (a.IsMirroredInY) k++;
            }
            return k % 2 == 1;
        }

        // đối tượng layer 0 / màu, nét, độ dày ByBlock trong block -> lấy theo block (như lúc hiện trong block)
        void Inherit(Entity e, BlockReference br)
        {
            try
            {
                if (e.LayerId == db.LayerZero) e.LayerId = br.LayerId;
                if (e.Color.IsByBlock) e.Color = br.Color;
                if (string.Equals(e.Linetype, "BYBLOCK", StringComparison.OrdinalIgnoreCase)) e.LinetypeId = br.LinetypeId;
                if (e.LineWeight == LineWeight.ByBlock) e.LineWeight = br.LineWeight;
            }
            catch { }
        }

        // Bóng block theo cách đặt cd (null / Base = block mẫu giữ nguyên): chép block mẫu, chỉnh thuộc tính động,
        // nổ ra hình + chép attribute rồi HỦY giao dịch (bản vẽ không đổi gì). Mỗi cách đặt làm 1 lần, lưu lại.
        Pv Preview(Cand cd)
        {
            bool b = cd == null || cd.Base || model == null;
            if (b) { if (pvBase != null) return pvBase; }
            else if (pvCache.TryGetValue(cd, out var old)) return old;
            var pv = new Pv();
            try
            {
                using (var tr = db.TransactionManager.StartTransaction())
                {
                    var br = (BlockReference)tr.GetObject(srcId, OpenMode.ForRead);
                    if (!b)
                    {
                        var map = new IdMapping();
                        db.DeepCloneObjects(new ObjectIdCollection(new[] { srcId }), spaceId, map, false);
                        br = (BlockReference)tr.GetObject(map[srcId].Value, OpenMode.ForWrite);
                        SetDyn(br, cd);
                    }
                    var ec = new DBObjectCollection();
                    br.Explode(ec);
                    foreach (DBObject o in ec)
                    {
                        if (o is Entity e && !(o is AttributeDefinition) && e.Visible) { Inherit(e, br); pv.Ents.Add(e); }
                        else o.Dispose();
                    }
                    foreach (ObjectId aid in br.AttributeCollection)
                    {
                        if (!(tr.GetObject(aid, OpenMode.ForRead) is AttributeReference a) || a.Invisible || !a.Visible
                            || string.IsNullOrWhiteSpace(a.TextString)) continue;
                        Point3d c;
                        try { var x = a.GeometricExtents; c = x.MinPoint + (x.MaxPoint - x.MinPoint) / 2; }
                        catch { c = a.Position; }
                        var ac = (Entity)a.Clone();
                        Inherit(ac, br);
                        pv.Atts.Add(ac);
                        pv.AttC.Add(c);
                        pv.AttM.Add(AttMir(a));
                    }
                    tr.Abort();
                }
            }
            catch (System.Exception ex)
            {
                if (!pvErr) { pvErr = true; Log("Preview: " + ex); }
            }
            if (b) pvBase = pv; else pvCache[cd] = pv;
            return pv;
        }

        void ClearPv()
        {
            var all = pvCache.Values.ToList();
            if (pvBase != null) all.Add(pvBase);
            foreach (var pv in all)
                foreach (var e in pv.Ents.Concat(pv.Atts))
                    try { e.Dispose(); } catch { }
            pvCache.Clear();
            pvBase = null;
            pvErr = false;
        }

        // ------------------------------------------------------------------ pick điểm

        void Hover(Point3d p)
        {
            try
            {
                tgt = FindTarget(p);
                cur = tgt == null ? null : Choose(tgt.Pt, tgt.Ang, extraObs);
                if (cur != null) cur.Pv = Preview(cur.Cd);
            }
            catch (System.Exception ex)
            {
                tgt = null;
                cur = null;
                if (!hoverErr) { hoverErr = true; Log("Hover: " + ex); }
            }
        }

        // bóng: block thật đúng chỗ sẽ đặt (attribute sửa xuôi như lúc đặt) + khung đỏ khi nhãn còn đè chữ;
        // không dựng được bóng block -> khung nhãn + leader (xanh / đỏ), block không chữ -> dấu chữ thập
        void DrawGhost(Autodesk.AutoCAD.GraphicsInterface.WorldDraw draw)
        {
            if (tgt == null || cur?.Fr == null) return;
            var g = draw.Geometry;
            var f = cur.Fr;
            double z = tgt.Pt.Z;
            Point3d P3(Point2d q) => new Point3d(q.X, q.Y, z);
            var pv = cur.Pv;
            bool real = pv != null && pv.Ents.Count + pv.Atts.Count > 0;
            if (real)
            {
                var m = PlaceMat(f);
                g.PushModelTransform(m);
                foreach (var e in pv.Ents) g.Draw(e);
                g.PopModelTransform();
                var n = f.Rev ? new Vector3d(f.Ax.X, f.Ax.Y, 0) : new Vector3d(-f.Ax.Y, f.Ax.X, 0);
                for (int i = 0; i < pv.Atts.Count; i++)
                {
                    var c = pv.AttC[i].TransformBy(m);
                    var fx = f.Mir ^ pv.AttM[i] ? Matrix3d.Mirroring(new Plane(c, n))
                           : f.Rev ? Matrix3d.Rotation(Math.PI, Vector3d.ZAxis, c) : Matrix3d.Identity;
                    g.PushModelTransform(fx * m);
                    g.Draw(pv.Atts[i]);
                    g.PopModelTransform();
                }
            }
            draw.SubEntityTraits.Color = (short)(cur.Ok ? 3 : 1);
            if (cur.Box != null)
            {
                if (real && cur.Ok) return;
                var pc = new Point3dCollection();
                foreach (var q in cur.Box.P) pc.Add(P3(q));
                pc.Add(pc[0]);
                g.Polyline(pc, Vector3d.ZAxis, IntPtr.Zero);
                if (real) return;
                var k = cur.Cd?.Knee is Point2d kn ? L2W(f, kn.X, kn.Y) : cur.Box.P[0];
                g.WorldLine(tgt.Pt, P3(k));
            }
            else if (!real)
            {
                double d = PxSize(10), tx = d * Math.Cos(tgt.Ang), ty = d * Math.Sin(tgt.Ang);
                g.WorldLine(new Point3d(tgt.Pt.X - tx, tgt.Pt.Y - ty, z), new Point3d(tgt.Pt.X + tx, tgt.Pt.Y + ty, z));
                g.WorldLine(tgt.Pt, new Point3d(tgt.Pt.X + d * f.Sd.X, tgt.Pt.Y + d * f.Sd.Y, z));
            }
        }

        sealed class GhostJig : DrawJig
        {
            readonly RkhCommand c;
            public Point3d Cur;
            bool first = true;

            public GhostJig(RkhCommand c) { this.c = c; }

            protected override SamplerStatus Sampler(JigPrompts prompts)
            {
                var o = new JigPromptPointOptions();
                o.SetMessageAndKeywords($"\nClick cạnh để đặt nhãn ({(c.s.VuongGoc ? "vuông góc" : "song song")}), Alt = lật trái/phải, Tab = đổi bên cạnh, Shift = song song/vuông góc [Lat/Doiben/Vuonggoc/Nechu/Xuoichu/Hoantac] <xong>: ",
                                        "Lat Doiben Vuonggoc Nechu Xuoichu Hoantac");
                o.UserInputControls = UserInputControls.Accept3dCoordinates | UserInputControls.NullResponseAccepted;
                var r = prompts.AcquirePoint(o);
                if (r.Status == PromptStatus.Cancel) return SamplerStatus.Cancel;
                if (r.Status != PromptStatus.OK) return SamplerStatus.NoChange;
                if (!first && r.Value.DistanceTo(Cur) < PxSize(1.5)) return SamplerStatus.NoChange;
                first = false;
                Cur = r.Value;
                c.Hover(Cur);
                return SamplerStatus.OK;
            }

            protected override bool WorldDraw(Autodesk.AutoCAD.GraphicsInterface.WorldDraw draw)
            {
                c.DrawGhost(draw);
                return true;
            }
        }

        void Run()
        {
            var sw = Stopwatch.StartNew();
            using (var tr = db.TransactionManager.StartOpenCloseTransaction())
            {
                hidden = HiddenLayers(tr, db);
                tr.Commit();
            }
            BuildEdges();
            long tEdge = sw.ElapsedMilliseconds;
            if (s.Ne && model != null) BuildObs();
            ed.WriteMessage($"\nRKH: {cvIds.Count} cạnh ({segs.Length} đoạn, {tEdge} ms)" +
                            (obsIdx != null ? $", {obsIdx.Count} đối tượng có chữ để né ({sw.ElapsedMilliseconds - tEdge} ms)." : "."));
            if (segs.Length == 0) { ed.WriteMessage("\nKhông có cạnh nào (line, polyline, cung...) trên layer đang bật."); return; }
            var placed = new List<Item>();
            ed.WriteMessage($"\nRê chuột tới cạnh -> bóng block chạy theo (khung đỏ = còn đè chữ), click để đặt. Alt = lật trái/phải, Tab = đổi bên cạnh, Shift = song song/vuông góc. " +
                            $"Đang {(s.VuongGoc ? "vuông góc" : "song song")}, xuôi chữ = {CK(s.Xuoi)}, né chữ = {CK(s.Ne)}.");
            using (new KeyHook(doc))
            {
                while (true)
                {
                    var jig = new GhostJig(this);
                    var res = ed.Drag(jig);
                    if (res.Status == PromptStatus.Keyword)
                    {
                        switch (res.StringResult)
                        {
                            case "Lat":
                                if (!s.VuongGoc && model?.CandsF == null) ed.WriteMessage("\n  Block mẫu không có tham số Flip + điểm (Position) -> không lật trái/phải được.");
                                else flipR = !flipR;
                                break;
                            case "Doiben": side = !side; break;
                            case "Vuonggoc":
                                s.VuongGoc = !s.VuongGoc;
                                ed.WriteMessage(s.VuongGoc ? "\n  Nhãn vuông góc cạnh." : "\n  Nhãn song song cạnh.");
                                break;
                            case "Nechu":
                                s.Ne = !s.Ne;
                                if (s.Ne && model != null && obsIdx == null) BuildObs();
                                ed.WriteMessage($"\n  Né chữ = {CK(s.Ne)}");
                                break;
                            case "Xuoichu":
                                s.Xuoi = !s.Xuoi;
                                ed.WriteMessage($"\n  Xuôi chữ = {CK(s.Xuoi)}");
                                break;
                            case "Hoantac":
                                if (placed.Count == 0) { ed.WriteMessage("\n  Chưa đặt block nào."); break; }
                                var last = placed[placed.Count - 1];
                                using (var tr = db.TransactionManager.StartTransaction())
                                {
                                    if (!last.Id.IsErased) ((Entity)tr.GetObject(last.Id, OpenMode.ForWrite)).Erase();
                                    tr.Commit();
                                }
                                placed.RemoveAt(placed.Count - 1);
                                if (last.Box != null) extraObs.Remove(last.Box);
                                ed.WriteMessage("\n  Đã xóa block vừa đặt.");
                                break;
                        }
                        continue;
                    }
                    if (res.Status != PromptStatus.OK) break;   // Enter / ESC: xong, giữ các block đã đặt
                    var t = Refine(FindTarget(jig.Cur), jig.Cur);
                    if (t == null) { ed.WriteMessage("\n  Không có cạnh gần điểm này."); continue; }
                    var ch = Choose(t.Pt, t.Ang, extraObs);
                    using (var tr = db.TransactionManager.StartTransaction())
                    {
                        var it = new Item { Id = Put(tr, ch.Fr, ch.Cd), Box = ch.Box };
                        tr.Commit();
                        placed.Add(it);
                        if (it.Box != null) extraObs.Add(it.Box);
                    }
                    if (s.Ne && model != null && !ch.Ok) ed.WriteMessage("\n  Nhãn vừa đặt vẫn đè chữ (không còn chỗ trống quanh điểm này).");
                }
            }
            ed.WriteMessage($"\nRKH: đã đặt {placed.Count} block.");
        }

        // ------------------------------------------------------------------ phím Alt / Tab / Shift

        // Bắt phím khi đang pick điểm: Alt -> _Lat (lật trái / phải), Tab -> _Doiben (đổi bên cạnh),
        // Shift nhấn rồi nhả riêng (không kèm phím / chuột nào) -> _Vuonggoc (song song <-> vuông góc).
        // Nuốt luôn lúc nhả Alt để AutoCAD không bật phím tắt ribbon / menu; Shift không nuốt (vẫn gõ chữ hoa, Shift + chuột phải...).
        sealed class KeyHook : IDisposable
        {
            readonly Document doc;
            bool shArm;     // Shift đang nhấn riêng

            public KeyHook(Document d)
            {
                doc = d;
                AcApp.PreTranslateMessage += Msg;
            }

            void Msg(object sender, PreTranslateMessageEventArgs e)
            {
                const int WM_KEYDOWN = 0x0100, WM_KEYUP = 0x0101, WM_SYSKEYDOWN = 0x0104, WM_SYSKEYUP = 0x0105;
                const int VK_TAB = 0x09, VK_SHIFT = 0x10, VK_MENU = 0x12;
                int m = e.Message.message;
                if (m >= 0x0201 && m <= 0x020E) { shArm = false; return; }     // bấm / lăn chuột
                bool down = m == WM_KEYDOWN || m == WM_SYSKEYDOWN, up = m == WM_KEYUP || m == WM_SYSKEYUP;
                if (!down && !up) return;
                long k = e.Message.wParam.ToInt64();
                bool repeat = (e.Message.lParam.ToInt64() & (1L << 30)) != 0;   // đang giữ phím
                string kw = null;
                if (k == VK_SHIFT)
                {
                    if (m == WM_KEYDOWN)
                    {
                        if (!repeat) shArm = (System.Windows.Forms.Control.ModifierKeys
                                              & (System.Windows.Forms.Keys.Control | System.Windows.Forms.Keys.Alt)) == 0;
                    }
                    else if (down) shArm = false;                               // Alt + Shift
                    else if (shArm) { shArm = false; kw = "_Vuonggoc\n"; }
                }
                else
                {
                    if (down) shArm = false;
                    if (k == VK_MENU)
                    {
                        e.Handled = true;
                        if (down && !repeat) kw = "_Lat\n";
                    }
                    else if (k == VK_TAB && m == WM_KEYDOWN)
                    {
                        e.Handled = true;
                        kw = "_Doiben\n";
                    }
                }
                if (kw == null) return;
                try { doc.SendStringToExecute(kw, true, false, false); } catch { }
            }

            public void Dispose() => AcApp.PreTranslateMessage -= Msg;
        }
    }
}
