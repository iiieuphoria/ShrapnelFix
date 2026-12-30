using System;
using System.Collections;
using System.Reflection;
using Comfort.Common;
using EFT;
using EFT.Ballistics;
using EFT.InventoryLogic;
using SPTushonka.Reflection.Patching;
using UnityEngine;
using Random = UnityEngine.Random;

namespace ShrapnelFix
{
    internal enum SprayMode
    {
        Ground,  // < 0.3 m above a floor: lifted origin, human-height band
        Air,     // 0.3-2 m up: plain sphere
        HighAir, // > 2 m up or nothing below: sphere with down bias
        Surface, // launcher round on a wall/ceiling: hemisphere facing away from it
    }

    // State for the explosion currently inside ExplosionSharedMethods.Explosion. That method runs synchronously on the
    // main thread and calls AffectPlayersShared and SpawnRandomFragments before returning, so one static slot is enough.
    internal static class Blast
    {
        internal static bool Active;
        internal static string TemplateId;
        internal static Vector3 Original;  // where the game put the explosion
        internal static Vector3 Origin;    // lifted point fragments are fired from (stays set for the hit log)
        internal static float Height;      // distance to the floor below, +inf if none within the probe
        internal static float Lift;
        internal static SprayMode Mode;
        internal static Quaternion Frame;  // rotates world-up onto the spray's "up" (slope normal, wall normal)
        internal static bool VisualOnly;   // another human's grenade in FIKA: hits don't count here
        internal static float Multiplier;  // global x per-grenade
        internal static int ExtraAimed;
        internal static int RandomCount;
    }

    // A, B, E + 4-7: filter, classify, orient and lift. D: extra aimed fragments in the postfix.
    internal class ExplosionPatch : ModulePatch
    {
        private const float GroundThreshold = 0.3f;  // vanilla: ground burst if a floor is within 0.3 m
        private const float ProbeLength = 4f;        // vanilla ground probe length
        private const float ProbeStartOffset = 0.1f; // start above the point so impact rounds sitting on a surface still see it
        private const float HighAirHeight = 2f;      // above head height: airburst down bias applies
        private const float CeilingClearance = 0.05f;
        private const float FeetCheckRadius = 0.05f;
        private const float MaxSlopeAngle = 35f;     // steeper "floors" are walls/rubble, keep the band level
        private const int MaxExtraAimedPerTarget = 4;
        private const float AimJitter = 0.3f;

        protected override MethodBase GetTargetMethod() =>
            typeof(ExplosionSharedMethods).GetMethod(nameof(ExplosionSharedMethods.Explosion));

        [PatchPrefix]
        public static void Prefix(IExplosiveItem grenadeItem, ref Vector3 explosionPosition, int playerRaidIDWhoThrew)
        {
            Blast.Active = false;
            if (!Plugin.Enabled.Value || grenadeItem == null || grenadeItem.IsDummy || grenadeItem.FragmentsCount <= 0) return;

            string templateId;
            bool launcherRound = false;
            if (grenadeItem is ThrowWeap grenade) templateId = grenade.TemplateId.ToString();
            else if (grenadeItem is ExplosiveAmmoComponent round && Plugin.IncludeLauncherRounds.Value)
            {
                templateId = (round.Template as ItemTemplate)?._id.ToString() ?? "";
                launcherRound = true;
            }
            else return; // landmines, artillery, scripted map explosions

            GameWorld world = Singleton<GameWorld>.Instance;
            if (Plugin.IsMapDisabled(world?.LocationId)) return;

            Vector3 pos = explosionPosition;
            int solidMask = LayersMaskController.TerrainLowPoly | LayersMaskController.HighPolyWithTerrainMask;

            // B: vanilla probes only Terrain + LowPolyCollider straight from the explosion point.
            bool fix = Plugin.FixGroundDetection.Value;
            float start = fix ? ProbeStartOffset : 0f;
            int floorMask = fix ? solidMask : (int)LayersMaskController.TerrainLowPoly;
            bool hitFloor = Physics.Raycast(pos + Vector3.up * start, Vector3.down, out RaycastHit floor, ProbeLength + start, floorMask, QueryTriggerInteraction.Ignore);
            float height = hitFloor ? Mathf.Max(0f, floor.distance - start) : float.PositiveInfinity;

            SprayMode mode = height < GroundThreshold ? SprayMode.Ground : height > HighAirHeight ? SprayMode.HighAir : SprayMode.Air;
            Quaternion frame = Quaternion.identity;

            // 6: tilt the band with the ground.
            if (mode == SprayMode.Ground && hitFloor && Plugin.AlignToSlope.Value && Vector3.Angle(Vector3.up, floor.normal) <= MaxSlopeAngle)
            {
                frame = Quaternion.FromToRotation(Vector3.up, floor.normal);
            }

            // 7: launcher round on a wall or ceiling (floor hits are ground bursts already).
            if (mode != SprayMode.Ground && launcherRound && Plugin.WallBursts.Value && LauncherImpactPatch.TryGetNormal(pos, out Vector3 surfaceNormal))
            {
                mode = SprayMode.Surface;
                frame = Quaternion.FromToRotation(Vector3.up, surfaceNormal);
            }

            // A: lift ground bursts, but never through a table or ceiling...
            float lift = mode == SprayMode.Ground ? Plugin.OriginLift.Value : 0f;
            if (lift > 0f && Physics.Raycast(pos, Vector3.up, out RaycastHit ceiling, lift + CeilingClearance, solidMask, QueryTriggerInteraction.Ignore))
            {
                lift = Mathf.Max(0f, ceiling.distance - CeilingClearance);
            }
            // 4: ...and not into the legs of someone standing on it: fragments starting inside a hitbox can't hit it.
            if (lift > 0f && Physics.CheckSphere(pos + Vector3.up * lift, FeetCheckRadius,
                    LayersMaskController.PlayerMask | LayersMaskController.HitColliderMask, QueryTriggerInteraction.Collide))
            {
                lift = 0f;
            }

            // 5: in FIKA another human's fragment hits are only applied on their machine (see README).
            IObserverToPlayerBridge thrower = world?.GetEverExistedBridgeByRaidID(playerRaidIDWhoThrew);

            Blast.TemplateId = templateId;
            Blast.Original = pos;
            Blast.Origin = pos + Vector3.up * lift;
            Blast.Height = height;
            Blast.Lift = lift;
            Blast.Mode = mode;
            Blast.Frame = frame;
            Blast.VisualOnly = Plugin.SkipRemoteExtras.Value && thrower != null && !thrower.IsAI && thrower.iPlayer != null && !thrower.iPlayer.IsYourPlayer;
            Blast.Multiplier = Plugin.GlobalMultiplier.Value * Plugin.GrenadeMultiplier(templateId);
            Blast.ExtraAimed = 0;
            Blast.RandomCount = -1; // -1 = vanilla spray
            Blast.Active = true;

            // Vanilla aimed fragments, the player scan and (unless BlastOriginPatch restores it) the blast all use this point.
            explosionPosition = Blast.Origin;
        }

        [PatchPostfix]
        public static void Postfix(IExplosiveItem grenadeItem, int playerRaidIDWhoThrew, IBallisticsCalculator ballisticsCalculator, Item originalWeaponItem)
        {
            if (!Blast.Active) return;
            Blast.Active = false;

            if (!Blast.VisualOnly)
            {
                try
                {
                    FireExtraAimed(grenadeItem, playerRaidIDWhoThrew, ballisticsCalculator, originalWeaponItem);
                }
                catch (Exception ex)
                {
                    Logger.LogError($"ShrapnelFix: extra aimed fragments failed: {ex}");
                }
            }

            if (Plugin.DebugLog.Value)
            {
                Logger.LogInfo($"[explosion] {Blast.TemplateId} {Blast.Mode}{(Blast.VisualOnly ? " (other player's, visual only)" : "")} " +
                               $"height={Blast.Height:F2} lift={Blast.Lift:F2} mult={Blast.Multiplier:F2} targets={ExplosionSharedMethods._playerBuffer.Count} " +
                               $"extraAimed={Blast.ExtraAimed} random={(Blast.RandomCount < 0 ? "vanilla" : Blast.RandomCount.ToString())}");
            }
        }

        // D: vanilla gives each player in range share = FragmentsCount / (2*pi*d^2), clamped to 3, and fires 0-2 shots at
        // feet + 0.8 m from it. We add (multiplier - 1) x share more, using stochastic rounding so small shares still count.
        private static void FireExtraAimed(IExplosiveItem grenadeItem, int raidId, IBallisticsCalculator calculator, Item weapon)
        {
            float extraFactor = Plugin.AimedMultiplier.Value * Blast.Multiplier - 1f;
            if (extraFactor <= 0f) return;

            Ammo ammo = null;
            foreach (var pair in ExplosionSharedMethods._playerBuffer)
            {
                IPlayer target = pair.Key?.iPlayer;
                if (target == null) continue;

                float d = pair.Value.Distance;
                float share = Mathf.Clamp(grenadeItem.FragmentsCount / (2f * Mathf.PI * d * d), 0f, 3f);
                float expected = share * extraFactor;
                int shots = Mathf.Min(MaxExtraAimedPerTarget, (int)expected + (Random.value < expected % 1f ? 1 : 0));

                for (int i = 0; i < shots; i++)
                {
                    ammo ??= grenadeItem.CreateFragment();
                    Vector3 dir = (AimPoint(target, share) - Blast.Origin).normalized;
                    Fragments.Fire(calculator, ammo, Blast.Origin, dir, raidId, weapon, 1f, DebugLines.Aimed);
                    Blast.ExtraAimed++;
                }
            }
        }

        private static Vector3 AimPoint(IPlayer target, float share)
        {
            Vector3 feet = target.Position;
            if (Plugin.BodyAim.Value && target.PlayerBones != null)
            {
                return Vector3.Lerp(feet, target.PlayerBones.Head.position, Random.Range(0.1f, 1f)) + Random.insideUnitSphere * AimJitter;
            }
            // Vanilla aim: 0.8 m above the feet, spread shrinking as the share grows.
            return feet + Vector3.up * 0.8f + Random.onUnitSphere * (0.5f / Mathf.Clamp(share, 0.3f, 2f));
        }
    }

    // Keeps blast damage rays at the grenade's real position unless "Lift blast origin too" is on.
    internal class BlastOriginPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod() =>
            typeof(ExplosionSharedMethods).GetMethod(nameof(ExplosionSharedMethods.AffectPlayersShared));

        [PatchPrefix]
        public static void Prefix(ref Vector3 grenadePosition)
        {
            if (Blast.Active && !Plugin.LiftBlast.Value && grenadePosition == Blast.Origin) grenadePosition = Blast.Original;
        }
    }

    // 7: launcher rounds explode at hit point + 8 cm along the surface normal, but the normal isn't passed on to
    // ExplosionSharedMethods. Remember it for the (synchronous) call that follows. Hand grenades pass a fixed
    // +8 cm up shift here too; only launcher rounds use the stored normal.
    internal class LauncherImpactPatch : ModulePatch
    {
        private static Vector3 _position;
        private static Vector3 _normal;
        private static int _frame = -1;

        protected override MethodBase GetTargetMethod() =>
            typeof(Grenade).GetMethod(nameof(Grenade.Explosion), BindingFlags.Public | BindingFlags.Static);

        [PatchPrefix]
        public static void Prefix(Vector3 grenadePosition, Vector3 shift)
        {
            if (shift.sqrMagnitude < 1e-6f) return;
            _position = grenadePosition + shift;
            _normal = shift.normalized;
            _frame = Time.frameCount;
        }

        internal static bool TryGetNormal(Vector3 explosionPosition, out Vector3 normal)
        {
            normal = _normal;
            return _frame == Time.frameCount && explosionPosition == _position;
        }
    }

    // C: replaces vanilla's random spray (min(30, FragmentsCount) minus aimed, uniform hemisphere) with ours.
    // 5.0: Explosion has its own copy of SpawnRandomFragments, so a patch on that never runs. The coroutine it starts still
    // makes its first step here, inside Explosion, before any fragment is fired.
    internal class SpawnRandomFragmentsPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod() =>
            typeof(ExplosionSharedMethods._SpawnRandomFragments_d__18).GetMethod(nameof(ExplosionSharedMethods._SpawnRandomFragments_d__18.MoveNext));

        [PatchPrefix]
        public static bool Prefix(ExplosionSharedMethods._SpawnRandomFragments_d__18 __instance, ref bool __result)
        {
            if (!Blast.Active || __instance.__1__state != 0 || __instance.grenadePosition != Blast.Origin) return true;

            if (!Plugin.ReshapeSpray.Value || Blast.VisualOnly)
            {
                // Vanilla spray, but our classification: vanilla's own 0.3 m check ran from the lifted point.
                __instance.groundExpl = Blast.Mode == SprayMode.Ground;
                __instance.skyExpl = float.IsPositiveInfinity(Blast.Height);
                return true;
            }

            IExplosiveItem grenadeItem = __instance.grenadeItem;
            int count = Mathf.Clamp(Mathf.RoundToInt(grenadeItem.FragmentsCount * Plugin.CountScale.Value * Blast.Multiplier), 0, Plugin.MaxFragments.Value);
            Blast.RandomCount = count;
            StaticManager.Instance.StartCoroutine(Fragments.Spray(count, Blast.Mode, Blast.Frame, __instance.calculator, grenadeItem,
                __instance.grenadePosition, __instance.playerProfileID, __instance.originalWeaponItem));
            __result = false; // vanilla's own spray is over
            return false;
        }
    }

    internal static class Fragments
    {
        private static int _budgetFrame = -1;
        private static int _budgetUsed;

        internal static void Fire(IBallisticsCalculator calculator, Ammo ammo, Vector3 origin, Vector3 dir, int raidId, Item weapon, float speedFactor, Color debugColor)
        {
            calculator.Shoot(ammo, origin, dir, 1, raidId, weapon, speedFactor, 0);
            if (Plugin.DebugDraw.Value) DebugLines.AddRay(origin, dir, debugColor);
        }

        // Blast state is passed in, not read live: the coroutine outlives this explosion.
        internal static IEnumerator Spray(int count, SprayMode mode, Quaternion frame, IBallisticsCalculator calculator, IExplosiveItem grenadeItem,
            Vector3 origin, int raidId, Item weapon)
        {
            Ammo ammo = grenadeItem.CreateFragment();
            float sinMin = Mathf.Sin(Plugin.MinElevation.Value * Mathf.Deg2Rad);
            float sinMax = Mathf.Sin(Plugin.MaxElevation.Value * Mathf.Deg2Rad);
            float speedMin = Mathf.Min(Plugin.SpeedMin.Value, Plugin.SpeedMax.Value);
            float speedMax = Mathf.Max(Plugin.SpeedMin.Value, Plugin.SpeedMax.Value);

            int fired = 0, firedThisFrame = 0;
            while (fired < count)
            {
                if (firedThisFrame >= Plugin.FragmentsPerFrame.Value || !TryTakeFrameBudget())
                {
                    firedThisFrame = 0;
                    yield return null;
                    if (Singleton<GameWorld>.Instance == null) yield break; // raid ended
                    continue;
                }

                // Sampled in the spray's own frame ("up" = slope/wall normal). Sampling sin(elevation) uniformly gives an
                // even spread per solid angle, same as vanilla's sphere.
                float sinEl;
                bool inBand = mode == SprayMode.Ground && Random.value < Plugin.BandFraction.Value;
                if (inBand) sinEl = Random.Range(sinMin, sinMax);
                else if (mode == SprayMode.Ground || mode == SprayMode.Surface) sinEl = Random.value; // outward hemisphere
                else
                {
                    sinEl = Random.Range(-1f, 1f);
                    if (mode == SprayMode.HighAir && sinEl > 0f && Random.value < Plugin.AirburstDownBias.Value) sinEl = -sinEl;
                }

                float azimuth = Random.value * 2f * Mathf.PI;
                float horizontal = Mathf.Sqrt(1f - sinEl * sinEl);
                Vector3 dir = frame * new Vector3(horizontal * Mathf.Cos(azimuth), sinEl, horizontal * Mathf.Sin(azimuth));

                Fire(calculator, ammo, origin, dir, raidId, weapon, Random.Range(speedMin, speedMax), inBand ? DebugLines.Band : DebugLines.Stray);
                fired++;
                firedThisFrame++;
            }
        }

        // Shared per-frame cap across all explosions' sprays.
        private static bool TryTakeFrameBudget()
        {
            if (Time.frameCount != _budgetFrame)
            {
                _budgetFrame = Time.frameCount;
                _budgetUsed = 0;
            }
            if (_budgetUsed >= Plugin.GlobalPerFrame.Value) return false;
            _budgetUsed++;
            return true;
        }
    }
}
