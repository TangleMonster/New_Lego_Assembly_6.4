using System;
using UnityEngine;
using UnityEngine.UI;
using TMPro;

/// <summary>
/// Attach-and-forget recording feedback for a voice (dictation) button — the feedback lives ON the button the
/// user just pressed, co-located with the action, so "am I being recorded?" is answered right where they are
/// looking. While a dictation is RECORDING the button glows red and pulses in scale ("● recording"); while
/// TRANSCRIBING it shows amber; then everything restores. Scale pulsing is deliberate: it works on both
/// plain-uGUI and Meta-UISet skinned buttons without touching their own image/state visuals.
///
/// The red glow lands on whatever the button actually SHOWS:
///   • a text label  → its text turns red ("● Stop"), or
///   • an ICON image → the icon itself is tinted red (an icon-only button has no visible label, so the icon IS
///     the "red dot"). Meta-UISet icon buttons keep a disabled "Text" child around; the old label auto-find
///     grabbed that hidden TMP and wrote the red "● Stop" where nobody could see it — leaving an icon button
///     with no recording feedback at all. We now (a) skip inactive labels and (b) tint the visible icon.
///
/// Panels attach it from code (<see cref="Attach"/>) after resolving their VoiceController — zero scene wiring.
/// Listens to <see cref="VoiceController.DictationStatusChanged"/>, which is global (only one dictation can run
/// at a time), so every voice button in view flips red together — a feature, not a bug: red = mic is hot.
/// </summary>
public sealed class VoiceButtonRecordingFx : MonoBehaviour
{
    [Tooltip("Pulse rate while recording (cycles per second).")]
    [SerializeField] private float pulseHz = 1.4f;
    [Tooltip("Peak extra scale while recording (0.08 = grows to 108%).")]
    [SerializeField] private float pulseScale = 0.08f;

    static readonly Color RecordingRed     = new(0.95f, 0.32f, 0.32f, 1f);
    static readonly Color TranscribingAmber = new(1f, 0.78f, 0.25f, 1f);

    VoiceController _vc;
    TMP_Text _label;
    Graphic  _icon;          // the button's visible glyph (icon-only buttons feed the glow here, not a label)
    string _recordingText = "● Stop";
    string _idleText;
    Color  _idleLabelColor;
    Color  _idleIconColor = Color.white;
    Vector3 _idleScale;
    bool _recording, _bound;

    /// <summary>
    /// Attach the fx to a voice button (idempotent). <paramref name="label"/> optional — auto-found (visible ones
    /// only) in the button's children otherwise. <paramref name="recordingText"/> lets tiny buttons use a shorter
    /// label. <paramref name="icon"/> optional — auto-found (a child named "Icon") otherwise; it's what an
    /// icon-only button tints red for its recording feedback.
    /// </summary>
    public static VoiceButtonRecordingFx Attach(Button button, VoiceController vc,
                                                TMP_Text label = null, string recordingText = "● Stop",
                                                Graphic icon = null)
    {
        if (button == null || vc == null) return null;
        var fx = button.GetComponent<VoiceButtonRecordingFx>();
        if (fx == null) fx = button.gameObject.AddComponent<VoiceButtonRecordingFx>();
        fx._recordingText = recordingText;
        if (label != null) fx._label = label;
        if (icon != null)  fx._icon  = icon;
        fx.Bind(vc);
        return fx;
    }

    void Bind(VoiceController vc)
    {
        if (_bound) return;
        _vc = vc;
        // Auto-find a label only if it's actually VISIBLE — a Meta-UISet icon button keeps a disabled "Text"
        // child whose TMP would otherwise soak up the red "● Stop" out of sight. Then find the icon to tint,
        // so an icon-only button still shows the red recording state.
        if (_label == null) _label = FindVisibleLabel();
        if (_icon  == null) _icon  = FindIcon();

        _idleText       = _label != null ? _label.text  : null;
        _idleLabelColor = _label != null ? _label.color : Color.white;
        if (_icon != null) _idleIconColor = _icon.color;
        _idleScale      = transform.localScale;
        _vc.DictationStatusChanged += OnStatus;
        _bound = true;
    }

    /// <summary>First TMP_Text under the button that is enabled WITHIN the button subtree — a hidden (disabled)
    /// label is skipped so the red glow never lands where it can't be seen. Judged local to the button, not the
    /// whole scene, so it's correct even when the panel is currently hidden at wire time.</summary>
    TMP_Text FindVisibleLabel()
    {
        foreach (var t in GetComponentsInChildren<TMP_Text>(true))
            if (t != null && ActiveWithinButton(t.transform)) return t;
        return null;
    }

    /// <summary>The button's icon glyph: a child Image (enabled within the button subtree) whose name contains
    /// "icon" (the Meta-UISet convention). Deliberately narrow — matching by name avoids tinting the accent
    /// backplate. Null on plain text buttons, which use the label path instead.</summary>
    Graphic FindIcon()
    {
        foreach (var img in GetComponentsInChildren<Image>(true))
        {
            if (img == null || !ActiveWithinButton(img.transform)) continue;
            if (img.gameObject.name.IndexOf("icon", StringComparison.OrdinalIgnoreCase) >= 0)
                return img;
        }
        return null;
    }

    /// <summary>True if <paramref name="t"/> and every ancestor up to (and excluding) this button are locally
    /// active. Independent of whether the panel above the button is currently shown — a disabled node inside the
    /// button (the Meta-UISet "Text" child) is what we want to detect, not the panel's visibility.</summary>
    bool ActiveWithinButton(Transform t)
    {
        for (var n = t; n != null && n != transform; n = n.parent)
            if (!n.gameObject.activeSelf) return false;
        return true;
    }

    void OnDestroy()
    {
        if (_vc != null && _bound) _vc.DictationStatusChanged -= OnStatus;
    }

    void OnDisable() { if (_bound) Restore(); }   // never leave a hidden panel's button stuck mid-pulse

    void OnStatus(VoiceController.DictationStatus s)
    {
        switch (s)
        {
            case VoiceController.DictationStatus.Recording:
                _recording = true;
                SetLabel(_recordingText, RecordingRed);
                SetIcon(RecordingRed);
                break;
            case VoiceController.DictationStatus.Transcribing:
                _recording = false;
                transform.localScale = _idleScale;
                SetLabel("…", TranscribingAmber);
                SetIcon(TranscribingAmber);
                break;
            default:   // Done / Empty / Failed
                Restore();
                break;
        }
    }

    void Update()
    {
        if (!_recording) return;
        // Breathing pulse: scale swells and the red glyph brightens in sync — reads as "live" at a glance.
        // Re-applied every frame so a one-shot theme/animator color write can't leave the glow behind.
        float w = 0.5f + 0.5f * Mathf.Sin(Time.unscaledTime * pulseHz * 2f * Mathf.PI);
        transform.localScale = _idleScale * (1f + pulseScale * w);
        Color lit = Color.Lerp(RecordingRed, Color.white, 0.35f * w);
        if (_label != null) _label.color = lit;
        if (_icon  != null) _icon.color  = lit;
    }

    void Restore()
    {
        _recording = false;
        transform.localScale = _idleScale == Vector3.zero ? Vector3.one : _idleScale;
        SetLabel(_idleText, _idleLabelColor);
        if (_icon != null) _icon.color = _idleIconColor;
    }

    void SetLabel(string t, Color c)
    {
        if (_label == null) return;
        if (t != null) _label.text = t;
        _label.color = c;
    }

    void SetIcon(Color c)
    {
        if (_icon != null) _icon.color = c;
    }
}
