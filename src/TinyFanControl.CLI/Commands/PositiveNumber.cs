using System.CommandLine.Parsing;

namespace TinyFanControl.CLI.Commands;

/// <summary>The options that take a length of time as a whole number, such as <c>--interval</c>.</summary>
internal static class PositiveNumber
{
    /// <summary>Refuses 0, a negative number and what is no whole number.</summary>
    public static int Parse(ArgumentResult result)
    {
        if (!int.TryParse(result.Tokens[0].Value, out var number) || number <= 0)
        {
            result.AddError($"{(result.Parent as OptionResult)?.Option.Name} must be a whole number greater than 0.");
        }

        return number;
    }
}
