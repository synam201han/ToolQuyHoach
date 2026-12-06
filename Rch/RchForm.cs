using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;
using ToolQuyHoach.Common;

namespace ToolQuyHoach.Rch
{
    // Block cây mẫu: tên, tỉ lệ gốc, bán kính tán (đơn vị bản vẽ)
    public class RchBlock
    {
        public string Name;
        public double Scale = 1, Radius;
    }

    // Cài đặt lệnh RCH (lưu %APPDATA%\ToolQuyHoach\rch.xml)
    public class RchSettings
    {
        public int Dens = 1;                // 0..3 = 20 / 30 / 50 / 80 ; 4 = tùy chỉnh
        public double DVal = 30;
        public int Basis = 0;               // 0 = 100 m² ; 1 = 1000 m² ; 2 = 1 ha
        public int Unit = 2;                // 0 = mm ; 1 = cm ; 2 = m
        public double SMin = 0.85, SMax = 1.15;
        public bool RRot = true, Even = false, Prio = true;
        public double Gap = 0.95, Canopy = 0.75, DMin = 0, EOff = 0;
        public string Lay = "";
        public List<RchBlock> Blocks = new List<RchBlock>();

        public static readonly double[] Densities = { 20, 30, 50, 80 };
        public static readonly double[] Bases = { 100, 1000, 10000 };
        public static readonly double[] Units = { 0.001, 0.01, 1.0 };

        public double DensValue => Dens < 4 ? Densities[System.Math.Max(0, Dens)] : DVal;
        public double UnitF => Units[System.Math.Max(0, System.Math.Min(2, Unit))];
        public double AvgRadius => Blocks.Any(b => b.Radius > 0) ? Blocks.Where(b => b.Radius > 0).Average(b => b.Radius) : 0;

        internal RchPlan MakePlan(double areaRaw) =>
            RchScatter.Plan(areaRaw, UnitF, DensValue, Bases[System.Math.Max(0, System.Math.Min(2, Basis))], Gap, Canopy, DMin, SMin, SMax, AvgRadius, Prio);
    }

    internal sealed class RchForm : Form
    {
        readonly RchSettings s;
        readonly double areaRaw;
        readonly ListBox lb;
        readonly RadioButton[] rd = new RadioButton[5];
        readonly TextBox tVal, tMin, tMax, tCan, tDmin, tGap, tEoff, tLay;
        readonly ComboBox cbBasis, cbUnit;
        readonly CheckBox cRot, cEven, cPrio;
        readonly Label lArea, lQty, lDist;

        static string N(double v) => v.ToString(CultureInfo.InvariantCulture);

        public RchForm(RchSettings settings, double areaRaw)
        {
            s = settings;
            this.areaRaw = areaRaw;
            FormKit.Setup(this, "Rải cây theo mật độ (RCH)");
            var root = new TableLayoutPanel { ColumnCount = 1, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Location = new Point(8, 8) };

            // 1. block mẫu
            var g1 = FormKit.Grid();
            lb = new ListBox { Width = 260, Height = 90, IntegralHeight = false };
            g1.Controls.Add(lb);
            var fb = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, Margin = Padding.Empty };
            var bPick = new Button { Text = "Quét chọn Block >", Width = 140 };
            var bClear = new Button { Text = "Xóa danh sách", Width = 140 };
            fb.Controls.Add(bPick);
            fb.Controls.Add(bClear);
            g1.Controls.Add(fb);
            root.Controls.Add(FormKit.Group("1. Block cây mẫu (tự lấy tỉ lệ + đường kính tán)", g1));

            // 2. mật độ
            var row = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Margin = Padding.Empty };
            var fr = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, Margin = Padding.Empty };
            string[] names = { "Thưa - 20", "Trung bình - 30", "Dày - 50", "Rất dày - 80", "Tùy chỉnh" };
            for (int i = 0; i < 5; i++)
            {
                rd[i] = new RadioButton { Text = names[i], AutoSize = true, Checked = s.Dens == i };
                rd[i].CheckedChanged += (o, e) => Upd();
                fr.Controls.Add(rd[i]);
            }
            row.Controls.Add(fr);
            var g2 = FormKit.Grid();
            tVal = FormKit.Row(g2, "Số cây (tùy chỉnh):", N(s.DVal), 90);
            cbBasis = FormKit.Combo(g2, "Trên:", new[] { "100 m²", "1000 m²", "1 ha" }, s.Basis, 90);
            cbUnit = FormKit.Combo(g2, "Đơn vị bản vẽ:", new[] { "mm", "cm", "m" }, s.Unit, 90);
            lArea = Info(g2);
            lQty = Info(g2);
            lDist = Info(g2);
            row.Controls.Add(g2);
            var g2a = FormKit.Grid();
            g2a.Controls.Add(row);
            g2a.SetColumnSpan(row, 2);
            root.Controls.Add(FormKit.Group("2. Mật độ rải", g2a));

            // 3. kích thước
            var g3 = FormKit.Grid();
            tMin = FormKit.Row(g3, "Hệ số tỉ lệ cây Min:", N(s.SMin), 70);
            tMax = FormKit.Row(g3, "Hệ số tỉ lệ cây Max:", N(s.SMax), 70);
            cRot = FormKit.Check(g3, "Xoay ngẫu nhiên", s.RRot);
            cEven = FormKit.Check(g3, "Phân bố đều", s.Even);
            tCan = FormKit.Row(g3, "Hệ số chạm tán (1 = vừa chạm):", N(s.Canopy), 70);
            tDmin = FormKit.Row(g3, "Ép khoảng cách tâm-tâm (0 = tự động):", N(s.DMin), 70);
            tGap = FormKit.Row(g3, "Hệ số giãn cách theo mật độ:", N(s.Gap), 70);
            tEoff = FormKit.Row(g3, "Lùi mép:", N(s.EOff), 70);
            tLay = FormKit.Row(g3, "Layer (trống = hiện hành):", s.Lay, 140);
            cPrio = FormKit.Check(g3, "Ưu tiên khoảng cách - tự giảm số cây nếu quá dày", s.Prio);
            root.Controls.Add(FormKit.Group("3. Kích thước & Khoảng cách", g3));

            root.Controls.Add(FormKit.OkCancel(this, Ok));
            Controls.Add(root);

            bPick.Click += (o, e) => { Save(); DialogResult = DialogResult.Retry; Close(); };
            bClear.Click += (o, e) => { s.Blocks.Clear(); Fill(); Upd(); };
            tVal.TextChanged += (o, e) => { rd[4].Checked = true; Upd(); };
            foreach (var t in new[] { tMin, tMax, tCan, tDmin, tGap }) t.TextChanged += (o, e) => Upd();
            cbBasis.SelectedIndexChanged += (o, e) => Upd();
            cbUnit.SelectedIndexChanged += (o, e) => Upd();
            cPrio.CheckedChanged += (o, e) => Upd();
            Fill();
            Upd();
            Theme.Apply(this);
        }

        static Label Info(TableLayoutPanel g)
        {
            var l = new Label { AutoSize = true, ForeColor = Theme.Accent, UseMnemonic = false };
            g.Controls.Add(l);
            g.SetColumnSpan(l, 2);
            return l;
        }

        void Fill()
        {
            lb.Items.Clear();
            foreach (var b in s.Blocks) lb.Items.Add(b.Name);
        }

        void Upd()
        {
            if (lDist == null || cPrio == null) return;     // đang dựng form
            Save();
            var pl = s.MakePlan(areaRaw);
            lArea.Text = $"Diện tích: {areaRaw * s.UnitF * s.UnitF:0.0} m²";
            lQty.Text = $"Tổng số cây: {pl.N}" + (pl.Limited ? "  (đã giảm cho đủ tán)" : "");
            lDist.Text = $"Khoảng cách tâm-tâm: {pl.MinDist:0.00} (đơn vị bản vẽ)";
        }

        void Save()
        {
            for (int i = 0; i < 5; i++) if (rd[i].Checked) s.Dens = i;
            s.DVal = FormKit.Num(tVal, s.DVal);
            s.Basis = cbBasis.SelectedIndex;
            s.Unit = cbUnit.SelectedIndex;
            s.SMin = FormKit.Num(tMin, s.SMin);
            s.SMax = FormKit.Num(tMax, s.SMax);
            s.RRot = cRot.Checked;
            s.Even = cEven.Checked;
            s.Canopy = FormKit.Num(tCan, s.Canopy);
            s.DMin = FormKit.Num(tDmin, s.DMin);
            s.Gap = FormKit.Num(tGap, s.Gap);
            s.EOff = FormKit.Num(tEoff, s.EOff);
            s.Lay = tLay.Text.Trim();
            s.Prio = cPrio.Checked;
        }

        // Thiếu block hoặc số cây = 0 thì báo và giữ hộp thoại lại
        void Ok()
        {
            Save();
            string err = s.Blocks.Count == 0 ? "Vui lòng quét chọn ít nhất 1 Block cây mẫu!"
                : s.MakePlan(areaRaw).N <= 0 ? "Số cây tính ra = 0. Kiểm tra Đơn vị bản vẽ / Mật độ / Khoảng cách!" : null;
            if (err == null) return;
            MessageBox.Show(this, err, "Rải cây", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            DialogResult = DialogResult.None;
        }
    }
}
