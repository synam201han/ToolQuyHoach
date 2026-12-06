using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;

namespace ToolQuyHoach.Gk
{
    // Chế độ "RẢI KHUNG MỚI": chọn ranh / tim tuyến -> chia khung -> vẽ khung + số hiệu bên Model -> tạo layout
    internal sealed class GkRaiMoi
    {
        readonly Document doc;
        readonly Database db;
        readonly Editor ed;
        readonly GkSettings s;
        readonly SdCfg sd;

        public GkRaiMoi(Document doc, GkSettings s, SdCfg sd)
        {
            this.doc = doc;
            db = doc.Database;
            ed = doc.Editor;
            this.s = s;
            this.sd = sd;
        }

        void Msg(string m) => ed.WriteMessage("\n" + m);

        Point3d Wcs(Point3d p) => p.TransformBy(ed.CurrentUserCoordinateSystem);

        // ---------------------------- đọc đường ----------------------------

        // Lấy mẫu n đoạn đều theo chiều dài rồi nhân ma trận
        static List<Cell> Sample(Curve c, int n, Matrix3d xf)
        {
            var o = new List<Cell>();
            double L;
            try { L = c.GetDistanceAtParameter(c.EndParam); } catch { return o; }
            if (L <= 1e-9) return o;
            for (int i = 0; i <= n; i++)
                try
                {
                    var p = c.GetPointAtDist(Math.Min(L, L * i / n)).TransformBy(xf);
                    o.Add(new Cell(p.X, p.Y));
                }
                catch { }
            return o;
        }

        static double Area(List<Cell> p)
        {
            double a = 0;
            for (int i = 0; i < p.Count; i++)
            {
                var q = p[(i + 1) % p.Count];
                a += p[i].X * q.Y - q.X * p[i].Y;
            }
            return Math.Abs(a) / 2;
        }

        // Đường kín trong xref / block: ưu tiên đường NHỎ NHẤT chứa điểm click, không có thì đường LỚN NHẤT
        List<Cell> RanhIn(Transaction tr, BlockReference br, Point3d pk)
        {
            var found = new List<(Curve c, Matrix3d xf)>();
            int n = 0;
            void Walk(ObjectId btrId, Matrix3d xf, int dep)
            {
                var btr = (BlockTableRecord)tr.GetObject(btrId, OpenMode.ForRead);
                if (btr.IsFromExternalReference && !btr.IsResolved) return;
                foreach (ObjectId id in btr)
                {
                    if (++n > 200000) return;
                    var e = tr.GetObject(id, OpenMode.ForRead);
                    if (e is BlockReference nb && dep < 3) Walk(nb.BlockTableRecord, xf * nb.BlockTransform, dep + 1);
                    else if (e is Curve c && (e is Polyline || e is Polyline2d || e is Circle || e is Ellipse || e is Spline) && c.Closed) found.Add((c, xf));
                }
            }
            Walk(br.BlockTableRecord, br.BlockTransform, 0);
            if (n > 200000) Msg("  ! Xref / block quá lớn: chỉ quét 200000 đối tượng đầu.");

            (Curve c, Matrix3d xf)? inside = null, big = null;
            double ia = 0, ba = 0;
            foreach (var f in found)
            {
                var pts = Sample(f.c, 64, f.xf);     // lấy mẫu thưa để chọn cho nhanh
                if (pts.Count < 4) continue;
                double a = Area(pts);
                if (Tiler.PtInPoly(pk.X, pk.Y, pts) && (inside == null || a < ia)) { inside = f; ia = a; }
                if (big == null || a > ba) { big = f; ba = a; }
            }
            var pick = inside ?? big;
            return pick != null ? Sample(pick.Value.c, 1500, pick.Value.xf) : null;
        }

        // Chọn vùng: đường ranh kín (kể cả trong xref / block) hoặc Enter để pick 2 điểm. false = hủy
        bool GetRegion(out List<Cell> poly, out double x0, out double y0, out double x1, out double y1)
        {
            poly = null;
            x0 = y0 = x1 = y1 = 0;
            Msg("Chọn đường RANH kín (pline/circle/spline) hoặc Enter để pick 2 điểm:");
            Msg("  (Chọn cả XREF / BLOCK cũng được - lệnh tự lấy đường kín bên trong.)");
            var r = ed.GetEntity(new PromptEntityOptions("\n>> Chọn ranh: ") { AllowNone = true });
            if (r.Status == PromptStatus.OK)
            {
                using (var tr = db.TransactionManager.StartTransaction())
                {
                    var e = (Entity)tr.GetObject(r.ObjectId, OpenMode.ForRead);
                    if (e is BlockReference br)
                    {
                        Msg("Đang đọc đường kín trong xref/block ...");
                        var pts = RanhIn(tr, br, Wcs(r.PickedPoint));
                        if (pts != null && pts.Count > 3)
                        {
                            poly = pts;
                            Msg($"  -> Lấy đường kín trong xref/block ({pts.Count} điểm).");
                        }
                        else Msg("! Không thấy đường kín nào trong xref/block - sẽ dùng khung bao của nó.");
                    }
                    else if (e is Curve c)
                    {
                        var pts = Sample(c, 1500, Matrix3d.Identity);
                        if (pts.Count > 3) poly = pts;
                        else Msg("! Đối tượng không đọc được hình dạng - sẽ dùng khung bao.");
                    }
                    else Msg("! Đối tượng không đọc được hình dạng - sẽ dùng khung bao.");

                    if (poly != null)
                    {
                        x0 = poly.Min(p => p.X); y0 = poly.Min(p => p.Y);
                        x1 = poly.Max(p => p.X); y1 = poly.Max(p => p.Y);
                    }
                    else
                    {
                        Extents3d ex;
                        try { ex = e.GeometricExtents; }
                        catch { Msg("! Không đọc được khung bao của đối tượng."); return false; }
                        x0 = ex.MinPoint.X; y0 = ex.MinPoint.Y; x1 = ex.MaxPoint.X; y1 = ex.MaxPoint.Y;
                    }
                    tr.Commit();
                }
                return true;
            }
            if (r.Status != PromptStatus.None) return false;
            var p1 = ed.GetPoint("\nĐiểm góc thứ nhất: ");
            if (p1.Status != PromptStatus.OK) return false;
            var p2 = ed.GetCorner("\nĐiểm góc đối diện: ", p1.Value);
            if (p2.Status != PromptStatus.OK) return false;
            Point3d a = Wcs(p1.Value), b = Wcs(p2.Value);
            x0 = Math.Min(a.X, b.X); y0 = Math.Min(a.Y, b.Y);
            x1 = Math.Max(a.X, b.X); y1 = Math.Max(a.Y, b.Y);
            return x1 > x0 && y1 > y0;
        }

        // Hộp bao mọi đối tượng bên Model (trừ khung GK): không có đường ranh thì khung phải chạm đối tượng mới giữ
        Func<double, double, double, double, bool> ObjectHit()
        {
            var boxes = new List<Extents3d>();
            using (var tr = db.TransactionManager.StartTransaction())
            {
                var skip = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { GkGeo.LayFrame, GkGeo.LayText, GkGeo.LayPFrame };
                foreach (ObjectId id in (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForRead))
                {
                    var e = (Entity)tr.GetObject(id, OpenMode.ForRead);
                    if (skip.Contains(e.Layer)) continue;
                    try { boxes.Add(e.GeometricExtents); } catch { }
                }
                tr.Commit();
            }
            return (a0, b0, a1, b1) => boxes.Any(x => x.MinPoint.X <= a1 && x.MaxPoint.X >= a0 && x.MinPoint.Y <= b1 && x.MaxPoint.Y >= b0);
        }

        // ---------------------------- tim tuyến ----------------------------

        // Đỉnh của tuyến thẳng gãy khúc; có cung / đường cong thì null (đi theo đường cong thật)
        static List<Cell> RouteVerts(Curve c)
        {
            var o = new List<Cell>();
            void Add(Point3d p) => o.Add(new Cell(p.X, p.Y));
            switch (c)
            {
                case Line ln:
                    Add(ln.StartPoint);
                    Add(ln.EndPoint);
                    return o;
                case Polyline pl:
                    for (int i = 0; i < pl.NumberOfVertices; i++)
                    {
                        if (Math.Abs(pl.GetBulgeAt(i)) > 1e-8 && (i < pl.NumberOfVertices - 1 || pl.Closed)) return null;
                        Add(pl.GetPoint3dAt(i));
                    }
                    if (pl.Closed && o.Count > 0) o.Add(o[0]);
                    return o;
                case Polyline2d _:
                case Polyline3d _:
                    try
                    {
                        int end = (int)Math.Round(c.EndParam);
                        for (int i = 0; i <= end; i++)
                        {
                            var a = c.GetPointAtParameter(i);
                            Add(a);
                            if (i == end) break;
                            var b = c.GetPointAtParameter(i + 1);
                            if (c.GetPointAtParameter(i + 0.5).DistanceTo(a + (b - a) / 2) > 1e-6 * Math.Max(1.0, a.DistanceTo(b))) return null;
                        }
                        return o;
                    }
                    catch { return null; }
                default:
                    return null;
            }
        }

        static RouteSrc RouteOf(Curve c)
        {
            double L = c.GetDistanceAtParameter(c.EndParam);
            return new RouteSrc
            {
                Verts = RouteVerts(c),
                Length = L,
                At = d =>
                {
                    var p = c.GetPointAtDist(Math.Max(0, Math.Min(L, d)));
                    return new Cell(p.X, p.Y);
                }
            };
        }

        static bool IsRoute(DBObject e) => e is Line || e is Arc || e is Polyline || e is Polyline2d || e is Polyline3d || e is Spline;

        // Tim tuyến trong xref / block: đường gần điểm click nhất, trả về bản sao đã nhân ma trận (WCS)
        Curve RouteIn(Transaction tr, BlockReference br, Point3d pk)
        {
            Curve best = null;
            Matrix3d bestXf = Matrix3d.Identity;
            double bd = double.MaxValue;
            int n = 0;
            void Walk(ObjectId btrId, Matrix3d xf, int dep)
            {
                var btr = (BlockTableRecord)tr.GetObject(btrId, OpenMode.ForRead);
                if (btr.IsFromExternalReference && !btr.IsResolved) return;
                var lp = pk.TransformBy(xf.Inverse());
                foreach (ObjectId id in btr)
                {
                    if (++n > 200000) return;
                    var e = tr.GetObject(id, OpenMode.ForRead);
                    if (e is BlockReference nb && dep < 3) Walk(nb.BlockTableRecord, xf * nb.BlockTransform, dep + 1);
                    else if (IsRoute(e))
                        try
                        {
                            // so khoảng cách ở hệ WCS để khỏi lệch khi block lồng có tỉ lệ khác nhau
                            double d = ((Curve)e).GetClosestPointTo(lp, false).TransformBy(xf).DistanceTo(pk);
                            if (d < bd) { bd = d; best = (Curve)e; bestXf = xf; }
                        }
                        catch { }
                }
            }
            Walk(br.BlockTableRecord, br.BlockTransform, 0);
            if (best == null) { Msg("! Không thấy đường nào trong xref/block."); return null; }
            try
            {
                var c = (Curve)best.GetTransformedCopy(bestXf);
                Msg("  -> Lấy đường tim gần nhất bên trong xref/block.");
                return c;
            }
            catch
            {
                Msg("! Xref/block này chèn khác tỉ lệ X/Y nên không đọc được TIM TUYẾN bên trong." +
                    "\n  Dùng NCOPY copy đường tim ra bản vẽ rồi chọn lại.");
                return null;
            }
        }

        // ---------------------------- chạy ----------------------------

        public void Run()
        {
            double f = s.UnitM ? 0.001 : 1.0;
            double pwe = Math.Max(1, s.Pw - 2 * s.Le), phe = Math.Max(1, s.Ph - 2 * s.Le);
            double ovm = s.Ov * s.Scale * f, twA = pwe * s.Scale * f, thA = phe * s.Scale * f;
            var tiler = new Tiler { Opt = s.Opt, Absb = s.Absb };
            string mode = s.Ori;
            List<Tile> tiles;

            if (mode == "TUYEN")
            {
                var r = ed.GetEntity("\nChọn TIM TUYẾN (pline/line/arc/spline): ");
                if (r.Status != PromptStatus.OK) { Msg("Đã hủy."); return; }
                using (var tr = db.TransactionManager.StartTransaction())
                {
                    var e = tr.GetObject(r.ObjectId, OpenMode.ForRead);
                    Curve c = null, copy = null;
                    if (e is BlockReference br) c = copy = RouteIn(tr, br, Wcs(r.PickedPoint));
                    else if (IsRoute(e)) c = (Curve)e;
                    else Msg("! Đối tượng này không phải đường (pline/line/arc/spline).");
                    if (c == null) { Msg("Đã hủy."); return; }
                    try
                    {
                        double? rs = null;
                        if (s.Anc)
                        {
                            var pa = ed.GetPoint("\nChọn TÂM của TRANG ĐẦU TIÊN trên tuyến: ");
                            if (pa.Status == PromptStatus.OK)
                                rs = c.GetDistAtPoint(c.GetClosestPointTo(Wcs(pa.Value), false));
                        }
                        Msg("Đang tính phương án chia khung ...");
                        tiles = tiler.MakeTiles(mode, null, 0, 0, 0, 0, twA, thA, ovm, null, RouteOf(c), rs);
                    }
                    finally { copy?.Dispose(); }
                    tr.Commit();
                }
            }
            else
            {
                if (!GetRegion(out var poly, out var x0, out var y0, out var x1, out var y1)) { Msg("Đã hủy."); return; }
                if (mode == "DAI" && poly == null)
                {
                    Msg("! Không có ranh kín - chuyển sang lưới thẳng hàng.");
                    mode = "AUTO";
                }
                List<Cell> cells = null;
                if (poly != null)
                {
                    Msg("Đang quét ranh ...");
                    cells = Tiler.NeedCells(poly, x0, y0, x1, y1, Tiler.CellSize(x1 - x0, y1 - y0, twA, thA));
                }
                else tiler.Hit = ObjectHit();
                Cell? apt = null;
                if (s.Anc)
                {
                    var pa = ed.GetPoint("\nChọn TÂM của TRANG ĐẦU TIÊN: ");
                    if (pa.Status == PromptStatus.OK)
                    {
                        var w = Wcs(pa.Value);
                        apt = new Cell(w.X, w.Y);
                    }
                }
                Msg("Đang tính phương án chia khung ...");
                tiles = tiler.MakeTiles(mode, cells, x0, y0, x1, y1, twA, thA, ovm, apt, null, null);
                if (tiler.LastUncovered > 0)
                    Msg($"  ! Còn {tiler.LastUncovered} điểm đất chưa có khung phủ - kiểm tra lại vùng chọn hoặc khổ giấy.");
            }

            if (tiles.Count == 0) { Msg("Không có khung nào được tạo (vùng chọn không có đối tượng?)."); return; }

            // xem trước: vẽ tạm trên màn hình, hỏi rồi mới vẽ thật
            if (s.Prev && !Preview(tiles)) { Msg("Đã hủy, chưa vẽ gì."); return; }

            var data = DrawTiles(tiles, f);
            if (s.MkLay)
            {
                Msg($"Đang tạo layout ({(s.NPer > 1 ? s.NPer + " khung / layout" : "1 khung / layout")}) ...");
                int made;
                using (doc.LockDocument())
                    made = new GkLayouts(doc, s, sd).Build(data, 1.0 / (s.Scale * f));
                try { LayoutManager.Current.CurrentLayout = "Model"; } catch { }
                Msg($">> Hoàn tất: {tiles.Count} khung + {made} layout.");
            }
            else Msg($">> Hoàn tất: {tiles.Count} khung.");
        }

        bool Preview(List<Tile> tiles)
        {
            var w2u = ed.CurrentUserCoordinateSystem.Inverse();
            foreach (var r in tiles)
            {
                var p = r.Corners();
                for (int i = 0; i < 4; i++)
                {
                    var a = new Point3d(p[i].X, p[i].Y, 0).TransformBy(w2u);
                    var b = new Point3d(p[(i + 1) % 4].X, p[(i + 1) % 4].Y, 0).TransformBy(w2u);
                    ed.DrawVector(a, b, 1, true);
                }
            }
            var kw = new PromptKeywordOptions($"\n--- Xem trước: {tiles.Count} tờ giấy --- Vẽ khung [Co/Khong] <Co>: ") { AllowNone = true };
            kw.Keywords.Add("Co");
            kw.Keywords.Add("Khong");
            var r2 = ed.GetKeywords(kw);
            ed.Regen();      // xóa hình vẽ tạm
            return r2.Status == PromptStatus.None || (r2.Status == PromptStatus.OK && r2.StringResult == "Co");
        }

        // Vẽ khung + số hiệu bên Model. Số hiệu xoay đúng góc xem của tờ giấy để trên layout luôn đọc xuôi
        List<SheetItem> DrawTiles(List<Tile> tiles, double f)
        {
            var data = new List<SheetItem>();
            double cs = 1.0 / (s.Scale * f), ht = s.Th * s.Scale * f;
            using (var tr = db.TransactionManager.StartTransaction())
            {
                GkLayouts.MkLayer(tr, db, GkGeo.LayFrame, 1, true);
                GkLayouts.MkLayer(tr, db, GkGeo.LayText, 2, true);
                var space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
                int cnt = s.Start - 1;
                foreach (var r in tiles)
                {
                    cnt++;
                    string no = s.Pre + (cnt < 10 ? "0" : "") + cnt;
                    var pl = new Polyline();
                    var c = r.Corners();
                    for (int i = 0; i < 4; i++) pl.AddVertexAt(i, new Point2d(c[i].X, c[i].Y), 0, 0, 0);
                    pl.Closed = true;
                    pl.Layer = GkGeo.LayFrame;
                    space.AppendEntity(pl);
                    tr.AddNewlyCreatedDBObject(pl, true);

                    if (s.Lbl)   // bỏ tick "Ghi chữ số hiệu": số hiệu chỉ dùng đặt tên layout
                    {
                        var p = new Point3d(r.Cx, r.Cy, 0);
                        var t = new DBText
                        {
                            TextString = no, Height = ht, TextStyleId = db.Textstyle, Position = p,
                            Justify = AttachmentPoint.MiddleCenter, AlignmentPoint = p,
                            Rotation = GkLayouts.ViewTwist(r.A, s.TwUp), Layer = GkGeo.LayText
                        };
                        space.AppendEntity(t);
                        tr.AddNewlyCreatedDBObject(t, true);
                        try { t.AdjustAlignment(db); } catch { }
                    }

                    data.Add(new SheetItem { Name = no, Cx = r.Cx, Cy = r.Cy, Ang = r.A, Fw = r.W * cs, Fh = r.H * cs });
                }
                tr.Commit();
            }
            return data;
        }
    }
}
