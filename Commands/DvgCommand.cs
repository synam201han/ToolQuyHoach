using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Application;

[assembly: CommandClass(typeof(ToolQuyHoach.Commands.DvgCommand))]

namespace ToolQuyHoach.Commands
{
    // DVG: dim vát góc. Tìm các cạnh vát trên polyline (cạnh thẳng ngắn nối 2 cạnh thẳng dài, mỗi đầu bẻ < 75 độ),
    // đo từ ĐỈNH ẢO (giao 2 cạnh dài kéo dài) tới đầu cạnh vát = vát bao nhiêu mét.
    // Mỗi góc 2 dim (2 cạnh ảo), đường dim nằm trên cạnh ảo, chữ phía ngoài. Dim theo kiểu Dim hiện hành.
    public class DvgCommand
    {
        [CommandMethod("DVG", CommandFlags.Modal | CommandFlags.UsePickSet)]
        public void Dvg()
        {
            var doc = AcApp.DocumentManager.MdiActiveDocument;
            var ed = doc.Editor;
            try { Go(doc.Database, ed); }
            catch (System.Exception ex) { ed.WriteMessage("\nLỗi DVG: " + ex.Message); }
        }

        static double Cross(Vector2d a, Vector2d b) => a.X * b.Y - a.Y * b.X;

        static Point2d F2(Point3d p) => new Point2d(p.X, p.Y);

        internal static double TextH(Database db)
        {
            double scale = db.Dimscale > 0 ? db.Dimscale : 1;
            double h = db.Dimtxt * scale;
            return h > 0 ? h : 2.5;
        }

        static void Go(Database db, Editor ed)
        {
            var sel = ed.SelectImplied();
            if (sel.Status == PromptStatus.OK) { ed.SetImpliedSelection(new ObjectId[0]); Auto(db, ed, sel); return; }
            ByEdges(db, ed);
        }

        // chọn 2 cạnh (line / cạnh pline, trong block cũng được): đỉnh ảo = giao 2 cạnh kéo dài, dim tới đầu gần đỉnh ảo của mỗi cạnh
        static void ByEdges(Database db, Editor ed)
        {
            int n = 0;
            while (true)
            {
                var o1 = new PromptNestedEntityOptions("\nClick CẠNH VÁT (hoặc cạnh thứ 1 của góc) hoặc [Tudong] <kết thúc>: ") { AllowNone = true };
                o1.Keywords.Add("Tudong");
                o1.AppendKeywordsToMessage = false;
                var r1 = ed.GetNestedEntity(o1);
                if (r1.Status == PromptStatus.Keyword)
                {
                    var sel = ed.GetSelection(new PromptSelectionOptions { MessageForAdding = "\nQuét / chọn các polyline, line, arc để tự tìm góc vát / góc bo: " },
                                              new SelectionFilter(new[] { new TypedValue((int)DxfCode.Start, "LWPOLYLINE,POLYLINE,LINE,ARC") }));
                    if (sel.Status == PromptStatus.OK) Auto(db, ed, sel);
                    return;
                }
                if (r1.Status != PromptStatus.OK) break;
                // click trúng cung (ARC / đoạn cong polyline): là GÓC BO khi 2 đầu cung nối vào 2 cạnh dài hơn nó,
                // còn lại là CẠNH BÊN CONG (mép đường cong) -> hỏi cạnh thứ 2 như cạnh thẳng
                PromptNestedEntityResult r2 = null;
                bool arcPick = ArcPicked(db, r1, ed);
                if (arcPick)
                    using (var tr = db.TransactionManager.StartTransaction())
                    {
                        var lg = Legs(tr, r1, ed);
                        arcPick = lg != null && lg.Value.c0.GetDistanceTo(lg.Value.c1) <= Math.Min(Chord(lg.Value.l0), Chord(lg.Value.l1)) + 1e-9;
                        tr.Commit();
                    }
                if (!arcPick)
                {
                    r2 = ed.GetNestedEntity(new PromptNestedEntityOptions("\nClick CẠNH THỨ 2 <Enter = cạnh vừa click là cạnh vát / góc bo>: ") { AllowNone = true });
                    if (r2.Status != PromptStatus.OK && r2.Status != PromptStatus.None) break;
                }
                using (var tr = db.TransactionManager.StartTransaction())
                {
                    (Point2d, Point2d)? s1, s2;
                    Point2d? Pc = null;      // đỉnh ảo theo cạnh kéo dài đúng hình (cạnh cong theo đường tròn)
                    if (arcPick || r2.Status == PromptStatus.None)
                    {
                        // cạnh vát: 2 cạnh bên = 2 đoạn (thẳng hoặc cong) nối vào 2 đầu cạnh vát
                        var legs = Legs(tr, r1, ed);
                        if (legs == null) { ed.WriteMessage("\n>> Không tìm thấy 2 cạnh nối vào 2 đầu cạnh vát -> click lần lượt 2 cạnh bên."); tr.Commit(); continue; }
                        var (l0, l1, c0, c1) = legs.Value;
                        s1 = LegLine(l0, (c0, c0, 0)); s2 = LegLine(l1, (c1, c1, 0));
                        if (Math.Abs(l0.bu) > 1e-9 || Math.Abs(l1.bu) > 1e-9) Pc = Corner(l0, l1, c0, c1);
                    }
                    else
                    {
                        // 2 cạnh bên (thẳng hoặc cong): cạnh cong lấy TIẾP TUYẾN tại đầu gần cạnh kia
                        var p1 = Piece(tr, r1, ed); var p2 = Piece(tr, r2, ed);
                        if (p1 == null || p2 == null) { s1 = s2 = null; }
                        else
                        {
                            s1 = LegLine(p1.Value, p2.Value); s2 = LegLine(p2.Value, p1.Value);
                            if (Math.Abs(p1.Value.bu) > 1e-9 || Math.Abs(p2.Value.bu) > 1e-9)
                            {
                                // đầu vát: đầu của mỗi cạnh gần cạnh kia
                                Point2d EndNear((Point2d a, Point2d b, double bu) p, (Point2d a, Point2d b, double bu) o) =>
                                    Math.Min(p.a.GetDistanceTo(o.a), p.a.GetDistanceTo(o.b)) <= Math.Min(p.b.GetDistanceTo(o.a), p.b.GetDistanceTo(o.b)) ? p.a : p.b;
                                Pc = Corner(p1.Value, p2.Value, EndNear(p1.Value, p2.Value), EndNear(p2.Value, p1.Value));
                            }
                        }
                    }
                    if (s1 == null || s2 == null) { ed.WriteMessage("\n>> Cạnh vừa chọn không phải đoạn thẳng."); tr.Commit(); continue; }
                    var (a0, a1) = s1.Value; var (b0, b1) = s2.Value;
                    Vector2d da = a1 - a0, dbv = b1 - b0;
                    double den = Cross(da, dbv);
                    if (Math.Abs(den) < 1e-9 * da.Length * dbv.Length) { ed.WriteMessage("\n>> 2 cạnh song song, không có góc."); tr.Commit(); continue; }
                    var P = Pc ?? a0 + da * (Cross(b0 - a0, dbv) / den);
                    var A = a0.GetDistanceTo(P) < a1.GetDistanceTo(P) ? a0 : a1;
                    var B = b0.GetDistanceTo(P) < b1.GetDistanceTo(P) ? b0 : b1;
                    if (A.GetDistanceTo(P) < 1e-6 || B.GetDistanceTo(P) < 1e-6) { ed.WriteMessage("\n>> 2 cạnh gặp nhau tại góc, không có vát."); tr.Commit(); continue; }
                    var space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
                    double h = TextH(db);
                    Dim(tr, db, space, 0, P, A, B, h);
                    Dim(tr, db, space, 0, P, B, A, h);
                    tr.Commit();
                    n++;
                    ed.WriteMessage($"\n>> Vát {P.GetDistanceTo(A):0.00} x {P.GetDistanceTo(B):0.00} m.");
                }
            }
            if (n > 0) ed.WriteMessage($"\n>> Đã dim {n} góc vát.");
        }

        // đoạn (thẳng hoặc cung, kèm bulge) của đối tượng vừa click, đúng đoạn dưới điểm click (WCS)
        static (Point2d a, Point2d b, double bu)? Piece(Transaction tr, PromptNestedEntityResult pr, Editor ed)
        {
            var e = (Entity)tr.GetObject(pr.ObjectId, OpenMode.ForRead);
            Matrix3d xf = pr.GetContainers().Length > 0 ? pr.Transform : Matrix3d.Identity;
            try
            {
                if (e is Line ln) return (F2(ln.StartPoint.TransformBy(xf)), F2(ln.EndPoint.TransformBy(xf)), 0);
                if (e is Arc ac) return (F2(ac.StartPoint.TransformBy(xf)), F2(ac.EndPoint.TransformBy(xf)), Math.Tan(ac.TotalAngle / 4) * Math.Sign(ac.Normal.Z));
                if (e is Polyline pl)
                {
                    var p = pr.PickedPoint.TransformBy(ed.CurrentUserCoordinateSystem).TransformBy(xf.Inverse());
                    var q = pl.GetClosestPointTo(new Point3d(p.X, p.Y, pl.Elevation), false);
                    int n = pl.NumberOfVertices;
                    int i = Math.Max(0, Math.Min(pl.Closed ? n - 1 : n - 2, (int)Math.Floor(pl.GetParameterAtPoint(q))));
                    return (F2(pl.GetPoint3dAt(i).TransformBy(xf)), F2(pl.GetPoint3dAt((i + 1) % n).TransformBy(xf)), pl.GetBulgeAt(i) * Math.Sign(pl.Normal.Z));
                }
            }
            catch { }
            var s = Edge(tr, pr, ed);
            return s == null ? ((Point2d, Point2d, double)?)null : (s.Value.Item1, s.Value.Item2, 0);
        }

        // tâm + bán kính đường tròn của đoạn cung a->b (bulge bu)
        static (Point2d c, double r) Circ(Point2d a, Point2d b, double bu)
        {
            var ch = b - a; double L = ch.Length;
            var u = ch / L; var right = new Vector2d(u.Y, -u.X);
            double s = bu * L / 2, r = L * (1 + bu * bu) / (4 * Math.Abs(bu));
            return (a + ch * 0.5 + right * (s - r * Math.Sign(bu)), r);
        }

        // ĐỈNH ẢO = giao của 2 cạnh bên KÉO DÀI đúng hình của nó: cạnh thẳng kéo dài thẳng, cạnh cong kéo dài theo
        // đường tròn của cung (như extend trong CAD). Nhiều giao điểm -> lấy điểm gần 2 đầu vát A, B nhất
        static Point2d? Corner((Point2d a, Point2d b, double bu) l1, (Point2d a, Point2d b, double bu) l2, Point2d A, Point2d B)
        {
            var cands = new List<Point2d>();
            bool c1 = Math.Abs(l1.bu) > 1e-9, c2 = Math.Abs(l2.bu) > 1e-9;
            List<Point2d> LineCircle(Point2d p, Vector2d d, Point2d c, double r)
            {
                var res = new List<Point2d>();
                d = d / d.Length;
                var f = p - c; double bq = f.DotProduct(d), cq = f.DotProduct(f) - r * r, disc = bq * bq - cq;
                if (disc < -1e-12) return res;
                double sq = Math.Sqrt(Math.Max(0, disc));
                res.Add(p + d * (-bq - sq)); res.Add(p + d * (-bq + sq));
                return res;
            }
            if (!c1 && !c2)
            {
                Vector2d d1 = l1.b - l1.a, d2 = l2.b - l2.a; double den = Cross(d1, d2);
                if (Math.Abs(den) < 1e-12 * d1.Length * d2.Length) return null;
                cands.Add(l1.a + d1 * (Cross(l2.a - l1.a, d2) / den));
            }
            else if (c1 != c2)
            {
                var ln = c1 ? l2 : l1; var ar = c1 ? l1 : l2;
                var (c, r) = Circ(ar.a, ar.b, ar.bu);
                cands.AddRange(LineCircle(ln.a, ln.b - ln.a, c, r));
            }
            else
            {
                var (ca, ra) = Circ(l1.a, l1.b, l1.bu); var (cb, rb) = Circ(l2.a, l2.b, l2.bu);
                double dd = ca.GetDistanceTo(cb);
                if (dd < 1e-12 || dd > ra + rb + 1e-9 || dd < Math.Abs(ra - rb) - 1e-9) return null;
                double x = (dd * dd + ra * ra - rb * rb) / (2 * dd), y = Math.Sqrt(Math.Max(0, ra * ra - x * x));
                var u = (cb - ca) / dd; var nrm = new Vector2d(-u.Y, u.X);
                cands.Add(ca + u * x + nrm * y); cands.Add(ca + u * x - nrm * y);
            }
            if (cands.Count == 0) return null;
            return cands.OrderBy(p => p.GetDistanceTo(A) + p.GetDistanceTo(B)).First();
        }

        static Vector2d Rot(Vector2d v, double a) => new Vector2d(v.X * Math.Cos(a) - v.Y * Math.Sin(a), v.X * Math.Sin(a) + v.Y * Math.Cos(a));

        // đường thẳng đại diện cạnh p: cạnh thẳng = chính nó; cạnh cong = tiếp tuyến tại đầu gần cạnh kia (o)
        static (Point2d, Point2d) LegLine((Point2d a, Point2d b, double bu) p, (Point2d a, Point2d b, double bu) o)
        {
            if (Math.Abs(p.bu) < 1e-9) return (p.a, p.b);
            var ch = p.b - p.a; double L = ch.Length;
            if (L < 1e-9) return (p.a, p.b);
            double th = 4 * Math.Atan(p.bu);
            double da = Math.Min(p.a.GetDistanceTo(o.a), p.a.GetDistanceTo(o.b)), db = Math.Min(p.b.GetDistanceTo(o.a), p.b.GetDistanceTo(o.b));
            if (da <= db) { var t = Rot(ch / L, -th / 2); return (p.a, p.a + t * L); }   // tiếp tuyến tại đầu a
            var tb = Rot(ch / L, th / 2); return (p.b - tb * L, p.b);                      // tiếp tuyến tại đầu b
        }

        // các đoạn thẳng của 1 đối tượng (WCS): line, lwpolyline, polyline 2D/3D
        // arcs = true: lấy cả cung tròn (dây cung) - dùng cho cạnh vát / góc bo cong vừa click
        static List<(Point2d, Point2d)> Segs(Transaction tr, Entity e, Matrix3d xf, bool arcs = false)
        {
            Point2d F(Point3d q) { var w = q.TransformBy(xf); return new Point2d(w.X, w.Y); }
            var segs = new List<(Point2d, Point2d)>();
            if (e is Line ln) segs.Add((F(ln.StartPoint), F(ln.EndPoint)));
            else if (e is Arc ac) { if (arcs) segs.Add((F(ac.StartPoint), F(ac.EndPoint))); }
            else if (e is Polyline pl)
            {
                int n = pl.NumberOfVertices, m = pl.Closed ? n : n - 1;
                for (int i = 0; i < m; i++)
                    if (arcs || Math.Abs(pl.GetBulgeAt(i)) < 1e-9) segs.Add((F(pl.GetPoint3dAt(i)), F(pl.GetPoint3dAt((i + 1) % n))));
            }
            else if (e is Polyline2d || e is Polyline3d)
            {
                var col = new DBObjectCollection();
                try { e.Explode(col); } catch { }
                foreach (DBObject o in col)
                {
                    if (o is Line l2) segs.Add((F(l2.StartPoint), F(l2.EndPoint)));
                    else if (arcs && o is Arc a2) segs.Add((F(a2.StartPoint), F(a2.EndPoint)));
                    o.Dispose();
                }
            }
            return segs;
        }

        static double Chord((Point2d a, Point2d b, double bu) p) => p.a.GetDistanceTo(p.b);

        // cạnh vát vừa click -> 2 cạnh bên (thẳng hoặc CONG; cùng đối tượng hoặc line / arc / pline khác) có đầu trùng 2 đầu cạnh vát.
        // Mỗi cạnh bên trả về theo chiều đi TỚI đầu vát (b = đầu vát c0 / c1)
        static ((Point2d a, Point2d b, double bu) l0, (Point2d a, Point2d b, double bu) l1, Point2d c0, Point2d c1)? Legs(Transaction tr, PromptNestedEntityResult pr, Editor ed)
        {
            var ch = Edge(tr, pr, ed, true);
            if (ch == null) return null;
            var (c0, c1) = ch.Value;
            double len = c0.GetDistanceTo(c1), tol = Math.Max(1e-3, 0.01 * len);
            if (len < 1e-9) return null;
            var e = (Entity)tr.GetObject(pr.ObjectId, OpenMode.ForRead);
            Matrix3d xf = pr.GetContainers().Length > 0 ? pr.Transform : Matrix3d.Identity;
            var own = PiecesOf(tr, e, xf);
            // đối tượng khác chạm 2 đầu cạnh vát - chỉ dùng khi chính đối tượng đó không có cạnh nối
            var pool = NearPieces(tr, e.Database, new[] { c0, c1 }, tol).Where(p => p.id != pr.ObjectId).Select(p => (p.a, p.b, p.bu)).ToList();
            var cu = (c1 - c0) / len;
            (Point2d, Point2d, double)? Pick(Point2d c, Point2d other, List<(Point2d a, Point2d b, double bu)> list)
            {
                (Point2d, Point2d, double)? best = null; double bl = 0;
                foreach (var (a, b, bu) in list)
                {
                    Point2d far; double ob;
                    if (b.GetDistanceTo(c) <= tol) { far = a; ob = bu; }
                    else if (a.GetDistanceTo(c) <= tol) { far = b; ob = -bu; }
                    else continue;
                    if (far.GetDistanceTo(other) <= tol) continue;                  // chính cạnh vát / cung bo
                    double l = far.GetDistanceTo(c);
                    if (l < tol) continue;
                    var tg = Rot((c - far) / l, 2 * Math.Atan(ob));                   // tiếp tuyến tại đầu vát
                    if (Math.Abs(Cross(tg, cu)) < Math.Sin(3 * Math.PI / 180)) continue;   // thẳng hàng với cạnh vát
                    if (l > bl) { bl = l; best = (far, c, ob); }
                }
                return best;
            }
            var l0 = Pick(c0, c1, own) ?? Pick(c0, c1, pool);
            var l1 = Pick(c1, c0, own) ?? Pick(c1, c0, pool);
            if (l0 == null || l1 == null) return null;
            return (l0.Value, l1.Value, c0, c1);
        }

        // các đoạn (thẳng / cung kèm bulge) của 1 đối tượng (WCS)
        static List<(Point2d a, Point2d b, double bu)> PiecesOf(Transaction tr, Entity e, Matrix3d xf)
        {
            Point2d F(Point2d q) { var w = new Point3d(q.X, q.Y, 0).TransformBy(xf); return new Point2d(w.X, w.Y); }
            var res = new List<(Point2d, Point2d, double)>();
            if (e is Line ln) res.Add((F(F2(ln.StartPoint)), F(F2(ln.EndPoint)), 0));
            else if (e is Arc ac) res.Add((F(F2(ac.StartPoint)), F(F2(ac.EndPoint)), Math.Tan(ac.TotalAngle / 4) * Math.Sign(ac.Normal.Z)));
            else
            {
                var vx = Verts(tr, e);
                if (vx == null) return res;
                var (vp, bu, closed, _) = vx.Value;
                double sg = e is Polyline pl && pl.Normal.Z < 0 ? -1 : 1;
                int n = vp.Count, m = closed ? n : n - 1;
                for (int i = 0; i < m; i++) res.Add((F(vp[i]), F(vp[(i + 1) % n]), bu[i] * sg));
            }
            return res;
        }

        // đoạn thẳng của line / polyline trong không gian hiện hành có đầu chạm các điểm pts (quét dữ liệu, không phụ thuộc màn hình)
        static List<(Point2d, Point2d)> NearSegs(Transaction tr, Database db, Point2d[] pts, double tol, ObjectId skip)
        {
            var res = new List<(Point2d, Point2d)>();
            var space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForRead);
            var cl = RXObject.GetClass(typeof(Line)); var cp = RXObject.GetClass(typeof(Polyline));
            var c2 = RXObject.GetClass(typeof(Polyline2d)); var c3 = RXObject.GetClass(typeof(Polyline3d));
            foreach (ObjectId id in space)
            {
                if (id == skip) continue;
                var oc = id.ObjectClass;
                if (oc != cl && oc != cp && oc != c2 && oc != c3) continue;
                var e = (Entity)tr.GetObject(id, OpenMode.ForRead);
                Extents3d ex;
                try { ex = e.GeometricExtents; } catch { continue; }
                if (!pts.Any(p => p.X >= ex.MinPoint.X - tol && p.X <= ex.MaxPoint.X + tol && p.Y >= ex.MinPoint.Y - tol && p.Y <= ex.MaxPoint.Y + tol)) continue;
                foreach (var sg in Segs(tr, e, Matrix3d.Identity))
                    if (pts.Any(p => sg.Item1.GetDistanceTo(p) <= tol || sg.Item2.GetDistanceTo(p) <= tol)) res.Add(sg);
            }
            return res;
        }

        // các đoạn (thẳng hoặc cung = dây cung) của line / arc / polyline trong không gian hiện hành có đầu chạm các điểm pts
        static List<(Point2d a, Point2d b, bool arc, double bu, ObjectId id)> NearPieces(Transaction tr, Database db, Point2d[] pts, double tol)
        {
            var res = new List<(Point2d, Point2d, bool, double, ObjectId)>();
            var space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForRead);
            var cls = new[] { typeof(Line), typeof(Arc), typeof(Polyline), typeof(Polyline2d), typeof(Polyline3d) }.Select(RXObject.GetClass).ToList();
            bool Touch(Point2d p) => pts.Any(q => q.GetDistanceTo(p) <= tol);
            foreach (ObjectId id in space)
            {
                if (!cls.Contains(id.ObjectClass)) continue;
                var e = (Entity)tr.GetObject(id, OpenMode.ForRead);
                Extents3d ex;
                try { ex = e.GeometricExtents; } catch { continue; }
                if (!pts.Any(p => p.X >= ex.MinPoint.X - tol && p.X <= ex.MaxPoint.X + tol && p.Y >= ex.MinPoint.Y - tol && p.Y <= ex.MaxPoint.Y + tol)) continue;
                if (e is Line ln) { var a = F2(ln.StartPoint); var b = F2(ln.EndPoint); if (Touch(a) || Touch(b)) res.Add((a, b, false, 0, id)); continue; }
                if (e is Arc ac)
                {
                    var a = F2(ac.StartPoint); var b = F2(ac.EndPoint);
                    if ((Touch(a) || Touch(b)) && ac.TotalAngle <= Math.PI + 1e-9) res.Add((a, b, true, Math.Tan(ac.TotalAngle / 4) * Math.Sign(ac.Normal.Z), id));
                    continue;
                }
                var vx = Verts(tr, e);
                if (vx == null) continue;
                var (vp, bu, closed, _) = vx.Value;
                double sg = e is Polyline pl && pl.Normal.Z < 0 ? -1 : 1;
                int n = vp.Count, m = closed ? n : n - 1;
                for (int i = 0; i < m; i++)
                {
                    Point2d a = vp[i], b = vp[(i + 1) % n];
                    if (!Touch(a) && !Touch(b)) continue;
                    bool arc = Math.Abs(bu[i]) > 1e-9;
                    if (arc && Math.Abs(bu[i]) > 1 + 1e-9) continue;
                    res.Add((a, b, arc, bu[i] * sg, id));
                }
            }
            return res;
        }

        // 2 cạnh bên của cạnh vát / cung bo c0-c1: đoạn thẳng có 1 đầu trùng c0 (c1), không thẳng hàng với cạnh vát
        static ((Point2d, Point2d)?, (Point2d, Point2d)?)? LegsAt(Point2d c0, Point2d c1, List<(Point2d, Point2d)> own, List<(Point2d, Point2d)> pool, double tol)
        {
            double len = c0.GetDistanceTo(c1);
            if (len < 1e-9) return null;
            var cu = (c1 - c0) / len;
            (Point2d, Point2d)? Leg(Point2d c) => Pick(c, own) ?? Pick(c, pool);
            (Point2d, Point2d)? Pick(Point2d c, List<(Point2d, Point2d)> list)
            {
                (Point2d, Point2d)? best = null; double bl = 0;
                foreach (var (a, b) in list)
                {
                    Point2d near, far;
                    if (a.GetDistanceTo(c) <= tol) { near = a; far = b; }
                    else if (b.GetDistanceTo(c) <= tol) { near = b; far = a; }
                    else continue;
                    var v = far - near; double l = v.Length;
                    if (l < tol) continue;
                    if (Math.Abs(Cross(v / l, cu)) < Math.Sin(3 * Math.PI / 180)) continue;   // chính là cạnh vát / thẳng hàng
                    if (l > bl) { bl = l; best = (far, c); }
                }
                return best;
            }
            var l0 = Leg(c0); var l1 = Leg(c1);
            if (l0 == null || l1 == null) return null;
            return (l0, l1);
        }

        // click trúng ARC hoặc đoạn cong của polyline
        static bool ArcPicked(Database db, PromptNestedEntityResult pr, Editor ed)
        {
            using (var tr = db.TransactionManager.StartTransaction())
            {
                try
                {
                    var e = tr.GetObject(pr.ObjectId, OpenMode.ForRead);
                    // chỉ cung bẻ góc rõ (>= 30 độ) mới là góc bo; cung thoải (mép đường cong nhẹ) = cạnh bên -> hỏi cạnh thứ 2
                    if (e is Arc a0) return a0.TotalAngle >= Math.PI / 6;
                    if (e is Polyline pl)
                    {
                        Matrix3d xf = pr.GetContainers().Length > 0 ? pr.Transform : Matrix3d.Identity;
                        var p = pr.PickedPoint.TransformBy(ed.CurrentUserCoordinateSystem).TransformBy(xf.Inverse());
                        var q = pl.GetClosestPointTo(new Point3d(p.X, p.Y, pl.Elevation), false);
                        int i = (int)Math.Floor(pl.GetParameterAtPoint(q));
                        if (i >= pl.NumberOfVertices) i = pl.NumberOfVertices - 1;
                        return pl.GetSegmentType(i) == SegmentType.Arc && Math.Abs(pl.GetBulgeAt(i)) >= Math.Tan(Math.PI / 24);
                    }
                }
                catch { }
                finally { tr.Commit(); }
            }
            return false;
        }

        // đoạn thẳng của đối tượng vừa click, gần điểm click nhất (WCS)
        static (Point2d, Point2d)? Edge(Transaction tr, PromptNestedEntityResult pr, Editor ed, bool arcs = false)
        {
            var e = (Entity)tr.GetObject(pr.ObjectId, OpenMode.ForRead);
            Matrix3d xf = pr.GetContainers().Length > 0 ? pr.Transform : Matrix3d.Identity;
            var pk3 = pr.PickedPoint.TransformBy(ed.CurrentUserCoordinateSystem);
            var pk = new Point2d(pk3.X, pk3.Y);
            var segs = Segs(tr, e, xf, arcs);
            if (arcs && e is Curve cv && !(e is Line))
            {
                // click trúng cung: lấy đúng cung gần điểm click (dây cung của đoạn polyline / ARC)
                try
                {
                    var cp = cv.GetClosestPointTo(pr.PickedPoint.TransformBy(ed.CurrentUserCoordinateSystem).TransformBy(xf.Inverse()), false);
                    double prm = cv.GetParameterAtPoint(cp);
                    if (e is Arc ac2) return (F2(ac2.StartPoint.TransformBy(xf)), F2(ac2.EndPoint.TransformBy(xf)));
                    if (e is Polyline pl2 && pl2.GetSegmentType((int)Math.Floor(prm) % Math.Max(1, pl2.NumberOfVertices)) == SegmentType.Arc)
                    {
                        int i = (int)Math.Floor(prm) % pl2.NumberOfVertices;
                        return (F2(pl2.GetPoint3dAt(i).TransformBy(xf)), F2(pl2.GetPoint3dAt((i + 1) % pl2.NumberOfVertices).TransformBy(xf)));
                    }
                }
                catch { }
            }
            if (segs.Count == 0) return null;
            double Dist((Point2d a, Point2d b) s)
            {
                var v = s.b - s.a; double L2 = v.DotProduct(v);
                double t = L2 < 1e-12 ? 0 : Math.Max(0, Math.Min(1, (pk - s.a).DotProduct(v) / L2));
                return pk.GetDistanceTo(s.a + v * t);
            }
            var best = segs.OrderBy(Dist).First();
            return best.Item1.GetDistanceTo(best.Item2) < 1e-9 ? ((Point2d, Point2d)?)null : best;
        }

        static void Auto(Database db, Editor ed, PromptSelectionResult sel)
        {
            double h = TextH(db);
            var seen = new HashSet<string>();
            var vals = new List<double>();
            int nDim = 0;
            using (var tr = db.TransactionManager.StartTransaction())
            {
                var space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
                foreach (var id in sel.Value.GetObjectIds())
                {
                    var vx = Verts(tr, tr.GetObject(id, OpenMode.ForRead) as Entity);
                    if (vx == null) continue;                    // không phải polyline (chọn sẵn lẫn line, dim...)
                    foreach (var (P, A, B) in Chamfers(vx.Value.pts, vx.Value.bu, vx.Value.closed))
                    {
                        string key = $"{Math.Round(P.X, 2)},{Math.Round(P.Y, 2)}|{Math.Round(A.X + B.X, 2)},{Math.Round(A.Y + B.Y, 2)}";
                        if (!seen.Add(key)) continue;            // lô cạnh nhau chung góc vát -> dim 1 lần
                        double da = P.GetDistanceTo(A), db2 = P.GetDistanceTo(B);
                        vals.Add(Math.Max(da, db2));
                        Dim(tr, db, space, vx.Value.z, P, A, B, h); nDim++;
                        Dim(tr, db, space, vx.Value.z, P, B, A, h); nDim++;
                    }
                }
                // ARC rời nối 2 nét thẳng (line / polyline) = góc bo cong
                var arcs = sel.Value.GetObjectIds().Select(id => tr.GetObject(id, OpenMode.ForRead) as Arc).Where(a => a != null).ToList();
                if (arcs.Count > 0)
                {
                    var own = new List<(Point2d, Point2d)>();
                    foreach (var id in sel.Value.GetObjectIds())
                        if (!(tr.GetObject(id, OpenMode.ForRead) is Arc)) own.AddRange(Segs(tr, (Entity)tr.GetObject(id, OpenMode.ForRead), Matrix3d.Identity));
                    foreach (var ac in arcs)
                    {
                        Point2d c0 = F2(ac.StartPoint), c1 = F2(ac.EndPoint);
                        double ch = c0.GetDistanceTo(c1), tol = Math.Max(1e-3, 0.01 * ch);
                        if (ch < 1e-6 || ac.TotalAngle > Math.PI + 1e-9) continue;
                        var legs = LegsAt(c0, c1, own, NearSegs(tr, db, new[] { c0, c1 }, tol, ac.ObjectId), tol);
                        if (legs == null) continue;
                        var (a0, a1) = legs.Value.Item1.Value; var (b0, b1) = legs.Value.Item2.Value;
                        if (ch > Math.Min(a0.GetDistanceTo(a1), b0.GetDistanceTo(b1)) + 1e-9) continue;   // cung dài hơn cạnh nối = mép cong, không phải góc bo
                        Vector2d da = a1 - a0, dbv = b1 - b0;
                        double den = Cross(da, dbv);
                        if (Math.Abs(den) < 1e-9 * da.Length * dbv.Length) continue;
                        var P = a0 + da * (Cross(b0 - a0, dbv) / den);
                        if (P.GetDistanceTo(c0) > 6 * ch || P.GetDistanceTo(c1) > 6 * ch) continue;
                        string key = $"{Math.Round(P.X, 2)},{Math.Round(P.Y, 2)}|{Math.Round(c0.X + c1.X, 2)},{Math.Round(c0.Y + c1.Y, 2)}";
                        if (!seen.Add(key)) continue;
                        vals.Add(Math.Max(P.GetDistanceTo(c0), P.GetDistanceTo(c1)));
                        Dim(tr, db, space, ac.Center.Z, P, c0, c1, h); nDim++;
                        Dim(tr, db, space, ac.Center.Z, P, c1, c0, h); nDim++;
                    }
                }
                // góc vát nằm GIỮA 2 đối tượng: đầu polyline / line hở nối qua 1 đoạn vát (line, cung, cạnh polyline khác)
                // sang nét kế tiếp. Đoạn vát ứng viên = đoạn chạm đầu hở + các LINE được chọn
                const double etol = 1e-2;
                var cands = new List<(Point2d a, Point2d b, bool arc)>();
                foreach (var id in sel.Value.GetObjectIds())
                {
                    var e = tr.GetObject(id, OpenMode.ForRead) as Entity;
                    if (e is Line ln) { cands.Add((F2(ln.StartPoint), F2(ln.EndPoint), false)); continue; }
                    var vx = Verts(tr, e);
                    if (vx == null || vx.Value.closed || vx.Value.pts.Count < 2) continue;
                    var pts = vx.Value.pts;
                    var ends = new[] { pts[0], pts[pts.Count - 1] };
                    foreach (var pc in NearPieces(tr, db, ends, etol))
                        if (ends.Any(p => pc.a.GetDistanceTo(p) <= etol || pc.b.GetDistanceTo(p) <= etol)) cands.Add((pc.a, pc.b, pc.arc));
                }
                foreach (var (A, B, arc) in cands)
                {
                    double l1 = A.GetDistanceTo(B);
                    if (l1 < 1e-6) continue;
                    var near = NearPieces(tr, db, new[] { A, B }, etol);
                    // cạnh bên (thẳng hoặc CONG) dài nhất ở mỗi đầu (không phải chính đoạn vát, không thẳng hàng).
                    // Trả về đầu xa + bulge theo chiều đi từ đầu xa TỚI đầu vát c
                    (Point2d far, double bu)? Far(Point2d c, Point2d other)
                    {
                        (Point2d, double)? best = null; double bl = 0;
                        foreach (var (a, b, _, bu, _) in near)
                        {
                            Point2d far; double ob;
                            if (a.GetDistanceTo(c) <= etol) { far = b; ob = -bu; } else if (b.GetDistanceTo(c) <= etol) { far = a; ob = bu; } else continue;
                            if (far.GetDistanceTo(other) <= etol) continue;               // chính đoạn vát
                            double l = far.GetDistanceTo(c);
                            if (l <= etol) continue;
                            var v = Rot((c - far) / l, 2 * Math.Atan(ob)); var w = (other - c) / l1;   // tiếp tuyến tại c
                            if (Math.Abs(Cross(v, w)) < Math.Sin(2 * Math.PI / 180) && v.DotProduct(w) > 0) continue;   // thẳng hàng / nối tiếp trơn
                            if (l > bl) { bl = l; best = (far, ob); }
                        }
                        return best;
                    }
                    var fa = Far(A, B); var fb = Far(B, A);
                    if (fa == null || fb == null) continue;
                    // thứ tự đỉnh fa -> A -> B -> fb: đoạn B -> fb đi ngược chiều cạnh bên đã lấy -> đổi dấu bulge
                    var cp = Chamfers(new List<Point2d> { fa.Value.far, A, B, fb.Value.far }, new List<double> { fa.Value.bu, arc ? 0.4 : 0, -fb.Value.bu, 0 }, false);
                    foreach (var (P, A2, B2) in cp)
                    {
                        string key = $"{Math.Round(P.X, 2)},{Math.Round(P.Y, 2)}|{Math.Round(A2.X + B2.X, 2)},{Math.Round(A2.Y + B2.Y, 2)}";
                        if (!seen.Add(key)) continue;
                        vals.Add(Math.Max(P.GetDistanceTo(A2), P.GetDistanceTo(B2)));
                        Dim(tr, db, space, 0, P, A2, B2, h); nDim++;
                        Dim(tr, db, space, 0, P, B2, A2, h); nDim++;
                    }
                }
                tr.Commit();
            }
            if (vals.Count == 0) { ed.WriteMessage("\n>> Không tìm thấy góc vát / góc bo nào trên các đối tượng đã chọn."); return; }
            var groups = vals.GroupBy(v => Math.Round(v, 2)).OrderBy(g => g.Key).Select(g => $"{g.Key:0.00}m x {g.Count()}");
            ed.WriteMessage($"\n>> {vals.Count} góc vát, {nDim} dim. Vát: " + string.Join(" ; ", groups));
        }

        // đỉnh + bulge của mọi loại polyline: LWPOLYLINE, POLYLINE 2D (kiểu cũ), POLYLINE 3D (chiếu mặt bằng)
        internal static (List<Point2d> pts, List<double> bu, bool closed, double z)? Verts(Transaction tr, Entity e)
        {
            var pts = new List<Point2d>(); var bu = new List<double>();
            if (e is Polyline pl)
            {
                for (int i = 0; i < pl.NumberOfVertices; i++) { pts.Add(pl.GetPoint2dAt(i)); bu.Add(pl.GetBulgeAt(i)); }
                return (pts, bu, pl.Closed, pl.Elevation);
            }
            if (e is Polyline2d p2)
            {
                foreach (ObjectId vid in p2)
                {
                    var v = (Vertex2d)tr.GetObject(vid, OpenMode.ForRead);
                    if (v.VertexType == Vertex2dType.SplineControlVertex) continue;
                    var w = p2.VertexPosition(v);
                    pts.Add(new Point2d(w.X, w.Y)); bu.Add(v.Bulge);
                }
                return pts.Count >= 2 ? (pts, bu, p2.Closed, p2.Elevation) : ((List<Point2d>, List<double>, bool, double)?)null;
            }
            if (e is Polyline3d p3)
            {
                double z = 0;
                foreach (ObjectId vid in p3)
                {
                    var v = (PolylineVertex3d)tr.GetObject(vid, OpenMode.ForRead);
                    if (v.VertexType == Vertex3dType.ControlVertex) continue;
                    pts.Add(new Point2d(v.Position.X, v.Position.Y)); bu.Add(0); z = v.Position.Z;
                }
                return pts.Count >= 2 ? (pts, bu, p3.Closed, z) : ((List<Point2d>, List<double>, bool, double)?)null;
            }
            return null;
        }

        // các góc vát: P = đỉnh ảo, A / B = 2 đầu cạnh vát
        static List<(Point2d P, Point2d A, Point2d B)> Chamfers(List<Point2d> pts, List<double> bu, bool closed)
        {
            var res = new List<(Point2d, Point2d, Point2d)>();
            int n = pts.Count;
            int nseg = closed ? n : n - 1;
            if (nseg < 3) return res;
            int W(int i) => ((i % n) + n) % n;
            Point2d V(int i) => pts[W(i)];
            bool Has(int k) => closed || (k >= 0 && k < nseg);
            bool Straight(int k) => Math.Abs(bu[W(k)]) < 1e-9;
            Vector2d D(int k) => V(k + 1) - V(k);
            // góc không vuông: góc nhọn -> mỗi đầu vát bẻ gần 90 độ, góc tù -> bẻ rất ít ; vát lệch -> 2 đầu bẻ khác nhau
            double lo = 2 * Math.PI / 180, hi = 160 * Math.PI / 180, sumHi = 176 * Math.PI / 180;

            for (int k = 0; k < nseg; k++)
            {
                // cạnh vát thẳng hoặc góc bo cong (cung tròn nối 2 cạnh thẳng): đo theo dây cung
                // cạnh bên thẳng hoặc cong thoải (bẻ < 30 độ): cạnh cong lấy tiếp tuyến tại đầu giáp cạnh vát
                // cạnh bên cong lớn hơn (mép đường cong): nhận khi dài hẳn so với cạnh vát (>= 2 lần), không quá nửa đường tròn
                double lk = D(k).Length;
                bool Soft(int q) => Math.Abs(bu[W(q)]) < Math.Tan(Math.PI / 24)
                                    || Math.Abs(bu[W(q)]) <= 1 + 1e-9 && D(q).Length >= 2 * lk;
                if (!Has(k - 1) || !Has(k + 1) || !Soft(k - 1) || !Soft(k + 1)) continue;
                bool arc = !Straight(k);
                Vector2d d0 = D(k - 1), d1 = D(k), d2 = D(k + 1);
                // độ dài giữ theo dây cung; hướng = tiếp tuyến tại đầu giáp cạnh vát
                if (!Straight(k - 1)) d0 = Rot(d0, 2 * Math.Atan(bu[W(k - 1)]));
                if (!Straight(k + 1)) d2 = Rot(d2, -2 * Math.Atan(bu[W(k + 1)]));
                double l0 = d0.Length, l1 = d1.Length, l2 = d2.Length;
                if (l1 < 1e-6 || l0 < 1e-6 || l2 < 1e-6) continue;
                if (!arc && l1 >= Math.Max(l0, l2)) continue;             // cạnh vát ngắn hơn cạnh dài kề bên
                if (arc && Math.Abs(bu[W(k)]) > 1 + 1e-9) continue;        // cung lớn hơn nửa đường tròn: không phải góc bo
                double t1 = Math.Atan2(Cross(d0, d1), d0.DotProduct(d1));  // góc bẻ tại 2 đầu cạnh vát
                double t2 = Math.Atan2(Cross(d1, d2), d1.DotProduct(d2));
                if (Math.Sign(t1) != Math.Sign(t2)) continue;              // 2 đầu bẻ cùng chiều
                if (Math.Abs(t1) < lo || Math.Abs(t1) > hi || Math.Abs(t2) < lo || Math.Abs(t2) > hi) continue;
                if (Math.Abs(t1 + t2) > sumHi) continue;
                // cạnh vát phải ngắn hẳn so với cạnh dài kề bên (bỏ đường cong chia đoạn đều,
                // bỏ đoạn cạnh thật ngắn nằm giữa 2 góc vát)
                if (!arc && 2 * l1 > Math.Max(l0, l2)) continue;
                // đỉnh ảo: giao 2 cạnh dài kéo dài
                Point2d A = V(k), B = V(k + 1);
                double den = Cross(d0, d2);
                if (Math.Abs(den) < 1e-9) continue;
                double s = Cross(B - A, d2) / den;
                if (s <= 0) continue;
                var P = A + d0 * s;
                // cạnh bên cong: kéo dài theo đường tròn của cung (như extend) -> giao điểm thật
                if (!Straight(k - 1) || !Straight(k + 1))
                {
                    var pc = Corner((V(k - 1), V(k), bu[W(k - 1)]), (V(k + 1), V(k + 2), bu[W(k + 1)]), A, B);
                    if (pc.HasValue && pc.Value.GetDistanceTo(P) < 2 * l1) P = pc.Value;
                }
                // đỉnh ảo không được quá xa (tránh nhận nhầm khúc gấp) ; góc nhọn cạnh còn lại có thể ngắn hơn đoạn vát
                if (P.GetDistanceTo(A) > 6 * l1 || P.GetDistanceTo(B) > 6 * l1) continue;
                res.Add((P, A, B));
            }
            return res;
        }

        // dim từ đỉnh ảo P tới A: đường dim nằm ngay trên cạnh ảo P-A (vẽ luôn cạnh ảo), chữ đặt phía ngoài (phía không có B)
        internal static void Dim(Transaction tr, Database db, BlockTableRecord space, double z, Point2d P, Point2d A, Point2d B, double h)
        {
            var u = A - P;
            if (u.Length < 1e-6) return;
            u /= u.Length;
            var nrm = new Vector2d(-u.Y, u.X);
            if (nrm.DotProduct(B - P) > 0) nrm = -nrm;               // ra phía ngoài
            var mid = P + (A - P) * 0.5;
            Point3d P3(Point2d p) => new Point3d(p.X, p.Y, z);
            var d = new AlignedDimension(P3(P), P3(A), P3(mid), "", db.Dimstyle);
            d.SetDatabaseDefaults(db);
            d.DimensionStyle = db.Dimstyle;
            space.AppendEntity(d);
            tr.AddNewlyCreatedDBObject(d, true);
            // chữ ra phía ngoài cạnh ảo, không có đường dẫn
            double gap = Math.Abs(d.Dimgap) * (d.Dimscale > 0 ? d.Dimscale : 1);
            d.Dimtmove = 2;
            d.TextPosition = P3(mid + nrm * (gap + 0.6 * h));
            d.RecomputeDimensionBlock(true);
        }
    }
}
