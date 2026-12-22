# Player modules and scene lighting

[Runtime](Runtime.md) covers the session and lifetime. LabPlayer owns the persistent controller and runs small independent scripts in Assets/Gameplay. In a Direct plugin override the narrowest matching generated GameMod method. Use the exact signature in GameHooks. Each file is one replacement target. Keep custom state in your ModEntry. Reading Player or View uses LabPlayer.cs without replacing it.

## Per-frame order

- PlayerLook_Angles receives mouse deltas and current pitch. Return (absolute pitch, yaw delta, 0) in degrees. WalkInput_Direction maps local axes to a world direction. PlayerWall_Normal and PlayerAim_Target refine the controller's side/front and aim queries.
- PlayerGround_Check evaluates controller contact and vertical velocity. It can also run for a world script, so keep it free of side effects. JumpInput_Pressed receives both the Space edge and held state. SprintInput_Active receives Shift and movement.
- PlayerWalk_Speed sets walk speed in m/s. PlayerSprint_Speed receives that speed and applies the sprint policy. PlayerJump_Takeoff returns vertical speed before gravity every tick, including airborne frames. PlayerGravity_Integrate receives that value. PlayerMovement_Velocity combines final vertical and planar speeds. Its returned Y persists into the next tick after collision.
- PlayerRoll_Degrees and PlayerFov_Degrees independently control camera bank and field of view. Clamps are ±45 and 35–105 degrees. PlayerImpulse_Apply adds any dash impulse before the controller moves. PlayerPush_Impulse supplies a world impulse per movable rigidbody contact during that move, zero by default. PlayerCollision_Vertical receives the resulting ceiling, side and floor flags.

For a double jump override only PlayerJump_Takeoff. Reset an extra-jump flag when grounded, grant the airborne press once, and otherwise delegate to base. A sprint or FOV override can then remain active. Declare the overridden filename, for example PlayerJump.cs. Do not claim adjacent steps solely because they supply arguments.

The older PlayerMotion_Velocity override supersedes walk, sprint speed, jump, gravity and movement. CameraMotion_Roll and CameraMotion_FieldOfView retain their old signatures and file-level exclusivity. HandlesPlayer takes over the whole loop. Use these only when required. Disable restores base dispatch. Player identity, inputs reserved for recovery and scene landing stay with the game.

## Lighting during Install

- Acquire ScenePipeline once to configure a private URP asset. Declare graphics.pipeline when changing it. Never mutate renderer assets. Use CreateReflectionProbe(worldPosition, size, 256) for an owned HDR box-projected realtime probe. Set cullingMask, intensity, clipping or refreshMode before activation. Default capture is OnAwake.
- Use SceneOverride<Bloom>().intensity.Override(0.45f) or other URP VolumeComponents for an owned global profile. Only overridden parameters change. For adaptive probes use SceneProbes.normalBias.Override(0.1f), samplingNoise, leakReductionMode, intensityMultiplier or worldOffset. Declare shared settings you replace. Profile, components and probes retire on disable.
- For an edit of the playground, baked=true selects its precomputed lightmaps and adaptive probes. AdaptiveProbesLoaded reports whether any APV cells have loaded, not guaranteed coverage of a specific location. New levels have no precomputed data. Place local lights and reflection probes, or call EnableRealtimeGI for dynamic single-bounce diffuse lighting. A standalone mod cannot run the Unity Editor lightmapper.

**Check** · Enable one jump and one FOV change together, then disable the jump. Verify the field of view still changes. A second jump override or a legacy full motion replacement must conflict with the first jump.
