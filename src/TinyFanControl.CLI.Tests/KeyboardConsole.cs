using Spectre.Console;
using Spectre.Console.Rendering;

namespace TinyFanControl.CLI.Tests;

/// <summary>What someone types: each character, then Enter.</summary>
internal sealed class Keys(string typed) : IAnsiConsoleInput
{
    private readonly Queue<ConsoleKeyInfo> keys = new(
        [.. typed.Select(key => new ConsoleKeyInfo(key, ConsoleKey.NoName, false, false, false)), new ConsoleKeyInfo('\r', ConsoleKey.Enter, false, false, false)]);

    public bool IsKeyAvailable() => keys.Count > 0;

    public ConsoleKeyInfo? ReadKey(bool intercept) => keys.TryDequeue(out var key) ? key : null;

    public Task<ConsoleKeyInfo?> ReadKeyAsync(bool intercept, CancellationToken cancellationToken) => Task.FromResult(ReadKey(intercept));
}

/// <summary>A console that someone types <see cref="Keys"/> into.</summary>
internal sealed class KeyboardConsole(IAnsiConsole console, Keys keys) : IAnsiConsole
{
    public Profile Profile => console.Profile;

    public IAnsiConsoleCursor Cursor => console.Cursor;

    public IAnsiConsoleInput Input => keys;

    public IExclusivityMode ExclusivityMode => console.ExclusivityMode;

    public RenderPipeline Pipeline => console.Pipeline;

    public void Clear(bool home) => console.Clear(home);

    public void Write(IRenderable renderable) => console.Write(renderable);

    public void WriteAnsi(Action<AnsiWriter> action) => console.WriteAnsi(action);
}
