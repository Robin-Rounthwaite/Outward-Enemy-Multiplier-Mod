using System;
using System.Globalization;

namespace IncreasedEnemyCount
{
    /// <summary>
    /// The settings that decide which enemies get copied and how many times.
    /// In online co-op every player must use the host's values, so this can be sent as a string.
    /// </summary>
    internal sealed class EnemySettings
    {
        private const string FORMAT = "4";
        private const char SEP = '\u001f';

        /// <summary>
        /// Highest multiplier allowed (Advanced.MaxMultiplier). Network IDs are reserved for
        /// MaxMultiplier - 1 copies of every candidate enemy, whatever the sliders say, so IDs never
        /// depend on the sliders or on how an enemy was classified. In co-op this is the host's value.
        /// </summary>
        public int MaxMultiplier;

        public int MaxCopies => Math.Max(1, MaxMultiplier) - 1;

        public bool Enabled;
        public int StandardMultiplier;
        public int UniqueMultiplier;
        public int BossMultiplier;

        /// <summary>Percent chance (0-100) that each extra copy appears.</summary>
        public int StandardChance = 100;
        public int UniqueChance = 100;
        public int BossChance = 100;

        /// <summary>
        /// Seed for the spawn-chance rolls. The host picks a new one each time it leaves an area, and
        /// it travels with the rest of the settings, so every player rolls the same copies.
        /// </summary>
        public int RollSeed;

        public float Spacing;
        public string ExcludedNames;
        public string IncludedNames;

        private static int s_rollSeed = NewSeed();

        public bool AnyCopies => Enabled && (
            (StandardMultiplier > 1 && StandardChance > 0) ||
            (UniqueMultiplier > 1 && UniqueChance > 0) ||
            (BossMultiplier > 1 && BossChance > 0));

        /// <summary>Most copies an enemy of this category can get (the multiplier minus one).</summary>
        public int CopiesFor(EnemyCategory category)
        {
            if (!Enabled)
                return 0;
            int m;
            switch (category)
            {
                case EnemyCategory.Boss: m = BossMultiplier; break;
                case EnemyCategory.Unique: m = UniqueMultiplier; break;
                default: m = StandardMultiplier; break;
            }
            return Math.Max(0, Math.Min(MaxCopies, m - 1));
        }

        public int ChanceFor(EnemyCategory category)
        {
            int c;
            switch (category)
            {
                case EnemyCategory.Boss: c = BossChance; break;
                case EnemyCategory.Unique: c = UniqueChance; break;
                default: c = StandardChance; break;
            }
            return Math.Max(0, Math.Min(100, c));
        }

        /// <summary>
        /// How many copies to actually make of one enemy: each of the possible copies is rolled
        /// separately against the category's chance. Deterministic for a given seed and candidate
        /// index, so every co-op player gets the same answer. The successes are counted rather than
        /// kept by position, so copies are always numbered 1..n (network IDs and the host manifest
        /// rely on that).
        /// </summary>
        public int RollCopies(EnemyCategory category, int candidateIndex)
        {
            int max = CopiesFor(category);
            int chance = ChanceFor(category);
            if (max <= 0 || chance <= 0)
                return 0;
            if (chance >= 100)
                return max;

            int made = 0;
            for (int k = 1; k <= max; k++)
            {
                uint h = Mix((uint)RollSeed ^ Mix(unchecked((uint)candidateIndex * 0x9E3779B9u + (uint)k)));
                if (h % 100u < (uint)chance)
                    made++;
            }
            return made;
        }

        private static uint Mix(uint x)
        {
            unchecked
            {
                x ^= x >> 16;
                x *= 0x7feb352du;
                x ^= x >> 15;
                x *= 0x846ca68bu;
                x ^= x >> 16;
                return x;
            }
        }

        private static int NewSeed() => Guid.NewGuid().GetHashCode();

        /// <summary>Host / single-player: use a fresh seed for the next area, so the rolls differ each visit.</summary>
        public static void NewRollSeed() => s_rollSeed = NewSeed();

        public static EnemySettings FromConfig()
        {
            return new EnemySettings
            {
                Enabled = Plugin.Enabled.Value,
                StandardMultiplier = Plugin.StandardMultiplier.Value,
                UniqueMultiplier = Plugin.UniqueMultiplier.Value,
                BossMultiplier = Plugin.BossMultiplier.Value,
                StandardChance = Plugin.StandardChance.Value,
                UniqueChance = Plugin.UniqueChance.Value,
                BossChance = Plugin.BossChance.Value,
                RollSeed = s_rollSeed,
                MaxMultiplier = Plugin.MaxMultiplier.Value,
                Spacing = Plugin.SpawnSpacing.Value,
                ExcludedNames = Plugin.ExcludedNames.Value ?? "",
                IncludedNames = Plugin.IncludedNames.Value ?? "",
            };
        }

        public EnemySettings WithEnabled(bool enabled)
        {
            var s = (EnemySettings)MemberwiseClone();
            s.Enabled = enabled;
            return s;
        }

        public string Serialize()
        {
            var inv = CultureInfo.InvariantCulture;
            return string.Join(SEP.ToString(), new[]
            {
                FORMAT,
                Enabled ? "1" : "0",
                StandardMultiplier.ToString(inv),
                UniqueMultiplier.ToString(inv),
                BossMultiplier.ToString(inv),
                MaxMultiplier.ToString(inv),
                Spacing.ToString("R", inv),
                Clean(ExcludedNames),
                Clean(IncludedNames),
                StandardChance.ToString(inv),
                UniqueChance.ToString(inv),
                BossChance.ToString(inv),
                RollSeed.ToString(inv),
            });
        }

        public static EnemySettings Deserialize(string data)
        {
            if (string.IsNullOrEmpty(data))
                return null;
            try
            {
                var p = data.Split(SEP);
                if (p.Length < 13 || p[0] != FORMAT)
                    return null;
                var inv = CultureInfo.InvariantCulture;
                return new EnemySettings
                {
                    Enabled = p[1] == "1",
                    StandardMultiplier = int.Parse(p[2], inv),
                    UniqueMultiplier = int.Parse(p[3], inv),
                    BossMultiplier = int.Parse(p[4], inv),
                    MaxMultiplier = Math.Min(Plugin.MAX_MULTIPLIER_CEILING, Math.Max(2, int.Parse(p[5], inv))),
                    Spacing = float.Parse(p[6], inv),
                    ExcludedNames = p[7],
                    IncludedNames = p[8],
                    StandardChance = int.Parse(p[9], inv),
                    UniqueChance = int.Parse(p[10], inv),
                    BossChance = int.Parse(p[11], inv),
                    RollSeed = int.Parse(p[12], inv),
                };
            }
            catch
            {
                return null;
            }
        }

        public override string ToString()
        {
            if (!Enabled)
                return "off";
            return $"standard x{StandardMultiplier}{Pct(StandardChance)}, unique x{UniqueMultiplier}{Pct(UniqueChance)}, " +
                   $"bosses x{BossMultiplier}{Pct(BossChance)}";
        }

        private static string Pct(int chance) => chance >= 100 ? "" : $" ({chance}% per copy)";

        private static string Clean(string s) => (s ?? "").Replace(SEP, ',');
    }
}
