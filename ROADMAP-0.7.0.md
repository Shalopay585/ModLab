# ModLab 0.7.0

Track implementation and evidence separately. Reproduce the original failure on a clean Windows host by starting a 3D update without Blender, then installing it and continuing from the failed job. Keep all test jobs private.

1. Discover host capabilities before planning and on resume. Support procedural Unity meshes, parametric props, mixed assets and Blender. Remove the end-user PowerShell requirement.
2. Persist stages for each task. Recover compiled source and unfinished scripts across the same owner's retry chain. Separate Continue, refinement and start over. Preserve review, validation, cancellation and signing.
3. Schedule gameplay, UI, environment, artists and research concurrently. Use shared dimensions, pivots, forward and attachments. Preview with proxies, integrate finished assets progressively, and direct idle capacity toward measured defects within budget.
4. Separate asset repairs from gameplay iterations and reserve integrated refinement. Verify mechanics with bounded input and runtime evidence. Report passed, failed and unverified checks separately.
5. Improve organic modeling, shared parts, pose checks and early geometry validation before baking. Research sculpting and reuse. Preserve named gameplay and style references, use descriptive creative titles and restrained mod-specific generated covers.
6. Smooth live timelines, animate transitions, restyle menus, expanders and notifications, add compact stacked activity. Respect reduced motion.
7. Support authenticated private LAN and VPN pairing without invite copying. Retain explicit host control, device trust, revocation, guest isolation and loopback by default.
8. Compile, run targeted checks, review staged files and commit. Build matching archives, verify clean setup, offline use and second-machine behavior. Publish verified artifacts only.

Acceptance checks include missing tools, unchanged and edited retries, interrupted models, concurrent updates, moving platforms, boosts, character facing, occlusion, HUD, restart, timing drift, reduced motion, guest access and revoked devices. Compare elapsed time and provider calls to a baseline before claiming speedups.

## Implementation and verification

- [x] The host checks for Blender 5.3 and the three pinned packages before planning. The separate [geometry path](Server/Procedural.cs) builds validated meshes with named parts, parent indices and local pivots. The manager uses the signed package and bundled runtime for setup.
- [x] [Direct authoring](Server/DirectAuthor.cs) records the initial plan, compiler progress, approved model requests and review feedback. A plain continuation can recheck existing source and recover a matching artist recipe. Follow-ups can change the brief. Starting over creates a separate attempt. No review approval carries over to changed code.
- [x] [Parallel work](Server/ParallelWork.cs) tracks independent searches, covers and temporary models. The first camera pass can use placeholder geometry and white textures. Finished models replace placeholders. A second partial preview is useful only when some work has finished and other models are still pending. Only reviewed final assets can be delivered.
- [x] [Camera tests](Server/Visual.cs) report sample ticks, image differences and visual observations. Each control sequence contains up to four letters or a single click. Logs keep the requested checks and verdict. Manually verify screen overlays, precise collisions, scoring and restart. A pixel change alone cannot prove gameplay.
- [x] [Forge](ModAI/Forge.py) adds tapered section profiles and voxel unions for organic forms. Test articulation before the full material bake. Review the final appearance and reuse validated geometry when only the surface changes. Keep game references as design inputs. Generate restrained covers with the configured image provider, with an accepted frame or offline drawing as fallback.
- [x] [Manager motion](Manager/Motion.cs) draws live lanes between polls, eases the stack and folds, and follows the Windows animation preference. Private clients discover servers, compare a code once and save a pinned connection. Public hosting remains outside the private host's supported network modes.

## Evidence and next checks

The 0.7.0 Windows player and native components built successfully. All 80 iteration checks passed. The release verifier checked 698 client files and 1,072 server files. The original server ZIP passed signed file validation, two setup runs with the same identity and a tamper rejection test. With the standard ports occupied, a disposable build on separate loopback ports passed startup, restart, encrypted settings, manager disconnect, discovery, TLS pairing and revocation. The test build used its own temporary key. No private server state was used to build either release ZIP.

Run `ModHost.exe --check-iteration` from a prepared host. This exercises scheduling, bounded meshes, preview substitution, virtual controls, continuation, edits, budgets and guest authorization without a paid provider. Use `MODLAB_CHECK_POSES=1` for the optional material and GLB round-trip in [Guard](Tools/ModelChecks/Guard.ps1). The isolated tests passed with Blender 5.3.1 using the same library archive as the portable server. Run the [archive checks](DEVELOPMENT.md) separately after packaging.

For end-to-end acceptance use an original vertical platformer with moving platforms and a boost. Test once with Blender absent and again after installing it. Interrupt modeling, continue without editing, then request a changed model. Compare compiler and model events, camera captures and elapsed time. Play the delivered revision, reload offline, and try another machine on LAN and Radmin VPN. The automated checks cannot replace these runs.

## Design sources

The organic tools use [Blender voxel remeshing](https://docs.blender.org/manual/en/dev/modeling/meshes/retopology.html) for static unions and existing [Trimesh primitives](https://trimesh.org/trimesh.creation.html) for predictable hard surfaces. Keep articulated parts separate. The UI adapts the [Liquid Glass guidance for custom views](https://developer.apple.com/documentation/SwiftUI/Applying-Liquid-Glass-to-custom-views) with WPF gradients, pointer highlights and continuous transitions.
