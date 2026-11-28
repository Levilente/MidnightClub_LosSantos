using System;
using System.Collections.Generic;
using GTA;
using GTA.Math;
using GTA.Native;

namespace MidnightClub.WorldSim
{
    /// <summary>Traffic that notices you: a car you are about to cut up brakes hard or swerves away (with the horn), and
    /// a car you are bearing down on from behind at speed moves over. GTA's traffic only reacts to what it already
    /// touches; this looks ~2 s ahead at your path.</summary>
    public static class TrafficAwareness
    {
        private static int next; private static readonly Dictionary<int, int> cool = new Dictionary<int, int>();

        /// <summary>About half the drivers react with the wheel; the same driver always behaves the same way.</summary>
        private static bool Reflexes(int handle) { uint h = (uint)handle * 2654435761u; return (h >> 11) % 100 < 50; }

        public static void Tick(Vehicle me)
        {
            int now = Game.GameTime;
            if (now < next || me == null || !me.Exists()) return;
            next = now + 150;
            if (me.Speed < 8f) return;
            try
            {
                var mp = me.Position; var mv = me.Velocity;
                foreach (var v in World.GetNearbyVehicles(mp, 70f))
                {
                    if (v == null || !v.Exists() || v.Handle == me.Handle || v.IsDead) continue;
                    var drv = v.Driver; if (drv == null || !drv.Exists() || drv.IsPlayer) continue;
                    if (Physics.SimWorld.Rivals.Contains(v.Handle)) continue;              // racers drive themselves
                    int until; if (cool.TryGetValue(v.Handle, out until) && now < until) continue;
                    var dp = v.Position - mp; var dv = v.Velocity - mv; float dv2 = dv.LengthSquared(); if (dv2 < 1f) continue;
                    float t = -Vector3.Dot(dp, dv) / dv2; if (t < 0.15f || t > 2.2f) continue;
                    var closest = dp + dv * t; closest.Z = 0;
                    float sameDir = Vector3.Dot(v.ForwardVector, me.ForwardVector);
                    float side = Vector3.Dot(-dp, v.RightVector);                           // where you are, seen from them (+ right)
                    if (closest.Length() < 3.4f)
                    {
                        if (sameDir > 0.75f && Vector3.Dot(dp, me.ForwardVector) > 0f && Math.Abs(side) < 3.5f && me.Speed > v.Speed + 6f)
                        {   // you are coming up behind them fast: the alert ones move over (away from your side), the rest hold their line
                            if (Reflexes(v.Handle) && Math.Abs(side) > 0.8f) Function.Call(Hash.TASK_VEHICLE_TEMP_ACTION, drv, v, side > 0f ? 10 : 11, 320);
                        }
                        else if (t < 1.2f)
                        {   // you cut across them. Only some drivers have the reflexes to steer: the rest brake and lean on the horn.
                            // The swerve goes BEHIND you: away from the way you are moving across their nose, not away
                            // from where you are now (that is exactly where you will be a moment later).
                            float latV = Vector3.Dot(mv - v.Velocity, v.RightVector);           // + = you are moving to their right
                            int dir = Math.Abs(latV) > 2f ? (latV > 0f ? 10 : 11) : (side > 0f ? 10 : 11);
                            bool steers = Reflexes(v.Handle) && t >= 0.55f;
                            Function.Call(Hash.TASK_VEHICLE_TEMP_ACTION, drv, v, steers ? dir : t < 0.8f ? 6 : 1, steers ? 380 : t < 0.8f ? 1100 : 700);
                            Function.Call(Hash.START_VEHICLE_HORN, v, 900, Game.GenerateHash("HELDDOWN"), false);
                        }
                        else Function.Call(Hash.TASK_VEHICLE_TEMP_ACTION, drv, v, 1, 700);   // a lift and a dab of brakes
                        cool[v.Handle] = now + 2500;
                    }
                }
                if (cool.Count > 200) cool.Clear();
            }
            catch { }
        }
    }
}
