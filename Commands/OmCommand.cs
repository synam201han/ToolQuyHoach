using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Runtime;
using ToolQuyHoach.Common;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Application;

[assembly: CommandClass(typeof(ToolQuyHoach.Commands.OmCommand))]

namespace ToolQuyHoach.Commands
{
    // Cài đặt lệnh OM (lưu %APPDATA%\ToolQuyHoach\om.xml)
    public class OmSettings
    {
        public string Dist = "-1";      // chuỗi khoảng cách lần trước
        public bool KeepLayer = false;  // false: layer hiện hành (như LISP) ; true: giữ layer đối tượng gốc
        public bool EraseSrc = false;   // xóa đối tượng gốc sau khi offset
    }

    // OM: offset nhiều đối tượng 1 lần. ÂM = vào trong, DƯƠNG = ra ngoài.
    // Nhập nhiều khoảng cách: "-1 -3" ; dãy đều: "-0.5*4" = -0.5 -1 -1.5 -2
    public class OmCommand
    {
        [CommandMethod("OM", CommandFlags.Modal | CommandFlags.UsePickSet)]
        public void Om()
        {
            var doc = AcApp.DocumentManager.MdiActiveDocument;
            var db = doc.Database;
            var ed = doc.Editor;
            var s = SettingsStore.Load<OmSettings>("om");

            var filter = new SelectionFilter(new[] { new TypedValue((int)DxfCode.Start, "LWPOLYLINE,POLYLINE,CIRCLE,ARC,ELLIPSE,SPLINE,LINE") });
            var sel = ed.SelectImplied();
            if (sel.Status != PromptStatus.OK)
                sel = ed.GetSelection(new PromptSelectionOptions { MessageForAdding = "\nChọn các đối tượng cần offset (polyline, circle, arc, ellipse, spline, line): " }, filter);
            if (sel.Status != PromptStatus.OK) return;
            var ids = sel.Value.GetObjectIds();

            List<double> dists;
            while (true)
            {
                var po = new PromptStringOptions(
                    $"\n[Layer: {(s.KeepLayer ? "giữ layer gốc" : "layer hiện hành")} | Xóa gốc: {(s.EraseSrc ? "có" : "không")}]" +
                    "\nKhoảng cách offset (ÂM = vào trong, DƯƠNG = ra ngoài; nhiều giá trị cách nhau dấu cách, -0.5*4 = 4 lần mỗi lần 0.5)" +
                    $" [Layer/Xoagoc] <{s.Dist}>: ")
                { AllowSpaces = true };
                var r = ed.GetString(po);
                if (r.Status != PromptStatus.OK) return;
                string txt = string.IsNullOrWhiteSpace(r.StringResult) ? s.Dist : r.StringResult.Trim();
                // gõ L / X (hoặc Layer / Xoagoc): đổi tùy chọn
                if (txt.StartsWith("L", StringComparison.OrdinalIgnoreCase)) { s.KeepLayer = !s.KeepLayer; continue; }
                if (txt.StartsWith("X", StringComparison.OrdinalIgnoreCase)) { s.EraseSrc = !s.EraseSrc; continue; }
                dists = Parse(txt);
                if (dists == null || dists.Count == 0) { ed.WriteMessage("\nKhông đọc được khoảng cách, nhập lại (vd: -1  hoặc  2 4 6  hoặc  -0.5*4)."); continue; }
                s.Dist = txt;
                break;
            }
            SettingsStore.Save("om", s);

            int made = 0, fail = 0, open = 0, erased = 0;
            using (var tr = db.TransactionManager.StartTransaction())
            {
                var space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
                foreach (var id in ids)
                {
                    if (!(tr.GetObject(id, OpenMode.ForRead) is Curve c)) continue;
                    bool closed = IsClosed(c);
                    if (!closed && !(c is Arc)) open++;
                    bool any = false;
                    // đường hở offset cả 2 bên: -1 và 1 là cùng 1 lần
                    var ds = closed || c is Arc ? dists : dists.Select(Math.Abs).Distinct().ToList();
                    foreach (var d in ds)
                    {
                        var res = OffsetOne(c, d, closed);
                        if (res.Count == 0) { fail++; continue; }
                        foreach (var nc in res)
                        {
                            nc.SetPropertiesFrom(c);
                            if (!s.KeepLayer)
                            {
                                // như LISP: layer hiện hành, màu + nét ByLayer
                                nc.LayerId = db.Clayer;
                                nc.ColorIndex = 256;
                                nc.Linetype = "ByLayer";
                            }
                            space.AppendEntity(nc);
                            tr.AddNewlyCreatedDBObject(nc, true);
                            made++;
                        }
                        any = true;
                    }
                    if (any && s.EraseSrc)
                    {
                        var lt = (LayerTableRecord)tr.GetObject(c.LayerId, OpenMode.ForRead);
                        if (!lt.IsLocked) { c.UpgradeOpen(); c.Erase(); erased++; }
                    }
                }
                tr.Commit();
            }
            ed.WriteMessage($"\nĐã tạo {made} đối tượng offset từ {ids.Length} đối tượng, khoảng cách: {string.Join(" ", dists.Select(x => x.ToString("0.###", CultureInfo.InvariantCulture)))}.");
            if (open > 0) ed.WriteMessage($"\n  {open} đường HỞ (không có trong / ngoài): offset cả 2 bên.");
            if (fail > 0) ed.WriteMessage($"\n  {fail} lần không offset được (khoảng cách vào trong lớn hơn bề rộng hình?).");
            if (erased > 0) ed.WriteMessage($"\n  Đã xóa {erased} đối tượng gốc.");
        }

        // "-1 -3" ; "-0.5*4" ; chấp nhận dấu phẩy thập phân
        static List<double> Parse(string txt)
        {
            var res = new List<double>();
            foreach (var tok in txt.Split(new[] { ' ', ';', '\t' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var parts = tok.Split('*', 'x', 'X');
                if (!FormKit.TryNum(parts[0], out double d)) return null;
                int n = 1;
                if (parts.Length > 1 && (!int.TryParse(parts[1], out n) || n < 1 || n > 500)) return null;
                for (int k = 1; k <= n; k++) res.Add(d * k);
            }
            return res.Where(x => Math.Abs(x) > 1e-9).Distinct().ToList();
        }

        static bool IsClosed(Curve c)
        {
            if (c is Circle) return true;
            if (c is Ellipse el) return Math.Abs(Math.Abs(el.EndParam - el.StartParam) - 2 * Math.PI) < 1e-9;
            try { if (c.Closed) return true; } catch { }
            try { return c.StartPoint.DistanceTo(c.EndPoint) < 1e-8 && c.GetDistanceAtParameter(c.EndParam) > 1e-6; } catch { return false; }
        }

        static double AreaOf(IEnumerable<Curve> cs)
        {
            double a = 0;
            foreach (var c in cs) try { a += Math.Abs(c.Area); } catch { }
            return a;
        }

        static List<Curve> Try(Curve c, double d)
        {
            try
            {
                var col = c.GetOffsetCurves(d);
                return col.Cast<DBObject>().OfType<Curve>().ToList();
            }
            catch { return new List<Curve>(); }
        }

        // Khép kín: chọn bên theo diện tích (vào trong = nhỏ hơn gốc), giữ đủ các mảnh khi offset vào bị tách đôi
        static List<Curve> OffsetOne(Curve c, double d, bool closed)
        {
            double ad = Math.Abs(d);
            if (c is Circle ci)
            {
                double r = ci.Radius + d;
                return r > 1e-9 ? new List<Curve> { new Circle(ci.Center, ci.Normal, r) } : new List<Curve>();
            }
            if (c is Arc ar)
            {
                double r = ar.Radius + d;
                return r > 1e-9 ? new List<Curve> { new Arc(ar.Center, ar.Normal, r, ar.StartAngle, ar.EndAngle) } : new List<Curve>();
            }
            var a = Try(c, ad);
            var b = Try(c, -ad);
            if (!closed)
            {
                // đường hở: không có trong / ngoài -> cả 2 bên
                return a.Concat(b).ToList();
            }
            double a0 = 0;
            try { a0 = Math.Abs(c.Area); } catch { }
            double aa = AreaOf(a), ab = AreaOf(b);
            bool wantIn = d < 0;
            List<Curve> keep;
            if (a.Count > 0 && b.Count > 0) keep = (aa < ab) == wantIn ? a : b;
            else
            {
                // chỉ 1 bên ra kết quả: kiểm tra đúng bên mới lấy (bản LISP lấy luôn, có khi ra sai bên)
                var one = a.Count > 0 ? a : b;
                double ao = a.Count > 0 ? aa : ab;
                keep = one.Count > 0 && (ao < a0) == wantIn ? one : new List<Curve>();
            }
            foreach (var x in a.Concat(b)) if (!keep.Contains(x)) x.Dispose();
            return keep;
        }
    }
}
