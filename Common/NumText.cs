using System;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace ToolQuyHoach.Common
{
    // Chuỗi số trong tem <-> số thật: "7.080,10", "7080,1", "12.5"
    internal static class NumText
    {
        static readonly Regex RxDotThou = new Regex(@"^[+-]?[1-9]\d{0,2}(\.\d{3})+(,\d+)?$");
        static readonly Regex RxComThou = new Regex(@"^[+-]?[1-9]\d{0,2}(,\d{3})+\.\d+$");
        static readonly Regex RxPlain = new Regex(@"^[+-]?(0|[1-9]\d*)([.,]\d+)?$");

        // Không phải số (hoặc phải giữ dạng chữ, vd "007", số quá 15 chữ số) -> false.
        // dec: số chữ số lẻ ; thou: có dấu phân cách hàng nghìn ; sep: dấu thập phân ('\0' nếu không có phần lẻ)
        public static bool Parse(string s, out double v, out int dec, out bool thou, out char sep)
        {
            v = 0; dec = 0; thou = false; sep = '\0';
            s = (s ?? "").Trim();
            string t;
            if (RxDotThou.IsMatch(s)) { thou = true; t = s.Replace(".", "").Replace(',', '.'); sep = s.Contains(',') ? ',' : '\0'; }
            else if (RxComThou.IsMatch(s)) { thou = true; t = s.Replace(",", ""); sep = '.'; }
            else if (RxPlain.IsMatch(s)) { t = s.Replace(',', '.'); sep = s.Contains(',') ? ',' : s.Contains('.') ? '.' : '\0'; }
            else return false;
            if (t.Count(char.IsDigit) > 15) return false;
            int p = t.IndexOf('.');
            dec = p < 0 ? 0 : t.Length - p - 1;
            return double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out v);
        }

        // Số -> chuỗi với dec số lẻ, dấu thập phân sep, có / không phân cách hàng nghìn (khác dấu thập phân)
        public static string Format(double v, int dec, char sep, bool thou)
        {
            string s = v.ToString((thou ? "#,##0" : "0") + (dec > 0 ? "." + new string('0', dec) : ""), CultureInfo.InvariantCulture);
            char th = sep == '.' ? ',' : '.';
            return new string(s.Select(c => c == ',' ? th : c == '.' ? sep : c).ToArray());
        }

        // Ghi số mới theo đúng kiểu của chuỗi cũ; chuỗi cũ không phải số -> dấu phẩy, tối đa 4 số lẻ
        public static string FormatLike(double v, string old)
        {
            if (Parse(old, out _, out int dec, out bool thou, out char sep))
                return Format(v, dec, sep == '\0' ? ',' : sep, thou);
            return v.ToString("0.####", CultureInfo.InvariantCulture).Replace('.', ',');
        }
    }
}
