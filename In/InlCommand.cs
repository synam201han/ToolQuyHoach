using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.PlottingServices;
using Autodesk.AutoCAD.Runtime;
using ToolQuyHoach.Common;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Application;

[assembly: CommandClass(typeof(ToolQuyHoach.In.InlCommand))]

namespace ToolQuyHoach.In
{
    // Cài đặt lệnh INL (lưu %APPDATA%\ToolQuyHoach\inl.xml)
    public class InlSettings
    {
        public string Device = "DWG To PDF.pc3";
        public string Media = "";          // tên khổ giấy chuẩn (canonical)
        public int Rot = 0;                // 0 tự động theo khung ; 1 ngang (0°) ; 2 xoay 90°
        public string Ctb = "monochrome.ctb";
        public string OutDir = "";         // trống = thư mục file DWG
        public bool ByBlock = true;        // khung = block
        public bool ByPline = false;       // khung = polyline kín theo layer
        public string Names = "";          // tên block / layer khung, cách nhau dấu phẩy, nhận * ?
        public int Order = 1;              // 0 theo thứ tự chọn ; 1 trái->phải, trên->dưới ; 2 trên->dưới, trái->phải ; 3 tự động nối tiếp
        public bool Center = true;
        public bool Fit = true;
        public bool Merge = false;         // gộp thành 1 file PDF (Ghostscript)
        public bool KeepParts = false;     // gộp: giữ lại file từng trang (tắt = xóa file từng trang sau khi gộp)
        public bool OpenDir = false;
        public double Offset = 0;          // nới (+) / thu (-) khung in, đơn vị bản vẽ
        public int Scope = 0;              // 0 quét vùng ; 1 toàn bộ (không gian hiện hành) ; 2 các layout chọn
        public List<string> Layouts = new List<string>();
        public string Gs = "";             // đường dẫn gswin64c.exe (trống = tự tìm)
        public bool NoShx = true;          // tạm tắt PDFSHX khi in (PDF nhẹ, in nhanh)
        public int Nen = 0;                // nén PDF bằng Ghostscript: 0 không ; 1 vừa (ảnh 300dpi) ; 2 mạnh (ảnh 150dpi)
    }

    // INL: in hàng loạt theo khung tên (block / polyline kín), mỗi khung 1 file / 1 trang; gộp PDF bằng Ghostscript
    public class InlCommand
    {
        sealed class Job { public Extents2d? Win; public double W, H; public P Ctr; public string Tag; }
        struct P { public double X, Y; public P(double x, double y) { X = x; Y = y; } }

        [CommandMethod("INL", CommandFlags.Modal)]
        public void Inl()
        {
            var doc = AcApp.DocumentManager.MdiActiveDocument;
            var db = doc.Database;
            var ed = doc.Editor;
            var s = SettingsStore.Load<InlSettings>("inl");
            if (s.Layouts == null) s.Layouts = new List<string>();

            while (true)
            {
                DialogResult r;
                using (var f = new InlForm(s, LayoutNames(db))) r = AcApp.ShowModalDialog(f);
                SettingsStore.Save("inl", s);
                if (r == DialogResult.Cancel) return;
                if (r == DialogResult.OK) break;
                // "Pick": lấy tên block / layer polyline khung
                var peo = new PromptEntityOptions("\nPick 1 khung tên (Block hoặc Polyline): ");
                peo.SetRejectMessage("\nPhải chọn Block hoặc Polyline.");
                peo.AddAllowedClass(typeof(BlockReference), false);
                peo.AddAllowedClass(typeof(Polyline), false);
                var pr = ed.GetEntity(peo);
                if (pr.Status != PromptStatus.OK) continue;
                using (var tr = db.TransactionManager.StartTransaction())
                {
                    var e = (Entity)tr.GetObject(pr.ObjectId, OpenMode.ForRead);
                    string nm;
                    if (e is BlockReference br) { nm = BlkName(tr, br); s.ByBlock = true; }
                    else { nm = e.Layer; s.ByPline = true; }
                    var list = SplitNames(s.Names);
                    if (!list.Any(x => string.Equals(x, nm, StringComparison.OrdinalIgnoreCase))) list.Add(nm);
                    s.Names = string.Join(",", list);
                    tr.Commit();
                    ed.WriteMessage($"\n>> Khung: {nm}");
                }
            }

            object bg = null;
            try
            {
                bg = AcApp.GetSystemVariable("BACKGROUNDPLOT");
                AcApp.SetSystemVariable("BACKGROUNDPLOT", (short)0);
            }
            catch { }
            try { Run(doc, s); }
            catch (System.Exception ex) { ed.WriteMessage("\n[INL] Lỗi: " + ex.Message); }
            finally { try { if (bg != null) AcApp.SetSystemVariable("BACKGROUNDPLOT", bg); } catch { } }
        }

        internal static List<string> LayoutNames(Database db)
        {
            var res = new List<(string n, int o)>();
            using (var tr = db.TransactionManager.StartTransaction())
            {
                var dict = (DBDictionary)tr.GetObject(db.LayoutDictionaryId, OpenMode.ForRead);
                foreach (DBDictionaryEntry de in dict)
                {
                    var l = (Layout)tr.GetObject(de.Value, OpenMode.ForRead);
                    res.Add((l.LayoutName, l.TabOrder));
                }
                tr.Commit();
            }
            return res.OrderBy(x => x.o).Select(x => x.n).ToList();
        }

        static string BlkName(Transaction tr, BlockReference br)
        {
            var id = br.IsDynamicBlock ? br.DynamicBlockTableRecord : br.BlockTableRecord;
            return ((BlockTableRecord)tr.GetObject(id, OpenMode.ForRead)).Name;
        }

        static List<string> SplitNames(string s) =>
            (s ?? "").Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim()).Where(x => x != "").ToList();

        static Regex Wild(IEnumerable<string> names) =>
            new Regex("^(" + string.Join("|", names.Select(n => Regex.Escape(n).Replace(@"\*", ".*").Replace(@"\?", "."))) + ")$", RegexOptions.IgnoreCase);

        static void Run(Autodesk.AutoCAD.ApplicationServices.Document doc, InlSettings s)
        {
            var db = doc.Database;
            var ed = doc.Editor;
            var names = SplitNames(s.Names);
            if ((s.ByBlock || s.ByPline) && names.Count == 0) { ed.WriteMessage("\n[INL] Chưa nhập tên Block / Layer khung."); return; }
            if (!s.ByBlock && !s.ByPline) { ed.WriteMessage("\n[INL] Chưa chọn loại khung (Block Name / Polyline Layer)."); return; }
            var rx = Wild(names);

            string dwg = Path.GetFileNameWithoutExtension(doc.Name);
            // giờ-phút lúc bấm in, gắn cuối tên file (vd BanVe_01_14h35.pdf) -> không lưu đè bản in trước
            string stamp = "_" + DateTime.Now.ToString("HH'h'mm");
            string outDir = s.OutDir?.Trim() ?? "";
            if (outDir == "")
            {
                try { outDir = Path.GetDirectoryName(db.Filename); } catch { outDir = ""; }
                if (string.IsNullOrEmpty(outDir) || !Path.IsPathRooted(outDir) || db.Filename.EndsWith(".dwt", StringComparison.OrdinalIgnoreCase))
                    outDir = Environment.GetFolderPath(Environment.SpecialFolder.Desktop);
            }
            Directory.CreateDirectory(outDir);

            string dev = s.Device ?? "";
            string ext = DevExt(dev);
            bool toFile = ext != null;
            bool merge = s.Merge && ext == ".pdf";
            bool keep = merge && s.KeepParts;

            var lm = LayoutManager.Current;
            string oldLay = lm.CurrentLayout;

            // danh sách layout cần in
            var lays = new List<string>();
            if (s.Scope == 2)
            {
                var all = LayoutNames(db);
                lays = all.Where(n => s.Layouts.Any(x => string.Equals(x, n, StringComparison.OrdinalIgnoreCase))).ToList();
                if (lays.Count == 0) { ed.WriteMessage("\n[INL] Chưa tích layout nào."); return; }
            }
            else
            {
                // đang ở khung nhìn model trong layout -> về paper
                if (!db.TileMode && Convert.ToInt32(AcApp.GetSystemVariable("CVPORT")) != 1) ed.SwitchToPaperSpace();
                lays.Add(oldLay);
            }

            // đối tượng có thể là khung: chỉ lọc INSERT / LWPOLYLINE (không mở từng đối tượng của cả bản vẽ)
            var flt = new SelectionFilter(new[] { new TypedValue((int)DxfCode.Start, (s.ByBlock ? "INSERT" : "") + (s.ByBlock && s.ByPline ? "," : "") + (s.ByPline ? "LWPOLYLINE" : "")) });
            ObjectId[] picked;
            if (s.Scope == 0)
            {
                var res = ed.GetSelection(new PromptSelectionOptions { MessageForAdding = "\nQuét chọn vùng có các khung in: " }, flt);
                if (res.Status != PromptStatus.OK) { ed.WriteMessage("\nĐã hủy."); return; }
                picked = res.Value.GetObjectIds();
            }
            else
            {
                var res = ed.SelectAll(flt);
                picked = res.Status == PromptStatus.OK ? res.Value.GetObjectIds() : new ObjectId[0];
            }

            int multi = lays.Count;
            // 1. gom các trang cần in (layout, khung, tên file)
            var pages = new List<(ObjectId lay, string lname, Job job, string name)>();
            try
            {
                foreach (var lname in lays)
                {
                    if (lm.CurrentLayout != lname) lm.CurrentLayout = lname;
                    using (var tr = db.TransactionManager.StartTransaction())
                    {
                        var lay = (Layout)tr.GetObject(lm.GetLayoutId(lname), OpenMode.ForRead);
                        var btr = (BlockTableRecord)tr.GetObject(lay.BlockTableRecordId, OpenMode.ForRead);
                        Matrix3d toDcs = Matrix3d.Identity;
                        if (lay.ModelType)
                        {
                            var v = ed.GetCurrentView();
                            toDcs = (Matrix3d.Rotation(-v.ViewTwist, v.ViewDirection, v.Target) *
                                     Matrix3d.Displacement(v.Target - Point3d.Origin) *
                                     Matrix3d.PlaneToWorld(v.ViewDirection)).Inverse();
                        }
                        var jobs = new List<Job>();
                        foreach (var id in picked)
                        {
                            var e = tr.GetObject(id, OpenMode.ForRead) as Entity;
                            if (e == null || e.OwnerId != btr.ObjectId) continue;
                            bool ok = false;
                            if (s.ByBlock && e is BlockReference br) ok = rx.IsMatch(BlkName(tr, br));
                            else if (s.ByPline && e is Polyline pl) ok = pl.Closed || pl.NumberOfVertices > 2 && pl.StartPoint.DistanceTo(pl.EndPoint) < 1e-6 ? rx.IsMatch(pl.Layer) : false;
                            if (!ok) continue;
                            Extents3d ex;
                            try { ex = e is BlockReference b2 ? FrameExt(tr, b2) : e.GeometricExtents; } catch { continue; }
                            double x0 = double.MaxValue, y0 = double.MaxValue, x1 = double.MinValue, y1 = double.MinValue;
                            foreach (var c in new[] { ex.MinPoint, new Point3d(ex.MaxPoint.X, ex.MinPoint.Y, ex.MinPoint.Z), ex.MaxPoint, new Point3d(ex.MinPoint.X, ex.MaxPoint.Y, ex.MinPoint.Z) })
                            {
                                var q = c.TransformBy(toDcs);
                                x0 = Math.Min(x0, q.X); y0 = Math.Min(y0, q.Y); x1 = Math.Max(x1, q.X); y1 = Math.Max(y1, q.Y);
                            }
                            double o = s.Offset;
                            x0 -= o; y0 -= o; x1 += o; y1 += o;
                            if (x1 - x0 < 1e-6 || y1 - y0 < 1e-6) continue;
                            double tol = 1e-3 * Math.Max(x1 - x0, y1 - y0);
                            // khung trùng (vẽ chồng) -> 1 lần
                            if (jobs.Any(j => Math.Abs(j.Win.Value.MinPoint.X - x0) < tol && Math.Abs(j.Win.Value.MinPoint.Y - y0) < tol &&
                                              Math.Abs(j.Win.Value.MaxPoint.X - x1) < tol && Math.Abs(j.Win.Value.MaxPoint.Y - y1) < tol)) continue;
                            jobs.Add(new Job { Win = new Extents2d(x0, y0, x1, y1), W = x1 - x0, H = y1 - y0, Ctr = new P((x0 + x1) / 2, (y0 + y1) / 2) });
                        }
                        jobs = Sort(jobs, s.Order);
                        if (jobs.Count == 0)
                        {
                            if (s.Scope == 2 && !lay.ModelType)
                            {
                                // layout không có khung -> in cả layout
                                var lim = lay.Limits;
                                jobs.Add(new Job { Win = null, W = lim.MaxPoint.X - lim.MinPoint.X, H = lim.MaxPoint.Y - lim.MinPoint.Y });
                            }
                            else { ed.WriteMessage($"\n[INL] {lname}: không tìm thấy khung nào."); continue; }
                        }

                        string baseName = Safe(multi > 1 || s.Scope == 2 ? dwg + "_" + lname : dwg);
                        for (int i = 0; i < jobs.Count; i++)
                            pages.Add((lay.ObjectId, lname, jobs[i],
                                       (jobs.Count > 1 ? baseName + "_" + (i + 1).ToString(jobs.Count >= 100 ? "000" : "00") : baseName) + stamp));
                        tr.Commit();
                    }
                }
            }
            finally
            {
                try { if (lm.CurrentLayout != oldLay) lm.CurrentLayout = oldLay; } catch { }
            }
            if (pages.Count == 0) return;

            // 2. in: tạm tắt PDFSHX (chữ SHX thành ghi chú trong PDF -> file nặng, in chậm)
            object shx = null;
            if (s.NoShx && ext == ".pdf")
                try { shx = AcApp.GetSystemVariable("PDFSHX"); AcApp.SetSystemVariable("PDFSHX", (short)0); } catch { shx = null; }
            var r = new Rpt { ToFile = toFile, Pages = pages.Count, Dev = dev, OutDir = outDir, OpenDir = s.OpenDir, Sw = Stopwatch.StartNew() };
            List<string> parts = null;
            string workDir = null, final = null;
            try
            {
                if (merge && Ghost.Find(s.Gs) == null)
                {
                    ed.WriteMessage("\n[INL] Không tìm thấy Ghostscript -> không gộp được, in từng trang vào thư mục lưu.");
                    r.NoGs = true;
                    merge = false;
                }
                if (merge)
                {
                    // gộp: in từng trang (1 phiên in) vào thư mục tạm, tên số không dấu (Ghostscript đọc thẳng, khỏi chép)
                    // rồi gộp chạy nền -> file Merge_<tên DWG>.pdf
                    final = Uniq(Path.Combine(outDir, "Merge_" + Safe(dwg) + stamp + ".pdf"));
                    workDir = Path.Combine(Path.GetTempPath(), "TQH_INL_" + Guid.NewGuid().ToString("N").Substring(0, 8));
                    Directory.CreateDirectory(workDir);
                    parts = PlotEach(doc, s, pages, workDir, ext, toFile, ref r.NErr, ref r.Cancel, true);
                }
                else
                {
                    r.Files = PlotEach(doc, s, pages, outDir, ext, toFile, ref r.NErr, ref r.Cancel);
                    if (s.Nen > 0 && ext == ".pdf" && !r.NoGs)
                        foreach (var f in r.Files)
                        {
                            var tmp = f + ".nen.pdf";
                            if (Ghost.Merge(s.Gs, new[] { f }, tmp, s.Nen) == null)
                                try { File.Delete(f); File.Move(tmp, f); } catch { }
                        }
                }
            }
            finally
            {
                if (shx != null) try { AcApp.SetSystemVariable("PDFSHX", shx); } catch { }
                ClearPs();
            }

            if (parts != null && parts.Count > 0)
            {
                r.NParts = parts.Count;
                ed.WriteMessage($"\n[INL] Đã in {parts.Count} trang ({r.Sw.Elapsed.TotalSeconds:0} giây). Đang gộp PDF chạy nền, cứ làm việc tiếp, gộp xong sẽ báo.");
                MergeBg(r, s, parts, final, workDir, keep, pages.Select(p => p.name + ext).ToList());
                return;
            }
            if (workDir != null) try { Directory.Delete(workDir, true); } catch { }
            Report(r);
        }

        // kết quả 1 lượt in, để báo khi in / gộp xong
        sealed class Rpt
        {
            public bool ToFile, Cancel, Merged, NoGs, OpenDir;
            public int Pages, NParts, NErr, NKept;
            public string Dev, OutDir, MergeErr;
            public List<string> Files = new List<string>();
            public Stopwatch Sw;
        }

        // Gộp PDF bằng Ghostscript ở luồng nền (AutoCAD không bị đơ), xong quay về luồng chính để báo
        static void MergeBg(Rpt r, InlSettings s, List<string> parts, string final, string workDir, bool keep, List<string> names)
        {
            var ui = new Control();
            _ = ui.Handle;      // tạo cửa sổ trên luồng chính -> BeginInvoke chạy lại trên luồng chính
            string gs = s.Gs;
            int nen = s.Nen;
            Task.Run(() =>
            {
                try
                {
                    r.MergeErr = Ghost.Merge(gs, parts, final, nen);
                    if (r.MergeErr == null) { r.Merged = true; r.Files.Add(final); }
                    // giữ file từng trang / gộp lỗi -> chuyển file từng trang ra thư mục lưu, đặt lại tên thật
                    if (keep || r.MergeErr != null)
                        foreach (var f in parts)
                            try
                            {
                                int i = int.Parse(Path.GetFileNameWithoutExtension(f)) - 1;
                                var t = Uniq(Path.Combine(r.OutDir, names[i]));
                                File.Move(f, t);
                                if (r.MergeErr != null) r.Files.Add(t); else r.NKept++;
                            }
                            catch { }
                }
                catch (System.Exception ex) { r.MergeErr = ex.Message; }
                finally { try { Directory.Delete(workDir, true); } catch { } }
                try { ui.BeginInvoke((Action)(() => { try { Report(r); } finally { ui.Dispose(); } })); } catch { }
            });
        }

        // Báo kết quả: dòng lệnh + hộp thoại (hỏi mở thư mục)
        static void Report(Rpt r)
        {
            var ed = AcApp.DocumentManager.MdiActiveDocument?.Editor;
            void W(string t) { try { ed?.WriteMessage(t); } catch { } }
            double sec = r.Sw.Elapsed.TotalSeconds;
            string tm = $" ({sec:0} giây)";
            if (r.Merged) W($"\n[INL] Đã gộp {r.NParts} trang -> {r.Files[0]}" + tm + (r.NKept > 0 ? $"\n      Giữ {r.NKept} file từng trang trong {r.OutDir}" : ""));
            else if (r.MergeErr != null) W($"\n[INL] Không gộp được PDF: {r.MergeErr}\n      Đã lưu {r.Files.Count} file lẻ vào {r.OutDir}");
            else if (r.ToFile) W($"\n[INL] Đã in {r.Files.Count} file vào {r.OutDir}" + tm);
            else W("\n[INL] Đã gửi lệnh in tới máy in.");
            if (r.NErr > 0) W($"\n[INL] {r.NErr} khung in lỗi.");

            var msg = new StringBuilder(r.Cancel ? "ĐÃ DỪNG IN giữa chừng.\n\n" : "ĐÃ IN XONG!\n\n");
            if (!r.ToFile) msg.Append($"Đã gửi {r.Pages} bản vẽ tới máy in:\n{r.Dev}\n");
            else if (r.Merged)
            {
                msg.Append($"{r.NParts} trang -> 1 file PDF:\n{r.Files[0]}\n");
                if (r.NKept > 0) msg.Append($"Giữ thêm {r.NKept} file từng trang cùng thư mục.\n");
            }
            else
            {
                msg.Append($"{r.Files.Count} file -> thư mục:\n{r.OutDir}\n");
                if (r.NoGs) msg.Append("CHƯA GỘP: máy không có Ghostscript (cài Ghostscript hoặc chỉ đường dẫn gswin64c.exe ở mục 4).\n");
                if (r.MergeErr != null) msg.Append("CHƯA GỘP: " + r.MergeErr + "\n");
            }
            if (r.ToFile && r.Files.Count > 0)
            {
                long size = r.Files.Where(File.Exists).Sum(f => new FileInfo(f).Length);
                msg.Append($"Dung lượng: {(size >= 1 << 20 ? (size / 1048576.0).ToString("0.0") + " MB" : (size / 1024.0).ToString("0") + " KB")}\n");
            }
            msg.Append($"Thời gian: {sec:0} giây");
            if (r.NErr > 0) msg.Append($"\n\n{r.NErr} khung in bị lỗi (xem dòng lệnh).");
            string sel = r.Merged ? r.Files[0] : null;
            if (r.ToFile && r.Files.Count > 0 && !r.OpenDir)
            {
                msg.Append("\n\nMở thư mục chứa file?");
                if (MessageBox.Show(msg.ToString(), "INL - In hàng loạt", MessageBoxButtons.YesNo, MessageBoxIcon.Information) == DialogResult.Yes)
                    OpenFolder(sel, r.OutDir);
            }
            else
            {
                MessageBox.Show(msg.ToString(), "INL - In hàng loạt", MessageBoxButtons.OK, r.NErr > 0 ? MessageBoxIcon.Warning : MessageBoxIcon.Information);
                if (r.OpenDir && r.ToFile && r.Files.Count > 0) OpenFolder(sel, r.OutDir);
            }
        }

        static void OpenFolder(string file, string dir)
        {
            try
            {
                if (file != null && File.Exists(file)) Process.Start("explorer.exe", "/select,\"" + file + "\"");
                else Process.Start("explorer.exe", "\"" + dir + "\"");
            }
            catch { }
        }

        // Khung block: bỏ attribute / chữ ra ngoài -> lấy khung bao của nét trong block (nếu đọc được)
        static Extents3d FrameExt(Transaction tr, BlockReference br)
        {
            var def = (BlockTableRecord)tr.GetObject(br.BlockTableRecord, OpenMode.ForRead);
            Extents3d? ex = null;
            foreach (ObjectId id in def)
            {
                var e = tr.GetObject(id, OpenMode.ForRead) as Entity;
                if (e == null || e is AttributeDefinition || e is DBText || e is MText) continue;
                try { var x = e.GeometricExtents; if (ex.HasValue) { var a = ex.Value; a.AddExtents(x); ex = a; } else ex = x; } catch { }
            }
            if (!ex.HasValue) return br.GeometricExtents;
            var t = br.BlockTransform;
            var mn = ex.Value.MinPoint; var mx = ex.Value.MaxPoint;
            var res = new Extents3d();
            foreach (var c in new[] { mn, new Point3d(mx.X, mn.Y, 0), mx, new Point3d(mn.X, mx.Y, 0) })
                res.AddPoint(c.TransformBy(t));
            return res;
        }

        static List<Job> Sort(List<Job> jobs, int order)
        {
            if (order == 0 || jobs.Count < 2) return jobs;
            if (order == 3) return Chain(jobs);
            var hs = jobs.Select(j => order == 1 ? j.H : j.W).OrderBy(x => x).ToList();
            double tol = hs[hs.Count / 2] * 0.5;
            var res = new List<Job>();
            if (order == 1)
            {
                // hàng: trên -> dưới ; trong hàng: trái -> phải
                foreach (var j in jobs.OrderByDescending(j => j.Ctr.Y))
                {
                    if (res.Count > 0 && Math.Abs(res[res.Count - 1].Ctr.Y - j.Ctr.Y) <= tol) j.Tag = res[res.Count - 1].Tag;
                    else j.Tag = res.Count.ToString();
                    res.Add(j);
                }
                var rows = res.GroupBy(j => j.Tag).ToList();
                return rows.SelectMany(g => g.OrderBy(j => j.Ctr.X)).ToList();
            }
            foreach (var j in jobs.OrderBy(j => j.Ctr.X))
            {
                if (res.Count > 0 && Math.Abs(res[res.Count - 1].Ctr.X - j.Ctr.X) <= tol) j.Tag = res[res.Count - 1].Tag;
                else j.Tag = res.Count.ToString();
                res.Add(j);
            }
            return res.GroupBy(j => j.Tag).SelectMany(g => g.OrderByDescending(j => j.Ctr.Y)).ToList();
        }

        // Tự động nối tiếp: khung chạm / sát nhau là kề nhau; đi theo chuỗi kề từ khung đầu mút trên-trái,
        // hết đường thì nhảy sang khung gần nhất còn lại (ưu tiên khung đầu mút)
        static List<Job> Chain(List<Job> jobs)
        {
            int n = jobs.Count;
            var dims = jobs.SelectMany(j => new[] { j.W, j.H }).OrderBy(x => x).ToList();
            double gap = dims[dims.Count / 2] * 0.05;
            var nb = new List<int>[n];
            for (int i = 0; i < n; i++) nb[i] = new List<int>();
            for (int i = 0; i < n; i++)
                for (int k = i + 1; k < n; k++)
                {
                    var a = jobs[i].Win.Value; var b = jobs[k].Win.Value;
                    double ox = Math.Min(a.MaxPoint.X, b.MaxPoint.X) - Math.Max(a.MinPoint.X, b.MinPoint.X);
                    double oy = Math.Min(a.MaxPoint.Y, b.MaxPoint.Y) - Math.Max(a.MinPoint.Y, b.MinPoint.Y);
                    // chung 1 cạnh (đủ dài) và sát nhau
                    double sx = Math.Min(jobs[i].W, jobs[k].W), sy = Math.Min(jobs[i].H, jobs[k].H);
                    bool side = ox >= -gap && oy > 0.3 * sy || oy >= -gap && ox > 0.3 * sx;
                    if (side) { nb[i].Add(k); nb[k].Add(i); }
                }
            double D(int i, int k) => Math.Sqrt(Math.Pow(jobs[i].Ctr.X - jobs[k].Ctr.X, 2) + Math.Pow(jobs[i].Ctr.Y - jobs[k].Ctr.Y, 2));
            var used = new bool[n];
            int Free(int i) => nb[i].Count(k => !used[k]);
            // điểm trên-trái của cả cụm: khung đầu mút (ít kề nhất) gần góc trên-trái nhất
            double x0 = jobs.Min(j => j.Win.Value.MinPoint.X), y1 = jobs.Max(j => j.Win.Value.MaxPoint.Y);
            double TL(int i) => Math.Abs(jobs[i].Ctr.X - x0) + Math.Abs(y1 - jobs[i].Ctr.Y);
            int cur = Enumerable.Range(0, n).OrderBy(i => Math.Min(nb[i].Count, 2)).ThenBy(TL).First();
            var res = new List<Job>();
            while (true)
            {
                used[cur] = true;
                res.Add(jobs[cur]);
                if (res.Count == n) break;
                var nx = nb[cur].Where(k => !used[k]).ToList();
                int c0 = cur;
                if (nx.Count > 0)
                    // rẽ: ưu tiên khung kề ít đường đi tiếp (đi men theo mép), rồi gần nhất
                    cur = nx.OrderBy(k => Free(k)).ThenBy(k => D(c0, k)).First();
                else
                    cur = Enumerable.Range(0, n).Where(k => !used[k])
                                    .OrderBy(k => Free(k) <= 1 ? 0 : 1).ThenBy(k => D(c0, k)).First();
            }
            return res;
        }

        // In từng trang ra từng file
        static List<string> PlotEach(Autodesk.AutoCAD.ApplicationServices.Document doc, InlSettings s,
                                     List<(ObjectId lay, string lname, Job job, string name)> pages,
                                     string dir, string ext, bool toFile, ref int nErr, ref bool cancel, bool num = false)
        {
            using (var pr = new Prog(pages.Count, "INL - Đang in " + pages.Count + " bản vẽ"))
                return PlotEachCore(doc, s, pages, dir, ext, toFile, ref nErr, ref cancel, pr, num);
        }

        // tên file trang thứ i: num = tên số 0001.pdf (thư mục tạm), ngược lại tên thật, không ghi đè
        static string PageFile(string dir, string name, string ext, int i, bool num) =>
            num ? Path.Combine(dir, (i + 1).ToString("0000") + ext) : Uniq(Path.Combine(dir, name + ext));

        static List<string> PlotEachCore(Autodesk.AutoCAD.ApplicationServices.Document doc, InlSettings s,
                                     List<(ObjectId lay, string lname, Job job, string name)> pages,
                                     string dir, string ext, bool toFile, ref int nErr, ref bool cancel, Prog pr, bool num)
        {
            var ed = doc.Editor;
            var lm = LayoutManager.Current;
            string oldLay = lm.CurrentLayout;
            // AutoCAD chỉ in được layout đang mở -> trang thuộc layout nào thì chuyển sang layout đó trước khi in
            void Cur(string lname) { if (lm.CurrentLayout != lname) lm.CurrentLayout = lname; }
            try
            {
                var files = new List<string>();
                int start = 0;
                // nhanh: 1 phiên in (1 lần khởi động bộ in), mỗi trang 1 tài liệu = 1 file
                if (toFile && pages.Count > 1 && PlotFactory.ProcessPlotState == ProcessPlotState.NotPlotting)
                {
                    var keep = new List<PlotSettings>();
                    var tried = new List<(int i, string file)>();
                    int cur = 0;
                    string curFile = null;
                    try
                    {
                        using (var tr = doc.Database.TransactionManager.StartTransaction())
                        using (var pe = PlotFactory.CreatePublishEngine())
                        {
                            pe.BeginPlot(pr.D, null);
                            for (int i = 0; i < pages.Count; i++)
                            {
                                if (HostBreak() || pr.Cancelled) { cancel = true; ed.WriteMessage("\n[INL] Đã dừng."); break; }
                                cur = i;
                                curFile = null;
                                var pg = pages[i];
                                Cur(pg.lname);
                                var lay = (Layout)tr.GetObject(pg.lay, OpenMode.ForRead);
                                var ps = MakePs(lay, s, pg.job);
                                keep.Add(ps);
                                var pi = new PlotInfo { Layout = lay.ObjectId, OverrideSettings = ps };
                                new PlotInfoValidator { MediaMatchingPolicy = MatchingPolicy.MatchEnabled }.Validate(pi);
                                string file = curFile = PageFile(dir, pg.name, ext, i, num);
                                ed.WriteMessage($"\n[INL] In {i + 1}/{pages.Count} ({pg.lname})...");
                                pr.Sheet($"Bản {i + 1}/{pages.Count}: {pg.name + ext}");
                                pe.BeginDocument(pi, doc.Name, null, 1, true, file);
                                pe.BeginPage(new PlotPageInfo(), pi, true, null);
                                pe.BeginGenerateGraphics(null);
                                pr.Mid();
                                pe.EndGenerateGraphics(null);
                                pe.EndPage(null);
                                pe.EndDocument(null);
                                pr.EndSheet();
                                tried.Add((i, file));
                                start = i + 1;
                            }
                            pe.EndPlot(null);
                            tr.Commit();
                        }
                    }
                    catch (System.Exception ex)
                    {
                        // phiên chung lỗi -> in lại từ trang lỗi theo cách từng phiên
                        start = cur;
                        ed.WriteMessage($"\n[INL] Trang {cur + 1} ({pages[cur].name}) lỗi: {ex.Message} -> in tiếp từng trang.");
                        if (curFile != null) try { File.Delete(curFile); } catch { }
                    }
                    finally { foreach (var ps in keep) ps.Dispose(); }
                    foreach (var t in tried)
                    {
                        if (File.Exists(t.file)) files.Add(t.file);
                        else { nErr++; ed.WriteMessage($"\n[INL] Trang {t.i + 1} ({pages[t.i].name}): AutoCAD không tạo ra file."); }
                    }
                    if (cancel || start >= pages.Count) return files;
                }
                using (var tr = doc.Database.TransactionManager.StartTransaction())
                {
                    for (int i = start; i < pages.Count; i++)
                    {
                        if (HostBreak() || pr.Cancelled) { cancel = true; ed.WriteMessage("\n[INL] Đã dừng."); break; }
                        var pg = pages[i];
                        string file = toFile ? PageFile(dir, pg.name, ext, i, num) : null;
                        ed.WriteMessage($"\n[INL] In {i + 1}/{pages.Count} ({pg.lname})...");
                        try
                        {
                            Cur(pg.lname);
                            var lay = (Layout)tr.GetObject(pg.lay, OpenMode.ForRead);
                            pr.Sheet($"Bản {i + 1}/{pages.Count}: {(file != null ? pg.name + ext : pg.lname)}");
                            PlotOne(doc, lay, s, pg.job, file, toFile);
                            pr.EndSheet();
                            if (file != null && File.Exists(file)) files.Add(file);
                            else if (file != null) { nErr++; ed.WriteMessage(" lỗi: AutoCAD không tạo ra file."); }
                        }
                        catch (System.Exception ex) { nErr++; ed.WriteMessage(" lỗi: " + ex.Message); }
                    }
                    tr.Commit();
                }
                return files;
            }
            finally { try { Cur(oldLay); } catch { } }
        }

        static void PlotOne(Autodesk.AutoCAD.ApplicationServices.Document doc, Layout lay, InlSettings s, Job job, string file, bool toFile)
        {
            using (var ps = MakePs(lay, s, job))
            {
                var pi = new PlotInfo { Layout = lay.ObjectId, OverrideSettings = ps };
                new PlotInfoValidator { MediaMatchingPolicy = MatchingPolicy.MatchEnabled }.Validate(pi);

                if (PlotFactory.ProcessPlotState != ProcessPlotState.NotPlotting)
                    throw new InvalidOperationException("AutoCAD đang bận in lệnh khác.");
                using (var pe = PlotFactory.CreatePublishEngine())
                {
                    pe.BeginPlot(null, null);
                    pe.BeginDocument(pi, doc.Name, null, 1, toFile, file ?? "");
                    pe.BeginPage(new PlotPageInfo(), pi, true, null);
                    pe.BeginGenerateGraphics(null);
                    pe.EndGenerateGraphics(null);
                    pe.EndPage(null);
                    pe.EndDocument(null);
                    pe.EndPlot(null);
                }
            }
        }

        // Thiết lập chung theo layout (máy in, khổ giấy, đơn vị, nét in): nạp PC3 + danh sách máy in 1 lần / layout,
        // không lặp lại cho từng trang (RefreshLists dò cả máy in mạng -> chậm)
        static Dictionary<ObjectId, PlotSettings> psBase;

        static PlotSettings BasePs(Layout lay, InlSettings s)
        {
            if (psBase == null) psBase = new Dictionary<ObjectId, PlotSettings>();
            if (psBase.TryGetValue(lay.ObjectId, out var b)) return b;
            var psv = PlotSettingsValidator.Current;
            b = new PlotSettings(lay.ModelType);
            b.CopyFrom(lay);
            psv.SetPlotConfigurationName(b, s.Device, null);
            psv.RefreshLists(b);
            if (!string.IsNullOrEmpty(s.Media))
                try { psv.SetCanonicalMediaName(b, s.Media); } catch { }
            try { psv.SetPlotPaperUnits(b, PlotPaperUnit.Millimeters); } catch { }
            if (!string.IsNullOrEmpty(s.Ctb))
                try { psv.SetCurrentStyleSheet(b, s.Ctb); b.PlotPlotStyles = true; } catch { }
            psBase.Add(lay.ObjectId, b);
            return b;
        }

        static void ClearPs()
        {
            if (psBase == null) return;
            foreach (var b in psBase.Values) try { b.Dispose(); } catch { }
            psBase = null;
        }

        static PlotSettings MakePs(Layout lay, InlSettings s, Job job)
        {
            var psv = PlotSettingsValidator.Current;
            var ps = new PlotSettings(lay.ModelType);
            {
                ps.CopyFrom(BasePs(lay, s));
                if (job.Win.HasValue)
                {
                    psv.SetPlotWindowArea(ps, job.Win.Value);
                    psv.SetPlotType(ps, Autodesk.AutoCAD.DatabaseServices.PlotType.Window);
                }
                else psv.SetPlotType(ps, Autodesk.AutoCAD.DatabaseServices.PlotType.Layout);
                psv.SetUseStandardScale(ps, true);
                psv.SetStdScaleType(ps, s.Fit ? StdScaleType.ScaleToFit : StdScaleType.StdScale1To1);
                psv.SetPlotCentered(ps, s.Center);
                // xoay: tự động = hướng giấy theo hướng khung
                bool rot90;
                if (s.Rot == 1) rot90 = false;
                else if (s.Rot == 2) rot90 = true;
                else
                {
                    var pp = ps.PlotPaperSize;
                    bool paperLand = pp.X >= pp.Y, frameLand = job.W >= job.H;
                    rot90 = paperLand != frameLand;
                }
                psv.SetPlotRotation(ps, rot90 ? PlotRotation.Degrees090 : PlotRotation.Degrees000);
            }
            return ps;
        }

        // Hộp thoại tiến độ in của AutoCAD (thanh tiến độ + nút Hủy)
        sealed class Prog : IDisposable
        {
            public readonly PlotProgressDialog D;
            readonly int n; int k;
            public Prog(int count, string title)
            {
                n = Math.Max(1, count);
                D = new PlotProgressDialog(false, n, true);
                D.set_PlotMsgString(PlotMessageIndex.DialogTitle, title);
                D.set_PlotMsgString(PlotMessageIndex.CancelJobButtonMessage, "Hủy in");
                D.set_PlotMsgString(PlotMessageIndex.CancelSheetButtonMessage, "Bỏ trang này");
                D.set_PlotMsgString(PlotMessageIndex.SheetSetProgressCaption, "Tiến độ chung");
                D.set_PlotMsgString(PlotMessageIndex.SheetProgressCaption, "Trang đang in");
                D.LowerPlotProgressRange = 0; D.UpperPlotProgressRange = 100; D.PlotProgressPos = 0;
                D.OnBeginPlot();
                D.IsVisible = true;
            }
            public void Sheet(string cap)
            {
                try { D.set_PlotMsgString(PlotMessageIndex.Status, cap); } catch { }
                D.OnBeginSheet();
                D.LowerSheetProgressRange = 0; D.UpperSheetProgressRange = 100; D.SheetProgressPos = 0;
            }
            public void Mid() { D.SheetProgressPos = 50; }
            public void EndSheet()
            {
                D.SheetProgressPos = 100; D.OnEndSheet();
                k++; D.PlotProgressPos = Math.Min(100, k * 100 / n);
            }
            public bool Cancelled { get { try { return D.IsPlotCancelled; } catch { return false; } } }
            public void Dispose()
            {
                try { D.PlotProgressPos = 100; D.OnEndPlot(); } catch { }
                D.Dispose();
            }
        }

        static bool HostBreak()
        {
            try { return HostApplicationServices.Current.UserBreak(); } catch { return false; }
        }

        // Máy in ra file -> đuôi file ; null = máy in thật
        internal static string DevExt(string dev)
        {
            var d = (dev ?? "").ToUpperInvariant();
            if (d.Contains("PDF")) return ".pdf";
            if (d.Contains("DWFX")) return ".dwfx";
            if (d.Contains("DWF")) return ".dwf";
            if (d.Contains("PNG")) return ".png";
            if (d.Contains("JPG") || d.Contains("JPEG")) return ".jpg";
            if (d.Contains("TIF")) return ".tif";
            if (d.Contains("BMP")) return ".bmp";
            if (d.EndsWith(".PC3")) return ".plt";
            return null;
        }

        static string Safe(string n)
        {
            foreach (var c in Path.GetInvalidFileNameChars()) n = n.Replace(c, '_');
            return n;
        }

        // tên file chưa có: KHÔNG BAO GIỜ ghi đè file cũ, trùng tên (in 2 lần trong cùng 1 phút) -> thêm " (2)", " (3)"...
        static string Uniq(string path)
        {
            if (!File.Exists(path)) return path;
            string d = Path.GetDirectoryName(path), b = Path.GetFileNameWithoutExtension(path), e = Path.GetExtension(path);
            for (int i = 2; ; i++) { var p = Path.Combine(d, $"{b} ({i}){e}"); if (!File.Exists(p)) return p; }
        }
    }

    // Gọi Ghostscript (chương trình ngoài, GPL) để gộp PDF
    internal static class Ghost
    {
        public static string Find(string hint)
        {
            if (!string.IsNullOrWhiteSpace(hint) && File.Exists(hint.Trim().Trim('"'))) return hint.Trim().Trim('"');
            var cands = new List<(Version v, string p)>();
            foreach (var root in new[] { Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), @"C:\Program Files" })
            {
                try
                {
                    var gs = Path.Combine(root, "gs");
                    if (!Directory.Exists(gs)) continue;
                    foreach (var d in Directory.GetDirectories(gs))
                        foreach (var exe in new[] { "gswin64c.exe", "gswin32c.exe" })
                        {
                            var p = Path.Combine(d, "bin", exe);
                            if (!File.Exists(p)) continue;
                            var m = Regex.Match(Path.GetFileName(d), @"[\d.]+");
                            Version.TryParse(m.Success ? m.Value.Trim('.') : "0", out var v);
                            cands.Add((v ?? new Version(0, 0), p));
                        }
                }
                catch { }
            }
            return cands.OrderByDescending(c => c.v).ThenByDescending(c => c.p.Contains("64")).Select(c => c.p).FirstOrDefault();
        }

        // null = thành công, ngược lại = thông báo lỗi
        public static string Merge(string hint, IList<string> files, string output, int nen = 0)
        {
            var exe = Find(hint);
            if (exe == null) return "không tìm thấy Ghostscript (cài Ghostscript hoặc nhập đường dẫn gswin64c.exe).";
            // Ghostscript cũ không mở được tên file có dấu -> chép sang thư mục tạm tên không dấu
            string tmp = Path.Combine(Path.GetTempPath(), "tqh_gs_" + Guid.NewGuid().ToString("N").Substring(0, 8));
            string arg = Path.Combine(tmp, "args.txt"), tout = Path.Combine(tmp, "out.pdf");
            try
            {
                Directory.CreateDirectory(tmp);
                var sb = new StringBuilder();
                sb.AppendLine("-dBATCH -dNOPAUSE -dQUIET -dSAFER -sDEVICE=pdfwrite -dAutoRotatePages=/None -dDetectDuplicateImages=true -dCompressFonts=true");
                if (nen == 1) sb.AppendLine("-dPDFSETTINGS=/printer");
                else if (nen >= 2) sb.AppendLine("-dPDFSETTINGS=/ebook");
                sb.AppendLine("-sOutputFile=" + Q(tout));
                for (int i = 0; i < files.Count; i++)
                {
                    // đường dẫn không dấu -> đọc thẳng ; có dấu -> chép sang tên số
                    var f = files[i];
                    if (f.Any(c => c > 126))
                    {
                        var t = Path.Combine(tmp, (i + 1).ToString("0000") + ".pdf");
                        File.Copy(f, t);
                        f = t;
                    }
                    sb.AppendLine(Q(f));
                }
                File.WriteAllText(arg, sb.ToString(), Encoding.Default);
                var psi = new ProcessStartInfo(exe, "@" + Q(arg))
                {
                    UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true
                };
                using (var p = Process.Start(psi))
                {
                    string err = p.StandardError.ReadToEnd();
                    p.StandardOutput.ReadToEnd();
                    if (!p.WaitForExit(600000)) { try { p.Kill(); } catch { } return "Ghostscript chạy quá lâu."; }
                    if (p.ExitCode != 0 || !File.Exists(tout)) return "Ghostscript lỗi (mã " + p.ExitCode + "): " + err.Trim();
                }
                if (!Valid(tout)) return "file gộp hỏng (không đúng định dạng PDF).";
                if (File.Exists(output)) File.Delete(output);
                File.Move(tout, output);
                return null;
            }
            catch (System.Exception ex) { return ex.Message; }
            finally { try { Directory.Delete(tmp, true); } catch { } }
        }

        // PDF đủ: đầu "%PDF", cuối có "%%EOF"
        public static bool Valid(string f)
        {
            try
            {
                using (var fs = File.OpenRead(f))
                {
                    if (fs.Length < 64) return false;
                    var h = new byte[5]; fs.Read(h, 0, 5);
                    if (Encoding.ASCII.GetString(h) != "%PDF-") return false;
                    int n = (int)Math.Min(2048, fs.Length);
                    fs.Seek(-n, SeekOrigin.End);
                    var t = new byte[n]; fs.Read(t, 0, n);
                    return Encoding.ASCII.GetString(t).Contains("%%EOF");
                }
            }
            catch { return false; }
        }

        static string Q(string p) => "\"" + p.Replace("\\", "/") + "\"";

        // so sánh tên kiểu tự nhiên: 2 < 10
        public static int Natural(string a, string b)
        {
            var ra = Regex.Split(a ?? "", @"(\d+)"); var rb = Regex.Split(b ?? "", @"(\d+)");
            for (int i = 0; i < Math.Min(ra.Length, rb.Length); i++)
            {
                int c;
                if (long.TryParse(ra[i], out var x) && long.TryParse(rb[i], out var y)) c = x.CompareTo(y);
                else c = string.Compare(ra[i], rb[i], StringComparison.OrdinalIgnoreCase);
                if (c != 0) return c;
            }
            return ra.Length.CompareTo(rb.Length);
        }
    }

    internal sealed class InlForm : Form
    {
        readonly InlSettings s;
        readonly ComboBox cDev, cMed, cRot, cCtb, cOrd, cNen;
        readonly TextBox tOut, tNames, tOff, tGs;
        readonly CheckBox kBlk, kPl, kCen, kFit, kMerge, kKeep, kOpen, kShx;
        readonly RadioButton r0, r1, r2;
        readonly CheckedListBox lst;
        readonly List<string> medCanon = new List<string>();

        public InlForm(InlSettings settings, List<string> layouts)
        {
            s = settings;
            FormKit.Setup(this, "INL - In hàng loạt theo khung");
            var tip = new ToolTip { AutoPopDelay = 20000 };
            var main = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink };
            var left = new TableLayoutPanel { ColumnCount = 1, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink };
            var right = new TableLayoutPanel { ColumnCount = 1, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Fill };

            // 1. thiết lập in
            var g1 = FormKit.Grid();
            cDev = FormKit.Combo(g1, "Máy in:", new[] { "" }, 0, 230);
            cMed = FormKit.Combo(g1, "Khổ giấy:", new[] { "" }, 0, 230);
            cRot = FormKit.Combo(g1, "Xoay giấy:", new[] { "Tự động (theo khung)", "Ngang (0°)", "Xoay 90°" }, s.Rot, 230);
            cCtb = FormKit.Combo(g1, "Nét in:", new[] { "" }, 0, 230);
            left.Controls.Add(FormKit.Group("1. Thiết lập in", g1));

            // 2. nơi lưu
            var g2 = FormKit.Grid();
            tOut = new TextBox { Text = s.OutDir ?? "", Width = 300 };
            g2.Controls.Add(tOut); g2.SetColumnSpan(tOut, 2);
            var bDir = new Button { Text = "Chọn thư mục lưu file", AutoSize = true };
            bDir.Click += (o, e) =>
            {
                using (var d = new FolderBrowserDialog { SelectedPath = tOut.Text })
                    if (d.ShowDialog(this) == DialogResult.OK) tOut.Text = d.SelectedPath;
            };
            g2.Controls.Add(bDir); g2.SetColumnSpan(bDir, 2);
            FormKit.Note(g2, "Để trống = lưu cạnh file DWG.");
            left.Controls.Add(FormKit.Group("2. Nơi lưu file", g2));

            // 3. khung in
            var g3 = FormKit.Grid();
            kBlk = new CheckBox { Text = "Block Name", Checked = s.ByBlock, AutoSize = true };
            kPl = new CheckBox { Text = "Polyline Layer", Checked = s.ByPline, AutoSize = true };
            g3.Controls.Add(kBlk); g3.Controls.Add(kPl);
            tNames = FormKit.Row(g3, "Tên (Blk/Lay):", s.Names ?? "", 200);
            tip.SetToolTip(tNames, "Nhiều tên cách nhau dấu phẩy; nhận ký tự đại diện * ?  (VD: KHUNG*,TK_A3)");
            var bPick = new Button { Text = "Pick chọn Block hoặc Polyline", AutoSize = true };
            bPick.Click += (o, e) => { Save(); DialogResult = DialogResult.Retry; };
            g3.Controls.Add(new Label { AutoSize = true }); g3.Controls.Add(bPick);
            cOrd = FormKit.Combo(g3, "Thứ tự in:", new[] { "Theo thứ tự chọn", "Trái -> Phải, Trên -> Dưới", "Trên -> Dưới, Trái -> Phải", "Tự động (khung nối tiếp nhau)" }, s.Order, 200);
            tip.SetToolTip(cOrd, "Tự động: đi theo chuỗi khung nằm sát nhau (như dọc tuyến đường), bắt đầu từ khung đầu mút trên-trái;\nhết chuỗi thì nhảy sang khung gần nhất còn lại.");
            left.Controls.Add(FormKit.Group("3. Khung in - Sắp xếp", g3));

            // 4. tùy chọn
            var g4 = FormKit.Grid();
            kCen = FormKit.Check(g4, "Căn giữa (Center Plot)", s.Center);
            kFit = FormKit.Check(g4, "Vừa khổ giấy (Fit to Paper)", s.Fit);
            kMerge = FormKit.Check(g4, "Gộp thành 1 file PDF (Ghostscript)", s.Merge);
            kKeep = FormKit.Check(g4, "Giữ file từng trang (tắt = xóa sau khi gộp)", s.KeepParts);
            kKeep.Margin = new Padding(kKeep.Margin.Left + 18, kKeep.Margin.Top, kKeep.Margin.Right, kKeep.Margin.Bottom);
            tip.SetToolTip(kKeep, "Bật: ngoài file Merge_ còn giữ file PDF từng trang trong thư mục lưu.\nTắt: file từng trang in vào thư mục tạm, gộp xong thì xóa.\nKhông có Ghostscript thì không gộp được, chỉ có file từng trang.");
            kMerge.CheckedChanged += (o, e) => kKeep.Enabled = kMerge.Checked;
            kKeep.Enabled = kMerge.Checked;
            kOpen = FormKit.Check(g4, "Mở thư mục sau khi in", s.OpenDir);
            tOff = FormKit.Row(g4, "Offset (+/-):", s.Offset.ToString(System.Globalization.CultureInfo.InvariantCulture), 70);
            tip.SetToolTip(tOff, "Nới rộng (+) / thu hẹp (-) khung in, đơn vị bản vẽ");
            kShx = FormKit.Check(g4, "Tắt chữ SHX ghi chú trong PDF (nhẹ, nhanh hơn)", s.NoShx);
            tip.SetToolTip(kShx, "Tạm đặt PDFSHX = 0 khi in: AutoCAD không chèn thêm lớp ghi chú cho mọi chữ SHX -> PDF nhẹ, in nhanh.\nChữ SHX vẫn in ra bình thường, chỉ không tìm kiếm (Ctrl+F) được.");
            cNen = FormKit.Combo(g4, "Nén PDF:", new[] { "Không nén", "Vừa (ảnh 300 dpi)", "Mạnh (ảnh 150 dpi)" }, s.Nen, 200);
            tip.SetToolTip(cNen, "Nén lại PDF bằng Ghostscript (giảm ảnh / hatch dạng ảnh, gộp ảnh trùng). Tốn thêm thời gian nén.");
            tGs = FormKit.Row(g4, "Ghostscript:", s.Gs ?? "", 200);
            var gsFound = Ghost.Find(s.Gs);
            tip.SetToolTip(tGs, "Đường dẫn gswin64c.exe. Để trống = tự tìm" + (gsFound != null ? "\nĐang dùng: " + gsFound : "\nCHƯA tìm thấy Ghostscript trên máy"));
            FormKit.Note(g4, gsFound != null ? "Ghostscript: " + gsFound : "Chưa tìm thấy Ghostscript -> không gộp được PDF.");
            left.Controls.Add(FormKit.Group("4. Tùy chọn", g4));

            // 5. phạm vi
            var g5 = FormKit.Grid();
            r0 = new RadioButton { Text = "Quét vùng chọn (Window)", AutoSize = true, Checked = s.Scope == 0 };
            r1 = new RadioButton { Text = "Toàn bộ bản vẽ (không gian hiện hành)", AutoSize = true, Checked = s.Scope == 1 };
            r2 = new RadioButton { Text = "Tùy chọn Layout (mỗi Layout nhiều khung)", AutoSize = true, Checked = s.Scope == 2 };
            foreach (var r in new[] { r0, r1, r2 }) { g5.Controls.Add(r); g5.SetColumnSpan(r, 2); }
            right.Controls.Add(FormKit.Group("5. Phạm vi in", g5));
            right.Controls.Add(new Label { Text = "Danh sách Layout:", AutoSize = true, Margin = new Padding(3, 8, 3, 3) });
            lst = new CheckedListBox { Width = 270, Height = 300, CheckOnClick = true, IntegralHeight = false };
            foreach (var n in layouts) lst.Items.Add(n, s.Layouts.Any(x => string.Equals(x, n, StringComparison.OrdinalIgnoreCase)));
            right.Controls.Add(lst);
            var bAll = new Button { Text = "Chọn tất cả / Bỏ chọn", Width = 270 };
            bAll.Click += (o, e) =>
            {
                bool all = lst.CheckedItems.Count < lst.Items.Count;
                for (int i = 0; i < lst.Items.Count; i++) lst.SetItemChecked(i, all);
            };
            right.Controls.Add(bAll);
            FormKit.Note(g5, "Layout không có khung -> in cả layout.");
            void Sc() { lst.Enabled = bAll.Enabled = r2.Checked; }
            foreach (var r in new[] { r0, r1, r2 }) r.CheckedChanged += (o, e) => Sc();
            Sc();

            main.Controls.Add(left);
            main.Controls.Add(right);

            // nút
            var bar = new FlowLayoutPanel { FlowDirection = System.Windows.Forms.FlowDirection.RightToLeft, AutoSize = true, Anchor = AnchorStyles.Right };
            var bExit = new Button { Text = "Thoát", DialogResult = DialogResult.Cancel, Width = 90 };
            var bGo = new Button { Text = "In ngay", Width = 90 };
            bGo.Click += (o, e) => { Save(); DialogResult = DialogResult.OK; };
            var bMerge = new Button { Text = "Gộp PDF...", Width = 90 };
            tip.SetToolTip(bMerge, "Chọn nhiều file PDF có sẵn -> gộp thành 1 file (sắp theo tên)");
            bMerge.Click += (o, e) => MergeFiles();
            bar.Controls.Add(bExit); bar.Controls.Add(bGo); bar.Controls.Add(bMerge);
            main.Controls.Add(bar);
            main.SetColumnSpan(bar, 2);
            CancelButton = bExit;
            Controls.Add(main);

            FillDevices();
            cDev.SelectedIndexChanged += (o, e) => FillMedia(null);
            Theme.Apply(this);
        }

        PlotSettings Tmp(string dev)
        {
            var ps = new PlotSettings(true);
            var psv = PlotSettingsValidator.Current;
            psv.SetPlotConfigurationName(ps, dev, null);
            psv.RefreshLists(ps);
            return ps;
        }

        void FillDevices()
        {
            var psv = PlotSettingsValidator.Current;
            cDev.Items.Clear(); cCtb.Items.Clear();
            try
            {
                using (var ps = new PlotSettings(true))
                {
                    psv.RefreshLists(ps);
                    foreach (string d in psv.GetPlotDeviceList()) if (!string.Equals(d, "None", StringComparison.OrdinalIgnoreCase)) cDev.Items.Add(d);
                    foreach (string c in psv.GetPlotStyleSheetList()) cCtb.Items.Add(c);
                }
            }
            catch { }
            if (cDev.Items.Count == 0) cDev.Items.Add(s.Device ?? "DWG To PDF.pc3");
            int k = cDev.Items.IndexOf(cDev.Items.Cast<string>().FirstOrDefault(x => string.Equals(x, s.Device, StringComparison.OrdinalIgnoreCase)) ?? "");
            if (k < 0) k = cDev.Items.IndexOf(cDev.Items.Cast<string>().FirstOrDefault(x => x.IndexOf("DWG To PDF", StringComparison.OrdinalIgnoreCase) >= 0) ?? "");
            cDev.SelectedIndex = Math.Max(0, k);
            cCtb.Items.Insert(0, "(không dùng)");
            int c2 = cCtb.Items.IndexOf(cCtb.Items.Cast<string>().FirstOrDefault(x => string.Equals(x, s.Ctb, StringComparison.OrdinalIgnoreCase)) ?? "");
            cCtb.SelectedIndex = Math.Max(0, c2);
            FillMedia(s.Media);
        }

        void FillMedia(string want)
        {
            if (want == null) want = SelMedia();
            cMed.Items.Clear(); medCanon.Clear();
            try
            {
                var psv = PlotSettingsValidator.Current;
                using (var ps = Tmp((string)cDev.SelectedItem))
                {
                    foreach (string m in psv.GetCanonicalMediaNameList(ps))
                    {
                        string loc = m;
                        try { loc = psv.GetLocaleMediaName(ps, m); } catch { }
                        medCanon.Add(m); cMed.Items.Add(loc);
                    }
                }
            }
            catch { }
            int k = medCanon.FindIndex(m => string.Equals(m, want, StringComparison.OrdinalIgnoreCase));
            if (k < 0) k = medCanon.FindIndex(m => m.IndexOf("A3", StringComparison.OrdinalIgnoreCase) >= 0);
            if (cMed.Items.Count == 0) { cMed.Items.Add(want ?? ""); medCanon.Add(want ?? ""); k = 0; }
            cMed.SelectedIndex = Math.Max(0, k);
        }

        string SelMedia() => cMed.SelectedIndex >= 0 && cMed.SelectedIndex < medCanon.Count ? medCanon[cMed.SelectedIndex] : s.Media;

        void Save()
        {
            s.Device = (string)cDev.SelectedItem ?? s.Device;
            s.Media = SelMedia();
            s.Rot = cRot.SelectedIndex;
            s.Ctb = cCtb.SelectedIndex <= 0 ? "" : (string)cCtb.SelectedItem;
            s.OutDir = tOut.Text.Trim();
            s.ByBlock = kBlk.Checked; s.ByPline = kPl.Checked;
            s.Names = tNames.Text.Trim();
            s.Order = cOrd.SelectedIndex;
            s.Center = kCen.Checked; s.Fit = kFit.Checked; s.Merge = kMerge.Checked; s.KeepParts = kKeep.Checked; s.OpenDir = kOpen.Checked;
            s.Offset = FormKit.Num(tOff, s.Offset);
            s.Gs = tGs.Text.Trim();
            s.NoShx = kShx.Checked;
            s.Nen = cNen.SelectedIndex;
            s.Scope = r0.Checked ? 0 : r1.Checked ? 1 : 2;
            s.Layouts = lst.CheckedItems.Cast<string>().ToList();
        }

        void MergeFiles()
        {
            Save();
            using (var od = new OpenFileDialog { Filter = "PDF (*.pdf)|*.pdf", Multiselect = true, Title = "Chọn các file PDF cần gộp" })
            {
                if (!string.IsNullOrEmpty(s.OutDir) && Directory.Exists(s.OutDir)) od.InitialDirectory = s.OutDir;
                if (od.ShowDialog(this) != DialogResult.OK || od.FileNames.Length < 2)
                {
                    if (od.FileNames.Length == 1) MessageBox.Show(this, "Chọn ít nhất 2 file PDF.", Text);
                    return;
                }
                var files = od.FileNames.ToList();
                files.Sort((a, b) => Ghost.Natural(Path.GetFileName(a), Path.GetFileName(b)));
                using (var sd = new SaveFileDialog { Filter = "PDF (*.pdf)|*.pdf", FileName = "Merge_" + Path.GetFileName(files[0]), InitialDirectory = Path.GetDirectoryName(files[0]), OverwritePrompt = true })
                {
                    if (sd.ShowDialog(this) != DialogResult.OK) return;
                    if (files.Any(f => string.Equals(Path.GetFullPath(f), Path.GetFullPath(sd.FileName), StringComparison.OrdinalIgnoreCase)))
                    { MessageBox.Show(this, "File gộp không được trùng file nguồn.", Text); return; }
                    Cursor = Cursors.WaitCursor;
                    string err;
                    try { err = Ghost.Merge(s.Gs, files, sd.FileName); }
                    finally { Cursor = Cursors.Default; }
                    MessageBox.Show(this, err == null ? $"Đã gộp {files.Count} file:\n{sd.FileName}" : "Lỗi gộp PDF:\n" + err, Text);
                    if (err == null && s.OpenDir) try { Process.Start("explorer.exe", "/select,\"" + sd.FileName + "\""); } catch { }
                }
            }
        }
    }
}
