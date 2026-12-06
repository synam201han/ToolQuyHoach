using System;
using Autodesk.AutoCAD.Runtime;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Application;

[assembly: CommandClass(typeof(ToolQuyHoach.Menu.MenuCommands))]
[assembly: ExtensionApplication(typeof(ToolQuyHoach.Menu.ToolApp))]

namespace ToolQuyHoach.Menu
{
    public class MenuCommands
    {
        // TQH: mở menu danh sách lệnh
        [CommandMethod("TQH")]
        public void Qh() => FrmMenu.ShowMenu();
    }

    // Chạy khi DLL được nạp (NETLOAD / tự nạp): hiện menu nếu người dùng không tắt
    public class ToolApp : IExtensionApplication
    {
        public void Initialize()
        {
            try
            {
                if (MenuPrefs.ShowOnStartup) AcApp.Idle += OnFirstIdle;
            }
            catch (System.Exception ex) { Log(ex.ToString()); }
        }

        // chờ AutoCAD rảnh (bản vẽ đã mở xong) mới hiện menu, chỉ 1 lần.
        // Lỗi trong sự kiện Idle mà không bắt sẽ làm sập cả AutoCAD -> ghi log rồi bỏ qua
        static void OnFirstIdle(object sender, EventArgs e)
        {
            try
            {
                AcApp.Idle -= OnFirstIdle;
                if (AcApp.DocumentManager.MdiActiveDocument != null) FrmMenu.ShowMenu();
            }
            catch (System.Exception ex) { Log(ex.ToString()); }
        }

        // Ghi lỗi lúc nạp DLL: %APPDATA%\ToolQuyHoach\error.log
        internal static void Log(string m)
        {
            try
            {
                string p = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ToolQuyHoach", "error.log");
                System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(p));
                System.IO.File.AppendAllText(p, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss ") + m + Environment.NewLine);
            }
            catch { }
        }

        public void Terminate() { }
    }
}
