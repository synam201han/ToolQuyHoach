using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using ToolQuyHoach.Common;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Application;

[assembly: CommandClass(typeof(ToolQuyHoach.Vff.VffCommands))]

namespace ToolQuyHoach.Vff
{
    public class VffCommands
    {
        // số lần quét đã làm trong lượt VFF hiện tại (để Hoantac biết còn gì để trả lại)
        static int _done;

        // VFF: vát góc / bo tròn 1..4 góc bằng 1 lần quét khung. Trong lệnh: V = vát, B = bo tròn, C = vát + bo, T = thiết lập
        // Mỗi lần quét chạy thành 1 lệnh riêng (VFFC tự gọi lại) -> Ctrl+Z / H chỉ trả lại lần quét vừa rồi
        [CommandMethod("VFF")]
        public void Vff()
        {
            var doc = AcApp.DocumentManager.MdiActiveDocument;
            var ed = doc.Editor;
            var s = SettingsStore.Load<VffSettings>("vff");
            try
            {
                if (!Dialog(doc, s)) return;
                _done = 0;
                Next(doc);
            }
            catch (System.Exception ex) { ed.WriteMessage("\nLỗi: " + ex.Message); }
        }

        static void Next(Document doc, string pre = "")
        {
            if (Environment.GetEnvironmentVariable("TQH_NOCHAIN") == "1") return;     // chỉ dùng khi chạy thử bằng script
            doc.SendStringToExecute(pre + "_VFFC ", true, false, false);
        }

        // vùng quét đang chờ VFFDO làm (UCS)
        static Autodesk.AutoCAD.Geometry.Point3d? _q1, _q2;
        // 2 cạnh đã click đang chờ VFFDO làm: cạnh 1, điểm click 1, cạnh 2, điểm click 2 (WCS)
        static (ObjectId e1, V2 a, ObjectId e2, V2 b)? _pk;

        // VFFDO: thực hiện 1 lần quét đã chọn ở VFFC -> mỗi lần quét là 1 bước hoàn tác riêng
        [CommandMethod("VFFDO")]
        public void VffDo()
        {
            var doc = AcApp.DocumentManager.MdiActiveDocument;
            if (_pk != null)
            {
                var pk = _pk.Value;
                _pk = null;
                _q1 = _q2 = null;
                var s0 = SettingsStore.Load<VffSettings>("vff");
                Init(s0);
                try { Pick2(doc, s0, pk.e1, pk.a, pk.e2, pk.b); _done++; }
                catch (System.Exception ex) { doc.Editor.WriteMessage("\nLỗi: " + ex.Message); }
                finally { VffEngine.Lasso = null; VffEngine.InPt = null; VffEngine.One = false; }
                Next(doc);                              // làm góc tiếp
                return;
            }
            // ấn Enter gọi lại lệnh sau khi thoát VFF: AutoCAD lặp lại VFFDO (lệnh chạy cuối) -> mở lại VFF
            if (_q1 == null || _q2 == null)
            {
                if (Environment.GetEnvironmentVariable("TQH_NOCHAIN") != "1") doc.SendStringToExecute("_VFF ", true, false, false);
                return;
            }
            var s = SettingsStore.Load<VffSettings>("vff");
            Init(s);
            var (a, b) = (_q1.Value, _q2.Value);
            _q1 = _q2 = null;
            try { Sweep(doc, s, a, b); _done++; }
            catch (System.Exception ex) { doc.Editor.WriteMessage("\nLỗi: " + ex.Message); }
            finally { VffEngine.Lasso = null; VffEngine.InPt = null; }
            Next(doc);                                  // quét tiếp
        }

        // VFFC: chờ chọn vùng quét (gọi từ VFF, tự gọi lại sau mỗi lần quét). Không ghi vào lịch sử hoàn tác
        // -> Ctrl+Z sau khi Esc thoát trả lại đúng lần quét vừa rồi. Không hiện hộp thoại
        [CommandMethod("VFFC", CommandFlags.Modal | CommandFlags.NoUndoMarker)]
        public void VffC()
        {
            var doc = AcApp.DocumentManager.MdiActiveDocument;
            var ed = doc.Editor;
            var s = SettingsStore.Load<VffSettings>("vff");
            Init(s);
            try
            {
                VffEngine.Lasso = null; VffEngine.InPt = null; VffEngine.One = false;
                _pk = null;
                // TQH_VFFSEL=1 -> quét kiểu chọn đối tượng của CAD (khung xanh lá / xanh dương)
                if (Environment.GetEnvironmentVariable("TQH_VFFSEL") == "1") { SweepSel(doc, s); return; }
                while (true)
                {
                    var po = new PromptPointOptions($"\n[{VffEngine.ModeName((VffMode)s.Mode)}{(s.Qc && s.Mode != 1 ? " QUY CHUẨN" : "")}] Điểm quét 1 (TRONG góc) / click cạnh thứ nhất hoặc [Vat/Bo/Cahai/Quychuan/Hoantac/Thietlap] <thoát>: ", "Vat Bo Cahai Quychuan Hoantac Thietlap")
                    {
                        AllowNone = true
                    };
                    // tạm tắt truy bắt điểm: click gần góc không bị bắt dính vào cạnh / đỉnh góc (nhầm thành chọn cạnh)
                    PromptPointResult p1;
                    bool osOff = OsnapOff();
                    try { p1 = ed.GetPoint(po); }
                    finally { if (osOff) OsnapOn(); }
                    if (p1.Status == PromptStatus.Keyword)
                    {
                        if (p1.StringResult == "Hoantac")
                        {
                            if (_done <= 0) { ed.WriteMessage("\n>> Chưa có lần quét nào để trả lại."); continue; }
                            _done--;
                            ed.WriteMessage("\n>> Trả lại lần quét vừa rồi.");
                            Next(doc, "_.U ");          // U = hoàn tác lệnh VFFC trước (lần quét vừa rồi), rồi quét tiếp
                            return;
                        }
                        if (p1.StringResult == "Thietlap") { Dialog(doc, s); continue; }
                        if (p1.StringResult == "Quychuan")
                        {
                            s.Qc = !s.Qc;
                            SettingsStore.Save("vff", s);
                            ed.WriteMessage(s.Qc ? "\n>> BẬT vát theo quy chuẩn (tự chọn khoảng vát theo góc)." : "\n>> TẮT vát theo quy chuẩn (dùng D1, D2).");
                            continue;
                        }
                        s.Mode = p1.StringResult == "Vat" ? 0 : p1.StringResult == "Bo" ? 1 : 2;
                        SettingsStore.Save("vff", s);
                        Stat(ed, s);
                        continue;
                    }
                    if (p1.Status != PromptStatus.OK) return;
                    var u2w = ed.CurrentUserCoordinateSystem;
                    var w2u = u2w.Inverse();
                    // click TRÚNG 1 cạnh -> chọn 2 cạnh như FILLET / CHAMFER (giữ phần cạnh phía điểm click)
                    var hit = EdgeAt(doc, p1.Value);
                    if (!hit.IsNull)
                    {
                        var sec = PickSecond(doc, hit);
                        if (sec == null) continue;              // Esc / Enter -> chọn lại từ đầu
                        var w1 = p1.Value.TransformBy(u2w);
                        _pk = (hit, new V2(w1.X, w1.Y), sec.Value.id, sec.Value.pt);
                        if (Environment.GetEnvironmentVariable("TQH_NOCHAIN") != "1")
                            doc.SendStringToExecute("_VFFDO ", true, false, false);   // vát / bo = lệnh riêng (1 bước hoàn tác)
                        return;
                    }
                    // điểm 2: 1 thao tác duy nhất - kéo thẳng chéo = KHUNG chữ nhật / vuông; rê vòng = vùng TỰ DO
                    var jig = new FreeJig(p1.Value.TransformBy(u2w), u2w);
                    var jr = ed.Drag(jig);
                    if (jr.Status != PromptStatus.OK && jr.Status != PromptStatus.None) return;
                    var all = jig.All;
                    var path = all.Select(p => p.TransformBy(w2u)).ToList();
                    if (jr.Status == PromptStatus.None && path.Count < 2) return;
                    var last = path[path.Count - 1];
                    if (jig.Rect || !FreeJig.IsFree(path))
                    {
                        _q1 = p1.Value; _q2 = last;
                    }
                    else
                    {
                        // vùng tự do: khung bao để lấy cạnh, góc phải nằm trong vùng kéo; điểm 1 giữ làm điểm TRONG góc
                        double ax = path.Min(p => p.X), bx = path.Max(p => p.X), ay = path.Min(p => p.Y), by = path.Max(p => p.Y);
                        var f = p1.Value;
                        bool left = f.X - ax <= bx - f.X, low = f.Y - ay <= by - f.Y;
                        _q1 = new Autodesk.AutoCAD.Geometry.Point3d(left ? ax : bx, low ? ay : by, f.Z);
                        _q2 = new Autodesk.AutoCAD.Geometry.Point3d(left ? bx : ax, low ? by : ay, f.Z);
                        VffEngine.Lasso = all.Select(p => new V2(p.X, p.Y)).ToList();
                        var fw = all[0];
                        VffEngine.InPt = new V2(fw.X, fw.Y);
                    }
                    if (Environment.GetEnvironmentVariable("TQH_NOCHAIN") != "1")
                        doc.SendStringToExecute("_VFFDO ", true, false, false);   // vát / bo = lệnh riêng (1 bước hoàn tác)
                    return;
                }
            }
            catch (System.Exception ex) { ed.WriteMessage("\nLỗi: " + ex.Message); }
        }

        // Quét như chọn đối tượng của CAD: bấm-kéo hoặc click 2 góc khung (trái->phải / phải->trái đều được).
        // Góc khung bấm ĐẦU TIÊN = điểm quét 1 (phía TRONG góc). Phím tắt V/B/C/Q/T/H vẫn gõ được
        static void SweepSel(Document doc, VffSettings s)
        {
            var ed = doc.Editor;
            string hoan = null;
            while (true)
            {
                var pso = new PromptSelectionOptions
                {
                    SingleOnly = true,
                    RejectObjectsOnLockedLayers = false,
                    MessageForAdding = $"\n[{VffEngine.ModeName((VffMode)s.Mode)}{(s.Qc && s.Mode != 1 ? " QUY CHUẨN" : "")}] Quét khung / giữ chuột kéo vùng tự do qua góc (bấm đầu tiên ở phía TRONG góc) hoặc "
                };
                foreach (var k in new[] { "Vat", "Bo", "Cahai", "Quychuan", "Hoantac", "Thietlap" }) pso.Keywords.Add(k);
                pso.MessageForAdding += pso.Keywords.GetDisplayString(true) + " <thoát>: ";
                pso.KeywordInput += (o, e) =>
                {
                    switch (e.Input)
                    {
                        case "Hoantac":
                            hoan = "1";
                            doc.SendStringToExecute("\x1B", true, false, false);   // thoát khung chọn rồi trả lại lần quét
                            break;
                        case "Thietlap":
                            Dialog(doc, s);
                            break;
                        case "Quychuan":
                            s.Qc = !s.Qc;
                            SettingsStore.Save("vff", s);
                            ed.WriteMessage(s.Qc ? "\n>> BẬT vát theo quy chuẩn (tự chọn khoảng vát theo góc)." : "\n>> TẮT vát theo quy chuẩn (dùng D1, D2).");
                            break;
                        default:
                            s.Mode = e.Input == "Vat" ? 0 : e.Input == "Bo" ? 1 : 2;
                            SettingsStore.Save("vff", s);
                            Stat(ed, s);
                            break;
                    }
                };
                var flt = new SelectionFilter(new[] { new TypedValue(0, "LINE,ARC,LWPOLYLINE") });
                var r = ed.GetSelection(pso, flt);
                if (hoan != null)
                {
                    if (_done <= 0) { ed.WriteMessage("\n>> Chưa có lần quét nào để trả lại."); hoan = null; continue; }
                    _done--;
                    ed.WriteMessage("\n>> Trả lại lần quét vừa rồi.");
                    Next(doc, "_.U ");
                    return;
                }
                if (r.Status != PromptStatus.OK) return;
                // 2 góc khung (WCS) -> UCS
                List<Autodesk.AutoCAD.Geometry.Point3d> pts = null;
                foreach (SelectedObject so in r.Value)
                {
                    if (!(so is CrossingOrWindowSelectedObject cw)) continue;
                    try { var d = cw.GetPickPoints(); if (d != null && d.Length >= 2) { pts = d.Select(x => x.PointOnLine).ToList(); break; } } catch { }
                }
                if (pts == null)
                {
                    ed.WriteMessage("\n>> Hãy QUÉT KHUNG qua góc cần vát / bo (không click chọn từng đối tượng).");
                    continue;
                }
                var w2u = ed.CurrentUserCoordinateSystem.Inverse();
                var up = pts.Select(p => p.TransformBy(w2u)).ToList();
                if (up.Count <= 2)
                {
                    // khung chữ nhật: góc bấm đầu = điểm quét 1 (TRONG góc)
                    var a = up[0];
                    _q1 = a; _q2 = up.OrderByDescending(p => p.DistanceTo(a)).First();
                }
                else
                {
                    // vùng kéo TỰ DO (lasso) / đa giác: điểm bấm đầu tiên nằm phía TRONG góc.
                    // Vùng quét = khung bao của vùng kéo; điểm 1 = góc khung gần điểm bấm đầu nhất, điểm 2 = góc đối diện
                    double ax = up.Min(p => p.X), bx = up.Max(p => p.X), ay = up.Min(p => p.Y), by = up.Max(p => p.Y);
                    var f = up[0];
                    bool left = f.X - ax <= bx - f.X, low = f.Y - ay <= by - f.Y;
                    double z = f.Z;
                    _q1 = new Autodesk.AutoCAD.Geometry.Point3d(left ? ax : bx, low ? ay : by, z);
                    _q2 = new Autodesk.AutoCAD.Geometry.Point3d(left ? bx : ax, low ? by : ay, z);
                }
                ed.SetImpliedSelection(new ObjectId[0]);
                if (Environment.GetEnvironmentVariable("TQH_NOCHAIN") != "1")
                    doc.SendStringToExecute("_VFFDO ", true, false, false);
                return;
            }
        }

        // ===================== CHỌN 2 CẠNH (như FILLET / CHAMFER) =====================

        // tạm tắt OSNAP (bit 16384), true nếu đã tắt -> phải gọi OsnapOn
        static bool OsnapOff()
        {
            try
            {
                int om = Convert.ToInt32(AcApp.GetSystemVariable("OSMODE"));
                if ((om & 16384) != 0) return false;
                AcApp.SetSystemVariable("OSMODE", (short)(om | 16384));
                return true;
            }
            catch { return false; }
        }

        static void OsnapOn()
        {
            try
            {
                int om = Convert.ToInt32(AcApp.GetSystemVariable("OSMODE"));
                AcApp.SetSystemVariable("OSMODE", (short)(om & ~16384));
            }
            catch { }
        }

        // nửa ô chọn PICKBOX theo đơn vị bản vẽ (0 = không đọc được)
        static double PickSize()
        {
            try
            {
                double vs = Var("VIEWSIZE");
                var ss = (Point2d)AcApp.GetSystemVariable("SCREENSIZE");
                double pb = Convert.ToDouble(AcApp.GetSystemVariable("PICKBOX"));
                if (ss.Y > 1 && vs > 0) return Math.Max(pb, 2) * vs / ss.Y;
            }
            catch { }
            return 0;
        }

        static bool Usable(Transaction tr, Entity e) =>
            Chain.IsFlat(e) && !((LayerTableRecord)tr.GetObject(e.LayerId, OpenMode.ForRead)).IsLocked && Chain.From(e) != null;

        // cạnh (LINE / ARC / LWPOLYLINE) nằm dưới điểm click (UCS) trong ô PICKBOX, gần nhất; không có -> Null
        static ObjectId EdgeAt(Document doc, Point3d pU)
        {
            var ed = doc.Editor;
            double d = PickSize();
            if (!(d > 0)) return ObjectId.Null;
            var sel = ed.SelectCrossingWindow(new Point3d(pU.X - d, pU.Y - d, pU.Z), new Point3d(pU.X + d, pU.Y + d, pU.Z),
                                              new SelectionFilter(new[] { new TypedValue(0, "LINE,ARC,LWPOLYLINE") }));
            if (sel.Status != PromptStatus.OK) return ObjectId.Null;
            var pw = pU.TransformBy(ed.CurrentUserCoordinateSystem);
            ObjectId best = ObjectId.Null;
            double bd = 1.5 * d;
            using (var tr = doc.Database.TransactionManager.StartOpenCloseTransaction())
            {
                foreach (var id in sel.Value.GetObjectIds())
                {
                    var e = (Entity)tr.GetObject(id, OpenMode.ForRead);
                    if (!Usable(tr, e)) continue;
                    try
                    {
                        var q = ((Curve)e).GetClosestPointTo(new Point3d(pw.X, pw.Y, ((Curve)e).StartPoint.Z), false);
                        double dd = Math.Sqrt((q.X - pw.X) * (q.X - pw.X) + (q.Y - pw.Y) * (q.Y - pw.Y));
                        if (dd <= bd) { bd = dd; best = id; }
                    }
                    catch { }
                }
                tr.Commit();
            }
            return best;
        }

        static void Highlight(Document doc, ObjectId id, bool on)
        {
            try
            {
                using (var tr = doc.Database.TransactionManager.StartOpenCloseTransaction())
                {
                    var e = (Entity)tr.GetObject(id, OpenMode.ForRead);
                    if (on) e.Highlight(); else e.Unhighlight();
                    tr.Commit();
                }
            }
            catch { }
        }

        // cạnh thứ 2 + điểm click (WCS); Esc / Enter -> null
        static (ObjectId id, V2 pt)? PickSecond(Document doc, ObjectId first)
        {
            var ed = doc.Editor;
            Highlight(doc, first, true);
            try
            {
                while (true)
                {
                    var o = new PromptEntityOptions("\nClick cạnh thứ 2 (click phía GIỮ LẠI của cạnh) <chọn lại>: ")
                    {
                        AllowNone = true,
                        AllowObjectOnLockedLayer = false
                    };
                    o.SetRejectMessage("\n>> Chỉ chọn LINE, ARC hoặc POLYLINE.");
                    o.AddAllowedClass(typeof(Line), true);
                    o.AddAllowedClass(typeof(Arc), true);
                    o.AddAllowedClass(typeof(Polyline), true);
                    var r = ed.GetEntity(o);
                    if (r.Status != PromptStatus.OK) return null;
                    bool ok, poly;
                    using (var tr = doc.Database.TransactionManager.StartOpenCloseTransaction())
                    {
                        var e = (Entity)tr.GetObject(r.ObjectId, OpenMode.ForRead);
                        ok = Usable(tr, e);
                        poly = e is Polyline;
                        tr.Commit();
                    }
                    if (!ok) { ed.WriteMessage("\n>> Cạnh không dùng được (không nằm trên mặt phẳng XY / layer khóa)."); continue; }
                    if (r.ObjectId == first && !poly) { ed.WriteMessage("\n>> Hãy chọn cạnh KHÁC cạnh thứ nhất."); continue; }
                    var w = r.PickedPoint.TransformBy(ed.CurrentUserCoordinateSystem);
                    return (r.ObjectId, new V2(w.X, w.Y));
                }
            }
            finally { Highlight(doc, first, false); }
        }

        // Góc của 2 cạnh đã click: Ip = đỉnh góc (WCS), Keep = hướng vào phía giữ lại (tổng 2 tiếp tuyến),
        // GapA / GapB = 2 đầu cạnh chưa tới góc (có thể có vát / bo cũ nối 2 đầu), Why = lý do không làm được
        sealed class Pk
        {
            public V2 Ip, Keep;
            public V2? GapA, GapB;
            public string Why;
        }

        // tham số (độ dài dọc chuỗi) của điểm trên cạnh gần điểm click nhất
        static double? Near(Chain C, Curve cv, V2 a)
        {
            try
            {
                var q = cv.GetClosestPointTo(new Point3d(a.X, a.Y, cv.StartPoint.Z), false);
                var p = new V2(q.X, q.Y);
                return C.Par(p, 10 * Vg.PTol(p));
            }
            catch { return null; }
        }

        // số thứ tự đoạn chứa tham số s
        static int Idx(Chain C, double s)
        {
            int r = 0;
            for (int i = 0; i < C.Segs.Count; i++) if (s >= C.Segs[i].S0 - 1e-9) r = i;
            return r;
        }

        static Pk PickCorner(Database db, ObjectId e1, V2 a, ObjectId e2, V2 b)
        {
            var k = new Pk();
            using (var tr = db.TransactionManager.StartOpenCloseTransaction())
            {
                var en1 = (Entity)tr.GetObject(e1, OpenMode.ForRead);
                var en2 = (Entity)tr.GetObject(e2, OpenMode.ForRead);
                var C1 = Chain.From(en1);
                var C2 = e1 == e2 ? C1 : Chain.From(en2);
                double? sa = C1 == null ? null : Near(C1, (Curve)en1, a), sb = C2 == null ? null : Near(C2, (Curve)en2, b);
                tr.Commit();
                if (sa == null || sb == null) { k.Why = "Không đọc được cạnh đã chọn."; return k; }
                int i = Idx(C1, sa.Value), j = Idx(C2, sb.Value);

                // 2 đoạn của CÙNG 1 polyline: góc = đỉnh chung của 2 đoạn kề nhau
                if (e1 == e2)
                {
                    int n = C1.Segs.Count;
                    if (i == j) { k.Why = "Hãy click 2 đoạn KHÁC nhau của polyline (2 cạnh của góc)."; return k; }
                    if (i > j) { int t = i; i = j; j = t; }
                    int d = j - i;
                    if (d == 1 || (C1.Closed && d == n - 1))
                    {
                        k.Ip = C1.Pt(d == 1 ? C1.Segs[j].S0 : 0);
                        return k;
                    }
                    // giữa 2 đoạn còn đúng 1 đoạn: có thể là vát / bo cũ -> thử xóa rồi làm lại
                    int mid = d == 2 ? i + 1 : C1.Closed && n - d == 2 ? (j + 1) % n : -1;
                    if (mid >= 0) { var x = C1.Segs[mid].Sg; k.GapA = x.Pt(0); k.GapB = x.Pt(x.Len); }
                    k.Why = "2 đoạn polyline đã click không kề nhau (giữa chúng còn đoạn khác).";
                    return k;
                }

                // 2 đối tượng: giao điểm (kể cả kéo dài) của 2 ĐOẠN được click, gần 2 điểm click nhất
                V2 pa = C1.Pt(sa.Value), pb = C2.Pt(sb.Value);
                var ints = Seg.Ints(C1.Segs[i].Sg, C2.Segs[j].Sg);
                if (ints.Count == 0) { k.Why = "2 cạnh song song / không cắt nhau (kể cả kéo dài)."; return k; }
                var ip = ints.OrderBy(p => V2.Dist(p, pa) + V2.Dist(p, pb)).First();
                double tol = 10 * Vg.PTol(ip);
                double? s1 = C1.Par(ip, tol), s2 = C2.Par(ip, tol);
                if (s1 == null || s2 == null)
                {
                    k.Why = "Góc nằm trên phần kéo dài của đoạn GIỮA polyline - chỉ kéo dài được đoạn đầu / cuối.";
                    return k;
                }
                // cả 2 cạnh chưa tới góc: có thể có vát / bo cũ nối 2 đầu
                if (C1.Ext(s1.Value) > tol && C2.Ext(s2.Value) > tol)
                {
                    k.GapA = C1.Pt(s1.Value < 0 ? 0 : C1.Total);
                    k.GapB = C2.Pt(s2.Value < 0 ? 0 : C2.Total);
                }
                // hướng giữ trên mỗi cạnh: từ góc đi về phía điểm click
                int Dir(Chain C, double s, double sp)
                {
                    if (!C.Closed && s < -tol) return 1;
                    if (!C.Closed && s > C.Total + tol) return -1;
                    double dd = sp - s;
                    if (C.Closed)
                    {
                        while (dd > C.Total / 2) dd -= C.Total;
                        while (dd < -C.Total / 2) dd += C.Total;
                    }
                    if (Math.Abs(dd) > tol) return dd > 0 ? 1 : -1;
                    return C.Closed || C.Total - s >= s ? 1 : -1;      // click đúng góc: giữ phía dài hơn
                }
                int k1 = Dir(C1, s1.Value, sa.Value), k2 = Dir(C2, s2.Value, sb.Value);
                k.Ip = ip;
                k.Keep = (C1.Tan(s1.Value) * k1).Unit + (C2.Tan(s2.Value) * k2).Unit;
                return k;
            }
        }

        // Vát / bo góc giữa 2 cạnh đã click, giữ phần cạnh phía điểm click. a, b: điểm click (WCS).
        // 2 cạnh chưa chạm nhau mà có vát / bo cũ nối 2 đầu -> xóa vát / bo cũ, kéo 2 cạnh về góc rồi làm lại
        static void Pick2(Document doc, VffSettings s, ObjectId e1, V2 a, ObjectId e2, V2 b)
        {
            var ed = doc.Editor;
            if (e1.IsErased || e2.IsErased) { ed.WriteMessage("\n>> Cạnh đã chọn không còn."); return; }
            var w2u = ed.CurrentUserCoordinateSystem.Inverse();
            Point3d U(V2 p) => new Point3d(p.X, p.Y, 0).TransformBy(w2u);
            var k = PickCorner(doc.Database, e1, a, e2, b);
            if (k.GapA != null && k.GapB != null)
            {
                Point3d g1 = U(k.GapA.Value), g2 = U(k.GapB.Value);
                double m = Math.Max(1e-3, 0.02 * g1.DistanceTo(g2));
                var tips = VffRestore.Run(doc, new Point3d(Math.Min(g1.X, g2.X) - m, Math.Min(g1.Y, g2.Y) - m, g1.Z),
                                               new Point3d(Math.Max(g1.X, g2.X) + m, Math.Max(g1.Y, g2.Y) + m, g1.Z));
                if (tips.Count > 0)
                {
                    ed.WriteMessage($"\n>> Xóa {tips.Count} vát / bo cũ giữa 2 cạnh, làm lại theo thông số mới.");
                    k = PickCorner(doc.Database, e1, a, e2, b);
                }
            }
            if (k.Why != null) { ed.WriteMessage("\n>> " + k.Why); return; }
            // vùng quét nhỏ quanh đỉnh góc, chỉ làm 1 góc; điểm phía trong góc = lệch nhẹ về phía 2 cạnh giữ lại
            double h = Math.Max(1e-3, 50 * Vg.PTol(k.Ip));
            var c = U(k.Ip);
            Point3d p1 = new Point3d(c.X - h, c.Y - h, c.Z), p2 = new Point3d(c.X + h, c.Y + h, c.Z);
            VffEngine.InPt = k.Ip + k.Keep * (0.2 * h);
            VffEngine.One = true;
            var ens = e1 == e2 ? new List<ObjectId> { e1 } : new List<ObjectId> { e1, e2 };
            try
            {
                var eng = new VffEngine(doc.Database, ed);
                string msg = eng.Run((VffMode)s.Mode, s.Lay, s.LayF, s.R, ens, p1, p2, s.D1, s.D2, s.Qc);
                if (eng.Failed) msg = Retry(doc, s, ens, p1, p2) ?? msg;
                ed.WriteMessage("\n>> " + msg);
            }
            // vd. cạnh nằm trên layer khóa: giao dịch bị hủy, bản vẽ không đổi
            catch (Autodesk.AutoCAD.Runtime.Exception ex) { ed.WriteMessage("\n>> Không sửa được đối tượng: " + ex.Message); }
        }

        // bao lồi (Andrew monotone chain)
        static List<V2> Hull(List<V2> pts)
        {
            var p = pts.OrderBy(a => a.X).ThenBy(a => a.Y).ToList();
            if (p.Count < 3) return p;
            double Cr(V2 o, V2 a, V2 b) => (a.X - o.X) * (b.Y - o.Y) - (a.Y - o.Y) * (b.X - o.X);
            var h = new List<V2>();
            foreach (var x in p) { while (h.Count >= 2 && Cr(h[h.Count - 2], h[h.Count - 1], x) <= 0) h.RemoveAt(h.Count - 1); h.Add(x); }
            int lo = h.Count + 1;
            for (int i = p.Count - 2; i >= 0; i--) { var x = p[i]; while (h.Count >= lo && Cr(h[h.Count - 2], h[h.Count - 1], x) <= 0) h.RemoveAt(h.Count - 1); h.Add(x); }
            h.RemoveAt(h.Count - 1);
            return h;
        }

        // Điểm quét 2 - 1 thao tác chung cho 2 kiểu vùng quét, tự nhận theo cách rê chuột từ điểm 1:
        //   kéo thẳng (chéo) -> KHUNG chữ nhật / vuông từ điểm 1 tới chuột ; rê vòng -> vùng TỰ DO theo đường rê.
        // Giữ chuột kéo -> thả là xong; bấm-thả rồi rê -> click / Enter là xong
        sealed class FreeJig : DrawJig
        {
            public readonly List<Point3d> Pts = new List<Point3d>();      // WCS
            readonly Matrix3d u2w, w2u;
            Point3d cur;
            bool? hold;
            bool sent;
            readonly System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
            public FreeJig(Point3d p0, Matrix3d ucs) { Pts.Add(p0); cur = p0; u2w = ucs; w2u = ucs.Inverse(); }
            // bấm-thả điểm 1 (không giữ chuột) -> luôn là KHUNG chữ nhật / vuông, click điểm 2 là xong (như CAD)
            public bool Rect => hold != true;
            // toàn bộ đường rê (WCS), gồm cả điểm chuột cuối
            public List<Point3d> All => cur.DistanceTo(Pts[Pts.Count - 1]) > 1e-9 ? Pts.Concat(new[] { cur }).ToList() : Pts.ToList();

            // đường rê (UCS) có phải vùng tự do: diện tích đa giác >= 15% khung bao (rê gần thẳng -> khung)
            public static bool IsFree(List<Point3d> path)
            {
                if (path.Count < 4) return false;
                double ax = path.Min(p => p.X), bx = path.Max(p => p.X), ay = path.Min(p => p.Y), by = path.Max(p => p.Y);
                double area = 0;
                for (int i = 0, j = path.Count - 1; i < path.Count; j = i++) area += (path[j].X + path[i].X) * (path[j].Y - path[i].Y);
                return Math.Abs(area) / 2 >= 0.15 * (bx - ax) * (by - ay);
            }

            protected override SamplerStatus Sampler(JigPrompts prompts)
            {
                var o = new JigPromptPointOptions("\nĐiểm quét 2 (khung) - hoặc giữ chuột từ điểm 1 rê vòng qua góc = vùng tự do: ")
                {
                    UserInputControls = UserInputControls.Accept3dCoordinates | UserInputControls.NullResponseAccepted
                };
                var r = prompts.AcquirePoint(o);
                if (r.Status == PromptStatus.Cancel) return SamplerStatus.Cancel;
                if (r.Status != PromptStatus.OK) return SamplerStatus.NoChange;
                // giữ chuột từ lúc bấm điểm 1 -> thả chuột = xong (gửi Enter)
                // chỉ coi là GIỮ CHUỘT khi đã rê ra xa điểm 1 mà nút trái vẫn đè (bấm-thả nhanh -> khung)
                bool down = (System.Windows.Forms.Control.MouseButtons & System.Windows.Forms.MouseButtons.Left) != 0;
                var p = r.Value;
                double vs = 1;
                try { vs = Convert.ToDouble(AcApp.GetSystemVariable("VIEWSIZE")); } catch { }
                // GIỮ CHUỘT = nút trái còn đè quá 0,5 giây kể từ điểm 1 (kéo nhanh mà nhả tay chậm vẫn là khung)
                if (hold == null && (!down || clock.ElapsedMilliseconds > 500)) hold = down;
                else if (hold == true && !down && !sent && Pts.Count >= 2)
                {
                    sent = true;
                    AcApp.DocumentManager.MdiActiveDocument.SendStringToExecute("\n", true, false, false);
                }
                if (p.DistanceTo(cur) < 1e-9) return SamplerStatus.NoChange;
                cur = p;
                if (p.DistanceTo(Pts[Pts.Count - 1]) > vs / 300) Pts.Add(p);
                return SamplerStatus.OK;
            }

            protected override bool WorldDraw(Autodesk.AutoCAD.GraphicsInterface.WorldDraw draw)
            {
                var all = All;
                var c = new Point3dCollection();
                if (!Rect && IsFree(all.Select(p => p.TransformBy(w2u)).ToList()))
                {
                    foreach (var p in all) c.Add(p);
                    c.Add(Pts[0]);
                }
                else
                {
                    // khung chữ nhật theo UCS từ điểm 1 tới chuột
                    Point3d a = Pts[0].TransformBy(w2u), b = cur.TransformBy(w2u);
                    foreach (var q in new[] { a, new Point3d(b.X, a.Y, a.Z), new Point3d(b.X, b.Y, a.Z), new Point3d(a.X, b.Y, a.Z), a })
                        c.Add(q.TransformBy(u2w));
                }
                draw.SubEntityTraits.Color = 3;
                draw.Geometry.Polyline(c, u2w.CoordinateSystem3d.Zaxis, IntPtr.Zero);
                return true;
            }
        }

        static void Sweep(Document doc, VffSettings s, Autodesk.AutoCAD.Geometry.Point3d p1, Autodesk.AutoCAD.Geometry.Point3d p2)
        {
            var ed = doc.Editor;
            // vát lại / bo lại: xóa vát cũ, bo cũ trong vùng quét, kéo 2 cạnh về đỉnh góc rồi làm lại theo thông số mới
            var tips = VffRestore.Run(doc, p1, p2, out var mids);
            if (tips.Count > 0)
            {
                ed.WriteMessage($"\n>> Xóa {tips.Count} vát / bo cũ, làm lại theo thông số mới.");
                // vùng tự do: đỉnh góc khôi phục (nằm ngoài đoạn vát / cung bo) có thể ở ngoài vùng kéo -> nới vùng
                if (VffEngine.Lasso != null)
                    VffEngine.Lasso = Hull(VffEngine.Lasso.Concat(tips.Select(t => new V2(t.X, t.Y))).ToList());
                // nới vùng quét cho chứa đỉnh góc vừa khôi phục (giữ điểm quét 1 = phía trong góc)
                var w2u = ed.CurrentUserCoordinateSystem.Inverse();
                Autodesk.AutoCAD.Geometry.Point3d U(Autodesk.AutoCAD.Geometry.Point2d t) => new Autodesk.AutoCAD.Geometry.Point3d(t.X, t.Y, 0).TransformBy(w2u);
                const double m = 1e-3;
                double x = p2.X, y = p2.Y;
                foreach (var t in tips)
                {
                    var q = U(t);
                    if (x >= p1.X) x = Math.Max(x, q.X + m); else x = Math.Min(x, q.X - m);
                    if (y >= p1.Y) y = Math.Max(y, q.Y + m); else y = Math.Min(y, q.Y - m);
                }
                var np2 = new Autodesk.AutoCAD.Geometry.Point3d(x, y, p2.Z);
                bool InW(Autodesk.AutoCAD.Geometry.Point3d q) =>
                    q.X >= Math.Min(p1.X, np2.X) - m && q.X <= Math.Max(p1.X, np2.X) + m && q.Y >= Math.Min(p1.Y, np2.Y) - m && q.Y <= Math.Max(p1.Y, np2.Y) + m;
                if (tips.All(t => InW(U(t)))) p2 = np2;
                else if (tips.Count == 1)
                {
                    // quét trùng 1 đầu vát cũ: đỉnh góc nằm sau điểm quét 1 -> đặt lại khung quanh đỉnh góc,
                    // điểm 1 = giữa đỉnh góc và đoạn vát cũ (phía trong góc)
                    Autodesk.AutoCAD.Geometry.Point3d q = U(tips[0]), c = U(mids[0]);
                    var v = c - q;
                    p1 = q + v * 0.5;
                    p2 = q - v * 0.1;
                }
                else
                {
                    // nhiều góc: khung bao vùng quét + các đỉnh góc, điểm 1 = góc khung gần điểm quét 1 cũ
                    double ax = Math.Min(p1.X, p2.X), bx = Math.Max(p1.X, p2.X), ay = Math.Min(p1.Y, p2.Y), by = Math.Max(p1.Y, p2.Y);
                    foreach (var t in tips) { var q = U(t); ax = Math.Min(ax, q.X - m); bx = Math.Max(bx, q.X + m); ay = Math.Min(ay, q.Y - m); by = Math.Max(by, q.Y + m); }
                    bool left = Math.Abs(p1.X - ax) <= Math.Abs(p1.X - bx), low = Math.Abs(p1.Y - ay) <= Math.Abs(p1.Y - by);
                    p1 = new Autodesk.AutoCAD.Geometry.Point3d(left ? ax : bx, low ? ay : by, p1.Z);
                    p2 = new Autodesk.AutoCAD.Geometry.Point3d(left ? bx : ax, low ? by : ay, p2.Z);
                }
            }
            var sel = ed.SelectCrossingWindow(p1, p2, new SelectionFilter(new[] { new TypedValue(0, "LINE,ARC,LWPOLYLINE") }));
            var ens = new List<ObjectId>();
            if (sel.Status == PromptStatus.OK)
                using (var tr = doc.Database.TransactionManager.StartTransaction())
                {
                    foreach (var id in sel.Value.GetObjectIds())
                        if (Chain.IsFlat((Entity)tr.GetObject(id, OpenMode.ForRead))) ens.Add(id);
                    tr.Commit();
                }
            try
            {
                string msg = null;
                bool none = true;
                if (ens.Count > 0)
                {
                    var eng = new VffEngine(doc.Database, ed);
                    msg = eng.Run((VffMode)s.Mode, s.Lay, s.LayF, s.R, ens, p1, p2, s.D1, s.D2, s.Qc);
                    none = eng.NoCorner;
                    if (eng.Failed) msg = Retry(doc, s, ens, p1, p2) ?? msg;
                }
                if (none)
                {
                    // 2 cạnh ở xa, chưa kéo tới vùng quét: lấy thêm các cạnh mà phần kéo dài đi qua vùng quét
                    var far = FarEdges(doc, p1, p2, ens);
                    if (far.Count > 0)
                    {
                        var eng2 = new VffEngine(doc.Database, ed);
                        string m2 = eng2.Run((VffMode)s.Mode, s.Lay, s.LayF, s.R, ens.Concat(far).ToList(), p1, p2, s.D1, s.D2, s.Qc);
                        if (!eng2.NoCorner || msg == null) msg = (eng2.NoCorner ? "" : "(kéo dài cạnh xa tới góc) ") + m2;
                    }
                }
                ed.WriteMessage("\n>> " + (msg ?? "Không chọn được đối tượng (LINE, ARC, LWPOLYLINE)."));
            }
            // vd. cạnh nằm trên layer khóa: giao dịch bị hủy, bản vẽ không đổi
            catch (Autodesk.AutoCAD.Runtime.Exception ex) { ed.WriteMessage("\n>> Không sửa được đối tượng: " + ex.Message); }
        }

        // Không vát / bo được vì đoạn polyline ở góc quá ngắn: xóa đoạn ngắn (kéo 2 đoạn bên cạnh giao nhau) rồi làm lại
        // bằng đoạn phía sau. Làm lại vẫn lỗi -> trả bản vẽ như cũ, null
        static string Retry(Document doc, VffSettings s, List<ObjectId> ens, Autodesk.AutoCAD.Geometry.Point3d p1, Autodesk.AutoCAD.Geometry.Point3d p2)
        {
            var ed = doc.Editor;
            double need = s.Mode == 1 ? s.R : Math.Max(s.D1, s.D2);
            if (s.Qc && s.Mode != 1) need = Math.Max(need, 5);
            if (s.Mode == 2) need = Math.Max(need, s.R);
            if (!(need > 0)) return null;
            using (var tr = doc.Database.TransactionManager.StartTransaction())
            {
                int k = VffRestore.CollapseShort(tr, doc.Database, ed, ens, p1, p2, need);
                if (k == 0) return null;
                var eng = new VffEngine(doc.Database, ed);
                string m = eng.Run((VffMode)s.Mode, s.Lay, s.LayF, s.R, ens, p1, p2, s.D1, s.D2, s.Qc);
                if (eng.Failed || eng.NoCorner) return null;        // hủy giao dịch -> đoạn ngắn được giữ lại
                tr.Commit();
                return $"(xóa {k} đoạn polyline quá ngắn, làm bằng đoạn phía sau) " + m;
            }
        }

        // Line / polyline hở có đầu mút mà phần kéo dài thẳng (theo đoạn cuối) đi qua vùng quét.
        // Lấy tối đa 6 đầu gần nhất, trong phạm vi 200 đơn vị
        static List<ObjectId> FarEdges(Document doc, Autodesk.AutoCAD.Geometry.Point3d p1, Autodesk.AutoCAD.Geometry.Point3d p2, List<ObjectId> skip)
        {
            var ed = doc.Editor; var db = doc.Database;
            var ucs = ed.CurrentUserCoordinateSystem;
            var cw = new Autodesk.AutoCAD.Geometry.Point3d((p1.X + p2.X) / 2, (p1.Y + p2.Y) / 2, 0).TransformBy(ucs);
            double h = Math.Sqrt((p1.X - p2.X) * (p1.X - p2.X) + (p1.Y - p2.Y) * (p1.Y - p2.Y)) / 2;
            double cx = cw.X, cy = cw.Y, reach = Math.Max(200, 50 * h);
            var found = new List<(ObjectId id, double t)>();
            var have = new HashSet<ObjectId>(skip);
            using (var tr = db.TransactionManager.StartTransaction())
            {
                var space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForRead);
                var cl = new[] { typeof(Line), typeof(Polyline) }.Select(Autodesk.AutoCAD.Runtime.RXObject.GetClass).ToList();
                foreach (ObjectId id in space)
                {
                    if (have.Contains(id) || !cl.Contains(id.ObjectClass)) continue;
                    var e = (Entity)tr.GetObject(id, OpenMode.ForRead);
                    if (!Chain.IsFlat(e) || ((LayerTableRecord)tr.GetObject(e.LayerId, OpenMode.ForRead)).IsLocked) continue;
                    var ends = new List<(double px, double py, double qx, double qy)>();   // đầu mút p, điểm trước nó q
                    if (e is Line ln)
                    {
                        ends.Add((ln.EndPoint.X, ln.EndPoint.Y, ln.StartPoint.X, ln.StartPoint.Y));
                        ends.Add((ln.StartPoint.X, ln.StartPoint.Y, ln.EndPoint.X, ln.EndPoint.Y));
                    }
                    else if (e is Polyline pl && !pl.Closed && pl.NumberOfVertices >= 2)
                    {
                        int n = pl.NumberOfVertices;
                        if (Math.Abs(pl.GetBulgeAt(0)) < 1e-9) { var a = pl.GetPoint2dAt(0); var b = pl.GetPoint2dAt(1); ends.Add((a.X, a.Y, b.X, b.Y)); }
                        if (Math.Abs(pl.GetBulgeAt(n - 2)) < 1e-9) { var a = pl.GetPoint2dAt(n - 1); var b = pl.GetPoint2dAt(n - 2); ends.Add((a.X, a.Y, b.X, b.Y)); }
                    }
                    double best = double.MaxValue;
                    foreach (var (px, py, qx, qy) in ends)
                    {
                        double ux = px - qx, uy = py - qy, L = Math.Sqrt(ux * ux + uy * uy);
                        if (L < 1e-9) continue;
                        ux /= L; uy /= L;
                        double t = (cx - px) * ux + (cy - py) * uy, dd = Math.Abs(ux * (cy - py) - uy * (cx - px));
                        if (t > 0 && t <= reach && dd <= h + 1e-6) best = Math.Min(best, t);
                    }
                    if (best < double.MaxValue) found.Add((id, best));
                }
                tr.Commit();
            }
            return found.OrderBy(f => f.t).Take(6).Select(f => f.id).ToList();
        }

        static double Var(string name) => Convert.ToDouble(AcApp.GetSystemVariable(name));

        // lần đầu (chưa lưu): lấy D1, D2, R từ biến hệ thống 1 lần, sau đó dùng số riêng của VFF
        static void Init(VffSettings s)
        {
            if (double.IsNaN(s.D1)) s.D1 = Var("CHAMFERA");
            if (double.IsNaN(s.D2)) s.D2 = Var("CHAMFERB");
            if (double.IsNaN(s.R)) s.R = Var("FILLETRAD");
        }

        // Hộp thoại thiết lập. Trả về true nếu bấm OK
        static bool Dialog(Document doc, VffSettings s)
        {
            Init(s);
            var layers = Layers(doc.Database);
            if (s.Lay != null && !layers.Contains(s.Lay)) s.Lay = null;
            if (s.LayF != null && !layers.Contains(s.LayF)) s.LayF = null;
            while (true)
            {
                System.Windows.Forms.DialogResult r;
                int which;
                using (var f = new VffForm(s, layers))
                {
                    r = AcApp.ShowModalDialog(f);
                    which = f.PickWhich;
                }
                if (r == System.Windows.Forms.DialogResult.Retry) { PickLayer(doc, s, which, layers); continue; }
                if (r != System.Windows.Forms.DialogResult.OK) return false;
                break;
            }
            // giữ riêng trong vff.xml, không ghi vào CHAMFERA / CHAMFERB / FILLETRAD (FILLET / CHAMFER không làm đổi)
            SettingsStore.Save("vff", s);
            Stat(doc.Editor, s);
            return true;
        }

        // Layer trong bản vẽ (bỏ layer xref), sắp xếp A-Z
        static List<string> Layers(Database db)
        {
            var res = new List<string>();
            using (var tr = db.TransactionManager.StartTransaction())
            {
                foreach (ObjectId id in (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead))
                {
                    string nm = ((LayerTableRecord)tr.GetObject(id, OpenMode.ForRead)).Name;
                    if (!nm.Contains("|")) res.Add(nm);
                }
                tr.Commit();
            }
            res.Sort(StringComparer.OrdinalIgnoreCase);
            return res;
        }

        static void PickLayer(Document doc, VffSettings s, int which, List<string> layers)
        {
            var ed = doc.Editor;
            var pe = ed.GetEntity(which == 1 ? "\nChọn 1 cạnh cần VÁT để nhận layer: " : "\nChọn 1 cạnh cần BO TRÒN để nhận layer: ");
            if (pe.Status != PromptStatus.OK) return;
            string nm;
            using (var tr = doc.Database.TransactionManager.StartTransaction())
            {
                nm = ((Entity)tr.GetObject(pe.ObjectId, OpenMode.ForRead)).Layer;
                tr.Commit();
            }
            if (!layers.Contains(nm)) layers.Add(nm);
            if (which == 1) s.Lay = nm; else s.LayF = nm;
            ed.WriteMessage((which == 1 ? "\n>> Layer vát: " : "\n>> Layer bo tròn: ") + nm);
        }

        static void Stat(Editor ed, VffSettings s)
        {
            string m = "\n>> Chế độ: " + VffEngine.ModeName((VffMode)s.Mode);
            if (s.Mode != 1) m += (s.Qc ? "  vát THEO QUY CHUẨN" : $"  D1={s.D1:0.##} D2={s.D2:0.##}") + $"  layer vát: {s.Lay ?? "theo cạnh"}";
            if (s.Mode != 0) m += $"  R={s.R:0.##}  layer bo: {s.LayF ?? "theo cạnh"}";
            ed.WriteMessage(m);
        }
    }
}
