using System;
using System.IO;
using System.Linq;
using ValorantPorting.AppUtils;
using ValorantPorting.Services.Endpoints.Models;

namespace ValorantPorting.Services;

/// <summary>
///     The main AES key of the game archives. Release builds compile it in (see docs/developer/building.md),
///     so users never have to enter it. A key saved in the settings (AesResponse.MainKey, which FModel-style
///     key files also use) overrides it, for when a game update changes the key. Never log either value.
/// </summary>
public static class GameKey
{
#if VP_BUNDLED_GAME_KEY
    public static string? Bundled { get; } = "0x" + Convert.ToHexString(BundledGameKey.Bytes);
#else
    public static string? Bundled => null;
#endif

    public static bool IsBundled => Bundled is not null;

    /// <summary>The key saved in the settings, if any.</summary>
    public static string? Override => Normalize(AppSettings.Current.AesResponse?.MainKey);

    /// <summary>The key used to open the game: the saved override, otherwise the built-in key.</summary>
    public static string? Effective => Override ?? Bundled;

    /// <returns>The key as "0x" + 64 uppercase hex digits, or null if the text is not a 256-bit key.</returns>
    public static string? Normalize(string? text)
    {
        var hex = string.Concat((text ?? string.Empty).Where(c => !char.IsWhiteSpace(c)));
        if (hex.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) hex = hex[2..];
        return hex.Length == 64 && hex.All(Uri.IsHexDigit) ? "0x" + hex.ToUpperInvariant() : null;
    }

    /// <summary>A valid key, or an empty one when the build has a built-in key to fall back to.</summary>
    public static bool IsAcceptable(string? text) => Normalize(text) is not null || (IsBundled && string.IsNullOrWhiteSpace(text));

    /// <summary>Saves the key as the override; an empty text clears it when a built-in key exists.</summary>
    public static void Store(string? key)
    {
        AppSettings.Current.AesResponse ??= new AesResponse();
        if (IsBundled && string.IsNullOrWhiteSpace(key))
        {
            AppSettings.Current.AesResponse.MainKey = null!;
            return;
        }
        AppSettings.Current.AesResponse.MainKey = Normalize(key) ?? throw new ArgumentException("Not an AES-256 key", nameof(key));
    }
}

/// <summary>The key does not decrypt the installed game archives.</summary>
public sealed class GameKeyException(string message) : Exception(message);

/// <summary>The game source chosen in Settings cannot be used; the message says what to change there.</summary>
public sealed class GameSourceException(string message, Exception? inner = null) : Exception(message, inner);
