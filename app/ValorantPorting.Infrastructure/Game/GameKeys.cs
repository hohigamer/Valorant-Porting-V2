using System;
using System.Collections.Generic;

namespace ValorantPorting.Infrastructure.Game;

/// <summary>
///     The AES keys that open the game archives: the main key saved in Settings, the one built into the app, and the
///     dynamic keys of the other archives. Never log them.
/// </summary>
public sealed record GameKeys(string? Override, string? Bundled, IReadOnlyList<DynamicKey>? DynamicKeys)
{
    /// <summary>The key used to open the game: the saved override, otherwise the built-in key.</summary>
    public string? Effective => Override ?? Bundled;
}

/// <summary>The key does not decrypt the installed game archives.</summary>
public sealed class GameKeyException(string message) : Exception(message);

/// <summary>The game source chosen in Settings cannot be used; the message says what to change there.</summary>
public sealed class GameSourceException(string message, Exception? inner = null) : Exception(message, inner);
