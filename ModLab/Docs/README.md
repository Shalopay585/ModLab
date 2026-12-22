# Game architecture

This index covers the Unity game and supported plugin interfaces. Read the affected page and its dependencies before authoring changes. Check the actual source and available tools in your snapshot. Only implemented, documented extension points may be used in a mod.

## Current systems

- [Player modules](PlayerModules.md) and [lighting bake](Baking.md) cover fine-grained controller hooks and scene lighting.

- [Template scene and rendering](Template.md) describes the historical starting scene, input and rendering dependencies.
- [Game runtime](Runtime.md) covers persistent travel, scene lighting, managed URP passes, volumetric and ray shaders, camera preview, generated PBR textures and custom pixel shaders, TextMesh Pro, the editable level, model geometry, spell slots, persistent session, movement, camera effects, outdoor level, manager, private client profiles, Addressables, discovered method replacements, mod-owned object creation and Side step.

## Design constraints for upcoming systems

These constraints describe the full intended behavior. See the runtime page for the implemented subset.

- Load levels asynchronously. Keep the same player, UI, input and session systems alive independently of level assets. Preserve their identity and state on replacement and rollback without respawning. Player lifetime is independent of the active level and requires no save system. Enter a different scene at its spawn. For edits relocate the same player to the nearest valid position if the new geometry blocks them.
- Build a minimal outdoor first-person playground with static scenery and movable props. Include walking, sprinting, jumping, Fireball, Ice Projectile and Telekinesis. Leave crouching, generic grabbing and throwing, health and damage to mods. The base character has one grounded jump. Make the jump behavior replaceable by stable ID. Copy the implementation, edit the copy and use it exclusively while enabled. Restore the base on disable. Double jump is the first test.
- Keep the manager, input reserved for it and recovery functions protected. Mods cannot replace, hide, intercept or affect them. Opening the manager fully pauses gameplay, including mod updates and physics. Only trusted management work and background services continue. Never replay stale mod actions on resume.
- Press Esc to toggle the dark manager. Show a noninteractive corner hint, with no launcher button. Provide Create, Installed Mods, Scenes, History, Trash and Connection. The shortcut, hint and status display are protected.
- Check availability before connecting. Only explicitly configured development builds may offer to start a local server, with player consent. On reconnect, show the active request or final result. Exiting the game does not cancel generation. A remote test client pairs once by invitation, reconnects with the same identity and cannot start or stop the shared server.
- The server accepts up to three simultaneous generation jobs across all players. Only the requester can cancel it through the game. Show Busy when full without queueing them or exposing another player's activity. Keep status visible while playing, notify on completion and provide concise development activity updates. Show changes, uses, replacements and conflicts before explicit Apply. Finishing generation never activates content by itself.
- Each mod revision declares the IDs it uses, including indirect dependencies, and maps every ID it replaces to a mod-owned copy. Multiple mods can read the same script. Each override claims its whole source file. Adding a spell or HUD row uses its registry without replacing it. Give extensions small typed interfaces, separate state and explicit teardown. No mod may depend on, communicate with, extend or modify another mod. Merging is deferred.
- Persist installed mods, enabled state and selected versions between launches. History includes the owner's unapplied results, all revisions and prompts, including failed attempts. Allow later review and Apply, rollback and recoverable trash.
- Installed content and logic must work from local game and mod files alone, including on a different PC after restarting offline. Keep server requests out of gameplay. Use the connection for generation, updates, remote history and new downloads.
- Validate compatibility before loading. Disable incompatible revisions, explain the reason and offer regeneration for the current game version when online. Require review and Apply before switching.

### Activation rules

For each pair of mods, block activation if either replaces a target that the other uses or replaces. Check both directions before enable, update, rollback and restore. Show both mod names and the target. Keep the existing active set unchanged on rejection.

| Mod A | Mod B | Expected result |
| --- | --- | --- |
| Replaces jump | Replaces jump | Block |
| Uses jump through a movement script | Replaces jump | Block |
| Uses physics | Uses physics | Allow shared use |
| Adds a spell | Replaces an unrelated material | Allow if dependencies are otherwise compatible |
| Targets any protected control | Any or none | Reject unconditionally |

## Maintaining the game reference

Keep each system page concise. Name its responsibility, files and entry points, events and data, dependencies and consumers, startup and shutdown, supported extension points, protected surfaces, recovery behavior and a small test with an expected result. Index new pages here and update both ends of changed interactions. Distinguish verified behavior from incomplete work. Keep these pages about the game.

## Per-mod documentation template

Write this in the mod's own `Docs/README.md`. Update it with every revision. A later job must be able to continue from source and this page alone.

- **Identity and intent** — mod ID, revision, parent revision, supported game and API versions, visible result and assumptions.
- **Source and assets** — entry files, editable inputs, generation steps, provenance and licenses, build inputs and output keys.
- **Interactions** — systems used, events consumed or emitted, direct and indirect uses, replacement IDs and mod-owned copies, conflicts and ordering.
- **Lifecycle** — activation, owned objects, saved state and migration, cleanup, disabling, removal and rollback.
- **Verification** — steps, expected and observed results, known limitations, changes since the previous revision and remaining risks.
