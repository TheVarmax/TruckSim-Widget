using System;
using System.Security.Cryptography;

namespace ETSOverlay;

internal enum DesktopActivationBrowserOutcome { Stored, Failed, Cancelled, AlreadyActive }

internal static class DesktopActivationBrowserResultPage
{
    private static readonly Lazy<string> Favicon = new(() =>
    {
        using var source = typeof(DesktopActivationBrowserResultPage).Assembly
            .GetManifestResourceStream("TruckSim.BrowserActivation.BrandIcon.png") ??
            throw new InvalidOperationException("The bundled activation browser icon is missing.");
        using var bytes = new System.IO.MemoryStream();
        source.CopyTo(bytes);
        return "data:image/png;base64," + Convert.ToBase64String(bytes.ToArray());
    });

    internal static (string Html, string Policy) Render(DesktopActivationBrowserOutcome outcome, bool ukrainian,
        DateTimeOffset? utcNow = null)
    {
        var (title, details, fallback, glyph) = (outcome, ukrainian) switch
        {
            (DesktopActivationBrowserOutcome.Stored, false) => ("TruckSim Widget is activated",
                "Your license is ready to use on this PC.",
                "This tab will close if your browser allows it. If it stays open, you can close it.", "✓"),
            (DesktopActivationBrowserOutcome.Stored, true) => ("TruckSim Widget активовано",
                "Ліцензія готова до використання на цьому комп’ютері.",
                "Ця вкладка закриється, якщо браузер це дозволить. Якщо вона залишилася відкритою, закрийте її вручну.", "✓"),
            (DesktopActivationBrowserOutcome.Cancelled, false) => ("Activation cancelled",
                "No new license was saved on this PC.",
                "You can close this tab and return to TruckSim Widget.", "–"),
            (DesktopActivationBrowserOutcome.Cancelled, true) => ("Активацію скасовано",
                "Нову ліцензію не збережено на цьому комп’ютері.",
                "Закрийте вкладку та поверніться до TruckSim Widget.", "–"),
            (DesktopActivationBrowserOutcome.AlreadyActive, false) => ("License already active",
                "Your existing license on this PC was not changed.",
                "You can close this tab and return to TruckSim Widget.", "✓"),
            (DesktopActivationBrowserOutcome.AlreadyActive, true) => ("Ліцензія вже активна",
                "Наявна ліцензія на цьому комп’ютері не змінилася.",
                "Закрийте вкладку та поверніться до TruckSim Widget.", "✓"),
            (_, false) => ("Activation did not finish",
                "TruckSim Widget could not confirm activation.",
                "Close this tab and return to TruckSim Widget for details or to try again.", "!"),
            (_, true) => ("Не вдалося завершити активацію",
                "TruckSim Widget не зміг підтвердити активацію.",
                "Закрийте вкладку та поверніться до TruckSim Widget, щоб переглянути деталі або повторити спробу.", "!")
        };
        bool stored = outcome == DesktopActivationBrowserOutcome.Stored;
        string color = outcome is DesktopActivationBrowserOutcome.Stored or DesktopActivationBrowserOutcome.AlreadyActive
            ? "ready" : "notice";
        var language = ukrainian ? "uk" : "en";
        string modeLabel = ukrainian ? "Активація на комп’ютері" : "Desktop activation";
        var season = DesktopActivationBrowserSeason.Render(utcNow ?? DateTimeOffset.UtcNow, ukrainian);
        // The browser decides if this one document can close its own tab. No browser UI/proxy,
        // no opener access, no persistent close setting, no other tab/window is addressed.
        string code = season.Clock + (stored ? "\nwindow.setTimeout(() => window.close(), 1100);" : "");
        string nonce = code.Length > 0 ? Convert.ToBase64String(RandomNumberGenerator.GetBytes(18)) : "";
        var script = code.Length > 0 ? $"""<script nonce="{nonce}">{code}</script>""" : "";
        var policy = "default-src 'none'; base-uri 'none'; form-action 'none'; frame-ancestors 'none'; style-src 'unsafe-inline'; " +
            "img-src data:; " +
            (code.Length > 0 ? $"script-src 'nonce-{nonce}'" : "script-src 'none'");
        var html = $$"""
            <!doctype html>
            <html lang="{{language}}">
            <meta charset="utf-8">
            <meta name="viewport" content="width=device-width, initial-scale=1">
            <title>{{title}}</title>
            <link rel="icon" type="image/png" href="{{Favicon.Value}}">
            <style>
            :root{color-scheme:dark;font:16px/1.55 Inter,'Segoe UI',system-ui,sans-serif;color:#f4f7fd;background:#0b1018}
            *{box-sizing:border-box}
            body{margin:0;min-height:100vh;display:grid;place-items:center;padding:24px;background:radial-gradient(ellipse at 50% 0%,#223758,#101b2b 45%,#0b1018 76%)}
            .frame{width:min(100%,584px)}
            main{width:100%;padding:31px;background:linear-gradient(150deg,#141f2e,#0d141f);border:1px solid #35435b;border-radius:22px;box-shadow:0 24px 80px #05081099}
            .brand{font-size:15px;font-weight:700;color:#9bc5ff;letter-spacing:.025em}
            .step{color:#a7cbff;font-size:13px;padding:4px 9px;border:1px solid #35435b;border-radius:40px;display:inline-block;margin:20px 0 12px}
            h1{font-size:37px;line-height:1.12;margin:0 0 13px;letter-spacing:-.035em}
            p{margin:0;color:#aeb9cb;overflow-wrap:break-word}
            .result{margin:24px 0 0;display:flex;gap:11px;align-items:baseline;padding:14px;border-radius:12px;border:1px solid #315e4c;background:#142820;color:#e1f4e9}
            .result span{font-weight:750;color:#67d7a3;flex:none}
            .notice{border-color:#625642;background:#2a251d;color:#f3e6d2}
            .notice span{color:#efce91}
            @media(max-width:400px){body{padding:14px}main{padding:17px;border-radius:16px}h1{font-size:27px}.step{margin-top:16px} }
            {{season.Css}}
            </style>
            <div class="frame">
            {{season.Snow}}
            {{season.Banner}}
            <main aria-labelledby="result-heading">
              <div class="brand">TruckSim Widget</div>
              <div class="step">{{modeLabel}}</div>
              <h1 id="result-heading">{{title}}</h1>
              <p>{{details}}</p>
              <p class="result {{color}}"><span aria-hidden="true">{{glyph}}</span>{{fallback}}</p>
            </main>
            {{season.Trail}}
            </div>
            {{script}}
            </html>
            """;
        return (html, policy);
    }
}
