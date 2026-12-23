using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Duende.IdentityModel.Client;
using Duende.IdentityModel.OidcClient;
using Duende.IdentityModel.OidcClient.Browser;
using Duende.IdentityModel.OidcClient.Results;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using TruckSimActivationConfiguration;

namespace ETSOverlay;

internal enum DesktopActivationProcessRoute { Normal, Ignore, QueueHere, SignalExisting }

internal static class DesktopActivationIntent
{
    internal const string LaunchUri = "trucksim-widget://activate";
    // Windows URL-protocol dispatch canonicalizes the bare authority by appending one slash.
    // Accept only those two literal intent forms, not arbitrary URI normalization or parameters.
    internal const string ShellLaunchUri = LaunchUri + "/";
    internal const string CheckoutUriPrefix = ShellLaunchUri + "checkout/";
    internal static bool IsExact(string[]? args) => args is { Length: 1 } &&
        (string.Equals(args[0], LaunchUri, StringComparison.Ordinal) ||
         string.Equals(args[0], ShellLaunchUri, StringComparison.Ordinal));
    internal static bool IsProtocolInvocation(string[]? args) => args?.Any(arg =>
        arg?.TrimStart().StartsWith("trucksim-widget:", StringComparison.OrdinalIgnoreCase) == true) == true;

    internal static DesktopActivationRequest? Parse(string[]? args)
    {
        if (IsExact(args)) return DesktopActivationRequest.General;
        if (args is not [{ } uri] || !uri.StartsWith(CheckoutUriPrefix, StringComparison.Ordinal)) return null;
        return CheckoutActivationSelection.Parse(uri.AsSpan(CheckoutUriPrefix.Length)) is { } selection
            ? new DesktopActivationRequest(selection) : null;
    }

    internal static DesktopActivationProcessRoute Route(string[]? args, bool configured, bool isPrimary)
    {
        if (!IsProtocolInvocation(args)) return DesktopActivationProcessRoute.Normal;
        if (!configured || Parse(args) == null) return DesktopActivationProcessRoute.Ignore;
        return isPrimary ? DesktopActivationProcessRoute.QueueHere : DesktopActivationProcessRoute.SignalExisting;
    }
}

internal sealed record DesktopActivationPin(string Origin, string Issuer, string ClientId, string Resource)
{
    internal static DesktopActivationPin? Current
    {
        get
        {
#if DEBUG
            // Deliberately fixture-only until a separately pinned production issuer and rollout exist.
            if (DevInstance.IsIsolated && DevInstance.ApiBaseUrl == "http://127.0.0.1:17424")
                return new("http://127.0.0.1:17424", "http://127.0.0.1:17421/api/auth",
                    "trucksim-native-fixture", "https://activation-api.example.test");
#endif
            var production = DesktopActivationReleaseConfiguration.Enabled;
            return production == null ? null : new(production.ApiOrigin, production.Issuer, production.ClientId, production.Resource);
        }
    }

    internal bool AllowsOrigin(Uri? uri) => uri?.IsAbsoluteUri == true &&
        string.Equals(uri.GetLeftPart(UriPartial.Authority), new Uri(Issuer).GetLeftPart(UriPartial.Authority),
            StringComparison.Ordinal) &&
        string.IsNullOrEmpty(uri.UserInfo) && string.IsNullOrEmpty(uri.Fragment);
}

internal sealed record DesktopActivationCapabilities(bool Available, string? Issuer, string? ClientId, string? Resource,
    bool CheckoutSelectionAvailable = false, string? CheckoutClientId = null,
    string? ExtendedEmailProofClientId = null, int EmailVerificationTtlSeconds = 0,
    bool CheckoutDeviceBindingRequired = false, string? CancellableClientId = null, string? CancellableCheckoutClientId = null)
{
    internal bool Matches(DesktopActivationPin pin) => Available && Issuer == pin.Issuer &&
        ClientId == pin.ClientId && Resource == pin.Resource;
}

internal sealed record DesktopActivationGrant(string? Token, string? Error)
{
    internal bool Success => !string.IsNullOrWhiteSpace(Token) && Error == null;
}

internal sealed record DesktopActivationExchange(LicenseResponse? Response, string? Error)
{
    internal bool CanStore => Error == null && Response is
        { Success: true, License: { Status: "active" }, Device: { Status: "active" }, Features: not null } &&
        !string.IsNullOrWhiteSpace(Response.DeviceToken) &&
        !Response.DeviceToken.Any(char.IsWhiteSpace);

    internal bool ConfirmsCheckout(bool replaceExisting) => Response?.CheckoutSelectionConfirmed == true &&
        (!replaceExisting || Response.CheckoutReplacementConsented == true);
}

internal sealed class DesktopActivationClient
{
    private sealed class BrowserCancellationLease(HttpClient http, string issuer)
    {
        private readonly object sync = new();
        private bool registrationAcknowledged;
        private Task<string?>? revokeTask;
        private string? state;
        private string? challenge;
        private readonly string handle = B64(RandomNumberGenerator.GetBytes(32));
        private static string B64(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+','-').Replace('/','_');
        internal async Task<bool> Register(Uri authorize, CancellationToken ct)
        {
            var query = System.Web.HttpUtility.ParseQueryString(authorize.Query);
            if (query.GetValues("state") is not [{ } s] || !DesktopActivationBrowser.IsCheckoutState(s) ||
                query.GetValues("code_challenge") is not [{ Length:43 } c] || query.GetValues("code_challenge_method") is not ["S256"])
                return false;
            lock(sync) { state=s; challenge=c; }
            using var response = await http.PostAsJsonAsync(issuer + "/widget-session/start",
                new { state, codeChallenge=c, cancelCommitment=B64(SHA256.HashData(System.Text.Encoding.ASCII.GetBytes(handle))) },ct);
            bool registered = response.StatusCode == HttpStatusCode.NoContent;
            lock(sync) { registrationAcknowledged=registered; }
            return registered;
        }
        internal void CancelImmediately()
        {
            lock(sync) { if(registrationAcknowledged) revokeTask ??= RevokeCore(); }
        }
        internal Task<string?> Revoke() { lock(sync) return revokeTask ??= RevokeCore(); }
        private async Task<string?> RevokeCore()
        {
            if (state == null) return null;
            using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(6));
            try {
                for (int i=0;i<4;i++) {
                    try {
                        using var reply=await http.PostAsJsonAsync(issuer + "/widget-session/cancel",
                            new {state,codeChallenge=challenge,cancelHandle=handle},budget.Token);
                        if(reply.StatusCode==HttpStatusCode.NoContent) return null;
                        if(reply.StatusCode==HttpStatusCode.Conflict) return "cancel_already_committed";
                        if(reply.StatusCode!=HttpStatusCode.Accepted && (int)reply.StatusCode<500) break;
                    } catch(HttpRequestException) when(i<3) { }
                    await Task.Delay(250*(i+1),budget.Token);
                }
            } catch(Exception e) when(e is HttpRequestException or OperationCanceledException) { }
            return "cancel_unconfirmed";
        }
    }

    internal const string Scope = "openid email widget:activate";
    internal const string CheckoutClientId = "trucksim-widget-checkout-native-v3";
    internal const string ExtendedEmailClientId = "trucksim-widget-native-v3";
    private static readonly HttpClient Http = new(new HttpClientHandler
    {
        AllowAutoRedirect = false, UseCookies = false, UseProxy = false
    }) { Timeout = TimeSpan.FromSeconds(15) };
    private readonly DesktopActivationPin _pin;
    private readonly HttpClient _http;

    private readonly Func<Uri, CancellationToken, Task>? _openBrowser;
    private bool _canUseExtendedEmail;
    private bool _canUseCheckout;

    internal int BrowserWaitSeconds(bool checkout) =>
        checkout || _canUseExtendedEmail ? DesktopActivationTiming.ExtendedBrowserSeconds : DesktopActivationTiming.LegacyBrowserSeconds;

    internal TimeSpan NativeWait(bool checkout) =>
        TimeSpan.FromSeconds(checkout || _canUseExtendedEmail ? DesktopActivationTiming.ExtendedNativeSeconds : DesktopActivationTiming.LegacyNativeSeconds);

    internal string ClientFor(bool checkout) => checkout ? CheckoutClientId :
        _canUseExtendedEmail ? ExtendedEmailClientId : _pin.ClientId;

    internal DesktopActivationClient(DesktopActivationPin pin, HttpClient? http = null,
        Func<Uri, CancellationToken, Task>? openBrowser = null)
    {
        _pin = pin;
        _http = http ?? Http;
        _openBrowser = openBrowser;
    }

    internal Task<bool> IsRolloutAvailableAsync(CancellationToken cancellationToken = default) =>
        IsRolloutAvailableCoreAsync(checkout: false, cancellationToken);

    internal Task<bool> IsCheckoutRolloutAvailableAsync(CancellationToken cancellationToken = default) =>
        IsRolloutAvailableCoreAsync(checkout: true, cancellationToken);

    private async Task<bool> IsRolloutAvailableCoreAsync(bool checkout, CancellationToken cancellationToken)
    {
        _canUseExtendedEmail = _canUseCheckout = false;
        try
        {
            using var response = await _http.GetAsync(_pin.Origin + "/desktop-activation/capabilities", cancellationToken);
            if (!response.IsSuccessStatusCode) return false;
            var capabilities = await response.Content.ReadFromJsonAsync<DesktopActivationCapabilities>(
                cancellationToken: cancellationToken);
            bool matched = capabilities?.Matches(_pin) == true;
            bool extendedTtl = matched && capabilities!.EmailVerificationTtlSeconds == DesktopActivationTiming.EmailProofSeconds;
            _canUseExtendedEmail = extendedTtl && capabilities!.CancellableClientId == ExtendedEmailClientId;
            _canUseCheckout = extendedTtl && capabilities!.CheckoutSelectionAvailable &&
                capabilities.CancellableCheckoutClientId == CheckoutClientId && capabilities.CheckoutDeviceBindingRequired;
            return matched && (checkout ? _canUseCheckout : _canUseExtendedEmail);
        }
        catch (Exception e) when (e is HttpRequestException or JsonException or OperationCanceledException or NotSupportedException)
        {
            return false;
        }
    }

    internal async Task<string?> ActivateDeviceInBrowserAsync(LicenseManager manager, string deviceName,
        string appVersion, bool ukrainian, CancellationToken cancellationToken, CheckoutActivationSelection? checkout = null)
    {
        if (checkout != null ? !_canUseCheckout : !_canUseExtendedEmail) return "activation_unavailable";
        DesktopActivationLoopback? loopback = null;
        bool replaceExisting = checkout != null && manager.HasValidToken;
        string hardwareHash = manager.HardwareHash;
        if (checkout != null && string.IsNullOrWhiteSpace(hardwareHash)) return "verification_failed";
        var lease = new BrowserCancellationLease(_http, _pin.Issuer);
        using var onCancel = cancellationToken.Register(lease.CancelImmediately);
        string? error = "verification_failed";
        try
        {
            loopback = DesktopActivationLoopback.Create(ukrainian);
            error = await manager.ActivateFromBrowserAsync(
                ct => AuthorizeAsync(ct, loopback, checkout, replaceExisting, hardwareHash, lease),
                (token, ct) => ExchangeAsync(token, hardwareHash, deviceName, appVersion, ct, checkout, replaceExisting),
                cancellationToken, checkout: checkout, replaceExisting: replaceExisting);
            if (error != null)
            {
                var outcome = await lease.Revoke();
                if (error == "cancelled" || cancellationToken.IsCancellationRequested) error = outcome ?? "cancelled";
            }
            return error;
        }
        catch (OperationCanceledException) { return error = await lease.Revoke() ?? "cancelled"; }
        catch (Exception e) when (e is HttpListenerException or IOException or InvalidOperationException)
        {
            return error;
        }
        finally
        {
            loopback?.CompleteBrowserPresentation(error switch
            {
                null => DesktopActivationBrowserOutcome.Stored,
                "cancelled" => DesktopActivationBrowserOutcome.Cancelled,
                "license_already_active" => DesktopActivationBrowserOutcome.AlreadyActive,
                _ => DesktopActivationBrowserOutcome.Failed
            });
        }
    }

    internal Task<DesktopActivationGrant> AuthorizeAsync(CancellationToken cancellationToken) =>
        AuthorizeAsync(cancellationToken, null);

    private async Task<DesktopActivationGrant> AuthorizeAsync(CancellationToken cancellationToken,
        DesktopActivationLoopback? browserLoopback, CheckoutActivationSelection? checkout = null, bool replaceExisting = false,
        string hardwareHash = "", BrowserCancellationLease? lease = null)
    {
        try
        {
            using var owned = browserLoopback == null ? DesktopActivationLoopback.Create() : null;
            var listen = browserLoopback ?? owned!;
            var nonce = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            string clientId = ClientFor(checkout != null);
            var oidc = new OidcClient(new OidcClientOptions
            {
                Authority = _pin.Issuer,
                ClientId = clientId,
                RedirectUri = listen.RedirectUri.AbsoluteUri,
                Scope = Scope,
                Resource = [_pin.Resource],
                Browser = new DesktopActivationBrowser(_pin, listen, _openBrowser, checkout, replaceExisting,
                    prepareCheckout: checkout == null ? null : (state, ct) => PrepareCheckoutIntentAsync(checkout, state, hardwareHash, ct),
                    registerCancellation: lease == null ? null : lease.Register),
                BackchannelHandler = new DesktopActivationBackchannel(_pin),
                LoadProfile = true,
                Policy = new Policy
                {
                    RequireIdentityTokenSignature = true,
                    Discovery = new DiscoveryPolicy
                    {
                        RequireHttps = true,
                        AllowHttpOnLoopback = new Uri(_pin.Origin).IsLoopback
                    }
                },
                IdentityTokenValidator = new DesktopActivationIdentityTokenValidator(_pin.Issuer, clientId, nonce)
            });
            var result = await oidc.LoginAsync(new LoginRequest
            {
                BrowserTimeout = BrowserWaitSeconds(checkout != null),
                FrontChannelExtraParameters = new Parameters { { "nonce", nonce }, { "prompt", "consent" } },
                BackChannelExtraParameters = new Parameters { { "resource", _pin.Resource } }
            }, cancellationToken);
            if (result.IsError)
                return new(null, result.Error is "access_denied" or "UserCancel" or "Timeout" ? "cancelled" : "verification_failed");
            return !string.IsNullOrWhiteSpace(result.AccessToken) &&
                string.IsNullOrEmpty(result.RefreshToken) &&
                result.User.FindFirst("sub")?.Value is { Length: > 0 } &&
                string.Equals(result.User.FindFirst("email_verified")?.Value, "true", StringComparison.OrdinalIgnoreCase)
                ? new(result.AccessToken, null) : new(null, "verification_failed");
        }
        catch (OperationCanceledException) { return new(null, "cancelled"); }
        catch (Exception) { return new(null, "verification_failed"); }
    }

    internal async Task<bool> PrepareCheckoutIntentAsync(CheckoutActivationSelection checkout, string state,
        string hardwareHash, CancellationToken cancellationToken)
    {
        if (!_canUseCheckout || !DesktopActivationBrowser.IsCheckoutState(state) || string.IsNullOrWhiteSpace(hardwareHash))
            return false;
        // Exact checkout only: record a short-lived commitment before opening the browser.
        // This isn't an authorization, a token exchange, or a request for a license/device.
        using var request = new HttpRequestMessage(HttpMethod.Post, _pin.Origin + "/desktop-activation/checkout-intent")
        {
            Content = JsonContent.Create(new { checkoutSelection = checkout.WireValue, state, hardwareHash })
        };
        request.Headers.CacheControl = new CacheControlHeaderValue { NoStore = true };
        try
        {
            using var response = await _http.SendAsync(request, cancellationToken);
            return response.StatusCode == HttpStatusCode.NoContent;
        }
        catch (HttpRequestException) { return false; }
    }

    internal async Task<DesktopActivationExchange> ExchangeAsync(string accessToken, string hardwareHash,
        string deviceName, string appVersion, CancellationToken cancellationToken,
        CheckoutActivationSelection? checkout = null, bool replaceExisting = false)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, _pin.Origin + "/desktop-activation/exchange")
            {
                Content = checkout == null
                    ? JsonContent.Create(new { hardwareHash, deviceName, appVersion })
                    : JsonContent.Create(new { hardwareHash, deviceName, appVersion, checkoutSelection = checkout.WireValue })
            };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
            using var response = await _http.SendAsync(request, cancellationToken);
            var data = await response.Content.ReadFromJsonAsync<LicenseResponse>(cancellationToken: cancellationToken);
            if (!response.IsSuccessStatusCode || data?.Success != true)
                return new(null, data?.Error switch
                {
                    "authentication_required" or "license_not_found" or "license_selection_required" or
                    "activation_attempt_used" or "device_limit_reached" or "temporarily_unavailable" or
                    "license_already_active" or "checkout_selection_expired" or "checkout_selection_mismatch" or
                    "checkout_selection_unavailable" => data.Error,
                    _ => "exchange_failed"
                });
            var success = new DesktopActivationExchange(data, null);
            // A legacy endpoint that ignores the optional selection must never silently issue
            // some other license; the exact exchange contract must explicitly confirm both facts.
            if (!success.CanStore || (checkout != null && !success.ConfirmsCheckout(replaceExisting)))
                return new(null, "exchange_failed");
            return success;
        }
        catch (OperationCanceledException) { return new(null, "cancelled"); }
        catch (Exception e) when (e is HttpRequestException or JsonException or FormatException or NotSupportedException)
        {
            return new(null, "exchange_failed");
        }
    }
}

internal sealed class DesktopActivationBackchannel(DesktopActivationPin pin)
    : DelegatingHandler(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false, UseCookies = false })
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (!pin.AllowsOrigin(request.RequestUri))
            throw new InvalidOperationException("Activation issuer does not match the configured origin.");
        return base.SendAsync(request, cancellationToken);
    }
}

internal sealed class DesktopActivationLoopback : IDisposable
{
    private readonly HttpListener _listener;
    private readonly bool? _ukrainianForCompletion;
    private readonly Func<DateTimeOffset>? _clockForTests;
    private readonly CancellationTokenSource? _presentationLifetime;
    private readonly TaskCompletionSource<DesktopActivationBrowserOutcome>? _outcome;
    private readonly string _cookieName;
    private readonly string _cookieValue;
    private Task? _presentation;
    private int _disposed;
    internal const string CallbackPath = "/trucksim/callback";
    internal const string CompletionPath = "/trucksim/complete";
    internal Uri RedirectUri { get; }
    private Uri CompletionUri { get; }

    private DesktopActivationLoopback(HttpListener listener, Uri origin, bool? ukrainianForCompletion,
        Func<DateTimeOffset>? clockForTests)
    {
        _listener = listener;
        _ukrainianForCompletion = ukrainianForCompletion;
        _clockForTests = clockForTests;
        _cookieName = "tsw_activation_" + origin.Port.ToString(System.Globalization.CultureInfo.InvariantCulture);
        _cookieValue = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        if (_ukrainianForCompletion.HasValue)
        {
            _outcome = new(TaskCreationOptions.RunContinuationsAsynchronously);
            _presentationLifetime = new();
        }
        RedirectUri = new Uri(origin, CallbackPath);
        CompletionUri = new Uri(origin, CompletionPath);
    }

    internal static DesktopActivationLoopback Create(bool? ukrainianForCompletion = null,
        Func<DateTimeOffset>? clockForTests = null)
    {
        // HttpListener has no port=0: use OS allocation and retry bind collisions before opening any browser.
        for (int i = 0; i < 5; i++)
        {
            using var reserve = new TcpListener(IPAddress.Loopback, 0);
            reserve.Start();
            int port = ((IPEndPoint)reserve.LocalEndpoint).Port;
            reserve.Stop();
            var origin = new Uri($"http://127.0.0.1:{port}/");
            var receiver = new HttpListener();
            receiver.Prefixes.Add(origin.AbsoluteUri);
            try
            {
                receiver.Start();
                return new DesktopActivationLoopback(receiver, origin, ukrainianForCompletion, clockForTests);
            }
            catch (HttpListenerException e) when (e.NativeErrorCode != 5) { receiver.Close(); }
            catch { receiver.Close(); throw; }
        }
        throw new InvalidOperationException("Could not start the local activation callback.");
    }

    internal async Task<string> WaitAsync(CancellationToken cancellationToken, string? expectedState = null)
    {
        while (true)
        {
            var context = await _listener.GetContextAsync().WaitAsync(cancellationToken);
            var request = context.Request;
            if (!IsExactGet(request, RedirectUri) ||
                request.RawUrl is not { Length: <= 8192 } raw ||
                !raw.StartsWith(CallbackPath + "?", StringComparison.Ordinal))
            {
                CloseEmpty(context.Response, 404);
                continue;
            }

            var state = request.QueryString.GetValues("state");
            var code = request.QueryString.GetValues("code");
            var error = request.QueryString.GetValues("error");
            bool oneResult = (code is [{ Length: > 0 }] && error == null) ||
                             (error is [{ Length: > 0 }] && code == null);
            if (state is not [{ Length: > 0 }] || !oneResult ||
                (expectedState != null && !string.Equals(state[0], expectedState, StringComparison.Ordinal)))
            {
                CloseEmpty(context.Response, 404);
                continue;
            }

            string callback = request.Url!.AbsoluteUri;
            if (_presentationLifetime != null)
            {
                ApplyHeaders(context.Response);
                context.Response.RedirectLocation = CompletionPath;
                // Per-attempt browser binding: top-level 303 navigation works across the issuer's
                // site; the cookie is HttpOnly, host-only, short-lived and scoped to the result path.
                context.Response.Headers["Set-Cookie"] =
                    _cookieName + "=" + _cookieValue + "; Path=" + CompletionPath + "; Max-Age=180; HttpOnly; SameSite=Lax";
                context.Response.StatusCode = 303;
                context.Response.ContentLength64 = 0;
                context.Response.Close();
                _presentationLifetime.CancelAfter(TimeSpan.FromSeconds(60));
                _presentation = ServeCompletionAsync(_presentationLifetime.Token);
            }
            else
            {
                // Non-interactive authorization tests don't own a browser result presentation.
                ApplyHeaders(context.Response);
                context.Response.StatusCode = 200;
                context.Response.ContentType = "text/plain; charset=utf-8";
                var body = System.Text.Encoding.UTF8.GetBytes("Return to TruckSim Widget to finish activation.");
                context.Response.ContentLength64 = body.Length;
                await context.Response.OutputStream.WriteAsync(body, cancellationToken);
                context.Response.Close();
            }
            return callback;
        }
    }

    internal void CompleteBrowserPresentation(DesktopActivationBrowserOutcome outcome)
    {
        if (_outcome?.TrySetResult(outcome) != true) return;
        // Never wait for Chrome/Edge to render or close before unblocking the native dialog.
        if (_presentation == null) Dispose();
        else
        {
            try { _presentationLifetime!.CancelAfter(TimeSpan.FromSeconds(15)); }
            catch (ObjectDisposedException) { }
        }
    }

    private async Task ServeCompletionAsync(CancellationToken ct)
    {
        try
        {
            while (true)
            {
                var context = await _listener.GetContextAsync().WaitAsync(ct);
                var request = context.Request;
                if (!IsExactGet(request, CompletionUri) || request.RawUrl != CompletionPath ||
                    !string.Equals(request.Cookies[_cookieName]?.Value, _cookieValue, StringComparison.Ordinal))
                {
                    CloseEmpty(context.Response, 404);
                    continue;
                }

                // Headers and body are not sent until the normal ownership, exchange and DPAPI
                // commit path reports the outcome. A rejected/cancelled attempt never closes a tab.
                var outcome = await _outcome!.Task.WaitAsync(ct);
                var response = context.Response;
                ApplyHeaders(response);
                response.Headers["Set-Cookie"] =
                    _cookieName + "=; Path=" + CompletionPath + "; Max-Age=0; HttpOnly; SameSite=Lax";
                var page = DesktopActivationBrowserResultPage.Render(outcome, _ukrainianForCompletion!.Value,
                    _clockForTests?.Invoke());
                response.Headers["Content-Security-Policy"] = page.Policy;
                response.StatusCode = 200;
                response.ContentType = "text/html; charset=utf-8";
                var document = System.Text.Encoding.UTF8.GetBytes(page.Html);
                response.ContentLength64 = document.Length;
                response.KeepAlive = false;
                response.Close(document, willBlock: true);
                // Windows HTTP.sys may still be draining a larger embedded result. Do not
                // tear down the listener immediately and reset the browser's response body.
                await Task.Delay(TimeSpan.FromMilliseconds(1200), ct);
                return;
            }
        }
        catch (Exception e) when (e is OperationCanceledException or HttpListenerException or ObjectDisposedException or IOException)
        {
            // A browser tab can close early. Native activation still owns its separate outcome.
        }
        finally { Dispose(); }
    }

    private static bool IsExactGet(HttpListenerRequest request, Uri target) =>
        request.HttpMethod == "GET" &&
        request.RemoteEndPoint is { } peer && IPAddress.IsLoopback(peer.Address) &&
        request.Url is { } url && url.GetLeftPart(UriPartial.Path) == target.AbsoluteUri;

    private static void ApplyHeaders(HttpListenerResponse response)
    {
        response.Headers["Cache-Control"] = "no-store";
        response.Headers["Referrer-Policy"] = "no-referrer";
        response.Headers["X-Content-Type-Options"] = "nosniff";
        response.Headers["X-Frame-Options"] = "DENY";
        response.Headers["Content-Security-Policy"] = "default-src 'none'; frame-ancestors 'none'; base-uri 'none'; form-action 'none'";
    }

    private static void CloseEmpty(HttpListenerResponse response, int status)
    {
        ApplyHeaders(response);
        response.StatusCode = status;
        response.ContentLength64 = 0;
        response.Close();
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _listener.Close();
        _presentationLifetime?.Dispose();
    }
}


internal sealed class DesktopActivationBrowser(DesktopActivationPin pin, DesktopActivationLoopback listener,
    Func<Uri, CancellationToken, Task>? openBrowser, CheckoutActivationSelection? checkout = null,
    bool replaceExisting = false, TimeProvider? clock = null,
    Func<string, CancellationToken, Task<bool>>? prepareCheckout = null,
    Func<Uri, CancellationToken, Task<bool>>? registerCancellation = null) : IBrowser
{
    public async Task<BrowserResult> InvokeAsync(BrowserOptions options, CancellationToken cancellationToken = default)
    {
        if (!Uri.TryCreate(options.StartUrl, UriKind.Absolute, out var authorize) || !pin.AllowsOrigin(authorize) ||
            authorize.GetLeftPart(UriPartial.Path) != pin.Issuer + "/oauth2/authorize" ||
            !Uri.TryCreate(options.EndUrl, UriKind.Absolute, out var end) || end != listener.RedirectUri)
            return new() { ResultType = BrowserResultType.UnknownError, Error = "verification_failed" };

        using var browserDeadline = new CancellationTokenSource(options.Timeout, clock ?? TimeProvider.System);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, browserDeadline.Token);
        try
        {
            var expectedState = System.Web.HttpUtility.ParseQueryString(authorize.Query).GetValues("state");
            if (expectedState is not [{ Length: > 0 }])
                return new() { ResultType = BrowserResultType.UnknownError, Error = "verification_failed" };
            var destination = checkout == null ? authorize : BuildCheckoutNavigation(pin, authorize, checkout, replaceExisting);
            if (destination == null || (registerCancellation != null && !await registerCancellation(authorize, timeout.Token)) || (checkout != null &&
                (!IsCheckoutState(expectedState[0]) || prepareCheckout == null ||
                    !await prepareCheckout(expectedState[0], timeout.Token))))
                return new() { ResultType = BrowserResultType.UnknownError, Error = "verification_failed" };
            timeout.Token.ThrowIfCancellationRequested();
            var receiving = listener.WaitAsync(timeout.Token, expectedState[0]);
            if (openBrowser == null)
                Process.Start(new ProcessStartInfo(destination.AbsoluteUri) { UseShellExecute = true });
            else
                await openBrowser(destination, timeout.Token);
            return new()
            {
                ResultType = BrowserResultType.Success,
                Response = await receiving
            };
        }
        catch (OperationCanceledException)
        {
            return new() { ResultType = cancellationToken.IsCancellationRequested ? BrowserResultType.UserCancel : BrowserResultType.Timeout };
        }
        catch (Exception) { return new() { ResultType = BrowserResultType.UnknownError, Error = "verification_failed" }; }
        finally { timeout.Cancel(); }
    }

    internal static bool IsCheckoutState(string state) => state.Length is >= 16 and <= 256 &&
        state.All(c => c is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or >= '0' and <= '9' or '.' or '_' or '~' or '-');

    internal static Uri? BuildCheckoutNavigation(DesktopActivationPin pin, Uri authorize,
        CheckoutActivationSelection checkout, bool replaceExisting)
    {
        if (!pin.AllowsOrigin(authorize) || authorize.GetLeftPart(UriPartial.Path) != pin.Issuer + "/oauth2/authorize")
            return null;
        var query = System.Web.HttpUtility.ParseQueryString(authorize.Query);
        if (query.GetValues("client_id") is not [{ } client] || client != DesktopActivationClient.CheckoutClientId ||
            query.GetValues("prompt") is not ["consent"] || query.GetValues("state") is not [{ } state] ||
            !IsCheckoutState(state) || query.GetValues("checkout_selection") != null ||
            query.GetValues("replace_existing") != null)
            return null;
        // The issuer's browser wrapper removes the fragment before its same-origin POST. It never
        // accompanies the initial HTTP request, Referer, callback, or native log.
        string fragment = "checkout_selection=" + checkout.WireValue + (replaceExisting ? "&replace_existing=1" : "");
        return new Uri(authorize.GetLeftPart(UriPartial.Authority) + "/activate/checkout" + authorize.Query + "#" + fragment);
    }
}

internal static class DesktopActivationTiming
{
    internal const int LegacyBrowserSeconds = 5 * 60;
    internal const int LegacyNativeSeconds = 6 * 60;
    internal const int PreSendSeconds = 5 * 60;
    internal const int EmailProofSeconds = 15 * 60;
    internal const int ExtendedBrowserSeconds = EmailProofSeconds;
    internal const int ExtendedNativeSeconds = ExtendedBrowserSeconds + 60;
}

internal sealed class DesktopActivationIdentityTokenValidator(string issuer, string clientId, string nonce) : IIdentityTokenValidator
{
    public async Task<IdentityTokenValidationResult> ValidateAsync(string identityToken, OidcClientOptions options,
        CancellationToken cancellationToken = default)
    {
        if (options.ProviderInformation.IssuerName != issuer || options.ProviderInformation.KeySet is null)
            return new() { Error = "invalid_claims" };
        var keys = options.ProviderInformation.KeySet.Keys.Where(k => k.Kty == "RSA" && (k.Alg is null or "RS256"))
            .Select(k => new Microsoft.IdentityModel.Tokens.JsonWebKey
            {
                Kty = k.Kty, Kid = k.Kid, N = k.N, E = k.E, Alg = k.Alg
            }).ToArray();
        if (keys.Length == 0) return new() { Error = "invalid_signature" };
        var handler = new JsonWebTokenHandler { MapInboundClaims = false };
        var valid = await handler.ValidateTokenAsync(identityToken, new TokenValidationParameters
        {
            ValidateIssuerSigningKey = true,
            IssuerSigningKeys = keys,
            RequireSignedTokens = true,
            ValidateIssuer = true,
            ValidIssuer = issuer,
            ValidateAudience = true,
            ValidAudience = clientId,
            ValidateLifetime = true,
            RequireExpirationTime = true,
            ClockSkew = TimeSpan.FromSeconds(30),
            ValidAlgorithms = [SecurityAlgorithms.RsaSha256]
        });
        if (!valid.IsValid || valid.ClaimsIdentity == null || valid.SecurityToken is not JsonWebToken jwt)
            return new() { Error = "invalid_signature" };
        if (!jwt.TryGetClaim("nonce", out var tokenNonce) || tokenNonce.Value != nonce)
            return new() { Error = "invalid_nonce" };
        if (valid.ClaimsIdentity.FindFirst("sub")?.Value is not { Length: > 0 })
            return new() { Error = "invalid_claims" };
        return new()
        {
            User = new ClaimsPrincipal(valid.ClaimsIdentity),
            SignatureAlgorithm = jwt.Alg
        };
    }
}
