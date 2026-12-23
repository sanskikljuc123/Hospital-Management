namespace HospitalManagement.ApiTests.Infrastructure;

/// <summary>
/// Test owner, 2026-12-21 (Q-175): the time tests need a zone outside UTC. On a UTC host ToLocalTime() changes no digits,
/// so a time relabelled as UTC instead of converted passes them (R-051, R-109); this makes such a host fail instead of
/// passing for the wrong reason (assertion rule 21 c). CI, the mutation runs and verify.sh set TZ=Europe/Sarajevo.
/// </summary>
public static class OutsideUtc
{
    public static void Require(DateTime at) =>
        Assert.True(TimeZoneInfo.Local.GetUtcOffset(at) != TimeSpan.Zero,
            $"The time tests need a time zone outside UTC on {at:yyyy-MM-dd} (run with TZ=Europe/Sarajevo, Q-175); "
            + $"this host is in {TimeZoneInfo.Local.Id}, where a time relabelled as UTC would pass.");
}
