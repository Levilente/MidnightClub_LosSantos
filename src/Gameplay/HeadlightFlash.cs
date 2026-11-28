using System;
using GTA;
using GTA.Native;

namespace MidnightClub.Gameplay
{
    /// <summary>Midnight Club's challenge: Y / Triangle (keyboard H) flashes the high beams three times quickly. Races,
    /// outrun battles and car meets start with it. Getting out of the car is a long hold of the same button.</summary>
    public static class HeadlightFlash
    {
        private static int flashAt = -100000, consumedAt = -1; private static bool keyWas;
        /// <summary>Control shown in the prompts (pad: Y / Triangle, keyboard: H).</summary>
        public const Control Prompt = Control.VehicleExit;
        /// <summary>True on the frame the player flashed (once per flash, for whoever asks first in that frame).</summary>
        public static bool JustFlashed { get { int now = Game.GameTime; return now - flashAt < 60 && consumedAt != flashAt && (consumedAt = flashAt) == flashAt; } }
        public static bool Flashing { get { return Game.GameTime - flashAt < 700; } }

        /// <summary>Every frame in Midnight Club.</summary>
        public static void Tick()
        {
            var ped = Game.Player.Character; var car = ped.CurrentVehicle;
            if (car == null || !car.Exists() || car.Driver != ped) { keyWas = false; return; }
            int now = Game.GameTime;
            bool pad = Game.LastInputMethod == InputMethod.GamePad;
            Game.DisableControlThisFrame(Control.VehicleExit);                      // Y / Triangle is the flash button (getting out is off in Midnight Club anyway)
            if (!pad) Game.DisableControlThisFrame(Control.VehicleHeadlight);       // keyboard H flashes instead of switching the lights
            bool held = pad ? Function.Call<bool>(Hash.IS_DISABLED_CONTROL_PRESSED, 0, (int)Control.VehicleExit) : Game.IsKeyPressed(System.Windows.Forms.Keys.H);
            if (held && !keyWas) Fire(car, now);
            keyWas = held;
            // the flash itself: high beams on / off three times in ~0.6 s
            int t = now - flashAt;
            if (t < 700) { bool on = t < 600 && (t / 100) % 2 == 0; Function.Call(Hash.SET_VEHICLE_LIGHTS, car, on ? 2 : 0); Function.Call(Hash.SET_VEHICLE_FULLBEAM, car, on); }
            else if (t < 800) { Function.Call(Hash.SET_VEHICLE_FULLBEAM, car, false); Function.Call(Hash.SET_VEHICLE_LIGHTS, car, 0); }
        }
        private static void Fire(Vehicle car, int now)
        {
            if (now - flashAt < 700) return;
            flashAt = now;
        }
    }
}
