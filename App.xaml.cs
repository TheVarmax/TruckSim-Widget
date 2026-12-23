using System.Configuration;
using System.Data;
using System.Windows;

using System.Threading;
using ETSOverlay;

namespace TruckSim_Widget
{
    /// <summary>
    /// Interaction logic for App.xaml
    /// </summary>
    public partial class App : Application
    {
        // No "Global\" prefix: both names live in the user's own session.
        // A development test instance (DevInstance) gets its own names and runs beside the installed widget.
        private static readonly string MutexName = "TruckSim_Widget_SingleInstance_Mutex" + DevInstance.InstanceSuffix;
        private static readonly string RestoreEventName = "TruckSim_Widget_RestoreInstance_Event" + DevInstance.InstanceSuffix;

        private static Mutex? _mutex;
        private static EventWaitHandle? _restoreEvent;
        private static readonly string ActivationEventName = "TruckSim_Widget_ActivationIntent" + DevInstance.InstanceSuffix;
        private static EventWaitHandle? _activationEvent;
        private static DesktopActivationRequest? _queuedActivation;
        private CancellationTokenSource? _checkoutRelayStop;
        internal static DesktopActivationRequest? TakeQueuedDesktopActivation() => Interlocked.Exchange(ref _queuedActivation, null);
        private static void RememberDesktopActivation(DesktopActivationRequest request)
        {
            // At most one startup intent. A verified checkout click takes precedence over a simultaneous
            // legacy generic link; a second click never substitutes its selector mid-attempt.
            while (true)
            {
                var old = Volatile.Read(ref _queuedActivation);
                if (old?.Checkout != null || (old != null && request.Checkout == null)) return;
                if (ReferenceEquals(Interlocked.CompareExchange(ref _queuedActivation, request, old), old)) return;
            }
        }
        private static Thread? _restoreListener;
        private static volatile bool _exiting;

        protected override void OnStartup(StartupEventArgs e)
        {
            // The launch reason is known before any WPF window is created or shown.
            bool activationConfigured = DesktopActivationPin.Current != null;
            var request = DesktopActivationIntent.Parse(e.Args);
            var route = DesktopActivationIntent.Route(e.Args, activationConfigured, isPrimary: true);
            if (route == DesktopActivationProcessRoute.Ignore)
            {
                Shutdown(0);
                return;
            }

            LaunchContext.Initialize(e.Args);

            _mutex = new Mutex(true, MutexName, out bool createdNew);

            if (!createdNew)
            {
                // Another instance is already running. A start from the shortcut brings its widget
                // back; a repeated autostart ends quietly.
                if (DesktopActivationIntent.Route(e.Args, activationConfigured, isPrimary: false) ==
                    DesktopActivationProcessRoute.SignalExisting)
                {
                    if (request?.Checkout is { } checkout)
                        _ = CheckoutActivationRelay.SendAsync(CheckoutActivationRelay.Name, checkout, CancellationToken.None)
                            .GetAwaiter().GetResult();
                    else SignalActivationIntent();
                }
                else if (LaunchContext.Current != LaunchReason.Autostart)
                {
                    SignalRunningInstance();
                }
                _mutex?.Dispose();
                _mutex = null;
                Environment.Exit(0);
                return;
            }

            if (route == DesktopActivationProcessRoute.QueueHere && request != null) RememberDesktopActivation(request);
            if (activationConfigured)
            {
                _checkoutRelayStop = new CancellationTokenSource();
                _ = CheckoutActivationRelay.ReceiveAsync(CheckoutActivationRelay.Name, selection =>
                {
                    RememberDesktopActivation(new DesktopActivationRequest(selection));
                    PublishQueuedActivation();
                }, _checkoutRelayStop.Token);
            }
            StartRestoreListener();
            SessionEnding += App_SessionEnding;
            base.OnStartup(e);
        }

        private static void SignalRunningInstance()
        {
            try
            {
                if (EventWaitHandle.TryOpenExisting(RestoreEventName, out var handle))
                {
                    using (handle) handle.Set();
                }
            }
            catch { }
        }

        private static void SignalActivationIntent()
        {
            // A second invocation can race initial startup; the signal carries intent only, never a string.
            for (int i = 0; i < 10; i++)
            {
                try
                {
                    if (EventWaitHandle.TryOpenExisting(ActivationEventName, out var handle))
                    {
                        using (handle) handle.Set();
                        return;
                    }
                }
                catch { return; }
                Thread.Sleep(50);
            }
        }

        private void StartRestoreListener()
        {
            try
            {
                _restoreEvent = new EventWaitHandle(false, EventResetMode.AutoReset, RestoreEventName);
                if (DesktopActivationPin.Current != null)
                    _activationEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ActivationEventName);
                WaitHandle[] signals = _activationEvent == null ? [_restoreEvent] : [_restoreEvent, _activationEvent];
                _restoreListener = new Thread(() =>
                {
                    while (!_exiting)
                    {
                        try
                        {
                            int received = WaitHandle.WaitAny(signals);
                            if (_exiting) break;
                            if (received == 1) RememberDesktopActivation(DesktopActivationRequest.General);
                            Dispatcher.BeginInvoke(new Action(() =>
                            {
                                if (MainWindow is ETSOverlay.MainWindow mw)
                                {
                                    if (received == 0) mw.RestoreFromTray("started again");
                                    else if (mw.IsLoaded && TakeQueuedDesktopActivation() is { } request)
                                        _ = mw.HandleDesktopActivationIntentAsync(request);
                                }
                            }));
                        }
                        catch
                        {
                            break;
                        }
                    }
                })
                {
                    IsBackground = true,
                    Name = "RestoreInstanceListener"
                };
                _restoreListener.Start();
            }
            catch { }
        }

        private void PublishQueuedActivation()
        {
            if (_exiting || Dispatcher.HasShutdownStarted) return;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (MainWindow is ETSOverlay.MainWindow { IsLoaded: true } mw &&
                    TakeQueuedDesktopActivation() is { } request)
                    _ = mw.HandleDesktopActivationIntentAsync(request);
            }));
        }

        private void App_SessionEnding(object sender, SessionEndingCancelEventArgs e)
        {
            try
            {
                if (MainWindow is ETSOverlay.MainWindow mw)
                {
                    mw.HandleSessionEnding();
                }
            }
            catch { }
        }

        protected override void OnExit(ExitEventArgs e)
        {
            _exiting = true;
            _checkoutRelayStop?.Cancel();
            _checkoutRelayStop?.Dispose();
            try
            {
                _restoreEvent?.Set();
                _restoreEvent?.Dispose();
            }
            catch { }
            _restoreEvent = null;
            _activationEvent?.Dispose();
            _activationEvent = null;

            try
            {
                _mutex?.ReleaseMutex();
            }
            catch { }
            try
            {
                _mutex?.Dispose();
            }
            catch { }
            _mutex = null;

            base.OnExit(e);
        }
    }
}
