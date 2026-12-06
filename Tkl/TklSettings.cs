namespace ToolQuyHoach.Tkl
{
    // Cài đặt lệnh TKL - giữ trong phiên AutoCAD (như *TKL:cfg* của bản LISP)
    internal sealed class TklSettings
    {
        public static TklSettings Current = new TklSettings();

        public int Mode = 0;              // 0 tạo mới, 1 đã có nét bo, 2 đã có hatch
        // Đường biên lô
        public string Lay = "LO_DAT";
        public int Col = 3;
        public int Unt = 0;               // 0 m, 1 mm, 2 cm
        public double Gap = 0;            // nối ảo nét hở < gap (0 = tự động)
        // Ghi chú lô
        public bool Lbl = true;
        public string Pre = "L";
        public int Num = 1;
        public bool Kt = true;
        public int Kdc = 2;
        public double Txh = 2.5;
        // Hatch
        public bool Hat = true;
        public int Hmd = 1;               // 0 mỗi lô 1 màu, 1 theo loại lô
        public string Pat = "SOLID";
        public double Hsc = 1;
        public string Hpre = "HATCH_";
        public bool Hasc = false;
        // Bộ đếm lô
        public bool Tkn = true, Tkl = true;
        public int Nhom = 0;              // 0 tự động, 1 LK, 2 SL, 3 DL
        public string Cdl = "12x18 12x20";
        public string Clk = "5x10 5x12 5x14 5x15 7x20 8x20";
        public string Csl = "8x18 8x20 9x18 9x20";
        public double Ktol = 0.3, Atol = 2, Vgoc = 3, Vcanh = 5, Btw = 11, Btl = 16;
        public bool Vat = true, Tkv = true, Tkp = true, Tkh = true;
        public bool Xls = false;         // xuất bảng thống kê ra Excel (chọn sheet như XTB)

        public TklSettings Clone() => (TklSettings)MemberwiseClone();
    }
}
