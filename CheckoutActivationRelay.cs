using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace ETSOverlay;

// The URI/IPC carries a short-lived advisory receipt selector, not a credential or grant.
// Keep it out of object dumps; callers explicitly need the wire value at the protocol boundary.
internal sealed class CheckoutActivationSelection
{
    internal const int Length = 43;
    internal string WireValue { get; }
    private CheckoutActivationSelection(string value) => WireValue = value;
    public override string ToString() => "[checkout selection]";

    internal static CheckoutActivationSelection? Parse(ReadOnlySpan<char> input)
    {
        if (input.Length != Length || !"AEIMQUYcgkosw048".Contains(input[^1])) return null;
        foreach (char c in input)
            if (!char.IsAsciiLetterOrDigit(c) && c is not '-' and not '_') return null;
        return new(input.ToString());
    }
}

internal sealed record DesktopActivationRequest(CheckoutActivationSelection? Checkout)
{
    internal static DesktopActivationRequest General { get; } = new((CheckoutActivationSelection?)null);
}

internal static class CheckoutActivationRelay
{
    private const byte Terminator = (byte)'\n';
    internal static string Name { get; } = "TruckSim_Widget_CheckoutIntent_v1_" +
        Process.GetCurrentProcess().SessionId.ToString(System.Globalization.CultureInfo.InvariantCulture) + DevInstance.InstanceSuffix;

    internal static async Task ReceiveAsync(string name, Action<CheckoutActivationSelection> receive, CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            try
            {
                using var server = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await server.WaitForConnectionAsync(stop).ConfigureAwait(false);
                using var budget = CancellationTokenSource.CreateLinkedTokenSource(stop);
                budget.CancelAfter(TimeSpan.FromSeconds(2));
                var frame = new byte[CheckoutActivationSelection.Length + 1];
                await server.ReadExactlyAsync(frame, budget.Token).ConfigureAwait(false);
                if (frame[^1] != Terminator ||
                    CheckoutActivationSelection.Parse(Encoding.ASCII.GetString(frame, 0, frame.Length - 1)) is not { } parsed)
                    continue;
                receive(parsed);
                await server.WriteAsync(new byte[] { 1 }, budget.Token).ConfigureAwait(false);
            }
            catch (Exception e) when (e is IOException or OperationCanceledException or UnauthorizedAccessException)
            {
                if (stop.IsCancellationRequested) return;
                // Refuse malformed/abandoned same-user clients without busy-looping or logging frames.
                try { await Task.Delay(50, stop).ConfigureAwait(false); }
                catch (OperationCanceledException) { return; }
            }
        }
    }

    internal static async Task<bool> SendAsync(string name, CheckoutActivationSelection checkout, CancellationToken ct)
    {
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromMilliseconds(1500));
        try
        {
            using var client = new NamedPipeClientStream(".", name, PipeDirection.InOut,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            await client.ConnectAsync(budget.Token).ConfigureAwait(false);
            await client.WriteAsync(Encoding.ASCII.GetBytes(checkout.WireValue + "\n"), budget.Token).ConfigureAwait(false);
            var acknowledged = new byte[1];
            await client.ReadExactlyAsync(acknowledged, budget.Token).ConfigureAwait(false);
            return acknowledged[0] == 1;
        }
        catch (Exception e) when (e is IOException or OperationCanceledException or UnauthorizedAccessException or TimeoutException)
        {
            return false;
        }
    }
}
