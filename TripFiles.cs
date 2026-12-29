using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace ETSOverlay;

// Keep the normal save synchronous. A reader without FileShare.Delete can
// temporarily prevent Windows from replacing an otherwise writable file.
internal sealed class TripFiles(Action<string> log)
{
    private readonly Dictionary<string, Pending> pending = new(StringComparer.OrdinalIgnoreCase);
    private readonly object gate = new();

    internal static string Read(string path)
    {
        using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    internal void Save(string path, string json) => Apply(path, json);
    internal void Delete(string path) => Apply(path, null);

    private void Apply(string path, string? json)
    {
        lock (gate)
        {
            // Supersede any delayed operation, including a delete followed by reuse.
            pending.Remove(path);
            try { Commit(path, json); }
            catch (Exception ex) when (IsBusy(ex))
            {
                var token = new Pending();
                pending[path] = token;
                token.Work = Retry(path, json, token);
            }
        }
    }

    private sealed class Pending { internal Task Work = Task.CompletedTask; }
    private static bool IsBusy(Exception ex) =>
        (ex is IOException or UnauthorizedAccessException) && (ex.HResult & 0xffff) is 5 or 32 or 33;

    private static void Commit(string path, string? json)
    {
        if (json == null) { File.Delete(path); return; }
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, json);
        try { File.Move(tmp, path, true); }
        catch
        {
            try { File.Delete(tmp); }
            catch (Exception cleanup) when (IsBusy(cleanup)) { }
            throw;
        }
    }

    private async Task Retry(string path, string? json, Pending token)
    {
        foreach (int delay in new[] { 20, 50, 100, 200, 400 })
        {
            await Task.Delay(delay).ConfigureAwait(false);
            lock (gate)
            {
                if (!pending.TryGetValue(path, out var current) || current != token) return;
                try { Commit(path, json); }
                catch (Exception ex) when (IsBusy(ex) && delay < 400) { continue; }
                catch (Exception ex) { log($"[ERROR] Trip file {path}: {ex.Message}"); }
                pending.Remove(path);
                return;
            }
        }
    }

    internal void Flush()
    {
        Task[] tasks;
        lock (gate) tasks = pending.Values.Select(item => item.Work).ToArray();
        if (tasks.Length != 0) Task.WaitAll(tasks, 1000);
    }
}
