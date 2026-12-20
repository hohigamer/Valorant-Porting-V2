using System;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace ValorantPorting.Services.Streaming;

/// <summary>The live VALORANT release for Windows, as the Riot Client sees it.</summary>
public sealed record RiotRelease(ulong ManifestId, Uri ManifestUrl, Uri BundlesUrl)
{
    // Public configuration the Riot Client reads before patching; no account is needed.
    private const string PatchlinesUrl =
        "https://clientconfig.rpg.riotgames.com/api/v1/config/public?namespace=keystone.products.valorant.patchlines";
    private const string LivePatchline = "keystone.products.valorant.patchlines.live";

    public static async Task<RiotRelease> GetLiveAsync(HttpClient http, CancellationToken cancellationToken = default)
    {
        var config = JObject.Parse(await http.GetStringAsync(PatchlinesUrl, cancellationToken).ConfigureAwait(false));
        // Every region of the live patchline points to the same release; take the first usable one.
        if (config[LivePatchline]?["platforms"]?["win"]?["configurations"] is JArray configurations)
            foreach (var configuration in configurations)
                if (TryCreate(configuration["patch_url"], out var manifestUrl)
                    && TryCreate(configuration["bundles_url"], out var bundlesUrl)
                    && ulong.TryParse(Path.GetFileNameWithoutExtension(manifestUrl.AbsolutePath), NumberStyles.HexNumber,
                        CultureInfo.InvariantCulture, out var id))
                    return new RiotRelease(id, manifestUrl, bundlesUrl);

        throw new InvalidDataException("Riot does not currently publish a VALORANT release for Windows.");
    }

    public Uri BundleUrl(ulong bundleId) => new($"{BundlesUrl.AbsoluteUri.TrimEnd('/')}/{bundleId:X16}.bundle");

    // Only Riot's own CDN is trusted: the data it returns ends up parsed by the app.
    private static bool TryCreate(JToken? value, out Uri uri) =>
        Uri.TryCreate(value?.ToString(), UriKind.Absolute, out uri!) && uri.Scheme == Uri.UriSchemeHttps
        && uri.Host.EndsWith(".riotcdn.net", StringComparison.OrdinalIgnoreCase);
}
