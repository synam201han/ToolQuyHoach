using System;
using System.Collections.Generic;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;

namespace ToolQuyHoach.Vc
{
    // 1 cạnh ranh: Mid = điểm giữa cung nếu cạnh cong, null nếu cạnh thẳng
    internal struct DimEdge
    {
        public Point3d A, B;
        public Point3d? Mid;
        public DimEdge(Point3d a, Point3d b, Point3d? mid) { A = a; B = b; Mid = mid; }
    }

    // Đo cạnh ranh bằng Dim thật (đọc được bằng lệnh DIM, sửa bằng Properties), đặt phía NGOÀI ranh
    internal static class VcDim
    {
        static Point3d Flat(Point3d p) => new Point3d(p.X, p.Y, 0);

        // Các cạnh của đường đa giác pick tay (toàn cạnh thẳng)
        public static List<DimEdge> Edges(IList<Point3d> pts, bool closed)
        {
            var res = new List<DimEdge>();
            int m = closed ? pts.Count : pts.Count - 1;
            for (int i = 0; i < m; i++) res.Add(new DimEdge(Flat(pts[i]), Flat(pts[(i + 1) % pts.Count]), null));
            return res;
        }

        // Các cạnh của đường ranh. arc = có mốc giữa cung -> mỗi nửa cung là 1 cạnh riêng
        public static List<DimEdge> Edges(Curve c, bool arc)
        {
            var res = new List<DimEdge>();
            Point3d At(double t) => Flat(c.GetPointAtParameter(t));
            int end = (int)Math.Round(c.EndParam);
            for (int i = 0; i < end; i++)
            {
                double t0 = i, t1 = i == end - 1 ? c.EndParam : i + 1, tm = (t0 + t1) / 2;
                Point3d a = At(t0), b = At(t1), m = At(tm);
                var mid = a + (b - a) / 2;
                if (m.DistanceTo(mid) <= 1e-6 * Math.Max(1.0, a.DistanceTo(b)))
                {
                    if (a.DistanceTo(b) > 1e-8) res.Add(new DimEdge(a, b, null));
                }
                else if (arc)
                {
                    res.Add(new DimEdge(a, m, At((t0 + tm) / 2)));
                    res.Add(new DimEdge(m, b, At((tm + t1) / 2)));
                }
                else res.Add(new DimEdge(a, b, m));
            }
            // polyline 2 đỉnh đóng kín: 2 cạnh trùng nhau, chỉ đo 1 lần
            if (res.Count == 2 && res[0].Mid == null && res[1].Mid == null) res.RemoveAt(1);
            return res;
        }

        // Ranh ngược chiều KĐH -> phía ngoài = bên phải. Cạnh cong tính theo cả điểm giữa cung
        static double OutSide(IList<DimEdge> edges)
        {
            double area = 0;
            void Add(Point3d p, Point3d q) => area += p.X * q.Y - q.X * p.Y;
            foreach (var e in edges)
            {
                if (e.Mid == null) Add(e.A, e.B);
                else { Add(e.A, e.Mid.Value); Add(e.Mid.Value, e.B); }
            }
            return area > 0 ? -1 : 1;
        }

        static void Style(Dimension d, Database db, double h, int dec)
        {
            d.SetDatabaseDefaults(db);
            d.DimensionStyle = db.Dimstyle;
            d.Dimscale = 1.0;           // kích thước theo chiều cao chữ của VC, không theo tỉ lệ kiểu Dim
            d.Dimlfac = 1.0;            // số đo đúng chiều dài thật
            d.Dimtxt = h;
            d.Dimasz = 0.6 * h;
            d.Dimexo = 0.0;
            d.Dimexe = 0.3 * h;
            d.Dimgap = 0.25 * h;
            d.Dimdec = Math.Max(0, Math.Min(8, dec));            d.Dimtad = 1;               // chữ nằm trên đường Dim, xoay theo cạnh
            d.Dimtih = false;
            d.Dimtoh = false;
            d.Dimtix = true;            // cạnh ngắn: chữ vẫn ở giữa cạnh, không bay ra ngoài
            d.Dimsoxd = true;
        }

        // Mỗi cạnh 1 Dim theo kiểu Dim hiện hành: cạnh thẳng Aligned, cạnh cong Arc Length (đo chiều dài cung).
        // h: chiều cao chữ ; off: khoảng hở giữa chữ và ranh. Trả về khung chữ các Dim để số hiệu mốc tránh ra.
        public static List<Rect> DimRing(Transaction tr, Database db, BlockTableRecord space, IList<DimEdge> edges, double h, double off, int dec = 2)
        {
            var boxes = new List<Rect>();
            double side = OutSide(edges);
            foreach (var e in edges)
            {
                DimOne(tr, db, space, e, side, h, off, "", out Rect box, dec);
                boxes.Add(box);
            }
            return boxes;
        }

        // 1 Dim cho 1 cạnh. side: -1 = đặt bên phải chiều đi A -> B, 1 = bên trái ; text: "" = số đo thật
        public static Dimension DimOne(Transaction tr, Database db, BlockTableRecord space, DimEdge e, double side, double h, double off, string text, out Rect box, int dec = 2)
        {
            // chữ nằm phía trên đường Dim, có thể quay về phía ranh -> chừa đủ 1 dòng chữ
            double gapLine = Math.Max(0, off) + 1.5 * h;
            Point3d a = e.A, b = e.B;
            double rad = Math.Atan2(b.Y - a.Y, b.X - a.X);
            var nor = new Vector3d(side * Math.Cos(rad + Math.PI / 2), side * Math.Sin(rad + Math.PI / 2), 0);
            Dimension d;
            double len = a.DistanceTo(b);
            Point3d line;
            if (e.Mid == null)
            {
                line = a + (b - a) / 2 + nor * gapLine;
                d = new AlignedDimension(a, b, line, text, db.Dimstyle);
            }
            else
            {
                Point3d m = e.Mid.Value;
                var arc = new CircularArc3d(a, m, b);
                double r = arc.Radius;
                len = r * Math.Abs(arc.EndAngle - arc.StartAngle);
                // cung lõm vào trong ranh: tâm nằm phía ngoài, đường Dim không được vượt qua tâm
                bool concave = (arc.Center - m).DotProduct(nor) > 0;
                line = m + nor * (concave ? Math.Min(gapLine, 0.5 * r) : gapLine);
                d = new ArcDimension(arc.Center, a, b, line, text, db.Dimstyle);
            }
            Style(d, db, h, dec);
            space.AppendEntity(d);
            tr.AddNewlyCreatedDBObject(d, true);
            d.RecomputeDimensionBlock(true);

            double tw = 0.6 * h * (Math.Max(4, Math.Floor(Math.Log10(Math.Max(1, len))) + 4) + (e.Mid == null ? 0 : 1));
            double cx = line.X, cy = line.Y;
            try { cx = d.TextPosition.X; cy = d.TextPosition.Y; } catch { }
            double hw = Math.Abs(Math.Cos(rad)) * tw / 2 + Math.Abs(Math.Sin(rad)) * h / 2 + 0.2 * h;
            double hh = Math.Abs(Math.Sin(rad)) * tw / 2 + Math.Abs(Math.Cos(rad)) * h / 2 + 0.2 * h;
            box = Rect.Around(new Point2d(cx, cy), hw, hh);
            return d;
        }
    }
}
