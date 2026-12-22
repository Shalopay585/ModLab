# Template scene and rendering

**Historical baseline** · Configuration before Milestone 1. See [Runtime](Runtime.md) for the current editable level and lifecycle on Unity 6000.5.8f1, URP 17.5, Input System 1.20 and Addressables 2.9.1.

- **Entry** · `ProjectSettings/EditorBuildSettings.asset` originally listed `Assets/Scenes/SampleScene.unity` as the sole enabled scene. It is now the second scene after the bootstrap.
- **Rendering** · The project uses Universal Render Pipeline 17.0.3. Inspect `ProjectSettings/GraphicsSettings.asset` and `ProjectSettings/QualitySettings.asset` for pipeline selection. The PC and mobile pipeline and renderer assets and volume profiles live in `Assets/Settings/`. Check the active quality level when diagnosing differences in materials or lighting.
- **Input** · Build settings reference `Assets/InputSystem_Actions.inputactions`. The template includes Input System 1.11.2. The template initially had no custom controls.
- **Lifecycle and extension** · The starting template included no game-specific loader or override contract. Avoid assuming a plugin can directly replace a serialized scene reference. No mod should edit these base files.
- **Baseline check** · Start the enabled scene and confirm that the camera renders, the frame count advances and the console has no new errors. Repeat in the target player before testing mods.
