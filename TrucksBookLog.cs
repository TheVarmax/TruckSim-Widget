using System.IO;
using System.Text.RegularExpressions;

namespace ETSOverlay;

// The SDK callback fires on both edges. A missed rising pulse can only be
// recovered for a job seen running in this session by both sources.
internal sealed class DeliveryConfirmation
{
    private string? activeId;
    private long lastOnJob;
    private bool ended;

    internal void Reset()
    {
        activeId = null;
        lastOnJob = 0;
        ended = false;
    }

    internal void ObserveSdk(bool onJob, bool cancelled, long now)
    {
        if (cancelled) { Reset(); return; }
        if (onJob) lastOnJob = now;
        ended = !onJob;
    }

    internal bool Confirm(TrucksBookLog.Snapshot log, string? trackedId, long now)
    {
        if (string.IsNullOrEmpty(trackedId) || !log.HasSession || log.ProfileLeave > log.ProfileLoad)
        {
            Reset();
            return false;
        }
        if (log.Start > log.Finish && log.DeliveryId == trackedId && !ended && lastOnJob > 0)
            activeId = trackedId;
        if (activeId != trackedId || !ended || now - lastOnJob is < 0 or > 10000
            || log.FinishedId != trackedId || !log.WasDelivered || log.Finish <= log.Start)
            return false;
        Reset();
        return true;
    }
}

// Cache facts, not UI decisions. Timeouts, job comparisons and language still update every tick.
internal sealed class TrucksBookLog
{
    private (string Path, long Size, DateTime Modified, bool Ats) _key;
    private Snapshot? _snapshot;

    internal Snapshot Read(string path, bool ats)
    {
        var file = new FileInfo(path);
        var key = (path, file.Length, file.LastWriteTimeUtc, ats);
        if (_snapshot != null && _key == key) return _snapshot;

        using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        // TB may still be writing the numeric id at EOF. Only commit complete lines.
        string text = reader.ReadToEnd();
        int end = text.LastIndexOfAny(['\r', '\n']) + 1;
        var snapshot = Parse(text[..end].Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries), ats);
        // Commit metadata only after a successful read so transient I/O errors are retried.
        _key = key;
        return _snapshot = snapshot;
    }

    internal sealed class Snapshot
    {
        internal bool HasSession, WasDelivered, KmLost;
        internal string? DeliveryId, FinishedId;
        internal int Start = -1, Finish = -1, Empty = -1, ProfileLoad = -1, ProfileLeave = -1;
        internal int Error = -1, Connected = -1, Disconnect = -1, Activity = -1, Exit = -1;
        internal int Decrypted = -1, Uploaded = -1, FoundFiles = -1, NotStarted = -1;
        internal int DisconnectsAfterDelivery;
    }

    internal static Snapshot Parse(string[] lines, bool ats)
    {
        var result = new Snapshot();
        const StringComparison ignoreCase = StringComparison.OrdinalIgnoreCase;
        // An older session cannot tell us whether the current profile was unloaded.
        int start = 0;
        for (int i = lines.Length - 1; i >= 0; i--)
        {
            bool isAts = lines[i].Contains("Launched game (ats)", ignoreCase);
            if (!isAts && !lines[i].Contains("Launched game (ets)", ignoreCase)) continue;
            if (isAts != ats) return result;
            start = i;
            break;
        }

        for (int i = start; i < lines.Length; i++)
        {
            string line = lines[i];
            result.HasSession = true;
            if (line.Contains("New profile selected", ignoreCase) || line.Contains("Leave profile", ignoreCase))
            {
                result.DeliveryId = null;
                result.FinishedId = null;
                result.KmLost = false;
                result.WasDelivered = false;
                if (line.Contains("Leave profile", ignoreCase)) result.ProfileLeave = i;
                else result.ProfileLoad = i;
            }
            if (line.Contains("Drive without Client", ignoreCase)) result.KmLost = true;
            if (Regex.IsMatch(line, @"Connected\s+to\s+telemetry", RegexOptions.IgnoreCase))
                result.Connected = result.Activity = i;
            if (line.Contains("Delivery not started with client", ignoreCase)) result.NotStarted = i;
            if (line.Contains("Login failed", ignoreCase) || line.Contains("could not be resolved", ignoreCase)) result.Error = i;
            bool disconnected = Regex.IsMatch(line, @"Disconnected\s+from\s+telemetry", RegexOptions.IgnoreCase);
            if (disconnected || line.Contains("Problem with processes thread", ignoreCase) || line.Contains("turn off client", ignoreCase))
                result.Disconnect = i;
            if (disconnected && result.Finish >= 0) result.DisconnectsAfterDelivery++;
            if (line.Contains("Exit game", ignoreCase) || line.Contains("Exit the game", ignoreCase))
            {
                result = new Snapshot { Exit = i };
                continue;
            }
            // "File (...) is yours" is an inventory listing and may contain several old jobs.
            // Only a start/continue event identifies the active delivery.
            if (line.Contains("- Starting delivery", ignoreCase) || line.Contains("- Delivery exist", ignoreCase))
            {
                result.Activity = result.Start = i;
                result.FinishedId = null;
                result.DeliveryId = TryExtractTbJobId(line);
            }
            if ((line.Contains("- Delivered", ignoreCase) && !line.Contains("- Delivered save", ignoreCase))
                || line.Contains("- Cancelled", ignoreCase))
            {
                result.Activity = result.Finish = i;
                result.WasDelivered = line.Contains("- Delivered", ignoreCase);
                var delivered = Regex.Match(line, @"- Delivered\s+([0-9]+)\s*$", RegexOptions.IgnoreCase);
                result.FinishedId = delivered.Success && delivered.Groups[1].Value == result.DeliveryId
                    ? result.DeliveryId : null;
                result.DeliveryId = null;
                result.KmLost = false;
                result.DisconnectsAfterDelivery = 0;
            }
            if (line.Contains("Found owner files: 0") || line.Contains("Found files: 0")) result.Empty = i;
            if (line.TrimEnd().EndsWith("Found files: 1", ignoreCase)) result.FoundFiles = i;
            if (line.Contains("Decrypt delivered ok", ignoreCase)) result.Decrypted = i;
            if (line.Contains("File is uploaded", ignoreCase)) result.Uploaded = i;
            if (line.Contains("Tollgate", ignoreCase) || line.Contains("Ferry", ignoreCase)) result.Activity = i;
        }
        if (result.Exit > Math.Max(result.Activity, result.ProfileLoad)) return new Snapshot();
        return result;
    }

    private static string? TryExtractTbJobId(string line)
    {
        // Формат: "- Delivery exist, continue 1778553643 (roma > roma)"
        var match = Regex.Match(line, "Delivery exist,\\s*continue\\s+(?<id>\\d+)", RegexOptions.IgnoreCase);
        if (match.Success) return match.Groups["id"].Value.Trim();

        // Формат: "- Starting delivery 1778553643 (roma > roma)"
        match = Regex.Match(line, "Starting delivery\\s+(?<id>\\d+)", RegexOptions.IgnoreCase);
        if (match.Success) return match.Groups["id"].Value.Trim();

        // Формат JSON: "delivery_id": "1778553643"
        match = Regex.Match(line, "\"delivery_id\"\\s*:\\s*\"(?<id>[^\"]+)\"", RegexOptions.IgnoreCase);
        if (match.Success) return match.Groups["id"].Value;

        // Формат с : или =
        match = Regex.Match(line, "delivery_id\\s*[:=]\\s*(?<id>[^\\s]+)", RegexOptions.IgnoreCase);
        if (match.Success) return match.Groups["id"].Value.Trim();

        return null;
    }
}
