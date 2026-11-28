using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization.Json;
using GTA.Math;
using MidnightClub.Core;

namespace MidnightClub.Racing
{
    /// <summary>The open-world event calendar: ~420 events of every kind spread over the whole map (street sprints,
    /// circuits, runs, eliminations, time trials, bike races, hot pursuits, drift, drag, gymkhana, trail, rally, hill
    /// climb, cross country). Generated once from the road graph on a low-priority worker thread with a fixed seed,
    /// named on the main thread (zone names) and cached in data\events.json, so every later start loads them instantly
    /// and the calendar never changes under the player. Each event has a host, a crew and a story line for the lobby.</summary>
    public static class EventGen
    {
        public const int Version = 3;
        private static readonly object gate = new object();
        private static List<RaceDefinition> ready; private static volatile bool pending, running; private static bool fromFile;

        public sealed class CrewDef { public string Id, Name, Leader, Turf; public Vector3 Home; }
        /// <summary>The city's crews: they host the filler events and each runs a career race line (RaceLines).</summary>
        public static readonly CrewDef[] Crews =
        {
            new CrewDef { Id = "southside", Name = "Southside Kings",     Leader = "Dee 'Blackout' Ramos",    Turf = "Strawberry & Davis",   Home = new Vector3(110f, -1650f, 29f) },
            new CrewDef { Id = "vinewood",  Name = "Vinewood Velvet",     Leader = "Lexi Cruz",               Turf = "Vinewood & Downtown",  Home = new Vector3(300f, 200f, 104f) },
            new CrewDef { Id = "dust",      Name = "Dust Devils",         Leader = "Ruben Ibarra",            Turf = "Sandy Shores",         Home = new Vector3(1700f, 3600f, 35f) },
            new CrewDef { Id = "smoke",     Name = "Smoke Theory",        Leader = "Kenji Mori",              Turf = "Little Seoul & port",  Home = new Vector3(-700f, -1000f, 20f) },
            new CrewDef { Id = "quarter",   Name = "Quarter Mile Saints", Leader = "Tasha Okafor",            Turf = "LSIA & La Mesa",       Home = new Vector3(-1000f, -2600f, 14f) },
            new CrewDef { Id = "syndicate", Name = "Del Perro Syndicate", Leader = "Marco 'Torque' Bellini",  Turf = "Del Perro & Rockford", Home = new Vector3(-1500f, -400f, 40f) },
            new CrewDef { Id = "northern",  Name = "Northern Lights",     Leader = "Grayson Pike",            Turf = "Paleto & Chiliad",     Home = new Vector3(-200f, 6300f, 31f) },
            new CrewDef { Id = "static",    Name = "Static Collective",   Leader = "Andre 'Static' Duval",    Turf = "Mirror Park & east",   Home = new Vector3(1100f, -600f, 57f) },
        };
        private static readonly string[] Members = { "Nikki Sato", "Vance Holloway", "Ivy Chen", "Sofia Marquez", "Dmitri Volkov", "Jules Baptiste", "Rico Santana", "Harper Quinn", "Mila Park", "Theo Brandt", "Carmen Vega", "Omar Haddad", "Yuki Tanaka", "Luca Ferri", "Bree Holt", "Jonah Reyes" };

        public static CrewDef CrewNear(Vector3 p) { return Crews.OrderBy(c => c.Home.DistanceTo2D(p)).First(); }
        public static CrewDef Crew(string id) { return Crews.FirstOrDefault(c => c.Id == id); }

        // ------------------------------------------------------------------ load / generate
        public static void Load(RaceManager races)
        {
            if (ready != null && !pending) { lock (gate) foreach (var r in ready) races.AddCustomQuiet(r); RaceLines.Build(races, ready); races.EventsChanged(); return; }
            var file = Path.Combine(races.DataDir, "events.json");
            try
            {
                if (File.Exists(file))
                {
                    RaceLibraryFile lib; using (var fs = File.OpenRead(file)) lib = (RaceLibraryFile)Ser.ReadObject(fs);
                    if (lib != null && lib.Version == Version && lib.Races.Count > 100) { lock (gate) { ready = lib.Races; fromFile = true; pending = true; } return; }
                }
            }
            catch (Exception ex) { Log.Error("events.json unreadable, regenerating", ex); }
            if (running) return; running = true;
            System.Threading.ThreadPool.QueueUserWorkItem(_ =>
            {
                var t0 = DateTime.Now; var list = new List<RaceDefinition>();
                var th = System.Threading.Thread.CurrentThread; var pri = th.Priority;
                try { th.Priority = System.Threading.ThreadPriority.Lowest; list = Build(); }
                catch (Exception ex) { Log.Error("Event generation", ex); }
                finally { th.Priority = pri; }
                Log.Info("Event calendar generated: " + list.Count + " events in " + (int)(DateTime.Now - t0).TotalSeconds + " s");
                lock (gate) { ready = list; fromFile = false; pending = true; }
                running = false;
            });
        }

        private static readonly DataContractJsonSerializer Ser = new DataContractJsonSerializer(typeof(RaceLibraryFile), new DataContractJsonSerializerSettings { UseSimpleDictionaryFormat = true });

        /// <summary>Main thread: name fresh events (zone names), cache them, hand them to the race manager.</summary>
        public static void Drain(RaceManager races)
        {
            if (!pending) return;
            List<RaceDefinition> l; bool cached; lock (gate) { l = ready; cached = fromFile; pending = false; }
            if (l == null || l.Count == 0) return;
            if (!cached)
            {
                foreach (var r in l) { try { Name(r); } catch { } }
                try { using (var fs = File.Create(Path.Combine(races.DataDir, "events.json"))) Ser.WriteObject(fs, new RaceLibraryFile { Version = Version, Races = l }); }
                catch (Exception ex) { Log.Error("Writing events.json", ex); }
            }
            foreach (var r in l) races.AddCustomQuiet(r);
            RaceLines.Build(races, l);
            races.EventsChanged();
            Log.Info("Event calendar: " + l.Count + " events" + (cached ? " (cached)" : ""));
        }

        private static string Zone(Vector3 p) { try { var z = GTA.World.GetZoneLocalizedName(p); return string.IsNullOrEmpty(z) ? "Los Santos" : z; } catch { return "Los Santos"; } }
        private static Vector3 V(float[] a) { return new Vector3(a[0], a[1], a[2]); }

        private static void Name(RaceDefinition r)
        {
            var a = r.Start; var b = V(r.Points[r.Points.Count - 1]);
            string za = Zone(a), zb = Zone(b), from = za, to = zb;
            switch (r.Kind)
            {
                case RaceType.Sprint: r.Name = za == zb ? za + " Sprint" : za + " to " + zb; break;
                case RaceType.Circuit: r.Name = za + " Circuit"; break;
                case RaceType.HeadToHead: r.Name = za + " Run"; break;
                case RaceType.TimeTrial: r.Name = za + " Time Attack"; break;
                case RaceType.Elimination: r.Name = za + " Elimination"; break;
                case RaceType.Moto: r.Name = za + " Bike Sprint"; break;
                case RaceType.Drift: r.Name = za + " Touge"; break;
                case RaceType.Drag: r.Name = za + " Quarter Mile"; break;
                case RaceType.Gymkhana: r.Name = za + " Gymkhana"; break;
                case RaceType.Offroad: r.Name = za + " Trail Race"; break;
                case RaceType.Rally: r.Name = za + " Rally Stage"; break;
                case RaceType.HillClimb: r.Name = za + " Hill Climb"; break;
                case RaceType.CrossCountry: r.Name = za + " Cross Country"; break;
                default: r.Name = za + " " + r.Kind; break;
            }
            if (r.HotPursuit) r.Name += " (Hot Pursuit)";
            r.Blurb = Blurb(r, from, to);
        }

        private static string Blurb(RaceDefinition r, string from, string to)
        {
            var c = Crew(r.Crew); string crew = c != null ? c.Name : "the locals", h = r.Host ?? "Someone";
            int v = Math.Abs((r.Id ?? "").GetHashCode()) % 2;
            switch (r.Kind)
            {
                case RaceType.Sprint: return v == 0 ? h + " of " + crew + " runs " + from + " to " + to + " every night. First one to the line takes the money, nobody brakes for lights." : crew + " use this run to test new blood. " + h + " says you won't make it to " + to + " in front.";
                case RaceType.Circuit: return v == 0 ? h + " marked out a loop through " + from + ". Laps decide it: tyres, nerve and a clean line." : "The " + crew + " circuit. " + h + " has never lost here and wants that on record.";
                case RaceType.HeadToHead: return h + " of " + crew + " calls you out: one on one, " + from + " to " + to + ". Winner gets the bragging rights.";
                case RaceType.TimeTrial: return "No traffic rules, no rivals beside you: just " + h + "'s time on the board. " + crew + " are watching the clock.";
                case RaceType.Elimination: return "Last car every thirty seconds goes home. " + h + " runs this one for " + crew + " and likes it brutal.";
                case RaceType.Moto: return "Two wheels only. " + h + " and the " + crew + " bike riders split lanes from " + from + " to " + to + ".";
                case RaceType.Drift: return v == 0 ? h + " wants angle, smoke and proximity through " + from + ". Points, not speed." : crew + " film every run on this road. Keep it sideways and " + h + " will post it.";
                case RaceType.Drag: return "A straight, a light and " + h + " in the other lane. Launch clean, shift clean, " + crew + " settle bets here.";
                case RaceType.Gymkhana: return h + " set up the pillars. Donuts, spins and close calls: " + crew + " score the show.";
                case RaceType.Offroad: return h + " leads the " + crew + " trail run. Dust, ruts and whoever has the right tyres.";
                case RaceType.Rally: return "A closed stage on the back roads near " + from + ". Pace notes, gravel and " + h + "'s time to beat.";
                case RaceType.HillClimb: return "Up the hill near " + from + " against the clock. " + h + " says horsepower is nothing without grip.";
                case RaceType.CrossCountry: return "No roads, just markers. " + h + " of " + crew + " picks the line straight across the land.";
            }
            return h + " runs this one for " + crew + ".";
        }

        // ------------------------------------------------------------------ generation (worker thread, no natives)
        private sealed class Ctx { public Random Rnd; public List<int> Gps = new List<int>(), Minor = new List<int>(); public List<Vector3> Used = new List<Vector3>(); public int N; }

        private static List<RaceDefinition> Build()
        {
            var all = new List<RaceDefinition>();
            if (!RoadGraph.EnsureLoaded()) return all;
            var c = new Ctx { Rnd = new Random(20261129) };
            for (int i = 0; i < RoadGraph.Count; i++)
            {
                var f = RoadGraph.Flags(i);
                if ((f & (RoadGraph.NodeFlags.Water | RoadGraph.NodeFlags.Gravel | RoadGraph.NodeFlags.Junction)) != 0) continue;
                if ((f & RoadGraph.NodeFlags.Gps) != 0) { if ((f & RoadGraph.NodeFlags.Freeway) == 0) c.Gps.Add(i); }
                else c.Minor.Add(i);
            }
            Straights(c, all, 30);                                    // the rare shapes first, while the map is empty
            Touge(c, all, 35);
            Street(c, all, RaceType.Sprint, 85, 1600f, 6500f, 1);
            Street(c, all, RaceType.Circuit, 60, 1800f, 4500f, 1);
            Street(c, all, RaceType.HeadToHead, 40, 1500f, 5000f, 1);
            Street(c, all, RaceType.TimeTrial, 35, 1800f, 5500f, 1);
            Street(c, all, RaceType.Elimination, 30, 2200f, 7000f, 1);
            Street(c, all, RaceType.Moto, 25, 1200f, 5000f, 1);
            // dirt families (rally-style routing)
            foreach (int sd in new[] { 9001, 19001, 29001 }) Add(all, RallyStages.Dirt(sd, 10, 1800f, 5000f, 0.45f, 0f, "Offroad", "ev_trail" + sd + "_", 5, 2600, 110));
            foreach (int sd in new[] { 9002, 19002, 29002 }) Add(all, RallyStages.Dirt(sd, 8, 2200f, 6500f, 0.5f, 0f, "Rally", "ev_rally" + sd + "_", 0, 2200, 90));
            foreach (int sd in new[] { 9003, 19003 }) Add(all, RallyStages.Dirt(sd, 10, 1500f, 4000f, 0.3f, 80f, "HillClimb", "ev_hill" + sd + "_", 0, 2600, 110));
            foreach (int sd in new[] { 9004, 19004 }) Add(all, RallyStages.Cross(sd, 8, "ev_xc" + sd + "_"));
            // tiers, rewards, hosts, crews
            var rnd = new Random(77);
            foreach (var r in all)
            {
                int tier = Tier(rnd); r.Tier = tier;
                long[] rep = { 0, 0, 500, 1500, 3500, 7000 };
                r.RequiredRep = rep[tier];
                float km = Km(r);
                double mult = 1 + 0.35 * (tier - 1);
                double perKm = r.Kind == RaceType.Drag ? 0 : r.Kind == RaceType.Elimination ? 1200 : r.HasOpponents ? 1000 : 750;
                long cash = r.Kind == RaceType.Drag || r.Kind == RaceType.Gymkhana ? (long)(3000 * mult) : (long)Math.Max(1800, km * perKm * mult);
                if (r.Laps > 1) cash = (long)(cash * (1 + 0.6 * (r.Laps - 1)));
                r.CashReward = Round(Math.Min(30000, cash)); r.RepReward = Math.Max(60, (long)(Math.Max(1.2f, km) * 45 * (1 + 0.3 * (tier - 1))));
                r.EntryFee = r.HasOpponents ? Round(r.CashReward / 12) : 0;
                r.NightOnly = r.Kind != RaceType.Rally && r.Kind != RaceType.HillClimb && rnd.Next(100) < 14;
                if ((r.Kind == RaceType.Sprint || r.Kind == RaceType.Circuit) && tier >= 2 && rnd.Next(100) < 14) r.HotPursuit = true;
                var crew = CrewNear(r.Start); r.Crew = crew.Id;
                r.Host = rnd.Next(100) < 15 ? crew.Leader : Members[rnd.Next(Members.Length)];
            }
            return all;
        }

        private static void Add(List<RaceDefinition> all, List<RaceDefinition> l) { foreach (var r in l) { r.Id = r.Id.StartsWith("ev_") ? r.Id : "ev_" + r.Id; all.Add(r); } }
        private static long Round(long v) { return v < 1000 ? v / 50 * 50 : v / 250 * 250; }
        private static int Tier(Random r) { int x = r.Next(100); return x < 25 ? 1 : x < 50 ? 2 : x < 72 ? 3 : x < 88 ? 4 : 5; }
        private static float Km(RaceDefinition r) { float d = 0; for (int i = 1; i < r.Points.Count; i++) d += V(r.Points[i]).DistanceTo(V(r.Points[i - 1])); if (r.Lapped) d += V(r.Points[r.Points.Count - 1]).DistanceTo(r.Start); return d * 1.25f / 1000f * Math.Max(1, r.Laps); }
        private static float Len(List<Vector3> rt) { float d = 0; for (int i = 1; i < rt.Count; i++) d += rt[i].DistanceTo(rt[i - 1]); return d; }
        private static float Heading(List<Vector3> rt) { int k = Math.Min(3, rt.Count - 1); var d = rt[k] - rt[0]; return (float)(Math.Atan2(-d.X, d.Y) * 180.0 / Math.PI); }
        private static bool Free(Ctx c, Vector3 p, float min) { foreach (var u in c.Used) if (u.DistanceTo2D(p) < min) return false; return true; }

        private static string Prefix(RaceType t)
        {
            switch (t) { case RaceType.Sprint: return "ev_sp_"; case RaceType.Circuit: return "ev_ci_"; case RaceType.HeadToHead: return "ev_run_"; case RaceType.TimeTrial: return "ev_tt_"; case RaceType.Elimination: return "ev_el_"; case RaceType.Moto: return "ev_moto_"; }
            return "ev_x_";
        }

        /// <summary>Road events between GPS road nodes: route on the graph, sensible detour ratio, length in range.</summary>
        private static void Street(Ctx c, List<RaceDefinition> all, RaceType type, int count, float minLen, float maxLen, int seedShift)
        {
            int made = 0;
            for (int attempt = 0; attempt < count * 120 && made < count; attempt++)
            {
                int a = c.Gps[c.Rnd.Next(c.Gps.Count)]; var pa = RoadGraph.Pos(a);
                if (!Free(c, pa, 230f)) continue;
                var pts = new List<Vector3> { pa };
                if (type == RaceType.Circuit)
                {
                    double ang = c.Rnd.NextDouble() * Math.PI * 2; float side = minLen / 3.2f + (float)c.Rnd.NextDouble() * (maxLen - minLen) / 3.2f;
                    for (int k = 1; k <= 2; k++)
                    {
                        double aa = ang + k * (Math.PI * 2 / 3) * (0.85 + 0.3 * c.Rnd.NextDouble());
                        int v = RoadGraph.Nearest(pa + new Vector3((float)Math.Cos(aa) * side, (float)Math.Sin(aa) * side, 0f), 120f);
                        if (v < 0 || (RoadGraph.Flags(v) & RoadGraph.NodeFlags.Gps) == 0 || (RoadGraph.Flags(v) & RoadGraph.NodeFlags.Water) != 0) { pts = null; break; }
                        pts.Add(RoadGraph.Pos(v));
                    }
                    if (pts == null) continue;
                }
                else
                {
                    double ang = c.Rnd.NextDouble() * Math.PI * 2; float dist = (minLen + (float)c.Rnd.NextDouble() * (maxLen - minLen)) / 1.3f;
                    int b = RoadGraph.Nearest(pa + new Vector3((float)Math.Cos(ang) * dist, (float)Math.Sin(ang) * dist, 0f), 150f);
                    if (b < 0 || (RoadGraph.Flags(b) & RoadGraph.NodeFlags.Gps) == 0 || (RoadGraph.Flags(b) & RoadGraph.NodeFlags.Water) != 0) continue;
                    pts.Add(RoadGraph.Pos(b));
                }
                // route every leg (circuits close the loop)
                var legs = new List<Vector3>(pts); if (type == RaceType.Circuit) legs.Add(pa);
                List<Vector3> full = new List<Vector3>(); bool ok = true; float straight = 0f;
                for (int k = 0; k + 1 < legs.Count && ok; k++)
                {
                    var rt = RoadGraph.Route(legs[k], legs[k + 1]);
                    if (rt == null || rt.Count < 4) { ok = false; break; }
                    straight += legs[k].DistanceTo2D(legs[k + 1]);
                    full.AddRange(rt);
                }
                if (!ok) continue;
                float len = Len(full);
                if (len < minLen || len > maxLen || len > straight * 2.1f) continue;
                if (full.Any(p => Math.Abs(p.Z - pa.Z) > 400f)) continue;
                var r = new RaceDefinition { Id = Prefix(type) + made, Type = type.ToString(), Name = type.ToString() };
                r.Points.Add(new[] { pa.X, pa.Y, pa.Z, Heading(full) });
                for (int k = 1; k < pts.Count; k++) r.Points.Add(new[] { pts[k].X, pts[k].Y, pts[k].Z, 0f });
                switch (type)
                {
                    case RaceType.Circuit: r.Laps = len < 2600f ? 3 : 2; r.Opponents = 3 + c.Rnd.Next(5); break;
                    case RaceType.HeadToHead: r.Opponents = 1; break;
                    case RaceType.TimeTrial: r.Opponents = 0; break;
                    case RaceType.Elimination: r.Opponents = 5 + c.Rnd.Next(3); break;
                    case RaceType.Moto: r.Opponents = 3 + c.Rnd.Next(3); break;
                    default: r.Opponents = 3 + c.Rnd.Next(5); break;
                }
                all.Add(r); c.Used.Add(pa); made++;
            }
        }

        /// <summary>Drift: short twisty minor roads (lots of turning per km).</summary>
        private static void Touge(Ctx c, List<RaceDefinition> all, int count)
        {
            int made = 0; var pool = c.Minor.Count > 1000 ? c.Minor : c.Gps;
            for (int attempt = 0; attempt < count * 200 && made < count; attempt++)
            {
                int a = pool[c.Rnd.Next(pool.Count)]; var pa = RoadGraph.Pos(a);
                if (!Free(c, pa, 300f)) continue;
                double ang = c.Rnd.NextDouble() * Math.PI * 2; float dist = 500f + (float)c.Rnd.NextDouble() * 700f;
                int b = RoadGraph.Nearest(pa + new Vector3((float)Math.Cos(ang) * dist, (float)Math.Sin(ang) * dist, 0f), 150f);
                if (b < 0 || (RoadGraph.Flags(b) & (RoadGraph.NodeFlags.Water | RoadGraph.NodeFlags.Freeway)) != 0) continue;
                var rt = RoadGraph.Route(pa, RoadGraph.Pos(b)); if (rt == null || rt.Count < 8) continue;
                float len = Len(rt); if (len < 700f || len > 2200f) continue;
                float turn = 0f;
                for (int i = 2; i < rt.Count; i++)
                {
                    var d1 = rt[i - 1] - rt[i - 2]; var d2 = rt[i] - rt[i - 1];
                    if (d1.Length() < 1f || d2.Length() < 1f) continue;
                    double a1 = Math.Atan2(d1.Y, d1.X), a2 = Math.Atan2(d2.Y, d2.X), dd = a2 - a1;
                    while (dd > Math.PI) dd -= 2 * Math.PI; while (dd < -Math.PI) dd += 2 * Math.PI;
                    turn += (float)Math.Abs(dd);
                }
                float degPerKm = turn * 57.3f / (len / 1000f); if (degPerKm < 340f) continue;
                var pb = RoadGraph.Pos(b);
                var r = new RaceDefinition { Id = "ev_drift_" + made, Type = "Drift", Name = "Drift", Opponents = 0 };
                r.Points.Add(new[] { pa.X, pa.Y, pa.Z, Heading(rt) }); r.Points.Add(new[] { pb.X, pb.Y, pb.Z, 0f });
                all.Add(r); c.Used.Add(pa); made++;
            }
        }

        /// <summary>Dead-straight 400-600 m stretches: drag races and gymkhana arenas.</summary>
        private static void Straights(Ctx c, List<RaceDefinition> all, int count)
        {
            int made = 0;
            for (int attempt = 0; attempt < 60000 && made < count; attempt++)
            {
                int a = c.Rnd.Next(RoadGraph.Count); var f = RoadGraph.Flags(a);
                if ((f & (RoadGraph.NodeFlags.Gravel | RoadGraph.NodeFlags.Water | RoadGraph.NodeFlags.Junction)) != 0) continue;
                var pa = RoadGraph.Pos(a); if (!Free(c, pa, 500f)) continue;
                // aim along the road: direction to a node ~30 m away
                double ang0 = c.Rnd.NextDouble() * Math.PI * 2;
                int nb = RoadGraph.Nearest(pa + new Vector3((float)Math.Cos(ang0) * 30f, (float)Math.Sin(ang0) * 30f, 0f), 30f);
                if (nb < 0 || nb == a) continue;
                var nd = RoadGraph.Pos(nb) - pa; if (nd.Length() < 8f) continue;
                double ang = Math.Atan2(nd.Y, nd.X); float L0 = 420f + (float)c.Rnd.NextDouble() * 180f;
                int b = RoadGraph.Nearest(pa + new Vector3((float)Math.Cos(ang) * L0, (float)Math.Sin(ang) * L0, 0f), 40f); if (b < 0) continue;
                var pb = RoadGraph.Pos(b); if (Math.Abs(pb.Z - pa.Z) > 16f) continue;
                var rt = RoadGraph.Route(pa, pb); if (rt == null || rt.Count < 3) continue;
                var dir = pb - pa; dir.Z = 0; float L = dir.Length(); if (L < 380f) continue; dir.Normalize();
                bool straight = true;
                foreach (var p in rt) { var v = p - pa; v.Z = 0; float along = Vector3.Dot(v, dir); if ((v - dir * along).Length() > 5.5f) { straight = false; break; } }
                if (!straight || Len(rt) > L * 1.05f) continue;
                float h = (float)(Math.Atan2(-dir.X, dir.Y) * 180.0 / Math.PI);
                bool gym = made % 3 == 2;
                var r = new RaceDefinition { Id = (gym ? "ev_gym_" : "ev_drag_") + made, Type = gym ? "Gymkhana" : "Drag", Name = gym ? "Gymkhana" : "Drag", Opponents = gym ? 0 : 1 };
                if (gym) r.TargetScore = 14000 + 2000 * c.Rnd.Next(8);
                r.Points.Add(new[] { pa.X, pa.Y, pa.Z, h }); r.Points.Add(new[] { pb.X, pb.Y, pb.Z, 0f });
                all.Add(r); c.Used.Add(pa); made++;
            }
        }
    }
}
