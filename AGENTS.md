# ModLab development guide

These instructions are for people and coding assistants maintaining ModLab. Keep them outside the headless author’s job context. The mod author has a separate [worker contract](ModAI/Worker.md).

## Start a change

1. Work from the checkout root. Only the inner [ModLab](ModLab) folder is a Unity project. Read [setup](README.md), [development notes](DEVELOPMENT.md) and the [game index](ModLab/Docs/README.md). Check the affected system pages and source before editing. Check the actual Unity version, package manifest and package lock.
2. Inspect `git status --short --branch` and recent commits. Preserve unrelated edits, Unity asset metadata, signing identities, local installations and model sources. Keep generated jobs and output under ignored paths.
3. Identify the smallest end-to-end check for the change. Record how to reproduce a failure and how to verify the fix. Discuss proposals separately from decisions. The project maintainer can clarify requirements. Runtime mod jobs must finish unattended.
4. Read [Worker](ModAI/Worker.md), [Direct](ModAI/Direct.md) and the relevant schemas before changing author behavior. Read [Model](ModAI/Model.md) for modeling work. Follow the implementation through the server, checks, installed manager and game where applicable.

## Keep these boundaries intact

- The trusted Windows manager owns pause, Esc, recovery, connection credentials, library and manual Apply. Keep the manager responsive while generation, transfers and checks run. Generated code belongs only in isolated player or preview processes. Keep compilation and rendering separate from the broker.
- Every generation goes through screening, independent review of the actual content, validation and signed delivery. Repeat review for changed candidates. Treat prompts, model responses, archived inputs, network replies and imported assets as untrusted. Deny unsafe or unsupported operations with useful errors.
- Keep owner, mod series and revision boundaries explicit. Preserve earlier sources and recoverable drafts, protect the last working revision, and keep installed mods usable offline. Maintain compatibility and conflict checks before activation.
- Keep server launch explicit. Default to this PC. Use authenticated loopback or paired private TLS. Never expose server administration to guests. Preserve signature checks before setup, device trust, per-user credential protection and graceful job completion on disconnect.
- Keep secrets, personal paths, generated mods, authoring inputs, logs, caches, build directories and distribution ZIPs out of Git. Only include approved game source, author guidelines and schemas in the job export. Never send local details or raw user prompts to public search.
- Keep runtime provider choices behind the same tools and enforcement. Review budgets, cancellation, retry, resource limits and error recovery when changing an authoring path. Preserve visual review and recovery from unavailable services.
- Preserve the player, input, UI and session objects across level changes. Keep the game-owned recovery controls functional even if a mod misbehaves. Use clear language and visible progress. Design interfaces for the decisions each player needs to make.

## Verify and hand off

- For commits with work by Codex, keep the human author identity and add the Git trailer `Co-authored-by: Codex <codex@openai.com>` after a blank line in the commit message.

- Use targeted compilation, static checks and isolated service checks. Keep existing installations usable. Separate actual AI results from simulations, and report which checks still require gameplay, a real provider, another device or particular hardware.
- Update the appropriate guide when behavior, architecture or tooling changes. Review the staged paths and run `git diff --cached --check`. Commit coherent changes. Keep releases separate from source commits and get the maintainer's approval before external publication.
- Leave a short handoff covering the change, evidence, remaining limitations and next reproducible check. Future contributors must be able to continue from this checkout without a private conversation or a copy of anyone’s credentials.
