using System;
using System.Net;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using ETSOverlay;
using Xunit;

namespace TruckSimWidget.Tests;

[Collection(SharedStateCollection.Name)]
public class LicenseDialogBrowserActivationTests
{
    private sealed class ControlledHandler : HttpMessageHandler
    {
        private TaskCompletionSource<HttpResponseMessage> _next = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Reset() => _next = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void CompleteJson(string json, HttpStatusCode status = HttpStatusCode.OK)
        {
            _next.TrySetResult(new HttpResponseMessage(status)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            });
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            _next.Task;
    }

    private static void RunSta(Func<Task> action)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            var frame = new DispatcherFrame();
            var dispatcher = Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            dispatcher.InvokeAsync(async () =>
            {
                try { await action(); }
                catch (Exception ex) { failure = ex; }
                finally { frame.Continue = false; }
            });
            Dispatcher.PushFrame(frame);
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure != null) throw new Exception("STA test failed", failure);
    }

    private static MainWindow CreateStubMainWindow()
    {
        var window = (MainWindow)RuntimeHelpers.GetUninitializedObject(typeof(MainWindow));
        var langField = typeof(MainWindow).GetField("_uiLanguage",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        langField?.SetValue(window, "en");
        return window;
    }

    [Fact]
    public void BrowserActivateButton_ShowsSpinnerWhileChecking_AndFollowsServerResponse()
    {
        RunSta(async () =>
        {
            var handler = new ControlledHandler();
            using var http = new HttpClient(handler);
            var pin = new DesktopActivationPin(
                "https://api.trucksim.uk",
                "https://trucksim.uk/api/auth",
                "trucksim-widget-native",
                "https://api.trucksim.uk/desktop-activation");
            var client = new DesktopActivationClient(pin, http);
            var main = CreateStubMainWindow();
            var licenseManager = new LicenseManager();

            var dialog = new LicenseDialog(main, licenseManager);
            var btn = (Button)dialog.FindName("BtnBrowserActivate")!;
            var spinner = (Canvas)dialog.FindName("BtnBrowserActivateSpinner")!;
            var text = (TextBlock)dialog.FindName("BtnBrowserActivateText")!;

            try
            {
                // 1. Start checking: button must be disabled with visible spinner and checking text
                var check1 = dialog.LoadDesktopActivationCapabilityAsync(client);
                Assert.False(btn.IsEnabled);
                Assert.Equal(Visibility.Visible, spinner.Visibility);
                Assert.Equal("Checking availability…", text.Text);

                // 2. Server returns available: true
                handler.CompleteJson("""
                    {
                      "available": true,
                      "issuer": "https://trucksim.uk/api/auth",
                      "clientId": "trucksim-widget-native",
                      "resource": "https://api.trucksim.uk/desktop-activation",
                      "cancellableClientId": "trucksim-widget-native-v3",
                      "cancellableCheckoutClientId": "trucksim-widget-checkout-native-v3",
                      "extendedEmailProofClientId": "trucksim-widget-native-v2",
                      "emailVerificationTtlSeconds": 900,
                      "checkoutClientId": "trucksim-widget-checkout-native",
                      "checkoutSelectionAvailable": true,
                      "checkoutDeviceBindingRequired": true
                    }
                    """);
                await check1;

                Assert.True(btn.IsEnabled);
                Assert.Equal(Visibility.Collapsed, spinner.Visibility);
                Assert.Equal("Activate in browser", text.Text);

                // 3. Re-check returns available: false
                handler.Reset();
                var check2 = dialog.LoadDesktopActivationCapabilityAsync(client);
                Assert.False(btn.IsEnabled);
                Assert.Equal(Visibility.Visible, spinner.Visibility);
                Assert.Equal("Checking availability…", text.Text);

                handler.CompleteJson("""{"available":false}""");
                await check2;

                Assert.False(btn.IsEnabled);
                Assert.Equal(Visibility.Collapsed, spinner.Visibility);
                Assert.Equal("Temporarily unavailable", text.Text);
            }
            finally
            {
                dialog.Close();
            }
        });
    }
}
