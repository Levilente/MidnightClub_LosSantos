using System;
using System.Linq;
using System.Collections.Generic;
using System.Drawing;
using GTA;
using GTA.Math;
using GTA.Native;
using GTA.UI;

namespace MidnightClub.UI
{
    /// <summary>Car-game minimap: no health / armour / ability bars, a clean frame, and the road name with a compass
    /// heading above it (Forza style). The game's own street / area names are hidden by the HUD.</summary>
    public static class Minimap
    {
        private static Scaleform mm; private static int setupAt = -100000;
        private static string street = ""; private static int streetAt;
        private static int refreshFrames, refreshDelay;

        /// <summary>After the GTA Online map is loaded the radar keeps its old (empty) tiles until the big map is opened
        /// once: briefly switches the expanded radar on and off (and lifts the fog of war) so the tiles are rebuilt.</summary>
        public static void Refresh(int delayFrames = 30) { refreshDelay = delayFrames; refreshFrames = 12; }
        /// <summary>Every frame in the mode (also when the HUD isn't drawn).</summary>
        public static void Tick() { try { RefreshTick(); } catch { } }
        private static void RefreshTick()
        {
            if (refreshFrames <= 0) return;
            if (refreshFrames == 12 && (Function.Call<bool>(Hash.IS_RADAR_HIDDEN) || Screen.IsFadedOut || Screen.IsFadingIn)) return;   // wait until the radar is really on screen (garage, fades)
            if (refreshDelay > 0) { refreshDelay--; return; }
            if (refreshFrames == 12)
            {
                Function.Call(Hash.SET_MINIMAP_IN_PROLOGUE, false);
                Function.Call(Hash.SET_USE_ISLAND_MAP, false);
                Function.Call(Hash.SET_MINIMAP_HIDE_FOW, true);
                Function.Call(Hash.SET_RADAR_ZOOM, 0);
            }
            Function.Call(Hash.SET_BIGMAP_ACTIVE, refreshFrames > 1, false);
            refreshFrames--;
        }

        /// <summary>Minimap rectangle in screen fractions (from the safe zone and aspect ratio, like the game lays it out).</summary>
        public static void Rect(out float x, out float y, out float w, out float h)
        {
            float sz = Function.Call<float>(Hash.GET_SAFE_ZONE_SIZE);
            float margin = 0.5f * Math.Abs(sz - 1f);
            // the game draws the radar on the real screen: compute it there, then express it on the UI canvas
            float pw = 1f / (4f * Ds.PhysAspect), ph = 1f / 5.674f, px = margin, py = 1f - margin - ph;
            x = Ds.UX(px); y = Ds.UY(py); w = Ds.UW(pw); h = ph / Ds.MS;
        }

        // ------------------------------------------------------------------ Midnight Club radar
        // Our own round radar (Forza style), drawn from the road graph: turns with OUR camera (snap look included), rides on
        // its own G-force spring, zooms out with speed, shows the mod's blips and the GPS route (A* on the road graph).
        private static float camYawS, zoomS = 180f;
        private static readonly List<Racing.RoadGraph.Poly> near = new List<Racing.RoadGraph.Poly>(); private static readonly HashSet<int> seen = new HashSet<int>();
        private static System.Collections.Generic.List<Vector3> route; private static Vector3 routeTo; private static int routeAt; private static volatile bool routeBusy;
        private sealed class RB { public Vector3 P; public Color C; public string Icon; public bool Pin, Police, Route, Ok; public float Size; }
        private static readonly Dictionary<int, RB> own = new Dictionary<int, RB>(); private static readonly List<RB> vis = new List<RB>(); private static List<int> ownKeys = new List<int>(); private static int ownCursor, ownListAt;
        private static System.Collections.Generic.List<RB> blips = new System.Collections.Generic.List<RB>(); private static int blipsAt;
        private static Vector3 gpsTarget; private static bool gpsOn;

        /// <summary>Top of the radar block (street chip) on the UI canvas and when it was last drawn: notifications stack above it.</summary>
        public static float TopY = 0.745f; public static int DrawnAt = -100000;
        public static void Draw()
        {
            try
            {
                if (mm == null) mm = Scaleform.RequestMovie("minimap");
                if (mm != null && mm.IsLoaded && Game.GameTime - setupAt > 1000)
                {
                    setupAt = Game.GameTime;
                    mm.CallFunction("SETUP_HEALTH_ARMOUR", 3);      // golf layout: hides health, armour and ability bars
                }
                GTA.UI.Hud.HideComponentThisFrame(GTA.UI.HudComponent.StreetName);
                GTA.UI.Hud.HideComponentThisFrame(GTA.UI.HudComponent.AreaName);
                var camRot = Function.Call<Vector3>(Hash.GET_FINAL_RENDERED_CAM_ROT, 2);
                bool own = Core.Config.Current == null || Core.Config.Current.OwnRadar;
                if (!own)
                {   // the game's radar, turned with our camera instead of the gameplay camera
                    Function.Call(Hash.LOCK_MINIMAP_ANGLE, (int)(((camRot.Z % 360f) + 360f) % 360f));
                    if (Function.Call<bool>(Hash.IS_RADAR_HIDDEN)) return;
                }
                else Function.Call(Hash.DISPLAY_RADAR, false);
                float x, y, w, h; Rect(out x, out y, out w, out h);
                var ped = Game.Player.Character;
                if (own) DrawRadar(x + w / 2f + HudG.X(2), y + h / 2f + HudG.Y(2), h * 0.56f * HudG.Zoom, camRot.Z, ped);
                // road name + heading
                if (Game.GameTime - streetAt > 500)
                {
                    streetAt = Game.GameTime;
                    var p = ped.Position;
                    var hash = new OutputArgument(); var cross = new OutputArgument();
                    Function.Call(Hash.GET_STREET_NAME_AT_COORD, p.X, p.Y, p.Z, hash, cross);
                    street = Function.Call<string>(Hash.GET_STREET_NAME_FROM_HASH_KEY, hash.GetResult<int>()) ?? "";
                }
                float hd = ped.IsInVehicle() ? ped.CurrentVehicle.Heading : ped.Heading;
                string[] dirs = { "N", "NW", "W", "SW", "S", "SE", "E", "NE" };
                string dir = dirs[(int)Math.Round(((hd % 360f) + 360f) % 360f / 45f) % 8];
                x += HudG.X(2);
                float ph = Th.Px(34f), ty = (own ? y + h / 2f - h * 0.56f : y) - ph - Th.Px(8f) + HudG.Y(2);
                float dw = Ds.Width(dir, 0.34f, Ds.Display);
                string st = string.IsNullOrEmpty(street) ? "" : Ds.Fit(street.ToUpperInvariant(), 0.28f, w - dw - Ds.Px(Th.Px(60f)), Ds.Display);
                float pw = Ds.Px(Th.Px(12f)) + Ds.Px(Th.Px(30f)) + Ds.Px(Th.Px(10f)) + Ds.Width(st, 0.28f, Ds.Display) + Ds.Px(Th.Px(16f));
                TopY = ty; DrawnAt = Game.GameTime;
                Kit.Glass(x, ty, Math.Min(w, pw), ph, ph * 1080f / 2f, 0.92f);
                float bcx = x + Ds.Px(Th.Px(6f)) + Ds.Px(Th.Px(15f)), cy = ty + ph / 2f;
                Kit.Pill(bcx - Ds.Px(Th.Px(15f)), cy - Th.Px(13f), Ds.Px(Th.Px(30f)), Th.Px(26f), Th.Accent);
                Ds.TM(dir, bcx, cy, 0.3f, Color.White, Ds.Display, GTA.UI.Alignment.Center);
                if (st.Length > 0) Ds.TM(st, bcx + Ds.Px(Th.Px(25f)), cy, 0.28f, Th.Text, Ds.Display);
            }
            catch { }
        }

        /// <summary>Puts the game's radar back (leaving Midnight Club / own radar switched off).</summary>
        public static void Restore() { try { Function.Call(Hash.DISPLAY_RADAR, true); Function.Call(Hash.UNLOCK_MINIMAP_ANGLE); } catch { } }

        private static void DrawRadar(float cx, float cy, float rH, float camYaw, Ped ped)
        {
            if (!Racing.RoadGraph.EnsureLoaded()) return;
            float dt = Math.Min(0.1f, Game.LastFrameTime);
            camYawS = camYaw;                                            // the rendered camera is already smooth
            var car = ped.CurrentVehicle; float spd = car != null ? car.Speed : ped.Velocity.Length();
            zoomS += (Math.Max(160f, Math.Min(380f, 160f + spd * 3.2f)) - zoomS) * Math.Min(1f, dt * 1.5f);
            var me = ped.Position;
            // physical screen: the canvas centre -> real screen, radius in real height
            float pcx = Ds.MX(cx), pcy = Ds.MY(cy), pr = Ds.MH(rH), asp = GTA.UI.Screen.AspectRatio;
            float rPx = pr * 720f, sw = 720f * asp;
            Textures.DrawRotPhys("mm_disc", pcx, pcy, rPx * 2.08f, rPx * 2.08f, 0f, Color.White);
            double hr = camYawS * Math.PI / 180.0; float ch = (float)Math.Cos(hr), shh = (float)Math.Sin(hr), scale = zoomS;
            Func<float, float, PointF> map = (wx, wy) =>
            {
                float dx = wx - me.X, dy = wy - me.Y;
                float lx = dx * ch + dy * shh, ly = -dx * shh + dy * ch;
                return new PointF(lx / scale * rPx, -ly / scale * rPx);   // pixels from the centre (720p units), y down
            };
            Action<PointF, PointF, float, Color> seg = (a, b, wpx, col) =>
            {
                float R = rPx * 0.97f;
                if (!ClipCircle(ref a, ref b, R)) return;
                float dx = b.X - a.X, dy = b.Y - a.Y, len = (float)Math.Sqrt(dx * dx + dy * dy); if (len < 0.3f) return;
                float mxp = (a.X + b.X) / 2f, myp = (a.Y + b.Y) / 2f;
                // soft-edged line texture: anti-aliased road edges; 1.6x taller texture than the road (its edges fade)
                Textures.DrawRotPhys("mm_line", pcx + mxp / sw, pcy + myp / 720f, len + wpx * 0.35f, wpx * 1.35f, (float)(Math.Atan2(dy, dx) * 180.0 / Math.PI), col);
            };
            // roads: whole streets as continuous polylines, drawn at their real width (so the two carriageways of a
            // freeway read as one road), a dark casing under a light fill, round joints, bridges and tunnels dimmed
            Racing.RoadGraph.BuildPolysAsync();
            if (Racing.RoadGraph.PolysReady)
            {
                Racing.RoadGraph.PolysNear(me, scale * 1.05f, near, seen);
                float pxPerM = rPx / scale;
                foreach (var pl in near)
                {
                    float wm = pl.Cls == 2 ? 20f : pl.Cls == 1 ? 12f : pl.Cls == 3 ? 6f : 8.5f;
                    float wpx = Math.Max(pl.Cls == 2 ? 2.6f : 1.7f, wm * pxPerM);
                    bool other = Math.Abs(pl.Z - me.Z) > 12f;
                    Color col = pl.Cls == 2 ? Color.FromArgb(other ? 90 : 255, 232, 226, 214) : pl.Cls == 3 ? Color.FromArgb(other ? 70 : 220, 176, 150, 118)
                              : pl.Cls == 1 ? Color.FromArgb(other ? 80 : 245, 200, 202, 214) : Color.FromArgb(other ? 70 : 230, 158, 160, 174);
                    // screen-space decimation: points closer than ~3 px to the last kept one are skipped unless the road turns
                    PointF prev = map(pl.X[0], pl.Y[0]), last = prev; float lastAng = float.NaN;
                    for (int i = 1; i < pl.X.Length; i++)
                    {
                        var cur = map(pl.X[i], pl.Y[i]);
                        float dx = cur.X - prev.X, dy = cur.Y - prev.Y, d2 = dx * dx + dy * dy;
                        bool end = i == pl.X.Length - 1;
                        if (!end && d2 < 16f) continue;
                        float ang = (float)Math.Atan2(dy, dx);
                        if (!end && !float.IsNaN(lastAng) && d2 < 144f && Math.Abs(Delta(ang, lastAng)) < 0.08f) continue;
                        seg(prev, cur, wpx, col);
                        if (!end && wpx > 2.4f && !float.IsNaN(lastAng) && Math.Abs(Delta(ang, lastAng)) > 0.35f && prev.X * prev.X + prev.Y * prev.Y < rPx * rPx * 0.9f)
                            Textures.DrawRotPhys("mm_cap", pcx + prev.X / sw, pcy + prev.Y / 720f, wpx * 1.3f, wpx * 1.3f, 0f, col);   // round joint on a real corner
                        lastAng = ang; prev = cur;
                    }
                }
            }
            // GPS route
            UpdateRoute(me);
            var rt = route;
            if (gpsOn && rt != null && rt.Count > 1)
                for (int i = 1; i < rt.Count; i++)
                {
                    var p0 = rt[i - 1]; var p1 = rt[i];
                    if ((p0 - me).Length() > scale * 1.3f && (p1 - me).Length() > scale * 1.3f) continue;
                    seg(map(p0.X, p0.Y), map(p1.X, p1.Y), Math.Max(2.4f, 4f * (220f / scale)), Color.FromArgb(235, 168, 85, 247));
                }
            // blips (the mod's), clamped to the rim when far
            if (Game.GameTime - blipsAt > 500) { blipsAt = Game.GameTime; CollectBlips(); }
            RefreshOwn(140);
            // nearest first: only blips inside the radar (plus the GPS target and police on the rim), at most 48
            vis.Clear();
            float reach = scale * 1.02f;
            foreach (var bl in blips) vis.Add(bl);
            foreach (var bl in own.Values) if (bl.Ok && Math.Abs(bl.P.X - me.X) < reach && Math.Abs(bl.P.Y - me.Y) < reach) vis.Add(bl);
            if (vis.Count > 48) { vis.Sort((a, c) => (a.P - me).LengthSquared().CompareTo((c.P - me).LengthSquared())); vis.RemoveRange(48, vis.Count - 48); }
            vis.Sort((a, c) => (a.Pin ? 2 : a.Icon == null ? 0 : 1).CompareTo(c.Pin ? 2 : c.Icon == null ? 0 : 1));   // icons over dots, the GPS pin on top
            foreach (var bl in vis)
            {
                var p = map(bl.P.X, bl.P.Y); float d = (float)Math.Sqrt(p.X * p.X + p.Y * p.Y), lim = rPx * 0.88f;
                bool edge = d > lim;
                if (edge && !(bl.Pin || bl.Police || bl.Route)) continue;
                if (edge) { p = new PointF(p.X / d * lim, p.Y / d * lim); }
                float bx = pcx + p.X / sw, by = pcy + p.Y / 720f, s = bl.Size * (edge ? 0.8f : 1f);
                if (bl.Pin) { Textures.DrawRotPhys("mm_pin", bx, by - s * 0.45f / 720f, s * 1.25f, s * 1.25f, 0f, bl.C); continue; }
                Color c = bl.C;
                if (bl.Police) c = (Game.GameTime / 250) % 2 == 0 ? Color.FromArgb(255, 248, 72, 94) : Color.FromArgb(255, 56, 120, 248);
                Textures.DrawRotPhys("mm_dot", bx, by, s + 3f, s + 3f, 0f, Color.FromArgb(220, 8, 8, 14));          // dark rim
                Textures.DrawRotPhys("mm_dot", bx, by, s, s, 0f, edge ? Color.FromArgb(200, c.R, c.G, c.B) : c);
                if (bl.Icon != null) Textures.DrawRotPhys(bl.Icon, bx, by, s * 0.62f, s * 0.62f, 0f, Color.FromArgb(255, 14, 14, 20));
            }
            // you: the arrow points where the car points, relative to the camera
            float carH = car != null ? car.Heading : ped.Heading, rel = camYawS - carH;
            Textures.DrawRotPhys("mm_arrow", pcx, pcy, 15f, 15f, rel, Color.FromArgb(255, 255, 255, 255));
            // north: a badge riding the rim
            var n = map(me.X, me.Y + 10000f); float nd = (float)Math.Sqrt(n.X * n.X + n.Y * n.Y);
            if (nd > 1f)
            {
                n = new PointF(n.X / nd * rPx * 0.98f, n.Y / nd * rPx * 0.98f);
                float nx = pcx + n.X / sw, ny = pcy + n.Y / 720f;
                Textures.DrawRotPhys("mm_north", nx, ny, 13f, 13f, 0f, Color.White);   // black badge, white N baked in (sprites draw over native text)
            }
        }

        /// <summary>Map waypoint and police units (cheap, every 0.5 s). GPS: the waypoint, else a route blip of the mod.</summary>
        private static void CollectBlips()
        {
            var l = new List<RB>();
            bool gps = false; Vector3 tgt = gpsTarget;
            try
            {
                int wp = Function.Call<int>(Hash.GET_FIRST_BLIP_INFO_ID, (int)BlipSprite.Waypoint);
                if (Function.Call<bool>(Hash.DOES_BLIP_EXIST, wp))
                {
                    var pos = Function.Call<Vector3>(Hash.GET_BLIP_INFO_ID_COORD, wp);
                    tgt = pos; gps = true; l.Add(new RB { P = pos, C = Color.FromArgb(255, 168, 85, 247), Pin = true, Size = 16f, Ok = true });   // same purple as the route
                }
            }
            catch { }
            try
            {
                foreach (var b in World.GetAllBlips(BlipSprite.PoliceCar, BlipSprite.PoliceOfficer, BlipSprite.PoliceHelicopterAnimated))
                    try { if (b.Exists() && b.Alpha >= 30) l.Add(new RB { P = b.Position, Police = true, Size = 12f, C = Color.White, Ok = true }); } catch { }
            }
            catch { }
            if (!gps) foreach (var bl in own.Values) if (bl.Ok && bl.Route) { tgt = bl.P; gps = true; break; }
            gpsTarget = tgt; gpsOn = gps;
            blips = l;
            if (!loggedBlips && own.Count > 0) { loggedBlips = true; Core.Log.Info("Radar blips: " + own.Count + " own, " + own.Values.Count(b => b.Ok) + " shown-able, gps " + gps); }
        }
        private static bool loggedBlips;

        /// <summary>The mod's own blips (from BlipRegistry, no world scan), refreshed a slice per frame so a city full of
        /// race blips costs a few natives a frame instead of thousands at once. Area / radius markers are not drawn.
        /// (The blip display-type read is wrong on Enhanced and reported every blip as hidden: only alpha is used.)</summary>
        private static void RefreshOwn(int perFrame)
        {
            if (Game.GameTime - ownListAt > 2000 || ownKeys.Count == 0)
            {
                ownListAt = Game.GameTime;
                ownKeys = BlipRegistry.OurHandles();
                var keep = new HashSet<int>(ownKeys);
                foreach (var k in own.Keys.Where(k => !keep.Contains(k)).ToList()) own.Remove(k);
                if (ownCursor >= ownKeys.Count) ownCursor = 0;
            }
            for (int n = 0; n < perFrame && ownKeys.Count > 0; n++)
            {
                if (ownCursor >= ownKeys.Count) ownCursor = 0;
                int h = ownKeys[ownCursor++];
                RB rb; if (!own.TryGetValue(h, out rb)) own[h] = rb = new RB();
                try
                {
                    if (!Function.Call<bool>(Hash.DOES_BLIP_EXIST, h)) { rb.Ok = false; continue; }
                    var b = new Blip(h); int sp = Function.Call<int>(Hash.GET_BLIP_SPRITE, h);
                    int alpha = Function.Call<int>(Hash.GET_BLIP_ALPHA, h);
                    bool area = sp == 4 || sp == 5 || sp == 9 || sp == 10;
                    rb.Ok = !area && alpha >= 30 && sp != (int)BlipSprite.Player && sp != (int)BlipSprite.North && sp != (int)BlipSprite.Waypoint;
                    if (!rb.Ok) continue;
                    rb.P = Function.Call<Vector3>(Hash.GET_BLIP_INFO_ID_COORD, h);
                    rb.Icon = IconOf((BlipSprite)sp); rb.Size = rb.Icon == null ? 9f : 15f;
                    rb.C = BlipColour((BlipColor)Function.Call<int>(Hash.GET_BLIP_COLOUR, h));
                    rb.Route = Function.Call<bool>(Hash.DOES_BLIP_HAVE_GPS_ROUTE, h);
                }
                catch { rb.Ok = false; }
            }
        }

        private static string IconOf(BlipSprite s)
        {
            switch (s)
            {
                case BlipSprite.RaceCar: case BlipSprite.RaceBike: case BlipSprite.RaceFinish: case BlipSprite.OffRoadRaceFinish: return "li_flag";
                case BlipSprite.Stopwatch: return "li_timer";
                case BlipSprite.Garage: return "li_warehouse";
                case BlipSprite.GarageForSale: return "li_circle-dollar-sign";
                case BlipSprite.CarShowroom: case BlipSprite.SimeonCarShowroom: case BlipSprite.LuxuryAutos: return "li_store";
                case BlipSprite.LosSantosCustoms: case BlipSprite.Bennys: return "li_wrench";
                case BlipSprite.LSCarMeet: return "li_users";
                case BlipSprite.CarMeetOrganizer: return "li_martini";
                case BlipSprite.PersonalVehicleCar: case BlipSprite.SportsCar: case BlipSprite.RetroSportsCar: return "li_car-front";
                case BlipSprite.Motorcycle: return "li_bike";
                case BlipSprite.PoliceCar: case BlipSprite.PoliceOfficer: case BlipSprite.PoliceHelicopterAnimated: case BlipSprite.PoliceStation: return "li_siren";
                case BlipSprite.JerryCan: return "li_fuel";
                case BlipSprite.CarWash: return "li_sparkles";
                case BlipSprite.Camera: return "li_camera";
                case BlipSprite.SteeringWheel: return "li_disc-3";
                case BlipSprite.Random: return "li_sparkles";
                default: return null;
            }
        }

        private static Color BlipColour(BlipColor c)
        {
            switch ((int)c)
            {
                case 1: case 6: case 49: case 59: case 75: return Color.FromArgb(255, 248, 72, 94);
                case 2: case 11: case 25: case 43: case 69: return Color.FromArgb(255, 163, 230, 53);
                case 3: case 18: case 26: case 38: case 42: case 54: case 63: case 67: case 84: return Color.FromArgb(255, 56, 189, 248);
                case 5: case 46: case 66: case 73: return Color.FromArgb(255, 250, 204, 21);
                case 7: case 27: case 50: case 58: case 83: return Color.FromArgb(255, 168, 85, 247);
                case 8: case 47: case 51: case 81: return Color.FromArgb(255, 251, 146, 60);
                default: return Color.FromArgb(255, 235, 235, 240);
            }
        }

        private static void UpdateRoute(Vector3 me)
        {
            if (!gpsOn) { route = null; return; }
            bool newTarget = (gpsTarget - routeTo).Length() > 5f;
            if (routeBusy || (!newTarget && Game.GameTime - routeAt < 2500)) return;
            routeAt = Game.GameTime; routeTo = gpsTarget; routeBusy = true;
            var from = me; var to = gpsTarget;
            System.Threading.ThreadPool.QueueUserWorkItem(_ =>
            {
                try { route = Racing.RoadGraph.Route(from, to); }
                catch { }
                finally { routeBusy = false; }
            });
        }

        private static float Delta(float a, float b) { float d = a - b; while (d > Math.PI) d -= 2f * (float)Math.PI; while (d < -Math.PI) d += 2f * (float)Math.PI; return d; }
        /// <summary>Clips segment ab (pixels from the centre) to a circle of radius R; false when it lies outside.</summary>
        private static bool ClipCircle(ref PointF a, ref PointF b, float R)
        {
            bool ina = a.X * a.X + a.Y * a.Y <= R * R, inb = b.X * b.X + b.Y * b.Y <= R * R;
            if (ina && inb) return true;
            float dx = b.X - a.X, dy = b.Y - a.Y, A = dx * dx + dy * dy; if (A < 1e-6f) return false;
            float B = 2f * (a.X * dx + a.Y * dy), C = a.X * a.X + a.Y * a.Y - R * R, disc = B * B - 4f * A * C;
            if (disc <= 0f) return false;
            float sq = (float)Math.Sqrt(disc), t0 = (-B - sq) / (2f * A), t1 = (-B + sq) / (2f * A);
            float s0 = Math.Max(0f, t0), s1 = Math.Min(1f, t1); if (s0 >= s1) return false;
            var na = new PointF(a.X + dx * s0, a.Y + dy * s0); var nb = new PointF(a.X + dx * s1, a.Y + dy * s1);
            a = na; b = nb; return true;
        }
    }
}
