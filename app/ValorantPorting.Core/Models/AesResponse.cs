using System.Collections.Generic;
using Newtonsoft.Json;

namespace ValorantPorting.Core.Models;

/// <summary>Keys saved in the settings file, in the FModel format; any of them can be missing.</summary>
public class AesResponse
{
    [JsonProperty("version")] public string? Version;

    [JsonProperty("mainKey")] public string? MainKey;

    [JsonProperty("dynamicKeys")] public List<DynamicKey>? DynamicKeys;
}

public class DynamicKey
{
    [JsonProperty("name")] public string? Name;

    [JsonProperty("key")] public string? Key;

    [JsonProperty("guid")] public string? GUID;
}
