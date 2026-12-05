using System;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace ObhodSetup
{
    internal static class ZapretSetupPackage
    {
        private const string PackageName = "zapret-discord-youtube-2.0.0";
        private const string PackageUrl = "https://github.com/Flowseal/zapret-discord-youtube/releases/download/2.0.0/" + PackageName + ".zip";
        internal const string PackageSha256 = "d684dd566ff286a4c4fc5615e06455058859f01e98142e2853468a9509ac3d70";
        private const long MaximumArchiveBytes = 16L * 1024 * 1024;
        private const long MaximumExtractedBytes = 64L * 1024 * 1024;
        private const int DownloadDeadlineMs = 45_000;
        private static readonly Uri PackageUri = new Uri(PackageUrl);

        private static readonly string[] RequiredFiles =
        {
            "general.bat", "service.bat", "bin/winws2.exe", "bin/WinDivert.dll", "bin/WinDivert64.sys", "bin/cygwin1.dll",
            "lua/blobs.lua", "lua/zapret-lib.lua", "lua/zapret-antidpi.lua", "lua/wssize-compensate.lua", "lua/wssize-retry.lua",
        };
        private static readonly string[] UserFiles =
        {
            "lists/list-general-user.txt", "lists/list-exclude-user.txt", "lists/ipset-exclude-user.txt",
            "utils/game_filter.enabled", "utils/check_updates.enabled", "utils/youtube_ws.enabled",
        };

        internal static void EnsureInstalled(string dataDirectory, Action<string, double> report)
        {
            var target = Path.Combine(dataDirectory, "zapret2");
            Directory.CreateDirectory(dataDirectory);
            RejectReparsePoint(dataDirectory);
            RejectReparsePointIfExists(target);
            if (IsComplete(target))
            {
                report("запрет 2.0 уже установлен, сохраняю текущий комплект…", 0.91);
                return;
            }

            var backup = target + ".old";
            RejectReparsePointIfExists(backup);
            if (!Directory.Exists(target) && IsComplete(backup))
            {
                Directory.Move(backup, target);
                report("восстановил установленный комплект запрета 2.0…", 0.91);
                return;
            }

            var stage = Path.Combine(dataDirectory, ".zapret2-setup-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(stage);
            RejectReparsePoint(stage);
            try
            {
                var ready = Path.Combine(stage, "ready");
                report("скачиваю запрет 2.0 с github…", 0.71);
                var package = DownloadWithDeadline(DownloadDeadlineMs, report);
                report("проверяю и распаковываю запрет 2.0…", 0.88);
                using (var verifiedInput = new MemoryStream(package, writable: false))
                    ExtractVerified(verifiedInput, ready);

                // Recheck after network I/O; another installer might have completed during the wait.
                RejectReparsePointIfExists(target);
                if (IsComplete(target)) return;
                CopyPreferences(ready, target, backup, Path.Combine(dataDirectory, "zapret"));
                string incomplete = null;
                if (Directory.Exists(target))
                {
                    if (IsComplete(target)) return;
                    incomplete = Path.Combine(dataDirectory, "zapret2.incomplete-" + Guid.NewGuid().ToString("N"));
                    Directory.Move(target, incomplete);
                }
                try { Directory.Move(ready, target); }
                catch
                {
                    if (incomplete != null && !Directory.Exists(target)) Directory.Move(incomplete, target);
                    throw;
                }
                report("запрет 2.0 установлен…", 0.92);
            }
            finally
            {
                try { Directory.Delete(stage, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }

        // Some WinHTTP adapters don't interrupt a blocked response-body read immediately on Abort.
        // The installer stops waiting independently; a late worker only owns this bounded memory buffer.
        internal static byte[] DownloadWithDeadline(int milliseconds, Action<string, double> report)
        {
            var deadline = new CancellationTokenSource(milliseconds);
            CancellationToken token = deadline.Token;
            var timer = Task.Delay(milliseconds);
            var download = Task.Run(() =>
            {
                using (var bytes = new MemoryStream())
                {
                    Download(bytes, token, report);
                    return bytes.ToArray();
                }
            });
            try
            {
                if (Task.WhenAny(download, timer).GetAwaiter().GetResult() != download || token.IsCancellationRequested)
                    throw new TimeoutException("истекло время скачивания запрета 2.0.");
                return download.GetAwaiter().GetResult();
            }
            finally
            {
                _ = download.ContinueWith(result =>
                {
                    _ = result.Exception; // Observe a failure if the installer has already continued.
                    deadline.Dispose();
                }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            }
        }

        private static void Download(Stream destination, CancellationToken deadline, Action<string, double> report)
        {
            var location = PackageUri;
            try
            {
                for (int jump = 0; jump <= 4; jump++)
                {
                    if (!IsTrustedLocation(location)) throw new InvalidDataException("неожиданный адрес загрузки запрета 2.0.");
                    deadline.ThrowIfCancellationRequested();
                    var request = Installer.Request(location.AbsoluteUri);
                    request.AllowAutoRedirect = false;
                    request.Timeout = 10_000;
                    request.ReadWriteTimeout = 12_000;
                    using (deadline.Register(request.Abort))
                    using (var response = (HttpWebResponse)request.GetResponse())
                    {
                        if ((int)response.StatusCode is 301 or 302 or 303 or 307 or 308)
                        {
                            if (!Uri.TryCreate(location, response.Headers[HttpResponseHeader.Location], out location))
                                throw new InvalidDataException("некорректное перенаправление при скачивании запрета.");
                            continue;
                        }
                        if (response.StatusCode != HttpStatusCode.OK || response.ContentLength > MaximumArchiveBytes)
                            throw new InvalidDataException("некорректный ответ при скачивании запрета.");

                        using (var source = response.GetResponseStream())
                        {
                            if (source == null) throw new IOException("сервер не прислал архив.");
                            var buffer = new byte[81920];
                            long size = 0, lastReport = 0;
                            int count;
                            while ((count = source.Read(buffer, 0, buffer.Length)) != 0)
                            {
                                deadline.ThrowIfCancellationRequested();
                                size += count;
                                if (size > MaximumArchiveBytes) throw new InvalidDataException("архив запрета слишком большой.");
                                destination.Write(buffer, 0, count);
                                if (size - lastReport < 256 * 1024) continue;
                                lastReport = size;
                                double fraction = response.ContentLength > 0 ? Math.Min(1.0, (double)size / response.ContentLength) : 0;
                                if (!deadline.IsCancellationRequested)
                                    report($"скачиваю запрет 2.0: {size / 1024} кб…", 0.71 + 0.16 * fraction);
                            }
                            deadline.ThrowIfCancellationRequested();
                            if (size == 0 || (response.ContentLength >= 0 && size != response.ContentLength))
                                throw new InvalidDataException("загрузка архива запрета прервалась.");
                        }
                        return;
                    }
                }
                throw new InvalidDataException("слишком много перенаправлений при скачивании запрета.");
            }
            catch (Exception ex) when (deadline.IsCancellationRequested)
            {
                throw new TimeoutException("истекло время скачивания запрета 2.0.", ex);
            }
        }

        internal static bool IsTrustedLocation(Uri uri)
        {
            if (uri == null || !uri.IsAbsoluteUri || uri.Scheme != Uri.UriSchemeHttps || !uri.IsDefaultPort || uri.UserInfo.Length != 0)
                return false;
            return (uri.Host == "github.com" && uri.AbsolutePath == PackageUri.AbsolutePath) ||
                uri.Host == "release-assets.githubusercontent.com" || uri.Host == "objects.githubusercontent.com";
        }

        internal static void ExtractVerified(Stream archive, string ready)
        {
            using (var sha = SHA256.Create())
            {
                string actual = BitConverter.ToString(sha.ComputeHash(archive)).Replace("-", "");
                if (!actual.Equals(PackageSha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("контрольная сумма архива запрета 2.0 не совпала.");
            }
            archive.Position = 0;

            using (var zip = new ZipArchive(archive, ZipArchiveMode.Read, true))
            {
                if (zip.Entries.Count > 1024) throw new InvalidDataException("слишком много записей в архиве запрета.");
                Directory.CreateDirectory(ready);
                RejectReparsePoint(ready);
                string root = Path.GetFullPath(ready).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
                string prefix = PackageName + "/";
                long total = 0;
                foreach (var entry in zip.Entries)
                {
                    string name = entry.FullName;
                    if (!name.StartsWith(prefix, StringComparison.Ordinal) || name.IndexOf('\\') >= 0)
                        throw new InvalidDataException("неожиданная структура архива запрета.");
                    if (name.EndsWith("/", StringComparison.Ordinal)) continue;

                    string[] parts = name.Substring(prefix.Length).Split('/');
                    foreach (string part in parts)
                    {
                        if (part.Length == 0 || part.EndsWith(".", StringComparison.Ordinal) ||
                            part.EndsWith(" ", StringComparison.Ordinal) || part.IndexOf(':') >= 0 ||
                            part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                            throw new InvalidDataException("небезопасный путь в архиве запрета.");
                    }
                    var path = Path.GetFullPath(Path.Combine(root, Path.Combine(parts)));
                    if (!path.StartsWith(root, StringComparison.OrdinalIgnoreCase) || entry.Length > MaximumExtractedBytes - total)
                        throw new InvalidDataException("недопустимый путь или размер файла в архиве запрета.");
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    using (var input = entry.Open())
                    using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        var buffer = new byte[81920];
                        long length = 0;
                        int count;
                        while ((count = input.Read(buffer, 0, buffer.Length)) != 0)
                        {
                            length += count;
                            if (length > entry.Length) throw new InvalidDataException("неверный размер файла в архиве запрета.");
                            output.Write(buffer, 0, count);
                        }
                        if (length != entry.Length) throw new InvalidDataException("неполный файл в архиве запрета.");
                        total += length;
                    }
                }
            }

            if (!IsComplete(ready)) throw new InvalidDataException("в архиве нет полного комплекта запрета 2.0.");
        }

        private static bool IsComplete(string path)
        {
            if (!Directory.Exists(path)) return false;
            foreach (var name in RequiredFiles)
            {
                var file = new FileInfo(Path.Combine(path, name));
                if (!file.Exists || file.Length == 0) return false;
            }
            return true;
        }

        private static void CopyPreferences(string destination, params string[] sources)
        {
            foreach (var preference in UserFiles)
            {
                foreach (var source in sources)
                {
                    if (!Directory.Exists(source) || IsReparsePoint(source)) continue;
                    string path = Path.Combine(source, preference);
                    if (!File.Exists(path) || IsReparsePoint(path) || IsReparsePoint(Path.GetDirectoryName(path))) continue;
                    string result = Path.Combine(destination, preference);
                    Directory.CreateDirectory(Path.GetDirectoryName(result));
                    File.Copy(path, result, true);
                    break;
                }
            }
        }

        private static bool IsReparsePoint(string path) => (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
        private static void RejectReparsePoint(string path)
        {
            if (IsReparsePoint(path)) throw new IOException("каталог запрета не должен быть ссылкой.");
        }
        private static void RejectReparsePointIfExists(string path)
        {
            try { RejectReparsePoint(path); }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }
    }
}
