using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using FanControl.WinUI3.Models;

namespace FanControl.WinUI3.Services;

/// <summary>
/// Keeps the machine setup in the app's own settings (%LocalAppData%\FanControl\machine.json). The service never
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
    public static MachineProfileStore ForCurrentUser() => new(
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FanControl", "machine.json"),
        null);

    /// <summary>For <c>--demo</c>: starts from <paramref name="profile"/> and never touches the disk.</summary>
    public static MachineProfileStore InMemory(MachineProfile? profile) => new(null, profile);

    /// <summary>The saved setup, or null when there is none or it can't be read (the setup then simply runs again).</summary>
    public MachineProfile? Load()
    {
        if (_path is null) return _memory;

        try
        {
            if (!File.Exists(_path)) return null;

            using var stream = File.OpenRead(_path);
            if (JsonSerializer.Deserialize(stream, MachineJsonContext.Default.StoredMachine) is not { } stored) return null;

            var kind = Machines.ParseKind(stored.Kind);
            return new MachineProfile(kind, Machines.Settle(kind, (stored.Fans ?? []).Select(entry => (entry.Key, ParsePlace(entry.Value)))));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    /// <summary>Saves the setup. Throws when the file can't be written.</summary>
    public void Save(MachineProfile profile)
    {
        if (_path is null)
        {
            _memory = profile;
            return;
        }

        var stored = new StoredMachine
        {
            Kind = profile.Kind.ToString(),
            Fans = profile.Fans
                .Where(entry => entry.Value.Position != FanPosition.None)
                .ToDictionary(entry => entry.Key, entry => $"{entry.Value.Position} {entry.Value.Slot + 1}"),
        };

        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);

        // Write beside the file and swap it in, so a crash mid-write never leaves half a file behind.
        var temporary = _path + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(stored, MachineJsonContext.Default.StoredMachine));
        File.Move(temporary, _path, overwrite: true);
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

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(MachineProfileStore.StoredMachine))]
internal sealed partial class MachineJsonContext : JsonSerializerContext;
