using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Windows.Forms;
using ToolQuyHoach.Common;

namespace ToolQuyHoach.Vc
{
    // Cài đặt lệnh VC (lưu %APPDATA%\ToolQuyHoach\vc.xml)
    public class VcSettings
    {
        public int Mode = 0;                     // 0..4
        public double H = 1.0;                   // chiều cao chữ (đơn vị bảng = h)
        public int Dec = 3;                      // số lẻ tọa độ
        public int DecS = 2;                     // số lẻ chiều dài cạnh (cột S + Dim)
        public string Block = "MOC_CHUAN";       // "" = không rải block
        public double Scale = 1.0;
        public string Tag = "";                  // "" = Attribute đầu tiên
        public string AttPre = "", AttStart = "1";
        public bool Arc = false;                 // rải thêm mốc giữa cung tròn
        public bool Dim = true;                  // đo cạnh ranh bằng Dim
        public double OffDim = 0.5;
        public bool Num = true;                  // Text rời số hiệu
        public double OffPt = 1.0;
        public bool Out = true;                  // đẩy Text hướng ra ngoài ranh
        public bool Xls = false;
        public bool Ttl = true;
        public string Ttl1 = VcRun.DefTitle1, Ttl2 = VcRun.DefTitle2, Ttl3 = "";
        public bool ShowS = true;
        public bool Split = true;
        public int RowsCol = 30;
        public double GapCol = 2.0;
        public bool Link = false;                // bảng Field liên kết block mốc
        public bool LinkS = true;
        public bool BlkTbl = true;               // gộp bảng thành 1 block
    }

    internal sealed class VcForm : Form
    {
        public const string MocChuan = "MOC_CHUAN";
        const string NoBlock = "<Không rải Block>", DefBlock = "<Mặc định: MOC_CHUAN>", FirstAtt = "<Att đầu tiên>";

        readonly VcSettings s;
        readonly List<string> blocks;
        readonly Func<string, List<string>> tagsOf;
        readonly CheckBox cTtl, cShowS, cSplit, cArc, cDim, cXls, cNum, cOut, cLink, cLinkS, cBlkTbl;
        readonly TextBox t1, t2, t3, tH, tDec, tDecS, tScale, tRows, tGap, tOffDim, tOffPt, tPre, tStart;
        readonly ComboBox cbMode, cbBlock, cbTag;

        public static readonly string[] Modes =
        {
            "1. Pick điểm giữa vùng kín (tạo Boundary)",
            "2. Chọn Polyline ranh đất có sẵn",
            "3. Pick tay từng đỉnh (vẽ Polyline)",
            "4. Quét Block trên bản vẽ để xuất lại bảng",
            "5. Cập nhật lại STT Block theo Polyline",
            "6. Cập nhật bảng liên kết theo vị trí mốc",
            "7. Nhập lại tọa độ X / Y cho mốc",
            "8. Sắp xếp số hiệu mốc không đè nhau"
        };

        public VcForm(VcSettings settings, List<string> blockNames, Func<string, List<string>> tagsOf)
        {
            s = settings;
            blocks = blockNames;
            this.tagsOf = tagsOf;
            FormKit.Setup(this, "Thiết lập Bảng tọa độ & Ranh đất (VC)");
            var root = new TableLayoutPanel { ColumnCount = 1, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Location = new Point(8, 8) };

            // ---- tiêu đề ----
            var gT = FormKit.Grid();
            cTtl = FormKit.Check(gT, "Ghi tiêu đề trên đầu bảng", s.Ttl);
            t1 = FormKit.Row(gT, "Dòng 1:", s.Ttl1, 520);
            t2 = FormKit.Row(gT, "Dòng 2:", s.Ttl2, 520);
            t3 = FormKit.Row(gT, "Dòng 3:", s.Ttl3, 520);
            FormKit.Note(gT, "Để trống cả 3 dòng -> tự lấy tiêu đề mặc định. Dòng dài tự xuống dòng theo bề rộng bảng.");
            root.Controls.Add(FormKit.Group("Tiêu đề bảng tọa độ", gT));

            var cols = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Margin = Padding.Empty };
            var left = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, Margin = Padding.Empty };
            var right = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, Margin = Padding.Empty };

            // ---- cột trái ----
            var gM = FormKit.Grid();
            cbMode = FormKit.Combo(gM, null, Modes, s.Mode, 320);
            left.Controls.Add(FormKit.Group("Tùy chọn đối tượng", gM));

            var gC = FormKit.Grid();
            tH = FormKit.Row(gC, "Chiều cao Text (h):", N(s.H), 70);
            tDec = FormKit.Row(gC, "Làm tròn tọa độ X, Y (số lẻ):", s.Dec.ToString(), 70);
            tDecS = FormKit.Row(gC, "Làm tròn cạnh S và Dim (số lẻ):", s.DecS.ToString(), 70);
            FormKit.Label(gC, "Block mốc:");
            var fb = new FlowLayoutPanel { AutoSize = true, Margin = Padding.Empty, WrapContents = false };
            cbBlock = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 170 };
            cbBlock.Items.Add(NoBlock);
            cbBlock.Items.Add(DefBlock);
            foreach (var b in blocks) cbBlock.Items.Add(b);
            var bPick = new Button { Text = "Pick >", Width = 60 };
            fb.Controls.Add(cbBlock);
            fb.Controls.Add(bPick);
            gC.Controls.Add(fb);
            tScale = FormKit.Row(gC, "Scale Block:", N(s.Scale), 70);
            cShowS = FormKit.Check(gC, "Hiện cột S (m) - chiều dài cạnh", s.ShowS);
            left.Controls.Add(FormKit.Group("Thông số chung", gC));

            var gS = FormKit.Grid();
            cSplit = FormKit.Check(gS, "Hết số dòng thì bắt sang cột bảng bên phải", s.Split);
            tRows = FormKit.Row(gS, "Số dòng/cột (tối đa 30):", s.RowsCol.ToString(), 70);
            tGap = FormKit.Row(gS, "Cách cột (x h):", N(s.GapCol), 70);
            left.Controls.Add(FormKit.Group("Chia bảng dài thành nhiều cột", gS));

            var gE = FormKit.Grid();
            cArc = FormKit.Check(gE, "Rải thêm mốc vào đỉnh cung tròn (giữa cung)", s.Arc);
            cDim = FormKit.Check(gE, "Đo cạnh ranh bằng Dim", s.Dim);
            tOffDim = FormKit.Row(gE, "Khoảng hở chữ Dim với ranh:", N(s.OffDim), 70);
            cXls = FormKit.Check(gE, "Xuất bảng tọa độ ra Excel", s.Xls);
            left.Controls.Add(FormKit.Group("Tùy chọn thêm", gE));

            // ---- cột phải ----
            var g1 = FormKit.Grid();
            cNum = FormKit.Check(g1, "Ghi số hiệu (Text rời) trên bản vẽ", s.Num);
            tOffPt = FormKit.Row(g1, "Offset Text với mốc:", N(s.OffPt), 70);
            cOut = FormKit.Check(g1, "Tự động đẩy Text hướng ra ngoài ranh", s.Out);
            FormKit.Note(g1, "Text rời ghi đúng tên mốc ở mục 2.");
            right.Controls.Add(FormKit.Group("1. Text rời trên bản vẽ", g1));

            var g2 = FormKit.Grid();
            FormKit.Label(g2, "Tag Att ghi số hiệu:");
            cbTag = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 170 };
            g2.Controls.Add(cbTag);
            tPre = FormKit.Row(g2, "Tiền tố:", s.AttPre, 90);
            tStart = FormKit.Row(g2, "STT bắt đầu:", s.AttStart, 90);
            FormKit.Note(g2, "Tên mốc = Tiền tố + STT (vd M01, M02...). Block, Text rời và bảng dùng chung 1 tên.");
            right.Controls.Add(FormKit.Group("2. Số hiệu mốc (Attribute của Block)", g2));

            var g3 = FormKit.Grid();
            cLink = FormKit.Check(g3, "Liên kết X, Y từ Block mốc vào bảng (Field)", s.Link);
            cLinkS = FormKit.Check(g3, "Cột S (chiều dài cạnh) cũng liên kết động", s.LinkS);
            cBlkTbl = FormKit.Check(g3, "Gộp bảng tọa độ thành 1 Block", s.BlkTbl);
            FormKit.Note(g3, "Di chuyển mốc xong chọn tùy chọn 6 (hoặc gõ VCUP) để cập nhật bảng.");
            right.Controls.Add(FormKit.Group("3. Bảng liên kết động", g3));

            var gN = FormKit.Grid();
            FormKit.Note(gN, "Tùy chọn 5: chọn PL ranh -> quét Block -> chọn chiều Thuận/Ngược -> pick lại đỉnh bắt đầu (số 1).");
            FormKit.Note(gN, "Tùy chọn 6, 7, 8 chạy ngay khi bấm OK, không lập bảng mới.");
            right.Controls.Add(FormKit.Group("Ghi chú", gN));

            cols.Controls.Add(left);
            cols.Controls.Add(right);
            root.Controls.Add(cols);
            root.Controls.Add(FormKit.OkCancel(this, Save));
            Controls.Add(root);

            // chọn block đang lưu
            int bi = string.IsNullOrEmpty(s.Block) ? 0
                   : string.Equals(s.Block, MocChuan, StringComparison.OrdinalIgnoreCase) ? 1
                   : blocks.FindIndex(b => string.Equals(b, s.Block, StringComparison.OrdinalIgnoreCase)) is int k && k >= 0 ? k + 2 : 1;
            cbBlock.SelectedIndex = bi;
            FillTags(s.Tag);
            cbBlock.SelectedIndexChanged += (o, e) => FillTags("");
            bPick.Click += (o, e) => { Save(); DialogResult = DialogResult.Retry; Close(); };
            cSplit.CheckedChanged += (o, e) => tRows.Enabled = tGap.Enabled = cSplit.Checked;
            tRows.Enabled = tGap.Enabled = cSplit.Checked;
            Theme.Apply(this);
        }

        static string N(double v) => v.ToString(CultureInfo.InvariantCulture);

        string SelBlock() =>
            cbBlock.SelectedIndex <= 0 ? "" : cbBlock.SelectedIndex == 1 ? MocChuan : blocks[cbBlock.SelectedIndex - 2];

        void FillTags(string keep)
        {
            var tags = SelBlock() == "" ? new List<string>() : tagsOf(SelBlock());
            cbTag.Items.Clear();
            cbTag.Items.Add(FirstAtt);
            foreach (var t in tags) cbTag.Items.Add(t);
            int i = tags.FindIndex(t => string.Equals(t, keep, StringComparison.OrdinalIgnoreCase));
            cbTag.SelectedIndex = i >= 0 ? i + 1 : 0;
        }

        void Save()
        {
            s.Mode = cbMode.SelectedIndex;
            s.Ttl = cTtl.Checked;
            s.Ttl1 = t1.Text.Trim();
            s.Ttl2 = t2.Text.Trim();
            s.Ttl3 = t3.Text.Trim();
            s.H = FormKit.Num(tH, s.H);
            if (s.H <= 0) s.H = 1.0;
            s.Dec = Math.Max(0, Math.Min(8, (int)FormKit.Num(tDec, s.Dec)));
            s.DecS = Math.Max(0, Math.Min(8, (int)FormKit.Num(tDecS, s.DecS)));
            s.Block = SelBlock();
            s.Scale = FormKit.Num(tScale, s.Scale);
            if (s.Scale <= 0) s.Scale = 1.0;
            s.ShowS = cShowS.Checked;
            s.Split = cSplit.Checked;
            s.RowsCol = (int)FormKit.Num(tRows, s.RowsCol);
            if (s.RowsCol < 1 || s.RowsCol > 30) s.RowsCol = 30;
            s.GapCol = FormKit.Num(tGap, s.GapCol);
            if (s.GapCol < 0) s.GapCol = 2.0;
            s.Arc = cArc.Checked;
            s.Dim = cDim.Checked;
            s.OffDim = FormKit.Num(tOffDim, s.OffDim);
            s.Xls = cXls.Checked;
            s.Num = cNum.Checked;
            s.OffPt = FormKit.Num(tOffPt, s.OffPt);
            s.Out = cOut.Checked;
            s.Tag = cbTag.SelectedIndex <= 0 ? "" : (string)cbTag.SelectedItem;
            s.AttPre = tPre.Text.Trim();
            s.AttStart = string.IsNullOrWhiteSpace(tStart.Text) ? "1" : tStart.Text.Trim();
            s.Link = cLink.Checked;
            s.LinkS = cLinkS.Checked;
            s.BlkTbl = cBlkTbl.Checked;
        }
    }
}
