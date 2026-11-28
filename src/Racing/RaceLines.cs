using System;
using System.Collections.Generic;
using System.Linq;
using GTA;
using GTA.Math;
using GTA.Native;
using MidnightClub.Core;
using MidnightClub.Economy;
using MidnightClub.Persistence;
using MidnightClub.UI;

namespace MidnightClub.Racing
{
    /// <summary>Career race lines (Midnight Club LA style): each crew runs a line of six events, raced in order, with
    /// the crew leader talking you through it. Lines open with the story chapters and finishing a line is a story goal,
    /// so the lines are the main path through the career; the ~400 calendar events are the open-world filler.
    /// The events are picked from the generated calendar (so they're stable) and get their own ids.</summary>
    public static class RaceLines
    {
        public sealed class Step { public RaceType Type; public int Tier; public string Title, Intro, Outro; }
        public sealed class Line { public string Id; public int Chapter; public long Cash; public Step[] Steps; }

        private static Step S(RaceType t, int tier, string title, string intro, string outro) { return new Step { Type = t, Tier = tier, Title = title, Intro = intro, Outro = outro }; }

        public static readonly Line[] Lines =
        {
            new Line { Id = "southside", Chapter = 0, Cash = 12000, Steps = new[] {
                S(RaceType.Sprint, 1, "Proving Ground", "Dee: New face, nice car. Everybody says that. Run with my people from here and we'll see if you're more than a paint job.", "Dee: Okay. You can drive. Don't let it go to your head."),
                S(RaceType.TimeTrial, 1, "The Clock Doesn't Lie", "Dee: No traffic in your mirror this time, just my time on the board. Beat it.", "Dee: Under my time. I'm not happy about it, but I'm impressed."),
                S(RaceType.HeadToHead, 1, "One on One", "Dee: My cousin thinks you got lucky. Show him what lucky looks like.", "Dee: He won't stop talking about it. Good."),
                S(RaceType.Circuit, 1, "Davis Loop", "Dee: Laps now. Anyone can be quick once; do it three times without binning it.", "Dee: Consistent. That's what separates drivers from tourists."),
                S(RaceType.Elimination, 2, "Last One Out", "Dee: Full grid, last car out every thirty seconds. Stay out of the back.", "Dee: Still standing at the end. The Kings remember that."),
                S(RaceType.Sprint, 2, "Kings of the South", "Dee: Final test. Win this and the Southside knows your name.", "Dee: You run with the Kings now. Go make some noise uptown.") } },
            new Line { Id = "vinewood", Chapter = 1, Cash = 20000, Steps = new[] {
                S(RaceType.Sprint, 2, "Sunset Strip", "Lexi: Uptown we race for an audience. Make it look expensive.", "Lexi: Pretty. People were filming."),
                S(RaceType.Circuit, 2, "Velvet Rope", "Lexi: My loop, my rules. Three laps, and nobody touches my paint.", "Lexi: Clean. You'd be surprised how rare that is."),
                S(RaceType.Drift, 2, "Hollywood Angles", "Lexi: Speed is nice; style sells. Hold it sideways through the hills.", "Lexi: That one goes on the channel."),
                S(RaceType.HeadToHead, 3, "Red Carpet Run", "Lexi: A producer bet me you'd fold under pressure. Prove him wrong.", "Lexi: He paid up. I owe you a drink."),
                S(RaceType.Elimination, 3, "Final Cut", "Lexi: Big grid, big names. The slow ones get cut.", "Lexi: You made the final cut."),
                S(RaceType.Sprint, 3, "Velvet Crown", "Lexi: Win this and Vinewood is yours as much as mine.", "Lexi: Welcome to the Velvet. Don't scratch the city.") } },
            new Line { Id = "dust", Chapter = 2, Cash = 28000, Steps = new[] {
                S(RaceType.Offroad, 2, "First Dust", "Ruben: City kid in the desert. Bring tyres with some bite, the trail eats slicks.", "Ruben: Not bad for asphalt blood."),
                S(RaceType.Rally, 2, "Pace Notes", "Ruben: A real stage. Listen to the notes, trust them, and don't lift.", "Ruben: You listened. Most don't."),
                S(RaceType.HillClimb, 3, "Climb", "Ruben: Up the mountain against the clock. Grip first, horsepower second.", "Ruben: The mountain likes you."),
                S(RaceType.CrossCountry, 3, "No Roads", "Ruben: Markers only. Pick your own line across the land.", "Ruben: Good line. You read the ground."),
                S(RaceType.Offroad, 4, "Devil's Run", "Ruben: The whole crew on one trail. Dust in your eyes the whole way.", "Ruben: You ate their dust and then they ate yours."),
                S(RaceType.Rally, 4, "Dust Devil", "Ruben: Last stage. Fast, rough, no mistakes.", "Ruben: You're a Dust Devil now. The desert's yours whenever you want it.") } },
            new Line { Id = "smoke", Chapter = 3, Cash = 32000, Steps = new[] {
                S(RaceType.Drift, 2, "Feel the Rear", "Kenji: Forget lap times. Feel the rear go and catch it with the throttle.", "Kenji: You caught it. Now do it on purpose."),
                S(RaceType.Gymkhana, 2, "Pillars", "Kenji: Donuts around the pillars, spins, close calls. Show me control.", "Kenji: Control. Good."),
                S(RaceType.Drift, 3, "Port Touge", "Kenji: Tighter roads, more angle. Keep it linked.", "Kenji: That's a proper run."),
                S(RaceType.Gymkhana, 3, "Showtime", "Kenji: The crowd is bigger tonight. Give them smoke.", "Kenji: They loved it."),
                S(RaceType.Drift, 4, "Smoke Signals", "Kenji: My favourite road. Respect it and it gives back.", "Kenji: You respected it."),
                S(RaceType.Drift, 5, "Theory, Proven", "Kenji: Final run. Everything you learned, one road.", "Kenji: Smoke Theory has a new member. Keep your tyres warm.") } },
            new Line { Id = "quarter", Chapter = 4, Cash = 40000, Steps = new[] {
                S(RaceType.Drag, 2, "Christmas Tree", "Tasha: Watch the lights, not the other lane. Launch on green.", "Tasha: Good reaction. Do it again."),
                S(RaceType.Moto, 2, "Two Wheels", "Tasha: The Saints ride too. Get on a bike and keep up.", "Tasha: Look at you, lane splitter."),
                S(RaceType.Drag, 3, "Shift Light", "Tasha: Faster cars now. Shift on the light, not your gut.", "Tasha: Clean shifts. That's where races are won."),
                S(RaceType.Moto, 3, "Wheelie Row", "Tasha: Bike grid, full throttle, no mercy.", "Tasha: You're getting scary on those."),
                S(RaceType.Drag, 4, "Saints' Strip", "Tasha: My best driver in the other lane. He doesn't lose.", "Tasha: He lost."),
                S(RaceType.Drag, 5, "Quarter Mile Saint", "Tasha: Last one. Whole crew betting on it.", "Tasha: You're a Saint now. The strip is yours.") } },
            new Line { Id = "syndicate", Chapter = 5, Cash = 60000, Steps = new[] {
                S(RaceType.Sprint, 4, "The Invitation", "Marco: The Syndicate doesn't race for fun. We race for the city. Show me you belong.", "Marco: Fast. But fast is the entry fee here."),
                S(RaceType.Circuit, 4, "Rockford Ring", "Marco: Laps through the money district. Big cars, big egos.", "Marco: The egos got smaller."),
                S(RaceType.Elimination, 4, "Hostile Takeover", "Marco: Full grid of my best. The slow get cut.", "Marco: You cut my best. Interesting."),
                S(RaceType.Sprint, 5, "Del Perro Pier to Downtown", "Marco: The run every legend in this city has done. Your turn.", "Marco: Now you're a legend's story."),
                S(RaceType.HeadToHead, 5, "Me and You", "Marco: Just us. No crew, no excuses.", "Marco: Nobody's done that in years."),
                S(RaceType.Circuit, 5, "The Syndicate", "Marco: Last race. Win it and the President will hear your name.", "Marco: The Syndicate stands behind you. The President is next.") } },
        };

        private static SaveManager saves; private static TransactionManager money; private static RaceManager races; private static MenuStack stack;
        private static readonly Dictionary<string, RaceDefinition> byId = new Dictionary<string, RaceDefinition>();

        public static void Init(SaveManager s, TransactionManager m, RaceManager r, MenuStack st)
        {
            saves = s; money = m; races = r; stack = st;
            EventBus.Subscribe<RaceFinishedEvent>(OnRace);
        }

        public static Line Of(string id) { return Lines.FirstOrDefault(l => l.Id == id); }
        public static int Progress(string id) { return Career.Story.Instance != null ? (int)Career.Story.Instance.Count("lineprog:" + id) : 0; }
        public static bool Unlocked(Line l) { return saves != null && saves.Data != null && saves.Data.StoryChapter >= l.Chapter; }
        public static bool Done(Line l) { return Progress(l.Id) >= l.Steps.Length; }
        public static bool IsCurrent(RaceDefinition r) { var l = r.Line != null ? Of(r.Line) : null; return l != null && Unlocked(l) && Progress(l.Id) == r.LineStep; }
        public static RaceDefinition Event(string line, int step) { RaceDefinition r; byId.TryGetValue(line + ":" + step, out r); return r; }
        public static RaceDefinition NextEvent() { foreach (var l in Lines) if (Unlocked(l) && !Done(l)) return Event(l.Id, Progress(l.Id)); return null; }

        /// <summary>Picks each step's route from the calendar: the right kind, near the crew's home, not used twice.</summary>
        public static void Build(RaceManager rm, List<RaceDefinition> cal)
        {
            byId.Clear(); var used = new HashSet<string>();
            foreach (var l in Lines)
            {
                var crew = EventGen.Crew(l.Id);
                for (int k = 0; k < l.Steps.Length; k++)
                {
                    var st = l.Steps[k];
                    var pick = cal.Where(e => e.Kind == st.Type && !used.Contains(e.Id) && e.Points.Count >= 2).OrderBy(e => crew != null ? e.Start.DistanceTo2D(crew.Home) : 0f).FirstOrDefault();
                    if (pick == null) { Log.Warn("Race line " + l.Id + " step " + k + ": no " + st.Type + " route"); continue; }
                    used.Add(pick.Id);
                    var r = new RaceDefinition
                    {
                        Id = "line_" + l.Id + "_" + k, Name = st.Title, Type = pick.Type, Laps = pick.Laps, Opponents = pick.Opponents, Points = pick.Points,
                        Tier = st.Tier, TargetScore = pick.TargetScore, TargetTimeSec = pick.TargetTimeSec, EntryFee = 0, RequiredRep = 0,
                        CashReward = Math.Max(2500, pick.CashReward / Math.Max(1, pick.Tier) * st.Tier * 13 / 10), RepReward = Math.Max(150, pick.RepReward * 3 / 2),
                        Host = crew != null ? crew.Leader : null, Crew = l.Id, Blurb = st.Intro, Line = l.Id, LineStep = k
                    };
                    rm.AddCustomQuiet(r); byId[l.Id + ":" + k] = r;
                }
            }
        }

        private static void OnRace(RaceFinishedEvent e)
        {
            var r = e.Race; if (r.Line == null || !IsCurrent(r)) return;
            var l = Of(r.Line); var res = e.Result; if (l == null || res.Position == 0) return;
            bool ok = r.HasOpponents ? res.Position == 1 : res.Medal == "Gold" || res.Medal == "Silver";
            var st = l.Steps[r.LineStep];
            if (!ok) { Toast.Post("~p~" + (r.Host ?? "Crew") + "~s~: " + (r.HasOpponents ? "Only the win counts. Run it again." : "Silver or better. Run it again."), true); return; }
            Career.Story.Instance.Track("lineprog:" + l.Id, r.LineStep + 1, true);
            if (Career.Progression.Instance != null) { Career.Progression.Instance.Bump("linestep", 1); Career.Progression.Instance.Award(600 + 200 * st.Tier, "Race line"); }
            if (r.LineStep + 1 >= l.Steps.Length)
            {
                money.Earn(l.Cash, 500 + 300 * l.Chapter, "line", "Race line complete: " + EventGen.Crew(l.Id).Name, "line:" + l.Id);
                Career.Story.Instance.Track("line:" + l.Id, 1, true);
                Shard.Big("RACE LINE COMPLETE  ·  " + EventGen.Crew(l.Id).Name.ToUpperInvariant(), st.Outro + "  +$" + l.Cash.ToString("N0"), Shard.Gold, 7000);
            }
            else
            {
                Shard.Mid(EventGen.Crew(l.Id).Name.ToUpperInvariant() + "  ·  " + (r.LineStep + 1) + " / " + l.Steps.Length, st.Outro, Shard.Purple, 6000);
                var nx = Event(l.Id, r.LineStep + 1);
                if (nx != null) Toast.Post("~p~Next race line event~s~: " + nx.Name + ". It's on your map (purple flag).", true);
            }
            saves.IsDirty = true;
            races.EventsChanged();
        }

        // ------------------------------------------------------------------ phone menu
        public static Menu Menu()
        {
            var m = new Menu("Race lines", "The crews of Los Santos");
            m.OnOpen = () =>
            {
                m.Items.Clear();
                foreach (var ll in Lines)
                {
                    var l = ll; var crew = EventGen.Crew(l.Id);
                    m.Add(new MenuItem(crew.Name, () => stack.Push(LineMenu(l)))
                    {
                        Value = () => Done(l) ? "~y~DONE" : !Unlocked(l) ? "CHAPTER " + (l.Chapter + 1) : Progress(l.Id) + " / " + l.Steps.Length,
                        Description = () => crew.Leader + "  ·  " + crew.Turf + ". " + (Unlocked(l) ? "Six events in order. Finishing the line is a story goal." : "Opens with story chapter " + (l.Chapter + 1) + ".")
                    });
                }
            };
            return m;
        }

        private static Menu LineMenu(Line l)
        {
            var crew = EventGen.Crew(l.Id);
            var m = new Menu(crew.Name, crew.Leader);
            m.OnOpen = () =>
            {
                m.Items.Clear();
                int p = Progress(l.Id);
                for (int k = 0; k < l.Steps.Length; k++)
                {
                    var st = l.Steps[k]; int kk = k;
                    m.Add(new MenuItem((k + 1) + ".  " + st.Title) { Enabled = false, Value = () => kk < Progress(l.Id) ? "DONE" : kk == Progress(l.Id) && Unlocked(l) ? "NEXT" : RaceManager.TypeLabel(new RaceDefinition { Type = st.Type.ToString() }), Description = () => st.Intro });
                }
                var ev = Unlocked(l) && !Done(l) ? Event(l.Id, p) : null;
                if (ev != null)
                {
                    m.Add(new MenuItem("~p~Race next event", () => { stack.Close(); races.Lobby(ev); }) { Description = () => ev.Name + ": fast travel to the start line." });
                    m.Add(new MenuItem("Set GPS to next event", () => { Function.Call(Hash.SET_NEW_WAYPOINT, ev.Start.X, ev.Start.Y); stack.Close(); Toast.Post("GPS set to " + ev.Name + "."); }));
                }
                m.Add(new MenuItem("Line reward") { Enabled = false, Value = () => "$" + l.Cash.ToString("N0") });
            };
            return m;
        }
    }
}
