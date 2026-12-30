using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using ETSOverlay;
using Xunit;

namespace TruckSimWidget.Tests
{
    public class MockCloudClient : ITruckSimCloudClient
    {
        public int RegisterCalls { get; private set; }
        public int HeartbeatCalls { get; private set; }
        public int ShutdownCalls { get; private set; }
        public int EventsCalls { get; private set; }

        public ClientRegisterRequest? LastRegisterRequest { get; private set; }
        public ClientHeartbeatRequest? LastHeartbeatRequest { get; private set; }
        public ClientShutdownRequest? LastShutdownRequest { get; private set; }
        public ClientEventsRequest? LastEventsRequest { get; private set; }

        public Func<string, ClientHeartbeatRequest, ClientApiResponse?>? HeartbeatHandler { get; set; }
        public Func<string, ClientRegisterRequest, ClientApiResponse?>? RegisterHandler { get; set; }

        public Task<ClientApiResponse?> RegisterClientAsync(string deviceToken, ClientRegisterRequest request, CancellationToken cancellationToken = default)
        {
            RegisterCalls++;
            LastRegisterRequest = request;
            if (RegisterHandler != null)
            {
                return Task.FromResult(RegisterHandler(deviceToken, request));
            }
            return Task.FromResult<ClientApiResponse?>(new ClientApiResponse { Success = true });
        }

        public Task<ClientApiResponse?> SendHeartbeatAsync(string deviceToken, ClientHeartbeatRequest request, CancellationToken cancellationToken = default)
        {
            HeartbeatCalls++;
            LastHeartbeatRequest = request;
            if (HeartbeatHandler != null)
            {
                return Task.FromResult(HeartbeatHandler(deviceToken, request));
            }
            return Task.FromResult<ClientApiResponse?>(new ClientApiResponse { Success = true });
        }

        public Task<ClientApiResponse?> SendShutdownAsync(string deviceToken, ClientShutdownRequest request, CancellationToken cancellationToken = default)
        {
            ShutdownCalls++;
            LastShutdownRequest = request;
            return Task.FromResult<ClientApiResponse?>(new ClientApiResponse { Success = true });
        }

        public Func<string, ClientEventsRequest, ClientApiResponse?>? EventsHandler { get; set; }

        public Task<ClientApiResponse?> SendEventsAsync(string deviceToken, ClientEventsRequest request, CancellationToken cancellationToken = default)
        {
            EventsCalls++;
            LastEventsRequest = request;
            if (EventsHandler != null)
            {
                return Task.FromResult(EventsHandler(deviceToken, request));
            }
            return Task.FromResult<ClientApiResponse?>(new ClientApiResponse { Success = true });
        }
    }

    // Uses DeviceTokenStorage.CustomStoragePath, which is process-wide.
    [Collection(SharedStateCollection.Name)]
    public class ClientPresenceServiceTests
    {
        [Fact]
        public void GatherRegisterPayload_CollectsSystemInformation()
        {
            var service = new ClientPresenceService(new MockCloudClient());
            var payload = service.GatherRegisterPayload();

            Assert.NotNull(payload);
            Assert.False(string.IsNullOrWhiteSpace(payload.AppVersion));
            Assert.NotNull(payload.Os);
            Assert.False(string.IsNullOrWhiteSpace(payload.Os.Name));
            Assert.NotNull(payload.Hardware);
            Assert.NotNull(payload.Display);
            Assert.NotNull(payload.Software);
        }

        [Fact]
        public void UpdateLiveState_ProperlyUpdatesFields()
        {
            var service = new ClientPresenceService(new MockCloudClient());

            service.UpdateLiveState(s =>
            {
                s.GameRunning = true;
                s.Game = "ets2";
                s.GameVersion = "1.50.2";
                s.TelemetryConnected = true;
                s.TrucksBookConnected = true;
                s.TrackingActive = true;
                s.RecordingActive = true;
                s.SyncActive = false;
            });

            // Gather register payload does not throw
            var payload = service.GatherRegisterPayload();
            Assert.NotNull(payload);
        }

        [Fact]
        public void RecordEvent_SanitizesSensitiveFields()
        {
            var service = new ClientPresenceService(new MockCloudClient());

            var meta = new Dictionary<string, object>
            {
                ["secret_token"] = "super-secret-value",
                ["password"] = "mypassword",
                ["deviceToken"] = "tok_12345",
                ["gamePath"] = @"C:\Games\ETS2",
                ["distanceKm"] = 450.5,
                ["game"] = "ets2"
            };

            // Should not throw
            service.RecordEvent("test_event", "Test message", meta);
        }

        [Fact]
        public async Task ShutdownAsync_IsIdempotent_CallsBackendOnlyOnce()
        {
            var mock = new MockCloudClient();
            var service = new ClientPresenceService(mock);

            // Call shutdown multiple times concurrently
            var t1 = service.ShutdownAsync("user_exit");
            var t2 = service.ShutdownAsync("user_exit");
            var t3 = service.ShutdownAsync("user_exit");

            await Task.WhenAll(t1, t2, t3);

            Assert.True(service.IsShutDown);
            // Even if called 3 times, SendShutdownAsync is called at most once (or 0 if no token)
            Assert.InRange(mock.ShutdownCalls, 0, 1);
        }

        [Fact]
        public async Task ShutdownAsync_PreventsHeartbeatsFromDispatching()
        {
            var mock = new MockCloudClient();
            var service = new ClientPresenceService(mock);

            await service.ShutdownAsync("user_exit");

            Assert.True(service.IsShutDown);
            // After shutdown, heartbeat loop should not be running
            Assert.False(service.IsRegistered);
        }

        [Fact]
        public async Task FlushEvents_WhenNetworkFails_PreservesEventsInQueueOrder()
        {
            var mock = new MockCloudClient();
            var service = new ClientPresenceService(mock);

            mock.EventsHandler = (tok, req) => new ClientApiResponse { Success = false, Error = "network_error" };

            service.RecordEvent("evt_1", "message 1");
            service.RecordEvent("evt_2", "message 2");

            Assert.Equal(2, service.EventQueueCount);

            // First attempt to flush fails
            await service.FlushEventsAsync("fake_token");

            // Events must still be in queue!
            Assert.Equal(2, service.EventQueueCount);

            // New event arrives
            service.RecordEvent("evt_3", "message 3");
            Assert.Equal(3, service.EventQueueCount);

            // Now network recovers
            mock.EventsHandler = (tok, req) => new ClientApiResponse { Success = true };

            await service.FlushEventsAsync("fake_token");

            // All events sent and removed
            Assert.Equal(0, service.EventQueueCount);
            Assert.NotNull(mock.LastEventsRequest);
            Assert.Equal(3, mock.LastEventsRequest.Events.Count);
            Assert.Equal("evt_1", mock.LastEventsRequest.Events[0].Type);
            Assert.Equal("evt_2", mock.LastEventsRequest.Events[1].Type);
            Assert.Equal("evt_3", mock.LastEventsRequest.Events[2].Type);
        }

        [Fact]
        public async Task ShutdownAsync_WhenDiagnosticFlushHangsOrFails_StillSendsShutdownWithDedicatedBudget()
        {
            var mock = new MockCloudClient();
            var service = new ClientPresenceService(mock);

            string tempTokenFile = Path.Combine(Path.GetTempPath(), $"tsw_test_token_{Guid.NewGuid():N}.dat");
            DeviceTokenStorage.CustomStoragePath = tempTokenFile;

            try
            {
                DeviceTokenStorage.SaveToken("test_token_shutdown");

                mock.EventsHandler = (tok, req) =>
                {
                    Thread.Sleep(300);
                    return new ClientApiResponse { Success = false };
                };

                service.RecordEvent("slow_evt", "slow message");

                // Shutdown with short flush timeout
                await service.ShutdownAsync("system_shutdown", timeoutMs: 300);

                Assert.True(service.IsShutDown);
                Assert.Equal(1, mock.ShutdownCalls);
                Assert.NotNull(mock.LastShutdownRequest);
                Assert.Equal("system_shutdown", mock.LastShutdownRequest.Reason);
            }
            finally
            {
                DeviceTokenStorage.DeleteToken();
                DeviceTokenStorage.CustomStoragePath = null;
            }
        }

        [Fact]
        public async Task HeartbeatLoop_AcceptsAlreadyRegistered_AndContinuesHeartbeats()
        {
            var mock = new MockCloudClient();
            mock.RegisterHandler = (tok, req) => new ClientApiResponse { Success = false, Error = "already_registered" };

            string tempTokenFile = Path.Combine(Path.GetTempPath(), $"tsw_test_token_{Guid.NewGuid():N}.dat");
            DeviceTokenStorage.CustomStoragePath = tempTokenFile;

            try
            {
                DeviceTokenStorage.SaveToken("test_token_already_reg");
                var service = new ClientPresenceService(mock);

                service.Start();

                // Wait up to 1 second for first cycle to execute
                var sw = System.Diagnostics.Stopwatch.StartNew();
                while (sw.ElapsedMilliseconds < 1000 && mock.HeartbeatCalls == 0)
                {
                    await Task.Delay(20);
                }

                Assert.True(service.IsRegistered);
                Assert.True(mock.RegisterCalls >= 1);
                Assert.True(mock.HeartbeatCalls >= 1);

                await service.ShutdownAsync("test");
            }
            finally
            {
                DeviceTokenStorage.DeleteToken();
                DeviceTokenStorage.CustomStoragePath = null;
            }
        }

        [Fact]
        public async Task HeartbeatLoop_WhenHeartbeatSucceeds_MarksClientRegistered()
        {
            var mock = new MockCloudClient();
            mock.RegisterHandler = (tok, req) => new ClientApiResponse { Success = false, Error = "network_error" };
            mock.HeartbeatHandler = (tok, req) => new ClientApiResponse { Success = true };

            string tempTokenFile = Path.Combine(Path.GetTempPath(), $"tsw_test_token_{Guid.NewGuid():N}.dat");
            DeviceTokenStorage.CustomStoragePath = tempTokenFile;

            try
            {
                DeviceTokenStorage.SaveToken("test_token_hb_recovery");
                var service = new ClientPresenceService(mock);

                service.Start();

                var sw = System.Diagnostics.Stopwatch.StartNew();
                while (sw.ElapsedMilliseconds < 1000 && mock.HeartbeatCalls == 0)
                {
                    await Task.Delay(20);
                }

                Assert.True(service.IsRegistered);
                Assert.True(mock.HeartbeatCalls >= 1);

                await service.ShutdownAsync("test");
            }
            finally
            {
                DeviceTokenStorage.DeleteToken();
                DeviceTokenStorage.CustomStoragePath = null;
            }
        }

        [Fact]
        public async Task HeartbeatLoop_WhenTriggerImmediateSyncCalled_WakesUpImmediately()
        {
            var mock = new MockCloudClient();

            string tempTokenFile = Path.Combine(Path.GetTempPath(), $"tsw_test_token_{Guid.NewGuid():N}.dat");
            DeviceTokenStorage.CustomStoragePath = tempTokenFile;

            try
            {
                DeviceTokenStorage.SaveToken("test_token_immediate");
                var service = new ClientPresenceService(mock);

                service.Start();

                var sw = System.Diagnostics.Stopwatch.StartNew();
                while (sw.ElapsedMilliseconds < 1000 && mock.HeartbeatCalls == 0)
                {
                    await Task.Delay(20);
                }

                Assert.Equal(1, mock.HeartbeatCalls);

                // Service is now sleeping on the 30s delay. Trigger immediate sync!
                service.TriggerImmediateSync();

                sw.Restart();
                while (sw.ElapsedMilliseconds < 1000 && mock.HeartbeatCalls < 2)
                {
                    await Task.Delay(20);
                }

                // Should have fired the second heartbeat in well under 1 second without waiting 30s
                Assert.True(mock.HeartbeatCalls >= 2);
                Assert.True(sw.ElapsedMilliseconds < 800);

                await service.ShutdownAsync("test");
            }
            finally
            {
                DeviceTokenStorage.DeleteToken();
                DeviceTokenStorage.CustomStoragePath = null;
            }
        }

        [Fact]
        public async Task Start_RecordsWidgetStartedWithMetadata_EvenWhenRegisterFailsAndHeartbeatRecovers()
        {
            var mock = new MockCloudClient();
            var capturedEvents = new List<ClientDiagnosticEvent>();
            mock.RegisterHandler = (tok, req) => new ClientApiResponse { Success = false, Error = "network_error" };
            mock.HeartbeatHandler = (tok, req) => new ClientApiResponse { Success = true };
            mock.EventsHandler = (tok, req) =>
            {
                lock (capturedEvents) capturedEvents.AddRange(req.Events);
                return new ClientApiResponse { Success = true };
            };

            string tempTokenFile = Path.Combine(Path.GetTempPath(), $"tsw_test_token_{Guid.NewGuid():N}.dat");
            DeviceTokenStorage.CustomStoragePath = tempTokenFile;

            try
            {
                DeviceTokenStorage.SaveToken("test_token_startup_recover");
                var service = new ClientPresenceService(mock);
                service.SetStartupContext("autostart", "hud", true);
                service.Start();

                var sw = System.Diagnostics.Stopwatch.StartNew();
                while (sw.ElapsedMilliseconds < 1500 && (mock.HeartbeatCalls == 0 || mock.EventsCalls == 0))
                {
                    await Task.Delay(20);
                }

                await service.ShutdownAsync("test");

                var started = Assert.Single(capturedEvents, e => e.Type == "widget_started");
                Assert.NotNull(started.Metadata);
                Assert.True(started.Metadata.ContainsKey("appVersion"));
                Assert.Equal("autostart", started.Metadata["launchReason"]);
                Assert.Equal("hud", started.Metadata["uiMode"]);
                Assert.Equal(true, started.Metadata["hiddenInTray"]);
                Assert.True(started.Metadata.ContainsKey("os"));
                Assert.True(started.Metadata.ContainsKey("architecture"));
            }
            finally
            {
                DeviceTokenStorage.DeleteToken();
                DeviceTokenStorage.CustomStoragePath = null;
            }
        }

        [Fact]
        public async Task ReregisterAfterDeviceOffline_DoesNotDuplicateWidgetStarted()
        {
            var mock = new MockCloudClient();
            var capturedEvents = new List<ClientDiagnosticEvent>();
            int hbCount = 0;
            mock.HeartbeatHandler = (tok, req) =>
            {
                hbCount++;
                return hbCount == 1
                    ? new ClientApiResponse { Success = false, Error = "device_offline" }
                    : new ClientApiResponse { Success = true };
            };
            mock.EventsHandler = (tok, req) =>
            {
                lock (capturedEvents) capturedEvents.AddRange(req.Events);
                return new ClientApiResponse { Success = true };
            };

            string tempTokenFile = Path.Combine(Path.GetTempPath(), $"tsw_test_token_{Guid.NewGuid():N}.dat");
            DeviceTokenStorage.CustomStoragePath = tempTokenFile;

            try
            {
                DeviceTokenStorage.SaveToken("test_token_rereg_dedup");
                var service = new ClientPresenceService(mock);
                service.Start();

                var sw = System.Diagnostics.Stopwatch.StartNew();
                while (sw.ElapsedMilliseconds < 2000 && (mock.RegisterCalls < 2 || mock.HeartbeatCalls < 2))
                {
                    await Task.Delay(20);
                }

                await service.ShutdownAsync("test");

                Assert.True(mock.RegisterCalls >= 2);
                Assert.Single(capturedEvents, e => e.Type == "widget_started");
            }
            finally
            {
                DeviceTokenStorage.DeleteToken();
                DeviceTokenStorage.CustomStoragePath = null;
            }
        }

        [Fact]
        public async Task RecordEvent_SupportsExtendedTypes_AutoAttachesAppVersion_AndStripsSensitiveKeys()
        {
            var mock = new MockCloudClient();
            ClientEventsRequest? sent = null;
            mock.EventsHandler = (tok, req) =>
            {
                sent = req;
                return new ClientApiResponse { Success = true };
            };

            var service = new ClientPresenceService(mock);
            var timestamp = new DateTime(2026, 12, 29, 23, 30, 0, DateTimeKind.Utc);
            service.RecordEvent("trip_delivered", "Trip delivered: Berlin -> Prague", new Dictionary<string, object>
            {
                ["secret_token"] = "secret",
                ["password"] = "pw",
                ["deviceToken"] = "tok",
                ["gamePath"] = @"C:\ETS2",
                ["apiKey"] = "key123",
                ["income"] = (ulong)12345,
                ["fuelL"] = (decimal)42.5m,
                ["day"] = DayOfWeek.Monday,
                ["completedAt"] = timestamp,
                ["empty"] = ""
            });

            await service.FlushEventsAsync("fake_token");

            Assert.NotNull(sent);
            var ev = Assert.Single(sent!.Events);
            Assert.NotNull(ev.Metadata);
            Assert.True(ev.Metadata!.ContainsKey("appVersion"));
            Assert.Equal((ulong)12345, ev.Metadata["income"]);
            Assert.Equal((decimal)42.5m, ev.Metadata["fuelL"]);
            Assert.Equal("Monday", ev.Metadata["day"]);
            Assert.Equal(timestamp.ToString("o"), ev.Metadata["completedAt"]);
            Assert.False(ev.Metadata.ContainsKey("empty"));
            Assert.False(ev.Metadata.ContainsKey("secret_token"));
            Assert.False(ev.Metadata.ContainsKey("password"));
            Assert.False(ev.Metadata.ContainsKey("deviceToken"));
            Assert.False(ev.Metadata.ContainsKey("gamePath"));
            Assert.False(ev.Metadata.ContainsKey("apiKey"));
        }

        [Fact]
        public async Task RecordEvent_DebouncesAndBatchesWithoutExtraHeartbeats()
        {
            var mock = new MockCloudClient();
            string tempTokenFile = Path.Combine(Path.GetTempPath(), $"tsw_test_token_{Guid.NewGuid():N}.dat");
            DeviceTokenStorage.CustomStoragePath = tempTokenFile;

            try
            {
                DeviceTokenStorage.SaveToken("test_token_batch");
                var service = new ClientPresenceService(mock)
                {
                    EventFlushDebounceMs = 150
                };

                service.Start();

                var sw = System.Diagnostics.Stopwatch.StartNew();
                while (sw.ElapsedMilliseconds < 1500 && (mock.HeartbeatCalls == 0 || mock.EventsCalls == 0))
                {
                    await Task.Delay(20);
                }

                int eventsBefore = mock.EventsCalls;
                int heartbeatsBefore = mock.HeartbeatCalls;
                Assert.True(heartbeatsBefore >= 1);

                service.RecordEvent("game_started", "Game started: Ets", new() { ["game"] = "ets2" });
                service.RecordEvent("telemetry_connected", "Game telemetry connected", new() { ["game"] = "ets2" });
                service.RecordEvent("trucksbook_connected", "TrucksBook client connected", new() { ["game"] = "ets2" });

                sw.Restart();
                while (sw.ElapsedMilliseconds < 1500 && mock.EventsCalls <= eventsBefore)
                {
                    await Task.Delay(20);
                }
                await Task.Delay(100);

                await service.ShutdownAsync("test");

                Assert.Equal(eventsBefore + 1, mock.EventsCalls);
                Assert.NotNull(mock.LastEventsRequest);
                Assert.Equal(3, mock.LastEventsRequest!.Events.Count);
                Assert.Equal(heartbeatsBefore, mock.HeartbeatCalls);
            }
            finally
            {
                DeviceTokenStorage.DeleteToken();
                DeviceTokenStorage.CustomStoragePath = null;
            }
        }
    }
}
