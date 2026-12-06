using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using ToolQuyHoach.Common;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Application;

[assembly: CommandClass(typeof(ToolQuyHoach.Commands.XthCommand))]

namespace ToolQuyHoach.Commands
{
    // Cài đặt lệnh XTH (lưu %APPDATA%\ToolQuyHoach\xth.xml)
    public class XthSettings
    {
        public int Mode = 0;       // 0 giống CAD (cộng dồn diện tích từng hatch như Properties chọn nhiều hatch), 1 gộp hatch chồng lấn cùng layer
        public int Src = 0;        // tên đơn vị ở: 0 block mẫu + thuộc tính, 1 tên block bất kỳ, 2 Text/MText, 3 tự đánh số
        public int Dec = 2;        // số lẻ hiển thị trong Excel
        public bool Append = false; // ghi nối tiếp dưới dữ liệu cũ của sheet
        public bool Vert = true;    // bảng dọc: dòng = loại đất, cột = đơn vị ở (false = dòng là đơn vị ở)
    }

    // XTH: thống kê diện tích Hatch (loại đất = layer) theo từng ranh (đơn vị ở) -> bảng ma trận Excel
    public class XthCommand
    {
        internal sealed class Unit
        {
            public Polyline Pl;            // ranh dựng lại ở cao độ 0 (không nằm trong bản vẽ)
            public List<Point2d> Poly;     // đa giác chia nhỏ để xét điểm trong ranh
            public Extents2d Box;
            public double Area;
            public string Name;
            public Dictionary<string, double> ByLayer = new Dictionary<string, double>();
        }

        internal sealed class HatchInfo
        {
            public ObjectId Id;
            public string Layer;
            public Extents2d Box;
            public Region Reg;             // vùng tô thật của hatch (đã trừ lỗ)
            public double RegArea, CadArea;  // diện tích vùng dựng lại / Hatch.Area của CAD (0 = không đọc được)
        }

        [CommandMethod("XTH")]
        public void Xth()
        {
            var doc = AcApp.DocumentManager.MdiActiveDocument;
            var ed = doc.Editor;
            var db = doc.Database;

            var s = SettingsStore.Load<XthSettings>("xth");
            using (var f = new XthForm(s))
                if (AcApp.ShowModalDialog(f) != DialogResult.OK) return;
            SettingsStore.Save("xth", s);

            // 1. block ký hiệu mẫu
            string blkName = null, tagName = null;
            int src = s.Src;
            if (src == 0)
            {
                var po = new PromptEntityOptions("\n>> Chọn 1 BLOCK ký hiệu đơn vị ở (mẫu): ");
                po.SetRejectMessage("\nPhải chọn Block.");
                po.AddAllowedClass(typeof(BlockReference), false);
                var pr = ed.GetEntity(po);
                if (pr.Status != PromptStatus.OK) { ed.WriteMessage("\n>> Không chọn block -> tự đánh số Ranh 1, Ranh 2..."); src = 3; }
                else
                    using (var tr = db.TransactionManager.StartTransaction())
                    {
                        var br = (BlockReference)tr.GetObject(pr.ObjectId, OpenMode.ForRead);
                        blkName = EffName(br, tr);
                        var tags = br.AttributeCollection.Cast<ObjectId>()
                                     .Select(a => tr.GetObject(a, OpenMode.ForRead) as AttributeReference)
                                     .Where(a => a != null).Select(a => a.Tag).Distinct().ToList();
                        tr.Commit();
                        ed.WriteMessage($"\n>> Block ký hiệu: {blkName}");
                        if (tags.Count == 1) tagName = tags[0];
                        else if (tags.Count > 1)
                        {
                            int k = ListPicker.Pick("Chọn THUỘC TÍNH làm tên đơn vị ở", tags);
                            if (k < 0) { ed.WriteMessage("\n>> Đã hủy lệnh."); return; }
                            tagName = tags[k];
                        }
                        else ed.WriteMessage("\n>> Block không có thuộc tính -> dùng TÊN BLOCK làm tên đơn vị ở.");
                    }
            }

            // 2. chọn các ranh
            var sel = ed.GetSelection(new PromptSelectionOptions { MessageForAdding = "\n>> Chọn CÁC ĐƯỜNG BAO (ranh đơn vị ở) - chọn được nhiều: " },
                                      new SelectionFilter(new[] { new TypedValue((int)DxfCode.Start, "LWPOLYLINE,POLYLINE") }));
            if (sel.Status != PromptStatus.OK) { ed.WriteMessage("\n>> Chưa chọn ranh nào."); return; }

            var errIds = new List<ObjectId>();
            var units = Compute(db, ed, sel.Value.GetObjectIds(), s.Mode, src, blkName, tagName, errIds, out int nDup, out int nBadRanh);
            if (units == null) { AcApp.ShowAlertDialog("Không có ranh hợp lệ (polyline cần từ 3 đỉnh)."); return; }

            // 6. Excel
            if (src != 3) units.Sort((a, b) => NatCmp(a.Name, b.Name));
            var layers = units.SelectMany(u => u.ByLayer.Keys).Distinct().ToList();
            layers.Sort(NatCmp);
            try
            {
                dynamic sht = ExcelCommands.PickTargetSheet(ed, "XTH - Chọn nơi xuất bảng diện tích", s.Append);
                if (sht == null) return;
                Write(sht, units, layers, s.Dec, s.Append, s.Vert);
                sht.Activate();
            }
            catch (System.Exception ex) { AcApp.ShowAlertDialog("Lỗi khi ghi Excel: " + ex.Message); return; }

            ed.WriteMessage($"\n>> XONG! {units.Count} đơn vị ở | {layers.Count} loại đất | Chế độ {(s.Mode == 0 ? "GIỐNG CAD (cộng dồn)" : "GỘP CHỒNG LẤN")}" +
                            (nDup > 0 ? $" | Bỏ qua {nDup} hatch trùng khít" : "") +
                            (nBadRanh > 0 ? $" | {nBadRanh} ranh lỗi bị bỏ" : ""));
            if (errIds.Count > 0)
            {
                errIds = errIds.Distinct().ToList();
                ed.SetImpliedSelection(errIds.ToArray());
                ed.WriteMessage($"\n>> Chú ý: {errIds.Count} Hatch không tính được (biên hỏng / tự cắt) -> đang được chọn sẵn để bạn kiểm tra.");
            }
        }


        // Tính diện tích từng loại đất trong từng ranh; null = không có ranh hợp lệ
        internal static List<Unit> Compute(Database db, Editor ed, ObjectId[] ids, int mode, int src, string blkName, string tagName,
                                           List<ObjectId> errIds, out int nDup, out int nBadRanh)
        {
            var units = new List<Unit>();
            var hatches = new List<HatchInfo>();
            nDup = 0; nBadRanh = 0;
            try
            {
                using (var tr = db.TransactionManager.StartTransaction())
                {
                    foreach (var id in ids)
                    {
                        var pl = ToPoly(tr.GetObject(id, OpenMode.ForRead) as Curve);
                        if (pl == null) { nBadRanh++; continue; }
                        var u = new Unit { Pl = pl, Poly = Sample(pl), Area = Math.Abs(pl.Area) };
                        u.Box = BoxOf(u.Poly);
                        units.Add(u);
                    }
                    if (units.Count == 0) return null;

                    // 3. tên đơn vị ở
                    NameUnits(db, tr, units, src, blkName, tagName);

                    // 4. gom hatch trong không gian hiện tại có khung bao chạm vùng các ranh
                    var all = new Extents2d(units.Min(u => u.Box.MinPoint.X), units.Min(u => u.Box.MinPoint.Y),
                                            units.Max(u => u.Box.MaxPoint.X), units.Max(u => u.Box.MaxPoint.Y));
                    var sigs = new HashSet<string>();
                    var space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForRead);
                    foreach (ObjectId hid in space)
                    {
                        if (!hid.ObjectClass.IsDerivedFrom(RXObject.GetClass(typeof(Hatch)))) continue;
                        var h = (Hatch)tr.GetObject(hid, OpenMode.ForRead);
                        Extents2d hb;
                        try { var e = h.GeometricExtents; hb = new Extents2d(e.MinPoint.X, e.MinPoint.Y, e.MaxPoint.X, e.MaxPoint.Y); }
                        catch { continue; }
                        if (!Overlap(hb, all)) continue;
                        if (!units.Any(u => Overlap(hb, u.Box))) continue;
                        var reg = HatchRegion(h);
                        if (reg == null) { errIds.Add(hid); continue; }
                        double ra = 0;
                        try { ra = reg.Area; } catch { }
                        // hatch trùng khít (cùng layer, cùng diện tích, cùng khung) chỉ tính 1 lần
                        string sig = $"{h.Layer}|{ra:F4}|{hb.MinPoint.X:F4}|{hb.MinPoint.Y:F4}|{hb.MaxPoint.X:F4}|{hb.MaxPoint.Y:F4}";
                        if (!sigs.Add(sig)) { nDup++; reg.Dispose(); continue; }
                        double ca = 0;
                        try { ca = h.Area; } catch { }
                        hatches.Add(new HatchInfo { Id = hid, Layer = h.Layer, Box = hb, Reg = reg, RegArea = ra, CadArea = ca });
                    }
                    tr.Commit();
                }

                // 5. tính từng ranh
                var bad = new HashSet<ObjectId>();
                for (int i = 0; i < units.Count; i++)
                {
                    var u = units[i];
                    ed.WriteMessage($"\n>> [{i + 1}/{units.Count}] {u.Name} - đang tính...");
                    using (var ur = PolyRegion(u.Pl))
                    {
                        if (ur == null) { nBadRanh++; continue; }
                        var hs = hatches.Where(h => Overlap(h.Box, u.Box)).ToList();
                        foreach (var grp in hs.GroupBy(h => h.Layer))
                        {
                            double a = 0;
                            if (mode == 1)
                            {
                                // hợp nhất các hatch cùng layer (đã cắt theo ranh) rồi đo 1 lần -> chồng lấn không tính 2 lần
                                Region uni = null;
                                foreach (var h in grp)
                                {
                                    var c = Cut(h.Reg, ur);
                                    if (c == null) { bad.Add(h.Id); continue; }
                                    if (uni == null) { uni = c; continue; }
                                    try { uni.BooleanOperation(BooleanOperationType.BoolUnite, c); }
                                    catch { bad.Add(h.Id); }
                                    c.Dispose();
                                }
                                if (uni != null) { try { a = uni.Area; } catch { } uni.Dispose(); }
                            }
                            else
                                foreach (var h in grp)
                                {
                                    var c = Cut(h.Reg, ur);
                                    if (c == null) { bad.Add(h.Id); continue; }
                                    // giống CAD: hatch nằm trọn trong ranh lấy đúng số Hatch.Area; nằm vắt qua ranh lấy phần nằm trong
                                    try
                                    {
                                        double ci = c.Area;
                                        a += h.CadArea > 0 && h.RegArea > 0 && ci >= h.RegArea * (1 - 1e-7) ? h.CadArea : ci;
                                    }
                                    catch { bad.Add(h.Id); }
                                    c.Dispose();
                                }
                            if (a > 1e-6) u.ByLayer[grp.Key] = a;
                        }
                    }
                }
                errIds.AddRange(bad);
            }
            finally
            {
                foreach (var h in hatches) h.Reg?.Dispose();
                foreach (var u in units) u.Pl.Dispose();
            }
            return units;
        }

        // ---------- tên đơn vị ở ----------
        static void NameUnits(Database db, Transaction tr, List<Unit> units, int src, string blkName, string tagName)
        {
            var items = new List<(Point2d p, string name)>();
            if (src != 3)
            {
                var space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForRead);
                foreach (ObjectId id in space)
                {
                    var o = tr.GetObject(id, OpenMode.ForRead);
                    if ((src == 0 || src == 1) && o is BlockReference br)
                    {
                        string nm = EffName(br, tr);
                        if (src == 0 && !string.Equals(nm, blkName, StringComparison.OrdinalIgnoreCase)) continue;
                        string v = nm;
                        if (src == 0 && tagName != null)
                            foreach (ObjectId aid in br.AttributeCollection)
                                if (tr.GetObject(aid, OpenMode.ForRead) is AttributeReference ar
                                    && string.Equals(ar.Tag, tagName, StringComparison.OrdinalIgnoreCase)) { v = ar.TextString; break; }
                        items.Add((new Point2d(br.Position.X, br.Position.Y), v?.Trim()));
                    }
                    else if (src == 2 && o is DBText t) items.Add((new Point2d(t.Position.X, t.Position.Y), t.TextString?.Trim()));
                    else if (src == 2 && o is MText m) items.Add((new Point2d(m.Location.X, m.Location.Y), m.Text?.Trim()));
                }
            }
            // mỗi ký hiệu thuộc về ranh NHỎ NHẤT chứa nó (ranh lớn bao ranh nhỏ không lấy nhầm tên)
            var got = new Dictionary<Unit, string>();
            foreach (var (p, name) in items)
            {
                if (string.IsNullOrEmpty(name)) continue;
                Unit best = null;
                foreach (var u in units)
                    if (InBox(p, u.Box) && Inside(p, u.Poly) && (best == null || u.Area < best.Area)) best = u;
                if (best != null && !got.ContainsKey(best)) got[best] = name;
            }
            for (int i = 0; i < units.Count; i++)
                units[i].Name = got.TryGetValue(units[i], out var n) ? n : "Ranh " + (i + 1);
        }

        static string EffName(BlockReference br, Transaction tr)
        {
            var btrId = br.IsDynamicBlock ? br.DynamicBlockTableRecord : br.BlockTableRecord;
            return ((BlockTableRecord)tr.GetObject(btrId, OpenMode.ForRead)).Name;
        }

        // ---------- hình học ----------
        // Ranh (LWPolyline / Polyline2d / Polyline3d) -> polyline phẳng ở cao độ 0, khép kín
        static Polyline ToPoly(Curve c)
        {
            var pts = new List<(Point2d p, double b)>();
            if (c is Polyline lw)
            {
                bool flip = lw.Normal.Z < 0;
                for (int i = 0; i < lw.NumberOfVertices; i++)
                {
                    var w = lw.GetPoint3dAt(i);
                    pts.Add((new Point2d(w.X, w.Y), flip ? -lw.GetBulgeAt(i) : lw.GetBulgeAt(i)));
                }
            }
            else if (c is Polyline2d p2)
            {
                bool flip = p2.Normal.Z < 0;
                var tr = p2.Database.TransactionManager.TopTransaction;
                foreach (ObjectId vid in p2)
                {
                    var v = (Vertex2d)tr.GetObject(vid, OpenMode.ForRead);
                    if (v.VertexType == Vertex2dType.SplineControlVertex) continue;
                    var w = p2.VertexPosition(v);
                    pts.Add((new Point2d(w.X, w.Y), flip ? -v.Bulge : v.Bulge));
                }
            }
            else if (c is Polyline3d p3)
            {
                var tr = p3.Database.TransactionManager.TopTransaction;
                foreach (ObjectId vid in p3)
                {
                    var v = (PolylineVertex3d)tr.GetObject(vid, OpenMode.ForRead);
                    if (v.VertexType == Vertex3dType.ControlVertex) continue;
                    pts.Add((new Point2d(v.Position.X, v.Position.Y), 0));
                }
            }
            else return null;
            // bỏ đỉnh cuối trùng đỉnh đầu
            if (pts.Count > 1 && pts[0].p.GetDistanceTo(pts[pts.Count - 1].p) < 1e-8) pts.RemoveAt(pts.Count - 1);
            if (pts.Count < 3) return null;
            var pl = new Polyline();
            for (int i = 0; i < pts.Count; i++) pl.AddVertexAt(i, pts[i].p, pts[i].b, 0, 0);
            pl.Closed = true;
            return pl;
        }

        // Vùng tô của hatch: ghép các vòng biên, vòng nằm trong số lẻ vòng khác là lỗ
        static Region HatchRegion(Hatch h)
        {
            var loops = new List<Polyline>();
            try
            {
                var m = Matrix3d.PlaneToWorld(h.Normal);
                bool flip = h.Normal.Z < 0;
                for (int i = 0; i < h.NumberOfLoops; i++)
                {
                    Polyline pl;
                    try { pl = LoopPoly(h.GetLoopAt(i), m, flip); } catch { pl = null; }
                    if (pl != null) loops.Add(pl);
                }
                if (loops.Count == 0) return null;
                var polys = loops.Select(Sample).ToList();
                var depth = new int[loops.Count];
                for (int i = 0; i < loops.Count; i++)
                {
                    var q = polys[i][0];
                    // điểm thử: giữa cạnh đầu, lệch nhẹ không trùng đỉnh vòng khác
                    if (polys[i].Count > 1) q = new Point2d((polys[i][0].X + polys[i][1].X) / 2, (polys[i][0].Y + polys[i][1].Y) / 2);
                    for (int j = 0; j < loops.Count; j++)
                        if (j != i && Math.Abs(loops[j].Area) > Math.Abs(loops[i].Area) && Inside(q, polys[j])) depth[i]++;
                }
                Region res = null;
                foreach (int i in Enumerable.Range(0, loops.Count).OrderBy(k => depth[k]))
                {
                    var r = PolyRegion(loops[i]);
                    if (r == null) continue;
                    if (res == null) { if (depth[i] % 2 == 0) res = r; else r.Dispose(); continue; }
                    try { res.BooleanOperation(depth[i] % 2 == 0 ? BooleanOperationType.BoolUnite : BooleanOperationType.BoolSubtract, r); } catch { }
                    r.Dispose();
                }
                return res;
            }
            finally { foreach (var p in loops) p.Dispose(); }
        }

        static Polyline LoopPoly(HatchLoop lp, Matrix3d m, bool flip)
        {
            var vs = new List<(Point2d p, double b)>();
            if (lp.IsPolyline)
                foreach (BulgeVertex v in lp.Polyline) vs.Add((v.Vertex, v.Bulge));
            else
            {
                Point2d? last = null;
                foreach (Curve2d c in lp.Curves)
                {
                    Point2d a = c.StartPoint, b = c.EndPoint;
                    bool rev = last.HasValue && last.Value.GetDistanceTo(b) < last.Value.GetDistanceTo(a);
                    var iv = c.GetInterval();
                    double t0 = iv.LowerBound, t1 = iv.UpperBound;
                    if (rev) { var t = a; a = b; b = t; }
                    if (c is LineSegment2d) vs.Add((a, 0));
                    else if (c is CircularArc2d ca)
                    {
                        if (a.GetDistanceTo(b) < 1e-9)
                        {
                            // đường tròn trọn vòng: 2 nửa cung
                            var o = new Point2d(2 * ca.Center.X - a.X, 2 * ca.Center.Y - a.Y);
                            vs.Add((a, 1)); vs.Add((o, 1));
                        }
                        else
                        {
                            var mid = c.EvaluatePoint((t0 + t1) / 2);
                            vs.Add((a, ArcBulge(a, b, mid)));
                        }
                    }
                    else
                    {
                        // elip / spline: chia nhỏ
                        const int n = 48;
                        for (int k = 0; k < n; k++)
                        {
                            double t = rev ? t1 - (t1 - t0) * k / n : t0 + (t1 - t0) * k / n;
                            vs.Add((c.EvaluatePoint(t), 0));
                        }
                    }
                    last = b;
                }
            }
            if (vs.Count > 1 && vs[0].p.GetDistanceTo(vs[vs.Count - 1].p) < 1e-8) vs.RemoveAt(vs.Count - 1);
            if (vs.Count < 2 || (vs.Count == 2 && vs.All(v => Math.Abs(v.b) < 1e-12))) return null;
            var pl = new Polyline();
            for (int i = 0; i < vs.Count; i++)
            {
                var w = new Point3d(vs[i].p.X, vs[i].p.Y, 0).TransformBy(m);
                pl.AddVertexAt(i, new Point2d(w.X, w.Y), flip ? -vs[i].b : vs[i].b, 0, 0);
            }
            pl.Closed = true;
            return pl;
        }

        // bulge của cung a -> b đi qua điểm mid (dương = ngược chiều kim đồng hồ)
        static double ArcBulge(Point2d a, Point2d b, Point2d mid)
        {
            double L = a.GetDistanceTo(b);
            if (L < 1e-12) return 0;
            double cr = (b.X - a.X) * (mid.Y - a.Y) - (b.Y - a.Y) * (mid.X - a.X);
            double sag = Math.Abs(cr) / L;
            return (cr < 0 ? 1 : -1) * 2 * sag / L;
        }

        static Region PolyRegion(Polyline pl)
        {
            try
            {
                var col = new DBObjectCollection { pl };
                var rs = Region.CreateFromCurves(col);
                Region best = null;
                foreach (DBObject o in rs)
                {
                    var r = (Region)o;
                    if (best == null) best = r;
                    else { try { best.BooleanOperation(BooleanOperationType.BoolUnite, r); } catch { } r.Dispose(); }
                }
                return best;
            }
            catch { return null; }
        }

        // phần chung hatch ∩ ranh (bản sao, không đụng vùng gốc); null = lỗi
        static Region Cut(Region hatch, Region ranh)
        {
            Region c = null, k = null;
            try
            {
                c = (Region)hatch.Clone();
                k = (Region)ranh.Clone();
                c.BooleanOperation(BooleanOperationType.BoolIntersect, k);
                return c;
            }
            catch { c?.Dispose(); return null; }
            finally { k?.Dispose(); }
        }

        static List<Point2d> Sample(Polyline pl)
        {
            var res = new List<Point2d>();
            int n = pl.NumberOfVertices;
            for (int i = 0; i < n; i++)
            {
                res.Add(pl.GetPoint2dAt(i));
                if (Math.Abs(pl.GetBulgeAt(i)) < 1e-9 || (!pl.Closed && i == n - 1)) continue;
                for (int k = 1; k < 16; k++)
                {
                    var q = pl.GetPointAtParameter(i + k / 16.0);
                    res.Add(new Point2d(q.X, q.Y));
                }
            }
            return res;
        }

        static Extents2d BoxOf(List<Point2d> p) =>
            new Extents2d(p.Min(q => q.X), p.Min(q => q.Y), p.Max(q => q.X), p.Max(q => q.Y));

        static bool Overlap(Extents2d a, Extents2d b) =>
            a.MinPoint.X <= b.MaxPoint.X && b.MinPoint.X <= a.MaxPoint.X && a.MinPoint.Y <= b.MaxPoint.Y && b.MinPoint.Y <= a.MaxPoint.Y;

        static bool InBox(Point2d p, Extents2d b) =>
            p.X >= b.MinPoint.X && p.X <= b.MaxPoint.X && p.Y >= b.MinPoint.Y && p.Y <= b.MaxPoint.Y;

        static bool Inside(Point2d p, List<Point2d> poly)
        {
            bool ins = false;
            for (int i = 0, j = poly.Count - 1; i < poly.Count; j = i++)
            {
                var a = poly[i]; var b = poly[j];
                if ((a.Y > p.Y) != (b.Y > p.Y) && p.X < (b.X - a.X) * (p.Y - a.Y) / (b.Y - a.Y) + a.X) ins = !ins;
            }
            return ins;
        }

        // so sánh tự nhiên: "Ô 2" < "Ô 10"
        static readonly Regex RxTok = new Regex(@"\d+|\D+");
        static int NatCmp(string a, string b)
        {
            var ta = RxTok.Matches(a ?? "").Cast<Match>().Select(m => m.Value).ToList();
            var tb = RxTok.Matches(b ?? "").Cast<Match>().Select(m => m.Value).ToList();
            for (int i = 0; i < Math.Min(ta.Count, tb.Count); i++)
            {
                int c;
                if (char.IsDigit(ta[i][0]) && char.IsDigit(tb[i][0]))
                {
                    c = ta[i].TrimStart('0').Length.CompareTo(tb[i].TrimStart('0').Length);
                    if (c == 0) c = string.CompareOrdinal(ta[i].TrimStart('0'), tb[i].TrimStart('0'));
                }
                else c = string.Compare(ta[i], tb[i], StringComparison.CurrentCultureIgnoreCase);
                if (c != 0) return c;
            }
            return ta.Count.CompareTo(tb.Count);
        }

        // ---------- ghi bảng ma trận ----------
        static void Write(dynamic sht, List<Unit> units, List<string> layers, int dec, bool append, bool vert)
        {
            int r0 = 1;
            if (append)
            {
                try
                {
                    dynamic ur = sht.UsedRange;
                    int last = (int)ur.Row + (int)ur.Rows.Count - 1;
                    if (last > 1 || sht.Cells[1, 1].Value2 != null) r0 = last + 2;
                }
                catch { }
            }
            int nc = layers.Count + 3, nr = units.Count + 2;
            var arr = new object[nr, nc];
            arr[0, 0] = "ĐƠN VỊ Ở";
            for (int c = 0; c < layers.Count; c++) arr[0, c + 1] = layers[c];
            arr[0, nc - 2] = "TỔNG HATCH";
            arr[0, nc - 1] = "DIỆN TÍCH RANH";
            var colTot = new double[layers.Count];
            double totH = 0, totR = 0;
            for (int i = 0; i < units.Count; i++)
            {
                var u = units[i];
                arr[i + 1, 0] = u.Name;
                double t = 0;
                for (int c = 0; c < layers.Count; c++)
                    if (u.ByLayer.TryGetValue(layers[c], out double v))
                    {
                        v = Math.Round(v, 4);
                        arr[i + 1, c + 1] = v;
                        t += v;
                        colTot[c] += v;
                    }
                arr[i + 1, nc - 2] = t;
                arr[i + 1, nc - 1] = Math.Round(u.Area, 4);
                totH += t;
                totR += u.Area;
            }
            arr[nr - 1, 0] = "TỔNG CỘNG";
            for (int c = 0; c < layers.Count; c++) arr[nr - 1, c + 1] = colTot[c];
            arr[nr - 1, nc - 2] = totH;
            arr[nr - 1, nc - 1] = Math.Round(totR, 4);

            if (vert)
            {
                // bảng dọc: mỗi DÒNG 1 loại đất, mỗi CỘT 1 đơn vị ở (xoay bảng)
                arr[0, 0] = "LOẠI ĐẤT";
                var t = new object[nc, nr];
                for (int r = 0; r < nr; r++)
                    for (int c = 0; c < nc; c++) t[c, r] = arr[r, c];
                arr = t;
                (nr, nc) = (nc, nr);
            }

            dynamic C(int r, int c) => sht.Cells[r0 + r, c + 1];
            sht.Range[C(0, 0), C(nr - 1, 0)].NumberFormat = "@";     // tên đơn vị ở / loại đất luôn là chữ ("01" không mất số 0)
            sht.Range[C(0, 0), C(0, nc - 1)].NumberFormat = "@";
            dynamic app = sht.Application;
            string ds = app.International[3], ts = app.International[4];
            sht.Range[C(1, 1), C(nr - 1, nc - 1)].NumberFormatLocal = "#" + ts + "##0" + (dec > 0 ? ds + new string('0', dec) : "");
            sht.Range[C(0, 0), C(nr - 1, nc - 1)].Value2 = arr;
            sht.Range[C(0, 0), C(0, nc - 1)].Font.Bold = true;
            sht.Range[C(nr - 1, 0), C(nr - 1, nc - 1)].Font.Bold = true;
            if (vert)
            {
                sht.Range[C(nr - 2, 0), C(nr - 2, nc - 1)].Font.Bold = true;   // TỔNG HATCH
                sht.Range[C(0, nc - 1), C(nr - 1, nc - 1)].Font.Bold = true;   // cột TỔNG CỘNG
            }
            sht.Range[C(0, 0), C(nr - 1, nc - 1)].Borders.LineStyle = 1;
            sht.Columns.AutoFit();
        }
    }

    internal sealed class XthForm : Form
    {
        public XthForm(XthSettings s)
        {
            FormKit.Setup(this, "Thống kê diện tích Hatch theo ranh (XTH)");
            var root = new TableLayoutPanel { ColumnCount = 1, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink };
            var g = FormKit.Grid();
            var cMode = FormKit.Combo(g, "Cách tính:", new[]
            {
                "GIỐNG CAD - cộng dồn diện tích từng Hatch (như chọn nhiều Hatch xem Properties)", "GỘP CHỒNG LẤN - phần Hatch cùng layer đè nhau chỉ tính 1 lần"
            }, s.Mode, 320);
            var cSrc = FormKit.Combo(g, "Tên đơn vị ở lấy từ:", new[]
            {
                "Block ký hiệu trong ranh (chọn block mẫu + thuộc tính)", "Tên Block bất kỳ nằm trong ranh", "Text / Mtext nằm trong ranh", "Tự đánh số: Ranh 1, Ranh 2..."
            }, s.Src, 320);
            var cDec = FormKit.Combo(g, "Số lẻ trong Excel:", new[] { "0", "1", "2", "3", "4" }, s.Dec, 80);
            var cVert = FormKit.Combo(g, "Kiểu bảng:", new[]
            {
                "DỌC - mỗi dòng 1 loại đất, mỗi cột 1 đơn vị ở", "NGANG - mỗi dòng 1 đơn vị ở, mỗi cột 1 loại đất"
            }, s.Vert ? 0 : 1, 320);
            var cApp = FormKit.Check(g, "Ghi nối tiếp dưới dữ liệu cũ của sheet (bỏ tick = xóa sheet rồi ghi)", s.Append);
            FormKit.Note(g, "Bảng có thêm TỔNG HATCH, DIỆN TÍCH RANH và TỔNG CỘNG. Hatch chỉ nằm 1 phần trong ranh thì chỉ tính phần nằm trong.");
            root.Controls.Add(FormKit.Group("Tùy chọn", g));
            root.Controls.Add(FormKit.OkCancel(this, () =>
            {
                s.Mode = cMode.SelectedIndex;
                s.Src = cSrc.SelectedIndex;
                s.Dec = cDec.SelectedIndex;
                s.Append = cApp.Checked;
                s.Vert = cVert.SelectedIndex == 0;
            }));
            Controls.Add(root);
            Theme.Apply(this);
        }
    }
}