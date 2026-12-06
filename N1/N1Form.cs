using System.Drawing;
using System.Globalization;
using System.Windows.Forms;
using ToolQuyHoach.Common;

namespace ToolQuyHoach.N1
{
    // Cài đặt lệnh N1 (lưu %APPDATA%\ToolQuyHoach\n1.xml)
    public class N1Settings
    {
        public bool Ha = false;            // false = m2, true = ha
        public int Dec = 2;                // số lẻ diện tích
        public string StartStr = "1";      // số bắt đầu ("01" -> giữ số 0 đứng đầu)
        public string Prefix = "", Suffix = "";
        public double Scale = 1.0;
        public int Mode = 0;               // 0..6
        public bool LinkData = true;       // Field diện tích
        public string TangCao = "", MatDo = "", HeSo = "";
        public int HsMode = 0;             // 0 = Field, 1 = số tĩnh, 2 = giữ nguyên
        public bool OverTcMd = false;      // chế độ 3/4: ghi đè Tầng cao & Mật độ theo hộp thoại
        public int DecHs = 2;              // số lẻ hệ số SDĐ
    }

    internal sealed class N1Form : Form
    {
        readonly N1Settings s;
        readonly RadioButton rM2, rHa;
        readonly ComboBox cbDec, cbDecHs, cbMode, cbHsMode;
        readonly TextBox tTc, tMd, tHs, tStart, tScale, tPre, tSuf;
        readonly CheckBox cLink, cOverTcMd;

        public static readonly string[] HsModes =
        {
            "Link Field (tự cập nhật theo Tầng & Mật độ)",
            "Số tĩnh (Tầng x Mật độ, không link)",
            "Giữ nguyên (không ghi Hệ số SDĐ)"
        };

        public static readonly string[] Modes =
        {
            "1. Tạo mới: Click từng lô (Tâm = Điểm click)",
            "2. Tạo mới: Quét toàn bộ (Tâm tự động)",
            "3. Sửa lỗi: Link lại Hatch & cập nhật Hệ số SDĐ theo tùy chọn",
            "4. Sửa lỗi: Cập nhật Hatch & Chuyển sang số tĩnh",
            "5. Gộp diện tích: Chọn nhiều Hatch -> 1 Block (Cộng tổng)",
            "6. Ngắt Link: Quét chọn hàng loạt Block",
            "7. Đánh lại STT: Trái -> Phải, Trên -> Xuống",
            "8. Link diện tích vào Text / MText / Attribute bất kỳ"
        };

        public N1Form(N1Settings settings)
        {
            s = settings;
            FormKit.Setup(this, "Cài đặt diện tích & Thông số quy hoạch (N1)");
            var root = new TableLayoutPanel { ColumnCount = 1, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Location = new Point(8, 8) };

            var row1 = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Margin = Padding.Empty };
            var g1 = FormKit.Grid();
            var radios = new FlowLayoutPanel { AutoSize = true, Margin = Padding.Empty };
            rM2 = new RadioButton { Text = "m²", AutoSize = true, Checked = !s.Ha };
            rHa = new RadioButton { Text = "ha", AutoSize = true, Checked = s.Ha };
            radios.Controls.Add(rM2);
            radios.Controls.Add(rHa);
            FormKit.Label(g1, "Đơn vị:");
            g1.Controls.Add(radios);
            cbDec = FormKit.Combo(g1, "Số lẻ:", new[] { "0", "1", "2", "3", "4", "5", "6" }, s.Dec, 60);
            row1.Controls.Add(FormKit.Group("Đơn vị & Làm tròn", g1));

            var g2 = FormKit.Grid();
            tTc = FormKit.Row(g2, "Tầng cao:", s.TangCao, 80);
            tMd = FormKit.Row(g2, "Mật độ XD (%):", s.MatDo, 80);
            tHs = FormKit.Row(g2, "Hệ số SDĐ:", s.HeSo, 80);
            cbDecHs = FormKit.Combo(g2, "Số lẻ HSSDĐ:", new[] { "0", "1", "2", "3", "4" }, s.DecHs, 60);
            row1.Controls.Add(FormKit.Group("Chỉ tiêu Quy hoạch", g2));
            root.Controls.Add(row1);

            var g3 = FormKit.Grid();
            g3.ColumnCount = 4;
            tStart = FormKit.Row(g3, "Bắt đầu từ:", s.StartStr, 80);
            tScale = FormKit.Row(g3, "Scale Block:", s.Scale.ToString(CultureInfo.InvariantCulture), 70);
            tPre = FormKit.Row(g3, "Tiền tố:", s.Prefix, 80);
            tSuf = FormKit.Row(g3, "Hậu tố:", s.Suffix, 70);
            root.Controls.Add(FormKit.Group("Đánh số thứ tự & Scale", g3));

            var g4 = FormKit.Grid();
            cbMode = FormKit.Combo(g4, null, Modes, s.Mode, 440);
            cLink = FormKit.Check(g4, "Tạo Field Diện tích (tự động cập nhật theo ranh giới)", s.LinkData);
            cbHsMode = FormKit.Combo(g4, "Hệ số SDĐ:", HsModes, s.HsMode, 330);
            cOverTcMd = FormKit.Check(g4, "Chế độ 3, 4: ghi đè Tầng cao & Mật độ theo hộp thoại", s.OverTcMd);
            FormKit.Note(g4, "Chế độ 3, 4: Enter khi chọn ranh giới = giữ nguyên diện tích, chỉ cập nhật Hệ số SDĐ.");
            FormKit.Note(g4, "Block mẫu cần 5 Attribute theo thứ tự: Ký hiệu | Diện tích | Tầng cao | Mật độ | Hệ số SDĐ.");
            root.Controls.Add(FormKit.Group("Chế độ hoạt động", g4));

            root.Controls.Add(FormKit.OkCancel(this, Save));
            Controls.Add(root);

            tTc.TextChanged += (o, e) => UpdateHs();
            tMd.TextChanged += (o, e) => UpdateHs();
            cbDecHs.SelectedIndexChanged += (o, e) => UpdateHs();
            Theme.Apply(this);
        }

        // Hệ số SDĐ = Tầng cao x Mật độ (mật độ > 1 hiểu là %)
        void UpdateHs()
        {
            if (FormKit.TryNum(tTc.Text, out var tc) && FormKit.TryNum(tMd.Text, out var md) && tc > 0 && md > 0)
            {
                if (md > 1.0) md /= 100.0;
                tHs.Text = FormKit.CommaNum(tc * md, cbDecHs.SelectedIndex);
            }
        }

        void Save()
        {
            s.Ha = rHa.Checked;
            s.Dec = cbDec.SelectedIndex;
            s.TangCao = tTc.Text.Trim();
            s.MatDo = tMd.Text.Trim();
            s.HeSo = tHs.Text.Trim();
            s.DecHs = cbDecHs.SelectedIndex;
            s.StartStr = string.IsNullOrWhiteSpace(tStart.Text) ? "1" : tStart.Text.Trim();
            s.Scale = FormKit.Num(tScale, s.Scale);
            if (s.Scale <= 0) s.Scale = 1.0;
            s.Prefix = tPre.Text;
            s.Suffix = tSuf.Text;
            s.Mode = cbMode.SelectedIndex;
            s.LinkData = cLink.Checked;
            s.HsMode = cbHsMode.SelectedIndex;
            s.OverTcMd = cOverTcMd.Checked;
        }
    }
}
