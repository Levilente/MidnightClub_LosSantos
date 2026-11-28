using System;
using GTA;
using GTA.Math;

namespace MidnightClub.UI
{
    /// <summary>G-force reactive HUD (after the FH3 G-force mod): every HUD element sits on its own little spring and is
    /// thrown by the car's acceleration around its own place - each with its own mass and damping, so they move
    /// separately, not as one block. Braking pushes them forward (down), cornering to the outside.</summary>
    public static class HudG
    {
        private sealed class Spring { public float X, Y, Vx, Vy, W, Z, K; }
        private static readonly Spring[] springs =
        {
            new Spring { W = 7.0f, Z = 0.45f, K = 1.0f },   // 0 speedometer
            new Spring { W = 8.5f, Z = 0.55f, K = 0.7f },   // 1 cash / level
            new Spring { W = 6.0f, Z = 0.40f, K = 0.8f },   // 2 minimap road name
            new Spring { W = 9.0f, Z = 0.60f, K = 0.6f },   // 3 objectives
            new Spring { W = 7.8f, Z = 0.50f, K = 0.65f },  // 4 live event
        };
        private static Vector3 lastVel; private static int lastT; private static float gLong, gLat, vzSlow, vzHp;
        /// <summary>Accelerating zooms the HUD in, braking shrinks it (1 = rest).</summary>
        public static float Zoom { get; private set; } = 1f;
        public static float Intensity = 1f;

        /// <summary>Once per frame with the player's car.</summary>
        public static void Update(Vehicle car)
        {
            int now = Game.GameTime; float dt = Math.Max(0.001f, Math.Min(0.05f, (now - lastT) / 1000f)); lastT = now;
            float tl = 0f, tw = 0f, vz = 0f;
            if (car != null && car.Exists())
            {
                var v = car.Velocity; var a = (v - lastVel) / dt; lastVel = v; vz = v.Z;
                if (a.Length() < 60f) { tl = Vector3.Dot(a, car.ForwardVector) / 9.81f; tw = Vector3.Dot(a, car.RightVector) / 9.81f; }
            }
            // vertical: the change of the vertical speed (driving up a slope doesn't count): rising -> down, sinking / landing -> up
            vzSlow += (vz - vzSlow) * Math.Min(1f, dt * 1.5f); vzHp = vz - vzSlow;
            gLong += (Clamp(tl, -1.6f, 1.6f) - gLong) * Math.Min(1f, dt * 10f);
            gLat += (Clamp(tw, -1.6f, 1.6f) - gLat) * Math.Min(1f, dt * 10f);
            float k = Intensity * (Core.Config.Current != null ? Core.Config.Current.HudGForce : 1f);
            foreach (var s in springs)
            {
                // target offset: turning right throws it left; rising off a jump pushes it down, landing / dropping lifts it
                float tx = -gLat * 0.011f * s.K * k, ty = Clamp(vzHp, -8f, 8f) * 0.0035f * s.K * k;
                float ax = s.W * s.W * (tx - s.X) - 2f * s.Z * s.W * s.Vx, ay = s.W * s.W * (ty - s.Y) - 2f * s.Z * s.W * s.Vy;
                s.Vx += ax * dt; s.Vy += ay * dt; s.X += s.Vx * dt; s.Y += s.Vy * dt;
            }
            {   // accelerating (pushed back into the seat) zooms in, braking shrinks: a soft spring of its own
                float tz = 1f + Clamp(gLong, -1.2f, 1.2f) * 0.05f * k, w = 6.5f, z = 0.5f;
                float az = w * w * (tz - Zoom) - 2f * z * w * zoomV; zoomV += az * dt; Zoom += zoomV * dt;
            }
        }
        private static float zoomV;
        /// <summary>Screen offset (fractions) of element id.</summary>
        public static float X(int id) { return id >= 0 && id < springs.Length ? springs[id].X : 0f; }
        public static float Y(int id) { return id >= 0 && id < springs.Length ? springs[id].Y : 0f; }
        private static float Clamp(float v, float a, float b) { return v < a ? a : v > b ? b : v; }
    }
}
