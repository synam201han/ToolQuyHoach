using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Windows.Forms;
using ToolQuyHoach.Common;

namespace ToolQuyHoach.Tkl
{
    // Hộp thoại cài đặt TKL
    internal sealed class TklForm : Form
    {
        readonly TklSettings s;
        ComboBox cbMode, cbUnt, cbHmd, cbNhom;
        TextBox tLay, tCol, tGap, tPre, tNum, tKdc, tTxh, tPat, tHsc, tHpre,
                tCdl, tClk, tCsl, tKtol, tAtol, tVgoc, tVcanh, tBtw, tBtl;
        CheckBox cLbl, cKt, cHat, cHasc, cTkn, cTkl, cVat, cTkv, cTkp, cTkh, cXls;

        // tên block trong bản vẽ (bỏ block ẩn *, xref, layout)
        internal static List<string> BlockNames()
        {
            var res = new List<string>();
            try
            {
                var db = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument.Database;
                using (var tr = db.TransactionManager.StartTransaction())
                {
                    var bt = (Autodesk.AutoCAD.DatabaseServices.BlockTable)tr.GetObject(db.BlockTableId, Autodesk.AutoCAD.DatabaseServices.OpenMode.ForRead);
                    foreach (Autodesk.AutoCAD.DatabaseServices.ObjectId id in bt)
                    {
                        var b = (Autodesk.AutoCAD.DatabaseServices.BlockTableRecord)tr.GetObject(id, Autodesk.AutoCAD.DatabaseServices.OpenMode.ForRead);
                        if (b.IsLayout || b.IsAnonymous || b.IsFromExternalReference || b.Name.StartsWith("*")) continue;
                        res.Add(b.Name);
                    }
                    tr.Commit();
                }
            }
            catch { }
            res.Sort(StringComparer.OrdinalIgnoreCase);
            return res;
        }
        Label lHint;

        public TklForm(TklSettings settings)
        {
            s = settings;
            Text = "TKL - Bo lô + Bộ đếm lô theo mẫu PL1/PL2";
            Font = new Font("Segoe UI", 9f);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterScreen;
            MaximizeBox = MinimizeBox = false;
            ShowInTaskbar = false;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            Padding = new Padding(8);

            var root = new TableLayoutPanel { ColumnCount = 1, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Location = new Point(8, 8) };
            var tip = new ToolTip { AutoPopDelay = 20000 };

            // ---- chế độ ----
            var gMode = Grid();
            cbMode = Combo(gMode, null, new[]
            {
                "1. TẠO MỚI: quét nét bao + nét chia -> bo lô -> hatch -> thống kê",
                "2. ĐÃ CÓ NÉT BO LÔ: quét các lô có sẵn (polyline kín) -> hatch -> thống kê",
                "3. ĐÃ CÓ HATCH: quét hatch các lô -> chỉ thống kê lại (theo layer hatch)"
            }, s.Mode, 600);
            root.Controls.Add(Group("Chế độ", gMode));

            // ---- cột trái: bo lô, ghi chú, hatch, block ----
            var left = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, Margin = Padding.Empty };
            var g1 = Grid();
            tLay = T(s.Lay, 100); tCol = T(s.Col.ToString(), 36);
            Pair(g1, L("Layer nét bo:"), tLay, L("Màu:"), tCol);
            cbUnt = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 70 };
            cbUnt.Items.AddRange(new object[] { "m", "mm", "cm" });
            cbUnt.SelectedIndex = Math.Max(0, Math.Min(2, s.Unt));
            tGap = T(N(s.Gap), 40);
            Pair(g1, L("Đơn vị bản vẽ:"), cbUnt, L("Nối ảo nét hở <"), tGap);
            tip.SetToolTip(tGap, "Tự nối các chỗ hở nhỏ hơn số này. 0 = tự động (tối đa 1 m)");
            left.Controls.Add(Group("Đường biên lô", g1));

            var g2 = Grid();
            cLbl = C("Ghi tên lô", s.Lbl); tPre = T(s.Pre, 40); tNum = T(s.Num.ToString(), 40);
            Pair(g2, cLbl, L("Tiền tố:"), tPre, L("Từ số:"), tNum);
            cKt = C("Ghi kích thước", s.Kt); tKdc = T(s.Kdc.ToString(), 30);
            Pair(g2, cKt, L("Số lẻ:"), tKdc);
            tip.SetToolTip(cKt, "Ghi mã + kích thước dưới tên lô: LK 5x14, SL 9x18...");
            tTxh = T(N(s.Txh), 50);
            Pair(g2, L("Chiều cao chữ:"), tTxh);
            left.Controls.Add(Group("Ghi chú lô", g2));

            var g3 = Grid();
            cHat = C("Hatch từng lô", s.Hat);
            cbHmd = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 150 };
            cbHmd.Items.AddRange(new object[] { "Mỗi lô 1 màu", "Màu theo loại lô" });
            cbHmd.SelectedIndex = Math.Max(0, Math.Min(1, s.Hmd));
            Pair(g3, cHat, cbHmd);
            tPat = T(s.Pat, 70); tHsc = T(N(s.Hsc), 40);
            Pair(g3, L("Mẫu hatch:"), tPat, L("Tỉ lệ:"), tHsc);
            tHpre = T(s.Hpre, 70);
            Pair(g3, L("Layer, tiền tố:"), tHpre);
            tip.SetToolTip(tHpre, "Mỗi loại lô 1 layer: HATCH_LK_5x14, HATCH_LK06 (lô góc vát Bảng 1), HATCH_LK_NGOAI...");
            cHasc = Check(g3, "Hatch liên kết nét lô (chậm khi nhiều lô)", s.Hasc);
            left.Controls.Add(Group("Hatch", g3));

            // ---- cột phải: phân loại + bảng thống kê ----
            var right = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, Margin = Padding.Empty };
            var g4 = Grid();
            cTkl = Check(g4, "Đếm lô theo loại (Biệt thự / Liền kề / Song lập)", s.Tkl);
            cbNhom = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 230 };
            cbNhom.Items.AddRange(new object[] { "Tự động (theo mẫu + dãy lô)", "Tất cả là Liền kề", "Tất cả là Song lập", "Tất cả là Biệt thự đơn lập" });
            cbNhom.SelectedIndex = Math.Max(0, Math.Min(3, s.Nhom));
            Pair(g4, L("Nhóm lô:"), cbNhom);
            tCdl = T(s.Cdl, 230); tClk = T(s.Clk, 230); tCsl = T(s.Csl, 230);
            Pair(g4, L("Mẫu Đơn lập:"), tCdl);
            Pair(g4, L("Mẫu Liền kề:"), tClk);
            Pair(g4, L("Mẫu Song lập:"), tCsl);
            foreach (var x in new[] { tCdl, tClk, tCsl })
                tip.SetToolTip(x, "Mẫu điển hình PL1: rộng x dài, cách nhau dấu cách (vd 5x14 6x15 5.5x18). Lô không khớp -> dòng \"Khác\".\nLô mặt tiền 7m / 8m / 9m đứng một mình, sâu tới 16m tính vào LK 5m cùng chiều sâu.\nLô góc vát theo Bảng 1 (32 mã LK06..LK24, SL05..SL12, DL03..DL08; bỏ LK góc 2 mặt tiền) có sẵn trong tool: mặt tiền W tính cả chân vát, bước 0,5.");
            tKtol = T(N(s.Ktol), 40); tAtol = T(N(s.Atol), 40);
            Pair(g4, L("Sai số kích thước (m):"), tKtol, L("diện tích (%):"), tAtol);
            tVgoc = T(N(s.Vgoc), 40); tVcanh = T(N(s.Vcanh), 40);
            Pair(g4, L("Góc vuông lệch (độ):"), tVgoc, L("cạnh đối (%):"), tVcanh);
            tip.SetToolTip(tVgoc, "Không đủ vuông / cạnh cong / nhọn -> ngoài chuẩn hóa");
            tBtw = T(N(s.Btw), 40); tBtl = T(N(s.Btl), 40);
            Pair(g4, L("Biệt thự: rộng >= (m):"), tBtw, L("dài >= (m):"), tBtl);
            tip.SetToolTip(tBtw, "Lô lớn hơn mức này mà ngoài mẫu -> SL/ĐL khác (không vào LK). 0 = tắt");
            cVat = Check(g4, "Lô cạnh cong -> ngoài chuẩn hóa", s.Vat);
            right.Controls.Add(Group("Phân loại lô", g4));

            var g6 = Grid();
            cTkn = C("Tổng số lô", s.Tkn); cTkv = C("Vẽ bảng vào bản vẽ", s.Tkv);
            Pair(g6, cTkn, cTkv);
            cTkp = C("Chọn điểm đặt bảng", s.Tkp); cTkh = C("Hiện hộp thoại kết quả", s.Tkh);
            Pair(g6, cTkp, cTkh);
            cXls = Check(g6, "Xuất bảng thống kê ra Excel (chọn sheet / file như XTB)", s.Xls);
            right.Controls.Add(Group("Bảng thống kê", g6));

            var cols = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = Padding.Empty };
            cols.Controls.Add(left);
            cols.Controls.Add(right);
            root.Controls.Add(cols);
            // các khung trong cùng 1 cột rộng bằng nhau
            Load += (o, e) =>
            {
                foreach (var col in new[] { left, right })
                {
                    int w = 0;
                    foreach (Control c in col.Controls) w = Math.Max(w, c.Width);
                    foreach (Control c in col.Controls) c.MinimumSize = new Size(w, 0);
                }
            };
            lHint = new Label { AutoSize = true, ForeColor = Theme.Accent, Margin = new Padding(3, 6, 3, 6) };
            root.Controls.Add(lHint);

            var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, Width = 90 };
            var cancel = new Button { Text = "Hủy", DialogResult = DialogResult.Cancel, Width = 90 };
            ok.Click += (o, e) => Save();
            var btns = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Anchor = AnchorStyles.Right };
            btns.Controls.Add(cancel);
            btns.Controls.Add(ok);
            root.Controls.Add(btns);
            AcceptButton = ok;
            CancelButton = cancel;
            Controls.Add(root);

            foreach (var c in new Control[] { cbMode, cLbl, cKt, cHat, cTkn, cTkl })
            {
                if (c is CheckBox cb) cb.CheckedChanged += (o, e) => Modes();
                else ((ComboBox)c).SelectedIndexChanged += (o, e) => Modes();
            }
            Modes();
            Theme.Apply(this);
        }

        // Bật / tắt các ô phụ thuộc
        void Modes()
        {
            int m = cbMode.SelectedIndex;
            bool m3 = m == 2;
            tCol.Enabled = tGap.Enabled = m == 0;
            lHint.Text = m == 0 ? "Bấm OK rồi quét chọn NÉT BAO + NÉT CHIA LÔ."
                       : m == 1 ? "Bấm OK rồi quét chọn các LÔ ĐÃ CÓ (polyline kín)."
                       : "Bấm OK rồi quét chọn các HATCH LÔ (layer tiền tố hatch) -> chỉ thống kê lại.";
            tPre.Enabled = cLbl.Checked;
            tNum.Enabled = cLbl.Checked && !m3;
            cKt.Enabled = !m3;
            tKdc.Enabled = !m3 && cKt.Checked;
            cHat.Enabled = !m3;
            bool hat = !m3 && cHat.Checked;
            cbHmd.Enabled = tPat.Enabled = tHsc.Enabled = cHasc.Enabled = hat;
            tHpre.Enabled = m3 || hat;
            bool tk = cTkl.Checked;
            tCdl.Enabled = tClk.Enabled = tCsl.Enabled = tk;
            foreach (Control c in new Control[] { cbNhom, tKtol, tAtol, tVgoc, tVcanh, tBtw, tBtl, cVat })
                c.Enabled = tk && !m3;
            cTkv.Enabled = cTkp.Enabled = cTkh.Enabled = cXls.Enabled = cTkn.Checked || cTkl.Checked;        }

        void Save()
        {
            s.Mode = cbMode.SelectedIndex;
            s.Lay = tLay.Text.Trim();
            s.Col = I(tCol, s.Col);
            s.Unt = cbUnt.SelectedIndex;
            s.Gap = D(tGap, s.Gap);
            s.Lbl = cLbl.Checked;
            s.Pre = tPre.Text.Trim();
            s.Num = I(tNum, s.Num);
            s.Kt = cKt.Checked;
            s.Kdc = I(tKdc, s.Kdc);
            s.Txh = D(tTxh, s.Txh);
            s.Hat = cHat.Checked;
            s.Hmd = cbHmd.SelectedIndex;
            s.Pat = tPat.Text.Trim();
            s.Hsc = D(tHsc, s.Hsc);
            s.Hpre = tHpre.Text.Trim();
            s.Hasc = cHasc.Checked;
            s.Tkn = cTkn.Checked;
            s.Tkl = cTkl.Checked;
            s.Nhom = cbNhom.SelectedIndex;
            s.Cdl = tCdl.Text;
            s.Clk = tClk.Text;
            s.Csl = tCsl.Text;
            s.Ktol = D(tKtol, s.Ktol);
            s.Atol = D(tAtol, s.Atol);
            s.Vgoc = D(tVgoc, s.Vgoc);
            s.Vcanh = D(tVcanh, s.Vcanh);
            s.Btw = D(tBtw, s.Btw);
            s.Btl = D(tBtl, s.Btl);
            s.Vat = cVat.Checked;
            s.Tkv = cTkv.Checked;
            s.Tkp = cTkp.Checked;
            s.Tkh = cTkh.Checked;
            s.Xls = cXls.Checked;        }

        // ---- tiện ích dựng giao diện ----
        static string N(double v) => v.ToString(CultureInfo.InvariantCulture);

        static double D(TextBox t, double fallback) =>
            double.TryParse(t.Text.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : fallback;

        static int I(TextBox t, int fallback) => int.TryParse(t.Text.Trim(), out var v) ? v : fallback;

        static TextBox T(string v, int w) => new TextBox { Text = v ?? "", Width = w };

        static Label L(string text) => new Label { Text = text, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 6, 3, 3) };

        static CheckBox C(string text, bool val) => new CheckBox { Text = text, Checked = val, AutoSize = true, Anchor = AnchorStyles.Left };

        // 1 dòng: ô đầu ở cột 1, các ô còn lại xếp ngang ở cột 2
        static void Pair(TableLayoutPanel g, Control first, params Control[] rest)
        {
            g.Controls.Add(first);
            var f = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = Padding.Empty };
            foreach (var c in rest) f.Controls.Add(c);
            g.Controls.Add(f);
        }

        static TableLayoutPanel Grid() =>
            new TableLayoutPanel { ColumnCount = 2, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Location = new Point(8, 20) };

        static GroupBox Group(string title, TableLayoutPanel g)
        {
            var b = new GroupBox { Text = title, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(6) };
            b.Controls.Add(g);
            return b;
        }

        static void Lbl(TableLayoutPanel g, string text) =>
            g.Controls.Add(new Label { Text = text, AutoSize = true, Anchor = AnchorStyles.Left });

        static TextBox Row(TableLayoutPanel g, string label, string value, int width)
        {
            Lbl(g, label);
            var t = new TextBox { Text = value, Width = width };
            g.Controls.Add(t);
            return t;
        }

        static ComboBox Combo(TableLayoutPanel g, string label, string[] items, int idx, int width)
        {
            var c = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = width };
            c.Items.AddRange(items);
            c.SelectedIndex = Math.Max(0, Math.Min(items.Length - 1, idx));
            if (label != null) Lbl(g, label);
            g.Controls.Add(c);
            if (label == null) g.SetColumnSpan(c, 2);
            return c;
        }

        static CheckBox Check(TableLayoutPanel g, string text, bool val)
        {
            var c = new CheckBox { Text = text, Checked = val, AutoSize = true };
            g.Controls.Add(c);
            g.SetColumnSpan(c, 2);
            return c;
        }

        static void Note(TableLayoutPanel g, string text)
        {
            var l = new Label { Text = text, AutoSize = true, ForeColor = Theme.Muted, MaximumSize = new Size(420, 0) };
            g.Controls.Add(l);
            g.SetColumnSpan(l, 2);
        }
    }

    // Hộp thoại kết quả bộ đếm lô
    internal sealed class TklResultForm : Form
    {
        public TklResultForm(string l1, string l2, List<Section> sec)
        {
            Text = "TKL - Kết quả bộ đếm lô";
            Font = new Font("Segoe UI", 9f);
            StartPosition = FormStartPosition.CenterScreen;
            MinimizeBox = false;
            ShowInTaskbar = false;
            Size = new Size(860, 560);

            var top = new Label { Text = l1 + Environment.NewLine + l2, Dock = DockStyle.Top, Height = 44, Padding = new Padding(6) };
            var lv = new ListView { View = View.Details, FullRowSelect = true, GridLines = true, Dock = DockStyle.Fill };
            // ô màu loại lô ở đầu dòng
            var imgs = new ImageList { ImageSize = new Size(14, 14), ColorDepth = ColorDepth.Depth32Bit };
            int ImgOf(Color c)
            {
                var b = new Bitmap(14, 14);
                using (var g = Graphics.FromImage(b))
                {
                    g.Clear(Color.Transparent);
                    using (var br = new SolidBrush(c)) g.FillRectangle(br, 1, 1, 12, 12);
                    g.DrawRectangle(Pens.Gray, 1, 1, 11, 11);
                }
                imgs.Images.Add(b);
                return imgs.Images.Count - 1;
            }
            lv.SmallImageList = imgs;
            lv.Columns.Add("Loại", 300);
            lv.Columns.Add("Số lô", 55, HorizontalAlignment.Right);
            lv.Columns.Add("Theo hatch", 75, HorizontalAlignment.Right);
            lv.Columns.Add("Tên lô", 400);
            string Nc(int n) => n < 0 ? "-" : n.ToString();
            if (sec != null)
                foreach (var s in sec)
                {
                    var head = new ListViewItem(s.Title) { Font = new Font(Font, FontStyle.Bold), ForeColor = Theme.Accent };
                    lv.Items.Add(head);
                    foreach (var r in s.Rows)
                    {
                        var it = new ListViewItem(new[] { r.Label, r.Count.ToString(), Nc(r.NHat), r.Names200 });
                        if (!r.Rgb.IsEmpty) it.ImageIndex = ImgOf(r.Rgb);
                        // số hatch khác số lô -> tô đỏ để dễ thấy
                        if (r.NHat >= 0 && r.NHat != r.Count) it.ForeColor = Color.OrangeRed;
                        lv.Items.Add(it);
                    }
                }
            var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, Dock = DockStyle.Bottom, Height = 30 };
            AcceptButton = CancelButton = ok;
            Controls.Add(lv);
            Controls.Add(ok);
            Controls.Add(top);
            Theme.Apply(this);
        }
    }
}
