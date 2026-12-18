using System;
using System.IO;
using System.Linq;
using ValorantPorting.AppUtils;
using ValorantPorting.Services.Endpoints.Models;

namespace ValorantPorting.Services;

/// <summary>
///     The main AES key of the game archives. Valorant Porting does not ship it: the user enters it once
///     and it is kept in the settings (AesResponse.MainKey, which FModel-style key files also use).
/// </summary>
public static class GameKey
{
    public static string? Saved => Normalize(AppSettings.Current.AesResponse?.MainKey);

    /// <returns>The key as "0x" + 64 uppercase hex digits, or null if the text is not a 256-bit key.</returns>
    public static string? Normalize(string? text)
    {
        var hex = string.Concat((text ?? string.Empty).Where(c => !char.IsWhiteSpace(c)));
        if (hex.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) hex = hex[2..];
        return hex.Length == 64 && hex.All(Uri.IsHexDigit) ? "0x" + hex.ToUpperInvariant() : null;
    }

    public static void Store(string key)
    {
        AppSettings.Current.AesResponse ??= new AesResponse();
        AppSettings.Current.AesResponse.MainKey = Normalize(key) ?? throw new ArgumentException("Not an AES-256 key", nameof(key));
    }
}

/// <summary>The saved key does not decrypt the installed game archives.</summary>
public sealed class GameKeyException(string message) : Exception(message);
