using System;
using System.Collections.Generic;
using Assets.Scripts.Craft;
using Assets.Scripts.Craft.Parts.Modifiers;
using UnityEngine;

namespace SP2Avionics
{
    /// <summary>
    /// Community crafts often carry their own HUD made of a text label on the glass (Nagi's "1PartHUD" and similar
    /// Funky Trees label HUDs). Drawn together with the mod's HUD the two overlap. This finds such labels in front
    /// of the pilot and hides them while the mod's HUD is on (or reports them, so the mod's glass HUD can step aside).
    /// </summary>
    internal sealed class CraftHudLabels
    {
        private AircraftScript _ac;
        private readonly List<Renderer> _renderers = new List<Renderer>();
        private float _rescanAt;
        private bool _hidden;

        public bool Found => _renderers.Count > 0;

        /// <param name="hide">true: hide the craft's label HUD; false: show it as built.</param>
        public void Update(AircraftScript ac, bool hide)
        {
            if (ac != _ac || (_renderers.Count == 0 && Time.unscaledTime > _rescanAt))
            {
                Restore();
                _ac = ac;
                _rescanAt = Time.unscaledTime + 5f; // labels can finish loading after the jet spawns
                Find(ac);
            }
            _hidden = hide;
            for (int i = _renderers.Count - 1; i >= 0; i--)
            {
                Renderer r = _renderers[i];
                if (r == null) { _renderers.RemoveAt(i); continue; }
                if (r.enabled == hide) r.enabled = !hide;
            }
        }

        public void Restore()
        {
            foreach (Renderer r in _renderers) if (r != null) r.enabled = true;
            _renderers.Clear();
        }

        private void Find(AircraftScript ac)
        {
            if (ac?.MainCockpit == null) return;
            Transform ck = CockpitRef.Pilot(ac);
            if (ck == null) return;
            int count = 0;
            foreach (LabelScript ls in ac.GetComponentsInChildren<LabelScript>(true))
            {
                string text = null;
                try { text = ls.Data?.DesignText; } catch { }
                if (!IsHudText(text)) continue;
                Vector3 rel = ck.InverseTransformPoint(ls.transform.position);
                if (rel.z <= 0f || rel.magnitude > 6f) continue; // in front of the pilot, inside the cockpit area
                foreach (Renderer r in ls.GetComponentsInChildren<Renderer>(true)) if (!_renderers.Contains(r)) _renderers.Add(r);
                count++;
            }
            if (count > 0)
                AvionicsPlugin.Log?.LogInfo($"Craft HUD: found {count} text-label HUD part(s) on the glass; they are hidden while the mod's HUD is on ([HUD] HideCraftLabelHud).");
        }

        /// <summary>A label that is a HUD: says so ("1PartHUD", "HUD"), or is a long Funky Trees display of flight data.</summary>
        private static bool IsHudText(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            // "HUD" alone also names buttons and display tabs ("HUD", "HUD BRT"); a HUD label is long Funky Trees text
            if (text.Length >= 200 && text.IndexOf("HUD", StringComparison.OrdinalIgnoreCase) >= 0 && text.IndexOf('{') >= 0) return true;
            if (text.Length < 400) return false;
            int braces = 0;
            foreach (char c in text) if (c == '{') braces++;
            if (braces < 5) return false;
            string[] data = { "Altitude", "IAS", "PitchAngle", "Heading", "AngleOfAttack", "RollAngle" };
            int hits = 0;
            foreach (string d in data) if (text.IndexOf(d, StringComparison.Ordinal) >= 0) hits++;
            return hits >= 2;
        }
    }
}
