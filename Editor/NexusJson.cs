// Reads JSON and keeps every text as it was sent; JObject.Parse turns a text that looks like a date into a date.
using System.IO;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace UnityMCP.Editor
{
    internal static class NexusJson
    {
        /// <summary>Works like <c>JObject.Parse</c>, with the same errors, but never makes a date out of a text.</summary>
        internal static JObject Parse(string json)
        {
            using (var reader = new JsonTextReader(new StringReader(json)) { DateParseHandling = DateParseHandling.None })
            {
                JObject result = JObject.Load(reader);
                while (reader.Read()) { } // Text after the object is an error, as in JObject.Parse.
                return result;
            }
        }
    }
}
