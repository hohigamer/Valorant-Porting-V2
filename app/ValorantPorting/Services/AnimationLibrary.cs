using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Numerics;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using CUE4Parse.UE4.Assets.Exports.Animation;
using CUE4Parse.UE4.Objects.UObject;
using CUE4Parse_Conversion.Animations;
using CUE4Parse_Conversion.Writers.ActorX.Structs.Animations;
using ValorantPorting.Export;
using ValorantPorting.ViewModels;
using ValorantPorting.Views.Controls;

namespace ValorantPorting.Services;

public record AnimationEntry(string Path, string Name, string Agent, string Category, string View)
{
    public static readonly string[] Categories = { "All types", "Lobby / Select", "Abilities", "Combat / Movement", "Emotes / Inspect" };
    public static string Label(int category) => ValorantPorting.AppUtils.LocalizationManager.Get("AnimCat" + category);
    public string CategoryLabel => Label(Math.Max(0, Array.IndexOf(Categories, Category)));

    private const string IndexFile = "animations-v1.json.gz";
    private static readonly object Gate = new();
    private static (CUE4ParseViewModel Game, Task<AnimationEntry[]> Task)? _shared;

    /// <summary>Display names of the loaded agents, by the folder code their animations live in.</summary>
    public static Dictionary<string,string> AgentNames(IEnumerable<AssetSelectorItem> agents)
    {
        var names = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        foreach (var agent in agents)
        {
            var match = Regex.Match(agent.MainAssetPath, @"/Characters/([^/]+)", RegexOptions.IgnoreCase);
            if (match.Success && !string.IsNullOrWhiteSpace(agent.DisplayName)) names[match.Groups[1].Value] = agent.DisplayName;
        }
        return names;
    }

    /// <summary>The animation index of this game, built once and shared by the startup preload and
    /// the animation browser. The cache stores folder codes; agent names are applied on read.</summary>
    public static Task<AnimationEntry[]> LoadAsync(CUE4ParseViewModel game, Dictionary<string,string> agents, WorkCounter? counter = null)
    {
        lock (Gate)
        {
            if (_shared is { } shared && ReferenceEquals(shared.Game, game) && !shared.Task.IsFaulted) return shared.Task;
            var task = Task.Run(() =>
            {
                var raw = IndexCache.Load<AnimationEntry>(IndexFile, game.ArchiveFingerprint);
                if (raw != null) { if (counter != null) { counter.Total = 1; counter.Add(); } }
                else
                {
                    raw = Index(game, counter).ToArray();
                    IndexCache.Save(IndexFile, game.ArchiveFingerprint, raw);
                }
                return raw.Select(entry => entry with { Agent = AgentName(entry.Agent, agents) }).ToArray();
            });
            _shared = (game, task);
            return task;
        }
    }

    public static IEnumerable<AnimationEntry> Scan(CUE4ParseViewModel game, Dictionary<string,string> agents) =>
        Index(game).Select(entry => entry with { Agent = AgentName(entry.Agent, agents) });

    private static string AgentName(string code, Dictionary<string,string> agents) =>
        agents.GetValueOrDefault(code) ?? (code.StartsWith('_') || code == "Global" ? "Shared" : code);

    private static IEnumerable<AnimationEntry> Index(CUE4ParseViewModel game, WorkCounter? counter = null)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var files = game.Provider.Files.Keys.Where(f => f.EndsWith(".uasset",StringComparison.OrdinalIgnoreCase) &&
            (f.StartsWith("ShooterGame/Content/Characters/",StringComparison.OrdinalIgnoreCase) ||
             f.StartsWith("ShooterGame/Content/Animation",StringComparison.OrdinalIgnoreCase)))
            .Where(f=>!Regex.IsMatch(f,@"/(VFX|Textures|Materials|UI|Audio|Icons|Sounds)/|(_Camera_|_Montage\.|_Skelmesh|_Skeleton\.)",RegexOptions.IgnoreCase))
            .OrderByDescending(f=>f.Contains("/CharSelect/Anims/",StringComparison.OrdinalIgnoreCase)).ToArray();
        foreach (var entry in IndexCache.Ordered(files, file => ReadPackage(game, file), counter))
            if (seen.Add(entry.Path)) yield return entry;
    }

    // Entries of one package, with the agent folder code in place of the agent name.
    private static List<AnimationEntry> ReadPackage(CUE4ParseViewModel game, string file)
    {
        var batch = new List<AnimationEntry>();
        try
        {
            if (!game.Provider.TryLoadPackage(file,out var pkg)) return batch;
            for (int i=1;i<=pkg.ExportMapLength;i++)
            {
                var item = pkg.ResolvePackageIndex(new FPackageIndex(pkg,i));
                if (item?.Class?.Name.Text != "AnimSequence") continue;
                var raw = item.Name.Text;
                if (Regex.IsMatch(raw,@"^(ABCS_|AB_|FX_|VFX_|GN_)|_AB$|Camera|_Prop_|_Weapon_|_LOD\d|BakePose",RegexOptions.IgnoreCase)) continue;
                var path = pkg.Name+"."+raw;
                if (pkg.GetExport(i-1) is not UAnimSequence sequence || sequence.Skeleton == null || sequence.NumFrames < 1) continue;
                // The same folders also contain cameras, accessories, turrets and companion rigs.
                var skeleton=sequence.Skeleton.Name;
                if (!Regex.IsMatch(skeleton,@"^(TP_|FP_|Core_Skeleton)",RegexOptions.IgnoreCase)) continue;
                var code = file.Split('/')[3];
                var category = Regex.IsMatch(path,@"CharSelect|AgentSelect|/Menu|/Lobby|/LiveNarrative",RegexOptions.IgnoreCase) ? 1 :
                    Regex.IsMatch(path,@"(?:^|[/_])(Emote|Inspect|Gesture)",RegexOptions.IgnoreCase) ? 4 :
                    Regex.IsMatch(path,@"Ability|Passive|_Cast|/Abilities",RegexOptions.IgnoreCase) ? 2 :
                    Regex.IsMatch(raw,@"_(Intro|Idle)(_|$)",RegexOptions.IgnoreCase) ? 1 : 3;
                var clean = Regex.Replace(raw,@"^(?:(?:AS|A|CS|TP|FP|Core|S\d+|"+Regex.Escape(code)+@")_)+","",RegexOptions.IgnoreCase);
                clean = Regex.Replace(clean,@"(?<=[a-z])(?=[A-Z])"," ").Replace('_',' ').Trim();
                var view = skeleton.StartsWith("FP_",StringComparison.OrdinalIgnoreCase) ? "1P" : "3P";
                batch.Add(new(path,clean.Length == 0 ? raw : clean,code,Categories[category],view));
            }
        }
        catch(Exception ex) { Log.Debug(ex,"Skipping animation package {Path}",file); }
        return batch;
    }

    public MotionClip Load(CUE4ParseViewModel game)
    {
        var sequence = game.Provider.LoadPackageObject<UAnimSequence>(Path);
        return new MotionClip(this,sequence.ConvertAnims().Sequences.First());
    }
}

public readonly record struct BoneSample(Vector3 Position, Quaternion Rotation, Vector3 Scale)
{
    public Matrix4x4 Matrix => Matrix4x4.CreateScale(Scale)*Matrix4x4.CreateFromQuaternion(Rotation)*Matrix4x4.CreateTranslation(Position);
    public void Write(BinaryWriter w)
    {
        w.Write(Position.X); w.Write(Position.Y); w.Write(Position.Z);
        w.Write(Rotation.W); w.Write(Rotation.X); w.Write(Rotation.Y); w.Write(Rotation.Z);
        w.Write(Scale.X); w.Write(Scale.Y); w.Write(Scale.Z);
    }
}

public sealed class MotionClip
{
    private readonly CAnimSequence _sequence;
    public AnimationEntry Entry { get; }
    public int Count => _sequence.NumFrames;
    public float Fps { get; }
    public string[] Names { get; }
    public int[] Parents { get; }
    public bool[] Tracked { get; }

    public MotionClip(AnimationEntry entry, CAnimSequence sequence)
    {
        _sequence=sequence;
        Entry=entry;
        var rig=sequence.Skeleton.ReferenceSkeleton;
        Names=rig.FinalRefBoneInfo.Select(b=>b.Name.Text).ToArray();
        Parents=rig.FinalRefBoneInfo.Select(b=>b.ParentIndex).ToArray();
        Tracked=Enumerable.Range(0,Names.Length).Select(i=>i<sequence.Tracks.Count && sequence.Tracks[i].HasKeys()).ToArray();
        if (Count<1 || !Tracked.Any(t=>t)) throw new InvalidDataException(AppUtils.LocalizationManager.Get("ErrNoAnimationTracks"));
        Fps=Count>1 && sequence.OriginalSequence.SequenceLength>0 ?
            (Count-1)/sequence.OriginalSequence.SequenceLength * Math.Max(.001f,Math.Abs(sequence.OriginalSequence.RateScale)) : 30;
    }

    // Local source transforms, in metres. Reflect UE's Y axis just once, as for the PSK mesh.
    public BoneSample Sample(int bone,int frame)
    {
        var rest=_sequence.Skeleton.ReferenceSkeleton.FinalRefBonePose[bone];
        var r=rest.Rotation; var t=rest.Translation; var s=rest.Scale3D;
        if (frame>=0 && Tracked[bone]) _sequence.Tracks[bone].GetBoneTransform(frame,Count,ref r,ref t,ref s);
        var q=new Quaternion(-r.X,r.Y,-r.Z,r.W);
        return new(new Vector3(t.X,-t.Y,t.Z)*.01f,q.LengthSquared()>1e-10f ? Quaternion.Normalize(q) : Quaternion.Identity,new(s.X,s.Y,s.Z));
    }

    public void Pose(int frame, Matrix4x4[] world)
    {
        for(int i=0;i<Names.Length;i++)
        {
            var local=Sample(i,frame).Matrix;
            world[i]=Parents[i]>=0 && Parents[i]<i ? local*world[Parents[i]] : local;
        }
    }

    public ExportData Export(int? frame, string job, CancellationToken token)
    {
        if (frame is <0 || frame>=Count) throw new ArgumentOutOfRangeException(nameof(frame));
        var relative = $"Animations/{job}.vpanim";
        var full=Path.Combine(App.AssetsFolder.FullName,relative);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        try
        {
            using var file = File.Create(full+".tmp");
            using var gzip = new GZipStream(file,CompressionLevel.Fastest);
            using var w = new BinaryWriter(gzip, Encoding.UTF8);
            w.Write(Encoding.ASCII.GetBytes("VPA1")); w.Write(Names.Length); w.Write(frame.HasValue ? 1 : Count); w.Write(Fps);
            for(int b=0;b<Names.Length;b++)
            {
                token.ThrowIfCancellationRequested();
                var name=Encoding.UTF8.GetBytes(Names[b]);
                w.Write(checked((ushort)name.Length)); w.Write(name); w.Write(Parents[b]); w.Write(Tracked[b]);
                Sample(b,-1).Write(w);
                if (!Tracked[b]) continue;
                for(int i=frame??0;i<(frame+1??Count);i++) Sample(b,i).Write(w);
            }
        }
        catch { File.Delete(full+".tmp"); throw; }
        File.Move(full+".tmp",full,true);
        return new ExportData { Type="Animation", AnimationPath=relative, PoseFrame=frame, Name=Entry.Agent+" · "+Entry.Name };
    }
}
