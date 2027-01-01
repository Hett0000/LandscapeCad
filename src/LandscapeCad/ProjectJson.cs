#if NETCOREAPP
using System;
using System.Text.Json;
#else
using System.Web.Script.Serialization;
#endif

namespace CadPlugins.LandscapeCad
{
    // Compatibility boundary for DWG records, settings, project files and print worker requests.
    internal sealed class ProjectJson
    {
#if NETCOREAPP
        private static readonly JsonSerializerOptions Options=new JsonSerializerOptions {
            IncludeFields=true,PropertyNameCaseInsensitive=true,MaxDepth=100,
            Encoder=System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };
        private readonly int limit;
        internal ProjectJson(bool large=false) { limit=large?32000000:2097152; }
        private string Check(string text)
        {
            if(text.Length>limit) throw new InvalidOperationException("项目数据超过长度限制。");
            return text;
        }
        internal string Serialize(object value) => Check(JsonSerializer.Serialize(value,Options));
        internal T Deserialize<T>(string text) => JsonSerializer.Deserialize<T>(Check(text),Options);
#else
        private readonly JavaScriptSerializer serializer=new JavaScriptSerializer();
        internal ProjectJson(bool large=false)
        {
            if(large) serializer.MaxJsonLength=32000000;
        }
        internal string Serialize(object value) => serializer.Serialize(value);
        internal T Deserialize<T>(string text) => serializer.Deserialize<T>(text);
#endif
    }
}
