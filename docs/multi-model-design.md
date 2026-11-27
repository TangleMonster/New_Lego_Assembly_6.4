# Multi-Model Support — Design

Status: **design only** (not yet implemented). The minimal first step (dynamic step count via
`StepChanged.Total`) is already done; this document specifies the rest, to implement when a second
model actually exists. Builds on the layered architecture (MessageBus + Core kernel + modules + views).

## Problem

The current system implicitly assumes **one** model:

- `StepView` has a single `stepsRoot`; `AssemblyModel` + `StepState` are built once in `CompositionRoot.Awake`.
- `coordinates.json` and `/current_step` on the server are for that one model.
- Step count was a hardcoded `totalSteps` field (now removed — it comes from the model).

Goal: load different models at runtime, each with its own step count, step GameObjects, fly-in
directions, and coordinates — **without** touching the existing per-feature view/module logic.

## Principle

A **model is first-class data**. The current model's `AssemblyModel` + `StepState` must be *swappable*
at runtime, and everything model-specific (step count, fly-in config, coordinates) flows from the loaded
model through facts — never hardcoded in a view. The MessageBus seam means model-switching is **additive**:
one new module + one new fact, no edits to NavigationModule/AnimationView/HighlightView internals.

## Already done (step 0)

`StepChanged` carries `Total` (= `AssemblyModel.StepCount`); `ControlPanelView` shows `ServerStep / Total`
and no longer has a `totalSteps` field. `NavigationModule.SyncFromServerAsync` always publishes an initial
`StepChanged` so the UI initializes even if the server is down. → step count is already model-driven.

## New components (to add)

| Component | Kind | Responsibility |
|---|---|---|
| `ModelDefinition` | ScriptableObject | One per model: `modelId`, `displayName`, per-model `FlyInConfig`, server coordinates key. |
| `ModelCatalog` | MonoBehaviour (scene) | Maps `modelId` → its `stepsRoot` GameObject (+ `ModelDefinition`). Lives in the scene because an SO can't hold scene refs. Implements `IModelSource`. |
| `IModelSource` | Interface (Core.Ports) | `bool TryResolve(string modelId, out ModelHandle h)` + `IReadOnlyList<string> ModelIds`. Keeps ModelModule scene-free. |
| `ModelModule` | Application POCO | Handles `LoadModelCommand`; owns the swap. The only writer of the active model. |
| `ModelSelectorView` | Presentation MonoBehaviour | Dropdown/buttons → publish `LoadModelCommand`; highlights the active model on `ModelChanged`. |
| `AssemblyContext` | POCO (Application) | `{ AssemblyModel Model; StepState Step; }` — the swappable holder modules read through. |

### New messages

```csharp
// Command
public readonly struct LoadModelCommand { public readonly string ModelId; public LoadModelCommand(string id){ModelId=id;} }
// Fact
public readonly struct ModelChanged { public readonly string ModelId; public readonly int Total;
    public ModelChanged(string id,int total){ModelId=id;Total=total;} }
```

## Changes to existing types

- **`AssemblyContext` indirection (the key refactor).** Today `NavigationModule`/`ActionDispatchModule`/
  `VerificationModule` hold a fixed `AssemblyModel` + `StepState`. Change them to take an `AssemblyContext`
  and read `ctx.Model` / `ctx.Step`. On model load `ModelModule` replaces `ctx.Model` and reconfigures
  `ctx.Step` — module references stay valid because they point at the *holder*, not the instances.
- **`StepState.Reconfigure(int stepCount)`** — set the new count, reset `CurrentIndex = 0` and
  `UserHasMoved = false`. (Make `_stepCount` non-readonly.)
- **`StepView.LoadModel(GameObject stepsRoot)`** — deactivate the previous model's root, set the new
  `stepsRoot`, rebuild `_steps`. `BuildAllStepCoordinates`/`NewPieces` then operate on the active model.
- **Per-model `FlyInConfig`.** `AnimationView` reads fly-in offsets from its serialized `FlyInConfig`.
  For multi-model, `ModelModule` applies `def.FlyInConfig` on load (a small `AnimationView.SetFlyInConfig`
  setter, or have AnimationView read it from `ModelChanged`/the context). Highlight/correction timing can
  stay global at first.

## Load-model data flow

```
ModelSelectorView ── LoadModelCommand(id) ──► ModelModule:
   1. IModelSource.TryResolve(id) → stepsRoot + ModelDefinition
   2. StepView.LoadModel(stepsRoot)
   3. ctx.Model = AssemblyModel.FromStepPieceNames(StepView.AllStepChildNames())
      ctx.Step.Reconfigure(ctx.Model.StepCount)
   4. apply def.FlyInConfig to AnimationView
   5. IServerGateway.SetActiveModel(def.serverModelId)        // server now verifies the right model
   6. publish ModelChanged(id, total)                         // selector + any model-level reactors
   7. publish StepChanged(0, …, isInitialSync:true)           // views re-init: steps shown, counter, ids (no highlight, no fly-in)
```

Because `StepChanged(advancing:false, isInitialSync:true)`, loading a model shows step 1 with no fly-in and
no highlight — the same "settled initial state" the startup sync produces.

## Server-side (must change together)

The server currently holds one `coordinates.json` and one step counter. Per-model needs:

- **Coordinates per model** — export to `coordinates_<modelId>.json`; verify reads the active model's file.
- **Active-model awareness** — either `IServerGateway.SetActiveModel(modelId)` (server remembers) or include
  `modelId` in each verify/chat payload (alongside the existing client step).
- **Step ownership** — simplest is client-authoritative per model: `StepState` resets on load, and the server
  is told only the `modelId` + client step for verification. (Avoids a per-model server counter.)

## Rollout order

1. ✅ `StepChanged.Total` (done) — step count is model-driven.
2. `AssemblyContext` holder; switch the 3 modules to read through it.
3. `StepState.Reconfigure`, `StepView.LoadModel`.
4. `ModelDefinition` SO + `ModelCatalog` + `IModelSource` port.
5. `ModelModule` + `LoadModelCommand` + `ModelChanged`.
6. `ModelSelectorView`.
7. Server: per-model coordinates + `modelId` plumbing.

## Deliberately deferred (YAGNI until needed)

- **Prefab-streamed models.** Start with all model roots present in the scene (most inactive) via
  `ModelCatalog`. Move to instantiate-on-demand prefabs only when keeping every model in the scene becomes a
  memory/load problem.
- **Per-model highlight/correction config.** Start global; make per-model only if a model needs different timing.
- Do **not** build Catalog/Selector/Context while there's a single model — add them with the second model so
  they're shaped by real requirements.
