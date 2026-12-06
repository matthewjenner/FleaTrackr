using System.Text.Json;

namespace FleaTrackr.App.Services;

/// <summary>
/// Remembers which price spikes the user has already been notified about, as
/// <c>farm-alerts.json</c>: "mode:itemId" -> when the spike was last seen. That lets a restart skip
/// a spike that is still running, and lets the scanner tell a brief dip below the threshold (same
/// spike, no new notification) from a spike that has really ended. Written atomically; a missing or
/// unreadable file just means nothing has been notified yet.
/// </summary>
public sealed class FarmAlertStore(string filePath)
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public Dictionary<string, DateTimeOffset> Load()
    {
        try
        {
            if (File.Exists(filePath))
                return JsonSerializer.Deserialize<Dictionary<string, DateTimeOffset>>(File.ReadAllText(filePath), Options)
                       ?? [];
        }
        catch
        {
            // A corrupt file must not block startup - worst case is a repeated notification.
        }

        return [];
    }

    public void Save(IReadOnlyDictionary<string, DateTimeOffset> lastSeen) =>
        AtomicJson.Write(filePath, new SortedDictionary<string, DateTimeOffset>(
            lastSeen.ToDictionary(kv => kv.Key, kv => kv.Value), StringComparer.Ordinal), Options);
}
