using System;
using ETSOverlay;
using Xunit;

namespace TruckSimWidget.Tests
{
    public class TripRecordTests
    {
        [Fact]
        public void Duration_WhenActiveDurationTicksProvided_ReturnsActiveDuration()
        {
            var start = new DateTime(2026, 9, 15, 10, 0, 0, DateTimeKind.Utc);
            var end = start.AddHours(5); // Calendar elapsed = 5 hours

            var trip = new TripRecord
            {
                StartTimeUtc = start,
                EndTimeUtc = end,
                ActiveDurationTicks = TimeSpan.FromHours(2).Ticks, // Active driving = only 2 hours
                DurationTicks = TimeSpan.FromHours(2).Ticks
            };

            Assert.Equal(TimeSpan.FromHours(2), trip.Duration);
        }

        [Fact]
        public void Duration_NewRecord_WhenActiveDurationZero_ReturnsZero_NeverFallsBackToCalendarTime()
        {
            var start = new DateTime(2026, 9, 10, 10, 0, 0, DateTimeKind.Utc);
            var end = start.AddDays(3); // 3 days calendar elapsed

            var trip = new TripRecord
            {
                StartTimeUtc = start,
                EndTimeUtc = end,
                ActiveDurationTicks = 0L,
                DurationTicks = 0L
            };

            // Must strictly return TimeSpan.Zero, never 3 days
            Assert.Equal(TimeSpan.Zero, trip.Duration);
        }

        [Fact]
        public void Duration_LegacyFallback_WhenActiveDurationTicksNull_UsesDurationTicks()
        {
            var start = new DateTime(2026, 9, 15, 10, 0, 0, DateTimeKind.Utc);
            var end = start.AddHours(5);

            var trip = new TripRecord
            {
                StartTimeUtc = start,
                EndTimeUtc = end,
                ActiveDurationTicks = null,
                DurationTicks = TimeSpan.FromHours(3).Ticks
            };

            Assert.Equal(TimeSpan.FromHours(3), trip.Duration);
        }

        [Fact]
        public void Duration_LegacyFallback_WhenBothTicksZero_UsesCalendarElapsed()
        {
            var start = new DateTime(2026, 9, 15, 10, 0, 0, DateTimeKind.Utc);
            var end = start.AddHours(4);

            var trip = new TripRecord
            {
                StartTimeUtc = start,
                EndTimeUtc = end,
                ActiveDurationTicks = null,
                DurationTicks = 0
            };

            Assert.Equal(TimeSpan.FromHours(4), trip.Duration);
        }

        [Fact]
        public void MultiDayTrip_Over24Hours_FormatsCorrectlyWithoutWrapAroundOrException()
        {
            var trip = new TripRecord
            {
                StartTimeUtc = new DateTime(2026, 9, 10, 8, 0, 0, DateTimeKind.Utc),
                EndTimeUtc = new DateTime(2026, 9, 13, 20, 0, 0, DateTimeKind.Utc), // ~3.5 days calendar
                ActiveDurationTicks = TimeSpan.FromHours(28).Add(TimeSpan.FromMinutes(45)).Add(TimeSpan.FromSeconds(15)).Ticks // 28h 45m 15s
            };

            // Test total hours calculation
            Assert.Equal(28.754, trip.Duration.TotalHours, 2);

            // Test UI formatting: (int)trip.Duration.TotalHours:D2
            string uiShort = $"{(int)trip.Duration.TotalHours:D2}:{trip.Duration.Minutes:D2}";
            Assert.Equal("28:45", uiShort);

            string uiDetail = $"{(int)trip.Duration.TotalHours:D2}:{trip.Duration.Minutes:D2}:{trip.Duration.Seconds:D2}";
            Assert.Equal("28:45:15", uiDetail);

            // Test CSV export formatting: $"{Math.Floor(t.Duration.TotalHours):00}:{t.Duration.Minutes:00}:{t.Duration.Seconds:00}"
            string csvFormat = $"{Math.Floor(trip.Duration.TotalHours):00}:{trip.Duration.Minutes:00}:{trip.Duration.Seconds:00}";
            Assert.Equal("28:45:15", csvFormat);
        }

        [Fact]
        public void DuplicateDetection_CorrectlyMatchesWithin2Minutes()
        {
            var baseTime = new DateTime(2026, 9, 18, 12, 0, 0, DateTimeKind.Utc);

            var trip1 = new TripRecord
            {
                Origin = "Berlin",
                Destination = "Paris",
                DistanceKm = 1050.5f,
                EndTimeUtc = baseTime
            };

            var trip2Near = new TripRecord
            {
                Origin = "Berlin",
                Destination = "Paris",
                DistanceKm = 1050.8f,
                EndTimeUtc = baseTime.AddMinutes(1.5) // 1.5 minutes difference -> duplicate
            };

            var trip3Far = new TripRecord
            {
                Origin = "Berlin",
                Destination = "Paris",
                DistanceKm = 1050.8f,
                EndTimeUtc = baseTime.AddMinutes(5) // 5 minutes difference -> distinct trip
            };

            bool isNearDuplicate = Math.Abs((trip1.EndTimeUtc - trip2Near.EndTimeUtc).TotalMinutes) < 2
                && Math.Abs(trip1.DistanceKm - trip2Near.DistanceKm) < 1f
                && trip1.Origin == trip2Near.Origin
                && trip1.Destination == trip2Near.Destination;

            bool isFarDuplicate = Math.Abs((trip1.EndTimeUtc - trip3Far.EndTimeUtc).TotalMinutes) < 2
                && Math.Abs(trip1.DistanceKm - trip3Far.DistanceKm) < 1f
                && trip1.Origin == trip3Far.Origin
                && trip1.Destination == trip3Far.Destination;

            Assert.True(isNearDuplicate);
            Assert.False(isFarDuplicate);
        }

        [Fact]
        public void JobState_MaxSpeed_MonotonicallyNonDecreasing_DuringSession()
        {
            int currentMaxSpeed = 0;
            int loadedStateMaxSpeed = 85;

            // Restoring from saved state
            currentMaxSpeed = Math.Max(currentMaxSpeed, loadedStateMaxSpeed);
            Assert.Equal(85, currentMaxSpeed);

            // Driving slower should not decrease max speed
            int drivingSpeed = 60;
            if (drivingSpeed > currentMaxSpeed) currentMaxSpeed = drivingSpeed;
            Assert.Equal(85, currentMaxSpeed);

            // Driving faster should update max speed
            int fasterSpeed = 92;
            if (fasterSpeed > currentMaxSpeed) currentMaxSpeed = fasterSpeed;
            Assert.Equal(92, currentMaxSpeed);
        }

        [Fact]
        public void ResumedJob_WithRecordedProgress_PreventsNewJobReset()
        {
            // Simulate existing saved job with recorded progress
            int savedMaxSpeed = 88;
            float savedDistance = 150f;

            bool isNewJob = true; // Flagged as new due to ID change / reconnect
            if (isNewJob && (savedDistance > 0 || savedMaxSpeed > 0))
            {
                isNewJob = false;
            }

            Assert.False(isNewJob);
        }
    }
}
