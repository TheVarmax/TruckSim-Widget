using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Net.Http;
using System.Threading.Tasks;

namespace ETSOverlay
{
    internal enum SpeedLimiterAccessDisplay { Available, NotActivated, Expired, Unconfirmed, NotIncluded }

    public class LicenseManager
    {
        public static LicenseManager Instance { get; } = new LicenseManager();

        private readonly TruckSimCloudClient _client = new TruckSimCloudClient();
        private readonly ConcurrentDictionary<string, byte> _features = new ConcurrentDictionary<string, byte>(StringComparer.OrdinalIgnoreCase);

        private bool _hasCurrentSpeedLimiterFeatureSnapshot;
        private string _deviceToken = string.Empty;
        private bool _clearedDuringSession;
        public string DeviceToken => _deviceToken;
        public bool HasValidToken => !string.IsNullOrEmpty(_deviceToken);
        public string HardwareHash { get; private set; } = string.Empty;
        public string CurrentPlan { get; private set; } = string.Empty;
        public string Source { get; private set; } = string.Empty;
        public string Status { get; private set; } = "inactive";
        public DateTime LastValidationTime { get; private set; }
        public DateTime? ExpiresAt { get; private set; }
        public bool HasValidatedThisSession { get; private set; } = false;
        public bool LastValidationFailed { get; private set; } = false;

        public event Action? OnLicenseChanged;

        internal LicenseManager() { }

        private readonly object _activationCommitGate = new();
        private int _manualActivationOperations;
        private bool _browserActivationInFlight;
        private long _licenseActionGeneration;

        private async Task<T> DoManualLicenseActionAsync<T>(Func<Task<T>> operation)
        {
            lock (_activationCommitGate)
            {
                _manualActivationOperations++;
                _licenseActionGeneration++;
            }
            try { return await operation(); }
            finally
            {
                lock (_activationCommitGate) _manualActivationOperations--;
            }
        }

        internal async Task<string?> ActivateFromBrowserAsync(
            Func<System.Threading.CancellationToken, Task<DesktopActivationGrant>> authorize,
            Func<string, System.Threading.CancellationToken, Task<DesktopActivationExchange>> exchange,
            System.Threading.CancellationToken cancellationToken,
            Func<string, bool>? persist = null,
            CheckoutActivationSelection? checkout = null, bool replaceExisting = false)
        {
            long generation;
            string previous;
            lock (_activationCommitGate)
            {
                if (checkout == null && HasConfirmedCurrentDeviceLicense(DateTime.UtcNow)) return "license_already_active";
                if (checkout != null && HasValidToken != replaceExisting) return "license_changed";
                if (_browserActivationInFlight || _manualActivationOperations != 0) return "activation_busy";
                _browserActivationInFlight = true;
                generation = _licenseActionGeneration;
                previous = _deviceToken;
            }
            try
            {
                var login = await authorize(cancellationToken);
                if (!login.Success) return login.Error ?? "verification_failed";
                cancellationToken.ThrowIfCancellationRequested();
                lock (_activationCommitGate)
                {
                    if (!IsCurrentBrowserAttempt(generation, previous)) return "license_changed";
                    if (checkout == null && HasConfirmedCurrentDeviceLicense(DateTime.UtcNow)) return "license_already_active";
                    if (checkout != null && HasValidToken != replaceExisting) return "license_changed";
                }

                var exchanged = await exchange(login.Token!, cancellationToken);
                if (!exchanged.CanStore || (checkout != null && !exchanged.ConfirmsCheckout(replaceExisting)))
                    return exchanged.Error ?? "exchange_failed";
                cancellationToken.ThrowIfCancellationRequested();
                lock (_activationCommitGate)
                {
                    if (!IsCurrentBrowserAttempt(generation, previous)) return "license_changed";
                    var newToken = exchanged.Response!.DeviceToken!;
                    if (!(persist ?? DeviceTokenStorage.TryPersistBrowserActivationToken)(newToken))
                        return "storage_failed";
                    _clearedDuringSession = false;
                    _deviceToken = newToken;
                    _licenseActionGeneration++;
                    HasValidatedThisSession = true;
                    LastValidationFailed = false;
                }
                UpdateStateFromResponse(exchanged.Response!);
                ClientPresenceService.Instance.TriggerImmediateSync();
                return null;
            }
            catch (OperationCanceledException) { return "cancelled"; }
            finally
            {
                lock (_activationCommitGate) _browserActivationInFlight = false;
            }
        }

        private bool IsCurrentBrowserAttempt(long generation, string previous) =>
            _manualActivationOperations == 0 && generation == _licenseActionGeneration &&
            string.Equals(previous, _deviceToken, StringComparison.Ordinal);


        public void LoadDeviceToken()
        {
            if (!_clearedDuringSession) _deviceToken = DeviceTokenStorage.LoadToken();
        }

        private static void LogMessage(string message)
        {
            try
            {
                if (System.Windows.Application.Current?.MainWindow is MainWindow main)
                {
                    main.Dispatcher.Invoke(() => main.WriteLog(message));
                }
                else
                {
                    System.Diagnostics.Trace.WriteLine(message);
                    Console.Error.WriteLine(message);
                }
            }
            catch
            {
                System.Diagnostics.Trace.WriteLine(message);
            }
        }

        public void Initialize(string hardwareHash, List<string>? cachedFeatures, DateTime lastValidationTime, string plan, string source, string status, DateTime? expiresAt = null)
        {
            LoadDeviceToken();
            _hasCurrentSpeedLimiterFeatureSnapshot = false;

            // Generate device ID if not present
            if (string.IsNullOrWhiteSpace(hardwareHash))
            {
                try
                {
                    using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Cryptography");
                    var guid = key?.GetValue("MachineGuid")?.ToString();
                    HardwareHash = !string.IsNullOrWhiteSpace(guid) ? guid : Guid.NewGuid().ToString();
                }
                catch
                {
                    HardwareHash = Guid.NewGuid().ToString();
                }
            }
            else
            {
                HardwareHash = hardwareHash;
            }

            if (!HasValidToken)
            {
                LogMessage("[LICENSE] Initialize: No device token found. License is set to inactive.");
                LastValidationTime = DateTime.MinValue;
                CurrentPlan = "";
                Source = "";
                Status = "inactive";
                ExpiresAt = null;
                _features.Clear();
            }
            else
            {
                LastValidationTime = lastValidationTime;
                CurrentPlan = plan ?? "";
                Source = source ?? "";
                Status = string.IsNullOrWhiteSpace(status) ? "active" : status;
                ExpiresAt = expiresAt;

                _features.Clear();
                if (cachedFeatures != null)
                {
                    foreach (var f in cachedFeatures)
                    {
                        _features.TryAdd(f, 0);
                    }
                }
            }
        }

        // Presentation/admission only: a valid cached activation doesn't need a new OAuth attempt.
        // A transient connectivity failure on its own does not invalidate that confirmed license.
        internal bool HasConfirmedCurrentDeviceLicense(DateTime utcNow) =>
            HasValidToken && LastValidationTime != DateTime.MinValue &&
            string.Equals(Status, "active", StringComparison.Ordinal) &&
            (!ExpiresAt.HasValue || ExpiresAt.Value.ToUniversalTime() > utcNow);

        internal bool CanUseSpeedLimiter => IncludesSpeedLimiter(CurrentPlan) && HasEntitlement("speed_limiter");

        // Presentation only. CanUseSpeedLimiter remains the authorization decision.
        internal SpeedLimiterAccessDisplay GetSpeedLimiterAccessDisplay() =>
            DescribeSpeedLimiterAccess(CanUseSpeedLimiter, HasValidToken, Status, ExpiresAt,
                _hasCurrentSpeedLimiterFeatureSnapshot, LastValidationFailed, DateTime.UtcNow);

        internal static SpeedLimiterAccessDisplay DescribeSpeedLimiterAccess(bool canUse,
            bool hasToken, string? status, DateTime? expiresAt, bool hasCurrentFeatureSnapshot,
            bool lastValidationFailed, DateTime utcNow)
        {
            // Existing access, including entitlement confirmed earlier and usable offline.
            if (canUse) return SpeedLimiterAccessDisplay.Available;
            if (!hasToken) return SpeedLimiterAccessDisplay.NotActivated;
            if (string.Equals(status, "expired", StringComparison.OrdinalIgnoreCase) ||
                (expiresAt.HasValue && expiresAt.Value.ToUniversalTime() <= utcNow))
                return SpeedLimiterAccessDisplay.Expired;

            // A cache or missing features from the server isn't proof that the license excludes it.
            if (lastValidationFailed || !hasCurrentFeatureSnapshot ||
                !string.Equals(status, "active", StringComparison.Ordinal))
                return SpeedLimiterAccessDisplay.Unconfirmed;

            return SpeedLimiterAccessDisplay.NotIncluded;
        }

        internal static bool IncludesSpeedLimiter(string? plan) =>
            string.Equals(plan, "supporter", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(plan, "tester", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(plan, "developer", StringComparison.OrdinalIgnoreCase);

        public bool HasFeature(string feature)
        {
            return _features.ContainsKey(feature);
        }

        /// <summary>
        /// True when the feature may be used right now: the licence is active, belongs to this
        /// device (token present), was confirmed by the server at least once, has not expired and
        /// lists the feature. Without a network this holds only for such a confirmed licence;
        /// a licence that was never confirmed or has run out gives no right.
        /// </summary>
        public bool HasEntitlement(string feature)
        {
            return IsEntitled(Status, HasValidToken, LastValidationTime, ExpiresAt, _features.ContainsKey(feature), DateTime.UtcNow);
        }

        internal static bool IsEntitled(string? status, bool hasToken, DateTime lastValidation, DateTime? expiresAt, bool hasFeature, DateTime utcNow)
        {
            if (!hasFeature || !hasToken) return false;
            if (!string.Equals(status, "active", StringComparison.Ordinal)) return false;
            if (lastValidation == DateTime.MinValue) return false;
            if (expiresAt.HasValue && expiresAt.Value.ToUniversalTime() <= utcNow) return false;
            return true;
        }

        public List<string> GetFeaturesList()
        {
            return new List<string>(_features.Keys);
        }

        public Task<(bool success, string message)> ActivateAsync(string key, string appVersion) =>
            DoManualLicenseActionAsync(() => ActivateWithKeyAsync(key, appVersion));

        private async Task<(bool success, string message)> ActivateWithKeyAsync(string key, string appVersion)
        {
            try
            {
                var request = new LicenseActivationRequest
                {
                    LicenseKey = key,
                    HardwareHash = HardwareHash,
                    DeviceName = Environment.MachineName,
                    AppVersion = appVersion
                };

                var response = await _client.ActivateAsync(request);
                
                if (response != null && response.Success && response.License != null)
                {
                    HasValidatedThisSession = true;
                    LastValidationFailed = false;
                    
                    _deviceToken = response.DeviceToken ?? string.Empty;
                    if (!string.IsNullOrEmpty(_deviceToken))
                    {
                        _clearedDuringSession = false;
                        DeviceTokenStorage.SaveToken(_deviceToken);
                    }
                    
                    UpdateStateFromResponse(response);
                    ClientPresenceService.Instance.TriggerImmediateSync();
                    return (true, "Activated successfully.");
                }
                
                HasValidatedThisSession = true;
                LastValidationFailed = false;
                
                return (false, response?.Message ?? "Failed to activate. Please check your key.");
            }
            catch (Exception ex)
            {
                System.Diagnostics.Trace.WriteLine($"[LICENSE] Activation request failed: {ex.GetType().Name}");
                LastValidationFailed = true;
                return (false, "Unable to contact the license server. Please try again later.");
            }
        }

        private readonly System.Threading.SemaphoreSlim _validateGate = new(1,1);
        public async Task ValidateLicenseAsync(string appVersion,string? expectedBinding = null)
        {
            await _validateGate.WaitAsync();
            try { if (expectedBinding == null || string.Equals(expectedBinding,DeviceToken,StringComparison.Ordinal)) await ValidateCurrentBindingAsync(appVersion); } finally { _validateGate.Release(); }
        }

        private async Task ValidateCurrentBindingAsync(string appVersion)
        {
            if (!HasValidToken)
            {
                LoadDeviceToken();
            }
            if (!HasValidToken)
            {
                if (Status != "inactive" || !string.IsNullOrEmpty(CurrentPlan))
                {
                    LogMessage("[LICENSE] Validation check skipped: missing device token. Deactivating local license state.");
                    ClearLicenseState();
                }
                return;
            }

            var checkingBinding = DeviceToken;
            try
            {
                var request = new LicenseCheckRequest
                {
                    DeviceToken = DeviceToken,
                    HardwareHash = HardwareHash,
                    AppVersion = appVersion
                };

                var response = await _client.CheckAsync(request);

                // A response for a previous device token cannot clear or overwrite a newly activated license.
                if (!string.Equals(request.DeviceToken, _deviceToken, StringComparison.Ordinal)) return;
                if (response != null)
                {
                    HasValidatedThisSession = true;
                    LastValidationFailed = false;
                    if (response.Success && response.License != null)
                    {
                        UpdateStateFromResponse(response);
                        ClientPresenceService.Instance.TriggerImmediateSync();
                    }
                    else
                    {
                        // Explicitly reported invalid by server
                        // Server response text is untrusted diagnostic data and must not be able to echo credentials.
                        LogMessage("[LICENSE] Server rejected license check. Deactivating.");
                        ClearLicenseState();
                    }
                }
            }
            catch (HttpRequestException ex)
            {
                if(checkingBinding != DeviceToken) return;
                LastValidationFailed = true;
                LogMessage($"[LICENSE] Validation HTTP error (offline mode): {ex.GetType().Name}");
            }
            catch (Exception ex)
            {
                if(checkingBinding != DeviceToken) return;
                LastValidationFailed = true;
                LogMessage($"[LICENSE] Validation error: {ex.GetType().Name}");
            }
        }

        public Task<(bool success, string message)> DeactivateAsync() =>
            DoManualLicenseActionAsync(DeactivateCoreAsync);

        private async Task<(bool success, string message)> DeactivateCoreAsync()
        {
            if (!HasValidToken)
            {
                LogMessage("[LICENSE] Deactivate: No valid device token. Resetting local license state.");
                ClearLicenseState();
                return (true, "License state reset.");
            }

            try
            {
                var request = new LicenseDeactivationRequest
                {
                    DeviceToken = DeviceToken,
                    HardwareHash = HardwareHash
                };

                var response = await _client.DeactivateAsync(request);

                if (response != null && response.Success)
                {
                    ClearLicenseState();
                    return (true, "Deactivated successfully.");
                }

                // If server explicitly said token is invalid, also clear local state
                ClearLicenseState();
                return (true, response?.Message ?? "Deactivated locally.");
            }
            catch (Exception ex)
            {
                System.Diagnostics.Trace.WriteLine($"[LICENSE] Deactivation request failed: {ex.GetType().Name}");
                ClearLicenseState();
                return (true, "Deactivated locally (server unreachable).");
            }
        }

        public async Task<(bool success, string message, string url)> CreatePortalSessionAsync()
        {
            if (!HasValidToken) return (false, "Not authenticated", "");

            try
            {
                var request = new PortalSessionRequest
                {
                    DeviceToken = DeviceToken
                };

                var response = await _client.CreatePortalSessionAsync(request);

                if (response != null && response.Success && !string.IsNullOrEmpty(response.Url))
                {
                    return (true, "", response.Url);
                }

                return (false, response?.Message ?? "Failed to create portal session.", "");
            }
            catch (Exception)
            {
                return (false, "Unable to contact the license server. Please try again later.", "");
            }
        }

        public event Action<List<string>, bool>? OnFeaturesValidated;

        private void UpdateStateFromResponse(LicenseResponse response)
        {
            Status = response.License?.Status ?? "active";
            CurrentPlan = response.License?.Plan ?? "";
            Source = response.License?.Source ?? "";
            ExpiresAt = response.License?.ExpiresAt;
            LastValidationTime = DateTime.Now;
            _hasCurrentSpeedLimiterFeatureSnapshot = string.Equals(response.License?.Status, "active", StringComparison.Ordinal) && response.Features != null;

            _features.Clear();
            if (response.Features != null)
            {
                foreach (var f in response.Features)
                {
                    _features.TryAdd(f, 0);
                }
            }

            OnFeaturesValidated?.Invoke(GetFeaturesList(), HasFeature("cloud_sync"));
            OnLicenseChanged?.Invoke();
        }

        public void ClearLicenseState()
        {
            LogMessage("[LICENSE] Deactivating license and clearing local credentials.");
            lock (_activationCommitGate)
            {
                _licenseActionGeneration++;
                _deviceToken = string.Empty;
                _clearedDuringSession = true;
            }
            _hasCurrentSpeedLimiterFeatureSnapshot = false;
            DeviceTokenStorage.DeleteToken();
            CurrentPlan = string.Empty;
            Source = string.Empty;
            Status = "inactive";
            ExpiresAt = null;
            _features.Clear();
            OnFeaturesValidated?.Invoke(new List<string>(), false);
            OnLicenseChanged?.Invoke();
        }
    }
}
