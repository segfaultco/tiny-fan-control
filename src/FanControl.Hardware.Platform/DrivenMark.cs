namespace FanControl.Hardware.Platform;

/// <summary>
/// A file that exists while this app may be driving the fans, so that a run after a crash knows to hand them back.
/// </summary>
/// <remarks>
/// Some firmware can't tell whether its fans are driven, and hands them back only by a write that does more than that,
/// such as selecting a thermal mode. Without the mark, every start would have to make that write.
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
