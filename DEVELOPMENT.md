# Continuing ModLab development

Start with the [Windows setup and build instructions](README.md#build-from-source) and the [maintainer guide](AGENTS.md). Check out the repository into a short path such as `C:\src\ModLab`. Open that outer directory in your coding assistant and `C:\src\ModLab\ModLab` in Unity Hub. Use the editor version in [ProjectVersion.txt](ModLab/ProjectSettings/ProjectVersion.txt). The game ships as a Windows x64 standalone player with a separate WPF supervisor.

## Find the right code

| Area | Start here | What to follow |
| --- | --- | --- |
| Game | [Game index](ModLab/Docs/README.md) and [runtime](ModLab/Docs/Runtime.md) | Gameplay hooks, scene lifecycle, mod API and compatibility contracts |
| Player and level | [Player modules](ModLab/Docs/PlayerModules.md) and [baking](ModLab/Docs/Baking.md) | Movement, props, persistent session, level lighting and editor preparation |
| Manager | [Panel](Manager/Panel.xaml.cs), [Connection](Manager/Connection.cs), [Host](Manager/Host.cs) and [Library](Manager/Library.cs) | Job status, transfer, profile selection, offline cache, review and Apply |
| Server | [Program](Server/Program.cs), [Sharing](Server/Sharing.cs), [PrivateKeys](Server/PrivateKeys.cs) | Identity checks, job admission, durable status, pairing and private server controls |
| AI | [Providers](Server/Providers.cs), [Author](Server/Author.cs), [DirectAuthor](Server/DirectAuthor.cs) | Catalog discovery, model limits, structured responses and generation lifecycle |
| Planning and repair | [Direction](Server/Direction.cs), [budget](Server/GenerationBudget.cs), [edits](Server/EditRecovery.cs), [revisions](Server/RevisionArchive.cs) | Creative brief, task limits, recovery and scoped history |
| 3D and textures | [ModelAuthor](Server/ModelAuthor.cs), [TextureAuthor](Server/TextureAuthor.cs), [specialist guide](ModAI/Model.md) | Parallel artists, shared styling, reusable parts, geometry review and delivery |
| Compiler and isolation | [Compiler](Compiler), [Sandbox](Sandbox) and [manager launcher](Manager/PrivateServer.cs) | Trusted setup, process isolation, compiled references, graphics and signed packages |
| Distribution | [Publish](Tools/Publish.ps1), [client packaging](Tools/Package-Live.ps1), [server packaging](Tools/Package-Server.ps1) | Clean staging, game version, publisher identity, release validation and rollback |

## Planning and author corrections in 0.8.5

Previously, a screened train heist could stop before dispatch when both plans used reserved words in the fictional objective or alternate route. [Direction](Server/Direction.cs) now records each failed field in the private attempt log under `validation-failed`. The activity list shows the first issue. Corrections receive only host-generated diagnostics about rejected values. Do not log rejected text or include it in another request.

A wording-only failure uses [BriefText](ModAI/BriefText.schema.json). The host merges only failed fields and validates the result again. Invalid trial controls and model requests get a fresh plan with specific feedback. Specialist authors correct invalid contributions independently. All use the creative deadline or remaining repair time. Further history reads retain a rolling window of 256000 characters. Refusals, cancellation, individual process timeouts, content checks and isolation remain in force.

Run `--check-iteration` on a prepared host to test six failed plans before success, malformed responses, specialist corrections, diagnostic privacy, time expiry and cancellation. To exercise the real Codex provider, pipe a gameplay description to `ModHost.exe --check-plan` on a staged build. It uses High and Fast, screens the request, plans, validates model and trial assignments and builds the team bridge. It stops before research, asset creation, implementation or signing. For example, describe a train with five cars, patrols, a timed jewel retrieval, a rooftop detour and five interactive tools. Expect a planning handoff with visible test and role counts.

## Gameplay checks and modeling in 0.8.4

Creative work uses the 10, 20 or 30 minute ambition window. There is no iteration count. The first integrated visual review leaves at least two minutes for corrections. Once finishing starts, the host admits critical repairs for two minutes. Validation can finish afterward. Cancellation and individual renderer and provider timeouts still apply.

The [test driver](Tools/PreviewStudy.cs) runs only in the disposable preview player. [RenderGuard](Sandbox/RenderGuard.cpp) stages it for scripted controls or a 30-frame lighting clip. Build it with the prepared release and include it in the signed server. Keep the interactive player and its input protocol unchanged. [Visual](Server/Visual.cs) requires an assessment for each test. Unverified integrated goals and failures block signing. Prototypes rotate through tests as source, surfaces or finished meshes change.

Run the staged host with `--check-iteration` for timed admission, scripted controls, failed coverage, synthetic strobing and joint validation. Run `--check-model-load` to submit 100 fixed bakes and inspect declared slides and hinges. Set `MODLAB_CHECK_POSES=1` for `./Tools/ModelChecks/Guard.ps1 -Folder artifacts/App-0.8.4`. Check the neutral, halfway and endpoint poses, material maps and exported mesh.

For a provider check, request a scene with several equipped tools, articulated grips and reflective walls. Verify that prototype evidence appears while artists run. Inspect the final playtest records for simultaneous input, visible grip and sight placement, use and recovery, stationary and moving lighting clips and a delayed view. Confirm that a blocked sight or unverified interaction causes a correction and another independent review. Check camera motion and timing in the installed player as well.

## Scene startup in 0.8.3

[LevelSession](ModLab/Assets/ModLab/LevelSession.cs) loads scenery additively and asynchronously. The first camera render can still spend seconds building the [reflection index](ModLab/Assets/ModLab/RayScene.cs) after Unity acknowledges Resume. In 0.8.2, switching from a paused playground to a scene with nearly a million triangles in that index could trip the eight-second watchdog or exhaust the interactive job's 4 GiB commit limit.

[Player](Manager/Player.cs) now treats startup and each successful set change as a load. Activation, initial resume and the wait for two fresh heartbeat changes each have a two-minute deadline. Two changes allow a render between Unity updates. They do not prove image quality. [Panel](Manager/Panel.xaml.cs) keeps the animated manager in front, supports stopping the player and saves a new destination only after startup succeeds. Normal resume keeps the four-second command timeout. The eight-second heartbeat check still applies in play.

Only [the supervisor](Sandbox/Supervisor.h) selects the interactive job policy. The player can use available system commit, so excessive allocations can put pressure on the rest of the PC. Worker jobs keep their memory limits. Keep AppContainer checks, the one-process limit, restricted desktop access, denied networking and termination on job close enabled for both.

Test offline with an existing signed scene that takes over eight seconds to render. From the playground, pause and enter the scene in both a window and a maximized window. Check that the animation advances over Unity, that the scene renders and continues to update for at least ten seconds, and that pause, resume and return travel work. Reopen with the destination saved. In a disposable profile, stop a separate entry with Esc and check that the previous destination survived. Use `ModLabManager.exe --preview-loading` in a development copy to inspect the layout separately.

## Blender recovery and concurrent playtests in 0.8.2

Use a staged development host with Blender 5.3 and the pinned libraries. Run `--check-iteration` for simulated failures, cancellation, edit scope and camera review aggregation. Set `MODLAB_CHECK_POSES=1` and run `./Tools/ModelChecks/Guard.ps1 -Folder artifacts/App-0.8.2` for the native guard, optional libraries, serial recovery, material alignment, joint poses and GLB round trip. Then run `./artifacts/App-0.8.2/Host/ModHost.exe --check-model-load`. It queues 100 fixed requests, half using built-in tools and half using Forge. It tests CPU shape and material views for each and both Blender phases for five. It uses no provider, user recipes or live job data. The production limits remain ten assets per job and three active jobs per server.

For a provider test, request several articulated props with reflective materials and a visible interaction. Compare prototype captures against each integrated camera scenario in the private attempt log. Check the primary control, alternate input and delayed camera turn, then play through the full set manually. Optional local visual edits may proceed even if a sibling asks for more context. Required repairs still need every change. Each changed candidate needs new independent approval and validation.

## Mod settings and focused iteration in 0.8.1

[Compiler](Compiler/Program.cs) collects constant option descriptors from reviewed GameMod calls. [Wire](ModLab/Assets/ModLab/Wire.cs) validates them in the compiler, manager and player. [Mod Settings](Manager/ModSettings.cs) stores overrides by family, kind and ID in the active library. [LiveSession](ModLab/Assets/ModLab/LiveSession.cs) supplies validated values at resume. No installation or new AI job is required.

[GenerationBudget](Server/GenerationBudget.cs) controls creative deadlines separately from validation and cancellation. [TeamAuthor](Server/TeamAuthor.cs) saves completed roles against their exact assignment. [ParallelWork](Server/ParallelWork.cs) retains asset tasks while a proxy correction is rechecked. The isolated [preview](ModLab/Assets/ModLab/Preview.cs) includes eligible canvases on the same three samples. A detected binding or changed pixels alone cannot establish success. [Revision images](Manager/RevisionGallery.cs) use signed hashes and authenticated downloads.

Run the prepared host with `--check-iteration` for component recovery and frozen asset checks. Release checks exercise bounded settings, migration and resume messages. Use `ModLabManager.exe --preview-settings` for a synthetic offscreen layout. For acceptance, generate a spell with a visible indicator and remappable activation. Test reset, conflicts, offline persistence, a focused update and a failed generation with saved work. Compare timelines with and without modeled assets and check behavior manually in the Windows game.

## Authoring contracts

The [worker guide](ModAI/Worker.md) covers every job. [Direct](ModAI/Direct.md) defines the C# mod format, interaction design, graphics, editing and history access. [Gameplay](ModAI/Gameplay.md) and [Jump](ModAI/Jump.md) document narrower profiles. Keep the outputs aligned with the JSON schemas in [ModAI](ModAI). The server also constructs role-specific prompts and checks responses in code. Inspect the matching producer and consumer together.

The [model guide](ModAI/Model.md) and [Blender helpers](ModAI/Forge.py) describe the shared techniques available to artists. [Library staging](Tools/Stage-ModelLibraries.ps1) fetches pinned dependencies. A new modeling feature needs matching review, validation, Unity import, delivery limits and editable recovery data. For UI work, follow the themed interaction and visual direction guidance in the Direct guide. Keep gameplay instructions separate from implementation details in review.

The [0.7.0 roadmap](ROADMAP-0.7.0.md) tracks generation changes and the manual acceptance run. Keep pinned library revisions in sync between development staging and [portable setup](Server/Portable.cs). Release tooling still uses PowerShell 7.2 or newer. The installed host uses its own .NET runtime and starts through the signed file manifest in Connection or directly through `Start-Server.cmd`.

The manager and server share [Codex CLI discovery](Server/CodexCli.cs). To reproduce the 0.7.0 detection failure, install Codex Desktop without a separate CLI on PATH and open ModLab from Explorer. In Connection, look for Codex CLI under AI on this PC. The private archive check exercises detection without a PATH entry, across a stale package path and after server restart when Desktop is registered. Verify the live model list separately with a signed-in account.

[TeamAuthor](Server/TeamAuthor.cs) assembles partial ModEntry classes against a typed plan. Four independent developer slots are separate from ten artist slots. [Forge](ModAI/Forge.py) supplies tested construction tools. Shared functions remain local to one job and expand into the reviewed recipe. [Activity](Manager/Activity.cs) renders live and saved timelines from the same recorded intervals.

Run the staged host with `--check-iteration` for local scheduling, merge and rollback checks. The optional `--check-authors` uses live Codex quota to exercise a small team creation through independent review and isolated compilation without running the game.

For a 3D update to a team draft, test a plan that omits an existing UI author and adds another department. The first pass should retain existing owners and compatible shared fields, and route prior scripts by department. Only intact layouts with one script per role qualify for parallel regeneration. Resuming a compiled checkpoint should recheck the saved source first.

The trusted [Blender renderer](ModAI/Studio.py) has a 15-second startup watchdog. Shape passes allow 30 seconds between markers and 90 seconds total, material passes 75 and 150. Inspect the model's `shape.log`, `material.log` and corresponding `-retry.log`. A missing startup marker on timeout pauses new Blender previews for 60 seconds. [CPU previews](Server/CpuViews.cs) run in separate processes, limited to two alongside the two native Blender workers. They read only hash-checked MDL1, preserve pose inspection and material swatches, and supply approximate direct lighting. CPU material previews do not produce a verified GLB or .blend file. Keep the reviewed recipe and binary. Cancellation, changed bytes and review denials never select procedural fallback.

For manager checks, compare square, 3:2 and panoramic covers in Scenes, Installed Mods and History at narrow and wide sizes. Verify the installed revision keeps its own art after an update. Hover and press buttons in the last row while the page appears. Controls should remain inside their tiles. The cover limit is 4096 pixels per side, 4194304 total pixels and 6 MiB. Material maps retain the 2048-pixel side limit.

A screened request can start modeling while gameplay is being authored. Jobs have independent budgets and cancellation. Preserve the owner’s selected revision when updating. Save the source, model recipes, notes and validation results in the mod’s private workspace. Never commit them to this repository.

If Blender exits during a bake without writing a model issue, ModelGuard reports `Blender exited <unsigned code> stage <index>` in the model's `guard.log`. The first failure moves to `guard-first.log` on retry. Stages 0 through 7 indicate startup, library setup, script execution, modifier evaluation, UV layout, material baking, tangent and mesh export, and shutdown. These markers come from the isolated worker and are diagnostic hints only. The server retries the same approved input in a fresh single-threaded container. A repeated crash can trigger recipe repair and ultimately an independently reviewed procedural replacement while design time remains. The guard distinguishes its own bake watchdog from a lost broker connection. Continue draft requests a revised script for a matching unfinished recipe with this diagnostic. Guard setup and protocol failures remain fatal. Run the staged host with `--check-iteration` to exercise the simulated access violation (3221225477), draft recovery, cancellation and guard errors.

## Build, check and release

1. Use the numbered build in the README. The first build creates a local publisher. It stages an isolated copy of the game, weaves gameplay routes, bakes lighting, builds the player and packages the two matching distributions. Later builds require a higher version. Use `-StageOnly` to defer switching an existing installation.
2. Run `./Tools/ModLab.ps1 Verify`. Use `ModLab Updates.cmd` to inspect or roll back a local installation. Use `./Tools/Prune-History.ps1` to preview obsolete build outputs before deciding whether to remove them. Never delete the whole artifacts directory as routine cleanup.
3. With the local server stopped, check the actual server archive using the matching release’s harness. For example, in PowerShell run the following from the root.

   ```powershell
   $version = '0.7.0'
   & "./artifacts/App-$version/Checks/DirectChecks.exe" --check-private "./artifacts/Delivery/ModLab-Server-$version-Win64.zip"
   ```

   This checks an isolated loopback server, disposable credentials, restart, owner authentication, shutdown, standalone discovery, TLS guest pairing, revocation and tamper rejection. Keep TCP 48738 and 48740 and UDP 48737 free for the check. For a provider change, verify a real request, review the delivered result, explicitly apply it and check offline reload. For network changes, also check a second device, revocation and interrupted transfers.
4. Publish only the client and server ZIPs from the same successful build under one version tag. Record their SHA-256 hashes and build prerequisites. Keep the original ZIPs untouched. Never upload an installation that has already run.

## Moving to another machine

A fresh clone provides the sources, project settings, package pins, worker instructions, build tools and checks. It requires the external software in the README. Set up provider access on the new host. The source repository does not carry anyone’s generated mods, private workspaces, service identities or credentials.

A clean build creates a new signing identity. Use its matching client and server together. For continuity of an existing installation, arrange a separate secure backup of that installation’s state and signing material. Preserve original publisher continuity separately when making official releases. Windows-protected API settings can require re-entry on the new machine. Keep those backups out of Git and release assets.

This is an experimental runtime for trusted private networks. Mod assemblies can share state inside a player process. Treat that as a limitation when evaluating broader deployment.
