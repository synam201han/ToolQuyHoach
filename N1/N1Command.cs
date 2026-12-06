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

[assembly: CommandClass(typeof(ToolQuyHoach.N1.N1Commands))]

namespace ToolQuyHoach.N1
{
    public class N1Commands
    {
        // N1: ghi diện tích & thông số quy hoạch vào block (Field tự cập nhật)
        [CommandMethod("N1")]
        public void N1()
        {
            var doc = AcApp.DocumentManager.MdiActiveDocument;
            var s = SettingsStore.Load<N1Settings>("n1");
            using (var f = new N1Form(s))
                if (AcApp.ShowModalDialog(f) != System.Windows.Forms.DialogResult.OK) return;
            SettingsStore.Save("n1", s);
            try { new N1Run(doc, s).Run(); }
            catch (System.Exception ex) { doc.Editor.WriteMessage("\nLỗi: " + ex.Message); }
        }
    }

    // Thứ tự Attribute trong block: 0 Ký hiệu | 1 Diện tích | 2 Tầng cao | 3 Mật độ | 4 Hệ số SDĐ
    internal sealed class N1Run
    {
        readonly Document doc;
        readonly Database db;
        readonly Editor ed;
        readonly N1Settings s;
        readonly int padLen, startNum;
        int counter;
        ObjectId blkId;

        static readonly string[] BoundaryTypes = { "HATCH,LWPOLYLINE,POLYLINE" };

        public N1Run(Document doc, N1Settings s)
        {
            this.doc = doc;
            db = doc.Database;
            ed = doc.Editor;
            this.s = s;
            string st = string.IsNullOrWhiteSpace(s.StartStr) ? "1" : s.StartStr.Trim();
            padLen = st.StartsWith("0") ? st.Length : 0;     // "01" -> 2 chữ số
            startNum = Tkl.G.Atoi(st);
            counter = startNum;
        }

        // ---------------------------- tiện ích ----------------------------

        // Số -> chuỗi dec số lẻ, dấu phẩy thập phân (giống bản LISP)
        static string Num(double v, int dec) => FormKit.CommaNum(v, dec);

        string Pad(int n) => n.ToString().PadLeft(padLen, '0');
        string NameOf(int n) => s.Prefix + Pad(n) + s.Suffix;
        void Msg(string m) => ed.WriteMessage("\n" + m);

        static string IdStr(ObjectId id) => id.OldIdPtr.ToInt64().ToString(CultureInfo.InvariantCulture);

        string AreaFmt() => "%lu2%pr" + s.Dec + (s.Ha ? "%ct8[0.0001]" : "") + "%ds44";

        // Field diện tích: 1 vùng -> AcObjProp ; nhiều vùng -> AcExpr cộng tổng
        string AreaField(List<ObjectId> ids)
        {
            if (ids.Count == 1)
                return $"%<\\AcObjProp Object(%<\\_ObjId {IdStr(ids[0])}>%).Area \\f \"{AreaFmt()}\">%";
            var expr = string.Join(" + ", ids.Select(id => $"%<\\AcObjProp Object(%<\\_ObjId {IdStr(id)}>%).Area>%"));
            return $"%<\\AcExpr ({expr}) \\f \"{AreaFmt()}\">%";
        }

        // Field hệ số SDĐ = Tầng cao x Mật độ / 100 (đọc từ 2 Attribute của chính block)
        string HsField(ObjectId tc, ObjectId md) =>
            $"%<\\AcExpr (%<\\AcObjProp Object(%<\\_ObjId {IdStr(tc)}>%).TextString>% * " +
            $"%<\\AcObjProp Object(%<\\_ObjId {IdStr(md)}>%).TextString>% / 100) \\f \"%lu2%pr{s.DecHs}%ds44\">%";

        static void SetField(Transaction tr, AttributeReference a, string code)
        {
            if (a.HasFields) a.RemoveField();
            var f = new Field(code);
            a.SetField(f);
            tr.AddNewlyCreatedDBObject(f, true);
            try { f.Evaluate(); } catch { }
        }

        static void SetStatic(AttributeReference a, string text)
        {
            if (a.HasFields) a.RemoveField();
            a.TextString = text;
        }

        static double? AreaOf(Entity e)
        {
            try
            {
                switch (e)
                {
                    case Hatch h: return h.Area;
                    case Polyline _:
                    case Polyline2d _:
                    case Polyline3d _: return ((Curve)e).Area;
                }
            }
            catch { }
            return null;
        }

        static bool IsBoundary(Entity e) => e is Hatch || e is Polyline || e is Polyline2d || e is Polyline3d;

        static List<AttributeReference> Atts(Transaction tr, BlockReference br, OpenMode mode) =>
            br.AttributeCollection.Cast<ObjectId>()
              .Select(id => tr.GetObject(id, mode) as AttributeReference).Where(a => a != null).ToList();

        static Point3d Center(Extents3d ex) =>
            new Point3d((ex.MinPoint.X + ex.MaxPoint.X) / 2, (ex.MinPoint.Y + ex.MaxPoint.Y) / 2, 0);

        Point3d ToWcs(Point3d p) => p.TransformBy(ed.CurrentUserCoordinateSystem);

        // Hệ số SDĐ tĩnh tính lại từ Tầng cao + Mật độ đang ghi trong block
        void HsStaticFromBlock(List<AttributeReference> a)
        {
            if (FormKit.TryNum(a[2].TextString, out var tc) && FormKit.TryNum(a[3].TextString, out var md) && tc > 0 && md > 0)
                SetStatic(a[4], Num(tc * (md > 1.0 ? md / 100.0 : md), s.DecHs));
            else if (a[4].HasFields) SetStatic(a[4], a[4].TextString);
        }

        const string TemplateName = "TEM-N1";

        // Block mẫu TEM-N1 (layer 0), tạo nếu bản vẽ chưa có. Hình tròn R = 6, Wipeout che nền bên dưới,
        // điểm chèn = tâm tròn:
        //        KYHIEU
        //   ───────────────
        //       DIENTICH
        //   ───────┬───────
        //      TC  │  MD
        //   ───────┴───────
        //         HSD
        ObjectId EnsureTemplate()
        {
            using (var tr = db.TransactionManager.StartTransaction())
            {
                var bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
                if (bt.Has(TemplateName)) { var id0 = bt[TemplateName]; tr.Commit(); return id0; }

                var btr = new BlockTableRecord { Name = TemplateName, Origin = Point3d.Origin };
                bt.UpgradeOpen();
                var id = bt.Add(btr);
                tr.AddNewlyCreatedDBObject(btr, true);

                void Add(Entity e)
                {
                    e.Layer = "0";
                    btr.AppendEntity(e);
                    tr.AddNewlyCreatedDBObject(e, true);
                }
                const double R = 6, y1 = 2.4, y2 = -0.3, y3 = -2.8;
                double Half(double y) => Math.Sqrt(R * R - y * y);     // nửa dây cung tại cao độ y

                // Wipeout thêm vào đầu tiên -> nằm dưới cùng trong block, che hatch/nét bên dưới
                const int n = 72;
                double rw = R / Math.Cos(Math.PI / n);                // đa giác ngoại tiếp -> phủ kín hình tròn
                var wo = CadKit.NewWipeout(Enumerable.Range(0, n).Select(i =>
                    new Point2d(rw * Math.Cos(2 * Math.PI * i / n), rw * Math.Sin(2 * Math.PI * i / n))), Msg);
                if (wo != null) Add(wo);

                Add(new Circle(Point3d.Origin, Vector3d.ZAxis, R));
                Add(new Line(new Point3d(-Half(y1), y1, 0), new Point3d(Half(y1), y1, 0)));
                Add(new Line(new Point3d(-Half(y2), y2, 0), new Point3d(Half(y2), y2, 0)));
                Add(new Line(new Point3d(-Half(y3), y3, 0), new Point3d(Half(y3), y3, 0)));
                Add(new Line(new Point3d(0, y2, 0), new Point3d(0, y3, 0)));

                // thứ tự Attribute = thứ tự N1 đọc: Ký hiệu | Diện tích | Tầng cao | Mật độ | Hệ số SDĐ
                void Att(string tag, string prompt, string def, double x, double y, double h)
                {
                    var ad = new AttributeDefinition(new Point3d(x, y, 0), def, tag, prompt, db.Textstyle)
                    {
                        Height = h,
                        Justify = AttachmentPoint.MiddleCenter,
                        AlignmentPoint = new Point3d(x, y, 0)
                    };
                    Add(ad);
                }
                Att("KYHIEU", "Ký hiệu lô", "01", 0, 3.75, 1.8);
                Att("DIENTICH", "Diện tích", "0", 0, 1.05, 1.5);
                Att("TANGCAO", "Tầng cao", "", -2.75, -1.55, 1.5);
                Att("MD", "Mật độ XD (%)", "", 2.75, -1.55, 1.5);
                Att("HSD", "Hệ số SDĐ", "", 0, -4.25, 1.6);

                tr.Commit();
                Msg($"Đã tạo block mẫu {TemplateName} (layer 0). Chỉnh Scale Block trong hộp thoại nếu chữ to/nhỏ quá.");
                return id;
            }
        }

        // ------------------------------ chạy ------------------------------

        public void Run()
        {
            if (s.Mode == 0 || s.Mode == 1 || s.Mode == 4)
            {
                var peo = new PromptEntityOptions($"\nChọn block mẫu (Enter = dùng block {TemplateName}): ") { AllowNone = true };
                peo.SetRejectMessage("\nPhải chọn Block.");
                peo.AddAllowedClass(typeof(BlockReference), false);
                var r = ed.GetEntity(peo);
                if (r.Status == PromptStatus.None) blkId = EnsureTemplate();
                else if (r.Status != PromptStatus.OK) { Msg("Đã hủy lệnh."); return; }
                else
                    using (var tr = db.TransactionManager.StartTransaction())
                    {
                        var br = (BlockReference)tr.GetObject(r.ObjectId, OpenMode.ForRead);
                        blkId = br.IsDynamicBlock ? br.DynamicBlockTableRecord : br.BlockTableRecord;
                        tr.Commit();
                    }
            }

            switch (s.Mode)
            {
                case 0: ModeClick(); break;
                case 1: ModeSweep(); break;
                case 2: ModeRelink(false); break;
                case 3: ModeRelink(true); break;
                case 4: ModeMerge(); break;
                case 5: ModeUnlink(); break;
                case 6: ModeRenumber(); break;
                case 7: ModeLinkAny(); break;
            }

            if (s.Mode == 0 || s.Mode == 1 || s.Mode == 4 || s.Mode == 6)
            {
                if (counter > startNum)
                {
                    s.StartStr = Pad(counter);          // lần sau đánh số tiếp
                    SettingsStore.Save("n1", s);
                }
                Msg("Hoàn tất. Số cuối: " + Pad(counter - 1));
            }
            ed.Regen();
        }

        // Chế độ 1: click từng lô, tâm block = điểm click
        void ModeClick()
        {
            while (true)
            {
                var peo = new PromptEntityOptions($"\nClick ranh giới lô đất số {Pad(counter)} (Enter để kết thúc): ") { AllowNone = true };
                var r = ed.GetEntity(peo);
                if (r.Status != PromptStatus.OK) break;
                if (!CheckBoundary(r.ObjectId)) continue;
                Insert(new List<ObjectId> { r.ObjectId }, ToWcs(r.PickedPoint));
            }
        }

        bool CheckBoundary(ObjectId id)
        {
            using (var tr = db.TransactionManager.StartTransaction())
            {
                bool ok = IsBoundary((Entity)tr.GetObject(id, OpenMode.ForRead));
                tr.Commit();
                if (!ok) Msg("[Lỗi] Chọn đúng Hatch hoặc Polyline kín!");
                return ok;
            }
        }

        ObjectId[] SelectBoundaries(string msg)
        {
            var r = ed.GetSelection(new PromptSelectionOptions { MessageForAdding = msg },
                                    new SelectionFilter(new[] { new TypedValue((int)DxfCode.Start, BoundaryTypes[0]) }));
            return r.Status == PromptStatus.OK ? PreferHatch(r.Value.GetObjectIds()) : null;
        }

        // Hatch và polyline kín trùng nhau (polyline là bo của hatch) -> chỉ lấy hatch
        ObjectId[] PreferHatch(ObjectId[] ids)
        {
            var hats = new List<(ObjectId id, Tkl.Box bx, double? ar)>();
            var pls = new List<(ObjectId id, Tkl.Box bx, double ar)>();
            var keep = new HashSet<ObjectId>();
            using (var tr = db.TransactionManager.StartTransaction())
            {
                foreach (var id in ids)
                {
                    var e = (Entity)tr.GetObject(id, OpenMode.ForRead);
                    var a = AreaOf(e);
                    Tkl.Box bx;
                    try { var ex = e.GeometricExtents; bx = new Tkl.Box(ex.MinPoint.X, ex.MinPoint.Y, ex.MaxPoint.X, ex.MaxPoint.Y); }
                    catch { keep.Add(id); continue; }
                    if (e is Hatch) { keep.Add(id); hats.Add((id, bx, a)); }
                    else if (a.HasValue) pls.Add((id, bx, a.Value));
                    else keep.Add(id);
                }
                tr.Commit();
            }
            int nDrop = 0, nBad = 0;
            foreach (var p in pls)
            {
                double tol = Math.Max(0.01, 1e-3 * Math.Max(p.bx.MaxX - p.bx.MinX, p.bx.MaxY - p.bx.MinY));
                var h = hats.FirstOrDefault(q => keep.Contains(q.id) && Tkl.CadGeom.SameShape(q.bx, q.ar ?? p.ar, p.bx, p.ar, tol));
                if (h.id.IsNull) { keep.Add(p.id); continue; }
                if (h.ar.HasValue) nDrop++;                        // lấy hatch
                else { keep.Remove(h.id); keep.Add(p.id); nBad++; } // hatch lỗi không ra diện tích -> lấy polyline
            }
            if (nDrop > 0) Msg($"-> Bỏ {nDrop} polyline trùng với hatch (lấy hatch).");
            if (nBad > 0) Msg($"-> {nBad} hatch không tính được diện tích -> lấy polyline trùng với nó.");
            var set = new HashSet<ObjectId>(keep);
            return ids.Where(set.Contains).ToArray();     // giữ thứ tự chọn
        }

        ObjectId[] SelectBlocks(string msg)
        {
            var r = ed.GetSelection(new PromptSelectionOptions { MessageForAdding = msg },
                                    new SelectionFilter(new[] { new TypedValue((int)DxfCode.Start, "INSERT") }));
            return r.Status == PromptStatus.OK ? r.Value.GetObjectIds() : null;
        }

        // Chế độ 2: quét toàn bộ, tâm block = tâm khung bao
        void ModeSweep()
        {
            var ids = SelectBoundaries("\nQuét chọn đối tượng ranh giới: ");
            if (ids == null) return;
            // đánh số theo DÃY LÔ thật (như N2), đặt block vào tâm lô (điểm chắc chắn nằm trong lô)
            var lots = new List<N2.N2Run.Lot>();
            var rest = new List<ObjectId>();
            using (var tr = db.TransactionManager.StartTransaction())
            {
                foreach (var id in ids)
                {
                    var l = N2.N2Run.ReadLot(tr, id);
                    if (l != null) lots.Add(l); else rest.Add(id);
                }
                tr.Commit();
            }
            if (lots.Count > 1)
                try { lots = N2.N2Run.Order(lots); } catch { }
            foreach (var l in lots)
                Insert(new List<ObjectId> { l.Id }, new Point3d(l.C.X, l.C.Y, 0));
            foreach (var id in rest)
            {
                Point3d c;
                using (var tr = db.TransactionManager.StartTransaction())
                {
                    try { c = Center(((Entity)tr.GetObject(id, OpenMode.ForRead)).GeometricExtents); }
                    catch { continue; }
                    tr.Commit();
                }
                Insert(new List<ObjectId> { id }, c);
            }
        }

        // Chế độ 5: gộp nhiều vùng -> 1 block (Field cộng tổng)
        void ModeMerge()
        {
            while (true)
            {
                var ids = SelectBoundaries($"\nChọn các Hatch/Pline cần GỘP cho lô số {Pad(counter)} (Enter để kết thúc): ");
                if (ids == null) break;
                Msg(ids.Length < 2 ? "[Lưu ý] Chỉ chọn 1 đối tượng -> tính như lô đơn."
                                   : $"-> Đã chọn {ids.Length} vùng để gộp diện tích.");
                Point3d? center = null;
                using (var tr = db.TransactionManager.StartTransaction())
                {
                    Extents3d? all = null;
                    foreach (var id in ids)
                    {
                        var e = (Entity)tr.GetObject(id, OpenMode.ForRead);
                        e.Highlight();          // tô sáng vùng đã chọn trong lúc chọn điểm đặt
                        try
                        {
                            var ex = e.GeometricExtents;
                            if (all.HasValue) { var a = all.Value; a.AddExtents(ex); all = a; } else all = ex;
                        }
                        catch { }
                    }
                    if (all.HasValue) center = Center(all.Value);
                    tr.Commit();
                }
                var pr = ed.GetPoint(new PromptPointOptions("\nChọn điểm đặt Block <Enter = Tâm vùng chọn>: ") { AllowNone = true });
                using (var tr = db.TransactionManager.StartTransaction())
                {
                    foreach (var id in ids) ((Entity)tr.GetObject(id, OpenMode.ForRead)).Unhighlight();
                    tr.Commit();
                }
                if (pr.Status == PromptStatus.Cancel) break;
                var pt = pr.Status == PromptStatus.OK ? ToWcs(pr.Value) : center ?? Point3d.Origin;
                Insert(ids.ToList(), pt);
            }
        }

        // Chèn block mẫu tại pt (WCS), ghi Ký hiệu + Diện tích (+ Tầng cao, Mật độ, Hệ số SDĐ)
        void Insert(List<ObjectId> boundaries, Point3d pt)
        {
            using (var tr = db.TransactionManager.StartTransaction())
            {
                var objs = new List<ObjectId>();
                double sum = 0;
                int bad = 0;
                foreach (var id in boundaries)
                {
                    var a = AreaOf((Entity)tr.GetObject(id, OpenMode.ForRead));
                    if (a.HasValue) { objs.Add(id); sum += a.Value; } else bad++;
                }
                if (bad > 0) Msg($"[Cảnh báo] Bỏ qua {bad} đối tượng không tính được diện tích (Hatch lỗi ranh giới?).");
                if (objs.Count == 0) { Msg("[Lỗi] Không có đối tượng hợp lệ để tính diện tích!"); return; }

                string name = NameOf(counter);
                counter++;

                // chèn block theo hướng UCS hiện hành, không tự đổi tỉ lệ theo đơn vị (INSUNITS)
                var space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
                var btr = (BlockTableRecord)tr.GetObject(blkId, OpenMode.ForRead);
                var ux = Vector3d.XAxis.TransformBy(ed.CurrentUserCoordinateSystem);
                var br = new BlockReference(pt, blkId) { ScaleFactors = new Scale3d(s.Scale), Rotation = Math.Atan2(ux.Y, ux.X) };
                br.SetDatabaseDefaults();
                space.AppendEntity(br);
                tr.AddNewlyCreatedDBObject(br, true);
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

                string stat = Num(s.Ha ? sum / 10000.0 : sum, s.Dec);
                if (atts.Count >= 2)
                {
                    atts[0].TextString = name;
                    if (s.LinkData) SetField(tr, atts[1], AreaField(objs));
                    else SetStatic(atts[1], stat);
                    if (atts.Count >= 5)
                    {
                        SetStatic(atts[2], (s.TangCao ?? "").Replace(',', '.'));
                        SetStatic(atts[3], (s.MatDo ?? "").Replace(',', '.').Replace("%", ""));
                        if (s.HsMode == 0) SetField(tr, atts[4], HsField(atts[2].ObjectId, atts[3].ObjectId));
                        else if (s.HsMode == 1) SetStatic(atts[4], (s.HeSo ?? "").Replace('.', ','));
                    }
                }
                else Msg("[Lỗi] Block mẫu không có đủ Attribute!");
                foreach (var a in atts)
                    try { a.AdjustAlignment(db); } catch { }     // chữ căn giữa / phải đứng đúng chỗ
                tr.Commit();
                Msg(objs.Count > 1
                    ? $"Đã xử lý: {name} (gộp {objs.Count} vùng, tổng = {stat} {(s.Ha ? "ha" : "m2")})"
                    : "Đã xử lý: " + name);
            }
        }

        // Chế độ 3 (toStatic = false): link lại Field theo tùy chọn
        // Chế độ 4 (toStatic = true): diện tích chuyển sang số tĩnh
        void ModeRelink(bool toStatic)
        {
            while (true)
            {
                var peo = new PromptEntityOptions(toStatic ? "\nChọn Block cần ngắt link/chuyển tĩnh: "
                                                           : "\nChọn Block cần sửa/link lại (Enter để kết thúc): ") { AllowNone = true };
                peo.SetRejectMessage("\nPhải chọn Block.");
                peo.AddAllowedClass(typeof(BlockReference), false);
                var rb = ed.GetEntity(peo);
                if (rb.Status != PromptStatus.OK) break;
                var pho = new PromptEntityOptions(toStatic ? "\nChọn ranh giới để lấy diện tích tĩnh (Enter = giữ nguyên diện tích): "
                                                           : "\nChọn ranh giới Hatch/Pline (Enter = giữ nguyên diện tích): ") { AllowNone = true };
                var rh = ed.GetEntity(pho);
                if (rh.Status != PromptStatus.OK && rh.Status != PromptStatus.None) continue;
                bool keepArea = rh.Status == PromptStatus.None;
                using (var tr = db.TransactionManager.StartTransaction())
                {
                    var br = (BlockReference)tr.GetObject(rb.ObjectId, OpenMode.ForWrite);
                    var a = Atts(tr, br, OpenMode.ForWrite);
                    if (a.Count < 2) { Msg("[Lỗi] Block không có đủ Attribute!"); continue; }

                    string stat = null;
                    if (!keepArea)
                    {
                        var hEnt = (Entity)tr.GetObject(rh.ObjectId, OpenMode.ForRead);
                        if (!IsBoundary(hEnt)) { Msg("[Lỗi] Chọn đúng Hatch hoặc Polyline kín!"); continue; }
                        var area = AreaOf(hEnt);
                        stat = area.HasValue ? Num(s.Ha ? area.Value / 10000.0 : area.Value, s.Dec) : null;
                        if (!toStatic && s.LinkData) SetField(tr, a[1], AreaField(new List<ObjectId> { rh.ObjectId }));
                        else if (stat != null) SetStatic(a[1], stat);
                        else { Msg("[Lỗi] Không tính được diện tích ranh giới."); continue; }
                    }

                    if (a.Count >= 5)
                    {
                        if (s.OverTcMd)
                        {
                            SetStatic(a[2], (s.TangCao ?? "").Replace(',', '.'));
                            SetStatic(a[3], (s.MatDo ?? "").Replace(',', '.').Replace("%", ""));
                        }
                        if (s.HsMode == 0) SetField(tr, a[4], HsField(a[2].ObjectId, a[3].ObjectId));
                        else if (s.HsMode == 1) HsStaticFromBlock(a);
                    }
                    br.RecordGraphicsModified(true);
                    tr.Commit();
                    Msg(keepArea ? "-> Đã cập nhật Hệ số SDĐ (giữ nguyên diện tích)."
                        : toStatic ? "-> Đã cập nhật diện tích tĩnh: " + stat : "-> Cập nhật Block thành công!");
                }
            }
        }

        // Chế độ 8: link diện tích (1 hoặc nhiều vùng cộng tổng) vào Text / MText / Attribute bất kỳ
        void ModeLinkAny()
        {
            while (true)
            {
                var ids = SelectBoundaries("\nChọn ranh giới Hatch/Pline (nhiều vùng = cộng tổng, Enter để kết thúc): ");
                if (ids == null) break;
                var pno = new PromptNestedEntityOptions("\nChọn Text/MText hoặc Attribute nhận diện tích: ") { AllowNone = false };
                var rt = ed.GetNestedEntity(pno);
                if (rt.Status != PromptStatus.OK) continue;

                using (var tr = db.TransactionManager.StartTransaction())
                {
                    var objs = new List<ObjectId>();
                    double sum = 0;
                    foreach (var id in ids)
                    {
                        var a = AreaOf((Entity)tr.GetObject(id, OpenMode.ForRead));
                        if (a.HasValue) { objs.Add(id); sum += a.Value; }
                    }
                    if (objs.Count == 0) { Msg("[Lỗi] Không có đối tượng hợp lệ để tính diện tích!"); continue; }

                    var target = PickTarget(tr, rt);
                    if (target == null) continue;

                    string stat = Num(s.Ha ? sum / 10000.0 : sum, s.Dec);
                    if (s.LinkData) SetFieldAny(tr, target, AreaField(objs));
                    else SetTextAny(target, stat);
                    if (target is AttributeReference ar && tr.GetObject(ar.OwnerId, OpenMode.ForWrite) is BlockReference owner)
                        owner.RecordGraphicsModified(true);
                    tr.Commit();
                    Msg($"-> Đã {(s.LinkData ? "link" : "ghi")} diện tích {stat} {(s.Ha ? "ha" : "m2")}"
                        + (objs.Count > 1 ? $" (tổng {objs.Count} vùng)" : ""));
                }
            }
        }

        // Đối tượng nhận diện tích: Attribute / Text / MText được click;
        // click vào nét khác trong block -> chọn Attribute theo tên trong danh sách
        DBObject PickTarget(Transaction tr, PromptNestedEntityResult rt)
        {
            var o = tr.GetObject(rt.ObjectId, OpenMode.ForWrite);
            var cont = rt.GetContainers();
            if (o is AttributeReference) return o;
            if ((o is DBText || o is MText) && cont.Length == 0) return o;
            if (cont.Length == 0) { Msg("[Lỗi] Phải chọn Text, MText hoặc Attribute trong block!"); return null; }

            // block ngoài cùng (nằm trực tiếp trong Model/Layout) giữ các Attribute
            var br = (BlockReference)tr.GetObject(cont[cont.Length - 1], OpenMode.ForRead);
            var atts = Atts(tr, br, OpenMode.ForWrite);
            if (atts.Count == 0) { Msg("[Lỗi] Block này không có Attribute nào để link!"); return null; }
            int k = ListPicker.Pick("Chọn Attribute nhận diện tích", atts.Select(a => a.Tag + "  =  " + a.TextString).ToList());
            return k < 0 ? null : atts[k];
        }

        static void SetFieldAny(Transaction tr, DBObject o, string code)
        {
            if (o.HasFields) o.RemoveField();
            var f = new Field(code);
            o.SetField(f);
            tr.AddNewlyCreatedDBObject(f, true);
            try { f.Evaluate(); } catch { }
        }

        static void SetTextAny(DBObject o, string text)
        {
            if (o.HasFields) o.RemoveField();
            switch (o)
            {
                case DBText t: t.TextString = text; break;      // gồm cả AttributeReference
                case MText m: m.Contents = text; break;
            }
        }

        // Chế độ 6: ngắt toàn bộ Field của các block, giữ nguyên giá trị đang hiện
        void ModeUnlink()
        {
            var ids = SelectBlocks("\nQuét chọn Block để ngắt Link: ");
            if (ids == null) return;
            using (var tr = db.TransactionManager.StartTransaction())
            {
                foreach (var id in ids)
                {
                    var br = (BlockReference)tr.GetObject(id, OpenMode.ForRead);
                    foreach (var a in Atts(tr, br, OpenMode.ForWrite))
                        if (a.HasFields) SetStatic(a, a.TextString);
                }
                tr.Commit();
            }
            Msg($"-> Đã ngắt Link {ids.Length} Block!");
        }

        // Chế độ 7: đánh lại STT theo DÃY LÔ THẬT như N2 (lô = bo kín nhỏ nhất chứa tem, dãy xiên / cong vẫn đúng).
        // Không tìm được bo lô nào -> cách cũ: trên -> dưới, trái -> phải (gom hàng theo sai số Y)
        void ModeRenumber()
        {
            var ids = SelectBlocks("\nQuét chọn các Block cần đánh lại số: ");
            if (ids == null) return;
            if (RenumberByRows(ids)) return;
            double def = s.Scale * 3.0;
            var rt = ed.GetDouble(new PromptDoubleOptions($"\nNhập sai số tọa độ Y <{def.ToString("0.##", CultureInfo.InvariantCulture)}>: ")
                                  { AllowNone = true, AllowNegative = false });
            double tol = rt.Status == PromptStatus.OK ? rt.Value : def;
            if (rt.Status == PromptStatus.Cancel) return;
            using (var tr = db.TransactionManager.StartTransaction())
            {
                var blks = ids.Select(id => (BlockReference)tr.GetObject(id, OpenMode.ForRead))
                              .OrderByDescending(b => b.Position.Y).ToList();
                var sorted = new List<BlockReference>();
                var row = new List<BlockReference>();
                foreach (var b in blks)
                {
                    if (row.Count > 0 && Math.Abs(row[0].Position.Y - b.Position.Y) > tol)
                    {
                        sorted.AddRange(row.OrderBy(x => x.Position.X));
                        row.Clear();
                    }
                    row.Add(b);
                }
                sorted.AddRange(row.OrderBy(x => x.Position.X));
                counter = startNum;
                foreach (var b in sorted)
                {
                    var a = Atts(tr, b, OpenMode.ForWrite);
                    if (a.Count == 0) continue;
                    a[0].TextString = NameOf(counter);
                    counter++;
                }
                tr.Commit();
            }
            Msg($"-> Đã đánh lại STT {ids.Length} Block!");
        }

        bool RenumberByRows(ObjectId[] ids)
        {
            using (var tr = db.TransactionManager.StartTransaction())
            {
                var blks = ids.Select(id => tr.GetObject(id, OpenMode.ForRead) as BlockReference).Where(b => b != null).ToList();
                if (blks.Count == 0) return false;
                double x0 = blks.Min(b => b.Position.X), x1 = blks.Max(b => b.Position.X), y0 = blks.Min(b => b.Position.Y), y1 = blks.Max(b => b.Position.Y);
                // bo kín (polyline / hatch) quanh vùng tem
                var cands = new List<N2.N2Run.Lot>();
                var space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForRead);
                var cls = new[] { typeof(Polyline), typeof(Polyline2d), typeof(Hatch) }.Select(RXObject.GetClass).ToList();
                foreach (ObjectId id in space)
                {
                    if (!cls.Contains(id.ObjectClass)) continue;
                    var l = N2.N2Run.ReadLot(tr, id);
                    if (l == null || l.Bx.MaxX < x0 || l.Bx.MinX > x1 || l.Bx.MaxY < y0 || l.Bx.MinY > y1) continue;
                    cands.Add(l);
                }
                // lô của tem = bo nhỏ nhất chứa điểm chèn tem
                var lotOf = new Dictionary<BlockReference, N2.N2Run.Lot>();
                foreach (var b in blks)
                {
                    var p = new Tkl.P2(b.Position.X, b.Position.Y);
                    var l = cands.Where(c => c.Bx.Contains(p, 0) && Tkl.G.Inside(p, c.Pts)).OrderBy(c => c.Area).FirstOrDefault();
                    if (l != null) lotOf[b] = l;
                }
                if (lotOf.Count == 0) return false;
                // tem không nằm trong bo nào: coi như lô nhỏ rời quanh điểm chèn
                var lots = new List<N2.N2Run.Lot>();
                var owner = new Dictionary<N2.N2Run.Lot, List<BlockReference>>();
                foreach (var b in blks)
                {
                    if (!lotOf.TryGetValue(b, out var l))
                    {
                        double r = 0.5, x = b.Position.X, y = b.Position.Y;
                        var pts = new List<Tkl.P2> { new Tkl.P2(x - r, y - r), new Tkl.P2(x + r, y - r), new Tkl.P2(x + r, y + r), new Tkl.P2(x - r, y + r) };
                        l = new N2.N2Run.Lot { Pts = pts, Area = 4 * r * r, Bx = Tkl.Box.Of(pts), C = new Tkl.P2(x, y) };
                    }
                    if (!owner.TryGetValue(l, out var lst)) { owner[l] = lst = new List<BlockReference>(); lots.Add(l); }
                    lst.Add(b);
                }
                counter = startNum;
                foreach (var l in N2.N2Run.Order(lots))
                    foreach (var b in owner[l])
                    {
                        var a = Atts(tr, b, OpenMode.ForWrite);
                        if (a.Count == 0) continue;
                        a[0].TextString = NameOf(counter);
                        counter++;
                    }
                tr.Commit();
                Msg($"-> Đã đánh lại STT {blks.Count} Block theo dãy lô ({lotOf.Count} tem nằm trong bo lô).");
                return true;
            }
        }
    }
}
