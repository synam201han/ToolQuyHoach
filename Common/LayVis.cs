using System.Collections.Generic;
using Autodesk.AutoCAD.DatabaseServices;

namespace ToolQuyHoach.Common
{
    // Đối tượng đang HIỆN trên màn hình theo trạng thái layer (vd. sau LAYISO các layer khác bị tắt / đóng băng).
    // Quy tắc AutoCAD: layer tắt (Off) hoặc đóng băng (Frozen) -> ẩn; đối tượng trong block nằm trên layer 0
    // lấy layer của block chèn; block chèn nằm trên layer đóng băng -> ẩn toàn bộ bên trong.
    internal sealed class LayVis
    {
        readonly Transaction tr;
        readonly ObjectId zero;
        readonly Dictionary<ObjectId, (bool off, bool frz)> cache = new Dictionary<ObjectId, (bool, bool)>();

        public LayVis(Transaction tr, Database db)
        {
            this.tr = tr;
            zero = db.LayerZero;
        }

        (bool off, bool frz) St(ObjectId lay)
        {
            if (lay.IsNull) return (false, false);
            if (!cache.TryGetValue(lay, out var v))
            {
                try
                {
                    var l = (LayerTableRecord)tr.GetObject(lay, OpenMode.ForRead);
                    v = (l.IsOff, l.IsFrozen);
                }
                catch { v = (false, false); }
                cache[lay] = v;
            }
            return v;
        }

        // Layer thực tế dùng để xét hiện / ẩn: đối tượng trên layer 0 trong block -> layer của block chèn (inh)
        public ObjectId Eff(Entity e, ObjectId inh) => e.LayerId == zero && !inh.IsNull ? inh : e.LayerId;

        // Đối tượng có đang hiện không. inh = layer kế thừa từ block chèn bên ngoài (Null nếu nằm thẳng trong Model)
        public bool Shown(Entity e, ObjectId inh = default)
        {
            if (!e.Visible) return false;
            if (St(e.LayerId).frz) return false;
            var s = St(Eff(e, inh));
            return !s.off && !s.frz;
        }

        // Có nên đi vào trong block chèn không (layer của block bị đóng băng -> ẩn toàn bộ)
        public bool Enter(BlockReference br, ObjectId inh = default)
        {
            if (!br.Visible) return false;
            if (St(br.LayerId).frz) return false;
            return !St(Eff(br, inh)).frz;
        }
    }
}
