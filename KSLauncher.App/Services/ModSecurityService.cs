using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace KSLauncher.App.Services;

public sealed record SecurityScanResult(bool IsSafe, string? ThreatReason, bool DetectedByDefender = false);

/// <summary>
/// Проверка целостности загрузок (SHA-256/SHA-512/SHA-1/MD5), защита от path-traversal,
/// статический анализатор JAR-модов (дропперы/токен-стилеры) и интеграция с Windows Defender.
/// </summary>
public static class ModSecurityService
{
    private static readonly HashSet<string> DangerousEmbeddedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".bat", ".cmd", ".ps1", ".vbs", ".vbe", ".js", ".jse", ".wsf", ".wsh", ".scr", ".msi", ".hta", ".lnk", ".pif", ".com"
    };

    private static readonly string[] CriticalClassSignatures =
    [
        "discord.com/api/webhooks/",
        "discordapp.com/api/webhooks/",
        "files.skyrage.de",
        "dl.mcas.gg",
        "85.217.144.130",
        "107.189.3.101",
        "certutil -urlcache",
        "bitsadmin /transfer",
        "powershell -enc",
        "powershell.exe -enc",
        "-encodedcommand"
    ];

    public static string ResolveSafeChildPath(string rootDir, string relativePath)
    {
        var fullRoot = Path.GetFullPath(rootDir);
        if (!fullRoot.EndsWith(Path.DirectorySeparatorChar))
            fullRoot += Path.DirectorySeparatorChar;

        var normalizedRel = relativePath.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar);
        var fullDest = Path.GetFullPath(Path.Combine(fullRoot, normalizedRel));

        if (!fullDest.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"Заблокирован небезопасный путь вне папки сборки: {relativePath}");

        return fullDest;
    }

    public static async Task<bool> VerifyHashAsync(string filePath, string expectedHex, HashAlgorithmName algorithm, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(expectedHex)) return false;
        byte[] expectedBytes;
        try
        {
            expectedBytes = Convert.FromHexString(expectedHex.Trim());
        }
        catch
        {
            return false;
        }

        await using var fs = File.OpenRead(filePath);
        byte[] actualBytes;
        if (algorithm == HashAlgorithmName.SHA512)
            actualBytes = await SHA512.HashDataAsync(fs, ct);
        else if (algorithm == HashAlgorithmName.SHA256)
            actualBytes = await SHA256.HashDataAsync(fs, ct);
        else if (algorithm == HashAlgorithmName.SHA1)
            actualBytes = await SHA1.HashDataAsync(fs, ct);
        else if (algorithm == HashAlgorithmName.MD5)
            actualBytes = await MD5.HashDataAsync(fs, ct);
        else
            throw new NotSupportedException($"Unsupported hash algorithm: {algorithm}");

        return actualBytes.Length == expectedBytes.Length &&
               CryptographicOperations.FixedTimeEquals(actualBytes, expectedBytes);
    }

    public static SecurityScanResult InspectJarStatic(string jarPath)
    {
        try
        {
            using var zip = ZipFile.OpenRead(jarPath);
            bool hasDiscordStealerPath = false;
            bool hasMinecraftTokenPath = false;
            bool hasWebhookOrExfil = false;
            bool hasSuspiciousShell = false;

            foreach (var entry in zip.Entries)
            {
                var entryName = entry.FullName.Replace('\\', '/');
                if (entryName.Contains("../", StringComparison.Ordinal) || entryName.StartsWith("/", StringComparison.Ordinal))
                    return new SecurityScanResult(false, $"Обнаружен path-traversal внутри архива: {entry.Name}");

                var ext = Path.GetExtension(entry.Name);
                if (!string.IsNullOrEmpty(ext) && DangerousEmbeddedExtensions.Contains(ext))
                {
                    return new SecurityScanResult(false, $"Внутри мода обнаружен встроенный исполняемый файл/скрипт: {entry.FullName}");
                }

                // Сканируем только .class и текстовые конфиги разумного размера (< 2 МБ)
                if (entry.Length is <= 0 or > 2_097_152) continue;
                if (!ext.Equals(".class", StringComparison.OrdinalIgnoreCase) &&
                    !ext.Equals(".json", StringComparison.OrdinalIgnoreCase) &&
                    !ext.Equals(".txt", StringComparison.OrdinalIgnoreCase))
                    continue;

                using var stream = entry.Open();
                using var ms = new MemoryStream();
                stream.CopyTo(ms);
                var data = ms.ToArray();

                // Извлекаем ASCII-строки из байткода .class (UTF-8 константы хранятся как ASCII)
                var ascii = Encoding.ASCII.GetString(data);
                var lower = ascii.ToLowerInvariant();

                foreach (var sig in CriticalClassSignatures)
                {
                    if (lower.Contains(sig, StringComparison.Ordinal))
                        return new SecurityScanResult(false, $"Обнаружена сигнатура стилера/вредоносной нагрузки ({sig}) в {entry.Name}");
                }

                if (lower.Contains("local storage\\leveldb", StringComparison.Ordinal) ||
                    lower.Contains("local storage/leveldb", StringComparison.Ordinal) ||
                    lower.Contains("discordcanary", StringComparison.Ordinal) ||
                    lower.Contains("discordptb", StringComparison.Ordinal))
                    hasDiscordStealerPath = true;

                if (lower.Contains("launcher_accounts.json", StringComparison.Ordinal) ||
                    lower.Contains("feather/accounts.json", StringComparison.Ordinal) ||
                    lower.Contains("tlauncherprofiles.json", StringComparison.Ordinal))
                    hasMinecraftTokenPath = true;

                if (lower.Contains("api/webhooks", StringComparison.Ordinal) ||
                    lower.Contains("pastebin.com/raw", StringComparison.Ordinal) ||
                    lower.Contains("api.telegram.org/bot", StringComparison.Ordinal))
                    hasWebhookOrExfil = true;

                if ((lower.Contains("powershell", StringComparison.Ordinal) || lower.Contains("cmd.exe", StringComparison.Ordinal)) &&
                    (lower.Contains("downloadstring", StringComparison.Ordinal) || lower.Contains("invoke-webrequest", StringComparison.Ordinal) || lower.Contains("mshta", StringComparison.Ordinal)))
                    hasSuspiciousShell = true;
            }

            if (hasSuspiciousShell)
                return new SecurityScanResult(false, "Обнаружена попытка скрытого запуска загрузчика через PowerShell/cmd.exe");

            if (hasWebhookOrExfil && (hasDiscordStealerPath || hasMinecraftTokenPath))
                return new SecurityScanResult(false, "Обнаружена сигнатура токен-стилера (доступ к файлам аккаунтов/Discord + отправка на внешний webhook)");

            return new SecurityScanResult(true, null);
        }
        catch (InvalidDataException)
        {
            return new SecurityScanResult(false, "Файл мода повреждён или не является корректным JAR/ZIP-архивом");
        }
        catch
        {
            return new SecurityScanResult(true, null);
        }
    }

    public static async Task<SecurityScanResult> ScanFileAsync(string filePath, bool isJar, bool runDefender = true, CancellationToken ct = default)
    {
        if (isJar)
        {
            var staticRes = await Task.Run(() => InspectJarStatic(filePath), ct);
            if (!staticRes.IsSafe)
                return staticRes;
        }

        if (runDefender)
        {
            var defRes = await ScanWithDefenderAsync(filePath, ct);
            if (!defRes.IsSafe)
                return defRes;
        }

        return new SecurityScanResult(true, null);
    }

    public static string? FindDefenderExecutable()
    {
        try
        {
            var platformRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Microsoft", "Windows Defender", "Platform");
            if (Directory.Exists(platformRoot))
            {
                var newest = Directory.GetDirectories(platformRoot)
                    .OrderByDescending(d => d, StringComparer.OrdinalIgnoreCase)
                    .Select(d => Path.Combine(d, "MpCmdRun.exe"))
                    .FirstOrDefault(File.Exists);
                if (newest != null) return newest;
            }
        }
        catch { }

        var fallback = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Windows Defender", "MpCmdRun.exe");
        return File.Exists(fallback) ? fallback : null;
    }

    public static async Task<SecurityScanResult> ScanWithDefenderAsync(string targetPath, CancellationToken ct = default)
    {
        var mpCmd = FindDefenderExecutable();
        if (mpCmd == null) return new SecurityScanResult(true, null);

        try
        {
            using var proc = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = mpCmd,
                    Arguments = $"-Scan -ScanType 3 -DisableRemediation -File \"{targetPath}\"",
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                }
            };

            proc.Start();
            var stdoutTask = proc.StandardOutput.ReadToEndAsync(ct);
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(25));

            try
            {
                await proc.WaitForExitAsync(timeoutCts.Token);
            }
            catch (OperationCanceledException)
            {
                try { proc.Kill(entireProcessTree: true); } catch { }
                return new SecurityScanResult(true, null);
            }

            var output = await stdoutTask;
            // Exit code 2 в MpCmdRun означает обнаружение угрозы Windows Defender
            if (proc.ExitCode == 2)
            {
                var threatLine = output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
                    .FirstOrDefault(l => l.Contains("Threat", StringComparison.OrdinalIgnoreCase) || l.Contains("found", StringComparison.OrdinalIgnoreCase));
                return new SecurityScanResult(false, $"Windows Defender обнаружил угрозу: {threatLine ?? "вредоносный файл"}", DetectedByDefender: true);
            }

            return new SecurityScanResult(true, null);
        }
        catch
        {
            return new SecurityScanResult(true, null);
        }
    }

    public static async Task<List<string>> ScanModsFolderAsync(string modsFolder, string quarantineFolder, CancellationToken ct = default)
    {
        var quarantined = new List<string>();
        if (!Directory.Exists(modsFolder)) return quarantined;

        foreach (var jar in Directory.GetFiles(modsFolder, "*.jar"))
        {
            ct.ThrowIfCancellationRequested();
            var res = await Task.Run(() => InspectJarStatic(jar), ct);
            if (!res.IsSafe)
            {
                if (MoveToQuarantine(jar, quarantineFolder, out var name))
                    quarantined.Add($"{name} ({res.ThreatReason})");
            }
        }

        // Быстрая пакетная проверка всей папки mods через Windows Defender
        var folderDefender = await ScanWithDefenderAsync(modsFolder, ct);
        if (!folderDefender.IsSafe)
        {
            foreach (var jar in Directory.GetFiles(modsFolder, "*.jar"))
            {
                var single = await ScanWithDefenderAsync(jar, ct);
                if (!single.IsSafe && MoveToQuarantine(jar, quarantineFolder, out var name))
                    quarantined.Add($"{name} ({single.ThreatReason})");
            }
        }

        return quarantined;
    }

    private static bool MoveToQuarantine(string filePath, string quarantineFolder, out string fileName)
    {
        fileName = Path.GetFileName(filePath);
        try
        {
            Directory.CreateDirectory(quarantineFolder);
            var dest = Path.Combine(quarantineFolder, fileName + ".quarantine");
            if (File.Exists(dest))
                File.Delete(filePath);
            else
                File.Move(filePath, dest);
            return true;
        }
        catch
        {
            try { File.Delete(filePath); return true; } catch { return false; }
        }
    }
}
