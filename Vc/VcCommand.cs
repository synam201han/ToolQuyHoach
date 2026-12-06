using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using ToolQuyHoach.Common;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Application;

[assembly: CommandClass(typeof(ToolQuyHoach.Vc.VcCommands))]

namespace ToolQuyHoach.Vc
{
    // VC: rải mốc + đánh số + lập bảng tọa độ ranh (VN-2000) ; VCUP / VCXY / VCAT: lệnh phụ
    public class VcCommands
    {
        [CommandMethod("VC")]
        public void Vc()
        {
            var doc = AcApp.DocumentManager.MdiActiveDocument;
            var db = doc.Database;
            var s = SettingsStore.Load<VcSettings>("vc");
            while (true)
            {
                System.Windows.Forms.DialogResult r;
                using (var f = new VcForm(s, VcRun.BlockNames(db), name => VcRun.TagsOf(db, name)))
                    r = AcApp.ShowModalDialog(f);
                if (r == System.Windows.Forms.DialogResult.Retry)
                {
                    // nút "Pick >": chọn block mẫu trên màn hình rồi mở lại hộp thoại
                    var peo = new PromptEntityOptions("\nPick chọn 1 Block mẫu trên màn hình: ");
                    peo.SetRejectMessage("\nĐối tượng bạn chọn không phải là Block!");
                    peo.AddAllowedClass(typeof(BlockReference), false);
                    var pr = doc.Editor.GetEntity(peo);
                    if (pr.Status == PromptStatus.OK)
                        using (var tr = db.TransactionManager.StartTransaction())
                        {
                            s.Block = VcRun.EffectiveName(tr, (BlockReference)tr.GetObject(pr.ObjectId, OpenMode.ForRead));
                            s.Tag = "";
                            tr.Commit();
                        }
                    continue;
                }
                if (r != System.Windows.Forms.DialogResult.OK) { doc.Editor.WriteMessage("\nĐã thoát bảng điều khiển."); return; }
                break;
            }
            SettingsStore.Save("vc", s);
            try
            {
                switch (s.Mode)
                {
                    case 5: Vcup(); break;
                    case 6: Vcxy(); break;
                    case 7: Vcat(); break;
                    default: new VcRun(doc, s).Run(); break;
                }
            }
            catch (System.Exception ex) { doc.Editor.WriteMessage("\nLỗi: " + ex.Message); }
        }

        // VCUP: cập nhật lại toàn bộ Field (bảng liên kết động) theo vị trí mốc hiện tại
        [CommandMethod("VCUP")]
        public void Vcup()
        {
            VcRun.UpdateFields(AcApp.DocumentManager.MdiActiveDocument);
            AcApp.DocumentManager.MdiActiveDocument.Editor.WriteMessage("\nĐã cập nhật lại số liệu bảng tọa độ theo vị trí Block mốc hiện tại.");
        }

        // VCXY: nhập X / Y mới cho mốc -> mốc nhảy tới vị trí đó (X = tung độ = Y của CAD)
        [CommandMethod("VCXY")]
        public void Vcxy()
        {
            var doc = AcApp.DocumentManager.MdiActiveDocument;
            var ed = doc.Editor;
            int cnt = 0;
            while (true)
            {
                var peo = new PromptEntityOptions("\nChọn Block mốc cần nhập lại tọa độ <Enter để thoát>: ") { AllowNone = true };
                peo.SetRejectMessage("\n  Đối tượng bạn chọn không phải là Block.");
                peo.AddAllowedClass(typeof(BlockReference), false);
                var r = ed.GetEntity(peo);
                if (r.Status != PromptStatus.OK) break;
                using (var tr = doc.Database.TransactionManager.StartTransaction())
                {
                    var br = (BlockReference)tr.GetObject(r.ObjectId, OpenMode.ForWrite);
                    var ins = br.Position;
                    ed.WriteMessage($"\n  Hiện tại:  X = {VcRun.F(ins.Y, 3)}   Y = {VcRun.F(ins.X, 3)}");
                    double? nx = AskNum(ed, $"\n  Nhập X (m) mới <{VcRun.F(ins.Y, 3)}>: ");
                    if (nx == null && !lastOk) break;
                    double? ny = AskNum(ed, $"\n  Nhập Y (m) mới <{VcRun.F(ins.X, 3)}>: ");
                    if (ny == null && !lastOk) break;
                    var to = new Point3d(ny ?? ins.X, nx ?? ins.Y, ins.Z);
                    br.TransformBy(Matrix3d.Displacement(to - ins));
                    tr.Commit();
                    cnt++;
                    ed.WriteMessage("\n  -> Đã đổi vị trí mốc.");
                }
            }
            if (cnt > 0)
            {
                VcRun.UpdateFields(doc);
                ed.WriteMessage($"\nĐã cập nhật {cnt} mốc và làm mới bảng tọa độ.");
            }
        }

        bool lastOk;

        // null + lastOk = Enter (giữ nguyên) ; null + !lastOk = Esc
        double? AskNum(Editor ed, string msg)
        {
            var r = ed.GetDouble(new PromptDoubleOptions(msg) { AllowNone = true });
            lastOk = r.Status == PromptStatus.OK || r.Status == PromptStatus.None;
            return r.Status == PromptStatus.OK ? r.Value : (double?)null;
        }

        // VCAT: sắp xếp lại số hiệu (Attribute) các mốc có sẵn cho không đè nhau
        [CommandMethod("VCAT")]
        public void Vcat()
        {
            var doc = AcApp.DocumentManager.MdiActiveDocument;
            var ed = doc.Editor;
            var sel = ed.GetSelection(new PromptSelectionOptions { MessageForAdding = "\nQuét chọn các Block mốc cần sắp xếp lại số hiệu: " },
                                      new SelectionFilter(new[] { new TypedValue(0, "INSERT"), new TypedValue(66, 1) }));
            if (sel.Status != PromptStatus.OK) { ed.WriteMessage("\nKhông có Block có Attribute nào được chọn."); return; }
            var s = SettingsStore.Load<VcSettings>("vc");
            var run = new VcRun(doc, s);
            using (var tr = doc.Database.TransactionManager.StartTransaction())
            {
                var ids = sel.Value.GetObjectIds().ToList();
                var pts = ids.Select(id => ((BlockReference)tr.GetObject(id, OpenMode.ForRead)).Position).ToList();
                Point3d? cen = pts.Count > 2 ? VcRun.BoxCenter(pts) : (Point3d?)null;
                run.ArrangeAtts(tr, ids, cen, true);
                tr.Commit();
            }
            ed.WriteMessage($"\nĐã sắp xếp lại số hiệu cho {sel.Value.Count} Block mốc.");
        }
    }

    internal struct Rect
    {
        public double X1, Y1, X2, Y2;
        public Rect(double x1, double y1, double x2, double y2) { X1 = x1; Y1 = y1; X2 = x2; Y2 = y2; }
        public static Rect Around(Point2d c, double hw, double hh) => new Rect(c.X - hw, c.Y - hh, c.X + hw, c.Y + hh);
        public bool Hits(Rect q) => X1 < q.X2 && X2 > q.X1 && Y1 < q.Y2 && Y2 > q.Y1;
    }

    internal sealed class VcRun
    {
        public const string DefTitle1 = "BẢNG THỐNG KÊ MỐC TỌA ĐỘ", DefTitle2 = "THEO HỆ TỌA ĐỘ QUỐC GIA VN-2000";

        readonly Document doc;
        readonly Database db;
        readonly Editor ed;
        readonly VcSettings s;
        readonly double h;
        readonly int ntp, ntpS;

        public VcRun(Document doc, VcSettings s)
        {
            this.doc = doc;
            db = doc.Database;
            ed = doc.Editor;
            this.s = s;
            h = s.H > 0 ? s.H : 1.0;
            ntp = Math.Max(0, Math.Min(8, s.Dec));
            ntpS = Math.Max(0, Math.Min(8, s.DecS));
        }

        void Msg(string m) => ed.WriteMessage("\n" + m);

        // ---------------------------- tiện ích ----------------------------

        public static string F(double v, int dec) => v.ToString("F" + dec, CultureInfo.InvariantCulture);

        static string IdStr(ObjectId id) => id.OldIdPtr.ToInt64().ToString(CultureInfo.InvariantCulture);

        Point3d Wcs(Point3d p) => p.TransformBy(ed.CurrentUserCoordinateSystem);

        public static Point3d BoxCenter(IEnumerable<Point3d> pts)
        {
            double x1 = double.MaxValue, y1 = double.MaxValue, x2 = double.MinValue, y2 = double.MinValue;
            foreach (var p in pts) { x1 = Math.Min(x1, p.X); y1 = Math.Min(y1, p.Y); x2 = Math.Max(x2, p.X); y2 = Math.Max(y2, p.Y); }
            return new Point3d((x1 + x2) / 2, (y1 + y2) / 2, 0);
        }

        static Point2d P2(Point3d p) => new Point2d(p.X, p.Y);

        // Tăng chuỗi số hiệu: "M01" -> "M02", "A" -> "B", "9" -> "10"
        public static string StrInc(string str)
        {
            if (string.IsNullOrEmpty(str)) return "1";
            char lc = str[str.Length - 1];
            if (char.IsLetter(lc) && lc < 128)
            {
                char nc = char.IsUpper(lc) ? (char)Math.Min(lc + 1, 'Z') : (char)Math.Min(lc + 1, 'z');
                return str.Substring(0, str.Length - 1) + nc;
            }
            int i = str.Length;
            while (i > 0 && char.IsDigit(str[i - 1])) i--;
            string num0 = str.Substring(i);
            long v = (num0.Length > 0 && long.TryParse(num0, out var t) ? t : 0) + 1;
            return str.Substring(0, i) + v.ToString().PadLeft(num0.Length, '0');
        }

        List<string> Names(int n)
        {
            var res = new List<string>();
            string cur = string.IsNullOrWhiteSpace(s.AttStart) ? "1" : s.AttStart;
            for (int i = 0; i < n; i++) { res.Add(s.AttPre + cur); cur = StrInc(cur); }
            return res;
        }

        public static string EffectiveName(Transaction tr, BlockReference br)
        {
            var id = br.IsDynamicBlock ? br.DynamicBlockTableRecord : br.BlockTableRecord;
            return ((BlockTableRecord)tr.GetObject(id, OpenMode.ForRead)).Name;
        }

        public static List<string> BlockNames(Database db)
        {
            var res = new List<string>();
            using (var tr = db.TransactionManager.StartOpenCloseTransaction())
            {
                var bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
                foreach (ObjectId id in bt)
                {
                    var b = (BlockTableRecord)tr.GetObject(id, OpenMode.ForRead);
                    if (b.IsLayout || b.IsAnonymous || b.IsFromExternalReference || b.IsDependent) continue;
                    if (string.Equals(b.Name, VcForm.MocChuan, StringComparison.OrdinalIgnoreCase)) continue;
                    res.Add(b.Name);
                }
                tr.Commit();
            }
            res.Sort(StringComparer.OrdinalIgnoreCase);
            return res;
        }

        public static List<string> TagsOf(Database db, string name)
        {
            var res = new List<string>();
            using (var tr = db.TransactionManager.StartOpenCloseTransaction())
            {
                var bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
                if (bt.Has(name))
                    foreach (ObjectId id in (BlockTableRecord)tr.GetObject(bt[name], OpenMode.ForRead))
                        if (tr.GetObject(id, OpenMode.ForRead) is AttributeDefinition ad && !ad.Constant) res.Add(ad.Tag);
                tr.Commit();
            }
            if (res.Count == 0 && string.Equals(name, VcForm.MocChuan, StringComparison.OrdinalIgnoreCase)) res.Add("STT");
            return res;
        }

        // Attribute ghi số hiệu: theo Tag đã chọn; không chọn thì Attribute đầu tiên KHÔNG chứa Field
        // (Attribute có Field, vd tọa độ X / Y, không bao giờ bị ghi đè số hiệu)
        static AttributeReference AttOf(Transaction tr, BlockReference br, string tag, OpenMode mode)
        {
            foreach (ObjectId id in br.AttributeCollection)
            {
                if (!(tr.GetObject(id, mode) is AttributeReference a)) continue;
                if (!string.IsNullOrEmpty(tag))
                {
                    if (string.Equals(a.Tag, tag, StringComparison.OrdinalIgnoreCase)) return a;
                    continue;
                }
                if (!a.HasFields) return a;
            }
            return null;
        }

        static string AttVal(Transaction tr, ObjectId blk, string tag)
        {
            if (blk.IsNull) return "";
            var a = AttOf(tr, (BlockReference)tr.GetObject(blk, OpenMode.ForRead), tag, OpenMode.ForRead);
            return a?.TextString ?? "";
        }

        // Block mốc chuẩn đo đạc MOC_CHUAN (layer 0, màu ByBlock), tạo nếu chưa có
        ObjectId EnsureMocChuan(Transaction tr)
        {
            var bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
            if (bt.Has(VcForm.MocChuan)) return bt[VcForm.MocChuan];
            var btr = new BlockTableRecord { Name = VcForm.MocChuan, Origin = Point3d.Origin };
            bt.UpgradeOpen();
            var id = bt.Add(btr);
            tr.AddNewlyCreatedDBObject(btr, true);
            void Add(Entity e)
            {
                e.Layer = "0";
                e.ColorIndex = 0;
                btr.AppendEntity(e);
                tr.AddNewlyCreatedDBObject(e, true);
            }
            Add(new Line(new Point3d(-2.5, 0, 0), new Point3d(2.5, 0, 0)));
            Add(new Line(new Point3d(0, -2.5, 0), new Point3d(0, 2.5, 0)));
            Add(new Circle(Point3d.Origin, Vector3d.ZAxis, 1.25));
            Add(new Circle(Point3d.Origin, Vector3d.ZAxis, 0.625));
            // 2 góc phần tư tô đặc (polyline cung có bề rộng)
            foreach (var sg in new[] { 1.0, -1.0 })
            {
                var pl = new Polyline();
                pl.AddVertexAt(0, new Point2d(0, 0.3125 * sg), 0.414213562, 0.625, 0.625);
                pl.AddVertexAt(1, new Point2d(-0.3125 * sg, 0), 0, 0.625, 0.625);
                Add(pl);
            }
            Add(new AttributeDefinition(new Point3d(1.5, 1.0, 0), "1", "STT", "STT", db.Textstyle) { Height = 1.0 });
            return id;
        }

        // Đỉnh của đường ranh (khép kín, không lặp điểm đầu); arc = thêm điểm giữa cung
        List<Point3d> CurvePts(Curve c, bool arc)
        {
            var res = new List<Point3d>();
            if (c is Polyline pl)
            {
                int n = pl.NumberOfVertices;
                for (int i = 0; i < n; i++)
                {
                    res.Add(pl.GetPoint3dAt(i));
                    if (arc && Math.Abs(pl.GetBulgeAt(i)) > 1e-6 && (i < n - 1 || pl.Closed))
                        res.Add(pl.GetPointAtParameter(i + 0.5));
                }
            }
            else
            {
                int end = (int)Math.Round(c.EndParam);
                for (int i = 0; i < end; i++)
                {
                    var a = c.GetPointAtParameter(i);
                    res.Add(a);
                    if (!arc) continue;
                    var b = c.GetPointAtParameter(i + 1);
                    var m = c.GetPointAtParameter(i + 0.5);
                    var mid = a + (b - a) / 2;
                    if (m.DistanceTo(mid) > 1e-6 * Math.Max(1.0, a.DistanceTo(b))) res.Add(m);
                }
                if (!c.Closed && end > 0) res.Add(c.EndPoint);
            }
            // bỏ điểm trùng liên tiếp + điểm khép
            var o = new List<Point3d>();
            foreach (var p in res)
                if (o.Count == 0 || o[o.Count - 1].DistanceTo(p) > 1e-8) o.Add(new Point3d(p.X, p.Y, 0));
            if (o.Count > 1 && o[0].DistanceTo(o[o.Count - 1]) < 1e-8) o.RemoveAt(o.Count - 1);
            return o;
        }

        static double SignedArea(List<Point3d> p)
        {
            double a = 0;
            for (int i = 0; i < p.Count; i++)
            {
                var q = p[(i + 1) % p.Count];
                a += p[i].X * q.Y - q.X * p[i].Y;
            }
            return a / 2;
        }

        // Xoay vòng danh sách cho phần tử gần điểm start nhất đứng đầu
        static List<T> RotateTo<T>(List<T> l, Func<T, Point3d> pos, Point3d start)
        {
            int best = 0;
            for (int i = 1; i < l.Count; i++)
                if (pos(l[i]).DistanceTo(start) < pos(l[best]).DistanceTo(start)) best = i;
            return l.Skip(best).Concat(l.Take(best)).ToList();
        }

        Point3d? AskStart(string msg)
        {
            var r = ed.GetPoint(new PromptPointOptions(msg) { AllowNone = true });
            return r.Status == PromptStatus.OK ? Wcs(r.Value) : (Point3d?)null;
        }

        // ------------------------------ chạy ------------------------------

        public void Run()
        {
            List<Point3d> pv = null;          // đỉnh theo thứ tự đánh số (chưa khép)
            List<string> names = null;        // tên mốc
            List<ObjectId> blks = null;       // block mốc tương ứng (đã có sẵn: tùy chọn 4, 5)
            List<Point3d> ring = null;        // vòng ranh
            List<DimEdge> edges = null;       // các cạnh ranh để đo Dim
            Point3d center = Point3d.Origin;
            bool reexport = false;

            switch (s.Mode)
            {
                case 0:     // pick điểm giữa vùng kín -> boundary tạm
                    {
                        var r = ed.GetPoint("\nPick 1 điểm giữa miền kín lô đất: ");
                        if (r.Status != PromptStatus.OK) return;
                        DBObjectCollection objs;
                        try { objs = ed.TraceBoundary(Wcs(r.Value), false); }
                        catch { objs = null; }
                        var c = objs?.OfType<Curve>().OrderByDescending(Area).FirstOrDefault();
                        if (c == null) { Msg("Không tìm được miền kín tại điểm đã pick."); return; }
                        ring = CurvePts(c, s.Arc);
                        edges = VcDim.Edges(c, s.Arc);
                        foreach (DBObject o in objs) o.Dispose();
                        break;
                    }
                case 1:     // polyline ranh có sẵn
                    {
                        var peo = new PromptEntityOptions("\nChọn Polyline ranh đất trên bản vẽ: ");
                        peo.SetRejectMessage("\nPhải chọn Polyline.");
                        peo.AddAllowedClass(typeof(Polyline), false);
                        peo.AddAllowedClass(typeof(Polyline2d), false);
                        peo.AddAllowedClass(typeof(Polyline3d), false);
                        var r = ed.GetEntity(peo);
                        if (r.Status != PromptStatus.OK) return;
                        using (var tr = db.TransactionManager.StartTransaction())
                        {
                            var c = (Curve)tr.GetObject(r.ObjectId, OpenMode.ForRead);
                            if (!c.Closed)
                            {
                                c.UpgradeOpen();
                                if (c is Polyline p) p.Closed = true;
                                else if (c is Polyline2d p2) p2.Closed = true;
                                else if (c is Polyline3d p3) p3.Closed = true;
                                Msg("Lưu ý: Polyline ranh đang hở -> đã được ĐÓNG KÍN để lập bảng.");
                            }
                            ring = CurvePts(c, s.Arc);
                            edges = VcDim.Edges(c, s.Arc);
                            tr.Commit();
                        }
                        break;
                    }
                case 2:     // pick tay từng đỉnh: giữ ĐÚNG thứ tự pick, vẽ lại Polyline ranh
                    {
                        var r = ed.GetPoint("\nPick điểm đầu tiên (đây cũng là điểm số 1): ");
                        if (r.Status != PromptStatus.OK) return;
                        var picks = new List<Point3d> { Wcs(r.Value) };
                        var last = r.Value;
                        while (true)
                        {
                            var r2 = ed.GetPoint(new PromptPointOptions("\nPick điểm tiếp theo (Enter để kết thúc): ")
                                                 { AllowNone = true, UseBasePoint = true, BasePoint = last });
                            if (r2.Status != PromptStatus.OK) break;
                            picks.Add(Wcs(r2.Value));
                            last = r2.Value;
                        }
                        if (picks.Count < 2) { Msg("Cần pick ít nhất 2 điểm."); return; }
                        using (var tr = db.TransactionManager.StartTransaction())
                        {
                            var pl = new Polyline();
                            for (int i = 0; i < picks.Count; i++) pl.AddVertexAt(i, P2(picks[i]), 0, 0, 0);
                            pl.Closed = picks.Count >= 3;
                            pl.SetDatabaseDefaults();
                            ((BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite)).AppendEntity(pl);
                            tr.AddNewlyCreatedDBObject(pl, true);
                            tr.Commit();
                        }
                        pv = picks.Select(p => new Point3d(p.X, p.Y, 0)).ToList();
                        ring = pv;
                        edges = VcDim.Edges(pv, pv.Count >= 3);
                        center = BoxCenter(pv);
                        break;
                    }
                case 3:     // quét block mốc có sẵn -> xuất lại bảng (sắp theo số hiệu)
                    {
                        var ids = SelectBlocks("\nQuét chọn các Block mốc tọa độ trên bản vẽ để xuất lại bảng: ");
                        if (ids == null) { Msg("Không có block nào được chọn."); return; }
                        using (var tr = db.TransactionManager.StartTransaction())
                        {
                            var l = ids.Select((id, i) =>
                            {
                                string v = AttVal(tr, id, s.Tag);
                                return (name: v == "" ? (i + 1).ToString() : v, pt: ((BlockReference)tr.GetObject(id, OpenMode.ForRead)).Position, id, i);
                            }).ToList();
                            l.Sort((a, b) =>
                            {
                                int c = DigitsOf(a.name).CompareTo(DigitsOf(b.name));
                                if (c == 0) c = string.CompareOrdinal(a.name, b.name);
                                return c != 0 ? c : a.i.CompareTo(b.i);
                            });
                            pv = l.Select(x => new Point3d(x.pt.X, x.pt.Y, 0)).ToList();
                            names = l.Select(x => x.name).ToList();
                            blks = l.Select(x => x.id).ToList();
                            tr.Commit();
                        }
                        reexport = true;
                        break;
                    }
                case 4:
                    if (!Renumber(out pv, out names, out blks)) return;
                    reexport = true;
                    break;
            }

            // tùy chọn 1, 2: thứ tự đánh số chạy THEO CHIỀU KIM ĐỒNG HỒ, cho pick lại đỉnh số 1
            if (pv == null && ring != null)
            {
                if (ring.Count < 2) { Msg("Đường ranh không đủ đỉnh."); return; }
                center = BoxCenter(ring);
                pv = new List<Point3d>(ring);
                if (SignedArea(pv) > 0) { pv.Reverse(); pv = RotateTo(pv, p => p, ring[0]); }
                var st = AskStart("\nPick chọn vị trí đỉnh bắt đầu (đánh số 1) <Enter để bỏ qua>: ");
                if (st != null) pv = RotateTo(pv, p => p, st.Value);
            }
            if (pv == null || pv.Count == 0) { Msg("Không lập bảng tọa độ (không có dữ liệu hoặc bạn đã hủy lệnh)."); return; }
            if (names == null) names = Names(pv.Count);

            var rp = ed.GetPoint("\nĐiểm chuẩn bảng tọa độ (phía trên bên trái): ");
            if (rp.Status != PromptStatus.OK) { Msg("Không lập bảng tọa độ (bạn đã hủy lệnh)."); return; }
            var p00 = Wcs(rp.Value);

            List<string[]> excel;
            using (var tr = db.TransactionManager.StartTransaction())
            {
                // B1: cắm mốc - ghi cạnh - sắp số hiệu - ghi Text rời
                if (!reexport)
                {
                    blks = new List<ObjectId>();
                    ObjectId btrId = ObjectId.Null;
                    if (!string.IsNullOrEmpty(s.Block))
                    {
                        var bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
                        if (string.Equals(s.Block, VcForm.MocChuan, StringComparison.OrdinalIgnoreCase)) btrId = EnsureMocChuan(tr);
                        else if (bt.Has(s.Block)) btrId = bt[s.Block];
                        else Msg($"Không tìm thấy Block '{s.Block}' trong bản vẽ -> không rải mốc.");
                    }
                    for (int j = 0; j < pv.Count; j++)
                        blks.Add(btrId.IsNull ? ObjectId.Null : InsertMarker(tr, btrId, pv[j], names[j]));

                    if (s.Dim && edges != null) DimEdges(tr, edges);

                    var mk = blks.Where(id => !id.IsNull).ToList();
                    var obs = mk.Count > 0 ? ArrangeAtts(tr, mk, center) : new List<Rect>(dimBoxes);

                    if (s.Num)
                    {
                        for (int j = 0; j < pv.Count; j++)
                        {
                            double ang = s.Out && ring != null && pv[j].DistanceTo(center) > 1e-9
                                ? Math.Atan2(pv[j].Y - center.Y, pv[j].X - center.X) : 0.25 * Math.PI;
                            var sz = TextSize(names[j], h, db.Textstyle, 1.0);
                            double pad = 0.25 * h, hw = sz.w / 2 + pad, hh2 = sz.h / 2 + pad;
                            var spot = FindSpot(P2(pv[j]), ang, Math.Max(Math.Max(s.OffPt, 0.01), hh2), hw, hh2, obs);
                            obs.Add(Rect.Around(spot, hw, hh2));
                            var space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
                            TextMC(tr, space, names[j], new Point3d(spot.X, spot.Y, 0), h);
                        }
                    }
                }

                // B2: lập bảng tọa độ
                bool link = s.Link && blks != null && blks.Any(id => !id.IsNull);
                if (s.Link && !link) Msg("Cảnh báo: Không có Block mốc để liên kết -> Bảng ghi số liệu TĨNH.");
                if (link)
                {
                    try
                    {
                        if (Convert.ToInt32(AcApp.GetSystemVariable("FIELDEVAL")) > 15) AcApp.SetSystemVariable("FIELDEVAL", (short)15);
                    }
                    catch { }
                    Msg("Bảng LIÊN KẾT ĐỘNG: sau khi di chuyển mốc, gõ lệnh VCUP để cập nhật bảng.");
                }
                excel = DrawTable(tr, p00, pv, names, blks, link);
                tr.Commit();
            }

            if (s.Xls) ExportExcel(excel);
        }

        static long DigitsOf(string s)
        {
            var d = new string(s.Where(char.IsDigit).ToArray());
            return d.Length > 0 && d.Length < 18 && long.TryParse(d, out var v) ? v : 0;
        }

        static double Area(Curve c) { try { return Math.Abs(c.Area); } catch { return 0; } }

        ObjectId[] SelectBlocks(string msg)
        {
            var r = ed.GetSelection(new PromptSelectionOptions { MessageForAdding = msg },
                                    new SelectionFilter(new[] { new TypedValue(0, "INSERT") }));
            return r.Status == PromptStatus.OK ? r.Value.GetObjectIds() : null;
        }

        ObjectId InsertMarker(Transaction tr, ObjectId btrId, Point3d pt, string name)
        {
            var space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
            var br = new BlockReference(pt, btrId) { ScaleFactors = new Scale3d(s.Scale > 0 ? s.Scale : 1.0) };
            br.SetDatabaseDefaults();
            space.AppendEntity(br);
            tr.AddNewlyCreatedDBObject(br, true);
            var btr = (BlockTableRecord)tr.GetObject(btrId, OpenMode.ForRead);
            foreach (ObjectId oid in btr)
            {
                if (!(tr.GetObject(oid, OpenMode.ForRead) is AttributeDefinition ad) || ad.Constant) continue;
                var ar = new AttributeReference();
                ar.SetAttributeFromBlock(ad, br.BlockTransform);
                ar.TextString = ad.TextString;
                br.AttributeCollection.AppendAttribute(ar);
                tr.AddNewlyCreatedDBObject(ar, true);
                if (ad.HasFields) CopyField(tr, ad, ar, br.ObjectId);
            }
            var a = AttOf(tr, br, s.Tag, OpenMode.ForWrite);
            if (a != null)
            {
                a.TextString = name;
                try { a.AdjustAlignment(db); } catch { }
            }
            return br.ObjectId;
        }

        // Attribute có Field (vd hiển thị tọa độ X, Y của chính block mốc): Field trong ATTDEF dùng "?BlockRefId"
        // (lệnh INSERT tự thay bằng block vừa chèn). Chèn bằng code phải tự thay -> không thì Field báo lỗi "####"
        void CopyField(Transaction tr, AttributeDefinition ad, AttributeReference ar, ObjectId brId)
        {
            try
            {
                string code = ad.getTextWithFieldCodes();
                if (string.IsNullOrEmpty(code) || code.IndexOf("%<", StringComparison.Ordinal) < 0) return;
                string me = "%<\\_ObjId " + IdStr(brId) + ">%";
                code = System.Text.RegularExpressions.Regex.Replace(code, @"%<\\_ObjId\s*\?BlockRefId[^>]*>%", me,
                                                                    System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                code = System.Text.RegularExpressions.Regex.Replace(code, @"\?BlockRefId(\s*,\s*\d+)?", me,
                                                                    System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                var f = new Field(code);
                ar.SetField(f);
                tr.AddNewlyCreatedDBObject(f, true);
                try { f.Evaluate(); } catch { }
            }
            catch (System.Exception ex) { Msg($"Cảnh báo: không gán được Field cho Attribute {ar.Tag}: {ex.Message}"); }
        }

        DBText TextMC(Transaction tr, BlockTableRecord space, string txt, Point3d p, double ht)
        {
            var t = new DBText
            {
                TextString = txt,
                Height = ht,
                TextStyleId = db.Textstyle,
                Position = p,
                Justify = AttachmentPoint.MiddleCenter,
                AlignmentPoint = p
            };
            t.SetDatabaseDefaults();
            space.AppendEntity(t);
            tr.AddNewlyCreatedDBObject(t, true);
            try { t.AdjustAlignment(db); } catch { }
            return t;
        }

        // Khung chữ các Dim cạnh ranh: số hiệu mốc phải tránh ra
        readonly List<Rect> dimBoxes = new List<Rect>();

        // Đo các cạnh ranh bằng Dim thật, đặt phía NGOÀI ranh
        void DimEdges(Transaction tr, List<DimEdge> edges)
        {
            var space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
            dimBoxes.AddRange(VcDim.DimRing(tr, db, space, edges, h, s.OffDim, ntpS));
        }

        // ------------------------ chống đè chữ ------------------------

        static (double w, double h) TextSize(string str, double ht, ObjectId style, double wf)
        {
            try
            {
                using (var t = new DBText { TextString = str, Height = ht, TextStyleId = style, WidthFactor = wf })
                {
                    var e = t.GeometricExtents;
                    double w = e.MaxPoint.X - e.MinPoint.X, hh = e.MaxPoint.Y - e.MinPoint.Y;
                    if (w > 0 && hh > 0) return (w, hh);
                }
            }
            catch { }
            return (0.9 * ht * wf * Math.Max(1, str.Length), ht);
        }

        static readonly double[] DistMul = { 1.0, 1.25, 1.6, 2.0, 2.5, 3.2, 4.0, 5.0, 6.5 };
        static readonly int[] DAng = { 0, 15, -15, 30, -30, 45, -45, 60, -60, 75, -75, 90, -90, 105, -105, 120, -120, 135, -135, 150, -150, 165, -165, 180 };

        // Tìm chỗ trống quanh pv: thử các hướng quanh hướng ra ngoài và tăng dần khoảng cách;
        // không có chỗ trống thì lấy vị trí ít chạm nhất
        static Point2d FindSpot(Point2d pv, double ang, double baseD, double hw, double hh, List<Rect> rl)
        {
            double R = DistMul[DistMul.Length - 1] * baseD + hw + hh;
            var near = rl.Where(q => q.X1 < pv.X + R && q.X2 > pv.X - R && q.Y1 < pv.Y + R && q.Y2 > pv.Y - R).ToList();
            Point2d? best = null;
            int bestN = int.MaxValue;
            foreach (var m in DistMul)
                foreach (var da in DAng)
                {
                    double a = ang + da * Math.PI / 180, d = m * baseD;
                    var c = new Point2d(pv.X + d * Math.Cos(a), pv.Y + d * Math.Sin(a));
                    var r = Rect.Around(c, hw, hh);
                    int nh = near.Count(q => r.Hits(q));
                    if (nh == 0) return c;
                    if (nh < bestN) { bestN = nh; best = c; }
                }
            return best ?? new Point2d(pv.X + baseD * Math.Cos(ang), pv.Y + baseD * Math.Sin(ang));
        }

        // Chỗ đặt số hiệu GẦN TÂM block nhất mà không đè vật cản: thử 36 hướng, mỗi hướng bắt đầu từ vị trí chữ vừa
        // sát ký hiệu (nửa cạnh sh) rồi lùi dần từng bước nhỏ; chọn chỗ trống có tâm chữ gần tâm block nhất
        // (hướng ra ngoài ang chỉ dùng để phân xử khi gần bằng nhau). Không có chỗ trống -> chỗ ít chạm nhất, gần nhất
        static Point2d NearSpot(Point2d pv, double ang, double sh, double hw, double hh, List<Rect> rl)
        {
            double gap = 0.1 * hh, span = 8.0 * (sh + hw + hh), dt = Math.Max(0.15 * hh, 1e-4);
            double R = sh + span + hw + hh;
            var near = rl.Where(q => q.X1 < pv.X + R && q.X2 > pv.X - R && q.Y1 < pv.Y + R && q.Y2 > pv.Y - R).ToList();
            Point2d? best = null, least = null;
            double bestCost = double.MaxValue, leastCost = double.MaxValue;
            for (int k = 0; k < 36; k++)
            {
                double da = k <= 18 ? k * 10 : (k - 36) * 10;      // 0, 10 ... 180, -170 ... -10
                double a = ang + da * Math.PI / 180, c = Math.Cos(a), s = Math.Sin(a);
                // khoảng cách nhỏ nhất để khung chữ không chạm ký hiệu
                double t0 = Math.Min(Math.Abs(c) > 1e-9 ? (hw + sh + gap) / Math.Abs(c) : double.MaxValue,
                                     Math.Abs(s) > 1e-9 ? (hh + sh + gap) / Math.Abs(s) : double.MaxValue);
                double tie = 0.02 * hh * Math.Abs(da) / 10;
                for (double t = t0; t <= t0 + span; t += dt)
                {
                    if (t + tie >= bestCost) break;
                    var p = new Point2d(pv.X + t * c, pv.Y + t * s);
                    var r = Rect.Around(p, hw, hh);
                    int nh = 0;
                    foreach (var q in near) if (r.Hits(q)) nh++;
                    if (nh == 0) { bestCost = t + tie; best = p; break; }
                    double lc = nh * 1e6 + t + tie;
                    if (lc < leastCost) { leastCost = lc; least = p; }
                }
            }
            return best ?? least ?? new Point2d(pv.X + (sh + hh) * Math.Cos(ang), pv.Y + (sh + hh) * Math.Sin(ang));
        }

        // Hình bao các đối tượng loại dxf nằm trong vùng bao pts (+ margin) của không gian hiện hành
        List<Rect> Collect(Transaction tr, IList<Point3d> pts, double margin, HashSet<string> dxf, HashSet<ObjectId> excl)
        {
            var res = new List<Rect>();
            if (pts.Count == 0) return res;
            double x1 = pts.Min(p => p.X) - margin, y1 = pts.Min(p => p.Y) - margin;
            double x2 = pts.Max(p => p.X) + margin, y2 = pts.Max(p => p.Y) + margin;
            var reg = new Rect(x1, y1, x2, y2);
            var space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForRead);
            foreach (ObjectId id in space)
            {
                if (excl.Contains(id) || !dxf.Contains(id.ObjectClass.DxfName)) continue;
                try
                {
                    var e = ((Entity)tr.GetObject(id, OpenMode.ForRead)).GeometricExtents;
                    var r = new Rect(e.MinPoint.X, e.MinPoint.Y, e.MaxPoint.X, e.MaxPoint.Y);
                    if (r.Hits(reg)) res.Add(r);
                }
                catch { }
            }
            return res;
        }

        readonly Dictionary<ObjectId, double> symCache = new Dictionary<ObjectId, double>();

        // Nửa cạnh hình vuông bao ký hiệu block (bỏ qua ATTDEF), đã nhân tỉ lệ
        double SymHalf(Transaction tr, BlockReference br)
        {
            if (!symCache.TryGetValue(br.BlockTableRecord, out double r))
            {
                r = 0;
                foreach (ObjectId id in (BlockTableRecord)tr.GetObject(br.BlockTableRecord, OpenMode.ForRead))
                {
                    var e = tr.GetObject(id, OpenMode.ForRead) as Entity;
                    if (e == null || e is AttributeDefinition) continue;
                    try
                    {
                        var x = e.GeometricExtents;
                        r = Math.Max(r, Math.Max(Math.Max(Math.Abs(x.MinPoint.X), Math.Abs(x.MinPoint.Y)),
                                                 Math.Max(Math.Abs(x.MaxPoint.X), Math.Abs(x.MaxPoint.Y))));
                    }
                    catch { }
                }
                symCache[br.BlockTableRecord] = r;
            }
            double sc = Math.Max(Math.Abs(br.ScaleFactors.X), Math.Abs(br.ScaleFactors.Y));
            return r * sc;
        }

        // Dời Attribute số hiệu của từng mốc ra chỗ trống (vẫn thuộc block).
        // Trả về danh sách vật cản (ký hiệu mốc + Attribute đã đặt + Text quanh khu vực)
        // Vật cản = mọi đối tượng ĐANG HIỆN (layer bật, không đóng băng - vd. sau LAYISO) quanh các mốc:
        // chữ, Dim, block nhỏ (theo khung bao) + nét Line / Polyline / Arc / Circle... (chia thành đoạn ngắn).
        // Bỏ qua các block mốc đang sắp xếp (excl) và Hatch.
        List<Rect> CollectShown(Transaction tr, IList<Point3d> pts, double margin, double step, double small, HashSet<ObjectId> excl)
        {
            var res = new List<Rect>();
            if (pts.Count == 0) return res;
            var reg = new Rect(pts.Min(p => p.X) - margin, pts.Min(p => p.Y) - margin, pts.Max(p => p.X) + margin, pts.Max(p => p.Y) + margin);
            var vis = new LayVis(tr, db);
            step = Math.Max(step, 1e-3);

            void Seg(Point2d a, Point2d b)
            {
                // cắt đoạn a-b theo vùng xét (Liang-Barsky) rồi chia nhỏ
                double t0 = 0, t1 = 1, dx = b.X - a.X, dy = b.Y - a.Y;
                double[] p = { -dx, dx, -dy, dy }, q = { a.X - reg.X1, reg.X2 - a.X, a.Y - reg.Y1, reg.Y2 - a.Y };
                for (int i = 0; i < 4; i++)
                {
                    if (Math.Abs(p[i]) < 1e-12) { if (q[i] < 0) return; continue; }
                    double r = q[i] / p[i];
                    if (p[i] < 0) { if (r > t1) return; if (r > t0) t0 = r; }
                    else { if (r < t0) return; if (r < t1) t1 = r; }
                }
                var c0 = new Point2d(a.X + t0 * dx, a.Y + t0 * dy);
                var c1 = new Point2d(a.X + t1 * dx, a.Y + t1 * dy);
                int n = Math.Min(20000, Math.Max(1, (int)Math.Ceiling(c0.GetDistanceTo(c1) / step)));
                for (int i = 0; i < n; i++)
                {
                    var u = c0 + (c1 - c0) * ((double)i / n);
                    var v = c0 + (c1 - c0) * ((double)(i + 1) / n);
                    res.Add(new Rect(Math.Min(u.X, v.X), Math.Min(u.Y, v.Y), Math.Max(u.X, v.X), Math.Max(u.Y, v.Y)));
                }
            }

            void Box(Entity e)
            {
                try
                {
                    var x = e.GeometricExtents;
                    var r = new Rect(x.MinPoint.X, x.MinPoint.Y, x.MaxPoint.X, x.MaxPoint.Y);
                    if (r.Hits(reg)) res.Add(r);
                }
                catch { }
            }

            var space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForRead);
            foreach (ObjectId id in space)
            {
                if (excl.Contains(id)) continue;
                Entity e;
                try { e = tr.GetObject(id, OpenMode.ForRead) as Entity; } catch { continue; }
                if (e == null || e is Hatch) continue;
                if (e is BlockReference br)
                {
                    if (!vis.Enter(br)) continue;
                    // chữ Attribute của block khác
                    foreach (ObjectId aid in br.AttributeCollection)
                        if (tr.GetObject(aid, OpenMode.ForRead) is AttributeReference ar && !ar.Invisible && vis.Shown(ar, br.LayerId) && ar.TextString != "") Box(ar);
                    // ký hiệu block nhỏ (block lớn như khung tên / xref thì bỏ, không thì che hết)
                    if (vis.Shown(br))
                        try
                        {
                            var x = br.GeometricExtents;
                            if (x.MaxPoint.X - x.MinPoint.X <= small && x.MaxPoint.Y - x.MinPoint.Y <= small) Box(br);
                        }
                        catch { }
                    continue;
                }
                if (!vis.Shown(e)) continue;
                try
                {
                    if (e is Line ln) Seg(P2(ln.StartPoint), P2(ln.EndPoint));
                    else if (e is Polyline pl && pl.NumberOfVertices >= 2)
                    {
                        int ns = pl.Closed ? pl.NumberOfVertices : pl.NumberOfVertices - 1;
                        for (int i = 0; i < ns; i++)
                        {
                            if (pl.GetSegmentType(i) == SegmentType.Arc) Chords(pl, i, i + 1, 12);
                            else Seg(pl.GetPoint2dAt(i), pl.GetPoint2dAt((i + 1) % pl.NumberOfVertices));
                        }
                    }
                    else if (e is Curve c && !(e is Xline) && !(e is Ray)) Chords(c, c.StartParam, c.EndParam, 180);
                    else Box(e);    // Text, MText, Dim, ...
                }
                catch { }
            }
            return res;

            // đường cong: chia thành dây cung ngắn
            void Chords(Curve c, double s0, double s1, int n)
            {
                try
                {
                    var prev = P2(c.GetPointAtParameter(s0));
                    for (int i = 1; i <= n; i++)
                    {
                        var p = P2(c.GetPointAtParameter(s0 + (s1 - s0) * i / n));
                        Seg(prev, p);
                        prev = p;
                    }
                }
                catch { }
            }
        }

        public List<Rect> ArrangeAtts(Transaction tr, List<ObjectId> ids, Point3d? cen, bool avoidShown = false)
        {
            var rl = new List<Rect>();
            var info = new List<(Point3d ins, double sh, AttributeReference att, (double w, double h) sz)>();
            var pts = new List<Point3d>();
            double maxSh = 0, maxHt = 0;
            foreach (var id in ids)
            {
                var br = (BlockReference)tr.GetObject(id, OpenMode.ForRead);
                var ins = br.Position;
                double sh = SymHalf(tr, br);
                if (sh <= 0) sh = 0.5;
                pts.Add(ins);
                maxSh = Math.Max(maxSh, sh);
                rl.Add(Rect.Around(P2(ins), sh, sh));
                var a = AttOf(tr, br, s.Tag, OpenMode.ForRead);
                if (a == null || a.TextString == "") continue;
                // block NHÃN thiết kế sẵn (>= 2 Attribute đang hiện, vd TÊN + X + Y trong khung):
                // giữ nguyên vị trí chữ như block gốc, chỉ lấy chữ làm vật cản
                var shown = new List<AttributeReference>();
                foreach (ObjectId aid in br.AttributeCollection)
                    if (tr.GetObject(aid, OpenMode.ForRead) is AttributeReference ar2 && !ar2.Invisible) shown.Add(ar2);
                if (shown.Count >= 2)
                {
                    foreach (var ar2 in shown)
                        try
                        {
                            var x = ar2.GeometricExtents;
                            rl.Add(new Rect(x.MinPoint.X, x.MinPoint.Y, x.MaxPoint.X, x.MaxPoint.Y));
                        }
                        catch { }
                    continue;
                }
                maxHt = Math.Max(maxHt, a.Height);
                info.Add((ins, sh, a, TextSize(a.TextString, a.Height, a.TextStyleId, a.WidthFactor > 0 ? a.WidthFactor : 1.0)));
            }
            // chỉ tránh ký hiệu + chữ của chính các block mốc vừa bắn (và Dim cạnh do lệnh tạo), không tránh chữ khác trong bản vẽ
            rl.AddRange(dimBoxes);
            // chức năng 8: tránh thêm mọi đối tượng đang hiện (sau LAYISO chỉ còn các layer đang cô lập)
            if (avoidShown)
            {
                double u = maxSh + maxHt;
                rl.AddRange(CollectShown(tr, pts, 8.0 * u, Math.Max(0.5 * maxHt, 0.05 * u), 6.0 * u, new HashSet<ObjectId>(ids)));
            }

            foreach (var it in info)
            {
                double pad = 0.2 * it.att.Height, hw = it.sz.w / 2 + pad, hh2 = it.sz.h / 2 + pad;
                double ang = cen != null && cen.Value.DistanceTo(it.ins) > 1e-6
                    ? Math.Atan2(it.ins.Y - cen.Value.Y, it.ins.X - cen.Value.X) : 0.25 * Math.PI;
                var spot = NearSpot(P2(it.ins), ang, it.sh, hw, hh2, rl);
                var a = it.att;
                a.UpgradeOpen();
                try { a.LockPositionInBlock = false; } catch { }
                a.Justify = AttachmentPoint.MiddleCenter;
                a.AlignmentPoint = new Point3d(spot.X, spot.Y, it.ins.Z);
                try { a.AdjustAlignment(db); } catch { }
                rl.Add(Rect.Around(spot, hw, hh2));
            }
            return rl;
        }

        // ------------------- tùy chọn 5: đánh lại STT theo Polyline -------------------

        bool Renumber(out List<Point3d> pv, out List<string> names, out List<ObjectId> blks)
        {
            pv = null; names = null; blks = null;
            var peo = new PromptEntityOptions("\nChọn Polyline ranh đất làm chuẩn thứ tự đánh số: ");
            peo.SetRejectMessage("\nĐối tượng bạn chọn không phải là đường (Polyline / Line / Arc).");
            peo.AddAllowedClass(typeof(Curve), false);
            var rc = ed.GetEntity(peo);
            if (rc.Status != PromptStatus.OK) return false;
            ObjectId[] ids;
            using (var tr = db.TransactionManager.StartTransaction())
            {
                var ent = (Entity)tr.GetObject(rc.ObjectId, OpenMode.ForRead);
                ent.Highlight();
                ids = SelectBlocks("\nQuét chọn các Block mốc cần đánh lại STT: ");
                ent.Unhighlight();
                tr.Commit();
            }
            if (ids == null) { Msg("Không có Block nào được chọn."); return false; }

            var kw = new PromptKeywordOptions("\nChiều đánh số [Thuan/Nguoc] <Thuan>: ") { AllowNone = true };
            kw.Keywords.Add("Thuan");
            kw.Keywords.Add("Nguoc");
            var rk = ed.GetKeywords(kw);
            if (rk.Status != PromptStatus.OK && rk.Status != PromptStatus.None) return false;
            bool rev = rk.Status == PromptStatus.OK && rk.StringResult == "Nguoc";

            using (var tr = db.TransactionManager.StartTransaction())
            {
                var c = (Curve)tr.GetObject(rc.ObjectId, OpenMode.ForRead);
                var l = ids.Select((id, i) =>
                {
                    var p = ((BlockReference)tr.GetObject(id, OpenMode.ForRead)).Position;
                    double d;
                    try { d = c.GetDistAtPoint(c.GetClosestPointTo(p, false)); } catch { d = 0; }
                    return (d, id, p, i);
                }).OrderBy(x => x.d).ThenBy(x => x.i).ToList();
                if (rev) l.Reverse();
                tr.Commit();
                var st = AskStart("\nPick lại vị trí đỉnh bắt đầu (đánh số 1) <Enter để giữ nguyên>: ");
                if (st != null) l = RotateTo(l, x => x.p, st.Value);

                pv = l.Select(x => new Point3d(x.p.X, x.p.Y, 0)).ToList();
                blks = l.Select(x => x.id).ToList();
            }
            names = Names(pv.Count);

            using (var tr = db.TransactionManager.StartTransaction())
            {
                // lượt 1: đọc STT cũ + tìm Text rời tương ứng (trước khi đổi để không lẫn số)
                double tol = Math.Max(Math.Max(4.0 * Math.Abs(s.OffPt), 5.0 * h), 1.0);
                var texts = new List<DBText>();
                var space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForRead);
                foreach (ObjectId id in space)
                    if (id.ObjectClass.DxfName == "TEXT") texts.Add((DBText)tr.GetObject(id, OpenMode.ForRead));
                var olds = blks.Select(id => AttVal(tr, id, s.Tag)).ToList();
                var found = new List<DBText>();
                for (int i = 0; i < blks.Count; i++)
                {
                    var p = pv[i];
                    string old = olds[i];
                    DBText best = null;
                    double bd = double.MaxValue;
                    foreach (var t in texts)
                    {
                        if (old != "" ? t.TextString != old : t.ColorIndex == 5) continue;
                        var tp = t.Justify == AttachmentPoint.BaseLeft ? t.Position : t.AlignmentPoint;
                        if (Math.Abs(tp.X - p.X) > tol || Math.Abs(tp.Y - p.Y) > tol) continue;
                        double d = tp.DistanceTo(p);
                        if (d < bd) { bd = d; best = t; }
                    }
                    found.Add(best);
                }
                // lượt 2: ghi giá trị mới
                int ok = 0;
                for (int i = 0; i < blks.Count; i++)
                {
                    var br = (BlockReference)tr.GetObject(blks[i], OpenMode.ForRead);
                    var a = AttOf(tr, br, s.Tag, OpenMode.ForWrite);
                    if (a != null) { a.TextString = names[i]; try { a.AdjustAlignment(db); } catch { } ok++; }
                    if (found[i] != null) { found[i].UpgradeOpen(); found[i].TextString = names[i]; }
                }
                tr.Commit();
                Msg($"Đã đánh lại STT cho {blks.Count} Block (ghi được Attribute: {ok}).");
            }
            return true;
        }

        // ------------------------------ bảng tọa độ ------------------------------

        string Title()
        {
            var parts = new[] { s.Ttl1, s.Ttl2, s.Ttl3 }.Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim()).ToList();
            return parts.Count == 0 ? DefTitle1 + "|" + DefTitle2 : string.Join("|", parts);
        }

        // Vẽ bảng TT | X (m) | Y (m) | S (m). Đơn vị bảng = h; cột rộng 4h, 12h, 12h, 10h; dòng cao 3h.
        // Dòng cuối lặp lại mốc 1 (khép kín). X (m) = tung độ (Y của CAD), Y (m) = hoành độ (X của CAD).
        List<string[]> DrawTable(Transaction tr, Point3d p00, List<Point3d> pv, List<string> names, List<ObjectId> blks, bool link)
        {
            int m = pv.Count, n = m + 1;            // n dòng (dòng cuối = mốc 1)
            bool showS = s.ShowS;
            double tblW = showS ? 38 : 28;

            // chia bảng: số dòng mỗi cột bảng chia đều (35 dòng -> 18 + 17)
            int rpc = s.Split && s.RowsCol > 0 ? Math.Min(s.RowsCol, 30) : n;
            if (rpc < 1 || rpc > n) rpc = n;
            if (s.Split && rpc < n)
            {
                int k = (n + rpc - 1) / rpc;
                rpc = (n + k - 1) / k;
            }
            int nblk = Math.Max(1, (n + rpc - 1) / rpc);
            double gapW = nblk > 1 ? s.GapCol * h : 0;
            double totW = nblk * tblW * h + (nblk - 1) * gapW;
            if (nblk > 1) Msg($"Bảng tọa độ: {n} dòng -> chia thành {nblk} cột bảng, mỗi cột tối đa {rpc} dòng.");

            // nơi vẽ: block riêng của bảng (gốc = p00) hoặc không gian hiện hành
            BlockTableRecord target;
            Vector3d off;
            ObjectId tblBlk = ObjectId.Null;
            if (s.BlkTbl)
            {
                var bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForWrite);
                int i = 1;
                while (bt.Has("BANG_TOA_DO_" + i)) i++;
                target = new BlockTableRecord { Name = "BANG_TOA_DO_" + i, Origin = Point3d.Origin };
                tblBlk = bt.Add(target);
                tr.AddNewlyCreatedDBObject(target, true);
                off = p00 - Point3d.Origin;
            }
            else
            {
                target = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
                off = new Vector3d(0, 0, 0);
            }
            Point3d P(double x, double y) => new Point3d(x - off.X, y - off.Y, 0);
            T Add<T>(T e) where T : Entity
            {
                e.SetDatabaseDefaults();
                target.AppendEntity(e);
                tr.AddNewlyCreatedDBObject(e, true);
                return e;
            }
            void Ln(double x1, double y1, double x2, double y2) => Add(new Line(P(x1, y1), P(x2, y2)));
            void Txt(string t, double x, double y) { if (!string.IsNullOrEmpty(t)) TextMC(tr, target, t, P(x, y), h); }
            void Fld(string code, double x, double y)
            {
                var mt = Add(new MText { Location = P(x, y), TextHeight = h, Width = 0, Attachment = AttachmentPoint.MiddleCenter, TextStyleId = db.Textstyle, Contents = "0" });
                try
                {
                    var f = new Field(code);
                    mt.SetField(f);
                    tr.AddNewlyCreatedDBObject(f, true);
                    try { f.Evaluate(); } catch { }
                }
                catch { Msg("Cảnh báo: Không gán được Field vào ô bảng."); }
            }
            MText TitleMt(string t) => Add(new MText
            {
                Location = P(p00.X + totW / 2, p00.Y + h),
                TextHeight = h,
                Width = totW,
                Attachment = AttachmentPoint.BottomCenter,
                TextStyleId = db.Textstyle,
                Contents = "\\pqc;" + t.Replace("|", "\\P")
            });

            // tiêu đề: đo chiều cao trước (tạo tạm rồi xóa) để wipeout phủ hết, sau đó vẽ wipeout rồi mới vẽ chữ / nét
            string ttl = s.Ttl ? Title() : "";
            double ttlTop = p00.Y + 0.5 * h;
            if (ttl != "")
            {
                var tmp = TitleMt(ttl);
                try { ttlTop = p00.Y + h + tmp.ActualHeight + 0.5 * h; } catch { ttlTop = p00.Y + h + 2.5 * h * ttl.Split('|').Length; }
                tmp.Erase();
            }
            var wo = CadKit.NewWipeout(new[]
            {
                P2(P(p00.X, ttlTop)), P2(P(p00.X + totW, ttlTop)),
                P2(P(p00.X + totW, p00.Y - (rpc + 1) * 3 * h)), P2(P(p00.X, p00.Y - (rpc + 1) * 3 * h))
            }, Msg);
            if (wo != null) Add(wo);
            if (ttl != "") TitleMt(ttl);

            // id cho Field (tính 1 lần mỗi mốc)
            var bid = new string[m];
            var aid = new string[m];
            var nm = new string[m];
            for (int j = 0; j < m; j++)
            {
                nm[j] = names[j];
                if (blks == null || j >= blks.Count || blks[j].IsNull) continue;
                var br = (BlockReference)tr.GetObject(blks[j], OpenMode.ForRead);
                var a = AttOf(tr, br, s.Tag, OpenMode.ForRead);
                if (a != null && a.TextString != "") nm[j] = a.TextString;   // cột TT = tên thật trong block
                if (link)
                {
                    bid[j] = IdStr(blks[j]);
                    if (a != null) aid[j] = IdStr(a.ObjectId);
                }
            }
            string Coord(string id, int which, int pr) =>
                $"%<\\AcObjProp Object(%<\\_ObjId {id}>%).InsertionPoint \\f \"%pt{which}%lu2%pr{pr}\">%";

            var excel = new List<string[]>();
            double[] cx = { 2, 10, 22, 33 };
            int row = 0;
            for (int ib = 0; ib < nblk; ib++)
            {
                int nr = Math.Min(rpc, n - ib * rpc);
                double x0 = p00.X + ib * (tblW * h + gapW), y0 = p00.Y;
                // khung: 3 đường ngang (đỉnh, dưới dòng tiêu đề cột, đáy) + các đường dọc chia cột
                double yb = y0 - (nr + 1) * 3 * h;
                foreach (var y in new[] { y0, y0 - 3 * h, yb }) Ln(x0, y, x0 + tblW * h, y);
                foreach (var xc in showS ? new double[] { 0, 4, 16, 28, 38 } : new double[] { 0, 4, 16, 28 })
                    Ln(x0 + xc * h, y0, x0 + xc * h, yb);
                var hdr = new[] { "TT", "X (m)", "Y (m)", "S (m)" };
                for (int c = 0; c < (showS ? 4 : 3); c++) Txt(hdr[c], x0 + cx[c] * h, y0 - 1.5 * h);

                for (int ir = 0; ir < nr; ir++, row++)
                {
                    int j = row % m, jp = (row - 1 + m) % m;
                    var p = pv[j];
                    double y = y0 - 3 * h * (ir + 1) - 1.5 * h;
                    string sStr = row > 0 ? F(pv[jp].DistanceTo(p), ntpS) : "";
                    var vals = new[] { nm[j], F(p.Y, ntp), F(p.X, ntp), sStr };

                    if (link && bid[j] != null)
                    {
                        if (aid[j] != null) Fld($"%<\\AcObjProp Object(%<\\_ObjId {aid[j]}>%).TextString>%", x0 + cx[0] * h, y);
                        else Txt(vals[0], x0 + cx[0] * h, y);
                        Fld(Coord(bid[j], 2, ntp), x0 + cx[1] * h, y);
                        Fld(Coord(bid[j], 1, ntp), x0 + cx[2] * h, y);
                    }
                    else
                    {
                        Txt(vals[0], x0 + cx[0] * h, y);
                        Txt(vals[1], x0 + cx[1] * h, y);
                        Txt(vals[2], x0 + cx[2] * h, y);
                    }
                    // cột S ghi lệch lên nửa dòng (giữa 2 mốc)
                    if (showS)
                    {
                        double ys = y + 1.5 * h;
                        if (link && s.LinkS && row > 0 && bid[j] != null && bid[jp] != null)
                            Fld($"%<\\AcExpr ((({Coord(bid[j], 1, 8)})-({Coord(bid[jp], 1, 8)}))^2+(({Coord(bid[j], 2, 8)})-({Coord(bid[jp], 2, 8)}))^2)^0.5 \\f \"%lu2%pr{ntpS}\">%",
                                x0 + cx[3] * h, ys);
                        else Txt(sStr, x0 + cx[3] * h, ys);
                    }
                    excel.Add(showS ? vals : new[] { vals[0], vals[1], vals[2] });
                }
            }

            if (!tblBlk.IsNull)
            {
                var space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
                var br = new BlockReference(p00, tblBlk);
                br.SetDatabaseDefaults();
                space.AppendEntity(br);
                tr.AddNewlyCreatedDBObject(br, true);
            }
            return excel;
        }

        void ExportExcel(List<string[]> rows)
        {
            try
            {
                dynamic sht = Commands.ExcelCommands.PickTargetSheet(ed);
                if (sht == null) return;
                bool withS = s.ShowS;
                int nc = withS ? 4 : 3;
                dynamic all = sht.Range[sht.Cells[1, 1], sht.Cells[rows.Count + 3, nc]];
                all.NumberFormat = "@";
                sht.Cells[1, 1].Value2 = s.Ttl ? Title().Replace("|", " ") : "";
                var arr = new object[rows.Count + 1, nc];
                var hdr = new[] { "TT", "X (m)", "Y (m)", "S (m)" };
                for (int c = 0; c < nc; c++) arr[0, c] = hdr[c];
                for (int r = 0; r < rows.Count; r++)
                    for (int c = 0; c < nc; c++) arr[r + 1, c] = rows[r][c];
                sht.Range[sht.Cells[3, 1], sht.Cells[rows.Count + 3, nc]].Value2 = arr;
                sht.Columns.AutoFit();
                sht.Activate();
                Msg("Đã xuất dữ liệu ra Excel thành công.");
            }
            catch (System.Exception ex) { Msg("Lỗi khi xuất Excel: " + ex.Message); }
        }

        // Cập nhật lại Field toàn bản vẽ (kể cả Field nằm trong block bảng)
        public static void UpdateFields(Document doc)
        {
            var db = doc.Database;
            using (doc.LockDocument())
            using (var tr = db.TransactionManager.StartTransaction())
            {
                void Eval(DBObject o)
                {
                    if (!o.HasFields) return;
                    try
                    {
                        var fid = o.GetField();
                        if (fid.IsNull) return;
                        ((Field)tr.GetObject(fid, OpenMode.ForWrite)).Evaluate();
                        o.UpgradeOpen();
                        if (o is Entity e) e.RecordGraphicsModified(true);
                    }
                    catch { }
                }
                var bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
                foreach (ObjectId bid in bt)
                {
                    var btr = (BlockTableRecord)tr.GetObject(bid, OpenMode.ForRead);
                    if (btr.IsFromExternalReference) continue;
                    foreach (ObjectId id in btr)
                    {
                        var o = tr.GetObject(id, OpenMode.ForRead);
                        Eval(o);
                        if (o is BlockReference br)
                            foreach (ObjectId aid in br.AttributeCollection) Eval(tr.GetObject(aid, OpenMode.ForRead));
                    }
                }
                tr.Commit();
            }
            doc.Editor.Regen();
        }
    }
}
