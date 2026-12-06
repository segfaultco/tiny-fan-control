namespace FanControl.Hardware.Platform;

/// <summary>
/// A file that exists while a fan may be running a table this app uploaded, so that a run after a crash knows to hand
/// it back.
/// </summary>
/// <remarks>
/// Some firmware can't tell whether a fan runs an uploaded table, and only ends it when a thermal mode is written.
/// Without the mark, every start would have to write one.
/// </remarks>
public sealed class DrivenMark(string path)
{
    public bool IsSet => File.Exists(path);

    public void Set()
    {
        if (IsSet)
            return;

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        File.WriteAllBytes(path, []);
    }

    public void Clear() => File.Delete(path);
}
