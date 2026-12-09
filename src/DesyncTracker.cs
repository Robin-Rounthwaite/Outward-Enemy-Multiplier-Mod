using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using BepInEx;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.SceneManagement;

namespace IncreasedEnemyCount
{
    /// <summary>
    /// Optional co-op desync log (Debug > DesyncTracker, off by default). Players switch it on, play
    /// until a copy goes wrong, press the snapshot key and send BepInEx/MoreEnemies-desync.log from
    /// every machine. It logs what docs/desync-review.md says tells the candidate causes apart:
    /// whether a copy's body (ragdoll bones, head) has come apart from its root, how many movement
    /// controllers it has, its navigation and network state, teleports, and Unity errors.
    ///
    /// While switched off, Tick() returns after one bool check. Every entry point catches its own
    /// exceptions, so the tracker can never break the game or the mod.
    /// </summary>
    internal static class DesyncTracker
    {
        public const string FILE_NAME = "MoreEnemies-desync.log";
        private const long MAX_BYTES = 5L * 1024 * 1024;   // past this, the oldest half is dropped
        private const int MAX_DRIFT_LINES = 200;            // per sample; beyond that only a count
        private const float SETTLE_DELAY = 15f;             // automatic snapshot this long after an area loads
        private const float REPEAT_DRIFT_AFTER = 30f;       // re-log an unchanged problem this often

        private static bool s_running;
        private static string s_path;
        private static readonly StringBuilder s_buffer = new StringBuilder();
        private static float s_nextSample, s_nextFlush, s_settleAt = -1f;
        private static int s_lastMaster = -1;
        private static string s_lastPlayers;
        private static readonly List<EnemyDoubler.CopyInfo> s_copies = new List<EnemyDoubler.CopyInfo>();
        private static readonly Dictionary<string, KeyValuePair<string, float>> s_lastDrift = new Dictionary<string, KeyValuePair<string, float>>();
        private static readonly Dictionary<string, float> s_lastUnityMessage = new Dictionary<string, float>();

        private static bool On => Plugin.DesyncTracker != null && Plugin.DesyncTracker.Value;

        // ------------------------------------------------------------------ called by the mod

        /// <summary>Every frame, from EnemyDoubler.Update.</summary>
        public static void Tick()
        {
            if (!On)
            {
                if (s_running)
                    Stop();
                return;
            }
            try
            {
                if (!s_running)
                    Start();

                if (Plugin.DesyncSnapshotKey.Value.IsDown())
                {
                    string id = RequestSharedSnapshot();
                    Snapshot($"snapshot key pressed on this machine (snapshot {id})");
                    Flush();
                    string without = PlayersWithoutTracker();
                    NetSync.Notify("Desync snapshot saved to BepInEx/" + FILE_NAME + "." +
                                   (without.Length > 0 ? $" {without} must also switch on the desync tracker." : ""));
                }
                CheckSharedSnapshot();

                float now = Time.unscaledTime;
                if (s_settleAt > 0f && now >= s_settleAt)
                {
                    s_settleAt = -1f;
                    Snapshot($"{SETTLE_DELAY:0} s after the area loaded");
                }
                if (now >= s_nextSample)
                {
                    s_nextSample = now + Mathf.Clamp(Plugin.DesyncTrackerInterval.Value, 0.5f, 30f);
                    WatchNetwork();
                    SampleDrift();
                }
                if (now >= s_nextFlush)
                {
                    s_nextFlush = now + 1f;
                    Flush();
                }
            }
            catch (Exception e)
            {
                SafeFail(e);
            }
        }

        /// <summary>After the mod has finished copying an area.</summary>
        public static void AreaProcessed(string sceneName, string summary)
        {
            if (!On)
                return;
            try
            {
                if (!s_running)
                    Start();
                Event($"AREA {sceneName}: {summary}");
                s_lastDrift.Clear();
                Snapshot("area loaded (copies not started yet)");
                s_settleAt = Time.unscaledTime + SETTLE_DELAY;
                Flush();
            }
            catch (Exception e)
            {
                SafeFail(e);
            }
        }

        /// <summary>The mod moved a copy itself (activation with its original, faction change).</summary>
        public static void Teleport(Character clone, Vector3 to, string why)
        {
            if (!On || !clone)
                return;
            try
            {
                Vector3 from = clone.transform.position;
                Event($"TELEPORT {Name(clone)} uid={clone.UID.Value} ({why}) from {V(from)} to {V(to)}, {Vector3.Distance(from, to):0.0} m" +
                      (NetSync.IsHost ? "" : " [on a client; the host moves its own copy separately]"));
            }
            catch (Exception e)
            {
                SafeFail(e);
            }
        }

        /// <summary>Anything else worth a line: manifests, reconcile results.</summary>
        public static void Event(string text)
        {
            if (!On)
                return;
            try
            {
                Line("EVENT " + text);
            }
            catch (Exception e)
            {
                SafeFail(e);
            }
        }

        // ------------------------------------------------------------------ start / stop

        private static void Start()
        {
            s_running = true;
            s_path = Path.Combine(Paths.BepInExRootPath, FILE_NAME);
            s_lastMaster = -1;
            s_lastPlayers = null;
            s_lastDrift.Clear();
            s_nextSample = 0f;
            Application.logMessageReceived += OnUnityLog;
            Plugin.Log.LogMessage($"Desync tracker on: writing to {s_path}");

            var sb = new StringBuilder();
            sb.AppendLine();
            sb.AppendLine("==================================================================");
            sb.AppendLine($"More Enemies desync log, started {DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)} UTC " +
                          $"(local time {DateTime.Now.ToString("HH:mm", CultureInfo.InvariantCulture)})");
            sb.AppendLine($"Mod {Plugin.NAME} {Plugin.VERSION}, sync protocol {NetSync.PROTOCOL}, Unity {Application.unityVersion}, " +
                          $"game language {Safe(() => LocalizationManager.Instance.CurrentLanguage)}");
            sb.AppendLine($"Session: {(NetSync.IsOnline ? (PhotonNetwork.isMasterClient ? "online, HOST" : "online, CLIENT") : "single-player / offline")}, " +
                          $"players {(NetSync.IsOnline ? PhotonNetwork.playerList.Length : 1)}, scene {SceneManager.GetActiveScene().name}");
            sb.AppendLine($"Settings here: {SafeSettings()} (co-op uses the host's; each AREA line says which were used)");
            sb.AppendLine($"Other mods: {OtherMods()}");
            sb.AppendLine("Each line: UTC clock, t = seconds since game start, net = Photon server time (the same on every machine, so " +
                          "host and client logs line up by it). Distances in metres. 'me' = distance from this player's character.");
            sb.AppendLine("==================================================================");
            s_buffer.Append(sb);
            s_lastSharedSnapshot = ReadSharedSnapshot();
            SetTrackerFlag(true);
            Fill();
            if (s_copies.Count > 0)
                Snapshot("tracker switched on in the middle of an area (anything that went wrong while this area loaded is not in this log)");
            Flush();
        }

        private static void Stop()
        {
            try
            {
                Line("Tracker switched off.");
                Flush();
            }
            catch { }
            Application.logMessageReceived -= OnUnityLog;
            SetTrackerFlag(false);
            s_running = false;
            s_settleAt = -1f;
        }

        // ------------------------------------------------------------------ shared snapshots (co-op)

        private const string KEY_SNAPSHOT = "iec.snap";   // room: last snapshot request, "number|player id|player name"
        private const string KEY_TRACKER = "iec.trk";     // player: "1" while this player's tracker is on
        private static string s_lastSharedSnapshot;

        /// <summary>Ask every player with the tracker on to take a snapshot now, so all logs show the same moment.</summary>
        private static string RequestSharedSnapshot()
        {
            int n = 1;
            var last = ReadSharedSnapshot();
            if (last != null && int.TryParse(last.Split('|')[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int prev))
                n = prev + 1;
            string id = n.ToString(CultureInfo.InvariantCulture);
            if (!NetSync.IsOnline)
                return id;
            try
            {
                string value = $"{id}|{PhotonNetwork.player.ID}|{PlayerName(PhotonNetwork.player)}";
                s_lastSharedSnapshot = value;
                PhotonNetwork.room.SetCustomProperties(new ExitGames.Client.Photon.Hashtable { { KEY_SNAPSHOT, value } });
                Event($"Asked every player's tracker for snapshot {id}");
            }
            catch (Exception e)
            {
                SafeFail(e);
            }
            return id;
        }

        private static void CheckSharedSnapshot()
        {
            if (!NetSync.IsOnline)
                return;
            string value = ReadSharedSnapshot();
            if (value == null || value == s_lastSharedSnapshot)
                return;
            s_lastSharedSnapshot = value;
            var p = value.Split('|');
            Snapshot($"snapshot {p[0]}, asked for by {(p.Length > 2 ? p[2] : "another player")}");
            Flush();
            NetSync.Notify($"{(p.Length > 2 ? p[2] : "Another player")} saved a desync snapshot; yours is in BepInEx/{FILE_NAME} too.");
        }

        private static string ReadSharedSnapshot()
        {
            try
            {
                if (!NetSync.IsOnline)
                    return null;
                var props = PhotonNetwork.room.CustomProperties;
                return props != null && props.ContainsKey(KEY_SNAPSHOT) ? props[KEY_SNAPSHOT] as string : null;
            }
            catch { return null; }
        }

        private static void SetTrackerFlag(bool on)
        {
            try
            {
                if (!NetSync.IsOnline)
                    return;
                string want = on ? "1" : "0";
                var props = PhotonNetwork.player.CustomProperties;
                string have = props != null && props.ContainsKey(KEY_TRACKER) ? props[KEY_TRACKER] as string : null;
                if (have != want)
                    PhotonNetwork.player.SetCustomProperties(new ExitGames.Client.Photon.Hashtable { { KEY_TRACKER, want } });
            }
            catch { }
        }

        private static bool HasTracker(PhotonPlayer p)
        {
            var props = p.CustomProperties;
            return props != null && props.ContainsKey(KEY_TRACKER) && (props[KEY_TRACKER] as string) == "1";
        }

        private static string PlayersWithoutTracker()
        {
            if (!NetSync.IsOnline)
                return "";
            var names = new List<string>();
            foreach (var p in PhotonNetwork.otherPlayers)
                if (p != null && !HasTracker(p))
                    names.Add(PlayerName(p));
            return string.Join(", ", names.ToArray());
        }

        private static string PlayerName(PhotonPlayer p)
        {
            try { return string.IsNullOrEmpty(p.NickName) ? "Player " + p.ID : p.NickName.Replace('|', '/'); } catch { return "Player " + p.ID; }
        }

        private static string OtherMods()
        {
            try
            {
                var list = new List<string>();
                foreach (var info in BepInEx.Bootstrap.Chainloader.PluginInfos.Values)
                    if (info?.Metadata != null && info.Metadata.GUID != Plugin.GUID)
                        list.Add($"{info.Metadata.Name} {info.Metadata.Version}");
                list.Sort(StringComparer.OrdinalIgnoreCase);
                return list.Count == 0 ? "none" : string.Join(", ", list.ToArray());
            }
            catch { return "?"; }
        }

        // ------------------------------------------------------------------ what gets logged

        private static void Snapshot(string reason)
        {
            Line($"=== SNAPSHOT: {reason} ===");
            WatchNetwork(force: true);
            Fill();

            // What this player is looking at, so the log says which copy they meant.
            var me = LocalCharacter();
            if (me)
            {
                Line($"  me: {Name(me)} at {V(me.transform.position)}, area {me.gameObject.scene.name}");
                Character locked = null;
                try { locked = me.TargetingSystem ? me.TargetingSystem.LockedCharacter : null; } catch { }
                Line(locked ? "  LOCKED ON: " + Describe(locked, null) : "  locked on: nothing");

                var near = new List<KeyValuePair<float, Character>>();
                foreach (var c in s_copies)
                    foreach (var ch in new[] { c.Clone, c.Original })
                        if (ch && ch.gameObject.activeInHierarchy)
                            near.Add(new KeyValuePair<float, Character>(Vector3.Distance(ch.transform.position, me.transform.position), ch));
                near.Sort((a, b) => a.Key.CompareTo(b.Key));
                var sb = new StringBuilder("  nearest to me:");
                for (int i = 0; i < near.Count && i < 8; i++)
                    sb.Append($" {Name(near[i].Value)} uid={near[i].Value.UID.Value} {near[i].Key:0.0} m;");
                Line(near.Count == 0 ? "  nearest to me: no active copies or originals" : sb.ToString());
            }

            if (s_copies.Count == 0)
            {
                Line("  (no copies in this area)");
                return;
            }
            Character lastOriginal = null;
            foreach (var c in s_copies)
            {
                if (c.Original && c.Original != lastOriginal)
                {
                    Line("  original " + Describe(c.Original, null));
                    lastOriginal = c.Original;
                }
                if (c.Clone)
                    Line($"    copy {c.CopyIndex} " + Describe(c.Clone, c.Original));
                else
                    Line($"    copy {c.CopyIndex} of candidate {c.CandidateIndex}: destroyed");
            }
            Line("=== end of snapshot ===");
        }

        /// <summary>Only the copies (and originals) that look wrong, at most MAX_DRIFT_LINES per sample.</summary>
        private static void SampleDrift()
        {
            Fill();
            float threshold = Mathf.Max(0.5f, Plugin.DesyncTrackerThreshold.Value);
            int written = 0, skipped = 0;
            foreach (var c in s_copies)
            {
                foreach (var ch in new[] { c.Clone, c.Original })
                {
                    if (!ch || !ch.gameObject.activeInHierarchy)
                        continue;
                    string reasons = Problems(ch, threshold);
                    if (reasons.Length == 0)
                        continue;

                    string key = ch.UID.Value ?? ch.GetInstanceID().ToString(CultureInfo.InvariantCulture);
                    if (s_lastDrift.TryGetValue(key, out var last) && last.Key == reasons && Time.unscaledTime - last.Value < REPEAT_DRIFT_AFTER)
                        continue;
                    s_lastDrift[key] = new KeyValuePair<string, float>(reasons, Time.unscaledTime);

                    if (written >= MAX_DRIFT_LINES)
                    {
                        skipped++;
                        continue;
                    }
                    written++;
                    Line($"DRIFT {(ch == c.Clone ? $"copy {c.CopyIndex}" : "original")} [{reasons}] " + Describe(ch, ch == c.Clone ? c.Original : null));
                }
            }
            if (skipped > 0)
                Line($"DRIFT ... and {skipped} more not written (limit {MAX_DRIFT_LINES} per sample)");
        }

        /// <summary>Short list of what looks wrong with a character, empty if nothing.</summary>
        private static string Problems(Character ch, float threshold)
        {
            var p = new List<string>();
            Vector3 root = ch.transform.position;
            bool alive = SafeAlive(ch);

            var head = ch.Visuals ? ch.Visuals.HeadTrans : null;
            if (alive && head && Flat(head.position, root) > threshold)
                p.Add($"head {Flat(head.position, root):0.0} m from root");
            if (alive && ch.RagdollRoot && Flat(ch.RagdollRoot.position, root) > threshold)
                p.Add($"pelvis {Flat(ch.RagdollRoot.position, root):0.0} m from root");

            Ragdoll(ch, out int loose, out _);
            if (alive && loose > 0)
                p.Add($"{loose} ragdoll bones physics-driven while alive");

            int controls = ch.GetComponents<CharacterControl>().Length;
            if (controls > 1)
                p.Add($"{controls} movement controllers");

            if (NetSync.IsOnline && !NetSync.IsHost && alive && ch.Initialized && ch.TimeOfLastSerialize > 0f)
            {
                float wanted = Vector3.Distance(ch.WantedPosition, root);
                if (wanted > threshold * 3f)
                    p.Add($"{wanted:0.0} m from the host's position");
                if (Time.time - ch.TimeOfLastSerialize > 10f)
                    p.Add($"no update from the host for {Time.time - ch.TimeOfLastSerialize:0} s");
            }
            return string.Join("; ", p.ToArray());
        }

        /// <summary>One line with everything the review needs about one character.</summary>
        private static string Describe(Character ch, Character original)
        {
            var sb = new StringBuilder();
            Vector3 root = ch.transform.position;
            sb.Append($"{Name(ch)} uid={ch.UID.Value} go={ch.gameObject.name}");
            sb.Append($" | active={ch.gameObject.activeInHierarchy} alive={SafeAlive(ch)} init={ch.Initialized} inList={Safe(() => ch.IsRegisteredToManager)}");
            sb.Append($" | root {V(root)}");
            var me = LocalCharacter();
            if (me)
                sb.Append($" me={Vector3.Distance(root, me.transform.position):0.0}");
            if (original)
                sb.Append($" (original {Vector3.Distance(root, original.transform.position):0.0} m away)");

            var head = ch.Visuals ? ch.Visuals.HeadTrans : null;
            sb.Append(head ? $" | head {Flat(head.position, root):0.0} m off" : " | no head");
            sb.Append(ch.RagdollRoot ? $", pelvis {Flat(ch.RagdollRoot.position, root):0.0} m off" : ", no pelvis");
            Ragdoll(ch, out int loose, out int total);
            sb.Append($", ragdoll physics {loose}/{total}");

            var controls = ch.GetComponents<CharacterControl>();
            sb.Append(" | control:");
            foreach (var cc in controls)
                sb.Append($" {cc.GetType().Name}(on={cc.enabled},close={cc.CloseToPlayer})");
            if (controls.Length == 0)
                sb.Append(" none");
            sb.Append($" ai={(bool)ch.GetComponent<CharacterAI>()}");
            var controller = ch.GetComponent<CharacterController>();
            sb.Append($" body={(controller ? controller.enabled.ToString() : "none")}");

            var agent = ch.GetComponent<NavMeshAgent>();
            if (agent)
            {
                sb.Append($" | nav on={agent.enabled}");
                if (agent.enabled)
                    sb.Append($" onMesh={agent.isOnNavMesh} agent {Vector3.Distance(agent.nextPosition, root):0.0} m off");
            }

            var pv = ch.photonView;
            if (pv)
            {
                sb.Append($" | view {pv.viewID} owner={pv.ownerId} creator={pv.CreatorActorNr} mine={pv.isMine}");
                if (NetSync.IsOnline && !pv.isMine)
                    sb.Append($" lastUpdate={(ch.TimeOfLastSerialize > 0f ? $"{Time.time - ch.TimeOfLastSerialize:0.0} s ago" : "never")}" +
                              $" hostPos {Vector3.Distance(ch.WantedPosition, root):0.0} m off");
            }
            return sb.ToString();
        }

        private static void WatchNetwork(bool force = false)
        {
            if (!NetSync.IsOnline)
            {
                if (force)
                    Line("NET offline");
                return;
            }
            int master = PhotonNetwork.masterClient != null ? PhotonNetwork.masterClient.ID : -1;
            var sb = new StringBuilder();
            foreach (var p in PhotonNetwork.playerList)
            {
                if (p == null)
                    continue;
                string ver = p.CustomProperties != null && p.CustomProperties.ContainsKey("iec.ver") ? p.CustomProperties["iec.ver"] as string : null;
                sb.Append($"{p.ID}{(p.IsLocal ? "(me)" : "")}{(p.ID == master ? "(host)" : "")}:mod={ver ?? "none"}:tracker={(HasTracker(p) ? "on" : "off")} ");
            }
            string players = sb.ToString().Trim();
            SetTrackerFlag(true); // again after joining a new session

            if (s_lastMaster != -1 && master != s_lastMaster)
                Line($"EVENT HOST CHANGED from player {s_lastMaster} to {master}");
            if (force || master != s_lastMaster || players != s_lastPlayers)
                Line($"NET {(PhotonNetwork.isMasterClient ? "I am host" : "I am a client")}; players {players}");
            s_lastMaster = master;
            s_lastPlayers = players;
        }

        private static void OnUnityLog(string message, string stackTrace, LogType type)
        {
            try
            {
                if (type == LogType.Log)
                    return;
                if (type == LogType.Warning && message.IndexOf("PhotonView", StringComparison.OrdinalIgnoreCase) < 0
                                            && message.IndexOf("OnSerializ", StringComparison.OrdinalIgnoreCase) < 0)
                    return;

                // The same message at most once every 10 s, so a per-frame error can't fill the file.
                string key = message.Length > 200 ? message.Substring(0, 200) : message;
                if (s_lastUnityMessage.TryGetValue(key, out float last) && Time.unscaledTime - last < 10f)
                    return;
                s_lastUnityMessage[key] = Time.unscaledTime;
                if (s_lastUnityMessage.Count > 500)
                    s_lastUnityMessage.Clear();

                Line($"UNITY {type}: {message}");
                if (type == LogType.Exception || type == LogType.Error || type == LogType.Assert)
                {
                    var trace = (stackTrace ?? "").Trim();
                    if (trace.Length > 1500)
                        trace = trace.Substring(0, 1500) + " ...";
                    if (trace.Length > 0)
                        s_buffer.AppendLine("    " + trace.Replace("\n", "\n    "));
                }
            }
            catch { }
        }

        // ------------------------------------------------------------------ helpers

        private static void Fill()
        {
            s_copies.Clear();
            if (EnemyDoubler.Instance)
                EnemyDoubler.Instance.GetCopies(s_copies);
        }

        private static void Ragdoll(Character ch, out int loose, out int total)
        {
            loose = total = 0;
            if (!ch.RagdollRoot)
                return;
            foreach (var rb in ch.RagdollRoot.GetComponentsInChildren<Rigidbody>(true))
            {
                if (!rb.CompareTag("Ragdoll"))
                    continue;
                total++;
                if (!rb.isKinematic)
                    loose++;
            }
        }

        private static void Line(string text)
        {
            s_buffer.Append(DateTime.UtcNow.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture))
                    .Append(" t=").Append(Time.time.ToString("0.0", CultureInfo.InvariantCulture));
            if (NetSync.IsOnline)
            {
                try { s_buffer.Append(" net=").Append(PhotonNetwork.time.ToString("0.000", CultureInfo.InvariantCulture)); } catch { }
            }
            s_buffer.Append(' ').AppendLine(text);
        }

        private static Character LocalCharacter()
        {
            try { return CharacterManager.Instance ? CharacterManager.Instance.GetFirstLocalCharacter() : null; } catch { return null; }
        }

        private static void Flush()
        {
            if (s_buffer.Length == 0 || s_path == null)
                return;
            try
            {
                File.AppendAllText(s_path, s_buffer.ToString(), Encoding.UTF8);
                s_buffer.Length = 0;
                var info = new FileInfo(s_path);
                if (info.Length > MAX_BYTES)
                    DropOldestHalf();
            }
            catch (Exception e)
            {
                s_buffer.Length = 0;
                Plugin.Log.LogWarning($"Desync tracker could not write its log: {e.Message}");
            }
        }

        private static void DropOldestHalf()
        {
            string text = File.ReadAllText(s_path, Encoding.UTF8);
            int cut = text.IndexOf('\n', text.Length / 2);
            if (cut < 0)
                return;
            File.WriteAllText(s_path, "(older lines dropped to keep this file under 5 MB)\n" + text.Substring(cut + 1), Encoding.UTF8);
        }

        private static void SafeFail(Exception e)
        {
            try { Plugin.Log.LogWarning($"Desync tracker error (ignored): {e.Message}"); } catch { }
        }

        private static string SafeSettings()
        {
            try { return EnemySettings.FromConfig().ToString(); } catch { return "?"; }
        }

        private static bool SafeAlive(Character c)
        {
            try { return c.Alive; } catch { return true; }
        }

        private static string Safe<T>(Func<T> f)
        {
            try { return Convert.ToString(f(), CultureInfo.InvariantCulture); } catch { return "?"; }
        }

        private static string Name(Character c)
        {
            try { return string.IsNullOrEmpty(c.Name) ? c.gameObject.name : c.Name; } catch { return c ? c.gameObject.name : "?"; }
        }

        private static float Flat(Vector3 a, Vector3 b) => new Vector2(a.x - b.x, a.z - b.z).magnitude;

        private static string V(Vector3 v) =>
            string.Format(CultureInfo.InvariantCulture, "({0:0.0}, {1:0.0}, {2:0.0})", v.x, v.y, v.z);
    }
}
