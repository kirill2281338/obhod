using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace Obhod.Core;

internal static class ZapretPackage
{
    private static readonly string[] UserFiles =
    {
        "lists/list-general-user.txt", "lists/list-exclude-user.txt", "lists/ipset-exclude-user.txt",
        "utils/game_filter.enabled", "utils/check_updates.enabled", "utils/youtube_ws.enabled",
    };

    internal static async Task InstallAsync(string zip, string unpack, string target, string legacy, bool modern,
        string? digest, Func<Task> stop, CancellationToken ct)
    {
        if (digest is not null)
        {
            await using var stream = File.OpenRead(zip);
            var hash = "sha256:" + Convert.ToHexString(await SHA256.HashDataAsync(stream, ct));
            if (!hash.Equals(digest, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("контрольная сумма архива запрета не совпала.");
        }
        else if (modern)
            throw new InvalidDataException("для архива запрета 2.0 нет контрольной суммы GitHub.");

        ct.ThrowIfCancellationRequested();
        await Task.Run(() => ZipFile.ExtractToDirectory(zip, unpack), ct);
        var exe = modern ? "winws2.exe" : "winws.exe";
        var root = FindRoot(unpack, exe)
            ?? throw new InvalidDataException($"в пакете Flowseal не найден bin/{exe}.");
        if (modern && !StrategyLoader.Load(root, zapret2: true).Any())
            throw new InvalidDataException("в пакете Flowseal 2.0 не найдены стратегии.");
        if (modern)
            foreach (var required in new[] { "lua/blobs.lua", "lua/zapret-lib.lua", "lua/zapret-antidpi.lua",
                "lua/wssize-compensate.lua", "lua/wssize-retry.lua", "bin/WinDivert.dll", "bin/WinDivert64.sys", "bin/cygwin1.dll" })
                if (!File.Exists(Path.Combine(root, required)))
                    throw new InvalidDataException($"в пакете Flowseal 2.0 отсутствует {required}.");

        var savedTarget = target + ".old";
        var source = Directory.Exists(target) ? target : Directory.Exists(savedTarget) ? savedTarget : legacy;
        foreach (var f in UserFiles) CopyPreference(source, root, f);

        ct.ThrowIfCancellationRequested();
        await stop();
        ct.ThrowIfCancellationRequested();
        Swap(root, target);
    }

    private static string? FindRoot(string dir, string exe)
    {
        if (File.Exists(Path.Combine(dir, "bin", exe)) && File.Exists(Path.Combine(dir, "service.bat"))) return dir;
        foreach (var d in Directory.EnumerateDirectories(dir))
        {
            var root = FindRoot(d, exe);
            if (root != null) return root;
        }
        return null;
    }

    private static void CopyPreference(string source, string destination, string relative)
    {
        var from = Path.Combine(source, relative);
        if (!File.Exists(from)) return;
        var to = Path.Combine(destination, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
        File.Copy(from, to, overwrite: true);
    }

    internal static void Swap(string prepared, string target)
    {
        var backup = target + ".old";
        if (!Directory.Exists(target) && Directory.Exists(backup)) Directory.Move(backup, target);
        if (Directory.Exists(backup)) Directory.Delete(backup, true);
        if (Directory.Exists(target)) Directory.Move(target, backup);
        try { Directory.Move(prepared, target); }
        catch
        {
            if (Directory.Exists(backup) && !Directory.Exists(target)) Directory.Move(backup, target);
            throw;
        }

        try { if (Directory.Exists(backup)) Directory.Delete(backup, true); }
        catch (Exception ex) { Log.Write("не удалось удалить резервную копию пакета запрета: " + ex.Message); }
    }
}
