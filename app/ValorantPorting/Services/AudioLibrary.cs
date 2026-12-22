using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using CUE4Parse.FileProvider.Objects;
using CUE4Parse.UE4.Assets.Exports.Wwise;
using ValorantPorting.AppUtils;
using ValorantPorting.Services.Streaming;
using ValorantPorting.ViewModels;
using ValorantPorting.Views.Controls;

namespace ValorantPorting.Services;

/// <summary>One sound of an event: a Wwise media file and the name of the recording it was made from.</summary>
public record AudioSound(string Name, string MediaPath, string Language, uint MediaId)
{
    public GameFile? File(CUE4ParseViewModel game) =>
        game.Provider.Files.TryGetValue(AudioEntry.Root + MediaPath, out var file) ? file : null;
}

/// <summary>A playable Wwise event of the game. <see cref="Group"/> holds the agent, map, skin line
/// or banner code; names are applied on read.</summary>
public record AudioEntry(string Path, string Name, string Event, string Group, int Category, float Duration, int Sounds)
{
    public const string Root = "ShooterGame/Content/WwiseAudio/";
    public const int CategoryCount = 10;
    public static string Label(int category) => LocalizationManager.Get("AudioCat" + category);

    [System.Text.Json.Serialization.JsonIgnore]
    public string CategoryLabel => Label(Category);
    [System.Text.Json.Serialization.JsonIgnore]
    public string Details => Duration > 0
        ? $"{Group}  ·  {CategoryLabel}  ·  {AudioLibrary.Time(Duration)}"
        : $"{Group}  ·  {CategoryLabel}";

    /// <summary>Sounds of this event in one language: the game language when its voices are
    /// installed, otherwise English, otherwise any installed language.</summary>
    public AudioSound[] Load(CUE4ParseViewModel game)
    {
        var audio = game.Provider.LoadPackage(Path).GetExports().OfType<UAkAudioEvent>().FirstOrDefault();
        if (audio?.EventCookedData is not { } cooked) return Array.Empty<AudioSound>();
        var languages = cooked.EventLanguageMap
            .Where(pair => pair.Value.HasValue)
            .Select(pair => (Language: pair.Key.LanguageName.Text, Sounds: AudioLibrary.Media(pair.Value!.Value)
                .Where(media => game.Provider.Files.ContainsKey(Root + media.MediaPathName.Text)).ToArray()))
            .Where(language => language.Sounds.Length > 0).ToList();
        if (languages.Count == 0) return Array.Empty<AudioSound>();
        var preferred = StreamedGame.LocaleOf(AppSettings.Current.Language).Replace('_', '-');
        var chosen = languages.FirstOrDefault(l => l.Language.Equals(preferred, StringComparison.OrdinalIgnoreCase));
        if (chosen.Sounds == null) chosen = languages.FirstOrDefault(l => l.Language.Equals("en-US", StringComparison.OrdinalIgnoreCase));
        if (chosen.Sounds == null) chosen = languages[0];
        return chosen.Sounds.Select(media => new AudioSound(AudioLibrary.SoundName(media), media.MediaPathName.Text,
            chosen.Language.Equals("SFX", StringComparison.OrdinalIgnoreCase) ? "" : chosen.Language, media.MediaId)).ToArray();
    }
}

public static class AudioLibrary
{
    private const string IndexFile = "audio-v4.json.gz";
    private const string Events = AudioEntry.Root + "Events/";
    private static readonly object Gate = new();
    private static (CUE4ParseViewModel Game, Task<AudioEntry[]> Task)? _shared;
    // Events that stop, pause or set a state play nothing.
    private static readonly Regex Silent = new(@"^(Stop|Set|Pause|Resume|Mix|Seek|Break|Reset|Mute|Unmute)_", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static string Time(double seconds) => seconds >= 3600
        ? TimeSpan.FromSeconds(seconds).ToString(@"h\:mm\:ss")
        : TimeSpan.FromSeconds(seconds).ToString(@"m\:ss");

    /// <summary>Display names of agents and maps, by the code their sounds are filed under.</summary>
    public static Dictionary<string,string> Names(IEnumerable<AssetSelectorItem> agents)
    {
        var names = AnimationEntry.AgentNames(agents);
        foreach (var (code, map) in PropCatalog.MapNames) names.TryAdd(code, map);
        return names;
    }

    /// <summary>The audio index of this game, built once. The cache stores codes; names are applied on read.</summary>
    public static Task<AudioEntry[]> LoadAsync(CUE4ParseViewModel game, Dictionary<string,string> names, WorkCounter? counter = null)
    {
        lock (Gate)
        {
            Task<AudioEntry[]> raw;
            if (_shared is { } shared && ReferenceEquals(shared.Game, game) && !shared.Task.IsFaulted) raw = shared.Task;
            else
            {
                raw = Task.Run(() =>
                {
                    if (IndexCache.Load<AudioEntry>(IndexFile, game.ArchiveFingerprint) is { } cached)
                    {
                        if (counter != null) { counter.Total = 1; counter.Add(); }
                        return cached;
                    }
                    var entries = Index(game, counter).ToArray();
                    IndexCache.Save(IndexFile, game.ArchiveFingerprint, entries);
                    return entries;
                });
                _shared = (game, raw);
            }
            return raw.ContinueWith(task => task.Result.Select(entry => entry with { Group = GroupName(entry.Group, names) }).ToArray(),
                TaskContinuationOptions.OnlyOnRanToCompletion);
        }
    }

    private static string GroupName(string code, Dictionary<string,string> names) =>
        names.GetValueOrDefault(code) ?? Regex.Replace(code, @"(?<=[a-z0-9])(?=[A-Z])|(?<=[A-Z])(?=[A-Z][a-z])", " ");

    private static IEnumerable<AudioEntry> Index(CUE4ParseViewModel game, WorkCounter? counter)
    {
        var files = game.Provider.Files.Keys.Where(f => f.StartsWith(Events, StringComparison.OrdinalIgnoreCase) &&
            f.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase) && !Silent.IsMatch(System.IO.Path.GetFileName(f)))
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToArray();
        return IndexCache.Ordered(files, file => ReadEvent(game, file), counter);
    }

    private static List<AudioEntry> ReadEvent(CUE4ParseViewModel game, string file)
    {
        var batch = new List<AudioEntry>(1);
        try
        {
            if (!game.Provider.TryLoadPackage(file, out var package)) return batch;
            if (package.GetExports().OfType<UAkAudioEvent>().FirstOrDefault() is not { EventCookedData: { } cooked } audio) return batch;
            // Voice lines list every language; count the sounds of one installed language.
            var sounds = cooked.EventLanguageMap.Values.Where(data => data.HasValue)
                .Select(data => Media(data!.Value).Count(media => game.Provider.Files.ContainsKey(AudioEntry.Root + media.MediaPathName.Text)))
                .DefaultIfEmpty(0).Max();
            if (sounds == 0) return batch;
            var relative = file[Events.Length..];
            var name = System.IO.Path.GetFileNameWithoutExtension(file);
            var (category, group) = Classify(relative);
            batch.Add(new(file[..^".uasset".Length], Label(name, group), name, group, category,
                audio.IsInfinite ? 0 : audio.MaximumDuration, sounds));
        }
        catch (Exception ex) { Log.Debug(ex, "Skipping audio event {Path}", file); }
        return batch;
    }

    internal static IEnumerable<FWwiseMediaCookedData> Media(FWwiseEventCookedData data)
    {
        var seen = new HashSet<uint>();
        var nodes = data.AudioNodes?.Values.Where(node => node != null).SelectMany(node => node!.Media ?? []) ?? [];
        var leaves = data.SwitchContainerLeaves?.SelectMany(leaf => leaf.Media ?? []) ?? [];
        foreach (var media in (data.Media ?? []).Concat(nodes).Concat(leaves))
            if (!media.MediaPathName.IsNone && seen.Add(media.MediaId)) yield return media;
    }

    internal static string SoundName(FWwiseMediaCookedData media)
    {
        var debug = media.DebugName.IsNone ? "" : media.DebugName.Text;
        var name = System.IO.Path.GetFileNameWithoutExtension(debug.Replace('\\', '/'));
        return string.IsNullOrWhiteSpace(name) ? media.MediaId.ToString() : name;
    }

    // Category and group code from the event folder, below WwiseAudio/Events/.
    internal static (int Category, string Group) Classify(string relative)
    {
        var parts = relative.Split('/');
        string Part(int index) => index < parts.Length - 1 ? parts[index] : "";
        var root = Part(0) + "/" + Part(1);
        if (relative.Contains("KillBanner", StringComparison.OrdinalIgnoreCase))
            return (5, Code(parts.FirstOrDefault(p => p.StartsWith("UI_KillBanner_", StringComparison.OrdinalIgnoreCase)) ?? "Music"));
        if (root.Equals("VO/Characters", StringComparison.OrdinalIgnoreCase) || root.Equals("VO/NVC", StringComparison.OrdinalIgnoreCase) ||
            root.Equals("VO/CharacterMastery", StringComparison.OrdinalIgnoreCase))
            return (1, Code(Part(2)));
        if (root.Equals("SFX/Characters", StringComparison.OrdinalIgnoreCase)) return (2, Code(Part(2)));
        if (root.Equals("SFX/Weapons", StringComparison.OrdinalIgnoreCase)) return (4, Code(Part(3).Length > 0 ? Part(3) : Part(2)));
        if (root.Equals("VO/Announcer", StringComparison.OrdinalIgnoreCase) && Part(2).StartsWith("VO_Announcer", StringComparison.OrdinalIgnoreCase))
            return (3, "Announcer");
        if (root.Equals("SFX/Modes", StringComparison.OrdinalIgnoreCase) || root.Equals("VO/Announcer", StringComparison.OrdinalIgnoreCase) ||
            root.Equals("VO/NPE", StringComparison.OrdinalIgnoreCase))
            return (3, Code(Part(2).Length > 0 ? Part(2) : Part(1)));
        if (root.Equals("VO/GunSkinVO", StringComparison.OrdinalIgnoreCase)) return (4, Code(Part(2)));
        if (Part(0).Equals("Music", StringComparison.OrdinalIgnoreCase)) return (7, Code(Part(1)));
        if (root.Equals("SFX/Maps", StringComparison.OrdinalIgnoreCase) || root.Equals("VO/MapsVO", StringComparison.OrdinalIgnoreCase))
            return (6, Code(Part(2)));
        if (root.Equals("SFX/UI", StringComparison.OrdinalIgnoreCase) || root.Equals("SFX/CharacterSelect", StringComparison.OrdinalIgnoreCase))
            return (8, Code(Part(2).Length > 0 ? Part(2) : Part(1)));
        return (9, Code(Part(1).Length > 0 ? Part(1) : Part(0)));
    }

    // The same agent or skin line is filed under several spellings.
    private static readonly Dictionary<string, string> Aliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Kiljoy"] = "Killjoy", ["Stealthboi"] = "Stealth", ["CyberP"] = "Cyberpunk", ["CyberK"] = "CyberKnight",
        ["SoulS"] = "SoulStealer", ["MageP"] = "Magepunk", ["HypeB"] = "HypeBeast", ["Sov"] = "Sovereign", ["Obliv"] = "Oblivion",
        ["OutofGame"] = "OutOfGame", ["DthMtch"] = "Deathmatch", ["HURM"] = "TeamDeathmatch", ["NPE"] = "Tutorial"
    };

    private static string Code(string folder)
    {
        var code = Regex.Replace(folder, @"^(?:Events?_(?:(?:Char|Map|Guns|Melee|UI|Music)_)?|UI_KillBanner_|Music_|GunSkin_(?:Female|Male)_)", "", RegexOptions.IgnoreCase);
        code = Regex.Replace(code, @"_(?:RE|VO|SFX|NVC|Finisher|Events|Announcer|CharacterSelect)$|Mastery_VO$|_VO$", "", RegexOptions.IgnoreCase);
        code = code.Trim('_');
        if (Aliases.TryGetValue(code, out var alias)) code = alias;
        return code.Replace('_', ' ') is { Length: > 0 } clean ? clean : folder;
    }

    private static string Label(string name, string group)
    {
        var clean = Regex.Replace(name, @"^Play_", "", RegexOptions.IgnoreCase);
        clean = Regex.Replace(clean, @"^(?:(?:VO|Wp|UI|Mus|Music|Mvt|SFX|BG)_)+", "", RegexOptions.IgnoreCase);
        var token = group.Replace(' ', '_');
        if (token.Length > 0 && clean.StartsWith(token + "_", StringComparison.OrdinalIgnoreCase)) clean = clean[(token.Length + 1)..];
        clean = Regex.Replace(clean.Replace('_', ' '), @"(?<=[a-z0-9])(?=[A-Z])|(?<=[A-Z])(?=[A-Z][a-z])", " ");
        clean = Regex.Replace(clean, @"\s+", " ").Trim();
        return clean.Length == 0 ? name : clean;
    }
}
