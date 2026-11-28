using System;
using System.Collections.Generic;
using GTA;
using GTA.Native;
using MidnightClub.Core;

namespace MidnightClub.UI
{
    /// <summary>Midnight Club owns the map: every blip the mod creates is registered here; all other blips (Story
    /// missions, vanilla shops, LS Customs...) are hidden while in Midnight Club and restored on the way out.</summary>
    public static class BlipRegistry
    {
        private static readonly HashSet<int> ours = new HashSet<int>();
        private static readonly Dictionary<int, BlipDisplayType> hidden = new Dictionary<int, BlipDisplayType>();
        private static readonly Dictionary<int, int> alphas = new Dictionary<int, int>();
        private static int next; private static bool active;

        public static Blip Own(Blip b) { if (b != null) ours.Add(b.Handle); return b; }

        public static void Init()
        {
            EventBus.Subscribe<ModeChangedEvent>(e => { if (e.To == GameMode.MIDNIGHT_CLUB) { active = true; next = 0; sweep = 0; liveSprites.Clear(); } else if (e.To == GameMode.STORY_MODE || e.To == GameMode.EXITING_MIDNIGHT_CLUB) RestoreAll(); });
            EventBus.Subscribe<MidnightTickEvent>(e => Tick());
        }

        // Finding the game's blips used to walk every blip sprite type (~900 native look-ups) once a second: a hitch.
        // Now a slow sweep walks 48 sprite types per frame to learn which types the game uses, and only those types
        // are re-checked every second. Same result, no spike.
        private static readonly HashSet<int> liveSprites = new HashSet<int>();
        private static int sweep;
        private const int MaxSprite = 1024, SweepPerFrame = 48;

        private static void Tick()
        {
            if (!active) return;
            try
            {
                for (int k = 0; k < SweepPerFrame; k++) { int sp = sweep; sweep = (sweep + 1) % MaxSprite; if (HideSprite(sp)) liveSprites.Add(sp); }
                if (Game.GameTime < next) return;
                next = Game.GameTime + 1000;
                // the game's scripts keep re-showing their blips, so this is re-applied every second
                var dead = new List<int>();
                foreach (int sp in liveSprites) if (!HideSprite(sp)) dead.Add(sp);
                foreach (int sp in dead) liveSprites.Remove(sp);
                ours.RemoveWhere(h => !Function.Call<bool>(Hash.DOES_BLIP_EXIST, h));
            }
            catch (Exception ex) { Log.Error("Blip hiding", ex); active = false; }
        }

        /// <summary>Hides the foreign blips of one sprite type; true when the type has any foreign blip.</summary>
        private static bool HideSprite(int sp)
        {
            if (sp == (int)BlipSprite.Waypoint || sp == (int)BlipSprite.Player || sp == (int)BlipSprite.North || sp == (int)BlipSprite.PoliceOfficer || sp == (int)BlipSprite.PoliceCar || sp == (int)BlipSprite.PoliceHelicopterAnimated) return false;
            bool any = false;
            int h = Function.Call<int>(Hash.GET_FIRST_BLIP_INFO_ID, sp);
            for (int guard = 0; guard < 256 && Function.Call<bool>(Hash.DOES_BLIP_EXIST, h); guard++)
            {
                if (!ours.Contains(h))
                {
                    any = true; var b = new Blip(h);
                    if (!hidden.ContainsKey(h)) { hidden[h] = b.DisplayType; alphas[h] = b.Alpha; }
                    if (b.DisplayType != BlipDisplayType.NoDisplay) b.DisplayType = BlipDisplayType.NoDisplay;
                    if (b.Alpha != 0) b.Alpha = 0;
                }
                h = Function.Call<int>(Hash.GET_NEXT_BLIP_INFO_ID, sp);
            }
            return any;
        }

        public static List<int> OurHandles() { return new List<int>(ours); }

        /// <summary>The mod's own live blips (the Midnight Club radar draws these).</summary>
        public static List<Blip> Ours()
        {
            var l = new List<Blip>(ours.Count);
            foreach (int h in ours) l.Add(new Blip(h));
            return l;
        }

        private static void RestoreAll()
        {
            active = false;
            foreach (var kv in hidden)
                try { var b = new Blip(kv.Key); if (b.Exists()) { b.DisplayType = kv.Value; int a; if (alphas.TryGetValue(kv.Key, out a)) b.Alpha = a; } } catch { }
            hidden.Clear(); alphas.Clear();
        }
    }
}
