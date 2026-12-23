using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using SCSSdkClient;
using SCSSdkClient.Object;

namespace ETSOverlay
{
    [AttributeUsage(AttributeTargets.Property)]
    public class CloudSyncIgnoreAttribute : Attribute { }

    public partial class MainWindow : Window
    {
        private enum GameType
        {
            Unknown,
            Ets,
            Ats
        }

        // Auto-update constants
        // GitHub URL (using /releases to include pre-releases/betas)
        private const string GitHubApiUrl = "https://api.github.com/repos/TheVarmax/TruckSim-Widget/releases";
        private const string DonateUrl = "https://trucksim.uk/donate";
        private const string SupportEmail = "support@trucksim.uk";
        public bool _isCheckingUpdate = false;
        private static readonly HttpClient _sharedHttpClient = CreateSharedHttpClient();
        private static HttpClient CreateSharedHttpClient()
        {
            var client = new HttpClient();
            client.DefaultRequestHeaders.UserAgent.ParseAdd("TruckSimWidget");
            client.Timeout = TimeSpan.FromSeconds(15);
            return client;
        }

        private bool locked = false;
        private DispatcherTimer? tbTimer;
        private string logFilePath = Path.Combine(DevInstance.LocalAppData, @"TrucksBook\log.txt");
        private string deliveriesFolderPath = Path.Combine(DevInstance.LocalAppData, @"TrucksBook\deliveries");
        private string deliveredFolderPath = Path.Combine(DevInstance.LocalAppData, @"TrucksBook\delivered");
        private string stateFilePath;
        private string appLogFilePath; // Наш новый файл логов

        private SCSSdkTelemetry? telemetry;

        private bool isRace = false;
        private bool isDelivering = false;
        private bool isGameOnline = false;
        private bool isPaused = false;
        private bool isProfileLoaded = false;
        private bool isEtsRunning = false;
        private bool isAtsRunning = false;
        private int maxSpeedKmh = 0;
        private bool _hasEnteredCabin = false; // Флаг: сел ли игрок в кабину в текущей сессии игры (мир загружен и активен)

        private float lastPlannedDistance = 0;
        // Distance driven with the cargo, kilometres. Shown in the game's unit through jobDrivenDistance.
        private double _jobDrivenKm = 0;
        private float jobDrivenDistance
        {
            get => (float)DeliveryUnits.KmToDisplay(_jobDrivenKm, UseMiles);
            set => _jobDrivenKm = value <= 0 ? 0 : (UseMiles ? value / DeliveryUnits.KmToMiles : value);
        }
        private float _lastTickOdometer = -1; // Предыдущее значение одометра для дельты
        private OdometerAccumulator _odo = new();
        private RouteTotalEstimator _routeTotal = new();
        // Identity of the delivery in the current telemetry
        private string _pendingNewJobKey = "";
        private int _pendingNewJobTicks = 0;
        private string _lastIdentityDiag = "";
        private DeliveryFingerprint? _currentFingerprint;
        // True once this telemetry session has shown the tracked delivery as active.
        private bool _sessionJobConfirmed = false;
        // A cancel event of the game waits here until it is clear whose it is.
        private CancelEventReview _cancelReview = new();
        // Delivered / paused / resumed, read from the job flags of the telemetry plugin.
        private JobEventTracker _jobEvents = new();
        // Distance of the tracked delivery as odometer stretches (rolled back with a loaded save).
        private OdometerLedger _kmLedger = new();
        // Record the ledger belongs to ("" = none loaded).
        private string _kmLedgerRecordId = "";
        // The tracked order is paused in the game (kept in its record across restarts).
        private bool _orderPaused = false;
        // An earlier save was loaded during the tracked delivery (kept in its record).
        private bool _deliveryRolledBack = false;
        private bool _pendingOrderPaused = false;
        private bool _pendingOrderResumed = false;
        private int _pendingTripRetryTicks = 0;
        // Tests replace the logbook so they never write to the user's trips.
        internal TripLogbookService? _tripLogbookOverride;
        internal TripLogbookService TripLog => _tripLogbookOverride ?? TripLogbookService.Instance;
        // Last reading, to notice a loaded save, a teleport or a ferry
        private double _lastPosX = double.NaN;
        private double _lastPosZ = double.NaN;
        private long _lastPosSampleMs = 0;
        private float _lastSeenOdometer = -1;
        private uint _lastGameTimeMinutes = 0;
        private const int NewJobConfirmTicks = 3;
        private bool _cargoWasLoaded = false; // Флаг, чтобы засекать одометр именно в момент сцепки
        private bool _trailerWasAttachedBeforeLoading = false; // Был ли прицеплен свой прицеп до загрузки груза
        private bool _isTrailerAttached = false; // Подцеплен ли прицеп в данный момент

        // Trip Logbook tracking
        private DateTime _tripStartTimeUtc;
        private float _tripStartFuel;
        private float _tripLastFuel;
        private float _tripTotalFuelConsumed;
        private double _tripSpeedSumKmh;
        private int _tripSpeedSamples;
        private string _tripOrigin = "";
        private string _tripDestination = "";
        private string _tripCargoName = "";
        private ulong _tripIncome;
        private long _tripFinesTotal = 0;
        private List<TripFine> _tripFines = new();
        private bool _pendingDeliveryData = false;
        private bool _pendingFineData = false;
        private string _tripTruckBrand = "";
        private string _tripTruckName = "";
        private float _tripPlannedDistKm;
        private bool _tripTrackingActive = false;
        private float _tripTruckDamage;
        private float _tripTrailerDamage;
        private float _tripCargoDamage;
        private float _tripMaxSpeedKmh = 0f;
        private string _tripPlayMode = "";
        private int _navZeroTicks = 0; // Для отслеживания сброса GPS-маршрута
        private int _navPositiveTicks = 0; // Для отслеживания возврата GPS-маршрута
        private int _onJobFalseTicks = 0; // Для отслеживания сброса OnJob
        private float _lastValidNavDist = 0; // Для отслеживания внезапного обрыва маршрута
        private float _lastNavDistWithTrailer = -1f; // Расстояние до финиша пока прицеп прицеплен
        private bool _forceProfileUnloaded = false; // Жестко глушим телеметрию, если вышли из профиля
        private readonly DeliveryActiveTimer _deliveryTimer = new();
        private DateTime _lastJobStateAutoSaveUtc = DateTime.MinValue;
        private static readonly object _logLock = new();
        private string? _currentGameVersion = null;
        private bool _wasGameRunning = false;
        private int _lastDeliveredLogIndex = -1; // Для предотвращения спама DELIVERED из логов
        private HashSet<string> _cancelledJobs = new(); // Хранит отменённые заказы, чтобы багнутый кэш SDK не воскрешал их после рестарта виджета
        private string _lastJobIdEts = ""; // Железобетонный идентификатор заказа (ETS)
        private string _lastJobIdAts = ""; // Железобетонный идентификатор заказа (ATS)
        private string _currentTelemetryJobId = "";
        private string _lastTelemetryJobId = "";
        private string _tbJobIdEts = "";
        private string _tbJobIdAts = "";
        private Dictionary<string, JobState> _jobStates = new();

        private bool _tbLogSaysActive = false;
        private DateTime _lastDeliveredTimestamp = DateTime.Now;
        private string _lastDeliveredJobIdEts = "";
        private string _lastDeliveredJobIdAts = "";
        private DateTime _deliveredIndicatorUntil = DateTime.MinValue;
        private DateTime _deliveredFromLogUntil = DateTime.MinValue;

        // Трекинг фантомных данных от игры (когда телеметрия не сбросила старый заказ)
        private bool _lastTbSaysNoJob = false;
        private bool _tbSaysNoJob = false;

        private bool _triggerGhostSnapshot = false;
        private int _cargoLoadedTicks = 0;
        private float _ghostDistance = -1f;
        private string _ghostDestination = ""; // Для защиты, если километраж совпадет
        private bool _isGhostData = false;

        private DateTime lastTelemetryUpdate = DateTime.Now;
        private bool _isManualMinimize = false;
        private long _lastLogFileSize = -1;
        private DateTime _lastLogFileModified = DateTime.MinValue;
        private string[]? _cachedLogLines = null;

        // Состояния для сверки
        private bool _telHasActiveJob = false;
        private bool _telHasJobInfo = false;
        private bool _tbHasActiveJob = false;
        private bool _isTbRunning = false;
        private bool _isRecordingBroken = false;
        private bool _awaitingTbResponse = false;
        private bool _awaitingTbUpload = false;
        public int SpeedWarningEts { get => _speedWarningEts; set { _speedWarningEts = Math.Max(0, value); ApplySpeedWarningColor(); } }
        private int _speedWarningEts = 0;
        private SpeedAssistContext _speedContext;
        private volatile IReadOnlySet<string> _passengerVehicles = new HashSet<string>();
        public bool SpeedWarningAuto { get; private set; } = true;
        public bool SpeedLimiterAuto { get; private set; } = true;

        public void SetSpeedAuto(bool warning, bool limiter)
        {
            SpeedWarningAuto = warning;
            SpeedLimiterAuto = limiter;
            ApplySpeedWarningColor();
            if (!_speedContext.Allows(limiter)) SpeedLimiterService.Instance.ReleaseBrake();
        }
        
        public int SpeedWarningAts { get => _speedWarningAts; set { _speedWarningAts = Math.Max(0, value); ApplySpeedWarningColor(); } }
        private int _speedWarningAts = 0;

        private const float KmToMiles = 0.621371f;
        private GameType _currentGame = GameType.Unknown;
        private bool _awaitingTelemetryJob = true;
        private bool _needsLocationCheck = true;

        // Рассинхрон
        private int _desyncSeconds = 0;
        private int _desyncGracePeriod = 0;
        private bool _isDesync = false;

        private string _uiMode = "full";
        public string GetUiMode() => _uiMode;
        private bool _showDistance = true;
        private bool _showRoute = true;
        private bool _showBottomInfo = true;
        
        private bool _hudShowCurrentSpeed = true;
        private bool _hudShowMaxSpeed = true;
        private bool _hudShowDeliveryType = true;
        private bool _autoHideEnabled = false;
        private DispatcherTimer? _idleTimer;
        private bool _isIdle = false;
        private const int IdleDelaySeconds = 3;
        private const double IdleOpacity = 0.25;
        private int _autoHideQuietMs = 0;
        private const int AutoHideTickMs = 250;
        private bool _mainBorderHovered = false;
        private bool _startupComplete = false;

        private enum HealthStatus { Neutral, Healthy, Warning, Error }
        private HealthStatus _currentHealth = HealthStatus.Neutral;
        private double windowOpacity = 0.85;
        private bool isSplitOpacityEnabled = false;
        private double backgroundOpacity = 0.85;
        private double textOpacity = 1.0;
        private string uiLanguage = "en";
        // City translations: English -> Dictionary<langCode, translatedName>
        private readonly Dictionary<string, Dictionary<string, string>> _ets2CityTranslations = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, Dictionary<string, string>> _atsCityTranslations = new(StringComparer.OrdinalIgnoreCase);

        public string LastCityExtraction { get; set; } = "Unknown";


        // Settings window
        private SettingsWindow? _settingsWindow;
        private double _savedSettingsLeft = double.NaN;
        private double _savedSettingsTop = double.NaN;
        // Positions the user chose (window coordinates). They change only when the user drags a
        // window or uses a HUD position command; showing, restoring from the tray and corrections
        // for a missing monitor never overwrite them.
        private double _savedMainLeft = double.NaN;
        private double _savedMainTop = double.NaN;
        private double _savedHudLeft = double.NaN;
        private double _savedHudTop = double.NaN;
        private double _savedHudCenterLeft = double.NaN;
        // The window is somewhere else than its saved position for now (the saved one is not
        // on any connected monitor). The saved position is kept for the next start.
        private bool _mainPlacedTemporarily;
        private bool _hudPlacedTemporarily;

        // UI Scale
        private const double BASE_SCALE = 1.15; // default "100%" is 15% larger than design
        private int _uiScale = 100; // user-selected scale percentage

        // Appearance Saved State (Premium features keep their value even if unsubscribed)
        public string SavedTheme { get; private set; } = "classic";
        public string SavedAccent { get; private set; } = "teal";
        public string SavedCardStyle { get; private set; } = "standard";
        public string SavedAccentMode { get; private set; } = "standard";
        public Dictionary<string, string> SavedCustomAccents { get; set; } = new();
        public bool SkipBetaUpdates { get; set; } = false;
        public string? LatestReleaseUrl { get; set; } = null;
        public string? LatestReleaseName { get; set; } = null;
        public string? LatestReleaseBody { get; set; } = null;


        // Appearance Active State (What is actually rendered, downgraded if necessary)
        public string ActiveTheme { get; private set; } = "classic";
        public string ActiveAccent { get; private set; } = "teal";
        public string ActiveCardStyle { get; private set; } = "standard";
        public string ActiveAccentMode { get; private set; } = "standard";
        public Dictionary<string, string> ActiveCustomAccents { get; private set; } = new();

        private bool _headerOverlayVisible = false;
        private bool _overlayHover = false;
        private HeaderOverlayWindow? _headerOverlay;
        private HudWindow? _hudWindow;
        private System.Windows.Threading.DispatcherTimer? _hudSyncTimer;
        private bool _wasSettingsVisibleBeforeMinimize = false;
        private DispatcherTimer? _overlayHideTimer;
        private DispatcherTimer? _licenseCheckTimer;
        private LicenseEventWatcher? _licenseEvents;
        private void SyncLicenseEvents() => _licenseEvents?.SetCredentials(LicenseManager.Instance.DeviceToken,LicenseManager.Instance.HardwareHash);
        private bool _isHiddenByHud = false;
        private bool _skipStartupAnimation = false;
        private bool _updateSuccessHandled = false;

        // Cloud Sync
        public bool CloudSyncEnabled { get; private set; } = false;
        public int? CloudSyncRevision { get; set; } = null;
        public DateTime? CloudSyncUpdatedAt { get; set; } = null;
        public DateTime? LastCloudSyncAttempt { get; set; } = null;
        public string CloudSyncStatus { get; set; } = "";
        // Hash of the synced settings last stored in the cloud (uploaded or downloaded).
        // Empty until the first upload: then the first launch uploads once.
        private string _cloudSyncUploadedHash = "";
        
        public CloudSyncService SyncService { get; private set; }
        private DispatcherTimer _cloudSyncDebounceTimer;

        public class TripState
        {
            public DateTime StartTimeUtc { get; set; }
            public float StartFuel { get; set; }
            public float LastFuel { get; set; }
            public float TotalFuelConsumed { get; set; }
            public double SpeedSumKmh { get; set; }
            public int SpeedSamples { get; set; }
            public string Origin { get; set; } = "";
            public string Destination { get; set; } = "";
            public string CargoName { get; set; } = "";
            public ulong Income { get; set; }
            public long FinesTotal { get; set; }
            public List<TripFine> Fines { get; set; } = new();
            public string TruckBrand { get; set; } = "";
            public string TruckName { get; set; } = "";
            public float PlannedDistKm { get; set; }
            public bool TrackingActive { get; set; }
            public float TruckDamage { get; set; }
            public float TrailerDamage { get; set; }
            public float CargoDamage { get; set; }
            public float MaxSpeedKmh { get; set; }
            public string PlayMode { get; set; } = "";
            public long ActiveDurationTicks { get; set; }
        }

        internal class JobState : IDeliveryRecord
        {
            public const int CurrentSchema = 2;

            /// <summary>0/1: written by older versions (DrivenDistance in the game's unit). 2: kilometre fields below are valid.</summary>
            public int SchemaVersion { get; set; }
            public string TelemetryId { get; set; } = "";
            /// <summary>Driven distance in the game's unit (km for ETS2, miles for ATS). Kept for older versions.</summary>
            public float DrivenDistance { get; set; }
            /// <summary>Distance driven with the cargo, km.</summary>
            public double DrivenKm { get; set; }
            /// <summary>Job distance as first reported by the game, km.</summary>
            public double PlannedKm { get; set; }
            /// <summary>Last trustworthy total route estimate, km (0: none yet).</summary>
            public double LastTotalKm { get; set; }
            /// <summary>Last trustworthy GPS remainder, km.</summary>
            public double LastNavRemainingKm { get; set; }
            /// <summary>Other confirmed ids of the same delivery (TrucksBook id, legacy key, fingerprint key).</summary>
            public List<string> Aliases { get; set; } = new();
            public DeliveryFingerprint? Fingerprint { get; set; }
            public DateTime LastUpdatedUtc { get; set; }

            [JsonIgnore] public string RecordId => TelemetryId;
            [JsonIgnore] public IList<string> RecordAliases => Aliases ??= new List<string>();
            [JsonIgnore] public DeliveryFingerprint? RecordFingerprint => Fingerprint;
            [JsonIgnore] public string LegacyOrigin => TripData?.Origin ?? "";
            [JsonIgnore] public string LegacyDestination => TripData?.Destination ?? "";
            [JsonIgnore] public bool HasProgress => CargoWasLoaded || DrivenKm > 0 || DrivenDistance > 0;
            [JsonIgnore] public DateTime RecordUpdatedUtc => LastUpdatedUtc;

            /// <summary>TrucksBook ids confirmed for this delivery (normally one).</summary>
            public List<string> TrucksBookIds { get; set; } = new();
            /// <summary>
            /// The delivery was handed in but its trip is not in the logbook yet (the write failed).
            /// The snapshot is kept until the trip is saved.
            /// </summary>
            public TripRecord? PendingTrip { get; set; }

            [JsonIgnore]
            public IList<string> RecordTrucksBookIds
            {
                get
                {
                    TrucksBookIds ??= new List<string>();
                    // Older versions used the TrucksBook id (digits only) as the record key.
                    if (TrucksBookIds.Count == 0 && TelemetryId.Length > 0 && TelemetryId.All(char.IsDigit))
                        return new[] { TelemetryId };
                    return TrucksBookIds;
                }
            }

            /// <summary>Brings a snapshot of any version to kilometres. Safe to call repeatedly.</summary>
            public void Normalize(bool isAts)
            {
                Aliases ??= new List<string>();
                TrucksBookIds ??= new List<string>();
                TelemetryId ??= "";
                TripData ??= new TripState();
                if (SchemaVersion < CurrentSchema)
                {
                    if (DrivenKm <= 0) DrivenKm = DeliveryUnits.LegacyDrivenToKm(DrivenDistance, isAts);
                    if (PlannedKm <= 0 && TripData.PlannedDistKm > 0) PlannedKm = TripData.PlannedDistKm;
                    SchemaVersion = CurrentSchema;
                }
                if (double.IsNaN(DrivenKm) || DrivenKm < 0) DrivenKm = 0;
                DrivenDistance = (float)DeliveryUnits.KmToDisplay(DrivenKm, isAts);
            }
            public int MaxSpeedKmh { get; set; }
            public bool IsRace { get; set; }
            public bool CargoWasLoaded { get; set; }
            public bool TrailerWasAttachedBeforeLoading { get; set; }
            public double LastLocationX { get; set; }
            public double LastLocationZ { get; set; }
            public bool HasLocationWarning { get; set; }
            /// <summary>An earlier save was loaded during this delivery.</summary>
            public bool HadRollback { get; set; }
            /// <summary>The order is paused in the game.</summary>
            public bool OrderPaused { get; set; }
            /// <summary>Driven distance as odometer stretches (null: record of an older version).</summary>
            public OdometerLedger? Odometer { get; set; }
            public float FerryDistance { get; set; }
            public bool FerryCrossed { get; set; }
            public float LastNavDistWithTrailer { get; set; }
            public TripState TripData { get; set; } = new();
        }

        internal class AppState
        {
            [CloudSyncIgnore] public double Left { get; set; }
            [CloudSyncIgnore] public double Top { get; set; }
            [CloudSyncIgnore] public double HudLeft { get; set; } = double.NaN;
            [CloudSyncIgnore] public double HudTop { get; set; } = double.NaN;
            [CloudSyncIgnore] public double HudCenterLeft { get; set; } = double.NaN;
            public bool HudShowCurrentSpeed { get; set; } = true;
            public bool HudShowMaxSpeed { get; set; } = true;
            public bool HudShowDeliveryType { get; set; } = true;
            public bool ShowDistance { get; set; } = true;
            public bool ShowBottomInfo { get; set; } = true;
            public bool ShowRoute { get; set; } = true;
            public string UIMode { get; set; } = "full";
            public double WindowOpacity { get; set; }
            public bool IsSplitOpacityEnabled { get; set; }
            public double BackgroundOpacity { get; set; }
            public double TextOpacity { get; set; }
            public string UiLanguage { get; set; } = "en";
            public bool AutoHideEnabled { get; set; } = false;
            [CloudSyncIgnore] public double SettingsLeft { get; set; } = double.NaN;
            [CloudSyncIgnore] public double SettingsTop { get; set; } = double.NaN;
            public int UiScale { get; set; } = 100;
            [CloudSyncIgnore] public List<string> CancelledJobs { get; set; } = new();
            [CloudSyncIgnore] public string HardwareHash { get; set; } = string.Empty;
            [CloudSyncIgnore] public List<string> CachedFeatures { get; set; } = new();
            [CloudSyncIgnore] public DateTime LastLicenseValidation { get; set; }
            [CloudSyncIgnore] public string LicensePlan { get; set; } = string.Empty;
            [CloudSyncIgnore] public string LicenseSource { get; set; } = string.Empty;
            [CloudSyncIgnore] public string LicenseStatus { get; set; } = "inactive";
            [CloudSyncIgnore] public DateTime? LicenseExpiry { get; set; }
            public string SavedTheme { get; set; } = "classic";
            public string SavedAccent { get; set; } = "teal";
            public string SavedCardStyle { get; set; } = "standard";
            public string AccentMode { get; set; } = "standard";
            public Dictionary<string, string> CustomCardAccents { get; set; } = new();
            public bool SkipBetaUpdates { get; set; } = false;
            [CloudSyncIgnore] public string? LatestReleaseUrl { get; set; } = null;
            [CloudSyncIgnore] public string? LatestReleaseName { get; set; } = null;
            [CloudSyncIgnore] public string? LatestReleaseBody { get; set; } = null;
            
            [CloudSyncIgnore] public bool CloudSyncEnabled { get; set; } = false;
            [CloudSyncIgnore] public int? CloudSyncRevision { get; set; } = null;
            [CloudSyncIgnore] public DateTime? CloudSyncUpdatedAt { get; set; } = null;
            [CloudSyncIgnore] public DateTime? LastCloudSyncAttempt { get; set; } = null;
            [CloudSyncIgnore] public string CloudSyncStatus { get; set; } = "";
            [CloudSyncIgnore] public string CloudSyncUploadedHash { get; set; } = "";
            [CloudSyncIgnore] public string LastCityExtraction { get; set; } = "Unknown";
            public bool SpeedWarningAuto { get; set; } = true;
            public bool SpeedLimiterAuto { get; set; } = true;
            public bool SpeedLimiterEnabled { get; set; } = false;
            public int SpeedLimiterThresholdKmh { get; set; } = 99;
            public int SpeedLimiterThresholdMph { get; set; } = 79;
            public string SpeedLimiterBrakeKey { get; set; } = "S";
            public int SpeedWarningEts { get; set; } = 0;
            public int SpeedWarningAts { get; set; } = 0;

            // Startup and tray: belong to this PC, never part of cloud sync.
            /// <summary>0: saved by a version without these settings (defaults are applied once).</summary>
            [CloudSyncIgnore] public int StartupSettingsVersion { get; set; } = 0;
            [CloudSyncIgnore] public bool AutostartEnabled { get; set; } = true;
            [CloudSyncIgnore] public bool StartInTray { get; set; } = false;
            [CloudSyncIgnore] public bool ShowOnGameStart { get; set; } = false;
            [CloudSyncIgnore] public bool HideOnGameExit { get; set; } = false;
        }

        private class GameState
        {
            public string LastJobId { get; set; } = "";
            public string TbJobId { get; set; } = "";
            public string LastDeliveredJobId { get; set; } = "";
            public Dictionary<string, JobState> JobStates { get; set; } = new();
            public int SpeedWarning { get; set; }
        }

        private static readonly JsonSerializerOptions StateJsonOptions = new()
        {
            NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
            WriteIndented = true
        };

        private string _currentRouteText = "NOT DEFINED";
        private string RouteText
        {
            get => _currentRouteText;
            set
            {
                _currentRouteText = value;
                Route.Text = value;
                RouteMulti.Text = value;
                
                if (value.Length > 24 && value != "ORDER SUSPENDED" && value != "ЗАМОВЛЕННЯ ПРИЗУПИНЕНО" && value != "NOT DEFINED" && value != "НЕ ВИЗНАЧЕНО")
                {
                    RouteSingleLineGrid.Visibility = Visibility.Collapsed;
                    RouteMultiLineGrid.Visibility = Visibility.Visible;
                }
                else
                {
                    RouteSingleLineGrid.Visibility = Visibility.Visible;
                    RouteMultiLineGrid.Visibility = Visibility.Collapsed;
                }
            }
        }

        public MainWindow()
        {
            InitializeComponent();
            WindowGuard.Attach(this, MainBorder);
            Activated += (_, _) => ReturnToWaitingActivation();
            _ = Task.Run(() => _passengerVehicles = PassengerVehicleCatalog.Load());
            SpeedLimiterService.Instance.BrakeStateChanged += (isBraking) => 
            {
                Dispatcher.InvokeAsync(() => 
                {
                    BrakeIcon.Visibility = isBraking ? Visibility.Visible : Visibility.Collapsed;
                });
            };

            var apiClient = new TruckSimCloudClient();
            SyncService = new CloudSyncService(apiClient);
            
            _cloudSyncDebounceTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            _cloudSyncDebounceTimer.Tick += (s, e) =>
            {
                _cloudSyncDebounceTimer.Stop();
                _ = UploadCloudSyncIfChangedAsync();
            };

            MainBorder.Opacity = windowOpacity;

            SpeedLimiterService.Instance.LogAction = msg => WriteLog($"[SPEED LIMITER] {msg}");

            string appData = DevInstance.LocalAppData;
            string folder = Path.Combine(appData, "TruckSimWidget");
            if (!Directory.Exists(folder)) Directory.CreateDirectory(folder);

            string canonicalStatePath = Path.Combine(folder, "state.dat");
            string legacyStatePath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "state.dat");
            if (!File.Exists(canonicalStatePath) && File.Exists(legacyStatePath))
            {
                try
                {
                    File.Copy(legacyStatePath, canonicalStatePath, overwrite: false);
                }
                catch (Exception ex) { WriteLog(ex.ToString()); }
            }
            stateFilePath = canonicalStatePath;
            appLogFilePath = Path.Combine(folder, "app_log.txt");

            WriteLog($"=== OVERLAY STARTED ({LaunchContext.Current}) ===");

            // Before the saved state is applied: a start in the tray must not show a window first.
            InitializeTrayIcon();

            // Initialize _lastDeliveredTimestamp so past deliveries don't falsely show DELIVERED on startup
            try
            {
                if (Directory.Exists(deliveredFolderPath))
                {
                    var latestDelivered = Directory.GetFiles(deliveredFolderPath, "*", SearchOption.TopDirectoryOnly)
                        .Select(p => new FileInfo(p))
                        .OrderByDescending(f => f.LastWriteTimeUtc)
                        .FirstOrDefault();
                    if (latestDelivered != null)
                    {
                        _lastDeliveredTimestamp = latestDelivered.LastWriteTimeUtc.ToLocalTime();
                    }
                }
            }
            catch (Exception ex) { WriteLog(ex.ToString()); }
            if (_lastDeliveredTimestamp < DateTime.Now) _lastDeliveredTimestamp = DateTime.Now;

            _licenseEvents = new LicenseEventWatcher(DevInstance.ApiBaseUrl, t => Dispatcher.InvokeAsync(async () => {
                if (_shutdownStarted || t != LicenseManager.Instance.DeviceToken) return;
                await LicenseManager.Instance.ValidateLicenseAsync(GetCurrentVersion(),t);
                if (_shutdownStarted) return;
                SaveState(); _settingsWindow?.UpdateLicenseUI();
            }).Task.Unwrap());
            LicenseManager.Instance.OnLicenseChanged += SyncLicenseEvents;
            LicenseManager.Instance.OnLicenseChanged += UpdateSupporterVisuals;
            LicenseManager.Instance.OnLicenseChanged += () => ClientPresenceService.Instance.Start();
            LicenseManager.Instance.OnFeaturesValidated += (features, hasCloudSync) =>
            {
                Dispatcher.Invoke(() =>
                {
                    WriteLog($"License plan: {LicenseManager.Instance.CurrentPlan}");
                    WriteLog($"License features: {string.Join(", ", features)}");
                    WriteLog($"Cloud Sync available: {hasCloudSync.ToString().ToLower()}");
                });
            };

            LoadState();
            SyncLicenseEvents();
            LoadGameState(GameType.Ets);
            LoadGameState(GameType.Ats);
            // Deliveries whose trip could not be written to the logbook last time.
            RetryPendingTripSaves();
            ApplyStartupRegistrationOnLaunch();
            
            LoadCityTranslations();
            RunCityTranslationExtraction();
            
            CheckStatusAndProcesses();
            ApplyLocalization();
            UpdateSpeedWarningText();
            ApplyScale();
            ApplyAppearance();

            MouseLeftButtonDown += (s, e) => { if (!locked) DragByUser(); };
            // Moving the window by the application (restore, correction, display change) is not a
            // user choice: only the end of a drag is saved (DragByUser).
            LocationChanged += (s, e) => UpdateHeaderOverlayPosition();
            SizeChanged += (s, e) => { UpdateHeaderOverlayPosition(); };

            _licenseCheckTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(5) };
            _licenseCheckTimer.Tick += (s, e) => 
            {
                _ = LicenseManager.Instance.ValidateLicenseAsync(GetCurrentVersion());
            };
            _licenseCheckTimer.Start();

            // Development builds can play recorded telemetry instead of the game (DevTelemetryReplay).
            if (!DevTelemetryReplay.Start(this))
            {
                telemetry = new SCSSdkTelemetry();
                HookTelemetryEvents(telemetry);
            }

            tbTimer = new DispatcherTimer();
            tbTimer.Interval = TimeSpan.FromSeconds(1);
            tbTimer.Tick += (s, e) => { CheckStatusAndProcesses(); };
            tbTimer.Start();

            // Idle timer for autohide
            _idleTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(AutoHideTickMs) };
            _idleTimer.Tick += (s, e) =>
            {
                EvaluateAutoHideState();
            };

            // Don't start idle timer here — defer until startup animation completes
            // to prevent auto-hide from triggering during the intro animation

            // Auto-check for updates on startup (silent mode)
            _ = CheckForUpdatesAsync(silent: true);

            // Validate license in the background
            _ = ValidateLicenseOnStartupAsync();
            UpdateSupporterVisuals();

            Loaded += async (s, e) =>
            {
                ClientPresenceService.Instance.Start();
                if (TruckSim_Widget.App.TakeQueuedDesktopActivation() is { } request) _ = HandleDesktopActivationIntentAsync(request);
                EnsureHeaderOverlay();
                UpdatePinIcon();
                UpdateHeaderOverlayPosition();
                FitRestoredWindow(this, () => WindowGuard.CenterOnPrimary(this), "main");
                UpdateMainPlacedTemporarily();
                UpdateHeaderOverlayPosition();
                HideHeaderOverlay();

                if (_skipStartupAnimation)
                {
                    IntroOverlay.Visibility = Visibility.Collapsed;
                    MainBorder.BeginAnimation(OpacityProperty, null);
                    MainBorder.Opacity = 1.0;
                    MainUI.BeginAnimation(OpacityProperty, null);
                    _startupComplete = true;
                    ApplyDualLayerOpacity();
                    if (_autoHideEnabled && !_mainBorderHovered)
                    {
                        _autoHideQuietMs = 0;
                        StartIdleTimer();
                    }

                    if (_hudWindow != null && _hudWindow.IsVisible)
                    {
                        _hudWindow.Opacity = 0;
                        _hudWindow.BeginAnimation(Window.OpacityProperty, new DoubleAnimation(1.0, TimeSpan.FromSeconds(0.4)));
                    }

                    return;
                }

                // 1. Подготовка: скрыть MainUI, показать IntroOverlay
                MainUI.Opacity = 0;
                double targetBgOpacity = isSplitOpacityEnabled ? backgroundOpacity : windowOpacity;
                BackgroundsLayer.Opacity = 0;
                IntroOverlay.Visibility = Visibility.Visible;
                IntroOverlay.Opacity = 1;

                // Плавно проявляем MainBorder
                MainBorder.Opacity = 0;
                var targetOp = 1.0;
                var windowFade = new DoubleAnimation(targetOp, TimeSpan.FromSeconds(0.4));
                MainBorder.BeginAnimation(OpacityProperty, windowFade);

                // Ждём 1.5 секунды
                await Task.Delay(1500);

                // 2. Кросс-фейд: исчезает интро, появляется интерфейс
                var fadeIn = new DoubleAnimation(0, 1, TimeSpan.FromSeconds(0.3));
                var bgFadeIn = new DoubleAnimation(0, targetBgOpacity, TimeSpan.FromSeconds(0.3));
                MainUI.BeginAnimation(OpacityProperty, fadeIn);
                BackgroundsLayer.BeginAnimation(OpacityProperty, bgFadeIn);

                // Определяем нужна ли анимация высоты (когда IntroOverlay выше MainUI)
                var introHeight = IntroOverlay.ActualHeight;
                IntroOverlay.UpdateLayout();

                // Fade out intro opacity
                var introFadeOut = new DoubleAnimation(0, TimeSpan.FromSeconds(0.3));
                IntroOverlay.BeginAnimation(OpacityProperty, introFadeOut);

                // Ждём завершения opacity-фейда
                await Task.Delay(300);

                // 3. Анимация высоты: IntroOverlay сжимается до 0, окно плавно меняет размер
                if (introHeight > 0)
                {
                    IntroOverlay.Height = introHeight;
                    var shrinkIntro = new DoubleAnimation(introHeight, 0, TimeSpan.FromSeconds(0.3))
                    {
                        EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut }
                    };
                    shrinkIntro.Completed += (s2, ev2) =>
                    {
                        IntroOverlay.BeginAnimation(HeightProperty, null);
                        IntroOverlay.Visibility = Visibility.Collapsed;
                        IntroOverlay.Height = double.NaN;
                    };
                    IntroOverlay.BeginAnimation(HeightProperty, shrinkIntro);
                    await Task.Delay(300);
                }
                else
                {
                    IntroOverlay.Visibility = Visibility.Collapsed;
                }

                await ShowUpdateSuccessIfUpdatedAsync();

                // 4. Финализация: сброс анимации opacity для чистого idle-перехода
                MainBorder.BeginAnimation(OpacityProperty, null);
                MainBorder.Opacity = 1.0;
                MainUI.BeginAnimation(OpacityProperty, null);
                BackgroundsLayer.BeginAnimation(OpacityProperty, null);
                _startupComplete = true;
                ApplyDualLayerOpacity();
                if (_autoHideEnabled && !_mainBorderHovered)
                {
                    _autoHideQuietMs = 0;
                    StartIdleTimer();
                }
            };

            // In HUD mode LoadState hides the main window before startup, so WPF never shows it
            // and the Loaded handler above (which shows the update notes) never runs.
            if (_uiMode == "hud")
            {
                Dispatcher.BeginInvoke(new Action(() => _ = ShowUpdateSuccessIfUpdatedAsync()), DispatcherPriority.ApplicationIdle);
            }

            if (_hiddenInTray)
            {
                // Started in the tray: the window is never loaded, so start what Loaded would start.
                Dispatcher.BeginInvoke(new Action(() => ClientPresenceService.Instance.Start()), DispatcherPriority.ApplicationIdle);
            }
            _trayReady = true;

            // Восстановление после сворачивания в панель задач
            StateChanged += (s, e) =>
            {
                if (WindowState == WindowState.Normal)
                {
                    MainBorder.Opacity = 0;
                    var targetOp = 1.0;
                    MainBorder.BeginAnimation(OpacityProperty, new DoubleAnimation(targetOp, TimeSpan.FromSeconds(0.3)));
                    
                    if (_wasSettingsVisibleBeforeMinimize && _settingsWindow != null)
                    {
                        _settingsWindow.Show();
                        if (_settingsWindow.WindowState == WindowState.Minimized)
                        {
                            _settingsWindow.WindowState = WindowState.Normal;
                        }
                        _settingsWindow.Opacity = 0;
                        _settingsWindow.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromSeconds(0.3)));
                        _wasSettingsVisibleBeforeMinimize = false;
                    }
                    
                    if (_headerOverlay != null && _headerOverlayVisible)
                    {
                        _headerOverlay.SetOpacity(0);
                        var headerTargetOp = isSplitOpacityEnabled ? backgroundOpacity : windowOpacity;
                        _headerOverlay.AnimateOpacity(headerTargetOp, 0.3);
                    }

                    if (_hudWindow != null && _hudWindow.WindowState == WindowState.Minimized)
                    {
                        _hudWindow.WindowState = WindowState.Normal;
                        _hudWindow.Opacity = 0;
                        _hudWindow.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromSeconds(0.3)));
                    }
                }
            };
        }

        private void HookTelemetryEvents(SCSSdkTelemetry tel)
        {
            tel.Data += Telemetry_Data;
            tel.JobStarted += Telemetry_JobStarted;
            tel.JobCancelled += Telemetry_JobCancelled;
            tel.JobDelivered += Telemetry_JobDelivered;
            tel.Fined += Telemetry_Fined;
        }

        private bool _jobCancelledOrDeliveredFlag = false;
        private bool _pendingCancelledData = false;

        /// <summary>
        /// Replay mode (development builds): one telemetry frame with the library events the
        /// telemetry library would raise for it.
        /// </summary>
        internal void DevFeedTelemetry(SCSTelemetry data, IEnumerable<string> libraryEvents)
        {
            if (!DevTelemetryReplay.IsActive) return;
            foreach (var ev in libraryEvents)
            {
                switch (ev)
                {
                    case "JobStarted": Telemetry_JobStarted(this, EventArgs.Empty); break;
                    case "JobCancelled": Telemetry_JobCancelled(this, EventArgs.Empty); break;
                    case "JobDelivered": Telemetry_JobDelivered(this, EventArgs.Empty); break;
                    case "Fined": Telemetry_Fined(this, EventArgs.Empty); break;
                }
            }
            Telemetry_Data(data, true);
        }

        private void Telemetry_JobStarted(object? sender, EventArgs e)
        {
            WriteLog("[EVENT] Job Started fired by telemetry.");
            _jobCancelledOrDeliveredFlag = false;
            _pendingCancelledData = false;
        }

        private void Telemetry_JobCancelled(object? sender, EventArgs e)
        {
            WriteLog("[EVENT] Job Cancelled fired by telemetry.");
            _pendingCancelledData = true;
        }

        private void Telemetry_JobDelivered(object? sender, EventArgs e)
        {
            // The library also raises this for a flag left over from before the connection, so the
            // delivery is taken only from the pulse in Telemetry_Data (JobEventTracker).
            WriteLog("[EVENT] Job Delivered fired by telemetry (library event; the delivery pulse decides).");
        }

        public void HandleJobCancelled(string reason)
        {
            WriteLog($"[JOB CANCELLED] ({reason}) Resetting delivery state to Free Roam.");

            // 1. Reset active delivery flags
            isDelivering = false;
            _telHasActiveJob = false;
            _telHasJobInfo = false;
            _cargoWasLoaded = false;
            _trailerWasAttachedBeforeLoading = false;
            _cargoLoadedTicks = 0;
            _lastNavDistWithTrailer = 0;
            _lastValidNavDist = 0;
            _navZeroTicks = 0;
            _navPositiveTicks = 0;
            _onJobFalseTicks = 0;
            _jobCancelledOrDeliveredFlag = true;

            // 2. Reset counters & timer
            _kmLedgerRecordId = "";
            _kmLedger = new OdometerLedger();
            _orderPaused = false;
            _deliveryRolledBack = false;
            jobDrivenDistance = 0;
            maxSpeedKmh = 0;
            isRace = false;
            _lastTickOdometer = -1; _odo.Break();
            _deliveryTimer.Reset();

            // 3. Abort trip tracking in logbook (do not save incomplete/cancelled trip)
            _tripTrackingActive = false;
            _tripMaxSpeedKmh = 0f;
            _tripSpeedSumKmh = 0f;
            _tripSpeedSamples = 0;
            _tripTotalFuelConsumed = 0f;
            _tripTruckDamage = 0f;
            _tripTrailerDamage = 0f;
            _tripCargoDamage = 0f;
            _tripFinesTotal = 0;
            lock (_tripFines) { _tripFines.Clear(); }
            _tripOrigin = "";
            _tripDestination = "";
            _tripCargoName = "";

            // 4. Mark job ID as cancelled so stale logs or SDK cache cannot resurrect it
            if (!string.IsNullOrWhiteSpace(CurrentLastJobId))
            {
                _cancelledJobs.Add(CurrentLastJobId);
                string key = GetJobStateKey(CurrentLastJobId);
                if (_jobStates.TryGetValue(key, out var cancelledState))
                {
                    foreach (var alias in cancelledState.RecordAliases)
                        if (!string.IsNullOrWhiteSpace(alias)) _cancelledJobs.Add(alias);
                    if (cancelledState.Fingerprint != null && cancelledState.Fingerprint.IsComplete)
                        _cancelledJobs.Add(cancelledState.Fingerprint.ToKey());
                }
                DeleteIndividualJobFile(_currentGame, CurrentLastJobId);
                _jobStates.Remove(key);
            }
            if (_currentFingerprint != null && _currentFingerprint.IsComplete)
            {
                _cancelledJobs.Add(_currentFingerprint.ToKey());
            }
            _routeTotal.Reset();
            _sessionJobConfirmed = false;
            _pendingNewJobKey = "";
            _pendingNewJobTicks = 0;
            if (!string.IsNullOrWhiteSpace(CurrentTbJobId))
            {
                _cancelledJobs.Add(CurrentTbJobId);
            }
            if (!string.IsNullOrWhiteSpace(_currentTelemetryJobId))
            {
                _cancelledJobs.Add(_currentTelemetryJobId);
            }

            CurrentLastJobId = "";
            _currentTelemetryJobId = "";
            _lastTelemetryJobId = "";

            // 5. Reset UI immediately to Free Roam
            ClearJobUI();
            MaxSpeedValue.Text = "0";
            UpdateDeliveryTypeUI(0);
            UpdateStatusUI(LocalizeStatus("FREE_ROAM"), Brushes.White, false);

            // 6. Reset desync state
            _desyncSeconds = 0;
            _isDesync = false;

            // 7. Persist
            SaveState();
        }

        private void ProcessJobDelivered()
        {
            WriteLog($"[DEBUG] ProcessJobDelivered check: _tripTrackingActive={_tripTrackingActive}, _cargoWasLoaded={_cargoWasLoaded}, dist={jobDrivenDistance}, orig={_tripOrigin}, dest={_tripDestination}");
            // Trip Logbook: save completed trip
            bool hadActiveTrip = _tripTrackingActive && _cargoWasLoaded && jobDrivenDistance > 0
                && !string.IsNullOrWhiteSpace(_tripOrigin)
                && !string.IsNullOrWhiteSpace(_tripDestination);

            if (hadActiveTrip)
            {
                try
                {
                    _deliveryTimer.Flush();
                    TimeSpan activeDuration = _deliveryTimer.Elapsed;
                    if (activeDuration < TimeSpan.Zero)
                    {
                        activeDuration = TimeSpan.Zero;
                    }

                    List<TripFine> finesCopy;
                    lock (_tripFines) { finesCopy = new List<TripFine>(_tripFines); }
                    var trip = new TripRecord
                    {
                        StartTimeUtc = _tripStartTimeUtc,
                        EndTimeUtc = DateTime.UtcNow,
                        Origin = GetLocalizedCity(_tripOrigin),
                        Destination = GetLocalizedCity(_tripDestination),
                        CargoName = _tripCargoName,
                        DistanceKm = (float)_jobDrivenKm,
                        ActiveDurationTicks = activeDuration.Ticks,
                        Duration = activeDuration,
                        AverageSpeedKmh = _tripSpeedSamples > 0 ? (float)(_tripSpeedSumKmh / _tripSpeedSamples) : 0,
                        MaxSpeedKmh = (int)Math.Round(_tripMaxSpeedKmh),
                        PlayMode = _tripPlayMode,
                        TotalFuelConsumedL = _tripTotalFuelConsumed,
                        TruckDamagePercent = _tripTruckDamage * 100f,
                        TrailerDamagePercent = _tripTrailerDamage * 100f,
                        CargoDamagePercent = _tripCargoDamage * 100f,
                        Income = _tripIncome,
                        FinesTotal = _tripFinesTotal,
                        Fines = finesCopy,
                        TruckBrand = _tripTruckBrand,
                        TruckName = _tripTruckName,
                        GameType = _currentGame == GameType.Ats ? "ATS" : "ETS",
                        HasLocationWarning = _jobStates.TryGetValue(GetJobStateKey(CurrentLastJobId), out var s) ? s.HasLocationWarning : false,
                        HasRollbackWarning = _deliveryRolledBack || (s?.HadRollback ?? false)
                    };

                    // Calculate avg fuel consumption (L/100km)
                    if (trip.DistanceKm > 0.1f)
                    {
                        trip.AvgFuelConsumptionLPer100Km = (trip.TotalFuelConsumedL / trip.DistanceKm) * 100f;
                    }

                    // The trip is written to the logbook from the snapshot (RetryPendingTripSaves):
                    // the snapshot is removed only after the logbook confirms the save.
                    QueueDeliveredTrip(trip);
                }
                catch (Exception ex)
                {
                    WriteLog($"[LOGBOOK] Error preparing trip: {ex.Message}");
                }
            }
            _deliveryTimer.Reset();
            _tripTrackingActive = false;
            _tripMaxSpeedKmh = 0f;
            _tripSpeedSumKmh = 0f;
            _tripSpeedSamples = 0;
            _tripTotalFuelConsumed = 0f;
            _tripTruckDamage = 0f;
            _tripTrailerDamage = 0f;
            _tripCargoDamage = 0f;
            _tripFinesTotal = 0;
            lock (_tripFines) { _tripFines.Clear(); }
            _tripOrigin = "";
            _tripDestination = "";
            _tripCargoName = "";

            if (hadActiveTrip)
            {
                // The delivery is finished in the game. Its record was turned into the snapshot
                // that waits for the logbook (or was already saved), so a repeated event, a
                // restart or stale telemetry cannot continue it or log it twice.
                LogDeliveryDiag("delivered", "confirmed delivery; tracking closed");
                _routeTotal.Reset();
                _sessionJobConfirmed = false;
                ClearCurrentGameJobData();
                _deliveredIndicatorUntil = DateTime.Now.AddSeconds(10);
                UpdateStatusUI(LocalizeStatus("DELIVERED"), new SolidColorBrush(Color.FromRgb(82, 193, 79)), true);
            }

            RetryPendingTripSaves();
        }

        /// <summary>
        /// Turns the record of the delivered order into a snapshot that waits for the logbook. The
        /// snapshot is written under its own key first and only then the active record is removed,
        /// so the delivery is never without a stored copy.
        /// </summary>
        private void QueueDeliveredTrip(TripRecord trip)
        {
            string deliveredId = CurrentLastJobId;
            string deliveredKey = string.IsNullOrWhiteSpace(deliveredId) ? "" : GetJobStateKey(deliveredId);
            JobState snapshot = deliveredKey.Length > 0 && _jobStates.TryGetValue(deliveredKey, out var existing)
                ? existing
                : new JobState { SchemaVersion = JobState.CurrentSchema };

            string pendingId = "delivered_" + trip.Id;
            snapshot.TelemetryId = pendingId;
            snapshot.CargoWasLoaded = true;
            snapshot.DrivenKm = Math.Max(snapshot.DrivenKm, _jobDrivenKm);
            snapshot.DrivenDistance = (float)DeliveryUnits.KmToDisplay(snapshot.DrivenKm, UseMiles);
            snapshot.LastUpdatedUtc = DateTime.UtcNow;
            snapshot.PendingTrip = trip;

            _jobStates[GetJobStateKey(pendingId)] = snapshot;
            SaveIndividualJobFile(_currentGame, pendingId, snapshot);

            if (deliveredKey.Length > 0)
            {
                _jobStates.Remove(deliveredKey);
                DeleteIndividualJobFile(_currentGame, deliveredId);
            }
        }

        /// <summary>
        /// Writes every delivered trip that is not in the logbook yet. A snapshot is removed and
        /// the success is logged only after the logbook reports the trip as stored. A failed write
        /// keeps the snapshot for the next attempt (timer, next start). Repeating this for a trip
        /// that is already stored adds nothing.
        /// </summary>
        private void RetryPendingTripSaves()
        {
            List<KeyValuePair<string, JobState>> pending = _jobStates.Where(kvp => kvp.Value.PendingTrip != null).ToList();
            if (pending.Count == 0) return;

            bool removedAny = false;
            foreach (var kvp in pending)
            {
                TripRecord trip = kvp.Value.PendingTrip!;
                TripSaveResult result;
                try { result = TripLog.SaveTrip(trip); }
                catch (Exception ex)
                {
                    WriteLog($"[LOGBOOK] Trip save failed: {ex.Message}");
                    result = TripSaveResult.Failed;
                }

                if (result == TripSaveResult.Failed)
                {
                    WriteLog($"[LOGBOOK] Trip not saved yet, delivery snapshot kept for retry: {trip.Origin} -> {trip.Destination}, {trip.DistanceKm:F1} km");
                    continue;
                }

                if (result == TripSaveResult.Saved)
                {
                    WriteLog($"[LOGBOOK] Trip saved: {trip.Origin} -> {trip.Destination}, {trip.DistanceKm:F1} km, {trip.Duration}");
                    try
                    {
                        ClientPresenceService.Instance.RecordEvent("trip_delivered", $"Trip delivered: {trip.Origin} -> {trip.Destination}", new()
                        {
                            ["distanceKm"] = Math.Round(trip.DistanceKm, 1),
                            ["activeDurationSeconds"] = (int)trip.Duration.TotalSeconds,
                            ["game"] = trip.GameType?.ToLowerInvariant() ?? "ets2"
                        });
                    }
                    catch (Exception ex) { WriteLog($"[LOGBOOK] Event not recorded: {ex.Message}"); }
                }
                else
                {
                    WriteLog($"[LOGBOOK] Trip is already in the logbook: {trip.Origin} -> {trip.Destination}");
                }

                GameType game = kvp.Key.StartsWith("ats:", StringComparison.Ordinal) ? GameType.Ats : GameType.Ets;
                _jobStates.Remove(kvp.Key);
                DeleteIndividualJobFile(game, kvp.Value.TelemetryId);
                removedAny = true;
            }

            if (removedAny)
            {
                SaveGameState(GameType.Ets);
                SaveGameState(GameType.Ats);
            }
        }

        private void Telemetry_Fined(object? sender, EventArgs e)
        {
            WriteLog("[EVENT] Fined fired by telemetry.");
            _pendingFineData = true;
        }

        // Метод для записи логов
        public void WriteLog(string message)
        {
            try
            {
                lock (_logLock)
                {
                    if (File.Exists(appLogFilePath) && new FileInfo(appLogFilePath).Length > 5 * 1024 * 1024)
                    {
                        File.WriteAllText(appLogFilePath, "");
                    }

                    File.AppendAllText(appLogFilePath, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {message}\n");
                }
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"[LOG] {ex}"); }
        }

        protected override void OnStateChanged(EventArgs e)
        {
            if (WindowState == WindowState.Minimized && Topmost && !_isManualMinimize)
            {
                Dispatcher.BeginInvoke(new Action(() => { WindowState = WindowState.Normal; }), DispatcherPriority.ApplicationIdle);
            }
            if (WindowState == WindowState.Normal) _isManualMinimize = false;
            base.OnStateChanged(e);
        }

        private void Telemetry_Data(SCSTelemetry data, bool updated)
        {
            lastTelemetryUpdate = DateTime.Now;

            // The order state from the job flags. Only the game's delivery pulse is a delivery: the
            // JobFinished flag also turns on when the order is paused or cancelled.
            var special = data.SpecialEventsValues;
            if (special != null)
            {
                var jobEvent = _jobEvents.Observe(
                    new JobFlags(data.SdkActive, special.OnJob, special.JobFinished, special.JobDelivered, special.JobCancelled),
                    Environment.TickCount64);
                if (jobEvent == JobEvent.Delivered)
                {
                    if (_tripTrackingActive || _cargoWasLoaded)
                    {
                        WriteLog("[EVENT] Job delivered (delivery pulse in shared memory).");
                        _pendingDeliveryData = true;
                        _jobCancelledOrDeliveredFlag = true;
                    }
                    else
                    {
                        WriteLog("[EVENT] Job delivered pulse ignored: no delivery with cargo is tracked.");
                    }
                }
                else if (jobEvent == JobEvent.Paused)
                {
                    WriteLog("[EVENT] Order paused in the game (job ended without delivery or cancellation).");
                    _pendingOrderPaused = true;
                }
                else if (jobEvent == JobEvent.Resumed)
                {
                    WriteLog("[EVENT] Paused order is active again.");
                    _pendingOrderResumed = true;
                }
            }

            // Process pending events before the update check
            if (_pendingCancelledData)
            {
                _pendingCancelledData = false;
                Dispatcher.Invoke(() => OpenCancelReview("telemetry.JobCancelled event"));
            }

            if (_pendingDeliveryData)
            {
                _pendingDeliveryData = false;
                Dispatcher.Invoke(() =>
                {
                    if (data.GamePlay.JobDelivered.Revenue > 0)
                    {
                        _tripIncome = (ulong)data.GamePlay.JobDelivered.Revenue;
                        WriteLog($"[EVENT] Job Delivered revenue updated from telemetry: {_tripIncome}");
                    }
                    try
                    {
                        ProcessJobDelivered();
                    }
                    catch (Exception ex)
                    {
                        WriteLog($"[ERROR] Exception in ProcessJobDelivered: {ex}");
                    }
                });
            }

            if (_pendingFineData)
            {
                _pendingFineData = false;
                Dispatcher.Invoke(() =>
                {
                    if (data.GamePlay.FinedEvent.Amount > 0)
                    {
                        var fine = new TripFine { Amount = data.GamePlay.FinedEvent.Amount, Offence = data.GamePlay.FinedEvent.Offence.ToString() };
                        lock (_tripFines) { _tripFines.Add(fine); }
                        _tripFinesTotal += fine.Amount;
                        WriteLog($"[EVENT] Fined processed: {fine.Offence}, amount: {fine.Amount}");
                        if (jobDrivenDistance > 0) SaveJobState();
                    }
                });
            }

            if (!updated) return;

            Dispatcher.Invoke(() =>
            {
                if (!isGameOnline && data.SdkActive) 
                {
                    WriteLog("Game telemetry CONNECTED");
                    _needsLocationCheck = true;
                    ClientPresenceService.Instance.RecordEvent("telemetry_connected", "Game telemetry connected");
                }
                else if (isGameOnline && !data.SdkActive)
                {
                    WriteLog("Game telemetry DISCONNECTED (SdkActive = false)");
                    if (_cargoWasLoaded || !string.IsNullOrWhiteSpace(CurrentLastJobId) || jobDrivenDistance > 0)
                    {
                        SaveJobState();
                        SaveGameState(_currentGame);
                    }
                    ResetDisplay(false);
                    SpeedLimiterService.Instance.ReleaseBrake();
                    ClientPresenceService.Instance.RecordEvent("telemetry_disconnected", "Game telemetry disconnected");
                }
                isGameOnline = data.SdkActive;
                isPaused = data.Paused;

                if (isEtsRunning || _currentGame == GameType.Ets)
                {
                    _currentGameVersion = ClientPresenceService.Instance.Ets2Version;
                }
                else if (isAtsRunning || _currentGame == GameType.Ats)
                {
                    _currentGameVersion = ClientPresenceService.Instance.AtsVersion;
                }
                else if (data.GameVersion != null && (data.GameVersion.Major > 0 || data.GameVersion.Minor > 0) && !(data.GameVersion.Major == 1 && data.GameVersion.Minor == 20))
                {
                    _currentGameVersion = $"{data.GameVersion.Major}.{data.GameVersion.Minor}";
                }

                if (isGameOnline && data.TruckValues.CurrentValues.DashboardValues.Odometer > 0)
                {
                    if (!_forceProfileUnloaded)
                    {
                        if (!isProfileLoaded) _desyncGracePeriod = 20;
                        isProfileLoaded = true;
                    }
                    else isProfileLoaded = false; // Тракбук сказал, что мы вышли из профиля
                }

                if (isGameOnline && isProfileLoaded && !_forceProfileUnloaded)
                {
                    // Игрок сел в кабину (мир прогружен), когда игра снята с паузы меню
                    // либо зафиксировано движение (скорость > 0).
                    // При последующей паузе во время рейса _hasEnteredCabin остаётся true!
                    if (!isPaused || Math.Abs(data.TruckValues.CurrentValues.DashboardValues.Speed.Value) > 0.1f)
                    {
                        if (!_hasEnteredCabin)
                        {
                            WriteLog("[TELEMETRY] Player entered cabin (world loaded and active). Ready to track delivery.");
                            _hasEnteredCabin = true;
                        }
                    }
                }
                else
                {
                    _hasEnteredCabin = false;
                }

                if (isGameOnline)
                {
                    float rawSpeed = data.TruckValues.CurrentValues.DashboardValues.Speed.Value;
                    int currentSpeed = isPaused ? 0 : (int)Math.Round(Math.Abs(rawSpeed) * (UseMiles ? 2.236936f : 3.6f));
                    SpeedValue.Text = currentSpeed.ToString();

                    if (MaxSpeedValue.Text != maxSpeedKmh.ToString())
                    {
                        MaxSpeedValue.Text = maxSpeedKmh.ToString();
                    }

                    float distanceFactor = UseMiles ? KmToMiles : 1f;
                    float plannedDistKm = data.JobValues?.PlannedDistanceKm ?? 0;
                    float plannedDist = plannedDistKm * distanceFactor;
                    // Key of older versions (cities + planned distance). It changes when the game
                    // recalculates the distance, so it only helps to find records of older versions.
                    string telemetryJobId = $"{data.JobValues?.CitySource}_{data.JobValues?.CityDestination}_{(int)plannedDistKm}";
                    string tbJobId = _tbHasActiveJob ? CurrentTbJobId : "";
                    _lastTelemetryJobId = _currentTelemetryJobId;
                    _currentTelemetryJobId = telemetryJobId;

                    // The delivery is identified by the confirmed TrucksBook id or by the stable
                    // attributes of the order, never by the route or the planned distance.
                    var fingerprint = DeliveryFingerprint.Create(
                        data.JobValues?.CitySourceId, data.JobValues?.CityDestinationId,
                        data.JobValues?.CompanySourceId, data.JobValues?.CompanyDestinationId,
                        data.JobValues?.CargoValues?.Id, data.JobValues?.DeliveryTime?.Value ?? 0,
                        data.JobValues?.Market.ToString());
                    _currentFingerprint = fingerprint;
                    string fingerprintKey = fingerprint.IsComplete ? fingerprint.ToKey() : "";
                    var identity = DeliveryIdentityResolver.Resolve(CurrentGameJobRecords(), new DeliveryObservation
                    {
                        ConfirmedTrucksBookId = tbJobId ?? "",
                        Fingerprint = fingerprint,
                        LegacyTelemetryId = telemetryJobId,
                        SourceCityName = data.JobValues?.CitySource ?? "",
                        DestinationCityName = data.JobValues?.CityDestination ?? "",
                        CurrentRecordId = CurrentLastJobId
                    });
                    string resolvedJobId = identity.Key;
                    bool identityPending = identity.Kind == DeliveryMatchKind.Ambiguous;
                    if (identity.Kind == DeliveryMatchKind.New)
                    {
                        // A new delivery is accepted only after the same attributes repeat, so a
                        // half-loaded telemetry frame cannot start one.
                        if (_pendingNewJobKey == identity.Key) _pendingNewJobTicks++;
                        else { _pendingNewJobKey = identity.Key; _pendingNewJobTicks = 1; }
                        if (_pendingNewJobTicks < NewJobConfirmTicks) identityPending = true;
                    }
                    else
                    {
                        _pendingNewJobKey = "";
                        _pendingNewJobTicks = 0;
                    }

                    // A loaded save, a reconnect or a moved truck: the next odometer reading is a
                    // new base and the GPS total is re-checked before it is trusted again.
                    long nowMs = Environment.TickCount64;
                    float odometerNow = data.TruckValues.CurrentValues.DashboardValues.Odometer;
                    string? discontinuity = DetectDiscontinuity(data, odometerNow, rawSpeed, nowMs);
                    if (discontinuity != null) NoteDiscontinuity(discontinuity, rewind: discontinuity != "truck-moved");

                    // Only now a waiting cancel event is looked at.
                    ReviewCancelEvent(nowMs, data.SpecialEventsValues != null && data.SpecialEventsValues.OnJob, identity);

                    // A loaded earlier save: the odometer (part of the save) reads less than the
                    // distance driven. The distance and the trip stats are kept; counting goes on
                    // from the loaded odometer.
                    if (!string.IsNullOrWhiteSpace(CurrentLastJobId) && !_awaitingTelemetryJob && !_forceProfileUnloaded)
                    {
                        EnsureLedgerForCurrentRecord();
                        var ledgerReading = _kmLedger.Observe(odometerNow, TruckKeyOf(data));
                        if (ledgerReading == LedgerReading.RolledBack) ApplyRollback(odometerNow);
                        else if (ledgerReading == LedgerReading.Rebased)
                        {
                            LogDeliveryDiag("odometer", "another truck: the distance so far is kept as it is");
                            SaveJobState();
                        }
                    }
                    if (discontinuity == "game-time-went-back" && _cargoWasLoaded && !string.IsNullOrWhiteSpace(CurrentLastJobId) && !_deliveryRolledBack)
                    {
                        _deliveryRolledBack = true;
                        LogDeliveryDiag("rollback", "game time went back: an earlier save was loaded during the delivery");
                        SaveJobState();
                    }

                    // Paused / resumed order (JobEventTracker, read before this dispatch).
                    bool isOnJobNow = data.SpecialEventsValues != null && data.SpecialEventsValues.OnJob;
                    if (_pendingOrderPaused)
                    {
                        _pendingOrderPaused = false;
                        if (!string.IsNullOrWhiteSpace(CurrentLastJobId))
                        {
                            EnsureLedgerForCurrentRecord();
                            _orderPaused = true;
                            _odo.Break(); _lastTickOdometer = -1;
                            LogDeliveryDiag("paused", "order paused in the game; progress kept");
                            SaveJobState();
                        }
                    }
                    if (_orderPaused && (_pendingOrderResumed || (isOnJobNow && !_jobEvents.IsPaused)))
                    {
                        _orderPaused = false;
                        LogDeliveryDiag("resumed", "paused order is active again; progress continues");
                        SaveJobState();
                    }
                    else if (_orderPaused && fingerprint.IsComplete
                        && _jobStates.TryGetValue(GetJobStateKey(CurrentLastJobId), out var pausedRecord)
                        && pausedRecord.Fingerprint != null && !pausedRecord.Fingerprint.Matches(fingerprint))
                    {
                        // Another order was taken while this one is paused: the paused one keeps
                        // its record (it can be resumed later) and the new one is tracked.
                        _orderPaused = false;
                        LogDeliveryDiag("paused", "another order is shown; the paused order keeps its record");
                        pausedRecord.OrderPaused = true;
                        SaveIndividualJobFile(_currentGame, CurrentLastJobId, pausedRecord);
                    }
                    _pendingOrderResumed = false;
                    bool orderPausedNow = _orderPaused && !isOnJobNow;

                    // --- ЛОГИКА ФАНТОМНЫХ ДАННЫХ (GHOST DATA) ---
                    if (_triggerGhostSnapshot)
                    {
                        _ghostDistance = plannedDist;
                        _ghostDestination = data.JobValues?.CityDestination ?? "";
                        _isGhostData = true;
                        _triggerGhostSnapshot = false;
                        WriteLog($"Ghost snapshot taken. Dist: {_ghostDistance}, Dest: {_ghostDestination}");
                    }

                    if (_isGhostData)
                    {
                        string currentDest = data.JobValues?.CityDestination ?? "";
                        if (Math.Abs(plannedDist - _ghostDistance) > 1.0f || currentDest != _ghostDestination)
                        {
                            _isGhostData = false;
                            WriteLog("Telemetry updated (new route detected). Ghost data cleared.");
                        }
                    }

                    // ЖЁСТКАЯ ПРОВЕРКА ПРИЦЕПА (Игнорируем фейковый CargoLoaded от игры, пока прицепа нет физически на фаркопе)
                    // ПРАВКА: Проверяем ТОЛЬКО первый прицеп (индекс 0). Составные прицепы могут иметь Trailer[1].Attached=true (прицеплен к Trailer[0]), 
                    // даже когда Trailer[0] отцеплен от грузовика!
                    bool isTrailerAttached = data.TrailerValues != null && data.TrailerValues.Length > 0 && data.TrailerValues[0].Attached;
                    _isTrailerAttached = isTrailerAttached;
                    
                    if (isTrailerAttached)
                    {
                        _lastNavDistWithTrailer = data.NavigationValues.NavigationDistance;
                    }
                    var vehicle = data.TruckValues.ConstantsValues;
                    var cargo = data.JobValues?.CargoValues;
                    bool excluded = SpeedAssistContext.IsExcluded(vehicle?.Id, vehicle?.Name, cargo?.Id, cargo?.Name, _passengerVehicles);
                    bool rawIsCargoLoaded = !excluded && data.JobValues?.CargoLoaded == true && isTrailerAttached;

                    // Дебаунс: ждём 3 тика подряд, чтобы убедиться, что это не фантомный всплеск при загрузке
                    if (rawIsCargoLoaded) _cargoLoadedTicks++;
                    else _cargoLoadedTicks = 0;

                    bool isCargoLoaded = _cargoLoadedTicks >= 3;

                    bool isOnJobInTelemetry = data.SpecialEventsValues != null && data.SpecialEventsValues.OnJob;
                    bool isJobDeliveredInTelemetry = data.SpecialEventsValues != null && (data.SpecialEventsValues.JobDelivered || data.SpecialEventsValues.JobFinished);
                    bool hasJobInfo = !excluded && _hasEnteredCabin && plannedDist > 0.5f && !string.IsNullOrWhiteSpace(data.JobValues?.CityDestination);

                    // 1. ПРОВЕРКА ИСТОЧНИКА ПРАВДЫ (TELEMETRY SDK):
                    // Если телеметрия игры явно говорит OnJob == false (и мы не ожидаем данные доставки прямо сейчас),
                    // значит в самой игре заказ отсутствует/отменён/завершён. Любые оставшиеся строки в JobValues — фантомный кэш памяти.
                    if (data.SpecialEventsValues != null && !isOnJobInTelemetry && !_pendingDeliveryData && !isJobDeliveredInTelemetry)
                    {
                        hasJobInfo = false;
                    }

                    if (_jobCancelledOrDeliveredFlag || !_hasEnteredCabin) hasJobInfo = false;
                    // A paused order: its data stays in telemetry, but nothing is driven for it.
                    if (orderPausedNow) hasJobInfo = false;

                    // Если заказ ранее был принудительно отменён нами из-за багнутого кэша SDK
                    if (IsCancelledIdentity(resolvedJobId, telemetryJobId, fingerprintKey))
                    {
                        if (isOnJobInTelemetry && data.NavigationValues.NavigationDistance > 0)
                        {
                            _navPositiveTicks++;
                            if (_navPositiveTicks > 5)
                            {
                                // Если навигация стабильно ожила и OnJob=true (игрок взял заказ) - убираем из отменённых
                                _cancelledJobs.Remove(resolvedJobId);
                                if (!string.IsNullOrWhiteSpace(telemetryJobId)) _cancelledJobs.Remove(telemetryJobId);
                                if (!string.IsNullOrWhiteSpace(fingerprintKey)) _cancelledJobs.Remove(fingerprintKey);
                                _navPositiveTicks = 0;
                            }
                            else
                            {
                                hasJobInfo = false;
                            }
                        }
                        else
                        {
                            _navPositiveTicks = 0;
                            hasJobInfo = false;
                        }
                    }
                    else
                    {
                        _navPositiveTicks = 0;
                    }

                    if (data.NavigationValues.NavigationDistance == 0) _navZeroTicks++;
                    else
                    {
                        _navZeroTicks = 0;
                        _lastValidNavDist = data.NavigationValues.NavigationDistance;
                    }

                    // 2. ДЕТЕКТ СБРОСА / ОТМЕНЫ ЗАКАЗА ВО ВРЕМЯ ЕЗДЫ:
                    bool wasDeliveringActive = _hasEnteredCabin && (isDelivering || _cargoWasLoaded);
                    if (wasDeliveringActive)
                    {
                        // Check if player is near the destination or unhooking (delivering cargo)
                        bool isDeliveringNearFinish = (_cargoWasLoaded && _lastNavDistWithTrailer > 0 && _lastNavDistWithTrailer <= 1500f) 
                                                     || !_isTrailerAttached 
                                                     || (StatusValue.Text == (uiLanguage == "uk" ? "Здаємо вантаж..." : "Delivering..."));

                        // Сценарий A: Заказ был активен, но телеметрия сбросила OnJob в false (и это не сдача заказа)
                        // ВАЖНО: Ни в коем случае не сбрасывать как отмену, если это доставка или игрок у финиша!
                        bool onJobDropped = data.SpecialEventsValues != null 
                            && !isOnJobInTelemetry 
                            && !_pendingDeliveryData 
                            && !isJobDeliveredInTelemetry 
                            && !isDeliveringNearFinish;

                        if (onJobDropped)
                        {
                            _onJobFalseTicks++;
                        }
                        else
                        {
                            _onJobFalseTicks = 0;
                        }

                        // Сценарий B: В процессе доставки навигация внезапно исчезла далеко от финиша (>1000м), а прицеп/груз пропал
                        bool routeVanishedMidDelivery = _cargoWasLoaded && _lastNavDistWithTrailer > 1000f && _navZeroTicks > 5 && (!isTrailerAttached || data.JobValues == null || !data.JobValues.CargoLoaded || !isOnJobInTelemetry);

                        // A missing OnJob flag, route or trailer also happens in menus, while a save
                        // loads and while the order is paused. It is not a confirmed cancellation:
                        // the delivery waits with its progress kept. Only the game's own cancel
                        // event (ConfirmJobCancelled) ends it.
                        if (onJobDropped && _onJobFalseTicks > 5)
                        {
                            if (_onJobFalseTicks == 6) LogDeliveryDiag("waiting", "OnJob dropped to false during delivery; progress kept");
                            hasJobInfo = false;
                        }
                        else if (routeVanishedMidDelivery && _navZeroTicks == 6)
                        {
                            LogDeliveryDiag("waiting", "route vanished mid-delivery; progress kept");
                        }
                    }
                    else if (hasJobInfo && _navZeroTicks > 5)
                    {
                        // Фаза 1 (едем за грузом): навигация пропала, груз ещё не брали.
                        // Stored progress of this delivery may not be loaded yet at this point, so
                        // this must never delete it: just wait for the route.
                        if (!_cargoWasLoaded && _cargoLoadedTicks < 3 && (!isOnJobInTelemetry || _lastValidNavDist > 500f))
                        {
                            if (_navZeroTicks == 6) LogDeliveryDiag("waiting", "pickup route vanished; waiting for the route");
                            hasJobInfo = false;
                        }
                    }

                    // DUMP JOB VALUES FOR DEBUGGING
                    if (data.JobValues != null && !_forceProfileUnloaded)
                    {
                        var jsonDump = System.Text.Json.JsonSerializer.Serialize(data.JobValues, new System.Text.Json.JsonSerializerOptions { WriteIndented = false });
                        // Чтобы не спамить каждый тик, пишем только если изменилась plannedDist или раз в 5 секунд?
                        // Проще просто записать один раз, если есть расхождение
                        if (!isCargoLoaded && plannedDist > 0.5f) {
                             // Just log it every 100 ticks
                             if (DateTime.Now.Second % 5 == 0 && DateTime.Now.Millisecond < 100)
                                WriteLog($"[JOB DATA DUMP] NavDist: {data.NavigationValues.NavigationDistance} | {jsonDump}");
                        }
                    }

                    float currentOdo = data.TruckValues.CurrentValues.DashboardValues.Odometer;

                    if (_isGhostData || _forceProfileUnloaded || !_hasEnteredCabin)
                    {
                        hasJobInfo = false;
                        isCargoLoaded = false;
                    }

                    string identityDiag = hasJobInfo ? $"{identity.Kind}:{identity.Key}:{identity.Reason}:{identityPending}:{identity.TrucksBookIdRejected}" : "";
                    if (identityDiag != _lastIdentityDiag)
                    {
                        _lastIdentityDiag = identityDiag;
                        if (hasJobInfo)
                        {
                            LogDeliveryDiag("identity", $"{identity.Kind} key={identity.Key} by={identity.Reason} pending={identityPending} tbIdRejected={identity.TrucksBookIdRejected} legacyId={telemetryJobId} plannedKm={plannedDistKm:0}");
                        }
                    }

                    if (hasJobInfo && identityPending)
                    {
                        // Not enough to tell which delivery this is: keep the snapshot, count nothing.
                        hasJobInfo = false;
                        isCargoLoaded = false;
                    }

                    _telHasJobInfo = hasJobInfo;
                    _telHasActiveJob = hasJobInfo && isCargoLoaded;

                    _speedContext = new SpeedAssistContext(
                        !isPaused && !excluded && !_forceProfileUnloaded && !_isGhostData,
                        _telHasActiveJob && isOnJobInTelemetry && !isJobDeliveredInTelemetry && special?.JobCancelled != true);
                    ApplySpeedWarningColor(currentSpeed);
                    if (_speedContext.Allows(SpeedLimiterAuto))
                        SpeedLimiterService.Instance.OnSpeedUpdate(rawSpeed, UseMiles);
                    else
                        SpeedLimiterService.Instance.ReleaseBrake();

                    if (_awaitingTelemetryJob && hasJobInfo)
                    {
                        if (_isTbRunning)
                        {
                            if (_tbHasActiveJob && !string.IsNullOrWhiteSpace(CurrentTbJobId))
                            {
                                // TB активно подтверждает заказ — его ID уже учтён при определении доставки
                            }
                            else if (!_tbSaysNoJob && string.IsNullOrWhiteSpace(CurrentTbJobId))
                            {
                                // TB ещё парсит лог и не вынес вердикт — подождём
                                return;
                            }
                            // Если _tbSaysNoJob=true — используем telemetryJobId (не доверяем истории)
                        }

                        _awaitingTelemetryJob = false;
                        string previousJobId = CurrentLastJobId;
                        CurrentLastJobId = resolvedJobId;
                        
                        // Всегда проверяем, изменился ли ID заказа по сравнению с сохраненным.
                        // Нельзя полагаться на TB (_tbHasActiveJob), так как при загрузке профиля TB 
                        // может временно рапортовать об отсутствии заказа, что приведет к ложному сбросу.
                        bool isNew = string.IsNullOrEmpty(previousJobId) || previousJobId != resolvedJobId;
                        
                        LogDeliveryDiag("resume", $"telemetry job matched; previous='{previousJobId}' selected='{resolvedJobId}' new={isNew}");
                        LoadOrInitJobState(resolvedJobId, isNewJob: isNew);
                    }

                    if (!hasJobInfo)
                    {
                        _telHasJobInfo = false;
                        _telHasActiveJob = false;

                        if (orderPausedNow)
                        {
                            if (isDelivering)
                            {
                                isDelivering = false;
                                SaveJobState();
                            }
                            ShowPausedOrderUI();
                        }
                        else if (isDelivering || (RouteText != (uiLanguage == "uk" ? "НЕ ВИЗНАЧЕНО" : "NOT DEFINED") && RouteText != (uiLanguage == "uk" ? "ВІЛЬНА ЇЗДА" : "FREE ROAM")))
                        {
                            isDelivering = false;
                            
                            // Мы больше не сбрасываем _cargoWasLoaded здесь, иначе при выходе в меню
                            // виджет забудет, что груз уже был взят, и при перезаходе аннулирует заказ!
                            // _cargoWasLoaded = false;
                            
                            // Также не сбрасываем CurrentLastJobId, чтобы при возобновлении 
                            // приостановленного заказа виджет не считал его новым!
                            // CurrentLastJobId = "";
                            
                            if (jobDrivenDistance > 0) SaveJobState();
                            ClearJobUI();
                        }
                        MaxSpeedValue.Text = "0";
                        // Missing telemetry in menus is not the end of the delivery.
                        // Keep the counters until the job is restored or explicitly replaced.
                        UpdateDeliveryTypeUI(0);
                        _lastTickOdometer = -1; _odo.Break();
                        _routeTotal.NotifyDiscontinuity();
                    }
                    else
                    {
                        bool wasDelivering = isDelivering;
                        isDelivering = true;

                        // ПЕРЕСТРАХОВКА УБРАНА: _cargoWasLoaded больше не восстанавливается из файла.
                        // Статус груза всегда определяется прямо из телеметрии (isCargoLoaded).

                        // 1. ПЕРВАЯ ПРОВЕРКА: Железобетонный детект нового заказа по ID (города + дистанция)
                        if (CurrentLastJobId != resolvedJobId)
                        {
                            WriteLog($"New job detected! (Job changed from '{CurrentLastJobId}' to '{resolvedJobId}'). Resetting cargo flags.");
                            LogDeliveryDiag("replace", $"delivery changed from '{CurrentLastJobId}' to '{resolvedJobId}' ({identity.Kind}, {identity.Reason})");
                            // The previous delivery keeps its own record; the runtime counters now
                            // belong to the other one.
                            ResetRuntimeJobCounters();
                            bool isReallyNewJob = true;
                            CurrentLastJobId = resolvedJobId;
                            _lastTickOdometer = -1; _odo.Break();
                            _cargoLoadedTicks = 0;
                            _trailerWasAttachedBeforeLoading = false;
                            lastPlannedDistance = plannedDist;
                            LoadOrInitJobState(resolvedJobId, isNewJob: isReallyNewJob);
                            SaveJobState();
                        }
                        else if (!wasDelivering)
                        {
                            _desyncGracePeriod = 20;
                            LogDeliveryDiag("resume", "same delivery confirmed after a break; progress restored");
                            LoadOrInitJobState(resolvedJobId);
                        }
                        else if (_lastTelemetryJobId != _currentTelemetryJobId)
                        {
                            // The game recalculated the planned distance: same delivery, same progress.
                            _desyncGracePeriod = 20;
                            LogDeliveryDiag("route", $"planned distance changed to {plannedDistKm:0} km; delivery unchanged");
                        }

                        // An id the matching rejected (it still points at another order) is not linked.
                        LinkCurrentIdentity(resolvedJobId, identity.TrucksBookIdRejected ? "" : (tbJobId ?? ""), telemetryJobId, fingerprint);
                        _sessionJobConfirmed = true;

                        // Запоминаем, если свой прицеп был подцеплен во время Фазы 1
                        if (isTrailerAttached && !_cargoWasLoaded)
                        {
                            _trailerWasAttachedBeforeLoading = true;
                        }

                        // 2. ВТОРАЯ ПРОВЕРКА: Смотрим, подцеплен ли прицеп физически
                        if (!isCargoLoaded)
                        {
                            _lastTickOdometer = -1; _odo.Break(); // ЗАМОРАЖИВАЕМ СЧЕТЧИК КИЛОМЕТРОВ! Прицеп отцеплен.

                            if (!_cargoWasLoaded)
                            {
                                if (_trailerWasAttachedBeforeLoading && !isTrailerAttached)
                                {
                                    // ФАЗА 1 (Свой прицеп): Прицеп отцепили по пути на погрузку! Заказ приостановлен.
                                    RouteText = uiLanguage == "uk" ? "ЗАМОВЛЕННЯ ПРИЗУПИНЕНО" : "ORDER SUSPENDED";
                                    DistanceInfo.Text = uiLanguage == "uk" ? "Призупинено" : "Suspended";
                                }
                                else
                                {
                                    // ФАЗА 1: Едем за грузом (ещё не брали)
                                    RouteText = $"{GetLocalizedCity(data.JobValues?.CitySource).ToUpper()} -> {GetLocalizedCity(data.JobValues?.CityDestination).ToUpper()}";
                                    DistanceInfo.Text = uiLanguage == "uk" ? "За вантажем..." : "To pickup...";
                                }
                            }
                            else
                            {
                                // ФАЗА 3: Прицеп отцепили / Заказ приостановлен
                                if (_lastNavDistWithTrailer > 1000)
                                {
                                    RouteText = uiLanguage == "uk" ? "ЗАМОВЛЕННЯ ПРИЗУПИНЕНО" : "ORDER SUSPENDED";
                                    DistanceInfo.Text = uiLanguage == "uk" ? "Відчеплено" : "Suspended";
                                }
                                else if (_lastNavDistWithTrailer > 0)
                                {
                                    DistanceInfo.Text = uiLanguage == "uk" ? "Здаємо вантаж..." : "Delivering...";
                                }
                                else
                                {
                                    RouteText = uiLanguage == "uk" ? "ЗАМОВЛЕННЯ ПРИЗУПИНЕНО" : "ORDER SUSPENDED";
                                    DistanceInfo.Text = uiLanguage == "uk" ? "Відчеплено" : "Suspended";
                                }
                            }
                        }
                        else
                        {
                            // ФАЗА 2: Груз загружен (реальная сцепка)
                            if (!_cargoWasLoaded)
                            {
                                // ДВОЙНАЯ ПРОВЕРКА: телеметрия говорит груз есть,
                                // но если TB запущен и говорит «нет активного заказа» —
                                // это фантомное/устаревшее состояние игры. Не считаем груз взятым.
                                bool tbAllowsCargo = !_isTbRunning || _tbHasActiveJob;
                                if (tbAllowsCargo)
                                {
                                    _cargoWasLoaded = true;
                                    _lastTickOdometer = currentOdo;
                                    EnsureLedgerForCurrentRecord();
                                    if (_kmLedger.Spans.Count == 0 && _kmLedger.CarriedKm <= 0 && currentOdo > 0)
                                        _kmLedger.LoadOdometerKm = currentOdo;

                                    // РАСШИРЕННЫЙ ЛОГ ДЛЯ ДИАГНОСТИКИ
                                    string trailerLog = data.TrailerValues != null 
                                        ? string.Join(", ", data.TrailerValues.Select(t => $"[Attached:{t.Attached}, Name:{t.Name}, ID:{t.Id}, Body:{t.BodyType}]"))
                                        : "null";
                                        
                                    WriteLog($"Cargo physically loaded! Tracking started. Total Dist: {plannedDist}{GetDistanceUnitShort()}, Dest: {GetLocalizedCity(data.JobValues?.CityDestination).ToUpper()}");
                                    WriteLog($"[DIAGNOSTICS] CargoLoaded: {data.JobValues?.CargoLoaded}, TrailerValues: {trailerLog}");

                                    // Trip Logbook: snapshot trip start data
                                    _tripStartTimeUtc = DateTime.UtcNow;
                                    _tripStartFuel = data.TruckValues.CurrentValues.DashboardValues.FuelValue.Amount;
                                    _tripLastFuel = _tripStartFuel;
                                    _tripTotalFuelConsumed = 0;
                                    _tripSpeedSumKmh = 0;
                                    _tripSpeedSamples = 0;
                                    _tripOrigin = data.JobValues?.CitySource ?? "";
                                    _tripDestination = data.JobValues?.CityDestination ?? "";
                                    _tripCargoName = data.JobValues?.CargoValues?.Name ?? "";
                                    _tripIncome = data.JobValues?.Income ?? 0;
                                    _tripTruckBrand = data.TruckValues.ConstantsValues.Brand ?? "";
                                    _tripTruckName = data.TruckValues.ConstantsValues.Name ?? "";
                                    _tripPlannedDistKm = data.JobValues?.PlannedDistanceKm ?? 0f;
                                    _tripTruckDamage = 0f;
                                    _tripTrailerDamage = 0f;
                                    _tripCargoDamage = 0f;
                                    _tripMaxSpeedKmh = 0f;
                                    _tripFinesTotal = 0;
                                    lock (_tripFines) { _tripFines.Clear(); }
                                    
                                    // Determine play mode
                                    bool isTruckersMP = false;
                                    try
                                    {
                                        string processName = _currentGame == GameType.Ats ? "amtrucks" : "eurotrucks2";
                                        var procs = System.Diagnostics.Process.GetProcessesByName(processName);
                                        if (procs.Length > 0)
                                        {
                                            foreach (System.Diagnostics.ProcessModule module in procs[0].Modules)
                                            {
                                                if (module.ModuleName != null && (module.ModuleName.Contains("ets2mp") || module.ModuleName.Contains("atsmp")))
                                                {
                                                    isTruckersMP = true;
                                                    break;
                                                }
                                            }
                                        }
                                    }
                                    catch { /* Access denied or process exited */ }

                                    if (isTruckersMP || Process.GetProcessesByName("TruckersMP").Any() || Process.GetProcessesByName("TruckersMP-Launcher").Any())
                                        _tripPlayMode = "TruckersMP";
                                    else if (data.MultiplayerTimeOffset != 0)
                                        _tripPlayMode = "Convoy";
                                    else
                                        _tripPlayMode = "Singleplayer";

                                    _tripTrackingActive = true;
                                    WriteLog($"[LOGBOOK] Trip tracking started: {_tripOrigin} -> {_tripDestination}, Cargo: {_tripCargoName}");

                                    SaveJobState();
                                }
                                else
                                {
                                    // TB говорит нет заказа — телеметрия врёт (ghost data)
                                    WriteLog($"Ghost cargo ignored: telemetry says loaded but TB has no active job.");
                                }
                            }

                            // Считаем пройденный путь и обновляем UI только если груз реально подтверждён
                            if (_cargoWasLoaded)
                            {
                                var currentState = _jobStates[GetJobStateKey(resolvedJobId)];
                                
                                if (_needsLocationCheck && (currentState.LastLocationX != 0 || currentState.LastLocationZ != 0))
                                {
                                    _needsLocationCheck = false;
                                    double currentX = data.TruckValues.CurrentValues.PositionValue.Position.X;
                                    double currentZ = data.TruckValues.CurrentValues.PositionValue.Position.Z;
                                    double dist = Math.Sqrt(Math.Pow(currentX - currentState.LastLocationX, 2) + Math.Pow(currentZ - currentState.LastLocationZ, 2));
                                    
                                    if (dist > 100) // Разница больше 100 метров
                                    {
                                        currentState.HasLocationWarning = true;
                                        WriteLog($"[WARNING] Location jump detected after reconnect. Jump distance: {dist:F1}m");
                                    }
                                }
                                
                                currentState.LastLocationX = data.TruckValues.CurrentValues.PositionValue.Position.X;
                                currentState.LastLocationZ = data.TruckValues.CurrentValues.PositionValue.Position.Z;

                                // Считаем пройденный путь дельтами (только пока едем с грузом!).
                                // The first reading after any break is only a new base; implausible
                                // steps (jumps, teleports) add nothing.
                                // While a drop of the odometer (loaded save) is being confirmed, nothing counts.
                                EnsureLedgerForCurrentRecord();
                                double addedKm = _kmLedger.RollbackPending
                                    ? 0
                                    : _odo.Sample(currentOdo, Math.Abs(rawSpeed) * 3.6, nowMs, counting: true);
                                if (_kmLedger.RollbackPending) _odo.Break();
                                if (addedKm > 0)
                                {
                                    _kmLedger.Add(currentOdo - addedKm, currentOdo, TruckKeyOf(data));
                                    _jobDrivenKm = _kmLedger.TotalKm;
                                    SaveJobState();
                                }
                                else if (_odo.LastResult == OdometerDeltaResult.Implausible || _odo.LastResult == OdometerDeltaResult.Gap)
                                {
                                    LogDeliveryDiag("odometer", $"step ignored ({_odo.LastResult}: {_odo.LastDetail})");
                                }
                                _lastTickOdometer = currentOdo;

                                if (currentSpeed > maxSpeedKmh && !isPaused)
                                {
                                    maxSpeedKmh = currentSpeed;
                                    MaxSpeedValue.Text = maxSpeedKmh.ToString();
                                    int raceThreshold = UseMiles ? 81 : 100;
                                    if (maxSpeedKmh > raceThreshold)
                                    {
                                        if (!isRace) WriteLog($"Speed exceeded {raceThreshold}{GetSpeedUnitSuffix()} - marked as RACE");
                                        isRace = true;
                                    }
                                    SaveJobState();
                                }
                                UpdateDeliveryTypeUI(currentSpeed);

                                // Trip Logbook: accumulate speed & fuel data
                                if (_tripTrackingActive && !isPaused && currentSpeed > 0)
                                {
                                    // Speed in km/h (always metric for storage)
                                    float rawSpeedKmh = Math.Abs(data.TruckValues.CurrentValues.DashboardValues.Speed.Value) * 3.6f;
                                    _tripSpeedSumKmh += rawSpeedKmh;
                                    _tripSpeedSamples++;
                                    if (rawSpeedKmh > _tripMaxSpeedKmh) _tripMaxSpeedKmh = rawSpeedKmh;

                                    // Fuel consumed via delta tracking
                                    float curFuel = data.TruckValues.CurrentValues.DashboardValues.FuelValue.Amount;
                                    if (_tripLastFuel > curFuel && (_tripLastFuel - curFuel) < 50f)
                                    {
                                        _tripTotalFuelConsumed += (_tripLastFuel - curFuel);
                                    }
                                    _tripLastFuel = curFuel;

                                    // Capture maximum observed damage values
                                    float truckDmg = Math.Max(Math.Max(Math.Max(Math.Max(
                                        data.TruckValues.CurrentValues.DamageValues.Cabin,
                                        data.TruckValues.CurrentValues.DamageValues.Chassis),
                                        data.TruckValues.CurrentValues.DamageValues.Engine),
                                        data.TruckValues.CurrentValues.DamageValues.Transmission),
                                        data.TruckValues.CurrentValues.DamageValues.WheelsAvg);
                                    
                                    _tripTruckDamage = Math.Max(_tripTruckDamage, truckDmg);

                                    if (data.TrailerValues != null && data.TrailerValues.Length > 0)
                                    {
                                        float trailerDmg = Math.Max(Math.Max(Math.Max(
                                            data.TrailerValues[0].DamageValues.Body,
                                            data.TrailerValues[0].DamageValues.Cargo),
                                            data.TrailerValues[0].DamageValues.Chassis),
                                            data.TrailerValues[0].DamageValues.Wheels);
                                        _tripTrailerDamage = Math.Max(_tripTrailerDamage, trailerDmg);
                                    }
                                    
                                    float cargoDmg = data.JobValues?.CargoValues?.CargoDamage ?? 0f;
                                    _tripCargoDamage = Math.Max(_tripCargoDamage, cargoDmg);
                                }

                                // Обновляем доход в реальном времени, так как при повреждении груза он может уменьшаться
                                if (_tripTrackingActive && (data.JobValues?.Income ?? 0) > 0)
                                {
                                    _tripIncome = data.JobValues?.Income ?? 0;
                                }

                                // Periodic auto-save every 30 seconds while active delivery is tracking (e.g. while standing still with engine idling)
                                if (_tripTrackingActive && _cargoWasLoaded && (DateTime.UtcNow - _lastJobStateAutoSaveUtc).TotalSeconds >= 30)
                                {
                                    _lastJobStateAutoSaveUtc = DateTime.UtcNow;
                                    SaveJobState();
                                }

                                // Отрисовка прогресса
                                // Используем данные от навигатора (advisor) в реальном времени, чтобы итоговый километраж
                                // обновлялся при перестроении маршрута. Берём пройденное + оставшееся по навигатору.
                                // Общий километраж: пройдено + остаток по навигатору, пока навигатору можно
                                // верить. If the GPS reports nothing for a while (menu, loaded save) the last
                                // trustworthy total is held, never less than the driven distance. The plan
                                // is only the fallback for an order that has no estimate yet.
                                double remainingKm = Math.Max(0, (data.NavigationValues?.NavigationDistance ?? 0f) / 1000.0);
                                bool gpsWasReady = _routeTotal.GpsReady;
                                double totalKm = _routeTotal.Update(_jobDrivenKm, remainingKm, plannedDistKm, nowMs);
                                if (gpsWasReady != _routeTotal.GpsReady)
                                {
                                    LogDeliveryDiag("gps", _routeTotal.GpsReady ? "GPS total trusted again" : "GPS total on hold");
                                }
                                int drivenInt = Math.Max(0, (int)Math.Floor(jobDrivenDistance));
                                int totalInt = Math.Max(drivenInt, (int)Math.Floor(DeliveryUnits.KmToDisplay(totalKm, UseMiles)));

                                DistanceInfo.Text = $"{drivenInt} / {totalInt} {GetDistanceUnitShort()}";

                                if (!string.IsNullOrEmpty(data.JobValues?.CitySource))
                                    RouteText = $"{GetLocalizedCity(data.JobValues?.CitySource).ToUpper()} -> {GetLocalizedCity(data.JobValues?.CityDestination).ToUpper()}";
                            }
                            else
                            {
                                // Груз не подтверждён TB — показываем фазу 1 (едем за грузом)
                                RouteText = $"{GetLocalizedCity(data.JobValues?.CitySource).ToUpper()} -> {GetLocalizedCity(data.JobValues?.CityDestination).ToUpper()}";
                                DistanceInfo.Text = uiLanguage == "uk" ? "За вантажем..." : "To pickup...";
                            }
                        }
                    }

                    // Обновление верхнего текста статуса игры
                    if (!data.SdkActive)
                    {
                        GameStatus.Text = LocalizeStatus("GAME_OFFLINE");
                        GameStatus.Foreground = Brushes.Gray;
                    }
                    else if (_isDesync)
                    {
                        GameStatus.Text = LocalizeStatus("DESYNC");
                        GameStatus.Foreground = Brushes.Red;
                    }
                    else if (!isProfileLoaded || !_hasEnteredCabin)
                    {
                        GameStatus.Text = LocalizeStatus("GAME_START");
                        GameStatus.Foreground = Brushes.Orange;
                    }
                    else if (isPaused)
                    {
                        GameStatus.Text = LocalizeStatus("PAUSE");
                        GameStatus.Foreground = Brushes.Yellow;
                    }
                    else
                    {
                        _deliveredIndicatorUntil = DateTime.MinValue;
                        _deliveredFromLogUntil = DateTime.MinValue;
                        GameStatus.Text = LocalizeStatus("GAME_ACTIVE");
                        GameStatus.Foreground = new SolidColorBrush(Color.FromRgb(122, 197, 205));
                    }

                    bool isActivelyDriving = _tripTrackingActive && _cargoWasLoaded && isCargoLoaded && !isPaused && isProfileLoaded && _hasEnteredCabin;
                    _deliveryTimer.Update(isActivelyDriving);
                }
                else
                {
                    _deliveryTimer.Update(false);
                }
            });
        }

        private void CheckStatusAndProcesses()
        {
            if (++_pendingTripRetryTicks >= 15)
            {
                _pendingTripRetryTicks = 0;
                RetryPendingTripSaves();
            }

            // Snapshot previous state before update
            bool wasTbRunning = _isTbRunning;
            isEtsRunning = Process.GetProcessesByName("eurotrucks2").Any();
            isAtsRunning = Process.GetProcessesByName("amtrucks").Any();
            _isTbRunning = Process.GetProcessesByName("TB Client").Any();
            if (DevTelemetryReplay.IsActive)
            {
                // Replay: the script is the game; TrucksBook is not part of it.
                isEtsRunning = DevTelemetryReplay.GameRunning;
                isAtsRunning = false;
                _isTbRunning = false;
            }
            bool isGameRunning = isEtsRunning || isAtsRunning;
            // Only the processes decide: pause, menu, profile loading or lost telemetry are not "closed".
            EvaluateTrayAutomation(isGameRunning);

            if (isAtsRunning)
            {
                SetCurrentGame(GameType.Ats);
            }
            else if (isEtsRunning)
            {
                SetCurrentGame(GameType.Ets);
            }
            if (isGameRunning != _wasGameRunning)
            {
                if (isGameRunning)
                {
                    ClientPresenceService.Instance.RecordEvent("game_started", $"Game started: {_currentGame}", new()
                    {
                        ["game"] = isAtsRunning ? "ats" : "ets2"
                    });
                }
                else
                {
                    ClientPresenceService.Instance.RecordEvent("game_stopped", "Game stopped");
                    ClientPresenceService.Instance.RecordEvent("telemetry_disconnected", "Game closed");
                }
                _wasGameRunning = isGameRunning;
            }

            if (isGameOnline && (DateTime.Now - lastTelemetryUpdate).TotalSeconds > 1.5)
            {
                isGameOnline = false;
            }

            if (isGameRunning && !DevTelemetryReplay.IsActive && (DateTime.Now - lastTelemetryUpdate).TotalSeconds > 5)
            {
                try
                {
                    if (telemetry != null)
                    {
                        telemetry.Data -= Telemetry_Data;
                        telemetry.JobStarted -= Telemetry_JobStarted;
                        telemetry.JobCancelled -= Telemetry_JobCancelled;
                        telemetry.JobDelivered -= Telemetry_JobDelivered;
                        telemetry.Fined -= Telemetry_Fined;
                    }
                    telemetry?.Dispose();
                    telemetry = new SCSSdkTelemetry();
                    HookTelemetryEvents(telemetry);
                    lastTelemetryUpdate = DateTime.Now;
                    WriteLog("Reinitialized telemetry connection");
                }
                catch (Exception ex) { WriteLog(ex.ToString()); }
            }

            // _isTbRunning is already updated in the cache block above

            if (_isTbRunning != wasTbRunning)
            {
                WriteLog($"TrucksBook running status changed to: {_isTbRunning}");
                if (_isTbRunning)
                {
                    ClientPresenceService.Instance.RecordEvent("trucksbook_connected", "TrucksBook client connected");
                }
                else
                {
                    ClientPresenceService.Instance.RecordEvent("trucksbook_disconnected", "TrucksBook client disconnected");
                }
            }

            string? runningGameVersion = null;
            if (isEtsRunning)
            {
                runningGameVersion = ClientPresenceService.Instance.Ets2Version ?? _currentGameVersion;
            }
            else if (isAtsRunning)
            {
                runningGameVersion = ClientPresenceService.Instance.AtsVersion ?? _currentGameVersion;
            }

            ClientPresenceService.Instance.UpdateLiveState(s =>
            {
                s.GameRunning = isGameRunning;
                s.Game = isAtsRunning ? "ats" : (isEtsRunning ? "ets2" : null);
                s.GameVersion = runningGameVersion;
                s.TelemetryConnected = isGameOnline;
                s.TrucksBookConnected = _isTbRunning;
                s.TrackingActive = _tripTrackingActive;
                s.RecordingActive = _isTbRunning && !_isRecordingBroken;
                s.SyncActive = LicenseManager.Instance.HasFeature("cloud_sync") || CloudSyncStatus == "Available";
            });

            if (!isGameRunning || !isGameOnline)
            {
                _deliveryTimer.Update(false);
                if (isGameOnline || (GameStatus.Text != "OFFLINE" && GameStatus.Text != LocalizeStatus("GAME_OFFLINE")))
                {
                    WriteLog("Game closed or went offline");
                    if (_cargoWasLoaded || !string.IsNullOrWhiteSpace(CurrentLastJobId) || jobDrivenDistance > 0)
                    {
                        SaveJobState();
                        SaveGameState(_currentGame);
                    }
                    WriteLog($"Resetting display (preserving active job state in storage)");
                    isGameOnline = false;
                    ResetDisplay(false);
                    SpeedLimiterService.Instance.ReleaseBrake();
                }
                TbStatus.Text = _isTbRunning ? LocalizeStatus("TB_ONLINE") : LocalizeStatus("TB_OFFLINE");
                if (_isTbRunning)
                {
                    if (ActiveAccentMode == "standard") TbStatus.Foreground = new SolidColorBrush(Color.FromRgb(82, 193, 79));
                    else TbStatus.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush_Sim");
                }
                else
                {
                    TbStatus.Foreground = Brushes.Red;
                }
                _tbHasActiveJob = false;
                _isRecordingBroken = false;
                _awaitingTbResponse = false;
                _desyncSeconds = 0;
                _isDesync = false;
                // Save the stopped game's delivery before losing its ETS/ATS identity.
                if (!isGameRunning) _currentGame = GameType.Unknown;
                return;
            }

            if (!_isTbRunning)
            {
                TbStatus.Text = LocalizeStatus("TB_OFFLINE");
                TbStatus.Foreground = Brushes.Red;
                _tbHasActiveJob = false;
                _isRecordingBroken = true;
                _desyncSeconds = 0;
                _isDesync = false;
            }
            else
            {
                try
                {
                    _tbHasActiveJob = false;
                    GetTbActiveJobFromFolders(out var folderJobId, out var deliveredInfo);
                    if (deliveredInfo.HasValue)
                    {
                        var (deliveredId, deliveredTime) = deliveredInfo.Value;
                        if (deliveredTime > _lastDeliveredTimestamp && deliveredTime >= DateTime.Now.AddSeconds(-10))
                        {
                            _lastDeliveredTimestamp = deliveredTime;
                            if (deliveredId == _tbJobIdEts) _lastDeliveredJobIdEts = deliveredId;
                            if (deliveredId == _tbJobIdAts) _lastDeliveredJobIdAts = deliveredId;
                            if (deliveredId == CurrentTbJobId)
                            {
                                CurrentLastDeliveredJobId = deliveredId;
                                _deliveredIndicatorUntil = deliveredTime.AddSeconds(10);
                                WriteLog($"TB delivered detected: {CurrentLastDeliveredJobId}");
                            }
                        }
                    }

                    if (!_tbHasActiveJob && !string.IsNullOrWhiteSpace(CurrentLastDeliveredJobId))
                    {
                        if (CurrentRecordHasId(CurrentLastDeliveredJobId) || _cancelledJobs.Contains(CurrentLastDeliveredJobId))
                        {
                            // Удаляем доставленный заказ из памяти и из файлов
                            string deliveredRecordId = CurrentRecordHasId(CurrentLastDeliveredJobId) ? CurrentLastJobId : CurrentLastDeliveredJobId;
                            string deliveredKey = GetJobStateKey(deliveredRecordId);
                            if (_jobStates.ContainsKey(deliveredKey))
                            {
                                _jobStates.Remove(deliveredKey);
                                WriteLog($"Delivered job removed from memory: {deliveredRecordId}");
                            }
                            // Удаляем файл доставленного заказа из папки игры
                            DeleteIndividualJobFile(_currentGame, deliveredRecordId);
                            ClearCurrentGameJobData();
                            CurrentLastDeliveredJobId = "";
                        }
                    }

                    if (!string.IsNullOrWhiteSpace(folderJobId))
                    {
                        // Deleted unused assignment
                    }

                    if (File.Exists(logFilePath))
                    {
                        var logInfo = new FileInfo(logFilePath);
                        // Skip re-reading if file hasn't changed since last check
                        if (logInfo.Length == _lastLogFileSize && logInfo.LastWriteTimeUtc == _lastLogFileModified && _cachedLogLines != null)
                        {
                            // Use cached lines — file hasn't changed
                        }
                        else
                        {
                            _lastLogFileSize = logInfo.Length;
                            _lastLogFileModified = logInfo.LastWriteTimeUtc;
                            using var fs = new FileStream(logFilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                            using var sr = new StreamReader(fs, System.Text.Encoding.UTF8, true);
                            string content = sr.ReadToEnd();
                            _cachedLogLines = content.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                        }
                        string[] lines = _cachedLogLines ?? Array.Empty<string>();

                        if (lines.Length > 0)
                        {
                            string tbState = LocalizeStatus("TB_ONLINE");
                            Brush tbColor = new SolidColorBrush(Color.FromRgb(82, 193, 79));
                            bool isRecordingBroken = false;
                            bool kmLostWarning = false;

                            int lastStartEts = -1, lastFinishEts = -1, lastEmptyEts = -1;
                            int lastStartAts = -1, lastFinishAts = -1, lastEmptyAts = -1;
                            int lastProfileLoad = -1, lastProfileLeave = -1;
                            string? latestDeliveryIdEts = null;
                            string? latestDeliveryIdAts = null;
                            GameType logGame = _currentGame;
                            int lastTbErrorIdx = -1;
                            int lastTbConnectedIdx = -1;
                            int lastDisconnectIdx = -1;
                            int lastTelemetryActivityIdx = -1;
                            int lastDeliveredIdx = -1;
                            int lastDecryptOkIdx = -1;
                            int lastUploadedIdx = -1;
                            int lastFoundFilesIdx = -1;
                            int lastDeliveryNotStartedIdx = -1;
                            int lastExitGameIdx = -1;
                            int disconnectsAfterDelivery = 0;
                            bool wasDelivered = false;

                            int lastAtsLaunch = Array.FindLastIndex(lines, l => l.Contains("Launched game (ats)", StringComparison.OrdinalIgnoreCase));
                            int lastEtsLaunch = Array.FindLastIndex(lines, l => l.Contains("Launched game (ets)", StringComparison.OrdinalIgnoreCase));
                            if (lastAtsLaunch > lastEtsLaunch)
                            {
                                SetCurrentGame(GameType.Ats);
                                logGame = GameType.Ats;
                            }
                            else if (lastEtsLaunch > lastAtsLaunch)
                            {
                                SetCurrentGame(GameType.Ets);
                                logGame = GameType.Ets;
                            }

                            int logScopeStart = _currentGame == GameType.Ats ? lastAtsLaunch : lastEtsLaunch;
                            if (logScopeStart < 0) logScopeStart = 0;

                            for (int i = 0; i < lines.Length; i++)
                            {
                                string line = lines[i];
                                bool isInScope = i >= logScopeStart;
                                if (line.Contains("Launched game (ats)", StringComparison.OrdinalIgnoreCase)) logGame = GameType.Ats;
                                else if (line.Contains("Launched game (ets)", StringComparison.OrdinalIgnoreCase)) logGame = GameType.Ets;
                                else if (line.Contains("American Truck Simulator", StringComparison.OrdinalIgnoreCase)) logGame = GameType.Ats;
                                else if (line.Contains("Euro Truck Simulator", StringComparison.OrdinalIgnoreCase)) logGame = GameType.Ets;

                                if (isInScope)
                                {
                                    if (line.Contains("Drive without Client")) kmLostWarning = true;
                                    if (Regex.IsMatch(line, "Connected\\s+to\\s+telemetry", RegexOptions.IgnoreCase))
                                    {
                                        lastTbConnectedIdx = i;
                                        lastTelemetryActivityIdx = i;
                                    }
                                    if (line.Contains("Delivery not started with client", StringComparison.OrdinalIgnoreCase))
                                    {
                                        lastDeliveryNotStartedIdx = i;
                                    }
                                    if (line.Contains("Login failed") || line.Contains("could not be resolved")) { tbState = LocalizeStatus("TB_OFFLINE_NET"); tbColor = Brushes.Red; isRecordingBroken = true; lastTbErrorIdx = i; }
                                    else if (line.Contains("Problem with processes thread", StringComparison.OrdinalIgnoreCase)
                                        || line.Contains("turn off client", StringComparison.OrdinalIgnoreCase)
                                        || Regex.IsMatch(line, "Disconnected\\s+from\\s+telemetry", RegexOptions.IgnoreCase))
                                    {
                                        lastDisconnectIdx = i;
                                    }
                                    if (line.Contains("Exit game", StringComparison.OrdinalIgnoreCase) || line.Contains("Exit the game", StringComparison.OrdinalIgnoreCase))
                                    {
                                        lastExitGameIdx = i;
                                    }
                                }

                                // Отслеживаем старты и стопы заказов
                                // Убедитесь, что парсинг логов является авторитетным источником для активного ID заказа
                                if (line.Contains("- Starting delivery") || line.Contains("- Delivery exist"))
                                {
                                    lastTelemetryActivityIdx = i;
                                    if (logGame == GameType.Ats) lastStartAts = i;
                                    else lastStartEts = i;
                                    var extracted = TryExtractTbJobId(line);
                                    if (!string.IsNullOrWhiteSpace(extracted))
                                    {
                                        if (logGame == GameType.Ats) latestDeliveryIdAts = extracted;
                                        else latestDeliveryIdEts = extracted;
                                    }
                                }
                                if (line.Contains("File (", StringComparison.OrdinalIgnoreCase) && line.Contains(") is yours", StringComparison.OrdinalIgnoreCase))
                                {
                                    var extracted = TryExtractTbJobId(line);
                                    if (!string.IsNullOrWhiteSpace(extracted))
                                    {
                                        if (logGame == GameType.Ats) latestDeliveryIdAts = extracted;
                                        else latestDeliveryIdEts = extracted;
                                    }
                                }
                                if (line.Contains("- Delivered") || line.Contains("- Cancelled"))
                                {
                                    lastDeliveredIdx = i;
                                    lastTelemetryActivityIdx = i;
                                    if (logGame == GameType.Ats) lastFinishAts = i;
                                    else lastFinishEts = i;
                                    wasDelivered = line.Contains("- Delivered");
                                }
                                if (line.Contains("Found owner files: 0") || line.Contains("Found files: 0"))
                                {
                                    if (logGame == GameType.Ats) lastEmptyAts = i;
                                    else lastEmptyEts = i;
                                }

                                if (line.Contains("Found files: 1", StringComparison.OrdinalIgnoreCase))
                                {
                                    lastFoundFilesIdx = i;
                                }

                                if (line.Contains("Decrypt delivered ok", StringComparison.OrdinalIgnoreCase))
                                {
                                    lastDecryptOkIdx = i;
                                }

                                if (line.Contains("File is uploaded", StringComparison.OrdinalIgnoreCase))
                                {
                                    lastUploadedIdx = i;
                                }

                                if (line.Contains("Tollgate", StringComparison.OrdinalIgnoreCase)
                                    || line.Contains("Ferry", StringComparison.OrdinalIgnoreCase))
                                {
                                    lastTelemetryActivityIdx = i;
                                }

                                if (lastDeliveredIdx >= 0 && Regex.IsMatch(line, "Disconnected\\s+from\\s+telemetry", RegexOptions.IgnoreCase) && i > lastDeliveredIdx)
                                {
                                    disconnectsAfterDelivery++;
                                }

                                // Отслеживаем состояние профиля!
                                if (line.Contains("New profile selected")) lastProfileLoad = i;
                                if (line.Contains("Leave profile")) lastProfileLeave = i;
                            }

                            int lastStart = _currentGame == GameType.Ats ? lastStartAts : lastStartEts;
                            int lastFinish = _currentGame == GameType.Ats ? lastFinishAts : lastFinishEts;
                            int lastEmpty = _currentGame == GameType.Ats ? lastEmptyAts : lastEmptyEts;

                            bool awaitingTbUpload = lastDeliveredIdx >= 0
                                && lastDeliveredIdx >= lastStart
                                && lastUploadedIdx < lastDeliveredIdx
                                && lastExitGameIdx < lastDeliveredIdx;
                            _awaitingTbUpload = _isTbRunning && awaitingTbUpload;

                            if (lastTbConnectedIdx > Math.Max(lastTbErrorIdx, lastDisconnectIdx))
                            {
                                isRecordingBroken = false;
                                if (tbState != LocalizeStatus("TB_OFFLINE_NET"))
                                {
                                    tbState = LocalizeStatus("TB_ONLINE");
                                    tbColor = new SolidColorBrush(Color.FromRgb(82, 193, 79));
                                }
                            }

                            bool isNormalDisconnect = (lastExitGameIdx >= 0 && lastExitGameIdx >= lastDisconnectIdx)
                                || (lastProfileLeave >= 0 && lastProfileLeave >= lastDisconnectIdx)
                                || (lastProfileLeave >= 0 && lastProfileLeave > lastProfileLoad)
                                || (lastExitGameIdx >= 0 && lastExitGameIdx > lastTbConnectedIdx)
                                || _forceProfileUnloaded
                                || !isProfileLoaded
                                || !isGameOnline
                                || !isGameRunning;

                            if (!isRecordingBroken && !isNormalDisconnect && lastDisconnectIdx > Math.Max(lastTelemetryActivityIdx, lastTbConnectedIdx))
                            {
                                isRecordingBroken = true;
                                tbState = LocalizeStatus("TB_ERROR");
                                tbColor = Brushes.Red;
                            }

                            if (!isRecordingBroken && !isNormalDisconnect && lastDeliveryNotStartedIdx > Math.Max(lastTelemetryActivityIdx, lastTbConnectedIdx))
                            {
                                isRecordingBroken = true;
                                tbState = LocalizeStatus("TB_ERROR");
                                tbColor = Brushes.Red;
                            }

                            if (lastDeliveredIdx >= 0)
                            {
                                if (_lastDeliveredLogIndex == -1 || lastDeliveredIdx < _lastDeliveredLogIndex)
                                {
                                    _lastDeliveredLogIndex = lastDeliveredIdx;
                                }
                                else if (lastDeliveredIdx > _lastDeliveredLogIndex)
                                {
                                    if (wasDelivered)
                                    {
                                        _deliveredFromLogUntil = DateTime.Now.AddSeconds(10);
                                    }
                                    else
                                    {
                                        _deliveredFromLogUntil = DateTime.MinValue;
                                        _deliveredIndicatorUntil = DateTime.MinValue;
                                        _lastDeliveredTimestamp = DateTime.MinValue;
                                        CurrentLastDeliveredJobId = "";
                                    }
                                    _lastDeliveredLogIndex = lastDeliveredIdx;
                                }
                            }

                            if (!isRecordingBroken && !_awaitingTbUpload && lastDeliveredIdx >= 0 && lastDeliveredIdx > Math.Max(lastDecryptOkIdx, lastUploadedIdx)
                                && lastDeliveredIdx >= lastStart && lastDeliveredIdx >= lastProfileLoad)
                            {
                                isRecordingBroken = true;
                                tbState = LocalizeStatus("TB_ERROR");
                                tbColor = Brushes.Red;
                            }

                            if (!isRecordingBroken && !_awaitingTbUpload && lastFoundFilesIdx > lastDeliveredIdx && lastDeliveredIdx >= 0 && lastDeliveredIdx >= lastStart)
                            {
                                isRecordingBroken = true;
                                tbState = LocalizeStatus("TB_ERROR");
                                tbColor = Brushes.Red;
                            }

                            if (!isRecordingBroken && lastExitGameIdx > lastDeliveredIdx && lastDeliveredIdx >= 0 && lastDeliveredIdx >= lastStart
                                && lastUploadedIdx < lastDeliveredIdx && lastDecryptOkIdx < lastDeliveredIdx
                                && disconnectsAfterDelivery >= 2)
                            {
                                isRecordingBroken = true;
                                tbState = LocalizeStatus("TB_ERROR");
                                tbColor = Brushes.Red;
                            }

                            _isRecordingBroken = isRecordingBroken;

                            if (!_isRecordingBroken && kmLostWarning)
                            {
                                tbState = LocalizeStatus("TB_KM_LOST");
                                tbColor = Brushes.Orange;
                            }

                            // Вычисляем, есть ли сейчас работа по версии Тракбука
                            int maxEnd = Math.Max(lastFinish, lastEmpty);
                            maxEnd = Math.Max(maxEnd, lastProfileLeave);
                            maxEnd = Math.Max(maxEnd, lastProfileLoad); // Если загрузили профиль и не было старта

                            bool tbSaysNoJob = (maxEnd > lastStart) || (lastStart == -1);
                            _tbSaysNoJob = tbSaysNoJob;

                            // Триггерим снимок фантомных данных, если ТБ перешел в статус "без заказа"
                            if (tbSaysNoJob && !_lastTbSaysNoJob)
                            {
                                _triggerGhostSnapshot = true;
                                WriteLog("TB reports no active job. Triggering ghost data snapshot.");
                            }
                            _lastTbSaysNoJob = tbSaysNoJob;

                            // Если последним действием был ВЫХОД из профиля, жестко глушим заказ
                            bool prevForceUnloaded = _forceProfileUnloaded;
                            _forceProfileUnloaded = (lastProfileLeave > lastProfileLoad);
                            if (prevForceUnloaded && !_forceProfileUnloaded) _desyncGracePeriod = 20;

                            bool logSaysActive = (lastStart > maxEnd);
                            if (_forceProfileUnloaded) logSaysActive = false;
                            _tbLogSaysActive = logSaysActive;

                            if (!string.IsNullOrWhiteSpace(latestDeliveryIdEts)) _tbJobIdEts = latestDeliveryIdEts;
                            if (!string.IsNullOrWhiteSpace(latestDeliveryIdAts)) _tbJobIdAts = latestDeliveryIdAts;

                            if (_currentGame == GameType.Ats && !string.IsNullOrWhiteSpace(latestDeliveryIdAts))
                            {
                                CurrentTbJobId = latestDeliveryIdAts;
                            }
                            else if (_currentGame == GameType.Ets && !string.IsNullOrWhiteSpace(latestDeliveryIdEts))
                            {
                                CurrentTbJobId = latestDeliveryIdEts;
                            }

                            // The TrucksBook id is linked to the delivery record in Telemetry_Data
                            // (LinkCurrentIdentity). The record keeps its key, so a change of the id
                            // source cannot split one delivery into two records.

                            _tbHasActiveJob = logSaysActive && !string.IsNullOrWhiteSpace(CurrentTbJobId);
                            _awaitingTbResponse = _isTbRunning && !_tbHasActiveJob && !_tbSaysNoJob && !_forceProfileUnloaded;

                            if (_tbSaysNoJob && !_telHasJobInfo)
                            {
                                _isRecordingBroken = false;
                                tbState = LocalizeStatus("TB_ONLINE");
                                tbColor = new SolidColorBrush(Color.FromRgb(82, 193, 79));
                            }

                            if (_tbHasActiveJob)
                            {
                                if (!_isRecordingBroken)
                                {
                                    tbState = LocalizeStatus("TB_ONLINE");
                                    tbColor = new SolidColorBrush(Color.FromRgb(82, 193, 79));
                                }
                            }
                            else if (_tbHasActiveJob && !logSaysActive && _deliveredFromLogUntil <= DateTime.Now)
                            {
                                tbState = LocalizeStatus("TB_NOT_RECORDING");
                                tbColor = Brushes.Red;
                                _isRecordingBroken = true;
                            }

                            if (_tbHasActiveJob && _isGhostData)
                            {
                                _isGhostData = false;
                                _ghostDistance = -1f;
                                _ghostDestination = "";
                                _triggerGhostSnapshot = false;
                                WriteLog("TB reports active job. Ghost data cleared.");
                            }

                            if (_desyncGracePeriod > 0)
                            {
                                _desyncGracePeriod--;
                                _desyncSeconds = 0;
                            }
                            // Проверяем рассинхрон только если мы в профиле, иначе нам всё равно
                            else if (_awaitingTbResponse || _awaitingTbUpload || !isProfileLoaded || !_hasEnteredCabin || _forceProfileUnloaded)
                            {
                                _desyncSeconds = 0;
                            }
                            else if (_isTbRunning && !_isRecordingBroken && isGameRunning)
                            {
                                // Рассинхрон проверяем только если в игре РЕАЛЬНО есть активный заказ по телеметрии!
                                // Если в игре свободная езда или заказ отменён — устаревший статус Тракбука не поднимает панику.
                                if (_telHasActiveJob)
                                {
                                    if (!_tbHasActiveJob)
                                    {
                                        _desyncSeconds++;
                                    }
                                    else if (!string.IsNullOrWhiteSpace(CurrentTbJobId) && !string.IsNullOrWhiteSpace(CurrentLastJobId) && !CurrentRecordHasId(CurrentTbJobId))
                                    {
                                        _desyncSeconds++;
                                    }
                                    else
                                    {
                                        _desyncSeconds = 0;
                                    }
                                }
                                else if (isDelivering && _cargoWasLoaded && !_isTrailerAttached && _lastNavDistWithTrailer > 1000)
                                {
                                    // Прицеп физически отцеплен на трассе посреди активного заказа
                                    _desyncSeconds++;
                                }
                                else
                                {
                                    _desyncSeconds = 0;
                                }
                            }
                            else { _desyncSeconds = 0; }

                            bool prevDesync = _isDesync;
                            _isDesync = _desyncSeconds >= 10; // Даем 10 секунд на подтверждение рассинхрона (снижение ложных срабатываний)
                            
                            if (!prevDesync && _isDesync)
                            {
                                WriteLog($"[DIAGNOSTICS] Desync raised. GameType={_currentGame}, ProfileLoaded={isProfileLoaded}, TelJob={_currentTelemetryJobId}, TBJob={(_currentGame == GameType.Ats ? _tbJobIdAts : _tbJobIdEts)}, SavedJob={CurrentLastJobId}, TBHasJob={_tbHasActiveJob}, TelHasJob={_telHasJobInfo}, TrailerAttached={_isTrailerAttached}, CargoLoaded={_cargoWasLoaded}, DesyncCount={_desyncSeconds}");
                            }

                            TbStatus.Text = tbState;
                            TbStatus.Foreground = tbColor;
                        }
                    }
                    else
                    {
                        WriteLog($"TB log not found: {logFilePath}");
                        TbStatus.Text = LocalizeStatus("TB_OFFLINE");
                        TbStatus.Foreground = Brushes.Red;
                    }
                }
                catch (Exception ex)
                {
                    WriteLog($"Error reading TB log: {ex.Message}");
                }
            }

            if (!isGameRunning) return;

            if (_forceProfileUnloaded)
            {
                // Телеметрия перестаёт присылать данные при выходе из профиля.
                // Поэтому принудительно гасим UI из фонового потока, чтобы он не зависал на старых значениях.
                isProfileLoaded = false;
                _hasEnteredCabin = false;
                _telHasJobInfo = false;
                _telHasActiveJob = false;
                isDelivering = false;
                
                GameStatus.Text = LocalizeStatus("GAME_START");
                GameStatus.Foreground = Brushes.Orange;
                
                MaxSpeedValue.Text = "0";
                
                ClearJobUI();
            }

            string oldStatus = StatusValue.Text;

            if (!_isTbRunning && _telHasActiveJob) UpdateStatusUI(LocalizeStatus("TB_CLOSED_NO_REC"), Brushes.Red, false);
            else if (_isRecordingBroken && _telHasActiveJob) UpdateStatusUI(LocalizeStatus("NOT_RECORDING"), Brushes.Red, false);
            else if (!isGameOnline) UpdateStatusUI(uiLanguage == "uk" ? "Очікування гри..." : "Wait for game...", new SolidColorBrush(Color.FromRgb(160, 160, 160)), false);
            else if (_awaitingTbResponse || _forceProfileUnloaded || !isProfileLoaded || !_hasEnteredCabin) UpdateStatusUI(LocalizeStatus("PROFILE_MENU"), Brushes.Orange, false);
            else if (isDelivering && _cargoWasLoaded && !_isTrailerAttached && _lastNavDistWithTrailer > 1000) UpdateStatusUI(LocalizeStatus("TRAILER_DETACHED"), Brushes.Red, false);
            else if (_isDesync) UpdateStatusUI(uiLanguage == "uk" ? "Гра ≠ TB" : "Game ≠ TB", Brushes.Red, false);
            else if (_isRecordingBroken && _telHasJobInfo) UpdateStatusUI(LocalizeStatus("TB_ERROR_CHECK"), Brushes.Red, false);
            else if (isProfileLoaded && _hasEnteredCabin && (_deliveredIndicatorUntil > DateTime.Now || _deliveredFromLogUntil > DateTime.Now) && isPaused && !_telHasActiveJob) UpdateStatusUI(LocalizeStatus("DELIVERED"), new SolidColorBrush(Color.FromRgb(82, 193, 79)), false);
            else if (_telHasActiveJob && !_tbHasActiveJob && _tbSaysNoJob) UpdateStatusUI(LocalizeStatus("KM_NOT_REC"), Brushes.Red, false);
            else if (_orderPaused && !isDelivering && !string.IsNullOrWhiteSpace(CurrentLastJobId)) UpdateStatusUI(LocalizeStatus("ORDER_PAUSED"), Brushes.Orange, false);
            else if (!isDelivering) UpdateStatusUI(LocalizeStatus("FREE_ROAM"), Brushes.White, false);
            else if (isDelivering && !_telHasActiveJob)
            {
                if (_telHasJobInfo)
                {
                    if (_cargoWasLoaded && !_isTrailerAttached && _lastNavDistWithTrailer > 0 && _lastNavDistWithTrailer <= 1000)
                        UpdateStatusUI(uiLanguage == "uk" ? "Здаємо вантаж..." : "Delivering...", Brushes.Orange, false);
                    else
                        UpdateStatusUI(LocalizeStatus("DRIVING_TO_PICKUP"), new SolidColorBrush(Color.FromRgb(122, 197, 205)), false);
                }
                else UpdateStatusUI(LocalizeStatus("WAIT_TB"), Brushes.Orange, false);
            }
            else if (isPaused && _telHasActiveJob) UpdateStatusUI(uiLanguage == "uk" ? "ПАУЗА (Меню)" : "PAUSED (Menu)", Brushes.Yellow, false);
            else if (_tbHasActiveJob) UpdateStatusUI(LocalizeStatus("RECORDING_KM"), new SolidColorBrush(Color.FromRgb(82, 193, 79)), true);
            else if (_awaitingTbUpload) UpdateStatusUI(LocalizeStatus("WAIT_TB_UPLOAD"), Brushes.Orange, false);
            else UpdateStatusUI(LocalizeStatus("WAIT_TB"), Brushes.Orange, false);

            if (StatusValue.Text != oldStatus)
            {
                WriteLog($"Central UI Status changed to: {StatusValue.Text}");
            }
        }

        private void UpdateStatusUI(string text, Brush? color, bool showCheck)
        {
            StatusValue.Text = text;
            StatusValue.Foreground = color ?? Brushes.White;

            // Infer health status from color and react for autohide mode
            HealthStatus newStatus = HealthStatus.Neutral;
            if (color is SolidColorBrush sc)
            {
                var c = sc.Color;
                // Green-ish -> Healthy
                if (c.G > 150 && c.R < 150 && c.B < 150) newStatus = HealthStatus.Healthy;
                // Red-ish -> Error
                else if (c.R > 180 && c.G < 140) newStatus = HealthStatus.Error;
                // Orange/Yellow-ish -> Warning
                else if (c.R > 180 && c.G > 120 && c.B < 140) newStatus = HealthStatus.Warning;
                else newStatus = HealthStatus.Neutral;
            }
            else if (color == Brushes.Red) newStatus = HealthStatus.Error;
            else if (color == Brushes.Orange || color == Brushes.Yellow) newStatus = HealthStatus.Warning;
            else if (color == Brushes.White) newStatus = HealthStatus.Healthy;

            OnStatusLevelChanged(newStatus);
        }

        private void ClearAllJobData()
        {
            maxSpeedKmh = 0; isRace = false; lastPlannedDistance = 0; jobDrivenDistance = 0; _lastTickOdometer = -1; _odo.Break(); _cargoWasLoaded = false;
            _lastJobIdEts = ""; _lastJobIdAts = "";
            _tbJobIdEts = ""; _tbJobIdAts = "";
            _lastDeliveredJobIdEts = ""; _lastDeliveredJobIdAts = "";
            _jobStates.Clear();
            MaxSpeedValue.Text = "0"; RouteText = uiLanguage == "uk" ? "НЕ ВИЗНАЧЕНО" : "NOT DEFINED"; DistanceInfo.Text = GetZeroDistanceText();
            UpdateDeliveryTypeUI(0); SaveState();
        }

        private void ClearJobUI()
        {
            RouteText = uiLanguage == "uk" ? "НЕ ВИЗНАЧЕНО" : "NOT DEFINED";
            DistanceInfo.Text = GetZeroDistanceText();
        }

        /// <summary>
        /// A new telemetry session starts: nothing seen before it (events, readings, GPS state)
        /// may be applied to the delivery that telemetry restores next.
        /// </summary>
        private void ResetDeliverySessionTracking()
        {
            _sessionJobConfirmed = false;
            // Job flags of the next session start from a new base.
            _jobEvents.Reset();
            _pendingOrderPaused = false;
            _pendingOrderResumed = false;
            // An event from the session that just ended cannot be attributed any more.
            _cancelReview.NoteBreak(Environment.TickCount64);
            if (_cancelReview.IsOpen)
            {
                _cancelReview.Close();
                LogDeliveryDiag("cancel-ignored", "telemetry session ended during the review; progress kept");
            }
            _pendingNewJobKey = "";
            _pendingNewJobTicks = 0;
            _lastIdentityDiag = "";
            _lastPosX = double.NaN;
            _lastPosZ = double.NaN;
            _lastPosSampleMs = 0;
            _lastSeenOdometer = -1;
            _lastGameTimeMinutes = 0;
            _routeTotal.Reset();
            _odo.Break();
        }

        private void ClearCurrentGameJobData()
        {
            _routeTotal.Reset();
            maxSpeedKmh = 0; isRace = false; lastPlannedDistance = 0; jobDrivenDistance = 0; _lastTickOdometer = -1; _odo.Break(); _cargoWasLoaded = false;
            _tripMaxSpeedKmh = 0f;
            _tripTrackingActive = false;
            CurrentLastJobId = "";
            MaxSpeedValue.Text = "0";
            UpdateDeliveryTypeUI(0);
            ClearJobUI();
            _deliveryTimer.Reset();
            SaveState();
        }

        private void ResetCurrentGameSessionState()
        {
            _awaitingTelemetryJob = true;
            ResetDeliverySessionTracking();
            _kmLedgerRecordId = "";
            jobDrivenDistance = 0;
            maxSpeedKmh = 0;
            isRace = false;
            _cargoWasLoaded = false;
            _hasEnteredCabin = false;
            _lastNavDistWithTrailer = 0f;
            _lastTickOdometer = -1; _odo.Break();
            _tripMaxSpeedKmh = 0f;
            _tripTrackingActive = false;
            MaxSpeedValue.Text = "0";
            UpdateDeliveryTypeUI(0);
            ClearJobUI();
            _deliveryTimer.Reset();
        }

        private void LoadOrInitJobState(string jobId, bool isNewJob = false)
        {
            if (string.IsNullOrWhiteSpace(jobId)) return;

            string stateKey = GetJobStateKey(jobId);

            if (!_jobStates.TryGetValue(stateKey, out var state))
            {
                // Which stored record belongs to the delivery is decided by DeliveryIdentityResolver
                // before this call, so a record is only ever looked up by its own id here. A
                // delivery without a record starts empty: it never inherits the counters of the
                // delivery that was tracked before it.
                state = LoadIndividualJobFile(_currentGame, jobId) ?? new JobState
                {
                    SchemaVersion = JobState.CurrentSchema,
                    TelemetryId = jobId,
                    LastUpdatedUtc = DateTime.UtcNow
                };
                _jobStates[stateKey] = state;
            }

            if (state == null) return;
            state.Normalize(UseMiles);

            // If the state already has saved progress (driven distance or cargo was loaded), this is a resumed job, not a new one!
            if (isNewJob && state.HasProgress)
            {
                WriteLog($"Job {jobId} was flagged as new, but has existing progress (dist: {state.DrivenKm:0.0} km, cargoLoaded: {state.CargoWasLoaded}). Preserving saved progress.");
                isNewJob = false;
            }

            if (isNewJob)
            {
                state.CargoWasLoaded = false;
                state.DrivenKm = 0;
                state.LastTotalKm = 0;
                state.LastNavRemainingKm = 0;
                state.PlannedKm = 0;
                _routeTotal.Reset();
                state.DrivenDistance = 0;
                state.MaxSpeedKmh = 0;
                state.IsRace = false;
                state.TrailerWasAttachedBeforeLoading = false;
                state.LastNavDistWithTrailer = 0f;
                state.HasLocationWarning = false;
                state.HadRollback = false;
                state.OrderPaused = false;
                state.Odometer = new OdometerLedger();
                if (CurrentLastJobId == jobId) BindLedger(jobId, state);
                state.TripData = new TripState();
                WriteLog($"New job — all state reset for: {jobId}");
                // Сбрасываем переменные сразу и сохраняем на диск
                jobDrivenDistance = 0;
                maxSpeedKmh = 0;
                isRace = false;
                _cargoWasLoaded = false;
                _trailerWasAttachedBeforeLoading = false;
                _lastNavDistWithTrailer = 0f;
                _lastTickOdometer = -1; _odo.Break();
                _tripMaxSpeedKmh = 0f;
                _tripSpeedSumKmh = 0f;
                _tripSpeedSamples = 0;
                _tripTotalFuelConsumed = 0f;
                _tripTruckDamage = 0f;
                _tripTrailerDamage = 0f;
                _tripCargoDamage = 0f;
                _tripFinesTotal = 0;
                _tripFines.Clear();
                _tripTrackingActive = false;
                _tripOrigin = "";
                _tripDestination = "";
                _tripCargoName = "";
                MaxSpeedValue.Text = "0";
                _deliveryTimer.Reset();
                _jobStates[stateKey] = state;
                SaveJobState();
                return;
            }

            _jobDrivenKm = state.DrivenKm;
            if (CurrentLastJobId == jobId)
            {
                BindLedger(jobId, state);
                _jobDrivenKm = _kmLedger.TotalKm;
            }
            // The saved total is held until the GPS is trustworthy again; the first odometer
            // reading after the restore is only a new base.
            _routeTotal.Restore(state.PlannedKm, state.LastTotalKm, state.LastNavRemainingKm);
            _odo.Break();
            _cargoWasLoaded = _jobDrivenKm > 0 || state.CargoWasLoaded;
            _trailerWasAttachedBeforeLoading = state.TrailerWasAttachedBeforeLoading;
            _lastNavDistWithTrailer = state.LastNavDistWithTrailer;

            // ВАЖНО: Максимальная скорость восстанавливается только если груз уже был загружен (Фаза 2).
            // До момента сцепки (Фаза 1: To pickup...) максимальная скорость рейса всегда равна 0!
            if (_cargoWasLoaded)
            {
                if (state.MaxSpeedKmh > 0)
                {
                    maxSpeedKmh = Math.Max(maxSpeedKmh, state.MaxSpeedKmh);
                }
                else if (state.TripData != null && state.TripData.MaxSpeedKmh > 0)
                {
                    int tripMax = (int)Math.Round(state.TripData.MaxSpeedKmh * (UseMiles ? KmToMiles : 1f));
                    maxSpeedKmh = Math.Max(maxSpeedKmh, tripMax);
                }
            }
            else
            {
                maxSpeedKmh = 0;
            }
            state.MaxSpeedKmh = maxSpeedKmh;

            isRace = state.IsRace || (maxSpeedKmh > (UseMiles ? 81 : 100));
            MaxSpeedValue.Text = maxSpeedKmh.ToString();
            _lastTickOdometer = -1; _odo.Break();

            if (state.TripData != null)
            {
                _tripStartTimeUtc = state.TripData.StartTimeUtc;
                _tripStartFuel = state.TripData.StartFuel;
                _tripLastFuel = state.TripData.LastFuel;
                _tripTotalFuelConsumed = state.TripData.TotalFuelConsumed;
                _tripSpeedSumKmh = state.TripData.SpeedSumKmh;
                _tripSpeedSamples = state.TripData.SpeedSamples;
                _tripOrigin = state.TripData.Origin;
                _tripDestination = state.TripData.Destination;
                _tripCargoName = state.TripData.CargoName;
                _tripIncome = state.TripData.Income;
                _tripTruckBrand = state.TripData.TruckBrand;
                _tripTruckName = state.TripData.TruckName;
                _tripPlannedDistKm = state.TripData.PlannedDistKm;
                _tripTrackingActive = state.TripData.TrackingActive;
                _tripTruckDamage = state.TripData.TruckDamage;
                _tripTrailerDamage = state.TripData.TrailerDamage;
                _tripCargoDamage = state.TripData.CargoDamage;
                _tripMaxSpeedKmh = _cargoWasLoaded ? Math.Max(_tripMaxSpeedKmh, state.TripData.MaxSpeedKmh) : 0f;
                _tripPlayMode = state.TripData.PlayMode;
                _tripFinesTotal = state.TripData.FinesTotal;
                if (state.TripData.Fines != null)
                {
                    lock (_tripFines) { _tripFines = new List<TripFine>(state.TripData.Fines); }
                }
                _deliveryTimer.Restore(state.TripData.ActiveDurationTicks);
            }
            else
            {
                _tripMaxSpeedKmh = 0f;
            }

            // Не вызываем SaveJobState() здесь: не хотим перезаписать CargoWasLoaded=true в файле
            // до того, как телеметрия подтвердит сцепку.
        }



        /// <param name="cargoReset">An earlier save from before the cargo was taken was loaded: the record goes back to "to pickup".</param>
        private void SaveJobState(bool cargoReset = false)
        {
            if (_awaitingTelemetryJob) return;

            // The record keeps its key for the whole delivery. Other ids of the same delivery
            // (TrucksBook id, fingerprint) are linked as aliases, never by moving the record.
            if (string.IsNullOrWhiteSpace(CurrentLastJobId))
            {
                SaveState();
                return;
            }

            string stateKey = GetJobStateKey(CurrentLastJobId);
            _jobStates.TryGetValue(stateKey, out var oldState);
            oldState?.Normalize(UseMiles);

            // Empty runtime values (menu, reconnect, a half-restored session) never replace the
            // last usable snapshot of a delivery that already has cargo.
            if (oldState != null && oldState.CargoWasLoaded && !_cargoWasLoaded && !cargoReset)
            {
                SaveState();
                return;
            }

            _deliveryTimer.Flush();

            // With the ledger of this record loaded, the ledger is the distance: it goes down when
            // an earlier save is loaded. Without it the stored distance only grows.
            bool ledgerBound = LedgerBoundToCurrentRecord;
            double drivenKm = _cargoWasLoaded ? (ledgerBound ? _kmLedger.TotalKm : _jobDrivenKm) : 0;
            var jobState = new JobState
            {
                SchemaVersion = JobState.CurrentSchema,
                TelemetryId = CurrentLastJobId,
                DrivenKm = drivenKm,
                DrivenDistance = (float)DeliveryUnits.KmToDisplay(drivenKm, UseMiles),
                PlannedKm = _routeTotal.PlannedKm,
                LastTotalKm = _routeTotal.LastTotalKm,
                LastNavRemainingKm = _routeTotal.LastRemainingKm,
                Aliases = oldState != null ? new List<string>(oldState.RecordAliases) : new List<string>(),
                TrucksBookIds = oldState?.TrucksBookIds != null ? new List<string>(oldState.TrucksBookIds) : new List<string>(),
                Fingerprint = oldState?.Fingerprint,
                LastUpdatedUtc = DateTime.UtcNow,
                MaxSpeedKmh = _cargoWasLoaded ? maxSpeedKmh : 0,
                IsRace = _cargoWasLoaded && isRace,
                CargoWasLoaded = _cargoWasLoaded,
                TrailerWasAttachedBeforeLoading = _trailerWasAttachedBeforeLoading,
                LastNavDistWithTrailer = _lastNavDistWithTrailer,
                Odometer = ledgerBound ? _kmLedger.Copy() : oldState?.Odometer,
                OrderPaused = ledgerBound ? _orderPaused : oldState?.OrderPaused ?? false,
                HadRollback = ledgerBound ? _deliveryRolledBack : oldState?.HadRollback ?? false
            };

            if (oldState != null)
            {
                // Without the ledger the distance of one delivery only grows.
                if (!ledgerBound && oldState.DrivenKm > jobState.DrivenKm)
                {
                    jobState.DrivenKm = oldState.DrivenKm;
                    jobState.DrivenDistance = (float)DeliveryUnits.KmToDisplay(oldState.DrivenKm, UseMiles);
                    if (_cargoWasLoaded) _jobDrivenKm = oldState.DrivenKm;
                }
                if (jobState.PlannedKm <= 0) jobState.PlannedKm = oldState.PlannedKm;
                if (jobState.LastTotalKm <= 0 && oldState.LastTotalKm > 0)
                {
                    jobState.LastTotalKm = oldState.LastTotalKm;
                    jobState.LastNavRemainingKm = oldState.LastNavRemainingKm;
                }
                if (_lastNavDistWithTrailer == 0 && oldState.LastNavDistWithTrailer > 0)
                {
                    _lastNavDistWithTrailer = oldState.LastNavDistWithTrailer;
                    jobState.LastNavDistWithTrailer = _lastNavDistWithTrailer;
                }
                if (_cargoWasLoaded)
                {
                    if (maxSpeedKmh == 0 && oldState.MaxSpeedKmh > 0)
                    {
                        maxSpeedKmh = oldState.MaxSpeedKmh;
                        jobState.MaxSpeedKmh = maxSpeedKmh;
                        isRace = oldState.IsRace;
                        jobState.IsRace = isRace;
                    }
                    if (_tripMaxSpeedKmh == 0 && oldState.TripData != null && oldState.TripData.MaxSpeedKmh > 0)
                    {
                        _tripMaxSpeedKmh = oldState.TripData.MaxSpeedKmh;
                    }
                }
                jobState.LastLocationX = oldState.LastLocationX;
                jobState.LastLocationZ = oldState.LastLocationZ;
                jobState.HasLocationWarning = oldState.HasLocationWarning;
            }

            jobState.TripData.StartTimeUtc = _tripStartTimeUtc;
            jobState.TripData.StartFuel = _tripStartFuel;
            jobState.TripData.LastFuel = _tripLastFuel;
            jobState.TripData.TotalFuelConsumed = _tripTotalFuelConsumed;
            jobState.TripData.SpeedSumKmh = _tripSpeedSumKmh;
            jobState.TripData.SpeedSamples = _tripSpeedSamples;
            jobState.TripData.Origin = _tripOrigin;
            jobState.TripData.Destination = _tripDestination;
            jobState.TripData.CargoName = _tripCargoName;
            jobState.TripData.Income = _tripIncome;
            jobState.TripData.TruckBrand = _tripTruckBrand;
            jobState.TripData.TruckName = _tripTruckName;
            jobState.TripData.PlannedDistKm = _tripPlannedDistKm;
            jobState.TripData.TrackingActive = _tripTrackingActive;
            jobState.TripData.TruckDamage = _tripTruckDamage;
            jobState.TripData.TrailerDamage = _tripTrailerDamage;
            jobState.TripData.CargoDamage = _tripCargoDamage;
            jobState.TripData.MaxSpeedKmh = _cargoWasLoaded ? _tripMaxSpeedKmh : 0f;
            jobState.TripData.PlayMode = _tripPlayMode;
            jobState.TripData.FinesTotal = _tripFinesTotal;
            lock (_tripFines) { jobState.TripData.Fines = new List<TripFine>(_tripFines); }
            jobState.TripData.ActiveDurationTicks = _deliveryTimer.GetTicks();

            _jobStates[stateKey] = jobState;

            // Сохраняем отдельный файл заказа в папке игры
            SaveIndividualJobFile(_currentGame, CurrentLastJobId, jobState);

            SaveState();
        }
        // ==================== DELIVERY IDENTITY AND TRANSITIONS ====================

        private IEnumerable<IDeliveryRecord> CurrentGameJobRecords()
        {
            string prefix = _currentGame == GameType.Ats ? "ats:" : "ets:";
            var records = new List<IDeliveryRecord>();
            foreach (var kvp in _jobStates)
            {
                // A delivery that only waits for its logbook entry is finished: it is never continued.
                if (kvp.Key.StartsWith(prefix, StringComparison.Ordinal) && kvp.Value.PendingTrip == null) records.Add(kvp.Value);
            }
            return records;
        }

        /// <summary>True when the id is the key or a linked id of the delivery being tracked.</summary>
        private bool CurrentRecordHasId(string id)
        {
            if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(CurrentLastJobId)) return false;
            if (CurrentLastJobId == id) return true;
            return _jobStates.TryGetValue(GetJobStateKey(CurrentLastJobId), out var state)
                && DeliveryIdentityResolver.HasId(state, id);
        }

        private bool IsCancelledIdentity(string resolvedJobId, string telemetryJobId, string fingerprintKey)
        {
            return (!string.IsNullOrWhiteSpace(resolvedJobId) && _cancelledJobs.Contains(resolvedJobId))
                || (!string.IsNullOrWhiteSpace(telemetryJobId) && _cancelledJobs.Contains(telemetryJobId))
                || (!string.IsNullOrWhiteSpace(fingerprintKey) && _cancelledJobs.Contains(fingerprintKey));
        }

        /// <summary>
        /// Links every confirmed id of the delivery to its one record. Adding the same id again
        /// changes nothing, so the link survives repeats and restarts.
        /// </summary>
        private void LinkCurrentIdentity(string recordId, string confirmedTbId, string legacyTelemetryId, DeliveryFingerprint fingerprint)
        {
            if (string.IsNullOrWhiteSpace(recordId)) return;
            if (!_jobStates.TryGetValue(GetJobStateKey(recordId), out var state)) return;

            bool changed = false;
            if (fingerprint.IsComplete)
            {
                if (state.Fingerprint == null)
                {
                    state.Fingerprint = fingerprint;
                    changed = true;
                    LogDeliveryDiag("identity", $"order attributes linked to record '{recordId}'");
                }
                else if (!state.Fingerprint.Matches(fingerprint))
                {
                    // Not the same order: nothing of it may be linked to this record.
                    return;
                }
                changed |= AddAlias(state, fingerprint.ToKey());
            }
            if (!string.IsNullOrWhiteSpace(confirmedTbId) && !DeliveryIdentityResolver.HasId(state, confirmedTbId))
            {
                if (state.RecordTrucksBookIds.Count == 0)
                {
                    // TrucksBook joined in the middle of the delivery: its first confirmed id.
                    state.TrucksBookIds.Add(confirmedTbId);
                    changed = true;
                    LogDeliveryDiag("identity", $"TrucksBook id {confirmedTbId} linked to record '{recordId}'");
                }
                // A record that already has another TrucksBook id is another delivery: not linked.
            }
            // The legacy key is kept only for records that came from an older version.
            if (state.Fingerprint == null) changed |= AddAlias(state, legacyTelemetryId);

            if (changed && state.HasProgress) SaveJobState();
        }

        private static bool AddAlias(JobState state, string id)
        {
            if (string.IsNullOrWhiteSpace(id) || DeliveryIdentityResolver.HasId(state, id)) return false;
            state.RecordAliases.Add(id);
            return true;
        }

        // ==================== PAUSED ORDER, ROLLBACK, ODOMETER LEDGER ====================

        private static string TruckKeyOf(SCSTelemetry data)
        {
            string id = data.TruckValues?.ConstantsValues?.Id ?? "";
            if (string.IsNullOrWhiteSpace(id)) return "";
            return id + "|" + (data.TruckValues?.ConstantsValues?.LicensePlate ?? "");
        }

        /// <summary>Makes the ledger, pause and rollback marks those of the tracked record.</summary>
        private void EnsureLedgerForCurrentRecord()
        {
            string id = CurrentLastJobId ?? "";
            if (_kmLedgerRecordId == id) return;
            JobState? state = null;
            if (id.Length > 0) _jobStates.TryGetValue(GetJobStateKey(id), out state);
            BindLedger(id, state);
        }

        private void BindLedger(string recordId, JobState? state)
        {
            _kmLedgerRecordId = recordId ?? "";
            if (state == null)
            {
                _kmLedger = new OdometerLedger();
                _orderPaused = false;
                _deliveryRolledBack = false;
                return;
            }
            state.Normalize(UseMiles);
            _kmLedger = state.Odometer?.Copy()
                ?? (state.DrivenKm > 0 ? OdometerLedger.FromLegacy(state.DrivenKm) : new OdometerLedger());
            _orderPaused = state.OrderPaused;
            _deliveryRolledBack = state.HadRollback;
        }

        /// <summary>The ledger is the distance of the tracked record (not of another one).</summary>
        private bool LedgerBoundToCurrentRecord =>
            !string.IsNullOrWhiteSpace(CurrentLastJobId) && _kmLedgerRecordId == CurrentLastJobId;

        /// <summary>
        /// An earlier save was loaded: the distance is what it was at the save. If the save is from
        /// before the cargo was taken, the delivery goes back to "to pickup".
        /// </summary>
        /// <summary>
        /// An earlier save was loaded during the delivery. The driven distance, the max speed and
        /// the other trip stats are kept; the odometer counts on from the loaded value.
        /// </summary>
        private void ApplyRollback(double odometerKm)
        {
            _deliveryRolledBack = true;
            _odo.Break();
            _lastTickOdometer = -1;
            _routeTotal.NotifyDiscontinuity();
            _jobDrivenKm = _kmLedger.TotalKm;
            LogDeliveryDiag("rollback", $"earlier save loaded: odometer {odometerKm:0.00} km, distance kept: {_jobDrivenKm:0.00} km");
            SaveJobState();
        }

        private void ShowPausedOrderUI()
        {
            RouteText = uiLanguage == "uk" ? "ЗАМОВЛЕННЯ ПРИЗУПИНЕНО" : "ORDER SUSPENDED";
            int drivenInt = Math.Max(0, (int)Math.Floor(jobDrivenDistance));
            double totalKm = _routeTotal.LastTotalKm > 0 ? _routeTotal.LastTotalKm : _routeTotal.PlannedKm;
            int totalInt = Math.Max(drivenInt, (int)Math.Floor(DeliveryUnits.KmToDisplay(totalKm, UseMiles)));
            DistanceInfo.Text = totalInt > 0 ? $"{drivenInt} / {totalInt} {GetDistanceUnitShort()}" : $"{drivenInt} {GetDistanceUnitShort()}";
        }

        /// <summary>Counters shown for the delivery being tracked. Stored records are not touched.</summary>
        private void ResetRuntimeJobCounters()
        {
            _kmLedgerRecordId = "";
            _kmLedger = new OdometerLedger();
            _orderPaused = false;
            _deliveryRolledBack = false;
            _jobDrivenKm = 0;
            maxSpeedKmh = 0;
            isRace = false;
            _cargoWasLoaded = false;
            _trailerWasAttachedBeforeLoading = false;
            _lastNavDistWithTrailer = 0f;
            _tripTrackingActive = false;
            _tripMaxSpeedKmh = 0f;
            _routeTotal.Reset();
            _odo.Break();
            _lastTickOdometer = -1;
            _deliveryTimer.Reset();
        }

        /// <summary>
        /// A cancel event of the game is never applied at once: the event does not say which order
        /// it means. It is put under review and decided from the telemetry that follows
        /// (ReviewCancelEvent). An event that arrives when this session tracks nothing is dropped.
        /// </summary>
        private void OpenCancelReview(string reason)
        {
            bool tracked = _sessionJobConfirmed && !string.IsNullOrWhiteSpace(CurrentLastJobId);
            if (!tracked)
            {
                LogDeliveryDiag("cancel-ignored", $"{reason}: no delivery confirmed in this session");
                return;
            }
            _cancelReview.Open(CurrentLastJobId, Environment.TickCount64);
            LogDeliveryDiag("cancel-review", $"{reason}: snapshot kept until it is clear whose event it is");
        }

        /// <summary>
        /// One telemetry reading for an open review. Called after save loads / breaks were noted
        /// and the order in the game was matched, so those always count before the event does.
        /// </summary>
        private void ReviewCancelEvent(long nowMs, bool onJob, DeliveryMatch identity)
        {
            if (!_cancelReview.IsOpen) return;

            string recordId = _cancelReview.RecordId;
            if (recordId != CurrentLastJobId)
            {
                _cancelReview.Close();
                LogDeliveryDiag("cancel-ignored", "another delivery is tracked now; the event is not applied");
                return;
            }

            bool? trackedOrderShown = identity.Kind == DeliveryMatchKind.Ambiguous
                ? null
                : identity.Kind == DeliveryMatchKind.Existing && identity.Key == recordId;
            ApplyCancelDecision(_cancelReview.Observe(nowMs, onJob, trackedOrderShown), _cancelReview.LastReason);
        }

        private void ApplyCancelDecision(CancelDecision decision, string why)
        {
            if (decision == CancelDecision.Confirmed)
            {
                LogDeliveryDiag("cancelled", $"cancel event confirmed: {why}");
                HandleJobCancelled($"telemetry.JobCancelled event ({why})");
            }
            else if (decision == CancelDecision.Rejected)
            {
                LogDeliveryDiag("cancel-ignored", $"cancel event not applied: {why}; progress kept");
            }
        }

        /// <summary>
        /// Notices that the game state jumped between two readings: an earlier save was loaded,
        /// telemetry was silent, or the truck was moved (teleport, ferry, service).
        /// </summary>
        private string? DetectDiscontinuity(SCSTelemetry data, float odometerKm, float speedMs, long nowMs)
        {
            string? reason = null;
            double x = data.TruckValues.CurrentValues.PositionValue.Position.X;
            double z = data.TruckValues.CurrentValues.PositionValue.Position.Z;
            uint gameMinutes = data.CommonValues?.GameTime?.Value ?? 0;
            long elapsedMs = nowMs - _lastPosSampleMs;

            if (_lastPosSampleMs != 0)
            {
                if (_lastSeenOdometer > 0 && odometerKm > 0 && odometerKm < _lastSeenOdometer - 0.05f)
                    reason = "odometer-went-back";
                else if (_lastGameTimeMinutes > 0 && gameMinutes > 0 && gameMinutes + 2 < _lastGameTimeMinutes)
                    reason = "game-time-went-back";
                else if (elapsedMs > OdometerAccumulator.MaxSampleGapMs)
                    reason = "telemetry-gap";
                else if (!double.IsNaN(_lastPosX) && (x != 0 || z != 0))
                {
                    double moved = Math.Sqrt(Math.Pow(x - _lastPosX, 2) + Math.Pow(z - _lastPosZ, 2));
                    double allowed = Math.Max(60.0, (Math.Abs(speedMs) + 15.0) * (Math.Max(elapsedMs, 1) / 1000.0) * 2.0);
                    if (moved > allowed) reason = "truck-moved";
                }
            }

            if (x != 0 || z != 0) { _lastPosX = x; _lastPosZ = z; }
            _lastPosSampleMs = nowMs;
            if (odometerKm > 0) _lastSeenOdometer = odometerKm;
            if (gameMinutes > 0) _lastGameTimeMinutes = gameMinutes;
            return reason;
        }

        private void NoteDiscontinuity(string reason, bool rewind)
        {
            _odo.Break();
            _lastTickOdometer = -1;
            _routeTotal.NotifyDiscontinuity();
            // Noted before any cancel event is looked at: an event around a break is not trusted.
            _cancelReview.NoteBreak(Environment.TickCount64);
            if (rewind && _jobCancelledOrDeliveredFlag && !_pendingDeliveryData && !_pendingCancelledData)
            {
                // A delivered/cancelled mark belongs to the timeline before the loaded save.
                _jobCancelledOrDeliveredFlag = false;
            }
            LogDeliveryDiag("break", reason);
        }

        /// <summary>
        /// Diagnostics for delivery tracking. Contains ids of the order and counters only: no
        /// tokens, names, plates or other personal data.
        /// </summary>
        private void LogDeliveryDiag(string what, string reason)
        {
            try
            {
                string fp = _currentFingerprint != null && _currentFingerprint.IsComplete ? _currentFingerprint.ToKey() : "-";
                WriteLog($"[DELIVERY-DIAG] {what}: {reason} | game={_currentGame} profileLoaded={isProfileLoaded} cabin={_hasEnteredCabin} " +
                    $"record='{CurrentLastJobId}' tbId='{CurrentTbJobId}' tbActive={_tbHasActiveJob} tbRunning={_isTbRunning} order={fp} legacyId='{_currentTelemetryJobId}' " +
                    $"cargoLoaded={_cargoWasLoaded} trailer={_isTrailerAttached} navM={_lastValidNavDist:0} navZeroTicks={_navZeroTicks} odoKm={_lastSeenOdometer:0.0} " +
                    $"drivenKm={_jobDrivenKm:0.00} totalKm={_routeTotal.LastTotalKm:0.0} plannedKm={_routeTotal.PlannedKm:0} gpsReady={_routeTotal.GpsReady}");
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"[DELIVERY-DIAG] {ex}"); }
        }

        private string? TryExtractTbJobId(string line)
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

            // Формат: "File (1778553643) is yours"
            match = Regex.Match(line, "File\\s*\\((?<id>\\d+)\\)\\s*is\\s*yours", RegexOptions.IgnoreCase);
            if (match.Success) return match.Groups["id"].Value.Trim();

            return null;
        }

        private bool GetTbActiveJobFromFolders(out string? jobId, out (string jobId, DateTime lastWriteTime)? deliveredInfo)
        {
            jobId = null;
            deliveredInfo = null;
            try
            {
                if (Directory.Exists(deliveriesFolderPath))
                {
                    var file = Directory.GetFiles(deliveriesFolderPath, "*", SearchOption.TopDirectoryOnly)
                        .Select(Path.GetFileName)
                        .FirstOrDefault(name => !string.IsNullOrWhiteSpace(name));

                    if (!string.IsNullOrWhiteSpace(file))
                    {
                        jobId = Path.GetFileNameWithoutExtension(file);
                        return true;
                    }
                }

                if (Directory.Exists(deliveredFolderPath))
                {
                    var deliveredFile = Directory.GetFiles(deliveredFolderPath, "*", SearchOption.TopDirectoryOnly)
                        .Select(path => new FileInfo(path))
                        .OrderByDescending(info => info.LastWriteTimeUtc)
                        .FirstOrDefault();

                    if (deliveredFile != null)
                    {
                        deliveredInfo = (Path.GetFileNameWithoutExtension(deliveredFile.Name), deliveredFile.LastWriteTimeUtc.ToLocalTime());
                    }
                }
            }
            catch (Exception ex)
            {
                WriteLog($"Error reading TB deliveries folder: {ex.Message}");
            }

            return false;
        }

        public void SaveStatePublic() => SaveState();

        // Show update success dialog if applicable (both the normal startup and HUD mode).
        private async Task ShowUpdateSuccessIfUpdatedAsync()
        {
            // Once per run: switching from HUD to another mode later shows the main window and
            // runs Loaded, which must not show the notes again.
            if (_updateSuccessHandled) return;
            _updateSuccessHandled = true;

            var args = Environment.GetCommandLineArgs();
            if (!Array.Exists(args, arg => arg == "--updated")) return;

            // Fallback: если release body не был сохранён предыдущей версией,
            // подтягиваем его из GitHub API
            if (string.IsNullOrWhiteSpace(LatestReleaseBody))
            {
                await FetchLatestReleaseNotesAsync();
            }

            var successWindow = new UpdateSuccessWindow(uiLanguage, LatestReleaseUrl, LatestReleaseName, LatestReleaseBody);
            // In HUD mode the main window is hidden: an owned window of a hidden owner is not shown.
            if (IsVisible) successWindow.Owner = this;
            else if (_hudWindow != null && _hudWindow.IsVisible) successWindow.Owner = _hudWindow;
            successWindow.ShowDialog();

            // Clear the URL after showing it
            LatestReleaseUrl = null;
            LatestReleaseName = null;
            LatestReleaseBody = null;
            SaveState();
        }

        private void UpdateSupporterVisuals()
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.Invoke(UpdateSupporterVisuals);
                return;
            }

            bool isSupporter = LicenseManager.Instance.Status == "active";

            if (isSupporter)
            {
                StartupLogo.Fill = new System.Windows.Media.SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#F5C542"));
            }
            else
            {
                StartupLogo.Fill = new System.Windows.Media.SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#7AC5CD"));

                CloudSyncEnabled = false;
                CloudSyncRevision = null;
                CloudSyncUpdatedAt = null;
                LastCloudSyncAttempt = null;
                CloudSyncStatus = "";

                // Reset Premium Features
                SpeedLimiterService.Instance.Disable();

                if (_uiMode == "custom" || _uiMode == "hud")
                {
                    OnUIModeChanged("full");
                }
                _showDistance = true;
                _showRoute = true;
                _showBottomInfo = true;

                // Reset Appearance to free defaults
                SavedTheme = "classic";
                SavedAccent = "teal";
                SavedCardStyle = "standard";
                SavedAccentMode = "standard";
                SavedCustomAccents.Clear();
                ActiveCustomAccents.Clear();

                SkipBetaUpdates = true;
            }

            ApplyAppearance();
            _settingsWindow?.UpdateLicenseUI();
            _settingsWindow?.SyncGeneralValues();
            _settingsWindow?.SyncAppearanceValues();
            _settingsWindow?.UpdateCloudTab();

            SaveState();
        }

        internal readonly record struct SavedPositions(double MainLeft, double MainTop, double HudLeft, double HudTop, double HudCenterLeft);

        /// <summary>
        /// Saved window positions as stored, only checked to be numbers. Whether they fit a
        /// monitor is decided when the window is shown, from its visible card: the transparent
        /// margin around a card placed at a screen edge lies off screen, and a monitor that is not
        /// connected yet must not cost the position. NaN where nothing usable is saved.
        /// </summary>
        internal static SavedPositions ReadSavedPositions(AppState state)
        {
            bool main = double.IsFinite(state.Left) && double.IsFinite(state.Top);
            bool hud = double.IsFinite(state.HudTop) && (double.IsFinite(state.HudLeft) || double.IsFinite(state.HudCenterLeft));
            return new SavedPositions(
                main ? state.Left : double.NaN,
                main ? state.Top : double.NaN,
                hud && double.IsFinite(state.HudLeft) ? state.HudLeft : double.NaN,
                hud ? state.HudTop : double.NaN,
                hud && double.IsFinite(state.HudCenterLeft) ? state.HudCenterLeft : double.NaN);
        }

        /// <summary>Main window position of the oldest, pipe-separated state format (fields 4 and 5).</summary>
        internal static bool TryReadLegacyPosition(string[] parts, out double left, out double top)
        {
            left = double.NaN;
            top = double.NaN;
            if (parts == null || parts.Length < 6) return false;
            if (!double.TryParse(parts[4], out var l) || !double.TryParse(parts[5], out var t)) return false;
            if (!double.IsFinite(l) || !double.IsFinite(t)) return false;
            left = l;
            top = t;
            return true;
        }

        internal AppState GetCurrentAppState()
        {
            // Never persist maximized/minimized geometry: it is what pinned windows to a corner
            // (or off-screen) after a restart.
            // Main window and HUD: the positions the user chose, not where the windows happen to be
            // right now (CommitMainPosition / CommitHudPosition).
            var settingsPos = _settingsWindow != null ? WindowGuard.GetSavablePosition(_settingsWindow) : new Point(double.NaN, double.NaN);
            if (!double.IsNaN(settingsPos.X) && !double.IsNaN(settingsPos.Y))
            {
                _savedSettingsLeft = settingsPos.X;
                _savedSettingsTop = settingsPos.Y;
            }
            return new AppState
            {
                Left = _savedMainLeft,
                Top = _savedMainTop,
                HudLeft = _savedHudLeft,
                HudTop = _savedHudTop,
                HudCenterLeft = _savedHudCenterLeft,
                HudShowCurrentSpeed = _hudShowCurrentSpeed,
                HudShowMaxSpeed = _hudShowMaxSpeed,
                HudShowDeliveryType = _hudShowDeliveryType,
                ShowDistance = _showDistance,
                ShowBottomInfo = _showBottomInfo,
                ShowRoute = _showRoute,
                UIMode = _uiMode,
                WindowOpacity = windowOpacity,
                IsSplitOpacityEnabled = isSplitOpacityEnabled,
                BackgroundOpacity = backgroundOpacity,
                TextOpacity = textOpacity,
                UiLanguage = uiLanguage,
                AutoHideEnabled = _autoHideEnabled,
                SettingsLeft = _savedSettingsLeft,
                SettingsTop = _savedSettingsTop,
                UiScale = _uiScale,
                CancelledJobs = _cancelledJobs.ToList(),
                HardwareHash = LicenseManager.Instance.HardwareHash,
                CachedFeatures = LicenseManager.Instance.GetFeaturesList(),
                LastLicenseValidation = LicenseManager.Instance.LastValidationTime,
                LicensePlan = LicenseManager.Instance.CurrentPlan,
                LicenseSource = LicenseManager.Instance.Source,
                LicenseStatus = LicenseManager.Instance.Status,
                LicenseExpiry = LicenseManager.Instance.ExpiresAt,
                SavedTheme = SavedTheme,
                SavedAccent = SavedAccent,
                SavedCardStyle = SavedCardStyle,
                AccentMode = SavedAccentMode,
                CustomCardAccents = SavedCustomAccents,
                SkipBetaUpdates = SkipBetaUpdates,
                LatestReleaseUrl = LatestReleaseUrl,
                LatestReleaseName = LatestReleaseName,
                LatestReleaseBody = LatestReleaseBody,
                CloudSyncEnabled = CloudSyncEnabled,
                CloudSyncRevision = CloudSyncRevision,
                CloudSyncUpdatedAt = CloudSyncUpdatedAt,
                LastCloudSyncAttempt = LastCloudSyncAttempt,
                CloudSyncStatus = CloudSyncStatus,
                CloudSyncUploadedHash = _cloudSyncUploadedHash,
                SpeedWarningAuto = SpeedWarningAuto,
                SpeedLimiterAuto = SpeedLimiterAuto,
                SpeedLimiterEnabled = SpeedLimiterService.Instance.IsEnabled,
                SpeedLimiterThresholdKmh = SpeedLimiterService.Instance.SpeedThresholdKmh,
                SpeedLimiterThresholdMph = SpeedLimiterService.Instance.SpeedThresholdMph,
                SpeedLimiterBrakeKey = SpeedLimiterService.Instance.BrakeKey.ToString(),
                SpeedWarningEts = _speedWarningEts,
                SpeedWarningAts = _speedWarningAts,
                StartupSettingsVersion = _startupSettingsVersion,
                AutostartEnabled = _autostartEnabled,
                StartInTray = _startInTray,
                ShowOnGameStart = _showOnGameStart,
                HideOnGameExit = _hideOnGameExit
            };
        }

        private void ApplyAppState(AppState state)
        {
            _uiMode = state.UIMode ?? "full";
            _hudShowCurrentSpeed = state.HudShowCurrentSpeed;
            _hudShowMaxSpeed = state.HudShowMaxSpeed;
            _hudShowDeliveryType = state.HudShowDeliveryType;
            _showDistance = state.ShowDistance;
            _showRoute = state.ShowRoute;
            _showBottomInfo = state.ShowBottomInfo;
            windowOpacity = state.WindowOpacity;
            isSplitOpacityEnabled = state.IsSplitOpacityEnabled;
            backgroundOpacity = state.BackgroundOpacity > 0 ? state.BackgroundOpacity : 0.85;
            textOpacity = state.TextOpacity > 0 ? state.TextOpacity : 1.0;
            _autoHideEnabled = state.AutoHideEnabled;
            uiLanguage = string.IsNullOrWhiteSpace(state.UiLanguage) ? "en" : state.UiLanguage;
            if (windowOpacity <= 0 || windowOpacity > 1)
            {
                windowOpacity = 0.85;
            }
            // Saved positions are kept as they are. Whether they fit a monitor is decided when the
            // window is shown, from its visible card (FitRestoredWindow): the transparent margin
            // around the card may legitimately lie off screen, and a monitor that is not connected
            // yet must not cost the user the saved position.
            var saved = ReadSavedPositions(state);
            if (double.IsFinite(saved.MainLeft))
            {
                _savedMainLeft = saved.MainLeft;
                _savedMainTop = saved.MainTop;
                // Only before the window is shown: applying settings later (cloud download)
                // must not move a window that is already on screen.
                if (!IsLoaded)
                {
                    Left = saved.MainLeft;
                    Top = saved.MainTop;
                }
            }
            if (double.IsFinite(saved.HudTop))
            {
                _savedHudLeft = saved.HudLeft;
                _savedHudTop = saved.HudTop;
                _savedHudCenterLeft = saved.HudCenterLeft;
            }
            // Restore settings window position if available
            if (WindowGuard.IsPositionVisible(state.SettingsLeft, state.SettingsTop, 0, 0))
            {
                _savedSettingsLeft = state.SettingsLeft;
                _savedSettingsTop = state.SettingsTop;
            }
            _uiScale = state.UiScale == 0 ? 100 : state.UiScale;
            SavedTheme = state.SavedTheme ?? "classic";
            SavedAccent = state.SavedAccent ?? "teal";
            SavedCardStyle = state.SavedCardStyle ?? "standard";
            SavedAccentMode = state.AccentMode ?? "standard";
            if (state.CustomCardAccents != null)
            {
                SavedCustomAccents = state.CustomCardAccents;
            }
            
            SkipBetaUpdates = state.SkipBetaUpdates;
            LatestReleaseUrl = state.LatestReleaseUrl;
            LatestReleaseName = state.LatestReleaseName;
            LatestReleaseBody = state.LatestReleaseBody;
            
            if (state.CancelledJobs != null)
            {
                _cancelledJobs = new HashSet<string>(state.CancelledJobs);
            }
            
            CloudSyncEnabled = state.CloudSyncEnabled;
            CloudSyncRevision = state.CloudSyncRevision;
            CloudSyncUpdatedAt = state.CloudSyncUpdatedAt;
            LastCloudSyncAttempt = state.LastCloudSyncAttempt;
            CloudSyncStatus = state.CloudSyncStatus ?? "";
            _cloudSyncUploadedHash = state.CloudSyncUploadedHash ?? "";

            SpeedLimiterService.Instance.IsEnabled = state.SpeedLimiterEnabled;
            SpeedLimiterService.Instance.SpeedThresholdKmh = state.SpeedLimiterThresholdKmh;
            SpeedLimiterService.Instance.SpeedThresholdMph = state.SpeedLimiterThresholdMph;
            if (Enum.TryParse<System.Windows.Input.Key>(state.SpeedLimiterBrakeKey, out var brakeKey))
                SpeedLimiterService.Instance.BrakeKey = brakeKey;

            _speedWarningEts = state.SpeedWarningEts;
            _speedWarningAts = state.SpeedWarningAts;
            SetSpeedAuto(state.SpeedWarningAuto, state.SpeedLimiterAuto);

            // A state saved before these settings existed keeps version 0; the defaults are then
            // applied once in ApplyStartupRegistrationOnLaunch. A saved choice is taken as is.
            _startupSettingsVersion = state.StartupSettingsVersion;
            if (state.StartupSettingsVersion >= StartupSettingsCurrentVersion)
            {
                _autostartEnabled = state.AutostartEnabled;
                _startInTray = state.StartInTray;
                _showOnGameStart = state.ShowOnGameStart;
                _hideOnGameExit = state.HideOnGameExit;
            }

            LicenseManager.Instance.Initialize(state.HardwareHash, state.CachedFeatures, state.LastLicenseValidation, state.LicensePlan, state.LicenseSource, state.LicenseStatus, state.LicenseExpiry);

            if (LicenseManager.Instance.Status != "active")
            {
                CloudSyncEnabled = false;
                CloudSyncRevision = null;
                CloudSyncUpdatedAt = null;
                LastCloudSyncAttempt = null;
                CloudSyncStatus = "";
                SpeedLimiterService.Instance.Disable();
                if (_uiMode == "custom" || _uiMode == "hud")
                {
                    _uiMode = "full";
                }
                _showDistance = true;
                _showRoute = true;
                _showBottomInfo = true;
                SavedTheme = "classic";
                SavedAccent = "teal";
                SavedCardStyle = "standard";
                SavedAccentMode = "standard";
                SavedCustomAccents.Clear();
                ActiveCustomAccents.Clear();
                SkipBetaUpdates = true;
            }
        }

        private void SaveState()
        {
            try
            {
                var state = GetCurrentAppState();

                var json = JsonSerializer.Serialize(state, StateJsonOptions);
                var tempPath = stateFilePath + ".tmp";
                File.WriteAllText(tempPath, json);
                File.Move(tempPath, stateFilePath, true);

                SaveGameState(GameType.Ets);
                SaveGameState(GameType.Ats);
            }
            catch (Exception ex)
            {
                WriteLog($"[ERROR] Failed to save state: {ex.Message}");
            }
        }

        private void LoadState()
        {
            try
            {
                if (File.Exists(stateFilePath))
                {
                    string content = File.ReadAllText(stateFilePath);
                    if (content.TrimStart().StartsWith("{", StringComparison.Ordinal))
                    {
                        var state = JsonSerializer.Deserialize<AppState>(content, StateJsonOptions);
                        if (state != null)
                        {
                            ApplyAppState(state);
                            // При старте не загружаем сохранённые заказы, только настройки интерфейса.
                        }
                    }
                    else
                    {
                        string[] parts = content.Split('|');

                        if (parts.Length >= 9) { bool.TryParse(parts[8], out _cargoWasLoaded); }
                        if (parts.Length >= 10)
                        {
                            _lastJobIdEts = parts[9];
                            _lastJobIdAts = parts[9];
                            _tbJobIdEts = parts[9];
                            _tbJobIdAts = parts[9];
                            _lastDeliveredJobIdEts = "";
                            _lastDeliveredJobIdAts = "";
                        }

                        if (parts.Length >= 4)
                        {
                            float.TryParse(parts[0], out lastPlannedDistance);
                            float.TryParse(parts[1], out float legacyDriven);
                            jobDrivenDistance = legacyDriven > 10000 ? 0 : legacyDriven;

                            int.TryParse(parts[2], out maxSpeedKmh);
                            MaxSpeedValue.Text = maxSpeedKmh.ToString();
                            bool.TryParse(parts[3], out isRace);
                        }
                        if (parts.Length >= 6)
                        {
                            // Oldest state format: the main window position is the saved position
                            // too, so it is written to the JSON state on the next save.
                            if (TryReadLegacyPosition(parts, out var l, out var t))
                            {
                                _savedMainLeft = l;
                                _savedMainTop = t;
                                Left = l;
                                Top = t;
                            }
                        }
                        if (parts.Length >= 8)
                        {
                            // Legacy parsing omitted
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                WriteLog($"[ERROR] Failed to load state: {ex.Message}");
            }

            if (string.IsNullOrEmpty(LicenseManager.Instance.HardwareHash))
                LicenseManager.Instance.Initialize("", null, DateTime.MinValue, "", "", "");

            MainBorder.Opacity = 1.0;
            ApplyDualLayerOpacity();
            ApplyLanguageSelection();
            ApplyLocalization();
            ApplyStartupVisibility();
            ApplyUIMode(false);
            UpdateSpeedWarningText();
        }

        private void ResetDisplay(bool clearJobState = true)
        {
            // Runtime counters below are only a blank offline display. Never persist
            // them over the saved delivery before telemetry restores the active job.
            _awaitingTelemetryJob = true;
            ResetDeliverySessionTracking();
            SpeedValue.Text = "0";
            _speedContext = default;
            ApplySpeedWarningColor(0);
            maxSpeedKmh = 0; 
            MaxSpeedValue.Text = "0"; 
            isRace = false; 
            jobDrivenDistance = 0;
            _cargoWasLoaded = false;
            _hasEnteredCabin = false;
            _lastNavDistWithTrailer = 0f;
            ClearJobUI();
            UpdateDeliveryTypeUI(0);
            _deliveryTimer.Reset();
            _tripTrackingActive = false;
            _tripMaxSpeedKmh = 0f;
            _tripSpeedSumKmh = 0f;
            _tripSpeedSamples = 0;
            _tripTotalFuelConsumed = 0f;
            _tripTruckDamage = 0f;
            _tripTrailerDamage = 0f;
            _tripCargoDamage = 0f;
            _tripFinesTotal = 0;
            _tripFines.Clear();
            _tripOrigin = "";
            _tripDestination = "";
            _tripCargoName = "";

            isDelivering = false; 
            isPaused = false; 
            isProfileLoaded = false;
            GameStatus.Text = LocalizeStatus("GAME_OFFLINE"); 
            GameStatus.Foreground = Brushes.Gray;
            UpdateStatusUI(uiLanguage == "uk" ? "Очікування гри..." : "Wait for game...", Brushes.Gray, false);
            UpdateSimDisplay();

            _lastTickOdometer = -1; _odo.Break();

            _forceProfileUnloaded = false;
            _isGhostData = false;
            _ghostDistance = -1f;
            _ghostDestination = "";
            _triggerGhostSnapshot = false;

            if (clearJobState)
            {
                _lastJobIdEts = ""; 
                _lastJobIdAts = ""; 
                _tbJobIdEts = ""; 
                _tbJobIdAts = "";
                _lastDeliveredJobIdEts = ""; 
                _lastDeliveredJobIdAts = "";
            }

            _telHasActiveJob = false;
            _telHasJobInfo = false;
        }

        private void UpdateDeliveryTypeUI(int currentSpeed)
        {
            if (isGameOnline && _telHasActiveJob)
            {
                if (ActiveAccentMode == "standard")
                {
                    if (isRace)
                    {
                        DeliveryType.Text = uiLanguage == "uk" ? "ГОНКА" : "RACE";
                        DeliveryType.Foreground = Brushes.Red;
                    }
                    else
                    {
                        DeliveryType.Text = uiLanguage == "uk" ? "РЕАЛ" : "REAL";
                        DeliveryType.Foreground = new SolidColorBrush(Color.FromRgb(82, 193, 79));
                    }
                }
                else
                {
                    DeliveryType.Text = isRace ? (uiLanguage == "uk" ? "ГОНКА" : "RACE") : (uiLanguage == "uk" ? "РЕАЛ" : "REAL");
                    DeliveryType.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush_Type");
                }
            }
            else
            {
                DeliveryType.Text = uiLanguage == "uk" ? "Н/Д" : "N/A";
                if (ActiveAccentMode == "standard")
                {
                    DeliveryType.Foreground = Brushes.Gray;
                }
                else
                {
                    DeliveryType.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush_Type");
                }
            }
        }

        public void BtnSettings_Click(object? sender, RoutedEventArgs e)
        {
            if (ReturnToWaitingActivation()) return;
            if (_settingsWindow == null)
            {
                _settingsWindow = new SettingsWindow(this);
                if (this.IsVisible) _settingsWindow.Owner = this;
                else if (_hudWindow != null && _hudWindow.IsVisible) _settingsWindow.Owner = _hudWindow;
                
                _settingsWindow.Topmost = this.Topmost;
                _settingsWindow.SetUIMode(_uiMode);
                _settingsWindow.SetOpacity(windowOpacity * 100, isSplitOpacityEnabled, backgroundOpacity * 100, textOpacity * 100);
                _settingsWindow.SetLanguage(uiLanguage);
                _settingsWindow.SetSpeedWarningText(Math.Max(0, CurrentSpeedWarning).ToString());
                _settingsWindow.SetVersionText($"v{GetCurrentVersion()}");
                _settingsWindow.SetScale(_uiScale);
                _settingsWindow.SetAutoHideEnabled(_autoHideEnabled);
                _settingsWindow.UpdateLocalization(uiLanguage == "uk");
                // Restore saved position if available
                if (!double.IsNaN(_savedSettingsLeft) && !double.IsNaN(_savedSettingsTop))
                {
                    _settingsWindow.Left = _savedSettingsLeft;
                    _settingsWindow.Top = _savedSettingsTop;
                }
            }
            else
            {
                // Update owner in case the UI mode changed between settings window uses
                if (this.IsVisible) _settingsWindow.Owner = this;
                else if (_hudWindow != null && _hudWindow.IsVisible) _settingsWindow.Owner = _hudWindow;
                else _settingsWindow.Owner = null;
            }

            if (!_settingsWindow.IsVisible)
            {
                _settingsWindow.Opacity = 0;
                _settingsWindow.Show();
                var settings = _settingsWindow;
                FitRestoredWindow(settings, () => WindowGuard.CenterOnPrimary(settings), "settings");
            }
            var fadeIn = new DoubleAnimation(1, TimeSpan.FromSeconds(0.2));
            _settingsWindow.BeginAnimation(Window.OpacityProperty, fadeIn);
            
            if (_settingsWindow.WindowState == WindowState.Minimized)
            {
                _settingsWindow.WindowState = WindowState.Normal;
            }
            _settingsWindow.Activate();
        }

        private void AnimateElementVisibility(FrameworkElement element, bool shouldBeVisible, bool animate, Thickness targetMargin, bool useDynamicMargin = false)
        {
            if (shouldBeVisible)
            {
                if (element.Visibility != Visibility.Visible)
                {
                    element.Opacity = 0;
                    element.Visibility = Visibility.Visible;
                    if (animate)
                    {
                        element.Height = double.NaN;
                        double availableWidth = CollapsibleSection.ActualWidth > 0 ? CollapsibleSection.ActualWidth : double.PositiveInfinity;
                        element.Measure(new Size(availableWidth, double.PositiveInfinity));
                        double targetHeight = element.DesiredSize.Height - element.Margin.Top - element.Margin.Bottom;
                        if (targetHeight < 0) targetHeight = 0;
                        
                        element.Height = 0;
                        
                        element.ClipToBounds = true;

                        var marginAnim = new ThicknessAnimation(new Thickness(0), targetMargin, TimeSpan.FromSeconds(0.3)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut } };
                        var grow = new DoubleAnimation(0, targetHeight, TimeSpan.FromSeconds(0.3)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut } };
                        var fadeIn = new DoubleAnimation(0, 1, TimeSpan.FromSeconds(0.3));

                        grow.Completed += (s, e) => {
                            element.BeginAnimation(HeightProperty, null);
                            element.BeginAnimation(MarginProperty, null);
                            element.Height = double.NaN;
                            element.ClipToBounds = false;
                            if (useDynamicMargin)
                                element.SetResourceReference(MarginProperty, "CardMargin");
                            else
                                element.Margin = targetMargin;
                        };

                        element.BeginAnimation(MarginProperty, marginAnim);
                        element.BeginAnimation(HeightProperty, grow);
                        element.BeginAnimation(OpacityProperty, fadeIn);
                    }
                    else
                    {
                        element.BeginAnimation(HeightProperty, null);
                        element.BeginAnimation(OpacityProperty, null);
                        element.BeginAnimation(MarginProperty, null);
                        element.Opacity = 1;
                        element.Height = double.NaN;
                        if (useDynamicMargin)
                            element.SetResourceReference(MarginProperty, "CardMargin");
                        else
                            element.Margin = targetMargin;
                    }
                }
                else
                {
                    // Already visible, just update margin if needed
                    if (animate)
                    {
                        var marginAnim = new ThicknessAnimation(element.Margin, targetMargin, TimeSpan.FromSeconds(0.3)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut } };
                        marginAnim.Completed += (s, e) => {
                            element.BeginAnimation(MarginProperty, null);
                            if (useDynamicMargin)
                                element.SetResourceReference(MarginProperty, "CardMargin");
                            else
                                element.Margin = targetMargin;
                        };
                        element.BeginAnimation(MarginProperty, marginAnim);
                    }
                    else
                    {
                        element.BeginAnimation(MarginProperty, null);
                        if (useDynamicMargin)
                            element.SetResourceReference(MarginProperty, "CardMargin");
                        else
                            element.Margin = targetMargin;
                    }
                }
            }
            else
            {
                if (element.Visibility == Visibility.Visible)
                {
                    if (animate)
                    {
                        element.ClipToBounds = true;
                        
                        double currentHeight = element.ActualHeight;
                        var shrink = new DoubleAnimation(currentHeight, 0, TimeSpan.FromSeconds(0.3)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut } };
                        var marginAnim = new ThicknessAnimation(element.Margin, new Thickness(0), TimeSpan.FromSeconds(0.3)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut } };
                        var fadeOut = new DoubleAnimation(1, 0, TimeSpan.FromSeconds(0.2));

                        shrink.Completed += (s, e) => {
                            element.BeginAnimation(HeightProperty, null);
                            element.BeginAnimation(MarginProperty, null);
                            element.Visibility = Visibility.Collapsed;
                            element.Height = double.NaN;
                            element.ClipToBounds = false;
                        };

                        element.BeginAnimation(MarginProperty, marginAnim);
                        element.BeginAnimation(HeightProperty, shrink);
                        element.BeginAnimation(OpacityProperty, fadeOut);
                    }
                    else
                    {
                        element.BeginAnimation(HeightProperty, null);
                        element.BeginAnimation(OpacityProperty, null);
                        element.BeginAnimation(MarginProperty, null);
                        element.Visibility = Visibility.Collapsed;
                        element.Height = double.NaN;
                    }
                }
            }
        }

        private void ApplyUIMode(bool animate = true)
        {
            // In the tray only the mode is prepared; windows appear on RestoreFromTray.
            if (_hiddenInTray) animate = false;

            if (_uiMode == "hud")
            {
                _isHiddenByHud = true;
                _skipStartupAnimation = true;
                if (_hiddenInTray)
                {
                    Hide();
                    _headerOverlay?.Hide();
                    return;
                }
                if (!animate) 
                {
                    this.Hide();
                    _headerOverlay?.Hide();
                }
                if (_hudWindow == null)
                {
                    _hudWindow = new HudWindow(this);
                    _hudWindow.UserMoved += CommitHudPosition;
                    _hudWindow.SetTrayCommandText(GetTrayCommandText());
                    _hudWindow.StateChanged += (s, e) =>
                    {
                        if (_hudWindow.WindowState == WindowState.Normal)
                        {
                            if (this.WindowState == WindowState.Minimized)
                            {
                                this.WindowState = WindowState.Normal;
                            }
                            
                            if (_wasSettingsVisibleBeforeMinimize && _settingsWindow != null)
                            {
                                _settingsWindow.Show();
                                if (_settingsWindow.WindowState == WindowState.Minimized)
                                    _settingsWindow.WindowState = WindowState.Normal;
                                _settingsWindow.Opacity = 0;
                                _settingsWindow.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromSeconds(0.3)));
                                _wasSettingsVisibleBeforeMinimize = false;
                            }
                        }
                    };
                    
                    _hudSyncTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
                    _hudSyncTimer.Tick += (s, e) => 
                    {
                        if (_hudWindow != null && _hudWindow.IsVisible)
                        {
                            _hudWindow.UpdateData(
                                StatusValue.Text, StatusValue.Foreground,
                                DistanceInfo.Text,
                                SpeedValue.Text, SpeedValue.Foreground,
                                MaxSpeedValue.Text,
                                DeliveryType.Text, DeliveryType.Foreground
                            );
                            if (_hudWindow.SpeedLabel != null && SpeedHeader != null) _hudWindow.SpeedLabel.Text = SpeedHeader.Text + ": ";
                            if (_hudWindow.MaxSpeedLabel != null && MaxHeader != null) _hudWindow.MaxSpeedLabel.Text = MaxHeader.Text + ": ";
                            if (_hudWindow.SpeedUnit != null && SpeedUnit != null) _hudWindow.SpeedUnit.Text = SpeedUnit.Text;
                            if (_hudWindow.MaxUnit != null && MaxUnit != null) _hudWindow.MaxUnit.Text = MaxUnit.Text;
                        }
                    };
                }
                
                _hudWindow.SetScale(BASE_SCALE * (_uiScale / 100.0));
                _hudWindow.UpdatePinIcon(Topmost);
                // Placed while fully transparent: the first visible frame is already at the saved
                // position (no flash at a default spot, no jump).
                ShowHudAtSavedPosition();
                _hudSyncTimer?.Start();

                ApplyDualLayerOpacity();
                if (animate)
                {
                    _hudWindow.BeginAnimation(Window.OpacityProperty, new DoubleAnimation(0.0, 1.0, TimeSpan.FromSeconds(0.3)));

                    var fadeOut = new DoubleAnimation(0.0, TimeSpan.FromSeconds(0.3));
                    fadeOut.Completed += (s, ev) => 
                    {
                        this.Hide();
                        this.BeginAnimation(Window.OpacityProperty, null);
                        this.Opacity = 1.0;
                    };
                    this.BeginAnimation(Window.OpacityProperty, fadeOut);
                }
                else
                {
                    _hudWindow.BeginAnimation(Window.OpacityProperty, null);
                    _hudWindow.Opacity = 1.0;
                    this.Hide();
                }

                return;
            }
            else
            {
                if (_isHiddenByHud)
                {
                    if (animate)
                    {
                        this.Opacity = 0;
                        this.BeginAnimation(Window.OpacityProperty, null);
                    }
                    if (!_hiddenInTray)
                    {
                        this.Show();
                        if (!animate) _headerOverlay?.Show();
                    }
                    _isHiddenByHud = false;
                }
                MainBorder.Visibility = Visibility.Visible;
                if (_hudWindow != null)
                {
                    _hudSyncTimer?.Stop();
                    if (animate && _hudWindow.IsVisible)
                    {
                        this.BeginAnimation(Window.OpacityProperty, new DoubleAnimation(1.0, TimeSpan.FromSeconds(0.3)));
                        
                        var fadeOut = new DoubleAnimation(0.0, TimeSpan.FromSeconds(0.3));
                        fadeOut.Completed += (s, ev) => 
                        {
                            _hudWindow.Hide();
                            _hudWindow.BeginAnimation(Window.OpacityProperty, null);
                            _hudWindow.Opacity = 1.0;
                            _headerOverlay?.Show();
                        };
                        _hudWindow.BeginAnimation(Window.OpacityProperty, fadeOut);
                    }
                    else
                    {
                        _hudWindow.Hide();
                    }
                }
            }

            bool isEffectivelyMinimal = _uiMode == "minimal" || (_uiMode == "custom" && !_showDistance && !_showRoute && !_showBottomInfo);
            if (isEffectivelyMinimal)
            {
                if (animate && CollapsibleSection.Visibility != Visibility.Collapsed)
                {
                    var fadeOut = new DoubleAnimation(1, 0, TimeSpan.FromSeconds(0.2));
                    var currentHeight = CollapsibleSection.ActualHeight;
                    CollapsibleSection.Height = currentHeight;
                    CollapsibleSection.Height = currentHeight;
                    var shrink = new DoubleAnimation(currentHeight, 0, TimeSpan.FromSeconds(0.3)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut } };

                    shrink.Completed += (s, ev) => 
                    {
                        CollapsibleSection.BeginAnimation(HeightProperty, null);
                        CollapsibleSectionBgs.BeginAnimation(HeightProperty, null);
                        CollapsibleSection.Visibility = Visibility.Collapsed;
                        CollapsibleSection.Height = double.NaN; if (CollapsibleSectionBgs != null) CollapsibleSectionBgs.Height = double.NaN;
                        CollapsibleSection.Height = double.NaN; if (CollapsibleSectionBgs != null) CollapsibleSectionBgs.Height = double.NaN;
                    };

                    CollapsibleSection.BeginAnimation(OpacityProperty, fadeOut);
                    CollapsibleSectionBgs.BeginAnimation(OpacityProperty, fadeOut);
                    CollapsibleSection.BeginAnimation(HeightProperty, shrink);
                    CollapsibleSectionBgs.BeginAnimation(HeightProperty, shrink);
                }
                else
                {
                    CollapsibleSection.BeginAnimation(OpacityProperty, null);
                    CollapsibleSectionBgs.BeginAnimation(OpacityProperty, null);
                    CollapsibleSection.BeginAnimation(HeightProperty, null);
                    CollapsibleSectionBgs.BeginAnimation(HeightProperty, null);
                    CollapsibleSection.Opacity = 0;
                    CollapsibleSection.Visibility = Visibility.Collapsed;
                    CollapsibleSection.Height = double.NaN; if (CollapsibleSectionBgs != null) CollapsibleSectionBgs.Height = double.NaN;
                    CollapsibleSection.Height = double.NaN; if (CollapsibleSectionBgs != null) CollapsibleSectionBgs.Height = double.NaN;
                }
            }
            else
            {
                bool wasCollapsed = CollapsibleSection.Visibility == Visibility.Collapsed;
                double startingHeight = wasCollapsed ? 0 : CollapsibleSection.ActualHeight;
                
                CollapsibleSection.Visibility = Visibility.Visible;
                
                if (_uiMode == "custom")
                {
                    bool anim = animate && !wasCollapsed;
                    
                    Thickness gameCardsMargin = (_showRoute || _showBottomInfo) ? new Thickness(0, 0, 0, 6) : new Thickness(0);
                    AnimateElementVisibility(GameCardsGrid, _showDistance, anim, gameCardsMargin, false);
                    
                    Thickness routeMargin = _showBottomInfo ? (Thickness)(Application.Current.TryFindResource("CardMargin") ?? new Thickness(0, 0, 0, 6)) : new Thickness(0);
                    AnimateElementVisibility(RouteCard, _showRoute, anim, routeMargin, _showBottomInfo);
                    
                    AnimateElementVisibility(BottomInfoGrid, _showBottomInfo, anim, new Thickness(0), false);
                }
                else
                {
                    bool anim = animate && !wasCollapsed;
                    
                    Thickness gameCardsMargin = new Thickness(0, 0, 0, 6);
                    AnimateElementVisibility(GameCardsGrid, true, anim, gameCardsMargin, false);

                    Thickness routeMargin = (Thickness)(Application.Current.TryFindResource("CardMargin") ?? new Thickness(0, 0, 0, 6));
                    AnimateElementVisibility(RouteCard, true, anim, routeMargin, true);

                    AnimateElementVisibility(BottomInfoGrid, true, anim, new Thickness(0), false);
                }
                
                if (animate)
                {
                    if (wasCollapsed)
                    {
                        CollapsibleSection.Height = double.NaN; if (CollapsibleSectionBgs != null) CollapsibleSectionBgs.Height = double.NaN;
                        CollapsibleSection.Height = double.NaN; if (CollapsibleSectionBgs != null) CollapsibleSectionBgs.Height = double.NaN;
                        double availableWidth = this.ActualWidth > 0 ? this.ActualWidth : double.PositiveInfinity;
                        CollapsibleSection.Measure(new Size(availableWidth, double.PositiveInfinity));
                        double targetHeight = CollapsibleSection.DesiredSize.Height - CollapsibleSection.Margin.Top - CollapsibleSection.Margin.Bottom;
                        if (targetHeight < 0) targetHeight = 0;

                        CollapsibleSection.Height = 0;
                        CollapsibleSection.Height = 0;
                        CollapsibleSection.Opacity = 0;

                        var fadeIn = new DoubleAnimation(1, TimeSpan.FromSeconds(0.3)) { BeginTime = TimeSpan.FromSeconds(0.1) };
                        var grow = new DoubleAnimation(0, targetHeight, TimeSpan.FromSeconds(0.3)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut } };

                        grow.Completed += (s, ev) => 
                        {
                            CollapsibleSection.BeginAnimation(HeightProperty, null);
                            CollapsibleSectionBgs?.BeginAnimation(HeightProperty, null);
                            CollapsibleSection.Height = double.NaN; if (CollapsibleSectionBgs != null) CollapsibleSectionBgs.Height = double.NaN;
                            CollapsibleSection.Height = double.NaN; if (CollapsibleSectionBgs != null) CollapsibleSectionBgs.Height = double.NaN;
                        };

                        CollapsibleSection.BeginAnimation(OpacityProperty, fadeIn);
                        CollapsibleSectionBgs?.BeginAnimation(OpacityProperty, fadeIn);
                        CollapsibleSection.BeginAnimation(HeightProperty, grow);
                        CollapsibleSectionBgs?.BeginAnimation(HeightProperty, grow);
                    }
                    else
                    {
                        CollapsibleSection.BeginAnimation(HeightProperty, null);
                        CollapsibleSectionBgs.BeginAnimation(HeightProperty, null);
                        CollapsibleSection.BeginAnimation(OpacityProperty, null);
                        CollapsibleSectionBgs.BeginAnimation(OpacityProperty, null);
                        CollapsibleSection.Opacity = 1;
                        CollapsibleSection.Height = double.NaN; if (CollapsibleSectionBgs != null) CollapsibleSectionBgs.Height = double.NaN;
                        CollapsibleSection.Height = double.NaN; if (CollapsibleSectionBgs != null) CollapsibleSectionBgs.Height = double.NaN;
                    }
                }
                else
                {
                    CollapsibleSection.BeginAnimation(OpacityProperty, null);
                    CollapsibleSectionBgs.BeginAnimation(OpacityProperty, null);
                    CollapsibleSection.BeginAnimation(HeightProperty, null);
                    CollapsibleSectionBgs.BeginAnimation(HeightProperty, null);
                    CollapsibleSection.Opacity = 1;
                    CollapsibleSection.Height = double.NaN; if (CollapsibleSectionBgs != null) CollapsibleSectionBgs.Height = double.NaN;
                    CollapsibleSection.Height = double.NaN; if (CollapsibleSectionBgs != null) CollapsibleSectionBgs.Height = double.NaN;
                }
            }
        }

        public void ResetHudPosition()
        {
            if (_hudWindow != null)
            {
                PlaceHudAtDefault();
                CommitHudPosition();
            }
            else
            {
                _savedHudLeft = double.NaN;
                _savedHudTop = double.NaN;
                _savedHudCenterLeft = double.NaN;
                SaveState();
            }
        }

        public void MoveHudToTop()
        {
            if (_hudWindow != null)
            {
                var wa = SystemParameters.WorkArea;
                _hudWindow.PlaceAtCenter(wa.Left + wa.Width / 2, 20);
                CommitHudPosition();
            }
        }

        /// <summary>
        /// Shows the HUD (if hidden) at the saved position. The window is transparent until it is
        /// placed and checked against the monitors, so nothing is seen at a temporary spot.
        /// </summary>
        private void ShowHudAtSavedPosition()
        {
            var hud = _hudWindow;
            if (hud == null) return;

            hud.BeginAnimation(Window.OpacityProperty, null);
            hud.Opacity = 0;
            if (!hud.IsVisible) hud.Show();
            hud.UpdateLayout();

            if (double.IsFinite(_savedHudCenterLeft) && double.IsFinite(_savedHudTop))
                hud.PlaceAtCenter(_savedHudCenterLeft, _savedHudTop);
            else if (double.IsFinite(_savedHudLeft) && double.IsFinite(_savedHudTop))
                hud.PlaceAtCenter(_savedHudLeft + hud.GetCardWidth() / 2, _savedHudTop);
            else
                PlaceHudAtDefault();

            bool hasSaved = double.IsFinite(_savedHudTop) && (double.IsFinite(_savedHudCenterLeft) || double.IsFinite(_savedHudLeft));
            var fix = FitRestoredWindow(hud, PlaceHudAtDefault, "HUD");
            _hudPlacedTemporarily = hasSaved && fix != WindowGuard.PositionFix.None;
            // Clamped (card at a screen edge, content wider than when it was saved): the chosen
            // centre stays the target, so the HUD returns to it when the content narrows again.
            // Reset (the saved place is on no connected monitor): the HUD keeps to where it is
            // shown now; the saved position itself is kept on disk for the next start.
            if (fix == WindowGuard.PositionFix.Reset) hud.KeepCurrentCenter();
            WriteLog($"[WINDOW] HUD shown at {hud.Left:0.#},{hud.Top:0.#} (centre {hud.TargetCenterLeft:0.#}); saved centre {_savedHudCenterLeft:0.#}, top {_savedHudTop:0.#}{(_hudPlacedTemporarily ? ", temporary" : "")}");
        }

        /// <summary>The user placed the HUD (drag or a position command): this is its saved position.</summary>
        private void CommitHudPosition()
        {
            if (_hudWindow == null || _hudWindow.WindowState != WindowState.Normal) return;
            _savedHudLeft = _hudWindow.Left;
            _savedHudTop = _hudWindow.Top;
            _savedHudCenterLeft = _hudWindow.TargetCenterLeft;
            _hudPlacedTemporarily = false;
            WriteLog($"[WINDOW] HUD position saved: {_savedHudLeft:0.#},{_savedHudTop:0.#} (centre {_savedHudCenterLeft:0.#})");
            SaveState();
        }

        /// <summary>The main window is shown somewhere else than its saved position (for now only).</summary>
        private void UpdateMainPlacedTemporarily()
        {
            _mainPlacedTemporarily = double.IsFinite(_savedMainLeft) && double.IsFinite(_savedMainTop)
                && (Math.Abs(Left - _savedMainLeft) > 0.5 || Math.Abs(Top - _savedMainTop) > 0.5);
        }

        /// <summary>Drags the main window; the position where the user lets go is saved.</summary>
        internal void DragByUser()
        {
            DragMove();
            CommitMainPosition();
        }

        private void CommitMainPosition()
        {
            var pos = WindowGuard.GetSavablePosition(this);
            if (!double.IsFinite(pos.X) || !double.IsFinite(pos.Y)) return;
            _savedMainLeft = pos.X;
            _savedMainTop = pos.Y;
            _mainPlacedTemporarily = false;
            SaveState();
        }

        private void ApplyScale()
        {
            double effectiveScale = BASE_SCALE * (_uiScale / 100.0);
            UIScaleTransform.ScaleX = effectiveScale;
            UIScaleTransform.ScaleY = effectiveScale;
            _headerOverlay?.SetScale(effectiveScale);
            _hudWindow?.SetScale(effectiveScale);
            UpdateHeaderOverlayPosition();
        }

        public void OnScaleChanged(int scalePercent)
        {
            _uiScale = scalePercent;
            Dispatcher.Invoke(() => {
                ApplyScale();
                ApplyAppearance();
            });
            SaveState();
            ScheduleCloudSyncUpload();
        }

        // Called by SettingsWindow when Auto-hide enabled toggles
        public void OnAutoHideEnabledChanged(bool enabled)
        {
            _autoHideEnabled = enabled;
            SaveState();
            ScheduleCloudSyncUpload();
            if (_autoHideEnabled)
            {
                _autoHideQuietMs = 0;
                StartIdleTimer();
            }
            else
            {
                StopIdleTimer();
                ExitIdleState();
            }
        }

        public void SetAutoHideEnabled(bool enabled)
        {
            _autoHideEnabled = enabled;
            if (_settingsWindow != null && _settingsWindow.IsVisible)
            {
                _settingsWindow.SetAutoHideEnabled(enabled);
            }
        }

        // Public methods called by SettingsWindow
        public void OnUIModeChanged(string mode)
        {
            _uiMode = mode;
            ApplyUIMode();
            EnsureAutohideConsistency();
            SaveState();
            ScheduleCloudSyncUpload();
        }

        public bool GetShowDistance() => _showDistance;
        public bool GetShowRoute() => _showRoute;
        public bool GetShowBottomInfo() => _showBottomInfo;

        public bool GetHudShowCurrentSpeed() => _hudShowCurrentSpeed;
        public bool GetHudShowMaxSpeed() => _hudShowMaxSpeed;
        public bool GetHudShowDeliveryType() => _hudShowDeliveryType;

        public void SetVisibilitySettings(bool gameCards, bool route, bool bottom)
        {
            _showDistance = gameCards;
            _showRoute = route;
            _showBottomInfo = bottom;
            SaveState();
            ApplyUIMode(true);
            ScheduleCloudSyncUpload();
        }

        public void SetHudVisibilitySettings(bool currentSpeed, bool maxSpeed, bool deliveryType)
        {
            _hudShowCurrentSpeed = currentSpeed;
            _hudShowMaxSpeed = maxSpeed;
            _hudShowDeliveryType = deliveryType;
            SaveState();
            _hudWindow?.ApplyVisibilitySettings(true);
            ScheduleCloudSyncUpload();
        }

        public void SetAppearance(string theme, string accent, string cardStyle, string accentMode, Dictionary<string, string> customAccents)
        {
            SavedTheme = theme;
            SavedAccent = accent;
            SavedCardStyle = cardStyle;
            SavedAccentMode = accentMode;
            SavedCustomAccents = new Dictionary<string, string>(customAccents);
            ApplyAppearance();
            SaveState();
            ScheduleCloudSyncUpload();
        }

        private void ApplyAppearance()
        {
            var license = LicenseManager.Instance;
            
            bool isSupporter = license.Status == "active";
            bool canUseThemes = isSupporter || license.HasFeature("appearance.themes");
            bool canUseAccents = isSupporter || license.HasFeature("appearance.accents");
            bool canUseCardStyles = isSupporter || license.HasFeature("appearance.cardStyle");

            ActiveTheme = canUseThemes ? SavedTheme : "classic";
            ActiveAccent = canUseAccents ? SavedAccent : "teal";
            ActiveCardStyle = canUseCardStyles ? SavedCardStyle : "standard";
            ActiveAccentMode = canUseAccents ? SavedAccentMode : "standard";
            
            ActiveCustomAccents.Clear();
            if (canUseAccents)
            {
                foreach (var kvp in SavedCustomAccents)
                {
                    ActiveCustomAccents[kvp.Key] = kvp.Value;
                }
            }

            ThemeManager.Instance.ApplyTheme(ActiveTheme, ActiveAccent, ActiveCardStyle, ActiveAccentMode, ActiveCustomAccents);
        }

        public void OnSplitOpacityToggled(bool isSplit)
        {
            isSplitOpacityEnabled = isSplit;
            ApplyDualLayerOpacity();
            SaveState();
            ScheduleCloudSyncUpload();
        }

        public void OnBackgroundOpacityChanged(double sliderValue)
        {
            backgroundOpacity = sliderValue / 100.0;
            if (isSplitOpacityEnabled)
            {
                ApplyDualLayerOpacity();
                SaveState();
                ScheduleCloudSyncUpload();
            }
        }

        public void OnTextOpacityChanged(double sliderValue)
        {
            textOpacity = sliderValue / 100.0;
            if (isSplitOpacityEnabled)
            {
                ApplyDualLayerOpacity();
                SaveState();
                ScheduleCloudSyncUpload();
            }
        }

        public void OnOpacityChanged(double sliderValue)
        {
            windowOpacity = sliderValue / 100.0;
            if (!isSplitOpacityEnabled)
            {
                ApplyDualLayerOpacity();
                SaveState();
                ScheduleCloudSyncUpload();
            }
        }

        public bool IsLocked => locked;

        /// <summary>
        /// Applies opacity to the widget.
        /// If split opacity is enabled, uses backgroundOpacity and textOpacity independently.
        /// Otherwise, uses windowOpacity for background and auto-calculates text opacity for readability.
        /// </summary>
        private void ApplyDualLayerOpacity()
        {
            // Remove any active animation that might block local value updates
            MainBorder.BeginAnimation(OpacityProperty, null);
            
            // MainBorder stays fully opaque at rest so child layers can have independent opacity up to 1.0
            MainBorder.Opacity = 1.0;
            
            // All inner backgrounds in BackgroundsLayer are 1.0, container handles alpha
            if (WindowBackgroundBorder != null) WindowBackgroundBorder.Opacity = 1.0;
            if (SimCardBg != null) SimCardBg.Opacity = 1.0;
            if (StatusCardBg != null) StatusCardBg.Opacity = 1.0;
            if (GameCardBg != null) GameCardBg.Opacity = 1.0;
            if (DistanceCardBg != null) DistanceCardBg.Opacity = 1.0;
            if (RouteCardBg != null) RouteCardBg.Opacity = 1.0;
            if (CardBg1 != null) CardBg1.Opacity = 1.0;
            if (CardBg2 != null) CardBg2.Opacity = 1.0;
            if (CardBg3 != null) CardBg3.Opacity = 1.0;

            double targetBgOpacity = isSplitOpacityEnabled ? backgroundOpacity : windowOpacity;
            
            if (BackgroundsLayer != null && _startupComplete) 
            {
                BackgroundsLayer.BeginAnimation(OpacityProperty, null);
                BackgroundsLayer.Opacity = targetBgOpacity;
            }

            if (_headerOverlay != null && _headerOverlayVisible)
            {
                _headerOverlay.AnimateOpacity(targetBgOpacity, 0.1);
            }

            // In both Split mode and Normal mode, interface elements (icons, lines, decorations) scale with background opacity
            double interfaceElementsOpacity = targetBgOpacity;
            
            if (SimIconBg != null) SimIconBg.Opacity = interfaceElementsOpacity;
            if (StatusIconBg != null) StatusIconBg.Opacity = interfaceElementsOpacity;
            if (GameIconBg != null) GameIconBg.Opacity = interfaceElementsOpacity;
            if (DistanceIconBg != null) DistanceIconBg.Opacity = interfaceElementsOpacity;
            if (RouteIconSingleBg != null) RouteIconSingleBg.Opacity = interfaceElementsOpacity;
            if (RouteIconMultiBg != null) RouteIconMultiBg.Opacity = interfaceElementsOpacity;
            if (RouteLine1 != null) RouteLine1.Opacity = interfaceElementsOpacity;
            if (RouteLine2 != null) RouteLine2.Opacity = interfaceElementsOpacity;
            if (TbStatusDot != null) TbStatusDot.Opacity = interfaceElementsOpacity;
            if (BrakeIcon != null) BrakeIcon.Opacity = interfaceElementsOpacity;
            
            // Intro overlay elements
            if (IntroOverlayBg != null) IntroOverlayBg.Opacity = targetBgOpacity;
            if (IntroLogoBg != null) IntroLogoBg.Opacity = interfaceElementsOpacity;
            if (StartupLogo != null) StartupLogo.Opacity = interfaceElementsOpacity;

            // Apply opacity to all named text elements
            TextBlock?[] textBlocks = new TextBlock?[]
            {
                GameLabel, GameStatus, SimLabel, TbStatus,
                StatusLabel, StatusValue, DistanceLabel, DistanceInfo,
                RouteLabel, RouteLabelMulti, Route, RouteMulti,
                SpeedHeader, SpeedValue, SpeedUnit,
                MaxHeader, MaxSpeedValue, MaxUnit,
                TypeHeader, DeliveryType,
                IntroText
            };
            
            double effectiveTextOpacity;
            if (isSplitOpacityEnabled)
            {
                // In split mode, text opacity is fully independent
                effectiveTextOpacity = textOpacity;
            }
            else
            {
                // In normal mode, simulate the old behavior where MainBorder had windowOpacity
                // and text had an effective multiplier on top of it.
                effectiveTextOpacity = windowOpacity + (1.0 - windowOpacity) * 0.5;
                effectiveTextOpacity = Math.Max(0.0, Math.Min(1.0, effectiveTextOpacity));
            }

            foreach (var tb in textBlocks)
            {
                if (tb != null) tb.Opacity = effectiveTextOpacity;
            }

            // MainUI is kept at 1.0 so child elements have exact independent/direct opacities
            if (MainUI != null && _startupComplete)
            {
                MainUI.BeginAnimation(OpacityProperty, null);
                MainUI.Opacity = 1.0;
            }

            if (_hudWindow != null && _hudWindow.IsVisible)
            {
                _hudWindow.SetOpacity(targetBgOpacity, interfaceElementsOpacity, effectiveTextOpacity);
            }
        }

        public void OnLanguageChanged(string lang)
        {
            uiLanguage = lang;
            ApplyLocalization();
            SaveState();
            ScheduleCloudSyncUpload();
        }

        public string GetUiLanguage()
        {
            return uiLanguage;
        }

        public void OnSpeedWarningChanged(int value)
        {
            value = Math.Max(0, value);
            if (CurrentSpeedWarning != value)
            {
                CurrentSpeedWarning = value;
                SaveGameState(_currentGame);
                ScheduleCloudSyncUpload();
            }
            ApplySpeedWarningColor();
        }

        public void OnSpeedWarningUp()
        {
            CurrentSpeedWarning = Math.Max(0, CurrentSpeedWarning + 1);
            _settingsWindow?.SetSpeedWarningText(CurrentSpeedWarning.ToString());
            SaveGameState(_currentGame);
            ApplySpeedWarningColor();
            ScheduleCloudSyncUpload();
        }

        public void OnSpeedWarningDown()
        {
            CurrentSpeedWarning = Math.Max(0, CurrentSpeedWarning - 1);
            _settingsWindow?.SetSpeedWarningText(CurrentSpeedWarning.ToString());
            SaveGameState(_currentGame);
            ApplySpeedWarningColor();
            ScheduleCloudSyncUpload();
        }

        public void OnCheckUpdate()
        {
            if (_isCheckingUpdate) return;
            _ = CheckForUpdatesAsync(silent: false);
        }

        public void OnDonate()
        {
            SafeUrlLauncher.OpenForUser(DonateUrl, UrlPolicy.OfficialWebsite, this, GetUiLanguage());
        }


        private void ApplyLocalization()
        {
            if (_hudWindow != null) _hudWindow.SuppressAnimations = true;
            
            bool isUk = uiLanguage == "uk";

            // Main window labels
            GameLabel.Text = isUk ? "ГРА" : "GAME";
            SimLabel.Text = isUk ? "TRUCKSBOOK" : "TRUCKSBOOK"; // Always TRUCKSBOOK (card header)
            DistanceLabel.Text = isUk ? "ДИСТАНЦІЯ" : "DISTANCE";
            StatusLabel.Text = isUk ? "СТАТУС" : "STATUS";
            RouteLabel.Text = isUk ? "МАРШРУТ" : "ROUTE";
            RouteLabelMulti.Text = isUk ? "МАРШРУТ" : "ROUTE";
            SpeedHeader.Text = isUk ? "ШВИДКІСТЬ" : "SPEED";
            MaxHeader.Text = isUk ? "МАКС" : "MAX";
            TypeHeader.Text = isUk ? "ТИП" : "TYPE";
            SpeedUnit.Text = GetSpeedUnitText();
            MaxUnit.Text = GetSpeedUnitText();

            // Settings window localization
            _settingsWindow?.UpdateLocalization(isUk);
            ;

            // "Minimize to tray" command and tray icon
            _headerOverlay?.SetTrayCommandText(GetTrayCommandText());
            _hudWindow?.SetTrayCommandText(GetTrayCommandText());
            _tray?.SetToolTip("TruckSim Widget");

            UpdateDeliveryTypeUI(0);
            UpdateDistanceInfoForLanguage();
            UpdateStatusTextForLanguage();
            UpdateRouteForLanguage();
            UpdateSimDisplay();
        }

        private void UpdateRouteForLanguage()
        {
            bool isUk = uiLanguage == "uk";
            RouteLabel.Text = isUk ? "МАРШРУТ" : "ROUTE";
            RouteLabelMulti.Text = isUk ? "МАРШРУТ" : "ROUTE";

            if (string.IsNullOrWhiteSpace(RouteText)) return;

            if (RouteText == "ROUTE: NOT DEFINED" || RouteText == "МАРШРУТ: НЕ ВИЗНАЧЕНО")
            {
                RouteText = uiLanguage == "uk" ? "МАРШРУТ: НЕ ВИЗНАЧЕНО" : "ROUTE: NOT DEFINED";
                return;
            }

            var match = Regex.Match(RouteText, @"^(?<from>.+?)\s*->\s*(?<to>.+)$");
            if (!match.Success) return;

            var from = match.Groups["from"].Value.Trim();
            var to = match.Groups["to"].Value.Trim();
            RouteText = $"{GetLocalizedCity(from).ToUpper()} -> {GetLocalizedCity(to).ToUpper()}";
        }

        private string LocalizeStatus(string key)
        {
            bool isUk = uiLanguage == "uk";
            return key switch
            {
                "TB_OFFLINE" => isUk ? "TB • ОФЛАЙН" : "TB • OFFLINE",
                "TB_OFFLINE_NET" => isUk ? "TB • ОФЛАЙН (МЕРЕЖА)" : "TB • OFFLINE (NET)",
                "TB_ERROR" => isUk ? "TB • ПОМИЛКА" : "TB • ERROR",
                "TB_KM_LOST" => isUk ? "TB • ВТРАТА КМ" : "TB • KM LOST WARNING",
                "TB_NOT_RECORDING" => isUk ? "TB • НЕ ЗАПИСУЄ" : "TB • NOT RECORDING",
                "TB_ONLINE" => isUk ? "TB • ОНЛАЙН" : "TB • ONLINE",
                "GAME_OFFLINE" => isUk ? "ОФЛАЙН" : "OFFLINE",
                "GAME_ACTIVE" => isUk ? "АКТИВНА" : "ACTIVE",
                "GAME_START" => isUk ? "СТАРТ" : "START",
                "PAUSE" => isUk ? "ПАУЗА" : "PAUSE",
                "DESYNC" => isUk ? "РОЗСИНХРОН!" : "DESYNC ALERT!",
                "FREE_ROAM" => isUk ? "ВІЛЬНИЙ РЕЖИМ" : "Free Roam",
                "WAIT_TB" => isUk ? "Чекаю TB..." : "Wait for TB...",
                "WAIT_TB_UPLOAD" => isUk ? "Відправка..." : "Uploading...",
                "DRIVING_TO_PICKUP" => isUk ? "За вантажем..." : "To pickup...",
                "TRAILER_DETACHED" => isUk ? "Причіп від'єднано!" : "Trailer detached!",
                "RECORDING_KM" => isUk ? "Запис кілометрів" : "Recording km",
                "TB_CLOSED_NO_REC" => isUk ? "TB ЗАКРИТО" : "TB CLOSED",
                "NOT_RECORDING" => isUk ? "НЕ ЗАПИСУЄ!" : "NO REC!",
                "TB_ERROR_CHECK" => isUk ? "Помилка TB" : "TB Error",
                "PROFILE_MENU" => isUk ? "В меню" : "In Menu",
                "DELIVERED" => isUk ? "ДОСТАВЛЕНО" : "DELIVERED",
                "KM_NOT_REC" => isUk ? "КМ ВТРАЧЕНО (TB)" : "KM LOST (TB)",
                "ORDER_PAUSED" => isUk ? "Замовлення призупинено" : "Order paused",
                _ => key
            };
        }

        private void UpdateStatusTextForLanguage()
        {
            var status = StatusValue.Text;
            StatusValue.Text = status switch
            {
                "TB CLOSED! NO REC" or "TB CLOSED" or "TB ЗАКРИТО" or "TB ЗАКРИТИЙ! НЕ ЗАП." => LocalizeStatus("TB_CLOSED_NO_REC"),
                "NOT RECORDING!" or "NO REC!" or "НЕ ЗАПИСУЄ!" or "НЕ ЗАПИСУЄТЬСЯ!" => LocalizeStatus("NOT_RECORDING"),
                "Game ≠ TB" or "Гра ≠ TB" => uiLanguage == "uk" ? "Гра ≠ TB" : "Game ≠ TB",
                "TB Error: Check Client" or "TB Error" or "Помилка TB" or "Помилка TB: Перевірте клієнт" => LocalizeStatus("TB_ERROR_CHECK"),
                "Profile Menu" or "In Menu" or "В меню" or "Меню профілю" => LocalizeStatus("PROFILE_MENU"),
                "Free Roam" or "ВІЛЬНИЙ РЕЖИМ" => LocalizeStatus("FREE_ROAM"),
                "Trailer detached!" or "Detached!" or "Від'єднано!" or "Причіп від'єднано!" => LocalizeStatus("TRAILER_DETACHED"),
                "PAUSED (Menu)" or "ПАУЗА (Меню)" => uiLanguage == "uk" ? "ПАУЗА (Меню)" : "PAUSED (Menu)",
                "Recording km" or "Запис кілометрів" => LocalizeStatus("RECORDING_KM"),
                "Waiting for TB..." or "Wait for TB..." or "Чекаю TB..." or "Очікування TB..." => LocalizeStatus("WAIT_TB"),
                "Waiting for order upload..." or "Uploading..." or "Відправка..." or "Очікування відправки замовлення..." => LocalizeStatus("WAIT_TB_UPLOAD"),
                "KM NOT REC (TB)" or "KM LOST (TB)" or "КМ ВТРАЧЕНО (TB)" or "КМ НЕ ЗАП (TB)" => LocalizeStatus("KM_NOT_REC"),
                "DELIVERED" or "ДОСТАВЛЕНО" => LocalizeStatus("DELIVERED"),
                "Order paused" or "Замовлення призупинено" => LocalizeStatus("ORDER_PAUSED"),
                "Delivering..." or "Здаємо вантаж..." => uiLanguage == "uk" ? "Здаємо вантаж..." : "Delivering...",
                _ => status
            };

            GameStatus.Text = GameStatus.Text switch
            {
                "OFFLINE" => LocalizeStatus("GAME_OFFLINE"),
                "ACTIVE" => LocalizeStatus("GAME_ACTIVE"),
                "START" => LocalizeStatus("GAME_START"),
                "PAUSE" => LocalizeStatus("PAUSE"),
                "DESYNC ALERT!" => LocalizeStatus("DESYNC"),
                _ => GameStatus.Text
            };

            TbStatus.Text = TbStatus.Text switch
            {
                "TB • OFFLINE" => LocalizeStatus("TB_OFFLINE"),
                "TB • OFFLINE (NET)" => LocalizeStatus("TB_OFFLINE_NET"),
                "TB • ERROR" => LocalizeStatus("TB_ERROR"),
                "TB • KM LOST WARNING" => LocalizeStatus("TB_KM_LOST"),
                "TB • NOT RECORDING" => LocalizeStatus("TB_NOT_RECORDING"),
                "TB • ONLINE" => LocalizeStatus("TB_ONLINE"),
                _ => TbStatus.Text
            };

            if (RouteText == "NOT DEFINED" || RouteText == "НЕ ВИЗНАЧЕНО")
            {
                RouteText = uiLanguage == "uk" ? "НЕ ВИЗНАЧЕНО" : "NOT DEFINED";
            }
            else if (RouteText == "ORDER SUSPENDED" || RouteText == "ЗАМОВЛЕННЯ ПРИЗУПИНЕНО")
            {
                RouteText = uiLanguage == "uk" ? "ЗАМОВЛЕННЯ ПРИЗУПИНЕНО" : "ORDER SUSPENDED";
            }

            if (DistanceInfo.Text == "0 / 0 km" || DistanceInfo.Text == "0 / 0 км")
            {
                DistanceInfo.Text = uiLanguage == "uk" ? "0 / 0 км" : "0 / 0 km";
            }
        }

        private void UpdateDistanceInfoForLanguage()
        {
            if (string.IsNullOrWhiteSpace(DistanceInfo.Text)) return;

            if (DistanceInfo.Text == "0 / 0 km" || DistanceInfo.Text == "0 / 0 км" || DistanceInfo.Text == "0 / 0 mi" || DistanceInfo.Text == "0 / 0 миль")
            {
                DistanceInfo.Text = GetZeroDistanceText();
                return;
            }

            if (DistanceInfo.Text == "To pickup..." || DistanceInfo.Text == "За вантажем...")
            {
                DistanceInfo.Text = uiLanguage == "uk" ? "За вантажем..." : "To pickup...";
                return;
            }

            if (DistanceInfo.Text == "Delivering..." || DistanceInfo.Text == "Здаємо вантаж...")
            {
                DistanceInfo.Text = uiLanguage == "uk" ? "Здаємо вантаж..." : "Delivering...";
                return;
            }
            
            if (DistanceInfo.Text == "Suspended" || DistanceInfo.Text == "Призупинено" || DistanceInfo.Text == "Відчеплено")
            {
                // In English both map to Suspended. In Ukrainian they were different, but we'll use a generic Suspended equivalent.
                // Wait, "Відчеплено" was used when trailer is detached. Let's just use "Призупинено" for both in UK if it's currently Suspended.
                DistanceInfo.Text = uiLanguage == "uk" ? (DistanceInfo.Text == "Відчеплено" ? "Відчеплено" : "Призупинено") : "Suspended";
                return;
            }

            if (uiLanguage == "uk")
            {
                DistanceInfo.Text = DistanceInfo.Text
                    .Replace(" km (", " км (")
                    .Replace(" mi (", " миль (")
                    .Replace(" km", " км")
                    .Replace(" mi", " миль")
                    .Replace("Detached! ", "Від'єднано! ")
                    .Replace(" done)", " пройдено)");
            }
            else
            {
                DistanceInfo.Text = DistanceInfo.Text
                    .Replace(" км (", " km (")
                    .Replace(" миль (", " mi (")
                    .Replace(" км", " km")
                    .Replace(" миль", " mi")
                    .Replace("Від'єднано! ", "Detached! ")
                    .Replace(" пройдено)", " done)");
            }
        }

        public bool UseMiles => _currentGame == GameType.Ats;
        private string CurrentLastJobId
        {
            get => _currentGame == GameType.Ats ? _lastJobIdAts : _lastJobIdEts;
            set
            {
                if (_currentGame == GameType.Ats)
                {
                    _lastJobIdAts = value;
                }
                else
                {
                    _lastJobIdEts = value;
                }
            }
        }

        private string CurrentTbJobId
        {
            get => _currentGame == GameType.Ats ? _tbJobIdAts : _tbJobIdEts;
            set
            {
                if (_currentGame == GameType.Ats)
                {
                    _tbJobIdAts = value;
                }
                else
                {
                    _tbJobIdEts = value;
                }
            }
        }

        private string CurrentLastDeliveredJobId
        {
            get => _currentGame == GameType.Ats ? _lastDeliveredJobIdAts : _lastDeliveredJobIdEts;
            set
            {
                if (_currentGame == GameType.Ats)
                {
                    _lastDeliveredJobIdAts = value;
                }
                else
                {
                    _lastDeliveredJobIdEts = value;
                }
            }
        }

        private void SetCurrentGame(GameType game)
        {
            if (_currentGame == game || game == GameType.Unknown) return;

            if (_currentGame != GameType.Unknown)
            {
                SaveJobState();
                SaveGameState(_currentGame);
            }

            // СНАЧАЛА: сбрасываем состояние СТАРОЙ игры
            ResetCurrentGameSessionState();

            _currentGame = game;

            SpeedUnit.Text = GetSpeedUnitText();
            MaxUnit.Text = GetSpeedUnitText();
            UpdateSpeedWarningText();
            UpdateDistanceInfoForLanguage();
            UpdateSimDisplay();
            _awaitingTelemetryJob = true;
            WriteLog($"Detected game: {_currentGame}");
        }

        private void ResetStartupJobMemory()
        {
            _lastDeliveredTimestamp = DateTime.MinValue;
            _deliveredIndicatorUntil = DateTime.MinValue;
            _deliveredFromLogUntil = DateTime.MinValue;
        }

        private string GetSpeedUnitText()
        {
            return UseMiles ? (uiLanguage == "uk" ? "м/год" : "mph") : (uiLanguage == "uk" ? "км/год" : "km/h");
        }

        private string GetSpeedUnitSuffix()
        {
            return UseMiles ? "mph" : "km/h";
        }

        private string GetDistanceUnitShort()
        {
            return UseMiles ? (uiLanguage == "uk" ? "миль" : "mi") : (uiLanguage == "uk" ? "км" : "km");
        }

        private string GetZeroDistanceText()
        {
            return $"0 / 0 {GetDistanceUnitShort()}";
        }

        public void LoadCityTranslations()
        {
            try
            {
                // Try new multi-language format first (auto-extracted from game files)
                var newPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Resources", "city_translations.json");
                if (File.Exists(newPath))
                {
                    var json = File.ReadAllText(newPath);
                    var data = JsonSerializer.Deserialize<CityTranslationExtractor.MultiLangTranslationFile>(json,
                        new JsonSerializerOptions { PropertyNameCaseInsensitive = true });

                    if (data != null)
                    {
                        _ets2CityTranslations.Clear();
                        _atsCityTranslations.Clear();

                        foreach (var (englishName, langDict) in data.Ets2)
                        {
                            if (!string.IsNullOrWhiteSpace(englishName) && langDict.Count > 0)
                            {
                                _ets2CityTranslations[englishName] = new Dictionary<string, string>(langDict, StringComparer.OrdinalIgnoreCase);
                            }
                        }

                        foreach (var (englishName, langDict) in data.Ats)
                        {
                            if (!string.IsNullOrWhiteSpace(englishName) && langDict.Count > 0)
                            {
                                _atsCityTranslations[englishName] = new Dictionary<string, string>(langDict, StringComparer.OrdinalIgnoreCase);
                            }
                        }

                        int totalCities = _ets2CityTranslations.Count + _atsCityTranslations.Count;
                        WriteLog($"Loaded {totalCities} city translations from auto-extracted file.");
                        return;
                    }
                }
            }
            catch (Exception ex)
            {
                WriteLog($"Failed to load city translations: {ex.Message}");
            }
        }

        /// <summary>
        /// Run city translation extraction from game files in background.
        /// </summary>
        public void RunCityTranslationExtraction(string? ets2Path = null, string? atsPath = null)
        {
            Task.Run(() =>
            {
                var outputPath = CityTranslationExtractor.GetDefaultOutputPath();
                WriteLog("[EXTRACTOR] Starting city translation extraction from game files...");

                var result = CityTranslationExtractor.Extract(ets2Path, atsPath, outputPath, msg => WriteLog($"[EXTRACTOR] {msg}"));

                if (result.Success)
                {
                    WriteLog($"[EXTRACTOR] Done! ETS2: {result.Ets2CityCount} cities, ATS: {result.AtsCityCount} cities, Languages: {result.LanguageCount}");
                    Dispatcher.Invoke(() => 
                    {
                        LastCityExtraction = DateTime.Now.ToString("dd.MM.yyyy HH:mm");
                        SaveStatePublic();
                        LoadCityTranslations();
                    });
                }
                else
                {
                    WriteLog($"[EXTRACTOR] Failed: {result.ErrorMessage}");
                }
            });
        }

        public string GetLocalizedCity(string? city, string? gameType = null)
        {
            if (string.IsNullOrWhiteSpace(city)) return city ?? string.Empty;

            var translations = _currentGame == GameType.Ats ? _atsCityTranslations : _ets2CityTranslations;
            if (gameType == "ATS") translations = _atsCityTranslations;
            else if (gameType == "ETS") translations = _ets2CityTranslations;

            if (uiLanguage != "en" && translations.TryGetValue(city, out var langDict))
            {
                // Try to find translation for the current UI language
                if (langDict.TryGetValue(uiLanguage, out var translated) && !string.IsNullOrWhiteSpace(translated))
                {
                    return translated;
                }
            }

            // If UI language is English, or no translation found, try reverse lookup
            // (in case the city name is already in a translated form)
            if (uiLanguage == "en")
            {
                foreach (var (englishName, langDict2) in translations)
                {
                    foreach (var (_, translatedName) in langDict2)
                    {
                        if (translatedName.Equals(city, StringComparison.OrdinalIgnoreCase))
                            return englishName;
                    }
                }
            }

            return city;
        }

        private string GetJobStateKey(string jobId)
        {
            return GetJobStateKey(_currentGame, jobId);
        }

        private static string GetJobStateKey(GameType game, string jobId)
        {
            if (string.IsNullOrWhiteSpace(jobId)) return jobId;
            string prefix = game == GameType.Ats ? "ats" : "ets";
            return $"{prefix}:{jobId}";
        }

        // Tests point this at a temporary folder so they never touch the user's saved deliveries.
        internal string? _gameStateRootOverride;

        private string GetGameStateFolder(GameType game)
        {
            string root = _gameStateRootOverride
                ?? Path.Combine(DevInstance.LocalAppData, "TruckSimWidget");
            string folder = Path.Combine(root, game == GameType.Ats ? "ATS" : "ETS");
            if (!Directory.Exists(folder)) Directory.CreateDirectory(folder);
            return folder;
        }

        private string GetGameStatePath(GameType game)
        {
            return Path.Combine(GetGameStateFolder(game), "state.json");
        }

        private void SaveGameState(GameType game)
        {
            try
            {
                string lastJob = game == GameType.Ats ? _lastJobIdAts : _lastJobIdEts;
                var state = new GameState
                {
                    LastJobId = lastJob,
                    TbJobId = game == GameType.Ats ? _tbJobIdAts : _tbJobIdEts,
                    LastDeliveredJobId = game == GameType.Ats ? _lastDeliveredJobIdAts : _lastDeliveredJobIdEts,
                    SpeedWarning = game == GameType.Ats ? _speedWarningAts : _speedWarningEts,
                    // ВАЖНО: Сохраняем только активные заказы (с грузом или с зафиксированным прогрессом)
                    JobStates = _jobStates
                        .Where(kvp => kvp.Key.StartsWith(game == GameType.Ats ? "ats:" : "ets:", StringComparison.Ordinal) 
                            && (kvp.Value.HasProgress || kvp.Value.MaxSpeedKmh > 0 || (!string.IsNullOrEmpty(lastJob) && kvp.Key.EndsWith($":{lastJob}", StringComparison.OrdinalIgnoreCase))))
                        .ToDictionary(kvp => kvp.Key, kvp => kvp.Value)
                };

                var json = JsonSerializer.Serialize(state, StateJsonOptions);
                var filePath = GetGameStatePath(game);
                var tempPath = filePath + ".tmp";
                File.WriteAllText(tempPath, json);
                File.Move(tempPath, filePath, true);
            }
            catch (Exception ex)
            {
                WriteLog($"[ERROR] Failed to save game state ({game}): {ex.Message}");
            }
        }

        private void LoadGameState(GameType game)
        {
            LoadGameState(game, GetGameStateFolder(game));
        }

        private void LoadGameState(GameType game, string folder)
        {
            try
            {
                string path = Path.Combine(folder, "state.json");
                DateTime? stateSavedAtUtc = null;
                if (File.Exists(path))
                {
                    try
                    {
                        string content = File.ReadAllText(path);
                        var state = content.TrimStart().StartsWith("{", StringComparison.Ordinal)
                            ? JsonSerializer.Deserialize<GameState>(content, StateJsonOptions)
                            : null;
                        if (state != null)
                        {
                            stateSavedAtUtc = File.GetLastWriteTimeUtc(path);
                            if (game == GameType.Ats)
                            {
                                _lastJobIdAts = state.LastJobId ?? "";
                                _tbJobIdAts = state.TbJobId ?? "";
                                _lastDeliveredJobIdAts = state.LastDeliveredJobId ?? "";
                                _speedWarningAts = Math.Max(0, state.SpeedWarning);
                            }
                            else
                            {
                                _lastJobIdEts = state.LastJobId ?? "";
                                _tbJobIdEts = state.TbJobId ?? "";
                                _lastDeliveredJobIdEts = state.LastDeliveredJobId ?? "";
                                _speedWarningEts = Math.Max(0, state.SpeedWarning);
                            }

                            if (state.JobStates != null)
                            {
                                foreach (var kvp in state.JobStates)
                                {
                                    if (kvp.Value == null) continue;
                                    // Old snapshots keep the distance in the game's unit: km for ETS2, miles for ATS.
                                    kvp.Value.Normalize(game == GameType.Ats);
                                    if (kvp.Value.HasProgress || kvp.Value.MaxSpeedKmh > 0)
                                    {
                                        _jobStates[kvp.Key] = kvp.Value;
                                    }
                                }
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        WriteLog($"[ERROR] Failed to read game state ({game}); trying job files: {ex.Message}");
                    }
                }

                // Individual job files can recover a missing/corrupt aggregate state, or
                // a newer save written just before an interrupted aggregate-state write.
                LoadIndividualJobFiles(game, folder, stateSavedAtUtc);

                // Recover active job ID if empty but present in loaded job states
                string currentSavedJobId = game == GameType.Ats ? _lastJobIdAts : _lastJobIdEts;
                if (string.IsNullOrWhiteSpace(currentSavedJobId))
                {
                    string prefix = game == GameType.Ats ? "ats:" : "ets:";
                    var activeJob = _jobStates
                        .Where(kvp => kvp.Key.StartsWith(prefix, StringComparison.Ordinal) && (kvp.Value.HasProgress || kvp.Value.MaxSpeedKmh > 0))
                        .Select(kvp => kvp.Value)
                        .LastOrDefault();
                    if (activeJob != null && !string.IsNullOrWhiteSpace(activeJob.TelemetryId))
                    {
                        if (game == GameType.Ats) _lastJobIdAts = activeJob.TelemetryId;
                        else _lastJobIdEts = activeJob.TelemetryId;
                        WriteLog($"Recovered active {game} job ID from existing job files: {activeJob.TelemetryId}");
                    }
                }
            }
            catch (Exception ex)
            {
                WriteLog($"[ERROR] Failed to load game state ({game}): {ex.Message}");
            }
        }

        // Загружает все отдельные файлы заказов из папки игры
        private void LoadIndividualJobFiles(GameType game, string folder, DateTime? stateSavedAtUtc)
        {
            try
            {
                if (!Directory.Exists(folder)) return;

                var jobFiles = Directory.GetFiles(folder, "job_*.json");
                foreach (var jobFile in jobFiles)
                {
                    try
                    {
                        string content = File.ReadAllText(jobFile);
                        var jobState = JsonSerializer.Deserialize<JobState>(content, StateJsonOptions);
                        jobState?.Normalize(game == GameType.Ats);
                        if (jobState != null && !string.IsNullOrWhiteSpace(jobState.TelemetryId) && (jobState.HasProgress || jobState.MaxSpeedKmh > 0))
                        {
                            string stateKey = GetJobStateKey(game, jobState.TelemetryId);
                            if (!_jobStates.ContainsKey(stateKey) ||
                                !stateSavedAtUtc.HasValue || File.GetLastWriteTimeUtc(jobFile) > stateSavedAtUtc.Value)
                            {
                                _jobStates[stateKey] = jobState;
                                WriteLog($"Loaded job from individual file: {jobState.TelemetryId}");
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        WriteLog($"[ERROR] Failed to load job file '{jobFile}': {ex.Message}");
                    }
                }
            }
            catch (Exception ex)
            {
                WriteLog($"[ERROR] Failed to read job files directory: {ex.Message}");
            }
        }

        // Сохраняет отдельный заказ в файл JSON в папке игры
        private void SaveIndividualJobFile(GameType game, string jobId, JobState jobState)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(jobId) || jobState == null) return;

                string folder = GetGameStateFolder(game);
                // Используем jobId как имя файла для TrucksBook ID или генерируем безопасное имя
                string safeJobId = Regex.Replace(jobId, "[^a-zA-Z0-9_-]", "_");
                string filePath = Path.Combine(folder, $"job_{safeJobId}.json");

                var json = JsonSerializer.Serialize(jobState, StateJsonOptions);
                var tempPath = filePath + ".tmp";
                File.WriteAllText(tempPath, json);
                File.Move(tempPath, filePath, true);
            }
            catch (Exception ex)
            {
                WriteLog($"Error saving individual job file: {ex.Message}");
            }
        }

        // Загружает отдельный заказ из файла JSON
        private JobState? LoadIndividualJobFile(GameType game, string jobId)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(jobId)) return null;

                string folder = GetGameStateFolder(game);
                string safeJobId = Regex.Replace(jobId, "[^a-zA-Z0-9_-]", "_");
                string filePath = Path.Combine(folder, $"job_{safeJobId}.json");

                if (!File.Exists(filePath)) return null;

                string content = File.ReadAllText(filePath);
                var jobState = JsonSerializer.Deserialize<JobState>(content, StateJsonOptions);
                if (jobState != null)
                {
                    jobState.Normalize(game == GameType.Ats);
                    if (string.IsNullOrWhiteSpace(jobState.TelemetryId)) jobState.TelemetryId = jobId;
                    WriteLog($"Job state loaded from file: {safeJobId}");
                }
                return jobState;
            }
            catch (Exception ex)
            {
                WriteLog($"Error loading individual job file: {ex.Message}");
                return null;
            }
        }

        // Удаляет файл заказа при доставке
        private void DeleteIndividualJobFile(GameType game, string jobId)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(jobId)) return;

                string folder = GetGameStateFolder(game);
                string safeJobId = Regex.Replace(jobId, "[^a-zA-Z0-9_-]", "_");
                string filePath = Path.Combine(folder, $"job_{safeJobId}.json");

                if (File.Exists(filePath))
                {
                    File.Delete(filePath);
                    WriteLog($"Job file deleted: {safeJobId}");
                }
            }
            catch (Exception ex)
            {
                WriteLog($"Error deleting job file: {ex.Message}");
            }
        }

        public async void BtnMinimize_Click(object? sender, RoutedEventArgs e)
        {
            _isManualMinimize = true;
            
            var fadeOut = new DoubleAnimation(0, TimeSpan.FromSeconds(0.2));
            MainBorder.BeginAnimation(OpacityProperty, fadeOut);
            
            _wasSettingsVisibleBeforeMinimize = (_settingsWindow != null && _settingsWindow.IsVisible);
            if (_wasSettingsVisibleBeforeMinimize)
            {
                _settingsWindow!.BeginAnimation(OpacityProperty, fadeOut);
            }
            
            if (_headerOverlay != null && _headerOverlayVisible)
            {
                _headerOverlay.AnimateOpacity(0, 0.2);
            }

            if (_hudWindow != null && _hudWindow.IsVisible)
            {
                _hudWindow.BeginAnimation(OpacityProperty, fadeOut);
            }
            
            await Task.Delay(200);
            WindowGuard.MinimizeByApp(this);

            if (_hudWindow != null && _hudWindow.IsVisible)
            {
                WindowGuard.MinimizeByApp(_hudWindow);
            }
            
            // Восстанавливаем анимацию, чтобы при StateChanged виджет проявился нормально
            MainBorder.BeginAnimation(OpacityProperty, null);
            MainBorder.Opacity = 1.0;

            if (_hudWindow != null && _hudWindow.IsVisible)
            {
                _hudWindow.BeginAnimation(OpacityProperty, null);
                _hudWindow.Opacity = 1.0;
            }
        }

        public void BtnClose_Click(object? sender, RoutedEventArgs e)
        {
            // The close button exits the application completely (the tray command is separate).
            ShutdownApplication("user_exit");
        }

        public void BtnTopmost_Click(object? sender, RoutedEventArgs e)
        {
            Topmost = !Topmost;
            UpdatePinIcon();
            SaveState();
            
            if (_settingsWindow != null)
            {
                _settingsWindow.Topmost = Topmost;
            }
            if (_hudWindow != null)
            {
                _hudWindow.Topmost = Topmost;
            }
        }

        private void UpdatePinIcon()
        {
            _headerOverlay?.UpdatePinIcon(Topmost);
            _hudWindow?.UpdatePinIcon(Topmost);
        }

        protected override void OnClosed(EventArgs e)
        {
            WriteLog("=== OVERLAY CLOSED ===");
            base.OnClosed(e);
            ShutdownApplication("user_exit");
        }

        public void HandleSessionEnding()
        {
            // Windows closes the process itself once the session ends.
            ShutdownApplication("system_shutdown", exitProcess: false);
        }

        // ==================== AUTO-UPDATE ====================

        /// <summary>
        /// Получает текущую версию приложения из сборки
        /// </summary>
        public static string GetCurrentVersion()
        {
            var infoVersionAttr = System.Reflection.Assembly.GetExecutingAssembly().GetCustomAttribute<System.Reflection.AssemblyInformationalVersionAttribute>();
            if (infoVersionAttr != null && !string.IsNullOrWhiteSpace(infoVersionAttr.InformationalVersion))
            {
                var versionStr = infoVersionAttr.InformationalVersion;
                var plusIndex = versionStr.IndexOf('+');
                if (plusIndex >= 0)
                {
                    versionStr = versionStr.Substring(0, plusIndex);
                }
                return versionStr.Replace("-stable", "", StringComparison.OrdinalIgnoreCase);
            }

            var version = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version;
            if (version == null) return "0.0.0";
            return $"{version.Major}.{version.Minor}.{version.Build}";
        }

        /// <summary>
        /// Извлекает номер версии из тега релиза GitHub (например "v1.0.4-stable" -> "1.0.4")
        /// </summary>
        private static string ExtractVersionFromTag(string tag)
        {
            if (string.IsNullOrWhiteSpace(tag)) return "0.0.0";
            string versionStr = tag.TrimStart('v', 'V', '.');
            versionStr = versionStr.Replace("-stable", "", StringComparison.OrdinalIgnoreCase);
            return versionStr;
        }

        /// <summary>
        /// Сравнивает две версии. Возвращает true, если remote новее current
        /// </summary>
        private static bool IsNewerVersion(string remote, string current)
        {
            try
            {
                string remoteNum = remote.Split('-')[0];
                string currentNum = current.Split('-')[0];

                var remoteParts = remoteNum.Split('.').Select(int.Parse).ToArray();
                var currentParts = currentNum.Split('.').Select(int.Parse).ToArray();

                for (int i = 0; i < Math.Min(remoteParts.Length, currentParts.Length); i++)
                {
                    if (remoteParts[i] > currentParts[i]) return true;
                    if (remoteParts[i] < currentParts[i]) return false;
                }
                
                if (remoteParts.Length > currentParts.Length) return true;
                if (remoteParts.Length < currentParts.Length) return false;

                bool remoteIsPrerelease = remote.Contains("-");
                bool currentIsPrerelease = current.Contains("-");

                if (!remoteIsPrerelease && currentIsPrerelease) return true;
                if (remoteIsPrerelease && !currentIsPrerelease) return false;

                if (remoteIsPrerelease && currentIsPrerelease)
                {
                    string remotePre = remote.Substring(remote.IndexOf('-') + 1);
                    string currentPre = current.Substring(current.IndexOf('-') + 1);
                    return ComparePrerelease(remotePre, currentPre) > 0;
                }

                return false;
            }
            catch
            {
                return false;
            }
        }

        private static int ComparePrerelease(string remotePre, string currentPre)
        {
            var remoteParts = remotePre.Split('.');
            var currentParts = currentPre.Split('.');

            for (int i = 0; i < Math.Min(remoteParts.Length, currentParts.Length); i++)
            {
                bool rIsNum = int.TryParse(remoteParts[i], out int rNum);
                bool cIsNum = int.TryParse(currentParts[i], out int cNum);

                if (rIsNum && cIsNum)
                {
                    if (rNum != cNum) return rNum.CompareTo(cNum);
                }
                else if (rIsNum && !cIsNum)
                {
                    return -1;
                }
                else if (!rIsNum && cIsNum)
                {
                    return 1;
                }
                else
                {
                    int cmp = string.Compare(remoteParts[i], currentParts[i], StringComparison.OrdinalIgnoreCase);
                    if (cmp != 0) return cmp;
                }
            }

            return remoteParts.Length.CompareTo(currentParts.Length);
        }

        // BtnCheckUpdate_Click and BtnDonate_Click are now handled via public OnCheckUpdate() / OnDonate() methods called from SettingsWindow

        private DateTime _lastUpdateCheck = DateTime.MinValue;
        private bool _isCooldownActive = false;

        private async void StartCooldownTimer()
        {
            if (_isCooldownActive) return;
            _isCooldownActive = true;
            
            try
            {
                Dispatcher.Invoke(() => { if (_settingsWindow != null) _settingsWindow.BtnCheckUpdate.IsEnabled = false; });
                
                while (true)
                {
                    double elapsed = (DateTime.Now - _lastUpdateCheck).TotalSeconds;
                    if (elapsed >= 30) break;
                    
                    int remaining = (int)Math.Ceiling(30 - elapsed);
                    Dispatcher.Invoke(() =>
                    {
                        if (_settingsWindow != null)
                            _settingsWindow.BtnCheckUpdate.Content = uiLanguage == "uk" 
                                ? $"⏳ {remaining} сек." 
                                : $"⏳ {remaining} sec";
                    });
                    
                    await Task.Delay(500);
                }
                
                Dispatcher.Invoke(() =>
                {
                    if (_settingsWindow != null)
                    {
                        _settingsWindow.BtnCheckUpdate.IsEnabled = true;
                        _settingsWindow.BtnCheckUpdate.Background = new SolidColorBrush(Color.FromRgb(67, 160, 71));
                        _settingsWindow.BtnCheckUpdate.Content = uiLanguage == "uk" ? "🔄 Перевірити оновлення" : "🔄 Check for updates";
                    }
                });
            }
            catch (Exception ex) { WriteLog(ex.ToString()); }
            finally
            {
                _isCooldownActive = false;
            }
        }

#if DEBUG
        internal static bool _isUpdateSimulationActive = false;
        internal static string? _simulationInstallerPath = null;
        internal static string? _simulationVersion = null;

        internal static bool CheckUpdateSimulationArgs(string[]? args = null)
        {
            if (_isUpdateSimulationActive) return true;

            args ??= Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length; i++)
            {
                string arg = args[i];

                if (arg.Equals("--simulate-update", StringComparison.OrdinalIgnoreCase) ||
                    arg.Equals("--test-update", StringComparison.OrdinalIgnoreCase) ||
                    arg.Equals("-simulate-update", StringComparison.OrdinalIgnoreCase) ||
                    arg.Equals("-test-update", StringComparison.OrdinalIgnoreCase))
                {
                    _isUpdateSimulationActive = true;
                    if (i + 1 < args.Length && !args[i + 1].StartsWith("-"))
                    {
                        _simulationInstallerPath = args[i + 1].Trim('"', ' ');
                    }
                    break;
                }
                else if (arg.StartsWith("--simulate-update=", StringComparison.OrdinalIgnoreCase))
                {
                    _isUpdateSimulationActive = true;
                    _simulationInstallerPath = arg.Substring("--simulate-update=".Length).Trim('"', ' ');
                    break;
                }
                else if (arg.StartsWith("--test-update=", StringComparison.OrdinalIgnoreCase))
                {
                    _isUpdateSimulationActive = true;
                    _simulationInstallerPath = arg.Substring("--test-update=".Length).Trim('"', ' ');
                    break;
                }
            }

            for (int i = 0; i < args.Length; i++)
            {
                string arg = args[i];
                if (arg.StartsWith("--simulate-version=", StringComparison.OrdinalIgnoreCase))
                {
                    _simulationVersion = arg.Substring("--simulate-version=".Length).Trim('"', ' ');
                }
                else if ((arg.Equals("--simulate-version", StringComparison.OrdinalIgnoreCase) ||
                          arg.Equals("--test-version", StringComparison.OrdinalIgnoreCase)) &&
                         i + 1 < args.Length && !args[i + 1].StartsWith("-"))
                {
                    _simulationVersion = args[i + 1].Trim('"', ' ');
                }
            }

            return _isUpdateSimulationActive;
        }

        internal static string? FindCandidateInstaller(string? baseDir = null, string? desktopReleases = null)
        {
            var candidates = new List<string>();

            // 1. Desktop Releases folder
            desktopReleases ??= Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.Desktop),
                "TruckSim Widget",
                "Releases");

            if (Directory.Exists(desktopReleases))
            {
                candidates.AddRange(Directory.GetFiles(desktopReleases, "TruckSimWidgetSetup*.exe"));
            }

            // 2. Installed application directory / Programs
            string localAppData = DevInstance.LocalAppData;
            string installedSetup = Path.Combine(localAppData, "Programs", "TruckSim Widget", "TruckSimWidgetSetup.exe");
            if (File.Exists(installedSetup))
            {
                candidates.Add(installedSetup);
            }

            // 3. Base directory
            baseDir ??= AppDomain.CurrentDomain.BaseDirectory;
            string baseDirSetup = Path.Combine(baseDir, "TruckSimWidgetSetup.exe");
            if (File.Exists(baseDirSetup))
            {
                candidates.Add(baseDirSetup);
            }

            // 4. Relative solution directories (for development/testing)
            try
            {
                string? current = baseDir;
                for (int i = 0; i < 5 && current != null; i++)
                {
                    string releasesDir = Path.Combine(current, "Releases");
                    if (Directory.Exists(releasesDir))
                    {
                        candidates.AddRange(Directory.GetFiles(releasesDir, "TruckSimWidgetSetup*.exe"));
                    }
                    string setupOut = Path.Combine(current, "TruckSimWidgetSetup", "bin", "Release", "net8.0-windows", "win-x64", "publish", "TruckSimWidgetSetup.exe");
                    if (File.Exists(setupOut))
                    {
                        candidates.Add(setupOut);
                    }
                    current = Directory.GetParent(current)?.FullName;
                }
            }
            catch (Exception ex) { System.Diagnostics.Trace.WriteLine(ex.ToString()); }

            return candidates
                .Where(File.Exists)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderByDescending(File.GetLastWriteTime)
                .FirstOrDefault();
        }

        internal static string ComputeFileSha256(string filePath)
        {
            using var sha = System.Security.Cryptography.SHA256.Create();
            using var stream = File.OpenRead(filePath);
            byte[] hash = sha.ComputeHash(stream);
            return Convert.ToHexString(hash).ToLowerInvariant();
        }

#endif

        /// <summary>
        /// Проверяет наличие обновлений через GitHub API
        /// </summary>
        private async Task CheckForUpdatesAsync(bool silent)
        {
            if (_isCheckingUpdate || _isCooldownActive) return;

#if DEBUG
            bool isSimulated = CheckUpdateSimulationArgs();
#endif

            // Защита от лимитов GitHub API (60 запросов в час)
            // При тихой проверке (старт приложения) проверяем не чаще раз в 15 минут (если не симуляция)
            if (
#if DEBUG
                !isSimulated &&
#endif
                silent && (DateTime.Now - _lastUpdateCheck).TotalMinutes < 15) return;
            // При ручной проверке обрабатывается через StartCooldownTimer (кнопка заблокирована)

            _isCheckingUpdate = true;
            bool isError = false;
            _lastUpdateCheck = DateTime.Now;

            try
            {
                Dispatcher.Invoke(() =>
                {
                    if (_settingsWindow != null)
                    {
                        _settingsWindow.BtnCheckUpdate.IsEnabled = false;
                        _settingsWindow.BtnCheckUpdate.Content = uiLanguage == "uk" ? "⏳ Перевірка..." : "⏳ Checking...";
                        _settingsWindow.UpdateStatusText.Text = "";
                    }
                });

#if DEBUG
                if (isSimulated)
                {
                    WriteLog("=== UPDATE SIMULATION MODE ACTIVE ===");

                    string? installerPath = _simulationInstallerPath;
                    if (string.IsNullOrEmpty(installerPath) || !File.Exists(installerPath))
                    {
                        installerPath = FindCandidateInstaller();
                    }

                    if (string.IsNullOrEmpty(installerPath) || !File.Exists(installerPath))
                    {
                        // Prompt user with file picker if interactive
                        Dispatcher.Invoke(() =>
                        {
                            var ofd = new Microsoft.Win32.OpenFileDialog
                            {
                                Title = uiLanguage == "uk"
                                    ? "Виберіть інсталятор TruckSimWidgetSetup для симуляції оновлення"
                                    : "Select TruckSimWidgetSetup installer for update simulation",
                                Filter = "TruckSimWidgetSetup (*.exe)|*.exe|All Files (*.*)|*.*"
                            };

                            if (ofd.ShowDialog(this) == true)
                            {
                                installerPath = ofd.FileName;
                            }
                        });
                    }

                    if (string.IsNullOrEmpty(installerPath) || !File.Exists(installerPath))
                    {
                        WriteLog("[SIMULATE ERROR] No installer file found for update simulation.");
                        Dispatcher.Invoke(() =>
                        {
                            CustomMessageBox.Show(this,
                                uiLanguage == "uk"
                                    ? "Режим тестування: файл інсталятора TruckSimWidgetSetup не знайдено.\n\nВкажіть шлях через параметр: --simulate-update \"шлях\\до\\TruckSimWidgetSetup.exe\" або помістіть інсталятор у папку Releases на Робочому столі."
                                    : "Test mode: TruckSimWidgetSetup installer file was not found.\n\nPlease specify the path: --simulate-update \"path\\to\\TruckSimWidgetSetup.exe\" or place the installer in Desktop\\TruckSim Widget\\Releases.",
                                "Update Simulation",
                                "OK",
                                string.Empty);

                            if (_settingsWindow != null)
                            {
                                _settingsWindow.UpdateStatusText.Foreground = Brushes.Red;
                                _settingsWindow.UpdateStatusText.Text = uiLanguage == "uk"
                                    ? "❌ Інсталятор не знайдено"
                                    : "❌ Installer not found";
                            }
                        });
                        _isCheckingUpdate = false;
                        return;
                    }

                    string simCurrentVersion = GetCurrentVersion();
                    string simRemoteVersion = !string.IsNullOrEmpty(_simulationVersion)
                        ? _simulationVersion
                        : "1.6.5-beta.1";

                    if (!IsNewerVersion(simRemoteVersion, simCurrentVersion))
                    {
                        simRemoteVersion = "9.9.9-test";
                    }

                    string simReleaseName = $"TruckSim Widget v{simRemoteVersion} (Test Simulation)";
                    string assetName = Path.GetFileName(installerPath);
                    string expectedSha256 = ComputeFileSha256(installerPath);
                    string simHtmlUrl = "https://github.com/TheVarmax/TruckSim-Widget/releases";
                    string simBody = uiLanguage == "uk"
                        ? "## 🚀 Тестова симуляція оновлення\n\n- Перевірка передачі управління від віджета до апдейтера.\n- Перевірка верифікації хешу SHA-256.\n- Перевірка автономного оновлення через інсталятор."
                        : "## 🚀 Test Update Simulation\n\n- Verified handover from widget to updater.\n- Verified SHA-256 checksum integrity verification.\n- Verified autonomous installer execution.";

                    WriteLog($"[SIMULATE] Using installer: {installerPath}");
                    WriteLog($"[SIMULATE] Computed SHA-256: {expectedSha256}");
                    WriteLog($"[SIMULATE] Triggering update confirmation dialog for {simReleaseName}...");

                    Dispatcher.Invoke(() =>
                    {
                        if (_settingsWindow != null)
                        {
                            _settingsWindow.UpdateStatusText.Foreground = new SolidColorBrush(Color.FromRgb(82, 193, 79));
                            _settingsWindow.UpdateStatusText.Text = uiLanguage == "uk"
                                ? $"🆕 Доступне оновлення: {simReleaseName}"
                                : $"🆕 Update available: {simReleaseName}";
                        }
                    });

                    // Small delay on startup so main window finishes rendering before modal popup
                    if (silent)
                    {
                        await Task.Delay(400);
                    }

                    ShowUpdateConfirmDialog(simReleaseName, installerPath, assetName, simHtmlUrl, simBody, expectedSha256, isBeta: false);
                    _isCheckingUpdate = false;
                    return;
                }

#endif
                WriteLog("Checking for updates...");

                var client = _sharedHttpClient;

                var response = await client.GetStringAsync(GitHubApiUrl);
                using var doc = JsonDocument.Parse(response);
                
                if (doc.RootElement.ValueKind != JsonValueKind.Array || doc.RootElement.GetArrayLength() == 0)
                {
                    WriteLog("No releases found on GitHub.");
                    _isCheckingUpdate = false;
                    return;
                }

                JsonElement? targetRelease = null;
                bool isBeta = false;
                string tagName = "";
                string releaseName = "";
                string remoteVersion = "";

                foreach (var release in doc.RootElement.EnumerateArray())
                {
                    string tName = release.GetProperty("tag_name").GetString() ?? "";
                    string rName = release.GetProperty("name").GetString() ?? tName;
                    bool beta = tName.Contains("beta", StringComparison.OrdinalIgnoreCase) || rName.Contains("beta", StringComparison.OrdinalIgnoreCase);

                    if (beta)
                    {
                        var plan = LicenseManager.Instance.CurrentPlan;
                        bool isTesterOrDev = plan == "tester" || plan == "developer";
                        if (!isTesterOrDev) continue;
                        if (SkipBetaUpdates) continue;
                    }

                    targetRelease = release;
                    isBeta = beta;
                    tagName = tName;
                    releaseName = rName;
                    remoteVersion = ExtractVersionFromTag(tagName);
                    break;
                }

                if (targetRelease == null)
                {
                    WriteLog("No suitable releases found.");
                    _isCheckingUpdate = false;
                    return;
                }

                var latestRelease = targetRelease.Value;
                string htmlUrl = latestRelease.TryGetProperty("html_url", out var urlProp) ? urlProp.GetString() ?? "" : "";
                string body = latestRelease.TryGetProperty("body", out var bodyProp) ? bodyProp.GetString() ?? "" : "";
                string currentVersion = GetCurrentVersion();

                WriteLog($"Current version: {currentVersion}, Selected: {remoteVersion} ({tagName}) - Beta: {isBeta}");

                if (IsNewerVersion(remoteVersion, currentVersion))
                {
                    string? downloadUrl = null;
                    string? assetName = null;
                    string? expectedSha256 = null;
                    string? sha256AssetUrl = null;

                    if (latestRelease.TryGetProperty("assets", out var assets))
                    {
                        string expectedName = $"TruckSimWidgetSetup-{remoteVersion}.exe";
                        string expectedShaName = $"{expectedName}.sha256";

                        foreach (var asset in assets.EnumerateArray())
                        {
                            string name = asset.GetProperty("name").GetString() ?? "";
                            if (name.Equals(expectedName, StringComparison.OrdinalIgnoreCase))
                            {
                                downloadUrl = asset.GetProperty("browser_download_url").GetString();
                                assetName = name;
                                if (asset.TryGetProperty("digest", out var digestElem))
                                {
                                    expectedSha256 = NormalizeSha256(digestElem.GetString());
                                }
                            }
                            else if (name.Equals(expectedShaName, StringComparison.OrdinalIgnoreCase) ||
                                     name.Equals("checksums.txt", StringComparison.OrdinalIgnoreCase))
                            {
                                sha256AssetUrl = asset.GetProperty("browser_download_url").GetString();
                            }
                        }

                        if (string.IsNullOrEmpty(expectedSha256) && !string.IsNullOrEmpty(sha256AssetUrl))
                        {
                            try
                            {
                                string checksumContent = await client.GetStringAsync(sha256AssetUrl);
                                expectedSha256 = ExtractSha256FromChecksumText(checksumContent, expectedName);
                            }
                            catch (Exception ex)
                            {
                                WriteLog($"[WARN] Failed to download checksum asset: {ex.Message}");
                            }
                        }
                    }

                    if (downloadUrl != null && assetName != null)
                    {
                        if (string.IsNullOrEmpty(expectedSha256))
                        {
                            WriteLog($"[SECURITY ERROR] Aborting update: No valid SHA-256 digest or checksum asset found for {assetName}. Verification is fail-closed.");
                            if (!silent)
                            {
                                Dispatcher.Invoke(() =>
                                {
                                    if (_settingsWindow != null)
                                    {
                                        _settingsWindow.UpdateStatusText.Foreground = Brushes.Red;
                                        _settingsWindow.UpdateStatusText.Text = uiLanguage == "uk"
                                            ? "❌ Помилка безпеки оновлення: SHA-256 хеш відсутній"
                                            : "❌ Update verification failed: SHA-256 missing";
                                    }
                                });
                            }
                            return;
                        }

                        WriteLog($"Update available: {releaseName}, asset: {assetName}, expected SHA-256: {expectedSha256}");

                        Dispatcher.Invoke(() =>
                        {
                            if (_settingsWindow != null)
                            {
                                _settingsWindow.UpdateStatusText.Foreground = new SolidColorBrush(Color.FromRgb(82, 193, 79));
                                _settingsWindow.UpdateStatusText.Text = uiLanguage == "uk"
                                    ? $"🆕 Доступне оновлення: {releaseName}"
                                    : $"🆕 Update available: {releaseName}";
                            }
                        });

                        // Показываем диалог подтверждения
                        ShowUpdateConfirmDialog(releaseName, downloadUrl, assetName, htmlUrl, body, expectedSha256, isBeta);
                    }
                    else
                    {
                        WriteLog("Update found but no installer EXE asset available");
                        if (!silent)
                        {
                            Dispatcher.Invoke(() =>
                            {
                                if (_settingsWindow != null)
                                {
                                    _settingsWindow.UpdateStatusText.Foreground = new SolidColorBrush(Color.FromRgb(243, 156, 18));
                                    _settingsWindow.UpdateStatusText.Text = uiLanguage == "uk"
                                        ? "⚠ Оновлення знайдено, але файл недоступний"
                                        : "⚠ Update found but file not available";
                                }
                            });
                        }
                    }
                }
                else
                {
                    WriteLog("No updates available");
                    if (!silent)
                    {
                        Dispatcher.Invoke(() =>
                        {
                            if (_settingsWindow != null)
                            {
                                _settingsWindow.UpdateStatusText.Foreground = new SolidColorBrush(Color.FromRgb(82, 193, 79));
                                _settingsWindow.UpdateStatusText.Text = uiLanguage == "uk"
                                    ? "✅ У вас остання версія"
                                    : "✅ You have the latest version";
                            }
                        });
                    }
                }
            }
            catch (Exception ex)
            {
                isError = true;
                WriteLog($"Update check failed: {ex.Message}");
                if (!silent)
                {
                Dispatcher.Invoke(() =>
                {
                    if (_settingsWindow != null)
                    {
                        _settingsWindow.UpdateStatusText.Foreground = Brushes.Red;
                        _settingsWindow.UpdateStatusText.Text = uiLanguage == "uk"
                            ? "❌ Помилка перевірки оновлень"
                            : "❌ Update check failed";
                        _settingsWindow.BtnCheckUpdate.Background = new SolidColorBrush(Color.FromRgb(211, 47, 47));
                    }
                });
                }
            }
            finally
            {
                _isCheckingUpdate = false;
                
                if (!isError)
                {
                    _lastUpdateCheck = DateTime.Now;
                    if (!silent) 
                    {
                        StartCooldownTimer();
                    }
                    else
                    {
                        Dispatcher.Invoke(() =>
                        {
                            if (_settingsWindow != null)
                            {
                                _settingsWindow.BtnCheckUpdate.IsEnabled = true;
                                _settingsWindow.BtnCheckUpdate.Background = new SolidColorBrush(Color.FromRgb(67, 160, 71));
                                _settingsWindow.BtnCheckUpdate.Content = uiLanguage == "uk" ? "🔄 Перевірити оновлення" : "🔄 Check for updates";
                            }
                        });
                    }
                }
                else
                {
                    Dispatcher.Invoke(() =>
                    {
                        if (_settingsWindow != null)
                        {
                            _settingsWindow.BtnCheckUpdate.IsEnabled = true;
                            _settingsWindow.BtnCheckUpdate.Content = uiLanguage == "uk" ? "🔄 Перевірити оновлення" : "🔄 Check for updates";
                        }
                    });
                }
            }
        }

        internal static string NormalizeSha256(string? input)
        {
            if (string.IsNullOrWhiteSpace(input)) return "";
            string clean = input.Trim();
            if (clean.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
                clean = clean.Substring(7).Trim();
            if (clean.Length == 64 && System.Text.RegularExpressions.Regex.IsMatch(clean, "^[0-9a-fA-F]{64}$"))
                return clean.ToLowerInvariant();
            return "";
        }

        internal static string ExtractSha256FromChecksumText(string text, string targetAssetName)
        {
            if (string.IsNullOrWhiteSpace(text)) return "";
            var lines = text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (var line in lines)
            {
                var trimmed = line.Trim();
                var parts = trimmed.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 2)
                {
                    string candidateHash = NormalizeSha256(parts[0]);
                    string fileName = parts[1].TrimStart('*').Trim();
                    if (!string.IsNullOrEmpty(candidateHash) && fileName.Equals(targetAssetName, StringComparison.OrdinalIgnoreCase))
                        return candidateHash;
                }
                else if (parts.Length == 1)
                {
                    string candidateHash = NormalizeSha256(parts[0]);
                    if (!string.IsNullOrEmpty(candidateHash))
                        return candidateHash;
                }
            }
            return "";
        }

        /// <summary>
        /// Загружает release notes текущей версии из GitHub API.
        /// Используется как fallback, если предыдущая версия не сохранила body в state.
        /// </summary>
        private async Task FetchLatestReleaseNotesAsync()
        {
            try
            {
                string currentVersion = GetCurrentVersion();
                WriteLog($"Fetching release notes for current version {currentVersion}...");

                var client = _sharedHttpClient;

                var response = await client.GetStringAsync(GitHubApiUrl);
                using var doc = JsonDocument.Parse(response);

                if (doc.RootElement.ValueKind != JsonValueKind.Array) return;

                foreach (var release in doc.RootElement.EnumerateArray())
                {
                    string tagName = release.GetProperty("tag_name").GetString() ?? "";
                    string releaseVersion = ExtractVersionFromTag(tagName);

                    if (releaseVersion == currentVersion)
                    {
                        LatestReleaseName = release.GetProperty("name").GetString() ?? tagName;
                        LatestReleaseBody = release.TryGetProperty("body", out var bodyProp)
                            ? bodyProp.GetString() ?? ""
                            : "";
                        LatestReleaseUrl = release.TryGetProperty("html_url", out var urlProp)
                            ? urlProp.GetString() ?? ""
                            : "";

                        WriteLog($"Fetched release notes for {releaseVersion}: {LatestReleaseName}");
                        break;
                    }
                }
            }
            catch (Exception ex)
            {
                WriteLog($"[WARN] Failed to fetch release notes: {ex.Message}");
            }
        }

        /// <summary>
        /// Показывает диалог подтверждения обновления
        /// </summary>
        private void ShowUpdateConfirmDialog(string releaseName, string downloadUrl, string assetName, string htmlUrl, string body, string expectedSha256, bool isBeta = false)
        {
            if (_hiddenInTray)
            {
                // No dialog and no focus change while the widget sits in the tray: ask when it is shown.
                _pendingWhenShown = () => ShowUpdateConfirmDialog(releaseName, downloadUrl, assetName, htmlUrl, body, expectedSha256, isBeta);
                return;
            }
            Dispatcher.Invoke(() =>
            {
                string title = uiLanguage == "uk" ? "Оновлення доступне" : "Update Available";
                string message = uiLanguage == "uk"
                    ? $"Доступна нова {(isBeta ? "БЕТА " : "")}версія: {releaseName}\n\nВстановити оновлення?\n\nПрограма буде закрита для оновлення файлів."
                    : $"A new {(isBeta ? "BETA " : "")}version is available: {releaseName}\n\nInstall update?\n\nThe application will close to update files.";

                string yesBtn = isBeta ? (uiLanguage == "uk" ? "Встановити" : "Install") : (uiLanguage == "uk" ? "Так" : "Yes");
                string noBtn = isBeta ? (uiLanguage == "uk" ? "Пропустити" : "Skip") : (uiLanguage == "uk" ? "Ні" : "No");

                var result = CustomMessageBox.Show(this, message, title, yesBtn, noBtn);

                if (result == MessageBoxResult.Yes)
                {
                    LatestReleaseUrl = htmlUrl;
                    LatestReleaseName = releaseName;
                    LatestReleaseBody = body;
                    SaveState();
                    LaunchUpdaterAndShutdown(downloadUrl, assetName, expectedSha256);
                }
                else if (isBeta)
                {
                    SkipBetaUpdates = true;
                    SaveState();
                    ScheduleCloudSyncUpload();
                }
            });
        }

        /// <summary>
        /// Запускает updater.exe, передавая URL для скачивания, и сразу закрывает виджет
        /// </summary>
        private void LaunchUpdaterAndShutdown(string downloadUrl, string assetName, string expectedSha256)
        {
            try
            {
                // Проверяем, что updater.exe существует
                string updaterPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "updater.exe");
                if (!File.Exists(updaterPath))
                {
                    // Если updater.exe не найден в папке приложения, пробуем рядом с exe
                    string? exeDir = Path.GetDirectoryName(Environment.ProcessPath);
                    if (exeDir != null)
                        updaterPath = Path.Combine(exeDir, "updater.exe");
                }

                if (!File.Exists(updaterPath))
                {
#if DEBUG
                    // Development-only fallback. Release builds must use the updater
                    // shipped beside the application executable.
                    string[] devPaths = new[]
                    {
                        Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "..", "..", "Updater", "bin", "Release", "net8.0-windows", "win-x64", "publish", "updater.exe"),
                        Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "..", "..", "Updater", "bin", "Debug", "net8.0-windows", "win-x64", "publish", "updater.exe"),
                        Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "..", "..", "..", "Updater", "bin", "Release", "net8.0-windows", "win-x64", "publish", "updater.exe"),
                        Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "..", "..", "..", "Updater", "bin", "Debug", "net8.0-windows", "win-x64", "publish", "updater.exe")
                    };

                    foreach (var p in devPaths)
                    {
                        if (File.Exists(p))
                        {
                            updaterPath = Path.GetFullPath(p);
                            break;
                        }
                    }
#endif
                }

                if (!File.Exists(updaterPath))
                {
                    throw new FileNotFoundException(
                        uiLanguage == "uk"
                            ? "updater.exe не знайдено. Переконайтеся, що файл знаходиться в папці програми."
                            : "updater.exe not found. Make sure the file is in the application folder.");
                }

                string appDir = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\');
                string appExe = Environment.ProcessPath ?? Process.GetCurrentProcess().MainModule?.FileName ?? "";
                string logPath = appLogFilePath;

                WriteLog($"Launching updater: {updaterPath}");
                WriteLog($"Args: \"{downloadUrl}\" \"{assetName}\" \"{appDir}\" \"{appExe}\" \"{logPath}\" \"{uiLanguage}\" \"{expectedSha256}\"");

                // Запускаем updater.exe с URL для скачивания и ожидаемым хешем
                var updaterStart = new ProcessStartInfo
                {
                    FileName = updaterPath,
                    UseShellExecute = true,
                    WorkingDirectory = Path.GetDirectoryName(updaterPath) ?? appDir,
                };
                foreach (string argument in new[] { downloadUrl, assetName, appDir, appExe, logPath, uiLanguage, expectedSha256 })
                    updaterStart.ArgumentList.Add(argument);
                Process.Start(updaterStart);

                WriteLog("Updater launched, shutting down for update...");

                // Сохраняем состояние и закрываем приложение штатным путём
                ShutdownApplication("update");
            }
            catch (Exception ex)
            {
                string displayMessage = ex.Message;
                
                // Если ошибка 1223 (Операция отменена пользователем)
                if (ex is System.ComponentModel.Win32Exception win32ex && win32ex.NativeErrorCode == 1223)
                {
                    displayMessage = uiLanguage == "uk"
                        ? "Запуск скасовано. Якщо Windows SmartScreen заблокував запуск, натисніть «Докладніше» (More info) і виберіть «Виконати в будь-якому випадку» (Run anyway)."
                        : "Launch canceled. If Windows SmartScreen blocked the app, click 'More info' and then 'Run anyway'.";
                }

                WriteLog($"Failed to launch updater: {ex.Message}");

                if (_settingsWindow != null)
                {
                    _settingsWindow.UpdateStatusText.Foreground = Brushes.Red;
                    _settingsWindow.UpdateStatusText.Text = uiLanguage == "uk"
                        ? $"❌ Помилка: Запуск скасовано"
                        : $"❌ Error: Launch canceled";
                    _settingsWindow.BtnCheckUpdate.IsEnabled = true;
                    _settingsWindow.BtnCheckUpdate.Content = uiLanguage == "uk" ? "🔄 Перевірити оновлення" : "🔄 Check for updates";
                }

                ShowUpdateErrorDialog(displayMessage);
            }
        }

        /// <summary>
        /// Показывает диалог ошибки обновления с кнопками копирования почты и сохранения лога
        /// </summary>
        private void ShowUpdateErrorDialog(string errorMessage)
        {
            bool isUk = uiLanguage == "uk";
            string title = isUk ? "Помилка оновлення" : "Update Error";
            string body = isUk
                ? $"Під час оновлення виникла помилка:\n{errorMessage}\n\n" +
                  $"Будь ласка, надішліть лог на {SupportEmail}\n\n" +
                  $"Скопіювати email у буфер обміну?"
                : $"An error occurred during update:\n{errorMessage}\n\n" +
                  $"Please send the log to {SupportEmail}\n\n" +
                  $"Copy email to clipboard?";

            string yesBtn = isUk ? "Так" : "Yes";
            string noBtn = isUk ? "Ні" : "No";

            var result = CustomMessageBox.Show(this, body, title, yesBtn, noBtn);

            if (result == MessageBoxResult.Yes)
            {
                try
                {
                    Clipboard.SetText(SupportEmail);
                    string copied = isUk ? "Email скопійовано!" : "Email copied!";
                    if (_settingsWindow != null) _settingsWindow.UpdateStatusText.Text = $"📋 {copied}";
                }
                catch (Exception ex) { WriteLog(ex.ToString()); }

                // Предлагаем сохранить лог
                try
                {
                    var dialog = new Microsoft.Win32.SaveFileDialog
                    {
                        Filter = isUk ? "Текстові файли (*.txt)|*.txt|Усі файли (*.*)|*.*"
                                      : "Text files (*.txt)|*.txt|All files (*.*)|*.*",
                        FileName = "trucksim_widget_log.txt",
                        Title = isUk ? "Зберегти лог" : "Save log file"
                    };

                    if (dialog.ShowDialog(this) == true)
                    {
                        if (File.Exists(appLogFilePath))
                        {
                            File.Copy(appLogFilePath, dialog.FileName, overwrite: true);
                            string saved = isUk ? "Лог збережено!" : "Log saved!";
                            if (_settingsWindow != null) _settingsWindow.UpdateStatusText.Text = $"💾 {saved}";
                        }
                    }
                }
                catch (Exception ex)
                {
                    WriteLog($"Failed to save log copy: {ex.Message}");
                }
            }
        }

        // ==================== NEW METHODS FOR REDESIGNED UI ====================

        private int CurrentSpeedWarning
        {
            get => _currentGame == GameType.Ats ? _speedWarningAts : _speedWarningEts;
            set
            {
                if (_currentGame == GameType.Ats)
                    _speedWarningAts = value;
                else
                    _speedWarningEts = value;
            }
        }

        private void UpdateSpeedWarningText()
        {
            _settingsWindow?.SetSpeedWarningText(Math.Max(0, CurrentSpeedWarning).ToString());
        }

        private void ApplySpeedWarningColor()
        {
            if (int.TryParse(SpeedValue.Text, out var speed))
            {
                ApplySpeedWarningColor(speed);
            }
        }

        private System.Windows.Threading.DispatcherTimer? _speedWarningSoundTimer;
        private System.Windows.Media.MediaPlayer? _speedWarningPlayer;

        private void PlayWarningBeep()
        {
            if (_speedWarningPlayer == null)
            {
                _speedWarningPlayer = new System.Windows.Media.MediaPlayer();
            }
            
            _speedWarningPlayer.Stop();
            _speedWarningPlayer.Close();
            _speedWarningPlayer.Open(new Uri(System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Assets", "warning.m4a")));
            _speedWarningPlayer.Play();
        }

        private void ApplySpeedWarningColor(int currentSpeed)
        {
            if (_speedWarningSoundTimer == null)
            {
                _speedWarningSoundTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
                _speedWarningSoundTimer.Tick += (s, e) => PlayWarningBeep();
            }

            int threshold = Math.Max(0, CurrentSpeedWarning);
            if (_speedContext.Allows(SpeedWarningAuto) && threshold > 0 && currentSpeed >= threshold)
            {
                SpeedValue.Foreground = System.Windows.Media.Brushes.Red;
                if (!_speedWarningSoundTimer.IsEnabled)
                {
                    PlayWarningBeep();
                    _speedWarningSoundTimer.Start();
                }
            }
            else
            {
                SpeedValue.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, "AccentBrush_Speed");
                if (_speedWarningSoundTimer.IsEnabled)
                {
                    _speedWarningSoundTimer.Stop();
                    _speedWarningPlayer?.Stop();
                }
            }
        }

        private void ApplyLanguageSelection()
        {
            _settingsWindow?.SetLanguage(uiLanguage);
        }

        private void UpdateSimDisplay()
        {
            // SimCard now shows TrucksBook status (dot + TbStatus text).
            // The TbStatusDot and TbStatus are updated in CheckStatusAndProcesses.
            // This method is retained as a no-op for backward compatibility with callers.
        }

        // ==================== HEADER AUTO-HIDE ====================

        public bool AutoHideHeader => true;

        private const double HeaderHoverZoneHeight = 30;
        private const double HeaderOverlayOffset = 6;
        private const double HeaderOverlayFadeSeconds = 0.2;

        private void EnsureHeaderOverlay()
        {
            if (_headerOverlay != null) return;
            _headerOverlay = new HeaderOverlayWindow(this);
            _headerOverlay.SetTrayCommandText(GetTrayCommandText());
            _headerOverlay.Owner = this;
            double effectiveScale = BASE_SCALE * (_uiScale / 100.0);
            _headerOverlay.SetScale(effectiveScale);
            _headerOverlay.Opacity = 1;
            _headerOverlay.SetOpacity(0);
            _headerOverlay.IsHitTestVisible = false;
            _headerOverlay.Show();
            _overlayHideTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(180) };
            _overlayHideTimer.Tick += (s, e) =>
            {
                _overlayHideTimer?.Stop();
                if (!_overlayHover && !IsPointerInHoverZone())
                {
                    HideHeaderOverlay();
                }
            };
        }

        private void PlaceHudAtDefault()
        {
            if (_hudWindow == null) return;
            var wa = SystemParameters.WorkArea;
            double height = _hudWindow.ActualHeight > 0 ? _hudWindow.ActualHeight : _hudWindow.DesiredSize.Height;
            _hudWindow.PlaceAtCenter(wa.Left + wa.Width / 2, SystemParameters.PrimaryScreenHeight - height - 20);
        }

        /// <summary>
        /// Keeps a restored window's visible card fully inside a monitor (same rule as dragging).
        /// Positions on no monitor are reset to the default; cards that stick out are moved inside.
        /// The correction is for now only: the saved position is not changed, so a monitor that is
        /// not available yet (at sign-in) does not cost the user the position chosen on it.
        /// </summary>
        private WindowGuard.PositionFix FitRestoredWindow(Window window, Action applyDefault, string name)
        {
            var fix = WindowGuard.FitToScreen(window, applyDefault);
            if (fix == WindowGuard.PositionFix.None) return fix;
            string what = fix == WindowGuard.PositionFix.Reset ? "is on no connected monitor, shown at the default place" : "was partly outside the screen, shown inside";
            WriteLog($"[WINDOW] Saved {name} window position {what}: now {window.Left:0.#},{window.Top:0.#}; saved position kept");
            return fix;
        }

        private void UpdateHeaderOverlayPosition()
        {
            if (_headerOverlay == null) return;
            var width = MainBorder.Width > 0 ? MainBorder.Width : (MainBorder.ActualWidth / Math.Max(0.1, UIScaleTransform.ScaleX));
            _headerOverlay.UpdateWidth(width);
            _headerOverlay.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            var overlayHeight = _headerOverlay.DesiredSize.Height;
            var borderTopLeft = MainBorder.TranslatePoint(new Point(0, 0), this);
            var headerMargin = 16.0;
            var left = Left + borderTopLeft.X - headerMargin;
            var top = Top + borderTopLeft.Y - overlayHeight + headerMargin - HeaderOverlayOffset;
            _headerOverlay.Left = left;
            _headerOverlay.Top = top;
        }

        private void ShowHeaderOverlay()
        {
            EnsureHeaderOverlay();
            UpdateHeaderOverlayPosition();
            if (_headerOverlay == null) return;
            if (_headerOverlayVisible) return;
            _headerOverlayVisible = true;
            _headerOverlay.IsHitTestVisible = true;
            var targetOp = isSplitOpacityEnabled ? backgroundOpacity : windowOpacity;
            _headerOverlay.AnimateOpacity(targetOp, HeaderOverlayFadeSeconds);
        }

        private void HideHeaderOverlay()
        {
            if (_headerOverlay == null) return;
            if (!_headerOverlayVisible) return;
            _headerOverlayVisible = false;
            _headerOverlay.IsHitTestVisible = false;
            _headerOverlay.AnimateOpacity(0, HeaderOverlayFadeSeconds);
        }

        public void NotifyOverlayHover(bool isHovering)
        {
            _overlayHover = isHovering;
            if (isHovering)
            {
                // cancel autohide while interacting with overlay
                StopIdleTimer();
                ExitIdleState();
            }
            else
            {
                StartOverlayHideTimer();
                if (_autoHideEnabled)
                {
                    StartIdleTimer();
                }
            }
        }

        private void OnStatusLevelChanged(HealthStatus newStatus)
        {
            _currentHealth = newStatus;
            EvaluateAutoHideState();
        }

        private void StartIdleTimer()
        {
            if (_idleTimer == null || _idleTimer.IsEnabled) return;
            _idleTimer.Start();
        }

        private void StopIdleTimer()
        {
            _idleTimer?.Stop();
            _autoHideQuietMs = 0;
        }

        private bool CanAutoHideNow()
        {
            if (_desktopLicenseDialog?.IsBrowserActivationPending == true || !_autoHideEnabled) return false;
            if (_currentHealth == HealthStatus.Error || _currentHealth == HealthStatus.Warning) return false;
            if (_overlayHover) return false;
            if (_mainBorderHovered) return false;
            if (!_startupComplete) return false;
            return true;
        }

        private void EvaluateAutoHideState()
        {
            if (!_autoHideEnabled)
            {
                StopIdleTimer();
                ExitIdleState();
                return;
            }

            if (!CanAutoHideNow())
            {
                _autoHideQuietMs = 0;
                if (_isIdle) ExitIdleState();
                return;
            }

            if (_isIdle) return;

            _autoHideQuietMs += AutoHideTickMs;
            if (_autoHideQuietMs >= IdleDelaySeconds * 1000)
            {
                _autoHideQuietMs = 0;
                EnterIdleState();
            }
        }

        private void EnterIdleState()
        {
            if (_isIdle) return;
            _isIdle = true;

            _autoHideQuietMs = 0;

            MainBorder.BeginAnimation(OpacityProperty, null);
            var idleOpacityAnim = new DoubleAnimation(MainBorder.Opacity, IdleOpacity, TimeSpan.FromSeconds(0.18));
            MainBorder.BeginAnimation(OpacityProperty, idleOpacityAnim);

            if (_uiMode == "full")
            {
                // collapse the collapsible section (animate similar to ApplyUIMode minimal)
                // Clear any existing animations first to avoid stuck animation state
                CollapsibleSection.BeginAnimation(OpacityProperty, null);
                CollapsibleSectionBgs.BeginAnimation(OpacityProperty, null);
                CollapsibleSection.BeginAnimation(HeightProperty, null);
                CollapsibleSectionBgs.BeginAnimation(HeightProperty, null);
                if (CollapsibleSection.Visibility == Visibility.Visible)
                {
                    CollapsibleSection.UpdateLayout();
                    var fadeOut = new DoubleAnimation(0, TimeSpan.FromSeconds(0.15));
                    var currentHeight = CollapsibleSection.ActualHeight;
                    CollapsibleSection.Height = currentHeight;
                    CollapsibleSection.Height = currentHeight;
                    var shrink = new DoubleAnimation(currentHeight, 0, TimeSpan.FromSeconds(0.2)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut } };
                    shrink.Completed += (s, ev) => 
                    { 
                        CollapsibleSection.BeginAnimation(HeightProperty, null);
                        CollapsibleSectionBgs.BeginAnimation(HeightProperty, null);
                        CollapsibleSection.Visibility = Visibility.Collapsed; 
                        CollapsibleSection.Height = double.NaN; if (CollapsibleSectionBgs != null) CollapsibleSectionBgs.Height = double.NaN;
                        CollapsibleSection.Height = double.NaN; if (CollapsibleSectionBgs != null) CollapsibleSectionBgs.Height = double.NaN;
                    };
                    CollapsibleSection.BeginAnimation(OpacityProperty, fadeOut);
                    CollapsibleSectionBgs.BeginAnimation(OpacityProperty, fadeOut);
                    CollapsibleSection.BeginAnimation(HeightProperty, shrink);
                    CollapsibleSectionBgs.BeginAnimation(HeightProperty, shrink);
                }
            }
            else
            {
                // Keep minimal mode collapsed
                CollapsibleSection.BeginAnimation(OpacityProperty, null);
                CollapsibleSectionBgs.BeginAnimation(OpacityProperty, null);
                CollapsibleSection.BeginAnimation(HeightProperty, null);
                CollapsibleSectionBgs.BeginAnimation(HeightProperty, null);
                CollapsibleSection.Visibility = Visibility.Collapsed;
                CollapsibleSection.Opacity = 0;
            }
        }

        private void ExitIdleState()
        {
            if (!_isIdle) return;
            _isIdle = false;

            _autoHideQuietMs = 0;

            var currentOpacity = MainBorder.Opacity;
            MainBorder.BeginAnimation(OpacityProperty, null);
            var restoreOpacityAnim = new DoubleAnimation(currentOpacity, 1.0, TimeSpan.FromSeconds(0.18));
            restoreOpacityAnim.Completed += (s, ev) => ApplyDualLayerOpacity();
            MainBorder.BeginAnimation(OpacityProperty, restoreOpacityAnim);

            if (_uiMode == "full")
            {
                // restore collapsible section
                CollapsibleSection.BeginAnimation(OpacityProperty, null);
                CollapsibleSectionBgs.BeginAnimation(OpacityProperty, null);
                CollapsibleSection.BeginAnimation(HeightProperty, null);
                CollapsibleSectionBgs.BeginAnimation(HeightProperty, null);
                CollapsibleSection.Visibility = Visibility.Visible;
                CollapsibleSection.Height = double.NaN; if (CollapsibleSectionBgs != null) CollapsibleSectionBgs.Height = double.NaN;
                CollapsibleSection.Height = double.NaN; if (CollapsibleSectionBgs != null) CollapsibleSectionBgs.Height = double.NaN;
                CollapsibleSection.UpdateLayout();
                var targetHeight = CollapsibleSection.ActualHeight;
                CollapsibleSection.Height = 0;
                CollapsibleSection.Height = 0;
                CollapsibleSection.Opacity = 0;
                var fadeIn = new DoubleAnimation(1, TimeSpan.FromSeconds(0.18)) { BeginTime = TimeSpan.FromSeconds(0.05) };
                var grow = new DoubleAnimation(0, targetHeight, TimeSpan.FromSeconds(0.2)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut } };
                grow.Completed += (s, ev) => { CollapsibleSection.BeginAnimation(HeightProperty, null);
 CollapsibleSectionBgs?.BeginAnimation(HeightProperty, null); CollapsibleSection.Height = double.NaN; if (CollapsibleSectionBgs != null) CollapsibleSectionBgs.Height = double.NaN;
 CollapsibleSection.Height = double.NaN; if (CollapsibleSectionBgs != null) CollapsibleSectionBgs.Height = double.NaN; };
                CollapsibleSection.BeginAnimation(OpacityProperty, fadeIn);
                CollapsibleSectionBgs?.BeginAnimation(OpacityProperty, fadeIn);
                CollapsibleSection.BeginAnimation(HeightProperty, grow);
                CollapsibleSectionBgs?.BeginAnimation(HeightProperty, grow);
            }
            else
            {
                // Keep minimal mode collapsed
                CollapsibleSection.BeginAnimation(OpacityProperty, null);
                CollapsibleSectionBgs?.BeginAnimation(OpacityProperty, null);
                CollapsibleSection.BeginAnimation(HeightProperty, null);
                CollapsibleSectionBgs?.BeginAnimation(HeightProperty, null);
                CollapsibleSection.Visibility = Visibility.Collapsed;
                CollapsibleSection.Opacity = 0;
            }
        }

        private void HeaderHover_Enter(object sender, MouseEventArgs e)
        {
            ShowHeaderOverlay();
        }

        private void MainBorder_MouseEnter(object sender, MouseEventArgs e)
        {
            _mainBorderHovered = true;
            // Cancel autohide idle when pointer enters
            ExitIdleState();
            StopIdleTimer();
            UpdateOverlayVisibility(e.GetPosition(MainBorder));
        }

        private void MainBorder_MouseMove(object sender, MouseEventArgs e)
        {
            UpdateOverlayVisibility(e.GetPosition(MainBorder));
        }

        private async Task ValidateLicenseOnStartupAsync()
        {
            try
            {
                await LicenseManager.Instance.ValidateLicenseAsync(GetCurrentVersion());
                SaveState();

                Dispatcher.Invoke(() =>
                {
                    _settingsWindow?.UpdateLicenseUI();
                    _settingsWindow?.UpdateCloudTab();
                });

                // The cloud never overwrites local settings at startup. Upload only when the
                // settings differ from what the cloud last got (first launch: nothing recorded yet).
                if (CloudSyncEnabled && LicenseManager.Instance.HasFeature("cloud_sync"))
                {
                    await Dispatcher.InvokeAsync(() => UploadCloudSyncIfChangedAsync()).Task.Unwrap();
                }
            }
            catch (Exception ex)
            {
                WriteLog($"Startup license validation failed: {ex.Message}");
            }
        }

        private void MainBorder_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            _mainBorderHovered = false;
            if (_overlayHover) return;
            StartOverlayHideTimer();
            if (_autoHideEnabled)
            {
                _autoHideQuietMs = 0;
                StartIdleTimer();
            }
        }

        private void MainBorder_MouseLeave(object sender, MouseEventArgs e)
        {
            _mainBorderHovered = false;
            if (_overlayHover) return;
            StartOverlayHideTimer();
            if (_autoHideEnabled)
            {
                _autoHideQuietMs = 0;
                StartIdleTimer();
            }
        }

        private void UpdateOverlayVisibility(Point position)
        {
            bool inHeaderZone = position.Y >= 0 && position.Y <= HeaderHoverZoneHeight;
            if (inHeaderZone)
            {
                if (!_headerOverlayVisible)
                {
                    ShowHeaderOverlay();
                }
            }
            else if (!_overlayHover)
            {
                StartOverlayHideTimer();
            }
        }

        private bool IsPointerInHoverZone()
        {
            if (!MainBorder.IsMouseOver) return false;
            var position = Mouse.GetPosition(MainBorder);
            return position.Y >= 0 && position.Y <= HeaderHoverZoneHeight;
        }

        private void StartOverlayHideTimer()
        {
            if (_overlayHideTimer == null) return;
            _overlayHideTimer.Stop();
            _overlayHideTimer.Start();
        }

        // Ensure autohide state consistency when applying UI mode
        private void EnsureAutohideConsistency()
        {
            if (_autoHideEnabled)
            {
                // If current status allows hiding, start idle timer; otherwise ensure exit idle
                if ((_currentHealth == HealthStatus.Healthy || _currentHealth == HealthStatus.Neutral) && !_overlayHover && !_mainBorderHovered)
                {
                    _autoHideQuietMs = 0;
                    StartIdleTimer();
                }
                else
                {
                    StopIdleTimer();
                    ExitIdleState();
                }
            }
            else
            {
                // Not autohide -> ensure no idle state remains
                StopIdleTimer();
                ExitIdleState();
            }
        }

        // --- Cloud Sync ---

        /// <summary>
        /// "Sync now": runs when cloud sync is switched on and from the Sync now button. This and
        /// "Download from cloud" are the only paths that let the cloud overwrite local settings.
        /// Downloads the cloud copy if one exists, otherwise uploads the local settings.
        /// </summary>
        public async Task SyncNowAsync()
        {
            if (!CloudSyncEnabled) return;
            if (LicenseManager.Instance.Status != "active" || !LicenseManager.Instance.HasFeature("cloud_sync")) return;

            try
            {
                var response = await SyncService.GetStatusAsync(GetCurrentVersion());
                if (response != null && response.Success && response.Sync != null)
                {
                    if (response.Sync.Exists)
                    {
                        var settingsResp = await SyncService.GetSettingsAsync(GetCurrentVersion());
                        if (settingsResp?.Settings != null)
                        {
                            ApplyCloudSyncSettings(settingsResp.Settings);
                            CloudSyncRevision = settingsResp.Sync?.Revision;
                            if (DateTime.TryParse(settingsResp.Sync?.UpdatedAt, out var dt))
                                CloudSyncUpdatedAt = dt;
                            CloudSyncStatus = "Available";
                            MarkCloudSyncInSync();
                            SaveState();
                            WriteLog("Cloud sync: sync now downloaded settings.");
                        }
                    }
                    else
                    {
                        await UploadCloudSyncAsync(true);
                    }
                }
            }
            catch (Exception ex)
            {
                WriteLog($"Cloud sync now error: {ex.Message}");
                CloudSyncStatus = "Cloud unavailable";
                SaveState();
            }
        }

        private void ApplyCloudSyncSettings(Dictionary<string, JsonElement> cloudSettings)
        {
            var currentState = GetCurrentAppState();
            foreach (var prop in typeof(AppState).GetProperties())
            {
                if (Attribute.IsDefined(prop, typeof(CloudSyncIgnoreAttribute))) continue;

                var key = cloudSettings.Keys.FirstOrDefault(k => k.Equals(prop.Name, StringComparison.OrdinalIgnoreCase));
                if (key != null)
                {
                    try
                    {
                        var jsonElement = cloudSettings[key];
                        var value = JsonSerializer.Deserialize(jsonElement.GetRawText(), prop.PropertyType, StateJsonOptions);
                        prop.SetValue(currentState, value);
                    }
                    catch (Exception ex)
                    {
                        WriteLog($"[ERROR] Failed to deserialize cloud property {prop.Name}: {ex.Message}");
                    }
                }
            }

            ApplyAppState(currentState);

            ApplyLocalization();
            ApplyLanguageSelection();
            ApplyUIMode(false);
            ApplyScale();
            ApplyAppearance();
            ApplyDualLayerOpacity();
            UpdateSpeedWarningText();

            if (_settingsWindow != null && _settingsWindow.IsLoaded)
            {
                // Update UI without triggering saves
                _settingsWindow.SyncFromCloud(); 
            }

            SaveState();
        }

        public void ScheduleCloudSyncUpload()
        {
            if (!CloudSyncEnabled) return;
            if (LicenseManager.Instance.Status != "active" || !LicenseManager.Instance.HasFeature("cloud_sync")) return;

            _cloudSyncDebounceTimer.Stop();
            _cloudSyncDebounceTimer.Start();
        }

        /// <summary>Cloud-synced part of the state (properties without [CloudSyncIgnore]).</summary>
        internal static Dictionary<string, object> BuildCloudSyncPayload(AppState state)
        {
            var settingsDict = new Dictionary<string, object>();
            foreach (var prop in typeof(AppState).GetProperties())
            {
                if (Attribute.IsDefined(prop, typeof(CloudSyncIgnoreAttribute))) continue;
                var val = prop.GetValue(state);
                if (val != null) settingsDict[prop.Name] = val;
            }
            return settingsDict;
        }

        /// <summary>
        /// Order-independent fingerprint of the synced settings, used to upload only real changes
        /// (changing a value and changing it back is no change).
        /// </summary>
        internal static string ComputeCloudSyncHash(IReadOnlyDictionary<string, object> payload)
        {
            var canonical = new SortedDictionary<string, object?>(StringComparer.Ordinal);
            foreach (var (key, value) in payload)
            {
                canonical[key] = value is IDictionary<string, string> map
                    ? new SortedDictionary<string, string>(map, StringComparer.Ordinal)
                    : value;
            }
            var json = JsonSerializer.Serialize(canonical, StateJsonOptions);
            var bytes = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(json));
            return Convert.ToHexString(bytes);
        }

        private string GetCurrentCloudSyncHash() => ComputeCloudSyncHash(BuildCloudSyncPayload(GetCurrentAppState()));

        // Local settings now equal the cloud copy: nothing to upload until something changes.
        private void MarkCloudSyncInSync() => _cloudSyncUploadedHash = GetCurrentCloudSyncHash();

        private bool CanUseCloudSync() =>
            CloudSyncEnabled && LicenseManager.Instance.Status == "active" && LicenseManager.Instance.HasFeature("cloud_sync");

        /// <summary>
        /// Uploads only when the synced settings differ from what the cloud last got.
        /// No request is sent when nothing changed.
        /// </summary>
        public async Task UploadCloudSyncIfChangedAsync()
        {
            if (!CanUseCloudSync()) return;
            if (GetCurrentCloudSyncHash() == _cloudSyncUploadedHash) return;
            await UploadCloudSyncAsync(false);
        }

        public async Task UploadCloudSyncAsync(bool force = false)
        {
            try
            {
                LastCloudSyncAttempt = DateTime.Now;
                var settingsDict = BuildCloudSyncPayload(GetCurrentAppState());
                var hash = ComputeCloudSyncHash(settingsDict);

                var resp = await SyncService.SaveSettingsAsync(GetCurrentVersion(), force ? null : CloudSyncRevision, settingsDict);

                if (resp != null && resp.Success)
                {
                    CloudSyncRevision = resp.Sync?.Revision;
                    if (DateTime.TryParse(resp.Sync?.UpdatedAt, out var dt))
                        CloudSyncUpdatedAt = dt;
                    CloudSyncStatus = "Available";
                    _cloudSyncUploadedHash = hash;
                    SaveState();
                    if (_settingsWindow != null && _settingsWindow.IsLoaded) _settingsWindow.UpdateCloudTab();
                    WriteLog("Cloud sync: uploaded successfully.");
                }
                else if (resp != null && resp.Error == "sync_conflict")
                {
                    CloudSyncStatus = "Conflict";
                    SaveState();
                    if (_settingsWindow != null && _settingsWindow.IsLoaded) _settingsWindow.UpdateCloudTab();
                    
                    var dialog = new CloudSyncConflictDialog();
                    dialog.ShowDialog();
                    
                    if (dialog.Result == CloudSyncConflictDialog.ConflictResult.Download)
                    {
                        await DownloadCloudSyncAsync();
                    }
                    else if (dialog.Result == CloudSyncConflictDialog.ConflictResult.Overwrite)
                    {
                        CloudSyncRevision = resp.ServerRevision;
                        await UploadCloudSyncAsync(false);
                    }
                }
            }
            catch (Exception ex)
            {
                CloudSyncStatus = "Cloud unavailable";
                SaveState();
                if (_settingsWindow != null && _settingsWindow.IsLoaded) _settingsWindow.UpdateCloudTab();
                WriteLog($"Cloud sync upload error: {ex.Message}");
            }
        }

        public async Task DownloadCloudSyncAsync()
        {
            try
            {
                LastCloudSyncAttempt = DateTime.Now;
                var resp = await SyncService.GetSettingsAsync(GetCurrentVersion());
                
                if (resp != null && resp.Success && resp.Settings != null)
                {
                    ApplyCloudSyncSettings(resp.Settings);
                    CloudSyncRevision = resp.Sync?.Revision;
                    if (DateTime.TryParse(resp.Sync?.UpdatedAt, out var dt))
                        CloudSyncUpdatedAt = dt;
                    CloudSyncStatus = "Available";
                    MarkCloudSyncInSync();
                    SaveState();
                    if (_settingsWindow != null && _settingsWindow.IsLoaded) _settingsWindow.UpdateCloudTab();
                    WriteLog("Cloud sync: manually downloaded settings.");
                }
                else if (resp != null && resp.Success && (resp.Sync == null || !resp.Sync.Exists))
                {
                    CloudSyncStatus = "No cloud backup found";
                    SaveState();
                    if (_settingsWindow != null && _settingsWindow.IsLoaded) _settingsWindow.UpdateCloudTab();
                }
            }
            catch (Exception ex)
            {
                CloudSyncStatus = "Cloud unavailable";
                SaveState();
                if (_settingsWindow != null && _settingsWindow.IsLoaded) _settingsWindow.UpdateCloudTab();
                WriteLog($"Cloud sync download error: {ex.Message}");
            }
        }

        public async Task DeleteCloudSyncAsync()
        {
            try
            {
                LastCloudSyncAttempt = DateTime.Now;
                var resp = await SyncService.DeleteSettingsAsync(GetCurrentVersion());
                
                if (resp != null && resp.Success)
                {
                    CloudSyncRevision = null;
                    CloudSyncUpdatedAt = null;
                    CloudSyncEnabled = false;
                    CloudSyncStatus = "Not available";
                    SaveState();
                    if (_settingsWindow != null && _settingsWindow.IsLoaded) _settingsWindow.UpdateCloudTab();
                    WriteLog("Cloud sync: cloud backup deleted.");
                }
            }
            catch (Exception ex)
            {
                CloudSyncStatus = "Cloud unavailable";
                SaveState();
                if (_settingsWindow != null && _settingsWindow.IsLoaded) _settingsWindow.UpdateCloudTab();
                WriteLog($"Cloud sync delete error: {ex.Message}");
            }
        }

        public void SetCloudSyncEnabled(bool enabled)
        {
            CloudSyncEnabled = enabled;
            SaveState();
            if (enabled)
            {
                _ = SyncNowAsync();
            }
        }


    }
}

