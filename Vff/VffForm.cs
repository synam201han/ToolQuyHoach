using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;
using ToolQuyHoach.Common;

namespace ToolQuyHoach.Vff
{
    // Cài đặt lệnh VFF (lưu %APPDATA%\ToolQuyHoach\vff.xml), gồm cả D1, D2, R (không dùng chung CHAMFERA / CHAMFERB / FILLETRAD)
    public class VffSettings
    {
        public int Mode;            // 0 = vát ; 1 = bo ; 2 = vát + bo theo layer
        public string Lay, LayF;    // layer cạnh vát / cạnh bo (null = theo cạnh)
        // vát theo quy chuẩn: khoảng vát tự chọn theo góc giao (bỏ qua D1, D2). Mặc định BẬT
        // (tên mới "QuyChuan" để bỏ giá trị tắt đã lưu từ bản trước)
        public bool QuyChuan = true;
        [System.Xml.Serialization.XmlIgnore] public bool Qc { get => QuyChuan; set => QuyChuan = value; }
        // D1, D2, R lưu riêng của VFF: lệnh FILLET / CHAMFER đổi bán kính / khoảng vát không ảnh hưởng.
        // NaN = chưa từng lưu -> lấy 1 lần từ CHAMFERA / CHAMFERB / FILLETRAD
        public double D1 = double.NaN, D2 = double.NaN, R = double.NaN;
    }

    internal sealed class VffForm : Form
    {
        const string AnyLayer = "<Theo cạnh>";

        readonly VffSettings s;
        readonly RadioButton[] rd = new RadioButton[3];
        readonly TextBox tD1, tD2, tR;
        readonly ComboBox cbLay, cbLayF;
        readonly CheckBox cQc;
        readonly Button bPick, bPickF;

        // 1 = chọn cạnh lấy layer vát ; 2 = lấy layer bo (khi DialogResult = Retry)
        public int PickWhich { get; private set; }

        static string N(double v) => v.ToString("0.##", CultureInfo.InvariantCulture);

        public VffForm(VffSettings settings, List<string> layers)
        {
            s = settings;
            FormKit.Setup(this, "Vát góc / Bo tròn nhiều góc (VFF)");
            var root = new TableLayoutPanel { ColumnCount = 1, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Location = new Point(8, 8) };

            var fm = new FlowLayoutPanel { AutoSize = true, Margin = Padding.Empty };
            string[] names = { "Vát góc (Chamfer)", "Bo tròn (Fillet)", "Vát + Bo (theo layer)" };
            for (int i = 0; i < 3; i++)
            {
                rd[i] = new RadioButton { Text = names[i], AutoSize = true, Checked = s.Mode == i };
                rd[i].CheckedChanged += (o, e) => Upd();
                fm.Controls.Add(rd[i]);
            }
            root.Controls.Add(fm);

            var items = new[] { AnyLayer }.Concat(layers).ToArray();
            var g1 = FormKit.Grid();
            cQc = FormKit.Check(g1, "Vát theo quy chuẩn (tự đo góc giao) - bỏ tick để dùng D1, D2", s.Qc);
            FormKit.Note(g1, "Góc nhọn (< 90°) vát 8m ; 90° vát 4m ; góc tù (> 90°) vát 2m. Đo từ đỉnh góc dọc theo mỗi cạnh.");
            tD1 = FormKit.Row(g1, "D1:", N(s.D1), 90);
            tD2 = FormKit.Row(g1, "D2:", N(s.D2), 90);
            cbLay = FormKit.Combo(g1, "Layer cạnh VÁT:", items, Idx(items, s.Lay), 240);
            bPick = PickButton(g1);
            root.Controls.Add(FormKit.Group("Vát góc", g1));

            var g2 = FormKit.Grid();
            tR = FormKit.Row(g2, "Bán kính R:", N(s.R), 90);
            cbLayF = FormKit.Combo(g2, "Layer cạnh BO:", items, Idx(items, s.LayF), 240);
            bPickF = PickButton(g2);
            root.Controls.Add(FormKit.Group("Bo tròn", g2));

            root.Controls.Add(FormKit.OkCancel(this, Save));
            Controls.Add(root);

            bPick.Click += (o, e) => Pick(1);
            bPickF.Click += (o, e) => Pick(2);
            cQc.CheckedChanged += (o, e) => Upd();
            Upd();
            Theme.Apply(this);
        }

        static int Idx(string[] items, string lay) => lay == null ? 0 : System.Math.Max(0, System.Array.IndexOf(items, lay));

        static Button PickButton(TableLayoutPanel g)
        {
            FormKit.Label(g, "");
            var b = new Button { Text = "Chọn cạnh >", Width = 110 };
            g.Controls.Add(b);
            return b;
        }

        void Pick(int which)
        {
            Save();
            PickWhich = which;
            DialogResult = DialogResult.Retry;
            Close();
        }

        void Upd()
        {
            bool vat = !rd[1].Checked, bo = !rd[0].Checked;
            cbLay.Enabled = bPick.Enabled = cQc.Enabled = vat;
            tD1.Enabled = tD2.Enabled = vat && !cQc.Checked;
            tR.Enabled = cbLayF.Enabled = bPickF.Enabled = bo;
        }

        static string LayOf(ComboBox c) => c.SelectedIndex <= 0 ? null : (string)c.SelectedItem;

        // Số âm hoặc không đọc được thì giữ giá trị cũ
        static double Pos(TextBox t, double old)
        {
            double v = FormKit.Num(t, old);
            return v >= 0 ? v : old;
        }

        void Save()
        {
            for (int i = 0; i < 3; i++) if (rd[i].Checked) s.Mode = i;
            s.D1 = Pos(tD1, s.D1);
            s.D2 = Pos(tD2, s.D2);
            s.R = Pos(tR, s.R);
            s.Lay = LayOf(cbLay);
            s.LayF = LayOf(cbLayF);
            s.Qc = cQc.Checked;
        }
    }
}
