using System;
using System.Collections.Generic;
using System.Globalization;
using BepInEx.Configuration;
using UnityEngine;

namespace IncreasedEnemyCount
{
    /// <summary>
    /// F5 drawer for a ranged int or float setting: a slider plus a text box you can type into freely.
    /// Config Manager's own box applies every keystroke, so an empty or half-typed number snaps to the
    /// minimum at once (clear "2" to type "3" and a "1" appears). Here, what you type is kept as text
    /// and applied as soon as it's a valid number in range; when you leave the box or press Enter,
    /// anything else is clamped into range (or, if empty, the old value comes back).
    /// </summary>
    internal static class NumberField
    {
        private static readonly Dictionary<ConfigEntryBase, string> s_typing = new Dictionary<ConfigEntryBase, string>();

        public static void Draw(ConfigEntryBase entry)
        {
            try
            {
                if (entry is ConfigEntry<int> i && entry.Description.AcceptableValues is AcceptableValueRange<int> ir)
                    Draw(entry, i.Value, ir.MinValue, ir.MaxValue, true, v => i.Value = (int)Math.Round(v));
                else if (entry is ConfigEntry<float> f && entry.Description.AcceptableValues is AcceptableValueRange<float> fr)
                    Draw(entry, f.Value, fr.MinValue, fr.MaxValue, false, v => f.Value = (float)v);
                else
                    GUILayout.Label(entry.BoxedValue?.ToString() ?? "");
            }
            catch (Exception e)
            {
                GUILayout.Label("?");
                Plugin.Log.LogDebug($"Number field for {entry?.Definition}: {e.Message}");
            }
        }

        private static void Draw(ConfigEntryBase entry, double value, double min, double max, bool whole, Action<double> set)
        {
            string control = "me.num." + entry.Definition.Section + "." + entry.Definition.Key;
            bool focused = GUI.GetNameOfFocusedControl() == control;

            // Leaving the box (or Enter): settle whatever was typed.
            if (!focused && s_typing.TryGetValue(entry, out string pending))
            {
                s_typing.Remove(entry);
                if (TryParse(pending, out double typed))
                    set(Clamp(typed, min, max, whole));
            }

            float slid = GUILayout.HorizontalSlider((float)value, (float)min, (float)max, GUILayout.ExpandWidth(true));
            if (Math.Abs(slid - value) > (whole ? 0.5 : 0.001))
            {
                double v = Clamp(slid, min, max, whole);
                if (!whole)
                    v = Math.Round(v, 1);
                set(v);
                value = v;
                s_typing.Remove(entry);
            }

            string shown = s_typing.TryGetValue(entry, out string text) ? text : Format(value, whole);
            GUI.SetNextControlName(control);
            string edited = GUILayout.TextField(shown, GUILayout.Width(60));
            if (edited != shown)
            {
                s_typing[entry] = edited;
                if (TryParse(edited, out double typed) && typed >= min && typed <= max && (!whole || typed == Math.Floor(typed)))
                    set(typed);
            }

            var e = Event.current;
            if (focused && e.type == EventType.KeyDown && (e.keyCode == KeyCode.Return || e.keyCode == KeyCode.KeypadEnter))
            {
                GUI.FocusControl(null);
                e.Use();
            }
        }

        private static bool TryParse(string s, out double v)
        {
            s = (s ?? "").Trim().Replace(',', '.');
            return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v);
        }

        private static double Clamp(double v, double min, double max, bool whole)
        {
            if (whole)
                v = Math.Round(v);
            return Math.Max(min, Math.Min(max, v));
        }

        private static string Format(double v, bool whole) =>
            whole ? ((long)Math.Round(v)).ToString(CultureInfo.InvariantCulture) : v.ToString("0.##", CultureInfo.InvariantCulture);
    }
}
