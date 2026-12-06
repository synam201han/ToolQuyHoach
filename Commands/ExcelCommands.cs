using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Runtime;
using ToolQuyHoach.Common;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Application;

[assembly: CommandClass(typeof(ToolQuyHoach.Commands.ExcelCommands))]

namespace ToolQuyHoach.Commands
{
    // XTB: xuất Attribute block ra Excel ; NTB1: nhập Excel cập nhật lại block (khớp theo HANDLE)
    public class ExcelCommands
    {
        [CommandMethod("XTB")]
        public void Xtb()
        {
            var doc = AcApp.DocumentManager.MdiActiveDocument;
            var ed = doc.Editor;
            var sel = ed.GetSelection(new PromptSelectionOptions { MessageForAdding = "\n>> Quét chọn các Block ký hiệu lô đất: " },
                                      new SelectionFilter(new[] { new TypedValue((int)DxfCode.Start, "INSERT") }));
            if (sel.Status != PromptStatus.OK) { AcApp.ShowAlertDialog("Chưa chọn Block hợp lệ nào!"); return; }

            var xs = SettingsStore.Load<XtbSettings>("xtb");
            using (var f = new XtbForm(xs))
                if (AcApp.ShowModalDialog(f) != System.Windows.Forms.DialogResult.OK) return;
            SettingsStore.Save("xtb", xs);
            int nHatch = 0, nLost = 0;

            // cột: HANDLE, BlockName, rồi mỗi Tag / thuộc tính dynamic gặp lần đầu thêm 1 cột
            var cols = new List<string> { "HANDLE" };
            var colIdx = new Dictionary<string, int> { ["HANDLE"] = 0 };
            var rows = new List<Dictionary<int, string>>();
            using (var tr = doc.Database.TransactionManager.StartTransaction())
            {
                foreach (var id in sel.Value.GetObjectIds())
                {
                    if (!(tr.GetObject(id, OpenMode.ForRead) is BlockReference br)) continue;
                    var row = new Dictionary<int, string> { [0] = br.Handle.ToString() };
                    void Put(string tag, string val)
                    {
                        if (!colIdx.TryGetValue(tag, out int c))
                        {
                            c = cols.Count;
                            cols.Add(tag);
                            colIdx[tag] = c;
                        }
                        row[c] = val ?? "";
                    }
                    Put("BlockName", EffectiveName(br, tr));
                    foreach (ObjectId aid in br.AttributeCollection)
                        if (tr.GetObject(aid, OpenMode.ForRead) is AttributeReference ar)
                        {
                            string val = ar.TextString;
                            if (xs.Src == 1 && ar.HasFields)
                            {
                                var area = FieldArea.Read(ar, tr, out int dec);
                                if (area.HasValue)
                                {
                                    val = FormKit.CommaNum(area.Value, xs.Dec > 0 ? xs.Dec - 1 : dec);
                                    nHatch++;
                                }
                                else if (FieldArea.IsAreaLink(ar, tr)) nLost++;
                            }
                            Put(ar.Tag, xs.FixSep(val));
                        }
                    if (br.IsDynamicBlock)
                        foreach (DynamicBlockReferenceProperty p in br.DynamicBlockReferencePropertyCollection)
                        {
                            if (p.PropertyName.StartsWith("Origin", StringComparison.Ordinal)) continue;
                            try { Put(p.PropertyName, xs.FixSep(ExcelLink.Text(p.Value))); } catch { }
                        }
                    rows.Add(row);
                }
                tr.Commit();
            }

            try
            {
                dynamic sht = PickTargetSheet(ed);
                if (sht == null) return;
                XtbTable.Write(sht, cols, rows, xs.Cell == 0);
                sht.Activate();
            }
            catch (System.Exception ex) { AcApp.ShowAlertDialog("Lỗi khi ghi Excel: " + ex.Message); return; }
            ed.WriteMessage($"\n>> XONG! Đã xuất {rows.Count} đối tượng.");
            if (xs.Src == 1)
                ed.WriteMessage($"\n>> Lấy số theo Hatch: {nHatch} tem." + (nLost > 0 ? $" {nLost} tem link Hatch đã mất -> giữ số đang hiện." : ""));
        }

        [CommandMethod("NTB1")]
        public void Ntb1()
        {
            var doc = AcApp.DocumentManager.MdiActiveDocument;
            var ed = doc.Editor;
            var db = doc.Database;
            ed.WriteMessage("\n>> Đang quét các file Excel đang mở...");

            // 1. kết nối Excel đang chạy
            dynamic xl = ExcelLink.GetRunning();
            if (xl == null) { AcApp.ShowAlertDialog("Không tìm thấy Excel đang chạy! Vui lòng mở file số liệu trước."); return; }

            List<object[]> data;
            string wbName, shtName;
            try
            {
                // 2. chọn file, chọn sheet
                dynamic wbs = xl.Workbooks;
                int nwb = wbs.Count;
                if (nwb == 0) { AcApp.ShowAlertDialog("Có Excel đang chạy nhưng không có file nào được mở!"); return; }
                int iw = 0;
                if (nwb > 1)
                {
                    var names = new List<string>();
                    for (int i = 1; i <= nwb; i++) names.Add((string)wbs[i].Name);
                    iw = ListPicker.Pick("Chọn file Excel để đồng bộ", names);
                    if (iw < 0) { ed.WriteMessage("\n>> Đã hủy lệnh."); return; }
                }
                dynamic wb = wbs[iw + 1];
                dynamic shts = wb.Worksheets;
                int nsh = shts.Count, ish = 0;
                if (nsh > 1)
                {
                    var names = new List<string>();
                    for (int i = 1; i <= nsh; i++) names.Add((string)shts[i].Name);
                    ish = ListPicker.Pick("Chọn Sheet để đồng bộ", names);
                    if (ish < 0) { ed.WriteMessage("\n>> Đã hủy lệnh."); return; }
                }
                dynamic sht = shts[ish + 1];
                wbName = wb.Name;
                shtName = sht.Name;
                ed.WriteMessage($"\n>> Đang nạp dữ liệu từ file: [{wbName}] - Sheet: [{shtName}] ...");

                // 3. đọc cả vùng dữ liệu 1 lần
                data = ToRows((object)sht.UsedRange.Value2);
            }
            catch (System.Exception ex) { AcApp.ShowAlertDialog("Lỗi khi đọc Excel: " + ex.Message); return; }

            // 4. chốt chặn: ô đầu tiên phải là HANDLE
            if (data.Count == 0 || !string.Equals(Clean(data[0][0]), "HANDLE", StringComparison.OrdinalIgnoreCase))
            {
                AcApp.ShowAlertDialog($"CẢNH BÁO: Sheet [{shtName}] không chứa cột HANDLE ở ô A1.\n" +
                                      "Có thể bạn đang chọn nhầm Sheet hoặc định dạng file bị lệch!");
                return;
            }

            // 5. tiêu đề (bỏ cột HANDLE)
            var headers = new List<(int col, string tag)>();
            for (int c = 1; c < data[0].Length; c++)
                if (data[0][c] != null) headers.Add((c, ExcelLink.Text(data[0][c]).Trim(' ')));

            // 6. đồng bộ vào bản vẽ
            int count = 0, missing = 0;
            using (var tr = db.TransactionManager.StartTransaction())
            {
                for (int r = 1; r < data.Count; r++)
                {
                    var row = data[r];
                    string hs = Clean(row[0]);
                    if (hs == "") continue;
                    var br = FindBlock(db, tr, hs);
                    if (br == null) { missing++; continue; }
                    br.UpgradeOpen();
                    var atts = br.AttributeCollection.Cast<ObjectId>()
                                 .Select(aid => tr.GetObject(aid, OpenMode.ForRead) as AttributeReference)
                                 .Where(a => a != null).ToList();
                    var dyn = br.IsDynamicBlock
                        ? br.DynamicBlockReferencePropertyCollection.Cast<DynamicBlockReferenceProperty>().ToList()
                        : new List<DynamicBlockReferenceProperty>();
                    foreach (var (col, tag) in headers)
                    {
                        string val = col < row.Length ? Clean(row[col]) : "";
                        foreach (var a in atts)
                            if (string.Equals(a.Tag, tag, StringComparison.OrdinalIgnoreCase))
                            {
                                string nv = val;
                                // ô số thật: không đổi giá trị thì giữ nguyên tem (không mất link Hatch); đổi thì ghi đúng kiểu số của tem
                                if (col < row.Length && row[col] is double d)
                                {
                                    if (NumText.Parse(a.TextString, out double old, out int dc, out _, out _)
                                        && Math.Abs(old - d) < 0.5 * Math.Pow(10, -dc)) continue;
                                    nv = NumText.FormatLike(d, a.TextString);
                                }
                                a.UpgradeOpen();
                                a.TextString = nv;
                            }
                        foreach (var p in dyn)
                            if (string.Equals(p.PropertyName, tag, StringComparison.OrdinalIgnoreCase))
                                SetDyn(p, val);
                    }
                    count++;
                }
                tr.Commit();
            }
            ed.WriteMessage($"\n>> XONG! Đã cập nhật {count} Block." +
                            (missing > 0 ? $" {missing} dòng có HANDLE không tìm thấy trong bản vẽ." : ""));
        }

        // Sheet nhận dữ liệu XTB:
        //  - có Excel đang mở file -> chọn sheet đang mở (xóa & ghi đè), thêm sheet mới vào file đó, hoặc file mới
        //  - không có -> tự mở Excel và tạo file mới
        // null = hủy / lỗi (đã báo)
        internal static dynamic PickTargetSheet(Editor ed, string title = "XTB - Chọn nơi xuất dữ liệu", bool append = false)
        {
            string how = append ? "(ghi nối tiếp)" : "(xóa & ghi đè)";
            Func<dynamic, dynamic> Prep = sh => append ? sh : ClearSheet(sh);
            dynamic xl = ExcelLink.GetRunning();
            if (xl != null && (int)xl.Workbooks.Count > 0)
            {
                var labels = new List<string>();
                var acts = new List<Func<dynamic>>();
                dynamic actWb = xl.ActiveWorkbook;
                dynamic actSh = actWb?.ActiveSheet;
                if (actSh != null)
                {
                    labels.Add($"Sheet đang chọn: {actWb.Name} › {actSh.Name}  {how}");
                    acts.Add(() => Prep(actSh));
                }
                dynamic wbs = xl.Workbooks;
                for (int i = 1; i <= (int)wbs.Count; i++)
                {
                    dynamic wb = wbs[i];
                    string wn = wb.Name;
                    labels.Add($"{wn} › [Thêm Sheet mới]");
                    acts.Add(() => wb.Worksheets.Add(After: wb.Worksheets[wb.Worksheets.Count]));
                    for (int j = 1; j <= (int)wb.Worksheets.Count; j++)
                    {
                        dynamic sh = wb.Worksheets[j];
                        labels.Add($"{wn} › {sh.Name}  {how}");
                        acts.Add(() => Prep(sh));
                    }
                }
                labels.Add("[Tạo file Excel mới]");
                acts.Add(() => xl.Workbooks.Add().ActiveSheet);

                int k = ListPicker.Pick(title, labels);
                if (k < 0) { ed.WriteMessage("\n>> Đã hủy lệnh."); return null; }
                xl.Visible = true;
                return acts[k]();
            }

            ed.WriteMessage("\n>> Không có file Excel đang mở -> mở bảng Excel mới...");
            if (xl == null) xl = ExcelLink.CreateNew();
            if (xl == null) { AcApp.ShowAlertDialog("Không thể kết nối Excel!"); return null; }
            xl.Visible = true;
            return xl.Workbooks.Add().ActiveSheet;
        }

        static dynamic ClearSheet(dynamic sh)
        {
            sh.Cells.Clear();          // xóa dữ liệu cũ để NTB1 không đọc nhầm dòng thừa
            return sh;
        }

        static string Clean(object v) => ExcelLink.Text(v).Trim(' ', '\'');

        static string EffectiveName(BlockReference br, Transaction tr)
        {
            var btrId = br.IsDynamicBlock ? br.DynamicBlockTableRecord : br.BlockTableRecord;
            return ((BlockTableRecord)tr.GetObject(btrId, OpenMode.ForRead)).Name;
        }

        // Handle dạng chuỗi hex -> block (null nếu không có / đã xóa / không phải block)
        static BlockReference FindBlock(Database db, Transaction tr, string hex)
        {
            if (!long.TryParse(hex, System.Globalization.NumberStyles.HexNumber, null, out long v)) return null;
            try
            {
                var id = db.GetObjectId(false, new Handle(v), 0);
                if (id.IsNull || id.IsErased) return null;
                return tr.GetObject(id, OpenMode.ForRead) as BlockReference;
            }
            catch { return null; }
        }

        // Ghi thuộc tính dynamic theo đúng kiểu dữ liệu của nó (danh sách chọn / số / chữ)
        static void SetDyn(DynamicBlockReferenceProperty p, string val)
        {
            if (p.ReadOnly) return;
            try
            {
                var allowed = p.GetAllowedValues();
                if (allowed != null && allowed.Length > 0)
                {
                    bool num = ExcelLink.TryNum(val, out double d);
                    foreach (var a in allowed)
                        if (string.Equals(ExcelLink.Text(a), val, StringComparison.OrdinalIgnoreCase)
                            || (num && a is double ad && Math.Abs(ad - d) < 1e-9))
                        {
                            p.Value = a;
                            return;
                        }
                    return;   // giá trị không có trong danh sách cho phép
                }
                switch (p.Value)
                {
                    case double _: if (ExcelLink.TryNum(val, out var dv)) p.Value = dv; break;
                    case short _: if (ExcelLink.TryNum(val, out var sv)) p.Value = (short)Math.Round(sv); break;
                    case int _: if (ExcelLink.TryNum(val, out var iv)) p.Value = (int)Math.Round(iv); break;
                    default: p.Value = val; break;
                }
            }
            catch { }
        }

        // Value2 của Excel (mảng 2 chiều gốc 1, hoặc 1 giá trị nếu chỉ 1 ô) -> danh sách dòng
        static List<object[]> ToRows(object v)
        {
            var res = new List<object[]>();
            if (v is object[,] a)
            {
                int r0 = a.GetLowerBound(0), r1 = a.GetUpperBound(0), c0 = a.GetLowerBound(1), c1 = a.GetUpperBound(1);
                for (int r = r0; r <= r1; r++)
                {
                    var row = new object[c1 - c0 + 1];
                    for (int c = c0; c <= c1; c++) row[c - c0] = a[r, c];
                    res.Add(row);
                }
            }
            else if (v != null) res.Add(new[] { v });
            return res;
        }
    }
}
