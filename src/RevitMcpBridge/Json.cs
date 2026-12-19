// JSON in and out as plain Dictionary<string,object> / List<object> / string / long / double / bool,
// so the rest of the bridge is the same on every Revit generation.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
#if NET48
using System.Web.Script.Serialization;
#else
using System.Text.Json;
#endif

namespace RevitMcpBridge
{
    public static class Json
    {
#if NET48
        static JavaScriptSerializer New() { return new JavaScriptSerializer { MaxJsonLength = int.MaxValue, RecursionLimit = 64 }; }
        public static Dictionary<string, object> Parse(string s) { return (Dictionary<string, object>)Norm(New().DeserializeObject(s)); }
        public static string Write(object o) { return New().Serialize(o); }
        static object Norm(object o)
        {
            if (o is Dictionary<string, object> d) return d.ToDictionary(p => p.Key, p => Norm(p.Value));
            if (o is string) return o;
            if (o is IEnumerable e) return e.Cast<object>().Select(Norm).ToList();
            if (o is int i) return (long)i;
            if (o is decimal m) return (double)m;
            return o;
        }
#else
        public static Dictionary<string, object> Parse(string s)
        {
            using (var jd = JsonDocument.Parse(s)) return (Dictionary<string, object>)Conv(jd.RootElement);
        }
        public static string Write(object o) { return JsonSerializer.Serialize(o); }
        static object Conv(JsonElement e)
        {
            switch (e.ValueKind)
            {
                case JsonValueKind.String: return e.GetString();
                case JsonValueKind.Number: return e.TryGetInt64(out var l) ? (object)l : e.GetDouble();
                case JsonValueKind.True: return true;
                case JsonValueKind.False: return false;
                case JsonValueKind.Array: return e.EnumerateArray().Select(Conv).ToList();
                case JsonValueKind.Object: return e.EnumerateObject().ToDictionary(p => p.Name, p => Conv(p.Value));
                default: return null;
            }
        }
#endif
    }
}
