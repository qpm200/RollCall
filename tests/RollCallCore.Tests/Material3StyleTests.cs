using System;
using RollCallApp.WinUI3.Motion;
using RollCallApp.WinUI3.Styling;
using Xunit;

namespace RollCallCore.Tests
{
    public class Material3StyleTests
    {
        [Theory]
        [InlineData(null, AppUiStyle.WinUI)]
        [InlineData("", AppUiStyle.WinUI)]
        [InlineData("WinUI", AppUiStyle.WinUI)]
        [InlineData("Material3", AppUiStyle.Material3)]
        [InlineData("md3", AppUiStyle.Material3)]
        [InlineData("android", AppUiStyle.Material3)]
        [InlineData("unknown", AppUiStyle.WinUI)]
        public void ParseStyle_HandlesValidAndFallbackValues(string input, AppUiStyle expected)
        {
            Assert.Equal(expected, UiStyleHelper.ParseStyle(input));
        }

        [Theory]
        [InlineData(null, MonetSeedPreset.System)]
        [InlineData("System", MonetSeedPreset.System)]
        [InlineData("PixelBlue", MonetSeedPreset.PixelBlue)]
        [InlineData("sage", MonetSeedPreset.Sage)]
        [InlineData("Lavender", MonetSeedPreset.Lavender)]
        [InlineData("sand", MonetSeedPreset.Sand)]
        [InlineData("slate", MonetSeedPreset.Slate)]
        [InlineData("invalid", MonetSeedPreset.System)]
        public void ParseMonetSeed_HandlesValidAndFallbackValues(string input, MonetSeedPreset expected)
        {
            Assert.Equal(expected, UiStyleHelper.ParseMonetSeed(input));
        }

        [Fact]
        public void UiStyleHelper_RoundTripsAllEnums()
        {
            foreach (AppUiStyle style in Enum.GetValues<AppUiStyle>())
            {
                string serialized = UiStyleHelper.ToSettingValue(style);
                Assert.Equal(style, UiStyleHelper.ParseStyle(serialized));
                Assert.False(string.IsNullOrWhiteSpace(UiStyleHelper.GetStyleDisplayName(style)));
            }

            foreach (MonetSeedPreset preset in Enum.GetValues<MonetSeedPreset>())
            {
                string serialized = UiStyleHelper.ToSettingValue(preset);
                Assert.Equal(preset, UiStyleHelper.ParseMonetSeed(serialized));
                Assert.False(string.IsNullOrWhiteSpace(UiStyleHelper.GetMonetDisplayName(preset)));
            }
        }

        [Fact]
        public void MaterialMonetPalette_MeetsWcagContrastAcrossAllPresetsAndThemes()
        {
            foreach (MonetSeedPreset preset in Enum.GetValues<MonetSeedPreset>())
            {
                foreach (bool isDark in new[] { false, true })
                {
                    MonetPaletteColors palette = MaterialMonetPalette.Build(preset, isDark);

                    double textContrast = MaterialMonetPalette.ComputeContrastRatio(palette.OnSurface, palette.SurfaceLow);
                    double primaryContrast = MaterialMonetPalette.ComputeContrastRatio(palette.OnPrimary, palette.Primary);
                    double primaryContainerContrast = MaterialMonetPalette.ComputeContrastRatio(palette.OnPrimaryContainer, palette.PrimaryContainer);
                    double secondaryContainerContrast = MaterialMonetPalette.ComputeContrastRatio(palette.OnSecondaryContainer, palette.SecondaryContainer);
                    double tertiaryContainerContrast = MaterialMonetPalette.ComputeContrastRatio(palette.OnTertiaryContainer, palette.TertiaryContainer);

                    Assert.True(textContrast >= 7.0, $"{preset}/{isDark} OnSurface contrast too low: {textContrast:F2}");
                    Assert.True(primaryContrast >= 4.5, $"{preset}/{isDark} Primary contrast too low: {primaryContrast:F2}");
                    Assert.True(primaryContainerContrast >= 4.5, $"{preset}/{isDark} PrimaryContainer contrast too low: {primaryContainerContrast:F2}");
                    Assert.True(secondaryContainerContrast >= 4.5, $"{preset}/{isDark} SecondaryContainer contrast too low: {secondaryContainerContrast:F2}");
                    Assert.True(tertiaryContainerContrast >= 4.5, $"{preset}/{isDark} TertiaryContainer contrast too low: {tertiaryContainerContrast:F2}");
                }
            }
        }

        [Theory]
        [InlineData(255, 255, 255)] // pure white fallback
        [InlineData(0, 0, 0)]       // pure black fallback
        [InlineData(255, 240, 0)]   // extreme neon yellow
        [InlineData(255, 0, 128)]   // vivid magenta
        [InlineData(0, 120, 212)]   // Windows 11 blue
        public void MaterialMonetPalette_BuildFromExtremeSeeds_StaysAccessible(byte r, byte g, byte b)
        {
            var seed = ArgbColor.FromRgb(r, g, b);
            foreach (bool isDark in new[] { false, true })
            {
                MonetPaletteColors palette = MaterialMonetPalette.BuildFromSeed(seed, isDark);
                Assert.True(MaterialMonetPalette.ComputeContrastRatio(palette.OnSurface, palette.SurfaceLow) >= 7.0);
                Assert.True(MaterialMonetPalette.ComputeContrastRatio(palette.OnPrimary, palette.Primary) >= 4.5);
                Assert.True(MaterialMonetPalette.ComputeContrastRatio(palette.OnPrimaryContainer, palette.PrimaryContainer) >= 4.5);
                Assert.True(MaterialMonetPalette.ComputeContrastRatio(palette.OnTertiaryContainer, palette.TertiaryContainer) >= 4.5);
            }
        }

        [Fact]
        public void WindowMetrics_MainMd3KeepsEqualWidthForPureVerticalExpand()
        {
            WindowSizeDip compact = UiStyleWindowMetrics.GetMainWindowSize(AppUiStyle.Material3, expanded: false);
            WindowSizeDip expanded = UiStyleWindowMetrics.GetMainWindowSize(AppUiStyle.Material3, expanded: true);
            Assert.Equal(compact.Width, expanded.Width);
            Assert.True(expanded.Height > compact.Height + 200);
        }

        [Theory]
        [InlineData(56)]
        [InlineData(64)]
        [InlineData(84)]
        public void MaterialShapes_StaticLutMatchesAnalyticEvaluationWithin1e12(int pointCount)
        {
            var dest = new ShapePoint[pointCount];
            double cx = 48.0;
            double cy = 52.0;
            double baseRadius = 32.0;
            double rot = 0.73;
            double morphT = 0.37;

            foreach (MaterialShapeKind from in Enum.GetValues<MaterialShapeKind>())
            {
                MaterialShapeKind to = MaterialShapeKind.SoftBurst;
                MaterialShapes.FillInterpolatedPolygon(
                    dest, from, to, morphT, rot, cx, cy, baseRadius);

                double step = (Math.PI * 2.0) / pointCount;
                for (int i = 0; i < pointCount; i++)
                {
                    double theta = i * step;
                    double r0 = MaterialShapes.EvaluateRadius(from, theta);
                    double r1 = MaterialShapes.EvaluateRadius(to, theta);
                    double r = (r0 + (r1 - r0) * morphT) * baseRadius;
                    double expectedX = cx + Math.Cos(theta + rot) * r;
                    double expectedY = cy + Math.Sin(theta + rot) * r;
                    Assert.True(Math.Abs(dest[i].X - expectedX) < 1e-11, $"X mismatch at {from}/{i}");
                    Assert.True(Math.Abs(dest[i].Y - expectedY) < 1e-11, $"Y mismatch at {from}/{i}");
                }
            }
        }

        [Fact]
        public void WavyCurveMath_PeriodicShiftIsEquivalentToPhaseOffset()
        {
            const double wavelength = 24.0;
            double freq = (Math.PI * 2.0) / wavelength;
            double shiftPx = 9.25;
            double phaseRad = shiftPx * freq;

            // Sampling sin(x * freq - phaseRad) equals shifting a static curve sin((x - shiftPx) * freq)
            ShapePoint[] phased = WavyCurveMath.BuildWavePolyline(
                startX: 0.0,
                endX: 120.0,
                centerY: 8.0,
                amplitude: 2.2,
                spatialFrequency: freq,
                phaseRad: phaseRad,
                stepPx: 2.0);

            foreach (ShapePoint p in phased)
            {
                double tiledY = 8.0 + Math.Sin((p.X - shiftPx) * freq) * 2.2;
                Assert.True(Math.Abs(p.Y - tiledY) < 1e-12);
            }
        }
    }
}
