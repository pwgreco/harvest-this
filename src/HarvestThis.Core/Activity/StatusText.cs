using System.Globalization;
using HarvestThis.Core.Execution;
using HarvestThis.Core.Look;
using HarvestThis.Core.Scheduling;
using HarvestThis.Core.Targeting;

namespace HarvestThis.Core.Activity;

/// <summary>Plain-language status lines for the tray. Pure functions, so they can be tested.</summary>
public static class StatusText
{
    /// <summary>NotifyIcon tooltips are limited to 127 characters.</summary>
    public const int MaxTooltipLength = 127;

    /// <summary>Status from the schedule state, e.g. "Taking a break until 14:20".</summary>
    public static string State(bool paused, ScheduleState state, bool hasModules, DateTimeOffset? awayUntil, string? holdReason = null) =>
        paused ? "Paused"
        : holdReason is not null ? $"Waiting ({holdReason})"
        : !hasModules ? "Idle (no modules enabled)"
        : state switch
        {
            ScheduleState.Active => "Running",
            ScheduleState.Away => awayUntil is { } until
                ? string.Create(CultureInfo.InvariantCulture, $"Taking a break until {until:HH:mm}")
                : "Taking a break",
            _ => "Sleeping (outside active hours)",
        };

    public static string State(bool paused, bool active, bool hasModules = true) =>
        paused ? "Paused"
        : !hasModules ? "Idle (no modules enabled)"
        : active ? "Running"
        : "Sleeping (outside active hours)";

    public static string Tooltip(bool paused, bool active, Intensity intensity, ActivityTotals today, ActivityEntry? last, DateTimeOffset now, bool hasModules = true) =>
        Tooltip(State(paused, active, hasModules), intensity, today, last, now);

    public static string Tooltip(string state, Intensity intensity, ActivityTotals today, ActivityEntry? last, DateTimeOffset now)
    {
        var text = $"harvest-this: {state}\n{intensity} · {today.Succeeded} decoys today";
        if (last is not null)
        {
            text += $"\nLast: {Ago(last.At, now)}";
        }

        return Truncate(text, MaxTooltipLength);
    }

    public static string TodayLine(ActivityTotals t)
    {
        var line = $"Today: {t.Succeeded} decoys sent";
        var problems = new List<string>();
        if (t.Blocked > 0)
        {
            problems.Add($"{t.Blocked} blocked");
        }

        if (t.Throttled > 0)
        {
            problems.Add($"{t.Throttled} throttled");
        }

        if (t.Failed > 0)
        {
            problems.Add($"{t.Failed} failed");
        }

        return problems.Count == 0 ? line : $"{line} ({string.Join(", ", problems)})";
    }

    public static string LastLine(ActivityEntry? last, DateTimeOffset now) =>
        last is null
            ? "Last: nothing yet"
            : Truncate($"Last: \"{last.Query ?? last.Host}\" on {SiteName(last.Host)}, {Ago(last.At, now)} — {Describe(last.Outcome)}", 100);

    public static string Describe(ExecutionOutcome outcome) => outcome switch
    {
        ExecutionOutcome.Success => "ok",
        ExecutionOutcome.Throttled => "site busy, backing off",
        ExecutionOutcome.Blocked => "site refused, backing off",
        _ => "failed",
    };

    /// <summary>"google" for www.google.com, "yahoo" for search.yahoo.com.</summary>
    public static string SiteName(string host)
    {
        var parts = host.Split('.');
        return parts.Length >= 2 ? parts[^2] : host;
    }

    public static string Ago(DateTimeOffset at, DateTimeOffset now)
    {
        var d = now - at;
        if (d < TimeSpan.FromMinutes(1))
        {
            return "just now";
        }

        if (d < TimeSpan.FromHours(1))
        {
            return string.Create(CultureInfo.InvariantCulture, $"{(int)d.TotalMinutes} min ago");
        }

        return string.Create(CultureInfo.InvariantCulture, $"{(int)d.TotalHours} h ago");
    }

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..(max - 1)] + "…";

    /// <summary>Menu line describing the decoy persona, e.g. "Decoy persona: engineer, 25-34 (technology, gaming), until 3 Mar".</summary>
    public static string PersonaLine(Persona persona)
    {
        var interests = string.Join(", ", persona.Interests.Take(3).Select(Categories.Label));
        var line = $"Decoy persona: {PersonaHandle.For(persona)} · {ProfessionLabel(persona.Profession)}, {AgeLabel(persona.AgeRange)} ({interests}), until {persona.ActiveUntil.ToLocalTime().ToString("d MMM", CultureInfo.CurrentCulture)}";
        return line.Length <= 120 ? line : line[..117] + "...";
    }

    /// <summary>Label for a persona in the switch menu, e.g. "NEON_KESTREL-7F · engineer, 25-34 (technology, gaming)".</summary>
    public static string PersonaChoice(Persona persona)
    {
        var interests = string.Join(", ", persona.Interests.Take(3).Select(Categories.Label));
        return Truncate($"{PersonaHandle.For(persona)} · {ProfessionLabel(persona.Profession)}, {AgeLabel(persona.AgeRange)} ({interests})", 90);
    }

    /// <summary>The persona card's readout: label and value pairs, in display order.</summary>
    public static IReadOnlyList<(string Label, string Value)> PersonaCard(Persona persona, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(persona);
        ArgumentNullException.ThrowIfNull(zone);
        return
        [
            ("PROFILE", $"{ProfessionLabel(persona.Profession)}, {AgeLabel(persona.AgeRange)}"),
            ("SIGNALS", string.Join(", ", persona.Interests.Take(4).Select(Categories.Label))),
            ("SECTOR", ProfileText.Region(persona.Region)),
            ("ONLINE", "since " + TimeZoneInfo.ConvertTime(persona.CreatedAt, zone).ToString("d MMM yyyy", CultureInfo.CurrentCulture)),
            ("EXPIRES", TimeZoneInfo.ConvertTime(persona.ActiveUntil, zone).ToString("d MMM yyyy", CultureInfo.CurrentCulture)),
        ];
    }

    private static string ProfessionLabel(string profession) => profession switch
    {
        "FINANCE_PROF" => "finance professional",
        "TRADES" => "tradesperson",
        "RETAIL" => "retail worker",
        "HEALTHCARE" => "healthcare worker",
        "LEGAL" => "legal professional",
        "CREATIVE" => "creative professional",
        "OTHER" => "worker",
        _ => profession.Replace('_', ' ').ToLowerInvariant(),
    };

    private static string AgeLabel(string ageRange) =>
        ageRange.StartsWith("AGE_", StringComparison.Ordinal)
            ? ageRange[4..].Replace("_PLUS", "+", StringComparison.Ordinal).Replace('_', '-')
            : ageRange.ToLowerInvariant();
}
