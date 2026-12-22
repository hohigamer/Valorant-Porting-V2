using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using ValorantPorting.ViewModels;

namespace ValorantPorting.Services;

/// <summary>Turns the game's Wwise sounds into WAV files. Wwise stores them in its own Vorbis
/// layout, which vgmstream decodes; it is downloaded once, from a pinned release.</summary>
public static class AudioDecoder
{
    private const string Release = "r2168";
    private const string Url = "https://github.com/vgmstream/vgmstream/releases/download/" + Release + "/vgmstream-win64.zip";
    // vgmstream-win64.zip of release r2168. Update together with Release.
    private const string Sha256 = "692d45070852a35c1fa42726aa3c9de528e44eec925d37d99b1074256b99a229";
    private const long CacheLimit = 1L << 30;

    private static readonly SemaphoreSlim Install = new(1);
    private static readonly DirectoryInfo Tools = new(Path.Combine(App.DataFolder.FullName, "vgmstream-" + Release));
    private static readonly DirectoryInfo Cache = new(Path.Combine(App.DataFolder.FullName, "Audio"));
    private static string Cli => Path.Combine(Tools.FullName, "vgmstream-cli.exe");
    private static bool _trimmed;

    public static bool IsInstalled => File.Exists(Cli);

    /// <summary>Downloads the decoder on first use; true when it is ready.</summary>
    public static async Task EnsureInstalledAsync(CancellationToken token)
    {
        if (IsInstalled) return;
        await Install.WaitAsync(token);
        try
        {
            if (IsInstalled) return;
            Log.Information("Downloading the audio decoder (vgmstream {Release})", Release);
            using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(2) };
            var archive = await http.GetByteArrayAsync(Url, token);
            // The decoder runs on this PC: only keep the exact release this version was tested with.
            if (Convert.ToHexStringLower(SHA256.HashData(archive)) != Sha256)
                throw new InvalidDataException(AppUtils.LocalizationManager.Get("ErrAudioDecoderHash"));
            var staging = new DirectoryInfo(Tools.FullName + ".tmp");
            if (staging.Exists) staging.Delete(true);
            staging.Create();
            using (var zip = new ZipArchive(new MemoryStream(archive)))
                foreach (var item in zip.Entries.Where(e => e.Name.Length > 0 && !e.FullName.Contains('/') && !e.FullName.Contains('\\')))
                    item.ExtractToFile(Path.Combine(staging.FullName, item.Name), true);
            if (Tools.Exists) Tools.Delete(true);
            staging.MoveTo(Tools.FullName);
        }
        finally { Install.Release(); }
    }

    /// <summary>WAV file of one sound, decoded once and then reused from the data folder.</summary>
    public static async Task<string> DecodeAsync(CUE4ParseViewModel game, AudioSound sound, CancellationToken token)
    {
        Cache.Create();
        var output = Path.Combine(Cache.FullName, $"{sound.MediaId}-{(sound.Language.Length == 0 ? "sfx" : sound.Language)}.wav");
        if (File.Exists(output)) { File.SetLastWriteTimeUtc(output, DateTime.UtcNow); return output; }
        await EnsureInstalledAsync(token);
        var file = sound.File(game) ?? throw new FileNotFoundException(AppUtils.LocalizationManager.Get("ErrAudioMissing"), sound.MediaPath);
        var input = output[..^4] + ".wem";
        var data = await Task.Run(() => file.Read(), token);
        await File.WriteAllBytesAsync(input, data, token);
        try
        {
            using var process = Process.Start(new ProcessStartInfo(Cli)
            {
                // -i plays looping sounds once instead of twice with a fade.
                ArgumentList = { "-i", "-o", output + ".tmp", input },
                CreateNoWindow = true, UseShellExecute = false,
                RedirectStandardOutput = true, RedirectStandardError = true,
                WorkingDirectory = Tools.FullName
            }) ?? throw new InvalidOperationException(AppUtils.LocalizationManager.Get("ErrAudioDecoderStart"));
            var errors = process.StandardError.ReadToEndAsync(token);
            _ = process.StandardOutput.ReadToEndAsync(token);
            try { await process.WaitForExitAsync(token); }
            catch (OperationCanceledException) { try { process.Kill(); } catch { } throw; }
            if (process.ExitCode != 0 || !File.Exists(output + ".tmp"))
                throw new InvalidDataException(AppUtils.LocalizationManager.Format("ErrAudioDecode", (await errors).Trim()).Trim());
            File.Move(output + ".tmp", output, true);
        }
        finally
        {
            File.Delete(input);
            File.Delete(output + ".tmp");
        }
        if (!_trimmed) { _trimmed = true; _ = Task.Run(Trim); }
        return output;
    }

    // Keeps the decoded sounds under the limit, dropping the least recently played first.
    private static void Trim()
    {
        try
        {
            var files = Cache.GetFiles("*.wav").OrderByDescending(f => f.LastWriteTimeUtc).ToArray();
            long total = 0;
            foreach (var file in files)
                if ((total += file.Length) > CacheLimit) file.Delete();
        }
        catch (Exception ex) { Log.Debug(ex, "Could not trim the audio cache"); }
    }

    /// <summary>Peak levels of a 16-bit PCM WAV file, from 0 to 1, for drawing its waveform, and its length.</summary>
    public static (float[] Peaks, TimeSpan Length) Peaks(string path, int count)
    {
        using var reader = new BinaryReader(File.OpenRead(path));
        if (new string(reader.ReadChars(4)) != "RIFF") return (Array.Empty<float>(), TimeSpan.Zero);
        reader.ReadInt32();
        if (new string(reader.ReadChars(4)) != "WAVE") return (Array.Empty<float>(), TimeSpan.Zero);
        int channels = 1, bits = 16, rate = 48000;
        while (reader.BaseStream.Position + 8 <= reader.BaseStream.Length)
        {
            var id = new string(reader.ReadChars(4));
            var size = reader.ReadInt32();
            if (id == "fmt ")
            {
                var start = reader.BaseStream.Position;
                reader.ReadInt16(); channels = Math.Max(1, (int)reader.ReadInt16());
                rate = Math.Max(1, reader.ReadInt32()); reader.ReadInt32(); reader.ReadInt16(); bits = reader.ReadInt16();
                reader.BaseStream.Position = start + size;
            }
            else if (id == "data")
            {
                if (bits != 16) return (Array.Empty<float>(), TimeSpan.Zero);
                var frames = Math.Min(size, reader.BaseStream.Length - reader.BaseStream.Position) / (2 * channels);
                var peaks = new float[count];
                var length = TimeSpan.FromSeconds((double)frames / rate);
                if (frames <= 0) return (peaks, length);
                var buffer = new byte[2 * channels * 4096];
                long frame = 0;
                int read;
                while (frame < frames && (read = reader.Read(buffer, 0, (int)Math.Min(buffer.Length, (frames - frame) * 2 * channels))) > 0)
                {
                    for (var offset = 0; offset + 1 < read; offset += 2 * channels, frame++)
                    {
                        var bin = (int)(frame * count / frames);
                        for (var c = 0; c < channels && offset + 2 * c + 1 < read; c++)
                        {
                            var level = Math.Abs(BitConverter.ToInt16(buffer, offset + 2 * c) / 32768f);
                            if (level > peaks[bin]) peaks[bin] = level;
                        }
                    }
                }
                return (peaks, length);
            }
            else reader.BaseStream.Position += size + (size & 1);
        }
        return (Array.Empty<float>(), TimeSpan.Zero);
    }
}
