using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Rendering.Universal;

namespace ModLab
{
    internal sealed class LabPlayer
    {
        readonly CharacterController body;
        readonly Transform eye;
        readonly Camera lens;
        readonly Gameplay.CameraMotion cameraMotion=new Gameplay.CameraMotion();
        float pitch, decay;
        readonly Gameplay.PlayerMotion movement=new Gameplay.PlayerMotion();
        readonly Gameplay.WalkInput walkInput=new Gameplay.WalkInput();
        readonly Gameplay.JumpInput jumpInput=new Gameplay.JumpInput();
        readonly Gameplay.SprintInput sprintInput=new Gameplay.SprintInput();
        readonly Gameplay.PlayerLook look=new Gameplay.PlayerLook();
        readonly Gameplay.PlayerGround ground=new Gameplay.PlayerGround();
        readonly Gameplay.PlayerWall wallSense=new Gameplay.PlayerWall();
        readonly Gameplay.PlayerAim aim=new Gameplay.PlayerAim();
        readonly Gameplay.PlayerWalk walk=new Gameplay.PlayerWalk();
        readonly Gameplay.PlayerSprint run=new Gameplay.PlayerSprint();
        readonly Gameplay.PlayerJump takeoff=new Gameplay.PlayerJump();
        readonly Gameplay.PlayerGravity gravity=new Gameplay.PlayerGravity();
        readonly Gameplay.PlayerMovement motion=new Gameplay.PlayerMovement();
        readonly Gameplay.PlayerImpulse impulseResponse=new Gameplay.PlayerImpulse();
        readonly Gameplay.PlayerCollision collision=new Gameplay.PlayerCollision();
        readonly Gameplay.PlayerRoll bank=new Gameplay.PlayerRoll();
        readonly Gameplay.PlayerFov zoom=new Gameplay.PlayerFov();
        readonly PlayerContact contact;
        public TrustedTraversal.Hook Extension;
        public Transform View => eye;
        public bool Grounded => ground.Check(body.isGrounded,movement.vertical,Position);
        Vector3 impulse;
        internal static readonly Vector3 DefaultSpawn=new Vector3(0,.15f,-7);
        Vector3 respawn=DefaultSpawn;
        float respawnYaw;
        public void CommitSpawn(Vector3 feet,float yaw,bool arrived) {
            respawn=feet;
            respawnYaw=yaw;
            if(arrived) ResetMotion();
        }
        void ResetMotion() {
            impulse=Vector3.zero;
            movement.vertical=0;
            pitch=0;
            body.transform.rotation=Quaternion.Euler(0,respawnYaw,0);
            eye.localRotation=Quaternion.identity;
        }

        public LabPlayer(Transform parent)
        {
            var actor = new GameObject("Player");
            actor.transform.SetParent(parent);
            actor.transform.position = DefaultSpawn;
            body = actor.AddComponent<CharacterController>();
            contact = actor.AddComponent<PlayerContact>();
            body.height=1.82f;
            body.radius=.34f;
            body.center=Vector3.up*.92f;
            body.stepOffset=.27f;
            var camera = new GameObject("Player view",typeof(Camera),typeof(AudioListener));
            camera.tag="MainCamera";
            eye=camera.transform;
            eye.SetParent(actor.transform,false);
            eye.localPosition=Vector3.up*1.62f;
            lens=camera.GetComponent<Camera>();
            lens.GetUniversalAdditionalCameraData().renderPostProcessing=true;
            lens.fieldOfView=72;
            lens.nearClipPlane=.05f;
        }

        public void StopMod() => impulse=Vector3.zero;

        public Vector3 Position=>body.transform.position;
        public void MoveTo(Vector3 target) {
            body.enabled=false; body.transform.position=target; body.enabled=true;
        }
        public bool TryPlace(Vector3 original,bool landing=false)
        {
            bool enabled=body.enabled;
            body.enabled=false;
            try {
                Physics.SyncTransforms();
                bool Free(Vector3 p)=>!Physics.CheckCapsule(p+Vector3.up*.35f,p+Vector3.up*1.48f,.31f,~0,QueryTriggerInteraction.Ignore);
                if(Free(original) && Physics.Raycast(original+Vector3.up*.2f,Vector3.down,out var below,
                    landing ? 2f : 120f,~0,QueryTriggerInteraction.Ignore) && (!landing || below.normal.y>=.72f)) {
                    body.transform.position=original;
                    return true;
                }
                float best=float.MaxValue;
                var point=original;
                for(int ring=0;ring<=40 && ring*.5f<=best;ring++) {
                    int steps=ring==0?1:ring*6;
                    for(int i=0;i<steps;i++) {
                        var ray=original+Quaternion.Euler(0,360f*i/steps,0)*Vector3.forward*(.5f*ring)+Vector3.up*(landing?2:24);
                        if(!Physics.Raycast(ray,Vector3.down,out var hit,landing?10:150,~0,QueryTriggerInteraction.Ignore) || hit.normal.y<.72f) continue;
                        var candidate=hit.point+Vector3.up*.025f;
                        float distance=(candidate-original).magnitude;
                        if(distance<best && Free(candidate)) {best=distance;point=candidate;}
                    }
                }
                if(best==float.MaxValue) {
                    if(landing) return false;
                    // A replacement island can be smaller than the previous map.
                    // Keep this player and its state even when no nearby ground exists.
                    var start=new Vector3(0,.15f,-7);
                    if(!Physics.Raycast(start+Vector3.up*24,Vector3.down,out var floor,150,~0,QueryTriggerInteraction.Ignore)
                        || floor.normal.y<.72f) return false;
                    point=floor.point+Vector3.up*.025f;
                    if(!Free(point)) return false;
                }
                body.transform.position=point;
                return true;
            } finally {body.enabled=enabled;}
        }
        public void ResetView()
        {
            if(eye) eye.localRotation=Quaternion.Euler(pitch,0,0);
            if(lens) lens.fieldOfView=72;
        }

        static bool LegacyOverride(string method,string hook)
        {
#if MODLAB_DIRECT && !UNITY_EDITOR
            if(GameMod.Route(hook)!=null) return true;
#endif
            return Router.Matches(method);
        }

        Vector3 Velocity(Vector3 move,Vector3 wall,Vector3 target,bool grounded,bool jump,bool sprint,float dt)
        {
            var t=body.transform;
            // Whole-method overrides retain their original arguments and ref vertical.
            if(LegacyOverride("PlayerMotion.Velocity","PlayerMotion_Velocity"))
                return movement.Velocity(move,t.forward,eye.forward,wall,target,t.position,grounded,jump,sprint,dt);
            float speed=run.Speed(walk.Speed(move,grounded,dt),sprint,move,grounded,dt);
            float vertical=takeoff.Takeoff(movement.vertical,grounded,jump,move,wall,dt);
            vertical=gravity.Integrate(vertical,grounded,wall,dt);
            var result=motion.Velocity(move,speed,vertical,t.forward,eye.forward,wall,target,t.position,grounded,jump,sprint,dt);
            movement.vertical=result.y;
            return result;
        }

        public void Tick(LogicPort logic)
        {
            var keyboard=Keyboard.current;
            if (keyboard==null) return;
            var t=body.transform;
            var mouse=Mouse.current;
            Vector2 delta=mouse==null ? Vector2.zero : mouse.delta.ReadValue();
            float dt=Time.deltaTime;
            var angles=look.Angles(delta.x,delta.y,pitch,dt);
            t.Rotate(0,angles.y,0);
            pitch=angles.x;
            eye.localRotation=Quaternion.Euler(pitch,0,0);
            float x=(keyboard.dKey.isPressed?1:0)-(keyboard.aKey.isPressed?1:0);
            float z=(keyboard.wKey.isPressed?1:0)-(keyboard.sKey.isPressed?1:0);
            var move=walkInput.Direction(x,z,t.right,t.forward);
            var origin=t.position+Vector3.up;
            var wall=Vector3.zero;
            if (Physics.Raycast(origin,t.right,out var hit,.85f) ||
                Physics.Raycast(origin,-t.right,out hit,.85f) ||
                Physics.Raycast(origin,t.forward,out hit,.85f)) wall=hit.normal;
            wall=wallSense.Normal(wall,t.position,t.forward,t.right);
            bool aimed=Physics.Raycast(eye.position,eye.forward,out hit,60f);
            var target=aim.Target(eye.position,eye.forward,aimed,hit.point);
            bool grounded=Grounded;
            bool sprint=sprintInput.Active(keyboard.leftShiftKey.isPressed,move,grounded,dt);
            bool jump=jumpInput.Pressed(keyboard.spaceKey.wasPressedThisFrame,keyboard.spaceKey.isPressed,grounded,dt);
            var velocity=Velocity(move,wall,target,grounded,jump,sprint,dt);
            // Roll around the view axis keeps aiming and horizontal movement independent of bank.
            float roll=LegacyOverride("CameraMotion.Roll","CameraMotion_Roll")
                ? cameraMotion.Roll(wall,t.right,velocity,move,grounded,sprint,dt)
                : bank.Degrees(wall,t.right,velocity,move,grounded,sprint,dt);
            float fov=LegacyOverride("CameraMotion.FieldOfView","CameraMotion_FieldOfView")
                ? cameraMotion.FieldOfView(velocity,move,grounded,sprint,dt)
                : zoom.Degrees(velocity,move,grounded,sprint,dt);
            eye.localRotation=Quaternion.Euler(pitch,0,Mathf.Clamp(roll,-45f,45f));
            lens.fieldOfView=Mathf.Clamp(fov,35f,105f);
            if(Extension!=null) {
                velocity=Extension(eye,velocity,move,wall,grounded,sprint,Time.deltaTime);
                movement.vertical=velocity.y;
            }
            movement.vertical=Mathf.Clamp(movement.vertical,-65,65);
            if (logic!=null && logic.Tick(keyboard.qKey.wasPressedThisFrame,out int speed,out int falloff))
            {
                impulse=t.right*speed;
                decay=falloff;
            }
            contact.velocity=impulseResponse.Apply(velocity,impulse,t.position,grounded,dt);
            CollisionFlags flags;
            contact.moving=true;
            try { flags=body.Move(contact.velocity*dt); }
            finally { contact.moving=false; }
            movement.vertical=collision.Vertical(movement.vertical,(flags & CollisionFlags.Above)!=0,
                (flags & CollisionFlags.Sides)!=0,(flags & CollisionFlags.Below)!=0,dt);
            impulse=Vector3.MoveTowards(impulse,Vector3.zero,decay*dt);
            if (t.position.y < Mathf.Min(-12,respawn.y-12)) {
                MoveTo(respawn);
                ResetMotion();
            }
        }
    }
}
