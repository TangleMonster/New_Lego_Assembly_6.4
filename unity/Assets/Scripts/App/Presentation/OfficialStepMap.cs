using System.Collections.Generic;
using System.Globalization;
using UnityEngine;

namespace Lego.Presentation
{
    /// <summary>
    /// Nav-node → OFFICIAL printed-manual step display ("14", "14.1", "70+72") for models that ship a
    /// mapping asset at <c>Resources/OfficialSteps/&lt;serverModelId&gt;.txt</c> (tab-separated
    /// <c>node\tofficial</c> lines, baked from the three-way mapping xlsx by
    /// <c>server/update_official_step_map.py</c>). App steps and official steps are many-to-many at the
    /// top level but 1:1 per nav node, hence the node key. Models without an asset simply resolve
    /// nothing and callers fall back to the app-step display. Cached per model; never throws.
    /// </summary>
    public static class OfficialStepMap
    {
        static string _loadedId;
        static Dictionary<string, string> _map;   // null after a failed/absent load for _loadedId
        static string _total;                     // highest official step number, for the "/ total" field

        /// <summary>Resolve a nav node's official display for the given model. False when the model has
        /// no mapping asset or the node is unmapped.</summary>
        public static bool TryResolve(string serverModelId, string node, out string official, out string total)
        {
            official = total = null;
            if (string.IsNullOrEmpty(serverModelId) || string.IsNullOrEmpty(node)) return false;
            if (_loadedId != serverModelId) Load(serverModelId);
            if (_map == null || !_map.TryGetValue(node, out official)) return false;
            total = _total;
            return true;
        }

        static void Load(string serverModelId)
        {
            _loadedId = serverModelId;
            _map = null;
            _total = null;
            try
            {
                TextAsset asset = Resources.Load<TextAsset>("OfficialSteps/" + serverModelId);
                if (asset == null) return;
                var map = new Dictionary<string, string>(256);
                int maxOfficial = 0;
                bool paged = false;   // easy 60399: page-number refs ("p16") instead of step numbers
                foreach (string line in asset.text.Split('\n'))
                {
                    int tab = line.IndexOf('\t');
                    if (tab <= 0) continue;
                    string node = line.Substring(0, tab).Trim();
                    string official = line.Substring(tab + 1).Trim();
                    if (node.Length == 0 || official.Length == 0) continue;
                    map[node] = official;
                    foreach (string raw in official.Replace("+", ",").Split(','))
                    {
                        string part = raw.Trim();
                        if (part.Length > 1 && (part[0] == 'p' || part[0] == 'P'))
                        {
                            paged = true;
                            part = part.Substring(1);
                        }
                        if (double.TryParse(part, NumberStyles.Float, CultureInfo.InvariantCulture, out double v)
                            && (int)v > maxOfficial)
                            maxOfficial = (int)v;
                    }
                }
                if (map.Count == 0) return;
                _map = map;
                // Page-based manuals end on the last spread's RIGHT page (left + 1).
                _total = (paged ? "p" + (maxOfficial + 1) : maxOfficial.ToString(CultureInfo.InvariantCulture));
            }
            catch { _map = null; }   // display fallback only — never break the counter
        }
    }
}
