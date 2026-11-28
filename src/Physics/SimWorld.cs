using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using GTA;
using GTA.Math;
using GTA.Native;
using MidnightClub.Persistence;

namespace MidnightClub.Physics
{
    /// <summary>Every vehicle around you runs on the native simulation (MidnightClubPhysics.asi): your car, the race
    /// opponents, traffic, police, trucks, motorbikes and parked cars. Each one is registered with its real data
    /// (engine curve, gearbox, tyres, brakes, differentials, suspension, aero, mass); the .asi reads the driver's inputs
    /// (player or AI) straight from the vehicle at physics rate. Real masses go into each model's handling, so
    /// collisions carry real momentum; everything is put back when you leave the mode.</summary>
    public static class SimWorld
    {
        [DllImport("MidnightClubPhysics.asi", CallingConvention = CallingConvention.Cdecl)] private static extern int MCP_DriveAvailable();
        [DllImport("MidnightClubPhysics.asi", CallingConvention = CallingConvention.Cdecl)] private static extern void MCP_SetRpmOffset(int off);
        private static int rpmOffState;   // 0 not searched, 1 found, -1 not found
        /// <summary>Finds where GTA keeps the engine rpm in the vehicle (write a marker through the script API, look for it)
        /// so the native engine can drive GTA's rpm: sound and rev needle follow the simulated engine.</summary>
        private static void FindRpmOffset(Vehicle car)
        {
            if (rpmOffState != 0) return;
            try
            {
                long a = car.MemoryAddress.ToInt64(); float old = car.CurrentRPM; int found = 0;
                foreach (float mark in new[] { 0.31415f, 0.77731f })
                {
                    car.CurrentRPM = mark; int hit = 0;
                    for (int o = 0x600; o < 0xB00; o += 4)
                        if (BitConverter.ToSingle(BitConverter.GetBytes(Marshal.ReadInt32(new IntPtr(a + o))), 0) == mark) { hit = o; break; }
                    if (hit == 0 || (found != 0 && hit != found)) { found = -1; break; }
                    found = hit;
                }
                car.CurrentRPM = old;
                if (found > 0) { MCP_SetRpmOffset(found); rpmOffState = 1; Core.Log.Info("Engine rpm offset 0x" + found.ToString("X")); }
                else { rpmOffState = -1; Core.Log.Info("Engine rpm offset not found"); }
            }
            catch (Exception e) { rpmOffState = -1; Core.Log.Info("Engine rpm offset: " + e.Message); }
        }
        [DllImport("MidnightClubPhysics.asi", CallingConvention = CallingConvention.Cdecl)] private static extern int MCP_VehSet(long veh, float[] p, int n);
        [DllImport("MidnightClubPhysics.asi", CallingConvention = CallingConvention.Cdecl)] private static extern void MCP_VehDrop(long veh);
        [DllImport("MidnightClubPhysics.asi", CallingConvention = CallingConvention.Cdecl)] private static extern void MCP_VehDropAll();
        [DllImport("MidnightClubPhysics.asi", CallingConvention = CallingConvention.Cdecl)] private static extern int MCP_VehCount();
        [DllImport("MidnightClubPhysics.asi", CallingConvention = CallingConvention.Cdecl)] private static extern int MCP_VehState(long veh, float[] o, int n);
        [DllImport("MidnightClubPhysics.asi", CallingConvention = CallingConvention.Cdecl)] private static extern int MCP_AxisFallbacks();

        public const int VP = 250, CurveN = 48;
        /// <summary>Opponents in the current race (handles), set by the race code: they get the race assists.</summary>
        public static readonly HashSet<int> Rivals = new HashSet<int>();
        /// <summary>Tyre compound given to each race opponent (matched to the player's).</summary>
        public static readonly Dictionary<int, int> RacerCompound = new Dictionary<int, int>();
        public static bool Available { get; private set; }
        public static int Count { get; private set; }

        private sealed class Entry { public Vehicle Car; public long Addr; public string Key; public int Refresh; public bool Player; public bool Seen; }
        private sealed class ModelStock { public byte[] Raw; public int Hash; }
        private static readonly Dictionary<int, Entry> reg = new Dictionary<int, Entry>();
        private static readonly Dictionary<int, ModelStock> models = new Dictionary<int, ModelStock>();
        private static readonly Dictionary<string, float[]> paramCache = new Dictionary<string, float[]>();
        private static int avail = -1, nextScan, nextLog, playerHandle; private static long playerAddr;
        private static readonly float[] st = new float[100];
        private static float lastSteps, lastOwn;

        // live state of your car
        public static float Rpm { get; private set; }
        public static bool TcsOn { get; private set; }
        public static bool AbsOn { get; private set; }
        public static bool EscOn { get; private set; }
        public static float Boost { get; private set; }
        public static bool PlayerActive { get; private set; }
        /// <summary>Your tyres (front left, front right, rear left, rear right): temperature (C), wear (0..1), hot pressure (psi).</summary>
        public static readonly float[] TyreTemp = new float[4], TyreWear = new float[4], TyrePsi = new float[4];
        /// <summary>Front tyres' slip angle (tan) and the tyre's peak slip angle (tan), for the gamepad assist.</summary>
        public static float FrontSlip { get; private set; }
        public static float PeakSlip { get; private set; }
        public static float OptTemp { get; private set; }
        /// <summary>Mass of the physics body GTA simulates for your car (kg).</summary>
        public static float BodyMass { get; private set; }
        private static float travelLog;
        [DllImport("MidnightClubPhysics.asi", CallingConvention = CallingConvention.Cdecl)] private static extern void MCP_VehTyresNew(long veh);
        [DllImport("MidnightClubPhysics.asi", CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Unicode)] private static extern int MCP_SimDump(string path);
        private static int nextDump, nextDraft;
        /// <summary>How deep the player's car sits in another vehicle's wake (0..1): the native aero takes up to 45 % of the drag
        /// and a third of the downforce away there.</summary>
        public static float Draft;
        private static float DraftOf(Vehicle car)
        {
            try
            {
                if (car.Speed < 12f) return 0f;
                Vector3 f = car.ForwardVector, pos = car.Position; float best = 0f;
                Vector3 mn, mx; car.Model.GetDimensions(out mn, out mx); float ownA = Math.Max(1f, (mx.X - mn.X) * (mx.Z - mn.Z));
                foreach (var o in World.GetNearbyVehicles(pos, 45f))
                {
                    if (o == null || !o.Exists() || o.Handle == car.Handle) continue;
                    Vector3 d = o.Position - pos; float along = Vector3.Dot(d, f);
                    if (along < 2.5f || along > 45f) continue;
                    if (Vector3.Dot(o.Velocity, f) < car.Speed * 0.6f) continue;               // it has to be moving our way
                    float lat = (d - f * along).Length(), spread = 0.9f + 0.035f * along;       // the wake widens behind it
                    Vector3 a, b; o.Model.GetDimensions(out a, out b);
                    float size = Math.Max(0.5f, Math.Min(2.2f, (b.X - a.X) * (b.Z - a.Z) / ownA)); // a truck's wake is a lot bigger
                    float wake = (1f - along / 45f) * (float)Math.Exp(-(lat / spread) * (lat / spread)) * size;
                    if (wake > best) best = wake;
                }
                return Math.Min(1f, best);
            }
            catch { return 0f; }
        }
        /// <summary>New tyres on your car (workshop repair / compound change): wear back to zero.</summary>
        [DllImport("MidnightClubPhysics.asi", CallingConvention = CallingConvention.Cdecl)] private static extern void MCP_VehShift(long veh, int dir);
        [DllImport("MidnightClubPhysics.asi", CallingConvention = CallingConvention.Cdecl)] private static extern void MCP_VehDrive(long veh, int own, int sel, float thr, float brk, float clutch);
        /// <summary>sel: 0 P, 1 R, 2 N, 3 D, 4 S (automatic selector), 5 manual R-N-1-2-3, 6 manual that needs the clutch to shift cleanly</summary>
        public static void Drive(Vehicle car, int sel, float thr, float brk, float clutch) { try { if (Available && car != null && car.Exists()) MCP_VehDrive(car.MemoryAddress.ToInt64(), 1, sel, thr, brk, clutch); } catch { } }
        [DllImport("MidnightClubPhysics.asi", CallingConvention = CallingConvention.Cdecl)] private static extern void MCP_VehSteer(long veh, int own, float angle);
        /// <summary>Our racing driver steers this car (angle in rad, + = left).</summary>
        public static void Steer(Vehicle car, float angle) { try { if (Available && car != null && car.Exists()) MCP_VehSteer(car.MemoryAddress.ToInt64(), 1, angle); } catch { } }
        /// <summary>Hands a car back to GTA's own driving (pedals and steering).</summary>
        public static void Release(Vehicle car) { try { if (Available && car != null && car.Exists()) { long a = car.MemoryAddress.ToInt64(); MCP_VehSteer(a, 0, 0f); MCP_VehDrive(a, 0, 3, 0f, 0f, 0f); } } catch { } }
        /// <summary>The player's car's real gearbox type: 1 manual, 2 torque-converter automatic, 3 dual clutch, 4 sequential, 5 automated manual, 6 CVT, 7 single speed</summary>
        public static int PlayerBox = 2;
        public static void Shift(Vehicle car, int dir) { try { if (Available && car != null && car.Exists()) MCP_VehShift(car.MemoryAddress.ToInt64(), dir); } catch { } }
        /// <summary>Own gearbox's gear and the brake disc temperatures of your car (from the native model).</summary>
        public static int OwnGear { get { return (int)st[84]; } }
        public static float BrakeFadeC = 640f;
        public static float BrakeTemp(int i) { return i >= 0 && i < 10 ? st[86 + i] : 0f; }
        public static void NewTyres(Vehicle car) { try { if (Available && car != null && car.Exists()) MCP_VehTyresNew(car.MemoryAddress.ToInt64()); } catch { } }

        private sealed class Pw { public float Mult; public int Until; }
        private static readonly Dictionary<int, Pw> power = new Dictionary<int, Pw>();
        /// <summary>Engine power multiplier for a vehicle (nitrous, slipstream, race catch-up, police), held for holdMs.
        /// Also sets GTA's own power cheat for when the native simulation isn't running.</summary>
        public static void Power(Vehicle car, float mult, int holdMs)
        {
            if (car == null || !car.Exists()) return;
            Function.Call(Hash.SET_VEHICLE_CHEAT_POWER_INCREASE, car, mult);
            Pw w; int h = car.Handle;
            if (!power.TryGetValue(h, out w)) power[h] = w = new Pw { Mult = 1f };
            bool changed = Math.Abs(w.Mult - mult) > 0.02f;
            w.Mult = mult; w.Until = holdMs <= 0 ? 0 : Game.GameTime + holdMs;
            Entry e; if (changed && reg.TryGetValue(h, out e)) e.Refresh = 0;
        }
        private static float PowerOf(Vehicle car)
        {
            Pw w; if (!power.TryGetValue(car.Handle, out w)) return 1f;
            if (w.Until != 0 && Game.GameTime > w.Until) { power.Remove(car.Handle); Entry e; if (reg.TryGetValue(car.Handle, out e)) e.Refresh = 0; return 1f; }
            if (w.Until == 0) { power.Remove(car.Handle); return 1f; }
            return w.Mult;
        }

        public static void Tick(Vehicle playerCar, Vehicles.Drivetrain.Live playerLive, OwnedVehicle rec, Core.Config cfg, bool enabled)
        {
            if (!enabled) { Off(); return; }
            try
            {
                if (avail < 0)
                {
                    try { avail = Native.EnsureInstalled() && MCP_DriveAvailable() != 0 ? 1 : 0; }
                    catch (Exception) { avail = 0; }
                    Core.Log.Info("Native world simulation: " + (avail == 1 ? "available" : "not available (wheel step not hooked / old .asi)"));
                }
                Available = avail == 1;
                if (!Available) { PlayerActive = false; return; }
                bool pOk = playerCar != null && playerCar.Exists() && playerLive != null;
                if (pOk && playerCar.Handle != playerHandle) { playerHandle = playerCar.Handle; playerAddr = playerCar.MemoryAddress.ToInt64(); }
                if (!pOk) { playerHandle = 0; playerAddr = 0; }
                // your car: every frame (inputs come from the car itself; parameters change with tuning / weather)
                if (pOk)
                {
                    if (Game.GameTime >= nextDraft) { nextDraft = Game.GameTime + 100; Draft = DraftOf(playerCar); }
                    var p = Build(playerCar, playerLive, rec, cfg, true, false);
                    PlayerActive = p != null && MCP_VehSet(playerAddr, p, p.Length) != 0;
                    if (PlayerActive) FindRpmOffset(playerCar);
                    if (PlayerActive && MCP_VehState(playerAddr, st, st.Length) > 0)
                    {
                        Rpm = st[0]; TcsOn = st[1] > 0.5f; AbsOn = st[2] > 0.5f; EscOn = st[3] > 0.5f; Boost = st[4];
                        int nw = Math.Min(4, (int)st[9]);
                        for (int i = 0; i < 4; i++) { TyreTemp[i] = i < nw ? st[30 + i] : 0f; TyreWear[i] = i < nw ? st[40 + i] : 0f; TyrePsi[i] = i < nw ? st[50 + i] : 0f; }
                        FrontSlip = nw >= 2 ? 0.5f * (st[60] + st[61]) : 0f; PeakSlip = st[70]; OptTemp = playerLive.Tyre.TOpt; BodyMass = st[73];
                    }
                }
                else PlayerActive = false;
                if (Game.GameTime >= nextScan) { nextScan = Game.GameTime + 200; Scan(playerCar, cfg); }
                // developer mode: the last ~90 s of your car's physics, for analysis (probe\sim.bin)
                if (cfg.DevMode && PlayerActive && Game.GameTime > nextDump && Probe.BaseDir != null)
                {
                    nextDump = Game.GameTime + 30000;
                    try { var dir = System.IO.Path.Combine(Probe.BaseDir, "probe"); System.IO.Directory.CreateDirectory(dir); MCP_SimDump(System.IO.Path.Combine(dir, "sim.bin")); }
                    catch (EntryPointNotFoundException) { nextDump = int.MaxValue; }
                }
                if (Game.GameTime > nextLog && PlayerActive)
                {
                    nextLog = Game.GameTime + 20000;
                    Core.Log.Info("Native world: " + Count + " vehicles simulated; your car " + (st[5] - lastSteps) + " steps, " + (st[6] - lastOwn) + " tyre evaluations in 20 s, body coupling "
                        + (st[7] < -1.5f ? "MISMATCH (own forces off)" : "error " + (st[7] * 100f).ToString("0.0") + " %") + ", suspension " + (st[8] > 0.5f ? "own" : "measuring") + ", axis fallbacks " + MCP_AxisFallbacks()
                        + ", strut " + (st[71] > 0.5f ? "own" : st[71] < -0.5f ? "GTA direction" : "checking") + ", axes " + (st[72] > 0.5f ? "learned " + st[72].ToString("0") : "learning")
                        + ", tyres " + st[30].ToString("0") + "/" + st[31].ToString("0") + "/" + st[32].ToString("0") + "/" + st[33].ToString("0") + " C"
                        + ", GTA body " + st[73].ToString("0") + " kg (real " + (playerLive != null ? playerLive.Mass.ToString("0") : "?") + ")"
                        + ", inertia roll/pitch/yaw GTA " + st[74].ToString("0") + "/" + st[75].ToString("0") + "/" + st[76].ToString("0") + " real " + st[77].ToString("0") + "/" + st[78].ToString("0") + "/" + st[79].ToString("0") + " kg m2"
                        + ", travel " + st[80].ToString("0.000") + "/" + st[81].ToString("0.000") + " m (handling " + travelLog.ToString("0.000") + "), GTA rest " + st[82].ToString("0.000") + "/" + st[83].ToString("0.000")
                        + ", rpm " + Rpm.ToString("0") + ", slip " + st[20].ToString("0.00") + "/" + st[21].ToString("0.00") + "/" + st[22].ToString("0.00") + "/" + st[23].ToString("0.00") + ", hidden resistance " + (-st[97]).ToString("0") + " N (cancelled " + st[96].ToString("0") + " N), gear " + st[84].ToString("0") + " sel " + (SimPhysics.Instance != null ? SimPhysics.Instance.Selector : -1) + " box " + PlayerBox + ", brakes " + BrakeTemp(0).ToString("0") + "/" + BrakeTemp(2).ToString("0") + " C (fade " + BrakeFadeC.ToString("0") + ")");
                    lastSteps = st[5]; lastOwn = st[6];
                }
            }
            catch (Exception ex) { Core.Log.Error("Native world", ex); avail = 0; Off(); }
        }

        private static void Scan(Vehicle playerCar, Core.Config cfg)
        {
            foreach (var e in reg.Values) e.Seen = false;
            var ped = Game.Player.Character;
            var pp = ped.Position;
            var near = World.GetNearbyVehicles(pp, 160f);
            var dist = new float[near.Length];                       // one position read per car (sorting used to read them O(n log n) times)
            for (int i = 0; i < near.Length; i++) { try { dist[i] = near[i] != null ? near[i].Position.DistanceToSquared(pp) : float.MaxValue; } catch { dist[i] = float.MaxValue; } }
            Array.Sort(dist, near);
            int n = 0, built = 0;
            foreach (var car in near)
            {
                if (n >= 72) break;
                if (car == null || !car.Exists() || car.IsDead) continue;
                if (playerCar != null && car.Handle == playerCar.Handle) continue;
                var m = car.Model;
                if (!(m.IsCar || m.IsBike || m.IsQuadBike) || m.IsBicycle || m.IsTrain) continue;
                int wc = car.Wheels.Count; if (wc < 2 || wc > 10) continue;
                n++;
                Entry e;
                if (!reg.TryGetValue(car.Handle, out e)) { e = new Entry { Car = car, Addr = car.MemoryAddress.ToInt64() }; reg[car.Handle] = e; }
                e.Seen = true;
                if (power.ContainsKey(car.Handle)) PowerOf(car);
                if (Game.GameTime < e.Refresh && e.Addr == car.MemoryAddress.ToInt64()) continue;
                bool racer = Rivals.Contains(car.Handle);
                if (!racer && ++built > 5) { e.Seen = true; continue; }  // spread the work: at most 5 traffic cars (re)built per scan; racers always
                BuildEntry(e, car, cfg, racer);
            }
            var gone = new List<int>();
            foreach (var kv in reg) if (!kv.Value.Seen) gone.Add(kv.Key);
            var live = new HashSet<long>(); foreach (var kv in reg) if (kv.Value.Seen) live.Add(kv.Value.Addr);
            if (playerAddr != 0) live.Add(playerAddr);
            foreach (var h in gone) { try { if (!live.Contains(reg[h].Addr)) MCP_VehDrop(reg[h].Addr); } catch { } reg.Remove(h); power.Remove(h); }
            Count = MCP_VehCount();
        }

        private static void BuildEntry(Entry e, Vehicle car, Core.Config cfg, bool racer)
        {
            e.Refresh = Game.GameTime + (racer ? 1500 : 5000); e.Addr = car.MemoryAddress.ToInt64();
            try
            {
                int cmp; var L = racer && RacerCompound.TryGetValue(car.Handle, out cmp) ? Vehicles.Drivetrain.ForRacer(car, cmp) : Vehicles.Drivetrain.ForDisplay(car, null); if (L == null) return;
                ModelHandling(car, L);
                var p = Build(car, L, null, cfg, false, racer);
                if (p != null) MCP_VehSet(e.Addr, p, p.Length);
                // GTA's own gearbox shifts on the real ratios
                var tops = new float[L.Gear.Gears]; for (int i = 0; i < tops.Length; i++) tops[i] = L.Gear.Speed(i + 1, L.Spec.Redline);
                VehMem.WriteRatios(car, tops);
            }
            catch (Exception ex) { Core.Log.Error("Native world vehicle", ex); }
        }

        /// <summary>A racer's car joins the native simulation right now (not on the next scan): its parameters are built at
        /// once, and racers are never treated as parked cars (a car spawned before its driver sat in it used to keep its
        /// handbrake on until the next refresh).</summary>
        public static void Track(Vehicle car)
        {
            try
            {
                if (!Available || car == null || !car.Exists()) return;
                Rivals.Add(car.Handle);
                Entry e; if (!reg.TryGetValue(car.Handle, out e)) { e = new Entry { Car = car, Addr = car.MemoryAddress.ToInt64() }; reg[car.Handle] = e; }
                e.Seen = true;
                BuildEntry(e, car, Core.Config.Current, true);
            }
            catch (Exception ex) { Core.Log.Error("Track racer", ex); }
        }

        /// <summary>Real mass and a minimal GTA drag (aero is simulated) in the model's handling; restored on exit.
        /// The model you drive is handled by SimPhysics.</summary>
        private static void ModelHandling(Vehicle car, Vehicles.Drivetrain.Live L)
        {
            int hash = car.Model.Hash;
            if (models.ContainsKey(hash)) return;
            if (SimPhysics.Instance != null && SimPhysics.Instance.AppliedModel == hash) return;
            var h = car.HandlingData; if (h == null || !h.IsValid) return;
            var ms = new ModelStock { Hash = hash, Raw = HandlingMem.Snapshot(h) };
            models[hash] = ms;
            if (L.Spec.Curated) h.Mass = L.Mass;
            h.InitialDragCoefficient = h.InitialDragCoefficient * 0.02f; HandlingMem.ZeroGtaAero(h);   // the native simulation does the aero (never 0: GTA divides by it)
            // GTA's AI plans its corner and braking speeds from the handling grip: give it the real tyre's
            h.TractionCurveMax = SimPhysics.GripK * L.Tyre.MuY;
            h.TractionCurveMin = h.TractionCurveMax * (0.5f + 0.5f * L.Tyre.SlideY);
            HandlingMem.SyncAll(h, ms.Raw);
        }

        public static void ReleaseModel(int hash)
        {
            ModelStock ms; if (!models.TryGetValue(hash, out ms)) return;
            try { var h = HandlingData.GetByVehicleModel(new Model(hash)); if (h != null && h.IsValid && ms.Raw != null) HandlingMem.Restore(h, ms.Raw); } catch { }
            models.Remove(hash);
        }

        /// <summary>Parameter block for the .asi (layout = VParams in asi/sim_core.h).</summary>
        public static float[] Build(Vehicle car, Vehicles.Drivetrain.Live L, OwnedVehicle rec, Core.Config cfg, bool player, bool rival)
        {
            var s = L.Spec; var t = L.Tyre; var h = car.HandlingData;
            int wc = Math.Min(10, car.Wheels.Count);
            bool parked = !player && !rival && (car.Driver == null || !car.Driver.Exists());   // racers are never parked cars
            float wet = 1f - t.WetLoss * Math.Max(0f, Math.Min(1f, WorldSim.Weather.Wetness));
            int tcs, abs, esc;
            if (player) { tcs = cfg.TcsLevel; abs = cfg.AbsLevel; esc = cfg.EscLevel; }
            else if (rival) { tcs = 6; abs = 9; esc = 0; }   // racers drive on the limit: traction control, no stability cuts
            else { abs = s.Year >= 1992 ? 8 : 0; tcs = s.Year >= 2006 ? 7 : 0; esc = s.Year >= 2008 ? 7 : 0; }
            if (s.Bike) { esc = 0; tcs = player ? tcs : Math.Min(tcs, 5); }
            float pw = PowerOf(car);
            if (player) { float eh = car.EngineHealth; if (eh < 900f) pw *= 0.55f + 0.45f * Math.Max(0f, eh) / 900f; }   // a damaged engine loses power
            string key = (player ? "P|" : "A|") + (cfg.TyreTemps ? "T" : "t") + (cfg.TyreWear ? "W" : "w") + (cfg.BrakeHeat ? "B" : "b") + (int)(pw * 50f) + "|" + L.Key + "|" + wc + "|" + tcs + "|" + abs + "|" + esc + "|" + (parked ? 1 : 0) + "|" + (int)(wet * 50f) + (player ? "|" + Vehicles.Setup.Key(rec) : "");
            float[] p;
            if (paramCache.TryGetValue(key, out p) && !player) return p;
            p = new float[VP];
            p[0] = 1f; p[1] = t.MuY; p[2] = t.MuX; p[3] = t.LoadSens; p[4] = t.By; p[5] = t.Cy; p[6] = t.Ey; p[7] = t.Bx; p[8] = t.Cx; p[9] = t.Ex;
            p[10] = wet; p[11] = t.Rolling; p[12] = s.Idle; p[13] = L.Engine.Redline; p[14] = L.Engine.PeakNm; p[15] = L.Engine.MaxRpm;
            p[16] = (s.Ind == Induction.Electric ? 0.06f : 0.07f + 0.03f * Math.Max(1f, s.Litres > 0f ? s.Litres : 3f)) * (player ? L.Engine.InertiaMult : 1f);
            p[17] = L.Gear.Efficiency; p[18] = Math.Min(s.Redline * 0.55f, Math.Max(s.Idle * 1.8f, L.Engine.PeakNmRpm * 0.7f)); p[19] = L.Engine.SpoolTau;
            p[20] = L.Engine.Ind == Induction.Turbo ? 1f : 0f; p[21] = L.Engine.Als ? 1f : 0f; p[22] = L.Gear.TyreR;
            string kind = s.Kind ?? "";
            bool heavy = kind == "SUVs" || kind == "Vans" || kind == "OffRoad" || kind == "Industrial" || kind == "Commercial" || kind == "Utility" || kind == "Service" || kind == "Emergency";
            p[23] = (s.Bike ? 0.6f : 1.15f) * (L.Gear.TyreR / 0.33f) * (L.Gear.TyreR / 0.33f) * (heavy ? 1.6f : 1f) * (wc > 4 ? 2.2f : 1f);
            int brakeLvl = Math.Max(0, Function.Call<int>(Hash.GET_VEHICLE_MOD, car, 12) + 1);
            float m = L.Mass, g = 9.81f;
            p[24] = m * g * (s.Bike ? 1.25f : wc > 4 ? 1.0f : 1.55f) * (1f + 0.07f * brakeLvl);
            p[25] = m * g * (1f - s.FrontPct) * 1.1f;
            bool diff = Vehicles.Setup.Has(rec, "diff");
            float lockA = diff ? Math.Max(0f, Math.Min(1f, (50f + 5f * Vehicles.Setup.TuneValue(rec, 18)) / 100f)) : kind == "Super" || kind == "Sports" ? 0.35f : kind == "Muscle" ? 0.25f : heavy ? 0.15f : 0.08f;
            p[26] = diff ? 60f : 15f; p[27] = lockA; p[28] = lockA * 0.5f; p[29] = 120f; p[30] = wc > 4 ? 0.8f : 0.35f;
            p[31] = 0.25f; p[32] = tcs; p[33] = abs; p[34] = esc; p[35] = m; p[36] = L.Cda; p[37] = L.Cla; p[38] = Math.Max(1f, s.Wheelbase); p[39] = s.Bike ? 1f : 0f;
            p[40] = parked ? 1f : 0f; p[41] = L.Gear.Gears;
            p[42] = player && Vehicles.Setup.Has(rec, "awd") ? 0.35f : player && Vehicles.Setup.Has(rec, "rwd") ? 0f : s.FrontDrive;
            p[43] = Math.Max(0.35f, Math.Min(0.8f, h != null && h.IsValid ? HandlingMem.GetBias(h, HandlingMem.BrakeBias) : 0.62f));
            p[44] = 1f; p[45] = pw;
            // suspension
            int level = Math.Max(0, Math.Min(4, Function.Call<int>(Hash.GET_VEHICLE_MOD, car, 15) + 1));
            bool coil = Vehicles.Setup.Has(rec, "springs") || Vehicles.Setup.Has(rec, "driftsusp") || Vehicles.Setup.Has(rec, "offroadsusp"), bars = Vehicles.Setup.Has(rec, "arb");
            float f = Suspension.RideHz(s, level, coil);
            float arb = kind == "Super" ? 0.9f : kind == "Sports" ? 0.75f : heavy ? 0.6f : kind == "OffRoad" ? 0.3f : kind == "Muscle" || kind == "Sedans" ? 0.45f : 0.55f;
            arb *= (1f + 0.1f * level) * (bars ? 1.15f : 1f);
            float split = s.FrontDrive >= 0.95f ? 0.62f : s.Layout == "RR" ? 0.47f : s.Layout == "MR" || s.Layout == "AWD-M" ? 0.52f : 0.57f;
            split = Math.Max(0.2f, Math.Min(0.8f, split + 0.02f * (Vehicles.Setup.TuneValue(rec, 7) - Vehicles.Setup.TuneValue(rec, 8))));
            arb *= 1f + 0.045f * (Vehicles.Setup.TuneValue(rec, 7) + Vehicles.Setup.TuneValue(rec, 8)) / 2f;
            float bump = 1f + 0.05f * Vehicles.Setup.TuneValue(rec, 13), reb = 1f + 0.05f * Vehicles.Setup.TuneValue(rec, 12);
            p[50] = s.Bike ? 0f : 1f;
            p[51] = f * (float)Math.Sqrt(Math.Max(0.3f, 1f + 0.045f * Vehicles.Setup.TuneValue(rec, 9)));
            p[52] = f * (float)Math.Sqrt(Math.Max(0.3f, 1f + 0.045f * Vehicles.Setup.TuneValue(rec, 10)));
            // dampers (share of critical damping of the corner): firm low-speed body control, digressive above the knee
            // big, slow body motions are damped hard (weight moves heavily, it doesn't bounce); sharp hits less (comfort)
            p[53] = (coil ? 0.55f : 0.5f) * bump; p[54] = (coil ? 0.44f : 0.4f) * bump; p[55] = (coil ? 0.85f : 0.8f) * reb; p[56] = (coil ? 0.65f : 0.6f) * reb;
            p[57] = arb * 1.5f * split; p[58] = arb * 1.5f * (1f - split); p[59] = 0.15f;
            p[60] = 1.7f; p[61] = 4f; p[62] = 3.5f;
            p[63] = h != null && h.IsValid ? h.SuspensionUpperLimit - h.SuspensionLowerLimit : 0f;   // GTA's wheel travel
            if (player) travelLog = p[63];
            // anti-dive / anti-squat (share of the braking / driving force the links carry): modern sports cars most, old cars least
            bool sportyCar = kind == "Super" || kind == "Sports";
            p[64] = s.Year < 1975 ? 0.05f : s.Year < 1990 ? 0.1f : sportyCar ? 0.3f : heavy ? 0.2f : 0.25f;
            p[65] = s.Year < 1975 ? 0.05f : s.Year < 1990 ? 0.1f : sportyCar ? 0.2f : 0.15f;
            // gearbox: overall ratios ([0] reverse)
            // (own gearbox: every real gear, e.g. all eight of an 8-speed automatic; GTA's own box: spread over its gear count)
            bool ownAll = cfg.OwnGearbox && cfg.NativePhysics && !s.Bike;
            int ngear = ownAll ? L.Gear.FullGears : L.Gear.Gears;
            p[41] = ngear;
            p[70] = (ownAll ? L.Gear.FullOverall(1) : L.Gear.Overall(1)) * 1.05f;
            for (int i = 1; i <= Math.Min(11, ngear); i++) p[70 + i] = ownAll ? L.Gear.FullOverall(i) : L.Gear.Overall(i);
            // driven wheels (GTA's own flags, our drive split decides the torque)
            var wheels = car.Wheels.GetAllWheels();
            for (int i = 0; i < wc && i < wheels.Length; i++) p[82 + i] = wheels[i].IsDrivingWheel ? 1f : 0f;
            bool anyDriven = false; for (int i = 0; i < wc; i++) if (p[82 + i] > 0.5f) anyDriven = true;
            if (!anyDriven) for (int i = 0; i < wc; i++) p[82 + i] = 1f;
            if (player || s.FrontDrive > 0.05f && s.FrontDrive < 0.95f)
            {   // our layout wins over GTA's flags (AWD / RWD conversions, real drive layouts)
                for (int i = 0; i < wc && i < wheels.Length; i++)
                {
                    bool front = IsFront(wheels[i]);
                    p[82 + i] = front ? (p[42] > 0.02f ? 1f : 0f) : (p[42] < 0.98f ? 1f : 0f);
                }
            }
            // tyre temperature / pressure / alignment / wheel and tyre masses
            float amb = WorldSim.Weather.Wetness > 0.3f ? 14f : 22f;
            p[188] = amb; p[189] = t.TOpt; p[190] = t.TWin; p[191] = t.Relax;
            float coldOpt = t.POpt * (amb + 273f) / (amb + 273f + (t.TOpt - amb) * 0.8f);
            p[192] = player ? 30f + 0.4f * Vehicles.Setup.TuneValue(rec, 0) : coldOpt;
            p[193] = player ? 30f + 0.4f * Vehicles.Setup.TuneValue(rec, 1) : coldOpt;
            p[194] = t.POpt;
            bool sporty = kind == "Super" || kind == "Sports" || kind == "Muscle";
            const float D = 0.017453f;
            p[195] = ((sporty ? -1.0f : -0.5f) + (player && Vehicles.Setup.CanCamber(rec) ? rec.CamberF : 0f)) * D;
            p[196] = ((sporty ? -0.8f : -0.3f) + (player && Vehicles.Setup.CanCamber(rec) ? rec.CamberR : 0f)) * D;
            p[197] = (5.5f + 0.15f * Vehicles.Setup.TuneValue(rec, 6)) * D;
            p[198] = 0.05f * Vehicles.Setup.TuneValue(rec, 5) * D;
            p[199] = wc > 4 ? 110f : heavy ? 60f : s.Bike ? 15f : 38f;
            p[200] = (wc > 4 ? 800000f : heavy ? 330000f : 220000f) * (L.Gear.TyreR / 0.33f);
            p[201] = kind == "Super" ? 0.5f : sporty ? 0.4f : 0.25f;
            p[202] = t.ColdLoss; p[203] = t.HotLoss;
            p[204] = 0.65f * t.OffroadLoss; p[205] = player && cfg.DevMode ? 1f : 0f; p[206] = L.AeroFront;
            // real roll-centre heights (m above the ground) by suspension type
            float rcF = kind == "Super" ? 0.04f : sporty ? 0.07f : heavy ? 0.15f : 0.06f, rcR = kind == "Super" ? 0.08f : kind == "Muscle" ? 0.25f : sporty ? 0.11f : heavy ? 0.28f : 0.12f;
            if (s.Year < 1975) { rcF += 0.03f; rcR = Math.Max(rcR, 0.25f); }          // old cars: live rear axles
            float rh = 0.009f * Vehicles.Setup.TuneValue(rec, 11);                       // ride height (0.9 cm per step) moves the roll centres with it
            p[207] = Math.Max(0.0f, rcF + rh * 1.5f); p[208] = Math.Max(0.0f, rcR + rh * 1.5f);
            p[209] = cfg.TyreTemps ? 1f : 0f;
            // body inertia (real cars): yaw radius of gyration against half the wheelbase (mid-engine cars carry their mass
            // inside the wheelbase, front-engined ones and trucks hang it over the axles), roll radius of gyration against the track
            bool mid = s.Layout == "MR" || s.Layout == "AWD-M";
            p[210] = wc > 4 ? 1.25f : mid ? 0.9f : s.Layout == "RR" ? 1.02f : heavy ? 1.12f : kind == "Muscle" || kind == "Sedans" ? 1.06f : 1.0f;
            p[211] = wc > 4 ? 0.45f : heavy ? 0.42f : kind == "Super" ? 0.34f : sporty ? 0.36f : 0.38f;
            // ---- the vehicle's spec sheet: its real chassis, suspension, brakes, differentials and tyres (upgrades on top)
            var sh = s.Sheet;
            if (sh != null && sh.suspension != null && sh.suspension.front != null)
            {
                var sF = sh.suspension.front; var sR = sh.suspension.rear ?? sF;
                float lift = 0.08f * level + (coil ? 0.15f : 0f);
                if (sF.rideHz > 0.3f)
                {
                    p[51] = (sF.rideHz + lift) * (float)Math.Sqrt(Math.Max(0.3f, 1f + 0.045f * Vehicles.Setup.TuneValue(rec, 9)));
                    p[52] = (sR.rideHz + lift) * (float)Math.Sqrt(Math.Max(0.3f, 1f + 0.045f * Vehicles.Setup.TuneValue(rec, 10)));
                    float dz = coil ? 1.1f : 1f;
                    if (sF.damping != null) { p[53] = sF.damping.bumpLow * dz * bump; p[54] = sF.damping.bumpHigh * dz * bump; p[55] = sF.damping.reboundLow * dz * reb; p[56] = sF.damping.reboundHigh * dz * reb; p[59] = sF.damping.kneeMs > 0.02f ? sF.damping.kneeMs : 0.15f; }
                    float barK = (1f + 0.1f * level) * (bars ? 1.15f : 1f) * (1f + 0.045f * (Vehicles.Setup.TuneValue(rec, 7) + Vehicles.Setup.TuneValue(rec, 8)) / 2f);
                    float aF = sF.arb != null && sF.arb.fitted ? sF.arb.ratioToSprings : bars ? 0.25f : 0f, aR = sR.arb != null && sR.arb.fitted ? sR.arb.ratioToSprings : bars ? 0.15f : 0f;
                    float sp = 1f + 0.04f * (Vehicles.Setup.TuneValue(rec, 7) - Vehicles.Setup.TuneValue(rec, 8));
                    p[57] = aF * barK * sp; p[58] = aR * barK / sp;
                }
                p[64] = sF.antiPct; p[65] = sR.antiPct;
                p[66] = sF.travelBumpM * (coil ? 0.85f : 1f); p[67] = sR.travelBumpM * (coil ? 0.85f : 1f);
                p[195] = (sF.camberDeg + (player && Vehicles.Setup.CanCamber(rec) ? rec.CamberF : 0f)) * D;   // the fitment camber is the real one
                p[196] = (sR.camberDeg + (player && Vehicles.Setup.CanCamber(rec) ? rec.CamberR : 0f)) * D;
                if (sF.casterDeg > 0.5f) p[197] = (sF.casterDeg + 0.15f * Vehicles.Setup.TuneValue(rec, 6)) * D;
                p[198] = (sF.toeDeg + 0.05f * Vehicles.Setup.TuneValue(rec, 5)) * D;
                p[207] = Math.Max(0.0f, sF.rollCentreM + rh * 1.5f); p[208] = Math.Max(0.0f, sR.rollCentreM + rh * 1.5f);
            }
            if (sh != null && sh.chassis != null && sh.chassis.inertia != null && sh.chassis.inertia.yawDI > 0.3f) { p[210] = sh.chassis.inertia.yawDI; p[211] = sh.chassis.inertia.rollK; }
            if (sh != null && sh.brakes != null && sh.brakes.front != null)
            {   // brake force at the tyres from the real discs and calipers; the brake upgrades and the bias tune on top
                float rF = L.TyreF != null ? L.TyreF.Radius : L.Gear.TyreR, rR = L.TyreR != null ? L.TyreR.Radius : L.Gear.TyreR, n = s.Bike ? 1f : 2f;
                float fF = sh.brakes.front.torqueNm * n / rF, fR = sh.brakes.rear.torqueNm * n / rR;
                // the spec torque is the calipers at a moderate line pressure; a real brake system can lock the tyres (ABS era:
                // ~1.3 g of brake capacity, older ~1.1 g), the upgrades add on top
                float floorG = s.Bike ? 1.1f : wc > 4 ? 0.9f : s.Year >= 1985 ? 1.3f : 1.1f;
                p[24] = Math.Max(fF + fR, m * g * floorG) * (1f + 0.08f * brakeLvl) * (player ? 1f + 0.03f * Vehicles.Setup.TuneValue(rec, 17) : 1f);
                p[43] = Math.Max(0.3f, Math.Min(0.85f, fF / Math.Max(1f, fF + fR) + (player ? 0.015f * Vehicles.Setup.TuneValue(rec, 16) : 0f)));
            }
            if (sh != null && sh.drivetrain != null && sh.drivetrain.diffs != null && !diff)
            {   // the factory differentials (the shop's LSD replaces them)
                var dd = sh.drivetrain.diffs; var da = s.FrontDrive >= 0.95f ? dd.F : dd.R;
                if (da != null) { p[26] = da.preloadNm; p[27] = da.lockPower; p[28] = da.lockCoast; }
                if (dd.C != null) { p[29] = Math.Max(20f, dd.C.preloadNm); p[30] = dd.C.lockPower; }
            }
            if (L.TyreF != null && L.TyreR != null)
            {   // tyre construction per axle (staggered sizes)
                p[4] = L.TyreF.By; p[5] = L.TyreF.Cy; p[6] = L.TyreF.Ey; p[191] = L.TyreF.Relax; p[200] = L.TyreF.Kt;
                p[46] = L.TyreR.By; p[47] = L.TyreR.Ey; p[48] = L.TyreR.Kt; p[49] = L.TyreR.Relax; p[68] = L.TyreR.MuY / Math.Max(0.1f, L.TyreF.MuY);
                if (sh != null && sh.tyres != null) { p[199] = sh.tyres.unsprungFrontKg; p[69] = sh.tyres.unsprungRearKg; }
            }
            {   // sliding grip floor: road tyres let go progressively, drift tyres keep their easy, steady slide
                bool driftT = t.Id == Tyres.Drift || (L.TyreR != null && L.TyreR.Compound == "drift");
                p[247] = driftT ? 0.82f : 0.88f;
            }
            // ---- own gearbox (real type, shift time), brake heat, steering geometry, crash damage
            string bx = sh != null && sh.drivetrain != null && sh.drivetrain.gearbox != null ? sh.drivetrain.gearbox.type ?? "" : s.Year < 1985 ? "automatic" : "automatic";
            int bt = bx == "manual" ? 1 : bx == "automatic" ? 2 : bx == "dual-clutch" ? 3 : bx == "sequential" ? 4 : bx == "automated manual" ? 5 : bx == "CVT" ? 6 : bx == "single-speed" ? 7 : 2;
            p[212] = cfg.OwnGearbox && cfg.NativePhysics && !s.Bike && L.Gear.Gears >= 1 ? 1f : 0f;
            if (player && (Vehicles.Setup.Has(rec, "gearbox") || Vehicles.Setup.Has(rec, "gearbox2"))) bt = 4;   // manual swap: the race gearbox is a sequential manual
            p[213] = bt; if (player) PlayerBox = bt;
            float shMs = sh != null && sh.drivetrain != null && sh.drivetrain.gearbox != null && sh.drivetrain.gearbox.shiftMs > 0 ? sh.drivetrain.gearbox.shiftMs : bt == 3 ? 120 : bt == 4 ? 70 : bt == 5 ? 180 : bt == 1 ? 350 : 280;
            if (player && Vehicles.Setup.Has(rec, "gearbox")) shMs *= 0.6f;                          // race gearbox: quicker shifts
            if (player) shMs *= 1f - 0.2f * Vehicles.Setup.Level(rec, "clutch");   // sport / race clutch
            p[214] = shMs / 1000f; p[215] = 2.0f; p[216] = 0f; p[217] = L.Engine.PeakHpRpm;
            if (bt == 6) { p[218] = L.Gear.Final * 2.4f; p[219] = L.Gear.Final * 0.45f; }
            p[220] = cfg.BrakeHeat ? 1f : 0f; p[229] = player ? Draft : 0f; p[244] = cfg.TyreWear ? 1f : 0f;
            // ride height (coilovers): the body sits lower on its springs (+ = lower, m); spacers widen the track (m per side)
            bool adj = coil || Vehicles.Setup.Has(rec, "driftsusp") || Vehicles.Setup.Has(rec, "offroadsusp");
            float lower = player && adj ? -0.009f * Vehicles.Setup.TuneValue(rec, 11) : 0f;
            if (player && Vehicles.Setup.Has(rec, "offroadsusp")) lower -= 0.06f;                      // rally: sits higher
            if (player && Vehicles.Setup.Has(rec, "driftsusp")) lower += 0.015f;                       // drift: a touch lower
            float air = player && Vehicles.Setup.Has(rec, "airride") ? Vehicles.Setup.AirState * Math.Max(0f, rec.AirDropCm) / 100f : 0f;
            lower += air;
            if (air > 0f) { float cam = -air * 100f * rec.AirCamberPerCm * D; p[195] += cam; p[196] += cam; }   // air ride: the wheels lean in as it drops
            p[240] = lower; p[241] = lower;
            if (player && Vehicles.Setup.Has(rec, "offroadsusp")) { p[51] *= 0.85f; p[52] *= 0.85f; p[66] *= 1.4f; p[67] *= 1.4f; }
            p[242] = player && Vehicles.Setup.CanSpace(rec) ? Math.Max(0f, rec.TrackF) / 100f : 0f;
            p[243] = player && Vehicles.Setup.CanSpace(rec) ? Math.Max(0f, rec.TrackR) / 100f : 0f;
            if (sh != null && sh.brakes != null && sh.brakes.front != null)
            {
                Func<SpecBrake, float> disc = br => { float d = br.sizeMm > 100 ? br.sizeMm : 300; string ty = br.type ?? ""; float dm = 9e-5f * d * d; return ty.StartsWith("carbon") ? dm * 0.5f : ty.StartsWith("solid") ? dm * 0.7f : ty == "drum" ? dm * 1.6f : dm; };
                p[222] = disc(sh.brakes.front) * Math.Max(1, sh.brakes.front.count); p[223] = disc(sh.brakes.rear) * Math.Max(1, sh.brakes.rear.count);
                bool carbon = (sh.brakes.front.type ?? "").StartsWith("carbon");
                p[221] = carbon ? 950f : sh.brakes.padMu >= 0.45f ? 780f : sh.brakes.padMu >= 0.42f ? 700f : 640f;
            }
            else { p[221] = 640f; p[222] = 9f; p[223] = 7f; }
            if (player && brakeLvl > 0) { p[221] += 70f * brakeLvl; p[222] *= 1f + 0.12f * brakeLvl; p[223] *= 1f + 0.12f * brakeLvl; }   // bigger discs, race pads
            if (player) BrakeFadeC = p[221];   // bigger, better-cooled brakes
            string chr = sh != null ? sh.character ?? "" : "";
            p[224] = chr == "race" || chr == "drift" ? 0f : chr == "sport" || chr == "super" || chr == "hyper" ? 0.35f : 0.6f;
            Func<string, float> camGain = c2 => c2 == "MS" ? 0.35f : c2 == "DW" ? 0.6f : c2 == "ML" ? 0.5f : c2 == "PR" ? 0.7f : c2 == "SA" ? 0.4f : c2 == "TB" || c2 == "TA" ? 0.1f : c2 == "SW" ? 1.2f : 0f;
            if (sh != null && sh.suspension != null && sh.suspension.front != null)
            {
                p[225] = camGain(sh.suspension.front.code); p[226] = camGain(sh.suspension.rear != null ? sh.suspension.rear.code : "");
                p[227] = sh.suspension.front.code == "MS" ? 0.03f : sh.suspension.front.code == "LA" || sh.suspension.front.code == "LL" ? 0.0f : 0.015f;
            }
            if (player)
            {   // crash damage: a hit wheel loses its alignment
                for (int i = 0; i < wc && i < 10; i++)
                {
                    float hp = i < wheels.Length ? wheels[i].Health : 1000f;
                    if (hp >= 0f && hp < 990f) p[230 + i] = (1000f - hp) / 1000f * 0.035f * (i % 2 == 0 ? 1f : -1f);
                }
            }
            // torque curves: full load and off-boost
            for (int i = 0; i < CurveN; i++) { p[92 + i] = L.Engine.Full[i]; p[92 + CurveN + i] = L.Engine.NoBoost[i]; }
            if (L.Engine.Ind == Induction.Supercharged)
                for (int i = 0; i < CurveN; i++) { float r = L.Engine.MaxRpm * i / (CurveN - 1); p[92 + i] -= L.Engine.Full[i] * L.Engine.ScLoss * (r / s.Redline) * (r / s.Redline) * 0.5f; }
            if (!player) { if (paramCache.Count > 400) paramCache.Clear(); paramCache[key] = p; }
            return p;
        }
        private static bool IsFront(VehicleWheel w)
        {
            try { var a = w.MemoryAddress; if (a == IntPtr.Zero) return false; return BitConverter.ToSingle(BitConverter.GetBytes(Marshal.ReadInt32(a + 0x140)), 0) >= 0f; } catch { return false; }
        }

        public static void Off()
        {
            if (reg.Count == 0 && models.Count == 0 && !PlayerActive) return;
            try { if (avail == 1) MCP_VehDropAll(); } catch { }
            reg.Clear(); Rivals.Clear(); RacerCompound.Clear(); power.Clear();
            foreach (var k in new List<int>(models.Keys)) ReleaseModel(k);
            PlayerActive = false; playerHandle = 0; playerAddr = 0; Count = 0; TcsOn = AbsOn = EscOn = false; Rpm = 0f;
        }
    }
}
