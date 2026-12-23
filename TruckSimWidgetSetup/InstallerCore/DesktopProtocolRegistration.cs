using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using TruckSimWidgetSetup.Common;
using TruckSimWidgetSetup.Diagnostics;
using TruckSimWidgetSetup.TransactionEngine;

namespace TruckSimWidgetSetup.InstallerCore;

// A typed journal entry can only describe our canonical protocol binding, not arbitrary registry paths or commands.
public sealed record DesktopProtocolChange(string? BeforeDirectory, string? AfterDirectory);

internal enum DesktopProtocolValue { Owner, Description, Icon, OpenCommand, UrlProtocol }

internal sealed record DesktopProtocolSnapshot(bool Exists, bool Unrecognized, IReadOnlyDictionary<DesktopProtocolValue, string> Values)
{
    internal static DesktopProtocolSnapshot Missing => new(false, false, new Dictionary<DesktopProtocolValue, string>());
    internal static DesktopProtocolSnapshot Foreign => new(true, true, new Dictionary<DesktopProtocolValue, string>());
}

internal interface IDesktopProtocolRegistry
{
    DesktopProtocolSnapshot ReadUser();
    bool HasMachineFallback();
    void Set(DesktopProtocolValue value, string text);
    void Remove(DesktopProtocolValue value);
    void PruneEmptyKeys();
    void NotifyAssociationsChanged();
}

internal static class DesktopProtocolRegistration
{
    internal const string Scheme = "trucksim-widget";
    internal const string StepName = "ReconcileDesktopActivationProtocol";
    internal const string Owner = "TruckSim Widget Desktop Activation/" + Constants.AppId;
    internal const string Description = "URL:TruckSim Widget Activation";
    private static readonly DesktopProtocolValue[] WriteOrder = [
        DesktopProtocolValue.Owner, DesktopProtocolValue.Description, DesktopProtocolValue.Icon,
        DesktopProtocolValue.OpenCommand, DesktopProtocolValue.UrlProtocol
    ];
    internal static IDesktopProtocolRegistry Registry { get; set; } = new CurrentUserDesktopProtocolRegistry();

    internal static string? NormalizeDirectory(string? dir)
    {
        if (string.IsNullOrWhiteSpace(dir) || dir.StartsWith(@"\\", StringComparison.Ordinal) ||
            dir.Contains('"') || dir.Contains('%') || dir.Any(char.IsControl) || !Path.IsPathFullyQualified(dir))
            return null;
        try { return Path.TrimEndingDirectorySeparator(Path.GetFullPath(dir)); }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { return null; }
    }

    internal static string? BuildCommand(string? dir)
    {
        if (NormalizeDirectory(dir) is not { } normalized) return null;
        return $"\"{Path.Combine(normalized, Constants.AppExeName)}\" \"%1\"";
    }

    private static Dictionary<DesktopProtocolValue, string> ForDirectory(string? dir)
    {
        if (dir == null) return [];
        if (BuildCommand(dir) is not { } command)
            throw new InvalidOperationException("Invalid desktop activation install directory.");
        return new()
        {
            [DesktopProtocolValue.Owner] = Owner,
            [DesktopProtocolValue.Description] = Description,
            [DesktopProtocolValue.Icon] = $"\"{Path.Combine(dir, Constants.AppExeName)}\",0",
            [DesktopProtocolValue.OpenCommand] = command,
            [DesktopProtocolValue.UrlProtocol] = ""
        };
    }

    private static bool Exact(DesktopProtocolSnapshot current, IReadOnlyDictionary<DesktopProtocolValue, string> expected) =>
        !current.Unrecognized && current.Exists == (expected.Count != 0) && current.Values.Count == expected.Count &&
        expected.All(value => current.Values.TryGetValue(value.Key, out var actual) &&
            string.Equals(actual, value.Value, StringComparison.Ordinal));

    internal static void ApplyDuringInstall(TransactionJournal journal, string targetDirectory,
        string? previouslyInstalledDirectory, bool configured)
    {
        // The normal Release candidate does not even query shell associations for install/update.
        if (!configured) return;
        var target = NormalizeDirectory(targetDirectory);
        if (target == null) return;
        var previous = NormalizeDirectory(previouslyInstalledDirectory);
        var current = Registry.ReadUser();
        if (Registry.HasMachineFallback()) return; // never shadow an existing machine handler
        if (Exact(current, ForDirectory(target))) return;
        if (current.Exists && (previous == null || !Exact(current, ForDirectory(previous)))) return;
        Apply(journal, new(current.Exists ? previous : null, target));
    }

    internal static void RemoveDuringUninstall(TransactionJournal journal, string appDirectory)
    {
        var owned = NormalizeDirectory(appDirectory);
        if (owned == null || !Exact(Registry.ReadUser(), ForDirectory(owned))) return;
        // Removing our exact per-user binding can reveal a newer HKLM handler. We never remove it.
        Apply(journal, new(owned, null));
    }

    private static void Apply(TransactionJournal journal, DesktopProtocolChange change)
    {
        int step = journal.BeginStep(StepName, "", Scheme, "", "", change);
        if (!ApplyTransition(change, undo: false)) throw new IOException("The desktop activation registration was not changed safely.");
        journal.CompleteStep(step);
    }

    internal static bool Rollback(TransactionStep step)
    {
        if (step.TargetPath != Scheme || step.DesktopProtocol is not { } change) return false;
        return ApplyTransition(change, undo: true);
    }

    private static bool ApplyTransition(DesktopProtocolChange change, bool undo)
    {
        if (!IsCanonical(change.BeforeDirectory) || !IsCanonical(change.AfterDirectory) ||
            string.Equals(change.BeforeDirectory, change.AfterDirectory, StringComparison.Ordinal))
            return false;

        var before = ForDirectory(change.BeforeDirectory);
        var after = ForDirectory(change.AfterDirectory);
        var target = undo ? before : after;
        var initial = Registry.ReadUser();
        if (Exact(initial, target)) return true;
        if (!IsOwnedTransition(initial, before, after)) return undo; // later foreign changes win
        if (target.Count != 0 && !initial.Exists && Registry.HasMachineFallback()) return undo;

        foreach (var key in target.Count == 0 ? WriteOrder.Reverse() : WriteOrder)
        {
            var current = Registry.ReadUser();
            if (!IsOwnedTransition(current, before, after)) return undo;
            if (target.TryGetValue(key, out var value))
            {
                if (!current.Values.TryGetValue(key, out var existing) || existing != value)
                    Registry.Set(key, value);
            }
            else if (current.Values.ContainsKey(key))
                Registry.Remove(key);
        }

        if (target.Count == 0) Registry.PruneEmptyKeys();
        if (!Exact(Registry.ReadUser(), target)) return false;
        Registry.NotifyAssociationsChanged();
        return true;
    }

    private static bool IsCanonical(string? directory) => directory == null ||
        string.Equals(directory, NormalizeDirectory(directory), StringComparison.Ordinal);

    private static bool IsOwnedTransition(DesktopProtocolSnapshot current,
        IReadOnlyDictionary<DesktopProtocolValue, string> before, IReadOnlyDictionary<DesktopProtocolValue, string> after)
    {
        if (current.Unrecognized) return false;
        if (!current.Exists) return true;
        // Never infer ownership from a command alone. Unknown slots or values aren't part of our transaction.
        if (!current.Values.TryGetValue(DesktopProtocolValue.Owner, out var marker) || marker != Owner) return false;
        return current.Values.All(v => (before.TryGetValue(v.Key, out var old) && old == v.Value) ||
            (after.TryGetValue(v.Key, out var next) && next == v.Value));
    }
}

internal sealed class CurrentUserDesktopProtocolRegistry : IDesktopProtocolRegistry
{
    private const string Classes = @"Software\Classes";
    private const string KeyName = Classes + @"\trucksim-widget";
    private const string OwnerValue = "TruckSim Widget Owner";
    private static readonly (string Path, string[] Subkeys)[] KnownKeys =
    [
        ("", ["DefaultIcon", "shell"]),
        ("DefaultIcon", []),
        ("shell", ["open"]),
        (@"shell\open", ["command"]),
        (@"shell\open\command", [])
    ];

    public DesktopProtocolSnapshot ReadUser()
    {
        using var root = Registry.CurrentUser.OpenSubKey(KeyName);
        if (root == null) return DesktopProtocolSnapshot.Missing;
        var current = new Dictionary<DesktopProtocolValue, string>();
        foreach (var (path, allowedSubkeys) in KnownKeys)
        {
            using var key = path.Length == 0 ? Registry.CurrentUser.OpenSubKey(KeyName) : root.OpenSubKey(path);
            if (key == null) continue;
            if (key.GetSubKeyNames().Any(sub => !allowedSubkeys.Contains(sub, StringComparer.OrdinalIgnoreCase)))
                return DesktopProtocolSnapshot.Foreign;
            foreach (string name in key.GetValueNames())
            {
                if (!TryMap(path, name, out var slot) || key.GetValueKind(name) != RegistryValueKind.String ||
                    key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) is not string text)
                    return DesktopProtocolSnapshot.Foreign;
                current.Add(slot, text);
            }
        }
        return new DesktopProtocolSnapshot(true, false, current);
    }

    private static (string Path, string Name) Location(DesktopProtocolValue slot) => slot switch
    {
        DesktopProtocolValue.Owner => ("", OwnerValue),
        DesktopProtocolValue.Description => ("", ""),
        DesktopProtocolValue.UrlProtocol => ("", "URL Protocol"),
        DesktopProtocolValue.Icon => ("DefaultIcon", ""),
        DesktopProtocolValue.OpenCommand => (@"shell\open\command", ""),
        _ => throw new ArgumentOutOfRangeException(nameof(slot))
    };

    private static bool TryMap(string path, string name, out DesktopProtocolValue result)
    {
        foreach (var item in Enum.GetValues<DesktopProtocolValue>())
        {
            var (p, n) = Location(item);
            if (p.Equals(path, StringComparison.OrdinalIgnoreCase) && n.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                result = item;
                return true;
            }
        }
        result = default;
        return false;
    }

    public bool HasMachineFallback()
    {
        foreach (var view in Environment.Is64BitOperatingSystem
                     ? new[] { RegistryView.Registry64, RegistryView.Registry32 }
                     : new[] { RegistryView.Default })
        {
            using var hive = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
            using var key = hive.OpenSubKey(KeyName);
            if (key != null) return true;
        }
        return false;
    }

    private static string FullPath(string suffix) => suffix.Length == 0 ? KeyName : KeyName + "\\" + suffix;

    public void Set(DesktopProtocolValue value, string text)
    {
        var (path, name) = Location(value);
        using var key = Registry.CurrentUser.CreateSubKey(FullPath(path)) ??
            throw new InvalidOperationException("Could not open the current-user desktop activation key.");
        key.SetValue(name, text, RegistryValueKind.String);
    }

    public void Remove(DesktopProtocolValue value)
    {
        var (path, name) = Location(value);
        using var key = Registry.CurrentUser.OpenSubKey(FullPath(path), writable: true);
        key?.DeleteValue(name, throwOnMissingValue: false);
    }

    public void PruneEmptyKeys()
    {
        // Never recursively delete a scheme tree that could contain unfamiliar app or shell values.
        foreach (var (path, _) in KnownKeys.Reverse())
        {
            var full = FullPath(path);
            int separator = full.LastIndexOf('\\');
            using var parent = Registry.CurrentUser.OpenSubKey(full[..separator], writable: true);
            if (parent == null) continue;
            var child = full[(separator+1)..];
            using (var key = parent.OpenSubKey(child))
                if (key == null || key.SubKeyCount != 0 || key.ValueCount != 0) continue;
            parent.DeleteSubKey(child, throwOnMissingSubKey: false);
        }
    }

    public void NotifyAssociationsChanged() => SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero);

    [DllImport("Shell32.dll", ExactSpelling = true)]
    private static extern void SHChangeNotify(uint eventId, uint flags, IntPtr item1, IntPtr item2);
}
