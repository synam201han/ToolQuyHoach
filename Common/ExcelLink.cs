using System;
using System.Globalization;
using System.Runtime.InteropServices;

namespace ToolQuyHoach.Common
{
    // Kết nối Excel kiểu late-binding (không cần cài Office PIA)
    internal static class ExcelLink
    {
        // Mở 1 Excel mới; null nếu máy không có Excel
        public static dynamic CreateNew()
        {
            var t = Type.GetTypeFromProgID("Excel.Application");
            if (t == null) return null;
            try { return Activator.CreateInstance(t); }
            catch { return null; }
        }

        // Excel đang chạy; null nếu không có
        public static dynamic GetRunning()
        {
            try { return Marshal.GetActiveObject("Excel.Application"); }
            catch { return null; }
        }

        // Giá trị ô / thuộc tính -> chuỗi. Số nguyên không phần lẻ, số thực tối đa 4 số lẻ
        public static string Text(object v)
        {
            switch (v)
            {
                case null: return "";
                case string s: return s;
                case double d:
                    return d == Math.Floor(d) && Math.Abs(d) < 1e15
                        ? ((long)d).ToString(CultureInfo.InvariantCulture)
                        : d.ToString("0.####", CultureInfo.InvariantCulture);
                case float f: return Text((double)f);
                case IFormattable fm: return fm.ToString(null, CultureInfo.InvariantCulture);
                default: return v.ToString();
            }
        }

        // Đọc số, chấp nhận cả dấu phẩy thập phân
        public static bool TryNum(string s, out double d) =>
            double.TryParse((s ?? "").Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out d);
    }
}
