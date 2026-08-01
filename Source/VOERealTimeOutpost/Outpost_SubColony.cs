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
    public class Outpost_SubColony : Outpost
    {
        // ── constants ────────────────────────────────────────────────────────
        public const double RealSecondsPerCycle = 12.0 * 3600.0;
        public const double SwitchRealSeconds   = 3600.0;
        public const double MaxOfflineSeconds   = 7.0 * 24.0 * 3600.0;

        // ── save data ────────────────────────────────────────────────────────
        private long lastProductionTimestamp = 0;
        private long switchStartedTimestamp  = 0;
        private SubColonyMode pendingSwitchMode = SubColonyMode.None;
        public  SubColonyMode CurrentMode       = SubColonyMode.Scavenging;

        // ── tick override ─────────────────────────────────────────────────────
        public override int TicksPerProduction => -1;

        // ── properties ────────────────────────────────────────────────────────
        public bool IsSwitching => switchStartedTimestamp > 0;

        public double SwitchSecondsRemaining
        {
            get
            {
                if (!IsSwitching) return 0;
                double elapsed = (DateTime.UtcNow -
                    DateTimeOffset.FromUnixTimeSeconds(switchStartedTimestamp).UtcDateTime).TotalSeconds;
                return Math.Max(0, SwitchRealSeconds - elapsed);
            }
        }

        public double CycleSecondsRemaining
        {
            get
            {
                if (lastProductionTimestamp == 0) return RealSecondsPerCycle;
                double elapsed = (DateTime.UtcNow -
                    DateTimeOffset.FromUnixTimeSeconds(lastProductionTimestamp).UtcDateTime).TotalSeconds;
                return Math.Max(0, RealSecondsPerCycle - elapsed);
            }
        }

        // ── save / load ───────────────────────────────────────────────────────
        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_Values.Look(ref lastProductionTimestamp, "lastProductionTimestamp", 0L);
            Scribe_Values.Look(ref switchStartedTimestamp,  "switchStartedTimestamp",  0L);
            Scribe_Values.Look(ref pendingSwitchMode,       "pendingSwitchMode",       SubColonyMode.None);
            Scribe_Values.Look(ref CurrentMode,             "currentMode",             SubColonyMode.Scavenging);
        }

        // ── spawn ─────────────────────────────────────────────────────────────
        public override void SpawnSetup()
        {
            base.SpawnSetup();
            Log.Message($"[VOERealTimeOutpost] SpawnSetup: mode={CurrentMode}, timestamp={lastProductionTimestamp}");

            if (lastProductionTimestamp == 0)
            {
                lastProductionTimestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                Log.Message("[VOERealTimeOutpost] First spawn, clock started.");
            }
            else
            {
                ProcessOfflineProduction();
            }
        }

        // ── offline production ────────────────────────────────────────────────
        private void ProcessOfflineProduction()
        {
            if (IsSwitching)
            {
                CheckSwitchCompletion();
                if (IsSwitching)
                {
                    Log.Message("[VOERealTimeOutpost] Still switching offline, no production.");
                    return;
                }
            }

            double now         = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            double elapsedSecs = Math.Min(now - lastProductionTimestamp, MaxOfflineSeconds);
            int    cycles      = (int)(elapsedSecs / RealSecondsPerCycle);

            Log.Message($"[VOERealTimeOutpost] Offline: elapsed={elapsedSecs:F0}s, cycles={cycles}, mode={CurrentMode}");

            if (cycles > 0)
            {
                var things = new List<Thing>();
                for (int i = 0; i < cycles; i++)
                    things.AddRange(ProduceForMode(CurrentMode));

                if (things.Any())
                {
                    Deliver(things);
                    Log.Message($"[VOERealTimeOutpost] Delivered {things.Count} items from {cycles} offline cycles.");
                }

                lastProductionTimestamp += (long)(cycles * RealSecondsPerCycle);
            }
        }

        // ── game tick ─────────────────────────────────────────────────────────
        public override void Tick()
        {
            base.Tick();

            if (IsSwitching && Find.TickManager.TicksGame % 250 == 0)
                CheckSwitchCompletion();

            if (!IsSwitching && Find.TickManager.TicksGame % 500 == 0)
                CheckProductionCycle();
        }

        private void CheckProductionCycle()
        {
            if (lastProductionTimestamp == 0) return;

            double elapsed = (DateTime.UtcNow -
                DateTimeOffset.FromUnixTimeSeconds(lastProductionTimestamp).UtcDateTime).TotalSeconds;

            if (elapsed >= RealSecondsPerCycle)
            {
                Log.Message($"[VOERealTimeOutpost] Cycle complete! elapsed={elapsed:F0}s, mode={CurrentMode}");
                var things = ProduceForMode(CurrentMode).ToList();
                if (things.Any()) Deliver(things);
                lastProductionTimestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            }
        }

        private void CheckSwitchCompletion()
        {
            if (!IsSwitching) return;

            double elapsed = (DateTime.UtcNow -
                DateTimeOffset.FromUnixTimeSeconds(switchStartedTimestamp).UtcDateTime).TotalSeconds;

            if (elapsed >= SwitchRealSeconds)
            {
                Log.Message($"[VOERealTimeOutpost] Switch complete: {CurrentMode} -> {pendingSwitchMode}");
                CurrentMode             = pendingSwitchMode;
                pendingSwitchMode       = SubColonyMode.None;
                switchStartedTimestamp  = 0;
                lastProductionTimestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

                Messages.Message(
                    $"{Label} finished switching to {CurrentMode.Label()}.",
                    new LookTargets(this), MessageTypeDefOf.PositiveEvent);
            }
        }

        // ── switch ────────────────────────────────────────────────────────────
        public void StartSwitch(SubColonyMode target)
        {
            if (target == CurrentMode || IsSwitching) return;

            Log.Message($"[VOERealTimeOutpost] Starting switch: {CurrentMode} -> {target}");
            pendingSwitchMode      = target;
            switchStartedTimestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

            Messages.Message(
                $"{Label} is switching to {target.Label()}. Ready in 1 real-time hour.",
                new LookTargets(this), MessageTypeDefOf.NeutralEvent);
        }

        // ── production ────────────────────────────────────────────────────────
        private IEnumerable<Thing> ProduceForMode(SubColonyMode mode)
        {
            switch (mode)
            {
                case SubColonyMode.Scavenging: return ProduceScavenging();
                case SubColonyMode.Farming:    return ProduceFarming();
                default:
                    Log.Warning($"[VOERealTimeOutpost] No production for mode {mode}");
                    return Enumerable.Empty<Thing>();
            }
        }

        private IEnumerable<Thing> ProduceScavenging()
        {
            float pawnMult = Mathf.Clamp(0.5f + PawnCount * 0.5f, 0.5f, 3f);
            var parms = default(ThingSetMakerParams);
            parms.totalMarketValueRange = new FloatRange(750f * pawnMult, 2000f * pawnMult);
            Log.Message($"[VOERealTimeOutpost] Scavenging: pawns={PawnCount}, range={parms.totalMarketValueRange}");
            return ThingSetMakerDefOf.Reward_ItemsStandard.root.Generate(parms);
        }

        private IEnumerable<Thing> ProduceFarming()
        {
            // TODO: make this more flexible. instead of producing only rice it has to produce every crop. 
            // Default crop: rice. Amount based on Plants skill across all pawns,
            // mirroring the formula from Outpost_Farming (45 / growDays * harvestYield * skill)
            ThingDef ricePlant    = DefDatabase<ThingDef>.GetNamedSilentFail("Plant_Rice");
            ThingDef riceHarvest  = ricePlant?.plant?.harvestedThingDef
                                    ?? DefDatabase<ThingDef>.GetNamed("RawRice");

            int totalPlantsSkill  = CapablePawns.Sum(p => p.skills?.GetSkill(SkillDefOf.Plants)?.Level ?? 0);
            float growDays        = ricePlant?.plant?.growDays ?? 6f;
            float harvestYield    = ricePlant?.plant?.harvestYield ?? 6f;
            int amountPerSkill    = Mathf.FloorToInt(45f / growDays * harvestYield);
            int totalAmount       = Mathf.Max(1, amountPerSkill * totalPlantsSkill);

            Log.Message($"[VOERealTimeOutpost] Farming (rice): plantsSkill={totalPlantsSkill}, amountPerSkill={amountPerSkill}, total={totalAmount}");

            var rice = ThingMaker.MakeThing(riceHarvest);
            rice.stackCount = totalAmount;
            return new List<Thing> { rice };
        }

        // ── debug: adjust timestamp ───────────────────────────────────────────
        /// <summary>
        /// Shift the production timestamp by deltaSeconds.
        /// Negative = closer to firing. If shifting past zero, trigger immediately
        /// and reset cleanly — no carry-over.
        /// </summary>
        public void DebugShiftTimestamp(double deltaSeconds)
        {
            /*
             * if the outpost is in production mode, this effects the production mode timestamp
             * if the outpost is in switching mode, this effects the switch mod timestamp
             */
            if (!IsSwitching)
            {
                lastProductionTimestamp -= (long)deltaSeconds;

                double now     = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                double elapsed = now - lastProductionTimestamp;

                if (elapsed >= RealSecondsPerCycle)
                {
                    Log.Message("[VOERealTimeOutpost] Debug shift triggered production.");
                    // these 3 lines are also called in "CheckProductionCycle"
                    var things = ProduceForMode(CurrentMode).ToList();
                    if (things.Any()) Deliver(things);
                    lastProductionTimestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                }
            }
            else //if (IsSwitching)
            {
                switchStartedTimestamp -= (long)deltaSeconds;

                double now     = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                double elapsed = now - lastProductionTimestamp;

                if (elapsed >= RealSecondsPerCycle)
                {
                    Log.Message("[VOERealTimeOutpost] Debug shift triggered switching.");
                    
                    //these 4 lines are also found in "CheckSwitchCompletion"
                    CurrentMode             = pendingSwitchMode;
                    pendingSwitchMode       = SubColonyMode.None;
                    switchStartedTimestamp  = 0;
                    lastProductionTimestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                    
                    switchStartedTimestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                }
            }
        }

        // ── inspect string ────────────────────────────────────────────────────
        public override string GetInspectString()
        {
            string baseStr = base.GetInspectString();

            if (IsSwitching)
            {
                double hrs  = SwitchSecondsRemaining / 3600.0;
                double mins = (SwitchSecondsRemaining % 3600.0) / 60.0;
                return baseStr + $"\nSwitching to {pendingSwitchMode.Label()}: {(int)hrs}h {(int)mins}m remaining";
            }

            double cHrs  = CycleSecondsRemaining / 3600.0;
            double cMins = (CycleSecondsRemaining % 3600.0) / 60.0;
            return baseStr +
                   $"\nMode: {CurrentMode.Label()}" +
                   $"\nNext production: {(int)cHrs}h {(int)cMins}m (real time)";
        }

        public override string ProductionString() =>
            IsSwitching
                ? $"Switching to {pendingSwitchMode.Label()}..."
                : $"{CurrentMode.Label()} — next cycle in {(int)(CycleSecondsRemaining / 3600)}h {(int)((CycleSecondsRemaining % 3600) / 60)}m";

        // ── gizmos ────────────────────────────────────────────────────────────
        public override IEnumerable<Gizmo> GetGizmos()
        {
            foreach (var g in base.GetGizmos())
                yield return g;

            yield return new Command_Action
            {
                defaultLabel   = "Switch Production",
                defaultDesc    = "Switch what this sub-colony produces. Takes 1 real-time hour.",
                icon           = TexButton.Search,
                action         = () => Find.WindowStack.Add(new Dialog_SwitchProduction(this)),
                Disabled       = IsSwitching,
                disabledReason = IsSwitching ? "Already switching." : null
            };

            if (DebugSettings.ShowDevGizmos)
            {
                yield return new Command_Action
                {
                    defaultLabel = "Dev: -10 hours",
                    defaultDesc  = "Subtract 10 hours from production timer.",
                    action       = () => DebugShiftTimestamp(10 * 3600)
                };
                yield return new Command_Action
                {
                    defaultLabel = "Dev: -1 hour",
                    defaultDesc  = "Subtract 1 hour from production timer.",
                    action       = () => DebugShiftTimestamp(3600)
                };
                yield return new Command_Action
                {
                    defaultLabel = "Dev: +1 hour",
                    defaultDesc  = "Add 1 hour to production timer (delays production).",
                    action       = () =>
                    {
                        lastProductionTimestamp += 3600;
                        Log.Message("[VOERealTimeOutpost] Debug: +1 hour added to timer.");
                    }
                };
                yield return new Command_Action
                {
                    defaultLabel = "Dev: +10 hours",
                    defaultDesc  = "Add 10 hours to production timer (delays production).",
                    action       = () =>
                    {
                        lastProductionTimestamp += 36000;
                        Log.Message("[VOERealTimeOutpost] Debug: +10 hours added to timer.");
                    }
                };
            }
        }
    }

    // ── mode enum ─────────────────────────────────────────────────────────────
    public enum SubColonyMode
    {
        None,
        Scavenging,
        Farming
    }

    public static class SubColonyModeExtensions
    {
        public static string Label(this SubColonyMode mode)
        {
            switch (mode)
            {
                case SubColonyMode.Scavenging: return "Scavenging";
                case SubColonyMode.Farming:    return "Farming (Rice)";
                case SubColonyMode.None:       return "None";
                default:                       return mode.ToString();
            }
        }

        public static string Description(this SubColonyMode mode)
        {
            switch (mode)
            {
                case SubColonyMode.Scavenging:
                    return "Scouts nearby ruins for valuable loot.\n" +
                           "Output scales with pawn count.\n" +
                           "Produces random goods worth 750–2000 silver per cycle.";
                case SubColonyMode.Farming:
                    return "Grows and harvests rice.\n" +
                           "Output scales with cumulative Plants skill.\n" +
                           "Defaults to rice; more crops coming later.";
                default:
                    return "Unknown production mode.";
            }
        }
    }
}