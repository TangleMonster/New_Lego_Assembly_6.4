using System.Collections.Generic;
using Lego.Core.Domain;

namespace Lego.Core.Messaging
{
    // ─────────────────────────── Commands (intents) ───────────────────────────
    // Published by ANY input source. Small readonly structs — no allocation, no behavior.

    public readonly struct NextStepCommand { }
    public readonly struct PrevStepCommand { }

    /// <summary>Jump to a top-level step's FIRST sub-step (1-based server step space). Published by the
    /// experimenter's remote /monitor control (relayed to the device in FrontierClock's snapshot-POST
    /// response); unlike the startup reconcile it works after the user has navigated.</summary>
    public readonly struct JumpToServerStepCommand
    {
        public readonly int ServerStep;
        public JumpToServerStepCommand(int serverStep) { ServerStep = serverStep; }
    }

    public readonly struct ZoomCommand
    {
        public readonly bool In;                 // true = zoom in, false = zoom out
        public ZoomCommand(bool zoomIn) { In = zoomIn; }
    }

    public readonly struct RotateCommand
    {
        public readonly bool Left;               // true = rotate left, false = rotate right
        public RotateCommand(bool left) { Left = left; }
    }

    public readonly struct RepeatHighlightCommand { }
    public readonly struct PlayReverseCommand { }

    /// <summary>The user's INTENT to verify placement (control panel / chat button / voice "check" / gesture).
    /// Handled by <c>VerifyAimController</c>, NOT VerificationModule directly: it shows the viewfinder, waits for
    /// the head to hold still on the model, captures ONE fresh metacam frame (updating the chat crop preview),
    /// and only then publishes <see cref="VerifyStoredFrameCommand"/> to run the actual check. Splitting the
    /// intent from the run is what lets the flow aim + auto-capture with zero typing.</summary>
    public readonly struct VerifyPlacementCommand { }

    /// <summary>INTERNAL: "a fresh frame is stored server-side — run the placement check against it NOW".
    /// Published ONLY by <c>VerifyAimController</c> after its aim+capture step succeeds; consumed ONLY by
    /// VerificationModule, which verifies against the stored frame WITHOUT capturing again (the aim controller
    /// already did). Kept distinct from <see cref="VerifyPlacementCommand"/> so the aim step sits cleanly
    /// between the user's intent and the VLM round-trip.</summary>
    public readonly struct VerifyStoredFrameCommand { }

    public readonly struct ReplayLastCommand { }
    public readonly struct ExportCoordinatesCommand { }

    /// <summary>Re-locate the active model back onto the ArUco board (animated recenter). Handled by the
    /// composition root, which forwards it to the ArUcoTrackingAppCoordinator. No-op while the model is
    /// grabbed or no coordinator is wired. Voice / gesture / debug publish the same command.
    /// A SHORT press on the Recenter button publishes THIS (one-shot positioning); a LONG press publishes
    /// <see cref="ToggleRealtimePositioningCommand"/>.</summary>
    public readonly struct RecenterCommand { }

    /// <summary>Toggle REAL-TIME positioning mode on/off. Published ONLY by a LONG-PRESS on the control-panel
    /// Recenter button — gestures never toggle the mode (per spec). Real-time = the model continuously tracks
    /// the physical board every frame + a grab-release flies it back onto the board + the three-quarter
    /// auto-rotate reveal is SUPPRESSED so positioning wins. Handled by the composition root, which forwards it
    /// to the ArUcoTrackingAppCoordinator and re-publishes the resulting <see cref="RealtimePositioningChanged"/>
    /// fact for the views.</summary>
    public readonly struct ToggleRealtimePositioningCommand { }

    /// <summary>FACT: real-time positioning mode changed. AnimationView suppresses the three-quarter reveal while
    /// <see cref="Active"/> is true (positioning wins — the model stays board-aligned instead of spinning to a
    /// presentation view) and snaps the model back to its board-aligned home when it turns on.</summary>
    public readonly struct RealtimePositioningChanged
    {
        public readonly bool Active;
        public RealtimePositioningChanged(bool active) { Active = active; }
    }

    /// <summary>FACT: the user grabbed / released the model (ArUcoTrackingAppCoordinator's grab gate, bridged
    /// onto the bus by the composition root). AnimationView yields the three-quarter auto-rotate reveal while
    /// <see cref="Grabbed"/> is true — the hand owns the model's pose, so navigation plays its fly-in from
    /// wherever the model is held instead of spinning it in the user's hand.</summary>
    public readonly struct ModelGrabChanged
    {
        public readonly bool Grabbed;
        public ModelGrabChanged(bool grabbed) { Grabbed = grabbed; }
    }

    /// <summary>Toggle the floating piece-id labels on the MAIN (assembled) model on/off — device-side button.</summary>
    public readonly struct ToggleBodyIdsCommand { }

    /// <summary>Flip BASELINE study mode on/off — device-side button (mirrors the ToggleBodyIds toggle pattern).
    /// Baseline suppresses ALL guidance motion (fly-in / submodel staging / placement-correction reproduce),
    /// keeping only the step highlight, and on a FAILED verify red-flashes the step's pieces instead of
    /// reproducing them. Handled by BaselineModeModule, which publishes a <see cref="BaselineModeChanged"/> fact.</summary>
    public readonly struct ToggleBaselineModeCommand { }

    /// <summary>Set BASELINE study mode to an explicit state (scripted / debug setup). Same effect as
    /// <see cref="ToggleBaselineModeCommand"/> but without depending on the current state.</summary>
    public readonly struct SetBaselineModeCommand
    {
        public readonly bool On;
        public SetBaselineModeCommand(bool on) { On = on; }
    }

    /// <summary>Switch the active LEGO model to the catalog entry at <see cref="Index"/> (absolute, not
    /// relative — the publisher computes wrap-around). Handled by the composition root's LoadModel.</summary>
    public readonly struct SwitchModelCommand
    {
        public readonly int Index;
        public SwitchModelCommand(int index) { Index = index; }
    }

    /// <summary>Editor/debug: verify the current step against a FIXED server-side image (no headset capture).</summary>
    public readonly struct DebugVerifyFixedImageCommand
    {
        public readonly string Image;
        public DebugVerifyFixedImageCommand(string image) { Image = image; }
    }

    /// <summary>Toggle EXPLODED-VIEW mode on/off — LEFT controller X button (no UI button). While the mode is
    /// on, both hands are tracked for the fist→open (explode) / open→fist (collapse) pose transitions, the
    /// model's position+scale are locked (rotation stays free) and screenshot mode is un-enterable. Turning
    /// the mode off while pieces are out collapses them first, then drops the mode. Handled by AnimationView
    /// (which owns all piece motion), state broadcast via <see cref="ExplodedViewChanged"/>.</summary>
    public readonly struct ToggleExplodedModeCommand { }

    /// <summary>Fly every currently-assembled piece OUTWARD into the exploded layout (gaps between all pieces).
    /// Published by the two-hand fist→open gesture; only honored while exploded-view mode is armed.</summary>
    public readonly struct ExplodeAllCommand { }

    /// <summary>Fly all exploded pieces back to their settled positions. Published by the two-hand
    /// open→fist gesture; only honored while pieces are out.</summary>
    public readonly struct CollapseAllCommand { }

    // (Chat is handled directly between ChatPanelView and IVlmGateway's events, so there is no
    //  chat command/fact on the bus — kept off the catalog to avoid duplicating the gateway events.)

    // ─────────────────────────── Facts (state changes) ───────────────────────────
    // Published AFTER state mutates. Views and modules react; publishers don't know who listens.

    public readonly struct StepChanged
    {
        public readonly int Index;               // SUB-STEP index (navigation cursor; == top-level on a flat model)
        public readonly int TopLevelIndex;       // owning top-level step index (0-based) = ServerStep - StepOffset
        public readonly int ServerStep;          // top-level step, 1-based (the server's step space)
        public readonly int Total;               // top-level step count (varies per model)
        public readonly StepPosition Position;   // hierarchical breadcrumb for the counter (top-level first)
        public readonly bool AtTopLevelBoundary; // current sub-step is the LAST of its top-level step (nothing staged)
        public readonly bool IsAttach;           // this nav stop SLIDES an assembled submodel into its parent
        public readonly IReadOnlyList<string> NewPieceNames;  // TOP-LEVEL new piece names (for legacy panels)
        public readonly bool Advancing;          // true when moving forward (fly-in should play)
        public readonly string SubNode;          // current sub-step's scene node (reveal leaf / slide boundary);
                                                 // "" on a flat step. Drives the sub-step-aware instruction fetch.
        public readonly bool IsInitialSync;      // true ONLY for the startup server reconcile — no highlight

        public StepChanged(int index, int topLevelIndex, int serverStep, int total, StepPosition position,
                           bool atTopLevelBoundary, bool isAttach, IReadOnlyList<string> newPieceNames,
                           bool advancing, string subNode = "", bool isInitialSync = false)
        {
            Index = index;
            TopLevelIndex = topLevelIndex;
            ServerStep = serverStep;
            Total = total;
            Position = position;
            AtTopLevelBoundary = atTopLevelBoundary;
            IsAttach = isAttach;
            NewPieceNames = newPieceNames;
            Advancing = advancing;
            SubNode = subNode ?? "";
            IsInitialSync = isInitialSync;
        }
    }

    public readonly struct PlacementResult
    {
        public readonly WrongPieceData[] WrongPieces;
        public readonly string Feedback;
        public readonly int StepIndex;

        public PlacementResult(WrongPieceData[] wrongPieces, string feedback, int stepIndex)
        {
            WrongPieces = wrongPieces;
            Feedback = feedback;
            StepIndex = stepIndex;
        }
    }

    /// <summary>Published when a guidance-animation window OPENS — the pieces of one nav stop actually start
    /// moving (flat fly-in, submodel staging, rigid slide, reverse fly-out, or a replay of any of those).
    /// Always paired with a <see cref="FlyInFinished"/> carrying the same step/kind/count — the pair is the
    /// study's animation-exposure record (treatment shows these windows, baseline shows none).</summary>
    public readonly struct FlyInStarted
    {
        public readonly int StepIndex;       // SUB-STEP index (navigation cursor) the animation belongs to
        public readonly string Kind;         // "flyin" | "replay" | "reverse"
        public readonly int PieceCount;

        public FlyInStarted(int stepIndex, string kind = "flyin", int pieceCount = 0)
        {
            StepIndex = stepIndex;
            Kind = kind;
            PieceCount = pieceCount;
        }
    }

    /// <summary>Published when the matching <see cref="FlyInStarted"/> window closes. <see cref="Completed"/>
    /// is false when the animation was interrupted mid-flight (navigation, model switch, a newer animation
    /// taking the pieces over) and they were snapped to their settled positions instead of landing.</summary>
    public readonly struct FlyInFinished
    {
        public readonly int StepIndex;
        public readonly string Kind;
        public readonly int PieceCount;
        public readonly bool Completed;

        public FlyInFinished(int stepIndex, string kind, int pieceCount, bool completed)
        {
            StepIndex = stepIndex;
            Kind = kind;
            PieceCount = pieceCount;
            Completed = completed;
        }
    }

    /// <summary>Published when a placement-correction reproduce batch starts moving its misplaced pieces
    /// (displaced pose → hold → animate home). Paired with a <see cref="CorrectionFinished"/>.</summary>
    public readonly struct CorrectionStarted
    {
        public readonly int StepIndex;       // TOP-LEVEL step index (the verify's coordinate space)
        public readonly int PieceCount;

        public CorrectionStarted(int stepIndex, int pieceCount = 0)
        {
            StepIndex = stepIndex;
            PieceCount = pieceCount;
        }
    }

    /// <summary>Published when the correction batch's LAST piece lands (<see cref="Completed"/> true), or the
    /// batch is stopped mid-tween (model switch / explode / a newer batch — false).</summary>
    public readonly struct CorrectionFinished
    {
        public readonly int StepIndex;
        public readonly int PieceCount;
        public readonly bool Completed;

        public CorrectionFinished(int stepIndex, int pieceCount, bool completed)
        {
            StepIndex = stepIndex;
            PieceCount = pieceCount;
            Completed = completed;
        }
    }

    public readonly struct ReverseStateChanged
    {
        public readonly bool IsHovering;
        public ReverseStateChanged(bool isHovering) { IsHovering = isHovering; }
    }

    /// <summary>Published AFTER the active LEGO model finished switching (incl. the initial load). Drives
    /// the control-panel selector label and any peripheral panel (e.g. PieceListPanel) that must rebuild.</summary>
    public readonly struct ModelSwitched
    {
        public readonly int Index;          // active catalog index
        public readonly int Total;          // catalog entry count (for selector wrap/enable)
        public readonly string DisplayName; // human label for the active model

        public ModelSwitched(int index, int total, string displayName)
        {
            Index = index;
            Total = total;
            DisplayName = displayName;
        }
    }

    /// <summary>Verification lifecycle for the UI (Idle=0, Capturing=1, AwaitingVlm=2, Done=3, Failed=4).</summary>
    public readonly struct VerifyStateChanged
    {
        public readonly int Status;
        public VerifyStateChanged(int status) { Status = status; }
    }

    /// <summary>Coalesced "a VLM round-trip is in flight" signal — true from when a placement VERIFY or a
    /// free-text CHAT is dispatched until its reply returns. Published by <c>AssistantBusyModule</c> (which
    /// folds together the VerifyStateChanged fact and the gateway's ChatStarted/ChatCompleted events) so a
    /// visualizer (the voice HUD's "thinking" model) and the voice listener (which pauses the mic while the
    /// assistant thinks) have ONE signal instead of each wiring both paths.</summary>
    public readonly struct AssistantBusyChanged
    {
        public readonly bool Busy;
        public AssistantBusyChanged(bool busy) { Busy = busy; }
    }

    /// <summary>Published AFTER baseline study mode flips. Views cache it: AnimationView suppresses fly-in + the
    /// placement-correction reproduce; HighlightView red-flashes the failed-verify step's pieces; the control
    /// panel reflects the on/off state on its button.</summary>
    public readonly struct BaselineModeChanged
    {
        public readonly bool On;
        public BaselineModeChanged(bool on) { On = on; }
    }

    /// <summary>Published AFTER the exploded-view state changes (mode armed/dropped, pieces out/home).
    /// Subscribers gate on it: MicrogestureCommandRouter blocks screenshot mode while <see cref="ModeOn"/>;
    /// ExplodedRotationLock pins the model's position+scale (rotation-only manipulation);
    /// GrabColliderFitter re-arms its settle window so the grab box grows/shrinks with the pieces;
    /// ViewManipulationView suppresses zoom. <see cref="Exploded"/> stays true for the whole collapse
    /// flight and drops only once every piece is back at its settled position.</summary>
    public readonly struct ExplodedViewChanged
    {
        public readonly bool ModeOn;     // X-toggled mode (hand tracking armed, screenshot blocked, position locked)
        public readonly bool Exploded;   // pieces currently out (or in the explode/collapse flight)

        public ExplodedViewChanged(bool modeOn, bool exploded)
        {
            ModeOn = modeOn;
            Exploded = exploded;
        }
    }

    /// <summary>FACT: screenshot (aiming) mode entered/left. Published by <c>MicrogestureCommandRouter</c> — the
    /// single choke point every entry (two-hand fist, controller A, chat/UI button) and exit path funnels
    /// through. <c>PieceIdLabelView</c> FORCE-shows the main-body id labels while <see cref="Active"/> is true
    /// (so the VLM screenshot always captures them) and restores the pre-entry visibility when it drops.</summary>
    public readonly struct ScreenshotModeChanged
    {
        public readonly bool Active;
        public ScreenshotModeChanged(bool active) { Active = active; }
    }
}
