using System;
using System.Drawing;
using System.Globalization;
using System.Windows.Forms;

namespace ToolQuyHoach.Common
{
    // Bộ hàm dựng hộp thoại dạng lưới "nhãn | ô nhập" trong các khung nhóm
    internal static class FormKit
    {
        public static void Setup(Form f, string title)
        {
            f.Text = title;
            f.Font = new Font("Segoe UI", 9f);
            f.FormBorderStyle = FormBorderStyle.FixedDialog;
            f.StartPosition = FormStartPosition.CenterScreen;
            f.MaximizeBox = f.MinimizeBox = false;
            f.ShowInTaskbar = false;
            f.AutoSize = true;
            f.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            f.Padding = new Padding(8);
        }

        public static TableLayoutPanel Grid() =>
            new TableLayoutPanel { ColumnCount = 2, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Location = new Point(8, 20) };

        public static GroupBox Group(string title, TableLayoutPanel g)
        {
            var b = new GroupBox { Text = Esc(title), AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(6) };
            b.Controls.Add(g);
            return b;
        }

        public static void Label(TableLayoutPanel g, string text) =>
            g.Controls.Add(new Label { Text = text, AutoSize = true, Anchor = AnchorStyles.Left, UseMnemonic = false });

        // "&" là ký tự phím tắt của WinForms -> viết đôi để hiện đúng
        static string Esc(string s) => s?.Replace("&", "&&");

        public static TextBox Row(TableLayoutPanel g, string label, string value, int width)
        {
            Label(g, label);
            var t = new TextBox { Text = value, Width = width };
            g.Controls.Add(t);
            return t;
        }

        public static ComboBox Combo(TableLayoutPanel g, string label, string[] items, int idx, int width)
        {
            var c = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = width };
            c.Items.AddRange(items);
            c.SelectedIndex = Math.Max(0, Math.Min(items.Length - 1, idx));
            if (label != null) Label(g, label);
            g.Controls.Add(c);
            if (label == null) g.SetColumnSpan(c, 2);
            return c;
        }

        public static CheckBox Check(TableLayoutPanel g, string text, bool val)
        {
            var c = new CheckBox { Text = Esc(text), Checked = val, AutoSize = true };
            g.Controls.Add(c);
            g.SetColumnSpan(c, 2);
            return c;
        }

        public static void Note(TableLayoutPanel g, string text)
        {
            var l = new Label { Text = text, AutoSize = true, ForeColor = Theme.Muted, MaximumSize = new Size(420, 0), UseMnemonic = false };
            g.Controls.Add(l);
            g.SetColumnSpan(l, 2);
        }

        // Thanh nút OK / Hủy căn phải
        public static FlowLayoutPanel OkCancel(Form f, Action onOk)
        {
            var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, Width = 90 };
            var cancel = new Button { Text = "Hủy", DialogResult = DialogResult.Cancel, Width = 90 };
            ok.Click += (o, e) => onOk();
            var btns = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Anchor = AnchorStyles.Right };
            btns.Controls.Add(cancel);
            btns.Controls.Add(ok);
            f.AcceptButton = ok;
            f.CancelButton = cancel;
            return btns;
        }

        // Đọc số, chấp nhận cả dấu phẩy thập phân và ký tự %
        public static bool TryNum(string s, out double d) =>
            double.TryParse((s ?? "").Replace("%", "").Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out d);

        public static double Num(TextBox t, double fallback) => TryNum(t.Text, out var d) ? d : fallback;

        // Số -> chuỗi dec số lẻ, dấu phẩy thập phân (12,50)
        public static string CommaNum(double v, int dec) =>
            v.ToString("F" + Math.Max(0, dec), CultureInfo.InvariantCulture).Replace('.', ',');
    }
}
