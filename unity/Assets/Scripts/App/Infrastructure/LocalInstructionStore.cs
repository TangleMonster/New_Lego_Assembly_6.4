using System;
using System.Collections.Generic;
using UnityEngine;
using Newtonsoft.Json;
using Lego.Core.Ports;

namespace Lego.Infrastructure
{
    /// <summary>
    /// On-device mirror of ONE model's per-step instruction text, baked from the server's
    /// instructions_store by <c>server/export_instructions_unity.py</c> and loaded from
    /// <c>Resources/Instructions/&lt;serverModelId&gt;.json</c>. <see cref="Resolve"/> replays the
    /// SAME logic as the server's <c>GET /instructions/{step}?sub=&lt;node&gt;</c>, so the
    /// Step-Summary panel needs no per-step HTTP round-trip. The server keeps its own copy of
    /// this text to build VLM chat/verify prompts; this mirror is display-only.
    ///
    /// Parity with the server endpoint is proven byte-for-byte across every (step, sub) case for
    /// both models (see the export script header) — this class must stay a faithful port of that
    /// resolve algorithm, so change it in lock-step with the server endpoint.
    /// </summary>
    public sealed class LocalInstructionStore
    {
        const string ResourceDir = "Instructions";

        readonly string _orientation;
        readonly Dictionary<int, StepDoc> _byStep;

        LocalInstructionStore(ModelDoc doc)
        {
            _orientation = doc.orientation ?? "";
            _byStep = new Dictionary<int, StepDoc>();
            if (doc.steps != null)
                foreach (var s in doc.steps)
                    if (s != null) _byStep[s.step] = s;
        }

        /// <summary>Load a model's baked instructions from Resources, or null if none is bundled
        /// for that id (the caller then falls back to the HTTP gateway). Parse failures also return
        /// null rather than throwing, so a malformed file degrades to the server fetch.</summary>
        public static LocalInstructionStore LoadFromResources(string serverModelId)
        {
            if (string.IsNullOrEmpty(serverModelId)) return null;
            var asset = Resources.Load<TextAsset>($"{ResourceDir}/{serverModelId}");
            if (asset == null) return null;
            try
            {
                var doc = JsonConvert.DeserializeObject<ModelDoc>(asset.text);
                if (doc == null) return null;
                var g = doc.generated;
                // Log provenance so a stale baked file is diagnosable from a device logcat: src_md5
                // changes whenever any step text changes, so it reveals a forgotten re-export/rebuild.
                Debug.Log($"[LocalInstructionStore] loaded '{serverModelId}': " +
                          $"{(doc.steps != null ? doc.steps.Length : 0)} steps" +
                          (g != null ? $", src={g.source} md5={g.source_md5}" : ", no provenance"));
                return new LocalInstructionStore(doc);
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[LocalInstructionStore] parse failed for '{serverModelId}': {e.Message}");
                return null;
            }
        }

        /// <summary>Replicates the server endpoint: exact step lookup; optional sub-step node match
        /// (falls back to the merged step when the node isn't found — flat steps, unauthored slides);
        /// the shared orientation frame is always attached. Missing step → Ok=false with empty text
        /// (never null), matching the server's graceful-degrade contract.</summary>
        public StepInstruction Resolve(int step, string sub)
        {
            if (!_byStep.TryGetValue(step, out var s))
                return new StepInstruction
                {
                    Ok = false, Step = step, Document = "", Instruction = "",
                    Orientation = _orientation, Parts = Array.Empty<StepPart>()
                };

            if (!string.IsNullOrEmpty(sub) && s.substeps != null)
            {
                foreach (var ss in s.substeps)
                {
                    if (ss == null || ss.node != sub) continue;
                    // Empty sub-step parts fall back to the merged step's parts (server: `match.get('parts') or parts`).
                    StepPart[] subParts = (ss.parts != null && ss.parts.Length > 0)
                        ? MapParts(ss.parts) : MapParts(s.parts);
                    string instr = ss.instruction ?? "";
                    string partsLine = ss.parts_line ?? "";
                    string doc = $"Step {step} · {sub}.\n"
                               + (string.IsNullOrEmpty(partsLine) ? "" : $"Parts: {partsLine}.\n")
                               + $"Instruction: {instr}";
                    return new StepInstruction
                    {
                        Ok = true, Step = step, Document = doc, Instruction = instr,
                        Orientation = _orientation, Parts = subParts
                    };
                }
            }

            return new StepInstruction
            {
                Ok = true, Step = step, Document = s.document ?? "", Instruction = s.instruction ?? "",
                Orientation = _orientation, Parts = MapParts(s.parts)
            };
        }

        static StepPart[] MapParts(PartDoc[] src)
        {
            if (src == null) return Array.Empty<StepPart>();
            var outp = new StepPart[src.Length];
            for (int i = 0; i < src.Length; i++)
            {
                var p = src[i];
                outp[i] = new StepPart
                {
                    Color = p?.color, Name = p?.name, PartId = p?.part_id, Quantity = p?.quantity ?? 0
                };
            }
            return outp;
        }

        // ── JSON shapes (match export_instructions_unity.py output) ──
        [Serializable] class ModelDoc { public string model; public string orientation; public GenDoc generated; public StepDoc[] steps; }
        [Serializable] class GenDoc   { public string source; public string source_md5; public int steps; public int substeps; }
        [Serializable] class StepDoc  { public int step; public string document; public string instruction; public PartDoc[] parts; public SubDoc[] substeps; }
        [Serializable] class SubDoc   { public string node; public string instruction; public string parts_line; public PartDoc[] parts; }
        [Serializable] class PartDoc  { public string color; public string name; public string part_id; public int quantity; }
    }
}
