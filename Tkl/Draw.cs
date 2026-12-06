using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.Colors;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;

namespace ToolQuyHoach.Tkl
{
    // 1 dòng bộ đếm
    internal sealed class SecRow
    {
        public string Layer, Label, Names60, Names200, NamesAll;
        public int Count;
        public int NHat = -1, NBlk = -1;                          // số hatch / block vừa tạo cho loại này (-1 = không áp dụng)
        public System.Drawing.Color Rgb = System.Drawing.Color.Empty;   // màu loại lô (ô màu trong hộp thoại kết quả)
    }

    internal sealed class Section
    {
        public string Title;
        public List<SecRow> Rows;
    }

    // Vẽ vào không gian hiện hành trong 1 transaction
    internal sealed class Draw
    {
        readonly Database db;
        readonly Transaction tr;
        readonly BlockTableRecord space;
        ObjectId style;

        // Chữ, đường bảng... tạo ra (để đưa lên trên hatch)
        public readonly List<ObjectId> Created = new List<ObjectId>();

        public Draw(Database db, Transaction tr, BlockTableRecord space)
        {
            this.db = db;
            this.tr = tr;
            this.space = space;
        }

        public static readonly Color ByLayer = Color.FromColorIndex(ColorMethod.ByLayer, 256);
        public static Color Aci(int i) => Color.FromColorIndex(ColorMethod.ByAci, (short)i);

        // Bảng màu: 35 màu ACI dễ phân biệt, sau đó tự sinh màu RGB không trùng
        public static readonly int[] AciList =
        {
            1, 2, 3, 4, 5, 6, 30, 50, 70, 90, 110, 130, 150, 170, 190, 210, 230,
            11, 41, 61, 81, 121, 141, 161, 181, 201, 221, 241,
            14, 34, 54, 94, 134, 174, 214
        };

        // Màu layer của loại lô: "ĐL lỗi" / "SL lỗi" luôn màu cam để dễ thấy
        // "ĐL chuẩn hóa đầu mỏm" màu 132 (theo layer HATCH_DL_CHMOM người dùng đang dùng)
        public static Color TypeColor(LotType tp, int k) =>
            Catalog.IsLoi(tp.Key) ? Aci(40) : tp.Key == Catalog.MomKey ? Aci(132) : ColorN(tp.Ci >= 0 ? tp.Ci : k);

        // Bảng màu BLOCK lô (RDL, bảng ĐẾM LÔ): KHÔNG trùng màu nào của hatch lô TKL (AciList + cam 40)
        public static readonly int[] BlkAciList =
        {
            20, 140, 60, 200, 100, 240, 160, 80, 220, 120, 180,
            31, 151, 71, 191, 111, 231, 51, 171, 91, 211, 131,
            22, 142, 62, 202, 102, 182
        };

        public static Color BlkColor(int k)
        {
            if (k < BlkAciList.Length) return Aci(BlkAciList[k]);
            int j = k - BlkAciList.Length;
            return Hsv((j * 137.508 + 68.75) % 360.0, j % 2 == 0 ? 0.85 : 0.40, (j / 2) % 2 == 0 ? 0.85 : 0.60);
        }

        public static Color ColorN(int k)
        {
            if (k < AciList.Length) return Aci(AciList[k]);
            int j = k - AciList.Length;
            // góc vàng -> các màu cách xa nhau
            return Hsv(j * 137.508 % 360.0, j % 2 == 0 ? 0.70 : 0.50, (j / 2) % 2 == 0 ? 0.95 : 0.72);
        }

        static Color Hsv(double h, double s, double v)
        {
            h /= 60.0;
            int i = (int)h;
            double f = h - i, p = v * (1 - s), q = v * (1 - s * f), t = v * (1 - s * (1 - f));
            double[][] tab =
            {
                new[] { v, t, p }, new[] { q, v, p }, new[] { p, v, t },
                new[] { p, q, v }, new[] { t, p, v }, new[] { v, p, q }
            };
            var c = tab[i % 6].Select(x => (byte)(int)(0.5 + 255.0 * x)).ToArray();
            return Color.FromRgb(c[0], c[1], c[2]);
        }

        ObjectId Add(Entity e, bool track = true)
        {
            var id = space.AppendEntity(e);
            tr.AddNewlyCreatedDBObject(e, true);
            if (track) Created.Add(id);
            return id;
        }

        // Chèn block tại pt (layer lay, màu ByLayer). Attribute lấy giá trị mặc định; tag = name thì ghi tên lô
        public ObjectId InsertBlock(ObjectId btrId, P2 pt, double sc, string lay, string tag, string name)
        {
            var br = new BlockReference(new Point3d(pt.X, pt.Y, 0), btrId) { Layer = lay, Color = ByLayer };
            if (sc > 0 && Math.Abs(sc - 1) > 1e-12) br.ScaleFactors = new Scale3d(sc);
            var id = Add(br);
            var btr = (BlockTableRecord)tr.GetObject(btrId, OpenMode.ForRead);
            bool first = tag == "*";   // "*" = ghi vào attribute đầu tiên
            if (btr.HasAttributeDefinitions)
                foreach (ObjectId aid in btr)
                {
                    if (!(tr.GetObject(aid, OpenMode.ForRead) is AttributeDefinition ad) || ad.Constant) continue;
                    var ar = new AttributeReference();
                    ar.SetAttributeFromBlock(ad, br.BlockTransform);
                    if (first) { ar.TextString = name; first = false; }
                    else if (!string.IsNullOrEmpty(tag) && tag != "*" && string.Equals(ad.Tag, tag, StringComparison.OrdinalIgnoreCase)) ar.TextString = name;
                    br.AttributeCollection.AppendAttribute(ar);
                    tr.AddNewlyCreatedDBObject(ar, true);
                }
            return id;
        }

        // Tạo layer nếu chưa có
        public string MkLayer(string name, Color col)
        {
            var lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
            if (!lt.Has(name))
            {
                lt.UpgradeOpen();
                var ltr = new LayerTableRecord { Name = name, Color = col };
                lt.Add(ltr);
                tr.AddNewlyCreatedDBObject(ltr, true);
            }
            return name;
        }

        // Kiểu chữ Arial để hiện tiếng Việt
        public void VnStyle()
        {
            var st = (TextStyleTable)tr.GetObject(db.TextStyleTableId, OpenMode.ForRead);
            if (st.Has("TKL_VN")) { style = st["TKL_VN"]; return; }
            st.UpgradeOpen();
            var r = new TextStyleTableRecord { Name = "TKL_VN", FileName = "arial.ttf" };
            style = st.Add(r);
            tr.AddNewlyCreatedDBObject(r, true);
        }

        public ObjectId MkPline(List<Vtx> vs, string lay)
        {
            var pl = new Polyline();
            for (int i = 0; i < vs.Count; i++) pl.AddVertexAt(i, new Point2d(vs[i].P.X, vs[i].P.Y), vs[i].B, 0, 0);
            pl.Closed = true;
            pl.Layer = lay;
            return Add(pl, false);
        }

        // Chữ: giữa (mặc định) hoặc căn trái; aci = null -> màu ByLayer
        public void Text(P2 pt, double h, string str, string lay, bool left = false, int? aci = null)
        {
            if (string.IsNullOrEmpty(str)) return;
            var p = new Point3d(pt.X, pt.Y, 0);
            var t = new DBText();
            t.SetDatabaseDefaults(db);
            if (!style.IsNull) t.TextStyleId = style;
            t.Height = h;
            t.TextString = str;
            t.Layer = lay;
            if (aci.HasValue) t.ColorIndex = aci.Value;
            t.HorizontalMode = left ? TextHorizontalMode.TextLeft : TextHorizontalMode.TextCenter;
            t.VerticalMode = TextVerticalMode.TextVerticalMid;
            t.Position = p;
            t.AlignmentPoint = p;
            Add(t);
            t.AdjustAlignment(db);
        }

        public void Ln(double x1, double y1, double x2, double y2, string lay) =>
            Add(new Line(new Point3d(x1, y1, 0), new Point3d(x2, y2, 0)) { Layer = lay });

        // Ô màu chú thích: hình chữ nhật hatch SOLID trên layer loại (màu ByLayer) + viền trên layer bảng
        void Swatch(double cx, double cy, double w, double hh, string typeLay, string tblLay)
        {
            var c = new[]
            {
                new Point2d(cx - w / 2, cy - hh / 2), new Point2d(cx + w / 2, cy - hh / 2),
                new Point2d(cx + w / 2, cy + hh / 2), new Point2d(cx - w / 2, cy + hh / 2)
            };
            var h = new Hatch();
            try
            {
                Add(h);
                h.Layer = typeLay;
                h.Color = ByLayer;
                h.SetHatchPattern(HatchPatternType.PreDefined, "SOLID");
                var pts = new Point2dCollection(c) { c[0] };
                var bul = new DoubleCollection(new double[pts.Count]);
                h.AppendLoop(HatchLoopTypes.External | HatchLoopTypes.Polyline, pts, bul);
                h.EvaluateHatch(true);
            }
            catch
            {
                if (!h.ObjectId.IsNull) h.Erase();
                else h.Dispose();
            }
            var pl = new Polyline();
            for (int i = 0; i < 4; i++) pl.AddVertexAt(i, c[i], 0, 0, 0);
            pl.Closed = true;
            pl.Layer = tblLay;
            Add(pl);
        }

        // Hatch 1 lô theo polyline biên. Lỗi ở lô nào cũng KHÔNG làm dừng cả lệnh
        public ObjectId AddHatch(ObjectId boundary, string pat, double sc, Color col, string lay, bool asc)
        {
            var h = new Hatch();
            try
            {
                Add(h, false);
                h.Layer = lay;
                h.Color = col;
                if (tr.GetObject(boundary, OpenMode.ForRead) is Polyline pl)
                {
                    h.Normal = pl.Normal;
                    h.Elevation = pl.Elevation;
                }
                if (!string.Equals(pat, "SOLID", StringComparison.OrdinalIgnoreCase)) h.PatternScale = sc;
                h.SetHatchPattern(HatchPatternType.PreDefined, pat);
                h.Associative = asc;
                h.AppendLoop(HatchLoopTypes.Outermost, new ObjectIdCollection { boundary });
                h.EvaluateHatch(true);
                return h.ObjectId;
            }
            catch
            {
                if (!h.ObjectId.IsNull) h.Erase();
                else h.Dispose();
                return ObjectId.Null;
            }
        }

        // Bảng BỘ ĐẾM LÔ: tiêu đề nhóm màu đỏ, chấm màu theo loại, số lô, tên lô
        public void DrawCounter(double x0, double y0, double h, string lay, string title,
                                List<Section> sec, (string a, string b)? tot, bool names,
                                IList<(string a, string b)> sub = null)
        {
            double rh = 2.2 * h, w0 = 3.0 * h;
            int wmax = 0;
            foreach (var s in sec)
            {
                wmax = Math.Max(wmax, s.Title.Length);
                foreach (var r in s.Rows) wmax = Math.Max(wmax, r.Label.Length);
            }
            if (sub != null) foreach (var t in sub) wmax = Math.Max(wmax, (int)(1.2 * t.a.Length));
            double w1 = 0.75 * h * wmax + 2.0 * h, w2 = 5.0 * h, w3 = 0.0;
            if (names)
                foreach (var s in sec)
                    foreach (var r in s.Rows) w3 = Math.Max(w3, 0.75 * h * r.Names60.Length + 2.0 * h);
            double x1 = x0 + w0, x2 = x1 + w1, x3 = x2 + w2, xe = x3 + w3;

            Text(new P2(x1, y0), 1.4 * h, title, lay, true, 1);
            double ytop = y0 - 1.4 * h, y = ytop;
            Ln(x0, y, xe, y, lay);
            foreach (var s in sec)
            {
                y -= 1.5 * rh;
                Text(new P2(x1, y + rh / 2), 1.2 * h, s.Title, lay, true, 1);
                Ln(x0, y, xe, y, lay);
                foreach (var r in s.Rows)
                {
                    y -= rh;
                    double ym = y + rh / 2;
                    Swatch(x0 + w0 / 2, ym, 0.6 * w0, 0.55 * rh, r.Layer, lay);
                    Text(new P2(x1 + h, ym), h, r.Label, lay, true, 7);
                    Text(new P2(x2 + h, ym), h, r.Count.ToString(), lay, true, 7);
                    if (names) Text(new P2(x3 + h, ym), 0.8 * h, r.Names60, lay, true, 8);
                    Ln(x0, y, xe, y, lay);
                }
            }
            // dòng tổng phụ (vd TỔNG LÔ CHUẨN HÓA / KHÔNG CHUẨN HÓA) trước dòng TỔNG SỐ LÔ
            if (sub != null)
                foreach (var t in sub)
                {
                    y -= 1.3 * rh;
                    Text(new P2(x1, y + rh / 2), 1.2 * h, t.a, lay, true, 1);
                    Text(new P2(x2 + h, y + rh / 2), 1.2 * h, t.b, lay, true, 1);
                    Ln(x0, y, xe, y, lay);
                }
            if (tot.HasValue)
            {
                y -= 1.3 * rh;
                Text(new P2(x1, y + rh / 2), 1.2 * h, tot.Value.a, lay, true, 1);
                Text(new P2(x2 + h, y + rh / 2), 1.2 * h, tot.Value.b, lay, true, 1);
                Ln(x0, y, xe, y, lay);
            }
            var cols = names ? new[] { x0, x1, x2, x3, xe } : new[] { x0, x1, x2 };
            foreach (var x in cols) Ln(x, ytop, x, y, lay);
        }

        // Bảng có kẻ khung (thống kê tổng số lô)
        public void DrawTable(double x0, double y0, double h, string lay, string title, string[] heads, List<string[]> rows)
        {
            var all = new List<string[]> { heads };
            all.AddRange(rows);
            int ncol = heads.Length;
            double rh = 2.0 * h;
            var ws = new double[ncol];
            for (int j = 0; j < ncol; j++)
            {
                int mx = all.Max(r => r[j].Length);
                ws[j] = Math.Max(3.0 * h, 0.8 * h * mx + 1.2 * h);
            }
            var xs = new double[ncol];
            double x = x0;
            for (int j = 0; j < ncol; j++) { xs[j] = x; x += ws[j]; }
            double tw = x - x0;
            Text(new P2(x0, y0), 1.3 * h, title, lay, true, 1);
            double ytop = y0 - 1.5 * h;
            for (int r = 0; r < all.Count; r++)
            {
                double cy = ytop - r * rh - rh / 2;
                for (int j = 0; j < ncol; j++) Text(new P2(xs[j] + 0.5 * h, cy), h, all[r][j], lay, true, 7);
            }
            for (int r = 0; r <= all.Count; r++) Ln(x0, ytop - r * rh, x0 + tw, ytop - r * rh, lay);
            foreach (var xv in xs.Concat(new[] { x0 + tw })) Ln(xv, ytop, xv, ytop - all.Count * rh, lay);
        }

        // Thứ tự vẽ: hatch lô lên trên (trên hatch khu đất cũ), rồi nét + chữ + bảng lên trên hatch
        public void DrawOrder(IEnumerable<ObjectId> hatches, IEnumerable<ObjectId> tops)
        {
            ObjectIdCollection Own(IEnumerable<ObjectId> ids)
            {
                var c = new ObjectIdCollection();
                foreach (var id in ids.Distinct())
                    if (!id.IsNull && !id.IsErased && tr.GetObject(id, OpenMode.ForRead).OwnerId == space.ObjectId)
                        c.Add(id);
                return c;
            }
            try
            {
                var dot = (DrawOrderTable)tr.GetObject(space.DrawOrderTableId, OpenMode.ForWrite);
                var hs = Own(hatches);
                if (hs.Count > 0) dot.MoveToTop(hs);
                var ts = Own(tops);
                if (ts.Count > 0) dot.MoveToTop(ts);
            }
            catch { }
        }
    }
}
