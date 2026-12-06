using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using ToolQuyHoach.Common;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Application;

[assembly: CommandClass(typeof(ToolQuyHoach.Commands.OdaCommand))]

namespace ToolQuyHoach.Commands
{
    // Cài đặt lệnh ODA (lưu %APPDATA%\ToolQuyHoach\oda.xml)
    public class OdaSettings
    {
        public int Mode = 0;                // 0 vẽ mặt cắt từ tim ; 1 offset cả tuyến có sẵn (tạo mới) ; 2 dời cả tuyến có sẵn
        public double Road = 7.5;           // tổng bề rộng mặt đường (m)
        public double WalkL = 5, WalkR = 5; // vỉa hè trái / phải theo chiều vẽ tim
        public bool Same = true;            // 2 vỉa hè bằng nhau
        public double Median = 0;           // dải phân cách giữa (0 = không có)
        public string LayEdge = "MEP DUONG";
        public string LayMed = "";          // "" = như mép đường
        public string LayWalk = "CHI GIOI";
        public bool Trim = true;            // tự cắt nút giao giữa các đường vẽ trong lệnh
        public double Dist = 10;            // chức năng 2, 3: khoảng cách offset / dời
        // nút giao (khi tự cắt nút giao)
        public bool Goc = true;             // bo mép đường + vát chỉ giới ở góc nút giao
        // bảng theo BỀ RỘNG ĐƯỜNG = lòng đường + dải phân cách + 2 vỉa hè (lấy theo đường RỘNG hơn ở nút):
        // bề rộng >= B -> R bo mép, cạnh vát chỉ giới
        public List<GocRow> GocTab = new List<GocRow>();
        public int VatKieu = 0;             // chỉ giới: 0 vát theo bảng ; 1 vát tự động (tiếp xúc cung R + vỉa hè) ; 2 bo cung R + vỉa hè ; 3 để góc nhọn

        public double Total => Road + Math.Max(0, Median) + WalkL + WalkR;

        public static List<GocRow> DefTab() => new List<GocRow>
        {
            new GocRow { B = 13, R = 8, V = 4 },      // đường < 13m cũng lấy dòng đầu
            new GocRow { B = 19, R = 12, V = 6 },
            new GocRow { B = 29, R = 12, V = 6 },
            new GocRow { B = 47, R = 15, V = 7 },
        };

        // bảng đang dùng; còn là bảng mặc định của bản cũ -> đổi sang bảng mặc định hiện tại
        public List<GocRow> Tab()
        {
            if (GocTab == null || GocTab.Count == 0) return DefTab();
            var t = GocTab.OrderBy(x => x.B).ToList();
            var olds = new[]
            {
                new[] { (0.0, 8.0, 3.0), (7.5, 10.0, 4.0), (10.5, 12.0, 5.0), (15.0, 15.0, 5.0) },
                new[] { (0.0, 8.0, 3.0), (13.0, 10.0, 4.0), (17.5, 12.0, 5.0), (25.0, 15.0, 5.0) },
                new[] { (13.0, 8.0, 4.0), (19.0, 12.0, 6.0), (29.0, 15.0, 7.0) },
            };
            foreach (var old in olds)
                if (t.Count == old.Length && t.Zip(old, (a, o) => Math.Abs(a.B - o.Item1) < 1e-9 && Math.Abs(a.R - o.Item2) < 1e-9 && Math.Abs(a.V - o.Item3) < 1e-9).All(x => x))
                    return DefTab();
            return t;
        }
    }

    public class GocRow
    {
        public double B;    // mặt đường >= B (m)
        public double R;    // bán kính bo mép đường (m)
        public double V;    // cạnh vát chỉ giới, đo dọc mỗi chỉ giới từ góc (m)
    }

    // ODA: 1 lệnh cho đường giao thông
    //  1. chọn tim đường liên tục -> tự offset mép đường, dải phân cách, chỉ giới 2 bên, tự cắt nút giao
    //  2. offset cả tuyến có sẵn (nhiều nét song song) sang 1 bên
    //  3. dời cả tuyến có sẵn sang 1 bên
    public class OdaCommand
    {
        // 1 nét sinh ra: kind 1 = mép đường, 3 = dải phân cách, 2 = chỉ giới
        sealed class Edge
        {
            public Curve Geom;
            public int Kind;
            public double W;                        // chỉ giới: bề rộng vỉa hè bên đó
            public int Cut => Kind == 2 ? 2 : 1;    // mép + dải phân cách cắt theo lòng mặt đường
        }

        // nét chuẩn bị vẽ (chưa đưa vào bản vẽ) - để bo / vát góc nút giao trước khi vẽ
        sealed class Piece
        {
            public Curve C;
            public int Kind;        // 1 mép / dải PC, 2 chỉ giới, 3 dải PC của tuyến mới
            public Road Rd;         // null = nét có sẵn
            public double W;
        }

        sealed class Road
        {
            public Curve Center;            // bản sao tim (không nằm trong bản vẽ)
            public Curve Center0;           // = Center (giữ để đảo vỉa hè)
            public bool Bent;               // nét offset đã bị nối góc chữ L -> offset lại trước khi nối lần sau
            public ObjectId Src;            // tim gốc trong bản vẽ (nét được click)
            public HashSet<ObjectId> Srcs = new HashSet<ObjectId>();   // mọi nét ghép thành tim (chuỗi line nối nhau)
            public double HalfEdgeL, HalfEdgeR, HalfWalkL, HalfWalkR;
            public List<Edge> Edges = new List<Edge>();
            public OdaSettings S;
            public bool Flip;
        }

        readonly List<Road> roads = new List<Road>();
        readonly List<ObjectId> drawn = new List<ObjectId>();

        [CommandMethod("ODA", CommandFlags.Modal | CommandFlags.UsePickSet)]
        public void Oda() => Run(true);

        // -ODA: như ODA, dùng cài đặt lần trước, không hiện hộp thoại (dùng cho script)
        [CommandMethod("-ODA", CommandFlags.Modal | CommandFlags.UsePickSet)]
        public void OdaCmd() => Run(false);

        void Run(bool dialog)
        {
            var doc = AcApp.DocumentManager.MdiActiveDocument;
            var db = doc.Database;
            var ed = doc.Editor;
            roads.Clear();
            drawn.Clear();
            var s = SettingsStore.Load<OdaSettings>("oda");

            var pre = ed.SelectImplied();
            var preIds = pre.Status == PromptStatus.OK ? pre.Value.GetObjectIds() : new ObjectId[0];
            if (dialog && !Dialog(doc, s)) return;
            try
            {
                if (s.Mode == 0) Section(doc, s, preIds);
                else Shift(doc, s, preIds);
            }
            catch (System.Exception ex) { ed.WriteMessage("\nLỗi: " + ex.Message); }
        }

        static string N(double v) => v.ToString("0.##", CultureInfo.InvariantCulture);

        static string Desc(OdaSettings s) =>
            $"VH {N(s.WalkL)} + MĐ {N(s.Road)}" + (s.Median > 0 ? $" (DPC {N(s.Median)})" : "") + $" + VH {N(s.WalkR)} = {N(s.WalkL + s.Road + s.Median + s.WalkR)}m";

        // Hộp thoại; nút "Chọn <" lấy layer từ 1 nét trên màn hình rồi mở lại
        static bool Dialog(Autodesk.AutoCAD.ApplicationServices.Document doc, OdaSettings s)
        {
            var db = doc.Database;
            while (true)
            {
                var layers = new List<string>();
                using (var tr = db.TransactionManager.StartTransaction())
                {
                    var lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
                    foreach (ObjectId id in lt) layers.Add(((LayerTableRecord)tr.GetObject(id, OpenMode.ForRead)).Name);
                    tr.Commit();
                }
                layers.Sort(StringComparer.OrdinalIgnoreCase);
                DialogResult r;
                int what;
                using (var f = new OdaForm(s, layers))
                {
                    r = AcApp.ShowModalDialog(f);
                    what = f.PickWhich;
                }
                if (r == DialogResult.Retry)
                {
                    string nm = new[] { "", "MÉP ĐƯỜNG", "DẢI PHÂN CÁCH", "CHỈ GIỚI" }[what];
                    var pr = doc.Editor.GetEntity($"\nChọn 1 nét {nm} trên bản vẽ để lấy layer: ");
                    if (pr.Status == PromptStatus.OK)
                        using (var tr = db.TransactionManager.StartTransaction())
                        {
                            string lay = ((Entity)tr.GetObject(pr.ObjectId, OpenMode.ForRead)).Layer;
                            if (what == 1) s.LayEdge = lay; else if (what == 2) s.LayMed = lay; else s.LayWalk = lay;
                            doc.Editor.WriteMessage($"\n  -> layer {nm}: {lay}");
                            tr.Commit();
                        }
                    continue;
                }
                if (r != DialogResult.OK) return false;
                SettingsStore.Save("oda", s);
                return true;
            }
        }

        // ===================== 1. MẶT CẮT TỪ TIM =====================

        void Section(Autodesk.AutoCAD.ApplicationServices.Document doc, OdaSettings s, ObjectId[] preIds)
        {
            var db = doc.Database;
            var ed = doc.Editor;
            var batches = new List<int>();      // số tuyến của từng lần chọn (để Dao / Hoantac cả lần chọn)
            if (preIds.Length > 0)
            {
                int n0 = AddMany(db, s, preIds);
                if (n0 > 0) { batches.Add(n0); Redraw(db); Report(ed); }
            }
            while (true)
            {
                // chọn kiểu CAD: click 1 tim, hoặc quét khung chọn nhiều tim -> vẽ ngay, rồi chọn tiếp
                string kw = null;
                var pso = new PromptSelectionOptions
                {
                    SingleOnly = true,
                    RejectObjectsOnLockedLayers = true,
                    MessageForAdding = $"\n[{Desc(s)}] Chọn / quét các TIM ĐƯỜNG "
                };
                foreach (var k in new[] { "Thietlap", "Dao", "Hoantac" }) pso.Keywords.Add(k);
                pso.MessageForAdding += pso.Keywords.GetDisplayString(true) + " <kết thúc>: ";
                pso.KeywordInput += (o, e) =>
                {
                    kw = e.Input;
                    if (kw == "Thietlap")
                    {
                        int m = s.Mode;
                        Dialog(doc, s);
                        s.Mode = m;
                        kw = null;
                        ed.WriteMessage($"\n>> {Desc(s)}");
                        return;
                    }
                    if (roads.Count == 0 || batches.Count == 0) { ed.WriteMessage("\nChưa có tuyến nào."); kw = null; return; }
                    int n = Math.Min(batches[batches.Count - 1], roads.Count);
                    var last = roads.Skip(roads.Count - n).ToList();
                    roads.RemoveRange(roads.Count - n, n);
                    if (kw == "Dao")
                    {
                        foreach (var x in last) Build(x.Center0, x.S, !x.Flip, x.Src, x.Srcs);
                        ed.WriteMessage($"\nĐã đảo vỉa hè trái / phải của {n} tuyến vừa chọn.");
                    }
                    else
                    {
                        batches.RemoveAt(batches.Count - 1);
                        ed.WriteMessage($"\nĐã bỏ {n} tuyến vừa chọn.");
                    }
                    Redraw(db);
                    ed.UpdateScreen();
                    kw = null;
                };
                var flt = new SelectionFilter(new[] { new TypedValue((int)DxfCode.Start, "LINE,ARC,LWPOLYLINE,POLYLINE,SPLINE") });
                PromptSelectionResult r;
                // tim nằm trong GROUP (PICKSTYLE = 1) -> click 1 tim CAD chọn cả nhóm, nhảy sang nhiều tim khác.
                // Tạm tắt chọn theo nhóm khi chọn tim
                object ps = null;
                try { ps = AcApp.GetSystemVariable("PICKSTYLE"); AcApp.SetSystemVariable("PICKSTYLE", Convert.ToInt16(ps) & 2); } catch { ps = null; }
                try { r = ed.GetSelection(pso, flt); }
                catch (System.Exception ex) { ed.WriteMessage("\nLỗi: " + ex.Message); continue; }
                finally { if (ps != null) try { AcApp.SetSystemVariable("PICKSTYLE", ps); } catch { } }
                if (r.Status != PromptStatus.OK) break;
                int added = AddMany(db, s, OnePick(db, r.Value));
                ed.SetImpliedSelection(new ObjectId[0]);
                if (added > 0) { batches.Add(added); Redraw(db); Report(ed); }
            }
            ed.WriteMessage($"\nODA: đã vẽ {roads.Count} tuyến, {drawn.Count} nét.");
        }

        // CLICK 1 lần (không quét khung) mà ra nhiều nét (nhóm / nét chồng) -> chỉ giữ nét gần điểm click nhất
        static ObjectId[] OnePick(Database db, SelectionSet ss)
        {
            var ids = ss.GetObjectIds();
            if (ids.Length < 2) return ids;
            var objs = ss.Cast<SelectedObject>().Where(o => o != null).ToList();
            if (objs.Any(o => o.SelectionMethod == SelectionMethod.Window || o.SelectionMethod == SelectionMethod.Crossing || o.SelectionMethod == SelectionMethod.Fence))
                return ids;
            var pk = objs.OfType<PickPointSelectedObject>().FirstOrDefault();
            if (pk == null) return ids;
            var p = pk.PickPoint.PointOnLine;
            ObjectId best = ObjectId.Null; double bd = double.MaxValue;
            using (var tr = db.TransactionManager.StartTransaction())
            {
                foreach (var id in ids)
                {
                    if (!(tr.GetObject(id, OpenMode.ForRead) is Curve c)) continue;
                    double d;
                    try { var q = c.GetClosestPointTo(p, false); d = new Vector2d(q.X - p.X, q.Y - p.Y).Length; } catch { continue; }
                    if (d < bd) { bd = d; best = id; }
                }
                tr.Commit();
            }
            return best.IsNull ? ids : new[] { best };
        }

        // Thêm nhiều tim 1 lần: bỏ nét đã vẽ / đã là tim / nằm trên layer mép, dải PC, chỉ giới
        int AddMany(Database db, OdaSettings s, IEnumerable<ObjectId> ids)
        {
            var ed = AcApp.DocumentManager.MdiActiveDocument.Editor;
            var skipLay = new HashSet<string>(new[] { s.LayEdge, s.LayMed, s.LayWalk }.Where(x => !string.IsNullOrWhiteSpace(x)), StringComparer.OrdinalIgnoreCase);
            var mine = new HashSet<ObjectId>(drawn);
            var list = new List<ObjectId>();
            using (var tr = db.TransactionManager.StartTransaction())
            {
                foreach (var id in ids)
                {
                    if (mine.Contains(id) || roads.Any(x => x.Srcs.Contains(id))) continue;
                    if (!(tr.GetObject(id, OpenMode.ForRead) is Curve c)) continue;
                    if (skipLay.Contains(c.Layer)) continue;
                    list.Add(id);
                }
                tr.Commit();
            }
            int n = 0, bad = 0;
            foreach (var id in list) if (AddRoad(db, id, s)) n++; else bad++;
            if (n == 0 && bad == 0) ed.WriteMessage("\nKhông có tim đường mới (nét đã vẽ / nằm trên layer mép, chỉ giới).");
            else ed.WriteMessage($"\n>> Thêm {n} tuyến" + (bad > 0 ? $", {bad} nét không offset được" : "") + ".");
            return n;
        }

        // Báo nét của tuyến vừa vẽ bị bỏ (để biết vì sao không thấy vỉa hè / lòng đường)
        void Report(Editor ed)
        {
            double tot = stLen[0], inEx = stLen[1], dup = stLen[2];
            if (tot <= 1e-9) return;
            if (inEx > 0.5 * tot)
                ed.WriteMessage($"\n  ! {inEx / tot * 100:0}% nét mặt cắt bị bỏ vì nằm trong lòng đường CÓ SẴN (nét layer mép đường / chỉ giới bên cạnh)." +
                                "\n    Nếu sai: gõ T (Thietlap) bỏ tick \"Tự cắt nút giao\" hoặc đổi layer mép / chỉ giới cho khác layer nét cũ.");
            if (dup > 0.5 * tot)
                ed.WriteMessage($"\n  ! {dup / tot * 100:0}% nét mặt cắt TRÙNG KHÍT nét đã có trên bản vẽ -> không vẽ đè (tuyến này đã có vỉa hè / mép đường).");
        }

        bool AddRoad(Database db, ObjectId id, OdaSettings s)
        {
            Curve c;
            List<ObjectId> used;
            using (var tr = db.TransactionManager.StartTransaction())
            {
                c = tr.GetObject(id, OpenMode.ForRead) as Curve;
                if (c is Ray || c is Xline)
                {
                    AcApp.DocumentManager.MdiActiveDocument.Editor.WriteMessage("\n  ! Tim là đường dựng vô hạn (XLINE / RAY) -> không offset được. Vẽ lại tim bằng LINE / POLYLINE.");
                    tr.Commit();
                    return false;
                }
                used = new List<ObjectId> { id };
                // Tim có thể lệch cao độ (LINE 2 đầu khác Z, pháp tuyến lệch, polyline có elevation...) -
                // tim trên bản vẽ giữ nguyên, chỉ lấy BẢN SAO chiếu xuống mặt Z = 0 để offset
                // -> mép đường, bo, chỉ giới luôn ở cao độ 0
                var f = Flat(c);
                if (f == null)
                {
                    AcApp.DocumentManager.MdiActiveDocument.Editor.WriteMessage("\n  ! Không chiếu được tim xuống cao độ 0.");
                    tr.Commit();
                    return false;
                }
                c = f;
                // đầu tim dừng ở chỉ giới / vỉa hè / hụt trước đường giao -> kéo vào giữa lòng đường giao,
                // không thì không mở được nút giao, không có góc để bo / vát
                if (s.Trim) ReachRoads(tr, db, c, s);
                tr.Commit();
            }
            return c != null && Build(c, Copy(s), false, id, used);
        }

        // Kéo dài 2 đầu tim (bản sao, polyline thẳng ở đầu) tới GIỮA LÒNG ĐƯỜNG giao (giữa 2 nét mép đầu tiên gặp trên tia),
        // chỉ khi đầu tim cách chỉ giới / mép đường giao không quá nửa bề rộng tuyến này
        void ReachRoads(Transaction tr, Database db, Curve c, OdaSettings s)
        {
            if (!(c is Polyline pl) || pl.Closed || pl.NumberOfVertices < 2) return;
            var ed = AcApp.DocumentManager.MdiActiveDocument.Editor;
            double gap = Math.Max(s.WalkL, s.WalkR) + s.Road / 2 + Math.Max(0, s.Median) / 2 + 1;
            const double R = 150;
            var ends = new[] { (st: true, p: pl.StartPoint, d: -pl.GetFirstDerivative(pl.StartParam).GetNormal()),
                               (st: false, p: pl.EndPoint, d: pl.GetFirstDerivative(pl.EndParam).GetNormal()) };
            // nét đích: nét có sẵn trên layer mép / dải PC / chỉ giới + nét của các tuyến đã chọn trong lệnh
            var edge = new HashSet<string>(new[] { s.LayEdge, s.LayMed }.Where(x => !string.IsNullOrWhiteSpace(x)), StringComparer.OrdinalIgnoreCase);
            var walk = new HashSet<string>(new[] { s.LayWalk }.Where(x => !string.IsNullOrWhiteSpace(x)), StringComparer.OrdinalIgnoreCase);
            var tg = new List<(Curve c, int cut)>();
            var tmp = new List<Curve>();
            try
            {
                var space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForRead);
                double ax = ends.Min(e => e.p.X) - R, bx = ends.Max(e => e.p.X) + R, ay = ends.Min(e => e.p.Y) - R, by = ends.Max(e => e.p.Y) + R;
                foreach (ObjectId id in space)
                {
                    if (id.IsErased || !(tr.GetObject(id, OpenMode.ForRead) is Curve x) || x is Ray || x is Xline) continue;
                    int cut = walk.Contains(x.Layer) ? 2 : edge.Contains(x.Layer) ? 1 : 0;
                    if (cut == 0) continue;
                    try
                    {
                        var ex = x.GeometricExtents;
                        if (ex.MaxPoint.X < ax || ex.MinPoint.X > bx || ex.MaxPoint.Y < ay || ex.MinPoint.Y > by) continue;
                    }
                    catch { continue; }
                    var f = Flat0(x);
                    if (f != x) tmp.Add(f);
                    tg.Add((f, cut));
                }
                foreach (var rd in roads)
                    foreach (var e in rd.Edges) tg.Add((e.Geom, e.Cut));
                if (tg.Count == 0) return;

                // các điểm cắt dọc tia (khoảng cách, loại nét), gộp điểm trùng
                List<(double d, int cut)> Hits(Point3d p, Vector3d d)
                {
                    var res = new List<(double d, int cut)>();
                    using (var ray = new Line(p + d * 1e-6, p + d * R))
                        foreach (var (x, cut) in tg)
                        {
                            var col = new Point3dCollection();
                            try { ray.IntersectWith(x, Intersect.OnBothOperands, col, IntPtr.Zero, IntPtr.Zero); } catch { continue; }
                            foreach (Point3d q in col)
                            {
                                double t = new Vector2d(q.X - p.X, q.Y - p.Y).Length;
                                if (t > 1e-6) res.Add((t, cut));
                            }
                        }
                    res = res.OrderBy(h => h.d).ToList();
                    var u = new List<(double d, int cut)>();
                    foreach (var h in res)
                        if (u.Count == 0 || h.d - u[u.Count - 1].d > 1e-3 || h.cut != u[u.Count - 1].cut) u.Add(h);
                    return u;
                }

                foreach (var (st, p, d) in ends)
                {
                    // đầu tim trùng đầu tim tuyến đã chọn (góc chữ L) -> không kéo, nối góc ở Joints
                    if (roads.Any(o => !o.Center.Closed && (o.Center.StartPoint.DistanceTo(p) < 0.05 || o.Center.EndPoint.DistanceTo(p) < 0.05))) continue;
                    var fw = Hits(p, d);
                    if (fw.Count < 1 || fw[0].d > gap) continue;
                    var bw = Hits(p, -d);
                    double L = -1;
                    // gặp chỉ giới (0..n) rồi 2 nét mép liền nhau = lòng đường giao -> tới giữa 2 nét mép đó
                    for (int k = 0; k + 1 < fw.Count; k++)
                    {
                        if (fw[k].cut == 1 && fw[k + 1].cut == 1) { if (fw[k + 1].d <= fw[0].d + 60) L = (fw[k].d + fw[k + 1].d) / 2; break; }
                        if (fw[k].cut != 2) break;
                    }
                    // đầu tim nằm trong lòng đường (mép trước mặt, sau lưng không phải mép):
                    //   đúng trên mép gần -> kéo tới nửa lòng đường ; đã ở giữa lòng (sau lưng cũng là mép) -> giữ nguyên
                    if (L < 0 && fw[0].cut == 1 && (fw.Count == 1 || fw[1].cut == 2))
                    {
                        if (bw.Count > 0 && bw[0].cut == 1) continue;
                        L = fw[0].d / 2;
                    }
                    if (L <= 1e-3) continue;
                    var np = p + d * L;
                    var n2 = new Point2d(np.X, np.Y);
                    int n = pl.NumberOfVertices;
                    if (st)
                    {
                        if (Math.Abs(pl.GetBulgeAt(0)) < 1e-9) pl.SetPointAt(0, n2);
                        else pl.AddVertexAt(0, n2, 0, 0, 0);
                    }
                    else
                    {
                        if (Math.Abs(pl.GetBulgeAt(n - 2)) < 1e-9) pl.SetPointAt(n - 1, n2);
                        else { pl.SetBulgeAt(n - 1, 0); pl.AddVertexAt(n, n2, 0, 0, 0); }
                    }
                    ed.WriteMessage($"\n  Tim kéo dài {L:0.##}m vào lòng đường giao (đầu tim chưa tới nút giao).");
                }
            }
            catch (System.Exception ex) { ed.WriteMessage("\n  ! Kéo dài tim tới đường giao lỗi: " + ex.Message); }
            finally { foreach (var f in tmp) try { f.Dispose(); } catch { } }
        }

        // bản sao tim nằm trên mặt XY ở cao độ 0 (không đụng tới tim trong bản vẽ)
        static Curve Flat(Curve c)
        {
            if (c is Polyline lw && lw.Normal.IsParallelTo(Vector3d.ZAxis))
            {
                var k = (Polyline)lw.Clone();
                k.Elevation = 0;
                return k;
            }
            if (!(c is Line) && !(c is Polyline3d))
            {
                bool flat0 = false;
                try
                {
                    flat0 = Math.Abs(c.StartPoint.Z) < 1e-9 && Math.Abs(c.EndPoint.Z) < 1e-9 &&
                            (!(c is Arc a) || a.Normal.IsParallelTo(Vector3d.ZAxis)) &&
                            (!(c is Polyline2d p2) || (p2.Normal.IsParallelTo(Vector3d.ZAxis) && Math.Abs(p2.Elevation) < 1e-9)) &&
                            (!(c is Spline sp) || sp.IsPlanar);
                }
                catch { }
                if (flat0) return (Curve)c.Clone();
                try { return c.GetOrthoProjectedCurve(new Plane(Point3d.Origin, Vector3d.ZAxis)); }
                catch { return (Curve)c.Clone(); }
            }
            var pts = new List<Point3d>();
            if (c is Line ln) { pts.Add(ln.StartPoint); pts.Add(ln.EndPoint); }
            else if (c is Polyline3d p3)
            {
                int n = (int)Math.Round(p3.EndParam);
                for (int i = 0; i <= n; i++) pts.Add(p3.GetPointAtParameter(i));
                if (p3.Closed && pts.Count > 1 && pts[0].DistanceTo(pts[pts.Count - 1]) < 1e-9) pts.RemoveAt(pts.Count - 1);
            }
            var q = new List<Point2d>();
            foreach (var p in pts)
            {
                var p2 = new Point2d(p.X, p.Y);
                if (q.Count == 0 || q[q.Count - 1].GetDistanceTo(p2) > 1e-9) q.Add(p2);
            }
            if (q.Count < 2) return null;
            var pl = new Polyline();
            for (int i = 0; i < q.Count; i++) pl.AddVertexAt(i, q[i], 0, 0, 0);
            pl.Normal = Vector3d.ZAxis;
            pl.Elevation = 0;
            if (c is Polyline3d p3c && p3c.Closed) pl.Closed = true;
            return pl;
        }

        static OdaSettings Copy(OdaSettings s) => (OdaSettings)SettingsStore.CloneXml(s);

        static List<Curve> Off(Curve c, double d)
        {
            try { return c.GetOffsetCurves(d).Cast<DBObject>().OfType<Curve>().ToList(); }
            catch { return new List<Curve>(); }
        }

        // dấu offset ra bên TRÁI chiều vẽ tim
        static double LeftSign(Curve c)
        {
            double len = c.GetDistanceAtParameter(c.EndParam);
            var m = c.GetPointAtDist(len / 2);
            var t = c.GetFirstDerivative(m);
            foreach (var o in Off(c, Math.Max(1e-3, len * 1e-4)))
            {
                var q = o.GetClosestPointTo(m, false);
                double cr = t.X * (q.Y - m.Y) - t.Y * (q.X - m.X);
                o.Dispose();
                if (Math.Abs(cr) > 1e-12) return cr > 0 ? 1 : -1;
            }
            return 1;
        }

        bool Build(Curve center, OdaSettings s, bool flip, ObjectId src, IEnumerable<ObjectId> srcs = null)
        {
            var rd = new Road { Center = (Curve)center.Clone(), Center0 = (Curve)center.Clone(), S = s, Flip = flip, Src = src };
            rd.Srcs.Add(src);
            if (srcs != null) rd.Srcs.UnionWith(srcs);
            MakeEdges(rd);
            if (rd.Edges.Count == 0) return false;
            roads.Add(rd);
            return true;
        }

        // offset tim rd.Center thành các nét mép / dải PC / chỉ giới
        static void MakeEdges(Road rd)
        {
            foreach (var x in rd.Edges) try { x.Geom.Dispose(); } catch { }
            rd.Edges.Clear();
            var s = rd.S; bool flip = rd.Flip; var center = rd.Center;
            double wl = flip ? s.WalkR : s.WalkL, wr = flip ? s.WalkL : s.WalkR;
            double m = Math.Max(0, s.Median) / 2, e = m + s.Road / 2;
            rd.HalfEdgeL = rd.HalfEdgeR = e;
            rd.HalfWalkL = e + wl;
            rd.HalfWalkR = e + wr;
            double ls = LeftSign(center);
            foreach (int side in new[] { 1, -1 })
            {
                double sg = side * ls;
                if (m > 0) foreach (var g in Off(center, m * sg)) rd.Edges.Add(new Edge { Geom = g, Kind = 3 });
                if (s.Road > 0) foreach (var g in Off(center, e * sg)) rd.Edges.Add(new Edge { Geom = g, Kind = 1 });
                double w = side > 0 ? wl : wr;
                if (w > 0) foreach (var g in Off(center, (e + w) * sg)) rd.Edges.Add(new Edge { Geom = g, Kind = 2, W = w });
            }
        }

        // Nút góc chữ L: đầu tim tuyến này TRÙNG đầu tim tuyến kia (2 tim gặp nhau ở 1 đầu mút) -> nét offset
        // phía trong chéo qua nhau (đoạn thừa), phía ngoài hụt nhau. Nối từng cặp nét cùng loại, cùng phía
        // (đi theo tuyến A -> góc -> tuyến B): cắt / kéo dài cả 2 tới giao điểm, rồi Corners bo / vát như góc thường
        int nJoint;
        void Joints()
        {
            nJoint = 0;
            foreach (var rd in roads.Where(r => r.Bent)) { MakeEdges(rd); rd.Bent = false; }
            for (int i = 0; i < roads.Count; i++)
                for (int j = i + 1; j < roads.Count; j++)
                {
                    Road A = roads[i], B = roads[j];
                    if (A.Center.Closed || B.Center.Closed) continue;
                    foreach (var pa in new[] { A.Center.StartPoint, A.Center.EndPoint })
                        foreach (var pb in new[] { B.Center.StartPoint, B.Center.EndPoint })
                        {
                            if (pa.DistanceTo(pb) > 0.05) continue;
                            var ua = Away(A.Center, pa); var ub = Away(B.Center, pb);
                            if (ua.X * ub.X + ua.Y * ub.Y < -0.97) continue;     // 2 tim nối thẳng: tuyến chạy tiếp
                            if (Math.Abs(ua.X * ub.Y - ua.Y * ub.X) < 0.05) continue; // quay ngược lại nhau
                            var J = pa;
                            var dA = -ua;                    // đi trên A tới góc
                            double ra = Math.Max(A.HalfWalkL, A.HalfWalkR) + 1, rb = Math.Max(B.HalfWalkL, B.HalfWalkR) + 1;
                            // đầu nét offset ở gần góc + phía (trái / phải theo chiều đi A -> góc -> B)
                            List<(Edge e, Point3d p, int side)> Ends(Road r, Vector3d dir, double rad)
                            {
                                var res = new List<(Edge, Point3d, int)>();
                                foreach (var e in r.Edges)
                                    foreach (var p in new[] { e.Geom.StartPoint, e.Geom.EndPoint })
                                    {
                                        if (p.DistanceTo(J) > rad) continue;
                                        double cr = dir.X * (p.Y - J.Y) - dir.Y * (p.X - J.X);
                                        if (Math.Abs(cr) < 1e-6) continue;
                                        res.Add((e, p, Math.Sign(cr)));
                                    }
                                return res;
                            }
                            var ea = Ends(A, dA, ra); var eb = Ends(B, ub, rb);
                            foreach (var x in ea)
                            {
                                var ys = eb.Where(y => y.e.Kind == x.e.Kind && y.side == x.side).ToList();
                                if (ys.Count != 1) continue;
                                var y = ys[0];
                                var gx = SetEnd(x.e.Geom, x.p, y.e.Geom, y.p, out var gy);
                                if (gx == null) continue;
                                x.e.Geom.Dispose(); x.e.Geom = gx;
                                y.e.Geom.Dispose(); y.e.Geom = gy;
                                A.Bent = B.Bent = true;
                                nJoint++;
                            }
                        }
                }
        }

        // nối 2 nét a, b (đầu pa, pb ở góc) tới giao điểm của 2 tiếp tuyến đầu mút: đoạn chéo qua nhau thì cắt bớt,
        // hụt thì kéo dài. Trả về nét a mới, b mới (out); null = không nối được
        static Curve SetEnd(Curve a, Point3d pa, Curve b, Point3d pb, out Curve nb)
        {
            nb = null;
            // giao thực của 2 nét gần góc (đoạn chéo nhau)
            Point3d? X = null;
            var col = new Point3dCollection();
            try { a.IntersectWith(b, Intersect.OnBothOperands, col, IntPtr.Zero, IntPtr.Zero); } catch { }
            foreach (Point3d q in col) if (X == null || q.DistanceTo(pa) < X.Value.DistanceTo(pa)) X = q;
            if (X == null)
            {
                // hụt nhau: giao 2 tiếp tuyến đầu mút, phải nằm phía ngoài cả 2 đầu
                var ua = -Away(a, pa); var ub = -Away(b, pb);
                double cr = ua.X * ub.Y - ua.Y * ub.X;
                if (Math.Abs(cr) < 1e-6) return null;
                var r = pb - pa;
                double t = (r.X * ub.Y - r.Y * ub.X) / cr, s = (r.X * ua.Y - r.Y * ua.X) / cr;
                if (t < -1e-6 || s < -1e-6) return null;
                X = pa + ua * t;
            }
            var na = Reach(a, pa, X.Value);
            nb = Reach(b, pb, X.Value);
            if (na == null || nb == null) { na?.Dispose(); nb?.Dispose(); nb = null; return null; }
            return na;
        }

        // đưa đầu p của nét c tới điểm X: X nằm trên nét -> cắt bỏ đoạn từ X tới p ; X ngoài nét -> kéo dài
        static Curve Reach(Curve c, Point3d p, Point3d X)
        {
            if (p.DistanceTo(X) < 1e-6) return (Curve)c.Clone();
            Point3d q;
            try { q = c.GetClosestPointTo(X, false); } catch { return null; }
            if (q.DistanceTo(X) < 1e-4 && q.DistanceTo(p) > 1e-6)
            {
                try
                {
                    double par = c.GetParameterAtPoint(q);
                    if (par <= c.StartParam + 1e-9 || par >= c.EndParam - 1e-9) return null;
                    var parts = c.GetSplitCurves(new DoubleCollection(new[] { par })).Cast<DBObject>().OfType<Curve>().ToList();
                    if (parts.Count != 2) { foreach (var z in parts) z.Dispose(); return null; }
                    bool st = c.StartPoint.DistanceTo(p) <= c.EndPoint.DistanceTo(p);
                    var keep = st ? parts[1] : parts[0];
                    (st ? parts[0] : parts[1]).Dispose();
                    return keep;
                }
                catch { return null; }
            }
            return ExtendTo(c, p, X);
        }

        // nét đường CÓ SẴN trên bản vẽ (không do lệnh này vẽ): cut 1 = mép / dải PC, 2 = chỉ giới
        sealed class Exist
        {
            public ObjectId Id;
            public Curve C;
            public int Cut;
            public bool Force;      // đã sửa hình (kéo dài tới nút giao) -> luôn vẽ lại thay nét gốc
        }

        readonly List<ObjectId> erasedExist = new List<ObjectId>();     // nét có sẵn đã thay bằng các đoạn cắt

        // Vẽ lại toàn bộ các tuyến của lệnh: cắt nút giao giữa các tuyến mới, với đường có sẵn trên bản vẽ,
        // không vẽ trùng lên nét có sẵn
        // thống kê tuyến vừa thêm (m dài): tổng nét mặt cắt, bị bỏ vì nằm trong lòng đường có sẵn, bị bỏ vì trùng nét có sẵn
        readonly double[] stLen = new double[3];

        void Redraw(Database db)
        {
            Array.Clear(stLen, 0, 3);
            try { Joints(); } catch { }
            if (nJoint > 0) AcApp.DocumentManager.MdiActiveDocument.Editor.WriteMessage($"\n  Góc chữ L (2 tim chung đầu mút): nối {nJoint} cặp nét, bỏ đoạn chéo thừa.");
            using (var tr = db.TransactionManager.StartTransaction())
            {
                foreach (var id in drawn)
                    if (!id.IsErased) tr.GetObject(id, OpenMode.ForWrite).Erase();
                drawn.Clear();
                foreach (var id in erasedExist)
                    try { tr.GetObject(id, OpenMode.ForWrite, true).Erase(false); } catch { }
                erasedExist.Clear();
                var space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
                var exist = roads.Count > 0 && roads.Any(r => r.S.Trim) ? Existing(tr, space) : new List<Exist>();
                // nét cũ của CHÍNH tuyến đang vẽ (đã chạy ODA trên tim này lần trước): nằm trọn trên nét mới cùng loại
                // -> xóa nét cũ, vẽ lại bằng nét mới (để cắt + bo / vát lại được). Không thì nét mới bị bỏ vì trùng, góc không bo
                int nOld = 0;
                foreach (var x in exist.ToList())
                {
                    bool mineOld = roads.Any(rd => rd.Edges.Any(e => e.Cut == x.Cut && On(x.C, e.Geom)));
                    if (!mineOld) continue;
                    try { tr.GetObject(x.Id, OpenMode.ForWrite).Erase(); } catch { continue; }
                    erasedExist.Add(x.Id);
                    exist.Remove(x);
                    nOld++;
                }
                if (nOld > 0) AcApp.DocumentManager.MdiActiveDocument.Editor.WriteMessage($"\n  Thay {nOld} nét cũ trùng tuyến đang vẽ (vẽ từ lần trước) bằng nét mới.");
                int nCorner = OldCorners(tr, exist);
                if (nCorner > 0) AcApp.DocumentManager.MdiActiveDocument.Editor.WriteMessage($"\n  Xóa {nCorner} góc bo / vát cũ ở nút giao, bo / vát lại theo bảng.");

                var outs = new List<Piece>();
                void Put(Curve piece, ObjectId lay, Entity from, int kind, Road prd, double w)
                {
                    piece.SetDatabaseDefaults(db);
                    if (from != null) piece.SetPropertiesFrom(from);
                    else
                    {
                        piece.LayerId = lay;
                        piece.ColorIndex = 256;
                        piece.Linetype = "ByLayer";
                    }
                    outs.Add(new Piece { C = piece, Kind = kind, Rd = prd, W = w });
                }

                var allNew = new List<(Edge e, Road rd)>();
                foreach (var rd in roads)
                {
                    var layE = Layer(tr, db, rd.S.LayEdge, 1);
                    var layM = string.IsNullOrWhiteSpace(rd.S.LayMed) ? layE : Layer(tr, db, rd.S.LayMed, 1);
                    var layW = Layer(tr, db, rd.S.LayWalk, 7);
                    foreach (var e in rd.Edges)
                    {
                        allNew.Add((e, rd));
                        var lay = e.Kind == 1 ? layE : e.Kind == 3 ? layM : layW;
                        var pieces = rd.S.Trim ? Cut(rd, e) : new List<Curve> { (Curve)e.Geom.Clone() };
                        double l0 = pieces.Sum(Len);
                        if (rd.S.Trim) pieces = CutByExist(pieces, e.Cut, exist);
                        if (rd == roads[roads.Count - 1]) stLen[0] += l0;
                        if (rd == roads[roads.Count - 1]) stLen[1] += l0 - pieces.Sum(Len);
                        foreach (var pc in pieces)
                        {
                            // đã có nét trùng khít trên bản vẽ -> không vẽ đè
                            if (exist.Any(x => Same(x.C, pc)))
                            {
                                if (rd == roads[roads.Count - 1]) stLen[2] += Len(pc);
                                pc.Dispose();
                                continue;
                            }
                            Put(pc, lay, null, e.Kind, rd, e.W);
                        }
                    }
                }

                // mở nút giao trên đường có sẵn: bỏ đoạn nét có sẵn nằm trong lòng tuyến mới
                foreach (var x in exist)
                {
                    if (allNew.Any(n => Same(n.e.Geom, x.C))) continue;     // chính là nét của tuyến này (đã vẽ từ trước)
                    var cuts = allNew.Where(n => n.rd.S.Trim && n.e.Kind != 3 && n.e.Cut == x.Cut).Select(n => n.e.Geom).ToList();
                    var pieces = Split(x.C, cuts);
                    var keep = pieces.Where(pc => !roads.Any(rd => rd.S.Trim && Inside(rd, Mid(pc), x.Cut))).ToList();
                    if (keep.Count == pieces.Count && !x.Force) { foreach (var pc in pieces) pc.Dispose(); continue; }
                    var ent = (Entity)tr.GetObject(x.Id, OpenMode.ForWrite);
                    foreach (var pc in keep) Put(pc, ObjectId.Null, ent, x.Cut, null, 0);
                    foreach (var pc in pieces.Except(keep)) pc.Dispose();
                    ent.Erase();
                    erasedExist.Add(x.Id);
                }

                // bo mép đường / vát chỉ giới ở góc nút giao
                if (roads.Any(r => r.S.Trim && r.S.Goc))
                    try { Corners(outs, exist); } catch (System.Exception ex) { AcApp.DocumentManager.MdiActiveDocument.Editor.WriteMessage("\n  ! Bo / vát nút giao lỗi: " + ex.Message); }
                // sau khi bo / vát: nét (kể cả cung bo, đoạn vát) trùng khít nét đã có trên bản vẽ -> không vẽ đè
                var live = exist.Where(x => !erasedExist.Contains(x.Id)).ToList();
                int nDup = 0;
                foreach (var p in outs.ToList())
                {
                    if (p.Rd == null || !Covered(p.C, live)) continue;
                    outs.Remove(p);
                    p.C.Dispose();
                    nDup++;
                }
                if (nDup > 0) AcApp.DocumentManager.MdiActiveDocument.Editor.WriteMessage($"\n  Bỏ {nDup} nét trùng khít nét đã có (cung bo / đoạn vát / mép đã vẽ trước).");
                foreach (var p in outs)
                {
                    space.AppendEntity(p.C);
                    tr.AddNewlyCreatedDBObject(p.C, true);
                    drawn.Add(p.C.ObjectId);
                }
                tr.Commit();
            }
            foreach (var f in tmpFlat) try { f.Dispose(); } catch { }
            tmpFlat.Clear();
        }

        // ===================== NÚT GIAO: BO MÉP ĐƯỜNG, VÁT CHỈ GIỚI =====================

        // dòng bảng ở góc giữa 2 tuyến: theo BỀ RỘNG ĐƯỜNG (lòng đường + dải PC + 2 vỉa hè) của đường RỘNG hơn
        static GocRow TabRow(OdaSettings s, Road a, Road b, double wExist = 0)
        {
            var tab = s.Tab();
            double w = Math.Max(Math.Max(a?.S.Total ?? 0, b?.S.Total ?? 0), wExist);
            if (w <= 0) w = s.Total;
            // B trong bảng = mức tối thiểu: lấy ĐÚNG số của dòng có B lớn nhất <= bề rộng (không nội suy -> không ra số lẻ).
            // Bề rộng đo được lệch nhỏ (29.98m) vẫn tính là dòng 29m
            return tab.Where(t => w >= t.B - 0.25).LastOrDefault() ?? tab[0];
        }

        // Góc nút giao = 2 nét cùng loại (mép / chỉ giới) của 2 tuyến khác nhau chung 1 đầu mút (và chỉ 2 nét tại đó)
        // Bề rộng đường CÓ SẴN (nét a không thuộc tuyến mới) tại góc q: đo vuông góc từ a sang chỉ giới song song
        // phía lòng đường có sẵn (ngược hướng tuyến mới b đi ra). a là mép -> cộng thêm vỉa hè phía ngoài.
        // Không đo được -> 0 (dùng bề rộng tuyến mới)
        double ExistWidth(Piece a, Piece b, Point3d q, List<Piece> outs, List<Exist> exist)
        {
            try
            {
                var geo = outs.Where(p => p.Rd == null && p != a).Select(p => (c: p.C, k: p.Kind))
                    .Concat(exist.Where(x => !erasedExist.Contains(x.Id)).Select(x => (c: x.C, k: x.Cut))).ToList();
                double la = Len(a.C);
                if (la < 1e-6) return 0;
                var awq = Away(a.C, q);
                var awb = Away(b.C, q);
                bool st = a.C.StartPoint.DistanceTo(q) <= a.C.EndPoint.DistanceTo(q);
                // đo ở nhiều điểm dọc nét a (ở ngã tư, chỉ giới đối diện gần góc đã bị cắt mở cho nút giao -> đo xa hơn),
                // lấy bề rộng NHỎ NHẤT đo được (chỗ thiếu nét đối diện chỉ cho ra số lớn hơn hoặc 0)
                double res = 0;
                bool lane = false;
                for (int pass = 0; pass < 2 && res <= 0; pass++)
                {
                    lane = pass == 1;
                    if (lane && a.Kind != 1) break;
                    foreach (double dd in new[] { 3.0, 8, 15, 25, 40, 60 })
                    {
                        if (dd > la - 0.2 && dd != 3.0) break;
                        double at = Math.Min(dd, la / 2);
                        double w;
                        try { w = WidthAt(st ? at : la - at); } catch { continue; }
                        if (w > 0.5 && (res <= 0 || w < res)) res = w;
                    }
                }
                return res;

                double WidthAt(double dist)
                {
                var p0 = a.C.GetPointAtDist(dist);
                var ta = a.C.GetFirstDerivative(a.C.GetParameterAtPoint(p0)).GetNormal();
                var nrm = new Vector3d(-ta.Y, ta.X, 0).GetNormal();
                if (nrm.DotProduct(awb) > 0) nrm = -nrm;      // về phía lòng đường có sẵn
                double Hit(Vector3d dir, int kind)
                {
                    double best = 0;
                    using (var ray = new Line(p0, p0 + dir * 80))
                        foreach (var (c, k) in geo)
                        {
                            if (k != kind) continue;
                            var col = new Point3dCollection();
                            try { ray.IntersectWith(c, Intersect.OnBothOperands, col, IntPtr.Zero, IntPtr.Zero); } catch { continue; }
                            foreach (Point3d h in col)
                            {
                                double d = new Vector2d(h.X - p0.X, h.Y - p0.Y).Length;
                                if (d < 0.3 || best > 0 && d >= best) continue;
                                Vector3d tg;
                                try { tg = c.GetFirstDerivative(c.GetParameterAtPoint(c.GetClosestPointTo(h, false))).GetNormal(); } catch { continue; }
                                if (Math.Abs(tg.X * ta.X + tg.Y * ta.Y) < 0.966) continue;   // không song song (lệch > 15°)
                                best = d;
                            }
                        }
                    return best;
                }
                if (lane) return Hit(nrm, 1);       // đường có sẵn không có chỉ giới -> lòng đường
                double dIn = Hit(nrm, 2);
                if (a.Kind == 2) return dIn;
                double dOut = Hit(-nrm, 2);
                if (dIn > 0 && dOut > 0 && dOut < dIn) return dIn + dOut;
                return 0;
                }
            }
            catch { return 0; }
        }

        // Góc bo / vát CŨ ở nút giao với tuyến đang vẽ (vẽ từ lần chạy trước): cung tiếp xúc / đoạn vát đều 2 cạnh,
        // 1 đầu nằm trên nét mới, đầu kia nối nét có sẵn (hoặc nằm trên nét mới khác). Xóa góc cũ, kéo cạnh nét có sẵn
        // về đỉnh góc giao -> Corners bo / vát lại theo bảng (không thì cung cũ + cung mới chồng nhau)
        int OldCorners(Transaction tr, List<Exist> exist)
        {
            const double tol = 1e-3;
            var newEdges = roads.SelectMany(rd => rd.Edges.Where(e => e.Kind != 3)).ToList();
            double Dist(Curve c, Point3d p) { try { return c.GetClosestPointTo(p, false).DistanceTo(p); } catch { return double.MaxValue; } }
            Vector3d Tan(Curve c, Point3d p)
            {
                try { var v = c.GetFirstDerivative(c.GetParameterAtPoint(c.GetClosestPointTo(p, false))); return new Vector3d(v.X, v.Y, 0).GetNormal(); }
                catch { return new Vector3d(); }
            }
            bool Par(Vector3d a, Vector3d b) => a.Length > 0.5 && b.Length > 0.5 && Math.Abs(a.X * b.Y - a.Y * b.X) < 0.03;
            int n = 0;
            foreach (var x in exist.ToList())
            {
                if (!exist.Contains(x)) continue;
                var c = x.C;
                bool isArc = c is Arc || c is Polyline pa && pa.NumberOfVertices == 2 && Math.Abs(pa.GetBulgeAt(0)) > 1e-9;
                bool isLine = c is Line || c is Polyline pb && pb.NumberOfVertices == 2 && Math.Abs(pb.GetBulgeAt(0)) < 1e-9;
                if (!isArc && !isLine) continue;
                double L = Len(c);
                if (L < tol || L > 60) continue;
                foreach (var (P, Q) in new[] { (c.StartPoint, c.EndPoint), (c.EndPoint, c.StartPoint) })
                {
                    var e = newEdges.FirstOrDefault(o => o.Cut == x.Cut && Dist(o.Geom, P) < tol);
                    if (e == null) continue;
                    if (On(c, e.Geom)) break;
                    var e2 = newEdges.FirstOrDefault(o => o != e && o.Cut == x.Cut && Dist(o.Geom, Q) < tol);
                    Exist y = e2 != null ? null : exist.FirstOrDefault(o => o != x && o.Cut == x.Cut &&
                                    (o.C.StartPoint.DistanceTo(Q) < tol || o.C.EndPoint.DistanceTo(Q) < tol));
                    if (e2 == null && y == null) continue;
                    var tp = Tan(e.Geom, P);
                    var tq = Tan(e2 != null ? e2.Geom : y.C, Q);
                    // V = giao 2 đường thẳng (P, tp) và (Q, tq) = đỉnh góc giao
                    double cr = tp.X * tq.Y - tp.Y * tq.X;
                    if (Math.Abs(cr) < 1e-6) continue;
                    var r = Q - P;
                    double s = (r.X * tq.Y - r.Y * tq.X) / cr;
                    var V = P + tp * s;
                    double vp = V.DistanceTo(P), vq = V.DistanceTo(Q);
                    if (vp > 30 || vq > 30 || vp < tol) continue;
                    if (isArc) { if (!Par(Tan(c, P), tp) || !Par(Tan(c, Q), tq)) continue; }
                    else if (Math.Abs(vp - vq) > 0.05 * Math.Max(vp, vq) + tol) continue;
                    try { tr.GetObject(x.Id, OpenMode.ForWrite).Erase(); } catch { break; }
                    erasedExist.Add(x.Id);
                    exist.Remove(x);
                    n++;
                    if (y != null)
                    {
                        var k = ExtendTo(y.C, Q, new Point3d(V.X, V.Y, 0));
                        if (k != null) { tmpFlat.Add(k); y.C = k; y.Force = true; }
                    }
                    break;
                }
            }
            return n;
        }

        // bản sao nét c, đầu mút tại Q kéo thẳng tới V
        static Curve ExtendTo(Curve c, Point3d Q, Point3d V)
        {
            try
            {
                bool st = c.StartPoint.DistanceTo(Q) <= c.EndPoint.DistanceTo(Q);
                if (c is Line ln)
                {
                    var k = (Line)ln.Clone();
                    if (st) k.StartPoint = V; else k.EndPoint = V;
                    return k;
                }
                if (c is Polyline pl && !pl.Closed)
                {
                    var k = (Polyline)pl.Clone();
                    k.Elevation = 0;
                    int m = k.NumberOfVertices;
                    var v2 = new Point2d(V.X, V.Y);
                    if (st)
                    {
                        if (Math.Abs(k.GetBulgeAt(0)) < 1e-9) k.SetPointAt(0, v2); else k.AddVertexAt(0, v2, 0, 0, 0);
                    }
                    else
                    {
                        if (Math.Abs(k.GetBulgeAt(m - 2)) < 1e-9) k.SetPointAt(m - 1, v2); else { k.SetBulgeAt(m - 1, 0); k.AddVertexAt(m, v2, 0, 0, 0); }
                    }
                    return k;
                }
            }
            catch { }
            return null;
        }

        // nét c nằm trọn trên nét o (9 điểm mẫu cách o < 1mm)
        static bool On(Curve c, Curve o)
        {
            double L = Len(c);
            if (L <= 1e-6) return true;
            for (int i = 0; i <= 8; i++)
            {
                try
                {
                    var p = c.GetPointAtDist(L * i / 8.0);
                    if (o.GetClosestPointTo(p, false).DistanceTo(p) > 1e-3) return false;
                }
                catch { return false; }
            }
            return true;
        }

        void Corners(List<Piece> outs, List<Exist> exist)
        {
            var edt = AcApp.DocumentManager.MdiActiveDocument.Editor;
            // nét CHỒNG nhau (bản vẽ có sẵn 2 nét trùng / nét mới đè nét cũ) -> bỏ bớt, không thì góc có 3 nét, không nhận ra góc
            int nChong = 0;
            foreach (var p in outs.Where(x => x.Kind == 1 || x.Kind == 2).ToList())
            {
                if (!outs.Contains(p)) continue;
                var q = outs.FirstOrDefault(o => o != p && o.Kind == p.Kind && On(p.C, o.C));
                if (q == null) continue;
                outs.Remove(p);
                p.C.Dispose();
                nChong++;
            }
            if (nChong > 0) edt.WriteMessage($"\n  Bỏ {nChong} nét chồng lên nét khác tại nút giao.");
            const double tol = 1e-4;
            int nMany = 0, nFail = 0, nGop = 0;
            var ends = new List<(Piece p, Point3d q)>();
            foreach (var p in outs)
            {
                if (p.Kind == 3 || p.C.Closed) continue;
                ends.Add((p, p.C.StartPoint));
                ends.Add((p, p.C.EndPoint));
            }
            var corners = new List<(Piece a, Piece b, Point3d q)>();
            var done = new bool[ends.Count];
            for (int i = 0; i < ends.Count; i++)
            {
                if (done[i]) continue;
                var grp = new List<int> { i };
                for (int k = i + 1; k < ends.Count; k++)
                    if (!done[k] && ends[k].q.DistanceTo(ends[i].q) < tol) grp.Add(k);
                foreach (var k in grp) done[k] = true;
                // chỉ xét nét cùng loại (mép đường / chỉ giới) tại điểm này
                foreach (int kind in new[] { 1, 2 })
                {
                    var g = grp.Where(k => ends[k].p.Kind == kind).ToList();
                    if (g.Count > 2 && g.Select(k => ends[k].p.Rd).Distinct().Count() > 1) nMany++;
                    if (g.Count != 2) continue;
                    Piece a = ends[g[0]].p, b = ends[g[1]].p;
                    if (a == b || a.Rd != null && a.Rd == b.Rd || a.Rd == null && b.Rd == null) continue;
                    corners.Add((a, b, ends[i].q));
                }
            }
            int nBo = 0, nVat = 0;
            var used = new SortedSet<string>();
            bool EndAt(Piece p, Point3d q) => outs.Contains(p) && (p.C.StartPoint.DistanceTo(q) < 1e-3 || p.C.EndPoint.DistanceTo(q) < 1e-3);
            // hướng đi RA khỏi đầu mút q của nét (2D)
            Vector3d Out(Piece p, Point3d q) { var v = Away(p.C, q); return new Vector3d(v.X, v.Y, 0).GetNormal(); }
            foreach (var (a0, b0, q0) in corners)
            {
                Piece a = a0, b = b0;
                Point3d q = q0;
                if (!EndAt(a, q) || !EndAt(b, q)) continue;           // nét đã bị gộp / sửa ở góc trước
                // 2 nét gần thẳng hàng (chỗ nối, không phải góc) -> bỏ qua
                if (Out(a, q).DotProduct(Out(b, q)) < -0.97) continue;
                // cài đặt: theo tuyến vẽ sau cùng trong 2 tuyến
                Road ra = a.Rd, rb = b.Rd;
                var s = ra == null ? rb.S : rb == null ? ra.S : roads.IndexOf(ra) > roads.IndexOf(rb) ? ra.S : rb.S;
                if (!s.Trim || !s.Goc) continue;
                // 1 bên là đường có sẵn trên bản vẽ -> đo bề rộng đường đó; bảng tra theo đường RỘNG hơn
                double wEx = ra == null ? ExistWidth(a, b, q, outs, exist) : rb == null ? ExistWidth(b, a, q, outs, exist) : 0;
                var row = TabRow(s, ra, rb, wEx);
                double R = row.R;
                used.Add($"đường {row.B:0.##}m: bo R{row.R:0.#}" + (s.VatKieu == 0 ? $", vát {row.V:0.#}" : ""));
                if (a.Kind == 2 && s.VatKieu == 3) continue;
                var ws = new[] { a.W, b.W }.Where(x => x > 0).ToList();
                double w = ws.Count > 0 ? ws.Min() : 0;
                bool Do(Piece pa, Piece pb, Point3d pq)
                {
                    if (pa.Kind == 1) return R > 0 && Fillet(outs, pa, pb, pq, R);
                    // vát theo bảng: đúng khoảng V đo dọc mỗi chỉ giới từ đỉnh góc
                    return s.VatKieu == 0 ? ChamferLen(outs, pa, pb, pq, row.V)
                         : s.VatKieu == 1 ? ChamferTan(outs, pa, pb, pq, Math.Max(0, R) + w)
                         : Fillet(outs, pa, pb, pq, Math.Max(0, R) + w);
                }
                bool ok = Do(a, b, q);
                // không đủ dài: 1 cạnh là ĐOẠN NGẮN nối tiếp gần thẳng hàng với nét khác -> xóa đoạn ngắn,
                // kéo nét dài phía sau tới góc giao với cạnh kia rồi bo / vát lại
                for (int side = 0; !ok && side < 2; side++)
                {
                    Piece x = side == 0 ? a : b, o = side == 0 ? b : a;
                    if (!EndAt(x, q) || !EndAt(o, q)) break;
                    var far = x.C.StartPoint.DistanceTo(q) < 1e-3 ? x.C.EndPoint : x.C.StartPoint;
                    var nx = outs.Where(p => p != x && p != o && p.Kind == x.Kind && EndAt(p, far)).ToList();
                    if (nx.Count == 0)
                    {
                        // nét dài phía sau là nét CÓ SẴN chưa bị cắt -> đưa vào danh sách vẽ lại (xóa nét gốc)
                        var ex = exist.Where(z => z.Cut == x.Kind && !erasedExist.Contains(z.Id) &&
                                                  (z.C.StartPoint.DistanceTo(far) < 1e-3 || z.C.EndPoint.DistanceTo(far) < 1e-3)).ToList();
                        if (ex.Count == 1)
                        {
                            try
                            {
                                var ent = (Entity)ex[0].Id.GetObject(OpenMode.ForWrite);
                                var cl = (Curve)ex[0].C.Clone();
                                cl.SetPropertiesFrom(ent);
                                ent.Erase();
                                erasedExist.Add(ex[0].Id);
                                var np = new Piece { C = cl, Kind = x.Kind, Rd = null };
                                outs.Add(np);
                                nx.Add(np);
                            }
                            catch { }
                        }
                    }
                    if (nx.Count != 1) continue;
                    var y = nx[0];
                    var dy = -Out(y, far);                       // hướng nét dài đi tới chỗ đoạn ngắn
                    var dx = -Out(x, far);
                    if (dy.DotProduct(dx) < 0.97) continue;      // không thẳng hàng (lệch > ~14°)
                    var dob = Out(o, q);
                    double cr = dy.X * dob.Y - dy.Y * dob.X;
                    if (Math.Abs(cr) < 1e-6) continue;
                    var r = q - far;
                    double t = (r.X * dob.Y - r.Y * dob.X) / cr;
                    if (t <= 0) continue;
                    var v = far + dy * t;                        // góc giao mới: nét dài kéo dài gặp cạnh kia
                    var ky = ExtendTo(y.C, far, v);
                    var ko = ExtendTo(o.C, q, v);
                    if (ky == null || ko == null) { ky?.Dispose(); ko?.Dispose(); continue; }
                    y.C.Dispose(); y.C = ky;
                    o.C.Dispose(); o.C = ko;
                    outs.Remove(x); x.C.Dispose();
                    q = v;
                    ok = side == 0 ? Do(y, o, q) : Do(o, y, q);
                    if (ok) nGop++;
                }
                if (ok) { if (a.Kind == 1) nBo++; else nVat++; }
                else if (a.Kind == 2 || R > 0) nFail++;
            }
            if (nGop > 0) edt.WriteMessage($"\n  Xóa {nGop} đoạn ngắn không đủ bo / vát, kéo nét dài phía sau tới góc để bo / vát.");
            if (nMany > 0) edt.WriteMessage($"\n  ! {nMany} điểm giao có hơn 2 nét cùng loại gặp nhau (nét trùng / đường khác đi qua) -> không bo / vát được.");
            if (nFail > 0) edt.WriteMessage($"\n  ! {nFail} góc bo / vát không được (cạnh quá ngắn so với R / khoảng vát, hoặc góc quá nhọn / quá tù).");
            if (nBo + nVat > 0)
                AcApp.DocumentManager.MdiActiveDocument.Editor.WriteMessage($"\n  Nút giao: bo {nBo} góc mép đường, xử lý {nVat} góc chỉ giới ({string.Join("; ", used)}).");
        }

        // hướng nét đi RA khỏi điểm góc q
        static Vector3d Away(Curve c, Point3d q)
        {
            bool st = c.StartPoint.DistanceTo(q) <= c.EndPoint.DistanceTo(q);
            var d = c.GetFirstDerivative(st ? c.StartParam : c.EndParam).GetNormal();
            return st ? d : -d;
        }

        // offset nét c 1 khoảng d về phía điểm e
        static Curve OffToward(Curve c, double d, Point3d e)
        {
            Curve best = null; double bd = double.MaxValue;
            foreach (int sg in new[] { 1, -1 })
                foreach (var o in Off(c, d * sg))
                {
                    double x;
                    try { x = o.GetClosestPointTo(e, false).DistanceTo(e); } catch { o.Dispose(); continue; }
                    if (x < bd) { best?.Dispose(); best = o; bd = x; } else o.Dispose();
                }
            return best;
        }

        // tâm cung bo bán kính R tiếp xúc 2 nét tại góc q; t1, t2 = tiếp điểm
        static bool FilletGeom(Curve c1, Curve c2, Point3d q, double R, out Point3d cen, out Point3d t1, out Point3d t2)
        {
            cen = t1 = t2 = q;
            var u1 = Away(c1, q); var u2 = Away(c2, q);
            double th = u1.GetAngleTo(u2);
            if (th < 5 * Math.PI / 180 || th > 175 * Math.PI / 180) return false;
            var bis = (u1 + u2).GetNormal();
            var est = q + bis * (R / Math.Sin(th / 2));
            cen = est;
            // chính xác (cả với nét cong): giao 2 nét offset R về phía trong góc
            using (var o1 = OffToward(c1, R, est))
            using (var o2 = OffToward(c2, R, est))
                if (o1 != null && o2 != null)
                {
                    var col = new Point3dCollection();
                    try { o1.IntersectWith(o2, Intersect.ExtendBoth, col, IntPtr.Zero, IntPtr.Zero); } catch { }
                    double bd = R * 0.5;
                    foreach (Point3d x in col) if (x.DistanceTo(est) < bd) { bd = x.DistanceTo(est); cen = x; }
                }
            t1 = c1.GetClosestPointTo(cen, false);
            t2 = c2.GetClosestPointTo(cen, false);
            return Math.Abs(t1.DistanceTo(cen) - R) < 1e-3 * R + 1e-6 && Math.Abs(t2.DistanceTo(cen) - R) < 1e-3 * R + 1e-6;
        }

        // cắt bỏ đoạn của nét từ góc q tới điểm t (t nằm trên nét)
        static bool TrimTo(Piece p, Point3d q, Point3d t)
        {
            var c = p.C;
            bool st = c.StartPoint.DistanceTo(q) <= c.EndPoint.DistanceTo(q);
            double par;
            try { par = c.GetParameterAtPoint(c.GetClosestPointTo(t, false)); } catch { return false; }
            if (par <= c.StartParam + 1e-9 || par >= c.EndParam - 1e-9) return false;
            List<Curve> parts;
            try { parts = c.GetSplitCurves(new DoubleCollection(new[] { par })).Cast<DBObject>().OfType<Curve>().ToList(); }
            catch { return false; }
            if (parts.Count != 2) { foreach (var x in parts) x.Dispose(); return false; }
            var keep = st ? parts[1] : parts[0];
            (st ? parts[0] : parts[1]).Dispose();
            Props(c, keep);
            c.Dispose();
            p.C = keep;
            return true;
        }

        static void Props(Entity from, Entity to)
        {
            try { to.SetPropertiesFrom(from); }
            catch
            {
                try { to.LayerId = from.LayerId; to.Color = from.Color; to.Linetype = from.Linetype; to.LineWeight = from.LineWeight; to.LinetypeScale = from.LinetypeScale; } catch { }
            }
        }

        static double LenFrom(Curve c, Point3d q, Point3d t)
        {
            try
            {
                double d = c.GetDistAtPoint(c.GetClosestPointTo(t, false));
                return c.StartPoint.DistanceTo(q) <= c.EndPoint.DistanceTo(q) ? d : Len(c) - d;
            }
            catch { return double.MaxValue; }
        }

        // 2 điểm cắt phải nằm gọn trong 2 nét (nét đủ dài)
        static bool Fits(Piece a, Piece b, Point3d q, Point3d t1, Point3d t2) =>
            LenFrom(a.C, q, t1) < Len(a.C) - 1e-6 && LenFrom(b.C, q, t2) < Len(b.C) - 1e-6 && t1.DistanceTo(q) > 1e-6 && t2.DistanceTo(q) > 1e-6;

        static bool Fillet(List<Piece> outs, Piece a, Piece b, Point3d q, double R)
        {
            if (!FilletGeom(a.C, b.C, q, R, out var cen, out var t1, out var t2) || !Fits(a, b, q, t1, t2)) return false;
            double a1 = Math.Atan2(t1.Y - cen.Y, t1.X - cen.X), a2 = Math.Atan2(t2.Y - cen.Y, t2.X - cen.X);
            double sw = a2 - a1;
            while (sw < 0) sw += 2 * Math.PI;
            if (sw > Math.PI) { var x = a1; a1 = a2; a2 = x; }
            if (!TrimTo(a, q, t1) || !TrimTo(b, q, t2)) return false;
            var arc = new Arc(new Point3d(cen.X, cen.Y, q.Z), Vector3d.ZAxis, R, a1, a2);
            Props(a.C, arc);
            outs.Add(new Piece { C = arc, Kind = a.Kind, Rd = a.Rd ?? b.Rd, W = a.W });
            return true;
        }

        static bool AddChamfer(List<Piece> outs, Piece a, Piece b, Point3d q, Point3d t1, Point3d t2)
        {
            if (!Fits(a, b, q, t1, t2)) return false;
            if (!TrimTo(a, q, t1) || !TrimTo(b, q, t2)) return false;
            var ln = new Line(t1, t2);
            Props(a.C, ln);
            outs.Add(new Piece { C = ln, Kind = a.Kind, Rd = a.Rd ?? b.Rd, W = a.W });
            return true;
        }

        // vát tự động: cạnh vát vuông góc phân giác, tiếp xúc cung bán kính Rw (= R bo mép + vỉa hè)
        // -> vỉa hè ở góc không hẹp hơn bề rộng vỉa hè
        static bool ChamferTan(List<Piece> outs, Piece a, Piece b, Point3d q, double Rw)
        {
            if (!FilletGeom(a.C, b.C, q, Rw, out var cen, out _, out _)) return false;
            var dir = (q - cen).GetNormal();
            var m = cen + dir * Rw;
            var perp = dir.GetPerpendicularVector();
            double L = Math.Max(1000, 20 * Rw);
            Point3d? Hit(Curve c)
            {
                using (var ln = new Line(m - perp * L, m + perp * L))
                {
                    var col = new Point3dCollection();
                    try { ln.IntersectWith(c, Intersect.OnBothOperands, col, IntPtr.Zero, IntPtr.Zero); } catch { return null; }
                    Point3d? best = null;
                    foreach (Point3d x in col) if (best == null || x.DistanceTo(q) < best.Value.DistanceTo(q)) best = x;
                    return best;
                }
            }
            var h1 = Hit(a.C); var h2 = Hit(b.C);
            if (h1 == null || h2 == null) return false;
            return AddChamfer(outs, a, b, q, h1.Value, h2.Value);
        }

        // vát cố định: cắt mỗi chỉ giới 1 đoạn D tính từ góc
        static bool ChamferLen(List<Piece> outs, Piece a, Piece b, Point3d q, double D)
        {
            if (D <= 0) return false;
            double th = Away(a.C, q).GetAngleTo(Away(b.C, q));
            if (th < 5 * Math.PI / 180 || th > 175 * Math.PI / 180) return false;   // 2 nét gần thẳng hàng: không phải góc
            Point3d? At(Curve c)
            {
                double L = Len(c);
                if (D >= L - 1e-6) return null;
                bool st = c.StartPoint.DistanceTo(q) <= c.EndPoint.DistanceTo(q);
                try { return c.GetPointAtDist(st ? D : L - D); } catch { return null; }
            }
            var t1 = At(a.C); var t2 = At(b.C);
            if (t1 == null || t2 == null) return false;
            return AddChamfer(outs, a, b, q, t1.Value, t2.Value);
        }

        // Nét có sẵn trên các layer mép đường / dải PC / chỉ giới, nằm gần các tuyến mới
        List<Exist> Existing(Transaction tr, BlockTableRecord space)
        {
            var edge = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var walk = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            Extents3d? box = null;
            double grow = 0;
            foreach (var rd in roads)
            {
                if (!string.IsNullOrWhiteSpace(rd.S.LayEdge)) edge.Add(rd.S.LayEdge);
                if (!string.IsNullOrWhiteSpace(rd.S.LayMed)) edge.Add(rd.S.LayMed);
                if (!string.IsNullOrWhiteSpace(rd.S.LayWalk)) walk.Add(rd.S.LayWalk);
                grow = Math.Max(grow, Math.Max(rd.HalfWalkL, rd.HalfWalkR) * 2 + 1);
                try
                {
                    var ex = rd.Center.GeometricExtents;
                    if (box == null) box = ex; else { var b = box.Value; b.AddExtents(ex); box = b; }
                }
                catch { }
            }
            var res = new List<Exist>();
            if (box == null) return res;
            var bx = box.Value;
            var mine = new HashSet<ObjectId>(drawn.Concat(roads.SelectMany(r => r.Srcs)));
            foreach (ObjectId id in space)
            {
                if (id.IsErased || mine.Contains(id) || !(tr.GetObject(id, OpenMode.ForRead) is Curve c) || c is Ray || c is Xline) continue;
                int cut = walk.Contains(c.Layer) ? 2 : edge.Contains(c.Layer) ? 1 : 0;
                if (cut == 0) continue;
                Extents3d ex;
                try { ex = c.GeometricExtents; } catch { continue; }
                if (ex.MaxPoint.X < bx.MinPoint.X - grow || ex.MinPoint.X > bx.MaxPoint.X + grow ||
                    ex.MaxPoint.Y < bx.MinPoint.Y - grow || ex.MinPoint.Y > bx.MaxPoint.Y + grow) continue;
                // nét có sẵn có cao độ khác 0 (vẽ từ tim lệch cao độ) -> xét trên bản sao ở cao độ 0,
                // không thì giao 3D không cắt được với nét mới (cao độ 0) -> trùng nét, vỉa hè / chỉ giới chạy xuyên nút
                var f = Flat0(c);
                if (f != c) tmpFlat.Add(f);
                res.Add(new Exist { Id = id, C = f, Cut = cut });
            }
            return res;
        }

        readonly List<Curve> tmpFlat = new List<Curve>();

        // nét nằm phẳng ở cao độ 0 thì dùng luôn; không thì bản sao chiếu xuống Z = 0 (giữ loại nét: LINE vẫn là LINE)
        static Curve Flat0(Curve c)
        {
            try
            {
                if (c is Line ln)
                {
                    if (Math.Abs(ln.StartPoint.Z) < 1e-9 && Math.Abs(ln.EndPoint.Z) < 1e-9) return c;
                    var k = new Line(new Point3d(ln.StartPoint.X, ln.StartPoint.Y, 0), new Point3d(ln.EndPoint.X, ln.EndPoint.Y, 0));
                    k.SetPropertiesFrom(ln);
                    return k;
                }
                if (c is Polyline pl && pl.Normal.IsParallelTo(Vector3d.ZAxis))
                {
                    if (Math.Abs(pl.Elevation) < 1e-9) return c;
                    var k = (Polyline)pl.Clone();
                    k.Elevation = 0;
                    return k;
                }
                if (c is Arc a && a.Normal.IsParallelTo(Vector3d.ZAxis))
                {
                    if (Math.Abs(a.Center.Z) < 1e-9) return c;
                    var k = (Arc)a.Clone();
                    k.Center = new Point3d(a.Center.X, a.Center.Y, 0);
                    return k;
                }
                if (Math.Abs(c.StartPoint.Z) < 1e-9 && Math.Abs(c.EndPoint.Z) < 1e-9 && !(c is Polyline3d)) return c;
                var g = c.GetOrthoProjectedCurve(new Plane(Point3d.Origin, Vector3d.ZAxis));
                g.SetPropertiesFrom(c);
                return g;
            }
            catch { return c; }
        }

        static Point3d Mid(Curve c)
        {
            try { return c.GetPointAtDist(c.GetDistanceAtParameter(c.EndParam) / 2); }
            catch { return c.StartPoint; }
        }

        static double Len(Curve c)
        {
            try { return c.GetDistanceAtParameter(c.EndParam); } catch { return 0; }
        }

        // 2 nét trùng khít (cùng 2 đầu, cùng chiều dài, cùng điểm giữa)
        static bool Same(Curve a, Curve b)
        {
            const double t = 1e-3;
            bool ends = a.StartPoint.DistanceTo(b.StartPoint) < t && a.EndPoint.DistanceTo(b.EndPoint) < t
                     || a.StartPoint.DistanceTo(b.EndPoint) < t && a.EndPoint.DistanceTo(b.StartPoint) < t;
            return ends && Math.Abs(Len(a) - Len(b)) < t && Mid(a).DistanceTo(Mid(b)) < t;
        }

        // nét c nằm trọn trên các nét đã có (mọi điểm mẫu dọc nét cách nét có sẵn < 1mm)
        static bool Covered(Curve c, List<Exist> live)
        {
            double L = Len(c);
            if (L <= 1e-6 || live.Count == 0) return false;
            Extents3d ex;
            try { ex = c.GeometricExtents; } catch { return false; }
            var near = live.Where(x =>
            {
                try
                {
                    var e = x.C.GeometricExtents;
                    return e.MinPoint.X <= ex.MaxPoint.X + 0.01 && e.MaxPoint.X >= ex.MinPoint.X - 0.01 &&
                           e.MinPoint.Y <= ex.MaxPoint.Y + 0.01 && e.MaxPoint.Y >= ex.MinPoint.Y - 0.01;
                }
                catch { return false; }
            }).ToList();
            if (near.Count == 0) return false;
            for (int i = 0; i <= 8; i++)
            {
                Point3d p;
                try { p = c.GetPointAtDist(L * i / 8.0); } catch { return false; }
                bool on = false;
                foreach (var x in near)
                {
                    try { if (x.C.GetClosestPointTo(p, false).DistanceTo(p) < 1e-3) { on = true; break; } } catch { }
                }
                if (!on) return false;
            }
            return true;
        }

        // Cắt nét c tại giao điểm với các nét khác
        static List<Curve> Split(Curve g, IEnumerable<Curve> by)
        {
            var pts = new List<double>();
            foreach (var o in by)
            {
                var col = new Point3dCollection();
                try { g.IntersectWith(o, Intersect.OnBothOperands, col, IntPtr.Zero, IntPtr.Zero); } catch { continue; }
                foreach (Point3d p in col)
                    try { pts.Add(g.GetParameterAtPoint(g.GetClosestPointTo(p, false))); } catch { }
            }
            pts = pts.Where(t => t > g.StartParam + 1e-9 && t < g.EndParam - 1e-9).Distinct().OrderBy(t => t).ToList();
            if (pts.Count == 0) return new List<Curve> { (Curve)g.Clone() };
            try { return g.GetSplitCurves(new DoubleCollection(pts.ToArray())).Cast<DBObject>().OfType<Curve>().ToList(); }
            catch { return new List<Curve> { (Curve)g.Clone() }; }
        }

        // Bỏ phần nét mới nằm trong lòng đường CÓ SẴN (đường có sẵn không biết tim -> dò bằng tia ngang qua nét)
        static List<Curve> CutByExist(List<Curve> pieces, int cut, List<Exist> exist)
        {
            if (exist.Count == 0) return pieces;
            var res = new List<Curve>();
            var same = exist.Where(x => x.Cut == cut).Select(x => x.C).ToList();
            foreach (var p in pieces)
            {
                foreach (var pc in Split(p, same))
                {
                    if (InExist(pc, cut, exist)) pc.Dispose();
                    else res.Add(pc);
                }
                p.Dispose();
            }
            return res;
        }

        // Điểm giữa đoạn nằm trong lòng đường có sẵn: bắn tia 2 phía dọc theo đoạn
        //  mép đường: nét gần nhất cả 2 phía đều là mép đường / dải PC (không qua chỉ giới)
        //  chỉ giới : cả 2 phía đều gặp chỉ giới, và ít nhất 1 phía gặp mép đường trước
        static bool InExist(Curve pc, int cut, List<Exist> exist)
        {
            var m = Mid(pc);
            Vector3d t;
            try { t = pc.GetFirstDerivative(pc.GetParameterAtPoint(m)).GetNormal(); } catch { return false; }
            const double R = 120;
            var hit = new[] { (k1: double.MaxValue, k2: double.MaxValue), (k1: double.MaxValue, k2: double.MaxValue) };
            for (int dir = 0; dir < 2; dir++)
            {
                using (var ray = new Line(m + t * (dir == 0 ? 1e-6 : -1e-6), m + t * (dir == 0 ? R : -R)))
                    foreach (var x in exist)
                    {
                        var col = new Point3dCollection();
                        try { ray.IntersectWith(x.C, Intersect.OnBothOperands, col, IntPtr.Zero, IntPtr.Zero); } catch { continue; }
                        foreach (Point3d q in col)
                        {
                            double d = q.DistanceTo(m);
                            if (d < 1e-6) continue;
                            if (x.Cut == 1) hit[dir].k1 = Math.Min(hit[dir].k1, d);
                            else hit[dir].k2 = Math.Min(hit[dir].k2, d);
                        }
                    }
            }
            if (cut == 1)
                return hit.All(h => h.k1 < double.MaxValue && h.k1 < h.k2);
            return hit.All(h => h.k2 < double.MaxValue) && hit.Any(h => h.k1 < h.k2);
        }

        static ObjectId Layer(Transaction tr, Database db, string name, short color)
        {
            if (string.IsNullOrWhiteSpace(name)) return db.Clayer;
            var lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
            if (lt.Has(name)) return lt[name];
            try { SymbolUtilityServices.ValidateSymbolName(name, false); } catch { return db.Clayer; }
            lt.UpgradeOpen();
            var r = new LayerTableRecord { Name = name, Color = Autodesk.AutoCAD.Colors.Color.FromColorIndex(Autodesk.AutoCAD.Colors.ColorMethod.ByAci, color) };
            var id = lt.Add(r);
            tr.AddNewlyCreatedDBObject(r, true);
            return id;
        }

        // Cắt nét e: bỏ phần nằm trong lòng tuyến khác (mép, dải PC: trong mặt đường ; chỉ giới: trong cả mặt cắt)
        List<Curve> Cut(Road rd, Edge e)
        {
            var g = e.Geom;
            var others = roads.Where(o => o != rd).ToList();
            var pts = new List<double>();
            foreach (var o in others)
                foreach (var oe in o.Edges.Where(x => x.Cut == e.Cut && x.Kind != 3))
                {
                    var col = new Point3dCollection();
                    try { g.IntersectWith(oe.Geom, Intersect.OnBothOperands, col, IntPtr.Zero, IntPtr.Zero); } catch { continue; }
                    foreach (Point3d p in col)
                        try { pts.Add(g.GetParameterAtPoint(g.GetClosestPointTo(p, false))); } catch { }
                }
            List<Curve> pieces;
            pts = pts.Where(t => t > g.StartParam + 1e-9 && t < g.EndParam - 1e-9).Distinct().OrderBy(t => t).ToList();
            if (pts.Count == 0) pieces = new List<Curve> { (Curve)g.Clone() };
            else
            {
                try { pieces = g.GetSplitCurves(new DoubleCollection(pts.ToArray())).Cast<DBObject>().OfType<Curve>().ToList(); }
                catch { pieces = new List<Curve> { (Curve)g.Clone() }; }
            }
            var keep = new List<Curve>();
            foreach (var pc in pieces)
            {
                Point3d mid;
                try { mid = pc.GetPointAtDist(pc.GetDistanceAtParameter(pc.EndParam) / 2); }
                catch { keep.Add(pc); continue; }
                if (others.Any(o => Inside(o, mid, e.Cut))) pc.Dispose();
                else keep.Add(pc);
            }
            return keep;
        }

        // điểm p nằm trong lòng tuyến o (chỉ xét đoạn có tim, không xét quanh đầu tim)
        static bool Inside(Road o, Point3d p, int cut)
        {
            var c = o.Center;
            Point3d q;
            try { q = c.GetClosestPointTo(p, false); } catch { return false; }
            double len = c.GetDistanceAtParameter(c.EndParam), at = c.GetDistAtPoint(q);
            if (at < 1e-6 || at > len - 1e-6) return false;
            var t = c.GetFirstDerivative(q);
            bool left = t.X * (p.Y - q.Y) - t.Y * (p.X - q.X) > 0;
            double h = cut == 1 ? (left ? o.HalfEdgeL : o.HalfEdgeR) : (left ? o.HalfWalkL : o.HalfWalkR);
            return q.DistanceTo(p) < h - 1e-6;
        }

        // ===================== 2, 3. OFFSET / DỜI CẢ TUYẾN CÓ SẴN =====================

        static void Shift(Autodesk.AutoCAD.ApplicationServices.Document doc, OdaSettings s, ObjectId[] preIds)
        {
            var db = doc.Database;
            var ed = doc.Editor;
            bool move = s.Mode == 2;
            if (!move) { Chain(doc, s, preIds); return; }
            var ids = preIds;
            int nTuyen = 0;
            var filter = new SelectionFilter(new[] { new TypedValue((int)DxfCode.Start, "LINE,LWPOLYLINE,POLYLINE,ARC,SPLINE,CIRCLE,ELLIPSE") });
            // liên tục: xong 1 tuyến thì chọn tuyến tiếp, Enter / Esc để kết thúc
            while (true)
            {
                if (ids.Length == 0)
                {
                    var sel = ed.GetSelection(new PromptSelectionOptions
                    {
                        MessageForAdding = $"\n[{(move ? "DỜI" : "OFFSET")} {N(s.Dist)}m] Chọn các nét của tuyến {(nTuyen > 0 ? "TIẾP THEO" : "")} (tim, lề, chỉ giới...) <Enter = kết thúc>: "
                    }, filter);
                    if (sel.Status != PromptStatus.OK) break;
                    ids = sel.Value.GetObjectIds();
                }
                if (!ShiftOne(doc, s, ids, move)) break;
                nTuyen++;
                ids = new ObjectId[0];
            }
            if (nTuyen > 1) ed.WriteMessage($"\nODA: đã {(move ? "dời" : "offset")} {nTuyen} tuyến.");
        }

        // OFFSET liên tục: chọn nét (hoặc chọn sẵn trước khi gọi lệnh) -> mỗi CLICK 1 lần = offset nét vừa tạo thêm
        // 1 khoảng về phía click (nét 1 -> nét 2 -> nét 3 ...). Enter = chọn nét khác, Enter lần nữa = kết thúc
        static void Chain(Autodesk.AutoCAD.ApplicationServices.Document doc, OdaSettings s, ObjectId[] preIds)
        {
            var db = doc.Database;
            var ed = doc.Editor;
            // khoảng cách lấy theo hộp thoại (đổi giữa chừng bằng K) -> vào lệnh là click chọn nét ngay, không hỏi lại
            // hoàn tác: các nét mới của từng click + nét đang làm gốc trước click đó
            var hist = new List<(List<ObjectId> made, List<ObjectId> prev)>();
            int total = 0;
            var cur = preIds.Where(id => id.ObjectClass.IsDerivedFrom(RXObject.GetClass(typeof(Curve)))).ToList();
            while (true)
            {
                if (cur.Count == 0)
                {
                    // chọn 1 hoặc nhiều nét (click từng nét / quét khung), Enter để offset; Enter ngay = kết thúc
                    var so = new PromptSelectionOptions
                    {
                        MessageForAdding = $"\n[OFFSET {N(s.Dist)}m] Chọn các nét cần offset (click / quét), Enter để xong <kết thúc>: "
                    };
                    var r = ed.GetSelection(so, new SelectionFilter(new[] { new TypedValue((int)DxfCode.Start, "LINE,LWPOLYLINE,POLYLINE,ARC,SPLINE,CIRCLE,ELLIPSE") }));
                    if (r.Status != PromptStatus.OK) break;
                    cur = r.Value.GetObjectIds().ToList();
                    hist.Clear();
                }
                using (var tr = db.TransactionManager.StartTransaction())
                {
                    foreach (var id in cur) try { ((Entity)tr.GetObject(id, OpenMode.ForRead)).Highlight(); } catch { }
                    tr.Commit();
                }
                var pp = new PromptPointOptions($"\n[OFFSET {N(s.Dist)}m] Click PHÍA cần offset (mỗi click = 1 nét mới, offset tiếp từ nét vừa tạo) [Khoangcach/Hoantac] <chọn nét khác>: ", "Khoangcach Hoantac")
                { AllowNone = true };
                var pr = ed.GetPoint(pp);
                Unhi(db, cur);
                if (pr.Status == PromptStatus.Keyword)
                {
                    if (pr.StringResult == "Khoangcach") AskD();
                    else if (hist.Count == 0) ed.WriteMessage("\nChưa offset nét nào từ nét đang chọn.");
                    else
                    {
                        var (made, prev) = hist[hist.Count - 1];
                        hist.RemoveAt(hist.Count - 1);
                        using (var tr = db.TransactionManager.StartTransaction())
                        {
                            foreach (var id in made) if (!id.IsErased) tr.GetObject(id, OpenMode.ForWrite).Erase();
                            tr.Commit();
                        }
                        cur = prev;
                        total--;
                        ed.WriteMessage("\nĐã hoàn tác nét vừa offset.");
                    }
                    continue;
                }
                if (pr.Status == PromptStatus.None) { cur = new List<ObjectId>(); continue; }     // Enter: chọn nét khác
                if (pr.Status != PromptStatus.OK) break;
                var side = pr.Value.TransformBy(ed.CurrentUserCoordinateSystem);
                var mk = new List<ObjectId>();      // nét mới tạo (hoàn tác xóa)
                var next = new List<ObjectId>();    // gốc cho click sau: nét mới + nét có sẵn bị trùng
                int nDup = 0;
                using (var tr = db.TransactionManager.StartTransaction())
                {
                    var space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
                    var dc = new DupCheck(tr, space, DupTol(s.Dist));
                    foreach (var id in cur)
                    {
                        if (id.IsErased || !(tr.GetObject(id, OpenMode.ForRead) is Curve c)) continue;
                        foreach (var nc in Toward(c, s.Dist, side))
                        {
                            // trùng nét đã có (hoặc trùng nét vừa offset từ nét khác) -> không tạo, dùng nét có sẵn
                            var ex = dc.Find(nc);
                            if (!ex.IsNull) { nc.Dispose(); nDup++; if (!next.Contains(ex)) next.Add(ex); continue; }
                            nc.SetPropertiesFrom(c);
                            space.AppendEntity(nc);
                            tr.AddNewlyCreatedDBObject(nc, true);
                            dc.Add(nc);
                            mk.Add(nc.ObjectId);
                            next.Add(nc.ObjectId);
                        }
                    }
                    tr.Commit();
                }
                if (nDup > 0) ed.WriteMessage($"\n>> {nDup} nét offset trùng nét đã có -> không tạo thêm.");
                if (next.Count == 0) { ed.WriteMessage("\nKhông offset được nét này."); continue; }
                hist.Add((mk, cur));
                cur = next;                 // click sau offset tiếp từ nét vừa tạo
                total++;
            }
            if (total > 0) ed.WriteMessage($"\nODA: đã offset {total} lần, mỗi lần {N(s.Dist)}m.");

            void AskD()
            {
                var d2 = ed.GetDistance(new PromptDistanceOptions($"\nKhoảng cách offset <{N(s.Dist)}>: ") { AllowNone = true, AllowNegative = false, AllowZero = false });
                if (d2.Status == PromptStatus.OK) { s.Dist = d2.Value; SettingsStore.Save("oda", s); }
            }
        }

        static void Unhi(Database db, List<ObjectId> ids)
        {
            using (var tr = db.TransactionManager.StartTransaction())
            {
                foreach (var id in ids) try { if (!id.IsErased) ((Entity)tr.GetObject(id, OpenMode.ForRead)).Unhighlight(); } catch { }
                tr.Commit();
            }
        }

        // OFFSET (hoặc dời) từng nét: hỏi khoảng cách + phía 1 lần, rồi click liên tục nét 1, nét 2 ... nét n, mỗi nét làm ngay
        static void EachLine(Autodesk.AutoCAD.ApplicationServices.Document doc, OdaSettings s, bool move)
        {
            var db = doc.Database;
            var ed = doc.Editor;
            string vb = move ? "dời" : "offset", VB = move ? "DỜI" : "OFFSET";
            bool AskDist()
            {
                var pd = new PromptDistanceOptions($"\nKhoảng cách {vb} (nhập số hoặc pick 2 điểm) <{N(s.Dist)}>: ")
                { AllowNone = true, AllowNegative = false, AllowZero = false };
                var dr = ed.GetDistance(pd);
                if (dr.Status == PromptStatus.OK) s.Dist = dr.Value;
                else if (dr.Status != PromptStatus.None) return false;
                SettingsStore.Save("oda", s);
                return true;
            }
            Point3d? AskSide()
            {
                var pr = ed.GetPoint($"\nClick vào PHÍA cần {vb} các nét sang (click hẳn ra ngoài tuyến): ");
                return pr.Status == PromptStatus.OK ? pr.Value.TransformBy(ed.CurrentUserCoordinateSystem) : (Point3d?)null;
            }
            if (!AskDist()) return;
            var side = AskSide();
            if (side == null) return;

            // hoàn tác: (nét mới, nét gốc đã xóa)
            var hist = new List<(List<ObjectId> made, ObjectId src)>();
            int n = 0;
            while (true)
            {
                var po = new PromptEntityOptions($"\n[{VB} {N(s.Dist)}m] Click nét cần {vb} thứ {n + 1} [Khoangcach/Phia/Hoantac] <kết thúc>: ", "Khoangcach Phia Hoantac")
                { AllowNone = true };
                po.SetRejectMessage("\nChỉ chọn line, polyline, arc, spline, circle.");
                po.AddAllowedClass(typeof(Curve), false);
                var r = ed.GetEntity(po);
                if (r.Status == PromptStatus.Keyword)
                {
                    if (r.StringResult == "Khoangcach") AskDist();
                    else if (r.StringResult == "Phia") { var sd = AskSide(); if (sd != null) side = sd; }
                    else if (hist.Count == 0) ed.WriteMessage($"\nChưa {vb} nét nào.");
                    else
                    {
                        var (made, src) = hist[hist.Count - 1];
                        hist.RemoveAt(hist.Count - 1);
                        using (var tr = db.TransactionManager.StartTransaction())
                        {
                            foreach (var id in made) if (!id.IsErased) tr.GetObject(id, OpenMode.ForWrite).Erase();
                            if (move) try { tr.GetObject(src, OpenMode.ForWrite, true).Erase(false); } catch { }
                            tr.Commit();
                        }
                        n--;
                        ed.WriteMessage($"\nĐã hoàn tác nét vừa {vb}.");
                    }
                    continue;
                }
                if (r.Status != PromptStatus.OK) break;
                using (var tr = db.TransactionManager.StartTransaction())
                {
                    var c = (Curve)tr.GetObject(r.ObjectId, OpenMode.ForRead);
                    var lt = (LayerTableRecord)tr.GetObject(c.LayerId, OpenMode.ForRead);
                    if (move && lt.IsLocked) { ed.WriteMessage("\nNét nằm trên layer khóa -> bỏ qua."); tr.Commit(); continue; }
                    var res = Toward(c, s.Dist, side.Value);
                    if (res.Count == 0) { ed.WriteMessage($"\nKhông {vb} được nét này."); tr.Commit(); continue; }
                    var space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
                    var made = new List<ObjectId>();
                    var dc = new DupCheck(tr, space, DupTol(s.Dist));
                    int nDup = 0;
                    foreach (var nc in res)
                    {
                        if (!dc.Find(nc).IsNull) { nc.Dispose(); nDup++; continue; }   // trùng nét đã có
                        nc.SetPropertiesFrom(c);
                        space.AppendEntity(nc);
                        tr.AddNewlyCreatedDBObject(nc, true);
                        made.Add(nc.ObjectId);
                    }
                    if (nDup > 0) ed.WriteMessage($"\n>> Nét {vb} trùng nét đã có -> không tạo thêm.");
                    if (move) { c.UpgradeOpen(); c.Erase(); }
                    hist.Add((made, r.ObjectId));
                    tr.Commit();
                }
                n++;
            }
            if (n > 0) ed.WriteMessage($"\nODA: đã {vb} {n} nét, mỗi nét {N(s.Dist)}m.");
        }

        static bool ShiftOne(Autodesk.AutoCAD.ApplicationServices.Document doc, OdaSettings s, ObjectId[] ids, bool move)
        {
            var db = doc.Database;
            var ed = doc.Editor;
            var pd = new PromptDistanceOptions($"\nKhoảng cách {(move ? "dời" : "offset")} (nhập số hoặc pick 2 điểm) <{N(s.Dist)}>: ")
            {
                AllowNone = true, AllowNegative = false, AllowZero = false
            };
            var dr = ed.GetDistance(pd);
            if (dr.Status == PromptStatus.OK) s.Dist = dr.Value;
            else if (dr.Status != PromptStatus.None) return false;
            SettingsStore.Save("oda", s);
            var pr = ed.GetPoint($"\nClick vào PHÍA cần {(move ? "dời" : "offset")} tuyến sang: ");
            if (pr.Status != PromptStatus.OK) return false;
            var side = pr.Value.TransformBy(ed.CurrentUserCoordinateSystem);

            int made = 0, fail = 0, moved = 0, nDup = 0;
            var created = new List<ObjectId>();
            using (var tr = db.TransactionManager.StartTransaction())
            {
                var space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
                var dc = new DupCheck(tr, space, DupTol(s.Dist));
                foreach (var id in ids)
                {
                    if (!(tr.GetObject(id, OpenMode.ForRead) is Curve c)) continue;
                    var res = Toward(c, s.Dist, side);
                    if (res.Count == 0) { fail++; continue; }
                    foreach (var nc in res)
                    {
                        if (!dc.Find(nc).IsNull) { nc.Dispose(); nDup++; continue; }   // trùng nét đã có
                        nc.SetPropertiesFrom(c);
                        space.AppendEntity(nc);
                        tr.AddNewlyCreatedDBObject(nc, true);
                        dc.Add(nc);
                        created.Add(nc.ObjectId);
                        made++;
                    }
                    if (move)
                    {
                        var lt = (LayerTableRecord)tr.GetObject(c.LayerId, OpenMode.ForRead);
                        if (!lt.IsLocked) { c.UpgradeOpen(); c.Erase(); moved++; }
                    }
                }
                tr.Commit();
            }
            ed.WriteMessage($"\nĐã {(move ? "dời" : "offset")} {made} nét sang bên {N(s.Dist)}m" + (move ? $" (xóa {moved} nét gốc)." : "."));
            if (fail > 0) ed.WriteMessage($"\n  {fail} nét không offset được.");
            if (nDup > 0) ed.WriteMessage($"\n  {nDup} nét trùng nét đã có -> không tạo thêm.");
            return true;
        }

        // Kiểm tra nét offset có nằm trùng lên nét đã có không (mọi điểm mẫu của nét mới đều nằm trên 1 nét có sẵn)
        sealed class DupCheck
        {
            readonly Transaction tr;
            readonly List<(ObjectId id, Extents3d ex)> items = new List<(ObjectId, Extents3d)>();
            readonly double tol;

            public DupCheck(Transaction tr, BlockTableRecord space, double tol)
            {
                this.tr = tr;
                this.tol = tol;
                var cls = RXObject.GetClass(typeof(Curve));
                foreach (ObjectId id in space)
                {
                    if (!id.ObjectClass.IsDerivedFrom(cls)) continue;
                    try { items.Add((id, ((Entity)tr.GetObject(id, OpenMode.ForRead)).GeometricExtents)); } catch { }
                }
            }

            public void Add(Entity e) { try { items.Add((e.ObjectId, e.GeometricExtents)); } catch { } }

            // trả về nét có sẵn bị trùng, Null nếu không trùng
            public ObjectId Find(Curve nc)
            {
                Extents3d ex;
                try { ex = nc.GeometricExtents; } catch { return ObjectId.Null; }
                var pts = new List<Point3d>();
                try
                {
                    double p0 = nc.StartParam, p1 = nc.EndParam;
                    for (int k = 0; k <= 8; k++) pts.Add(nc.GetPointAtParameter(p0 + (p1 - p0) * k / 8.0));
                }
                catch { return ObjectId.Null; }
                foreach (var (id, e) in items)
                {
                    if (id.IsErased) continue;
                    if (e.MinPoint.X > ex.MinPoint.X + tol || e.MinPoint.Y > ex.MinPoint.Y + tol ||
                        e.MaxPoint.X < ex.MaxPoint.X - tol || e.MaxPoint.Y < ex.MaxPoint.Y - tol) continue;   // nét có sẵn phải bao trọn nét mới
                    if (!(tr.GetObject(id, OpenMode.ForRead) is Curve c)) continue;
                    bool all = true;
                    foreach (var p in pts)
                    {
                        Point3d q;
                        try { q = c.GetClosestPointTo(p, false); } catch { all = false; break; }
                        if (new Point2d(q.X, q.Y).GetDistanceTo(new Point2d(p.X, p.Y)) > tol) { all = false; break; }
                    }
                    if (all) return id;
                }
                return ObjectId.Null;
            }
        }

        static double DupTol(double d) => Math.Max(1e-4, Math.Min(0.01, d * 1e-3));

        // Offset về phía điểm click: lấy bên có nét mới gần điểm click hơn
        static List<Curve> Toward(Curve c, double d, Point3d side)
        {
            if (c is Circle ci)
            {
                bool outSide = ci.Center.DistanceTo(side) > ci.Radius;
                double r = ci.Radius + (outSide ? d : -d);
                return r > 1e-9 ? new List<Curve> { new Circle(ci.Center, ci.Normal, r) } : new List<Curve>();
            }
            var a = Off(c, d);
            var b = Off(c, -d);
            var keep = Near(a, side) <= Near(b, side) ? a : b;
            foreach (var x in a.Concat(b)) if (!keep.Contains(x)) x.Dispose();
            return keep;
        }

        static double Near(List<Curve> cs, Point3d p)
        {
            double best = double.MaxValue;
            foreach (var c in cs)
                try { best = Math.Min(best, c.GetClosestPointTo(p, false).DistanceTo(p)); } catch { }
            return best;
        }
    }

    internal sealed class OdaForm : Form
    {
        public int PickWhich;           // nút "Chọn <": 1 mép đường, 2 dải phân cách, 3 chỉ giới

        public static readonly string[] Modes =
        {
            "1. Vẽ mặt cắt đường từ TIM (chọn tim liên tục, tự cắt nút giao)",
            "2. OFFSET liên tục: chọn nét rồi mỗi click = offset tiếp từ nét vừa tạo (Enter = chọn nét khác)",
            "3. DỜI cả tuyến có sẵn sang 1 bên (xóa nét gốc)"
        };

        readonly OdaSettings s;
        readonly ComboBox cMode, cRoad, cWl, cWr, cMed, cLe, cLm, cLw, cDist, cVat;
        readonly DataGridView grid;
        readonly CheckBox cSame, cTrim, cGoc;
        readonly Control gSec, gLay, gShift, gGoc;

        static string N(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);

        static ComboBox Edit(TableLayoutPanel g, string label, IEnumerable<string> items, string val, int w)
        {
            FormKit.Label(g, label);
            var c = new ComboBox { DropDownStyle = ComboBoxStyle.DropDown, Width = w };
            c.Items.AddRange(items.Cast<object>().ToArray());
            c.Text = val;
            g.Controls.Add(c);
            return c;
        }

        ComboBox LayRow(TableLayoutPanel g, string label, List<string> layers, string val, int which)
        {
            FormKit.Label(g, label);
            var f = new FlowLayoutPanel { AutoSize = true, Margin = Padding.Empty, WrapContents = false };
            var c = new ComboBox { DropDownStyle = ComboBoxStyle.DropDown, Width = 200 };
            c.Items.AddRange(layers.Cast<object>().ToArray());
            c.Text = val;
            var b = new Button { Text = "Chọn <", Width = 70 };
            b.Click += (o, e) => { Save(); PickWhich = which; DialogResult = DialogResult.Retry; Close(); };
            f.Controls.Add(c);
            f.Controls.Add(b);
            g.Controls.Add(f);
            return c;
        }

        public OdaForm(OdaSettings settings, List<string> layers)
        {
            s = settings;
            FormKit.Setup(this, "Đường giao thông: mặt cắt từ tim / offset cả tuyến (ODA)");
            var tip = new ToolTip { AutoPopDelay = 30000 };
            var root = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink };

            var g0 = FormKit.Grid();
            cMode = FormKit.Combo(g0, null, Modes, s.Mode, 520);
            var gMode = FormKit.Group("Chức năng", g0);
            root.Controls.Add(gMode);
            root.SetColumnSpan(gMode, 2);

            // cột trái: mặt cắt + layer
            var left = new TableLayoutPanel { ColumnCount = 1, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = Padding.Empty };
            var g1 = FormKit.Grid();
            cRoad = Edit(g1, "Mặt đường (m):", new[] { "5.5", "6", "7", "7.5", "10.5", "11.25", "15", "21" }, N(s.Road), 70);
            cWl = Edit(g1, "Vỉa hè trái (m):", new[] { "3", "4", "5", "6", "8", "10" }, N(s.WalkL), 70);
            cWr = Edit(g1, "Vỉa hè phải (m):", new[] { "3", "4", "5", "6", "8", "10" }, N(s.WalkR), 70);
            cMed = Edit(g1, "Dải phân cách (m):", new[] { "0", "1", "2", "3", "5", "10" }, N(s.Median), 70);
            cSame = FormKit.Check(g1, "2 vỉa hè bằng nhau", s.Same);
            cTrim = FormKit.Check(g1, "Tự cắt nút giao", s.Trim);
            tip.SetToolTip(cWl, "Trái / phải theo chiều vẽ tim đường. Sai bên thì gõ D (Dao) để đảo lần chọn vừa rồi.");
            tip.SetToolTip(cMed, "0 = không có dải phân cách");
            left.Controls.Add(gSec = FormKit.Group("Mặt cắt ngang", g1));

            var g2 = FormKit.Grid();
            cLe = LayRow(g2, "Mép đường:", layers, s.LayEdge, 1);
            cLm = LayRow(g2, "Dải phân cách:", layers, s.LayMed, 2);
            cLw = LayRow(g2, "Chỉ giới:", layers, s.LayWalk, 3);
            tip.SetToolTip(cLm, "Để trống = như layer mép đường");
            tip.SetToolTip(cLw, "Chỉ giới = mép ngoài vỉa hè. Chọn < : click 1 nét trên bản vẽ để lấy layer. Layer chưa có sẽ tự tạo.");
            left.Controls.Add(gLay = FormKit.Group("Layer", g2));
            root.Controls.Add(left);

            // cột phải: nút giao
            var g4 = FormKit.Grid();
            cGoc = FormKit.Check(g4, "Bo mép + vát chỉ giới ở nút giao", s.Goc);
            cVat = FormKit.Combo(g4, "Góc chỉ giới:", new[] { "Vát theo bảng", "Vát tự động (giữ đủ vỉa hè)", "Bo cung (R + vỉa hè)", "Để góc nhọn" }, s.VatKieu, 170);
            tip.SetToolTip(cVat, "Vát theo bảng: cắt mỗi chỉ giới 1 đoạn = cột Vát, tính từ góc.\n" +
                                 "Vát tự động: cạnh vát tiếp xúc cung bán kính R + bề rộng vỉa hè -> vỉa hè tại góc vẫn đủ bề rộng.");
            grid = new DataGridView
            {
                Width = 320, Height = 150, AllowUserToAddRows = true, AllowUserToResizeRows = false, RowHeadersWidth = 24,
                AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill, BackgroundColor = Theme.Back,
                EnableHeadersVisualStyles = false, SelectionMode = DataGridViewSelectionMode.CellSelect
            };
            grid.ColumnHeadersDefaultCellStyle.BackColor = System.Drawing.Color.FromArgb(60, 74, 90);
            grid.ColumnHeadersDefaultCellStyle.ForeColor = System.Drawing.Color.White;
            grid.DefaultCellStyle.ForeColor = System.Drawing.Color.Black;
            grid.Columns.Add("B", "Bề rộng đường ≥ (m)");
            grid.Columns.Add("R", "R bo mép (m)");
            grid.Columns.Add("V", "Vát chỉ giới (m)");
            foreach (var t in s.Tab())
                grid.Rows.Add(N(t.B), N(t.R), N(t.V));
            tip.SetToolTip(grid, "Bề rộng đường = lòng đường + dải phân cách + vỉa hè 2 bên (chỉ giới tới chỉ giới).\n" +
                                 "Mỗi dòng: đường rộng >= B dùng R bo mép và cạnh vát chỉ giới tương ứng.\n" +
                                 "Ở nút giao lấy theo đường RỘNG hơn. Thêm dòng ở dòng trống cuối, xóa dòng: chọn ô đầu dòng rồi Delete.\n" +
                                 "Giá trị mặc định chỉ là gợi ý - chỉnh theo quy chuẩn / hồ sơ dự án.");
            g4.Controls.Add(grid);
            g4.SetColumnSpan(grid, 2);
            var bDef = new Button { Text = "Bảng mặc định", AutoSize = true };
            bDef.Click += (o, e) => { grid.Rows.Clear(); foreach (var t in OdaSettings.DefTab()) grid.Rows.Add(N(t.B), N(t.R), N(t.V)); };
            g4.Controls.Add(bDef);
            root.Controls.Add(gGoc = FormKit.Group("Nút giao", g4));

            var g3 = FormKit.Grid();
            cDist = Edit(g3, "Khoảng cách offset / dời (m):", new[] { "5", "10", "15", "20", "30" }, N(s.Dist), 70);
            tip.SetToolTip(cDist, "Offset: nhập khoảng cách, click phía 1 lần, rồi click liên tục từng nét (K đổi khoảng cách, P đổi phía, H hoàn tác).\n" +
                                  "Dời: quét chọn các nét của tuyến, nhập khoảng cách (Enter = giữ), click phía cần dời.\nNét mới giữ nguyên layer, màu, kiểu nét.");
            gShift = FormKit.Group("Offset / dời cả tuyến", g3);
            root.Controls.Add(gShift);
            root.SetColumnSpan(gShift, 2);

            var ok = FormKit.OkCancel(this, Save);
            root.Controls.Add(ok);
            root.SetColumnSpan(ok, 2);
            Controls.Add(root);
            cSame.CheckedChanged += (o, e) => Upd();
            cWl.TextChanged += (o, e) => Upd();
            cMode.SelectedIndexChanged += (o, e) => Upd();
            cTrim.CheckedChanged += (o, e) => Upd();
            cGoc.CheckedChanged += (o, e) => Upd();
            cVat.SelectedIndexChanged += (o, e) => Upd();
            Upd();
            Theme.Apply(this);
        }

        void Upd()
        {
            cWr.Enabled = !cSame.Checked;
            if (cSame.Checked) cWr.Text = cWl.Text;
            bool sec = cMode.SelectedIndex == 0;
            gSec.Visible = gLay.Visible = gGoc.Visible = sec;
            gShift.Visible = !sec;
            gGoc.Enabled = cTrim.Checked;
            bool on = cGoc.Checked;
            cVat.Enabled = grid.Enabled = on;
            if (grid.Columns.Count > 2) grid.Columns[2].ReadOnly = cVat.SelectedIndex != 0;
        }

        static double Num(ComboBox c, double old) => FormKit.TryNum(c.Text, out var d) && d >= 0 ? d : old;

        void Save()
        {
            s.Mode = cMode.SelectedIndex;
            s.Road = Num(cRoad, s.Road);
            s.WalkL = Num(cWl, s.WalkL);
            s.Same = cSame.Checked;
            s.WalkR = s.Same ? s.WalkL : Num(cWr, s.WalkR);
            s.Median = Num(cMed, s.Median);
            s.LayEdge = cLe.Text.Trim();
            s.LayMed = cLm.Text.Trim();
            s.LayWalk = cLw.Text.Trim();
            s.Trim = cTrim.Checked;
            double d = Num(cDist, s.Dist);
            if (d > 0) s.Dist = d;
            s.Goc = cGoc.Checked;
            s.VatKieu = cVat.SelectedIndex;
            grid.EndEdit();
            var tab = new List<GocRow>();
            foreach (DataGridViewRow row in grid.Rows)
            {
                if (row.IsNewRow) continue;
                string Cell(int i) => row.Cells[i].Value?.ToString() ?? "";
                if (!FormKit.TryNum(Cell(0), out var b) || b < 0) continue;
                FormKit.TryNum(Cell(1), out var r);
                FormKit.TryNum(Cell(2), out var v);
                tab.Add(new GocRow { B = b, R = Math.Max(0, r), V = Math.Max(0, v) });
            }
            s.GocTab = tab.Count > 0 ? tab.OrderBy(t => t.B).ToList() : OdaSettings.DefTab();
        }
    }
}
