using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.DatabaseServices.Filters;
using Autodesk.AutoCAD.Geometry;

namespace ToolQuyHoach.Gk
{
    // Sơ đồ chia tờ trên từng tờ giấy: chèn block TỔNG thu nhỏ sao cho ô của tờ nằm giữa vùng đặt sơ đồ,
    // cắt (XCLIP) chỉ giữ một khúc quanh tờ đó, rồi đặt block ĐÁNH DẤU lên đúng ô của nó.
    // Lỗi sơ đồ chỉ bỏ sơ đồ của tờ đó, không ảnh hưởng việc tạo layout.
    internal sealed class GkSoDo
    {
        public const string Lay = "GK_SODO";
        const string DictKey = "GK_SD";

        sealed class SdCell
        {
            public string Name;
            public double Cx, Cy, W, H, A;
        }

        readonly Database db;
        readonly SdCfg c;
        readonly double le;
        readonly Action<string> msg;
        List<SdCell> cells;
        List<double[]> tbox;    // hộp bao các chữ trong block tổng (x0, y0, x1, y1 tính từ điểm gốc block)
        double scl;
        double[] mg;            // block đánh dấu: tâm x, tâm y, rộng, cao (tính từ điểm gốc block)
        ObjectId tongId, markId;
        int nDone, nMiss, nShrink;
        bool err, reported, hinted;

        public bool Ok { get; private set; }

        public GkSoDo(Database db, SdCfg c, double le, Action<string> msg)
        {
            this.db = db;
            this.c = c;
            this.le = le;
            this.msg = msg;
        }

        // ---------------- lưu / đọc cài đặt ngay trong bản vẽ ----------------

        public static SdCfg Load(Transaction tr, Database db)
        {
            var c = new SdCfg();
            var nod = (DBDictionary)tr.GetObject(db.NamedObjectsDictionaryId, OpenMode.ForRead);
            if (!nod.Contains(DictKey)) return c;
            var v = ((Xrecord)tr.GetObject(nod.GetAt(DictKey), OpenMode.ForRead)).Data?.AsArray();
            if (v == null || v.Length < 4) return c;
            c.On = (short)v[0].Value != 0;
            c.Tong = (string)v[1].Value;
            c.Mark = (string)v[2].Value;
            c.CellMm = (double)v[3].Value;
            for (int i = 4; i + 4 < v.Length; i += 5)
                c.Regs.Add(new SdReg { Name = (string)v[i].Value, U0 = (double)v[i + 1].Value, V0 = (double)v[i + 2].Value, U1 = (double)v[i + 3].Value, V1 = (double)v[i + 4].Value });
            return c;
        }

        public static void Save(Transaction tr, Database db, SdCfg c)
        {
            var vals = new List<TypedValue>
            {
                new TypedValue(70, (short)(c.On ? 1 : 0)), new TypedValue(1, c.Tong ?? ""), new TypedValue(1, c.Mark ?? ""), new TypedValue(40, c.CellMm)
            };
            foreach (var r in c.Regs)
            {
                vals.Add(new TypedValue(1, r.Name));
                vals.Add(new TypedValue(40, r.U0));
                vals.Add(new TypedValue(40, r.V0));
                vals.Add(new TypedValue(40, r.U1));
                vals.Add(new TypedValue(40, r.V1));
            }
            var nod = (DBDictionary)tr.GetObject(db.NamedObjectsDictionaryId, OpenMode.ForWrite);
            if (nod.Contains(DictKey))
                ((Xrecord)tr.GetObject(nod.GetAt(DictKey), OpenMode.ForWrite)).Data = new ResultBuffer(vals.ToArray());
            else
            {
                var x = new Xrecord { Data = new ResultBuffer(vals.ToArray()) };
                nod.SetAt(DictKey, x);
                tr.AddNewlyCreatedDBObject(x, true);
            }
        }

        // ---------------- đọc block ----------------

        // Các ô trong block: polyline kín 4 đỉnh có số hiệu bên trong (tọa độ tính từ điểm gốc block)
        public static int CountCells(Transaction tr, Database db, string name) => ReadCells(tr, db, name)?.Count ?? 0;

        static List<SdCell> ReadCells(Transaction tr, Database db, string name)
        {
            var bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
            if (string.IsNullOrEmpty(name) || !bt.Has(name)) return null;
            var btr = (BlockTableRecord)tr.GetObject(bt[name], OpenMode.ForRead);
            var xf = Matrix3d.Displacement(Point3d.Origin - btr.Origin);
            var frs = GkGeo.FramesInBtr(tr, bt[name], xf);
            var texts = new List<TextRec>();
            GkGeo.WalkTexts(tr, bt[name], xf, 0, texts);
            var o = new List<SdCell>();
            foreach (var f in frs)
            {
                var t = GkGeo.TextIn(f, texts);
                if (t != null) o.Add(new SdCell { Name = t.Value.S.Trim(), Cx = f.Cx, Cy = f.Cy, W = f.W, H = f.H, A = f.A });
            }
            return o;
        }

        // Hộp bao mọi TEXT / MTEXT / ATTRIB đang hiện trong block (lồng tới 3 cấp) - để đường XCLIP không cắt ngang chữ
        static List<double[]> ReadTextBoxes(Transaction tr, ObjectId id)
        {
            var btr = (BlockTableRecord)tr.GetObject(id, OpenMode.ForRead);
            var o = new List<double[]>();
            WalkBoxes(tr, id, Matrix3d.Displacement(Point3d.Origin - btr.Origin), 0, o);
            return o;
        }

        static void WalkBoxes(Transaction tr, ObjectId btrId, Matrix3d xf, int dep, List<double[]> o)
        {
            foreach (ObjectId id in (BlockTableRecord)tr.GetObject(btrId, OpenMode.ForRead))
            {
                var e = tr.GetObject(id, OpenMode.ForRead) as Entity;
                if (e == null || e is AttributeDefinition || !e.Visible) continue;
                if (e is DBText || e is MText) AddBox(e, xf, o);
                else if (e is BlockReference nb && dep < 3)
                {
                    WalkBoxes(tr, nb.BlockTableRecord, xf * nb.BlockTransform, dep + 1, o);
                    foreach (ObjectId aid in nb.AttributeCollection)
                        if (tr.GetObject(aid, OpenMode.ForRead) is AttributeReference ar && !ar.Invisible) AddBox(ar, xf, o);
                }
            }
        }

        static void AddBox(Entity e, Matrix3d xf, List<double[]> o)
        {
            try
            {
                var ex = e.GeometricExtents;
                var ps = new[] { ex.MinPoint, new Point3d(ex.MaxPoint.X, ex.MinPoint.Y, 0), ex.MaxPoint, new Point3d(ex.MinPoint.X, ex.MaxPoint.Y, 0) }
                         .Select(p => p.TransformBy(xf)).ToList();
                double x0 = ps.Min(p => p.X), y0 = ps.Min(p => p.Y), x1 = ps.Max(p => p.X), y1 = ps.Max(p => p.Y);
                if (x1 - x0 > 1e-9 && y1 - y0 > 1e-9) o.Add(new[] { x0, y0, x1, y1 });
            }
            catch { }
        }

        // Ô mang số hiệu: trùng tên trước, không có thì trùng PHẦN SỐ ("M20" và "20").
        // Nhiều ô cùng trùng thì lấy ô NHỎ nhất (ô to hơn thường là khung viền)
        SdCell Find(string nm)
        {
            if (string.IsNullOrWhiteSpace(nm)) return null;
            string key = nm.Trim().ToUpperInvariant();
            var hit = cells.Where(x => x.Name.ToUpperInvariant() == key).OrderBy(x => x.W * x.H).FirstOrDefault();
            if (hit != null) return hit;
            var k = Regex.Match(key, @"\d+");
            if (!k.Success) return null;
            long num = long.Parse(k.Value);
            return cells.Where(x =>
            {
                var m = Regex.Match(x.Name, @"\d+");
                return m.Success && long.Parse(m.Value) == num;
            }).OrderBy(x => x.W * x.H).FirstOrDefault();
        }

        // Hình của block đánh dấu: chữ nhật LỚN NHẤT vẽ bằng polyline (lấy theo tim nét), không có thì hộp bao các nét
        static double[] MarkGeo(Transaction tr, ObjectId id)
        {
            var btr = (BlockTableRecord)tr.GetObject(id, OpenMode.ForRead);
            var xf = Matrix3d.Displacement(Point3d.Origin - btr.Origin);
            var best = GkGeo.FramesInBtr(tr, id, xf).Where(f => Math.Abs(f.A) < 1e-9).OrderByDescending(f => f.W * f.H).FirstOrDefault();
            if (best != null) return new[] { best.Cx, best.Cy, best.W, best.H };
            double x0 = double.MaxValue, y0 = double.MaxValue, x1 = double.MinValue, y1 = double.MinValue;
            foreach (ObjectId eid in btr)
            {
                var e = tr.GetObject(eid, OpenMode.ForRead) as Entity;
                if (e == null || e is AttributeDefinition) continue;
                try
                {
                    var ex = e.GeometricExtents;
                    x0 = Math.Min(x0, ex.MinPoint.X); y0 = Math.Min(y0, ex.MinPoint.Y);
                    x1 = Math.Max(x1, ex.MaxPoint.X); y1 = Math.Max(y1, ex.MaxPoint.Y);
                }
                catch { }
            }
            if (x1 - x0 <= 1e-9 || y1 - y0 <= 1e-9) return null;
            return new[] { (x0 + x1) / 2 - btr.Origin.X, (y0 + y1) / 2 - btr.Origin.Y, x1 - x0, y1 - y0 };
        }

        // Chuẩn bị trước khi đặt sơ đồ: đọc block, tính tỉ lệ
        public void Init(Transaction tr)
        {
            var bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
            if (string.IsNullOrEmpty(c.Tong) || !bt.Has(c.Tong))
            {
                msg($"  ! Sơ đồ chia tờ: không có block TỔNG \"{c.Tong}\" trong bản vẽ - bỏ qua sơ đồ.");
                return;
            }
            tongId = bt[c.Tong];
            cells = ReadCells(tr, db, c.Tong);
            if (cells == null || cells.Count == 0)
            {
                msg($"  ! Sơ đồ chia tờ: không đọc được ô nào trong block \"{c.Tong}\".\n    Mỗi ô phải là polyline KÍN 4 đỉnh, bên trong có số hiệu TEXT / MTEXT - bỏ qua sơ đồ.");
                return;
            }
            var sizes = cells.Select(x => Math.Max(x.W, x.H)).OrderBy(v => v).ToList();
            double med = sizes[sizes.Count / 2];   // trung vị: không bị khung viền to lớn làm lệch
            if (med <= 1e-9) return;
            scl = Math.Max(0.1, c.CellMm) / med;
            tbox = ReadTextBoxes(tr, tongId);
            Ok = true;
            GkLayouts.MkLayer(tr, db, Lay, 7, true);
            if (!string.IsNullOrEmpty(c.Mark) && bt.Has(c.Mark))
            {
                markId = bt[c.Mark];
                mg = MarkGeo(tr, markId);
            }
            else msg($"  ! Sơ đồ chia tờ: không có block ĐÁNH DẤU \"{c.Mark}\" - chỉ chèn block tổng, không đánh dấu.");
            if (c.Regs.Count == 0)
                msg("  ! Sơ đồ chia tờ: CHƯA CHỌN VÙNG đặt sơ đồ - tạm đặt ở góc dưới phải tờ giấy.\n    (GK > Cài đặt sơ đồ > Chọn vùng)");
            msg($"  Sơ đồ chia tờ: đọc được {cells.Count} ô trong block tổng, 1 ô dài tối đa {c.CellMm:0.#} mm trên giấy"
                + $" (vùng hẹp tự thu nhỏ, tới {c.CellMm / 2:0.#} mm, cho hiện đủ tờ kề).");
        }

        public void Done()
        {
            if (!Ok) return;
            msg($"  Sơ đồ chia tờ: đã đặt cho {nDone} khung" + (nShrink > 0 ? $" ({nShrink} tờ tự thu nhỏ sơ đồ cho hiện đủ tờ kề)." : "."));
            if (nMiss > 0) msg($"  ! {nMiss} khung không tìm thấy ô trùng số hiệu trong block tổng.");
        }

        // ---------------- đặt sơ đồ cho 1 khung ----------------

        // Vùng đặt sơ đồ trên giấy, theo TỈ LỆ so với hộp bao khung tên nên khung tên co giãn thế nào vùng cũng đi theo
        double[] Region(BlockReference br, string tbn, double sx0, double sy0, double sx1, double sy1)
        {
            if (br != null)
                try
                {
                    var ex = br.GeometricExtents;
                    if (ex.MaxPoint.X - ex.MinPoint.X > 1e-6 && ex.MaxPoint.Y - ex.MinPoint.Y > 1e-6)
                    {
                        sx0 = ex.MinPoint.X; sy0 = ex.MinPoint.Y; sx1 = ex.MaxPoint.X; sy1 = ex.MaxPoint.Y;
                    }
                }
                catch { }
            double w = sx1 - sx0, h = sy1 - sy0;
            var fr = !string.IsNullOrEmpty(tbn) ? c.Regs.FirstOrDefault(r => string.Equals(r.Name, tbn, StringComparison.OrdinalIgnoreCase)) : null;
            if (fr == null) fr = c.Regs.FirstOrDefault();
            if (fr != null) return new[] { sx0 + fr.U0 * w, sy0 + fr.V0 * h, sx0 + fr.U1 * w, sy0 + fr.V1 * h };
            return new[] { sx1 - 2 - 5 * c.CellMm, sy0 + 2, sx1 - 2, sy0 + 2 + 4 * c.CellMm };
        }

        // Hộp bao TRÊN GIẤY của 1 ô khi block chèn tại (px, py), tỉ lệ s
        static double[] CBox(SdCell x, double s, double px, double py)
        {
            var t = Tile.MkRot(px + s * x.Cx, py + s * x.Cy, s * x.W, s * x.H, x.A);
            return new[] { t.X0, t.Y0, t.X1, t.Y1 };
        }

        // Ô hiện tại (ci) + các ô KỀ (chạm / sát / chồng mép). Bỏ ô to bao trùm ô hiện tại hoặc to quá 4 lần (khung viền, ô tiêu đề).
        List<int> Near(int ci)
        {
            var cur = cells[ci];
            var b = CBox(cur, 1, 0, 0);
            double g = 0.25 * Math.Max(b[2] - b[0], b[3] - b[1]), a0 = cur.W * cur.H;
            var o = new List<int> { ci };
            for (int i = 0; i < cells.Count; i++)
            {
                if (i == ci || cells[i].W * cells[i].H > 4 * a0) continue;
                var q = CBox(cells[i], 1, 0, 0);
                if (q[0] <= b[0] && q[2] >= b[2] && q[1] <= b[1] && q[3] >= b[3]) continue;
                if (q[0] <= b[2] + g && q[2] >= b[0] - g && q[1] <= b[3] + g && q[3] >= b[1] - g) o.Add(i);
            }
            return o;
        }

        // Hộp bao TRÊN GIẤY (block chèn tại px, py, tỉ lệ s) của các ô idx + chữ nằm trong các ô đó, nới thêm d
        double[] Bound(IEnumerable<int> idx, double s, double px, double py, double d)
        {
            var boxes = idx.Select(i => CBox(cells[i], s, px, py)).ToList();
            double x0 = boxes.Min(q => q[0]), y0 = boxes.Min(q => q[1]), x1 = boxes.Max(q => q[2]), y1 = boxes.Max(q => q[3]);
            foreach (var t0 in tbox)
            {
                double tx0 = px + s * t0[0], ty0 = py + s * t0[1], tx1 = px + s * t0[2], ty1 = py + s * t0[3];
                double cx = (tx0 + tx1) / 2, cy = (ty0 + ty1) / 2;
                if (!boxes.Any(q => cx >= q[0] && cx <= q[2] && cy >= q[1] && cy <= q[3])) continue;
                x0 = Math.Min(x0, tx0); y0 = Math.Min(y0, ty0); x1 = Math.Max(x1, tx1); y1 = Math.Max(y1, ty1);
            }
            return new[] { x0 - d, y0 - d, x1 + d, y1 + d };
        }

        // Khung cắt ôm sát các ô HIỆN TRỌN trong vùng (vis): ô lân cận nào còn lấn vào trong khung thì thu 1 cạnh
        // qua hết ô đó (cạnh mất ít diện tích nhất, không cắt vào ô bắt buộc giữ) -> không còn mẩu ô / cạnh khung ló ra.
        // cb: hộp các ô trên giấy ; must: ô hiện tại + ô kề hiện trọn ; pad: khe chừa cho nét viền
        double[] Tight(HashSet<int> vis, List<int> must, List<double[]> cb, double s, double px, double py, double pad, double big)
        {
            double e = 0.01 * pad;
            bool Inside(double[] q, double[] r) => q[0] >= r[0] - e && q[2] <= r[2] + e && q[1] >= r[1] - e && q[3] <= r[3] + e;
            var k = Bound(vis, s, px, py, pad);
            var skip = new HashSet<int>();
            for (int it = 0; it < 200; it++)
            {
                int p = -1;
                for (int i = 0; i < cells.Count && p < 0; i++)
                {
                    if (vis.Contains(i) || skip.Contains(i) || cells[i].W * cells[i].H > big) continue;
                    var q = cb[i];
                    if (Math.Min(q[2], k[2]) - Math.Max(q[0], k[0]) > 2 * pad && Math.Min(q[3], k[3]) - Math.Max(q[1], k[1]) > 2 * pad) p = i;
                }
                if (p < 0) break;
                var pq = cb[p];
                double[] nv = { pq[2] - pad, pq[3] - pad, pq[0] + pad, pq[1] + pad };
                double[] best = null;
                double bl = double.MaxValue;
                for (int j = 0; j < 4; j++)
                {
                    if (j < 2 ? nv[j] <= k[j] : nv[j] >= k[j]) continue;
                    var t = (double[])k.Clone();
                    t[j] = nv[j];
                    if (t[0] >= t[2] || t[1] >= t[3] || !must.All(i => Inside(cb[i], t))) continue;
                    double lost = (k[2] - k[0]) * (k[3] - k[1]) - (t[2] - t[0]) * (t[3] - t[1]);
                    if (lost < bl) { bl = lost; best = t; }
                }
                if (best == null) { skip.Add(p); continue; }   // ô chồng lên ô bắt buộc giữ: đành để
                vis.RemoveWhere(i => !Inside(cb[i], best));
                k = Bound(vis, s, px, py, pad);
            }
            return k;
        }

        // XCLIP theo hình chữ nhật (tọa độ giấy) - kiểu "New boundary > Rectangular" của AutoCAD:
        // biên chỉ gồm 2 điểm (góc dưới trái + góc trên phải, hệ tọa độ block) -> CAD nhận là biên CHỮ NHẬT,
        // kéo grip vẫn giữ hình chữ nhật. Block bị xoay (biên không song song trục block) mới dùng biên 4 đỉnh (Polygonal).
        static void Clip(Transaction tr, BlockReference br, double x0, double y0, double x1, double y1)
        {
            var inv = br.BlockTransform.Inverse();
            var q4 = new[] { new Point3d(x0, y0, 0), new Point3d(x1, y0, 0), new Point3d(x1, y1, 0), new Point3d(x0, y1, 0) }
                     .Select(p => p.TransformBy(inv)).ToList();
            double bx0 = q4.Min(q => q.X), by0 = q4.Min(q => q.Y), bx1 = q4.Max(q => q.X), by1 = q4.Max(q => q.Y);
            double tol = 1e-6 * Math.Max(1.0, Math.Max(bx1 - bx0, by1 - by0));
            bool axis = q4.All(q => (Math.Abs(q.X - bx0) <= tol || Math.Abs(q.X - bx1) <= tol) && (Math.Abs(q.Y - by0) <= tol || Math.Abs(q.Y - by1) <= tol));
            var pts = new Point2dCollection();
            if (axis)
            {
                pts.Add(new Point2d(bx0, by0));
                pts.Add(new Point2d(bx1, by1));
            }
            else
                foreach (var q in q4) pts.Add(new Point2d(q.X, q.Y));
            var sf = new SpatialFilter { Definition = new SpatialFilterDefinition(pts, Vector3d.ZAxis, 0, double.PositiveInfinity, double.NegativeInfinity, true) };
            if (br.ExtensionDictionary.IsNull) br.CreateExtensionDictionary();
            var xd = (DBDictionary)tr.GetObject(br.ExtensionDictionary, OpenMode.ForWrite);
            var fd = new DBDictionary();
            xd.SetAt("ACAD_FILTER", fd);
            tr.AddNewlyCreatedDBObject(fd, true);
            fd.SetAt("SPATIAL", sf);
            tr.AddNewlyCreatedDBObject(sf, true);
        }

        void PutMark(Transaction tr, BlockTableRecord ps, SdCell x, double s, double px, double py)
        {
            double cx = px + s * x.Cx, cy = py + s * x.Cy, tw = s * x.W, th = s * x.H, rot = x.A, bw = mg[2], bh = mg[3];
            // block nằm ngang mà ô đứng (hoặc ngược lại): quay thêm 90 độ
            if ((bw >= bh && tw < th) || (bw < bh && tw >= th))
            {
                rot += Math.PI / 2;
                double d = tw; tw = th; th = d;
            }
            double sx = tw / bw, sy = th / bh;
            var btr = (BlockTableRecord)tr.GetObject(markId, OpenMode.ForRead);
            // block chỉ cho co giãn đều (block động, "Scale uniformly"): lấy tỉ lệ nhỏ hơn để nằm gọn trong ô
            bool uni = btr.IsDynamicBlock || btr.BlockScaling == BlockScaling.Uniform;
            if (uni) sx = sy = Math.Min(sx, sy);
            double ox = mg[0] * sx, oy = mg[1] * sy, ca = Math.Cos(rot), sa = Math.Sin(rot);
            var br = new BlockReference(new Point3d(cx - (ox * ca - oy * sa), cy - (ox * sa + oy * ca), 0), markId)
            {
                ScaleFactors = new Scale3d(sx, sy, Math.Abs(sx - sy) < 1e-9 ? sx : 1.0),
                Rotation = rot
            };
            br.SetDatabaseDefaults();
            br.Layer = Lay;
            ps.AppendEntity(br);
            tr.AddNewlyCreatedDBObject(br, true);
            GkLayouts.AddAtts(tr, br, markId);
            if (!reported)
            {
                msg($"  Block đánh dấu: khổ gốc {bw:0.###} x {bh:0.###} ; ô trên giấy {tw:0.###} x {th:0.###} mm ; tỉ lệ {sx:0.#####} x {sy:0.#####}");
                reported = true;
            }
        }

        // v trong [lo, hi]; khoảng rỗng (nhóm to hơn vùng) -> c
        static double Mid(double v, double lo, double hi, double c) => lo > hi ? c : Math.Min(hi, Math.Max(lo, v));

        // nm: số hiệu khung ; (ccx, ccy, fw, fh): viewport trên giấy ; br, tbn: khung tên vừa chèn (có thể null)
        public void Put(Transaction tr, BlockTableRecord ps, string nm, double ccx, double ccy, double fw, double fh, BlockReference br, string tbn)
        {
            if (!Ok) return;
            try
            {
                var cur = Find(nm);
                if (cur == null)
                {
                    if (++nMiss <= 5) msg($"  ! Sơ đồ chia tờ: không thấy ô mang số hiệu \"{nm}\" trong block tổng - tờ này không có sơ đồ.");
                    return;
                }
                var reg = Region(br, tbn, ccx - fw / 2 - le, ccy - fh / 2 - le, ccx + fw / 2 + le, ccy + fh / 2 + le);
                double rw = reg[2] - reg[0], rh = reg[3] - reg[1], mx = 0.03 * rw, my = 0.03 * rh;
                // tỉ lệ: "1 ô dài" là cỡ lớn nhất; vùng hẹp không chứa hết tờ hiện tại + các tờ kề thì tự thu nhỏ
                // (tới 1/2) cho các tờ kề hiện trọn cả số hiệu, không bị cắt cụt
                int ci = cells.IndexOf(cur);
                var near = Near(ci);
                var grp = Bound(near, 1, 0, 0, 0);
                double gw = grp[2] - grp[0], gh = grp[3] - grp[1], s = scl;
                if (gw > 1e-9 && gh > 1e-9)
                {
                    double sf = Math.Min((rw - 2 * mx) / gw, (rh - 2 * my) / gh);
                    if (sf < s) { s = Math.Max(sf, 0.5 * scl); nShrink++; }
                }
                // vị trí: tờ hiện tại ở giữa vùng; nhóm tờ kề lòi ra ngoài thì dời lại cho cả nhóm nằm trọn trong vùng
                double rcx = (reg[0] + reg[2]) / 2, rcy = (reg[1] + reg[3]) / 2;
                double px = Mid(rcx - s * cur.Cx, reg[0] + mx - s * grp[0], reg[2] - mx - s * grp[2], rcx - s * (grp[0] + grp[2]) / 2);
                double py = Mid(rcy - s * cur.Cy, reg[1] + my - s * grp[1], reg[3] - my - s * grp[3], rcy - s * (grp[1] + grp[3]) / 2);
                // khúc được giữ lại (XCLIP chữ nhật): ôm sát các ô HIỆN TRỌN trong vùng đặt sơ đồ (luôn có tờ hiện tại),
                // ô bị vùng cắt dở thì bỏ hẳn -> không còn mẩu ô, cạnh khung ló ra ở mép, không cắt ngang số hiệu
                var bb = CBox(cur, s, px, py);
                // khe chừa (mm giấy) để đường cắt không trùng nét viền ô; nhỏ để cạnh ô bên cạnh không ló ra thành gai
                const double pad = 0.08;
                var keep = new[] { bb[0] - pad, bb[1] - pad, bb[2] + pad, bb[3] + pad };
                var cb = cells.Select(x => CBox(x, s, px, py)).ToList();
                double big = 4 * cur.W * cur.H, ee = 0.01 * pad;
                var vis = new HashSet<int>(Enumerable.Range(0, cells.Count).Where(i => i == ci || cells[i].W * cells[i].H <= big
                    && cb[i][0] >= reg[0] - ee && cb[i][2] <= reg[2] + ee && cb[i][1] >= reg[1] - ee && cb[i][3] <= reg[3] + ee));
                var k = Tight(vis, near.Where(vis.Contains).ToList(), cb, s, px, py, pad, big);
                var tb = tbox.Select(t => new[] { px + s * t[0], py + s * t[1], px + s * t[2], py + s * t[3] }).ToList();
                double x0 = k[0], y0 = k[1], x1 = k[2], y1 = k[3];
                // không còn số hiệu tờ lân cận nào hiện trọn -> nhắc 1 lần: vùng hẹp so với cỡ ô
                if (!hinted && !tb.Any(t => t[0] >= x0 && t[2] <= x1 && t[1] >= y0 && t[3] <= y1
                                         && !(t[0] >= keep[0] && t[2] <= keep[2] && t[1] >= keep[1] && t[3] <= keep[3])))
                {
                    hinted = true;
                    double cw = bb[2] - bb[0], chh = bb[3] - bb[1];
                    double sug = Math.Floor(2 * c.CellMm * (s / scl) * Math.Min(rw / (2.2 * cw), rh / (2.2 * chh))) / 2;
                    msg($"  ! Sơ đồ chia tờ (tờ {nm}): vùng đặt sơ đồ {rw:0.#} x {rh:0.#} mm hẹp so với 1 ô {cw:0.#} x {chh:0.#} mm"
                        + " nên không hiện trọn số hiệu tờ lân cận."
                        + (sug >= 1 && sug < c.CellMm ? $"\n    Giảm \"1 ô dài\" xuống khoảng {sug:0.#} mm hoặc chọn vùng to hơn (GK > Cài đặt sơ đồ)." : ""));
                }
                var ins = new BlockReference(new Point3d(px, py, 0), tongId) { ScaleFactors = new Scale3d(s) };
                ins.SetDatabaseDefaults();
                ins.Layer = Lay;
                ps.AppendEntity(ins);
                tr.AddNewlyCreatedDBObject(ins, true);
                GkLayouts.AddAtts(tr, ins, tongId);
                Clip(tr, ins, x0, y0, x1, y1);
                if (mg != null) PutMark(tr, ps, cur, s, px, py);
                nDone++;
            }
            catch (System.Exception ex)
            {
                if (!err) msg($"  ! Sơ đồ chia tờ: lỗi \"{ex.Message}\" - bỏ qua sơ đồ của tờ này.");
                err = true;
            }
        }
    }
}
