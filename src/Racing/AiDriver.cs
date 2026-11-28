using System;
using System.Collections.Generic;
using GTA;
using GTA.Math;
using GTA.Native;

namespace MidnightClub.Racing
{
    /// <summary>The race line: the roads between the checkpoints (A* on the road graph), smoothed and resampled every
    /// 3 m, with each point's corner radius.</summary>
    public sealed class RacingLine
    {
        public readonly List<Vector3> P = new List<Vector3>(); public float[] R, S;
        public static RacingLine Build(Vector3 start, List<Vector3> cps)
        {
            var raw = new List<Vector3> { start };
            var prev = start;
            foreach (var cp in cps)
            {
                List<Vector3> seg = null;
                try { seg = RoadGraph.Route(prev, cp); } catch { }
                float straight = prev.DistanceTo(cp), len = 0f;
                if (seg != null) for (int i = 1; i < seg.Count; i++) len += seg[i].DistanceTo(seg[i - 1]);
                if (seg == null || seg.Count < 2 || len > straight * 3f + 200f) seg = new List<Vector3> { prev, cp };   // off-road or no road: straight
                for (int i = 1; i < seg.Count; i++) raw.Add(seg[i]);
                raw.Add(cp); prev = cp;
            }
            // Chaikin twice: a flowing line instead of the node polygon
            for (int it = 0; it < 2; it++)
            {
                var n = new List<Vector3> { raw[0] };
                for (int i = 0; i < raw.Count - 1; i++) { n.Add(raw[i] * 0.75f + raw[i + 1] * 0.25f); n.Add(raw[i] * 0.25f + raw[i + 1] * 0.75f); }
                n.Add(raw[raw.Count - 1]); raw = n;
            }
            var L = new RacingLine();
            L.P.Add(raw[0]); float carry = 0f;
            for (int i = 1; i < raw.Count; i++)
            {
                var a = raw[i - 1]; var b = raw[i]; float d = a.DistanceTo(b); if (d < 0.01f) continue;
                float t = 3f - carry;
                while (t <= d) { L.P.Add(a + (b - a) * (t / d)); t += 3f; }
                carry = d - (t - 3f);
            }
            int c = L.P.Count; L.R = new float[c]; L.S = new float[c];
            for (int i = 1; i < c; i++) L.S[i] = L.S[i - 1] + L.P[i].DistanceTo(L.P[i - 1]);
            for (int i = 0; i < c; i++)
            {   // circumradius through points 4 apart (12 m): the corner the car really has to make
                int a = Math.Max(0, i - 4), b = Math.Min(c - 1, i + 4);
                L.R[i] = Radius(L.P[a], L.P[i], L.P[b]);
            }
            return L;
        }
        private static float Radius(Vector3 a, Vector3 b, Vector3 c)
        {
            float abx = b.X - a.X, aby = b.Y - a.Y, acx = c.X - a.X, acy = c.Y - a.Y;
            float cross = abx * acy - aby * acx; if (Math.Abs(cross) < 1e-3f) return 9999f;
            float ab = (float)Math.Sqrt(abx * abx + aby * aby), bc = (float)Math.Sqrt((c.X - b.X) * (c.X - b.X) + (c.Y - b.Y) * (c.Y - b.Y)), ca = (float)Math.Sqrt(acx * acx + acy * acy);
            return Math.Min(9999f, ab * bc * ca / (2f * Math.Abs(cross)));
        }
    }

    /// <summary>Midnight Club's own racing driver for the native physics: it drives the race line at the limit of its
    /// tyres (corner speed from the radius and the grip, braking points from a backward pass), steers by pure pursuit
    /// with counter-steer when the rear steps out, overtakes around cars in its way and backs out when stuck. GTA's
    /// AI only sees GTA's tyres, which is why its racers were slow and nervous.</summary>
    public sealed class AiDriver
    {
        private readonly RacingLine line; private readonly float[] vMax;
        private int idx; private float off, offT; private int stuckAt = -1, reverseUntil;
        public float Grip;   // usable lateral grip, m/s2

        public AiDriver(RacingLine l, float gripG, float brakeG)
        {
            line = l; Grip = gripG * 9.81f;
            int n = l.P.Count; vMax = new float[n];
            for (int i = 0; i < n; i++) vMax[i] = Math.Min(95f, (float)Math.Sqrt(Grip * l.R[i]));
            float aB = brakeG * 9.81f;
            for (int i = n - 2; i >= 0; i--) { float ds = l.S[i + 1] - l.S[i]; vMax[i] = Math.Min(vMax[i], (float)Math.Sqrt(vMax[i + 1] * vMax[i + 1] + 2f * aB * ds)); }
        }

        public void Drive(Vehicle car, IEnumerable<Vehicle> others, bool go)
        {
            if (car == null || !car.Exists()) return;
            int now = Game.GameTime;
            var pos = car.Position; var vel = car.Velocity; float v = Vector3.Dot(vel, car.ForwardVector);
            // where on the line are we (search ahead of the last place)
            int n = line.P.Count, best = idx; float bd = float.MaxValue;
            for (int i = Math.Max(0, idx - 5); i < Math.Min(n, idx + 80); i++) { float d = (line.P[i] - pos).LengthSquared(); if (d < bd) { bd = d; best = i; } }
            if (bd > 60f * 60f) for (int i = 0; i < n; i += 4) { float d = (line.P[i] - pos).LengthSquared(); if (d < bd) { bd = d; best = i; } }   // far off: search all
            idx = best;
            if (!go) { Physics.SimWorld.Drive(car, 3, 0f, 1f, 0f); Physics.SimWorld.Steer(car, 0f); return; }
            // stuck: back out with the wheel the other way
            if (Math.Abs(v) < 1.5f) { if (stuckAt < 0) stuckAt = now; else if (now - stuckAt > 2500 && now > reverseUntil) { reverseUntil = now + 1600; stuckAt = -1; } } else stuckAt = -1;
            var fwd = car.ForwardVector; var right = car.RightVector;
            // overtaking: a car close ahead on the line moves our line to the side with room
            int ahead = Math.Min(n - 1, idx + 3);
            var dirL = line.P[Math.Min(n - 1, idx + 1)] - line.P[idx]; dirL.Z = 0; if (dirL.Length() < 0.1f) dirL = fwd; dirL.Normalize();
            var nrmL = new Vector3(dirL.Y, -dirL.X, 0f);   // right of the line
            offT = 0f; bool blocked = false;
            foreach (var o in others)
            {
                if (o == null || !o.Exists() || o.Handle == car.Handle) continue;
                var d = o.Position - pos; float along = Vector3.Dot(d, dirL), lat = Vector3.Dot(d, nrmL) - off;
                if (along < 1f || along > 28f || Math.Abs(lat) > 2.8f) continue;
                float closing = v - Vector3.Dot(o.Velocity, dirL);
                if (closing < 0.5f && along > 8f) continue;
                offT = lat >= 0f ? -3.2f : 3.2f;
                if (along < 9f && closing > 4f) blocked = true;
            }
            off += Math.Max(-2.5f * 0.016f, Math.Min(2.5f * 0.016f, offT - off));
            // target point (pure pursuit), farther ahead the faster we go
            float ld = Math.Max(7f, Math.Min(42f, 6f + 0.42f * Math.Abs(v)));
            int ti = Math.Min(n - 1, idx + (int)(ld / 3f));
            var tgtDir = line.P[Math.Min(n - 1, ti + 1)] - line.P[ti]; tgtDir.Z = 0; if (tgtDir.Length() < 0.1f) tgtDir = dirL; tgtDir.Normalize();
            var tgt = line.P[ti] + new Vector3(tgtDir.Y, -tgtDir.X, 0f) * off;
            var to = tgt - pos; float lx = Vector3.Dot(to, right), ly = Vector3.Dot(to, fwd), l2 = Math.Max(1f, lx * lx + ly * ly);
            Vector3 mn, mx; car.Model.GetDimensions(out mn, out mx); float wb = Math.Max(2.2f, (mx.Y - mn.Y) * 0.6f);
            float steer = (float)Math.Atan(2f * wb * (-lx) / l2);
            // counter-steer: if the car slides, point the wheels where it is going
            float vlat = Vector3.Dot(vel, right), beta = Math.Abs(v) > 4f ? (float)Math.Atan2(-vlat, Math.Abs(v)) : 0f;
            steer += beta * 0.9f;
            steer = Math.Max(-0.62f, Math.Min(0.62f, steer));
            // speed: the profile a little ahead (the braking point is already in it)
            float vt = vMax[Math.Min(n - 1, idx + 2)];
            for (int i = idx + 2; i < Math.Min(n, idx + 6); i++) vt = Math.Min(vt, vMax[i]);
            if (Math.Abs(off) > 1f) vt *= 0.97f;
            float err = vt - v, thr, brk;
            if (blocked) { thr = 0f; brk = 0.5f; }
            else if (err > 1.5f) { thr = 1f; brk = 0f; }
            else if (err > -0.6f) { thr = Math.Max(0f, Math.Min(1f, 0.35f + err * 0.4f)); brk = 0f; }
            else { thr = 0f; brk = Math.Max(0.15f, Math.Min(1f, -err / 4f)); }
            if (Math.Abs(beta) > 0.25f) thr *= 0.5f;                       // big slide: ease off
            if (now < reverseUntil) { Physics.SimWorld.Drive(car, 1, 0.8f, 0f, 0f); Physics.SimWorld.Steer(car, -steer); return; }
            Physics.SimWorld.Drive(car, 3, thr, brk, 0f);
            Physics.SimWorld.Steer(car, steer);
        }
    }
}
