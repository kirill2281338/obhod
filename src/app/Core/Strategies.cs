using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Obhod.Core;

public sealed class Strategy
{
    public required string Name { get; init; }
    /// <summary>Аргументы winws в стиле батника: с %BIN%, %LISTS%, %GameFilterTCP%…</summary>
    public required string ArgsTemplate { get; init; }
    public bool IsHub { get; init; }
    public bool IsZapret2 { get; init; }
    public string Display => Name.ToLowerInvariant();
    public override string ToString() => Display;
}

public static class StrategyLoader
{
    /// <summary>Читает все general*/test*.bat из папки запрета и вытаскивает из них параметры winws.</summary>
    public static List<Strategy> Load(string zapretDir, bool zapret2 = false)
    {
        var list = new List<Strategy>();
        if (Directory.Exists(zapretDir))
        {
            foreach (var file in Directory.GetFiles(zapretDir, "*.bat"))
            {
                var name = Path.GetFileNameWithoutExtension(file);
                if (name.StartsWith("service", StringComparison.OrdinalIgnoreCase)) continue;
                try
                {
                    var args = ParseBat(File.ReadAllText(file, Encoding.UTF8), zapret2);
                    if (args != null) list.Add(new Strategy { Name = zapret2 ? $"2.0 · {name}" : name, ArgsTemplate = args, IsZapret2 = zapret2 });
                }
                catch (Exception ex) { Log.Write($"не разобрал {name}: {ex.Message}"); }
            }
        }
        list.Sort((a, b) => NaturalKey(a.Name).CompareTo(NaturalKey(b.Name)));
        if (!zapret2) list.AddRange(HubStrategies.All);
        return list;
    }

    public static Strategy? FindModern(IEnumerable<Strategy> all, string? wanted)
    {
        var modern = all.Where(s => s.IsZapret2).ToList();
        return modern.FirstOrDefault(s => s.Name == wanted || s.Name == "2.0 · " + wanted) ?? modern.FirstOrDefault();
    }

    private static string NaturalKey(string n)
    {
        // general -> 0, general (ALT) -> 1.., test -> 2..; числа дополняются нулями для правильной сортировки
        var group = n.StartsWith("general", StringComparison.OrdinalIgnoreCase) ? (n.Equals("general", StringComparison.OrdinalIgnoreCase) ? "0" : "1") : "2";
        return group + Regex.Replace(n.ToLowerInvariant(), @"\d+", m => m.Value.PadLeft(4, '0'));
    }

    public static string? ParseBat(string text, bool zapret2 = false)
    {
        var exe = zapret2 ? "winws2.exe" : "winws.exe";
        var lines = text.Replace("\r", "").Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            var l = lines[i].TrimStart();
            if (!l.StartsWith("start ", StringComparison.OrdinalIgnoreCase) ||
                l.IndexOf(exe, StringComparison.OrdinalIgnoreCase) < 0) continue;

            var sb = new StringBuilder();
            int j = i;
            while (j < lines.Length)
            {
                var cur = lines[j].TrimEnd();
                // Flowseal uses empty separator lines between continued lines.
                if (j > i && cur.Length == 0) { j++; continue; }
                bool cont = cur.EndsWith("^");
                if (cont) cur = cur[..^1];
                sb.Append(cur).Append(' ');
                if (!cont) break;
                j++;
            }
            var full = sb.ToString();
            var idx = full.IndexOf(exe + "\"", StringComparison.OrdinalIgnoreCase);
            if (idx < 0) return null;
            var args = full[(idx + exe.Length + 1)..].Trim();
            args = Regex.Replace(args, @"\^(.)", "$1"); // экранирование cmd: ^! -> !
            return args.Length > 0 ? args : null;
        }
        return null;
    }

    public static string Expand(string template, AppSettings s, string? root = null)
    {
        var (tcp, udp) = GameFilterPorts(s.GameFilter);
        root ??= Paths.ZapretDir;
        // A trailing separator is followed by a filename in each pack placeholder.
        var expanded = template
            .Replace("%BIN%", Path.Combine(root, "bin") + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            .Replace("%LISTS%", Path.Combine(root, "lists") + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            .Replace("%LUA%", Path.Combine(root, "lua") + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            .Replace("%GameFilterTCP%", tcp, StringComparison.OrdinalIgnoreCase)
            .Replace("%GameFilterUDP%", udp, StringComparison.OrdinalIgnoreCase)
            .Replace("%GameFilter%", tcp != "12" ? tcp : udp, StringComparison.OrdinalIgnoreCase);
        return FlowsealYoutubeWs.Expand(expanded, root);
    }

    /// <summary>Как в service.bat: выключенный фильтр = фиктивный порт 12.</summary>
    public static (string tcp, string udp) GameFilterPorts(string mode) => mode switch
    {
        "all" => ("1024-65535", "1024-65535"),
        "tcp" => ("1024-65535", "12"),
        "udp" => ("12", "1024-65535"),
        _ => ("12", "12"),
    };
}

/// <summary>
/// Дополнительные стратегии Hub: та же структура фильтров, что у general.bat,
/// но другие приёмы обхода для TCP (TLS). Авто-подбор сам проверит, работают ли они у провайдера.
/// </summary>
public static class HubStrategies
{
    private const string Wf = "--wf-tcp=80,443,2053,2083,2087,2096,8443,%GameFilterTCP% --wf-udp=443,19294-19344,50000-50100,%GameFilterUDP% ";
    private const string Lists = "--hostlist=\"%LISTS%list-general.txt\" --hostlist=\"%LISTS%list-general-user.txt\" --hostlist-exclude=\"%LISTS%list-exclude.txt\" --hostlist-exclude=\"%LISTS%list-exclude-user.txt\" --ipset-exclude=\"%LISTS%ipset-exclude.txt\" --ipset-exclude=\"%LISTS%ipset-exclude-user.txt\"";
    private const string IpAll = "--ipset=\"%LISTS%ipset-all.txt\" --hostlist-exclude=\"%LISTS%list-exclude.txt\" --hostlist-exclude=\"%LISTS%list-exclude-user.txt\" --ipset-exclude=\"%LISTS%ipset-exclude.txt\" --ipset-exclude=\"%LISTS%ipset-exclude-user.txt\"";
    private const string Quic = "--dpi-desync=fake --dpi-desync-repeats=6 --dpi-desync-fake-quic=\"%BIN%quic_initial_www_google_com.bin\"";
    private const string GameIp = "--ipset=\"%LISTS%ipset-all.txt\" --ipset-exclude=\"%LISTS%ipset-exclude.txt\" --ipset-exclude=\"%LISTS%ipset-exclude-user.txt\"";

    private static string Build(string tcp, string google) =>
        Wf +
        $"--filter-udp=443 {Lists} {Quic} --new " +
        "--filter-udp=19294-19344,50000-50100 --filter-l7=discord,stun --dpi-desync=fake --dpi-desync-fake-discord=\"%BIN%ACTIVE_DISCORD_UDP.bin\" --dpi-desync-fake-stun=\"%BIN%ACTIVE_DISCORD_UDP.bin\" --dpi-desync-repeats=6 --new " +
        $"--filter-tcp=2053,2083,2087,2096,8443 --hostlist-domains=discord.media {tcp} --new " +
        $"--filter-tcp=443 --hostlist=\"%LISTS%list-google.txt\" --ip-id=zero {google} --new " +
        $"--filter-tcp=80,443 {Lists} {tcp} --new " +
        $"--filter-udp=443 {IpAll} {Quic} --new " +
        $"--filter-tcp=80,443,8443 {IpAll} {tcp} --new " +
        $"--filter-tcp=%GameFilterTCP% {GameIp} {tcp} --dpi-desync-any-protocol=1 --dpi-desync-cutoff=n3 --new " +
        $"--filter-udp=%GameFilterUDP% {GameIp} --dpi-desync=fake --dpi-desync-repeats=12 --dpi-desync-any-protocol=1 --dpi-desync-fake-unknown-udp=\"%BIN%ACTIVE_GAME_UDP.bin\" --dpi-desync-cutoff=n2";

    private const string GoogleSeqovl = "--dpi-desync=multisplit --dpi-desync-split-seqovl=681 --dpi-desync-split-pos=1 --dpi-desync-split-seqovl-pattern=\"%BIN%tls_clienthello_www_google_com.bin\"";

    public static readonly IReadOnlyList<Strategy> All = new[]
    {
        new Strategy
        {
            Name = "kirill2281338 · fake + multisplit (badseq)", IsHub = true,
            ArgsTemplate = Build(
                "--dpi-desync=fake,multisplit --dpi-desync-split-pos=1,sniext+1 --dpi-desync-split-seqovl=1 --dpi-desync-fooling=badseq --dpi-desync-repeats=6 --dpi-desync-fake-tls=\"%BIN%tls_clienthello_www_google_com.bin\" --dpi-desync-fake-tls-mod=rnd,dupsid,sni=www.google.com",
                GoogleSeqovl),
        },
        new Strategy
        {
            Name = "kirill2281338 · fakedsplit midsld (ts)", IsHub = true,
            ArgsTemplate = Build(
                "--dpi-desync=fake,fakedsplit --dpi-desync-split-pos=midsld --dpi-desync-fooling=ts --dpi-desync-repeats=6 --dpi-desync-fakedsplit-pattern=0x00 --dpi-desync-fake-tls=\"%BIN%tls_clienthello_www_google_com.bin\"",
                "--dpi-desync=fake,fakedsplit --dpi-desync-split-pos=midsld --dpi-desync-fooling=ts --dpi-desync-repeats=6 --dpi-desync-fake-tls=\"%BIN%tls_clienthello_www_google_com.bin\""),
        },
        new Strategy
        {
            Name = "kirill2281338 · hostfakesplit (google)", IsHub = true,
            ArgsTemplate = Build(
                "--dpi-desync=hostfakesplit --dpi-desync-hostfakesplit-mod=host=www.google.com,altorder=1 --dpi-desync-fooling=ts --dpi-desync-repeats=4",
                GoogleSeqovl),
        },
        new Strategy
        {
            Name = "kirill2281338 · seqovl 4pda + autottl", IsHub = true,
            ArgsTemplate = Build(
                "--dpi-desync=fake,multisplit --dpi-desync-split-seqovl=568 --dpi-desync-split-pos=1 --dpi-desync-split-seqovl-pattern=\"%BIN%tls_clienthello_4pda_to.bin\" --dpi-desync-autottl=2 --dpi-desync-repeats=4 --dpi-desync-fake-tls=\"%BIN%tls_clienthello_4pda_to.bin\"",
                GoogleSeqovl),
        },
    };
}
