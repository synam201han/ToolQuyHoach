using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Autodesk.AutoCAD.DatabaseServices;

namespace ToolQuyHoach.Common
{
    // Đọc Attribute có Field diện tích link với Hatch / Polyline (kiểu lệnh N1 tạo ra)
    internal static class FieldArea
    {
        static readonly Regex RxId = new Regex(@"_ObjId\s+(-?\d+)\s*>%\s*\)\s*\.Area", RegexOptions.IgnoreCase);
        static readonly Regex RxDec = new Regex(@"%pr(\d+)", RegexOptions.IgnoreCase);
        static readonly Regex RxFac = new Regex(@"%ct8\[([0-9.eE+-]+)\]", RegexOptions.IgnoreCase);

        // Mã field gồm cả field con, có _ObjId của đối tượng đang link
        static void Collect(Field f, List<string> codes)
        {
            codes.Add(f.GetFieldCode(FieldCodeFlags.AddMarkers | FieldCodeFlags.FieldCode));
            foreach (var c in f.GetChildren()) Collect(c, codes);
        }

        // Diện tích theo các đối tượng đang link (đã đổi đơn vị theo định dạng của Field, ví dụ m2 -> ha).
        // dec = số lẻ định dạng trong Field. null: không link diện tích, hoặc đối tượng link đã mất
        public static double? Read(AttributeReference a, Transaction tr, out int dec)
        {
            dec = 2;
            if (!a.HasFields) return null;
            var codes = new List<string>();
            try { Collect((Field)tr.GetObject(a.GetField(), OpenMode.ForRead), codes); }
            catch { return null; }
            string all = string.Join(" ", codes);
            var ids = RxId.Matches(all).Cast<Match>().Select(m => m.Groups[1].Value).Distinct().ToList();
            if (ids.Count == 0) return null;
            double sum = 0;
            foreach (var s in ids)
            {
                var area = AreaOf(new ObjectId(new IntPtr(long.Parse(s, CultureInfo.InvariantCulture))), tr);
                if (!area.HasValue) return null;
                sum += area.Value;
            }
            var md = RxDec.Match(all);
            if (md.Success) dec = int.Parse(md.Groups[1].Value, CultureInfo.InvariantCulture);
            var mf = RxFac.Match(all);
            if (mf.Success && double.TryParse(mf.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var fac)) sum *= fac;
            return sum;
        }

        // Attribute có Field link diện tích không (dù đối tượng link còn hay mất)
        public static bool IsAreaLink(AttributeReference a, Transaction tr)
        {
            if (!a.HasFields) return false;
            var codes = new List<string>();
            try { Collect((Field)tr.GetObject(a.GetField(), OpenMode.ForRead), codes); }
            catch { return false; }
            return RxId.IsMatch(string.Join(" ", codes));
        }

        static double? AreaOf(ObjectId id, Transaction tr)
        {
            try
            {
                if (!id.IsValid || id.IsErased) return null;
                switch (tr.GetObject(id, OpenMode.ForRead))
                {
                    case Hatch h: return Rch.RchHatch.AreaOf(h, Rch.RchHatch.Loops(h));
                    case Curve c: return c.Area;
                }
            }
            catch { }
            return null;
        }
    }
}
