using System;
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
        private static System.Collections.Generic.List<Vector3> route; private static Vector3 routeTo; private static int routeAt; private static volatile bool routeBusy;
        private static System.Collections.Generic.List<KeyValuePair<Vector3, Color>> blips = new System.Collections.Generic.List<KeyValuePair<Vector3, Color>>(); private static int blipsAt;
        private static Vector3 gpsTarget; private static bool gpsOn;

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
                if (own) DrawRadar(x + w / 2f + HudG.X(2), y + h / 2f + HudG.Y(2), h * 0.56f, camRot.Z, ped);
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
                // clip to the disc
                float R = rPx * 0.97f;
                if (!ClipCircle(ref a, ref b, R)) return;
                float dx = b.X - a.X, dy = b.Y - a.Y, len = (float)Math.Sqrt(dx * dx + dy * dy); if (len < 0.3f) return;
                float mxp = (a.X + b.X) / 2f, myp = (a.Y + b.Y) / 2f;
                Textures.DrawRotPhys("px", pcx + mxp / sw, pcy + myp / 720f, len + wpx * 0.6f, wpx, (float)(Math.Atan2(dy, dx) * 180.0 / Math.PI), col);
            };
            // roads
            Racing.RoadGraph.Links(me, scale * 1.05f, (a, b, ln) =>
            {
                var pa = Racing.RoadGraph.Pos(a); var pb = Racing.RoadGraph.Pos(b);
                float dz = Math.Abs((pa.Z + pb.Z) * 0.5f - me.Z);
                var fa = Racing.RoadGraph.Flags(a);
                bool fw = (fa & Racing.RoadGraph.NodeFlags.Freeway) != 0, dirt = (fa & Racing.RoadGraph.NodeFlags.Gravel) != 0;
                if ((fa & Racing.RoadGraph.NodeFlags.Water) != 0) return;
                int al = dz > 12f ? 70 : 200;
                Color col = fw ? Color.FromArgb(al, 205, 205, 215) : dirt ? Color.FromArgb(al - 40, 170, 140, 110) : Color.FromArgb(al - 20, 150, 150, 165);
                float wpx = (fw ? 3.2f : ln >= 3 ? 2.6f : 2.0f) * (220f / scale);
                seg(map(pa.X, pa.Y), map(pb.X, pb.Y), Math.Max(1.2f, wpx), col);
            });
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
            foreach (var bl in blips)
            {
                var p = map(bl.Key.X, bl.Key.Y); float d = (float)Math.Sqrt(p.X * p.X + p.Y * p.Y), lim = rPx * 0.9f;
                bool edge = d > lim; if (edge) { p = new PointF(p.X / d * lim, p.Y / d * lim); }
                float s = edge ? 7f : 9f;
                Textures.DrawRotPhys("mm_dot", pcx + p.X / sw, pcy + p.Y / 720f, s + 3f, s + 3f, 0f, Color.FromArgb(200, 10, 10, 16));
                Textures.DrawRotPhys("mm_dot", pcx + p.X / sw, pcy + p.Y / 720f, s, s, 0f, bl.Value);
            }
            // you: the arrow points where the car points, relative to the camera
            float carH = car != null ? car.Heading : ped.Heading, rel = camYawS - carH;
            Textures.DrawRotPhys("mm_arrow", pcx, pcy, 15f, 15f, rel, Color.FromArgb(255, 255, 255, 255));
            // north
            var n = map(me.X, me.Y + 10000f); float nd = (float)Math.Sqrt(n.X * n.X + n.Y * n.Y);
            if (nd > 1f) { n = new PointF(n.X / nd * rPx * 1.0f, n.Y / nd * rPx * 1.0f); Ds.TM("N", Ds.UX(pcx + n.X / sw), Ds.UY(pcy + n.Y / 720f), 0.26f, Th.Accent, Ds.Display, GTA.UI.Alignment.Center); }
        }

        private static void CollectBlips()
        {
            var l = new System.Collections.Generic.List<KeyValuePair<Vector3, Color>>();
            gpsOn = false;
            try
            {
                foreach (var b in World.GetAllBlips())
                {
                    if (b == null || !b.Exists()) continue;
                    var s = b.Sprite;
                    if (s == BlipSprite.Player || s == BlipSprite.North) continue;
                    if (b.Alpha < 30 || b.DisplayType == BlipDisplayType.NoDisplay) continue;
                    var pos = b.Position;
                    if (s == BlipSprite.Waypoint) { gpsTarget = pos; gpsOn = true; l.Add(new KeyValuePair<Vector3, Color>(pos, Color.FromArgb(255, 250, 204, 21))); continue; }
                    if (b.ShowRoute && !gpsOn) { gpsTarget = pos; gpsOn = true; }
                    l.Add(new KeyValuePair<Vector3, Color>(pos, BlipColour(b.Color)));
                }
            }
            catch { }
            blips = l;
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
