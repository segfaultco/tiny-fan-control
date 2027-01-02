using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Microsoft.UI.Xaml.Controls.Primitives;
using TinyFanControl.WinUI3.Models;
using TinyFanControl.WinUI3.ViewModels;
using Windows.System;

namespace TinyFanControl.WinUI3.Services;

public enum FeedbackKind
{
    Problem,
    Idea,
}

/// <summary>
/// The app's home on GitHub, and what a report to it says about this machine. The report is in English whatever language
/// the app shows, for who reads it.
/// </summary>
internal static class Feedback
{
    public static readonly Uri Repository = new("https://github.com/segfaultco/tiny-fan-control");

    /// <summary>Windows refuses to open longer links (INTERNET_MAX_URL_LENGTH is 2083).</summary>
    private const int MaxUriLength = 2000;

    public static string Version { get; } = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "";

    /// <summary>The first characters of the commit the app was built from, or empty when the build doesn't know it.</summary>
    private static string Commit { get; } =
        Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+') is [_, { Length: >= 7 } commit]
            ? commit[..7]
            : "";

    /// <summary>What helps to look into a report: versions and hardware, one per line. Nothing that identifies the user.</summary>
    public static string SystemDetails(MainViewModel viewModel)
    {
        var state = viewModel.Service.State;
        var lines = new List<string>
        {
            $"TinyFanControl {Version}{(Commit.Length > 0 ? $" ({Commit})" : "")}, {RuntimeInformation.ProcessArchitecture}",
            $"Windows {Environment.OSVersion.Version.ToString(3)}, {RuntimeInformation.OSArchitecture}",
            $"Service: {viewModel.Connection}{(state.Problem is { } problem ? $", {problem}: {state.Error}" : "")}",
        };

        if (viewModel.Profile is { } profile) lines.Add($"Machine: {profile.Kind}");

        if (state.Fans.Count > 0)
        {
            lines.Add($"Fans: {state.Fans.Count} ({state.Fans.Count(fan => fan.IsControllable)} controllable), {Format.Count(state.Curves.Count, "curve")}");
        }

        if (state.Backends.Count > 0)
        {
            lines.Add($"Backends: {string.Join(", ", state.Backends.Select(backend => $"{backend.Id} {backend.Probe.ToString().ToLowerInvariant()}"))}");
        }

        // Last, and so the first to go when a link gets too long: one machine can have a dozen drives.
        lines.AddRange(state.Sensors.Select(sensor => sensor.HardwareName)
            .Concat(state.Fans.Select(fan => fan.HardwareName))
            .Where(name => name.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(name => $"Hardware: {name}"));

        return string.Join('\n', lines);
    }

    /// <summary>Opens a GitHub page with a new issue filled in, for the user to finish and submit.</summary>
    /// <param name="details">From <see cref="SystemDetails"/>, or empty to leave them out.</param>
    /// <returns>Null, or what to tell the user when no browser opened: where to report instead.</returns>
    public static async Task<string?> OpenIssueAsync(FeedbackKind kind, string details) =>
        await Launcher.LaunchUriAsync(DraftIssue(kind, details)) ? null : Strings.ReportAt.With($"{Repository.Host}{Repository.AbsolutePath}/issues");

    /// <summary>The page for <see cref="OpenIssueAsync"/>, with as many of the details as fit in a link.</summary>
    /// <param name="details">From <see cref="SystemDetails"/>, or empty to leave them out.</param>
    private static Uri DraftIssue(FeedbackKind kind, string details)
    {
        var lines = details.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Uri uri;
        do
        {
            uri = DraftIssue(kind, lines);
            lines = lines.Length > 0 ? lines[..^1] : lines;
        }
        while (uri.AbsoluteUri.Length > MaxUriLength);

        return uri;
    }

    private static Uri DraftIssue(FeedbackKind kind, string[] details)
    {
        var (label, body) = kind == FeedbackKind.Problem
            ? ("bug", "### What happened\n\n\n\n### What you expected\n\n\n\n### Diagnostics file\n\nDrop here the zip that Save diagnostics puts on your desktop.\n")
            : ("enhancement", "### What would you like to do?\n\n\n");

        if (details.Length > 0) body += $"\n### System details\n\n```\n{string.Join('\n', details)}\n```\n";

        return new Uri($"{Repository}/issues/new?labels={label}&body={Uri.EscapeDataString(body)}");
    }

    /// <summary>
    /// Saves the diagnostics file on the desktop and shows it in Explorer, with <paramref name="button"/> off while it
    /// takes its seconds.
    /// </summary>
    /// <returns>Whether it was saved, and what to tell the user: where it is, or why it isn't there.</returns>
    public static async Task<(bool Saved, string Note)> SaveDiagnosticsAsync(TinyFanControlService service, ButtonBase button)
    {
        button.IsEnabled = false;
        var label = button.Content;
        button.Content = Strings.SavingDiagnostics;
        try
        {
            var saved = await service.SaveDiagnosticsAsync();
            Process.StartAndForget(new ProcessStartInfo("explorer.exe", $"/select,\"{saved.Path}\""));
            return (true, Strings.DiagnosticsSaved.With(Path.GetFileName(saved.Path)));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or Win32Exception)
        {
            return (false, Strings.DiagnosticsFailed.With(exception.Message));
        }
        finally
        {
            button.Content = label;
            button.IsEnabled = true;
        }
    }
}
