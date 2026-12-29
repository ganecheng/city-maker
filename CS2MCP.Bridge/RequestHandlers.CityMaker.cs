using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using Unity.Entities;

namespace CS2MCP
{
    /// <summary>
    /// Dev/automation endpoints for the CityMaker build controller (the same
    /// controller the in-game CM panel triggers): status / start / stop / regenerate.
    /// </summary>
    public sealed partial class RequestHandlers
    {
        internal bool TryResolveNetPrefab(string prefabName, out Entity prefabEntity)
        {
            prefabEntity = Entity.Null;
            if (string.IsNullOrEmpty(prefabName))
            {
                return false;
            }
            return TryFindPrefabByName(NetPrefabQuery, prefabName, out prefabEntity, out _);
        }

        private static string CityMakerPlanQuery(BridgeRequest request)
        {
            var parts = new List<string>();
            foreach (KeyValuePair<string, string> pair in request.Query)
            {
                if (pair.Key == "_" || pair.Key == "query")
                {
                    continue;
                }
                parts.Add(Uri.EscapeDataString(pair.Key) + "=" + Uri.EscapeDataString(pair.Value ?? ""));
            }
            return string.Join("&", parts);
        }

        private BridgeResponse GetCityMakerStatus()
        {
            CityMakerBuildSystem builder = World.GetOrCreateSystemManaged<CityMakerBuildSystem>();
            return BridgeResponse.Json(JObject.Parse(builder.StatusJson()));
        }

        private BridgeResponse StartCityMakerBuild(BridgeRequest request)
        {
            CityMakerBuildSystem builder = World.GetOrCreateSystemManaged<CityMakerBuildSystem>();
            string query = request.Query.TryGetValue("query", out string raw) && !string.IsNullOrEmpty(raw)
                ? raw
                : CityMakerPlanQuery(request);
            bool ok = builder.Start(query, out string error);
            return BridgeResponse.Json(new
            {
                ok,
                error,
                status = JObject.Parse(builder.StatusJson()),
            }, ok ? 200 : 409);
        }

        private BridgeResponse StopCityMakerBuild()
        {
            CityMakerBuildSystem builder = World.GetOrCreateSystemManaged<CityMakerBuildSystem>();
            bool ok = builder.Stop(out string error);
            return BridgeResponse.Json(new
            {
                ok,
                error,
                status = JObject.Parse(builder.StatusJson()),
            }, ok ? 200 : 409);
        }

        private BridgeResponse RegenerateCityMakerBuild(BridgeRequest request)
        {
            CityMakerBuildSystem builder = World.GetOrCreateSystemManaged<CityMakerBuildSystem>();
            string query = request.Query.TryGetValue("query", out string raw) && !string.IsNullOrEmpty(raw)
                ? raw
                : CityMakerPlanQuery(request);
            bool ok = builder.Regenerate(query, out string error);
            return BridgeResponse.Json(new
            {
                ok,
                error,
                status = JObject.Parse(builder.StatusJson()),
            }, ok ? 200 : 409);
        }
    }
}
