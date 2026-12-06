using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using ToolQuyHoach.Common;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Application;

namespace ToolQuyHoach.Menu
{
    // Menu danh sách lệnh: nháy đúp (hoặc Enter) để chạy lệnh
    internal sealed class FrmMenu : Form
    {
        static FrmMenu current;

        readonly ListView lv;
        readonly CheckBox cbNoStartup;

        // Mở menu (không chặn AutoCAD); đã mở thì đưa lên trước
        public static void ShowMenu()
        {
            if (current == null || current.IsDisposed) current = new FrmMenu();
            if (current.Visible) current.Activate();
            else AcApp.ShowModelessDialog(current);
        }

        FrmMenu()
        {
            Text = "Tool Quy hoạch - Danh sách lệnh";
            Font = new Font("Segoe UI", 8f);
            FormBorderStyle = FormBorderStyle.SizableToolWindow;
            StartPosition = FormStartPosition.CenterScreen;
            ShowInTaskbar = false;
            Size = new Size(470, 620);
            MinimumSize = new Size(380, 400);

            var grp = new GroupBox { Text = "TQH - Lệnh chương trình", Dock = DockStyle.Fill, Padding = new Padding(6) };
            lv = new ListView
            {
                View = View.Details, FullRowSelect = true, HeaderStyle = ColumnHeaderStyle.None,
                MultiSelect = false, Dock = DockStyle.Fill, BorderStyle = BorderStyle.None
            };
            lv.Columns.Add("Lệnh", 70);
            lv.Columns.Add("Mô tả", 330);
            foreach (var g in CommandCatalog.All.Select(c => c.Group).Distinct())
            {
                // dòng tiêu đề nhóm (không chạy được)
                lv.Items.Add(new ListViewItem(new[] { "", g.ToUpper() }) { ForeColor = Theme.Accent, Font = new Font(Font, FontStyle.Bold) });
                foreach (var c in CommandCatalog.All.Where(c => c.Group == g))
                {
                    var it = new ListViewItem(new[] { "  " + c.Name, "-   " + c.Desc })
                    {
                        Tag = c,
                        ForeColor = c.Ported ? Theme.Fore : Theme.Muted,
                        ToolTipText = (c.Ported ? "Đã chuyển C#" : "Còn chạy bằng LISP - cần APPLOAD file: " + c.Source)
                    };
                    lv.Items.Add(it);
                }
            }
            lv.ShowItemToolTips = true;
            lv.ItemActivate += (o, e) => RunSelected();
            lv.Resize += (o, e) => lv.Columns[1].Width = Math.Max(120, lv.ClientSize.Width - lv.Columns[0].Width - 4);
            grp.Controls.Add(lv);

            var note = new Label
            {
                Dock = DockStyle.Bottom, Height = 28, ForeColor = Theme.Muted, Padding = new Padding(4, 6, 4, 0),
                Text = "Hoài Nam phát triển"
            };

            cbNoStartup = new CheckBox
            {
                Text = "Không hiển thị hộp thoại khi khởi động", AutoSize = true,
                Checked = !MenuPrefs.ShowOnStartup, Margin = new Padding(3, 8, 3, 3)
            };
            cbNoStartup.CheckedChanged += (o, e) => MenuPrefs.ShowOnStartup = !cbNoStartup.Checked;
            var btnClose = new Button { Text = "Đóng", Width = 90 };
            btnClose.Click += (o, e) => Hide();
            CancelButton = btnClose;

            var bottom = new TableLayoutPanel { Dock = DockStyle.Bottom, Height = 36, ColumnCount = 2 };
            bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            bottom.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            bottom.Controls.Add(cbNoStartup, 0, 0);
            bottom.Controls.Add(btnClose, 1, 0);

            Controls.Add(grp);
            Controls.Add(note);
            Controls.Add(bottom);
            Theme.Apply(this);

            // đóng = ẩn, giữ lại vị trí cho lần mở sau
            FormClosing += (o, e) =>
            {
                if (e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Hide(); }
            };
        }

        void RunSelected()
        {
            if (lv.SelectedItems.Count == 0 || !(lv.SelectedItems[0].Tag is CmdInfo c)) return;
            var doc = AcApp.DocumentManager.MdiActiveDocument;
            if (doc == null) return;
            // gửi lệnh vào dòng lệnh: chạy được cả lệnh C# lẫn lệnh LISP đã nạp
            doc.SendStringToExecute(c.Name + " ", true, false, false);
            try { Autodesk.AutoCAD.Internal.Utils.SetFocusToDwgView(); } catch { }
        }
    }

    // Tùy chọn của menu, lưu trong %APPDATA%\ToolQuyHoach\menu.ini
    internal static class MenuPrefs
    {
        static string FilePath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ToolQuyHoach", "menu.ini");

        public static bool ShowOnStartup
        {
            get
            {
                try { return !File.Exists(FilePath) || !File.ReadAllText(FilePath).Contains("showOnStartup=0"); }
                catch { return true; }
            }
            set
            {
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
                    File.WriteAllText(FilePath, "showOnStartup=" + (value ? "1" : "0"));
                }
                catch { }
            }
        }
    }
}
