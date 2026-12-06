using System.Drawing;
using System.Windows.Forms;

namespace ToolQuyHoach.Common
{
    // Màu giao diện chung cho mọi hộp thoại: nền xanh than, chữ trắng, nút nền trắng chữ đen
    internal static class Theme
    {
        public static readonly Color Back = Color.FromArgb(43, 54, 67);
        public static readonly Color Fore = Color.White;
        public static readonly Color Muted = Color.FromArgb(170, 182, 194);   // chữ ghi chú, lệnh chưa chuyển
        public static readonly Color Accent = Color.FromArgb(255, 196, 92);   // tiêu đề nhóm, gợi ý

        public static void Apply(Form f)
        {
            f.BackColor = Back;
            f.ForeColor = Fore;
            Walk(f);
        }

        static void Walk(Control parent)
        {
            foreach (Control c in parent.Controls)
            {
                switch (c)
                {
                    case Button b:
                        b.UseVisualStyleBackColor = false;
                        b.BackColor = Color.White;
                        b.ForeColor = Color.Black;
                        b.FlatStyle = FlatStyle.Flat;
                        break;
                    case GroupBox g:
                        g.ForeColor = Fore;      // vẽ phẳng để chữ tiêu đề nhóm theo màu trắng
                        g.FlatStyle = FlatStyle.Flat;
                        break;
                    case ListView _:
                    case ListBox _:
                        c.BackColor = Back;
                        c.ForeColor = Fore;
                        break;
                }
                Walk(c);
            }
        }
    }
}
