#:package System.Diagnostics.EventLog@11.0.1
#:property PublishAot=false
#:property NoWarn=CA1416
// How often the first event of a source fails that .NET, or an installer, has only just made.
using System.ComponentModel;
using System.Diagnostics;
using Microsoft.Win32;

const string Application = @"SYSTEM\CurrentControlSet\Services\EventLog\Application";
const string Messages = @"C:\Windows\Microsoft.NET\Framework64\v4.0.30319\EventLogMessages.dll";

foreach (var (threads, delay, attempts) in new (int, int?, int)[]
{
    (1, null, 1000), (2, null, 1000), (4, null, 1000),
    (1, 0, 1000), (2, 0, 1000), (2, 10, 1000), (2, 100, 300), (2, 1000, 60),
})
{
    var errors = new SortedDictionary<string, int>();
    var clock = Stopwatch.StartNew();
    for (var attempt = 0; attempt < attempts; attempt++)
    {
        var source = $"TfcProbe{Guid.NewGuid():N}";
        if (delay is { } milliseconds)
        {
            using (var key = Registry.LocalMachine.CreateSubKey($@"{Application}\{source}"))
                key.SetValue("EventMessageFile", Messages, RegistryValueKind.ExpandString);
            Thread.Sleep(milliseconds);
        }

        using var log = new EventLog("Application", ".", source);
        using var together = new Barrier(threads);
        var writers = Enumerable.Range(0, threads).Select(n => new Thread(() =>
        {
            together.SignalAndWait();
            try
            {
                log.WriteEvent(new EventInstance(0, 0, EventLogEntryType.Information), $"probe {n}");
            }
            catch (Exception exception)
            {
                var inner = exception as Win32Exception ?? exception.InnerException as Win32Exception;
                var where = exception.StackTrace!.Split('\n').Select(line => line.Trim()).First(line => line.Contains("EventLog"));
                var text = $"{exception.GetType().Name}: {exception.Message.Replace(source, "<source>")} [{inner?.NativeErrorCode}: {inner?.Message}] {where}";
                lock (errors)
                    errors[text] = errors.GetValueOrDefault(text) + 1;
            }
        })).ToList();
        writers.ForEach(writer => writer.Start());
        writers.ForEach(writer => writer.Join());
        Registry.LocalMachine.DeleteSubKeyTree($@"{Application}\{source}", throwOnMissingSubKey: false);
    }

    Console.WriteLine($"{threads} thread(s), {(delay is null ? "made by .NET" : $"registered {delay} ms before")}: {errors.Values.Sum()} failures in {attempts} attempts, {clock.ElapsedMilliseconds / attempts} ms each");
    foreach (var (text, count) in errors)
        Console.WriteLine($"    {count} x {text}");
}
