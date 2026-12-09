using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace IncreasedEnemyCount
{
    [BepInPlugin(GUID, NAME, VERSION)]
    public class Plugin : BaseUnityPlugin
    {
        public const string GUID = "catalysten.increasedenemycount";
        public const string NAME = "More Enemies";
        public const string VERSION = "1.3.0";

        internal static Plugin Instance;
        internal static ManualLogSource Log;

        // General
        internal static ConfigEntry<bool> Enabled;
        internal static ConfigEntry<float> SpawnSpacing;
        internal static ConfigEntry<string> ExcludedNames;
        internal static ConfigEntry<string> IncludedNames;

        // Multipliers
        internal static ConfigEntry<int> StandardMultiplier;
        internal static ConfigEntry<int> UniqueMultiplier;
        internal static ConfigEntry<int> BossMultiplier;

        // Spawn chances (percent chance that each extra copy appears)
        internal static ConfigEntry<int> StandardChance;
        internal static ConfigEntry<int> UniqueChance;
        internal static ConfigEntry<int> BossChance;

        // Advanced (only in the .cfg file, hidden from Config Manager)
        internal static ConfigEntry<int> MaxMultiplier;

        /// <summary>Hard ceiling for MaxMultiplier, so a typo can't create tens of thousands of enemies.</summary>
        internal const int MAX_MULTIPLIER_CEILING = 100;

        // Multiplayer
        internal static ConfigEntry<bool> RequireModOnAllPlayers;

        // Audio
        internal static ConfigEntry<bool> PrioritizeMusic;
        internal static ConfigEntry<int> MaxAudibleSounds;

        // Debug
        internal static ConfigEntry<bool> LogEachEnemy;
        internal static ConfigEntry<string> InspectEnemies;
        internal static ConfigEntry<bool> DesyncTracker;
        internal static ConfigEntry<KeyboardShortcut> DesyncSnapshotKey;
        internal static ConfigEntry<float> DesyncTrackerInterval;
        internal static ConfigEntry<float> DesyncTrackerThreshold;

        private EnemyDoubler m_doubler;

        private void Awake()
        {
            Instance = this;
            Log = Logger;

            const string NEXT_LOAD = " Takes effect the next time an area loads. In online co-op only the host's setting is used.";

            Enabled = Config.Bind("General", "Enabled", true, new ConfigDescription(
                "Master switch." + NEXT_LOAD, null,
                new ConfigurationManagerAttributes { Order = 100, DispName = "Enabled" }));
            SpawnSpacing = Config.Bind("General", "SpawnSpacing", 2.0f, new ConfigDescription(
                "How far (metres) each copy is placed from the original enemy." + NEXT_LOAD,
                new AcceptableValueRange<float>(0.5f, 10f),
                new ConfigurationManagerAttributes { Order = 90, DispName = "Spawn spacing (m)", ShowRangeAsPercent = false, CustomDrawer = NumberField.Draw }));
            ExcludedNames = Config.Bind("General", "ExcludedNames", "", new ConfigDescription(
                "Comma-separated keywords. Any enemy whose name contains one of these (case-insensitive) is never copied, " +
                "whatever its type. Wins over 'Always standard'." + NEXT_LOAD, null,
                new ConfigurationManagerAttributes { Order = 80, DispName = "Never copy (keywords)" }));
            IncludedNames = Config.Bind("General", "IncludedNames", "", new ConfigDescription(
                "Comma-separated keywords. Any enemy whose name contains one of these (case-insensitive) is treated as a standard enemy " +
                "and uses the standard multiplier, even if it's a boss or unique enemy." + NEXT_LOAD, null,
                new ConfigurationManagerAttributes { Order = 70, DispName = "Always standard (keywords)" }));

            MaxMultiplier = Config.Bind("Advanced", "MaxMultiplier", 10, new ConfigDescription(
                "Highest value the three multiplier sliders can be set to (they also go up to this in the F5 menu). " +
                $"Up to {MAX_MULTIPLIER_CEILING}. Values above 10 are untested and can hurt performance badly: every enemy in an area " +
                "is multiplied, so 100x turns an area with 76 enemies into 7,600. Requires restarting the game. " +
                "In online co-op the host's value is used.",
                new AcceptableValueRange<int>(2, MAX_MULTIPLIER_CEILING),
                new ConfigurationManagerAttributes { Browsable = false }));
            int maxMult = MaxMultiplier.Value;

            const string LISTS = " Bosses and unique enemies are the ones listed on the official Outward wiki (outward.wiki.gg); " +
                                 "the names are matched in English.";
            StandardMultiplier = Config.Bind("Multipliers", "StandardEnemies", 2, new ConfigDescription(
                "Total number of each standard enemy (everything that isn't a boss or unique enemy). 1 = unchanged, 2 = double." + NEXT_LOAD,
                new AcceptableValueRange<int>(1, maxMult),
                new ConfigurationManagerAttributes { Order = 100, DispName = "Standard enemies", ShowRangeAsPercent = false, CustomDrawer = NumberField.Draw }));
            UniqueMultiplier = Config.Bind("Multipliers", "UniqueEnemies", 2, new ConfigDescription(
                "Total number of each unique enemy (named one-off enemies like the Ghost of Vanasse). 1 = unchanged." + LISTS + NEXT_LOAD,
                new AcceptableValueRange<int>(1, maxMult),
                new ConfigurationManagerAttributes { Order = 90, DispName = "Unique enemies", ShowRangeAsPercent = false, CustomDrawer = NumberField.Draw }));
            BossMultiplier = Config.Bind("Multipliers", "Bosses", 2, new ConfigDescription(
                "Total number of each boss (Elite enemies and other arena bosses). 1 = unchanged." + LISTS + NEXT_LOAD,
                new AcceptableValueRange<int>(1, maxMult),
                new ConfigurationManagerAttributes { Order = 80, DispName = "Bosses", ShowRangeAsPercent = false, CustomDrawer = NumberField.Draw }));

            const string CHANCE = " Each extra copy is rolled separately, so with 3x and 50% an enemy gets 0, 1 or 2 extra copies. " +
                                  "100 = always (the multiplier is exact), 0 = never. Re-rolled every time an area loads.";
            StandardChance = Config.Bind("Spawn chance", "StandardEnemies", 100, new ConfigDescription(
                "Percent chance that each extra copy of a standard enemy appears." + CHANCE + NEXT_LOAD,
                new AcceptableValueRange<int>(0, 100),
                new ConfigurationManagerAttributes { Order = 100, DispName = "Standard enemies (% per copy)", ShowRangeAsPercent = false, CustomDrawer = NumberField.Draw }));
            UniqueChance = Config.Bind("Spawn chance", "UniqueEnemies", 100, new ConfigDescription(
                "Percent chance that each extra copy of a unique enemy appears." + CHANCE + NEXT_LOAD,
                new AcceptableValueRange<int>(0, 100),
                new ConfigurationManagerAttributes { Order = 90, DispName = "Unique enemies (% per copy)", ShowRangeAsPercent = false, CustomDrawer = NumberField.Draw }));
            BossChance = Config.Bind("Spawn chance", "Bosses", 100, new ConfigDescription(
                "Percent chance that each extra copy of a boss appears." + CHANCE + NEXT_LOAD,
                new AcceptableValueRange<int>(0, 100),
                new ConfigurationManagerAttributes { Order = 80, DispName = "Bosses (% per copy)", ShowRangeAsPercent = false, CustomDrawer = NumberField.Draw }));

            RequireModOnAllPlayers = Config.Bind("Multiplayer", "RequireModOnAllPlayers", true, new ConfigDescription(
                "Host only. If on, no extra enemies are added to an area while anyone in the session is missing this mod. " +
                "Players without the mod can't see the extra enemies, but can still be hit by them.", null,
                new ConfigurationManagerAttributes { Order = 100, DispName = "Require mod on all players" }));

            PrioritizeMusic = Config.Bind("Audio", "PrioritizeMusic", true, new ConfigDescription(
                "Keeps music from cutting out when lots of enemies are making noise, by giving music the highest sound priority. " +
                "Applies to the next music track that starts. Affects only this player.", null,
                new ConfigurationManagerAttributes { Order = 100, DispName = "Keep music playing" }));

            MaxAudibleSounds = Config.Bind("Audio", "MaxAudibleSounds", 128, new ConfigDescription(
                "How many sounds can be heard at once. Past this, Unity mutes the quietest ones, which makes voices in big groups choppy. " +
                "Unity's default is 32. Higher costs a little CPU. Requires restarting the game. Affects only this player.",
                new AcceptableValueRange<int>(32, 255),
                new ConfigurationManagerAttributes { Order = 90, DispName = "Max audible sounds (restart)", ShowRangeAsPercent = false, CustomDrawer = NumberField.Draw }));

            LogEachEnemy = Config.Bind("Debug", "LogEachEnemy", true, new ConfigDescription(
                "Write one line per enemy to the BepInEx log (name, health, type and how many copies). Useful for checking the boss and unique lists. " +
                "Always on while the desync tracker is on. Only in the .cfg file, not in the F5 menu.", null,
                new ConfigurationManagerAttributes { Browsable = false }));
            InspectEnemies = Config.Bind("Debug", "InspectEnemies", "", new ConfigDescription(
                "For troubleshooting. Comma-separated keywords: matching enemies get a detailed report in the BepInEx log when " +
                "their area loads, and every change in the state of the original and its copies is logged while you play. " +
                "Leave empty normally.", null,
                new ConfigurationManagerAttributes { Order = 90, DispName = "Inspect enemies (keywords)" }));
            Config.Bind("Debug", "ReportGuide", "", new ConfigDescription(
                "Not a setting: in the F5 menu this is a button that shows how to send a useful report about co-op problems.", null,
                new ConfigurationManagerAttributes { Order = 85, DispName = "Co-op problems?", CustomDrawer = ReportGuide.DrawButton, HideDefaultButton = true }));
            DesyncTracker = Config.Bind("Debug", "DesyncTracker", false, new ConfigDescription(
                "For reporting co-op problems. While on, writes BepInEx/" + IncreasedEnemyCount.DesyncTracker.FILE_NAME +
                " with the state of every extra enemy: at each area load, whenever one looks wrong, and when you press the snapshot key, " +
                "and writes one line per enemy to the BepInEx log. " +
                "Turn it on for every player, play until an enemy goes wrong, press the snapshot key while you can see it, " +
                "then send the file from every player's game (the 'Co-op problems?' button above explains each step). " +
                "Takes effect immediately. Leave off normally.", null,
                new ConfigurationManagerAttributes { Order = 80, DispName = "Desync tracker" }));
            DesyncSnapshotKey = Config.Bind("Debug", "DesyncSnapshotKey", new KeyboardShortcut(KeyCode.F8), new ConfigDescription(
                "While the desync tracker is on, press this to save a full snapshot of every extra enemy to the log.", null,
                new ConfigurationManagerAttributes { Order = 70, DispName = "Desync snapshot key" }));
            DesyncTrackerInterval = Config.Bind("Debug", "DesyncTrackerInterval", 2f, new ConfigDescription(
                "How often (seconds) the desync tracker checks the extra enemies for problems.",
                new AcceptableValueRange<float>(0.5f, 30f),
                new ConfigurationManagerAttributes { Order = 60, DispName = "Desync check every (s)", ShowRangeAsPercent = false, CustomDrawer = NumberField.Draw, IsAdvanced = true }));
            DesyncTrackerThreshold = Config.Bind("Debug", "DesyncTrackerThreshold", 3f, new ConfigDescription(
                "How far (metres) an enemy's body may be from where the game thinks it is before the desync tracker logs it.",
                new AcceptableValueRange<float>(1f, 20f),
                new ConfigurationManagerAttributes { Order = 50, DispName = "Desync distance (m)", ShowRangeAsPercent = false, CustomDrawer = NumberField.Draw, IsAdvanced = true }));

            AudioVoiceLimit.Apply(MaxAudibleSounds.Value);

            m_doubler = gameObject.AddComponent<EnemyDoubler>();
            gameObject.AddComponent<ReportGuide>();

            SceneManager.sceneLoaded += m_doubler.OnSceneLoaded;
            SceneManager.sceneUnloaded += m_doubler.OnSceneUnloaded;

            new Harmony(GUID).PatchAll(typeof(Patches));

            Log.LogMessage($"{NAME} {VERSION} loaded. {EnemySettings.FromConfig()}.");
        }
    }
}
