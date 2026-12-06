using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Forms;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Runtime;
using ToolQuyHoach.Common;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Application;

[assembly: CommandClass(typeof(ToolQuyHoach.Commands.DlbCommand))]

namespace ToolQuyHoach.Commands
{
    // Cài đặt DLB (lưu %APPDATA%\ToolQuyHoach\dlb.xml)
    public class DlbSettings
    {
        public string Layer = "0";
        public bool Atts = true;       // đổi cả attribute
        public bool Outer = false;     // đổi cả layer của chính block (bên ngoài)
    }

    // DLB: đổi mọi đối tượng bên trong block (kể cả block lồng nhau, block động, attribute) về 1 layer.
    // Sửa định nghĩa block -> mọi bản sao cùng tên đều đổi theo. U 1 lần để hoàn tác.
    public class DlbCommand
    {
        int nIn, nSkip;
        readonly HashSet<ObjectId> done = new HashSet<ObjectId>();

        [CommandMethod("DLB", CommandFlags.Modal | CommandFlags.UsePickSet | CommandFlags.Redraw)]
        public void Dlb()
        {
            var doc = AcApp.DocumentManager.MdiActiveDocument;
            var db = doc.Database;
            var ed = doc.Editor;
            try
            {
                nIn = nSkip = 0;
                done.Clear();
                var filter = new SelectionFilter(new[] { new TypedValue((int)DxfCode.Start, "INSERT") });
                var sel = ed.SelectImplied();
                if (sel.Status != PromptStatus.OK)
                    sel = ed.GetSelection(new PromptSelectionOptions { MessageForAdding = "\nQuét chọn các block cần đổi layer đối tượng bên trong: " }, filter);
                if (sel.Status != PromptStatus.OK) return;
                var ids = sel.Value.GetObjectIds();

                var s = SettingsStore.Load<DlbSettings>("dlb");
                List<string> layers;
                using (var tr = db.TransactionManager.StartTransaction())
                {
                    var lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
                    layers = lt.Cast<ObjectId>().Select(i => (LayerTableRecord)tr.GetObject(i, OpenMode.ForRead))
                               .Where(l => !l.IsDependent).Select(l => l.Name).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
                    tr.Commit();
                }
                if (!layers.Contains(s.Layer, StringComparer.OrdinalIgnoreCase)) s.Layer = "0";
                using (var f = new DlbForm(s, layers))
                    if (AcApp.ShowModalDialog(f) != DialogResult.OK) return;
                s.Layer = (s.Layer ?? "").Trim();
                try { SymbolUtilityServices.ValidateSymbolName(s.Layer, false); }
                catch { ed.WriteMessage($"\nTên layer \"{s.Layer}\" không hợp lệ."); return; }
                SettingsStore.Save("dlb", s);

                int nBlk = 0, nOut = 0;
                bool created = false;
                using (var tr = db.TransactionManager.StartTransaction())
                {
                    var lt = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForRead);
                    ObjectId lid;
                    if (lt.Has(s.Layer)) lid = lt[s.Layer];
                    else
                    {
                        lt.UpgradeOpen();
                        var lr = new LayerTableRecord { Name = s.Layer };
                        lid = lt.Add(lr);
                        tr.AddNewlyCreatedDBObject(lr, true);
                        created = true;
                    }

                    var picked = new HashSet<ObjectId>(ids);
                    foreach (var id in ids)
                    {
                        if (!(tr.GetObject(id, OpenMode.ForRead) is BlockReference br)) continue;
                        nBlk++;
                        if (s.Outer && Set(tr, br, lid)) nOut++;
                        if (s.Atts) Atts(tr, br, lid);
                        Block(tr, br.BlockTableRecord, lid);
                        if (br.IsDynamicBlock) Block(tr, br.DynamicBlockTableRecord, lid);
                    }
                    // attribute nằm ở từng bản sao -> đổi cả ở các bản sao khác của những block vừa sửa
                    if (s.Atts && done.Count > 0)
                    {
                        var bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
                        foreach (ObjectId bid in bt)
                        {
                            var btr = (BlockTableRecord)tr.GetObject(bid, OpenMode.ForRead);
                            if (btr.IsFromExternalReference || btr.IsDependent) continue;
                            foreach (ObjectId eid in btr)
                            {
                                if (picked.Contains(eid) || eid.ObjectClass.DxfName != "INSERT") continue;
                                var br = (BlockReference)tr.GetObject(eid, OpenMode.ForRead);
                                if (br.AttributeCollection.Count == 0) continue;
                                if (done.Contains(br.BlockTableRecord) || br.IsDynamicBlock && done.Contains(br.DynamicBlockTableRecord))
                                    Atts(tr, br, lid);
                            }
                        }
                    }
                    tr.Commit();
                }
                ed.SetImpliedSelection(new ObjectId[0]);
                ed.Regen();
                ed.WriteMessage($"\n-> DLB: {nBlk} block, đã đổi {nIn} đối tượng bên trong sang layer \"{s.Layer}\"" +
                                (created ? " (layer mới tạo)" : "") + (nOut > 0 ? $"; {nOut} block đổi cả layer bên ngoài" : "") + ".");
                if (nSkip > 0) ed.WriteMessage($" Bỏ qua {nSkip} đối tượng nằm trên layer khóa.");
            }
            catch (System.Exception ex) { ed.WriteMessage("\nLỗi DLB: " + ex.Message); }
        }

        static bool Set(Transaction tr, Entity e, ObjectId lid)
        {
            if (e.LayerId == lid) return true;
            if (((LayerTableRecord)tr.GetObject(e.LayerId, OpenMode.ForRead)).IsLocked) return false;
            if (!e.IsWriteEnabled) e.UpgradeOpen();
            e.LayerId = lid;
            return true;
        }

        void Atts(Transaction tr, BlockReference br, ObjectId lid)
        {
            foreach (ObjectId aid in br.AttributeCollection)
            {
                var a = (AttributeReference)tr.GetObject(aid, OpenMode.ForRead);
                if (Set(tr, a, lid)) nIn++; else nSkip++;
            }
        }

        // mọi đối tượng trong định nghĩa block (bỏ qua xref), đi vào cả block lồng nhau
        void Block(Transaction tr, ObjectId bid, ObjectId lid)
        {
            if (bid.IsNull || !done.Add(bid)) return;
            var btr = (BlockTableRecord)tr.GetObject(bid, OpenMode.ForRead);
            if (btr.IsFromExternalReference || btr.IsDependent || btr.IsLayout) return;
            foreach (ObjectId eid in btr)
            {
                if (!(tr.GetObject(eid, OpenMode.ForRead) is Entity e)) continue;
                if (!Set(tr, e, lid)) { nSkip++; continue; }
                nIn++;
                if (e is BlockReference br)
                {
                    Block(tr, br.BlockTableRecord, lid);
                    if (br.IsDynamicBlock) Block(tr, br.DynamicBlockTableRecord, lid);
                }
            }
            // block động: các bản ẩn danh (*U) cũng dùng chung nội dung
            if (btr.IsDynamicBlock)
                foreach (ObjectId aid in btr.GetAnonymousBlockIds()) Block(tr, aid, lid);
        }
    }

    internal sealed class DlbForm : Form
    {
        public DlbForm(DlbSettings s, List<string> layers)
        {
            FormKit.Setup(this, "Đổi layer đối tượng trong block (DLB)");
            var root = new TableLayoutPanel { ColumnCount = 1, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink };
            var g = FormKit.Grid();
            FormKit.Label(g, "Layer đích:");
            var cb = new ComboBox { DropDownStyle = ComboBoxStyle.DropDown, Width = 220, AutoCompleteMode = AutoCompleteMode.SuggestAppend, AutoCompleteSource = AutoCompleteSource.ListItems };
            cb.Items.AddRange(layers.ToArray());
            cb.Text = s.Layer;
            g.Controls.Add(cb);
            var cA = FormKit.Check(g, "Đổi cả attribute", s.Atts);
            var cO = FormKit.Check(g, "Đổi cả layer của chính block (bên ngoài)", s.Outer);
            FormKit.Note(g, "Chọn layer có sẵn hoặc gõ tên mới (tự tạo). Đổi trong định nghĩa block nên mọi bản sao cùng tên đều đổi theo; đối tượng trên layer khóa được bỏ qua.");
            root.Controls.Add(FormKit.Group("Thông số", g));
            root.Controls.Add(FormKit.OkCancel(this, () => { s.Layer = cb.Text; s.Atts = cA.Checked; s.Outer = cO.Checked; }));
            Controls.Add(root);
            Theme.Apply(this);
        }
    }
}
