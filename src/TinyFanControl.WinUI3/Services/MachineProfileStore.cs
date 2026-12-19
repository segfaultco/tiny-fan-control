using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using TinyFanControl.Storage;
using TinyFanControl.WinUI3.Models;

namespace TinyFanControl.WinUI3.Services;

/// <summary>
/// Keeps the machine setup in the app's own settings (%LocalAppData%\TinyFanControl\machine.json). The service never
/// sees it: it only names things for people. A missing file means the setup hasn't run yet.
/// </summary>
public sealed class MachineProfileStore
{
    private readonly string? _path;
    private MachineProfile? _memory;

    private MachineProfileStore(string? path, MachineProfile? memory)
    {
        _path = path;
        _memory = memory;
    }

    /// <summary>The store a real launch uses.</summary>
    public static MachineProfileStore ForCurrentUser() => new(Path.Combine(AppDataFolder.Get(), "machine.json"), null);

    /// <summary>For <c>--demo</c>: starts from <paramref name="profile"/> and never touches the disk.</summary>
    public static MachineProfileStore InMemory(MachineProfile? profile) => new(null, profile);

    /// <summary>
    /// The saved setup, or null when there is none or it is malformed (the setup then simply runs again).
    /// Throws when the file can't be opened.
    /// </summary>
    public MachineProfile? Rehydrate()
    {
        if (_path is null) return _memory;

        if (!StoreFile.TryRead(_path, AppStoreContext.Default.StoredMachine, out var stored) || stored is null)
            return null;

        var kind = Machines.ParseKind(stored.Kind);
        return new MachineProfile(kind, Machines.Settle(kind, (stored.Fans ?? []).Select(entry => (entry.Key, ParsePlace(entry.Value)))));
    }

    /// <summary>Saves the setup. Throws when the file can't be written.</summary>
    public Task PersistAsync(MachineProfile profile)
    {
        if (_path is null)
        {
            _memory = profile;
            return Task.CompletedTask;
        }

        var stored = new StoredMachine
        {
            Kind = profile.Kind.ToString(),
            Fans = profile.Fans
                .Where(entry => entry.Value.Position != FanPosition.None)
                .ToDictionary(entry => entry.Key, entry => $"{entry.Value.Position} {entry.Value.Slot + 1}"),
        };

        return StoreFile.WriteAsync(_path, stored, AppStoreContext.Default.StoredMachine);
    }

    /// <summary>"Front 2" or, as it was saved before the slot was, "Front".</summary>
    internal static FanPlace ParsePlace(string? value)
    {
        var parts = (value ?? "").Split(' ');
        if (!Enum.TryParse<FanPosition>(parts[0], true, out var position)) return default;
        return new FanPlace(position, parts.Length > 1 && int.TryParse(parts[1], out var number) ? number - 1 : 0);
    }

    internal sealed class StoredMachine
    {
        public string? Kind { get; set; }

        public Dictionary<string, string>? Fans { get; set; }
    }
}
