using System;
using Newtonsoft.Json.Linq;

namespace CS2MCP
{
    /// <summary>
    /// Private-railway ghost preview endpoints. The MCP server sends a
    /// proposal's geometry (buildGhostPayload in private-railway.ts) as a
    /// JSON body; PrivateRailwayGhostPreviewSystem draws it as a per-frame
    /// overlay. Nothing here builds anything or touches the save.
    /// </summary>
    public sealed partial class RequestHandlers
    {
        private BridgeResponse ShowPrivateRailwayGhost(BridgeRequest request)
        {
            if (!TryGetCity(out _, out BridgeResponse error))
            {
                return error;
            }
            if (string.IsNullOrWhiteSpace(request.Body))
            {
                return BridgeResponse.Error(400,
                    "POST a ghost payload JSON body (see cs2_private_railway_ghost_show)");
            }

            JObject root;
            try
            {
                root = JObject.Parse(request.Body);
            }
            catch (Exception e)
            {
                return BridgeResponse.Error(400, "ghost payload is not valid JSON: " + e.Message);
            }

            if (!TryParseGhostPayload(root, out GhostPreviewData data, out string parseError))
            {
                return BridgeResponse.Error(400, parseError);
            }

            PrivateRailwayGhostPreviewSystem ghost =
                World.GetOrCreateSystemManaged<PrivateRailwayGhostPreviewSystem>();
            ghost.Show(data);
            return BridgeResponse.Json(new
            {
                showing = true,
                proposalId = data.ProposalId,
                version = data.Version,
                segments = data.Segments.Count,
                stations = data.Stations.Count,
                buildings = data.Buildings.Count,
                note = "overlay ghost only; nothing built, nothing saved",
            });
        }

        private BridgeResponse ClearPrivateRailwayGhost(BridgeRequest request)
        {
            PrivateRailwayGhostPreviewSystem ghost =
                World.GetOrCreateSystemManaged<PrivateRailwayGhostPreviewSystem>();
            bool wasShowing = ghost.Clear();
            return BridgeResponse.Json(new { showing = false, wasShowing });
        }

        private static bool TryParseGhostPayload(
            JObject root, out GhostPreviewData data, out string error)
        {
            data = new GhostPreviewData
            {
                ProposalId = (string)root["proposalId"],
                Version = (int?)root["version"] ?? 1,
                CompanyName = (string)root["companyName"],
            };
            error = null;
            if (string.IsNullOrEmpty(data.ProposalId))
            {
                error = "ghost payload: proposalId is required";
                return false;
            }
            if (!TryReadVec2(root["anchor"], out data.AnchorX, out data.AnchorZ))
            {
                error = "ghost payload: anchor must have finite x/z";
                return false;
            }

            JArray segments = root["segments"] as JArray;
            if (segments == null || segments.Count == 0 || segments.Count > 200)
            {
                error = "ghost payload: segments must be an array of 1..200 items";
                return false;
            }
            foreach (JToken token in segments)
            {
                if (!TryReadVec2(token["from"], out float fromX, out float fromZ)
                    || !TryReadVec2(token["to"], out float toX, out float toZ)
                    || !TryParseStructure((string)token["structure"], out StructureType structure))
                {
                    error = "ghost payload: each segment needs finite from/to and a known structure " +
                            "(surface|elevated|tunnel|bridge|level-crossing)";
                    return false;
                }
                data.Segments.Add(new GhostSegment
                {
                    FromX = fromX,
                    FromZ = fromZ,
                    ToX = toX,
                    ToZ = toZ,
                    Structure = structure,
                });
            }

            JArray stations = root["stations"] as JArray;
            if (stations == null || stations.Count == 0 || stations.Count > 64)
            {
                error = "ghost payload: stations must be an array of 1..64 items";
                return false;
            }
            foreach (JToken token in stations)
            {
                if (!TryReadVec2(token["position"], out float x, out float z))
                {
                    error = "ghost payload: each station needs a finite position";
                    return false;
                }
                data.Stations.Add(new GhostStation
                {
                    Name = (string)token["name"],
                    X = x,
                    Z = z,
                    Entrances = Math.Max(1, (int?)token["entrances"] ?? 1),
                });
            }

            JToken depot = root["depot"];
            if (depot == null
                || !TryReadVec2(depot["position"], out data.DepotX, out data.DepotZ)
                || !(((float?)depot["areaSquareMeters"]) > 0f))
            {
                error = "ghost payload: depot needs a finite position and positive areaSquareMeters";
                return false;
            }
            data.DepotAreaSquareMeters = (float)depot["areaSquareMeters"];
            data.DepotNoiseMitigation = (bool?)depot["noiseMitigation"] ?? false;

            JArray buildings = root["buildings"] as JArray;
            if (buildings != null)
            {
                if (buildings.Count > 256)
                {
                    error = "ghost payload: buildings must have at most 256 items";
                    return false;
                }
                foreach (JToken token in buildings)
                {
                    if (!TryReadVec2(token["position"], out float x, out float z)
                        || !(((float?)token["footprintSquareMeters"]) > 0f))
                    {
                        error = "ghost payload: each building needs a finite position and " +
                                "positive footprintSquareMeters";
                        return false;
                    }
                    data.Buildings.Add(new GhostBuilding
                    {
                        Kind = (string)token["kind"],
                        X = x,
                        Z = z,
                        Floors = Math.Max(1, (int?)token["floors"] ?? 1),
                        FootprintSquareMeters = (float)token["footprintSquareMeters"],
                    });
                }
            }
            return true;
        }

        private static bool TryReadVec2(JToken token, out float x, out float z)
        {
            x = 0f;
            z = 0f;
            if (token == null)
            {
                return false;
            }
            float? rawX = (float?)token["x"];
            float? rawZ = (float?)token["z"];
            if (!rawX.HasValue || !rawZ.HasValue
                || float.IsNaN(rawX.Value) || float.IsInfinity(rawX.Value)
                || float.IsNaN(rawZ.Value) || float.IsInfinity(rawZ.Value))
            {
                return false;
            }
            x = rawX.Value;
            z = rawZ.Value;
            return true;
        }

        private static bool TryParseStructure(string raw, out StructureType structure)
        {
            switch (raw)
            {
                case "surface":
                    structure = StructureType.Surface;
                    return true;
                case "elevated":
                    structure = StructureType.Elevated;
                    return true;
                case "tunnel":
                    structure = StructureType.Tunnel;
                    return true;
                case "bridge":
                    structure = StructureType.Bridge;
                    return true;
                case "level-crossing":
                    structure = StructureType.LevelCrossing;
                    return true;
                default:
                    structure = StructureType.Surface;
                    return false;
            }
        }
    }
}
