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
		// hour in seconds = 3600.0 
        public const double RealSecondsPerCycle = 12.0 * 3600.0;
        public const double SwitchRealSeconds   = 3600.0;
        public const double MaxOfflineSeconds   = 7.0 * 24.0 * 3600.0; // a week, aka 7 days

        // ── save data ────────────────────────────────────────────────────────
        // Unix timestamp (seconds since epoch, UTC) of the last production tick
        private long lastProductionTimestamp = 0;
        private long switchStartedTimestamp  = 0;

        // The production mode we are switching TO (null = not switching)
        private SubColonyMode pendingSwitchMode = SubColonyMode.None;

        // Current production mode
        public  SubColonyMode CurrentMode = SubColonyMode.Scavenging; // the outpost defaults to scavening 

        // ── tick override ─────────────────────────────────────────────────────
        // "Disable game-tick-based production entirely - we handle it ourselves"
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
                var things = (ProduceForMode(CurrentMode) ?? Enumerable.Empty<Thing>()).ToList();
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
                case SubColonyMode.FoodProcessingPlant:    return ProduceFoodProcessingPlant();
                case SubColonyMode.Mine: return ProduceMining();
                case SubColonyMode.Town: return ProduceTown(); // Town doesn't return a IEnumerable<THing>. i make it return null.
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

        private IEnumerable<Thing> ProduceFoodProcessingPlant()
        {
			/*
			 * the food processing plant scales based on plants and cooking.
			 * it scales on this because lore-wise the pawns are farming and cooking at the same time
			 *
			 * the farming outpost in VOE uses (45 / growDays * harvestYield * skill)
			 * i'm confused on how that works tbh
			 */ 
            ThingDef packagedSurvivalMealThingDef = DefDatabase<ThingDef>.GetNamedSilentFail("MealSurvivalPack");
            
            int totalPlantsSkill  = CapablePawns.Sum(p => p.skills?.GetSkill(SkillDefOf.Plants)?.Level ?? 0);
            int totalCookingSkill  = CapablePawns.Sum(p => p.skills?.GetSkill(SkillDefOf.Cooking)?.Level ?? 0);
            
            int averagePlantsSkill  = (int)Math.Floor(CapablePawns.Average(p => p.skills?.GetSkill(SkillDefOf.Plants)?.Level ?? 0));
            int averageCookingSkill  = (int)Math.Floor(CapablePawns.Average(p => p.skills?.GetSkill(SkillDefOf.Cooking)?.Level ?? 0));
            
            // this formula is probably fine :-/. people can complain and i'll hcange it. no big E.
            int totalAmount       = Mathf.Max(1,
                                                 (totalCookingSkill / averageCookingSkill) 
                                                 *
                                                 (totalPlantsSkill / averagePlantsSkill)
                                                 );
            
            Log.Message($"[VOERealTimeOutpost] FoodProcessingPlant: plantsSkill={totalPlantsSkill}, totalCookingSkill={totalCookingSkill}, total={totalAmount}");
            var packagedSurvivalMealsVar = ThingMaker.MakeThing(packagedSurvivalMealThingDef);
            packagedSurvivalMealsVar.stackCount = totalAmount;
            return new List<Thing> { packagedSurvivalMealsVar };
        }
        
        /// <summary>
        /// Mines random ores or blocks. No gizmo selection button involved like the normal mine.
        /// 
        /// if it's a ore, there's less of it based on its rarity.
        /// sandstone, limestone, marble, granite, slate : common
        /// steel : common
        /// jade, uranuim : uncommon
        /// components (compacted machinery), gold, plasteel, silver : rare
        ///
        /// scales with total colonist mining skill.
        /// </summary>
        /// <returns></returns>
        private IEnumerable<Thing> ProduceMining()
        {
            int totalMiningSkill = CapablePawns
                .Sum(p => p.skills?.GetSkill(SkillDefOf.Mining)?.Level ?? 0);

            Log.Message($"[VOERealTimeOutpost] Mining: totalMiningSkill={totalMiningSkill}, pawns={PawnCount}");

            if (totalMiningSkill <= 0)
            {
                Log.Message("[VOERealTimeOutpost] Mining: no Mining skill, no output.");
                yield break;
            }

            // ── Stone blocks from the world tile's natural rock types ─────────────
            // Mirror Outpost_Mining: mine the rocks that naturally occur on this tile
            var rockTypes = Find.World.NaturalRockTypesIn(Tile).ToList();
            Log.Message($"[VOERealTimeOutpost] Mining: {rockTypes.Count} rock types on tile.");

            foreach (ThingDef rock in rockTypes)
            {
                // Get the block product the same way vanilla and VOE do
                var butcherProduct = rock?.building?.mineableThing?.butcherProducts?.FirstOrDefault();
                ThingDef block     = butcherProduct?.thingDef;
                if (block == null) continue;

                // Amount per pawn per rock type: base 5 + 1 per 2 mining levels
                int amountPerPawn  = 5 + totalMiningSkill / (2 * Mathf.Max(1, PawnCount));
                int totalAmount    = Mathf.Max(1, amountPerPawn * PawnCount);

                Log.Message($"[VOERealTimeOutpost] Mining: producing {totalAmount}x {block.label}");

                Thing output       = ThingMaker.MakeThing(block);
                output.stackCount  = Mathf.Min(totalAmount, block.stackLimit);
                yield return output;
            }

            // ── Ores: weighted random selection based on rarity ───────────────────
            // Weights: higher = more common. Each tier rolls independently.
            // A skill gate keeps rare ores locked until pawns are skilled enough.
            var oreTable = new List<(string defName, int weight, int minSkill, int baseAmount)>
            {
                // Common stones - no skill gate
                ("Steel",               60,  0,  15),
                // Uncommon
                ("Jade",                30, 10,   8),
                ("Uranium",             20, 15,   5),
                // Rare
                ("Silver",              15, 20,   6),
                ("Gold",                10, 25,   3),
                ("Plasteel",             8, 30,   2),
                ("ComponentIndustrial",  5, 35,   1),
            };

            foreach (var (defName, weight, minSkill, baseAmount) in oreTable)
            {
                // Skill gate: cumulative mining skill must meet minimum
                if (totalMiningSkill < minSkill)
                {
                    Log.Message($"[VOERealTimeOutpost] Mining: skipping {defName}, need skill {minSkill}, have {totalMiningSkill}");
                    continue;
                }

                ThingDef ore = DefDatabase<ThingDef>.GetNamedSilentFail(defName);
                if (ore == null)
                {
                    Log.Warning($"[VOERealTimeOutpost] Mining: could not find ThingDef '{defName}', skipping.");
                    continue;
                }

                // Roll weighted chance: weight out of 100
                if (!Rand.Chance(weight / 100f))
                {
                    Log.Message($"[VOERealTimeOutpost] Mining: {defName} did not roll (weight={weight})");
                    continue;
                }

                // Scale amount with skill
                float skillMult   = 1f + (totalMiningSkill - minSkill) / 20f;
                int totalAmount   = Mathf.Max(1, Mathf.RoundToInt(baseAmount * PawnCount * skillMult));

                Log.Message($"[VOERealTimeOutpost] Mining: producing {totalAmount}x {ore.label} (skillMult={skillMult:F2})");

                Thing output      = ThingMaker.MakeThing(ore);
                output.stackCount = Mathf.Min(totalAmount, ore.stackLimit);
                yield return output;
            }
        }

        /// <summary>
        /// recruits random pawns to the town.
        ///
        /// this function is gotten from Outpost_Town.cs
        /// </summary>
        private IEnumerable<Thing> ProduceTown()
        {
            float chance  = 1f;
            var newPawns  = new List<Pawn>();

            foreach (var pawn in CapablePawns)
            {
                if (Rand.Chance(pawn.skills.GetSkill(SkillDefOf.Social).Level * chance / 100f))
                {
                    var newPawn = PawnGenerator.GeneratePawn(pawn.kindDef, pawn.Faction);
                    newPawn.SetFaction(pawn.Faction, pawn);
                    newPawns.Add(newPawn);
                    Log.Message($"[VOERealTimeOutpost] Town: recruited {newPawn.LabelShort}");
                }
            }

            if (newPawns.Any())
            {
                Find.LetterStack.ReceiveLetter(
                    "Outposts.Letters.Recruit.Label".Translate(Name),
                    "Outposts.Letters.Recruit.Desc".Translate(Name,
                        newPawns.Select(p => p.NameFullColored.ToString()).ToLineList("  - ")),
                    LetterDefOf.PositiveEvent,
                    new LookTargets(Gen.YieldSingle(this)));

                foreach (var pawn in newPawns)
                    AddPawn(pawn);
            }
            else
            {
                Log.Message("[VOERealTimeOutpost] Town: no recruits this cycle.");
            }

            // Town produces pawns not things - return empty so Deliver() is not called
            return Enumerable.Empty<Thing>();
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
                    CheckProductionCycle();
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
                    CheckSwitchCompletion();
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

    // ── production mode enum ─────────────────────────────────────────────────────────────
    public enum SubColonyMode
    {
        None,
        Scavenging,
		FoodProcessingPlant,
        Mine,
        Town
    }

    public static class SubColonyModeExtensions
    {
        public static string Label(this SubColonyMode mode)
        {
            switch (mode)
            {
                case SubColonyMode.Scavenging: return "Scavenging";
                case SubColonyMode.FoodProcessingPlant: return "Food Processing Plant";
                case SubColonyMode.Mine: return "Mine";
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
                           "Output scales with pawn count.";
                case SubColonyMode.FoodProcessingPlant:
                    return "Produces packaged survival meals.\n" +
                           "Output scales with cumulative plants and cooking skill.";
                case SubColonyMode.Mine:
                    return "Produces random raw ores or stone blocks.\n" +
                           "Outpost scales with cumulative mining skills.";
                case SubColonyMode.Town:
                    return "Recruits random pawns to the town over time.\n" +
                           "Outpost scales with social skills.";
                default:
                    return "Unknown production mode.";
            }
        }
    }
}