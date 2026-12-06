using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using ToolQuyHoach.Common;
using ToolQuyHoach.Tkl;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Application;

[assembly: CommandClass(typeof(ToolQuyHoach.N2.N2Commands))]

namespace ToolQuyHoach.N2
{
    // Cài đặt N2 (lưu %APPDATA%\ToolQuyHoach\n2.xml)
    public class N2Settings
    {
        public int Mode = 0;               // 0 quét bo lô -> tem nhỏ ; 1 click trong từng lô ; 2 tem to cho khu
        public string Block = "N2 TEM";
        public string TagKh = "";          // tag tên ("" = tự nhận / attribute thứ 1)
        public string TagDt = "";          // tag diện tích ("" = tự nhận / attribute thứ 2)
        public string Prefix = "L", StartStr = "01", Suffix = "";
        public int Dec = 2;
        public bool Ha = false;            // diện tích ra ha
        public bool Link = true;           // diện tích = Field link bo lô (tự cập nhật khi sửa bo)
        public double Scale = 1;
        public bool Skip = true;           // bỏ qua lô đã có tem
        // tem to (khu / dãy)
        public string BigBlock = "N2 TEM";
        public double BigScale = 3;
        public string BigName = "N1";      // tên tem to tiếp theo
        public bool ByBig = true;          // tem nhỏ lấy tiền tố theo tem to bao nó
        public string Sep = "-";           // ký tự nối: N1 + "-" + 01
        public bool SepAuto = true;
        // mật độ XD nội suy QCVN 01:2021/BXD theo diện tích lô -> attribute ẩn
        public bool Md = true;
        public string TagMd = "MD";
        public int MdDec = 1;        // tem to có dấu nối (- . _ /) -> tem nhỏ nối bằng đúng dấu đó
    }

    public class N2Commands
    {
        // N2: bắn tem lô - mỗi bo lô 1 block tem (Tên + Diện tích) đặt bên trong, ở tâm lô
        [CommandMethod("N2", CommandFlags.Modal | CommandFlags.UsePickSet)]
        public void N2()
        {
            var doc = AcApp.DocumentManager.MdiActiveDocument;
            var ed = doc.Editor;
            var pre = ed.SelectImplied();
            var preIds = pre.Status == PromptStatus.OK ? pre.Value.GetObjectIds() : null;
            var s = SettingsStore.Load<N2Settings>("n2");
            while (true)
            {
                DialogResult r;
                int which;
                using (var f = new N2Form(s, preIds?.Length ?? 0)) { r = AcApp.ShowModalDialog(f); which = f.PickWhich; }
                if (r == DialogResult.Cancel) return;
                if (r == DialogResult.OK) break;
                var peo = new PromptEntityOptions(which == 1 ? "\nPick 1 block TEM TO trên bản vẽ: " : "\nPick 1 block tem trên bản vẽ: ");
                peo.SetRejectMessage("\nPhải chọn Block.");
                peo.AddAllowedClass(typeof(BlockReference), false);
                var pr = ed.GetEntity(peo);
                if (pr.Status != PromptStatus.OK) continue;
                using (var tr = doc.Database.TransactionManager.StartTransaction())
                {
                    var br = (BlockReference)tr.GetObject(pr.ObjectId, OpenMode.ForRead);
                    var bid = br.IsDynamicBlock ? br.DynamicBlockTableRecord : br.BlockTableRecord;
                    var nm = ((BlockTableRecord)tr.GetObject(bid, OpenMode.ForRead)).Name;
                    if (which == 1) s.BigBlock = nm; else s.Block = nm;
                    tr.Commit();
                }
            }
            SettingsStore.Save("n2", s);
            if (preIds != null) ed.SetImpliedSelection(new ObjectId[0]);
            try { new N2Run(doc, s).Run(preIds); }
            catch (System.Exception ex) { ed.WriteMessage("\nLỗi N2: " + ex.Message); }
        }
    }

    internal sealed class N2Run
    {
        readonly Document doc;
        readonly Database db;
        readonly Editor ed;
        readonly N2Settings s;
        readonly int padLen, start;
        int counter;
        ObjectId blkId, bigId;
        const string App = "TQH_N2";

        public N2Run(Document doc, N2Settings s)
        {
            this.doc = doc; db = doc.Database; ed = doc.Editor; this.s = s;
            string st = string.IsNullOrWhiteSpace(s.StartStr) ? "1" : s.StartStr.Trim();
            padLen = st.StartsWith("0") ? st.Length : 0;
            counter = start = G.Atoi(st);
        }

        void Msg(string m) => ed.WriteMessage("\n" + m);
        string Num(int n) => n.ToString().PadLeft(padLen, '0');
        string Name(int n) => (s.Prefix ?? "") + Num(n) + (s.Suffix ?? "");
        string ZName(Zone z, int n) => z.Name + ZSep(z.Name) + Num(n) + (s.Suffix ?? "");
        // LK-62 -> "-" ; LK.62 -> "." ; không có dấu -> ô Ký tự nối
        string ZSep(string nm) { int k = s.SepAuto ? nm.LastIndexOfAny(new[] { '-', '.', '_', '/' }) : -1; return k >= 0 ? nm[k].ToString() : (s.Sep ?? ""); }
        static string IdStr(ObjectId id) => id.OldIdPtr.ToInt64().ToString(CultureInfo.InvariantCulture);
        string AreaFmt() => "%lu2%pr" + s.Dec + (s.Ha ? "%ct8[0.0001]" : "") + "%ds44";

        // lô = polyline kín / hatch: đỉnh biên ngoài + diện tích
        internal sealed class Lot { public ObjectId Id; public List<P2> Pts; public double Area; public Box Bx; public P2 C; }
        // khu = tem to + bo khu bao nó
        sealed class Zone { public string Name; public Lot L; public int Ctr; }

        internal static Lot ReadLot(Transaction tr, ObjectId id)
        {
            var e = tr.GetObject(id, OpenMode.ForRead) as Entity;
            try
            {
                List<P2> pts = null; double ar;
                if (e is Hatch h) { pts = RdlCommand.OuterPts(h); ar = h.Area; }
                else if (e is Curve c && (e is Polyline || e is Polyline2d || e is Polyline3d))
                {
                    if (!CadGeom.IsClosed(c)) return null;
                    var vs = CadGeom.PlVs(c, tr);
                    if (vs.Count < 3) return null;
                    pts = G.PtsOfVs(vs);
                    ar = c.Area;
                }
                else return null;
                if (pts == null || pts.Count < 3 || ar <= 0) return null;
                return new Lot { Id = id, Pts = pts, Area = ar, Bx = Box.Of(pts), C = G.LabelPt(pts, RdlCommand.Interior(pts)) };
            }
            catch { return null; }
        }

        const string TemplateName = "N2 TEM";

        // Block mẫu N2 TEM (layer 0): tem tròn + wipeout, TEN trên, gạch ngang, DT dưới; điểm chèn = tâm
        ObjectId EnsureBlock(string want)
        {
            using (var tr = db.TransactionManager.StartTransaction())
            {
                var bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
                string nm = string.IsNullOrWhiteSpace(want) ? TemplateName : want.Trim();
                if (bt.Has(nm)) { var id0 = bt[nm]; tr.Commit(); return id0; }
                if (!string.Equals(nm, TemplateName, StringComparison.OrdinalIgnoreCase))
                {
                    Msg($"[N2] Không có block \"{nm}\" trong bản vẽ -> dùng block mẫu {TemplateName}.");
                    if (bt.Has(TemplateName)) { var id1 = bt[TemplateName]; tr.Commit(); return id1; }
                }
                var btr = new BlockTableRecord { Name = TemplateName, Origin = Point3d.Origin };
                bt.UpgradeOpen();
                var id = bt.Add(btr);
                tr.AddNewlyCreatedDBObject(btr, true);
                void Add(Entity en) { en.Layer = "0"; btr.AppendEntity(en); tr.AddNewlyCreatedDBObject(en, true); }
                const double R = 1.75;
                try   // wipeout tròn che nền (nằm dưới cùng)
                {
                    var pc = new Point2dCollection();
                    for (int i = 0; i <= 48; i++) { double a = 2 * Math.PI * i / 48; pc.Add(new Point2d(R * Math.Cos(a), R * Math.Sin(a))); }
                    var wo = new Wipeout(); wo.SetDatabaseDefaults(db); wo.SetFrom(pc, Vector3d.ZAxis);
                    Add(wo);
                }
                catch { }
                Add(new Circle(Point3d.Origin, Vector3d.ZAxis, R));
                Add(new Line(new Point3d(-R, 0, 0), new Point3d(R, 0, 0)));
                void Att(string tag, string prompt, string def, double y, double hh)
                {
                    Add(new AttributeDefinition(new Point3d(0, y, 0), def, tag, prompt, db.Textstyle)
                    { Height = hh, Justify = AttachmentPoint.MiddleCenter, AlignmentPoint = new Point3d(0, y, 0) });
                }
                Att("TEN", "Tên lô", "L1", 0.75, 0.75);
                Att("DT", "Diện tích", "0", -0.7, 0.6);
                tr.Commit();
                Msg($"[N2] Đã tạo block mẫu {TemplateName} (tem tròn, wipeout, TEN + DT). Chữ to/nhỏ chỉnh Tỉ lệ trong hộp thoại.");
                return id;
            }
        }

        public void Run(ObjectId[] preIds)
        {
            blkId = EnsureBlock(s.Block);
            bigId = EnsureBlock(s.BigBlock);
            if (s.Mode == 2) { ModeBig(); return; }
            if (s.Mode == 3) { ModeMd(preIds); return; }
            if (s.Md) EnsureMdDef(blkId);
            if (s.Mode == 1 && preIds == null) { ModeClick(); return; }
            var flt = new SelectionFilter(new[] { new TypedValue((int)DxfCode.Start, "HATCH,LWPOLYLINE,POLYLINE") });
            var ids = preIds;
            if (ids == null)
            {
                var r = ed.GetSelection(new PromptSelectionOptions { MessageForAdding = "\nQuét chọn các BO LÔ (polyline kín / hatch): " }, flt);
                if (r.Status != PromptStatus.OK) return;
                ids = r.Value.GetObjectIds();
            }
            var lots = new List<Lot>();
            using (var tr = db.TransactionManager.StartTransaction())
            {
                foreach (var id in ids) { var l = ReadLot(tr, id); if (l != null) lots.Add(l); }
                tr.Commit();
            }
            if (lots.Count == 0) { Msg("[N2] Không có bo lô kín nào."); return; }
            // bo lô trùng nhau (vẽ chồng, hoặc polyline + hatch cùng lô) -> 1 tem; ưu tiên polyline
            lots = lots.OrderBy(l => l.Id.ObjectClass.DxfName == "HATCH" ? 1 : 0).ToList();
            var dd = CadGeom.Dups(lots.Select(l => (l.Bx, l.Area)).ToList(), Math.Max(1e-4, 0.01));
            int nDup = dd.Count;
            lots = lots.Where((l, i) => !dd.Contains(i)).ToList();
            // bo bao ngoài (bo khu / dãy chứa >= 2 lô khác) -> không phải lô
            var all = lots;
            lots = all.Where(z => all.Count(o => o != z && o.Area < z.Area && z.Bx.Contains(o.C, 0) && G.Inside(o.C, z.Pts)) < 2).ToList();
            if (lots.Count == 0) { Msg("[N2] Không có bo lô kín nào."); return; }
            double med = lots.Select(l => l.Area).OrderBy(v => v).ElementAt(lots.Count / 2);

            int n = 0, nSkip = 0, nZ = 0;
            using (var tr = db.TransactionManager.StartTransaction())
            {
                var zones = LoadZones(tr, med);
                var olds = s.Skip ? OldTems(tr) : new List<P2>();
                // gom lô theo khu (tem to); lô ngoài khu -> nhóm null
                var groups = new Dictionary<Zone, List<Lot>>();
                var free = new List<Lot>();
                foreach (var l in lots)
                {
                    var z = ZoneOf(zones, l);
                    if (z == null) free.Add(l);
                    else { if (!groups.TryGetValue(z, out var g)) groups[z] = g = new List<Lot>(); g.Add(l); }
                }
                foreach (var kv in groups.OrderBy(k => k.Key.Name, StringComparer.OrdinalIgnoreCase))
                {
                    nZ++;
                    var z = kv.Key;
                    foreach (var l in Order(kv.Value))
                    {
                        if (s.Skip && olds.Any(p => l.Bx.Contains(p, 0) && G.Inside(p, l.Pts))) { nSkip++; continue; }
                        Insert(tr, l, ZName(z, z.Ctr++), blkId, s.Scale, false);
                        n++;
                    }
                }
                int nFree = 0;
                foreach (var l in Order(free))
                {
                    if (s.Skip && olds.Any(p => l.Bx.Contains(p, 0) && G.Inside(p, l.Pts))) { nSkip++; continue; }
                    Insert(tr, l, Name(counter++), blkId, s.Scale, false);
                    n++; nFree++;
                }
                tr.Commit();
                Done(n, nSkip, nDup, nZ, nFree);
            }
        }

        // Đánh số theo DÃY LÔ THẬT (không phụ thuộc trục X của CAD):
        //  - dãy = các lô chung CẠNH BÊN (cách nhận dãy như TKL), đi lần lượt từ lô đầu tới lô cuối dãy
        //    -> dãy xiên, dãy cong, dãy gấp khúc vẫn đánh liền mạch
        //  - dãy đi ngang/xiên: bắt đầu đầu bên trái ; dãy đứng: bắt đầu đầu bên trên
        //  - các dãy cùng 1 khối (tựa lưng nhau) đánh liền nhau, dãy trên/trái trước
        //  - khối: trên xuống dưới, trái sang phải
        internal static List<Lot> Order(List<Lot> lots)
        {
            int n = lots.Count;
            if (n <= 1) return new List<Lot>(lots);
            var pts = lots.Select(l => l.Pts).ToList();
            double tl = 0.02;
            var adj = CadGeom.AdjFromPts(pts, tl);
            if (adj.Count == 0) return OrderGrid(lots);
            var dims = pts.Select(p => G.DimsOfPts(p) ?? new Dims(0, 0, 0)).ToList();
            var comp = Catalog.Rows(n, dims, adj, out var side);
            var nb = Catalog.Neighbors(side);
            // khối = lô chung cạnh bất kỳ
            var par = Enumerable.Range(0, n).ToArray();
            int Find(int x) { while (par[x] != x) x = par[x] = par[par[x]]; return x; }
            foreach (var a in adj) if (a.Len >= 0.5) par[Find(a.I)] = Find(a.J);
            P2 C(int i) => lots[i].C;
            // hướng đọc: ngang/xiên -> trái sang phải ; đứng -> trên xuống dưới
            (double x, double y) Read(double dx, double dy)
            {
                double L = Math.Sqrt(dx * dx + dy * dy);
                if (L < 1e-9) return (1, 0);
                dx /= L; dy /= L;
                bool vert = Math.Abs(dx) < 0.5;
                if (vert ? dy > 0 : dx < 0) { dx = -dx; dy = -dy; }
                return (dx, dy);
            }
            // 1 dãy -> danh sách lô theo thứ tự đi dọc dãy
            List<int> Walk(List<int> row)
            {
                if (row.Count == 1) return row;
                var set = new HashSet<int>(row);
                List<int> Nb(int k) => nb.TryGetValue(k, out var l) ? l.Where(set.Contains).Distinct().ToList() : new List<int>();
                var ends = row.Where(i => Nb(i).Count <= 1).ToList();
                List<int> seq = null;
                if (ends.Count == 2 && row.All(i => Nb(i).Count <= 2))
                {
                    seq = new List<int> { ends[0] };
                    var seen = new HashSet<int> { ends[0] };
                    while (true)
                    {
                        var cand = Nb(seq[seq.Count - 1]).Where(k => !seen.Contains(k)).ToList();
                        if (cand.Count == 0) break;
                        int nx = cand[0];
                        seq.Add(nx); seen.Add(nx);
                    }
                    if (seq.Count != row.Count) seq = null;
                }
                if (seq == null)
                {
                    // dãy phân nhánh / vòng kín: xếp theo trục 2 lô xa nhau nhất
                    int a0 = row[0], b0 = row[0]; double best = -1;
                    foreach (var i in row) foreach (var j in row) { double d = G.Dist(C(i), C(j)); if (d > best) { best = d; a0 = i; b0 = j; } }
                    var u = Read(C(b0).X - C(a0).X, C(b0).Y - C(a0).Y);
                    return row.OrderBy(i => C(i).X * u.x + C(i).Y * u.y).ToList();
                }
                var r = Read(C(seq[seq.Count - 1]).X - C(seq[0]).X, C(seq[seq.Count - 1]).Y - C(seq[0]).Y);
                double p0 = C(seq[0]).X * r.x + C(seq[0]).Y * r.y, p1 = C(seq[seq.Count - 1]).X * r.x + C(seq[seq.Count - 1]).Y * r.y;
                if (p1 < p0) seq.Reverse();
                return seq;
            }
            var rows = Catalog.RowGroups(comp).Select(Walk).ToList();
            // lô góc / lô đầu dãy khác cỡ (bị tách thành dãy 1 lô) -> ghép vào đầu dãy mà nó chung cạnh với lô đầu / cuối
            var adjSet = new HashSet<(int, int)>(adj.Where(a => a.Len >= 0.5).Select(a => (a.I, a.J)));
            bool Touch(int i, int j) => adjSet.Contains((Math.Min(i, j), Math.Max(i, j)));
            foreach (var one in rows.Where(r => r.Count == 1).ToList())
            {
                int s1 = one[0];
                List<int> host = null; bool atEnd = false; double bestD = double.MaxValue;
                foreach (var rw in rows)
                {
                    if (rw.Count < 2) continue;
                    int f = rw[0], e = rw[rw.Count - 1];
                    double ux = C(e).X - C(f).X, uy = C(e).Y - C(f).Y;
                    double ps = C(s1).X * ux + C(s1).Y * uy, pf = C(f).X * ux + C(f).Y * uy, pe = C(e).X * ux + C(e).Y * uy;
                    if (Touch(s1, f) && ps < pf && G.Dist(C(s1), C(f)) < bestD) { host = rw; atEnd = false; bestD = G.Dist(C(s1), C(f)); }
                    if (Touch(s1, e) && ps > pe && G.Dist(C(s1), C(e)) < bestD) { host = rw; atEnd = true; bestD = G.Dist(C(s1), C(e)); }
                }
                if (host == null) continue;
                if (atEnd) host.Add(s1); else host.Insert(0, s1);
                rows.Remove(one);
            }
            // gom dãy theo khối
            var blocks = rows.GroupBy(rw => Find(rw[0])).Select(g => g.ToList()).ToList();
            P2 Mid(IEnumerable<int> ids) { var l = ids.ToList(); return new P2(l.Average(i => C(i).X), l.Average(i => C(i).Y)); }
            var res = new List<Lot>();
            var blk = blocks.Select(b =>
            {
                // hướng chính của khối = hướng dãy dài nhất ; dãy trong khối xếp theo pháp tuyến (trên / trái trước)
                var lg = b.OrderByDescending(rw => rw.Count).First();
                var d = lg.Count > 1 ? Read(C(lg[lg.Count - 1]).X - C(lg[0]).X, C(lg[lg.Count - 1]).Y - C(lg[0]).Y)
                                     : Read(Math.Cos(dims[lg[0]].Ang + Math.PI / 2), Math.Sin(dims[lg[0]].Ang + Math.PI / 2));
                var nrm = Read(-d.y, d.x);
                var ordered = b.OrderBy(rw => { var m = Mid(rw); return m.X * nrm.x + m.Y * nrm.y; }).ToList();
                var all = b.SelectMany(x => x).ToList();
                var bx = Box.Of(all.SelectMany(i => lots[i].Pts));
                return (rows: ordered, c: Mid(all), h: bx.MaxY - bx.MinY);
            }).ToList();
            // khối: theo băng ngang từ trên xuống, trong băng trái -> phải
            double band = 0.5 * blk.Select(b => b.h).OrderBy(v => v).ElementAt(blk.Count / 2);
            var srt = blk.OrderByDescending(b => b.c.Y).ToList();
            var bands = new List<List<(List<List<int>> rows, P2 c, double h)>>();
            foreach (var b in srt)
            {
                if (bands.Count == 0 || bands[bands.Count - 1][0].c.Y - b.c.Y > band) bands.Add(new List<(List<List<int>>, P2, double)>());
                bands[bands.Count - 1].Add(b);
            }
            foreach (var bd in bands)
                foreach (var b in bd.OrderBy(x => x.c.X))
                    foreach (var rw in b.rows)
                        res.AddRange(rw.Select(i => lots[i]));
            return res;
        }

        // lô rời nhau (không chung cạnh): theo hướng lưới lô, từng hàng, hàng trên/trái trước
        static List<Lot> OrderGrid(List<Lot> lots)
        {
            if (lots.Count <= 1) return new List<Lot>(lots);
            // hướng lưới lô: trung bình góc cạnh (mod 90°, trọng số chiều dài)
            double cx = 0, cy = 0;
            foreach (var l in lots)
                for (int i = 0; i < l.Pts.Count; i++)
                {
                    var a = l.Pts[i]; var b = l.Pts[(i + 1) % l.Pts.Count];
                    double dx = b.X - a.X, dy = b.Y - a.Y, len = Math.Sqrt(dx * dx + dy * dy);
                    if (len < 1e-9) continue;
                    double t = 4 * Math.Atan2(dy, dx);
                    cx += len * Math.Cos(t); cy += len * Math.Sin(t);
                }
            double th = Math.Atan2(cy, cx) / 4;
            if (Math.Abs(cx) + Math.Abs(cy) < 1e-9) th = 0;
            // trục hàng = theo mặt tiền (cạnh ngắn của lô); lô gần vuông -> trục tâm lô trải dài hơn
            double Ext(double ang)
            {
                double ux = Math.Cos(ang), uy = Math.Sin(ang);
                var e = lots.Select(l => { var k = l.Pts.Select(p => p.X * ux + p.Y * uy).ToList(); return k.Max() - k.Min(); }).OrderBy(v => v).ToList();
                return e[e.Count / 2];
            }
            double Spread(double ang)
            {
                double ux = Math.Cos(ang), uy = Math.Sin(ang);
                var pr = lots.Select(l => l.C.X * ux + l.C.Y * uy).ToList();
                return pr.Max() - pr.Min();
            }
            double ea = Ext(th), eb = Ext(th + Math.PI / 2);
            if (eb < ea * 0.87) th += Math.PI / 2;
            else if (!(ea < eb * 0.87) && Spread(th + Math.PI / 2) > Spread(th) * 1.05) th += Math.PI / 2;
            double Ux = Math.Cos(th), Uy = Math.Sin(th);
            bool vert = Math.Abs(Ux) < 0.3;
            if (vert) { if (Uy > 0) { Ux = -Ux; Uy = -Uy; } }      // dãy đứng: trên -> dưới
            else if (Ux < 0) { Ux = -Ux; Uy = -Uy; }                // dãy ngang/xiên: trái -> phải
            double Nx = -Uy, Ny = Ux;                               // pháp tuyến
            if (vert ? Nx < 0 : Ny < 0) { Nx = -Nx; Ny = -Ny; }
            // khóa hàng: ngang -> trên trước (giảm dần N), đứng -> trái trước (tăng dần N)
            double RowKey(P2 p) => vert ? p.X * Nx + p.Y * Ny : -(p.X * Nx + p.Y * Ny);
            double AlongKey(P2 p) => p.X * Ux + p.Y * Uy;
            var depth = lots.Select(l => { var k = l.Pts.Select(RowKey).ToList(); return k.Max() - k.Min(); }).OrderBy(v => v).ToList();
            double tol = depth[depth.Count / 2] * 0.5;
            var sorted = lots.OrderBy(l => RowKey(l.C)).ToList();
            var res = new List<Lot>();
            var row = new List<Lot>();
            double r0 = RowKey(sorted[0].C);
            foreach (var l in sorted)
            {
                if (RowKey(l.C) - r0 > tol) { res.AddRange(row.OrderBy(o => AlongKey(o.C))); row.Clear(); r0 = RowKey(l.C); }
                row.Add(l);
            }
            res.AddRange(row.OrderBy(o => AlongKey(o.C)));
            return res;
        }

        // click trong từng lô: lấy bo kín nhỏ nhất bao điểm click
        void ModeClick()
        {
            int n = 0, nZ = 0, nFree = 0;
            List<Zone> zones = null;
            while (true)
            {
                var pr = ed.GetPoint(new PromptPointOptions("\nClick BÊN TRONG lô cần bắn tem (Enter để kết thúc): ") { AllowNone = true });
                if (pr.Status != PromptStatus.OK) break;
                var p3 = pr.Value.TransformBy(ed.CurrentUserCoordinateSystem);
                var p = new P2(p3.X, p3.Y);
                using (var tr = db.TransactionManager.StartTransaction())
                {
                    var best = Smallest(tr, p, 0);
                    if (best == null) { Msg("[N2] Không tìm thấy bo lô kín bao điểm click."); tr.Commit(); continue; }
                    if (s.Skip && OldTems(tr).Any(q => best.Bx.Contains(q, 0) && G.Inside(q, best.Pts))) { Msg("[N2] Lô này đã có tem -> bỏ qua."); tr.Commit(); continue; }
                    if (zones == null) zones = LoadZones(tr, best.Area);
                    var z = ZoneOf(zones, best);
                    string nm;
                    if (z != null) { if (z.Ctr == start) nZ++; nm = ZName(z, z.Ctr++); }
                    else { nm = Name(counter++); nFree++; }
                    Insert(tr, best, nm, blkId, s.Scale, false);
                    Msg($"[N2] {nm}");
                    tr.Commit();
                    n++;
                }
            }
            Done(n, 0, 0, nZ, nFree);
        }

        // TEM TO: chọn bo khu -> tem to ở tâm khu, tên khu + diện tích khu
        void ModeBig()
        {
            int n = 0;
            string name = string.IsNullOrWhiteSpace(s.BigName) ? "N1" : s.BigName.Trim();
            while (true)
            {
                var peo = new PromptEntityOptions($"\nChọn BO KHU / DÃY cho tem to {name} (polyline kín / hatch, Enter kết thúc): ") { AllowNone = true };
                peo.SetRejectMessage("\nPhải chọn polyline kín / hatch.");
                foreach (var t in new[] { typeof(Polyline), typeof(Polyline2d), typeof(Polyline3d), typeof(Hatch) }) peo.AddAllowedClass(t, false);
                var pr = ed.GetEntity(peo);
                if (pr.Status != PromptStatus.OK) break;
                var ps = ed.GetString(new PromptStringOptions($"\nTên tem to <{name}>: ") { AllowSpaces = false });
                if (ps.Status == PromptStatus.Cancel) break;
                if (ps.Status == PromptStatus.OK && !string.IsNullOrWhiteSpace(ps.StringResult)) name = ps.StringResult.Trim();
                using (var tr = db.TransactionManager.StartTransaction())
                {
                    var z = ReadLot(tr, pr.ObjectId);
                    if (z == null) { Msg("[N2] Bo khu phải là polyline kín / hatch."); tr.Commit(); continue; }
                    Insert(tr, z, name, bigId, s.BigScale, true);
                    tr.Commit();
                }
                Msg($"[N2] Tem to {name}");
                n++;
                name = NextName(name);
            }
            if (n > 0) { s.BigName = name; SettingsStore.Save("n2", s); }
            Msg($"[N2] Đã bắn {n} tem to." + (n > 0 ? " Giờ chạy N2 chế độ QUÉT / CLICK để bắn tem nhỏ (tiền tố theo tem to)." : ""));
        }

        // N1 -> N2, A09 -> A10
        static string NextName(string nm)
        {
            int k = nm.Length;
            while (k > 0 && char.IsDigit(nm[k - 1])) k--;
            if (k == nm.Length) return nm;
            string d = nm.Substring(k);
            return nm.Substring(0, k) + (long.Parse(d) + 1).ToString().PadLeft(d.Length, '0');
        }

        // bo kín nhỏ nhất bao điểm p, diện tích > minArea
        Lot Smallest(Transaction tr, P2 p, double minArea, ObjectId? not = null)
        {
            Lot best = null;
            var space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForRead);
            var cls = new[] { typeof(Polyline), typeof(Polyline2d), typeof(Polyline3d), typeof(Hatch) }.Select(RXObject.GetClass).ToList();
            foreach (ObjectId id in space)
            {
                if (!cls.Contains(id.ObjectClass) || id == not) continue;
                var e = (Entity)tr.GetObject(id, OpenMode.ForRead);
                try { var ex = e.GeometricExtents; if (p.X < ex.MinPoint.X || p.X > ex.MaxPoint.X || p.Y < ex.MinPoint.Y || p.Y > ex.MaxPoint.Y) continue; }
                catch { continue; }
                var l = ReadLot(tr, id);
                if (l == null || l.Area <= minArea || !G.Inside(p, l.Pts)) continue;
                // nhỏ nhất; bằng nhau ưu tiên polyline
                if (best == null || l.Area < best.Area * 0.999 || (Math.Abs(l.Area - best.Area) <= best.Area * 0.001 && !(e is Hatch))) best = l;
            }
            return best;
        }

        void Done(int n, int nSkip, int nDup, int nZ, int nFree)
        {
            // KHÔNG tự đổi "từ số": lần sau vẫn bắt đầu đúng số người dùng nhập
            Msg($"[N2] Đã bắn tem {n} lô" + (nZ > 0 ? $" ({nZ} khu theo tem to" + (nFree > 0 ? $", {nFree} lô ngoài khu" : "") + ")" : "") +
                (nSkip > 0 ? $", bỏ qua {nSkip} lô đã có tem" : "") +
                (nDup > 0 ? $", {nDup} bo trùng nhau" : "") + (nFree > 0 ? $". Số cuối ngoài khu: {Name(counter - 1)}" : "."));
        }

        // tem to: đánh dấu XData, hoặc block khác block tem nhỏ, hoặc tỉ lệ lớn
        bool IsBig(BlockReference br, ObjectId bid)
        {
            if (Mark(br) != null) return true;
            if (bid == bigId && bigId != blkId) return true;
            return bid == bigId && s.BigScale > s.Scale * 1.2 && Math.Abs(br.ScaleFactors.X) >= s.BigScale * 0.8;
        }

        // XData tem to: handle bo khu ("" nếu không có)
        static string Mark(Entity e)
        {
            var rb = e.GetXDataForApplication(App);
            if (rb == null) return null;
            var v = rb.AsArray();
            return v.Length > 2 ? Convert.ToString(v[2].Value) : "";
        }

        // điểm chèn các tem nhỏ đã có (cùng block, không tính tem to)
        List<P2> OldTems(Transaction tr)
        {
            var res = new List<P2>();
            var space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForRead);
            var cls = RXObject.GetClass(typeof(BlockReference));
            foreach (ObjectId id in space)
            {
                if (id.ObjectClass != cls) continue;
                var br = (BlockReference)tr.GetObject(id, OpenMode.ForRead);
                var bid = br.IsDynamicBlock ? br.DynamicBlockTableRecord : br.BlockTableRecord;
                if (bid == blkId && !IsBig(br, bid)) res.Add(new P2(br.Position.X, br.Position.Y));
            }
            return res;
        }

        // các khu: tem to + bo khu (theo XData, không có thì bo kín nhỏ nhất bao tem to và lớn hơn lô)
        List<Zone> LoadZones(Transaction tr, double lotArea)
        {
            var res = new List<Zone>();
            if (!s.ByBig) return res;
            var space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForRead);
            var cls = RXObject.GetClass(typeof(BlockReference));
            foreach (ObjectId id in space)
            {
                if (id.ObjectClass != cls) continue;
                var br = (BlockReference)tr.GetObject(id, OpenMode.ForRead);
                var bid = br.IsDynamicBlock ? br.DynamicBlockTableRecord : br.BlockTableRecord;
                if (bid != bigId || !IsBig(br, bid)) continue;
                string nm = BigText(tr, br);
                if (string.IsNullOrWhiteSpace(nm)) continue;
                Lot zl = null;
                var h = Mark(br);
                if (!string.IsNullOrEmpty(h))
                    try
                    {
                        var zid = db.GetObjectId(false, new Handle(Convert.ToInt64(h, 16)), 0);
                        if (!zid.IsNull && !zid.IsErased) zl = ReadLot(tr, zid);
                    }
                    catch { }
                if (zl == null) zl = Smallest(tr, new P2(br.Position.X, br.Position.Y), lotArea * 1.5);
                if (zl != null) res.Add(new Zone { Name = nm.Trim(), L = zl, Ctr = start });
            }
            return res;
        }

        // lô thuộc khu nhỏ nhất bao tâm lô
        static Zone ZoneOf(List<Zone> zones, Lot l) =>
            zones.Where(z => z.L.Id != l.Id && z.L.Area > l.Area * 1.2 && z.L.Bx.Contains(l.C, 0) && G.Inside(l.C, z.L.Pts))
                 .OrderBy(z => z.L.Area).FirstOrDefault();

        string BigText(Transaction tr, BlockReference br)
        {
            var atts = br.AttributeCollection.Cast<ObjectId>().Select(a => tr.GetObject(a, OpenMode.ForRead) as AttributeReference).Where(a => a != null).ToList();
            if (atts.Count == 0) return null;
            AttributeReference a0 = !string.IsNullOrWhiteSpace(s.TagKh) ? atts.FirstOrDefault(a => string.Equals(a.Tag, s.TagKh.Trim(), StringComparison.OrdinalIgnoreCase)) : null;
            a0 = a0 ?? atts.FirstOrDefault(a => IsKh(a.Tag) && !IsDt(a.Tag)) ?? atts[0];
            return a0.TextString;
        }

        static bool IsKh(string t) { t = t.ToUpperInvariant(); return t.Contains("KY") || t.Contains("KH") || t.Contains("TEN") || t.Contains("NAME") || t == "LO"; }
        static bool IsDt(string t) { t = t.ToUpperInvariant(); return t.Contains("DT") || t.Contains("DIEN") || t.Contains("AREA") || t == "S"; }

        void RegApp(Transaction tr)
        {
            var rat = (RegAppTable)tr.GetObject(db.RegAppTableId, OpenMode.ForRead);
            if (rat.Has(App)) return;
            rat.UpgradeOpen();
            var r = new RegAppTableRecord { Name = App };
            rat.Add(r);
            tr.AddNewlyCreatedDBObject(r, true);
        }

        void Insert(Transaction tr, Lot l, string name, ObjectId bid, double scale, bool big)
        {
            var space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
            var btr = (BlockTableRecord)tr.GetObject(bid, OpenMode.ForRead);
            var ux = Vector3d.XAxis.TransformBy(ed.CurrentUserCoordinateSystem);
            var br = new BlockReference(new Point3d(l.C.X, l.C.Y, 0), bid) { ScaleFactors = new Scale3d(scale > 0 ? scale : 1), Rotation = Math.Atan2(ux.Y, ux.X) };
            br.SetDatabaseDefaults();
            space.AppendEntity(br);
            tr.AddNewlyCreatedDBObject(br, true);
            if (big)
            {
                RegApp(tr);
                br.XData = new ResultBuffer(new TypedValue((int)DxfCode.ExtendedDataRegAppName, App),
                    new TypedValue((int)DxfCode.ExtendedDataAsciiString, "BIG"),
                    new TypedValue((int)DxfCode.ExtendedDataAsciiString, l.Id.Handle.ToString()));
            }
            var atts = new List<AttributeReference>();
            foreach (ObjectId oid in btr)
            {
                if (!(tr.GetObject(oid, OpenMode.ForRead) is AttributeDefinition ad) || ad.Constant) continue;
                var ar = new AttributeReference();
                ar.SetAttributeFromBlock(ad, br.BlockTransform);
                ar.TextString = ad.TextString;
                br.AttributeCollection.AppendAttribute(ar);
                tr.AddNewlyCreatedDBObject(ar, true);
                atts.Add(ar);
            }
            if (atts.Count == 0) { Msg($"[N2] Block {btr.Name} không có Attribute nào!"); return; }
            AttributeReference Find(string tag, Func<string, bool> auto, int idx) =>
                !string.IsNullOrWhiteSpace(tag) ? atts.FirstOrDefault(a => string.Equals(a.Tag, tag.Trim(), StringComparison.OrdinalIgnoreCase))
                : atts.FirstOrDefault(a => auto(a.Tag)) ?? (idx < atts.Count ? atts[idx] : null);
            var aDt = Find(s.TagDt, IsDt, 1);
            var aKh = Find(s.TagKh, t => IsKh(t) && (aDt == null || t != aDt.Tag), 0);
            if (aKh != null && aKh != aDt) aKh.TextString = name;
            if (aDt != null)
            {
                // bỏ Field cũ (của tem chạy lần trước / có sẵn trong Attribute của block mẫu, vd định dạng 1 số lẻ):
                // không bỏ thì Field cũ vẫn tự tính lại theo số lẻ cũ
                if (aDt.HasFields) aDt.RemoveField();
                if (s.Link)
                {
                    var f = new Field($"%<\\AcObjProp Object(%<\\_ObjId {IdStr(l.Id)}>%).Area \\f \"{AreaFmt()}\">%");
                    aDt.SetField(f);
                    tr.AddNewlyCreatedDBObject(f, true);
                    try { f.Evaluate(); } catch { }
                }
                else aDt.TextString = FormKit.CommaNum(s.Ha ? l.Area / 10000 : l.Area, s.Dec);
            }
            if (!big && s.Md) { var aMd = FindMd(atts); if (aMd != null && aMd != aDt && aMd != aKh) { if (aMd.HasFields) aMd.RemoveField(); aMd.TextString = MdText(l.Area); } }
            foreach (var a in atts) try { a.AdjustAlignment(db); } catch { }
        }

        // ---------------- mật độ XD (QCVN 01:2021/BXD - nhà ở riêng lẻ) ----------------

        // MĐXD thuần tối đa theo diện tích lô (m2/căn), nội suy tuyến tính giữa các mốc
        static readonly double[,] MdTab = { { 90, 100 }, { 100, 90 }, { 200, 70 }, { 300, 60 }, { 500, 50 }, { 1000, 40 } };
        internal static double MdOf(double a)
        {
            int n = MdTab.GetLength(0);
            if (a <= MdTab[0, 0]) return MdTab[0, 1];
            if (a >= MdTab[n - 1, 0]) return MdTab[n - 1, 1];
            for (int i = 1; i < n; i++)
                if (a <= MdTab[i, 0])
                {
                    double a0 = MdTab[i - 1, 0], a1 = MdTab[i, 0], m0 = MdTab[i - 1, 1], m1 = MdTab[i, 1];
                    return m0 + (m1 - m0) * (a - a0) / (a1 - a0);
                }
            return MdTab[n - 1, 1];
        }
        string MdText(double areaM2) => FormKit.CommaNum(Math.Round(MdOf(areaM2), Math.Max(0, s.MdDec), MidpointRounding.AwayFromZero), s.MdDec);

        bool IsMdTag(string t)
        {
            if (!string.IsNullOrWhiteSpace(s.TagMd)) return string.Equals(t, s.TagMd.Trim(), StringComparison.OrdinalIgnoreCase);
            t = t.ToUpperInvariant(); return t == "MD" || t.Contains("MATDO") || t.Contains("MDXD");
        }
        AttributeReference FindMd(List<AttributeReference> atts) => atts.FirstOrDefault(a => IsMdTag(a.Tag));

        // block tem chưa có attribute mật độ -> thêm attribute ẩn (Invisible) vào block
        void EnsureMdDef(ObjectId bid)
        {
            using (var tr = db.TransactionManager.StartTransaction())
            {
                var btr = (BlockTableRecord)tr.GetObject(bid, OpenMode.ForRead);
                AttributeDefinition dt = null;
                foreach (ObjectId oid in btr)
                    if (tr.GetObject(oid, OpenMode.ForRead) is AttributeDefinition ad)
                    {
                        if (IsMdTag(ad.Tag)) { tr.Commit(); return; }
                        if (IsDt(ad.Tag)) dt = ad;
                    }
                string tag = string.IsNullOrWhiteSpace(s.TagMd) ? "MD" : s.TagMd.Trim();
                double h = dt != null ? dt.Height * 0.6 : 0.4;
                var p = dt != null ? (dt.Justify == AttachmentPoint.BaseLeft ? dt.Position : dt.AlignmentPoint) : Point3d.Origin;
                p = new Point3d(p.X, p.Y - (dt != null ? dt.Height : 0.6) * 1.2, 0);
                btr.UpgradeOpen();
                var md = new AttributeDefinition(p, "", tag, "Mật độ XD (%)", db.Textstyle)
                { Height = h, Invisible = true, Justify = AttachmentPoint.MiddleCenter, AlignmentPoint = p, Layer = "0" };
                btr.AppendEntity(md);
                tr.AddNewlyCreatedDBObject(md, true);
                tr.Commit();
                Msg($"[N2] Đã thêm attribute ẩn {tag} (mật độ XD) vào block {btr.Name}.");
            }
        }

        // số diện tích đang hiện trong attribute ("112,0" / "1.136,50" / "112 m2")
        static bool ParseArea(string txt, out double v)
        {
            v = 0;
            var c = new string((txt ?? "").Where(ch => char.IsDigit(ch) || ch == ',' || ch == '.' || ch == '-').ToArray()).Trim('.', ',');
            if (c.Length == 0) return false;
            int k = Math.Max(c.LastIndexOf(','), c.LastIndexOf('.'));
            if (k >= 0)
            {
                string intp = c.Substring(0, k).Replace(".", "").Replace(",", ""), frac = c.Substring(k + 1);
                // 1 dấu, đúng 3 số sau -> có thể là dấu nghìn: 1.136 -> 1136 (chỉ khi dấu là '.')
                if (c.IndexOfAny(new[] { ',', '.' }) == k && frac.Length == 3 && c[k] == '.') c = intp + frac;
                else c = intp + "." + frac;
            }
            return double.TryParse(c, NumberStyles.Float, CultureInfo.InvariantCulture, out v);
        }

        // Chế độ 4: tem đã có -> đọc diện tích, nội suy mật độ, ghi vào attribute ẩn
        void ModeMd(ObjectId[] preIds)
        {
            var ids = preIds;
            if (ids == null)
            {
                var r = ed.GetSelection(new PromptSelectionOptions { MessageForAdding = "\nQuét chọn các TEM LÔ cần nội suy mật độ: " },
                                        new SelectionFilter(new[] { new TypedValue((int)DxfCode.Start, "INSERT") }));
                if (r.Status != PromptStatus.OK) return;
                ids = r.Value.GetObjectIds();
            }
            int n = 0, nBad = 0;
            EnsureMdDef(blkId);
            using (var tr = db.TransactionManager.StartTransaction())
            {
                foreach (var id in ids)
                {
                    if (!(tr.GetObject(id, OpenMode.ForRead) is BlockReference br)) continue;
                    var bid = br.IsDynamicBlock ? br.DynamicBlockTableRecord : br.BlockTableRecord;
                    if (bid != blkId || IsBig(br, bid)) continue;
                    var atts = br.AttributeCollection.Cast<ObjectId>().Select(a => tr.GetObject(a, OpenMode.ForWrite) as AttributeReference).Where(a => a != null).ToList();
                    var aDt = !string.IsNullOrWhiteSpace(s.TagDt) ? atts.FirstOrDefault(a => string.Equals(a.Tag, s.TagDt.Trim(), StringComparison.OrdinalIgnoreCase))
                                                                  : atts.FirstOrDefault(a => IsDt(a.Tag)) ?? (atts.Count > 1 ? atts[1] : null);
                    if (aDt == null || !ParseArea(aDt.TextString, out var ar) || ar <= 0) { nBad++; continue; }
                    if (s.Ha) ar *= 10000;
                    var aMd = FindMd(atts);
                    if (aMd == null)
                    {
                        // tem cũ chưa có attribute MD -> thêm từ định nghĩa block
                        var btr = (BlockTableRecord)tr.GetObject(bid, OpenMode.ForRead);
                        var ad = btr.Cast<ObjectId>().Select(o => tr.GetObject(o, OpenMode.ForRead) as AttributeDefinition).FirstOrDefault(d => d != null && IsMdTag(d.Tag));
                        if (ad == null) { nBad++; continue; }
                        br.UpgradeOpen();
                        aMd = new AttributeReference();
                        aMd.SetAttributeFromBlock(ad, br.BlockTransform);
                        br.AttributeCollection.AppendAttribute(aMd);
                        tr.AddNewlyCreatedDBObject(aMd, true);
                    }
                    if (aMd.HasFields) aMd.RemoveField();
                    aMd.TextString = MdText(ar);
                    try { aMd.AdjustAlignment(db); } catch { }
                    n++;
                }
                tr.Commit();
            }
            Msg($"[N2] Đã ghi mật độ XD (QCVN 01:2021) cho {n} tem lô" + (nBad > 0 ? $", {nBad} tem không đọc được diện tích" : "") + ".");
        }
    }

    internal sealed class N2Form : Form
    {
        readonly N2Settings s;
        readonly ComboBox cMode, cBlk, cBig, cUnit;
        readonly TextBox tKh, tDt, tPre, tStart, tSuf, tDec, tSc, tBigSc, tBigName, tSep;
        readonly CheckBox cLink, cSkip, cByBig, cSepAuto, cMd;
        readonly TextBox tMd, tMdDec;
        public int PickWhich;   // 0 = chọn block tem nhỏ, 1 = block tem to

        public N2Form(N2Settings settings, int preCount)
        {
            s = settings;
            FormKit.Setup(this, "N2 - Bắn tem lô");
            var tip = new ToolTip { AutoPopDelay = 15000 };
            var root = new TableLayoutPanel { ColumnCount = 1, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink };

            // 1 dòng nhiều ô
            FlowLayoutPanel Line(TableLayoutPanel g) { var p = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 1, 0, 1) }; g.Controls.Add(p); g.SetColumnSpan(p, 2); return p; }
            void Lb(FlowLayoutPanel p, string text) => p.Controls.Add(new Label { Text = text, AutoSize = true, Margin = new Padding(3, 6, 0, 0), UseMnemonic = false });
            TextBox Tb(FlowLayoutPanel p, string text, string val, int w, string hint = null) { if (text != null) Lb(p, text); var x = new TextBox { Text = val ?? "", Width = w }; p.Controls.Add(x); if (hint != null) tip.SetToolTip(x, hint); return x; }
            CheckBox Ck(FlowLayoutPanel p, string text, bool val, string hint = null) { var c = new CheckBox { Text = text, Checked = val, AutoSize = true, Margin = new Padding(8, 4, 0, 0) }; p.Controls.Add(c); if (hint != null) tip.SetToolTip(c, hint); return c; }
            ComboBox Blk(FlowLayoutPanel p, string val, int which)
            {
                Lb(p, "Block");
                var cb = new ComboBox { DropDownStyle = ComboBoxStyle.DropDown, Width = 150, Text = val ?? "" };
                cb.Items.AddRange(TklForm.BlockNames().ToArray());
                var b = new Button { Text = "Chọn <", AutoSize = true, Margin = new Padding(2, 0, 0, 0) };
                b.Click += (o, e) => { Save(); PickWhich = which; DialogResult = DialogResult.Retry; };
                p.Controls.Add(cb); p.Controls.Add(b);
                return cb;
            }
            string Sc(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);

            var g0 = FormKit.Grid();
            cMode = FormKit.Combo(g0, null, new[] { "1. Quét bo lô -> tem lô", "2. Click trong lô -> tem lô",
                                                    "3. Tem to: chọn bo khu / dãy", "4. Mật độ: cập nhật cho tem đã có" }, s.Mode, 400);
            tip.SetToolTip(cMode, "1. Quét: đánh số theo hướng dãy lô (hàng trên trước, trái -> phải)\n3. Tem to: tên khu + diện tích khu\n4. Mật độ: quét tem đã có -> nội suy MĐXD vào attribute ẩn");
            root.Controls.Add(FormKit.Group("Chế độ", g0));

            var g1 = FormKit.Grid();
            var l1 = Line(g1); cBlk = Blk(l1, s.Block, 0); tSc = Tb(l1, "Tỉ lệ", Sc(s.Scale), 40);
            tip.SetToolTip(cBlk, "Chưa có block \"N2 TEM\" -> tự tạo tem tròn có wipeout (TEN + DT)");
            var l2 = Line(g1);
            const string hTag = "Để trống = tự nhận theo tên tag (TEN / DT / MD) hoặc attribute thứ 1 / thứ 2";
            tKh = Tb(l2, "Tag tên", s.TagKh, 55, hTag); tDt = Tb(l2, "Tag DT", s.TagDt, 55, hTag); tMd = Tb(l2, "Tag MĐ", s.TagMd, 45, "Tag mật độ XD (attribute ẩn)");
            var l3 = Line(g1);
            tPre = Tb(l3, "Tiền tố", s.Prefix, 55, "Dùng cho lô KHÔNG nằm trong khu có tem to"); tStart = Tb(l3, "Từ số", s.StartStr, 40, "Bắt đầu đúng số này (01 -> 01, 02...)"); tSuf = Tb(l3, "Hậu tố", s.Suffix, 40);
            root.Controls.Add(FormKit.Group("Tem lô", g1));

            var g3 = FormKit.Grid();
            var l4 = Line(g3); cBig = Blk(l4, s.BigBlock, 1); tBigSc = Tb(l4, "Tỉ lệ", Sc(s.BigScale), 40);
            var l5 = Line(g3);
            tBigName = Tb(l5, "Tên tiếp", s.BigName, 50, "Tên tem to tiếp theo, tự tăng: N1 -> N2...");
            cByBig = Ck(l5, "Tem lô theo tem to", s.ByBig, "Lô trong khu: tên tem to + nối + số (N1-01, N1-02...), mỗi khu đánh lại từ số đầu");
            tSep = Tb(l5, "Nối", s.Sep, 25, "Ký tự nối khi tem to không có dấu");
            cSepAuto = Ck(l5, "Theo dấu tem to", s.SepAuto, "LK-62 -> LK-62-01 ; LK.62 -> LK.62.01");
            root.Controls.Add(FormKit.Group("Tem to (khu / dãy)", g3));

            var g2 = FormKit.Grid();
            var l6 = Line(g2);
            Lb(l6, "Diện tích");
            cUnit = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 50 }; cUnit.Items.AddRange(new object[] { "m2", "ha" }); cUnit.SelectedIndex = s.Ha ? 1 : 0; l6.Controls.Add(cUnit);
            tDec = Tb(l6, "Số lẻ", s.Dec.ToString(), 30);
            cLink = Ck(l6, "Link bo lô", s.Link, "Diện tích là Field - sửa bo lô tự cập nhật");
            cSkip = Ck(l6, "Bỏ qua lô đã có tem", s.Skip);
            var l7 = Line(g2);
            cMd = Ck(l7, "Mật độ XD ẩn (QCVN 01:2021)", s.Md, "MĐXD tối đa nhà ở riêng lẻ, nội suy theo diện tích lô:\n<=90m2: 100% | 100: 90% | 200: 70% | 300: 60% | 500: 50% | >=1000: 40%\nGhi vào attribute ẩn; block chưa có thì tự thêm.");
            cMd.Margin = new Padding(3, 4, 0, 0);
            tMdDec = Tb(l7, "Số lẻ", s.MdDec.ToString(), 30);
            root.Controls.Add(FormKit.Group("Diện tích & mật độ", g2));

            var bottom = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Dock = DockStyle.Fill };
            bottom.Controls.Add(new Label
            {
                AutoSize = true, ForeColor = Theme.Accent, Anchor = AnchorStyles.Left,
                Text = preCount > 0 ? $"Đang chọn sẵn {preCount} đối tượng." : ""
            });
            bottom.Controls.Add(FormKit.OkCancel(this, Save));
            root.Controls.Add(bottom);
            Controls.Add(root);
            Theme.Apply(this);
        }
        void Save()
        {
            s.Mode = cMode.SelectedIndex;
            s.Block = cBlk.Text.Trim();
            s.BigBlock = cBig.Text.Trim();
            s.TagKh = tKh.Text.Trim();
            s.TagDt = tDt.Text.Trim();
            double sc = FormKit.Num(tSc, s.Scale); if (sc > 0) s.Scale = sc;
            double bs = FormKit.Num(tBigSc, s.BigScale); if (bs > 0) s.BigScale = bs;
            s.BigName = tBigName.Text.Trim();
            s.ByBig = cByBig.Checked;
            s.Sep = tSep.Text;
            s.SepAuto = cSepAuto.Checked;
            s.Prefix = tPre.Text; s.StartStr = tStart.Text.Trim(); s.Suffix = tSuf.Text;
            s.Ha = cUnit.SelectedIndex == 1;
            if (int.TryParse(tDec.Text.Trim(), out var d) && d >= 0 && d <= 6) s.Dec = d;
            s.Link = cLink.Checked;
            s.Skip = cSkip.Checked;
            s.Md = cMd.Checked;
            s.TagMd = tMd.Text.Trim();
            if (int.TryParse(tMdDec.Text.Trim(), out var md) && md >= 0 && md <= 4) s.MdDec = md;
        }
    }
}

