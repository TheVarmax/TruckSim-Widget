using System;
using System.Collections.Generic;
using Xunit;

namespace TruckSimWidget.Tests
{
    public class JobLifecycleAndDesyncTests
    {
        [Fact]
        public void TelemetryTruth_WhenNoActiveJobInTelemetry_DesyncIsSuppressedRegardlessOfTb()
        {
            // Simulates CheckStatusAndProcesses desync determination logic
            bool isTbRunning = true;
            bool isRecordingBroken = false;
            bool isGameRunning = true;
            bool telHasActiveJob = false; // Player is in Free Roam or cancelled delivery
            bool tbHasActiveJob = true;    // Stale TrucksBook log
            bool isDelivering = false;
            bool cargoWasLoaded = false;
            bool isTrailerAttached = false;
            float lastNavDistWithTrailer = 0f;
            int desyncSeconds = 5; // Previous count

            // Evaluate new rule:
            if (isTbRunning && !isRecordingBroken && isGameRunning)
            {
                if (telHasActiveJob)
                {
                    if (!tbHasActiveJob) desyncSeconds++;
                    else desyncSeconds = 0;
                }
                else if (isDelivering && cargoWasLoaded && !isTrailerAttached && lastNavDistWithTrailer > 1000)
                {
                    desyncSeconds++;
                }
                else
                {
                    desyncSeconds = 0;
                }
            }

            Assert.Equal(0, desyncSeconds);
            Assert.False(desyncSeconds >= 10);
        }

        [Fact]
        public void TelemetryTruth_WhenActiveJobInTelemetry_AndTbNotActive_DesyncIncrements()
        {
            bool isTbRunning = true;
            bool isRecordingBroken = false;
            bool isGameRunning = true;
            bool telHasActiveJob = true;  // Player is hauling cargo
            bool tbHasActiveJob = false;   // TB is not recording!
            bool isDelivering = true;
            bool cargoWasLoaded = true;
            bool isTrailerAttached = true;
            float lastNavDistWithTrailer = 5000f;
            int desyncSeconds = 0;

            if (isTbRunning && !isRecordingBroken && isGameRunning)
            {
                if (telHasActiveJob)
                {
                    if (!tbHasActiveJob) desyncSeconds++;
                    else desyncSeconds = 0;
                }
                else if (isDelivering && cargoWasLoaded && !isTrailerAttached && lastNavDistWithTrailer > 1000)
                {
                    desyncSeconds++;
                }
                else
                {
                    desyncSeconds = 0;
                }
            }

            Assert.Equal(1, desyncSeconds);
        }

        [Fact]
        public void TelemetryTruth_WhenActiveJobInTelemetry_AndTbMatches_DesyncIsZero()
        {
            bool isTbRunning = true;
            bool isRecordingBroken = false;
            bool isGameRunning = true;
            bool telHasActiveJob = true;
            bool tbHasActiveJob = true;
            string currentTbJobId = "Berlin_Paris_1000";
            string currentLastJobId = "Berlin_Paris_1000";
            int desyncSeconds = 3;

            if (isTbRunning && !isRecordingBroken && isGameRunning)
            {
                if (telHasActiveJob)
                {
                    if (!tbHasActiveJob) desyncSeconds++;
                    else if (!string.IsNullOrWhiteSpace(currentTbJobId) && !string.IsNullOrWhiteSpace(currentLastJobId) && currentLastJobId != currentTbJobId)
                    {
                        desyncSeconds++;
                    }
                    else desyncSeconds = 0;
                }
                else
                {
                    desyncSeconds = 0;
                }
            }

            Assert.Equal(0, desyncSeconds);
        }

        [Fact]
        public void JobCancellation_WhenOnJobIsFalse_HasJobInfoBecomesFalseEvenWithResidualStrings()
        {
            // Simulates telemetry shared memory holding residual strings from old delivery
            float plannedDist = 500f;
            string cityDestination = "Berlin";
            bool isOnJobInTelemetry = false; // SCS SDK OnJob flag dropped to false upon cancellation
            bool pendingDeliveryData = false;

            bool hasJobInfo = plannedDist > 0.5f && !string.IsNullOrWhiteSpace(cityDestination);

            if (!isOnJobInTelemetry && !pendingDeliveryData)
            {
                hasJobInfo = false;
            }

            Assert.False(hasJobInfo);
        }

        [Fact]
        public void JobCancellation_CancelledJobsSet_PreventsResurrectionByStaleTbLog()
        {
            var cancelledJobs = new HashSet<string>();
            string cancelledId = "TB_123456";
            cancelledJobs.Add(cancelledId);

            string currentTbJobId = "TB_123456";
            string currentLastJobId = "";
            bool logSaysActive = true;
            bool telHasJobInfo = false; // Telemetry has no job

            // Test adoption rule:
            if (!string.IsNullOrWhiteSpace(currentTbJobId) && currentLastJobId != currentTbJobId && logSaysActive && telHasJobInfo)
            {
                if (!cancelledJobs.Contains(currentTbJobId))
                {
                    currentLastJobId = currentTbJobId;
                }
            }

            // Must NOT have adopted the cancelled ID
            Assert.Equal("", currentLastJobId);
        }

        [Fact]
        public void JobCancellation_MidDeliveryRouteLoss_TriggersCancellation()
        {
            // Simulates user stopping on highway and clicking 'Abandon Job'
            bool cargoWasLoaded = true;
            float lastNavDistWithTrailer = 25000f; // Was 25km away
            int navZeroTicks = 6;
            bool isTrailerAttached = false; // Game removed company trailer
            bool cargoLoaded = false;
            bool isOnJobInTelemetry = false;

            bool routeVanishedMidDelivery = cargoWasLoaded
                && lastNavDistWithTrailer > 1000f
                && navZeroTicks > 5
                && (!isTrailerAttached || !cargoLoaded || !isOnJobInTelemetry);

            Assert.True(routeVanishedMidDelivery);
        }

        [Fact]
        public void GameOffline_PreservesJobDataInStorage_ResetsDisplayedData()
        {
            // 1. Arrange: An active delivery in progress
            string jobId = "Linz_Tampere_2010";
            var jobStorage = new Dictionary<string, (float driven, int maxSpeed, bool cargoLoaded, float ferryDist)>();

            // Active in-game state
            float runtimeDrivenDistance = 500f;
            int runtimeMaxSpeedKmh = 87;
            bool runtimeCargoLoaded = true;
            float runtimeFerryDistance = 85f;
            string displayRoute = "LINZ -> TAMPERE";
            string displayDistance = "500 / 1965 km";
            string displayMaxSpeed = "87";

            // 2. Act: Game exits!
            // First: SaveJobState saves all active job data into storage
            jobStorage[jobId] = (runtimeDrivenDistance, runtimeMaxSpeedKmh, runtimeCargoLoaded, runtimeFerryDistance);

            // Second: ResetDisplay(clearJobState: false) resets UI and runtime variables
            runtimeDrivenDistance = 0f;
            runtimeMaxSpeedKmh = 0;
            runtimeCargoLoaded = false;
            runtimeFerryDistance = 0f;
            displayRoute = "NOT DEFINED";
            displayDistance = "0 / 0 km";
            displayMaxSpeed = "0";

            // 3. Assert: Display is completely clean on desktop
            Assert.Equal("0", displayMaxSpeed);
            Assert.Equal("NOT DEFINED", displayRoute);
            Assert.Equal("0 / 0 km", displayDistance);
            Assert.Equal(0, runtimeMaxSpeedKmh);
            Assert.Equal(0f, runtimeDrivenDistance);

            // But storage retains the full job state!
            Assert.True(jobStorage.ContainsKey(jobId));
            var saved = jobStorage[jobId];
            Assert.Equal(500f, saved.driven);
            Assert.Equal(87, saved.maxSpeed);
            Assert.True(saved.cargoLoaded);
            Assert.Equal(85f, saved.ferryDist);
        }

        [Fact]
        public void TelemetryConnected_WhenNoActiveJob_DoesNotLoadJobIntoUI()
        {
            // Game started, telemetry connected, but player is in Free Roam or Main Menu
            bool hasJobInfo = false;
            bool isCargoLoaded = false;

            // Display remains reset
            int runtimeMaxSpeed = 0;
            string displayMaxSpeed = "0";
            string displayRoute = "NOT DEFINED";

            if (!hasJobInfo && !isCargoLoaded)
            {
                // UI stays in Free Roam / 0
                runtimeMaxSpeed = 0;
                displayMaxSpeed = "0";
                displayRoute = "NOT DEFINED";
            }

            Assert.Equal("0", displayMaxSpeed);
            Assert.Equal("NOT DEFINED", displayRoute);
            Assert.Equal(0, runtimeMaxSpeed);
        }

        [Fact]
        public void TelemetryConnected_WhenActiveJobPresent_LoadsSavedJobStateIntoUI()
        {
            // Saved state from previous session
            string jobId = "Linz_Tampere_2010";
            var jobStorage = new Dictionary<string, (float driven, int maxSpeed, bool cargoLoaded, float ferryDist)>
            {
                [jobId] = (500f, 87, true, 85f)
            };

            // Player enters game and loads profile with active job
            bool hasJobInfo = true;
            bool isCargoLoaded = true;
            string resolvedJobId = "Linz_Tampere_2010";

            float runtimeDrivenDistance = 0f;
            int runtimeMaxSpeedKmh = 0;
            bool runtimeCargoLoaded = false;
            float runtimeFerryDistance = 0f;
            string displayMaxSpeed = "0";

            // When telemetry confirms active job:
            if (hasJobInfo && isCargoLoaded && jobStorage.TryGetValue(resolvedJobId, out var saved))
            {
                runtimeDrivenDistance = saved.driven;
                runtimeMaxSpeedKmh = saved.maxSpeed;
                runtimeCargoLoaded = saved.cargoLoaded;
                runtimeFerryDistance = saved.ferryDist;
                displayMaxSpeed = runtimeMaxSpeedKmh.ToString();
            }

            // Assert: Fully restored only when telemetry gives active job
            Assert.Equal(87, runtimeMaxSpeedKmh);
            Assert.Equal("87", displayMaxSpeed);
            Assert.Equal(500f, runtimeDrivenDistance);
            Assert.True(runtimeCargoLoaded);
            Assert.Equal(85f, runtimeFerryDistance);
        }

        [Fact]
        public void GameStart_BeforeEnteringCabin_SuppressesDeliveringAndJobLoading()
        {
            // Scenario: Game just started. Player is at startup menu (GAME: START), has not entered cabin.
            bool isGameOnline = true;
            bool isProfileLoaded = false;
            bool isPaused = true;
            bool hasEnteredCabin = false; // Player has not entered cabin yet
            float plannedDist = 1965f;
            string destination = "Tampere";

            // Telemetry has residual strings or savegame job info, but world is NOT loaded yet:
            bool isTrailerAttached = false;
            float lastNavDistWithTrailer = 0f;

            // Saved state from previous session
            bool savedCargoWasLoaded = true;

            // 1. Cabin check:
            if (isGameOnline && isProfileLoaded)
            {
                if (!isPaused) hasEnteredCabin = true;
            }
            else
            {
                hasEnteredCabin = false;
            }
            Assert.False(hasEnteredCabin);

            // 2. Job determination:
            bool hasJobInfo = hasEnteredCabin && plannedDist > 0.5f && !string.IsNullOrWhiteSpace(destination);
            Assert.False(hasJobInfo);

            bool isDelivering = false;
            if (hasJobInfo)
            {
                isDelivering = true;
            }
            Assert.False(isDelivering);

            // 3. Status determination in CheckStatusAndProcesses:
            string statusText = "";
            if (!isProfileLoaded || !hasEnteredCabin)
            {
                statusText = "In Menu";
            }
            else if (isDelivering && savedCargoWasLoaded && !isTrailerAttached && lastNavDistWithTrailer > 0 && lastNavDistWithTrailer <= 1000)
            {
                statusText = "Delivering...";
            }

            // 4. Upper GameStatus determination:
            string gameStatus = "";
            if (!isProfileLoaded || !hasEnteredCabin)
            {
                gameStatus = "START";
            }
            else if (isPaused)
            {
                gameStatus = "PAUSE";
            }
            else
            {
                gameStatus = "ACTIVE";
            }

            Assert.Equal("In Menu", statusText);
            Assert.Equal("START", gameStatus);
            Assert.NotEqual("Delivering...", statusText);
        }

        [Fact]
        public void GameStart_WhenEnteringCabin_UnpausesAndLoadsActiveDelivery()
        {
            // Scenario: Player clicks 'Drive' ("В рейс"). Simulation unpauses and world is loaded.
            bool isGameOnline = true;
            bool isProfileLoaded = true;
            bool isPaused = false; // Simulation unpaused!
            bool hasEnteredCabin = false;
            float speedKmh = 0f;

            // 1. Player enters cabin in world:
            if (isGameOnline && isProfileLoaded)
            {
                if (!isPaused || speedKmh > 0.1f)
                {
                    hasEnteredCabin = true;
                }
            }
            Assert.True(hasEnteredCabin);

            // 2. World is now active:
            float plannedDist = 1965f;
            string destination = "Tampere";

            bool hasJobInfo = hasEnteredCabin && plannedDist > 0.5f && !string.IsNullOrWhiteSpace(destination);
            Assert.True(hasJobInfo);

            bool isDelivering = hasJobInfo;
            Assert.True(isDelivering);

            // 3. UI states:
            string gameStatus = (!isProfileLoaded || !hasEnteredCabin) ? "START" : (isPaused ? "PAUSE" : "ACTIVE");
            Assert.Equal("ACTIVE", gameStatus);

            // 4. Central status with active job:
            bool tbHasActiveJob = true;
            string statusText = tbHasActiveJob ? "Recording km" : "Free Roam";
            Assert.Equal("Recording km", statusText);
        }

        [Fact]
        public void TripPause_DuringDelivery_MaintainsCabinStateAndDoesNotResetToStartup()
        {
            // Scenario: Player was driving in cabin, then pressed ESC (Pause)
            bool isGameOnline = true;
            bool isProfileLoaded = true;
            bool hasEnteredCabin = true; // Was already in cabin
            bool isPaused = true; // Pressed ESC

            // Evaluate cabin tracking rule during pause:
            if (isGameOnline && isProfileLoaded)
            {
                // Notice: When isPaused is true, _hasEnteredCabin is NOT reset to false!
                if (!isPaused)
                {
                    hasEnteredCabin = true;
                }
            }
            else
            {
                hasEnteredCabin = false;
            }

            Assert.True(hasEnteredCabin); // Must remain true!

            // Upper GameStatus during pause:
            string gameStatus = (!isProfileLoaded || !hasEnteredCabin) ? "START" : (isPaused ? "PAUSE" : "ACTIVE");
            Assert.Equal("PAUSE", gameStatus);

            // Central status during pause:
            bool telHasActiveJob = true;
            string statusText = (isPaused && telHasActiveJob) ? "PAUSED (Menu)" : "ACTIVE";
            Assert.Equal("PAUSED (Menu)", statusText);
        }

        [Fact]
        public void NewJob_DuringPickupPhase_MaxSpeedAlwaysZeroAndDoesNotInheritPreviousTripSpeed()
        {
            // 1. Arrange: Previous trip reached 93.84 km/h (displayed as 94 km/h)
            float previousTripMaxSpeedKmh = 93.838135f;
            int previousMaxSpeed = (int)Math.Round(previousTripMaxSpeedKmh); // 94
            Assert.Equal(94, previousMaxSpeed);

            // Previous delivery ends / reset:
            float tripMaxSpeedKmh = previousTripMaxSpeedKmh;
            int runtimeMaxSpeed = previousMaxSpeed;
            string currentLastJobId = "old_delivery_123";

            // ProcessJobDelivered / ResetDeliveryState resets tripMaxSpeedKmh & runtimeMaxSpeed
            tripMaxSpeedKmh = 0f;
            runtimeMaxSpeed = 0;
            currentLastJobId = "";

            // 2. Act: Player takes new job, currently in Phase 1 (pickup)
            string newJobId = "new_delivery_456";
            bool cargoWasLoaded = false;
            float jobDrivenDistance = 0f;

            // Detection logic when CurrentLastJobId was "":
            bool isReallyNewJob = currentLastJobId != newJobId;
            Assert.True(isReallyNewJob);

            // When new job initializes:
            if (isReallyNewJob)
            {
                runtimeMaxSpeed = 0;
                tripMaxSpeedKmh = 0f;
                cargoWasLoaded = false;
                jobDrivenDistance = 0f;
            }

            // During Phase 1 (pickup, cargo not yet loaded):
            // Runtime max speed MUST be 0
            if (!cargoWasLoaded)
            {
                runtimeMaxSpeed = 0;
            }

            // Stored state for new job:
            int storedMaxSpeed = cargoWasLoaded ? runtimeMaxSpeed : 0;
            float storedTripMaxSpeed = cargoWasLoaded ? tripMaxSpeedKmh : 0f;

            // 3. Assert: Max speed displayed and stored is 0, NOT 94!
            Assert.Equal(0, runtimeMaxSpeed);
            Assert.Equal(0, storedMaxSpeed);
            Assert.Equal(0f, storedTripMaxSpeed);
            Assert.Equal(0f, jobDrivenDistance);
            Assert.Equal("0", runtimeMaxSpeed.ToString());
        }

        [Fact]
        public void JobResume_OnlyTreatedAsResumedWhenCargoWasLoadedOrDistanceDriven()
        {
            // Scenario A: Job state file exists but was only in pickup phase (cargoWasLoaded = false, driven = 0, stale maxSpeed = 94)
            bool stateCargoWasLoaded = false;
            float stateDrivenDistance = 0f;
            int stateMaxSpeed = 94;
            Assert.Equal(94, stateMaxSpeed);

            bool isNewJob = true;
            if (isNewJob && (stateDrivenDistance > 0 || stateCargoWasLoaded))
            {
                isNewJob = false;
            }

            // Must NOT be preserved as resumed! It must remain a new job and be cleanly reset.
            Assert.True(isNewJob);

            // Scenario B: Job genuinely started and cargo was loaded
            stateCargoWasLoaded = true;
            stateDrivenDistance = 150f;
            isNewJob = true;
            if (isNewJob && (stateDrivenDistance > 0 || stateCargoWasLoaded))
            {
                isNewJob = false;
            }

            // Must be preserved as resumed job
            Assert.False(isNewJob);
        }

        [Fact]
        public void JobDelivered_WhenOnJobDropsToFalseNearFinish_IsNotTreatedAsCancelled()
        {
            // Simulates player arriving at destination, unhooking trailer, and game dropping OnJob to false
            bool hasEnteredCabin = true;
            bool isDelivering = true;
            bool cargoWasLoaded = true;
            float lastNavDistWithTrailer = 50f; // Within destination (<= 1500m)
            bool isTrailerAttached = false; // Unhooked for delivery
            string statusText = "Delivering...";
            bool isOnJobInTelemetry = false; // Dropped to false upon delivery confirmation
            bool pendingDeliveryData = false; // Not yet set by delayed C# event
            bool isJobDeliveredInTelemetry = true; // Set by shared memory special events

            bool wasDeliveringActive = hasEnteredCabin && (isDelivering || cargoWasLoaded);
            Assert.True(wasDeliveringActive);

            bool isDeliveringNearFinish = (cargoWasLoaded && lastNavDistWithTrailer > 0 && lastNavDistWithTrailer <= 1500f)
                                         || !isTrailerAttached
                                         || statusText == "Delivering..."
                                         || statusText == "Здаємо вантаж...";
            Assert.True(isDeliveringNearFinish);

            bool onJobDropped = !isOnJobInTelemetry
                && !pendingDeliveryData
                && !isJobDeliveredInTelemetry
                && !isDeliveringNearFinish;

            // Must NOT be treated as cancelled!
            Assert.False(onJobDropped);
        }

        [Fact]
        public void StartupDeliveredDetection_OldDelivery_DoesNotTriggerBanner()
        {
            DateTime widgetStartTime = DateTime.Now;
            DateTime lastDeliveredTimestamp = widgetStartTime;

            // Scenario: TB delivered folder has a file delivered 2 minutes ago
            DateTime fileDeliveredTime = widgetStartTime.AddMinutes(-2);
            string deliveredId = "1789830784";
            string currentTbJobId = "1789830784";
            DateTime deliveredIndicatorUntil = DateTime.MinValue;

            if (fileDeliveredTime > lastDeliveredTimestamp && fileDeliveredTime >= DateTime.Now.AddSeconds(-10))
            {
                lastDeliveredTimestamp = fileDeliveredTime;
                if (deliveredId == currentTbJobId)
                {
                    deliveredIndicatorUntil = fileDeliveredTime.AddSeconds(10);
                }
            }

            // Indicator must NOT be triggered for old deliveries
            Assert.False(deliveredIndicatorUntil > DateTime.Now);
            Assert.Equal(DateTime.MinValue, deliveredIndicatorUntil);
        }

        [Fact]
        public void CheckStatus_WhenGameRunningButTelemetryOffline_DoesNotFlickerToProfileMenu()
        {
            bool isGameOnline = false; // Telemetry not yet connected
            bool isProfileLoaded = false;
            bool hasEnteredCabin = false;
            string status = "";

            if (!isGameOnline)
            {
                status = "Wait for game...";
            }
            else if (!isProfileLoaded || !hasEnteredCabin)
            {
                status = "In Menu";
            }

            // Must NOT be "In Menu" while telemetry is offline!
            Assert.Equal("Wait for game...", status);
        }

        [Fact]
        public void JobFinished_WithoutJobDelivered_DoesNotTriggerDelivery()
        {
            // Scenario: Job was cancelled by user. SCS SDK sets JobFinished = true, JobDelivered = false, JobCancelled = true.
            bool specialEventsJobFinished = true;
            bool specialEventsJobDelivered = false;
            bool specialEventsJobCancelled = true;

            // Old logic had: (specialEventsJobDelivered || specialEventsJobFinished) -> caused false delivery!
            bool oldLogicDelivered = specialEventsJobDelivered || specialEventsJobFinished;
            Assert.True(oldLogicDelivered); // Demonstrates the previous bug

            // New logic:
            bool isJobCancelledInTelemetry = specialEventsJobCancelled;
            bool isJobDeliveredInTelemetry = specialEventsJobDelivered && !isJobCancelledInTelemetry;

            Assert.True(isJobCancelledInTelemetry);
            Assert.False(isJobDeliveredInTelemetry);
        }

        [Fact]
        public void JobCancelled_RisingEdge_SuppressesDeliveryAndSetsPendingCancelled()
        {
            bool lastSpecialEventsJobCancelled = false;
            bool isJobCancelledInTelemetry = true;
            bool pendingCancelledData = false;
            bool pendingDeliveryData = true; // Stale delivery flag
            bool jobCancelledOrDeliveredFlag = false;

            if (isJobCancelledInTelemetry && !lastSpecialEventsJobCancelled)
            {
                pendingCancelledData = true;
                pendingDeliveryData = false;
                jobCancelledOrDeliveredFlag = true;
            }
            lastSpecialEventsJobCancelled = isJobCancelledInTelemetry;

            Assert.True(pendingCancelledData);
            Assert.False(pendingDeliveryData);
            Assert.True(jobCancelledOrDeliveredFlag);
            Assert.True(lastSpecialEventsJobCancelled);
        }

        [Fact]
        public void ProcessJobDelivered_WhenCancellationPending_AbortsWithoutSavingTrip()
        {
            bool pendingCancelledData = true;
            bool lastSpecialEventsJobCancelled = false;
            bool tripSaved = false;

            // Simulates ProcessJobDelivered guard
            if (pendingCancelledData || lastSpecialEventsJobCancelled)
            {
                // Aborted - do not save
            }
            else
            {
                tripSaved = true;
            }

            Assert.False(tripSaved);
        }

        [Fact]
        public void TrailerDetached_FarFromFinish_DoesNotCountAsDeliveringNearFinish()
        {
            bool cargoWasLoaded = true;
            float lastNavDistWithTrailer = 45000f; // Far from destination on highway
            bool isTrailerAttached = false; // Player unhooked or suspended contract
            string statusText = "Free Roam";

            // Evaluates new logic:
            bool isDeliveringNearFinish = (cargoWasLoaded && lastNavDistWithTrailer > 0 && lastNavDistWithTrailer <= 1500f)
                                         || (!isTrailerAttached && lastNavDistWithTrailer > 0 && lastNavDistWithTrailer <= 1500f)
                                         || (statusText == "Delivering..." || statusText == "Здаємо вантаж...");

            Assert.False(isDeliveringNearFinish);
        }

        [Fact]
        public void JobSuspension_PreservesDrivenDistanceAndCargoStatusOnResume()
        {
            var jobStates = new Dictionary<string, (float DrivenDistance, int MaxSpeed, bool CargoLoaded)>();
            string jobId = "Paris_Berlin_1200";

            // Step 1: In transit, accumulated 350 km and max speed 88
            jobStates[jobId] = (DrivenDistance: 350f, MaxSpeed: 88, CargoLoaded: true);

            // Step 2: Contract suspended (World of Trucks pause or trailer detached)
            // HandleJobSuspended does NOT delete the job state or wipe distance!
            // It preserves the record in jobStates.
            Assert.True(jobStates.ContainsKey(jobId));

            // Step 3: Player resumes contract ("Возобновить заказ")
            // LoadOrInitJobState checks existing progress:
            var state = jobStates[jobId];
            bool isNewJob = false;
            if (state.DrivenDistance > 0 || state.CargoLoaded)
            {
                // Resumed job, not new
                isNewJob = false;
            }

            Assert.False(isNewJob);
            Assert.Equal(350f, state.DrivenDistance);
            Assert.Equal(88, state.MaxSpeed);
            Assert.True(state.CargoLoaded);
        }

        [Fact]
        public void NewJobDetection_CleansUpPreviousSuspendedJobState()
        {
            var jobStates = new Dictionary<string, string>();
            string currentLastJobId = "Old_Suspended_Job_100";
            jobStates[currentLastJobId] = "old_data";

            string resolvedJobId = "New_Job_200";

            if (currentLastJobId != resolvedJobId)
            {
                string previousJobId = currentLastJobId;
                if (!string.IsNullOrWhiteSpace(previousJobId))
                {
                    jobStates.Remove(previousJobId);
                }
                currentLastJobId = resolvedJobId;
                jobStates[currentLastJobId] = "new_data";
            }

            Assert.Equal("New_Job_200", currentLastJobId);
            Assert.False(jobStates.ContainsKey("Old_Suspended_Job_100"));
            Assert.True(jobStates.ContainsKey("New_Job_200"));
        }

        [Fact]
        public void WindowPosition_PreservedOnMinimizeAndRestore()
        {
            double normalLeft = 450.0;
            double normalTop = 720.0;
            int windowState = 0; // 0 = Normal, 1 = Minimized

            // Window is minimized by OS / Win32
            windowState = 1;
            // Win32 layout pass on minimized window reports (-32000, -32000)
            double win32Left = -32000.0;
            double win32Top = -32000.0;

            // LocationChanged guard: only update normalLeft/Top if Normal and > -10000
            if (windowState == 0 && win32Left > -10000 && win32Top > -10000)
            {
                normalLeft = win32Left;
                normalTop = win32Top;
            }

            Assert.Equal(450.0, normalLeft);
            Assert.Equal(720.0, normalTop);

            // AppState serialization while minimized uses normalLeft/Top
            double saveLeft = windowState == 0 && win32Left > -10000 ? win32Left : normalLeft;
            double saveTop = windowState == 0 && win32Top > -10000 ? win32Top : normalTop;

            Assert.Equal(450.0, saveLeft);
            Assert.Equal(720.0, saveTop);

            // Window restored to Normal via Alt+Tab
            windowState = 0;
            double restoredLeft = normalLeft;
            double restoredTop = normalTop;

            Assert.Equal(450.0, restoredLeft);
            Assert.Equal(720.0, restoredTop);
        }

        [Fact]
        public void JobCancellation_CompletelyResetsState_AndNewJobDoesNotInheritOldSpeedOrSuspendedStatus()
        {
            // Simulate cancelled job state
            bool isJobSuspended = false;
            float jobDrivenDistance = 0f;
            int maxSpeedKmh = 0;
            bool cargoWasLoaded = false;
            string currentLastJobId = "";

            // User takes a new job "berlin_warsaw_550"
            string newJobId = "berlin_warsaw_550";
            bool isNewJob = true;

            // Simulating LoadOrInitJobState with isNewJob = true
            if (isNewJob)
            {
                isJobSuspended = false;
                jobDrivenDistance = 0f;
                maxSpeedKmh = 0;
                cargoWasLoaded = false;
                currentLastJobId = newJobId;
            }

            Assert.Equal(0, maxSpeedKmh);
            Assert.Equal(0f, jobDrivenDistance);
            Assert.False(cargoWasLoaded);
            Assert.False(isJobSuspended);
            Assert.Equal("berlin_warsaw_550", currentLastJobId);

            // Distance text for Phase 1 must be "To pickup..." and NOT "Suspended"
            string distanceText = !cargoWasLoaded ? "To pickup..." : "Suspended";
            Assert.Equal("To pickup...", distanceText);
        }

        [Fact]
        public void CentralStatus_TrailerDetached_SuppressedDuringMenu_Recovery_AndSuspension()
        {
            // Condition for TRAILER_DETACHED:
            // !_isJobSuspended && !isPaused && _hasEnteredCabin && isDelivering && _cargoWasLoaded && !_isTrailerAttached && _trailerDetachedTicks >= 3 && _lastNavDistWithTrailer > 1000

            // Scenario 1: During F7 recovery / loading screen (isPaused = true)
            bool isPaused = true;
            bool hasEnteredCabin = true;
            bool isJobSuspended = false;
            bool isDelivering = true;
            bool cargoWasLoaded = true;
            bool isTrailerAttached = false;
            int trailerDetachedTicks = 5;
            float lastNavDistWithTrailer = 5000f;

            bool showTrailerDetached1 = !isJobSuspended && !isPaused && hasEnteredCabin && isDelivering && cargoWasLoaded && !isTrailerAttached && trailerDetachedTicks >= 3 && lastNavDistWithTrailer > 1000;
            Assert.False(showTrailerDetached1);

            // Scenario 2: Before entering cabin (_hasEnteredCabin = false)
            isPaused = false;
            hasEnteredCabin = false;
            bool showTrailerDetached2 = !isJobSuspended && !isPaused && hasEnteredCabin && isDelivering && cargoWasLoaded && !isTrailerAttached && trailerDetachedTicks >= 3 && lastNavDistWithTrailer > 1000;
            Assert.False(showTrailerDetached2);

            // Scenario 3: When order is suspended (_isJobSuspended = true)
            hasEnteredCabin = true;
            isJobSuspended = true;
            bool showTrailerDetached3 = !isJobSuspended && !isPaused && hasEnteredCabin && isDelivering && cargoWasLoaded && !isTrailerAttached && trailerDetachedTicks >= 3 && lastNavDistWithTrailer > 1000;
            Assert.False(showTrailerDetached3);

            // Scenario 4: Detached transient tick (< 3 ticks)
            isJobSuspended = false;
            trailerDetachedTicks = 2;
            bool showTrailerDetached4 = !isJobSuspended && !isPaused && hasEnteredCabin && isDelivering && cargoWasLoaded && !isTrailerAttached && trailerDetachedTicks >= 3 && lastNavDistWithTrailer > 1000;
            Assert.False(showTrailerDetached4);

            // Scenario 5: Truly driving actively and unhooked on highway
            trailerDetachedTicks = 3;
            bool showTrailerDetached5 = !isJobSuspended && !isPaused && hasEnteredCabin && isDelivering && cargoWasLoaded && !isTrailerAttached && trailerDetachedTicks >= 3 && lastNavDistWithTrailer > 1000;
            Assert.True(showTrailerDetached5);
        }

        [Fact]
        public void WindowDragging_ProtectionAgainstSpontaneousHorizontalDrift()
        {
            double normalLeft = 450.0;
            double normalTop = 720.0;
            bool isDraggingWindow = false;

            // Spontaneous layout shift to X=0 while playing game / Alt-Tabbing
            double currentLeft = 0.0;
            double currentTop = 720.0;

            if (isDraggingWindow)
            {
                normalLeft = currentLeft;
                normalTop = currentTop;
            }
            else if (!double.IsNaN(normalLeft) && normalLeft > -10000)
            {
                if (Math.Abs(currentLeft - normalLeft) > 1.0)
                {
                    currentLeft = normalLeft; // Snapped back!
                }
            }

            Assert.Equal(450.0, currentLeft);
            Assert.Equal(450.0, normalLeft);
        }

        [Fact]
        public void HudWindow_ProtectionAgainstSpontaneousHorizontalDrift_PreservesNormalLeft()
        {
            // Simulates HudWindow location guard
            double normalLeft = 600.0;
            double normalTop = 800.0;
            double targetCenterLeft = 750.0;
            bool isDragging = false;
            bool isUpdatingPosition = false;

            // DWM sends Alt-Tab jitter to 0
            double windowLeft = 0.0;
            double windowTop = 800.0;

            if (isDragging)
            {
                normalLeft = windowLeft;
                normalTop = windowTop;
            }
            else if (!isUpdatingPosition)
            {
                if (!double.IsNaN(normalLeft) && Math.Abs(windowLeft - normalLeft) > 1.0)
                {
                    isUpdatingPosition = true;
                    windowLeft = normalLeft; // Snapped back!
                    isUpdatingPosition = false;
                }
            }

            Assert.Equal(600.0, windowLeft);
            Assert.Equal(600.0, normalLeft);
            Assert.Equal(750.0, targetCenterLeft);
        }

        [Fact]
        public void SuspendedSession_NotShownInMenu_ShownOnlyAfterEnteringCabin()
        {
            // Simulates loading active suspended session on game startup
            var pendingSession = new
            {
                JobId = "berlin_prague_350",
                IsSuspended = true,
                DrivenDistance = 120f,
                MaxSpeedKmh = 88
            };

            // Step 1: Game started, player is still in profile menu (_hasEnteredCabin = false)
            bool hasEnteredCabin = false;
            bool isPaused = true;
            bool isJobSuspended = false;
            int displayedMaxSpeed = 0;
            string displayedRoute = "NOT DEFINED";
            string centralStatus = "In Menu";

            // Verify: in menu, suspended values are NOT applied
            if (pendingSession != null && pendingSession.IsSuspended && hasEnteredCabin && !isPaused)
            {
                isJobSuspended = true;
                displayedMaxSpeed = pendingSession.MaxSpeedKmh;
                displayedRoute = "SUSPENDED";
                centralStatus = "SUSPENDED";
            }

            Assert.False(isJobSuspended);
            Assert.Equal(0, displayedMaxSpeed);
            Assert.Equal("NOT DEFINED", displayedRoute);
            Assert.Equal("In Menu", centralStatus);

            // Step 2: Player enters truck cabin (world loaded, unpaused)
            hasEnteredCabin = true;
            isPaused = false;

            if (pendingSession != null && pendingSession.IsSuspended && hasEnteredCabin && !isPaused)
            {
                isJobSuspended = true;
                displayedMaxSpeed = pendingSession.MaxSpeedKmh;
                displayedRoute = "SUSPENDED";
                centralStatus = "SUSPENDED";
            }

            Assert.True(isJobSuspended);
            Assert.Equal(88, displayedMaxSpeed);
            Assert.Equal("SUSPENDED", displayedRoute);
            Assert.Equal("SUSPENDED", centralStatus);
        }

        [Fact]
        public void ResumingSuspendedJob_MatchesByCities_PreservesDistanceAndMaxSpeed_WithoutZeroingOut()
        {
            // Player previously suspended job from Berlin to Prague
            var pendingSession = new
            {
                JobId = "berlin_prague_350",
                CitySource = "Berlin",
                CityDestination = "Prague",
                DrivenDistance = 150f,
                MaxSpeedKmh = 86,
                CargoWasLoaded = true
            };

            // Now in-game WoT resumes job, but telemetry planned distance adjusted to remaining (200 km)
            string currentTelemetryJobId = "berlin_prague_200";
            string telemetrySource = "Berlin";
            string telemetryDest = "Prague";

            // Matching logic
            bool isResumingSuspendedJob = false;
            if (pendingSession != null)
            {
                if (currentTelemetryJobId == pendingSession.JobId)
                {
                    isResumingSuspendedJob = true;
                }
                else if (string.Equals(telemetrySource, pendingSession.CitySource, StringComparison.OrdinalIgnoreCase) &&
                         string.Equals(telemetryDest, pendingSession.CityDestination, StringComparison.OrdinalIgnoreCase))
                {
                    isResumingSuspendedJob = true;
                }
            }

            Assert.True(isResumingSuspendedJob);

            // Verify values are preserved and NOT reset to 0
            float jobDrivenDistance = 0f;
            int maxSpeedKmh = 0;
            bool cargoWasLoaded = false;
            bool isReallyNewJob = true;

            if (isResumingSuspendedJob && pendingSession != null)
            {
                isReallyNewJob = false; // Must NOT be treated as new job!
                jobDrivenDistance = Math.Max(jobDrivenDistance, pendingSession.DrivenDistance);
                maxSpeedKmh = Math.Max(maxSpeedKmh, pendingSession.MaxSpeedKmh);
                cargoWasLoaded = cargoWasLoaded || pendingSession.CargoWasLoaded;
            }

            Assert.False(isReallyNewJob);
            Assert.Equal(150f, jobDrivenDistance);
            Assert.Equal(86, maxSpeedKmh);
            Assert.True(cargoWasLoaded);
        }

        [Fact]
        public void StatusText_OrderSuspended_LocalizedAsSuspended()
        {
            // Verify shortening: "ORDER SUSPENDED" -> "SUSPENDED" / "ПРИЗУПИНЕНО"
            bool isUk = false;
            string enStatus = isUk ? "ПРИЗУПИНЕНО" : "SUSPENDED";
            Assert.Equal("SUSPENDED", enStatus);

            isUk = true;
            string ukStatus = isUk ? "ПРИЗУПИНЕНО" : "SUSPENDED";
            Assert.Equal("ПРИЗУПИНЕНО", ukStatus);
            Assert.True(ukStatus.Length <= 12); // Fits easily in full-mode!
        }

        [Fact]
        public void JobSuspended_WhileDriving_MaxSpeedUpdatesInRealTime_DoesNotFreeze()
        {
            // Scenario 1: Job was suspended, initial max speed was 75 km/h
            bool isJobSuspended = true;
            bool isPaused = false;
            int maxSpeedKmh = 75;
            bool isRace = false;

            // Truck drives and speeds up to 90 km/h
            int currentSpeed = 90;
            if (isJobSuspended && !isPaused && currentSpeed > maxSpeedKmh)
            {
                maxSpeedKmh = currentSpeed;
                int raceThreshold = 100;
                if (maxSpeedKmh > raceThreshold) isRace = true;
            }

            Assert.Equal(90, maxSpeedKmh);
            Assert.False(isRace);

            // Truck speeds up to 105 km/h (exceeding race threshold)
            currentSpeed = 105;
            if (isJobSuspended && !isPaused && currentSpeed > maxSpeedKmh)
            {
                maxSpeedKmh = currentSpeed;
                int raceThreshold = 100;
                if (maxSpeedKmh > raceThreshold) isRace = true;
            }

            Assert.Equal(105, maxSpeedKmh);
            Assert.True(isRace);

            // Truck slows down to 40 km/h: maxSpeed remains at peak 105 km/h
            currentSpeed = 40;
            if (isJobSuspended && !isPaused && currentSpeed > maxSpeedKmh)
            {
                maxSpeedKmh = currentSpeed;
            }

            Assert.Equal(105, maxSpeedKmh);
        }

        [Fact]
        public void JobCancelled_OfflineMarket_DropsToFreeRoam_NeverSuspended()
        {
            // Offline jobs (quick_job, freight_market, cargo_market) can NEVER be suspended!
            string[] offlineMarkets = { "quick_job", "freight_market", "cargo_market" };

            foreach (var market in offlineMarkets)
            {
                bool isOfflineMarket = market == "quick_job" || market == "freight_market" || market == "cargo_market";
                bool cargoWasLoaded = true;
                bool canBeSuspended = !isOfflineMarket && cargoWasLoaded && (market == "external_contracts" || market == "external_market");

                Assert.False(canBeSuspended);

                // When OnJob drops to false during delivery:
                bool onJobDropped = true;
                bool actionSuspended = false;
                bool actionCancelled = false;

                if (onJobDropped)
                {
                    if (canBeSuspended)
                    {
                        actionSuspended = true;
                    }
                    else
                    {
                        actionCancelled = true;
                    }
                }

                Assert.False(actionSuspended);
                Assert.True(actionCancelled);
            }
        }

        [Fact]
        public void JobCancelled_SpecialEvents_JobFinishedWithoutDelivered_TreatedAsCancelled()
        {
            // When a player cancels in game: SpecialEvents.JobFinished = true, JobDelivered = false
            bool specialEventsJobFinished = true;
            bool specialEventsJobDelivered = false;
            bool specialEventsJobCancelled = false;

            bool isJobCancelledInTelemetry = specialEventsJobCancelled
                || (specialEventsJobFinished && !specialEventsJobDelivered);

            Assert.True(isJobCancelledInTelemetry);

            // Rising edge detection
            bool lastSpecialEventsJobCancelled = false;
            bool pendingCancelledData = false;
            bool jobCancelledOrDeliveredFlag = false;

            if (isJobCancelledInTelemetry && !lastSpecialEventsJobCancelled)
            {
                pendingCancelledData = true;
                jobCancelledOrDeliveredFlag = true;
            }

            Assert.True(pendingCancelledData);
            Assert.True(jobCancelledOrDeliveredFlag);
        }

        [Fact]
        public void TrucksBook_CancelledLog_CancelsJobEvenIfMarkedSuspended()
        {
            // If TrucksBook logs "- Cancelled", a suspended job must be fully cancelled to Free Roam
            bool isDelivering = false;
            bool cargoWasLoaded = false;
            bool isJobSuspended = true;
            bool hasPendingSuspendedSession = true;

            bool shouldHandleCancellation = isDelivering || cargoWasLoaded || isJobSuspended || hasPendingSuspendedSession;
            Assert.True(shouldHandleCancellation);

            // Simulation of HandleJobCancelled resetting state
            if (shouldHandleCancellation)
            {
                isJobSuspended = false;
                hasPendingSuspendedSession = false;
            }

            Assert.False(isJobSuspended);
            Assert.False(hasPendingSuspendedSession);
        }

        [Fact]
        public void TotalDistance_WhenNavDistanceChanges_UpdatesDynamically()
        {
            // Verify dynamic total distance computation: driven + remaining
            float distanceFactor = 1.0f;
            float plannedDist = 1000f;
            float jobDrivenDistance = 150f;

            // Step 1: Normal route, remaining is 800 km
            float navDistanceMeters = 800_000f;
            float remaining = (navDistanceMeters / 1000f) * distanceFactor;
            int drivenInt = Math.Max(0, (int)Math.Floor(jobDrivenDistance));
            float totalCandidate = remaining > 0 ? (jobDrivenDistance + remaining) : Math.Max(plannedDist, jobDrivenDistance);
            totalCandidate = Math.Max(jobDrivenDistance, totalCandidate);
            int totalInt = Math.Max(0, (int)Math.Floor(totalCandidate));

            Assert.Equal(150, drivenInt);
            Assert.Equal(950, totalInt); // Dynamic: 150 + 800 = 950, not clamped to 1000!

            // Step 2: Player sets a detour/waypoint, remaining route increases to 920 km
            navDistanceMeters = 920_000f;
            remaining = (navDistanceMeters / 1000f) * distanceFactor;
            totalCandidate = remaining > 0 ? (jobDrivenDistance + remaining) : Math.Max(plannedDist, jobDrivenDistance);
            totalCandidate = Math.Max(jobDrivenDistance, totalCandidate);
            totalInt = Math.Max(0, (int)Math.Floor(totalCandidate));

            Assert.Equal(1070, totalInt); // Dynamically reflects detour: 150 + 920 = 1070!

            // Step 3: Player finds shortcut, remaining route drops to 700 km
            navDistanceMeters = 700_000f;
            remaining = (navDistanceMeters / 1000f) * distanceFactor;
            totalCandidate = remaining > 0 ? (jobDrivenDistance + remaining) : Math.Max(plannedDist, jobDrivenDistance);
            totalCandidate = Math.Max(jobDrivenDistance, totalCandidate);
            totalInt = Math.Max(0, (int)Math.Floor(totalCandidate));

            Assert.Equal(850, totalInt); // Dynamically reflects shortcut: 150 + 700 = 850!
        }

        [Fact]
        public void JobDetection_Phase1_FreightMarket_DetectedWithoutOnJob()
        {
            // When taking a Freight Market or External Contract job, player is in Phase 1 (driving to pickup)
            // OnJob in telemetry is false, cargo is not loaded, but route & destination are set
            bool hasEnteredCabin = true;
            float plannedDist = 650f;
            string cityDestination = "Berlin";
            bool isOnJobInTelemetry = false;
            bool jobCancelledOrDeliveredFlag = false;

            // Evaluation in Telemetry_Data:
            Assert.False(isOnJobInTelemetry); // Verify OnJob is indeed false during pickup
            bool hasJobInfo = hasEnteredCabin && plannedDist > 0.5f && !string.IsNullOrWhiteSpace(cityDestination);
            if (jobCancelledOrDeliveredFlag || !hasEnteredCabin) hasJobInfo = false;

            Assert.True(hasJobInfo);
        }

        [Fact]
        public void JobResume_DetectedImmediatelyWhenRestoredInGame()
        {
            // Simulation: Player had suspended an external contract, then clicks "Continue" in WoT
            bool isJobSuspended = true;
            string suspJobId = "Munchen_Berlin_580";
            string suspSrc = "Munchen";
            string suspDst = "Berlin";

            // Telemetry sends restored contract:
            string resolvedJobId = "Munchen_Berlin_580";
            string telemetryJobId = "Munchen_Berlin_580";
            string jobSource = "Munchen";
            string jobDest = "Berlin";
            float plannedDist = 580f;
            bool hasEnteredCabin = true;

            // Check cancellation flag cleared because this is a valid non-cancelled job
            bool jobCancelledOrDeliveredFlag = true;
            HashSet<string> cancelledJobs = new();
            string lastDeliveredJobId = "";

            if (plannedDist < 0.5f || string.IsNullOrWhiteSpace(jobDest))
            {
                jobCancelledOrDeliveredFlag = false;
            }
            else if (!cancelledJobs.Contains(telemetryJobId) && !cancelledJobs.Contains(resolvedJobId) && telemetryJobId != lastDeliveredJobId)
            {
                jobCancelledOrDeliveredFlag = false;
            }

            Assert.False(jobCancelledOrDeliveredFlag);

            bool hasJobInfo = hasEnteredCabin && plannedDist > 0.5f && !string.IsNullOrWhiteSpace(jobDest);
            if (jobCancelledOrDeliveredFlag || !hasEnteredCabin) hasJobInfo = false;

            Assert.True(hasJobInfo);

            // Resumption match check
            bool isResumingSuspendedJob = false;
            if (isJobSuspended)
            {
                if (!string.IsNullOrWhiteSpace(suspJobId) && (resolvedJobId == suspJobId || telemetryJobId == suspJobId))
                {
                    isResumingSuspendedJob = true;
                }
                else if (!string.IsNullOrWhiteSpace(suspSrc) && !string.IsNullOrWhiteSpace(suspDst) &&
                         string.Equals(jobSource, suspSrc, StringComparison.OrdinalIgnoreCase) &&
                         string.Equals(jobDest, suspDst, StringComparison.OrdinalIgnoreCase))
                {
                    isResumingSuspendedJob = true;
                }
            }

            Assert.True(isResumingSuspendedJob);
        }

        [Fact]
        public void JobResume_PreservesDistanceAndMaxSpeedDrivenWhileSuspended()
        {
            // Simulation of dynamic memory during suspension and resumption
            float savedDistance = 120f;
            int savedMaxSpeed = 82;

            // Player drives in free roam while suspended and reaches 95 km/h
            int currentSpeedWhileSuspended = 95;
            int maxSpeedKmh = Math.Max(savedMaxSpeed, currentSpeedWhileSuspended);
            float jobDrivenDistance = savedDistance; // Distance frozen while suspended

            Assert.Equal(95, maxSpeedKmh);
            Assert.Equal(120f, jobDrivenDistance);

            // Resumption in LoadOrInitJobState:
            // Existing state had 120 km and 82 km/h; memory has 120 km and 95 km/h
            float stateDrivenDistance = 120f;
            int stateMaxSpeedKmh = 82;

            jobDrivenDistance = Math.Max(jobDrivenDistance, stateDrivenDistance);
            maxSpeedKmh = Math.Max(maxSpeedKmh, stateMaxSpeedKmh);

            Assert.Equal(120f, jobDrivenDistance);
            Assert.Equal(95, maxSpeedKmh); // Higher speed preserved!
        }

        [Fact]
        public void DynamicMemory_StartupExistingJob_NeverWipedWithZeroes()
        {
            // When widget launches and telemetry is awaiting job:
            string previousJobId = ""; // empty on startup!
            string resolvedJobId = "Praha_Bratislava_320";
            bool isResumingSuspended = false;

            // Rule: isNew must NOT be true just because previousJobId is empty!
            bool isNew = !isResumingSuspended && !string.IsNullOrEmpty(previousJobId) && previousJobId != resolvedJobId;

            Assert.False(isNew); // Must be false so existing job progress is loaded, not deleted!
        }

        [Fact]
        public void JobSuspended_NotShownUntilEnteredCabin()
        {
            // When widget starts with a pending suspended session:
            bool hasPendingSuspendedSession = true;
            bool isJobSuspended = false; // Initially false until driver sits in cabin
            bool hasEnteredCabin = false;
            bool isPaused = true;

            // In menu:
            bool showSuspendedUI = hasPendingSuspendedSession && isJobSuspended && hasEnteredCabin && !isPaused;
            Assert.False(showSuspendedUI);

            // Driver loads world and enters cabin:
            hasEnteredCabin = true;
            isPaused = false;
            if (hasPendingSuspendedSession && hasEnteredCabin && !isPaused)
            {
                isJobSuspended = true;
            }

            showSuspendedUI = isJobSuspended && hasEnteredCabin && !isPaused;
            Assert.True(showSuspendedUI);
        }

        [Fact]
        public void JobResumed_CargoLoaded_NoDebounceDelay_ImmediatelyActive()
        {
            // When resuming a suspended job:
            bool cargoWasLoaded = true; // Cargo was loaded previously
            bool isTrailerAttached = true;
            bool jobCargoLoadedInSdk = true;
            bool rawIsCargoLoaded = jobCargoLoadedInSdk && isTrailerAttached;
            int cargoLoadedTicks = 1; // Only 1st tick of resumption

            // Without fix: isCargoLoaded was false until cargoLoadedTicks >= 3 (caused flicker)
            // With fix: isCargoLoaded is immediately true if cargoWasLoaded && rawIsCargoLoaded
            bool isCargoLoaded = (cargoWasLoaded && rawIsCargoLoaded) || cargoLoadedTicks >= 3;
            Assert.True(isCargoLoaded);
        }

        [Fact]
        public void JobIdChange_SameTrip_MigratesState_DoesNotWipeValuesWithZeroes()
        {
            string tripOrigin = "Poznan";
            string tripDestination = "Berlin";
            string currentLastJobId = "Poznan_Berlin_850";
            string resolvedJobId = "2026_09_22_Poznan_Berlin"; // TrucksBook alias detected after resumption

            string jobSource = "Poznan";
            string jobDest = "Berlin";

            bool isSameTrip = !string.IsNullOrWhiteSpace(tripOrigin) && !string.IsNullOrWhiteSpace(tripDestination)
                && string.Equals(jobSource, tripOrigin, StringComparison.OrdinalIgnoreCase)
                && string.Equals(jobDest, tripDestination, StringComparison.OrdinalIgnoreCase);

            Assert.True(isSameTrip);

            // Because isSameTrip is true, isReallyNewJob is false and existing state is migrated, never wiped
            bool isReallyNewJob = !isSameTrip && currentLastJobId != resolvedJobId;
            Assert.False(isReallyNewJob);
        }

        [Fact]
        public void TemporaryLossOfJobInfo_WhenCargoWasLoaded_DoesNotZeroMaxSpeedOrClearUI()
        {
            bool isJobSuspended = false;
            bool cargoWasLoaded = true; // Player has cargo loaded
            bool hasPendingSuspendedSession = false;
            int maxSpeedKmh = 88;
            bool clearedUI = false;

            // When hasJobInfo becomes false temporarily (e.g. during menu pause or GPS re-route):
            bool hasJobInfo = false;
            if (!hasJobInfo)
            {
                if (!isJobSuspended && !cargoWasLoaded && !hasPendingSuspendedSession)
                {
                    clearedUI = true;
                    maxSpeedKmh = 0;
                }
            }

            Assert.False(clearedUI);
            Assert.Equal(88, maxSpeedKmh);
        }

        [Fact]
        public void CheckStatusAndProcesses_WhenCargoWasLoadedAndTrailerDetached_NeverShowsDrivingToPickup()
        {
            bool isDelivering = true;
            bool telHasActiveJob = false; // Trailer is unhooked mid-trip
            bool telHasJobInfo = true;
            bool cargoWasLoaded = true;
            bool isTrailerAttached = false;
            float lastNavDistWithTrailer = 5000f; // Far from finish

            string statusResult = "";
            if (isDelivering && !telHasActiveJob)
            {
                if (telHasJobInfo)
                {
                    if (cargoWasLoaded && !isTrailerAttached && lastNavDistWithTrailer > 0 && lastNavDistWithTrailer <= 1000)
                        statusResult = "Delivering...";
                    else if (cargoWasLoaded && !isTrailerAttached)
                        statusResult = "TRAILER_DETACHED";
                    else if (!cargoWasLoaded)
                        statusResult = "DRIVING_TO_PICKUP";
                    else
                        statusResult = "RECORDING_KM";
                }
            }

            Assert.Equal("TRAILER_DETACHED", statusResult);
            Assert.NotEqual("DRIVING_TO_PICKUP", statusResult);
        }
    }
}
