#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Web.Script.Serialization;

namespace YiKouTianYa.Saver
{
    /// <summary>动作时间轴 actions.json 美化序列化：保留键顺序、2 空格缩进，供设置页保存复用。</summary>
    internal static class ActionJsonPretty
    {
        private static readonly JavaScriptSerializer Serializer = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };

        public static string Serialize(object? value)
        {
            var sb = new StringBuilder();
            Write(sb, value, 0);
            sb.Append('\n');
            return sb.ToString();
        }

        private static void Write(StringBuilder sb, object? value, int indent)
        {
            string pad = new string(' ', indent);
            string padIn = new string(' ', indent + 2);
            if (value == null) { sb.Append("null"); return; }
            if (value is string s) { sb.Append(Serializer.Serialize(s)); return; }
            if (value is bool b) { sb.Append(b ? "true" : "false"); return; }
            if (value is int || value is long || value is double || value is float || value is decimal || value is short)
            {
                sb.Append(Convert.ToString(value, CultureInfo.InvariantCulture));
                return;
            }
            if (value is System.Collections.IDictionary rawDict && !(value is string))
            {
                var entries = new List<KeyValuePair<string, object?>>();
                foreach (System.Collections.DictionaryEntry entry in rawDict)
                {
                    entries.Add(new KeyValuePair<string, object?>(Convert.ToString(entry.Key, CultureInfo.InvariantCulture) ?? "", entry.Value));
                }
                if (entries.Count == 0) { sb.Append("{}"); return; }
                sb.Append("{\n");
                for (int i = 0; i < entries.Count; i++)
                {
                    sb.Append(padIn);
                    sb.Append(Serializer.Serialize(entries[i].Key));
                    sb.Append(": ");
                    Write(sb, entries[i].Value, indent + 2);
                    if (i < entries.Count - 1) sb.Append(',');
                    sb.Append('\n');
                }
                sb.Append(pad);
                sb.Append('}');
                return;
            }
            if (value is System.Collections.IEnumerable list && !(value is string))
            {
                var items = new List<object?>();
                foreach (object? item in list) items.Add(item);
                if (items.Count == 0) { sb.Append("[]"); return; }
                sb.Append("[\n");
                for (int i = 0; i < items.Count; i++)
                {
                    sb.Append(padIn);
                    Write(sb, items[i], indent + 2);
                    if (i < items.Count - 1) sb.Append(',');
                    sb.Append('\n');
                }
                sb.Append(pad);
                sb.Append(']');
                return;
            }
            sb.Append(Serializer.Serialize(value));
        }
    }
}
