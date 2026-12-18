namespace ValorantPorting.Services;

// Weighted milestones. A stage starts only when the preceding work has returned.
public enum StartupStage
{
    Installation = 0,
    Engine = 6,
    GameVersion = 10,
    LiveVersion = 12,
    DownloadMappings = 15,
    Mappings = 18,
    Compression = 24,
    Archives = 30,
    Keys = 46,
    VirtualPaths = 62,
    Registry = 70,
    Cache = 81,
    Agents = 86,
    Ready = 100
}
