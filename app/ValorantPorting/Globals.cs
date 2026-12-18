global using static ValorantPorting.Services.ApplicationService;
global using Serilog;
using System.Reflection;
using CUE4Parse.UE4.Objects.Core.Misc;

namespace ValorantPorting;

public static class Globals
{
    public const string GITHUB_URL = "https://github.com/hohigamer/Valorant-Porting-V2";

    public const int BLENDER_PORT = 24283;
    public const int BUFFER_SIZE = 4096;

    public const string UDPClient_Ping = "Ping";

    public const string WHITE = "#e1e9f2";
    public const string BLUE = "#4b8ad1";
    public const string RED = "#d14b68";
    public const string YELLOW = "#d1c84b";
    public static readonly string APP_VERSION = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3);

    public static readonly FGuid ZERO_GUID = new();
}
