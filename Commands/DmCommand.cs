using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Autodesk.AutoCAD.Colors;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Runtime;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Application;

[assembly: CommandClass(typeof(ToolQuyHoach.Commands.DmCommand))]

namespace ToolQuyHoach.Commands
{
    // DM: đổi màu đối tượng, GIỮ NGUYÊN LAYER.
    //  - block: đổi cả đối tượng bên trong (kể cả block lồng nhau) và attribute của mọi bản sao
    //  - chữ: bỏ mã màu viết trong nội dung MText / Multileader ; Dim: chữ + đường dim theo màu đối tượng
    //  - hỗ trợ Index, True Color, Color Book, ByLayer, ByBlock ; U 1 lần để hoàn tác
    public class DmCommand
    {
        int nTop, nIn, nSkip;
        readonly HashSet<ObjectId> doneBlocks = new HashSet<ObjectId>();

        [CommandMethod("DM", CommandFlags.Modal | CommandFlags.UsePickSet | CommandFlags.Redraw)]
        public void Dm() => Run(true);

        // -DM: gõ màu trên dòng lệnh (số 0-256, ByLayer, ByBlock, hoặc R,G,B) - dùng cho script
        [CommandMethod("-DM", CommandFlags.Modal | CommandFlags.UsePickSet | CommandFlags.Redraw)]
        public void DmCmd() => Run(false);

        static Color Parse(string s)
        {
            s = (s ?? "").Trim();
            if (s.Equals("ByLayer", StringComparison.OrdinalIgnoreCase) || s.Equals("BL", StringComparison.OrdinalIgnoreCase)) return Color.FromColorIndex(ColorMethod.ByLayer, 256);
            if (s.Equals("ByBlock", StringComparison.OrdinalIgnoreCase) || s.Equals("BB", StringComparison.OrdinalIgnoreCase)) return Color.FromColorIndex(ColorMethod.ByBlock, 0);
            var p = s.Split(',');
            if (p.Length == 3 && p.All(x => byte.TryParse(x.Trim(), out _)))
                return Color.FromRgb(byte.Parse(p[0].Trim()), byte.Parse(p[1].Trim()), byte.Parse(p[2].Trim()));
            if (short.TryParse(s, out var i) && i >= 0 && i <= 256)
                return i == 256 ? Color.FromColorIndex(ColorMethod.ByLayer, 256) : i == 0 ? Color.FromColorIndex(ColorMethod.ByBlock, 0) : Color.FromColorIndex(ColorMethod.ByAci, i);
            return null;
        }

        void Run(bool dialog)
        {
            try { Go(dialog); }
            catch (System.Exception ex)
            {
                AcApp.DocumentManager.MdiActiveDocument?.Editor.WriteMessage("\nLỗi DM: " + ex.Message + "\n" + ex.StackTrace);
            }
        }

        void Go(bool dialog)
        {
            var doc = AcApp.DocumentManager.MdiActiveDocument;
            var db = doc.Database;
            var ed = doc.Editor;
            nTop = nIn = nSkip = 0;
            doneBlocks.Clear();

            var sel = ed.SelectImplied();
            if (sel.Status != PromptStatus.OK)
                sel = ed.GetSelection(new PromptSelectionOptions { MessageForAdding = "\nChọn đối tượng cần đổi màu: " });
            if (sel.Status != PromptStatus.OK) { ed.WriteMessage("\nKhông có đối tượng nào được chọn."); return; }
            var ids = sel.Value.GetObjectIds();

            // màu mặc định = màu đối tượng đầu tiên
            Color def;
            using (var tr = db.TransactionManager.StartTransaction())
            {
                def = ((Entity)tr.GetObject(ids[0], OpenMode.ForRead)).Color;
                tr.Commit();
            }
            Color col;
            if (dialog)
            {
                col = Pick(def);
                if (col == null) { ed.WriteMessage("\nĐã hủy lệnh."); return; }
            }
            else
            {
                var r = ed.GetString("\nMàu mới (số 1-255 / ByLayer / ByBlock / R,G,B): ");
                if (r.Status != PromptStatus.OK || (col = Parse(r.StringResult)) == null) { ed.WriteMessage("\nMàu không hợp lệ."); return; }
            }

            bool anyBlock = false;
            using (var tr = db.TransactionManager.StartTransaction())
            {
                foreach (var id in ids)
                {
                    var e = tr.GetObject(id, OpenMode.ForRead) as Entity;
                    if (e == null) continue;
                    if (!Set(tr, e, col)) { nSkip++; continue; }
                    nTop++;
                    if (e is BlockReference br)
                    {
                        anyBlock = true;
                        Atts(tr, br, col);
                        Block(tr, br.BlockTableRecord, col);
                        if (br.IsDynamicBlock) Block(tr, br.DynamicBlockTableRecord, col);
                    }
                }
                // attribute của các bản sao khác của những block vừa đổi màu
                if (doneBlocks.Count > 0)
                {
                    var bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
                    var picked = new HashSet<ObjectId>(ids);
                    foreach (ObjectId bid in bt)
                    {
                        var btr = (BlockTableRecord)tr.GetObject(bid, OpenMode.ForRead);
                        if (btr.IsFromExternalReference || btr.IsDependent) continue;
                        foreach (ObjectId eid in btr)
                        {
                            if (picked.Contains(eid) || eid.ObjectClass.DxfName != "INSERT") continue;
                            var br = (BlockReference)tr.GetObject(eid, OpenMode.ForRead);
                            if (br.AttributeCollection.Count == 0) continue;
                            if (doneBlocks.Contains(br.BlockTableRecord) || br.IsDynamicBlock && doneBlocks.Contains(br.DynamicBlockTableRecord))
                                Atts(tr, br, col);
                        }
                    }
                }
                tr.Commit();
            }
            ed.SetImpliedSelection(new ObjectId[0]);
            if (anyBlock) ed.Regen();
            ed.WriteMessage($"\nĐã đổi màu {nTop} đối tượng" + (nIn > 0 ? $" và {nIn} đối tượng bên trong block" : "") +
                            $" sang màu {Name(col)}, layer giữ nguyên.");
            if (nSkip > 0) ed.WriteMessage($" Bỏ qua {nSkip} đối tượng nằm trên layer khóa.");
        }

        // tách riêng để chỉ nạp thư viện hộp thoại màu khi thật sự cần
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        static Color Pick(Color def)
        {
            var cd = new Autodesk.AutoCAD.Windows.ColorDialog { Color = def, IncludeByBlockByLayer = true };
            return cd.ShowDialog() == System.Windows.Forms.DialogResult.OK ? cd.Color : null;
        }

        static string Name(Color c)
        {
            if (c.IsByLayer) return "ByLayer";
            if (c.IsByBlock) return "ByBlock";
            if (c.HasBookName) return c.BookName + " " + c.ColorName;
            if (c.ColorMethod == ColorMethod.ByColor) return $"RGB {c.Red},{c.Green},{c.Blue}";
            return "số " + c.ColorIndex;
        }

        static bool Locked(Transaction tr, Entity e) => ((LayerTableRecord)tr.GetObject(e.LayerId, OpenMode.ForRead)).IsLocked;

        // gán màu + sửa chữ / dim để chữ đổi theo ; false = layer khóa
        static bool Set(Transaction tr, Entity e, Color col)
        {
            if (Locked(tr, e)) return false;
            if (!e.IsWriteEnabled) e.UpgradeOpen();
            e.Color = col;
            FixText(e);
            return true;
        }

        static void FixText(Entity e)
        {
            var bb = Color.FromColorIndex(ColorMethod.ByBlock, 0);
            switch (e)
            {
                case MText mt:
                {
                    var s = Strip(mt.Contents);
                    if (s != mt.Contents) mt.Contents = s;
                    break;
                }
                case MLeader ml:
                    try
                    {
                        ml.TextColor = bb;
                        ml.LeaderLineColor = bb;
                        if (ml.ContentType == ContentType.MTextContent && ml.MText != null)
                        {
                            var m = ml.MText;
                            var s = Strip(m.Contents);
                            if (s != m.Contents) { m.Contents = s; ml.MText = m; }
                        }
                    }
                    catch { }
                    break;
                case Dimension d:
                    try
                    {
                        d.Dimclrt = bb;
                        d.Dimclrd = bb;
                        d.Dimclre = bb;
                        var s = Strip(d.DimensionText ?? "");
                        if (s != (d.DimensionText ?? "")) d.DimensionText = s;
                    }
                    catch { }
                    break;
                case Leader ld:
                    try { ld.Dimclrd = bb; } catch { }
                    break;
            }
        }

        // bỏ mã màu \Cn; \cn; trong nội dung chữ, giữ các định dạng khác (kể cả \\)
        static string Strip(string s)
        {
            if (string.IsNullOrEmpty(s) || s.IndexOf('\\') < 0) return s;
            var sb = new StringBuilder(s.Length);
            int i = 0;
            while (i < s.Length)
            {
                if (s[i] == '\\' && i + 1 < s.Length)
                {
                    char d = s[i + 1];
                    if (d == 'C' || d == 'c')
                    {
                        int j = s.IndexOf(';', i + 2);
                        if (j > i + 2 && s.Substring(i + 2, j - i - 2).All(char.IsDigit)) { i = j + 1; continue; }
                    }
                    sb.Append(s[i]).Append(d);
                    i += 2;
                    continue;
                }
                sb.Append(s[i++]);
            }
            return sb.ToString();
        }

        void Atts(Transaction tr, BlockReference br, Color col)
        {
            foreach (ObjectId aid in br.AttributeCollection)
            {
                var a = (AttributeReference)tr.GetObject(aid, OpenMode.ForRead);
                if (Set(tr, a, col)) nIn++; else nSkip++;
            }
        }

        // đổi màu mọi đối tượng trong định nghĩa block (bỏ qua xref), đi vào cả block lồng nhau
        void Block(Transaction tr, ObjectId bid, Color col)
        {
            if (bid.IsNull || !doneBlocks.Add(bid)) return;
            var btr = (BlockTableRecord)tr.GetObject(bid, OpenMode.ForRead);
            if (btr.IsFromExternalReference || btr.IsDependent || btr.IsLayout) return;
            foreach (ObjectId eid in btr)
            {
                if (!(tr.GetObject(eid, OpenMode.ForRead) is Entity e)) continue;
                if (!Set(tr, e, col)) { nSkip++; continue; }
                nIn++;
                if (e is BlockReference br)
                {
                    Block(tr, br.BlockTableRecord, col);
                    if (br.IsDynamicBlock) Block(tr, br.DynamicBlockTableRecord, col);
                }
            }
        }
    }
}
