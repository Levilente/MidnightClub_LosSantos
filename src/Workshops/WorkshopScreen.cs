using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Text.RegularExpressions;
using GTA;
using GTA.Math;
using GTA.Native;
using GTA.UI;
using MidnightClub.Core;
using MidnightClub.Economy;
using MidnightClub.Persistence;
using MidnightClub.UI;
using MidnightClub.Vehicles;
using Control = GTA.Control;
using Font = GTA.UI.Font;
using Keys = System.Windows.Forms.Keys;

namespace MidnightClub.Workshops
{
    /// <summary>Workshop UI: performance (engine, brakes, gearbox, suspension, turbo, Midnight Club ECU tune,
    /// drift tyres), body parts, wheels, respray, lights, tint, livery, repair. Every option previews live
    /// while highlighted and reverts if you back out without buying. All upgrades are real game mods
    /// with real handling/power effects.</summary>
    public sealed class WorkshopScreen
    {
        private readonly WorkshopDefinition w;
        private readonly VehicleManager vehicles;
        private readonly VehicleRegistry registry;
        private readonly SaveManager saves;
        private readonly TransactionManager money;
        private readonly MenuStack menus = new MenuStack();
        private Vehicle car; private OwnedVehicle rec; private VehicleInfo info;
        private Camera cam; private float orbit = 35f, userYaw, userPitch; private string focus = "default", lastFocus = "default";
        private bool done; private string note; private int noteUntil;
        private long bp;

        private static readonly Color Orange = Color.FromArgb(255, 255, 170, 40);
        private static readonly Color Panel = Color.FromArgb(205, 8, 6, 16);

        public WorkshopScreen(WorkshopDefinition w, VehicleManager vehicles, VehicleRegistry registry, SaveManager saves, TransactionManager money)
        {
            this.w = w; this.vehicles = vehicles; this.registry = registry; this.saves = saves; this.money = money;
        }

        public void Run()
        {
            car = vehicles.Current; rec = vehicles.CurrentRecord;
            if (car == null || !car.Exists() || rec == null) return;
            info = rec.ModelHash != 0 ? registry.Get(rec.ModelHash) : registry.Get(rec.Model);
            bp = info != null ? info.BasePrice : 20000;
            if (Cameras.CameraSystem.Instance != null) Cameras.CameraSystem.Instance.Release();
            Screen.FadeOut(300); Script.Wait(350);
            car.Mods.InstallModKit();
            Function.Call(Hash.FREEZE_ENTITY_POSITION, car, true);
            car.IsEngineRunning = true;
            cam = Camera.Create(ScriptedCameraNameHash.DefaultScriptedCamera, car.Position, Vector3.Zero, 50f, true, EulerRotationOrder.YXZ);
            Function.Call(Hash.RENDER_SCRIPT_CAMS, true, false, 0, true, false, 0);
            Function.Call(Hash.DISPLAY_RADAR, false);
            TakeSnapshot();
            BuildTabs();
            menus.CustomRenderer = DrawShop;
            OpenTab(w.Specialty != null && w.Id == "lsc_lamesa" ? 0 : Math.Max(0, Math.Min(5, 1)));
            shopCardUntil = Game.GameTime + 6000;
            Screen.FadeIn(300);
            try
            {
                while (!done && car.Exists())
                {
                    Game.DisableAllControlsThisFrame();
                    foreach (var c in new[] { Control.FrontendUp, Control.FrontendDown, Control.FrontendLeft, Control.FrontendRight, Control.FrontendAccept, Control.FrontendCancel, Control.FrontendLb, Control.FrontendRb })
                        Game.EnableControlThisFrame(c);
                    UI.Theme.FullscreenFrame();
                    TabInput();
                    if (!menus.IsOpen) done = true; else menus.Tick();
                    if (FitmentManager.Instance != null) FitmentManager.Instance.Tick();
                    Orbit();
                    Script.Wait(0);
                }
            }
            finally
            {
                Screen.FadeOut(300); Script.Wait(350);
                if (car.Exists()) { try { RestoreSnapshot(); } catch { } vehicles.Capture(); Function.Call(Hash.FREEZE_ENTITY_POSITION, car, false); }
                saves.Save();
                Function.Call(Hash.RENDER_SCRIPT_CAMS, false, false, 0, true, false, 0);
                Function.Call(Hash.DISPLAY_RADAR, true);
                if (cam != null) { cam.IsActive = false; cam.Delete(); }
                Screen.FadeIn(400);
            }
        }

        // ------------------------------------------------------------------ menus
        // ------------------------------------------------------------------ installed snapshot & previews
        // Everything you highlight is shown on the car (and in the stat card as green/red against what is fitted);
        // only buying makes it stick. The snapshot is what is actually installed.
        private readonly Dictionary<int, int> instMods = new Dictionary<int, int>();
        private readonly HashSet<int> instToggles = new HashSet<int>();
        private VehicleWheelType instWheelType; private int instTint;
        private int pvCompound = -1, pvEcu = -1, pvNos = -1;

        private void TakeSnapshot()
        {
            instMods.Clear(); instToggles.Clear();
            for (int t = 0; t <= 48; t++) if (t < 17 || t > 22) instMods[t] = Function.Call<int>(Hash.GET_VEHICLE_MOD, car, t);
            foreach (int t in new[] { 18, 20, 22 }) if (Function.Call<bool>(Hash.IS_TOGGLE_MOD_ON, car, t)) instToggles.Add(t);
            instWheelType = car.Mods.WheelType; instTint = Function.Call<int>(Hash.GET_VEHICLE_WINDOW_TINT, car);
        }

        private void RestoreSnapshot()
        {
            if (car.Mods.WheelType != instWheelType) car.Mods.WheelType = instWheelType;
            foreach (var kv in instMods) if (Function.Call<int>(Hash.GET_VEHICLE_MOD, car, kv.Key) != kv.Value && (kv.Value < 0 || kv.Value < Function.Call<int>(Hash.GET_NUM_VEHICLE_MODS, car, kv.Key))) Function.Call(Hash.SET_VEHICLE_MOD, car, kv.Key, kv.Value, (kv.Key == 23 || kv.Key == 24) && rec.LetteredTyres);
            foreach (int t in new[] { 18, 20, 22 }) if (Function.Call<bool>(Hash.IS_TOGGLE_MOD_ON, car, t) != instToggles.Contains(t)) Function.Call(Hash.TOGGLE_VEHICLE_MOD, car, t, instToggles.Contains(t));
            if (!Bike) { Function.Call(Hash.SET_VEHICLE_WINDOW_TINT, car, instTint); Function.Call(Hash.SET_DRIFT_TYRES, car, false); }   // motorcycles: no windows, no GTA drift tyres
            pvCompound = pvEcu = pvNos = -1;
        }

        // ------------------------------------------------------------------ tabs (GTA VI mod shop layout)
        private static readonly string[] TabNames = { "PRO BUILDS", "COSMETICS", "BODYWORK", "PERFORMANCE", "WHEELS", "INTERIOR", "TUNING" };
        private Menu[] tabs; private int curTab; private int shopCardUntil;

        private void BuildTabs()
        {
            // a motorcycle can't use car-only parts: anything bought before this fix is taken off and paid back
            if (Bike && rec != null && rec.Parts != null)
                foreach (var p in Setup.Parts.Where(x => Setup.CarOnly.Contains(x.Id) && rec.Parts.Contains(x.Id)).ToList())
                {
                    rec.Parts.Remove(p.Id);
                    money.Earn(p.Price, 0, "workshop", "Refund: " + p.Name + " doesn't fit a motorcycle (" + Title() + ")", "bikerefund:" + rec.Id + ":" + p.Id + ":" + DateTime.UtcNow.Ticks);
                    UI.Toast.Post("~g~Refunded~s~ " + p.Name + ": $" + p.Price.ToString("N0") + " (motorcycles can't take it).");
                }
            tabs = new[] { ProBuilds(), Cosmetics(), Body(), Performance(), Wheels(), Interior(), TuningTab() };
            for (int i = 0; i < tabs.Length; i++) { tabs[i].Tab = i; tabs[i].OnBack = () => done = true; }
        }

        private void OpenTab(int t)
        {
            RestoreSnapshot();
            curTab = (t + tabs.Length) % tabs.Length;
            menus.Open(tabs[curTab]);
            menus.CustomRenderer = DrawShop;
        }

        private void TabInput()
        {
            if (menus.Depth != 1) return;
            int d = UI.Input.TabDelta();
            if (d != 0) { OpenTab(curTab + d); Function.Call(Hash.PLAY_SOUND_FRONTEND, -1, "NAV_LEFT_RIGHT", "HUD_FRONTEND_DEFAULT_SOUNDSET", true); }
        }

        /// <summary>Specialty discount: -15 % on the shop's specialty tab.</summary>
        private long Disc(long price, int tab) { return w.DiscountTab == tab ? PricingEngine.Round(price * 0.85) : price; }

        private Menu Cosmetics()
        {
            var m = new Menu("Cosmetics", Title());
            m.OnOpen = () => { focus = "default"; curTab = 1; };
            if (Condition() < 99)
                m.Add(new MenuItem("Repair", () => Repair()) { Value = () => Condition() >= 99 ? "~g~DONE" : "$" + RepairCost().ToString("N0"), Description = () => "Condition " + Condition() + "%." });
            m.Add(new MenuItem("Respray", () => menus.Push(Respray())));
            if (Function.Call<int>(Hash.GET_VEHICLE_LIVERY_COUNT, car) > 0) m.Add(new MenuItem("Liveries", () => menus.Push(Livery())));
            m.Add(new MenuItem("Window tint", () => menus.Push(Tint())));
            m.Add(Toggle("Xenon lights", 22, Disc(1200, 1)));
            m.Add(new MenuItem("Plates", () => menus.Push(Plates())));
            m.Add(new MenuItem("Build sheet", () => menus.Push(BuildSheet())) { Description = () => "Spent on this car: $" + rec.Stats.CustomizationSpent.ToString("N0") + ", " + rec.Stats.ModificationCount + " modifications." });
            return m;
        }

        private Menu Plates()
        {
            string[] names = { "Blue on white 1", "Yellow on black", "Yellow on blue", "Blue on white 2", "Blue on white 3", "Yankton" };
            int installed = Function.Call<int>(Hash.GET_VEHICLE_NUMBER_PLATE_TEXT_INDEX, car);
            var m = new Menu("Plates", Title()) { IsShopList = true };
            m.OnOpen = () => focus = "rear";
            m.OnHighlight = i => Function.Call(Hash.SET_VEHICLE_NUMBER_PLATE_TEXT_INDEX, car, i);
            m.OnBack = () => { Function.Call(Hash.SET_VEHICLE_NUMBER_PLATE_TEXT_INDEX, car, installed); menus.Pop(); };
            long price = Disc(400, 1);
            for (int i = 0; i < names.Length; i++)
            {
                int t = i;
                m.Add(new MenuItem(names[t], () => { if (t == installed || !Pay(price, "plates")) return; installed = t; Bought("Plates: " + names[t], price); })
                { Value = () => t == installed ? "~g~CURRENT" : "$" + price.ToString("N0") });
            }
            m.Selected = Math.Max(0, Math.Min(names.Length - 1, installed));
            return m;
        }

        private Menu Interior()
        {
            var m = new Menu("Interior", Title());
            if (Bike) { m.OnOpen = () => { focus = "side"; curTab = 5; }; m.Add(new MenuItem("Motorcycles have no interior") { Enabled = false }); return m; }
            m.OnOpen = () => { focus = "interior"; curTab = 5; };
            var names = new Dictionary<int, string> { { 27, "Trim" }, { 28, "Ornaments" }, { 29, "Dashboard" }, { 30, "Dials" }, { 31, "Door speakers" }, { 32, "Seats" }, { 33, "Steering wheel" }, { 34, "Shifter" }, { 35, "Plaques" }, { 36, "Speakers" }, { 37, "Trunk" } };
            foreach (var kv in names)
            {
                if (Function.Call<int>(Hash.GET_NUM_VEHICLE_MODS, car, kv.Key) <= 0) continue;
                string f = kv.Key == 33 ? "int_steer" : kv.Key == 30 ? "int_dials" : kv.Key == 35 ? "int_plaque" : kv.Key == 34 ? "int_shifter" : kv.Key == 32 ? "int_seats"
                         : kv.Key == 31 ? "int_door" : kv.Key == 29 || kv.Key == 28 ? "int_dash" : kv.Key == 36 || kv.Key == 37 ? "rear" : "interior";
                AddModMenu(m, kv.Value, kv.Key, 0.007, f, cosmetic: true);
            }
            m.Add(new MenuItem("Interior colour", () => menus.Push(ColorList("Interior", () => { var o = new OutputArgument(); Function.Call(Hash.GET_VEHICLE_EXTRA_COLOUR_5, car, o); return o.GetResult<int>(); }, c => Function.Call(Hash.SET_VEHICLE_EXTRA_COLOUR_5, car, c), 600))));
            m.Add(new MenuItem("Dashboard colour", () => menus.Push(ColorList("Dashboard", () => { var o = new OutputArgument(); Function.Call(Hash.GET_VEHICLE_EXTRA_COLOUR_6, car, o); return o.GetResult<int>(); }, c => Function.Call(Hash.SET_VEHICLE_EXTRA_COLOUR_6, car, c), 500))));
            return m;
        }

        // ------------------------------------------------------------------ pro builds
        private sealed class Build { public string Name, Desc; public int Engine, Brakes, Gearbox, Susp, Ecu, Nos, Compound = -1, Tint = -1; public bool Turbo, Xenon; public VehicleWheelType? Wheels; }

        private List<Build> Builds()
        {
            var l = new List<Build>
            {
                new Build { Name = "Street Build", Desc = "Engine 2, brakes 2, gearbox 2, sport tyres, light tint. A quick, honest daily.", Engine = 2, Brakes = 2, Gearbox = 2, Susp = 1, Compound = 1, Tint = 3 },
                new Build { Name = "Performance Build", Desc = "Engine 3, brakes 3, gearbox 3, suspension 2, turbo, semi-slicks, ECU stage 1.", Engine = 3, Brakes = 3, Gearbox = 3, Susp = 2, Turbo = true, Compound = 2, Ecu = 1 },
            };
            switch (w.Specialty)
            {
                case "Retro": l.Add(new Build { Name = "Retro Build", Desc = "Period wheels, chrome-friendly tint, engine 2 and a sorted chassis.", Engine = 2, Brakes = 2, Susp = 1, Tint = 4, Wheels = VehicleWheelType.Muscle }); break;
                case "Luxury": l.Add(new Build { Name = "Executive Build", Desc = "High-end wheels, limo tint, xenons, smooth gearbox and brakes.", Brakes = 3, Gearbox = 3, Xenon = true, Tint = 5, Wheels = VehicleWheelType.HighEnd }); break;
                case "Tuner": l.Add(new Build { Name = "Street Racer Build", Desc = "Tuner wheels, turbo, engine 3, drift compound, xenons, dark tint.", Engine = 3, Gearbox = 2, Turbo = true, Compound = 4, Xenon = true, Tint = 2, Wheels = VehicleWheelType.Tuner }); break;
                case "Racing": l.Add(new Build { Name = "Track Build", Desc = "Everything maxed, race slicks, ECU stage 3, nitrous stage 1.", Engine = 4, Brakes = 3, Gearbox = 3, Susp = 3, Turbo = true, Compound = 3, Ecu = 3, Nos = 1 }); break;
                case "Muscle": l.Add(new Build { Name = "Muscle Build", Desc = "Engine maxed, turbo, ECU stage 2, muscle wheels. Straight-line monster.", Engine = 4, Gearbox = 2, Turbo = true, Ecu = 2, Wheels = VehicleWheelType.Muscle }); break;
                case "Off-road": l.Add(new Build { Name = "Overland Build", Desc = "Off-road wheels, engine 2, brakes 2, stock-height suspension for travel.", Engine = 2, Brakes = 2, Gearbox = 1, Wheels = VehicleWheelType.Offroad }); break;
                case "Lowrider": l.Add(new Build { Name = "Lowrider Build", Desc = "Lowrider wheels, lowered suspension, xenons, limo tint.", Susp = 4, Xenon = true, Tint = 5, Wheels = VehicleWheelType.Lowrider }); break;
            }
            if (Bike) foreach (var b in l) { b.Wheels = null; b.Tint = -1; if (b.Compound == 4) b.Compound = 1; }   // motorcycles: bike wheels, no windows, no drift compound
            return l;
        }

        private long BuildPrice(Build b)
        {
            long p = 0;
            Func<int, double, long> perf = (lv, f) => lv <= 0 ? 0 : PricingEngine.Round((800 + bp * f) * lv);
            p += perf(b.Engine, 0.06) + perf(b.Brakes, 0.03) + perf(b.Gearbox, 0.045) + perf(b.Susp, 0.03);
            if (b.Turbo) p += 2500 + bp * 8 / 100;
            if (b.Ecu > 0) p += PricingEngine.Round((1500 + bp * 0.05) * b.Ecu);
            if (b.Nos > 0) p += PricingEngine.Round((4000 + bp * 0.03) * b.Nos);
            if (b.Compound > 0) p += b.Compound == 4 ? 3000 : PricingEngine.Round(1500 * b.Compound + bp * 0.012 * b.Compound);
            if (b.Wheels.HasValue) p += PricingEngine.Round(500 + bp * 0.008);
            if (b.Xenon) p += 1200; if (b.Tint >= 0) p += 300;
            return Disc(PricingEngine.Round(p * 0.9), 0);
        }

        private Menu ProBuilds()
        {
            var m = new Menu("Pro Builds", Title()) { IsShopList = true };
            m.OnOpen = () => { focus = "default"; curTab = 0; };
            foreach (var b in Builds())
            {
                var bb = b;
                m.Add(new MenuItem(bb.Name, () =>
                {
                    long price = BuildPrice(bb);
                    RestoreSnapshot();
                    if (!Pay(price, bb.Name)) return;
                    ApplyBuild(bb, false);
                    Bought(bb.Name, price);
                })
                {
                    Value = () => "$" + BuildPrice(bb).ToString("N0"), Description = () => bb.Desc + " 10% cheaper than buying the parts one by one.",
                    OnPreview = () => { RestoreSnapshot(); ApplyBuild(bb, true); },
                    OnUnpreview = () => RestoreSnapshot()
                });
            }
            return m;
        }

        private void ApplyBuild(Build b, bool preview)
        {
            Action<int, int> mod = (type, lv) => { if (lv <= 0) return; int n = Function.Call<int>(Hash.GET_NUM_VEHICLE_MODS, car, type); if (n > 0) Function.Call(Hash.SET_VEHICLE_MOD, car, type, Math.Min(n - 1, lv - 1), false); };
            mod(11, b.Engine); mod(12, b.Brakes); mod(13, b.Gearbox); mod(15, b.Susp);
            if (b.Turbo)
            {
                Function.Call(Hash.TOGGLE_VEHICLE_MOD, car, 18, true);
                if (!preview && Physics.Engine.TurboStage(rec) == 0 && Physics.Engine.ScStage(rec) == 0 && Physics.RealData.For(car).Ind == Physics.Induction.NA) { if (rec.Parts == null) rec.Parts = new List<string>(); rec.Parts.Add("turbo1"); }
            }
            if (b.Xenon) Function.Call(Hash.TOGGLE_VEHICLE_MOD, car, 22, true);
            if (b.Tint >= 0) Function.Call(Hash.SET_VEHICLE_WINDOW_TINT, car, b.Tint);
            if (preview)
            {
                if (b.Ecu > rec.EcuLevel) pvEcu = b.Ecu;
                if (b.Nos > rec.NosLevel) pvNos = b.Nos;
                if (b.Compound >= 0) { pvCompound = b.Compound; Function.Call(Hash.SET_DRIFT_TYRES, car, false); }
            }
            else
            {
                if (b.Ecu > rec.EcuLevel) { rec.EcuLevel = b.Ecu; Function.Call(Hash.SET_VEHICLE_CHEAT_POWER_INCREASE, car, 1f + 0.06f * b.Ecu); }
                if (b.Nos > rec.NosLevel) rec.NosLevel = b.Nos;
                if (b.Compound >= 0) { rec.TyreCompound = b.Compound; Function.Call(Hash.SET_DRIFT_TYRES, car, false); }
            }
            if (b.Wheels.HasValue && car.Mods.AllowedWheelTypes.Contains(b.Wheels.Value))
            {
                car.Mods.WheelType = b.Wheels.Value;
                int n = Function.Call<int>(Hash.GET_NUM_VEHICLE_MODS, car, 23);
                if (n > 0) Function.Call(Hash.SET_VEHICLE_MOD, car, 23, new Random(car.Model.Hash).Next(n), rec.LetteredTyres);
            }
        }

        // Performance: every upgrade lives in the category it belongs to (engine, induction, drivetrain, suspension,
        // brakes, tyres & aero). Race parts are not a separate list any more.
        private Menu Performance()
        {
            var m = new Menu("Performance", Title());
            m.OnOpen = () => { focus = "default"; curTab = 3; };
            Func<string[], string> lv = fams => { int n = fams.Sum(f => f == "exh" ? (Setup.Has(rec, "pipe") ? 3 : Setup.Level(rec, "exh")) : Setup.Level(rec, f)); return n == 0 ? "Stock" : n + " upgrade" + (n == 1 ? "" : "s"); };
            // Forza Horizon's upgrade shop: engine, platform & handling, drivetrain, aero, conversion (tyres and rims: Wheels tab)
            m.Add(new MenuItem("Engine", () => menus.Push(PerfCat("Engine", "front", c =>
            {
                c.Add(PathItem("Intake", "intake")); c.Add(PathItem("Fuel system", "fuel")); c.Add(PathItem("Ignition", "ign"));
                c.Add(PathItem("Exhaust", "exh", "pipe"));
                c.Add(PathItem("Camshaft", "cam")); c.Add(PathItem("Valves", "valves")); c.Add(PathItem("Displacement", "disp")); c.Add(PathItem("Pistons & compression", "pistons"));
                c.Add(PathItem("Intercooler", "ic")); c.Add(PathItem("Oil cooling", "oil")); c.Add(PathItem("Flywheel", "fly"));
                c.Add(new MenuItem("ECU tune", () => menus.Push(Ecu())) { Value = () => rec.EcuLevel == 0 ? "Stock" : "Stage " + rec.EcuLevel, Description = () => "Remapped engine management: about +3% torque per stage on a naturally aspirated engine, +7% and more boost per stage on a turbo or supercharged one." });
                for (int st = 1; st <= 3; st++) c.Add(InductionItem("turbo", st));
                for (int st = 1; st <= 3; st++) c.Add(InductionItem("sc", st));
                AddP(c, "als");
                c.Add(new MenuItem("Nitrous kit", () => menus.Push(Nitrous())) { Value = () => rec.NosLevel == 0 ? "None" : "Stage " + rec.NosLevel, Description = () => "Hold Shift (keyboard) or RB / R1 (controller) to fire. Bigger stages: more power, longer burn, faster refill." });
            }))) { Value = () => lv(new[] { "intake", "fuel", "ign", "exh", "cam", "valves", "disp", "pistons", "ic", "oil", "fly" }), Description = () => "Intake, fuel, ignition, exhaust, cams, valves, displacement, pistons, intercooler, oil cooling, flywheel, ECU, turbo / supercharger, anti-lag and nitrous." });
            m.Add(new MenuItem("Platform & handling", () => menus.Push(PerfCat("Platform & handling", "side", c =>
            {
                c.Add(Tree("Brakes", 12, 0.03, "side", "brakes"));
                c.Add(Tree("Springs & dampers", 15, 0.03, "side", "springs"));
                AddP(c, "driftsusp"); AddP(c, "offroadsusp"); AddP(c, "airride");
                AddP(c, "arb");
                c.Add(PathItem("Weight reduction", "weight"));
            }))) { Value = () => GtaLevel(12), Description = () => "Brakes, springs and dampers, anti-roll bars and weight reduction." });
            m.Add(new MenuItem("Drivetrain", () => menus.Push(PerfCat("Drivetrain", "default", c =>
            {
                c.Add(PathItem("Clutch", "clutch"));
                c.Add(Tree("Transmission", 13, 0.045, "default", "gearbox", "gearbox2"));
                c.Add(PathItem("Driveline", "driveline"));
                AddP(c, "diff");
            }))) { Value = () => lv(new[] { "clutch", "driveline" }), Description = () => "Clutch, transmission, driveline and differential." });
            if (!Bike) m.Add(new MenuItem("Aero", () => menus.Push(PerfCat("Aero", "rear", c => { AddP(c, "aero"); }))) { Value = () => Setup.Has(rec, "aero") ? "Race" : "Stock", Description = () => "Adjustable splitter and wing (the cosmetic spoilers are in Body)." });
            m.Add(new MenuItem("Conversion", () => menus.Push(PerfCat("Conversion", "front", c =>
            {
                c.Add(new MenuItem("Engine swap", () => menus.Push(EngineSwap())) { Value = () => SwapName(rec.EngineSound), Description = () => "Swap in a different engine: new sound and more power. Preview revs it in the bay before you buy." });
                AddP(c, "awd"); AddP(c, "rwd");
            }))) { Value = () => Setup.Has(rec, "awd") ? "AWD" : Setup.Has(rec, "rwd") ? "RWD" : "", Description = () => "Engine swaps and drivetrain swaps." });
            return m;
        }

        /// <summary>A staged part family (Street / Sport / Race) as one row with its own level list.</summary>
        private MenuItem PathItem(string label, string family, string raceId = null)
        {
            if (rec.Parts == null) rec.Parts = new List<string>();
            var ids = Setup.Parts.Where(p => p.Id.StartsWith(family) && p.Id.Length == family.Length + 1 && char.IsDigit(p.Id[family.Length])).Select(p => p.Id).ToList();
            if (raceId != null) ids.Add(raceId);
            Func<string, long> price = id => Disc(PricingEngine.Round(Setup.Parts.First(x => x.Id == id).Price + bp * 0.004 * (ids.IndexOf(id) + 1)), 3);
            Func<int> level = () => { for (int j = ids.Count - 1; j >= 0; j--) if (rec.Parts.Contains(ids[j])) return j + 1; return 0; };
            Func<int, string> lname = l => l == 0 ? "Stock" : Setup.Parts.First(x => x.Id == ids[l - 1]).Name.Split(':').Last().Trim();
            Func<int, long> cost = l => { long p = 0; for (int j = level(); j < l; j++) p += price(ids[j]); return p; };
            bool icBlocked = family == "ic" && !TurboEngine() && Physics.Engine.ScStage(rec) == 0 && Physics.RealData.For(car).Ind != Physics.Induction.Supercharged;
            return new MenuItem(label, () =>
            {
                if (icBlocked) { Flash("An intercooler needs a turbo or a supercharger."); return; }
                var m = new Menu(label, Title()) { IsShopList = true };
                for (int l = 0; l <= ids.Count; l++)
                {
                    int L = l;
                    m.Add(new MenuItem(lname(L), () =>
                    {
                        int cur = level(); if (L == cur) return;
                        if (L > cur)
                        {
                            long p = cost(L); if (p > 0 && !Pay(p, label + ": " + lname(L))) return;
                            for (int j = 0; j < L; j++) if (!rec.Parts.Contains(ids[j])) rec.Parts.Add(ids[j]);
                            Bought(label + ": " + lname(L), p);
                        }
                        else { for (int j = L; j < ids.Count; j++) rec.Parts.Remove(ids[j]); saves.IsDirty = true; Flash(label + ": " + lname(L)); }
                        Setup.ApplyAudio(car, rec);
                    })
                    {
                        Value = () => L == level() ? "~g~INSTALLED" : L < level() ? "" : "$" + cost(L).ToString("N0") + "  ·  PI +" + Enumerable.Range(level(), Math.Max(0, L - level())).Sum(j => Setup.Parts.First(x => x.Id == ids[j]).Pi),
                        Description = () => L == 0 ? "Factory part." : Setup.Parts.First(x => x.Id == ids[L - 1]).Desc + (L > 1 ? " Includes the levels below." : "")
                    });
                }
                m.Selected = level();
                menus.Push(m);
            }) { Value = () => icBlocked ? "Needs boost" : lname(level()), Description = () => Setup.Parts.First(x => x.Id == ids[0]).Desc };
        }

        /// <summary>One upgrade path per system: GTA's own levels (street / sport / race...) and then our race parts as the
        /// top levels (race gearbox, fully adjustable gearbox; coilovers; race brake kit). Buying a level brings every level
        /// below it; picking a lower one takes the higher ones off.</summary>
        private MenuItem Tree(string label, int type, double factor, string camFocus, params string[] parts)
        {
            if (rec.Parts == null) rec.Parts = new List<string>();
            int count = Math.Max(0, Function.Call<int>(Hash.GET_NUM_VEHICLE_MODS, car, type));
            int tab = curTab;
            Func<int, long> gtaPrice = i => i < 0 ? 0 : Disc(PricingEngine.Round((800 + bp * factor) * (i + 1)), tab);
            Func<string, long> partPrice = id => Disc(PricingEngine.Round(Setup.Parts.First(x => x.Id == id).Price + bp * 0.015), 3);
            int gtaAll = count;
            if (parts.Length > 0 && count >= 2) count -= 1;                       // where GTA and we both have a race level, ours is the race level
            int top = count + parts.Length;                                   // levels 0 = stock, 1..count = GTA, then the parts
            Func<int> level = () =>
            {
                for (int j = parts.Length - 1; j >= 0; j--) if (rec.Parts.Contains(parts[j])) return count + 1 + j;
                return Math.Min(count, Function.Call<int>(Hash.GET_VEHICLE_MOD, car, type) + 1);
            };
            Func<int, string> name = l => l == 0 ? "Stock" : l <= count ? PerfName(type, l - 1) : Setup.Parts.First(x => x.Id == parts[l - count - 1]).Name;
            Func<int, long> cost = l =>
            {
                int cur = level(); if (l <= cur) return 0;
                int gNow = Math.Max(0, Math.Min(cur, count)), gWant = Math.Min(l, count);
                long p = Math.Max(0, gtaPrice(gWant - 1) - gtaPrice(gNow - 1));
                for (int j = 0; j < parts.Length; j++) if (count + 1 + j <= l && !rec.Parts.Contains(parts[j])) p += partPrice(parts[j]);
                return p;
            };
            return new MenuItem(label, () =>
            {
                var m = new Menu(label, Title()) { IsShopList = true };
                m.OnOpen = () => focus = camFocus;
                int installedMod = Function.Call<int>(Hash.GET_VEHICLE_MOD, car, type);
                m.OnHighlight = i => { if (i >= 1 && i <= count) Function.Call(Hash.SET_VEHICLE_MOD, car, type, i - 1, false); else if (i == 0) Function.Call(Hash.SET_VEHICLE_MOD, car, type, -1, false); else if (gtaAll > 0) Function.Call(Hash.SET_VEHICLE_MOD, car, type, gtaAll - 1, false); };
                m.OnBack = () => { Function.Call(Hash.SET_VEHICLE_MOD, car, type, installedMod, false); menus.Pop(); };
                for (int l = 0; l <= top; l++)
                {
                    int L = l;
                    m.Add(new MenuItem(name(L), () =>
                    {
                        int cur = level(); if (L == cur) return;
                        if (L > cur)
                        {
                            long p = cost(L);
                            if (p > 0 && !Pay(p, label + ": " + name(L))) { Function.Call(Hash.SET_VEHICLE_MOD, car, type, installedMod, false); return; }
                            for (int j = 0; j < parts.Length; j++) if (count + 1 + j <= L && !rec.Parts.Contains(parts[j])) rec.Parts.Add(parts[j]);
                            Bought(label + ": " + name(L), p);
                        }
                        else
                        {
                            for (int j = 0; j < parts.Length; j++) if (count + 1 + j > L) rec.Parts.Remove(parts[j]);
                            saves.IsDirty = true; Flash(label + ": " + name(L));
                        }
                        installedMod = L > count ? gtaAll - 1 : L - 1;
                        Function.Call(Hash.SET_VEHICLE_MOD, car, type, installedMod, false);
                        Setup.ApplyAudio(car, rec);
                    })
                    {
                        Value = () => L == level() ? "~g~INSTALLED" : L < level() ? "" : "$" + cost(L).ToString("N0"),
                        Description = () => L > count ? Setup.Parts.First(x => x.Id == parts[L - count - 1]).Desc + " Includes every level below it." : L == 0 ? "Factory parts." : "Includes every level below it."
                    });
                }
                m.Selected = Math.Max(0, Math.Min(top, level()));
                menus.Push(m);
            }) { Value = () => name(level()), Description = () => "The whole " + label.ToLowerInvariant() + " upgrade path in one place, up to the race parts." };
        }

        private string GtaLevel(int type)
        {
            int i = Function.Call<int>(Hash.GET_VEHICLE_MOD, car, type), n = Function.Call<int>(Hash.GET_NUM_VEHICLE_MODS, car, type);
            return n <= 0 ? "" : i < 0 ? "Stock" : "Level " + (i + 1);
        }

        /// <summary>The tuning setup right in the shop: every change shows on the car in the bay as you make it.</summary>
        private Menu TuningTab()
        {
            var m = new Menu("Tuning", Title());
            m.OnOpen = () =>
            {
                focus = "side"; curTab = 6;
                var t = Setup.Menu(vehicles, menus, saves);
                m.Items.Clear(); foreach (var it in t.Items) m.Add(it);
            };
            m.OnOpen();
            return m;
        }

        private Menu PerfCat(string title, string camFocus, Action<Menu> fill)
        {
            var m = new Menu(title, Title());
            m.OnOpen = () =>
            {   // rebuilt every time it shows: what a purchase unlocks (intercooler after a turbo...) appears at once
                focus = camFocus; curTab = 3;
                int sel = m.Selected; m.Items.Clear(); fill(m);
                if (m.Items.Count == 0) m.Add(new MenuItem("Nothing for this car") { Enabled = false });
                m.Selected = Math.Max(0, Math.Min(sel, m.Items.Count - 1));
            };
            fill(m);
            if (m.Items.Count == 0) m.Add(new MenuItem("Nothing for this car") { Enabled = false });
            return m;
        }

        /// <summary>A race part as a buyable row (used inside the performance categories).</summary>
        private void AddP(Menu m, string id) { var it = PartItem(id); if (it != null) m.Add(it); }
        private bool Bike { get { return car != null && car.Exists() && (car.Model.IsBike || car.Model.IsQuadBike); } }

        private MenuItem PartItem(string id)
        {
            if (Bike && Setup.CarOnly.Contains(id)) return null;
            if (rec.Parts == null) rec.Parts = new List<string>();
            var p = Setup.Parts.First(x => x.Id == id);
            long price = Disc(PricingEngine.Round(p.Price + bp * 0.015), 3);
            return new MenuItem(p.Name, () =>
            {
                if (rec.Parts.Contains(p.Id)) { Flash("Already installed."); return; }
                if (p.Needs != null && !rec.Parts.Contains(p.Needs)) { Flash("Needs " + Setup.Parts.First(x => x.Id == p.Needs).Name + " first."); return; }
                if (p.Id == "als" && !TurboEngine()) { Flash("Anti-lag needs a turbo."); return; }
                if (!Pay(price, p.Name)) return;
                rec.Parts.Add(p.Id);
                if (p.Id == "awd") rec.Parts.Remove("rwd"); if (p.Id == "rwd") rec.Parts.Remove("awd");
                if (p.Id == "driftsusp") rec.Parts.Remove("offroadsusp"); if (p.Id == "offroadsusp") rec.Parts.Remove("driftsusp");
                if ((p.Id == "driftsusp" || p.Id == "offroadsusp") && !rec.Parts.Contains("springs")) rec.Parts.Add("springs");   // includes the coilover adjustments
                Setup.ApplyAudio(car, rec);
                Bought(p.Name, price);
            }) { Value = () => rec.Parts.Contains(p.Id) ? "~g~INSTALLED" : "$" + price.ToString("N0") + "  ·  PI +" + p.Pi, Description = () => p.Desc + " Unlocks its settings in Hub > Garage > Tuning setup." };
        }

        private bool TurboEngine()
        {
            var spec = Physics.RealData.For(car);
            return Physics.Engine.TurboStage(rec) > 0 || (spec.Ind == Physics.Induction.Turbo && Physics.Engine.ScStage(rec) == 0);
        }
        private string InductionValue()
        {
            var spec = Physics.RealData.For(car); int ts = Physics.Engine.TurboStage(rec), ss = Physics.Engine.ScStage(rec);
            if (ts > 0) return "Turbo " + ts; if (ss > 0) return "Supercharger " + ss;
            return spec.Ind == Physics.Induction.Turbo ? "Factory turbo" : spec.Ind == Physics.Induction.Supercharged ? "Factory supercharger" : spec.Ind == Physics.Induction.Electric ? "Electric" : "NA";
        }
        /// <summary>Turbo / supercharger stage row: stages build on each other, the two kinds replace each other.
        /// The description shows the real power and torque the engine makes with it.</summary>
        private MenuItem InductionItem(string kind, int stage)
        {
            if (rec.Parts == null) rec.Parts = new List<string>();
            var spec = Physics.RealData.For(car);
            bool turbo = kind == "turbo", factory = turbo ? spec.Ind == Physics.Induction.Turbo : spec.Ind == Physics.Induction.Supercharged;
            string id = kind + stage;
            var part = Setup.Parts.First(x => x.Id == id);
            string name = (turbo ? (factory ? "Uprated turbo" : spec.Ind == Physics.Induction.Supercharged ? "Turbo conversion" : "Turbo kit") : (factory ? "Uprated supercharger" : spec.Ind == Physics.Induction.Turbo ? "Supercharger conversion" : "Supercharger kit")) + " stage " + stage;
            Func<int> cur = () => turbo ? Physics.Engine.TurboStage(rec) : Physics.Engine.ScStage(rec);
            Func<long> price = () => { long p = 0; for (int s2 = cur() + 1; s2 <= stage; s2++) p += Disc(PricingEngine.Round(Setup.Parts.First(x => x.Id == kind + s2).Price + bp * 0.012 * s2), 3); return p; };
            Func<List<string>> withPart = () =>
            {
                var l = new List<string>(rec.Parts.Where(x => !x.StartsWith("turbo") && !x.StartsWith("sc") && (turbo || x != "als")));
                for (int s2 = 1; s2 <= stage; s2++) l.Add(kind + s2);
                return l;
            };
            Func<string> numbers = () =>
            {
                var now = Physics.Engine.Build(spec, rec, Function.Call<int>(Hash.GET_VEHICLE_MOD, car, 11));
                var test = new OwnedVehicle { Parts = withPart(), EcuLevel = rec.EcuLevel, EngineSound = rec.EngineSound, Setup = rec.Setup };
                var e = Physics.Engine.Build(spec, test, Function.Call<int>(Hash.GET_VEHICLE_MOD, car, 11));
                float d = e.PeakHp - now.PeakHp;
                return e.PeakHp.ToString("0") + " hp @ " + e.PeakHpRpm.ToString("0") + " rpm, " + e.PeakNm.ToString("0") + " Nm @ " + e.PeakNmRpm.ToString("0") + " rpm (" + (d >= 0 ? "+" : "") + d.ToString("0") + " hp), " + e.BoostBar.ToString("0.0") + " bar.";
            };
            return new MenuItem(name, () =>
            {
                if (spec.Ind == Physics.Induction.Electric) { Flash("Electric cars can't take forced induction."); return; }
                if (cur() >= stage) { Flash("Already installed."); return; }
                long p = price();
                if (!Pay(p, name)) return;
                bool swapped = rec.Parts.Any(x => turbo ? x.StartsWith("sc") : x.StartsWith("turbo"));
                rec.Parts = withPart();
                Function.Call(Hash.TOGGLE_VEHICLE_MOD, car, 18, TurboEngine());
                Setup.ApplyAudio(car, rec);
                Bought(name + (swapped ? (turbo ? " (supercharger removed)" : " (turbo removed)") : ""), p);
            })
            {
                Value = () => spec.Ind == Physics.Induction.Electric ? "N/A" : cur() >= stage ? "~g~INSTALLED" : "$" + price().ToString("N0") + "  ·  PI +" + part.Pi,
                Description = () => part.Desc + " " + numbers() + (rec.Parts.Any(x => turbo ? x.StartsWith("sc") : x.StartsWith("turbo")) ? (turbo ? " Replaces the supercharger." : " Replaces the turbo.") : "")
            };
        }

        private Menu Nitrous()
        {
            var m = new Menu("Nitrous", Title()) { IsShopList = true };
            m.OnHighlight = i => pvNos = i;
            m.OnBack = () => { pvNos = -1; menus.Pop(); };
            m.OnOpen = () => focus = "rear";
            for (int lvl = 0; lvl <= 3; lvl++)
            {
                int l = lvl;
                long price = l == 0 ? 0 : Disc(PricingEngine.Round((4000 + bp * 0.03) * l), 3);
                m.Add(new MenuItem(l == 0 ? "Remove kit" : "Stage " + l + (l == 1 ? " (street)" : l == 2 ? " (sport)" : " (race)"), () =>
                {
                    if (rec.NosLevel == l) return;
                    bool upgrade = l > rec.NosLevel;
                    if (upgrade && !Pay(price, "nitrous stage " + l)) return;
                    rec.NosLevel = l; Bought(l == 0 ? "Nitrous removed" : "Nitrous stage " + l, upgrade ? price : 0);
                }) { Value = () => rec.NosLevel == l ? "~g~INSTALLED" : (l < rec.NosLevel ? "Free" : "$" + price.ToString("N0")) });
            }
            return m;
        }

        private static readonly string[] SwapIds = { null, "sultan", "elegy2", "zr350", "comet2", "dominator", "sabregt", "banshee2", "zentorno", "openwheel1", "sandking", "voltic" };
        private static readonly string[] SwapNames = { "Stock", "Turbo inline-4", "JDM inline-6", "Rotary", "Flat-6 boxer", "American V8", "Old-school V8", "Race V8", "V12 supercar", "Formula V10", "Big-block truck", "Electric" };
        private static string SwapName(string id) { int i = Array.IndexOf(SwapIds, id); return i <= 0 ? "Stock" : SwapNames[i]; }
        private void Sound(string id)
        {
            try
            {
                Function.Call(Hash.FORCE_USE_AUDIO_GAME_OBJECT, car, id ?? rec.Model);
                car.IsEngineRunning = true;
                Function.Call(Hash.SET_VEHICLE_ENGINE_ON, car, true, true, false);
                Function.Call(Hash.PLAY_SOUND_FROM_ENTITY, -1, "Engine_Revs", car, "DLC_Tuner_Car_Meet_Test_Area_Events_Sounds", false, 0);
            }
            catch { }
        }

        private Menu EngineSwap()
        {
            var m = new Menu("Engine swap", Title()) { IsShopList = true };
            m.OnHighlight = i => Sound(SwapIds[i]);
            m.OnBack = () => { Sound(rec.EngineSound); menus.Pop(); };
            m.OnOpen = () => focus = "front";
            for (int k = 0; k < SwapIds.Length; k++)
            {
                int i = k;
                long price = i == 0 ? 0 : Disc(PricingEngine.Round(6000 + bp * 0.02), 3);
                m.Add(new MenuItem(SwapNames[i], () =>
                {
                    if (rec.EngineSound == SwapIds[i]) return;
                    if (i > 0 && !Pay(price, "engine swap " + SwapNames[i])) return;
                    rec.EngineSound = SwapIds[i]; Sound(rec.EngineSound);
                    Bought(i == 0 ? "Stock engine note" : "Engine swap: " + SwapNames[i], price);
                }) { Value = () => rec.EngineSound == SwapIds[i] ? "~g~INSTALLED" : i == 0 ? "Free" : "$" + price.ToString("N0") });
            }
            return m;
        }

        private Menu Ecu()
        {
            var m = new Menu("ECU tune", Title()) { IsShopList = true };
            m.OnHighlight = i => pvEcu = i;
            m.OnBack = () => { pvEcu = -1; menus.Pop(); };
            for (int lvl = 0; lvl <= 3; lvl++)
            {
                int l = lvl;
                long price = l == 0 ? 0 : Disc(PricingEngine.Round((1500 + bp * 0.05) * l), 3);
                m.Add(new MenuItem(l == 0 ? "Stock map" : "Stage " + l + (l == 3 ? "  [EXCLUSIVE]" : ""), () =>
                {
                    if (rec.EcuLevel == l) return;
                    if (l == 3 && w.Specialty != "Racing" && rec.EcuLevel < 3) { Flash("Stage 3 maps: Southside Speed Lab only."); return; }
                    bool upgrade = l > rec.EcuLevel;
                    if (upgrade && !Pay(price, "ECU stage " + l)) return;
                    rec.EcuLevel = l; Function.Call(Hash.SET_VEHICLE_CHEAT_POWER_INCREASE, car, 1f + 0.06f * l);
                    Bought(l == 0 ? "ECU back to stock" : "ECU stage " + l, upgrade ? price : 0);
                }) { Value = () => rec.EcuLevel == l ? "~g~INSTALLED" : (l < rec.EcuLevel ? "Free" : "$" + price.ToString("N0")) });
            }
            return m;
        }

        private Menu Body()
        {
            var m = new Menu("Bodywork", Title());
            m.OnOpen = () => { focus = "default"; curTab = 2; };
            var names = new Dictionary<int, string> { { 0, "Spoiler" }, { 1, "Front bumper" }, { 2, "Rear bumper" }, { 3, "Side skirts" }, { 4, "Exhaust" }, { 5, "Roll cage" },
                { 6, "Grille" }, { 7, "Hood" }, { 8, "Left fender" }, { 9, "Right fender" }, { 10, "Roof" }, { 48, "Livery (mod)" } };
            var focusOf = new Dictionary<int, string> { { 0, "rear" }, { 1, "front" }, { 2, "rear" }, { 3, "side" }, { 4, "rear" }, { 6, "front" }, { 7, "front" }, { 8, "side" }, { 9, "side" } };
            var types = new List<int>(names.Keys);
            if (w.Bennys) for (int t = 38; t <= 46; t++) types.Add(t);   // Benny's extras (interior slots live in the Interior tab)
            foreach (int t in types.Distinct().OrderBy(x => x))
            {
                if (t == 23 || t == 24) continue;
                if (Function.Call<int>(Hash.GET_NUM_VEHICLE_MODS, car, t) <= 0) continue;
                string label = names.ContainsKey(t) ? names[t] : SlotName(t);
                string f; if (!focusOf.TryGetValue(t, out f)) f = "default";
                AddModMenu(m, label, t, t >= 25 ? 0.009 : 0.006, f, cosmetic: true);
            }
            if (m.Items.Count == 0) m.Add(new MenuItem("No body parts for this car") { Enabled = false });
            return m;
        }

        private Menu Wheels()
        {
            var m = new Menu("Wheels", Title());
            m.OnOpen = () => { focus = "side"; curTab = 4; };
            m.Add(new MenuItem("Rims", () =>
            {
                var r = new Menu("Rims", Title());
                r.OnOpen = () => focus = "side";
                foreach (var wt in AllWheelTypes())
                {
                    var type = wt;
                    r.Add(new MenuItem(WheelTypeName(type), () => menus.Push(WheelList(type))) { Value = () => car.Mods.WheelType == type ? "~g~CURRENT" : "" });
                }
                menus.Push(r);
            }) { Value = () => WheelTypeName(car.Mods.WheelType), Description = () => Bike ? "Rim styles for motorcycles: front and rear get the same wheel." : "Every rim style the car takes, by category (the online ones too). GTA fits one style on all four wheels." });
            if (!Bike) m.Add(new MenuItem("Tyre & rim size", () => menus.Push(TyreSizes())) { Value = () => SizeLabel(true) + (SizeLabel(true) != SizeLabel(false) ? "  ·  " + SizeLabel(false) : ""),
                Description = () => "Rim diameter, tyre width and profile per axle. Real: the rolling radius, the gearing, the grip and the tyre's stiffness change with it, and so does the look." });
            if (!Bike) m.Add(new MenuItem("Adjust fitment", () => menus.Push(Fitment())) { Value = () => Setup.CanCamber(rec) || Setup.CanSpace(rec) ? "" : "Spacers / coilovers",
                Description = () => "Camber (with the race coilovers) and wheel spacers (buy them here), per axle. Real: they change the grip, the roll and the load transfer." });
            m.Add(new MenuItem("Tyre compound", () => menus.Push(Compounds())) { Value = () => FitmentManager.CompoundNames[rec.TyreCompound] });
            m.Add(new MenuItem("Lettered sidewalls", () =>
            {
                bool on = !rec.LetteredTyres;
                if (on && !Pay(750, "lettered sidewalls")) return;
                rec.LetteredTyres = on;
                SetWheels(Function.Call<int>(Hash.GET_VEHICLE_MOD, car, 23));
                Bought(on ? "Lettered sidewalls" : "Plain sidewalls", on ? 750 : 0);
            }) { Value = () => rec.LetteredTyres ? "~g~FITTED" : "$750", Description = () => "Custom tyres with lettered / styled sidewalls (look depends on the wheel). Select again to remove (free)." });
            m.Add(Toggle("Tyre smoke", 20, Disc(1000, 4)));
            return m;
        }

        private Menu Compounds()
        {
            var m = new Menu("Tyre compound", Title()) { IsShopList = true };
            m.OnOpen = () => focus = "side";
            m.OnHighlight = i => { pvCompound = i; };
            m.OnBack = () => { pvCompound = -1; Function.Call(Hash.SET_DRIFT_TYRES, car, false); menus.Pop(); };
            long[] prices = { 0, Disc(PricingEngine.Round(1500 + bp * 0.01), 4), Disc(PricingEngine.Round(3000 + bp * 0.02), 4), Disc(PricingEngine.Round(6000 + bp * 0.035), 4), Disc(3000, 4), Disc(PricingEngine.Round(2500 + bp * 0.012), 4) };
            var spec = Physics.RealData.For(car);
            Func<int, string> desc = c =>
            {
                var t = Physics.Tyres.ForCompound(c, spec.Tyre, spec.Bike);
                string what = c == 0 ? "The tyres the car left the factory on." : c == 1 ? "Sticky road tyres." : c == 2 ? "Track-day rubber, road legal." : c == 3 ? "Full race slicks: huge dry grip, hopeless in the rain." : c == 4 ? "Hard, predictable compound that holds an angle." : "Soft, tall sidewall drag radials: massive launch traction, little side grip.";
                return what + "  Pacejka: " + t.Name + ", peak μ " + t.MuY.ToString("0.00") + " lateral / " + t.MuX.ToString("0.00") + " longitudinal, peak slip " + t.PeakDeg.ToString("0.0") + "°, " + (t.SlideY * 100f).ToString("0") + "% grip when sliding, wet " + ((1f - t.WetLoss) * 100f).ToString("0") + "%.";
            };
            for (int i = 0; i < FitmentManager.CompoundNames.Length; i++)
            {
                int c = i;
                bool locked = (c == 3 && w.Specialty != "Racing") || (c == 4 && w.Specialty != "Tuner" && w.Specialty != "Racing") || (c == 5 && w.Specialty != "Racing" && w.Specialty != "Muscle");
                m.Add(new MenuItem(FitmentManager.CompoundNames[c] + (locked ? "" : (c >= 3 ? "  [EXCLUSIVE]" : "")), () =>
                {
                    if (rec.TyreCompound == c) return;
                    if (locked) { Flash(c == 3 ? "Race slicks: Southside Speed Lab only." : c == 5 ? "Drag radials: muscle and racing workshops." : "Drift compound: Runway Tuning LSIA or Southside Speed Lab."); return; }
                    if (!Pay(prices[c], FitmentManager.CompoundNames[c] + " tyres")) return;
                    rec.TyreCompound = c;
                    Physics.SimWorld.NewTyres(car);
                    Bought(FitmentManager.CompoundNames[c] + " tyres", prices[c]);
                }) { Value = () => rec.TyreCompound == c ? "~g~FITTED" : (prices[c] == 0 ? "Free" : "$" + prices[c].ToString("N0")), Description = () => desc(c) });
            }
            return m;
        }

        private long FitKitPrice() { return PricingEngine.Round(2500 + bp * 0.01); }

        private Menu Fitment()
        {
            var m = new Menu("Adjust fitment", Title());
            m.OnOpen = () =>
            {
                focus = "front";
                m.Items.Clear();
                bool cam = Setup.CanCamber(rec), spc = Setup.CanSpace(rec);
                if (!cam && !spc)
                {
                    AddP(m, "spacers");
                    m.Add(new MenuItem("Camber: needs the race coilovers") { Enabled = false, Description = () => "Performance > Platform & handling > Springs & dampers: the top level is the race coilovers." });
                    return;
                }
                if (cam)
                {
                    m.Add(Adjust("Front camber", () => rec.CamberF, v => rec.CamberF = v, -15f, 5f, 0.5f, "0.0 deg", "front"));
                    m.Add(Adjust("Rear camber", () => rec.CamberR, v => rec.CamberR = v, -15f, 5f, 0.5f, "0.0 deg", "rear"));
                }
                if (spc)
                {
                    m.Add(Adjust("Front spacers", () => rec.TrackF, v => rec.TrackF = v, 0f, 15f, 0.5f, "+0.0 cm;-0.0 cm;0 cm", "front"));
                    m.Add(Adjust("Rear spacers", () => rec.TrackR, v => rec.TrackR = v, 0f, 15f, 0.5f, "+0.0 cm;-0.0 cm;0 cm", "rear"));
                }
                if (!spc) AddP(m, "spacers");
                if (Setup.Has(rec, "airride"))
                {
                    m.Add(Adjust("Air ride drop", () => rec.AirDropCm, v => rec.AirDropCm = v, 0f, 15f, 0.1f, "0.0 cm", "side"));
                    m.Add(Adjust("Air ride camber per cm", () => rec.AirCamberPerCm, v => rec.AirCamberPerCm = v, 0f, 1.5f, 0.05f, "0.00 deg", "side"));
                }
                if (!cam) m.Add(new MenuItem("Camber: needs the race coilovers") { Enabled = false, Description = () => "Performance > Platform & handling > Springs & dampers: the top level is the race coilovers." });
                m.Add(new MenuItem("Reset to stock", () =>
                {
                    rec.CamberF = rec.CamberR = rec.TrackF = rec.TrackR = 0f; rec.TyreF = rec.TyreR = 0f;
                    saves.IsDirty = true; Flash("Fitment reset to stock.");
                }));
            };
            return m;
        }

        private string SizeLabel(bool front)
        {
            var st = TyreSize.Stock(Physics.RealData.For(car), front); if (st == null) return "";
            float w, p, r; TyreSize.Get(rec, st, front, out w, out p, out r); return TyreSize.Label(w, p, r);
        }
        private Menu TyreSizes()
        {
            var m = new Menu("Tyre & rim size", Title());
            m.OnOpen = () =>
            {
                m.Items.Clear(); focus = "side";
                var spec = Physics.RealData.For(car);
                foreach (bool front in new[] { true, false })
                {
                    bool f = front; var st = TyreSize.Stock(spec, f);
                    if (st == null) { m.Add(new MenuItem("No tyre data for this car") { Enabled = false }); return; }
                    string ax = f ? "Front" : "Rear";
                    float w0 = st.widthM * 1000f, p0 = st.aspect * 100f, r0 = st.rimIn;
                    Func<float> gw = () => { float w, p, r; TyreSize.Get(rec, st, f, out w, out p, out r); return w; };
                    Func<float> gp = () => { float w, p, r; TyreSize.Get(rec, st, f, out w, out p, out r); return p; };
                    Func<float> gr = () => { float w, p, r; TyreSize.Get(rec, st, f, out w, out p, out r); return r; };
                    Func<float, float, float, bool> fits = (w, p, r) => { float rad = r * 0.0127f + w / 1000f * p / 100f; return rad / Math.Max(0.15f, st.radiusM) > 0.88f && rad / Math.Max(0.15f, st.radiusM) < 1.14f; };
                    Action<float, float, float> set = (w, p, r) =>
                    {
                        if (!fits(w, p, r)) { Flash("That size doesn't fit under the arches."); return; }
                        if (f) { rec.WidthF = w; rec.ProfF = p; rec.RimF = r; } else { rec.WidthR = w; rec.ProfR = p; rec.RimR = r; }
                        saves.IsDirty = true; focus = f ? "front" : "rear";
                    };
                    m.Add(new MenuItem(ax + " rim diameter") { Value = () => gr().ToString("0") + "\"", OnAdjust = d => set(gw(), gp(), Math.Max(13f, Math.Min(24f, gr() + d))), Description = () => "Stock " + r0.ToString("0") + "\". A bigger rim with a lower profile keeps the rolling radius; the tyre gets stiffer and sharper." });
                    m.Add(new MenuItem(ax + " tyre width") { Value = () => gw().ToString("0") + " mm", OnAdjust = d => set(Math.Max(145f, Math.Min(355f, gw() + d * 10f)), gp(), gr()), Description = () => "Stock " + w0.ToString("0") + " mm. Wider: more grip and a stiffer carcass, more rolling resistance." });
                    m.Add(new MenuItem(ax + " tyre profile") { Value = () => gp().ToString("0") + "%", OnAdjust = d => set(gw(), Math.Max(20f, Math.Min(80f, gp() + d * 5f)), gr()), Description = () => "Stock " + p0.ToString("0") + "%. Lower: sharper response, harsher ride, smaller rolling radius (shorter gearing)." });
                }
                m.Add(new MenuItem("Copy front to rear", () => { rec.WidthR = rec.WidthF; rec.ProfR = rec.ProfF; rec.RimR = rec.RimF; saves.IsDirty = true; Flash("Rear set like the front."); }));
                m.Add(new MenuItem("Factory sizes", () => { rec.WidthF = rec.WidthR = rec.ProfF = rec.ProfR = rec.RimF = rec.RimR = 0f; saves.IsDirty = true; Flash("Factory tyre sizes."); }));
            };
            return m;
        }

        private MenuItem Adjust(string label, Func<float> get, Action<float> set, float min, float max, float step, string fmt, string camFocus, bool percent = false)
        {
            return new MenuItem(label)
            {
                Value = () => percent ? (get() * 100f).ToString("0") + "%" : get().ToString(fmt),
                OnAdjust = dir =>
                {
                    float v = (float)Math.Round((get() + dir * step) / step) * step;
                    set(Math.Max(min, Math.Min(max, v)));
                    saves.IsDirty = true; focus = camFocus;
                },
                Description = () => "Left / right to adjust (free). Changes show live."
            };
        }

        /// <summary>Every wheel category the car can take, the newer online ones (Benny's, open wheel, street, track) included:
        /// SHVDN's own list stops at the original types.</summary>
        private List<VehicleWheelType> AllWheelTypes()
        {
            var list = new List<VehicleWheelType>();
            var orig = car.Mods.WheelType; int origIdx = Function.Call<int>(Hash.GET_VEHICLE_MOD, car, 23);
            bool bike = car.Model.IsBike;
            for (int t = 0; t <= 12; t++)
            {
                if (bike != (t == 6)) continue;
                try
                {
                    Function.Call(Hash.SET_VEHICLE_WHEEL_TYPE, car, t);
                    if (Function.Call<int>(Hash.GET_NUM_VEHICLE_MODS, car, 23) > 0) list.Add((VehicleWheelType)t);
                }
                catch { }
            }
            car.Mods.WheelType = orig; Function.Call(Hash.SET_VEHICLE_MOD, car, 23, origIdx, rec.LetteredTyres);
            if (list.Count == 0) list.AddRange(car.Mods.AllowedWheelTypes);
            return list;
        }

        private string WheelTypeName(VehicleWheelType type)
        {
            string[] names = { "Sport", "Muscle", "Lowrider", "SUV", "Offroad", "Tuner", "Bike", "High End", "Benny's Original", "Benny's Bespoke", "Open Wheel", "Street", "Track" };
            int t = (int)type;
            try { string n = car.Mods.GetLocalizedWheelTypeName(type); if (!string.IsNullOrEmpty(n) && !n.Contains("NULL")) return n; } catch { }
            return t >= 0 && t < names.Length ? names[t] : "Wheels " + t;
        }

        /// <summary>Front wheel (mod 23) and, on a motorcycle, the rear wheel too (mod 24): GTA keeps them separate on bikes.</summary>
        private void SetWheels(int idx)
        {
            Function.Call(Hash.SET_VEHICLE_MOD, car, 23, idx, rec.LetteredTyres);
            if (Bike && Function.Call<int>(Hash.GET_NUM_VEHICLE_MODS, car, 24) > Math.Max(-1, idx)) Function.Call(Hash.SET_VEHICLE_MOD, car, 24, idx, rec.LetteredTyres);
        }

        private Menu WheelList(VehicleWheelType type)
        {
            var origType = car.Mods.WheelType;
            int origIdx = Function.Call<int>(Hash.GET_VEHICLE_MOD, car, 23);
            car.Mods.WheelType = type;
            int count = Function.Call<int>(Hash.GET_NUM_VEHICLE_MODS, car, 23);
            var m = new Menu(WheelTypeName(type), Title()) { IsShopList = true };
            long price = Disc(PricingEngine.Round(500 + bp * 0.008), 4);
            var opts = Enumerable.Range(-1, count + 1).ToList();
            m.OnHighlight = i => { car.Mods.WheelType = type; SetWheels(opts[i]); };
            m.OnBack = () => { car.Mods.WheelType = origType; SetWheels(origIdx); menus.Pop(); };
            foreach (var idx in opts)
            {
                int i = idx;
                m.Add(new MenuItem(i < 0 ? "Stock wheels" : ModName(23, i), () =>
                {
                    if (origType == type && origIdx == i) return;
                    if (!Pay(price, "wheels")) return;
                    origType = type; origIdx = i; Bought("Wheels: " + (i < 0 ? "stock" : ModName(23, i)), price);
                }) { Value = () => origType == type && origIdx == i ? "~g~INSTALLED" : "$" + price.ToString("N0") });
            }
            return m;
        }

        private Menu Respray()
        {
            var m = new Menu("Respray", Title());
            m.OnOpen = () => focus = "default";
            m.Add(new MenuItem("Primary colour", () => menus.Push(ColorList("Primary", () => (int)car.Mods.PrimaryColor, c => car.Mods.PrimaryColor = (VehicleColor)c, 500))));
            m.Add(new MenuItem("Secondary colour", () => menus.Push(ColorList("Secondary", () => (int)car.Mods.SecondaryColor, c => car.Mods.SecondaryColor = (VehicleColor)c, 400))));
            m.Add(new MenuItem("Pearlescent", () => menus.Push(ColorList("Pearlescent", () => (int)car.Mods.PearlescentColor, c => car.Mods.PearlescentColor = (VehicleColor)c, 800))));
            m.Add(new MenuItem("Wheel colour", () => menus.Push(ColorList("Wheel colour", () => (int)car.Mods.RimColor, c => car.Mods.RimColor = (VehicleColor)c, 400))));
            return m;
        }

        private Menu ColorList(string what, Func<int> get, Action<int> set, long price)
        {
            int installed = get();
            var m = new Menu(what, Title()) { IsShopList = true };
            price = Disc(price, 1);
            var colors = Enum.GetValues(typeof(VehicleColor)).Cast<VehicleColor>().Select(c => (int)c).Distinct().OrderBy(c => c).Where(c => c >= 0 && c <= 160).ToList();
            m.OnHighlight = i => set(colors[i]);
            m.OnBack = () => { set(installed); menus.Pop(); };
            foreach (var c in colors)
            {
                int col = c;
                m.Add(new MenuItem(Pretty(((VehicleColor)col).ToString()), () =>
                {
                    if (col == installed) return;
                    if (!Pay(price, what)) return;
                    installed = col; Bought(what + ": " + Pretty(((VehicleColor)col).ToString()), price);
                    if (what == "Primary") Police.PursuitManager.CoolDownIdentity(rec, 1f);
                }) { Value = () => col == installed ? "~g~CURRENT" : "$" + price.ToString("N0") });
            }
            m.Selected = Math.Max(0, colors.IndexOf(installed));
            return m;
        }

        private Menu Tint()
        {
            string[] names = { "None", "Pure black", "Dark smoke", "Light smoke", "Stock", "Limo", "Green" };
            int installed = Function.Call<int>(Hash.GET_VEHICLE_WINDOW_TINT, car);
            if (installed < 0) installed = 0;
            var m = new Menu("Window tint", Title()) { IsShopList = true };
            m.OnHighlight = i => Function.Call(Hash.SET_VEHICLE_WINDOW_TINT, car, i);
            m.OnBack = () => { Function.Call(Hash.SET_VEHICLE_WINDOW_TINT, car, installed); menus.Pop(); };
            for (int i = 0; i < names.Length; i++)
            {
                int t = i;
                m.Add(new MenuItem(names[t], () => { if (t == installed || !Pay(300, "tint")) return; installed = t; Bought("Window tint: " + names[t], 300); })
                { Value = () => t == installed ? "~g~CURRENT" : "$300" });
            }
            return m;
        }

        private Menu Livery()
        {
            int count = Function.Call<int>(Hash.GET_VEHICLE_LIVERY_COUNT, car);
            int installed = Function.Call<int>(Hash.GET_VEHICLE_LIVERY, car);
            var m = new Menu("Livery", Title()) { IsShopList = true };
            m.OnHighlight = i => Function.Call(Hash.SET_VEHICLE_LIVERY, car, i);
            m.OnBack = () => { Function.Call(Hash.SET_VEHICLE_LIVERY, car, installed); menus.Pop(); };
            for (int i = 0; i < count; i++)
            {
                int l = i;
                m.Add(new MenuItem("Livery " + (l + 1), () => { if (l == installed || !Pay(900, "livery")) return; installed = l; Bought("Livery " + (l + 1), 900); })
                { Value = () => l == installed ? "~g~CURRENT" : "$900" });
            }
            return m;
        }

        private Menu BuildSheet()
        {
            var m = new Menu("Build sheet", Title());
            m.Add(new MenuItem("Spent on modifications") { Value = () => "$" + rec.Stats.CustomizationSpent.ToString("N0") });
            m.Add(new MenuItem("Modifications") { Value = () => rec.Stats.ModificationCount.ToString() });
            m.Add(new MenuItem("Repairs") { Value = () => rec.Stats.Repairs.ToString() });
            foreach (var h in Enumerable.Reverse(rec.BuildHistory).Take(20)) { var line = h; m.Add(new MenuItem(line) { Enabled = false }); }
            return m;
        }

        // ------------------------------------------------------------------ generic mod list
        private void AddModMenu(Menu parent, string label, int type, double factor, string camFocus, bool cosmetic = false)
        {
            int count = Function.Call<int>(Hash.GET_NUM_VEHICLE_MODS, car, type);
            if (count <= 0) return;
            parent.Add(new MenuItem(label, () => menus.Push(ModList(label, type, count, factor, camFocus, cosmetic)))
            { Value = () => { int i = Function.Call<int>(Hash.GET_VEHICLE_MOD, car, type); return i < 0 ? "Stock" : (cosmetic ? (i + 1) + "/" + count : "Level " + (i + 1)); } });
        }

        private Menu ModList(string label, int type, int count, double factor, string camFocus, bool cosmetic)
        {
            int installed = Function.Call<int>(Hash.GET_VEHICLE_MOD, car, type);
            var m = new Menu(label, Title()) { IsShopList = true };
            m.OnOpen = () => focus = camFocus;
            var opts = Enumerable.Range(-1, count + 1).ToList();
            int tab = curTab;
            Func<int, long> price = i =>
            {
                if (i < 0) return 0;
                if (cosmetic) return Disc(PricingEngine.Round((200 + bp * factor) * (1 + i * 0.15)), tab);
                return Disc(PricingEngine.Round((800 + bp * factor) * (i + 1)), tab);
            };
            m.OnHighlight = i => Function.Call(Hash.SET_VEHICLE_MOD, car, type, opts[i], false);
            m.OnBack = () => { Function.Call(Hash.SET_VEHICLE_MOD, car, type, installed, false); menus.Pop(); };
            foreach (var o in opts)
            {
                int i = o;
                string name = i < 0 ? "Stock" : (cosmetic ? ModName(type, i) : PerfName(type, i));
                m.Add(new MenuItem(name, () =>
                {
                    if (i == installed) return;
                    long p = price(i);
                    if (p > 0 && !Pay(p, label)) return;
                    installed = i; Bought(label + ": " + name, p);
                }) { Value = () => i == installed ? "~g~INSTALLED" : (price(i) == 0 ? "Free" : "$" + price(i).ToString("N0")) });
            }
            m.Selected = installed + 1;
            return m;
        }

        private MenuItem Toggle(string label, int type, long price)
        {
            Func<bool> inst = () => instToggles.Contains(type);
            return new MenuItem(label, () =>
            {
                if (inst()) { Function.Call(Hash.TOGGLE_VEHICLE_MOD, car, type, false); Bought("Removed " + label, 0); return; }
                if (!Pay(price, label)) { Function.Call(Hash.TOGGLE_VEHICLE_MOD, car, type, false); return; }
                Function.Call(Hash.TOGGLE_VEHICLE_MOD, car, type, true); Bought(label, price);
            })
            {
                Value = () => inst() ? "~g~FITTED" : "$" + price.ToString("N0"), Description = () => "Select again to remove (free).",
                OnPreview = () => { if (!inst()) Function.Call(Hash.TOGGLE_VEHICLE_MOD, car, type, true); },
                OnUnpreview = () => Function.Call(Hash.TOGGLE_VEHICLE_MOD, car, type, inst())
            };
        }

        // ------------------------------------------------------------------ repair / money
        private int Condition() { return (int)Math.Round(Math.Max(0, Math.Min(100, (car.EngineHealth + car.BodyHealth) / 20f))); }
        private long RepairCost() { return PricingEngine.Round(Math.Max(0, (2000 - car.EngineHealth - car.BodyHealth) / 2000.0) * (bp * 0.06 + 400)); }

        private void Repair()
        {
            if (Condition() >= 99) return;
            long c = RepairCost();
            if (!Pay(c, "repair")) return;
            Function.Call(Hash.SET_VEHICLE_FIXED, car); Function.Call(Hash.SET_VEHICLE_DEFORMATION_FIXED, car);
            car.EngineHealth = 1000f; car.BodyHealth = 1000f; car.DirtLevel = 0f;
            rec.Stats.Repairs++;
            Physics.SimWorld.NewTyres(car);
            Bought("Full repair", c, countAsMod: false);
        }

        private bool Pay(long price, string what)
        {
            if (price <= 0) return true;
            string tx = "ws:" + rec.Id + ":" + rec.Stats.ModificationCount + ":" + rec.Stats.Repairs + ":" + what;
            if (!money.TrySpend(price, "workshop", what + " (" + Title() + ")", tx, saveNow: false)) { Flash("~r~Not enough cash~s~ ($" + price.ToString("N0") + ")."); return false; }
            return true;
        }

        /// <summary>Rebuilds the menu on screen after a purchase, so newly unlocked options appear without backing out.</summary>
        private void RefreshOpenMenu()
        {
            try
            {
                var cur = menus.Current; if (cur == null || cur.OnOpen == null || cur.IsShopList) return;
                int sel = cur.Selected; cur.OnOpen(); cur.Selected = Math.Max(0, Math.Min(sel, cur.Items.Count - 1));
            }
            catch { }
        }

        private void Bought(string what, long price, bool countAsMod = true)
        {
            pvCompound = pvEcu = pvNos = -1;
            TakeSnapshot();
            if (countAsMod) rec.Stats.ModificationCount++;
            rec.Stats.CustomizationSpent += price;
            rec.BuildHistory.Add(DateTime.Now.ToString("MM-dd") + "  " + what + (price > 0 ? "  $" + price.ToString("N0") : ""));
            if (rec.BuildHistory.Count > 60) rec.BuildHistory.RemoveAt(0);
            vehicles.Capture();
            saves.Save();
            Function.Call(Hash.PLAY_SOUND_FRONTEND, -1, "PURCHASE", "HUD_LIQUOR_STORE_SOUNDSET", true);
            RefreshOpenMenu();
            Flash("~g~" + what);
            if (price > 0) EventBus.Publish(new WorkshopPurchaseEvent(what));
        }

        // ------------------------------------------------------------------ names, camera, HUD
        private string Title() { return !string.IsNullOrEmpty(rec.Nickname) ? rec.Nickname : info != null ? info.Name : rec.Model; }

        private string ModName(int type, int i)
        {
            var label = Function.Call<string>(Hash.GET_MOD_TEXT_LABEL, car, type, i);
            if (!string.IsNullOrEmpty(label))
            {
                var s = Game.GetLocalizedString(label);
                if (!string.IsNullOrEmpty(s) && s != "NULL") return s;
            }
            return "Option " + (i + 1);
        }

        private string PerfName(int type, int i)
        {
            string n = ModName(type, i);
            return n.StartsWith("Option ") ? "Level " + (i + 1) : n;
        }

        private string SlotName(int type)
        {
            var label = Function.Call<string>(Hash.GET_MOD_SLOT_NAME, car, type);
            if (!string.IsNullOrEmpty(label)) { var s = Game.GetLocalizedString(label); if (!string.IsNullOrEmpty(s) && s != "NULL") return s; }
            return "Benny's part " + type;
        }

        private static string Pretty(string enumName) { return Regex.Replace(enumName, "(?<=[a-z])(?=[A-Z0-9])", " "); }

        private void Orbit()
        {
            float dt = Game.LastFrameTime;
            float radius = 5.8f, height = 1.3f, target;
            // right stick / mouse turns the camera around the car, also when a part has framed it; a new focus resets the offset
            if (focus != lastFocus) { lastFocus = focus; userYaw = 0f; userPitch = 0f; }
            float lx = Function.Call<float>(Hash.GET_DISABLED_CONTROL_NORMAL, 0, (int)Control.LookLeftRight);
            float ly = Function.Call<float>(Hash.GET_DISABLED_CONTROL_NORMAL, 0, (int)Control.LookUpDown);
            if (Game.LastInputMethod == InputMethod.GamePad) { userYaw += lx * 140f * dt; userPitch = Math.Max(-0.6f, Math.Min(1.4f, userPitch - ly * 1.2f * dt)); }
            else if (Game.IsControlPressed(Control.Aim) || Function.Call<bool>(Hash.IS_DISABLED_CONTROL_PRESSED, 0, (int)Control.Attack)) { userYaw += lx * 400f * dt; userPitch = Math.Max(-0.6f, Math.Min(1.4f, userPitch - ly * 3f * dt)); }
            switch (focus)
            {
                case "front": target = 25f; radius = 4.3f; height = 1.0f; break;
                case "rear": target = 200f; radius = 4.6f; height = 1.2f; break;
                case "side": target = 95f; radius = 3.8f; height = 0.6f; break;
                default: target = 35f; break;          // no idle spin: the camera stays where you put it
            }
            target += userYaw; height = Math.Max(0.25f, height + userPitch);
            orbit = orbit + ((((target - orbit) % 360f) + 540f) % 360f - 180f) * Math.Min(1f, dt * 4f);
            if (focus.StartsWith("int_"))
            {   // like the base game's mod shop: the camera snaps to the part (from the steering wheel's real position)
                int wb = Function.Call<int>(Hash.GET_ENTITY_BONE_INDEX_BY_NAME, car, "steeringwheel");
                var sw = wb >= 0 ? car.GetPositionOffset(Function.Call<Vector3>(Hash.GET_WORLD_POSITION_OF_ENTITY_BONE, car, wb)) : new Vector3(-0.37f, 0.45f, 0.45f);
                float sx = sw.X; Vector3 c, t;
                switch (focus)
                {
                    case "int_steer": c = new Vector3(sx + 0.42f, sw.Y - 0.55f, sw.Z + 0.18f); t = sw; break;
                    case "int_dials": c = new Vector3(sx + 0.12f, sw.Y - 0.45f, sw.Z + 0.22f); t = sw + new Vector3(0f, 0.22f, 0.1f); break;
                    case "int_plaque": c = new Vector3(sx + 0.05f, sw.Y - 0.5f, sw.Z + 0.25f); t = new Vector3(-sx * 0.9f, sw.Y + 0.02f, sw.Z - 0.02f); break;
                    case "int_shifter": c = new Vector3(sx + 0.25f, sw.Y - 0.75f, sw.Z + 0.3f); t = new Vector3(0f, sw.Y - 0.3f, sw.Z - 0.3f); break;
                    case "int_seats": c = new Vector3(-sx * 0.8f, sw.Y + 0.25f, sw.Z + 0.35f); t = new Vector3(sx, sw.Y - 0.75f, sw.Z - 0.05f); break;
                    case "int_door": c = new Vector3(-sx * 0.5f, sw.Y - 0.55f, sw.Z + 0.2f); t = new Vector3(sx - 0.3f, sw.Y - 0.45f, sw.Z - 0.35f); break;
                    default: c = new Vector3(-sx * 0.6f, sw.Y - 0.7f, sw.Z + 0.3f); t = new Vector3(0f, sw.Y + 0.2f, sw.Z + 0.05f); break;   // dashboard, ornaments
                }
                c += new Vector3((float)Math.Sin(userYaw * Math.PI / 180.0) * 0.15f, 0f, userPitch * 0.1f);
                var cw = car.GetOffsetPosition(c);
                cam.Position = Vector3.Lerp(cam.Position, cw, Math.Min(1f, dt * 5f));
                cam.PointAt(car.GetOffsetPosition(t));
                Function.Call(Hash.SET_ENTITY_LOCALLY_INVISIBLE, Game.Player.Character);
                UI.Studio.Light(car, cw);
                return;
            }
            if (focus == "interior")
            {
                var ip = car.GetOffsetPosition(new Vector3(0.55f, -0.75f, 0.62f));
                cam.Position = Vector3.Lerp(cam.Position, ip, Math.Min(1f, dt * 4f));
                cam.PointAt(car.GetOffsetPosition(new Vector3(-0.35f, 0.9f, 0.35f)));
                Function.Call(Hash.SET_ENTITY_LOCALLY_INVISIBLE, Game.Player.Character);
                UI.Studio.Light(car, ip);
                return;
            }
            double r = orbit * Math.PI / 180.0;
            var local = new Vector3((float)Math.Sin(r) * radius, (float)Math.Cos(r) * radius, height);
            var cp = car.GetOffsetPosition(local);
            UI.Studio.Frame(cam, cp, car.Position + new Vector3(0, 0, 0.15f), 0.24f, 0.14f);   // car sits right of the menu and above the stat strip
            UI.Studio.Light(car, cp);
        }

        // ------------------------------------------------------------------ GTA VI-style shop UI
        // Top left: shop name + tab bar (LB/RB), or "TAB /" + part name inside a category. Left: list with a white
        // highlighted row. Bottom left: price, part name, n / m, ownership. Bottom right: vehicle stat card with
        // live preview deltas and road / off-road rating. Top right: cash, and the shop card on arrival.
        private float[] baseStats; private Menu statsFor;
        private float listSel = -1f;

        private static readonly Color White = Color.FromArgb(255, 245, 245, 245), Dim = Color.FromArgb(255, 170, 170, 175), Ink = Color.FromArgb(255, 18, 18, 22);
        private static readonly Font Cond = Font.ChaletComprimeCologne;

        private static readonly string[] TabIcons = { "award", "palette", "car-front", "gauge", "disc-3", "sparkles", "sliders-horizontal" };

        private void DrawShop(Menu m)
        {
            m.Clamp();
            if (m.VisibleRows > 8) { m.VisibleRows = 8; m.Clamp(); }
            var acc = UI.Th.Accent;
            UI.Ds.HGrad(0f, 0f, 0.42f, 1f, UI.Ds.A(UI.Ds.Bg, 0.55f), UI.Ds.A(UI.Ds.Bg, 0f), 8);
            float x = 0.04f, y = 0.045f, lw = 0.27f;
            bool root = menus.Depth == 1;
            // header card: shop + specialty, then the tab control (root) or breadcrumb (inside a category)
            float hh = UI.Th.Px(root ? 128f : 92f);
            UI.Kit.Glass(x, y, lw, hh, UI.Th.R_Lg);
            float ix = x + UI.Ds.Px(UI.Th.Px(20f)), iw = lw - UI.Ds.Px(UI.Th.Px(40f));
            if (root)
            {
                UI.Ds.TM(UI.Ds.Fit(w.Name.ToUpperInvariant(), 0.62f, iw * 0.62f, Cond), ix, y + UI.Th.Px(30f), 0.62f, UI.Th.Text, Cond);
                if (w.Specialty != null) { float cw2 = UI.Ds.Width(w.Specialty.ToUpperInvariant(), 0.22f, Cond) + UI.Ds.Px(UI.Th.Px(16f)); UI.Kit.Chip(w.Specialty.ToUpperInvariant(), x + lw - UI.Ds.Px(UI.Th.Px(20f)) - cw2, y + UI.Th.Px(30f), UI.Ds.A(UI.Th.Amber, 0.2f), UI.Th.Amber, 0.22f); }
                // tabs: icon buttons in a row, the active one is an accent pill with its name below the row
                float ty = y + UI.Th.Px(60f), th = UI.Th.Px(40f), tcy = ty + th / 2f;
                float kq = UI.Ds.Px(UI.Th.Px(30f));
                UI.Kit.KeyHint(Control.FrontendLb, "", ix, tcy);
                float slotW = (iw - 2 * kq - UI.Ds.Px(UI.Th.Px(16f))) / TabNames.Length, sx = ix + kq + UI.Ds.Px(UI.Th.Px(8f));
                for (int i = 0; i < TabNames.Length; i++)
                {
                    bool on = i == curTab; float bx = sx + i * slotW + UI.Ds.Px(UI.Th.Px(3f)), bw = slotW - UI.Ds.Px(UI.Th.Px(6f));
                    if (on) UI.Kit.Round(bx, ty, bw, th, UI.Th.R_Md, acc);
                    else UI.Kit.Round(bx, ty, bw, th, UI.Th.R_Md, UI.Th.Track);
                    UI.Textures.Draw("li_" + TabIcons[i], bx + bw / 2f, tcy, UI.Th.Px(20f), on ? UI.Th.On(acc) : (i == w.DiscountTab ? UI.Th.Amber : UI.Th.Sub));
                }
                UI.Kit.KeyHint(Control.FrontendRb, "", sx + TabNames.Length * slotW + UI.Ds.Px(UI.Th.Px(6f)), tcy);
                string tn = TabNames[Math.Max(0, Math.Min(TabNames.Length - 1, curTab))] + (w.DiscountTab == curTab ? "   ·   SPECIALTY -15%" : "");
                UI.Ds.TM(tn, ix, y + hh - UI.Th.Px(16f), 0.26f, w.DiscountTab == curTab ? UI.Th.Amber : UI.Th.Sub, Cond);
            }
            else
            {
                UI.Ds.TM(w.Name.ToUpperInvariant() + "  /  " + TabNames[Math.Max(0, Math.Min(TabNames.Length - 1, curTab))], ix, y + UI.Th.Px(26f), 0.24f, acc, Cond);
                UI.Ds.TM(UI.Ds.Fit((m.Title ?? "").ToUpperInvariant(), 0.72f, iw, Cond), ix, y + UI.Th.Px(60f), 0.72f, UI.Th.Text, Cond);
            }
            y += hh + UI.Th.Px(12f);
            // list card
            float rh = UI.Th.Px(48f), pad = UI.Th.Px(10f);
            int first = m.Scroll, n = Math.Min(m.VisibleRows, m.Items.Count - first);
            float ch = Math.Max(1, n) * rh + 2 * pad;
            UI.Kit.Glass(x, y, lw, ch, UI.Th.R_Lg);
            float rx = x + UI.Ds.Px(pad), rw = lw - 2 * UI.Ds.Px(pad);
            float target = y + pad + (m.Selected - first) * rh;
            listSel = listSel < 0 ? target : UI.Ds.Damp(listSel, target, 36f);
            if (m.Items.Count > 0) UI.Kit.Round(rx, listSel, rw, rh - UI.Th.Px(4f), UI.Th.R_Md, acc);
            for (int i = 0; i < n; i++)
            {
                var it = m.Items[first + i]; bool sel = first + i == m.Selected; float cy = y + pad + i * rh + (rh - UI.Th.Px(4f)) / 2f;
                bool onBar = sel && Math.Abs(listSel - target) < rh * 0.5f;
                string label = Clean(it.Label).Replace("  [EXCLUSIVE]", "");
                var fg = onBar ? UI.Th.On(acc) : !it.Enabled ? UI.Th.Faint : UI.Th.Text;
                string v = it.Value != null ? Clean(it.Value()) : "";
                bool owned = v.Contains("INSTALLED") || v.Contains("CURRENT") || v.Contains("FITTED");
                float vw = owned ? UI.Ds.Px(UI.Th.Px(30f)) : string.IsNullOrEmpty(v) ? 0f : Math.Min(rw * 0.42f, UI.Ds.Width(v, 0.3f, Cond));
                UI.Ds.TM(UI.Ds.Fit(label, 0.34f, rw - vw - UI.Ds.Px(UI.Th.Px(40f))), rx + UI.Ds.Px(UI.Th.Px(14f)), cy, 0.34f, fg);
                float vx = rx + rw - UI.Ds.Px(UI.Th.Px(14f));
                if (owned) UI.Textures.Draw("li_list-checks", vx - UI.Ds.Px(UI.Th.Px(10f)), cy, UI.Th.Px(20f), onBar ? fg : UI.Th.Green);
                else if (!string.IsNullOrEmpty(v)) UI.Ds.TM(UI.Ds.Fit(v, 0.3f, rw * 0.42f, Cond), vx, cy, 0.3f, onBar ? fg : UI.Th.Sub, Cond, Alignment.Right);
                if (it.Label.Contains("[EXCLUSIVE]")) UI.Kit.Pill(rx + UI.Ds.Px(UI.Th.Px(4f)), cy - UI.Th.Px(8f), UI.Ds.Px(UI.Th.Px(4f)), UI.Th.Px(16f), UI.Th.Cyan);
            }
            if (m.Items.Count > m.VisibleRows)
            {
                float th2 = rh * m.VisibleRows;
                UI.Kit.Pill(x + lw + UI.Ds.Px(UI.Th.Px(6f)), y + pad, UI.Ds.Px(UI.Th.Px(4f)), th2, UI.Th.Track);
                UI.Kit.Pill(x + lw + UI.Ds.Px(UI.Th.Px(6f)), y + pad + th2 * first / m.Items.Count, UI.Ds.Px(UI.Th.Px(4f)), th2 * m.VisibleRows / m.Items.Count, acc);
            }
            y += ch + UI.Th.Px(12f);
            // purchase / info card
            var cur = m.Items.Count > 0 ? m.Items[m.Selected] : null;
            if (cur != null)
            {
                string v = cur.Value != null ? Clean(cur.Value()) : "";
                bool owned = v.Contains("INSTALLED") || v.Contains("CURRENT") || v.Contains("FITTED");
                string d = cur.Description != null ? Clean(cur.Description()) : null;
                if (m.IsShopList || !string.IsNullOrEmpty(d))
                {
                    int lines = string.IsNullOrEmpty(d) ? 0 : UI.Ds.WrapLines(d, 0.28f, lw - UI.Ds.Px(UI.Th.Px(40f)), Font.ChaletLondon);
                    float bh = (m.IsShopList ? UI.Th.Px(84f) : UI.Th.Px(20f)) + lines * UI.Th.Px(28f) + UI.Th.Px(10f);
                    bh = Math.Min(bh, 0.955f - UI.Th.Px(80f) - y);
                    if (bh > UI.Th.Px(40f))
                    {
                        UI.Kit.Glass(x, y, lw, bh, UI.Th.R_Lg);
                        float by2 = y + UI.Th.Px(14f);
                        if (m.IsShopList)
                        {
                            string price = owned ? "OWNED" : v.StartsWith("$") ? v.Split(' ')[0] : (v.Length > 0 ? v.ToUpperInvariant() : "");
                            UI.Ds.TM(price, ix, by2 + UI.Th.Px(22f), 0.85f, owned ? UI.Th.Green : UI.Th.Text, Cond);
                            bool excl = cur.Label.Contains("[EXCLUSIVE]");
                            if (excl) UI.Kit.Chip("EXCLUSIVE", x + lw - UI.Ds.Px(UI.Th.Px(20f)) - UI.Ds.Width("EXCLUSIVE", 0.22f, Cond) - UI.Ds.Px(UI.Th.Px(16f)), by2 + UI.Th.Px(22f), UI.Ds.A(UI.Th.Cyan, 0.2f), UI.Th.Cyan, 0.22f);
                            by2 += UI.Th.Px(52f);
                        }
                        if (!string.IsNullOrEmpty(d)) UI.Ds.T(d, ix, by2, 0.28f, UI.Th.Sub, Font.ChaletLondon, Alignment.Left, lw - UI.Ds.Px(UI.Th.Px(40f)));
                    }
                }
            }
            // cash capsule (top right)
            string cash = "$" + saves.Data.Cash.ToString("N0");
            float cwid = UI.Ds.Width(cash, 0.56f, Cond) + UI.Ds.Px(UI.Th.Px(44f)), chh = UI.Th.Px(50f);
            UI.Kit.Glass(0.96f - cwid, 0.045f, cwid, chh, chh * 1080f / 2f);
            UI.Ds.TM(cash, 0.96f - cwid / 2f, 0.045f + chh / 2f, 0.56f, UI.Th.Text, Cond, Alignment.Center);
            // shop card on arrival
            if (Game.GameTime < shopCardUntil)
            {
                float a = UI.Ds.Clamp01((shopCardUntil - Game.GameTime) / 500f), cw = 0.25f, cx = 0.96f - cw, cy0 = 0.045f + chh + UI.Th.Px(12f);
                int lines = UI.Ds.WrapLines(w.Description ?? "", 0.28f, cw - UI.Ds.Px(UI.Th.Px(40f)), Font.ChaletLondon);
                float bh = UI.Th.Px(66f) + lines * UI.Th.Px(28f);
                UI.Kit.Glass(cx, cy0, cw, bh, UI.Th.R_Lg, a);
                UI.Ds.TM(w.Name.ToUpperInvariant(), cx + UI.Ds.Px(UI.Th.Px(20f)), cy0 + UI.Th.Px(28f), 0.5f, UI.Ds.A(UI.Th.Text, a), Cond);
                UI.Ds.T(w.Description ?? "", cx + UI.Ds.Px(UI.Th.Px(20f)), cy0 + UI.Th.Px(50f), 0.28f, UI.Ds.A(UI.Th.Sub, a), Font.ChaletLondon, Alignment.Left, cw - UI.Ds.Px(UI.Th.Px(40f)));
            }
            DrawStatCard(m);
            if (note != null && Game.GameTime < noteUntil)
            {
                string nt = Clean(note); float nw = UI.Ds.Width(nt, 0.32f) + UI.Ds.Px(UI.Th.Px(48f)), nh = UI.Th.Px(48f);
                UI.Kit.Glass(0.5f - nw / 2, 0.045f, nw, nh, nh * 1080f / 2f, 1f, true);
                UI.Ds.TM(nt, 0.5f, 0.045f + nh / 2f, 0.32f, UI.Th.Text, Font.ChaletLondon, Alignment.Center);
            }
            bool adjust = cur != null && cur.Enabled && cur.OnAdjust != null;
            if (root) Buttons.Draw(Control.FrontendLb, "", Control.FrontendRb, "Category", Control.FrontendAccept, "Select", Control.FrontendRs, UI.SpecPanel.PromptLabel, Control.FrontendCancel, "Exit");
            else if (adjust) Buttons.Draw(Control.FrontendLeft, "", Control.FrontendRight, "Adjust", Control.FrontendAccept, "Select", Control.FrontendCancel, "Back");
            else Buttons.Draw(Control.FrontendAccept, m.IsShopList ? "Buy" : "Select", Control.FrontendRs, UI.SpecPanel.PromptLabel, Control.FrontendCancel, "Back");
        }

        private static void Key(float x, float y, string k)
        {
            float kw = UI.Ds.Px(0.024f);
            UI.Ds.Rect(x, y, kw, 0.022f, Color.FromArgb(255, 235, 235, 235));
            UI.Ds.T(k, x + kw / 2, y - 0.0005f, 0.3f, Ink, Cond, Alignment.Center);
        }

        // ---------- stats (0-10), computed live from the car's current parts, so highlighting a part previews it
        private float[] Stats() { return Stats(false); }
        private float[] Stats(bool installed)
        {
            float spd0 = info != null ? info.MaxSpeed : 45f, acc0 = info != null ? info.Acceleration : 0.25f, brk0 = info != null ? info.Braking : 0.6f, trc0 = info != null ? info.Traction : 2.2f;
            Func<int, int> lv = t => { int v; return installed ? (instMods.TryGetValue(t, out v) ? v + 1 : 0) : Function.Call<int>(Hash.GET_VEHICLE_MOD, car, t) + 1; };
            bool turbo = installed ? instToggles.Contains(18) : Function.Call<bool>(Hash.IS_TOGGLE_MOD_ON, car, 18);
            int ecu = installed || pvEcu < 0 ? rec.EcuLevel : pvEcu, nos = installed || pvNos < 0 ? rec.NosLevel : pvNos, cmp = installed || pvCompound < 0 ? rec.TyreCompound : pvCompound;
            int eng = lv(11), brk = lv(12), box = lv(13), sus = lv(15), arm = lv(16);
            float speed = Scale(spd0, 35f, 95f) + eng * 0.12f + (turbo ? 0.2f : 0) + ecu * 0.1f + box * 0.05f;
            float accel = Scale(acc0, 0.12f, 0.55f) + eng * 0.22f + box * 0.15f + (turbo ? 0.3f : 0) + ecu * 0.12f + nos * 0.2f;
            float comp = FitmentManager.CompoundGrip[Math.Max(0, Math.Min(5, cmp))];
            float asphalt = Scale(trc0 * comp, 1.5f, 3.4f) * 0.75f + Scale(brk0, 0.3f, 1.6f) * 0.25f + brk * 0.1f + sus * 0.12f - (cmp == 4 ? 0.6f : 0);
            var cls = info != null ? info.Class : VehicleClass.Sedans;
            bool offWheels = (installed ? instWheelType : car.Mods.WheelType) == VehicleWheelType.Offroad;
            float offroad = (cls == VehicleClass.OffRoad ? 7.5f : cls == VehicleClass.SUVs ? 6f : cls == VehicleClass.Vans || cls == VehicleClass.Utility ? 4.5f : 3f) + (offWheels ? 1.2f : 0) - sus * 0.25f - (cmp >= 2 ? 0.8f : 0);
            float mass = 1500f; try { mass = car.HandlingData.Mass; } catch { }
            float strength = Scale(mass, 900f, 3500f) * 0.7f + 1.2f + arm * 0.35f;
            return new[] { Clamp10(speed), Clamp10(accel), Clamp10(asphalt), Clamp10(offroad), Clamp10(strength) };
        }
        private static float Scale(float v, float lo, float hi) { return Math.Max(0f, Math.Min(10f, (v - lo) / (hi - lo) * 10f)); }
        private static float Clamp10(float v) { return Math.Max(0.5f, Math.Min(10f, v)); }

        /// <summary>Stat strip along the bottom (never over the car): five stats with live preview deltas + ratings.</summary>
        private void DrawStatCard(Menu m)
        {
            UI.SpecPanel.HandleToggle();
            var live = Drivetrain.ForDisplay(car, rec);
            bool real = UI.SpecPanel.Real && live != null;
            var st = Stats(false);
            baseStats = Stats(true);
            float x0 = 0.35f, x1 = 0.96f, h = UI.Th.Px(real ? 136f : 118f), top = 1f - UI.Th.Px(96f) - h;
            if (real) UI.SpecPanel.Curve(live, x1 - 0.3f, top - UI.Th.Px(14f) - UI.Th.Px(180f), 0.3f, UI.Th.Px(180f));
            UI.Kit.Glass(x0, top, x1 - x0, h, UI.Th.R_Lg);
            float ix = x0 + UI.Ds.Px(UI.Th.Px(22f)), iw = x1 - x0 - UI.Ds.Px(UI.Th.Px(44f));
            string head = (info != null ? info.Make.ToUpperInvariant() + "  " : "") + Title().ToUpperInvariant();
            int road = (int)Math.Round((st[0] * 0.35f + st[1] * 0.35f + st[2] * 0.3f) * 100f);
            int off = (int)Math.Round((st[0] * 0.25f + st[1] * 0.3f + st[3] * 0.45f) * 100f);
            float chipW = UI.Ds.Width("ROAD " + road, 0.26f, Cond) + UI.Ds.Width("OFF-ROAD " + off, 0.26f, Cond) + UI.Ds.Px(UI.Th.Px(48f));
            UI.Ds.TM(UI.Ds.Fit(head, 0.4f, iw - chipW - UI.Ds.Px(UI.Th.Px(220f)), Cond), ix, top + UI.Th.Px(28f), 0.4f, UI.Th.Text, Cond);
            float cx = x1 - UI.Ds.Px(UI.Th.Px(22f)) - chipW;
            if (live != null) { string an = UI.SpecPanel.Chip(live); UI.Kit.Chip(an, cx - UI.Ds.Width(an, 0.22f, Cond) - UI.Ds.Px(UI.Th.Px(28f)), top + UI.Th.Px(28f), UI.Th.Track, UI.Th.Sub, 0.22f); }
            cx += UI.Kit.Chip("ROAD " + road, cx, top + UI.Th.Px(28f), UI.Th.Accent, UI.Th.On(UI.Th.Accent), 0.26f) + UI.Ds.Px(UI.Th.Px(8f));
            UI.Kit.Chip("OFF-ROAD " + off, cx, top + UI.Th.Px(28f), UI.Th.Amber, UI.Th.On(UI.Th.Amber), 0.26f);
            if (real)
            {
                var cells = UI.SpecPanel.Cells(live);
                int[] pick = { 0, 1, 2, 4, 5 };
                float gap0 = UI.Ds.Px(UI.Th.Px(20f)), cw0 = (iw - gap0 * 4) / 5f;
                for (int i = 0; i < 5; i++)
                {
                    var c = cells[pick[i]]; float px = ix + i * (cw0 + gap0);
                    UI.Ds.TM(c[0], px, top + UI.Th.Px(62f), 0.22f, UI.Th.Sub, Cond);
                    UI.Ds.TM(UI.Ds.Fit(c[1], 0.38f, cw0, Cond), px, top + UI.Th.Px(86f), 0.38f, UI.Th.Text, Cond);
                    UI.Ds.TM(UI.Ds.Fit(c[2], 0.2f, cw0, UI.Ds.Body), px, top + UI.Th.Px(110f), 0.2f, UI.Th.Sub, UI.Ds.Body);
                }
                return;
            }
            string[] names = { "SPEED", "ACCELERATION", "HANDLING", "OFF-ROAD", "STRENGTH" };
            float gap = UI.Ds.Px(UI.Th.Px(20f)), cw = (iw - gap * 4) / 5f;
            for (int i = 0; i < 5; i++)
            {
                float px = ix + i * (cw + gap), v = st[i], b = baseStats != null ? baseStats[i] : v;
                float ly = top + UI.Th.Px(66f), by = top + UI.Th.Px(88f), bh = UI.Th.Px(7f);
                UI.Ds.TM(names[i], px, ly, 0.24f, UI.Th.Sub, Cond);
                UI.Ds.TM(v.ToString("0.0"), px + cw, ly, 0.34f, v > b + 0.05f ? UI.Th.Green : v < b - 0.05f ? UI.Th.Red : UI.Th.Text, Cond, Alignment.Right);
                UI.Kit.Bar(px, by, cw, bh, Math.Max(v, b) / 10f, v > b ? UI.Th.Green : v < b ? UI.Th.Red : UI.Th.Text);
                UI.Kit.Pill(px, by, Math.Max(UI.Ds.Px(bh), cw * Math.Min(v, b) / 10f), bh, UI.Th.Text);
            }
        }

        private static string Clean(string s) { return string.IsNullOrEmpty(s) ? s : Regex.Replace(s, "~[a-zA-Z]~", ""); }

        private void Flash(string s) { note = s; noteUntil = Game.GameTime + 3500; }
        private static void Rect(float x, float y, float w, float h, Color c) { UI.Ds.Rect(x, y, w, h, c); }
        private static void Text(string s, float x, float y, float scale, Color c, Font f, Alignment a = Alignment.Left, float wrap = 0f)
        {   // SHVDN's text splitter can throw when another script draws long text in the same frame: skip that one label, keep the workshop open
            MidnightClub.UI.Ds.Txt(s, x, y, MidnightClub.UI.Ds.Eff(scale), c, f, a, false, true, wrap);
        }
    }
}
