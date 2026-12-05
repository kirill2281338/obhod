using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Obhod.Core;

internal static class AppUpdater
{
    internal const string Repository = "kirill2281338/obhod";
    private const string AssetName = "obhod-setup.exe";
    private const long MaximumSize = 100L * 1024 * 1024;
    private static readonly HttpClient Http = CreateClient();

    internal sealed record Release(Version Version, Uri? Download, long Size, string? Digest);

    private static HttpClient CreateClient()
    {
        var client = new HttpClient(new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            ConnectTimeout = TimeSpan.FromSeconds(8)
        }) { MaxResponseContentBufferSize = 1024 * 1024 };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("obhod-updater/1.2");
        return client;
    }

    internal static async Task<Release> LatestAsync(CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(15));
        var json = await Http.GetByteArrayAsync($"https://api.github.com/repos/{Repository}/releases/latest", limit.Token).ConfigureAwait(false);
        return ReadRelease(json);
    }

    internal static Release ReadRelease(byte[] json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var tag = root.GetProperty("tag_name").GetString();
        if (root.GetProperty("draft").ValueKind != JsonValueKind.False ||
            root.GetProperty("prerelease").ValueKind != JsonValueKind.False ||
            tag == null || !Regex.IsMatch(tag, @"\Av[0-9]+\.[0-9]+\.[0-9]+\z") ||
            !Version.TryParse(tag.Substring(1), out var version))
            throw new InvalidDataException("на github нет подходящего стабильного релиза.");

        foreach (var asset in root.GetProperty("assets").EnumerateArray())
        {
            if (asset.GetProperty("name").GetString() != AssetName) continue;
            if (asset.TryGetProperty("size", out var sz) && sz.TryGetInt64(out long size) && size is > 0 and <= MaximumSize &&
                asset.TryGetProperty("digest", out var d) && d.ValueKind == JsonValueKind.String &&
                d.GetString() is string hash && Regex.IsMatch(hash, @"\Asha256:[a-fA-F0-9]{64}\z"))
                return new(version, new Uri($"https://github.com/{Repository}/releases/download/{tag}/{AssetName}"), size, hash.Substring(7));
            break;
        }
        // Still display the release number if the publisher has not uploaded a verifiable installer.
        return new(version, null, 0, null);
    }

    private static async Task<HttpResponseMessage> OpenAssetAsync(Uri url, CancellationToken ct)
    {
        for (int i = 0; i < 5; i++)
        {
            var response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.OK) return response;
            using (response)
            {
                if ((int)response.StatusCode is not (301 or 302 or 303 or 307 or 308) ||
                    response.Headers.Location is not Uri location || !Uri.TryCreate(url, location, out var next) ||
                    !IsTrustedRedirect(next))
                    throw new HttpRequestException($"github не вернул установщик (HTTP {(int)response.StatusCode}).");
                url = next;
            }
        }
        throw new HttpRequestException("слишком много перенаправлений github.");
    }

    internal static bool IsTrustedRedirect(Uri uri) => uri.Scheme == "https" && uri.IsDefaultPort && uri.UserInfo.Length == 0 &&
        uri.Host is "github.com" or "release-assets.githubusercontent.com" or "objects.githubusercontent.com" or "github-releases.githubusercontent.com";

    internal static async Task CopyVerifiedAsync(Stream source, Stream destination, long size, string digest,
        IProgress<double>? progress, CancellationToken ct)
    {
        if (size is <= 0 or > MaximumSize) throw new InvalidDataException("неверный размер установщика.");
        var buf = new byte[81920];
        long received = 0;
        int read;
        while ((read = await source.ReadAsync(buf.AsMemory(), ct).ConfigureAwait(false)) > 0)
        {
            received += read;
            if (received > size) throw new InvalidDataException("размер установщика превышает заявленный.");
            await destination.WriteAsync(buf.AsMemory(0, read), ct).ConfigureAwait(false);
            progress?.Report((double)received / size);
        }
        if (received != size) throw new InvalidDataException("установщик загружен не полностью.");
        await destination.FlushAsync(ct).ConfigureAwait(false);
        destination.Position = 0;
        var actual = await SHA256.HashDataAsync(destination, ct).ConfigureAwait(false);
        if (!CryptographicOperations.FixedTimeEquals(actual, Convert.FromHexString(digest)))
            throw new InvalidDataException("SHA-256 установщика не совпадает. запуск отменён.");
    }

    internal static async Task<(Process Process, string Path)> LaunchVerifiedAsync(Release release, IProgress<double> progress, CancellationToken ct)
    {
        if (release.Download == null || release.Digest == null) throw new InvalidDataException("нет проверенного установщика.");
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromMinutes(5));
        using var response = await OpenAssetAsync(release.Download, limit.Token).ConfigureAwait(false);
        if (response.Content.Headers.ContentLength is long length && length != release.Size)
            throw new InvalidDataException("размер установщика не совпадает с данными github.");

        // Do not execute elevated code from %TEMP% or a user-selected writable folder.
        string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        if (!Path.IsPathFullyQualified(programFiles)) throw new IOException("не найдена папка Program Files.");
        var dir = Directory.CreateDirectory(Path.Combine(programFiles, "obhod", ".app-updates"));
        foreach (var old in dir.EnumerateFiles("*.exe").Where(f => Guid.TryParseExact(Path.GetFileNameWithoutExtension(f.Name), "N", out _)))
            TryDelete(old.FullName); // a live installer is locked, and is never reused
        string path = Path.Combine(dir.FullName, Guid.NewGuid().ToString("N") + ".exe");
        try
        {
            await using var source = await response.Content.ReadAsStreamAsync(limit.Token).ConfigureAwait(false);
            using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 81920, true))
                await CopyVerifiedAsync(source, file, release.Size, release.Digest, progress, limit.Token).ConfigureAwait(false);
            using var guard = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            limit.Token.ThrowIfCancellationRequested();
            var process = Process.Start(new ProcessStartInfo(path, "/skip-update-check") { UseShellExecute = false, WorkingDirectory = dir.FullName })
                ?? throw new IOException("не удалось запустить установщик.");
            return (process, path);
        }
        catch { TryDelete(path); throw; }
    }

    internal static void TryDelete(string path)
    {
        try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}
