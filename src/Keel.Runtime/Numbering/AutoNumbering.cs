using Keel.Metadata;

namespace Keel.Runtime.Numbering;

/// <summary>
/// Clock settings of <see cref="AutoNumberAttribute"/> numbers: the date tokens and the counter scope use the session time converted to
/// the tenant's zone (<see cref="TenantTimeZone"/>) or else <see cref="TimeZone"/> (<c>Keel:Numbering:TimeZone</c>, default UTC).
/// </summary>
public sealed class AutoNumberOptions
{
    public static AutoNumberOptions Default { get; } = new();

    /// <summary>Zone of the date tokens when <see cref="TenantTimeZone"/> gives none (default UTC).</summary>
    public TimeZoneInfo TimeZone { get; init; } = TimeZoneInfo.Utc;

    /// <summary>Optional per-tenant zone (e.g. from a tenant settings cache); null result = <see cref="TimeZone"/>. Must be fast and
    /// must not touch the database (it runs inside the commit).</summary>
    public Func<Guid, TimeZoneInfo?>? TenantTimeZone { get; init; }

    /// <summary>The local calendar date of <paramref name="now"/> for <paramref name="tenantId"/>.</summary>
    public DateOnly LocalDate(Guid tenantId, DateTimeOffset now)
    {
        var zone = TenantTimeZone?.Invoke(tenantId) ?? TimeZone;
        return DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);
    }
}

/// <summary>Startup checks of auto-numbered members that need the whole model (state machines are configured at runtime).</summary>
public static class AutoNumberRules
{
    /// <summary>
    /// Every pattern and scope parses (the generator already checked them), and every <see cref="AutoNumberWhen.OnTransition"/> member names
    /// a transition of a state machine of its entity. All problems are reported in one <see cref="InvalidOperationException"/>.
    /// </summary>
    public static void Validate(ModelRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);
        var errors = new List<string>();
        foreach (var e in registry.Entities)
        foreach (var m in e.Members)
        {
            if (m.AutoNumber is not { } auto) continue;
            try
            {
                AutoNumberPattern.For(auto);
            }
            catch (Exception ex) when (ex is FormatException or InvalidOperationException)
            {
                errors.Add($"Auto-number member '{m.Id}': {ex.Message}");
            }
            if (auto.When == AutoNumberWhen.OnTransition
                && !registry.StateMachinesOf(e.Id).Any(machine => machine.Transitions.Any(t => t.Name == auto.Transition)))
                errors.Add($"Auto-number member '{m.Id}' is assigned on transition '{auto.Transition}', which no state machine of '{e.Id}' declares.");
        }
        if (errors.Count > 0) throw new InvalidOperationException(string.Join(Environment.NewLine, errors));
    }

    /// <summary>Is <paramref name="value"/> "not numbered yet": null, an empty string, or 0 for integer members.</summary>
    public static bool IsUnassigned(object? value) => value switch
    {
        null => true,
        string s => s.Length == 0,
        int i => i == 0,
        long l => l == 0,
        _ => false,
    };
}
