using Obhod.Core;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

var data = Encoding.UTF8.GetBytes("example installer bytes");
var sha = Convert.ToHexString(SHA256.HashData(data));
byte[] Release(string tag = "v1.12.0", bool draft = false, bool prerelease = false, long? size = null,
    string name = "obhod-setup.exe", string? digest = null) =>
    JsonSerializer.SerializeToUtf8Bytes(new { tag_name = tag, draft, prerelease, assets = new[] {
        new { name, size = size ?? data.Length, digest = digest ?? ("sha256:" + sha),
            browser_download_url = "https://untrusted.invalid/setup.exe" } } });
int passes = 0;
void Check(bool ok, string detail)
{
    if (!ok) throw new Exception(detail);
    passes++;
}
void InvalidRelease(byte[] json)
{
    try { AppUpdater.ReadRelease(json); } catch (InvalidDataException) { passes++; return; }
    throw new Exception("accepted unstable or malformed tag");
}
var latest = AppUpdater.ReadRelease(Release());
Check(latest.Version > new Version(1, 2, 0), "semantic version comparison");
Check(latest.Download?.AbsoluteUri == "https://github.com/kirill2281338/obhod/releases/download/v1.12.0/obhod-setup.exe", "wrong download source");
Check(AppUpdater.ReadRelease(Release("v1.2.0")).Version == new Version(1, 2, 0), "current release not displayed");
InvalidRelease(Release("v1.2.0-beta")); InvalidRelease(Release("v1.2.0/../x")); InvalidRelease(Release(draft: true)); InvalidRelease(Release(prerelease: true));
foreach (var input in new[] { Release(size: 0), Release(size: 104857601), Release(name: "other.exe"), Release(digest: ""), Release(digest: "sha256:" + sha + "\n") })
{
    var missing = AppUpdater.ReadRelease(input);
    Check(missing.Download == null && missing.Version == latest.Version, "unsafe/missing installer must not hide valid version or enable install");
}
foreach (var url in new[] { "https://evil.invalid/foo", "https://release-assets.githubusercontent.com.evil.invalid/x", "http://github.com/x", "https://github.com:444/x", "https://me@github.com/x" })
    Check(!AppUpdater.IsTrustedRedirect(new(url)), "accepted unexpected redirect " + url);
Check(AppUpdater.IsTrustedRedirect(new("https://release-assets.githubusercontent.com/a?x=y")), "valid asset redirect");
async Task Copy(long size, string digest, bool valid, CancellationToken ct = default)
{
    using var source = new MemoryStream(data);
    using var dest = new MemoryStream();
    try { await AppUpdater.CopyVerifiedAsync(source, dest, size, digest, null, ct); }
    catch (InvalidDataException) when (!valid) { passes++; return; }
    Check(valid && dest.ToArray().SequenceEqual(data), "unverified download accepted");
}
await Copy(data.Length, sha, true);
await Copy(data.Length, new string('0', 64), false);
await Copy(data.Length-1, sha, false);
await Copy(data.Length+1, sha, false);
await Copy(104857601, sha, false);
using (var cts = new CancellationTokenSource())
{
    cts.Cancel();
    try { await Copy(data.Length, sha, false, cts.Token); throw new Exception("cancel ignored"); }
    catch (OperationCanceledException) { passes++; }
}
Console.WriteLine($"{passes} app updater checks passed.");
