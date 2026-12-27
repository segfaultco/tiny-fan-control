using System.Text.RegularExpressions;

namespace TinyFanControl.Diagnostics;

/// <summary>Takes out of a text what tells who the user is: their profile folder, their name in a path or an account, the computer's name, and account ids.</summary>
internal sealed class Redactor
{
    private readonly (Regex Pattern, string Replacement)[] rules;

    /// <param name="userNames">The names the user goes by. One that isn't known is empty, and takes nothing out.</param>
    /// <param name="computerName">The computer's name.</param>
    public Redactor(IEnumerable<string> userNames, string computerName)
    {
        rules =
        [
            // A user name alone can be any word, such as a laptop's brand, so it counts only after a slash. The longest
            // first: one name may be the start of the other, as in "tester" and "tester.CONTOSO".
            .. userNames
                .Where(name => name.Length > 0)
                .OrderByDescending(name => name.Length)
                .Select(name => (PatternOf($@"(?<=[\\/]){Regex.Escape(name)}(?!\w)"), "<user>")),
            (PatternOf($@"(?<!\w){Regex.Escape(computerName)}(?!\w)"), "<computer>"),
            (PatternOf(@"S-1-(5-21|12-1)(-\d+)+"), "<account>"),
        ];

        static Regex PatternOf(string pattern) => new(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    /// <remarks>The profile's folder can differ from the name the user signs in with: paths have the one, accounts the other.</remarks>
    public static Redactor ForThisUser() => new(
        [Path.GetFileName(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)) ?? "", Environment.UserName],
        Environment.MachineName);

    public string Redact(string text) => rules.Aggregate(text, (current, rule) => rule.Pattern.Replace(current, rule.Replacement));
}
