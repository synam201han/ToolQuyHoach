using System;
using System.Collections.Generic;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Application;

[assembly: CommandClass(typeof(ToolQuyHoach.Commands.DplCommand))]

namespace ToolQuyHoach.Commands
{
    // DPL: dim từng cạnh polyline. Cạnh thẳng = dim thẳng (aligned) nằm trên cạnh, chữ phía ngoài;
    // cạnh cong = dim cung tròn (chiều dài cung). Khoangcach = đường dim cách polyline bao nhiêu. Polyline kín: chữ ra ngoài lô; polyline hở: chữ bên trái chiều vẽ (Doiphia để đổi).
    // Nhiều lô liền kề chung cạnh -> cạnh chung chỉ dim 1 lần. Dim theo kiểu Dim hiện hành.
    public class DplCommand
    {
        // cài đặt lưu %APPDATA%\ToolQuyHoach\dpl.xml
        public class DplSettings
        {
            public double Off = 0;     // đường dim cách polyline (0 = nằm trên cạnh)
            public double MinLen = 0;  // bỏ cạnh ngắn hơn (0 = dim hết)
            public bool Flip;          // polyline hở: chữ bên phải chiều vẽ (mặc định bên trái)
            public bool Line = true;   // dim cạnh thẳng
            public bool Arc = true;    // dim cung tròn cho đoạn cong
            public bool Shared = true; // cạnh chung 2 lô chỉ dim 1 lần
            public string Style = "";  // kiểu dim ("" = hiện hành)
            public string Layer = "";  // layer dim ("" = hiện hành)
        }
        static DplSettings st;
        static bool flip => st.Flip;
        static double minLen => st.MinLen;
        static double off => st.Off;

        [CommandMethod("DPL", CommandFlags.Modal | CommandFlags.UsePickSet)]
        public void Dpl()
        {
            var doc = AcApp.DocumentManager.MdiActiveDocument;
            var ed = doc.Editor;
            st = ToolQuyHoach.Common.SettingsStore.Load<DplSettings>("dpl");
            try
            {
                var sel = ed.SelectImplied();
                var pre = sel.Status == PromptStatus.OK ? sel.Value.GetObjectIds() : null;
                List<string> styles = new List<string>(), layers = new List<string>();
                string curStyle = "", curLay = "";
                using (var tr = doc.Database.TransactionManager.StartTransaction())
                {
                    var dst = (DimStyleTable)tr.GetObject(doc.Database.DimStyleTableId, OpenMode.ForRead);
                    foreach (ObjectId id in dst) styles.Add(((DimStyleTableRecord)tr.GetObject(id, OpenMode.ForRead)).Name);
                    var lt = (LayerTable)tr.GetObject(doc.Database.LayerTableId, OpenMode.ForRead);
                    foreach (ObjectId id in lt) layers.Add(((LayerTableRecord)tr.GetObject(id, OpenMode.ForRead)).Name);
                    curStyle = ((DimStyleTableRecord)tr.GetObject(doc.Database.Dimstyle, OpenMode.ForRead)).Name;
                    curLay = ((LayerTableRecord)tr.GetObject(doc.Database.Clayer, OpenMode.ForRead)).Name;
                    tr.Commit();
                }
                styles.Sort(StringComparer.OrdinalIgnoreCase);
                layers.Sort(StringComparer.OrdinalIgnoreCase);
                using (var f = new DplForm(st, styles, curStyle, layers, curLay, pre?.Length ?? 0))
                    if (AcApp.ShowModalDialog(f) != System.Windows.Forms.DialogResult.OK) return;
                ToolQuyHoach.Common.SettingsStore.Save("dpl", st);
                if (!st.Line && !st.Arc) { ed.WriteMessage("\nChưa chọn loại dim nào."); return; }

                ObjectId[] ids = pre;
                if (ids != null) ed.SetImpliedSelection(new ObjectId[0]);
                else
                {
                    var r2 = ed.GetSelection(new PromptSelectionOptions { MessageForAdding = "\nChọn các đường cần dim (polyline, line, arc, circle, spline...): " },
                                             new SelectionFilter(new[] { new TypedValue((int)DxfCode.Start, "LWPOLYLINE,POLYLINE,LINE,ARC,CIRCLE,SPLINE,ELLIPSE") }));
                    if (r2.Status != PromptStatus.OK) return;
                    ids = r2.Value.GetObjectIds();
                }
                Go(doc.Database, ed, ids);
            }
            catch (System.Exception ex) { ed.WriteMessage("\nLỗi DPL: " + ex.Message); }
        }

        // kiểu dim + layer theo cài đặt (không có trong bản vẽ -> dùng hiện hành)
        static ObjectId StyleId(Transaction tr, Database db)
        {
            if (string.IsNullOrWhiteSpace(st.Style)) return db.Dimstyle;
            var dst = (DimStyleTable)tr.GetObject(db.DimStyleTableId, OpenMode.ForRead);
            return dst.Has(st.Style) ? dst[st.Style] : db.Dimstyle;
        }

        static void Apply(Transaction tr, Database db, Dimension d, ObjectId sty)
        {
            d.SetDatabaseDefaults(db);
            d.DimensionStyle = sty;
            if (!string.IsNullOrWhiteSpace(st.Layer))
            {
                var lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
                if (!lt.Has(st.Layer))
                {
                    lt.UpgradeOpen();
                    var l = new LayerTableRecord { Name = st.Layer };
                    lt.Add(l);
                    tr.AddNewlyCreatedDBObject(l, true);
                }
                d.Layer = st.Layer;
            }
        }

        static Point2d F2(Point3d p) => new Point2d(p.X, p.Y);

        static void Go(Database db, Editor ed, ObjectId[] ids)
        {
            if (st == null) st = new DplSettings();
            var seen = new HashSet<string>();
            int nL = 0, nA = 0, nPl = 0;
            string K(Point2d p) => $"{Math.Round(p.X, 3)},{Math.Round(p.Y, 3)}";
            using (var tr = db.TransactionManager.StartTransaction())
            {
                var space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
                var sty = StyleId(tr, db);
                var dsr = (DimStyleTableRecord)tr.GetObject(sty, OpenMode.ForRead);
                double h = dsr.Dimtxt * (dsr.Dimscale > 0 ? dsr.Dimscale : 1);
                if (h <= 0) h = DvgCommand.TextH(db);
                foreach (var id in ids)
                {
                    var ent = tr.GetObject(id, OpenMode.ForRead) as Entity;
                    if (ent == null) continue;
                    bool single = false;     // 1 cạnh (line / arc): phía chữ = Polyline hở; cung ra phía lồi
                    (List<Point2d>, List<double>, bool, double)? vx;
                    if (ent is Line ln)
                    {
                        vx = (new List<Point2d> { F2(ln.StartPoint), F2(ln.EndPoint) }, new List<double> { 0, 0 }, false, ln.StartPoint.Z);
                    }
                    else if (ent is Arc ac)
                    {
                        // ARC luôn ngược chiều kim đồng hồ (pháp tuyến +Z) -> bulge dương
                        if (ac.Normal.Z < 0) continue;
                        vx = (new List<Point2d> { F2(ac.StartPoint), F2(ac.EndPoint) }, new List<double> { Math.Tan(ac.TotalAngle / 4), 0 }, false, ac.Center.Z);
                        single = true;
                    }
                    else if (ent is Circle ci)
                    {
                        // đường tròn: dim đường kính
                        if (!st.Arc) continue;
                        var u = new Vector3d(1, 0, 0);
                        var dd = new DiametricDimension(ci.Center - u * ci.Radius, ci.Center + u * ci.Radius, ci.Radius * 0.5, "", sty);
                        Apply(tr, db, dd, sty);
                        space.AppendEntity(dd);
                        tr.AddNewlyCreatedDBObject(dd, true);
                        nA++; nPl++;
                        continue;
                    }
                    else if (ent is Spline || ent is Ellipse)
                    {
                        // spline / elip: dim dây cung 2 đầu, ghi chiều dài đường cong
                        if (!st.Arc) continue;
                        var cv = (Curve)ent;
                        double L = cv.GetDistanceAtParameter(cv.EndParam) - cv.GetDistanceAtParameter(cv.StartParam);
                        if (L < minLen || L < 1e-6) continue;
                        Point2d sA = F2(cv.StartPoint), sB = F2(cv.EndPoint);
                        Point2d mp = F2(cv.GetPointAtDist(L / 2));
                        if (sA.GetDistanceTo(sB) < 1e-6) { sA = F2(cv.GetPointAtDist(L / 4)); sB = F2(cv.GetPointAtDist(3 * L / 4)); }
                        var mid1 = sA + (sB - sA) * 0.5;
                        var dir = mp - mid1;
                        var dl = new AlignedDimension(new Point3d(sA.X, sA.Y, 0), new Point3d(sB.X, sB.Y, 0),
                                                      new Point3d(mp.X + (dir.Length > 1e-9 ? dir.X / dir.Length * off : 0), mp.Y + (dir.Length > 1e-9 ? dir.Y / dir.Length * off : 0), 0),
                                                      "", sty);
                        Apply(tr, db, dl, sty);
                        dl.DimensionText = "L=" + L.ToString("0.00");
                        space.AppendEntity(dl);
                        tr.AddNewlyCreatedDBObject(dl, true);
                        nA++; nPl++;
                        continue;
                    }
                    else vx = DvgCommand.Verts(tr, ent);
                    if (vx == null) continue;
                    var (pts, bu, closed, z) = vx.Value;
                    // bỏ đỉnh trùng liền nhau / đỉnh cuối trùng đỉnh đầu
                    int n = pts.Count;
                    if (n >= 2 && pts[0].GetDistanceTo(pts[n - 1]) < 1e-9) { closed = true; pts.RemoveAt(n - 1); bu.RemoveAt(n - 1); n--; }
                    if (n < 2) continue;
                    nPl++;
                    // chiều polyline (kín): diện tích > 0 = ngược chiều kim đồng hồ -> phía ngoài là bên phải
                    double ar = 0;
                    for (int i = 0; i < n; i++) { var a = pts[i]; var b = pts[(i + 1) % n]; ar += a.X * b.Y - b.X * a.Y; }
                    bool outRight = closed ? ar > 0 : single ? true : flip;
                    int m = closed ? n : n - 1;
                    for (int i = 0; i < m; i++)
                    {
                        Point2d A = pts[i], B = pts[(i + 1) % n];
                        double c = A.GetDistanceTo(B);
                        if (c < 1e-6) continue;
                        double b0 = Math.Abs(bu[i]) < 1e-9 ? 0 : bu[i];
                        string key = string.CompareOrdinal(K(A), K(B)) < 0 ? K(A) + "|" + K(B) : K(B) + "|" + K(A);
                        key += "|" + Math.Round(Math.Abs(b0), 4);
                        if (b0 == 0 ? !st.Line : !st.Arc) continue;
                        if (st.Shared && !seen.Add(key)) continue;   // cạnh chung 2 lô -> dim 1 lần
                        var u = (B - A) / c;
                        var right = new Vector2d(u.Y, -u.X);
                        var outN = outRight ? right : -right;
                        if (b0 == 0)
                        {
                            if (c < minLen) continue;
                            // đường dim cách cạnh 'off' về phía ngoài, chữ ngay phía ngoài đường dim
                            Point3d Q3(Point2d p) => new Point3d(p.X, p.Y, z);
                            var mid0 = A + (B - A) * 0.5;
                            var dm = new AlignedDimension(Q3(A), Q3(B), Q3(mid0 + outN * off), "", sty);
                            Apply(tr, db, dm, sty);
                            space.AppendEntity(dm);
                            tr.AddNewlyCreatedDBObject(dm, true);
                            double gap = Math.Abs(dm.Dimgap) * (dm.Dimscale > 0 ? dm.Dimscale : 1);
                            dm.Dimtmove = 2;
                            dm.TextPosition = Q3(mid0 + outN * (off + gap + 0.6 * h));
                            dm.RecomputeDimensionBlock(true);
                            nL++;
                        }
                        else
                        {
                            double th = 4 * Math.Atan(b0);
                            double len = Math.Abs(th) * c * (1 + b0 * b0) / (4 * Math.Abs(b0));
                            if (len < minLen) continue;
                            double s = b0 * c / 2, r = c * (1 + b0 * b0) / (4 * Math.Abs(b0));
                            var mid = A + (B - A) * 0.5;
                            var arcMid = mid + right * s;
                            var cen = mid + right * (s - r * Math.Sign(b0));
                            Point3d P3(Point2d p) => new Point3d(p.X, p.Y, z);
                            // dim cung tròn (chiều dài cung): cung dim cách cung 'off' về phía ngoài lô
                            var rad = (arcMid - cen) / r;
                            double rd = rad.DotProduct(outN) >= 0 ? r + off : Math.Max(0.1 * r, r - off);
                            var d = new ArcDimension(P3(cen), P3(A), P3(B), P3(cen + rad * rd), "", sty);
                            Apply(tr, db, d, sty);
                            space.AppendEntity(d);
                            tr.AddNewlyCreatedDBObject(d, true);
                            nA++;
                        }
                    }
                }
                tr.Commit();
            }
            ed.WriteMessage($"\n>> DPL: {nPl} đối tượng, {nL} dim cạnh thẳng, {nA} dim cung." + (minLen > 0 ? $" (bỏ cạnh < {minLen:0.##})" : ""));
        }
    }

    // Bảng thông số DPL
    internal sealed class DplForm : System.Windows.Forms.Form
    {
        readonly DplCommand.DplSettings s;
        readonly System.Windows.Forms.TextBox tOff, tMin;
        readonly System.Windows.Forms.ComboBox cSide, cSty, cLay;
        readonly System.Windows.Forms.CheckBox cLine, cArc, cShared;
        const string Cur = "<hiện hành>";

        public DplForm(DplCommand.DplSettings settings, List<string> styles, string curStyle, List<string> layers, string curLay, int preCount)
        {
            s = settings;
            ToolQuyHoach.Common.FormKit.Setup(this, "DPL - Dim từng cạnh polyline");
            var root = new System.Windows.Forms.TableLayoutPanel { ColumnCount = 1, AutoSize = true, AutoSizeMode = System.Windows.Forms.AutoSizeMode.GrowAndShrink };
            string N(double v) => v.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);

            var g1 = ToolQuyHoach.Common.FormKit.Grid();
            cLine = ToolQuyHoach.Common.FormKit.Check(g1, "Dim cạnh thẳng", s.Line);
            cArc = ToolQuyHoach.Common.FormKit.Check(g1, "Dim cung tròn cho đoạn cong (chiều dài cung)", s.Arc);
            root.Controls.Add(ToolQuyHoach.Common.FormKit.Group("Loại dim", g1));

            var g2 = ToolQuyHoach.Common.FormKit.Grid();
            tOff = ToolQuyHoach.Common.FormKit.Row(g2, "Dim cách polyline:", N(s.Off), 80);
            tMin = ToolQuyHoach.Common.FormKit.Row(g2, "Bỏ qua cạnh ngắn hơn:", N(s.MinLen), 80);
            cSide = ToolQuyHoach.Common.FormKit.Combo(g2, "Polyline hở, chữ:", new[] { "Bên trái chiều vẽ", "Bên phải chiều vẽ" }, s.Flip ? 1 : 0, 160);
            cShared = ToolQuyHoach.Common.FormKit.Check(g2, "Cạnh chung 2 lô chỉ dim 1 lần", s.Shared);
            ToolQuyHoach.Common.FormKit.Note(g2, "Polyline kín: dim ra phía ngoài lô. 0 = đường dim nằm ngay trên cạnh.\nBỏ qua cạnh: 0 = dim hết.");
            root.Controls.Add(ToolQuyHoach.Common.FormKit.Group("Vị trí", g2));

            var g3 = ToolQuyHoach.Common.FormKit.Grid();
            var sl = new List<string> { Cur + " (" + curStyle + ")" }; sl.AddRange(styles);
            int si = string.IsNullOrWhiteSpace(s.Style) ? 0 : Math.Max(0, sl.IndexOf(s.Style));
            cSty = ToolQuyHoach.Common.FormKit.Combo(g3, "Kiểu dim:", sl.ToArray(), si, 200);
            ToolQuyHoach.Common.FormKit.Label(g3, "Layer dim:");
            cLay = new System.Windows.Forms.ComboBox { DropDownStyle = System.Windows.Forms.ComboBoxStyle.DropDown, Width = 200 };
            cLay.Items.Add(Cur + " (" + curLay + ")");
            cLay.Items.AddRange(layers.ToArray());
            cLay.Text = string.IsNullOrWhiteSpace(s.Layer) ? (string)cLay.Items[0] : s.Layer;
            g3.Controls.Add(cLay);
            ToolQuyHoach.Common.FormKit.Note(g3, "Gõ tên layer mới -> tự tạo.");
            root.Controls.Add(ToolQuyHoach.Common.FormKit.Group("Kiểu dim / layer", g3));

            var hint = new System.Windows.Forms.Label
            {
                AutoSize = true, ForeColor = ToolQuyHoach.Common.Theme.Accent, Margin = new System.Windows.Forms.Padding(3, 6, 3, 6),
                Text = preCount > 0 ? $"Đang chọn sẵn {preCount} đối tượng -> bấm OK để dim." : "Bấm OK rồi chọn các đường cần dim (polyline, line, arc, circle, spline...)."
            };
            root.Controls.Add(hint);
            root.Controls.Add(ToolQuyHoach.Common.FormKit.OkCancel(this, Save));
            Controls.Add(root);
            ToolQuyHoach.Common.Theme.Apply(this);
        }

        void Save()
        {
            double v = ToolQuyHoach.Common.FormKit.Num(tOff, s.Off);
            if (v >= 0) s.Off = v;
            v = ToolQuyHoach.Common.FormKit.Num(tMin, s.MinLen);
            if (v >= 0) s.MinLen = v;
            s.Flip = cSide.SelectedIndex == 1;
            s.Line = cLine.Checked;
            s.Arc = cArc.Checked;
            s.Shared = cShared.Checked;
            s.Style = cSty.SelectedIndex <= 0 ? "" : (string)cSty.SelectedItem;
            string l = cLay.Text.Trim();
            s.Layer = l.StartsWith(Cur) ? "" : l;
        }
    }
}
