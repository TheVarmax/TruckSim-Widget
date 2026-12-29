using System;
using ETSOverlay;
using Xunit;

namespace TruckSimWidget.Tests
{
    public class DeliveryActiveTimerTests
    {
        [Fact]
        public void InitialTimer_StartsAtZeroAndNotRunning()
        {
            var timer = new DeliveryActiveTimer();
            Assert.Equal(TimeSpan.Zero, timer.Elapsed);
            Assert.False(timer.IsRunning);
        }

        [Fact]
        public void Update_WhenActivelyDriving_AccumulatesTime()
        {
            var timer = new DeliveryActiveTimer();
            var t0 = new DateTime(2026, 9, 18, 10, 0, 0, DateTimeKind.Utc);

            // Start active driving
            timer.Update(true, t0);
            Assert.True(timer.IsRunning);

            // Advance 1 second
            var t1 = t0.AddSeconds(1);
            timer.Update(true, t1);
            Assert.Equal(TimeSpan.FromSeconds(1), timer.GetElapsed(t1));

            // Advance 2 more seconds
            var t2 = t1.AddSeconds(2);
            timer.Update(true, t2);
            Assert.Equal(TimeSpan.FromSeconds(3), timer.GetElapsed(t2));
        }

        [Fact]
        public void Update_WhenPaused_StopsAccumulating()
        {
            var timer = new DeliveryActiveTimer();
            var t0 = new DateTime(2026, 9, 18, 10, 0, 0, DateTimeKind.Utc);

            // Start active driving for 5 seconds
            timer.Update(true, t0);
            var t1 = t0.AddSeconds(5);
            timer.Update(true, t1);
            Assert.Equal(TimeSpan.FromSeconds(5), timer.GetElapsed(t1));

            // Pause driving at t1
            timer.Update(false, t1);
            Assert.False(timer.IsRunning);
            Assert.Equal(TimeSpan.FromSeconds(5), timer.Elapsed);

            // Time passes while paused (10 minutes)
            var t2 = t1.AddMinutes(10);
            timer.Update(false, t2);
            Assert.Equal(TimeSpan.FromSeconds(5), timer.Elapsed);

            // Resume driving at t2
            timer.Update(true, t2);
            Assert.True(timer.IsRunning);
            Assert.Equal(TimeSpan.FromSeconds(5), timer.GetElapsed(t2));

            // Drive for 3 more seconds
            var t3 = t2.AddSeconds(3);
            timer.Update(true, t3);
            Assert.Equal(TimeSpan.FromSeconds(8), timer.GetElapsed(t3));
        }

        [Fact]
        public void LargeClockJump_IsDiscardedAsStall()
        {
            var timer = new DeliveryActiveTimer();
            var t0 = new DateTime(2026, 9, 18, 10, 0, 0, DateTimeKind.Utc);

            timer.Update(true, t0);
            timer.Update(true, t0.AddSeconds(2));
            Assert.Equal(TimeSpan.FromSeconds(2), timer.GetElapsed(t0.AddSeconds(2)));

            // Huge jump (e.g. system sleep 30 minutes)
            var tSleep = t0.AddSeconds(2).AddMinutes(30);
            timer.Update(true, tSleep);

            // The 30 minute jump should be rejected, timer remains ~2 seconds
            Assert.Equal(TimeSpan.FromSeconds(2), timer.GetElapsed(tSleep));

            // Subsequent normal tick advances normally
            timer.Update(true, tSleep.AddSeconds(1));
            Assert.Equal(TimeSpan.FromSeconds(3), timer.GetElapsed(tSleep.AddSeconds(1)));
        }

        [Fact]
        public void PersistenceAndRecovery_AcrossWidgetRestarts()
        {
            // Simulate Widget Run 1
            var timer1 = new DeliveryActiveTimer();
            var t0 = new DateTime(2026, 9, 18, 10, 0, 0, DateTimeKind.Utc);

            timer1.Update(true, t0);
            // 10 ticks of 5 seconds = 50 seconds
            var cur = t0;
            for (int i = 0; i < 10; i++)
            {
                cur = cur.AddSeconds(5);
                timer1.Update(true, cur);
            }
            Assert.Equal(TimeSpan.FromSeconds(50), timer1.GetElapsed(cur));

            // Widget exits: pauses and flushes state
            timer1.Update(false, cur);
            long savedTicks = timer1.GetTicks();
            Assert.Equal(TimeSpan.FromSeconds(50).Ticks, savedTicks);

            // Simulate Widget Run 2 (Restart)
            var timer2 = new DeliveryActiveTimer();
            timer2.Restore(savedTicks);
            Assert.Equal(TimeSpan.FromSeconds(50), timer2.Elapsed);
            Assert.False(timer2.IsRunning);

            // Player resumes driving in Run 2
            var tRestart = cur.AddHours(2); // Restarted 2 hours later
            timer2.Update(true, tRestart);
            timer2.Update(true, tRestart.AddSeconds(10));

            // Total should be 50s + 10s = 60s
            Assert.Equal(TimeSpan.FromSeconds(60), timer2.GetElapsed(tRestart.AddSeconds(10)));
        }

        [Fact]
        public void Flush_CapturesPendingDurationWithoutStopping()
        {
            var timer = new DeliveryActiveTimer();
            var t0 = new DateTime(2026, 9, 18, 10, 0, 0, DateTimeKind.Utc);

            timer.Update(true, t0);
            var t1 = t0.AddSeconds(4);
            timer.Flush(t1);

            Assert.Equal(TimeSpan.FromSeconds(4), timer.GetElapsed(t1));
            Assert.True(timer.IsRunning);

            // Another tick
            timer.Update(true, t1.AddSeconds(3));
            Assert.Equal(TimeSpan.FromSeconds(7), timer.GetElapsed(t1.AddSeconds(3)));
        }

        [Fact]
        public void Reset_ClearsAllAccumulatedTime()
        {
            var timer = new DeliveryActiveTimer();
            var t0 = new DateTime(2026, 9, 18, 10, 0, 0, DateTimeKind.Utc);
            timer.Update(true, t0);
            timer.Update(true, t0.AddSeconds(10));
            Assert.Equal(TimeSpan.FromSeconds(10), timer.GetElapsed(t0.AddSeconds(10)));

            timer.Reset();
            Assert.Equal(TimeSpan.Zero, timer.Elapsed);
            Assert.False(timer.IsRunning);
        }

        [Fact]
        public void Scenario_Drive30Min_Stand10Min_CloseGame_24HoursSleep_ResumeDrive_CalculatesCorrectDuration()
        {
            var timer = new DeliveryActiveTimer();
            var t0 = new DateTime(2026, 9, 15, 12, 0, 0, DateTimeKind.Utc);

            // 1. Delivery starts
            timer.Update(true, t0);

            // 2. Drives for 30 minutes (simulated in small intervals <= 10s)
            var current = t0;
            for (int i = 0; i < 180; i++) // 180 * 10s = 30 minutes
            {
                current = current.AddSeconds(10);
                timer.Update(true, current);
            }
            Assert.Equal(TimeSpan.FromMinutes(30), timer.GetElapsed(current));

            // 3. Stands still for 10 minutes (unpaused, engine idling at rest stop)
            for (int i = 0; i < 60; i++) // 60 * 10s = 10 minutes
            {
                current = current.AddSeconds(10);
                timer.Update(true, current);
            }
            Assert.Equal(TimeSpan.FromMinutes(40), timer.GetElapsed(current));

            // 4. Closes ETS2: Update(false) flushes delta and stops timer
            timer.Update(false, current);
            Assert.False(timer.IsRunning);
            Assert.Equal(TimeSpan.FromMinutes(40), timer.Elapsed);

            // 5. Job state saved: save ticks
            long savedTicks = timer.GetTicks();
            Assert.Equal(TimeSpan.FromMinutes(40).Ticks, savedTicks);

            // 6. ResetDisplay wipes in-memory timer
            timer.Reset();
            Assert.Equal(TimeSpan.Zero, timer.Elapsed);

            // 7. 24 hours pass with game and computer closed
            var nextDay = current.AddHours(24);

            // 8. Player starts ETS2 next day, job restored from file
            timer.Restore(savedTicks);
            Assert.Equal(TimeSpan.FromMinutes(40), timer.Elapsed);
            Assert.False(timer.IsRunning);

            // 9. Player resumes delivery and drives for 15 minutes
            current = nextDay;
            timer.Update(true, current);
            for (int i = 0; i < 90; i++) // 90 * 10s = 15 minutes
            {
                current = current.AddSeconds(10);
                timer.Update(true, current);
            }

            // 10. Completed delivery: must be 40m + 15m = 55 minutes, NOT 24 hours + 55 minutes!
            timer.Flush(current);
            Assert.Equal(TimeSpan.FromMinutes(55), timer.GetElapsed(current));
        }
    }
}
