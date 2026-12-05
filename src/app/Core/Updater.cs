using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Obhod.Core;

public sealed record ReleaseInfo(string Version, string? AssetUrl, string? PageUrl, string? Digest = null);

public static class Updater
{
    public const string ZapretRepo = "Flowseal/zapret-discord-youtube";
    public const string TgRepo = "Flowseal/tg-ws-proxy";

    private static readonly HttpClient Http = CreateHttp();

    private static HttpClient CreateHttp()
    {
        var h = new SocketsHttpHandler
        {
            ConnectTimeout = TimeSpan.FromSeconds(8),
            UseProxy = false, // системный прокси может указывать на выключенный vpn
            AutomaticDecompression = System.Net.DecompressionMethods.All,
        };
        var c = new HttpClient(h) { Timeout = TimeSpan.FromMinutes(5) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("obhod/1.0");
        c.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return c;
    }

    private static async Task<T> Retry<T>(Func<Task<T>> f, int tries = 3)
    {
        for (int i = 1; ; i++)
        {
            try { return await f(); }
            catch when (i < tries) { await Task.Delay(800 * i); }
        }
    }

    private static async Task<ReleaseInfo?> LatestFromApi(string repo, Func<string, bool> assetFilter, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(15));
        var json = await Http.GetStringAsync($"https://api.github.com/repos/{repo}/releases/latest", cts.Token);
        using var doc = JsonDocument.Parse(json);
        var r = doc.RootElement;
        var tag = r.GetProperty("tag_name").GetString() ?? "";
        string? asset = null, digest = null;
        if (r.TryGetProperty("assets", out var assets))
            foreach (var a in assets.EnumerateArray())
            {
                var name = a.GetProperty("name").GetString() ?? "";
                if (assetFilter(name))
                {
                    asset = a.GetProperty("browser_download_url").GetString();
                    digest = a.TryGetProperty("digest", out var d) ? d.GetString() : null;
                    break;
                }
            }
        var page = r.TryGetProperty("html_url", out var hu) ? hu.GetString() : null;
        return new ReleaseInfo(tag.TrimStart('v', 'V'), asset, page, digest);
    }

    public static async Task<ReleaseInfo?> LatestZapretAsync(CancellationToken ct = default)
    {
        try
        {
            var release = await LatestFromApi(ZapretRepo,
                n => n.StartsWith("zapret-discord-youtube-", StringComparison.OrdinalIgnoreCase)
                  && n.EndsWith(".zip", StringComparison.OrdinalIgnoreCase), ct);
            if (release is { AssetUrl: not null, Digest: not null } && IsZapret2(release.Version))
                return release;
            Log.Write("github не вернул проверяемую версию запрета 2.0. используется закреплённый комплект.");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { Log.Write("не удалось проверить версию запрета 2.0: " + ex.Message); }
        return InitialZapret2;
    }

    private const string TgWindowsAsset = "TgWsProxy_windows.exe";
    private static readonly ReleaseInfo InitialTg = new("1.12.0",
        $"https://github.com/{TgRepo}/releases/download/v1.12.0/{TgWindowsAsset}",
        $"https://github.com/{TgRepo}/releases/tag/v1.12.0",
        "sha256:859575ced24c65fadfa189bef8c75611f3f0a149633e553320434625fa84d67a");

    public static async Task<ReleaseInfo?> LatestTgAsync(CancellationToken ct = default)
    {
        try
        {
            var rel = await LatestFromApi(TgRepo, n => n.Equals(TgWindowsAsset, StringComparison.Ordinal), ct);
            if (rel is { AssetUrl: not null, Digest: not null } &&
                IsExpectedTgAsset(rel)) return rel;
            Log.Write("в релизе tgwsproxy нет проверяемой сборки для windows x64.");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { Log.Write("не удалось узнать версию tgwsproxy: " + ex.Message); }
        return null;
    }

    public static async Task<ReleaseInfo> GetTgInstallReleaseAsync(CancellationToken ct) =>
        await LatestTgAsync(ct) ?? InitialTg;

    private static bool IsExpectedTgAsset(ReleaseInfo rel) =>
        Version.TryParse(rel.Version, out _) &&
        string.Equals(rel.AssetUrl, $"https://github.com/{TgRepo}/releases/download/v{rel.Version}/{TgWindowsAsset}", StringComparison.Ordinal) &&
        rel.Digest is { Length: 71 } digest && digest.StartsWith("sha256:", StringComparison.Ordinal) &&
        digest[7..].All(Uri.IsHexDigit);

    public static bool IsNewer(string? remote, string? local)
    {
        if (string.IsNullOrWhiteSpace(remote)) return false;
        if (string.IsNullOrWhiteSpace(local)) return true;
        static Version? P(string s)
        {
            var clean = new string(s.TakeWhile(ch => char.IsDigit(ch) || ch == '.').ToArray());
            if (!clean.Contains('.')) clean += ".0";
            return Version.TryParse(clean, out var v) ? v : null;
        }
        var r = P(remote); var l = P(local);
        if (r != null && l != null) return r > l;
        return !string.Equals(remote, local, StringComparison.OrdinalIgnoreCase);
    }

    private static async Task Download(string url, string dest, IProgress<double>? progress, CancellationToken ct)
    {
        using var resp = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        resp.EnsureSuccessStatusCode();
        var total = resp.Content.Headers.ContentLength ?? -1;
        await using var src = await resp.Content.ReadAsStreamAsync(ct);
        await using (var dst = File.Create(dest))
        {
            var buf = new byte[81920];
            long done = 0; int n;
            while ((n = await src.ReadAsync(buf, ct)) > 0)
            {
                await dst.WriteAsync(buf.AsMemory(0, n), ct);
                done += n;
                if (total > 0) progress?.Report((double)done / total);
            }
        }
        if (new FileInfo(dest).Length < 1024) throw new IOException("скачанный файл подозрительно мал.");
    }

    // Versions used on initial installation; subsequent updates are offered from the latest GitHub release.
    public static ReleaseInfo InitialZapret2 { get; } = FlowsealPackage("2.0.0",
        "d684dd566ff286a4c4fc5615e06455058859f01e98142e2853468a9509ac3d70");
    private static ReleaseInfo FlowsealPackage(string version, string digest) => new(version,
        $"https://github.com/{ZapretRepo}/releases/download/{version}/zapret-discord-youtube-{version}.zip",
        $"https://github.com/{ZapretRepo}/releases/tag/{version}", "sha256:" + digest);

    public static bool IsZapret2(string? version) => Version.TryParse(version, out var v) && v.Major >= 2;

    public static async Task InstallZapretAsync(ReleaseInfo rel, IProgress<double>? progress, CancellationToken ct)
    {
        if (rel.AssetUrl == null) throw new InvalidOperationException("в релизе нет zip-архива.");
        Paths.Ensure();
        var modern = IsZapret2(rel.Version);
        var target = modern ? Paths.Zapret2Dir : Paths.ZapretDir;
        var staging = Path.Combine(Paths.TempDir, "zapret-" + Guid.NewGuid().ToString("N"));
        var zip = Path.Combine(staging, "package.zip");
        Directory.CreateDirectory(staging);
        try
        {
            await Retry(async () => { await Download(rel.AssetUrl, zip, progress, ct); return true; });
            await ZapretPackage.InstallAsync(zip, Path.Combine(staging, "unpack"), target, Paths.ZapretDir, modern,
                rel.Digest, async () =>
                {
                    await ZapretEngine.StopAsync();
                    if (ZapretEngine.IsRunning)
                        throw new InvalidOperationException("сначала остановите внешний winws или winws2.");
                }, ct);
            Log.Write($"запрет обновлён до {rel.Version}");
        }
        finally { TryDelete(staging); }
    }

    public static async Task InstallTgAsync(ReleaseInfo rel, IProgress<double>? progress, CancellationToken ct)
    {
        if (!IsExpectedTgAsset(rel)) throw new InvalidDataException("в релизе нет проверенной сборки прокси для windows x64.");
        Paths.Ensure();
        Directory.CreateDirectory(Paths.TgDir);
        // Keep the installed version intact until the new executable is fully verified.
        var tmp = Path.Combine(Paths.TempDir, $"tg-{Guid.NewGuid():N}.download");
        try
        {
            await Download(rel.AssetUrl!, tmp, progress, ct);
            byte[] hash;
            await using (var file = File.OpenRead(tmp))
                hash = await SHA256.HashDataAsync(file, ct);
            if (!CryptographicOperations.FixedTimeEquals(hash, Convert.FromHexString(rel.Digest![7..])))
                throw new InvalidDataException("контрольная сумма telegram-прокси не совпала.");

            ct.ThrowIfCancellationRequested();
            bool wasRunning = TgProxy.IsRunning;
            if (wasRunning) await TgProxy.StopAsync();
            try { File.Move(tmp, Paths.TgExe, overwrite: true); }
            catch
            {
                if (wasRunning && TgProxy.IsInstalled) await TgProxy.StartAsync();
                throw;
            }
            try { File.WriteAllText(Path.Combine(Paths.TgDir, "version.txt"), rel.Version); } catch { }
            Log.Write($"tgwsproxy обновлён до {rel.Version}");
            if (wasRunning && await TgProxy.StartAsync() is string error)
                throw new InvalidOperationException(error);
        }
        finally { TryDeleteFile(tmp); }
    }

    private static void TryDelete(string dir) { try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { } }
    private static void TryDeleteFile(string f) { try { if (File.Exists(f)) File.Delete(f); } catch { } }

    // ---------- Первый запуск: берём уже скачанные копии, исходные папки не меняем ----------

    public static bool ImportLocalZapret()
    {
        if (File.Exists(Paths.Winws)) return true;
        foreach (var src in ZapretCandidates())
        {
            try
            {
                CopyDir(src, Paths.ZapretDir);
                Log.Write($"скопирован запрет из {src}");
                return true;
            }
            catch (Exception ex) { Log.Write($"не удалось скопировать {src}: {ex.Message}"); }
        }
        return false;
    }

    public static bool ImportLocalTg(AppSettings s)
    {
        if (TgProxy.IsInstalled) return true;
        foreach (var f in TgCandidates())
        {
            try
            {
                Directory.CreateDirectory(Paths.TgDir);
                File.Copy(f, Paths.TgExe, true);
                s.TgVersion ??= TgProxy.VersionFromLog();
                Log.Write($"скопирован tgwsproxy из {f}");
                return true;
            }
            catch (Exception ex) { Log.Write($"не удалось скопировать {f}: {ex.Message}"); }
        }
        return false;
    }

    private static IEnumerable<string> SearchRoots()
    {
        var list = new List<string>
        {
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"),
            AppContext.BaseDirectory,
        };
        var parent = Directory.GetParent(AppContext.BaseDirectory.TrimEnd('\\'));
        for (int i = 0; i < 5 && parent != null; i++, parent = parent.Parent) list.Add(parent.FullName);
        return list.Where(Directory.Exists).Distinct(StringComparer.OrdinalIgnoreCase);
    }

    private static IEnumerable<string> ZapretCandidates()
    {
        foreach (var root in SearchRoots())
        {
            IEnumerable<string> dirs;
            try { dirs = Directory.GetDirectories(root, "*zapret*"); } catch { continue; }
            foreach (var d in dirs.OrderByDescending(x => x))
                if (File.Exists(Path.Combine(d, "bin", "winws.exe")) && File.Exists(Path.Combine(d, "service.bat")))
                    yield return d;
        }
    }

    private static IEnumerable<string> TgCandidates()
    {
        foreach (var root in SearchRoots())
        {
            IEnumerable<string> files;
            try { files = Directory.GetFiles(root, "TgWsProxy*.exe"); } catch { continue; }
            foreach (var f in files) yield return f;
        }
        // уже запущенный экземпляр
        foreach (var p in Process.GetProcessesByName("TgWsProxy_windows"))
        {
            string? path = null;
            try { path = p.MainModule?.FileName; } catch { }
            p.Dispose();
            if (path != null) yield return path;
        }
    }

    private static void CopyDir(string src, string dst)
    {
        foreach (var dir in Directory.GetDirectories(src, "*", SearchOption.AllDirectories))
        {
            if (dir.Contains("test results", StringComparison.OrdinalIgnoreCase)) continue;
            Directory.CreateDirectory(Path.Combine(dst, Path.GetRelativePath(src, dir)));
        }
        Directory.CreateDirectory(dst);
        foreach (var file in Directory.GetFiles(src, "*", SearchOption.AllDirectories))
        {
            if (file.Contains("test results", StringComparison.OrdinalIgnoreCase)) continue;
            var target = Path.Combine(dst, Path.GetRelativePath(src, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, true);
        }
    }

    // ---------- Автозапуск с Windows (через планировщик, чтобы стартовать с правами администратора) ----------

    public static bool SetAutostart(bool on)
    {
        try
        {
            var exe = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "obhod.exe");
            var args = on
                ? $"/create /f /tn \"obhod\" /sc onlogon /rl highest /delay 0000:10 /tr \"\\\"{exe}\\\" --tray\""
                : "/delete /f /tn \"obhod\"";
            using var p = Process.Start(new ProcessStartInfo("schtasks.exe", args) { CreateNoWindow = true, UseShellExecute = false })!;
            p.WaitForExit(8000);
            return p.ExitCode == 0;
        }
        catch (Exception ex) { Log.Write("автозапуск: " + ex.Message); return false; }
    }

    public static bool IsAutostartOn()
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo("schtasks.exe", "/query /tn \"obhod\"")
            { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true })!;
            p.WaitForExit(5000);
            return p.ExitCode == 0;
        }
        catch { return false; }
    }
}
