using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using ToolQuyHoach.Common;

namespace ToolQuyHoach.Gk
{
    // Khung = hình chữ nhật: tâm, rộng (cạnh W), cao, góc chuẩn hóa A ∈ (-90°, 90°] (khung thẳng trục: 0),
    // Ar = hướng THẬT của cạnh W (0..2π) - dùng để chọn đúng chiều khung khi đưa sang layout
    internal sealed class Frame
    {
        public double Cx, Cy, W, H, A, Ar;
    }

    // Chữ số hiệu: vị trí (WCS), nội dung, có nằm trên layer ưu tiên không
    internal struct TextRec
    {
        public double X, Y;
        public string S;
        public bool Pri;
        public double Rot;      // góc xoay chữ (WCS)
        public double H;        // cao chữ (WCS)
        public string Lay;      // layer (bỏ tiền tố xref)
    }

    internal static class GkGeo
    {
        public const string LayFrame = "GK_KHUNG", LayText = "GK_SOHIEU", LayPFrame = "GK_KHUNG_GIAY", LayVp = "GK_VIEWPORT";

        public static double N2Pi(double a)
        {
            a %= 2 * Math.PI;
            return a < 0 ? a + 2 * Math.PI : a;
        }

        // hiệu góc b - a, đưa về (-π, π]
        public static double DAng(double a, double b)
        {
            double d = N2Pi(b - a);
            return d > Math.PI ? d - 2 * Math.PI : d;
        }

        // ---------------- nhận dạng khung (polyline kín 4 đỉnh, vuông góc) ----------------

        public static Frame RectPts(List<Point2d> pts, bool bulge)
        {
            if (pts == null || bulge || pts.Count < 4) return null;
            // bỏ đỉnh trùng và đỉnh thừa nằm thẳng hàng trên cạnh (khung vẽ nối nhiều đoạn vẫn nhận được)
            double per = 0;
            for (int i = 1; i < pts.Count; i++) per += pts[i - 1].GetDistanceTo(pts[i]);
            double eps = Math.Max(1e-9, per * 1e-7);
            var q = new List<Point2d>();
            foreach (var p in pts) if (q.Count == 0 || q[q.Count - 1].GetDistanceTo(p) > eps) q.Add(p);
            if (q.Count > 1 && q[0].GetDistanceTo(q[q.Count - 1]) <= eps) q.RemoveAt(q.Count - 1);
            for (bool ch = true; ch && q.Count > 4;)
            {
                ch = false;
                for (int i = 0; i < q.Count; i++)
                {
                    Point2d pa = q[(i + q.Count - 1) % q.Count], pb = q[i], pc = q[(i + 1) % q.Count];
                    Vector2d u = pb - pa, v = pc - pb;
                    if (Math.Abs(u.X * v.Y - u.Y * v.X) <= 1e-4 * u.Length * v.Length && u.DotProduct(v) > 0)
                    {
                        q.RemoveAt(i);
                        ch = true;
                        break;
                    }
                }
            }
            pts = q;
            if (pts.Count != 4) return null;
            Point2d p0 = pts[0], p1 = pts[1], p2 = pts[2], p3 = pts[3];
            double w = p0.GetDistanceTo(p1), h = p1.GetDistanceTo(p2);
            if (w <= 1e-6 || h <= 1e-6) return null;
            if (Math.Abs(p2.GetDistanceTo(p3) - w) > w * 0.01 || Math.Abs(p3.GetDistanceTo(p0) - h) > h * 0.01) return null;
            double a01 = Math.Atan2(p1.Y - p0.Y, p1.X - p0.X), a12 = Math.Atan2(p2.Y - p1.Y, p2.X - p1.X);
            if (Math.Abs(Math.Abs(DAng(a01, a12)) - Math.PI / 2) >= 0.02) return null;
            double a = N2Pi(a01), ar = a;
            double cx = (p0.X + p2.X) / 2, cy = (p0.Y + p2.Y) / 2;
            if (a > Math.PI) a -= 2 * Math.PI;
            if (a > Math.PI / 2) a -= Math.PI;
            if (a <= -Math.PI / 2) a += Math.PI;
            if (Math.Abs(a) < 0.0017) a = 0;
            if (Math.Abs(Math.Abs(a) - Math.PI / 2) < 0.0017)
            {
                double d = w; w = h; h = d;
                a = 0;
                ar = N2Pi(a12);
            }
            return new Frame { Cx = cx, Cy = cy, W = w, H = h, A = a, Ar = ar };
        }

        // Khung từ 1 đối tượng (đã nhân ma trận xf); null nếu không phải khung
        public static Frame RectOf(Transaction tr, Entity e, Matrix3d xf)
        {
            var pts = new List<Point2d>();
            bool bul = false;
            switch (e)
            {
                case Polyline pl:
                    for (int i = 0; i < pl.NumberOfVertices; i++)
                    {
                        pts.Add(P2(pl.GetPoint3dAt(i).TransformBy(xf)));
                        if (Math.Abs(pl.GetBulgeAt(i)) > 1e-9) bul = true;
                    }
                    break;
                case Polyline2d p2:
                    foreach (ObjectId vid in p2)
                    {
                        var v = (Vertex2d)tr.GetObject(vid, OpenMode.ForRead);
                        pts.Add(P2(p2.VertexPosition(v).TransformBy(xf)));
                        if (Math.Abs(v.Bulge) > 1e-9) bul = true;
                    }
                    break;
                default:
                    return null;
            }
            return RectPts(pts, bul);
        }

        static Point2d P2(Point3d p) => new Point2d(p.X, p.Y);

        // Mọi khung bên trong 1 block / xref (lồng tới 3 cấp), tọa độ WCS, sắp từ góc dưới cùng bên phải: hàng dưới trước, phải sang trái
        public static List<Frame> FramesIn(Transaction tr, BlockReference br, Action<string> msg)
        {
            var res = new List<Frame>();
            int n = 0;
            void Walk(ObjectId btrId, Matrix3d xf, int dep)
            {
                var btr = (BlockTableRecord)tr.GetObject(btrId, OpenMode.ForRead);
                foreach (ObjectId id in btr)
                {
                    if (++n > 200000) return;
                    var e = tr.GetObject(id, OpenMode.ForRead) as Entity;
                    if (e is Polyline || e is Polyline2d)
                    {
                        var f = RectOf(tr, e, xf);
                        if (f != null) res.Add(f);
                    }
                    else if (e is BlockReference nb && dep < 3)
                        Walk(nb.BlockTableRecord, xf * nb.BlockTransform, dep + 1);
                }
            }
            var top = (BlockTableRecord)tr.GetObject(br.BlockTableRecord, OpenMode.ForRead);
            if (top.IsFromExternalReference && !top.IsResolved)
            {
                msg?.Invoke($"   ! \"{top.Name}\" là xref CHƯA NẠP (unload / unresolved).");
                return res;
            }
            Walk(br.BlockTableRecord, br.BlockTransform, 0);
            if (n > 200000) msg?.Invoke($"  ! \"{top.Name}\" quá lớn: chỉ quét 200000 đối tượng đầu.");
            return SortRects(res);
        }

        // Mọi khung trong 1 định nghĩa block (lồng tới 3 cấp), nhân theo ma trận xf
        public static List<Frame> FramesInBtr(Transaction tr, ObjectId btrId, Matrix3d xf)
        {
            var res = new List<Frame>();
            void Walk(ObjectId id0, Matrix3d m, int dep)
            {
                foreach (ObjectId id in (BlockTableRecord)tr.GetObject(id0, OpenMode.ForRead))
                {
                    var e = tr.GetObject(id, OpenMode.ForRead) as Entity;
                    if (e is Polyline || e is Polyline2d)
                    {
                        var f = RectOf(tr, e, m);
                        if (f != null) res.Add(f);
                    }
                    else if (e is BlockReference nb && dep < 3) Walk(nb.BlockTableRecord, m * nb.BlockTransform, dep + 1);
                }
            }
            Walk(btrId, xf, 0);
            return res;
        }

        // Chữ trong 1 định nghĩa block (lồng tới 3 cấp), nhân theo ma trận xf
        public static void WalkTexts(Transaction tr, ObjectId btrId, Matrix3d xf, int dep, List<TextRec> res)
        {
            foreach (ObjectId id in (BlockTableRecord)tr.GetObject(btrId, OpenMode.ForRead))
            {
                var o = tr.GetObject(id, OpenMode.ForRead);
                if (TextOf(o, out var p, out var s, out _))
                {
                    var w = p.TransformBy(xf);
                    res.Add(new TextRec { X = w.X, Y = w.Y, S = s });
                }
                else if (o is BlockReference nb && dep < 3)
                {
                    WalkTexts(tr, nb.BlockTableRecord, xf * nb.BlockTransform, dep + 1, res);
                    foreach (ObjectId aid in nb.AttributeCollection)
                        if (TextOf(tr.GetObject(aid, OpenMode.ForRead), out var ap, out var asx, out _))
                        {
                            var w = ap.TransformBy(xf);
                            res.Add(new TextRec { X = w.X, Y = w.Y, S = asx });
                        }
                }
            }
        }

        public static List<Frame> SortRects(List<Frame> l)
        {
            if (l.Count == 0) return l;
            var size = l.Select(r => Math.Min(r.W, r.H)).OrderBy(v => v).ToList();
            return FromBottomRight(l, r => r.Cx, r => r.Cy, r => r.A, 0.5 * size[size.Count / 2]);
        }

        // Sắp từ góc dưới cùng bên phải: hàng dưới trước, trong hàng từ phải sang trái.
        // Đa số khung cùng góc (lưới xoay, xref chèn xoay) thì hàng / cột tính theo trục của lưới, không theo trục bản vẽ.
        public static List<T> FromBottomRight<T>(List<T> l, Func<T, double> cx, Func<T, double> cy, Func<T, double> ang, double band)
        {
            if (l.Count == 0) return l;
            if (band <= 1e-9) band = 1;
            // đưa góc về (-45°, 45°]: khung ngang / đứng của cùng 1 lưới chung 1 góc
            double Fold(double a)
            {
                double q = a % (Math.PI / 2);
                if (q > Math.PI / 4) q -= Math.PI / 2;
                if (q <= -Math.PI / 4) q += Math.PI / 2;
                return q;
            }
            var top = l.GroupBy(x => Math.Round(Fold(ang(x)) * 360 / Math.PI)).OrderByDescending(g => g.Count()).First();
            double a0 = top.Count() * 2 >= l.Count ? top.Average(x => Fold(ang(x))) : 0;
            double ca = Math.Cos(a0), sa = Math.Sin(a0);
            double U(T x) => cx(x) * ca + cy(x) * sa;
            double V(T x) => -cx(x) * sa + cy(x) * ca;
            double vmin = l.Min(V);
            return l.OrderBy(x => (int)((V(x) - vmin) / band)).ThenByDescending(U).ToList();
        }

        // Nhiều khổ khác nhau trong 1 xref -> cho chọn khổ khung in
        public static List<Frame> AskSizes(List<Frame> l, Action<string> msg)
        {
            if (l.Count <= 1) return l;
            // khổ làm tròn 3 chữ số có nghĩa: khung vẽ lệch vài phần nghìn vẫn cùng 1 khổ
            string R3(double v)
            {
                if (v <= 0) return "0";
                double m = Math.Pow(10, Math.Floor(Math.Log10(v)) - 2);
                return (Math.Round(v / m) * m).ToString("0.###", CultureInfo.InvariantCulture);
            }
            string Key(Frame r) => R3(Math.Max(r.W, r.H)) + " x " + R3(Math.Min(r.W, r.H));
            var gr = l.GroupBy(Key).Select(g => (k: g.Key, n: g.Count())).OrderByDescending(g => g.n).ToList();
            if (gr.Count == 1)
            {
                msg($"   Đọc được {l.Count} hình chữ nhật trong xref/block (cùng một khổ {gr[0].k}).");
                return l;
            }
            var items = new List<string> { $"Lấy tất cả {l.Count} khung" };
            items.AddRange(gr.Select(g => $"{g.k}   ({g.n} cái)"));
            int k = ListPicker.Pick("Chọn khổ khung in trong xref / block", items);
            if (k <= 0) return l;
            return SortRects(l.Where(r => Key(r) == gr[k - 1].k).ToList());
        }

        // ---------------------------- chữ số hiệu ----------------------------

        // "\U+0110" (mã AutoCAD) -> ký tự thật
        public static string UEsc(string s)
        {
            if (string.IsNullOrEmpty(s) || s.IndexOf("\\U+", StringComparison.OrdinalIgnoreCase) < 0) return s ?? "";
            return Regex.Replace(s, @"\\[Uu]\+([0-9A-Fa-f]{4})", m => ((char)Convert.ToInt32(m.Groups[1].Value, 16)).ToString());
        }

        static Regex LayRx(string pat)
        {
            if (string.IsNullOrWhiteSpace(pat)) pat = LayText;
            var parts = pat.Split(',').Select(p => "^" + Regex.Escape(p.Trim()).Replace("\\*", ".*").Replace("\\?", ".") + "$");
            return new Regex(string.Join("|", parts), RegexOptions.IgnoreCase);
        }

        static string LayBase(string s)
        {
            int p = s.LastIndexOf('|');
            return p >= 0 ? s.Substring(p + 1) : s;
        }

        static bool TextOf(DBObject o, out Point3d p, out string s, out double rot) => TextOf(o, out p, out s, out rot, out _);

        public static bool TextOf(DBObject o, out Point3d p, out string s, out double rot, out double h)
        {
            p = Point3d.Origin;
            s = null;
            rot = 0;
            h = 0;
            switch (o)
            {
                case MText mt:
                    p = mt.Location;
                    rot = mt.Rotation;
                    h = mt.TextHeight;
                    s = mt.Text;
                    break;
                case DBText t:   // gồm cả AttributeReference / AttributeDefinition
                    if (o is AttributeDefinition) return false;
                    p = t.Justify == AttachmentPoint.BaseLeft ? t.Position : t.AlignmentPoint;
                    rot = t.Rotation;
                    h = t.Height;
                    s = t.TextString;
                    break;
                default:
                    return false;
            }
            s = UEsc(s ?? "").Replace('\n', ' ').Replace('\r', ' ').Trim();
            return s != "";
        }

        // TEXT / MTEXT bên Model + chữ trong MỌI block / xref đang chèn bên Model (lồng tới 3 cấp) + ATTRIB.
        // Chỉ lấy chữ ĐANG HIỆN: layer tắt / đóng băng (vd. sau LAYISO) bị bỏ qua -> không nhận nhầm chữ của layer khác
        public static List<TextRec> ModelTexts(Transaction tr, Database db, string layPat)
        {
            var rx = LayRx(layPat);
            var res = new List<TextRec>();
            var vis = new LayVis(tr, db);
            // khóa = (block, layer kế thừa cho đối tượng layer 0) vì hiện / ẩn phụ thuộc layer của block chèn
            var cache = new Dictionary<(ObjectId, ObjectId), List<TextRec>>();

            double RotBy(double a, Matrix3d m)
            {
                var v = new Vector3d(Math.Cos(a), Math.Sin(a), 0).TransformBy(m);
                return Math.Atan2(v.Y, v.X);
            }
            // chữ trong block: đổi vị trí, góc, cỡ chữ sang hệ ngoài
            TextRec By(TextRec q, Matrix3d m)
            {
                var w = new Point3d(q.X, q.Y, 0).TransformBy(m);
                double k = new Vector3d(0, 1, 0).TransformBy(m).Length;
                return new TextRec { X = w.X, Y = w.Y, S = q.S, Pri = q.Pri, Rot = RotBy(q.Rot, m), H = q.H * k, Lay = q.Lay };
            }
            TextRec Rec(Entity e, Point3d p, string s, double rt, double h)
            {
                string lay = LayBase(e.Layer);
                return new TextRec { X = p.X, Y = p.Y, S = s, Rot = rt, H = h, Lay = lay, Pri = rx.IsMatch(lay) };
            }

            List<TextRec> InBtr(ObjectId btrId, int dep, ObjectId inh)
            {
                if (cache.TryGetValue((btrId, inh), out var c)) return c;
                c = new List<TextRec>();
                cache[(btrId, inh)] = c;     // chặn đệ quy vòng
                var btr = (BlockTableRecord)tr.GetObject(btrId, OpenMode.ForRead);
                if (btr.IsFromExternalReference && !btr.IsResolved) return c;
                int n = 0;
                foreach (ObjectId id in btr)
                {
                    if (++n > 200000) break;
                    var o = tr.GetObject(id, OpenMode.ForRead);
                    if (TextOf(o, out var p, out var s, out var rt, out var h))
                    {
                        if (vis.Shown((Entity)o, inh)) c.Add(Rec((Entity)o, p, s, rt, h));
                    }
                    else if (o is BlockReference nb && dep < 3 && vis.Enter(nb, inh))
                    {
                        var ni = vis.Eff(nb, inh);
                        foreach (var q in InBtr(nb.BlockTableRecord, dep + 1, ni)) c.Add(By(q, nb.BlockTransform));
                        AddAtts(nb, ni, c.Add);
                    }
                }
                return c;
            }

            void AddAtts(BlockReference br, ObjectId inh, Action<TextRec> add)
            {
                foreach (ObjectId aid in br.AttributeCollection)
                {
                    var a = tr.GetObject(aid, OpenMode.ForRead);
                    if (a is Entity ae && vis.Shown(ae, inh) && TextOf(a, out var ap, out var asx, out var art, out var ah))
                        add(Rec(ae, ap, asx, art, ah));
                }
            }

            var ms = SymbolUtilityServices.GetBlockModelSpaceId(db);
            foreach (ObjectId id in (BlockTableRecord)tr.GetObject(ms, OpenMode.ForRead))
            {
                var o = tr.GetObject(id, OpenMode.ForRead);
                if (TextOf(o, out var p, out var s, out var rt, out var h))
                {
                    if (vis.Shown((Entity)o)) res.Add(Rec((Entity)o, p, s, rt, h));
                }
                else if (o is BlockReference br && vis.Enter(br))
                {
                    var inh = br.LayerId;
                    foreach (var q in InBtr(br.BlockTableRecord, 0, inh)) res.Add(By(q, br.BlockTransform));
                    AddAtts(br, inh, res.Add);
                }
            }
            return res;
        }

        // (u, v) của điểm trong hệ tọa độ khung (gốc ở tâm, trục u dọc cạnh W)
        static (double u, double v) Uv(Frame f, double x, double y)
        {
            double ca = Math.Cos(f.A), sa = Math.Sin(f.A), dx = x - f.Cx, dy = y - f.Cy;
            return (dx * ca + dy * sa, -dx * sa + dy * ca);
        }

        public static bool InFrame(Frame f, double x, double y)
        {
            double r = f.W + f.H;
            if (Math.Abs(x - f.Cx) > r || Math.Abs(y - f.Cy) > r) return false;
            var (u, v) = Uv(f, x, y);
            return Math.Abs(u) <= f.W / 2 && Math.Abs(v) <= f.H / 2;
        }

        public static double OutDist(Frame f, double x, double y)
        {
            var (u, v) = Uv(f, x, y);
            double ex = Math.Max(0, Math.Abs(u) - f.W / 2), ey = Math.Max(0, Math.Abs(v) - f.H / 2);
            return Math.Sqrt(ex * ex + ey * ey);
        }

        // Chữ tốt nhất nằm TRONG khung: ưu tiên layer số hiệu, rồi chữ gần tâm khung nhất
        public static TextRec? TextIn(Frame f, List<TextRec> texts)
        {
            TextRec? best = null;
            int bf = 0;
            double bd = 0;
            foreach (var t in texts)
            {
                if (!InFrame(f, t.X, t.Y)) continue;
                var (u, v) = Uv(f, t.X, t.Y);
                int fl = t.Pri ? 1 : 0;
                double d = u * u + v * v;
                if (best == null || fl > bf || (fl == bf && d < bd)) { best = t; bf = fl; bd = d; }
            }
            return best;
        }

        // Số hiệu cho cả danh sách khung: chữ trong khung; khung nào thiếu thì lấy chữ NGOÀI khung gần nhất
        // (chữ không nằm trong khung nào khác, mỗi chữ chỉ gán 1 khung, trong tầm 1/2 cạnh ngắn của khung)
        public static List<string> NamesFor(List<Frame> frames, List<TextRec> texts, Action<string> msg) =>
            TextsFor(frames, texts, msg).Select(e => e?.S).ToList();

        public static List<TextRec?> TextsFor(List<Frame> frames, List<TextRec> texts, Action<string> msg)
        {
            var ents = frames.Select(f => TextIn(f, texts)).ToList();
            if (texts.Count > 0 && ents.Any(e => e == null))
            {
                var free = texts.Where(t => !frames.Any(f => InFrame(f, t.X, t.Y))).ToList();
                var cand = new List<(double d, int fi, int ti)>();
                for (int fi = 0; fi < frames.Count; fi++)
                {
                    if (ents[fi] != null) continue;
                    double tol = 0.5 * Math.Min(frames[fi].W, frames[fi].H);
                    for (int ti = 0; ti < free.Count; ti++)
                    {
                        double d = OutDist(frames[fi], free[ti].X, free[ti].Y);
                        if (d <= tol) cand.Add((d, fi, ti));
                    }
                }
                var asg = new Dictionary<int, TextRec>();
                var used = new HashSet<int>();
                foreach (var c in cand.OrderBy(c => c.d).ThenBy(c => c.fi).ThenBy(c => c.ti))
                    if (!asg.ContainsKey(c.fi) && used.Add(c.ti)) asg[c.fi] = free[c.ti];
                foreach (var kv in asg) ents[kv.Key] = kv.Value;
                if (asg.Count > 0) msg?.Invoke($"  ! {asg.Count} khung không có chữ BÊN TRONG -> lấy chữ gần nhất NẰM NGOÀI khung.");
            }
            return ents;
        }

        // Tên layout hợp lệ: bỏ ký tự cấm, cắt khoảng trắng, tránh rỗng / "Model"
        public static string LayFix(string s)
        {
            s = UEsc(s ?? "");
            var sb = new StringBuilder();
            foreach (char c in s) sb.Append("<>/\\\":;?*|,=`".IndexOf(c) >= 0 || char.IsControl(c) ? '-' : c);
            string o = sb.ToString().Trim();
            if (o.Length > 120) o = o.Substring(0, 120).Trim();
            if (o == "") return "KHUNG";
            return string.Equals(o, "MODEL", StringComparison.OrdinalIgnoreCase) ? "MODEL-1" : o;
        }

        // Lọc chữ theo SỐ HIỆU MẪU: cùng layer, cỡ chữ lệch <= 25%; chữ cùng dạng với mẫu (chữ cái giữ nguyên, phần số bất kỳ)
        // được ưu tiên khi trong khung có nhiều chữ
        public static List<TextRec> LikeSample(List<TextRec> texts, TextRec smp)
        {
            var shape = new Regex("^" + Regex.Replace(Regex.Escape(smp.S.Trim()), @"\d+", @"\d+").Replace("\\ ", "\\s*") + "$", RegexOptions.IgnoreCase);
            return texts.Where(t => string.Equals(t.Lay, smp.Lay, StringComparison.OrdinalIgnoreCase)
                                    && (smp.H <= 1e-9 || t.H <= 1e-9 || Math.Abs(t.H / smp.H - 1) <= 0.25))
                        .Select(t => { t.Pri = shape.IsMatch(t.S.Trim()); return t; })
                        .ToList();
        }

        // So sánh tự nhiên cả chuỗi: "T-2" < "T-10", "KV1-05" < "KV2-01"
        static readonly Regex RxTok = new Regex(@"\d+|\D+");
        public static int NatCmp(string a, string b)
        {
            var ta = RxTok.Matches(a ?? "").Cast<Match>().Select(m => m.Value).ToList();
            var tb = RxTok.Matches(b ?? "").Cast<Match>().Select(m => m.Value).ToList();
            for (int i = 0; i < Math.Min(ta.Count, tb.Count); i++)
            {
                int c;
                if (char.IsDigit(ta[i][0]) && char.IsDigit(tb[i][0]))
                {
                    string x = ta[i].TrimStart('0'), y = tb[i].TrimStart('0');
                    c = x.Length.CompareTo(y.Length);
                    if (c == 0) c = string.CompareOrdinal(x, y);
                }
                else c = string.Compare(ta[i], tb[i], StringComparison.CurrentCultureIgnoreCase);
                if (c != 0) return c;
            }
            return ta.Count.CompareTo(tb.Count);
        }

        // Phần số của chuỗi ("M12" -> 12), dùng để sắp số hiệu
        public static double Num(string s)
        {
            var m = Regex.Match(s ?? "", @"\d+(\.\d+)?");
            return m.Success ? double.Parse(m.Value, CultureInfo.InvariantCulture) : 0;
        }
    }
}
