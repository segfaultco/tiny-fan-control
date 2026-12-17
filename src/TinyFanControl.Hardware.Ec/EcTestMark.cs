using System.Text.Json;
using TinyFanControl.Hardware.Ec.Profiles;
using TinyFanControl.Hardware.Platform;

namespace TinyFanControl.Hardware.Ec;

/// <summary>
/// A file that exists while a discovery test may have left the fan at a speed of its own: it holds the control's register
/// and the value that hands the fan back, so that the next start can write it after a crash.
/// </summary>
/// <remarks>
/// It sits next to the saved fan choice, in the service's data folder, which only administrators can write to. Recovery
/// writes its value only where the policy says that value hands the fan back (<see cref="EcPolicy.MayHandBack"/>).
/// </remarks>
internal sealed class EcTestMark(string filePath)
{
    public const string FileName = "ec-test.driven";

    public string FilePath { get; } = filePath;

    public bool IsSet => File.Exists(FilePath);

    /// <summary>The mark that goes with the profile at <paramref name="profilePath"/>.</summary>
    public static EcTestMark NextTo(string profilePath) => new(JsonFile.NextTo(profilePath, FileName));

    /// <summary>Marks that a test of <paramref name="control"/> may drive the fan from now on.</summary>
    public void Set(EcFanControl control)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(FilePath))!);
        // Never overwrite the recovery information for a test that failed to restore firmware control.
        using var file = new FileStream(FilePath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        JsonSerializer.Serialize(file, new Record(control.Register, control.AutoValue), EcJsonContext.Default.Record);
        file.Flush(flushToDisk: true);
    }

    /// <summary>Gets what the mark holds, or <see langword="null"/> when it is missing or can't be read.</summary>
    public Record? Read() => JsonFile.TryRead(FilePath, EcJsonContext.Default.Record, out var record) ? record : null;

    public void Clear() => File.Delete(FilePath);

    /// <param name="Register">The control's register.</param>
    /// <param name="AutoValue">The value that hands the fan back to the firmware.</param>
    internal sealed record Record(byte Register, byte AutoValue);
}
