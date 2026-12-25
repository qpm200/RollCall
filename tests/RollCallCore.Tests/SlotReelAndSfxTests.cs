using System;
using System.IO;
using System.IO.Compression;
using System.Text;
using RollCallApp.WinUI3.Motion;
using RollCallSetupBootstrapper;
using Xunit;

namespace RollCallCore.Tests
{
    public sealed class SlotReelAndSfxTests
    {
        [Fact]
        public void SlotReelPhysics_EasingCurvesAreBoundedAndMonotonic()
        {
            Assert.Equal(0.0, SlotReelPhysics.MagneticMergeEase(0.0), 6);
            Assert.Equal(1.0, SlotReelPhysics.MagneticMergeEase(1.0), 6);
            Assert.Equal(0.0, SlotReelPhysics.FissionEase(0.0), 6);
            Assert.Equal(1.0, SlotReelPhysics.FissionEase(1.0), 6);

            double prevMerge = 0.0;
            double prevFission = 0.0;
            for (int i = 1; i <= 20; i++)
            {
                double t = i / 20.0;
                double m = SlotReelPhysics.MagneticMergeEase(t);
                double f = SlotReelPhysics.FissionEase(t);
                Assert.True(m >= prevMerge - 1e-6);
                Assert.True(f >= prevFission - 1e-6);
                prevMerge = m;
                prevFission = f;
            }
        }

        [Fact]
        public void SlotReelPhysics_InhaleProducesSmoothAnticipationAndCruiseVelocity()
        {
            var start = SlotReelPhysics.EvaluateInhale(0.0, 14.0);
            Assert.Equal(0.0, start.DeltaCells, 6);
            Assert.Equal(0.0, start.VelocityCellsPerSec, 6);

            // Around u = 0.39 the reel inhales slightly backward (negative delta)
            var inhaleMid = SlotReelPhysics.EvaluateInhale(0.39, 14.0);
            Assert.True(inhaleMid.DeltaCells < 0.0);

            // At u = 1.0 velocity matches cruiseSpeed seamlessly (C1 continuity)
            var end = SlotReelPhysics.EvaluateInhale(1.0, 14.0);
            Assert.Equal(14.0, end.VelocityCellsPerSec, 3);
            Assert.True(end.DeltaCells > 0.0);
        }

        [Fact]
        public void SlotReelPhysics_UnderdampedSpringConvergesWithGentleOvershoot()
        {
            double pos = 12.3;
            double vel = 13.5;
            int target = SlotReelPhysics.ChooseNameStopTargetCell(pos, vel);
            Assert.True(target >= pos + 1.5);

            var coeff = SlotReelPhysics.ComputeSpringCoefficients(pos, vel, target);
            double d0 = SlotReelPhysics.EvaluateSpringDisplacement(0.0, coeff.A, coeff.B);
            Assert.Equal(pos - target, d0, 6);

            double maxPositiveOvershoot = 0.0;
            for (int step = 1; step <= 120; step++)
            {
                double t = step * 0.01;
                double disp = SlotReelPhysics.EvaluateSpringDisplacement(t, coeff.A, coeff.B);
                if (disp > maxPositiveOvershoot)
                {
                    maxPositiveOvershoot = disp;
                }
            }

            // Gentle overshoot (~3px out of 54px cell -> ~0.01..0.15 cells)
            Assert.True(maxPositiveOvershoot > 0.005 && maxPositiveOvershoot < 0.25);

            // Settles cleanly near 0 by 0.9s
            double settled = SlotReelPhysics.EvaluateSpringDisplacement(0.9, coeff.A, coeff.B);
            Assert.True(Math.Abs(settled) < 0.01);
        }

        [Fact]
        public void SlotReelPhysics_DigitTargetMatchesRequestedModuloAndSlotsAreSymmetric()
        {
            int target = SlotReelPhysics.ChooseDigitStopTargetCell(48.3, 12.0, 0);
            Assert.Equal(0, target % 10);
            Assert.True(target >= 50);

            double[] xs5 = SlotReelPhysics.ComputeCenteredSlotPositions(new[] { 74.0, 74.0, 30.0, 74.0, 66.0 });
            Assert.Equal(5, xs5.Length);
            double leftEdge = xs5[0] - 37.0;
            double rightEdge = xs5[4] + 33.0;
            Assert.Equal(0.0, leftEdge + rightEdge, 6);
        }

        [Fact]
        public void SfxOverlay_AppendVerifyAndExtractRoundTripSucceeds()
        {
            string workDir = Path.Combine(Path.GetTempPath(), "rollcall-sfx-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(workDir);
            try
            {
                string stubPath = Path.Combine(workDir, "stub.exe");
                string payloadSrc = Path.Combine(workDir, "src");
                string zipPath = Path.Combine(workDir, "payload.zip");
                string outExe = Path.Combine(workDir, "RollCall-WinUI3-Setup-x64.exe");
                string extractDir = Path.Combine(workDir, "extracted");

                File.WriteAllBytes(stubPath, Encoding.ASCII.GetBytes("MZ-FAKE-PE-STUB-HEADER-0123456789"));
                Directory.CreateDirectory(Path.Combine(payloadSrc, "Assets"));
                File.WriteAllText(Path.Combine(payloadSrc, "随机点名助手.txt"), "苏玉婷\n董瑞\n", new UTF8Encoding(false));
                File.WriteAllBytes(Path.Combine(payloadSrc, "Assets", "app.ico"), new byte[] { 0, 0, 1, 0, 42, 99 });

                ZipFile.CreateFromDirectory(payloadSrc, zipPath, CompressionLevel.Optimal, includeBaseDirectory: false);
                SfxOverlay.AppendPayload(stubPath, zipPath, outExe);

                Assert.True(SfxOverlay.TryReadPayloadBounds(outExe, out long offset, out long length));
                Assert.Equal(new FileInfo(stubPath).Length, offset);
                Assert.Equal(new FileInfo(zipPath).Length, length);

                Assert.True(SfxOverlay.TryExtractPayload(outExe, extractDir));
                Assert.Equal("苏玉婷\n董瑞\n", File.ReadAllText(Path.Combine(extractDir, "随机点名助手.txt"), Encoding.UTF8));
                Assert.Equal(new byte[] { 0, 0, 1, 0, 42, 99 }, File.ReadAllBytes(Path.Combine(extractDir, "Assets", "app.ico")));

                // Plain stub without overlay must cleanly return false
                Assert.False(SfxOverlay.TryReadPayloadBounds(stubPath, out _, out _));
            }
            finally
            {
                try { Directory.Delete(workDir, recursive: true); } catch { }
            }
        }

        [Fact]
        public void SlotReelPhysics_ClampsInvalidSpringParametersWithoutNaN()
        {
            var cCrit = SlotReelPhysics.ComputeSpringCoefficients(10.0, 12.0, 13, zeta: 1.0, omega: 9.2);
            double dCrit = SlotReelPhysics.EvaluateSpringDisplacement(0.2, cCrit.A, cCrit.B, zeta: 1.0, omega: 9.2);
            Assert.False(double.IsNaN(dCrit));
            Assert.False(double.IsInfinity(dCrit));

            var cOver = SlotReelPhysics.ComputeSpringCoefficients(10.0, 12.0, 13, zeta: 1.8, omega: 0.0);
            double dOver = SlotReelPhysics.EvaluateSpringDisplacement(-0.5, cOver.A, cOver.B, zeta: 1.8, omega: 0.0);
            Assert.False(double.IsNaN(dOver));
            Assert.False(double.IsInfinity(dOver));

            var cNan = SlotReelPhysics.ComputeSpringCoefficients(double.NaN, double.PositiveInfinity, 13, zeta: double.NaN, omega: double.NaN);
            double dNan = SlotReelPhysics.EvaluateSpringDisplacement(double.NaN, cNan.A, cNan.B, zeta: double.NaN, omega: double.NaN);
            Assert.False(double.IsNaN(dNan));
            Assert.False(double.IsInfinity(dNan));

            Assert.Equal(1.0, SlotReelPhysics.Smoothstep(0.5, 0.5, 0.5), 6);
            Assert.Equal(0.0, SlotReelPhysics.Smoothstep(0.5, 0.5, 0.4), 6);
        }

        [Fact]
        public void SlotReelPhysics_DeveloperCollisionGeometryAndImpactDeformationAreBoundedAndSymmetric()
        {
            // Pre-impact 6 slots ("开发者" + "陈消元") are flush & symmetric around x = 0
            double[] pre = SlotReelPhysics.ComputeDeveloperPreImpactXs();
            Assert.Equal(6, pre.Length);
            Assert.Equal(0.0, pre[0] + pre[5], 6);
            Assert.Equal(SlotReelPhysics.DeveloperCharSlotWidth, pre[3] - pre[2], 6);

            // Final 7 slots ("开发者：陈消元") have centered colon at 0 and fit comfortably inside 300 DIP card
            double[] finalXs = SlotReelPhysics.ComputeDeveloperFinalXs();
            Assert.Equal(7, finalXs.Length);
            Assert.Equal(0.0, finalXs[3], 6);
            Assert.Equal(0.0, finalXs[0] + finalXs[6], 6);
            double totalWidth = (finalXs[6] + SlotReelPhysics.DeveloperCharSlotWidth / 2.0)
                - (finalXs[0] - SlotReelPhysics.DeveloperCharSlotWidth / 2.0);
            Assert.Equal(276.0, totalWidth, 6);
            Assert.True(finalXs[2] < pre[2] && finalXs[4] > pre[3]);

            // Slide-in ease is fast-to-slow braking with non-zero residual speed at t = 1 (failed braking)
            Assert.Equal(0.0, SlotReelPhysics.EvaluateSlideInEase(0.0), 6);
            Assert.Equal(1.0, SlotReelPhysics.EvaluateSlideInEase(1.0), 6);
            double startSlope = (SlotReelPhysics.EvaluateSlideInEase(0.01) - 0.0) / 0.01;
            double endSlope = (1.0 - SlotReelPhysics.EvaluateSlideInEase(0.99)) / 0.01;
            Assert.True(startSlope > endSlope);
            Assert.True(endSlope > 0.35);
            double prevEase = 0.0;
            for (int i = 1; i <= 20; i++)
            {
                double cur = SlotReelPhysics.EvaluateSlideInEase(i / 20.0);
                Assert.True(cur >= prevEase - 1e-6);
                prevEase = cur;
            }

            // Struck group impact deformation starts neutral, pushes left with squash/skew at peak, rebounds, and settles
            var atZero = SlotReelPhysics.EvaluateImpactDeformation(0.0, -15.0, 0.23, -10.0, 0.75);
            Assert.Equal(0.0, atZero.OffsetX, 6);
            Assert.Equal(1.0, atZero.ScaleX, 6);
            Assert.Equal(1.0, atZero.ScaleY, 6);
            Assert.Equal(0.0, atZero.SkewDeg, 6);

            var atPeak = SlotReelPhysics.EvaluateImpactDeformation(0.058, -15.0, 0.23, -10.0, 0.75);
            Assert.True(atPeak.OffsetX < -13.0);
            Assert.True(atPeak.ScaleX < 0.80);
            Assert.True(atPeak.ScaleY > 1.15);
            Assert.True(atPeak.SkewDeg < -8.0);

            var atRebound = SlotReelPhysics.EvaluateImpactDeformation(0.21, -15.0, 0.23, -10.0, 0.75);
            Assert.True(atRebound.OffsetX > 0.0);
            Assert.True(atRebound.ScaleX > 1.0);

            var settled = SlotReelPhysics.EvaluateImpactDeformation(1.6, -15.0, 0.23, -10.0, 0.75);
            Assert.Equal(0.0, settled.OffsetX, 4);
            Assert.Equal(1.0, settled.ScaleX, 4);
            Assert.Equal(1.0, settled.ScaleY, 4);
            Assert.Equal(0.0, settled.SkewDeg, 4);

            // Incoming failed-braking group ("陈消元") starts C0-continuous at -penetration, crushes further left, then bounces right
            double pen = SlotReelPhysics.DeveloperContactPenetrationX;
            var crashStart = SlotReelPhysics.EvaluateIncomingCrashDeformation(0.0, pen, -29.0, 0.22, -9.5);
            Assert.Equal(-pen, crashStart.OffsetX, 6);

            var crashPeak = SlotReelPhysics.EvaluateIncomingCrashDeformation(0.055, pen, -29.0, 0.22, -9.5);
            Assert.True(crashPeak.OffsetX < -pen - 8.0);
            Assert.True(crashPeak.ScaleX < 0.82);
            Assert.True(crashPeak.ScaleY > 1.12);
            Assert.True(crashPeak.SkewDeg < -7.0);

            var crashBounce = SlotReelPhysics.EvaluateIncomingCrashDeformation(0.20, pen, -29.0, 0.22, -9.5);
            Assert.True(crashBounce.OffsetX > 3.0);

            // NaN / invalid inputs stay finite
            var safeNan = SlotReelPhysics.EvaluateImpactDeformation(double.NaN, double.PositiveInfinity, double.NaN, double.NegativeInfinity);
            Assert.False(double.IsNaN(safeNan.OffsetX) || double.IsNaN(safeNan.ScaleX) || double.IsNaN(safeNan.ScaleY) || double.IsNaN(safeNan.SkewDeg));

            var safeCrashNan = SlotReelPhysics.EvaluateIncomingCrashDeformation(double.NaN, double.NaN, double.PositiveInfinity, double.NaN, double.NaN);
            Assert.False(double.IsNaN(safeCrashNan.OffsetX) || double.IsNaN(safeCrashNan.ScaleX) || double.IsNaN(safeCrashNan.ScaleY) || double.IsNaN(safeCrashNan.SkewDeg));
        }

        [Fact]
        public void SfxOverlay_RejectsTamperedPayloadSha256()
        {
            string workDir = Path.Combine(Path.GetTempPath(), "rollcall-sfx-tamper-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(workDir);
            try
            {
                string stubPath = Path.Combine(workDir, "stub.exe");
                string payloadSrc = Path.Combine(workDir, "src");
                string zipPath = Path.Combine(workDir, "payload.zip");
                string outExe = Path.Combine(workDir, "setup.exe");
                string extractDir = Path.Combine(workDir, "out");

                File.WriteAllBytes(stubPath, Encoding.ASCII.GetBytes("MZ-STUB-DATA-0123456789"));
                Directory.CreateDirectory(payloadSrc);
                File.WriteAllText(Path.Combine(payloadSrc, "hello.txt"), "trusted payload", new UTF8Encoding(false));

                ZipFile.CreateFromDirectory(payloadSrc, zipPath);
                SfxOverlay.AppendPayload(stubPath, zipPath, outExe);

                Assert.True(SfxOverlay.TryReadPayloadBounds(outExe, out long offset, out long length));
                byte[] bytes = File.ReadAllBytes(outExe);
                bytes[offset + (length / 2)] ^= 0xFF;
                File.WriteAllBytes(outExe, bytes);

                Assert.Throws<InvalidDataException>(() => SfxOverlay.TryExtractPayload(outExe, extractDir));
                Assert.False(Directory.Exists(extractDir));
                Assert.False(File.Exists(Path.Combine(extractDir, "hello.txt")));
            }
            finally
            {
                try { Directory.Delete(workDir, recursive: true); } catch { }
            }
        }

        [Fact]
        public void SfxOverlay_RejectsZipSlipTraversalEntry()
        {
            string workDir = Path.Combine(Path.GetTempPath(), "rollcall-sfx-zipslip-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(workDir);
            try
            {
                string stubPath = Path.Combine(workDir, "stub.exe");
                string zipPath = Path.Combine(workDir, "evil.zip");
                string outExe = Path.Combine(workDir, "setup.exe");
                string extractDir = Path.Combine(workDir, "nested", "extract");

                File.WriteAllBytes(stubPath, Encoding.ASCII.GetBytes("MZ-STUB-DATA"));
                using (var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create))
                {
                    var entry = archive.CreateEntry("../escaped.txt");
                    using (var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false)))
                    {
                        writer.Write("pwned");
                    }
                }

                SfxOverlay.AppendPayload(stubPath, zipPath, outExe);

                Assert.Throws<InvalidDataException>(() => SfxOverlay.TryExtractPayload(outExe, extractDir));
                Assert.False(File.Exists(Path.Combine(workDir, "nested", "escaped.txt")));
            }
            finally
            {
                try { Directory.Delete(workDir, recursive: true); } catch { }
            }
        }

        [Fact]
        public void SfxOverlay_RejectsSameOutputPathAndTruncatedFiles()
        {
            string workDir = Path.Combine(Path.GetTempPath(), "rollcall-sfx-edge-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(workDir);
            try
            {
                string stubPath = Path.Combine(workDir, "stub.exe");
                string zipPath = Path.Combine(workDir, "payload.zip");
                File.WriteAllBytes(stubPath, new byte[16]);
                File.WriteAllBytes(zipPath, new byte[22]);

                Assert.Throws<InvalidOperationException>(() => SfxOverlay.AppendPayload(stubPath, zipPath, stubPath));
                Assert.Throws<InvalidOperationException>(() => SfxOverlay.AppendPayload(stubPath, zipPath, zipPath));

                string emptyFile = Path.Combine(workDir, "empty.bin");
                File.WriteAllBytes(emptyFile, Array.Empty<byte>());
                Assert.False(SfxOverlay.TryReadPayloadBounds(emptyFile, out _, out _));

                string shortFile = Path.Combine(workDir, "short.bin");
                File.WriteAllBytes(shortFile, new byte[SfxOverlay.FooterSize]);
                Assert.False(SfxOverlay.TryReadPayloadBounds(shortFile, out _, out _));
            }
            finally
            {
                try { Directory.Delete(workDir, recursive: true); } catch { }
            }
        }
    }
}
