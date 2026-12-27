namespace ValorantPorting.Core.Models;

// Weighted milestones. A stage starts only when the preceding work has returned. Mounting the game
// takes a few seconds; most of the startup time is the preload that follows it.
public enum StartupStage
{
    Installation = 0,
    Engine = 2,
    GameVersion = 4,
    LiveVersion = 5,
    DownloadMappings = 6,
    Mappings = 8,
    Compression = 10,
    Archives = 12,
    Keys = 18,
    VirtualPaths = 24,
    Registry = 28,
    Cache = 32,
    Agents = 34,
    Collection = 42,
    Props = 66,
    Animations = 78,
    Thumbnails = 90,
    Ready = 100
}

/// <summary>A stage and how much of it is done, so long stages still move the bar.</summary>
public readonly record struct StartupProgress(StartupStage Stage, double Fraction = 0)
{
    public static implicit operator StartupProgress(StartupStage stage) => new(stage);

    public int Percent
    {
        get
        {
            var start = (int)Stage;
            var next = (int)StartupStage.Ready;
            foreach (var value in System.Enum.GetValues<StartupStage>())
                if ((int)value > start && (int)value < next) next = (int)value;
            return start + (int)((next - start) * System.Math.Clamp(Fraction, 0, 1));
        }
    }
}
