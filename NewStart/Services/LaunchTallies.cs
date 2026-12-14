using NewStart.Models;

namespace NewStart.Services
{
    /// <summary>
    /// Keeps <see cref="AppSettings.LaunchCounts"/> about the present. Left alone they only grow:
    /// an app opened two hundred times last year outranks the one opened every day this month,
    /// and an app that was uninstalled keeps its count for good.
    /// </summary>
    public static class LaunchTallies
    {
        /// <summary>How often the counts are halved: each one loses half its weight a month.</summary>
        public static readonly TimeSpan Period = TimeSpan.FromDays(30);

        /// <summary>
        /// Below this many apps the index is taken to be still loading, and nothing is judged
        /// uninstalled against it.
        /// </summary>
        private const int MinimumIndex = 20;

        /// <summary>
        /// Once a <see cref="Period"/>, halves every count, once for each period gone by, and drops
        /// the apps that are no longer installed and the counts that reach nothing. True when it
        /// changed anything, so the caller knows to save.
        /// </summary>
        /// <param name="isInstalled">Whether the index knows an app id.</param>
        /// <param name="indexSize">How many apps the index holds now.</param>
        public static bool Tidy(AppSettings settings, Func<string, bool> isInstalled, int indexSize, DateTime now)
        {
            var counts = settings.LaunchCounts;

            // The clock starts the first time this runs, rather than halving everything at once
            // the day the feature arrives.
            if (settings.LaunchCountsTidiedOn is not { } last || last > now)
            {
                settings.LaunchCountsTidiedOn = now;
                return true;
            }

            int periods = (int)((now - last).Ticks / Period.Ticks);
            if (periods < 1) return false;

            if (indexSize < MinimumIndex) return false;

            // An index missing most of the apps counted is more likely half-built than the apps
            // all gone at once: try again after the next refresh.
            int known = counts.Keys.Count(isInstalled);
            if (counts.Count >= 4 && known * 2 < counts.Count)
            {
                LogService.Warn($"Launch counts not tidied: only {known} of {counts.Count} counted apps are in the index.");
                return false;
            }

            int removed = 0, faded = 0;

            foreach (var (id, count) in counts.ToList())
            {
                int halved = periods >= 31 ? 0 : count >> periods;

                if (!isInstalled(id) || halved <= 0)
                {
                    counts.Remove(id);
                    removed++;
                }
                else if (halved != count)
                {
                    counts[id] = halved;
                    faded++;
                }
            }

            // Moved on by whole periods, so the part of one already gone by still counts next time.
            settings.LaunchCountsTidiedOn = last + TimeSpan.FromTicks(Period.Ticks * periods);

            LogService.Info($"Launch counts tidied: {faded} halved, {removed} removed, {counts.Count} kept.");
            return true;
        }
    }
}
