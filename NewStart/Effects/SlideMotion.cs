using System.Diagnostics;

namespace NewStart.Effects
{
    /// <summary>
    /// How the menu moves over one slide: up to speed, perhaps a stretch at that speed, and to rest,
    /// with neither the speed nor the push behind it ever changing suddenly.
    /// </summary>
    internal sealed class SlideMotion
    {
        private readonly double _distance, _accelMs, _cruiseMs, _landMs;

        /// <summary>The fastest it goes, in pixels a millisecond.</summary>
        public double TopSpeed { get; }

        /// <summary>How long the whole slide takes.</summary>
        public double DurationMs => _accelMs + _cruiseMs + _landMs;

        /// <param name="distance">Pixels to cover.</param>
        /// <param name="ms">How long to take over it, if <paramref name="fastest"/> allows.</param>
        /// <param name="accelMs">How much of that is spent getting up to speed.</param>
        /// <param name="landMs">How much is spent coming to rest.</param>
        /// <param name="fastest">Speed not to be exceeded; the slide takes longer instead.</param>
        public SlideMotion(double distance, double ms, double accelMs, double landMs,
                           double fastest = double.PositiveInfinity)
        {
            if (distance <= 0 || ms <= 0) return;

            _distance = distance;
            _accelMs  = accelMs;
            _landMs   = landMs;

            // Each ramp covers half of what full speed would over the same time.
            double ramps = (accelMs + landMs) / 2;
            TopSpeed  = Math.Min(fastest, distance / Math.Max(ramps, ms - ramps));
            _cruiseMs = Math.Max(0, distance / TopSpeed - ramps);
        }

        /// <summary>Pixels covered <paramref name="ms"/> in.</summary>
        public double PositionAt(double ms)
        {
            if (ms >= DurationMs) return _distance;
            if (ms <= 0) return 0;

            if (ms < _accelMs) return TopSpeed * _accelMs * Ramp(ms / _accelMs);

            double before = TopSpeed * _accelMs / 2;
            if (ms < _accelMs + _cruiseMs) return before + TopSpeed * (ms - _accelMs);

            return _distance - TopSpeed * _landMs * Ramp((DurationMs - ms) / _landMs);
        }

        /// <summary>Pixels a millisecond, <paramref name="ms"/> in.</summary>
        public double SpeedAt(double ms)
        {
            if (ms <= 0 || ms >= DurationMs) return 0;
            if (ms < _accelMs) return TopSpeed * Smooth(ms / _accelMs);
            if (ms < _accelMs + _cruiseMs) return TopSpeed;
            return TopSpeed * Smooth((DurationMs - ms) / _landMs);
        }

        private static double Smooth(double u) => u * u * (3 - 2 * u);

        /// <summary>The distance covered under <see cref="Smooth"/>: half, by the end of it.</summary>
        private static double Ramp(double u) => u * u * u * (1 - u / 2);
    }

    /// <summary>
    /// The time a slide has been running, counted in refreshes of the display rather than read off
    /// the clock. The thread that times the refreshes wakes a little early or late, and a step
    /// measured by that is a little long or short when the screen shows every one for equally long.
    /// </summary>
    internal sealed class SlideClock
    {
        /// <summary>The most one step may take up, so a stall delays the slide instead of jumping it.</summary>
        private const double LongestStepMs = 25;

        private long _last;

        public double ElapsedMs { get; private set; }

        /// <summary>Moves on to the refresh at <paramref name="stamp"/>, a <see cref="Stopwatch"/> time.</summary>
        public void Advance(long stamp, double periodMs)
        {
            double ms = _last == 0 ? periodMs : (stamp - _last) * 1000.0 / Stopwatch.Frequency;
            _last = stamp;

            double refreshes = Math.Max(1, Math.Round(ms / periodMs));
            if (Math.Abs(ms - refreshes * periodMs) < periodMs * 0.3) ms = refreshes * periodMs;

            ElapsedMs += Math.Min(ms, Math.Max(LongestStepMs, periodMs));
        }

        /// <summary>Lets the refresh at <paramref name="stamp"/> go by without counting it.</summary>
        public void Hold(long stamp) => _last = stamp;
    }
}
