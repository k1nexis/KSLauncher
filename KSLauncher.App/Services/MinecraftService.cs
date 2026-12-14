extern alias CmlForge;
using CmlLib.Core;
using CmlLib.Core.Auth;
using CmlLib.Core.Files;
using CmlLib.Core.Version;
using CmlLib.Core.ProcessBuilder;
using CmlLib.Core.ModLoaders.FabricMC;
using CmlLib.Core.ModLoaders.QuiltMC;
using ForgeInstaller = CmlForge::CmlLib.Core.Installer.Forge.ForgeInstaller;
using ForgeInstallOptions = CmlForge::CmlLib.Core.Installer.Forge.ForgeInstallOptions;
using ForgeVersion = CmlForge::CmlLib.Core.Installer.Forge.Versions.ForgeVersion;
using NeoForgeInstaller = CmlForge::CmlLib.Core.Installer.NeoForge.NeoForgeInstaller;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace KSLauncher.App.Services;

public sealed record IntegrityIssue(
    string Category,
    string FileName,
    string RelativePath,
    string FullPath,
    string Reason,
    string? Url,
    string? ExpectedHash,
    long ExpectedSize,
    bool IsNativeExtract = false
);

public sealed record IntegrityReport(
    string InstanceName,
    string Version,
    string Loader,
    string LaunchVersionId,
    string GameRoot,
    int TotalChecked,
    List<IntegrityIssue> Issues,
    IVersion? ParsedVersion,
    List<GameFile> AllFiles
);

public sealed class MinecraftService
{
    public string InstancesRoot { get; private set; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "KSLauncher", "instances");
    public InstanceManager Instances { get; private set; }
    public JavaService Java { get; } = new();
    public GameLogService Logs { get; } = new();

    private static readonly string SharedBaseDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "KSLauncher", "shared");
    private static readonly string SharedRuntimeDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "KSLauncher", "runtime");

    private static readonly HashSet<string> CoreModIds = new(StringComparer.OrdinalIgnoreCase)
    {
        "minecraft", "forge", "neoforge", "fmlcore", "javafml", "lowcodefml", "mclanguage",
        "fabricloader", "fabric-loader", "fabric", "fabric-api", "quilt_loader", "quilted_fabric_api",
        "java", "mixinextras", "optifine"
    };

    private static readonly Dictionary<string, string> KnownModrinthSlugs = new(StringComparer.OrdinalIgnoreCase)
    {
        ["fabric"] = "fabric-api",
        ["fabric-api"] = "fabric-api",
        ["fabric-language-kotlin"] = "fabric-language-kotlin",
        ["kotlinforforge"] = "kotlin-for-forge",
        ["cloth-config"] = "cloth-config",
        ["cloth-config2"] = "cloth-config",
        ["architectury"] = "architectury-api",
        ["geckolib"] = "geckolib",
        ["geckolib3"] = "geckolib",
        ["curios"] = "curios",
        ["trinkets"] = "trinkets",
        ["citadel"] = "citadel",
        ["moonlight"] = "moonlight",
        ["balm"] = "balm",
        ["collective"] = "collective",
        ["puzzleslib"] = "puzzles-lib",
        ["yacl"] = "yacl",
        ["yet_another_config_lib_v3"] = "yacl",
        ["placebo"] = "placebo",
        ["iceberg"] = "iceberg",
        ["bookshelf"] = "bookshelf-lib",
        ["creativecore"] = "creativecore",
        ["playeranimator"] = "playeranimator",
        ["patchouli"] = "patchouli",
        ["jei"] = "jei",
        ["rei"] = "rei",
        ["roughlyenoughitems"] = "rei",
        ["jade"] = "jade",
        ["ferritecore"] = "ferrite-core",
        ["sodium"] = "sodium",
        ["iris"] = "iris",
        ["owo"] = "owo-lib",
        ["cardinal-components"] = "cardinal-components-api",
        ["cardinal-components-base"] = "cardinal-components-api"
    };

    public MinecraftService(string? customInstancesRoot = null)
    {
        SetInstancesRoot(customInstancesRoot);
        Instances ??= new InstanceManager(InstancesRoot);
    }

    public void SetInstancesRoot(string? customInstancesRoot)
    {
        InstancesRoot = !string.IsNullOrWhiteSpace(customInstancesRoot)
            ? customInstancesRoot
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "KSLauncher", "instances");
        Directory.CreateDirectory(InstancesRoot);
        Instances = new InstanceManager(InstancesRoot);
    }

    public string GetInstanceRoot(string version, string loader) => Path.Combine(InstancesRoot, $"{version}-{loader.ToLowerInvariant()}");

    /// <summary>
    /// Возвращает детерминированную ASCII-директорию запуска для инстанса.
    /// Java/CmlLib падают на путях с кириллицей, поэтому такие пути отображаются в %LocalAppData%\KSLauncher\shared\inst_&lt;hash&gt;.
    /// </summary>
    public static string ResolveGameRoot(string instanceRoot)
    {
        if (!instanceRoot.Any(c => c > 127))
            return instanceRoot;

        var normalized = Path.GetFullPath(instanceRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).ToLowerInvariant();
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalized)))[..12].ToLowerInvariant();
        return Path.Combine(SharedBaseDir, $"inst_{hash}");
    }

    private static MinecraftPath CreateMinecraftPath(string instanceRoot)
    {
        Directory.CreateDirectory(SharedBaseDir);
        Directory.CreateDirectory(SharedRuntimeDir);

        var gameRoot = ResolveGameRoot(instanceRoot);
        Directory.CreateDirectory(gameRoot);

        return new MinecraftPath(gameRoot)
        {
            Runtime = SharedRuntimeDir
        };
    }

    private static void SyncNonAsciiInstanceJunctions(string root, string gameRoot)
    {
        if (string.Equals(root, gameRoot, StringComparison.OrdinalIgnoreCase))
            return;

        foreach (var folderName in new[] { "mods", "config", "resourcepacks", "saves", "shaderpacks", "screenshots", "logs", "crash-reports" })
        {
            var src = Path.Combine(root, folderName);
            var dst = Path.Combine(gameRoot, folderName);

            if (folderName is "logs" or "crash-reports" && !Directory.Exists(src) && !Directory.Exists(dst))
            {
                Directory.CreateDirectory(src);
            }

            if (Directory.Exists(src) && !Directory.Exists(dst) && !File.Exists(dst))
            {
                try
                {
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = "cmd.exe",
                        Arguments = $"/c mklink /J \"{dst}\" \"{src}\"",
                        CreateNoWindow = true,
                        UseShellExecute = false
                    })?.WaitForExit(3000);
                }
                catch { }
            }
        }

        try
        {
            var optSrc = Path.Combine(root, "options.txt");
            var optDst = Path.Combine(gameRoot, "options.txt");
            if (File.Exists(optSrc) && File.Exists(optDst))
            {
                if (File.GetLastWriteTimeUtc(optDst) > File.GetLastWriteTimeUtc(optSrc))
                    File.Copy(optDst, optSrc, overwrite: true);
                else
                    File.Copy(optSrc, optDst, overwrite: true);
            }
            else if (File.Exists(optSrc))
            {
                File.Copy(optSrc, optDst, overwrite: true);
            }
            else if (File.Exists(optDst))
            {
                File.Copy(optDst, optSrc, overwrite: true);
            }
        }
        catch { }
    }

    public async Task<Process> LaunchAsync(
        string version,
        string loader,
        MSession session,
        int ramMb,
        bool stringDeduplication,
        string? authlibInjectorPath = null,
        string? customInstanceRoot = null,
        string? gameLanguage = null,
        string? javaPath = null,
        Action<int>? onProcessExited = null,
        Action<string, double>? onDownloadProgress = null,
        string? serverIp = null,
        int serverPort = 25565,
        string authlibInjectorApiUrl = "ely.by")
    {
        // Никогда не используем модовый инстанс при выборе Vanilla
        if (loader.Equals("vanilla", StringComparison.OrdinalIgnoreCase))
        {
            customInstanceRoot = null;
        }

        var root = !string.IsNullOrWhiteSpace(customInstanceRoot) && Directory.Exists(customInstanceRoot)
            ? customInstanceRoot
            : GetInstanceRoot(version, loader);

        Directory.CreateDirectory(root);
        var path = CreateMinecraftPath(root);
        var gameRoot = path.BasePath;

        SyncNonAsciiInstanceJunctions(root, gameRoot);
        ConfigureLanguage(root, gameLanguage);
        ConfigureChunkPerformance(root);
        if (!string.Equals(root, gameRoot, StringComparison.OrdinalIgnoreCase))
        {
            ConfigureLanguage(gameRoot, gameLanguage);
            ConfigureChunkPerformance(gameRoot);
        }

        AutoRemoveIncompatibleMods(root, msg => Logs.Append(msg));

        // Быстрая статическая проверка JAR-модов перед запуском (дропперы / токен-стилеры)
        var launchModsDir = Path.Combine(root, "mods");
        if (Directory.Exists(launchModsDir))
        {
            var quarantineDir = Path.Combine(root, "_quarantine");
            foreach (var jar in Directory.GetFiles(launchModsDir, "*.jar"))
            {
                var scan = ModSecurityService.InspectJarStatic(jar);
                if (!scan.IsSafe)
                {
                    try
                    {
                        Directory.CreateDirectory(quarantineDir);
                        var qDest = Path.Combine(quarantineDir, Path.GetFileName(jar) + ".quarantine");
                        if (File.Exists(qDest)) File.Delete(jar);
                        else File.Move(jar, qDest);
                        Logs.Append($"[Защита] Мод {Path.GetFileName(jar)} изолирован в _quarantine: {scan.ThreatReason}", isError: true);
                    }
                    catch { }
                }
            }
        }

        var parameters = MinecraftLauncherParameters.CreateDefault(path);
        var launcher = new MinecraftLauncher(parameters);

        launcher.FileProgressChanged += (_, args) =>
        {
            if (args.TotalTasks > 0)
            {
                var percent = (double)args.ProgressedTasks / args.TotalTasks * 100.0;
                onDownloadProgress?.Invoke($"Загрузка файлов ({args.ProgressedTasks}/{args.TotalTasks}): {args.Name}", percent);
            }
        };

        launcher.ByteProgressChanged += (_, args) =>
        {
            if (args.TotalBytes > 0)
            {
                var percent = (double)args.ProgressedBytes / args.TotalBytes * 100.0;
                var mbDone = args.ProgressedBytes / (1024.0 * 1024.0);
                var mbTotal = args.TotalBytes / (1024.0 * 1024.0);
                onDownloadProgress?.Invoke($"Скачивание файлов игры: {mbDone:F1} / {mbTotal:F1} МБ ({percent:F0}%)", percent);
            }
        };

        var launchVersion = await InstallLoaderAsync(version, loader, path, launcher);

        var jvmArguments = new List<MArgument>();
        if (!string.IsNullOrWhiteSpace(authlibInjectorPath))
        {
            jvmArguments.Add(new MArgument($"-javaagent:{authlibInjectorPath}={authlibInjectorApiUrl}"));
        }

        foreach (var opt in JvmTuning.GetOptimizedJvmArguments(stringDeduplication))
        {
            jvmArguments.Add(new MArgument(opt));
        }

        var options = new MLaunchOption
        {
            Session = session,
            MaximumRamMb = ramMb,
            MinimumRamMb = Math.Min(1024, ramMb),
            GameLauncherName = "KSLauncher",
            GameLauncherVersion = "0.4.10",
            ExtraJvmArguments = jvmArguments,
            ServerIp = string.IsNullOrWhiteSpace(serverIp) ? null : serverIp.Trim(),
            ServerPort = serverPort > 0 ? serverPort : 25565
        };

        if (!string.IsNullOrWhiteSpace(javaPath) && File.Exists(javaPath))
        {
            options.JavaPath = javaPath;
        }
        else if (IsLegacyJava8Version(version))
        {
            var sysJava8 = Java.DetectInstalledJavas().FirstOrDefault(j => !j.IsAuto && j.MajorVersion == 8 && File.Exists(j.Path));
            if (sysJava8 != null)
            {
                options.JavaPath = sysJava8.Path;
            }
        }

        Logs.Clear();
        Logs.Append($"Подготовка запуска {version} ({loader})...");
        Logs.Append($"Каталог инстанса: {root}");
        if (!string.Equals(root, gameRoot, StringComparison.OrdinalIgnoreCase))
            Logs.Append($"ASCII-каталог запуска: {gameRoot}");
        Logs.Append($"Ядер CPU задействовано: {Environment.ProcessorCount} (все активны)");
        Logs.Append("Оптимизация чанков и создания мира (G1GC + AlwaysPreTouch): ВКЛЮЧЕНА");
        if (!string.IsNullOrWhiteSpace(javaPath)) Logs.Append($"Используется Java: {javaPath}");

        var process = await launcher.InstallAndBuildProcessAsync(launchVersion, options);
        Instances.TouchInstance(root);

        // Redirect outputs for live log console
        process.StartInfo.RedirectStandardOutput = true;
        process.StartInfo.RedirectStandardError = true;
        process.StartInfo.UseShellExecute = false;

        process.Start();
        try { process.PriorityClass = ProcessPriorityClass.High; } catch { }
        Logs.AttachToProcess(process, onProcessExited);

        return process;
    }

    private static async Task<string> InstallLoaderAsync(string version, string loader, MinecraftPath path, MinecraftLauncher launcher)
    {
        return loader.ToLowerInvariant() switch
        {
            "fabric" => await new FabricInstaller(new HttpClient()).Install(version, path),
            "quilt" => await new QuiltInstaller(new HttpClient()).Install(version, path),
            "forge" => await InstallForgeAsync(version, launcher, path),
            "neoforge" => await InstallNeoForgeAsync(version, launcher, path),
            "vanilla" => version,
            _ => throw new ArgumentException($"Неизвестный загрузчик: {loader}")
        };
    }

    private static bool IsLegacyJava8Version(string version)
    {
        var parts = version.Split('.');
        if (parts.Length >= 2 && int.TryParse(parts[0], out var major) && int.TryParse(parts[1], out var minor))
        {
            return major == 1 && minor <= 16;
        }
        return false;
    }

    private static bool IsForgeCdnBlockedInHosts()
    {
        try
        {
            const string hostsPath = @"C:\Windows\System32\drivers\etc\hosts";
            if (!File.Exists(hostsPath)) return false;

            foreach (var rawLine in File.ReadAllLines(hostsPath))
            {
                var line = rawLine.Split('#')[0].Trim();
                if (string.IsNullOrWhiteSpace(line)) continue;
                if (line.Contains("files.minecraftforge.net", StringComparison.OrdinalIgnoreCase))
                    return true;
            }
        }
        catch { }
        return false;
    }

    private static bool IsInstalledVersionValid(MinecraftPath path, string versionId)
    {
        var jsonFile = Path.Combine(path.Versions, versionId, $"{versionId}.json");
        if (!File.Exists(jsonFile)) return false;
        try
        {
            var text = File.ReadAllText(jsonFile);
            if (string.IsNullOrWhiteSpace(text)) return false;
            using var doc = JsonDocument.Parse(text);
            return doc.RootElement.ValueKind == JsonValueKind.Object;
        }
        catch
        {
            return false;
        }
    }

    private static async Task<string> InstallForgeAsync(string version, MinecraftLauncher launcher, MinecraftPath path)
    {
        if (Directory.Exists(path.Versions))
        {
            var candidates = Directory.GetDirectories(path.Versions)
                .Select(Path.GetFileName)
                .Where(d => d != null && d.StartsWith($"{version}-forge", StringComparison.OrdinalIgnoreCase))
                .ToList();

            foreach (var existing in candidates)
            {
                if (existing != null && IsInstalledVersionValid(path, existing))
                    return existing;

                // Удаляем неполную/битую папку версии Forge, чтобы переустановить чисто
                if (existing != null)
                {
                    try { Directory.Delete(Path.Combine(path.Versions, existing), recursive: true); } catch { }
                }
            }
        }

        if (IsForgeCdnBlockedInHosts())
        {
            throw new InvalidOperationException(
                "Загрузка Forge заблокирована записью files.minecraftforge.net в системном файле hosts. " +
                "Запустите fix_hosts.bat из папки KSLauncher для очистки hosts.");
        }

        // Устанавливаем Forge напрямую через внутренний InstallerRunner с пустым колбэком вместо showAd(),
        // чтобы CmlLib НИКОГДА не открывал рекламный сайт (adfoc.us) в браузере и не требовались hosts/PowerShell.
        var forge = new ForgeInstaller(launcher);
        var versions = await forge.GetForgeVersions(version);
        var forgeVersion = versions.FirstOrDefault(v => v.IsRecommendedVersion)
            ?? versions.FirstOrDefault(v => v.IsLatestVersion)
            ?? versions.FirstOrDefault()
            ?? throw new InvalidOperationException($"Не найдена версия Forge для Minecraft {version}.");

        var options = new ForgeInstallOptions { SkipIfAlreadyInstalled = true };
        var flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var mapper = typeof(ForgeInstaller).GetField("_installerMapper", flags)?.GetValue(forge);
        var runner = typeof(ForgeInstaller).GetField("_runner", flags)?.GetValue(forge);

        if (mapper != null && runner != null)
        {
            var createInstallerMethod = mapper.GetType().GetMethod("CreateInstaller", [typeof(ForgeVersion)]);
            var runnerInstallMethod = runner.GetType().GetMethod("Install");
            if (createInstallerMethod != null && runnerInstallMethod != null)
            {
                var installer = createInstallerMethod.Invoke(mapper, [forgeVersion]);
                if (installer != null)
                {
                    var taskObj = runnerInstallMethod.Invoke(
                        runner,
                        [forgeVersion.MinecraftVersionName, installer, options, new Action(() => { })]);
                    if (taskObj is Task<string> installTask)
                    {
                        return await installTask;
                    }
                }
            }
        }

        // Безопасный fallback на случай обновления CmlLib
        return await forge.Install(forgeVersion, options);
    }

    private static async Task<string> InstallNeoForgeAsync(string version, MinecraftLauncher launcher, MinecraftPath path)
    {
        if (Directory.Exists(path.Versions))
        {
            var existing = Directory.GetDirectories(path.Versions)
                .Select(Path.GetFileName)
                .FirstOrDefault(d => d != null && d.Contains("neoforge", StringComparison.OrdinalIgnoreCase)
                    && d.Contains(version, StringComparison.OrdinalIgnoreCase));

            if (existing != null && IsInstalledVersionValid(path, existing))
                return existing;
        }

        // NeoForgeInstaller из CmlLib.Core.Installer.Forge использует InstallerRunner без showAd()
        var neoForge = new NeoForgeInstaller(launcher);
        return await neoForge.Install(version, new ForgeInstallOptions { SkipIfAlreadyInstalled = true });
    }

    public async Task<string> RepairInstanceAsync(string instanceRoot, string version, string loader, Action<string>? onProgress = null, bool allowAutomaticModChanges = true)
    {
        var actions = new List<string>();
        Directory.CreateDirectory(instanceRoot);
        var gameRoot = ResolveGameRoot(instanceRoot);
        Directory.CreateDirectory(gameRoot);
        SyncNonAsciiInstanceJunctions(instanceRoot, gameRoot);

        // 1. Очистка временных/недокачанных файлов
        onProgress?.Invoke("Очистка повреждённых временных файлов...");
        int deletedTempCount = CleanTempFiles(instanceRoot);
        if (!string.Equals(instanceRoot, gameRoot, StringComparison.OrdinalIgnoreCase))
            deletedTempCount += CleanTempFiles(gameRoot);

        var modsFolder = Path.Combine(instanceRoot, "mods");
        var disabledFolder = Path.Combine(instanceRoot, "_disabled_mods");
        var quarantineFolder = Path.Combine(instanceRoot, "_quarantine");
        int brokenModsCount = 0;
        int disabledIncompatibleCount = 0;
        int disabledDuplicatesCount = 0;
        int disabledWrongLoaderCount = 0;
        int quarantinedThreatsCount = 0;
        int downloadedDepsCount = 0;

        // 2. Проверка безопасности JAR-модов (дропперы/стилеры + Windows Defender) и целостности ZIP/JAR
        if (Directory.Exists(modsFolder))
        {
            onProgress?.Invoke("Проверка модов на угрозы и целостность...");
            var threats = await ModSecurityService.ScanModsFolderAsync(modsFolder, quarantineFolder);
            foreach (var t in threats)
            {
                quarantinedThreatsCount++;
                actions.Add($"Изолирована угроза в _quarantine: {t}");
            }

            foreach (var jar in Directory.GetFiles(modsFolder, "*.jar"))
            {
                var info = new FileInfo(jar);
                bool valid = info.Length > 0;
                if (valid)
                {
                    try
                    {
                        using var zip = ZipFile.OpenRead(jar);
                        _ = zip.Entries.FirstOrDefault();
                    }
                    catch
                    {
                        valid = false;
                    }
                }

                if (!valid)
                {
                    if (DisableModFile(jar, disabledFolder, appendBrokenSuffix: true))
                    {
                        brokenModsCount++;
                        actions.Add($"Отключён повреждённый JAR: {Path.GetFileName(jar)}");
                    }
                }
            }

            // 3. Отключение известных несовместимых модов
            if (allowAutomaticModChanges) AutoRemoveIncompatibleMods(instanceRoot, msg =>
            {
                disabledIncompatibleCount++;
                actions.Add(msg);
            });

            // 4. Проверка совместимости загрузчика и дубликатов modId
            onProgress?.Invoke("Проверка дубликатов и совместимости модов с загрузчиком...");
            var modMetas = ReadAllModMetadata(modsFolder);
            bool hasSinytraConnector = modMetas.Any(m => m.ModIds.Any(id =>
                id.Equals("connectormod", StringComparison.OrdinalIgnoreCase) ||
                id.Equals("connector", StringComparison.OrdinalIgnoreCase) ||
                id.Equals("sinytra_connector", StringComparison.OrdinalIgnoreCase)));

            if (!loader.Equals("vanilla", StringComparison.OrdinalIgnoreCase) && allowAutomaticModChanges)
            {
                foreach (var meta in modMetas)
                {
                    if (!File.Exists(meta.FilePath)) continue;

                    bool wrongLoader = false;
                    string reason = "";

                    if (loader is "fabric" or "quilt")
                    {
                        if (!meta.IsFabric && !meta.IsQuilt && (meta.IsForge || meta.IsNeoForge))
                        {
                            wrongLoader = true;
                            reason = $"Мод для Forge/NeoForge в сборке {loader}";
                        }
                    }
                    else if (loader is "forge" or "neoforge" && !hasSinytraConnector)
                    {
                        if (!meta.IsForge && !meta.IsNeoForge && (meta.IsFabric || meta.IsQuilt))
                        {
                            wrongLoader = true;
                            reason = $"Мод для Fabric/Quilt в сборке {loader}";
                        }
                    }

                    if (wrongLoader && DisableModFile(meta.FilePath, disabledFolder))
                    {
                        disabledWrongLoaderCount++;
                        actions.Add($"Отключён мод другого загрузчика ({reason}): {Path.GetFileName(meta.FilePath)}");
                    }
                }

                // Повторно считываем оставшиеся моды для поиска дубликатов
                modMetas = ReadAllModMetadata(modsFolder);
                var byPrimaryId = new Dictionary<string, List<ModJarMetadata>>(StringComparer.OrdinalIgnoreCase);
                foreach (var meta in modMetas)
                {
                    var primaryId = meta.PrimaryModId;
                    if (string.IsNullOrWhiteSpace(primaryId) || CoreModIds.Contains(primaryId))
                        continue;

                    if (!byPrimaryId.TryGetValue(primaryId, out var list))
                    {
                        list = [];
                        byPrimaryId[primaryId] = list;
                    }
                    list.Add(meta);
                }

                foreach (var (modId, group) in byPrimaryId)
                {
                    if (group.Count <= 1) continue;

                    // Оставляем самую свежую версию / файл, остальные переносим в _disabled_mods
                    var ordered = group
                        .OrderByDescending(m => ParseModVersion(m.Version))
                        .ThenByDescending(m => File.GetLastWriteTimeUtc(m.FilePath))
                        .ToList();

                    for (int i = 1; i < ordered.Count; i++)
                    {
                        if (DisableModFile(ordered[i].FilePath, disabledFolder))
                        {
                            disabledDuplicatesCount++;
                            actions.Add($"Отключён дубликат мода '{modId}': {Path.GetFileName(ordered[i].FilePath)}");
                        }
                    }
                }
            }

            // 5. Анализ последнего лога сбоя / crash-report
            var crashText = ReadLatestCrashText(instanceRoot, gameRoot);
            if (!string.IsNullOrWhiteSpace(crashText) && !loader.Equals("vanilla", StringComparison.OrdinalIgnoreCase))
            {
                onProgress?.Invoke("Анализ лога ошибки и поиск недостающих зависимостей...");

                var currentMetas = ReadAllModMetadata(modsFolder);
                var installedModIds = currentMetas.SelectMany(m => m.ModIds).ToHashSet(StringComparer.OrdinalIgnoreCase);

                // 5a. Поиск отсутствующих зависимостей
                var missingDeps = ExtractMissingDependenciesFromCrash(crashText);
                foreach (var depId in missingDeps)
                {
                    if (CoreModIds.Contains(depId) && !depId.Equals("fabric-api", StringComparison.OrdinalIgnoreCase) && !depId.Equals("fabric", StringComparison.OrdinalIgnoreCase))
                        continue;

                    var normalizedId = depId.Equals("fabric", StringComparison.OrdinalIgnoreCase) ? "fabric-api" : depId;
                    if (installedModIds.Contains(normalizedId) || installedModIds.Contains(depId))
                        continue;

                    onProgress?.Invoke($"Скачивание недостающей зависимости: {normalizedId}...");
                    var downloaded = await TryInstallModrinthDependencyAsync(normalizedId, version, loader, modsFolder);
                    if (downloaded != null)
                    {
                        downloadedDepsCount++;
                        installedModIds.Add(normalizedId);
                        actions.Add($"Скачана отсутствующая зависимость: {downloaded}");
                    }
                }

                // 5b. Если в логе явно указан мод-виновник краша (и проблема не только в missing dep), отключаем его
                if (downloadedDepsCount == 0 && allowAutomaticModChanges)
                {
                    var culpritJars = FindCrashingModJarsFromCrash(crashText, currentMetas);
                    foreach (var jarPath in culpritJars)
                    {
                        if (DisableModFile(jarPath, disabledFolder))
                        {
                            disabledIncompatibleCount++;
                            actions.Add($"Отключён вызывающий сбой мод (по crash-логу): {Path.GetFileName(jarPath)}");
                        }
                    }
                }
            }
        }

        // 6. Проверка и переустановка загрузчика + библиотек в ТОМ ЖЕ MinecraftPath, что и при запуске
        onProgress?.Invoke($"Восстановление ядра {loader} и официальных библиотек...");
        var path = CreateMinecraftPath(instanceRoot);
        var launcher = new MinecraftLauncher(path);

        // Если JSON загрузчика повреждён — удаляем его папку для чистой переустановки
        if (Directory.Exists(path.Versions) && !loader.Equals("vanilla", StringComparison.OrdinalIgnoreCase))
        {
            var loaderToken = loader.ToLowerInvariant();
            foreach (var dir in Directory.GetDirectories(path.Versions))
            {
                var dirName = Path.GetFileName(dir);
                if (dirName != null && dirName.Contains(loaderToken, StringComparison.OrdinalIgnoreCase) && !IsInstalledVersionValid(path, dirName))
                {
                    try { Directory.Delete(dir, recursive: true); } catch { }
                }
            }
        }

        var launchVersion = await InstallLoaderAsync(version, loader, path, launcher);
        await launcher.InstallAsync(launchVersion);

        // 7. Для Fabric гарантируем наличие Fabric API
        if (loader.Equals("fabric", StringComparison.OrdinalIgnoreCase) && Directory.Exists(modsFolder))
        {
            var hasFabricApi = Directory.GetFiles(modsFolder, "fabric-api*.jar").Any()
                || ReadAllModMetadata(modsFolder).Any(m => m.ModIds.Contains("fabric-api", StringComparer.OrdinalIgnoreCase));
            if (!hasFabricApi)
            {
                onProgress?.Invoke("Добавление обязательного мода Fabric API...");
                var downloaded = await TryInstallModrinthDependencyAsync("fabric-api", version, "fabric", modsFolder);
                if (downloaded != null)
                {
                    downloadedDepsCount++;
                    actions.Add($"Автоматически добавлен необходимый мод: {downloaded}");
                }
            }
        }

        // 8. Архивируем старые crash-reports и сбрасываем ошибку в latest.log, чтобы индикатор сбоя исчез
        ArchiveResolvedCrashLogs(instanceRoot);
        if (!string.Equals(instanceRoot, gameRoot, StringComparison.OrdinalIgnoreCase))
            ArchiveResolvedCrashLogs(gameRoot);

        onProgress?.Invoke("Сборка успешно починена!");

        var sb = new StringBuilder();
        sb.AppendLine("Сборка починена успешно!");
        sb.AppendLine($"• Очищено временных файлов: {deletedTempCount}");
        if (quarantinedThreatsCount > 0)
            sb.AppendLine($"• Изолировано подозрительных модов (_quarantine): {quarantinedThreatsCount}");
        sb.AppendLine($"• Повреждённых модов отключено: {brokenModsCount}");
        sb.AppendLine($"• Несовместимых/крашащих модов отключено: {disabledIncompatibleCount}");
        if (disabledWrongLoaderCount > 0)
            sb.AppendLine($"• Модов от другого загрузчика отключено: {disabledWrongLoaderCount}");
        if (disabledDuplicatesCount > 0)
            sb.AppendLine($"• Дубликатов модов отключено: {disabledDuplicatesCount}");
        if (downloadedDepsCount > 0)
            sb.AppendLine($"• Докачано недостающих зависимостей: {downloadedDepsCount}");
        sb.AppendLine($"• Загрузчик {loader} и библиотеки игры проверены и восстановлены.");

        if (actions.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("Выполненные исправления:");
            foreach (var act in actions.Take(10))
                sb.AppendLine($"  — {act}");
            if (actions.Count > 10)
                sb.AppendLine($"  … и ещё {actions.Count - 10}");
        }

        return sb.ToString().TrimEnd();
    }

    private static int CleanTempFiles(string folder)
    {
        if (!Directory.Exists(folder)) return 0;
        int count = 0;
        try
        {
            foreach (var file in Directory.GetFiles(folder, "*.*", SearchOption.AllDirectories))
            {
                var ext = Path.GetExtension(file).ToLowerInvariant();
                if (ext is ".download" or ".tmp" or ".crdownload" || Path.GetFileName(file).StartsWith(".~"))
                {
                    try { File.Delete(file); count++; } catch { }
                }
            }
        }
        catch { }
        return count;
    }

    private static bool DisableModFile(string jarPath, string disabledFolder, bool appendBrokenSuffix = false)
    {
        try
        {
            if (!File.Exists(jarPath)) return false;
            Directory.CreateDirectory(disabledFolder);
            var fileName = Path.GetFileName(jarPath) + (appendBrokenSuffix ? ".broken" : "");
            var dest = Path.Combine(disabledFolder, fileName);
            if (File.Exists(dest))
            {
                File.Delete(jarPath);
            }
            else
            {
                File.Move(jarPath, dest);
            }
            return true;
        }
        catch
        {
            return false;
        }
    }

    private sealed record ModJarMetadata(
        string FilePath,
        string? PrimaryModId,
        string? Version,
        HashSet<string> ModIds,
        bool IsFabric,
        bool IsQuilt,
        bool IsForge,
        bool IsNeoForge);

    private static List<ModJarMetadata> ReadAllModMetadata(string modsFolder)
    {
        var result = new List<ModJarMetadata>();
        if (!Directory.Exists(modsFolder)) return result;

        foreach (var jar in Directory.GetFiles(modsFolder, "*.jar"))
        {
            try
            {
                using var zip = ZipFile.OpenRead(jar);
                var modIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                string? primaryId = null;
                string? modVersion = null;
                bool isFabric = false, isQuilt = false, isForge = false, isNeoForge = false;

                var fabricEntry = zip.GetEntry("fabric.mod.json");
                if (fabricEntry != null)
                {
                    isFabric = true;
                    using var stream = fabricEntry.Open();
                    using var doc = JsonDocument.Parse(stream);
                    if (doc.RootElement.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.String)
                    {
                        var id = idEl.GetString()?.Trim();
                        if (!string.IsNullOrEmpty(id))
                        {
                            primaryId ??= id;
                            modIds.Add(id);
                        }
                    }
                    if (doc.RootElement.TryGetProperty("version", out var verEl) && verEl.ValueKind == JsonValueKind.String)
                        modVersion ??= verEl.GetString()?.Trim();
                }

                var quiltEntry = zip.GetEntry("quilt.mod.json");
                if (quiltEntry != null)
                {
                    isQuilt = true;
                    using var stream = quiltEntry.Open();
                    using var doc = JsonDocument.Parse(stream);
                    if (doc.RootElement.TryGetProperty("quilt_loader", out var ql) && ql.TryGetProperty("id", out var idEl))
                    {
                        var id = idEl.GetString()?.Trim();
                        if (!string.IsNullOrEmpty(id))
                        {
                            primaryId ??= id;
                            modIds.Add(id);
                        }
                        if (ql.TryGetProperty("version", out var verEl))
                            modVersion ??= verEl.GetString()?.Trim();
                    }
                }

                var neoTomlEntry = zip.GetEntry("META-INF/neoforge.mods.toml");
                if (neoTomlEntry != null)
                {
                    isNeoForge = true;
                    ParseModsToml(neoTomlEntry, modIds, ref primaryId, ref modVersion);
                }

                var forgeTomlEntry = zip.GetEntry("META-INF/mods.toml");
                if (forgeTomlEntry != null)
                {
                    isForge = true;
                    ParseModsToml(forgeTomlEntry, modIds, ref primaryId, ref modVersion);
                }

                var mcmodEntry = zip.GetEntry("mcmod.info");
                if (mcmodEntry != null)
                {
                    isForge = true;
                    ParseMcmodInfo(mcmodEntry, modIds, ref primaryId, ref modVersion);
                }

                result.Add(new ModJarMetadata(jar, primaryId, modVersion, modIds, isFabric, isQuilt, isForge, isNeoForge));
            }
            catch { }
        }

        return result;
    }

    private static void ParseModsToml(ZipArchiveEntry entry, HashSet<string> modIds, ref string? primaryId, ref string? modVersion)
    {
        using var stream = entry.Open();
        using var reader = new StreamReader(stream);
        var text = reader.ReadToEnd();

        // Останавливаемся до секции [[dependencies.*]], чтобы не принять ID зависимости за сам мод
        var depsIdx = text.IndexOf("[[dependencies", StringComparison.OrdinalIgnoreCase);
        var headerPart = depsIdx > 0 ? text[..depsIdx] : text;

        foreach (Match m in Regex.Matches(headerPart, @"(?m)^\s*modId\s*=\s*[""']([^""']+)[""']"))
        {
            var id = m.Groups[1].Value.Trim();
            if (!string.IsNullOrEmpty(id))
            {
                primaryId ??= id;
                modIds.Add(id);
            }
        }

        var verMatch = Regex.Match(headerPart, @"(?m)^\s*version\s*=\s*[""']([^""']+)[""']");
        if (verMatch.Success && modVersion == null)
        {
            var v = verMatch.Groups[1].Value.Trim();
            if (!v.StartsWith("${", StringComparison.Ordinal))
                modVersion = v;
        }
    }

    private static void ParseMcmodInfo(ZipArchiveEntry entry, HashSet<string> modIds, ref string? primaryId, ref string? modVersion)
    {
        using var stream = entry.Open();
        using var reader = new StreamReader(stream);
        var text = reader.ReadToEnd();
        if (string.IsNullOrWhiteSpace(text)) return;

        bool parsedAny = false;
        try
        {
            using var doc = JsonDocument.Parse(text, new JsonDocumentOptions
            {
                CommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true
            });

            IEnumerable<JsonElement> items = [];
            if (doc.RootElement.ValueKind == JsonValueKind.Array)
                items = doc.RootElement.EnumerateArray();
            else if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                     doc.RootElement.TryGetProperty("modList", out var modList) &&
                     modList.ValueKind == JsonValueKind.Array)
                items = modList.EnumerateArray();

            foreach (var item in items)
            {
                if (item.ValueKind != JsonValueKind.Object) continue;
                if (item.TryGetProperty("modid", out var idEl) && idEl.ValueKind == JsonValueKind.String)
                {
                    var id = idEl.GetString()?.Trim();
                    if (!string.IsNullOrEmpty(id))
                    {
                        primaryId ??= id;
                        modIds.Add(id);
                        parsedAny = true;
                    }
                }
                if (modVersion == null && item.TryGetProperty("version", out var verEl) && verEl.ValueKind == JsonValueKind.String)
                {
                    var v = verEl.GetString()?.Trim();
                    if (!string.IsNullOrEmpty(v) && !v.StartsWith("${", StringComparison.Ordinal))
                        modVersion = v;
                }
            }
        }
        catch { }

        // Многие старые моды 1.12.2 имеют невалидный JSON (неэкранированные переносы строк в description)
        if (!parsedAny)
        {
            foreach (Match m in Regex.Matches(text, @"""modid""\s*:\s*""([^""]+)""", RegexOptions.IgnoreCase))
            {
                var id = m.Groups[1].Value.Trim();
                if (!string.IsNullOrEmpty(id))
                {
                    primaryId ??= id;
                    modIds.Add(id);
                }
            }
            if (modVersion == null)
            {
                var vm = Regex.Match(text, @"""version""\s*:\s*""([^""]+)""", RegexOptions.IgnoreCase);
                if (vm.Success && !vm.Groups[1].Value.Trim().StartsWith("${", StringComparison.Ordinal))
                    modVersion = vm.Groups[1].Value.Trim();
            }
        }
    }

    private static Version ParseModVersion(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return new Version(0, 0);
        var cleaned = Regex.Match(raw, @"\d+(?:\.\d+){0,3}").Value;
        return Version.TryParse(cleaned, out var v) ? v : new Version(0, 0);
    }

    private static string? ReadLatestCrashText(string instanceRoot, string gameRoot)
    {
        var crashReports = new List<FileInfo>();
        var logFiles = new List<FileInfo>();

        foreach (var dir in new[] { instanceRoot, gameRoot }.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var crashDir = Path.Combine(dir, "crash-reports");
            if (Directory.Exists(crashDir))
            {
                foreach (var f in Directory.GetFiles(crashDir, "crash-*.txt"))
                    crashReports.Add(new FileInfo(f));
            }

            foreach (var f in Directory.GetFiles(dir, "hs_err_pid*.log"))
                crashReports.Add(new FileInfo(f));

            var latestLog = Path.Combine(dir, "logs", "latest.log");
            if (File.Exists(latestLog))
                logFiles.Add(new FileInfo(latestLog));
        }

        // Приоритет отдаём именно crash-reports (latest.log перезаписывается на миллисекунды позже, чем пишется crash-report)
        var target = crashReports.OrderByDescending(f => f.LastWriteTimeUtc).FirstOrDefault()
            ?? logFiles.OrderByDescending(f => f.LastWriteTimeUtc).FirstOrDefault();
        if (target == null) return null;

        try
        {
            using var fs = new FileStream(target.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            if (fs.Length <= 262144)
            {
                using var reader = new StreamReader(fs);
                return reader.ReadToEnd();
            }

            // Для очень больших файлов берём начало (заголовок + таблица модов) и хвост
            var headBuf = new byte[131072];
            int headRead = fs.Read(headBuf, 0, headBuf.Length);
            fs.Seek(-131072, SeekOrigin.End);
            var tailBuf = new byte[131072];
            int tailRead = fs.Read(tailBuf, 0, tailBuf.Length);
            return Encoding.UTF8.GetString(headBuf, 0, headRead) + "\n" + Encoding.UTF8.GetString(tailBuf, 0, tailRead);
        }
        catch
        {
            return null;
        }
    }

    private static List<string> ExtractMissingDependenciesFromCrash(string crashText)
    {
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Fabric: requires any version of mod 'fabric-api' / requires version ... of mod 'cloth-config'
        foreach (Match m in Regex.Matches(crashText, @"requires\s+.*?\bof\s+mod\s+'([^']+)'", RegexOptions.IgnoreCase))
            ids.Add(m.Groups[1].Value.Trim());

        // Fabric/Quilt: Install 'modid' or Mod '...' requires 'modid'
        foreach (Match m in Regex.Matches(crashText, @"Install\s+'([a-z0-9_\-]+)'", RegexOptions.IgnoreCase))
            ids.Add(m.Groups[1].Value.Trim());

        // Forge/NeoForge: Mod ID: 'geckolib' / Missing or unsupported mandatory dependencies
        foreach (Match m in Regex.Matches(crashText, @"Mod\s+ID:\s*'([^']+)'", RegexOptions.IgnoreCase))
            ids.Add(m.Groups[1].Value.Trim());

        // Forge language provider: needs language provider kotlinforforge
        foreach (Match m in Regex.Matches(crashText, @"needs\s+language\s+provider\s+([a-z0-9_\-]+)", RegexOptions.IgnoreCase))
            ids.Add(m.Groups[1].Value.Trim());

        // Forge: Mod <x> requires <y> <ver> (исключаем общие слова вроде any/version/mod)
        foreach (Match m in Regex.Matches(crashText, @"Mod\s+[a-z0-9_\-]+\s+requires\s+(?!(?:any|version|mod|a|the|at)\b)([a-z0-9_\-]+)\s+(?:\d|version|or|above)", RegexOptions.IgnoreCase))
            ids.Add(m.Groups[1].Value.Trim());

        return ids.ToList();
    }

    private static List<string> FindCrashingModJarsFromCrash(string crashText, List<ModJarMetadata> metas)
    {
        var culprits = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // 1. Прямые имена .jar файлов в строках Mod File / Mixin / Failure message
        foreach (Match m in Regex.Matches(crashText, @"Mod File:\s*(?:.+[\\/])?([^\r\n\\/:]+\.jar)", RegexOptions.IgnoreCase))
        {
            var fileName = m.Groups[1].Value.Trim();
            var match = metas.FirstOrDefault(x => Path.GetFileName(x.FilePath).Equals(fileName, StringComparison.OrdinalIgnoreCase));
            if (match != null && (match.PrimaryModId == null || !CoreModIds.Contains(match.PrimaryModId)))
                culprits.Add(match.FilePath);
        }

        // 2. Mixin: "from mod <modid>"
        foreach (Match m in Regex.Matches(crashText, @"from\s+mod\s+([a-z0-9_\-]+)", RegexOptions.IgnoreCase))
        {
            var id = m.Groups[1].Value.Trim();
            if (CoreModIds.Contains(id)) continue;
            foreach (var meta in metas.Where(x => x.ModIds.Contains(id)))
                culprits.Add(meta.FilePath);
        }

        // 3. Forge Failure message: "ModName (modid) has failed to load" или "Caught exception from ModName (modid)"
        foreach (Match m in Regex.Matches(crashText, @"\(([a-z0-9_\-]+)\)\s+(?:has failed to load|encountered an error)", RegexOptions.IgnoreCase))
        {
            var id = m.Groups[1].Value.Trim();
            if (CoreModIds.Contains(id)) continue;
            foreach (var meta in metas.Where(x => x.ModIds.Contains(id)))
                culprits.Add(meta.FilePath);
        }

        foreach (Match m in Regex.Matches(crashText, @"Caught exception from .+?\(([a-z0-9_\-]+)\)", RegexOptions.IgnoreCase))
        {
            var id = m.Groups[1].Value.Trim();
            if (CoreModIds.Contains(id)) continue;
            foreach (var meta in metas.Where(x => x.ModIds.Contains(id)))
                culprits.Add(meta.FilePath);
        }

        // 4. Таблица состояний модов Forge 1.12.2: | LCHE | modid | version | ModFile.jar | (любой статус с E = Errored)
        foreach (Match m in Regex.Matches(crashText, @"^\s*\|\s*[ULCHIJAD]*E[ULCHIJAD]*\s*\|\s*([^\s|]+)\s*\|[^|]*\|\s*([^\r\n|]+?\.jar)\s*\|", RegexOptions.IgnoreCase | RegexOptions.Multiline))
        {
            var id = m.Groups[1].Value.Trim();
            var jarName = m.Groups[2].Value.Trim();
            if (!CoreModIds.Contains(id))
            {
                foreach (var meta in metas.Where(x => x.ModIds.Contains(id)))
                    culprits.Add(meta.FilePath);
            }
            var byFile = metas.FirstOrDefault(x => Path.GetFileName(x.FilePath).Equals(jarName, StringComparison.OrdinalIgnoreCase));
            if (byFile != null && (byFile.PrimaryModId == null || !CoreModIds.Contains(byFile.PrimaryModId)))
                culprits.Add(byFile.FilePath);
        }

        // 5. Suspected Mods: ... (modid)
        var suspectedMatch = Regex.Match(crashText, @"Suspected Mods:\s*(.+)");
        if (suspectedMatch.Success)
        {
            foreach (Match m in Regex.Matches(suspectedMatch.Groups[1].Value, @"\(([a-z0-9_\-]+)\)"))
            {
                var id = m.Groups[1].Value.Trim();
                if (CoreModIds.Contains(id)) continue;
                foreach (var meta in metas.Where(x => x.ModIds.Contains(id)))
                    culprits.Add(meta.FilePath);
            }
        }

        return culprits.ToList();
    }

    private static async Task<string?> TryInstallModrinthDependencyAsync(string modId, string mcVersion, string loader, string modsFolder)
    {
        try
        {
            var modrinth = new ModrinthService();
            var slug = KnownModrinthSlugs.TryGetValue(modId, out var mapped) ? mapped : modId.Replace('_', '-');

            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("KSLauncher/0.4.10");

            // Сначала пробуем прямой проект по slug
            var directUrl = $"https://api.modrinth.com/v2/project/{Uri.EscapeDataString(slug)}";
            var resp = await http.GetAsync(directUrl);
            ModrinthProject? project = null;

            if (resp.IsSuccessStatusCode)
            {
                using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
                var root = doc.RootElement;
                project = new ModrinthProject(
                    root.GetProperty("id").GetString() ?? slug,
                    root.GetProperty("slug").GetString() ?? slug,
                    root.GetProperty("title").GetString() ?? slug,
                    "",
                    0,
                    "mod");
            }
            else
            {
                var hits = await modrinth.SearchAsync(modId, "mod", loader, mcVersion);
                project = hits.FirstOrDefault(h =>
                    h.Slug.Equals(slug, StringComparison.OrdinalIgnoreCase) ||
                    h.Slug.Equals(modId, StringComparison.OrdinalIgnoreCase));
            }

            if (project == null) return null;

            var instanceDir = Directory.GetParent(modsFolder)?.FullName ?? modsFolder;
            var res = await modrinth.InstallAsync(project, "mod", loader, mcVersion, instanceDir);
            return res.FileName;
        }
        catch
        {
            return null;
        }
    }

    private static void ArchiveResolvedCrashLogs(string dir)
    {
        try
        {
            var crashDir = Path.Combine(dir, "crash-reports");
            var resolvedDir = Path.Combine(crashDir, "_resolved");
            if (Directory.Exists(crashDir))
            {
                foreach (var file in Directory.GetFiles(crashDir, "crash-*.txt"))
                {
                    Directory.CreateDirectory(resolvedDir);
                    var dest = Path.Combine(resolvedDir, Path.GetFileName(file));
                    File.Move(file, dest, overwrite: true);
                }
            }

            foreach (var errLog in Directory.GetFiles(dir, "hs_err_pid*.log"))
            {
                Directory.CreateDirectory(resolvedDir);
                var dest = Path.Combine(resolvedDir, Path.GetFileName(errLog));
                File.Move(errLog, dest, overwrite: true);
            }

            var latestLog = Path.Combine(dir, "logs", "latest.log");
            if (File.Exists(latestLog))
            {
                var repairedLog = Path.Combine(dir, "logs", "latest.repaired.log");
                File.Move(latestLog, repairedLog, overwrite: true);
            }
        }
        catch { }
    }

    private static void ConfigureLanguage(string instanceRoot, string? language)
    {
        if (string.IsNullOrWhiteSpace(language)) return;
        var langCode = language.ToLowerInvariant() switch
        {
            "ru" or "russian" or "русский" => "ru_ru",
            "en" or "english" or "английский" => "en_us",
            _ => language
        };

        var optionsPath = Path.Combine(instanceRoot, "options.txt");
        try
        {
            if (File.Exists(optionsPath))
            {
                var lines = File.ReadAllLines(optionsPath).ToList();
                var found = false;
                for (int i = 0; i < lines.Count; i++)
                {
                    if (lines[i].StartsWith("lang:", StringComparison.OrdinalIgnoreCase))
                    {
                        lines[i] = $"lang:{langCode}";
                        found = true;
                        break;
                    }
                }
                if (!found) lines.Add($"lang:{langCode}");
                File.WriteAllLines(optionsPath, lines);
            }
            else
            {
                File.WriteAllText(optionsPath, $"lang:{langCode}\n");
            }
        }
        catch { }
    }

    private static void ConfigureChunkPerformance(string instanceRoot)
    {
        var optionsPath = Path.Combine(instanceRoot, "options.txt");
        try
        {
            var lines = File.Exists(optionsPath)
                ? File.ReadAllLines(optionsPath).ToList()
                : new List<string>();

            // prioritizeChunkUpdates:0 = Threaded (многопоточная асинхронная прогрузка чанков без просадок FPS)
            var idx = lines.FindIndex(l => l.StartsWith("prioritizeChunkUpdates:", StringComparison.OrdinalIgnoreCase));
            if (idx >= 0)
                lines[idx] = "prioritizeChunkUpdates:0";
            else
                lines.Add("prioritizeChunkUpdates:0");

            File.WriteAllLines(optionsPath, lines);
        }
        catch { }
    }

    /// <summary>
    /// Автоматически отключает несовместимые или сломанные моды перед запуском (перемещает в _disabled_mods).
    /// </summary>
    private static void AutoRemoveIncompatibleMods(string instanceRoot, Action<string>? log = null)
    {
        var modsFolder = Path.Combine(instanceRoot, "mods");
        if (!Directory.Exists(modsFolder)) return;

        var incompatiblePatterns = new[]
        {
            // VanillaFix — несовместим с Mixin 0.8.5+, вызывает IllegalAccessError: MixinProcessor
            "VanillaFix-*.jar",
            // visualclaiming — требует отсутствующий мод Visual Ores (hellfall.visualores)
            "visualclaiming-*.jar",
            // topextras — несовместим с установленной версией The One Probe
            "topextras-*.jar",
        };

        var disabledFolder = Path.Combine(instanceRoot, "_disabled_mods");

        foreach (var pattern in incompatiblePatterns)
        {
            foreach (var file in Directory.GetFiles(modsFolder, pattern))
            {
                var name = Path.GetFileName(file);
                if (DisableModFile(file, disabledFolder))
                {
                    log?.Invoke($"[Авто-исправление] Отключён несовместимый мод: {name}");
                }
            }
        }
    }

    public async Task<IntegrityReport> CheckIntegrityAsync(
        string instanceRoot,
        string instanceName,
        string version,
        string loader,
        Action<string>? onProgress = null,
        CancellationToken ct = default)
    {
        onProgress?.Invoke($"Подготовка проверки {version} ({loader})...");
        Directory.CreateDirectory(instanceRoot);
        var path = CreateMinecraftPath(instanceRoot);
        var gameRoot = path.BasePath;
        var launcher = new MinecraftLauncher(MinecraftLauncherParameters.CreateDefault(path));

        onProgress?.Invoke("Проверка метаданных версии и загрузчика...");
        var launchVersionId = await ResolveOrInstallVersionIdAsync(version, loader, path, launcher);

        var iVersion = await launcher.GetVersionAsync(launchVersionId, ct);
        onProgress?.Invoke("Сбор списка библиотек, нативов (OpenAL) и ресурсов...");
        var files = (await launcher.ExtractFiles(iVersion, ct))
            .Where(f => !string.IsNullOrWhiteSpace(f.Path))
            .GroupBy(f => f.Path, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .ToList();

        var issues = new System.Collections.Concurrent.ConcurrentBag<IntegrityIssue>();
        int total = files.Count;
        int checkedCount = 0;

        await Parallel.ForEachAsync(files, new ParallelOptions { MaxDegreeOfParallelism = 6, CancellationToken = ct }, (file, token) =>
        {
            var cur = Interlocked.Increment(ref checkedCount);
            if (cur == 1 || cur % 150 == 0 || cur == total)
                onProgress?.Invoke($"Проверка целостности файлов ({cur}/{total})...");

            var category = ClassifyGameFile(file, path);
            var fileName = !string.IsNullOrWhiteSpace(file.Name) ? file.Name : Path.GetFileName(file.Path);
            var relPath = TryMakeRelative(gameRoot, file.Path);

            if (!File.Exists(file.Path))
            {
                issues.Add(new IntegrityIssue(category, fileName, relPath, file.Path, "Отсутствует", file.Url, file.Hash, file.Size));
                return ValueTask.CompletedTask;
            }

            try
            {
                var fi = new FileInfo(file.Path);
                if (fi.Length == 0 || (file.Size > 0 && fi.Length != file.Size))
                {
                    issues.Add(new IntegrityIssue(category, fileName, relPath, file.Path,
                        fi.Length == 0 ? "Пустой файл (0 Б)" : $"Неверный размер ({fi.Length} / {file.Size} Б)",
                        file.Url, file.Hash, file.Size));
                    return ValueTask.CompletedTask;
                }

                // Для библиотек, нативов (OpenAL и др.) и client.jar проверяем точный SHA-1 хэш
                bool verifyHash = !string.IsNullOrWhiteSpace(file.Hash) &&
                    (category.Contains("Библиотека", StringComparison.Ordinal) ||
                     category.Contains("OpenAL", StringComparison.Ordinal) ||
                     category.Contains("Клиент", StringComparison.Ordinal) ||
                     fi.Length <= 2 * 1024 * 1024);
                if (verifyHash)
                {
                    using var fs = new FileStream(file.Path, FileMode.Open, FileAccess.Read, FileShare.Read);
                    var actualHash = Convert.ToHexString(SHA1.HashData(fs));
                    if (!actualHash.Equals(file.Hash, StringComparison.OrdinalIgnoreCase))
                    {
                        issues.Add(new IntegrityIssue(category, fileName, relPath, file.Path,
                            "Повреждён (ошибка SHA-1)", file.Url, file.Hash, file.Size));
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                issues.Add(new IntegrityIssue(category, fileName, relPath, file.Path, $"Нечитаемый файл: {ex.Message}", file.Url, file.Hash, file.Size));
            }

            return ValueTask.CompletedTask;
        });

        var orderedIssues = issues
            .OrderByDescending(i => i.FileName.Contains("openal", StringComparison.OrdinalIgnoreCase) || i.RelativePath.Contains("openal", StringComparison.OrdinalIgnoreCase))
            .ThenBy(i => i.Category)
            .ThenBy(i => i.FileName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        // Проверяем распакованные нативные библиотеки OpenAL в папке natives этой версии
        bool usesOpenAl = files.Any(f =>
            (f.Name?.Contains("openal", StringComparison.OrdinalIgnoreCase) ?? false) ||
            (f.Path?.Contains("openal", StringComparison.OrdinalIgnoreCase) ?? false) ||
            (f.Path?.Contains("lwjgl-platform", StringComparison.OrdinalIgnoreCase) ?? false));
        if (usesOpenAl)
        {
            var nativeDir = path.GetNativePath(launchVersionId);
            bool hasExtractedOpenAl = Directory.Exists(nativeDir) &&
                Directory.EnumerateFiles(nativeDir, "*OpenAL*.dll", SearchOption.AllDirectories).Any();
            bool openAlJarBroken = orderedIssues.Any(i =>
                i.FileName.Contains("openal", StringComparison.OrdinalIgnoreCase) ||
                i.RelativePath.Contains("openal", StringComparison.OrdinalIgnoreCase));
            if (!hasExtractedOpenAl && !openAlJarBroken)
            {
                orderedIssues.Insert(0, new IntegrityIssue(
                    "Нативы / OpenAL",
                    "OpenAL64.dll / OpenAL.dll",
                    TryMakeRelative(gameRoot, nativeDir),
                    nativeDir,
                    "Не распакована нативная библиотека OpenAL",
                    null, null, 0, IsNativeExtract: true));
            }
        }

        return new IntegrityReport(instanceName, version, loader, launchVersionId, gameRoot, total, orderedIssues, iVersion, files);
    }

    public async Task<(int FixedCount, List<string> FailedFiles)> DownloadMissingFilesAsync(
        IntegrityReport report,
        string instanceRoot,
        Action<string, double>? onProgress = null,
        CancellationToken ct = default)
    {
        var path = CreateMinecraftPath(instanceRoot);
        var launcher = new MinecraftLauncher(MinecraftLauncherParameters.CreateDefault(path));

        var toDownload = report.Issues.Where(i => !i.IsNativeExtract && !string.IsNullOrWhiteSpace(i.Url)).ToList();
        int total = toDownload.Count;
        int done = 0;
        int fixedCount = 0;
        var failed = new System.Collections.Concurrent.ConcurrentBag<string>();

        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(45) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("KSLauncher/0.4.10");

        await Parallel.ForEachAsync(toDownload, new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = ct }, async (issue, token) =>
        {
            var idx = Interlocked.Increment(ref done);
            var pct = total > 0 ? (double)idx / total * 95.0 : 95.0;
            onProgress?.Invoke($"Скачивание ({idx}/{total}): {issue.FileName}", pct);

            var ok = await DownloadWithMirrorsAsync(http, issue, token);
            if (ok)
                Interlocked.Increment(ref fixedCount);
            else
                failed.Add($"{issue.FileName} ({issue.RelativePath})");
        });

        // Извлекаем нативные библиотеки (включая OpenAL64.dll / OpenAL32.dll) из скачанных JAR
        onProgress?.Invoke("Распаковка нативных библиотек (OpenAL и др.)...", 97);
        if (report.ParsedVersion != null)
        {
            try
            {
                launcher.NativeLibraryExtractor.Extract(path, report.ParsedVersion, launcher.RulesContext);
            }
            catch { }

            // Дополнительная прямая распаковка OpenAL DLL на случай, если стандартный extractor пропустил архив
            EnsureOpenAlNativesExtracted(path, report.LaunchVersionId, report.AllFiles, ref fixedCount);
        }

        onProgress?.Invoke("Готово!", 100);
        return (fixedCount, failed.ToList());
    }

    private static async Task<bool> DownloadWithMirrorsAsync(HttpClient http, IntegrityIssue issue, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(issue.Url)) return false;
        var parentDir = Path.GetDirectoryName(issue.FullPath);
        if (!string.IsNullOrEmpty(parentDir))
            Directory.CreateDirectory(parentDir);

        var tempPath = issue.FullPath + $".{Guid.NewGuid():N}.tmp";
        try
        {
            if (File.Exists(issue.FullPath))
            {
                try { File.Delete(issue.FullPath); } catch { }
            }

            foreach (var mirrorUrl in BuildMirrorUrls(issue.Url))
            {
                for (int attempt = 0; attempt < 2; attempt++)
                {
                    try
                    {
                        using var resp = await http.GetAsync(mirrorUrl, HttpCompletionOption.ResponseHeadersRead, ct);
                        if (!resp.IsSuccessStatusCode) continue;

                        await using (var src = await resp.Content.ReadAsStreamAsync(ct))
                        await using (var dst = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None))
                        {
                            await src.CopyToAsync(dst, ct);
                        }

                        var fi = new FileInfo(tempPath);
                        if (fi.Length == 0 || (issue.ExpectedSize > 0 && fi.Length != issue.ExpectedSize))
                            continue;

                        if (!string.IsNullOrWhiteSpace(issue.ExpectedHash))
                        {
                            await using var fs = new FileStream(tempPath, FileMode.Open, FileAccess.Read, FileShare.Read);
                            var actual = Convert.ToHexString(SHA1.HashData(fs));
                            if (!actual.Equals(issue.ExpectedHash, StringComparison.OrdinalIgnoreCase))
                                continue;
                        }

                        File.Move(tempPath, issue.FullPath, overwrite: true);
                        return true;
                    }
                    catch (OperationCanceledException) { throw; }
                    catch
                    {
                        await Task.Delay(350, ct);
                    }
                }
            }
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                try { File.Delete(tempPath); } catch { }
            }
        }

        return false;
    }

    public static IReadOnlyList<string> BuildMirrorUrls(string primaryUrl)
    {
        var urls = new List<string> { primaryUrl };
        if (primaryUrl.StartsWith("https://libraries.minecraft.net/", StringComparison.OrdinalIgnoreCase))
        {
            var rel = primaryUrl["https://libraries.minecraft.net/".Length..];
            urls.Add($"https://repo1.maven.org/maven2/{rel}");
            urls.Add($"https://bmclapi2.bangbang93.com/maven/{rel}");
            urls.Add($"https://maven.fabricmc.net/{rel}");
        }
        else if (primaryUrl.StartsWith("https://resources.download.minecraft.net/", StringComparison.OrdinalIgnoreCase))
        {
            var rel = primaryUrl["https://resources.download.minecraft.net/".Length..];
            urls.Add($"https://bmclapi2.bangbang93.com/assets/{rel}");
        }
        else if (primaryUrl.StartsWith("https://piston-data.mojang.com/", StringComparison.OrdinalIgnoreCase))
        {
            var rel = primaryUrl["https://piston-data.mojang.com/".Length..];
            urls.Add($"https://bmclapi2.bangbang93.com/{rel}");
        }
        else if (primaryUrl.StartsWith("https://launcher.mojang.com/", StringComparison.OrdinalIgnoreCase))
        {
            var rel = primaryUrl["https://launcher.mojang.com/".Length..];
            urls.Add($"https://bmclapi2.bangbang93.com/{rel}");
        }
        return urls;
    }

    private static void EnsureOpenAlNativesExtracted(MinecraftPath path, string launchVersionId, List<GameFile> files, ref int fixedCount)
    {
        try
        {
            var nativeDir = path.GetNativePath(launchVersionId);
            Directory.CreateDirectory(nativeDir);
            if (Directory.EnumerateFiles(nativeDir, "*OpenAL*.dll", SearchOption.AllDirectories).Any())
                return;

            var candidateJars = files
                .Select(f => f.Path)
                .Where(p => !string.IsNullOrWhiteSpace(p) && File.Exists(p) &&
                            (p.Contains("openal", StringComparison.OrdinalIgnoreCase) ||
                             p.Contains("lwjgl-platform", StringComparison.OrdinalIgnoreCase)) &&
                            p.EndsWith(".jar", StringComparison.OrdinalIgnoreCase))
                .Distinct(StringComparer.OrdinalIgnoreCase);

            foreach (var jarPath in candidateJars)
            {
                using var zip = ZipFile.OpenRead(jarPath);
                foreach (var entry in zip.Entries)
                {
                    if (!entry.Name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ||
                        !entry.Name.Contains("OpenAL", StringComparison.OrdinalIgnoreCase))
                        continue;

                    var outPath = Path.Combine(nativeDir, entry.Name);
                    entry.ExtractToFile(outPath, overwrite: true);
                    fixedCount++;
                }
            }
        }
        catch { }
    }

    private static async Task<string> ResolveOrInstallVersionIdAsync(string version, string loader, MinecraftPath path, MinecraftLauncher launcher)
    {
        var lower = loader.ToLowerInvariant();
        if (lower == "vanilla")
        {
            var jsonPath = path.GetVersionJsonPath(version);
            if (!File.Exists(jsonPath))
            {
                var meta = await launcher.GetVersionAsync(version);
                return meta.Id;
            }
            return version;
        }

        if (Directory.Exists(path.Versions))
        {
            var match = Directory.GetDirectories(path.Versions)
                .Select(Path.GetFileName)
                .Where(n => !string.IsNullOrWhiteSpace(n) &&
                            n!.Contains(version, StringComparison.OrdinalIgnoreCase) &&
                            n.Contains(lower, StringComparison.OrdinalIgnoreCase) &&
                            IsInstalledVersionValid(path, n))
                .FirstOrDefault();
            if (!string.IsNullOrWhiteSpace(match))
                return match!;
        }

        return await InstallLoaderAsync(version, loader, path, launcher);
    }

    private static string ClassifyGameFile(GameFile file, MinecraftPath path)
    {
        var p = file.Path ?? "";
        var n = file.Name ?? "";
        if (n.Contains("openal", StringComparison.OrdinalIgnoreCase) ||
            p.Contains("openal", StringComparison.OrdinalIgnoreCase) ||
            n.Contains("native", StringComparison.OrdinalIgnoreCase) ||
            p.Contains("natives-windows", StringComparison.OrdinalIgnoreCase))
            return "Нативы / OpenAL";
        if (!string.IsNullOrEmpty(path.Library) && p.StartsWith(path.Library, StringComparison.OrdinalIgnoreCase))
            return "Библиотека";
        if (!string.IsNullOrEmpty(path.Versions) && p.StartsWith(path.Versions, StringComparison.OrdinalIgnoreCase))
            return "Клиент / Версия";
        if ((!string.IsNullOrEmpty(path.Assets) && p.StartsWith(path.Assets, StringComparison.OrdinalIgnoreCase)) ||
            (!string.IsNullOrEmpty(path.Resource) && p.StartsWith(path.Resource, StringComparison.OrdinalIgnoreCase)))
            return "Ресурсы / Ассеты";
        return "Файл игры";
    }

    private static string TryMakeRelative(string root, string target)
    {
        try { return Path.GetRelativePath(root, target); }
        catch { return target; }
    }
}
