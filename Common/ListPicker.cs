using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Application;

namespace ToolQuyHoach.Common
{
    // Hộp thoại chọn 1 mục trong danh sách
    internal sealed class ListPicker : Form
    {
        readonly ListBox lb;

        // Trả về vị trí mục được chọn (0..), -1 nếu hủy
        public static int Pick(string title, IList<string> items)
        {
            using (var f = new ListPicker(title, items))
                return AcApp.ShowModalDialog(f) == DialogResult.OK ? f.lb.SelectedIndex : -1;
        }

        ListPicker(string title, IList<string> items)
        {
            Text = title;
            Font = new Font("Segoe UI", 9f);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterScreen;
            MaximizeBox = MinimizeBox = false;
            ShowInTaskbar = false;
            ClientSize = new Size(360, 260);

            lb = new ListBox { Dock = DockStyle.Fill, IntegralHeight = false };
            foreach (var s in items) lb.Items.Add(s);
            if (lb.Items.Count > 0) lb.SelectedIndex = 0;
            lb.DoubleClick += (o, e) => { if (lb.SelectedIndex >= 0) { DialogResult = DialogResult.OK; Close(); } };

            var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, Width = 80 };
            var cancel = new Button { Text = "Hủy", DialogResult = DialogResult.Cancel, Width = 80 };
            var btns = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, Height = 36, Padding = new Padding(4) };
            btns.Controls.Add(cancel);
            btns.Controls.Add(ok);
            AcceptButton = ok;
            CancelButton = cancel;

            Controls.Add(lb);
            Controls.Add(btns);
            Theme.Apply(this);
        }
    }
}
