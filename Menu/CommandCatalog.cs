using System.Collections.Generic;

namespace ToolQuyHoach.Menu
{
    // 1 lệnh trong menu
    internal sealed class CmdInfo
    {
        public string Name;       // tên lệnh gõ trong AutoCAD
        public string Desc;       // mô tả ngắn
        public string Group;      // nhóm hiển thị
        public bool Ported;       // true = đã chuyển sang C# (có trong DLL), false = còn chạy bằng LISP
        public string Source;     // file LISP gốc

        public CmdInfo(string group, string name, string desc, bool ported, string source)
        {
            Group = group; Name = name; Desc = desc; Ported = ported; Source = source;
        }
    }

    // Danh mục lệnh của bộ công cụ. Chuyển xong lệnh nào thì đổi Ported = true.
    internal static class CommandCatalog
    {
        const string GrLo = "Lô đất & thống kê";
        const string GrDt = "Diện tích & chỉ tiêu";
        const string GrTd = "Tọa độ mốc ranh";
        const string GrCay = "Cảnh quan";
        const string GrXl = "Excel - Attribute";
        const string GrIn = "Ghép khung in & Layout";
        const string GrTi = "Tiện ích";

        public static readonly List<CmdInfo> All = new List<CmdInfo>
        {
            new CmdInfo(GrLo, "TKL",    "Bo lô, hatch, đếm lô", true,  "TKL THONG KE LO -V2.lsp"),
            new CmdInfo(GrLo, "RDL",    "Rải block vào tâm lô theo loại", true, "(lệnh mới)"),
            new CmdInfo(GrLo, "CL",     "Chia lô thẳng, cong, góc vát / bo", true, "ca1 CL chia lo.lsp"),
            new CmdInfo(GrLo, "CLZ",    "Quét nét chia lô -> vẽ zigzag song lập", true, "ca1 CL chia lo.lsp"),
            new CmdInfo(GrLo, "FDT",    "Sửa lô diện tích lẻ x,9999", true, "(lệnh mới)"),

            new CmdInfo(GrDt, "N1",    "Ghi diện tích, chỉ tiêu", true, "N1_Area_V9.4.lsp"),
            new CmdInfo(GrDt, "N2",    "Bắn tem lô vào tâm bo lô", true, "(lệnh mới)"),

            new CmdInfo(GrTd, "VC",     "Mốc, bảng tọa độ ranh", true, "vc3 - v1.2 BAN TOA DO RANH.lsp"),

            new CmdInfo(GrCay, "RCH",   "Rải cây trong hatch", true, "RaiCay_MatDo.lsp"),

            new CmdInfo(GrXl, "XTB",    "Attribute -> Excel",                 true, "XTB.lsp"),
            new CmdInfo(GrXl, "XTH",    "Diện tích Hatch theo ranh -> Excel", true, "XTH_v5.lsp"),
            new CmdInfo(GrXl, "NTB1",   "Excel -> Attribute",           true, "NTBv4.1 NHẬP DU LIEU CAP NHAT BLOCK.lsp"),

            new CmdInfo(GrIn, "GK",     "Ghép khung in, layout", true, "GHEPKHUNG noi.lsp"),
            new CmdInfo(GrIn, "INL",    "In hàng loạt theo khung, gộp PDF", true, "(lệnh mới)"),

            new CmdInfo(GrTi, "ZR",     "Zoom 2 điểm",             true, "ZR .Lsp"),
            new CmdInfo(GrTi, "VFF",    "Vát góc, bo tròn",  true, "VG_VAT_NHIEU_GOC.lsp"),
            new CmdInfo(GrTi, "OM",     "Offset nhiều khoảng cách", true, "om OFFSET MUNTIPE .lsp"),
            new CmdInfo(GrTi, "ODA",    "Vẽ đường, offset liên tục", true, "(lệnh mới)"),
            new CmdInfo(GrTi, "DM",     "Đổi màu, giữ layer", true, "DM đổi màu đối tượng.lsp"),
            new CmdInfo(GrTi, "DLB",    "Đổi layer đối tượng trong block", true, "(lệnh mới)"),
            new CmdInfo(GrTi, "WB",     "Wipeout che nền", true, "[WB] Wipeoutblock_final.lsp"),
            new CmdInfo(GrTi, "TTD",    "Tịnh tiến polyline", true, "(lệnh mới)"),
            new CmdInfo(GrTi, "DVG",   "Dim vát góc", true, "(lệnh mới)"),
            new CmdInfo(GrTi, "DPL",   "Dim từng cạnh polyline", true, "(lệnh mới)"),
            new CmdInfo(GrTi, "CBA",   "Xóa đối tượng trùng", true, "CBA LOC DOI RUONG TRUNG.lsp"),
            new CmdInfo(GrTi, "RKH",   "Rải ký hiệu", true, "(lệnh mới)"),
        };
    }
}
