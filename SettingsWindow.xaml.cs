using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Input;
using System.Linq;
using Microsoft.Win32;

namespace ETSOverlay
{
    public partial class SettingsWindow : Window
    {
        private MainWindow _mainWindow;
        private bool _suppressEvents = false;
        private bool _isUk = false;

        public SettingsWindow(MainWindow mainWindow)
        {
            InitializeComponent();
            _mainWindow = mainWindow;
            WindowGuard.Attach(this);
            MouseLeftButtonDown += (s, e) => { DragMove(); };
            _suppressEvents = false;

            UpdateLicenseUI();
            IsVisibleChanged += (_, _) =>
            {
                if (IsVisible)
                {
                    SyncAutostartPanel();
                    UpdateSpeedLimiterAccessHint();
                }
            };
            LicenseManager.Instance.OnLicenseChanged += LicenseManager_OnLicenseChanged;

            // Every panel opens under its button, right edges aligned, and above it when there
            // is no room below (small screens, high Windows scaling).
            foreach (var popup in new[] { SpeedWarningPopup, SpeedLimiterPopup, OpacityPopup, HudModePopup })
            {
                popup.Placement = System.Windows.Controls.Primitives.PlacementMode.Custom;
                popup.CustomPopupPlacementCallback = PlaceUnderTargetRightAligned;
            }

            // The window never grows past the screen it is on: the tab content scrolls instead.
            Loaded += (s, e) => FitHeightToScreen();
            LocationChanged += (s, e) => FitHeightToScreen();
            DpiChanged += (s, e) => FitHeightToScreen();
        }

        internal static System.Windows.Controls.Primitives.CustomPopupPlacement[] PlaceUnderTargetRightAligned(Size popupSize, Size targetSize, Point offset)
        {
            double x = targetSize.Width - popupSize.Width;
            return new[]
            {
                new System.Windows.Controls.Primitives.CustomPopupPlacement(new Point(x, targetSize.Height), System.Windows.Controls.Primitives.PopupPrimaryAxis.Horizontal),
                new System.Windows.Controls.Primitives.CustomPopupPlacement(new Point(x, -popupSize.Height), System.Windows.Controls.Primitives.PopupPrimaryAxis.Horizontal)
            };
        }

        /// <summary>Keeps the visible card inside the work area of its monitor.</summary>
        internal void FitHeightToScreen()
        {
            try
            {
                Rect workArea = WindowGuard.GetWorkArea(this);
                // The window has a transparent 20 px margin around the card for its shadow.
                double max = Math.Max(360, workArea.Height + 40 - 16);
                if (Math.Abs(MaxHeight - max) > 0.5) MaxHeight = max;
            }
            catch { }
        }

        private void LicenseManager_OnLicenseChanged()
        {
            Dispatcher.Invoke(() => 
            {
                UpdateLicenseUI();
                SyncAppearanceValues();
                UpdateCloudTab();
                if (TabLogbookContent != null && TabLogbookContent.Visibility == Visibility.Visible)
                {
                    LoadLogbookTrips();
                }
            });
        }

        protected override void OnClosed(EventArgs e)
        {
            LicenseManager.Instance.OnLicenseChanged -= LicenseManager_OnLicenseChanged;
            base.OnClosed(e);
        }

        private bool _closingForBrowserActivation;

        internal void CloseForBrowserActivation()
        {
            _closingForBrowserActivation = true;
            CloseTransientPanels();
            Close();
        }

        protected override async void OnClosing(System.ComponentModel.CancelEventArgs e)
        {
            if (_closingForBrowserActivation)
            {
                if (IsVisible) ApplyAppearanceSettings();
                base.OnClosing(e);
                return;
            }
            e.Cancel = true;
            ApplyAppearanceSettings();
            var fadeOut = new System.Windows.Media.Animation.DoubleAnimation(0, TimeSpan.FromSeconds(0.2));
            this.BeginAnimation(Window.OpacityProperty, fadeOut);
            await System.Threading.Tasks.Task.Delay(200);
            if (!_closingForBrowserActivation) Hide();
        }

        // --- Tabs Handlers ---

        private void TabGeneralBtn_Checked(object sender, RoutedEventArgs e)
        {
            if (TabGeneralContent != null && TabAppearanceContent != null && TabCloudContent != null && TabLogbookContent != null)
            {
                TabGeneralContent.Visibility = Visibility.Visible;
                SyncAutostartPanel();
                UpdateSpeedLimiterAccessHint();
                TabAppearanceContent.Visibility = Visibility.Collapsed;
                TabCloudContent.Visibility = Visibility.Collapsed;
                TabLogbookContent.Visibility = Visibility.Collapsed;
            }
        }

        private void TabAppearanceBtn_Checked(object sender, RoutedEventArgs e)
        {
            if (TabGeneralContent != null && TabAppearanceContent != null && TabCloudContent != null && TabLogbookContent != null)
            {
                TabGeneralContent.Visibility = Visibility.Collapsed;
                TabAppearanceContent.Visibility = Visibility.Visible;
                TabCloudContent.Visibility = Visibility.Collapsed;
                TabLogbookContent.Visibility = Visibility.Collapsed;
                if (!_suppressEvents) SyncAppearanceValues();
            }
        }

        private void TabCloudBtn_Checked(object sender, RoutedEventArgs e)
        {
            if (TabGeneralContent != null && TabAppearanceContent != null && TabCloudContent != null && TabLogbookContent != null)
            {
                TabGeneralContent.Visibility = Visibility.Collapsed;
                TabAppearanceContent.Visibility = Visibility.Collapsed;
                TabCloudContent.Visibility = Visibility.Visible;
                TabLogbookContent.Visibility = Visibility.Collapsed;
                UpdateCloudTab();
            }
        }

        private void TabLogbookBtn_Checked(object sender, RoutedEventArgs e)
        {
            if (TabGeneralContent != null && TabAppearanceContent != null && TabCloudContent != null && TabLogbookContent != null)
            {
                TabGeneralContent.Visibility = Visibility.Collapsed;
                TabAppearanceContent.Visibility = Visibility.Collapsed;
                TabCloudContent.Visibility = Visibility.Collapsed;
                TabLogbookContent.Visibility = Visibility.Visible;
                LoadLogbookTrips();
            }
        }

        // --- General Event Handlers ---

        private async void BtnCloseSettings_Click(object sender, RoutedEventArgs e)
        {
            var fadeOut = new System.Windows.Media.Animation.DoubleAnimation(0, TimeSpan.FromSeconds(0.2));
            this.BeginAnimation(Window.OpacityProperty, fadeOut);
            await System.Threading.Tasks.Task.Delay(200);
            if (!_closingForBrowserActivation) Hide();
        }

        private void UIModeSelector_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (sender is not ComboBox comboBox) return;
            if (CheckPremiumSelection(comboBox, e)) return;
            if (_suppressEvents || _mainWindow == null) return;
            if (UIModeSelector.SelectedItem is ComboBoxItem item && item.Tag is string tag)
            {

                if (CustomModeConfigBtn != null) CustomModeConfigBtn.Visibility = (tag == "custom") ? Visibility.Visible : Visibility.Collapsed;
                if (HudModeConfigBtn != null) HudModeConfigBtn.Visibility = (tag == "hud") ? Visibility.Visible : Visibility.Collapsed;
                if (CardStylePanel != null) CardStylePanel.Visibility = (tag == "hud") ? Visibility.Collapsed : Visibility.Visible;

                if (tag != "full" && AutoHideToggle.IsChecked == true)
                {
                    AutoHideToggle.IsChecked = false;
                }
                _mainWindow.OnUIModeChanged(tag);
            }
        }

        private void BtnSpeedLimiterConfig_Click(object sender, RoutedEventArgs e)
        {
            var license = LicenseManager.Instance;
            if (!license.CanUseSpeedLimiter)
            {
                BtnSpeedLimiterConfig.IsChecked = false;
                if (SpeedLimiterPopup != null) SpeedLimiterPopup.IsOpen = false;
                ShowSpeedLimiterAccessDenial();
            }
        }

        private void UpdateSpeedLimiterAccessHint()
        {
            if (BtnSpeedLimiterConfig == null) return;
            var status = LicenseManager.Instance.GetSpeedLimiterAccessDisplay();
            BtnSpeedLimiterConfig.ToolTip = status == SpeedLimiterAccessDisplay.Available
                ? (_isUk ? "Налаштувати обмежувач швидкості" : "Configure Speed Limiter")
                : SpeedLimiterAccessMessage(status);
        }

        private void ShowSpeedLimiterAccessDenial()
        {
            UpdateSpeedLimiterAccessHint();
            ShowToast(SpeedLimiterAccessMessage(LicenseManager.Instance.GetSpeedLimiterAccessDisplay()), false);
        }

        private string SpeedLimiterAccessMessage(SpeedLimiterAccessDisplay status) => status switch
        {
            SpeedLimiterAccessDisplay.NotActivated => _isUk
                ? "На цьому пристрої немає активованої ліцензії."
                : "No license is activated on this device.",
            SpeedLimiterAccessDisplay.Expired => _isUk
                ? "Термін дії ліцензії минув."
                : "Your license has expired.",
            SpeedLimiterAccessDisplay.NotIncluded => _isUk
                ? "Ліцензія активна, але обмежувач швидкості недоступний. Якщо очікували доступ, зверніться до підтримки."
                : "Your license is active, but Speed Limiter access is unavailable. If you expected access, contact support.",
            _ => _isUk
                ? "Не вдалося підтвердити доступ до обмежувача швидкості. Перевірте інтернет й спробуйте пізніше."
                : "Speed Limiter access could not be confirmed. Check your connection and try again later.",
        };

        private void SplitOpacityToggle_Checked(object sender, RoutedEventArgs e)
        {
            if (_suppressEvents || _mainWindow == null) return;
            GlobalOpacityPanel.IsEnabled = false;
            GlobalOpacityPanel.Opacity = 0.5;
            BackgroundOpacityPanel.IsEnabled = true;
            BackgroundOpacityPanel.Opacity = 1.0;
            TextOpacityPanel.IsEnabled = true;
            TextOpacityPanel.Opacity = 1.0;
            _mainWindow.OnSplitOpacityToggled(true);
        }

        private void SplitOpacityToggle_Unchecked(object sender, RoutedEventArgs e)
        {
            if (_suppressEvents || _mainWindow == null) return;
            GlobalOpacityPanel.IsEnabled = true;
            GlobalOpacityPanel.Opacity = 1.0;
            BackgroundOpacityPanel.IsEnabled = false;
            BackgroundOpacityPanel.Opacity = 0.5;
            TextOpacityPanel.IsEnabled = false;
            TextOpacityPanel.Opacity = 0.5;
            _mainWindow.OnSplitOpacityToggled(false);
        }

        private void OpacitySlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_suppressEvents || _mainWindow == null) return;
            _mainWindow.OnOpacityChanged(OpacitySlider.Value);
            OpacityValue.Text = $"{(int)Math.Round(OpacitySlider.Value)}%";
        }

        private void BackgroundOpacitySlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_suppressEvents || _mainWindow == null) return;
            _mainWindow.OnBackgroundOpacityChanged(BackgroundOpacitySlider.Value);
            BackgroundOpacityValue.Text = $"{(int)Math.Round(BackgroundOpacitySlider.Value)}%";
        }

        private void TextOpacitySlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_suppressEvents || _mainWindow == null) return;
            _mainWindow.OnTextOpacityChanged(TextOpacitySlider.Value);
            TextOpacityValue.Text = $"{(int)Math.Round(TextOpacitySlider.Value)}%";
        }

        private void LanguageSelector_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressEvents || _mainWindow == null) return;
            if (LanguageSelector.SelectedItem is ComboBoxItem item && item.Tag is string tag)
            {
                _mainWindow.OnLanguageChanged(tag);
            }
        }

        private void CustomModeConfigBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_mainWindow == null) return;
            var w = new VisibilitySettingsWindow(_mainWindow);
            w.Owner = this;
            w.ShowDialog();
        }

        private void HudModeConfigBtn_Click(object sender, RoutedEventArgs e)
        {
            if (HudModePopup != null) HudModePopup.IsOpen = true;
        }

        private void HudMoveToTopBtn_Click(object sender, RoutedEventArgs e)
        {
            if (HudModePopup != null) HudModePopup.IsOpen = false;
            _mainWindow?.MoveHudToTop();
        }

        private void HudResetPositionBtn_Click(object sender, RoutedEventArgs e)
        {
            if (HudModePopup != null) HudModePopup.IsOpen = false;
            _mainWindow?.ResetHudPosition();
        }

        // These settings are part of cloud sync: save locally and let the cloud upload pick up
        // the change (it is sent only if the synced settings really changed).
        private void SaveSettingsAndSync()
        {
            _mainWindow.SaveStatePublic();
            _mainWindow.ScheduleCloudSyncUpload();
        }

        private void SpeedWarningEtsBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (_suppressEvents || _mainWindow == null) return;
            if (int.TryParse(SpeedWarningEtsBox.Text, out var value))
            {
                _mainWindow.SpeedWarningEts = Math.Max(0, value);
                SaveSettingsAndSync();
            }
            else
            {
                _mainWindow.SpeedWarningEts = 0;
                SaveSettingsAndSync();
            }
        }

        private void SpeedWarningAtsBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (_suppressEvents || _mainWindow == null) return;
            if (int.TryParse(SpeedWarningAtsBox.Text, out var value))
            {
                _mainWindow.SpeedWarningAts = Math.Max(0, value);
                SaveSettingsAndSync();
            }
            else
            {
                _mainWindow.SpeedWarningAts = 0;
                SaveSettingsAndSync();
            }
        }

        private void SpeedAuto_Click(object sender, RoutedEventArgs e)
        {
            _mainWindow.SetSpeedAuto(SpeedWarningAutoToggle.IsChecked == true, SpeedLimiterAutoToggle.IsChecked == true);
            SaveSettingsAndSync();
        }

        private void SyncSpeedAuto()
        {
            SpeedWarningAutoToggle.IsChecked = _mainWindow.SpeedWarningAuto;
            SpeedLimiterAutoToggle.IsChecked = _mainWindow.SpeedLimiterAuto;
        }

        private void SpeedLimiterToggle_Checked(object sender, RoutedEventArgs e)
        {
            if (_suppressEvents) return;
            var license = LicenseManager.Instance;
            if (!license.CanUseSpeedLimiter)
            {
                SpeedLimiterToggle.IsChecked = false;
                ShowSpeedLimiterAccessDenial();
                return;
            }
            SpeedLimiterService.Instance.IsEnabled = true;
            SaveSettingsAndSync();
        }

        private void SpeedLimiterToggle_Unchecked(object sender, RoutedEventArgs e)
        {
            if (_suppressEvents) return;
            SpeedLimiterService.Instance.Disable();
            SaveSettingsAndSync();
        }

        private void SpeedLimiterEtsBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (_suppressEvents) return;
            if (int.TryParse(SpeedLimiterEtsBox.Text, out int val) && val > 0)
            {
                SpeedLimiterService.Instance.SpeedThresholdKmh = val;
                SaveSettingsAndSync();
            }
            else
            {
                SpeedLimiterService.Instance.SpeedThresholdKmh = 0;
                SaveSettingsAndSync();
            }
        }

        private void SpeedLimiterAtsBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (_suppressEvents) return;
            if (int.TryParse(SpeedLimiterAtsBox.Text, out int val) && val > 0)
            {
                SpeedLimiterService.Instance.SpeedThresholdMph = val;
                SaveSettingsAndSync();
            }
            else
            {
                SpeedLimiterService.Instance.SpeedThresholdMph = 0;
                SaveSettingsAndSync();
            }
        }

        private bool _isWaitingForKey = false;
        private void BtnSpeedLimiterKey_Click(object sender, RoutedEventArgs e)
        {
            if (_isWaitingForKey) return;
            _isWaitingForKey = true;
            BtnSpeedLimiterKey.Content = _isUk ? "Натисніть..." : "Press a key...";
            this.KeyDown += SettingsWindow_KeyDown_BrakeKey;
        }

        private void SettingsWindow_KeyDown_BrakeKey(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (!_isWaitingForKey) return;
            _isWaitingForKey = false;
            this.KeyDown -= SettingsWindow_KeyDown_BrakeKey;
            
            SpeedLimiterService.Instance.BrakeKey = e.Key;
            BtnSpeedLimiterKey.Content = e.Key.ToString();
            SaveSettingsAndSync();
            e.Handled = true;
        }

        private void BtnCheckUpdate_Click(object sender, RoutedEventArgs e)
        {
            _mainWindow.OnCheckUpdate();
        }

        private void BtnDonate_Click(object sender, RoutedEventArgs e)
        {
            _mainWindow.OnDonate();
        }

        private void BtnManageLicense_Click(object sender, RoutedEventArgs e)
        {
            _mainWindow.OpenLicenseDialog();
        }

        public void UpdateLicenseUI()
        {
            var licenseManager = LicenseManager.Instance;
            
            if (licenseManager.Status == "active")
            {
                string planName = string.IsNullOrEmpty(licenseManager.CurrentPlan) 
                    ? "Supporter" 
                    : char.ToUpper(licenseManager.CurrentPlan[0]) + licenseManager.CurrentPlan.Substring(1);

                LicenseSectionText.Text = planName;
                LicenseSectionTitle.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#F5C542")); // Gold
                
                string statusText = _isUk ? "🟢 Активна" : "🟢 Active";
                if (licenseManager.ExpiresAt.HasValue)
                {
                    string dateStr = licenseManager.ExpiresAt.Value.ToUniversalTime().ToString("dd MMM yyyy, HH:mm UTC", System.Globalization.CultureInfo.InvariantCulture);
                    statusText += _isUk ? $" (до {dateStr})" : $" (until {dateStr})";
                }
                else
                {
                    if (licenseManager.CurrentPlan?.ToLower() == "tester")
                    {
                        statusText += _isUk ? " (до кінця тестування)" : " (until testing ends)";
                    }
                    else
                    {
                        statusText += " (Lifetime)";
                    }
                }
                
                LicenseStatusText.Text = statusText;
                LicenseStatusText.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#43A047")); // Green
                BtnManageLicense.Content = _isUk ? "Керувати" : "Manage";
                BtnManageLicense.Width = 88;
            }
            else
            {
                LicenseSectionText.Text = _isUk ? "Стати Supporter" : "Become a Supporter";
                LicenseSectionTitle.Foreground = new SolidColorBrush(Colors.White);
                LicenseStatusText.Text = "Free";
                LicenseStatusText.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#A0A0A0"));
                BtnManageLicense.Content = _isUk ? "Стати Supporter" : "Become a Supporter";
                BtnManageLicense.Width = 160;
            }
            


            SyncGeneralValues();
        }

        private void ScaleSelector_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressEvents || _mainWindow == null) return;
            if (ScaleSelector.SelectedItem is ComboBoxItem item && item.Tag is string tag && int.TryParse(tag, out int scale))
            {
                _mainWindow.OnScaleChanged(scale);
            }
        }
        
        private void AutoHideToggle_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (UIModeSelector.SelectedItem is ComboBoxItem item && item.Tag is string tag && tag != "full")
            {
                e.Handled = true;
                bool isUk = _mainWindow?.GetUiLanguage() == "uk";
                string msg = isUk ? "Функція Auto-hide доступна лише в режимі Full Interface." : "Auto-hide is only available in Full Interface mode.";
                ShowToast(msg, false);
            }
        }

        private void AutoHideToggle_Checked(object sender, RoutedEventArgs e)
        {
            if (_suppressEvents || _mainWindow == null) return;
            _mainWindow.OnAutoHideEnabledChanged(true);
        }

        private void AutoHideToggle_Unchecked(object sender, RoutedEventArgs e)
        {
            if (_suppressEvents || _mainWindow == null) return;
            _mainWindow.OnAutoHideEnabledChanged(false);
        }

        public void SyncGeneralValues()
        {
            if (_mainWindow == null || UIModeSelector == null) return;
            _suppressEvents = true;

            var license = LicenseManager.Instance;
            bool isSupporter = license.Status == "active";

            string activeMode = _mainWindow.GetUiMode();

            bool isBetaOrDev = isSupporter && (license.CurrentPlan == "tester" || license.CurrentPlan == "developer");

            PopulateCombo(UIModeSelector, new[] {
                ("full", "Full Interface", "Повний інтерфейс", false),
                ("minimal", "Minimalism", "Мінімалізм", false),
                ("custom", "Custom", "Кастомний", true)
            }, activeMode, isSupporter);

            var hudItem = new ComboBoxItem { Tag = "hud" };
            string hudText = _isUk ? "HUD Режим" : "HUD Mode";
            if (!isSupporter)
            {
                var sp = new StackPanel { Orientation = Orientation.Horizontal };
                sp.Children.Add(new TextBlock { Text = "⭐ ", FontSize = 18, Foreground = new System.Windows.Media.SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#F5C542")), VerticalAlignment = VerticalAlignment.Center });
                sp.Children.Add(new TextBlock { Text = hudText, VerticalAlignment = VerticalAlignment.Center });
                hudItem.Content = sp;
                hudItem.Uid = "premium";
                hudItem.ToolTip = _isUk ? "Доступно тільки з підпискою Supporter" : "Available only with Supporter subscription";
            }
            else
            {
                hudItem.Content = hudText;
                hudItem.Uid = "";
            }
            if (activeMode == "hud") hudItem.IsSelected = true;
            UIModeSelector.Items.Add(hudItem);

            if (UIModeSelector.SelectedItem is ComboBoxItem item && item.Tag is string tag)
            {
                if (CustomModeConfigBtn != null) CustomModeConfigBtn.Visibility = (tag == "custom") ? Visibility.Visible : Visibility.Collapsed;
                if (HudModeConfigBtn != null) HudModeConfigBtn.Visibility = (tag == "hud") ? Visibility.Visible : Visibility.Collapsed;
            }

            if (BetaUpdatesContainer != null)
            {
                bool isTesterOrDev = license.CurrentPlan == "tester" || license.CurrentPlan == "developer";
                BetaUpdatesContainer.Visibility = isTesterOrDev ? Visibility.Visible : Visibility.Collapsed;
                if (isTesterOrDev)
                {
                    BetaUpdatesToggle.IsChecked = !_mainWindow.SkipBetaUpdates;
                }
            }

            SyncSpeedAuto();
            if (SpeedLimiterPanel != null)
            {
                SpeedLimiterPanel.Visibility = Visibility.Visible;
                UpdateSpeedLimiterAccessHint();
                if (!license.CanUseSpeedLimiter)
                {
                    SpeedLimiterPopup.IsOpen = false;
                    SpeedLimiterService.Instance.Disable();
                }
                
                SpeedLimiterToggle.IsChecked = SpeedLimiterService.Instance.IsEnabled;
                SpeedLimiterEtsBox.Text = SpeedLimiterService.Instance.SpeedThresholdKmh.ToString();
                SpeedLimiterAtsBox.Text = SpeedLimiterService.Instance.SpeedThresholdMph.ToString();
                BtnSpeedLimiterKey.Content = SpeedLimiterService.Instance.BrakeKey.ToString();
            }

            if (HudToggleSpeed != null) HudToggleSpeed.IsChecked = _mainWindow.GetHudShowCurrentSpeed();
            if (HudToggleMaxSpeed != null) HudToggleMaxSpeed.IsChecked = _mainWindow.GetHudShowMaxSpeed();
            if (HudToggleType != null) HudToggleType.IsChecked = _mainWindow.GetHudShowDeliveryType();

            _suppressEvents = false;
            SyncAutostartPanel();
        }

        // --- Autostart and tray ---

        /// <summary>
        /// Shows the saved choices and the real state of the Windows entry. Child options keep
        /// their values while a parent is off or the licence right is missing; they are only
        /// disabled. Refreshed when the settings are shown or the licence changes.
        /// </summary>
        public void SyncAutostartPanel()
        {
            if (_mainWindow == null || AutostartRunToggle == null) return;
            bool previous = _suppressEvents;
            _suppressEvents = true;
            try
            {
                var status = _mainWindow.GetStartupStatus();
                bool wanted = _mainWindow.AutostartEnabled;
                bool entitled = _mainWindow.CanUseGameTrayAutomation;

                AutostartRunToggle.IsChecked = wanted;
                AutostartTrayToggle.IsChecked = _mainWindow.StartInTray;
                AutostartShowToggle.IsChecked = _mainWindow.ShowOnGameStart;
                AutostartHideToggle.IsChecked = _mainWindow.HideOnGameExit;

                SetAutostartRowEnabled(AutostartTrayRow, AutostartTrayToggle, wanted);
                SetAutostartRowEnabled(AutostartShowRow, AutostartShowToggle, entitled);
                SetAutostartRowEnabled(AutostartHideRow, AutostartHideToggle, entitled);

                AutostartShowBadge.Text = _isUk ? "Ігрові опції доступні з Supporter" : "Game options require Supporter";
                AutostartShowBadge.Visibility = entitled ? Visibility.Collapsed : Visibility.Visible;

                // What Windows will really do, when it differs from the choice.
                string problem = "";
                bool canRetry = false;
                if (wanted)
                {
                    if (!string.IsNullOrEmpty(status.Error))
                    {
                        problem = _isUk ? "Не вдалося зареєструвати автозапуск у Windows." : "Could not register the start with Windows.";
                        canRetry = true;
                    }
                    else if (status.State == StartupEntryState.Missing)
                    {
                        problem = _isUk ? "Запис автозапуску відсутній у Windows." : "The startup entry is missing in Windows.";
                        canRetry = true;
                    }
                    else if (status.State == StartupEntryState.DisabledByWindows)
                    {
                        problem = _isUk
                            ? "Вимкнено в Windows (Диспетчер завдань → Автозавантаження). Увімкніть запис там."
                            : "Switched off in Windows (Task Manager → Startup apps). Switch it on there.";
                    }
                    else if (status.State == StartupEntryState.BlockedByPolicy)
                    {
                        problem = _isUk ? "Автозапуск заблоковано політикою Windows." : "Start with Windows is blocked by a Windows policy.";
                    }
                    else if (!status.PointsToThisExecutable)
                    {
                        problem = _isUk ? "Запис автозапуску вказує на інший файл." : "The startup entry points to another file.";
                        canRetry = true;
                    }
                }
                AutostartStateText.Text = problem;
                AutostartStateRow.Visibility = problem.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
                BtnAutostartRetry.Visibility = canRetry ? Visibility.Visible : Visibility.Collapsed;
                BtnAutostartRetry.Content = _isUk ? "Повторити" : "Try again";
            }
            finally
            {
                _suppressEvents = previous;
            }
        }

        private static void SetAutostartRowEnabled(FrameworkElement row, System.Windows.Controls.Primitives.ToggleButton toggle, bool enabled)
        {
            toggle.IsEnabled = enabled;
            row.Opacity = enabled ? 1.0 : 0.5;
        }

        private void AutostartRunToggle_Changed(object sender, RoutedEventArgs e)
        {
            if (_suppressEvents || _mainWindow == null) return;
            _mainWindow.SetAutostartEnabled(AutostartRunToggle.IsChecked == true);
            SyncAutostartPanel();
        }

        private void AutostartTrayToggle_Changed(object sender, RoutedEventArgs e)
        {
            if (_suppressEvents || _mainWindow == null) return;
            _mainWindow.SetStartInTray(AutostartTrayToggle.IsChecked == true);
            SyncAutostartPanel();
        }

        private void AutostartShowToggle_Changed(object sender, RoutedEventArgs e)
        {
            if (_suppressEvents || _mainWindow == null) return;
            // The right is checked again here, not only when the panel was built.
            if (!_mainWindow.CanUseGameTrayAutomation) { SyncAutostartPanel(); return; }
            _mainWindow.SetShowOnGameStart(AutostartShowToggle.IsChecked == true);
            SyncAutostartPanel();
        }

        private void AutostartHideToggle_Changed(object sender, RoutedEventArgs e)
        {
            if (_suppressEvents || _mainWindow == null) return;
            if (!_mainWindow.CanUseGameTrayAutomation) { SyncAutostartPanel(); return; }
            _mainWindow.SetHideOnGameExit(AutostartHideToggle.IsChecked == true);
            SyncAutostartPanel();
        }

        private void BtnAutostartRetry_Click(object sender, RoutedEventArgs e)
        {
            if (_mainWindow == null) return;
            _mainWindow.SetAutostartEnabled(true);
            SyncAutostartPanel();
        }

        /// <summary>Closes every open settings panel (used when the widget goes to the tray).</summary>
        public void CloseTransientPanels()
        {
            if (OpacityPopup != null) OpacityPopup.IsOpen = false;
            if (SpeedWarningPopup != null) SpeedWarningPopup.IsOpen = false;
            if (SpeedLimiterPopup != null) SpeedLimiterPopup.IsOpen = false;
            if (HudModePopup != null) HudModePopup.IsOpen = false;
        }

        private void HudToggle_Changed(object sender, RoutedEventArgs e)
        {
            if (_suppressEvents || _mainWindow == null) return;
            
            _mainWindow.SetHudVisibilitySettings(
                HudToggleSpeed.IsChecked ?? true,
                HudToggleMaxSpeed.IsChecked ?? true,
                HudToggleType.IsChecked ?? true
            );
        }

        private void BetaUpdatesToggle_Checked(object sender, RoutedEventArgs e)
        {
            if (_suppressEvents || _mainWindow == null) return;
            _mainWindow.SkipBetaUpdates = false;
            SaveSettingsAndSync();
        }

        private void BetaUpdatesToggle_Unchecked(object sender, RoutedEventArgs e)
        {
            if (_suppressEvents || _mainWindow == null) return;
            _mainWindow.SkipBetaUpdates = true;
            SaveSettingsAndSync();
        }

        // --- Appearance Logic ---

        public void SyncAppearanceValues()
        {
            if (_mainWindow == null || ThemeSelector == null) return;
            _suppressEvents = true;

            var license = LicenseManager.Instance;
            bool isSupporter = license.Status == "active";
            bool canUseThemes = isSupporter || license.HasFeature("appearance.themes");
            bool canUseAccents = isSupporter || license.HasFeature("appearance.accents");
            bool canUseCardStyles = isSupporter || license.HasFeature("appearance.cardStyle");

            PopulateCombo(ThemeSelector, new[] {
                ("classic", "Classic", "Класична", false),
                ("midnight", "Midnight", "Опівнічна", true),
                ("carbon", "Carbon", "Карбон", true),
                ("oled", "OLED Black", "OLED Чорна", true)
            }, _mainWindow.ActiveTheme, canUseThemes);

            PopulateCombo(CardStyleSelector, new[] {
                ("standard", "Standard", "Стандартний", false),
                ("rounded", "Rounded", "Заокруглений", true)
            }, _mainWindow.ActiveCardStyle, canUseCardStyles);

            PopulateCombo(AccentModeSelector, new[] {
                ("standard", "Standard", "Стандартний", false),
                ("uniform", "Uniform", "Однаковий", true),
                ("custom", "Custom", "Користувацький", true)
            }, _mainWindow.ActiveAccentMode, canUseAccents);

            PopulateCombo(GlobalAccentSelector, GetAccentOptions(), _mainWindow.ActiveAccent, canUseAccents);


            UpdateAppearanceVisibility();

            _suppressEvents = false;
        }

        private (string id, string en, string uk, bool premium)[] GetAccentOptions()
        {
            return new[] {
                ("teal", "Teal", "Бірюзовий", false),
                ("blue", "Blue", "Синій", true),
                ("amber", "Amber", "Янтарний", true),
                ("violet", "Violet", "Фіолетовий", true),
                ("red", "Red", "Червоний", true)
            };
        }

        private void PopulateCombo(ComboBox combo, (string id, string en, string uk, bool premium)[] items, string activeValue, bool hasFeature)
        {
            combo.Items.Clear();
            foreach (var item in items)
            {
                var cbi = new ComboBoxItem();
                cbi.Tag = item.id;
                
                string text = _isUk ? item.uk : item.en;
                if (item.premium && !hasFeature)
                {
                    var sp = new StackPanel { Orientation = Orientation.Horizontal };
                    sp.Children.Add(new TextBlock { Text = "⭐ ", FontSize = 18, Foreground = new System.Windows.Media.SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#F5C542")), VerticalAlignment = VerticalAlignment.Center });
                    sp.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
                    cbi.Content = sp;
                    cbi.Uid = "premium";
                    cbi.ToolTip = _isUk ? "Доступно тільки з підпискою Supporter" : "Available only with Supporter subscription";
                }
                else
                {
                    cbi.Content = text;
                    cbi.Uid = "";
                    cbi.ToolTip = null;
                }
                combo.Items.Add(cbi);

                if (item.id == activeValue)
                {
                    combo.SelectedItem = cbi;
                }
            }

            if (combo.SelectedItem == null && combo.Items.Count > 0)
                combo.SelectedIndex = 0;
        }

        private int _toastId = 0;
        private bool CheckPremiumSelection(ComboBox comboBox, SelectionChangedEventArgs e)
        {
            if (_suppressEvents) return false;
            if (e.AddedItems.Count > 0 && e.AddedItems[0] is ComboBoxItem item && item.Uid == "premium")
            {
                _suppressEvents = true;
                if (e.RemovedItems.Count > 0)
                {
                    comboBox.SelectedItem = e.RemovedItems[0];
                }
                else
                {
                    comboBox.SelectedIndex = 0;
                }
                _suppressEvents = false;
                string toastMsg = _isUk ? "Потрібна підписка Supporter" : "Requires Supporter subscription";
                ShowToast(toastMsg);
                return true;
            }
            return false;
        }

        private async void ShowToast(string message, bool showStar = true)
        {
            if (OpacityPopup != null) OpacityPopup.IsOpen = false;
            if (SpeedWarningPopup != null) SpeedWarningPopup.IsOpen = false;
            if (SpeedLimiterPopup != null) SpeedLimiterPopup.IsOpen = false;
            
            ToastText.Text = message;
            ToastIcon.Visibility = showStar ? Visibility.Visible : Visibility.Collapsed;
            ToastOverlay.Visibility = Visibility.Visible;
            
            var fadeIn = new System.Windows.Media.Animation.DoubleAnimation(1, TimeSpan.FromSeconds(0.2));
            var slideUp = new System.Windows.Media.Animation.DoubleAnimation(0, TimeSpan.FromSeconds(0.2))
            {
                EasingFunction = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut }
            };
            
            ToastOverlay.BeginAnimation(OpacityProperty, fadeIn);
            ToastTranslate.BeginAnimation(System.Windows.Media.TranslateTransform.YProperty, slideUp);

            int currentId = ++_toastId;
            await System.Threading.Tasks.Task.Delay(3000);
            if (currentId != _toastId) return;

            var fadeOut = new System.Windows.Media.Animation.DoubleAnimation(0, TimeSpan.FromSeconds(0.2));
            var slideDown = new System.Windows.Media.Animation.DoubleAnimation(10, TimeSpan.FromSeconds(0.2));
            
            fadeOut.Completed += (s, ev) => 
            {
                if (currentId == _toastId) ToastOverlay.Visibility = Visibility.Collapsed;
            };
            
            ToastOverlay.BeginAnimation(OpacityProperty, fadeOut);
            ToastTranslate.BeginAnimation(System.Windows.Media.TranslateTransform.YProperty, slideDown);
        }



        private void AppearanceSetting_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (sender is not ComboBox comboBox) return;
            if (CheckPremiumSelection(comboBox, e)) return;
            ApplyAppearanceSettings();
        }

        private void AccentMode_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (sender is not ComboBox comboBox) return;
            if (CheckPremiumSelection(comboBox, e)) return;
            UpdateAppearanceVisibility();
            ApplyAppearanceSettings();
        }



        private void UpdateAppearanceVisibility()
        {
            if (AccentModeSelector == null || GlobalAccentPanel == null || CustomAccentsPanel == null) return;
            
            var modeItem = AccentModeSelector.SelectedItem as ComboBoxItem;
            string mode = modeItem?.Tag as string ?? "standard";

            if (mode == "uniform")
            {
                GlobalAccentPanel.Visibility = Visibility.Visible;
                CustomAccentsPanel.Visibility = Visibility.Collapsed;
            }
            else if (mode == "custom")
            {
                GlobalAccentPanel.Visibility = Visibility.Collapsed;
                CustomAccentsPanel.Visibility = Visibility.Visible;
            }
            else
            {
                GlobalAccentPanel.Visibility = Visibility.Collapsed;
                CustomAccentsPanel.Visibility = Visibility.Collapsed;
            }
        }

        private void BtnCustomizeTileColors_Click(object sender, RoutedEventArgs e)
        {
            var license = LicenseManager.Instance;
            bool canUseAccents = license.Status == "active" || license.HasFeature("appearance.accents");
            
            if (!canUseAccents)
            {
                // Optionally show a premium message
                return;
            }

            var dialog = new CustomColorsWindow(_mainWindow.SavedCustomAccents, _isUk)
            {
                Owner = this
            };

            dialog.OnPreviewColors += (previewColors) =>
            {
                var activeTheme = _mainWindow.ActiveTheme;
                var activeAccent = _mainWindow.ActiveAccent;
                var activeCardStyle = _mainWindow.ActiveCardStyle;
                var activeAccentMode = _mainWindow.ActiveAccentMode;
                ThemeManager.Instance.ApplyTheme(activeTheme, activeAccent, activeCardStyle, activeAccentMode, previewColors);
            };
            
            dialog.ShowDialog();
            
            if (dialog.IsSaved)
            {
                _mainWindow.SavedCustomAccents = dialog.FinalColors;
                ApplyAppearanceSettings();
            }
            else
            {
                // Restore original appearance if cancelled
                ApplyAppearanceSettings();
            }
        }

        private void ApplyAppearanceSettings()
        {
            if (_suppressEvents || _mainWindow == null) return;

            var license = LicenseManager.Instance;
            bool isSupporter = license.Status == "active";
            bool canUseThemes = isSupporter || license.HasFeature("appearance.themes");
            bool canUseAccents = isSupporter || license.HasFeature("appearance.accents");
            bool canUseCardStyles = isSupporter || license.HasFeature("appearance.cardStyle");

            string theme = canUseThemes ? ((ThemeSelector.SelectedItem as ComboBoxItem)?.Tag as string ?? "classic") : _mainWindow.SavedTheme;
            string cardStyle = canUseCardStyles ? ((CardStyleSelector.SelectedItem as ComboBoxItem)?.Tag as string ?? "standard") : _mainWindow.SavedCardStyle;
            string accentMode = canUseAccents ? ((AccentModeSelector.SelectedItem as ComboBoxItem)?.Tag as string ?? "standard") : _mainWindow.SavedAccentMode;
            string globalAccent = canUseAccents ? ((GlobalAccentSelector.SelectedItem as ComboBoxItem)?.Tag as string ?? "teal") : _mainWindow.SavedAccent;

            var customAccents = new Dictionary<string, string>();
            if (accentMode == "custom")
            {
                foreach(var kvp in _mainWindow.SavedCustomAccents)
                {
                    customAccents[kvp.Key] = kvp.Value;
                }
            }
            else if (!canUseAccents && _mainWindow.SavedAccentMode == "custom")
            {
                // Preserve saved custom accents if they can't change it right now
                foreach(var kvp in _mainWindow.SavedCustomAccents)
                {
                    customAccents[kvp.Key] = kvp.Value;
                }
            }

            _mainWindow.SetAppearance(theme, globalAccent, cardStyle, accentMode, customAccents);
        }

        // --- Public methods for MainWindow to sync state ---

        public void SuppressEvents(bool suppress)
        {
            _suppressEvents = suppress;
        }

        public void UpdateLocalization(bool isUk)
        {
            _isUk = isUk;
            _suppressEvents = true;
            SettingsTitle.Text = isUk ? "НАЛАШТУВАННЯ" : "SETTINGS";
            LanguageLabel.Text = isUk ? "Мова" : "Language";
            OpacityLabel.Text = isUk ? "Прозорість" : "Opacity";
            SplitOpacityModeLabel.Text = isUk ? "Роздільний режим" : "Split mode";
            GlobalOpacityLabel.Text = isUk ? "Загальна прозорість" : "Global Opacity";
            BackgroundOpacityLabel.Text = isUk ? "Прозорість фону" : "Background Opacity";
            TextOpacityLabel.Text = isUk ? "Прозорість тексту" : "Text Opacity";
            UIModeLabel.Text = isUk ? "Режим інтерфейсу" : "UI Mode";
            if (CustomModeConfigBtn != null) CustomModeConfigBtn.Content = isUk ? "Змінити" : "Change";
            
            SpeedWarningLabel.Text = isUk ? "Поріг швидкості" : "Speed warning";
            if (SpeedWarningToolTip != null) 
            {
                SpeedWarningToolTip.Content = isUk 
                    ? "У разі ввімкнення попереджатиме вас звуком та кольором, якщо ваша швидкість вища за встановлений поріг." 
                    : "When enabled, visually and audibly warns you if your speed is higher than the specified threshold.";
            }
            ScaleLabel.Text = isUk ? "Масштаб" : "Scale";
            UpdatesLabel.Text = isUk ? "Оновлення" : "Updates";
            HudMoveToTopBtn.Content = isUk ? "Перемістити вгору" : "Move to Top";
            HudResetPositionBtn.Content = isUk ? "Скинути позицію" : "Reset Position";
            string configure = isUk ? "Налаштувати" : "Configure";
            BtnSpeedWarningConfig.ToolTip = configure;
            BtnSpeedLimiterConfig.ToolTip = configure;
            BtnOpacityConfig.ToolTip = configure;
            BtnOpacityConfig.Content = configure;
            AutoHideLabel.Text = isUk ? "Автоскривання" : "Auto-hide";
            AutoHideHint.Text = isUk
                ? "Приховує віджет, коли статус TruckBook спокійний."
                : "Hides the widget while TrucksBook is idle.";
                
            if (HudToggleSpeedLabel != null) HudToggleSpeedLabel.Text = isUk ? "Поточна швидкість" : "Current Speed";
            if (HudToggleMaxSpeedLabel != null) HudToggleMaxSpeedLabel.Text = isUk ? "Макс. швидкість" : "Max Speed";
            if (HudToggleTypeLabel != null) HudToggleTypeLabel.Text = isUk ? "Тип вантажу" : "Delivery Type";

            if (BetaUpdatesLabel != null) BetaUpdatesLabel.Text = isUk ? "Отримувати бета-оновлення" : "Receive beta updates";

            if (!_mainWindow._isCheckingUpdate)
            {
                BtnCheckUpdate.Content = isUk ? "🔄 Перевірити оновлення" : "🔄 Check for updates";
            }
            BtnDonate.Content = isUk ? "💛 Підтримати" : "💛 Donate";
            
            // Tab localization
            TabGeneralBtn.Content = isUk ? "Загальні" : "General";
            TabAppearanceBtn.Content = isUk ? "Вигляд" : "Appearance";

            // Groups inside the tabs
            GroupStartupTitle.Text = isUk ? "ЗАПУСК І ТРЕЙ" : "STARTUP AND TRAY";
            GroupAssistTitle.Text = isUk ? "ДОПОМОГА У ГРІ" : "IN-GAME ASSISTANCE";
            GroupAppTitle.Text = isUk ? "ПРОГРАМА" : "APPLICATION";
            GroupModeTitle.Text = isUk ? "РЕЖИМ ВІДЖЕТА" : "WIDGET MODE";
            GroupLookTitle.Text = isUk ? "ОФОРМЛЕННЯ" : "LOOK";

            // Startup and tray
            AutostartRunLabel.Text = isUk ? "Запускати з Windows" : "Start with Windows";
            AutostartTrayLabel.Text = isUk ? "Запускати в треї" : "Start in the tray";
            AutostartTrayRow.ToolTip = isUk
                ? "Застосовується лише до запуску з Windows. Показ і приховування з грою налаштовуються окремо."
                : "Applies only when starting with Windows. Showing and hiding with a game are separate options.";
            AutostartShowLabel.Text = isUk ? "Показувати при запуску ETS2 або ATS" : "Show when ETS2 or ATS starts";
            AutostartHideLabel.Text = isUk ? "Ховати, коли ігри закриті" : "Hide when the last game closes";

            // Appearance labels localization
            ThemeLabel.Text = isUk ? "Тема" : "Theme";
            CardStyleLabel.Text = isUk ? "Стиль карток" : "Card Style";
            AccentModeLabel.Text = isUk ? "Режим кольору акценту" : "Accent Mode";
            GlobalAccentLabel.Text = isUk ? "Загальний колір" : "Global Accent";
            CustomAccentsTitle.Text = isUk ? "Кольори плиток" : "Tile Colors";
            AccentModeHint.Text = isUk 
                ? "Один акцент або окремий колір для кожної плитки."
                : "One accent or a color per tile.";

            SpeedWarningAutoLabel.Text = SpeedLimiterAutoLabel.Text = isUk ? "Авто" : "Auto";
            SpeedWarningAutoDescription.Text = isUk
                ? "Автоматично вимикає попередження, коли немає активного замовлення із завантаженим вантажем."
                : "Automatically turns off speed warnings when there’s no active job with cargo loaded.";
            SpeedLimiterAutoDescription.Text = isUk
                ? "Автоматично вимикає обмежувач, коли немає активного замовлення із завантаженим вантажем."
                : "Automatically turns off the limiter when there’s no active job with cargo loaded.";

            if (SpeedLimiterTitle != null)
            {
                SpeedLimiterTitle.Text = isUk ? "Обмежувач швидкості" : "Speed Limiter";
            }
            if (SpeedLimiterToolTip != null)
            {
                SpeedLimiterToolTip.Content = isUk
                    ? "У разі ввімкнення автоматично гальмує вантажівку, щоб не перевищувати ліміт швидкості. Кнопка гальмування ПОВИННА бути такою ж, як і в налаштуваннях гри."
                    : "When enabled, automatically brakes the truck to keep it below the speed limit. The braking key MUST match the one configured in the game.";
            }    
            SpeedLimiterEnableLabel.Text = isUk ? "Увімкнути обмежувач" : "Enable Limiter";
            SpeedLimiterEtsLabel.Text = isUk ? "Ліміт ETS2 (км/год)" : "ETS2 Limit (km/h)";
            SpeedLimiterAtsLabel.Text = isUk ? "Ліміт ATS (миль/год)" : "ATS Limit (mph)";
            SpeedLimiterKeyLabel.Text = isUk ? "Кнопка гальма" : "Brake Key";

            // Cloud Tab localization
            TabCloudBtn.Content = isUk ? "Хмара" : "Cloud";
            TabLogbookBtn.Content = isUk ? "Журнал" : "Logbook";
            
            CloudSyncTitle.Text = isUk ? "ХМАРНА СИНХРОНІЗАЦІЯ" : "CLOUD SYNC";
            CloudStatusLabel.Text = isUk ? "Статус:" : "Status:";
            CloudEnableLabel.Text = isUk ? "Увімкнути хмарну синхронізацію" : "Enable Cloud Sync";
            CloudSyncHint.Text = isUk
                ? "Якщо увімкнено, налаштування віджета зберігаються у ваш профіль TruckSim Cloud."
                : "When enabled, widget settings are saved to your TruckSim Cloud profile.";
            BtnCloudSyncNow.Content = isUk ? "Синхронізувати зараз" : "Sync now";
            BtnCloudDownload.Content = isUk ? "Завантажити з хмари" : "Download from cloud";
            BtnCloudUpload.Content = isUk ? "Вивантажити з цього ПК" : "Upload this PC";
            BtnCloudDelete.Content = isUk ? "Видалити хмарну копію" : "Delete cloud backup";

            _suppressEvents = false;
            UpdateLicenseUI();
            SyncAppearanceValues();
            UpdateCloudTab();
        }

        public void SetUIMode(string mode)
        {
            _suppressEvents = true;
            foreach (ComboBoxItem item in UIModeSelector.Items)
            {
                if (item.Tag is string tag && tag == mode)
                {
                    UIModeSelector.SelectedItem = item;
                    if (CustomModeConfigBtn != null) CustomModeConfigBtn.Visibility = (tag == "custom") ? Visibility.Visible : Visibility.Collapsed;
                    if (HudModeConfigBtn != null) HudModeConfigBtn.Visibility = (tag == "hud") ? Visibility.Visible : Visibility.Collapsed;
                    if (CardStylePanel != null) CardStylePanel.Visibility = (tag == "hud") ? Visibility.Collapsed : Visibility.Visible;
                    break;
                }
            }
            _suppressEvents = false;
        }

        public void SetAutoHideEnabled(bool enabled)
        {
            _suppressEvents = true;
            AutoHideToggle.IsChecked = enabled;
            _suppressEvents = false;
        }

        public void SetOpacity(double globalOpacity, bool isSplit, double bgOpacity, double txtOpacity)
        {
            _suppressEvents = true;
            OpacitySlider.Value = globalOpacity;
            OpacityValue.Text = $"{(int)Math.Round(globalOpacity)}%";
            
            SplitOpacityToggle.IsChecked = isSplit;
            
            BackgroundOpacitySlider.Value = bgOpacity;
            BackgroundOpacityValue.Text = $"{(int)Math.Round(bgOpacity)}%";
            
            TextOpacitySlider.Value = txtOpacity;
            TextOpacityValue.Text = $"{(int)Math.Round(txtOpacity)}%";

            GlobalOpacityPanel.IsEnabled = !isSplit;
            GlobalOpacityPanel.Opacity = isSplit ? 0.5 : 1.0;
            
            BackgroundOpacityPanel.IsEnabled = isSplit;
            BackgroundOpacityPanel.Opacity = isSplit ? 1.0 : 0.5;
            
            TextOpacityPanel.IsEnabled = isSplit;
            TextOpacityPanel.Opacity = isSplit ? 1.0 : 0.5;

            _suppressEvents = false;
        }

        public void SetLanguage(string lang)
        {
            _suppressEvents = true;
            foreach (var item in LanguageSelector.Items)
            {
                if (item is ComboBoxItem comboItem && comboItem.Tag is string tag && tag == lang)
                {
                    LanguageSelector.SelectedItem = comboItem;
                    break;
                }
            }
            _suppressEvents = false;
        }

        public void SetSpeedWarningText(string text)
        {
            _suppressEvents = true;
            if (_mainWindow != null)
            {
                SpeedWarningEtsBox.Text = _mainWindow.SpeedWarningEts.ToString();
                SpeedWarningAtsBox.Text = _mainWindow.SpeedWarningAts.ToString();
            }
            _suppressEvents = false;
        }

        public void SetVersionText(string text)
        {
            VersionLabel.Text = text;
        }

        public void SetScale(int scalePercent)
        {
            _suppressEvents = true;
            foreach (var item in ScaleSelector.Items)
            {
                if (item is ComboBoxItem comboItem && comboItem.Tag is string tag && tag == scalePercent.ToString())
                {
                    ScaleSelector.SelectedItem = comboItem;
                    break;
                }
            }
            _suppressEvents = false;
        }

        // --- Cloud Sync ---
        public void UpdateCloudTab()
        {
            var licenseManager = LicenseManager.Instance;
            bool isSupporter = licenseManager.Status == "active";

            CloudSyncToggle.IsEnabled = false;
            BtnCloudSyncNow.IsEnabled = false;
            BtnCloudDownload.IsEnabled = false;
            BtnCloudUpload.IsEnabled = false;
            BtnCloudDelete.IsEnabled = false;

            if (!isSupporter)
            {
                CloudStatusValue.Text = _isUk ? "Доступно для Supporter" : "Available for Supporter";
                CloudStatusValue.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#8A8F98"));
                return;
            }

            if (!licenseManager.HasValidatedThisSession && licenseManager.GetFeaturesList().Count == 0)
            {
                CloudStatusValue.Text = _isUk ? "Перевіряємо можливості ліцензії..." : "Checking license features...";
                CloudStatusValue.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#8A8F98"));
                return;
            }

            bool hasCloud = licenseManager.HasFeature("cloud_sync");

            if (!hasCloud)
            {
                CloudStatusValue.Text = _isUk ? "Cloud Sync не входить до цієї ліцензії" : "Cloud Sync is not included in this license";
                CloudStatusValue.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#8A8F98"));
                return;
            }

            CloudSyncToggle.IsEnabled = true;

            _suppressEvents = true;
            CloudSyncToggle.IsChecked = _mainWindow.CloudSyncEnabled;
            _suppressEvents = false;

            if (!_mainWindow.CloudSyncEnabled)
            {
                CloudStatusValue.Text = _isUk ? "Готово" : "Ready";
                CloudStatusValue.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#8A8F98"));
                BtnCloudSyncNow.IsEnabled = false;
            }
            else
            {
                if (_mainWindow.CloudSyncStatus == "Conflict")
                {
                    CloudStatusValue.Text = _isUk ? "Конфлікт" : "Conflict";
                    CloudStatusValue.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#E57373"));
                }
                else if (_mainWindow.CloudSyncStatus == "Cloud unavailable" || licenseManager.LastValidationFailed)
                {
                    CloudStatusValue.Text = _isUk ? "Хмара недоступна" : "Cloud unavailable";
                    CloudStatusValue.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#E57373"));
                }
                else
                {
                    CloudStatusValue.Text = _isUk ? "Увімкнено" : "Enabled";
                    CloudStatusValue.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#4CAE50"));
                }
                
                BtnCloudSyncNow.IsEnabled = true;
            }
            
            BtnCloudDownload.IsEnabled = true;
            BtnCloudUpload.IsEnabled = true;
            BtnCloudDelete.IsEnabled = true;
        }

        private async void CloudSyncToggle_Checked(object sender, RoutedEventArgs e)
        {
            if (_suppressEvents) return;
            
            _mainWindow.SetCloudSyncEnabled(true);
            UpdateCloudTab();
            
            // SetCloudSyncEnabled runs Sync now (download if a cloud copy exists, else upload).
        }

        private void CloudSyncToggle_Unchecked(object sender, RoutedEventArgs e)
        {
            if (_suppressEvents) return;
            _mainWindow.SetCloudSyncEnabled(false);
            UpdateCloudTab();
        }

        private async void BtnCloudSyncNow_Click(object sender, RoutedEventArgs e)
        {
            BtnCloudSyncNow.IsEnabled = false;
            try
            {
                await _mainWindow.UploadCloudSyncAsync(false);
            }
            finally
            {
                UpdateCloudTab();
            }
        }

        private async void BtnCloudDownload_Click(object sender, RoutedEventArgs e)
        {
            BtnCloudDownload.IsEnabled = false;
            try
            {
                await _mainWindow.DownloadCloudSyncAsync();
            }
            finally
            {
                UpdateCloudTab();
            }
        }

        private async void BtnCloudUpload_Click(object sender, RoutedEventArgs e)
        {
            BtnCloudUpload.IsEnabled = false;
            try
            {
                await _mainWindow.UploadCloudSyncAsync(false);
            }
            finally
            {
                UpdateCloudTab();
            }
        }

        private async void BtnCloudDelete_Click(object sender, RoutedEventArgs e)
        {
            string title = _isUk ? "Видалення з хмари" : "Delete from cloud";
            string body = _isUk 
                ? "Видалити хмарну копію? Це видалить лише копію в хмарі. Локальні налаштування на цьому ПК залишаться без змін." 
                : "Delete cloud backup? This removes only the cloud copy. Local settings on this PC will stay unchanged.";
            string yesBtn = _isUk ? "Так" : "Yes";
            string noBtn = _isUk ? "Ні" : "Cancel";

            var result = CustomMessageBox.Show(this, body, title, yesBtn, noBtn);
            if (result == MessageBoxResult.Yes)
            {
                BtnCloudDelete.IsEnabled = false;
                try
                {
                    await _mainWindow.DeleteCloudSyncAsync();
                }
                finally
                {
                    UpdateCloudTab();
                }
            }
        }

        public void SyncFromCloud()
        {
            _suppressEvents = true;
            var currentState = _mainWindow.GetCurrentAppState();
            
            SetUIMode(currentState.UIMode);
            OpacitySlider.Value = currentState.WindowOpacity * 100;
            OpacityValue.Text = $"{(int)Math.Round(OpacitySlider.Value)}%";
            
            SplitOpacityToggle.IsChecked = currentState.IsSplitOpacityEnabled;
            
            BackgroundOpacitySlider.Value = currentState.BackgroundOpacity * 100;
            BackgroundOpacityValue.Text = $"{(int)Math.Round(BackgroundOpacitySlider.Value)}%";
            
            TextOpacitySlider.Value = currentState.TextOpacity * 100;
            TextOpacityValue.Text = $"{(int)Math.Round(TextOpacitySlider.Value)}%";
            
            bool isSplit = SplitOpacityToggle.IsChecked == true;
            GlobalOpacityPanel.IsEnabled = !isSplit;
            GlobalOpacityPanel.Opacity = isSplit ? 0.5 : 1.0;
            
            BackgroundOpacityPanel.IsEnabled = isSplit;
            BackgroundOpacityPanel.Opacity = isSplit ? 1.0 : 0.5;
            
            TextOpacityPanel.IsEnabled = isSplit;
            TextOpacityPanel.Opacity = isSplit ? 1.0 : 0.5;
            
            SetLanguage(currentState.UiLanguage);
            SetAutoHideEnabled(currentState.AutoHideEnabled);
            SetScale(currentState.UiScale);
            SyncSpeedAuto();
            SyncAppearanceValues();
            _suppressEvents = false;
            UpdateCloudTab();
        }

        // --- Logbook Logic ---

        private List<TripRecord> _currentTrips = new();

        private void LoadLogbookTrips()
        {
            var license = LicenseManager.Instance;
            bool isSupporter = license.Status == "active";

            _currentTrips = _mainWindow.TripLog.LoadTrips(isSupporter ? null : 5);

            LogbookTripsList.Children.Clear();
            LogbookDetailView.Visibility = Visibility.Collapsed;
            LogbookListView.Visibility = Visibility.Visible;

            LogbookTitleLabel.Text = _isUk ? $"ОСТАННІ РЕЙСИ ({_currentTrips.Count})" : $"RECENT TRIPS ({_currentTrips.Count})";

            if (_currentTrips.Count == 0)
            {
                LogbookEmptyText.Visibility = Visibility.Visible;
                LogbookEmptyText.Text = _isUk ? "Ще немає записаних рейсів." : "No trips recorded yet.";
            }
            else
            {
                LogbookEmptyText.Visibility = Visibility.Collapsed;
                foreach (var trip in _currentTrips)
                {
                    LogbookTripsList.Children.Add(CreateTripCard(trip));
                }
            }

            if (!isSupporter && _currentTrips.Count > 0)
            {
                LogbookFreeLimitText.Visibility = Visibility.Visible;
                LogbookFreeLimitText.Text = _isUk 
                    ? "Показано останні 5 рейсів. Supporter відкриває всю історію."
                    : "Showing last 5 trips. Supporter unlocks full history.";
            }
            else
            {
                LogbookFreeLimitText.Visibility = Visibility.Collapsed;
            }
        }

        private UIElement CreateTripCard(TripRecord trip)
        {
            var border = new Border
            {
                Background = (Brush)FindResource("CardBackgroundBrush"),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(10, 7, 10, 7),
                Margin = new Thickness(0, 0, 0, 5),
                Cursor = System.Windows.Input.Cursors.Hand
            };

            var grid = new Grid();
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var routePanel = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 2) };
            if (trip.HasLocationWarning || trip.HasRollbackWarning)
            {
                routePanel.Children.Add(CreateTripWarningBadge(string.Join(Environment.NewLine + Environment.NewLine, TripWarningTooltips(trip))));
            }

            var routeBlock = new TextBlock
            {
                Text = $"{_mainWindow.GetLocalizedCity(trip.Origin, trip.GameType).ToUpper()} → {_mainWindow.GetLocalizedCity(trip.Destination, trip.GameType).ToUpper()}",
                Foreground = (Brush)FindResource("AccentColorBrush"),
                FontWeight = FontWeights.SemiBold,
                FontSize = 13,
                VerticalAlignment = VerticalAlignment.Center
            };
            routePanel.Children.Add(routeBlock);
            Grid.SetRow(routePanel, 0);
            grid.Children.Add(routePanel);

            var cargoBlock = new TextBlock
            {
                Text = string.IsNullOrEmpty(trip.CargoName) ? (_isUk ? "Вантаж відсутній" : "No cargo") : trip.CargoName,
                Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#B0B0B0")),
                FontSize = 12,
                Margin = new Thickness(0, 0, 0, 3)
            };
            Grid.SetRow(cargoBlock, 1);
            grid.Children.Add(cargoBlock);

            bool useMiles = trip.GameType == "ATS";
            string distUnit = useMiles ? (_isUk ? "миль" : "mi") : (_isUk ? "км" : "km");
            var statsBlock = new TextBlock
            {
                Text = $"{trip.GameType}  •  {Math.Floor(useMiles ? trip.DistanceKm * 0.621371f : trip.DistanceKm)} {distUnit}  •  {(int)trip.Duration.TotalHours:D2}:{trip.Duration.Minutes:D2}  •  {trip.EndTimeUtc.ToLocalTime():dd.MM.yyyy HH:mm}",
                Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#8A8F98")),
                FontSize = 11
            };
            Grid.SetRow(statsBlock, 2);
            grid.Children.Add(statsBlock);

            border.Child = grid;

            border.MouseLeftButtonUp += (s, e) => ShowTripDetail(trip);
            border.MouseEnter += (s, e) => border.Background = new SolidColorBrush(Color.FromArgb(100, 255, 255, 255)); // Very light highlight
            border.MouseLeave += (s, e) => border.Background = (Brush)FindResource("CardBackgroundBrush");

            return border;
        }

        private string LocationWarningTooltip() => _isUk
            ? "Під час поточного рейсу віджет зафіксував перезапуск гри/віджета, і дані про місцезнаходження вантажівки відрізняються від тих, що були до перезапуску."
            : "During the current delivery, the widget detected a restart of the game/widget and the truck's location differs from the one before the restart.";

        private string RollbackWarningTooltip() => _isUk
            ? "Під час рейсу гру повернули до попереднього збереження. Кілометри після точки збереження віджет не врахував, але дані рейсу можуть бути неточними."
            : "During the trip the game was returned to an earlier save. The widget did not count the kilometres after the save point, but the trip data may be inaccurate.";

        private IEnumerable<string> TripWarningTooltips(TripRecord trip)
        {
            if (trip.HasLocationWarning) yield return LocationWarningTooltip();
            if (trip.HasRollbackWarning) yield return RollbackWarningTooltip();
        }

        private static Border CreateTripWarningBadge(string tooltip)
        {
            var warningText = new TextBlock { Text = "¡", Foreground = Brushes.White, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, FontSize = 10, Margin = new Thickness(0, -1, 0, 0) };
            return new Border { CornerRadius = new CornerRadius(8), Background = Brushes.Orange, Width = 16, Height = 16, Margin = new Thickness(0, 0, 6, 0), ToolTip = tooltip, Child = warningText };
        }

        private static StackPanel CreateTripWarningLine(string message, string tooltip)
        {
            var warningPanel = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 10) };
            warningPanel.Children.Add(CreateTripWarningBadge(tooltip));
            warningPanel.Children.Add(new TextBlock
            {
                Text = message,
                Foreground = Brushes.Orange,
                FontWeight = FontWeights.Medium,
                VerticalAlignment = VerticalAlignment.Center,
                TextWrapping = TextWrapping.Wrap
            });
            return warningPanel;
        }

        private void ShowTripDetail(TripRecord trip)
        {
            if (trip == null) return;

            var license = LicenseManager.Instance;
            bool isSupporter = license.Status == "active";

            LogbookListView.Visibility = Visibility.Collapsed;
            LogbookDetailView.Visibility = Visibility.Visible;

            LogbookDetailTitle.Text = _isUk ? "Деталі рейсу" : "Trip Details";
            LogbookDetailPanel.Children.Clear();
            
            bool useMiles = trip.GameType == "ATS";

            string distUnit = useMiles ? (_isUk ? "миль" : "mi") : (_isUk ? "км" : "km");
            
            if (trip.HasLocationWarning)
            {
                LogbookDetailPanel.Children.Add(CreateTripWarningLine(
                    _isUk ? "Дані рейсу можуть бути неточними через перезапуск" : "Trip data might be inaccurate due to a restart",
                    LocationWarningTooltip()));
            }
            if (trip.HasRollbackWarning)
            {
                LogbookDetailPanel.Children.Add(CreateTripWarningLine(
                    _isUk ? "Під час рейсу було завантажено попереднє збереження (відкат)" : "An earlier save was loaded during this trip (rollback)",
                    RollbackWarningTooltip()));
            }
            
            // Free tier details
            LogbookDetailPanel.Children.Add(CreateDetailRow(_isUk ? "Маршрут:" : "Route:", $"{_mainWindow.GetLocalizedCity(trip.Origin, trip.GameType)} → {_mainWindow.GetLocalizedCity(trip.Destination, trip.GameType)}"));
            LogbookDetailPanel.Children.Add(CreateDetailRow(_isUk ? "Вантаж:" : "Cargo:", string.IsNullOrEmpty(trip.CargoName) ? "-" : trip.CargoName));
            LogbookDetailPanel.Children.Add(CreateDetailRow(_isUk ? "Відстань:" : "Distance:", $"{Math.Floor(useMiles ? trip.DistanceKm * 0.621371f : trip.DistanceKm)} {distUnit}"));
            LogbookDetailPanel.Children.Add(CreateDetailRow(_isUk ? "Час в дорозі:" : "Duration:", $"{(int)trip.Duration.TotalHours:D2}:{trip.Duration.Minutes:D2}:{trip.Duration.Seconds:D2}"));
            LogbookDetailPanel.Children.Add(CreateDetailRow(_isUk ? "Початок:" : "Started:", trip.StartTimeUtc.ToLocalTime().ToString("dd.MM.yyyy HH:mm:ss")));
            LogbookDetailPanel.Children.Add(CreateDetailRow(_isUk ? "Завершено:" : "Completed:", trip.EndTimeUtc.ToLocalTime().ToString("dd.MM.yyyy HH:mm:ss")));
            string displayMode = trip.PlayMode;
            if (string.IsNullOrEmpty(displayMode)) displayMode = "-";
            else if (_isUk)
            {
                if (displayMode == "Singleplayer") displayMode = "Одиночна гра";
                else if (displayMode == "Convoy") displayMode = "Конвой";
                // TruckersMP stays as is
            }

            LogbookDetailPanel.Children.Add(CreateDetailRow(_isUk ? "Гра:" : "Game:", trip.GameType));
            LogbookDetailPanel.Children.Add(CreateDetailRow(_isUk ? "Режим:" : "Play Mode:", displayMode));

            string speedUnit = useMiles ? (_isUk ? "миль/год" : "mph") : (_isUk ? "км/год" : "km/h");
            
            // Convert to gallons if UseMiles is true, otherwise keep Liters.
            float fuelVol = useMiles ? trip.TotalFuelConsumedL / 3.78541f : trip.TotalFuelConsumedL;
            string volUnit = useMiles ? (_isUk ? "гал" : "gal") : (_isUk ? "л" : "L");
            
            // If UseMiles is true, calculate gal/100mi. Else L/100km.
            float fuelCons = trip.DistanceKm > 0 ? (useMiles ? (fuelVol / (trip.DistanceKm / 1.60934f)) * 100f : trip.AvgFuelConsumptionLPer100Km) : 0f;
            string consUnit = useMiles ? (_isUk ? "гал/100миль" : "gal/100mi") : (_isUk ? "л/100км" : "L/100km");

            // Supporter tier details
            LogbookDetailPanel.Children.Add(CreateDetailRow(_isUk ? "Дохід:" : "Income:", isSupporter ? $"€{trip.Income:N0}" : "🔒 •••••", !isSupporter));
            LogbookDetailPanel.Children.Add(CreateDetailRow(_isUk ? "Сер. швидкість:" : "Avg Speed:", isSupporter ? $"{trip.AverageSpeedKmh / (useMiles ? 1.60934f : 1f):F0} {speedUnit}" : "🔒 •••••", !isSupporter));
            LogbookDetailPanel.Children.Add(CreateDetailRow(_isUk ? "Макс. швидкість:" : "Max Speed:", isSupporter ? $"{trip.MaxSpeedKmh / (useMiles ? 1.60934f : 1f):F0} {speedUnit}" : "🔒 •••••", !isSupporter));
            LogbookDetailPanel.Children.Add(CreateDetailRow(_isUk ? "Витрачено палива:" : "Fuel Consumed:", isSupporter ? $"{fuelVol:F1} {volUnit}" : "🔒 •••••", !isSupporter));
            LogbookDetailPanel.Children.Add(CreateDetailRow(_isUk ? "Сер. витрата:" : "Avg Consumption:", isSupporter ? $"{fuelCons:F1} {consUnit}" : "🔒 •••••", !isSupporter));
            LogbookDetailPanel.Children.Add(CreateDetailRow(_isUk ? "Пошкодження вантажівки:" : "Truck Damage:", isSupporter ? $"{trip.TruckDamagePercent:F1}%" : "🔒 •••••", !isSupporter));
            LogbookDetailPanel.Children.Add(CreateDetailRow(_isUk ? "Пошкодження причепа:" : "Trailer Damage:", isSupporter ? $"{trip.TrailerDamagePercent:F1}%" : "🔒 •••••", !isSupporter));
            LogbookDetailPanel.Children.Add(CreateDetailRow(_isUk ? "Пошкодження вантажу:" : "Cargo Damage:", isSupporter ? $"{trip.CargoDamagePercent:F1}%" : "🔒 •••••", !isSupporter));
            LogbookDetailPanel.Children.Add(CreateDetailRow(_isUk ? "Вантажівка:" : "Truck:", isSupporter ? $"{trip.TruckBrand} {trip.TruckName}" : "🔒 •••••", !isSupporter));
            LogbookDetailPanel.Children.Add(CreateFinesDetailRow(_isUk ? "Штрафи:" : "Fines:", "🔒 •••••", !isSupporter, trip));

            LogbookExportGrid.Visibility = isSupporter ? Visibility.Visible : Visibility.Collapsed;
        }

        private UIElement CreateDetailRow(string labelText, string valueText, bool isLocked = false)
        {
            var grid = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(175) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var label = new TextBlock
            {
                Text = labelText,
                Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#B0B0B0")),
                FontSize = 13,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(label, 0);
            grid.Children.Add(label);

            var valBlock = new TextBlock
            {
                Text = valueText,
                Foreground = isLocked ? new SolidColorBrush((Color)ColorConverter.ConvertFromString("#8A8F98")) : Brushes.White,
                FontSize = 13,
                FontWeight = isLocked ? FontWeights.Normal : FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center,
                TextWrapping = TextWrapping.Wrap
            };
            Grid.SetColumn(valBlock, 1);
            grid.Children.Add(valBlock);

            return grid;
        }

        private UIElement CreateFinesDetailRow(string labelText, string lockedValue, bool isLocked, TripRecord trip)
        {
            var grid = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(175) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var label = new TextBlock
            {
                Text = labelText,
                Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#B0B0B0")),
                FontSize = 13,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(label, 0);
            grid.Children.Add(label);

            var valPanel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

            var valBlock = new TextBlock
            {
                Text = isLocked ? lockedValue : (trip.FinesTotal.HasValue ? $"€{trip.FinesTotal.Value:N0}" : "-"),
                Foreground = isLocked ? new SolidColorBrush((Color)ColorConverter.ConvertFromString("#8A8F98")) : Brushes.White,
                FontSize = 13,
                FontWeight = isLocked ? FontWeights.Normal : FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center
            };
            valPanel.Children.Add(valBlock);

            if (!isLocked && trip.Fines != null && trip.Fines.Count > 0)
            {
                var btnTemplate = new ControlTemplate(typeof(Button));
                var border = new FrameworkElementFactory(typeof(Border));
                border.SetResourceReference(Border.BackgroundProperty, "HeaderButtonBackgroundBrush");
                border.SetValue(Border.CornerRadiusProperty, new CornerRadius(6));
                border.SetResourceReference(Border.BorderBrushProperty, "CardBorderBrush");
                border.SetValue(Border.BorderThicknessProperty, new Thickness(1));

                var contentPresenter = new FrameworkElementFactory(typeof(ContentPresenter));
                contentPresenter.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
                contentPresenter.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
                border.AppendChild(contentPresenter);
                btnTemplate.VisualTree = border;

                var btn = new Button
                {
                    Content = _isUk ? "Деталі" : "Details",
                    Margin = new Thickness(14, 0, 0, 0),
                    Padding = new Thickness(12, 4, 12, 4),
                    VerticalAlignment = VerticalAlignment.Center,
                    Cursor = Cursors.Hand,
                    Template = btnTemplate
                };
                btn.SetResourceReference(Button.ForegroundProperty, "MainTextBrush");
                btn.Click += (s, e) => ShowFinesWindow(trip.Fines);
                valPanel.Children.Add(btn);
            }

            Grid.SetColumn(valPanel, 1);
            grid.Children.Add(valPanel);

            return grid;
        }

        private string TranslateOffence(string offence)
        {
            if (!_isUk) return offence.Replace("_", " ");

            return offence switch
            {
                "Crash" => "ДТП",
                "Avoid_sleeping" => "Ігнорування сну",
                "Wrong_way" => "Рух зустрічною смугою",
                "Speeding_camera" => "Перевищення швидкості (камера)",
                "No_lights" => "Вимкнені фари",
                "Red_signal" => "Проїзд на червоне світло",
                "Avoid_weighting" => "Ухилення від зважування",
                "Speeding" => "Перевищення швидкості",
                "Illegal_trailer" => "Нелегальний причіп",
                "Avoid_Inspection" => "Ухилення від перевірки",
                "Illegal_Border_Crossing" => "Нелегальний перетин кордону",
                "Hard_Shoulder_Violation" => "Рух узбіччям",
                "Damaged_Vehicle_Usage" => "Експлуатація пошкодженого ТЗ",
                "Generic" => "Інше",
                _ => offence.Replace("_", " ")
            };
        }

        private void ShowFinesWindow(List<TripFine> fines)
        {
            var win = new Window
            {
                Title = _isUk ? "Штрафи" : "Fines",
                Width = 350,
                SizeToContent = SizeToContent.Height,
                WindowStyle = WindowStyle.None,
                AllowsTransparency = true,
                Background = Brushes.Transparent,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Owner = Window.GetWindow(this),
                ShowInTaskbar = false
            };

            var mainBorder = new Border
            {
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(20),
                Margin = new Thickness(15)
            };
            mainBorder.SetResourceReference(Border.BackgroundProperty, "CardBackgroundBrush");
            mainBorder.Effect = new System.Windows.Media.Effects.DropShadowEffect
            {
                Color = Colors.Black,
                BlurRadius = 20,
                Opacity = 0.5,
                Direction = 270,
                ShadowDepth = 4
            };

            var grid = new Grid();
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Title
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // Table Scroll
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Separator & Total
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Button

            var title = new TextBlock
            {
                Text = (_isUk ? "ШТРАФИ" : "FINES").ToUpper(),
                FontWeight = FontWeights.Bold,
                FontSize = 14,
                Margin = new Thickness(0, 0, 0, 15)
            };
            title.SetResourceReference(TextBlock.ForegroundProperty, "MainTextBrush");
            Grid.SetRow(title, 0);
            grid.Children.Add(title);

            var scrollViewer = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                MaxHeight = 350,
                Margin = new Thickness(0, 0, 0, 5)
            };

            var tableGrid = new Grid();
            tableGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            tableGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            for (int i = 0; i < fines.Count; i++)
            {
                tableGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                
                var offenceText = new TextBlock
                {
                    Text = TranslateOffence(fines[i].Offence),
                    FontSize = 13,
                    Margin = new Thickness(0, 0, 15, 6)
                };
                offenceText.SetResourceReference(TextBlock.ForegroundProperty, "MainTextBrush");
                Grid.SetRow(offenceText, i);
                Grid.SetColumn(offenceText, 0);
                tableGrid.Children.Add(offenceText);

                var amountText = new TextBlock
                {
                    Text = $"€{fines[i].Amount:N0}",
                    FontSize = 13,
                    FontWeight = FontWeights.SemiBold,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    Margin = new Thickness(0, 0, 0, 6)
                };
                amountText.SetResourceReference(TextBlock.ForegroundProperty, "MainTextBrush");
                Grid.SetRow(amountText, i);
                Grid.SetColumn(amountText, 1);
                tableGrid.Children.Add(amountText);
            }

            scrollViewer.Content = tableGrid;
            Grid.SetRow(scrollViewer, 1);
            grid.Children.Add(scrollViewer);

            var totalGrid = new Grid { Margin = new Thickness(0, 0, 10, 20) };
            totalGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            totalGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            totalGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            totalGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var separator = new Border { Height = 1, Margin = new Thickness(0, 0, 0, 10) };
            separator.SetResourceReference(Border.BackgroundProperty, "CardBorderBrush");
            Grid.SetRow(separator, 0);
            Grid.SetColumnSpan(separator, 2);
            totalGrid.Children.Add(separator);

            var totalLabel = new TextBlock
            {
                Text = _isUk ? "Всього:" : "Total:",
                FontSize = 13,
                FontWeight = FontWeights.Bold,
                Margin = new Thickness(0, 0, 15, 0)
            };
            totalLabel.SetResourceReference(TextBlock.ForegroundProperty, "MainTextBrush");
            Grid.SetRow(totalLabel, 1);
            Grid.SetColumn(totalLabel, 0);
            totalGrid.Children.Add(totalLabel);

            var totalAmount = new TextBlock
            {
                Text = $"€{fines.Sum(f => f.Amount):N0}",
                FontSize = 13,
                FontWeight = FontWeights.Bold,
                HorizontalAlignment = HorizontalAlignment.Right
            };
            totalAmount.SetResourceReference(TextBlock.ForegroundProperty, "MainTextBrush");
            Grid.SetRow(totalAmount, 1);
            Grid.SetColumn(totalAmount, 1);
            totalGrid.Children.Add(totalAmount);

            Grid.SetRow(totalGrid, 2);
            grid.Children.Add(totalGrid);

            var okBtnTemplate = new ControlTemplate(typeof(Button));
            var okBorder = new FrameworkElementFactory(typeof(Border));
            okBorder.SetResourceReference(Border.BackgroundProperty, "HeaderButtonBackgroundBrush");
            okBorder.SetValue(Border.CornerRadiusProperty, new CornerRadius(6));
            okBorder.SetResourceReference(Border.BorderBrushProperty, "CardBorderBrush");
            okBorder.SetValue(Border.BorderThicknessProperty, new Thickness(1));

            var okContent = new FrameworkElementFactory(typeof(ContentPresenter));
            okContent.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            okContent.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            okBorder.AppendChild(okContent);
            okBtnTemplate.VisualTree = okBorder;

            var btnOk = new Button
            {
                Content = "OK",
                Width = 80,
                Height = 30,
                Cursor = Cursors.Hand,
                HorizontalAlignment = HorizontalAlignment.Right,
                Template = okBtnTemplate
            };
            btnOk.SetResourceReference(Button.ForegroundProperty, "MainTextBrush");
            btnOk.Click += (s, e) => win.Close();
            
            Grid.SetRow(btnOk, 3);
            grid.Children.Add(btnOk);

            mainBorder.Child = grid;
            win.Content = mainBorder;

            win.MouseLeftButtonDown += (s, e) => win.DragMove();

            win.ShowDialog();
        }


        private void BtnLogbookBack_Click(object sender, RoutedEventArgs e)
        {
            LogbookDetailView.Visibility = Visibility.Collapsed;
            LogbookListView.Visibility = Visibility.Visible;
        }

        private void BtnExportCsv_Click(object sender, RoutedEventArgs e)
        {
            var sfd = new SaveFileDialog
            {
                Filter = "CSV files (*.csv)|*.csv|All files (*.*)|*.*",
                FileName = $"TripLogbook_Export_{DateTime.Now:yyyyMMdd}.csv",
                Title = _isUk ? "Експорт в CSV" : "Export to CSV"
            };

            if (sfd.ShowDialog() == true)
            {
                try
                {
                    TripLogbookService.Instance.ExportToCsv(_currentTrips, sfd.FileName);
                    CustomMessageBox.Show(this, _isUk ? "Дані успішно експортовано." : "Data exported successfully.", _isUk ? "Експорт" : "Export", "OK", "");
                }
                catch (Exception ex)
                {
                    CustomMessageBox.Show(this, _isUk ? $"Помилка експорту: {ex.Message}" : $"Export error: {ex.Message}", _isUk ? "Помилка" : "Error", "OK", "");
                }
            }
        }

        private void BtnExportJson_Click(object sender, RoutedEventArgs e)
        {
            var sfd = new SaveFileDialog
            {
                Filter = "JSON files (*.json)|*.json|All files (*.*)|*.*",
                FileName = $"TripLogbook_Export_{DateTime.Now:yyyyMMdd}.json",
                Title = _isUk ? "Експорт в JSON" : "Export to JSON"
            };

            if (sfd.ShowDialog() == true)
            {
                try
                {
                    TripLogbookService.Instance.ExportToJson(_currentTrips, sfd.FileName);
                    CustomMessageBox.Show(this, _isUk ? "Дані успішно експортовано." : "Data exported successfully.", _isUk ? "Експорт" : "Export", "OK", "");
                }
                catch (Exception ex)
                {
                    CustomMessageBox.Show(this, _isUk ? $"Помилка експорту: {ex.Message}" : $"Export error: {ex.Message}", _isUk ? "Помилка" : "Error", "OK", "");
                }
            }
        }
    }
}
