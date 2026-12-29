using System;
using ETSOverlay;
using Xunit;

namespace TruckSimWidget.Tests
{
    public class ReleaseNotesFormattingTests
    {
        [Fact]
        public void PreprocessReleaseNotes_WhenNullOrEmpty_ReturnsEmpty()
        {
            Assert.Equal(string.Empty, UpdateSuccessWindow.PreprocessReleaseNotes(null, "en"));
            Assert.Equal(string.Empty, UpdateSuccessWindow.PreprocessReleaseNotes(string.Empty, "en"));
            Assert.Equal(string.Empty, UpdateSuccessWindow.PreprocessReleaseNotes("   ", "en"));
        }

        [Fact]
        public void PreprocessReleaseNotes_StandardGitHubAlerts_TransformsToStyledBlockquotes()
        {
            string input = "> [!NOTE]\n> **Release Candidate:** This is a release candidate for v1.6.4.\n\n> [!IMPORTANT]\n> **Candidate Testing:** If you encounter any unexpected behavior.";

            string result = UpdateSuccessWindow.PreprocessReleaseNotes(input, "en");

            Assert.Contains("> ℹ️ **Note**", result);
            Assert.Contains("> **Release Candidate:** This is a release candidate for v1.6.4.", result);
            Assert.Contains("> 📢 **Important**", result);
            Assert.Contains("> **Candidate Testing:** If you encounter any unexpected behavior.", result);
        }

        [Fact]
        public void PreprocessReleaseNotes_DirectAlertsWithoutQuotePrefix_TransformsCorrectly()
        {
            string input = "[!NOTE] Release Candidate: This is a release candidate for v1.6.4. All planned features, optimizations, and bug fixes are complete.\n" +
                           "[!IMPORTANT] Candidate Testing: If you encounter any unexpected behavior during your trips, please let us know via our website or GitHub Issues.";

            string result = UpdateSuccessWindow.PreprocessReleaseNotes(input, "en");

            Assert.Contains("> ℹ️ **Note**", result);
            Assert.Contains("> Release Candidate: This is a release candidate for v1.6.4. All planned features, optimizations, and bug fixes are complete.", result);
            Assert.Contains("> 📢 **Important**", result);
            Assert.Contains("> Candidate Testing: If you encounter any unexpected behavior during your trips, please let us know via our website or GitHub Issues.", result);

            int noteIndex = result.IndexOf("> ℹ️ **Note**", StringComparison.Ordinal);
            int importantIndex = result.IndexOf("> 📢 **Important**", StringComparison.Ordinal);
            Assert.True(noteIndex >= 0);
            Assert.True(importantIndex > noteIndex);

            string between = result.Substring(noteIndex, importantIndex - noteIndex);
            Assert.True(between.Contains("\n\n") || between.Contains("\r\n\r\n"));
        }

        [Fact]
        public void PreprocessReleaseNotes_UkrainianLocalization_UsesUkrainianTitles()
        {
            string input = "[!NOTE] Інформація про реліз\n[!IMPORTANT] Тестування оновлення";

            string result = UpdateSuccessWindow.PreprocessReleaseNotes(input, "uk");

            Assert.Contains("> ℹ️ **Примітка**", result);
            Assert.Contains("> 📢 **Важливо**", result);
        }

        [Fact]
        public void PreprocessReleaseNotes_AllAlertTypes_Supported()
        {
            string input = "[!TIP] Try this out.\n[!WARNING] Danger ahead.\n[!CAUTION] Highly dangerous.";

            string resultEn = UpdateSuccessWindow.PreprocessReleaseNotes(input, "en");
            Assert.Contains("> 💡 **Tip**", resultEn);
            Assert.Contains("> ⚠️ **Warning**", resultEn);
            Assert.Contains("> 🛑 **Caution**", resultEn);

            string resultUk = UpdateSuccessWindow.PreprocessReleaseNotes(input, "uk");
            Assert.Contains("> 💡 **Порада**", resultUk);
            Assert.Contains("> ⚠️ **Попередження**", resultUk);
            Assert.Contains("> 🛑 **Увага**", resultUk);
        }

        [Fact]
        public void PreprocessReleaseNotes_InsideCodeBlock_NotTransformed()
        {
            string input = "```markdown\n[!NOTE] Should remain as code\n```";

            string result = UpdateSuccessWindow.PreprocessReleaseNotes(input, "en");

            Assert.DoesNotContain("> ℹ️ **Note**", result);
            Assert.Contains("[!NOTE] Should remain as code", result);
        }
    }
}
