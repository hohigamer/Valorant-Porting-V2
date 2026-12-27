using System;
using CUE4Parse.FileProvider;

namespace ValorantPorting.Core.Contracts;

/// <summary>The mounted game files an export reads, and the version they belong to.</summary>
public interface IGameFiles
{
    AbstractFileProvider Provider { get; }

    /// <summary>Identifies the mounted archives; files exported for another value belong to another patch.</summary>
    string? ArchiveFingerprint { get; }

    DateTime? LatestArchiveWriteTimeUtc { get; }
}
