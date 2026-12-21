using System.Diagnostics;
using NewStart.Effects;

namespace NewStart.Tests
{
    public class SlideMotionTests
    {
        private static long Ticks(double ms) => (long)(ms * Stopwatch.Frequency / 1000);

        [Theory]
        [InlineData(340, 290, 70, 220, double.PositiveInfinity)]
        [InlineData(340, 200, 120, 80, double.PositiveInfinity)]
        [InlineData(800, 290, 70, 220, 2.4)]
        [InlineData(5, 260, 90, 170, 2.4)]
        public void It_goes_the_whole_way_without_turning_back_or_jumping(
            double distance, double ms, double accel, double land, double fastest)
        {
            var motion = new SlideMotion(distance, ms, accel, land, fastest);
            double last = 0;

            for (double t = 0; t <= motion.DurationMs + 1; t += 0.5)
            {
                double at = motion.PositionAt(t);
                Assert.InRange(at - last, -1e-9, motion.TopSpeed * 0.5 + 1e-9);
                last = at;
            }

            Assert.Equal(distance, last, 6);
        }

        [Fact]
        public void The_speed_never_changes_suddenly()
        {
            var motion = new SlideMotion(800, 290, 70, 220, fastest: 2.4);

            for (double t = 0; t <= motion.DurationMs + 1; t += 1)
                Assert.InRange(Math.Abs(motion.SpeedAt(t + 1) - motion.SpeedAt(t)), 0, 2.4 * 0.025);
        }

        [Fact]
        public void A_speed_limit_makes_it_longer_not_faster()
        {
            Assert.Equal(290, new SlideMotion(340, 290, 70, 220, 10).DurationMs, 6);

            var limited = new SlideMotion(800, 290, 70, 220, fastest: 2.4);
            Assert.Equal(2.4, limited.TopSpeed, 6);
            Assert.True(limited.DurationMs > 290);
        }

        [Fact]
        public void Nowhere_to_go_takes_no_time()
        {
            var motion = new SlideMotion(0, 290, 70, 220);
            Assert.Equal(0, motion.DurationMs);
            Assert.Equal(0, motion.PositionAt(10));
        }

        [Fact]
        public void Uneven_wake_ups_still_make_even_steps()
        {
            var clock = new SlideClock();
            double[] stamps = { 100, 110.8, 119.5, 130.4, 150.2 };   // a refresh every 10ms, one missed
            double[] wanted = { 10, 20, 30, 40, 60 };

            for (int i = 0; i < stamps.Length; i++)
            {
                clock.Advance(Ticks(stamps[i]), 10);
                Assert.Equal(wanted[i], clock.ElapsedMs, 6);
            }
        }

        [Fact]
        public void A_stall_or_a_held_step_is_not_made_up_for()
        {
            var clock = new SlideClock();
            clock.Advance(Ticks(100), 10);
            clock.Advance(Ticks(300), 10);
            Assert.Equal(35, clock.ElapsedMs, 6);

            clock.Hold(Ticks(310));
            clock.Advance(Ticks(320), 10);
            Assert.Equal(45, clock.ElapsedMs, 6);
        }
    }
}
