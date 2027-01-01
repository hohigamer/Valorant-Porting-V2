using System.IO;
using SkiaSharp;
using ValorantPorting.Services;
using System.Reflection;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Media3D;
using ValorantPorting;
using ValorantPorting.AppUtils;
using ValorantPorting.Features.Files;
using ValorantPorting.Features.Home;
using ValorantPorting.Features.Studio;
using ValorantPorting.Core.Export;
using ValorantPorting.Core.Localization;
using ValorantPorting.Core.Models;
using ValorantPorting.Infrastructure;
using ValorantPorting.Infrastructure.Blender;
using ValorantPorting.Infrastructure.Caching;
using ValorantPorting.Infrastructure.Catalogs;
using ValorantPorting.Infrastructure.Game;
using ValorantPorting.Infrastructure.Settings;
using CUE4Parse.UE4.Assets.Exports.SkeletalMesh;
using CUE4Parse.UE4.Objects.Engine;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse_Conversion.Meshes;
using CUE4Parse_Conversion.Options;
using ValorantPorting.ViewModels;
using ValorantPorting.Views;
using ValorantPorting.Views.Controls;
using Newtonsoft.Json;

internal static class Program
{
    private static void Check(bool condition, string test)
    {
        if (!condition) throw new InvalidDataException(test);
        Console.WriteLine("PASS " + test);
    }

    [STAThread]
    static void Main(string[] args)
    {
        // Killed at random by tests/stress/settings-interrupt.ps1: every save keeps BoneSize equal to BlenderPort - 20000.
        if (args.FirstOrDefault() == "--settings-writer")
        {
            var settings = AppSettings.Load();
            for (var i = 0; ; i = (i + 1) % 10000)
            {
                (settings.BlenderPort, settings.BoneSize, settings.AnimationFolder) = (20000 + i, i, new string('x', i % 4096));
                settings.Save();
            }
        }
        if (args.FirstOrDefault() == "--settings-read")
        {
            var settings = AppSettings.Load();
            Console.WriteLine($"{settings.BlenderPort} {settings.BoneSize} {settings.AnimationFolder.Length}");
            return;
        }
        var app = new App();
        if (args.FirstOrDefault() == "--addon-install")
        {
            BlenderChecks.Install(args[1]).GetAwaiter().GetResult();
            return;
        }
        if (args.FirstOrDefault() == "--multi-blender")
        {
            BlenderChecks.Run(args[1..]).GetAwaiter().GetResult();
            return;
        }
        Check(new[] { "DecalColor", "Decal_D", "Decal_Color", "Decal", "OverlayTexture", "SecondaryDiffuse", "Diffuse B" }
            .All(name => !MaterialRules.IsPrimaryDiffuse(name, "/Game/T_Item_D.T_Item_D")) &&
            !MaterialRules.IsPrimaryDiffuse("Diffuse", "T_Decal_BC") &&
            new[] { "Diffuse", "Base Color", "Albedo" }.All(name => MaterialRules.IsPrimaryDiffuse(name, "T_Item")) &&
            new[] { "D", "DF", "BC" }.All(role => MaterialRules.IsPrimaryDiffuse("TextureA", $"T_Item_{role}.png")) &&
            MaterialRules.IsDecalSurface("Cyberpunk_Decals_MI") && !MaterialRules.IsDecalSurface("Carbine_Cyberpunk2_MI") &&
            MaterialRules.IsPrimaryDiffuse("Albedo", "Cyberpunk_Decals_DF", decalSurface: true) &&
            MaterialRules.IsPrimaryDiffuse("Decal Texture", "Rogue_Decals_DF", decalSurface: true) &&
            MaterialRules.IsPrimaryDiffuse("Decal Texture", "Buddy_AirplaneTag_Decal__DF_2", decalSurface: true) &&
            MaterialRules.IsPrimaryDiffuse("Decal Texture", "809_Decals", decalSurface: true) &&
            !MaterialRules.IsPrimaryDiffuse("Decal Texture", "Rogue_Decals_DF") &&
            !MaterialRules.IsPrimaryDiffuse("DecalColor", "Cyberpunk_Decals_DF", decalSurface: true),
            "Exclude overlays and recognize primary material textures");
        // section 0 and 2 draw material 1, section 1 draws material 0
        var slotted = new ExportPart { MeshName = "Slotted", MeshPath = "Slotted", SectionMaterials = [1, 0, 1], MeshMaterials = ["Body", "Glass"] };
        new ModelExporter(null!, null!, () => false).OverrideMaterials([new CUE4Parse.UE4.Assets.Exports.Material.UMaterialInstanceConstant { Name = "Body_Chroma" },
            new CUE4Parse.UE4.Assets.Exports.Material.UMaterialInstanceConstant { Name = "Glass_Chroma" }], slotted, slotted.StyleMaterials);
        Check(slotted.StyleMaterials.OrderBy(m => m.SlotIndex).Select(m => $"{m.SlotIndex}:{m.MaterialName}")
            .SequenceEqual(["0:Glass_Chroma", "1:Body_Chroma", "2:Glass_Chroma"]), "Material overrides land on the sections that use each material");
        FilesChecks.Run(Check);
        static string Placeholders(string text) =>
            string.Join(",", System.Text.RegularExpressions.Regex.Matches(text, @"\{[^}]*\}").Select(m => m.Value).Order());
        foreach (var language in Enum.GetValues<EAppLanguage>())
        {
            var gaps = LocalizationManager.Keys.Where(key => LocalizationManager.Translation(key, language) is not { Length: > 0 } text ||
                Placeholders(text) != Placeholders(LocalizationManager.Translation(key, EAppLanguage.English)!)).ToList();
            Check(gaps.Count == 0, $"{language} translates every text · {string.Join(", ", gaps)}");
        }
        if (args.FirstOrDefault() is "--skeletons" or "--sprays" or "--props" or "--animations" or "--streamed" or "--flex" or "--audit")
        {
            var settings = AppSettings.Load();
            // --streamed reads the live release from Riot's CDN instead of the installed game; it combines with the others.
            var streamed = args.Contains("--streamed");
            var startup = System.Diagnostics.Stopwatch.StartNew();
            var game = new GameSession(streamed ? EGameSource.Online : EGameSource.Installed, settings.ArchivePath,
                GameKey.For(settings), settings.Language);
            game.Initialize().GetAwaiter().GetResult();
            if (streamed)
            {
                Console.WriteLine($"Streamed startup {startup.Elapsed.TotalSeconds:F1} s: {game.StreamedGame!.Statistics}");
                Check(game.Provider.Files.Count > 100_000 && game.AssetDataBuffers.Count > 0, "Mount the release streamed from Riot");
            }
            if (args.Contains("--audit"))
            {
                // --audit export <folder> [skins per gun | all | extras] runs real exports for Blender; --audit material <names> lists parameters
                var at = Array.IndexOf(args, "export");
                var map = Array.IndexOf(args, "map");
                // --audit map <folder> <name> exports one map for tests/blender/map_audit.py
                var cancel = Array.IndexOf(args, "cancel");
                // --audit cancel <folder> <map> cancels real exports at several points
                if (cancel > 0) ImportAudit.Cancel(game, args[cancel + 1], args[cancel + 2], settings.ImportAgentTools);
                else if (map > 0) ImportAudit.Map(game, new AssetExporter(game, AppFolders.ExportPaths, () => settings.ImportAgentTools), args[map + 1], args[map + 2]);
                else if (at > 0) ImportAudit.Export(game, new AssetExporter(game, AppFolders.ExportPaths, () => settings.ImportAgentTools), args[at + 1], args.ElementAtOrDefault(at + 2) is { } count ? (count switch { "all" => int.MaxValue, "extras" => 0, _ => int.Parse(count) }) : 2);
                else if (args.Contains("attachments")) ImportAudit.Attachments(game);
                else ImportAudit.Material(game, args.SkipWhile(a => a != "material").Skip(1));
                return;
            }
            if (args.Contains("--animations"))
            {
                var exporter = new AssetExporter(game, AppFolders.ExportPaths, () => settings.ImportAgentTools);
                var animations=AnimationEntry.Scan(game,new(StringComparer.OrdinalIgnoreCase)).ToList();
                foreach(var g in animations.GroupBy(a=>a.Category)) Console.WriteLine($"{g.Key} {g.Count()} {g.First().Name}");
                var clip=animations.First(a=>a.Path.Contains("CS_Wushu_S0_Idle_Loop.")).Load(game);
                Check(clip.Count>50 && clip.Fps>0,"Decode agent-select animation");
                var world=new System.Numerics.Matrix4x4[clip.Names.Length];
                int hand=Array.IndexOf(clip.Names,"L_Hand");
                clip.Pose(0,world);
                var start=world[hand].Translation;
                clip.Pose(50,world);
                Check((world[hand].Translation-start).Length()>.0001f,"Scrub changes joint position");
                foreach(int? frame in new int?[] { null,50 })
                {
                    string id=frame==null?"vp-check-full":"vp-check-pose";
                    var data=clip.Export(frame,id,default);
                    File.WriteAllText(Path.Combine(Path.GetTempPath(),id+".json"),
                        JsonConvert.SerializeObject(new { AssetsRoot=AppFolders.Assets.FullName, Data=data }));
                    Check(data.PoseFrame==frame && File.Exists(Path.Combine(AppFolders.Assets.FullName,data.AnimationPath!)),id);
                }
                foreach(var sample in animations.Where(a=>a.View=="3P" && a.Category=="Abilities" && a.Path.Contains("/Wushu/")).Take(3))
                    Console.WriteLine($"{sample.Name} {sample.Load(game).Count}");
                var paths=game.Provider.Files.Keys.Where(k=>k.Contains("Wushu/S0/3P/Models") && k.EndsWith("_Skelmesh.uasset"));
                foreach(var path in paths)
                {
                    if (!game.Provider.TryLoadPackageObject<USkeletalMesh>(path[..^7]+"."+Path.GetFileNameWithoutExtension(path),out var rigMesh)) continue;
                    exporter.Files.Save(rigMesh);
                    exporter.Files.WaitForExports().GetAwaiter().GetResult();
                    Console.WriteLine(path);
                    break;
                }
                return;
            }
            if (args.Contains("--props"))
            {
                var exporter = new AssetExporter(game, AppFolders.ExportPaths, () => settings.ImportAgentTools);
                if (args.Contains("--trees"))
                {
                    var catalogue = PropCatalog.Read(game).ToArray();
                    foreach (var treeName in new[] { "PLUM_Props_Academy_Tree_01_A", "Plants_Rook_TreeCanopyA", "Plants_3_InfinityAshenTreeLeaves", "Light_1_SphereStreetLight" })
                    {
                        var tree = catalogue.First(p=>p.Path.EndsWith("."+treeName)).Load(game);
                        foreach (var detail in Enum.GetValues<PropPreview.Detail>())
                        {
                            var group = PropPreview.Build(tree,detail,default);
                            var images = group.Children.Cast<GeometryModel3D>().Select(part =>
                                (System.Windows.Media.Imaging.BitmapSource)((System.Windows.Media.ImageBrush)((DiffuseMaterial)part.Material).Brush).ImageSource).ToArray();
                            Check(images.Length > 0 && images.All(image=>image.IsFrozen && image.PixelWidth <= (int)detail), $"{treeName} {detail} · {images.Length} textured slots");
                            foreach (var image in images)
                            {
                                var rgba = new byte[image.PixelWidth*image.PixelHeight*4];
                                image.CopyPixels(rgba,image.PixelWidth*4,0);
                                Check(rgba.Where((_,i)=>i%4==1).Distinct().Count()>8,"Color detail");
                                if (treeName == "Light_1_SphereStreetLight")
                                    Check(rgba.Where((_,i)=>i%4==3).All(a=>a==255),"Opaque lamp");
                                if (treeName == "Plants_3_InfinityAshenTreeLeaves")
                                {
                                    var alpha = rgba.Where((_,i)=>i%4==3);
                                    Check(alpha.Min() == 0 && alpha.Max() == 255,"Leaf cutouts");
                                }
                            }
                        }
                    }
                    return;
                }
                var entries = PropCatalog.Scan(game).ToArray();
                Check(entries.Length > 1000 && entries.Select(p=>p.Map).Distinct().Count() >= 14, $"Map groups and {entries.Length} props");
                foreach (var term in new[] { "Crate_6_KingdomStackedA", "Plant_3_FernA", "Foliage_2_MapleLeafWallSmall", "Tree_2_ArborvitaeA" })
                {
                    var prop = entries.First(p=>p.Path.EndsWith("." + term));
                    var mesh = prop.Load(game);
                    var preview = PropPreview.Build(mesh,PropPreview.Detail.Inspector,default);
                    Check(preview.Children.Count > 0 && preview.IsFrozen, "3D preview " + prop.Name);
                    var payload = exporter.Create(mesh,mesh,EAssetType.Prop,null).GetAwaiter().GetResult();
                    payload.Name = prop.Name;
                    Check(payload.Parts.Single().Materials.Count > 0, "Materials for " + prop.Name);
                    foreach (var mat in payload.Parts.Single().Materials)
                        Console.WriteLine(mat.MaterialName + " " + mat.ParentName + " " + string.Join(", ",mat.Textures.Select(t=>t.Name)));
                    File.WriteAllText(Path.Combine(Path.GetTempPath(),"vp-test-"+term+".json"),
                        JsonConvert.SerializeObject(new { AssetsRoot = AppFolders.Assets.FullName, Data = payload, Settings = new {} }));
                }
                return;
            }
            if (args.Contains("--flex"))
            {
                // the same path as the Flex tab: primary asset > Totem equippable > held mesh
                var exporter = new AssetExporter(game, AppFolders.ExportPaths, () => settings.ImportAgentTools);
                var flexes = new HashSet<string>();
                foreach (var item in game.AssetDataBuffers.Where(d => d.TagsAndValues?.Values.Contains("TotemDataAsset") == true))
                {
                    if (!game.Provider.TryLoadPackageObject<UBlueprintGeneratedClass>(item.ObjectPath, out var bp) &&
                        !game.Provider.TryLoadPackageObject<UBlueprintGeneratedClass>(item.ObjectPath + "_C", out bp))
                        continue;
                    var primary = bp.ClassDefaultObject.Load()!;
                    if (!primary.TryGetValue(out UBlueprintGeneratedClass? totemClass, "Totem") ||
                        totemClass?.ClassDefaultObject?.Load() is not { } totem || !flexes.Add(totem.Name))
                        continue;
                    var meshes = ModelExporter.FlexMeshes(totem);
                    // the Unequip entry is the empty slot of the flex wheel
                    if (totem.Name.Contains("UnequipTotem")) { Check(meshes.Count == 0, "No mesh for the empty slot"); continue; }
                    Check(meshes.Count > 0, $"Held mesh for {totem.Name} · {meshes.Count}");
                    if (meshes.Count < 2 && flexes.Count > 4) continue;
                    var payload = exporter.Create(totem, primary, EAssetType.Flex, null).GetAwaiter().GetResult();
                    payload.Name = totem.Name.Replace("Default__Equippable_", "").Replace("_C", "");
                    Check(payload.Type == nameof(EAssetType.Weapon) && payload.Parts.Count > 0 &&
                          payload.Parts.All(part => part.Materials.Count > 0), $"Export {totem.Name} · {payload.Parts.Count} parts");
                    File.WriteAllText(Path.Combine(Path.GetTempPath(), "vp-test-flex-" + flexes.Count + ".json"),
                        JsonConvert.SerializeObject(new { AssetsRoot = AppFolders.Assets.FullName, Data = payload, Settings = new { } }));
                }
                Check(flexes.Count >= 20, $"{flexes.Count} flex items");
                return;
            }
            if (args.Contains("--sprays"))
            {
                var exporter = new AssetExporter(game, AppFolders.ExportPaths, () => settings.ImportAgentTools);
                var tested = new HashSet<string>();
                foreach (var item in game.AssetDataBuffers.Where(d => d.TagsAndValues?.Values.Contains("SprayDataAsset") == true))
                {
                    if (!game.Provider.TryLoadPackageObject<UBlueprintGeneratedClass>(item.ObjectPath, out var bp))
                        bp = game.Provider.LoadPackageObject<UBlueprintGeneratedClass>(item.ObjectPath + "_C");
                    var spray = bp.ClassDefaultObject.Load()!;
                    if (!tested.Add(spray.Name)) continue;
                    var spraySource = SprayTexture.Resolve(spray);
                    var icon = AssetSelectorItem.CreateIcon(spraySource.Color, true, spraySource)!;
                    var preview = new System.Windows.Media.Imaging.FormatConvertedBitmap(icon,
                        System.Windows.Media.PixelFormats.Bgra32, null, 0);
                    var bytes = new byte[preview.PixelWidth * preview.PixelHeight * 4];
                    preview.CopyPixels(bytes, preview.PixelWidth * 4, 0);
                    Check(bytes.Where((_, i) => i % 4 == 3).Any(a => a == 0), "Transparent preview " + spray.Name);
                    var data = exporter.CreateSpray(spray, spray.Name).GetAwaiter().GetResult();
                    var sprayFile = Path.Combine(AppFolders.Assets.FullName, data.SprayPath!);
                    using var png = SKBitmap.Decode(sprayFile);
                    var pixels = png.Pixels;
                    Check(pixels.Any(p => p.Alpha == 0) && pixels.Any(p => p.Alpha == 255),
                        $"Transparent PNG {png.Width}x{png.Height} {sprayFile}");
                    if (tested.Count == 8) break;
                }
                Check(tested.Count == 8, "Eight different sprays");
                return;
            }
            if (args.Contains("--variants"))
            {
                foreach (var path in game.Provider.Files.Keys.Where(x =>
                    x.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase) &&
                    System.Text.RegularExpressions.Regex.IsMatch(x, @"/(Nox|Grenadier|Wraith)/", System.Text.RegularExpressions.RegexOptions.IgnoreCase) &&
                    System.Text.RegularExpressions.Regex.IsMatch(x, @"/Models/|face|head|Skelmesh|/SK_", System.Text.RegularExpressions.RegexOptions.IgnoreCase)))
                {
                    if (game.Provider.TryLoadPackageObject<USkeletalMesh>(path[..^7] + "." + Path.GetFileNameWithoutExtension(path), out var mesh))
                        Console.WriteLine($"{mesh.Name} · {CharacterMeshes.FaceCount(mesh)} facial joints");
                }
                return;
            }
            var examined = new HashSet<string>();
            var agentTime = System.Diagnostics.Stopwatch.StartNew();
            foreach (var data in game.AssetDataBuffers.Where(d => d.TagsAndValues?.Values.Contains("CharacterDataAsset") == true))
            {
                if (data.ObjectPath.Contains("NPE") || data.ObjectPath.Contains("Random")) continue;
                if (!game.Provider.TryLoadPackageObject<UBlueprintGeneratedClass>(data.ObjectPath, out var bp)
                    && !game.Provider.TryLoadPackageObject<UBlueprintGeneratedClass>(data.ObjectPath + "_C", out bp)) continue;
                var mainAsset = bp.ClassDefaultObject?.Load();
                if (mainAsset == null || !mainAsset.TryGetValue(out UBlueprintGeneratedClass cls, "Character") ||
                    cls.ClassDefaultObject?.Load() is not UObject character) continue;
                var folder = CharacterMeshes.Folder(mainAsset.GetPathName());
                if (!examined.Add(folder ?? mainAsset.Name)) continue;
                var ranked = CharacterMeshes.Resolve(game, mainAsset, character).ToList();
                if (ranked.Count == 0) { Console.WriteLine($"MISSING {mainAsset.Name}"); continue; }
                var selected = ranked[0];
                var gameplay = ranked.FirstOrDefault(m => m.Name.StartsWith("TP_"));
                Console.WriteLine($"{selected.Name} {selected.ReferenceSkeleton.FinalRefBoneInfo.Length} bones, " +
                    $"{CharacterMeshes.FaceCount(selected)} facial vs {(gameplay == null ? -1 : CharacterMeshes.FaceCount(gameplay))} gameplay");
                if (!MeshDtos.TryConvert(selected, EMeshQuality.Highest, out var converted) || converted.LODs.Count == 0)
                    throw new InvalidDataException(selected.Name);
                if (!streamed) continue;
                Console.WriteLine($"  {agentTime.Elapsed.TotalSeconds:F1} s, {game.StreamedGame!.Statistics}");
                // A few agents are enough to measure; all of them would download most character data.
                if (examined.Count == 3) break;
                agentTime.Restart();
            }
            if (examined.Count == 0) throw new InvalidDataException("No agent data assets found");
            return;
        }
        Task.Run(() => UpdateChecks.Run(Check)).GetAwaiter().GetResult();
        var usmap = new byte[16]; usmap[0] = 0xC4; usmap[1] = 0x30;
        // Mappings already downloaded on this machine, if any, must pass the same check.
        var cached = Directory.Exists(MappingsService.MappingsFolder) ? Directory.GetFiles(MappingsService.MappingsFolder, "*.usmap") : [];
        Check(MappingsService.IsUsmap(usmap) && !MappingsService.IsUsmap(Encoding.ASCII.GetBytes("<!DOCTYPE html><html></html>"))
            && cached.All(file => MappingsService.IsUsmap(File.ReadAllBytes(file))), "Mappings download accepts only .usmap files");
        Check(MappingsService.IsTrustedMappingsUrl("https://media.valorant-api.com/mappings/release-13.11_br.usmap")
            && !MappingsService.IsTrustedMappingsUrl("http://media.valorant-api.com/mappings/release-13.11_br.usmap")
            && !MappingsService.IsTrustedMappingsUrl("https://example.org/release-13.11_br.usmap"), "Mappings download only from valorant-api.com");
        var key = new string('a', 64);
        Check(GameKey.Normalize(key) == "0x" + key.ToUpperInvariant() && GameKey.Normalize(" 0X" + key + " ") is not null
            && GameKey.Normalize("0x" + key[1..]) is null && GameKey.Normalize(key[1..] + "g") is null && GameKey.Normalize(null) is null,
            "AES key input accepts only 256-bit hex keys");
        // external/Directory.Build.targets strips these from CUE4Parse; see docs/developer/building.md.
        var resources = typeof(USkeletalMesh).Assembly.GetManifestResourceNames();
        Check(resources.Contains("CUE4Parse.Resources.ShaderHashedNames.json")
            && !resources.Any(name => new[] { "ACE7Key", "MogKeyPool", "ProSpiDecryptor", "PUBG", "BL4" }.Any(name.Contains)),
            "CUE4Parse embeds no resources for other games");
        var repo = new DirectoryInfo(AppContext.BaseDirectory);
        while (repo is not null && !File.Exists(Path.Combine(repo.FullName, "VERSION"))) repo = repo.Parent;
        if (repo is not null && File.Exists(Path.Combine(repo.FullName, "sixlabors.lic")))
            Check(typeof(SixLabors.ImageSharp.Image).Assembly.GetCustomAttribute<AssemblyFileVersionAttribute>() is { } version
                && Version.Parse(version.Version) >= new Version(3, 2), "ImageSharp has the TIFF/ICC fixes");
        // TGA is the CUE4Parse export path that goes through ImageSharp.
        var tga = CUE4Parse_Conversion.Textures.TextureEncoder.Encode(
            new CUE4Parse_Conversion.Textures.CTexture(3, 2, CUE4Parse.UE4.Assets.Exports.Texture.EPixelFormat.PF_B8G8R8A8, new byte[3 * 2 * 4]),
            new ExportOptions(textureFormat: ETextureFormat.Tga), out var tgaExtension);
        Check(tgaExtension == "tga" && tga.Length > 18 && BitConverter.ToUInt16(tga, 12) == 3 && BitConverter.ToUInt16(tga, 14) == 2,
            "ImageSharp encodes a texture as TGA");
        SynchronizationContext.SetSynchronizationContext(new System.Windows.Threading.DispatcherSynchronizationContext(app.Dispatcher));
        foreach (var resource in new[]{"AdonisUI;component/colorschemes/dark.xaml",
            "ValorantPorting;component/Resources/ColorOverrides.xaml",
            "AdonisUI.ClassicTheme;component/Resources.xaml", "ValorantPorting;component/Resources/Resources.xaml",
            "ValorantPorting;component/Resources/Theme.xaml", "ValorantPorting;component/Resources/Pages.xaml"})
            app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/" + resource) });
        var preferences = new AppSettings();
        UiLanguage.Apply(EAppLanguage.English);
        Appearance.Apply(preferences.AccentColor);
        var savedKeys = preferences.AesResponse;
        preferences.AesResponse = new() { MainKey = key };
        var overrideWins = GameKey.Effective(preferences) == GameKey.Normalize(key);
        GameKey.Store(preferences, GameKey.IsBundled ? "" : key);
        Check(overrideWins && GameKey.Effective(preferences) == (GameKey.IsBundled ? GameKey.Bundled : GameKey.Normalize(key))
            && GameKey.IsAcceptable("") == GameKey.IsBundled && !GameKey.IsAcceptable("0x12"),
            GameKey.IsBundled ? "Built-in AES key, overridable in Settings" : "AES key from Settings (no built-in key in this build)");
        preferences.AesResponse = savedKeys;
        var redacted = ValorantPorting.Features.Diagnostics.DiagnosticsPage.RedactKeys($$"""{"aesResponse":{"mainKey":"0x{{key}}","dynamicKeys":[{"name":"x","key":"0x{{key}}"}]},"archivePath":"C:/Games"}""");
        Check(!redacted.Contains(key) && redacted.Contains("<set>") && redacted.Contains("C:/Games"), "Bug report hides AES keys");
        var splash = new StartupSplash();
        if (args.Contains("--setup-preview"))
        {
            // Preview the real detection and setup UI without writing preferences.
            var preview = new Window { Content = splash, Width = 1180, Height = 720,
                WindowStartupLocation = WindowStartupLocation.CenterScreen, Title = "Setup preview" };
            preview.ContentRendered += async (_, _) =>
            {
                _ = splash.SetupAsync(preferences);
                var host = (Grid)splash.FindName("SetupHost");
                for (var i = 0; host.Children.Count == 0 && i < 100; i++) await Task.Delay(100);
                var card = (StartupView)host.Children[0];
                var next = (Button)card.FindName("ContinueButton");
                next.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Task.Delay(500);
                var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap((int)splash.ActualWidth,
                    (int)splash.ActualHeight, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
                bitmap.Render(splash);
                var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
                encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
                using var file = File.Create(Path.Combine(Path.GetTempPath(), "VP-SetupPreview.png"));
                encoder.Save(file);
                preview.Close();
            };
            preview.ShowDialog();
            return;
        }
        var percent = (TextBlock)splash.FindName("Percent");
        Check(percent.Text == "0%", "Startup splash starts at zero");
        splash.Report(StartupStage.Keys);
        splash.Report(StartupStage.Archives);
        Check(percent.Text == $"{(int)StartupStage.Keys}%", "Startup splash ignores late reports");
        var stages = Enum.GetValues<StartupStage>();
        Check(stages.Zip(stages.Skip(1)).All(pair => pair.First < pair.Second) && stages[^1] == StartupStage.Ready,
            "Startup stages are ordered and end at 100%");
        Check(new StartupProgress(StartupStage.Collection, .5).Percent ==
              ((int)StartupStage.Collection + (int)StartupStage.Props) / 2 &&
              new StartupProgress(StartupStage.Thumbnails, 2).Percent == 100 &&
              new StartupProgress(StartupStage.Props, -1).Percent == (int)StartupStage.Props,
            "Startup progress interpolates inside a stage");
        splash.Report(new StartupProgress(StartupStage.Collection, .5));
        var midway = percent.Text;
        splash.Report(new StartupProgress(StartupStage.Collection, .25));
        Check(midway == $"{new StartupProgress(StartupStage.Collection, .5).Percent}%" && percent.Text == midway &&
              ((TextBlock)splash.FindName("Phase")).Text == "LOADING THE COLLECTION",
            "Startup splash moves inside a stage and never goes back");
        var counter = new WorkCounter { Total = 4 };
        counter.Add(); counter.Add(3); counter.Add();
        Check(counter.Done == 5 && counter.Fraction == 1 && new WorkCounter().Fraction == 0, "Work counter stays in range");
        var order = IndexCache.Ordered(Enumerable.Range(0, 500).ToArray(), i =>
        {
            Thread.Sleep(i % 7);
            return new List<int> { i, i };
        }).ToArray();
        Check(order.SequenceEqual(Enumerable.Range(0, 500).SelectMany(i => new[] { i, i })), "Parallel index keeps the scan order");
        splash.Report(StartupStage.Ready);
        Check(percent.Text == "100%" && ((TextBlock)splash.FindName("Phase")).Text == "SYSTEM READY",
            "Startup splash shows completion");
        var setup = new StartupView(new StartupViewModel(preferences));
        var installation = (StartupViewModel)setup.DataContext;
        var initialPath = preferences.ArchivePath;
        var proceed = (Button)setup.FindName("ContinueButton");
        proceed.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        installation.ArchivePath = "missing-" + Guid.NewGuid();
        proceed.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(!setup.Completion.IsCompleted && installation.ErrorMessage.Length > 0 &&
            preferences.ArchivePath == initialPath, "Invalid setup path stays in the form and leaves settings untouched");
        preferences.BlenderInstallations = [
            new(@"C:\Blender 4.4\blender.exe", "4.4.3", false),
            new(@"C:\Blender 5.1\blender.exe", "5.1.0", true)
        ];
        var main = new MainView(new MainViewModel(preferences, new BlenderAddonInstaller(AddonPackage.Open)));
        var vm = (MainViewModel)main.DataContext;
        Check(vm.Blender.SelectedPaths is [@"C:\Blender 5.1\blender.exe"], "Only selected Blender installations receive exports");
        Check(BlenderAddonInstaller.AddonDirectory(new Version(4,0)).EndsWith(@"4.0\scripts\addons\valorant_porting") &&
              BlenderAddonInstaller.AddonDirectory(new Version(4,4)).EndsWith(@"4.4\extensions\user_default\valorant_porting"),
              "Blender add-on profile directories");
        Check(!vm.Settings.AutoCheckUpdates, "Updater checks are opt-in");
        vm.Settings.AutoCheckUpdates = true;
        Check(vm.Settings.IsDirty, "Updater preference participates in settings changes");
        vm.Settings.Discard();
        Check(!vm.Settings.AutoCheckUpdates, "Updater preference discarded");
        vm.Settings.DisableAnimations = true;
        Check(vm.Settings.IsDirty && ValorantPorting.Views.Extensions.Motion.Off, "Turning animations off previews at once");
        vm.Settings.Discard();
        Check(!vm.Settings.DisableAnimations && !ValorantPorting.Views.Extensions.Motion.Off, "Animation preference discarded");
        Check(vm.Settings.BoneSize == 100 && ((FrameworkElement)main.FindName("SettingsView")).FindName("BoneSizeInput") is TextBox, "Bone size defaults to the importer's length");
        var rejected = new[] { 9, 501 }.All(size =>
        {
            try { vm.Settings.BoneSize = size; return false; }
            catch (ArgumentOutOfRangeException) { return true; }
        });
        Check(rejected && vm.Settings.BoneSize == 100, "Bone size stays within the add-on's 10-500% range");
        vm.Settings.BoneSize = 137;
        Check(vm.Settings.IsDirty, "Bone size participates in settings changes");
        vm.Settings.Discard();
        Check(vm.Settings.BoneSize == 100, "Bone size discarded");
        Check(vm.IsThirdPersonSelected, "Detailed full body is the initial agent selection");
        Check(CharacterMeshes.Folder("/Game/Characters/Test/S0/3P/Models/TP_Test.Test") == "/Characters/Test/S0/", "Agent skin folder");
        var root = (FrameworkElement)main.Content;
        var home = (HomeLinks)((FrameworkElement)main.FindName("HomeView")).FindName("Links");
        var links = ((Panel)home.FindName("CommunityLinks")).Children.Cast<Button>().ToArray();
        Check(links.Length == 5 && links.All(b => b.IsEnabled), "Every community link is enabled");
        Check(links.Select(b => b.Tag as string).SequenceEqual(new[] {
            "https://discord.com/invite/valorantporting", "https://x.com/AizenPSD", "https://github.com/hohigamer/Valorant-Porting-V2",
            "https://ko-fi.com/natryzz", "https://valorantporting.hohigamer.fr"
        }), "Community link destinations");
        if (args.FirstOrDefault() is "--home-preview" or "--page-preview")
        {
            // --page-preview renders every page in both languages at the minimum and a common window size.
            var pages = args[0] == "--home-preview" ? new[] { 6 } : new[] { 6, 0, 1, 2, 3, 4, 5, 7, 8 };
            var folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "vp-pages")).FullName;
            if (Directory.Exists(AppFolders.Assets.FullName))
            {
                // Show the Files page with the real exports, listed synchronously for the render.
                var exports = Directory.EnumerateFiles(AppFolders.Assets.FullName, "*", SearchOption.AllDirectories)
                    .Select(f => new FileInfo(f)).OrderByDescending(f => f.LastWriteTime)
                    .Select(f => new ExportFileItem(f.Name, Path.GetRelativePath(AppFolders.Assets.FullName, f.FullName).Replace('\\', '/'),
                        f.FullName, f.Length, f.LastWriteTime)).ToArray();
                vm.Files.Show(exports);
                vm.Files.SelectedFile = vm.Files.ExportFiles.FirstOrDefault();
            }
            foreach (var language in new[] { EAppLanguage.English, EAppLanguage.French })
            {
                UiLanguage.Apply(language);
                foreach (var (w, h) in new[] { (1180, 720), (1520, 900) })
                foreach (var page in pages)
                {
                    vm.ActivePage = page;
                    root.Measure(new Size(w, h));
                    root.Arrange(new Rect(0, 0, w, h));
                    root.UpdateLayout();
                    var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap(w, h, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
                    bmp.Render(root);
                    var png = new System.Windows.Media.Imaging.PngBitmapEncoder();
                    png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
                    using var stream = File.Create(Path.Combine(folder, $"P{page}-{language}-{w}.png"));
                    png.Save(stream);
                }
            }
            return;
        }
        foreach (int page in new[] { 6, 0, 7, 8, 5, 3, 4, 2, 1 })
        {
            vm.ActivePage = page;
            root.Measure(new Size(1180, 720));
            root.Arrange(new Rect(0, 0, 1180, 720));
            root.UpdateLayout();
            Check(((TabControl)main.FindName("WorkspaceTabs")).SelectedIndex == page, $"Page {page}");
            if (page == 3)
            {
                var installations = (ItemsControl)((FrameworkElement)main.FindName("BlenderView")).FindName("BlenderCards");
                Check(installations.Items.Count == 2 && installations.ActualWidth > 500,
                    "Blender installation cards at minimum window size");
                if (args.Contains("--blender-preview"))
                {
                    var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap(1180, 720, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
                    bmp.Render(root);
                    var png = new System.Windows.Media.Imaging.PngBitmapEncoder();
                    png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
                    using var stream = File.Create(Path.Combine(Path.GetTempPath(), "VP-Blender-check.png"));
                    png.Save(stream);
                }
            }
        }
        ((ComboBox)((FrameworkElement)main.FindName("QueueView")).FindName("Preset")).SelectedIndex = 1;
        Check(vm.Queue.Options.Draft && vm.Queue.Options.Texture == 1024, "Lightweight preset");
        var snapshot = new SceneItem("Map:sample", null, ECharacterPerspective.FirstPerson, vm.Queue.Options);
        ((ComboBox)((FrameworkElement)main.FindName("QueueView")).FindName("Preset")).SelectedIndex = 2;
        Check(snapshot.Options.Draft && vm.Queue.Options.Parts.HasFlag(EMapParts.Background), "Preset isolation");
        Check(JsonConvert.DeserializeObject<SceneItem>(JsonConvert.SerializeObject(snapshot)) == snapshot, "Recipe round trip");
        var source = new CUE4Parse.UE4.Assets.Exports.UObject { Name = "Fixture" };
        var texture = new CUE4Parse.UE4.Assets.Exports.Texture.UTexture2D { Name = "Icon" };
        var asset = new AssetSelectorItem(vm, source, source, source, texture);
        vm.CurrentAsset = asset;
        var direct = vm.Snapshot(asset);
        direct.Finished = true;
        vm.Queue.Send(direct);
        Check(vm.Queue.Jobs.Count == 0 && !vm.Queue.QueueRunning, "Direct exports stay out of the queue");
        vm.QueueSelection();
        var queued = vm.Queue.Jobs.Single();
        Check(!vm.Queue.QueueRunning && queued.State == JobState.Waiting, "Adding does not start the queue");
        var reportZip = Path.Combine(Path.GetTempPath(), "vp-report-check.zip");
        // A fresh machine (CI) has no logs or settings yet: add fixtures only where files are missing.
        var logsFolder = Directory.CreateDirectory(Path.Combine(AppFolders.Data.FullName, "Logs"));
        var fixtures = new List<string>();
        if (!logsFolder.EnumerateFiles("*.log").Any()) fixtures.Add(Path.Combine(logsFolder.FullName, "vp-report-check.log"));
        if (!File.Exists(AppSettings.FilePath.FullName)) fixtures.Add(AppSettings.FilePath.FullName);
        foreach (var fixture in fixtures) File.WriteAllText(fixture, fixture.EndsWith(".json") ? "{}" : "fixture");
        var diagnosticsPage = (FrameworkElement)main.FindName("DiagnosticsView");
        ((Task)typeof(ValorantPorting.Features.Diagnostics.DiagnosticsPage).GetMethod("WriteReport", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(diagnosticsPage, [reportZip])!).GetAwaiter().GetResult();
        fixtures.ForEach(File.Delete);
        using (var zip = System.IO.Compression.ZipFile.OpenRead(reportZip))
        {
            var names = zip.Entries.Select(e => e.FullName).ToArray();
            var report = new StreamReader(zip.GetEntry("report.txt")!.Open()).ReadToEnd();
            Check(names.Contains("activity.txt") && names.Contains("AppSettings.json") && names.Any(n => n.StartsWith("logs/"))
                && report.Contains("[Machine]") && report.Contains(queued.Name), "Bug report zip holds logs, settings and queue");
        }
        vm.CurrentAsset = null;
        vm.Queue.Options = new();
        Check(queued.Asset == asset && queued.Recipe.Options.Parts.HasFlag(EMapParts.Background), "Selection isolated before connection");
        vm.Queue.CancelJobCommand.Execute(queued);
        Check(queued.State == JobState.Cancelled && vm.Queue.Jobs.Count == 1, "Cancel pending job");
        vm.CurrentAsset = asset;
        vm.QueueSelection();
        vm.CurrentAsset = null;
        vm.Queue.ClearJobsCommand.Execute(null);
        Check(!vm.Queue.IsBusy && vm.Queue.Jobs.Count == 0, "Clear empties the whole queue, waiting jobs included");
        var index = Enumerable.Range(1, 1205).Select(i => new ExportFileItem(i % 2 == 0 ? $"{i}.png" : $"{i}.psk",
            $"ShooterGame/Content/folder/{i}" + (i % 2 == 0 ? ".png" : ".psk"), "", i, DateTime.Now)).ToArray();
        vm.Files.Show(index);
        vm.Files.FileFilter = "folder/";
        Check(vm.Files.ExportFiles.Count == 1205, "Every file listed without paging");
        vm.Files.FileKind = FileKind.Texture;
        Check(vm.Files.ExportFiles.Count == 602 && vm.Files.ExportFiles.All(f => f.Kind == FileKind.Texture), "Kind filter");
        vm.Files.FileKind = FileKind.All;
        vm.Files.FileFilter = "1205";
        Check(vm.Files.ExportFiles.Single().Name == "1205.psk" && index[0].Location == "folder", "File search");
        var file = Path.GetTempFileName();
        try
        {
            using (var writer = new BinaryWriter(File.Create(file)))
            {
                void Header(string name, int size, int count)
                {
                    writer.Write(Encoding.ASCII.GetBytes(name.PadRight(20, '\0')));
                    writer.Write(0); writer.Write(size); writer.Write(count);
                }
                Header("PNTS0000", 12, 3);
                foreach (var p in new float[] { 0, 0, 0, 1, 0, 0, 0, 0, 1 }) writer.Write(p);
                Header("VTXW0000", 16, 3);
                for (int i = 0; i < 3; i++) { writer.Write(i); writer.Write(0f); writer.Write(0f); writer.Write(0); }
                Header("FACE0000", 12, 1);
                foreach (var i in new ushort[] { 0, 1, 2, 0, 0, 0 }) writer.Write(i);
            }
            var reader = typeof(StudioPage).GetMethod("ReadMesh", BindingFlags.Static | BindingFlags.NonPublic)!;
            var mesh = (MeshGeometry3D)reader.Invoke(null, new object[] { file })!;
            Check(mesh.IsFrozen && mesh.TriangleIndices.Count == 3, "Mesh preview");
            File.WriteAllText(file, "broken");
            try { reader.Invoke(null, new object[] { file }); throw new Exception("Invalid mesh accepted"); }
            catch (TargetInvocationException ex) when (ex.InnerException is IOException or InvalidDataException)
            { Check(true, "Corrupt mesh rejected"); }
        }
        finally { File.Delete(file); }
    }
}
