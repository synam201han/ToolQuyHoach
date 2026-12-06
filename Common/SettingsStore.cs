using System;
using System.IO;
using System.Xml.Serialization;

namespace ToolQuyHoach.Common
{
    // Lưu / đọc cài đặt của từng lệnh: %APPDATA%\ToolQuyHoach\<tên>.xml (giữ qua các lần mở AutoCAD)
    internal static class SettingsStore
    {
        static string PathOf(string name) =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ToolQuyHoach", name + ".xml");

        public static T Load<T>(string name) where T : new()
        {
            try
            {
                using (var fs = File.OpenRead(PathOf(name)))
                    return (T)new XmlSerializer(typeof(T)).Deserialize(fs);
            }
            catch { return new T(); }
        }

        // Bản sao độc lập của 1 cài đặt (qua XML)
        public static object CloneXml(object value)
        {
            var xs = new XmlSerializer(value.GetType());
            using (var ms = new MemoryStream())
            {
                xs.Serialize(ms, value);
                ms.Position = 0;
                return xs.Deserialize(ms);
            }
        }

        public static void Save<T>(string name, T value)
        {
            try
            {
                var p = PathOf(name);
                Directory.CreateDirectory(Path.GetDirectoryName(p));
                using (var fs = File.Create(p))
                    new XmlSerializer(typeof(T)).Serialize(fs, value);
            }
            catch { }
        }
    }
}
