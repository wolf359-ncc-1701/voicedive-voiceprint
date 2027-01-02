using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using VoiceDive.Core;

namespace VoiceDive.Platform.Windows;

public sealed record IndexedApp(string Id, string Name, IReadOnlyList<string> Aliases, string Source);

/// <summary>Only launches a validated executable or registered application from the last inventory.</summary>
public sealed class AppIndex
{
    private sealed record Entry(IndexedApp App, string Target, bool Packaged);
    private sealed record Inventory(Entry[] Entries, IReadOnlyList<IndexedApp> Apps);
    private volatile Inventory inventory = new([], []);
    public IReadOnlyList<IndexedApp> Apps => inventory.Apps;
    private static readonly StringComparer IgnoreCase = StringComparer.OrdinalIgnoreCase;
    private static readonly IReadOnlyDictionary<string, string[]> Common = new Dictionary<string, string[]>(IgnoreCase)
    {
        ["msedge"] = ["Edge", "Microsoft Edge", "微软浏览器", "边缘浏览器"],
        ["chrome"] = ["Chrome", "Google Chrome", "谷歌浏览器"],
        ["firefox"] = ["Firefox", "火狐", "火狐浏览器"],
        ["notepad"] = ["记事本", "Notepad"], ["explorer"] = ["文件资源管理器", "文件管理器", "Explorer"],
        ["calc"] = ["计算器", "Calculator"], ["winword"] = ["Word"], ["powerpnt"] = ["PowerPoint", "PPT"],
        ["code"] = ["VS Code", "Visual Studio Code"], ["wechat"] = ["微信", "WeChat"],
        ["weixin"] = ["微信", "WeChat"], ["ms-teams"] = ["Teams"], ["wt"] = ["终端", "Windows Terminal"]
    };

    public Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var worker = new Thread(() =>
        {
            try
            {
                var entries = Collect(cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                inventory = new Inventory(entries, Array.AsReadOnly(entries.Select(e => e.App).ToArray()));
                done.TrySetResult();
            }
            catch (OperationCanceledException) { done.TrySetCanceled(cancellationToken); }
            catch (Exception e) { done.TrySetException(e); }
        }) { Name = "VoiceDive application index", IsBackground = true };
        worker.SetApartmentState(ApartmentState.STA);
        worker.Start();
        return done.Task;
    }

    public IndexedApp? Resolve(string query) => Match(Apps, query);

    public static IndexedApp? Match(IEnumerable<IndexedApp> choices, string query)
    {
        if (string.IsNullOrWhiteSpace(query) || query.Length > 200) return null;
        var key = Normalize(query);
        if (key.Length == 0) return null;
        var ranked = choices.Select(app => (App: app,
            Rank: IgnoreCase.Equals(app.Id, query) ? 4 : Normalize(app.Name) == key ? 3 :
                app.Aliases.Any(a => Normalize(a) == key) ? 2 :
                key.Length >= 3 && Normalize(app.Name).StartsWith(key, StringComparison.Ordinal) ? 1 : 0))
            .Where(x => x.Rank > 0).OrderByDescending(x => x.Rank).Take(2).ToArray();
        return ranked.Length == 1 || ranked.Length == 2 && ranked[0].Rank > ranked[1].Rank ? ranked[0].App : null;
    }

    private static string Normalize(string s) => string.Concat(s.Normalize(NormalizationForm.FormKC)
        .Where(c => !char.IsWhiteSpace(c) && c is not '-' and not '_' and not '.')).ToUpperInvariant();

    private static bool SafeExe(string path)
    {
        if (path.Length < 7 || !char.IsAsciiLetter(path[0]) || path[1] != ':' || path[2] != '\\' ||
            path.IndexOf(':', 2) >= 0 || !path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ||
            !Path.IsPathFullyQualified(path) || !File.Exists(path)) return false;
        var file = Path.GetFileNameWithoutExtension(path);
        return !Gate.IsHidden(file) && !Regex.IsMatch(file, @"(?i)^(unins|uninstall|setup|update(?:r)?$|install(?:er)?$|msiexec$|rundll32$|regsvr32$|mshta$|wscript$|cscript$)");
    }

    private static bool IsAppId(string target) =>
        Regex.IsMatch(target, @"\A[A-Za-z0-9._-]+_[A-Za-z0-9]+![A-Za-z0-9._-]+\z");

    private static Entry[] Collect(CancellationToken ct)
    {
        var map = new Dictionary<string, Entry>(IgnoreCase);
        void Add(string? name, string? path, string source, bool packaged = false)
        {
            ct.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(path) ||
                name.Length > 160 || name.Any(char.IsControl) || Gate.IsHidden(name, name)) return;
            string target = packaged ? path : Environment.ExpandEnvironmentVariables(path.Trim().Trim('"'));
            if (packaged ? !IsAppId(target) || Gate.IsHidden(target, target) : !SafeExe(target)) return;
            if (!packaged) target = Path.GetFullPath(target);
            var identity = (packaged ? "app:" : "exe:") + target;
            var file = packaged ? name : Path.GetFileNameWithoutExtension(target);
            var aliases = new HashSet<string>(IgnoreCase) { name, file };
            if (Common.TryGetValue(file, out var more)) aliases.UnionWith(more);
            if (map.TryGetValue(identity, out var previous))
            {
                aliases.UnionWith(previous.App.Aliases);
                map[identity] = previous with { App = previous.App with { Aliases = aliases.Order(IgnoreCase).ToArray() } };
                return;
            }
            var stable = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity.ToUpperInvariant())));
            map.Add(identity, new Entry(new IndexedApp("app-" + stable[..24], name, aliases.Order(IgnoreCase).ToArray(), source), target, packaged));
        }

        foreach (var name in new[] { "notepad", "calc", "explorer" })
        {
            var folder = name == "explorer" ? Environment.SpecialFolder.Windows : Environment.SpecialFolder.System;
            Add(name, Path.Combine(Environment.GetFolderPath(folder), name + ".exe"), "Windows");
        }

        // A shortcut may contain a command, URL, script, uninstall switch, or run-as verb.
        // Index only plain local executable targets. Never replay shortcut arguments.
        WithCom("WScript.Shell", shell =>
        {
            foreach (var menu in new[] { Environment.SpecialFolder.Programs, Environment.SpecialFolder.CommonPrograms })
            {
                var folder = Environment.GetFolderPath(menu);
                if (!Directory.Exists(folder)) continue;
                var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true,
                    MaxRecursionDepth = 10, AttributesToSkip = FileAttributes.ReparsePoint };
                foreach (var link in Directory.EnumerateFiles(folder, "*.lnk", options))
                {
                    ct.ThrowIfCancellationRequested();
                    TryRead(() =>
                    {
                        object shortcut = shell.CreateShortcut(link);
                        try
                        {
                            dynamic record = shortcut;
                            if (string.IsNullOrWhiteSpace((string?)record.Arguments))
                                Add(Path.GetFileNameWithoutExtension(link), (string?)record.TargetPath, "Start menu");
                        }
                        finally { Release(shortcut); }
                    });
                }
            }
        });

        foreach (var hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        foreach (bool paths in new[] { true, false })
        {
            ct.ThrowIfCancellationRequested();
            TryRead(() =>
            {
                using var baseKey = RegistryKey.OpenBaseKey(hive, view);
                using var parent = baseKey.OpenSubKey(paths ? @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths"
                    : @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall");
                if (parent == null) return;
                foreach (var id in parent.GetSubKeyNames())
                {
                    ct.ThrowIfCancellationRequested();
                    TryRead(() =>
                    {
                        using var key = parent.OpenSubKey(id);
                        if (key == null) return;
                        if (paths) Add(Path.GetFileNameWithoutExtension(id), key.GetValue(null) as string, "App Paths");
                        else if (key.GetValue("DisplayIcon") is string icon && key.GetValue("DisplayName") is string display)
                            Add(display, Regex.Replace(icon, @",\s*-?\d+\s*$", ""), "Installed apps");
                    });
                }
            });
        }

        WithCom("Shell.Application", shell =>
        {
            object? folder = shell.NameSpace("shell:AppsFolder");
            if (folder == null) return;
            object? items = null;
            try
            {
                items = ((dynamic)folder).Items();
                int count = ((dynamic)items).Count;
                for (int i = 0; i < count; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    TryRead(() =>
                    {
                        object? item = ((dynamic)items).Item(i);
                        if (item == null) return;
                        try
                        {
                            dynamic record = item;
                            string? id = record.ExtendedProperty("System.AppUserModel.ID") as string;
                            if (string.IsNullOrWhiteSpace(id)) id = record.Path as string;
                            Add((string?)record.Name, id, "AppsFolder", true);
                        }
                        finally { Release(item); }
                    });
                }
            }
            finally { Release(items); Release(folder); }
        });
        return map.Values.OrderBy(e => e.App.Name, IgnoreCase).ThenBy(e => e.App.Id, StringComparer.Ordinal).ToArray();
    }

    private static void WithCom(string progId, Action<dynamic> read) => TryRead(() =>
    {
        Type? type = Type.GetTypeFromProgID(progId);
        if (type == null) return;
        object? instance = Activator.CreateInstance(type);
        if (instance == null) return;
        try { read(instance); }
        finally { Release(instance); }
    });

    private static void Release(object? obj)
    {
        if (obj != null && Marshal.IsComObject(obj)) Marshal.ReleaseComObject(obj);
    }

    private static void TryRead(Action read)
    {
        try { read(); }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException or COMException or
            ArgumentException or System.Security.SecurityException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException)
        { /* One unavailable local provider must not prevent the others from loading. */ }
    }

    internal bool Open(string query, IReadOnlyList<WindowSecurity.Identity> windows, Func<bool> valid)
    {
        var cache = inventory;
        var match = Match(cache.Apps, query);
        var entry = match == null ? null : cache.Entries.FirstOrDefault(x => x.App.Id == match.Id);
        if (entry == null || !valid()) return false;
        if (entry.Packaged)
        {
            if (!IsAppId(entry.Target)) return false;
            using var opened = Process.Start(new ProcessStartInfo("shell:AppsFolder\\" + entry.Target) { UseShellExecute = true });
            return true;
        }
        if (!SafeExe(entry.Target)) return false;
        foreach (var w in windows.Where(w => IgnoreCase.Equals(w.ProcessName, Path.GetFileNameWithoutExtension(entry.Target))))
        {
            try
            {
                using var process = Process.GetProcessById(w.Pid);
                if (IgnoreCase.Equals(process.MainModule?.FileName, entry.Target))
                    return valid() && WindowSecurity.Activate(w, null);
            }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
            { return false; }
        }
        if (!valid()) return false;
        using var started = Process.Start(new ProcessStartInfo(entry.Target) { UseShellExecute = false });
        return started != null;
    }
}
