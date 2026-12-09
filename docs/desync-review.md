# Co-op desync review

**The report.** In online co-op, some extra enemies (copies, never originals) show their model standing in one place, often on a rock, while the health bar moves on an invisible enemy that chases players. Hits only land on the model. The host sees it too, but less often.

**What this is.** A read of the mod's copy and sync code next to the game's own code (decompiled from `Assembly-CSharp.dll` with ilspycmd 11.2). Game line numbers refer to that decompiled output, not to any file in this repo. Nothing in `src/` changes. Each candidate names what the desync tracker logs to confirm it or rule it out. No game session was run, so the ranking is a reasoned guess until players send logs.

## What the symptom tells us

In the game, three things belong to one enemy:

- **The health bar** is drawn at `Character.UIBarPosition` = the character's **root transform** position + `CenterHeight` + `UIBarOffSet` (Character.cs:1881-1883, read by CharacterBarListener.cs:336).
- **The model and the hitboxes** are the `CharacterVisuals` child object and its bones. The hitboxes sit on the ragdoll bones (`InitVisuals`, Character.cs:2448-2465; `InitRagdoll`, :2522-2552).
- **Movement** moves the root: the AI on the host, `NetworkCharacterControl` on clients (`CharacterController.Move` or setting `transform.position`, NetworkCharacterControl.cs).

Children normally move with their root. So "the bar moves but the model doesn't, and hits land on the model" means the model's bones aren't following the root. In Unity that happens when **a bone's Rigidbody is non-kinematic**: physics then owns its world position, and moving the parent doesn't carry it along. That points straight at candidate 1.

## Candidates, most likely first

### 1. The copy's ragdoll is left physics-driven (likely)

- **How it would happen.** The ragdoll bones' Rigidbodies are only made kinematic when the character starts up: `Character.Start` (Character.cs:2604) → `InitVisuals` → `InitRagdoll` collects them, then `SetRagdollActive(false)` sets `isKinematic = true` (Character.cs:2658, :5008-5011). If a copy's start-up throws before that line, or is skipped, its bones keep the prefab's physics setting. The body then drops under gravity onto whatever is below it (a rock, if `ComputeOffset` put it there, see candidate 3) and stays there. Meanwhile the root, with the CharacterController and the health bar, keeps moving with the AI or with the host's position updates.
- **Why it fits.** It explains all three parts of the report: the model stays on a rock, the invisible root chases players with the bar on it, and hits only land on the hitboxes on the frozen bones. The host would see it less if the start-up error mostly happens on clients. Clients take extra paths for copies (the manual `CharacterManager.AddCharacter` at EnemyDoubler.cs:439, `RequestSyncInfo` at Character.cs:2633, and candidate 2's duplicate controller).
- **Not verified.** Which exception, if any, stops a copy's start-up. The game's own Unity errors go to `LogOutput.log`, so existing player logs may already show it (a `NullReferenceException` in `Character.Start` or `InitVisuals`).
- **Tracker fields.** Per copy: how many ragdoll Rigidbodies are non-kinematic, the distance from the visual model's head and pelvis to the root, `Character.Initialized`. Plus every Unity error or exception, with its stack trace, from the moment an area loads.

### 2. Clients give each copy two network movement controllers (likely, client only)

- **How it would happen.** On a client, `CharacterAI.Awake` → `NetworkInit` adds a `NetworkCharacterControl` and calls `Destroy(this)` on the CharacterAI (CharacterAI.cs:314-322, :369-390). `Destroy` only takes effect at the end of the frame. The mod copies active originals in `sceneLoaded`, after their Awake and still in that frame. So the copy gets the original's new `NetworkCharacterControl` *and* a still-present CharacterAI. When the copy wakes up, its own CharacterAI adds a **second** `NetworkCharacterControl` (and a CharAIDisable, after the mod deleted the copied one, EnemyDoubler.cs:410-415).
- **What it does.** `CharAIDisable` and `Character` only find the first controller (`GetComponent<CharacterControl>()`, CharAIDisable.cs). The second one is never told whether a player is close. When "not close" it sets `transform.position` directly every frame instead of walking, and it doesn't drive the walk animation. The copy slides without animating, and two controllers fight over the root.
- **Why it fits.** It is client-only, so clients see more. On its own it moves the root and the model together, so it explains a sliding, unanimated enemy better than a split. But the extra controller is also a likely source of a start-up error for candidate 1.
- **Verified in game code:** the order of Awake, `NetworkInit` and the deferred `Destroy`. **Not verified:** that the original's `NetworkCharacterControl` is still there when the mod copies it (it should be, since both happen in the load frame).
- **Tracker fields.** Per copy: how many `CharacterControl` components it has and their types, each one's `CloseToPlayer` and `enabled`, whether a `CharacterAI` is still attached.

### 3. Copies placed on top of rocks (contributing)

- **How it would happen.** `ComputeOffset` (EnemyDoubler.cs:537-554) casts a ray down from 3 m above the target spot against `Global.FullEnvironmentMask` and keeps the first hit, which is often the top of a rock or prop. It then snaps to the nav mesh only if there's walkable ground within 2.5 m. A copy can start on a rock top that isn't on the nav mesh.
- **What it does.** The AI keeps `NavMeshAgent.updatePosition = false` (CharacterAI.cs:326-330) and steers the CharacterController towards the agent. An agent placed off the mesh snaps to the nearest walkable point, so the copy may drop off the rock or get stuck. That alone doesn't split the model from the root, but it explains "on a rock": with candidate 1, a body that starts on a rock falls onto it and stays there.
- **Tracker fields.** Per copy at load: where it was placed, whether that was a raycast hit or a nav-mesh snap, and `NavMeshAgent.isOnNavMesh`.

### 4. Copies moved without `NavMeshAgent.Warp` (contributing)

- **How it would happen.** `OnFactionChanged` (EnemyDoubler.cs:669, move at :716) and `MirrorActivation` (:860, move at :892) set `transform.position` straight from the original's current position on this machine. Neither calls `NavMeshAgent.Warp`, and each machine does it separately, using a position that can differ between host and client.
- **What it does.** On the host, the agent's internal position stays at the old spot, so the AI steers from the wrong place and the copy can rubber-band. On clients the next position update from the host fixes the position (snapping if more than 10 m away, NetworkCharacterControl.cs). That gives brief jumps, not a lasting split.
- **Tracker fields.** One event line per teleport (from, to, which path), plus the agent's internal position (`nextPosition`) against the root's.

### 5. Photon ownership of copies (ruled out)

- Copies get view IDs from fictional creators, with `ownerId = 0` (EnemyDoubler.cs:394-397). The game code shows this works:
  - **On the host**, `isMine` is true because the owner (0) isn't an active player and this machine is master (PhotonView.cs:113-137). `RunViewUpdate` sends the copy's position and health like any other view (NetworkingPeer.cs:3079).
  - **On clients**, `OnSerializeRead` accepts the first update and records the host as owner (NetworkingPeer.cs:3261-3264), then `Character.OnPhotonSerializeView` applies position and health (Character.cs:8325-8361).
  - **If the master client changes**, `OnMasterClientSwitched` leaves non-scene views alone (PhotonView.cs:171), so `isMine` moves to the new master.
- Health arrives the same way as position, which matches the report: the bar shows the right health, it's just in the wrong place.
- **One gap.** A view only registers when its object wakes up (PhotonView.cs:143-151). An update for a copy that is still asleep (a reserve squad) is dropped with the warning "We have no such PhotonView" (NetworkingPeer.cs:3235). That's harmless, and those lines tell us whether IDs ever disagree between machines.
- **Tracker fields.** Per copy view: ID, `ownerId`, `isMine`, creator number, and the time of its last received update (`TimeOfLastSerialize`). Plus every "no such PhotonView" warning.

### 6. Client character list and squads (unlikely)

- The game only adds scene-view characters to `CharacterManager` on clients (Character.cs:2645, :7472). The mod adds copies itself (EnemyDoubler.cs:438-439), once, and the game never adds them again (they aren't scene views), so there's no double entry.
- `RegisterWithSquad` (EnemyDoubler.cs:556) only matters on the host, which runs the AI. Clients take their own path in `AISquad` (AISquad.cs:134).
- **Tracker fields.** Per copy: `IsRegisteredToManager`, and squad name and member count.

## What would settle it

One co-op session with the tracker on, on both machines, where a player presses the snapshot key while a broken copy is on screen:

- **Candidate 1 is confirmed** if that copy shows non-kinematic ragdoll bones and a head several metres from its root.
- **Candidate 2 is confirmed** if the client's snapshot shows two `NetworkCharacterControl` components on it.
- An exception logged for that copy's name at load shows what started it.

## Fixes to consider later (not in this change)

1. For candidate 2: on clients, remove the copied `NetworkCharacterControl` from the copy before it wakes up, like the mod already does for `CharAIDisable`. Or copy originals before their `NetworkInit` runs.
2. For candidate 1: after a copy has started, check its ragdoll is kinematic and call the game's `SetRagdollActive(false)` if not. Also log any exception from its start-up.
3. For candidate 3: only accept a raycast hit that is on the nav mesh, and otherwise fall back to the nav-mesh point near the original.
4. For candidate 4: use `NavMeshAgent.Warp` when moving copies, and on clients leave the position to the host's updates.
