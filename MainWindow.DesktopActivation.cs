using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;

namespace ETSOverlay
{
    public partial class MainWindow
    {
        private LicenseDialog? _desktopLicenseDialog;
        private bool _desktopActivationRequestInProgress;
        private LicenseDialog GetOrCreateLicenseDialog()
        {
            if (_desktopLicenseDialog != null) return _desktopLicenseDialog;
            var dialog = new LicenseDialog(this);
            _desktopLicenseDialog = dialog;
            dialog.Closed += (_, _) => { if (ReferenceEquals(_desktopLicenseDialog, dialog)) _desktopLicenseDialog = null; };
            return dialog;
        }

        internal bool ReturnToWaitingActivation()
        {
            if (_desktopLicenseDialog is not { IsBrowserActivationPending: true } waiting) return false;
            waiting.ReturnToWaiting();
            return true;
        }

        internal void CloseSettingsForBrowserActivation()
        {
            _wasSettingsVisibleBeforeMinimize = false;
            if (_settingsWindow is not { } settings) return;
            var point = WindowGuard.GetSavablePosition(settings);
            if (double.IsFinite(point.X) && double.IsFinite(point.Y))
                (_savedSettingsLeft, _savedSettingsTop) = (point.X, point.Y);
            settings.CloseForBrowserActivation();
            _settingsWindow = null;
        }

        internal void OpenLicenseDialog()
        {
            if (ReturnToWaitingActivation()) return;
            var dialog = GetOrCreateLicenseDialog();
            if (!dialog.IsVisible) dialog.Show();
            if (dialog.WindowState == WindowState.Minimized) dialog.WindowState = WindowState.Normal;
            dialog.Activate();
        }

        internal IEnumerable<Window> GetBrowserHandoffWindows(LicenseDialog? dialog)
        {
            var windows = Application.Current?.Windows;
            if (windows == null) return [];
            return windows.OfType<Window>().Where(window =>
                ReferenceEquals(window, this) || ReferenceEquals(window, dialog) ||
                ReferenceEquals(window, _settingsWindow) || ReferenceEquals(window, _hudWindow) ||
                ReferenceEquals(window, _headerOverlay));
        }

        internal async Task HandleDesktopActivationIntentAsync(DesktopActivationRequest request)
        {
            if (_desktopActivationRequestInProgress || _desktopLicenseDialog?.IsBrowserActivationPending == true ||
                DesktopActivationPin.Current is not { } pin)
                return;

            _desktopActivationRequestInProgress = true;
            try
            {
                if (request.Checkout is { } checkout)
                {
                    await ActivateReceiptFromCheckoutAsync(new DesktopActivationClient(pin), checkout);
                    return;
                }
                using var timeout = new CancellationTokenSource(System.TimeSpan.FromSeconds(8));
                // An active license opens only its normal status/manage dialog.
                if (!LicenseManager.Instance.HasConfirmedCurrentDeviceLicense(System.DateTime.UtcNow) &&
                    !await new DesktopActivationClient(pin).IsRolloutAvailableAsync(timeout.Token)) return;

                if (_desktopLicenseDialog is { IsVisible: true } existing)
                {
                    if (!ReturnToWaitingActivation()) existing.Activate();
                    return;
                }
                RestoreFromTray("desktop activation requested");
                OpenLicenseDialog();
            }
            finally { _desktopActivationRequestInProgress = false; }
        }

        private async Task ActivateReceiptFromCheckoutAsync(DesktopActivationClient client, CheckoutActivationSelection checkout)
        {
            using var capabilityTimeout = new CancellationTokenSource(System.TimeSpan.FromSeconds(8));
            if (!await client.IsCheckoutRolloutAvailableAsync(capabilityTimeout.Token))
            {
                WriteLog("[LICENSE] Exact checkout activation is unavailable; the checkout page retains manual fallback.");
                return;
            }

            // This entry goes straight to the normal verified browser/consent path. It never
            // opens the manual license window or starts a generic fallback on a different license.
            var uk = GetUiLanguage() == "uk";
            await RunExactCheckoutInWaitingWindowAsync(uk, token => client.ActivateDeviceInBrowserAsync(
                LicenseManager.Instance, System.Environment.MachineName, GetCurrentVersion(), uk, token, checkout),
                client.NativeWait(checkout: true));
        }

        internal Task RunExactCheckoutInWaitingWindowAsync(bool uk,
            System.Func<CancellationToken, Task<string?>> activate, System.TimeSpan wait)
        {
            var dialog = GetOrCreateLicenseDialog();
            if (!dialog.IsVisible)
            {
                dialog.ShowActivated = false;
                dialog.Show();
            }
            return dialog.RunBrowserActivationAttemptAsync(uk, activate, wait, exactCheckout: true);
        }
    }
}
