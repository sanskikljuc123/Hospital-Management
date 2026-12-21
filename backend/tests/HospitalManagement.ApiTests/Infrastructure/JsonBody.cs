using System.Text.Json;

namespace HospitalManagement.ApiTests.Infrastructure;

/// <summary>
/// Reads a member of a JSON answer so that a missing member fails with its name (assertion rules 19 and 21), not with the
/// KeyNotFoundException of GetProperty, which names no control (R-061, RED_EVIDENCE 2026-12-08).
/// </summary>
public static class JsonBody
{
    public static JsonElement Member(JsonElement element, string name)
    {
        Assert.True(element.TryGetProperty(name, out var value),
            $"The body has no \"{name}\"; its members: {string.Join(", ", element.EnumerateObject().Select(p => p.Name))}.");
        return value;
    }
}
