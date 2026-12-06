using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Core.Application;

namespace ToolQuyHoach.Gk
{
    // 1 khung đưa sang layout: tâm + góc xoay TRONG MODEL, kích thước TRÊN GIẤY (mm)
    internal sealed class SheetItem
    {
        public string Name;
        public double Cx, Cy, Ang, Fw, Fh;
        public double? Ar;          // hướng thật của cạnh Fw (khung đọc ngược từ model)
        public double? TextAng;     // góc chữ số hiệu trong khung (nếu có)

        public SheetItem Clone() => (SheetItem)MemberwiseClone();
    }

    // Tạo layout + viewport cho danh sách khung
    internal sealed class GkLayouts
    {
        readonly Document doc;
        readonly Database db;
        readonly Editor ed;
        readonly GkSettings s;
        readonly HashSet<string> warned = new HashSet<string>();
        readonly SdCfg sd;
        GkSoDo sodo;

        public GkLayouts(Document doc, GkSettings s, SdCfg sd = null)
        {
            this.doc = doc;
            db = doc.Database;
            ed = doc.Editor;
            this.s = s;
            this.sd = sd;
        }

        void Msg(string m) => ed.WriteMessage("\n" + m);

        void WarnOnce(string key, string m)
        {
            if (warned.Add(key)) Msg(m);
        }

        public static ObjectId MkLayer(Transaction tr, Database db, string name, short color, bool plot)
        {
            var lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
            if (lt.Has(name)) return lt[name];
            lt.UpgradeOpen();
            var l = new LayerTableRecord { Name = name, IsPlottable = plot, Color = Autodesk.AutoCAD.Colors.Color.FromColorIndex(Autodesk.AutoCAD.Colors.ColorMethod.ByAci, color) };
            var id = lt.Add(l);
            tr.AddNewlyCreatedDBObject(l, true);
            return id;
        }

        // ---------------- góc xem ----------------

        // Góc khung -> góc xem (chuẩn hóa về (-π, π]; TwUp: về (-π/2, π/2] cho chữ luôn đứng)
        public static double ViewTwist(double a, bool twUp)
        {
            double t = GkGeo.N2Pi(a);
            if (t > Math.PI) t -= 2 * Math.PI;
            if (twUp)
            {
                if (t > Math.PI / 2) t -= Math.PI;
                if (t <= -Math.PI / 2) t += Math.PI;
            }
            return Math.Abs(t) < 1e-9 ? 0 : t;
        }

        // Khung vẽ lệch dưới 0.03 rad bị coi là thẳng trục khi xếp giấy, nhưng view vẫn xoay đúng góc lẻ
        static double ViewAng(SheetItem it)
        {
            if (it.Ar == null || Math.Abs(it.Ang) >= 1e-9) return it.Ang;
            double r = GkGeo.N2Pi(it.Ar.Value);
            if (r > Math.PI) r -= 2 * Math.PI;
            if (r > Math.PI / 2) r -= Math.PI;
            if (r <= -Math.PI / 2) r += Math.PI;
            return Math.Abs(r) > 1e-12 && Math.Abs(r) < 0.03 ? r : it.Ang;
        }

        // Đặt view cho viewport: tâm khung ở giữa, cạnh khung nằm ngang trên giấy, đúng tỉ lệ.
        // DCS -> WCS = Rotation(-twist) => đường hướng a hiện nằm ngang khi twist = -a
        public static void ApplyView(Viewport vp, double cx, double cy, double ang, double cs, bool twUp)
        {
            vp.ViewDirection = Vector3d.ZAxis;
            vp.ViewTarget = new Point3d(cx, cy, 0);
            vp.ViewCenter = Point2d.Origin;
            vp.TwistAngle = GkGeo.N2Pi(-ViewTwist(ang, twUp));
            vp.CustomScale = cs;
        }

        const string App = "GK_VIEW", AppName = "GK_NAME";

        static void RegApp(Transaction tr, Database db, string name)
        {
            var rat = (RegAppTable)tr.GetObject(db.RegAppTableId, OpenMode.ForRead);
            if (rat.Has(name)) return;
            rat.UpgradeOpen();
            var r = new RegAppTableRecord { Name = name };
            rat.Add(r);
            tr.AddNewlyCreatedDBObject(r, true);
        }

        // Đóng dấu dữ liệu view (tâm, chiều cao view, góc khung, tỉ lệ) + số hiệu lên viewport (GKFIX / GKSD dùng lại)
        static void Stamp(Transaction tr, Database db, Viewport vp, double cx, double cy, double hm, double ang, double cs, string name)
        {
            RegApp(tr, db, App);
            RegApp(tr, db, AppName);
            vp.XData = new ResultBuffer(
                new TypedValue(1001, App), new TypedValue(1040, cx), new TypedValue(1040, cy),
                new TypedValue(1040, hm), new TypedValue(1040, ang), new TypedValue(1040, cs));
            if (!string.IsNullOrEmpty(name))
                vp.XData = new ResultBuffer(new TypedValue(1001, AppName), new TypedValue(1000, name));
        }

        public static double[] ReadStamp(Viewport vp)
        {
            var rb = vp.GetXDataForApplication(App);
            if (rb == null) return null;
            var v = rb.AsArray().Where(t => t.TypeCode == 1040).Select(t => (double)t.Value).ToArray();
            return v.Length == 5 ? v : null;
        }

        public static string ReadName(Viewport vp)
        {
            var rb = vp.GetXDataForApplication(AppName);
            return rb?.AsArray().Where(t => t.TypeCode == 1000).Select(t => (string)t.Value).FirstOrDefault();
        }

        // ---------------- chọn chiều khung xoay ----------------

        // Chọn chiều xem cho khung XOAY (khung thẳng trục giữ nguyên), lấy từ CHÍNH khung đó:
        //  1. Chữ số hiệu trong khung song song với 1 cạnh khung -> xem sao cho chữ đọc xuôi (đúng ý người vẽ khung).
        //  2. Không có: cạnh DÀI nằm ngang. Chọn lần lượt thì thứ tự click là chiều lý trình -> lật 180° nếu ngược
        //     hướng đi ; quét chọn thì thứ tự không có ý nghĩa -> chọn chiều cho hướng bắc ngửa lên.
        static List<SheetItem> DirFix(List<SheetItem> data, bool travel)
        {
            var o = new List<SheetItem>();
            int n = data.Count;
            for (int k = 0; k < n; k++)
            {
                var it = data[k];
                if (it.Ar == null || Math.Abs(it.Ang) <= 1e-9) { o.Add(it); continue; }
                double aA = it.Ar.Value, ang = double.NaN;
                if (it.TextAng != null)
                    for (int q = 0; q < 4; q++)
                    {
                        double d = GkGeo.N2Pi(aA + q * Math.PI / 2);
                        if (Math.Abs(GkGeo.DAng(d, it.TextAng.Value)) <= 5 * Math.PI / 180) ang = d;
                    }
                if (double.IsNaN(ang))
                {
                    ang = GkGeo.N2Pi(it.Fw >= it.Fh ? aA : aA + Math.PI / 2);
                    double? vref = null;
                    if (travel)
                    {
                        if (k + 1 < n && Dist(it, data[k + 1]) > 1e-9) vref = Math.Atan2(data[k + 1].Cy - it.Cy, data[k + 1].Cx - it.Cx);
                        else if (k > 0 && Dist(data[k - 1], it) > 1e-9) vref = Math.Atan2(it.Cy - data[k - 1].Cy, it.Cx - data[k - 1].Cx);
                    }
                    if (vref != null)
                    {
                        if (Math.Abs(GkGeo.DAng(vref.Value, ang)) > Math.PI * 120 / 180) ang = GkGeo.N2Pi(ang + Math.PI);
                    }
                    else if (ang > Math.PI / 2 && ang <= 1.5 * Math.PI) ang = GkGeo.N2Pi(ang + Math.PI);
                }
                var r = it.Clone();
                if (Math.Abs(Math.Sin(ang - aA)) > 0.5) { r.Fw = it.Fh; r.Fh = it.Fw; }
                r.Ang = ang;
                o.Add(r);
            }
            return o;
        }

        static double Dist(SheetItem a, SheetItem b) => Math.Sqrt((a.Cx - b.Cx) * (a.Cx - b.Cx) + (a.Cy - b.Cy) * (a.Cy - b.Cy));

        // ---------------- xếp nhiều khung trên 1 tờ ----------------

        // Chia n khung thành cột x hàng: ưu tiên vừa giấy, ít ô thừa, rồi cân đối nhất
        static (int cols, int rows, bool fit) GridFit(int n, double cw, double ch, double g, double uw, double uh)
        {
            (int a, int b, double c)? best = null;
            int bc = 1, br = n;
            for (int i = 1; i <= n; i++)
            {
                int rows = Math.Max(1, (n + i - 1) / i);
                double w = i * cw + (i - 1) * g, h = rows * ch + (rows - 1) * g;
                bool ok = w <= uw + 1e-6 && h <= uh + 1e-6;
                var sc = (ok ? 0 : 1, i * rows - n, Math.Abs(w / Math.Max(1e-9, uw) - h / Math.Max(1e-9, uh)));
                if (best == null || sc.CompareTo(best.Value) < 0) { best = sc; bc = i; br = rows; }
            }
            return (bc, br, best.Value.a == 0);
        }

        // Nong mọi khớp nối trên 1 trục ra đúng gap mm (2 khung chỉ ràng buộc nhau khi còn chung nhau trên trục kia)
        static double[] ExplodeAxis(double[] lo, double[] hi, double[] olo, double[] ohi, double gap)
        {
            int n = lo.Length;
            var ord = Enumerable.Range(0, n).OrderBy(i => lo[i]).ThenBy(i => hi[i]).ToList();
            var sh = new double[n];
            foreach (int b in ord)
            {
                double best = 0;
                foreach (int a in ord)
                {
                    if (a == b) continue;
                    bool before = lo[a] < lo[b] - 1e-9 || (Math.Abs(lo[a] - lo[b]) <= 1e-9 && hi[a] < hi[b]);
                    if (before && Math.Min(ohi[a], ohi[b]) - Math.Max(olo[a], olo[b]) > 0.01)
                        best = Math.Max(best, sh[a] + Math.Max(0, gap + hi[a] - lo[b]));
                }
                sh[b] = best;
            }
            return sh;
        }

        static List<double> AxisGroups(IEnumerable<double> vals, double tol)
        {
            var o = new List<double>();
            var cur = new List<double>();
            foreach (var v in vals.OrderBy(x => x))
            {
                if (cur.Count == 0 || v - cur[0] <= tol) cur.Add(v);
                else { o.Add(cur.Average()); cur = new List<double> { v }; }
            }
            if (cur.Count > 0) o.Add(cur.Average());
            return o;
        }

        static int GrpIdx(double v, List<double> g)
        {
            int best = 0;
            for (int i = 1; i < g.Count; i++) if (Math.Abs(v - g[i]) < Math.Abs(v - g[best])) best = i;
            return best;
        }

        // Xếp viewport đúng như bên model. Trả về (rộng, cao cụm khung, tâm từng khung tính từ MÉP TRÁI / MÉP TRÊN)
        (double tw, double th, List<(double dx, double dy)> pos) ModelPos(List<SheetItem> items, double cs, double gap)
        {
            int n = items.Count;
            var lx = items.Select(it => it.Cx * cs - it.Fw / 2).ToArray();
            var rx = items.Select(it => it.Cx * cs + it.Fw / 2).ToArray();
            var by = items.Select(it => it.Cy * cs - it.Fh / 2).ToArray();
            var ty = items.Select(it => it.Cy * cs + it.Fh / 2).ToArray();
            var pos = new List<(double, double)>();

            if (s.VpFit == 1)       // KHÍT: cột / hàng lấy từ model, khung căn giữa trong ô
            {
                double cw = items.Max(x => x.Fw), ch = items.Max(x => x.Fh);
                var gx = AxisGroups(items.Select(x => x.Cx), 0.5 * cw / cs);
                var gy = AxisGroups(items.Select(x => x.Cy), 0.5 * ch / cs);
                var cols = items.Select(x => GrpIdx(x.Cx, gx)).ToList();
                var rows = items.Select(x => gy.Count - 1 - GrpIdx(x.Cy, gy)).ToList();
                var colw = Enumerable.Range(0, gx.Count).Select(i => Enumerable.Range(0, n).Where(k => cols[k] == i).Select(k => items[k].Fw).DefaultIfEmpty(cw).Max()).ToList();
                var rowh = Enumerable.Range(0, gy.Count).Select(i => Enumerable.Range(0, n).Where(k => rows[k] == i).Select(k => items[k].Fh).DefaultIfEmpty(ch).Max()).ToList();
                var x0 = new List<double>();
                double acc = 0;
                for (int i = 0; i < colw.Count; i++) { if (i > 0) acc += gap; x0.Add(acc + colw[i] / 2); acc += colw[i]; }
                double totw = acc;
                var y0 = new List<double>();
                acc = 0;
                for (int i = 0; i < rowh.Count; i++) { if (i > 0) acc += gap; y0.Add(acc + rowh[i] / 2); acc += rowh[i]; }
                for (int k = 0; k < n; k++) pos.Add((x0[cols[k]], y0[rows[k]]));
                return (Math.Max(1, totw), Math.Max(1, acc), pos);
            }
            if (s.VpFit == 2)       // MODEL: bản sao thu nhỏ tuyệt đối
            {
                double a = lx.Min(), b = rx.Max(), lo = by.Min(), hi = ty.Max();
                foreach (var it in items) pos.Add((it.Cx * cs - a, hi - it.Cy * cs));
                return (Math.Max(1, b - a), Math.Max(1, hi - lo), pos);
            }
            // NỐI: giữ hình dạng khớp nối, chỉ nong khe hở
            var sx = ExplodeAxis(lx, rx, by, ty, gap);
            var sy = ExplodeAxis(ty.Select(v => -v).ToArray(), by.Select(v => -v).ToArray(), lx, rx, gap);
            var nl = Enumerable.Range(0, n).Select(k => lx[k] + sx[k]).ToArray();
            var nt = Enumerable.Range(0, n).Select(k => -ty[k] + sy[k]).ToArray();
            double l0 = nl.Min(), r0 = Enumerable.Range(0, n).Max(k => nl[k] + items[k].Fw);
            double t0 = nt.Min(), b0 = Enumerable.Range(0, n).Max(k => nt[k] + items[k].Fh);
            for (int k = 0; k < n; k++) pos.Add((nl[k] - l0 + items[k].Fw / 2, nt[k] - t0 + items[k].Fh / 2));
            return (Math.Max(1, r0 - l0), Math.Max(1, b0 - t0), pos);
        }

        // Khổ giấy cho tờ 1 khung: bám đúng khung, gần bằng khổ đã chọn thì lấy đúng khổ đó
        (double w, double h) SnapPaper(double fw, double fh)
        {
            double pw = fw + 2 * s.Le, ph = fh + 2 * s.Le, mx = Math.Max(s.Pw, s.Ph), mn = Math.Min(s.Pw, s.Ph);
            if (Math.Abs(pw - mx) <= 2 && Math.Abs(ph - mn) <= 2) return (mx, mn);
            if (Math.Abs(pw - mn) <= 2 && Math.Abs(ph - mx) <= 2) return (mn, mx);
            return (pw, ph);
        }

        // Khổ giấy cho tờ nhiều khung: thử 2 hướng giấy, lấy hướng vừa
        (double w, double h) PickPaper(List<SheetItem> grp, double cs, bool lbl)
        {
            double cw = grp.Max(x => x.Fw), ch = grp.Max(x => x.Fh), lh = lbl ? s.Th + 2 : 0;
            (double, double) pa = (Math.Max(s.Pw, s.Ph), Math.Min(s.Pw, s.Ph)), pb = (Math.Min(s.Pw, s.Ph), Math.Max(s.Pw, s.Ph));
            if (s.Vpm && grp.Count > 1 && cs > 1e-12)
            {
                var (tw, th, _) = ModelPos(grp, cs, s.Gap);
                bool fa = tw <= pa.Item1 - 2 * s.Le && th <= pa.Item2 - 2 * s.Le;
                bool fb = tw <= pb.Item1 - 2 * s.Le && th <= pb.Item2 - 2 * s.Le;
                if (fb && !fa) return pb;
                if (fa && !fb) return pa;
                return tw >= th ? pa : pb;
            }
            var ra = GridFit(grp.Count, cw, ch + lh, s.Gap, pa.Item1 - 2 * s.Le, pa.Item2 - 2 * s.Le);
            var rb = GridFit(grp.Count, cw, ch + lh, s.Gap, pb.Item1 - 2 * s.Le, pb.Item2 - 2 * s.Le);
            return rb.fit && !ra.fit ? pb : pa;
        }

        // ---------------- tạo layout ----------------

        // Gom data thành từng nhóm NPer khung -> mỗi nhóm 1 layout
        public int Build(List<SheetItem> data, double cs, bool travel = false)
        {
            data = DirFix(data, travel);
            int nper = Math.Max(1, s.NPer), made = 0;
            object oldLcv = null;
            try { oldLcv = AcApp.GetSystemVariable("LAYOUTCREATEVIEWPORT"); AcApp.SetSystemVariable("LAYOUTCREATEVIEWPORT", 0); } catch { }
            try
            {
                using (var tr = db.TransactionManager.StartTransaction())
                {
                    MkLayer(tr, db, GkGeo.LayPFrame, 4, true);
                    MkLayer(tr, db, GkGeo.LayText, 2, true);
                    MkLayer(tr, db, GkGeo.LayVp, 8, false);
                    if (sd != null && sd.On)
                    {
                        sodo = new GkSoDo(db, sd, s.Le, Msg);
                        sodo.Init(tr);
                        GkSoDo.Save(tr, db, sd);
                    }
                    tr.Commit();
                }
                for (int i = 0; i < data.Count; i += nper)
                {
                    var grp = data.Skip(i).Take(nper).ToList();
                    bool multi = grp.Count > 1, lbl = multi && s.Lbl;   // chữ số hiệu dưới từng viewport (bỏ khi không ghi số hiệu)
                    var pp = multi ? PickPaper(grp, cs, lbl) : SnapPaper(grp[0].Fw, grp[0].Fh);
                    string nm = GkGeo.LayFix(multi ? grp[0].Name + "-" + grp[grp.Count - 1].Name : grp[0].Name);
                    if (MakeSheet(UniqLayout(nm), grp, pp.w, pp.h, cs, lbl)) made++;
                }
            }
            finally
            {
                if (oldLcv != null) try { AcApp.SetSystemVariable("LAYOUTCREATEVIEWPORT", oldLcv); } catch { }
                sodo?.Done();
            }
            return made;
        }

        static string UniqLayout(string b)
        {
            var lm = LayoutManager.Current;
            string nm = b;
            for (int n = 1; lm.LayoutExists(nm); n++) nm = b + "-" + n;
            return nm;
        }

        // Khổ giấy: máy in "DWG To PDF.pc3", chọn media gần đúng pw x ph nhất (sai lệch < 3 mm)
        static void SetMedia(Layout lay, double pw, double ph)
        {
            try
            {
                var psv = PlotSettingsValidator.Current;
                psv.SetPlotConfigurationName(lay, "DWG To PDF.pc3", null);
                psv.RefreshLists(lay);
                string best = null;
                double bd = double.MaxValue;
                foreach (string n in psv.GetCanonicalMediaNameList(lay))
                {
                    var m = Regex.Match(n, @"\(([\d.]+)_x_([\d.]+)_(\w+)\)", RegexOptions.IgnoreCase);
                    if (!m.Success) continue;
                    double k = m.Groups[3].Value.ToUpperInvariant().Contains("INCH") ? 25.4 : 1.0;
                    double w = double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) * k;
                    double h = double.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture) * k;
                    double d = Math.Abs(w - pw) + Math.Abs(h - ph);
                    if (n.ToUpperInvariant().Contains("FULL_BLEED")) d -= 0.5;
                    if (d < bd) { bd = d; best = n; }
                }
                if (best != null && bd < 3.0)
                {
                    psv.SetCanonicalMediaName(lay, best);
                    psv.SetPlotPaperUnits(lay, PlotPaperUnit.Millimeters);
                    psv.SetPlotRotation(lay, PlotRotation.Degrees000);
                }
            }
            catch { }
        }

        bool MakeSheet(string nm, List<SheetItem> items, double pw, double ph, double cs, bool lbl)
        {
            try
            {
                var lm = LayoutManager.Current;
                var lid = lm.CreateLayout(nm);
                lm.CurrentLayout = nm;
                double totw, toth, xl, ytop, cxp, cyp, aw, ah;
                using (var tr = db.TransactionManager.StartTransaction())
                {
                    var lay = (Layout)tr.GetObject(lid, OpenMode.ForWrite);
                    SetMedia(lay, pw, ph);
                    var ps = (BlockTableRecord)tr.GetObject(lay.BlockTableRecordId, OpenMode.ForWrite);
                    // xóa viewport AutoCAD tự sinh (giữ viewport tổng của tờ giấy)
                    var vps = lay.GetViewports();
                    var keep = vps.Count > 0 ? vps[0] : ObjectId.Null;
                    foreach (ObjectId id in ps)
                        if (id != keep && id.ObjectClass.DxfName == "VIEWPORT") tr.GetObject(id, OpenMode.ForWrite).Erase();

                    // tâm vùng giấy trong hệ tọa độ paper space (gốc = góc dưới trái vùng in)
                    var psz = lay.PlotPaperSize;
                    var mg = lay.PlotPaperMargins;
                    bool okSz = Math.Abs(psz.X - pw) < 1 && Math.Abs(psz.Y - ph) < 1;
                    aw = okSz ? psz.X : pw;
                    ah = okSz ? psz.Y : ph;
                    cxp = okSz ? aw / 2 - mg.MinPoint.X : pw / 2;
                    cyp = okSz ? ah / 2 - mg.MinPoint.Y : ph / 2;
                    double uw = Math.Max(1, aw - 2 * s.Le), uh = Math.Max(1, ah - 2 * s.Le);

                    int n = items.Count;
                    double cw = items.Max(x => x.Fw), ch = items.Max(x => x.Fh);
                    bool vpm = s.Vpm && n > 1 && cs > 1e-12;
                    // khung XOAY: viewport trên giấy luôn nằm ngang -> xếp theo model sẽ chồng nhau, chuyển về xếp theo hàng
                    if (vpm && items.Any(x => Math.Abs(x.Ang) > 1e-9))
                    {
                        vpm = false;
                        WarnOnce("vpm", "  ! Nhóm có khung XOAY: xếp viewport lần lượt theo hàng theo thứ tự lý trình.");
                    }
                    if (vpm && lbl && s.Gap <= s.Th + 2) lbl = false;
                    double lh = lbl && !vpm ? s.Th + 2 : 0;

                    List<(double dx, double dy)> pos;
                    if (vpm)
                    {
                        var gr = ModelPos(items, cs, s.Gap);
                        totw = gr.tw; toth = gr.th; pos = gr.pos;
                    }
                    else
                    {
                        var gf = GridFit(n, cw, ch + lh, s.Gap, uw, uh);
                        if (!gf.fit) Msg($"  ! Layout {nm}: khung vượt ra ngoài khổ giấy - kiểm tra lại.");
                        var idx = Enumerable.Range(0, n).Select(k => (c: k % gf.cols, r: k / gf.cols)).ToList();
                        var colw = Enumerable.Range(0, gf.cols).Select(i => idx.Select((p, k) => (p, k)).Where(q => q.p.c == i).Select(q => items[q.k].Fw).DefaultIfEmpty(cw).Max()).ToList();
                        var rowh = Enumerable.Range(0, gf.rows).Select(i => idx.Select((p, k) => (p, k)).Where(q => q.p.r == i).Select(q => items[q.k].Fh).DefaultIfEmpty(ch).Max()).ToList();
                        var xs = new List<double>();
                        double acc = 0;
                        for (int i = 0; i < gf.cols; i++) { acc = i == 0 ? colw[0] / 2 : acc + colw[i - 1] / 2 + s.Gap + colw[i] / 2; xs.Add(acc); }
                        var ys = new List<double>();
                        for (int i = 0; i < gf.rows; i++) { acc = i == 0 ? rowh[0] / 2 : acc + rowh[i - 1] / 2 + s.Gap + lh + rowh[i] / 2; ys.Add(acc); }
                        totw = colw.Sum() + s.Gap * (gf.cols - 1);
                        toth = rowh.Sum() + (s.Gap + lh) * (gf.rows - 1);
                        pos = idx.Select(p => (xs[p.c], ys[p.r])).ToList();
                    }
                    if (totw > uw + 1e-6 || toth > uh + 1e-6)
                        Msg($"  ! Layout {nm}: cụm khung cần {totw:0} x {toth:0} mm - vượt vùng in {uw:0} x {uh:0} mm, kiểm tra lại.");
                    xl = cxp - totw / 2;
                    ytop = cyp + toth / 2;

                    for (int k = 0; k < n; k++)
                    {
                        var it = items[k];
                        double ccx = xl + pos[k].dx, ccy = ytop - pos[k].dy;
                        if (s.Pfrm)
                        {
                            var pl = new Polyline();
                            pl.AddVertexAt(0, new Point2d(ccx - it.Fw / 2, ccy - it.Fh / 2), 0, 0, 0);
                            pl.AddVertexAt(1, new Point2d(ccx + it.Fw / 2, ccy - it.Fh / 2), 0, 0, 0);
                            pl.AddVertexAt(2, new Point2d(ccx + it.Fw / 2, ccy + it.Fh / 2), 0, 0, 0);
                            pl.AddVertexAt(3, new Point2d(ccx - it.Fw / 2, ccy + it.Fh / 2), 0, 0, 0);
                            pl.Closed = true;
                            pl.Layer = GkGeo.LayPFrame;
                            ps.AppendEntity(pl);
                            tr.AddNewlyCreatedDBObject(pl, true);
                        }
                        var vp = new Viewport();
                        vp.SetDatabaseDefaults();
                        vp.CenterPoint = new Point3d(ccx, ccy, 0);
                        vp.Width = it.Fw;
                        vp.Height = it.Fh;
                        vp.Layer = GkGeo.LayVp;
                        ps.AppendEntity(vp);
                        tr.AddNewlyCreatedDBObject(vp, true);
                        double ang = ViewAng(it);
                        ApplyView(vp, it.Cx, it.Cy, ang, cs, s.TwUp);
                        vp.On = true;
                        vp.Locked = s.VpLock;
                        Stamp(tr, db, vp, it.Cx, it.Cy, it.Fh / cs, ang, cs, it.Name);

                        string tbn = it.Fw >= it.Fh ? s.Bkn : s.Bkd;
                        var tb = PutTitleBlock(tr, ps, ccx, ccy, tbn, it.Fw + 2 * s.Le, it.Fh + 2 * s.Le);
                        sodo?.Put(tr, ps, it.Name, ccx, ccy, it.Fw, it.Fh, tb, tbn);
                        if (lbl && !string.IsNullOrEmpty(it.Name))
                        {
                            var p = new Point3d(ccx, ccy - it.Fh / 2 - s.Th / 2 - 1, 0);
                            var t = new DBText { TextString = it.Name, Height = s.Th, TextStyleId = db.Textstyle, Position = p, Justify = AttachmentPoint.MiddleCenter, AlignmentPoint = p, Layer = GkGeo.LayText };
                            ps.AppendEntity(t);
                            tr.AddNewlyCreatedDBObject(t, true);
                            try { t.AdjustAlignment(db); } catch { }
                        }
                    }
                    tr.Commit();
                }
                // zoom sẵn cho layout: mở tab lên là thấy cả tờ giấy lẫn toàn bộ viewport
                try
                {
                    double zx0 = Math.Min(cxp - aw / 2, xl), zx1 = Math.Max(cxp + aw / 2, xl + totw);
                    double zy0 = Math.Min(cyp - ah / 2, ytop - toth), zy1 = Math.Max(cyp + ah / 2, ytop);
                    double zm = 0.06 * Math.Max(zx1 - zx0, zy1 - zy0);
                    using (var v = ed.GetCurrentView())
                    {
                        v.CenterPoint = new Point2d((zx0 + zx1) / 2, (zy0 + zy1) / 2);
                        v.Width = zx1 - zx0 + 2 * zm;
                        v.Height = zy1 - zy0 + 2 * zm;
                        ed.SetCurrentView(v);
                    }
                }
                catch { }
                return true;
            }
            catch (System.Exception ex)
            {
                Msg($"  ! Không tạo được layout \"{nm}\" - khung này bị BỎ. Lý do: {ex.Message}");
                return false;
            }
        }

        // Khung tên dạng block: chèn vào tâm viewport, tự co giãn cho vừa khổ giấy (hoặc theo tỉ lệ cố định Bscl)
        BlockReference PutTitleBlock(Transaction tr, BlockTableRecord ps, double cx, double cy, string nm, double w, double h)
        {
            if (string.IsNullOrEmpty(nm)) return null;
            var bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
            if (!bt.Has(nm)) { WarnOnce("nb" + nm, $"  ! Không có block \"{nm}\" trong bản vẽ - bỏ qua khung tên."); return null; }
            var btrId = bt[nm];
            var btr = (BlockTableRecord)tr.GetObject(btrId, OpenMode.ForRead);
            if (btr.IsFromExternalReference && !btr.IsResolved) { WarnOnce("xr" + nm, $"  ! Xref \"{nm}\" CHƯA NẠP - bỏ qua khung tên."); return null; }
            var br = new BlockReference(new Point3d(cx, cy, 0), btrId) { Layer = GkGeo.LayPFrame };
            ps.AppendEntity(br);
            tr.AddNewlyCreatedDBObject(br, true);
            AddAtts(tr, br, btrId);
            try
            {
                var ex = br.GeometricExtents;
                double bw = ex.MaxPoint.X - ex.MinPoint.X, bh = ex.MaxPoint.Y - ex.MinPoint.Y;
                double sc = s.Bscl > 0 ? s.Bscl : bw > 1e-9 && bh > 1e-9 ? Math.Min(w / bw, h / bh) : 1.0;
                var c0 = new Point3d((ex.MinPoint.X + ex.MaxPoint.X) / 2, (ex.MinPoint.Y + ex.MaxPoint.Y) / 2, 0);
                if (Math.Abs(sc - 1) > 0.001)
                {
                    br.TransformBy(Matrix3d.Scaling(sc, c0));
                    WarnOnce("sc" + nm, $"  Block \"{nm}\": khổ vẽ {bw:0.#} x {bh:0.#} -> tự co về tỉ lệ {sc:0.####} cho vừa khổ giấy {w:0} x {h:0} mm.");
                }
                ex = br.GeometricExtents;
                var c1 = new Point3d((ex.MinPoint.X + ex.MaxPoint.X) / 2, (ex.MinPoint.Y + ex.MaxPoint.Y) / 2, 0);
                br.TransformBy(Matrix3d.Displacement(new Point3d(cx, cy, 0) - c1));
            }
            catch { }
            return br;
        }

        // Thêm các Attribute theo định nghĩa block cho block vừa chèn
        public static void AddAtts(Transaction tr, BlockReference br, ObjectId btrId)
        {
            foreach (ObjectId oid in (BlockTableRecord)tr.GetObject(btrId, OpenMode.ForRead))
            {
                if (!(tr.GetObject(oid, OpenMode.ForRead) is AttributeDefinition ad) || ad.Constant) continue;
                var ar = new AttributeReference();
                ar.SetAttributeFromBlock(ad, br.BlockTransform);
                ar.TextString = ad.TextString;
                br.AttributeCollection.AppendAttribute(ar);
                tr.AddNewlyCreatedDBObject(ar, true);
            }
        }
    }
}
