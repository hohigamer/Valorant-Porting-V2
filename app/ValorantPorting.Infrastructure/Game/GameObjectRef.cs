using System;
using CUE4Parse.UE4.Assets.Exports;

namespace ValorantPorting.Infrastructure.Game;

/// <summary>
/// A game object that is reloaded from its path once the garbage collector has released it.
/// A loaded object keeps its whole package alive, raw bytes and imported packages included, so
/// thousands of cards holding their objects directly cost gigabytes for the whole session.
/// </summary>
public sealed class GameObjectRef<T> where T : UObject
{
    private readonly WeakReference<T> _weak;
    // Objects built in memory have no package to reload them from: those stay referenced.
    private readonly T? _pinned;
    private readonly GameSession? _game;

    public GameObjectRef(T value, GameSession? game)
    {
        _game = game;
        Path = value.Owner == null ? string.Empty : value.GetPathName();
        _weak = new WeakReference<T>(value);
        if (Path.Length == 0) _pinned = value;
    }

    public string Path { get; }

    public T Value
    {
        get
        {
            if (_pinned != null) return _pinned;
            if (_weak.TryGetTarget(out var value)) return value;
            value = _game!.Provider.LoadPackageObject<T>(Path);
            _weak.SetTarget(value);
            return value;
        }
    }

    public static GameObjectRef<T>? From(T? value, GameSession? game) => value == null ? null : new GameObjectRef<T>(value, game);
}
