# ModLab

A Windows tabletop and gameplay sandbox built with Unity. Describe a change in **Create**, watch **Generations → Running**, open **For review**, then choose **Apply**. Esc opens the manager. Installed mods remain available offline. Generating or updating one needs a connected authoring server.

## Enter a scene

Open **Scenes** and choose **Enter**. The animated screen stays up while the manager checks files and Unity prepares the first frames. Large scenes can take a while. **Esc** during loading stops the player and returns to recovery. An interrupted trip keeps the previous destination selected. During play, **Esc** still pauses and opens the manager.

## Tune a mod

Open **Mod Settings** or choose **Configure** on a configurable installed mod. Adjust values or rebind controls and resume with Esc. The changes are local and work offline. Reset to defaults restores the author's choices. Older mods keep their original controls until authored with settings. The manager warns about shared bindings it knows about.

Low, Mid and High allow up to 10, 20 and 30 minutes of design respectively. Finishing, checks and transfers can continue afterward. Open **Screenshots and models** on a downloaded revision to compare available frames with an installed or parent version. Images are optional and stay separate from exported packages.

## Install on Windows x64

Download the client and server ZIPs from the [same GitHub release](https://github.com/Shalopay585/ModLab/releases/latest). One server can serve several trusted players. Extract the ZIPs into separate, writable folders on NTFS. Keep the directory structure intact.

1. Both packages include their runtime. No PowerShell installation or script policy changes are needed. ModAI can build procedural 3D assets on a clean host. For detailed Blender work, optionally install Blender 5.3 and Git for Windows. Use the default location, add Blender to PATH or set `MODLAB_BLENDER` to its executable path. The server checks availability before planning and fetches pinned modeling libraries on first use. If the libraries are unavailable, artists can still use Blender's built-in tools. Without Blender, the server uses procedural geometry.
2. Run `ModLab\ModLabManager.exe`. Open **Connection → Choose server folder**, select the extracted `ModLab-Server` directory and choose **Start private server**. Use **This PC only** unless you intend to share. The manager verifies the server files and connects to a separate library. Stop any other local ModLab host first.
3. Under **AI on this PC**, check CLI availability or paste a provider key and choose **Save**. Saved keys load when you start this server again. Use **Replace** or **Remove** when jobs are idle. The manager remembers the folder. You decide when to start the server. Closing ModLab or choosing **Stop server** lets accepted jobs finish before shutdown.
4. In **Create → Settings**, choose the provider, model and effort. Use **Installed Mods → Request update** or **History → Request update** to reuse prior work. For example, ask to keep the latest rules and restore the original v1 pieces.

### Connect over a trusted LAN or Radmin VPN

Choose **Local network** and the LAN or VPN adapter before starting the host. A guest needs only the matching client. Open **Connection** on both machines. Discovery runs automatically. Use **Refresh local servers** to scan again, then **Connect** beside the host address. Compare the displayed code on both devices. Choose **Allow device** on the host and confirm on the client. This establishes a pinned TLS connection without copying an invite. The client remembers its paired host. Use **Refresh devices** and **Revoke** to manage access.

Allow discovery on UDP 48737 and private TLS on TCP 48738 on the selected private network only. Broadcast discovery requires the same IPv4 subnet and a network that forwards broadcasts. Do not forward these ports to the public internet. Guests cannot manage the server. A paired guest can spend the host's AI quota.

### Run a standalone server

For an independent host, run `ModLab-Server\Start-Server.cmd`. Press Enter for this computer only, or type a private adapter name. Keep the console open. Compare the code with the connecting client and type `allow CODE` using that code. This mode stays running until you stop it.

The host console also accepts `list`, `revoke DEVICE_ID` and `stop`. For an upgrade, finish jobs, stop the server and back up the entire server folder. Preserve `Data`, `private` and `publisher.der` together under the same Windows account. Extract the new release to a fresh folder and transfer the preserved state while the server is stopped. Choose the new folder in Connection. Never share these state folders or the contents of a configured server installation. Distribute the original ZIPs.

## Configure authoring on the server

| Provider | Host setup |
| --- | --- |
| Codex CLI | Sign in to Codex Desktop for Windows or make a signed-in `codex.exe` available on PATH. ModLab detects the registered desktop app even when launched from Explorer. |
| Claude CLI | Sign in and make `claude.exe` available on PATH. |
| OpenAI API | Save an OpenAI key in Connection or set `OPENAI_API_KEY` on the host. |
| Claude API | Save an Anthropic key in Connection or set `ANTHROPIC_API_KEY` on the host. |

Connection stores keys under `private` using Windows DPAPI and the server's identity. Moving to another PC or Windows account can require re-entry. Removing a saved key restores any environment setting. Restart after changing environment variables. CLI model discovery does not verify login. The selected provider receives job context, which can include source, earlier work and preview images. Paired players consume the host's provider quota. Only pair people you trust. Keep credentials off guest devices and out of prompts.

The server discovers installed CLI models and configured API catalogs. Model discovery does not guarantee quota or access. The [OpenAI model list](https://developers.openai.com/api/reference/resources/models/methods/list) can omit effort information. Estimated settings are labeled. The [Anthropic model list](https://platform.claude.com/docs/en/api/models/list) can include capability flags. The [Claude CLI](https://code.claude.com/docs/en/cli-reference) can also supply model aliases. The server caches discovery for three minutes. Fast is shown when advertised. Research can be disabled.

All authors use the same server tools for editing, Blender, compilation, preview, screening and review. Updates can request earlier saved work within the same owner's mod, including drafts and completed models omitted from a release. Restored assets still pass validation. Texture generation defaults to Codex for Codex jobs, OpenAI images for OpenAI API jobs and procedural materials for Claude. Set `MODLAB_TEXTURE_PROVIDER` to `codex`, `openai` or `procedural` to override this for all authors. Choosing a separate image service sends it texture subjects and can incur additional charges.

## Follow a generation

**Generations** separates running jobs, revisions awaiting review and recently stopped requests. Open **Timeline** on a completed request in History or Installed Mods to see recorded work offline. Filter by authors, 3D modelers or checks and tools. Times include provider waits. Imported packages and older jobs may have no recording.

**Inspect** shows the installed revision without changing it. **Request update** starts a separate draft from the selected version. Only **Apply** or an explicit rollback switches revisions.

For multi-part creations the server can run gameplay, environment, shader and UI authors alongside up to ten modelers. They share a design brief. While artists work, the camera can test controls, inspect the environment and check finished textures with temporary geometry. The server repeats planned actions on integrated assets and inspects short motion sequences for lighting defects. Critical failures and unverified outcomes require correction. Planning, specialist contributions and gameplay corrections follow the selected time budget without a fixed pass count. If a description fails validation, the activity list identifies the field being corrected. Camera tests sample interactions and cannot verify a full playthrough. **Continue draft** resumes prior work. Use a follow-up to request a change or **Start over** for a fresh attempt. Keep manual Apply as the last step after your own playtest.

**3D preview** normally uses Blender. If it stalls, a separate CPU renderer shows the reviewer the same verified mesh, joints and maps under approximate lighting. A native bake crash gets one fresh single-threaded retry. If recovery fails, the server can request an independently checked procedural replacement for that asset. For an interrupted generation, open **History** and choose **Continue draft** on the failed attempt to reuse matching work.

With Codex or OpenAI images enabled, the image service also receives a short concept and appearance brief for a landscape 3:2 library cover. The manager fits the entire image, including covers made for earlier versions. Illustration is optional. Visual creations can use a reviewed gameplay frame instead. Image generation, independent review and concurrent work can increase quota usage. Set `MODLAB_TEXTURE_PROVIDER=procedural` to skip image generation. Reference games by name to describe movement, rules, pacing and appearance for original mods.

## Build from source

Use a short checkout path on Windows x64. Install Git for Windows, PowerShell 7.2+, the .NET 10 SDK with ASP.NET Core and Windows Desktop runtimes, Visual Studio C++ x64 build tools and a Windows SDK with DXC and FXC. Install Unity 6000.5.8f1 in the default Unity Hub editor directory with Windows build support. Activate the editor and make `unity run` available. Initial setup needs internet access for package restore, graphics dependencies and Blender libraries.

From the repository root, run the following in PowerShell.

```powershell
pwsh -NoProfile -File ./Tools/Publish.ps1 -Version 0.8.5
.\ModLab.cmd
```

The script builds locally. It never pushes to GitHub. It creates a signing identity on a fresh checkout and writes both distribution ZIPs under `artifacts/Delivery`. Use a higher version on later builds. `ModLab Updates.cmd` provides verification and rollback. Keep `artifacts` private. It contains installation keys and locally authored mods as well as replaceable build output.

The Unity project lives under [ModLab](ModLab). [Manager](Manager) owns the player UI, [Server](Server) coordinates jobs, [ModAI](ModAI) defines author contracts and [Sandbox](Sandbox) contains the native isolation and rendering bridges. Third-party dependencies retain their own terms and notices.

## Continue development

Read the [maintainer guide](AGENTS.md), [development handoff](DEVELOPMENT.md) and [modAI worker instructions](ModAI/Worker.md) before changing the project.
