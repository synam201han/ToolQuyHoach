using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using ToolQuyHoach.Common;

namespace ToolQuyHoach.Commands
{
    // Cài đặt lệnh XTB (lưu %APPDATA%\ToolQuyHoach\xtb.xml)
    public class XtbSettings
    {
        public int Cell = 0;       // ô số: 0 số thật (tính được), 1 chữ dấu phẩy, 2 chữ dấu chấm, 3 chữ giữ nguyên
        public int Src = 0;        // tem link hatch: 0 số đang hiện trong tem, 1 số theo hatch đang link
        public int Dec = 0;        // số lẻ khi lấy theo hatch: 0 theo tem, 1.. = 0, 1, 2, 3, 4 số lẻ

        // Chế độ ghi chữ: đổi dấu thập phân của chuỗi là số; chữ giữ nguyên
        public string FixSep(string v)
        {
            if (Cell != 1 && Cell != 2) return v;
            if (!NumText.Parse(v, out double d, out int dec, out _, out _)) return v;
            return NumText.Format(d, dec, Cell == 1 ? ',' : '.', false);
        }
    }

    // Ghi bảng ra sheet Excel
    internal static class XtbTable
    {
        // cột luôn ghi dạng chữ: mã đối tượng, tên block, ký hiệu lô
        static readonly Regex RxText = new Regex(@"^(HANDLE|BlockName)$|KY\s*HIEU", RegexOptions.IgnoreCase);

        // asNumber: cột toàn số ghi số thật để Excel tính được (dấu hiển thị theo cài đặt Windows);
        // cột có chữ ghi dạng chữ, giữ nguyên "01", "A1"...
        public static void Write(dynamic sht, List<string> cols, List<Dictionary<int, string>> rows, bool asNumber)
        {
            int nr = rows.Count + 1, nc = cols.Count;
            var arr = new object[nr, nc];
            for (int c = 0; c < nc; c++) arr[0, c] = cols[c];
            dynamic hdr = sht.Range[sht.Cells[1, 1], sht.Cells[1, nc]];
            hdr.NumberFormat = "@";
            for (int c = 0; c < nc; c++)
            {
                var vals = rows.Select(r => r.TryGetValue(c, out var v) ? v : null).ToList();
                var nonEmpty = vals.Where(v => !string.IsNullOrWhiteSpace(v)).ToList();
                int dec = 0;
                bool thou = false;
                bool numCol = asNumber && !RxText.IsMatch(cols[c]) && nonEmpty.Count > 0 && nonEmpty.All(v =>
                {
                    if (!NumText.Parse(v, out _, out int d, out bool t, out _)) return false;
                    dec = System.Math.Max(dec, d);
                    thou |= t;
                    return true;
                });
                for (int r = 0; r < rows.Count; r++)
                {
                    string v = vals[r];
                    if (string.IsNullOrWhiteSpace(v)) { arr[r + 1, c] = numCol ? null : v; continue; }
                    arr[r + 1, c] = numCol && NumText.Parse(v, out double d, out _, out _, out _) ? (object)d : v;
                }
                if (rows.Count == 0) continue;
                dynamic rng = sht.Range[sht.Cells[2, c + 1], sht.Cells[nr, c + 1]];
                if (!numCol) { rng.NumberFormat = "@"; continue; }
                // mã định dạng phải theo dấu của Excel trên máy (Việt Nam: "0,00"), không thì 1,4 hiện thành 001
                dynamic app = sht.Application;
                string ds = app.International[3], ts = app.International[4];   // xlDecimalSeparator, xlThousandsSeparator
                rng.NumberFormatLocal = (thou ? "#" + ts + "##0" : "0") + (dec > 0 ? ds + new string('0', dec) : "");
            }
            dynamic all = sht.Range[sht.Cells[1, 1], sht.Cells[nr, nc]];
            all.Value2 = arr;          // ghi cả bảng 1 lần
            sht.Columns.AutoFit();
        }
    }

    internal sealed class XtbForm : Form
    {
        public XtbForm(XtbSettings s)
        {
            FormKit.Setup(this, "Xuất bảng ra Excel (XTB)");
            var root = new TableLayoutPanel { ColumnCount = 1, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink };
            var g = FormKit.Grid();
            var cCell = FormKit.Combo(g, "Ô chứa số:", new[]
            {
                "Thành số tính toán - dùng được công thức (dấu theo Windows)", "Chữ, dấu phẩy (12,50)", "Chữ, dấu chấm (12.50)", "Chữ, giữ nguyên như trong bản vẽ"
            }, s.Cell, 340);
            var cSrc = FormKit.Combo(g, "Số của tem link Hatch:", new[] { "Số đang hiện trong tem", "Số theo Hatch đang link" }, s.Src, 320);
            var cDec = FormKit.Combo(g, "Số lẻ khi lấy theo Hatch:", new[] { "Theo tem", "0", "1", "2", "3", "4" }, s.Dec, 320);
            FormKit.Note(g, "Số theo Hatch: đọc lại diện tích của Hatch / Polyline mà tem đang link. Tem không link, hoặc Hatch đã xóa, thì giữ số đang hiện.");
            cSrc.SelectedIndexChanged += (o, e) => cDec.Enabled = cSrc.SelectedIndex == 1;
            cDec.Enabled = s.Src == 1;
            root.Controls.Add(FormKit.Group("Tùy chọn xuất", g));
            root.Controls.Add(FormKit.OkCancel(this, () =>
            {
                s.Cell = cCell.SelectedIndex;
                s.Src = cSrc.SelectedIndex;
                s.Dec = cDec.SelectedIndex;
            }));
            Controls.Add(root);
            Theme.Apply(this);
        }
    }
}
