using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Shopee.Core.Infrastructure;
using Shopee.Modules.MultiBrave;

namespace OpenMultiBraveLauncherV3;

internal static class BraveProfileManager
{
    /// <summary>
    /// Thư mục profile của instance — LUÔN nằm trong persistent-data (bền) để GIỮ cookie login
    /// Shopee qua các phiên app. Trước đây profile Shopee sống ở runtime-sessions (xoá mỗi
    /// phiên) → mất login → mỗi lần mở phải tự đăng nhập lại → Shopee coi là thiết bị lạ và bắn captcha.
    /// Dùng chung cho EnsureProfile + ResolveProfileRoot + "mở thư mục profile" để 3 nơi luôn khớp.
    /// </summary>
    public static DirectoryInfo GetProfileRootDirectory(InstanceConfig config)
    {
        config.EnsureProfileRelativePath();
        var rootBase = AppSession.ResolvePersistentDataPath();
        return new DirectoryInfo(
            Path.Combine(rootBase, config.ProfileRelativePath.Replace('/', Path.DirectorySeparatorChar)));
    }

    public static DirectoryInfo EnsureProfile(DirectoryInfo sourceUserData, InstanceConfig config, Action<string>? log = null)
    {
        var profileRoot = GetProfileRootDirectory(config);
        var targetDefault = new DirectoryInfo(Path.Combine(profileRoot.FullName, "Default"));

        var sourceDefault = new DirectoryInfo(Path.Combine(sourceUserData.FullName, "Default"));
        if (!sourceDefault.Exists)
            throw new DirectoryNotFoundException($"Khong tim thay profile Default: {sourceDefault.FullName}");

        if (config.CreateNewProfileOnNextStart || !targetDefault.Exists)
        {
            if (profileRoot.Exists)
            {
                try
                {
                    Directory.Delete(profileRoot.FullName, recursive: true);
                }
                catch
                {
                    foreach (var f in Directory.EnumerateFiles(profileRoot.FullName, "*", SearchOption.AllDirectories))
                    {
                        try { File.SetAttributes(f, FileAttributes.Normal); } catch { }
                    }
                    Directory.Delete(profileRoot.FullName, recursive: true);
                }
            }

            profileRoot.Create();
            targetDefault.Create();
            CopyExtensionState(sourceDefault, targetDefault);
            config.CreateNewProfileOnNextStart = false;
            log?.Invoke("Da tao profile moi tu User Data mau.");
        }
        else
        {
            profileRoot.Create();
            log?.Invoke("Toi se dung profile hien co.");
        }

        return profileRoot;
    }

    public static void PrepareProfileForLaunch(string profileRoot)
    {
        ClearCopiedExtensionInstallState(profileRoot);
        ClearHeavyReusableCaches(profileRoot);
        // Gộp về Core: dọn cache runtime (SW/Code Cache/Cache/GPUCache) + trạng thái phiên/tab + đánh dấu
        // thoát sạch. Thứ tự với ClearHeavyReusableCaches không quan trọng (khác hạng mục file).
        Shopee.Core.Browser.BraveCachePolicy.PrepareProfileForLaunch(
            profileRoot,
            Shopee.Core.Browser.ProfileLaunchPrep.ClearRuntimeCache
            | Shopee.Core.Browser.ProfileLaunchPrep.ClearSessionRestore
            | Shopee.Core.Browser.ProfileLaunchPrep.MarkCleanShutdown);
    }

    /// <summary>Xoá các thư mục cache NẶNG, tái tạo được, KHÔNG chứa cookie/đăng nhập (Default\Cache, GPUCache,
    /// Safe Browsing, component_crx_cache, shader/Dawn cache…) trước mỗi lần launch → profile bền không phình
    /// dần qua các phiên chạy dài. Cookie (Default\Network\Cookies) + Local State GIỮ NGUYÊN nên không mất
    /// login/không tăng captcha. Dùng CHUNG danh sách với StartupJanitor (BraveCachePolicy) để không lệch nhau.</summary>
    private static void ClearHeavyReusableCaches(string profileRoot)
    {
        Shopee.Core.Browser.BraveCachePolicy.PruneProfileCache(profileRoot);
    }

    public static string BuildBraveArguments(
        int cdpPort,
        string userDataDir,
        string? proxyServer,
        Action<string>? log = null,
        string? sourceUserData = null,
        bool loadRunnerExtension = true,
        RunnerMode mode = RunnerMode.Harvest)
    {
        var profile = RunnerModeProfile.For(mode);
        // Khối 6 cờ nền cửa sổ (BraveArgs.Window) + remote-debugging-port, rồi cờ RIÊNG scrape giữ nguyên thứ tự gốc.
        var parts = Shopee.Toolkit.Browser.BraveArgs.Window(userDataDir)
            .RemoteDebuggingPort(cdpPort)

            // GIỮ CỬA SỔ NỀN LUÔN HOẠT ĐỘNG. Khi chạy nhiều instance, mở/đưa cửa sổ instance khác lên
            // trước làm các cửa sổ còn lại bị che (occluded)/chạy nền → Brave bóp timer + renderer +
            // service worker → scrape "đứng hình" (đúng triệu chứng: kẹt lúc mở sang instance khác).
            // Các cờ dưới tắt toàn bộ cơ chế tiết kiệm tài nguyên đó để mọi instance scrape song song ổn định.
            .Add("--disable-background-timer-throttling")
            .Add("--disable-backgrounding-occluded-windows")
            .Add("--disable-renderer-backgrounding")
            // DisableLoadExtensionCommandLineSwitch: Brave/Chrome 137+ MẶC ĐỊNH chặn --load-extension
            // → extension "Shopee Data Runner" KHÔNG load. Tắt feature này để --load-extension hoạt động lại.
            .DisableFeatures("CalculateNativeWinOcclusion", "IntensiveWakeUpThrottling", "DisableLoadExtensionCommandLineSwitch")
            // Chặn cache phình khi 24 cửa sổ chạy song song (profile bền → cache không tự dọn). Xem BraveCachePolicy.
            .DiskCacheLimit();
        if (!string.IsNullOrWhiteSpace(proxyServer))
        {
            // (localhost/127.* Chromium tự bypass mặc định nên API dữ liệu local 127.0.0.1 vẫn đi thẳng.)
            parts.Add($"--proxy-server={proxyServer}");
        }

        string? runnerPath = null;
        if (loadRunnerExtension)
        {
            runnerPath = RunnerExtensionPaths.ResolveLoadDirectory(mode);
            if (runnerPath is null)
                throw new InvalidOperationException(
                    $"Không tìm thấy extension '{profile.ExtensionDisplayName}' (thiếu background.js). " +
                    $"Cần có thư mục 'extensions/{profile.ExtensionFolder}/' cạnh app (đã bundle) hoặc trong repo.");
        }

        var extPaths = CollectExtensionLoadPaths(runnerPath);

        if (extPaths.Count > 0)
            parts.Add($"--load-extension=\"{string.Join(",", extPaths)}\"");

        return parts.Build();
    }

    private static List<string> CollectExtensionLoadPaths(string? runnerPath)
    {
        var paths = new List<string>();
        if (runnerPath is not null)
            paths.Add(runnerPath);
        return paths;
    }

    private static void CopyExtensionState(DirectoryInfo src, DirectoryInfo dst)
    {
        foreach (var file in new[] { "Preferences", "Secure Preferences", "Bookmarks" })
        {
            var s = Path.Combine(src.FullName, file);
            var d = Path.Combine(dst.FullName, file);
            if (File.Exists(s))
                File.Copy(s, d, overwrite: true);
        }

        SanitizeCopiedExtensionPreferences(Path.Combine(dst.FullName, "Preferences"));
        SanitizeCopiedExtensionPreferences(Path.Combine(dst.FullName, "Secure Preferences"));
    }

    private static void ClearCopiedExtensionInstallState(string profileRoot)
    {
        var defaultDir = Path.Combine(profileRoot, "Default");
        foreach (var dir in new[]
        {
            "Extensions",
            "Extension Rules",
            "Extension State",
            "Managed Extension State",
            "Sync Extension Settings",
        })
        {
            DeleteDirectoryQuietly(Path.Combine(defaultDir, dir));
        }

        SanitizeCopiedExtensionPreferences(Path.Combine(defaultDir, "Preferences"));
        SanitizeCopiedExtensionPreferences(Path.Combine(defaultDir, "Secure Preferences"));
    }

    private static void SanitizeCopiedExtensionPreferences(string fileName)
    {
        if (!File.Exists(fileName))
            return;

        try
        {
            var root = JsonNode.Parse(File.ReadAllText(fileName)) as JsonObject;
            if (root is null)
                return;

            var extensions = root["extensions"] as JsonObject;
            if (extensions is null)
            {
                extensions = new JsonObject();
                root["extensions"] = extensions;
            }

            extensions.Remove("alerts");
            extensions.Remove("chrome_url_overrides");
            extensions.Remove("commands");
            extensions.Remove("last_chrome_version");
            extensions.Remove("pinned_extensions");
            extensions.Remove("settings");
            extensions.Remove("toolbar");

            var ui = extensions["ui"] as JsonObject;
            if (ui is null)
            {
                ui = new JsonObject();
                extensions["ui"] = ui;
            }

            ui["developer_mode"] = true;

            if (root["protection"] is JsonObject protection &&
                protection["macs"] is JsonObject macs)
            {
                macs.Remove("extensions");
            }

            File.WriteAllText(
                fileName,
                root.ToJsonString(new JsonSerializerOptions { WriteIndented = false }),
                Encoding.UTF8);
        }
        catch
        {
        }
    }

    private static void DeleteDirectoryQuietly(string path)
    {
        if (!Directory.Exists(path))
            return;

        try
        {
            foreach (var f in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
            {
                try { File.SetAttributes(f, FileAttributes.Normal); } catch { }
            }

            Directory.Delete(path, recursive: true);
        }
        catch
        {
        }
    }
}
