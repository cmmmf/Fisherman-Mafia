# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## Project overview

"Fisherman Mafia" is a Unity 6 (6000.5.3f1) multiplayer FPS project built on **Unity Entities (DOTS/ECS)** with **Unity Netcode for Entities** for client-server networking, plus a custom GameObject/ECS bridge layer ("GhostBridge") that lets visual/gameplay code live in familiar MonoBehaviours while the authoritative simulation runs in ECS. The codebase and root namespace (`Unity.MP_FPS`) derive from Unity's Multiplayer FPS sample template.

There is no `.git` repository initialized in this working directory and no test suite — this is an Editor-driven Unity project, not a CLI/package project.

## Working with this codebase

- There is **no build/lint/test CLI**. All iteration happens in the Unity Editor (Play Mode) or via Unity Editor batch builds. There are no `.asmdef` files anywhere under `Assets/Scripts` — everything compiles into the single default `Assembly-CSharp` assembly (see `Assembly-CSharp.csproj` at the repo root), so there are no assembly boundaries to reason about, only folder conventions.
- To validate a change, prefer reasoning about compile correctness by reading the surrounding ECS system/component definitions carefully — there's no `dotnet build`/`dotnet test` available for Unity player code (the generated `.csproj` files are for IDE IntelliSense only, not a supported build path).
- Playtesting requires the Unity Editor: Play Mode boots the `MainMenu` scene by default. Use Unity's **Multiplayer Play Mode** window to simulate host + client(s)/thin-clients in one Editor session.
- Dedicated server builds compile the `UNITY_SERVER` scripting define (see `ServerBootstrap.cs`, `UGS_ServerBootstrap.cs`) and run headless, loading `ServerScene`/`GameScene` directly without the main menu flow.

## Architecture

### Two simulation worlds, bridged to GameObjects

The game runs standard Netcode for Entities client/server `World`s (created via `ClientServerBootstrap`/`GhostBridgeBootstrap`, `Assets/Scripts/GhostBridge/GhostBridgeBootstrap.cs`). Gameplay state (health, ammo, transforms, weapon state, etc.) is authoritative ECS data replicated as **ghosts**.

On top of that, the custom **GhostBridge** framework (`Assets/Scripts/GhostBridge/`) links each ghost entity to a live GameObject hierarchy so that art, animation, VFX, and audio can be written as ordinary MonoBehaviours:

- `GhostGameObject` (`Ghosts/GhostGameObject/GhostGameObject.cs`) is the MonoBehaviour attached to the root of a spawned ghost's visual prefab. It exposes `LinkGhost`, ECS component read/write helpers (`ReadGhostComponentData`/`WriteGhostComponentData`/`WriteGhostComponentDataECB`), RPC helpers (`BroadcastRPC`, directed RPCs via `IGhostGameObjectDirectedRPC`), and parent/child ghost relationships.
- `GhostMonoBehaviour` subclasses opt into per-phase update callbacks by implementing marker interfaces from `IGhostMonoBehaviourUpdate.cs`: `IEarlyUpdateServer` / `IUpdateServer` / `IPhysicsUpdateServer` (server) and `IEarlyUpdateClient` / `IUpdateClient` / `ILateUpdateClient` (client). These are *not* Unity's built-in `Update()` — they're driven explicitly by `GhostGameObjectUpdateSystem.cs`, which walks a per-role, per-`GhostGameObjectUpdateGroup` ordered list once per relevant ECS system group (`InitializationSystemGroup`, `SimulationSystemGroup`, `PresentationSystemGroup`) and hands out a shared `EntityCommandBuffer` (`GhostGameObject.UpdateEntityCommandBuffer`) valid only during that callback.
- Ghost spawning/despawning/lifetime is managed by `GhostSpawner`, `GhostGameObjectLifetimeSystem`, and `GhostGameObjectDestroySystem` under `Ghosts/Systems/` and `Spawning/`.
- `GhostBridgeManager` (singleton `MonoBehaviour`, `DontDestroyOnLoad`) exposes cross-cutting helpers like the server's `NetworkStreamDriver` and local player info.

When touching gameplay behavior, first figure out whether the logic belongs in an ECS `ISystem`/`SystemBase` (authoritative simulation, prediction) or a `GhostMonoBehaviour` (presentation hooked to a ghost). Mixing the two incorrectly (e.g. mutating ghost-owned ECS data from a MonoBehaviour `Update()` instead of the `IUpdateClient`/`IUpdateServer` callback) will desync from the intended update ordering and the shared ECB lifecycle.

### Client-side prediction

Player movement/shooting is client-predicted and server-authoritative, following standard Netcode for Entities prediction patterns:

- `PredictedPlayerGhost`/`PredictedClientInput` components carry replicated, predicted state (health, ammo, weapon cooldowns, movement/controller state).
- `PlayerPredictionSystem` (`GhostBridge/Player/PlayerPredictionSystem.cs`, runs in `PredictedSimulationSystemGroup` on the client) replays buffered `ClientCommandInput` per tick, applying shooting/reload/movement logic identically to how the server will process the same input, and drives the `FirstPersonController` via a cached `PlayerControllerLink`. It has a debug rollback-mismatch check (`CheckForPredictionErrors` feature toggle) comparing against `ServerPlayerMovementSystem`'s recorded `PlayerMovementHistory` when running as host/server-in-editor.
- `ServerPlayerMovementSystem` (`Gameplay/Player/Movement/`) is the server-side equivalent that actually authorizes movement.
- Input flows client → server as `ClientCommandInput`/`ClientMovementInput` buffers populated each frame by `ClientInputReaderSystem` (reads the new Input System via `InputSystemManager`/`InputSystem_Actions`) and sent via `ClientInputSenderSystem`.

### Connection & session flow

`GameManager` (`Gameplay/GameManager/GameManager.cs` + `GameFlowControl.cs`, partial class) drives the whole main-menu → gameplay lifecycle asynchronously (`async`/`Awaitable`, not coroutines):

1. `StartGameAsync(CreationType)` — `CreateOrJoin` (Unity Relay via `Unity.Services.Multiplayer`), `Host`, or `ConnectAndJoin` (direct IP).
2. `GameConnection` (`Networking/GameConnection/GameConnection.cs`) wraps session creation/joining and resolves listen/connect `NetworkEndpoint`s, using a custom `EntityNetworkHandler` (`INetworkHandler`) so Relay vs. direct connection details are resolved before world creation.
3. Client/server `World`s are created explicitly (`ClientServerBootstrap.CreateServerWorld`/`CreateClientWorld`) rather than relying on automatic bootstrap, because world creation must happen after the connection type is known.
4. `ScenesLoader` (`SceneLoader.cs`) additively loads the `GameScene` and awaits every ECS subscene (`SceneSystem.IsSceneLoaded`) before considering loading complete, then `GameManager.WaitForGhostReplicationAsync` waits for the client's ghost count to catch up to the server's (via the `GhostCount` singleton) so gameplay doesn't visibly pop-in ghosts.
5. Returning to the main menu / disconnecting is symmetric teardown in `GameFlowControl.cs` (`DisconnectAndUnloadWorlds`): request client disconnect, leave the multiplayer session, destroy client/server worlds, then unload the `GameScene`.

Dedicated server builds (`UNITY_SERVER`) skip this entirely — `ServerBootstrap.cs` boots straight into a server `World` and listens on a `port=` command-line argument (default `7979`).

### Config vars & feature toggles

`ConfigVar` (`GhostBridge/Utils/ConfigVars.cs`) is a reflection-driven cvar system: static fields marked `[ConfigVar]` or `[FeatureToggle]` anywhere in `Assembly-CSharp` are auto-discovered and registered at startup (`ConfigVar.Init()`, called from `GameManager.Awake`). `FeatureToggle` (a `ConfigVar` subclass) is used for runtime-flippable behavior gates, e.g. `PlayerPredictionSystem.CheckForPredictionErrors` and `EnableTickBatching`. Prefer adding new tunables this way over hardcoding constants, matching existing usage.

### Weapons

Weapon stats are data-driven `ScriptableObject`s (`Assets/Data/Weapons/*.asset`) accessed through `WeaponRegistry`/`WeaponData` (`Gameplay/Weapon/`) via the `WeaponManager` singleton (`WeaponManager.Instance.WeaponRegistry.GetWeaponData(weaponId)`). Weapon type (`Hitscan` vs `Projectile`) branches shooting logic in `PlayerPredictionSystem`.

### Other systems worth knowing about

- `Audio/` — a custom pooled sound system (`SoundSystem`/`SoundGameObjectPool`/`SoundEmitter`) behind an `ISoundSystem` interface, with a null implementation (`SoundSystemNull`) used on headless/dedicated servers.
- `Networking/Server/ServerGameSystem.cs` — server-authoritative join handling, spawn-point selection (least-crowded via `Physics.OverlapSphereNonAlloc`), and death/respawn timers (`PendingRespawn`).
- `Gameplay/Leaderboard/GameLeaderboard.cs` — tracks kills/deaths per `NetworkId`.
- Scenes: `MainMenu`, `Persistents` (always additively loaded, holds cross-scene singletons), `GameScene` (+ its ECS subscenes: `GameResourcesSubScene`, `SpawnPointsSubScene`), `ServerScene` (dedicated server entry point).

## Conventions

- Namespaces: gameplay/app code is under `Unity.MP_FPS`; the GameObject↔ECS bridge framework is under `Unity.GhostBridge` (root namespace, not nested under `Unity.MP_FPS`).
- ECS systems are annotated with `[WorldSystemFilter(...)]` to scope them to server/client/thin-client simulation, and often `[BurstCompile]`. When adding a system, check for a `RequireForUpdate<T>()` pattern in `OnCreate` matching sibling systems in the same file/folder before assuming a system runs every frame.
- `GhostGameObjectUpdateGroup` ordering: new groups must be **appended**, not inserted, per the `// ADD NEW GROUPS HERE TO AVOID INVALIDATING EXISTING GHOSTS` comment in `GhostGameObjectUpdateSystem.cs` — reordering existing enum values will change serialized prefab data.
