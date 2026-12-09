using System;
using BepInEx;
using BepInEx.Configuration;
using UnityEngine;

namespace IncreasedEnemyCount
{
    /// <summary>
    /// "How to send a useful co-op report": a button in the F5 Configuration Manager (Debug section)
    /// that opens an in-game window with the steps, an "Open the log folder" button and OK.
    /// The same steps are in README.md and thunderstore/README.md under "Reporting co-op problems";
    /// keep them in step when changing either.
    /// </summary>
    internal class ReportGuide : MonoBehaviour
    {
        private const int WINDOW_ID = 0x1EC0;

        private static ReportGuide s_instance;
        private bool m_show;
        private Vector2 m_scroll;
        private GUIStyle m_text;

        public static void Open()
        {
            if (s_instance)
            {
                s_instance.m_show = true;
                s_instance.m_scroll = Vector2.zero;
            }
        }

        /// <summary>CustomDrawer for the F5 entry: one wide button instead of a value box.</summary>
        public static void DrawButton(ConfigEntryBase entry)
        {
            if (GUILayout.Button("How to send a useful co-op report (click to read)", GUILayout.ExpandWidth(true)))
                Open();
        }

        private void Awake()
        {
            s_instance = this;
        }

        private void OnGUI()
        {
            if (!m_show)
                return;
            try
            {
                float w = Mathf.Min(720f, Screen.width - 40f);
                float h = Mathf.Min(640f, Screen.height - 40f);
                var rect = new Rect((Screen.width - w) / 2f, (Screen.height - h) / 2f, w, h);
                GUI.depth = -1000;
                EnsureStyles();
                // Solid background, so nothing behind the window shows through the text.
                GUI.DrawTexture(rect, m_solid);
                GUI.ModalWindow(WINDOW_ID, rect, DrawWindow, "More Enemies: reporting co-op problems", m_window);
            }
            catch (Exception e)
            {
                m_show = false;
                Plugin.Log.LogWarning($"Could not show the report guide: {e.Message}");
            }
        }

        private Texture2D m_solid;
        private GUIStyle m_window;

        private void EnsureStyles()
        {
            if (!m_solid)
            {
                m_solid = new Texture2D(1, 1) { hideFlags = HideFlags.HideAndDontSave };
                m_solid.SetPixel(0, 0, new Color(0.12f, 0.12f, 0.13f, 1f));
                m_solid.Apply();
                m_window = null;
            }
            if (m_window == null)
            {
                m_window = new GUIStyle(GUI.skin.window);
                m_window.normal.background = m_solid;
                m_window.onNormal.background = m_solid;
                m_window.focused.background = m_solid;
                m_window.onFocused.background = m_solid;
                m_window.normal.textColor = m_window.onNormal.textColor = Color.white;
            }
            if (m_text == null)
            {
                m_text = new GUIStyle(GUI.skin.label) { wordWrap = true, richText = true, fontSize = 15 };
                m_text.normal.textColor = new Color(0.93f, 0.93f, 0.93f, 1f);
            }
        }

        private void DrawWindow(int id)
        {
            m_scroll = GUILayout.BeginScrollView(m_scroll);
            GUILayout.Label(Text(), m_text);
            GUILayout.EndScrollView();

            GUILayout.Space(8f);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Open the log folder", GUILayout.Height(32f)))
                OpenFolder();
            if (GUILayout.Button("OK", GUILayout.Height(32f), GUILayout.Width(120f)))
                m_show = false;
            GUILayout.EndHorizontal();
        }

        private static void OpenFolder()
        {
            try
            {
                Application.OpenURL("file:///" + Paths.BepInExRootPath.Replace('\\', '/'));
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"Could not open the BepInEx folder: {e.Message}");
            }
        }

        private static string Text()
        {
            string key = "F8";
            try { key = Plugin.DesyncSnapshotKey.Value.ToString(); } catch { }
            return
                "Is an extra enemy acting strangely in co-op? For example, its body stands still while its health bar moves " +
                "around, or you can't hit it. One session's logs are enough to find the cause, <b>if every player follows these steps.</b>\n\n" +

                "<b>1. Every player switches the tracker on.</b> Press F5, open " + Plugin.NAME + " > Debug and switch on " +
                "<b>Desync tracker</b>. The host and every other player, all of you: one side's log isn't enough. " +
                "Do it <b>before</b> you travel to the area where it happens; what goes wrong while an area loads is only caught if it's already on.\n\n" +

                "<b>2. Play until it happens.</b> When an enemy goes wrong, look at it (lock on to it if you can) and press <b>" + key + "</b>. " +
                "Every player's game saves a snapshot at the same moment. If someone's tracker is off, a message says who.\n\n" +

                "<b>3. Write one or two sentences</b> about what you saw: which enemy, which area, and what was wrong.\n\n" +

                "<b>4. Quit the game. Every player then sends two files</b> from their BepInEx folder:\n" +
                "   • <b>MoreEnemies-desync.log</b>\n" +
                "   • <b>LogOutput.log</b>\n" +
                "The button below opens the folder. In r2modman: Settings > Browse profile folder > BepInEx. " +
                "Send them <b>before you start the game again</b>: LogOutput.log is replaced every time the game starts.\n\n" +

                "<b>5. Post the files and your sentences</b> as a comment in the mod's workshop on the Outward Modding Community Discord.\n\n" +

                "<b>6. Switch the tracker off again</b> afterwards. It isn't needed for normal play.\n\n" +

                "The logs only hold game and mod information (enemy positions, network IDs, your other mods and their versions, " +
                "and the names players use in the session). No personal files.";
        }
    }
}
