using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;

namespace ToolQuyHoach.Rch
{
    // Đọc biên hatch, chèn block cây
    internal static class RchHatch
    {
        const int ArcSteps = 64;    // số đoạn chia mỗi đoạn cong của biên

        // Các vòng biên của hatch (tọa độ WCS); vòng hỏng thì bỏ qua
        public static List<Loop> Loops(Hatch h)
        {
            var res = new List<Loop>();
            var m = Matrix3d.PlaneToWorld(h.Normal);    // biên hatch ở hệ OCS (hatch lật mặt thì x đổi dấu)
            for (int i = 0; i < h.NumberOfLoops; i++)
            {
                var pts = new List<Pt>();
                try
                {
                    var lp = h.GetLoopAt(i);
                    if (lp.IsPolyline) PolyLoop(lp.Polyline, pts);
                    else
                        foreach (Curve2d c in lp.Curves)
                            foreach (var q in c.GetSamplePoints(c is LineSegment2d ? 2 : ArcSteps + 1)) pts.Add(new Pt(q.X, q.Y));
                }
                catch { continue; }

                // sang WCS, bỏ điểm trùng liên tiếp, khép vòng
                var o = new List<Pt>();
                foreach (var q in pts)
                {
                    var w = new Point3d(q.X, q.Y, 0).TransformBy(m);
                    if (o.Count == 0 || Math.Abs(o[o.Count - 1].X - w.X) + Math.Abs(o[o.Count - 1].Y - w.Y) > 1e-9) o.Add(new Pt(w.X, w.Y));
                }
                if (o.Count < 3) continue;
                if (Math.Abs(o[0].X - o[o.Count - 1].X) + Math.Abs(o[0].Y - o[o.Count - 1].Y) > 1e-9) o.Add(o[0]);
                if (o.Count > 3) res.Add(new Loop(o));
            }
            return res;
        }

        static void PolyLoop(BulgeVertexCollection vs, List<Pt> pts)
        {
            int n = vs.Count;
            for (int i = 0; i < n; i++)
            {
                Point2d a = vs[i].Vertex, b = vs[(i + 1) % n].Vertex;
                double bulge = vs[i].Bulge;
                pts.Add(new Pt(a.X, a.Y));
                double dx = b.X - a.X, dy = b.Y - a.Y, L = Math.Sqrt(dx * dx + dy * dy);
                if (Math.Abs(bulge) < 1e-9 || L < 1e-12) continue;
                // tâm cung nằm bên trái dây (bulge dương = ngược chiều kim đồng hồ)
                double off = L * (1 - bulge * bulge) / (4 * bulge);
                double cx = (a.X + b.X) / 2 - dy / L * off, cy = (a.Y + b.Y) / 2 + dx / L * off;
                double r = Math.Sqrt((a.X - cx) * (a.X - cx) + (a.Y - cy) * (a.Y - cy));
                double a0 = Math.Atan2(a.Y - cy, a.X - cx), sweep = 4 * Math.Atan(bulge);
                for (int k = 1; k < ArcSteps; k++)
                {
                    double t = a0 + sweep * k / ArcSteps;
                    pts.Add(new Pt(cx + r * Math.Cos(t), cy + r * Math.Sin(t)));
                }
            }
        }

        // Diện tích thật của hatch (đã trừ lỗ); không đọc được Hatch.Area thì tính theo các vòng
        public static double AreaOf(Hatch h, List<Loop> loops)
        {
            double a = 0;
            try { a = h.Area; } catch { }
            if (a > 0) return a;
            // vòng nằm trong số lẻ vòng khác là lỗ (trừ), còn lại là mảng đất (cộng): hatch nhiều mảng rời vẫn đúng
            double s = 0;
            foreach (var l in loops)
            {
                int depth = loops.Count(o => !ReferenceEquals(o, l) && RchScatter.Inside(l.P[0].X, l.P[0].Y, new List<Loop> { o }));
                s += depth % 2 == 0 ? l.Area() : -l.Area();
            }
            return Math.Max(0, s);
        }

        public static void InsertTree(Transaction tr, BlockTableRecord space, ObjectId btrId, Pt p, double scale, double rot, string lay)
        {
            var br = new BlockReference(new Point3d(p.X, p.Y, 0), btrId) { ScaleFactors = new Scale3d(scale), Rotation = rot };
            br.SetDatabaseDefaults();
            if (!string.IsNullOrEmpty(lay)) br.Layer = lay;
            space.AppendEntity(br);
            tr.AddNewlyCreatedDBObject(br, true);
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
