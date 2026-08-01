using System;
using System.Collections.Generic;
using System.Linq;
using Outposts;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace VOERealTimeOutpost
{
    /// <summary>
    /// A sub-colony outpost that produces in real wall-clock time instead of game time.
    /// Production cycles are 12 real hours. Offline production is calculated on load,
    /// capped at 7 days to prevent save bloat.
    /// </summary>
    public class Outpost_SubColony : Outpost
    {
        // ── constants ────────────────────────────────────────────────────────
        public const double RealSecondsPerCycle  = 12.0 * 3600.0; // 12 real hours
        public const double SwitchRealSeconds    = 3600.0;         // 1 real hour to switch
        public const double MaxOfflineSeconds    = 7.0 * 24.0 * 3600.0; // 7 day cap

        // ── save data ────────────────────────────────────────────────────────
        // Unix timestamp (seconds since epoch, UTC) of the last production tick
        private long lastProductionTimestamp = 0;

        // Unix timestamp when a switch was initiated (0 = not switching)
        private long switchStartedTimestamp = 0;

        // The production mode we are switching TO (null = not switching)
        private SubColonyMode pendingSwitchMode = SubColonyMode.None;

        // Current production mode
        public SubColonyMode CurrentMode = SubColonyMode.Scavenging;

        // ── tick override ─────────────────────────────────────────────────────
        // Disable game-tick-based production entirely - we handle it ourselves
        public override int TicksPerProduction => -1;

        // ── properties ────────────────────────────────────────────────────────
        public bool IsSwitching => switchStartedTimestamp > 0;

        public double SwitchSecondsRemaining
        {
            get
            {
                if (!IsSwitching) return 0;
                double elapsed = (DateTime.UtcNow - DateTimeOffset.FromUnixTimeSeconds(switchStartedTimestamp).UtcDateTime).TotalSeconds;
                return Math.Max(0, SwitchRealSeconds - elapsed);
            }
        }

        public double CycleSecondsRemaining
        {
            get
            {
                if (lastProductionTimestamp == 0) return RealSecondsPerCycle;
                double elapsed = (DateTime.UtcNow - DateTimeOffset.FromUnixTimeSeconds(lastProductionTimestamp).UtcDateTime).TotalSeconds;
                return Math.Max(0, RealSecondsPerCycle - elapsed);
            }
        }

        // ── save / load ───────────────────────────────────────────────────────
        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_Values.Look(ref lastProductionTimestamp,  "lastProductionTimestamp",  0L);
            Scribe_Values.Look(ref switchStartedTimestamp,   "switchStartedTimestamp",   0L);
            Scribe_Values.Look(ref pendingSwitchMode,        "pendingSwitchMode",        SubColonyMode.None);
            Scribe_Values.Look(ref CurrentMode,              "currentMode",              SubColonyMode.Scavenging);
        }

        // ── spawn ─────────────────────────────────────────────────────────────
        public override void SpawnSetup()
        {
            base.SpawnSetup();
            Log.Message($"[VOERealTimeOutpost] SubColony spawned. CurrentMode={CurrentMode}, lastProductionTimestamp={lastProductionTimestamp}");

            if (lastProductionTimestamp == 0)
            {
                // First spawn - start the clock now
                lastProductionTimestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                Log.Message($"[VOERealTimeOutpost] First spawn, initializing timestamp to {lastProductionTimestamp}");
            }
            else
            {
                // Loaded from save - calculate offline production
                ProcessOfflineProduction();
            }
        }

        // ── offline production calculation ────────────────────────────────────
        private void ProcessOfflineProduction()
        {
            if (IsSwitching)
            {
                Log.Message("[VOERealTimeOutpost] ProcessOfflineProduction: outpost was switching, checking if switch completed.");
                CheckSwitchCompletion();
                if (IsSwitching)
                {
                    Log.Message("[VOERealTimeOutpost] Switch still in progress offline, skipping production.");
                    return;
                }
            }

            double now         = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            double elapsedSecs = now - lastProductionTimestamp;

            // Cap at 7 days
            if (elapsedSecs > MaxOfflineSeconds)
            {
                Log.Message($"[VOERealTimeOutpost] Offline time {elapsedSecs}s exceeds 7-day cap. Capping.");
                elapsedSecs = MaxOfflineSeconds;
            }

            int cyclesCompleted = (int)(elapsedSecs / RealSecondsPerCycle);
            Log.Message($"[VOERealTimeOutpost] Offline: elapsed={elapsedSecs:F0}s, cyclesCompleted={cyclesCompleted}, mode={CurrentMode}");

            if (cyclesCompleted > 0)
            {
                var allThings = new List<Thing>();
                for (int i = 0; i < cyclesCompleted; i++)
                    allThings.AddRange(ProduceForMode(CurrentMode));

                if (allThings.Any())
                {
                    Deliver(allThings);
                    Log.Message($"[VOERealTimeOutpost] Delivered {allThings.Count} things from {cyclesCompleted} offline cycles.");
                }

                // Advance timestamp by exactly the cycles completed
                lastProductionTimestamp += (long)(cyclesCompleted * RealSecondsPerCycle);
            }
        }

        // ── game tick - check real time ───────────────────────────────────────
        public override void Tick()
        {
            // Call base but skip vanilla production (TicksPerProduction = -1 handles that)
            base.Tick();

            // Check switch completion every 250 ticks (~4 seconds)
            if (IsSwitching && Find.TickManager.TicksGame % 250 == 0)
                CheckSwitchCompletion();

            // Check production cycle every 500 ticks (~8 seconds)
            if (!IsSwitching && Find.TickManager.TicksGame % 500 == 0)
                CheckProductionCycle();
        }

        private void CheckProductionCycle()
        {
            if (lastProductionTimestamp == 0) return;

            double now         = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            double elapsedSecs = now - lastProductionTimestamp;

            if (elapsedSecs >= RealSecondsPerCycle)
            {
                Log.Message($"[VOERealTimeOutpost] Production cycle complete! elapsed={elapsedSecs:F0}s, mode={CurrentMode}");
                var things = ProduceForMode(CurrentMode).ToList();
                if (things.Any())
                    Deliver(things);
                lastProductionTimestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            }
        }

        private void CheckSwitchCompletion()
        {
            if (!IsSwitching) return;

            double now     = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            double elapsed = now - switchStartedTimestamp;

            if (elapsed >= SwitchRealSeconds)
            {
                Log.Message($"[VOERealTimeOutpost] Switch complete! Switching from {CurrentMode} to {pendingSwitchMode}");
                CurrentMode              = pendingSwitchMode;
                pendingSwitchMode        = SubColonyMode.None;
                switchStartedTimestamp   = 0;
                lastProductionTimestamp  = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

                Messages.Message(
                    $"{Label} has finished switching production mode to {CurrentMode.Label()}.",
                    new LookTargets(this),
                    MessageTypeDefOf.PositiveEvent);
            }
        }

        // ── switch mode ───────────────────────────────────────────────────────
        public void StartSwitch(SubColonyMode targetMode)
        {
            if (targetMode == CurrentMode)
            {
                Log.Warning($"[VOERealTimeOutpost] StartSwitch called with same mode ({targetMode}). Ignoring.");
                return;
            }
            if (IsSwitching)
            {
                Log.Warning("[VOERealTimeOutpost] StartSwitch called while already switching. Ignoring.");
                return;
            }

            Log.Message($"[VOERealTimeOutpost] Starting switch from {CurrentMode} to {targetMode}");
            pendingSwitchMode      = targetMode;
            switchStartedTimestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

            Messages.Message(
                $"{Label} is switching production to {targetMode.Label()}. Will take 1 real-time hour.",
                new LookTargets(this),
                MessageTypeDefOf.NeutralEvent);
        }

        // ── production ────────────────────────────────────────────────────────
        private IEnumerable<Thing> ProduceForMode(SubColonyMode mode)
        {
            switch (mode)
            {
                case SubColonyMode.Scavenging:
                    return ProduceScavenging();
                default:
                    Log.Warning($"[VOERealTimeOutpost] Unknown mode {mode}, no production.");
                    return Enumerable.Empty<Thing>();
            }
        }

        private IEnumerable<Thing> ProduceScavenging()
        {
            // Mirror Outpost_Scavenging logic:
            // random loot 750-2000 market value, scaled by pawn count
            float pawnMult = Mathf.Clamp(0.5f + PawnCount * 0.5f, 0.5f, 3f);
            var parms = default(ThingSetMakerParams);
            parms.totalMarketValueRange = new FloatRange(750f * pawnMult, 2000f * pawnMult);
            Log.Message($"[VOERealTimeOutpost] ProduceScavenging: pawnCount={PawnCount}, valueRange={parms.totalMarketValueRange}");
            return ThingSetMakerDefOf.Reward_ItemsStandard.root.Generate(parms);
        }

        // ── inspect string ────────────────────────────────────────────────────
        public override string GetInspectString()
        {
            string baseStr = base.GetInspectString();

            if (IsSwitching)
            {
                double hrs  = SwitchSecondsRemaining / 3600.0;
                double mins = (SwitchSecondsRemaining % 3600.0) / 60.0;
                return baseStr +
                    $"\nSwitching to {pendingSwitchMode.Label()}: {(int)hrs}h {(int)mins}m remaining (real time)";
            }

            double cycleHrs  = CycleSecondsRemaining / 3600.0;
            double cycleMins = (CycleSecondsRemaining % 3600.0) / 60.0;
            return baseStr +
                $"\nMode: {CurrentMode.Label()}" +
                $"\nNext production: {(int)cycleHrs}h {(int)cycleMins}m (real time)";
        }

        public override string ProductionString() =>
            IsSwitching
                ? $"Switching to {pendingSwitchMode.Label()}..."
                : $"Producing via {CurrentMode.Label()} every 12 real hours";

        // ── gizmos ────────────────────────────────────────────────────────────
        public override IEnumerable<Gizmo> GetGizmos()
        {
            foreach (var g in base.GetGizmos())
                yield return g;

            yield return new Command_Action
            {
                defaultLabel = "Switch Production",
                defaultDesc  = "Switch what this sub-colony produces. Takes 1 real-time hour.",
                icon         = TexButton.Search,
                action       = () => Find.WindowStack.Add(new Dialog_SwitchProduction(this)),
                Disabled     = IsSwitching,
                disabledReason = IsSwitching ? "Already switching production mode." : null
            };
        }
    }

    // ── production mode enum ──────────────────────────────────────────────────
    public enum SubColonyMode
    {
        None,
        Scavenging
        // Future: Farming, Mining, Hunting, Drilling, Town
    }

    public static class SubColonyModeExtensions
    {
        public static string Label(this SubColonyMode mode)
        {
            switch (mode)
            {
                case SubColonyMode.Scavenging: return "Scavenging";
                case SubColonyMode.None:       return "None";
                default:                       return mode.ToString();
            }
        }

        public static string Description(this SubColonyMode mode)
        {
            switch (mode)
            {
                case SubColonyMode.Scavenging:
                    return "Scouts nearby ruins and abandoned settlements for valuable loot. " +
                           "Output scales with pawn count. Produces random goods worth 750-2000 silver per cycle.";
                default:
                    return "Unknown production mode.";
            }
        }
    }
}
