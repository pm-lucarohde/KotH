using System;
using KotH.Client.Settings;
using Stride.Core;
using Stride.Core.Mathematics;
using Stride.Engine;

namespace KotH.Client.Menu
{
    /// <summary>The main menu's backdrop: the camera circles the mountain slowly, high up at a
    /// slant, rising and sinking a little, the mountain right of the buttons. Only while
    /// <see cref="Active"/>; otherwise the camera has the field of view of the settings.</summary>
    /// <userdoc>Camera flight behind the main menu.</userdoc>
    [DataContract("KotH.MenuCamera")]
    [Display("Menu camera flight")]
    public sealed class MenuCamera : SyncScript
    {
        /// <userdoc>Centre of the path (x, z in metres), about the mountain's axis.</userdoc>
        [Display("Centre", "Path")] public Vector2 Centre;

        /// <userdoc>Distance of the camera from the centre in metres.</userdoc>
        [Display("Radius", "Path")] public float Radius = 265f;

        /// <userdoc>Mean height of the camera in metres.</userdoc>
        [Display("Height", "Path")] public float Height = 142f;

        /// <userdoc>How far the camera bobs up and down around the mean height, in metres.</userdoc>
        [Display("Bob", "Path")] public float Bob = 12f;

        /// <userdoc>Seconds for one lap around the mountain.</userdoc>
        [Display("Lap time", "Path")] public float Period = 150f;

        /// <userdoc>Height in metres the camera looks at on the mountain's axis.</userdoc>
        [Display("Look height", "View")] public float LookHeight = 62f;

        /// <userdoc>How far the view passes beside the mountain (metres, positive = mountain moves right).</userdoc>
        [Display("Aside", "View")] public float LookAside = 60f;

        /// <userdoc>Vertical field of view in the menu in degrees.</userdoc>
        [Display("Field of view", "View")] public float FieldOfView = 50f;

        /// <userdoc>Where on the path the flight starts, in degrees.</userdoc>
        [Display("Start angle", "Path")] public float StartAngle = 200f;

        /// <summary>Set by GameRoot while the main menu is open.</summary>
        [DataMemberIgnore] public bool Active { get; set; }

        /// <summary>Set while a cutscene aims the camera itself (<see cref="Aim"/>); the flight waits.</summary>
        [DataMemberIgnore] public bool Scripted { get; set; }

        CameraComponent cam;
        float defaultNear = 0.04f;
        bool wasActive;
        double time;

        /// <summary>Puts the camera at eye looking at target, with a vertical field of view in degrees.</summary>
        public void Aim(Vector3 eye, Vector3 target, float fieldOfView)
        {
            Matrix world = Matrix.Invert(Matrix.LookAtRH(eye, target, Vector3.UnitY));
            world.Decompose(out _, out Quaternion rotation, out _);
            Entity.Transform.Position = eye;
            Entity.Transform.Rotation = rotation;
            if (cam != null)
            {
                cam.VerticalFieldOfView = fieldOfView;
                cam.NearClipPlane = 0.8f;
            }
        }

        public override void Start()
        {
            cam = Entity.Get<CameraComponent>();
            if (cam != null)
                defaultNear = cam.NearClipPlane;
        }

        public override void Update()
        {
            if (cam == null)
                return;
            if (!Active)
            {
                cam.VerticalFieldOfView = ClientSettings.Applied.Fov;
                if (wasActive)
                {
                    cam.NearClipPlane = defaultNear;
                    wasActive = false;
                }
                return;
            }
            wasActive = true;
            if (Scripted)
                return;

            time += Game.UpdateTime.Elapsed.TotalSeconds;
            double turn = 2.0 * Math.PI * time / Math.Max(Period, 1f);
            double a = MathUtil.DegreesToRadians(StartAngle) + turn;
            float bob = Bob * (float)Math.Sin(turn * 2.0 + 0.7);
            var eye = new Vector3(Centre.X + Radius * (float)Math.Sin(a),
                                  Height + bob,
                                  Centre.Y + Radius * (float)Math.Cos(a));

            // Look at the axis, shifted to the camera's left: the mountain then sits right of centre.
            // Lifting the target with the bob keeps pitch constant so the horizon stays steady.
            var toAxis = new Vector3(Centre.X - eye.X, 0f, Centre.Y - eye.Z);
            toAxis.Normalize();
            var left = Vector3.Cross(Vector3.UnitY, toAxis);
            var target = new Vector3(Centre.X, LookHeight + bob, Centre.Y) + left * LookAside;

            Matrix world = Matrix.Invert(Matrix.LookAtRH(eye, target, Vector3.UnitY));
            world.Decompose(out _, out Quaternion rotation, out _);
            Entity.Transform.Position = eye;
            Entity.Transform.Rotation = rotation;
            cam.VerticalFieldOfView = FieldOfView;
            // Closer near plane (0.04 m) leaves too little float32 clip precision at 20 km, making
            // far sea triangles jump by +/-1 px each frame; the menu figure sits 2 m out.
            cam.NearClipPlane = 0.8f;
        }
    }
}
