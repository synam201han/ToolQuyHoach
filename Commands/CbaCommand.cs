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

[assembly: CommandClass(typeof(ToolQuyHoach.Commands.CbaCommand))]

namespace ToolQuyHoach.Commands
{
    // Cài đặt lệnh CBA (lưu %APPDATA%\ToolQuyHoach\cba.xml)
    public class CbaSettings
    {
        public bool Blk = true, Hat = true, Lin = true, Txt = false, Cir = false;
        public double Tol = 0.001;          // sai số tọa độ coi là trùng (m)
        public bool SameLayer = false;      // chỉ tính trùng khi cùng layer
        public int Scope = 0;               // 0 quét chọn ; 1 cả không gian hiện hành
        public int Action = 0;              // 0 bôi chọn ; 1 xóa luôn
    }

    // CBA: tìm đối tượng vẽ chồng khít lên nhau, giữ bản cũ nhất, bôi chọn / xóa các bản thừa
    public class CbaCommand
    {
        sealed class Item
        {
            public ObjectId Id;
            public string Kind;     // tên hiển thị
            public string Cls;      // phải giống hệt nhau mới so tiếp
            public double MinX;
            public double[] V;      // số đo so theo sai số
            public Point3d[] Pts;   // polyline: đỉnh (Z = bulge)
            public bool Closed;
            public long H;          // handle: nhỏ = vẽ trước
            public bool Dup;
        }

        [CommandMethod("CBA", CommandFlags.Modal | CommandFlags.UsePickSet | CommandFlags.Redraw)]
        public void Cba()
        {
            var doc = AcApp.DocumentManager.MdiActiveDocument;
            var db = doc.Database;
            var ed = doc.Editor;

            var pre = ed.SelectImplied();
            var preIds = pre.Status == PromptStatus.OK ? pre.Value.GetObjectIds() : null;

            var s = SettingsStore.Load<CbaSettings>("cba");
            using (var f = new CbaForm(s, preIds != null ? preIds.Length : 0))
                if (AcApp.ShowModalDialog(f) != DialogResult.OK) return;
            SettingsStore.Save("cba", s);
            if (!(s.Blk || s.Hat || s.Lin || s.Txt || s.Cir)) { ed.WriteMessage("\nChưa chọn loại đối tượng nào."); return; }
            double tol = Math.Max(1e-9, s.Tol);

            var types = new List<string>();
            if (s.Blk) types.Add("INSERT");
            if (s.Hat) types.Add("HATCH");
            if (s.Lin) types.Add("LINE,LWPOLYLINE");
            if (s.Txt) types.Add("TEXT,MTEXT");
            if (s.Cir) types.Add("CIRCLE,ARC");
            var filter = new SelectionFilter(new[] { new TypedValue((int)DxfCode.Start, string.Join(",", types)) });

            ObjectId[] ids;
            if (preIds != null) ids = preIds;
            else if (s.Scope == 1)
            {
                using (var tr = db.TransactionManager.StartTransaction())
                {
                    var space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForRead);
                    ids = space.Cast<ObjectId>().ToArray();
                    tr.Commit();
                }
            }
            else
            {
                var res = ed.GetSelection(new PromptSelectionOptions { MessageForAdding = "\nQuét chọn vùng cần tìm đối tượng trùng: " }, filter);
                if (res.Status != PromptStatus.OK) { ed.WriteMessage("\nĐã hủy lệnh."); return; }
                ids = res.Value.GetObjectIds();
            }

            var items = new List<Item>();
            int locked = 0, erased = 0;
            var dups = new List<Item>();
            using (var tr = db.TransactionManager.StartTransaction())
            {
                foreach (var id in ids)
                {
                    var e = tr.GetObject(id, OpenMode.ForRead) as Entity;
                    if (e == null) continue;
                    var it = Make(e, s, tr);
                    if (it == null) continue;
                    it.Id = id;
                    it.H = id.Handle.Value;
                    if (s.SameLayer) it.Cls += "|" + e.Layer;
                    items.Add(it);
                }

                // so từng cặp gần nhau theo X (quét), cùng nhóm
                foreach (var grp in items.GroupBy(x => x.Cls))
                {
                    var a = grp.OrderBy(x => x.MinX).ToList();
                    for (int i = 0; i < a.Count; i++)
                    {
                        if (a[i].Dup) continue;
                        for (int j = i + 1; j < a.Count && a[j].MinX - a[i].MinX <= tol; j++)
                        {
                            if (a[j].Dup || !Same(a[i], a[j], tol)) continue;
                            // giữ bản vẽ trước (handle nhỏ)
                            if (a[j].H > a[i].H) a[j].Dup = true;
                            else { a[i].Dup = true; break; }
                        }
                    }
                }
                dups = items.Where(x => x.Dup).ToList();

                if (s.Action == 1)
                {
                    foreach (var d in dups)
                    {
                        var e = (Entity)tr.GetObject(d.Id, OpenMode.ForRead);
                        var lt = (LayerTableRecord)tr.GetObject(e.LayerId, OpenMode.ForRead);
                        if (lt.IsLocked) { locked++; continue; }
                        e.UpgradeOpen();
                        e.Erase();
                        erased++;
                    }
                }
                tr.Commit();
            }

            ed.WriteMessage($"\nĐã xét {items.Count} đối tượng.");
            if (dups.Count == 0) { ed.WriteMessage("\n>>> KHÔNG CÓ đối tượng nào bị trùng."); return; }
            string detail = string.Join(", ", dups.GroupBy(x => x.Kind).Select(g => $"{g.Key}: {g.Count()}"));
            if (s.Action == 1)
            {
                ed.WriteMessage($"\n>>> Đã XÓA {erased} đối tượng trùng ({detail}). Giữ lại bản vẽ trước. Gõ U để hoàn tác.");
                if (locked > 0) ed.WriteMessage($"\n    {locked} đối tượng nằm trên layer khóa, không xóa.");
            }
            else
            {
                ed.SetImpliedSelection(dups.Select(x => x.Id).ToArray());
                ed.WriteMessage($"\n>>> Tìm thấy {dups.Count} đối tượng TRÙNG KHÍT ({detail}), đang được chọn. Bấm Delete để xóa.");
            }
        }

        static Item Make(Entity e, CbaSettings s, Transaction tr)
        {
            double minX;
            try { minX = e.GeometricExtents.MinPoint.X; } catch { return null; }
            switch (e)
            {
                case BlockReference br when s.Blk:
                {
                    string name = br.Name;
                    try
                    {
                        if (br.IsDynamicBlock) name = ((BlockTableRecord)tr.GetObject(br.DynamicBlockTableRecord, OpenMode.ForRead)).Name;
                    }
                    catch { }
                    var p = br.Position;
                    var sc = br.ScaleFactors;
                    return new Item { Kind = "Block", Cls = "B|" + name, MinX = minX, V = new[] { p.X, p.Y, p.Z, Ang(br.Rotation), sc.X, sc.Y, sc.Z } };
                }
                case Hatch h when s.Hat:
                {
                    double area = 0;
                    try { area = h.Area; } catch { }
                    var ex = h.GeometricExtents;
                    return new Item
                    {
                        Kind = "Hatch", Cls = "H|" + h.PatternName, MinX = minX,
                        V = new[] { ex.MinPoint.X, ex.MinPoint.Y, ex.MaxPoint.X, ex.MaxPoint.Y, area }
                    };
                }
                case Line l when s.Lin:
                {
                    Point3d a = l.StartPoint, b = l.EndPoint;
                    if (b.X < a.X - 1e-12 || (Math.Abs(b.X - a.X) <= 1e-12 && b.Y < a.Y)) { var t = a; a = b; b = t; }
                    return new Item { Kind = "Line", Cls = "L", MinX = minX, V = new[] { a.X, a.Y, a.Z, b.X, b.Y, b.Z } };
                }
                case Polyline pl when s.Lin:
                {
                    int n = pl.NumberOfVertices;
                    var pts = new Point3d[n];
                    for (int i = 0; i < n; i++)
                    {
                        var q = pl.GetPoint2dAt(i);
                        pts[i] = new Point3d(q.X, q.Y, pl.GetBulgeAt(i));
                    }
                    // đỉnh cuối trùng đỉnh đầu của PL kín -> bỏ để so được với PL không lặp đỉnh
                    bool closed = pl.Closed || (n > 2 && pts[0].X == pts[n - 1].X && pts[0].Y == pts[n - 1].Y);
                    if (closed && !pl.Closed && n > 2) pts = pts.Take(n - 1).ToArray();
                    return new Item
                    {
                        Kind = "Polyline", Cls = $"P|{closed}|{pts.Length}", MinX = minX, Pts = pts, Closed = closed,
                        V = new[] { pl.Elevation, pl.Length }
                    };
                }
                case DBText t when s.Txt:
                {
                    var p = t.Position;
                    return new Item { Kind = "Text", Cls = "T|" + t.TextString, MinX = minX, V = new[] { p.X, p.Y, p.Z, t.Height, Ang(t.Rotation) } };
                }
                case MText m when s.Txt:
                {
                    var p = m.Location;
                    return new Item { Kind = "MText", Cls = "M|" + m.Contents, MinX = minX, V = new[] { p.X, p.Y, p.Z, m.TextHeight, Ang(m.Rotation) } };
                }
                case Arc a when s.Cir:
                {
                    var c = a.Center;
                    return new Item { Kind = "Arc", Cls = "A", MinX = minX, V = new[] { c.X, c.Y, c.Z, a.Radius, Ang(a.StartAngle), Ang(a.EndAngle) } };
                }
                case Circle c when s.Cir:
                {
                    var p = c.Center;
                    return new Item { Kind = "Circle", Cls = "C", MinX = minX, V = new[] { p.X, p.Y, p.Z, c.Radius } };
                }
            }
            return null;
        }

        // góc về [0, 2π), gần 2π coi là 0
        static double Ang(double a)
        {
            a %= 2 * Math.PI;
            if (a < 0) a += 2 * Math.PI;
            return 2 * Math.PI - a < 1e-6 ? 0 : a;
        }

        static bool Same(Item a, Item b, double tol)
        {
            for (int k = 0; k < a.V.Length; k++)
                if (Math.Abs(a.V[k] - b.V[k]) > tol) return false;
            if (a.Pts == null) return true;
            return SamePl(a.Pts, b.Pts, a.Closed, tol);
        }

        // 2 polyline trùng: cùng đỉnh, xét cả chiều ngược và (PL kín) đỉnh bắt đầu khác
        static bool SamePl(Point3d[] a, Point3d[] b, bool closed, double tol)
        {
            int n = a.Length;
            int segs = closed ? n : n - 1;
            for (int dir = 0; dir < 2; dir++)
                for (int st = 0; st < (closed ? n : 1); st++)
                {
                    bool ok = true;
                    for (int k = 0; k < n && ok; k++)
                    {
                        int ia, ib;     // đỉnh k của b ứng với đỉnh nào của a ; cạnh k của b ứng cạnh nào của a
                        double bulge;
                        if (dir == 0)
                        {
                            ia = (st + k) % n;
                            bulge = a[ia].Z;
                        }
                        else
                        {
                            ia = closed ? ((st - k) % n + n) % n : n - 1 - k;
                            ib = closed ? ((ia - 1) % n + n) % n : ia - 1;
                            bulge = (closed || k < segs) && ib >= 0 ? -a[ib].Z : 0;
                        }
                        if (Math.Abs(a[ia].X - b[k].X) > tol || Math.Abs(a[ia].Y - b[k].Y) > tol) ok = false;
                        else if ((closed || k < segs) && Math.Abs(bulge - b[k].Z) > 1e-6) ok = false;
                    }
                    if (ok) return true;
                }
            return false;
        }
    }

    internal sealed class CbaForm : Form
    {
        readonly CbaSettings s;
        readonly CheckBox cBlk, cHat, cLin, cTxt, cCir, cLay;
        readonly TextBox tTol;
        readonly ComboBox cScope, cAct;

        public CbaForm(CbaSettings settings, int preCount)
        {
            s = settings;
            FormKit.Setup(this, "Tìm đối tượng trùng nhau (CBA)");
            var root = new TableLayoutPanel { ColumnCount = 1, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink };

            var g1 = FormKit.Grid();
            cBlk = FormKit.Check(g1, "Block (cùng tên, điểm chèn, góc xoay, tỉ lệ)", s.Blk);
            cHat = FormKit.Check(g1, "Hatch (cùng mẫu, diện tích, khung bao)", s.Hat);
            cLin = FormKit.Check(g1, "Line / Polyline (cùng đỉnh, kể cả vẽ ngược chiều)", s.Lin);
            cTxt = FormKit.Check(g1, "Text / MText (cùng nội dung, vị trí, cỡ chữ)", s.Txt);
            cCir = FormKit.Check(g1, "Circle / Arc", s.Cir);
            root.Controls.Add(FormKit.Group("Loại đối tượng", g1));

            var g2 = FormKit.Grid();
            tTol = FormKit.Row(g2, "Sai số coi là trùng (m):", s.Tol.ToString("0.######", CultureInfo.InvariantCulture), 90);
            cLay = FormKit.Check(g2, "Chỉ tính trùng khi cùng layer", s.SameLayer);
            cScope = FormKit.Combo(g2, "Phạm vi:", new[] { "Quét chọn vùng", "Cả không gian đang vẽ" }, s.Scope, 220);
            cAct = FormKit.Combo(g2, "Kết quả:", new[] { "Bôi chọn bản trùng (tự bấm Delete)", "Xóa luôn bản trùng" }, s.Action, 220);
            FormKit.Note(g2, "Giữ lại bản vẽ trước, chỉ chọn / xóa các bản chồng lên sau.");
            if (preCount > 0)
            {
                FormKit.Note(g2, $"Đang có {preCount} đối tượng chọn sẵn: chỉ tìm trong số này.");
                cScope.Enabled = false;
            }
            root.Controls.Add(FormKit.Group("Tùy chọn", g2));

            root.Controls.Add(FormKit.OkCancel(this, Save));
            Controls.Add(root);
            Theme.Apply(this);
        }

        void Save()
        {
            s.Blk = cBlk.Checked;
            s.Hat = cHat.Checked;
            s.Lin = cLin.Checked;
            s.Txt = cTxt.Checked;
            s.Cir = cCir.Checked;
            double t = FormKit.Num(tTol, s.Tol);
            if (t > 0) s.Tol = t;
            s.SameLayer = cLay.Checked;
            s.Scope = cScope.SelectedIndex;
            s.Action = cAct.SelectedIndex;
        }
    }
}
