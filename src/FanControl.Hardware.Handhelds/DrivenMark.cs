namespace FanControl.Hardware.Handhelds;

/// <summary>
/// A file that exists while a fan may be running a table this app uploaded, so that a run after a crash knows to hand
/// it back.
/// </summary>
/// <remarks>
/// These handhelds can't tell whether a fan runs an uploaded table, and the only way to end it is to write a thermal
/// mode. Without the mark, every start would have to write one.
/// </remarks>
internal sealed class DrivenMark(string path)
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
