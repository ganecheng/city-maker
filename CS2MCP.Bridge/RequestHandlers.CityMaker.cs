using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using Unity.Entities;

namespace CS2MCP
{
    /// <summary>
    /// Dev/automation endpoints for the city-maker build controller (the same
    /// controller the in-game CM panel triggers): status / start / stop.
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

        internal bool TryResolveBuildingPrefab(string prefabName, out Entity prefabEntity, out Game.Prefabs.PrefabBase prefab)
        {
            prefabEntity = Entity.Null;
            prefab = null;
            if (string.IsNullOrEmpty(prefabName))
            {
                return false;
            }
            return TryFindPrefabByName(BuildingPrefabQuery, prefabName, out prefabEntity, out prefab);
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

        private BridgeResponse StartCityMakerServices(BridgeRequest request)
        {
            CityMakerBuildSystem builder = World.GetOrCreateSystemManaged<CityMakerBuildSystem>();
            string query = CityMakerPlanQuery(request);
            bool ok = builder.StartServices(query, out string error);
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

        private BridgeResponse ClearCityMakerLedgerDirty()
        {
            CityMakerBuildSystem builder = World.GetOrCreateSystemManaged<CityMakerBuildSystem>();
            bool ok = builder.ClearLedgerDirtyFlag(out string error);
            return BridgeResponse.Json(new
            {
                ok,
                error,
                status = JObject.Parse(builder.StatusJson()),
            }, ok ? 200 : 409);
        }

    }
}
