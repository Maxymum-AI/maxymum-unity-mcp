// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using Newtonsoft.Json;
using Newtonsoft.Json.Converters;
using Newtonsoft.Json.Linq;
using Newtonsoft.Json.Serialization;
using Unity.Scripting.LifecycleManagement;

namespace Maxymum.Mcp.Core.Serialization
{
    // Built once and never changed, so there is nothing for automatic statics cleanup to reset.
    [NoAutoStaticsCleanup]
    internal static partial class McpJsonSerializer
    {
        private static readonly JsonSerializerSettings s_settings;
        private static readonly JsonSerializer s_serializer;

        static McpJsonSerializer()
        {
            s_settings = new JsonSerializerSettings
            {
                ContractResolver = new CamelCasePropertyNamesContractResolver(),
                // MCP omits optional fields instead of sending null.
                NullValueHandling = NullValueHandling.Ignore,
                Formatting = Formatting.None,
                // Enums go out as names, matching the schema.
                Converters = { new StringEnumConverter() },
            };
            s_serializer = JsonSerializer.Create(s_settings);
        }

        public static JsonSerializer Serializer => s_serializer;

        public static string Serialize(object value)
        {
            return JsonConvert.SerializeObject(value, s_settings);
        }

        public static JObject SerializeToJObject(object value)
        {
            return JObject.FromObject(value, s_serializer);
        }

        public static object DeserializeFromJToken(JToken token, System.Type type)
        {
            return token.ToObject(type, s_serializer);
        }
    }
}
