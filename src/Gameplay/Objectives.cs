using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using GTA;
using GTA.Native;
using GTA.UI;
using MidnightClub.Core;
using MidnightClub.Economy;
using MidnightClub.Persistence;
using MidnightClub.Police;
using MidnightClub.Racing;
using MidnightClub.Rivals;
using MidnightClub.UI;
using Font = GTA.UI.Font;

namespace MidnightClub.Gameplay
{
    /// <summary>"New game" guidance: a short chain of starter objectives shown on the HUD, then long-term
    /// milestones (achievements) with rewards. Both listen to events, nothing polls the world.</summary>
    public sealed class Objectives
    {
        private sealed class Goal { public string Id, Title, Text, Brief, Gps; public long Cash, Rep; }
        private sealed class Milestone { public string Id, Name, Desc; public long Cash, Rep; public Func<SaveData, bool> Done; }
        private readonly SaveManager saves;
        private readonly TransactionManager money;
        private int nextMilestoneCheck;

        // Welcome missions: each one teaches a system by doing it. Jules (the club's fixer) briefs you, the GPS points at
        // the place when there is one, and they can be done in any order (only the first open one is on screen).
        private static readonly List<Goal> Chain = new List<Goal>
        {
            new Goal { Id = "garage", Title = "Home base", Text = "Drive into your garage (green garage blip). Inside you pick, swap and sell cars.", Cash = 1000, Rep = 25, Gps = "garage",
                Brief = "Jules: Welcome to the club. First things first: your garage. Pull in, every car you own lives there." },
            new Goal { Id = "workshop", Title = "Make it yours", Text = "Buy any upgrade at an LS Customs workshop. Try the TUNING tab too: changes show live on the car.", Cash = 1500, Rep = 40, Gps = "workshop",
                Brief = "Jules: Stock cars lose. Hit LS Customs: performance parts, wheels, paint, and a TUNING tab to set the car up while you watch." },
            new Goal { Id = "outrun", Title = "Flash 'em", Text = "Get behind a street racer (purple car blip), flash your lights (Y / Triangle, keyboard H) and win the outrun.", Cash = 2000, Rep = 60,
                Brief = "Jules: Out here you don't sign up, you flash your lights. Find a street racer, sit on their bumper, flash, and leave them behind." },
            new Goal { Id = "race", Title = "First win", Text = "Drive to a race (flag blip, GPS set), stop in the marker, flash your lights and win it.", Cash = 2500, Rep = 80, Gps = "race",
                Brief = "Jules: Organised races start the same way: pull into the marker and flash. Win one and people start saying your name." },
            new Goal { Id = "line", Title = "Join a race line", Text = "Win the first Southside Kings race line event (purple flag, or Midnight Hub > Career > Race lines).", Cash = 3000, Rep = 100, Gps = "line",
                Brief = "Jules: The crews run race lines: six events each, in order. That's how you climb. Dee Ramos of the Southside Kings is waiting." },
            new Goal { Id = "style", Title = "Show some style", Text = "Score a near miss or a drift in traffic. Style feeds REP and XP.", Cash = 500, Rep = 30,
                Brief = "Jules: The city watches how you drive. Near misses, drifts, big jumps: all of it counts." },
            new Goal { Id = "photo", Title = "Say cheese", Text = "Take a photo in photo mode (Midnight Hub > Photo mode). The world freezes, fly the drone around.", Cash = 500, Rep = 25,
                Brief = "Jules: Nice car. Prove it: photo mode freezes the city, you fly a drone camera. Snap one." },
            new Goal { Id = "showroom", Title = "Window shopping", Text = "Browse a dealership showroom. Bought cars drive straight out with you.", Cash = 500, Rep = 25, Gps = "showroom",
                Brief = "Jules: You'll want more than one car. Take a look at a dealership; just looking is free." },
            new Goal { Id = "police", Title = "Outrun the law", Text = "Escape a police pursuit: break line of sight and stay out of the red zone.", Cash = 2000, Rep = 80,
                Brief = "Jules: Go fast enough and the cops come. Losing them is part of the job." },
            new Goal { Id = "meet", Title = "Car meet", Text = "Show off your car at a car meet (night or weekend, meet blip), or flash to join one.", Cash = 1000, Rep = 50,
                Brief = "Jules: At night the crews park up and talk cars. Show yours off: it builds REP." },
            new Goal { Id = "rival", Title = "Call out a rival", Text = "Beat a rival in a duel (Midnight Hub > Rivals).", Cash = 4000, Rep = 120,
                Brief = "Jules: Every crew has a name at the top. Call one out. Beat them three times and you take their car." },
        };

        private static readonly List<Milestone> Milestones = new List<Milestone>
        {
            new Milestone { Id = "cars5", Name = "Collector", Desc = "Own 5 cars", Cash = 5000, Rep = 100, Done = d => d.Vehicles.Count >= 5 },
            new Milestone { Id = "cars15", Name = "Curator", Desc = "Own 15 cars", Cash = 25000, Rep = 300, Done = d => d.Vehicles.Count >= 15 },
            new Milestone { Id = "garages3", Name = "Property ladder", Desc = "Own 3 garages", Cash = 10000, Rep = 150, Done = d => d.Garages.Count >= 3 },
            new Milestone { Id = "wins10", Name = "Contender", Desc = "Win 10 races", Cash = 15000, Rep = 250, Done = d => d.RaceHistory.Count(h => h.Position == 1) >= 10 },
            new Milestone { Id = "wins50", Name = "Street legend", Desc = "Win 50 races", Cash = 75000, Rep = 1000, Done = d => d.RaceHistory.Count(h => h.Position == 1) >= 50 },
            new Milestone { Id = "speed250", Name = "Two-fifty", Desc = "Hit 250 km/h", Cash = 5000, Rep = 100, Done = d => d.BestSpeedKmh >= 250 },
            new Milestone { Id = "speed320", Name = "Terminal velocity", Desc = "Hit 320 km/h", Cash = 20000, Rep = 300, Done = d => d.BestSpeedKmh >= 320 },
            new Milestone { Id = "escapes10", Name = "Ghost", Desc = "Escape the police 10 times", Cash = 15000, Rep = 250, Done = d => d.PursuitEscapes >= 10 },
            new Milestone { Id = "style100k", Name = "Showboat", Desc = "Earn 100,000 style points", Cash = 10000, Rep = 200, Done = d => d.StylePointsTotal >= 100000 },
            new Milestone { Id = "km500", Name = "Road warrior", Desc = "Drive 500 km in your cars", Cash = 15000, Rep = 200, Done = d => d.Vehicles.Sum(v => v.Stats.DistanceKm) >= 500 },
            new Milestone { Id = "rivals", Name = "Undisputed", Desc = "Beat all six rivals", Cash = 100000, Rep = 2000, Done = d => d.Rivals.Count(r => r.Defeated) >= 6 },
            new Milestone { Id = "champ", Name = "Champion", Desc = "Win a championship", Cash = 20000, Rep = 400, Done = d => d.Championships.Any(c => c.Finished && c.Points.OrderByDescending(p => int.Parse(p.Value)).First().Key == "You") },
            new Milestone { Id = "elite", Name = "Midnight Club", Desc = "Reach Midnight Club Elite", Cash = 250000, Rep = 0, Done = d => d.CareerTierNotified >= 5 },
        };

        public Func<bool> stackOpen = () => false;
        public static string CurrentText;

        public Objectives(SaveManager saves, TransactionManager money)
        {
            this.saves = saves; this.money = money;
            EventBus.Subscribe<GarageEnteredEvent>(e => Complete("garage"));
            EventBus.Subscribe<WorkshopPurchaseEvent>(e => Complete("workshop"));
            EventBus.Subscribe<ShowroomOpenedEvent>(e => Complete("showroom"));
            EventBus.Subscribe<RaceFinishedEvent>(e => { if (e.Result.Position == 1 && e.Race.HasOpponents) Complete("race"); if (e.RivalId != null && e.Won) Complete("rival"); });
            EventBus.Subscribe<StyleEvent>(e => { if (e.Name == "NEAR MISS" || e.Name == "DRIFT") Complete("style"); });
            EventBus.Subscribe<MeetShowoffEvent>(e => Complete("meet"));
            EventBus.Subscribe<PursuitEndedEvent>(e => { if (e.Escaped) Complete("police"); });
            EventBus.Subscribe<Career.ActivityEvent>(e => { if (e.Kind == "outrun") Complete("outrun"); else if (e.Kind == "photo") Complete("photo"); else if (e.Kind == "linestep") Complete("line"); });
            EventBus.Subscribe<ModeChangedEvent>(e => { if (e.To == GameMode.MIDNIGHT_CLUB) { briefed = null; briefAt = Game.GameTime + 16000; } });
            EventBus.Subscribe<MidnightTickEvent>(e => Tick());
        }

        private Goal Current { get { return Chain.FirstOrDefault(g => !saves.Data.ObjectivesDone.Contains(g.Id)); } }

        /// <summary>Goals can complete in any order; only the first open one is shown.</summary>
        private void Complete(string id)
        {
            if (saves.Data == null || saves.Data.ObjectivesDone.Contains(id)) return;
            var g = Chain.FirstOrDefault(x => x.Id == id); if (g == null) return;
            saves.Data.ObjectivesDone.Add(id);
            money.Earn(g.Cash, g.Rep, "objective", "Objective: " + g.Text, "obj:" + id);
            Function.Call(Hash.PLAY_SOUND_FRONTEND, -1, "CHECKPOINT_PERFECT", "HUD_MINI_GAME_SOUNDSET", true);
            UI.Toast.Post("~g~Objective complete~s~: " + g.Text);
            saves.IsDirty = true;
        }

        private void Tick()
        {
            if (saves.Data == null) return;
            var g = Current;
            CurrentText = g == null ? null : g.Text;
            if (g != null && g.Id != briefed && Game.GameTime > briefAt && !RaceManager.IsRacing && !stackOpen()) Brief(g);
            if (g != null && !RaceManager.IsRacing && !stackOpen() && !Function.Call<bool>(Hash.IS_HELP_MESSAGE_BEING_DISPLAYED) && !Police.PursuitManager.AnyActive)
            {
                // top-left objective list: the main objective with its description, the next ones as titles below
                var open = Chain.Where(q => !saves.Data.ObjectivesDone.Contains(q.Id)).Take(3).ToList();
                float x = 0.022f + UI.HudG.X(3), y = UI.Th.Px(26f) + UI.HudG.Y(3), w = UI.Ds.Px(UI.Th.Px(420f)), pad = UI.Ds.Px(UI.Th.Px(18f));
                var lines = Wrap(g.Text, 0.27f, w - pad * 2f - UI.Ds.Px(UI.Th.Px(46f)));
                float h = UI.Th.Px(64f) + lines.Count * UI.Th.Px(24f) + (open.Count - 1) * UI.Th.Px(30f) + (open.Count > 1 ? UI.Th.Px(12f) : 0f);
                UI.Kit.Glass(x, y, w, h, UI.Th.R_Lg, 1f, true);
                float bs = UI.Th.Px(32f), bcx = x + pad + UI.Ds.Px(bs / 2f), cy = y + UI.Th.Px(34f);
                UI.Kit.Round(bcx - UI.Ds.Px(bs / 2f), cy - bs / 2f, UI.Ds.Px(bs), bs, 16f, UI.Th.Accent);
                UI.Textures.Draw("li_target", bcx, cy, bs * 0.6f, System.Drawing.Color.White);
                float tx = x + pad + UI.Ds.Px(bs) + UI.Ds.Px(UI.Th.Px(14f));
                UI.Ds.TM("MISSION", tx, cy - UI.Th.Px(9f), 0.2f, UI.Th.Accent, UI.Ds.Display);
                UI.Ds.TM(g.Title.ToUpperInvariant(), tx, cy + UI.Th.Px(10f), 0.34f, UI.Th.Text, UI.Ds.Display);
                float ly = y + UI.Th.Px(66f);
                foreach (var l in lines) { UI.Ds.TM(l, tx, ly, 0.27f, UI.Th.Sub); ly += UI.Th.Px(24f); }
                if (open.Count > 1)
                {
                    ly += UI.Th.Px(6f);
                    UI.Textures.DrawBox("px", x + pad, ly - UI.Th.Px(12f), w - pad * 2f, UI.Th.Px(1f), UI.Ds.A(UI.Th.Text, 0.15f));
                    foreach (var o in open.Skip(1)) { UI.Ds.Dot(tx - UI.Ds.Px(UI.Th.Px(14f)), ly + UI.Th.Px(4f), UI.Th.Px(7f), UI.Th.Sub); UI.Ds.TM(o.Title, tx, ly + UI.Th.Px(4f), 0.26f, UI.Th.Sub, UI.Ds.Display); ly += UI.Th.Px(30f); }
                }
            }
            if (Game.GameTime < nextMilestoneCheck) return;
            nextMilestoneCheck = Game.GameTime + 5000;
            foreach (var m in Milestones)
            {
                if (saves.Data.MilestonesDone.Contains(m.Id)) continue;
                bool done; try { done = m.Done(saves.Data); } catch { done = false; }
                if (!done) continue;
                saves.Data.MilestonesDone.Add(m.Id);
                money.Earn(m.Cash, m.Rep, "milestone", "Milestone: " + m.Name, "ms:" + m.Id);
                Function.Call(Hash.PLAY_SOUND_FRONTEND, -1, "MEDAL_GOLD", "HUD_AWARDS", true);
                UI.Shard.Mid("MILESTONE  ·  " + m.Name.ToUpperInvariant(), m.Desc + "   +$" + m.Cash.ToString("N0") + (m.Rep > 0 ? "  +" + m.Rep + " REP" : ""), UI.Shard.Gold, 5000);
                saves.IsDirty = true;
            }
        }

        private string briefed; private int briefAt;
        /// <summary>A new mission: Jules' brief, and the GPS on the place (unless you already set a waypoint).</summary>
        private void Brief(Goal g)
        {
            briefed = g.Id;
            if (g.Brief != null) UI.Toast.Post("~p~" + g.Brief, true);
            try
            {
                var p = Target(g);
                if (p.HasValue && !Function.Call<bool>(Hash.IS_WAYPOINT_ACTIVE)) Function.Call(Hash.SET_NEW_WAYPOINT, p.Value.X, p.Value.Y);
            }
            catch { }
        }

        private GTA.Math.Vector3? Target(Goal g)
        {
            var me = Game.Player.Character.Position;
            switch (g.Gps)
            {
                case "garage":
                    var owned = saves.Data.Garages.Select(o => Garages.OnlineGarageCatalog.All.FirstOrDefault(x => x.Id == o.Id)).Where(x => x != null).Select(x => new GTA.Math.Vector3(x.Entrance[0], x.Entrance[1], x.Entrance[2])).OrderBy(p => p.DistanceTo2D(me)).ToList();
                    return owned.Count > 0 ? owned[0] : (GTA.Math.Vector3?)null;
                case "workshop": return Workshops.WorkshopManager.All.Select(w => w.Position).OrderBy(p => p.DistanceTo2D(me)).First();
                case "showroom": return Dealerships.DealershipDefinitions.Defaults().Select(d => d.Position).OrderBy(p => p.DistanceTo2D(me)).First();
                case "race": { var r = RaceManager.Instance != null ? RaceManager.Instance.NearestOpen(me) : null; return r != null ? r.Start : (GTA.Math.Vector3?)null; }
                case "line": { var r = RaceLines.NextEvent(); return r != null ? r.Start : (GTA.Math.Vector3?)null; }
            }
            return null;
        }

        private static List<string> Wrap(string text, float scale, float maxW)
        {
            var res = new List<string>(); string cur = "";
            foreach (var word in text.Split(' '))
            {
                string t = cur.Length == 0 ? word : cur + " " + word;
                if (UI.Ds.Width(t, scale) > maxW && cur.Length > 0) { res.Add(cur); cur = word; } else cur = t;
            }
            if (cur.Length > 0) res.Add(cur);
            return res;
        }

        public Menu MilestonesMenu()
        {
            var m = new Menu("Milestones", saves.Data.MilestonesDone.Count + " / " + Milestones.Count);
            foreach (var g in Chain) { var x = g; m.Add(new MenuItem("Starter: " + x.Text) { Value = () => saves.Data.ObjectivesDone.Contains(x.Id) ? "~g~DONE" : "", Enabled = false }); }
            foreach (var ms in Milestones)
            {
                var x = ms;
                m.Add(new MenuItem(x.Name) { Value = () => saves.Data.MilestonesDone.Contains(x.Id) ? "~g~DONE" : "$" + x.Cash.ToString("N0"), Description = () => x.Desc + (x.Rep > 0 ? " (+" + x.Rep + " REP)" : "") });
            }
            return m;
        }
    }
}
