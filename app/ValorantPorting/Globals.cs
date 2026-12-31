global using Serilog;
global using ValorantPorting.Core.Diagnostics;
global using ValorantPorting.Core.Export;
global using ValorantPorting.Core.Export.Blender;
global using ValorantPorting.Core.Localization;
global using ValorantPorting.Core.Models;
global using ValorantPorting.Infrastructure;
global using ValorantPorting.Infrastructure.Blender;
global using ValorantPorting.Infrastructure.Caching;
global using ValorantPorting.Infrastructure.Catalogs;
global using ValorantPorting.Infrastructure.Game;
global using ValorantPorting.Infrastructure.Settings;
global using ValorantPorting.Infrastructure.Streaming;
global using ValorantPorting.Infrastructure.Updates;
using System.Reflection;

namespace ValorantPorting;

public static class Globals
{
    public const string GITHUB_URL = "https://github.com/hohigamer/Valorant-Porting-V2";

    public const string WHITE = "#e1e9f2";
    public const string BLUE = "#4b8ad1";
    public const string RED = "#d14b68";
    public const string YELLOW = "#d1c84b";
    public static readonly string APP_VERSION = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "0.0.0";
}
