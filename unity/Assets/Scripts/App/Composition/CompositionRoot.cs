using System;
using System.Collections;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using Lego.Core.Config;
using Lego.Core.Domain;
using Lego.Core.Messaging;
using Lego.Core.Ports;
using Lego.Application;
using Lego.Infrastructure;
using Lego.Presentation;
using Lego.Study;
using TryAR.MarkerTracking;

namespace Lego.Composition
{
    /// <summary>
    /// The SINGLE scene wiring point — replaces the AssemblyStepController monolith. In Awake it builds the
    /// MODEL-INDEPENDENT graph ONCE (bus, infrastructure→ports, the shared StepState, the Application
    /// modules, and every View's Init), then calls <see cref="LoadModel"/> for the catalog's default model.
    ///
    /// Multi-model: <see cref="LoadModel"/> is re-runnable (driven by <see cref="SwitchModelCommand"/>). It
    /// RE-POINTS the persistent views/modules at the new model rather than rebuilding the graph — so the bus,
    /// the View subscriptions (and their order), and the shared StepState instance all survive a switch.
    /// INVARIANT: View.Init and module ctors run EXACTLY ONCE here; LoadModel calls re-point methods only
    /// (no Subscribe / AddListener / += — those are append-only and would double-dispatch on a switch).
    /// </summary>
    [DefaultExecutionOrder(-100)]
    public sealed class CompositionRoot : MonoBehaviour
    {
        [Header("Config (ScriptableObject assets)")]
        [SerializeField] private ServerConfig serverConfig;

        [Header("Server auto-discovery (remote deployment)")]
        [Tooltip("On device, find the server PC's LAN IP via a UDP broadcast probe instead of hard-coding it " +
                 "in ServerConfig (the participant-home server has an unknown DHCP address). No-op in the Editor " +
                 "(Quest Link uses ServerConfig's 'localhost').")]
        [SerializeField] private bool autoDiscoverServer = true;
        [Tooltip("UDP port the server's discovery listener binds. Must match server.py's DISCOVERY_PORT (8001).")]
        [SerializeField] private int discoveryPort = 8001;

        [Header("Models")]
        [Tooltip("The registered LEGO models + their scene roots. LoadModel switches between them.")]
        [SerializeField] private ModelCatalog modelCatalog;

        [Header("Startup GPU warm (optional, kills first-render hitch)")]
        [Tooltip("OPTIONAL extra: a recorded ShaderVariantCollection, compiled at boot via WarmUp(). Usually " +
                 "unnecessary — the runtime warm below compiles the exact on-device variants (incl. XR stereo-" +
                 "instancing + URP global keywords, which an Editor-recorded SVC misses) by actually drawing. " +
                 "Keep for hand-curated extras (e.g. runtime-created materials). Empty = safe no-op.")]
        [SerializeField] private ShaderVariantCollection shaderWarmup;
        [Tooltip("At boot, (a) push every model's mesh vertex/index buffers to the GPU and (b) compile every " +
                 "model material's shader variants/PSOs by drawing ONE sub-pixel representative mesh per unique " +
                 "material through the real render pipeline — both spread across frames. Kills the first-draw " +
                 "hitch when an inactive model is switched in or a future step is first revealed (shader compile " +
                 "on the render thread is the main cause of that stutter). The warm draws are invisible (0.0001 " +
                 "scale in front of the camera), so the active model never flickers.")]
        [SerializeField] private bool warmAllModelMeshesAtStartup = true;

        [Header("Infrastructure (scene component)")]
        [Tooltip("Wraps LlmAgent + CustomBackendProvider + ImageUploader. Wire its own refs in the Inspector.")]
        [SerializeField] private CustomBackendVlmGateway vlmGateway;

        [Header("Views (scene components)")]
        [SerializeField] private StepView stepView;
        [SerializeField] private AnimationView animationView;
        [SerializeField] private HighlightView highlightView;
        [SerializeField] private ViewManipulationView viewManipulationView;
        [SerializeField] private ControlPanelView controlPanelView;
        [SerializeField] private ChatPanelView chatPanelView;
        [SerializeField] private PieceIdLabelView pieceIdLabelView;

        [Header("Board tracking (optional)")]
        [Tooltip("Re-pointed at the active model on a switch so the switched-in model is board-tracked.")]
        [SerializeField] private ArUcoTrackingAppCoordinator arucoCoordinator;

        MessageBus _bus;
        readonly List<IDisposable> _modules = new List<IDisposable>();

        // Persistent, re-pointed across switches (built once in Awake).
        StepState _step;
        VerificationState _verificationState;
        NavigationModule _navigation;
        IServerGateway _server;

        int _activeIndex;
        // Bumped per switch; async server continuations bail when superseded by a newer switch.
        int _switchGeneration;

        // Server-discovery lifetime (device only). The retry loop runs until a server answers or teardown;
        // OnDestroy cancels it so a late relaunch/scene-exit doesn't keep probing or touch destroyed objects.
        bool _destroyed;
        CancellationTokenSource _discoveryCts;

        // Coordinator grab → bus bridge (kept so OnDestroy can unsubscribe; the coordinator outlives reloads).
        Action<bool> _grabBridge;

        // Most recent StepChanged seen on the bus — lets late joiners (panels inactive at scene load,
        // or rebuilt after a model switch) PULL the current step instead of waiting for the next push.
        StepChanged _lastStep;
        bool _hasLastStep;

        /// <summary>The running root, for editor tooling and not-yet-migrated input sources (voice/gesture/
        /// debug) to publish commands. Null in edit mode / between scenes. Prefer injecting the bus where possible.</summary>
        public static CompositionRoot Active { get; private set; }

        /// <summary>Steps-root of the currently-active model (for peripheral panels that rebuild on switch).</summary>
        public GameObject ActiveStepsRoot
        {
            get { ModelCatalog.Entry e = modelCatalog != null ? modelCatalog.Get(_activeIndex) : null; return e != null ? e.stepsRoot : null; }
        }

        /// <summary>The step-geometry authority (owns the flattened sub-step model). Peripheral panels use it to
        /// resolve the CURRENT sub-step's leaf pieces — e.g. the piece tray highlights them. Shared across models
        /// (re-pointed internally on a switch), so hold the accessor, not a cached instance.</summary>
        public StepView ActiveStepView => stepView;

        /// <summary>Number of registered models (for selectors). 0 if not wired.</summary>
        public int ModelCount => modelCatalog != null ? modelCatalog.Count : 0;

        /// <summary>Index of the currently-active model in the catalog.</summary>
        public int ActiveModelIndex => _activeIndex;

        /// <summary>The active model's server id ("car_easy"/"car_hard") — the key peripheral views use for
        /// per-model Resources lookups (official-step map, instruction mirror). Null before the first load.</summary>
        public string ActiveServerModelId { get; private set; }

        /// <summary>True while BASELINE study mode is on ("Set B") — for peripheral panels that need the current
        /// state on demand (e.g. the experiment-marker log tags), since BaselineModeChanged only fires on flips.</summary>
        public bool BaselineModeOn => _baselineMode != null && _baselineMode.On;
        BaselineModeModule _baselineMode;

        /// <summary>The server gateway, for peripheral panels that need request/response calls (e.g. the
        /// Step-Summary panel fetching instruction text). Null until Awake wiring completes.</summary>
        public IServerGateway Server => _server;

        /// <summary>The server endpoint config (host/port may be re-pointed by discovery at runtime), for
        /// zero-wiring components that POST to endpoints outside the gateway (FrontierClock's /monitor
        /// snapshots). Null when the scene reference is missing.</summary>
        public ServerConfig ServerEndpoint => serverConfig;

        /// <summary>Publish a command/fact onto the running bus (no-op if not wired).</summary>
        public void Send<T>(in T msg) => _bus?.Publish(msg);

        /// <summary>Forward a free-form chat prompt to the VLM (the 'chat' intent from voice). The reply
        /// streams back via the gateway's ChatDelta/ChatCompleted, which ChatPanelView displays.</summary>
        public void SendChat(string text)
        {
            if (vlmGateway != null && !string.IsNullOrWhiteSpace(text))
                vlmGateway.SendChat(text, _step != null ? _step.ServerStep : 1);
        }

        /// <summary>Subscribe a legacy/peripheral component (voice, gesture, debug, side panels) to a bus
        /// fact. Dispose the result to unsubscribe. Returns null if the root isn't wired yet — guard with ?.</summary>
        public IDisposable Subscribe<T>(Action<T> handler) => _bus?.Subscribe(handler);

        /// <summary>The most recent <see cref="StepChanged"/> published on the bus, if any. Panels that come
        /// alive late (inactive at scene load, minimized, or rebuilt on a model switch) use this to show the
        /// CURRENT step immediately instead of staying blank until the user navigates.</summary>
        public bool TryGetLastStep(out StepChanged last) { last = _lastStep; return _hasLastStep; }

        void Awake()
        {
            RequestRuntimePermissions();

            // Compile all recorded shader variants up-front (boot, behind the loading screen) so the first draw of
            // any model / the highlight doesn't stall the render thread compiling them. No-op until an SVC is wired.
            if (shaderWarmup != null) shaderWarmup.WarmUp();

            if (!Check(stepView, nameof(stepView)) || !Check(serverConfig, nameof(serverConfig)) ||
                !Check(modelCatalog, nameof(modelCatalog)))
            {
                Debug.LogError("[CompositionRoot] Missing critical references — aborting wiring.");
                return;
            }
            if (modelCatalog.Count == 0)
            {
                Debug.LogError("[CompositionRoot] ModelCatalog has no entries — aborting wiring.");
                return;
            }

            // REMOTE DEPLOYMENT: before ANY server call, apply the last-known server host from disk so the
            // startup step-sync below already targets it. A background UDP probe (kicked after wiring) then
            // confirms / refreshes it. Editor is untouched (ServerConfig's 'localhost' is correct for Link).
            ApplyCachedServerHost();

            // Message bus — the only way modules and views talk.
            _bus = new MessageBus();

            // Trigger audio feedback — Meta's official button-press cue on EVERY command, regardless of input
            // source (control panel / voice / gesture / micro-gesture / debug), since they all publish the same
            // commands here. Wired FIRST on purpose: dispatch order = subscription order, so the cue plays
            // before any module/view handles the command — a heavy or throwing downstream handler can neither
            // delay nor swallow the click. Added at runtime so no scene wiring is needed (clip loads from
            // Resources); it lives on this GameObject and tears down its bus subscriptions with it.
            gameObject.AddComponent<TriggerSoundView>().Init(_bus);

            // Study logging — mirrors EVERY bus command/fact plus session lifecycle, clock offset and batched
            // uploads into StudyLog (local JSONL + server). Runtime-added like TriggerSoundView (zero scene
            // wiring); wired right after the bus exists so it observes every message from the first publish.
            gameObject.AddComponent<StudyLoggerView>().Init(_bus, serverConfig);

            // Infrastructure — bind concretions to ports HERE.
            IRunLogger logger = new FileRunLogger();
            // Instructions are served ON-DEVICE from a baked per-model store (no per-step round-trip);
            // every other call (step/coords/verify/model) still hits the HTTP server, which keeps its own
            // copy of the text for VLM prompts. Seed the active model from the default profile because the
            // initial load does NOT announce it via SetActiveModelAsync (the server already serves default).
            LegoModelProfile defaultProfile = modelCatalog.Get(modelCatalog.DefaultIndex)?.profile;
            string defaultModelId = defaultProfile != null ? defaultProfile.serverModelId : null;
            _server = new LocalFirstServerGateway(
                new HttpServerGateway(serverConfig, logger, defaultModelId),
                LocalInstructionStore.LoadFromResources,
                defaultModelId);
            IVlmGateway vlm = vlmGateway;   // the scene MonoBehaviour, used through the port

            // Shared client-owned state (re-pointed per model via Reconfigure). Start empty — LoadModel fills it.
            _step = new StepState(0);
            _verificationState = new VerificationState();
            AssemblyModel placeholder = AssemblyModel.FromStepPieceNames(Array.Empty<IReadOnlyList<string>>());

            // Application modules (POCOs, disposed on destroy) — built ONCE; re-pointed via SetModel etc.
            _navigation = new NavigationModule(_bus, _step, placeholder, _server);
            _modules.Add(_navigation);
            _modules.Add(new CoordinateExportModule(_bus, _server, stepView, logger));
            // Baseline study-mode flag (device-toggleable). Bus-only + model-independent, so it lives among the
            // persistent modules and survives a model switch. Views read its BaselineModeChanged fact.
            _baselineMode = new BaselineModeModule(_bus);
            _modules.Add(_baselineMode);
            if (Check(vlm, nameof(vlmGateway)))
            {
                _modules.Add(new ActionDispatchModule(_bus, _step, vlm, _verificationState));
                _modules.Add(new VerificationModule(_bus, _step, vlm, _server, logger, _verificationState));
                // Folds verify + chat into one AssistantBusyChanged fact (voice HUD "thinking" model + mic pause).
                _modules.Add(new AssistantBusyModule(_bus, vlm));
                // AIM step of the verify flow: turns the VerifyPlacementCommand intent into "aim → hold head still
                // → auto-capture one fresh frame → VerifyStoredFrameCommand" (which VerificationModule runs).
                // Runtime-added (like TriggerSoundView) so no scene wiring — it finds the ScreenshotCapture itself.
                gameObject.AddComponent<VerifyAimController>().Init(_bus);
            }

            // Views — Init order matters. StepView subscribes to StepChanged FIRST so it activates the
            // step before AnimationView (next subscriber) flies the pieces in. Each Init runs exactly once.
            stepView.Init(_bus);
            if (animationView != null)         animationView.Init(_bus, stepView);
            if (highlightView != null)         highlightView.Init(_bus, stepView);
            if (viewManipulationView != null)  viewManipulationView.Init(_bus, stepView);
            if (pieceIdLabelView != null)      pieceIdLabelView.Init(_bus, stepView);
            if (controlPanelView != null)      controlPanelView.Init(_bus);
            if (chatPanelView != null)         chatPanelView.Init(vlm, _step);

            // Switch command (control panel / voice / gesture / debug all publish this). KIOSK GATE: during
            // an active vr_* study session the participant must stay on the assigned model — drop the switch
            // and record it as a protocol violation instead.
            _modules.Add(_bus.Subscribe<SwitchModelCommand>(c =>
            {
                // The experimenter's remote /monitor commands are exempt from the kiosk gate (synchronous
                // bus dispatch keeps the ambient "remote" source visible here).
                if (StudySession.KioskActive && StudyInput.Current != StudySource.Remote)
                {
                    StudySession.LogViolation("model_switch_blocked", "index=" + c.Index);
                    return;
                }
                LoadModel(c.Index, isInitial: false);
            }));

            // Cache the latest step fact for TryGetLastStep (late-joining panels pull it on enable).
            _modules.Add(_bus.Subscribe<StepChanged>(e => { _lastStep = e; _hasLastStep = true; }));

            // Recenter command — forward to the board tracker (no-op if no coordinator is wired). Lets the
            // control panel / voice / gesture publish a recenter without holding the coordinator reference.
            _modules.Add(_bus.Subscribe<RecenterCommand>(_ => { if (arucoCoordinator != null) arucoCoordinator.RecenterToBoard(); }));

            // Bridge the coordinator's grab gate onto the bus: while the hand holds the model, AnimationView
            // yields the three-quarter auto-rotate reveal (grab wins over the presentation spin).
            if (arucoCoordinator != null)
            {
                _grabBridge = grabbed => _bus.Publish(new ModelGrabChanged(grabbed));
                arucoCoordinator.GrabbedChanged += _grabBridge;
            }

            // Real-time positioning toggle (LONG-PRESS on the Recenter button). Flip the coordinator's mode, then
            // broadcast the new state so AnimationView can suppress / restore the three-quarter auto-rotate reveal.
            _modules.Add(_bus.Subscribe<ToggleRealtimePositioningCommand>(_ =>
            {
                if (arucoCoordinator == null) return;
                arucoCoordinator.ToggleRealtimePositioning();
                _bus.Publish(new RealtimePositioningChanged(arucoCoordinator.IsRealtimePositioning));
            }));

            Active = this;

            // Load the default model (the only StepChanged-publishing path on startup; reconciles to the
            // server's step since the server is already on its default model).
            LoadModel(modelCatalog.DefaultIndex, isInitial: true);

            // REMOTE DEPLOYMENT: probe the LAN for the server in the background. If it resolves a host that
            // differs from the one the startup sync just used (first launch / DHCP moved the server), re-point
            // ServerConfig and re-reconcile the step. Fire-and-forget; continuation resumes on the main thread.
            KickServerDiscovery();

            // Pre-upload every model's mesh buffers + pre-compile every model material's shader variants so a
            // later switch / step-reveal doesn't hitch.
            if (warmAllModelMeshesAtStartup) StartCoroutine(WarmAllModelGpuResources());
        }

        /// <summary>One (mesh, material, submesh) warm-draw — a representative mesh for a unique material.</summary>
        struct WarmDraw { public Mesh mesh; public Material material; public int submesh; }

        /// <summary>Boot-time GPU warm, two halves, both walking every catalog model's steps-root (inactive
        /// models + future steps included):
        /// (1) MESH — force each unique mesh's vertex/index buffers onto the GPU now
        /// (<see cref="Mesh.UploadMeshData"/>), one model per frame. Removes the first-upload spike on model
        /// switch / step reveal. <c>markNoLongerReadable:false</c> keeps the CPU copy — other code (piece-id
        /// anchors, size metrics) still reads mesh data. Frustum-independent, never flickers the active model.
        /// (2) SHADER/PSO — draw ONE sub-pixel representative mesh per unique material through the REAL render
        /// pipeline (<see cref="Graphics.DrawMesh"/>, a few per frame). Unlike an Editor-recorded
        /// ShaderVariantCollection, this compiles the EXACT runtime variants — including the XR stereo-instancing
        /// and URP global-keyword combinations an SVC recorded on desktop misses — so the first real draw of a
        /// switched-in model / newly revealed step doesn't compile shaders on the render thread. The draws sit
        /// 0.5 m in front of the camera (inside the frustum, so not culled; beyond the near plane, so not
        /// clipped) at 0.0001 scale (sub-pixel: invisible). Variant count is per unique MATERIAL, not per mesh,
        /// so this is ~a dozen draws per model, not hundreds. Highlight shaders are warmed separately by
        /// <see cref="HighlightView.PrewarmModel"/>.</summary>
        IEnumerator WarmAllModelGpuResources()
        {
            if (modelCatalog == null) yield break;
            var uploaded = new HashSet<Mesh>();
            var seenMaterials = new HashSet<Material>();
            var warmDraws = new List<WarmDraw>();
            var filters = new List<MeshFilter>();
            var skinned = new List<SkinnedMeshRenderer>();
            for (int i = 0; i < modelCatalog.Count; i++)
            {
                ModelCatalog.Entry e = modelCatalog.Get(i);
                GameObject root = e != null ? e.stepsRoot : null;
                if (root == null) continue;

                root.transform.GetComponentsInChildren(true, filters);   // include inactive: future steps + inactive models
                foreach (MeshFilter mf in filters)
                {
                    Mesh m = mf != null ? mf.sharedMesh : null;
                    if (m == null) continue;
                    if (uploaded.Add(m)) m.UploadMeshData(false);
                    CollectWarmDraws(m, mf.GetComponent<MeshRenderer>(), seenMaterials, warmDraws);
                }
                root.transform.GetComponentsInChildren(true, skinned);
                foreach (SkinnedMeshRenderer smr in skinned)
                {
                    Mesh m = smr != null ? smr.sharedMesh : null;
                    if (m == null) continue;
                    if (uploaded.Add(m)) m.UploadMeshData(false);
                    CollectWarmDraws(m, smr, seenMaterials, warmDraws);
                }
                yield return null;   // one model per frame — keeps the warm from spiking a single boot frame
            }

            // Shader/PSO half. DrawMesh submits for ONE frame only, so each batch is issued then yielded.
            // ShadowCastingMode.On also compiles the ShadowCaster pass variant (skipped for free if no
            // shadow-casting light is active). Matrix is rebuilt per frame from the camera so head motion
            // can't move the draws out of the frustum mid-warm.
            const int drawsPerFrame = 8;
            for (int start = 0; start < warmDraws.Count; start += drawsPerFrame)
            {
                Camera cam = Camera.main;
                if (cam == null) yield break;   // no camera yet — abort rather than warm nothing repeatedly
                Transform ct = cam.transform;
                Matrix4x4 trs = Matrix4x4.TRS(ct.position + ct.forward * 0.5f, ct.rotation, Vector3.one * 0.0001f);
                int end = Mathf.Min(start + drawsPerFrame, warmDraws.Count);
                for (int i = start; i < end; i++)
                    Graphics.DrawMesh(warmDraws[i].mesh, trs, warmDraws[i].material, 0, null, warmDraws[i].submesh,
                                      null, UnityEngine.Rendering.ShadowCastingMode.On, true);
                yield return null;
            }
        }

        /// <summary>Record one warm-draw per not-yet-seen material on <paramref name="r"/>, using
        /// <paramref name="mesh"/> as the representative geometry (its real vertex layout gives the PSO the
        /// correct input signature). Submesh index mirrors how the renderer maps materials to submeshes.</summary>
        static void CollectWarmDraws(Mesh mesh, Renderer r, HashSet<Material> seen, List<WarmDraw> draws)
        {
            if (r == null) return;
            Material[] mats = r.sharedMaterials;
            for (int s = 0; s < mats.Length; s++)
            {
                Material mat = mats[s];
                if (mat == null || !seen.Add(mat)) continue;
                draws.Add(new WarmDraw { mesh = mesh, material = mat, submesh = Mathf.Min(s, mesh.subMeshCount - 1) });
            }
        }

        /// <summary>
        /// Make <paramref name="index"/> the active model — re-points views/modules/server. Order is
        /// load-bearing (see inline numbers). isInitial honors the server's current step (startup reconcile);
        /// a switch resets to step 1 (client + server) and republishes locally to avoid a server race.
        /// </summary>
        /// <summary>The group names whose submodel entries are flagged lockstepSiblings in
        /// <paramref name="config"/> (empty for none/null) — fed to StepView before the sub-step build.</summary>
        static List<string> CollectLockstepGroups(FlyInConfig config)
        {
            var names = new List<string>();
            if (config?.submodels != null)
                foreach (FlyInSubmodelEntry s in config.submodels)
                    if (s != null && s.lockstepSiblings && !string.IsNullOrEmpty(s.groupName))
                        names.Add(s.groupName);
            return names;
        }

        void LoadModel(int index, bool isInitial)
        {
            if (modelCatalog == null || modelCatalog.Count == 0) return;
            index = Mathf.Clamp(index, 0, modelCatalog.Count - 1);
            ModelCatalog.Entry entry = modelCatalog.Get(index);
            if (entry == null || entry.profile == null || entry.modelRoot == null || entry.stepsRoot == null)
            {
                Debug.LogError($"[CompositionRoot] Catalog entry {index} is incomplete (profile/modelRoot/stepsRoot).");
                return;
            }

            int gen = ++_switchGeneration;
            _activeIndex = index;
            LegoModelProfile profile = entry.profile;

            // 1) Halt all motion/highlights on the OUTGOING model BEFORE it is deactivated (so no piece is
            //    left displaced / highlighted and no coroutine writes to a soon-inactive transform). Drop
            //    any in-flight verify — its coords were computed against the old model.
            if (animationView != null) animationView.StopAllAndSnapHome();
            if (highlightView != null) highlightView.StopAndClear();
            _verificationState.Status = VerifyStatus.Idle;
            _bus.Publish(new VerifyStateChanged((int)VerifyStatus.Idle));

            // 2) Exactly one model root active.
            for (int i = 0; i < modelCatalog.Count; i++)
            {
                ModelCatalog.Entry e = modelCatalog.Get(i);
                if (e != null && e.modelRoot != null) e.modelRoot.SetActive(i == index);
            }

            // 3) Re-point the step geometry, then rebuild the pure model from the new hierarchy. The profile's
            //    lockstep-flagged submodel groups must be known BEFORE the sub-step model is built (the zip of
            //    symmetric siblings is baked into the nav stops).
            stepView.SetLockstepGroups(CollectLockstepGroups(profile.flyInConfig));
            stepView.SetStepsRoot(entry.stepsRoot);
            AssemblyModel model = AssemblyModel.FromStepPieceNames(stepView.AllStepChildNames());

            // 4) Re-point per-model animation config (snaps any leftover motion home first), then the body
            //    axes the 35° three-quarter reveal reasons in (easy vs hard car disagree on length/up).
            if (animationView != null)
            {
                animationView.SetConfigs(profile.flyInConfig, profile.correctionConfig);
                // Practice dialect (60399): Replay + failed-verify feedback = neutral re-appear in either Set,
                // so practice never previews a condition's real feedback form. HighlightView stands down too.
                animationView.SetPracticeNeutral(profile.practiceNeutralGuidance);
                animationView.SetRevealAxisMap(profile.modelFrontLocal, profile.modelRightLocal, profile.modelUpLocal);
                // Authored per-step viewpoints (override geometry): the profile's editable ViewpointConfig
                // asset when it has one (quarter/flip + per-step angle fine-tuning), else the raw txt table.
                if (profile.viewpointConfig != null)
                    animationView.SetViewpointConfig(profile.viewpointConfig);
                else
                    animationView.SetViewpointTable(entry.viewpointCsv);
            }

            // 5) Re-point board tracking so the switched-in model is posed on the baseplate with the profile's
            //    per-model position/scale/rotation offsets (marker size never feeds the model size/placement).
            if (arucoCoordinator != null)
                arucoCoordinator.SetActiveModel(entry.modelRoot, profile.markerId, profile.boardPositionOffset,
                    profile.boardScale, profile.boardRotationEuler);

            // 6) Re-point client step state + navigation's model. Reconfigure clears UserHasMoved + index 0.
            //    StepState navigates the flattened SUB-STEP sequence (built by SetStepsRoot above), mapping
            //    back to top-level steps (model.StepCount) for the server; positions feed the counter.
            _step.Reconfigure(stepView.BuildNavToTop(), model.StepCount, stepView.BuildPositions(),
                              stepView.BuildIsAttach(), stepView.BuildNodeNames());
            _navigation.SetModel(model);

            // 7) Publish step state. Initial: reconcile to the server (already on the default model). Switch:
            //    republish locally (index 0, no server read → race-free) and tell the server to switch+reset.
            if (isInitial)
            {
                _ = _navigation.SyncFromServerAsync();
            }
            else
            {
                // Point the on-device instruction mirror at the new model BEFORE republishing, so the
                // Step-Summary panel's first post-switch fetch already reads the NEW model's text (no
                // brief old→new flicker, and it's correct even if the async server switch below fails).
                (_server as LocalFirstServerGateway)?.SetActiveModel(profile.serverModelId);
                _navigation.RepublishInitial();
                _ = ApplyServerModelAsync(gen, profile.serverModelId);
            }

            ActiveServerModelId = profile.serverModelId;

            // 8) Prewarm highlight shaders for the new model (per model — prevents the VR black-screen).
            if (highlightView != null)
            {
                highlightView.SetPracticeNeutral(profile.practiceNeutralGuidance);
                highlightView.PrewarmModel();
            }

            // 9) Announce (drives the selector label + peripheral panel rebuilds).
            _bus.Publish(new ModelSwitched(index, modelCatalog.Count, profile.displayName));
        }

        /// <summary>Tell the server to serve the new model's coordinates + instructions (and reset its step).
        /// Generation-guarded so a superseded switch's late result is ignored; warns if the server can't be
        /// reached so the user knows verify/chat will use stale data.</summary>
        async Task ApplyServerModelAsync(int gen, string serverModelId)
        {
            bool ok = await _server.SetActiveModelAsync(serverModelId);
            if (gen != _switchGeneration) return;   // a newer switch superseded this one
            if (!ok)
            {
                Debug.LogWarning($"[CompositionRoot] Server did not confirm model '{serverModelId}'. " +
                                 "Verify/chat may use stale data until the server is reachable.");
                return;
            }
            // Server is now serving the NEW model — republish (initial-sync, so no fly-in/highlight) so
            // panels re-fetch per-step server data: the summary's GET /instructions fired by the switch's
            // local republish raced this call and may have read the OLD model's text.
            _navigation.RepublishInitial();
        }

        // ─────────────────────── Server auto-discovery (remote deployment) ───────────────────────

        /// <summary>Apply the last-known server host from disk BEFORE the first server call, so the startup
        /// step-sync targets it. No-op in the Editor (Link uses ServerConfig's 'localhost') and when disabled
        /// or no cache exists — leaving ServerConfig's serialized host in effect.</summary>
        void ApplyCachedServerHost()
        {
#if !UNITY_EDITOR
            if (!autoDiscoverServer || serverConfig == null) return;
            if (ServerDiscovery.TryLoadCache(out string host, out int port))
            {
                serverConfig.SetRuntimeHost(host);
                if (port > 0) serverConfig.SetRuntimePort(port);
                Debug.Log($"[CompositionRoot] Applied cached server endpoint '{serverConfig.Host}:{serverConfig.Port}'.");
            }
#endif
        }

        /// <summary>Start the background LAN probe (device only, when enabled). Fire-and-forget.</summary>
        void KickServerDiscovery()
        {
#if !UNITY_EDITOR
            if (!autoDiscoverServer || serverConfig == null) return;
            _discoveryCts = new CancellationTokenSource();
            _ = DiscoverServerAndResyncAsync();
#endif
        }

        /// <summary>Probe the LAN for the server, RETRYING with backoff until one answers (the participant's
        /// server PC may boot after the app). On a confirmed hit, re-point ServerConfig (host+port), cache it,
        /// and ALWAYS re-reconcile the step — even on an unchanged host, since the startup sync can have failed
        /// while the server was briefly unreachable. Cancelled on teardown so it never probes forever or writes
        /// to destroyed objects. Continuation resumes on the main thread (Unity's SynchronizationContext).</summary>
        async Task DiscoverServerAndResyncAsync()
        {
            string hostBefore = serverConfig.Host;
            for (int round = 0; !_destroyed; round++)
            {
                ServerDiscovery.DiscoveryResult res;
                try { res = await ServerDiscovery.DiscoverAsync(discoveryPort); }
                catch (Exception e) { Debug.LogWarning($"[CompositionRoot] discovery error: {e.Message}"); res = default; }
                if (_destroyed) return;

                if (res.Found)
                {
                    serverConfig.SetRuntimeHost(res.Host);
                    if (res.HttpPort > 0) serverConfig.SetRuntimePort(res.HttpPort);
                    ServerDiscovery.SaveCache(res.Host, res.HttpPort);
                    Debug.Log($"[CompositionRoot] Server confirmed at '{serverConfig.Host}:{serverConfig.Port}' " +
                              $"(was '{hostBefore}'); re-syncing step.");
                    ResyncStepFromServer();
                    return;
                }

                Debug.LogWarning("[CompositionRoot] No server on the LAN yet; retrying discovery.");
                try { await Task.Delay(Mathf.Min(2000 + round * 1000, 15000), _discoveryCts.Token); }
                catch (OperationCanceledException) { return; }
            }
        }

        /// <summary>Re-reconcile the client step to the server (safe to call repeatedly — the navigation module
        /// ignores it once the user has moved). Used after discovery re-points the host.</summary>
        public void ResyncStepFromServer() { if (_navigation != null) _ = _navigation.SyncFromServerAsync(); }

        void OnDestroy()
        {
            _destroyed = true;
            if (_grabBridge != null && arucoCoordinator != null) { arucoCoordinator.GrabbedChanged -= _grabBridge; _grabBridge = null; }
            if (_discoveryCts != null) { _discoveryCts.Cancel(); _discoveryCts.Dispose(); _discoveryCts = null; }
            if (Active == this) Active = null;
            foreach (IDisposable m in _modules) m.Dispose();
            _modules.Clear();
        }

        static bool Check(object o, string name)
        {
            if (o != null && !o.Equals(null)) return true;
            Debug.LogError($"[CompositionRoot] '{name}' is not assigned.");
            return false;
        }

        /// <summary>
        /// Request the dangerous runtime permissions the app needs on a standalone Quest build.
        /// The Quest Passthrough Camera API (<c>horizonos.permission.HEADSET_CAMERA</c>) is the
        /// important one: Meta's <c>PassthroughCameraAccess</c> only WAITS for the permission — it
        /// never requests it — so without this call ArUco tracking and screenshot/verify capture
        /// never start on device. Microphone is also requested here so the dialog appears up-front;
        /// <c>VoiceController</c> still re-checks it before recording. No-op in the Editor.
        /// </summary>
        static void RequestRuntimePermissions()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            const string HeadsetCameraPermission = "horizonos.permission.HEADSET_CAMERA";
            var wanted = new System.Collections.Generic.List<string>();
            if (!UnityEngine.Android.Permission.HasUserAuthorizedPermission(HeadsetCameraPermission))
                wanted.Add(HeadsetCameraPermission);
            if (!UnityEngine.Android.Permission.HasUserAuthorizedPermission(UnityEngine.Android.Permission.Microphone))
                wanted.Add(UnityEngine.Android.Permission.Microphone);
            if (wanted.Count > 0)
                UnityEngine.Android.Permission.RequestUserPermissions(wanted.ToArray());
#endif
        }
    }
}
