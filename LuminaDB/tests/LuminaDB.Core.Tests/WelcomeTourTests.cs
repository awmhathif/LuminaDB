using System;
using System.IO;
using LuminaDB.Core.Admin;
using Xunit;

namespace LuminaDB.Core.Tests
{
    public sealed class WelcomeTourTests
    {
        [Fact]
        public void NormalFirstOpenOffersTourButPreviouslySeenDoesNot()
        {
            Assert.True(WelcomeTour.ShouldOffer(false, false, false, null));
            Assert.True(WelcomeTour.ShouldOffer(false, false, false, Array.Empty<string>()));
            Assert.False(WelcomeTour.ShouldOffer(true, false, false, Array.Empty<string>()));
        }

        [Theory]
        [InlineData("--minimized")]
        [InlineData("--SMOKE")]
        [InlineData("--quit")]
        public void BackgroundLaunchDoesNotOfferTour(string option) =>
            Assert.False(WelcomeTour.ShouldOffer(false, false, false, new[] { option }));

        [Fact]
        public void DoesNotInterruptOffscreenOrDirectFileOpen()
        {
            Assert.False(WelcomeTour.ShouldOffer(false, true, false, null));
            Assert.False(WelcomeTour.ShouldOffer(false, false, true, null));
        }

        [Fact]
        public void SixCardsSupportBackAndDoneWithoutWrapping()
        {
            var tour = new WelcomeTour();
            Assert.Equal(6, WelcomeTour.CardCount);
            tour.Back();
            Assert.False(tour.CanGoBack);
            Assert.Equal(0, tour.Position);
            for (int i = 1; i < 6; i++)
            {
                tour.Advance();
                Assert.Equal(i, tour.Position);
                Assert.True(tour.CanGoBack);
                Assert.False(tour.Finished);
            }
            Assert.True(tour.IsLast);
            tour.Back();
            Assert.Equal(4, tour.Position);
            tour.Advance();
            tour.Advance();
            tour.Back();
            tour.Advance();
            Assert.Equal(5, tour.Position);
            Assert.True(tour.Finished);
        }

        [Fact]
        public void DismissalFlagSurvivesRestartAndDoesNotChangeQuickTips()
        {
            var root = Path.Combine(Path.GetTempPath(), "LuminaWelcomeTest-" + Guid.NewGuid().ToString("N"));
            var app = new AppPaths(root);
            try
            {
                Directory.CreateDirectory(app.Config);
                File.WriteAllText(AppSettings.FileFor(app), "{\"HideTips\":true,\"DatabasePort\":3344}");
                var settings = AppSettings.Load(app);
                Assert.False(settings.OnboardingSeen);
                settings.OnboardingSeen = true;
                settings.Save(app);
                var after = AppSettings.Load(new AppPaths(root));
                Assert.True(after.OnboardingSeen);
                Assert.True(after.HideTips);
                Assert.Equal(3344, after.DatabasePort);
            }
            finally
            {
                File.Delete(AppSettings.FileFor(app));
                Directory.Delete(app.Config);
                Directory.Delete(root);
            }
        }
    }
}
