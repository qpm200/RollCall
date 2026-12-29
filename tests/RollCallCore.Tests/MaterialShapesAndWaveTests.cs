using System;
using RollCallApp.WinUI3.Motion;
using Xunit;

namespace RollCallCore.Tests
{
    public class MaterialShapesAndWaveTests
    {
        [Fact]
        public void MaterialShapes_AllKindsAreBoundedPeriodicAndSmooth()
        {
            foreach (MaterialShapeKind kind in Enum.GetValues<MaterialShapeKind>())
            {
                double r0 = MaterialShapes.EvaluateRadius(kind, 0.0);
                double rTau = MaterialShapes.EvaluateRadius(kind, Math.PI * 2.0);
                Assert.InRange(Math.Abs(r0 - rTau), 0.0, 1e-6);

                for (int i = 0; i < 120; i++)
                {
                    double theta = (i / 120.0) * Math.PI * 2.0;
                    double r = MaterialShapes.EvaluateRadius(kind, theta);
                    Assert.InRange(r, 0.65, 1.20);
                }
            }
        }

        [Fact]
        public void MaterialShapes_InterpolatedPolygon_NeverDegeneratesBetweenAnyTwoShapes()
        {
            foreach (MaterialShapeKind from in MaterialShapes.InteractiveBadgeCycle)
            {
                foreach (MaterialShapeKind to in MaterialShapes.DialLockSequence)
                {
                    ShapePoint[] pts = MaterialShapes.BuildInterpolatedPolygon(
                        from, to, morphProgress: 0.5, rotationRad: 0.3,
                        centerX: 50.0, centerY: 50.0, baseRadius: 20.0, pointCount: 84);

                    Assert.Equal(84, pts.Length);
                    foreach (ShapePoint p in pts)
                    {
                        double dist = Math.Sqrt((p.X - 50.0) * (p.X - 50.0) + (p.Y - 50.0) * (p.Y - 50.0));
                        Assert.InRange(dist, 12.0, 26.0);
                    }
                }
            }
        }

        [Fact]
        public void WavyCurveMath_ZeroAmplitude_DegeneratesToFlatHorizontalLine()
        {
            ShapePoint[] line = WavyCurveMath.BuildWavePolyline(
                startX: 10.0, endX: 210.0, centerY: 12.0,
                amplitude: 0.0, spatialFrequency: 0.05, phaseRad: 1.7);

            Assert.True(line.Length >= 2);
            Assert.Equal(10.0, line[0].X, 5);
            Assert.Equal(210.0, line[^1].X, 5);
            foreach (ShapePoint p in line)
            {
                Assert.Equal(12.0, p.Y, 6);
            }
        }

        [Theory]
        [InlineData(0.0)]
        [InlineData(0.25)]
        [InlineData(0.60)]
        [InlineData(1.0)]
        public void WavyCurveMath_LinearProgress_RespectsBoundsAndGap(double progress)
        {
            WavyProgressLayout layout = WavyCurveMath.BuildLinearProgress(
                totalWidth: 160.0, height: 14.0, progress: progress,
                amplitude: 2.8, phaseRad: 0.9);

            Assert.InRange(layout.StopDotCenterX, 0.0, 160.0);
            if (progress <= 0.0)
            {
                Assert.Empty(layout.FilledWavePoints);
                Assert.True(layout.HasRemainingTrack);
            }
            else
            {
                Assert.NotEmpty(layout.FilledWavePoints);
                foreach (ShapePoint p in layout.FilledWavePoints)
                {
                    Assert.InRange(p.X, 0.0, 160.0);
                    Assert.InRange(p.Y, 0.0, 14.0);
                }

                if (layout.HasRemainingTrack)
                {
                    double fillEnd = layout.FilledWavePoints[^1].X;
                    Assert.True(layout.TrackStartX > fillEnd + 2.0);
                    Assert.True(layout.TrackEndX > layout.TrackStartX);
                    Assert.True(layout.StopDotCenterX > layout.TrackEndX);
                }
            }
        }

        [Fact]
        public void Md3SpringState_AllPresetsConvergeCleanlyWithoutDiverging()
        {
            Md3SpringSpec[] specs = new[]
            {
                Md3SpringState.SpatialFast,
                Md3SpringState.SpatialDefault,
                Md3SpringState.ShapeMorph,
                Md3SpringState.WaveAmplitude
            };

            foreach (Md3SpringSpec spec in specs)
            {
                var spring = new Md3SpringState(spec, 0.0) { Target = 1.0 };
                double maxSeen = 0.0;
                for (int i = 0; i < 240; i++)
                {
                    double v = spring.Step(1.0 / 60.0);
                    maxSeen = Math.Max(maxSeen, v);
                    Assert.False(double.IsNaN(v) || double.IsInfinity(v));
                }

                Assert.InRange(spring.Value, 0.999, 1.001);
                Assert.True(spring.IsSettled(1e-3, 1e-2));
                Assert.InRange(maxSeen, 1.0, 1.15);
            }
        }
    }
}
