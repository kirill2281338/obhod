using Obhod.Core;

static void Require(bool ok, string description)
{
    if (!ok) throw new InvalidOperationException(description);
}

static async Task ExpectFailure<T>(Func<Task> run, string message) where T : Exception
{
    try { await run(); }
    catch (T) { return; }
    throw new InvalidOperationException(message);
}

var settings = new AppSettings { GameFilter = "tcp" };
var root = Path.Combine(Path.GetTempPath(), "obhod strategy smoke " + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(Path.Combine(root, "utils"));
try
{
    var migrated = AppSettings.Migrate(new AppSettings {
        SelectedStrategy = "DAVL · example",
        ZapretLegacyStrategy = "Hub · example",
        Scores = new() { ["DAVL · example"] = 4, ["kirill2281338 · example"] = 8 },
        NetworkStrategies = new() { ["test-network"] = "Hub · example" }
    });
    Require(migrated.SelectedStrategy == "kirill2281338 · example" &&
        migrated.ZapretLegacyStrategy == "kirill2281338 · example" &&
        migrated.Scores["kirill2281338 · example"] == 8 &&
        migrated.NetworkStrategies["test-network"] == "kirill2281338 · example", "Author rename preserves saved strategy data.");
    var fixture = """
        @echo off
        start "zapret" /min "%BIN%winws2.exe" --wf-tcp-out=443,%GameFilterTCP% %YoutubeWSOptions% ^

        --lua-init=@"%LUA%blobs.lua" ^
        %YoutubeWSProfile% ^
        --name="quoted  text" --lua-desync=fake:blob=google
        echo must-not-be-included
        """;
    Require(StrategyLoader.ParseBat(fixture) is null, "Legacy loader rejects 2.0 commands.");
    var template = StrategyLoader.ParseBat(fixture, zapret2: true);
    Require(template is not null && template.Contains("quoted  text") && !template.Contains("must-not-be-included"),
        "Modern loader preserves quoted spaces and joins across empty continuation lines.");
    var expanded = StrategyLoader.Expand(template!, settings, root);
    Require(expanded.Contains("GooglevideoWS") && expanded.Contains("1024-65535") &&
        expanded.Contains(Path.Combine(root, "lua", "blobs.lua")) && !expanded.Contains('%'), "Modern arguments are expanded.");
    var modeFile = Path.Combine(root, "utils", "youtube_ws.enabled");
    File.WriteAllText(modeFile, "mode=disabled\n");
    Require(!StrategyLoader.Expand(template!, settings, root).Contains("GooglevideoWS"), "Disabled YouTube WS is respected.");
    File.WriteAllText(modeFile, "mode=ws-fake\n");
    Require(StrategyLoader.Expand(template!, settings, root).Contains("--blob=gz:0x00000000"), "WS Fake option is forwarded.");

    foreach (var inputs in args.Chunk(2))
    {
        Require(inputs.Length == 2, "Pass pairs of [major] [unpacked Flowseal package directory].");
        bool modern = inputs[0] == "2";
        var files = Directory.GetFiles(inputs[1], "general*.bat");
        var strategies = StrategyLoader.Load(inputs[1], modern);
        Require(files.Length > 0 && strategies.Count(s => !s.IsHub) == files.Length,
            $"Every shipped BAT is loaded ({inputs[1]}).");
        foreach (var strategy in strategies.Where(s => !s.IsHub))
        {
            Require(strategy.IsZapret2 == modern, $"{strategy.Name} engine selection.");
            var value = StrategyLoader.Expand(strategy.ArgsTemplate, settings, inputs[1]);
            Require(!System.Text.RegularExpressions.Regex.IsMatch(value, @"%[A-Za-z][A-Za-z0-9_]*%"), $"{strategy.Name}: unexpanded BAT variable.");
            Require(value.Contains(modern ? "--lua-desync=" : "--dpi-desync="), $"{strategy.Name}: truncated BAT.");
        }
        Console.WriteLine($"{inputs[0]}.x: {files.Length} shipped BAT strategies parsed and expanded");
    }
    await TestPackageAsync(root);
    Console.WriteLine("Zapret strategy smoke checks passed.");
}
finally { Directory.Delete(root, true); }

static async Task TestPackageAsync(string root)
{
    var legacy = Path.Combine(root, "legacy");
    var target = Path.Combine(root, "modern");
    var marker = "lists/list-general-user.txt";
    var repo = Path.Combine(root, "archive-source");
    Directory.CreateDirectory(Path.Combine(legacy, "lists"));
    File.WriteAllText(Path.Combine(legacy, marker), "user-added.example");
    Directory.CreateDirectory(Path.Combine(repo, "package", "bin"));
    Directory.CreateDirectory(Path.Combine(repo, "package", "lua"));
    var files = new[]
    {
        "bin/winws2.exe", "bin/WinDivert.dll", "bin/WinDivert64.sys", "bin/cygwin1.dll",
        "lua/blobs.lua", "lua/zapret-lib.lua", "lua/zapret-antidpi.lua",
        "lua/wssize-compensate.lua", "lua/wssize-retry.lua", "service.bat",
    };
    foreach (var f in files) File.WriteAllText(Path.Combine(repo, "package", f), "synthetic");
    File.WriteAllText(Path.Combine(repo, "package", "general.bat"), "start \"zapret\" /min \"%BIN%winws2.exe\" --wf-tcp-out=443");
    var zip = Path.Combine(root, "valid.zip");
    System.IO.Compression.ZipFile.CreateFromDirectory(repo, zip);
    static string Digest(string f) => "sha256:" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(f)));

    var stopped = 0;
    async Task Apply(string file, string? digest) => await ZapretPackage.InstallAsync(file,
        Path.Combine(root, Guid.NewGuid().ToString("N")), target, legacy, true, digest,
        () => { stopped++; return Task.CompletedTask; }, CancellationToken.None);

    await ExpectFailure<InvalidDataException>(() => Apply(zip, "sha256:wrong"), "Bad SHA-256 was accepted.");
    await ExpectFailure<InvalidDataException>(() => Apply(zip, null), "Missing SHA-256 was accepted.");
    var corrupt = Path.Combine(root, "broken.zip");
    File.WriteAllText(corrupt, "not a zip");
    await ExpectFailure<InvalidDataException>(() => Apply(corrupt, Digest(corrupt)), "Corrupted ZIP was accepted.");
    Require(stopped == 0 && !Directory.Exists(target), "A failed archive must not interrupt the active process.");
    await Apply(zip, Digest(zip));
    Require(stopped == 1 && File.ReadAllText(Path.Combine(target, marker)) == "user-added.example"
        && File.ReadAllText(Path.Combine(legacy, marker)) == "user-added.example", "New 2.0 install preserves and copies legacy preferences.");
    File.WriteAllText(Path.Combine(target, marker), "modern-pref.example");
    await ExpectFailure<IOException>(() =>
    {
        ZapretPackage.Swap(Path.Combine(root, "missing-prepared-package"), target);
        return Task.CompletedTask;
    }, "Missing prepared directory was accepted.");
    Require(File.ReadAllText(Path.Combine(target, marker)) == "modern-pref.example", "Failed directory swap must restore prior install.");

    Directory.Move(target, target + ".old"); // Simulate interruption between the two renames.
    await Apply(zip, Digest(zip));
    Require(stopped == 2 && File.ReadAllText(Path.Combine(target, marker)) == "modern-pref.example"
        && !Directory.Exists(target + ".old"), "Interrupted swap preserves latest preferences.");
    var actualArchive = Environment.GetEnvironmentVariable("OBHOD_FLOWSEAL_2_ZIP");
    var actualDigest = Environment.GetEnvironmentVariable("OBHOD_FLOWSEAL_2_SHA256");
    if (actualArchive is not null && actualDigest is not null)
    {
        await Apply(actualArchive, "sha256:" + actualDigest);
        Require(File.Exists(Path.Combine(target, "bin", "winws2.exe")) &&
            StrategyLoader.Load(target, true).Count >= 24 &&
            File.ReadAllText(Path.Combine(target, marker)) == "modern-pref.example",
            "The release ZIP must install with its strategies and preserve user preferences.");
        Console.WriteLine("Official Flowseal 2.0 release archive validated and staged.");
    }
    Console.WriteLine("Package checks passed: hash, corrupt ZIP, preferences, failed swap, interrupted-update recovery.");
}

namespace Obhod.Core
{
    public sealed class VpnSettings { }
}
