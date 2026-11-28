using System;
using System.Drawing;
using GTA;
using GTA.Math;
using GTA.Native;
using MidnightClub.Core;
using MidnightClub.Persistence;
using MidnightClub.UI;
using MidnightClub.Vehicles;

namespace MidnightClub.Gameplay
{
    /// <summary>Photo mode: frozen world (time, traffic, people), a free drone camera (Forza style), lens (FOV, roll, depth of field),
    /// filters, time of day, lights and a shutter that saves a PNG to Documents\\Midnight Club Los Santos\\Photos.</summary>
    public static class PhotoMode
    {
        private static readonly string[] FilterNames = { "None", "Filmic", "Cinema", "Neon night", "Warm", "Cold", "Bleach", "Noir", "Vintage", "Dreamy", "Street cam" };
        private static readonly string[] FilterIds = { null, "NG_filmic02", "NG_filmic04", "NG_filmic06", "NG_filmic09", "NG_filmic11", "NG_filmic13", "NG_filmic20", "phone_cam3", "phone_cam7", "phone_cam12" };
        private static readonly string[] Rows = { "FIELD OF VIEW", "ROLL", "DEPTH OF FIELD", "FILTER", "FILTER STRENGTH", "TIME OF DAY", "HEADLIGHTS", "DRIVER", "TAKE PHOTO", "EXIT" };

        public static bool Running { get; private set; }

        public static void Run(SaveManager saves, VehicleManager vehicles)
        {
            var car = vehicles.Current; var ped = Game.Player.Character;
            if (car == null || !car.Exists() || Running) return;
            Running = true;
            if (Cameras.CameraSystem.Instance != null) Cameras.CameraSystem.Instance.Release();
            int h0 = Function.Call<int>(Hash.GET_CLOCK_HOURS), m0 = Function.Call<int>(Hash.GET_CLOCK_MINUTES);
            bool lightsWere = car.AreLightsOn;
            float yaw = car.Heading + 145f, pitch = 8f, dist = 6.5f, fov = 42f, roll = 0f, dof = 0.6f, fstr = 1f, hour = h0 + m0 / 60f;
            int filter = 1, sel = 0; bool lights = lightsWere, driver = true, ui = true;
            int shotAt = -100000, enter = Environment.TickCount;
            var cam = World.CreateCamera(car.Position, Vector3.Zero, fov);
            cam.IsActive = true; Function.Call(Hash.RENDER_SCRIPT_CAMS, true, true, 600, true, false, 0);
            // the whole world stops: time, clock, every car and person around
            Function.Call(Hash.SET_TIME_SCALE, 0f);
            Function.Call(Hash.PAUSE_CLOCK, true);
            var frozen = new System.Collections.Generic.List<Entity>();
            try
            {
                foreach (var v in World.GetNearbyVehicles(car.Position, 150f)) if (v != null && v.Exists()) { Function.Call(Hash.FREEZE_ENTITY_POSITION, v, true); frozen.Add(v); }
                foreach (var p in World.GetNearbyPeds(car.Position, 150f)) if (p != null && p.Exists() && p.Handle != ped.Handle) { Function.Call(Hash.FREEZE_ENTITY_POSITION, p, true); Function.Call(Hash.SET_PED_CAN_RAGDOLL, p, false); frozen.Add(p); }
            }
            catch { }
            Function.Call(Hash.PLAY_SOUND_FRONTEND, -1, "Camera_Shoot", "Phone_SoundSet_Michael", true);
            // drone: starts where the old orbit camera was, then flies freely (Forza style)
            float yr0 = yaw * (float)Math.PI / 180f, pr0 = pitch * (float)Math.PI / 180f;
            var t0 = car.Position + new Vector3(0, 0, 0.45f);
            var dpos = t0 + new Vector3(-(float)Math.Sin(yr0) * (float)Math.Cos(pr0), (float)Math.Cos(yr0) * (float)Math.Cos(pr0), (float)Math.Sin(pr0)) * dist;
            var dlook = t0 - dpos; float dYaw = (float)(Math.Atan2(-dlook.X, dlook.Y) * 180.0 / Math.PI), dPitch = (float)(Math.Atan2(dlook.Z, Math.Sqrt(dlook.X * dlook.X + dlook.Y * dlook.Y)) * 180.0 / Math.PI);
            ui = false;
            string lastSaved = null; int savedAt = -100000;
            try
            {
                while (true)
                {
                    Game.DisableAllControlsThisFrame();
                    Function.Call(Hash.HIDE_HUD_AND_RADAR_THIS_FRAME);
                    float dt = 1f / 60f;   // time scale is 0: fixed UI step
                    bool pad = Game.LastInputMethod == InputMethod.GamePad;
                    if (!ui)
                    {   // ---- drone: left stick / WASD fly, right stick / mouse look, LT RT / Q E down up, D-pad / arrows up down FOV
                        float lx = N(Control.LookLeftRight), ly = N(Control.LookUpDown), mx = N(Control.MoveLeftRight), my = N(Control.MoveUpDown);
                        dYaw -= lx * (pad ? 2.6f : 6f); dPitch = Math.Max(-85f, Math.Min(85f, dPitch - ly * (pad ? 2.0f : 5f)));
                        float yr = dYaw * (float)Math.PI / 180f;
                        var fwd = new Vector3(-(float)Math.Sin(yr), (float)Math.Cos(yr), 0f); var right = new Vector3(fwd.Y, -fwd.X, 0f);
                        float up = N(Control.FrontendRt) - N(Control.FrontendLt) + (Game.IsKeyPressed(System.Windows.Forms.Keys.E) ? 1f : 0f) - (Game.IsKeyPressed(System.Windows.Forms.Keys.Q) ? 1f : 0f);
                        bool fast = Game.IsKeyPressed(System.Windows.Forms.Keys.ShiftKey) || Function.Call<bool>(Hash.IS_DISABLED_CONTROL_PRESSED, 2, (int)Control.FrontendLs);
                        float sp = (fast ? 14f : 5f) * dt;
                        dpos += (fwd * -my + right * mx) * sp + new Vector3(0, 0, up * sp);
                        var off = dpos - car.Position; if (off.Length() > 60f) dpos = car.Position + off * (60f / off.Length());   // a drone on a leash
                        float gz = 0f; if (World.GetGroundHeight(dpos + new Vector3(0, 0, 2f), out gz) && dpos.Z < gz + 0.2f) dpos.Z = gz + 0.2f;
                        if (Function.Call<bool>(Hash.IS_DISABLED_CONTROL_PRESSED, 2, (int)Control.FrontendUp) || Game.IsKeyPressed(System.Windows.Forms.Keys.Up)) fov = Math.Max(10f, fov - 0.6f);
                        if (Function.Call<bool>(Hash.IS_DISABLED_CONTROL_PRESSED, 2, (int)Control.FrontendDown) || Game.IsKeyPressed(System.Windows.Forms.Keys.Down)) fov = Math.Min(100f, fov + 0.6f);
                        if (Game.IsControlPressed(Control.CursorScrollUp)) fov = Math.Max(10f, fov - 2f);
                        if (Game.IsControlPressed(Control.CursorScrollDown)) fov = Math.Min(100f, fov + 2f);
                    }
                    cam.Position = dpos; cam.FieldOfView = fov;
                    Function.Call(Hash.SET_CAM_ROT, cam, dPitch, roll, dYaw, 2);
                    var target = car.Position + new Vector3(0, 0, 0.45f);
                    // ---- depth of field (focus on the car)
                    Function.Call(Hash.SET_USE_HI_DOF);
                    Function.Call(Hash.SET_CAM_USE_SHALLOW_DOF_MODE, cam, dof > 0.01f);
                    if (dof > 0.01f)
                    {
                        float fd = dpos.DistanceTo(target);
                        Function.Call(Hash.SET_CAM_DOF_PLANES, cam, Math.Max(0.1f, fd - 6f * (1.2f - dof)), Math.Max(0.2f, fd - 1.5f), fd + 2f, fd + 2f + 30f * (1.2f - dof));
                        Function.Call(Hash.SET_CAM_DOF_STRENGTH, cam, dof);
                    }
                    // ---- filter + world
                    if (FilterIds[filter] != null) { Function.Call(Hash.SET_TIMECYCLE_MODIFIER, FilterIds[filter]); Function.Call(Hash.SET_TIMECYCLE_MODIFIER_STRENGTH, fstr); }
                    else Function.Call(Hash.CLEAR_TIMECYCLE_MODIFIER);
                    int hh = ((int)Math.Floor(hour) % 24 + 24) % 24; Function.Call(Hash.SET_CLOCK_TIME, hh, (int)((hour - Math.Floor(hour)) * 60) % 60, 0);
                    car.AreLightsOn = lights; Function.Call(Hash.SET_VEHICLE_LIGHTS, car, lights ? 3 : 4);
                    Function.Call(Hash.SET_ENTITY_VISIBLE, ped, driver, false);

                    // ---- input
                    bool shooting = Environment.TickCount - shotAt < 650;
                    if (!shooting && Environment.TickCount - enter > 300)
                    {
                        if (Input.JustPressed(Control.FrontendY) || Game.IsKeyPressed(System.Windows.Forms.Keys.Space) && !spaceWas) { ui = !ui; Snd(ui ? "SELECT" : "BACK"); }
                        spaceWas = Game.IsKeyPressed(System.Windows.Forms.Keys.Space);
                        if (ui)
                        {
                            if (Input.JustPressed(Control.FrontendUp)) { sel = (sel + Rows.Length - 1) % Rows.Length; Snd("NAV_UP_DOWN"); }
                            if (Input.JustPressed(Control.FrontendDown)) { sel = (sel + 1) % Rows.Length; Snd("NAV_UP_DOWN"); }
                            int d = Input.JustPressed(Control.FrontendRight) ? 1 : Input.JustPressed(Control.FrontendLeft) ? -1 : 0;
                            bool held = Game.IsControlPressed(Control.FrontendRight) || Game.IsControlPressed(Control.FrontendLeft);
                            float hd = Game.IsControlPressed(Control.FrontendRight) ? 1 : Game.IsControlPressed(Control.FrontendLeft) ? -1 : 0;
                            switch (sel)
                            {
                                case 0: if (held) fov = Math.Max(10f, Math.Min(100f, fov + hd * 0.6f)); break;
                                case 1: if (held) roll = Math.Max(-30f, Math.Min(30f, roll + hd * 0.4f)); break;
                                case 2: if (held) dof = Math.Max(0f, Math.Min(1f, dof + hd * 0.01f)); break;
                                case 3: if (d != 0) { filter = (filter + d + FilterIds.Length) % FilterIds.Length; Snd("NAV_LEFT_RIGHT"); } break;
                                case 4: if (held) fstr = Math.Max(0f, Math.Min(1f, fstr + hd * 0.01f)); break;
                                case 5: if (held) hour = (hour + hd * 0.05f + 24f) % 24f; break;
                                case 6: if (d != 0) { lights = !lights; Snd("NAV_LEFT_RIGHT"); } break;
                                case 7: if (d != 0) { driver = !driver; Snd("NAV_LEFT_RIGHT"); } break;
                            }
                        }
                        bool accept = Input.JustPressed(Control.FrontendAccept);
                        if ((accept && ui && sel == 8) || (!ui && accept) || Input.JustPressed(Control.FrontendX))
                        {
                            shotAt = Environment.TickCount; saves.Data.PhotosTaken++; saves.IsDirty = true; if (Career.Progression.Instance != null) Career.Progression.Instance.Bump("photo", 1);
                            Function.Call(Hash.PLAY_SOUND_FRONTEND, -1, "Camera_Shoot", "Phone_SoundSet_Michael", true);
                            if (saves.Data.PhotosTaken == 1 && Career.Progression.Instance != null) Career.Progression.Instance.Award(250, "First photo");
                            // the shot itself: two clean frames without any UI, then the screen is saved as a PNG
                            for (int f = 0; f < 3; f++) { Game.DisableAllControlsThisFrame(); Function.Call(Hash.HIDE_HUD_AND_RADAR_THIS_FRAME); Script.Wait(0); }
                            lastSaved = SaveShot(); savedAt = Environment.TickCount;
                        }
                        if ((accept && ui && sel == 9) || (Input.JustPressed(Control.FrontendCancel) && !ui)) break;
                        if (Input.JustPressed(Control.FrontendCancel) && ui) { ui = false; Snd("BACK"); }
                    }
                    // ---- UI
                    float flash = 1f - Math.Min(1f, (Environment.TickCount - shotAt) / 350f);
                    if (flash > 0 && Environment.TickCount - shotAt > 60) Ds.RectPhys(0f, 0f, 1f, 1f, Ds.A(Color.White, flash * 0.85f));
                    if (ui && !shooting) Panel(sel, fov, roll, dof, FilterNames[filter], fstr, hour, lights, driver, saves.Data.PhotosTaken);
                    else if (!ui && !shooting) Ds.T(pad ? "LEFT STICK FLY  ·  RIGHT STICK LOOK  ·  LT / RT DOWN / UP  ·  D-PAD FOV  ·  A SHOOT  ·  Y SETTINGS  ·  B EXIT"
                                                        : "WASD FLY  ·  MOUSE LOOK  ·  Q / E DOWN / UP  ·  SHIFT FAST  ·  ARROWS FOV  ·  ENTER SHOOT  ·  SPACE SETTINGS  ·  ESC EXIT", 0.5f, 0.95f, 0.24f, Ds.A(Color.White, 0.55f), Ds.Display, GTA.UI.Alignment.Center);
                    if (lastSaved != null && Environment.TickCount - savedAt < 3500 && !shooting) Ds.T("SAVED  " + lastSaved, 0.5f, 0.905f, 0.24f, Ds.A(Ds.Lime, 0.9f), Ds.Display, GTA.UI.Alignment.Center);
                    Script.Wait(0);
                }
            }
            finally
            {
                Function.Call(Hash.SET_TIME_SCALE, 1f);
                Function.Call(Hash.PAUSE_CLOCK, false);
                foreach (var e in frozen) try { if (e.Exists()) { Function.Call(Hash.FREEZE_ENTITY_POSITION, e, false); if (e is Ped) Function.Call(Hash.SET_PED_CAN_RAGDOLL, e, true); } } catch { }
                Function.Call(Hash.CLEAR_TIMECYCLE_MODIFIER);
                Function.Call(Hash.SET_CLOCK_TIME, h0, m0, 0);
                try { if (car.Exists()) { Function.Call(Hash.SET_VEHICLE_LIGHTS, car, 0); car.AreLightsOn = lightsWere; } } catch { }
                Function.Call(Hash.SET_ENTITY_VISIBLE, ped, true, false);
                Function.Call(Hash.RENDER_SCRIPT_CAMS, false, true, 500, true, false, 0);
                try { cam.Delete(); } catch { }
                Running = false;
                Snd("BACK");
            }
        }
        private static bool spaceWas;

        /// <summary>Where the shots go: Documents\Midnight Club Los Santos\Photos.</summary>
        public static string PhotoDir { get { return System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Midnight Club Los Santos", "Photos"); } }
        /// <summary>Saves what is on screen (the game window) as a PNG; returns the file name or an error note.</summary>
        private static string SaveShot()
        {
            try
            {
                System.IO.Directory.CreateDirectory(PhotoDir);
                var b = System.Windows.Forms.Screen.PrimaryScreen.Bounds;
                var hwnd = System.Diagnostics.Process.GetCurrentProcess().MainWindowHandle;
                RECT r; if (hwnd != IntPtr.Zero && GetClientRect(hwnd, out r) && r.Right > 100) { var p = new POINT(); ClientToScreen(hwnd, ref p); b = new Rectangle(p.X, p.Y, r.Right - r.Left, r.Bottom - r.Top); }
                using (var bmp = new Bitmap(b.Width, b.Height, System.Drawing.Imaging.PixelFormat.Format24bppRgb))
                {
                    using (var g = Graphics.FromImage(bmp)) g.CopyFromScreen(b.Location, Point.Empty, b.Size);
                    string name = "MCLS_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".png";
                    bmp.Save(System.IO.Path.Combine(PhotoDir, name), System.Drawing.Imaging.ImageFormat.Png);
                    Log.Info("Photo saved: " + System.IO.Path.Combine(PhotoDir, name));
                    return "DOCUMENTS / MIDNIGHT CLUB LOS SANTOS / PHOTOS / " + name;
                }
            }
            catch (Exception ex) { Log.Error("Photo save", ex); return "COULD NOT SAVE (" + ex.Message + ")"; }
        }
        private struct RECT { public int Left, Top, Right, Bottom; }
        private struct POINT { public int X, Y; }
        [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr hWnd, out RECT r);
        [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr hWnd, ref POINT p);

        private static float N(Control c) { return Function.Call<float>(Hash.GET_DISABLED_CONTROL_NORMAL, 0, (int)c); }
        private static void Snd(string s) { Function.Call(Hash.PLAY_SOUND_FRONTEND, -1, s, "HUD_FRONTEND_DEFAULT_SOUNDSET", true); }

        private static void Panel(int sel, float fov, float roll, float dof, string filter, float fstr, float hour, bool lights, bool driver, int photos)
        {
            float x = 0.035f, w = Ds.Px(0.36f), y = 0.2f, rh = 0.042f;
            Ds.Logo(x, 0.07f, 0.7f, 1f, GTA.UI.Alignment.Left, false);
            Ds.T("PHOTO MODE", x, 0.13f, 0.62f, Ds.Text, Ds.Display);
            Ds.T(photos + " SHOTS", x + w, 0.145f, 0.26f, Ds.Muted, Ds.Display, GTA.UI.Alignment.Right);
            int hh = (int)hour; int mm = (int)((hour - hh) * 60);
            string[] vals = { fov.ToString("0") + "°", roll.ToString("0") + "°", (dof * 100).ToString("0") + "%", filter, (fstr * 100).ToString("0") + "%", hh.ToString("00") + ":" + mm.ToString("00"), lights ? "On" : "Off", driver ? "Visible" : "Hidden", "", "" };
            for (int i = 0; i < Rows.Length; i++)
            {
                float yy = y + i * rh + (i >= 8 ? 0.015f : 0f); bool s = i == sel;
                Ds.Rect(x, yy, w, rh - 0.004f, s ? Ds.Violet : Color.FromArgb(205, 12, 11, 20));
                if (s) Ds.Shine(x, yy, w, rh - 0.004f, 0f, 3f, 1f);
                Ds.T(Rows[i], x + Ds.Px(0.014f), yy + 0.009f, 0.3f, s ? Color.White : Ds.Text, Ds.Display);
                if (vals[i] != "") Ds.T((s ? "‹  " : "") + vals[i] + (s ? "  ›" : ""), x + w - Ds.Px(0.014f), yy + 0.009f, 0.3f, s ? Color.White : Ds.Muted, Ds.Display, GTA.UI.Alignment.Right);
            }
            float by = y + Rows.Length * rh + 0.03f;
            Ds.T("SPACE / Y  BACK TO THE DRONE   ·   ENTER / A ON TAKE PHOTO  SHOOT", x, by, 0.24f, Ds.Muted, Ds.Display);
            Ds.T("PHOTOS: DOCUMENTS / MIDNIGHT CLUB LOS SANTOS / PHOTOS", x, by + 0.022f, 0.24f, Ds.Muted, Ds.Display);
        }
    }
}
