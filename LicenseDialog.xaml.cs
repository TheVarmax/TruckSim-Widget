using System;
using System.ComponentModel;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace ETSOverlay
{
    public partial class LicenseDialog : Window
    {
        private readonly MainWindow _mainWindow;
        private readonly LicenseManager _licenseManager;
        private DesktopActivationClient? _browserActivationClient;
        private bool _browserActivationCapabilityChecked;
        private CancellationTokenSource? _browserActivationCapabilityCts;
        private int _browserActivationCapabilityGeneration;
        private bool _spinnerRunning;
        private System.Threading.CancellationTokenSource? _browserActivationCancellation;
        private bool _browserActivationDialogClosed;
        private BrowserActivationWindowHandoff? _browserHandoff;
        internal bool IsBrowserActivationPending => _browserActivationCancellation != null;

        public LicenseDialog(MainWindow mainWindow) : this(mainWindow, LicenseManager.Instance) { }

        internal LicenseDialog(MainWindow mainWindow, LicenseManager licenseManager)
        {
            InitializeComponent();
            _mainWindow = mainWindow;
            _licenseManager = licenseManager;
            
            MouseLeftButtonDown += (s, e) => { DragMove(); };

            UpdateUI();
            ApplyLocalization();
            
            _licenseManager.OnLicenseChanged += UpdateUI;
            Loaded += async (_, _) =>
            {
                if (!_licenseManager.HasConfirmedCurrentDeviceLicense(DateTime.UtcNow))
                    await LoadDesktopActivationCapabilityAsync();
            };
        }

        private void ApplyLocalization()
        {
            if (_mainWindow.GetUiLanguage() == "uk")
            {
                TitleBlock.Text = "Supporter";
                InactiveDescText.Text = "Відкрийте додаткові налаштування зовнішнього вигляду та підтримайте подальшу розробку.";
                LicenseKeyLabel.Text = "Ключ ліцензії";
                BtnCloseInactive.Content = "Закрити";
                BtnActivate.Content = "Активувати";
                BtnGetLicense.Content = "Отримати ключ";
                StatusLabel.Text = "Статус:";
                PlanLabel.Text = "План:";
                ActiveStatusText.Text = "● Активна";
                LastValidatedLabel.Text = "Перевірено:";
                BtnCloseActive.Content = "Закрити";
                BtnManageSubscription.Content = "Керувати";
                BtnDeactivate.Content = "Деактивувати";
            }
            else
            {
                TitleBlock.Text = "Supporter";
                InactiveDescText.Text = "Unlock additional customization options and support future development.";
                LicenseKeyLabel.Text = "License Key";
                BtnCloseInactive.Content = "Close";
                BtnActivate.Content = "Activate";
                BtnGetLicense.Content = "Get License";
                StatusLabel.Text = "Status:";
                PlanLabel.Text = "Plan:";
                LastValidatedLabel.Text = "Last Validated:";
                BtnCloseActive.Content = "Close";
                BtnManageSubscription.Content = "Manage";
                BtnDeactivate.Content = "Deactivate";
            }
        }

        protected override void OnPreviewKeyDown(KeyEventArgs e)
        {
            if (e.Key == Key.Escape && IsBrowserActivationPending)
            {
                RequestBrowserActivationCancel();
                e.Handled = true;
                return;
            }
            base.OnPreviewKeyDown(e);
        }

        protected override void OnClosing(CancelEventArgs e)
        {
            base.OnClosing(e);
            if (!IsBrowserActivationPending) return;
            // Ignore Alt+F4/system Close while awaiting confirmation. Cancel (or Escape)
            // is the only deliberate way to stop the attempt. Forced app shutdown still cleans up in OnClosed.
            e.Cancel = true;
        }

        protected override void OnClosed(EventArgs e)
        {
            _browserActivationDialogClosed = true;
            SetBrowserActivateSpinner(false);
            _browserActivationCapabilityCts?.Cancel();
            _browserActivationCapabilityCts?.Dispose();
            _browserActivationCapabilityCts = null;
            ReleaseBrowserHandoff();
            _browserActivationCancellation?.Cancel();
            _licenseManager.OnLicenseChanged -= UpdateUI;
            base.OnClosed(e);
        }

        private void UpdateUI()
        {
            // Must run on UI thread
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.Invoke(UpdateUI);
                return;
            }

            var licenseManager = _licenseManager;

            if (licenseManager.Status == "active")
            {
                InactivePanel.Visibility = Visibility.Collapsed;
                ActivePanel.Visibility = Visibility.Visible;

                ActivePlanText.Text = string.IsNullOrWhiteSpace(licenseManager.CurrentPlan) ? "Supporter" : licenseManager.CurrentPlan;
                ActiveValidatedText.Text = licenseManager.LastValidationTime > DateTime.MinValue 
                    ? licenseManager.LastValidationTime.ToUniversalTime().ToString("dd MMM yyyy, HH:mm UTC", System.Globalization.CultureInfo.InvariantCulture) 
                    : "Never";

                bool isStripe = licenseManager.Source == "stripe";
                BtnManageSubscription.IsEnabled = isStripe;
                if (!isStripe)
                {
                    BtnManageSubscription.ToolTip = _mainWindow.GetUiLanguage() == "uk" 
                        ? "Керувати ліцензією можна лише якщо вона була оформлена через Stripe." 
                        : "You can only manage your license if it was purchased through Stripe.";
                }
                else
                {
                    BtnManageSubscription.ToolTip = null;
                }
            }
            else
            {
                ActivePanel.Visibility = Visibility.Collapsed;
                InactivePanel.Visibility = Visibility.Visible;
            }

            RefreshBrowserActivationEntry();
        }

        private void BtnClose_Click(object sender, RoutedEventArgs e)
        {
            if (IsBrowserActivationPending) return;
            Close();
        }

        private void BtnGetLicense_Click(object sender, RoutedEventArgs e)
        {
            if (IsBrowserActivationPending) return;
            if (!SafeUrlLauncher.TryOpen("https://trucksim.uk/donate", UrlPolicy.OfficialWebsite, _mainWindow.WriteLog))
                ShowMessage(_mainWindow.GetUiLanguage() == "uk" ? "Не вдалося відкрити посилання." : "Unable to open this link.", true);
        }

        private void ShowMessage(string text, bool isError)
        {
            MessageBorder.Visibility = Visibility.Visible;
            MessageText.Text = text;
            MessageBorder.SetResourceReference(Border.BackgroundProperty,
                isError ? "LicenseDangerBgBrush" : "LicenseSuccessBgBrush");
            MessageBorder.SetResourceReference(BorderBrushProperty,
                isError ? "LicenseDangerBorderBrush" : "LicenseSuccessBorderBrush");
            MessageText.SetResourceReference(TextBlock.ForegroundProperty,
                isError ? "LicenseDangerBrush" : "LicenseSuccessBrush");
        }

        private void ClearMessage()
        {
            MessageBorder.Visibility = Visibility.Collapsed;
        }


        private async Task LoadDesktopActivationCapabilityAsync()
        {
            if (DesktopActivationPin.Current is not { } pin)
            {
                _browserActivationCapabilityChecked = true;
                RefreshBrowserActivationEntry();
                return;
            }
            await LoadDesktopActivationCapabilityAsync(new DesktopActivationClient(pin));
        }

        private void SetBrowserActivateSpinner(bool active)
        {
            if (active)
            {
                BtnBrowserActivateSpinner.Visibility = Visibility.Visible;
                if (!_spinnerRunning)
                {
                    var anim = new DoubleAnimation(0, 360, TimeSpan.FromMilliseconds(850))
                    {
                        RepeatBehavior = RepeatBehavior.Forever
                    };
                    BtnBrowserActivateSpinnerRotate.BeginAnimation(RotateTransform.AngleProperty, anim);
                    _spinnerRunning = true;
                }
            }
            else
            {
                if (_spinnerRunning)
                {
                    BtnBrowserActivateSpinnerRotate.BeginAnimation(RotateTransform.AngleProperty, null);
                    BtnBrowserActivateSpinnerRotate.Angle = 0;
                    _spinnerRunning = false;
                }
                BtnBrowserActivateSpinner.Visibility = Visibility.Collapsed;
            }
        }

        internal async System.Threading.Tasks.Task LoadDesktopActivationCapabilityAsync(DesktopActivationClient client)
        {
            int generation = ++_browserActivationCapabilityGeneration;
            _browserActivationCapabilityCts?.Cancel();
            _browserActivationCapabilityCts?.Dispose();
            var check = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            _browserActivationCapabilityCts = check;

            _browserActivationCapabilityChecked = false;
            _browserActivationClient = null;
            RefreshBrowserActivationEntry();

            bool available = await client.IsRolloutAvailableAsync(check.Token);
            if (_browserActivationDialogClosed || generation != _browserActivationCapabilityGeneration) return;

            _browserActivationCapabilityChecked = true;
            _browserActivationClient = available ? client : null;
            RefreshBrowserActivationEntry();
        }

        private void RefreshBrowserActivationEntry()
        {
            // Refreshing status must never hide cancel or unlock controls while waiting.
            if (_browserActivationDialogClosed || IsBrowserActivationPending) return;

            var uk = _mainWindow.GetUiLanguage() == "uk";
            bool show = !_licenseManager.HasConfirmedCurrentDeviceLicense(DateTime.UtcNow);
            bool checking = show && !_browserActivationCapabilityChecked;
            bool available = show && _browserActivationCapabilityChecked && _browserActivationClient != null;

            BrowserActivationPanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            BtnBrowserActivate.IsEnabled = available;
            SetBrowserActivateSpinner(checking);

            BtnBrowserActivateText.Text = !show ? string.Empty
                : checking ? (uk ? "Перевірка доступності…" : "Checking availability…")
                : available ? (uk ? "Активувати в браузері" : "Activate in browser")
                : (uk ? "Тимчасово недоступно" : "Temporarily unavailable");

            BtnBrowserActivate.ToolTip = checking
                ? (uk ? "Перевіряємо доступність активації через браузер на сервері…" : "Checking browser activation availability with the server…")
                : (available || !show) ? null
                : (uk ? "Активація через браузер зараз недоступна на сервері. Ви можете ввести ключ ліцензії вручну." : "Browser activation is currently unavailable on the server. You can enter a license key manually.");

            BtnCancelBrowserActivation.Content = uk ? "Скасувати" : "Cancel";
            BrowserActivationProgress.Visibility = Visibility.Collapsed;
        }

        private void ReleaseBrowserHandoff()
        {
            var handoff = _browserHandoff;
            _browserHandoff = null;
            handoff?.Dispose();
        }

        private void SetBrowserActivationProgress(string text)
        {
            BrowserActivationProgress.Text = text;
            BrowserActivationProgress.Visibility = Visibility.Visible;
            if (AutomationPeer.ListenerExists(AutomationEvents.LiveRegionChanged))
                UIElementAutomationPeer.CreatePeerForElement(BrowserActivationProgress)
                    ?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        }

        private void BtnCancelBrowserActivation_Click(object sender, RoutedEventArgs e) =>
            RequestBrowserActivationCancel();

        internal void ReturnToWaiting()
        {
            if (!IsBrowserActivationPending || _browserActivationDialogClosed) return;
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            if (!IsVisible) Show();
            Activate();
            if (BtnCancelBrowserActivation.IsEnabled) BtnCancelBrowserActivation.Focus();
        }

        internal void CancelForShutdown() => _browserActivationCancellation?.Cancel();

        internal bool CanCancelBrowserActivation => _browserActivationCancellation is { IsCancellationRequested: false };

        internal void RequestBrowserActivationCancel()
        {
            if (_browserActivationCancellation is not { IsCancellationRequested: false } cancellation) return;
            BtnCancelBrowserActivation.IsEnabled = false;
            SetBrowserActivationProgress(_mainWindow.GetUiLanguage() == "uk"
                ? "Скасовуємо активацію…"
                : "Cancelling browser activation…");
            cancellation.Cancel();
        }

        private void PresentBrowserActivationPending(bool uk)
        {
            ClearMessage();
            Title = uk ? "TruckSim Widget: очікування браузера" : "TruckSim Widget: Waiting for browser";
            BrowserActivationPanel.Visibility = Visibility.Visible;
            BtnBrowserActivateText.Text = uk ? "Очікуємо відповіді…" : "Waiting for browser…";
            SetBrowserActivateSpinner(true);
            BtnBrowserActivate.ToolTip = null;
            // Disable complete groups, including keyboard editing, Close and the external links.
            // The child controls retain their own normal availability (e.g. Manage depends on Stripe).
            InactivePanel.IsEnabled = ActivePanel.IsEnabled = BtnBrowserActivate.IsEnabled = false;
            BtnCancelBrowserActivation.IsEnabled = true;
            BtnCancelBrowserActivation.Visibility = Visibility.Visible;
            SetBrowserActivationProgress(uk
                ? "Підтвердьте активацію в браузері. Це вікно можна залишити відкритим."
                : "Confirm in your browser. You can keep this window open.");
        }

        private void RestoreBrowserActivationPresentation()
        {
            Title = "Supporter";
            BtnCancelBrowserActivation.Visibility = Visibility.Collapsed;
            InactivePanel.IsEnabled = ActivePanel.IsEnabled = true;
            RefreshBrowserActivationEntry();
        }

        private async void BtnBrowserActivate_Click(object sender, RoutedEventArgs e)
        {
            if (IsBrowserActivationPending || _browserActivationDialogClosed ||
                !BtnBrowserActivate.IsEnabled || BrowserActivationPanel.Visibility != Visibility.Visible) return;
            bool uk = _mainWindow.GetUiLanguage() == "uk";
            if (_licenseManager.HasConfirmedCurrentDeviceLicense(DateTime.UtcNow))
            {
                RefreshBrowserActivationEntry();
                return;
            }
            if (_browserActivationClient is not { } client)
            {
                await LoadDesktopActivationCapabilityAsync();
                return;
            }

            if (_licenseManager.HasValidToken)
            {
                var confirm = CustomMessageBox.Show(this,
                    uk ? "Браузерна активація може замінити чинну ліцензію на цьому пристрої після підтвердження."
                       : "Browser activation may replace the current license on this device after confirmation.",
                    uk ? "Активація у браузері" : "Browser activation",
                    uk ? "Продовжити" : "Continue", uk ? "Скасувати" : "Cancel");
                if (confirm != MessageBoxResult.Yes) return;
            }

            await RunBrowserActivationAttemptAsync(uk, ct => client.ActivateDeviceInBrowserAsync(_licenseManager,
                Environment.MachineName, MainWindow.GetCurrentVersion(), uk, ct), client.NativeWait(checkout: false));
        }

        internal async Task RunBrowserActivationAttemptAsync(bool uk, Func<CancellationToken, Task<string?>> activate,
            TimeSpan? wait = null, bool exactCheckout = false)
        {
            if (IsBrowserActivationPending || _browserActivationDialogClosed ||
                (!exactCheckout && _licenseManager.HasConfirmedCurrentDeviceLicense(DateTime.UtcNow))) return;
            using var cancel = new CancellationTokenSource(wait ?? TimeSpan.FromSeconds(DesktopActivationTiming.LegacyNativeSeconds));
            _browserActivationCancellation = cancel;
            try
            {
                PresentBrowserActivationPending(uk);
                _mainWindow.CloseSettingsForBrowserActivation();
                _browserHandoff = new(Dispatcher,
                    () => _mainWindow.GetBrowserHandoffWindows(_browserActivationDialogClosed ? null : this));
                string? error;
                try { error = await activate(cancel.Token); }
                catch (OperationCanceledException) when (cancel.IsCancellationRequested) { error = "cancelled"; }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    _mainWindow.WriteLog($"[LICENSE] Browser activation failed: {ex.GetType().Name}.");
                    error = "verification_failed";
                }
                ReleaseBrowserHandoff();
                if (error == null)
                {
                    _mainWindow.SaveStatePublic();
                    if (!_browserActivationDialogClosed)
                        ShowMessage(uk ? "Ліцензію активовано на цьому пристрої." : "License activated on this device.", false);
                }
                else if (!_browserActivationDialogClosed)
                {
                    if (error == "license_already_active")
                        ShowMessage(uk ? "Ліцензія вже активна на цьому пристрої."
                                       : "Your license is already active on this device.", false);
                    else
                        ShowMessage(BrowserActivationError(error, uk), true);
                }
            }
            finally
            {
                ReleaseBrowserHandoff();
                _browserActivationCancellation = null;
                if (!_browserActivationDialogClosed)
                    RestoreBrowserActivationPresentation();
            }
        }

        private static string BrowserActivationError(string error, bool uk) => error switch
        {
            "cancel_unconfirmed" => uk ? "Зупинено на цьому ПК. Сервер не підтвердив скасування. Закрийте вкладку; запит закінчиться через 15 хвилин від початку."
                                      : "Stopped on this PC. The server could not confirm cancellation. Close the browser tab; the request expires 15 minutes after it started.",
            "cancel_already_committed" => uk ? "Сервер уже завершив активацію до запиту скасування. Перевірте статус ліцензії."
                                             : "The server completed activation before cancellation. Check your license status.",
            "cancelled" => uk ? "Активацію скасовано або минув час очікування."
                              : "Activation was cancelled or timed out.",
            "license_not_found" => uk ? "На цю пошту не знайдено ліцензію. Можна ввести ключ вручну."
                                      : "No eligible license was found for this email. You can enter a key instead.",
            "license_selection_required" => uk ? "Знайдено кілька ліцензій. Введіть ключ потрібної ліцензії вручну."
                                               : "More than one license was found. Enter the key for the license you want to use.",
            "device_limit_reached" => uk ? "Досягнуто ліміту пристроїв. Керуйте пристроями або зверніться до підтримки."
                                         : "Your device limit was reached. Manage your devices or contact support.",
            "activation_attempt_used" => uk ? "Цю спробу вже завершено. Почніть нову активацію."
                                            : "This attempt has already ended. Start a new activation.",
            "temporarily_unavailable" => uk ? "Сервіс активації тимчасово недоступний. Спробуйте пізніше або введіть ключ вручну."
                                                : "Activation is temporarily unavailable. Try again later or enter a key manually.",
            "storage_failed" => uk ? "Не вдалося зберегти нову ліцензію. Попередню ліцензію не змінено."
                                   : "Could not save the new license. The previous license was not changed.",
            "license_changed" or "activation_busy" => uk ? "Ліцензія змінилася або вже триває активація."
                                                           : "The license changed or another activation is in progress.",
            _ => uk ? "Не вдалося завершити активацію. Спробуйте ще раз або введіть ключ вручну."
                    : "Activation could not finish. Try again or enter a key manually."
        };

        private async void BtnActivate_Click(object sender, RoutedEventArgs e)
        {
            if (IsBrowserActivationPending || _browserActivationDialogClosed ||
                _licenseManager.HasConfirmedCurrentDeviceLicense(DateTime.UtcNow)) return;
            ClearMessage();
            if (string.IsNullOrWhiteSpace(LicenseKeyInput.Text))
            {
                ShowMessage(_mainWindow.GetUiLanguage() == "uk" ? "Будь ласка, введіть ключ ліцензії." : "Please enter a License Key.", true);
                return;
            }

            string keyText = LicenseKeyInput.Text.Trim().ToUpper();
            if (!System.Text.RegularExpressions.Regex.IsMatch(keyText, @"^TSW-[A-Z0-9]{4}-[A-Z0-9]{4}-[A-Z0-9]{4}$"))
            {
                ShowMessage(_mainWindow.GetUiLanguage() == "uk" ? "Невірний формат ключа. Має бути: TSW-XXXX-XXXX-XXXX" : "Invalid key format. Must be: TSW-XXXX-XXXX-XXXX", true);
                return;
            }

            BtnActivate.IsEnabled = false;
            BtnActivate.Content = _mainWindow.GetUiLanguage() == "uk" ? "Активація..." : "Activating...";

            var (success, message) = await _licenseManager.ActivateAsync(keyText, MainWindow.GetCurrentVersion());
            
            if (!success)
            {
                ShowMessage(message, true);
                BtnActivate.IsEnabled = true;
                BtnActivate.Content = _mainWindow.GetUiLanguage() == "uk" ? "Активувати" : "Activate";
            }
            else
            {
                ShowMessage(_mainWindow.GetUiLanguage() == "uk" ? "Ліцензію успішно активовано." : "License activated successfully.", false);
                BtnActivate.IsEnabled = true;
                BtnActivate.Content = _mainWindow.GetUiLanguage() == "uk" ? "Активувати" : "Activate";
                LicenseKeyInput.Text = string.Empty;
                _mainWindow.SetAppearance("classic", "teal", "standard", "standard", new Dictionary<string, string>());
                _mainWindow.SaveStatePublic();
            }
        }

        private async void BtnDeactivate_Click(object sender, RoutedEventArgs e)
        {
            if (IsBrowserActivationPending) return;
            ClearMessage();
            BtnDeactivate.IsEnabled = false;
            BtnDeactivate.Content = _mainWindow.GetUiLanguage() == "uk" ? "Деактивація..." : "Deactivating...";

            var (success, message) = await _licenseManager.DeactivateAsync();
            
            if (!success)
            {
                ShowMessage(message, true);
            }
            else
            {
                ShowMessage(_mainWindow.GetUiLanguage() == "uk" ? "Ліцензію успішно деактивовано." : "License deactivated successfully.", false);
            }
            
            BtnDeactivate.IsEnabled = true;
            BtnDeactivate.Content = _mainWindow.GetUiLanguage() == "uk" ? "Деактивувати" : "Deactivate";
            _mainWindow.SaveStatePublic();
            if (!_browserActivationDialogClosed && !_licenseManager.HasConfirmedCurrentDeviceLicense(DateTime.UtcNow))
            {
                _ = LoadDesktopActivationCapabilityAsync();
            }
        }
        private async void BtnManageSubscription_Click(object sender, RoutedEventArgs e)
        {
            if (IsBrowserActivationPending) return;
            ClearMessage();
            BtnManageSubscription.IsEnabled = false;
            BtnManageSubscription.Content = _mainWindow.GetUiLanguage() == "uk" ? "Відкриваємо..." : "Opening...";

            var (success, message, url) = await _licenseManager.CreatePortalSessionAsync();
            
            if (!success)
            {
                ShowMessage(message, true);
            }
            else
            {
                if (SafeUrlLauncher.TryOpen(url, UrlPolicy.StripePortal, _mainWindow.WriteLog))
                {
                    ShowMessage(_mainWindow.GetUiLanguage() == "uk" ? "Відкрито у браузері." : "Opened in browser.", false);
                }
                else
                {
                    ShowMessage(_mainWindow.GetUiLanguage() == "uk" ? "Не вдалося відкрити браузер." : "Failed to open browser.", true);
                }
            }
            
            BtnManageSubscription.IsEnabled = true;
            BtnManageSubscription.Content = _mainWindow.GetUiLanguage() == "uk" ? "Керувати" : "Manage";
        }
    }
}
