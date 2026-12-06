using System;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;
using ToolQuyHoach.Common;

namespace ToolQuyHoach.Gk
{
    // Cài đặt lệnh GK (lưu %APPDATA%\ToolQuyHoach\gk.xml)
    public class GkSettings
    {
        public bool CoSan = false;          // false = rải khung mới, true = khung có sẵn
        public int Act = 0;                 // chức năng trong hộp thoại GK: 0 rải mới, 1 có sẵn, 2 FIX, 3 sơ đồ, 4 chẩn đoán, 5 xóa
        public double Pw = 420, Ph = 297;   // khổ giấy (mm)
        public double Le = 15;              // offset vào mỗi bên (mm)
        public double Scale = 1000;         // tỉ lệ 1:N
        public double Ov = 0;               // phủ bì (mm giấy)
        public bool UnitM = true;           // đơn vị bản vẽ: m (true) / mm
        public string Ori = "AUTO";         // AUTO | DAI | TUYEN | NGANG | DUNG
        public bool Opt = true, Absb = true;
        public string Pre = "M";
        public int Start = 1;
        public double Th = 8;               // cao chữ số hiệu (mm giấy)
        public bool Lbl = true;             // ghi chữ số hiệu (bên model + dưới viewport); bỏ = chỉ dùng đặt tên layout
        public bool VpLock = true;          // khóa viewport (Display Locked)
        public int NPer = 1;                // số khung / 1 layout
        public double Gap = 6;              // khe hở giữa khung (mm giấy)
        public bool Vpm = false;            // xếp viewport đúng như bên model
        public int VpFit = 0;               // 0 = NỐI, 1 = KHÍT, 2 = MODEL
        public bool Anc = false, Prev = true, Pfrm = true, MkLay = true;
        public string Bkn = "", Bkd = "";   // block khung tên tờ NGANG / DỌC
        public double Bscl = 0;             // tỉ lệ chèn khung tên: 0 = tự co cho vừa
        public bool TwUp = false;           // chuẩn hóa chiều xem cho chữ luôn đứng
        public string TxLay = "";           // layer ưu tiên của chữ số hiệu ("" = GK_SOHIEU)
    }

    // Sơ đồ chia tờ: lưu ngay trong bản vẽ (block và khung tên thuộc từng bản vẽ)
    public class SdReg
    {
        public string Name;
        public double U0, V0, U1, V1;   // vùng đặt sơ đồ, theo tỉ lệ so với hộp bao khung tên
    }

    public class SdCfg
    {
        public bool On;
        public string Tong = "", Mark = "";
        public double CellMm = 12;      // cạnh dài 1 ô sơ đồ trên giấy (mm)
        public System.Collections.Generic.List<SdReg> Regs = new System.Collections.Generic.List<SdReg>();
    }

    // Hộp thoại con: cài đặt sơ đồ chia tờ
    internal sealed class GkSdForm : Form
    {
        public int PickWhat;            // 1 = block tổng, 2 = block đánh dấu, 3 = vùng đặt sơ đồ

        readonly SdCfg c;
        readonly TextBox tTong, tMark, tCell;

        public GkSdForm(SdCfg cfg)
        {
            c = cfg;
            FormKit.Setup(this, "Sơ đồ chia tờ");
            var root = new TableLayoutPanel { ColumnCount = 1, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Location = new Point(8, 8) };
            var g1 = FormKit.Grid();
            tTong = BlockRow(g1, "Block TỔNG (sơ đồ tất cả các tờ):", c.Tong, 1);
            tMark = BlockRow(g1, "Block ĐÁNH DẤU tờ hiện tại:", c.Mark, 2);
            root.Controls.Add(FormKit.Group("Hai block đã tạo sẵn", g1));
            var g2 = FormKit.Grid();
            tCell = FormKit.Row(g2, "Cạnh dài 1 ô sơ đồ, tối đa (mm):", c.CellMm.ToString(CultureInfo.InvariantCulture), 70);
            FormKit.Label(g2, c.Regs.Count > 0 ? $"Vùng đặt sơ đồ: đã chọn trên \"{c.Regs[0].Name}\"" : "Vùng đặt sơ đồ: CHƯA CHỌN (tạm đặt góc dưới phải)");
            var b = new Button { Text = "Chọn vùng <", Width = 100 };
            b.Click += (o, e) => { Save(); PickWhat = 3; DialogResult = DialogResult.Retry; Close(); };
            g2.Controls.Add(b);
            FormKit.Note(g2, "Chọn vùng: click vào khung tên mẫu, rồi 2 góc của ô SƠ ĐỒ CHIA TỜ trên đó. Ô của tờ hiện tại nằm giữa vùng này;"
                + " vùng hẹp thì sơ đồ tự thu nhỏ (tới 1/2) cho hiện trọn các tờ kề.");
            FormKit.Note(g2, "Mỗi ô trong block tổng là polyline KÍN 4 đỉnh, bên trong có số hiệu TEXT / MTEXT.");
            root.Controls.Add(FormKit.Group("Vị trí và kích thước trên tờ giấy", g2));
            root.Controls.Add(FormKit.OkCancel(this, Save));
            Controls.Add(root);
            Theme.Apply(this);
        }

        TextBox BlockRow(TableLayoutPanel g, string label, string val, int what)
        {
            FormKit.Label(g, label);
            var f = new FlowLayoutPanel { AutoSize = true, Margin = Padding.Empty, WrapContents = false };
            var t = new TextBox { Text = val, Width = 170 };
            var b = new Button { Text = "Chọn <", Width = 70 };
            b.Click += (o, e) => { Save(); PickWhat = what; DialogResult = DialogResult.Retry; Close(); };
            f.Controls.Add(t);
            f.Controls.Add(b);
            g.Controls.Add(f);
            return t;
        }

        void Save()
        {
            c.Tong = tTong.Text.Trim();
            c.Mark = tMark.Text.Trim();
            if (FormKit.TryNum(tCell.Text, out var v) && v > 0) c.CellMm = v;
        }
    }

    // Hộp thoại GK: bố cục gọn - 2 cột, các ô liên quan gộp chung 1 dòng, ghi chú dài để ở tooltip (rê chuột vào để xem)
    internal sealed class GkForm : Form
    {
        public int PickWhat;                // nút "Chọn": 1 = khung tên tờ ngang, 2 = tờ đứng, 3 = cài đặt sơ đồ chia tờ

        static readonly (string name, double w, double h)[] Papers =
        {
            ("A0  - 1189 x 841", 1189, 841), ("A1  -  841 x 594", 841, 594), ("A2  -  594 x 420", 594, 420),
            ("A3  -  420 x 297", 420, 297), ("A4  -  297 x 210", 297, 210), ("A1+ -  900 x 600", 900, 600),
            ("Tùy chọn ...", 0, 0)
        };

        static readonly string[] OriKeys = { "AUTO", "DAI", "TUYEN", "NGANG", "DUNG" };
        static readonly string[] OriNames =
        {
            "Tự động - thử lưới thẳng hàng và bám hành lang",
            "Bám hành lang - khung nối đuôi nhau, luôn khít",
            "Theo TUYẾN - khung xoay bám tim tuyến",
            "Lưới thẳng hàng - tất cả nằm ngang",
            "Lưới thẳng hàng - tất cả đứng"
        };

        // 0 = xếp theo hàng (Vpm = false) ; 1..3 = xếp như model, VpFit = 0..2
        static readonly string[] FitNames =
        {
            "Theo hàng, lần lượt",
            "Như model - NỐI (giữ khớp nối)",
            "Như model - KHÍT (thẳng hàng)",
            "Như model - bản sao thu nhỏ"
        };

        public static readonly string[] Acts =
        {
            "1. Rải KHUNG MỚI theo ranh / tuyến -> layout",
            "2. Khung CÓ SẴN bên model -> layout (không vẽ lại)",
            "3. Áp lại view cho các viewport đã tạo",
            "4. Đặt lại sơ đồ chia tờ trên các layout đã tạo",
            "5. Chẩn đoán: vì sao khung có / không nhận số hiệu",
            "6. Xóa khung + số hiệu do GK vẽ bên model"
        };

        readonly GkSettings s;
        readonly SdCfg sd;
        readonly ToolTip tip = new ToolTip { AutoPopDelay = 20000, InitialDelay = 300 };
        readonly ComboBox cbAct, cbPaper, cbUnit, cbOri, cbFit;
        readonly TextBox tPw, tPh, tLe, tSc, tOv, tPre, tSt, tTh, tNpl, tGap, tBkn, tBkd, tTxLay;
        readonly CheckBox cOpt, cAbsb, cAnc, cPrev, cPfrm, cLay, cTwUp, cLbl, cVpLock, cSd;
        readonly Control gKieu, gSo, gLay;
        readonly Label lInfo, lHint;

        public GkForm(GkSettings settings, SdCfg sdCfg)
        {
            s = settings;
            sd = sdCfg;
            FormKit.Setup(this, "Ghép khung tự động (GK)");
            FormClosed += (o, e) => tip.Dispose();
            var root = new TableLayoutPanel { ColumnCount = 1, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Location = new Point(8, 8) };

            var g0 = FormKit.Grid();
            cbAct = FormKit.Combo(g0, "Chức năng:", Acts, s.Act == 0 && s.CoSan ? 1 : s.Act, 430);
            root.Controls.Add(g0);

            var cols = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Margin = Padding.Empty };
            var left = Stack();
            var right = Stack();

            // ---- trái: khổ giấy + tỉ lệ ----
            var g1 = FormKit.Grid();
            int pi = Array.FindIndex(Papers, p => Math.Abs(p.w - s.Pw) < 0.01 && Math.Abs(p.h - s.Ph) < 0.01);
            cbPaper = FormKit.Combo(g1, "Khổ giấy:", Array.ConvertAll(Papers, p => p.name), pi >= 0 ? pi : Papers.Length - 1, 170);
            tPw = Tb(N(s.Pw), 60);
            tPh = Tb(N(s.Ph), 60);
            Pair(g1, "Rộng x cao (mm):", tPw, Lb("x"), tPh);
            tLe = FormKit.Row(g1, "Offset mỗi bên (mm):", N(s.Le), 60);
            tSc = Tb(N(s.Scale), 60);
            cbUnit = Cb(new[] { "m", "mm" }, s.UnitM ? 0 : 1, 55);
            Pair(g1, "Tỉ lệ  1 :", tSc, Lb("đơn vị bản vẽ"), cbUnit);
            lInfo = Info(g1);
            left.Controls.Add(FormKit.Group("Khổ giấy và tỉ lệ", g1));
            Tip(tLe, "Khoảng cách từ mép tờ giấy vào khung bản vẽ (viewport), mỗi bên.");
            Tip(cbUnit, "Đơn vị bản vẽ bên model: mét hay milimét.");

            // ---- trái: chỉ dùng khi rải khung mới ----
            var g2 = FormKit.Grid();
            cbOri = FormKit.Combo(g2, "Kiểu ghép:", OriNames, Math.Max(0, Array.IndexOf(OriKeys, s.Ori)), 300);
            tOv = FormKit.Row(g2, "Phủ bì (mm giấy):", N(s.Ov), 60);
            cOpt = Ck("Tối ưu số tờ giấy", s.Opt);
            cAbsb = Ck("Dọn khung", s.Absb);
            cPrev = Ck("Xem trước rồi mới vẽ", s.Prev);
            cAnc = Ck("Click chọn tâm trang số 1", s.Anc);
            Checks(g2, cOpt, cAbsb, cPrev, cAnc);
            left.Controls.Add(gKieu = FormKit.Group("Rải khung mới", g2));
            Tip(cOpt, "Thử nhiều cách xếp, lấy cách ít tờ giấy nhất.");
            Tip(cAbsb, "Bỏ khung thừa, hút mẩu lẻ vào khung bên cạnh.");
            Tip(cPrev, "Vẽ tạm các khung lên màn hình, hỏi lại rồi mới vẽ thật.");
            Tip(cAnc, "Tự chọn VỊ TRÍ TRANG ĐẦU TIÊN: click vào tâm trang số 1.");

            // ---- phải: số hiệu ----
            var g3 = FormKit.Grid();
            tPre = Tb(s.Pre, 60);
            tSt = Tb(s.Start.ToString(), 45);
            Pair(g3, "Tiền tố:", tPre, Lb("bắt đầu từ"), tSt);
            cLbl = Ck("Ghi chữ số hiệu", s.Lbl);
            tTh = Tb(N(s.Th), 45);
            g3.Controls.Add(cLbl);
            g3.Controls.Add(Flow(Lb("cao"), tTh, Lb("mm giấy")));
            tTxLay = FormKit.Row(g3, "Layer chữ số hiệu:", s.TxLay, 150);
            right.Controls.Add(gSo = FormKit.Group("Số hiệu", g3));
            Tip(cLbl, "Bỏ tick: không ghi chữ số hiệu bên model và dưới viewport.\nSố hiệu vẫn dùng để đặt tên layout và tìm ô trên sơ đồ chia tờ.");
            Tip(tTxLay, "Layer ưu tiên khi đọc chữ số hiệu của khung có sẵn.\nĐể trống = GK_SOHIEU. Dùng được ký tự thay thế, vd SO*,KHUNG*");

            // ---- phải: layout + viewport + khung tên ----
            var g4 = FormKit.Grid();
            cLay = Ck("Tạo layout + viewport", s.MkLay);
            g4.Controls.Add(cLay);
            g4.SetColumnSpan(cLay, 2);
            tNpl = Tb(s.NPer.ToString(), 45);
            tGap = Tb(N(s.Gap), 45);
            Pair(g4, "Số khung / layout:", tNpl, Lb("khe hở (mm giấy)"), tGap);
            cbFit = FormKit.Combo(g4, "Xếp viewport:", FitNames, s.Vpm ? Math.Max(0, Math.Min(2, s.VpFit)) + 1 : 0, 220);
            cPfrm = Ck("Vẽ nét offset", s.Pfrm);
            cVpLock = Ck("Khóa viewport", s.VpLock);
            cTwUp = Ck("Khung xoay: chữ luôn đứng", s.TwUp);
            Checks(g4, cPfrm, cVpLock, cTwUp);
            tBkn = Tb(s.Bkn, 150);
            tBkd = Tb(s.Bkd, 150);
            Pair(g4, "Khung tên tờ ngang:", tBkn, PickBtn(1));
            Pair(g4, "Khung tên tờ đứng:", tBkd, PickBtn(2));
            cSd = Ck("Chèn sơ đồ chia tờ", sd.On);
            var bSd = new Button { Text = "Cài đặt sơ đồ ...", Width = 120 };
            bSd.Click += (o, e) => { Save(); PickWhat = 3; DialogResult = DialogResult.Retry; Close(); };
            g4.Controls.Add(cSd);
            g4.Controls.Add(bSd);
            right.Controls.Add(gLay = FormKit.Group("Layout và viewport", g4));
            Tip(cbFit, "Khi 1 layout có nhiều khung: xếp viewport lần lượt theo hàng, hoặc giữ đúng vị trí như bên model.");
            Tip(cPfrm, "Vẽ nét khung bản vẽ (offset) quanh viewport trong layout.");
            Tip(cVpLock, "Khóa viewport (Display Locked) - dùng cả cho chức năng 3 \"Áp lại view\".");
            Tip(cTwUp, "Khung xoay: chuẩn hóa chiều xem cho chữ luôn đứng.");
            const string tbTip = "Block khung tên. Để trống = không chèn.\nLệnh tự đo block rồi co giãn + căn giữa cho vừa đúng khổ giấy.";
            Tip(tBkn, tbTip);
            Tip(tBkd, tbTip);
            Tip(cSd, "Chèn block sơ đồ chia tờ, đánh dấu vị trí tờ hiện tại.");

            cols.Controls.Add(left);
            cols.Controls.Add(right);
            root.Controls.Add(cols);

            // gợi ý + OK / Hủy chung 1 dòng
            var bot = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Anchor = AnchorStyles.Left | AnchorStyles.Right, Margin = Padding.Empty };
            bot.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            bot.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            lHint = new Label { AutoSize = true, ForeColor = Theme.Accent, UseMnemonic = false, Anchor = AnchorStyles.Left, MaximumSize = new Size(560, 0), Margin = new Padding(6, 3, 6, 3) };
            var btns = FormKit.OkCancel(this, Save);
            btns.WrapContents = false;
            bot.Controls.Add(lHint, 0, 0);
            bot.Controls.Add(btns, 1, 0);
            root.Controls.Add(bot);
            Controls.Add(root);

            cbPaper.SelectedIndexChanged += (o, e) =>
            {
                var p = Papers[cbPaper.SelectedIndex];
                if (p.w > 0) { tPw.Text = N(p.w); tPh.Text = N(p.h); }
                Upd();
            };
            foreach (var t in new[] { tPw, tPh, tLe, tSc }) t.TextChanged += (o, e) => Upd();
            cbUnit.SelectedIndexChanged += (o, e) => Upd();
            cbAct.SelectedIndexChanged += (o, e) => Src();
            cLbl.CheckedChanged += (o, e) => tTh.Enabled = cLbl.Checked;
            tTh.Enabled = cLbl.Checked;
            tNpl.TextChanged += (o, e) => Multi();
            Multi();
            // các nhóm cùng cột rộng bằng nhau cho thẳng mép
            Load += (o, e) =>
            {
                foreach (var col in new[] { left, right })
                {
                    int w = col.Controls.Cast<Control>().Max(c => c.GetPreferredSize(Size.Empty).Width);
                    foreach (Control c in col.Controls) c.MinimumSize = new Size(w, 0);
                }
            };
            Src();
            Theme.Apply(this);
        }

        static string N(double v) => v.ToString(CultureInfo.InvariantCulture);

        static FlowLayoutPanel Stack() =>
            new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, Margin = Padding.Empty };

        static FlowLayoutPanel Flow(params Control[] cs)
        {
            var f = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false, Margin = Padding.Empty };
            f.Controls.AddRange(cs);
            return f;
        }

        static Label Lb(string text) => new Label { Text = text, AutoSize = true, Anchor = AnchorStyles.Left, UseMnemonic = false };

        static TextBox Tb(string val, int w) => new TextBox { Text = val, Width = w };

        static ComboBox Cb(string[] items, int idx, int w)
        {
            var c = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = w };
            c.Items.AddRange(items);
            c.SelectedIndex = Math.Max(0, Math.Min(items.Length - 1, idx));
            return c;
        }

        static CheckBox Ck(string text, bool val) =>
            new CheckBox { Text = text, Checked = val, AutoSize = true, Anchor = AnchorStyles.Left, UseMnemonic = false };

        // 1 dòng: nhãn bên trái, nhiều ô bên phải
        static void Pair(TableLayoutPanel g, string label, params Control[] cs)
        {
            FormKit.Label(g, label);
            g.Controls.Add(Flow(cs));
        }

        // các ô tick xếp lưới 2 cột cho thẳng hàng
        static void Checks(TableLayoutPanel g, params CheckBox[] cs)
        {
            var t = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = Padding.Empty };
            t.Controls.AddRange(cs);
            g.Controls.Add(t);
            g.SetColumnSpan(t, 2);
        }

        static Label Info(TableLayoutPanel g)
        {
            var l = new Label { AutoSize = true, ForeColor = Theme.Accent, UseMnemonic = false };
            g.Controls.Add(l);
            g.SetColumnSpan(l, 2);
            return l;
        }

        void Tip(Control c, string text) => tip.SetToolTip(c, text);

        Button PickBtn(int what)
        {
            var b = new Button { Text = "Chọn <", Width = 62 };
            b.Click += (o, e) => { Save(); PickWhat = what; DialogResult = DialogResult.Retry; Close(); };
            return b;
        }

        void Multi()
        {
            bool m = int.TryParse(tNpl.Text, out var n) && n > 1;
            cbFit.Enabled = tGap.Enabled = m;
        }

        void Upd()
        {
            FormKit.TryNum(tPw.Text, out var pw);
            FormKit.TryNum(tPh.Text, out var ph);
            FormKit.TryNum(tLe.Text, out var le);
            FormKit.TryNum(tSc.Text, out var sc);
            bool um = cbUnit.SelectedIndex == 0;
            double vw = Math.Max(1, pw - 2 * le), vh = Math.Max(1, ph - 2 * le), f = um ? 0.001 : 1.0;
            lInfo.Text = $"Vùng in {vw:0} x {vh:0} mm"
                + (sc > 0
                    ? $"  ->  khung {(vw * sc * f).ToString("0.###", CultureInfo.InvariantCulture)} x {(vh * sc * f).ToString("0.###", CultureInfo.InvariantCulture)} {(um ? "m" : "mm")}"
                    : "  ->  (nhập tỉ lệ)");
        }

        void Src()
        {
            int a = cbAct.SelectedIndex;
            gKieu.Enabled = a == 0;
            gSo.Enabled = a <= 1 || a == 4;
            gLay.Enabled = a <= 3;
            lHint.Text = new[]
            {
                "Bấm OK rồi chọn đường RANH kín, hoặc TIM TUYẾN nếu ghép theo tuyến.",
                "Bấm OK rồi chọn các KHUNG ĐÃ CÓ SẴN bên model (lần lượt hoặc quét chọn).",
                "Bấm OK: áp lại view cho mọi viewport do GK tạo (theo \"Khung xoay: chữ luôn đứng\" và \"Khóa viewport\").",
                "Bấm OK: mở cài đặt sơ đồ rồi đặt lại sơ đồ chia tờ trên các layout đã tạo.",
                "Bấm OK rồi chọn 1 khung (hoặc xref / block chứa khung) để xem số hiệu nhận được.",
                "Bấm OK: xóa toàn bộ khung + số hiệu trên layer của GK bên model (có hỏi lại)."
            }[a];
            Upd();
        }

        void Save()
        {
            s.Act = cbAct.SelectedIndex;
            if (s.Act <= 1) s.CoSan = s.Act == 1;
            if (FormKit.TryNum(tPw.Text, out var v) && v > 0) s.Pw = v;
            if (FormKit.TryNum(tPh.Text, out v) && v > 0) s.Ph = v;
            if (FormKit.TryNum(tLe.Text, out v)) s.Le = Math.Abs(v);
            if (FormKit.TryNum(tSc.Text, out v) && v > 0) s.Scale = v;
            if (FormKit.TryNum(tOv.Text, out v)) s.Ov = Math.Abs(v);
            if (FormKit.TryNum(tTh.Text, out v) && v > 0) s.Th = v;
            s.UnitM = cbUnit.SelectedIndex == 0;
            s.Ori = OriKeys[Math.Max(0, cbOri.SelectedIndex)];
            s.Opt = cOpt.Checked;
            s.Absb = cAbsb.Checked;
            s.Pre = tPre.Text;
            s.Start = int.TryParse(tSt.Text, out var i) && i > 0 ? i : 1;
            s.NPer = int.TryParse(tNpl.Text, out i) && i > 0 ? i : 1;
            if (FormKit.TryNum(tGap.Text, out v)) s.Gap = Math.Abs(v);
            s.Vpm = cbFit.SelectedIndex > 0;
            if (s.Vpm) s.VpFit = cbFit.SelectedIndex - 1;
            s.Anc = cAnc.Checked;
            s.Prev = cPrev.Checked;
            s.Pfrm = cPfrm.Checked;
            s.Lbl = cLbl.Checked;
            s.VpLock = cVpLock.Checked;
            s.TwUp = cTwUp.Checked;
            s.Bkn = tBkn.Text.Trim();
            s.Bkd = tBkd.Text.Trim();
            s.TxLay = tTxLay.Text.Trim();
            s.MkLay = cLay.Checked;
            sd.On = cSd.Checked;
        }
    }
}
