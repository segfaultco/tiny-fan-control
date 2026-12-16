using System.Text.RegularExpressions;

namespace TinyFanControl.Diagnostics;

/// <summary>Takes out of a text what tells who the user is: their profile folder, their name in a path or an account, the computer's name, and account ids.</summary>
internal sealed class Redactor
{
    private readonly (Regex Pattern, string Replacement)[] rules;

    public Redactor(string userName, string computerName)
    {
        // A user name alone can be any word, such as a laptop's brand, so it counts only after a slash.
        rules =
        [
            (PatternOf($@"(?<=[\\/]){Regex.Escape(userName)}(?!\w)"), "<user>"),
            (PatternOf($@"(?<!\w){Regex.Escape(computerName)}(?!\w)"), "<computer>"),
            (PatternOf(@"S-1-(5-21|12-1)(-\d+)+"), "<account>"),
        ];

        static Regex PatternOf(string pattern) => new(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    public static Redactor ForThisUser() => new(
        // The profile's folder, which can differ from the name the user signs in with.
        Path.GetFileName(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)) is { Length: > 0 } folder ? folder : Environment.UserName,
        Environment.MachineName);

    public string Redact(string text) => rules.Aggregate(text, (current, rule) => rule.Pattern.Replace(current, rule.Replacement));
}
