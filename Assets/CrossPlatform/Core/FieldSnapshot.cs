using System;
using System.Globalization;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Maimai.CrossPlatform.Core
{
    // Game records have private instance fields and fixed arrays. Persist their declared shape,
    // independent of property getters, native struct layout or runtime type names from disk.
    internal static class FieldSnapshot
    {
        private const string Format = "maimai.backup.v1";
        private const BindingFlags Fields = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;

        public static byte[] Capture(object record)
        {
            var snapshot = new JObject { ["format"] = Format, ["type"] = record.GetType().FullName, ["fields"] = Pack(record) };
            return Encoding.UTF8.GetBytes(snapshot.ToString(Formatting.None));
        }

        public static void Restore(object target, byte[] data)
        {
            var snapshot = JObject.Parse(Encoding.UTF8.GetString(data));
            Type type = target.GetType();
            if ((string)snapshot["format"] != Format || (string)snapshot["type"] != type.FullName)
                throw new InvalidDataException("Record schema mismatch.");
            // Validate the complete snapshot before changing the game-owned instance.
            var writes = new List<Action>();
            Unpack(type, snapshot["fields"], target, writes);
            foreach (var write in writes) write();
        }

        private static JToken Pack(object value)
        {
            if (value == null) return JValue.CreateNull();
            if (value is TimeSpan span) return new JValue(span.Ticks);
            if (value is DateTime date) return new JValue(date.ToBinary());
            Type type = value.GetType();
            if (type.IsEnum) return new JValue(Convert.ToInt64(value, CultureInfo.InvariantCulture));
            if (type.IsPrimitive || value is string || value is decimal) return new JValue(value);
            if (value is Array array)
            {
                var items = new JArray();
                foreach (object item in array) items.Add(Pack(item));
                return items;
            }
            var fields = new JObject();
            foreach (var field in type.GetFields(Fields)) fields.Add(field.Name, Pack(field.GetValue(value)));
            return fields;
        }

        private static object Unpack(Type type, JToken token, object template, List<Action> writes)
        {
            if (token == null) throw new InvalidDataException("Missing record field.");
            if (token.Type == JTokenType.Null && template == null && !type.IsValueType) return null;
            if (type == typeof(TimeSpan)) return TimeSpan.FromTicks((long)token);
            if (type == typeof(DateTime)) return DateTime.FromBinary((long)token);
            if (type.IsEnum) return Enum.ToObject(type, (long)token);
            if (type.IsPrimitive || type == typeof(string) || type == typeof(decimal)) return token.ToObject(type);
            if (type.IsArray)
            {
                if (!(token is JArray items) || (template is Array existing && existing.Length != items.Count))
                    throw new InvalidDataException("Record array length mismatch.");
                var element = type.GetElementType();
                var array = template as Array ?? Array.CreateInstance(element, items.Count);
                for (int i = 0; i < items.Count; i++)
                {
                    int index = i;
                    object value = Unpack(element, items[i], array.GetValue(i), writes);
                    writes.Add(() => array.SetValue(value, index));
                }
                return array;
            }
            if (!(token is JObject fields)) throw new InvalidDataException("Expected record fields.");
            var result = template ?? Activator.CreateInstance(type, true);
            foreach (var field in type.GetFields(Fields))
            {
                object value = Unpack(field.FieldType, fields[field.Name], field.GetValue(result), writes);
                writes.Add(() => field.SetValue(result, value));
            }
            return result;
        }
    }
}
